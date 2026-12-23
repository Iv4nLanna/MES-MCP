using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using TubeMes.Eval;

// Usage (stack running with `docker compose up`, on a FRESH database):
//   dotnet run --project eval/TubeMes.Eval -- --dry-run      # no LLM: checks expected answers (SQL) against the MCP tools
//   dotnet run --project eval/TubeMes.Eval -- --runs 3       # calls Claude; needs ANTHROPIC_API_KEY (or `ant auth login`)
var opt = EvalOptions.FromArgs(args);
var inv = CultureInfo.InvariantCulture;

var suite = QuestionSuite.Load(Path.Combine(opt.EvalDir, "questions.yaml"));
await using var db = new NpgsqlConnection(opt.DbConnection);
await db.OpenAsync();
await using (var setup = new NpgsqlCommand(await File.ReadAllTextAsync(Path.Combine(opt.EvalDir, "setup.sql")), db))
    await setup.ExecuteNonQueryAsync();
var expected = await Expected.ComputeAsync(db, suite);

await using var mcp = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(opt.McpUrl), Name = "tube-mes" }),
    new McpClientOptions { ClientInfo = new() { Name = "tube-mes-eval", Version = "1.0" } });
var tools = await mcp.ListToolsAsync();
Console.WriteLine($"MCP: {tools.Count} tools at {opt.McpUrl}. Questions: {suite.Questions.Count}.");

if (opt.DryRun)
{
    var clock = JsonNode.Parse(await CallText(mcp, "get_plant_clock", new()))!;
    var running = JsonNode.Parse(await CallText(mcp, "list_production_orders", new() { ["status"] = "in_progress", ["limit"] = 1 }))!;
    clock["current_order"] = running["orders"]?[0]?["order_code"]?.ToString();
    var failures = 0;
    foreach (var q in suite.Questions)
    {
        var e = expected[q.Id];
        string status = "no oracle";
        if (q.Oracle is { } o)
        {
            var argsResolved = o.Args.ToDictionary(kv => kv.Key, kv => (object?)Placeholders(kv.Value, clock));
            var json = JsonNode.Parse(await CallText(mcp, o.Tool, argsResolved))!;
            var actual = JsonPath(json, o.Path);
            var ok = Grader.ValuesMatch(q, e, actual is null ? null : (o.Scale is { } s ? (actual.GetValue<double>() * s).ToString(inv) : actual.ToString()));
            status = ok ? "tool == SQL" : $"MISMATCH tool={actual}";
            if (!ok) failures++;
        }
        Console.WriteLine($"{q.Id,-4} {q.Type,-8} expected={e.Display,-40} {status}");
    }
    Console.WriteLine(failures == 0 ? "Dry run OK: every oracle tool agrees with the SQL implementation." : $"Dry run FAILED: {failures} mismatch(es).");
    return failures == 0 ? 0 : 1;
}

// ---------------- live run with Claude ----------------
var pricing = Pricing.Load(Path.Combine(opt.EvalDir, "pricing.json"), opt.Model);
AnthropicClient claude = new();
var anthropicTools = tools.Select(ToolBridge.ToAnthropic).ToList();
var results = new List<RunResult>();

foreach (var q in suite.Questions)
{
    for (var run = 1; run <= opt.Runs; run++)
    {
        var r = await Agent.RunAsync(claude, mcp, anthropicTools, opt, q, run);
        r.Grade = Grader.Grade(q, expected[q.Id], r);
        r.Cost = pricing.Cost(r.Usage);
        results.Add(r);
        Console.WriteLine($"{q.Id} run {run}: correct={r.Grade.Correct} tools_ok={r.Grade.ToolsOk} {r.LatencyMs / 1000.0:0.0}s " +
                          $"${r.Cost:0.0000} tools=[{string.Join(",", r.ToolCalls.Select(c => c.Name))}] answer=\"{Trunc(r.AnswerLine, 60)}\"");
    }
}

Directory.CreateDirectory(Path.Combine(opt.EvalDir, "results"));
var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", inv);
var report = Report.Build(results, suite, expected, opt, pricing);
await File.WriteAllTextAsync(Path.Combine(opt.EvalDir, "results", "latest.md"), report);
await File.WriteAllTextAsync(Path.Combine(opt.EvalDir, "results", $"run-{stamp}.json"),
    JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine();
Console.WriteLine(report);
return 0;

static async Task<string> CallText(McpClient mcp, string tool, Dictionary<string, object?> args)
{
    var r = await mcp.CallToolAsync(tool, args);
    return string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));
}

static string Placeholders(string v, JsonNode clock) => v
    .Replace("{current_order}", clock["current_order"]?.ToString() ?? "")
    .Replace("{yesterday}", clock["yesterday"]!["from"]!.ToString())
    .Replace("{today}", clock["today"]!["from"]!.ToString())
    .Replace("{last7_from}", DateTimeOffset.Parse(clock["today"]!["from"]!.ToString(), CultureInfo.InvariantCulture).AddDays(-7).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

static JsonNode? JsonPath(JsonNode node, string path)
{
    JsonNode? cur = node;
    foreach (var part in path.Split('.'))
        cur = int.TryParse(part, out var i) ? cur?[i] : cur?[part];
    return cur;
}

static string Trunc(string? s, int n) => s is null ? "" : s.Length <= n ? s : s[..n] + "...";

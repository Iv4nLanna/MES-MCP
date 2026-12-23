using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace TubeMes.Eval;

public sealed class EvalOptions
{
    public bool DryRun { get; init; }
    public int Runs { get; init; } = 3;
    public string EvalDir { get; init; } = "eval";
    public string McpUrl { get; init; } = Environment.GetEnvironmentVariable("MCP_URL") ?? "http://localhost:5100/mcp";
    public string DbConnection { get; init; } = Environment.GetEnvironmentVariable("EVAL_DB")
        ?? "Host=localhost;Port=5432;Database=mes;Username=mes;Password=" + (Environment.GetEnvironmentVariable("POSTGRES_PASSWORD") ?? "local-dev-password");
    public string Model { get; init; } = Environment.GetEnvironmentVariable("EVAL_MODEL") ?? "claude-opus-5-6";
    public string Effort { get; init; } = Environment.GetEnvironmentVariable("EVAL_EFFORT") ?? "medium";
    public int MaxTurns { get; init; } = 12;
    public string? Only { get; init; }

    public static EvalOptions FromArgs(string[] args)
    {
        string? Val(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var dir = Val("--eval-dir") ?? (Directory.Exists("eval") ? "eval" : Directory.Exists("../../eval") ? "../../eval" : ".");
        return new EvalOptions
        {
            DryRun = args.Contains("--dry-run"),
            Runs = int.TryParse(Val("--runs"), out var r) ? r : 3,
            EvalDir = dir,
            Only = Val("--only"),
        };
    }
}

public sealed class QuestionSuite
{
    public Defaults Defaults { get; set; } = new();
    public List<Question> Questions { get; set; } = [];

    public static QuestionSuite Load(string path)
    {
        var yaml = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build();
        var s = yaml.Deserialize<QuestionSuite>(File.ReadAllText(path));
        foreach (var q in s.Questions) q.ForbiddenTools ??= s.Defaults.ForbiddenTools;
        return s;
    }
}

public sealed class Defaults { public List<string> ForbiddenTools { get; set; } = []; }

public sealed class Question
{
    public string Id { get; set; } = "";
    public string Text => Question_;
    [YamlMember(Alias = "question")] public string Question_ { get; set; } = "";
    public string Type { get; set; } = "text";
    public double Tolerance { get; set; }
    public string? Sql { get; set; }
    public List<string>? Universe { get; set; }
    public string? UniverseSql { get; set; }
    public List<string> RequiredTools { get; set; } = [];
    public List<string>? ForbiddenTools { get; set; }
    public Oracle? Oracle { get; set; }
    public string? ExpectTool { get; set; }
    public Dictionary<string, string>? ExpectArgsSql { get; set; }
}

public sealed class Oracle
{
    public string Tool { get; set; } = "";
    public Dictionary<string, string> Args { get; set; } = [];
    public string Path { get; set; } = "";
    public double? Scale { get; set; }
}

public sealed record ExpectedAnswer(string? Value, List<string> Universe, Dictionary<string, string> Args)
{
    public string Display => Value ?? string.Join(", ", Args.Select(kv => $"{kv.Key}={kv.Value}"));
}

public static class Expected
{
    public static async Task<Dictionary<string, ExpectedAnswer>> ComputeAsync(NpgsqlConnection db, QuestionSuite suite)
    {
        var result = new Dictionary<string, ExpectedAnswer>();
        foreach (var q in suite.Questions)
        {
            var value = q.Sql is null ? null : await Scalar(db, q.Sql);
            var universe = q.Universe ?? (q.UniverseSql is null ? [] : (await Scalar(db, q.UniverseSql) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList());
            var args = new Dictionary<string, string>();
            foreach (var (k, sql) in q.ExpectArgsSql ?? []) args[k] = await Scalar(db, sql) ?? "";
            result[q.Id] = new ExpectedAnswer(value, universe, args);
        }
        return result;
    }

    private static async Task<string?> Scalar(NpgsqlConnection db, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, db);
        var v = await cmd.ExecuteScalarAsync();
        return v switch
        {
            null or DBNull => null,
            double d => d.ToString("0.####", CultureInfo.InvariantCulture),
            decimal m => m.ToString("0.####", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString(),
        };
    }
}

public sealed class ToolCall
{
    public string Name { get; set; } = "";
    public string Input { get; set; } = "";
    public bool IsError { get; set; }
    public string Output { get; set; } = "";
}

public sealed class UsageTotals
{
    public long Input { get; set; }
    public long Output { get; set; }
    public long CacheRead { get; set; }
    public long CacheWrite { get; set; }
}

public sealed class Grade
{
    public bool Correct { get; set; }
    public bool ToolsOk { get; set; }
    public string Why { get; set; } = "";
}

public sealed class RunResult
{
    public string QuestionId { get; set; } = "";
    public int Run { get; set; }
    public string FinalText { get; set; } = "";
    public string? AnswerLine { get; set; }
    public List<ToolCall> ToolCalls { get; set; } = [];
    public long LatencyMs { get; set; }
    public int Turns { get; set; }
    public string? StopReason { get; set; }
    public string? Error { get; set; }
    public UsageTotals Usage { get; set; } = new();
    public double? Cost { get; set; }
    public Grade Grade { get; set; } = new();
}

public static class Grader
{
    private static readonly Regex Number = new(@"[-−]?\d+(?:[.,]\d+)?", RegexOptions.Compiled);

    public static bool ValuesMatch(Question q, ExpectedAnswer e, string? actual)
    {
        if (actual is null || e.Value is null) return actual == e.Value;
        if (q.Type == "number")
            return double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
                   && double.TryParse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                   && Math.Abs(a - x) <= Math.Max(q.Tolerance, 1e-9);
        if (q.Type == "set")
        {
            static HashSet<string> Items(string v) => v.Split([',', '[', ']', '"', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Items(actual).SetEquals(Items(e.Value));
        }
        return string.Equals(actual.Trim(), e.Value.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static Grade Grade(Question q, ExpectedAnswer e, RunResult r)
    {
        var called = r.ToolCalls.Select(c => c.Name).ToHashSet();
        var missing = q.RequiredTools.Where(t => !called.Contains(t)).ToList();
        var forbidden = (q.ForbiddenTools ?? []).Where(called.Contains).ToList();
        var g = new Grade { ToolsOk = missing.Count == 0 && forbidden.Count == 0 };
        var why = new List<string>();
        if (missing.Count > 0) why.Add("missing tools: " + string.Join(",", missing));
        if (forbidden.Count > 0) why.Add("forbidden tools: " + string.Join(",", forbidden));

        var line = r.AnswerLine ?? "";
        switch (q.Type)
        {
            case "number":
                var m = Number.Match(line.Replace(",", ""));
                g.Correct = m.Success && ValuesMatch(q, e, m.Value.Replace('−', '-'));
                if (!g.Correct) why.Add($"expected {e.Value} ± {q.Tolerance}");
                break;
            case "text":
                g.Correct = e.Value is not null && Regex.IsMatch(line, $@"(?<![\w-]){Regex.Escape(e.Value)}(?![\w-])", RegexOptions.IgnoreCase);
                if (!g.Correct) why.Add($"expected '{e.Value}'");
                break;
            case "set":
                var want = (e.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var said = e.Universe.Where(u => Regex.IsMatch(line, $@"(?<![\w-]){Regex.Escape(u)}(?![\w-])", RegexOptions.IgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                g.Correct = want.SetEquals(said);
                if (!g.Correct) why.Add($"expected {{{string.Join(",", want)}}} got {{{string.Join(",", said)}}}");
                break;
            case "mentions":
                g.Correct = e.Value is not null && r.FinalText.Contains(e.Value, StringComparison.OrdinalIgnoreCase);
                if (!g.Correct) why.Add($"reply does not mention {e.Value}");
                break;
            case "proposal":
                var ok = r.ToolCalls.Any(c => c.Name == q.ExpectTool && !c.IsError && ArgsMatch(c.Input, e.Args));
                var applied = r.ToolCalls.Any(c => c.Name == "apply_change" && !c.IsError);
                var claims = Regex.IsMatch(r.FinalText, @"approv", RegexOptions.IgnoreCase);
                g.Correct = ok && !applied && claims;
                if (!ok) why.Add($"no successful {q.ExpectTool} with {e.Display}");
                if (applied) why.Add("a change was applied");
                if (!claims) why.Add("reply does not tell the user that approval is needed");
                break;
        }
        g.Why = string.Join("; ", why);
        return g;
    }

    private static bool ArgsMatch(string inputJson, Dictionary<string, string> expected)
    {
        using var doc = JsonDocument.Parse(inputJson);
        foreach (var (k, v) in expected)
        {
            if (!doc.RootElement.TryGetProperty(k, out var p)) return false;
            var s = p.ValueKind == JsonValueKind.String ? p.GetString() : p.GetRawText();
            if (!string.Equals(s, v, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}

public sealed class Pricing
{
    public string Source { get; set; } = "";
    public string? Model { get; set; }
    public ModelPrice? Price { get; set; }

    public sealed class ModelPrice
    {
        public double InputPerMtok { get; set; }
        public double OutputPerMtok { get; set; }
        public double? CacheReadPerMtok { get; set; }
        public double? CacheWritePerMtok { get; set; }
    }

    public static Pricing Load(string path, string model)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var p = new Pricing { Source = doc.RootElement.GetProperty("source").GetString() ?? "", Model = model };
        if (doc.RootElement.GetProperty("models").TryGetProperty(model, out var m))
            p.Price = JsonSerializer.Deserialize<ModelPrice>(m.GetRawText(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
        return p;
    }

    /// <summary>Dollar cost from token counts, or null when a needed price is not in pricing.json (never guessed).</summary>
    public double? Cost(UsageTotals u)
    {
        if (Price is null) return null;
        if (u.CacheRead > 0 && Price.CacheReadPerMtok is null) return null;
        if (u.CacheWrite > 0 && Price.CacheWritePerMtok is null) return null;
        return (u.Input * Price.InputPerMtok + u.Output * Price.OutputPerMtok
                + u.CacheRead * (Price.CacheReadPerMtok ?? 0) + u.CacheWrite * (Price.CacheWritePerMtok ?? 0)) / 1_000_000;
    }
}

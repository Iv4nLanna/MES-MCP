using Anthropic;
using ModelContextProtocol.Client;
using TubeMes.Agent;

// Alarm agent: watches the MES, and for each new alarm lets Claude investigate through the MCP server and propose ONE change
// that waits for a person in the dashboard. It never applies anything.
//
//   MES_API_URL   (default http://localhost:8080)       alarm detection reads the public MES API
//   MCP_URL       (default http://localhost:5100/mcp)   everything the model does goes through MCP
//   Anthropic credentials (`ant auth login` or ANTHROPIC_API_KEY)   required unless --detect-only
//   AGENT_MODEL (claude-opus-5-6), AGENT_EFFORT (medium), AGENT_INTERVAL_SECONDS (0 = run once), AGENT_STOP_MINUTES (10), AGENT_MAX_TURNS (12)
//   --detect-only                                       list the alarms and exit; no model, no cost
string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;
int EnvInt(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

var stopMinutes = EnvInt("AGENT_STOP_MINUTES", 10);
using var mes = new HttpClient { BaseAddress = new Uri(Env("MES_API_URL", "http://localhost:8080")) };

if (args.Contains("--detect-only"))
{
    var alarms = await new AlarmDetector(mes, stopMinutes).DetectAsync();
    Console.WriteLine(alarms.Count == 0 ? "No new alarms." : string.Join("\n", alarms.Select(a => $"[{a.Kind}] {a.Title} (target {a.TargetId})\n  {a.Facts}")));
    return 0;
}

var signedIn = new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_PROFILE" }.Any(v => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v)))
    || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "anthropic"));
if (!signedIn)
{
    Console.Error.WriteLine("No Anthropic credentials: run `ant auth login` or set ANTHROPIC_API_KEY. Use --detect-only to see the alarms without calling a model.");
    return 2;
}

var model = Env("AGENT_MODEL", "claude-opus-5-6");
var effort = Env("AGENT_EFFORT", "medium");
var interval = EnvInt("AGENT_INTERVAL_SECONDS", 0);
var claude = new AnthropicClient();
await using var mcp = await McpClient.CreateAsync(
    new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(Env("MCP_URL", "http://localhost:5100/mcp")), Name = AlarmAgent.ClientName }),
    new McpClientOptions { ClientInfo = new() { Name = AlarmAgent.ClientName, Version = "1.0.0" } });

do
{
    await AlarmAgent.RunOnceAsync(mes, mcp, _ => new ClaudeModel(claude, model, effort), Console.Out, stopMinutes, EnvInt("AGENT_MAX_TURNS", 12));
    if (interval > 0) await Task.Delay(TimeSpan.FromSeconds(interval));
} while (interval > 0);
return 0;

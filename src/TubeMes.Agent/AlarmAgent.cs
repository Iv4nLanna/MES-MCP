using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace TubeMes.Agent;

/// <summary>One pass: detect alarms, investigate each one through the MCP server, report what was proposed.</summary>
public static class AlarmAgent
{
    public const string ClientName = "alarm-agent";

    public static async Task<IReadOnlyList<Investigation>> RunOnceAsync(HttpClient mes, McpClient mcp, Func<Alarm, IAgentModel> modelFor,
        TextWriter log, int stopMinutes = 10, int maxTurns = 12, CancellationToken ct = default)
    {
        var alarms = await new AlarmDetector(mes, stopMinutes).DetectAsync(ct);
        log.WriteLine(alarms.Count == 0 ? "No new alarms." : $"{alarms.Count} new alarm(s): " + string.Join(" | ", alarms.Select(a => a.Title)));
        if (alarms.Count == 0) return [];

        var tools = (await mcp.ListToolsAsync(cancellationToken: ct))
            .Select(t => new ToolSpec(t.Name, t.Description, t.ProtocolTool.InputSchema)).ToList();
        var investigator = new Investigator(async (name, args, c) =>
        {
            var r = await mcp.CallToolAsync(name, args.ToDictionary(kv => kv.Key, kv => (object?)kv.Value), cancellationToken: c);
            return (string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text)), r.IsError == true);
        }, tools, maxTurns);

        var results = new List<Investigation>();
        foreach (var alarm in alarms)
        {
            var inv = await investigator.RunAsync(alarm, modelFor(alarm), ct);
            results.Add(inv);
            log.WriteLine(JsonSerializer.Serialize(new
            {
                alarm = alarm.Title,
                target = alarm.TargetId,
                proposed_change = inv.ChangeId,
                tool_calls = inv.Calls.Select(c => c.Refused ? c.Name + " (refused)" : c.IsError ? c.Name + " (error)" : c.Name),
                turns = inv.Turns,
                tokens = new { input = inv.InputTokens, output = inv.OutputTokens },
                error = inv.Error,
                summary = inv.Summary,
            }));
        }
        return results;
    }
}

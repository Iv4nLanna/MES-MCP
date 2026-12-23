using System.Text.Json;

namespace TubeMes.Agent;

public sealed record ToolCallLog(string Name, string Arguments, bool IsError, string Output, bool Refused);

public sealed record Investigation(Alarm Alarm, string? ChangeId, string Summary, IReadOnlyList<ToolCallLog> Calls, int Turns, long InputTokens, long OutputTokens, string? Error);

/// <summary>
/// Runs one alarm through the model with the MES tools. Rules enforced here, in code, not only in the prompt:
/// apply_change and unrelated write tools are never offered and are refused if called anyway; at most one proposal per alarm;
/// a turn limit. The server enforces the rest: a proposal changes nothing until a person approves it.
/// </summary>
public sealed class Investigator(Func<string, IReadOnlyDictionary<string, JsonElement>, CancellationToken, Task<(string Text, bool IsError)>> callTool,
    IReadOnlyList<ToolSpec> allTools, int maxTurns = 12)
{
    public const string System =
        "You are the alarm agent of a tube mill MES (fictional plant). An alarm was raised. Investigate it with the MES tools, " +
        "then decide whether a person should act. Never guess numbers: every value you cite must come from a tool result. " +
        "You cannot change anything: you can only make ONE proposal with the propose tool you were given, which a person approves or rejects in the MES. " +
        "Propose only when the evidence supports it; otherwise make no proposal and say why. " +
        "Write the proposal's reason or note for the person who will approve it: 1-3 sentences, the evidence with units and UTC times, and what to check. " +
        "Finish with a short summary of what you found and what you proposed.";

    public static string WriteToolFor(AlarmKind kind) => kind == AlarmKind.SpcOutOfControl ? "propose_lot_hold" : "propose_downtime_reason";

    private static readonly HashSet<string> Writes = ["apply_change", "propose_lot_hold", "propose_downtime_reason", "propose_order_priority"];

    public async Task<Investigation> RunAsync(Alarm alarm, IAgentModel model, CancellationToken ct = default)
    {
        var write = WriteToolFor(alarm.Kind);
        var tools = allTools.Where(t => !Writes.Contains(t.Name) || t.Name == write).ToList();
        var allowed = tools.Select(t => t.Name).ToHashSet();
        var calls = new List<ToolCallLog>();
        string? changeId = null;
        long inTok = 0, outTok = 0;
        var turns = 0;
        var user = $"ALARM: {alarm.Title}\n{alarm.Facts}\n\n" +
                   $"Find out what is behind it (start with get_plant_clock). If a person should act, call {write} once for target {alarm.TargetId}.";
        try
        {
            var step = await model.StartAsync(System, user, tools, ct);
            while (true)
            {
                turns++;
                inTok += step.InputTokens; outTok += step.OutputTokens;
                if (step.ToolCalls.Count == 0)
                    return new Investigation(alarm, changeId, step.Text, calls, turns, inTok, outTok, null);
                if (turns >= maxTurns)
                    return new Investigation(alarm, changeId, step.Text, calls, turns, inTok, outTok, $"Stopped after {maxTurns} turns.");

                var results = new List<ToolResult>();
                foreach (var call in step.ToolCalls)
                {
                    var args = JsonSerializer.Serialize(call.Arguments);
                    string? refusal = null;
                    if (!allowed.Contains(call.Name))
                        refusal = $"{{\"error_code\":\"TOOL_NOT_AVAILABLE\",\"message\":\"The alarm agent cannot use {call.Name}. It can only propose with {write}; a person approves and applies changes.\"}}";
                    else if (call.Name == write && changeId is not null)
                        refusal = $"{{\"error_code\":\"ALREADY_PROPOSED\",\"message\":\"One proposal per alarm: change {changeId} is already waiting for a person.\"}}";
                    if (refusal is not null)
                    {
                        calls.Add(new ToolCallLog(call.Name, args, true, refusal, Refused: true));
                        results.Add(new ToolResult(call.Id, refusal, true));
                        continue;
                    }
                    var (text, isError) = await callTool(call.Name, call.Arguments, ct);
                    if (call.Name == write && !isError)
                        changeId = JsonDocument.Parse(text).RootElement.GetProperty("change_id").GetString();
                    calls.Add(new ToolCallLog(call.Name, args, isError, text.Length > 2000 ? text[..2000] : text, Refused: false));
                    results.Add(new ToolResult(call.Id, text, isError));
                }
                step = await model.ContinueAsync(results, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Investigation(alarm, changeId, "", calls, turns, inTok, outTok, ex.GetType().Name + ": " + ex.Message);
        }
    }
}

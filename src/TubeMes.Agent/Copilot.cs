using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TubeMes.Agent;

public sealed record ChatMessage(string Role, string Text);
public sealed record Citation(string Ref, string SopId, string SopTitle, int Section, string Heading, string Text);
public sealed record CopilotAnswer(string Answer, IReadOnlyList<Citation> Citations, IReadOnlyList<string> ToolsUsed, IReadOnlyList<string> Proposals,
    int Turns, long InputTokens, long OutputTokens, string? Error);

/// <summary>
/// The operator assistant in the dashboard. It answers from the plant's procedures (search_procedures) and from the live MES
/// (the read tools), all through MCP. Rules enforced here, in code: apply_change is never offered and is refused if called,
/// at most one proposal per question (it waits for a supervisor like any other), and a turn limit. The server enforces the rest.
/// </summary>
public sealed partial class Copilot(Func<string, IReadOnlyDictionary<string, JsonElement>, CancellationToken, Task<(string Text, bool IsError)>> callTool,
    IReadOnlyList<ToolSpec> allTools, int maxTurns = 8)
{
    public const string ClientName = "operator-copilot";

    public const string System =
        "You are the operator assistant of a tube mill MES (a fictional plant). Operators ask how to do things and what is going on. " +
        "For how-to questions call search_procedures first and base the answer on the sections it returns; cite each section you use as [SOP-02 §3]. " +
        "For questions about the plant now (machines, stops, orders, quality, lots) use the MES tools; get_plant_clock gives 'now' and 'today'. " +
        "Never guess a number or a procedure step: if the tools do not give it, say so. " +
        "You cannot change anything. If the operator asks to record something (a stop reason, a lot hold, an order priority), you may make ONE proposal " +
        "with the matching propose tool; say that a supervisor must approve it in the Approvals tab before anything changes. " +
        "Answer in the operator's language, short: 2 to 6 sentences or a short list, plain words.";

    private static readonly HashSet<string> Proposes = ["propose_lot_hold", "propose_downtime_reason", "propose_order_priority"];

    public async Task<CopilotAnswer> AskAsync(IReadOnlyList<ChatMessage> conversation, IAgentModel model, CancellationToken ct = default)
    {
        var tools = allTools.Where(t => t.Name != "apply_change").ToList();
        var allowed = tools.Select(t => t.Name).ToHashSet();
        var used = new List<string>();
        var found = new Dictionary<string, Citation>();
        string? proposal = null;
        long inTok = 0, outTok = 0;
        var turns = 0;
        try
        {
            var step = await model.StartAsync(System, Transcript(conversation), tools, ct);
            while (true)
            {
                turns++;
                inTok += step.InputTokens; outTok += step.OutputTokens;
                if (step.ToolCalls.Count == 0)
                    return Finish(step.Text, null);
                if (turns >= maxTurns)
                    return Finish(step.Text, $"Stopped after {maxTurns} turns.");

                var results = new List<ToolResult>();
                foreach (var call in step.ToolCalls)
                {
                    string? refusal = null;
                    if (!allowed.Contains(call.Name))
                        refusal = $"{{\"error_code\":\"TOOL_NOT_AVAILABLE\",\"message\":\"The operator assistant cannot use {call.Name}. It can only propose; a supervisor approves and applies changes.\"}}";
                    else if (Proposes.Contains(call.Name) && proposal is not null)
                        refusal = $"{{\"error_code\":\"ALREADY_PROPOSED\",\"message\":\"One proposal per question: change {proposal} is already waiting for a supervisor.\"}}";
                    if (refusal is not null)
                    {
                        used.Add(call.Name + " (refused)");
                        results.Add(new ToolResult(call.Id, refusal, true));
                        continue;
                    }
                    var (text, isError) = await callTool(call.Name, call.Arguments, ct);
                    used.Add(isError ? call.Name + " (error)" : call.Name);
                    if (!isError && Proposes.Contains(call.Name))
                        proposal = JsonDocument.Parse(text).RootElement.GetProperty("change_id").GetString();
                    if (!isError && call.Name == "search_procedures")
                        foreach (var c in ReadSections(text)) found.TryAdd(c.Ref, c);
                    results.Add(new ToolResult(call.Id, text, isError));
                }
                step = await model.ContinueAsync(results, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Finish("", ex.GetType().Name + ": " + ex.Message);
        }

        CopilotAnswer Finish(string text, string? error)
        {
            // Only sections the answer actually cites, in the order they appear: a citation must point at what was used.
            var cited = CitedRefs().Matches(text).Select(m => $"{m.Groups[1].Value} §{m.Groups[2].Value}").Distinct()
                .Where(found.ContainsKey).Select(r => found[r]).ToList();
            return new CopilotAnswer(text.Trim(), cited, used, proposal is null ? [] : [proposal], turns, inTok, outTok, error);
        }
    }

    /// <summary>The last few messages as one prompt (the dashboard keeps the chat; each question runs fresh).</summary>
    public static string Transcript(IReadOnlyList<ChatMessage> conversation)
    {
        var sb = new StringBuilder();
        var recent = conversation.TakeLast(6).ToList();
        if (recent.Count > 1)
        {
            sb.AppendLine("Conversation so far:");
            foreach (var m in recent.SkipLast(1)) sb.AppendLine($"{(m.Role == "user" ? "Operator" : "Assistant")}: {m.Text}");
            sb.AppendLine();
        }
        sb.Append("Operator: ").Append(recent[^1].Text);
        return sb.ToString();
    }

    public static IEnumerable<Citation> ReadSections(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results)) yield break;
        foreach (var r in results.EnumerateArray())
            yield return new Citation(r.GetProperty("ref").GetString()!, r.GetProperty("sop_id").GetString()!, r.GetProperty("sop_title").GetString()!,
                r.GetProperty("section").GetInt32(), r.GetProperty("heading").GetString()!, r.GetProperty("text").GetString()!);
    }

    [GeneratedRegex(@"(SOP-\d+)\s*§\s*(\d+)")] private static partial Regex CitedRefs();
}

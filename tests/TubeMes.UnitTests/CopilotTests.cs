using System.Text.Json;
using TubeMes.Agent;
using TubeMes.Tests.Shared;

namespace TubeMes.UnitTests;

public class CopilotTests
{
    private static readonly JsonElement Schema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}").RootElement;
    private static readonly string[] AllTools = ["get_plant_clock", "get_machine_status", "search_procedures",
        "propose_lot_hold", "propose_downtime_reason", "propose_order_priority", "apply_change"];
    private const string Sections = """
        {"results":[
          {"ref":"SOP-02 §3","sop_id":"SOP-02","sop_title":"Impeder failure","section":3,"heading":"Replace the impeder","text":"Pull the mandrel back..."},
          {"ref":"SOP-02 §4","sop_id":"SOP-02","sop_title":"Impeder failure","section":4,"heading":"Restart and check","text":"Open the cooling water first..."}]}
        """;

    private readonly List<string> _executed = [];

    private Copilot Make(int maxTurns = 8) => new((name, _, _) =>
    {
        _executed.Add(name);
        if (name == "search_procedures") return Task.FromResult((Sections, false));
        return Task.FromResult(name.StartsWith("propose_") ? ("{\"change_id\":\"22222222-2222-2222-2222-222222222222\",\"status\":\"PENDING\"}", false) : ("{}", false));
    }, AllTools.Select(t => new ToolSpec(t, t, Schema)).ToList(), maxTurns);

    private static IReadOnlyList<ChatMessage> Ask(string q) => [new("user", q)];

    [Fact]
    public async Task Apply_change_is_never_offered_and_is_refused_if_called()
    {
        var model = new ScriptedModel([("apply_change", new { change_id = "x" })], []);
        var a = await Make().AskAsync(Ask("apply the change"), model);
        Assert.DoesNotContain("apply_change", model.OfferedTools.Select(t => t.Name));
        Assert.Contains("propose_downtime_reason", model.OfferedTools.Select(t => t.Name));
        Assert.Empty(_executed);
        Assert.Contains("TOOL_NOT_AVAILABLE", model.SeenResults[0][0].Text);
        Assert.Equal(["apply_change (refused)"], a.ToolsUsed);
        Assert.Empty(a.Proposals);
    }

    [Fact]
    public async Task One_proposal_per_question()
    {
        var model = new ScriptedModel(
            [("propose_downtime_reason", new { event_id = 479, reason_code = "IMPEDER_FAILURE" })],
            [("propose_lot_hold", new { lot_code = "PO-0036-20260115-A", reason = "r" })],
            []);
        var a = await Make().AskAsync(Ask("record the stop as impeder failure"), model);
        Assert.Equal(["propose_downtime_reason"], _executed);
        Assert.Single(a.Proposals);
        Assert.Contains("ALREADY_PROPOSED", model.SeenResults[1][0].Text);
    }

    [Fact]
    public async Task Cites_only_sections_it_found_and_used()
    {
        var model = new ScriptedModel([("search_procedures", new { query = "impeder" })], [])
        {
            FinalText = "Replace the impeder [SOP-02 §3], then restart. Also see [SOP-09 §1].",
        };
        var a = await Make().AskAsync(Ask("impeder broke"), model);
        var c = Assert.Single(a.Citations);
        Assert.Equal("SOP-02 §3", c.Ref);
        Assert.Equal("Replace the impeder", c.Heading);
    }

    [Fact]
    public async Task Stops_after_the_turn_limit()
    {
        var model = new ScriptedModel([("get_plant_clock", new { })], [("get_plant_clock", new { })], [("get_plant_clock", new { })], []);
        var a = await Make(maxTurns: 2).AskAsync(Ask("loop"), model);
        Assert.Equal("Stopped after 2 turns.", a.Error);
    }

    [Fact]
    public void Transcript_keeps_the_last_messages_and_ends_with_the_question()
    {
        var conv = Enumerable.Range(1, 9).Select(i => new ChatMessage(i % 2 == 1 ? "user" : "assistant", $"m{i}")).ToList();
        var t = Copilot.Transcript(conv);
        Assert.DoesNotContain("m3", t);
        Assert.Contains("Assistant: m4", t);
        Assert.EndsWith("Operator: m9", t);
    }
}

using System.Text.Json;
using TubeMes.Agent;
using TubeMes.Tests.Shared;

namespace TubeMes.UnitTests;

public class InvestigatorTests
{
    private static readonly JsonElement Schema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}").RootElement;
    private static readonly string[] AllTools = ["get_plant_clock", "trace_material", "get_spc_chart", "list_downtime_reasons",
        "propose_lot_hold", "propose_downtime_reason", "propose_order_priority", "apply_change"];
    private static readonly Alarm Spc = new(AlarmKind.SpcOutOfControl, "PO-0036-20260115-A", "OD out of control", "facts");
    private static readonly Alarm Stop = new(AlarmKind.UnclassifiedStop, "479", "WELD-01 stopped", "facts");

    private readonly List<string> _executed = [];

    private Investigator Make(int maxTurns = 12) => new((name, _, _) =>
    {
        _executed.Add(name);
        return Task.FromResult(name.StartsWith("propose_") ? ("{\"change_id\":\"11111111-1111-1111-1111-111111111111\",\"status\":\"PENDING\"}", false) : ("{}", false));
    }, AllTools.Select(t => new ToolSpec(t, t, Schema)).ToList(), maxTurns);

    [Fact]
    public async Task Only_the_one_write_tool_that_fits_the_alarm_is_offered()
    {
        var spcModel = new ScriptedModel();
        await Make().RunAsync(Spc, spcModel);
        var offered = spcModel.OfferedTools.Select(t => t.Name).ToHashSet();
        Assert.Contains("propose_lot_hold", offered);
        Assert.DoesNotContain("apply_change", offered);
        Assert.DoesNotContain("propose_downtime_reason", offered);
        Assert.DoesNotContain("propose_order_priority", offered);

        var stopModel = new ScriptedModel();
        await Make().RunAsync(Stop, stopModel);
        Assert.Contains("propose_downtime_reason", stopModel.OfferedTools.Select(t => t.Name));
        Assert.DoesNotContain("propose_lot_hold", stopModel.OfferedTools.Select(t => t.Name));
    }

    [Fact]
    public async Task Apply_and_other_writes_are_refused_without_reaching_the_mes()
    {
        var model = new ScriptedModel(
            [("apply_change", new { change_id = "x" }), ("propose_order_priority", new { order_code = "PO-0039", new_priority = 1 })],
            []);
        var r = await Make().RunAsync(Spc, model);
        Assert.Empty(_executed);
        Assert.All(r.Calls, c => Assert.True(c.Refused));
        Assert.All(model.SeenResults[0], res => Assert.Contains("TOOL_NOT_AVAILABLE", res.Text));
        Assert.Null(r.ChangeId);
    }

    [Fact]
    public async Task At_most_one_proposal_per_alarm()
    {
        var model = new ScriptedModel(
            [("get_plant_clock", new { })],
            [("propose_lot_hold", new { lot_code = Spc.TargetId, reason = "r" })],
            [("propose_lot_hold", new { lot_code = Spc.TargetId, reason = "again" })],
            []);
        var r = await Make().RunAsync(Spc, model);
        Assert.Equal(["get_plant_clock", "propose_lot_hold"], _executed);
        Assert.Equal("11111111-1111-1111-1111-111111111111", r.ChangeId);
        Assert.Contains("ALREADY_PROPOSED", model.SeenResults[2].Single().Text);
        Assert.Null(r.Error);
    }

    [Fact]
    public async Task A_model_that_never_stops_is_cut_off()
    {
        var model = new ScriptedModel(Enumerable.Repeat(new[] { ("get_plant_clock", (object)new { }) }, 50).ToArray());
        var r = await Make(maxTurns: 4).RunAsync(Spc, model);
        Assert.Equal(4, r.Turns);
        Assert.Contains("Stopped after 4 turns", r.Error);
    }

    [Theory]
    [InlineData("PO-0036", "2026-01-15T09:30:00Z", "PO-0036-20260115-A")]
    [InlineData("PO-0035", "2026-01-15T01:00:00Z", "PO-0035-20260114-C")]
    [InlineData("PO-0035", "2026-01-14T23:00:00Z", "PO-0035-20260114-C")]
    public void Lot_code_matches_the_mes_rule(string order, string at, string expected)
        => Assert.Equal(expected, AlarmDetector.LotCode(order, DateTimeOffset.Parse(at)));
}

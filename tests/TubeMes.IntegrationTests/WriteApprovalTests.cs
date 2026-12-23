using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TubeMes.IntegrationTests;

[Collection("mes")]
public class WriteApprovalTests(MesFixture f)
{
    /// <summary>Picks an unclassified stop that no other test uses.</summary>
    private long UnclassifiedEvent(int index) => f.Dataset.Downtimes
        .Where(d => d.ReasonCode is null && d.End is not null && d.MachineCode == "CUT-01")
        .OrderBy(d => d.Id).Skip(index).First().Id;

    private async Task<JsonElement> ProposeReason(long eventId, string reason = "CONVEYOR_JAM")
    {
        var res = await f.Client(MesFixture.McpKey, "test-ai").PostAsJsonAsync("/api/changes/downtime-reason", new { event_id = eventId, reason_code = reason });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return await MesFixture.ReadJson(res);
    }

    private async Task<string?> CurrentReason(long eventId)
    {
        var body = await MesFixture.ReadJson(await f.Client().GetAsync("/api/downtime/events?machine_code=CUT-01&from=2026-01-01&to=2026-01-16&limit=200"));
        var ev = body.GetProperty("events").EnumerateArray().FirstOrDefault(e => e.GetProperty("event_id").GetInt64() == eventId);
        if (ev.ValueKind == JsonValueKind.Undefined)
            body = await MesFixture.ReadJson(await f.Client().GetAsync($"/api/downtime/events?machine_code=CUT-01&from=2026-01-01&to=2026-01-02&limit=200"));
        ev = body.GetProperty("events").EnumerateArray().First(e => e.GetProperty("event_id").GetInt64() == eventId);
        return ev.GetProperty("reason_code").GetString();
    }

    private static string Id(JsonElement change) => change.GetProperty("change_id").GetString()!;

    [Fact]
    public async Task Apply_without_human_approval_is_blocked_and_changes_nothing()
    {
        var eventId = UnclassifiedEvent(0);
        var change = await ProposeReason(eventId);
        Assert.Equal("PENDING", change.GetProperty("status").GetString());

        var res = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(change)}/apply", null);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("APPROVAL_REQUIRED", (await MesFixture.ReadJson(res)).GetProperty("error_code").GetString());
        Assert.Null(await CurrentReason(eventId));
        var audit = await MesFixture.ReadJson(await f.Client().GetAsync("/api/audit?limit=200"));
        Assert.DoesNotContain(audit.GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("change_request_id").GetString() == Id(change) && e.GetProperty("action").GetString() == "SET_DOWNTIME_REASON");
    }

    [Fact]
    public async Task The_ai_key_cannot_approve_its_own_change()
    {
        var change = await ProposeReason(UnclassifiedEvent(1));
        var res = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(change)}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var noKey = await f.Client().PostAsync($"/api/changes/{Id(change)}/approve", null);
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
    }

    [Fact]
    public async Task Approved_change_is_applied_once_and_audited_with_before_and_after()
    {
        var eventId = UnclassifiedEvent(2);
        var change = await ProposeReason(eventId);
        var approve = await f.Client(MesFixture.ApproverKey, "supervisor-ana").PostAsJsonAsync($"/api/changes/{Id(change)}/approve", new { comment = "confirmed" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        var apply = await f.Client(MesFixture.McpKey, "test-ai").PostAsync($"/api/changes/{Id(change)}/apply", null);
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        var body = await MesFixture.ReadJson(apply);
        Assert.True(body.GetProperty("applied").GetBoolean());
        Assert.Equal("CONVEYOR_JAM", await CurrentReason(eventId));

        var audit = await MesFixture.ReadJson(await f.Client().GetAsync("/api/audit?limit=200"));
        var entry = audit.GetProperty("entries").EnumerateArray().Single(e =>
            e.GetProperty("change_request_id").GetString() == Id(change) && e.GetProperty("action").GetString() == "SET_DOWNTIME_REASON");
        Assert.Equal("test-ai", entry.GetProperty("actor").GetString());
        Assert.Equal("supervisor-ana", entry.GetProperty("approved_by").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("before").GetProperty("reason_code").ValueKind);
        Assert.Equal("CONVEYOR_JAM", entry.GetProperty("after").GetProperty("reason_code").GetString());

        var again = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(change)}/apply", null);
        Assert.Equal("ALREADY_APPLIED", (await MesFixture.ReadJson(again)).GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Approved_preview_that_became_stale_is_not_applied()
    {
        var eventId = UnclassifiedEvent(3);
        var first = await ProposeReason(eventId, "CONVEYOR_JAM");
        var second = await ProposeReason(eventId, "SAW_BLADE_CHANGE");
        var approver = f.Client(MesFixture.ApproverKey, "supervisor");
        await approver.PostAsync($"/api/changes/{Id(first)}/approve", null);
        await approver.PostAsync($"/api/changes/{Id(second)}/approve", null);
        Assert.Equal(HttpStatusCode.OK, (await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(first)}/apply", null)).StatusCode);

        var stale = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(second)}/apply", null);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("STALE_PREVIEW", (await MesFixture.ReadJson(stale)).GetProperty("error_code").GetString());
        Assert.Equal("CONVEYOR_JAM", await CurrentReason(eventId));
    }

    [Fact]
    public async Task Rejected_and_expired_changes_cannot_be_applied()
    {
        var rejected = await ProposeReason(UnclassifiedEvent(4));
        await f.Client(MesFixture.ApproverKey).PostAsJsonAsync($"/api/changes/{Id(rejected)}/reject", new { comment = "wrong reason" });
        var r1 = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(rejected)}/apply", null);
        Assert.Equal("CHANGE_REJECTED", (await MesFixture.ReadJson(r1)).GetProperty("error_code").GetString());

        var expiring = await ProposeReason(UnclassifiedEvent(5));
        await f.Client(MesFixture.ApproverKey).PostAsync($"/api/changes/{Id(expiring)}/approve", null);
        f.Time.Advance(TimeSpan.FromMinutes(31));
        try
        {
            var r2 = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(expiring)}/apply", null);
            Assert.Equal(HttpStatusCode.Gone, r2.StatusCode);
            Assert.Equal("CHANGE_EXPIRED", (await MesFixture.ReadJson(r2)).GetProperty("error_code").GetString());
        }
        finally { f.Time.Advance(TimeSpan.FromMinutes(1)); }
    }

    [Fact]
    public async Task Reason_must_fit_the_machine()
    {
        var res = await f.Client(MesFixture.McpKey).PostAsJsonAsync("/api/changes/downtime-reason", new { event_id = UnclassifiedEvent(6), reason_code = "IMPEDER_FAILURE" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await MesFixture.ReadJson(res);
        Assert.Equal("REASON_NOT_ALLOWED", body.GetProperty("error_code").GetString());
        Assert.Contains("CONVEYOR_JAM", body.GetProperty("allowed_values").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Order_reprioritisation_moves_the_order_after_approval()
    {
        var released = f.Dataset.Orders.Where(o => o.Status == TubeMes.Domain.OrderStatus.Released && o.Priority > 1).OrderBy(o => o.Code).Last();
        var res = await f.Client(MesFixture.McpKey).PostAsJsonAsync("/api/changes/order-priority", new { order_code = released.Code, new_priority = 1, comment = "customer escalation" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var change = await MesFixture.ReadJson(res);
        Assert.Equal(2, change.GetProperty("after").GetProperty("queue_position").GetInt32()); // right after the order in progress

        await f.Client(MesFixture.ApproverKey).PostAsync($"/api/changes/{Id(change)}/approve", null);
        Assert.Equal(HttpStatusCode.OK, (await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(change)}/apply", null)).StatusCode);

        var queue = await MesFixture.ReadJson(await f.Client().GetAsync("/api/orders?status=queue"));
        Assert.Equal(released.Code, queue.GetProperty("orders")[1].GetProperty("order_code").GetString());

        var completed = f.Dataset.Orders.First(o => o.Status == TubeMes.Domain.OrderStatus.Completed);
        var bad = await f.Client(MesFixture.McpKey).PostAsJsonAsync("/api/changes/order-priority", new { order_code = completed.Code, new_priority = 1 });
        Assert.Equal("ORDER_NOT_REPRIORITIZABLE", (await MesFixture.ReadJson(bad)).GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Lot_hold_goes_through_the_same_approval_and_shows_in_genealogy()
    {
        var order = f.Dataset.Orders.First(o => o.Code == "PO-0012").Code;
        var lots = (await MesFixture.ReadJson(await f.Client().GetAsync($"/api/trace?order_code={order}"))).GetProperty("lots");
        var lot = lots[0].GetProperty("lot_code").GetString()!;
        Assert.False(lots[0].GetProperty("on_hold").GetBoolean());

        var bad = await f.Client(MesFixture.McpKey).PostAsJsonAsync("/api/changes/lot-hold", new { lot_code = "PO-0012-20260199-A", reason = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("INVALID_LOT_CODE", (await MesFixture.ReadJson(bad)).GetProperty("error_code").GetString());

        var res = await f.Client(MesFixture.McpKey, "test-ai").PostAsJsonAsync("/api/changes/lot-hold", new { lot_code = lot, reason = "Diameter above the upper control limit twice; inspect before shipping." });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var change = await MesFixture.ReadJson(res);
        Assert.Equal("PLACE_LOT_HOLD", change.GetProperty("type").GetString());
        Assert.False(change.GetProperty("before").GetProperty("on_hold").GetBoolean());
        Assert.True(change.GetProperty("after").GetProperty("on_hold").GetBoolean());

        var blocked = await f.Client(MesFixture.McpKey).PostAsync($"/api/changes/{Id(change)}/apply", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.False((await MesFixture.ReadJson(await f.Client().GetAsync($"/api/trace?lot_code={lot}"))).GetProperty("on_hold").GetBoolean());

        (await f.Client(MesFixture.ApproverKey, "quality-lead").PostAsync($"/api/changes/{Id(change)}/approve", null)).EnsureSuccessStatusCode();
        (await f.Client(MesFixture.McpKey, "test-ai").PostAsync($"/api/changes/{Id(change)}/apply", null)).EnsureSuccessStatusCode();

        var traced = await MesFixture.ReadJson(await f.Client().GetAsync($"/api/trace?lot_code={lot}"));
        Assert.True(traced.GetProperty("on_hold").GetBoolean());
        Assert.Equal("quality-lead", traced.GetProperty("hold").GetProperty("approved_by").GetString());
        var again = await f.Client(MesFixture.McpKey).PostAsJsonAsync("/api/changes/lot-hold", new { lot_code = lot, reason = "again" });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("ALREADY_ON_HOLD", (await MesFixture.ReadJson(again)).GetProperty("error_code").GetString());
    }
}

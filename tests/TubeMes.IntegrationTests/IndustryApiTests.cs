using System.Net;
using System.Text.Json;

namespace TubeMes.IntegrationTests;

[Collection("mes")]
public class IndustryApiTests(MesFixture f)
{
    private async Task<JsonElement> Get(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await f.Client().GetAsync(url);
        Assert.Equal(expected, res.StatusCode);
        return await MesFixture.ReadJson(res);
    }

    [Fact]
    public async Task Weld_timeline_for_shift_B_shows_the_four_impeder_stops()
    {
        var m = (await Get("/api/timeline?machine_code=WELD-01&from=2026-01-14T14:00:00Z&to=2026-01-14T22:00:00Z")).GetProperty("machines")[0];
        Assert.Equal(480, m.GetProperty("running_minutes").GetDouble() + m.GetProperty("stopped_minutes").GetDouble(), 0);
        var impeder = m.GetProperty("segments").EnumerateArray().Where(s => s.GetProperty("reason_code").GetString() == "IMPEDER_FAILURE").ToList();
        Assert.Equal(4, impeder.Count);
        Assert.All(m.GetProperty("segments").EnumerateArray().Where(s => s.GetProperty("kind").GetString() == "RUN"),
            s => Assert.StartsWith("PO-", s.GetProperty("order_code").GetString()));
    }

    [Fact]
    public async Task Default_shift_report_is_the_last_completed_shift_and_lots_match_the_counts()
    {
        var r = await Get("/api/shift-report");
        Assert.Equal("C", r.GetProperty("shift").GetString());
        Assert.False(r.GetProperty("in_progress").GetBoolean());
        var from = DateTimeOffset.Parse(r.GetProperty("period").GetProperty("from").GetString()!);
        var expected = f.Dataset.Records.Where(x => x.MachineCode == "CUT-01" && x.Start >= from && x.Start < from.AddHours(8)).Sum(x => x.GoodQty);
        Assert.Equal(expected, r.GetProperty("lots").EnumerateArray().Sum(l => l.GetProperty("good_qty").GetInt32()));
        var cut = r.GetProperty("machines").EnumerateArray().Single(m => m.GetProperty("machine_code").GetString() == "CUT-01");
        var losses = cut.GetProperty("oee").GetProperty("losses");
        Assert.Equal(losses.GetProperty("planned_production_minutes").GetDouble(),
            losses.GetProperty("availability_loss_minutes").GetDouble() + losses.GetProperty("performance_loss_minutes").GetDouble()
            + losses.GetProperty("quality_loss_minutes").GetDouble() + losses.GetProperty("fully_productive_minutes").GetDouble(), 0);
    }

    [Fact]
    public async Task Shift_report_validates_its_arguments()
    {
        var bad = await Get("/api/shift-report?date=2026-01-14&shift=D", HttpStatusCode.BadRequest);
        Assert.Equal("INVALID_SHIFT", bad.GetProperty("error_code").GetString());
        var future = await Get("/api/shift-report?date=2026-01-15&shift=B", HttpStatusCode.BadRequest);
        Assert.Equal("PERIOD_IN_FUTURE", future.GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Spc_flags_this_mornings_diameter_drift()
    {
        var r = await Get("/api/spc?from=2026-01-14T10:00:00Z&to=2026-01-15T10:00:00Z");
        Assert.False(r.GetProperty("in_control").GetBoolean());
        Assert.Contains(r.GetProperty("violations").EnumerateArray(), v =>
            v.GetProperty("rule").GetString() == "BEYOND_3_SIGMA" && v.GetProperty("at").GetString()!.StartsWith("2026-01-15T09"));
        Assert.Equal(0.15, r.GetProperty("usl_mm").GetDouble());
        var other = await Get("/api/spc?machine_code=WELD-01&from=2026-01-14&to=2026-01-15", HttpStatusCode.BadRequest);
        Assert.Equal("NO_MEASUREMENTS", other.GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Genealogy_links_orders_coils_and_lots_both_ways()
    {
        var order = f.Dataset.Orders.First(o => o.Status == TubeMes.Domain.OrderStatus.Completed && f.Dataset.CoilUsages.Any(u => u.OrderCode == o.Code));
        var byOrder = await Get($"/api/trace?order_code={order.Code}");
        var meters = byOrder.GetProperty("coils").EnumerateArray().Sum(c => c.GetProperty("meters_used").GetDouble());
        var formed = f.Dataset.Records.Where(r => r.MachineCode == "FORM-01" && r.OrderCode == order.Code).Sum(r => (r.GoodQty + r.ScrapQty) * order.LengthM);
        Assert.Equal(formed, meters, 0);

        var coilId = byOrder.GetProperty("coils")[0].GetProperty("coil").GetProperty("coil_id").GetString();
        var byCoil = await Get($"/api/trace?coil_id={coilId}");
        Assert.Contains(byCoil.GetProperty("used_in").EnumerateArray(), u => u.GetProperty("order_code").GetString() == order.Code);
        var lot = byCoil.GetProperty("affected_lots")[0].GetProperty("lot_code").GetString();

        var byLot = await Get($"/api/trace?lot_code={lot}");
        Assert.Contains(byLot.GetProperty("coils").EnumerateArray(), c => c.GetProperty("coil").GetProperty("coil_id").GetString() == coilId);

        var none = await Get("/api/trace", HttpStatusCode.BadRequest);
        Assert.Equal("ONE_KEY_REQUIRED", none.GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Every_lot_traces_back_to_at_least_one_coil()
    {
        foreach (var order in f.Dataset.Orders.Where(o => f.Dataset.CoilUsages.Any(u => u.OrderCode == o.Code)))
        {
            var byOrder = await Get($"/api/trace?order_code={order.Code}");
            foreach (var lot in byOrder.GetProperty("lots").EnumerateArray())
            {
                var byLot = await Get($"/api/trace?lot_code={lot.GetProperty("lot_code").GetString()}");
                Assert.True(byLot.GetProperty("coils").GetArrayLength() > 0, $"{lot.GetProperty("lot_code").GetString()} has no coil");
            }
        }
    }
}

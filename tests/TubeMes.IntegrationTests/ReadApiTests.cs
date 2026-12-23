using System.Net;
using TubeMes.Domain;

namespace TubeMes.IntegrationTests;

[Collection("mes")]
public class ReadApiTests(MesFixture f)
{
    [Fact]
    public async Task Oee_from_the_api_matches_a_calculation_straight_from_the_dataset()
    {
        var res = await f.Client().GetAsync("/api/oee?machine_code=WELD-01&from=2026-01-14&to=2026-01-15");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var total = (await MesFixture.ReadJson(res)).GetProperty("machines")[0].GetProperty("total");

        // Independent calculation from the raw simulator output (not through the API code).
        var from = DateTimeOffset.Parse("2026-01-14T00:00:00Z");
        var to = from.AddDays(1);
        var ds = f.Dataset;
        var reasons = ds.Reasons.ToDictionary(r => r.Code);
        var ev = ds.Downtimes.Where(d => d.MachineCode == "WELD-01").ToList();
        var planned = ev.Where(d => d.ReasonCode != null && reasons[d.ReasonCode].Category == DowntimeCategory.Planned)
            .Aggregate(TimeSpan.Zero, (a, d) => a + Intervals.Overlap(d.Start, d.End ?? ds.SimulatedNow, from, to));
        var unplanned = ev.Where(d => d.ReasonCode == null || reasons[d.ReasonCode].Category == DowntimeCategory.Unplanned)
            .Aggregate(TimeSpan.Zero, (a, d) => a + Intervals.Overlap(d.Start, d.End ?? ds.SimulatedNow, from, to));
        var recs = ds.Records.Where(r => r.MachineCode == "WELD-01" && r.Start >= from && r.Start < to).ToList();
        var expected = OeeCalculator.Calculate(new OeeInputs(to - from, planned, unplanned, recs.Sum(r => r.GoodQty), recs.Sum(r => r.ScrapQty), 5.0));

        Assert.Equal(expected.Oee, total.GetProperty("oee").GetDouble());
        Assert.Equal(expected.Availability, total.GetProperty("availability").GetDouble());
        Assert.Equal(expected.GoodQty, total.GetProperty("good_qty").GetInt32());
    }

    [Fact]
    public async Task Weld_oee_yesterday_is_lower_than_the_day_before_and_impeder_is_the_top_cause()
    {
        var c = f.Client();
        var y = (await MesFixture.ReadJson(await c.GetAsync("/api/oee?machine_code=WELD-01&from=2026-01-14&to=2026-01-15"))).GetProperty("machines")[0].GetProperty("total");
        var d = (await MesFixture.ReadJson(await c.GetAsync("/api/oee?machine_code=WELD-01&from=2026-01-13&to=2026-01-14"))).GetProperty("machines")[0].GetProperty("total");
        Assert.True(y.GetProperty("oee").GetDouble() < d.GetProperty("oee").GetDouble() - 0.05);

        var causes = await MesFixture.ReadJson(await c.GetAsync("/api/downtime/top-causes?machine_code=WELD-01&from=2026-01-14&to=2026-01-15"));
        Assert.Equal("IMPEDER_FAILURE", causes.GetProperty("causes")[0].GetProperty("reason_code").GetString());
        Assert.Equal(150, causes.GetProperty("causes")[0].GetProperty("minutes").GetDouble());
    }

    [Fact]
    public async Task Unknown_machine_lists_the_valid_codes()
    {
        var res = await f.Client().GetAsync("/api/oee?machine_code=WELD-9&from=2026-01-14&to=2026-01-15");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await MesFixture.ReadJson(res);
        Assert.Equal("UNKNOWN_MACHINE", body.GetProperty("error_code").GetString());
        Assert.Contains("WELD-01", body.GetProperty("allowed_values").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Non_hour_period_is_rejected_with_a_hint()
    {
        var res = await f.Client().GetAsync("/api/oee?from=2026-01-14T10:15:00Z&to=2026-01-15");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await MesFixture.ReadJson(res);
        Assert.Equal("PERIOD_NOT_HOUR_ALIGNED", body.GetProperty("error_code").GetString());
        Assert.Contains("2026-01-14T10:00:00Z", body.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Machine_status_shows_the_open_weld_stop()
    {
        var body = await MesFixture.ReadJson(await f.Client().GetAsync("/api/machines?machine_code=WELD-01"));
        var m = body.GetProperty("machines")[0];
        Assert.Equal("STOPPED", m.GetProperty("state").GetString());
        Assert.Equal(JsonValueKindNumber, m.GetProperty("open_downtime").GetProperty("event_id").ValueKind);
    }

    [Fact]
    public async Task Queue_starts_with_the_order_in_progress()
    {
        var body = await MesFixture.ReadJson(await f.Client().GetAsync("/api/orders"));
        Assert.Equal("IN_PROGRESS", body.GetProperty("orders")[0].GetProperty("status").GetString());
    }

    private const System.Text.Json.JsonValueKind JsonValueKindNumber = System.Text.Json.JsonValueKind.Number;
}

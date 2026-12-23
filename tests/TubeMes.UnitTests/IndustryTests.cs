using TubeMes.Api;
using TubeMes.Domain;
using TubeMes.Simulator;

namespace TubeMes.UnitTests;

public class IndustryTests
{
    private static readonly SimulationDataset Ds = Generator.Generate();

    [Fact]
    public void Spc_limits_come_from_the_moving_range()
    {
        double[] x = [0.0, 0.02, -0.01, 0.01, 0.0];
        var s = Spc.Stats(x, 0.15);
        var mrBar = (0.02 + 0.03 + 0.02 + 0.01) / 4;
        Assert.Equal(0.004, s.Mean, 9);
        Assert.Equal(mrBar / 1.128, s.SigmaWithin, 9);
        Assert.Equal(s.Mean + 3 * s.SigmaWithin, s.Ucl, 9);
        Assert.Equal(Math.Min(0.15 - s.Mean, s.Mean + 0.15) / (3 * s.SigmaWithin), s.Cpk!.Value, 9);
    }

    [Fact]
    public void Spc_rules_detect_a_point_beyond_limits_and_a_run_of_eight()
    {
        var stats = new SpcStats(20, 0, 0.01, 0.03, -0.03, 0.15, -0.15, 5);
        var beyond = Spc.Violations([0, 0.01, 0.05, -0.01], stats);
        Assert.Single(beyond);
        Assert.Equal("BEYOND_3_SIGMA", beyond[0].Rule);
        Assert.Equal(2, beyond[0].Index);
        var run = Spc.Violations(Enumerable.Repeat(0.005, 9).ToList(), stats);
        Assert.Single(run);
        Assert.Equal("RUN_OF_8", run[0].Rule);
        Assert.Equal(7, run[0].Index);
    }

    [Fact]
    public void Oee_losses_add_up_to_planned_time()
    {
        // 405 min of run time, 4,600 tubes at 5 s ideal = 383.3 min of ideal time, so performance < 1.
        var r = OeeCalculator.Calculate(new OeeInputs(TimeSpan.FromHours(8), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(45), 4500, 100, 5));
        var l = r.Losses;
        Assert.Equal(l.PlannedProductionMinutes, l.AvailabilityLossMinutes + l.PerformanceLossMinutes + l.QualityLossMinutes + l.FullyProductiveMinutes, 1);
        Assert.Equal(45, l.AvailabilityLossMinutes);
        Assert.Equal(r.Oee!.Value, l.FullyProductiveMinutes / l.PlannedProductionMinutes, 3);
    }

    [Fact]
    public void Timeline_segments_cover_the_period_without_overlap()
    {
        var f = DateTimeOffset.Parse("2026-01-14T14:00:00Z");
        var t = f.AddHours(8);
        var reasons = Ds.Reasons.ToDictionary(r => r.Code);
        var segs = Industry.Segments("WELD-01", f, t, Ds.Downtimes, Ds.Records, reasons, Ds.SimulatedNow);
        for (var i = 1; i < segs.Count; i++) Assert.True(segs[i - 1].End <= segs[i].Start, $"overlap at {segs[i].Start}");
        Assert.Equal(480, segs.Sum(s => s.Minutes), 0);
        Assert.Equal(150, segs.Where(s => s.ReasonCode == "IMPEDER_FAILURE").Sum(s => s.Minutes), 1);
    }

    [Fact]
    public void Every_meter_formed_comes_from_a_coil_and_no_coil_is_overused()
    {
        var orders = Ds.Orders.ToDictionary(o => o.Code);
        var formed = Ds.Records.Where(r => r.MachineCode == "FORM-01").Sum(r => (r.GoodQty + r.ScrapQty) * orders[r.OrderCode].LengthM);
        Assert.Equal(formed, Ds.CoilUsages.Sum(u => u.MetersUsed), 0);
        foreach (var c in Ds.Coils)
            Assert.True(Ds.CoilUsages.Where(u => u.CoilId == c.CoilId).Sum(u => u.MetersUsed) <= c.LengthM + 0.5, c.CoilId);
        Assert.All(Ds.CoilUsages, u => Assert.Equal(Ds.Coils.Single(c => c.CoilId == u.CoilId).ThicknessMm, orders[u.OrderCode].WallThicknessMm));
    }

    [Fact]
    public void Diameter_drifts_out_of_control_this_morning()
    {
        var today = Ds.Measurements.Where(m => m.MeasuredAt >= Ds.SimulatedNow.AddHours(-24)).ToList();
        var dev = today.Select(m => m.ValueMm - m.NominalMm).ToList();
        var v = Spc.Violations(dev, Spc.Stats(dev, QualityData.OdToleranceMm));
        Assert.Contains(v, x => x.Rule == "BEYOND_3_SIGMA" && today[x.Index].MeasuredAt > Ds.SimulatedNow.AddHours(-2));
    }

    [Theory]
    [InlineData("2026-01-14T23:30:00Z", "PO-0035-20260114-C")]
    [InlineData("2026-01-15T01:00:00Z", "PO-0035-20260114-C")]
    [InlineData("2026-01-15T07:00:00Z", "PO-0035-20260115-A")]
    public void Lot_codes_use_the_day_the_shift_starts(string at, string expected)
    {
        var (start, name) = Industry.ShiftOf(DateTimeOffset.Parse(at));
        Assert.Equal(expected, Industry.LotCode("PO-0035", start, name));
    }
}

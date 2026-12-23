using TubeMes.Domain;

namespace TubeMes.UnitTests;

public class OeeTests
{
    [Fact]
    public void Textbook_example()
    {
        // 8 h shift, 30 min planned break, 45 min unplanned stops, ideal 5 s/tube, 4,800 good + 100 scrap.
        var r = OeeCalculator.Calculate(new OeeInputs(TimeSpan.FromHours(8), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(45), 4800, 100, 5));
        Assert.Equal(450, r.PlannedProductionMinutes);
        Assert.Equal(405, r.RunMinutes);
        Assert.Equal(0.9, r.Availability);                   // 405 / 450
        Assert.Equal(Math.Round(5.0 * 4900 / (405 * 60), 4), r.Performance);
        Assert.Equal(Math.Round(4800.0 / 4900, 4), r.Quality);
        Assert.Equal(Math.Round(0.9 * (5.0 * 4900 / (405 * 60)) * (4800.0 / 4900), 4), r.Oee);
    }

    [Fact]
    public void Machine_stopped_all_period_has_zero_oee()
    {
        var r = OeeCalculator.Calculate(new OeeInputs(TimeSpan.FromHours(1), TimeSpan.Zero, TimeSpan.FromHours(1), 0, 0, 5));
        Assert.Equal(0, r.Availability);
        Assert.Null(r.Performance);
        Assert.Null(r.Quality);
        Assert.Equal(0, r.Oee);
    }

    [Fact]
    public void Planned_stop_for_whole_period_leaves_oee_undefined()
    {
        var r = OeeCalculator.Calculate(new OeeInputs(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.Zero, 0, 0, 5));
        Assert.Null(r.Availability);
        Assert.Null(r.Oee);
    }

    [Theory]
    [InlineData("2026-01-14T05:59:00Z", "2026-01-13T22:00:00Z", "C")]
    [InlineData("2026-01-14T06:00:00Z", "2026-01-14T06:00:00Z", "A")]
    [InlineData("2026-01-14T21:30:00Z", "2026-01-14T14:00:00Z", "B")]
    [InlineData("2026-01-14T23:10:00Z", "2026-01-14T22:00:00Z", "C")]
    public void Shift_boundaries(string at, string expectedStart, string expectedName)
    {
        var t = DateTimeOffset.Parse(at);
        Assert.Equal(DateTimeOffset.Parse(expectedStart), Shifts.StartOf(t));
        Assert.Equal(expectedName, Shifts.NameAt(t));
    }

    [Fact]
    public void Overlap_is_clipped_to_the_window()
    {
        var d = DateTimeOffset.Parse("2026-01-14T00:00:00Z");
        Assert.Equal(TimeSpan.FromMinutes(30), Intervals.Overlap(d.AddMinutes(-30), d.AddMinutes(30), d, d.AddHours(1)));
        Assert.Equal(TimeSpan.Zero, Intervals.Overlap(d.AddHours(2), d.AddHours(3), d, d.AddHours(1)));
    }
}

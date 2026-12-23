namespace TubeMes.Domain;

/// <summary>Inputs for one OEE calculation. All durations are already clipped to the period.</summary>
public sealed record OeeInputs(
    TimeSpan PeriodLength,
    TimeSpan PlannedDowntime,
    TimeSpan UnplannedDowntime,
    int GoodQty,
    int ScrapQty,
    double IdealCycleTimeSeconds);

/// <summary>
/// OEE = Availability x Performance x Quality.
/// Availability = run time / planned production time.
/// Performance = (ideal cycle time x total count) / run time.
/// Quality = good count / total count.
/// Ratios are 0..1 (null when undefined, e.g. no planned time or no production).
/// </summary>
public sealed record OeeResult(
    double PlannedProductionMinutes,
    double RunMinutes,
    double PlannedDowntimeMinutes,
    double UnplannedDowntimeMinutes,
    int TotalQty,
    int GoodQty,
    int ScrapQty,
    double? Availability,
    double? Performance,
    double? Quality,
    double? Oee,
    OeeLosses Losses);

/// <summary>
/// Where the planned time went, in minutes: planned production time = stops (availability loss)
/// + slow running (performance loss) + time spent making scrap (quality loss) + fully productive time.
/// </summary>
public sealed record OeeLosses(
    double PlannedProductionMinutes,
    double AvailabilityLossMinutes,
    double PerformanceLossMinutes,
    double QualityLossMinutes,
    double FullyProductiveMinutes);

public static class OeeCalculator
{
    public static OeeResult Calculate(OeeInputs i)
    {
        if (i.PeriodLength < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(i), "Period length cannot be negative.");
        var planned = i.PeriodLength - i.PlannedDowntime;
        if (planned < TimeSpan.Zero) planned = TimeSpan.Zero;
        var run = planned - i.UnplannedDowntime;
        if (run < TimeSpan.Zero) run = TimeSpan.Zero;
        var total = i.GoodQty + i.ScrapQty;

        double? availability = planned > TimeSpan.Zero ? run / planned : null;
        double? performance = run > TimeSpan.Zero ? i.IdealCycleTimeSeconds * total / run.TotalSeconds : null;
        double? quality = total > 0 ? (double)i.GoodQty / total : null;
        double? oee = availability is null || performance is null || quality is null
            ? (availability == 0 ? 0 : null)
            : availability * performance * quality;

        var ideal = i.IdealCycleTimeSeconds / 60.0;
        var losses = new OeeLosses(
            Math.Round(planned.TotalMinutes, 2),
            Math.Round((planned - run).TotalMinutes, 2),
            Math.Round(Math.Max(0, run.TotalMinutes - ideal * total), 2),
            Math.Round(ideal * i.ScrapQty, 2),
            Math.Round(ideal * i.GoodQty, 2));

        return new OeeResult(
            Math.Round(planned.TotalMinutes, 2), Math.Round(run.TotalMinutes, 2),
            Math.Round(i.PlannedDowntime.TotalMinutes, 2), Math.Round(i.UnplannedDowntime.TotalMinutes, 2),
            total, i.GoodQty, i.ScrapQty,
            Round(availability), Round(performance), Round(quality), Round(oee), losses);
    }

    private static double? Round(double? v) => v is null ? null : Math.Round(v.Value, 4);
}

public static class Intervals
{
    /// <summary>Length of the overlap between [aStart, aEnd) and [bStart, bEnd).</summary>
    public static TimeSpan Overlap(DateTimeOffset aStart, DateTimeOffset aEnd, DateTimeOffset bStart, DateTimeOffset bEnd)
    {
        var start = aStart > bStart ? aStart : bStart;
        var end = aEnd < bEnd ? aEnd : bEnd;
        return end > start ? end - start : TimeSpan.Zero;
    }
}

/// <summary>Three fixed 8-hour shifts, in UTC: A 06-14, B 14-22, C 22-06.</summary>
public static class Shifts
{
    public static string NameAt(DateTimeOffset t) => t.UtcDateTime.Hour switch
    {
        >= 6 and < 14 => "A",
        >= 14 and < 22 => "B",
        _ => "C",
    };

    /// <summary>Start of the shift that contains t.</summary>
    public static DateTimeOffset StartOf(DateTimeOffset t)
    {
        var d = new DateTimeOffset(t.UtcDateTime.Date, TimeSpan.Zero);
        var h = t.UtcDateTime.Hour;
        return h >= 22 ? d.AddHours(22) : h >= 14 ? d.AddHours(14) : h >= 6 ? d.AddHours(6) : d.AddHours(-2);
    }
}

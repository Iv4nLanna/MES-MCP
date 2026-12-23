namespace TubeMes.Domain;

/// <summary>Steel strip coil received from a (fictional) supplier. Forming consumes it meter by meter.</summary>
public sealed class Coil
{
    public required string CoilId { get; set; }
    public required string HeatNumber { get; set; }
    public required string Supplier { get; set; }
    public double ThicknessMm { get; set; }
    public double WidthMm { get; set; }
    public double LengthM { get; set; }
    public double WeightKg { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>Genealogy link: which coil fed the forming mill for which order, when, and how many meters.</summary>
public sealed class CoilUsage
{
    public long Id { get; set; }
    public required string CoilId { get; set; }
    public required string OrderCode { get; set; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public double MetersUsed { get; set; }
}

/// <summary>In-line measurement of a quality characteristic (here: outer diameter at the cut-off saw).</summary>
public sealed class QualityMeasurement
{
    public long Id { get; set; }
    public required string MachineCode { get; set; }
    public required string OrderCode { get; set; }
    public required string Characteristic { get; set; }
    public DateTimeOffset MeasuredAt { get; set; }
    /// <summary>Measured value, in mm.</summary>
    public double ValueMm { get; set; }
    /// <summary>Nominal of the product being made, in mm.</summary>
    public double NominalMm { get; set; }
    /// <summary>Symmetric tolerance, in mm (spec limits = nominal ± tolerance).</summary>
    public double ToleranceMm { get; set; }
}

/// <summary>A tube lot (order x shift) held for inspection: it must not ship until quality releases it.</summary>
public sealed class QualityHold
{
    public required string LotCode { get; set; }
    public required string OrderCode { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset HeldAt { get; set; }
    public required string HeldBy { get; set; }
    public string? ApprovedBy { get; set; }
}

/// <summary>Individuals (I-MR) control chart statistics, computed on deviation from nominal.</summary>
public sealed record SpcStats(int Samples, double Mean, double SigmaWithin, double Ucl, double Lcl, double Usl, double Lsl, double? Cpk);

public sealed record SpcViolation(int Index, string Rule, string Description);

public static class Spc
{
    /// <summary>d2 constant for moving ranges of size 2.</summary>
    public const double D2 = 1.128;

    public static SpcStats Stats(IReadOnlyList<double> deviations, double tolerance)
    {
        if (deviations.Count < 2) throw new ArgumentException("At least two samples are needed.");
        var mean = deviations.Average();
        var mrBar = Enumerable.Range(1, deviations.Count - 1).Average(i => Math.Abs(deviations[i] - deviations[i - 1]));
        var sigma = mrBar / D2;
        double? cpk = sigma > 0 ? Math.Min(tolerance - mean, mean + tolerance) / (3 * sigma) : null;
        return new SpcStats(deviations.Count, mean, sigma, mean + 3 * sigma, mean - 3 * sigma, tolerance, -tolerance, cpk);
    }

    /// <summary>Western Electric rule 1 (a point beyond 3 sigma) and rule 4 (8 points in a row on one side of the centre line).</summary>
    public static List<SpcViolation> Violations(IReadOnlyList<double> values, SpcStats s)
    {
        var list = new List<SpcViolation>();
        var run = 0; var side = 0;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] > s.Ucl || values[i] < s.Lcl)
                list.Add(new SpcViolation(i, "BEYOND_3_SIGMA", values[i] > s.Ucl ? "Above the upper control limit" : "Below the lower control limit"));
            var thisSide = Math.Sign(values[i] - s.Mean);
            run = thisSide != 0 && thisSide == side ? run + 1 : 1;
            side = thisSide;
            if (run == 8) list.Add(new SpcViolation(i, "RUN_OF_8", thisSide > 0 ? "8 points in a row above the centre line" : "8 points in a row below the centre line"));
        }
        return list;
    }
}

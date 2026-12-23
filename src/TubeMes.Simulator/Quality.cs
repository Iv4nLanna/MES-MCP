using TubeMes.Domain;

namespace TubeMes.Simulator;

/// <summary>
/// Material genealogy and in-line measurements, derived from the production the line already made.
/// Uses its own random streams (seed + 101, seed + 202), so adding them did not change the stops and counts.
/// </summary>
public static class QualityData
{
    public const double OdToleranceMm = 0.15;
    private const double OdSigmaMm = 0.035;
    private const double SteelDensity = 7850; // kg/m3

    public static void AddCoils(SimulationDataset ds, SimulatorOptions o)
    {
        var rng = new Random(o.Seed + 101);
        var orders = ds.Orders.ToDictionary(x => x.Code);
        string[] suppliers = ["Supplier A", "Supplier B", "Supplier C"];
        Coil? coil = null;
        double remaining = 0;
        string heat = "";
        var heatLeft = 0;
        var coilSeq = 0;
        long usageId = 1;
        CoilUsage? usage = null;

        Coil NewCoil(ProductionOrder order, DateTimeOffset at)
        {
            if (heatLeft == 0) { heat = $"H{rng.Next(10000, 99999)}"; heatLeft = rng.Next(2, 5); }
            heatLeft--;
            var length = Math.Round(2500 + rng.NextDouble() * 1500, 0);
            var width = Math.Round(Math.PI * (order.OuterDiameterMm - order.WallThicknessMm), 1);
            var c = new Coil
            {
                CoilId = $"C-{++coilSeq:D4}",
                HeatNumber = heat,
                Supplier = suppliers[rng.Next(suppliers.Length)],
                ThicknessMm = order.WallThicknessMm,
                WidthMm = width,
                LengthM = length,
                WeightKg = Math.Round(width / 1000 * order.WallThicknessMm / 1000 * length * SteelDensity, 0),
                ReceivedAt = at.AddDays(-rng.Next(2, 10)).AddHours(-rng.Next(0, 24)),
            };
            ds.Coils.Add(c);
            remaining = length;
            return c;
        }

        void Close() { if (usage is not null && usage.MetersUsed > 0) ds.CoilUsages.Add(usage); usage = null; }

        foreach (var r in ds.Records.Where(r => r.MachineCode == "FORM-01").OrderBy(r => r.Start))
        {
            var order = orders[r.OrderCode];
            var need = (r.GoodQty + r.ScrapQty) * order.LengthM;
            var t = r.Start;
            var span = (r.End - r.Start).TotalSeconds;
            if (coil is null || Math.Abs(coil.ThicknessMm - order.WallThicknessMm) > 1e-9 || usage?.OrderCode != r.OrderCode && coil.WidthMm != Math.Round(Math.PI * (order.OuterDiameterMm - order.WallThicknessMm), 1))
            {
                Close();
                coil = NewCoil(order, r.Start);
            }
            while (need > 1e-6)
            {
                if (remaining <= 1e-6) { Close(); coil = NewCoil(order, t); }
                if (usage is null || usage.CoilId != coil!.CoilId || usage.OrderCode != r.OrderCode)
                {
                    Close();
                    usage = new CoilUsage { Id = usageId++, CoilId = coil!.CoilId, OrderCode = r.OrderCode, Start = t, End = t };
                }
                var take = Math.Min(need, remaining);
                var seconds = span * take / Math.Max(1e-9, (r.GoodQty + r.ScrapQty) * order.LengthM);
                t = t.AddSeconds(Math.Round(seconds));
                if (t > r.End) t = r.End;
                usage.MetersUsed = Math.Round(usage.MetersUsed + take, 1);
                usage.End = t;
                remaining -= take;
                need -= take;
            }
        }
        Close();
    }

    public static void AddMeasurements(SimulationDataset ds, SimulatorOptions o)
    {
        var rng = new Random(o.Seed + 202);
        var orders = ds.Orders.ToDictionary(x => x.Code);
        var cutRecords = ds.Records.Where(r => r.MachineCode == "CUT-01").OrderBy(r => r.Start).ToList();
        var cutStops = ds.Downtimes.Where(d => d.MachineCode == "CUT-01").ToList();
        // Scripted drift: after this morning's preventive maintenance on the forming mill, the diameter creeps up.
        var driftStart = new DateTimeOffset(o.SimulatedNow.UtcDateTime.Date, TimeSpan.Zero).AddHours(6).AddMinutes(30);
        const double driftPerMinute = 0.00062;
        long id = 1;

        for (var t = o.HistoryStart.AddMinutes(30); t < o.SimulatedNow; t = t.AddMinutes(30))
        {
            if (cutStops.Any(d => d.Start <= t && (d.End ?? o.SimulatedNow) > t)) continue;
            var rec = cutRecords.LastOrDefault(r => r.Start <= t && r.End > t);
            if (rec is null) continue;
            var order = orders[rec.OrderCode];
            // Box-Muller normal noise.
            var u1 = 1.0 - rng.NextDouble();
            var u2 = rng.NextDouble();
            var noise = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2) * OdSigmaMm;
            var drift = o.ScriptedWeldIncident && t > driftStart ? (t - driftStart).TotalMinutes * driftPerMinute : 0;
            ds.Measurements.Add(new QualityMeasurement
            {
                Id = id++,
                MachineCode = "CUT-01",
                OrderCode = order.Code,
                Characteristic = "OD",
                MeasuredAt = t,
                NominalMm = order.OuterDiameterMm,
                ToleranceMm = OdToleranceMm,
                ValueMm = Math.Round(order.OuterDiameterMm + noise + drift, 3),
            });
        }
    }
}

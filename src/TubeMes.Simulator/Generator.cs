using TubeMes.Domain;

namespace TubeMes.Simulator;

public sealed record SimulatorOptions
{
    public int Seed { get; init; } = 42;
    public DateTimeOffset HistoryStart { get; init; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    /// <summary>Fixed plant clock. "Yesterday" for the demo is the day before this.</summary>
    public DateTimeOffset SimulatedNow { get; init; } = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    /// <summary>Inject the scripted weld problem on the day before SimulatedNow.</summary>
    public bool ScriptedWeldIncident { get; init; } = true;
}

/// <summary>
/// Deterministic minute-by-minute simulation of a 3-machine tube line.
/// Same options => byte-identical dataset. Each machine runs, stops and makes scrap on its own;
/// the line moves to the next order when the cut-off saw has cut enough good tubes.
/// </summary>
public static class Generator
{
    private sealed record Product(string Code, double OdMm, double WallMm, double LengthM);

    private static readonly Product[] Products =
    [
        new("RT-25.4x1.2-6.0", 25.4, 1.2, 6.0),
        new("RT-38.1x1.5-6.0", 38.1, 1.5, 6.0),
        new("RT-50.8x1.5-6.0", 50.8, 1.5, 6.0),
        new("RT-50.8x2.0-3.0", 50.8, 2.0, 3.0),
        new("RT-63.5x2.0-6.0", 63.5, 2.0, 6.0),
        new("RT-76.2x2.5-6.0", 76.2, 2.5, 6.0),
    ];

    // Random stop profile per machine: (reason code or null for unclassified, weight, min minutes, max minutes)
    private static readonly Dictionary<string, (string? Reason, int Weight, int Min, int Max)[]> StopProfiles = new()
    {
        ["FORM-01"] = [("STRIP_JAM", 5, 4, 15), ("ROLL_MISALIGNMENT", 2, 10, 30), ("MATERIAL_SHORTAGE", 3, 10, 40), ("OPERATOR_UNAVAILABLE", 2, 5, 15), (null, 3, 2, 6)],
        ["WELD-01"] = [("COOLING_WATER_LOW", 3, 5, 20), ("WELD_POWER_FAULT", 2, 5, 25), ("IMPEDER_FAILURE", 1, 10, 25), ("QUALITY_HOLD", 2, 10, 30), (null, 3, 2, 6)],
        ["CUT-01"] = [("CONVEYOR_JAM", 5, 3, 12), ("SAW_BLADE_CHANGE", 3, 8, 15), ("OPERATOR_UNAVAILABLE", 1, 5, 15), (null, 3, 2, 6)],
    };

    private static readonly Dictionary<string, double> BaseScrapRate = new() { ["FORM-01"] = 0.005, ["WELD-01"] = 0.010, ["CUT-01"] = 0.004 };
    private static readonly Dictionary<string, int> PmHour = new() { ["FORM-01"] = 6, ["WELD-01"] = 7, ["CUT-01"] = 8 };
    private const double StopProbabilityPerMinute = 1.0 / 150; // about one random stop every 2.5 h of running

    private sealed class MachineSim
    {
        public required Machine Machine;
        public string? StopReason;          // current stop reason (null = unclassified)
        public bool Stopped;
        public int StopMinutesLeft;
        public DateTimeOffset StopStart;
        public DateTimeOffset StateSince;
        public double SpeedFactor = 0.92;
        public double PendingOutput;        // fractional tubes carried between minutes
        public int HourGood, HourScrap;
        public string? HourOrder;
        public DateTimeOffset HourStart;
    }

    public static SimulationDataset Generate(SimulatorOptions? options = null)
    {
        var o = options ?? new SimulatorOptions();
        if (o.SimulatedNow <= o.HistoryStart) throw new ArgumentException("SimulatedNow must be after HistoryStart.");
        var rng = new Random(o.Seed);
        var ds = new SimulationDataset
        {
            Seed = o.Seed,
            SimulatedNow = o.SimulatedNow,
            HistoryStart = o.HistoryStart,
            Machines = Catalog.Machines.Select(Clone).ToList(),
            Reasons = Catalog.Reasons.Select(Clone).ToList(),
        };

        // Orders: enough to cover the history, plus a released queue.
        var orders = new List<ProductionOrder>();
        var orderSeq = 1;
        ProductionOrder NewOrder(OrderStatus status, DateTimeOffset createdAt)
        {
            var p = Products[rng.Next(Products.Length)];
            var qty = rng.Next(40, 91) * 100; // 4,000 - 9,000 tubes
            var order = new ProductionOrder
            {
                Code = $"PO-{orderSeq++:D4}",
                Product = p.Code,
                OuterDiameterMm = p.OdMm,
                WallThicknessMm = p.WallMm,
                LengthM = p.LengthM,
                QuantityPlanned = qty,
                Priority = rng.Next(2, 5),
                Status = status,
                CreatedAt = createdAt,
                DueAt = createdAt.AddDays(rng.Next(3, 8)),
            };
            orders.Add(order);
            return order;
        }

        var sims = ds.Machines.Select(m => new MachineSim { Machine = m, StateSince = o.HistoryStart, HourStart = o.HistoryStart }).ToList();
        var openEvents = new Dictionary<string, DowntimeEvent>();
        long recordId = 1, eventId = 1;

        var current = NewOrder(OrderStatus.InProgress, o.HistoryStart.AddDays(-2));
        current.StartedAt = o.HistoryStart;
        var cutGoodForOrder = 0;
        string? lastProduct = null;
        var changeoverPending = new HashSet<string>();

        var incidentDay = o.SimulatedNow.UtcDateTime.Date.AddDays(-1);
        var incidentStops = new Dictionary<DateTime, int>
        {
            [incidentDay.AddHours(14).AddMinutes(10)] = 35,
            [incidentDay.AddHours(16).AddMinutes(20)] = 40,
            [incidentDay.AddHours(18).AddMinutes(5)] = 30,
            [incidentDay.AddHours(20).AddMinutes(30)] = 45,
        };

        void StartStop(MachineSim s, DateTimeOffset t, string? reason, int minutes)
        {
            s.Stopped = true;
            s.StopReason = reason;
            s.StopMinutesLeft = minutes;
            s.StopStart = t;
            s.StateSince = t;
            openEvents[s.Machine.Code] = new DowntimeEvent
            {
                Id = eventId++,
                MachineCode = s.Machine.Code,
                Start = t,
                ReasonCode = reason,
                Note = null,
            };
        }

        void EndStop(MachineSim s, DateTimeOffset t)
        {
            var ev = openEvents[s.Machine.Code];
            ev.End = t;
            ds.Downtimes.Add(ev);
            openEvents.Remove(s.Machine.Code);
            s.Stopped = false;
            s.StateSince = t;
        }

        void FlushHour(MachineSim s, DateTimeOffset end)
        {
            if (s.HourOrder is not null && (s.HourGood + s.HourScrap) > 0)
            {
                ds.Records.Add(new ProductionRecord
                {
                    Id = recordId++,
                    MachineCode = s.Machine.Code,
                    OrderCode = s.HourOrder,
                    Start = s.HourStart,
                    End = end,
                    GoodQty = s.HourGood,
                    ScrapQty = s.HourScrap,
                });
            }
            s.HourGood = 0; s.HourScrap = 0; s.HourStart = end; s.HourOrder = current.Code;
        }

        foreach (var s in sims) s.HourOrder = current.Code;

        for (var t = o.HistoryStart; t < o.SimulatedNow; t = t.AddMinutes(1))
        {
            var utc = t.UtcDateTime;
            var newHour = utc.Minute == 0;

            foreach (var s in sims)
            {
                if (newHour && t > o.HistoryStart) FlushHour(s, t);
                if (newHour) s.SpeedFactor = 0.86 + rng.NextDouble() * 0.10; // 86-96% of ideal speed this hour

                // End a stop that has run its course.
                if (s.Stopped && s.StopMinutesLeft <= 0) EndStop(s, t);

                var code = s.Machine.Code;
                if (!s.Stopped)
                {
                    // Planned daily preventive maintenance, 30 minutes.
                    if (utc.Hour == PmHour[code] && utc.Minute == 0)
                        StartStop(s, t, "PREVENTIVE_MAINTENANCE", 30);
                    // Changeover when the tube size changed.
                    else if (code == "FORM-01" && changeoverPending.Remove(code))
                        StartStop(s, t, "ROLL_CHANGE", 40 + rng.Next(0, 21));
                    else if (code == "CUT-01" && changeoverPending.Remove(code))
                        StartStop(s, t, "LENGTH_SETUP", 10 + rng.Next(0, 6));
                    // Scripted weld incident on "yesterday".
                    else if (o.ScriptedWeldIncident && code == "WELD-01" && incidentStops.TryGetValue(utc, out var mins))
                        StartStop(s, t, "IMPEDER_FAILURE", mins);
                    else if (rng.NextDouble() < StopProbabilityPerMinute)
                    {
                        var profile = StopProfiles[code];
                        var pick = rng.Next(profile.Sum(p => p.Weight));
                        foreach (var p in profile)
                        {
                            if (pick < p.Weight) { StartStop(s, t, p.Reason, rng.Next(p.Min, p.Max + 1)); break; }
                            pick -= p.Weight;
                        }
                    }
                }

                if (s.Stopped)
                {
                    s.StopMinutesLeft--;
                    continue;
                }

                // Running: produce at ideal rate x speed factor.
                s.PendingOutput += 60.0 / s.Machine.IdealCycleTimeSeconds * s.SpeedFactor;
                var made = (int)s.PendingOutput;
                s.PendingOutput -= made;
                var scrapRate = BaseScrapRate[code];
                if (o.ScriptedWeldIncident && code == "WELD-01" && utc.Date == incidentDay && utc.Hour >= 14 && utc.Hour < 22)
                    scrapRate = 0.06; // seam defects while the impeder was failing
                var scrap = 0;
                for (var k = 0; k < made; k++) if (rng.NextDouble() < scrapRate) scrap++;
                s.HourGood += made - scrap;
                s.HourScrap += scrap;
                s.HourOrder ??= current.Code;
                if (code == "CUT-01") cutGoodForOrder += made - scrap;
            }

            // Order completion, judged on good tubes from the cut-off saw.
            if (cutGoodForOrder >= current.QuantityPlanned)
            {
                var done = t.AddMinutes(1);
                current.Status = OrderStatus.Completed;
                current.CompletedAt = done;
                foreach (var s in sims)
                {
                    // Close the partial hour for the finished order so records stay one-order-per-row.
                    if (s.HourGood + s.HourScrap > 0)
                    {
                        ds.Records.Add(new ProductionRecord
                        {
                            Id = recordId++, MachineCode = s.Machine.Code, OrderCode = s.HourOrder!,
                            Start = s.HourStart, End = done, GoodQty = s.HourGood, ScrapQty = s.HourScrap,
                        });
                    }
                    s.HourGood = 0; s.HourScrap = 0; s.HourStart = done;
                }
                lastProduct = current.Product;
                current = NewOrder(OrderStatus.InProgress, done.AddDays(-rng.Next(1, 4)));
                current.StartedAt = done;
                foreach (var s in sims) s.HourOrder = current.Code;
                cutGoodForOrder = 0;
                if (current.Product != lastProduct) { changeoverPending.Add("FORM-01"); changeoverPending.Add("CUT-01"); }
            }
        }

        foreach (var s in sims) FlushHour(s, o.SimulatedNow);

        // Scripted "now": the welder is stopped with an unclassified stop, so the demo has something to classify.
        var weld = sims.Single(s => s.Machine.Code == "WELD-01");
        if (o.ScriptedWeldIncident)
        {
            var stopAt = o.SimulatedNow.AddMinutes(-12);
            // Remove the share of output the welder "made" after stopAt from its last hourly record.
            var last = ds.Records.Last(r => r.MachineCode == "WELD-01");
            var share = (last.End - stopAt).TotalMinutes / (last.End - last.Start).TotalMinutes;
            if (share is > 0 and <= 1)
            {
                last.GoodQty -= (int)Math.Round(last.GoodQty * share);
                last.ScrapQty -= (int)Math.Round(last.ScrapQty * share);
            }
            // Cut any weld stop that runs past stopAt so stops never overlap.
            if (openEvents.Remove("WELD-01", out var open) && open.Start < stopAt)
            {
                open.End = stopAt;
                ds.Downtimes.Add(open);
            }
            ds.Downtimes.RemoveAll(d => d.MachineCode == "WELD-01" && d.Start >= stopAt);
            foreach (var d in ds.Downtimes.Where(d => d.MachineCode == "WELD-01" && d.End > stopAt)) d.End = stopAt;
            weld.Stopped = true;
            weld.StateSince = stopAt;
            openEvents["WELD-01"] = new DowntimeEvent { Id = eventId++, MachineCode = "WELD-01", Start = stopAt, ReasonCode = null };
        }

        // Stops still running at "now" stay open (End = null).
        foreach (var ev in openEvents.Values) ds.Downtimes.Add(ev);
        ds.Downtimes = ds.Downtimes.OrderBy(d => d.Id).ToList();

        foreach (var s in sims)
        {
            ds.Statuses.Add(new MachineStatus
            {
                MachineCode = s.Machine.Code,
                State = openEvents.ContainsKey(s.Machine.Code) ? MachineState.Stopped : MachineState.Running,
                Since = s.StateSince,
                CurrentOrderCode = current.Code,
                OpenDowntimeEventId = openEvents.TryGetValue(s.Machine.Code, out var e) ? e.Id : null,
            });
        }

        // Queue of released orders waiting for the line, plus two planned ones.
        for (var k = 0; k < 6; k++) NewOrder(OrderStatus.Released, o.SimulatedNow.AddHours(-rng.Next(2, 72)));
        for (var k = 0; k < 2; k++) NewOrder(OrderStatus.Planned, o.SimulatedNow.AddHours(-rng.Next(1, 24)));

        ds.Orders = orders;
        QualityData.AddCoils(ds, o);
        QualityData.AddMeasurements(ds, o);
        return ds;
    }

    private static Machine Clone(Machine m) => new() { Code = m.Code, Name = m.Name, Type = m.Type, IdealCycleTimeSeconds = m.IdealCycleTimeSeconds };
    private static DowntimeReason Clone(DowntimeReason r) => new() { Code = r.Code, Description = r.Description, Category = r.Category, AppliesTo = r.AppliesTo };
}

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TubeMes.Api.Data;
using TubeMes.Domain;

namespace TubeMes.Api;

/// <summary>MES views beyond plain OEE: machine timeline (Gantt), shift report, SPC chart and lot genealogy.</summary>
public sealed class Industry(MesDb db, PlantClock clock, Queries queries)
{
    public static readonly string[] ShiftNames = ["A", "B", "C"];

    // ------------------------------------------------------------------ timeline

    public async Task<object> TimelineAsync(string? machineCode, string? from, string? to, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var (f, t) = Periods.Parse(from, to, plant.SimulatedNow, plant.HistoryStart);
        if (t - f > TimeSpan.FromDays(2))
            throw ApiException.BadRequest("PERIOD_TOO_LONG", "The timeline covers at most 2 days.", "to", hint: "Ask for one shift or one day at a time.");
        var machines = await queries.ResolveMachinesAsync(machineCode, ct);
        var codes = machines.Select(m => m.Code).ToList();
        var reasons = await db.Reasons.AsNoTracking().ToDictionaryAsync(r => r.Code, ct);
        var events = await db.Downtimes.AsNoTracking().Where(e => codes.Contains(e.MachineCode) && e.Start < t && (e.End == null || e.End > f)).ToListAsync(ct);
        var records = await db.Records.AsNoTracking().Where(r => codes.Contains(r.MachineCode) && r.Start < t && r.End > f).ToListAsync(ct);

        return new
        {
            as_of = plant.SimulatedNow,
            period = new { from = f, to = t },
            machines = machines.Select(m =>
            {
                var segs = Segments(m.Code, f, t, events, records, reasons, plant.SimulatedNow);
                return new
                {
                    machine_code = m.Code,
                    running_minutes = Math.Round(segs.Where(s => s.Kind == "RUN").Sum(s => s.Minutes), 1),
                    stopped_minutes = Math.Round(segs.Where(s => s.Kind == "STOP").Sum(s => s.Minutes), 1),
                    segments = segs,
                };
            }),
        };
    }

    public sealed record Segment(string Kind, DateTimeOffset Start, DateTimeOffset End, double Minutes, string? OrderCode,
        long? EventId, string? ReasonCode, DowntimeCategory? Category);

    public static List<Segment> Segments(string machine, DateTimeOffset f, DateTimeOffset t, List<DowntimeEvent> events,
        List<ProductionRecord> records, Dictionary<string, DowntimeReason> reasons, DateTimeOffset now)
    {
        var stops = events.Where(e => e.MachineCode == machine)
            .Select(e => (S: e.Start < f ? f : e.Start, E: (e.End ?? now) > t ? t : (e.End ?? now), e))
            .Where(x => x.E > x.S).OrderBy(x => x.S).ToList();
        // Order intervals from the production records, merged when the same order continues.
        var orderSpans = new List<(DateTimeOffset S, DateTimeOffset E, string Order)>();
        foreach (var r in records.Where(r => r.MachineCode == machine).OrderBy(r => r.Start))
        {
            var s = r.Start < f ? f : r.Start; var e = r.End > t ? t : r.End;
            if (e <= s) continue;
            if (orderSpans.Count > 0 && orderSpans[^1].Order == r.OrderCode && orderSpans[^1].E >= s)
                orderSpans[^1] = (orderSpans[^1].S, e > orderSpans[^1].E ? e : orderSpans[^1].E, r.OrderCode);
            else orderSpans.Add((s, e, r.OrderCode));
        }
        var result = new List<Segment>();
        foreach (var (s, e, order) in orderSpans)
        {
            var cursor = s;
            foreach (var st in stops.Where(x => x.S < e && x.E > s))
            {
                if (st.S > cursor) result.Add(Run(cursor, st.S, order));
                if (st.E > cursor) cursor = st.E;
            }
            if (cursor < e) result.Add(Run(cursor, e, order));
        }
        foreach (var (s, e, ev) in stops)
        {
            DowntimeCategory cat = ev.ReasonCode is not null && reasons.TryGetValue(ev.ReasonCode, out var r) ? r.Category : DowntimeCategory.Unplanned;
            result.Add(new Segment("STOP", s, e, Math.Round((e - s).TotalMinutes, 1), null, ev.Id, ev.ReasonCode, cat));
        }
        return result.OrderBy(x => x.Start).ThenBy(x => x.Kind).ToList();

        static Segment Run(DateTimeOffset a, DateTimeOffset b, string o) => new("RUN", a, b, Math.Round((b - a).TotalMinutes, 1), o, null, null, null);
    }

    // ------------------------------------------------------------------ shift report

    public static (DateTimeOffset Start, string Name) ShiftOf(DateTimeOffset t) => (Shifts.StartOf(t), Shifts.NameAt(t));

    public static DateTimeOffset ShiftStart(DateTime date, string shift) => shift switch
    {
        "A" => new DateTimeOffset(date, TimeSpan.Zero).AddHours(6),
        "B" => new DateTimeOffset(date, TimeSpan.Zero).AddHours(14),
        _ => new DateTimeOffset(date, TimeSpan.Zero).AddHours(22),
    };

    public static string LotCode(string order, DateTimeOffset shiftStart, string shift) => $"{order}-{shiftStart.UtcDateTime:yyyyMMdd}-{shift}";

    public async Task<object> ShiftReportAsync(string? date, string? shift, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        DateTimeOffset start; string name;
        if (string.IsNullOrWhiteSpace(date) && string.IsNullOrWhiteSpace(shift))
        {
            (start, name) = ShiftOf(plant.SimulatedNow);
            start = start.AddHours(-8); // last completed shift
            name = Shifts.NameAt(start);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(shift) || !ShiftNames.Contains(shift.Trim().ToUpperInvariant()))
                throw ApiException.BadRequest("INVALID_SHIFT", "'shift' must be A (06-14), B (14-22) or C (22-06, starts on 'date').", "shift", ShiftNames);
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                throw ApiException.BadRequest("INVALID_DATE", "'date' must be yyyy-MM-dd: the day the shift starts.", "date");
            name = shift.Trim().ToUpperInvariant();
            start = ShiftStart(d, name);
        }
        var end = start.AddHours(8);
        if (start >= plant.SimulatedNow)
            throw ApiException.BadRequest("PERIOD_IN_FUTURE", $"Shift {name} starting {start:yyyy-MM-dd HH:mm} UTC has not started yet at the plant clock ({plant.SimulatedNow:yyyy-MM-dd HH:mm} UTC).", "date");
        if (end <= plant.HistoryStart)
            throw ApiException.BadRequest("PERIOD_BEFORE_HISTORY", $"There is no data before {plant.HistoryStart:O}.", "date");
        var to = end > plant.SimulatedNow ? plant.SimulatedNow : end;
        var from = start < plant.HistoryStart ? plant.HistoryStart : start;

        var machines = await queries.ResolveMachinesAsync(null, ct);
        var data = await queries.LoadAsync(machines, from, to, ct);
        var cut = data.Records.Where(r => r.MachineCode == "CUT-01").ToList();
        var holds = await db.Holds.AsNoTracking().ToDictionaryAsync(h => h.LotCode, ct);
        var spcViolations = await SpcCoreAsync("CUT-01", from, to, ct) is { } spc ? spc.Violations : [];

        return new
        {
            shift = name,
            period = new { from, to },
            in_progress = end > plant.SimulatedNow,
            machines = machines.Select(m =>
            {
                var ev = data.Events.Where(e => e.MachineCode == m.Code).ToList();
                return new
                {
                    machine_code = m.Code,
                    oee = Queries.Compute(m, from, to, data),
                    stops = ev.Count,
                    unclassified_stops = ev.Count(e => e.ReasonCode is null),
                    top_causes = ev.Where(e => Queries.Category(e, data.Reasons) == DowntimeCategory.Unplanned)
                        .GroupBy(e => e.ReasonCode ?? "UNCLASSIFIED")
                        .Select(g => new { reason_code = g.Key, minutes = Math.Round(g.Sum(e => Intervals.Overlap(e.Start, e.End ?? plant.SimulatedNow, from, to).TotalMinutes), 1), events = g.Count() })
                        .OrderByDescending(x => x.minutes).Take(3),
                };
            }),
            lots = cut.GroupBy(r => r.OrderCode).Select(g => new
            {
                lot_code = LotCode(g.Key, start, name),
                on_hold = holds.ContainsKey(LotCode(g.Key, start, name)),
                order_code = g.Key,
                good_qty = g.Sum(r => r.GoodQty),
                scrap_qty = g.Sum(r => r.ScrapQty),
                unit = "tubes",
            }),
            quality = new { characteristic = "OD at CUT-01", violations = spcViolations },
            note = "Quantities per lot are good tubes counted at the cut-off saw. Lot = order x shift.",
        };
    }

    // ------------------------------------------------------------------ SPC

    public sealed record SpcResult(SpcStats Stats, List<object> Violations, List<QualityMeasurement> Points, int OutOfSpec);

    private async Task<SpcResult?> SpcCoreAsync(string machine, DateTimeOffset f, DateTimeOffset t, CancellationToken ct)
    {
        var pts = await db.Measurements.AsNoTracking()
            .Where(m => m.MachineCode == machine && m.Characteristic == "OD" && m.MeasuredAt >= f && m.MeasuredAt < t)
            .OrderBy(m => m.MeasuredAt).ToListAsync(ct);
        if (pts.Count < 2) return null;
        var dev = pts.Select(p => p.ValueMm - p.NominalMm).ToList();
        var stats = Spc.Stats(dev, pts[0].ToleranceMm);
        var violations = Spc.Violations(dev, stats)
            .Select(v => (object)new { at = pts[v.Index].MeasuredAt, rule = v.Rule, v.Description, deviation_mm = Math.Round(dev[v.Index], 3), order_code = pts[v.Index].OrderCode })
            .ToList();
        return new SpcResult(stats, violations, pts, dev.Count(d => Math.Abs(d) > pts[0].ToleranceMm));
    }

    public async Task<object> SpcAsync(string? machineCode, string? characteristic, string? from, string? to, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var (f, t) = Periods.Parse(from, to, plant.SimulatedNow, plant.HistoryStart);
        var machine = string.IsNullOrWhiteSpace(machineCode) ? "CUT-01" : machineCode.Trim().ToUpperInvariant();
        if (machine != "CUT-01")
            throw ApiException.BadRequest("NO_MEASUREMENTS", $"Only CUT-01 has in-line measurements (outer diameter at the cut-off saw).", "machine_code", ["CUT-01"]);
        if (!string.IsNullOrWhiteSpace(characteristic) && !string.Equals(characteristic.Trim(), "OD", StringComparison.OrdinalIgnoreCase))
            throw ApiException.BadRequest("UNKNOWN_CHARACTERISTIC", $"Characteristic '{characteristic}' is not measured.", "characteristic", ["OD"]);
        var r = await SpcCoreAsync(machine, f, t, ct)
            ?? throw ApiException.BadRequest("TOO_FEW_SAMPLES", "Fewer than 2 measurements in this period.", "from", hint: "Use a longer period; samples are taken every 30 minutes while the saw runs.");
        var s = r.Stats;
        return new
        {
            as_of = plant.SimulatedNow,
            period = new { from = f, to = t },
            machine_code = machine,
            characteristic = "OD",
            definition = "Individuals (I-MR) chart of outer-diameter deviation from the product's nominal, in mm. Control limits = mean ± 3 sigma, sigma = average moving range / 1.128. Spec limits = ± tolerance. Rules: BEYOND_3_SIGMA, RUN_OF_8.",
            samples = s.Samples,
            mean_deviation_mm = Math.Round(s.Mean, 4),
            sigma_mm = Math.Round(s.SigmaWithin, 4),
            ucl_mm = Math.Round(s.Ucl, 4),
            lcl_mm = Math.Round(s.Lcl, 4),
            usl_mm = s.Usl,
            lsl_mm = s.Lsl,
            cpk = s.Cpk is null ? (double?)null : Math.Round(s.Cpk.Value, 2),
            out_of_spec = r.OutOfSpec,
            in_control = r.Violations.Count == 0,
            violations = r.Violations,
            points = r.Points.Select(p => new { at = p.MeasuredAt, order_code = p.OrderCode, nominal_mm = p.NominalMm, value_mm = p.ValueMm, deviation_mm = Math.Round(p.ValueMm - p.NominalMm, 3) }),
        };
    }

    // ------------------------------------------------------------------ genealogy

    public async Task<object> TraceAsync(string? orderCode, string? coilId, string? lotCode, CancellationToken ct)
    {
        var given = new[] { orderCode, coilId, lotCode }.Count(x => !string.IsNullOrWhiteSpace(x));
        if (given != 1)
            throw ApiException.BadRequest("ONE_KEY_REQUIRED", "Give exactly one of order_code, coil_id or lot_code.", "order_code",
                hint: "Examples: order_code=PO-0035, coil_id=C-0310, lot_code=PO-0035-20260114-C.");
        var plant = await clock.GetAsync(ct);
        var coils = await db.Coils.AsNoTracking().ToDictionaryAsync(c => c.CoilId, ct);
        var holds = await db.Holds.AsNoTracking().ToDictionaryAsync(h => h.LotCode, ct);

        object CoilInfo(Coil c) => new { coil_id = c.CoilId, heat_number = c.HeatNumber, supplier = c.Supplier, thickness_mm = c.ThicknessMm, width_mm = c.WidthMm, length_m = c.LengthM, weight_kg = c.WeightKg, received_at = c.ReceivedAt };

        async Task<List<object>> LotsAsync(string order, DateTimeOffset? from = null, DateTimeOffset? to = null)
        {
            var recs = await db.Records.AsNoTracking().Where(r => r.MachineCode == "CUT-01" && r.OrderCode == order).ToListAsync(ct);
            if (from is not null) recs = recs.Where(r => r.End > from && r.Start < to).ToList();
            return recs.GroupBy(r => Shifts.StartOf(r.Start)).OrderBy(g => g.Key).Select(g => (object)new
            {
                lot_code = LotCode(order, g.Key, Shifts.NameAt(g.Key)),
                on_hold = holds.ContainsKey(LotCode(order, g.Key, Shifts.NameAt(g.Key))),
                shift_start = g.Key,
                good_qty = g.Sum(r => r.GoodQty),
                scrap_qty = g.Sum(r => r.ScrapQty),
            }).ToList();
        }

        if (!string.IsNullOrWhiteSpace(orderCode))
        {
            var code = orderCode.Trim().ToUpperInvariant();
            var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Code == code, ct)
                ?? throw ApiException.NotFound("UNKNOWN_ORDER", $"Order '{orderCode}' does not exist.", "order_code");
            var usage = await db.CoilUsages.AsNoTracking().Where(u => u.OrderCode == code).OrderBy(u => u.Start).ToListAsync(ct);
            return new
            {
                order_code = code, product = order.Product, status = order.Status,
                coils = usage.Select(u => new { coil = CoilInfo(coils[u.CoilId]), meters_used = u.MetersUsed, start = u.Start, end = u.End }),
                heats = usage.Select(u => coils[u.CoilId].HeatNumber).Distinct(),
                lots = await LotsAsync(code),
            };
        }
        if (!string.IsNullOrWhiteSpace(coilId))
        {
            var id = coilId.Trim().ToUpperInvariant();
            if (!coils.TryGetValue(id, out var coil))
                throw ApiException.NotFound("UNKNOWN_COIL", $"Coil '{coilId}' does not exist.", "coil_id", hint: "Coil ids look like C-0310; trace an order to find them.");
            var usage = await db.CoilUsages.AsNoTracking().Where(u => u.CoilId == id).OrderBy(u => u.Start).ToListAsync(ct);
            var lots = new List<object>();
            foreach (var u in usage) lots.AddRange(await LotsAsync(u.OrderCode, u.Start, u.End));
            var sameHeat = coils.Values.Where(c => c.HeatNumber == coil.HeatNumber && c.CoilId != id).Select(c => c.CoilId).OrderBy(x => x);
            return new
            {
                coil = CoilInfo(coil),
                meters_used = Math.Round(usage.Sum(u => u.MetersUsed), 1),
                used_in = usage.Select(u => new { order_code = u.OrderCode, meters_used = u.MetersUsed, start = u.Start, end = u.End }),
                affected_lots = lots,
                other_coils_same_heat = sameHeat,
                note = "Affected lots are the order x shift lots produced while this coil was on the forming mill.",
            };
        }
        var parts = lotCode!.Trim().ToUpperInvariant().Split('-');
        if (parts.Length != 4 || !DateTime.TryParseExact(parts[2], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || !ShiftNames.Contains(parts[3]))
            throw ApiException.BadRequest("INVALID_LOT_CODE", $"'{lotCode}' is not a lot code.", "lot_code", hint: "Lot code = ORDER-yyyyMMdd-SHIFT, using the date the shift starts, e.g. PO-0035-20260114-C.");
        var lotOrder = $"{parts[0]}-{parts[1]}";
        var ss = ShiftStart(day, parts[3]);
        var se = ss.AddHours(8);
        var lotRecs = await db.Records.AsNoTracking().Where(r => r.MachineCode == "CUT-01" && r.OrderCode == lotOrder && r.Start >= ss && r.Start < se).ToListAsync(ct);
        if (lotRecs.Count == 0)
            throw ApiException.NotFound("UNKNOWN_LOT", $"No tubes of {lotOrder} were cut in shift {parts[3]} starting {ss:yyyy-MM-dd HH:mm} UTC.", "lot_code",
                hint: "List the lots of the order first (trace with order_code).");
        var lotUsage = await db.CoilUsages.AsNoTracking().Where(u => u.OrderCode == lotOrder && u.Start < se && u.End > ss).OrderBy(u => u.Start).ToListAsync(ct);
        string? coilNote = null;
        if (lotUsage.Count == 0)
        {
            // The simulated machines have no buffer between them, so the saw can cut tubes of an order while the
            // forming mill is not running it (e.g. during a roll change). Attribute them to the nearest coil of the order.
            var orderUsage = await db.CoilUsages.AsNoTracking().Where(u => u.OrderCode == lotOrder).OrderBy(u => u.Start).ToListAsync(ct);
            var nearest = orderUsage.LastOrDefault(u => u.Start < se) ?? orderUsage.FirstOrDefault();
            if (nearest is not null) lotUsage = [nearest];
            coilNote = "No coil of this order was on the forming mill during this shift (the simulated machines have no buffer between them), so the tubes are attributed to the nearest coil of the order.";
        }
        var meas = await db.Measurements.AsNoTracking().Where(m => m.OrderCode == lotOrder && m.MeasuredAt >= ss && m.MeasuredAt < se).ToListAsync(ct);
        return new
        {
            lot_code = LotCode(lotOrder, ss, parts[3]),
            on_hold = holds.ContainsKey(LotCode(lotOrder, ss, parts[3])),
            hold = holds.TryGetValue(LotCode(lotOrder, ss, parts[3]), out var h) ? new { reason = h.Reason, held_at = h.HeldAt, held_by = h.HeldBy, approved_by = h.ApprovedBy } : null,
            order_code = lotOrder,
            shift_start = ss,
            good_qty = lotRecs.Sum(r => r.GoodQty),
            scrap_qty = lotRecs.Sum(r => r.ScrapQty),
            coils = lotUsage.Select(u => new { coil = CoilInfo(coils[u.CoilId]), meters_used_by_order = u.MetersUsed, start = u.Start, end = u.End }),
            od_measurements = new
            {
                samples = meas.Count,
                max_abs_deviation_mm = meas.Count == 0 ? (double?)null : Math.Round(meas.Max(m => Math.Abs(m.ValueMm - m.NominalMm)), 3),
                out_of_spec = meas.Count(m => Math.Abs(m.ValueMm - m.NominalMm) > m.ToleranceMm),
            },
            note = coilNote,
        };
    }
}

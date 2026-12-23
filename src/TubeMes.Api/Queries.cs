using Microsoft.EntityFrameworkCore;
using TubeMes.Api.Data;
using TubeMes.Domain;

namespace TubeMes.Api;

public sealed class Queries(MesDb db, PlantClock clock)
{
    public static readonly string[] Granularities = ["total", "day", "shift", "hour"];
    public static readonly string[] OrderFilters = ["queue", "in_progress", "released", "planned", "completed", "all"];

    public async Task<List<Machine>> ResolveMachinesAsync(string? machineCode, CancellationToken ct)
    {
        var machines = (await db.Machines.AsNoTracking().ToListAsync(ct)).OrderBy(m => m.Type).ToList(); // line order: forming, welding, cutting
        if (string.IsNullOrWhiteSpace(machineCode)) return machines;
        var m = machines.FirstOrDefault(x => string.Equals(x.Code, machineCode.Trim(), StringComparison.OrdinalIgnoreCase));
        return m is null
            ? throw ApiException.NotFound("UNKNOWN_MACHINE", $"Machine '{machineCode}' does not exist.", "machine_code", machines.Select(x => x.Code).ToList())
            : [m];
    }

    public async Task<object> MachineStatusAsync(string? machineCode, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var machines = await ResolveMachinesAsync(machineCode, ct);
        var codes = machines.Select(m => m.Code).ToList();
        var statuses = await db.Statuses.AsNoTracking().Where(s => codes.Contains(s.MachineCode)).ToListAsync(ct);
        var openIds = statuses.Where(s => s.OpenDowntimeEventId != null).Select(s => s.OpenDowntimeEventId!.Value).ToList();
        var openEvents = await db.Downtimes.AsNoTracking().Where(e => openIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        var reasons = await db.Reasons.AsNoTracking().ToDictionaryAsync(r => r.Code, ct);
        var hourStart = plant.SimulatedNow.AddHours(-1);
        var lastHour = await db.Records.AsNoTracking()
            .Where(r => codes.Contains(r.MachineCode) && r.Start >= hourStart && r.Start < plant.SimulatedNow)
            .GroupBy(r => r.MachineCode)
            .Select(g => new { g.Key, Good = g.Sum(r => r.GoodQty), Scrap = g.Sum(r => r.ScrapQty) })
            .ToDictionaryAsync(x => x.Key, ct);

        return new
        {
            as_of = plant.SimulatedNow,
            machines = machines.Select(m =>
            {
                var s = statuses.Single(x => x.MachineCode == m.Code);
                DowntimeEvent? ev = s.OpenDowntimeEventId is { } id && openEvents.TryGetValue(id, out var e) ? e : null;
                lastHour.TryGetValue(m.Code, out var lh);
                return new
                {
                    machine_code = m.Code,
                    machine_name = m.Name,
                    machine_type = m.Type,
                    state = s.State,
                    since = s.Since,
                    minutes_in_state = Math.Round((plant.SimulatedNow - s.Since).TotalMinutes, 1),
                    current_order_code = s.CurrentOrderCode,
                    open_downtime = ev is null ? null : new
                    {
                        event_id = ev.Id,
                        started = ev.Start,
                        reason_code = ev.ReasonCode,
                        reason_description = ev.ReasonCode is null ? "Not classified yet" : reasons[ev.ReasonCode].Description,
                    },
                    last_hour = new { good_qty = lh?.Good ?? 0, scrap_qty = lh?.Scrap ?? 0, unit = "tubes" },
                };
            }),
        };
    }

    public async Task<object> OrdersAsync(string? status, int? limit, CancellationToken ct)
    {
        var filter = string.IsNullOrWhiteSpace(status) ? "queue" : status.Trim().ToLowerInvariant();
        if (!OrderFilters.Contains(filter))
            throw ApiException.BadRequest("INVALID_STATUS", $"Unknown status filter '{status}'.", "status", OrderFilters);
        var take = limit ?? 20;
        if (take is < 1 or > 100)
            throw ApiException.BadRequest("INVALID_LIMIT", "'limit' must be between 1 and 100.", "limit");

        var plant = await clock.GetAsync(ct);
        IQueryable<ProductionOrder> q = db.Orders.AsNoTracking();
        q = filter switch
        {
            "queue" => q.Where(o => o.Status != OrderStatus.Completed),
            "in_progress" => q.Where(o => o.Status == OrderStatus.InProgress),
            "released" => q.Where(o => o.Status == OrderStatus.Released),
            "planned" => q.Where(o => o.Status == OrderStatus.Planned),
            "completed" => q.Where(o => o.Status == OrderStatus.Completed),
            _ => q,
        };
        var orders = await q.ToListAsync(ct);
        var sorted = filter == "completed"
            ? orders.OrderByDescending(o => o.CompletedAt).ToList()
            : QueueOrder(orders).ToList();

        var page = sorted.Take(take).ToList();
        var codes = page.Select(o => o.Code).ToList();
        var produced = await db.Records.AsNoTracking()
            .Where(r => r.MachineCode == "CUT-01" && codes.Contains(r.OrderCode))
            .GroupBy(r => r.OrderCode)
            .Select(g => new { g.Key, Good = g.Sum(r => r.GoodQty) })
            .ToDictionaryAsync(x => x.Key, x => x.Good, ct);

        var position = 0;
        return new
        {
            as_of = plant.SimulatedNow,
            filter,
            total_matching = sorted.Count,
            sort = filter == "completed" ? "completed_at desc" : "line sequence: in progress first, then released by priority (1 = highest) and due date, then planned",
            orders = page.Select(o => new
            {
                queue_position = o.Status == OrderStatus.Completed ? (int?)null : ++position,
                order_code = o.Code,
                product = o.Product,
                outer_diameter_mm = o.OuterDiameterMm,
                wall_thickness_mm = o.WallThicknessMm,
                length_m = o.LengthM,
                quantity_planned = o.QuantityPlanned,
                quantity_good_cut = produced.GetValueOrDefault(o.Code),
                unit = "tubes",
                priority = o.Priority,
                status = o.Status,
                due_at = o.DueAt,
                late = o.Status != OrderStatus.Completed ? plant.SimulatedNow > o.DueAt : o.CompletedAt > o.DueAt,
                started_at = o.StartedAt,
                completed_at = o.CompletedAt,
            }),
        };
    }

    public static IEnumerable<ProductionOrder> QueueOrder(IEnumerable<ProductionOrder> orders) => orders
        .OrderBy(o => o.Status switch { OrderStatus.InProgress => 0, OrderStatus.Released => 1, OrderStatus.Planned => 2, _ => 3 })
        .ThenBy(o => o.Priority).ThenBy(o => o.DueAt).ThenBy(o => o.Code);

    public async Task<object> OeeAsync(string? machineCode, string? from, string? to, string? granularity, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var g = string.IsNullOrWhiteSpace(granularity) ? "total" : granularity.Trim().ToLowerInvariant();
        if (!Granularities.Contains(g))
            throw ApiException.BadRequest("INVALID_GRANULARITY", $"Unknown granularity '{granularity}'.", "granularity", Granularities);
        var (f, t) = Periods.Parse(from, to, plant.SimulatedNow, plant.HistoryStart);
        if (g == "hour" && t - f > TimeSpan.FromDays(2))
            throw ApiException.BadRequest("PERIOD_TOO_LONG", "Hourly buckets are limited to 2 days.", "granularity", Granularities, "Use 'day' or 'shift' for longer periods.");
        var machines = await ResolveMachinesAsync(machineCode, ct);
        var data = await LoadAsync(machines, f, t, ct);

        var buckets = g == "total" ? [] : Buckets(f, t, g).ToList();
        return new
        {
            as_of = plant.SimulatedNow,
            period = new { from = f, to = t },
            granularity = g,
            definitions = "availability = run_minutes / planned_production_minutes; performance = ideal_cycle_time x total_qty / run time; quality = good_qty / total_qty; oee = availability x performance x quality. Ratios are 0..1. Quantities are tubes. Planned stops (preventive maintenance) are excluded from planned production time.",
            machines = machines.Select(m => new
            {
                machine_code = m.Code,
                machine_name = m.Name,
                ideal_cycle_time_seconds = m.IdealCycleTimeSeconds,
                total = Compute(m, f, t, data),
                buckets = buckets.Count == 0 ? null : buckets.Select(b => new { b.From, b.To, b.Label, oee = Compute(m, b.From, b.To, data) }),
            }),
        };
    }

    public async Task<object> TopCausesAsync(string? machineCode, string? from, string? to, int? top, bool includePlanned, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var n = top ?? 5;
        if (n is < 1 or > 20) throw ApiException.BadRequest("INVALID_TOP", "'top' must be between 1 and 20.", "top");
        var (f, t) = Periods.Parse(from, to, plant.SimulatedNow, plant.HistoryStart);
        var machines = await ResolveMachinesAsync(machineCode, ct);
        var data = await LoadAsync(machines, f, t, ct);

        var rows = data.Events
            .Select(e => new { e, Minutes = Intervals.Overlap(e.Start, e.End ?? plant.SimulatedNow, f, t).TotalMinutes, Cat = Category(e, data.Reasons) })
            .Where(x => x.Minutes > 0 && (includePlanned || x.Cat == DowntimeCategory.Unplanned))
            .ToList();
        var total = rows.Sum(x => x.Minutes);
        var causes = rows
            .GroupBy(x => x.e.ReasonCode ?? "UNCLASSIFIED")
            .Select(gr => new
            {
                reason_code = gr.Key,
                description = gr.Key == "UNCLASSIFIED" ? "Stop not classified by the operator yet" : data.Reasons[gr.Key].Description,
                category = gr.First().Cat,
                machines = gr.Select(x => x.e.MachineCode).Distinct().OrderBy(c => c).ToList(),
                events = gr.Count(),
                minutes = Math.Round(gr.Sum(x => x.Minutes), 1),
                share_of_total = total > 0 ? Math.Round(gr.Sum(x => x.Minutes) / total, 4) : 0,
            })
            .OrderByDescending(x => x.minutes).ThenBy(x => x.reason_code)
            .ToList();

        return new
        {
            as_of = plant.SimulatedNow,
            period = new { from = f, to = t },
            machine_codes = machines.Select(m => m.Code),
            included = includePlanned ? "planned and unplanned stops" : "unplanned stops only",
            total_downtime_minutes = Math.Round(total, 1),
            total_events = rows.Count,
            causes = causes.Take(n),
            other_causes_not_shown = Math.Max(0, causes.Count - n),
        };
    }

    public async Task<object> DowntimeEventsAsync(string? machineCode, string? from, string? to, bool unclassifiedOnly, int? limit, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var take = limit ?? 50;
        if (take is < 1 or > 200) throw ApiException.BadRequest("INVALID_LIMIT", "'limit' must be between 1 and 200.", "limit");
        var (f, t) = Periods.Parse(from, to, plant.SimulatedNow, plant.HistoryStart);
        var machines = await ResolveMachinesAsync(machineCode, ct);
        var data = await LoadAsync(machines, f, t, ct);
        var list = data.Events.Where(e => !unclassifiedOnly || e.ReasonCode is null).OrderByDescending(e => e.Start).ThenByDescending(e => e.Id).ToList();
        return new
        {
            as_of = plant.SimulatedNow,
            period = new { from = f, to = t },
            total_matching = list.Count,
            events = list.Take(take).Select(e => new
            {
                event_id = e.Id,
                machine_code = e.MachineCode,
                start = e.Start,
                end = e.End,
                ongoing = e.End is null,
                duration_minutes = Math.Round(((e.End ?? plant.SimulatedNow) - e.Start).TotalMinutes, 1),
                reason_code = e.ReasonCode,
                reason_description = e.ReasonCode is null ? null : data.Reasons[e.ReasonCode].Description,
                category = Category(e, data.Reasons),
                note = e.Note,
            }),
        };
    }

    public async Task<object> ReasonsAsync(string? machineCode, CancellationToken ct)
    {
        var machines = await ResolveMachinesAsync(machineCode, ct);
        var reasons = await db.Reasons.AsNoTracking().OrderBy(r => r.Category).ThenBy(r => r.Code).ToListAsync(ct);
        return new
        {
            machine_codes = machines.Select(m => m.Code),
            reasons = reasons
                .Where(r => machines.Any(m => Catalog.ReasonAppliesTo(r, m.Type)))
                .Select(r => new { reason_code = r.Code, r.Description, r.Category, applies_to = r.AppliesTo?.ToString() ?? "ALL" }),
        };
    }

    // ---------- helpers ----------

    public sealed record PeriodData(List<DowntimeEvent> Events, List<ProductionRecord> Records, Dictionary<string, DowntimeReason> Reasons, DateTimeOffset Now);

    public async Task<PeriodData> LoadAsync(List<Machine> machines, DateTimeOffset f, DateTimeOffset t, CancellationToken ct)
    {
        var plant = await clock.GetAsync(ct);
        var codes = machines.Select(m => m.Code).ToList();
        var events = await db.Downtimes.AsNoTracking()
            .Where(e => codes.Contains(e.MachineCode) && e.Start < t && (e.End == null || e.End > f))
            .ToListAsync(ct);
        var records = await db.Records.AsNoTracking()
            .Where(r => codes.Contains(r.MachineCode) && r.Start >= f && r.Start < t)
            .ToListAsync(ct);
        var reasons = await db.Reasons.AsNoTracking().ToDictionaryAsync(r => r.Code, ct);
        return new PeriodData(events, records, reasons, plant.SimulatedNow);
    }

    public static DowntimeCategory Category(DowntimeEvent e, Dictionary<string, DowntimeReason> reasons)
        => e.ReasonCode is not null && reasons.TryGetValue(e.ReasonCode, out var r) ? r.Category : DowntimeCategory.Unplanned;

    public static OeeResult Compute(Machine m, DateTimeOffset f, DateTimeOffset t, PeriodData d)
    {
        var end = t > d.Now ? d.Now : t;
        TimeSpan planned = TimeSpan.Zero, unplanned = TimeSpan.Zero;
        foreach (var e in d.Events.Where(e => e.MachineCode == m.Code))
        {
            var overlap = Intervals.Overlap(e.Start, e.End ?? d.Now, f, end);
            if (Category(e, d.Reasons) == DowntimeCategory.Planned) planned += overlap; else unplanned += overlap;
        }
        var recs = d.Records.Where(r => r.MachineCode == m.Code && r.Start >= f && r.Start < end).ToList();
        return OeeCalculator.Calculate(new OeeInputs(end - f, planned, unplanned, recs.Sum(r => r.GoodQty), recs.Sum(r => r.ScrapQty), m.IdealCycleTimeSeconds));
    }

    public sealed record Bucket(DateTimeOffset From, DateTimeOffset To, string Label);

    public static IEnumerable<Bucket> Buckets(DateTimeOffset f, DateTimeOffset t, string granularity)
    {
        var cursor = f;
        while (cursor < t)
        {
            DateTimeOffset next;
            string label;
            switch (granularity)
            {
                case "hour":
                    next = cursor.AddHours(1);
                    label = cursor.UtcDateTime.ToString("yyyy-MM-dd HH:00");
                    break;
                case "shift":
                    var shiftStart = Shifts.StartOf(cursor);
                    next = shiftStart.AddHours(8);
                    label = $"shift {Shifts.NameAt(cursor)} starting {shiftStart.UtcDateTime:yyyy-MM-dd HH:00}";
                    break;
                default:
                    next = new DateTimeOffset(cursor.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
                    label = cursor.UtcDateTime.ToString("yyyy-MM-dd");
                    break;
            }
            if (next > t) next = t;
            yield return new Bucket(cursor, next, label);
            cursor = next;
        }
    }
}

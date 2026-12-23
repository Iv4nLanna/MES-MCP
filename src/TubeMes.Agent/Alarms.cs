using System.Net.Http.Json;
using System.Text.Json;
using TubeMes.Domain;

namespace TubeMes.Agent;

public enum AlarmKind { SpcOutOfControl, UnclassifiedStop }

/// <summary>Something on the line that needs a person's decision. TargetId is what a proposal would change (lot code or stop id).</summary>
public sealed record Alarm(AlarmKind Kind, string TargetId, string Title, string Facts);

/// <summary>
/// Plain code, no AI: polls the MES like an alarm server would and raises an alarm for
/// (1) an SPC rule beyond 3 sigma on the outer diameter, per tube lot, and (2) a machine stopped longer than a threshold with no reason entered.
/// An alarm is skipped while a proposal for the same target is pending, approved or applied, or the lot is already on hold.
/// </summary>
public sealed class AlarmDetector(HttpClient mes, int stopMinutes = 10, int spcWindowHours = 8)
{
    public async Task<IReadOnlyList<Alarm>> DetectAsync(CancellationToken ct = default)
    {
        var clock = await Get("/api/clock", ct);
        var now = DateTimeOffset.Parse(clock.GetProperty("now").GetString()!);
        var hour = new DateTimeOffset(now.UtcDateTime.Date.AddHours(now.UtcDateTime.Hour), TimeSpan.Zero);
        var alarms = new List<Alarm>();

        var spc = await Get($"/api/spc?from={Q(hour.AddHours(-spcWindowHours))}&to={Q(hour)}", ct);
        var beyond = spc.GetProperty("violations").EnumerateArray().Where(v => v.GetProperty("rule").GetString() == "BEYOND_3_SIGMA").ToList();
        foreach (var lot in beyond.GroupBy(v => LotCode(v.GetProperty("order_code").GetString()!, DateTimeOffset.Parse(v.GetProperty("at").GetString()!))))
        {
            var points = string.Join("; ", lot.Select(v => $"{DateTimeOffset.Parse(v.GetProperty("at").GetString()!):HH:mm} UTC {v.GetProperty("deviation_mm").GetDouble():+0.000;-0.000} mm"));
            alarms.Add(new Alarm(AlarmKind.SpcOutOfControl, lot.Key, $"Outer diameter out of control in lot {lot.Key}",
                $"SPC alarm at CUT-01, characteristic OD: {lot.Count()} point(s) beyond the 3-sigma control limit ({points}). " +
                $"Control limits ±{spc.GetProperty("ucl_mm").GetDouble():0.000} mm around the mean, spec ±{spc.GetProperty("usl_mm").GetDouble():0.000} mm. Tube lot: {lot.Key}."));
        }

        var machines = await Get("/api/machines", ct);
        foreach (var m in machines.GetProperty("machines").EnumerateArray())
        {
            if (!m.TryGetProperty("open_downtime", out var open) || open.ValueKind != JsonValueKind.Object) continue;
            if (open.GetProperty("reason_code").ValueKind != JsonValueKind.Null) continue;
            var minutes = (now - DateTimeOffset.Parse(open.GetProperty("started").GetString()!)).TotalMinutes;
            if (minutes < stopMinutes) continue;
            var id = open.GetProperty("event_id").GetInt64().ToString();
            var machine = m.GetProperty("machine_code").GetString();
            alarms.Add(new Alarm(AlarmKind.UnclassifiedStop, id, $"{machine} stopped {minutes:0} min without a reason",
                $"{machine} has been stopped for {minutes:0} minutes (stop event {id}, since {open.GetProperty("started").GetString()}) and nobody has entered a reason."));
        }

        var changes = await Get("/api/changes?limit=200", ct);
        var busy = changes.GetProperty("changes").EnumerateArray()
            .Where(c => c.GetProperty("status").GetString() is "PENDING" or "APPROVED" or "APPLIED")
            .Select(c => c.GetProperty("target_id").GetString())
            .ToHashSet();
        var result = new List<Alarm>();
        foreach (var a in alarms)
        {
            if (busy.Contains(a.TargetId)) continue;
            if (a.Kind == AlarmKind.SpcOutOfControl && (await Get($"/api/trace?lot_code={a.TargetId}", ct)).GetProperty("on_hold").GetBoolean()) continue;
            result.Add(a);
        }
        return result;
    }

    /// <summary>Same rule as the MES: order x shift, dated by the day the shift starts.</summary>
    public static string LotCode(string order, DateTimeOffset at)
    {
        var start = Shifts.StartOf(at);
        return $"{order}-{start.UtcDateTime:yyyyMMdd}-{Shifts.NameAt(start)}";
    }

    private static string Q(DateTimeOffset t) => Uri.EscapeDataString(t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"));

    private async Task<JsonElement> Get(string url, CancellationToken ct)
        => (await mes.GetFromJsonAsync<JsonElement>(url, ct)).Clone();
}

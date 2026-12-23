using Microsoft.EntityFrameworkCore;
using TubeMes.Api.Data;

namespace TubeMes.Api;

/// <summary>The plant's simulated "now", stored by the simulator. All "today/yesterday" questions use it.</summary>
public sealed class PlantClock(MesDb db)
{
    private PlantInfo? _info;

    public async Task<PlantInfo> GetAsync(CancellationToken ct = default)
        => _info ??= await db.Plant.AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw new ApiException(503, new ApiError("NO_DATA", "The MES has no data yet.", Hint: "Run the simulator to load the plant history."));

    public static object Describe(PlantInfo p)
    {
        var now = p.SimulatedNow;
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        return new
        {
            plant = p.Name,
            seed = p.Seed,
            now,
            timezone = "UTC",
            history_start = p.HistoryStart,
            today = new { from = today, to = now },
            yesterday = new { from = today.AddDays(-1), to = today },
            last_7_days = new { from = today.AddDays(-7), to = today },
            current_shift = TubeMes.Domain.Shifts.NameAt(now),
            shifts = new[] { "A 06:00-14:00", "B 14:00-22:00", "C 22:00-06:00" },
            note = "Periods are [from, to) in UTC and must be on whole hours.",
        };
    }
}

using TubeMes.Api;

namespace TubeMes.UnitTests;

public class ValidationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-15T10:00:00Z");
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    [Theory]
    [InlineData("2026-01-14T10:30:00Z", "2026-01-15", "PERIOD_NOT_HOUR_ALIGNED", "from")]
    [InlineData("2026-01-15", "2026-01-14", "INVALID_PERIOD", "to")]
    [InlineData("yesterday", "2026-01-15", "INVALID_DATETIME", "from")]
    [InlineData(null, "2026-01-15", "MISSING_PARAMETER", "from")]
    [InlineData("2026-01-16", "2026-01-17", "PERIOD_IN_FUTURE", "from")]
    [InlineData("2025-11-01", "2025-11-02", "PERIOD_BEFORE_HISTORY", "to")]
    [InlineData("2026-01-01", "2026-02-10", "PERIOD_TOO_LONG", "to")]
    public void Bad_periods_return_actionable_errors(string? from, string? to, string code, string field)
    {
        var ex = Assert.Throws<ApiException>(() => Periods.Parse(from, to, Now, Start));
        Assert.Equal(400, ex.Status);
        Assert.Equal(code, ex.Error.ErrorCode);
        Assert.Equal(field, ex.Error.Field);
    }

    [Fact]
    public void Date_only_means_midnight_utc_and_future_end_is_clipped_to_now()
    {
        var (f, t) = Periods.Parse("2026-01-15", "2026-01-16", Now, Start);
        Assert.Equal(DateTimeOffset.Parse("2026-01-15T00:00:00Z"), f);
        Assert.Equal(Now, t);
    }

    [Fact]
    public void Shift_buckets_follow_shift_boundaries()
    {
        var b = Queries.Buckets(DateTimeOffset.Parse("2026-01-14T00:00:00Z"), DateTimeOffset.Parse("2026-01-15T00:00:00Z"), "shift").ToList();
        Assert.Equal(4, b.Count); // 00-06 (end of C), 06-14 A, 14-22 B, 22-24 (start of C)
        Assert.Equal(DateTimeOffset.Parse("2026-01-14T06:00:00Z"), b[1].From);
        Assert.Equal(DateTimeOffset.Parse("2026-01-14T22:00:00Z"), b[3].From);
    }

    [Fact]
    public void Payload_hash_is_stable_and_sensitive()
    {
        var a = ChangeService.Hash("SET_ORDER_PRIORITY", "PO-1", "{\"new_priority\":1}");
        Assert.Equal(a, ChangeService.Hash("SET_ORDER_PRIORITY", "PO-1", "{\"new_priority\":1}"));
        Assert.NotEqual(a, ChangeService.Hash("SET_ORDER_PRIORITY", "PO-1", "{\"new_priority\":2}"));
    }
}

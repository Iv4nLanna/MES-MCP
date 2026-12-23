using System.Globalization;

namespace TubeMes.Api;

/// <summary>
/// Error body returned by every endpoint. Written so an AI client can read it and fix its next call:
/// a stable code, the field at fault, the accepted values when they are a short list, and a hint.
/// </summary>
public sealed record ApiError(string ErrorCode, string Message, string? Field = null, IReadOnlyList<string>? AllowedValues = null, string? Hint = null);

public sealed class ApiException(int status, ApiError error) : Exception(error.Message)
{
    public int Status { get; } = status;
    public ApiError Error { get; } = error;

    public static ApiException BadRequest(string code, string message, string? field = null, IReadOnlyList<string>? allowed = null, string? hint = null)
        => new(400, new ApiError(code, message, field, allowed, hint));
    public static ApiException NotFound(string code, string message, string? field = null, IReadOnlyList<string>? allowed = null, string? hint = null)
        => new(404, new ApiError(code, message, field, allowed, hint));
    public static ApiException Conflict(string code, string message, string? hint = null)
        => new(409, new ApiError(code, message, Hint: hint));
}

public static class Periods
{
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);
    private const string Format = "ISO-8601 in UTC, aligned to the hour, e.g. 2026-01-14T00:00:00Z (a plain date like 2026-01-14 means 00:00 UTC)";

    public static DateTimeOffset ParseInstant(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw ApiException.BadRequest("MISSING_PARAMETER", $"'{field}' is required.", field, hint: $"Use {Format}.");
        if (DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new DateTimeOffset(date, TimeSpan.Zero);
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
            throw ApiException.BadRequest("INVALID_DATETIME", $"'{field}' value '{value}' is not a valid date-time.", field, hint: $"Use {Format}.");
        return t.ToUniversalTime();
    }

    /// <summary>Validates a [from, to) period used for OEE and downtime queries.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Parse(string? from, string? to, DateTimeOffset plantNow, DateTimeOffset historyStart)
    {
        var f = ParseInstant(from, "from");
        var t = ParseInstant(to, "to");
        foreach (var (v, name) in new[] { (f, "from"), (t, "to") })
        {
            if (v.Minute != 0 || v.Second != 0 || v.Millisecond != 0)
                throw ApiException.BadRequest("PERIOD_NOT_HOUR_ALIGNED", $"'{name}' must be on a whole hour; production counts are stored per hour.", name,
                    hint: $"Round to the hour, e.g. {v.UtcDateTime:yyyy-MM-ddTHH}:00:00Z.");
        }
        if (t <= f)
            throw ApiException.BadRequest("INVALID_PERIOD", "'to' must be after 'from'. The period is [from, to).", "to");
        if (t - f > MaxRange)
            throw ApiException.BadRequest("PERIOD_TOO_LONG", $"The period can be at most {MaxRange.TotalDays:0} days.", "to");
        if (f >= plantNow)
            throw ApiException.BadRequest("PERIOD_IN_FUTURE", $"'from' is not before the plant clock ({plantNow:O}).", "from",
                hint: "Call the plant clock first; 'today' and 'yesterday' are relative to it, not to your own date.");
        if (t <= historyStart)
            throw ApiException.BadRequest("PERIOD_BEFORE_HISTORY", $"There is no data before {historyStart:O}.", "to");
        if (t > plantNow) t = plantNow; // open-ended "until now" is fine; we clip to the plant clock
        return (f, t);
    }
}

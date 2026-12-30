using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace TubeMes.Api;

public sealed record ActivityItem(long Seq, DateTimeOffset At, string Method, string Path, string? MachineCode, int Status);

/// <summary>
/// The last calls that arrived with the MCP server's key, in memory, so the dashboard can show where the AI is looking.
/// Only the path, the machine and the status are kept: no query text, no bodies. It is a display aid; the audit log is the record.
/// </summary>
public sealed class AiActivity(IOptions<ApiKeyOptions> keys, TimeProvider time)
{
    private const int Capacity = 100;
    private readonly Queue<ActivityItem> _items = new();
    private readonly byte[] _key = Encoding.UTF8.GetBytes(keys.Value.Mcp ?? "");
    private long _seq;

    public void Record(HttpContext ctx)
    {
        var given = Encoding.UTF8.GetBytes(ctx.Request.Headers["X-Api-Key"].ToString());
        if (_key.Length == 0 || !CryptographicOperations.FixedTimeEquals(given, _key)) return;
        var machine = ctx.Request.Query["machine_code"].ToString();
        lock (_items)
        {
            _items.Enqueue(new ActivityItem(++_seq, time.GetUtcNow(), ctx.Request.Method, ctx.Request.Path,
                machine.Length is > 0 and <= 20 ? machine : null, ctx.Response.StatusCode));
            if (_items.Count > Capacity) _items.Dequeue();
        }
    }

    /// <summary>Items after <paramref name="after"/>; without it only the current position, so a new page does not replay old calls.</summary>
    public object Since(long? after)
    {
        lock (_items)
            return new { seq = _seq, items = after is null ? [] : _items.Where(i => i.Seq > after).ToArray() };
    }
}

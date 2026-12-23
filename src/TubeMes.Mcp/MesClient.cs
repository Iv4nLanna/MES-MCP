using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace TubeMes.Mcp;

public sealed class MesOptions
{
    public string ApiUrl { get; set; } = "http://localhost:8080";
    /// <summary>The "mcp" role key. It can propose and apply changes, never approve them.</summary>
    public string? ApiKey { get; set; }
}

/// <summary>Thin HTTP client for the MES API. The MCP server never touches the database directly.</summary>
public sealed class MesClient(HttpClient http)
{
    public async Task<CallToolResult> GetAsync(string path, IDictionary<string, object?>? query = null, CancellationToken ct = default)
        => await SendAsync(new HttpRequestMessage(HttpMethod.Get, path + QueryString(query)), null, ct);

    public async Task<CallToolResult> PostAsync(string path, object? body, string? actor, CancellationToken ct = default)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = body is null ? null : JsonContent.Create(body, options: TubeMes.Domain.Json.Options),
        };
        return await SendAsync(req, actor, ct);
    }

    private async Task<CallToolResult> SendAsync(HttpRequestMessage req, string? actor, CancellationToken ct)
    {
        if (actor is not null) req.Headers.Add("X-Actor", actor);
        try
        {
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            return Result(text, isError: !res.IsSuccessStatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            var body = JsonSerializer.Serialize(new
            {
                error_code = "MES_UNAVAILABLE",
                message = "The MES API did not answer, so no data was read or written.",
                hint = "Retry once. If it still fails, tell the user the MES is down.",
            }, TubeMes.Domain.Json.Options);
            return Result(body, isError: true);
        }
    }

    public static CallToolResult Result(string text, bool isError) => new()
    {
        Content = [new TextContentBlock { Text = text }],
        IsError = isError,
    };

    private static string QueryString(IDictionary<string, object?>? query)
    {
        if (query is null) return "";
        var sb = new StringBuilder();
        foreach (var (k, v) in query)
        {
            if (v is null || v is string s && string.IsNullOrWhiteSpace(s)) continue;
            var value = v switch { bool b => b ? "true" : "false", _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) };
            sb.Append(sb.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(value!));
        }
        return sb.ToString();
    }
}

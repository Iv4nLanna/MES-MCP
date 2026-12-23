using Microsoft.Extensions.Options;

namespace TubeMes.Api;

/// <summary>
/// Minimal role separation with API keys (not full authentication, see README).
/// The MCP server only holds the "mcp" key, so it can propose and apply changes but never approve them.
/// </summary>
public sealed class ApiKeyOptions
{
    public string? Mcp { get; set; }
    public string? Approver { get; set; }
    public string? Ingest { get; set; }
}

public enum Role { Mcp, Approver, Ingest }

public sealed class KeyGuard(IOptions<ApiKeyOptions> options)
{
    private readonly ApiKeyOptions _keys = options.Value;

    /// <summary>Throws 401/403 unless the request carries the key for <paramref name="role"/>. Returns the actor name.</summary>
    public string Require(HttpContext ctx, Role role)
    {
        var expected = role switch { Role.Mcp => _keys.Mcp, Role.Approver => _keys.Approver, _ => _keys.Ingest };
        if (string.IsNullOrEmpty(expected))
            throw new ApiException(503, new ApiError("ROLE_NOT_CONFIGURED", $"No API key is configured for role '{role}'."));
        var given = ctx.Request.Headers["X-Api-Key"].ToString();
        if (string.IsNullOrEmpty(given))
            throw new ApiException(401, new ApiError("MISSING_API_KEY", "Send the X-Api-Key header.", "X-Api-Key"));
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(given), System.Text.Encoding.UTF8.GetBytes(expected)))
            throw new ApiException(403, new ApiError("FORBIDDEN", $"This key is not allowed to act as '{role.ToString().ToLowerInvariant()}'.",
                Hint: role == Role.Approver ? "Approval must be done by a human with the approver key, outside the AI tool." : null));

        var actor = ctx.Request.Headers["X-Actor"].ToString();
        if (string.IsNullOrWhiteSpace(actor)) actor = role.ToString().ToLowerInvariant();
        return actor.Length > 100 ? actor[..100] : actor;
    }
}

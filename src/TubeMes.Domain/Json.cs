using System.Text.Json;
using System.Text.Json.Serialization;

namespace TubeMes.Domain;

public static class Json
{
    /// <summary>snake_case JSON with enums as strings, shared by the API, the simulator and the MCP server.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    public static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            // Readable apostrophes and '+' in error messages and timestamps. These payloads are JSON for machines, never HTML.
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper));
        return o;
    }
}

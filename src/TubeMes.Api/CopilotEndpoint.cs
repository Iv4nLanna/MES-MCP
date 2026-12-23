using System.Text.Json;
using Anthropic;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TubeMes.Agent;
using TubeMes.Domain;

namespace TubeMes.Api;

public sealed class CopilotOptions
{
    /// <summary>The MCP server the assistant uses, e.g. http://mcp:8080/mcp. Without it the assistant is search-only.</summary>
    public string? McpUrl { get; set; }
    public string Model { get; set; } = "claude-opus-5-6";
    public string Effort { get; set; } = "medium";
    public int MaxTurns { get; set; } = 8;
}

public sealed record ChatRequest(List<ChatMessage>? Messages);

/// <summary>Runs the operator assistant: Claude + the MCP server, or nothing when no model is configured.</summary>
public interface ICopilotBackend
{
    bool AiEnabled { get; }
    string? Model { get; }
    Task<CopilotAnswer> AskAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct);
}

public sealed class McpCopilotBackend(Func<CancellationToken, Task<McpClient>>? connect, Func<IAgentModel>? modelFactory, string? model, int maxTurns) : ICopilotBackend
{
    // A demo server: at most two assistant runs at a time, so a busy page cannot run up the model bill.
    private readonly SemaphoreSlim _gate = new(2);
    public bool AiEnabled => connect is not null && modelFactory is not null;
    public string? Model => AiEnabled ? model : null;

    public static ICopilotBackend FromConfig(CopilotOptions o)
    {
        var signedIn = new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_PROFILE" }
            .Any(v => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v)));
        Func<CancellationToken, Task<McpClient>>? connect = string.IsNullOrWhiteSpace(o.McpUrl) ? null : async ct => await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(o.McpUrl), Name = Copilot.ClientName }),
            new McpClientOptions { ClientInfo = new() { Name = Copilot.ClientName, Version = "1.0.0" } }, cancellationToken: ct);
        Func<IAgentModel>? factory = null;
        if (signedIn)
        {
            var client = new AnthropicClient();
            factory = () => new ClaudeModel(client, o.Model, o.Effort);
        }
        return new McpCopilotBackend(connect, factory, o.Model, o.MaxTurns);
    }

    public async Task<CopilotAnswer> AskAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken ct)
    {
        if (!AiEnabled) throw new InvalidOperationException("AI is off.");
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(2), ct))
            throw new ApiException(429, new ApiError("ASSISTANT_BUSY", "The assistant is answering other questions. Try again in a moment."));
        try
        {
            await using var mcp = await connect!(ct);
            var tools = (await mcp.ListToolsAsync(cancellationToken: ct)).Select(t => new ToolSpec(t.Name, t.Description, t.ProtocolTool.InputSchema)).ToList();
            var copilot = new Copilot(async (name, args, c) =>
            {
                var r = await mcp.CallToolAsync(name, args.ToDictionary(kv => kv.Key, kv => (object?)kv.Value), cancellationToken: c);
                return (string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text)), r.IsError == true);
            }, tools, maxTurns);
            return await copilot.AskAsync(conversation, modelFactory!(), ct);
        }
        finally { _gate.Release(); }
    }
}

public static class CopilotEndpoint
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/copilot/status", (ICopilotBackend b) => Results.Ok(new
        {
            ai = b.AiEnabled,
            model = b.Model,
            mode = b.AiEnabled ? "ai" : "search",
            message = b.AiEnabled
                ? "AI answers with the MES tools and the plant procedures, through MCP. It can only propose changes."
                : "AI is off on this server (no Anthropic key). Questions search the plant procedures instead, and the guided tour works.",
        }));

        api.MapPost("/copilot/chat", async (ChatRequest body, ICopilotBackend b, Procedures procedures, CancellationToken ct) =>
        {
            var messages = body.Messages ?? [];
            if (messages.Count is < 1 or > 12 || messages[^1].Role != "user")
                throw ApiException.BadRequest("INVALID_MESSAGES", "Send 1 to 12 messages; the last one must have role 'user'.", "messages");
            if (messages.Any(m => m.Role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(m.Text) || m.Text.Length > 600))
                throw ApiException.BadRequest("INVALID_MESSAGES", "Each message needs role 'user' or 'assistant' and 1 to 600 characters of text.", "messages");

            if (b.AiEnabled)
            {
                var a = await b.AskAsync(messages, ct);
                return Results.Ok(new
                {
                    mode = "ai",
                    answer = a.Answer,
                    citations = a.Citations.Select(Cite),
                    tools_used = a.ToolsUsed,
                    proposals = a.Proposals,
                    error = a.Error,
                });
            }

            // No model: still useful. Retrieval only, clearly labelled, no generated text.
            var question = messages[^1].Text;
            var found = await procedures.SearchAsync(question, 3, ct);
            var json = JsonSerializer.Serialize(found, Json.Options);
            var sections = Copilot.ReadSections(json).ToList();
            return Results.Ok(new
            {
                mode = "search",
                answer = sections.Count == 0
                    ? "AI is off on this server, and no procedure section matched. Try other words, or take the guided tour."
                    : "AI is off on this server, so here are the procedure sections that match your question:",
                citations = sections.Select(Cite),
                tools_used = new[] { "procedure search (no AI)" },
                proposals = Array.Empty<string>(),
                error = (string?)null,
            });
        });
    }

    private static object Cite(Citation c) => new { @ref = c.Ref, sop_id = c.SopId, sop_title = c.SopTitle, section = c.Section, heading = c.Heading, text = c.Text };
}

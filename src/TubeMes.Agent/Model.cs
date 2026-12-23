using System.Text.Json;

namespace TubeMes.Agent;

public sealed record ToolSpec(string Name, string? Description, JsonElement InputSchema);
public sealed record ToolCallRequest(string Id, string Name, IReadOnlyDictionary<string, JsonElement> Arguments);
public sealed record ToolResult(string Id, string Text, bool IsError);

/// <summary>One model turn: tool calls to run, or (when there are none) the final text.</summary>
public sealed record AgentStep(IReadOnlyList<ToolCallRequest> ToolCalls, string Text, string? StopReason = null, long InputTokens = 0, long OutputTokens = 0);

/// <summary>
/// The model behind the agent. One instance per conversation. The real one is Claude (<see cref="ClaudeModel"/>);
/// tests use a scripted one, so the agent's rules are tested without an API key or cost.
/// </summary>
public interface IAgentModel
{
    Task<AgentStep> StartAsync(string system, string user, IReadOnlyList<ToolSpec> tools, CancellationToken ct);
    Task<AgentStep> ContinueAsync(IReadOnlyList<ToolResult> results, CancellationToken ct);
}

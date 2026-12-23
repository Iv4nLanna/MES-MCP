using System.Text.Json;
using TubeMes.Agent;

namespace TubeMes.Tests.Shared;

/// <summary>A stand-in for Claude: plays fixed turns. Each turn is a list of (tool, arguments); an empty list ends with text.</summary>
public sealed class ScriptedModel(params (string Tool, object Args)[][] turns) : IAgentModel
{
    private int _turn;
    public List<IReadOnlyList<ToolResult>> SeenResults { get; } = [];
    public IReadOnlyList<ToolSpec> OfferedTools { get; private set; } = [];
    public string? User { get; private set; }
    public string? SystemPrompt { get; private set; }
    /// <summary>The text of the last turn (the answer). Defaults to "Scripted summary.".</summary>
    public string FinalText { get; init; } = "Scripted summary.";

    public Task<AgentStep> StartAsync(string system, string user, IReadOnlyList<ToolSpec> tools, CancellationToken ct)
    {
        User = user;
        SystemPrompt = system;
        OfferedTools = tools;
        return Task.FromResult(Next());
    }

    public Task<AgentStep> ContinueAsync(IReadOnlyList<ToolResult> results, CancellationToken ct)
    {
        SeenResults.Add(results);
        return Task.FromResult(Next());
    }

    private AgentStep Next()
    {
        if (_turn >= turns.Length || turns[_turn].Length == 0) { _turn++; return new AgentStep([], FinalText); }
        var calls = turns[_turn].Select((c, i) => new ToolCallRequest($"t{_turn}-{i}", c.Tool,
            JsonSerializer.SerializeToElement(c.Args).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()))).ToList();
        _turn++;
        return new AgentStep(calls, "", "tool_use");
    }
}

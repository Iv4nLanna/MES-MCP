using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace TubeMes.Agent;

/// <summary>Claude through the Messages API (beta endpoint, for server-side refusal fallback). Reads ANTHROPIC_API_KEY from the environment.</summary>
public sealed class ClaudeModel(AnthropicClient client, string model, string effort) : IAgentModel
{
    private readonly List<BetaMessageParam> _messages = [];
    private string _system = "";
    private List<BetaToolUnion> _tools = [];

    public Task<AgentStep> StartAsync(string system, string user, IReadOnlyList<ToolSpec> tools, CancellationToken ct)
    {
        _system = system;
        _tools = tools.Select(ToTool).ToList();
        _messages.Add(new BetaUserMessageParam { Content = user });
        return NextAsync(ct);
    }

    public Task<AgentStep> ContinueAsync(IReadOnlyList<ToolResult> results, CancellationToken ct)
    {
        _messages.Add(new BetaUserMessageParam
        {
            Content = results.Select(r => (BetaContentBlockParam)new BetaToolResultBlockParam { ToolUseID = r.Id, Content = r.Text, IsError = r.IsError }).ToList(),
        });
        return NextAsync(ct);
    }

    private async Task<AgentStep> NextAsync(CancellationToken ct)
    {
        var response = await client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = model,
            MaxTokens = 16000,
            System = _system,
            Tools = _tools,
            Messages = _messages,
            OutputConfig = new BetaOutputConfig { Effort = effort switch { "low" => Effort.Low, "high" => Effort.High, "max" => Effort.Max, _ => Effort.Medium } },
            // Server-side refusal fallback (beta): a declined request is re-served by a recommended fallback model.
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
        }, cancellationToken: ct);

        // Echo every block back unchanged (thinking blocks included).
        _messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
        var stop = response.StopReason?.Raw();
        var calls = new List<ToolCallRequest>();
        if (stop == "tool_use")
            foreach (var block in response.Content)
                if (block.TryPickToolUse(out BetaToolUseBlock? use))
                    calls.Add(new ToolCallRequest(use.ID, use.Name, use.Input.ToDictionary(kv => kv.Key, kv => kv.Value)));
        var text = string.Join("\n", response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        return new AgentStep(calls, text, stop, response.Usage.InputTokens, response.Usage.OutputTokens);
    }

    private static BetaToolUnion ToTool(ToolSpec t)
    {
        var props = t.InputSchema.TryGetProperty("properties", out var p)
            ? p.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone())
            : new Dictionary<string, JsonElement>();
        var required = t.InputSchema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
        return new BetaTool { Name = t.Name, Description = t.Description, InputSchema = new() { Properties = props, Required = required } };
    }
}

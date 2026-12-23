using System.Diagnostics;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace TubeMes.Eval;

public static class ToolBridge
{
    /// <summary>MCP tool (name, description, JSON schema) -> Claude tool definition. Descriptions are passed through unchanged.</summary>
    public static BetaToolUnion ToAnthropic(McpClientTool t)
    {
        var schema = t.ProtocolTool.InputSchema;
        var props = schema.TryGetProperty("properties", out var p)
            ? p.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone())
            : new Dictionary<string, JsonElement>();
        var required = schema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
        return new BetaTool
        {
            Name = t.Name,
            Description = t.Description,
            InputSchema = new() { Properties = props, Required = required },
        };
    }
}

public static class Agent
{
    public const string SystemPrompt =
        "You are an assistant for the production team of a tube mill. Use the MES tools to answer; never guess numbers. " +
        "Dates such as today and yesterday refer to the plant clock. " +
        "For changes, use the propose tools and tell the user that a human must approve the change before it can be applied; never say a change was made unless apply_change returned applied=true. " +
        "Finish your reply with one last line in the form `ANSWER: <value>`: a bare number for numeric questions (percentages as a number without the % sign), " +
        "the code for a single item, or comma-separated codes for lists.";

    public static async Task<RunResult> RunAsync(AnthropicClient claude, McpClient mcp, List<BetaToolUnion> tools, EvalOptions opt, Question q, int run)
    {
        var result = new RunResult { QuestionId = q.Id, Run = run };
        var messages = new List<BetaMessageParam> { new BetaUserMessageParam { Content = q.Text } };
        var sw = Stopwatch.StartNew();
        try
        {
            for (var turn = 1; turn <= opt.MaxTurns; turn++)
            {
                result.Turns = turn;
                var response = await claude.Beta.Messages.Create(new MessageCreateParams
                {
                    Model = opt.Model,
                    MaxTokens = 16000,
                    System = SystemPrompt,
                    Tools = tools,
                    Messages = messages,
                    OutputConfig = new BetaOutputConfig { Effort = opt.Effort switch { "low" => Effort.Low, "high" => Effort.High, "max" => Effort.Max, _ => Effort.Medium } },
                    // Server-side refusal fallback (beta): a declined request is re-served by a recommended fallback model.
                    Betas = ["server-side-fallback-2026-07-01"],
                    Fallbacks = new Default(),
                });

                result.Usage.Input += response.Usage.InputTokens;
                result.Usage.Output += response.Usage.OutputTokens;
                result.Usage.CacheRead += response.Usage.CacheReadInputTokens ?? 0;
                result.Usage.CacheWrite += response.Usage.CacheCreationInputTokens ?? 0;
                result.StopReason = response.StopReason?.Raw();

                // Echo every block back unchanged (thinking blocks included).
                messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });

                if (result.StopReason != "tool_use")
                {
                    result.FinalText = string.Join("\n", response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
                    break;
                }

                var toolResults = new List<BetaContentBlockParam>();
                foreach (var block in response.Content)
                {
                    if (!block.TryPickToolUse(out BetaToolUseBlock? use)) continue;
                    var inputJson = JsonSerializer.Serialize(use.Input);
                    var args = use.Input.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
                    CallToolResult r;
                    try { r = await mcp.CallToolAsync(use.Name, args); }
                    catch (Exception ex) { r = new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = ex.Message }] }; }
                    var text = string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));
                    result.ToolCalls.Add(new ToolCall { Name = use.Name, Input = inputJson, IsError = r.IsError == true, Output = text.Length > 2000 ? text[..2000] : text });
                    toolResults.Add(new BetaToolResultBlockParam { ToolUseID = use.ID, Content = text, IsError = r.IsError == true });
                }
                messages.Add(new BetaUserMessageParam { Content = toolResults });
            }
        }
        catch (Exception ex)
        {
            result.Error = ex.GetType().Name + ": " + ex.Message;
        }
        result.LatencyMs = sw.ElapsedMilliseconds;
        result.AnswerLine = result.FinalText.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ANSWER:", StringComparison.OrdinalIgnoreCase));
        return result;
    }
}

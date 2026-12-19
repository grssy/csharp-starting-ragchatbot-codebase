using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace RagChatbot.Ai;

/// <summary>
/// <see cref="IMessageClient"/> backed by the official Anthropic SDK (beta Messages endpoint,
/// needed for server-side refusal fallbacks).
/// </summary>
public sealed class ClaudeMessageClient(string apiKey, string model) : IMessageClient
{
    // max_tokens covers thinking plus the reply (thinking counts toward it).
    private const int MaxTokens = 16000;

    // If Claude declines, the API re-runs the request on the recommended fallback model (beta).
    private const string FallbackBeta = "server-side-fallback-2026-07-01";

    private readonly AnthropicClient _client = string.IsNullOrEmpty(apiKey) ? new() : new() { ApiKey = apiKey };

    public async Task<AiResponse> CreateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        var parameters = new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxTokens,
            Betas = [FallbackBeta],
            Fallbacks = new Default(),
            // effort "low": suited to chat Q&A; the model skips thinking on most simple questions.
            // No temperature: current models reject non-default sampling parameters.
            OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
            System = request.System,
            Messages = request.Messages.Select(ToParam).ToList(),
        };

        if (request.Tools is { Count: > 0 } tools)
        {
            parameters = parameters with
            {
                Tools = tools.Select(ToTool).ToList(),
                ToolChoice = request.ToolChoice == "none"
                    ? new BetaToolChoiceNone()
                    : new BetaToolChoiceAuto(),
            };
        }

        BetaMessage message;
        try
        {
            message = await _client.Beta.Messages.Create(parameters, cancellationToken);
        }
        catch (AnthropicException e)
        {
            throw new AiApiException(e.Message, e);
        }
        catch (HttpRequestException e)
        {
            throw new AiApiException(e.Message, e);
        }

        return new AiResponse(message.StopReason?.Raw() ?? "", message.Content.Select(FromBlock).ToList());
    }

    private static BetaToolUnion ToTool(ToolDefinition tool) => new BetaTool
    {
        Name = tool.Name,
        Description = tool.Description,
        InputSchema = new()
        {
            Properties = tool.Properties.ToDictionary(p => p.Key, p => p.Value),
            Required = tool.Required.ToList(),
        },
    };

    private static BetaMessageParam ToParam(AiMessage message) => message switch
    {
        UserText u => new BetaUserMessageParam { Content = u.Text },
        // Replay each block exactly as received, which keeps thinking signatures intact
        AssistantTurn a => new BetaAssistantMessageParam
        {
            Content = a.Content.Select(b => new BetaContentBlockParam(b.Raw!.Value)).ToList(),
        },
        ToolResults t => new BetaUserMessageParam
        {
            Content = t.Results.Select(r => (BetaContentBlockParam)new BetaToolResultBlockParam
            {
                ToolUseID = r.ToolUseId,
                Content = r.Content,
                IsError = r.IsError ? true : null,
            }).ToList(),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(message)),
    };

    private static AiBlock FromBlock(BetaContentBlock block)
    {
        var raw = block.Json;
        if (block.TryPickText(out var text))
            return AiBlock.TextBlock(text.Text) with { Raw = raw };
        if (block.TryPickToolUse(out var toolUse))
            return AiBlock.ToolUse(toolUse.ID, toolUse.Name, toolUse.Input) with { Raw = raw };
        var type = raw.TryGetProperty("type", out var t) ? t.GetString() ?? "unknown" : "unknown";
        return new AiBlock(type) { Raw = raw };
    }
}

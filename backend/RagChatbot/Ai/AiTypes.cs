using System.Text.Json;

namespace RagChatbot.Ai;

// The AI generator talks to Claude through these small types, so the tool loop can be tested
// with scripted responses. ClaudeMessageClient maps them to and from the Anthropic SDK.

/// <summary>One block of Claude's response.</summary>
public record AiBlock(string Type)
{
    /// <summary>Text of a "text" block.</summary>
    public string? Text { get; init; }

    /// <summary>ID, name and input of a "tool_use" block.</summary>
    public string? ToolUseId { get; init; }
    public string? ToolName { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? ToolInput { get; init; }

    /// <summary>The block exactly as the API returned it, to replay it unchanged (thinking blocks need this).</summary>
    public JsonElement? Raw { get; init; }

    public static AiBlock TextBlock(string text) => new("text") { Text = text };

    public static AiBlock ThinkingBlock() => new("thinking");

    public static AiBlock ToolUse(string id, string name, IReadOnlyDictionary<string, JsonElement> input) =>
        new("tool_use") { ToolUseId = id, ToolName = name, ToolInput = input };
}

/// <summary>Claude's response: why it stopped, and its content blocks.</summary>
public record AiResponse(string StopReason, IReadOnlyList<AiBlock> Content);

/// <summary>The result of one tool call, sent back to Claude.</summary>
public record ToolResult(string ToolUseId, string Content, bool IsError = false);

/// <summary>A message of the conversation sent to Claude.</summary>
public abstract record AiMessage;

/// <summary>The user's question.</summary>
public record UserText(string Text) : AiMessage;

/// <summary>A previous assistant turn, replayed unchanged.</summary>
public record AssistantTurn(IReadOnlyList<AiBlock> Content) : AiMessage;

/// <summary>A user turn holding the results of all tool calls of the previous assistant turn.</summary>
public record ToolResults(IReadOnlyList<ToolResult> Results) : AiMessage;

/// <summary>One Messages API request.</summary>
/// <param name="ToolChoice">"auto", "none", or null when no tools are sent.</param>
public record AiRequest(
    string System,
    IReadOnlyList<AiMessage> Messages,
    IReadOnlyList<ToolDefinition>? Tools,
    string? ToolChoice);

/// <summary>Raised when the Claude API call fails (network, HTTP error, overload...).</summary>
public class AiApiException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Sends one request to Claude.</summary>
public interface IMessageClient
{
    /// <exception cref="AiApiException">The API call failed.</exception>
    Task<AiResponse> CreateAsync(AiRequest request, CancellationToken cancellationToken = default);
}

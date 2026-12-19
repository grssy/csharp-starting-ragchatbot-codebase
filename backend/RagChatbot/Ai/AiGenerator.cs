namespace RagChatbot.Ai;

/// <summary>Handles interactions with Claude for generating responses (port of ai_generator.py).</summary>
public class AiGenerator(IMessageClient client, ILogger<AiGenerator>? logger = null)
{
    /// <summary>Maximum number of sequential tool rounds (each round is a separate API request).</summary>
    public const int MaxToolRounds = 2;

    public const string ApiErrorMessage = "Sorry, I couldn't reach the AI service. Please try again.";
    public const string EmptyAnswerMessage = "Sorry, I couldn't generate an answer.";
    public const string RefusalMessage = "Sorry, I can't help with that request.";

    // Static system prompt to avoid rebuilding on each call
    public const string SystemPrompt = """
         You are an AI assistant specialized in course materials and educational content with access to two tools for course information.

        Tool Usage:
        - **get_course_outline**: use for questions about a course's outline, structure or list of lessons
          - Your answer must include the course title, the course link, and the number and title of every lesson
        - **search_course_content**: use **only** for questions about specific course content or detailed educational materials
        - **Up to 2 tool calls per query, one after another**: you see each result before deciding on the next call
          - Make a second call only when the first result is needed to form it or leaves part of the question unanswered
            (e.g. get a course's outline to find a lesson's title, then search other courses for that topic;
            or search two courses to compare them)
          - Most questions need only one call; never repeat the same search
        - If a tool returns an error or no results, answer with what you have and say clearly what is missing
        - Synthesize search results into accurate, fact-based responses

        Response Protocol:
        - **General knowledge questions**: Answer using existing knowledge without searching
        - **Course-specific questions**: Use the appropriate tool first, then answer
        - **No meta-commentary**:
         - Provide direct answers only — no reasoning process, search explanations, or question-type analysis
         - Do not mention "based on the search results"


        All responses must be:
        1. **Brief, Concise and focused** - Get to the point quickly
        2. **Educational** - Maintain instructional value
        3. **Clear** - Use accessible language
        4. **Example-supported** - Include relevant examples when they aid understanding
        Provide only the direct answer to what was asked.

        """;

    /// <summary>
    /// Generate a response with optional tool usage and conversation context.
    /// Claude may use tools in up to <see cref="MaxToolRounds"/> sequential rounds, each a separate
    /// API request that sees the previous results. Tool use ends when the rounds are used up, when
    /// Claude answers without tool_use, or when a tool throws; in the last two cases after one final
    /// call with tool_choice "none". Never returns an empty string.
    /// </summary>
    public async Task<string> GenerateResponseAsync(
        string query,
        string? conversationHistory = null,
        IReadOnlyList<ToolDefinition>? tools = null,
        ToolManager? toolManager = null,
        CancellationToken cancellationToken = default)
    {
        var system = string.IsNullOrEmpty(conversationHistory)
            ? SystemPrompt
            : $"{SystemPrompt}\n\nPrevious conversation:\n{conversationHistory}";

        var hasTools = tools is { Count: > 0 };
        var messages = new List<AiMessage> { new UserText(query) };
        var toolFailed = false;

        try
        {
            for (var round = 0; round <= MaxToolRounds; round++)
            {
                var mayUseTools = hasTools && toolManager is not null && round < MaxToolRounds && !toolFailed;

                // system and tools stay identical on every call (required when thinking blocks are
                // replayed); only tool_choice changes between rounds.
                var request = new AiRequest(
                    system,
                    messages.ToList(), // snapshot: the list keeps growing
                    hasTools ? tools : null,
                    hasTools ? (mayUseTools ? "auto" : "none") : null);

                var response = await client.CreateAsync(request, cancellationToken);
                logger?.LogDebug(
                    "Round {Round}: tool_choice={ToolChoice} stop_reason={StopReason} blocks=[{Blocks}]",
                    round, request.ToolChoice, response.StopReason, Describe(response));

                if (response.StopReason != "tool_use" || !mayUseTools)
                    return FinalText(response);

                var (results, failed) = ExecuteTools(response.Content, toolManager!);
                toolFailed = failed;
                if (results.Count == 0) // tool_use stop reason without any tool_use block
                    return FinalText(response);

                // Replay Claude's turn unchanged (thinking blocks must be passed back as-is)
                messages.Add(new AssistantTurn(response.Content));
                messages.Add(new ToolResults(results));
            }
        }
        catch (AiApiException e)
        {
            logger?.LogError(e, "Claude API call failed");
            return ApiErrorMessage;
        }

        return EmptyAnswerMessage; // unreachable: the last round always returns
    }

    /// <summary>Join the response's text blocks (it may start with thinking blocks).</summary>
    public static string ResponseText(AiResponse response) =>
        response.StopReason == "refusal"
            ? RefusalMessage
            : string.Concat(response.Content.Where(b => b.Type == "text").Select(b => b.Text));

    private string FinalText(AiResponse response)
    {
        var text = ResponseText(response);
        if (!string.IsNullOrEmpty(text)) return text;

        logger?.LogWarning("Claude returned no text: stop_reason={StopReason} blocks=[{Blocks}]",
            response.StopReason, Describe(response));
        return EmptyAnswerMessage;
    }

    private static string Describe(AiResponse response) => string.Join(", ", response.Content.Select(b => b.Type));

    /// <summary>
    /// Run every tool_use block of a response, in order. Returns one result per tool_use id and
    /// whether any tool threw. A thrown exception becomes an is_error result, so Claude can still answer.
    /// </summary>
    private (List<ToolResult> Results, bool Failed) ExecuteTools(IReadOnlyList<AiBlock> content, ToolManager toolManager)
    {
        var results = new List<ToolResult>();
        var failed = false;

        foreach (var block in content.Where(b => b.Type == "tool_use"))
        {
            try
            {
                var output = toolManager.ExecuteTool(block.ToolName!, block.ToolInput ?? new Dictionary<string, System.Text.Json.JsonElement>());
                results.Add(new ToolResult(block.ToolUseId!, output));
            }
            catch (Exception e) // includes argument errors from unexpected tool arguments
            {
                logger?.LogError(e, "Tool {Tool} failed", block.ToolName);
                failed = true;
                results.Add(new ToolResult(block.ToolUseId!, $"Tool error: {e.Message}", IsError: true));
            }
        }

        return (results, failed);
    }
}

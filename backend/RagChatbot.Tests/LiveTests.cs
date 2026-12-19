using RagChatbot.Ai;

namespace RagChatbot.Tests;

/// <summary>Skips the test unless RUN_LIVE=1 and an API key are set (live tests cost API calls).</summary>
public sealed class LiveFactAttribute : TheoryAttribute
{
    public LiveFactAttribute()
    {
        DotEnv.Load();
        if (Environment.GetEnvironmentVariable("RUN_LIVE") != "1"
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
            Skip = "set RUN_LIVE=1 and ANTHROPIC_API_KEY to run live tests";
    }
}

/// <summary>
/// Live end-to-end check against the real API and the app's real vector store
/// (run the app once first so the courses are indexed).
/// Opt-in: <c>RUN_LIVE=1 dotnet test --filter LiveTests</c>
/// </summary>
public class LiveTests
{
    private static readonly Lazy<RagSystem> Rag = new(() =>
    {
        var config = Config.Load();
        var store = new VectorStore(config.VectorDbPath, SharedEmbedder.Value, config.MaxResults);
        return new RagSystem(config, store, new AiGenerator(new ClaudeMessageClient(config.AnthropicApiKey, config.AnthropicModel)));
    });

    [LiveFact]
    [InlineData("What does lesson 1 of the MCP course say about why MCP is useful?")]
    [InlineData("Explain prompt caching as described in the computer use course")]
    [InlineData("How does query expansion work in the Advanced Retrieval course?")]
    [InlineData("What techniques for prompt compression are covered?")]
    [InlineData("What is an MCP client?")]
    public async Task LiveContentQuery(string question)
    {
        var (answer, sources) = await Rag.Value.QueryAsync(question);
        Assert.False(string.IsNullOrWhiteSpace(answer), "empty answer");
        Assert.NotEqual(AiGenerator.ApiErrorMessage, answer);
        Assert.NotEmpty(sources);
    }
}

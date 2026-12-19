using RagChatbot.Ai;
using static RagChatbot.Tests.TestData;

namespace RagChatbot.Tests;

/// <summary>A RagSystem with a scripted Claude client and a real vector store holding the fixture course.</summary>
public sealed class RagFixture : IDisposable
{
    public string DbPath { get; } = Directory.CreateTempSubdirectory("ragsys_").FullName;
    public ScriptedClient Client { get; } = new();
    public RagSystem Rag { get; }

    public RagFixture()
    {
        var config = new Config { AnthropicApiKey = "test-key", AnthropicModel = "test-model" };
        var store = new VectorStore(DbPath, SharedEmbedder.Value, config.MaxResults);
        Rag = new RagSystem(config, store, new AiGenerator(Client));
        var (courses, chunks) = Rag.AddCourseFolder(WriteFixtureDocs());
        Assert.Equal(1, courses);
        Assert.True(chunks > 0);
    }

    public void Dispose()
    {
        try { Directory.Delete(DbPath, recursive: true); } catch (IOException) { }
    }
}

/// <summary>How the RAG system handles content questions. Claude is scripted; the store is real.</summary>
public class RagSystemTests : IClassFixture<RagFixture>
{
    private readonly RagFixture _fx;

    public RagSystemTests(RagFixture fx)
    {
        _fx = fx;
        _fx.Client.Reset();
        _fx.Rag.ToolManager.ResetSources();
    }

    private void ScriptClaude(object toolInput, string finalText = "Healthy soil mixes sand, silt and clay.") =>
        _fx.Client.Then(
            Response("tool_use", ToolUse("search_course_content", toolInput, "t1")),
            Response("end_turn", Text(finalText)));

    [Fact]
    public void BothToolsRegistered()
    {
        var names = _fx.Rag.ToolManager.GetToolDefinitions().Select(d => d.Name).ToHashSet();
        Assert.Equal(new HashSet<string> { "search_course_content", "get_course_outline" }, names);
    }

    [Fact]
    public async Task ContentQueryReturnsAnswerAndSources()
    {
        ScriptClaude(new { query = "soil composition", course_name = "Gardening", lesson_number = 1 });

        var (answer, sources) = await _fx.Rag.QueryAsync("What is healthy soil made of?");

        Assert.Equal("Healthy soil mixes sand, silt and clay.", answer);
        Assert.NotEmpty(sources);
        Assert.Equal(new Source($"{FixtureCourseTitle} - Lesson 1", FixtureLessonLinks[1]), sources[0]);

        // The tool result sent back to Claude holds the real retrieved content
        var toolResult = ((ToolResults)_fx.Client.Requests[1].Messages[2]).Results[0];
        Assert.Contains("sand, silt and clay", toolResult.Content);
    }

    [Fact]
    public async Task SourcesAreResetAfterQuery()
    {
        ScriptClaude(new { query = "soil" });
        await _fx.Rag.QueryAsync("soil?");
        Assert.Empty(_fx.Rag.ToolManager.GetLastSources());
    }

    [Fact]
    public async Task QueryWithoutToolUseHasNoSources()
    {
        _fx.Client.Always(Response("end_turn", Text("2+2=4")));
        var (answer, sources) = await _fx.Rag.QueryAsync("What is 2+2?");
        Assert.Equal("2+2=4", answer);
        Assert.Empty(sources);
    }

    [Fact]
    public async Task SessionHistoryIsRecordedAndSent()
    {
        var sid = _fx.Rag.SessionManager.CreateSession();
        ScriptClaude(new { query = "soil" }, finalText: "First answer");
        await _fx.Rag.QueryAsync("First question", sid);
        Assert.Equal("User: First question\nAssistant: First answer", _fx.Rag.SessionManager.GetConversationHistory(sid));

        _fx.Client.Reset();
        ScriptClaude(new { query = "water" }, finalText: "Second answer");
        await _fx.Rag.QueryAsync("Second question", sid);
        Assert.Contains("User: First question", _fx.Client.Requests[0].System);
    }

    [Fact]
    public async Task UnexpectedToolArgumentDoesNotCrash()
    {
        // Claude occasionally invents parameters; that must not become an HTTP 500
        ScriptClaude(new { query = "soil", course_title = "Gardening" });
        var (answer, _) = await _fx.Rag.QueryAsync("Tell me about soil");
        Assert.False(string.IsNullOrEmpty(answer));
    }
}

/// <summary>Session manager behaviour (history limit and formatting).</summary>
public class SessionManagerTests
{
    [Fact]
    public void KeepsOnlyTheLastExchanges()
    {
        var sm = new SessionManager(maxHistory: 2);
        var sid = sm.CreateSession();
        Assert.Equal("session_1", sid);
        for (var i = 1; i <= 3; i++) sm.AddExchange(sid, $"q{i}", $"a{i}");
        Assert.Equal("User: q2\nAssistant: a2\nUser: q3\nAssistant: a3", sm.GetConversationHistory(sid));
    }

    [Fact]
    public void UnknownOrEmptySessionHasNoHistory()
    {
        var sm = new SessionManager();
        Assert.Null(sm.GetConversationHistory("nope"));
        Assert.Null(sm.GetConversationHistory(sm.CreateSession()));
        Assert.False(sm.DeleteSession("nope"));
    }
}

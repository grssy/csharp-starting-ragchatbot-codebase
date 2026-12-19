using RagChatbot.Ai;
using static RagChatbot.Tests.TestData;

namespace RagChatbot.Tests;

/// <summary>
/// AiGenerator: does it call the tools correctly, in up to 2 sequential rounds?
/// Checks only external behaviour: the requests sent (count, messages, tool_choice, system/tools),
/// the tools executed, and the string returned.
/// </summary>
public class AiGeneratorTests
{
    private static readonly ToolDefinition SearchTool = new("search_course_content", "d", new Dictionary<string, System.Text.Json.JsonElement>(), []);
    private static readonly ToolDefinition OutlineTool = new("get_course_outline", "o", new Dictionary<string, System.Text.Json.JsonElement>(), []);
    private static readonly ToolDefinition[] Tools = [SearchTool, OutlineTool];

    private readonly ScriptedClient _client = new();
    private readonly AiGenerator _gen;

    public AiGeneratorTests() => _gen = new AiGenerator(_client);

    private List<AiRequest> Calls => _client.Requests;

    private static ToolResult Result(string id, string content) => new(id, content);

    // --- Single round ----------------------------------------------------------------

    [Fact]
    public async Task DirectAnswerWithoutToolUse()
    {
        _client.Always(Response("end_turn", Text("Hello")));
        var tm = new FakeToolManager();

        var output = await _gen.GenerateResponseAsync("hi", tools: [SearchTool], toolManager: tm);

        Assert.Equal("Hello", output);
        var first = Assert.Single(Calls);
        Assert.Equal([SearchTool], first.Tools);
        Assert.Equal("auto", first.ToolChoice);
        Assert.Equal([new UserText("hi")], first.Messages);
        Assert.Empty(tm.Calls);
    }

    [Fact]
    public async Task ToolUseExecutesSearchToolAndReturnsFinalAnswer()
    {
        var firstContent = new[] { Thinking(), ToolUse("search_course_content", new { query = "soil", lesson_number = 1 }, "toolu_A") };
        _client.Then(
            new AiResponse("tool_use", firstContent),
            Response("end_turn", Text("Soil is sand, silt and clay.")));
        var tm = new FakeToolManager().Returns("[Course - Lesson 1]\nsoil text");

        var output = await _gen.GenerateResponseAsync("what is soil?", tools: [SearchTool], toolManager: tm);

        Assert.Equal("Soil is sand, silt and clay.", output);
        var call = Assert.Single(tm.Calls);
        Assert.Equal("search_course_content", call.Name);
        Assert.Equal("soil", call.Input["query"].GetString());
        Assert.Equal(1, call.Input["lesson_number"].GetInt32());
        Assert.Equal(2, Calls.Count);

        var second = Calls[1];
        Assert.Equal(new UserText("what is soil?"), second.Messages[0]);
        Assert.Same(firstContent, ((AssistantTurn)second.Messages[1]).Content); // replayed unchanged
        Assert.Equal([Result("toolu_A", "[Course - Lesson 1]\nsoil text")], ((ToolResults)second.Messages[2]).Results);
        Assert.Equal([SearchTool], second.Tools);
        Assert.Equal("auto", second.ToolChoice); // a second round is still allowed
        Assert.Equal(Calls[0].System, second.System);
    }

    [Fact]
    public async Task MultipleToolUseBlocksProduceMultipleResults()
    {
        _client.Then(
            Response("tool_use",
                ToolUse("search_course_content", new { query = "a" }, "t1"),
                ToolUse("get_course_outline", new { course_name = "b" }, "t2")),
            Response("end_turn", Text("done")));
        var tm = new FakeToolManager().Returns("r1", "r2");

        Assert.Equal("done", await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm));

        var results = ((ToolResults)Calls[1].Messages[2]).Results;
        Assert.Equal([Result("t1", "r1"), Result("t2", "r2")], results);
        Assert.Equal(2, Calls.Count); // parallel blocks are one round
    }

    [Fact]
    public async Task ThinkingBlocksAreNotInOutput()
    {
        _client.Always(Response("end_turn", Thinking(), Text("Part 1 "), Text("Part 2")));
        Assert.Equal("Part 1 Part 2", await _gen.GenerateResponseAsync("q"));
    }

    [Fact]
    public async Task RefusalReturnsApology()
    {
        _client.Always(Response("refusal"));
        Assert.Equal("Sorry, I can't help with that request.", await _gen.GenerateResponseAsync("q"));
    }

    [Fact]
    public async Task HistoryGoesIntoSystemPrompt()
    {
        _client.Always(Response("end_turn", Text("ok")));
        await _gen.GenerateResponseAsync("q", conversationHistory: "User: hi\nAssistant: hello");
        var system = Calls[0].System;
        Assert.StartsWith(AiGenerator.SystemPrompt, system);
        Assert.Contains("Previous conversation:\nUser: hi\nAssistant: hello", system);
    }

    [Fact]
    public async Task NoToolsMeansNoToolParams()
    {
        _client.Always(Response("end_turn", Text("ok")));
        await _gen.GenerateResponseAsync("q");
        Assert.Null(Calls[0].Tools);
        Assert.Null(Calls[0].ToolChoice);
    }

    // --- Sequential rounds -------------------------------------------------------------

    [Fact]
    public async Task TwoSequentialToolRoundsThenFinalAnswer()
    {
        // Outline of course X -> title of lesson 4 -> search for that topic -> answer
        var c1 = new[] { Thinking(), ToolUse("get_course_outline", new { course_name = "X" }, "o1") };
        var c2 = new[] { Thinking(), ToolUse("search_course_content", new { query = "Soil Composition" }, "s1") };
        _client.Then(
            new AiResponse("tool_use", c1),
            new AiResponse("tool_use", c2),
            Response("end_turn", Text("Course Y covers soil composition.")));
        var tm = new FakeToolManager().Returns("Lesson 4: Soil Composition", "[Course Y] soil text");

        var output = await _gen.GenerateResponseAsync("course like lesson 4 of X?", tools: Tools, toolManager: tm);

        Assert.Equal("Course Y covers soil composition.", output);
        Assert.Equal(["get_course_outline", "search_course_content"], tm.Calls.Select(c => c.Name));
        Assert.Equal("X", tm.Calls[0].Input["course_name"].GetString());
        Assert.Equal("Soil Composition", tm.Calls[1].Input["query"].GetString());

        Assert.Equal(3, Calls.Count);
        Assert.Equal(["auto", "auto", "none"], Calls.Select(c => c.ToolChoice));
        Assert.Single(Calls[0].Messages);
        Assert.Equal(3, Calls[1].Messages.Count);

        var m = Calls[2].Messages;
        Assert.Equal(5, m.Count);
        Assert.Equal(new UserText("course like lesson 4 of X?"), m[0]);
        Assert.Same(c1, ((AssistantTurn)m[1]).Content);
        Assert.Equal([Result("o1", "Lesson 4: Soil Composition")], ((ToolResults)m[2]).Results);
        Assert.Same(c2, ((AssistantTurn)m[3]).Content);
        Assert.Equal([Result("s1", "[Course Y] soil text")], ((ToolResults)m[4]).Results);

        Assert.All(Calls, c => Assert.Equal(Calls[0].System, c.System));
        Assert.All(Calls, c => Assert.Equal(Tools, c.Tools));
    }

    [Fact]
    public async Task NeverMoreThanTwoToolRounds()
    {
        _client.Then(
            Response("tool_use", ToolUse("search_course_content", new { query = "a" }, "t1")),
            Response("tool_use", ToolUse("search_course_content", new { query = "b" }, "t2")),
            Response("tool_use", Text("partial"), ToolUse("search_course_content", new { query = "c" }, "t3")),
            Response("end_turn", Text("SHOULD NOT BE REACHED")));
        var tm = new FakeToolManager().Returns("r");

        var output = await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm);

        Assert.Equal("partial", output);
        Assert.Equal(2, tm.Calls.Count);
        Assert.Equal(3, Calls.Count);
        Assert.Equal("none", Calls[2].ToolChoice);
    }

    [Fact]
    public async Task ErrorStringResultIsNotAFailure()
    {
        _client.Then(
            Response("tool_use", ToolUse("get_course_outline", new { course_name = "Xx" }, "t1")),
            Response("tool_use", ToolUse("get_course_outline", new { course_name = "X" }, "t2")),
            Response("end_turn", Text("outline")));
        var tm = new FakeToolManager().Returns("No course found matching 'Xx'", "Course X outline");

        Assert.Equal("outline", await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm));
        Assert.Equal(["auto", "auto", "none"], Calls.Select(c => c.ToolChoice));
        Assert.Equal(2, tm.Calls.Count);
    }

    // --- Robustness: a single bad event should not turn into an HTTP 500 ----------------

    [Fact]
    public async Task ToolExceptionIsReportedToClaudeNotRaised()
    {
        _client.Then(
            Response("tool_use", ToolUse("search_course_content", new { query = "x" }, "t1")),
            Response("end_turn", Text("Sorry, the search failed.")));
        var tm = new FakeToolManager().Returns(new InvalidOperationException("chroma exploded"));

        var output = await _gen.GenerateResponseAsync("q", tools: [SearchTool], toolManager: tm);

        Assert.Equal("Sorry, the search failed.", output);
        Assert.Single(tm.Calls);
        Assert.Equal(2, Calls.Count);
        Assert.Equal("none", Calls[1].ToolChoice); // a failure ends tool use
        Assert.Equal([SearchTool], Calls[1].Tools);
        var result = Assert.Single(((ToolResults)Calls[1].Messages[2]).Results);
        Assert.Equal("t1", result.ToolUseId);
        Assert.True(result.IsError);
        Assert.Contains("chroma exploded", result.Content);
    }

    [Fact]
    public async Task ToolErrorInRoundTwoForcesFinalAnswer()
    {
        _client.Then(
            Response("tool_use", ToolUse("get_course_outline", new { course_name = "X" }, "t1")),
            Response("tool_use", ToolUse("search_course_content", new { query = "y" }, "t2")),
            Response("end_turn", Text("Partial answer.")));
        var tm = new FakeToolManager().Returns("ok", new InvalidOperationException("boom"));

        var output = await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm);

        Assert.Equal("Partial answer.", output);
        Assert.Equal(3, Calls.Count);
        Assert.Equal("none", Calls[2].ToolChoice);
        var result = Assert.Single(((ToolResults)Calls[2].Messages[4]).Results);
        Assert.Equal("t2", result.ToolUseId);
        Assert.True(result.IsError);
        Assert.Contains("boom", result.Content);
    }

    [Fact]
    public async Task FailureInOneParallelCallStillReturnsAllResults()
    {
        _client.Then(
            Response("tool_use",
                ToolUse("search_course_content", new { query = "a" }, "t1"),
                ToolUse("get_course_outline", new { course_name = "b" }, "t2")),
            Response("end_turn", Text("done")));
        var tm = new FakeToolManager().Returns(new InvalidOperationException("x"), "r2");

        Assert.Equal("done", await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm));
        Assert.Equal(2, Calls.Count);
        Assert.Equal("none", Calls[1].ToolChoice);
        var results = ((ToolResults)Calls[1].Messages[2]).Results;
        Assert.Equal("t1", results[0].ToolUseId);
        Assert.True(results[0].IsError);
        Assert.Equal(Result("t2", "r2"), results[1]);
    }

    [Fact]
    public async Task ApiErrorDoesNotCrash()
    {
        _client.Then(new AiApiException("Overloaded"));
        var output = await _gen.GenerateResponseAsync("q", tools: [SearchTool], toolManager: new FakeToolManager());
        Assert.Equal(AiGenerator.ApiErrorMessage, output);
    }

    [Fact]
    public async Task ApiErrorAfterToolRoundDoesNotCrash()
    {
        _client.Then(
            Response("tool_use", ToolUse("search_course_content", new { query = "a" }, "t1")),
            new AiApiException("Overloaded"));
        var tm = new FakeToolManager().Returns("r");

        var output = await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm);

        Assert.False(string.IsNullOrEmpty(output));
        Assert.Single(tm.Calls);
    }

    [Fact]
    public async Task RefusalInSecondRoundReturnsApology()
    {
        _client.Then(
            Response("tool_use", ToolUse("search_course_content", new { query = "a" }, "t1")),
            Response("refusal"));
        var tm = new FakeToolManager().Returns("r");

        Assert.Equal("Sorry, I can't help with that request.", await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm));
        Assert.Equal(2, Calls.Count);
    }

    [Fact]
    public async Task EmptyFinalTextReturnsFallback()
    {
        _client.Always(Response("max_tokens", Thinking()));
        var tm = new FakeToolManager();

        Assert.Equal(AiGenerator.EmptyAnswerMessage, await _gen.GenerateResponseAsync("q", tools: Tools, toolManager: tm));
        Assert.Single(Calls);
        Assert.Empty(tm.Calls);
    }

    [Fact]
    public async Task ToolUseWithoutToolManagerMakesSingleCall()
    {
        _client.Always(Response("tool_use", Text("Let me check."), ToolUse("search_course_content", new { query = "a" })));
        Assert.Equal("Let me check.", await _gen.GenerateResponseAsync("q", tools: Tools));
        Assert.Single(Calls);
    }
}

using System.Text.Json;
using RagChatbot.Ai;
using RagChatbot.Embeddings;

namespace RagChatbot.Tests;

/// <summary>Fake Claude responses and shared test data (port of conftest.py).</summary>
public static class TestData
{
    public const string FixtureCourseTitle = "Gardening Fundamentals for Testers";
    public const string FixtureCourseLink = "https://example.com/courses/gardening";

    public static readonly Dictionary<int, string> FixtureLessonLinks = new()
    {
        [0] = "https://example.com/courses/gardening/lesson/0",
        [1] = "https://example.com/courses/gardening/lesson/1",
        // Lesson 2 deliberately has no link: sources must fall back to the course link
    };

    public static readonly string FixtureCourseText = $"""
        Course Title: {FixtureCourseTitle}
        Course Link: {FixtureCourseLink}
        Course Instructor: Test Instructor

        Lesson 0: Introduction
        Lesson Link: {FixtureLessonLinks[0]}
        Welcome to the gardening course. In this course you will learn how plants grow. We will cover soil, water and sunlight.

        Lesson 1: Soil Composition
        Lesson Link: {FixtureLessonLinks[1]}
        Healthy soil is a mix of sand, silt and clay. Compost adds organic matter to the soil. Earthworms aerate the soil and improve drainage.

        Lesson 2: Watering Schedules
        Tomatoes need deep watering two or three times per week. Watering in the early morning reduces evaporation. Overwatering causes root rot in most vegetables.

        """;

    /// <summary>Write the fixture course to a new temp folder and return the folder.</summary>
    public static string WriteFixtureDocs()
    {
        var dir = Directory.CreateTempSubdirectory("ragdocs_").FullName;
        File.WriteAllText(Path.Combine(dir, "gardening.txt"), FixtureCourseText);
        return dir;
    }

    // --- Fake Claude responses ---------------------------------------------------

    public static AiBlock Text(string text) => AiBlock.TextBlock(text);

    public static AiBlock Thinking() => AiBlock.ThinkingBlock();

    public static AiBlock ToolUse(string name, object input, string id = "toolu_1") =>
        AiBlock.ToolUse(id, name, Input(input));

    public static AiResponse Response(string stopReason, params AiBlock[] content) => new(stopReason, content);

    public static IReadOnlyDictionary<string, JsonElement> Input(object input) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(input))!;
}

/// <summary>An <see cref="IMessageClient"/> that returns scripted responses and records every request.</summary>
public class ScriptedClient : IMessageClient
{
    private readonly Queue<Func<AiResponse>> _script = new();
    private AiResponse? _always;

    public List<AiRequest> Requests { get; } = [];

    /// <summary>Return these responses (or throw these exceptions) in order.</summary>
    public ScriptedClient Then(params object[] steps)
    {
        foreach (var step in steps)
        {
            switch (step)
            {
                case AiResponse r: _script.Enqueue(() => r); break;
                case Exception e: _script.Enqueue(() => throw e); break;
                default: throw new ArgumentException($"Unsupported step {step}");
            }
        }
        return this;
    }

    /// <summary>Return this response for every call.</summary>
    public ScriptedClient Always(AiResponse response)
    {
        _always = response;
        return this;
    }

    public void Reset()
    {
        _script.Clear();
        _always = null;
        Requests.Clear();
    }

    public Task<AiResponse> CreateAsync(AiRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        if (_script.Count > 0) return Task.FromResult(_script.Dequeue()());
        if (_always is not null) return Task.FromResult(_always);
        throw new InvalidOperationException("ScriptedClient: no response scripted for this call");
    }
}

/// <summary>A <see cref="ToolManager"/> whose tool execution is scripted, recording every call.</summary>
public class FakeToolManager : ToolManager
{
    private readonly Queue<Func<string>> _results = new();

    public List<(string Name, IReadOnlyDictionary<string, JsonElement> Input)> Calls { get; } = [];

    /// <summary>Return these strings (or throw these exceptions) in order; the last one repeats.</summary>
    public FakeToolManager Returns(params object[] results)
    {
        foreach (var r in results)
        {
            switch (r)
            {
                case string s: _results.Enqueue(() => s); break;
                case Exception e: _results.Enqueue(() => throw e); break;
                default: throw new ArgumentException($"Unsupported result {r}");
            }
        }
        return this;
    }

    public override string ExecuteTool(string toolName, IReadOnlyDictionary<string, JsonElement> input)
    {
        Calls.Add((toolName, input));
        if (_results.Count == 0) return "";
        var next = _results.Count > 1 ? _results.Dequeue() : _results.Peek();
        return next();
    }
}

/// <summary>Loads the real all-MiniLM-L6-v2 embedder once for all tests (downloads it on first use).</summary>
public static class SharedEmbedder
{
    private static readonly Lazy<MiniLmEmbedder> Instance = new(() => MiniLmEmbedder.Load(new Config().ModelsPath));

    public static IEmbedder Value => Instance.Value;
}

/// <summary>A real VectorStore in a temp dir, loaded with the fixture course (shared by a test class).</summary>
public sealed class FixtureStore : IDisposable
{
    public string DbPath { get; } = Directory.CreateTempSubdirectory("ragdb_").FullName;
    public VectorStore Store { get; }

    public FixtureStore()
    {
        Store = new VectorStore(DbPath, SharedEmbedder.Value, maxResults: 5);
        var docs = TestData.WriteFixtureDocs();
        var (course, chunks) = new DocumentProcessor(800, 100).ProcessCourseDocument(Path.Combine(docs, "gardening.txt"));
        Store.AddCourseMetadata(course);
        Store.AddCourseContent(chunks);
    }

    public void Dispose()
    {
        try { Directory.Delete(DbPath, recursive: true); } catch (IOException) { }
    }
}

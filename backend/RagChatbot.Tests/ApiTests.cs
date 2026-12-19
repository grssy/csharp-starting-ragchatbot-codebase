using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace RagChatbot.Tests;

/// <summary>A RAG system stand-in with happy-path return values, recording queries.</summary>
public class FakeRagSystem : IRagSystem
{
    public const string SampleAnswer = "MCP is a protocol that standardizes how applications provide context to LLMs.";
    public const string GeneratedSessionId = "session_1";

    public static readonly List<string> SampleCourseTitles =
    [
        "Building Towards Computer Use with Anthropic",
        "MCP: Build Rich-Context AI Apps with Anthropic",
    ];

    public static readonly List<Source> SampleSources =
    [
        new("MCP: Build Rich-Context AI Apps with Anthropic - Lesson 1", "https://x/1"),
        new("MCP: Build Rich-Context AI Apps with Anthropic - Lesson 2", null),
    ];

    public FakeSessionManager Sessions { get; } = new();
    public SessionManager SessionManager => Sessions;

    public List<(string Query, string? SessionId)> Queries { get; } = [];
    public Func<(string, List<Source>)> QueryResult { get; set; } = () => (SampleAnswer, SampleSources);
    public Func<CourseAnalytics> Analytics { get; set; } = () => new(SampleCourseTitles.Count, SampleCourseTitles);

    public Task<(string Answer, List<Source> Sources)> QueryAsync(string query, string? sessionId = null, CancellationToken cancellationToken = default)
    {
        Queries.Add((query, sessionId));
        return Task.FromResult(QueryResult());
    }

    public CourseAnalytics GetCourseAnalytics() => Analytics();

    public class FakeSessionManager : SessionManager
    {
        public int Created { get; private set; }

        public override string CreateSession()
        {
            Created++;
            return GeneratedSessionId;
        }
    }
}

/// <summary>API endpoint tests for /api/query, /api/courses, /api/session and /.</summary>
public class ApiTests : IDisposable
{
    private readonly FakeRagSystem _rag = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.ConfigureTestServices(services => services.AddSingleton<IRagSystem>(_rag)));
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;

    // --- /api/query ----------------------------------------------------------------

    [Fact]
    public async Task QueryWithoutSessionCreatesOne()
    {
        var resp = await _client.PostAsJsonAsync("/api/query", new { query = "What is MCP?" });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await Json(resp);
        Assert.Equal(FakeRagSystem.SampleAnswer, body.GetProperty("answer").GetString());
        Assert.Equal(FakeRagSystem.GeneratedSessionId, body.GetProperty("session_id").GetString());
        var sources = body.GetProperty("sources");
        Assert.Equal("MCP: Build Rich-Context AI Apps with Anthropic - Lesson 1", sources[0].GetProperty("text").GetString());
        Assert.Equal("https://x/1", sources[0].GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, sources[1].GetProperty("url").ValueKind);

        Assert.Equal(1, _rag.Sessions.Created);
        Assert.Equal([("What is MCP?", (string?)FakeRagSystem.GeneratedSessionId)], _rag.Queries);
    }

    [Fact]
    public async Task QueryWithExistingSessionReusesIt()
    {
        var resp = await _client.PostAsJsonAsync("/api/query", new { query = "Tell me more", session_id = "abc-123" });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("abc-123", (await Json(resp)).GetProperty("session_id").GetString());
        Assert.Equal(0, _rag.Sessions.Created);
        Assert.Equal([("Tell me more", (string?)"abc-123")], _rag.Queries);
    }

    [Fact]
    public async Task QueryWithNoSources()
    {
        _rag.QueryResult = () => ("General answer", []);
        var resp = await _client.PostAsJsonAsync("/api/query", new { query = "Hi" });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(0, (await Json(resp)).GetProperty("sources").GetArrayLength());
    }

    [Fact]
    public async Task QueryMissingQueryFieldReturns422()
    {
        var resp = await _client.PostAsJsonAsync("/api/query", new { session_id = "abc" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, resp.StatusCode);
        Assert.Empty(_rag.Queries);
    }

    [Fact]
    public async Task QueryWrongTypeReturns422()
    {
        var resp = await _client.PostAsJsonAsync("/api/query", new { query = 123 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, resp.StatusCode);
    }

    [Fact]
    public async Task QueryInvalidJsonReturns422()
    {
        var resp = await _client.PostAsync("/api/query", new StringContent("not json", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, resp.StatusCode);
    }

    [Fact]
    public async Task QueryRagFailureReturns500()
    {
        _rag.QueryResult = () => throw new InvalidOperationException("Anthropic API unavailable");
        var resp = await _client.PostAsJsonAsync("/api/query", new { query = "What is MCP?" });
        Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
        Assert.Equal("Anthropic API unavailable", (await Json(resp)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task QueryGetMethodNotAllowed()
    {
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.GetAsync("/api/query")).StatusCode);
    }

    // --- /api/courses ---------------------------------------------------------------

    [Fact]
    public async Task CoursesReturnsStats()
    {
        var resp = await _client.GetAsync("/api/courses");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await Json(resp);
        Assert.Equal(FakeRagSystem.SampleCourseTitles.Count, body.GetProperty("total_courses").GetInt32());
        Assert.Equal(FakeRagSystem.SampleCourseTitles, body.GetProperty("course_titles").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task CoursesEmptyCatalog()
    {
        _rag.Analytics = () => new(0, []);
        var resp = await _client.GetAsync("/api/courses");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("""{"total_courses":0,"course_titles":[]}""", await resp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CoursesFailureReturns500()
    {
        _rag.Analytics = () => throw new InvalidOperationException("Vector store error");
        var resp = await _client.GetAsync("/api/courses");
        Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
        Assert.Equal("Vector store error", (await Json(resp)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task CoursesPostMethodNotAllowed()
    {
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _client.PostAsync("/api/courses", null)).StatusCode);
    }

    // --- /api/session ----------------------------------------------------------------

    [Fact]
    public async Task DeleteSessionIsIdempotent()
    {
        var resp = await _client.DeleteAsync("/api/session/does-not-exist");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("ok", (await Json(resp)).GetProperty("status").GetString());
    }

    // --- Frontend --------------------------------------------------------------------

    [Fact]
    public async Task RootServesHtml()
    {
        var resp = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.StartsWith("text/html", resp.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Course Materials Assistant", await resp.Content.ReadAsStringAsync());
        Assert.Contains("no-cache", resp.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task UnknownRouteReturns404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/does-not-exist")).StatusCode);
    }
}

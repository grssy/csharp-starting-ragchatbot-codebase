using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using RagChatbot;
using RagChatbot.Ai;
using RagChatbot.Embeddings;

var builder = WebApplication.CreateBuilder(args);

// Same default port as the Python app (overridable with ASPNETCORE_URLS / --urls)
if (string.IsNullOrEmpty(builder.Configuration["urls"]) && string.IsNullOrEmpty(builder.Configuration["ASPNETCORE_URLS"]))
    builder.WebHost.UseUrls("http://localhost:8000");

var config = Config.Load();
builder.Services.AddSingleton(config);

// The RAG system is built lazily, on first use, so tests can replace it without loading the model
builder.Services.AddSingleton<IRagSystem>(sp =>
{
    var embedder = MiniLmEmbedder.Load(config.ModelsPath, config.EmbeddingModel);
    var store = new VectorStore(config.VectorDbPath, embedder, config.MaxResults);
    var generator = new AiGenerator(
        new ClaudeMessageClient(config.AnthropicApiKey, config.AnthropicModel),
        sp.GetRequiredService<ILogger<AiGenerator>>());
    return new RagSystem(config, store, generator);
});

// Enable CORS with permissive settings, as the FastAPI app
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

var app = builder.Build();
app.UseCors();

// --- API endpoints ---------------------------------------------------------------

// Process a query and return the answer with its sources
app.MapPost("/api/query", async (HttpRequest http, IRagSystem rag, CancellationToken ct) =>
{
    var (request, error) = await ReadQueryRequest(http, ct);
    if (request is null)
        return Results.Json(new { detail = error }, statusCode: StatusCodes.Status422UnprocessableEntity);

    try
    {
        // Create session if not provided
        var sessionId = string.IsNullOrEmpty(request.SessionId)
            ? rag.SessionManager.CreateSession()
            : request.SessionId;

        var (answer, sources) = await rag.QueryAsync(request.Query!, sessionId, ct);
        return Results.Json(new QueryResponse(answer, sources, sessionId));
    }
    catch (Exception e)
    {
        return Results.Json(new { detail = e.Message }, statusCode: StatusCodes.Status500InternalServerError);
    }
});

// Delete a conversation session (idempotent: unknown ids also return ok)
app.MapDelete("/api/session/{sessionId}", (string sessionId, IRagSystem rag) =>
{
    rag.SessionManager.DeleteSession(sessionId);
    return Results.Json(new { status = "ok" });
});

// Course analytics and statistics
app.MapGet("/api/courses", (IRagSystem rag) =>
{
    try
    {
        var analytics = rag.GetCourseAnalytics();
        return Results.Json(new CourseStats(analytics.TotalCourses, analytics.CourseTitles));
    }
    catch (Exception e)
    {
        return Results.Json(new { detail = e.Message }, statusCode: StatusCodes.Status500InternalServerError);
    }
});

// --- Frontend: static files from ../frontend, with no-cache headers for development ---

if (Directory.Exists(config.FrontendPath))
{
    var files = new PhysicalFileProvider(config.FrontendPath);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = files,
        OnPrepareResponse = ctx =>
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            ctx.Context.Response.Headers.Pragma = "no-cache";
            ctx.Context.Response.Headers.Expires = "0";
        },
    });
}

// --- Startup: load the course documents ---------------------------------------------

if (app.Services.GetRequiredService<IRagSystem>() is RagSystem ragSystem && Directory.Exists(config.DocsPath))
{
    Console.WriteLine("Loading initial documents...");
    try
    {
        var (courses, chunks) = ragSystem.AddCourseFolder(config.DocsPath, clearExisting: false);
        Console.WriteLine($"Loaded {courses} courses with {chunks} chunks");
    }
    catch (Exception e)
    {
        Console.WriteLine($"Error loading documents: {e.Message}");
    }
}

app.Run();

// Parse and validate the /api/query body; FastAPI answers 422 for a missing or mistyped field.
static async Task<(QueryRequest? Request, string? Error)> ReadQueryRequest(HttpRequest http, CancellationToken ct)
{
    try
    {
        using var doc = await JsonDocument.ParseAsync(http.Body, cancellationToken: ct);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return (null, "Request body must be a JSON object");

        if (!root.TryGetProperty("query", out var query))
            return (null, "Field required: query");
        if (query.ValueKind != JsonValueKind.String)
            return (null, "Input should be a valid string: query");

        string? sessionId = null;
        if (root.TryGetProperty("session_id", out var sid) && sid.ValueKind != JsonValueKind.Null)
        {
            if (sid.ValueKind != JsonValueKind.String)
                return (null, "Input should be a valid string: session_id");
            sessionId = sid.GetString();
        }

        return (new QueryRequest(query.GetString(), sessionId), null);
    }
    catch (JsonException e)
    {
        return (null, $"JSON decode error: {e.Message}");
    }
}

/// <summary>Exposed for WebApplicationFactory in the tests.</summary>
public partial class Program;

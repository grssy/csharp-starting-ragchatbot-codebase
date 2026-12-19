using System.Text.Json;
using System.Text.Json.Serialization;
using RagChatbot.Embeddings;

namespace RagChatbot;

/// <summary>Metadata stored with each content chunk.</summary>
public record ChunkMetadata(
    [property: JsonPropertyName("course_title")] string CourseTitle,
    [property: JsonPropertyName("lesson_number")] int? LessonNumber,
    [property: JsonPropertyName("chunk_index")] int ChunkIndex);

/// <summary>A lesson entry in the course catalog.</summary>
public record LessonInfo(
    [property: JsonPropertyName("lesson_number")] int LessonNumber,
    [property: JsonPropertyName("lesson_title")] string LessonTitle,
    [property: JsonPropertyName("lesson_link")] string? LessonLink);

/// <summary>Title, link and sorted lesson list of a course.</summary>
public record CourseOutline(string Title, string? CourseLink, IReadOnlyList<LessonInfo> Lessons);

/// <summary>Container for search results with metadata (port of SearchResults).</summary>
public record SearchResults(
    IReadOnlyList<string> Documents,
    IReadOnlyList<ChunkMetadata> Metadata,
    IReadOnlyList<float> Distances,
    string? Error = null)
{
    public static SearchResults Empty(string errorMessage) => new([], [], [], errorMessage);

    public bool IsEmpty => Documents.Count == 0;
}

/// <summary>The vector store operations the search tools and the RAG system use.</summary>
public interface IVectorStore
{
    SearchResults Search(string query, string? courseName = null, int? lessonNumber = null, int? limit = null);
    void AddCourseMetadata(Course course);
    void AddCourseContent(IReadOnlyList<CourseChunk> chunks);
    void ClearAllData();
    IReadOnlyList<string> GetExistingCourseTitles();
    int GetCourseCount();
    string? GetCourseLink(string courseTitle);
    string? GetLessonLink(string courseTitle, int lessonNumber);
    CourseOutline? GetCourseOutline(string courseName);
}

/// <summary>
/// Vector storage for course content and metadata, with two collections like the ChromaDB version:
/// <c>course_catalog</c> (one record per course; the embedded document and the ID are the title) and
/// <c>course_content</c> (one record per chunk). Search is exact nearest-neighbour by cosine similarity
/// on normalized embeddings, which ranks the same as ChromaDB's default L2 distance. Each collection is
/// persisted as a JSON file in <c>dbPath</c>.
/// </summary>
public sealed class VectorStore : IVectorStore
{
    private readonly string _dbPath;
    private readonly IEmbedder _embedder;
    private readonly int _maxResults;
    private readonly object _lock = new();

    private List<CatalogRecord> _catalog;
    private List<ContentRecord> _content;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public VectorStore(string dbPath, IEmbedder embedder, int maxResults = 5)
    {
        _dbPath = dbPath;
        _embedder = embedder;
        _maxResults = maxResults;
        Directory.CreateDirectory(dbPath);
        _catalog = LoadCollection<CatalogRecord>("course_catalog");
        _content = LoadCollection<ContentRecord>("course_content");
    }

    /// <summary>
    /// Main search interface: resolves a fuzzy course name, then searches course content
    /// with an optional course and/or lesson filter.
    /// </summary>
    public SearchResults Search(string query, string? courseName = null, int? lessonNumber = null, int? limit = null)
    {
        // Step 1: Resolve course name if provided
        string? courseTitle = null;
        if (!string.IsNullOrEmpty(courseName))
        {
            courseTitle = ResolveCourseName(courseName);
            if (courseTitle is null)
                return SearchResults.Empty($"No course found matching '{courseName}'");
        }

        // Step 2 + 3: Filter and search course content
        var searchLimit = limit ?? _maxResults;
        try
        {
            var queryVector = _embedder.Embed(query);
            List<(ContentRecord Record, float Similarity)> hits;
            lock (_lock)
            {
                hits = _content
                    .Where(r => courseTitle is null || r.Metadata.CourseTitle == courseTitle)
                    .Where(r => lessonNumber is null || r.Metadata.LessonNumber == lessonNumber)
                    .Select(r => (r, Dot(queryVector, r.Embedding)))
                    .OrderByDescending(h => h.Item2)
                    .Take(searchLimit)
                    .ToList();
            }

            return new SearchResults(
                hits.Select(h => h.Record.Document).ToList(),
                hits.Select(h => h.Record.Metadata).ToList(),
                hits.Select(h => 2f - 2f * h.Similarity).ToList()); // squared L2 distance, as ChromaDB reports
        }
        catch (Exception e)
        {
            return SearchResults.Empty($"Search error: {e.Message}");
        }
    }

    /// <summary>Use vector search to find the best matching course by name (top-1, no threshold).</summary>
    private string? ResolveCourseName(string courseName)
    {
        try
        {
            var queryVector = _embedder.Embed(courseName);
            lock (_lock)
            {
                return _catalog
                    .OrderByDescending(c => Dot(queryVector, c.Embedding))
                    .Select(c => c.Title)
                    .FirstOrDefault();
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"Error resolving course name: {e.Message}");
            return null;
        }
    }

    /// <summary>Add course information to the catalog for semantic search. Existing IDs are skipped.</summary>
    public void AddCourseMetadata(Course course)
    {
        var record = new CatalogRecord
        {
            Title = course.Title,
            Instructor = course.Instructor,
            CourseLink = course.CourseLink,
            Lessons = course.Lessons.Select(l => new LessonInfo(l.LessonNumber, l.Title, l.LessonLink)).ToList(),
            Embedding = _embedder.Embed(course.Title),
        };

        lock (_lock)
        {
            if (_catalog.Any(c => c.Title == course.Title)) return;
            _catalog.Add(record);
            SaveCollection("course_catalog", _catalog);
        }
    }

    /// <summary>Add course content chunks to the vector store. Existing IDs are skipped.</summary>
    public void AddCourseContent(IReadOnlyList<CourseChunk> chunks)
    {
        if (chunks.Count == 0) return;

        var records = chunks.Select(chunk => new ContentRecord
        {
            // Use title with chunk index for unique IDs
            Id = $"{chunk.CourseTitle.Replace(' ', '_')}_{chunk.ChunkIndex}",
            Document = chunk.Content,
            Metadata = new ChunkMetadata(chunk.CourseTitle, chunk.LessonNumber, chunk.ChunkIndex),
            Embedding = _embedder.Embed(chunk.Content),
        }).ToList();

        lock (_lock)
        {
            var existing = _content.Select(r => r.Id).ToHashSet();
            _content.AddRange(records.Where(r => existing.Add(r.Id)));
            SaveCollection("course_content", _content);
        }
    }

    /// <summary>Clear all data from both collections.</summary>
    public void ClearAllData()
    {
        lock (_lock)
        {
            _catalog = [];
            _content = [];
            SaveCollection("course_catalog", _catalog);
            SaveCollection("course_content", _content);
        }
    }

    /// <summary>All course titles (the catalog IDs), in insertion order.</summary>
    public IReadOnlyList<string> GetExistingCourseTitles()
    {
        lock (_lock) return _catalog.Select(c => c.Title).ToList();
    }

    public int GetCourseCount()
    {
        lock (_lock) return _catalog.Count;
    }

    public string? GetCourseLink(string courseTitle)
    {
        lock (_lock) return FindCourse(courseTitle)?.CourseLink;
    }

    public string? GetLessonLink(string courseTitle, int lessonNumber)
    {
        lock (_lock)
            return FindCourse(courseTitle)?.Lessons.FirstOrDefault(l => l.LessonNumber == lessonNumber)?.LessonLink;
    }

    /// <summary>Title, link and sorted lesson list for a (fuzzy) course name.</summary>
    public CourseOutline? GetCourseOutline(string courseName)
    {
        var courseTitle = ResolveCourseName(courseName);
        if (courseTitle is null) return null;

        lock (_lock)
        {
            var course = FindCourse(courseTitle);
            if (course is null) return null;
            return new CourseOutline(
                course.Title,
                course.CourseLink,
                course.Lessons.OrderBy(l => l.LessonNumber).ToList());
        }
    }

    private CatalogRecord? FindCourse(string title) => _catalog.FirstOrDefault(c => c.Title == title);

    private static float Dot(float[] a, float[] b)
    {
        var sum = 0f;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    // --- Persistence -----------------------------------------------------------

    private string CollectionFile(string name) => Path.Combine(_dbPath, $"{name}.json");

    private List<T> LoadCollection<T>(string name)
    {
        var file = CollectionFile(name);
        if (!File.Exists(file)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(file), JsonOptions) ?? [];
        }
        catch (JsonException e)
        {
            Console.WriteLine($"Error reading {file}, starting empty: {e.Message}");
            return [];
        }
    }

    private void SaveCollection<T>(string name, List<T> records)
    {
        var file = CollectionFile(name);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(records, JsonOptions));
        File.Move(tmp, file, overwrite: true);
    }

    private sealed class CatalogRecord
    {
        [JsonPropertyName("title")] public required string Title { get; init; }
        [JsonPropertyName("instructor")] public string? Instructor { get; init; }
        [JsonPropertyName("course_link")] public string? CourseLink { get; init; }
        [JsonPropertyName("lessons")] public List<LessonInfo> Lessons { get; init; } = [];
        [JsonPropertyName("embedding")] public required float[] Embedding { get; init; }
    }

    private sealed class ContentRecord
    {
        [JsonPropertyName("id")] public required string Id { get; init; }
        [JsonPropertyName("document")] public required string Document { get; init; }
        [JsonPropertyName("metadata")] public required ChunkMetadata Metadata { get; init; }
        [JsonPropertyName("embedding")] public required float[] Embedding { get; init; }
    }
}

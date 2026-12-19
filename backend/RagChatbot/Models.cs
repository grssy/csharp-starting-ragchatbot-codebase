using System.Text.Json.Serialization;

namespace RagChatbot;

/// <summary>Represents a lesson within a course.</summary>
public record Lesson(int LessonNumber, string Title, string? LessonLink = null);

/// <summary>Represents a complete course with its lessons. The title is the unique identifier.</summary>
public class Course
{
    public required string Title { get; init; }
    public string? CourseLink { get; init; }
    public string? Instructor { get; init; }
    public List<Lesson> Lessons { get; } = [];
}

/// <summary>A text chunk from a course, stored in the vector store.</summary>
public record CourseChunk(string Content, string CourseTitle, int? LessonNumber, int ChunkIndex);

/// <summary>A cited source: display label plus an optional link to the lesson or course.</summary>
public record Source(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("url")] string? Url);

// --- API request/response models (snake_case JSON, as the FastAPI app) ---------

public record QueryRequest(
    [property: JsonPropertyName("query")] string? Query,
    [property: JsonPropertyName("session_id")] string? SessionId);

public record QueryResponse(
    [property: JsonPropertyName("answer")] string Answer,
    [property: JsonPropertyName("sources")] IReadOnlyList<Source> Sources,
    [property: JsonPropertyName("session_id")] string SessionId);

public record CourseStats(
    [property: JsonPropertyName("total_courses")] int TotalCourses,
    [property: JsonPropertyName("course_titles")] IReadOnlyList<string> CourseTitles);

public record CourseAnalytics(int TotalCourses, IReadOnlyList<string> CourseTitles);

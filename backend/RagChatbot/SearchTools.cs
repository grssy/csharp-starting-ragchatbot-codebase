using System.Text.Json;

namespace RagChatbot;

/// <summary>A tool definition in Anthropic's shape: name, description and a JSON object schema.</summary>
public record ToolDefinition(
    string Name,
    string Description,
    IReadOnlyDictionary<string, JsonElement> Properties,
    IReadOnlyList<string> Required);

/// <summary>Interface for all tools (port of the Python Tool ABC).</summary>
public interface ITool
{
    ToolDefinition GetToolDefinition();

    /// <summary>Execute the tool with the input Claude sent. Throws on invalid arguments.</summary>
    string Execute(IReadOnlyDictionary<string, JsonElement> input);
}

/// <summary>Tools that report sources for the UI expose them here (the Python <c>last_sources</c>).</summary>
public interface ISourceTool
{
    List<Source> LastSources { get; set; }
}

/// <summary>Reads tool arguments strictly, like Python keyword arguments.</summary>
internal static class ToolArgs
{
    public static void RejectUnknown(IReadOnlyDictionary<string, JsonElement> input, string tool, params string[] allowed)
    {
        foreach (var key in input.Keys)
            if (!allowed.Contains(key))
                throw new ArgumentException($"{tool}() got an unexpected keyword argument '{key}'");
    }

    public static string RequiredString(IReadOnlyDictionary<string, JsonElement> input, string tool, string name) =>
        OptionalString(input, name)
        ?? throw new ArgumentException($"{tool}() missing 1 required argument: '{name}'");

    public static string? OptionalString(IReadOnlyDictionary<string, JsonElement> input, string name) =>
        input.TryGetValue(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())
            : null;

    public static int? OptionalInt(IReadOnlyDictionary<string, JsonElement> input, string name)
    {
        if (!input.TryGetValue(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
        throw new ArgumentException($"'{name}' must be an integer, got {v.GetRawText()}");
    }

    public static JsonElement Schema(object schema) => JsonSerializer.SerializeToElement(schema);
}

/// <summary>Tool for searching course content with semantic course name matching.</summary>
public class CourseSearchTool(IVectorStore store) : ITool, ISourceTool
{
    public List<Source> LastSources { get; set; } = []; // Sources from the last search

    public ToolDefinition GetToolDefinition() => new(
        "search_course_content",
        "Search course materials with smart course name matching and lesson filtering",
        new Dictionary<string, JsonElement>
        {
            ["query"] = ToolArgs.Schema(new { type = "string", description = "What to search for in the course content" }),
            ["course_name"] = ToolArgs.Schema(new { type = "string", description = "Course title (partial matches work, e.g. 'MCP', 'Introduction')" }),
            ["lesson_number"] = ToolArgs.Schema(new { type = "integer", description = "Specific lesson number to search within (e.g. 1, 2, 3)" }),
        },
        ["query"]);

    public string Execute(IReadOnlyDictionary<string, JsonElement> input)
    {
        ToolArgs.RejectUnknown(input, "execute", "query", "course_name", "lesson_number");
        var query = ToolArgs.RequiredString(input, "execute", "query");
        var courseName = ToolArgs.OptionalString(input, "course_name");
        var lessonNumber = ToolArgs.OptionalInt(input, "lesson_number");
        return Execute(query, courseName, lessonNumber);
    }

    /// <summary>Search and return formatted results, or an error / "no results" message.</summary>
    public string Execute(string query, string? courseName = null, int? lessonNumber = null)
    {
        var results = store.Search(query, courseName, lessonNumber);

        if (results.Error is not null)
            return results.Error;

        if (results.IsEmpty)
        {
            var filterInfo = "";
            if (!string.IsNullOrEmpty(courseName)) filterInfo += $" in course '{courseName}'";
            if (lessonNumber is not null and not 0) filterInfo += $" in lesson {lessonNumber}";
            return $"No relevant content found{filterInfo}.";
        }

        return FormatResults(results);
    }

    /// <summary>Format search results with course and lesson context, and record sources for the UI.</summary>
    private string FormatResults(SearchResults results)
    {
        var formatted = new List<string>();
        var sources = new List<Source>();
        var linkCache = new Dictionary<(string, int?), string?>(); // avoids repeated catalog lookups

        for (var i = 0; i < results.Documents.Count; i++)
        {
            var doc = results.Documents[i];
            var meta = results.Metadata[i];
            var courseTitle = meta.CourseTitle ?? "unknown";
            var lessonNum = meta.LessonNumber;

            var label = lessonNum is not null ? $"{courseTitle} - Lesson {lessonNum}" : courseTitle;
            var header = $"[{label}]";

            // Link to the lesson, or to the course as a fallback
            var key = (courseTitle, lessonNum);
            if (!linkCache.TryGetValue(key, out var url))
            {
                url = lessonNum is not null ? store.GetLessonLink(courseTitle, lessonNum.Value) : null;
                if (string.IsNullOrEmpty(url)) url = store.GetCourseLink(courseTitle);
                linkCache[key] = url;
            }
            sources.Add(new Source(label, url));

            formatted.Add($"{header}\n{doc}");
        }

        LastSources = sources;
        return string.Join("\n\n", formatted);
    }
}

/// <summary>Tool for retrieving a course outline (title, link, lesson list) from the course catalog.</summary>
public class CourseOutlineTool(IVectorStore store) : ITool, ISourceTool
{
    public List<Source> LastSources { get; set; } = [];

    public ToolDefinition GetToolDefinition() => new(
        "get_course_outline",
        "Get a course outline: the course title, course link and the complete "
        + "list of lessons (number and title). Use for questions about a course's "
        + "structure, outline or lesson list.",
        new Dictionary<string, JsonElement>
        {
            ["course_name"] = ToolArgs.Schema(new { type = "string", description = "Course title (partial matches work, e.g. 'MCP', 'Introduction')" }),
        },
        ["course_name"]);

    public string Execute(IReadOnlyDictionary<string, JsonElement> input)
    {
        ToolArgs.RejectUnknown(input, "execute", "course_name");
        return Execute(ToolArgs.RequiredString(input, "execute", "course_name"));
    }

    /// <summary>Return the formatted outline of the best-matching course.</summary>
    public string Execute(string courseName)
    {
        var outline = store.GetCourseOutline(courseName);
        if (outline is null)
            return $"No course found matching '{courseName}'";

        var lines = new List<string>
        {
            $"Course: {outline.Title}",
            $"Link: {(string.IsNullOrEmpty(outline.CourseLink) ? "N/A" : outline.CourseLink)}",
            $"Lessons ({outline.Lessons.Count}):",
        };
        lines.AddRange(outline.Lessons.Select(l => $"Lesson {l.LessonNumber}: {l.LessonTitle}"));

        LastSources = [new Source(outline.Title, outline.CourseLink)];
        return string.Join("\n", lines);
    }
}

/// <summary>Manages available tools for the AI.</summary>
public class ToolManager
{
    private readonly Dictionary<string, ITool> _tools = new(); // insertion order is kept

    /// <summary>Register any tool that implements <see cref="ITool"/>.</summary>
    public void RegisterTool(ITool tool)
    {
        var name = tool.GetToolDefinition().Name;
        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("Tool must have a 'name' in its definition");
        _tools[name] = tool;
    }

    public virtual IReadOnlyList<ToolDefinition> GetToolDefinitions() =>
        _tools.Values.Select(t => t.GetToolDefinition()).ToList();

    /// <summary>Execute a tool by name. Tool exceptions propagate to the caller.</summary>
    public virtual string ExecuteTool(string toolName, IReadOnlyDictionary<string, JsonElement> input) =>
        _tools.TryGetValue(toolName, out var tool) ? tool.Execute(input) : $"Tool '{toolName}' not found";

    /// <summary>Sources of the first registered tool that has any (search tool first).</summary>
    public virtual List<Source> GetLastSources()
    {
        foreach (var tool in _tools.Values)
            if (tool is ISourceTool { LastSources.Count: > 0 } s)
                return s.LastSources;
        return [];
    }

    /// <summary>Reset sources from all tools that track sources.</summary>
    public virtual void ResetSources()
    {
        foreach (var tool in _tools.Values)
            if (tool is ISourceTool s)
                s.LastSources = [];
    }
}

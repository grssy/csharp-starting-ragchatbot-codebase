using static RagChatbot.Tests.TestData;

namespace RagChatbot.Tests;

/// <summary>A hand-written stand-in for the vector store, recording search calls.</summary>
public class FakeVectorStore : IVectorStore
{
    public SearchResults NextResults { get; set; } = new([], [], []);
    public List<(string Query, string? CourseName, int? LessonNumber)> SearchCalls { get; } = [];
    public Func<string, int, string?> LessonLink { get; set; } = (title, n) => $"https://x/{title}/{n}";
    public string? CourseLink { get; set; } = "https://x/course";

    public SearchResults Search(string query, string? courseName = null, int? lessonNumber = null, int? limit = null)
    {
        SearchCalls.Add((query, courseName, lessonNumber));
        return NextResults;
    }

    public string? GetLessonLink(string courseTitle, int lessonNumber) => LessonLink(courseTitle, lessonNumber);
    public string? GetCourseLink(string courseTitle) => CourseLink;

    public void AddCourseMetadata(Course course) => throw new NotSupportedException();
    public void AddCourseContent(IReadOnlyList<CourseChunk> chunks) => throw new NotSupportedException();
    public void ClearAllData() => throw new NotSupportedException();
    public IReadOnlyList<string> GetExistingCourseTitles() => [];
    public int GetCourseCount() => 0;
    public CourseOutline? GetCourseOutline(string courseName) => null;

    public static SearchResults Results(params (string Doc, string Course, int? Lesson)[] items) => new(
        items.Select(i => i.Doc).ToList(),
        items.Select((i, n) => new ChunkMetadata(i.Course, i.Lesson, n)).ToList(),
        items.Select(_ => 0.1f).ToList());
}

/// <summary>Unit tests for CourseSearchTool.Execute with a fake store.</summary>
public class SearchToolWithFakeStoreTests
{
    private readonly FakeVectorStore _store = new();
    private readonly CourseSearchTool _tool;

    public SearchToolWithFakeStoreTests() => _tool = new CourseSearchTool(_store);

    [Fact]
    public void PassesArgumentsToStoreSearch()
    {
        _tool.Execute(Input(new { query = "soil", course_name = "Garden", lesson_number = 1 }));
        Assert.Equal([("soil", (string?)"Garden", (int?)1)], _store.SearchCalls);
    }

    [Fact]
    public void FormatsResultsWithCourseAndLessonHeader()
    {
        _store.NextResults = FakeVectorStore.Results(("Doc A", "Course X", 2), ("Doc B", "Course Y", null));
        var output = _tool.Execute("anything");
        Assert.Equal("[Course X - Lesson 2]\nDoc A\n\n[Course Y]\nDoc B", output);
    }

    [Fact]
    public void SetsLastSourcesWithLessonLinks()
    {
        _store.NextResults = FakeVectorStore.Results(("Doc A", "Course X", 2));
        _tool.Execute("anything");
        Assert.Equal([new Source("Course X - Lesson 2", "https://x/Course X/2")], _tool.LastSources);
    }

    [Fact]
    public void SourceFallsBackToCourseLink()
    {
        _store.LessonLink = (_, _) => null;
        _store.NextResults = FakeVectorStore.Results(("Doc A", "Course X", 3));
        _tool.Execute("anything");
        Assert.Equal([new Source("Course X - Lesson 3", "https://x/course")], _tool.LastSources);
    }

    [Fact]
    public void ReturnsStoreErrorVerbatim()
    {
        _store.NextResults = SearchResults.Empty("No course found matching 'Zzz'");
        Assert.Equal("No course found matching 'Zzz'", _tool.Execute("q", courseName: "Zzz"));
    }

    [Fact]
    public void EmptyResultsMessageIncludesFilters()
    {
        var output = _tool.Execute("q", courseName: "Garden", lessonNumber: 4);
        Assert.Equal("No relevant content found in course 'Garden' in lesson 4.", output);
    }

    [Fact]
    public void UnexpectedArgumentThrows()
    {
        // Claude occasionally invents parameters; the AI generator turns this into an is_error result
        Assert.Throws<ArgumentException>(() => _tool.Execute(Input(new { query = "soil", course_title = "Gardening" })));
    }

    [Fact]
    public void ConfigMaxResultsIsPositive()
    {
        // MAX_RESULTS=0 makes every search return nothing
        Assert.True(new Config().MaxResults > 0);
    }
}

/// <summary>Integration tests: real vector store and embeddings with the fixture course.</summary>
public class SearchToolWithRealStoreTests(FixtureStore fixture) : IClassFixture<FixtureStore>
{
    [Fact]
    public void UnfilteredQueryReturnsContent()
    {
        var tool = new CourseSearchTool(fixture.Store);
        var output = tool.Execute("how often should tomatoes be watered");
        Assert.Contains("Tomatoes need deep watering", output);
        Assert.NotEmpty(tool.LastSources);
    }

    [Fact]
    public void FuzzyCourseNameResolves()
    {
        var tool = new CourseSearchTool(fixture.Store);
        var output = tool.Execute("compost", courseName: "Gardening");
        Assert.Contains($"[{FixtureCourseTitle}", output);
        Assert.Contains("Compost", output);
    }

    [Fact]
    public void CourseAndLessonFilter()
    {
        var tool = new CourseSearchTool(fixture.Store);
        var output = tool.Execute("soil", courseName: "Gardening", lessonNumber: 1);
        Assert.StartsWith($"[{FixtureCourseTitle} - Lesson 1]", output);
        Assert.All(tool.LastSources, s => Assert.Equal($"{FixtureCourseTitle} - Lesson 1", s.Text));
        Assert.Equal(FixtureLessonLinks[1], tool.LastSources[0].Url);
    }

    [Fact]
    public void LessonWithoutLinkUsesCourseLink()
    {
        var tool = new CourseSearchTool(fixture.Store);
        tool.Execute("watering", courseName: "Gardening", lessonNumber: 2);
        Assert.Equal(FixtureCourseLink, tool.LastSources[0].Url);
    }

    [Fact]
    public void OutlineToolListsAllLessons()
    {
        var tool = new CourseOutlineTool(fixture.Store);
        var output = tool.Execute("gardening");
        Assert.Equal(
            $"Course: {FixtureCourseTitle}\nLink: {FixtureCourseLink}\nLessons (3):\n"
            + "Lesson 0: Introduction\nLesson 1: Soil Composition\nLesson 2: Watering Schedules",
            output);
        Assert.Equal([new Source(FixtureCourseTitle, FixtureCourseLink)], tool.LastSources);
    }
}

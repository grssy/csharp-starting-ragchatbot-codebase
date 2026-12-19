using RagChatbot.Ai;

namespace RagChatbot;

/// <summary>The operations the API endpoints use (lets the API tests mock the RAG system).</summary>
public interface IRagSystem
{
    SessionManager SessionManager { get; }
    Task<(string Answer, List<Source> Sources)> QueryAsync(string query, string? sessionId = null, CancellationToken cancellationToken = default);
    CourseAnalytics GetCourseAnalytics();
}

/// <summary>Main orchestrator for the Retrieval-Augmented Generation system (port of rag_system.py).</summary>
public class RagSystem : IRagSystem
{
    public DocumentProcessor DocumentProcessor { get; }
    public IVectorStore VectorStore { get; }
    public AiGenerator AiGenerator { get; }
    public SessionManager SessionManager { get; }
    public ToolManager ToolManager { get; }
    public CourseSearchTool SearchTool { get; }
    public CourseOutlineTool OutlineTool { get; }

    public RagSystem(Config config, IVectorStore vectorStore, AiGenerator aiGenerator)
    {
        DocumentProcessor = new DocumentProcessor(config.ChunkSize, config.ChunkOverlap);
        VectorStore = vectorStore;
        AiGenerator = aiGenerator;
        SessionManager = new SessionManager(config.MaxHistory);

        // Initialize search tools
        ToolManager = new ToolManager();
        SearchTool = new CourseSearchTool(vectorStore);
        ToolManager.RegisterTool(SearchTool);
        OutlineTool = new CourseOutlineTool(vectorStore);
        ToolManager.RegisterTool(OutlineTool);
    }

    /// <summary>Add a single course document to the knowledge base.</summary>
    public (Course? Course, int ChunkCount) AddCourseDocument(string filePath)
    {
        try
        {
            var (course, chunks) = DocumentProcessor.ProcessCourseDocument(filePath);
            VectorStore.AddCourseMetadata(course);
            VectorStore.AddCourseContent(chunks);
            return (course, chunks.Count);
        }
        catch (Exception e)
        {
            Console.WriteLine($"Error processing course document {filePath}: {e.Message}");
            return (null, 0);
        }
    }

    /// <summary>Add all course documents from a folder, skipping courses that already exist.</summary>
    public (int Courses, int Chunks) AddCourseFolder(string folderPath, bool clearExisting = false)
    {
        var totalCourses = 0;
        var totalChunks = 0;

        if (clearExisting)
        {
            Console.WriteLine("Clearing existing data for fresh rebuild...");
            VectorStore.ClearAllData();
        }

        if (!Directory.Exists(folderPath))
        {
            Console.WriteLine($"Folder {folderPath} does not exist");
            return (0, 0);
        }

        var existingTitles = VectorStore.GetExistingCourseTitles().ToHashSet();
        string[] extensions = [".pdf", ".docx", ".txt"];

        foreach (var filePath in Directory.EnumerateFiles(folderPath).OrderBy(f => f, StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(filePath);
            if (!extensions.Any(ext => fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                continue;

            try
            {
                var (course, chunks) = DocumentProcessor.ProcessCourseDocument(filePath);
                if (!existingTitles.Contains(course.Title))
                {
                    VectorStore.AddCourseMetadata(course);
                    VectorStore.AddCourseContent(chunks);
                    totalCourses++;
                    totalChunks += chunks.Count;
                    Console.WriteLine($"Added new course: {course.Title} ({chunks.Count} chunks)");
                    existingTitles.Add(course.Title);
                }
                else
                {
                    Console.WriteLine($"Course already exists: {course.Title} - skipping");
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"Error processing {fileName}: {e.Message}");
            }
        }

        return (totalCourses, totalChunks);
    }

    /// <summary>Answer a user query with tool-based search. Returns the answer and its sources.</summary>
    public async Task<(string Answer, List<Source> Sources)> QueryAsync(
        string query, string? sessionId = null, CancellationToken cancellationToken = default)
    {
        // Send the user's question as-is: the system prompt already says the questions are about
        // course materials (wrapping it in an English instruction made the model switch languages).
        var history = !string.IsNullOrEmpty(sessionId) ? SessionManager.GetConversationHistory(sessionId) : null;

        var response = await AiGenerator.GenerateResponseAsync(
            query,
            history,
            ToolManager.GetToolDefinitions(),
            ToolManager,
            cancellationToken);

        // Get sources from the tools, then reset them for the next query
        var sources = ToolManager.GetLastSources();
        ToolManager.ResetSources();

        if (!string.IsNullOrEmpty(sessionId))
            SessionManager.AddExchange(sessionId, query, response);

        return (response, sources);
    }

    /// <summary>Analytics about the course catalog.</summary>
    public CourseAnalytics GetCourseAnalytics() =>
        new(VectorStore.GetCourseCount(), VectorStore.GetExistingCourseTitles());
}

namespace RagChatbot;

/// <summary>Configuration settings for the RAG system (port of config.py).</summary>
public class Config
{
    // Anthropic API settings
    public string AnthropicApiKey { get; set; } = "";
    public string AnthropicModel { get; set; } = "claude-sonnet-5-5";

    // Embedding model settings
    public string EmbeddingModel { get; set; } = "all-MiniLM-L6-v2";

    // Document processing settings
    public int ChunkSize { get; set; } = 800;     // Size of text chunks for vector storage
    public int ChunkOverlap { get; set; } = 100;  // Characters to overlap between chunks
    public int MaxResults { get; set; } = 5;      // Maximum search results to return
    public int MaxHistory { get; set; } = 2;      // Number of conversation exchanges to remember

    // Storage paths. Resolved from the repository root (the folder holding RagChatbot.slnx),
    // so the app works whatever the working directory is.
    public string VectorDbPath { get; set; } = RepoPaths.Resolve("backend/RagChatbot/vector_db");
    public string ModelsPath { get; set; } = RepoPaths.Resolve("backend/RagChatbot/models");
    public string DocsPath { get; set; } = RepoPaths.Resolve("docs");
    public string FrontendPath { get; set; } = RepoPaths.Resolve("frontend");

    /// <summary>Build the config from the environment, loading a .env file from the repo root first.</summary>
    public static Config Load()
    {
        DotEnv.Load();
        return new Config
        {
            AnthropicApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") ?? "",
        };
    }
}

/// <summary>Finds the repository root: the closest folder above the working or app directory with RagChatbot.slnx.</summary>
public static class RepoPaths
{
    private static readonly Lazy<string> RootPath = new(FindRoot);

    public static string Root => RootPath.Value;

    public static string Resolve(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    private static string FindRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "RagChatbot.slnx")))
                    return dir.FullName;
        }
        return Directory.GetCurrentDirectory();
    }
}

/// <summary>Minimal .env loader: KEY=VALUE lines, existing environment variables win.</summary>
public static class DotEnv
{
    public static void Load()
    {
        var path = Find();
        if (path is null) return;

        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"', '\'');
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    /// <summary>The .env file at the repository root, if any.</summary>
    private static string? Find()
    {
        var candidate = Path.Combine(RepoPaths.Root, ".env");
        return File.Exists(candidate) ? candidate : null;
    }
}

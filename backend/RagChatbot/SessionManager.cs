using System.Collections.Concurrent;
using System.Globalization;

namespace RagChatbot;

/// <summary>A single message in a conversation.</summary>
public record Message(string Role, string Content);

/// <summary>Manages conversation sessions and message history, in memory (port of session_manager.py).</summary>
public class SessionManager(int maxHistory = 5)
{
    private readonly ConcurrentDictionary<string, List<Message>> _sessions = new();
    private int _sessionCounter;

    public int MaxHistory { get; } = maxHistory;

    /// <summary>Create a new conversation session with an id like "session_1".</summary>
    public virtual string CreateSession()
    {
        var id = $"session_{Interlocked.Increment(ref _sessionCounter)}";
        _sessions[id] = [];
        return id;
    }

    /// <summary>Add a message, keeping at most <c>MaxHistory</c> exchanges.</summary>
    public void AddMessage(string sessionId, string role, string content)
    {
        var messages = _sessions.GetOrAdd(sessionId, _ => []);
        lock (messages)
        {
            messages.Add(new Message(role, content));
            var max = MaxHistory * 2;
            if (messages.Count > max)
                messages.RemoveRange(0, messages.Count - max);
        }
    }

    /// <summary>Add a complete question-answer exchange.</summary>
    public void AddExchange(string sessionId, string userMessage, string assistantMessage)
    {
        AddMessage(sessionId, "user", userMessage);
        AddMessage(sessionId, "assistant", assistantMessage);
    }

    /// <summary>Formatted history ("User: ...\nAssistant: ..."), or null when there is none.</summary>
    public string? GetConversationHistory(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || !_sessions.TryGetValue(sessionId, out var messages))
            return null;

        lock (messages)
        {
            if (messages.Count == 0) return null;
            return string.Join("\n", messages.Select(m => $"{Title(m.Role)}: {m.Content}"));
        }
    }

    /// <summary>Remove a session entirely. Returns true if it existed.</summary>
    public bool DeleteSession(string sessionId) => _sessions.TryRemove(sessionId, out _);

    /// <summary>Clear all messages from a session.</summary>
    public void ClearSession(string sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var messages))
            lock (messages) messages.Clear();
    }

    // Python's str.title() for the role names used here
    private static string Title(string role) =>
        role.Length == 0 ? role : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(role.ToLowerInvariant());
}

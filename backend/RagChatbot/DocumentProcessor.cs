using System.Text.RegularExpressions;

namespace RagChatbot;

/// <summary>Processes course documents and extracts structured information (port of document_processor.py).</summary>
public partial class DocumentProcessor(int chunkSize, int chunkOverlap)
{
    public int ChunkSize { get; } = chunkSize;
    public int ChunkOverlap { get; } = chunkOverlap;

    // Splits on whitespace that follows ., ! or ? and precedes a capital letter, ignoring common
    // abbreviations (same pattern as the Python version).
    [GeneratedRegex(@"(?<!\w\.\w.)(?<![A-Z][a-z]\.)(?<=\.|\!|\?)\s+(?=[A-Z])")]
    private static partial Regex SentenceEndings();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^Course Title:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CourseTitleLine();

    [GeneratedRegex(@"^Course Link:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CourseLinkLine();

    [GeneratedRegex(@"^Course Instructor:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex InstructorLine();

    [GeneratedRegex(@"^Lesson\s+(\d+):\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex LessonLine();

    [GeneratedRegex(@"^Lesson Link:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex LessonLinkLine();

    /// <summary>Read a file as UTF-8, with newlines normalized to \n (like Python's text mode).</summary>
    public static string ReadFile(string filePath) =>
        File.ReadAllText(filePath).Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Split text into sentence-based chunks with overlap.</summary>
    public List<string> ChunkText(string text)
    {
        text = Whitespace().Replace(text.Trim(), " ");

        var sentences = SentenceEndings().Split(text)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();

        var chunks = new List<string>();
        var i = 0;

        while (i < sentences.Count)
        {
            var currentChunk = new List<string>();
            var currentSize = 0;

            // Build chunk starting from sentence i
            for (var j = i; j < sentences.Count; j++)
            {
                var sentence = sentences[j];
                var spaceSize = currentChunk.Count > 0 ? 1 : 0;
                var totalAddition = sentence.Length + spaceSize;

                if (currentSize + totalAddition > ChunkSize && currentChunk.Count > 0)
                    break;

                currentChunk.Add(sentence);
                currentSize += totalAddition;
            }

            if (currentChunk.Count > 0)
            {
                chunks.Add(string.Join(' ', currentChunk));

                if (ChunkOverlap > 0)
                {
                    // Count backwards from the end of the chunk to find how many sentences to overlap
                    var overlapSize = 0;
                    var overlapSentences = 0;
                    for (var k = currentChunk.Count - 1; k >= 0; k--)
                    {
                        var sentenceLen = currentChunk[k].Length + (k < currentChunk.Count - 1 ? 1 : 0);
                        if (overlapSize + sentenceLen <= ChunkOverlap)
                        {
                            overlapSize += sentenceLen;
                            overlapSentences++;
                        }
                        else
                        {
                            break;
                        }
                    }

                    var nextStart = i + currentChunk.Count - overlapSentences;
                    i = Math.Max(nextStart, i + 1); // Ensure we make progress
                }
                else
                {
                    i += currentChunk.Count;
                }
            }
            else
            {
                i++;
            }
        }

        return chunks;
    }

    /// <summary>
    /// Process a course document with the expected format:
    /// Course Title / Course Link / Course Instructor lines, then "Lesson N: title" markers,
    /// each optionally followed by a "Lesson Link:" line, then the lesson transcript.
    /// </summary>
    public (Course Course, List<CourseChunk> Chunks) ProcessCourseDocument(string filePath)
    {
        var content = ReadFile(filePath);
        var filename = Path.GetFileName(filePath);
        var lines = content.Trim().Split('\n');

        // Extract course metadata from the first lines
        var courseTitle = filename; // Default fallback
        string? courseLink = null;
        var instructorName = "Unknown";

        if (lines.Length >= 1 && lines[0].Trim().Length > 0)
        {
            var titleMatch = CourseTitleLine().Match(lines[0].Trim());
            courseTitle = titleMatch.Success ? titleMatch.Groups[1].Value.Trim() : lines[0].Trim();
        }

        for (var i = 1; i < Math.Min(lines.Length, 4); i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;

            var linkMatch = CourseLinkLine().Match(line);
            if (linkMatch.Success)
            {
                courseLink = linkMatch.Groups[1].Value.Trim();
                continue;
            }

            var instructorMatch = InstructorLine().Match(line);
            if (instructorMatch.Success)
            {
                instructorName = instructorMatch.Groups[1].Value.Trim();
            }
        }

        var course = new Course
        {
            Title = courseTitle,
            CourseLink = courseLink,
            Instructor = instructorName != "Unknown" ? instructorName : null,
        };

        // Process lessons and create chunks
        var courseChunks = new List<CourseChunk>();
        int? currentLesson = null;
        string? lessonTitle = null;
        string? lessonLink = null;
        var lessonContent = new List<string>();
        var chunkCounter = 0;

        // Start processing after the metadata lines
        var startIndex = 3;
        if (lines.Length > 3 && lines[3].Trim().Length == 0)
            startIndex = 4; // Skip empty line after instructor

        var idx = startIndex;
        while (idx < lines.Length)
        {
            var line = lines[idx];
            var lessonMatch = LessonLine().Match(line.Trim());

            if (lessonMatch.Success)
            {
                // Process previous lesson if it exists
                if (currentLesson is not null && lessonContent.Count > 0)
                {
                    var lessonText = string.Join('\n', lessonContent).Trim();
                    if (lessonText.Length > 0)
                    {
                        course.Lessons.Add(new Lesson(currentLesson.Value, lessonTitle!, lessonLink));

                        var chunks = ChunkText(lessonText);
                        for (var c = 0; c < chunks.Count; c++)
                        {
                            // For the first chunk of each lesson, add lesson context
                            var chunkWithContext = c == 0
                                ? $"Lesson {currentLesson} content: {chunks[c]}"
                                : chunks[c];
                            courseChunks.Add(new CourseChunk(chunkWithContext, course.Title, currentLesson, chunkCounter));
                            chunkCounter++;
                        }
                    }
                }

                // Start new lesson
                currentLesson = int.Parse(lessonMatch.Groups[1].Value);
                lessonTitle = lessonMatch.Groups[2].Value.Trim();
                lessonLink = null;

                // Check if next line is a lesson link
                if (idx + 1 < lines.Length)
                {
                    var linkMatch = LessonLinkLine().Match(lines[idx + 1].Trim());
                    if (linkMatch.Success)
                    {
                        lessonLink = linkMatch.Groups[1].Value.Trim();
                        idx++; // Skip the link line so it's not added to content
                    }
                }

                lessonContent = [];
            }
            else
            {
                lessonContent.Add(line);
            }

            idx++;
        }

        // Process the last lesson
        if (currentLesson is not null && lessonContent.Count > 0)
        {
            var lessonText = string.Join('\n', lessonContent).Trim();
            if (lessonText.Length > 0)
            {
                course.Lessons.Add(new Lesson(currentLesson.Value, lessonTitle!, lessonLink));

                foreach (var chunk in ChunkText(lessonText))
                {
                    // For any chunk of the last lesson, add lesson context & course title
                    var chunkWithContext = $"Course {courseTitle} Lesson {currentLesson} content: {chunk}";
                    courseChunks.Add(new CourseChunk(chunkWithContext, course.Title, currentLesson, chunkCounter));
                    chunkCounter++;
                }
            }
        }

        // If no lessons found, treat entire content as one document
        if (courseChunks.Count == 0 && lines.Length > 2)
        {
            var remaining = string.Join('\n', lines.Skip(startIndex)).Trim();
            if (remaining.Length > 0)
            {
                foreach (var chunk in ChunkText(remaining))
                {
                    courseChunks.Add(new CourseChunk(chunk, course.Title, null, chunkCounter));
                    chunkCounter++;
                }
            }
        }

        return (course, courseChunks);
    }
}

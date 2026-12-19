# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

A RAG chatbot that answers questions about course transcripts. It is a C# port of the Python/FastAPI app `starting-ragchatbot-codebase`: same frontend, same API and same behavior.
- **Backend:** ASP.NET Core Minimal API on .NET 10.
- **Claude:** used through the official `Anthropic` NuGet SDK, with tool use.
- **Embeddings:** local `all-MiniLM-L6-v2` through ONNX Runtime.
- **Vector store:** in-process, saved as JSON files.
- **Frontend:** vanilla HTML/JS in `frontend/`, served by the same app.

## Commands

```bash
cd backend/RagChatbot && dotnet run      # run the server on http://localhost:8000
./run.sh                                  # same, from the repo root (Git Bash on Windows)
dotnet build                              # build the solution (RagChatbot.slnx)
dotnet test                               # all tests; live tests are skipped
RUN_LIVE=1 dotnet test --filter FullyQualifiedName~LiveTests   # real API calls
```

- `ANTHROPIC_API_KEY` comes from the environment or from `.env` at the repo root (`DotEnv` in `Config.cs`).
- Paths come from the repo root, which is found by looking for `RagChatbot.slnx` (`RepoPaths` in `Config.cs`), so the app runs from any working directory.
- The first run downloads the ONNX model into `backend/RagChatbot/models/`. The tests use the same folder.
- `frontend/` has its own Prettier/ESLint tooling (`frontend/package.json`). It is unrelated to the backend.

## Architecture (`backend/RagChatbot/`)

`Program.cs` registers `IRagSystem` as a lazy singleton, which lets the API tests replace it without loading the model. It exposes:
- `POST /api/query`
- `GET /api/courses`
- `DELETE /api/session/{id}`
- the static frontend

On startup, it indexes `docs/`. JSON is snake_case through `[JsonPropertyName]` in `Models.cs`. The frontend depends on that shape.

`RagSystem` is the composition root. It wires `DocumentProcessor`, `IVectorStore`, `AiGenerator` and `SessionManager`, and registers `CourseSearchTool` and `CourseOutlineTool` in a `ToolManager`.

### Query flow (tool-based, not classic RAG)

1. `RagSystem.QueryAsync` sends the query as-is. The session history goes into the **system prompt** as a string.
2. `AiGenerator.GenerateResponseAsync` runs **at most 2 tool rounds**, each a separate API request:
   - `tool_choice` is auto, auto, then a final call with none.
   - Tool use stops early when Claude answers without tools, or when a tool throws. A thrown exception becomes an `is_error` result.
   - `system` and `tools` stay identical on every call, and assistant blocks are replayed unchanged (thinking blocks require both).
   - API errors return `ApiErrorMessage`. The generator never returns an empty string.
3. `AiGenerator` uses the SDK only through `IMessageClient`, with the small types in `Ai/AiTypes.cs`. `ClaudeMessageClient` is the only file that touches the Anthropic SDK. It calls the beta Messages endpoint with:
   - `Fallbacks = new Default()` and the beta `server-side-fallback-2026-07-01`;
   - effort `low` and `max_tokens` 16000.

   Assistant blocks are replayed through `new BetaContentBlockParam(block.Json)`.
4. Sources travel through side-channel state: tools that implement `ISourceTool` set `LastSources`. `ToolManager.GetLastSources` returns the first non-empty one, and `RagSystem` resets them after each query.

To add a tool, implement `ITool` (`GetToolDefinition` + `Execute(input)`), add `ISourceTool` if it reports sources, and register it in the `RagSystem` constructor. Reject unknown arguments (`ToolArgs.RejectUnknown`), as Python keyword arguments do.

### Vector store (`VectorStore.cs`)

There are two collections, `course_catalog` and `course_content`, in `backend/RagChatbot/vector_db/*.json`. In the catalog, the course title is both the ID and the embedded text.
- Search is exact cosine similarity on L2-normalized embeddings. It ranks the same as ChromaDB's default L2 distance, and the reported distance is `2 - 2·cos`.
- `Search` resolves a fuzzy `courseName` with a top-1 semantic match on the catalog, with no threshold. It then filters content by title and/or lesson.
- **To pick up edits to a course file, delete `backend/RagChatbot/vector_db/`.**

### Ingestion (`DocumentProcessor.cs`)

A line-by-line port of the Python version: same regexes, and sentence chunking at 800/100. The chunk text and the embeddings match the Python/ChromaDB index exactly.
- The "finalize lesson" logic exists twice, with **different prefixes**: `Lesson N content:` for earlier lessons, `Course X Lesson N content:` for the last lesson. Keep the two in sync deliberately.
- Expected format: `Course Title:` / `Course Link:` / `Course Instructor:`, then `Lesson N: title` markers, each optionally followed by a `Lesson Link:` line.

### Sessions

`SessionManager` keeps sessions in memory, with ids `session_N`. It keeps the last `MaxHistory` (2) exchanges, and sessions are lost on restart.

## Tests (`backend/RagChatbot.Tests/`, xUnit)

- **Unit tests:** `AiGeneratorTests` uses `ScriptedClient`, which returns scripted `AiResponse` values and records each `AiRequest`. `FakeToolManager` and `FakeVectorStore` stand in for the real classes.
- **Integration tests:** `SearchToolWithRealStoreTests` and `RagSystemTests` use the real embedder and a temp vector store loaded with the fixture course (`TestData`).
- **API tests:** `ApiTests` uses `WebApplicationFactory<Program>` with a `FakeRagSystem`.
- **Live tests:** `LiveTests` uses `[LiveFact]` and is skipped unless `RUN_LIVE=1`.

## Configuration

All tunables are in `Config.cs`: model (`claude-sonnet-5-5`), embedding model, chunk size and overlap, `MaxResults`, `MaxHistory`, and paths.

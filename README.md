# Course Materials RAG System (C#)

A Retrieval-Augmented Generation (RAG) chatbot that answers questions about course transcripts.
This is a C# / ASP.NET Core port of the Python/FastAPI [starting-ragchatbot-codebase](https://github.com/grssy/starting-ragchatbot-codebase): the frontend and the behavior are the same, and the whole backend is in C#.

- **Claude** through the official [`Anthropic`](https://www.nuget.org/packages/Anthropic) .NET SDK, with tool use (up to 2 sequential tool rounds per question)
- **Embeddings** with the same `all-MiniLM-L6-v2` model, run locally through ONNX Runtime
- **Vector search** in-process (no ChromaDB, no Docker, no Python), persisted as JSON files
- **Frontend**: the original vanilla HTML/CSS/JS, served by the same app

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- An Anthropic API key
- Internet access on the first run: the embedding model (~90 MB) is downloaded from Hugging Face into `backend/RagChatbot/models/`

## Setup

Create a `.env` file in the repository root (see `.env.example`):

```bash
ANTHROPIC_API_KEY=your_anthropic_api_key_here
```

## Running

```bash
./run.sh                          # Git Bash on Windows
# or
cd backend/RagChatbot && dotnet run
```

Open http://localhost:8000. On startup the app indexes the courses in `docs/`. Courses already in the index are skipped.

## Tests

```bash
dotnet test                                                # unit, integration and API tests
RUN_LIVE=1 dotnet test --filter FullyQualifiedName~LiveTests   # real API calls (costs tokens)
```

## API

| Method | Path | Description |
|---|---|---|
| `POST` | `/api/query` | `{query, session_id?}` → `{answer, sources: [{text, url}], session_id}` |
| `GET` | `/api/courses` | `{total_courses, course_titles}` |
| `DELETE` | `/api/session/{id}` | Deletes a conversation session |

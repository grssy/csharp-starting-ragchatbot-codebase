#!/usr/bin/env bash
# Start the RAG chatbot (C# backend + static frontend) on http://localhost:8000
set -euo pipefail
cd "$(dirname "$0")/backend/RagChatbot"

if [ ! -f ../../.env ] && [ -z "${ANTHROPIC_API_KEY:-}" ]; then
    echo "Warning: no .env file and ANTHROPIC_API_KEY is not set (see .env.example)" >&2
fi

exec dotnet run

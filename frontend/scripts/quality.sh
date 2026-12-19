#!/usr/bin/env bash
# Frontend code quality checks.
#   ./scripts/quality.sh        check formatting (Prettier) and lint (ESLint)
#   ./scripts/quality.sh --fix  auto-format and apply lint fixes
set -euo pipefail
cd "$(dirname "$0")/.."

if [ ! -d node_modules ]; then
    echo "Installing frontend dev dependencies..."
    npm install
fi

if [ "${1:-}" = "--fix" ]; then
    npm run quality:fix
else
    npm run quality
fi

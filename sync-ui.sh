#!/usr/bin/env bash
# Build the Quest mod directly from the repository sources. The UI files already
# use the Quest Il2CppTMPro namespace, so no external UI staging copy is needed.
set -e
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DOTNET="${DOTNET:-dotnet}"
exec "$DOTNET" build "$ROOT/TavernCheatsQuest.csproj" -c Release "$@"

#!/usr/bin/env bash
# Set up the bundled PoB2 headless engine for the overlay.
#
# Clones the PoB2 Community fork (~750 MB, MIT) at the pinned commit the engine
# was built/tested against, injects our headless entrypoint (engine/mcp_entry.lua),
# and installs the Python deps into a venv. Re-running is safe (idempotent).
#
# Engine transport (POB2_ENGINE_MODE): "native" (default) runs LuaJIT directly —
# no Docker needed. A Windows luajit.exe + lua51.dll is bundled in vendor/luajit;
# on Linux/macOS install luajit yourself (it must be on PATH). "docker" is an
# optional fallback that runs the prebuilt community image.
set -euo pipefail

REPO_URL="https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2.git"
PINNED_COMMIT="ce8bffaba31f8e68cfce70579e1c96465e7c133c"
DOCKER_IMAGE="ghcr.io/pathofbuildingcommunity/pathofbuilding-tests:latest"
MODE="${POB2_ENGINE_MODE:-native}"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
FORK="$ROOT/fork"

command -v git >/dev/null || { echo "ERROR: git not found"; exit 1; }

if [ ! -d "$FORK/.git" ]; then
  echo ">> Cloning PoB2 fork (partial clone, blobs on demand)..."
  git clone --filter=blob:none "$REPO_URL" "$FORK"
fi

echo ">> Checking out pinned commit $PINNED_COMMIT ..."
git -C "$FORK" fetch --filter=blob:none origin "$PINNED_COMMIT" 2>/dev/null || git -C "$FORK" fetch origin
git -C "$FORK" checkout --quiet "$PINNED_COMMIT"

echo ">> Injecting engine/mcp_entry.lua ..."
cp "$ROOT/engine/mcp_entry.lua" "$FORK/src/mcp_entry.lua"

if [ "$MODE" = "docker" ]; then
  echo ">> Pulling the headless Docker image (docker mode) ..."
  command -v docker >/dev/null || { echo "ERROR: docker not found (needed for docker mode)"; exit 1; }
  docker pull "$DOCKER_IMAGE"
else
  # native mode: verify a luajit is reachable (bundled on Windows, PATH elsewhere).
  if [ -x "$ROOT/vendor/luajit/luajit.exe" ] || command -v luajit >/dev/null; then
    echo ">> native mode: luajit OK (bundled or on PATH)."
  else
    echo ">> WARNING: native mode but no luajit found. Install luajit (PATH) or set"
    echo "   POB2_LUAJIT=<path>, or use POB2_ENGINE_MODE=docker."
  fi
fi

# Python deps into a dedicated virtualenv (sidesteps missing-pip and PEP 668).
PY="$(command -v python3 || command -v python || true)"
[ -n "$PY" ] || { echo "ERROR: python3 not found in PATH"; exit 1; }

if [ ! -d "$ROOT/.venv" ]; then
  echo ">> Creating virtualenv (.venv) ..."
  "$PY" -m venv "$ROOT/.venv" || {
    echo "ERROR: could not create the virtualenv."
    echo "       On Debian/Ubuntu install it first:  sudo apt install python3-venv"
    exit 1
  }
fi

VENV_PY="$ROOT/.venv/bin/python"
[ -x "$VENV_PY" ] || VENV_PY="$ROOT/.venv/Scripts/python.exe"  # Windows layout
echo ">> Installing Python deps into .venv ..."
"$VENV_PY" -m pip install --upgrade pip >/dev/null
"$VENV_PY" -m pip install -r "$ROOT/server/requirements.txt"

echo
echo "Done (engine mode: $MODE). The overlay's .mcp.json launches:"
echo "    python -m pob_mcp.server   (PYTHONPATH=$ROOT/server)"
echo "Build the service (cd service && dotnet build) and start the app (cd app && npm start)."

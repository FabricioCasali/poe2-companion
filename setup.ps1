# Set up the bundled PoB2 headless engine for the overlay (Windows / PowerShell).
#
# Clones the PoB2 Community fork (~750 MB, MIT) at the pinned commit the engine
# was built/tested against, injects our headless entrypoint (engine/mcp_entry.lua),
# and installs the Python deps into a venv. Re-running is safe (idempotent).
#
# Engine transport ($env:POB2_ENGINE_MODE): "native" (default) runs the bundled
# LuaJIT directly (vendor/luajit) — no Docker needed. "docker" is an optional
# fallback that runs the prebuilt community image.
$ErrorActionPreference = "Stop"

$RepoUrl      = "https://github.com/PathOfBuildingCommunity/PathOfBuilding-PoE2.git"
$PinnedCommit = "ce8bffaba31f8e68cfce70579e1c96465e7c133c"
$DockerImage  = "ghcr.io/pathofbuildingcommunity/pathofbuilding-tests:latest"
$Mode = if ($env:POB2_ENGINE_MODE) { $env:POB2_ENGINE_MODE } else { "native" }

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Fork = Join-Path $Root "fork"

foreach ($tool in @("git", "python")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "ERROR: '$tool' not found in PATH"
    }
}

if (-not (Test-Path (Join-Path $Fork ".git"))) {
    Write-Host ">> Cloning PoB2 fork (partial clone, blobs on demand)..."
    git clone --filter=blob:none $RepoUrl $Fork
}

Write-Host ">> Checking out pinned commit $PinnedCommit ..."
try   { git -C $Fork fetch --filter=blob:none origin $PinnedCommit }
catch { git -C $Fork fetch origin }
git -C $Fork checkout --quiet $PinnedCommit

Write-Host ">> Injecting engine/mcp_entry.lua ..."
Copy-Item (Join-Path $Root "engine\mcp_entry.lua") (Join-Path $Fork "src\mcp_entry.lua") -Force

if ($Mode -eq "docker") {
    Write-Host ">> Pulling the headless Docker image (docker mode) ..."
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw "ERROR: docker not found (needed for docker mode)" }
    docker pull $DockerImage
} else {
    $luajit = Join-Path $Root "vendor\luajit\luajit.exe"
    if ((Test-Path $luajit) -or (Get-Command luajit -ErrorAction SilentlyContinue)) {
        Write-Host ">> native mode: luajit OK (bundled or on PATH)."
    } else {
        Write-Host ">> WARNING: native mode but no luajit found. Bundle vendor\luajit\luajit.exe,"
        Write-Host "   set POB2_LUAJIT=<path>, put luajit on PATH, or use POB2_ENGINE_MODE=docker."
    }
}

# Python deps into a dedicated virtualenv, so we don't depend on the system pip.
$Py = Get-Command python3 -ErrorAction SilentlyContinue
if (-not $Py) { $Py = Get-Command python -ErrorAction SilentlyContinue }
if (-not $Py) { throw "python not found in PATH" }

$VenvDir = Join-Path $Root ".venv"
if (-not (Test-Path $VenvDir)) {
    Write-Host ">> Creating virtualenv (.venv) ..."
    & $Py.Source -m venv $VenvDir
}

$VenvPy = Join-Path $VenvDir "Scripts\python.exe"
Write-Host ">> Installing Python deps into .venv ..."
& $VenvPy -m pip install --upgrade pip | Out-Null
& $VenvPy -m pip install -r (Join-Path $Root "server\requirements.txt")

Write-Host ""
Write-Host "Done (engine mode: $Mode). The overlay's .mcp.json launches:"
Write-Host "    python -m pob_mcp.server   (PYTHONPATH=$Root\server)"
Write-Host "Build the service (cd service; dotnet build) and start the app (cd app; npm start)."

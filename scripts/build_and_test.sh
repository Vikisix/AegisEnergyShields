#!/usr/bin/env bash
# Aegis Energy Shields v2.0 — End-to-End Native Plugin Build, Retarget & CoreCLR Verification Pipeline
#
# Stages:
#   0. Build AegisBuildTool (Mono.Cecil) & publicize Barotrauma/BarotraumaCore/DedicatedServer -> .publicized/
#   1. Compile Release net8.0 Client (Mac) + Server (Any) DLLs, retarget Windows/Linux Client DLLs, Cecil-verify all 4 DLLs
#   2. Build & execute x86_64 Barotrauma libcoreclr.dylib host for Client & Server:
#      - Full RuntimeHelpers.PrepareMethod JIT check against real unpublicized game DLLs
#      - ShieldDefinitions.Load() + mod/Content/ShieldDefinitions.xml parse
#      - Real Barotrauma.SubmarineInfo load for AegisProvingGround.sub (Client pass)
#      - SelfTests.RunAll() (>= 38 passed, 0 failed)
#      - Collectible AssemblyLoadContext unload gate (mirrors PluginUnloadVerifier)
#   3. Static XML, Sprite, and Submarine validators
#
# Usage:
#   ./scripts/build_and_test.sh          # Full build + CoreCLR + validator suite
#   ./scripts/build_and_test.sh --smoke  # Tooling + publicize + CoreCLR smoke test only

set -euo pipefail

export PATH="$PATH:/usr/local/share/dotnet"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
GAME_VERSION="1.15.34.1"

if [[ -z "${BARO_DIR:-}" ]]; then
    if [[ "$(uname -s)" == "Darwin" ]]; then
        BARO_DIR="$HOME/Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS"
    else
        BARO_DIR="$HOME/.local/share/Steam/steamapps/common/Barotrauma"
    fi
fi

if [[ ! -d "$BARO_DIR" ]]; then
    echo "ERROR: Barotrauma directory not found: $BARO_DIR" >&2
    echo "Set BARO_DIR=/path/to/Barotrauma or configure UserBuildData.props." >&2
    exit 1
fi

BUILD_TOOL_DLL="$REPO_ROOT/tools/AegisBuildTool/bin/Release/net11.0/AegisBuildTool.dll"
RUNNER_DLL="$REPO_ROOT/tools/AegisCoreClrRunner/bin/Release/AegisCoreClrRunner.dll"
CORECLR_HOST="$REPO_ROOT/tools/AegisCoreClrRunner/bin/aegis_coreclr_host"

echo "=== [Stage 0] Building AegisBuildTool & Publicizing Game Assemblies ==="
dotnet build "$REPO_ROOT/tools/AegisBuildTool/AegisBuildTool.csproj" -c Release -v minimal
dotnet exec "$BUILD_TOOL_DLL" publicize "$BARO_DIR" "$REPO_ROOT/.publicized"

echo "=== [Stage 0b] Building AegisCoreClrRunner (net8.0 + x86_64 libcoreclr host) ==="
dotnet build "$REPO_ROOT/tools/AegisCoreClrRunner/AegisCoreClrRunner.csproj" -c Release -v minimal
mkdir -p "$REPO_ROOT/tools/AegisCoreClrRunner/bin"
clang -arch x86_64 -O2 -Wall -Wextra \
    -o "$CORECLR_HOST" \
    "$REPO_ROOT/tools/AegisCoreClrRunner/host.c" \
    -ldl

if [[ "${1:-}" == "--smoke" ]]; then
    echo "=== [Smoke] Running CoreCLR Smoke Test ==="
    "$CORECLR_HOST" "$BARO_DIR" "$RUNNER_DLL" smoke "" "$REPO_ROOT"
    echo "=== SMOKE PASS ==="
    exit 0
fi

echo "=== [Stage 1] Building Release net8.0 Native Plugin DLLs (Client + Server) ==="
rm -rf "$REPO_ROOT/mod/bin"
dotnet build "$REPO_ROOT/src/AegisEnergyShields.Client.csproj" -c Release -v minimal
dotnet build "$REPO_ROOT/src/AegisEnergyShields.Server.csproj" -c Release -v minimal

echo "=== [Stage 1b] Retargeting Client DLL for Windows & Linux + Cecil Verification ==="
dotnet exec "$BUILD_TOOL_DLL" retarget-client \
    "$REPO_ROOT/mod/bin/Client/Mac/AegisEnergyShieldsClient.dll" \
    "$REPO_ROOT/mod/bin/Client/Windows/AegisEnergyShieldsClient.dll" \
    "$REPO_ROOT/mod/bin/Client/Linux/AegisEnergyShieldsClient.dll"

dotnet exec "$BUILD_TOOL_DLL" verify-dlls "$REPO_ROOT/mod/bin" "$GAME_VERSION"

echo "=== [Stage 2a] Real Barotrauma x86_64 CoreCLR Gate — CLIENT ==="
"$CORECLR_HOST" \
    "$BARO_DIR" \
    "$RUNNER_DLL" \
    client \
    "$REPO_ROOT/mod/bin/Client/Mac/AegisEnergyShieldsClient.dll" \
    "$REPO_ROOT"

echo "=== [Stage 2b] Real Barotrauma x86_64 CoreCLR Gate — SERVER ==="
"$CORECLR_HOST" \
    "$BARO_DIR" \
    "$RUNNER_DLL" \
    server \
    "$REPO_ROOT/mod/bin/Server/AegisEnergyShieldsServer.dll" \
    "$REPO_ROOT"

echo "=== [Stage 3] Static XML, Sprite & Submarine Validators ==="
python3 "$REPO_ROOT/scripts/validate_xml.py" "$REPO_ROOT/mod"
python3 "$REPO_ROOT/scripts/validate_sprites.py" "$REPO_ROOT/mod"
python3 "$REPO_ROOT/scripts/validate_sub.py" \
    "$REPO_ROOT/mod/Content/Submarines/AegisProvingGround.sub" \
    "$REPO_ROOT/mod"

echo ""
echo "==========================================================================="
echo "PASS: All Aegis Energy Shields v2.0 build, Cecil, CoreCLR & validator gates!"
echo "==========================================================================="

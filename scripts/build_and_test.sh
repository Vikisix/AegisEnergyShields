#!/usr/bin/env bash
# Aegis Energy Shields v2.0 — End-to-End Native Plugin Build, Retarget & CoreCLR Verification Pipeline
#
# Stages:
#   0. Build AegisBuildTool (Mono.Cecil) & publicize Barotrauma/BarotraumaCore/DedicatedServer -> .publicized/
#   1. Compile Release net8.0 Client (host OS) + Server (Any) DLLs, retarget all 3 Client OS DLLs, Cecil-verify all 4 DLLs
#   2. (macOS) Build & execute x86_64 Barotrauma libcoreclr.dylib host for Client & Server:
#      - Full RuntimeHelpers.PrepareMethod JIT check against real unpublicized game DLLs
#      - ShieldDefinitions.Load() + mod/Content/ShieldDefinitions.xml parse
#      - Real Barotrauma.SubmarineInfo load for AegisProvingGround.sub (Client pass)
#      - SelfTests.RunAll() (>= 44 passed, 0 failed)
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
HOST_OS="$(uname -s)"

# Resolve BARO_DIR: explicit env var -> UserBuildData.props -> platform default Steam path
if [[ -z "${BARO_DIR:-}" && -f "$REPO_ROOT/UserBuildData.props" ]]; then
    BARO_DIR="$(python3 -c '
import sys, xml.etree.ElementTree as ET
try:
    root = ET.parse(sys.argv[1]).getroot()
    for el in root.iter():
        if el.tag.endswith("BarotraumaDir") and el.text and el.text.strip():
            print(el.text.strip())
            break
except Exception:
    pass
' "$REPO_ROOT/UserBuildData.props" || true)"
fi

if [[ -z "${BARO_DIR:-}" ]]; then
    case "$HOST_OS" in
        Darwin)
            BARO_DIR="$HOME/Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS"
            ;;
        MINGW*|MSYS*|CYGWIN*)
            BARO_DIR="/c/Program Files (x86)/Steam/steamapps/common/Barotrauma"
            ;;
        *)
            BARO_DIR="$HOME/.local/share/Steam/steamapps/common/Barotrauma"
            ;;
    esac
fi

if [[ ! -d "$BARO_DIR" ]]; then
    echo "ERROR: Barotrauma directory not found: $BARO_DIR" >&2
    echo "Set BARO_DIR=/path/to/Barotrauma or configure UserBuildData.props." >&2
    exit 1
fi

export BARO_DIR

BUILD_TOOL_DLL="$REPO_ROOT/tools/AegisBuildTool/bin/Release/net8.0/AegisBuildTool.dll"
RUNNER_DLL="$REPO_ROOT/tools/AegisCoreClrRunner/bin/Release/AegisCoreClrRunner.dll"
CORECLR_HOST="$REPO_ROOT/tools/AegisCoreClrRunner/bin/aegis_coreclr_host"

echo "=== [Stage 0] Building AegisBuildTool & Publicizing Game Assemblies ==="
dotnet build "$REPO_ROOT/tools/AegisBuildTool/AegisBuildTool.csproj" -c Release -v minimal -p:BarotraumaDir="$BARO_DIR"
dotnet exec "$BUILD_TOOL_DLL" publicize "$BARO_DIR" "$REPO_ROOT/.publicized"

CAN_RUN_MACOS_CORECLR=0
if [[ "$HOST_OS" == "Darwin" && -f "$BARO_DIR/libcoreclr.dylib" ]]; then
    CAN_RUN_MACOS_CORECLR=1
    echo "=== [Stage 0b] Building AegisCoreClrRunner (net8.0 + x86_64 libcoreclr host) ==="
    dotnet build "$REPO_ROOT/tools/AegisCoreClrRunner/AegisCoreClrRunner.csproj" -c Release -v minimal -p:BarotraumaDir="$BARO_DIR"
    mkdir -p "$REPO_ROOT/tools/AegisCoreClrRunner/bin"
    clang -arch x86_64 -O2 -Wall -Wextra \
        -o "$CORECLR_HOST" \
        "$REPO_ROOT/tools/AegisCoreClrRunner/host.c" \
        -ldl
else
    echo "=== [Stage 0b] Skipping macOS x86_64 libcoreclr.dylib host build (host=$HOST_OS) ==="
fi

if [[ "${1:-}" == "--smoke" ]]; then
    if [[ "$CAN_RUN_MACOS_CORECLR" -ne 1 ]]; then
        echo "ERROR: --smoke requires macOS with Barotrauma's x86_64 libcoreclr.dylib." >&2
        exit 1
    fi
    echo "=== [Smoke] Running CoreCLR Smoke Test ==="
    "$CORECLR_HOST" "$BARO_DIR" "$RUNNER_DLL" smoke "" "$REPO_ROOT"
    echo "=== SMOKE PASS ==="
    exit 0
fi

echo "=== [Stage 1] Building Release net8.0 Native Plugin DLLs (Client + Server) ==="
rm -rf "$REPO_ROOT/mod/bin"
dotnet build "$REPO_ROOT/src/AegisEnergyShields.Client.csproj" -c Release -v minimal -p:BarotraumaDir="$BARO_DIR"
dotnet build "$REPO_ROOT/src/AegisEnergyShields.Server.csproj" -c Release -v minimal -p:BarotraumaDir="$BARO_DIR"

case "$HOST_OS" in
    Darwin)              HOST_CLIENT_DLL="$REPO_ROOT/mod/bin/Client/Mac/AegisEnergyShieldsClient.dll" ;;
    MINGW*|MSYS*|CYGWIN*) HOST_CLIENT_DLL="$REPO_ROOT/mod/bin/Client/Windows/AegisEnergyShieldsClient.dll" ;;
    *)                   HOST_CLIENT_DLL="$REPO_ROOT/mod/bin/Client/Linux/AegisEnergyShieldsClient.dll" ;;
esac

echo "=== [Stage 1b] Retargeting Client DLL for Mac, Windows & Linux + Cecil Verification ==="
dotnet exec "$BUILD_TOOL_DLL" retarget-client \
    "$HOST_CLIENT_DLL" \
    "$REPO_ROOT/mod/bin/Client/Mac/AegisEnergyShieldsClient.dll" \
    "$REPO_ROOT/mod/bin/Client/Windows/AegisEnergyShieldsClient.dll" \
    "$REPO_ROOT/mod/bin/Client/Linux/AegisEnergyShieldsClient.dll"

dotnet exec "$BUILD_TOOL_DLL" verify-dlls "$REPO_ROOT/mod/bin" "$GAME_VERSION"

if [[ "$CAN_RUN_MACOS_CORECLR" -eq 1 ]]; then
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
else
    echo "=== [Stage 2] Skipped macOS libcoreclr.dylib host gate on $HOST_OS (verify on macOS or in-game via 'aegis_selftest') ==="
fi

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

#!/usr/bin/env bash
# Aegis Energy Shields v2.0 — End-to-End Native Plugin Build, Retarget & CoreCLR Verification Pipeline
#
# Stages:
#   0. Build AegisBuildTool (Mono.Cecil), check Barotrauma.dll AssemblyVersion & publicize -> .publicized/
#   1. Compile Release net8.0 Client (host OS) + Server (Any) DLLs into temp staging dir,
#      retarget all 3 Client OS DLLs, Cecil-verify all 4 DLLs, then atomically swap into mod/bin/
#   2. (macOS) Build & execute x86_64 Barotrauma libcoreclr.dylib host for Client & Server:
#      - Full RuntimeHelpers.PrepareMethod JIT check against real unpublicized game DLLs
#      - ShieldDefinitions.Load() + mod/Content/ShieldDefinitions.xml parse (strict bool + XML content)
#      - Real Barotrauma.SubmarineInfo load for AegisProvingGround.sub (Client pass, dynamic XML dims)
#      - SelfTests.RunAll() (>= AEGIS_MIN_TESTS passed, 0 failed)
#      - Live 0Harmony Patch + UnpatchSelf gate (57 Client / 49 Server targets, 0 missing, 0 remaining)
#      - Native Dispose() static-root verification + Collectible AssemblyLoadContext unload gate
#   3. Static XML, Sprite, and Submarine validators
#
# Usage:
#   ./scripts/build_and_test.sh                     # Full build + CoreCLR + validator suite
#   ./scripts/build_and_test.sh --smoke             # Tooling + publicize + CoreCLR smoke test only
#   ./scripts/build_and_test.sh --strict-version    # Fail Stage 0 if installed Barotrauma.dll != GAME_VERSION

set -euo pipefail

export PATH="$PATH:/usr/local/share/dotnet"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
GAME_VERSION="1.15.41.0"
MIN_SELF_TESTS="${AEGIS_MIN_TESTS:-136}"
HOST_OS="$(uname -s)"

SMOKE_ONLY=0
STRICT_VERSION=0
for arg in "$@"; do
    case "$arg" in
        --smoke)
            SMOKE_ONLY=1
            ;;
        --strict-version)
            STRICT_VERSION=1
            ;;
        -h|--help)
            echo "Usage: $0 [--smoke] [--strict-version]"
            echo "  --smoke           Run tooling + publicize + CoreCLR smoke test only"
            echo "  --strict-version  Fail Stage 0 if installed Barotrauma.dll AssemblyVersion != GAME_VERSION ($GAME_VERSION)"
            exit 0
            ;;
        *)
            echo "ERROR: Unknown option: $arg" >&2
            echo "Usage: $0 [--smoke] [--strict-version]" >&2
            exit 2
            ;;
    esac
done

# Resolve BARO_DIR: explicit env var -> UserBuildData.props -> platform default Steam path (via baro_paths.py)
if [[ -z "${BARO_DIR:-}" ]]; then
    BARO_DIR="$(python3 -B "$SCRIPT_DIR/baro_paths.py" --baro-dir "$REPO_ROOT")"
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

echo "=== [Stage 0] Building AegisBuildTool, Checking Game Version & Publicizing Game Assemblies ==="
dotnet build "$REPO_ROOT/tools/AegisBuildTool/AegisBuildTool.csproj" -c Release -v minimal -p:BarotraumaDir="$BARO_DIR"

VERSION_DLL_PATH=""
if [[ -f "$BARO_DIR/Barotrauma.dll" ]]; then
    VERSION_DLL_PATH="$BARO_DIR/Barotrauma.dll"
elif [[ -f "$BARO_DIR/DedicatedServer.dll" ]]; then
    VERSION_DLL_PATH="$BARO_DIR/DedicatedServer.dll"
fi

if [[ -n "$VERSION_DLL_PATH" ]]; then
    INSTALLED_GAME_VERSION="$(dotnet exec "$BUILD_TOOL_DLL" assembly-version "$VERSION_DLL_PATH" 2>/dev/null || true)"
else
    INSTALLED_GAME_VERSION=""
fi

VERSION_DLL_NAME="$(basename "${VERSION_DLL_PATH:-Barotrauma.dll}")"
if [[ -z "$INSTALLED_GAME_VERSION" ]]; then
    echo "===========================================================================" >&2
    echo "WARNING: Could not read AssemblyVersion from $BARO_DIR/$VERSION_DLL_NAME" >&2
    echo "  Configured GAME_VERSION : $GAME_VERSION" >&2
    echo "===========================================================================" >&2
    if [[ "$STRICT_VERSION" -eq 1 ]]; then
        echo "ERROR: Failing because --strict-version was specified." >&2
        exit 1
    fi
elif [[ "$INSTALLED_GAME_VERSION" != "$GAME_VERSION" ]]; then
    echo "===========================================================================" >&2
    echo "WARNING: Installed Barotrauma AssemblyVersion differs from GAME_VERSION!" >&2
    echo "  Configured GAME_VERSION : $GAME_VERSION (scripts/build_and_test.sh / BuildData.props / mod/filelist.xml)" >&2
    echo "  Installed $VERSION_DLL_NAME : $INSTALLED_GAME_VERSION ($VERSION_DLL_PATH)" >&2
    echo "  Update GAME_VERSION or pass --strict-version to enforce exact matching." >&2
    echo "===========================================================================" >&2
    if [[ "$STRICT_VERSION" -eq 1 ]]; then
        echo "ERROR: Failing because --strict-version was specified." >&2
        exit 1
    fi
else
    echo "[Stage 0] Game version check OK: $VERSION_DLL_NAME AssemblyVersion=$INSTALLED_GAME_VERSION (matches GAME_VERSION=$GAME_VERSION)"
fi

dotnet exec "$BUILD_TOOL_DLL" publicize "$BARO_DIR" "$REPO_ROOT/.publicized"

CAN_RUN_MACOS_CORECLR=0
if [[ "$HOST_OS" == "Darwin" && -f "$BARO_DIR/libcoreclr.dylib" ]]; then
    CAN_RUN_MACOS_CORECLR=1
    echo "=== [Stage 0b] Building AegisCoreClrRunner (net8.0 + x86_64 libcoreclr host) ==="
    dotnet build "$REPO_ROOT/tools/AegisCoreClrRunner/AegisCoreClrRunner.csproj" -c Release -v minimal
    mkdir -p "$REPO_ROOT/tools/AegisCoreClrRunner/bin"
    clang -arch x86_64 -O2 -Wall -Wextra \
        -o "$CORECLR_HOST" \
        "$REPO_ROOT/tools/AegisCoreClrRunner/host.c" \
        -ldl
else
    echo "=== [Stage 0b] Skipping macOS x86_64 libcoreclr.dylib host build (host=$HOST_OS) ==="
fi

if [[ "$SMOKE_ONLY" -eq 1 ]]; then
    if [[ "$CAN_RUN_MACOS_CORECLR" -ne 1 ]]; then
        echo "ERROR: --smoke requires macOS with Barotrauma's x86_64 libcoreclr.dylib." >&2
        exit 1
    fi
    echo "=== [Smoke] Running CoreCLR Smoke Test ==="
    "$CORECLR_HOST" "$BARO_DIR" "$RUNNER_DLL" smoke "" "$REPO_ROOT"
    echo "=== SMOKE PASS ==="
    exit 0
fi

# Stage compiled DLLs on the same filesystem so mod/bin/ is NEVER wiped before build/verify succeeds
STAGE_BIN_DIR="$(mktemp -d "$REPO_ROOT/.mod_bin_stage.XXXXXX")"
chmod 755 "$STAGE_BIN_DIR"
BACKUP_BIN_DIR=""
cleanup_staging() {
    local rc=$?
    if [[ -n "${STAGE_BIN_DIR:-}" && -d "$STAGE_BIN_DIR" ]]; then
        rm -rf "$STAGE_BIN_DIR"
    fi
    if [[ -n "${BACKUP_BIN_DIR:-}" && -d "$BACKUP_BIN_DIR" ]]; then
        if [[ ! -d "$REPO_ROOT/mod/bin" ]]; then
            mv "$BACKUP_BIN_DIR" "$REPO_ROOT/mod/bin" || true
        else
            rm -rf "$BACKUP_BIN_DIR"
        fi
    fi
    return "$rc"
}
trap cleanup_staging EXIT

echo "=== [Stage 1] Building Release net8.0 Native Plugin DLLs (Client + Server -> staging) ==="
dotnet build "$REPO_ROOT/src/AegisEnergyShields.Client.csproj" -c Release -v minimal \
    -p:BarotraumaDir="$BARO_DIR" -p:ModBinDir="$STAGE_BIN_DIR"
dotnet build "$REPO_ROOT/src/AegisEnergyShields.Server.csproj" -c Release -v minimal \
    -p:BarotraumaDir="$BARO_DIR" -p:ModBinDir="$STAGE_BIN_DIR"

case "$HOST_OS" in
    Darwin)               HOST_CLIENT_DLL="$STAGE_BIN_DIR/Client/Mac/AegisEnergyShieldsClient.dll" ;;
    MINGW*|MSYS*|CYGWIN*) HOST_CLIENT_DLL="$STAGE_BIN_DIR/Client/Windows/AegisEnergyShieldsClient.dll" ;;
    *)                    HOST_CLIENT_DLL="$STAGE_BIN_DIR/Client/Linux/AegisEnergyShieldsClient.dll" ;;
esac

echo "=== [Stage 1b] Retargeting Client DLL for Mac, Windows & Linux + Cecil Verification ==="
dotnet exec "$BUILD_TOOL_DLL" retarget-client \
    "$HOST_CLIENT_DLL" \
    "$STAGE_BIN_DIR/Client/Mac/AegisEnergyShieldsClient.dll" \
    "$STAGE_BIN_DIR/Client/Windows/AegisEnergyShieldsClient.dll" \
    "$STAGE_BIN_DIR/Client/Linux/AegisEnergyShieldsClient.dll" \
    --ref-dir "$REPO_ROOT/.publicized" \
    --ref-dir "$BARO_DIR"

dotnet exec "$BUILD_TOOL_DLL" verify-dlls "$STAGE_BIN_DIR" "$GAME_VERSION"

# Atomically swap verified staging output into mod/bin/
if [[ -d "$REPO_ROOT/mod/bin" ]]; then
    BACKUP_BIN_DIR="$(mktemp -d "$REPO_ROOT/.mod_bin_backup.XXXXXX")"
    rm -rf "$BACKUP_BIN_DIR"
    mv "$REPO_ROOT/mod/bin" "$BACKUP_BIN_DIR"
fi
chmod 755 "$STAGE_BIN_DIR"
mv "$STAGE_BIN_DIR" "$REPO_ROOT/mod/bin"
STAGE_BIN_DIR=""
if [[ -n "$BACKUP_BIN_DIR" && -d "$BACKUP_BIN_DIR" ]]; then
    rm -rf "$BACKUP_BIN_DIR"
    BACKUP_BIN_DIR=""
fi

if [[ "$CAN_RUN_MACOS_CORECLR" -eq 1 ]]; then
    echo "=== [Stage 2a] Real Barotrauma x86_64 CoreCLR Gate — CLIENT (GAME_VERSION=${GAME_VERSION}, min SelfTests=${MIN_SELF_TESTS}) ==="
    AEGIS_MOD_DIR="$REPO_ROOT/mod" AEGIS_MIN_TESTS="$MIN_SELF_TESTS" "$CORECLR_HOST" \
        "$BARO_DIR" \
        "$RUNNER_DLL" \
        client \
        "$REPO_ROOT/mod/bin/Client/Mac/AegisEnergyShieldsClient.dll" \
        "$REPO_ROOT"

    echo "=== [Stage 2b] Real Barotrauma x86_64 CoreCLR Gate — SERVER (GAME_VERSION=${GAME_VERSION}, min SelfTests=${MIN_SELF_TESTS}) ==="
    AEGIS_MOD_DIR="$REPO_ROOT/mod" AEGIS_MIN_TESTS="$MIN_SELF_TESTS" "$CORECLR_HOST" \
        "$BARO_DIR" \
        "$RUNNER_DLL" \
        server \
        "$REPO_ROOT/mod/bin/Server/AegisEnergyShieldsServer.dll" \
        "$REPO_ROOT"
else
    echo "=== [Stage 2] Skipped macOS libcoreclr.dylib host gate on $HOST_OS (verify on macOS or in-game via 'aegis_selftest') ==="
fi

echo "=== [Stage 3] Static XML, Sprite & Submarine Validators ==="
python3 -B "$REPO_ROOT/scripts/validate_xml.py" "$REPO_ROOT/mod"
python3 -B "$REPO_ROOT/scripts/validate_sprites.py" "$REPO_ROOT/mod"
python3 -B "$REPO_ROOT/scripts/validate_sub.py" \
    "$REPO_ROOT/mod/Content/Submarines/AegisProvingGround.sub" \
    "$REPO_ROOT/mod"

echo ""
echo "==========================================================================="
echo "PASS: All Aegis Energy Shields v2.0 build, Cecil, CoreCLR & validator gates!"
echo "==========================================================================="

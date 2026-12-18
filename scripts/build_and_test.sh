#!/usr/bin/env bash
# Aegis Energy Shields v2.0 — End-to-End Native Plugin Build, Retarget & CoreCLR Verification Pipeline
#
# Stages:
#   0. Check Barotrauma.dll AssemblyVersion, build AegisBuildTool (Mono.Cecil) & publicize -> .publicized/
#   1. Compile Release net8.0 Client (host OS) + Server (Any) DLLs, retarget all 3 Client OS DLLs, Cecil-verify all 4 DLLs
#   2. (macOS) Build & execute x86_64 Barotrauma libcoreclr.dylib host for Client & Server:
#      - Full RuntimeHelpers.PrepareMethod JIT check against real unpublicized game DLLs
#      - ShieldDefinitions.Load() + mod/Content/ShieldDefinitions.xml parse
#      - Real Barotrauma.SubmarineInfo load for AegisProvingGround.sub (Client pass)
#      - SelfTests.RunAll() (>= 67 passed, 0 failed)
#      - Live 0Harmony Patch + UnpatchSelf gate (all targets resolve, 0 missing hooks, 0 remaining after unpatch)
#      - Collectible AssemblyLoadContext unload gate (mirrors PluginUnloadVerifier)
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
GAME_VERSION="1.15.40.0"
MIN_SELF_TESTS="${AEGIS_MIN_TESTS:-67}"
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

echo "=== [Stage 0] Checking Game Version, Building AegisBuildTool & Publicizing Game Assemblies ==="
VERSION_DLL_PATH=""
if [[ -f "$BARO_DIR/Barotrauma.dll" ]]; then
    VERSION_DLL_PATH="$BARO_DIR/Barotrauma.dll"
elif [[ -f "$BARO_DIR/DedicatedServer.dll" ]]; then
    VERSION_DLL_PATH="$BARO_DIR/DedicatedServer.dll"
fi

if [[ -n "$VERSION_DLL_PATH" ]]; then
    INSTALLED_GAME_VERSION="$(python3 -c '
import struct, sys

def read_assembly_version(path):
    with open(path, "rb") as f:
        data = f.read()
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe+4] != b"PE\0\0":
        return ""
    nsec = struct.unpack_from("<H", data, pe + 6)[0]
    opt_sz = struct.unpack_from("<H", data, pe + 20)[0]
    opt = pe + 24
    magic = struct.unpack_from("<H", data, opt)[0]
    clr_rva = struct.unpack_from("<I", data, opt + (208 if magic == 0x10B else 224))[0]
    if clr_rva == 0:
        return ""
    sec_off = opt + opt_sz
    secs = [struct.unpack_from("<4I", data, sec_off + i * 40 + 8) for i in range(nsec)]
    def r2o(rva):
        for vs, va, rs, rp in secs:
            if va <= rva < va + max(vs, rs):
                return rp + (rva - va)
        raise ValueError(rva)
    md_rva = struct.unpack_from("<I", data, r2o(clr_rva) + 8)[0]
    md = r2o(md_rva)
    if data[md:md+4] != b"BSJB":
        return ""
    vlen = struct.unpack_from("<I", data, md + 12)[0]
    pos = md + 16 + vlen
    nstr = struct.unpack_from("<H", data, pos + 2)[0]
    pos += 4
    tbl_off = None
    for _ in range(nstr):
        soff, _ = struct.unpack_from("<II", data, pos)
        pos += 8
        end = data.index(b"\0", pos)
        name = data[pos:end].decode("ascii")
        pos = (end + 4) & ~3
        if name in ("#~", "#-"):
            tbl_off = md + soff
            break
    if tbl_off is None:
        return ""
    hs = data[tbl_off + 6]
    S = 4 if (hs & 1) else 2
    G = 4 if (hs & 2) else 2
    B = 4 if (hs & 4) else 2
    valid = struct.unpack_from("<Q", data, tbl_off + 8)[0]
    if not (valid & (1 << 0x20)):
        return ""
    rows = [0] * 64
    p = tbl_off + 24
    for i in range(64):
        if valid & (1 << i):
            rows[i] = struct.unpack_from("<I", data, p)[0]
            p += 4
    if hs & 0x40:
        p += 4
    def ti(t): return 4 if rows[t] >= 65536 else 2
    def ci(bits, ts):
        mx = max(rows[t] for t in ts)
        return 4 if mx >= (1 << (16 - bits)) else 2
    tdr  = ci(2, [0x02, 0x01, 0x1B])
    hc   = ci(2, [0x04, 0x08, 0x17])
    hca  = ci(5, [0x06, 0x04, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x00, 0x0E, 0x17, 0x14, 0x11, 0x1A, 0x1B, 0x20, 0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B])
    hfm  = ci(1, [0x04, 0x08])
    hds  = ci(2, [0x02, 0x06, 0x20])
    mrp  = ci(3, [0x02, 0x01, 0x1A, 0x06, 0x1B])
    hsem = ci(1, [0x14, 0x17])
    mdr  = ci(1, [0x06, 0x0A])
    mf   = ci(1, [0x04, 0x06])
    rs   = ci(2, [0x00, 0x1A, 0x23, 0x01])
    cat  = ci(3, [0x06, 0x0A])
    sz = {
        0x00: 2 + S + G * 3,
        0x01: rs + S * 2,
        0x02: 4 + S * 2 + tdr + ti(0x04) + ti(0x06),
        0x03: ti(0x04),
        0x04: 2 + S + B,
        0x05: ti(0x06),
        0x06: 8 + S + B + ti(0x08),
        0x07: ti(0x08),
        0x08: 4 + S,
        0x09: ti(0x02) + tdr,
        0x0A: mrp + S + B,
        0x0B: 2 + hc + B,
        0x0C: hca + cat + B,
        0x0D: hfm + B,
        0x0E: 2 + hds + B,
        0x0F: 6 + ti(0x02),
        0x10: 4 + ti(0x04),
        0x11: B,
        0x12: ti(0x02) + ti(0x14),
        0x13: ti(0x14),
        0x14: 2 + S + tdr,
        0x15: ti(0x02) + ti(0x17),
        0x16: ti(0x17),
        0x17: 2 + S + B,
        0x18: 2 + ti(0x06) + hsem,
        0x19: ti(0x02) + mdr * 2,
        0x1A: S,
        0x1B: B,
        0x1C: 2 + mf + S + ti(0x1A),
        0x1D: 4 + ti(0x04),
        0x1E: 8,
        0x1F: 4,
    }
    for t in range(0x20):
        if rows[t]:
            p += rows[t] * sz[t]
    maj, min_, bld, rev = struct.unpack_from("<4H", data, p + 4)
    return f"{maj}.{min_}.{bld}.{rev}"

try:
    print(read_assembly_version(sys.argv[1]))
except Exception:
    pass
' "$VERSION_DLL_PATH" || true)"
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
    echo "=== [Stage 2a] Real Barotrauma x86_64 CoreCLR Gate — CLIENT (GAME_VERSION=${GAME_VERSION}, min SelfTests=${MIN_SELF_TESTS}) ==="
    AEGIS_MIN_TESTS="$MIN_SELF_TESTS" "$CORECLR_HOST" \
        "$BARO_DIR" \
        "$RUNNER_DLL" \
        client \
        "$REPO_ROOT/mod/bin/Client/Mac/AegisEnergyShieldsClient.dll" \
        "$REPO_ROOT"

    echo "=== [Stage 2b] Real Barotrauma x86_64 CoreCLR Gate — SERVER (GAME_VERSION=${GAME_VERSION}, min SelfTests=${MIN_SELF_TESTS}) ==="
    AEGIS_MIN_TESTS="$MIN_SELF_TESTS" "$CORECLR_HOST" \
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

#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
SRC_DIR="${REPO_ROOT}/mod/"

# Resolve BARO_DIR: explicit env var -> UserBuildData.props -> platform default Steam path
if [[ -z "${BARO_DIR:-}" ]]; then
    BARO_DIR="$(python3 -B "${SCRIPT_DIR}/baro_paths.py" --baro-dir "${REPO_ROOT}")"
fi

if [[ ! -d "${BARO_DIR}" ]]; then
    echo "ERROR: Barotrauma directory not found: ${BARO_DIR}" >&2
    echo "Set BARO_DIR=/path/to/Barotrauma or configure UserBuildData.props before running deploy_local.sh." >&2
    exit 1
fi

# Verify required mod manifest & all 4 compiled cross-platform plugin DLLs exist before rsync --delete
REQUIRED_FILES=(
    "filelist.xml"
    "Content/PluginInfo.xml"
    "bin/Client/Mac/AegisEnergyShieldsClient.dll"
    "bin/Client/Windows/AegisEnergyShieldsClient.dll"
    "bin/Client/Linux/AegisEnergyShieldsClient.dll"
    "bin/Server/AegisEnergyShieldsServer.dll"
)

for rel in "${REQUIRED_FILES[@]}"; do
    if [[ ! -f "${REPO_ROOT}/mod/${rel}" ]]; then
        echo "ERROR: Missing required mod artifact: mod/${rel}" >&2
        echo "Run ./scripts/build_and_test.sh first to build and verify mod/bin/." >&2
        exit 1
    fi
done

DEST_DIR="${BARO_DIR}/LocalMods/AegisEnergyShields/"
mkdir -p "${DEST_DIR}"

SRC_REAL="$(cd "${SRC_DIR}" && pwd -P)"
DEST_REAL="$(cd "${DEST_DIR}" && pwd -P)"
if [[ "${SRC_REAL}" == "${DEST_REAL}" || "${DEST_REAL}" == "${SRC_REAL}"/* || "${SRC_REAL}" == "${DEST_REAL}"/* ]]; then
    echo "ERROR: Source (${SRC_REAL}) and destination (${DEST_REAL}) overlap — refusing rsync --delete." >&2
    exit 1
fi

rsync -a --delete --delete-excluded --exclude=".DS_Store" "${SRC_DIR}" "${DEST_DIR}"
echo "Deployed AegisEnergyShields -> ${DEST_DIR}"

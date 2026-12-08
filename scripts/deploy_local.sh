#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
SRC_DIR="${REPO_ROOT}/mod/"

if [[ -z "${BARO_DIR:-}" ]]; then
    case "$(uname -s)" in
        Darwin)
            BARO_DIR="${HOME}/Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS"
            ;;
        MINGW*|MSYS*|CYGWIN*)
            BARO_DIR="/c/Program Files (x86)/Steam/steamapps/common/Barotrauma"
            ;;
        *)
            BARO_DIR="${HOME}/.local/share/Steam/steamapps/common/Barotrauma"
            ;;
    esac
fi

if [[ ! -d "${BARO_DIR}" ]]; then
    echo "ERROR: Barotrauma directory not found: ${BARO_DIR}" >&2
    echo "Set BARO_DIR=/path/to/Barotrauma before running deploy_local.sh." >&2
    exit 1
fi

DEST_DIR="${BARO_DIR}/LocalMods/AegisEnergyShields/"

mkdir -p "${DEST_DIR}"
rsync -a --delete --delete-excluded --exclude=".DS_Store" "${SRC_DIR}" "${DEST_DIR}"
echo "Deployed AegisEnergyShields -> ${DEST_DIR}"

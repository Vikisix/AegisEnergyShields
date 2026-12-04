#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
SRC_DIR="${REPO_ROOT}/mod/"
DEST_DIR="/Users/VittorioSelo/Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS/LocalMods/AegisEnergyShields/"

mkdir -p "${DEST_DIR}"
rsync -a --delete --delete-excluded --exclude=".DS_Store" --exclude="sprite_manifest.json" "${SRC_DIR}" "${DEST_DIR}"
echo "Deployed AegisEnergyShields -> ${DEST_DIR}"

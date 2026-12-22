#!/usr/bin/env python3
"""
Shared Barotrauma installation path resolution, exact-case path verification,
and GAME_VERSION parity checks for Aegis Energy Shields scripts.
"""

from __future__ import annotations

import os
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Optional


def _read_user_build_data_baro_dir(repo_root: Path) -> Optional[Path]:
    props_path = repo_root / "UserBuildData.props"
    if not props_path.is_file():
        return None
    try:
        root = ET.parse(props_path).getroot()
    except Exception:
        return None
    for el in root.iter():
        if el.tag.endswith("BarotraumaDir") and el.text and el.text.strip():
            return Path(el.text.strip())
    return None


def resolve_baro_paths(repo_root: Optional[Path] = None) -> tuple[Path, Path]:
    """Resolve (baro_root, dlc_root) from env -> UserBuildData.props -> platform default Steam path."""
    resolved_repo = repo_root if repo_root is not None else Path(__file__).resolve().parent.parent

    env_baro = os.environ.get("BARO_DIR")
    if env_baro:
        baro_root = Path(env_baro)
    else:
        props_baro = _read_user_build_data_baro_dir(resolved_repo)
        if props_baro is not None:
            baro_root = props_baro
        elif sys.platform == "darwin":
            baro_root = (
                Path.home()
                / "Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS"
            )
        elif sys.platform == "win32":
            baro_root = Path("C:/Program Files (x86)/Steam/steamapps/common/Barotrauma")
        else:
            baro_root = Path.home() / ".local/share/Steam/steamapps/common/Barotrauma"

    env_dlc = os.environ.get("BARO_DLC_DIR")
    if env_dlc:
        dlc_root = Path(env_dlc)
    elif baro_root.name == "MacOS" and baro_root.parent.name == "Contents":
        dlc_root = baro_root.parent.parent.parent / "DLC/Home & Harbor"
    else:
        dlc_root = baro_root / "DLC/Home & Harbor"

    return baro_root, dlc_root


def path_exists_exact_case(base: Path, rel_path: str) -> bool:
    """Verify a relative path exists with exact case on case-insensitive macOS APFS/Windows NTFS."""
    current = base
    parts = [p for p in rel_path.replace("\\", "/").split("/") if p]
    if not parts:
        return False
    for part in parts:
        if not current.is_dir():
            return False
        try:
            entries = os.listdir(current)
        except OSError:
            return False
        if part not in entries:
            return False
        current = current / part
    return current.exists()


def check_game_version_parity(repo_root: Path, mod_dir: Optional[Path] = None) -> tuple[Optional[str], list[str]]:
    """
    Verify that Barotrauma GAME_VERSION matches identically across:
      1. BuildData.props (<GameVersion>)
      2. mod/filelist.xml (<contentpackage gameversion="...">)
      3. scripts/build_tutorial_sub.py ("gameversion": "...")
      4. scripts/build_and_test.sh (GAME_VERSION="...")
    """
    errors: list[str] = []
    versions: dict[str, str] = {}
    resolved_mod = mod_dir if mod_dir is not None else (repo_root / "mod")

    # 1. BuildData.props
    props_path = repo_root / "BuildData.props"
    if props_path.is_file():
        try:
            root = ET.parse(props_path).getroot()
            gv = None
            for el in root.iter():
                if el.tag.endswith("GameVersion") and el.text and el.text.strip():
                    gv = el.text.strip()
                    break
            if gv:
                versions["BuildData.props"] = gv
            else:
                errors.append("GAME_VERSION parity: missing <GameVersion> in BuildData.props")
        except Exception as exc:
            errors.append(f"GAME_VERSION parity: failed reading BuildData.props: {exc}")
    else:
        errors.append(f"GAME_VERSION parity: missing {props_path}")

    # 2. mod/filelist.xml
    filelist_path = resolved_mod / "filelist.xml"
    if filelist_path.is_file():
        try:
            fl_root = ET.parse(filelist_path).getroot()
            gv = fl_root.attrib.get("gameversion", "").strip()
            if gv:
                versions["mod/filelist.xml"] = gv
            else:
                errors.append("GAME_VERSION parity: missing gameversion attribute in mod/filelist.xml")
        except Exception as exc:
            errors.append(f"GAME_VERSION parity: failed reading mod/filelist.xml: {exc}")
    else:
        errors.append(f"GAME_VERSION parity: missing {filelist_path}")

    # 3. scripts/build_tutorial_sub.py
    sub_script = repo_root / "scripts" / "build_tutorial_sub.py"
    if sub_script.is_file():
        text = sub_script.read_text(encoding="utf-8")
        m = re.search(r'"gameversion"\s*:\s*"([^"]+)"', text)
        if m:
            versions["scripts/build_tutorial_sub.py"] = m.group(1).strip()
        else:
            errors.append('GAME_VERSION parity: missing "gameversion": "..." in scripts/build_tutorial_sub.py')
    else:
        errors.append(f"GAME_VERSION parity: missing {sub_script}")

    # 4. scripts/build_and_test.sh
    build_sh = repo_root / "scripts" / "build_and_test.sh"
    if build_sh.is_file():
        text = build_sh.read_text(encoding="utf-8")
        m = re.search(r'^GAME_VERSION="([^"]+)"', text, re.MULTILINE)
        if m:
            versions["scripts/build_and_test.sh"] = m.group(1).strip()
        else:
            errors.append('GAME_VERSION parity: missing GAME_VERSION="..." in scripts/build_and_test.sh')
    else:
        errors.append(f"GAME_VERSION parity: missing {build_sh}")

    unique_versions = set(versions.values())
    canonical = versions.get("BuildData.props") or (next(iter(unique_versions)) if unique_versions else None)
    if len(unique_versions) > 1:
        detail = ", ".join(f"{k}={v}" for k, v in versions.items())
        errors.append(f"GAME_VERSION mismatch across repository files: {detail}")

    return canonical, errors


def _cli() -> int:
    args = sys.argv[1:]
    if not args:
        print("Usage: python3 -B scripts/baro_paths.py [--baro-dir | --dlc-dir | --check-game-version] [repo_root]", file=sys.stderr)
        return 2

    cmd = args[0]
    repo_root = Path(args[1]).resolve() if len(args) > 1 else Path(__file__).resolve().parent.parent

    if cmd == "--baro-dir":
        baro_root, _ = resolve_baro_paths(repo_root)
        print(baro_root)
        return 0
    if cmd == "--dlc-dir":
        _, dlc_root = resolve_baro_paths(repo_root)
        print(dlc_root)
        return 0
    if cmd == "--check-game-version":
        canonical, errs = check_game_version_parity(repo_root)
        if errs:
            for e in errs:
                print(f"[ERROR] {e}", file=sys.stderr)
            return 1
        print(canonical or "")
        return 0

    print(f"Unknown option: {cmd}", file=sys.stderr)
    return 2


if __name__ == "__main__":
    raise SystemExit(_cli())

#!/usr/bin/env python3
"""
Aegis Energy Shields — Tutorial Submarine (.sub) Comprehensive Validator (Python 3 stdlib).

Validates gzip-compressed Barotrauma ``.sub`` files against Vanilla Barotrauma prefabs,
Aegis mod prefabs, localization keys, wiring pin integrity, containment, watertight hull
sealing, buoyancy/ballast math, waypoint symmetry, and 640x368 PNG preview decoding.

Usage:
    python3 scripts/validate_sub.py [sub_path] [mod_dir]
"""

from __future__ import annotations

import base64
import glob
import gzip
import math
import os
import struct
import sys
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path
from typing import Dict, List, Optional, Set, Tuple


def resolve_baro_paths() -> Tuple[Path, Path]:
    env_baro = os.environ.get("BARO_DIR")
    if env_baro:
        baro_root = Path(env_baro)
    elif sys.platform == "darwin":
        baro_root = Path.home() / "Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS"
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


BARO_ROOT, DLC_ROOT = resolve_baro_paths()

ALL_19_BASE_AEGIS_ITEMS = {
    "aegis_directional_shield",
    "helios_personal_shield",
    "sanctuary_dome_projector",
    "vanguard_phase_harness",
    "aegis_prosthetic_arm",
    "aegis_blade_arm",
    "aegis_arc_arm",
    "aegis_combat_divingsuit",
    "aegis_abyss_divingsuit",
    "subshield_core_360",
    "subshield_phase_emp",
    "subshield_emitter_small",
    "subshield_emitter_large",
    "subshield_breachseal",
    "subshield_capacitor",
    "subshield_capacitor_loader",
    "subshield_console",
    "subshield_retrofit_small",
    "subshield_retrofit_large",
}


def load_known_prefabs(mod_dir: Path) -> Tuple[Set[str], Dict[str, Set[str]], Set[str], Set[str], bool, bool]:
    """
    Returns:
        structure_ids: valid Vanilla Structure identifiers
        item_pins: dict[item_identifier -> set[pin_name]] across Vanilla + Aegis base Items
        dlc_ids: Home & Harbor item/structure identifiers (forbidden in DLC-free tutorial sub)
        text_keys: valid localization keys from English.xml + EnglishVanilla.xml
        loaded_vanilla_items: whether Vanilla Barotrauma item prefabs were found and loaded
        loaded_vanilla_texts: whether Vanilla EnglishVanilla.xml was found and loaded
    """
    structure_ids: Set[str] = set()
    item_pins: Dict[str, Set[str]] = {}
    dlc_ids: Set[str] = set()
    text_keys: Set[str] = set()
    loaded_vanilla_items = False
    loaded_vanilla_texts = False

    # 1. Vanilla Structures
    struct_xml = BARO_ROOT / "Content" / "Map" / "StructurePrefabs.xml"
    if struct_xml.is_file():
        root = ET.parse(struct_xml).getroot()
        for el in root:
            ident = el.attrib.get("identifier")
            if ident:
                structure_ids.add(ident)

    def iter_item_prefabs(root_el: ET.Element):
        rtag = root_el.tag.lower()
        if rtag == "item" and "identifier" in root_el.attrib:
            yield root_el
        elif rtag == "items":
            for child in root_el:
                if child.tag.lower() == "override":
                    for sub in child:
                        if "identifier" in sub.attrib:
                            yield sub
                elif "identifier" in child.attrib:
                    yield child

    def iter_structure_prefabs(root_el: ET.Element):
        rtag = root_el.tag.lower()
        if rtag in ("prefabs", "structures"):
            for child in root_el:
                if child.tag.lower() == "override":
                    for sub in child:
                        if sub.tag.lower() == "structure" and "identifier" in sub.attrib:
                            yield sub
                elif child.tag.lower() == "structure" and "identifier" in child.attrib:
                    yield child

    # 2. Vanilla Items (exclude Assemblies; catch custom medical/item tags inside <Items> and root <Item>)
    items_root = BARO_ROOT / "Content" / "Items"
    if items_root.is_dir():
        for xf in glob.glob(str(items_root / "**" / "*.xml"), recursive=True):
            if "/Assemblies/" in xf:
                continue
            try:
                r = ET.parse(xf).getroot()
            except Exception:
                continue
            for it in iter_item_prefabs(r):
                ident = it.attrib["identifier"]
                pins = item_pins.setdefault(ident, set())
                loaded_vanilla_items = True
                cp = it.find("ConnectionPanel")
                if cp is not None:
                    for c in cp:
                        if c.tag in ("input", "output") and "name" in c.attrib:
                            pins.add(c.attrib["name"])

    # 3. Mod Base Items (exclude DLC_HomeAndHarbor)
    for xf in sorted((mod_dir / "Content" / "Items").glob("*.xml")):
        r = ET.parse(xf).getroot()
        for it in iter_item_prefabs(r):
            ident = it.attrib.get("identifier")
            if not ident:
                continue
            pins = item_pins.setdefault(ident, set())
            cp = it.find("ConnectionPanel")
            if cp is not None:
                for c in cp:
                    if c.tag in ("input", "output") and "name" in c.attrib:
                        pins.add(c.attrib["name"])

    # 4. Mod DLC Blueprints & Home & Harbor DLC IDs (must NOT appear in tutorial sub)
    dlc_mod_dir = mod_dir / "Content" / "DLC_HomeAndHarbor"
    if dlc_mod_dir.is_dir():
        for xf in dlc_mod_dir.glob("*.xml"):
            try:
                r = ET.parse(xf).getroot()
                for it in iter_item_prefabs(r):
                    if "identifier" in it.attrib:
                        dlc_ids.add(it.attrib["identifier"])
            except Exception:
                pass

    if DLC_ROOT.is_dir():
        for xf in glob.glob(str(DLC_ROOT / "Content" / "**" / "*.xml"), recursive=True):
            try:
                r = ET.parse(xf).getroot()
            except Exception:
                continue
            for it in iter_item_prefabs(r):
                ident = it.attrib["identifier"]
                if ident not in item_pins and ident not in structure_ids:
                    dlc_ids.add(ident)
            for st in iter_structure_prefabs(r):
                ident = st.attrib["identifier"]
                if ident not in item_pins and ident not in structure_ids:
                    dlc_ids.add(ident)

    # 5. Localization keys (Mod English.xml + Vanilla EnglishVanilla.xml)
    mod_txt = mod_dir / "Content" / "Texts" / "English.xml"
    if mod_txt.is_file():
        try:
            for el in ET.parse(mod_txt).getroot():
                text_keys.add(el.tag.lower())
        except Exception:
            pass

    vanilla_txt = BARO_ROOT / "Content" / "Texts" / "English" / "EnglishVanilla.xml"
    if vanilla_txt.is_file():
        try:
            for el in ET.parse(vanilla_txt).getroot():
                text_keys.add(el.tag.lower())
            loaded_vanilla_texts = True
        except Exception:
            pass

    return structure_ids, item_pins, dlc_ids, text_keys, loaded_vanilla_items, loaded_vanilla_texts


FALLBACK_STRUCTURE_BODY_SPECS: Dict[str, Tuple[Optional[float], Optional[float], Tuple[float, float]]] = {
    "shella0deg": (None, 72.0, (0.0, -12.0)),
    "shella90deg": (72.0, None, (12.0, 0.0)),
    "shella45deg": (180.0, 45.0, (-5.0, -10.0)),
    "sshella02": (None, 80.0, (0.0, 0.0)),
    "horizontalwindow": (None, None, (0.0, 0.0)),
    "verticalwindow": (None, None, (0.0, 0.0)),
}


def load_structure_body_specs() -> Dict[str, Tuple[Optional[float], Optional[float], Tuple[float, float]]]:
    """
    Loads solid (non-platform) Structure physics body dimensions & offsets from Vanilla StructurePrefabs.xml,
    seeded with built-in defaults so CI without a Barotrauma install still validates exterior shell seating.
    """
    specs: Dict[str, Tuple[Optional[float], Optional[float], Tuple[float, float]]] = dict(FALLBACK_STRUCTURE_BODY_SPECS)
    struct_xml = BARO_ROOT / "Content" / "Map" / "StructurePrefabs.xml"
    if not struct_xml.is_file():
        return specs
    try:
        root = ET.parse(struct_xml).getroot()
    except Exception:
        return specs
    for el in root:
        attrs = {k.lower(): v for k, v in el.attrib.items()}
        ident = attrs.get("identifier")
        if not ident:
            continue
        if attrs.get("body", "").lower() != "true" or attrs.get("isplatform", "").lower() == "true":
            continue
        bw = float(attrs["bodywidth"]) if "bodywidth" in attrs else None
        bh = float(attrs["bodyheight"]) if "bodyheight" in attrs else None
        ox, oy = 0.0, 0.0
        if "bodyoffset" in attrs:
            parts = [p.strip() for p in attrs["bodyoffset"].split(",")]
            if len(parts) == 2:
                ox, oy = float(parts[0]), float(parts[1])
        specs[ident] = (bw, bh, (ox, oy))
    return specs


def parse_rect(raw: str) -> Tuple[int, int, int, int]:
    parts = [int(round(float(x.strip()))) for x in raw.split(",")]
    if len(parts) != 4:
        raise ValueError(f"Expected 4 rect values, got {raw!r}")
    return parts[0], parts[1], parts[2], parts[3]


def validate_png_base64(b64: str, errors: List[str]) -> Tuple[int, int]:
    if not b64:
        errors.append("Missing previewimage base64 PNG attribute on <Submarine>")
        return 0, 0
    try:
        raw = base64.b64decode(b64, validate=True)
    except Exception as exc:
        errors.append(f"Invalid base64 in previewimage: {exc}")
        return 0, 0
    if len(raw) < 33 or raw[:8] != b"\x89PNG\r\n\x1a\n":
        errors.append("previewimage is not a valid PNG header")
        return 0, 0
    if raw[12:16] != b"IHDR":
        errors.append("previewimage missing IHDR chunk")
        return 0, 0
    w, h, bit_depth, color_type = struct.unpack(">IIBB", raw[16:26])
    if (w, h) != (640, 368):
        errors.append(f"previewimage dimensions should be 640x368, got {w}x{h}")
    if bit_depth != 8 or color_type not in (2, 6):
        errors.append(f"previewimage must be 8-bit RGB/RGBA, got depth={bit_depth} type={color_type}")
    # Verify IDAT zlib stream decompresses cleanly
    idat_chunks = []
    pos = 8
    while pos + 8 <= len(raw):
        clen = struct.unpack(">I", raw[pos : pos + 4])[0]
        ctype = raw[pos + 4 : pos + 8]
        cdata = raw[pos + 8 : pos + 8 + clen]
        pos += 12 + clen
        if ctype == b"IDAT":
            idat_chunks.append(cdata)
        elif ctype == b"IEND":
            break
    try:
        decompressed = zlib.decompress(b"".join(idat_chunks))
        bpp = 4 if color_type == 6 else 3
        expected = h * (1 + w * bpp)
        if len(decompressed) != expected:
            errors.append(f"previewimage IDAT length {len(decompressed)} != expected {expected}")
    except Exception as exc:
        errors.append(f"previewimage IDAT decompression failed: {exc}")
    return w, h


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    sub_path = Path(sys.argv[1]) if len(sys.argv) > 1 else (repo_root / "mod" / "Content" / "Submarines" / "AegisProvingGround.sub")
    mod_dir = Path(sys.argv[2]) if len(sys.argv) > 2 else (repo_root / "mod")

    errors: List[str] = []
    warnings: List[str] = []

    if not sub_path.is_file():
        print(f"ERROR: Submarine file not found: {sub_path}", file=sys.stderr)
        return 1

    try:
        xml_bytes = gzip.open(sub_path, "rb").read()
    except Exception as exc:
        print(f"ERROR: Failed to gzip-decompress {sub_path}: {exc}", file=sys.stderr)
        return 1

    try:
        root = ET.fromstring(xml_bytes)
    except ET.ParseError as exc:
        print(f"ERROR: XML parse failed in {sub_path}: {exc}", file=sys.stderr)
        return 1

    if root.tag != "Submarine":
        errors.append(f"Root tag must be <Submarine>, got <{root.tag}>")

    # 1. Root Metadata & Preview PNG
    for req_attr in ("name", "type", "class", "tier", "price", "gameversion", "dimensions"):
        if not root.attrib.get(req_attr):
            errors.append(f"<Submarine> missing required attribute '{req_attr}'")
    if root.attrib.get("type") != "Player":
        errors.append(f"<Submarine> type must be 'Player', got {root.attrib.get('type')!r}")
    if root.attrib.get("requiredcontentpackages", "") != "":
        errors.append(f"<Submarine> requiredcontentpackages should be empty for DLC-free loading, got {root.attrib.get('requiredcontentpackages')!r}")
    prev_w, prev_h = validate_png_base64(root.attrib.get("previewimage", ""), errors)

    # Load known prefabs
    struct_ids, item_pins, dlc_ids, text_keys, loaded_vanilla_items, loaded_vanilla_texts = load_known_prefabs(mod_dir)
    struct_body_specs = load_structure_body_specs()
    if not BARO_ROOT.is_dir() or not loaded_vanilla_items:
        warnings.append(
            f"Barotrauma installation not found at {BARO_ROOT}; skipping vanilla structure/item/text cross-checks (set BARO_DIR to enable)."
        )

    # 2. Entity ID uniqueness & prefab existence
    all_ids: Dict[int, str] = {}
    hulls: Dict[int, Tuple[int, int, int, int, str]] = {}
    gaps: Dict[int, Tuple[int, int, int, int, bool]] = {}
    waypoints: Dict[int, ET.Element] = {}
    items: Dict[int, ET.Element] = {}
    structures: List[Tuple[int, str, int, int, int, int]] = []
    structure_details: List[Tuple[int, str, int, int, int, int, bool, bool, float]] = []
    used_item_idents: Set[str] = set()

    for child in root:
        raw_id = child.attrib.get("ID")
        if not raw_id or not raw_id.isdigit():
            errors.append(f"<{child.tag}> missing numeric ID: {child.attrib}")
            continue
        eid = int(raw_id)
        if eid <= 0 or eid >= 65535:
            errors.append(f"<{child.tag}> ID out of ushort range (1..65534): {eid}")
        if eid in all_ids:
            errors.append(f"Duplicate MapEntity ID {eid} ({all_ids[eid]} vs {child.tag})")
        all_ids[eid] = child.tag

        if child.tag == "Structure":
            ident = child.attrib.get("identifier", "")
            if struct_ids and ident not in struct_ids:
                errors.append(f"Unknown Structure identifier '{ident}' (ID={eid})")
            if ident in dlc_ids:
                errors.append(f"Forbidden DLC Structure identifier '{ident}' (ID={eid})")
            x, y, w, h = parse_rect(child.attrib["rect"])
            s_attrs = {k.lower(): v for k, v in child.attrib.items()}
            flip_x = s_attrs.get("flippedx", "false").lower() == "true"
            flip_y = s_attrs.get("flippedy", "false").lower() == "true"
            s_scale = float(s_attrs.get("scale", "1") or "1")
            structures.append((eid, ident, x, y, w, h))
            structure_details.append((eid, ident, x, y, w, h, flip_x, flip_y, s_scale))

        elif child.tag == "Hull":
            x, y, w, h = parse_rect(child.attrib["rect"])
            rn = child.attrib.get("RoomName", "")
            hulls[eid] = (x, y, w, h, rn)
            if loaded_vanilla_texts and text_keys and rn and rn.lower() not in text_keys:
                errors.append(f"Unknown Hull RoomName key '{rn}' (ID={eid})")
            o2 = float(child.attrib.get("Oxygen", "0"))
            if abs(o2 - (w * h)) > 10:
                warnings.append(f"Hull ID={eid} Oxygen={o2} != w*h={w*h}")

        elif child.tag == "Gap":
            x, y, w, h = parse_rect(child.attrib["rect"])
            horiz = child.attrib.get("horizontal", "").lower() == "true"
            gaps[eid] = (x, y, w, h, horiz)

        elif child.tag == "WayPoint":
            waypoints[eid] = child

        elif child.tag == "Item":
            ident = child.attrib.get("identifier", "")
            used_item_idents.add(ident)
            items[eid] = child
            if loaded_vanilla_items and item_pins and ident not in item_pins:
                errors.append(f"Unknown Item identifier '{ident}' (ID={eid})")
            if ident in dlc_ids:
                errors.append(f"Forbidden DLC Item identifier '{ident}' (ID={eid})")
            if ident in ("aegis_energy_blade", "aegis_arc_emitter") and child.attrib.get("HiddenInGame", "").lower() == "true":
                errors.append(
                    f"Prosthetic child weapon '{ident}' (ID={eid}) must NOT set HiddenInGame='True' "
                    "(SwappableProsthetic never clears HiddenInGame on deploy)"
                )

    # 3. Verify ALL 19/19 Base Aegis Items are present & >= 1 hidden container (loosevent/loosepanel) for traitor events
    missing_aegis = sorted(ALL_19_BASE_AEGIS_ITEMS - used_item_idents)
    if missing_aegis:
        errors.append(f"Missing required Aegis items in tutorial sub ({len(missing_aegis)}): {missing_aegis}")
    hidden_containers = [
        iid for iid, it in items.items()
        if it.attrib.get("identifier", "") in ("loosevent", "loosepanel", "loosepanel2")
    ]
    if not hidden_containers:
        errors.append("Missing hidden container (loosevent / loosepanel / loosepanel2) — triggers Barotrauma traitor-event warning")

    # 4. Hull Non-Overlap, Exterior Shell Perimeter Seal & Exact Ballast Math
    hull_list = list(hulls.items())
    total_vol = 0
    ballast_vol = 0
    for i, (id1, (x1, y1, w1, h1, rn1)) in enumerate(hull_list):
        total_vol += w1 * h1
        if "ballast" in rn1.lower():
            ballast_vol += w1 * h1
        for id2, (x2, y2, w2, h2, _) in hull_list[i + 1 :]:
            # Rects: [x, x+w] x [y-h, y]
            ox = min(x1 + w1, x2 + w2) - max(x1, x2)
            oy = min(y1, y2) - max(y1 - h1, y2 - h2)
            if ox > 0 and oy > 0:
                errors.append(f"Overlapping Hulls ID={id1} and ID={id2} (overlap={ox}x{oy})")

    if total_vol <= 0 or ballast_vol <= 0:
        errors.append(f"Invalid hull/ballast volumes: total={total_vol}, ballast={ballast_vol}")
    else:
        ratio = ballast_vol / total_vol
        expected_neutral = 0.07 / ratio
        nav_el = next((it for it in items.values() if it.attrib.get("identifier") == "navterminal"), None)
        if nav_el is None:
            errors.append("Missing navterminal item")
        else:
            st = nav_el.find("Steering")
            if st is None or "NeutralBallastLevel" not in st.attrib:
                errors.append("navterminal missing <Steering NeutralBallastLevel='...' />")
            else:
                nbl = float(st.attrib["NeutralBallastLevel"])
                if abs(nbl - expected_neutral) > 0.02:
                    errors.append(f"NeutralBallastLevel={nbl:.4f} differs from exact 0.07/ratio={expected_neutral:.4f}")

    # Check watertight exterior hull coverage: sample points every 16 px along exterior boundary of union of hulls
    solid_shell_rects = [
        (x, y, w, h)
        for (_, ident, x, y, w, h) in structures
        if ident in ("shella0deg", "shella90deg", "verticalwindow", "horizontalwindow")
    ]
    door_gap_rects = [(x, y, w, h) for (x, y, w, h, _) in gaps.values()]

    def point_in_rect(px: float, py: float, rx: int, ry: int, rw: int, rh: int, pad: float = 0.0) -> bool:
        return (rx - pad) <= px <= (rx + rw + pad) and (ry - rh - pad) <= py <= (ry + pad)

    def point_in_any_hull(px: float, py: float) -> bool:
        return any(point_in_rect(px, py, hx, hy, hw, hh) for (hx, hy, hw, hh, _) in hulls.values())

    unsealed_samples = 0
    for hid, (hx, hy, hw, hh, _) in hulls.items():
        # Top edge (y = hy) & bottom edge (y = hy - hh)
        for edge_y, out_dy in ((hy, 2), (hy - hh, -2)):
            for sx in range(hx + 8, hx + hw, 16):
                if not point_in_any_hull(sx, edge_y + out_dy):
                    sealed = any(point_in_rect(sx, edge_y, *r, pad=2) for r in solid_shell_rects) or any(
                        point_in_rect(sx, edge_y, *r, pad=4) for r in door_gap_rects
                    )
                    if not sealed:
                        unsealed_samples += 1
        # Left edge (x = hx) & right edge (x = hx + hw)
        for edge_x, out_dx in ((hx, -2), (hx + hw, 2)):
            for sy in range(hy - hh + 8, hy, 16):
                if not point_in_any_hull(edge_x + out_dx, sy):
                    sealed = any(point_in_rect(edge_x, sy, *r, pad=2) for r in solid_shell_rects) or any(
                        point_in_rect(edge_x, sy, *r, pad=4) for r in door_gap_rects
                    )
                    if not sealed:
                        unsealed_samples += 1
    if unsealed_samples > 0:
        errors.append(f"Detected {unsealed_samples} unsealed exterior hull edge samples (potential leak!)")

    # 5. Wire, Pin, Link, Containment & Localization Validation
    wire_endpoints: Dict[int, List[Tuple[int, str, str]]] = {}
    wire_item_ids: Set[int] = set()
    contained_children: Set[int] = set()
    signal_wires = 0

    for iid, it in items.items():
        ident = it.attrib["identifier"]
        if it.find("Wire") is not None:
            wire_item_ids.add(iid)
            nodes = it.find("Wire").attrib.get("nodes", "")
            parts = [p for p in nodes.split(";") if p]
            if len(parts) < 4 or len(parts) % 2 != 0:
                errors.append(f"Wire item ID={iid} has invalid nodes='{nodes}'")

        # Check linked references
        linked_raw = it.attrib.get("linked", "")
        for tok in [t.strip() for t in linked_raw.split(",") if t.strip()]:
            if not tok.isdigit() or int(tok) not in all_ids:
                errors.append(f"Item {ident} (ID={iid}) has dangling linked='{tok}'")

        # Check contained references
        ic = it.find("ItemContainer")
        if ic is not None and "contained" in ic.attrib:
            for tok in [t.strip() for t in ic.attrib["contained"].split(",") if t.strip()]:
                if not tok.isdigit() or int(tok) not in items:
                    errors.append(f"Item {ident} (ID={iid}) has dangling contained='{tok}'")
                else:
                    cid = int(tok)
                    if cid in contained_children:
                        errors.append(f"Item ID={cid} is contained in more than one container!")
                    contained_children.add(cid)

        # Check ConnectionPanel pins & wire links
        cp = it.find("ConnectionPanel")
        if cp is not None:
            valid_pins = item_pins.get(ident, set())
            for pin in cp:
                if pin.tag not in ("input", "output"):
                    continue
                pname = pin.attrib.get("name", "")
                if pname in ("phase_mode_in", "phase_mode_out"):
                    errors.append(f"Item {ident} (ID={iid}) still references removed stealth pin '{pname}'")
                if valid_pins and pname not in valid_pins:
                    errors.append(f"Item {ident} (ID={iid}) uses invalid ConnectionPanel pin '{pname}' (valid: {sorted(valid_pins)})")
                pin_links = pin.findall("link")
                if len(pin_links) > 5:
                    errors.append(f"Item {ident} (ID={iid}) pin '{pname}' exceeds Barotrauma MaxWires=5 ({len(pin_links)} wires!)")
                for lk in pin_links:
                    w_raw = lk.attrib.get("w", "")
                    idx_raw = lk.attrib.get("i", "")
                    if not w_raw.isdigit() or int(w_raw) not in items:
                        errors.append(f"Item {ident} (ID={iid}) pin '{pname}' has dangling wire w='{w_raw}'")
                    else:
                        wire_endpoints.setdefault(int(w_raw), []).append((iid, pname, idx_raw))

        # Check Terminal WelcomeMessage & ItemLabel Text keys
        term = it.find("Terminal")
        if term is not None:
            wm = term.attrib.get("WelcomeMessage", "")
            if wm and text_keys and (loaded_vanilla_texts or wm.lower().startswith("aegis.")) and wm.lower() not in text_keys:
                errors.append(f"Terminal ID={iid} WelcomeMessage key '{wm}' not found in English.xml/EnglishVanilla.xml")
        lbl = it.find("ItemLabel")
        if lbl is not None and lbl.attrib.get("IgnoreLocalization", "False").lower() != "true":
            txt = lbl.attrib.get("Text", "")
            if txt and text_keys and (loaded_vanilla_texts or txt.lower().startswith("aegis.")) and txt.lower() not in text_keys:
                errors.append(f"ItemLabel ID={iid} Text key '{txt}' not found in English.xml/EnglishVanilla.xml")

    # Every wire placed in sub must have exactly 2 endpoints with i='0' and i='1' (unless stored loose inside a locker!)
    for wid in wire_item_ids:
        if wid in contained_children:
            continue
        ends = wire_endpoints.get(wid, [])
        if len(ends) != 2:
            errors.append(f"Wired item ID={wid} has {len(ends)} endpoints (expected 2): {ends}")
        else:
            indices = {e[2] for e in ends}
            if indices != {"0", "1"}:
                errors.append(f"Wired item ID={wid} endpoints must use i='0' and i='1', got {indices}")
            signal_wires += 1

    # 5b. Check major interactive floor/wall machines do not overlap each other
    major_machines = {
        "navterminal", "sonarmonitor", "subshield_console", "reactor1", "oxygenerator",
        "subshield_core_360", "subshield_phase_emp", "subshield_capacitor",
        "subshield_capacitor_loader", "subshield_breachseal", "sanctuary_dome_projector",
        "fabricator", "deconstructor", "medcabinet", "mediumsteelcabinet", "steelcabinet",
        "coilgunloader", "supercapacitor", "engine", "pump", "smallpump", "divingsuitlocker",
        "terminal", "periscope",
    }
    placed_boxes: List[Tuple[int, str, int, int, int, int]] = []
    for iid, it in items.items():
        if iid in contained_children:
            continue
        ident = it.attrib["identifier"]
        if ident in major_machines:
            x, y, w, h = parse_rect(it.attrib["rect"])
            placed_boxes.append((iid, ident, x, y, w, h))
    for i, (id1, n1, x1, y1, w1, h1) in enumerate(placed_boxes):
        for id2, n2, x2, y2, w2, h2 in placed_boxes[i + 1 :]:
            ox = min(x1 + w1, x2 + w2) - max(x1, x2)
            oy = min(y1, y2) - max(y1 - h1, y2 - h2)
            if ox > 6 and oy > 6:
                errors.append(f"Overlapping machines {n1}(ID={id1}) and {n2}(ID={id2}) overlap={ox}x{oy}")

    # 6. Auto-Track Demo lever & wired relay check (must be OFF by default and route impact_angle_out -> set_angle!)
    lever = next((it for it in items.values() if it.attrib.get("identifier") == "lever"), None)
    autotrack_relay = None
    if lever is not None:
        cp = lever.find("ConnectionPanel")
        if cp is not None:
            for pin in cp:
                if pin.attrib.get("name") == "signal_out":
                    for lk in pin.findall("link"):
                        w_id = int(lk.attrib["w"])
                        for end_id, end_pin, _ in wire_endpoints.get(w_id, []):
                            if end_id != int(lever.attrib["ID"]) and items[end_id].attrib.get("identifier") == "relaycomponent":
                                autotrack_relay = items[end_id]
    if autotrack_relay is None or lever is None:
        errors.append("Missing Station 2 Auto-Track Demo lever wired to a relaycomponent")
    else:
        rc = autotrack_relay.find("RelayComponent")
        lc = lever.find("Controller")
        if rc is None or rc.attrib.get("IsOn", "").lower() != "false":
            errors.append("Auto-Track Demo relaycomponent must start OFF (IsOn='False')")
        if lc is None or lc.attrib.get("State", "").lower() != "false":
            errors.append("Auto-Track Demo lever must start OFF (State='False')")

    # 7. WayPoint graph integrity (symmetry, valid gap/ladder refs, Human & Cargo spawns)
    human_spawns = 0
    cargo_spawns = 0
    wp_edges: Dict[int, Set[int]] = {}
    for wid, wp in waypoints.items():
        sp = wp.attrib.get("spawn", "")
        if sp == "Human":
            human_spawns += 1
        elif sp == "Cargo":
            cargo_spawns += 1
        if "gap" in wp.attrib and int(wp.attrib["gap"]) not in gaps:
            errors.append(f"WayPoint ID={wid} references missing gap={wp.attrib['gap']}")
        if "ladders" in wp.attrib and int(wp.attrib["ladders"]) not in items:
            errors.append(f"WayPoint ID={wid} references missing ladders={wp.attrib['ladders']}")
        edges: Set[int] = set()
        for k, v in wp.attrib.items():
            if k.startswith("linkedto"):
                if not v.isdigit() or int(v) not in waypoints:
                    errors.append(f"WayPoint ID={wid} has dangling {k}={v}")
                else:
                    edges.add(int(v))
        wp_edges[wid] = edges

    for wid, nbrs in wp_edges.items():
        for n in nbrs:
            if wid not in wp_edges.get(n, set()):
                errors.append(f"Asymmetric WayPoint link: {wid} -> {n} missing reverse edge")

    if human_spawns < 4:
        errors.append(f"Expected >= 4 Human spawn waypoints, found {human_spawns}")
    if cargo_spawns < 1:
        errors.append("Expected >= 1 Cargo spawn waypoint")

    # 7b. WayPoint edge length limits (<= 280 px interior, <= 320 px exterior)
    max_interior_edge = 0.0
    max_exterior_edge = 0.0
    for wid, nbrs in wp_edges.items():
        wp1 = waypoints[wid]
        x1, y1 = float(wp1.attrib["x"]), float(wp1.attrib["y"])
        in1 = point_in_any_hull(x1, y1)
        for nid in nbrs:
            if nid <= wid:
                continue
            wp2 = waypoints[nid]
            x2, y2 = float(wp2.attrib["x"]), float(wp2.attrib["y"])
            in2 = point_in_any_hull(x2, y2)
            dist = math.hypot(x2 - x1, y2 - y1)
            if in1 and in2:
                max_interior_edge = max(max_interior_edge, dist)
                if dist > 280.0:
                    errors.append(
                        f"Interior WayPoint edge {wid}({x1:.0f},{y1:.0f})->{nid}({x2:.0f},{y2:.0f}) "
                        f"is {dist:.1f} px (max 280 px)"
                    )
            else:
                max_exterior_edge = max(max_exterior_edge, dist)
                if dist > 320.0:
                    errors.append(
                        f"Exterior WayPoint edge {wid}({x1:.0f},{y1:.0f})->{nid}({x2:.0f},{y2:.0f}) "
                        f"is {dist:.1f} px (max 320 px)"
                    )

    # 7c. Engine PropellerPos must place propeller strictly aft of stern outer shell and outside all hulls
    stern_shell_min_x = min((rx for (rx, _, _, _) in solid_shell_rects), default=None)
    engines = [it for it in items.values() if it.attrib.get("identifier") == "engine"]
    if not engines:
        errors.append("Missing engine item")
    for eng in engines:
        eng_id = eng.attrib.get("ID", "?")
        eng_comp = eng.find("Engine")
        if eng_comp is None or "PropellerPos" not in eng_comp.attrib:
            errors.append(f"Engine ID={eng_id} missing <Engine PropellerPos='...' />")
            continue
        ex, ey, ew, eh = parse_rect(eng.attrib["rect"])
        scale = float(eng.attrib.get("Scale", "1"))
        ppx, ppy = [float(v.strip()) for v in eng_comp.attrib["PropellerPos"].split(",")]
        prop_wx = (ex + ew * 0.5) + ppx * scale
        prop_wy = (ey - eh * 0.5) + ppy * scale
        if stern_shell_min_x is not None and prop_wx >= stern_shell_min_x:
            errors.append(
                f"Engine ID={eng_id} propeller world X={prop_wx:.1f} is not strictly aft of stern shell X={stern_shell_min_x}"
            )
        if point_in_any_hull(prop_wx, prop_wy):
            errors.append(
                f"Engine ID={eng_id} propeller world pos ({prop_wx:.1f},{prop_wy:.1f}) is inside a Hull!"
            )

    # 7d. Declared <Submarine dimensions="W,H"> must match actual non-wire/non-contained entity bbox within ±4 px
    min_x = float("inf")
    max_x = float("-inf")
    min_y = float("inf")
    max_y = float("-inf")
    for (_, _, sx, sy, sw, sh) in structures:
        min_x, max_x = min(min_x, sx), max(max_x, sx + sw)
        min_y, max_y = min(min_y, sy - sh), max(max_y, sy)
    for (hx, hy, hw, hh, _) in hulls.values():
        min_x, max_x = min(min_x, hx), max(max_x, hx + hw)
        min_y, max_y = min(min_y, hy - hh), max(max_y, hy)
    for (gx, gy, gw, gh, _) in gaps.values():
        min_x, max_x = min(min_x, gx), max(max_x, gx + gw)
        min_y, max_y = min(min_y, gy - gh), max(max_y, gy)
    for iid, it in items.items():
        if iid in wire_item_ids or iid in contained_children:
            continue
        ix, iy, iw, ih = parse_rect(it.attrib["rect"])
        min_x, max_x = min(min_x, ix), max(max_x, ix + iw)
        min_y, max_y = min(min_y, iy - ih), max(max_y, iy)

    actual_w = int(round(max_x - min_x))
    actual_h = int(round(max_y - min_y))
    dims_raw = root.attrib.get("dimensions", "")
    try:
        decl_w, decl_h = [int(round(float(v.strip()))) for v in dims_raw.split(",")]
        if abs(decl_w - actual_w) > 4 or abs(decl_h - actual_h) > 4:
            errors.append(
                f"<Submarine dimensions='{decl_w},{decl_h}'> drifts >4 px from actual entity bbox '{actual_w},{actual_h}'"
            )
    except Exception:
        errors.append(f"Invalid <Submarine dimensions='{dims_raw}'> format")

    # 7e. BaroModDoc lighting performance & navterminal localized CustomInterface labels
    for iid, it in items.items():
        if iid in contained_children:
            continue
        ident = it.attrib.get("identifier", "")
        if ident in ("lamp", "lightfluorescentl01"):
            lc = it.find("LightComponent")
            if lc is None or lc.attrib.get("CastShadows", "").lower() != "false":
                errors.append(f"Light {ident} (ID={iid}) must explicitly set CastShadows='False'")
            ix, iy, iw, ih = parse_rect(it.attrib["rect"])
            if not point_in_any_hull(ix + iw * 0.5, iy - ih * 0.5):
                if lc is None or lc.attrib.get("DrawBehindSubs", "").lower() != "true":
                    errors.append(f"Exterior light {ident} (ID={iid}) should set DrawBehindSubs='True'")
        elif ident == "navterminal":
            ci = it.find("CustomInterface")
            if ci is not None and "Labels" in ci.attrib:
                for lbl_tok in [t.strip() for t in ci.attrib["Labels"].split(",") if t.strip()]:
                    if " " in lbl_tok:
                        errors.append(
                            f"navterminal (ID={iid}) CustomInterface label '{lbl_tok}' looks hardcoded English instead of a localization key"
                        )

    # 7f. Attached exterior Bastion Retrofit emitters must seat flush on solid shell physics faces (no floating gap!)
    for iid, it in items.items():
        if iid in contained_children:
            continue
        ident = it.attrib.get("identifier", "")
        if ident not in ("subshield_retrofit_small", "subshield_retrofit_large"):
            continue
        hold = it.find("Holdable")
        if hold is None:
            continue
        hold_attrs = {k.lower(): v for k, v in hold.attrib.items()}
        if hold_attrs.get("attached", "false").lower() != "true":
            continue
        ix, iy, iw, ih = parse_rect(it.attrib["rect"])
        pod_cx = ix + iw * 0.5
        pod_cy = iy - ih * 0.5
        if point_in_any_hull(pod_cx, pod_cy):
            continue
        pod_half_h = ih * 0.5
        best_wall: Optional[Tuple[float, float, int, str]] = None
        for sid, sident, sx, sy, sw, sh, flip_x, flip_y, sscale in structure_details:
            if sident not in struct_body_specs:
                continue
            bw_prefab, bh_prefab, (ox_prefab, oy_prefab) = struct_body_specs[sident]
            bw = (bw_prefab * sscale) if (bw_prefab is not None and bw_prefab > 0) else float(sw)
            bh = (bh_prefab * sscale) if (bh_prefab is not None and bh_prefab > 0) else float(sh)
            ox = (-ox_prefab if flip_x else ox_prefab) * sscale
            oy = (-oy_prefab if flip_y else oy_prefab) * sscale
            bcx = sx + sw * 0.5 + ox
            bcy = sy - sh * 0.5 + oy
            b_min_x, b_max_x = bcx - bw * 0.5, bcx + bw * 0.5
            b_min_y, b_max_y = bcy - bh * 0.5, bcy + bh * 0.5
            if bw >= bh:
                if not (b_min_x - 32.0 <= pod_cx <= b_max_x + 32.0):
                    continue
                center_to_face = (pod_cy - b_max_y) if pod_cy >= bcy else (b_min_y - pod_cy)
            else:
                if not (b_min_y - 32.0 <= pod_cy <= b_max_y + 32.0):
                    continue
                center_to_face = (pod_cx - b_max_x) if pod_cx >= bcx else (b_min_x - pod_cx)
            if abs(center_to_face) > 140.0:
                continue
            gap_px = center_to_face - pod_half_h
            if best_wall is None or abs(center_to_face) < best_wall[0]:
                best_wall = (abs(center_to_face), gap_px, sid, sident)
        if best_wall is None:
            errors.append(
                f"Attached exterior retrofit {ident} (ID={iid}) at ({pod_cx:.0f},{pod_cy:.0f}) has no solid outer shell wall within 140 px"
            )
        else:
            _, gap_px, sid, sident = best_wall
            if gap_px > 2.0:
                errors.append(
                    f"Attached exterior retrofit {ident} (ID={iid}) floats +{gap_px:.1f} px above solid hull face of "
                    f"{sident} (ID={sid}); expected flush/embedded in [-8.0, +2.0] px"
                )
            elif gap_px < -8.0:
                errors.append(
                    f"Attached exterior retrofit {ident} (ID={iid}) is over-buried ({gap_px:.1f} px) inside solid hull face of "
                    f"{sident} (ID={sid}); expected flush/embedded in [-8.0, +2.0] px"
                )

    # 8. Report
    if warnings:
        print(f"WARNINGS ({len(warnings)}):")
        for w in warnings:
            print(f"  [WARN] {w}")

    if errors:
        print(f"FAILED ({len(errors)} errors):", file=sys.stderr)
        for e in errors:
            print(f"  [ERR] {e}", file=sys.stderr)
        return 1

    print(
        f"PASS: {sub_path.name} — {len(structures)} Structures, {len(hulls)} Hulls, {len(gaps)} Gaps, "
        f"{len(waypoints)} WayPoints ({human_spawns} Human, {cargo_spawns} Cargo), "
        f"{len(items)} Items ({signal_wires} active wires, 19/19 Aegis base items, 0 DLC items), "
        f"Ballast {ballast_vol/total_vol*100:.2f}%, Preview {prev_w}x{prev_h} PNG, 0 errors, {len(warnings)} warnings."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

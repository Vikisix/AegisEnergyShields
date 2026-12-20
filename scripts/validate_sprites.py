#!/usr/bin/env python3
"""
Validate all PNG texture atlases and XML texture/sourcerect references for Aegis Energy Shields.
Pure Python 3.13 stdlib (struct + zlib + xml.etree.ElementTree).
"""

import json
import os
import struct
import sys
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path


EXPECTED_ATLASES = {
    "AegisIconsAtlas.png": (512, 256),
    "PersonalShields.png": (1024, 512),
    "ShieldDivingSuits.png": (1024, 512),
    "AegisCombatSuitLimbs.png": (512, 256),
    "AegisAbyssSuitLimbs.png": (512, 256),
    "SubShieldDevices.png": (1024, 1024),
    "SubShieldTurrets.png": (1024, 1024),
    "AegisSchematics.png": (1024, 512),
    "AegisUIAtlas.png": (512, 512),
    "hex_grid.png": (256, 256),
}

# Canonical HumanDefaultRagdoll.xml body limb SourceRects for inheritsourcerect="true" wearables
HUMAN_RAGDOLL_LIMB_RECTS = {
    "rightthigh": (0, 0, 80, 128),
    "leftthigh": (80, 0, 80, 128),
    "rightleg": (0, 128, 80, 128),
    "leftleg": (80, 128, 80, 128),
    "torso": (160, 0, 112, 192),
    "waist": (160, 192, 112, 64),
    "rightarm": (272, 0, 64, 96),
    "leftarm": (336, 0, 64, 96),
    "rightforearm": (272, 96, 64, 64),
    "leftforearm": (336, 96, 64, 64),
    "righthand": (272, 160, 64, 48),
    "lefthand": (336, 160, 64, 48),
    "rightfoot": (272, 208, 64, 48),
    "leftfoot": (336, 208, 64, 48),
}


def is_pow2(n: int) -> bool:
    return n > 0 and (n & (n - 1)) == 0


def decode_png_rgba(path: Path):
    """Parse PNG IHDR and decode 8-bit RGBA pixels into raw bytes."""
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"{path.name}: Invalid PNG signature")

    pos = 8
    width = height = bit_depth = color_type = None
    idat_chunks = []
    while pos < len(data):
        length = struct.unpack(">I", data[pos : pos + 4])[0]
        ctype = data[pos + 4 : pos + 8]
        cdata = data[pos + 8 : pos + 8 + length]
        pos += 12 + length
        if ctype == b"IHDR":
            width, height, bit_depth, color_type, comp, filt, interlace = struct.unpack(">IIBBBBB", cdata)
            if interlace != 0:
                raise ValueError(f"{path.name}: Interlaced PNG unsupported")
        elif ctype == b"IDAT":
            idat_chunks.append(cdata)
        elif ctype == b"IEND":
            break

    if width is None:
        raise ValueError(f"{path.name}: Missing IHDR")

    meta = {
        "width": width,
        "height": height,
        "bit_depth": bit_depth,
        "color_type": color_type,
    }
    if bit_depth != 8 or color_type != 6:
        return meta, None

    raw = zlib.decompress(b"".join(idat_chunks))
    bpp = 4
    stride = width * bpp
    out = bytearray(height * stride)

    def paeth(a: int, b: int, c: int) -> int:
        p = a + b - c
        pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
        if pa <= pb and pa <= pc:
            return a
        return b if pb <= pc else c

    in_idx = 0
    for y in range(height):
        ftype = raw[in_idx]
        in_idx += 1
        row_start = y * stride
        prev_start = (y - 1) * stride
        for x in range(stride):
            v = raw[in_idx]
            in_idx += 1
            a = out[row_start + x - bpp] if x >= bpp else 0
            b = out[prev_start + x] if y > 0 else 0
            c = out[prev_start + x - bpp] if (y > 0 and x >= bpp) else 0
            if ftype == 0:
                out[row_start + x] = v
            elif ftype == 1:
                out[row_start + x] = (v + a) & 0xFF
            elif ftype == 2:
                out[row_start + x] = (v + b) & 0xFF
            elif ftype == 3:
                out[row_start + x] = (v + ((a + b) >> 1)) & 0xFF
            elif ftype == 4:
                out[row_start + x] = (v + paeth(a, b, c)) & 0xFF
            else:
                raise ValueError(f"{path.name}: Unknown PNG filter {ftype}")
    return meta, out


def rect_stats(pixels: bytearray, img_w: int, rect: tuple[int, int, int, int]):
    """Return (opaque_px, total_px, magenta_spill_px, green_spill_px) for a sourcerect."""
    rx, ry, rw, rh = rect
    opaque = 0
    magenta = 0
    green = 0
    for y in range(ry, ry + rh):
        base = (y * img_w + rx) * 4
        for x in range(rw):
            i = base + x * 4
            r, g, b, a = pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]
            if a > 12:
                opaque += 1
                # Pure chroma-key magenta leak check (R>220, G<40, B>220)
                if r > 220 and g < 40 and b > 220 and a > 128:
                    magenta += 1
                # Pure chroma-key green leak check (G>220, R<40, B<40)
                if g > 220 and r < 40 and b < 40 and a > 128:
                    green += 1
    return opaque, rw * rh, magenta, green


def parse_rect(rect_str: str):
    parts = [int(float(p.strip())) for p in rect_str.split(",")]
    if len(parts) != 4:
        raise ValueError(f"Expected 4 ints in sourcerect, got: {rect_str}")
    return tuple(parts)


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    mod_dir = (Path(sys.argv[1]) if len(sys.argv) > 1 else repo_root / "mod").resolve()
    tex_dir = mod_dir / "Content" / "Textures"
    errors: list[str] = []
    warnings: list[str] = []

    print(f"=== Aegis Energy Shields Sprite Validator ===")
    print(f"Mod root: {mod_dir}")
    print(f"Textures: {tex_dir}")

    # 0. Guard against stray build manifests inside mod/ (must live under art_raw/)
    for stray_manifest in sorted(mod_dir.rglob("sprite_manifest.json")):
        errors.append(
            f"Stray build manifest inside mod directory: {stray_manifest.relative_to(mod_dir)} "
            "(must be stored at art_raw/sprite_manifest.json, never inside mod/)"
        )

    loaded_pngs: dict[str, tuple[dict, bytearray]] = {}

    # 1. Verify all expected PNG atlases
    for fname, (exp_w, exp_h) in EXPECTED_ATLASES.items():
        fpath = tex_dir / fname
        if not fpath.is_file():
            errors.append(f"Missing expected texture atlas: {fpath}")
            continue
        try:
            meta, pixels = decode_png_rgba(fpath)
        except Exception as exc:
            errors.append(f"Failed to decode {fname}: {exc}")
            continue

        w, h = meta["width"], meta["height"]
        if (w, h) != (exp_w, exp_h):
            errors.append(f"{fname}: size {w}x{h} != expected {exp_w}x{exp_h}")
        if not (is_pow2(w) and is_pow2(h)):
            errors.append(f"{fname}: dimensions {w}x{h} are not power-of-two")
        if meta["bit_depth"] != 8 or meta["color_type"] != 6:
            errors.append(
                f"{fname}: must be 8-bit RGBA (bit_depth=8, color_type=6), got bit_depth={meta['bit_depth']}, color_type={meta['color_type']}"
            )
            continue

        loaded_pngs[fname] = (meta, pixels)
        opaque, total, mag, grn = rect_stats(pixels, w, (0, 0, w, h))
        pct = 100.0 * opaque / max(1, total)
        print(f"  [OK] {fname:24s} {w:4d}x{h:<4d} RGBA8 | coverage={pct:5.1f}% | chroma_leaks(M={mag}, G={grn})")
        if opaque == 0:
            errors.append(f"{fname}: entirely blank/transparent!")
        if mag > 10 or grn > 10:
            warnings.append(f"{fname}: detected potential chroma-key pixels (magenta={mag}, green={grn})")

    # 2. Validate art_raw/sprite_manifest.json cells (checked relative to mod parent or repo root)
    manifest_candidates = [
        mod_dir.parent / "art_raw" / "sprite_manifest.json",
        repo_root / "art_raw" / "sprite_manifest.json",
    ]
    manifest_path = next((p for p in manifest_candidates if p.is_file()), None)
    if manifest_path is not None:
        try:
            display_manifest = str(manifest_path.relative_to(repo_root))
        except ValueError:
            display_manifest = str(manifest_path)
        print(f"\nChecking {display_manifest} cells...")
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        cell_count = 0
        for atlas_name, cells in manifest.items():
            if atlas_name not in loaded_pngs:
                errors.append(f"Manifest references unloaded atlas: {atlas_name}")
                continue
            meta, pixels = loaded_pngs[atlas_name]
            w, h = meta["width"], meta["height"]
            for cell_name, rect in cells.items():
                rx, ry, rw, rh = rect
                cell_count += 1
                if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > w or ry + rh > h:
                    errors.append(f"Manifest {atlas_name}:{cell_name} rect {rect} out of bounds ({w}x{h})")
                    continue
                opaque, total, mag, grn = rect_stats(pixels, w, (rx, ry, rw, rh))
                if opaque == 0:
                    errors.append(f"Manifest {atlas_name}:{cell_name} rect {rect} is completely blank!")
                if mag > 5 or grn > 5:
                    warnings.append(f"Manifest {atlas_name}:{cell_name} has chroma leak (M={mag}, G={grn})")
        print(f"  Checked {cell_count} manifest sprite cells.")
    else:
        errors.append(
            "Missing art_raw/sprite_manifest.json (expected relative to mod parent or repo root)"
        )

    # 3. Validate any XML files present in mod/Content/
    xml_files = sorted(mod_dir.glob("Content/**/*.xml"))
    xml_refs_checked = 0
    if xml_files:
        print(f"\nChecking {len(xml_files)} XML files for texture/sourcerect references...")
        for xfile in xml_files:
            try:
                tree = ET.parse(xfile)
            except ET.ParseError as exc:
                warnings.append(f"XML parse warning in {xfile.relative_to(mod_dir)}: {exc}")
                continue
            root = tree.getroot()
            for elem in root.iter():
                # Case-insensitive attribute map
                attrs = {k.lower(): v for k, v in elem.attrib.items()}
                tex = attrs.get("texture")
                if not tex:
                    continue
                if "%moddir%" not in tex.lower():
                    continue  # Vanilla/DLC external texture reference
                rel = tex.split("%ModDir%/", 1)[-1].split("%moddir%/", 1)[-1]
                resolved = mod_dir / rel
                xml_refs_checked += 1
                if not resolved.is_file():
                    errors.append(f"{xfile.relative_to(mod_dir)} <{elem.tag}> missing texture: {tex}")
                    continue
                fname = resolved.name
                if fname not in loaded_pngs:
                    try:
                        loaded_pngs[fname] = decode_png_rgba(resolved)
                    except Exception as exc:
                        errors.append(f"{xfile.relative_to(mod_dir)} failed reading {fname}: {exc}")
                        continue
                meta, pixels = loaded_pngs[fname]
                w, h = meta["width"], meta["height"]
                if "sourcerect" in attrs:
                    try:
                        rx, ry, rw, rh = parse_rect(attrs["sourcerect"])
                    except Exception as exc:
                        errors.append(f"{xfile.relative_to(mod_dir)} bad sourcerect={attrs['sourcerect']}: {exc}")
                        continue
                    if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > w or ry + rh > h:
                        errors.append(
                            f"{xfile.relative_to(mod_dir)} <{elem.tag}> sourcerect {rx},{ry},{rw},{rh} exceeds {fname} ({w}x{h})"
                        )
                    elif pixels is not None:
                        opaque, _, _, _ = rect_stats(pixels, w, (rx, ry, rw, rh))
                        if opaque == 0:
                            errors.append(
                                f"{xfile.relative_to(mod_dir)} <{elem.tag}> sourcerect {rx},{ry},{rw},{rh} in {fname} is BLANK"
                            )
                elif "sheetelementsize" in attrs and "sheetindex" in attrs:
                    ew, eh = [int(v.strip()) for v in attrs["sheetelementsize"].split(",")]
                    ix, iy = [int(v.strip()) for v in attrs["sheetindex"].split(",")]
                    rx, ry = ix * ew, iy * eh
                    if rx < 0 or ry < 0 or rx + ew > w or ry + eh > h:
                        errors.append(
                            f"{xfile.relative_to(mod_dir)} <{elem.tag}> sheetindex {ix},{iy} ({ew}x{eh}) exceeds {fname} ({w}x{h})"
                        )
                    elif pixels is not None:
                        opaque, _, _, _ = rect_stats(pixels, w, (rx, ry, ew, eh))
                        if opaque == 0:
                            errors.append(
                                f"{xfile.relative_to(mod_dir)} <{elem.tag}> sheetindex {ix},{iy} in {fname} is BLANK"
                            )
                elif attrs.get("inheritsourcerect", "").lower() == "true" and "limb" in attrs:
                    limb_key = attrs["limb"].strip().lower()
                    if limb_key not in HUMAN_RAGDOLL_LIMB_RECTS:
                        errors.append(
                            f"{xfile.relative_to(mod_dir)} <{elem.tag}> inheritsourcerect='true' references unknown Human ragdoll limb '{attrs['limb']}'"
                        )
                    else:
                        rx, ry, rw, rh = HUMAN_RAGDOLL_LIMB_RECTS[limb_key]
                        if rx < 0 or ry < 0 or rx + rw > w or ry + rh > h:
                            errors.append(
                                f"{xfile.relative_to(mod_dir)} <{elem.tag}> inherited limb '{attrs['limb']}' rect {rx},{ry},{rw},{rh} exceeds {fname} ({w}x{h})"
                            )
                        elif pixels is not None:
                            opaque, _, _, _ = rect_stats(pixels, w, (rx, ry, rw, rh))
                            if opaque == 0:
                                errors.append(
                                    f"{xfile.relative_to(mod_dir)} <{elem.tag}> inherited limb '{attrs['limb']}' rect {rx},{ry},{rw},{rh} in {fname} is BLANK"
                                )
        print(f"  Verified {xml_refs_checked} %ModDir% XML texture references.")
    else:
        print("\nNo XML files found yet in mod/Content/ (skipped XML cross-check).")

    print("\n=== SUMMARY ===")
    for wmsg in warnings:
        print(f"  [WARN] {wmsg}")
    for emsg in errors:
        print(f"  [FAIL] {emsg}")
    if not errors:
        print(f"PASS: All {len(EXPECTED_ATLASES)} atlases valid ({len(warnings)} warnings).")
        return 0
    print(f"FAIL: {len(errors)} error(s), {len(warnings)} warning(s).")
    return 1


if __name__ == "__main__":
    sys.exit(main())

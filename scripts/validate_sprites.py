#!/usr/bin/env python3
"""
Validate all PNG texture atlases and XML texture/sourcerect references for Aegis Energy Shields.
Pure Python 3.13 stdlib (struct + zlib + xml.etree.ElementTree).
"""

import json
import math
import os
import struct
import sys
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path

from baro_paths import path_exists_exact_case


EXPECTED_ATLASES = {
    "AegisIconsAtlas.png": (512, 512),
    "PersonalShields.png": (1024, 512),
    "ShieldDivingSuits.png": (1024, 512),
    "AegisCombatSuitLimbs.png": (512, 256),
    "AegisAbyssSuitLimbs.png": (512, 256),
    "SubShieldDevices.png": (1024, 1024),
    "SubShieldTurrets.png": (1024, 1024),
    "AegisSchematics.png": (1024, 1024),
    "AegisUIAtlas.png": (512, 512),
    "hex_grid.png": (256, 256),
    "hardlight_field.png": (256, 256),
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


def rect_stats(pixels: bytearray, img_w: int, rect: tuple[int, int, int, int], *, allow_violet: bool = False, allow_green: bool = False):
    """Return (opaque_px, total_px, magenta_spill_px, green_spill_px) for a sourcerect.
    Detects both pure chroma-key leaks AND blended lavender/purple or green chroma-spill halos.
    """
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
                if a > 128:
                    # Pure chroma-key magenta OR blended lavender/purple chroma-spill (on non-violet cells)
                    if r > 220 and g < 40 and b > 220:
                        magenta += 1
                    elif not allow_violet and (r - g) > 42 and (b - g) > 42 and (r + b) > 280:
                        magenta += 1
                    # Pure chroma-key green OR blended bright green chroma-spill (on non-emerald cells)
                    if g > 220 and r < 40 and b < 40:
                        green += 1
                    elif not allow_green and (g - r) > 55 and (g - b) > 55 and g > 140:
                        green += 1
    return opaque, rw * rh, magenta, green


def cell_luminance_p90(pixels: bytearray, img_w: int, rect: tuple[int, int, int, int]) -> float:
    """Compute 90th-percentile luminance (0..255) over opaque non-emissive pixels in rect."""
    rx, ry, rw, rh = rect
    lums: list[float] = []
    for y in range(ry, ry + rh):
        base = (y * img_w + rx) * 4
        for x in range(rw):
            i = base + x * 4
            r, g, b, a = pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]
            if a < 128:
                continue
            mx = max(r, g, b)
            mn = min(r, g, b)
            sat = (mx - mn) / mx if mx > 0 else 0.0
            # Exclude glowing saturated emissive diodes/tubes from matte armor value ceiling
            if sat > 0.30 and mx > 110:
                continue
            lums.append(0.299 * r + 0.587 * g + 0.114 * b)
    if not lums:
        return 0.0
    lums.sort()
    return lums[int(len(lums) * 0.90)]


VIOLET_ALLOWED_SUBSTRINGS = (
    "phase_emp",
    "vanguard",
    "abyss",
    "arc_arm",
    "arc_emitter",
    "arc_weapon",
    "heavy_core",
    "blueprint_",
    "aegis_data_blueprint",
    "aegis_directional",
)
GREEN_ALLOWED_SUBSTRINGS = (
    "breachseal",
    "sanctuary",
    "retrofit",
    "blueprint_",
)
DESCENDANTS_LUMA_ATLASES = (
    "SubShieldDevices.png",
    "SubShieldTurrets.png",
    "PersonalShields.png",
    "AegisCombatSuitLimbs.png",
    "AegisAbyssSuitLimbs.png",
    "ShieldDivingSuits.png",
)
# Runtime C# / regression-synced manifest cells that are not referenced directly via XML sourcerects
RUNTIME_WHITELISTED_CELLS: dict[str, set[str]] = {
    "SubShieldTurrets.png": {
        "emitter_small_barrel",
        "emitter_large_barrel",
        "turret_mount_small",
        "turret_mount_small_emissive",
        "turret_mount_large_half",
        "turret_mount_large_half_emissive",
    },
    "AegisUIAtlas.png": {"fx_hit_ripple", "fx_glow_flare"},
    "hex_grid.png": {"hex_grid_tile"},
    "hardlight_field.png": {"hardlight_field_tile"},
    "AegisIconsAtlas.png": {"aegis_combat_divingsuit", "aegis_abyss_divingsuit"},
}


def validate_diving_suit_limb_sheets(
    loaded_pngs: dict[str, tuple[dict, bytearray]],
    manifest: dict[str, dict[str, list[int]]],
    errors: list[str],
) -> None:
    """
    Regression guard for AegisCombatSuitLimbs.png & AegisAbyssSuitLimbs.png:
    - Enforces vanilla HumanDefaultRagdoll.xml limb height parity:
      RightLeg/LeftLeg >= 90px, Torso >= 118px, RightForearm/LeftForearm >= 52px.
    - Enforces RightHand/LeftHand top transparent padding min_y >= 2 (no wrist top-edge clip).
    """
    for atlas_name in ("AegisCombatSuitLimbs.png", "AegisAbyssSuitLimbs.png"):
        if atlas_name not in loaded_pngs:
            continue
        meta, pixels = loaded_pngs[atlas_name]
        if pixels is None:
            continue
        img_w = meta["width"]
        cells = manifest.get(atlas_name) or {}

        def opaque_y_bounds(rect: tuple[int, int, int, int]) -> tuple[int, int]:
            rx, ry, rw, rh = rect
            min_y, max_y = rh, -1
            for y in range(rh):
                base = ((ry + y) * img_w + rx) * 4
                for x in range(rw):
                    if pixels[base + x * 4 + 3] > 20:
                        if y < min_y:
                            min_y = y
                        if y > max_y:
                            max_y = y
                        break
            return min_y, max_y

        min_heights = {
            "RightLeg": 90,
            "LeftLeg": 90,
            "Torso": 118,
            "RightForearm": 52,
            "LeftForearm": 52,
        }
        for limb, min_h in min_heights.items():
            rect = tuple(cells[limb]) if limb in cells else HUMAN_RAGDOLL_LIMB_RECTS.get(limb.lower())
            if rect is None:
                errors.append(f"Suit limb regression ({atlas_name}:{limb}): missing rect")
                continue
            min_y, max_y = opaque_y_bounds(rect)
            h_px = (max_y - min_y + 1) if max_y >= min_y else 0
            if h_px < min_h:
                errors.append(
                    f"Suit limb regression ({atlas_name}:{limb}): opaque height {h_px}px < {min_h}px "
                    "(catches short-shin/shrunk-torso ragdoll gap regression)"
                )

        for hand in ("RightHand", "LeftHand"):
            rect = tuple(cells[hand]) if hand in cells else HUMAN_RAGDOLL_LIMB_RECTS.get(hand.lower())
            if rect is None:
                continue
            min_y, max_y = opaque_y_bounds(rect)
            if max_y >= min_y and min_y < 2:
                errors.append(
                    f"Suit limb regression ({atlas_name}:{hand}): top padding min_y={min_y} < 2 "
                    "(catches wrist top-edge clipping)"
                )


def parse_rect(rect_str: str):
    parts = [int(float(p.strip())) for p in rect_str.split(",")]
    if len(parts) != 4:
        raise ValueError(f"Expected 4 ints in sourcerect, got: {rect_str}")
    return tuple(parts)


DIVING_SUIT_LOCKER_FALLBACK_RECTS = {
    "combat_suit_locker_win": (764, 0, 80, 208),
    "abyss_suit_locker_win": (764, 256, 80, 208),
    "combat_suit_locker_v": (680, 0, 76, 192),
    "abyss_suit_locker_v": (680, 256, 76, 192),
    "combat_suit_locker_h": (0, 184, 224, 64),
    "abyss_suit_locker_h": (0, 440, 224, 64),
}

DIVING_SUIT_ICON_SPECS = [
    ("ShieldDivingSuits.png", "combat_suit_icon", (512, 128, 128, 128)),
    ("ShieldDivingSuits.png", "abyss_suit_icon", (512, 384, 128, 128)),
    ("AegisIconsAtlas.png", "aegis_combat_divingsuit", (128, 192, 64, 64)),
    ("AegisIconsAtlas.png", "aegis_abyss_divingsuit", (192, 192, 64, 64)),
]


def validate_diving_suit_inventory_icons(
    loaded_pngs: dict[str, tuple[dict, bytearray]],
    manifest: dict[str, dict[str, list[int]]],
    errors: list[str],
) -> None:
    """
    Regression checks for diving suit <InventoryIcon> bust cells (128x128 primary in
    ShieldDivingSuits.png + 64x64 synced bust in AegisIconsAtlas.png):
    - Matches vanilla Barotrauma InventoryIconAtlas2.png head+shoulders+upper-chest bust framing:
      broad shoulders filling slot (>=88% width), full height (>=85% height), opaque fill >=50%,
      clean flat bottom cut (>=82% bottom span, catches 28-31% miniature boots regression),
      prominent helmet in upper third (34-58% width), transparent top corners, zero chroma leaks.
    """
    for atlas_name, cell_key, expected_rect in DIVING_SUIT_ICON_SPECS:
        if atlas_name not in loaded_pngs:
            errors.append(f"Diving suit icon regression ({atlas_name}:{cell_key}): atlas not loaded")
            continue
        meta, pixels = loaded_pngs[atlas_name]
        if pixels is None:
            continue
        img_w, img_h = meta["width"], meta["height"]
        exp_x, exp_y, exp_w, exp_h = expected_rect

        atlas_manifest = manifest.get(atlas_name) or {}
        raw_rect = atlas_manifest.get(cell_key)
        if raw_rect is None:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): missing manifest entry "
                f"(expected {expected_rect})"
            )
            rect = expected_rect
        else:
            rect = tuple(raw_rect)
            if rect != expected_rect:
                errors.append(
                    f"Diving suit icon regression ({atlas_name}:{cell_key}): manifest rect {rect} "
                    f"!= expected {expected_rect}"
                )

        rx, ry, rw, rh = rect
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > img_w or ry + rh > img_h:
            errors.append(f"Diving suit icon regression ({atlas_name}:{cell_key}): rect {rect} out of bounds ({img_w}x{img_h})")
            continue

        def px(x: int, y: int) -> tuple[int, int, int, int]:
            i = ((ry + y) * img_w + (rx + x)) * 4
            return pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]

        # 1. Transparent top corners (catches locker-window background leaking into InventoryIcon)
        tl_a = px(0, 0)[3]
        tr_a = px(rw - 1, 0)[3]
        if tl_a != 0 or tr_a != 0:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): top corners must be transparent "
                f"(alpha==0), got TL={tl_a}, TR={tr_a}"
            )

        # 2. Chroma leak check
        opaque_cnt, total_px, mag, grn = rect_stats(pixels, img_w, (rx, ry, rw, rh))
        if mag > 0 or grn > 0:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): detected chroma leak (M={mag}, G={grn})"
            )
        if opaque_cnt == 0:
            errors.append(f"Diving suit icon regression ({atlas_name}:{cell_key}): icon cell is blank")
            continue

        # 3. Row-by-row silhouette geometry
        min_x, max_x, min_y, max_y = rw, -1, rh, -1
        row_spans: list[int] = [0] * rh
        for y in range(rh):
            xs = [x for x in range(rw) if px(x, y)[3] > 20]
            if xs:
                span = xs[-1] - xs[0] + 1
                row_spans[y] = span
                if xs[0] < min_x:
                    min_x = xs[0]
                if xs[-1] > max_x:
                    max_x = xs[-1]
                if y < min_y:
                    min_y = y
                if y > max_y:
                    max_y = y

        bbox_w_pct = 100.0 * (max_x - min_x + 1) / rw
        bbox_h_pct = 100.0 * (max_y - min_y + 1) / rh
        fill_pct = 100.0 * opaque_cnt / total_px
        bot_span_pct = 100.0 * row_spans[max_y] / rw

        # Upper-third helmet width (y in [6%..30%] of cell height: visor/dome above collar & pauldrons)
        hy0 = max(0, int(round(rh * 0.06)))
        hy1 = max(hy0 + 1, int(round(rh * 0.30)))
        helm_max_w = max(row_spans[hy0:hy1], default=0)
        helm_w_pct = 100.0 * helm_max_w / rw

        if bbox_w_pct < 88.0:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): bbox width {bbox_w_pct:.1f}% < 88.0% "
                "(catches narrow miniature full-body silhouette)"
            )
        if bbox_h_pct < 85.0:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): bbox height {bbox_h_pct:.1f}% < 85.0% "
                "(bust must fill vertical slot cleanly like vanilla)"
            )
        if fill_pct < 50.0:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): opaque fill {fill_pct:.1f}% < 50.0% "
                "(catches 26-30% full-body miniature regression)"
            )
        if bot_span_pct < 82.0:
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): bottom row (y={max_y}) span "
                f"{bot_span_pct:.1f}% < 82.0% (catches 28-31% miniature boots regression; must be wide upper-chest cut)"
            )
        if not (34.0 <= helm_w_pct <= 58.0):
            errors.append(
                f"Diving suit icon regression ({atlas_name}:{cell_key}): upper-third helmet width "
                f"{helm_w_pct:.1f}% outside [34.0%, 58.0%] (expected vanilla head+shoulders bust proportions)"
            )


def validate_diving_suit_lockers(
    pixels: bytearray,
    img_w: int,
    img_h: int,
    suit_manifest: dict[str, list[int]] | None,
    errors: list[str],
) -> None:
    """
    Regression checks for ShieldDivingSuits.png stored-suit cells:
    - Windowed lockers (*_locker_win): vanilla-style macro bust close-up, rounded transparent
      corners, bright top lamp rim, U-shaped backlit luminance (top > mid, bottom mist > mid),
      wide shoulders filling flanks, crisp upper-bust contrast, and smooth early mist dissolve.
    - Horizontal lockers (*_locker_h): detached helmet on left + transparent gap + folded bundle.
    - Vertical lockers (*_locker_v): full-height asymmetric side-profile hanging suit (not a
      miniature mirror-symmetric standing mannequin).
    """

    def get_rect(key: str) -> tuple[int, int, int, int] | None:
        raw = (suit_manifest or {}).get(key)
        rect = tuple(raw) if raw is not None else DIVING_SUIT_LOCKER_FALLBACK_RECTS.get(key)
        if rect is None:
            errors.append(f"ShieldDivingSuits.png missing required locker sprite cell '{key}'")
            return None
        rx, ry, rw, rh = rect
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > img_w or ry + rh > img_h:
            errors.append(f"ShieldDivingSuits.png:{key} rect {rect} out of bounds ({img_w}x{img_h})")
            return None
        return rx, ry, rw, rh

    def px(rx: int, ry: int, x: int, y: int) -> tuple[int, int, int, int]:
        i = ((ry + y) * img_w + (rx + x)) * 4
        return pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]

    def lum(r: int, g: int, b: int) -> float:
        return 0.299 * r + 0.587 * g + 0.114 * b

    for prefix in ("combat_suit", "abyss_suit"):
        # 1. Windowed diving suit locker panel (80x208)
        win_key = f"{prefix}_locker_win"
        wrect = get_rect(win_key)
        if wrect is not None:
            rx, ry, rw, rh = wrect
            if (rw, rh) != (80, 208):
                errors.append(
                    f"Diving suit locker regression ({win_key}): expected 80x208 window cell, got {rw}x{rh}"
                )
            else:
                # 1a. Rounded transparent outer corners (matches vanilla pucs.png / slipsuit.png)
                corners = {
                    "(0,0)": px(rx, ry, 0, 0)[3],
                    f"({rw - 1},0)": px(rx, ry, rw - 1, 0)[3],
                    f"(0,{rh - 1})": px(rx, ry, 0, rh - 1)[3],
                    f"({rw - 1},{rh - 1})": px(rx, ry, rw - 1, rh - 1)[3],
                }
                bad_corners = {k: a for k, a in corners.items() if a != 0}
                if bad_corners:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): outer corners must be transparent "
                        f"(alpha==0), got {bad_corners}"
                    )

                # 1b. Bright top interior fluorescent lamp bar at y=1 (catches heavy 2px black border regression)
                top_bar_lum = sum(lum(*px(rx, ry, x, 1)[:3]) for x in range(12, rw - 12)) / (rw - 24)
                if top_bar_lum < 180.0:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): missing bright top lamp rim at y=1 "
                        f"(mean lum={top_bar_lum:.1f} < 180.0; likely dark 2px border regression)"
                    )

                # 1c. Vanilla U-shaped backlit luminance curve (bright top > dark mid-chest < bright bottom mist)
                def band_lum_stats(y0: int, y1: int, x0: int = 10, x1: int = 70) -> tuple[float, float, float]:
                    all_lums: list[float] = []
                    row_stds: list[float] = []
                    row_col_rms: list[float] = []
                    for y in range(y0, y1):
                        row_rgb = [px(rx, ry, x, y)[:3] for x in range(x0, x1)]
                        rl = [lum(*c) for c in row_rgb]
                        all_lums.extend(rl)
                        rm = sum(rl) / len(rl)
                        row_stds.append(math.sqrt(sum((v - rm) ** 2 for v in rl) / len(rl)))
                        ar = sum(c[0] for c in row_rgb) / len(row_rgb)
                        ag = sum(c[1] for c in row_rgb) / len(row_rgb)
                        ab = sum(c[2] for c in row_rgb) / len(row_rgb)
                        row_col_rms.append(
                            math.sqrt(
                                sum((c[0] - ar) ** 2 + (c[1] - ag) ** 2 + (c[2] - ab) ** 2 for c in row_rgb)
                                / len(row_rgb)
                            )
                        )
                    return (
                        sum(all_lums) / len(all_lums),
                        sum(row_stds) / len(row_stds),
                        sum(row_col_rms) / len(row_col_rms),
                    )

                top_lum, _, _ = band_lum_stats(2, 20)
                bust_lum, bust_row_std, _ = band_lum_stats(20, 95)
                mid_lum, _, _ = band_lum_stats(75, 125)
                _, _, midlow_col_rms = band_lum_stats(132, 162)
                bot_lum, bot_row_std, bot_col_rms = band_lum_stats(158, 198)

                if top_lum - mid_lum < 25.0:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): top backlight lum ({top_lum:.1f}) must exceed "
                        f"mid-chest lum ({mid_lum:.1f}) by >= 25.0"
                    )
                if bot_lum - mid_lum < 15.0:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): bottom mist lum ({bot_lum:.1f}) must exceed "
                        f"mid-chest lum ({mid_lum:.1f}) by >= 15.0 (vanilla U-shaped backlit mist; catches dark-bottom inversion)"
                    )

                # 1d. Macro bust scale: prominent helmet dome width (y=18..33) + shoulders darkening side flanks (y=74..108)
                helm_widths: list[int] = []
                for y in range(18, 34):
                    bgl = px(rx, ry, 4, y)[:3]
                    bgr = px(rx, ry, rw - 5, y)[:3]
                    bg = ((bgl[0] + bgr[0]) * 0.5, (bgl[1] + bgr[1]) * 0.5, (bgl[2] + bgr[2]) * 0.5)
                    xs = [
                        x
                        for x in range(8, rw - 8)
                        if math.sqrt(sum((px(rx, ry, x, y)[c] - bg[c]) ** 2 for c in range(3))) > 25.0
                    ]
                    if xs:
                        helm_widths.append(xs[-1] - xs[0] + 1)
                avg_helm_w = (sum(helm_widths) / len(helm_widths)) if helm_widths else 0.0
                if avg_helm_w < 44.0:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): helmet dome width in y=18..33 is only "
                        f"{avg_helm_w:.1f}px (< 44.0px; indicates miniature full-body suit instead of macro bust)"
                    )

                flank_xs = list(range(4, 14)) + list(range(rw - 14, rw - 4))
                top_flank_lum = sum(lum(*px(rx, ry, x, y)[:3]) for y in range(12, 26) for x in flank_xs) / (
                    14 * len(flank_xs)
                )
                sh_flank_lum = sum(lum(*px(rx, ry, x, y)[:3]) for y in range(74, 108) for x in flank_xs) / (
                    34 * len(flank_xs)
                )
                flank_ratio = sh_flank_lum / max(1.0, top_flank_lum)
                if flank_ratio > 0.45:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): shoulder flanks in y=74..108 are too bright "
                        f"(shFlank/topFlank={flank_ratio:.2f} > 0.45; shoulders must fill/darken sides like vanilla bust)"
                    )

                # 1e. Crisp upper-bust contrast & early smooth mist dissolve (zero legs/boots in lower window)
                if bust_row_std < 18.0:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): upper bust contrast too flat "
                        f"(row lum std={bust_row_std:.1f} < 18.0, mean={bust_lum:.1f}; washed-out armor regression)"
                    )
                if midlow_col_rms > 6.5:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): lower-chest/leg zone y=132..162 still shows "
                        f"excess suit structure (color RMS={midlow_col_rms:.1f} > 6.5; mist dissolve starts/ends too late)"
                    )
                if bot_row_std > 8.0 or bot_col_rms > 10.0:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): bottom mist zone y=158..198 is not smooth "
                        f"(row lum std={bot_row_std:.1f} <= 8.0, color RMS={bot_col_rms:.1f} <= 10.0)"
                    )

                # 1f. Desaturated frosted Barotrauma locker glass (mean HSV saturation <= 0.35; catches neon window regression)
                sat_sum = 0.0
                sat_cnt = 0
                for y in range(2, rh - 2):
                    for x in range(2, rw - 2):
                        r, g, b, a = px(rx, ry, x, y)
                        if a > 128:
                            mx = max(r, g, b)
                            mn = min(r, g, b)
                            sat_sum += ((mx - mn) / mx) if mx > 0 else 0.0
                            sat_cnt += 1
                mean_sat = sat_sum / max(1, sat_cnt)
                if mean_sat > 0.35:
                    errors.append(
                        f"Diving suit locker regression ({win_key}): frosted window too saturated "
                        f"(meanSat={mean_sat:.2f} > 0.35; must use muted Barotrauma frosted glass)"
                    )

        # 2. Legacy horizontal locker sprite (224x64): detached helmet on left + gap + folded bundle on right
        h_key = f"{prefix}_locker_h"
        hrect = get_rect(h_key)
        if hrect is not None:
            rx, ry, rw, rh = hrect
            col_opaque = [sum(1 for y in range(rh) if px(rx, ry, x, y)[3] > 20) for x in range(rw)]
            # Find longest contiguous transparent gap inside x=45..100
            best_start = best_len = cur_start = cur_len = 0
            for x in range(45, min(100, rw)):
                if col_opaque[x] == 0:
                    if cur_len == 0:
                        cur_start = x
                    cur_len += 1
                    if cur_len > best_len:
                        best_start, best_len = cur_start, cur_len
                else:
                    cur_len = 0
            left_px = sum(col_opaque[:best_start]) if best_len > 0 else 0
            right_px = sum(col_opaque[best_start + best_len :]) if best_len > 0 else 0
            if best_len < 3 or left_px < 800 or right_px < 2000:
                errors.append(
                    f"Diving suit locker regression ({h_key}): must use vanilla detached-helmet-left + "
                    f"folded-bundle-right layout (gap_cols={best_len} >= 3, helmet_px={left_px} >= 800, "
                    f"bundle_px={right_px} >= 2000; catches rotated standing plank regression)"
                )

        # 3. Legacy vertical locker sprite (76x192): full-height asymmetric side-profile hanging suit
        v_key = f"{prefix}_locker_v"
        vrect = get_rect(v_key)
        if vrect is not None:
            rx, ry, rw, rh = vrect
            opaque_pts = [(x, y) for y in range(rh) for x in range(rw) if px(rx, ry, x, y)[3] > 20]
            if not opaque_pts:
                errors.append(f"Diving suit locker regression ({v_key}): sprite cell is blank")
            else:
                ys = [pt[1] for pt in opaque_pts]
                bbox_h = max(ys) - min(ys) + 1
                fill_pct = 100.0 * len(opaque_pts) / max(1, rw * rh)
                asym_vals: list[float] = []
                for y in range(rh):
                    for x in range(rw // 2):
                        p1 = px(rx, ry, x, y)
                        p2 = px(rx, ry, rw - 1 - x, y)
                        if p1[3] > 20 or p2[3] > 20:
                            asym_vals.append(
                                abs(p1[3] - p2[3]) / 255.0
                                + sum(abs(p1[c] - p2[c]) for c in range(3)) / (3.0 * 255.0)
                            )
                lr_asym = sum(asym_vals) / max(1, len(asym_vals))
                if bbox_h < 165 or fill_pct < 50.0 or lr_asym < 0.20:
                    errors.append(
                        f"Diving suit locker regression ({v_key}): must be a full-height side-profile hanging suit "
                        f"(height={bbox_h}px >= 165, fill={fill_pct:.1f}% >= 50.0%, lrAsymmetry={lr_asym:.3f} >= 0.20; "
                        "catches miniature symmetric standing mannequin regression)"
                    )


BREACH_SEAL_FALLBACK_RECTS = {
    "subshield_breachseal_intact": (512, 512, 128, 128),
    "subshield_breachseal_emissive": (896, 512, 128, 128),
}


def validate_breachseal_sprites(
    pixels: bytearray,
    img_w: int,
    img_h: int,
    dev_manifest: dict[str, list[int]] | None,
    errors: list[str],
) -> None:
    """
    Regression checks for SubShieldDevices.png Breach-Seal Projector cells:
    - subshield_breachseal_intact (512,512,128,128): center lens (r <= 18 px around 64,64)
      must be darkened smoked dark-slate glass (meanLuma < 75 and meanG - meanR < 18),
      catching any baked neon-green lens regression.
    - subshield_breachseal_emissive (896,512,128,128): center lens (r <= 18 px around 64,64)
      must be neutral white (|meanR - meanG| < 12, |meanG - meanB| < 12, meanAlpha >= 180),
      catching any baked-hue emissive regression.
    """

    def get_rect(key: str) -> tuple[int, int, int, int] | None:
        raw = (dev_manifest or {}).get(key)
        rect = tuple(raw) if raw is not None else BREACH_SEAL_FALLBACK_RECTS.get(key)
        if rect is None:
            errors.append(f"SubShieldDevices.png missing required Breach-Seal sprite cell '{key}'")
            return None
        rx, ry, rw, rh = rect
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > img_w or ry + rh > img_h:
            errors.append(f"SubShieldDevices.png:{key} rect {rect} out of bounds ({img_w}x{img_h})")
            return None
        return rx, ry, rw, rh

    def px(rx: int, ry: int, x: int, y: int) -> tuple[int, int, int, int]:
        i = ((ry + y) * img_w + (rx + x)) * 4
        return pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]

    # 1. Intact base sprite: darkened smoked glass lens (zero baked neon-green glow)
    intact_rect = get_rect("subshield_breachseal_intact")
    if intact_rect is not None:
        rx, ry, rw, rh = intact_rect
        cx, cy = rw * 0.5, rh * 0.5
        sum_r = sum_g = sum_lum = 0.0
        count = 0
        for y in range(rh):
            dy = y - cy
            if abs(dy) > 18.0:
                continue
            for x in range(rw):
                dx = x - cx
                if dx * dx + dy * dy <= 18.0 * 18.0:
                    r, g, b, a = px(rx, ry, x, y)
                    if a > 10:
                        sum_r += r
                        sum_g += g
                        sum_lum += 0.299 * r + 0.587 * g + 0.114 * b
                        count += 1
        if count == 0:
            errors.append("Breach-Seal regression (subshield_breachseal_intact): center lens (r<=18) is blank")
        else:
            mean_r = sum_r / count
            mean_g = sum_g / count
            mean_luma = sum_lum / count
            g_minus_r = mean_g - mean_r
            if mean_luma >= 75.0 or g_minus_r >= 18.0:
                errors.append(
                    f"Breach-Seal regression (subshield_breachseal_intact): center lens (r<=18) must be "
                    f"dark smoked glass (meanLuma={mean_luma:.1f} < 75.0, meanG-meanR={g_minus_r:.1f} < 18.0; "
                    "catches baked neon-green lens regression)"
                )

    # 2. Emissive mask: pure neutral-white circular lens disc for clean dynamic state tinting
    emissive_rect = get_rect("subshield_breachseal_emissive")
    if emissive_rect is not None:
        rx, ry, rw, rh = emissive_rect
        cx, cy = rw * 0.5, rh * 0.5
        sum_a = 0.0
        total_px = 0
        sum_r = sum_g = sum_b = sum_lum = 0.0
        lit_px = 0
        for y in range(rh):
            dy = y - cy
            if abs(dy) > 18.0:
                continue
            for x in range(rw):
                dx = x - cx
                if dx * dx + dy * dy <= 18.0 * 18.0:
                    r, g, b, a = px(rx, ry, x, y)
                    sum_a += a
                    total_px += 1
                    if a > 10:
                        sum_r += r
                        sum_g += g
                        sum_b += b
                        sum_lum += 0.299 * r + 0.587 * g + 0.114 * b
                        lit_px += 1
        mean_alpha = sum_a / max(1, total_px)
        if lit_px == 0 or mean_alpha < 180.0:
            errors.append(
                f"Breach-Seal regression (subshield_breachseal_emissive): center lens (r<=18) alpha too low "
                f"(meanAlpha={mean_alpha:.1f} >= 180.0, litPx={lit_px})"
            )
        else:
            mean_r = sum_r / lit_px
            mean_g = sum_g / lit_px
            mean_b = sum_b / lit_px
            mean_luma = sum_lum / lit_px
            rg_diff = abs(mean_r - mean_g)
            gb_diff = abs(mean_g - mean_b)
            if rg_diff >= 12.0 or gb_diff >= 12.0 or mean_luma < 200.0:
                errors.append(
                    f"Breach-Seal regression (subshield_breachseal_emissive): center lens (r<=18) must be "
                    f"neutral white (|R-G|={rg_diff:.1f} < 12.0, |G-B|={gb_diff:.1f} < 12.0, "
                    f"meanLuma={mean_luma:.1f} >= 200.0, meanAlpha={mean_alpha:.1f} >= 180.0; "
                    "catches baked-hue emissive regression)"
                )


RETROFIT_FALLBACK_RECTS = {
    "subshield_retrofit_small_intact": (0, 832, 256, 96),
    "subshield_retrofit_large_intact": (512, 800, 320, 112),
}


def validate_retrofit_sprites(
    pixels: bytearray,
    atlas_w: int,
    atlas_h: int,
    manifest_cells: dict[str, list[int]] | None,
    errors: list[str],
) -> None:
    """
    Regression guard for exterior Bastion Retrofit Emitter sprites in SubShieldDevices.png:
    ensures both Small and Large intact cells anchor their mounting feet flush to the bottom
    edge of their sourcerect (<= 4 transparent rows at the bottom, alpha <= 12), preventing
    floating-gap visual regressions when bolted onto submarine shells.
    """
    def get_rect(cell_name: str) -> tuple[int, int, int, int] | None:
        if manifest_cells and cell_name in manifest_cells:
            r = manifest_cells[cell_name]
            rect = (int(r[0]), int(r[1]), int(r[2]), int(r[3]))
        else:
            rect = RETROFIT_FALLBACK_RECTS[cell_name]
        rx, ry, rw, rh = rect
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > atlas_w or ry + rh > atlas_h:
            errors.append(f"Retrofit regression ({cell_name}): rect {rect} out of bounds ({atlas_w}x{atlas_h})")
            return None
        return rect

    for cell_name in ("subshield_retrofit_small_intact", "subshield_retrofit_large_intact"):
        rect = get_rect(cell_name)
        if rect is None:
            continue
        rx, ry, rw, rh = rect
        bottom_pad_px = 0
        found_opaque = False
        for local_y in range(rh - 1, -1, -1):
            row_base = ((ry + local_y) * atlas_w + rx) * 4
            row_has_opaque = False
            for local_x in range(rw):
                if pixels[row_base + local_x * 4 + 3] > 12:
                    row_has_opaque = True
                    break
            if row_has_opaque:
                found_opaque = True
                break
            bottom_pad_px += 1

        if not found_opaque:
            errors.append(f"Retrofit regression ({cell_name}): sprite cell {rect} is completely blank")
        elif bottom_pad_px > 4:
            errors.append(
                f"Retrofit regression ({cell_name}): bottom transparent padding is {bottom_pad_px} tex px "
                f"(max 4 tex px; causes visible floating gap above submarine exterior hull)"
            )


HELIOS_BELT_FALLBACK_RECTS = {
    "helios_belt_emissive": (192, 64, 112, 56),
    "helios_belt_side_intact": (640, 0, 112, 56),
    "helios_belt_side_emissive": (640, 64, 112, 56),
}


def validate_helios_belt_sprites(
    pixels: bytearray,
    atlas_w: int,
    atlas_h: int,
    personal_manifest: dict[str, list[int]] | None,
    errors: list[str],
) -> None:
    """
    Regression guards for Helios-360 Containment Belt in PersonalShields.png:
    - helios_belt_side_intact (640,0,112,56): opaque width <= 74 tex px and height <= 30 tex px
      (catches wide-bumper floating-overhang regressions on character waistlines).
    - helios_belt_emissive (192,64,112,56) & helios_belt_side_emissive (640,64,112,56):
      zero glowing pixels (alpha > 20) in outer left/right strap & pouch margins
      (catches blue-slate pouch bleed regressions in makeEmissiveGlow).
    """
    def get_rect(cell_name: str) -> tuple[int, int, int, int] | None:
        raw = (personal_manifest or {}).get(cell_name)
        rect = tuple(int(v) for v in raw) if raw is not None else HELIOS_BELT_FALLBACK_RECTS.get(cell_name)
        if rect is None:
            errors.append(f"Helios belt regression ({cell_name}): missing rect")
            return None
        rx, ry, rw, rh = rect
        if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > atlas_w or ry + rh > atlas_h:
            errors.append(f"Helios belt regression ({cell_name}): rect {rect} out of bounds ({atlas_w}x{atlas_h})")
            return None
        return rect

    # 1. Worn side-profile belt snug silhouette bounds (<= 74px wide, <= 30px tall)
    side_rect = get_rect("helios_belt_side_intact")
    if side_rect is not None:
        rx, ry, rw, rh = side_rect
        min_x, max_x, min_y, max_y = rw, -1, rh, -1
        for y in range(rh):
            base = ((ry + y) * atlas_w + rx) * 4
            for x in range(rw):
                if pixels[base + x * 4 + 3] > 20:
                    if x < min_x:
                        min_x = x
                    if x > max_x:
                        max_x = x
                    if y < min_y:
                        min_y = y
                    if y > max_y:
                        max_y = y
        if max_x < min_x or max_y < min_y:
            errors.append("Helios belt regression (helios_belt_side_intact): sprite cell is blank")
        else:
            w_px = max_x - min_x + 1
            h_px = max_y - min_y + 1
            if w_px > 74:
                errors.append(
                    f"Helios belt regression (helios_belt_side_intact): opaque width {w_px}px > 74px "
                    "(catches wide-bumper waist overhang regression)"
                )
            if h_px > 30:
                errors.append(
                    f"Helios belt regression (helios_belt_side_intact): opaque height {h_px}px > 30px "
                    "(catches bulky torso-plate regression)"
                )

    # 2. Outer strap/pouch margin emissive-bleed checks (zero glow pixels in outer margins)
    emissive_margin_specs = [
        ("helios_belt_emissive", 36, 76),
        ("helios_belt_side_emissive", 32, 80),
    ]
    for cell_name, left_cut, right_cut in emissive_margin_specs:
        erect = get_rect(cell_name)
        if erect is None:
            continue
        rx, ry, rw, rh = erect
        left_bleed = 0
        right_bleed = 0
        center_px = 0
        for y in range(rh):
            base = ((ry + y) * atlas_w + rx) * 4
            for x in range(rw):
                if pixels[base + x * 4 + 3] > 20:
                    if x < left_cut:
                        left_bleed += 1
                    elif x > right_cut:
                        right_bleed += 1
                    else:
                        center_px += 1
        if left_bleed > 0 or right_bleed > 0:
            errors.append(
                f"Helios belt emissive bleed regression ({cell_name}): detected glow pixels in outer strap margins "
                f"(left[x<{left_cut}]={left_bleed}, right[x>{right_cut}]={right_bleed}, center={center_px}; "
                "catches cool blue-slate pouch bleed in makeEmissiveGlow)"
            )
        if center_px == 0:
            errors.append(
                f"Helios belt emissive regression ({cell_name}): zero glowing emitter pixels in central band "
                f"[{left_cut}..{right_cut}]"
            )


def validate_console_emissive_retention(
    pixels: bytearray,
    atlas_w: int,
    atlas_h: int,
    dev_manifest: dict[str, list[int]] | None,
    errors: list[str],
) -> None:
    """
    Regression guard for SubShieldDevices.png:subshield_console_emissive:
    ensures makeEmissiveGlow retains crisp CRT screen extraction (>= 250 pixels with alpha > 60)
    so tightening cyan/green thresholds never collapses the console monitor into a fallback blob.
    """
    raw = (dev_manifest or {}).get("subshield_console_emissive")
    rect = tuple(int(v) for v in raw) if raw is not None else (480, 688, 160, 128)
    rx, ry, rw, rh = rect
    if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > atlas_w or ry + rh > atlas_h:
        errors.append(f"Console emissive regression: rect {rect} out of bounds ({atlas_w}x{atlas_h})")
        return
    crisp_px = 0
    for y in range(rh):
        base = ((ry + y) * atlas_w + rx) * 4
        for x in range(rw):
            if pixels[base + x * 4 + 3] > 60:
                crisp_px += 1
    if crisp_px < 250:
        errors.append(
            f"Console emissive regression (subshield_console_emissive): only {crisp_px} crisp glow px (a>60) < 250 "
            "(catches over-tight makeEmissiveGlow threshold wiping CRT screen)"
        )


def validate_turret_addon_sprites(
    pixels: bytearray,
    atlas_w: int,
    atlas_h: int,
    tur_manifest: dict[str, list[int]] | None,
    errors: list[str],
) -> None:
    """
    Regression guards for Turret Attach-Point Bastion Shield Mount Collars in SubShieldTurrets.png:
    - Pairwise non-overlap check across ALL manifest cells in SubShieldTurrets.png.
    - Unpowered mount collar base sprites (small full + large right-half) must have zero baked bright cyan glow left.
    - Large right-half collar must have solid opaque pixels flush along x=0 centerline so horizontal mirroring has zero seam gap.
    - Emissive masks must be crisp pure neutral-white (|R-G|<5, |G-B|<5, meanLuma>=245)
      for dynamic ApplyBaroHardlightPalette tinting without cyan contamination.
    """
    if not tur_manifest:
        errors.append("Turret addon regression: missing SubShieldTurrets.png manifest entries")
        return

    items = [(k, tuple(int(v) for v in r)) for k, r in sorted(tur_manifest.items())]
    for i in range(len(items)):
        k1, (x1, y1, w1, h1) = items[i]
        for j in range(i + 1, len(items)):
            k2, (x2, y2, w2, h2) = items[j]
            if x1 < x2 + w2 and x1 + w1 > x2 and y1 < y2 + h2 and y1 + h1 > y2:
                errors.append(
                    f"SubShieldTurrets.png cell overlap: {k1} {(x1, y1, w1, h1)} overlaps {k2} {(x2, y2, w2, h2)}"
                )

    for base_key, exp_w, exp_h in (
        ("turret_mount_small", 320, 128),
        ("turret_mount_large_half", 256, 152),
    ):
        raw = tur_manifest.get(base_key)
        if raw is None:
            errors.append(f"Turret addon regression: missing base cell '{base_key}'")
            continue
        rx, ry, rw, rh = (int(v) for v in raw)
        if rw != exp_w or rh != exp_h:
            errors.append(
                f"Turret addon regression ({base_key}): expected size ({exp_w},{exp_h}), got ({rw},{rh})"
            )
        baked_cyan = 0
        seam_opaque_x0 = 0
        for y in range(ry, ry + rh):
            row = (y * atlas_w + rx) * 4
            if pixels[row + 3] >= 200:
                seam_opaque_x0 += 1
            for x in range(rw):
                idx = row + x * 4
                r, g, b, a = pixels[idx], pixels[idx + 1], pixels[idx + 2], pixels[idx + 3]
                if a > 40 and max(r, g, b) > 110 and (g - r) > 25 and (b - r) > 25:
                    baked_cyan += 1
        if baked_cyan > 0:
            errors.append(
                f"Turret addon regression ({base_key}): found {baked_cyan} baked bright cyan pixels "
                "(unpowered base lenses/slits must be darkened smoked slate glass)"
            )
        if base_key == "turret_mount_large_half" and seam_opaque_x0 < 20:
            errors.append(
                f"Turret addon regression ({base_key}): left mirror edge x=0 has only {seam_opaque_x0} opaque px (< 20); "
                "centerline plinth must sit flush at x=0 for seamless horizontal mirroring"
            )

    for em_key, exp_w, exp_h in (
        ("turret_mount_small_emissive", 320, 128),
        ("turret_mount_large_half_emissive", 256, 152),
    ):
        raw = tur_manifest.get(em_key)
        if raw is None:
            errors.append(f"Turret addon regression: missing emissive cell '{em_key}'")
            continue
        rx, ry, rw, rh = (int(v) for v in raw)
        if rw != exp_w or rh != exp_h:
            errors.append(
                f"Turret addon regression ({em_key}): expected size ({exp_w},{exp_h}), got ({rw},{rh})"
            )
        lit = 0
        sum_r = sum_g = sum_b = 0.0
        for y in range(ry, ry + rh):
            row = (y * atlas_w + rx) * 4
            for x in range(rw):
                idx = row + x * 4
                r, g, b, a = pixels[idx], pixels[idx + 1], pixels[idx + 2], pixels[idx + 3]
                if a > 40:
                    lit += 1
                    sum_r += r
                    sum_g += g
                    sum_b += b
        if lit < 30:
            errors.append(f"Turret addon regression ({em_key}): too few emissive pixels (lit={lit} < 30)")
        else:
            mr, mg, mb = sum_r / lit, sum_g / lit, sum_b / lit
            luma = 0.299 * mr + 0.587 * mg + 0.114 * mb
            if abs(mr - mg) >= 5.0 or abs(mg - mb) >= 5.0 or luma < 245.0:
                errors.append(
                    f"Turret addon regression ({em_key}): emissive mask must be pure neutral white "
                    f"(mean RGB=({mr:.1f},{mg:.1f},{mb:.1f}), luma={luma:.1f})"
                )

    # Exact pixel-for-pixel horizontal mirror symmetry guard on full-width small turret mount collars
    for sym_key in ("turret_mount_small", "turret_mount_small_emissive"):
        raw = tur_manifest.get(sym_key)
        if raw is None:
            continue
        rx, ry, rw, rh = (int(v) for v in raw)
        half_w = rw // 2
        mismatches = 0
        max_delta = 0
        for y in range(ry, ry + rh):
            row = y * atlas_w
            for x in range(half_w):
                li = (row + rx + x) * 4
                ri = (row + rx + (rw - 1 - x)) * 4
                d = max(
                    abs(pixels[li] - pixels[ri]),
                    abs(pixels[li + 1] - pixels[ri + 1]),
                    abs(pixels[li + 2] - pixels[ri + 2]),
                    abs(pixels[li + 3] - pixels[ri + 3]),
                )
                if d > 0:
                    mismatches += 1
                    if d > max_delta:
                        max_delta = d
        if mismatches > 0:
            errors.append(
                f"Turret addon regression ({sym_key}): expected exact horizontal mirror symmetry, "
                f"found {mismatches} mismatched pixel pairs (max channel diff={max_delta})"
            )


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
        if not path_exists_exact_case(tex_dir, fname) or not fpath.is_file():
            errors.append(f"Missing (or wrong-case) expected texture atlas: {fpath}")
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
        allow_v = fname in ("SubShieldDevices.png", "PersonalShields.png", "ShieldDivingSuits.png", "AegisAbyssSuitLimbs.png", "AegisIconsAtlas.png")
        allow_g = fname in ("SubShieldDevices.png", "PersonalShields.png", "AegisIconsAtlas.png")
        opaque, total, mag, grn = rect_stats(pixels, w, (0, 0, w, h), allow_violet=allow_v, allow_green=allow_g)
        pct = 100.0 * opaque / max(1, total)
        print(f"  [OK] {fname:24s} {w:4d}x{h:<4d} RGBA8 | coverage={pct:5.1f}% | chroma_leaks(M={mag}, G={grn})")
        if opaque == 0:
            errors.append(f"{fname}: entirely blank/transparent!")
        if mag > 10 or grn > 10:
            warnings.append(f"{fname}: detected potential chroma-key pixels (magenta={mag}, green={grn})")

    # 1b. Validate mod/Content/icon.png (256x256 RGBA8 Steam Workshop / Mods Menu emblem)
    icon_rel = "Content/icon.png"
    icon_path = mod_dir / icon_rel
    if not path_exists_exact_case(mod_dir, icon_rel) or not icon_path.is_file():
        errors.append(f"Missing (or wrong-case) mod icon: {icon_path}")
    else:
        try:
            i_meta, i_pixels = decode_png_rgba(icon_path)
        except Exception as exc:
            errors.append(f"Failed to decode {icon_rel}: {exc}")
        else:
            iw, ih = i_meta["width"], i_meta["height"]
            if (iw, ih) != (256, 256):
                errors.append(f"{icon_rel}: size {iw}x{ih} != expected 256x256")
            if i_meta["bit_depth"] != 8 or i_meta["color_type"] != 6 or i_pixels is None:
                errors.append(
                    f"{icon_rel}: must be 8-bit RGBA (bit_depth=8, color_type=6), "
                    f"got bit_depth={i_meta['bit_depth']}, color_type={i_meta['color_type']}"
                )
            else:
                i_op, i_tot, i_mag, i_grn = rect_stats(i_pixels, iw, (0, 0, iw, ih), allow_violet=False, allow_green=False)
                i_pct = 100.0 * i_op / max(1, i_tot)
                print(f"  [OK] {'Content/icon.png':24s} {iw:4d}x{ih:<4d} RGBA8 | coverage={i_pct:5.1f}% | chroma_leaks(M={i_mag}, G={i_grn})")
                if i_op == 0:
                    errors.append(f"{icon_rel}: entirely blank/transparent!")
                if i_mag > 0 or i_grn > 0:
                    errors.append(f"{icon_rel}: chroma leak detected (magenta={i_mag}, green={i_grn})")

    # 2. Validate art_raw/sprite_manifest.json cells (checked relative to mod parent or repo root)
    manifest_candidates = [
        mod_dir.parent / "art_raw" / "sprite_manifest.json",
        repo_root / "art_raw" / "sprite_manifest.json",
    ]
    manifest_path = next((p for p in manifest_candidates if p.is_file()), None)
    manifest: dict[str, dict[str, list[int]]] = {}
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
                low_name = cell_name.lower()
                allow_v = any(tok in low_name for tok in VIOLET_ALLOWED_SUBSTRINGS) or atlas_name == "AegisAbyssSuitLimbs.png"
                allow_g = any(tok in low_name for tok in GREEN_ALLOWED_SUBSTRINGS)
                opaque, total, mag, grn = rect_stats(pixels, w, (rx, ry, rw, rh), allow_violet=allow_v, allow_green=allow_g)
                if opaque == 0:
                    errors.append(f"Manifest {atlas_name}:{cell_name} rect {rect} is completely blank!")
                if mag > 5 or grn > 5:
                    errors.append(
                        f"Chroma-spill leak in {atlas_name}:{cell_name} (M/purple={mag}, G={grn})"
                    )
                # Descendants matte value ceiling check (p90 <= 180 on non-emissive hardware/suit cells)
                is_emissive_or_window = ("emissive" in low_name or "locker_win" in low_name)
                if atlas_name in DESCENDANTS_LUMA_ATLASES and not is_emissive_or_window:
                    p90 = cell_luminance_p90(pixels, w, (rx, ry, rw, rh))
                    if p90 > 180.0:
                        errors.append(
                            f"Descendants value ceiling exceeded in {atlas_name}:{cell_name}: "
                            f"non-emissive p90={p90:.1f} > 180.0 (stark-white regression)"
                        )
        print(f"  Checked {cell_count} manifest sprite cells.")
    else:
        errors.append(
            "Missing art_raw/sprite_manifest.json (expected relative to mod parent or repo root)"
        )

    # 2a. Diving suit ragdoll limb height & hand padding regression guards
    prev_limb_err_count = len(errors)
    validate_diving_suit_limb_sheets(loaded_pngs, manifest, errors)
    limb_errs = len(errors) - prev_limb_err_count
    limb_tag = "OK" if limb_errs == 0 else f"FAIL ({limb_errs} error(s))"
    print(f"  [{limb_tag}] Diving suit limb height & hand-padding checks (2 limb sheets).")

    # 2b. Diving suit locker storage regression guards (windowed bust + mist, horizontal folded, vertical hanging)
    if "ShieldDivingSuits.png" in loaded_pngs:
        s_meta, s_pixels = loaded_pngs["ShieldDivingSuits.png"]
        if s_pixels is not None:
            prev_err_count = len(errors)
            validate_diving_suit_lockers(
                s_pixels,
                s_meta["width"],
                s_meta["height"],
                manifest.get("ShieldDivingSuits.png"),
                errors,
            )
            locker_errs = len(errors) - prev_err_count
            status_tag = "OK" if locker_errs == 0 else f"FAIL ({locker_errs} error(s))"
            print(f"  [{status_tag}] Diving suit locker sprite regression checks (6 storage cells).")

    # 2b2. Diving suit <InventoryIcon> bust regression guards (128x128 in ShieldDivingSuits.png + 64x64 synced in AegisIconsAtlas.png)
    prev_icon_err_count = len(errors)
    validate_diving_suit_inventory_icons(loaded_pngs, manifest, errors)
    icon_errs = len(errors) - prev_icon_err_count
    status_tag = "OK" if icon_errs == 0 else f"FAIL ({icon_errs} error(s))"
    print(f"  [{status_tag}] Diving suit InventoryIcon bust regression checks (4 icon cells: 2x 128x128 + 2x 64x64).")

    # 2c. Breach-Seal Projector ON/OFF sprite regression guards (dark smoked intact lens + neutral-white emissive mask)
    if "SubShieldDevices.png" in loaded_pngs:
        d_meta, d_pixels = loaded_pngs["SubShieldDevices.png"]
        if d_pixels is not None:
            prev_err_count = len(errors)
            validate_breachseal_sprites(
                d_pixels,
                d_meta["width"],
                d_meta["height"],
                manifest.get("SubShieldDevices.png"),
                errors,
            )
            bs_errs = len(errors) - prev_err_count
            status_tag = "OK" if bs_errs == 0 else f"FAIL ({bs_errs} error(s))"
            print(f"  [{status_tag}] Breach-Seal sprite regression checks (intact dark lens + neutral-white emissive).")

            # 2d. Bastion Retrofit Emitter bottom-seating sprite regression guards (<= 4 transparent tex px at bottom)
            prev_ret_err_count = len(errors)
            validate_retrofit_sprites(
                d_pixels,
                d_meta["width"],
                d_meta["height"],
                manifest.get("SubShieldDevices.png"),
                errors,
            )
            ret_errs = len(errors) - prev_ret_err_count
            ret_status = "OK" if ret_errs == 0 else f"FAIL ({ret_errs} error(s))"
            print(f"  [{ret_status}] Retrofit emitter bottom-seating regression checks (2 intact cells, <=4 tex px bottom pad).")

            # 2d2. Console CRT emissive retention guard
            prev_con_err_count = len(errors)
            validate_console_emissive_retention(
                d_pixels,
                d_meta["width"],
                d_meta["height"],
                manifest.get("SubShieldDevices.png"),
                errors,
            )
            con_errs = len(errors) - prev_con_err_count
            con_status = "OK" if con_errs == 0 else f"FAIL ({con_errs} error(s))"
            print(f"  [{con_status}] Console CRT emissive retention check (subshield_console_emissive >= 250 crisp px).")

    # 2e. Helios-360 Containment Belt snug silhouette & outer-margin emissive-bleed regression guards
    if "PersonalShields.png" in loaded_pngs:
        p_meta, p_pixels = loaded_pngs["PersonalShields.png"]
        if p_pixels is not None:
            prev_hel_err_count = len(errors)
            validate_helios_belt_sprites(
                p_pixels,
                p_meta["width"],
                p_meta["height"],
                manifest.get("PersonalShields.png"),
                errors,
            )
            hel_errs = len(errors) - prev_hel_err_count
            hel_status = "OK" if hel_errs == 0 else f"FAIL ({hel_errs} error(s))"
            print(f"  [{hel_status}] Helios-360 belt snug-width & emissive-bleed regression checks (3 cells).")

    # 2e2. Turret-Mounted Bastion Shield Retrofit non-overlap, smoked-base & neutral-white emissive guards
    if "SubShieldTurrets.png" in loaded_pngs:
        t_meta, t_pixels = loaded_pngs["SubShieldTurrets.png"]
        if t_pixels is not None:
            prev_tur_err_count = len(errors)
            validate_turret_addon_sprites(
                t_pixels,
                t_meta["width"],
                t_meta["height"],
                manifest.get("SubShieldTurrets.png"),
                errors,
            )
            tur_errs = len(errors) - prev_tur_err_count
            tur_status = "OK" if tur_errs == 0 else f"FAIL ({tur_errs} error(s))"
            print(f"  [{tur_status}] Turret-Mounted Bastion Shield attach-point collar checks (4 collar cells).")

    # 2f. Bespoke Capacitor Overhaul upgrade medallion check in AegisUIAtlas.png (384,384,128,128)
    if "AegisUIAtlas.png" in loaded_pngs:
        u_meta, u_pixels = loaded_pngs["AegisUIAtlas.png"]
        ui_cells = manifest.get("AegisUIAtlas.png") or {}
        cap_rect = ui_cells.get("upgrade_aegis_capacitor_overhaul")
        if cap_rect != [384, 384, 128, 128]:
            errors.append(
                f"AegisUIAtlas.png missing/moved 'upgrade_aegis_capacitor_overhaul' cell "
                f"(expected [384, 384, 128, 128], got {cap_rect})"
            )
        elif u_pixels is not None:
            c_op, _, c_mag, c_grn = rect_stats(u_pixels, u_meta["width"], (384, 384, 128, 128), allow_violet=False, allow_green=False)
            if c_op == 0 or c_mag > 0 or c_grn > 0:
                errors.append(
                    f"AegisUIAtlas.png:upgrade_aegis_capacitor_overhaul failed integrity check "
                    f"(opaque={c_op}, M={c_mag}, G={c_grn})"
                )
        cap_status = "OK" if cap_rect == [384, 384, 128, 128] else "FAIL"
        print(f"  [{cap_status}] Bespoke upgrade_aegis_capacitor_overhaul cell check (384,384,128,128).")

    # 3. Validate any XML files present in mod/Content/
    xml_files = sorted(mod_dir.glob("Content/**/*.xml"))
    xml_refs_checked = 0
    referenced_rects: dict[str, set[tuple[int, int, int, int]]] = {}
    if xml_files:
        print(f"\nChecking {len(xml_files)} XML files for texture/sourcerect references...")
        for xfile in xml_files:
            try:
                tree = ET.parse(xfile)
            except ET.ParseError as exc:
                errors.append(f"XML parse error in {xfile.relative_to(mod_dir)}: {exc}")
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
                if not path_exists_exact_case(mod_dir, rel) or not resolved.is_file():
                    errors.append(f"{xfile.relative_to(mod_dir)} <{elem.tag}> missing (or wrong-case) texture: {tex}")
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
                    referenced_rects.setdefault(fname, set()).add((rx, ry, rw, rh))
                    if rx < 0 or ry < 0 or rw <= 0 or rh <= 0 or rx + rw > w or ry + rh > h:
                        errors.append(
                            f"{xfile.relative_to(mod_dir)} <{elem.tag}> sourcerect {rx},{ry},{rw},{rh} exceeds {fname} ({w}x{h})"
                        )
                    elif pixels is not None:
                        opaque, _, _, _ = rect_stats(pixels, w, (rx, ry, rw, rh), allow_violet=True, allow_green=True)
                        if opaque == 0:
                            errors.append(
                                f"{xfile.relative_to(mod_dir)} <{elem.tag}> sourcerect {rx},{ry},{rw},{rh} in {fname} is BLANK"
                            )
                elif "sheetelementsize" in attrs and "sheetindex" in attrs:
                    try:
                        se_parts = [int(v.strip()) for v in attrs["sheetelementsize"].split(",")]
                        si_parts = [int(v.strip()) for v in attrs["sheetindex"].split(",")]
                        if len(se_parts) != 2 or len(si_parts) != 2:
                            raise ValueError("expected 2 comma-separated integers")
                        ew, eh = se_parts
                        ix, iy = si_parts
                        if ew <= 0 or eh <= 0 or ix < 0 or iy < 0:
                            raise ValueError(f"non-positive size or negative index ({ew}x{eh} @ {ix},{iy})")
                    except ValueError as exc:
                        errors.append(
                            f"{xfile.relative_to(mod_dir)} <{elem.tag}> invalid sheetelementsize='{attrs['sheetelementsize']}' "
                            f"/ sheetindex='{attrs['sheetindex']}': {exc}"
                        )
                        continue
                    rx, ry = ix * ew, iy * eh
                    referenced_rects.setdefault(fname, set()).add((rx, ry, ew, eh))
                    if rx < 0 or ry < 0 or rx + ew > w or ry + eh > h:
                        errors.append(
                            f"{xfile.relative_to(mod_dir)} <{elem.tag}> sheetindex {ix},{iy} ({ew}x{eh}) exceeds {fname} ({w}x{h})"
                        )
                    elif pixels is not None:
                        opaque, _, _, _ = rect_stats(pixels, w, (rx, ry, ew, eh), allow_violet=True, allow_green=True)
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
                        referenced_rects.setdefault(fname, set()).add((rx, ry, rw, rh))
                        if rx < 0 or ry < 0 or rx + rw > w or ry + rh > h:
                            errors.append(
                                f"{xfile.relative_to(mod_dir)} <{elem.tag}> inherited limb '{attrs['limb']}' rect {rx},{ry},{rw},{rh} exceeds {fname} ({w}x{h})"
                            )
                        elif pixels is not None:
                            opaque, _, _, _ = rect_stats(pixels, w, (rx, ry, rw, rh), allow_violet=True, allow_green=True)
                            if opaque == 0:
                                errors.append(
                                    f"{xfile.relative_to(mod_dir)} <{elem.tag}> inherited limb '{attrs['limb']}' rect {rx},{ry},{rw},{rh} in {fname} is BLANK"
                                )
        print(f"  Verified {xml_refs_checked} %ModDir% XML texture references.")

        # 4. Dead/unreferenced manifest rect check
        dead_cells: list[str] = []
        for atlas_name, cells in manifest.items():
            ref_set = referenced_rects.get(atlas_name, set())
            wl_set = RUNTIME_WHITELISTED_CELLS.get(atlas_name, set())
            for cell_name, rect in cells.items():
                if cell_name in wl_set:
                    continue
                if tuple(rect) not in ref_set:
                    dead_cells.append(f"{atlas_name}:{cell_name} {rect}")
        if dead_cells:
            for dc in dead_cells:
                errors.append(f"Dead/unreferenced manifest sprite cell: {dc}")
        print(f"  [{'OK' if not dead_cells else f'FAIL ({len(dead_cells)} dead)'}] Dead/unreferenced manifest rect check.")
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

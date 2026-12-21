#!/usr/bin/env python3
"""
Aegis Energy Shields — Parametric Tutorial & Testing Submarine Generator.

Builds ``mod/Content/Submarines/AegisProvingGround.sub`` ("AEV-01 Aegis Proving Ground"),
a 100% DLC-free, watertight 2-deck Tier 1 (1,000 mk) submarine featuring ALL 19 base
Aegis Energy Shields items organized into 4 numbered guided tutorial stations, strict
<= 5 wires per ConnectionPanel pin, zero overlapping machines, and a pure-stdlib
640x368 PNG blueprint preview image.

Usage:
    python3 scripts/build_tutorial_sub.py [output_path]
"""

from __future__ import annotations

import base64
import gzip
import math
import struct
import sys
import xml.etree.ElementTree as ET
import zlib
from pathlib import Path
from typing import Dict, List, Optional, Set, Tuple


# ---- Submarine Geometry Constants (+X right/bow, +Y up/dorsal; rect = x, topY, w, h) ----
UPPER_TOP = 276
UPPER_BOT = 20
UPPER_H = UPPER_TOP - UPPER_BOT  # 256

LOWER_TOP = 20
LOWER_BOT = -268
LOWER_H = LOWER_TOP - LOWER_BOT  # 288

SHELL_THICK = 96
WALL_THICK = 48
DOOR_W = 24
DOOR_H = 208
HATCH_W = 128
HATCH_H = 49
WAYPOINT_H = 113  # Human standing waypoint offset above floor


class SubBuilder:
    """Declarative Barotrauma .sub XML builder with automatic ID allocation & wire routing."""

    def __init__(self) -> None:
        self._next_id = 1
        self.structures: List[ET.Element] = []
        self.hulls: List[ET.Element] = []
        self.gaps: List[ET.Element] = []
        self.waypoints: List[ET.Element] = []
        self.items: List[ET.Element] = []

        self._item_by_id: Dict[int, ET.Element] = {}
        self._item_center: Dict[int, Tuple[int, int]] = {}
        self._item_pins: Dict[int, Dict[str, Tuple[str, ET.Element]]] = {}
        self._wp_by_id: Dict[int, ET.Element] = {}
        self._wp_links: Dict[int, List[int]] = {}

        # Geometry logs for preview PNG rendering
        self.hull_rects: List[Tuple[int, int, int, int, str]] = []
        self.shell_rects: List[Tuple[int, int, int, int]] = []
        self.marker_points: List[Tuple[int, int, Tuple[int, int, int]]] = []

    def alloc_id(self) -> int:
        eid = self._next_id
        self._next_id += 1
        assert eid < 65535, "MapEntity ID overflow (>65534)"
        return eid

    # ---- Primitives ----

    def add_structure(
        self,
        identifier: str,
        name: str,
        x: int,
        top_y: int,
        w: int,
        h: int,
        *,
        scale: str = "1",
        depth: str = "0.1",
        color: str = "180,192,202,255",
        flipped_x: bool = False,
        flipped_y: bool = False,
        max_health: str = "200",
        is_shell: bool = False,
    ) -> int:
        sid = self.alloc_id()
        attrib = {
            "name": name,
            "identifier": identifier,
            "ID": str(sid),
            "rect": f"{x},{top_y},{w},{h}",
            "Indestructible": "False",
            "DisableCollision": "False",
            "MaxHealth": max_health,
            "SpecialTag": "",
            "SpriteColor": color,
            "UseDropShadow": "False",
            "DropShadowOffset": "0,0",
            "Scale": scale,
            "Rotation": "0",
            "TextureScale": "1,1",
            "TextureOffset": "0,0",
            "NoAITarget": "False",
            "DisallowedUpgrades": "",
            "SpriteDepth": depth,
            "HiddenInGame": "False",
        }
        if flipped_x:
            attrib["flippedx"] = "true"
        if flipped_y:
            attrib["flippedy"] = "true"
        self.structures.append(ET.Element("Structure", attrib))
        if is_shell:
            self.shell_rects.append((x, top_y, w, h))
        return sid

    def add_hull(
        self,
        room_name: str,
        x: int,
        top_y: int,
        w: int,
        h: int,
        *,
        is_wet: bool = False,
        avoid_staying: bool = False,
        ambient: str = "58,92,126,28",
        station_tag: str = "",
    ) -> int:
        hid = self.alloc_id()
        el = ET.Element(
            "Hull",
            {
                "ID": str(hid),
                "rect": f"{x},{top_y},{w},{h}",
                "water": "0",
                "backgroundsections": "",
                "RoomName": room_name,
                "AmbientLight": ambient,
                "Oxygen": str(w * h),
                "IsWetRoom": "True" if is_wet else "False",
                "AvoidStaying": "True" if avoid_staying else "False",
                "DisallowedUpgrades": "",
                "SpriteDepth": "0.001",
                "Scale": "1",
                "HiddenInGame": "False",
            },
        )
        self.hulls.append(el)
        self.hull_rects.append((x, top_y, w, h, station_tag or room_name))
        return hid

    def add_gap(self, x: int, top_y: int, w: int, h: int, *, horizontal: bool) -> int:
        gid = self.alloc_id()
        el = ET.Element(
            "Gap",
            {
                "ID": str(gid),
                "horizontal": "true" if horizontal else "false",
                "HiddenInGame": "false",
                "IsDisabled": "false",
                "Layer": "",
                "rect": f"{x},{top_y},{w},{h}",
            },
        )
        self.gaps.append(el)
        return gid

    def add_waypoint(
        self,
        x: int,
        y: int,
        spawn: str = "Path",
        *,
        job: str = "",
        idcardtags: str = "",
        gap_id: Optional[int] = None,
        ladder_id: Optional[int] = None,
    ) -> int:
        wid = self.alloc_id()
        attrib = {
            "ID": str(wid),
            "x": str(x),
            "y": str(y),
            "spawn": spawn,
            "IsDisabled": "false",
            "Layer": "",
        }
        if idcardtags:
            attrib["idcardtags"] = idcardtags
        if job:
            attrib["job"] = job
        if gap_id is not None:
            attrib["gap"] = str(gap_id)
        if ladder_id is not None:
            attrib["ladders"] = str(ladder_id)
        el = ET.Element("WayPoint", attrib)
        self.waypoints.append(el)
        self._wp_by_id[wid] = el
        self._wp_links[wid] = []
        return wid

    def link_waypoints(self, a: int, b: int) -> None:
        if a == b:
            return
        if b not in self._wp_links[a]:
            self._wp_links[a].append(b)
        if a not in self._wp_links[b]:
            self._wp_links[b].append(a)

    def add_item(
        self,
        identifier: str,
        x: int,
        top_y: int,
        w: int,
        h: int,
        *,
        scale: str = "0.5",
        depth: str = "0.8",
        tags: str = "",
        rotation: str = "0",
        flipped_x: bool = False,
        flipped_y: bool = False,
        non_interactable: bool = False,
        allow_swapping: bool = True,
        display_side_by_side: bool = False,
        extra_attrs: Optional[Dict[str, str]] = None,
        components: Optional[List[ET.Element]] = None,
        pins: Optional[List[Tuple[str, str]]] = None,
        marker_color: Optional[Tuple[int, int, int]] = None,
    ) -> int:
        iid = self.alloc_id()
        attrib = {
            "name": "",
            "identifier": identifier,
            "ID": str(iid),
            "markedfordeconstruction": "false",
            "rect": f"{x},{top_y},{w},{h}",
            "NonInteractable": "True" if non_interactable else "False",
            "NonPlayerTeamInteractable": "False",
            "AllowSwapping": "True" if allow_swapping else "False",
            "Rotation": rotation,
            "Scale": scale,
            "SpriteColor": "255,255,255,255",
            "InventoryIconColor": "255,255,255,255",
            "ContainerColor": "255,255,255,255",
            "HasBeenInstantiatedOnce": "True",
            "InvulnerableToDamage": "False",
            "Tags": tags,
            "DisplaySideBySideWhenLinked": "True" if display_side_by_side else "False",
            "DisallowedUpgrades": "",
            "SpriteDepth": depth,
            "HiddenInGame": "False",
            "conditionpercentage": "100",
        }
        if flipped_x:
            attrib["flippedx"] = "true"
        if flipped_y:
            attrib["flippedy"] = "true"
        if extra_attrs:
            attrib.update(extra_attrs)

        el = ET.Element("Item", attrib)
        if components:
            for comp in components:
                el.append(comp)

        if pins:
            cp = ET.SubElement(
                el,
                "ConnectionPanel",
                {
                    "Locked": "False",
                    "AllowInGameEditing": "True",
                    "Msg": "ItemMsgRewireScrewdriver",
                },
            )
            pin_map: Dict[str, Tuple[str, ET.Element]] = {}
            for direction, pname in pins:
                tag = "input" if direction == "in" else "output"
                pin_el = ET.SubElement(cp, tag, {"name": pname})
                pin_map[pname] = (tag, pin_el)
            self._item_pins[iid] = pin_map

        self.items.append(el)
        self._item_by_id[iid] = el
        self._item_center[iid] = (x + w // 2, top_y - h // 2)
        if marker_color is not None:
            self.marker_points.append((x + w // 2, top_y - h // 2, marker_color))
        return iid

    def link_items(self, a: int, b: int, *, bidirectional: bool = True) -> None:
        self._append_linked(a, b)
        if bidirectional:
            self._append_linked(b, a)

    def _append_linked(self, item_id: int, target_id: int) -> None:
        el = self._item_by_id[item_id]
        cur = el.attrib.get("linked", "")
        parts = [p for p in cur.split(",") if p]
        s = str(target_id)
        if s not in parts:
            parts.append(s)
        el.attrib["linked"] = ",".join(parts)

    def set_contained(
        self,
        container_id: int,
        child_ids: List[int],
        *,
        slots: Optional[int] = None,
        auto_fill: bool = False,
    ) -> None:
        el = self._item_by_id[container_id]
        ic = el.find("ItemContainer")
        if ic is None:
            ic = ET.SubElement(
                el,
                "ItemContainer",
                {
                    "ContainableRestrictions": "",
                    "AutoFill": "True" if auto_fill else "False",
                    "AllowInGameEditing": "True",
                    "Msg": "ItemMsgInteractSelect",
                    "ExtraStackSize": "0",
                },
            )
        else:
            ic.attrib["AutoFill"] = "True" if auto_fill else "False"
        slot_list = [str(cid) for cid in child_ids]
        if slots is not None and len(slot_list) < slots:
            slot_list.extend([""] * (slots - len(slot_list)))
        ic.attrib["contained"] = ",".join(slot_list)

    def add_wire(
        self,
        src_id: int,
        src_pin: str,
        dst_id: int,
        dst_pin: str,
        *,
        color_id: str = "bluewire",
        mid_points: Optional[List[Tuple[int, int]]] = None,
    ) -> int:
        assert src_id in self._item_pins and src_pin in self._item_pins[src_id], (
            f"Missing src pin {src_pin} on item {src_id}"
        )
        assert dst_id in self._item_pins and dst_pin in self._item_pins[dst_id], (
            f"Missing dst pin {dst_pin} on item {dst_id}"
        )

        sx, sy = self._item_center[src_id]
        dx, dy = self._item_center[dst_id]
        pts: List[Tuple[int, int]] = [(sx, sy)]
        if mid_points:
            pts.extend(mid_points)
        elif sx != dx and sy != dy:
            pts.append((sx, dy))
        pts.append((dx, dy))

        color_rgba = {
            "redwire": "254,23,17,255",
            "bluewire": "51,121,173,255",
            "greenwire": "70,188,108,255",
            "orangewire": "240,145,44,255",
        }.get(color_id, "51,121,173,255")

        wid = self.alloc_id()
        nodes_str = ";".join(f"{px};{py}" for px, py in pts)
        wire_el = ET.Element(
            "Item",
            {
                "name": "",
                "identifier": color_id,
                "ID": str(wid),
                "markedfordeconstruction": "false",
                "rect": f"{sx},{sy},42,16",
                "NonInteractable": "False",
                "NonPlayerTeamInteractable": "False",
                "AllowSwapping": "True",
                "Rotation": "0",
                "Scale": "0.5",
                "SpriteColor": color_rgba,
                "InventoryIconColor": color_rgba,
                "ContainerColor": "255,255,255,255",
                "HasBeenInstantiatedOnce": "True",
                "InvulnerableToDamage": "False",
                "Tags": "smallitem,electricalwire,wire",
                "DisplaySideBySideWhenLinked": "False",
                "DisallowedUpgrades": "",
                "SpriteDepth": "0.8",
                "HiddenInGame": "False",
                "conditionpercentage": "100",
            },
        )
        ET.SubElement(
            wire_el,
            "Holdable",
            {
                "CanBePicked": "True",
                "AllowInGameEditing": "True",
                "Msg": "ItemMsgPickUpSelect",
            },
        )
        ET.SubElement(
            wire_el,
            "Wire",
            {
                "Width": "0.3",
                "NoAutoLock": "False",
                "UseSpriteDepth": "False",
                "nodes": nodes_str,
            },
        )
        self.items.append(wire_el)
        self._item_by_id[wid] = wire_el

        _, src_pin_el = self._item_pins[src_id][src_pin]
        _, dst_pin_el = self._item_pins[dst_id][dst_pin]
        ET.SubElement(src_pin_el, "link", {"w": str(wid), "i": "0"})
        ET.SubElement(dst_pin_el, "link", {"w": str(wid), "i": "1"})
        return wid

    def add_contained_item(
        self,
        identifier: str,
        x: int,
        top_y: int,
        w: int = 24,
        h: int = 24,
        *,
        scale: str = "0.5",
        extra_attrs: Optional[Dict[str, str]] = None,
        components: Optional[List[ET.Element]] = None,
    ) -> int:
        return self.add_item(
            identifier,
            x,
            top_y,
            w,
            h,
            scale=scale,
            depth="0.55",
            extra_attrs=extra_attrs,
            components=components,
        )

    def add_wall_label(
        self,
        text_key: str,
        x: int,
        top_y: int,
        w: int,
        h: int = 26,
        *,
        text_scale: str = "1.0",
        text_color: str = "228,217,167,255",
        ignore_loc: bool = False,
    ) -> int:
        lbl = ET.Element(
            "ItemLabel",
            {
                "Padding": "4,2,4,2",
                "Text": text_key,
                "IgnoreLocalization": "True" if ignore_loc else "False",
                "TextColor": text_color,
                "TextScale": text_scale,
                "AllowInGameEditing": "True",
                "Msg": "",
            },
        )
        return self.add_item(
            "label",
            x,
            top_y,
            w,
            h,
            scale="1",
            depth="0.83",
            non_interactable=True,
            extra_attrs={"SpriteColor": "22,32,42,215"},
            components=[lbl],
        )

    def add_tutorial_terminal(self, welcome_key: str, x: int, top_y: int) -> int:
        term = ET.Element(
            "Terminal",
            {
                "WelcomeMessage": welcome_key,
                "UseMonospaceFont": "False",
                "TextColor": "228,217,167,255",
                "LineStartSymbol": "",
                "Readonly": "True",
                "AllowInGameEditing": "False",
                "Msg": "ItemMsgInteractSelect",
            },
        )
        hold = ET.Element(
            "Holdable",
            {
                "Attached": "True",
                "CanBePicked": "False",
                "AllowInGameEditing": "True",
                "Msg": "ItemMsgDetachWrench",
                "MsgWhenDropped": "ItemMsgPickUpSelect",
            },
        )
        return self.add_item(
            "terminal",
            x,
            top_y,
            72,
            64,
            scale="0.5",
            depth="0.8",
            tags="smallitem,logic",
            components=[term, hold],
            pins=[("in", "signal_in"), ("out", "signal_out"), ("in", "set_text_color"), ("in", "clear_text")],
            marker_color=(243, 198, 92),
        )

    def add_text_display(self, initial_text: str, x: int, top_y: int, *, ignore_loc: bool = True) -> int:
        lbl = ET.Element(
            "ItemLabel",
            {
                "Padding": "10,5,10,12",
                "Text": initial_text,
                "IgnoreLocalization": "True" if ignore_loc else "False",
                "TextColor": "126,242,255,255",
                "TextScale": "1",
                "Scrollable": "True",
                "AllowInGameEditing": "True",
                "Msg": "",
            },
        )
        light = ET.Element(
            "LightComponent",
            {
                "Range": "0",
                "IsOn": "True",
                "LightColor": "255,255,255,0",
                "PowerConsumption": "0",
                "MinVoltage": "0",
            },
        )
        hold = ET.Element(
            "Holdable",
            {
                "Attached": "True",
                "CanBePicked": "False",
                "AllowInGameEditing": "True",
                "Msg": "ItemMsgDetachWrench",
                "MsgWhenDropped": "ItemMsgPickUpSelect",
            },
        )
        return self.add_item(
            "textdisplay",
            x,
            top_y,
            63,
            24,
            scale="0.5",
            depth="0.82",
            tags="mediumitem,logic",
            non_interactable=True,
            components=[lbl, light, hold],
            pins=[("in", "set_text"), ("in", "set_color"), ("in", "set_text_color")],
        )

    def add_power_relay(self, x: int, top_y: int, *, is_on: bool = True, max_power: str = "1000") -> int:
        return self.add_item(
            "relaycomponent",
            x,
            top_y,
            16,
            16,
            scale="0.5",
            depth="0.82",
            tags="smallitem,signal,logic",
            components=[
                ET.Element("RelayComponent", {"IsOn": "True" if is_on else "False", "MaxPower": max_power, "AllowInGameEditing": "True"}),
                ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ],
            pins=[
                ("in", "power_in"),
                ("in", "signal_in1"),
                ("in", "signal_in2"),
                ("in", "toggle"),
                ("in", "set_state"),
                ("out", "power_out"),
                ("out", "signal_out1"),
                ("out", "signal_out2"),
                ("out", "state_out"),
            ],
        )

    def add_door_with_gap(
        self,
        seam_x: int,
        floor_y: int,
        ceiling_y: int,
        *,
        windowed: bool = False,
        is_exterior: bool = False,
        add_lintel: bool = True,
    ) -> Tuple[int, int]:
        if add_lintel:
            lintel_h = ceiling_y - (floor_y + DOOR_H)
            if lintel_h > 0:
                self.add_structure(
                    "ff_y_wall",
                    "Interior Wall",
                    seam_x - WALL_THICK // 2,
                    ceiling_y,
                    WALL_THICK,
                    lintel_h,
                    scale="0.5",
                    depth="0.102",
                    max_health="75",
                )

        gap_w = 48 if is_exterior else 34
        gap_id = self.add_gap(seam_x - gap_w // 2, floor_y + DOOR_H, gap_w, DOOR_H, horizontal=True)
        ident = "windoweddoorwbuttons" if windowed else "doorwbuttons"
        door_comp = ET.Element(
            "Door",
            {
                "OpeningSpeed": "5",
                "ClosingSpeed": "3",
                "ToggleCoolDown": "1",
                "IsOpen": "False",
                "ToggleWhenClicked": "True",
                "UseBetweenOutpostModules": "True",
                "BotsShouldKeepOpen": "False",
                "CanBePicked": "True",
                "AllowInGameEditing": "True",
                "Msg": "ItemMsgForceOpenCrowbar",
            },
        )
        door_id = self.add_item(
            ident,
            seam_x - DOOR_W // 2,
            floor_y + DOOR_H,
            DOOR_W,
            DOOR_H,
            scale="0.5",
            depth="0.84",
            tags="door",
            components=[door_comp],
            pins=[
                ("in", "toggle"),
                ("in", "set_state"),
                ("out", "state_out"),
                ("out", "condition_out"),
                ("out", "activate_out"),
            ],
        )
        self.link_items(door_id, gap_id, bidirectional=False)
        return door_id, gap_id

    def add_hatch_and_ladder(
        self,
        left_x: int,
        deck_y: int,
        ladder_top_y: int,
        ladder_bot_y: int,
        *,
        is_docking_hatch: bool = False,
    ) -> Tuple[int, int, int]:
        gap_top = deck_y + 12 if is_docking_hatch else deck_y + 5
        gap_h = 64 if is_docking_hatch else 59
        gap_id = self.add_gap(left_x, gap_top, HATCH_W, gap_h, horizontal=False)

        door_comp = ET.Element(
            "Door",
            {
                "OpeningSpeed": "3",
                "ClosingSpeed": "3",
                "ToggleCoolDown": "1",
                "IsOpen": "False",
                "ToggleWhenClicked": "True",
                "UseBetweenOutpostModules": "True",
                "BotsShouldKeepOpen": "False",
                "CanBePicked": "True",
                "AllowInGameEditing": "True",
                "Msg": "ItemMsgForceOpenCrowbar",
            },
        )
        hatch_y = deck_y + 8 if is_docking_hatch else deck_y
        hatch_id = self.add_item(
            "hatchwbuttons",
            left_x,
            hatch_y,
            HATCH_W,
            HATCH_H,
            scale="0.5",
            depth="0.84",
            tags="door,hatch",
            components=[door_comp],
            pins=[
                ("in", "toggle"),
                ("in", "set_state"),
                ("out", "state_out"),
                ("out", "condition_out"),
                ("out", "activate_out"),
            ],
        )
        self.link_items(hatch_id, gap_id, bidirectional=False)

        if not is_docking_hatch:
            self.add_structure(
                "platform",
                "Platform",
                left_x,
                deck_y - 1,
                HATCH_W,
                27,
                scale="1",
                depth="0.69",
                max_health="100",
            )

        ladder_x = left_x + HATCH_W // 2 - 5
        ladder_h = ladder_top_y - ladder_bot_y
        ladder_id = self.add_item(
            "ladder",
            ladder_x,
            ladder_top_y,
            11,
            ladder_h,
            scale="0.5",
            depth="0.84",
            tags="ladder",
        )
        return hatch_id, gap_id, ladder_id

    def finalize_waypoints(self) -> None:
        for wid, neighbors in self._wp_links.items():
            el = self._wp_by_id[wid]
            for idx, nid in enumerate(neighbors):
                el.attrib[f"linkedto{idx}"] = str(nid)

    def render_preview_png(self, width: int = 640, height: int = 368) -> bytes:
        """Pure-stdlib 640x368 RGBA PNG architectural blueprint of the submarine + Aegis outer shield."""
        buf = bytearray(width * height * 4)

        def set_px(px: int, py: int, r: int, g: int, b: int, a: int = 255) -> None:
            if 0 <= px < width and 0 <= py < height:
                off = (py * width + px) * 4
                if a >= 255:
                    buf[off] = r
                    buf[off + 1] = g
                    buf[off + 2] = b
                    buf[off + 3] = 255
                else:
                    inv = 255 - a
                    buf[off] = (r * a + buf[off] * inv) // 255
                    buf[off + 1] = (g * a + buf[off + 1] * inv) // 255
                    buf[off + 2] = (b * a + buf[off + 2] * inv) // 255
                    buf[off + 3] = 255

        for y in range(height):
            grad = int(10 + 10 * (y / height))
            for x in range(width):
                r, g, b = grad, grad + 12, grad + 22
                if x % 32 == 0 or y % 32 == 0:
                    r, g, b = r + 7, g + 14, b + 18
                set_px(x, y, r, g, b)

        min_x, max_x = -1680.0, 1680.0
        min_y, max_y = -680.0, 720.0
        scale = min((width - 48) / (max_x - min_x), (height - 48) / (max_y - min_y))
        cx_w = (min_x + max_x) * 0.5
        cy_w = (min_y + max_y) * 0.5

        def w2p(wx: float, wy: float) -> Tuple[int, int]:
            px = int(round(width * 0.5 + (wx - cx_w) * scale))
            py = int(round(height * 0.5 - (wy - cy_w) * scale))
            return px, py

        def fill_world_rect(x: int, top_y: int, w: int, h: int, col: Tuple[int, int, int], alpha: int = 255) -> None:
            x0, y0 = w2p(x, top_y)
            x1, y1 = w2p(x + w, top_y - h)
            for py in range(min(y0, y1), max(y0, y1) + 1):
                for px in range(min(x0, x1), max(x0, x1) + 1):
                    set_px(px, py, col[0], col[1], col[2], alpha)

        def stroke_world_rect(x: int, top_y: int, w: int, h: int, col: Tuple[int, int, int]) -> None:
            x0, y0 = w2p(x, top_y)
            x1, y1 = w2p(x + w, top_y - h)
            lx, rx = min(x0, x1), max(x0, x1)
            ty, by = min(y0, y1), max(y0, y1)
            for px in range(lx, rx + 1):
                set_px(px, ty, *col)
                set_px(px, by, *col)
            for py in range(ty, by + 1):
                set_px(lx, py, *col)
                set_px(rx, py, *col)

        # 1. Glowing Aegis-360 conformal outer shield envelope cleanly enclosing hull corners & emitters
        env_cx, env_cy = 0.0, 8.0
        env_rx, env_ry = 1560.0, 585.0
        pcx, pcy = w2p(env_cx, env_cy)
        prx = env_rx * scale
        pry = env_ry * scale
        for py in range(max(0, int(pcy - pry - 8)), min(height, int(pcy + pry + 9))):
            for px in range(max(0, int(pcx - prx - 8)), min(width, int(pcx + prx + 9))):
                nx = (px - pcx) / prx
                ny = (py - pcy) / pry
                d = math.sqrt(nx * nx + ny * ny)
                if 0.96 <= d <= 1.04:
                    strength = 1.0 - abs(d - 1.0) / 0.04
                    set_px(px, py, 126, 242, 255, int(210 * strength))
                elif 0.88 <= d < 0.96:
                    set_px(px, py, 72, 188, 224, 28)

        # Highlight 30-deg Focus arc on the bow (right)
        for deg_i in range(-15, 16):
            rad = math.radians(deg_i)
            wx = env_cx + env_rx * math.cos(rad)
            wy = env_cy + env_ry * math.sin(rad)
            px, py = w2p(wx, wy)
            for oy in range(-2, 3):
                for ox in range(-2, 3):
                    set_px(px + ox, py + oy, 180, 252, 255, 190)

        # 2. Outer shell plates
        for sx, sy, sw, sh in self.shell_rects:
            fill_world_rect(sx, sy, sw, sh, (76, 92, 106), 255)
            stroke_world_rect(sx, sy, sw, sh, (132, 152, 168))

        # 3. Color-coded tutorial station rooms
        room_palette = {
            "station1": (36, 76, 102),
            "station2": (52, 68, 86),
            "station3": (48, 82, 74),
            "station4": (42, 86, 84),
            "airlock": (34, 62, 78),
            "ballast": (26, 52, 80),
            "engine": (64, 58, 52),
        }
        for hx, hy, hw, hh, tag in self.hull_rects:
            col = room_palette.get(tag, (42, 64, 82))
            fill_world_rect(hx, hy, hw, hh, col, 240)
            stroke_world_rect(hx, hy, hw, hh, (108, 136, 156))

        # 4. Highlight key Aegis shield devices & terminals
        for mx, my, col in self.marker_points:
            px, py = w2p(mx, my)
            for oy in range(-4, 5):
                for ox in range(-4, 5):
                    if ox * ox + oy * oy <= 18:
                        set_px(px + ox, py + oy, col[0], col[1], col[2], 235)

        for x in range(width):
            set_px(x, 0, 92, 178, 206)
            set_px(x, height - 1, 92, 178, 206)
        for y in range(height):
            set_px(0, y, 92, 178, 206)
            set_px(width - 1, y, 92, 178, 206)

        raw_rows = bytearray()
        stride = width * 4
        for y in range(height):
            raw_rows.append(0)
            raw_rows.extend(buf[y * stride : (y + 1) * stride])

        def chunk(ctype: bytes, payload: bytes) -> bytes:
            crc = zlib.crc32(ctype + payload) & 0xFFFFFFFF
            return struct.pack(">I", len(payload)) + ctype + payload + struct.pack(">I", crc)

        ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
        idat = zlib.compress(bytes(raw_rows), level=6)
        return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", idat) + chunk(b"IEND", b"")

    def compute_entity_dimensions(self) -> Tuple[int, int]:
        """Compute actual submarine bounding box across structures, hulls, gaps, and placed non-wire items."""
        contained_ids: Set[str] = set()
        for el in self.items:
            ic = el.find("ItemContainer")
            if ic is not None and "contained" in ic.attrib:
                for tok in ic.attrib["contained"].split(","):
                    tok = tok.strip()
                    if tok:
                        contained_ids.add(tok)

        min_x = float("inf")
        max_x = float("-inf")
        min_y = float("inf")
        max_y = float("-inf")

        def include_rect(el: ET.Element) -> None:
            nonlocal min_x, max_x, min_y, max_y
            rect_raw = el.attrib.get("rect")
            if not rect_raw:
                return
            x, y, w, h = [float(p.strip()) for p in rect_raw.split(",")]
            min_x = min(min_x, x)
            max_x = max(max_x, x + w)
            min_y = min(min_y, y - h)
            max_y = max(max_y, y)

        for el in self.structures:
            include_rect(el)
        for el in self.hulls:
            include_rect(el)
        for el in self.gaps:
            include_rect(el)
        for el in self.items:
            if el.find("Wire") is not None:
                continue
            if el.attrib.get("ID", "") in contained_ids:
                continue
            include_rect(el)

        if min_x == float("inf"):
            return 0, 0
        return int(round(max_x - min_x)), int(round(max_y - min_y))

    def build_xml(self, *, name: str, description: str) -> bytes:
        self.finalize_waypoints()
        preview_b64 = base64.b64encode(self.render_preview_png()).decode("ascii")

        dims_w, dims_h = self.compute_entity_dimensions()

        root = ET.Element(
            "Submarine",
            {
                "description": description,
                "checkval": "0",
                "price": "1000",
                "SoldByFaction": "",
                "MinReputationToBuy": "0",
                "tier": "1",
                "initialsuppliesspawned": "false",
                "noitems": "false",
                "lowfuel": "false",
                "type": "Player",
                "ismanuallyoutfitted": "true",
                "class": "Scout",
                "tags": "0",
                "outposttags": "",
                "triggeroutpostmissionevents": "",
                "gameversion": "1.15.40.0",
                "dimensions": f"{dims_w},{dims_h}",
                "cargocapacity": "8",
                "recommendedcrewsizemin": "1",
                "recommendedcrewsizemax": "6",
                "recommendedcrewexperience": "CrewExperienceLow",
                "requiredcontentpackages": "",
                "name": name,
                "previewimage": preview_b64,
            },
        )

        checkval = (len(self.structures) * 131 + len(self.hulls) * 977 + len(self.items) * 3571) & 0x7FFFFFFF
        root.attrib["checkval"] = str(checkval)

        for el in self.structures:
            root.append(el)
        for el in self.hulls:
            root.append(el)
        for el in self.gaps:
            root.append(el)
        for el in self.waypoints:
            root.append(el)
        for el in self.items:
            root.append(el)

        ET.indent(root, space="  ")
        return ET.tostring(root, encoding="utf-8", xml_declaration=False)


def build_aegis_proving_ground() -> Tuple[bytes, dict]:
    """Constructs the complete AEV-01 Aegis Proving Ground tutorial submarine XML."""
    sb = SubBuilder()

    # =========================================================================
    # 1. HULLS (2 Decks, exact edge-to-edge seams, ZERO overlaps, 14.12% ballast)
    # =========================================================================
    # Upper Deck (y = +20..+276, height = 256, total width = 2400)
    sb.add_hull("roomname.airlock", -1200, UPPER_TOP, 256, UPPER_H, is_wet=True, avoid_staying=True, station_tag="airlock")
    sb.add_hull("roomname.airlockaccess", -944, UPPER_TOP, 544, UPPER_H, station_tag="station4")
    sb.add_hull("roomname.armory", -400, UPPER_TOP, 832, UPPER_H, station_tag="station3")
    sb.add_hull("roomname.commandroom", 432, UPPER_TOP, 768, UPPER_H, station_tag="station1")

    # Lower Deck (y = -268..+20, height = 288, total width = 2400)
    sb.add_hull("roomname.engineroom", -1200, LOWER_TOP, 448, LOWER_H, station_tag="engine")
    sb.add_hull("roomname.ballasttank1", -752, LOWER_TOP, 320, LOWER_H, is_wet=True, avoid_staying=True, station_tag="ballast")
    sb.add_hull("roomname.reactorroom", -432, LOWER_TOP, 1312, LOWER_H, station_tag="station2")
    sb.add_hull("roomname.ballasttank2", 880, LOWER_TOP, 320, LOWER_H, is_wet=True, avoid_staying=True, station_tag="ballast")

    total_vol = (2400 * UPPER_H) + (2400 * LOWER_H)  # 1,305,600
    ballast_vol = (320 * LOWER_H) * 2  # 184,320 (14.1176%)
    neutral_ballast = round(0.07 / (ballast_vol / total_vol), 4)  # 0.4958

    # =========================================================================
    # 2. INTERIOR BACKGROUNDS
    # =========================================================================
    sb.add_structure("FF_Wall_BP", "Background Wall", -1200, UPPER_TOP, 2400, UPPER_H, scale="1", depth="0.98", color="180,192,204,255", max_health="100")
    sb.add_structure("bwbc", "Lower Background Wall", -1200, LOWER_TOP, 2400, LOWER_H, scale="1", depth="0.98", color="165,178,190,255", max_health="100")
    sb.add_structure("smallhorizontalback", "Trim Strip Upper", -1200, UPPER_TOP, 2400, 32, scale="1", depth="0.96", color="130,150,168,255", max_health="100")
    sb.add_structure("smallhorizontalback", "Trim Strip Lower", -1200, LOWER_TOP, 2400, 32, scale="1", depth="0.96", color="120,140,156,255", max_health="100")

    # =========================================================================
    # 3. WATERTIGHT OUTER SHELL (4 px overlap on hull edges; sealed hatches/doors/windows)
    # =========================================================================
    # Dorsal roof shell (topY=368, bottomY=272 -> 4 px overlap with UPPER_TOP=276)
    # Split cleanly around dorsal Docking Hatch opening above Airlock at x = -1136..-1008
    sb.add_structure("shella0deg", "Shell Roof Stern", -1296, 368, 164, SHELL_THICK, depth="0.1", is_shell=True)  # -1296..-1132
    sb.add_structure("shella0deg", "Shell Roof Main", -1012, 368, 2308, SHELL_THICK, depth="0.1", is_shell=True)  # -1012..+1296

    # Ventral keel shell (topY=-264, bottomY=-360 -> 4 px overlap with LOWER_BOT=-268)
    sb.add_structure("shella0deg", "Shell Keel", -1296, -264, 2592, SHELL_THICK, depth="0.1", flipped_y=True, is_shell=True)

    # Stern vertical shell (x=-1292..-1196 -> 4 px overlap with -1200), split around exterior airlock door (y=20..228)
    sb.add_structure("shella90deg", "Shell Stern Upper", -1292, 368, SHELL_THICK, 144, depth="0.1", is_shell=True)  # y=224..368
    sb.add_structure("shella90deg", "Shell Stern Lower", -1292, 24, SHELL_THICK, 384, depth="0.1", is_shell=True)  # y=-360..24

    # Bow vertical shell (x=+1196..+1292 -> 4 px overlap with +1200), with watertight bridge observation window (y=36..260)
    sb.add_structure("shella90deg", "Shell Bow Top", 1196, 368, SHELL_THICK, 112, depth="0.1", flipped_x=True, is_shell=True)  # y=256..368
    sb.add_structure("verticalwindow", "Bridge Bow Window", 1196, 260, 128, 224, depth="0.08", max_health="150", is_shell=True)  # y=36..260
    sb.add_structure("shella90deg", "Shell Bow Lower", 1196, 40, SHELL_THICK, 400, depth="0.1", flipped_x=True, is_shell=True)  # y=-360..40

    # =========================================================================
    # 4. INTERIOR DECK FLOOR (y = +20, split around 3 vertical hatches)
    #    Hatches at: [-912..-784], [-64..+64], [+744..+872]
    # =========================================================================
    sb.add_structure("ff_x_wall", "Deck Floor Stern", -1200, LOWER_TOP, 288, WALL_THICK, scale="0.5", depth="0.101", max_health="75")  # -1200..-912
    sb.add_structure("ff_x_wall", "Deck Floor Mid-Aft", -784, LOWER_TOP, 720, WALL_THICK, scale="0.5", depth="0.101", max_health="75")  # -784..-64
    sb.add_structure("ff_x_wall", "Deck Floor Mid-Bow", 64, LOWER_TOP, 680, WALL_THICK, scale="0.5", depth="0.101", max_health="75")  # +64..+744
    sb.add_structure("ff_x_wall", "Deck Floor Bow", 872, LOWER_TOP, 328, WALL_THICK, scale="0.5", depth="0.101", max_health="75")  # +872..+1200

    # =========================================================================
    # 5. DOORS, HATCHES, LADDERS & DOCKING PORT
    # =========================================================================
    # Upper deck doors
    _, gap_ext_airlock = sb.add_door_with_gap(-1204, UPPER_BOT, UPPER_TOP, is_exterior=True, add_lintel=False)
    _, gap_airlock_st4 = sb.add_door_with_gap(-944, UPPER_BOT, UPPER_TOP, windowed=True)
    _, gap_st4_st3 = sb.add_door_with_gap(-400, UPPER_BOT, UPPER_TOP, windowed=True)
    _, gap_st3_st1 = sb.add_door_with_gap(432, UPPER_BOT, UPPER_TOP, windowed=True)

    # Lower deck doors
    _, gap_eng_bal1 = sb.add_door_with_gap(-752, LOWER_BOT, LOWER_TOP)
    _, gap_bal1_st2 = sb.add_door_with_gap(-432, LOWER_BOT, LOWER_TOP)
    _, gap_st2_bal2 = sb.add_door_with_gap(880, LOWER_BOT, LOWER_TOP)

    # Vertical deck hatches + ladders
    _, gap_hatch_stern, lad_stern = sb.add_hatch_and_ladder(-912, LOWER_TOP, UPPER_BOT + 120, LOWER_BOT)
    _, gap_hatch_mid, lad_mid = sb.add_hatch_and_ladder(-64, LOWER_TOP, UPPER_BOT + 120, LOWER_BOT)
    _, gap_hatch_bow, lad_bow = sb.add_hatch_and_ladder(744, LOWER_TOP, UPPER_BOT + 120, LOWER_BOT)

    # Dorsal Docking Hatch directly above Stern Airlock (x = -1136..-1008)
    dock_inner_hatch, gap_dock, lad_dock = sb.add_hatch_and_ladder(-1136, UPPER_TOP, 356, UPPER_BOT, is_docking_hatch=True)
    dock_port = sb.add_item(
        "dockinghatch",
        -1136,
        368,
        128,
        112,
        scale="0.5",
        depth="0.85",
        tags="light,dock",
        components=[
            ET.Element(
                "DockingPort",
                {
                    "MainDockingPort": "True",
                    "ApplyEffectsOnDocking": "True",
                    "ForceDockingDirection": "Top",
                    "AllowInGameEditing": "True",
                    "Msg": "",
                },
            )
        ],
        pins=[
            ("in", "toggle"),
            ("in", "set_state"),
            ("out", "power"),
            ("out", "state_out"),
            ("out", "proximity_sensor"),
            ("out", "on_dock"),
            ("out", "on_undock"),
        ],
    )

    # =========================================================================
    # 6. BRIGHT LIGHTING (Strictly <= 5 lamps per lighting relay) & OXYGEN VENTS
    # =========================================================================
    upper_lamps: List[int] = []
    for lx in (-660, -240, 240, 620, 1020):
        lid = sb.add_item(
            "lightfluorescentl01",
            lx - 60,
            UPPER_TOP - 2,
            120,
            32,
            scale="0.5",
            depth="0.85",
            tags="largeitem,light",
            components=[
                ET.Element(
                    "LightComponent",
                    {
                        "Range": "720",
                        "IsOn": "True",
                        "LightColor": "215,236,248,185",
                        "PowerConsumption": "5",
                        "MinVoltage": "0.1",
                        "CastShadows": "False",
                    },
                )
            ],
            pins=[("in", "power"), ("in", "toggle"), ("in", "set_state"), ("in", "set_color")],
        )
        upper_lamps.append(lid)

    airlock_lamp = sb.add_item(
        "lamp",
        -1000,
        UPPER_TOP - 8,
        32,
        48,
        scale="0.5",
        depth="0.85",
        tags="smallitem,light",
        components=[
            ET.Element(
                "LightComponent",
                {
                    "Range": "480",
                    "IsOn": "True",
                    "LightColor": "215,236,248,180",
                    "PowerConsumption": "5",
                    "MinVoltage": "0.1",
                    "CastShadows": "False",
                },
            )
        ],
        pins=[("in", "power"), ("in", "toggle"), ("in", "set_state"), ("in", "set_color")],
    )

    lower_lamps: List[int] = []
    for lx in (-980, -592, -200, 320, 1040):
        lid = sb.add_item(
            "lightfluorescentl01",
            lx - 60,
            LOWER_TOP - 48,
            120,
            32,
            scale="0.5",
            depth="0.85",
            tags="largeitem,light",
            components=[
                ET.Element(
                    "LightComponent",
                    {
                        "Range": "760",
                        "IsOn": "True",
                        "LightColor": "210,232,244,180",
                        "PowerConsumption": "5",
                        "MinVoltage": "0.1",
                        "CastShadows": "False",
                    },
                )
            ],
            pins=[("in", "power"), ("in", "toggle"), ("in", "set_state"), ("in", "set_color")],
        )
        lower_lamps.append(lid)

    # Exterior spotlight illuminating the EVA Retrofit Test Pad on stern dorsal hull
    eva_pad_lamp = sb.add_item(
        "lamp",
        -960,
        408,
        32,
        48,
        scale="0.5",
        depth="0.8",
        tags="smallitem,light",
        components=[
            ET.Element(
                "LightComponent",
                {
                    "Range": "540",
                    "IsOn": "True",
                    "LightColor": "126,242,255,200",
                    "PowerConsumption": "5",
                    "MinVoltage": "0.1",
                    "CastShadows": "False",
                    "DrawBehindSubs": "True",
                },
            )
        ],
        pins=[("in", "power"), ("in", "toggle"), ("in", "set_state"), ("in", "set_color")],
    )

    # Oxygen Generator (Station 2 far left) + Vents in every room
    oxy_gen = sb.add_item(
        "oxygenerator",
        -416,
        LOWER_BOT + 192,
        208,
        192,
        scale="0.5",
        depth="0.83",
        tags="oxygengenerator,light",
        pins=[("in", "power_in"), ("out", "condition_out")],
    )
    # Convert 2 room vents (Upper Armory & Lower Reactor) to loosevent (tags="vent,hidden") so Barotrauma has hidden traitor containers
    for vx, vy, is_loose in [
        (-1070, UPPER_BOT + 112, False),
        (-560, UPPER_BOT + 112, False),
        (120, UPPER_BOT + 112, True),
        (980, UPPER_BOT + 112, False),
        (-1020, LOWER_BOT + 112, False),
        (240, LOWER_BOT + 112, True),
    ]:
        if is_loose:
            vid = sb.add_item("loosevent", vx, vy, 72, 72, scale="0.5", depth="0.9", tags="vent,hidden")
        else:
            vid = sb.add_item("vent", vx, vy, 72, 72, scale="0.5", depth="0.9")
        sb.link_items(oxy_gen, vid, bidirectional=True)

    # =========================================================================
    # 7. STATION 1 — BRIDGE & TACTICAL CONTROL (Upper Bow, x = +432..+1200)
    #    Bow hatch open at x = +744..+872
    # =========================================================================
    sb.add_wall_label("aegis.tutorial.header.1", 460, UPPER_TOP - 32, 420, 26)
    sb.add_tutorial_terminal("aegis.tutorial.station1", 452, UPPER_BOT + 128)

    # 3 Bridge Periscopes (Small Bastion, Heavy Bastion, Bow Coilgun)
    periscope_small = sb.add_item("periscope", 532, UPPER_BOT + 101, 67, 101, scale="0.5", depth="0.6", tags="periscope", pins=[("out", "position_out"), ("out", "trigger_out")])
    periscope_large = sb.add_item("periscope", 603, UPPER_BOT + 101, 67, 101, scale="0.5", depth="0.6", tags="periscope", pins=[("out", "position_out"), ("out", "trigger_out")])
    periscope_coilgun = sb.add_item("periscope", 674, UPPER_BOT + 101, 67, 101, scale="0.5", depth="0.6", tags="periscope", pins=[("out", "position_out"), ("out", "trigger_out")])

    # Sonar Monitor cleanly wall-mounted above periscopes (y = 132..238)
    sonar_monitor = sb.add_item(
        "sonarmonitor",
        536,
        UPPER_BOT + 218,
        192,
        106,
        scale="0.5",
        depth="0.83",
        tags="command,sonarmonitor",
        pins=[("in", "power_in"), ("in", "transducer_in"), ("out", "condition_out")],
    )

    # Aegis Shield Control Console right of bow hatch (x = 886..966, y = 84..148)
    shield_console = sb.add_item(
        "subshield_console",
        886,
        UPPER_BOT + 128,
        80,
        64,
        scale="0.5",
        depth="0.8",
        tags="command,statusmonitor,aegis_shield_console",
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("Powered", {"PowerConsumption": "80", "MinVoltage": "0.4", "IsActive": "True", "VulnerableToEMP": "True"}),
        ],
        pins=[
            ("in", "power_in"),
            ("in", "shield_hp_in"),
            ("in", "hit_detected_in"),
            ("out", "set_state_out"),
            ("out", "focus_mode_out"),
            ("out", "overcharge_out"),
            ("out", "angle_out"),
            ("out", "condition_out"),
        ],
        marker_color=(126, 242, 255),
    )

    bridge_hp_display = sb.add_text_display("100", 894, UPPER_BOT + 170)

    # Nav Terminal right beside Bow Window (x = 984..1176, y = 20..172)
    nav_terminal = sb.add_item(
        "navterminal",
        984,
        UPPER_BOT + 152,
        192,
        152,
        scale="0.5",
        depth="0.82",
        tags="light,command,primarynavterminal,navterminal",
        display_side_by_side=True,
        components=[
            ET.Element(
                "Steering",
                {
                    "LevelEndSelected": "True",
                    "NeutralBallastLevel": f"{neutral_ballast:.4f}",
                    "MinVoltage": "0.5",
                    "PowerConsumption": "10",
                    "IsActive": "True",
                    "AllowInGameEditing": "True",
                    "Msg": "ItemMsgInteractSelect",
                },
            ),
            ET.Element(
                "CustomInterface",
                {
                    "Labels": "aegis.nav.toggle360,aegis.nav.togglephase,label.reactorshutdown",
                    "Signals": "1;1;1",
                    "ElementStates": "False,False,False",
                    "AllowInGameEditing": "True",
                    "Msg": "",
                },
            ),
        ],
        pins=[
            ("in", "power_in"),
            ("in", "transducer_in"),
            ("in", "velocity_in"),
            ("out", "velocity_x_out"),
            ("out", "velocity_y_out"),
            ("out", "signal_out1"),
            ("out", "signal_out2"),
            ("out", "signal_out3"),
            ("out", "toggle_docking"),
            ("out", "current_velocity_x"),
            ("out", "current_velocity_y"),
            ("out", "current_position_x"),
            ("out", "current_position_y"),
            ("out", "condition_out"),
        ],
        marker_color=(126, 242, 255),
    )

    # Upper Bridge Junction Box tucked neatly above Nav Terminal (y = 180..268)
    jb_upper = sb.add_item("junctionbox", 1118, UPPER_TOP - 8, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])

    # =========================================================================
    # 8. STATION 2 — REACTOR & SHIELD ENGINEERING BAY (Lower Center, x = -432..+880)
    #    Middle hatch at x = -64..+64; Bow hatch at x = +744..+872
    # =========================================================================
    sb.add_wall_label("aegis.tutorial.header.2", 140, LOWER_TOP - 54, 460, 26)

    # Zone 2A (left of middle hatch, x = -416..-70): OxyGen (-416..-208) + Aegis-720 Heavy Core (-200..-72) + Cap/Loader above
    phase_core = sb.add_item(
        "subshield_phase_emp",
        -200,
        LOWER_BOT + 128,
        128,
        128,
        scale="0.5",
        depth="0.8",
        tags="shieldgenerator,aegis_sub_shield,aegis_phase_emp",
        allow_swapping=True,
        extra_attrs={"aegis_angle": "0.0", "aegis_enabled": "false"},
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("Powered", {"PowerConsumption": "2400", "MinVoltage": "0.5", "IsActive": "False", "VulnerableToEMP": "False"}),
        ],
        pins=[
            ("in", "power_in"),
            ("in", "toggle"),
            ("in", "set_state"),
            ("in", "focus_mode_in"),
            ("in", "set_angle"),
            ("in", "set_recharge_rate"),
            ("in", "overcharge_in"),
            ("out", "shield_hp_out"),
            ("out", "capacitor_charge_out"),
            ("out", "state_out"),
            ("out", "focus_mode_out"),
            ("out", "hit_detected_out"),
            ("out", "impact_angle_out"),
            ("out", "overload_out"),
            ("out", "condition_out"),
        ],
        marker_color=(215, 145, 255),
    )

    cap_phase = sb.add_item(
        "subshield_capacitor",
        -200,
        LOWER_BOT + 220,
        64,
        80,
        scale="0.5",
        depth="0.8",
        tags="shieldcapacitor,aegis_shield_capacitor",
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("PowerContainer", {"Capacity": "1800", "Charge": "450", "MaxOutput": "4500", "MaxRechargeSpeed": "1200", "RechargeSpeed": "600", "ExponentialRechargeSpeed": "False", "Efficiency": "0.8"}),
        ],
        pins=[
            ("out", "power_out"),
            ("in", "power_in"),
            ("out", "charge"),
            ("out", "charge_%"),
            ("out", "charge_rate"),
            ("in", "set_rate"),
            ("out", "condition_out"),
            ("out", "load_value_out"),
            ("out", "power_value_out"),
            ("in", "disable_output"),
        ],
        marker_color=(215, 145, 255),
    )

    loader_small = sb.add_item(
        "subshield_capacitor_loader",
        -130,
        LOWER_BOT + 220,
        64,
        80,
        scale="0.5",
        depth="0.78",
        tags="turretammosource,shieldcapacitor,aegis_shield_capacitor",
        components=[
            ET.Element("PowerContainer", {"Capacity": "900", "Charge": "225", "MaxOutput": "2800", "MaxRechargeSpeed": "900", "RechargeSpeed": "450", "ExponentialRechargeSpeed": "False", "Efficiency": "0.8"}),
        ],
        pins=[("in", "power_in"), ("out", "power_out"), ("out", "charge_%"), ("in", "set_rate"), ("out", "condition_out")],
    )

    # Zone 2B (right of middle hatch, x = +70..+738):
    # Station 2 Tutorial Terminal (+72..+144) + Loader Large above (+76..+140)
    sb.add_tutorial_terminal("aegis.tutorial.station2", 72, LOWER_BOT + 124)
    loader_large = sb.add_item(
        "subshield_capacitor_loader",
        76,
        LOWER_BOT + 220,
        64,
        80,
        scale="0.5",
        depth="0.78",
        tags="turretammosource,shieldcapacitor,aegis_shield_capacitor",
        components=[
            ET.Element("PowerContainer", {"Capacity": "900", "Charge": "225", "MaxOutput": "2800", "MaxRechargeSpeed": "900", "RechargeSpeed": "450", "ExponentialRechargeSpeed": "False", "Efficiency": "0.8"}),
        ],
        pins=[("in", "power_in"), ("out", "power_out"), ("out", "charge_%"), ("in", "set_rate"), ("out", "condition_out")],
    )

    # Coilgun Loader (+150..+232) & Supercapacitor wall-mounted next to Reactor
    coilgun_loader = sb.add_item(
        "coilgunloader",
        150,
        LOWER_BOT + 176,
        82,
        176,
        scale="0.5",
        depth="0.82",
        tags="turretammosource,coilgunequipment",
        pins=[("out", "condition_out"), ("out", "contained_conditions")],
    )
    coilgun_ammo = sb.add_contained_item("coilgunammobox", 164, LOWER_BOT + 60, 47, 39)
    sb.set_contained(coilgun_loader, [coilgun_ammo], slots=1, auto_fill=False)

    # Reactor (6,000 kW, x = +240..+504, y = -268..-100)
    reactor = sb.add_item(
        "reactor1",
        240,
        LOWER_BOT + 168,
        264,
        168,
        scale="0.5",
        depth="0.83",
        tags="reactor,light",
        components=[
            ET.Element(
                "Reactor",
                {
                    "MeltdownDelay": "30",
                    "FireDelay": "10",
                    "MaxPowerOutput": "6000",
                    "FuelConsumptionRate": "0.15",
                    "AutoTemp": "True",
                    "PowerOn": "True",
                    "AllowInGameEditing": "True",
                    "Msg": "ItemMsgInteractSelect",
                },
            )
        ],
        pins=[
            ("out", "power_out"),
            ("out", "temperature_out"),
            ("in", "shutdown"),
            ("out", "meltdown_warning"),
            ("in", "set_fissionrate"),
            ("in", "set_turbineoutput"),
            ("out", "power_value_out"),
            ("out", "load_value_out"),
            ("out", "fuel_out"),
            ("out", "condition_out"),
            ("out", "fuel_percentage_left"),
        ],
        marker_color=(245, 165, 65),
    )
    fuel_rod = sb.add_contained_item("fuelrod", 300, LOWER_BOT + 80, 10, 34)
    sb.set_contained(reactor, [fuel_rod], slots=4, auto_fill=False)

    # Reactor Bay Wall Supplies Cabinet (well clear of Upper Deck crew spawns so Volatile Fulgurium rod doesn't irradiate idle players)
    reactor_rod_cab = sb.add_item(
        "suppliescabinet",
        342,
        LOWER_BOT + 236,
        60,
        66,
        scale="0.5",
        depth="0.84",
        tags="container,suppliescontainer",
    )
    reactor_rod_items = [
        sb.add_contained_item("fulguriumfuelrodvolatile", 360, LOWER_BOT + 200, 10, 36),
        sb.add_contained_item("fuelrod", 360, LOWER_BOT + 200, 10, 34),
    ]
    sb.set_contained(reactor_rod_cab, reactor_rod_items, slots=6, auto_fill=False)

    # Power Distribution Column (x = +512..+567) — strict <= 5 wires per JB!
    jb_main = sb.add_item("junctionbox", 512, LOWER_BOT + 100, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])
    jb_shields = sb.add_item("junctionbox", 512, LOWER_BOT + 206, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])
    jb_aux = sb.add_item("junctionbox", 574, LOWER_BOT + 206, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])
    relay_lights_upper = sb.add_power_relay(576, LOWER_BOT + 230, is_on=True)
    relay_lights_lower = sb.add_power_relay(604, LOWER_BOT + 230, is_on=True)

    # Inline Capacitor 1 -> Aegis-360 Core
    cap_360 = sb.add_item(
        "subshield_capacitor",
        574,
        LOWER_BOT + 96,
        64,
        80,
        scale="0.5",
        depth="0.8",
        tags="shieldcapacitor,aegis_shield_capacitor",
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("PowerContainer", {"Capacity": "1800", "Charge": "450", "MaxOutput": "4500", "MaxRechargeSpeed": "1200", "RechargeSpeed": "600", "ExponentialRechargeSpeed": "False", "Efficiency": "0.8"}),
        ],
        pins=[
            ("out", "power_out"),
            ("in", "power_in"),
            ("out", "charge"),
            ("out", "charge_%"),
            ("out", "charge_rate"),
            ("in", "set_rate"),
            ("out", "condition_out"),
            ("out", "load_value_out"),
            ("out", "power_value_out"),
            ("in", "disable_output"),
        ],
        marker_color=(126, 242, 255),
    )

    eng_cap_display = sb.add_text_display("25", 574, LOWER_BOT + 122)

    core_360 = sb.add_item(
        "subshield_core_360",
        644,
        LOWER_BOT + 128,
        128,
        128,
        scale="0.5",
        depth="0.8",
        tags="shieldgenerator,aegis_sub_shield,aegis_full360",
        allow_swapping=True,
        extra_attrs={"aegis_angle": "0.0", "aegis_enabled": "false"},
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("Powered", {"PowerConsumption": "1200", "MinVoltage": "0.5", "IsActive": "False", "VulnerableToEMP": "True"}),
        ],
        pins=[
            ("in", "power_in"),
            ("in", "toggle"),
            ("in", "set_state"),
            ("in", "focus_mode_in"),
            ("in", "set_angle"),
            ("in", "set_recharge_rate"),
            ("in", "overcharge_in"),
            ("out", "shield_hp_out"),
            ("out", "capacitor_charge_out"),
            ("out", "state_out"),
            ("out", "focus_mode_out"),
            ("out", "hit_detected_out"),
            ("out", "impact_angle_out"),
            ("out", "overload_out"),
            ("out", "condition_out"),
        ],
        marker_color=(126, 242, 255),
    )

    # OFF-by-default "Auto-Track Demo" Circuit mounted neatly above core_360 (y = -132..-36)
    sb.add_wall_label("aegis.tutorial.header.autotrack", 644, LOWER_BOT + 226, 120, 24, text_scale="0.8")
    eng_overload_display = sb.add_text_display("0", 644, LOWER_BOT + 162)
    autotrack_lever = sb.add_item(
        "lever",
        712,
        LOWER_BOT + 194,
        32,
        31,
        scale="0.5",
        depth="0.8",
        tags="smallitem,switch",
        components=[
            ET.Element("Controller", {"IsToggle": "True", "Output": "1", "FalseOutput": "0", "State": "False", "CanBePicked": "True", "Msg": "ItemMsgPressSelect"}),
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
        ],
        pins=[("out", "signal_out")],
    )
    autotrack_relay = sb.add_power_relay(718, LOWER_BOT + 154, is_on=False)

    # Coilgun Supercapacitor cleanly wall-mounted in Station 2 above OxyGen (-380..-303, y = -72..+8 -> wait ceiling is -28! Put at x = -280..-203, wait oxy_gen top is -76 -> keep at x = +420..+497 above reactor? No, reactor top is -100, so y = -94..-14 hits -28! Put coilgun_cap neatly in Station 1 at x = 1020..1097, y = 180..260 right beside jb_upper!)
    coilgun_cap = sb.add_item(
        "supercapacitor",
        1026,
        UPPER_TOP - 12,
        77,
        80,
        scale="0.5",
        depth="0.82",
        tags="supercapacitor",
        components=[ET.Element("PowerContainer", {"Capacity": "20", "Charge": "20", "MaxOutPut": "20000000", "RechargeSpeed": "50", "MaxRechargeSpeed": "100"})],
        pins=[("out", "power_out"), ("in", "power_in"), ("out", "charge"), ("out", "charge_%"), ("out", "charge_rate"), ("in", "set_rate"), ("out", "condition_out")],
    )

    # =========================================================================
    # 9. STATION 3 — PERSONAL SHIELDS ARMORY & RANGE (Upper Center, x = -400..+432)
    #    Middle hatch open at x = -64..+64
    # =========================================================================
    sb.add_wall_label("aegis.tutorial.header.3", -220, UPPER_TOP - 32, 460, 26)

    # Left of middle hatch (-384..-72): Locker A (Personal Shields) + Locker B (Gear/Ammo/EMP) + MedCabinet
    locker_shields = sb.add_item(
        "mediumsteelcabinet",
        -380,
        UPPER_BOT + 187,
        88,
        187,
        scale="0.5",
        depth="0.84",
        tags="container,locker,secarmcab",
        marker_color=(79, 224, 176),
    )
    p_aegis_loaded = sb.add_contained_item("aegis_directional_shield", -350, UPPER_BOT + 100, 32, 148)
    p_aegis_cell = sb.add_contained_item("batterycell", -350, UPPER_BOT + 100, 14, 24)
    sb.set_contained(p_aegis_loaded, [p_aegis_cell], slots=1, auto_fill=False)

    p_aegis_empty = sb.add_contained_item("aegis_directional_shield", -350, UPPER_BOT + 100, 32, 148)
    p_helios_1 = sb.add_contained_item("helios_personal_shield", -350, UPPER_BOT + 100, 56, 28)
    p_helios_2 = sb.add_contained_item("helios_personal_shield", -350, UPPER_BOT + 100, 56, 28)
    p_vanguard_1 = sb.add_contained_item("vanguard_phase_harness", -350, UPPER_BOT + 100, 44, 62, scale="0.35")
    p_vanguard_2 = sb.add_contained_item("vanguard_phase_harness", -350, UPPER_BOT + 100, 44, 62, scale="0.35")
    p_prosth_1 = sb.add_contained_item("aegis_prosthetic_arm", -350, UPPER_BOT + 100, 17, 48, scale="0.55")
    p_prosth_1_cell = sb.add_contained_item("batterycell", -350, UPPER_BOT + 100, 14, 24)
    sb.set_contained(p_prosth_1, [p_prosth_1_cell], slots=1, auto_fill=False)

    p_prosth_2 = sb.add_contained_item("aegis_prosthetic_arm", -350, UPPER_BOT + 100, 17, 48, scale="0.55")
    p_prosth_2_cell = sb.add_contained_item("batterycell", -350, UPPER_BOT + 100, 14, 24)
    sb.set_contained(p_prosth_2, [p_prosth_2_cell], slots=1, auto_fill=False)
    p_dome_spare = sb.add_contained_item(
        "sanctuary_dome_projector",
        -350,
        UPPER_BOT + 100,
        64,
        64,
        extra_attrs={"aegis_enabled": "false", "aegis_domeradius": "180.0"},
    )

    # Toggleable SwappableProsthetic weapon arms (3-level nested containment: arm -> child weapon -> reactor fuel rod)
    p_blade_arm = sb.add_contained_item("aegis_blade_arm", -350, UPPER_BOT + 100, 18, 48, scale="0.55")
    p_blade_wep = sb.add_contained_item(
        "aegis_energy_blade",
        -350,
        UPPER_BOT + 100,
        56,
        14,
        scale="0.5",
    )
    p_blade_rod = sb.add_contained_item("fuelrod", -350, UPPER_BOT + 100, 10, 34)
    sb.set_contained(p_blade_wep, [p_blade_rod], slots=1, auto_fill=False)
    sb.set_contained(p_blade_arm, [p_blade_wep], slots=1, auto_fill=False)
    blade_arm_ic = sb._item_by_id[p_blade_arm].find("ItemContainer")
    if blade_arm_ic is not None:
        blade_arm_ic.attrib["AlwaysContainedItemsSpawned"] = "True"
        blade_arm_ic.attrib["Locked"] = "True"

    p_arc_arm = sb.add_contained_item("aegis_arc_arm", -350, UPPER_BOT + 100, 20, 48, scale="0.55")
    p_arc_wep = sb.add_contained_item(
        "aegis_arc_emitter",
        -350,
        UPPER_BOT + 100,
        60,
        18,
        scale="0.5",
    )
    p_arc_rod = sb.add_contained_item("fulguriumfuelrod", -350, UPPER_BOT + 100, 10, 34)
    sb.set_contained(p_arc_wep, [p_arc_rod], slots=1, auto_fill=False)
    sb.set_contained(p_arc_arm, [p_arc_wep], slots=1, auto_fill=False)
    arc_arm_ic = sb._item_by_id[p_arc_arm].find("ItemContainer")
    if arc_arm_ic is not None:
        arc_arm_ic.attrib["AlwaysContainedItemsSpawned"] = "True"
        arc_arm_ic.attrib["Locked"] = "True"

    # Also place spare batteries + 3 spare fuel rod varieties (Uranium/Thorium/Fulgurium) in Locker A (18/20 slots used)
    locker_a_contents = [
        p_aegis_loaded, p_aegis_empty, p_helios_1, p_helios_2,
        p_vanguard_1, p_vanguard_2, p_prosth_1, p_prosth_2,
        p_blade_arm, p_arc_arm, p_dome_spare,
        sb.add_contained_item("batterycell", -350, UPPER_BOT + 100, 14, 24),
        sb.add_contained_item("batterycell", -350, UPPER_BOT + 100, 14, 24),
        sb.add_contained_item("fulguriumbatterycell", -350, UPPER_BOT + 100, 14, 24),
        sb.add_contained_item("fulguriumbatterycell", -350, UPPER_BOT + 100, 14, 24),
        sb.add_contained_item("fuelrod", -350, UPPER_BOT + 100, 10, 34),
        sb.add_contained_item("thoriumfuelrod", -350, UPPER_BOT + 100, 10, 34),
        sb.add_contained_item("fulguriumfuelrod", -350, UPPER_BOT + 100, 10, 34),
    ]
    sb.set_contained(locker_shields, locker_a_contents, slots=20, auto_fill=False)

    locker_gear = sb.add_item(
        "mediumsteelcabinet",
        -284,
        UPPER_BOT + 187,
        88,
        187,
        scale="0.5",
        depth="0.84",
        tags="container,locker,secarmcab",
    )
    gear_items: List[int] = []
    for _ in range(6):
        gear_items.append(sb.add_contained_item("batterycell", -250, UPPER_BOT + 100, 14, 24))
    for _ in range(4):
        gear_items.append(sb.add_contained_item("fulguriumbatterycell", -250, UPPER_BOT + 100, 14, 24))
    for _ in range(4):
        gear_items.append(sb.add_contained_item("empgrenade", -250, UPPER_BOT + 100, 14, 27))
    gear_items.append(sb.add_contained_item("revolver", -250, UPPER_BOT + 100, 38, 20))
    gear_items.append(sb.add_contained_item("revolverround", -250, UPPER_BOT + 100, 12, 6))
    smg = sb.add_contained_item("smg", -250, UPPER_BOT + 100, 72, 40)
    smg_mag_in = sb.add_contained_item("smgmagazine", -250, UPPER_BOT + 100, 11, 22)
    sb.set_contained(smg, [smg_mag_in], slots=1, auto_fill=False)
    gear_items.append(smg)
    gear_items.append(sb.add_contained_item("smgmagazine", -250, UPPER_BOT + 100, 11, 22))
    gear_items.append(sb.add_contained_item("shotgun", -250, UPPER_BOT + 100, 92, 27))
    gear_items.append(sb.add_contained_item("shotgunshell", -250, UPPER_BOT + 100, 12, 6))
    sb.set_contained(locker_gear, gear_items, slots=20, auto_fill=False)

    med_cabinet = sb.add_item(
        "medcabinet",
        -184,
        UPPER_BOT + 173,
        104,
        173,
        scale="0.5",
        depth="0.84",
        tags="container,medcontainer,medcab",
    )
    med_items: List[int] = []
    # Bone Saws (for amputating Left/Right arms in Health Interface to test prosthetic installation)
    for _ in range(2):
        med_items.append(sb.add_contained_item("bonesaw", -140, UPPER_BOT + 100, 56, 16, scale="0.5"))
    # Surgical recovery & anesthesia supplies (18/35 slots used, 17 free)
    for _ in range(4):
        med_items.append(sb.add_contained_item("antibleeding2", -140, UPPER_BOT + 100, 13, 21, scale="0.5"))
    for _ in range(4):
        med_items.append(sb.add_contained_item("antidama1", -140, UPPER_BOT + 100, 18, 34, scale="0.5"))
    for _ in range(2):
        med_items.append(sb.add_contained_item("antibloodloss2", -140, UPPER_BOT + 100, 41, 22, scale="0.5"))
    for _ in range(2):
        med_items.append(sb.add_contained_item("antibloodloss1", -140, UPPER_BOT + 100, 42, 23, scale="0.5"))
    for _ in range(2):
        med_items.append(sb.add_contained_item("chloralhydrate", -140, UPPER_BOT + 100, 18, 34, scale="0.5"))
    for _ in range(2):
        med_items.append(sb.add_contained_item("antinarc", -140, UPPER_BOT + 100, 19, 34, scale="0.5"))
    sb.set_contained(med_cabinet, med_items, slots=35, auto_fill=False)

    # Right of middle hatch (+72..+416): Fabricator (+76..+244) + Deconstructor (+252..+380) + Terminal above Deconstructor
    fabricator = sb.add_item("fabricator", 76, UPPER_BOT + 200, 168, 200, scale="0.5", depth="0.83", tags="fabricator", pins=[("in", "power_in"), ("out", "condition_out")])
    deconstructor = sb.add_item("deconstructor", 252, UPPER_BOT + 160, 128, 160, scale="0.5", depth="0.83", tags="deconstructor", pins=[("in", "power_in"), ("out", "condition_out")])
    sb.add_tutorial_terminal("aegis.tutorial.station3", 280, UPPER_BOT + 228)
    jb_armory = sb.add_item("junctionbox", 360, UPPER_BOT + 246, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])

    # =========================================================================
    # 10. STATION 4 — BREACH-SEAL, SANCTUARY DOME & EVA RETROFIT AIRLOCK (Upper Stern)
    #     Stern deck hatch open at x = -912..-784; solid deck x = -780..-412 (368 px)
    # =========================================================================
    sb.add_wall_label("aegis.tutorial.header.4", -900, UPPER_TOP - 32, 460, 26)

    # EVA Tools & Spare Wiring Cabinet (-778..-690, y = 20..207)
    locker_eva = sb.add_item("mediumsteelcabinet", -778, UPPER_BOT + 187, 88, 187, scale="0.5", depth="0.84", tags="container,locker,engcab")
    eva_tools = [
        sb.add_contained_item("wrench", -748, UPPER_BOT + 100, 32, 10),
        sb.add_contained_item("wrench", -748, UPPER_BOT + 100, 32, 10),
        sb.add_contained_item("screwdriver", -748, UPPER_BOT + 100, 26, 8),
        sb.add_contained_item("screwdriver", -748, UPPER_BOT + 100, 26, 8),
        sb.add_contained_item("plasmacutter", -748, UPPER_BOT + 100, 44, 24),
        sb.add_contained_item("weldingtool", -748, UPPER_BOT + 100, 44, 24),
        sb.add_contained_item("weldingfueltank", -748, UPPER_BOT + 100, 14, 30),
        sb.add_contained_item("weldingfueltank", -748, UPPER_BOT + 100, 14, 30),
        sb.add_contained_item("bluewire", -748, UPPER_BOT + 100, 21, 8),
        sb.add_contained_item("bluewire", -748, UPPER_BOT + 100, 21, 8),
        sb.add_contained_item("bluewire", -748, UPPER_BOT + 100, 21, 8),
        sb.add_contained_item("bluewire", -748, UPPER_BOT + 100, 21, 8),
        sb.add_contained_item("redwire", -748, UPPER_BOT + 100, 21, 8),
        sb.add_contained_item("redwire", -748, UPPER_BOT + 100, 21, 8),
    ]
    sb.set_contained(locker_eva, eva_tools, slots=20, auto_fill=False)

    # 2-Tier EVA Retrofit Kit Staging Shelf (-682..-522, solid floor + platform shelf above!)
    sb.add_item(
        "subshield_retrofit_large",
        -682,
        UPPER_BOT + 56,
        160,
        56,
        scale="0.5",
        depth="0.55",
        tags="shieldemitter,largeshieldemitter,aegis_sub_shield,aegis_directional,aegis_exterior_mountable",
        allow_swapping=False,
        components=[
            ET.Element("Holdable", {"Attached": "False", "CanBePicked": "True", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
        ],
    )
    sb.add_structure("platform", "EVA Kit Shelf", -682, UPPER_BOT + 86, 160, 24, scale="1", depth="0.69", max_health="100")
    sb.add_item(
        "subshield_retrofit_small",
        -666,
        UPPER_BOT + 134,
        128,
        48,
        scale="0.5",
        depth="0.55",
        tags="shieldemitter,smallshieldemitter,aegis_sub_shield,aegis_directional,aegis_exterior_mountable",
        allow_swapping=False,
        components=[
            ET.Element("Holdable", {"Attached": "False", "CanBePicked": "True", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
        ],
    )

    # Station 4 Tutorial Terminal & JB Stern (4/5 wires -> 1 OPEN slot for DIY EVA Retrofit!)
    sb.add_tutorial_terminal("aegis.tutorial.station4", -682, UPPER_BOT + 216)
    jb_stern = sb.add_item("junctionbox", -586, UPPER_BOT + 224, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])

    # Pre-deployed, grid-wired Sanctuary Dome Projector (OFF by default — toggle ON & test 100-280 px radius lever!)
    dome_wired = sb.add_item(
        "sanctuary_dome_projector",
        -500,
        UPPER_BOT + 64,
        64,
        64,
        scale="0.5",
        depth="0.79",
        tags="mediumitem,defensiveitem,energyshield,aegis_personal_shield,aegis_dome",
        extra_attrs={"aegis_enabled": "false", "aegis_domeradius": "180.0"},
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("Powered", {"PowerConsumption": "0", "MinVoltage": "0.5", "IsActive": "False", "VulnerableToEMP": "True"}),
            ET.Element("CustomInterface", {"ElementStates": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgInteractSelect"}),
        ],
        pins=[("in", "power_in"), ("in", "toggle"), ("in", "set_state")],
        marker_color=(79, 224, 176),
    )
    dome_cell = sb.add_contained_item("batterycell", -484, UPPER_BOT + 40, 14, 24)
    sb.set_contained(dome_wired, [dome_cell], slots=2, auto_fill=False)

    # Hardlight Breach-Seal Projector mounted cleanly right below dorsal outer hull (OFF by default; click [E] locally to engage!)
    breach_seal = sb.add_item(
        "subshield_breachseal",
        -500,
        UPPER_BOT + 212,
        64,
        64,
        scale="0.5",
        depth="0.8",
        tags="shieldgenerator,aegis_sub_shield,aegis_breach_seal",
        extra_attrs={"aegis_enabled": "false"},
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("Controller", {"State": "False", "CanBePicked": "True", "Msg": "ItemMsgBreachSealToggle"}),
            ET.Element("Powered", {"PowerConsumption": "60", "MinVoltage": "0.3", "IsActive": "False", "VulnerableToEMP": "True"}),
        ],
        pins=[
            ("in", "power_in"),
            ("in", "toggle"),
            ("in", "set_state"),
            ("out", "shield_hp_out"),
            ("out", "state_out"),
            ("out", "hit_detected_out"),
            ("out", "overload_out"),
            ("out", "condition_out"),
        ],
        marker_color=(79, 224, 176),
    )

    # Stern Airlock (x = -1200..-944): 3 Stocked Diving Suit Lockers (Baseline + T1 Combat Shield Suit + T2 Abyssal Shield Suit)
    suit_lockers: List[int] = []
    airlock_suit_specs = [
        (-1126, "divingsuit",             1, []),
        (-1068, "aegis_combat_divingsuit", 2, ["batterycell"]),
        (-1010, "aegis_abyss_divingsuit",  3, ["fulguriumbatterycell", "fulguriumbatterycell"]),
    ]
    for sx, suit_id, suit_slots, batt_ids in airlock_suit_specs:
        sl = sb.add_item(
            "divingsuitlocker",
            sx,
            UPPER_BOT + 128,
            50,
            128,
            scale="0.5",
            depth="0.84",
            tags="container,divingsuitcontainer,divingsuitcontainerwindow",
            pins=[("in", "power_in")],
        )
        suit = sb.add_contained_item(suit_id, sx + 10, UPPER_BOT + 64, 73, 60)
        suit_contents = [sb.add_contained_item("oxygentank", sx + 10, UPPER_BOT + 64, 12, 33)]
        for bid in batt_ids:
            suit_contents.append(sb.add_contained_item(bid, sx + 10, UPPER_BOT + 64, 14, 24))
        sb.set_contained(suit, suit_contents, slots=suit_slots, auto_fill=False)
        sb.set_contained(sl, [suit], slots=1, auto_fill=False)
        suit_lockers.append(sl)

    pump_airlock = sb.add_item(
        "smallpump",
        -1192,
        UPPER_BOT + 44,
        66,
        44,
        scale="0.5",
        depth="0.82",
        tags="pump",
        components=[ET.Element("Pump", {"FlowPercentage": "-100", "MaxFlow": "150", "IsOn": "True", "MinVoltage": "0.3", "PowerConsumption": "60", "IsActive": "True"})],
        pins=[("in", "power_in"), ("in", "toggle"), ("in", "set_active"), ("in", "set_speed"), ("in", "set_targetlevel"), ("out", "condition_out")],
    )
    jb_airlock = sb.add_item("junctionbox", -1190, UPPER_BOT + 224, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])
    relay_airlock_aux = sb.add_power_relay(-984, UPPER_BOT + 168, is_on=True)

    # Lit Exterior EVA Retrofit Test Pad label right above stern roof shell (clear of mounted pods)
    sb.add_wall_label("aegis.tutorial.header.evapad", -920, 446, 220, 26, text_scale="0.9", text_color="126,242,255,255")

    # =========================================================================
    # 11. PROPULSION, BALLAST PUMPS & BILGE PUMP (Lower Deck)
    # =========================================================================
    engine = sb.add_item(
        "engine",
        -1188,
        LOWER_BOT + 168,
        329,
        158,
        scale="0.5",
        depth="0.83",
        tags="light,engine",
        components=[
            ET.Element(
                "Engine",
                {
                    "MaxForce": "420",
                    "PropellerPos": "-600,0",
                    "MinVoltage": "0.5",
                    "PowerConsumption": "1200",
                    "IsActive": "True",
                    "AllowInGameEditing": "True",
                    "Msg": "ItemMsgInteractSelect",
                },
            )
        ],
        pins=[("in", "power_in"), ("in", "set_force"), ("out", "condition_out")],
    )

    jb_propulsion = sb.add_item("junctionbox", -842, LOWER_BOT + 150, 55, 88, scale="0.5", depth="0.82", tags="junctionbox,light", pins=[("out", "power"), ("out", "condition_out")])

    pump_bilge = sb.add_item(
        "smallpump",
        -844,
        LOWER_BOT + 44,
        66,
        44,
        scale="0.5",
        depth="0.82",
        tags="pump",
        components=[ET.Element("Pump", {"FlowPercentage": "-100", "MaxFlow": "150", "IsOn": "True", "MinVoltage": "0.3", "PowerConsumption": "60", "IsActive": "True"})],
        pins=[("in", "power_in"), ("in", "toggle"), ("in", "set_active"), ("in", "set_speed"), ("in", "set_targetlevel"), ("out", "condition_out")],
    )

    pump_ballast_aft = sb.add_item(
        "pump",
        -692,
        LOWER_BOT + 96,
        200,
        96,
        scale="0.5",
        depth="0.82",
        tags="pump,ballast",
        components=[ET.Element("Pump", {"MaxFlow": "600", "IsOn": "True", "MinVoltage": "0.3", "PowerConsumption": "300", "IsActive": "True"})],
        pins=[("in", "power_in"), ("in", "toggle"), ("in", "set_active"), ("in", "set_speed"), ("in", "set_targetlevel"), ("out", "condition_out")],
    )

    pump_ballast_bow = sb.add_item(
        "pump",
        940,
        LOWER_BOT + 96,
        200,
        96,
        scale="0.5",
        depth="0.82",
        tags="pump,ballast",
        components=[ET.Element("Pump", {"MaxFlow": "600", "IsOn": "True", "MinVoltage": "0.3", "PowerConsumption": "300", "IsActive": "True"})],
        pins=[("in", "power_in"), ("in", "toggle"), ("in", "set_active"), ("in", "set_speed"), ("in", "set_targetlevel"), ("out", "condition_out")],
    )

    # =========================================================================
    # 12. EXTERIOR HULL HARDPOINTS (Small Bastion, Heavy Bastion, Clamped Retrofit, Coilgun)
    # =========================================================================
    emitter_small = sb.add_item(
        "subshield_emitter_small",
        100,
        460,
        128,
        128,
        scale="0.5",
        depth="0.01",
        tags="shieldemitter,smallshieldemitter,aegis_sub_shield,aegis_directional",
        extra_attrs={"aegis_angle": "90.0", "aegis_mount_center": "90.0", "aegis_mount_sweep": "180.0", "aegis_enabled": "false"},
        components=[ET.Element("Powered", {"PowerConsumption": "450", "MinVoltage": "0.4", "IsActive": "False", "VulnerableToEMP": "True"})],
        pins=[
            ("in", "power_in"),
            ("in", "position_in"),
            ("in", "trigger_in"),
            ("in", "toggle"),
            ("in", "set_state"),
            ("in", "set_angle"),
            ("in", "set_recharge_rate"),
            ("in", "overcharge_in"),
            ("out", "shield_hp_out"),
            ("out", "capacitor_charge_out"),
            ("out", "state_out"),
            ("out", "hit_detected_out"),
            ("out", "impact_angle_out"),
            ("out", "overload_out"),
            ("out", "condition_out"),
        ],
        marker_color=(126, 242, 255),
    )

    emitter_large = sb.add_item(
        "subshield_emitter_large",
        420,
        -326,
        224,
        192,
        scale="0.5",
        depth="0.01",
        rotation="180",
        flipped_y=False,
        tags="shieldemitter,largeshieldemitter,aegis_sub_shield,aegis_directional",
        extra_attrs={"aegis_angle": "270.0", "aegis_mount_center": "270.0", "aegis_mount_sweep": "180.0", "aegis_enabled": "false"},
        components=[ET.Element("Powered", {"PowerConsumption": "750", "MinVoltage": "0.4", "IsActive": "False", "VulnerableToEMP": "True"})],
        pins=[
            ("in", "power_in"),
            ("in", "position_in"),
            ("in", "trigger_in"),
            ("in", "toggle"),
            ("in", "set_state"),
            ("in", "set_angle"),
            ("in", "set_recharge_rate"),
            ("in", "overcharge_in"),
            ("out", "shield_hp_out"),
            ("out", "capacitor_charge_out"),
            ("out", "state_out"),
            ("out", "hit_detected_out"),
            ("out", "impact_angle_out"),
            ("out", "overload_out"),
            ("out", "condition_out"),
        ],
        marker_color=(126, 242, 255),
    )

    retrofit_clamped = sb.add_item(
        "subshield_retrofit_small",
        -500,
        406,
        128,
        48,
        scale="0.5",
        depth="0.01",
        tags="shieldemitter,smallshieldemitter,aegis_sub_shield,aegis_directional,aegis_exterior_mountable",
        allow_swapping=True,
        extra_attrs={"aegis_angle": "90.0", "aegis_mount_center": "90.0", "aegis_mount_sweep": "110.0", "aegis_enabled": "false"},
        components=[
            ET.Element("Holdable", {"Attached": "True", "CanBePicked": "False", "AllowInGameEditing": "True", "Msg": "ItemMsgDetachWrench", "MsgWhenDropped": "ItemMsgPickUpSelect"}),
            ET.Element("Powered", {"PowerConsumption": "500", "MinVoltage": "0.4", "IsActive": "False", "VulnerableToEMP": "True"}),
        ],
        pins=[
            ("in", "power_in"),
            ("in", "toggle"),
            ("in", "set_state"),
            ("in", "set_recharge_rate"),
            ("in", "overcharge_in"),
            ("out", "shield_hp_out"),
            ("out", "capacitor_charge_out"),
            ("out", "state_out"),
            ("out", "hit_detected_out"),
            ("out", "impact_angle_out"),
            ("out", "overload_out"),
            ("out", "condition_out"),
        ],
        marker_color=(126, 242, 255),
    )

    coilgun = sb.add_item(
        "coilgun",
        860,
        458,
        124,
        124,
        scale="0.5",
        depth="0.01",
        tags="turret",
        pins=[("in", "power_in"), ("in", "position_in"), ("in", "trigger_in")],
        marker_color=(245, 198, 92),
    )

    sb.link_items(emitter_small, loader_small, bidirectional=True)
    sb.link_items(emitter_large, loader_large, bidirectional=True)
    sb.link_items(coilgun, coilgun_loader, bidirectional=True)

    # =========================================================================
    # 13. COMPLETE POWER & SIGNAL WIRING (STRICTLY <= 5 WIRES ON EVERY PIN!)
    # =========================================================================
    # JB1 Main (5/5): reactor, jb_propulsion, jb_shields, jb_aux, jb_upper
    sb.add_wire(reactor, "power_out", jb_main, "power", color_id="redwire")
    sb.add_wire(jb_main, "power", jb_propulsion, "power", color_id="redwire")
    sb.add_wire(jb_main, "power", jb_shields, "power", color_id="redwire")
    sb.add_wire(jb_main, "power", jb_aux, "power", color_id="redwire")
    sb.add_wire(jb_main, "power", jb_upper, "power", color_id="redwire")

    # JB2 Propulsion (5/5): jb_main, engine, ballast_aft, ballast_bow, bilge
    sb.add_wire(jb_propulsion, "power", engine, "power_in", color_id="redwire")
    sb.add_wire(jb_propulsion, "power", pump_ballast_aft, "power_in", color_id="redwire")
    sb.add_wire(jb_propulsion, "power", pump_ballast_bow, "power_in", color_id="redwire")
    sb.add_wire(jb_propulsion, "power", pump_bilge, "power_in", color_id="redwire")

    # JB3 Shield Cores & Hardpoints (5/5): jb_main, cap_360, cap_phase, loader_small, loader_large
    sb.add_wire(jb_shields, "power", cap_360, "power_in", color_id="redwire")
    sb.add_wire(cap_360, "power_out", core_360, "power_in", color_id="redwire")

    sb.add_wire(jb_shields, "power", cap_phase, "power_in", color_id="redwire")
    sb.add_wire(cap_phase, "power_out", phase_core, "power_in", color_id="redwire")

    sb.add_wire(jb_shields, "power", loader_small, "power_in", color_id="redwire")
    sb.add_wire(loader_small, "power_out", emitter_small, "power_in", color_id="redwire")

    sb.add_wire(jb_shields, "power", loader_large, "power_in", color_id="redwire")
    sb.add_wire(loader_large, "power_out", emitter_large, "power_in", color_id="redwire")

    # JB4 Aux (5/5): jb_main, oxy_gen, coilgun_cap, relay_lights_upper, relay_lights_lower
    sb.add_wire(jb_aux, "power", oxy_gen, "power_in", color_id="redwire")
    sb.add_wire(jb_aux, "power", coilgun_cap, "power_in", color_id="redwire")
    sb.add_wire(coilgun_cap, "power_out", coilgun, "power_in", color_id="redwire")
    sb.add_wire(jb_aux, "power", relay_lights_upper, "power_in", color_id="orangewire")
    sb.add_wire(jb_aux, "power", relay_lights_lower, "power_in", color_id="orangewire")

    # JB5 Upper Bridge (5/5): jb_main, jb_armory, nav_terminal, sonar_monitor, shield_console
    sb.add_wire(jb_upper, "power", jb_armory, "power", color_id="redwire")
    sb.add_wire(jb_upper, "power", nav_terminal, "power_in", color_id="redwire")
    sb.add_wire(jb_upper, "power", sonar_monitor, "power_in", color_id="redwire")
    sb.add_wire(jb_upper, "power", shield_console, "power_in", color_id="redwire")

    # JB6 Armory (4/5): jb_upper, jb_stern, fabricator, deconstructor
    sb.add_wire(jb_armory, "power", jb_stern, "power", color_id="redwire")
    sb.add_wire(jb_armory, "power", fabricator, "power_in", color_id="redwire")
    sb.add_wire(jb_armory, "power", deconstructor, "power_in", color_id="redwire")

    # JB7 Stern Station 4 (4/5 — 1 OPEN SLOT right below EVA Retrofit Test Pad!): jb_armory, jb_airlock, breach_seal, dome_wired
    sb.add_wire(jb_stern, "power", jb_airlock, "power", color_id="redwire")
    sb.add_wire(jb_stern, "power", breach_seal, "power_in", color_id="redwire")
    sb.add_wire(jb_stern, "power", dome_wired, "power_in", color_id="redwire")

    # JB8 Airlock & Exterior (5/5): jb_stern, retrofit_clamped, dock_port, pump_airlock, relay_airlock_aux
    sb.add_wire(jb_airlock, "power", retrofit_clamped, "power_in", color_id="redwire")
    sb.add_wire(jb_airlock, "power", dock_port, "power", color_id="redwire")
    sb.add_wire(jb_airlock, "power", pump_airlock, "power_in", color_id="redwire")
    sb.add_wire(jb_airlock, "power", relay_airlock_aux, "power_in", color_id="orangewire")

    # Lighting & Suit Locker Relays (strictly 5/5 each!)
    for lid in upper_lamps:
        sb.add_wire(relay_lights_upper, "power_out", lid, "power", color_id="orangewire")
    for lid in lower_lamps:
        sb.add_wire(relay_lights_lower, "power_out", lid, "power", color_id="orangewire")
    for sl in suit_lockers:
        sb.add_wire(relay_airlock_aux, "power_out", sl, "power_in", color_id="redwire")
    sb.add_wire(relay_airlock_aux, "power_out", airlock_lamp, "power", color_id="orangewire")
    sb.add_wire(relay_airlock_aux, "power_out", eva_pad_lamp, "power", color_id="orangewire")

    # Navigation, Docking & Propulsion Signals (Green wires)
    sb.add_wire(nav_terminal, "velocity_x_out", engine, "set_force", color_id="greenwire")
    sb.add_wire(nav_terminal, "velocity_y_out", pump_ballast_aft, "set_targetlevel", color_id="greenwire")
    sb.add_wire(nav_terminal, "velocity_y_out", pump_ballast_bow, "set_targetlevel", color_id="greenwire")
    sb.add_wire(nav_terminal, "toggle_docking", dock_port, "toggle", color_id="greenwire")
    sb.add_wire(dock_port, "state_out", dock_inner_hatch, "set_state", color_id="greenwire")

    # Nav Terminal Custom Shield & Reactor Buttons (Green wires)
    sb.add_wire(nav_terminal, "signal_out1", core_360, "toggle", color_id="greenwire")
    sb.add_wire(nav_terminal, "signal_out2", phase_core, "toggle", color_id="greenwire")
    sb.add_wire(nav_terminal, "signal_out3", reactor, "shutdown", color_id="greenwire")

    # Periscope Steering & Triggers (Blue wires)
    sb.add_wire(periscope_small, "position_out", emitter_small, "position_in", color_id="bluewire")
    sb.add_wire(periscope_small, "trigger_out", emitter_small, "trigger_in", color_id="bluewire")
    sb.add_wire(periscope_large, "position_out", emitter_large, "position_in", color_id="bluewire")
    sb.add_wire(periscope_large, "trigger_out", emitter_large, "trigger_in", color_id="bluewire")
    sb.add_wire(periscope_coilgun, "position_out", coilgun, "position_in", color_id="bluewire")
    sb.add_wire(periscope_coilgun, "trigger_out", coilgun, "trigger_in", color_id="bluewire")

    # Bridge Console <-> Shield Cores Control & Telemetry (Blue wires)
    sb.add_wire(shield_console, "set_state_out", core_360, "set_state", color_id="bluewire")
    sb.add_wire(shield_console, "focus_mode_out", core_360, "focus_mode_in", color_id="bluewire")
    sb.add_wire(shield_console, "overcharge_out", core_360, "overcharge_in", color_id="bluewire")
    sb.add_wire(shield_console, "angle_out", core_360, "set_angle", color_id="bluewire")
    sb.add_wire(core_360, "shield_hp_out", shield_console, "shield_hp_in", color_id="bluewire")
    sb.add_wire(core_360, "hit_detected_out", shield_console, "hit_detected_in", color_id="bluewire")

    # Live Telemetry TextDisplays (Blue wires)
    sb.add_wire(core_360, "shield_hp_out", bridge_hp_display, "set_text", color_id="bluewire")
    sb.add_wire(core_360, "capacitor_charge_out", eng_cap_display, "set_text", color_id="bluewire")
    sb.add_wire(core_360, "overload_out", eng_overload_display, "set_text", color_id="bluewire")

    # OFF-by-default "Auto-Track Demo" Circuit (Green wires)
    sb.add_wire(autotrack_lever, "signal_out", autotrack_relay, "set_state", color_id="greenwire")
    sb.add_wire(core_360, "impact_angle_out", autotrack_relay, "signal_in1", color_id="greenwire")
    sb.add_wire(autotrack_relay, "signal_out1", core_360, "set_angle", color_id="greenwire")

    # =========================================================================
    # 14. SPAWN POINTS & SYMMETRIC WAYPOINT GRAPH (Interior + Exterior Swim Loop)
    # =========================================================================
    uy = UPPER_BOT + WAYPOINT_H  # +133
    ly = LOWER_BOT + WAYPOINT_H  # -155

    # Human & Cargo Spawn Points
    sb.add_waypoint(720, uy, spawn="Human", job="captain", idcardtags="id_captain")
    sb.add_waypoint(320, ly, spawn="Human", job="engineer", idcardtags="id_engineer")
    sb.add_waypoint(-60, uy, spawn="Human", job="securityofficer", idcardtags="id_security")
    sb.add_waypoint(-600, uy, spawn="Human", job="mechanic", idcardtags="id_mechanic")
    sb.add_waypoint(160, uy, spawn="Human", job="medicaldoctor", idcardtags="id_medic")
    sb.add_waypoint(540, uy, spawn="Human")
    sb.add_waypoint(-540, uy, spawn="Cargo")

    # Upper deck path waypoints (left -> right)
    wp_ext_airlock = sb.add_waypoint(-1204, uy, gap_id=gap_ext_airlock)
    wp_airlock_dock = sb.add_waypoint(-1072, uy, ladder_id=lad_dock)
    wp_d_air_st4 = sb.add_waypoint(-944, uy, gap_id=gap_airlock_st4)
    wp_st4_lad = sb.add_waypoint(-848, uy, ladder_id=lad_stern)
    wp_st4_mid = sb.add_waypoint(-600, uy)
    wp_d_st4_st3 = sb.add_waypoint(-400, uy, gap_id=gap_st4_st3)
    wp_st3_w = sb.add_waypoint(-220, uy)
    wp_st3_lad = sb.add_waypoint(0, uy, ladder_id=lad_mid)
    wp_st3_e = sb.add_waypoint(220, uy)
    wp_d_st3_st1 = sb.add_waypoint(432, uy, gap_id=gap_st3_st1)
    wp_st1_w = sb.add_waypoint(600, uy)
    wp_st1_lad = sb.add_waypoint(808, uy, ladder_id=lad_bow)
    wp_st1_e = sb.add_waypoint(1040, uy)

    upper_chain = [
        wp_ext_airlock, wp_airlock_dock, wp_d_air_st4, wp_st4_lad, wp_st4_mid,
        wp_d_st4_st3, wp_st3_w, wp_st3_lad, wp_st3_e, wp_d_st3_st1,
        wp_st1_w, wp_st1_lad, wp_st1_e,
    ]
    for a, b in zip(upper_chain, upper_chain[1:]):
        sb.link_waypoints(a, b)

    # Lower deck path waypoints (left -> right)
    wp_eng_w = sb.add_waypoint(-1020, ly)
    wp_eng_lad = sb.add_waypoint(-848, ly, ladder_id=lad_stern)
    wp_d_eng_b1 = sb.add_waypoint(-752, ly, gap_id=gap_eng_bal1)
    wp_b1_mid = sb.add_waypoint(-592, ly)
    wp_d_b1_st2 = sb.add_waypoint(-432, ly, gap_id=gap_bal1_st2)
    wp_st2_w = sb.add_waypoint(-220, ly)
    wp_st2_lad = sb.add_waypoint(0, ly, ladder_id=lad_mid)
    wp_st2_m = sb.add_waypoint(150, ly)
    wp_st2_c = sb.add_waypoint(300, ly)
    wp_st2_e = sb.add_waypoint(560, ly)
    wp_st2_lad_bow = sb.add_waypoint(808, ly, ladder_id=lad_bow)
    wp_d_st2_b2 = sb.add_waypoint(880, ly, gap_id=gap_st2_bal2)
    wp_b2_mid = sb.add_waypoint(1040, ly)

    lower_chain = [
        wp_eng_w, wp_eng_lad, wp_d_eng_b1, wp_b1_mid, wp_d_b1_st2,
        wp_st2_w, wp_st2_lad, wp_st2_m, wp_st2_c, wp_st2_e, wp_st2_lad_bow,
        wp_d_st2_b2, wp_b2_mid,
    ]
    for a, b in zip(lower_chain, lower_chain[1:]):
        sb.link_waypoints(a, b)

    # Vertical hatch connections (Upper <-> Hatch Gap <-> Lower)
    wp_h_stern = sb.add_waypoint(-848, LOWER_TOP - 8, gap_id=gap_hatch_stern, ladder_id=lad_stern)
    sb.link_waypoints(wp_st4_lad, wp_h_stern)
    sb.link_waypoints(wp_h_stern, wp_eng_lad)

    wp_h_mid = sb.add_waypoint(0, LOWER_TOP - 8, gap_id=gap_hatch_mid, ladder_id=lad_mid)
    sb.link_waypoints(wp_st3_lad, wp_h_mid)
    sb.link_waypoints(wp_h_mid, wp_st2_lad)

    wp_h_bow = sb.add_waypoint(808, LOWER_TOP - 8, gap_id=gap_hatch_bow, ladder_id=lad_bow)
    sb.link_waypoints(wp_st1_lad, wp_h_bow)
    sb.link_waypoints(wp_h_bow, wp_st2_lad_bow)

    # Docking hatch vertical connection above Airlock
    wp_dock_gap = sb.add_waypoint(-1072, UPPER_TOP + 4, gap_id=gap_dock, ladder_id=lad_dock)
    wp_dock_top = sb.add_waypoint(-1072, 420, ladder_id=lad_dock)
    sb.link_waypoints(wp_airlock_dock, wp_dock_gap)
    sb.link_waypoints(wp_dock_gap, wp_dock_top)

    # Exterior perimeter swim loop (~154-240 px segments, clearing stern propeller and ventral emitter)
    wp_ext_airlock_out = sb.add_waypoint(-1400, uy)
    wp_ext_dock_top = sb.add_waypoint(-1072, 480)
    ext_ring = [
        wp_ext_airlock_out,
        sb.add_waypoint(-1400, 310),
        sb.add_waypoint(-1400, 480),
        sb.add_waypoint(-1236, 480),
        wp_ext_dock_top,
        sb.add_waypoint(-850, 505),
        sb.add_waypoint(-620, 520),
        sb.add_waypoint(-380, 520),
        sb.add_waypoint(-140, 520),
        sb.add_waypoint(100, 520),
        sb.add_waypoint(340, 520),
        sb.add_waypoint(580, 520),
        sb.add_waypoint(820, 520),
        sb.add_waypoint(1060, 520),
        sb.add_waypoint(1240, 505),
        sb.add_waypoint(1400, 480),
        sb.add_waypoint(1400, 240),
        sb.add_waypoint(1400, 0),
        sb.add_waypoint(1400, -240),
        sb.add_waypoint(1400, -480),
        sb.add_waypoint(1200, -525),
        sb.add_waypoint(960, -540),
        sb.add_waypoint(720, -540),
        sb.add_waypoint(480, -540),
        sb.add_waypoint(240, -540),
        sb.add_waypoint(0, -540),
        sb.add_waypoint(-240, -540),
        sb.add_waypoint(-480, -540),
        sb.add_waypoint(-720, -540),
        sb.add_waypoint(-960, -540),
        sb.add_waypoint(-1180, -520),
        sb.add_waypoint(-1400, -480),
        sb.add_waypoint(-1400, -280),
        sb.add_waypoint(-1400, -80),
    ]
    sb.link_waypoints(wp_ext_airlock, wp_ext_airlock_out)
    sb.link_waypoints(wp_dock_top, wp_ext_dock_top)
    for i in range(len(ext_ring)):
        sb.link_waypoints(ext_ring[i], ext_ring[(i + 1) % len(ext_ring)])

    desc = (
        "AEV-01 Aegis Proving Ground — Official Tutorial & Testing Vessel for Aegis Energy Shields. "
        "Features 4 guided interactive stations covering all 19 base mod items: Bridge Shield Console & Periscopes "
        "(Station 1), Capacitor-Buffered Aegis-360 Base & Aegis-720 Heavy Shield Cores + Auto-Track Demo (Station 2), Personal Shields Armory "
        "(Station 3), and Breach-Seal, Wired Sanctuary Dome & EVA Exterior Retrofit Airlock (Station 4)."
    )
    xml_bytes = sb.build_xml(name="AEV-01 Aegis Proving Ground", description=desc)

    stats = {
        "structures": len(sb.structures),
        "hulls": len(sb.hulls),
        "gaps": len(sb.gaps),
        "waypoints": len(sb.waypoints),
        "items": len(sb.items),
        "total_vol": total_vol,
        "ballast_vol": ballast_vol,
        "neutral_ballast": neutral_ballast,
    }
    return xml_bytes, stats


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    out_path = Path(sys.argv[1]) if len(sys.argv) > 1 else (repo_root / "mod" / "Content" / "Submarines" / "AegisProvingGround.sub")
    out_path.parent.mkdir(parents=True, exist_ok=True)

    xml_bytes, stats = build_aegis_proving_ground()
    with open(out_path, "wb") as raw_f:
        with gzip.GzipFile(filename="AegisProvingGround.sub", mode="wb", fileobj=raw_f, compresslevel=6, mtime=0) as gz:
            gz.write(xml_bytes)

    gz_size = out_path.stat().st_size
    print(
        f"Built {out_path} ({gz_size:,} B gzipped, {len(xml_bytes):,} B XML) — "
        f"Structures={stats['structures']} Hulls={stats['hulls']} Gaps={stats['gaps']} "
        f"WayPoints={stats['waypoints']} Items={stats['items']} "
        f"Ballast={stats['ballast_vol']/stats['total_vol']*100:.2f}% (Neutral={stats['neutral_ballast']:.4f})"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

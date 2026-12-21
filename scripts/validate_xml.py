#!/usr/bin/env python3
"""
Aegis Energy Shields — Comprehensive XML & Cross-Reference Validator (Python 3.13 stdlib).

Usage:
    python3 scripts/validate_xml.py mod/
"""

from __future__ import annotations

import os
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

FORBIDDEN_CUSTOM_COMPONENTS = {
    "PersonalEnergyShieldComponent",
    "SubmarineShieldComponent",
    "DeployableBarrierComponent",
    "BreachSealComponent",
}

REQUIRED_SETTING_KEYS = {
    "aegis.setting.personalshieldhpscale.name",
    "aegis.setting.personalshieldhpscale.tooltip",
    "aegis.setting.subshieldhpscale.name",
    "aegis.setting.subshieldhpscale.tooltip",
    "aegis.setting.subshieldpowerscale.name",
    "aegis.setting.subshieldpowerscale.tooltip",
    "aegis.setting.empdamagemultiplier.name",
    "aegis.setting.empdamagemultiplier.tooltip",
    "aegis.setting.outerenvelopepaddingpx.name",
    "aegis.setting.outerenvelopepaddingpx.tooltip",
    "aegis.setting.crushdepthbuffermeters.name",
    "aegis.setting.crushdepthbuffermeters.tooltip",
    "aegis.setting.allowdouble360stacking.name",
    "aegis.setting.allowdouble360stacking.tooltip",
    "aegis.setting.showsonaroverlay.name",
    "aegis.setting.showsonaroverlay.tooltip",
}

EXPECTED_PLUGIN_ASSEMBLIES = [
    ("%ModDir%/bin/Client/Mac/AegisEnergyShieldsClient.dll", "Mac", "Client"),
    ("%ModDir%/bin/Client/Windows/AegisEnergyShieldsClient.dll", "Windows", "Client"),
    ("%ModDir%/bin/Client/Linux/AegisEnergyShieldsClient.dll", "Linux", "Client"),
    ("%ModDir%/bin/Server/AegisEnergyShieldsServer.dll", "Any", "Server"),
]

FORBIDDEN_STEALTH_SILENT_TOKENS = (
    "phase_mode_in",
    "phase_mode_out",
    "supportsPhaseMode",
    "supportsSilentMode",
    "phaseStealthIdlePowerKw",
    "phaseStealthKineticHpScale",
    "phaseStealthNoiseReduction",
    "shield.phasemode",
    "shield.console.phasestealth",
    "shield.silentmode",
    "shield.ui.phasestealth",
    "shield.ui.mode.stealth",
    "shield.tooltip.phasestealth",
    "shield.ui.silent",
    "shield.tooltip.silentmode",
)

REQUIRED_UI_TELEMETRY_KEYS = {
    "shield.ui.status",
    "shield.ui.mode",
    "shield.ui.status.off",
    "shield.ui.status.online",
    "shield.ui.status.recharging",
    "shield.ui.status.overcharged",
    "shield.ui.status.lowvoltage",
    "shield.ui.status.collapsed",
    "shield.ui.status.empdisrupted",
    "shield.ui.status.armed",
    "shield.ui.status.sealing",
    "shield.ui.status.interference",
    "shield.ui.status.nobattery",
    "shield.ui.status.anchored",
    "shield.ui.nobattery",
    "shield.ui.integrity",
    "shield.ui.powerload",
    "shield.ui.powersource",
    "shield.ui.voltage",
    "shield.ui.capacitor",
    "shield.ui.directgrid",
    "shield.ui.bearing",
    "shield.ui.overcharge",
    "shield.ui.mode.360",
    "shield.ui.focusmode",
    "shield.ui.steerable",
    "shield.ui.fixedlock",
    "shield.ui.fixedbarrier",
    "shield.ui.clickdragaim",
    "shield.ui.crushready",
    "shield.ui.crush360only",
    "shield.ui.discharge",
    "shield.ui.phasecharge",
    "shield.ui.fleet",
    "shield.ui.fleetsummary",
    "shield.ui.nosubshields",
    "shield.ui.cell",
    "shield.ui.domecoverage",
    "shield.ui.domeradius",
    "shield.ui.domepower",
    "shield.ui.breaches",
    "shield.ui.empresist",
    "shield.ui.radius",
    "shield.ui.holdrmb",
    "shield.ui.holdrmb.anchor",
    "shield.ui.pressure.seal",
    "shield.ui.pressure.hull",
    "shield.tooltip.domeradius",
    "shield.ui.target.allgrid",
    "shield.ui.target.allgridfmt",
    "shield.ui.target.none",
    "shield.ui.target.tooltip",
    "shield.ui.emp",
    "shield.ui.crush",
    "shield.ui.upgrades.header",
    "shield.ui.upgrades.none",
    "weaponslotformat.shieldcore",
    "weaponslotformat.shieldretrofit",
    "itemmsgbreachsealtoggle",
    "shield.periscope.hint",
    "shield.periscope.stop",
    "shield.periscope.directgrid",
    "shield.periscope.capacitor",
}

EXPECTED_UPGRADE_CATEGORIES = {
    "shieldgenerators",
    "shieldcapacitors",
}

EXPECTED_UPGRADE_MODULES = {
    "aegis_shield_capacity",
    "aegis_shield_efficiency",
    "aegis_shield_recharge",
    "aegis_shield_reboot",
    "aegis_shield_hardening",
    "aegis_capacitor_overhaul",
}

EXPECTED_SWAPPABLE_SHIELDS = {
    "subshield_core_360": "shieldcore",
    "subshield_phase_emp": "shieldcore",
    "subshield_retrofit_small": "shieldretrofit",
    "subshield_retrofit_large": "shieldretrofit",
    "subshield_emitter_small": "basicturret",
    "subshield_emitter_large": "largeturret",
}

HARDWARE_ONLY_SUB_SHIELDS = {
    "subshield_core_360",
    "subshield_phase_emp",
    "subshield_emitter_small",
    "subshield_emitter_large",
    "subshield_retrofit_small",
    "subshield_retrofit_large",
    "subshield_breachseal",
}

REQUIRED_TUTORIAL_KEYS = {
    "aegis.tutorial.header.1",
    "aegis.tutorial.header.2",
    "aegis.tutorial.header.3",
    "aegis.tutorial.header.4",
    "aegis.tutorial.header.autotrack",
    "aegis.tutorial.header.evapad",
    "aegis.tutorial.station1",
    "aegis.tutorial.station2",
    "aegis.tutorial.station3",
    "aegis.tutorial.station4",
    "aegis.nav.toggle360",
    "aegis.nav.togglephase",
}

def resolve_baro_paths() -> tuple[Path, Path]:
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


def case_sensitive_exists(base: Path, rel_path: str) -> bool:
    """Verify a relative path exists with exact case on case-insensitive macOS APFS."""
    current = base
    parts = [p for p in rel_path.replace("\\", "/").split("/") if p]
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


def main() -> int:
    if len(sys.argv) < 2:
        print("Usage: python3 scripts/validate_xml.py <mod_dir>", file=sys.stderr)
        return 2

    mod_dir = Path(sys.argv[1]).resolve()
    if not mod_dir.is_dir():
        print(f"ERROR: Mod directory not found: {mod_dir}", file=sys.stderr)
        return 2

    errors: list[str] = []
    warnings: list[str] = []

    def err(msg: str) -> None:
        errors.append(msg)

    def warn(msg: str) -> None:
        warnings.append(msg)

    # 1. Check publishing hygiene (no stray sprite_manifest.json inside mod/) & parse all XML files
    for stray_manifest in sorted(mod_dir.rglob("sprite_manifest.json")):
        err(
            f"Publishing hygiene regression: stray build manifest inside mod/: "
            f"{stray_manifest.relative_to(mod_dir)} (must live outside mod/, e.g. art_raw/sprite_manifest.json)"
        )

    xml_files = sorted(mod_dir.rglob("*.xml"))
    if not xml_files:
        err(f"No XML files found under {mod_dir}")
        for e in errors:
            print(f"  [ERROR] {e}", file=sys.stderr)
        return 1

    parsed: dict[Path, ET.Element] = {}
    for xf in xml_files:
        try:
            tree = ET.parse(xf)
            parsed[xf] = tree.getroot()
        except ET.ParseError as exc:
            err(f"XML parse error in {xf.relative_to(mod_dir)}: {exc}")

    # 2. Check filelist.xml
    filelist_path = mod_dir / "filelist.xml"
    if filelist_path not in parsed:
        err("Missing or invalid mod/filelist.xml")
    else:
        fl_root = parsed[filelist_path]
        if fl_root.tag.lower() != "contentpackage":
            err(f"filelist.xml root tag must be <contentpackage>, got <{fl_root.tag}>")
        fl_attrs_ci = {k.lower(): v for k, v in fl_root.attrib.items()}
        if "accentcolor" in fl_attrs_ci and "steamappid" not in fl_attrs_ci:
            err(
                "Dead attribute regression in filelist.xml: non-DLC <contentpackage> must not set "
                "ignored 'accentcolor' attribute"
            )

        deps = {d.attrib.get("identifier", "").lower(): d.attrib for d in fl_root.findall("Dependency")}
        for dep_el in fl_root.findall("Dependency"):
            dep_id = dep_el.attrib.get("identifier", "").lower()
            dep_ids = dep_el.attrib.get("ids", "")
            dep_names = dep_el.attrib.get("names", "")
            if dep_id == "luacs" or "2559634234" in dep_ids or "luacs" in dep_names.lower():
                err(
                    "v2.0 native plugin regression: filelist.xml must NOT depend on LuaCsForBarotrauma (2559634234)"
                )

        if "homeandharbor" not in deps:
            err("filelist.xml missing <Dependency identifier='homeandharbor' ... />")
        else:
            d = deps["homeandharbor"]
            if (
                d.get("steamappids") != "3714450"
                or d.get("isoptional", "").lower() != "true"
                or d.get("order") != "Above"
            ):
                err(
                    f"filelist.xml homeandharbor dependency must have steamappids='3714450' "
                    f"isoptional='true' order='Above', got {d}"
                )

        plugin_entries = [p.attrib.get("file", "") for p in fl_root.findall("PluginInfo")]
        if "%ModDir%/Content/PluginInfo.xml" not in plugin_entries:
            err("filelist.xml missing <PluginInfo file='%ModDir%/Content/PluginInfo.xml' /> under Base Content")

        # Check conditionals & FileGroups
        saw_neq_hh = False
        saw_eq_hh = False
        dlc_content_types: list[str] = []
        for elem in fl_root.iter():
            file_attr = elem.attrib.get("file")
            if file_attr:
                if not file_attr.startswith("%ModDir%/"):
                    err(f"filelist.xml path should start with %ModDir%/: {file_attr}")
                else:
                    rel = file_attr[len("%ModDir%/") :]
                    if not case_sensitive_exists(mod_dir, rel):
                        err(f"filelist.xml references missing (or wrong-case) file: {file_attr}")

            if elem.tag == "Conditional":
                dep_cond = elem.attrib.get("dependencies", "")
                if "!homeandharbor" in dep_cond:
                    err("FORBIDDEN conditional syntax '!homeandharbor' — must use 'neq homeandharbor'")
                if dep_cond == "neq homeandharbor":
                    saw_neq_hh = True
                elif dep_cond == "homeandharbor":
                    saw_eq_hh = True

        for fg in fl_root.findall("FileGroup"):
            cond = fg.find("Conditional")
            if cond is not None and cond.attrib.get("dependencies") == "homeandharbor":
                for child in fg:
                    if child.tag != "Conditional":
                        dlc_content_types.append(child.tag)

        if not saw_neq_hh:
            err("filelist.xml missing standalone <FileGroup> with <Conditional dependencies='neq homeandharbor' />")
        if not saw_eq_hh:
            err("filelist.xml missing DLC <FileGroup> with <Conditional dependencies='homeandharbor' />")
        sub_entries = [
            s.attrib.get("file", "") for s in fl_root.findall("Submarine")
        ]
        if "%ModDir%/Content/Submarines/AegisProvingGround.sub" not in sub_entries:
            err("filelist.xml missing <Submarine file='%ModDir%/Content/Submarines/AegisProvingGround.sub' /> under Base Content")
        expected_dlc_types = {"Technology", "TechnologyRecipeUnlock", "OutpostSwappableInfo", "Item"}
        if set(dlc_content_types) != expected_dlc_types or len(dlc_content_types) != 4:
            err(
                f"DLC <FileGroup> must load 4 separate ContentFile XMLs {sorted(expected_dlc_types)}, "
                f"got {dlc_content_types}"
            )

    # 3. Ensure legacy LuaCs files/dirs are completely removed from mod/
    for legacy_rel in ("ModConfig.xml", "Config/SettingsShared.xml", "Config", "CSharp"):
        if (mod_dir / legacy_rel).exists():
            err(
                f"v2.0 native plugin regression: legacy LuaCs artifact still present inside mod/: {legacy_rel}"
            )

    # 4. Check Content/PluginInfo.xml & compiled native plugin DLLs
    plugininfo_path = mod_dir / "Content/PluginInfo.xml"
    if plugininfo_path not in parsed:
        err("Missing or invalid mod/Content/PluginInfo.xml")
    else:
        pi_root = parsed[plugininfo_path]
        if pi_root.tag != "PluginInfo":
            err(f"PluginInfo.xml root tag must be <PluginInfo>, got <{pi_root.tag}>")
        nsm = pi_root.attrib.get("notsyncedinmultiplayer", "").lower()
        if nsm != "false":
            err(
                f"PluginInfo.xml must set notsyncedinmultiplayer='false' for MP hash parity, got '{nsm}'"
            )

        found_assemblies: set[tuple[str, str, str]] = set()
        for mai in pi_root.findall("MainAssemblyInfo"):
            apath = mai.attrib.get("assemblypath", "")
            plats = mai.attrib.get("platforms", "")
            targs = mai.attrib.get("targets", "")
            found_assemblies.add((apath, plats, targs))
            if not apath.startswith("%ModDir%/"):
                err(f"PluginInfo.xml assemblypath must start with %ModDir%/: {apath}")
            else:
                rel_dll = apath[len("%ModDir%/") :]
                if not case_sensitive_exists(mod_dir, rel_dll):
                    err(f"PluginInfo.xml references missing compiled plugin DLL: {apath}")

        for expected_tuple in EXPECTED_PLUGIN_ASSEMBLIES:
            if expected_tuple not in found_assemblies:
                err(
                    f"PluginInfo.xml missing <MainAssemblyInfo assemblypath='{expected_tuple[0]}' "
                    f"platforms='{expected_tuple[1]}' targets='{expected_tuple[2]}' />"
                )

    # 5. Collect English.xml text keys
    english_path = mod_dir / "Content/Texts/English.xml"
    text_keys: set[str] = set()
    text_values: dict[str, str] = {}
    if english_path not in parsed:
        err("Missing or invalid mod/Content/Texts/English.xml")
    else:
        for child in parsed[english_path]:
            key_lower = child.tag.lower()
            text_keys.add(key_lower)
            text_values[key_lower] = (child.text or "").strip()

    # 6. Scan all Content XMLs for forbidden custom ItemComponents & collect entity IDs
    item_ids: set[str] = set()
    swappable_item_ids: set[str] = set()
    recipe_required_item_ids: set[str] = set()
    affliction_ids: set[str] = set()
    upgrade_cat_ids: set[str] = set()
    upgrade_mod_ids: set[str] = set()
    tech_ids: set[str] = set()
    custom_interface_keys: set[str] = set()
    connection_keys: set[str] = set()

    item_files = [
        mod_dir / "Content/Items/PersonalShields.xml",
        mod_dir / "Content/Items/SubmarineShields.xml",
        mod_dir / "Content/Items/ShieldRetrofitKits.xml",
        mod_dir / "Content/DLC_HomeAndHarbor/ShieldCatalogBlueprints.xml",
    ]

    for xf, root in parsed.items():
        rel_str = str(xf.relative_to(mod_dir))
        for elem in root.iter():
            if elem.tag in FORBIDDEN_CUSTOM_COMPONENTS:
                err(f"FORBIDDEN custom XML component <{elem.tag}> found in {rel_str}")

            # Verify %ModDir% texture references
            tex = elem.attrib.get("texture")
            if tex and tex.startswith("%ModDir%/"):
                tex_rel = tex[len("%ModDir%/") :]
                if not case_sensitive_exists(mod_dir, tex_rel):
                    err(f"Missing texture referenced in {rel_str}: {tex}")

            # Collect CustomInterface text keys
            if elem.tag in ("TickBox", "Button") and "text" in elem.attrib:
                tkey = elem.attrib["text"]
                if tkey.startswith("shield."):
                    custom_interface_keys.add(tkey.lower())

            # Collect custom ConnectionPanel displayname keys
            if elem.tag in ("input", "output") and "displayname" in elem.attrib:
                dkey = elem.attrib["displayname"]
                if dkey.startswith("connection.shield"):
                    connection_keys.add(dkey.lower())

            # Performance check: type="InWater" StatusEffect must specify explicit interval > 0
            if elem.tag == "StatusEffect":
                se_attrs_ci = {k.lower(): v for k, v in elem.attrib.items()}
                if se_attrs_ci.get("type", "").lower() == "inwater":
                    raw_interval = se_attrs_ci.get("interval", "")
                    try:
                        interval_val = float(raw_interval)
                    except ValueError:
                        interval_val = 0.0
                    if interval_val <= 0.0:
                        err(
                            f"Performance regression in {rel_str}: <StatusEffect type='InWater'> must set "
                            "explicit interval > 0 (e.g. interval='1' disabledeltatime='true')"
                        )

        # Regression checks for Bug 1A (CustomInterface visibility), Bug 1D (Holdable MsgWhenDropped),
        # and Bug 2A/2B (PowerContainer attribute order, linear charging, efficiency, starting charge)
        for item_el in root.findall("Item"):
            iid = item_el.attrib.get("identifier", "<unnamed>")
            for ci in item_el.findall("CustomInterface"):
                tickboxes = ci.findall("TickBox")
                buttons = ci.findall("Button")
                for tb in tickboxes:
                    tb_text = tb.attrib.get("text", "<unnamed>")
                    has_se = tb.find("StatusEffect") is not None
                    has_prop = bool(tb.attrib.get("propertyname") or tb.attrib.get("PropertyName"))
                    if not has_se and not has_prop:
                        err(
                            f"Bug 1A regression in {rel_str} ({iid}): <TickBox text='{tb_text}'> "
                            "must contain a <StatusEffect> (or propertyname) or Barotrauma hides GuiFrame in-game"
                        )
                    csig = tb.attrib.get("ContinuousSignal", tb.attrib.get("continuoussignal"))
                    if csig is None or csig.lower() != "false":
                        err(
                            f"Bug 1A regression in {rel_str} ({iid}): <TickBox text='{tb_text}'> "
                            "must set ContinuousSignal='false'"
                        )
                for btn in buttons:
                    btn_text = btn.attrib.get("text", "<unnamed>")
                    has_se = btn.find("StatusEffect") is not None
                    has_prop = bool(btn.attrib.get("propertyname") or btn.attrib.get("PropertyName"))
                    if not has_se and not has_prop:
                        err(
                            f"Bug 1A regression in {rel_str} ({iid}): <Button text='{btn_text}'> "
                            "must contain a <StatusEffect> (or propertyname) or Barotrauma hides GuiFrame in-game"
                        )
                estates_raw = ci.attrib.get("ElementStates", ci.attrib.get("elementstates"))
                if tickboxes:
                    if not estates_raw:
                        err(
                            f"Bug 1C regression in {rel_str} ({iid}): <CustomInterface> with "
                            f"{len(tickboxes)} <TickBox>(es) must define ElementStates"
                        )
                    else:
                        states = [s.strip().lower() for s in estates_raw.split(",") if s.strip()]
                        if len(states) != len(tickboxes) or any(s not in ("true", "false") for s in states):
                            err(
                                f"Bug 1C regression in {rel_str} ({iid}): ElementStates='{estates_raw}' "
                                f"must have exactly {len(tickboxes)} boolean(s) matching <TickBox> count"
                            )

            for fab in item_el.findall("Fabricate"):
                req_items = fab.findall("RequiredItem")
                if len(req_items) > 5:
                    err(
                        f"Fabricator slot regression in {rel_str} ({iid}): <Fabricate> has {len(req_items)} "
                        "<RequiredItem> entries (vanilla Fabricator input inventory holds max 5 slots)"
                    )

            for hold in item_el.findall("Holdable"):
                attrs_ci = {k.lower(): v for k, v in hold.attrib.items()}
                if attrs_ci.get("attachable", "").lower() == "true":
                    if not attrs_ci.get("msgwhendropped"):
                        err(
                            f"Bug 1D regression in {rel_str} ({iid}): <Holdable attachable='true'> "
                            "must set MsgWhenDropped='ItemMsgPickUpSelect'"
                        )

            for pc in item_el.findall("PowerContainer"):
                attr_keys_lower = [k.lower() for k in pc.attrib.keys()]
                attrs_ci = {k.lower(): v for k, v in pc.attrib.items()}
                if "rechargespeed" in attr_keys_lower and "maxrechargespeed" in attr_keys_lower:
                    if attr_keys_lower.index("rechargespeed") < attr_keys_lower.index("maxrechargespeed"):
                        err(
                            f"Bug 2A regression in {rel_str} ({iid}): <PowerContainer> places "
                            "'rechargespeed' BEFORE 'maxrechargespeed' (Barotrauma clamps RechargeSpeed to 10 kW!)"
                        )
                if "charge" in attr_keys_lower and "capacity" in attr_keys_lower:
                    if attr_keys_lower.index("charge") < attr_keys_lower.index("capacity"):
                        err(
                            f"Bug 2A regression in {rel_str} ({iid}): <PowerContainer> places "
                            "'charge' BEFORE 'capacity'"
                        )
                if attrs_ci.get("exponentialrechargespeed", "false").lower() == "true":
                    err(
                        f"Bug 2B regression in {rel_str} ({iid}): <PowerContainer> must NOT set "
                        "exponentialrechargespeed='true'"
                    )
                if "rechargeadjustspeed" in attrs_ci:
                    err(
                        f"Dead attribute regression in {rel_str} ({iid}): <PowerContainer> attribute "
                        "'rechargeadjustspeed' does not exist in Barotrauma v1.15"
                    )
                try:
                    cap = float(attrs_ci["capacity"]) if "capacity" in attrs_ci else None
                    chg = float(attrs_ci["charge"]) if "charge" in attrs_ci else None
                    rspd = float(attrs_ci["rechargespeed"]) if "rechargespeed" in attrs_ci else None
                    mrspd = float(attrs_ci["maxrechargespeed"]) if "maxrechargespeed" in attrs_ci else None
                    eff = float(attrs_ci["efficiency"]) if "efficiency" in attrs_ci else None
                except ValueError as exc:
                    err(f"Invalid numeric PowerContainer attribute in {rel_str} ({iid}): {exc}")
                    cap = chg = rspd = mrspd = eff = None

                if cap is not None and chg is not None and chg >= cap:
                    err(
                        f"Bug 2B regression in {rel_str} ({iid}): <PowerContainer> charge ({chg}) "
                        f">= capacity ({cap}); must start partially discharged so charging is active"
                    )
                if rspd is not None and rspd <= 0:
                    err(f"Bug 2B regression in {rel_str} ({iid}): <PowerContainer> rechargespeed ({rspd}) <= 0")
                if rspd is not None and mrspd is not None and rspd > mrspd:
                    err(
                        f"Bug 2B regression in {rel_str} ({iid}): <PowerContainer> rechargespeed ({rspd}) "
                        f"> maxrechargespeed ({mrspd})"
                    )
                if eff is None or eff < 0.70:
                    err(
                        f"Bug 2B regression in {rel_str} ({iid}): <PowerContainer> efficiency ({eff}) "
                        "must be >= 0.70"
                    )

    for ipath in item_files:
        if ipath not in parsed:
            err(f"Missing item XML file: {ipath.relative_to(mod_dir)}")
            continue
        root = parsed[ipath]
        for item in root.findall("Item"):
            iid = item.attrib.get("identifier", "")
            if not iid:
                err(f"<Item> without identifier in {ipath.name}")
                continue
            if iid in item_ids:
                err(f"Duplicate item identifier '{iid}' in {ipath.name}")
            item_ids.add(iid)
            if item.find("SwappableItem") is not None:
                swappable_item_ids.add(iid)
            fab = item.find("Fabricate")
            if fab is not None and fab.attrib.get("requiresrecipe", "").lower() == "true":
                recipe_required_item_ids.add(iid)

            # Focus Mode ConnectionPanel pin regression checks
            if iid in ("subshield_core_360", "subshield_phase_emp", "subshield_console"):
                cp = item.find("ConnectionPanel")
                if cp is None:
                    err(f"{ipath.name} ({iid}) missing <ConnectionPanel>")
                else:
                    in_pins = {p.attrib.get("name", "") for p in cp.findall("input")}
                    out_pins = {p.attrib.get("name", "") for p in cp.findall("output")}
                    if iid in ("subshield_core_360", "subshield_phase_emp"):
                        for req_in in ("focus_mode_in", "set_angle"):
                            if req_in not in in_pins:
                                err(f"Focus Mode regression in {ipath.name} ({iid}): missing <input name='{req_in}' />")
                        if "focus_mode_out" not in out_pins:
                            err(f"Focus Mode regression in {ipath.name} ({iid}): missing <output name='focus_mode_out' />")
                    elif iid == "subshield_console":
                        if "focus_mode_out" not in out_pins:
                            err(f"Focus Mode regression in {ipath.name} ({iid}): missing <output name='focus_mode_out' />")

            # Playtest Bug #2, #4, #6 regression checks on PersonalShields.xml
            if iid == "helios_personal_shield":
                wear = item.find("Wearable")
                if wear is None:
                    err(f"Bug #2 regression in {ipath.name} ({iid}): missing <Wearable>")
                else:
                    slots = wear.attrib.get("slots", "")
                    if slots != "Bag":
                        err(f"Bug #2 regression in {ipath.name} ({iid}): <Wearable slots='{slots}'> must be 'Bag' (no 'Any')")
                    wspr = wear.find("sprite")
                    if wspr is None:
                        wspr = wear.find("Sprite")
                    fspr = item.find("Sprite")
                    wrect = wspr.attrib.get("sourcerect", "") if wspr is not None else ""
                    frect = fspr.attrib.get("sourcerect", "") if fspr is not None else ""
                    if wrect != "640,0,112,56" or wrect == frect:
                        err(
                            f"Bug #6 regression in {ipath.name} ({iid}): <Wearable><sprite sourcerect='{wrect}'> "
                            f"must be side-profile '640,0,112,56' distinct from frontal <Sprite sourcerect='{frect}'>"
                        )
            elif iid == "vanguard_phase_harness":
                wear = item.find("Wearable")
                wspr = None
                if wear is not None:
                    wspr = wear.find("sprite")
                    if wspr is None:
                        wspr = wear.find("Sprite")
                fspr = item.find("Sprite")
                wrect = wspr.attrib.get("sourcerect", "") if wspr is not None else ""
                frect = fspr.attrib.get("sourcerect", "") if fspr is not None else ""
                if wrect != "512,0,128,180" or wrect == frect:
                    err(
                        f"Bug #6 regression in {ipath.name} ({iid}): <Wearable><sprite sourcerect='{wrect}'> "
                        f"must be side-profile '512,0,128,180' distinct from frontal <Sprite sourcerect='{frect}'>"
                    )
            elif iid == "sanctuary_dome_projector":
                ci = item.find("CustomInterface")
                ic = item.find("ItemContainer")
                trig = item.find("TriggerComponent")
                if ci is None or ci.attrib.get("ElementStates", "").lower() != "false":
                    err(f"Bug #4 regression in {ipath.name} ({iid}): <CustomInterface> must set ElementStates='false'")
                if ci is None or ci.attrib.get("allowuioverlap", "").lower() != "false":
                    err(f"Bug #4 regression in {ipath.name} ({iid}): <CustomInterface> must set allowuioverlap='false'")
                if ic is None or ic.attrib.get("allowuioverlap", "").lower() != "false":
                    err(f"Bug #4 regression in {ipath.name} ({iid}): <ItemContainer> must set allowuioverlap='false'")
                if ic is None or ic.attrib.get("uilabel", "") != "entityname.sanctuary_dome_projector":
                    err(
                        f"UI polish regression in {ipath.name} ({iid}): <ItemContainer> must set "
                        "uilabel='entityname.sanctuary_dome_projector'"
                    )
                if trig is None:
                    err(f"Bug #4 regression in {ipath.name} ({iid}): missing <TriggerComponent>")
                else:
                    tkeys = {k.lower() for k in trig.attrib.keys()}
                    if "width" in tkeys or "height" in tkeys:
                        err(
                            f"Bug #4 regression in {ipath.name} ({iid}): <TriggerComponent> must NOT set width/height "
                            "(forces rectangular box ignoring circular radius)"
                        )
                    if "radius" not in tkeys:
                        err(f"Bug #4 regression in {ipath.name} ({iid}): <TriggerComponent> missing circular radius")
            elif iid in ("aegis_blade_arm", "aegis_arc_arm"):
                expected_child = "aegis_energy_blade" if iid == "aegis_blade_arm" else "aegis_arc_emitter"
                wearables = item.findall("Wearable")
                slot_sets = {w.attrib.get("slots", "") for w in wearables}
                if len(wearables) != 2 or not any("LeftHandProsthetic" in s for s in slot_sets) or not any("RightHandProsthetic" in s for s in slot_sets):
                    err(f"Prosthetic regression in {ipath.name} ({iid}): must define dual LeftHandProsthetic & RightHandProsthetic <Wearable> blocks")
                for w in wearables:
                    for spr in list(w.findall("Sprite")) + list(w.findall("sprite")):
                        sname = spr.attrib.get("name", "")
                        if "Hand Extended" in sname:
                            cond = spr.find("Conditional")
                            if cond is None or cond.attrib.get("mode") != "0":
                                err(f"Prosthetic regression in {ipath.name} ({iid}): '{sname}' must set <Conditional mode='0' .../> on both arms")
                swp = item.find("SwappableProsthetic")
                if swp is None:
                    err(f"Prosthetic regression in {ipath.name} ({iid}): missing <SwappableProsthetic>")
                elif any(k.lower() == "forcemode" for k in swp.attrib):
                    err(f"Prosthetic regression in {ipath.name} ({iid}): <SwappableProsthetic> must NOT set ForceMode (must remain toggleable Mode 0 <-> Mode 1)")
                ic = item.find("ItemContainer")
                if ic is None:
                    err(f"Prosthetic regression in {ipath.name} ({iid}): missing locked child-spawning <ItemContainer>")
                else:
                    ic_ci = {k.lower(): v for k, v in ic.attrib.items()}
                    if ic_ci.get("locked", "").lower() != "true" or ic_ci.get("spawnwithidonce", "").lower() != "true" or ic_ci.get("spawnwithid", "") != expected_child:
                        err(f"Prosthetic regression in {ipath.name} ({iid}): parent <ItemContainer> must set locked='true' SpawnWithIdOnce='true' spawnwithid='{expected_child}'")
                    if any(
                        tok in (c.attrib.get("items", "").lower())
                        for c in ic.findall("Containable")
                        for tok in ("mobilebattery", "reactorfuel")
                    ):
                        err(f"Prosthetic regression in {ipath.name} ({iid}): parent <ItemContainer> must NOT contain mobilebattery/reactorfuel (must live on child '{expected_child}')")
                raw_item_xml = ET.tostring(item, encoding="unicode")
                if "%ModDir:homeandharbor%" in raw_item_xml:
                    err(f"DLC-free regression in {ipath.name} ({iid}): base item XML must not reference %ModDir:homeandharbor%")
            elif iid in ("aegis_energy_blade", "aegis_arc_emitter"):
                if item.attrib.get("hideinmenus", "").lower() != "true":
                    err(f"Prosthetic child regression in {ipath.name} ({iid}): must set hideinmenus='true'")
                ic = item.find("ItemContainer")
                if ic is None or not any("reactorfuel" in c.attrib.get("items", "").lower() for c in ic.findall("Containable")):
                    err(f"Prosthetic child regression in {ipath.name} ({iid}): must define removable <ItemContainer> containing reactorfuel")
                else:
                    if ic.attrib.get("containedstateindicatorstyle", "").lower() != "default":
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): <ItemContainer> must set containedstateindicatorstyle='default' for reactorfuel")
                    if not any(si.attrib.get("sourcerect", "") == "192,448,64,64" for si in ic.findall("SlotIcon")):
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): <ItemContainer> missing vanilla fuel-rod <SlotIcon sourcerect='192,448,64,64'>")
                for se in item.iter("StatusEffect"):
                    if "contained" in se.attrib.get("target", "").lower() and se.find("Use") is not None:
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): must NOT invoke <Use /> on contained reactorfuel (spawns nucleargunbolt)")
                has_on_not_contained_remove = any(
                    se.attrib.get("type", "").lower() == "onnotcontained" and se.find("Remove") is not None
                    for se in item.iter("StatusEffect")
                )
                if not has_on_not_contained_remove:
                    err(f"Prosthetic child regression in {ipath.name} ({iid}): missing <StatusEffect type='OnNotContained'><Remove /></StatusEffect>")
                if iid == "aegis_energy_blade":
                    req_aim = item.attrib.get("RequireAimToUse", item.attrib.get("requireaimtouse", "")).lower()
                    if req_aim != "true":
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): must set RequireAimToUse='True'")
                    btags = {t.strip().lower() for t in item.attrib.get("tags", "").split(",") if t.strip()}
                    if "smallitem" not in btags:
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): missing 'smallitem' tag")
                    sp = item.find("Sprite")
                    if sp is None or sp.attrib.get("origin", "") != "0.5,0.5":
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): <Sprite> must set origin='0.5,0.5' for 1:1 blade hitbox alignment")
                    body = item.find("Body")
                    if body is None or body.attrib.get("width") != "124" or body.attrib.get("height") != "32":
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): <Body> must set width='124' height='32'")
                    mw = item.find("MeleeWeapon")
                    if mw is None or "reactorfuel" not in mw.attrib.get("preferredcontaineditems", "").lower():
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): <MeleeWeapon> must set preferredcontaineditems='reactorfuel'")
                    lc = item.find("LightComponent")
                    lc_sp = lc.find("sprite") if lc is not None else None
                    if lc_sp is None or lc_sp.attrib.get("origin", "") != "0.5,0.5":
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): <LightComponent><sprite> must set origin='0.5,0.5'")
                if iid == "aegis_arc_emitter":
                    rw = item.find("RangedWeapon")
                    if rw is None:
                        err(f"Prosthetic child regression in {ipath.name} ({iid}): missing <RangedWeapon>")
                    else:
                        if rw.attrib.get("suitableprojectiles", "") != "aegis_no_projectile":
                            err(f"Prosthetic child regression in {ipath.name} ({iid}): <RangedWeapon> must set suitableprojectiles='aegis_no_projectile' to block nucleargunbolt launch")
                        reqs = rw.findall("RequiredItems") + rw.findall("RequiredItem")
                        if not any(
                            "reactorfuel" in r.attrib.get("items", "").lower()
                            and r.attrib.get("excludebroken", "").lower() == "true"
                            for r in reqs
                        ):
                            err(f"Prosthetic child regression in {ipath.name} ({iid}): <RangedWeapon> must require reactorfuel with excludebroken='true'")
            elif iid in ("aegis_combat_divingsuit", "aegis_abyss_divingsuit"):
                is_abyss = (iid == "aegis_abyss_divingsuit")
                suit_tags = {t.strip().lower() for t in item.attrib.get("tags", "").split(",") if t.strip()}
                for req_tag in ("diving", "deepdiving", "human", "aegis_personal_shield", "aegis_full360"):
                    if req_tag not in suit_tags:
                        err(f"Diving suit regression in {ipath.name} ({iid}): missing required tag '{req_tag}'")
                for forbid_tag in ("deepdivinglarge", "divinggear_wearableindoors"):
                    if forbid_tag in suit_tags:
                        err(f"Diving suit regression in {ipath.name} ({iid}): must NOT set tag '{forbid_tag}'")
                ics = item.findall("ItemContainer")
                if len(ics) != 1:
                    err(f"Diving suit regression in {ipath.name} ({iid}): must define exactly 1 <ItemContainer> with 2 <SubContainer>s (got {len(ics)})")
                else:
                    ic = ics[0]
                    ic_ci = {k.lower(): v for k, v in ic.attrib.items()}
                    if ic_ci.get("capacity") != "0" or ic_ci.get("containedstateindicatorslot") != "0":
                        err(f"Diving suit regression in {ipath.name} ({iid}): <ItemContainer> must set capacity='0' and containedstateindicatorslot='0'")
                    subs = ic.findall("SubContainer")
                    expected_batt_cap = "2" if is_abyss else "1"
                    if len(subs) != 2:
                        err(f"Diving suit regression in {ipath.name} ({iid}): expected 2 <SubContainer>s (O2 + battery), got {len(subs)}")
                    else:
                        if not any("oxygensource" in c.attrib.get("items", "").lower() for c in subs[0].findall("Containable")):
                            err(f"Diving suit regression in {ipath.name} ({iid}): SubContainer[0] must contain 'oxygensource'")
                        if subs[1].attrib.get("capacity") != expected_batt_cap or not any("mobilebattery" in c.attrib.get("items", "").lower() for c in subs[1].findall("Containable")):
                            err(f"Diving suit regression in {ipath.name} ({iid}): SubContainer[1] must set capacity='{expected_batt_cap}' and contain 'mobilebattery'")
                wear = item.find("Wearable")
                if wear is None:
                    err(f"Diving suit regression in {ipath.name} ({iid}): missing <Wearable>")
                else:
                    lights = list(wear.iter("LightComponent"))
                    has_headlamp = any(
                        float(lc.attrib.get("powerconsumption", "0") or "0") > 0.0
                        and lc.attrib.get("castshadows", "true").lower() == "true"
                        for lc in lights
                    )
                    has_shield_light = any(
                        float(lc.attrib.get("powerconsumption", "0") or "0") == 0.0
                        and lc.attrib.get("castshadows", "true").lower() == "false"
                        for lc in lights
                    )
                    if not has_headlamp:
                        err(f"Diving suit regression in {ipath.name} ({iid}): missing native headlamp <LightComponent powerconsumption='10' castshadows='true'>")
                    if not has_shield_light:
                        err(f"Diving suit regression in {ipath.name} ({iid}): missing shield status <LightComponent powerconsumption='0' castshadows='false'>")
                    expected_limb_tex = (
                        "%ModDir%/Content/Textures/AegisAbyssSuitLimbs.png"
                        if is_abyss
                        else "%ModDir%/Content/Textures/AegisCombatSuitLimbs.png"
                    )
                    required_body_limbs = {
                        "Torso", "RightHand", "LeftHand", "RightArm", "LeftArm",
                        "RightForearm", "LeftForearm", "Waist", "RightThigh", "LeftThigh",
                        "RightLeg", "LeftLeg", "LeftFoot", "RightFoot",
                    }
                    found_body_limbs: set[str] = set()
                    base_torso_count = 0
                    for sp in wear.findall("sprite"):
                        sp_limb = sp.attrib.get("limb", "")
                        sp_tex = sp.attrib.get("texture", "")
                        sp_hide = sp.attrib.get("hidelimb", "").lower() == "true"
                        if sp_limb == "Torso" and sp_hide:
                            base_torso_count += 1
                        if sp_limb in required_body_limbs and sp_hide:
                            found_body_limbs.add(sp_limb)
                            if sp_tex != expected_limb_tex:
                                err(
                                    f"Diving suit limb regression in {ipath.name} ({iid}): limb '{sp_limb}' "
                                    f"must use '{expected_limb_tex}', got '{sp_tex}'"
                                )
                            if sp.attrib.get("inheritsourcerect", "").lower() != "true":
                                err(
                                    f"Diving suit limb regression in {ipath.name} ({iid}): limb '{sp_limb}' "
                                    "must set inheritsourcerect='true'"
                                )
                            if "color" in sp.attrib:
                                err(
                                    f"Diving suit limb regression in {ipath.name} ({iid}): bespoke limb '{sp_limb}' "
                                    "must not apply vanilla tint color attribute"
                                )
                        elif sp_limb == "Torso" and not sp_hide:
                            # Only 1:1 emissive light overlays may stack on Torso (no redundant opaque carapace)
                            if sp.find("LightComponent") is None:
                                err(
                                    f"Diving suit limb regression in {ipath.name} ({iid}): redundant non-emissive Torso overlay "
                                    f"'{sp.attrib.get('name', '<unnamed>')}' causes double torso"
                                )
                            expected_emissive_rect = "856,256,112,192" if is_abyss else "856,0,112,192"
                            if sp.attrib.get("sourcerect", "") != expected_emissive_rect:
                                err(
                                    f"Diving suit limb regression in {ipath.name} ({iid}): Torso emissive must use "
                                    f"1:1 sourcerect='{expected_emissive_rect}', got '{sp.attrib.get('sourcerect', '')}'"
                                )
                    missing_limbs = sorted(required_body_limbs - found_body_limbs)
                    if missing_limbs:
                        err(
                            f"Diving suit limb regression in {ipath.name} ({iid}): missing base limb <sprite>s: {missing_limbs}"
                        )
                    if base_torso_count != 1:
                        err(
                            f"Diving suit limb regression in {ipath.name} ({iid}): expected exactly 1 base Torso (hidelimb='true') sprite, got {base_torso_count}"
                        )
            # Check ItemCatalogBlueprint targets later

    # Standard UI, XML Prompt & Removed-Stealth/Silent Regression Checks (Content/**/*.xml)
    content_dir = mod_dir / "Content"
    if content_dir.is_dir():
        for content_xml in sorted(content_dir.rglob("*.xml")):
            raw_text = content_xml.read_text(encoding="utf-8")
            typo_count = raw_text.count("ItemMsgPickupSelect")
            if typo_count > 0:
                err(
                    f"Prompt casing regression in {content_xml.relative_to(mod_dir)}: found {typo_count} "
                    "occurrence(s) of 'ItemMsgPickupSelect' (must be 'ItemMsgPickUpSelect')"
                )
            for forbidden_tok in FORBIDDEN_STEALTH_SILENT_TOKENS:
                if forbidden_tok in raw_text:
                    err(
                        f"Removed stealth/silent regression in {content_xml.relative_to(mod_dir)}: "
                        f"forbidden token '{forbidden_tok}' must not appear in XML"
                    )

    saw_subshield_console = False
    for sub_xml_name in ("SubmarineShields.xml", "ShieldRetrofitKits.xml"):
        sub_xml_path = mod_dir / "Content/Items" / sub_xml_name
        if sub_xml_path in parsed:
            for item_el in parsed[sub_xml_path].findall("Item"):
                iid = item_el.attrib.get("identifier", "<unnamed>")
                cis = item_el.findall("CustomInterface")
                if iid in HARDWARE_ONLY_SUB_SHIELDS:
                    if cis:
                        err(
                            f"Console-only regression in Content/Items/{sub_xml_name} ({iid}): "
                            "submarine shield hardware must NOT define <CustomInterface> (management happens via subshield_console or circuits)"
                        )
                elif iid == "subshield_console":
                    saw_subshield_console = True
                    if not cis:
                        err(
                            f"Console-only regression in Content/Items/{sub_xml_name} ({iid}): "
                            "subshield_console must define <CustomInterface>"
                        )
                for ci in cis:
                    if ci.attrib.get("allowuioverlap", "").lower() != "false":
                        err(
                            f"UI overlap regression in Content/Items/{sub_xml_name} ({iid}): "
                            "<CustomInterface> must set allowuioverlap='false'"
                        )
                if iid in EXPECTED_SWAPPABLE_SHIELDS:
                    expected_swap_id = EXPECTED_SWAPPABLE_SHIELDS[iid]
                    sw_el = item_el.find("SwappableItem")
                    if sw_el is None:
                        err(
                            f"Shipyard swap regression in Content/Items/{sub_xml_name} ({iid}): "
                            f"missing <SwappableItem swapidentifier='{expected_swap_id}'>"
                        )
                    else:
                        actual_swap_id = sw_el.attrib.get("swapidentifier", "").strip()
                        if actual_swap_id != expected_swap_id:
                            err(
                                f"Shipyard swap regression in Content/Items/{sub_xml_name} ({iid}): "
                                f"<SwappableItem swapidentifier='{actual_swap_id}'> must be '{expected_swap_id}'"
                            )
                        schem = sw_el.find("SchematicSprite")
                        if schem is None or not schem.attrib.get("texture", "").strip() or not schem.attrib.get("sourcerect", "").strip():
                            err(
                                f"Shipyard swap regression in Content/Items/{sub_xml_name} ({iid}): "
                                "<SwappableItem> must include <SchematicSprite texture='...' sourcerect='...' />"
                            )
                if iid == "subshield_breachseal":
                    if item_el.find("UpgradePreviewSprite") is None:
                        err(
                            f"Upgrade UI regression in Content/Items/{sub_xml_name} ({iid}): "
                            "missing <UpgradePreviewSprite>"
                        )
                    ctrl_el = item_el.find("Controller")
                    if ctrl_el is None:
                        err(
                            f"Local Breach-Seal regression in Content/Items/{sub_xml_name} ({iid}): "
                            "subshield_breachseal must define <Controller istoggle='true' canbepicked='true' direction='None'>"
                        )
                    else:
                        if ctrl_el.attrib.get("istoggle", "").lower() != "true":
                            err(f"Local Breach-Seal regression in {sub_xml_name} ({iid}): <Controller> must set istoggle='true'")
                        if ctrl_el.attrib.get("canbepicked", "").lower() != "true":
                            err(f"Local Breach-Seal regression in {sub_xml_name} ({iid}): <Controller> must set canbepicked='true'")
                        if ctrl_el.attrib.get("direction", "").lower() != "none":
                            err(f"Local Breach-Seal regression in {sub_xml_name} ({iid}): <Controller> must set direction='None'")
                if iid in ("subshield_emitter_small", "subshield_emitter_large"):
                    if item_el.attrib.get("focusonselected", "").lower() != "true":
                        err(
                            f"Periscope turret regression in Content/Items/{sub_xml_name} ({iid}): "
                            "must set focusonselected='true' for periscope gun control"
                        )
                item_tags = {t.strip().lower() for t in item_el.attrib.get("tags", "").split(",") if t.strip()}
                if "shieldcapacitor" in item_tags and "supercapacitor" in item_tags:
                    err(
                        f"Upgrade category collision in Content/Items/{sub_xml_name} ({iid}): "
                        "items tagged 'shieldcapacitor' must NOT also carry 'supercapacitor' "
                        "(prevents vanilla supercapacitors & aegis_capacitor_overhaul clobbering PowerContainer upgrades)"
                    )
    if not saw_subshield_console:
        err("Console-only regression: subshield_console item definition not found in SubmarineShields.xml")

    repo_root = mod_dir.parent
    hud_cs_path = repo_root / "src/Client/ShieldInterfaceHud.cs"
    if not hud_cs_path.is_file():
        hud_cs_path = Path(__file__).resolve().parent.parent / "src/Client/ShieldInterfaceHud.cs"
    if hud_cs_path.is_file():
        hud_cs_text = hud_cs_path.read_text(encoding="utf-8")
        digital_font_count = hud_cs_text.count("GUIStyle.DigitalFont")
        if digital_font_count > 0:
            err(
                f"UI typography regression in src/Client/ShieldInterfaceHud.cs: found {digital_font_count} "
                "occurrence(s) of 'GUIStyle.DigitalFont' (must be 0; use SubHeadingFont/Font/SmallFont)"
            )

    # Check Afflictions
    aff_path = mod_dir / "Content/Afflictions/ShieldAfflictions.xml"
    if aff_path in parsed:
        for aff in parsed[aff_path].findall("Affliction"):
            aid = aff.attrib.get("identifier", "")
            if aid:
                affliction_ids.add(aid)

    # Check Upgrades
    upg_path = mod_dir / "Content/Upgrades/ShieldUpgradeModules.xml"
    recharge_upgrade_tooltip: str | None = None
    if upg_path in parsed:
        for cat in parsed[upg_path].findall("UpgradeCategory"):
            cid = cat.attrib.get("identifier", "")
            if cid:
                upgrade_cat_ids.add(cid)
        non_target_tags = {"price", "maxlevel", "sprite", "decorativesprite", "resourcecost"}
        cat_target_owners: dict[tuple[str, str, str], list[tuple[str, bool]]] = {}
        for mod in parsed[upg_path].findall("UpgradeModule"):
            mid = mod.attrib.get("identifier", "")
            if mid:
                upgrade_mod_ids.add(mid)
            if mid == "aegis_shield_recharge":
                recharge_upgrade_tooltip = mod.attrib.get("increaseontooltip", "").strip()
            if mid == "aegis_shield_efficiency":
                inc_tip = mod.attrib.get("increaseontooltip", "").strip()
                if inc_tip != "-10":
                    err(
                        f"Upgrade tooltip sign regression in ShieldUpgradeModules.xml ({mid}): "
                        f"increaseontooltip='{inc_tip}' must be '-10'"
                    )
            elif mid in ("aegis_shield_reboot", "aegis_shield_hardening"):
                inc_tip = mod.attrib.get("increaseontooltip", "").strip()
                if not inc_tip.startswith("-"):
                    err(
                        f"Upgrade tooltip sign regression in ShieldUpgradeModules.xml ({mid}): "
                        f"increaseontooltip='{inc_tip}' must be negative (starts with '-')"
                    )
            cats = [c.strip() for c in mod.attrib.get("categories", "").split(",") if c.strip()]
            for c in cats:
                if c not in upgrade_cat_ids:
                    err(f"UpgradeModule '{mid}' references unknown category '{c}'")
            suppress = mod.attrib.get("suppresswarnings", "").lower() == "true"
            for child in mod:
                ctag = child.tag.lower()
                if ctag in non_target_tags:
                    continue
                for attr_k in child.attrib:
                    for c in cats:
                        cat_target_owners.setdefault((c.lower(), ctag, attr_k.lower()), []).append((mid, suppress))
        for (cat_name, ctag, attr_k), owners in sorted(cat_target_owners.items()):
            if len(owners) > 1 and not all(sup for _, sup in owners):
                mod_names = ", ".join(m for m, _ in owners)
                err(
                    f"UpgradePrefab warning regression in ShieldUpgradeModules.xml: category '{cat_name}' has "
                    f"multiple <UpgradeModule>s ({mod_names}) targeting <{ctag} {attr_k}=...> without suppresswarnings='true'"
                )
        missing_upg_cats = EXPECTED_UPGRADE_CATEGORIES - upgrade_cat_ids
        if missing_upg_cats:
            err(f"ShieldUpgradeModules.xml missing expected <UpgradeCategory>(s): {sorted(missing_upg_cats)}")
        missing_upg_mods = EXPECTED_UPGRADE_MODULES - upgrade_mod_ids
        if missing_upg_mods:
            err(f"ShieldUpgradeModules.xml missing expected <UpgradeModule>(s): {sorted(missing_upg_mods)}")

    # Check Technologies
    tech_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldTechnologies.xml"
    if tech_path in parsed:
        for t in parsed[tech_path].findall("Technology"):
            tid = t.attrib.get("identifier", "")
            if tid:
                tech_ids.add(tid)
            if any(k.lower() == "row" for k in t.attrib):
                err(
                    f"Dead attribute regression in ShieldTechnologies.xml ({tid}): "
                    "<Technology> attribute 'row' is ignored by HomeAndHarbor.TechnologyPrefab"
                )

    # 7. Cross-reference ShieldDefinitions.xml
    sdef_path = mod_dir / "Content/ShieldDefinitions.xml"
    if sdef_path not in parsed:
        err("Missing or invalid mod/Content/ShieldDefinitions.xml")
    else:
        sdef_root = parsed[sdef_path]
        gr_el = sdef_root.find("GlobalRules")
        if gr_el is not None and recharge_upgrade_tooltip is not None:
            raw_bonus = gr_el.attrib.get("UpgradeRechargeBonusPerLevel", "").strip()
            try:
                expected_tip = round(float(raw_bonus) * 100.0)
                actual_tip = round(float(recharge_upgrade_tooltip))
                if actual_tip != expected_tip:
                    err(
                        f"Upgrade tooltip parity regression: ShieldUpgradeModules.xml aegis_shield_recharge "
                        f"increaseontooltip='{recharge_upgrade_tooltip}' must match "
                        f"round(ShieldDefinitions.xml UpgradeRechargeBonusPerLevel * 100) = '{expected_tip}'"
                    )
            except ValueError as exc:
                err(
                    f"Invalid numeric recharge upgrade config (UpgradeRechargeBonusPerLevel='{raw_bonus}', "
                    f"increaseontooltip='{recharge_upgrade_tooltip}'): {exc}"
                )
        for group_tag in ("PersonalShields", "SubmarineShields"):
            grp = sdef_root.find(group_tag)
            if grp is None:
                err(f"ShieldDefinitions.xml missing <{group_tag}>")
                continue
            for sh in grp.findall("Shield"):
                sid = sh.attrib.get("identifier", "")
                if sid not in item_ids:
                    err(f"ShieldDefinitions.xml <{group_tag}> references unknown item '{sid}'")
                if "defaultEnabled" not in sh.attrib:
                    err(f"ShieldDefinitions.xml <{group_tag}> '{sid}' missing defaultEnabled attribute")
                if group_tag == "PersonalShields":
                    if sid in ("aegis_directional_shield", "aegis_prosthetic_arm"):
                        if sh.attrib.get("autoActivateOnAim", "").lower() != "true":
                            err(f"Bug #7 regression: ShieldDefinitions.xml '{sid}' must set autoActivateOnAim='true'")
                    if sid == "aegis_prosthetic_arm":
                        for req_bool in ("oneWayFriendlyFire", "immobilizeWhileProjecting", "protectAlliesInArc"):
                            if sh.attrib.get(req_bool, "").lower() != "true":
                                err(
                                    f"Heavy Bulwark regression: ShieldDefinitions.xml '{sid}' must set {req_bool}='true'"
                                )
                        for num_attr, lo, hi in (("radiusPx", 100.0, 220.0), ("arcWidthDeg", 140.0, 200.0)):
                            raw_num = sh.attrib.get(num_attr)
                            if raw_num is None:
                                err(f"Heavy Bulwark regression: ShieldDefinitions.xml '{sid}' missing {num_attr}")
                            else:
                                try:
                                    val = float(raw_num)
                                    if not (lo <= val <= hi):
                                        err(
                                            f"Heavy Bulwark regression: ShieldDefinitions.xml '{sid}' "
                                            f"{num_attr}={val} out of range ({lo}..{hi})"
                                        )
                                except ValueError as exc:
                                    err(
                                        f"Heavy Bulwark regression: ShieldDefinitions.xml '{sid}' "
                                        f"invalid float for {num_attr}: {exc}"
                                    )
                    if sid == "sanctuary_dome_projector":
                        if sh.attrib.get("defaultEnabled", "").lower() != "false":
                            err("Bug #4 regression: ShieldDefinitions.xml 'sanctuary_dome_projector' must set defaultEnabled='false'")
                        for rad_attr in ("radiusPx", "minRadiusPx", "maxRadiusPx"):
                            if rad_attr not in sh.attrib:
                                err(f"Bug #4 regression: ShieldDefinitions.xml 'sanctuary_dome_projector' missing {rad_attr}")
                    if sid in ("aegis_combat_divingsuit", "aegis_abyss_divingsuit"):
                        if sh.attrib.get("underwaterSealed", "").lower() != "true":
                            err(f"Diving suit regression: ShieldDefinitions.xml '{sid}' must set underwaterSealed='true'")
                        expected_depth = 10000.0 if sid == "aegis_abyss_divingsuit" else 6000.0
                        try:
                            actual_depth = float(sh.attrib.get("emergencyPressureDepthMeters", "0"))
                            if abs(actual_depth - expected_depth) > 1.0:
                                err(f"Diving suit regression: ShieldDefinitions.xml '{sid}' emergencyPressureDepthMeters={actual_depth} != {expected_depth}")
                        except ValueError as exc:
                            err(f"Diving suit regression: ShieldDefinitions.xml '{sid}' invalid emergencyPressureDepthMeters: {exc}")
                if group_tag == "SubmarineShields" and "activeWearPerSec" not in sh.attrib:
                    err(f"ShieldDefinitions.xml <SubmarineShields> '{sid}' missing activeWearPerSec attribute")
                if group_tag == "SubmarineShields" and sid in ("subshield_core_360", "subshield_phase_emp"):
                    if sh.attrib.get("bufferCrushDepth", "").lower() != "true":
                        err(f"Two-tier core regression: ShieldDefinitions.xml '{sid}' must set bufferCrushDepth='true'")
                    if "crushDepthBufferScale" not in sh.attrib:
                        err(f"Two-tier core regression: ShieldDefinitions.xml '{sid}' missing crushDepthBufferScale")
                if group_tag == "SubmarineShields":
                    sfm = sh.attrib.get("supportsFocusMode")
                    if sfm is None or sfm.lower() not in ("true", "false"):
                        err(f"ShieldDefinitions.xml <SubmarineShields> '{sid}' missing valid supportsFocusMode='true|false'")
                    elif sfm.lower() == "true":
                        for req_focus in (
                            "focusArcWidthDeg",
                            "focusDamageMultiplier",
                            "focusPowerMultiplier",
                            "focusKnockbackBonus",
                        ):
                            if req_focus not in sh.attrib:
                                err(
                                    f"ShieldDefinitions.xml <SubmarineShields> '{sid}' has supportsFocusMode='true' "
                                    f"but is missing '{req_focus}'"
                                )
                            else:
                                try:
                                    val = float(sh.attrib[req_focus])
                                    if req_focus == "focusArcWidthDeg" and not (15.0 <= val <= 270.0):
                                        err(f"ShieldDefinitions.xml '{sid}' focusArcWidthDeg out of range: {val}")
                                    if req_focus in ("focusDamageMultiplier", "focusPowerMultiplier") and not (0.1 <= val <= 1.0):
                                        err(f"ShieldDefinitions.xml '{sid}' {req_focus} out of range (0.1..1.0): {val}")
                                    if req_focus == "focusKnockbackBonus" and not (0.0 <= val <= 2.0):
                                        err(f"ShieldDefinitions.xml '{sid}' focusKnockbackBonus out of range: {val}")
                                except ValueError as exc:
                                    err(f"ShieldDefinitions.xml '{sid}' invalid float for {req_focus}: {exc}")

        # Verify sound file paths if Barotrauma installation exists locally
        sounds_grp = sdef_root.find("Sounds")
        if sounds_grp is not None:
            if not BARO_ROOT.is_dir():
                warn(f"Barotrauma directory not found at {BARO_ROOT}; skipping vanilla/DLC sound file checks (set BARO_DIR to enable).")
            else:
                for snd in sounds_grp.findall("Sound"):
                    for attr_name in ("vanilla", "dlc"):
                        raw_paths = snd.attrib.get(attr_name, "").strip()
                        if not raw_paths:
                            continue
                        for sp in raw_paths.split(";"):
                            sp = sp.strip()
                            if not sp:
                                continue
                            if sp.startswith("%ModDir:homeandharbor%/"):
                                rel = sp[len("%ModDir:homeandharbor%/") :]
                                if DLC_ROOT.is_dir() and not case_sensitive_exists(DLC_ROOT, rel):
                                    err(f"ShieldDefinitions.xml missing DLC sound: {sp}")
                            else:
                                if not case_sensitive_exists(BARO_ROOT, sp):
                                    err(f"ShieldDefinitions.xml missing Vanilla sound: {sp}")

    # 8. Cross-reference DLC files
    ru_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldRecipeUnlocks.xml"
    dlc_unlocked_items: set[str] = set()
    if ru_path in parsed:
        for ru in parsed[ru_path].findall("TechnologyRecipeUnlock"):
            tp = ru.attrib.get("technologyprefab", "")
            if tp not in tech_ids:
                err(f"ShieldRecipeUnlocks.xml references unknown technologyprefab '{tp}'")
            for uitem in [x.strip() for x in ru.attrib.get("unlockitemidentifiers", "").split(",") if x.strip()]:
                if uitem not in item_ids:
                    err(f"ShieldRecipeUnlocks.xml references unknown item '{uitem}'")
                dlc_unlocked_items.add(uitem)

    osw_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldOutpostSwappables.xml"
    if osw_path in parsed:
        for osw in parsed[osw_path].findall("OutpostSwappableInfo"):
            sw_item = osw.attrib.get("SwappableItem", "")
            req_tech = osw.attrib.get("RequiredTechnology", "")
            if sw_item not in swappable_item_ids:
                err(f"ShieldOutpostSwappables.xml item '{sw_item}' is missing <SwappableItem>")
            if req_tech not in tech_ids:
                err(f"ShieldOutpostSwappables.xml references unknown technology '{req_tech}'")

    bp_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldCatalogBlueprints.xml"
    if bp_path in parsed:
        for bp in parsed[bp_path].iter("ItemCatalogBlueprint"):
            target_id = bp.attrib.get("ItemToPlaceIdentifier", "")
            if target_id not in item_ids:
                err(f"ItemCatalogBlueprint references unknown target item '{target_id}'")

    # 9. Cross-reference Standalone Talents
    tal_path = mod_dir / "Content/Standalone/ShieldTalents_Standalone.xml"
    standalone_unlocked_items: set[str] = set()
    if tal_path in parsed:
        for ar in parsed[tal_path].iter("AddedRecipe"):
            rid = ar.attrib.get("itemidentifier", "")
            if rid in item_ids:
                standalone_unlocked_items.add(rid)

    # Every requiresrecipe="true" item MUST be unlocked in BOTH Standalone and DLC!
    missing_standalone_unlocks = recipe_required_item_ids - standalone_unlocked_items
    if missing_standalone_unlocks:
        err(f"Items with requiresrecipe='true' missing Standalone talent unlock: {sorted(missing_standalone_unlocks)}")
    missing_dlc_unlocks = recipe_required_item_ids - dlc_unlocked_items
    if missing_dlc_unlocks:
        err(f"Items with requiresrecipe='true' missing DLC TechnologyRecipeUnlock: {sorted(missing_dlc_unlocks)}")

    # 10. Cross-reference ItemAssembly
    item_assembly_ids: set[str] = set()
    for xf, root in parsed.items():
        if root.tag == "ItemAssembly":
            asm_id = root.attrib.get("identifier", "").strip()
            if not asm_id:
                err(
                    f"ItemAssembly schema regression in {xf.relative_to(mod_dir)}: "
                    "<ItemAssembly> missing required 'identifier' attribute"
                )
            else:
                item_assembly_ids.add(asm_id)

    asm_path = mod_dir / "Content/ItemAssemblies/AegisShieldAssemblies.xml"
    if asm_path in parsed:
        asm_root = parsed[asm_path]
        asm_item_ids = {it.attrib.get("ID") for it in asm_root.findall("Item")}
        for it in asm_root.findall("Item"):
            iid = it.attrib.get("identifier", "")
            if iid not in ("bluewire", "redwire", "greenwire", "orangewire", "blackwire") and iid not in item_ids:
                err(f"ItemAssembly references unknown item identifier '{iid}'")
            asm_tags = {t.strip().lower() for t in it.attrib.get("Tags", it.attrib.get("tags", "")).split(",") if t.strip()}
            if "shieldcapacitor" in asm_tags and "supercapacitor" in asm_tags:
                err(
                    f"Upgrade category collision in ItemAssembly ({iid}): "
                    "items tagged 'shieldcapacitor' must NOT also carry 'supercapacitor'"
                )
            for lk in it.iter("link"):
                wid = lk.attrib.get("w")
                if wid not in asm_item_ids:
                    err(f"ItemAssembly wire link references missing item ID '{wid}'")

    # 11. Cross-reference English.xml localization keys
    for asmid in sorted(item_assembly_ids):
        if f"entityname.{asmid}".lower() not in text_keys or not text_values.get(f"entityname.{asmid}".lower()):
            err(f"English.xml missing or empty <entityname.{asmid}> for ItemAssembly '{asmid}'")
        if f"entitydescription.{asmid}".lower() not in text_keys or not text_values.get(f"entitydescription.{asmid}".lower()):
            err(f"English.xml missing or empty <entitydescription.{asmid}> for ItemAssembly '{asmid}'")
    for iid in sorted(item_ids):
        if f"entityname.{iid}".lower() not in text_keys:
            err(f"English.xml missing <entityname.{iid}>")
        if f"entitydescription.{iid}".lower() not in text_keys:
            err(f"English.xml missing <entitydescription.{iid}>")

    for aid in sorted(affliction_ids):
        if f"afflictionname.{aid}".lower() not in text_keys:
            err(f"English.xml missing <afflictionname.{aid}>")
        if f"afflictiondescription.{aid}".lower() not in text_keys:
            err(f"English.xml missing <afflictiondescription.{aid}>")

    for cid in sorted(upgrade_cat_ids):
        if f"upgradecategory.{cid}".lower() not in text_keys:
            err(f"English.xml missing <upgradecategory.{cid}>")

    for mid in sorted(upgrade_mod_ids):
        if f"upgradename.{mid}".lower() not in text_keys:
            err(f"English.xml missing <upgradename.{mid}>")
        if f"upgradedescription.{mid}".lower() not in text_keys:
            err(f"English.xml missing <upgradedescription.{mid}>")

    for tid in sorted(tech_ids):
        if f"technologyname.{tid}".lower() not in text_keys:
            err(f"English.xml missing <technologyname.{tid}>")
        if f"technologydescription.{tid}".lower() not in text_keys:
            err(f"English.xml missing <technologydescription.{tid}>")

    for key in sorted(custom_interface_keys | connection_keys | REQUIRED_UI_TELEMETRY_KEYS):
        if key not in text_keys:
            err(f"English.xml missing UI/connection key <{key}>")
    if "[meters]" not in text_values.get("shield.ui.crushready", ""):
        err("English.xml <shield.ui.crushready> must include '[meters]' variable placeholder")

    for tkey in sorted(REQUIRED_TUTORIAL_KEYS):
        if tkey not in text_keys or not text_values.get(tkey):
            err(f"English.xml missing or empty tutorial key <{tkey}>")

    for skey in sorted(REQUIRED_SETTING_KEYS):
        if skey not in text_keys or not text_values.get(skey):
            err(f"English.xml missing or empty native setting key <{skey}>")

    legacy_luacs_keys = sorted(k for k in text_keys if k.startswith("aegis_x0020_energy_x0020_shields."))
    if legacy_luacs_keys:
        err(
            f"v2.0 native plugin regression: English.xml still contains {len(legacy_luacs_keys)} "
            f"legacy LuaCs setting key(s): {legacy_luacs_keys[:3]}"
        )

    # Summary
    print(f"Validated {len(xml_files)} XML files in {mod_dir}")
    print(
        f"Inventory: {len(item_ids)} items ({len(swappable_item_ids)} swappable, "
        f"{len(recipe_required_item_ids)} recipe-gated), {len(affliction_ids)} afflictions, "
        f"{len(upgrade_mod_ids)} upgrades, {len(tech_ids)} DLC technologies, {len(text_keys)} text keys"
    )

    if warnings:
        print(f"\nWARNINGS ({len(warnings)}):")
        for w in warnings:
            print(f"  [WARN] {w}")

    if errors:
        print(f"\nERRORS ({len(errors)}):")
        for e in errors:
            print(f"  [ERROR] {e}")
        return 1

    print("\nPASS: All XML schema, filelist, PluginInfo, settings, audio, and cross-reference checks succeeded (0 errors, 0 warnings)." if not warnings else f"\nPASS with {len(warnings)} warning(s) (0 errors).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

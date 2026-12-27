#!/usr/bin/env python3
"""
Aegis Energy Shields — Comprehensive XML & Cross-Reference Validator (Python 3.13 stdlib).

Usage:
    python3 scripts/validate_xml.py mod/
"""

from __future__ import annotations

import math
import os
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Callable

from baro_paths import check_game_version_parity, path_exists_exact_case, resolve_baro_paths

FORBIDDEN_CUSTOM_COMPONENTS = {
    "PersonalEnergyShieldComponent",
    "SubmarineShieldComponent",
    "DeployableBarrierComponent",
    "BreachSealComponent",
}

VALID_BARO_QUALITY_STAT_TYPES = {
    "condition",
    "explosionradius",
    "explosiondamage",
    "repairspeed",
    "repairtoolstructurerepairmultiplier",
    "repairtoolstructuredamagemultiplier",
    "repairtooldeattachtimemultiplier",
    "firepowermultiplier",
    "strikingpowermultiplier",
    "strikingspeedmultiplier",
    "firingratemultiplier",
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
    "aegis.setting.shieldvfxopacity.name",
    "aegis.setting.shieldvfxopacity.tooltip",
    "aegis.setting.screenbreakflashintensity.name",
    "aegis.setting.screenbreakflashintensity.tooltip",
    "aegis.setting.shieldaudiovolume.name",
    "aegis.setting.shieldaudiovolume.tooltip",
    "aegis.setting.enableambienthum.name",
    "aegis.setting.enableambienthum.tooltip",
    "aegis.setting.colorblindsafemode.name",
    "aegis.setting.colorblindsafemode.tooltip",
    "aegis.setting.shownumericreadouts.name",
    "aegis.setting.shownumericreadouts.tooltip",
    "aegis.setting.showoverheadshieldbars.name",
    "aegis.setting.showoverheadshieldbars.tooltip",
    "aegis.setting.personalshieldhudmode.name",
    "aegis.setting.personalshieldhudmode.tooltip",
    "aegis.setting.personalshieldtogglekey.name",
    "aegis.setting.personalshieldtogglekey.tooltip",
    "aegis.setting.vanguarddischargekey.name",
    "aegis.setting.vanguarddischargekey.tooltip",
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
    "shield.ui.lowbattery",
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
    "shield.ui.fixedbarrier",
    "shield.ui.clickdragaim",
    "shield.ui.discharge",
    "shield.ui.phasecharge",
    "shield.ui.nosubshields",
    "shield.ui.cell",
    "shield.ui.domecoverage",
    "shield.ui.domeradius",
    "shield.ui.radiusmeters",
    "shield.ui.domepower",
    "shield.ui.radius",
    "shield.ui.holdrmb",
    "shield.ui.holdrmb.anchor",
    "shield.ui.pressure.seal",
    "shield.ui.pressure.hull",
    "shield.ui.fixeddeg",
    "shield.ui.upgrade.capacity",
    "shield.ui.upgrade.efficiency",
    "shield.ui.upgrade.recharge",
    "shield.ui.upgrade.reboot",
    "shield.ui.upgrade.hardening",
    "shield.ui.hppersec",
    "shield.ui.pctpersec",
    "shield.ui.only360",
    "shield.ui.crushmeters",
    "shield.ui.aim.bow",
    "shield.ui.aim.stern",
    "shield.ui.aim.dorsal",
    "shield.ui.aim.ventral",
    "shield.ui.aim.preaim",
    "shield.tooltip.domeradius",
    "shield.ui.hudmode.dockedcompact",
    "shield.ui.hudmode.autohidenominal",
    "shield.ui.hudmode.hidden",
    "shield.ui.keybind.pressanykey",
    "shield.ui.keybind.unbound",
    "shield.ui.keybind.unbindtip",
    "shield.ui.clickorkey",
    "shield.ui.clickonly",
    "shield.ui.discharge.clickorkey",
    "shield.ui.confirmoff.depth",
    "shield.ui.confirmoff.short",
    "shield.ui.aimtag",
    "shield.ui.interference.pip",
    "shield.ui.slottip.status",
    "shield.ui.slottip.toggle",
    "shield.ui.slottip.discharge",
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
    "shield.periscope.lowcap",
    "aegis.retrofit.hud.idle",
    "aegis.retrofit.hud.ready",
    "aegis.retrofit.hud.inside",
    "aegis.retrofit.hud.hostile",
    "aegis.retrofit.hud.outofrange",
    "aegis.retrofit.hud.limitreached",
    "aegis.retrofit.hud.blockedbyoverlap",
    "aegis.notify.header",
    "aegis.notify.interference.personal360",
    "aegis.notify.interference.directional",
    "aegis.notify.prosthetic.limit",
    "connection.powerloadout",
}

VANILLA_BAROTRAUMA_LOC_KEYS = {
    "unlockedrecipe.true",
    "unlockedrecipe.false",
    "rechargerate",
    "powerlabel",
    "kilowatt",
}

EXPECTED_ITEM_ASSEMBLIES = {
    "%ModDir%/Content/ItemAssemblies/AegisShieldAssemblies.xml",
    "%ModDir%/Content/ItemAssemblies/Aegis720HeavyShieldBay.xml",
    "%ModDir%/Content/ItemAssemblies/AegisAutoTrackFocusCircuit.xml",
    "%ModDir%/Content/ItemAssemblies/AegisAutoBreachSealKit.xml",
}

ALLOWED_VANILLA_ASSEMBLY_ITEMS = {
    "bluewire",
    "redwire",
    "greenwire",
    "orangewire",
    "blackwire",
    "lever",
    "relaycomponent",
    "waterdetector",
    "button",
    "switch",
    "memorycomponent",
    "signalcheckcomponent",
    "delaycomponent",
    "textdisplay",
    "junctionbox",
}

HOLDABLE_SUB_ITEMS_REQUIRING_PREFERRED_CONTAINER = {
    "subshield_core_360",
    "subshield_phase_emp",
    "subshield_breachseal",
    "subshield_capacitor",
    "subshield_console",
    "subshield_retrofit_small",
    "subshield_retrofit_large",
    "bastion_turret_module_small",
    "bastion_turret_module_large",
}

VIRTUAL_TURRET_ADDON_SHIELD_IDS = {
    "aegis_turret_addon_small",
    "aegis_turret_addon_large",
}

DEPRECATED_STANDALONE_EMITTER_IDS = {
    "subshield_emitter_small",
    "subshield_emitter_large",
}

EXTERIOR_NON_AI_REPAIRABLE_SHIELDS = {
    "subshield_emitter_small",
    "subshield_emitter_large",
    "subshield_retrofit_small",
    "subshield_retrofit_large",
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

BARO_ROOT, DLC_ROOT = resolve_baro_paths()


def case_sensitive_exists(base: Path, rel_path: str) -> bool:
    """Verify a relative path exists with exact case on case-insensitive macOS APFS."""
    return path_exists_exact_case(base, rel_path)


def validate_breachseal_balance(
    el: ET.Element,
    label: str,
    attr_specs: tuple[tuple[str, float, float], ...],
    same_room_attr: str,
    err: Callable[[str], None],
) -> None:
    """Unified Breach-Seal balance & capping range validator shared by <GlobalRules> and subshield_breachseal."""
    for attr_name, lo, hi in attr_specs:
        raw_v = el.attrib.get(attr_name)
        if raw_v is None:
            err(f"Breach-Seal balance regression: ShieldDefinitions.xml {label} missing '{attr_name}'")
        else:
            try:
                val = float(raw_v)
                if not (lo <= val <= hi):
                    err(
                        f"Breach-Seal balance regression: ShieldDefinitions.xml {label} "
                        f"{attr_name}={val} out of balanced range ({lo}..{hi})"
                    )
            except ValueError as exc:
                err(f"Breach-Seal balance regression: ShieldDefinitions.xml {label} invalid {attr_name}: {exc}")
    if el.attrib.get(same_room_attr, "").lower() != "true":
        err(f"Breach-Seal balance regression: ShieldDefinitions.xml {label} must set {same_room_attr}='true'")


def _parse_csharp_id_constants(shield_defs_cs: Path) -> dict[str, str]:
    constants: dict[str, str] = {}
    if not shield_defs_cs.is_file():
        return constants
    text = shield_defs_cs.read_text(encoding="utf-8")
    for m in re.finditer(r'public\s+const\s+string\s+(Id\w+)\s*=\s*"([^"]+)"\s*;', text):
        constants[f"ShieldDefinitions.{m.group(1)}"] = m.group(2)
    return constants


def validate_sound_fallback_parity(
    sdef_root: ET.Element,
    repo_root: Path,
    err: Callable[[str], None],
) -> None:
    """Verify 1:1 parity between mod/Content/ShieldDefinitions.xml <Sounds> and C# RegisterBuiltInSounds()."""
    cs_path = repo_root / "src" / "Shared" / "ShieldDefinitions.cs"
    if not cs_path.is_file():
        return
    sounds_grp = sdef_root.find("Sounds")
    if sounds_grp is None:
        err("ShieldDefinitions.xml missing <Sounds> section")
        return

    xml_sounds: dict[str, tuple[list[str], list[str], float, float, bool]] = {}
    for snd in sounds_grp.findall("Sound"):
        ev = snd.attrib.get("event", "").strip()
        if not ev:
            err("ShieldDefinitions.xml <Sound> missing event attribute")
            continue
        vanilla = [p.strip() for p in snd.attrib.get("vanilla", "").split(";") if p.strip()]
        dlc = [p.strip() for p in snd.attrib.get("dlc", "").split(";") if p.strip()]
        try:
            gain = float(snd.attrib.get("gain", "0.8"))
            rng = float(snd.attrib.get("range", "800"))
        except ValueError as exc:
            err(f"ShieldDefinitions.xml <Sound event='{ev}'> invalid gain/range: {exc}")
            continue
        loop = snd.attrib.get("loop", "false").strip().lower() == "true"
        xml_sounds[ev] = (vanilla, dlc, gain, rng, loop)

    cs_text = cs_path.read_text(encoding="utf-8")
    cs_sounds: dict[str, tuple[list[str], list[str], float, float, bool]] = {}
    add_sound_re = re.compile(
        r'AddSound\(\s*"([^"]+)"\s*,\s*"([^"]*)"\s*,\s*"([^"]*)"\s*,\s*'
        r'([0-9.]+)f?\s*,\s*([0-9.]+)f?\s*,\s*(true|false)\s*\)\s*;'
    )
    for m in add_sound_re.finditer(cs_text):
        ev = m.group(1).strip()
        vanilla = [p.strip() for p in m.group(2).split(";") if p.strip()]
        dlc = [p.strip() for p in m.group(3).split(";") if p.strip()]
        gain = float(m.group(4))
        rng = float(m.group(5))
        loop = m.group(6) == "true"
        cs_sounds[ev] = (vanilla, dlc, gain, rng, loop)

    if not cs_sounds:
        err("Sound parity check: failed to parse any AddSound(...) entries from src/Shared/ShieldDefinitions.cs")
        return

    missing_in_cs = sorted(set(xml_sounds) - set(cs_sounds))
    extra_in_cs = sorted(set(cs_sounds) - set(xml_sounds))
    if missing_in_cs:
        err(f"Sound fallback drift: events in ShieldDefinitions.xml missing from ShieldDefinitions.cs: {missing_in_cs}")
    if extra_in_cs:
        err(f"Sound fallback drift: events in ShieldDefinitions.cs missing from ShieldDefinitions.xml: {extra_in_cs}")

    for ev in sorted(set(xml_sounds) & set(cs_sounds)):
        xv, xd, xg, xr, xl = xml_sounds[ev]
        cv, cd, cg, cr, cl = cs_sounds[ev]
        if xv != cv:
            err(f"Sound fallback drift for '{ev}': vanilla paths XML={xv} != C#={cv}")
        if xd != cd:
            err(f"Sound fallback drift for '{ev}': dlc paths XML={xd} != C#={cd}")
        if abs(xg - cg) > 1e-4 or abs(xr - cr) > 1e-2 or xl != cl:
            err(
                f"Sound fallback drift for '{ev}': XML(gain={xg}, range={xr}, loop={xl}) "
                f"!= C#(gain={cg}, range={cr}, loop={cl})"
            )


def validate_dlc_technology_unlock_parity(
    parsed: dict[Path, ET.Element],
    mod_dir: Path,
    repo_root: Path,
    item_ids: set[str],
    swappable_item_ids: set[str],
    recipe_required_item_ids: set[str],
    err: Callable[[str], None],
) -> None:
    """
    Verify ShieldTechnologies.xml <Unlock> entries match 1:1 against:
      - ShieldRecipeUnlocks.xml (technologyunlock.recipe) + requiresrecipe='true'
      - ShieldOutpostSwappables.xml (technologyunlock.swappableitem) + <SwappableItem>
      - DlcInteropPatches.DeviceCatalogEntries & ShieldCatalogBlueprints.xml (technologyunlock.catalogitem)
      - DlcInteropPatches.TechTreeInjections tier alignment
    """
    tech_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldTechnologies.xml"
    ru_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldRecipeUnlocks.xml"
    osw_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldOutpostSwappables.xml"
    bp_path = mod_dir / "Content/DLC_HomeAndHarbor/ShieldCatalogBlueprints.xml"
    if tech_path not in parsed:
        return

    tech_recipe_unlocks: dict[str, set[str]] = {}
    tech_swappable_unlocks: dict[str, set[str]] = {}
    tech_catalog_unlocks: dict[str, set[str]] = {}
    tech_tiers: dict[str, str] = {}

    for t in parsed[tech_path].findall("Technology"):
        tid = t.attrib.get("identifier", "").strip()
        if not tid:
            continue
        tech_tiers[tid] = t.attrib.get("tier", "").strip().lower()
        tech_recipe_unlocks.setdefault(tid, set())
        tech_swappable_unlocks.setdefault(tid, set())
        tech_catalog_unlocks.setdefault(tid, set())

        for u in t.findall("Unlock"):
            utag = u.attrib.get("tag", "").strip().lower()
            rep = u.find("Replace")
            raw_val = rep.attrib.get("value", "").strip() if rep is not None else ""
            if not raw_val.startswith("entityname."):
                err(f"ShieldTechnologies.xml ({tid}): <Unlock tag='{utag}'> Replace value '{raw_val}' must start with 'entityname.'")
                continue
            iid = raw_val[len("entityname."):]
            if iid not in item_ids:
                err(f"ShieldTechnologies.xml ({tid}): <Unlock tag='{utag}'> references unknown item '{iid}'")
                continue
            if utag == "technologyunlock.recipe":
                if iid not in recipe_required_item_ids:
                    err(
                        f"ShieldTechnologies.xml ({tid}): advertises technologyunlock.recipe for '{iid}', "
                        "but item does not set requiresrecipe='true'"
                    )
                tech_recipe_unlocks[tid].add(iid)
            elif utag == "technologyunlock.swappableitem":
                if iid not in swappable_item_ids:
                    err(
                        f"ShieldTechnologies.xml ({tid}): advertises technologyunlock.swappableitem for '{iid}', "
                        "but item has no <SwappableItem>"
                    )
                tech_swappable_unlocks[tid].add(iid)
            elif utag == "technologyunlock.catalogitem":
                tech_catalog_unlocks[tid].add(iid)

    # Compare recipe unlocks vs ShieldRecipeUnlocks.xml
    if ru_path in parsed:
        expected_recipes: dict[str, set[str]] = {tid: set() for tid in tech_tiers}
        for ru in parsed[ru_path].findall("TechnologyRecipeUnlock"):
            tp = ru.attrib.get("technologyprefab", "").strip()
            for uitem in [x.strip() for x in ru.attrib.get("unlockitemidentifiers", "").split(",") if x.strip()]:
                expected_recipes.setdefault(tp, set()).add(uitem)
        for tid in sorted(tech_tiers):
            actual = tech_recipe_unlocks.get(tid, set())
            expected = expected_recipes.get(tid, set())
            if actual != expected:
                err(
                    f"ShieldTechnologies.xml ({tid}) recipe unlock mismatch vs ShieldRecipeUnlocks.xml: "
                    f"ShieldTechnologies={sorted(actual)}, ShieldRecipeUnlocks={sorted(expected)}"
                )

    # Compare swappable unlocks vs ShieldOutpostSwappables.xml
    if osw_path in parsed:
        expected_swappables: dict[str, set[str]] = {tid: set() for tid in tech_tiers}
        for osw in parsed[osw_path].findall("OutpostSwappableInfo"):
            sw_item = osw.attrib.get("SwappableItem", "").strip()
            req_tech = osw.attrib.get("RequiredTechnology", "").strip()
            if sw_item and req_tech:
                expected_swappables.setdefault(req_tech, set()).add(sw_item)
        for tid in sorted(tech_tiers):
            actual = tech_swappable_unlocks.get(tid, set())
            expected = expected_swappables.get(tid, set())
            if actual != expected:
                err(
                    f"ShieldTechnologies.xml ({tid}) swappable unlock mismatch vs ShieldOutpostSwappables.xml: "
                    f"ShieldTechnologies={sorted(actual)}, ShieldOutpostSwappables={sorted(expected)}"
                )

    # Compare catalogitem unlocks vs ShieldCatalogBlueprints.xml & DlcInteropPatches.cs DeviceCatalogEntries
    if bp_path in parsed:
        catalog_bp_targets = {
            bp.attrib.get("ItemToPlaceIdentifier", "").strip()
            for bp in parsed[bp_path].iter("ItemCatalogBlueprint")
            if bp.attrib.get("ItemToPlaceIdentifier", "").strip()
        }
        all_tech_catalog_items = set().union(*tech_catalog_unlocks.values()) if tech_catalog_unlocks else set()
        if all_tech_catalog_items != catalog_bp_targets:
            err(
                f"ShieldTechnologies.xml catalogitem set {sorted(all_tech_catalog_items)} "
                f"does not match ShieldCatalogBlueprints.xml targets {sorted(catalog_bp_targets)}"
            )

    dlc_cs = repo_root / "src" / "Shared" / "Patches" / "DlcInteropPatches.cs"
    if dlc_cs.is_file():
        id_consts = _parse_csharp_id_constants(repo_root / "src" / "Shared" / "ShieldDefinitions.cs")
        cs_text = dlc_cs.read_text(encoding="utf-8")

        # 1) TechTreeInjections tier parity
        for m in re.finditer(r'\(\s*"([^"]+)"\s*,\s*(\d+)\s*,\s*"([^"]+)"\s*\)', cs_text):
            inj_tier, _, inj_tech = m.group(1).strip().lower(), int(m.group(2)), m.group(3).strip()
            if inj_tech in tech_tiers and tech_tiers[inj_tech] != inj_tier:
                err(
                    f"DLC TechTree tier drift for '{inj_tech}': ShieldTechnologies.xml tier='{tech_tiers[inj_tech]}' "
                    f"!= DlcInteropPatches.TechTreeInjections tier='{inj_tier}'"
                )

        # 2) DeviceCatalogEntries requiredResearch parity
        expected_catalog: dict[str, set[str]] = {tid: set() for tid in tech_tiers}
        entry_re = re.compile(
            r'new\s+CatalogEntrySpec\(\s*"[^"]+"\s*,\s*(ShieldDefinitions\.Id\w+|"[^"]+")\s*,\s*"[^"]+"\s*,\s*\d+\s*,\s*"([^"]+)"',
            re.MULTILINE,
        )
        matched_entries = 0
        for m in entry_re.finditer(cs_text):
            matched_entries += 1
            raw_item = m.group(1).strip()
            req_tech = m.group(2).strip()
            resolved_item = raw_item.strip('"') if raw_item.startswith('"') else id_consts.get(raw_item, raw_item)
            expected_catalog.setdefault(req_tech, set()).add(resolved_item)
        if matched_entries > 0:
            for tid in sorted(tech_tiers):
                actual = tech_catalog_unlocks.get(tid, set())
                expected = expected_catalog.get(tid, set())
                if actual != expected:
                    err(
                        f"ShieldTechnologies.xml ({tid}) catalogitem mismatch vs DlcInteropPatches.DeviceCatalogEntries: "
                        f"ShieldTechnologies={sorted(actual)}, DlcInteropPatches={sorted(expected)}"
                    )


# Canonical Barotrauma HumanDefaultRagdoll.xml arm kinematics (LimbScale=0.5, JointScale=0.5)
RAGDOLL_LIMB_SCALE = 0.5
RAGDOLL_UPPER_ARM_LEN = 28.405  # Shoulder to Elbow (px)
RAGDOLL_FOREARM_LEN_L = 26.25   # LeftElbow (+11.75) to LeftWrist (-14.50) (px)
RAGDOLL_FOREARM_LEN_R = 24.88   # RightElbow (+10.40) to RightWrist (-14.48) (px)
RAGDOLL_LEFT_ELBOW_PX = -11.75  # Proximal from Forearm center (px)
RAGDOLL_HAND_CENTER_PX = 18.40  # Distal from Forearm center to Hand PullJointWorldAnchorA (14.50 + 3.90 px)


def _parse_vec2(raw: str | None) -> tuple[float, float] | None:
    if not raw:
        return None
    parts = [p.strip() for p in raw.split(",")]
    if len(parts) != 2:
        return None
    try:
        return float(parts[0]), float(parts[1])
    except ValueError:
        return None


def _parse_rect4(raw: str | None) -> tuple[float, float, float, float] | None:
    if not raw:
        return None
    parts = [p.strip() for p in raw.split(",")]
    if len(parts) != 4:
        return None
    try:
        return float(parts[0]), float(parts[1]), float(parts[2]), float(parts[3])
    except ValueError:
        return None


def _solve_hand_ik_forearm_angle(target_x: float, target_y: float, upper: float, fore: float) -> float:
    """Exact 2-bone Barotrauma AnimController.HandIK forearm angle (facing right, Dir=+1)."""
    d = math.hypot(target_x, target_y)
    d_clamped = max(abs(upper - fore) + 0.01, min(upper + fore - 0.01, d))
    base_ang = math.atan2(target_y, target_x)
    cos_a = max(-1.0, min(1.0, (upper * upper + d_clamped * d_clamped - fore * fore) / (2.0 * upper * d_clamped)))
    alpha = math.acos(cos_a)
    upper_ang = base_ang - alpha
    elbow_x = upper * math.cos(upper_ang)
    elbow_y = upper * math.sin(upper_ang)
    tx = d_clamped * math.cos(base_ang)
    ty = d_clamped * math.sin(base_ang)
    return math.atan2(ty - elbow_y, tx - elbow_x)


def _wrap_angle_deg(rad: float) -> float:
    return math.degrees(math.atan2(math.sin(rad), math.cos(rad)))


def validate_prosthetic_kinematics(
    prosthetic_items: dict[str, tuple[str, ET.Element]],
    err: Callable[[str], None],
) -> None:
    """Regression guard locking forearm wearable alignment, weapon cuff overlap, IK wrist bend, and barrelpos."""
    arm_ids = ("aegis_prosthetic_arm", "aegis_blade_arm", "aegis_arc_arm")
    arm_distal_px: dict[str, float] = {}

    # 1. Forearm wearable kinematics & lockstep layer alignment across all 3 prosthetic arms (Left & Right)
    for arm_id in arm_ids:
        entry = prosthetic_items.get(arm_id)
        if entry is None:
            err(f"Prosthetic alignment regression: missing item '{arm_id}'")
            continue
        fname, item_el = entry
        wearables = item_el.findall("Wearable")
        forearm_sprites: list[tuple[str, str, float, float, float, float]] = []
        seen_sides: set[str] = set()

        for wear in wearables:
            w_attrs = {k.lower(): v for k, v in wear.attrib.items()}
            w_slots = w_attrs.get("slots", "")
            w_limbtype = w_attrs.get("limbtype", "").strip()
            w_plimbs = [p.strip() for p in w_attrs.get("prostheticslimbtypes", "").split(",") if p.strip()]
            is_left_wear = "LeftHandProsthetic" in w_slots
            is_right_wear = "RightHandProsthetic" in w_slots
            if is_left_wear:
                if w_limbtype != "LeftForearm" or w_plimbs != ["LeftForearm", "LeftHand"]:
                    err(
                        f"LeftArm/LeftForearm/LeftHand occlusion regression in {fname} ({arm_id}): "
                        f"LeftHandProsthetic <Wearable> must set limbtype='LeftForearm' "
                        f"prostheticslimbtypes='LeftForearm,LeftHand' (got limbtype='{w_limbtype}', "
                        f"prostheticslimbtypes='{w_attrs.get('prostheticslimbtypes', '')}')"
                    )
            elif is_right_wear:
                if w_limbtype != "RightForearm" or w_plimbs != ["RightForearm", "RightHand"]:
                    err(
                        f"RightForearm/RightHand prosthetic regression in {fname} ({arm_id}): "
                        f"RightHandProsthetic <Wearable> must set limbtype='RightForearm' "
                        f"prostheticslimbtypes='RightForearm,RightHand' (got limbtype='{w_limbtype}', "
                        f"prostheticslimbtypes='{w_attrs.get('prostheticslimbtypes', '')}')"
                    )

            side_forearm = "LeftForearm" if is_left_wear else ("RightForearm" if is_right_wear else "")
            side_hand = "LeftHand" if is_left_wear else ("RightHand" if is_right_wear else "")
            saw_hand_extended = False
            saw_hand_retracted = False

            for spr in list(wear.findall("Sprite")) + list(wear.findall("sprite")):
                attrs = {k.lower(): v for k, v in spr.attrib.items()}
                limb_raw = attrs.get("limb", "").strip()
                limb = limb_raw.lower()
                sname = attrs.get("name", "<unnamed>")

                # Guard against stray LeftArm/RightArm hiding layers inside forearm prosthetics
                if limb in ("leftarm", "rightarm"):
                    err(
                        f"LeftArm/RightArm occlusion regression in {fname} ({arm_id}): prosthetic <Wearable> "
                        f"must NOT declare stray upper-arm sprite '{sname}' on limb='{limb_raw}'"
                    )
                    continue

                # Hand sprite depth & mode parity checks (LeftHand / RightHand)
                if limb in ("lefthand", "righthand"):
                    if side_hand and limb != side_hand.lower():
                        err(
                            f"LeftHand/RightHand parity regression in {fname} ({arm_id}): '{sname}' uses "
                            f"limb='{limb_raw}' inside {w_slots} <Wearable>"
                        )
                    if attrs.get("hidelimb", "").lower() != "true":
                        err(
                            f"LeftHand/RightHand occlusion regression in {fname} ({arm_id}): '{sname}' ({limb_raw}) "
                            "must set hidelimb='true'"
                        )
                    cond = spr.find("Conditional")
                    cond_mode = cond.attrib.get("mode", "") if cond is not None else ""
                    if cond_mode == "1" or "retracted" in sname.lower():
                        saw_hand_retracted = True
                        if attrs.get("sourcerect", "").replace(" ", "") != "0,0,1,1":
                            err(
                                f"LeftHand/RightHand retracted regression in {fname} ({arm_id}): '{sname}' ({limb_raw}) "
                                f"must set sourcerect='0,0,1,1' (got '{attrs.get('sourcerect', '')}')"
                            )
                    else:
                        saw_hand_extended = True
                        if side_forearm and attrs.get("depthlimb", "").strip() != side_forearm:
                            err(
                                f"LeftHand/RightHand depth regression in {fname} ({arm_id}): '{sname}' ({limb_raw}) "
                                f"must set depthlimb='{side_forearm}' so behind-arm Mode-0 hand stays locked behind body "
                                f"(got '{attrs.get('depthlimb', '')}')"
                            )
                    continue

                if limb not in ("leftforearm", "rightforearm"):
                    continue
                if side_forearm and limb != side_forearm.lower():
                    err(
                        f"LeftForearm/RightForearm parity regression in {fname} ({arm_id}): '{sname}' uses "
                        f"limb='{limb_raw}' inside {w_slots} <Wearable>"
                    )
                seen_sides.add(limb)
                if attrs.get("inheritlimbdepth", "").lower() != "true":
                    err(
                        f"LeftForearm/RightForearm depth regression in {fname} ({arm_id}): '{sname}' ({limb_raw}) "
                        "must set inheritlimbdepth='true' so behind-arm layers stay occluded behind torso/legs"
                    )
                if "relativedepth" in attrs:
                    try:
                        rdepth = float(attrs["relativedepth"])
                    except ValueError:
                        err(
                            f"LeftForearm/RightForearm depth regression in {fname} ({arm_id}): '{sname}' "
                            f"invalid relativedepth='{attrs['relativedepth']}'"
                        )
                    else:
                        if not (-0.001 <= rdepth <= 0.001):
                            err(
                                f"LeftForearm/RightForearm depth regression in {fname} ({arm_id}): '{sname}' ({limb_raw}) "
                                f"relativedepth={rdepth} out of safe range [-0.001, 0.001] (risks bleeding in front of legs/torso)"
                            )
                for lc in spr.findall("LightComponent"):
                    if lc.find("sprite") is not None or lc.find("Sprite") is not None:
                        err(
                            f"LeftForearm/RightForearm light bleed regression in {fname} ({arm_id}): '{sname}' ({limb_raw}) "
                            "<LightComponent> must NOT declare a <sprite> (use <LightTexture> only to prevent post-limb bleed)"
                        )
                if attrs.get("inheritscale", "").lower() != "true" or attrs.get("ignorelimbscale", "").lower() != "true":
                    err(
                        f"Prosthetic alignment regression in {fname} ({arm_id}): '{sname}' ({limb}) "
                        "must set inheritscale='true' ignorelimbscale='true'"
                    )
                try:
                    sc = float(attrs.get("scale", "1.0"))
                except ValueError:
                    err(f"Prosthetic alignment regression in {fname} ({arm_id}): '{sname}' invalid scale='{attrs.get('scale')}'")
                    continue
                orig = _parse_vec2(attrs.get("origin"))
                rect = _parse_rect4(attrs.get("sourcerect"))
                if orig is None or rect is None or rect[3] <= 2.0:
                    err(f"Prosthetic alignment regression in {fname} ({arm_id}): '{sname}' missing/invalid origin or sourcerect")
                    continue
                forearm_sprites.append((sname, limb, sc, orig[0], orig[1], rect[3]))

            if not saw_hand_extended:
                err(
                    f"LeftHand/RightHand occlusion regression in {fname} ({arm_id}): {w_slots} <Wearable> "
                    f"missing extended {side_hand} sprite"
                )
            if arm_id in ("aegis_blade_arm", "aegis_arc_arm") and not saw_hand_retracted:
                err(
                    f"LeftHand/RightHand retracted regression in {fname} ({arm_id}): {w_slots} <Wearable> "
                    f"missing Mode-1 retracted {side_hand} sprite"
                )

        if seen_sides != {"leftforearm", "rightforearm"} or not forearm_sprites:
            err(
                f"Prosthetic alignment regression in {fname} ({arm_id}): expected LeftForearm and RightForearm "
                f"wearable sprites, found sides={sorted(seen_sides)}"
            )
            continue

        ref_name, _, ref_sc, ref_ox, ref_oy, ref_h = forearm_sprites[0]
        for sname, limb, sc, ox, oy, rh in forearm_sprites[1:]:
            if abs(sc - ref_sc) > 1e-4 or abs(ox - ref_ox) > 1e-4 or abs(oy - ref_oy) > 1e-4 or abs(rh - ref_h) > 1e-4:
                err(
                    f"Prosthetic layer drift regression in {fname} ({arm_id}): '{sname}' ({limb}, scale={sc}, "
                    f"origin={ox},{oy}, h={rh:.0f}) does not match '{ref_name}' (scale={ref_sc}, origin={ref_ox},{ref_oy}, h={ref_h:.0f})"
                )

        if not (0.42 <= ref_ox <= 0.50):
            err(
                f"Prosthetic alignment regression in {fname} ({arm_id}): forearm origin.X={ref_ox:.3f} "
                "must stay centered within [0.42, 0.50] to avoid lateral flip offset"
            )

        eff_scale = ref_sc * RAGDOLL_LIMB_SCALE
        prox_px = (1.0 - ref_oy * ref_h) * eff_scale
        dist_px = ((ref_h - 2.0) - ref_oy * ref_h) * eff_scale
        arm_distal_px[arm_id] = dist_px

        if prox_px > RAGDOLL_LEFT_ELBOW_PX:
            err(
                f"Prosthetic elbow gap regression in {fname} ({arm_id}): forearm proximal edge {prox_px:+.2f} px "
                f"fails to cover LeftElbow ({RAGDOLL_LEFT_ELBOW_PX:+.2f} px) [scale={ref_sc}, originY={ref_oy}]"
            )
        min_dist_px = RAGDOLL_HAND_CENTER_PX - 2.0
        if dist_px < min_dist_px:
            err(
                f"Prosthetic wrist gap regression in {fname} ({arm_id}): forearm distal edge {dist_px:+.2f} px "
                f"stops too short of HandCenter ({RAGDOLL_HAND_CENTER_PX:+.2f} px; need >= {min_dist_px:+.2f} px) "
                f"[scale={ref_sc}, originY={ref_oy}]"
            )

    # 2. aegis_energy_blade (MeleeWeapon uses UNSCALED handle1/handle2)
    blade_entry = prosthetic_items.get("aegis_energy_blade")
    if blade_entry is not None and "aegis_blade_arm" in arm_distal_px:
        fname, item_el = blade_entry
        item_attrs = {k.lower(): v for k, v in item_el.attrib.items()}
        item_scale = float(item_attrs.get("scale", "1.0"))
        sp = item_el.find("Sprite")
        mw = item_el.find("MeleeWeapon")
        if sp is not None and mw is not None:
            sp_attrs = {k.lower(): v for k, v in sp.attrib.items()}
            mw_attrs = {k.lower(): v for k, v in mw.attrib.items()}
            mw_slots = {s.strip() for s in mw_attrs.get("slots", "").split(",") if s.strip()}
            if not {"RightHand", "LeftHand"}.issubset(mw_slots):
                err(
                    f"LeftHand/RightHand slot regression in {fname} (aegis_energy_blade): <MeleeWeapon slots='{mw_attrs.get('slots', '')}'> "
                    "must support both RightHand and LeftHand"
                )
            try:
                sp_depth = float(sp_attrs.get("depth", "-1"))
            except ValueError:
                sp_depth = -1.0
            if not (0.5 <= sp_depth <= 0.6):
                err(
                    f"LeftHand occlusion regression in {fname} (aegis_energy_blade): <Sprite depth='{sp_attrs.get('depth', '')}'> "
                    "must lie in [0.5, 0.6] so Item.Draw uses GetHeldItemDepth (~0.139998 on LeftHand)"
                )
            sp_rect = _parse_rect4(sp_attrs.get("sourcerect"))
            sp_orig = _parse_vec2(sp_attrs.get("origin"))
            h1 = _parse_vec2(mw_attrs.get("handle1"))
            h2 = _parse_vec2(mw_attrs.get("handle2"))
            aimpos = _parse_vec2(mw_attrs.get("aimpos"))
            holdangle = float(mw_attrs.get("holdangle", "0"))
            aimangle = float(mw_attrs.get("aimangle", "0"))

            if h1 is None or h2 is None:
                err(f"Prosthetic blade alignment regression in {fname} (aegis_energy_blade): <MeleeWeapon> must define handle1 and handle2")
            else:
                if abs(h1[0] - h2[0]) > 1e-4 or abs(h1[1] - h2[1]) > 1e-4:
                    err(f"Prosthetic blade alignment regression in {fname} (aegis_energy_blade): handle1={h1} must equal handle2={h2} for Left/Right parity")
                if abs(h1[1]) > 1.0:
                    err(f"Prosthetic blade alignment regression in {fname} (aegis_energy_blade): handle1.Y={h1[1]} must stay vertically centered (|Y| <= 1)")
                if abs(holdangle) > 1e-4:
                    err(f"Prosthetic blade kink regression in {fname} (aegis_energy_blade): holdangle={holdangle} must be 0 to keep blade coaxial during idle/swing")

                if sp_rect is not None and sp_orig is not None:
                    rw = sp_rect[2]
                    # MeleeWeapon.Update passes UNSCALED handlePos to AnimController.DoHoldItem
                    rear_rel_item = (1.0 - sp_orig[0] * rw) * item_scale
                    rear_rel_fa = RAGDOLL_HAND_CENTER_PX - h1[0] + rear_rel_item
                    coax_overlap = arm_distal_px["aegis_blade_arm"] - rear_rel_fa
                    if coax_overlap < 6.0:
                        err(
                            f"Prosthetic blade detachment regression in {fname} (aegis_energy_blade): coaxial cuff overlap "
                            f"{coax_overlap:+.2f} px < 6.0 px (forearm ends at {arm_distal_px['aegis_blade_arm']:+.2f} px, "
                            f"blade rear cuff starts at {rear_rel_fa:+.2f} px with unscaled handle1={h1[0]:+.1f})"
                        )
                    collar_rel_fa = RAGDOLL_HAND_CENTER_PX - h1[0] + (0.30 * rw - sp_orig[0] * rw) * item_scale
                    collar_clear = collar_rel_fa - arm_distal_px["aegis_blade_arm"]
                    if collar_clear < 2.0:
                        err(
                            f"Prosthetic blade occlusion regression in {fname} (aegis_energy_blade): emitter collar clearance "
                            f"{collar_clear:+.2f} px < 2.0 px ahead of forearm tip (occluded on RightArm)"
                        )

                if aimpos is not None:
                    hp = math.radians(45.0)
                    item_rot = math.radians(45.0 + holdangle + 45.0 + aimangle)
                    tx = aimpos[0] * math.cos(hp) - aimpos[1] * math.sin(hp) + h1[0] * math.cos(item_rot) - h1[1] * math.sin(item_rot)
                    ty = aimpos[0] * math.sin(hp) + aimpos[1] * math.cos(hp) + h1[0] * math.sin(item_rot) + h1[1] * math.cos(item_rot)
                    for side_label, fore_len in (("LeftArm", RAGDOLL_FOREARM_LEN_L), ("RightArm", RAGDOLL_FOREARM_LEN_R)):
                        fa_ang = _solve_hand_ik_forearm_angle(tx, ty, RAGDOLL_UPPER_ARM_LEN, fore_len)
                        bend_deg = abs(_wrap_angle_deg(item_rot - fa_ang))
                        if bend_deg > 10.0:
                            err(
                                f"Prosthetic blade windup kink regression in {fname} (aegis_energy_blade, {side_label}): "
                                f"RMB aim wrist bend {bend_deg:.1f} deg > 10.0 deg (aimpos={aimpos}, handle1={h1}, holdangle={holdangle}, aimangle={aimangle})"
                            )

    # 3. aegis_arc_emitter (Holdable uses SCALED handle1/handle2 * item.Scale)
    arc_entry = prosthetic_items.get("aegis_arc_emitter")
    if arc_entry is not None and "aegis_arc_arm" in arm_distal_px:
        fname, item_el = arc_entry
        item_attrs = {k.lower(): v for k, v in item_el.attrib.items()}
        item_scale = float(item_attrs.get("scale", "1.0"))
        sp = item_el.find("Sprite")
        lc = item_el.find("LightComponent")
        lc_sp = None
        if lc is not None:
            lc_sp = lc.find("sprite")
            if lc_sp is None:
                lc_sp = lc.find("Sprite")
        hold = item_el.find("Holdable")
        rw_el = item_el.find("RangedWeapon")

        sp_orig = _parse_vec2(sp.attrib.get("origin")) if sp is not None else None
        sp_rect = _parse_rect4(sp.attrib.get("sourcerect")) if sp is not None else None
        lc_orig = _parse_vec2(lc_sp.attrib.get("origin")) if lc_sp is not None else None

        if sp_orig is None or abs(sp_orig[0] - 0.5) > 1e-4 or abs(sp_orig[1] - 0.5) > 1e-4:
            err(
                f"Prosthetic arc origin regression in {fname} (aegis_arc_emitter): <Sprite> must set origin='0.5,0.5' "
                f"for symmetric flip & 1:1 barrel alignment (got '{sp.attrib.get('origin') if sp is not None else None}')"
            )
        if sp is not None:
            sp_depth_raw = sp.attrib.get("depth", sp.attrib.get("Depth", ""))
            try:
                sp_depth = float(sp_depth_raw)
            except ValueError:
                sp_depth = -1.0
            if not (0.5 <= sp_depth <= 0.6):
                err(
                    f"LeftHand occlusion regression in {fname} (aegis_arc_emitter): <Sprite depth='{sp_depth_raw}'> "
                    "must lie in [0.5, 0.6] so Item.Draw uses GetHeldItemDepth (~0.139998 on LeftHand)"
                )
        if lc_orig is None or abs(lc_orig[0] - 0.5) > 1e-4 or abs(lc_orig[1] - 0.5) > 1e-4:
            err(
                f"Prosthetic arc origin regression in {fname} (aegis_arc_emitter): <LightComponent><sprite> must set origin='0.5,0.5' "
                f"(got '{lc_sp.attrib.get('origin') if lc_sp is not None else None}')"
            )

        if hold is None:
            err(f"Prosthetic arc alignment regression in {fname} (aegis_arc_emitter): missing <Holdable>")
        else:
            h_attrs = {k.lower(): v for k, v in hold.attrib.items()}
            h_slots = {s.strip() for s in h_attrs.get("slots", "").split(",") if s.strip()}
            if not {"RightHand", "LeftHand"}.issubset(h_slots):
                err(
                    f"LeftHand/RightHand slot regression in {fname} (aegis_arc_emitter): <Holdable slots='{h_attrs.get('slots', '')}'> "
                    "must support both RightHand and LeftHand"
                )
            h1 = _parse_vec2(h_attrs.get("handle1"))
            h2 = _parse_vec2(h_attrs.get("handle2"))
            aimpos = _parse_vec2(h_attrs.get("aimpos"))
            holdpos = _parse_vec2(h_attrs.get("holdpos"))
            holdangle = float(h_attrs.get("holdangle", "0"))

            if h1 is None or h2 is None:
                err(f"Prosthetic arc alignment regression in {fname} (aegis_arc_emitter): <Holdable> must define handle1 and handle2")
            else:
                if abs(h1[0] - h2[0]) > 1e-4 or abs(h1[1] - h2[1]) > 1e-4:
                    err(f"Prosthetic arc alignment regression in {fname} (aegis_arc_emitter): handle1={h1} must equal handle2={h2} for Left/Right parity")
                if abs(h1[1]) > 1e-4:
                    err(f"Prosthetic arc alignment regression in {fname} (aegis_arc_emitter): handle1.Y={h1[1]} must be 0 to stay coaxial with forearm")

                eff_hx = h1[0] * item_scale
                eff_hy = h1[1] * item_scale
                if sp_rect is not None and sp_orig is not None:
                    rw = sp_rect[2]
                    rear_rel_item = (1.0 - sp_orig[0] * rw) * item_scale
                    rear_rel_fa = RAGDOLL_HAND_CENTER_PX - eff_hx + rear_rel_item
                    coax_overlap = arm_distal_px["aegis_arc_arm"] - rear_rel_fa
                    if coax_overlap < 6.0:
                        err(
                            f"Prosthetic arc detachment regression in {fname} (aegis_arc_emitter): coaxial cuff overlap "
                            f"{coax_overlap:+.2f} px < 6.0 px (forearm ends at {arm_distal_px['aegis_arc_arm']:+.2f} px, "
                            f"arc rear cuff starts at {rear_rel_fa:+.2f} px with scaled handle1={eff_hx:+.1f})"
                        )

                if aimpos is not None:
                    for side_label, fore_len in (("LeftArm", RAGDOLL_FOREARM_LEN_L), ("RightArm", RAGDOLL_FOREARM_LEN_R)):
                        fa_ang = _solve_hand_ik_forearm_angle(aimpos[0] + eff_hx, aimpos[1] + eff_hy, RAGDOLL_UPPER_ARM_LEN, fore_len)
                        bend_deg = abs(_wrap_angle_deg(0.0 - fa_ang))
                        if bend_deg > 15.0:
                            err(
                                f"Prosthetic arc aim kink regression in {fname} (aegis_arc_emitter, {side_label}): "
                                f"aim wrist bend {bend_deg:.1f} deg > 15.0 deg (aimpos={aimpos}, scaledHandle=({eff_hx:.1f},{eff_hy:.1f}))"
                            )

                if holdpos is not None:
                    ha = math.radians(holdangle)
                    tx = (holdpos[0] + eff_hx) * math.cos(ha) - (holdpos[1] + eff_hy) * math.sin(ha)
                    ty = (holdpos[0] + eff_hx) * math.sin(ha) + (holdpos[1] + eff_hy) * math.cos(ha)
                    for side_label, fore_len in (("LeftArm", RAGDOLL_FOREARM_LEN_L), ("RightArm", RAGDOLL_FOREARM_LEN_R)):
                        fa_ang = _solve_hand_ik_forearm_angle(tx, ty, RAGDOLL_UPPER_ARM_LEN, fore_len)
                        bend_deg = abs(_wrap_angle_deg(ha - fa_ang))
                        if bend_deg > 15.0:
                            err(
                                f"Prosthetic arc hold kink regression in {fname} (aegis_arc_emitter, {side_label}): "
                                f"idle hold wrist bend {bend_deg:.1f} deg > 15.0 deg (holdpos={holdpos}, holdangle={holdangle})"
                            )

        if rw_el is not None:
            rw_attrs = {k.lower(): v for k, v in rw_el.attrib.items()}
            bpos = _parse_vec2(rw_attrs.get("barrelpos"))
            if bpos is None:
                err(f"Prosthetic arc barrel regression in {fname} (aegis_arc_emitter): <RangedWeapon> missing valid barrelpos")
            else:
                tx_barrel = bpos[0] * item_scale
                if not (25.0 <= tx_barrel <= 29.0) or abs(bpos[1]) > 1.0:
                    err(
                        f"Prosthetic arc barrel regression in {fname} (aegis_arc_emitter): TransformedBarrelPos.X={tx_barrel:.2f} px "
                        f"must lie in [25.0, 29.0] px with |barrelpos.Y| <= 1.0 (got barrelpos={bpos})"
                    )
                if sp_rect is not None and sp_orig is not None:
                    prong_center_x = (0.94 * sp_rect[2] - sp_orig[0] * sp_rect[2]) * item_scale
                    if abs(tx_barrel - prong_center_x) > 2.5:
                        err(
                            f"Prosthetic arc muzzle mismatch in {fname} (aegis_arc_emitter): TransformedBarrelPos.X={tx_barrel:.2f} px "
                            f"drifts {abs(tx_barrel - prong_center_x):.2f} px from visual emitter prongs ({prong_center_x:.2f} px)"
                        )


def validate_csharp_localization_keys(
    repo_root: Path,
    text_keys: set[str],
    text_values: dict[str, str],
    err: Callable[[str], None],
) -> None:
    """
    Scan all non-test C# files under src/ for GetLoc*, TextManager.Get*, and mod-prefixed
    localization string literals, verifying:
      1. Every referenced key exists in mod/Content/Texts/English.xml (or explicit vanilla allowlist).
      2. Every [placeholder] substituted by GetLocWithVar*, TextManager.GetWithVariable*, or chained
         .Replace("[...]", ...) exists in the corresponding English.xml entry, and vice versa.
    """
    src_dir = repo_root / "src"
    if not src_dir.is_dir():
        return

    comment_or_string_re = re.compile(r'"(?:\\.|[^"\\])*"|//[^\n]*|/\*[\s\S]*?\*/')

    def strip_cs_comments(code: str) -> str:
        def repl(m: re.Match[str]) -> str:
            tok = m.group(0)
            if tok.startswith('"'):
                return tok
            return "\n" * tok.count("\n")

        return comment_or_string_re.sub(repl, code)

    direct_call_re = re.compile(
        r'\b(?P<fn>GetLocWithThreeVars|GetLocWithVars|GetLocWithVar|GetLoc|'
        r'TextManager\.GetWithVariables|TextManager\.GetWithVariable|TextManager\.Get)\s*\('
    )
    mod_prefix_lit_re = re.compile(
        r'"((?:shield\.ui\.|shield\.tooltip\.|shield\.hud\.|shield\.periscope\.|shield\.turretaddon\.|aegis\.retrofit\.|aegis\.notify\.|aegis\.setting\.)[A-Za-z0-9_.-]+)"'
    )
    placeholder_lit_re = re.compile(r'"(\[[A-Za-z0-9_]+\])"')
    replace_chain_re = re.compile(r'\.Replace\s*\(\s*"(\[[A-Za-z0-9_]+\])"')
    single_bracket_placeholder_re = re.compile(r'(?<!\[)(\[[A-Za-z0-9_]+\])(?!\])')

    def extract_balanced_call_args(text: str, open_paren_idx: int) -> tuple[str, int]:
        depth = 0
        in_str = False
        esc = False
        i = open_paren_idx
        n = len(text)
        while i < n:
            ch = text[i]
            if in_str:
                if esc:
                    esc = False
                elif ch == "\\":
                    esc = True
                elif ch == '"':
                    in_str = False
            else:
                if ch == '"':
                    in_str = True
                elif ch == "(":
                    depth += 1
                elif ch == ")":
                    depth -= 1
                    if depth == 0:
                        return text[open_paren_idx + 1 : i], i + 1
            i += 1
        return text[open_paren_idx + 1 :], n

    checked_keys: set[str] = set()
    vars_used_by_key: dict[str, set[str]] = {}

    for cs_path in sorted(src_dir.rglob("*.cs")):
        if "Tests" in cs_path.parts:
            continue
        rel_cs = cs_path.relative_to(repo_root)
        raw = cs_path.read_text(encoding="utf-8", errors="ignore")
        cleaned = strip_cs_comments(raw)

        # 1. Direct GetLoc* / TextManager.Get* calls with string-literal keys
        for m in direct_call_re.finditer(cleaned):
            fn = m.group("fn")
            args_str, end_idx = extract_balanced_call_args(cleaned, m.end() - 1)
            first_arg_m = re.match(r'\s*"([^"]+)"', args_str)
            if not first_arg_m:
                continue
            key_raw = first_arg_m.group(1)
            key_lower = key_raw.lower()
            line_no = cleaned.count("\n", 0, m.start()) + 1

            if key_lower in VANILLA_BAROTRAUMA_LOC_KEYS:
                continue
            checked_keys.add(key_lower)
            if key_lower not in text_keys or not text_values.get(key_lower):
                err(
                    f"C# localization drift in {rel_cs}:{line_no}: {fn}(\"{key_raw}\") "
                    "references missing or empty key in mod/Content/Texts/English.xml"
                )
                continue

            # Extract [placeholder] tokens passed to var helpers or chained .Replace(...)
            rest_args = args_str[first_arg_m.end() :]
            used_vars: set[str] = set()
            if fn in (
                "GetLocWithVar",
                "GetLocWithVars",
                "GetLocWithThreeVars",
                "TextManager.GetWithVariable",
                "TextManager.GetWithVariables",
            ):
                used_vars.update(placeholder_lit_re.findall(rest_args))
            tail = cleaned[end_idx : end_idx + 260]
            tail_stmt = tail.split(";", 1)[0]
            used_vars.update(replace_chain_re.findall(tail_stmt))

            if used_vars:
                vars_used_by_key.setdefault(key_lower, set()).update(used_vars)
                xml_val = text_values[key_lower]
                for var_tok in sorted(used_vars):
                    if var_tok not in xml_val:
                        err(
                            f"C# placeholder mismatch in {rel_cs}:{line_no}: {fn}(\"{key_raw}\") "
                            f"substitutes '{var_tok}', which is missing from English.xml <{key_raw}>"
                        )

        # 2. Mod-prefixed localization string literals (catches helper indirections like CreateCardinalAimButton / NotifyPlayer)
        for lm in mod_prefix_lit_re.finditer(cleaned):
            key_raw = lm.group(1)
            key_lower = key_raw.lower()
            line_no = cleaned.count("\n", 0, lm.start()) + 1
            if key_lower in VANILLA_BAROTRAUMA_LOC_KEYS:
                continue
            checked_keys.add(key_lower)
            if key_lower not in text_keys or not text_values.get(key_lower):
                err(
                    f"C# localization drift in {rel_cs}:{line_no}: literal \"{key_raw}\" "
                    "not found (or empty) in mod/Content/Texts/English.xml"
                )

    # 3. Reverse check: any single-bracket [placeholder] in English.xml for a C#-checked key must be substituted by C#
    for key_lower in sorted(checked_keys):
        if key_lower not in text_values:
            continue
        xml_placeholders = set(single_bracket_placeholder_re.findall(text_values[key_lower]))
        if not xml_placeholders:
            continue
        supplied = vars_used_by_key.get(key_lower, set())
        missing_in_cs = sorted(xml_placeholders - supplied)
        if missing_in_cs:
            err(
                f"C# placeholder mismatch for English.xml <{key_lower}>: XML defines placeholder(s) "
                f"{missing_in_cs} that are never substituted by C# GetLocWithVar*/.Replace()"
            )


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

        modicon_raw = fl_attrs_ci.get("modicon", "").strip()
        if modicon_raw != "%ModDir%/Content/icon.png":
            err(
                f"filelist.xml must set modicon='%ModDir%/Content/icon.png' for Mod Menu/Workshop branding, "
                f"got '{modicon_raw}'"
            )
        elif not case_sensitive_exists(mod_dir, "Content/icon.png"):
            err("filelist.xml modicon references missing (or wrong-case) file: %ModDir%/Content/icon.png")

        asm_entries = {a.attrib.get("file", "") for a in fl_root.findall("ItemAssembly")}
        for expected_asm in sorted(EXPECTED_ITEM_ASSEMBLIES):
            if expected_asm not in asm_entries:
                err(f"filelist.xml missing <ItemAssembly file='{expected_asm}' /> under Base Content")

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
                if dep_cond == "homeandharbor":
                    saw_eq_hh = True

        for fg in fl_root.findall("FileGroup"):
            cond = fg.find("Conditional")
            if cond is not None and cond.attrib.get("dependencies") == "homeandharbor":
                for child in fg:
                    if child.tag != "Conditional":
                        dlc_content_types.append(child.tag)

        base_item_entries = [i.attrib.get("file", "") for i in fl_root.findall("Item")]
        if "%ModDir%/Content/Items/ShieldBlueprints.xml" not in base_item_entries:
            err("filelist.xml missing <Item file='%ModDir%/Content/Items/ShieldBlueprints.xml' /> under Base Content")
        if (mod_dir / "Content/Standalone/ShieldTalents_Standalone.xml").exists():
            err("Retired standalone talent override still present: mod/Content/Standalone/ShieldTalents_Standalone.xml must be removed")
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
        mod_dir / "Content/Items/ShieldBlueprints.xml",
        mod_dir / "Content/DLC_HomeAndHarbor/ShieldCatalogBlueprints.xml",
    ]
    prosthetic_items: dict[str, tuple[str, ET.Element]] = {}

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
                for req_skill in fab.findall("RequiredSkill"):
                    skill_id = req_skill.attrib.get("identifier", "<unnamed>")
                    raw_lvl = req_skill.attrib.get("level", "")
                    try:
                        lvl_val = float(raw_lvl)
                    except ValueError:
                        err(
                            f"Fabricator skill regression in {rel_str} ({iid}): <RequiredSkill identifier='{skill_id}'> "
                            f"has non-numeric level='{raw_lvl}'"
                        )
                    else:
                        if lvl_val < 0.0 or lvl_val > 80.0:
                            err(
                                f"Barotrauma quality-inversion bug guard in {rel_str} ({iid}): "
                                f"<RequiredSkill identifier='{skill_id}' level='{raw_lvl}'> must lie in [0, 80] "
                                "(vanilla Fabricator.GetFabricatedItemQuality inverts +2 quality at level >= 84 and divides by zero at 100)"
                            )

            is_item_prefab = root.tag == "Items"

            if is_item_prefab:
                fab_children = [c for c in item_el if c.tag.lower() == "fabricate"]
                quality_children = [c for c in item_el if c.tag.lower() == "quality"]
                if fab_children and not quality_children:
                    err(
                        f"Craftable quality regression in {rel_str} ({iid}): <Item> with <Fabricate> "
                        "must declare a <Quality> block (empty <Quality /> allowed)"
                    )
                for q_el in quality_children:
                    seen_stat_types: set[str] = set()
                    for qs in q_el:
                        qs_tag_ci = qs.tag.lower()
                        if qs_tag_ci not in ("qualitystat", "stattype", "statvalue"):
                            err(
                                f"Invalid <Quality> child <{qs.tag}> in {rel_str} ({iid}): "
                                "expected <QualityStat stattype='...' value='...' />"
                            )
                            continue
                        qs_attrs_ci = {k.lower(): v for k, v in qs.attrib.items()}
                        raw_stat_type = qs_attrs_ci.get("stattype", "").strip()
                        stat_type_ci = raw_stat_type.lower()
                        if stat_type_ci not in VALID_BARO_QUALITY_STAT_TYPES:
                            err(
                                f"Invalid Barotrauma Quality.StatType '{raw_stat_type}' in {rel_str} ({iid}): "
                                "must match one of Barotrauma 1.15.41.0's 11 Quality.StatType enum members"
                            )
                        elif stat_type_ci in seen_stat_types:
                            err(
                                f"Duplicate <QualityStat stattype='{raw_stat_type}'> in {rel_str} ({iid})"
                            )
                        else:
                            seen_stat_types.add(stat_type_ci)
                        raw_val = qs_attrs_ci.get("value")
                        if raw_val is None:
                            err(
                                f"Missing 'value' attribute on <{qs.tag} stattype='{raw_stat_type}'> "
                                f"in {rel_str} ({iid}) (Barotrauma Quality.ctor reads 'value', defaulting to 0)"
                            )
                        else:
                            try:
                                val_f = float(raw_val)
                            except ValueError:
                                err(
                                    f"Non-numeric <{qs.tag} stattype='{raw_stat_type}' value='{raw_val}'> "
                                    f"in {rel_str} ({iid})"
                                )
                            else:
                                if not math.isfinite(val_f) or val_f <= 0.0:
                                    err(
                                        f"Invalid <{qs.tag} stattype='{raw_stat_type}' value='{raw_val}'> "
                                        f"in {rel_str} ({iid}): must be a finite float > 0 "
                                        "(prevents Barotrauma Quality.AddTooltipInfo early-exit break when rounded % == 0)"
                                    )

            item_attrs_ci = {k.lower(): v for k, v in item_el.attrib.items()}
            item_tags_ci = {t.strip().lower() for t in item_attrs_ci.get("tags", "").split(",") if t.strip()}
            is_exterior_mountable = is_item_prefab and ("aegis_exterior_mountable" in item_tags_ci)
            has_valid_exterior_holdable = False

            for hold in item_el.findall("Holdable"):
                attrs_ci = {k.lower(): v for k, v in hold.attrib.items()}
                is_attachable = attrs_ci.get("attachable", "").lower() == "true"
                is_reattachable = attrs_ci.get("reattachable", "true").lower() != "false"
                if is_attachable:
                    if not attrs_ci.get("msgwhendropped"):
                        err(
                            f"Bug 1D regression in {rel_str} ({iid}): <Holdable attachable='true'> "
                            "must set MsgWhenDropped='ItemMsgPickUpSelect'"
                        )
                    if is_item_prefab and is_reattachable:
                        # Vanilla Barotrauma routes Hold RMB + Click LMB to Holdable.Use ONLY when isshootable='true'
                        if item_attrs_ci.get("isshootable", "").lower() != "true":
                            err(
                                f"Attachable input regression in {rel_str} ({iid}): reattachable <Holdable attachable='true'> "
                                "requires <Item isshootable='true'> so Hold RMB + Click LMB invokes Holdable.Use"
                            )
                        if attrs_ci.get("aimable", "").lower() != "true":
                            err(
                                f"Attachable aim regression in {rel_str} ({iid}): reattachable <Holdable attachable='true'> "
                                "must set aimable='true'"
                            )
                        aimpos_val = _parse_vec2(attrs_ci.get("aimpos"))
                        if aimpos_val is None or (abs(aimpos_val[0]) < 1e-4 and abs(aimpos_val[1]) < 1e-4):
                            err(
                                f"Attachable aimpos regression in {rel_str} ({iid}): reattachable <Holdable attachable='true'> "
                                f"must set a non-empty non-zero aimpos (got '{attrs_ci.get('aimpos', '')}')"
                            )
                if is_exterior_mountable and is_attachable and attrs_ci.get("reattachable", "").lower() == "true":
                    has_valid_exterior_holdable = True

            if is_exterior_mountable:
                if item_attrs_ci.get("isshootable", "").lower() != "true":
                    err(
                        f"Exterior mount regression in {rel_str} ({iid}): item tagged 'aegis_exterior_mountable' "
                        "must set isshootable='true'"
                    )
                if not has_valid_exterior_holdable:
                    err(
                        f"Exterior mount regression in {rel_str} ({iid}): item tagged 'aegis_exterior_mountable' "
                        "must define <Holdable attachable='true' reattachable='true'>"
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
            if iid in ("aegis_prosthetic_arm", "aegis_blade_arm", "aegis_arc_arm", "aegis_energy_blade", "aegis_arc_emitter"):
                prosthetic_items[iid] = (ipath.name, item)
            if item.find("SwappableItem") is not None:
                swappable_item_ids.add(iid)
            fab = item.find("Fabricate")
            if fab is not None and fab.attrib.get("requiresrecipe", "").lower() == "true":
                recipe_required_item_ids.add(iid)

            # Focus Mode & power_load_out ConnectionPanel pin regression checks
            if iid in HARDWARE_ONLY_SUB_SHIELDS:
                cp_sub = item.find("ConnectionPanel")
                if cp_sub is None:
                    err(f"{ipath.name} ({iid}) missing <ConnectionPanel>")
                else:
                    out_pin_map = {p.attrib.get("name", ""): p.attrib.get("displayname", "") for p in cp_sub.findall("output")}
                    if "power_load_out" not in out_pin_map:
                        err(f"Scope B pin regression in {ipath.name} ({iid}): missing <output name='power_load_out' displayname='connection.powerloadout' />")
                    elif out_pin_map["power_load_out"] != "connection.powerloadout":
                        err(
                            f"Scope B pin regression in {ipath.name} ({iid}): power_load_out displayname "
                            f"must be 'connection.powerloadout', got '{out_pin_map['power_load_out']}'"
                        )

            if iid in HOLDABLE_SUB_ITEMS_REQUIRING_PREFERRED_CONTAINER:
                if item.find("PreferredContainer") is None:
                    err(
                        f"Scope B Bot AI regression in {ipath.name} ({iid}): holdable submarine item "
                        "must define <PreferredContainer> so AI crew cleanup can stow unmounted units"
                    )

            if iid in EXTERIOR_NON_AI_REPAIRABLE_SHIELDS:
                rep_ext = item.find("Repairable")
                if rep_ext is None:
                    err(f"Scope B upgrade regression in {ipath.name} ({iid}): missing <Repairable>")
                else:
                    rep_ci = {k.lower(): v for k, v in rep_ext.attrib.items()}
                    if rep_ci.get("ignorebyai", "").lower() != "true":
                        err(
                            f"Scope B Bot AI regression in {ipath.name} ({iid}): exterior hull shield "
                            "<Repairable> must set ignorebyai='true' to prevent suicidal EVA bot repairs"
                        )
                    try:
                        det_spd = float(rep_ci.get("deteriorationspeed", "-1"))
                    except ValueError:
                        det_spd = -1.0
                    if det_spd != 0.0:
                        err(
                            f"Scope B Bot AI regression in {ipath.name} ({iid}): exterior hull shield "
                            f"<Repairable> must set deteriorationspeed='0' (got '{rep_ci.get('deteriorationspeed', '')}')"
                        )

            if iid in ("subshield_capacitor", "subshield_capacitor_loader"):
                pc_cap = item.find("PowerContainer")
                if pc_cap is None:
                    err(f"{ipath.name} ({iid}) missing <PowerContainer>")
                else:
                    pc_ci = {k.lower(): v for k, v in pc_cap.attrib.items()}
                    min_maxout = 7000.0 if iid == "subshield_capacitor" else 3500.0
                    try:
                        maxout_val = float(pc_ci.get("maxoutput", "0"))
                    except ValueError:
                        maxout_val = 0.0
                    if maxout_val < min_maxout:
                        err(
                            f"Scope B P0-4 regression in {ipath.name} ({iid}): <PowerContainer maxoutput='{maxout_val}'> "
                            f"must be >= {min_maxout:.0f} kW so Heavy Core / Bastion peaks never brown out"
                        )

            if iid == "aegis_directional_shield":
                req_aim_buckler = item.attrib.get("RequireAimToUse", item.attrib.get("requireaimtouse", "")).lower()
                if req_aim_buckler != "true":
                    err(
                        f"Scope B P0-8 regression in {ipath.name} ({iid}): must set RequireAimToUse='True' "
                        "so dual-wielding a 1H sidearm never fires unintended buckler melee bashes"
                    )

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
                        for dead_pin in ("shield_hp_in", "hit_detected_in"):
                            if dead_pin in in_pins:
                                err(f"Dead console pin regression in {ipath.name} ({iid}): unexpected removed <input name='{dead_pin}' />")
                        for dead_pin in ("set_state_out", "focus_mode_out", "overcharge_out", "angle_out"):
                            if dead_pin in out_pins:
                                err(f"Dead console pin regression in {ipath.name} ({iid}): unexpected removed <output name='{dead_pin}' />")

            # Option 3 docked personal shield HUD: wearable personal shields must NOT carry legacy
            # <CustomInterface> shells (prevents top-left panel regressions and phantom hand-carried strips;
            # sanctuary_dome_projector and subshield_console retain their <CustomInterface> panels).
            wearable_personal_shields_no_ci = {
                "aegis_directional_shield",
                "aegis_prosthetic_arm",
                "helios_personal_shield",
                "aegis_combat_divingsuit",
                "aegis_abyss_divingsuit",
                "vanguard_phase_harness",
            }
            if iid in wearable_personal_shields_no_ci:
                if item.find("CustomInterface") is not None:
                    err(
                        f"Personal shield HUD regression in {ipath.name} ({iid}): "
                        "wearable personal shields must NOT define <CustomInterface> "
                        "(managed by PersonalShieldDockedHud and keybinds)"
                    )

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
                dome_rep = item.find("Repairable")
                if dome_rep is None:
                    err(
                        f"Scope B P0-7 regression in {ipath.name} ({iid}): sanctuary_dome_projector "
                        "must define <Repairable> so wired wear/EMP/stray shots cannot permanently brick it"
                    )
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
                    if ic_ci.get("removecontaineditemsondeconstruct", "").lower() != "false":
                        err(
                            f"Scope B prosthetic regression in {ipath.name} ({iid}): parent <ItemContainer> "
                            "must set removecontaineditemsondeconstruct='false' so fuel rods aren't silently destroyed on deconstruct"
                        )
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
                        rw_ci = {k.lower(): v for k, v in rw.attrib.items()}
                        if rw_ci.get("combatpriority", "") != "0":
                            err(
                                f"Scope B Bot AI regression in {ipath.name} ({iid}): <RangedWeapon> must set "
                                f"combatPriority='0' so AI crew do not stall looking for 'aegis_no_projectile' ammo "
                                f"(got '{rw_ci.get('combatpriority', '')}')"
                            )
                        reqs = rw.findall("RequiredItems") + rw.findall("RequiredItem")
                        if not any(
                            "reactorfuel" in r.attrib.get("items", "").lower()
                            and r.attrib.get("excludebroken", "").lower() == "true"
                            for r in reqs
                        ):
                            err(f"Prosthetic child regression in {ipath.name} ({iid}): <RangedWeapon> must require reactorfuel with excludebroken='true'")
            elif iid in ("aegis_combat_divingsuit", "aegis_abyss_divingsuit"):
                is_abyss = (iid == "aegis_abyss_divingsuit")
                expected_bot_prio = 0.85 if is_abyss else 1.5
                try:
                    actual_bot_prio = float(item.attrib.get("botpriority", "-1"))
                except ValueError:
                    actual_bot_prio = -1.0
                if abs(actual_bot_prio - expected_bot_prio) > 1e-4:
                    err(
                        f"Scope B Bot AI regression in {ipath.name} ({iid}): botpriority={actual_bot_prio} "
                        f"must equal {expected_bot_prio} so bots do not steal expensive Aegis suits over standard/respawn suits"
                    )
                expected_base_hull_depth = 6300.0 if is_abyss else 5000.0
                wear_depth_vals: list[float] = []
                for se_suit in item.iter("StatusEffect"):
                    se_ci = {k.lower(): v for k, v in se_suit.attrib.items()}
                    if "pressureprotection" in se_ci:
                        try:
                            wear_depth_vals.append(float(se_ci["pressureprotection"]))
                        except ValueError:
                            pass
                if not any(abs(d - expected_base_hull_depth) < 1e-3 for d in wear_depth_vals):
                    err(
                        f"Scope B suit balance regression in {ipath.name} ({iid}): missing base hull "
                        f"PressureProtection='{expected_base_hull_depth:.1f}' (found {wear_depth_vals})"
                    )
                inv_icon = item.find("InventoryIcon")
                if inv_icon is None:
                    inv_icon = item.find("inventoryicon")
                expected_icon_tex = "%ModDir%/Content/Textures/ShieldDivingSuits.png"
                expected_icon_rect = "512,384,128,128" if is_abyss else "512,128,128,128"
                if inv_icon is None:
                    err(f"Diving suit InventoryIcon regression in {ipath.name} ({iid}): missing <InventoryIcon>")
                else:
                    ii_attrs = {k.lower(): v for k, v in inv_icon.attrib.items()}
                    if ii_attrs.get("texture", "") != expected_icon_tex:
                        err(
                            f"Diving suit InventoryIcon regression in {ipath.name} ({iid}): <InventoryIcon texture='{ii_attrs.get('texture', '')}'> "
                            f"must use '{expected_icon_tex}' (vanilla-parity 128x128 bust icon)"
                        )
                    if ii_attrs.get("sourcerect", "").replace(" ", "") != expected_icon_rect:
                        err(
                            f"Diving suit InventoryIcon regression in {ipath.name} ({iid}): <InventoryIcon sourcerect='{ii_attrs.get('sourcerect', '')}'> "
                            f"must be '{expected_icon_rect}' (128x128 bust cell)"
                        )
                    if ii_attrs.get("origin", "").replace(" ", "") != "0.5,0.5":
                        err(
                            f"Diving suit InventoryIcon regression in {ipath.name} ({iid}): <InventoryIcon origin='{ii_attrs.get('origin', '')}'> "
                            "must be '0.5,0.5'"
                        )
                    if "sheetelementsize" in ii_attrs or "sheetindex" in ii_attrs:
                        err(
                            f"Diving suit InventoryIcon regression in {ipath.name} ({iid}): <InventoryIcon> must use explicit 128x128 sourcerect "
                            "rather than 64x64 sheetelementsize/sheetindex"
                        )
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

    # Prosthetic forearm, blade, and arc emitter kinematic & barrel-alignment regression checks
    validate_prosthetic_kinematics(prosthetic_items, err)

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
                        if iid in DEPRECATED_STANDALONE_EMITTER_IDS:
                            if sw_el.attrib.get("canbebought", "").strip().lower() != "false":
                                err(
                                    f"Legacy deprecation regression in Content/Items/{sub_xml_name} ({iid}): "
                                    "legacy standalone emitter <SwappableItem> must set canbebought='false'"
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
                    lc_el = item_el.find("LightComponent")
                    if lc_el is None:
                        err(f"Breach-Seal visual regression in {sub_xml_name} ({iid}): missing <LightComponent>")
                    else:
                        if lc_el.attrib.get("alphablend", "").lower() != "true":
                            err(f"Breach-Seal visual regression in {sub_xml_name} ({iid}): <LightComponent> must set alphablend='true'")
                        raw_lc = lc_el.attrib.get("lightcolor", "").strip()
                        try:
                            lc_parts = [int(float(v.strip())) for v in raw_lc.split(",")]
                            if len(lc_parts) < 3 or not (lc_parts[0] >= 240 and lc_parts[1] >= 240 and lc_parts[2] >= 240 and abs(lc_parts[0] - lc_parts[1]) <= 8 and abs(lc_parts[1] - lc_parts[2]) <= 8):
                                err(
                                    f"Breach-Seal visual regression in {sub_xml_name} ({iid}): <LightComponent lightcolor='{raw_lc}'> "
                                    "must use neutral-white fallback RGB >= 240 so Traffic-Light tinting works cleanly"
                                )
                        except ValueError:
                            err(f"Breach-Seal visual regression in {sub_xml_name} ({iid}): invalid lightcolor='{raw_lc}'")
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
    if not (repo_root / "BuildData.props").is_file():
        repo_root = Path(__file__).resolve().parent.parent

    # GAME_VERSION parity check across BuildData.props, mod/filelist.xml, build_tutorial_sub.py, build_and_test.sh
    _, gv_errors = check_game_version_parity(repo_root, mod_dir=mod_dir)
    for gve in gv_errors:
        err(gve)

    hud_cs_files = sorted((repo_root / "src/Client").glob("ShieldInterfaceHud*.cs"))
    for hud_cs_path in hud_cs_files:
        hud_cs_text = hud_cs_path.read_text(encoding="utf-8")
        hud_rel = hud_cs_path.relative_to(repo_root)
        digital_font_count = hud_cs_text.count("GUIStyle.DigitalFont")
        if digital_font_count > 0:
            err(
                f"UI typography regression in {hud_rel}: found {digital_font_count} "
                "occurrence(s) of 'GUIStyle.DigitalFont' (must be 0; use SubHeadingFont/Font/SmallFont)"
            )
        for forbidden_hud_tok in (
            "shield.ui.target.allgrid",
            "shield.ui.target.allgridfmt",
            "RefreshConsoleAllGrid",
            "FormatAllGridLabel",
        ):
            if forbidden_hud_tok in hud_cs_text:
                err(
                    f"Removed All-Grid console regression in {hud_rel}: "
                    f"forbidden token '{forbidden_hud_tok}' must not appear"
                )
        if re.search(r"\ball[\s-]+grid\b", hud_cs_text, re.IGNORECASE):
            err(
                f"Removed All-Grid console regression in {hud_rel}: "
                "found forbidden 'All Grid' reference (console must operate strictly per-unit)"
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
                if inc_tip != "-6":
                    err(
                        f"Upgrade tooltip sign regression in ShieldUpgradeModules.xml ({mid}): "
                        f"increaseontooltip='{inc_tip}' must be '-6'"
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
        if gr_el is not None:
            # Breach-Seal balance & capping regression guards on <GlobalRules>
            validate_breachseal_balance(
                gr_el,
                "<GlobalRules>",
                (
                    ("BreachSealRadiusPx", 120.0, 320.0),
                    ("BreachSealFloodReduction", 0.30, 0.80),
                    ("BreachSealMaxSealedBreaches", 1.0, 4.0),
                ),
                "BreachSealSameRoomOnly",
                err,
            )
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
                if sid not in item_ids and not (group_tag == "SubmarineShields" and sid in VIRTUAL_TURRET_ADDON_SHIELD_IDS):
                    err(f"ShieldDefinitions.xml <{group_tag}> references unknown item '{sid}'")
                if group_tag == "SubmarineShields" and sid in VIRTUAL_TURRET_ADDON_SHIELD_IDS:
                    expected_mount = "TurretAddonSmall" if sid == "aegis_turret_addon_small" else "TurretAddonLarge"
                    if sh.attrib.get("mount", "") != expected_mount:
                        err(f"Turret addon regression: ShieldDefinitions.xml '{sid}' must set mount='{expected_mount}'")
                    if sh.attrib.get("defaultEnabled", "").lower() != "false":
                        err(f"Turret addon regression: ShieldDefinitions.xml '{sid}' must set defaultEnabled='false'")
                    if sh.attrib.get("supportsOvercharge", "").lower() != "false":
                        err(f"Turret addon regression: ShieldDefinitions.xml '{sid}' must set supportsOvercharge='false'")
                    if sh.attrib.get("supportsSteering", "").lower() != "true":
                        err(f"Turret addon regression: ShieldDefinitions.xml '{sid}' must set supportsSteering='true'")
                if "defaultEnabled" not in sh.attrib:
                    err(f"ShieldDefinitions.xml <{group_tag}> '{sid}' missing defaultEnabled attribute")
                if group_tag == "PersonalShields":
                    if sid in ("aegis_directional_shield", "aegis_prosthetic_arm"):
                        if sh.attrib.get("autoActivateOnAim", "").lower() != "true":
                            err(f"Bug #7 regression: ShieldDefinitions.xml '{sid}' must set autoActivateOnAim='true'")
                    if sid == "aegis_directional_shield":
                        raw_speed = sh.attrib.get("aimMoveSpeedMultiplier")
                        if raw_speed is None:
                            err(f"Directional shield regression: ShieldDefinitions.xml '{sid}' missing aimMoveSpeedMultiplier")
                        else:
                            try:
                                speed_val = float(raw_speed)
                                if not (0.50 <= speed_val <= 1.00):
                                    err(
                                        f"Directional shield regression: ShieldDefinitions.xml '{sid}' "
                                        f"aimMoveSpeedMultiplier={speed_val} out of range (0.50..1.00)"
                                    )
                            except ValueError as exc:
                                err(
                                    f"Directional shield regression: ShieldDefinitions.xml '{sid}' "
                                    f"invalid float for aimMoveSpeedMultiplier: {exc}"
                                )
                    if sid == "aegis_prosthetic_arm":
                        for req_bool in ("oneWayFriendlyFire", "protectAlliesInArc"):
                            if sh.attrib.get(req_bool, "").lower() != "true":
                                err(
                                    f"Heavy Bulwark regression: ShieldDefinitions.xml '{sid}' must set {req_bool}='true'"
                                )
                        if sh.attrib.get("immobilizeWhileProjecting", "").lower() != "false":
                            err(
                                f"Heavy Bulwark regression: ShieldDefinitions.xml '{sid}' must set immobilizeWhileProjecting='false'"
                            )
                        for num_attr, lo, hi in (
                            ("radiusPx", 100.0, 220.0),
                            ("arcWidthDeg", 140.0, 200.0),
                            ("aimMoveSpeedMultiplier", 0.40, 0.90),
                            ("projectionRampUpSec", 0.10, 1.00),
                        ):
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
                        expected_depth = 7000.0 if sid == "aegis_abyss_divingsuit" else 6000.0
                        try:
                            actual_depth = float(sh.attrib.get("emergencyPressureDepthMeters", "0"))
                            if abs(actual_depth - expected_depth) > 1.0:
                                err(f"Diving suit regression: ShieldDefinitions.xml '{sid}' emergencyPressureDepthMeters={actual_depth} != {expected_depth}")
                        except ValueError as exc:
                            err(f"Diving suit regression: ShieldDefinitions.xml '{sid}' invalid emergencyPressureDepthMeters: {exc}")
                if group_tag == "SubmarineShields" and "activeWearPerSec" not in sh.attrib:
                    err(f"ShieldDefinitions.xml <SubmarineShields> '{sid}' missing activeWearPerSec attribute")
                if group_tag == "SubmarineShields" and sid == "subshield_breachseal":
                    validate_breachseal_balance(
                        sh,
                        f"'{sid}'",
                        (
                            ("sealRadiusPx", 120.0, 320.0),
                            ("floodReduction", 0.30, 0.80),
                            ("maxSealedBreaches", 1.0, 4.0),
                        ),
                        "sameRoomOnly",
                        err,
                    )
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

        # Verify sound fallback parity between ShieldDefinitions.xml and ShieldDefinitions.cs
        validate_sound_fallback_parity(sdef_root, repo_root, err)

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
                elif uitem not in recipe_required_item_ids:
                    err(
                        f"ShieldRecipeUnlocks.xml lists '{uitem}', which does not set requiresrecipe='true' "
                        "(keep TechnologyRecipeUnlock aligned with recipe-gated items)"
                    )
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

    # Verify ShieldTechnologies.xml <Unlock> parity against ShieldRecipeUnlocks, ShieldOutpostSwappables & DlcInteropPatches
    validate_dlc_technology_unlock_parity(
        parsed, mod_dir, repo_root, item_ids, swappable_item_ids, recipe_required_item_ids, err
    )

    # 9. Cross-reference Base Recipe Schematics (ShieldBlueprints.xml) & DLC Data Blueprints
    base_bp_path = mod_dir / "Content/Items/ShieldBlueprints.xml"
    base_blueprint_unlocked_items: set[str] = set()
    blueprint_item_count = 0

    def validate_consumable_blueprint_file(bpath: Path, is_base: bool) -> None:
        nonlocal blueprint_item_count
        if bpath not in parsed:
            if is_base:
                err(f"Missing base blueprint XML file: {bpath.relative_to(mod_dir)}")
            return
        rel_bpath = str(bpath.relative_to(mod_dir))
        for item_el in parsed[bpath].findall("Item"):
            iid = item_el.attrib.get("identifier", "<unnamed>")
            # Skip DLC ItemCatalogBlueprint placement cards (not consumable recipe drives)
            if item_el.find("ItemCatalogBlueprint") is not None:
                continue

            attrs_ci = {k.lower(): v for k, v in item_el.attrib.items()}
            raw_tooltip = attrs_ci.get("unlockedrecipeintooltip")

            unlock_se_attrs: list[str] = []
            for se in item_el.iter("StatusEffect"):
                se_ci = {k.lower(): v for k, v in se.attrib.items()}
                val = se_ci.get("unlockrecipe")
                if val is None:
                    val = se_ci.get("unlockrecipes")
                if val is not None:
                    unlock_se_attrs.append(val)

            if not is_base and raw_tooltip is None and not unlock_se_attrs:
                continue

            blueprint_item_count += 1

            # 1) UnlockedRecipeInToolTip must exist, be non-empty, and use ';' (never ',')
            tooltip_ids: set[str] = set()
            if raw_tooltip is None or not raw_tooltip.strip():
                err(f"Blueprint schema regression in {rel_bpath} ({iid}): missing non-empty UnlockedRecipeInToolTip attribute")
            else:
                if "," in raw_tooltip:
                    err(
                        f"Blueprint delimiter regression in {rel_bpath} ({iid}): UnlockedRecipeInToolTip='{raw_tooltip}' "
                        "must use ';' delimiter (SerializableProperty.ParseStringArray splits strictly on ';', never ',')"
                    )
                tooltip_ids = {tok.strip() for tok in raw_tooltip.split(";") if tok.strip()}

            # 2) StatusEffect unlockrecipe must exist, be non-empty, and use ',' (never ';')
            se_ids: set[str] = set()
            if not unlock_se_attrs:
                err(f"Blueprint schema regression in {rel_bpath} ({iid}): missing <StatusEffect unlockrecipe='...'>")
            else:
                for raw_unlock in unlock_se_attrs:
                    if not raw_unlock.strip():
                        err(f"Blueprint schema regression in {rel_bpath} ({iid}): empty <StatusEffect unlockrecipe=''>")
                        continue
                    if ";" in raw_unlock:
                        err(
                            f"Blueprint delimiter regression in {rel_bpath} ({iid}): <StatusEffect unlockrecipe='{raw_unlock}'> "
                            "must use ',' delimiter (never ';')"
                        )
                    se_ids.update(tok.strip() for tok in raw_unlock.split(",") if tok.strip())

            # 3) Exact set parity between UnlockedRecipeInToolTip and StatusEffect unlockrecipe
            if tooltip_ids and se_ids and tooltip_ids != se_ids:
                err(
                    f"Blueprint parity regression in {rel_bpath} ({iid}): UnlockedRecipeInToolTip={sorted(tooltip_ids)} "
                    f"does not match StatusEffect unlockrecipe={sorted(se_ids)}"
                )

            # 4) Every referenced recipe identifier must exist and declare requiresrecipe="true"
            for rid in sorted(tooltip_ids | se_ids):
                if rid not in item_ids:
                    err(f"Blueprint target regression in {rel_bpath} ({iid}): unknown recipe item identifier '{rid}'")
                elif rid not in recipe_required_item_ids:
                    err(
                        f"Blueprint target regression in {rel_bpath} ({iid}): target item '{rid}' does not set "
                        "requiresrecipe='true' on <Fabricate>"
                    )

            if is_base:
                base_blueprint_unlocked_items.update(se_ids)

    validate_consumable_blueprint_file(base_bp_path, is_base=True)
    validate_consumable_blueprint_file(bp_path, is_base=False)

    # Every requiresrecipe="true" item MUST be unlocked by base outpost blueprints (Standalone + DLC)
    # AND by DLC TechnologyRecipeUnlock when Home & Harbor is active!
    missing_base_blueprint_unlocks = recipe_required_item_ids - base_blueprint_unlocked_items
    if missing_base_blueprint_unlocks:
        err(
            "Items with requiresrecipe='true' missing base blueprint unlock in ShieldBlueprints.xml: "
            f"{sorted(missing_base_blueprint_unlocks)}"
        )
    missing_dlc_unlocks = recipe_required_item_ids - dlc_unlocked_items
    if missing_dlc_unlocks:
        err(f"Items with requiresrecipe='true' missing DLC TechnologyRecipeUnlock: {sorted(missing_dlc_unlocks)}")

    # 10. Cross-reference ALL ItemAssemblies
    item_assembly_ids: set[str] = set()
    assembly_files_checked = 0
    for xf, root in parsed.items():
        if root.tag != "ItemAssembly":
            continue
        assembly_files_checked += 1
        rel_asm = xf.relative_to(mod_dir)
        asm_id = root.attrib.get("identifier", "").strip()
        if not asm_id:
            err(
                f"ItemAssembly schema regression in {rel_asm}: "
                "<ItemAssembly> missing required 'identifier' attribute"
            )
        else:
            item_assembly_ids.add(asm_id)
        if root.attrib.get("name", "") != "" or root.attrib.get("description", "") != "":
            err(
                f"ItemAssembly localization regression in {rel_asm} ({asm_id}): "
                "must set name='' and description='' so Barotrauma resolves localized entityname/entitydescription keys"
            )

        seen_local_ids: set[str] = set()
        asm_item_ids: set[str] = set()
        for it in root.findall("Item"):
            local_id = it.attrib.get("ID", "")
            if not local_id:
                err(f"ItemAssembly {rel_asm} contains <Item> missing ID attribute")
            elif local_id in seen_local_ids:
                err(f"ItemAssembly {rel_asm} contains duplicate item ID '{local_id}'")
            else:
                seen_local_ids.add(local_id)
                asm_item_ids.add(local_id)

        for it in root.findall("Item"):
            iid = it.attrib.get("identifier", "")
            if iid not in ALLOWED_VANILLA_ASSEMBLY_ITEMS and iid not in item_ids:
                err(f"ItemAssembly {rel_asm} references unknown item identifier '{iid}'")
            asm_tags = {t.strip().lower() for t in it.attrib.get("Tags", it.attrib.get("tags", "")).split(",") if t.strip()}
            if "shieldcapacitor" in asm_tags and "supercapacitor" in asm_tags:
                err(
                    f"Upgrade category collision in ItemAssembly {rel_asm} ({iid}): "
                    "items tagged 'shieldcapacitor' must NOT also carry 'supercapacitor'"
                )
            if iid == "subshield_capacitor":
                pc_asm = it.find("PowerContainer")
                if pc_asm is not None:
                    pc_asm_ci = {k.lower(): v for k, v in pc_asm.attrib.items()}
                    try:
                        asm_maxout = float(pc_asm_ci.get("maxoutput", "0"))
                    except ValueError:
                        asm_maxout = 0.0
                    if asm_maxout < 7000.0:
                        err(
                            f"Scope B P0-4 regression in ItemAssembly {rel_asm} ({iid}): "
                            f"PowerContainer MaxOutput={asm_maxout} must be >= 7000"
                        )
            for lk in it.iter("link"):
                wid = lk.attrib.get("w")
                if wid not in asm_item_ids:
                    err(f"ItemAssembly {rel_asm} wire link references missing item ID '{wid}'")

    if assembly_files_checked < len(EXPECTED_ITEM_ASSEMBLIES):
        err(
            f"Expected at least {len(EXPECTED_ITEM_ASSEMBLIES)} <ItemAssembly> files, found {assembly_files_checked}"
        )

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
    if "[meters]" not in text_values.get("shield.ui.crushmeters", ""):
        err("English.xml <shield.ui.crushmeters> must include '[meters]' variable placeholder")
    if "[meters]" not in text_values.get("shield.ui.radiusmeters", ""):
        err("English.xml <shield.ui.radiusmeters> must include '[meters]' variable placeholder")
    if "[meters]" not in text_values.get("shield.ui.domecoverage", "") or "[scale]" not in text_values.get("shield.ui.domecoverage", ""):
        err("English.xml <shield.ui.domecoverage> must include '[meters]' and '[scale]' variable placeholders")
    if "[arc]" not in text_values.get("aegis.retrofit.hud.ready", "") or "[meters]" not in text_values.get("aegis.retrofit.hud.ready", ""):
        err("English.xml <aegis.retrofit.hud.ready> must include '[arc]' and '[meters]' variable placeholders")
    if "[rate]" not in text_values.get("shield.ui.pctpersec", ""):
        err("English.xml <shield.ui.pctpersec> must include '[rate]' variable placeholder")
    if "[rate]" not in text_values.get("shield.ui.hppersec", ""):
        err("English.xml <shield.ui.hppersec> must include '[rate]' variable placeholder")

    # Barotrauma UI authenticity: zero raw 'px' units in in-world UI/HUD/tooltip/item strings
    # (only the numeric pixel mod setting aegis.setting.outerenvelopepaddingpx.* legitimately refers to px)
    px_unit_re = re.compile(r"\bpx\b", re.IGNORECASE)
    for tkey, tval in sorted(text_values.items()):
        if tkey.startswith("aegis.setting.outerenvelopepaddingpx."):
            continue
        if px_unit_re.search(tval):
            err(
                f"Barotrauma UI unit regression in English.xml <{tkey}>: found raw 'px' unit "
                "(convert in-world measurements to meters at 100 px = 1.0 m)"
            )

    # 11b. Automated C#-to-English.xml GetLoc / TextManager.Get key & [placeholder] scanner (src/**/*.cs excl. Tests/)
    validate_csharp_localization_keys(repo_root, text_keys, text_values, err)

    for tkey in sorted(REQUIRED_TUTORIAL_KEYS):
        if tkey not in text_keys or not text_values.get(tkey):
            err(f"English.xml missing or empty tutorial key <{tkey}>")

    for obsolete_key in ("shield.ui.target.allgrid", "shield.ui.target.allgridfmt"):
        if obsolete_key in text_keys:
            err(
                f"Removed All-Grid console regression in English.xml: obsolete key <{obsolete_key}> must not exist"
            )
    if english_path.is_file():
        english_raw = english_path.read_text(encoding="utf-8")
        if re.search(r"\ball[\s-]+grid\b", english_raw, re.IGNORECASE):
            err(
                "Removed All-Grid console regression in English.xml: "
                "found forbidden 'All Grid' copy (console must operate strictly per-unit)"
            )

    station4_text = text_values.get("aegis.tutorial.station4", "")
    if re.search(r"\b(clamp|bolt|attach|mount|install)\b[^.\n]{0,100}\bwith a wrench\b", station4_text, re.IGNORECASE):
        err(
            "English.xml <aegis.tutorial.station4> copy regression: must NOT instruct players to clamp/bolt/attach "
            "the retrofit kit 'with a wrench' (attach uses Hold RMB + Click LMB; wrench is detach-only)"
        )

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

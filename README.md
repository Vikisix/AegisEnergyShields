# Aegis Energy Shields

**Aegis Energy Shields** is a unified **Personal, Submarine, and Outpost Energy Shield** mod for **Barotrauma v1.15+** built on `LuaCsForBarotrauma` runtime C# with modular XML and optional **Home & Harbor Expansion** DLC integration.

Framed in the Descendants' "NASA-punk" electromagnetic containment aesthetic, every shield balances true HP pools, post-hit recharge delays, collapse lockouts, electrical grid / battery logistics, overflow bleed-through, and EMP/Pentalith counterplay so core Barotrauma survival loops stay tense and meaningful.

---

## Features

### Personal (Crew) Energy Shields
1. **Aegis-IV Hardlight Buckler** (`aegis_directional_shield`) — `LeftHand` (stows in `Bag`) 140° directional hardlight buckler with a Kinetic Repulse Bash (`MeleeWeapon`). Leaves `RightHand` free for 1H weapons and tools.
2. **Helios-360 Containment Belt** (`helios_personal_shield`) — `Bag`-slot 360° personal containment field that wears cleanly alongside Diving Suits for EVA, featuring On/Off and Silent Mode toggles.
3. **Sanctuary Dome Projector** (`sanctuary_dome_projector`) — Deployable (`attachable="true"`) ~180 px one-way hardlight dome: blocks incoming hostile projectiles and slows/pushes creatures while allowing friendly crew inside to fire outward. Powered by 2× `mobilebattery` or wired `power_in` for Outpost Combat.
4. **Vanguard Phase-Capacitor Harness** (`vanguard_phase_harness`) — Tier-3 `OuterClothes` heavy breacher rig with 360° shielding, 180° boosted frontal efficiency, emergency powered pressure seal (4,000 m), and an absorbed-damage Phase Charge kinetic/EMP stagger discharge.
5. **Aegis-Link Cybernetic Shield Arm** (`aegis_prosthetic_arm`) — `LeftHandProsthetic` augmented forearm emitter (works in Vanilla v1.15+ and Home & Harbor) projecting a 110° frontal arc while keeping both hands free for 2H weapons.

> **Balance & Stacking Rules:** You may combine **1 Directional** shield (`LeftHand` or `LeftHandProsthetic`) with **1 360°** shield (`Bag` or `OuterClothes`). Equipping two 360° shields simultaneously triggers **Field Interference** (configurable via `AllowDouble360Stacking`). Fulgurium battery cells grant +20% max HP and +15% recharge speed; submerged operation cools faster (-0.5 s delay) at +25% drain and +25% EMP vulnerability.

### Submarine & Outpost Energy Shields
1. **Aegis-360 Hull Containment Core** (`subshield_core_360`) — Conformal 360° hull barrier with ~140 px outer-envelope projectile & hitscan interception and an Emergency Crush-Depth Buffer (+500 m at heavy power drain).
2. **Bastion Directional Arc Emitters** (`subshield_emitter_small` / `subshield_emitter_large`) — High-efficiency 90°–120° barriers installed via Shipyard hardpoint swaps (`basicturret` / `largeturret`, auto-swapping linked periscopes and `subshield_capacitor_loader`). Supports Periscope/signal steering or Fixed Quadrant mode.
3. **Bastion Exterior Hull Retrofit Kits** (`subshield_retrofit_small` / `subshield_retrofit_large`) — EVA hull-mountable directional shield kits (`aegis_exterior_mountable`) that clamp directly onto solid exterior submarine/outpost hulls and wire cleanly through the hull.
4. **Hardlight Breach-Seal Projector** (`subshield_breachseal`) — Interior bulkhead device that projects localized emerald hardlight patches across nearby hull breaches (~400 px), cutting flooding by ~85% while mechanics weld.
5. **Phase-Null Stealth / EMP Barrier** (`subshield_phase_emp`) — Tier-3 EMP-hardened core (0.25× EMP damage, energy conversion) with a toggleable Acoustic Phase Mode reducing submarine noise signature.
6. **Shield Capacitor Bank** (`subshield_capacitor`) & **Aegis Shield Control Console** (`subshield_console`) — High-discharge shield capacitor bank and dedicated tactical status/control monitor, plus rich `ConnectionPanel` automation pins including `impact_angle_out` (0–360° last hit bearing).

### Dual-Mode Vanilla & Home & Harbor DLC Integration
- **Required Dependency:** `LuaCsForBarotrauma` (Steam Workshop ID `2559634234`, placed below `Aegis Energy Shields` in the mod list).
- **Optional DLC (`Home & Harbor Expansion`, Steam App ID `3714450`):**
  - **Without DLC (Standalone):** Recipes unlock via Vanilla Security, Engineer, and Mechanic talents (`ShieldTalents_Standalone.xml`), items appear in Vanilla outposts, and Shipyard hardpoint swaps + 3-tier `shieldgenerators` upgrades work on every submarine.
  - **With Home & Harbor DLC:** Automatically activates 3 dedicated Alien/Advanced Research technologies (`aegis_personal_shielding`, `aegis_hull_containment`, `aegis_phase_shielding`), `TechnologyRecipeUnlocks`, `OutpostSwappableInfos`, `ItemCatalogBlueprint` outpost construction items, Descendant Data Storage unlock drives, and optional DLC audio enhancements.

---

## Configuration (Synced Multiplayer Settings)

All balance settings are declared in `mod/Config/SettingsShared.xml` with `NetSync="ServerAuthority"` and editable in the LuaCs Mod Settings menu:

| Setting | Default | Description |
|---|---|---|
| `PersonalShieldHpScale` | `1.0` | Multiplier for all personal shield maximum HP |
| `SubShieldHpScale` | `1.0` | Multiplier for all submarine/outpost shield maximum HP |
| `SubShieldPowerScale` | `1.0` | Multiplier for submarine shield idle & recharge power draw |
| `EmpDamageMultiplier` | `3.5` | Damage multiplier against standard shields from EMP sources |
| `OuterEnvelopePaddingPx` | `140` | Outer hull shield interception distance in world pixels |
| `CrushDepthBufferMeters` | `500` | Extra emergency depth buffer provided by active 360° hull cores |
| `AllowDouble360Stacking` | `false` | When `false`, wearing two 360° personal shields triggers Field Interference |
| `ShowSonarOverlay` | `true` | Draws active submarine shield sector arcs on sonar displays |

---

## Local Deployment & Verification

### 1. Validate XML & Sprite Atlases
```bash
python3 scripts/validate_xml.py mod/
find mod/ -name "*.xml" -exec xmllint --noout {} +
python3 scripts/validate_sprites.py mod/
```

### 2. Deploy to Barotrauma `LocalMods` (macOS)
```bash
./scripts/deploy_local.sh
```
This cleanly syncs `mod/` into:
`/Users/VittorioSelo/Library/Application Support/Steam/steamapps/common/Barotrauma/Barotrauma.app/Contents/MacOS/LocalMods/AegisEnergyShields/`

### 3. Enable in Barotrauma & Run Self-Tests
1. Enable **LuaCsForBarotrauma** and **Aegis Energy Shields** in Barotrauma's Mods menu (ensure **Aegis Energy Shields** sits above **LuaCsForBarotrauma** and **Home & Harbor Expansion**).
2. In **Settings → Mods → LuaCsForBarotrauma**, set **Are C# Mods Allowed** (`CsRunPolicy`) to **Enabled** (or click **Apply** in Mods again after LuaCs is active and choose **Enable C# for this session**).
3. Enter **Sub Editor**, **Singleplayer**, or **Test Screen** — LuaCs only compiles and executes C# mods once you leave the Main Menu — then press `F3` and run:
   ```text
   aegis_selftest
   ```
   This executes the built-in unit test suite verifying outer-envelope swept & hitscan interception, Sanctuary Dome geometry, 0°/360° arc wrapping, friendly outward-shot filtering, EMP/energy/underwater multipliers, overflow bleed-through, recharge/lockout state transitions, and double-360° Field Interference rules.

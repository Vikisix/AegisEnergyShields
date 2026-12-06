# Aegis Energy Shields

**Aegis Energy Shields** is a unified **Personal, Submarine, and Outpost Energy Shield** mod for **Barotrauma v1.15+** built on `LuaCsForBarotrauma` runtime C# with modular XML and seamless optional **Home & Harbor Expansion** DLC integration.

Designed around the Descendants' "NASA-punk" electromagnetic containment aesthetic, every shield balances true HP pools, post-hit recharge delays, collapse lockouts, electrical grid and battery logistics, overflow bleed-through, and EMP/Pentalith counterplay—enhancing tactical depth without trivializing Barotrauma's core survival loop.

---

## Documentation Hub

| Guide | Who It's For | What It Covers |
|---|---|---|
| **[Submarine & Outpost Integration Guide](docs/SUBMARINE_INTEGRATION.md)** | Sub builders, captains, engineers | **`AEV-01 Aegis Proving Ground`** tutorial sub, pre-wired `ItemAssembly`, 5 ASCII wiring diagrams, full `ConnectionPanel` pin tables, Barotrauma-native UI guide, EVA retrofits, Shipyard upgrades, and outpost defense |
| **[Shield Catalog & Balance Reference](docs/SHIELD_CATALOG_AND_BALANCE.md)** | Players & campaign hosts | Complete stat tables for all 5 personal and 7 submarine/outpost shields, **360° Bubble vs. 110° Focus Mode**, crafting recipes, Standalone vs. Home & Harbor progression, EMP/underwater/stacking rules |
| **[Architecture & Contributing Guide](docs/ARCHITECTURE_AND_CONTRIBUTING.md)** | Developers & modders | Repo layout, `LuaCsForBarotrauma` v1.0.121 C# rules, Shared/Client/Server module design, binary network wire formats, tuning `ShieldDefinitions.xml`, sprite packer pipeline, and testing |

---

## Feature Highlights

### Personal (Crew) Energy Shields
- **Aegis-IV Hardlight Buckler** (`aegis_directional_shield`) — `LeftHand` (stows in `Bag`) 140° directional hardlight buckler with a Kinetic Repulse Bash (`MeleeWeapon`). Hold **Right-Click (Aim)** to project the barrier toward your mouse cursor (zero idle battery drain when retracted); leaves `RightHand` free for 1H weapons and tools.
- **Helios-360 Containment Belt** (`helios_personal_shield`) — `Bag`-slot (`slots="Bag"`) 360° personal containment field compatible with Diving Suits during EVA, featuring On/Off and **Silent Mode** (hides shield glow & hum near monsters while still blocking damage).
- **Sanctuary Dome Projector** (`sanctuary_dome_projector`) — Deployable (`attachable="true"`, starts OFF) one-way hardlight dome with an **adjustable radius lever (`100–280 px`, default `180 px`)** and power scaling `(r/180)^1.5`: blocks incoming hostile projectiles and slows/pushes monsters while letting friendly crew fire outward. Runs on 2× `mobilebattery` or wired `power_in` with a native machine panel docking cleanly beside its battery slots.
- **Vanguard Phase-Capacitor Harness** (`vanguard_phase_harness`) — Tier-3 `OuterClothes` breacher rig with 360° coverage, 180° reinforced frontal efficiency (`0.70×` drain), 4,000 m powered emergency pressure seal, and an absorbed-damage kinetic/EMP Phase Discharge pulse.
- **Aegis-Link Cybernetic Shield Arm** (`aegis_prosthetic_arm`) — `LeftHandProsthetic` emitter (works in both Vanilla v1.15+ and Home & Harbor) projecting a 110° mouse-aimed frontal arc while holding **Right-Click** (zero idle drain when retracted) while keeping both hands free for 2H weapons.

### Submarine & Outpost Energy Shields
- **Aegis-360 Hull Containment Core** (`subshield_core_360`) — Conformal 360° outer-hull bubble with **~140 px outer-envelope projectile & hitscan interception**, a **+500 m Emergency Crush-Depth Buffer**, and live **360° Bubble ↔ conformal 110° outer-ellipse Focus Mode** switching (`~2,182` eff. HP focused at `1,760 kW` sustain, hugging elongated hulls cleanly outside the outer walls).
- **Bastion Directional Arc Emitters** (`subshield_emitter_small` / `subshield_emitter_large`) — Low-power (`450–750 kW`), zero-idle-wear directional barriers installed via Shipyard hardpoint swaps (`basicturret` / `largeturret`) with periscope aiming, fixed-sector mode, and auto-swapped `subshield_capacitor_loader`.
- **Bastion Exterior Hull Retrofit Kits** (`subshield_retrofit_small` / `subshield_retrofit_large`) — EVA hull-mountable directional shield kits that clamp onto exterior submarine or outpost hulls and wire through the hull in-campaign.
- **Hardlight Breach-Seal Projector** (`subshield_breachseal`) — Interior bulkhead projector that seals nearby hull breaches (~400 px radius) with localized emerald hardlight patches, cutting flooding by 85% while mechanics weld.
- **Phase-Null Stealth / EMP Barrier** (`subshield_phase_emp`) — Tier-3 EMP-hardened core (`0.25×` EMP damage, converts 35% of EMP energy into shield charge) with toggleable **Acoustic Phase Stealth** (`300 kW`, -40% noise) or **110° Focused Anti-Energy Wall** (`~5,000` eff. HP vs. lasers/EMP).
- **Standard Barotrauma-Native Machine UI** — Built with vanilla `PowerButton`s, `SwitchHorizontal` toggles, smooth `Recharge Rate` / `Dome Radius` levers, `SubHeadingFont`/`Font` Title Case typography, glowing LEDs, and a **live interactive Submarine Hull Diagram** (`MiniMap`) on `subshield_console` and shield cores where you click or drag to aim shields in real time.

### Tutorial & Testing Submarine: `AEV-01 Aegis Proving Ground`
- Shipped directly in Base Content (`mod/Content/Submarines/AegisProvingGround.sub`) as a **Tier 1 / `1,000 mk` Scout Tutorial & Testing Vessel** built with **100% Vanilla structures + all 15 base Aegis items** (works with or without **Home & Harbor Expansion**!).
- **Launch immediately in any mode:**
  - **Sub Editor → Open `AEV-01 Aegis Proving Ground` → Test Mode** (instant offline sandbox + wiring inspection)
  - **Singleplayer Sandbox / Mission / Multiplayer** (select `AEV-01 Aegis Proving Ground` to test combat, monsters, and crush depth)
  - **Campaign** (starter-affordable at `1,000 mk` for immediate Shipyard hardpoint swap & upgrade testing)

| Tutorial Station | Included Aegis Items & Features | What You Can Test |
|---|---|---|
| **Station 1 — Bridge & Shield Console** | `subshield_console`, wired `navterminal` (`signal_out1`–`3`), `sonarmonitor`, 3× `periscope`s (dorsal & ventral Bastion emitters + `coilgun`), live `textdisplay`, guided `terminal` | Master shields, **360° Bubble vs. conformal 110° Focus Mode**, click/drag hull-diagram aiming, Sonar shield arc overlay, periscope Bastion steering, one-way outward `coilgun` fire |
| **Station 2 — Reactor & Shield Cores** | `subshield_core_360`, `subshield_phase_emp`, 2× inline `subshield_capacitor`, 2× `subshield_capacitor_loader`, **OFF-by-default `"Auto-Track Demo"` lever** (`relaycomponent` wiring `impact_angle_out → set_angle`), `reactor1` (pre-loaded fuel), guided `terminal` | Inline capacitor buffering (`25% → 100%`), `2,200 kW` 360° vs. `1,760 kW` Focus draw, `+500 m` Crush-Depth Buffer (360° only), Phase-Null `300 kW` Stealth vs. `880 kW` Focus vs. `0.25×` EMP-to-charge, 1-click reactive auto-tracking circuit |
| **Station 3 — Personal Shields Armory** | All 5 personal shields (`aegis_directional_shield` ×2 [1 loaded, 1 empty], `helios_personal_shield` ×2, `vanguard_phase_harness` ×2, `aegis_prosthetic_arm` ×2, portable `sanctuary_dome_projector`), `batterycell`s, `fulguriumbatterycell`s, 1H/2H weapons, `empgrenade`s, `fabricator`, guided `terminal` | `No Battery` → instant online on cell insert, `Bag`-slot Helios belt & Silent Mode, Vanguard Phase Discharge & Double-360° Interference warning, **Right-Click mouse-aimed** Aegis-IV & Prosthetic Arm, Fulgurium `+20% HP` & EMP `3.5×` counterplay |
| **Station 4 — Breach-Seal, Dome & EVA Airlock** | Armed `subshield_breachseal` beside outer hull, pre-wired `sanctuary_dome_projector` (OFF by default), spare `subshield_retrofit_small` & `subshield_retrofit_large` kits + EVA tools & diving suits, lit exterior **EVA Retrofit Test Pad**, guided `terminal` | Cutting outer hull to watch `subshield_breachseal` cut flooding by 85%, Sanctuary Dome **`100–280 px` radius lever** & `(r/180)^1.5` grid/battery scaling, swimming outside to clamp & through-hull wire `subshield_retrofit_large` on the marked exterior test pad |
| **Exterior Hull** | Pre-mounted dorsal `subshield_emitter_small` (`90°`), ventral `subshield_emitter_large` (`270°`), stern-dorsal `subshield_retrofit_small` (`180°`), bow-dorsal `coilgun`, lit **EVA Retrofit Test Pad** | ~140 px outer-envelope interception, periscope vs. fixed sectors, pre-installed vs. DIY exterior hull retrofit comparison |

### Dual-Mode Vanilla & Home & Harbor DLC Integration
- **Works With or Without Home & Harbor:** Uses Barotrauma v1.15 optional `<Dependency>` and conditional `<FileGroup>` loading (`neq homeandharbor` vs. `homeandharbor`).
- **Without DLC (Standalone):** Recipes unlock via 5 Vanilla Security, Engineer, and Mechanic talents (`ShieldTalents_Standalone.xml`), plus Vanilla Shipyard hardpoint swaps and 3-tier `shieldgenerators` upgrades.
- **With Home & Harbor DLC:** Automatically activates 3 dedicated Research Tree nodes (`aegis_personal_shielding`, `aegis_hull_containment`, `aegis_phase_shielding`), `devicecatalog` outpost & submarine construction blueprints, Descendant Data Storage unlock drives, and optional DLC audio assets.

---

## Quick Start Installation

### Requirements
- **Barotrauma v1.15.34.1+**
- **Required:** [LuaCsForBarotrauma](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234) (Steam Workshop ID `2559634234`)
- **Optional:** *Barotrauma: Home & Harbor Expansion* (Steam App ID `3714450`)

### Setup & Enabling C#
1. **Deploy locally** (if developing from this repo on macOS):
   ```bash
   ./scripts/deploy_local.sh
   ```
   This syncs `mod/` cleanly into `Barotrauma.app/Contents/MacOS/LocalMods/AegisEnergyShields/`.
2. **Mod Load Order:** Open Barotrauma → **Mods** and enable **Aegis Energy Shields** and **LuaCsForBarotrauma**. Place **Aegis Energy Shields** **above** both **LuaCsForBarotrauma** and **Home & Harbor Expansion** (Barotrauma evaluates load order bottom-to-top, matching `order="Above"` in `mod/filelist.xml`).
3. **Allow C# Mods:** Open **Settings → Mods → LuaCsForBarotrauma** and set **Are C# Mods Allowed** (`CsRunPolicy`) to **Enabled** (or click **Apply** in the Mods menu after LuaCs loads and choose **Enable C# for this session**).
4. **Verify in-game (`aegis_selftest`):** Enter **Sub Editor**, **Singleplayer**, or **Test Screen** *(note: LuaCs compiles and initializes C# mods only after leaving the Main Menu)*. Press `F3` and run:
   ```text
   aegis_selftest
   ```
   All **33 built-in unit tests** should pass (covering ~140 px outer-envelope swept/hitscan interception, conformal outer-ellipse 110° Focus arcs on elongated hulls, Sanctuary Dome `100–280 px` radius & `(r/180)^1.5` power scaling, right-click mouse-aim directional shields & `IsAimProjecting` bit 9, 0°/360° wrapping, outward friendly-fire filtering, 360° vs. 110° Focus Mode rules, Phase-Null Stealth mutual exclusion, EMP/underwater/overflow math, `NoBattery`/`Interference` status handling, 16-bit flag + recharge quantization, diagram bearing conversion, finite-float & clamped save/load persistence, unload/reset cleanup, cached event dispatch, and reliable state-sync classification).

---

## Synced Multiplayer Server Settings

All balance sliders live in [`mod/Config/SettingsShared.xml`](mod/Config/SettingsShared.xml) with `NetSync="ServerAuthority"` and can be tuned in-game via the LuaCs Mod Settings menu:

| Setting | Type | Default | Range | Description |
|---|---|---|---|---|
| `PersonalShieldHpScale` | `rangeFloat` | `1.0` | `0.25 – 3.0` | Global HP multiplier for all personal energy shields |
| `SubShieldHpScale` | `rangeFloat` | `1.0` | `0.25 – 3.0` | Global HP multiplier for all submarine & outpost shields |
| `SubShieldPowerScale` | `rangeFloat` | `1.0` | `0.25 – 3.0` | Global power draw multiplier for submarine shields |
| `EmpDamageMultiplier` | `rangeFloat` | `3.5` | `1.0 – 8.0` | EMP damage multiplier against standard (non-Phase-Null) shields |
| `OuterEnvelopePaddingPx` | `rangeInt` | `140` | `40 – 300` | World-pixel standoff distance outside the hull for projectile/laser interception |
| `CrushDepthBufferMeters` | `rangeInt` | `500` | `0 – 1500` | Extra emergency depth tolerance granted by an active 360° hull core |
| `AllowDouble360Stacking` | `bool` | `false` | `false / true` | When `false`, wearing two 360° personal shields triggers Field Interference |
| `ShowSonarOverlay` | `bool` | `true` | `false / true` | Draws active submarine shield bubbles & directional arcs on Sonar screens |

---

## Troubleshooting & Steam Workshop Publishing

### Local Development & Load-Order Notes
- **Full Game Restart After Adding or Renaming Files in `LocalMods/`:** Barotrauma scans `LocalMods/` and caches file manifests on startup. Whenever `./scripts/deploy_local.sh` adds, moves, or renames files (XMLs, textures, submarines, or C# sources), **fully quit and relaunch Barotrauma**—re-enabling the mod from the in-game Mods menu alone will not pick up newly added or renamed file paths.
- **Standalone Talent Load Order (Without Home & Harbor):** When **Home & Harbor Expansion** is not active, [`mod/Content/Standalone/ShieldTalents_Standalone.xml`](mod/Content/Standalone/ShieldTalents_Standalone.xml) uses `<Override><Talent>` entries on 5 vanilla Security, Engineer, and Mechanic talents (`weaponsmith`, `pacificationkit`, `submarineofthings`, `lightningwizard`, `retrofit`) to unlock Aegis recipes while preserving all vanilla effects. If you run another vanilla-talent overhaul mod in Standalone mode, place the mod whose talent definitions should take precedence **above** the other in Barotrauma's Mods list (overrides apply bottom-to-top; with **Home & Harbor** enabled, `ShieldTalents_Standalone.xml` is skipped automatically in favor of the Research Tree).
- **C# Mods Initialize In-Game, Not on the Main Menu:** `LuaCsForBarotrauma` compiles and starts C# assemblies only after entering **Sub Editor**, **Singleplayer**, **Test Screen**, or a **Multiplayer** lobby. Confirm **Settings → Mods → LuaCsForBarotrauma → Are C# Mods Allowed (`CsRunPolicy`)** is **Enabled**, then verify with `aegis_selftest` in the `F3` console.

### Steam Workshop Publishing Checklist
Before uploading from Barotrauma's **Workshop → Publish** tab:
1. **Clean Package & Validators:** Run `./scripts/deploy_local.sh` and confirm all 4 commands in [Local Validation Commands](#local-validation-commands) pass with zero errors (verifying no stray build files such as `sprite_manifest.json` exist inside `mod/`).
2. **Preview Thumbnail & Tags:** Attach a preview thumbnail (16:9 PNG/JPG under 2 MB) in the **Publish** tab and select appropriate Steam Workshop tags (e.g., *Items*, *Equipment*, *Submarine*, *C#* / *LuaCs*).
3. **Dependencies & Optional DLC Note:** Add **[LuaCsForBarotrauma](https://steamcommunity.com/sharedfiles/filedetails/?id=2559634234)** (`2559634234`) as a **Required Item** on the Workshop page, and note in the description that *Barotrauma: Home & Harbor Expansion* (`3714450`) is **optional** (auto-detected via conditional `<FileGroup>`).
4. **Multiplayer Client Requirements:** Remind subscribers on the Workshop page that all clients must subscribe to **both** *Aegis Energy Shields* and *LuaCsForBarotrauma*, load *Aegis Energy Shields* above *LuaCsForBarotrauma* (and *Home & Harbor* if owned), and set `CsRunPolicy = Enabled` so client visuals, machine UI panels, and Sonar overlays run cleanly.

---

## Local Validation Commands

```bash
python3 scripts/validate_xml.py mod/
find mod/ -name "*.xml" -exec xmllint --noout {} +
python3 scripts/validate_sprites.py mod/
python3 scripts/validate_sub.py
```

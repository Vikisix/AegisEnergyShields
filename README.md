# Aegis Energy Shields

**Aegis Energy Shields v2.0.0** is a Personal, Submarine, and Outpost Energy Shield mod for **Barotrauma v1.15.34.1+**, built on Barotrauma's native plugin system (`IBarotraumaPlugin` on `.NET 8.0`) with no `LuaCsForBarotrauma` dependency, prebuilt Windows/Linux/macOS assemblies, modular XML, backwards compatibility with v1.0 saves and submarines, and optional **Home & Harbor Expansion** DLC integration.

Designed around the Descendants' electromagnetic containment aesthetic, each shield balances HP pools, post-hit recharge delays, collapse lockouts, electrical grid and battery logistics, overflow bleed-through, and EMP/Pentalith counterplay without bypassing Barotrauma's survival mechanics.

---

## Documentation Hub

| Guide | Who It's For | What It Covers |
|---|---|---|
| **[Submarine & Outpost Integration Guide](docs/SUBMARINE_INTEGRATION.md)** | Sub builders, captains, engineers | **`AEV-01 Aegis Proving Ground`** tutorial sub, pre-wired `ItemAssembly`, 5 ASCII wiring diagrams, full `ConnectionPanel` pin tables, Barotrauma-native UI guide, EVA retrofits, Shipyard upgrades, and outpost defense |
| **[Shield Catalog & Balance Reference](docs/SHIELD_CATALOG_AND_BALANCE.md)** | Players & campaign hosts | Complete stat tables for all 5 personal shields, 2 cybernetic weapon arms, and 7 submarine/outpost shields, **360° Bubble vs. 30° Focus Mode**, crafting recipes, Standalone vs. Home & Harbor progression, EMP/underwater/stacking rules |
| **[Architecture & Contributing Guide](docs/ARCHITECTURE_AND_CONTRIBUTING.md)** | Developers & modders | Repo layout (`src/`, `tools/`, `mod/bin/`), native `IBarotraumaPlugin` rules, cross-platform `.NET 8.0` build & MonoGame retargeting, `IGameNetwork` / `ISettingsService`, `PluginUnloadVerifier` hygiene, sprite packer pipeline, and `75` automated tests |

---

## Feature Highlights

### Personal (Crew) Energy Shields
- **Aegis-IV Hardlight Buckler** (`aegis_directional_shield`) — `LeftHand` (stows in `Bag`) hardlight buckler with a Kinetic Repulse Bash (`MeleeWeapon`). Hold **Right-Click (Aim)** to orient the shield smoothly with your cursor (vertical when aimed straight ahead, tilting cleanly overhead/underfoot, even while dual-wielding a right-hand sidearm) and project a **straight edge-projected hardlight barrier** (`~224 px` tall) that blocks mid-flight projectiles, lasers, and melee attacks; drains battery (`1.00/s` + `0.05/HP` impact) only while raised (`0/s` retracted).
- **Helios-360 Containment Belt** (`helios_personal_shield`) — `Bag`-slot (`slots="Bag"`) 360° personal containment field compatible with Diving Suits during EVA, featuring clean On/Off control and full omnidirectional coverage.
- **Sanctuary Dome Projector** (`sanctuary_dome_projector`) — Deployable (`attachable="true"`, starts OFF) one-way hardlight dome with an **adjustable radius lever (`100–280 px`, default `180 px`)** and power scaling `(r/180)^1.5`: blocks incoming hostile projectiles and slows/pushes monsters while letting friendly crew fire outward. Runs on 2× `mobilebattery` or wired `power_in` with a native machine panel docking cleanly beside its battery slots.
- **Vanguard Phase-Capacitor Harness** (`vanguard_phase_harness`) — Tier-3 `OuterClothes` breacher rig with 360° coverage, 180° reinforced frontal efficiency (`0.70×` drain), 4,000 m powered emergency pressure seal, and an absorbed-damage kinetic/EMP Phase Discharge pulse.
- **Aegis-Link Cybernetic Shield Arm** (`aegis_prosthetic_arm`) — Ambidextrous single-arm `LeftHandProsthetic` **or** `RightHandProsthetic` Heavy Bulwark emitter (works in both Vanilla v1.15+ and Home & Harbor; **only one shield arm may be installed at a time**): holding **Right-Click (Aim)** projects a wide body-anchored **`170°` / `145 px` radius (`~289 px` span, `260 HP`, `22 HP/s` regen)** one-way directional hardlight bulwark that intercepts incoming projectiles, lasers, melee strikes, and explosions in flight to shelter you and teammates behind you while letting friendly crew shoot outward — in exchange for **anchoring your movement in place** (walking, climbing, swimming, and propulsion scooters disabled; aim and fire freely, release RMB to move, or toggle the HUD Power switch OFF for mobile 2H gunplay; drains `1.10/s` only while projecting, `0/s` retracted).
- **Aegis Hardlight Blade Arm** (`aegis_blade_arm` → `aegis_energy_blade`) — Toggleable `SwappableProsthetic` left or right forearm prosthetic (Fire Mode key switches Mode 0 free hand ↔ Mode 1 glowing cyan plasma blade; pairs cleanly with `aegis_prosthetic_arm` on the opposite limb). Runs on a removable `mobilebattery` inside the deployed blade (`2.5%` std / `1.8%` Fulgurium per hit), delivering armor-piercing hardlight burn + lacerations, EMP shield disruption, and alien-door cutting (`+25%` punch & `0.50` penetration on Fulgurium; weak physical fallback when empty).
- **Aegis Arc/EMP Disruptor Arm** (`aegis_arc_arm` → `aegis_arc_emitter`) — Toggleable `SwappableProsthetic` left or right anti-alien forearm arc cannon (`0.25 s` charge, `650 px` hitscan, `5.5%` std / `4.0%` Fulgurium per shot). Unlocks **2.35×–2.50× Anti-Alien Overload** + flat EMP spikes & direct `internaldamage` against *Fractal/Portal Guardians*, *Defensebots*, alien ruin turrets/generators, and hostile shields, chaining across up to **2 nearby hostile targets** (`220 px`) while strictly sparing friendly crew and friendly submarine electronics.

### Submarine & Outpost Energy Shields
- **Aegis-360 Shield Core — Base Core** (`subshield_core_360`) — Mid-tier tight hull-conformal 360° shield (`900 HP`, `20 HP/s` base regen — upgradable up to `55 HP/s` at Lv.5 / `62 HP/s` Scout Lv.6, `1,200 kW` sustain / `2,800 kW` peak, `0.10%/s` wear) using an **adaptive rounded-box hull contour** (`~50–77 px` clearance with zero bow/stern ellipse bloat), **~50 px outer-envelope projectile & hitscan interception**, **enemy-only mass-scaled kinetic rim repulsion** (with strict anti-cheese rim HP drain), a **+300 m Emergency Crush-Depth Buffer**, live **360° Shield ↔ conformal 30° Focus Mode** switching (`~2,571` eff. HP focused at `780 kW` sustain, `+50%` melee/rim knockback), and in-place Outpost Shipyard swapping to **Aegis-720 Heavy Shield Core** (`shieldcore`).
- **Bastion Directional Arc Emitters** (`subshield_emitter_small` / `subshield_emitter_large`) — Low-power (`450–750 kW`), zero-idle-wear rotating shield turrets installed via Shipyard hardpoint swaps (`basicturret` / `largeturret`) that inherit the hardpoint's exact coilgun-style outward `RotationLimits` (default `180°` sweep, restored on uninstall), project turret-anchored local shield umbrellas (**`360 px` / `90°`** Small, **`500 px` / `105°`** Heavy), and are **operated directly from their wired Periscope ("gun control")** — click **LMB** to toggle ON/OFF (`0 ms` on-click), hold **LMB (`>= 0.45 s`)** while ON for **Overcharge Surge**, with a dedicated bottom-center **Periscope Gunner HUD**, world-space traversal stop brackets, and auto-swapped `subshield_capacitor_loader`.
- **Bastion Exterior Hull Retrofit Kits** (`subshield_retrofit_small` / `subshield_retrofit_large`) — EVA hull-mountable fixed barrier pods that clamp onto exterior submarine or outpost hulls, automatically generate a permanently fixed outward barrier once installed and wired to power (**`300 px` / `110°`** Small, **`440 px` / `120°`** Heavy locked along the installed hull normal), and wire through the hull in-campaign (toggleable & overchargeable from the Bridge Console).
- **Hardlight Breach-Seal Projector** (`subshield_breachseal`) — Interior bulkhead projector (starts **OFF** by default) that deploys localized emerald hardlight patches across nearby hull breaches (~400 px radius), cutting flooding by 85% while mechanics weld. Engages/disengages immediately via a **1-click `[E]` local wall switch** (zero blocking modal UI during floods; also supports Water-Detector `set_state`/`toggle` wiring).
- **Aegis-720 Heavy Shield Core — Heavy EMP-Hardened Core** (`subshield_phase_emp`) — Tier-3 heavy hull containment core (`1,800 HP`, `40 HP/s` base regen — upgradable up to `110 HP/s` at Lv.5 / `124 HP/s` Scout Lv.6, `2,400 kW` sustain / `5,200 kW` peak, `0.18%/s` wear) featuring a **+500 m Emergency Crush-Depth Buffer**, EMP/energy hardening (`0.25×` EMP damage converting 35% of EMP energy into shield charge; `0.30×` energy damage = `6,000` eff. anti-energy HP), and **30° Focus Mode** (`~5,143` eff. kinetic HP / `~17,143` eff. anti-energy HP at `1,560 kW` sustain, `+50%` melee knockback).
- **Campaign Station Progression, 6 Outpost Upgrades & Shipyard Swapping** — Buy shield gear at Outpost, City, Engineering, Military, Armory, Medical, Research, and Mining merchants starting from **Biome 1 (Cold Caverns)** so vanilla submarines can install shields right away. Level up all submarine shields & capacitors across **6 Outpost Upgrade Modules** (`Energy Shields`: 5-level **Capacity**, **Shield Recharge Rate** `+35%/lvl` up to `2.75×` Lv.5 / `3.10×` Scout Lv.6, **Power Efficiency** up to `-60%` kW, plus 3-level **Rapid Recovery Coils** `-delay/-lockout` & **Phase-Insulated Dampeners** `-EMP/-energy/-wear`; `Shield Capacitors`: 4-level **Capacitor Overhaul** `+15%` capacity/recharge covering both Capacitor Banks and Turret Loaders), and swap mounted **`Aegis-360 Base Core` ↔ `Aegis-720 Heavy Core`** or **`Small EVA Retrofit` ↔ `Heavy EVA Retrofit`** directly in-place at any Outpost Shipyard while keeping all wires, wall mounts, and upgrade levels!
- **Streamlined Barotrauma-Native Controls (Bridge Console, Periscope Gunner HUD & Local Breach-Seal Switch)** — The **Aegis Shield Control Console** (`subshield_console`) manages **360° Hull Cores & Fixed EVA Retrofits** (`[cores]C · [retrofits]R`) using vanilla `PowerButton`s, `SwitchHorizontal` toggles, smooth `Recharge Rate` levers, `SubHeadingFont`/`Font`/`SmallFont` typography, status LEDs, **live Outpost Upgrade summary tooltips**, a **per-unit & `All Grid` target selector** (`Focus Mode (30°)`, Crush Buffer, EMP Resistance, Fixed Barrier telemetry), and an **interactive Submarine Hull Diagram** (`MiniMap`) with `0–360°` Focus drag aiming plus **faint read-only passive overlays** of active Periscope turrets and Breach-Seals for Captain situational awareness. **Bastion Turrets** are operated directly via their wired **Periscopes** (with live Gunner HUD + world-space sweep stops), **Breach-Seals** flip locally with **`[E]`**, capacitors keep native `PowerContainer` controls, and personal/Sanctuary Dome shields keep their own dedicated UI.

### Tutorial & Testing Submarine: `AEV-01 Aegis Proving Ground`
- Shipped directly in Base Content (`mod/Content/Submarines/AegisProvingGround.sub`) as a **Tier 1 / `1,000 mk` Scout Tutorial & Testing Vessel** built with Vanilla structures and all 17 base Aegis items (works with or without **Home & Harbor Expansion**).
- **Launch immediately in any mode:**
  - **Sub Editor → Open `AEV-01 Aegis Proving Ground` → Test Mode** (instant offline sandbox + wiring inspection)
  - **Singleplayer Sandbox / Mission / Multiplayer** (select `AEV-01 Aegis Proving Ground` to test combat, monsters, and crush depth)
  - **Campaign** (starter-affordable at `1,000 mk` for immediate Shipyard hardpoint swap & upgrade testing)

| Tutorial Station | Included Aegis Items & Features | What You Can Test |
|---|---|---|
| **Station 1 — Bridge & Shield Console** | `subshield_console`, wired `navterminal` (`signal_out1`–`3`), `sonarmonitor`, 3× `periscope`s (dorsal & ventral Bastion emitters + `coilgun`), live `textdisplay`, guided `terminal` | Master 360° Cores & Fixed Retrofits, **360° Bubble vs. conformal 30° Focus Mode**, click/drag hull-diagram aiming (+ passive read-only turret/Breach-Seal view), Sonar shield arc overlay, **Periscope gun-control Bastion LMB toggle & hold Overcharge** with Gunner HUD + stop fan, one-way outward `coilgun` fire |
| **Station 2 — Reactor & Shield Cores** | `subshield_core_360` (**Base**), `subshield_phase_emp` (**Heavy**), 2× inline `subshield_capacitor`, 2× `subshield_capacitor_loader`, **OFF-by-default `"Auto-Track Demo"` lever** (`relaycomponent` wiring `impact_angle_out → set_angle`), `reactor1` (pre-loaded fuel), guided `terminal` | Inline capacitor buffering (`25% → 100%`), Base `1,200 kW` (`900 HP`, `+300 m` Crush Buffer, `780 kW` Focus) vs. Heavy `2,400 kW` (`1,800 HP`, `+500 m` Crush Buffer, `1,560 kW` Focus, `0.25×` EMP-to-charge), 1-click reactive auto-tracking circuit |
| **Station 3 — Personal Shields Armory** | All 5 personal shields (`aegis_directional_shield` ×2 [1 loaded, 1 empty], `helios_personal_shield` ×2, `vanguard_phase_harness` ×2, ambidextrous `aegis_prosthetic_arm` ×2 [both pre-loaded for Left/Right side-swapping & single-arm install-cap testing], portable `sanctuary_dome_projector`) **plus both toggleable weapon prosthetics** (`aegis_blade_arm` & `aegis_arc_arm`, pre-loaded), stocked `medcabinet` (`bonesaw` ×2 + Plastiseal, Morphine, Blood Packs, Saline, Chloral Hydrate, Naloxone), `batterycell`s, `fulguriumbatterycell`s, 1H/2H weapons, `empgrenade`s, `fabricator`, guided `terminal` | `No Battery` → instant online on cell insert, `Bag`-slot EVA-compatible Helios belt, Vanguard Phase Discharge & Double-360° Interference warning, **Right-Click mouse-aimed** Aegis-IV & Heavy Bulwark Prosthetic Arm (`260 HP`, `170°`/`145 px` team-cover arc, RMB anchor movement lock & single-arm install limit using the Medical Cabinet `bonesaw` + meds), **Fire Mode toggle (`Mode 0 ↔ Mode 1`)** on `aegis_blade_arm` & `aegis_arc_arm` (including Bulwark Left + Blade/Arc Right pairing), Fulgurium `+20% HP` / `+25%` weapon punch & EMP `3.5×` counterplay |
| **Station 4 — Breach-Seal, Dome & EVA Airlock** | Local 1-click `subshield_breachseal` (starts OFF) beside outer hull, pre-wired `sanctuary_dome_projector` (OFF by default), spare `subshield_retrofit_small` & `subshield_retrofit_large` kits + EVA tools & diving suits, lit exterior **EVA Retrofit Test Pad**, guided `terminal` | Pressing **`[E]`** locally on `subshield_breachseal` to engage it and cut flooding by 85% while cutting/welding outer hull, Sanctuary Dome **`100–280 px` radius lever** & `(r/180)^1.5` grid/battery scaling, swimming outside to clamp & through-hull wire `subshield_retrofit_large` on the marked exterior test pad |
| **Exterior Hull** | Pre-mounted dorsal `subshield_emitter_small` (`90°` dorsal, `360 px` / `90°` arc), ventral `subshield_emitter_large` (`270°` ventral, `500 px` / `105°` arc), stern-dorsal `subshield_retrofit_small` (fixed `90°` outward hull barrier, `300 px` / `110°` arc), bow-dorsal `coilgun`, lit **EVA Retrofit Test Pad** | Periscope-operated turret local umbrellas (with live world-space stop brackets) vs. fixed bolted EVA hull barriers vs. ~50 px conformal 360° Core envelope, rotating turret barrels, auto-activating DIY exterior hull retrofit |

### Dual-Mode Vanilla & Home & Harbor DLC Integration
- **Works With or Without Home & Harbor:** Uses Barotrauma v1.15 optional `<Dependency>` and conditional `<FileGroup>` loading (`neq homeandharbor` vs. `homeandharbor`).
- **Without DLC (Standalone):** Recipes unlock via 5 Vanilla Security, Engineer, and Mechanic talents (`ShieldTalents_Standalone.xml`), plus Biome 1–3 Outpost merchant stock, Vanilla Shipyard Core/Turret/Retrofit swaps, and **6 Outpost upgrade modules** (`shieldgenerators` + `shieldcapacitors`).
- **With Home & Harbor DLC:** Automatically activates 3 dedicated Research Tree nodes (`aegis_personal_shielding`, `aegis_hull_containment`, `aegis_phase_shielding`), `devicecatalog` outpost & submarine construction blueprints, Descendant Data Storage unlock drives, and optional DLC audio assets.

---

## Quick Start Installation

### Requirements
- **Barotrauma v1.15.34.1+** — runs natively via Barotrauma's built-in **Plugin System (`IBarotraumaPlugin`)**. No `LuaCsForBarotrauma` required.
- **Optional:** *Barotrauma: Home & Harbor Expansion* (Steam App ID `3714450`)

### Setup & Enabling the Native Plugin
1. **Deploy locally** *(Steam Workshop subscribers skip to step 2)*:
   - **Windows (no `.NET` SDK required — uses prebuilt DLLs):**
     Double-click **`scripts\deploy_local.cmd`** in File Explorer (or drag-and-drop your Barotrauma install folder onto it), or run from PowerShell / Command Prompt:
     ```powershell
     # Default clean install (auto-discovers Steam library, mirrors mod/ into LocalMods\, unblocks DLLs)
     scripts\deploy_local.cmd
     # Or invoke the PowerShell 5.1/7+ installer directly:
     .\scripts\deploy_local.ps1

     # Optional flags (supported by both deploy_local.cmd and deploy_local.ps1):
     .\scripts\deploy_local.ps1 -BarotraumaDir "D:\SteamLibrary\steamapps\common\Barotrauma"
     .\scripts\deploy_local.ps1 -Link       # Create an NTFS directory junction (live local dev, no Admin required)
     .\scripts\deploy_local.ps1 -WhatIf     # Preview changes without modifying LocalMods\
     .\scripts\deploy_local.ps1 -Uninstall  # Safely remove installed copy or junction
     ```
     `deploy_local.ps1` uses the prebuilt Windows/Server assemblies already tracked in `mod/bin/` (no `.NET` SDK or `LuaCsForBarotrauma` needed), auto-discovers Barotrauma via `-BarotraumaDir` → `BARO_DIR` → `UserBuildData.props` (`<BarotraumaDir>`) → Steam Registry / `libraryfolders.vdf` (`appmanifest_602960.acf`, AppID `602960`) → default Steam Program Files path, unblocks Mark-of-the-Web on deployed DLLs, and checks that `Barotrauma` / `DedicatedServer` are closed first (pass `-Force` to bypass).
   - **macOS / Linux (build from source & deploy):**
     ```bash
     ./scripts/build_and_test.sh
     ./scripts/deploy_local.sh
     ```
     `build_and_test.sh` compiles the `net8.0` Client & Server plugins, generates cross-platform macOS/Windows/Linux Client DLLs under `mod/bin/`, and runs the Barotrauma CoreCLR JIT + `75/75` `SelfTests` + live Harmony gate (`47` Client / `40` Server targets) + collectible ALC unload gate (on macOS) and static validators. `deploy_local.sh` mirrors `mod/` into `<BarotraumaDir>/LocalMods/AegisEnergyShields/`.
2. **Mod Load Order:** Open Barotrauma → **Mods** and enable **Aegis Energy Shields** (plus **Home & Harbor Expansion** if owned, placing **Aegis Energy Shields** above **Home & Harbor Expansion** per `order="Above"` in [`mod/filelist.xml`](mod/filelist.xml)). `LuaCsForBarotrauma` does not need to be installed or enabled.
3. **Approve Native Community Plugin & Restart:** On first enable, Barotrauma displays a one-time security prompt for unsigned community native plugins (`AegisEnergyShieldsClient.dll` / `AegisEnergyShieldsServer.dll`, since `assemblies.sig` is reserved for official FakeFish DLC). Accept the prompt and **restart Barotrauma** so the plugin assemblies load.
4. **Verify in-game (`aegis_selftest`):** Press `F3` and run:
   ```text
   aegis_selftest
   ```
   All **75 built-in unit tests** should pass (covering adaptive hull-conformal rounded-box 360° contours with exact `O(1)` SDF/segment/ray/normal math, strict mass-scaled enemy-only kinetic rim repulsion & anti-cheese contact drain across Crawler→Endworm tiers, elongated-ellipse outward friendly-fire filtering, conformal 30° Focus arcs, turret `RotationLimits` CW↔CCW conversion & Edge-Clamp A1 sweep stops, `FlipX` mount mirroring, turret-anchored local umbrella range/melee/projectile/hitscan interception, fixed-placement EVA hull retrofit barriers with auto-activation & unmounted-spare Console filtering, mount-limit network quantization & XML persistence, `Item.Load` 5-param binding & `pendingswap` HP-reset / turret-limit capture, Outpost Reboot / Hardening / Lv.5–6 Efficiency `0.40×` floor math, attachable `AllowSwapping` mounted gating, full-body posture-adaptive Personal 360° oriented aura fitting across standing/swimming/crouching/aiming, Sanctuary Dome `100–280 px` radius & `(r/180)^1.5` power scaling, periscope clockwise-to-world angle conversion, Hybrid T3 periscope `trigger_in` tap-toggle / hold-overcharge / button-pulse state machine, local 1-click Breach-Seal mounted `<Controller>` gating & sync, right-click mouse-aim directional shields, straight edge-projected handheld barrier geometry, heavy prosthetic bulwark `170°` / `145 px` ally cover + one-way outward fire + single-arm install limit + RMB anchor movement lock, toggleable `SwappableProsthetic` Hardlight Blade Arm & Anti-Alien Arc/EMP Disruptor Arm combat/overload/team-safe chain-arc/dual-prosthetic pairing/`CyberArc` packet round-trips, active continuous & impact battery drain + zero snap + slot filtering, `IsRecharging` bit 11 & `HasPower` sync, hardened `< 1.0` EMP/energy multipliers & `NaN` safety, EMP vs. energy affliction classification, 360° vs. 30° Focus Mode rules, two-tier Base vs. Heavy core power & capacitor sustain math, Vanguard Phase Discharge, XML save/load round-trips, DLC tech-tree grid uniqueness, native plugin lifecycle, `ISettingsService` bounds, `IGameNetwork` serialization, live Harmony patch-target verification [`47` Client / `40` Server targets, `55` / `48` handlers], unload cleanup, console-only generator control enforcement, streamlined Bridge Console scoping to 360° Cores & Fixed Retrofits, deterministic console target ordering, and per-unit `TargetItemId` scoping / out-of-grid rejection).

---

## Mod Settings (Native `ISettingsService`)

All 8 settings are registered natively via `Barotrauma.Plugins.ISettingsService` and configured in-game under **Settings → Mods → Aegis Energy Shields** (saved to `<SaveFolder>/ModData/Aegis Energy Shields/`). Gameplay balance sliders enforce **`ServerAuthority`** (server admins with `ManageSettings` permission control them for all clients), while **`ShowSonarOverlay`** uses **`ClientPermissiveDesync`** so each player can toggle their own Sonar overlay locally:

| Setting | Native Type | Default | Range (Step) | Sync Mode | Description |
|---|---|---|---|---|---|
| `PersonalShieldHpScale` | `FloatSetting` | `1.0` | `0.25 – 3.0` (`0.05`) | `ServerAuthority` | Global HP multiplier for all personal energy shields |
| `SubShieldHpScale` | `FloatSetting` | `1.0` | `0.25 – 3.0` (`0.05`) | `ServerAuthority` | Global HP multiplier for all submarine & outpost shields |
| `SubShieldPowerScale` | `FloatSetting` | `1.0` | `0.25 – 3.0` (`0.05`) | `ServerAuthority` | Global power draw multiplier for submarine shields |
| `EmpDamageMultiplier` | `FloatSetting` | `3.5` | `1.0 – 8.0` (`0.25`) | `ServerAuthority` | EMP damage multiplier against standard (non-EMP-hardened) shields |
| `OuterEnvelopePaddingPx` | `IntSetting` | `50` | `20 – 200` (`10`) | `ServerAuthority` | World-pixel standoff distance outside the hull for projectile/laser interception |
| `CrushDepthBufferMeters` | `IntSetting` | `500` | `0 – 1500` (`50`) | `ServerAuthority` | Base emergency depth tolerance (`0.60×` = `+300 m` on Base Core; `1.00×` = `+500 m` on Heavy Core) |
| `AllowDouble360Stacking` | `BooleanSetting` | `false` | `false / true` | `ServerAuthority` | When `false`, wearing two 360° personal shields triggers Field Interference |
| `ShowSonarOverlay` | `BooleanSetting` | `true` | `false / true` | `ClientPermissiveDesync` | Client-local toggle drawing active submarine shield bubbles & directional arcs on Sonar screens |

---

## Troubleshooting & Steam Workshop Publishing

### Local Development, Migration & Load-Order Notes
- **Upgrading from v1.0 (`LuaCsForBarotrauma`):** v2.0.0 switches to native `IBarotraumaPlugin`. You can disable or remove `LuaCsForBarotrauma` (unless another mod requires it); v1.0 campaign saves, custom submarines, `AEV-01 Aegis Proving Ground`, and `aegis_*` save attributes remain backwards-compatible.
- **Full Game Restart After Adding, Renaming, or Rebuilding Files in `LocalMods/`:** Barotrauma caches `LocalMods/` file manifests and native plugin paths at launch. Whenever `./scripts/deploy_local.sh` or `scripts\deploy_local.ps1` / `scripts\deploy_local.cmd` adds, moves, renames files, or updates compiled DLLs under `mod/bin/`, **fully quit and relaunch Barotrauma**—toggling the mod in the in-game Mods menu alone will not discover new file paths. On **Windows**, Barotrauma (and `DedicatedServer`, if running) **must be closed before redeploying** so loaded plugin DLLs in `LocalMods\AegisEnergyShields\bin\` are not file-locked (`deploy_local.ps1` checks for running game processes automatically).
- **Standalone Talent Load Order (Without Home & Harbor):** When **Home & Harbor Expansion** is not active, [`mod/Content/Standalone/ShieldTalents_Standalone.xml`](mod/Content/Standalone/ShieldTalents_Standalone.xml) uses `<Override><Talent>` entries on 5 vanilla Security, Engineer, and Mechanic talents (`weaponsmith`, `pacificationkit`, `submarineofthings`, `lightningwizard`, `retrofit`) to unlock Aegis recipes while preserving all vanilla effects. If you run another vanilla-talent overhaul mod in Standalone mode, place the mod whose talent definitions should take precedence **above** the other in Barotrauma's Mods list (overrides apply bottom-to-top; with **Home & Harbor** enabled, `ShieldTalents_Standalone.xml` is skipped automatically in favor of the Research Tree).
- **One-Time Native Plugin Security Prompt:** Barotrauma's native plugin loader flags unsigned community DLLs (packages without FakeFish's `assemblies.sig`) with a one-time approval prompt. Accept it and restart Barotrauma once; verify `aegis_selftest` reports `75/75` passing in the `F3` console.

### Steam Workshop Publishing Checklist
Before uploading from Barotrauma's **Workshop → Publish** tab:
1. **Build, Verify & Clean Package:** Run `./scripts/build_and_test.sh`, `./scripts/deploy_local.sh`, and confirm all commands in [Local Build and Validation Commands](#local-build-and-validation-commands) pass with zero errors — verifying all **4 cross-platform DLLs** exist under `mod/bin/` (`Client/Mac`, `Client/Windows`, `Client/Linux`, `Server`), [`mod/Content/PluginInfo.xml`](mod/Content/PluginInfo.xml) has `notsyncedinmultiplayer="false"`, **no `assemblies.sig`** is shipped, and no stray dev files (`sprite_manifest.json`, `.publicized/`, `src/`, `tools/`) exist inside `mod/`.
2. **Preview Thumbnail & Tags:** Attach a preview thumbnail (16:9 PNG/JPG under 2 MB) in the **Publish** tab and select appropriate Steam Workshop tags (e.g., *Items*, *Equipment*, *Submarine*, *Plugin*).
3. **No Required Dependencies & Optional DLC Note:** Do not add `LuaCsForBarotrauma` as a Workshop dependency (v2.0.0 is standalone native C#). Note in the description that *Barotrauma: Home & Harbor Expansion* (`3714450`) is **optional** (auto-detected via conditional `<FileGroup>`).
4. **Multiplayer Client Subscription (`CanBeDownloadedFromServer = false`):** Barotrauma never auto-downloads native code plugins from multiplayer servers (`CanBeDownloadedFromServer = false` on plugin packages) and enforces Client/Server hash parity (`notsyncedinmultiplayer="false"`). Clearly note on the Workshop page that **every multiplayer client must subscribe to Aegis Energy Shields on Steam Workshop, enable it, approve the one-time native plugin prompt, and restart Barotrauma** before joining a modded server.

---

## Local Build and Validation Commands

```bash
./scripts/build_and_test.sh
python3 scripts/validate_xml.py mod/
find mod/ -name "*.xml" -exec xmllint --noout {} +
python3 scripts/validate_sprites.py mod/
python3 scripts/validate_sub.py
```

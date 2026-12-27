# Submarine & Outpost Integration Guide

This handbook covers everything submarine builders, captains, and campaign engineers need to wire, operate, upgrade, and retrofit **Aegis Energy Shields** onto any custom submarine, vanilla submarine, or **Home & Harbor** player-owned outpost.

> See also: [README](../README.md) · [Shield Catalog & Balance Reference](SHIELD_CATALOG_AND_BALANCE.md) · [Architecture & Contributing Guide](ARCHITECTURE_AND_CONTRIBUTING.md)

---

## 0. Interactive Tutorial & Testing Submarine (`AEV-01 Aegis Proving Ground`)

Before wiring your own submarine, load the included guided tutorial & testing vessel **`AEV-01 Aegis Proving Ground`** (`mod/Content/Submarines/AegisProvingGround.sub` — **Testing Vessel (`HideInMenus`)**, Vanilla structures + all base Aegis items including the new **Bastion Turret Shield Emitters**, no DLC required):

- **Quick Launch (Native v2.0 Plugin — No `LuaCsForBarotrauma` Required):** Enable **Aegis Energy Shields** in Barotrauma → **Mods** (approve the one-time community native plugin prompt and restart), then open `AEV-01 Aegis Proving Ground` in **Sub Editor → Test Mode** to inspect live wires and run risk-free combat, monster, crush-depth, and wiring tests (marked `HideInMenus` like vanilla `Dugong_Tutorial.sub` so it stays out of Campaign purchase lists). v1.0 custom submarines, wired circuits, and `aegis_*` save attributes remain compatible in v2.0.
- Every compartment has a wall sign (`label`) and a read-only **Tutorial Terminal** (`terminal`) with step-by-step checklists:

| Station | Key Hardware Installed | Hands-On Tests |
|---|---|---|
| **Station 1 — Bridge & Shield Console** | `subshield_console`, `navterminal` (`signal_out1`–`3` pre-wired), `sonarmonitor`, 3× `periscope`s (Dorsal **Coilgun + Small Bastion Shield**, Ventral **Flak Cannon + Heavy Bastion Shield**, Bow **Unshielded Coilgun**), live `textdisplay` | Managing 360° Cores (max 1 active core via Field Interference) & Fixed Retrofits on Console (**360° Bubble ↔ 30° Focus Mode**, click/drag Focus aiming, passive read-only Turret Shield & Breach-Seal view), Sonar arc overlay, **Periscope Turret Shield key (default `F`, rebindable) & HUD `SHIELD` button** while firing live ordnance through your own turret shield, hands-on installation/wrench-removal of spare `bastion_turret_module_*` kits on the Bow Coilgun |
| **Station 2 — Reactor & Shield Cores** | `reactor1` (pre-loaded fuel), 2× inline `subshield_capacitor` (`JB → Cap → Core`, `900 kW·min`), `subshield_core_360` (**Base**), `subshield_phase_emp` (**Heavy**), turret ammo loaders (`coilgunloader` ×2, `flakcannonloader`) + `supercapacitor` banks (`1,000 kW` max recharge), **OFF-by-default `"Auto-Track Demo"` lever** (`lever` → `relaycomponent` bridging `impact_angle_out → set_angle`) | Inline capacitor buffering, Base `1,200 kW` (`900 HP`, `+300 m` Crush Buffer, `780 kW` / `0.50×` Focus) vs. Heavy `2,400 kW` (`1,800 HP`, `+500 m` Crush Buffer, `1,560 kW` Focus, `0.45×` EMP w/ 15% capacitor harvest), turret Supercapacitor firing-vs-shielding energy tension (`400/850 kW` Small, `700/1,250 kW` Heavy reactor-equiv), flipping the **Auto-Track Demo** lever ON to see automatic hit-bearing focus tracking |
| **Station 3 — Personal Shields Armory** | 5 personal shields (`aegis_directional_shield` ×2 [1 loaded, 1 empty], `helios_personal_shield` ×2, `vanguard_phase_harness` ×2, ambidextrous `aegis_prosthetic_arm` ×2 [both pre-loaded for Left/Right side-swapping & single-arm install-cap testing], portable `sanctuary_dome_projector`) **plus both toggleable weapon prosthetics** (`aegis_blade_arm` & `aegis_arc_arm`, pre-loaded with `reactorfuel` rods), stocked `medcabinet` (`bonesaw` ×2 + surgical recovery meds: Plastiseal, Morphine, Blood Packs, Saline, Chloral Hydrate, Naloxone), standard & Fulgurium cells, 1H/2H weapons, `empgrenade`s, `fabricator`, `deconstructor` | `No Battery` state vs. cell insertion, `Bag`-slot EVA-compatible Helios belt, Vanguard Phase Discharge + Double-360° Interference check, **Right-Click mouse-aimed** Aegis-IV (`0.85×` speed while raised) & Heavy Bulwark Prosthetic Arm (`180 HP`, `140°` / `125 px` one-way team-cover arc, `0.35 s` ramp-up, `0.60×` heavy-advance move speed while projecting w/ zero release linger, scooters allowed, mutual exclusion with Buckler & single-arm install limit using the adjacent `bonesaw` + meds), **Fire Mode toggle (`Mode 0 ↔ Mode 1`)** on `aegis_blade_arm` & `aegis_arc_arm` (and pairing Bulwark Left + Blade/Arc Right), EMP `3.5×` counterplay |
| **Station 4 — Breach-Seal, Dome & EVA Airlock** | Local 1-click `subshield_breachseal` (starts OFF, dim red lens) beside outer shell, pre-wired `sanctuary_dome_projector` (starts OFF), spare `subshield_retrofit_small`/`large` EVA kits **+ spare `bastion_turret_module_small`/`large` turret retrofit modules** + wrench/screwdriver/cutter/welder/wires, 3× stocked `divingsuitlocker`s (**vanilla `divingsuit` baseline + pre-loaded `aegis_combat_divingsuit` + pre-loaded `aegis_abyss_divingsuit`**), stern airlock + lit exterior **EVA Retrofit Test Pad** | Clicking **`[E]`** locally on `subshield_breachseal` to engage it (dim red OFF → bright emerald ON Standby → pulsing cyan-emerald Sealing) and observe 75% flood reduction across up to 2 simultaneous same-room breaches (`300 px`) while cutting/welding outer hull, adjusting Sanctuary Dome **`100–280 px` Dome Radius** & observing `(r/180)^1.5` (`0.70×–1.94×`) power scale, equipping both shielded EVA diving suits, installing/detaching spare `bastion_turret_module_*` kits on the Bow Coilgun via its Periscope/Loader/Turret, and swimming outside to bolt EVA retrofit pods onto the exterior test pad |
| **Exterior Hull** | Dorsal `coilgun` (**with Small Bastion Turret Shield**, `75° / 3.2 m`), ventral `flakcannon` (**with Heavy Bastion Turret Shield**, `90° / 4.4 m`), bow-dorsal unshielded `coilgun` (for hands-on module install testing), stern-dorsal `subshield_retrofit_small` (fixed `90°` outward hull barrier, `3.0 m`), lit **EVA Retrofit Test Pad** | ~50 px conformal Core envelope vs. turret-mounted Bastion shields rotating & firing alongside live weapons vs. fixed bolted EVA hull barriers, hull-mount shield collar hardware visuals, Shipyard per-turret & core/retrofit upgrades |

---

## 1. Fastest Sub Editor Setup (4 Pre-Wired Item Assemblies)

The mod ships **4 ready-to-use Sub Editor `ItemAssembly` kits** under `mod/Content/ItemAssemblies/`:

| Assembly | Identifier | Pre-Wired Contents | Wires Needed |
|---|---|---|---|
| **Aegis-360 Shield Bay** | `aegis_360_shield_bay` | `subshield_core_360` + `subshield_capacitor` (`power_out -> power_in`) + `subshield_console` | 2 power wires (`JB -> capacitor`, `JB -> console`) |
| **Aegis-720 Heavy Shield Bay** | `aegis_720_heavy_shield_bay` | `subshield_phase_emp` + `subshield_capacitor` (`7,500 kW` out, `power_out -> power_in`) + `subshield_console` | 2 power wires (`JB -> capacitor`, `JB -> console`) |
| **Auto-Track Focus Circuit** | `aegis_autotrack_focus_circuit` | `lever` (`signal_out -> set_state`) + `relaycomponent` (OFF by default) | 2 signal wires (`core impact_angle_out -> relay signal_in1`, `relay signal_out1 -> core set_angle`) |
| **Auto Breach-Seal Kit** | `aegis_auto_breachseal_kit` | `subshield_breachseal` + `waterdetector` (`signal_out -> set_state`) | 1 power wire (`JB -> breachseal power_in`) |

1. Open your submarine in **Sub Editor** → **Item Assemblies** and drop **`Aegis-360 Shield Bay`** (or **`Aegis-720 Heavy Shield Bay`**) into an engineering or operations compartment.
2. **Run just 2 power wires** from any submarine **Junction Box (`power`)**:
   - `Junction Box [power]` → `subshield_capacitor [power_in]`
   - `Junction Box [power]` → `subshield_console [power_in]`
3. *(Optional)* Move `subshield_console` up to the Command Bridge—the console communicates directly with mounted **360° Cores & Fixed EVA Retrofits** on the same submarine via native plugin dispatch without needing extra signal wires. If you link (`Space`) the console to specific 360° Core or Fixed Retrofit items, it scopes its controls strictly to those linked units; if left unlinked, it auto-discovers all mounted **360° Cores & Fixed EVA Retrofits** aboard the same submarine (Periscope turrets and local Breach-Seals are operated directly and appear passively on the MiniMap).

---

## 2. Step-by-Step Wiring Diagrams

### Diagram 1 — Inline Capacitor-Buffered Aegis-360 Core + Bridge Console

Putting a `subshield_capacitor` (`900 kW·min`, `7,500 kW` max output, `800 kW` max recharge; keep recharge slider `<= 75%` to avoid overheat wear) inline between your main Junction Box and `subshield_core_360` (or `subshield_phase_emp`, both featuring a `1.5 s` Soft-Start power ramp) buffers combat shield surges so your reactor grid stays stable. The Bridge Console (`subshield_console`) discovers and manages mounted 360° Cores & Fixed Retrofits on the submarine directly once powered—no signal wires between console and core are required:

```text
  [Reactor] ===> [Main Junction Box]
                      │        │
              power   │        │ power (80 kW)
                      ▼        ▼
            ┌──────────────────┐   ┌───────────────────────────────┐
            │subshield_capacitor│  │       subshield_console       │
            │   (900 kW·min)   │   │  (Bridge Tactical Terminal)   │
            │  power_in        │   │  power_in                     │
            │  power_out ──────┼──┐│  condition_out                │
            └──────────────────┘  │└───────────────────────────────┘
                                  │     (direct per-unit control)
                                  ▼
                        ┌──────────────────────────────────────────┐
                        │            subshield_core_360            │
                        │  power_in        shield_hp_out           │
                        │  set_state       hit_detected_out        │
                        │  focus_mode_in   impact_angle_out        │
                        │  overcharge_in   overload_out            │
                        │  set_angle       state_out               │
                        └──────────────────────────────────────────┘
```

> **Tip:** Set `subshield_capacitor`'s Recharge Rate slider to `50–70%` (`400–560 kW`) on vanilla fission submarines—staying at or below `75%` prevents supercapacitor-style thermal deterioration while smoothly recharging between fights.

---

### Diagram 2 — Turret-Mounted Bastion Shield Emitter (Existing Weapon Turret + Supercapacitor)

Instead of consuming a weapon hardpoint, **`bastion_turret_module_small`** (`3,200 mk`, fits Coilgun / Chaingun / Pulse Laser / H&H & modded small turrets) and **`bastion_turret_module_large`** (`5,500 mk`, fits Railgun / Flak Cannon / Double Coilgun / Thales & modded heavy turrets) retrofit directly onto **any existing weapon turret** — zero extra wiring required! Install either in the Outpost **Shipyard → Customize** tab per turret, OR carry the physical module to the turret's **Periscope**, **Ammo Loader**, or **exterior Turret (EVA)** and interact (detach anytime with a Wrench):

```text
  [Junction Box] ──power──► [Supercapacitor] (20 kW·min, 10% eff, 1,000 kW max recharge)
                                   │
                              power_out  (shared by weapon shots + active shield draw!)
                                   ▼
  [Periscope]                ┌──────────────────────────────────────────────┐
   │ position_out ──────────►│  Any Existing Weapon Turret                  │
   │ trigger_out (LMB) ─────►│  (Coilgun / Pulse Laser / Railgun / Flak...) │
   │                         │  + Bolted Bastion Turret Shield Emitter      │
   │  [F] Key / HUD Button ─►│    • Shield ON/OFF (0 kW when OFF)           │
   └──────────────────────── │    • Follows Turret.BarrelRotation & Limits  │
                             │    • One-way outward weapon fire             │
                             └──────────────────────────────────────────────┘
```

- **Gunner Controls (No Conflict With Firing or Exiting):** **LMB** always fires the weapon normally, and **`RMB`** always exits the Periscope normally. Press your rebindable **Turret Shield key (default `F`, configurable in Settings → Mod Settings → Aegis Energy Shields or via the shortcut in Settings → Controls)** OR click the compact **`SHIELD` toggle button** docked beside the vanilla supercapacitor indicator on the Periscope HUD. Turret shields are activated directly from their Periscope (not from the Bridge Shield Console).
- **Supercapacitor Energy Tension:** When OFF, the shield draws **`0 kW`**. When ON, it draws efficiency-normalized power through the turret's linked **`Supercapacitor`** (`40/85 kW` cap-side = **`400/850 kW` reactor-equiv** Small; `70/125 kW` cap-side = **`700/1,250 kW` reactor-equiv** Heavy). Firing rapidly while shielding drains the same Supercapacitor — engineers can tune the recharge slider higher (risking vanilla >70% overheat wear), or gunners can cycle shields tactically during monster charges. Active emitter wear (`0.05–0.08%/s`) routes safely onto the interior `Supercapacitor` so bots never attempt EVA repairs.
- **Weapon Swap Preservation:** Swapping between same-tier weapons at a Shipyard (e.g., `Coilgun → Pulse Laser` or `Railgun → Flak Cannon`) transfers the installed Bastion Turret Shield automatically; uninstalling back to an empty hardpoint cleanly ejects the detached module item inside the submarine.
- **Layering & Legacy Compatibility:** Turret shields absorb incoming kinetic hits **before** interior 360° cores. Existing saves/custom subs containing legacy standalone `subshield_emitter_small/large` + `subshield_capacitor_loader` hardpoints continue working normally (`canbebought="false"`) and can be uninstalled back to vanilla weapons at any Shipyard.

---

### Diagram 3 — Automated Reactive Auto-Focusing Shield Circuit

Route `impact_angle_out` through an intermediate **`RelayComponent`** (or `MemoryComponent` / `SignalCheckComponent`) into `set_angle` so an Aegis-360 Core or Bastion emitter automatically swings its focused reinforced arc (`30°` on cores, `90°–105°` clamped to mount sweep on Bastions) toward the last impact bearing. Barotrauma drops direct item-to-self signals, so an intermediate circuit component is required (this matches the Station 2 Auto-Track Demo on `AEV-01 Aegis Proving Ground`). Optionally combine `hit_detected_out` with a `Delay` + `Signal Check` to engage Focus Mode automatically for 12 seconds after impact:

```text
  ┌─────────────────────────────────────────────────────────────────────┐
  │                        subshield_core_360                           │
  │                                                                     │
  │  impact_angle_out ──► [RelayComponent (signal_in1 -> signal_out1)]  │
  │                                                      │              │
  │                                                      ▼              │
  │                                                  set_angle          │
  │                                                                     │
  │  hit_detected_out ──► [Delay Component: 12s, ResetWhenSignalRecvd]  │
  │         │                             │                             │
  │         │ (pulse "1")                 │ (after 12s quiet: "0")      │
  │         ▼                             ▼                             │
  │  [Signal Check: Target="1", Out="1", False=""] ──► focus_mode_in    │
  │  [Delay Out -> Signal Check: Target="1", Out="0"]─► focus_mode_in   │
  └─────────────────────────────────────────────────────────────────────┘
```

- **Simpler Variant (Always Focused, Auto-Tracking):** Wire `impact_angle_out` → `RelayComponent [signal_in1]` and `RelayComponent [signal_out1]` → `set_angle` on `subshield_core_360` (in **Focus Mode 30°**) or on any steerable `subshield_emitter_*` hardpoint turret. Adding a lever to `RelayComponent [set_state]` lets the crew toggle auto-tracking on and off. *(Note: EVA Retrofit Kits `subshield_retrofit_*` are permanently fixed hull barriers with no aiming pins.)*

---

### Diagram 4 — Navigation Terminal Custom "Raise Shields" Bridge Button

Give the Captain a one-click emergency shield button directly on the `navterminal` plus bridge status warning lamps:

```text
  [Navigation Terminal]
   ├── signal_out1 ("RAISE SHIELDS") ──► subshield_core_360 [toggle]
   │                                     (or subshield_emitter_* / subshield_retrofit_* [toggle])
   │
  [subshield_core_360]
   ├── state_out    ──► [Cyan Indicator Light]   (lit when shields are online)
   └── overload_out ──► [Red Alarm Buzzer / Lamp] (fires on collapse or EMP trip)
```

---

### Diagram 5 — Home & Harbor Player Outpost Defense Setup

All submarine shield emitters and cores also protect **player-owned outposts** against hostile attack submarines and monster waves:

```text
  [Outpost Reactor / Junction Grid]
    ├──► [subshield_capacitor] ──► [subshield_core_360]      (360° outpost hull bubble)
    ├──► [subshield_capacitor] ──► [subshield_emitter_large] (Outpost turret hardpoint)
    ├──► [subshield_breachseal]                              (Near outer airlocks/hulls)
    └──► [sanctuary_dome_projector] (power_in)               (Docking airlock chokepoint)
```

- Research **`Hull Containment Engineering`** (`aegis_hull_containment`) at a Descendant Research Station to unlock `blueprint_*` placement entries in the **Device Catalog** (`devicecatalog`), fabricator recipes, and outpost turret swaps (`OutpostSwappableInfos`).
- Wire `sanctuary_dome_projector` (`power_in`) to an outpost junction box near the docking bay so defenders can shoot outward through a continuously powered 450 HP hardlight barrier during boarding attacks.

---

## 3. Complete `ConnectionPanel` Pin Reference

All pin names below match `mod/Content/Items/SubmarineShields.xml`, `mod/Content/Items/ShieldRetrofitKits.xml`, and `mod/Content/Items/PersonalShields.xml` verbatim.

### 3.1 `subshield_core_360` & `subshield_phase_emp` (Base & Heavy 360° Shield Cores)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | Power feed (`1,200 kW` sustain / `2,800 kW` peak on Base `subshield_core_360`; `2,400 kW` / `5,200 kW` on Heavy `subshield_phase_emp`) |
| `toggle` | Input | Any non-empty / `"1"` | Toggles shield On/Off |
| `set_state` | Input | `"0"` / `"1"` | Explicitly disables (`0`) or enables (`1`) the shield |
| `focus_mode_in` | Input | `"0"` / `"1"` | Sets `0` = **360° Bubble** (enables Crush-Depth Buffer), `1` = **30° Focused Arc** (`0.50×` drain, `-35%` sustain power, `+50%` knockback, Crush Buffer disabled; anti-cheese rim contact drain remains `100%`) |
| `set_angle` | Input | Float `0`–`360` | Sets the 30° Focus Mode aim bearing in degrees (`0°` = bow/right, `90°` = dorsal/up, `180°` = stern/left, `270°` = ventral/down) |
| `set_recharge_rate` | Input | Float `0`–`100` (or `0.1`–`1.0`) | Sets capacitor recharge throttle (`10%`–`100%`) |
| `overcharge_in` | Input | `"0"` / `"1"` | Toggles Overcharge (`+35%` absorption & knockback, `2.5%/s` condition wear) |
| `shield_hp_out` | Output | Integer `0`–`100` | Current shield HP percentage |
| `capacitor_charge_out` | Output | Integer `0`–`100` | Charge % of linked/upstream shield capacitor |
| `state_out` | Output | `"0"` / `"1"` | `"1"` while shield is active and operational |
| `focus_mode_out` | Output | `"0"` / `"1"` | `"1"` while operating in 30° Focus Mode |
| `hit_detected_out` | Output | `"1"` (pulse) | Emits a brief `"1"` pulse each time the shield absorbs an impact |
| `impact_angle_out` | Output | Float `0`–`359` | World bearing (degrees) of the most recent absorbed hit |
| `overload_out` | Output | `"0"` / `"1"` | `"1"` during collapse lockout or EMP disruption |
| `power_load_out` | Output | Integer kW | Live electrical power demand in kW (ideal for reactor load-shedding / alarm circuits) |
| `condition_out` | Output | Integer `0`–`100` | Physical device condition percentage |

### 3.2 `subshield_emitter_small`, `subshield_emitter_large` *(Steerable Turrets)* & `subshield_retrofit_small`, `subshield_retrofit_large` *(Fixed Barriers)*

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | Power feed (`450–950 kW` idle; up to `1,550–2,900 kW` recharging) |
| `position_in` *(Turrets only)* | Input | Degrees (Periscope) | Live aim angle from a wired `periscope` (clamped to turret sweep limits) |
| `trigger_in` *(Turrets only)* | Input | `"0"` / `"1"` | **Hybrid Periscope trigger:** Click when OFF → **ON (`0 ms`)**; quick tap (`< 0.45 s`) when ON → **OFF on release**; hold (`>= 0.45 s`) when ON → **Overcharge Surge** until release (stays ON); single vanilla button pulses toggle ON/OFF |
| `toggle` | Input | Any non-empty / `"1"` | Toggles emitter/barrier On/Off |
| `set_state` | Input | `"0"` / `"1"` | Explicitly disables (`0`) or enables (`1`) the emitter/barrier |
| `set_angle` *(Turrets only)* | Input | Float `0`–`360` | Sets turret facing angle (clamped to mount sweep limits) |
| `set_recharge_rate` | Input | Float `0`–`100` (or `0.1`–`1.0`) | Sets recharge throttle (`10%`–`100%`) |
| `overcharge_in` | Input | `"0"` / `"1"` | Enables (`1`) or disables (`0`) Overcharge |
| `shield_hp_out` | Output | Integer `0`–`100` | Current shield HP percentage |
| `capacitor_charge_out` | Output | Integer `0`–`100` | Linked/upstream capacitor charge % |
| `state_out` | Output | `"0"` / `"1"` | `"1"` while emitter is active |
| `hit_detected_out` | Output | `"1"` (pulse) | Pulse on absorbed impact |
| `impact_angle_out` | Output | Float `0`–`359` | Bearing of last absorbed impact |
| `overload_out` | Output | `"0"` / `"1"` | `"1"` during collapse or EMP lockout |
| `power_load_out` | Output | Integer kW | Live electrical power demand in kW |
| `condition_out` | Output | Integer `0`–`100` | Physical condition percentage |

### 3.3 `subshield_breachseal` (Hardlight Breach-Seal Projector)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | `60 kW` idle; bursts `1,000 kW` (1/2) – `2,000 kW` (2/2) while sealing up to `2` same-room hull breaches within `300 px` |
| `toggle` / `set_state` | Input | Pulse / `"0"`–`"1"` | Toggles or sets standby/active state (starts **OFF**; syncs bidirectionally with the local `[E]` wall switch — ideal for wiring a **Water Detector** to `set_state`) |
| `shield_hp_out` | Output | Integer `0`–`100` | Current containment integrity % |
| `state_out` | Output | `"0"` / `"1"` | `"1"` when actively sealing breaches |
| `hit_detected_out` | Output | `"1"` (pulse) | Pulse when breach-seal activates or takes pressure stress |
| `overload_out` | Output | `"0"` / `"1"` | `"1"` on collapse/EMP lockout |
| `power_load_out` | Output | Integer kW | Live electrical power demand in kW (`60` idle / `1,000–2,000` sealing) |
| `condition_out` | Output | Integer `0`–`100` | Physical condition % (`1.6%/s` wear while sealing) |

### 3.4 `subshield_console` (Aegis Shield Control Console)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | `80 kW` (min voltage `0.4`) |
| `condition_out` | Output | Integer `0`–`100` | Physical console condition % |

> *(Bridge Console commands dispatch directly per-unit over the native plugin protocol to auto-discovered or `Space`-linked 360° Cores and Fixed Retrofits—no signal wires between the console and shield cores are required.)*

### 3.5 `subshield_capacitor` & `subshield_capacitor_loader`

| Pin Name | Direction | Available On | Function |
|---|---|---|---|
| `power_in` | Input | Both | Grid power input (`maxRechargeSpeed` `800 kW` / `700 kW`; incurs overheat wear above `75%` recharge rate) |
| `power_out` | Output | Both | High-discharge shielded output (`7,500 kW` / `3,500 kW`) |
| `charge_%` | Output | Both | Current charge percentage (`0`–`100`) |
| `set_rate` | Input | Both | Sets capacitor recharge rate (`0`–`100`) |
| `condition_out` | Output | Both | Device condition percentage |
| `charge`, `charge_rate`, `load_value_out`, `power_value_out`, `disable_output` | Output / Input | `subshield_capacitor` only | Standard Barotrauma `PowerContainer` telemetry & cutoff pins |

### 3.6 `sanctuary_dome_projector` (Wired Personal Deployable)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | Optional wired feed (`180 kW` idle / `450 kW` recharging at default `180 px`, scaled by `max(0.70, (r/180)^1.5)` across `100–280 px`); supersedes internal battery drain when powered by an energized grid (Fulgurium cell boosts apply only on battery power) |
| `toggle` / `set_state` | Input | Pulse / `"0"`–`"1"` | Remote On/Off switch (starts **OFF** by default on spawn/placement) |
| `shield_hp_out` / `state_out` | Output | `0`–`100` / `"0"`–`"1"` | Dome HP % and active status |

---

## 4. Diegetic Machine UI & Controls Guide

Submarine shield controls follow Barotrauma's natural crew roles — **360° Hull Cores & Fixed EVA Retrofits** are managed individually from the **Bridge Shield Tactical Terminal (`subshield_console`)**, **Turret-Mounted Bastion Shields** activate strictly from their **Periscope** via the rebindable **Turret Shield key (default `F`)** or docked **Periscope HUD `SHIELD` button** without interrupting gunnery or `RMB` exit, and **Hardlight Breach-Seal Projectors** flip on and off with a **1-click `[E]` bulkhead switch** right beside the breach. Hardware cores and retrofits remain free of bare-hand management popups (use a **Screwdriver + `E`** to rewire/repair, a **Wrench + `E`** to detach attachable units or turret emitter modules, or automate via `ConnectionPanel` signals; AI bots repair interior units normally). Every Aegis UI uses **standard Barotrauma-native machine controls and typography** (`SubHeadingFont` / `Font` / `SmallFont`, warm cream `GUIStyle` palette, `PowerButton`, `SwitchHorizontal`, `DeviceProgressBar`, and `DeviceSliderSeeThrough` — no generic tickbox lists):

- **Bridge Shield Tactical Terminal (`subshield_console`, `760×500` min — 360° Cores & Fixed EVA Retrofits):**
  - **Target Selector (`◀` / `▶`):** Cycle individually between connected **360° Cores and Fixed EVA Retrofits** (`1/N · Unit Name`; opens automatically on an active shield or the first connected unit, with no bulk grid mode). Each toggle activates or tunes **one shield unit at a time** without clobbering other shields, preserving **multi-shield stacking**.
  - **Left Viewport — Live Interactive Submarine Hull Diagram:** Renders the submarine's live rooms and active hull breaches (`MiniMap`), overlaid with online **adaptive rounded-box 360° shield shells**, **conformal `30°` Focus wedges**, and **fixed outward EVA Retrofit barriers**, highlighting the selected unit alongside a fading crimson impact chevron — plus faint read-only passive overlays of active Periscope Turret Shields and Breach-Seals.
  - **Click, drag, scroll, or use cardinal quick-aim buttons (`Bow` / `Stern` / `Dorsal` / `Ventral`)** on the hull diagram (`0°` = bow/right, `90°` = dorsal/up, `180°` = stern/left, `270°` = ventral/down) to rotate the selected 360° Core's **Focus Mode (30°)** aim immediately, while **Fixed Barriers** remain locked to their hull normal.
  - **Right Control Deck:** Round **`Power`** button + LED, `Status` / `Power Load` / unit telemetry (**Crush Buffer `+300 m` / `+500 m`**, **EMP Resistance `55%`**, **`Fixed Barrier`** on retrofits), **`Focus Mode (30°)`** and **`Overcharge`** switches, **`Bearing`** & **`Mode`** tiles, draggable **`Recharge Rate`** lever (`10%–100%`), `Integrity` & `Capacitor` bars, and **live Outpost Upgrade summary tooltips** showing installed `Energy Shields` upgrade levels and effective bonuses.
- **Periscope Shield Pod (`bastion_turret_module_small` / `bastion_turret_module_large`):**
  - Manning any `periscope` connected to a turret equipped with a Bastion Shield Emitter renders a compact Barotrauma-native **Shield Pod** docked cleanly beside the vanilla supercapacitor charge bar (zero overlap with ammo slots or power bar): a clickable **`SHIELD` toggle button** (shield icon + LED, clicking does not fire the weapon), live **Integrity bar** (hover tooltip showing HP, `+kW` load, active hotkey & rebind path), fault-only annunciator (`LOW VOLT`, `REBOOT`, `EMP`), and a brief fading **`[F] / Click: Toggle Shield`** hint reflecting your current `TurretShieldToggleKey` binding.
  - *(Legacy standalone `subshield_emitter_small/large` hardpoints retain their bottom-center Gunner HUD, world-space sweep stop brackets, and Hybrid LMB toggle/hold-Overcharge controls.)*
- **Local 1-Click Breach-Seal Bulkhead Switch (`subshield_breachseal`):**
  - Starts **OFF** by default (`defaultEnabled="false"`, steady **dim crimson-red** pilot lens on mounted units; unlit dark smoked glass when detached). Pressing **`[E]` bare-handed** on a wall-mounted Breach-Seal flips it ON/OFF immediately with tactile switch audio and unmistakable **Traffic-Light indicator optics** (**bright emerald green** = ON Standby, **pulsing electric cyan-emerald** = Actively Sealing up to `2` same-room breaches within `300 px`, **pulsing amber** = Low Voltage / Low HP, **flashing crimson** = Collapsed, **flashing violet** = EMP) — **no modal window blocking your view during a flooding emergency**.
  - Loose/unmounted projectors sitting on shelves or floors automatically disable switch picking so `[E]` picks them up cleanly; **Screwdriver + `E`** rewires/repairs, **Wrench + `E`** detaches, and wiring a **Water Detector** to `set_state` stays 100% synced with the physical switch in SP & MP.
- **Shield Capacitors (`subshield_capacitor` / `subshield_capacitor_loader`):** Retain Barotrauma's native `PowerContainer` UI so engineers can inspect charge and tune capacitor recharge rate locally.
- **Sanctuary Dome Machine Panel (`sanctuary_dome_projector`, `540×340` min):** Standalone deployable panel docking cleanly beside its 2-battery container (`allowuioverlap="false"`), featuring a round **`Power`** button, **`Dome Radius` lever (`100–280 px`)** with live **`Power Draw`** readout (`(r/180)^1.5`), `Integrity` bar, and live circular dome coverage preview. Starts **OFF** by default so deployed domes never waste batteries until switched on.
- **Personal Shield HUD Strips:** Non-overlapping vertically stacked `CenterLeft` equipment strips (`OuterClothes` top, `Bag` middle, `LeftHand` / `LeftHandProsthetic` or `RightHandProsthetic` bottom) with `Power` button + LED + shield integrity / battery % bar (shows **`No Battery`** when unpowered and **`Interference`** if two 360° shields conflict), **`Hold RMB to aim`** hint on `aegis_directional_shield` and `aegis_prosthetic_arm` (optional **`Hold RMB: Anchor Shield`** hint, amber **`Anchored`** status badge, and cosmetic `energyshield_anchored` affliction icon remain available for custom `immobilizeWhileProjecting="true"` XML definitions), and **`Discharge`** button + violet `Phase Charge` bar on Vanguard.

---

## 5. Campaign Retrofit, Station Store & Shipyard Upgrade Guide

You do **not** have to edit `.sub` files to buy, install, swap, or level up energy shields during an ongoing campaign on any **vanilla or custom submarine**:

1. **Buy, Learn Schematics & Bolt On Shields Across All 5 Biomes:**
   - Outpost, City, Engineering, Military, Research, Armory, Medical, and Mining merchants follow Barotrauma's real `Biomes.xml` difficulty bands: **Cold Caverns (`diff 0–15`)**, **Europan Ridge (`15–35`)**, **Aphotic Plateau (`35–50`)**, **The Great Sea (`50–65`)**, and **Hydrothermal Wastes (`65+`)**:
     - **Always-Craftable Infrastructure (no recipe required):** `subshield_console` (`1,100 mk`, `diff 0` B1) and `subshield_capacitor` (`2,200 mk`, `diff 15` B2).
     - **Dual-Path Submarine Shields (Store OR Schematic Crafting):** `subshield_breachseal` (`1,500 mk`, `diff 15`), `subshield_retrofit_small` (`2,400 mk` retail / `3,600 mk` swap, `diff 15`), `subshield_core_360` (`3,600 mk` retail / `5,400 mk` swap, `diff 20`), and `subshield_retrofit_large` (`3,800 mk` retail / `6,200 mk` swap, `diff 35`) can be bought finished at specialist stores or fabricated via their outpost-buyable schematics; `subshield_phase_emp` (Heavy Core) is craft-only via schematic (`diff 50`) or swapped in-place at Shipyards (`8,800 mk`). Submarine mount caps enforce **max `1` 360° Core** and **max `2` EVA Hull Retrofits** per submarine.
     - **Craft-Only Personal, Cybernetic, Dome & Diving Suit Gear (`sold="false"`):** All 9 personal items unlock crew-wide via the **13 outpost-buyable fabrication schematics** in `mod/Content/Items/ShieldBlueprints.xml` (plus rare difficulty-gated wreck/alien-ruin drops and optional Home & Harbor Research), using biome-native materials and focused primary crafting skill gates (`35–70`). Personal gear & prosthetic weapons scale `+8% / +16% / +24%` via `<Quality>`; submarine shields gain physical `Condition` durability from `<Quality>` while Outpost Upgrades scale HP & regen.
   - Equip a store-bought or fabricated `subshield_core_360` in your hands, **hold `RMB` (Aim) + click `LMB` (Shoot)** to mount it onto an interior bulkhead (no wrench needed to attach; Wrench + `E` detaches it later), wire it behind a `subshield_capacitor`, and mount a `subshield_console` the same way (auto-detects all mounted shields on the same sub once powered).
2. **Shipyard Core, Turret & Retrofit Swaps (`Customize → Energy Shields`):**
   - **Upgrade Shield Core In-Place (`shieldcore`):** Any wall-mounted **`Aegis-360 Shield Core`** (`5,400 mk` swap) automatically enables `AllowSwapping` on vanilla and custom subs so you can swap it directly into an **`Aegis-720 Heavy Shield Core`** (`8,800 mk` swap; campaign-gated until late biomes or recipe unlock) at Outpost Shipyards without rewiring! All `ConnectionPanel` wires, wall mount, settings, and purchased `Energy Shields` upgrades carry over cleanly, and previously purchased cores can be re-swapped back for free.
   - **Upgrade EVA Retrofit Barriers In-Place (`shieldretrofit`):** Bolted exterior **`Bastion Hull Retrofit Emitter (Small)`** (`3,600 mk` swap) pods can likewise be swapped directly into **`Bastion Hull Retrofit Emitter (Heavy)`** (`6,200 mk` swap; campaign-gated until Aphotic Plateau / recipe unlock) at stations, preserving all through-hull wires and outward orientation.
   - **Per-Turret Bastion Shield Retrofit (`Customize` Tab OR Physical Module):** Equip any small weapon turret with a **Small Bastion Turret Shield Emitter** (`3,200 mk`, Biome 2+) or any heavy weapon turret with a **Heavy Bastion Turret Shield Emitter** (`5,500 mk`, Biome 3+) directly per-turret inside Outpost **Customize** — OR buy/fabricate the physical Holdable module (`bastion_turret_module_small` / `bastion_turret_module_large`) and install it anytime by interacting with the turret's **Periscope**, **Ammo Loader**, or exterior **Turret** (Wrench detaches cleanly and returns the module). Installed turret emitters survive same-tier weapon swaps automatically, scale with your submarine's `Energy Shields` Outpost Upgrades, and never take up a weapon hardpoint! *(Legacy standalone `subshield_emitter_small/large` hardpoints remain uninstallable back to vanilla turrets on existing saves.)*
3. **EVA Exterior Hull Retrofit Emitters (Vanilla & DLC):**
   - Buy or fabricate **`Bastion Hull Retrofit Emitter (Small)`** (`subshield_retrofit_small`, unlocked via `blueprint_recipe_hull_defense` or DLC Research) / **`Bastion Hull Retrofit Emitter (Heavy)`** (`subshield_retrofit_large`, unlocked via `blueprint_recipe_retrofit_large` or DLC Research), paired with **`subshield_console`** (always craftable without a recipe and stocked from Biome 1; legacy `ShieldTalents_Standalone.xml` overrides are retired).
   - Carry the pod in both hands outside on EVA, **hold `RMB` (Aim)** near any solid exterior submarine or friendly outpost hull wall until the emerald flush-snap & shield-arc preview locks on, and **click `LMB` (Shoot)** to bolt it directly onto the outer hull (**no wrench needed to attach**; equip a Wrench + press `E` later to detach and relocate; **max `2` retrofits per submarine**).
   - Connect `power_in` (and optional control/telemetry wires) through the hull to an interior junction box or shield capacitor — the **fixed outward hull barrier (`90°/300 px` Small, `100°/440 px` Heavy) activates automatically once bolted and powered**, persists across campaign saves and swaps, and appears in both your **`subshield_console`** and Shipyard **Customize** tab (unmounted spares in crates/shelves stay hidden).
4. **6 Outpost Station Upgrade Modules (`Upgrades → Energy Shields` & `Shield Capacitors`):**
   - **Energy Shields (`shieldgenerators` — applies to all mounted Cores, Bastion Turrets, EVA Retrofits & Breach-Seals):**
     - **Containment Field Capacity** (`aegis_shield_capacity`, `2,000 mk` base + alloy/alien ingots, Max `5` — T1: `1`, T2: `3`, T3: `5`, Attack `+1`): **`+12%`** Max Shield HP (`+60%` Lv.5 / `+72%` Attack Lv.6) & `+10%` physical durability per level.
     - **Shield Recharge Rate** (`aegis_shield_recharge`, `1,800 mk` base, Max `4` — T1: `1`, T2: `2`, T3: `4`, Scout `+1`): **`+15%`** shield recharge speed (`1.60×` Lv.4 / `1.75×` Scout Lv.5) & `-10%` low-skill repair duration per level.
     - **Harmonic Power Efficiency** (`aegis_shield_efficiency`, `1,800 mk` base, Max `4` — T1: `1`, T2: `2`, T3: `4`, Transport `+1`): **`-6%`** electrical kW draw per level across sustain, recharge, Focus Mode & Overcharge (down to `0.70×` floor = up to `-24%` Lv.4 / `-30%` Transport Lv.5).
     - **Rapid Recovery Coils** (`aegis_shield_reboot`, `2,000 mk` base, Max `3` — T1: `0`, T2: `2`, T3: `3`, Scout `+1`): **`-10%`** post-hit recharge delay, collapse lockout & EMP lockout per level (up to `-30%` Lv.3 / `-40%` Scout Lv.4) + `-8%` repair skill requirement *(unlocks on Tier 2+ submarines)*.
     - **Phase-Insulated Dampeners** (`aegis_shield_hardening`, `2,400 mk` base, Max `3` — T1: `0`, T2: `2`, T3: `3`, Attack `+1`): **`-8%`** incoming EMP & energy damage (floor `0.70×`, `-24%` Lv.3 / `-30%` Attack Lv.4) + **`-10%`** active emitter heat wear & passive deterioration per level (floor `0.70×`) *(unlocks on Tier 2+ submarines)*.
   - **Shield Capacitors (`shieldcapacitors` — applies to both `subshield_capacitor` AND `subshield_capacitor_loader`):**
     - **Shield Capacitor Overhaul** (`aegis_capacitor_overhaul`, `1,800 mk` base, Max `3` — T1: `1`, T2: `2`, T3: `3`, Transport `+1`): **`+10%`** storage capacity & **`+10%`** max recharge speed per level (`+30%` Lv.3 / `+40%` Transport Lv.4).
5. **Home & Harbor `devicecatalog` Blueprints & Outpost Swaps (DLC Active):**
   - Once researched, purchase and place `blueprint_subshield_core_360`, `blueprint_subshield_breachseal`, `blueprint_subshield_phase_emp`, `blueprint_subshield_capacitor`, `blueprint_subshield_console`, and `blueprint_sanctuary_dome_projector` directly inside **both your submarine and player-owned outposts** using the **Device Catalog**, and swap Base↔Heavy Cores, Small↔Heavy Retrofits, and Bastion Emitters via `OutpostSwappableInfos`.

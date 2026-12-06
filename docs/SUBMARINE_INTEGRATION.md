# Submarine & Outpost Integration Guide

This handbook covers everything submarine builders, captains, and campaign engineers need to wire, operate, upgrade, and retrofit **Aegis Energy Shields** onto any custom submarine, vanilla submarine, or **Home & Harbor** player-owned outpost.

> See also: [README](../README.md) · [Shield Catalog & Balance Reference](SHIELD_CATALOG_AND_BALANCE.md) · [Architecture & Contributing Guide](ARCHITECTURE_AND_CONTRIBUTING.md)

---

## 1. Fastest Sub Editor Setup (2 Wires — Pre-Wired Item Assembly)

The mod ships a ready-to-use Sub Editor `ItemAssembly` named **`Aegis-360 Shield Bay`** (`mod/Content/ItemAssemblies/AegisShieldAssemblies.xml`).

1. Open your submarine in **Sub Editor**.
2. Open the **Item Assemblies** tab and drop **`Aegis-360 Shield Bay`** into an engineering or operations compartment.
3. The assembly already includes and pre-wires:
   - `subshield_capacitor` (`power_out`) → `subshield_core_360` (`power_in`)
   - `subshield_core_360` (`shield_hp_out`) → `subshield_console` (`shield_hp_in`)
   - `subshield_core_360` (`hit_detected_out`) → `subshield_console` (`hit_detected_in`)
   - `subshield_console` (`set_state_out`) → `subshield_core_360` (`set_state`)
   - `subshield_console` (`focus_mode_out`) → `subshield_core_360` (`focus_mode_in`)
   - `subshield_console` (`angle_out`) → `subshield_core_360` (`set_angle`)
4. **Run just 2 power wires** from any submarine **Junction Box (`power`)**:
   - `Junction Box [power]` → `subshield_capacitor [power_in]`
   - `Junction Box [power]` → `subshield_console [power_in]`
5. *(Optional)* Move `subshield_console` up to the Command Bridge—its telemetry and control wires remain attached, and the console also auto-discovers all shields aboard the same submarine.

---

## 2. Step-by-Step Wiring Diagrams

### Diagram 1 — Inline Capacitor-Buffered Aegis-360 Core + Bridge Console

Putting a `subshield_capacitor` (`1,800 kW·min`, `4,500 kW` max output, `1,200 kW` max recharge) inline between your main Junction Box and `subshield_core_360` prevents sudden `2,200–4,800 kW` shield spikes from browning out your reactor grid.

```text
  [Reactor] ===> [Main Junction Box]
                      │        │
              power   │        │ power (80 kW)
                      ▼        ▼
            ┌──────────────────┐   ┌───────────────────────────────┐
            │subshield_capacitor│  │       subshield_console       │
            │  (1,800 kW·min)  │   │  (Bridge Tactical Terminal)   │
            │  power_in        │   │  power_in                     │
            │  power_out ──────┼──┐│  set_state_out  ──────────┐   │
            └──────────────────┘  ││  focus_mode_out ─────────┐│   │
                                  ││  overcharge_out ────────┐││   │
                                  ││  angle_out      ───────┐│││   │
                                  ││  shield_hp_in   ◄─────┐││││   │
                                  ││  hit_detected_in◄────┐│││││   │
                                  │└──────────────────────┼┼┼┼┼┼───┘
                                  ▼                       ││││││
                        ┌─────────────────────────────────┴┴┴┴┴┴───┐
                        │            subshield_core_360            │
                        │  power_in        shield_hp_out    ───────┘
                        │  set_state       hit_detected_out ───────┘
                        │  focus_mode_in                           │
                        │  overcharge_in                           │
                        │  set_angle                               │
                        └──────────────────────────────────────────┘
```

> **Tip:** Set `subshield_capacitor`'s Recharge Rate slider to `50–70%` (`600–840 kW`) on vanilla fission submarines so your reactor recovers smoothly between fights without frying junction boxes.

---

### Diagram 2 — Periscope-Steered Bastion Hardpoint Emitter + Loader

Bastion emitters (`subshield_emitter_small` / `subshield_emitter_large`) mount on standard turret hardpoints and can be steered live by a gunner at a `periscope`—or switched to **FIXED** mode to hold a quadrant unattended.

```text
  [Junction Box] ──power──► [subshield_capacitor_loader] (900 kW·min, 2,800 kW out)
                                       │
                                  power_out
                                       ▼
  [Periscope]                ┌──────────────────────────────┐
   │ position_out ──────────►│  subshield_emitter_small /   │
   │ trigger_out  ──────────►│  subshield_emitter_large     │
   └──────────────────────── │  power_in                    │
                             │  position_in   (aim angle)   │
                             │  trigger_in    (overcharge)  │
                             │  toggle / set_state          │
                             └──────────────────────────────┘
```

- **Hardpoint Link:** In Sub Editor, link (`Space`) `subshield_emitter_*` to its `subshield_capacitor_loader` (and any `turretcover`). During a campaign, swapping a turret at a Shipyard automatically swaps its linked ammo loader into `subshield_capacitor_loader`!
- **Layering:** Directional Bastion emitters absorb incoming hits **before** interior 360° cores, protecting your high-wattage core from routine monster bites.

---

### Diagram 3 — Automated Reactive Auto-Focusing Shield Circuit

Wire `impact_angle_out` straight into `set_angle` so an Aegis-360 Core (or Bastion emitter) automatically snaps its 110° reinforced arc toward whatever just hit the submarine—and optionally use `hit_detected_out` with a `Delay` + `Signal Check` to engage Focus Mode automatically for 12 seconds after impact!

```text
  ┌─────────────────────────────────────────────────────────────────────┐
  │                        subshield_core_360                           │
  │                                                                     │
  │  impact_angle_out ──────────────────────────────────► set_angle     │
  │                                                                     │
  │  hit_detected_out ──► [Delay Component: 12s, ResetWhenSignalRecvd]  │
  │         │                             │                             │
  │         │ (pulse "1")                 │ (after 12s quiet: "0")      │
  │         ▼                             ▼                             │
  │  [Signal Check: Target="1", Out="1", False=""] ──► focus_mode_in    │
  │  [Delay Out -> Signal Check: Target="1", Out="0"]─► focus_mode_in   │
  └─────────────────────────────────────────────────────────────────────┘
```

- **Simpler Variant (Always Focused, Auto-Tracking):** Just run a single wire from `impact_angle_out` → `set_angle` on `subshield_core_360` (set to **FOCUS 110°**) or on any `subshield_emitter_*` / `subshield_retrofit_*` (set to **STEER**). Every incoming hit instantly swings the barrier toward the threat bearing!

---

### Diagram 4 — Navigation Terminal Custom "Raise Shields" Bridge Button

Give the Captain a one-click emergency shield button directly on the `navterminal` plus bridge status warning lamps:

```text
  [Navigation Terminal]
   ├── signal_out_1 ("RAISE SHIELDS") ──► subshield_core_360 [toggle]
   │                                      (or subshield_console / emitter [toggle])
   │
  [subshield_core_360]
   ├── state_out    ──► [Cyan Indicator Light]   (lit when shields are online)
   └── overload_out ──► [Red Alarm Buzzer / Lamp] (fires on collapse or EMP trip)
```

---

### Diagram 5 — Home & Harbor Player Outpost Defense Setup

All submarine shield emitters and cores seamlessly protect **player-owned outposts** against hostile attack submarines and monster waves:

```text
  [Outpost Reactor / Junction Grid]
    ├──► [subshield_capacitor] ──► [subshield_core_360]      (360° outpost hull bubble)
    ├──► [subshield_capacitor] ──► [subshield_emitter_large] (Outpost turret hardpoint)
    ├──► [subshield_breachseal]                              (Near outer airlocks/hulls)
    └──► [sanctuary_dome_projector] (power_in)               (Docking airlock chokepoint)
```

- Research **`Aegis Hull Containment`** (`aegis_hull_containment`) at a Descendant Research Station to unlock `blueprint_*` placement entries in the **Device Catalog** (`devicecatalog`) and outpost turret swaps (`OutpostSwappableInfos`).
- Wire `sanctuary_dome_projector` (`power_in`) to an outpost junction box near the docking bay so defenders can shoot outward through a continuously powered 450 HP hardlight barrier during boarding attacks.

---

## 3. Complete `ConnectionPanel` Pin Reference

All pin names below match `mod/Content/Items/SubmarineShields.xml`, `mod/Content/Items/ShieldRetrofitKits.xml`, and `mod/Content/Items/PersonalShields.xml` verbatim.

### 3.1 `subshield_core_360` & `subshield_phase_emp` (Hull Containment & Phase-Null Cores)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | Power feed (`2,200 kW` idle / `4,800 kW` peak on Aegis-360; `1,100 kW` / `2,900 kW` on Phase-Null) |
| `toggle` | Input | Any non-empty / `"1"` | Toggles shield On/Off |
| `set_state` | Input | `"0"` / `"1"` | Explicitly disables (`0`) or enables (`1`) the shield |
| `focus_mode_in` | Input | `"0"` / `"1"` | Sets `0` = **360° Bubble**, `1` = **110° Focused Arc** *(on Phase-Null, enabling Focus automatically exits Stealth)* |
| `set_angle` | Input | Float `0`–`360` | Sets the 110° Focus Mode aim bearing in degrees (`0°` = bow/right, `90°` = dorsal/up, `180°` = stern/left, `270°` = ventral/down) |
| `phase_mode_in` *(Phase-Null only)* | Input | `"0"` / `"1"` | Sets `0` = Standard Anti-Energy, `1` = Acoustic Phase Stealth (`300 kW`, -40% noise; exits Focus Mode) |
| `set_recharge_rate` | Input | Float `0`–`100` (or `0.1`–`1.0`) | Sets capacitor recharge throttle (`10%`–`100%`) |
| `overcharge_in` | Input | `"0"` / `"1"` | Toggles Overcharge (`+35%` absorption & knockback, `2.5%/s` condition wear) |
| `shield_hp_out` | Output | Integer `0`–`100` | Current shield HP percentage |
| `capacitor_charge_out` | Output | Integer `0`–`100` | Charge % of linked/upstream shield capacitor |
| `state_out` | Output | `"0"` / `"1"` | `"1"` while shield is active and operational |
| `focus_mode_out` | Output | `"0"` / `"1"` | `"1"` while operating in 110° Focus Mode |
| `hit_detected_out` | Output | `"1"` (pulse) | Emits a brief `"1"` pulse each time the shield absorbs an impact |
| `impact_angle_out` | Output | Float `0`–`359` | World bearing (degrees) of the most recent absorbed hit |
| `overload_out` | Output | `"0"` / `"1"` | `"1"` during collapse lockout or EMP disruption |
| `condition_out` | Output | Integer `0`–`100` | Physical device condition percentage |

### 3.2 `subshield_emitter_small`, `subshield_emitter_large`, `subshield_retrofit_small`, `subshield_retrofit_large`

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | Power feed (`450–850 kW` idle; up to `1,550–2,800 kW` recharging) |
| `position_in` | Input | Degrees (Periscope) | Live aim angle from a linked `periscope` (active when not in Fixed Mode) |
| `trigger_in` | Input | `"0"` / `"1"` | Periscope trigger activates temporary Overcharge while held |
| `toggle` | Input | Any non-empty / `"1"` | Toggles emitter On/Off |
| `set_state` | Input | `"0"` / `"1"` | Explicitly disables (`0`) or enables (`1`) the emitter |
| `set_angle` | Input | Float `0`–`360` | Sets emitter facing angle (works in both Steer and Fixed modes) |
| `set_recharge_rate` | Input | Float `0`–`100` (or `0.1`–`1.0`) | Sets recharge throttle (`10%`–`100%`) |
| `overcharge_in` | Input | `"0"` / `"1"` | Enables (`1`) or disables (`0`) Overcharge |
| `shield_hp_out` | Output | Integer `0`–`100` | Current shield HP percentage |
| `capacitor_charge_out` | Output | Integer `0`–`100` | Linked/upstream capacitor charge % |
| `state_out` | Output | `"0"` / `"1"` | `"1"` while emitter is active |
| `hit_detected_out` | Output | `"1"` (pulse) | Pulse on absorbed impact |
| `impact_angle_out` | Output | Float `0`–`359` | Bearing of last absorbed impact |
| `overload_out` | Output | `"0"` / `"1"` | `"1"` during collapse or EMP lockout |
| `condition_out` | Output | Integer `0`–`100` | Physical condition percentage |

### 3.3 `subshield_breachseal` (Hardlight Breach-Seal Projector)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | `60 kW` idle; bursts `1,200–2,600 kW` while sealing hull breaches within `400 px` |
| `toggle` / `set_state` | Input | Pulse / `"0"`–`"1"` | Toggles or sets standby/active state |
| `shield_hp_out` | Output | Integer `0`–`100` | Current containment integrity % |
| `state_out` | Output | `"0"` / `"1"` | `"1"` when actively sealing breaches |
| `hit_detected_out` | Output | `"1"` (pulse) | Pulse when breach-seal activates or takes pressure stress |
| `overload_out` | Output | `"0"` / `"1"` | `"1"` on collapse/EMP lockout |
| `condition_out` | Output | Integer `0`–`100` | Physical condition % (`1.6%/s` wear while sealing) |

### 3.4 `subshield_console` (Aegis Shield Control Console)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | `80 kW` (min voltage `0.4`) |
| `shield_hp_in` | Input | Float `0`–`100` | Optional wired telemetry input from a core/emitter |
| `hit_detected_in` | Input | Pulse `"1"` | Optional wired hit-alert input |
| `set_state_out` | Output | `"0"` / `"1"` | Emitted when Master Power is toggled on the console |
| `focus_mode_out` | Output | `"0"` / `"1"` | Emitted when **360° Bubble / Focus 110°** switch changes |
| `overcharge_out` | Output | `"0"` / `"1"` | Emitted when **OVERCHARGE** switch changes |
| `phase_mode_out` | Output | `"0"` / `"1"` | Emitted when **PHASE STEALTH** switch changes |
| `angle_out` | Output | Float `0`–`359` | Emitted when clicking/dragging an aim bearing on the live hull diagram |
| `condition_out` | Output | Integer `0`–`100` | Physical console condition % |

### 3.5 `subshield_capacitor` & `subshield_capacitor_loader`

| Pin Name | Direction | Available On | Function |
|---|---|---|---|
| `power_in` | Input | Both | Grid power input (`maxRechargeSpeed` `1,200 kW` / `900 kW`) |
| `power_out` | Output | Both | High-discharge shielded output (`4,500 kW` / `2,800 kW`) |
| `charge_%` | Output | Both | Current charge percentage (`0`–`100`) |
| `set_rate` | Input | Both | Sets capacitor recharge rate (`0`–`100`) |
| `condition_out` | Output | Both | Device condition percentage |
| `charge`, `charge_rate`, `load_value_out`, `power_value_out`, `disable_output` | Output / Input | `subshield_capacitor` only | Standard Barotrauma `PowerContainer` telemetry & cutoff pins |

### 3.6 `sanctuary_dome_projector` (Wired Personal Deployable)

| Pin Name | Direction | Signal Format | Function |
|---|---|---|---|
| `power_in` | Input | Electrical Power | Optional wired feed (`60 kW` idle / `180 kW` recharging at default `180 px`, scaled by `(r/180)^1.5` across `100–280 px`); supersedes internal battery drain when powered by an energized grid |
| `toggle` / `set_state` | Input | Pulse / `"0"`–`"1"` | Remote On/Off switch (starts **OFF** by default on spawn/placement) |
| `shield_hp_out` / `state_out` | Output | `0`–`100` / `"0"`–`"1"` | Dome HP % and active status |

---

## 4. Diegetic Machine UI & Controls Guide

Every Aegis device uses **Barotrauma-native machine controls** (no generic tickbox lists):

- **Bridge Shield Tactical Terminal (`subshield_console`, `680×420`):**
  - **Left Viewport — Live Interactive Submarine Hull Diagram:** Renders the submarine's live rooms and active hull breaches (`MiniMap`), overlaid with all online shield bubbles, **conformal `110°` outer-ellipse Focus wedges**, Bastion sector arcs, Breach-Seal `400 px` emerald rings, and a fading crimson tick showing the last impact bearing.
  - **Click or drag anywhere on the hull diagram** to rotate the Focus Mode / directional aim vector immediately (`0°` = bow/right, `90°` = dorsal/up, `180°` = stern/left, `270°` = ventral/down).
  - **Right Control Deck:** Fleet status readout (`ONLINE`, live kW draw, capacitor %), round **`PowerButton`** (Master Shields), **`360° BUBBLE | FOCUS 110°`** switch, **`OVERCHARGE`** switch, **`PHASE STEALTH`** toggle (drops Phase-Null idle draw to `300 kW` and lowers submarine sonar/AI noise by 40% at `-60%` kinetic HP; automatically exits Focus Mode), draggable **`RECHARGE`** lever (`10%–100%`), and compact per-shield HP bars.
- **Core Panels (`subshield_core_360` / `subshield_phase_emp`, `580×360`):** Mini hull diagram with click-to-aim conformal outer-ellipse Focus Mode, round `PowerButton`, `360° / FOCUS 110°` switch, `OVERCHARGE` (and `PHASE STEALTH` on Phase-Null), `RECHARGE` lever, and live crush-depth buffer status badge (`+500m READY` in 360° vs. `360° ONLY` in Focus).
- **Directional Emitter & Retrofit Panels (`540×340`):** Live emitter-centered conformal sector diagram with click-to-aim, `PowerButton`, **`STEER | FIXED`** switch, `OVERCHARGE` switch, and `RECHARGE` lever.
- **Breach-Seal Panel (`480×280`):** Live `400 px` emerald coverage circle over the hull diagram showing active breach count + `PowerButton`.
- **Sanctuary Dome Machine Panel (`sanctuary_dome_projector`, `500×300`):** Full Barotrauma-native deployable panel docking cleanly beside its 2-battery container (`allowuioverlap="false"`), featuring a round **`PowerButton`**, **`RADIUS` lever (`100–280 px`)** with live **`PWR SCALE`** readout (`(r/180)^1.5`), `DeviceProgressBar`, and live circular dome coverage preview. Starts **OFF** by default so deployed domes never waste batteries until switched on.
- **Personal Shield HUD Strips:** Non-overlapping vertically stacked `CenterLeft` equipment strips (`OuterClothes` top, `Bag` middle, `LeftHand`/`Prosthetic` bottom) with `PowerButton` + LED + shield HP / battery % bar (shows **`NO BATTERY`** when unpowered and **`INTERFERENCE`** if two 360° shields conflict), **`SILENT`** switch on Helios-360 (hides glow & hum near monsters while still blocking damage), **`HOLD RMB TO AIM`** hint on mouse-aimed directional shields (`aegis_directional_shield` & `aegis_prosthetic_arm`), and **`DISCHARGE`** button + violet `PhaseCharge` bar on Vanguard.

---

## 5. Campaign Retrofit & Upgrade Guide

You do **not** have to edit `.sub` files to add energy shields during an ongoing campaign:

1. **Shipyard Hardpoint Swaps (Vanilla & DLC):**
   - Visit any Colony, Military, or Descendant Shipyard → **Customize** tab.
   - Swap any **Small Turret Hardpoint** (`basicturret`) into a **Bastion Small Directional Emitter** (`5,500 mk`) or any **Large Turret Hardpoint** (`largeturret`) into a **Bastion Heavy Directional Emitter** (`8,500 mk`).
   - Linked turret loaders automatically convert into **`subshield_capacitor_loader`** (`900 kW·min`, `2,800 kW` max output), and existing periscopes work immediately.
2. **EVA Exterior Hull Retrofit Kits (Vanilla & DLC):**
   - Fabricate **`subshield_retrofit_small`** or **`subshield_retrofit_large`**.
   - Swim outside on EVA (with a Wrench/equipping the kit) and **attach directly onto any solid exterior submarine or outpost hull wall** (`Holdable attachable="true"`).
   - Connect `power_in` (and optional signal wires) with a Screwdriver + Wire to an interior junction box or shield capacitor—**through-hull wiring** is supported automatically, and mounted retrofits persist across campaign saves and level transitions!
3. **3-Tier Shipyard Upgrades (`UpgradeCategory="shieldgenerators"`):**
   - Visit any Shipyard → **Upgrades** tab under **Shield Generators**:
     - **Aegis Containment Capacitors** (`aegis_shield_capacity`, `2,500 mk` base): `+15%` max shield HP & `+10%` physical durability per level (Attack class gets `+1` max level).
     - **Rapid Field Inductors** (`aegis_shield_recharge`, `2,200 mk` base): `+15%` shield recharge rate & `+5%` durability per level (Scout class gets `+1` max level).
     - **Superconducting Coils** (`aegis_shield_efficiency`, `2,000 mk` base): `-10%` power consumption per level (Transport class gets `+1` max level).
4. **Home & Harbor `devicecatalog` Blueprints (DLC Active):**
   - Once researched, purchase and place `blueprint_subshield_core_360`, `blueprint_subshield_breachseal`, `blueprint_subshield_phase_emp`, `blueprint_subshield_capacitor`, `blueprint_subshield_console`, and `blueprint_sanctuary_dome_projector` directly inside **both your submarine and player-owned outposts** using the **Device Catalog**.

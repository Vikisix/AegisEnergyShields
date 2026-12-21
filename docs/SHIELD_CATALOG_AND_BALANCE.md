# Shield Catalog & Balance Reference

Complete player statistics, **360° Bubble vs. 30° Focus Mode** tradeoffs, crafting recipes, Standalone vs. Home & Harbor progression paths, and combat/counterplay mechanics for **Aegis Energy Shields**.

> All numbers below are verified directly against [`mod/Content/ShieldDefinitions.xml`](../mod/Content/ShieldDefinitions.xml) and item XMLs.  
> See also: [README](../README.md) · [Submarine & Outpost Integration Guide](SUBMARINE_INTEGRATION.md) · [Architecture & Contributing Guide](ARCHITECTURE_AND_CONTRIBUTING.md)

---

## 1. Personal (Crew) Energy Shields

| Shield | Identifier | Slot | Max HP | Coverage | Recharge Delay / Rate | Collapse / EMP Lockout | Battery Drain (Idle / Per HP) | Special Mechanics |
|---|---|---|---|---|---|---|---|---|
| **Aegis-IV Hardlight Buckler** | `aegis_directional_shield` | `LeftHand` *(stows in `Bag`)* | `120` | Straight **Right-Click cursor-aimed** planar wall (`~224 px` tall) | `4.0 s` / `20 HP/s` | `7.0 s` / `6.0 s` | `1.00/s` *(only while aiming; `0/s` retracted)* / `0.25/HP` rech. + `0.05/HP` hit | Hold **Right-Click (Aim)** to project a straight edge-projected hardlight barrier (blocks mid-flight projectiles & beams, works while firing a 1H sidearm); solo LMB **Kinetic Repulse Bash** spends `15%` shield charge + `4.0` battery |
| **Helios-360 Containment Belt** | `helios_personal_shield` | `Bag` *(`slots="Bag"`, EVA + Diving Suit compatible)* | `150` | `360°` omni | `6.0 s` / `18 HP/s` | `10.0 s` / `8.0 s` | `1.00/s` / `0.25/HP` rech. + `0.05/HP` hit | Wears alongside any diving suit for continuous omnidirectional EVA protection (`~100 s` / `200 s` Fulgurium); Interference Priority `1` |
| **Sanctuary Dome Projector** | `sanctuary_dome_projector` | Deployable (`attachable="true"`, **starts OFF**) | `450` | `360°`, **adjustable `100–280 px`** *(default `180 px`)* | `8.0 s` / `30 HP/s` | `12.0 s` / `8.0 s` | `1.40/s` / `0.20/HP` rech. + `0.04/HP` hit *(or wired `60 / 180 kW`)* × **`(r/180)^1.5`** | **One-way barrier:** blocks hostile projectiles & slows (`0.55×`) / pushes (`18` force) creatures while letting friendly crew shoot outward; accepts 2× `mobilebattery` or wired `power_in`; radius slider scales power from **`0.45×` (`100 px`) to `1.94×` (`280 px`)** |
| **Vanguard Phase-Capacitor Harness** | `vanguard_phase_harness` | `OuterClothes` *(heavy breacher rig)* | `260` | `360°` (`180°` front `0.70×` drain = `~371` front eff. HP) | `5.5 s` / `24 HP/s` | `10.0 s` / `8.0 s` | `1.40/s` / `0.25/HP` rech. + `0.05/HP` hit | Powered **4,000 m emergency pressure seal**; stores `0.5` **Phase Charge** per HP absorbed (max `100`) for a `220 px` radial `3.5 s` stun + `140` impulse discharge (`12.0` battery cost); Interference Priority `2` |
| **Aegis-Link Prosthetic Arm** | `aegis_prosthetic_arm` | `LeftHandProsthetic` **or** `RightHandProsthetic` *(single-arm limit; Vanilla v1.15+ & DLC)* | `260` | Heavy body-anchored `170°` one-way arc (`145 px` radius / `~289 px` span, **Right-Click aimed**) | `5.0 s` / `22 HP/s` | `8.5 s` / `8.0 s` | `1.10/s` *(only while aiming; `0/s` retracted)* / `0.20/HP` rech. + `0.04/HP` hit | Ambidextrous single-arm prosthetic (**left OR right arm, never both simultaneously**); holding **Right-Click (Aim)** deploys a wide directional bulwark that intercepts projectiles, lasers, melee, and explosions in flight to shelter you and teammates behind you (one-way outward fire) while **anchoring movement in place** (walking, climbing, swimming, and scooters blocked; aim/fire freely, release RMB to move, or toggle HUD Power OFF for mobile 2H gunplay) |
| **Aegis-EVA Combat Containment Suit** | `aegis_combat_divingsuit` | `OuterClothes` *(full EVA diving suit; fits `divingsuitlocker`)* | `170` | `360°` omni *(waterproof `underwaterSealed`)* | `5.0 s` / `20 HP/s` | `9.0 s` / `7.5 s` | `0.95/s` *(no underwater +25% penalty!)* / `0.22/HP` rech. + `0.04/HP` hit | **O₂ + 1× Battery Cell** (locker refills Slot 0 O₂ only); **`4,000 m` base hull → `6,000 m` shield-boosted seal** (clamps immediately back to `4,000 m` if shield collapses/EMP'd/dry/OFF); `+10%` walk, `+10%` swim, `+15%` prop; keeps `-0.5 s` underwater cooling while bypassing underwater drain & EMP/energy penalties; Interference Priority `2` |
| **Abyssal Aegis-Phase Diving Suit** | `aegis_abyss_divingsuit` | `OuterClothes` *(deep-abyss EVA diving suit; fits `divingsuitlocker`)* | `280` | `360°` (`180°` front `0.75×` drain = `~373` front eff. HP; `underwaterSealed`) | `4.5 s` / `26 HP/s` | `8.5 s` / `6.0 s` | `1.25/s` *(no underwater +25% penalty!)* / `0.20/HP` rech. + `0.04/HP` hit | **O₂ (`-0.25/s` rebreather) + 2× Battery Cells**; **`5,750 m` base hull → `10,000 m` shield-boosted abyssal seal** (clamps immediately back to `5,750 m` if shield drops); **EMP-hardened (`2.0×`)**; `+15%` walk, `+20%` swim/prop, `+35%` FlowResistance; keeps `-0.5 s` water-cooling while bypassing underwater drain & EMP/energy penalties; Interference Priority `2` |

### 1.1 Cybernetic Weapon Arm Prosthetics (`SwappableProsthetic`, Vanilla v1.15+ & DLC)

Both offensive arm prosthetics use Barotrauma's native toggleable **`SwappableProsthetic`** (`PreviousFireMode` toggles Left arm, `NextFireMode` toggles Right arm between **Mode 0 free hand** ↔ **Mode 1 deployed glowing weapon** with its removable `mobilebattery` slot right on the hotbar), and pair cleanly with **`aegis_prosthetic_arm`** on the opposite limb:

| Prosthetic Arm | Parent / Child IDs | Slot & Activation | Combat Stats & Battery Draw | Fulgurium & Special Mechanics |
|---|---|---|---|---|
| **Aegis Hardlight Blade Arm** | `aegis_blade_arm` → `aegis_energy_blade` | `LeftHandProsthetic` or `RightHandProsthetic` *(Fire Mode toggle)* | `0.75 s` reload, `105 px` range; **Powered:** `+24` burn, `+12` lacerations, `+16` EMP (`0.35` pen), `2.5%` battery/hit; **Unpowered fallback:** `10` lac / `2` struct / `3` item | **Fulgurium:** `1.25×` plasma damage, `0.50` penetration, `+22` EMP, `1.8%`/hit; EMP disrupts hostile personal shields (`3.5×` EMP / `1.5×` Energy) and slices `DamagedByMeleeWeapons` / alien doors (`+28` / `+35` Fulgurium) |
| **Aegis Arc/EMP Disruptor Arm** | `aegis_arc_arm` → `aegis_arc_emitter` | `LeftHandProsthetic` or `RightHandProsthetic` *(Fire Mode toggle)* | `0.25 s` charge, `0.85 s` reload, `650 px` hitscan; **Baseline:** `14` shock, `14` burn, `0.6 s` stun, `15` EMP (`5.5%`/shot) | **Anti-Alien Overload (`2.35×` std / `2.50×` Fulgurium):** `+22`/`+28` direct `internaldamage` + flat `45`/`55` EMP spike vs. `IsMachine` / `ancientalien` / `EmpVulnerability > 0` (*Fractal/Portal Guardians*, *Defensebots*, *Repairbots*), damages alien ruin turrets/generators (`65` primary / `45` chain `×1.25` Fulgurium + drains generator charge), and chains up to **2 hops** (`220 px`, `0.65×`/`0.45×` falloff) while **strictly sparing friendly crew and friendly sub electronics** (`4.0%`/shot on Fulgurium) |

---

## 2. Submarine & Outpost Energy Shields

### 2.1 Complete Stat Matrix (Including 360° Bubble vs. 30° Focus Mode)

| Shield & Mode | Identifier & Mount | Coverage | Raw HP | Effective HP *(Kinetic / Energy)* | Sustain / Peak Power | Delay / Rate / Lockout | Active Wear / Notes |
|---|---|---|---|---|---|---|---|
| **Aegis-360 Shield Core *(Base — 360° Bubble)*** | `subshield_core_360` *(Interior)* | `360°` conformal hull | `900` | `900` / `600` | `1,200 kW` / `2,800 kW` | `5.0 s` / `20 HP/s` *(up to `55`/`62`)* / `12 s` (`10 s` EMP) | `0.10%/s` idle heat wear; **+300 m Crush-Depth Buffer** (`0.60×` scale, `75 HP/s` max drain) |
| **Aegis-360 Shield Core *(Base — 30° Focus Mode)*** | `subshield_core_360` *(Interior)* | **`30°` aimed** *(flanks open)* | `900` | **`~2,571`** *(0.35× drain; `~3,471` Overcharged)* / `~1,714` | **`780 kW`** *(-35%)* / `2,380 kW` | `5.0 s` / `20 HP/s` / `12 s` | **`+50%` melee knockback**; **Crush-Depth Buffer disabled** while focused |
| **Aegis-720 Heavy Shield Core *(Heavy — 360° Shield)*** | `subshield_phase_emp` *(Interior)* | `360°` conformal hull | `1,800` | `1,800` / **`6,000`** *(0.30× energy)* | `2,400 kW` / `5,200 kW` | `4.5 s` / `40 HP/s` *(up to `110`/`124`)* / `10 s` (`3 s` EMP on collapse) | `0.18%/s` idle heat wear; **+500 m Crush-Depth Buffer** (`1.00×` scale, `90 HP/s` max drain); **`0.25×` EMP** + **35%** EMP-to-charge |
| **Aegis-720 Heavy Shield Core *(Heavy — 30° Focus Mode)*** | `subshield_phase_emp` *(Interior)* | **`30°` aimed** *(flanks open)* | `1,800` | **`~5,143`** *(0.35× drain; `~6,943` Overcharged)* / **`~17,143`** *(0.35× × 0.30×)* | **`1,560 kW`** *(-35%)* / `4,360 kW` | `4.5 s` / `40 HP/s` / `10 s` (`3 s` EMP on collapse) | **`+50%` melee knockback**; **Crush-Depth Buffer disabled** while focused; strong anti-Sarissa Laser / Thales Cannon defense |
| **Bastion Small Emitter** | `subshield_emitter_small` *(`basicturret` swap)* | **`90°` arc / `360 px`** local umbrella (`180°` sweep) | `1,000` | `1,000` / `667` | **`450 kW`** / `1,550 kW` | `3.5 s` / `30 HP/s` *(up to `82.5`/`93`)* / `8 s` (`7 s` EMP) | **`0%/s` idle wear**, rotating dish, inherits hardpoint `RotationLimits`, **Periscope-operated** (LMB tap ON/OFF, hold `>= 0.45 s` Overcharge, Gunner HUD + stop fan), **absorbs before Core** |
| **Bastion Heavy Emitter** | `subshield_emitter_large` *(`largeturret` swap)* | **`105°` arc / `500 px`** local umbrella (`180°` sweep) | `2,000` | `2,000` / `1,333` | **`750 kW`** / `2,550 kW` | `4.0 s` / `55 HP/s` *(up to `151.3`/`170.5`)* / `9 s` (`8 s` EMP) | **`0%/s` idle wear**, rotating dish, inherits hardpoint `RotationLimits`, **Periscope-operated** (LMB tap ON/OFF, hold `>= 0.45 s` Overcharge, Gunner HUD + stop fan), **absorbs before Core** |
| **Bastion Hull Retrofit Emitter (Small)** | `subshield_retrofit_small` *(EVA exterior)* | **`110°` fixed / `300 px`** outward barrier | `850` | `850` / `567` | `500 kW` / `1,700 kW` | `4.0 s` / `25 HP/s` *(up to `68.8`/`77.5`)* / `8.5 s` (`7.5 s` EMP) | Carry outside on EVA, **hold `RMB` + click `LMB`** on any outer hull wall (Wrench detaches); **auto-activates once installed & powered**, permanently locked to hull normal, `2.2×` efficiency, `0%/s` idle wear (Console-managed) |
| **Bastion Hull Retrofit Emitter (Heavy)** | `subshield_retrofit_large` *(EVA exterior)* | **`120°` fixed / `440 px`** outward barrier | `1,700` | `1,700` / `1,133` | `850 kW` / `2,800 kW` | `4.5 s` / `45 HP/s` *(up to `123.8`/`139.5`)* / `9.5 s` (`8.5 s` EMP) | Carry outside on EVA, **hold `RMB` + click `LMB`** on any outer hull wall (Wrench detaches); **auto-activates once installed & powered**, permanently locked to hull normal, `2.2×` efficiency, `0%/s` idle wear (Console-managed) |
| **Hardlight Breach-Seal Projector** | `subshield_breachseal` *(Interior bulkhead)* | **Same room (`300 px` radius, max `2` breaches)** | `600` | Cuts breach flooding by **75%** *(prioritizes worst leaks; spillover to overlapping units)* | `60 kW` idle / `1,200 kW` (1/2) – `2,600 kW` (2/2) sealing | `4.0 s` / `25 HP/s` *(up to `68.8`/`77.5`)* / `8 s` (`7 s` EMP) | Starts **OFF** *(dim red lens)*; **1-click `[E]` local wall switch** *(emerald ON Standby, pulsing cyan-emerald Sealing, amber Low V/HP, strobe red Collapsed, violet EMP; or Water-Detector `set_state` wire)*; `1.6%/s` wear while sealing |

### 2.2 Two-Tier 360° Shield Cores & Dedicated Bastion Emitters
- **Aegis-360 Shield Core (`subshield_core_360` — Base Core):** Mid-tier submarine shield sized for standard fission reactor budgets (`1,200 kW` sustain / `2,800 kW` peak, `0.10%/s` wear, `900 HP`, `20 HP/s` base regen / `45 s` full recovery at Lv.0 — upgradable up to `2.75×` / `3.10×` via Outpost **Shield Recharge Rate**, `+300 m` Crush-Depth Buffer in 360°). Switching to **30° Focus Mode** (`780 kW` sustain) projects a concentrated conformal **`~2,571` effective HP** (`~3,471` Overcharged) directional parry arc (`+50%` knockback) while leaving the unused `330°` flanks open.
- **Aegis-720 Heavy Shield Core (`subshield_phase_emp` — Heavy EMP-Hardened Core):** Tier-3 late-campaign core requiring heavy reactor and capacitor bank infrastructure (`2,400 kW` sustain / `5,200 kW` peak, `0.18%/s` wear) in exchange for **double the HP (`1,800 HP`, `40 HP/s` base regen / `45 s` full recovery at Lv.0)**, a **`+500 m` Crush-Depth Buffer** in 360°, **75% EMP resistance** (`0.25×` EMP with **35% EMP-to-charge** absorption; its `3.0 s` EMP lockout triggers only if an EMP hit collapses the shield), and **`0.30×` energy damage** (`6,000` eff. HP in 360°, or **`~17,143` eff. anti-energy HP / `~5,143` eff. kinetic HP** in 30° Focus Mode at `1,560 kW` sustain).
- **Bastion Hardpoint Turrets (`subshield_emitter_*`) & EVA Hull Retrofits (`subshield_retrofit_*`):** Draw **2–5× less sustained power** (`450–850 kW`), incur **zero idle heat wear** (suitable for sustained patrol on vanilla fission reactors), and layer *in front* of interior cores so routine hits on that flank do not drain the 360° core. **Hardpoint Turrets** project steerable local umbrellas (`360–500 px`, `90°–105°` arcs) constrained to their physical outward coilgun-style sweep limits (`180°` default, inheriting recessed cutouts like Orca & Winterhalter) and are operated directly from their wired **Periscope ("gun control")** — click **LMB** to toggle ON/OFF (`0 ms` press-on), hold **LMB (`>= 0.45 s`)** while ON for **Overcharge Surge**, and step off to automatically park the turret on its last aimed bearing (with live Gunner HUD + world-space stop brackets). **EVA Retrofit Emitters** (`Bastion Hull Retrofit Emitter (Small)` / `(Heavy)`) mount directly onto outer hulls on EVA (**hold `RMB` to aim + click `LMB` to bolt**, no wrench needed to attach; Wrench + `E` detaches) and automatically generate a permanently **fixed outward barrier** (`300–440 px`, `110°–120°` arcs locked along the installed hull normal) as soon as wired to power, managed alongside 360° Cores from the Bridge Console.

### 2.3 Support Infrastructure (`Capacitors` & `Console`)

| Device | Identifier | Capacity / Start Charge | Max Output / Max Recharge | Efficiency | Notes |
|---|---|---|---|---|---|
| **Aegis Shield Capacitor Bank** | `subshield_capacitor` | `1,800 kW·min` / `450 kW·min` (`25%`) | `4,500 kW` / `1,200 kW` | `80%` | Buffers `~90 s` of Base Aegis-360 (`1,200 kW`) or `~45 s` of Heavy Aegis-720 (`2,400 kW`) sustain at 100% charge; smooth linear recharge (`ExponentialRechargeSpeed="False"`) |
| **Turret Shield Capacitor Loader** | `subshield_capacitor_loader` | `900 kW·min` / `225 kW·min` (`25%`) | `2,800 kW` / `900 kW` | `80%` | Auto-installed when swapping a hardpoint to a Bastion emitter |
| **Aegis Shield Control Console** | `subshield_console` | — | `80 kW` draw (`minVoltage="0.4"`) | — | Live submarine hull diagram + master/per-unit controls for **360° Cores & Fixed Retrofits** (+ passive read-only turret/Breach-Seal view) |

---

## 3. Campaign Station Store Availability, Shipyard Swaps & Crafting Recipes

### 3.1 Outpost Merchant Availability (Biome 1–3 Campaign Progression)

All base items are stocked across vanilla Outpost, City, Engineering, Military, Armory, Medical, Research, and Mining merchants (alongside Home & Harbor Descendants stores) so crews on **vanilla submarines** can purchase, install, and expand shield systems starting in **Biome 1 (Cold Caverns)**:

| Item | Base Price | Min Difficulty (Biome) | Vanilla Specialist Stores *(min..max stock)* | Notes |
|---|---:|---:|---|---|
| `aegis_directional_shield` | `450 mk` | `0` *(Cold Caverns)* | Outpost (`1..2`), City (`1..2`), Armory (`1..3`), Military (`1..3`), Research (`1..2`) | Starter personal directional barrier |
| `subshield_console` | `1,100 mk` | `0` *(Cold Caverns)* | Outpost (`0..1`), City (`1..2`), Engineering (`1..2`), Research (`1..2`), Mine (`0..1`) | Central Bridge Shield Tactical Terminal |
| `subshield_capacitor` | `1,400 mk` | `0` *(Cold Caverns)* | Outpost (`0..1`), City (`1..2`), Engineering (`1..3`), Research (`1..2`), Mine (`0..1`) | Inline `1,800 kW·min` surge buffer |
| `subshield_breachseal` | `1,600 mk` | `5` *(Cold Caverns)* | Outpost (`0..1`), City (`1..2`), Engineering (`1..2`), Research (`1..2`) | Emergency bulkhead breach sealer |
| `subshield_core_360` | `4,800 mk` | `10` *(Cold Caverns)* | Outpost (`0..1`), City (`1..1`), Engineering (`1..2`), Research (`1..1`), Military (`1..1`) | Mountable on any vanilla sub; swappable to Heavy Core at Shipyard |
| `subshield_retrofit_small` | `3,200 mk` | `10` *(Cold Caverns)* | Outpost (`0..1`), City (`1..2`), Engineering (`1..2`), Military (`1..2`) | EVA exterior barrier; swappable to Heavy Retrofit at Shipyard |
| `helios_personal_shield` | `900 mk` | `15` *(Europan Ridge)* | Outpost (`0..1`), City (`1..2`), Armory (`1..2`), Military (`1..2`), Research (`1..2`) | Bag-slot EVA-compatible 360° belt |
| `sanctuary_dome_projector` | `1,250 mk` | `20` *(Europan Ridge)* | Outpost (`0..1`), City (`1..2`), Engineering (`1..2`), Research (`1..2`), Military (`1..2`) | Deployable `100–280 px` one-way dome |
| `aegis_blade_arm` | `1,200 mk` | `20` *(Europan Ridge)* | City (`0..1`), Medical (`0..1`), Armory (`1..2`), Military (`1..2`) | Toggleable `Left`/`RightHandProsthetic` hardlight plasma blade (armor/shield/alien-door slicer) |
| `aegis_combat_divingsuit` | `1,250 mk` | `20` *(Europan Ridge)* | Outpost (`0..1`), City (`1..2`), Engineering (`1..2`), Research (`1..2`), Military (`0..1`), Armory (`1..2`) | Tier-1 Shielded EVA Diving Suit (`170 HP`, `4,000 m` hull / `6,000 m` seal, O₂ + 1× Battery) |
| `aegis_prosthetic_arm` | `1,400 mk` | `25` *(Europan Ridge)* | City (`0..1`), Medical (`1..2`), Research (`1..2`), Military (`0..1`) | Heavy bulwark `Left`/`RightHandProsthetic` (`170°`/`145 px` team-cover arc, roots while projecting; single-arm limit) |
| `subshield_retrofit_large` | `5,800 mk` | `25` *(Europan Ridge)* | City (`0..1`), Engineering (`1..2`), Military (`1..2`), Research (`0..1`) | Also swappable in-place from Small Retrofit |
| `aegis_arc_arm` | `1,600 mk` | `30` *(Aphotic Plateau)* | City (`0..1`), Medical (`0..1`), Research (`1..2`), Military (`0..1`) | Toggleable `Left`/`RightHandProsthetic` anti-alien arc/EMP disruptor (`650 px` hitscan + team-safe 2-hop chain) |
| `subshield_phase_emp` | `6,800 mk` | `30` *(Aphotic Plateau)* | City (`0..1`), Engineering (`1..1`), Research (`1..1`), Military (`1..2`) | Also swappable in-place from Base Aegis-360 Core |
| `vanguard_phase_harness` | `1,800 mk` | `35` *(Aphotic Plateau)* | City (`0..1`), Armory (`1..2`), Military (`1..2`), Research (`0..1`) | Heavy Tier-3 breacher harness |
| `aegis_abyss_divingsuit` | `2,300 mk` | `35` *(Aphotic Plateau)* | City (`0..1`), Research (`1..2`), Military (`1..2`), Armory (`0..1`) | Tier-2 Deep-Abyss Shielded Diving Suit (`280 HP`, EMP `2.0×`, `5,750 m` hull / `10,000 m` seal, O₂ + 2× Battery) |
| `subshield_emitter_small` / `_large` | `5,500` / `8,500 mk` | `0` *(Shipyard Swap)* | Shipyard **Customize** (`basicturret` / `largeturret`) | Auto-swaps linked loader to `subshield_capacitor_loader` |

### 3.2 Outpost Shipyard Upgrades & Generator Swapping

#### Station Upgrade Tree (`mod/Content/Upgrades/ShieldUpgradeModules.xml`)
Visit any Outpost Mechanic → **Upgrades** tab to level up **Energy Shields** (`shieldgenerators`, applying to all mounted Cores, Bastion Emitters, EVA Retrofits, and Breach-Seals) and **Shield Capacitors** (`shieldcapacitors`, applying to both `subshield_capacitor` and `subshield_capacitor_loader`). All upgrades apply live in SP & MP, persist across swaps and campaign transitions, and display in live tooltips on the **Aegis Shield Control Console**:

| Upgrade Module | Category | Base Price | Max Level *(T1 / T2 / T3 + Class)* | Effect Per Level *(Cap)* |
|---|---|---:|---|---|
| **Containment Field Capacity** (`aegis_shield_capacity`) | `Energy Shields` | `2,000 mk` | `5` *(T1: `2`, T2: `3`, T3: `5`; Attack `+1`)* | **`+15%`** Max Shield HP & **`+10%`** physical durability *(up to `+75%` / `+90%` HP)* |
| **Shield Recharge Rate** (`aegis_shield_recharge`) | `Energy Shields` | `1,800 mk` | `5` *(T1: `2`, T2: `3`, T3: `5`; Scout `+1`)* | **`+35%`** Shield Recharge Rate & **`-10%`** low-skill repair time *(up to `+175%` = `2.75×` at Lv.5 / `+210%` = `3.10×` on Scout Lv.6)* |
| **Harmonic Power Efficiency** (`aegis_shield_efficiency`) | `Energy Shields` | `1,800 mk` | `5` *(T1: `2`, T2: `3`, T3: `5`; Transport `+1`)* | **`-10%`** idle, recharge, Focus Mode & Overcharge kW draw *(down to `0.40×` floor = up to `-60%` power)* |
| **Rapid Recovery Coils** (`aegis_shield_reboot`) | `Energy Shields` | `2,000 mk` | `3` *(T1: `1`, T2: `2`, T3: `3`; Scout `+1`)* | **`-10%`** post-hit recharge delay, collapse lockout & EMP lockout *(floor `0.50×` = up to `-50%`)* + `-8%` repair skill req |
| **Phase-Insulated Dampeners** (`aegis_shield_hardening`) | `Energy Shields` | `2,400 mk` | `3` *(T1: `1`, T2: `2`, T3: `3`; Attack `+1`)* | **`-12%`** incoming EMP & energy damage + **`-15%`** active emitter heat wear *(floor `0.50×`)* + `-10%` passive deterioration |
| **Shield Capacitor Overhaul** (`aegis_capacitor_overhaul`) | `Shield Capacitors` | `1,800 mk` | `4` *(T1: `1`, T2: `2`, T3: `4`; Transport `+1`)* | **`+15%`** capacitor storage capacity & **`+15%`** max recharge speed *(covers both Capacitor Banks & Turret Loaders)* |

#### Shipyard Generator & Retrofit Swapping (`Customize → Energy Shields`)
- **Base ↔ Heavy Core Swap (`swapidentifier="shieldcore"`):** Any wall-mounted `Aegis-360 Shield Core` (`4,800 mk`) can be upgraded in-place to an `Aegis-720 Heavy Shield Core` (`6,800 mk`) at any Outpost Shipyard (including on **vanilla submarines** where you bolted on a store-bought core — mounted swappable shields automatically enable `AllowSwapping`, while unmounted spares stay hidden). All 15 `ConnectionPanel` wires, wall mount, settings, and purchased `Energy Shields` upgrade levels carry over automatically, and previously owned cores remain free to re-swap back.
- **Small ↔ Heavy EVA Retrofit Swap (`swapidentifier="shieldretrofit"`):** Installed exterior `Bastion Hull Retrofit Emitter (Small)` (`3,200 mk`) pods can likewise be swapped in-place to `Bastion Hull Retrofit Emitter (Heavy)` (`5,800 mk`) at stations preserving all 12 through-hull wires and hull orientation.

### 3.3 Crafting Recipes & Base Prices

All items craft on both standard **`fabricator`** and Home & Harbor **`descendantfabricator`** using vanilla base materials so the mod works without requiring DLC ownership.

| Item | Base Price | Skills Required | Ingredients |
|---|---|---|---|
| `aegis_directional_shield` | `450 mk` | Weapons `35`, Electrical `25` | 2× Titanium-Aluminium Alloy, 1× FPGA Circuit, 2× Copper, 1× Lithium, 1× Battery Cell |
| `helios_personal_shield` | `900 mk` | Electrical `50`, Weapons `45` | 2× Physicorium, 2× Fulgurium, 2× FPGA Circuit, 1× Ballistic Fiber, 1× Fulgurium Battery Cell |
| `sanctuary_dome_projector` | `1,250 mk` | Electrical `50`, Weapons `45` | 2× Physicorium, 2× Fulgurium, 2× Titanium-Aluminium Alloy, 2× FPGA Circuit, 1× Fulgurium Battery Cell |
| `vanguard_phase_harness` | `1,800 mk` | Electrical `65`, Weapons `60` | 2× Dementonite, 2× Physicorium, 2× Fulgurium, 2× Titanium-Aluminium Alloy, 2× Ballistic Fiber |
| `aegis_prosthetic_arm` | `1,400 mk` | Electrical `60`, Weapons `55` | 2× Titanium-Aluminium Alloy, 2× Physicorium, 1× Fulgurium, 2× FPGA Circuit, 1× Battery Cell |
| `aegis_blade_arm` | `1,200 mk` | Weapons `50`, Electrical `45` | 2× Titanium-Aluminium Alloy, 2× Physicorium, 1× Fulgurium, 1× FPGA Circuit, 1× Battery Cell |
| `aegis_arc_arm` | `1,600 mk` | Electrical `65`, Weapons `55` | 2× Titanium-Aluminium Alloy, 2× Physicorium, 2× Fulgurium, 2× FPGA Circuit, 1× Fulgurium Battery Cell |
| `aegis_combat_divingsuit` | `1,250 mk` | Mechanical `45`, Electrical `45` | 1× Diving Suit, 2× Titanium-Aluminium Alloy, 1× Physicorium, 1× Fulgurium, 1× FPGA Circuit, 1× Battery Cell |
| `aegis_abyss_divingsuit` | `2,300 mk` | Mechanical `65`, Electrical `65` | 1× Aegis-EVA Combat Containment Suit, 2× Dementonite, 2× Physicorium, 2× Fulgurium, 2× FPGA Circuit, 1× Fulgurium Battery Cell |
| `subshield_core_360` | `4,800 mk` | Electrical `55`, Mechanical `45` | 4× Titanium-Aluminium Alloy, 3× Physicorium, 3× Fulgurium, 3× FPGA Circuit, 4× Copper |
| `subshield_phase_emp` | `6,800 mk` | Electrical `65`, Mechanical `55` | 4× Dementonite, 3× Physicorium, 4× Fulgurium, 3× Titanium-Aluminium Alloy, 4× FPGA Circuit |
| `subshield_breachseal` | `1,600 mk` | Electrical `45`, Mechanical `40` | 2× Titanium-Aluminium Alloy, 2× Physicorium, 2× FPGA Circuit, 2× Copper |
| `subshield_capacitor` | `1,400 mk` | Electrical `45` | 2× Titanium-Aluminium Alloy, 2× Fulgurium, 4× Copper, 1× FPGA Circuit |
| `subshield_console` | `1,100 mk` | Electrical `40` | 3× FPGA Circuit, 2× Titanium-Aluminium Alloy, 2× Plastic, 2× Copper |
| `subshield_retrofit_small` | `3,200 mk` | Electrical `50`, Mechanical `50` | 3× Titanium-Aluminium Alloy, 2× Physicorium, 2× Fulgurium, 2× FPGA Circuit, 3× Copper |
| `subshield_retrofit_large` | `5,800 mk` | Electrical `60`, Mechanical `55` | 4× Titanium-Aluminium Alloy, 3× Physicorium, 3× Fulgurium, 3× FPGA Circuit, 4× Copper |
| `subshield_emitter_small` / `_large` | `5,500` / `8,500 mk` | Shipyard Hardpoint Swap | Installed at Shipyards (`basicturret` / `largeturret`) |

---

## 4. Dual-Mode Progression (Standalone vs. Home & Harbor DLC)

### Standalone Mode (Without Home & Harbor Expansion)
Loaded automatically via `<Conditional dependencies="neq homeandharbor" />` (`mod/Content/Standalone/ShieldTalents_Standalone.xml`), preserving all original vanilla talent effects while appending Aegis recipes:

| Class & Talent | Recipes Unlocked |
|---|---|
| **Security — Weaponsmith** (`weaponsmith`) | `aegis_directional_shield`, `helios_personal_shield` |
| **Security — Pacification Kit** (`pacificationkit`) | `sanctuary_dome_projector`, `vanguard_phase_harness`, `aegis_prosthetic_arm`, `aegis_blade_arm`, `aegis_arc_arm`, `aegis_combat_divingsuit`, `aegis_abyss_divingsuit` |
| **Engineer — Submarine of Things** (`submarineofthings`) | `subshield_core_360`, `subshield_breachseal`, `subshield_capacitor`, `subshield_console` |
| **Engineer — Lightning Wizard** (`lightningwizard`) | `subshield_phase_emp`, `vanguard_phase_harness`, `aegis_prosthetic_arm`, `aegis_arc_arm`, `aegis_abyss_divingsuit` |
| **Mechanic — Retrofit** (`retrofit`) | `subshield_retrofit_small`, `subshield_retrofit_large`, `subshield_breachseal`, `sanctuary_dome_projector`, `subshield_console`, `aegis_combat_divingsuit`, `aegis_abyss_divingsuit` |

### Home & Harbor Expansion Mode (DLC Active)
Loaded automatically via `<Conditional dependencies="homeandharbor" />` (`mod/Content/DLC_HomeAndHarbor/`) and injected cleanly into the DLC Research Tree & Device Catalog by `DlcInteropPatches.cs`:

| Research Node | Tier & Cost | Prerequisites | Unlocks |
|---|---|---|---|
| **Personal Containment Fields** (`aegis_personal_shielding`) | Advanced (`16`) | `professionalsecurity` | Fabricator recipes for `aegis_directional_shield`, `helios_personal_shield`, `sanctuary_dome_projector`, `aegis_prosthetic_arm`, `aegis_blade_arm`, `aegis_combat_divingsuit` + `blueprint_sanctuary_dome_projector` in `devicecatalog` |
| **Hull Containment Engineering** (`aegis_hull_containment`) | Alien (`32`) | `descendantturrets` (*Energy Manipulation*) | Fabricator recipes and outpost/sub `devicecatalog` blueprints for `subshield_core_360`, `subshield_breachseal`, `subshield_capacitor`, `subshield_console`; fabricator recipes for `subshield_retrofit_small/large`; outpost/sub turret swaps `subshield_emitter_small/large` |
| **Heavy EMP-Hardened Shielding** (`aegis_phase_shielding`) | Alien (`45`) | `aegis_hull_containment` + `experimentalweaponry` | Fabricator recipes for `vanguard_phase_harness`, `subshield_phase_emp` (**Aegis-720 Heavy Shield Core**), `aegis_arc_arm`, and `aegis_abyss_divingsuit` + `devicecatalog` blueprint for `subshield_phase_emp` |

- **Descendant Data Storage (`aegis_data_blueprint`, `1,200 mk`):** Consumable data drive sold by Descendant merchants that unlocks personal shield recipes directly on use.

---

## 5. Combat, Counterplay & Survival Rules

1. **Strict Layered Interception Hierarchy:** Incoming damage resolves outer-to-inner:
   `Submarine Directional Emitter` → `Submarine 360° Core (Heavy Aegis-720 / Base Aegis-360)` → `Sanctuary Dome` → `Personal Directional (LeftHand Buckler / Prosthetic Bulwark covering wearer & sheltered allies)` → `Personal 360° (Bag / OuterClothes)` → `Target Hull / Character`.
2. **Overflow Bleed-Through:** If a 200-damage hit strikes a shield with only 40 HP left, the shield absorbs 40 HP, collapses into lockout, and **80% of the hit bleeds through** to the hull or crew member. A low-HP shield cannot fully absorb high-damage ordnance.
3. **EMP & Pentalith Counterplay (`3.5×` default):** EMP grenades, EMP Pulse Laser ammo, Thales Arc Cannons, and Home & Harbor **Pentaliths** deal `3.5×` damage to standard shields and inflict `energyshield_emp_disrupted` lockout. Scoped explosion deduplication prevents a single external EMP blast stopped by a Submarine Shield from simultaneously double-draining crew shields behind it.
4. **Energy Weapon Weakness (`1.5×`):** Laser/plasma/electrical weapons (`burn`, `electricshock`, `electricalburn`, or `energyweapon`/`pulselaser`/`laser` tags; EMP is governed separately by the `3.5×` EMP multiplier) deal `1.5×` damage against standard shields—making the **Aegis-720 Heavy Shield Core** (`subshield_phase_emp`: `0.30×` energy, `0.25×` EMP with `35%` charge absorption) effective against Descendant Sarissa Lasers and Thales Cannons.
5. **Fulgurium Cells & Underwater Cooling:**
   - Inserting a **Fulgurium Battery Cell** grants **`+20%` Max HP** and **`+15%` Recharge Speed**.
   - Operating a personal shield **underwater** cools emitter coils faster (**`-0.5 s` recharge delay**) at the cost of **`+25%` battery drain** and **`+25%` EMP / `+15%` energy vulnerability** — except purpose-built waterproof **`underwaterSealed`** diving suits (`aegis_combat_divingsuit` & `aegis_abyss_divingsuit`), which keep the `-0.5 s` water-cooling bonus while bypassing underwater drain & EMP/energy penalties.
6. **Overcharge Mode:** Boosts absorption effectiveness by **`+35%`** and melee knockback by **`+35%`**, while wearing down emitter physical condition at **`2.5%/s`** (requiring Engineer/Mechanic repairs).
7. **Personal Stacking, Single-Arm Prosthetic Limit & Field Interference:** You can freely pair directional shields (`LeftHand` Buckler and/or a single prosthetic arm) with **1 360°** shield (`Bag` or `OuterClothes`). However, only **one** `aegis_prosthetic_arm` shield may be installed at a time (either `LeftHandProsthetic` **or** `RightHandProsthetic` — equipping a second shield arm simultaneously is blocked in inventory/equip slots with a runtime eviction failsafe, while spares can still be carried in normal inventory). Offensive weapon arms (`aegis_blade_arm` and `aegis_arc_arm`) are **not** restricted by the shield-arm cap and pair cleanly on the opposite arm alongside `aegis_prosthetic_arm` (or with each other). Wearing **two 360° shields** simultaneously (e.g., Helios-360 Belt + Vanguard Harness) triggers **Field Interference**, disabling the lower-priority shield (`Helios` priority `1` < `Vanguard` priority `2`) unless the server sets `AllowDouble360Stacking = true`.
8. **Survival Afflictions Always Bypass Shields:** Personal shields never grant immunity to `oxygenlow`, `pressure` *(except Vanguard's powered 4,000 m seal)*, `radiationsickness`, `poison`, `huskinfection`, `bloodloss`, `organdamage`, `nausea`, addictions, or `psychosis`—and internal submarine fires, reactor meltdowns, and welding repairs always bypass submarine shields.
9. **Tight Hull-Conformal 360° Contour & Strict Enemy-Only Kinetic Rim Repulsion:**
   - **Adaptive Rounded-Box 360° Envelope:** Submarine 360° Cores (`subshield_core_360` & `subshield_phase_emp`) conform tightly to each vessel's actual hull bounds (`+50 px` on tapered submarines like *Orca* / *Winterhalter* / *Berilia*, `~+77 px` with smooth `~142 px` pill corners on boxy hulls like *Dugong* / *AEV-01 Aegis Proving Ground*) with exact 1:1 visual, hitbox, Sonar, and Console MiniMap parity.
   - **Mass-Scaled Rim Repulsion (`20 Hz`):** Active 360° Cores (restricted to the aimed `30°` wedge in Focus Mode, with `+50%` knockback), Bastion Turrets / Fixed Retrofits (active outer arc), and Sanctuary Domes physically arrest and bounce **hostile** monsters and enemy pirates right at the visual shield rim using uniform ragdoll impulses (friendly crew, bots, and allied NPCs pass freely; creatures already inside submarine rooms are never pushed). Small swarmers (*Crawlers*, *Mudraptors*, pirate divers) bounce snappily, *Hammerheads* are cushioned and deflected, and *Molochs* / Abyssal bosses (*Latcher*, *Charybdis*, *Endworm*) resist knockback and grind heavily into the field.
   - **Strict Anti-Cheese Contact Drain:** Every `0.40 s` of rim contact ALWAYS drains shield HP proportional to creature mass and inward ram velocity (`~35–42 HP` *Crawler*/*Mudraptor*, `~122 HP` *Hammerhead*, `~230 HP` *Moloch*, `260 HP` cap on Abyssal bosses) and resets Recharge Delay—even if a creature is slowly grinding without biting. If contact shatters the shield, the bounce is skipped so the monster smashes straight through. Light rim bounces emit subtle `"HitLight"` feedback without screen distortion, while heavy rams (`Mass >= 80`) trigger `"HitHeavy"` and shockwave distortion.

# Shield Catalog & Balance Reference

Complete player statistics, **360° Bubble vs. 110° Focus Mode** tradeoffs, crafting recipes, Standalone vs. Home & Harbor progression paths, and combat/counterplay mechanics for **Aegis Energy Shields**.

> All numbers below are verified directly against [`mod/Content/ShieldDefinitions.xml`](../mod/Content/ShieldDefinitions.xml) and item XMLs.  
> See also: [README](../README.md) · [Submarine & Outpost Integration Guide](SUBMARINE_INTEGRATION.md) · [Architecture & Contributing Guide](ARCHITECTURE_AND_CONTRIBUTING.md)

---

## 1. Personal (Crew) Energy Shields

| Shield | Identifier | Slot | Max HP | Coverage | Recharge Delay / Rate | Collapse / EMP Lockout | Battery Drain (Idle / Per HP) | Special Mechanics |
|---|---|---|---|---|---|---|---|---|
| **Aegis-IV Hardlight Buckler** | `aegis_directional_shield` | `LeftHand` *(stows in `Bag`)* | `120` | `140°` **Right-Click mouse-aimed** arc | `4.0 s` / `20 HP/s` | `7.0 s` / `6.0 s` | `0.4/s` *(only while aiming; `0/s` retracted)* / `0.25/HP` | Hold **Right-Click (Aim)** to raise barrier toward mouse cursor; leaves `RightHand` free for 1H weapons/tools; **Kinetic Repulse Bash** spends `15%` shield charge for heavy stun + shove |
| **Helios-360 Containment Belt** | `helios_personal_shield` | `Bag` *(`slots="Bag"`, EVA + Diving Suit compatible!)* | `150` | `360°` omni | `6.0 s` / `18 HP/s` | `10.0 s` / `8.0 s` | `0.6/s` / `0.25/HP` | Wears alongside any diving suit; **Silent Mode** hides shield glow & hum so divers stay quiet near monsters while still blocking damage; Interference Priority `1` |
| **Sanctuary Dome Projector** | `sanctuary_dome_projector` | Deployable (`attachable="true"`, **starts OFF**) | `450` | `360°`, **adjustable `100–280 px`** *(default `180 px`)* | `8.0 s` / `30 HP/s` | `12.0 s` / `8.0 s` | `0.5/s` / `0.20/HP` *(or wired `60 / 180 kW`)* × **`(r/180)^1.5`** | **One-way barrier:** blocks hostile projectiles & slows (`0.55×`) / pushes (`18` force) creatures while letting friendly crew shoot outward; accepts 2× `mobilebattery` or wired `power_in`; radius slider scales power from **`0.45×` (`100 px`) to `1.94×` (`280 px`)** |
| **Vanguard Phase-Capacitor Harness** | `vanguard_phase_harness` | `OuterClothes` *(heavy breacher rig)* | `260` | `360°` (`180°` front `0.70×` drain = `~371` front eff. HP) | `5.5 s` / `24 HP/s` | `10.0 s` / `8.0 s` | `0.65/s` / `0.25/HP` | Powered **4,000 m emergency pressure seal**; stores `0.5` **Phase Charge** per HP absorbed (max `100`) for a `220 px` radial `3.5 s` stun + `140` impulse discharge; Interference Priority `2` |
| **Aegis-Link Prosthetic Arm** | `aegis_prosthetic_arm` | `LeftHandProsthetic` *(Vanilla v1.15+ & DLC)* | `80` | `110°` **Right-Click mouse-aimed** arc | `4.5 s` / `16 HP/s` | `7.5 s` / `8.0 s` | `0.35/s` *(only while aiming; `0/s` retracted)* / `0.25/HP` | Hold **Right-Click (Aim)** to project barrier toward mouse cursor while keeping **both hands free** for 2H weapons (shotgun, HMG, kinetic carbine, welding tool) |

---

## 2. Submarine & Outpost Energy Shields

### 2.1 Complete Stat Matrix (Including 360° Bubble vs. 110° Focus Mode)

| Shield & Mode | Identifier & Mount | Coverage | Raw HP | Effective HP *(Kinetic / Energy)* | Sustain / Peak Power | Delay / Rate / Lockout | Active Wear / Notes |
|---|---|---|---|---|---|---|---|
| **Aegis-360 Core *(360° Bubble)*** | `subshield_core_360` *(Interior)* | `360°` conformal hull | `1,200` | `1,200` / `800` | `2,200 kW` / `4,800 kW` | `5.0 s` / `95 HP/s` / `12 s` (`10 s` EMP) | `0.18%/s` idle heat wear; **+500 m Crush-Depth Buffer** (`90 HP/s` max drain) |
| **Aegis-360 Core *(110° Focus Mode)*** | `subshield_core_360` *(Interior)* | **`110°` aimed** *(flanks open)* | `1,200` | **`~2,182`** *(0.55× drain; `~2,945` Overcharged!)* | **`1,760 kW`** *(-20%)* / `4,360 kW` | `5.0 s` / `95 HP/s` / `12 s` | **`+30%` melee knockback**; **Crush-Depth Buffer disabled** while focused |
| **Phase-Null Core *(360° Standard)*** | `subshield_phase_emp` *(Interior)* | `360°` conformal hull | `900` | `900` / **`3,000`** *(0.30× energy)* | `1,100 kW` / `2,900 kW` | `4.5 s` / `110 HP/s` / `10 s` (`3 s` EMP) | **`0.25×` EMP damage**, converts **35%** EMP into shield charge; `0%/s` idle wear |
| **Phase-Null Core *(110° Focus Mode)*** | `subshield_phase_emp` *(Interior)* | **`110°` aimed** *(exits Stealth)* | `900` | **`1,500`** / **`5,000`** *(0.60× focus × 0.30× energy)* | **`880 kW`** *(-20%)* / `2,680 kW` | `4.5 s` / `110 HP/s` / `10 s` (`3 s` EMP) | **`+20%` melee knockback**; ideal anti-Sarissa Laser / Thales Cannon wall |
| **Phase-Null Core *(Acoustic Stealth)*** | `subshield_phase_emp` *(Interior)* | `360°` dampened *(exits Focus)* | `900` | `360` kinetic *(0.40×)* | **`300 kW`** / `2,100 kW` | `4.5 s` / `110 HP/s` | **-40% submarine noise signature** for silent running |
| **Bastion Small Emitter** | `subshield_emitter_small` *(`basicturret` swap)* | `110°` steered / fixed | `1,000` | `1,000` / `667` | **`450 kW`** / `1,550 kW` | `3.5 s` / `110 HP/s` / `8 s` (`7 s` EMP) | **`0%/s` idle wear**, `2.5×` power efficiency, periscope steering, **absorbs before Core** |
| **Bastion Heavy Emitter** | `subshield_emitter_large` *(`largeturret` swap)* | `120°` steered / fixed | `2,000` | `2,000` / `1,333` | **`750 kW`** / `2,550 kW` | `4.0 s` / `180 HP/s` / `9 s` (`8 s` EMP) | **`0%/s` idle wear**, `2.5×` efficiency, periscope steering, **absorbs before Core** |
| **Bastion Small Retrofit Kit** | `subshield_retrofit_small` *(EVA exterior)* | `100°` steered / fixed | `850` | `850` / `567` | `500 kW` / `1,700 kW` | `4.0 s` / `95 HP/s` / `8.5 s` (`7.5 s` EMP) | Clamps onto exterior hull on EVA; `2.2×` efficiency, `0%/s` idle wear |
| **Bastion Heavy Retrofit Kit** | `subshield_retrofit_large` *(EVA exterior)* | `115°` steered / fixed | `1,700` | `1,700` / `1,133` | `850 kW` / `2,800 kW` | `4.5 s` / `155 HP/s` / `9.5 s` (`8.5 s` EMP) | Clamps onto exterior hull on EVA; `2.2×` efficiency, `0%/s` idle wear |
| **Hardlight Breach-Seal Projector** | `subshield_breachseal` *(Interior bulkhead)* | `400 px` radius | `600` | Cuts breach flooding by **85%** | `60 kW` idle / `1,200–2,600 kW` sealing | `4.0 s` / `75 HP/s` / `8 s` (`7 s` EMP) | `1.6%/s` wear only while actively sealing open hull gaps |

### 2.2 Why 360° Focus Mode & Dedicated Bastion Emitters Both Matter
- **Aegis-360 Core (`subshield_core_360`)** is your heavy bridge-controlled crisis barrier: run **360° Bubble** in abyssal dives (`+500 m` Crush-Depth Buffer) or multi-directional ambushes, or flip instantaneously to **110° Focus Mode** and click the hull diagram to put a conformal outer-ellipse **`~2,182` effective HP** barrier (`~2,945` Overcharged) straight in front of a Latcher/Charybdis charge or torpedo volley—keeping the exact outer-hull contour while opening the unused `250°` flanks, at `1,760–4,360 kW` power draw and `0.18%/s` idle heat wear.
- **Phase-Null Core (`subshield_phase_emp`)** offers a tactical binary choice: toggle **Acoustic Phase Stealth** (`300 kW` idle, `-40%` submarine sonar/AI noise signature, `-60%` kinetic HP; exits Focus Mode) for silent running past abyssals, OR flip to **110° Focus Mode** (`880 kW`, `~5,000` effective HP vs. lasers & EMP; exits Stealth) during Descendant Sarissa Laser / Thales Cannon engagements.
- **Bastion Emitters (`subshield_emitter_*`, `subshield_retrofit_*`)** draw **3–4× less sustained power** (`450–750 kW`), suffer **zero idle heat wear** (can patrol indefinitely on vanilla fission reactors), integrate with gunner **periscopes**, and layer *in front* of interior cores so routine hits never drain your crisis core.

### 2.3 Support Infrastructure (`Capacitors` & `Console`)

| Device | Identifier | Capacity / Start Charge | Max Output / Max Recharge | Efficiency | Notes |
|---|---|---|---|---|---|
| **Aegis Shield Capacitor Bank** | `subshield_capacitor` | `1,800 kW·min` / `450 kW·min` (`25%`) | `4,500 kW` / `1,200 kW` | `80%` | Buffers ~49 s of `2,200 kW` Aegis-360 sustain at 100% charge; smooth linear recharge (`ExponentialRechargeSpeed="False"`) |
| **Turret Shield Capacitor Loader** | `subshield_capacitor_loader` | `900 kW·min` / `225 kW·min` (`25%`) | `2,800 kW` / `900 kW` | `80%` | Auto-installed when swapping a hardpoint to a Bastion emitter |
| **Aegis Shield Control Console** | `subshield_console` | — | `80 kW` draw (`minVoltage="0.4"`) | — | Live submarine hull diagram + fleet-wide master controls |

---

## 3. Crafting Recipes & Base Prices

All items craft on both standard **`fabricator`** and Home & Harbor **`descendantfabricator`** using **100% vanilla base materials** so the mod works cleanly without requiring DLC ownership.

| Item | Base Price | Skills Required | Ingredients |
|---|---|---|---|
| `aegis_directional_shield` | `450 mk` | Weapons `35`, Electrical `25` | 2× Titanium-Aluminium Alloy, 1× FPGA Circuit, 2× Copper, 1× Lithium, 1× Battery Cell |
| `helios_personal_shield` | `900 mk` | Electrical `50`, Weapons `45` | 2× Physicorium, 2× Fulgurium, 2× FPGA Circuit, 1× Ballistic Fiber, 1× Fulgurium Battery Cell |
| `sanctuary_dome_projector` | `1,250 mk` | Electrical `50`, Weapons `45` | 2× Physicorium, 2× Fulgurium, 2× Titanium-Aluminium Alloy, 2× FPGA Circuit, 1× Fulgurium Battery Cell |
| `vanguard_phase_harness` | `1,800 mk` | Electrical `65`, Weapons `60` | 2× Dementonite, 2× Physicorium, 2× Fulgurium, 2× Titanium-Aluminium Alloy, 2× Ballistic Fiber |
| `aegis_prosthetic_arm` | `1,400 mk` | Electrical `60`, Weapons `55` | 2× Titanium-Aluminium Alloy, 2× Physicorium, 1× Fulgurium, 2× FPGA Circuit, 1× Battery Cell |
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
| **Security — Pacification Kit** (`pacificationkit`) | `sanctuary_dome_projector`, `vanguard_phase_harness`, `aegis_prosthetic_arm` |
| **Engineer — Submarine of Things** (`submarineofthings`) | `subshield_core_360`, `subshield_breachseal`, `subshield_capacitor`, `subshield_console` |
| **Engineer — Lightning Wizard** (`lightningwizard`) | `subshield_phase_emp`, `vanguard_phase_harness`, `aegis_prosthetic_arm` |
| **Mechanic — Retrofit** (`retrofit`) | `subshield_retrofit_small`, `subshield_retrofit_large`, `subshield_breachseal`, `sanctuary_dome_projector` |

### Home & Harbor Expansion Mode (DLC Active)
Loaded automatically via `<Conditional dependencies="homeandharbor" />` (`mod/Content/DLC_HomeAndHarbor/`) and injected cleanly into the DLC Research Tree & Device Catalog by `DlcInteropPatches.cs`:

| Research Node | Tier & Cost | Prerequisites | Unlocks |
|---|---|---|---|
| **Aegis Personal Shielding** (`aegis_personal_shielding`) | Advanced (`16`) | `professionalsecurity` | Recipes for `aegis_directional_shield`, `helios_personal_shield`, `sanctuary_dome_projector`, `aegis_prosthetic_arm` + `blueprint_sanctuary_dome_projector` in `devicecatalog` |
| **Aegis Hull Containment** (`aegis_hull_containment`) | Alien (`32`) | `descendantturrets` (*Energy Manipulation*) | Outpost/Sub `devicecatalog` blueprints for `subshield_core_360`, `subshield_breachseal`, `subshield_capacitor`, `subshield_console`; outpost/sub turret swaps `subshield_emitter_small/large`; recipes for `subshield_retrofit_small/large` |
| **Aegis Phase Shielding** (`aegis_phase_shielding`) | Alien (`45`) | `aegis_hull_containment` + `experimentalweaponry` | Recipe for `vanguard_phase_harness` + `devicecatalog` blueprint for `subshield_phase_emp` |

- **Descendant Data Storage (`aegis_data_blueprint`, `1,200 mk`):** Consumable data drive sold by Descendant merchants that unlocks personal shield recipes directly on use.

---

## 5. Combat, Counterplay & Survival Rules

1. **Strict Layered Interception Hierarchy:** Incoming damage resolves outer-to-inner:
   `Submarine Directional Emitter` → `Submarine 360° / Phase-Null Core` → `Sanctuary Dome` → `Personal Directional (LeftHand / Prosthetic)` → `Personal 360° (Bag / OuterClothes)` → `Target Hull / Character`.
2. **Overflow Bleed-Through:** If a 200-damage hit strikes a shield with only 40 HP left, the shield absorbs 40 HP, collapses into lockout, and **80% of the hit bleeds through** to the hull or crew member. No 1 HP shield can absorb a railgun shell or nuclear torpedo!
3. **EMP & Pentalith Counterplay (`3.5×` default):** EMP grenades, EMP Pulse Laser ammo, Thales Arc Cannons, and Home & Harbor **Pentaliths** deal `3.5×` damage to standard shields and inflict `energyshield_emp_disrupted` lockout. Scoped explosion deduplication guarantees a single external EMP blast stopped by your Submarine Shield does not simultaneously double-drain crew shields behind it.
4. **Energy Weapon Weakness (`1.5×`):** Laser/plasma/electrical weapons (`burn`, `electricshock`, `emp`, or `energyweapon`/`pulselaser`/`laser` tags) deal `1.5×` damage against standard shields—making **Phase-Null** (`0.30×` energy, `0.25×` EMP) the premier counter to Descendant Sarissa Lasers and Thales Cannons.
5. **Fulgurium Cells & Underwater Cooling:**
   - Inserting a **Fulgurium Battery Cell** grants **`+20%` Max HP** and **`+15%` Recharge Speed**.
   - Operating a personal shield **underwater** cools emitter coils faster (**`-0.5 s` recharge delay**) at the cost of **`+25%` battery drain** and **`+25%` EMP vulnerability**.
6. **Overcharge Mode:** Boosts absorption effectiveness by **`+35%`** and melee knockback by **`+35%`**, while wearing down emitter physical condition at **`2.5%/s`** (requiring Engineer/Mechanic repairs).
7. **Personal Stacking & Field Interference:** You can freely pair **1 Directional** shield (`LeftHand` or `LeftHandProsthetic`) with **1 360°** shield (`Bag` or `OuterClothes`). Wearing **two 360° shields** simultaneously (e.g., Helios-360 Belt + Vanguard Harness) triggers **Field Interference**, disabling the lower-priority shield (`Helios` priority `1` < `Vanguard` priority `2`) unless the server sets `AllowDouble360Stacking = true`.
8. **Survival Afflictions Always Bypass Shields:** Personal shields never grant immunity to `oxygenlow`, `pressure` *(except Vanguard's powered 4,000 m seal)*, `radiationsickness`, `poison`, `huskinfection`, `bloodloss`, `organdamage`, `nausea`, addictions, or `psychosis`—and internal submarine fires, reactor meltdowns, and welding repairs always bypass submarine shields.

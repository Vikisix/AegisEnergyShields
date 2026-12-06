# Architecture & Contributing Guide

Technical reference for modders and contributors working on **Aegis Energy Shields** (`LuaCsForBarotrauma` v1.0.121 runtime C# + Barotrauma v1.15.34.1 XML + macOS CoreGraphics art pipeline).

> See also: [README](../README.md) · [Submarine & Outpost Integration Guide](SUBMARINE_INTEGRATION.md) · [Shield Catalog & Balance Reference](SHIELD_CATALOG_AND_BALANCE.md)

---

## 1. Repository Layout

```text
AegisEnergyShields/
├── README.md                              # Landing hub & quick start
├── docs/                                  # Player, sub-builder & developer documentation
│   ├── SUBMARINE_INTEGRATION.md
│   ├── SHIELD_CATALOG_AND_BALANCE.md
│   └── ARCHITECTURE_AND_CONTRIBUTING.md
├── art_raw/                               # 19 raw chroma-keyed hardware source images (.jpg; 17 base/frontal + 2 RIGHT-facing side wearables) + sprite_manifest.json
├── scripts/
│   ├── sprite_packer.swift                # macOS CoreGraphics+ImageIO chroma cutout & atlas packer (writes art_raw/sprite_manifest.json)
│   ├── validate_sprites.py                # Python 3.13 stdlib PNG RGBA8 / sourcerect / stray-manifest validator
│   ├── validate_xml.py                    # Full Barotrauma XML / pin / dependency / ID / upgrade validator
│   ├── build_tutorial_sub.py              # Procedural builder for AEV-01 Aegis Proving Ground tutorial sub
│   ├── validate_sub.py                    # Tutorial sub hull, propeller, dimensions & waypoint validator
│   └── deploy_local.sh                    # Clean rsync deployment into Barotrauma LocalMods/
└── mod/                                   # Distributable Barotrauma content package (zero stray build manifests)
    ├── filelist.xml                       # Dependencies, base XMLs & conditional <FileGroup>s
    ├── ModConfig.xml                      # LuaCs v1.0.121 3-assembly + synced config manifest
    ├── Config/SettingsShared.xml          # Server-authoritative LuaCs balance sliders
    ├── Content/
    │   ├── ShieldDefinitions.xml          # Data-driven stats, Focus Mode & audio paths
    │   ├── Texts/English.xml              # All localization & diegetic UI strings
    │   ├── Afflictions/ShieldAfflictions.xml
    │   ├── Items/                         # PersonalShields, SubmarineShields, ShieldRetrofitKits
    │   ├── Upgrades/ShieldUpgradeModules.xml
    │   ├── ItemAssemblies/AegisShieldAssemblies.xml
    │   ├── Submarines/AegisProvingGround.sub
    │   ├── Standalone/ShieldTalents_Standalone.xml
    │   ├── DLC_HomeAndHarbor/             # 4 separate ContentFile XMLs (Technology, Unlocks, Swappables, Blueprints)
    │   └── Textures/                      # 7 power-of-two RGBA8 PNG atlases
    └── CSharp/
        ├── Shared/                        # Compiled for both Client & Server
        │   ├── AegisShieldsMod.cs         # IAssemblyPlugin entry point, Harmony owner, aegis_selftest
        │   ├── IAegisSharedModule.cs      # Shared module contract
        │   ├── ShieldDefinitions.cs       # XML + LuaCs ConfigService loader & DLC detector
        │   ├── ShieldMath.cs              # Pure geometry, conformal ellipse, dome radius scaling & math
        │   ├── ShieldStateStore.cs        # ConditionalWeakTable state, 16-bit flags & Item.Save/Load
        │   ├── ShieldEventHub.cs          # Cross-assembly tick & VFX event bus
        │   ├── ShieldControlDispatcher.cs # Authoritative control routing, InputType.Aim & reach checks
        │   ├── PersonalShieldManager.cs   # Personal shield & Sanctuary Dome runtime state machine
        │   ├── SubmarineShieldManager.cs  # Submarine/outpost shield, Focus Mode, wiring & crush depth
        │   ├── SelfTests.cs               # 33 built-in unit tests (F3: aegis_selftest)
        │   └── Patches/                   # PersonalDamage, SubmarineDamage, ProjectileIntercept, ExteriorMount, DlcInterop
        ├── Client/                        # Target="Client" only
        │   ├── AegisClientMod.cs          # Client entry point
        │   ├── ShieldClientNet.cs         # Client packet receiver & throttled aegis_ctrl sender
        │   ├── ShieldWorldRenderer.cs     # Submarine.DrawFront / Character.Draw hex-grid & hit ripples
        │   ├── ShieldSonarOverlay.cs      # Sonar.DrawSonar active sector & bubble arcs
        │   └── ShieldInterfaceHud.cs      # Barotrauma-native diegetic machine UI + MiniMap hull diagram
        └── Server/                        # Target="Server" only
            ├── AegisServerMod.cs          # Server entry point
            └── ShieldServerNet.cs         # Authoritative 8 Hz delta sync, VFX broadcast & aegis_ctrl receiver
```

---

## 2. `LuaCsForBarotrauma` v1.0.121 C# Rules & Gotchas

Important engineering constraints verified against local Barotrauma `v1.15.34.1` and `LuaCsForBarotrauma` `v1.0.121` (Workshop `2559634234`):

1. **`ModConfig.xml` Cross-Assembly Resolution (`UseInternalAccessName="false"`):**
   - `AegisShieldsShared`, `AegisShieldsClient`, and `AegisShieldsServer` are declared in `mod/ModConfig.xml` with `FriendlyName="AegisEnergyShields"` and **`UseInternalAccessName="false"`**.
   - Setting `UseInternalAccessName="true"` appends a random GUID to the compiled assembly name, preventing `Client` and `Server` assemblies from binding to `Shared` types at runtime!
   - Always keep `Shared` types `public` and avoid splitting `partial class`es across assemblies.
2. **Lifecycle & Compilation Timing:**
   - LuaCs v1.0.121 compiles C# script assemblies **only after leaving the Main Menu** (entering Sub Editor, Singleplayer, Test Screen, or Dedicated Server) and requires `CsRunPolicy = Enabled`.
   - Entry points implement `IAssemblyPlugin` (`PreInitPatching()` → `Initialize()` → `OnLoadCompleted()` → `Stop()` / `Dispose()`).
   - Every Harmony instance (`"aegis.energy.shields"`, client/server IDs) **must** call `UnpatchSelf()` in `Stop()`, remove its `NetworkingService.netReceives` handlers (preventing ALC root leaks), restore modified `CustomInterface.uiElementContainer` visibility and DLC Technology Tree rows, clear `ConditionalWeakTable`s and runtime caches (`ShieldStateStore.ResetAll()`, `ShieldDefinitions.Reset()`, `SubmarineShieldManager.ClearRuntimeCaches()`, `ProjectileInterceptPatches.ClearRuntimeCaches()`), and dispose any loaded `Texture2D` assets so hot-reloading never leaks patches, references, or VRAM.
3. **No Custom XML `<ItemComponent>` Registration:**
   - Because Barotrauma parses item XML prefabs before LuaCs compiles runtime C# mods, items **must** use only standard Vanilla XML components (`Powered`, `PowerContainer`, `ConnectionPanel`, `CustomInterface`, `ItemContainer`, `Holdable`, `Wearable`, `Turret`, `LightComponent`, `TriggerComponent`).
   - All custom shield state binds at runtime via `ConditionalWeakTable<Item, ShieldRuntimeState>` in `ShieldStateStore.cs` and persists via Harmony Postfixes on `Item.Save(XElement)` / `Item.Load(...)` (`aegis_angle`, `aegis_fixed`, `aegis_recharge`, `aegis_enabled`, `aegis_silent`, `aegis_phase`, `aegis_focus`, `aegis_hp`, `aegis_maxhp`, `aegis_phasecharge`, `aegis_domeradius`, and `aegis_console_angle` on `subshield_console`), with `TryReadFiniteFloat` (`NaN`/`Infinity` rejection), `[0.1, 1.0]` recharge-rate clamping, `ApplyPersistedHpAndMaxHp` (preserving Phase-Stealth & upgraded/Fulgurium HP bounds), and immediate `TriggerComponent.Radius` sync on load for `DeployableDome`.
4. **Barotrauma XML & Input Pitfalls (`<CustomInterface>`, `<PowerContainer>`, `InputType.Aim`):**
   - Vanilla `CustomInterface.UpdateHUDComponentSpecific` hides `GuiFrame` if `uiElements` is empty. Keep existing `<TickBox>` / `<Button>` children with `<StatusEffect type="OnUse" target="This" />` inside `<CustomInterface>`, then let `ShieldInterfaceHud.cs` hide `ci.uiElementContainer` (`Visible = false`, `IgnoreLayoutGroups = true`) and mount Barotrauma-native controls (`PowerButton`, `SwitchHorizontal`, `DeviceSliderSeeThrough`, `DeviceProgressBar`, `IndicatorLight*`, `MiniMap.CreateMiniMap(...)`) as sibling children of `ci.GuiFrame.RectTransform`. For machines that also expose an `<ItemContainer>` (e.g., `sanctuary_dome_projector`), set `allowuioverlap="false"` on BOTH components so `Item.SetHUDLayout()` docks them side-by-side cleanly.
   - Never check `HumanoidAnimController.aiming` for hold-to-aim logic—`UpdateAnim()` resets `aiming = false` before `OnServerTick` and `Character.Draw` run! Use server-authoritative `Character.IsKeyDown(InputType.Aim)` via `ShieldControlDispatcher.IsCharacterAiming(...)`.
   - Never call `MiniMap.CreateMiniMap(...)` inside `CustomInterface.CreateGUI()` (before `Hull.HullList` and `parent.Rect` are finalized)—always build lazily on first `UpdateHUDComponentSpecific` and pass `MiniMapSettings.Default` (never `default(MiniMapSettings)`).
   - Never use `[Obsolete]` `Submarine.CreateMiniMap(...)`, and remember `MiniMap.ScaleRectToUI(...)` returns coordinates relative to `(0, 0)`—always add `parentUiRect.Location`!
   - On `<PowerContainer>`, set `Capacity` before `Charge` and set `ExponentialRechargeSpeed="False"` on shield capacitor banks for predictable linear recharge curves. On circular `<TriggerComponent>`s, omit `width`/`height` and set `radius` (scaled by `1 / item.Scale` in world units).
   - In `filelist.xml`, standalone negative dependency checks **must** use `<Conditional dependencies="neq homeandharbor" />` (never `!homeandharbor`), and `<Dependency>` must specify `ids="2559634234"` / `steamappids="3714450"` with `order="Above"`.
5. **Zero-Dependency Reflection Interop for Home & Harbor DLC:**
   - Never add `using HomeAndHarbor;` anywhere in C#.
   - `DlcInteropPatches.cs` guards everything behind `ShieldDefinitions.IsHomeAndHarborActive()` and uses `AccessTools.TypeByName(...)` + reflection to append our 3 research nodes into `HomeAndHarbor.TechnologyTreePrefab.Tiers` (`ImmutableArray<TechnologyTier>`) and register our 6 `blueprint_*` items inside `HomeAndHarbor.ItemCatalog..ctor`.

---

## 3. Shared / Client / Server Module Architecture

### Shared (`AegisShieldsShared`)
- **`AegisShieldsMod`:** `IAssemblyPlugin` root, discovers all `IAegisSharedModule` implementations, drives `OnServerTick` when `IsAuthoritative` (`GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient`), and registers `aegis_selftest`.
- **`ShieldDefinitions`:** Loads `Content/ShieldDefinitions.xml` (with full fallback defaults), polls `LuaCsSetup.Instance.ConfigService` for synced settings, and caches Home & Harbor DLC presence.
- **`ShieldMath`:** Pure static allocation-light math:
  - Angle normalization & 0°/360° arc checks (`NormalizeAngleDeg`, `DeltaAngleDeg`, `IsAngleInArc`).
  - Conformal outer-ellipse sampling (`ComputeEllipseRadiusAtAngle`, `SampleEllipsePoint`) shared across world rendering, Sonar, MiniMap, and ~140 px outer-envelope swept segment (`TryIntersectSegmentEllipse`) & hitscan ray (`TryIntersectRayEllipse`) interception.
  - Adjustable `100–280 px` Sanctuary Dome swept segment/ray circle interception, `(r/180)^1.5` power scaling (`ComputeDomeRadiusPowerScale`), and outward friendly-fire filter (`IsOutwardFriendlyShot`).
  - Focus Mode helpers (`ComputeEffectiveArcWidthDeg`, `ComputeFocusDamageMultiplier`, `ComputeFocusKnockbackMultiplier`, `CanBufferCrushDepth`, `ComputeSubmarinePowerDemandKw`, `ScreenDeltaToWorldBearingDeg`).
  - Absorption/overflow & timer stepping (`ComputeAbsorption`, `StepShieldTimers`).
- **`ShieldControlDispatcher`:** Unified singleplayer & multiplayer control gate (`ShieldControlOp` enum `0..9`, incl. `SetDomeRadius = 9`), server-synced aim check (`IsCharacterAiming` via `InputType.Aim`), value clamping (`ClampControlValue`), reach/ownership validation (`CanCharacterControlItem`), and dispatch to `PersonalShieldManager` / `SubmarineShieldManager`.
- **Harmony Patch Modules (`Shared/Patches/`):**
  - `PersonalDamagePatches.cs` — `Character.ApplyAttack` & `Character.DamageLimb` interception, melee shield-bash charge spend.
  - `SubmarineDamagePatches.cs` — `Structure.AddDamage`, `Item.AddDamage`, `Explosion.Explode` (scoped EMP deduplication), crush-depth interception.
  - `ProjectileInterceptPatches.cs` — ~140 px outer-hull swept + hitscan interception & dynamic-radius Sanctuary Dome one-way filtering.
  - `ExteriorMountPatches.cs` — EVA hull-clamp attachment validation & through-hull wiring support for `subshield_retrofit_*`.
  - `DlcInteropPatches.cs` — Optional Home & Harbor Research Tree & Device Catalog injection.

### Client (`AegisShieldsClient`) & Server (`AegisShieldsServer`)
- **`ShieldWorldRenderer.cs`:** Harmony hooks on `Submarine.DrawFront` and `Character.Draw` drawing conformal elliptical `hex_grid.png` quad-strip shells & `110°` Focus/directional outer-ellipse arcs (hugging elongated hulls cleanly), dynamic-radius Sanctuary domes, Breach-Seal patches, hit-ripple rings (`AegisUIAtlas.png`), and positional water distortion (`GameScreen.AddPositionalDistortion`).
- **`ShieldSonarOverlay.cs`:** Harmony hook on `Sonar.DrawSonar` drawing conformal elliptical shield shells & directional/Focus sector arcs, plus floating HUD progress bars (gated by `HasPower` and local sub-relative coordinates).
- **`ShieldInterfaceHud.cs`:** Replaces generic `<CustomInterface>` tickboxes with Barotrauma-native diegetic panels, lazy `MiniMap.CreateMiniMap` hull diagrams with conformal elliptical arcs & click/drag aiming, the docked Sanctuary Dome radius machine panel, and vertically stacked personal HUD strips.
- **`ShieldServerNet.cs` & `ShieldClientNet.cs`:** Authoritative sync + client control transport.

---

## 4. Binary Network Wire Formats

All packets use `LuaCsSetup.Instance.NetworkingService` (1-arg `Receive(IReadMessage)` on Client; 2-arg `Receive(IReadMessage, Client)` on Server):

| Packet | Direction | Delivery & Rate | Binary Wire Layout |
|---|---|---|---|
| `aegis_state` | Server → Client | `Unreliable` 8 Hz continuous telemetry delta; `Reliable` for discrete state deltas (`RequiresReliableStateSync`: flag/mode/power changes, recharge rate, or `DeployableDome` radius) & full snapshots on join/sync (client caps `count <= 64`, verifies bit length & `float.IsFinite`) | `byte count` + `count × 18 bytes`: `ushort itemId` (2B), `float hp` (4B), `float maxHp` (4B), `ushort flags` (2B — bits `0..7` state/modes, **bit 8 = `FocusMode`**, **bit 9 = `IsAimProjecting`**, **bit 10 = `!HasPower`**), `byte angleQuant` (1B — stores quantized `DomeRadiusPx` `100..280` for `DeployableDome`), `byte phaseQuant` (1B), `ushort powerKwQuant` (2B), `sbyte capPctQuant` (1B), `byte rechargePctQuant` (`10..100`, 1B) |
| `aegis_ctrl` | Client → Server | Discrete clicks = `Reliable`; diagram/slider drags = `Unreliable` @ 15 Hz + final `Reliable` commit (server caps at `30 pkt/s` per client) | **7 bytes:** `ushort itemId` (2B) + `byte opCode` (`0..9`, 1B — `9 = SetDomeRadius`) + `float value` (4B) |
| `aegis_hit` | Server → Client | `Unreliable`, capped at `15/s` per submarine | **8 bytes:** `ushort itemId` (2B), `short relX` (2B), `short relY` (2B), `byte intensityQuant` (1B), `byte hitFlags` (1B — top 4 bits = 16-sector impact angle, bits `0..3` = `IsEmp`/`Broke`/`IsSubmarine`/`IsDome`) |
| `aegis_break` | Server → Client | `Reliable` (client verifies `float.IsFinite` world coords) | **14 bytes:** `ushort itemId` (2B), `float worldX` (4B), `float worldY` (4B), `byte breakFlags` (1B — bits `0..2` = `IsEmp`/`IsSubmarine`/`IsDome`), `ColorR8G8B8` (3B) |
| `aegis_discharge` | Server → Client | `Reliable` (client verifies `float.IsFinite` coords & radius) | **18 bytes:** `ushort itemId` (2B), `float worldX` (4B), `float worldY` (4B), `float radiusPx` (4B), `byte intensityQuant` (1B), `ColorR8G8B8` (3B) |
| `aegis_req_sync` | Client → Server | `Reliable` (`2.0 s` per-session server cooldown) | Empty payload; requests full snapshot for newly joined client |

---

## 5. Tuning or Adding Shield Variants (Data-Driven XML)

1. **Tuning Existing Shields:** Edit any attribute in [`mod/Content/ShieldDefinitions.xml`](../mod/Content/ShieldDefinitions.xml) (`maxHp`, `arcWidthDeg`, `idlePowerKw`, `focusArcWidthDeg`, `focusDamageMultiplier`, `focusPowerMultiplier`, `empMultiplier`, `color`, sound paths, etc.) and redeploy—no C# edits required.
2. **Adding a New Shield Variant:**
   - Add a `<Shield identifier="my_new_shield" archetype="..." ... />` entry in `mod/Content/ShieldDefinitions.xml`.
   - Define the `<Item identifier="my_new_shield">` in `PersonalShields.xml` or `SubmarineShields.xml` using standard Vanilla XML components and matching tags (`aegis_personal_shield` or `aegis_sub_shield`).
   - Add localized strings in `mod/Content/Texts/English.xml` and pack its sprite via `scripts/sprite_packer.swift`.
   - Add crafting/unlock entries in `ShieldTalents_Standalone.xml` (Standalone) and `DLC_HomeAndHarbor/ShieldRecipeUnlocks.xml` (Home & Harbor).

---

## 6. Art & Sprite Pipeline (macOS CoreGraphics)

All 7 power-of-two RGBA8 PNG atlases in `mod/Content/Textures/` are built reproducibly from the **19** chroma-keyed hardware sources in `art_raw/` (17 base/frontal sprites + 2 dedicated RIGHT-facing side-profile worn sprites) plus procedural vector/hologram generators via `scripts/sprite_packer.swift`:

- **Atlases Produced:** `AegisIconsAtlas.png` (`512×256`), `PersonalShields.png` (`1024×512` — left half `0..512` frontal floor/storage sprites; right half `512..1024` dedicated RIGHT-facing side-profile worn sprites for `vanguard_phase_harness` at `512,0,128,180` and `helios_personal_shield` at `640,0,112,56` matching Vanilla `toolbelt` & DLC `bodyarmordescendant`), `SubShieldDevices.png` (`1024×1024`), `SubShieldTurrets.png` (`1024×1024`), `AegisSchematics.png` (`1024×512`), `AegisUIAtlas.png` (`512×512`), and seamless tileable `hex_grid.png` (`256×256`).
- **Rebuild All Atlases (zero external dependencies beyond macOS Xcode Command Line Tools):**
  ```bash
  swiftc -O scripts/sprite_packer.swift -o /tmp/aegis_sprite_packer && \
    /tmp/aegis_sprite_packer "$(pwd)" && \
    rm -f /tmp/aegis_sprite_packer
  ```
- **Chroma-Keying:** Border BFS flood-fill + enclosed chroma-hole cutout (e.g., armor armhole) + 3-pass JPEG macroblock edge despill (`#FF00FF` magenta for cyan/emerald items; `#00FF00` green for violet Phase-Null/Vanguard items), followed by pixel-aligned procedural `BrokenSprite` (80%/0%) and strict-saturation `LightComponent` glow mask extraction.
- **Verification Manifest:** `scripts/sprite_packer.swift` writes the atlas cell manifest to `art_raw/sprite_manifest.json` (never inside `mod/`). Both `scripts/validate_sprites.py` and `scripts/validate_xml.py` fail if `sprite_manifest.json` exists anywhere inside `mod/`.

---

## 7. Validation, Deployment & Testing Workflow

Run the full local verification suite before every commit:

```bash
# 1. XML schema, pin, dependency, upgrade, stray-manifest & localization checks
python3 scripts/validate_xml.py mod/

# 2. Strict libxml2 well-formedness check
find mod/ -name "*.xml" -exec xmllint --noout {} +

# 3. RGBA8 PNG headers, power-of-two sizes, chroma-leak scan, art_raw/sprite_manifest.json & XML sourcerect bounds
python3 scripts/validate_sprites.py mod/

# 4. Tutorial submarine hull, propeller, dimensions & waypoint validation
python3 scripts/validate_sub.py

# 5. Sync clean mod/ package into Barotrauma LocalMods/ (excludes .git and art_raw/)
./scripts/deploy_local.sh
```

After deploying, launch Barotrauma (or fully restart it if files were added/renamed in `LocalMods/`, with `LuaCsForBarotrauma` active and **Are C# Mods Allowed** = **Enabled**), enter Sub Editor or Singleplayer, press `F3`, and run `aegis_selftest` to confirm all **33 unit tests** pass with zero F3 errors.

# Architecture & Contributing Guide

Technical reference for modders and contributors working on **Aegis Energy Shields v2.0.0** — a **Native Barotrauma `v1.15.41.0` Plugin (`IBarotraumaPlugin` on `.NET 8.0`)** with zero `LuaCsForBarotrauma` dependency, modular Barotrauma XML, and a macOS CoreGraphics art pipeline.

> See also: [README](../README.md) · [Submarine & Outpost Integration Guide](SUBMARINE_INTEGRATION.md) · [Shield Catalog & Balance Reference](SHIELD_CATALOG_AND_BALANCE.md) · [Translation Guide](TRANSLATING.md)

---

## 1. Repository Layout

```text
AegisEnergyShields/
├── README.md                                # Landing hub & quick start
├── AegisEnergyShields.sln                   # .NET solution (Client, Server, AegisBuildTool, AegisCoreClrRunner)
├── BuildData.props                          # Shared MSBuild config, Barotrauma paths & IgnoresAccessChecksTo
├── UserBuildData.props.example              # Optional local BarotraumaDir override template (gitignored copy)
├── .gitattributes                           # Line-ending rules (LF *.sh, CRLF *.ps1/*.cmd/*.bat) & binary .dll/assets
├── docs/                                    # Player, sub-builder, translator & developer documentation
│   ├── SUBMARINE_INTEGRATION.md
│   ├── SHIELD_CATALOG_AND_BALANCE.md
│   ├── ARCHITECTURE_AND_CONTRIBUTING.md
│   └── TRANSLATING.md
├── art_raw/                                 # 39 raw hardware PNG sources + 14 bespoke art_raw/ui/*.png icons + sprite_manifest.json
├── src/                                     # C# plugin source (compiled into net8.0 DLLs under mod/bin/)
│   ├── AegisEnergyShields.Client.csproj     # Target=net8.0, DefineConstants=CLIENT -> mod/bin/Client/Mac/
│   ├── AegisEnergyShields.Server.csproj     # Target=net8.0, DefineConstants=SERVER -> mod/bin/Server/
│   ├── Shared/                              # Compiled into both Client & Server assemblies
│   │   ├── AegisShieldsMod.cs               # Unified IBarotraumaPlugin entry point (Init / OnContentLoaded / Dispose)
│   │   ├── AegisServices.cs                 # Static holder for Barotrauma PluginServiceProvider services
│   │   ├── AegisNetPackets.cs               # AegisNetHeader enum & [NetworkSerialize] INetSerializableStruct payloads
│   │   ├── IAegisSharedModule.cs            # Shared module lifecycle contract
│   │   ├── AegisKeyBindSetting.cs           # Custom NoSync keybind/HUD-mode settings, Mouse3-5, conflict warnings & MP XML persistence
│   │   ├── ShieldDefinitions.cs             # XML + native ISettingsService (19 settings) loader & Home & Harbor detector
│   │   ├── ShieldMath.cs                    # Pure geometry, conformal ellipse, dome radius scaling & math
│   │   ├── ShieldStateStore.cs              # ConditionalWeakTable state, 16-bit flags & Item.Save/Load
│   │   ├── ShieldEventHub.cs                # Cached-snapshot cross-module tick & VFX event bus
│   │   ├── ShieldControlDispatcher.cs       # Authoritative control routing, InputType.Aim & reach checks
│   │   ├── PersonalShieldManager.cs         # Personal shield & Sanctuary Dome runtime state machine
│   │   ├── ProstheticWeaponManager.cs       # Hardlight Blade Arm & Anti-Alien Arc/EMP Disruptor Arm combat runtime
│   │   ├── SubmarineShieldManager.cs        # Submarine/outpost shields, Periscope Hybrid T3, local Breach-Seal switch & Console scope
│   │   ├── SelfTests.cs                     # Automated unit & regression test suite (F3: aegis_selftest & CLI CoreCLR runner)
│   │   ├── Tests/                           # Domain-split SelfTests partial classes (Math, Personal, Sub, Persistence, Regressions)
│   │   └── Patches/                         # PersonalDamage, SubmarineDamage, ProjectileIntercept, ExteriorMount, DlcInterop
│   ├── Client/                              # Compiled only into AegisEnergyShieldsClient.dll
│   │   ├── AegisClientMod.cs                # Internal static Client bootstrapper (Init / OnContentLoaded / Stop)
│   │   ├── BlueprintShopTooltipPatch.cs     # Client-only ItemPrefab.GetTooltip postfix showing "Already learned" status in Outpost Stores
│   │   ├── ShieldClientNet.cs               # IGameNetwork client handler & throttled Control/RequestSync sender
│   │   ├── ShieldWorldRenderer.cs           # LightManager.DebugDrawVertices post-lighting hex-grid, arcs & hit ripples
│   │   ├── ShieldSonarOverlay.cs            # Sonar.DrawSonar active sector & bubble arcs + world-space HUD bars
│   │   ├── PersonalShieldDockedHud.cs       # Portrait-docked personal shield HUD strip above HealthBarArea
│   │   ├── PersonalShieldInputController.cs # Personal/turret keybind dispatcher, Controls-tab shortcut, Escape, inline Quality.AddTooltipInfo & slot-tooltip hooks
│   │   └── ShieldInterfaceHud.cs            # Barotrauma-native diegetic machine UI, Periscope Shield Pod & MiniMap hull diagram
│   └── Server/                              # Compiled only into AegisEnergyShieldsServer.dll
│       ├── AegisServerMod.cs                # Internal static Server bootstrapper (Init / OnContentLoaded / Stop)
│       └── ShieldServerNet.cs               # Authoritative IGameNetwork sync, VFX broadcast & Control handler
├── tools/                                   # Local build, Cecil publicizer/retargeter & real CoreCLR test runner
│   ├── AegisBuildTool/                      # Offline Mono.Cecil CLI (net8.0 w/ RollForward=Major: publicize, retarget-client, verify-dlls)
│   └── AegisCoreClrRunner/                  # x86_64 libcoreclr.dylib C host (host.c) + net8.0 Runner.cs
├── scripts/
│   ├── build_and_test.sh                    # Full v2.0 build, MonoGame retarget, Cecil verify, CoreCLR JIT/SelfTests/ALC unload
│   ├── sprite_packer.swift                  # macOS CoreGraphics+ImageIO chroma cutout & atlas packer (writes art_raw/sprite_manifest.json)
│   ├── validate_sprites.py                  # Python 3.13 stdlib PNG RGBA8 / sourcerect / stray-manifest validator
│   ├── validate_xml.py                      # Full v2.0 Barotrauma XML / PluginInfo / pin / dependency / ID / upgrade validator
│   ├── build_tutorial_sub.py                # Procedural builder for AEV-01 Aegis Proving Ground tutorial sub
│   ├── validate_sub.py                      # Tutorial sub hull, propeller, dimensions & waypoint validator
│   ├── deploy_local.sh                      # Clean rsync deployment into Barotrauma LocalMods/ (macOS/Linux)
│   ├── deploy_local.ps1                     # Native Windows PowerShell 5.1/7+ installer (Steam discovery, robocopy/junction, MOTW unblock)
│   └── deploy_local.cmd                     # Double-clickable Windows launcher forwarding args/drag-and-drop to deploy_local.ps1
└── mod/                                     # Distributable Barotrauma content package (zero stray dev files or assemblies.sig)
    ├── filelist.xml                         # modversion="2.0.0", optional DLC dep, <PluginInfo>, base XMLs & optional DLC <FileGroup>
    ├── bin/                                 # Prebuilt cross-platform net8.0 native plugin assemblies
    │   ├── Client/Mac/AegisEnergyShieldsClient.dll
    │   ├── Client/Windows/AegisEnergyShieldsClient.dll
    │   ├── Client/Linux/AegisEnergyShieldsClient.dll
    │   └── Server/AegisEnergyShieldsServer.dll
    └── Content/
        ├── icon.png                         # 256x256 Descendants Aegis emblem (modicon in filelist.xml)
        ├── PluginInfo.xml                   # Native Barotrauma plugin assembly manifest (notsyncedinmultiplayer="false")
        ├── ShieldDefinitions.xml            # Data-driven stats, Focus Mode & audio paths
        ├── Texts/English.xml                # All localization, diegetic UI & 38 aegis.setting.* strings
        ├── Afflictions/ShieldAfflictions.xml
        ├── Items/                           # PersonalShields, SubmarineShields, ShieldRetrofitKits, ShieldBlueprints
        ├── Upgrades/ShieldUpgradeModules.xml
        ├── ItemAssemblies/                  # 4 pre-wired Sub Editor ItemAssembly kits
        ├── Submarines/AegisProvingGround.sub
        ├── DLC_HomeAndHarbor/               # 4 separate ContentFile XMLs (Technology, Unlocks, Swappables, Blueprints)
        └── Textures/                        # 11 power-of-two RGBA8 PNG atlases (incl. hardlight_field.png)
```

---

## 2. Native Barotrauma `v1.15.41.0` Plugin (`IBarotraumaPlugin`) Rules & Gotchas

Key engineering constraints verified directly against local Barotrauma `v1.15.41.0` (`Barotrauma.dll`, `BarotraumaCore.dll`, `DedicatedServer.dll`) and the `Home & Harbor` native plugin:

1. **Cross-Platform Prebuilt DLLs (`Content/PluginInfo.xml` & `Mono.Cecil` Retargeting):**
   - Barotrauma's native `PluginLoader` reads `<PluginInfo file="%ModDir%/Content/PluginInfo.xml" />` with `notsyncedinmultiplayer="false"` (enforcing multiplayer Client/Server hash parity; native code plugins set `CanBeDownloadedFromServer = false`, so clients subscribe directly on Steam Workshop).
   - **Per-OS Client DLLs are mandatory:** Client builds reference OS-named MonoGame assemblies (`MonoGame.Framework.{MacOS,Windows,Linux}.NetStandard`, `Version=3.7.0.0`, `PublicKeyToken=null`), which `PluginLoadContext` does **not** remap across operating systems. Because the MonoGame API surface is identical across OSes, `tools/AegisBuildTool retarget-client` takes any host-compiled Client DLL (Mac, Windows, or Linux) and swaps its single MonoGame `AssemblyNameReference` via `Mono.Cecil` to emit all 3 OS Client DLLs from one machine.
   - **Single OS-Independent Server DLL:** `AegisEnergyShieldsServer.dll` has **zero** `MonoGame.Framework.*` references and ships once with `platforms="Any" targets="Server"`.
   - **Mandatory Assembly Metadata (`PluginLoader.TryLoadPlugin`):** All 4 DLLs target standard `net8.0` (referencing cross-platform `System.Runtime 8.0.0.0`, never `System.Private.CoreLib`) and embed `Version=2.0.0.0`, `[assembly: AssemblyCompany(...)]`, and `[assembly: AssemblyMetadata("GameVersion", "1.15.41.0")]`. Community mods **must omit `assemblies.sig`** (reserved for FakeFish's private RSA key; missing signature shows the normal one-time approval prompt, while an invalid signature hard-blocks loading).
   - **Build-Time Publicizer + `IgnoresAccessChecksTo`:** `tools/AegisBuildTool publicize` generates gitignored build-time reference DLLs in `.publicized/` (skipping compiler-generated and event backing fields to prevent `CS0229`), and MSBuild emits `[assembly: IgnoresAccessChecksTo("Barotrauma" | "DedicatedServer" | "BarotraumaCore")]` so direct access to Barotrauma internals (`CustomInterface.uiElementContainer`, `Sonar`, `MiniMap`, `Projectile.HitscanResult`, `StatusEffect.explosions`, `Holdable`, `MeleeWeapon`) JITs cleanly against real unpublicized game DLLs.
2. **Lifecycle, Service Lookup & `PluginUnloadVerifier` Collectible ALC Hygiene:**
   - `AegisShieldsMod : IBarotraumaPlugin` keeps an empty parameterless constructor and resolves native services (`IHarmonyProvider`, `IGameNetwork`, `ISettingsService`, `IDebugConsole`, `IContentPackageRetrievalService`) exclusively inside `Init()` via the separate static holder **`AegisServices`** (`PluginServiceProvider.GetService<T>()` inspects `Assembly.GetCallingAssembly()` against `loadedPlugins`, so never call it from a constructor or `.cctor`).
   - Exact load sequence: `Init()` → content XMLs load → `OnContentLoaded()` → **`ISettingsService.Load()`** (persisted settings load from disk *after* `OnContentLoaded()`, so settings also refresh on change/round start).
   - **`IDebugConsole` Client/Server Parity:** Client `RegisterCommand` has 5 parameters while Server has 6 (extra `onClientExec`); always pass `getValidArgs: null` as a **named argument** in shared code.
   - **Collectible `PluginUnloadVerifier` Gate:** On unload, Barotrauma calls `Dispose()`, disposes `ITransientService`s (`IHarmonyProvider` auto-unpatches Harmony; `IDebugConsole` auto-removes commands), calls `PluginLoadContext.Unload()`, runs up to `10× GC.Collect()`, and asserts `!WeakReference<PluginLoadContext>.IsAlive`. To guarantee zero pinned ALC roots:
     - `ShieldInterfaceHud.Stop()` iterates all tracked `DiegeticPanel` hosts, explicitly nulls all 11 child GUI widget callbacks (`OnClicked`, `OnMoved`, `OnReleased`, and `GUICustomComponent` draw/update handlers), calls `MiniMapHost?.ClearChildren()` and `RootFrame?.ClearChildren()`, restores `ci.uiElementContainer.Visible = true` / `IgnoreLayoutGroups = false`, and detaches `RootFrame.RectTransform.Parent = null` so Barotrauma's static `GUI.MouseOn`/`DragStartComponent` cannot pin our ALC.
     - `Dispose()` stops Client/Server bootstrappers and shared modules, rolls back `DlcInteropPatches` tier-row mutations, disposes `Texture2D`s, clears all 6 `ConditionalWeakTable`s and runtime caches (`ShieldStateStore.ResetAll()`, `ShieldDefinitions.Reset()`, `SubmarineShieldManager.ClearRuntimeCaches()`, `ProjectileInterceptPatches.ClearRuntimeCaches()`), nulls `OwnPackage`, and calls `AegisServices.Reset()` (which also invokes `(GameNetwork as IDisposable)?.Dispose()` so `RegisteredNetworkHooks` detach deterministically).
     - `tools/AegisCoreClrRunner` enforces this exact collectible `AssemblyLoadContext` unload check automatically on every `./scripts/build_and_test.sh` run!
3. **Native `ISettingsService` (`19` Settings, Rebindable Keybinds) & v1.0 Save/Sub Backwards Compatibility:**
   - All **19** settings (`7` `ServerAuthority` balance settings + `8` `ClientPermissiveDesync` visual/audio/HUD settings + `4` `NoSync` HUD mode & rebindable keybind settings: `PersonalShieldHudMode`, `PersonalShieldToggleKey` [default `F`], `TurretShieldToggleKey` [default `F`], `VanguardDischargeKey` [default `K`]) register in `Init()` under **Settings → Mod Settings → Aegis Energy Shields** using the 38 `aegis.setting.<name>.{name,tooltip}` keys in `English.xml`.
   - `PersonalShieldInputController` also appends a lightweight **Aegis Energy Shields Keybinds** shortcut bar to Barotrauma's **Settings → Controls** tab (jumping directly to **Mod Settings → Aegis Energy Shields** with zero static GUI references) and persists client-local (`NoSync` / `ClientPermissiveDesync`) XML entries safely on Multiplayer clients via `AegisKeyBindSetting.TryPersistClientLocalSettings` (working around `SettingsMenu.ApplyInstalledModChanges` skipping `SettingsService.Save()` when `GameMain.Client != null`, while preserving previously saved local `ServerAuthority` disk values untouched). `AegisKeyBindSetting` supports keyboard keys + `Mouse3`/`Mouse4`/`Mouse5`, right-click unbind (`None`), vanilla + sibling conflict detection (allowing mutually exclusive `PersonalShieldToggleKey == TurretShieldToggleKey`), and tab-switch-safe `Esc` capture cancellation.
   - Four Barotrauma `ISettingsService` traps handled explicitly in `ShieldDefinitions.cs`: (a) `ShowInUI = true` (defaults `false`), (b) `UseSlider = true` on `FloatSetting` (defaults `false`), (c) `IsAllowedToSet = (_, client) => client == null || client.HasPermission(ClientPermissions.ManageSettings)` on all 7 `ServerAuthority` settings (default blocks remote Dedicated Server admins), and (d) explicit `float.IsFinite` + exact `[min, max]` clamping in `RefreshSettings()` (`FloatSetting`/`IntSetting` perform no clamping on `Load`/`ReadMessage`).
   - **v1.0 Save, `Item.Load` 5-Param & Campaign `pendingswap` Compatibility:** Items continue using standard Vanilla XML components (`Powered`, `PowerContainer`, `ConnectionPanel`, `CustomInterface`, `Controller`, `ItemContainer`, `Holdable`, `Wearable`, `MeleeWeapon`, `LightComponent`, `TriggerComponent`, `SwappableItem`), strongly-typed `ConditionalWeakTable<Item, ShieldRuntimeState>` in `ShieldStateStore.cs` (zero-boxing and standalone unit-testable), and Harmony Postfixes on `Item.Save(XElement)` / `Item.Load(...)` (resolved by matching the `(ContentXElement, Submarine, IdRemap, ...)` parameter prefix so both 4-param `v1.15.34.1` and 5-param `v1.15.38.1+` overloads bind cleanly!) persisting `aegis_angle`, `aegis_fixed`, `aegis_recharge`, `aegis_enabled`, `aegis_focus`, `aegis_hp`, `aegis_maxhp`, `aegis_phasecharge` (Vanguard Phase Discharge), `aegis_domeradius`, `aegis_owner_team` (Sanctuary Dome team affinity), `aegis_mount_center` / `aegis_mount_sweep`, `aegis_turret_addon` / `aegis_turret_addon_quality` (Bastion turret add-on tier & crafted Quality `0..3`), and `aegis_console_angle` (on `subshield_console`). When Barotrauma executes a campaign Outpost swap via `pendingswap` during submarine load (e.g., `subshield_core_360 → subshield_phase_emp`, `subshield_retrofit_small → subshield_retrofit_large`, or `coilgun → subshield_emitter_small`), `ItemLoadPostfix` detects the prefab change, skips stale `aegis_hp`/`aegis_maxhp` so the new generator boots at full upgraded HP while keeping modes/angles/wiring intact, and parses any `<Turret RotationLimits>` from the original element to preserve exact cutout limits across campaign transitions. `ItemLoadPostfix` also syncs `subshield_breachseal`'s local 1-click `<Controller>` switch (`State` & mounted `CanBePicked`), while `SubmarineShieldManager` enforces mounted-only `Controller.Pick` gating (so loose unmounted spares pick up cleanly with `[E]`), bidirectional `toggle`/`set_state` MP sync, and `item.AllowSwapping = mounted` on attachable swappable shields (`subshield_core_360`, `subshield_phase_emp`, `subshield_retrofit_small`, `subshield_retrofit_large`) so wall-mounted units on vanilla submarines automatically appear in Outpost **Customize** while unmounted spares stay hidden. Legacy `aegis_phase` / `aegis_silent` save attributes from older saves are safely ignored on load.
4. **Barotrauma XML & Input Pitfalls (`<CustomInterface>`, `<PowerContainer>`, `InputType.Aim`):**
   - Vanilla `CustomInterface.UpdateHUDComponentSpecific` hides `GuiFrame` if `uiElements` is empty. Keep existing `<TickBox>` / `<Button>` children with `<StatusEffect type="OnUse" target="This" />` inside `<CustomInterface>`, then let `ShieldInterfaceHud.cs` hide `ci.uiElementContainer` (`Visible = false`, `IgnoreLayoutGroups = true`) and mount Barotrauma-native controls (`PowerButton`, `SwitchHorizontal`, `DeviceSliderSeeThrough`, `DeviceProgressBar`, `IndicatorLight*`, `MiniMap.CreateMiniMap(...)`) as sibling children of `ci.GuiFrame.RectTransform`. For machines that also expose an `<ItemContainer>` (e.g., `sanctuary_dome_projector`), set `allowuioverlap="false"` on BOTH components so `Item.SetHUDLayout()` docks them side-by-side cleanly.
   - Never check `HumanoidAnimController.aiming` for hold-to-aim logic—`UpdateAnim()` resets `aiming = false` before `OnServerTick` and `Character.Draw` run! Use server-authoritative `Character.IsKeyDown(InputType.Aim)` via `ShieldControlDispatcher.IsCharacterAiming(...)`.
   - Never call `MiniMap.CreateMiniMap(...)` inside `CustomInterface.CreateGUI()` (before `Hull.HullList` and `parent.Rect` are finalized)—always build lazily on first `UpdateHUDComponentSpecific` and pass `MiniMapSettings.Default` (never `default(MiniMapSettings)`).
   - Never use `[Obsolete]` `Submarine.CreateMiniMap(...)`, and remember `MiniMap.ScaleRectToUI(...)` returns coordinates relative to `(0, 0)`—always add `parentUiRect.Location`!
   - On `<PowerContainer>`, set `Capacity` before `Charge` and set `ExponentialRechargeSpeed="False"` on shield capacitor banks for predictable linear recharge curves. On circular `<TriggerComponent>`s, omit `width`/`height` and set `radius` (scaled by `1 / item.Scale` in world units).
   - In `filelist.xml`, base blueprints (`ShieldBlueprints.xml`) load unconditionally in Base Content (`mod/Content/Standalone/` is retired and removed), while the optional Home & Harbor `<Dependency>` uses `steamappids="3714450"` with `order="Above"` and its `<FileGroup>` gates DLC XMLs with `<Conditional dependencies="homeandharbor" />` (if adding negative dependency checks in Barotrauma, always use `neq <id>`, never `!<id>`).
5. **Zero-Dependency Reflection Interop for Home & Harbor DLC:**
   - Never add `using HomeAndHarbor;` anywhere in C#.
   - `DlcInteropPatches.cs` guards everything behind `ShieldDefinitions.IsHomeAndHarborActive()`. During `OnLoadCompleted()`, it appends our 3 research nodes into `HomeAndHarbor.TechnologyTreePrefab.Tiers` (`ImmutableArray<TechnologyTier>`) via `AccessTools.TypeByName(...)` reflection and injects our 6 `<CatalogItem>` XML elements directly into `devicecatalog`'s `<ItemCatalog>` `ConfigElement` (so both `ItemCatalog.CreateGUI()` and `ItemCatalogBlueprint.InheritCatalogProperties()` see all Aegis blueprints without crashing). `Stop()` removes the injected XML elements and rolls back all mutated tier rows.

---

## 3. Shared / Client / Server Module Architecture

Both compiled targets (`AegisEnergyShieldsClient.dll` with `#if CLIENT` and `AegisEnergyShieldsServer.dll` with `#if SERVER`) share `src/Shared/` and expose a single `IBarotraumaPlugin` root:

### Shared (`src/Shared/`)
- **`AegisShieldsMod` (`IBarotraumaPlugin`):** Unified plugin entry point (`Init()` / `OnContentLoaded()` / `Dispose()`), initializes `AegisServices`, registers `AegisNetHeader` and `aegis_selftest`, owns the `IHarmonyProvider` Harmony instance, drives `OnServerTick` when authoritative (`GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient`), and invokes `AegisClientMod` (`#if CLIENT`) or `AegisServerMod` (`#if SERVER`).
- **`AegisServices`:** Static service container isolating `PluginServiceProvider.GetService<T>()` calls (`HarmonyProvider`, `GameNetwork`, `Settings`, `DebugConsole`, `ContentPackages`) strictly inside `Init()` and clearing them in `Reset()`.
- **`AegisNetPackets`:** Declares `AegisNetHeader` (`byte` enum `0..6`, including `CyberArc = 6`) and `[NetworkSerialize]` `INetSerializableStruct` wire structs shared by Client and Server.
- **`ShieldDefinitions`:** Loads `Content/ShieldDefinitions.xml` (with fallback defaults), registers and reads all 19 native `ISettingsService` settings (including `AegisKeyBindSetting` keybinds & `AegisCycleStringSetting` HUD mode) with defensive bounds clamping, and caches Home & Harbor DLC presence.
- **`ShieldMath`:** Pure static allocation-light math:
  - Angle normalization & 0°/360° arc checks (`NormalizeAngleDeg`, `DeltaAngleDeg`, `IsAngleInArc`).
  - Adaptive hull-conformal rounded-box submarine envelopes (`SubmarineEnvelope`, `FitAdaptiveRoundedBox`, `TryGetSubmarineRoundedBox`, exact `O(1)` `EvaluateRoundedBoxSdf`, `TryIntersectSegmentRoundedBox`, `TryIntersectRayRoundedBox`, `SampleRoundedBoxAtBearing`, `IsOutwardFriendlyShot`) shared 1:1 across world rendering, Sonar, MiniMap, projectile/laser/explosion interception, and `20 Hz` enemy-only kinetic rim repulsion (`ComputeRimRepulsionMassFactor`, `ComputeRimBounceDeltaV`, `ComputeRimContactDrain`); turret rotation-limit CW↔CCW conversion & Edge-Clamp A1 stops (`ConvertTurretRotationLimitsToWorld`, `ConvertWorldMountToTurretRotationLimits`, `ComputeEffectiveTurretArc`, `ClampTurretBearing`, `MirrorAngleHorizontalDeg`) and turret-anchored local umbrella geometry (`TryTestTurretLocalCoverage`, `TryIntersectSegmentTurretArc`, `TryIntersectRayTurretArc`); full-body posture-adaptive Personal 360° oriented aura fitting (`CreateDefaultPersonal360Envelope`, `FitOrientedBodyEnvelope`); straight edge-projected handheld barrier geometry (`ComputeStraightBarrierBasis`, `TryGetPersonalStraightBarrier`, `TryIntersectSegments`, `TryTestStraightBarrierBlock`); plus body-anchored heavy prosthetic bulwark arc geometry (`ComputeProstheticArcCenter`, `IsOutwardFriendlyBulwarkShot`, `TryTestBulwarkArcBlock`).
  - Adjustable `100–280 px` Sanctuary Dome swept segment/ray circle interception, `(r/180)^1.5` power scaling (`ComputeDomeRadiusPowerScale`), and outward friendly-fire filter (`IsOutwardFriendlyShot`).
  - Focus Mode, Outpost Upgrade & Quality helpers (`ComputeEffectiveArcWidthDeg`, `ComputeFocusDamageMultiplier`, `ComputeFocusKnockbackMultiplier`, `CanBufferCrushDepth`, `ComputeSubmarinePowerDemandKw`, `ComputeRechargeRateMultiplier`, `ComputeRebootTimeMultiplier`, `ComputeHardeningDamageMultiplier`, `ComputeHardeningWearMultiplier`, `QualityMultiplier` [`+8% / +16% / +24%` for Personal/Dome/Prosthetics Q1–Q3], `SubmarineQualityMultiplier` [`+5% / +10% / +15%` for Submarine/Turret Q1–Q3], `ScreenDeltaToWorldBearingDeg`).
  - Absorption/overflow & timer stepping (`ComputeAbsorption`, `StepShieldTimers`).
- **`ShieldControlDispatcher`:** Unified singleplayer & multiplayer control gate (`ShieldControlOp` values `0,1,2,4,6,7,8,9`, incl. `TriggerPhaseDischarge = 8`, `SetDomeRadius = 9`; opcodes `3` & `5` reserved/ignored), `ApplyFocusMode`, server-synced aim check (`IsCharacterAiming` via `InputType.Aim`), value clamping (`ClampControlValue`), reach/ownership validation (`CanCharacterControlItem`), and dispatch to `PersonalShieldManager` / `SubmarineShieldManager`.
- **Harmony Patch Modules (`src/Shared/Patches/`):**
  - `PersonalDamagePatches.cs` — `Character.ApplyAttack` (struct `AttackScaleState`, zero heap alloc) & `Character.DamageLimb` interception (including allied bulwark shelter), melee shield-bash charge spend + `aegis_energy_blade` hardlight impact forwarding, `RangedWeapon.Use` postfix driving `aegis_arc_emitter` hitscan/overload/chain-arc, directional aim movement-speed scaling (`0.85×` Buckler / `0.60×` Prosthetic Bulwark via `Character.ApplyMovementLimits`) plus optional `ImmobilizeWhileProjecting` / `Propulsion.Use` hooks for custom XML definitions, and single-arm prosthetic slot-exclusion hooks; UI/signal hooks consolidated into `SubmarineShieldManager` to eliminate duplicate Harmony postfixes.
  - `SubmarineDamagePatches.cs` — `Structure.AddDamage`, `Item.AddDamage`, `Explosion.Explode` (scoped EMP & personal bulwark single-drain deduplication), crush-depth interception.
  - `ProjectileInterceptPatches.cs` — ~50 px outer-hull swept + hitscan interception, recoverable projectile `DamageMultiplier` restoration, active `aegis_directional_shield` straight-barrier & `aegis_prosthetic_arm` heavy bulwark curved-arc (ally-cover + one-way outward fire) projectile/laser blocking, & dynamic-radius Sanctuary Dome one-way filtering.
  - `ExteriorMountPatches.cs` — EVA hull-clamp attachment validation & through-hull wiring support for `subshield_retrofit_*`.
  - `DlcInteropPatches.cs` — Optional Home & Harbor Research Tree & Device Catalog injection with full `Stop()` rollback.

### Client (`src/Client/`) & Server (`src/Server/`)
- **`AegisClientMod` & `AegisServerMod`:** `internal static class` target bootstrappers invoked by `AegisShieldsMod` (`Init(Harmony)` / `OnContentLoaded()` / `Stop()`).
- **`BlueprintShopTooltipPatch.cs`:** Client-only Harmony postfix on `ItemPrefab.GetTooltip(Character)` appending vanilla `unlockedrecipe.true` / `unlockedrecipe.false` learning status onto outpost store tooltips for items defining `UnlockedRecipeInToolTip` (cleanly unpatched via `IHarmonyProvider` in `Stop()`).
- **`ShieldWorldRenderer.cs`:** Post-lighting Harmony postfix on `LightManager.DebugDrawVertices` (inside `GameScreen.DrawMap` after `LightMap` multiplication and before `LosEffect`) plus `Item.Draw` postfix for smoothly slewing Bastion turret barrels & synced emitter `LightComponent` rotation, drawing smooth 3-stop radially faded adaptive rounded-box `hex_grid.png` / `hardlight_field.png` shells & `30°` Focus arcs, turret-anchored local shield umbrellas (`300–500 px`) with projection filaments, world-space Periscope Gunner traversal stop fans & aim sightlines (`DrawPeriscopeTurretStops`, visible even while the turret shield is OFF), dynamic-radius Sanctuary domes with localized rim-contact flare, Breach-Seal patches, full-body posture-adaptive personal 360° auras, straight edge-projected `aegis_directional_shield` planar barriers & body-anchored `140°` (`125 px`) heavy prosthetic bulwark arcs with forearm emitter filaments and directional impact lobes, deployed `aegis_energy_blade` plasma edges + slash crescents, `aegis_arc_emitter` jagged multi-segment lightning & 2-hop chain bolts, hit-ripple rings (`AegisUIAtlas.png`), and per-frame decaying positional water distortion (`GameScreen.AddPositionalDistortion`), respecting `ShieldVfxOpacity`, `ScreenBreakFlashIntensity`, `ColorblindSafeMode`, and `GUI.DisableHUD`.
- **`ShieldSonarOverlay.cs`:** Harmony hook on `Sonar.DrawSonar` drawing disc-clipped adaptive rounded-box 360°/Focus shells, turret-anchored local Bastion/Retrofit umbrellas with faint legal sweep cones & mount pips, plus floating `HUDProgressBar` overlays (gated by `HasPower`, `ShowSonarOverlay`, and world-space interpolated `DrawPosition`).
- **`ShieldInterfaceHud.cs`:** Replaces generic `<CustomInterface>` tickboxes with Barotrauma-native diegetic panels, lazy `MiniMap.CreateMiniMap` hull diagrams scoped strictly to individual Console-managed **360° Cores & Fixed EVA Retrofits** (per-unit target cycling with `0–360°` Focus aiming, no bulk grid mode, preserving multi-shield stacking) with **faint read-only passive overlays** of active Periscope turrets & Breach-Seals, a compact zero-allocation **Periscope Shield Gunner HUD** (`Controller.DrawHUD` postfix) showing status, integrity, capacitor/kW, clamped bearing + amber `STOP` badge, and Hybrid T3 control hint, live MP-synced Outpost upgrade summary tooltips (`SubmarineShieldManager.GetUpgradeLevel`), the docked Sanctuary Dome radius machine panel, vertically stacked personal HUD strips, and thorough `PluginUnloadVerifier`-safe delegate/child teardown in `Stop()`.
- **`ShieldServerNet.cs` & `ShieldClientNet.cs`:** Native `IGameNetwork` authoritative state sync, VFX broadcast, and client control transport.

---

## 4. Native `IGameNetwork` Wire Protocol (`AegisNetHeader` + `[NetworkSerialize]`)

All multiplayer traffic uses Barotrauma's native `IGameNetwork` (`ClientPacketHeader.PLUGIN_CUSTOM` / `ServerPacketHeader.PLUGIN_CUSTOM`, keyed by `PluginMetadata.IdentifierHash`, always `DeliveryMethod.Reliable`) with `AegisNetHeader` (`byte` enum `0..6`) and `[NetworkSerialize]` `INetSerializableStruct` structs defined in `src/Shared/AegisNetPackets.cs` *(note: `BarotraumaCore`'s serializer does not support `sbyte`, so `CapPctQuant` uses `byte` with `255` = no capacitor and `0..100` = %)*:

| Header (`AegisNetHeader`) | Direction | Cadence & Guardrails | `[NetworkSerialize]` Struct Payload |
|---|---|---|---|
| `StateBatch = 0` | Server → Client | Discrete deltas (`RequiresReliableStateSync`: flags/modes/power, recharge rate, mount limits, or `DeployableDome` radius) flush immediately; continuous HP/angle/power telemetry throttled to `~8 Hz` (`0.12 s`); full snapshot on join/sync (client caps `count <= 64` & verifies `float.IsFinite`) | `AegisStateBatchPacket` (`[NetworkSerialize(ArrayMaxSize = 64)] AegisShieldStateRecord[] Entries`): `ItemId` (`ushort`), `Hp` (`float`), `MaxHp` (`float`), `Flags` (`ushort` — bits `0,2,4..7` state/modes, **bits `1` & `3` = `TurretAddonQuality` `0..3` [LSB bit 1, MSB bit 3]**, **bit 8 = `FocusMode`**, **bit 9 = `IsAimProjecting`**, **bit 10 = `!HasPower`**, **bit 11 = `IsRecharging`**, **bits `12..13` = `OwnerTeam`**, **bits `14..15` = `TurretAddonTier`**), `AngleQuant` (`byte` — stores quantized `DomeRadiusPx` `100..280` for `DeployableDome`), `PhaseQuant` (`byte` — Vanguard Phase Charge), `PowerKwQuant` (`ushort`), `CapPctQuant` (`byte`, `255` = none, `0..100` = %), `RechargePctQuant` (`byte`, `10..100`), `MountCenterQuant` (`byte`, `0` = unset, `1..252` = `[0, 360)°`), `MountSweepQuant` (`byte`, `0` = unset, `7..252` = `[10, 360]°`) |
| `Hit = 1` | Server → Client | Throttled to `<= 15/s` per submarine | `AegisHitPacket`: `ItemId` (`ushort`), `RelX` (`short`), `RelY` (`short`), `IntensityQuant` (`byte`), `HitFlags` (`byte` — `bit 0 = IsEmp`, `bit 1 = Broke`, `bit 2 = IsSubmarine`, `bit 3 = IsDome`, `bits 4..7 = 16-sector impact angle`) |
| `Break = 2` | Server → Client | Immediate on collapse/EMP break (client verifies `float.IsFinite` coords) | `AegisBreakPacket`: `ItemId` (`ushort`), `WorldX` (`float`), `WorldY` (`float`), `BreakFlags` (`byte` — `bit 0 = IsEmp`, `bit 1 = IsSubmarine`, `bit 2 = IsDome`), `ShieldColor` (`Color`) |
| `Discharge = 3` | Server → Client | Immediate on Vanguard Phase Discharge (client verifies `float.IsFinite` coords & radius) | `AegisDischargePacket`: `ItemId` (`ushort`), `WorldX` (`float`), `WorldY` (`float`), `RadiusPx` (`float`), `IntensityQuant` (`byte`), `ShieldColor` (`Color`) |
| `Control = 4` | Client → Server | Discrete clicks sent immediately; diagram/slider drags throttled to `15 Hz` + final commit (server enforces `InGame`, alive/reach checks & `30 pkt/s` rate limit) | `AegisControlPacket`: `ItemId` (`ushort`), `OpCode` (`byte`: `0,1,2,4,6,7,8,9`; `3` & `5` reserved/ignored; `9 = SetDomeRadius`), `Value` (`float`) |
| `RequestSync = 5` | Client → Server | Sent on join/re-sync (server enforces `2.0 s` per-session cooldown & unconditional disconnect pruning) | `AegisRequestSyncPacket`: `Version` (`byte`) |
| `CyberArc = 6` | Server → Client | Immediate on powered `aegis_energy_blade` slash or `aegis_arc_emitter` shot (rate-limited `<= 20/s` per `ItemId` bucket; fixed 40-byte struct, zero heap arrays) | `AegisCyberArcPacket`: `ItemId` (`ushort`), `Flags` (`byte` — `bit 0 = FlagBladeSlash`, `bit 1 = FlagOverloadOrDisrupt`, `bit 2 = FlagFulgurium`), `StartX/Y` (`float`), `EndX/Y` (`float`), `ChainCount` (`byte`, `0..2`), `Chain1X/Y` (`float`), `Chain2X/Y` (`float`), `ArcColor` (`Color`) |

---

## 5. Tuning or Adding Shield Variants (Data-Driven XML)

1. **Tuning Existing Shields:** Edit any attribute in [`mod/Content/ShieldDefinitions.xml`](../mod/Content/ShieldDefinitions.xml) (`maxHp`, `arcWidthDeg`, `idlePowerKw`, `focusArcWidthDeg`, `focusDamageMultiplier`, `focusPowerMultiplier`, `empMultiplier`, `color`, sound paths, etc.) and redeploy—no C# edits required.
2. **Adding a New Shield Variant:**
   - Add a `<Shield identifier="my_new_shield" archetype="..." ... />` entry in `mod/Content/ShieldDefinitions.xml`.
   - Define the `<Item identifier="my_new_shield">` in `PersonalShields.xml` or `SubmarineShields.xml` using standard Vanilla XML components and matching tags (`aegis_personal_shield` or `aegis_sub_shield`).
   - Add localized strings in `mod/Content/Texts/English.xml` and pack its sprite via `scripts/sprite_packer.swift`.
   - Add crafting/unlock entries in `mod/Content/Items/ShieldBlueprints.xml` (base outpost-buyable schematics — note `;` in `UnlockedRecipeInToolTip`, `,` in `StatusEffect unlockrecipe`, and keep all `<RequiredSkill level <= 80>` to avoid Barotrauma's `>= 84` quality-roll overflow) and `DLC_HomeAndHarbor/ShieldRecipeUnlocks.xml` (optional Home & Harbor Research Tree).

---

## 6. Art & Sprite Pipeline (macOS CoreGraphics)

All **11** power-of-two RGBA8 PNG atlases in `mod/Content/Textures/` are built reproducibly from the **39** raw hardware `.png` sources in `art_raw/` plus **14** bespoke 4× CoreGraphics UI icons in `art_raw/ui/` and procedural shader/hologram generators via `scripts/sprite_packer.swift` (alongside the `256×256` `mod/Content/icon.png` emblem):

- **Atlases Produced:** `AegisIconsAtlas.png` (`512×512` — hardware, weapon, diving-suit bust & DLC `devicecatalog` placement icons + 13 amber/gold-bordered fabrication recipe schematic cards), `PersonalShields.png` (`1024×512` — left half `0..512` frontal floor/storage sprites; middle-right `512..752` dedicated RIGHT-facing side-profile worn sprites for `vanguard_phase_harness` at `512,0,128,180` and `helios_personal_shield` at `640,0,112,56` matching Vanilla `toolbelt` & DLC `bodyarmordescendant`; far-right `768..1016` toggleable `aegis_blade_arm` / `aegis_energy_blade` & `aegis_arc_arm` / `aegis_arc_emitter` sprites), `ShieldDivingSuits.png` (`1024×512` — Row 0 Tier-1 `aegis_combat_divingsuit` and Row 1 Tier-2 `aegis_abyss_divingsuit`: helmets + emissives, 1:1 `112×192` torso emissives at `856,0`/`856,256`, 128×128 bust icons, folded floor/crate, vertical/window/horizontal locker sprites), `AegisCombatSuitLimbs.png` (`512×256` — full 14-limb `HumanDefaultRagdoll.xml` spritesheet with `0.88×` far-limb shading), `AegisAbyssSuitLimbs.png` (`512×256` — full 14-limb `HumanDefaultRagdoll.xml` spritesheet with `0.88×` far-limb shading), `SubShieldDevices.png` (`1024×1024`), `SubShieldTurrets.png` (`1024×1024`), `AegisSchematics.png` (`1024×1024` — 6 `256×389` Shipyard schematic blueprint cards), `AegisUIAtlas.png` (`512×512` — 14 bespoke `art_raw/ui/*.png` icons incl. all 6 octagonal Outpost Upgrade medallions + 2 procedural VFX cells), seamless tileable `hex_grid.png` (`256×256`), and painterly hardlight plasma field `hardlight_field.png` (`256×256`).
- **Rebuild All Atlases (zero external dependencies beyond macOS Xcode Command Line Tools):**
  ```bash
  swiftc -O scripts/sprite_packer.swift -o /tmp/aegis_sprite_packer && \
    /tmp/aegis_sprite_packer "$(pwd)" && \
    rm -f /tmp/aegis_sprite_packer
  ```
- **Chroma-Keying:** Border BFS flood-fill + enclosed chroma-hole cutout (e.g., armor armhole) + 3-pass JPEG macroblock edge despill (`#FF00FF` magenta for cyan/emerald items; `#00FF00` green for violet `Aegis-720` / Vanguard items), followed by pixel-aligned procedural `BrokenSprite` (80%/0%) and strict-saturation `LightComponent` glow mask extraction.
- **Verification Manifest:** `scripts/sprite_packer.swift` writes the atlas cell manifest to `art_raw/sprite_manifest.json` (never inside `mod/`). Both `scripts/validate_sprites.py` and `scripts/validate_xml.py` fail if `sprite_manifest.json` exists anywhere inside `mod/`.

---

## 7. Build, Validation, Deployment & Testing Workflow

> **Custom Barotrauma Install Path:** If Barotrauma is installed outside the default Steam path, copy `UserBuildData.props.example` to `UserBuildData.props` (gitignored) and set `<BarotraumaDir>`, or set `BARO_DIR`. On Windows, `scripts\deploy_local.ps1` automatically resolves `-BarotraumaDir` → `BARO_DIR` → `UserBuildData.props` (`<BarotraumaDir>`) → Steam Registry + `libraryfolders.vdf` / `appmanifest_602960.acf` (AppID `602960`) → default Steam Program Files path.

Run the full native v2.0 build, real CoreCLR verification, and validator suite before every commit (macOS / Linux):

```bash
# 1. Publicize refs, build net8.0 Client+Server DLLs, retarget Mac/Windows/Linux Client DLLs,
#    verify Cecil metadata, and run x86_64 Barotrauma CoreCLR JIT + full SelfTests suite +
#    live Harmony gate + SubmarineInfo + collectible AssemblyLoadContext unload gate (macOS) + static validators
./scripts/build_and_test.sh

# 2. XML schema, PluginInfo.xml, pin, dependency, upgrade, stray-manifest & localization checks
python3 scripts/validate_xml.py mod/

# 3. Strict libxml2 well-formedness check
find mod/ -name "*.xml" -exec xmllint --noout {} +

# 4. RGBA8 PNG headers, power-of-two sizes, chroma-leak scan, art_raw/sprite_manifest.json & XML sourcerect bounds
python3 scripts/validate_sprites.py mod/

# 5. Tutorial submarine hull, propeller, dimensions & waypoint validation
python3 scripts/validate_sub.py

# 6. Sync clean mod/ package (incl. mod/bin/**/*.dll & Content/PluginInfo.xml) into Barotrauma LocalMods/
./scripts/deploy_local.sh
```

### Windows Local Deployment (`scripts\deploy_local.cmd` & `scripts\deploy_local.ps1`)

Windows users and testers can deploy the prebuilt `mod/bin/` assemblies directly into `<BarotraumaDir>\LocalMods\AegisEnergyShields` without installing the `.NET` SDK or `LuaCsForBarotrauma` (PowerShell 5.1 or PowerShell 7+):

```powershell
# Double-click scripts\deploy_local.cmd in Explorer (or drag-and-drop a Barotrauma folder onto it),
# or run from Command Prompt / PowerShell:
scripts\deploy_local.cmd
.\scripts\deploy_local.ps1

# Override Barotrauma path explicitly (otherwise checks BARO_DIR, UserBuildData.props, then Steam libraries):
.\scripts\deploy_local.ps1 -BarotraumaDir "D:\SteamLibrary\steamapps\common\Barotrauma"

# Local dev mode: create an NTFS directory junction to mod\ (no Administrator privileges required):
.\scripts\deploy_local.ps1 -Link

# Dry run or clean removal (safely deletes either a mirrored copy or an NTFS junction):
.\scripts\deploy_local.ps1 -WhatIf
.\scripts\deploy_local.ps1 -Uninstall
```

By default, `deploy_local.ps1` performs a clean mirror copy (`robocopy /MIR`, excluding `.DS_Store`, `Thumbs.db`, and `desktop.ini`), unblocks Mark-of-the-Web on deployed DLLs, and aborts if `Barotrauma` or `DedicatedServer` is currently running so Windows file locks on loaded plugin DLLs do not break deployment (pass `-Force` to bypass). `deploy_local.cmd` launches `deploy_local.ps1` with `-NoProfile -ExecutionPolicy Bypass`, forwards CLI arguments and drag-and-drop folder paths, and pauses only when opened from Explorer.

After deploying, launch Barotrauma (or fully restart it if files or DLLs were added/renamed/rebuilt in `LocalMods/`), approve the one-time community plugin prompt if shown, press `F3`, and run `aegis_selftest` to confirm the full automated test suite passes with zero F3 errors.

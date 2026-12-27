using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;
#if CLIENT
using Barotrauma.Lights;
using Microsoft.Xna.Framework.Graphics;
#endif

namespace AegisEnergyShields
{
    public static partial class SelfTests
    {
        private static void TestPersistenceFiniteFloatAndRechargeClamp()
        {
            // Valid finite floats parse cleanly
            Assert(ShieldStateStore.TryReadFiniteFloat("0", out float z) && Math.Abs(z) < 1e-5f, "Parse '0'");
            Assert(ShieldStateStore.TryReadFiniteFloat("123.5", out float pos), "Parse '123.5'");
            AssertNear(pos, 123.5f, 1e-4f, "Parsed positive float");
            Assert(ShieldStateStore.TryReadFiniteFloat("-42.25", out float neg), "Parse '-42.25'");
            AssertNear(neg, -42.25f, 1e-4f, "Parsed negative float");

            // Non-finite and invalid values MUST be rejected
            Assert(!ShieldStateStore.TryReadFiniteFloat("NaN", out _), "Reject 'NaN'");
            Assert(!ShieldStateStore.TryReadFiniteFloat("Infinity", out _), "Reject 'Infinity'");
            Assert(!ShieldStateStore.TryReadFiniteFloat("-Infinity", out _), "Reject '-Infinity'");
            Assert(!ShieldStateStore.TryReadFiniteFloat("", out _), "Reject empty string");
            Assert(!ShieldStateStore.TryReadFiniteFloat("   ", out _), "Reject whitespace");
            Assert(!ShieldStateStore.TryReadFiniteFloat(null, out _), "Reject null");
            Assert(!ShieldStateStore.TryReadFiniteFloat("abc", out _), "Reject non-numeric");

            // Persisted recharge rate clamps cleanly to [0.1, 1.0]
            AssertNear(ShieldStateStore.ClampPersistedRechargeRate(0f), 0.1f, 1e-4f, "Clamp 0 -> 0.1");
            AssertNear(ShieldStateStore.ClampPersistedRechargeRate(-2.5f), 0.1f, 1e-4f, "Clamp -2.5 -> 0.1");
            AssertNear(ShieldStateStore.ClampPersistedRechargeRate(0.05f), 0.1f, 1e-4f, "Clamp 0.05 -> 0.1");
            AssertNear(ShieldStateStore.ClampPersistedRechargeRate(0.65f), 0.65f, 1e-4f, "Preserve 0.65");
            AssertNear(ShieldStateStore.ClampPersistedRechargeRate(1.0f), 1.0f, 1e-4f, "Preserve 1.0");
            AssertNear(ShieldStateStore.ClampPersistedRechargeRate(4.2f), 1.0f, 1e-4f, "Clamp 4.2 -> 1.0");
            float nanClamp = ShieldStateStore.ClampPersistedRechargeRate(float.NaN);
            Assert(float.IsFinite(nanClamp) && nanClamp >= 0.1f && nanClamp <= 1.0f, "NaN recharge clamps into [0.1, 1.0]");
            float infClamp = ShieldStateStore.ClampPersistedRechargeRate(float.PositiveInfinity);
            Assert(float.IsFinite(infClamp) && infClamp >= 0.1f && infClamp <= 1.0f, "Inf recharge clamps into [0.1, 1.0]");
        }

        private static void TestPersistenceTwoTierCoresAndUpgradedMaxHp()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseDef), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

            // 1. Capacity-upgraded Heavy Core (Aegis-720) saved at 1950/2610 must NOT clamp to 1800/1800
            var upgradedHeavy = new ShieldRuntimeState(null!, heavyDef) { IsEnabled = true };
            ShieldStateStore.ApplyPersistedHpAndMaxHp(upgradedHeavy, savedHp: 1950f, hasSavedMaxHp: true, savedMaxHp: 2610f);
            AssertNear(upgradedHeavy.MaxHp, 2610f, 0.01f, "Upgraded Heavy Core restored MaxHp");
            AssertNear(upgradedHeavy.CurrentHp, 1950f, 0.01f, "Upgraded Heavy Core restored CurrentHp");
            AssertNear(upgradedHeavy.NormalizedCharge, 1950f / 2610f, 0.002f, "Upgraded Heavy Core preserves exact charge ratio");

            // 2. Legacy Heavy Core save without aegis_maxhp restores cleanly against full 1800 HP pool
            var legacyHeavy = new ShieldRuntimeState(null!, heavyDef) { IsEnabled = true };
            ShieldStateStore.ApplyPersistedHpAndMaxHp(legacyHeavy, savedHp: 1200f, hasSavedMaxHp: false, savedMaxHp: 0f);
            AssertNear(legacyHeavy.MaxHp, 1800f, 0.01f, "Legacy Heavy Core MaxHp stays 1800");
            AssertNear(legacyHeavy.CurrentHp, 1200f, 0.01f, "Legacy Heavy Core CurrentHp stays 1200");

            // 3. Capacity-upgraded Base Core (Aegis-360) saved at 1000/1305 must NOT clamp to 900/900 (no free heal!)
            var upgradedBase = new ShieldRuntimeState(null!, baseDef) { IsEnabled = true };
            ShieldStateStore.ApplyPersistedHpAndMaxHp(upgradedBase, savedHp: 1000f, hasSavedMaxHp: true, savedMaxHp: 1305f);
            AssertNear(upgradedBase.MaxHp, 1305f, 0.01f, "Upgraded Base Core restored MaxHp");
            AssertNear(upgradedBase.CurrentHp, 1000f, 0.01f, "Upgraded Base Core restored CurrentHp");
            AssertNear(upgradedBase.NormalizedCharge, 1000f / 1305f, 0.002f, "Upgraded Base Core preserves exact charge ratio");

            // 4. Fulgurium-boosted Helios-360 saved at 165/180 preserves 165/180
            var fulgHelios = new ShieldRuntimeState(null!, heliosDef) { IsEnabled = true };
            ShieldStateStore.ApplyPersistedHpAndMaxHp(fulgHelios, savedHp: 165f, hasSavedMaxHp: true, savedMaxHp: 180f);
            AssertNear(fulgHelios.MaxHp, 180f, 0.01f, "Fulgurium Helios restored MaxHp");
            AssertNear(fulgHelios.CurrentHp, 165f, 0.01f, "Fulgurium Helios restored CurrentHp");

            // 5. Corrupted NaN savedMaxHp / negative savedHp cannot poison state
            var safeCore = new ShieldRuntimeState(null!, baseDef);
            ShieldStateStore.ApplyPersistedHpAndMaxHp(safeCore, savedHp: -50f, hasSavedMaxHp: true, savedMaxHp: float.NaN);
            Assert(float.IsFinite(safeCore.MaxHp) && safeCore.MaxHp >= 10f, "NaN MaxHp rejected safely");
            AssertNear(safeCore.CurrentHp, 0f, 0.01f, "Negative savedHp clamps to 0");
        }

        private static void TestStateStoreResetAllClearsWeakTables()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

            using var stateScope = PreserveStateStoreScope();
            var dummyItem = (Item)RuntimeHelpers.GetUninitializedObject(typeof(Item));
            var dummyChar = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));

            var firstState = new ShieldRuntimeState(dummyItem, heliosDef);
            ShieldStateStore.RegisterStateForTesting(dummyItem, firstState);
            ShieldStateStore.SetCharacterOverflow(dummyChar, 0.35f, false);

            Assert(ShieldStateStore.TryGet(dummyItem, out var foundBefore) && ReferenceEquals(foundBefore, firstState),
                "Registered item must be retrievable before ResetAll");
            Assert(ShieldStateStore.TryPeekCharacterOverflow(dummyChar, out var ovBefore) && Math.Abs(ovBefore.Ratio - 0.35f) < 1e-4f,
                "Character overflow must be retrievable before ResetAll");

            // ResetAll MUST clear ConditionalWeakTables as well as tracked lists
            ShieldStateStore.ResetAll();

            Assert(!ShieldStateStore.TryGet(dummyItem, out _), "ResetAll must clear StateTable ConditionalWeakTable");
            Assert(!ShieldStateStore.TryPeekCharacterOverflow(dummyChar, out _), "ResetAll must clear CharacterOverflowTable");
            Assert(ShieldStateStore.AllTrackedStates.Count == 0, "ResetAll must clear AllTrackedStates");
            Assert(ShieldStateStore.ActivePersonalShields.Count == 0, "ResetAll must clear ActivePersonalShields");
            Assert(ShieldStateStore.ActiveDomes.Count == 0, "ResetAll must clear ActiveDomes");
            Assert(ShieldStateStore.ActiveSubShields.Count == 0, "ResetAll must clear ActiveSubShields");
            Assert(ShieldStateStore.ActiveBreachSeals.Count == 0, "ResetAll must clear ActiveBreachSeals");

            // Re-registering the SAME Item instance must succeed cleanly (no duplicate-key exception or zombie orphan)
            var secondState = new ShieldRuntimeState(dummyItem, heliosDef);
            ShieldStateStore.RegisterStateForTesting(dummyItem, secondState);
            Assert(ShieldStateStore.TryGet(dummyItem, out var foundAfter) && ReferenceEquals(foundAfter, secondState),
                "Re-registered item must bind cleanly to fresh state after ResetAll");
            Assert(ShieldStateStore.AllTrackedStates.Count == 1, "Re-registered item must appear in AllTrackedStates");
        }

        private static void TestEventHubCachedDispatchAndUnsubscribeSafety()
        {
            using var hubScope = PreserveEventHubScope();

            int countA = 0;
            int countB = 0;
            Action<float>? handlerA = null;
            Action<float>? handlerB = null;

            handlerA = dt =>
            {
                countA++;
                // Unsubscribe mid-dispatch to prove immutable snapshot iteration never throws or skips siblings
                ShieldEventHub.OnServerTick -= handlerA;
            };
            handlerB = dt => { countB++; };

            ShieldEventHub.OnServerTick += handlerA;
            ShieldEventHub.OnServerTick += handlerB;

            ShieldEventHub.RaiseServerTick(0f);
            Assert(countA == 1 && countB == 1, $"First raise expected (1,1), got ({countA},{countB})");

            ShieldEventHub.RaiseServerTick(0f);
            Assert(countA == 1 && countB == 2, $"Second raise expected (1,2) after self-unsubscribe, got ({countA},{countB})");

            ShieldEventHub.OnServerTick -= handlerA;
            ShieldEventHub.OnServerTick -= handlerB;

            ShieldEventHub.RaiseServerTick(0f);
            Assert(countA == 1 && countB == 2, $"After full unsubscribe expected (1,2), got ({countA},{countB})");
        }

        private static void TestRequiresReliableStateSync()
        {
            // Identical discrete state (only continuous HP / power / cap changed) -> Unreliable (false)
            Assert(!ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0001,
                prevRechargeQuant: 100, curRechargeQuant: 100,
                prevAngleQuant: 64, curAngleQuant: 64,
                ShieldCategory.Submarine360), "Continuous HP/power delta must stay Unreliable");

            // Any flag bit flip (Enable, Focus, Phase, Overcharge, Silent, Collapse, EMP, Aim, NoPower) -> Reliable (true)
            Assert(ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0101,
                prevRechargeQuant: 100, curRechargeQuant: 100,
                prevAngleQuant: 64, curAngleQuant: 64,
                ShieldCategory.Submarine360), "FocusMode flag delta must be Reliable");

            Assert(ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0201,
                prevRechargeQuant: 100, curRechargeQuant: 100,
                prevAngleQuant: 64, curAngleQuant: 64,
                ShieldCategory.PersonalDirectional), "IsAimProjecting bit 9 delta must be Reliable");

            // Recharge rate slider delta -> Reliable (true)
            Assert(ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0001,
                prevRechargeQuant: 100, curRechargeQuant: 60,
                prevAngleQuant: 64, curAngleQuant: 64,
                ShieldCategory.Submarine360), "Recharge rate change must be Reliable");

            // DeployableDome AngleQuant carries adjustable DomeRadiusPx -> Reliable (true)
            Assert(ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0001,
                prevRechargeQuant: 100, curRechargeQuant: 100,
                prevAngleQuant: 113, curAngleQuant: 180,
                ShieldCategory.DeployableDome), "Sanctuary Dome radius change must be Reliable");

            // Continuous steering/aiming AngleQuant on directional/360 shields -> Unreliable (false)
            Assert(!ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0001,
                prevRechargeQuant: 100, curRechargeQuant: 100,
                prevAngleQuant: 10, curAngleQuant: 45,
                ShieldCategory.SubmarineDirectional), "Directional steering angle stays Unreliable");

            Assert(!ShieldStateStore.RequiresReliableStateSync(
                prevFlags: 0x0001, curFlags: 0x0001,
                prevRechargeQuant: 100, curRechargeQuant: 100,
                prevAngleQuant: 10, curAngleQuant: 45,
                ShieldCategory.PersonalDirectional), "Personal cursor aim angle stays Unreliable");
        }

        private static void TestNativePluginLifecycleIdempotent()
        {
            Type pluginType = typeof(AegisShieldsMod);
            Assert(pluginType.IsPublic && !pluginType.IsAbstract, "AegisShieldsMod must be public and non-abstract");
            Assert(typeof(IBarotraumaPlugin).IsAssignableFrom(pluginType), "AegisShieldsMod must implement IBarotraumaPlugin");
            Assert(typeof(IDisposable).IsAssignableFrom(pluginType), "AegisShieldsMod must implement IDisposable");

            // Confirm zero legacy LuaCs interfaces remain on the root plugin type
            Type[] ifaces = pluginType.GetInterfaces();
            for (int i = 0; i < ifaces.Length; i++)
            {
                string fullName = ifaces[i].FullName ?? string.Empty;
                Assert(!fullName.Contains("LuaCs", StringComparison.OrdinalIgnoreCase) &&
                       !fullName.Contains("IAssemblyPlugin", StringComparison.OrdinalIgnoreCase),
                    $"Legacy LuaCs interface found on AegisShieldsMod: {fullName}");
            }

            ConstructorInfo? ctor = pluginType.GetConstructor(Type.EmptyTypes);
            Assert(ctor != null && ctor.IsPublic, "AegisShieldsMod must expose a public parameterless constructor");

            // Instantiating must never throw or mutate live state before Init()
            var candidate = new AegisShieldsMod();
            Assert(candidate.LoadedModules.Count == 0, "Fresh AegisShieldsMod must have 0 loaded modules before Init()");

            // If running live in-game, never tear down the active plugin instance
            if (AegisShieldsMod.Instance != null)
            {
                Assert(AegisServices.IsInitialized, "Live in-game plugin must have AegisServices initialized");
                Assert(AegisShieldsMod.HarmonyInstance != null, "Live in-game plugin must hold a Harmony instance");
                return;
            }

            // Headless unit-test path: preserve XML-merged definitions & tables across Dispose() verification
            using var defsScope = PreserveDefinitionsScope();
            using var stateScope = PreserveStateStoreScope();
            using var hubScope = PreserveEventHubScope();
            using var ctrlScope = PreserveControlDispatcherScope();

            AegisServices.Init();
            Assert(AegisServices.IsInitialized, "AegisServices.Init() must mark IsInitialized=true even outside PluginLoader");
            ShieldDefinitions.RegisterNativeSettings(null);
            candidate.OnContentLoaded();
            candidate.Dispose();
            candidate.Dispose();
            Assert(!AegisServices.IsInitialized, "Dispose() must reset AegisServices");
            Assert(AegisShieldsMod.Instance == null, "Dispose() must clear AegisShieldsMod.Instance");
            Assert(AegisShieldsMod.HarmonyInstance == null, "Dispose() must clear AegisShieldsMod.HarmonyInstance");
        }

        private static void TestNativeSettingsSchemaAndClamp()
        {
            IReadOnlyList<ISetting> settings = ShieldDefinitions.CreateNativeSettings();
            Assert(settings.Count == 19, $"Expected exactly 19 native settings, got {settings.Count}");

            var byId = new Dictionary<string, ISetting>(StringComparer.Ordinal);
            for (int i = 0; i < settings.Count; i++)
            {
                ISetting s = settings[i];
                Assert(s.ShowInUI, $"Setting '{s.Identifier}' must set ShowInUI=true (Barotrauma defaults to false)");
                byId[s.Identifier.Value] = s;
            }

            Assert(byId.Count == 19, "All 19 native setting identifiers must be unique");

            // Verify 4 ServerAuthority FloatSettings (slider mode, exact ranges, admin permission)
            (string id, float def, float min, float max, float step)[] serverFloatSpecs =
            {
                (ShieldDefinitions.SettingPersonalShieldHpScale, 1.0f, 0.25f, 3.0f, 0.05f),
                (ShieldDefinitions.SettingSubShieldHpScale, 1.0f, 0.25f, 3.0f, 0.05f),
                (ShieldDefinitions.SettingSubShieldPowerScale, 1.0f, 0.25f, 3.0f, 0.05f),
                (ShieldDefinitions.SettingEmpDamageMultiplier, 3.5f, 1.0f, 8.0f, 0.25f)
            };

            foreach (var spec in serverFloatSpecs)
            {
                Assert(byId.TryGetValue(spec.id, out var raw) && raw is FloatSetting, $"Missing FloatSetting '{spec.id}'");
                var f = (FloatSetting)byId[spec.id];
                Assert(f.UseSlider, $"{spec.id} must enable UseSlider=true");
                AssertNear(f.DefaultValue, spec.def, 1e-4f, $"{spec.id} default");
                AssertNear(f.Range.X, spec.min, 1e-4f, $"{spec.id} min");
                AssertNear(f.Range.Y, spec.max, 1e-4f, $"{spec.id} max");
                AssertNear(f.StepValue, spec.step, 1e-4f, $"{spec.id} step");
                Assert(f.SyncMode == SettingSyncMode.ServerAuthority, $"{spec.id} must be ServerAuthority");
                Assert(f.IsAllowedToSet != null && f.IsAllowedToSet(f, null), $"{spec.id} must allow local/server null client");
                Assert(f.LabelFunc != null && f.LabelFunc(1.5f).Contains("1.50", StringComparison.Ordinal), $"{spec.id} LabelFunc formats multiplier");
            }

            // Verify 3 ClientPermissiveDesync FloatSettings (accessibility & audio sliders)
            (string id, float def, float min, float max, float step)[] clientFloatSpecs =
            {
                (ShieldDefinitions.SettingShieldVfxOpacity, 1.0f, 0.3f, 1.5f, 0.05f),
                (ShieldDefinitions.SettingScreenBreakFlashIntensity, 1.0f, 0.0f, 1.0f, 0.05f),
                (ShieldDefinitions.SettingShieldAudioVolume, 1.0f, 0.0f, 1.5f, 0.05f)
            };

            foreach (var spec in clientFloatSpecs)
            {
                Assert(byId.TryGetValue(spec.id, out var raw) && raw is FloatSetting, $"Missing client FloatSetting '{spec.id}'");
                var f = (FloatSetting)byId[spec.id];
                Assert(f.UseSlider, $"{spec.id} must enable UseSlider=true");
                AssertNear(f.DefaultValue, spec.def, 1e-4f, $"{spec.id} default");
                AssertNear(f.Range.X, spec.min, 1e-4f, $"{spec.id} min");
                AssertNear(f.Range.Y, spec.max, 1e-4f, $"{spec.id} max");
                AssertNear(f.StepValue, spec.step, 1e-4f, $"{spec.id} step");
                Assert(f.SyncMode == SettingSyncMode.ClientPermissiveDesync, $"{spec.id} must be ClientPermissiveDesync");
            }

            // Verify 2 IntSettings
            (string id, int def, int min, int max, int step)[] intSpecs =
            {
                (ShieldDefinitions.SettingOuterEnvelopePaddingPx, 50, 20, 200, 10),
                (ShieldDefinitions.SettingCrushDepthBufferMeters, 500, 0, 1500, 50)
            };

            foreach (var spec in intSpecs)
            {
                Assert(byId.TryGetValue(spec.id, out var raw) && raw is IntSetting, $"Missing IntSetting '{spec.id}'");
                var iv = (IntSetting)byId[spec.id];
                Assert(iv.DefaultValue == spec.def, $"{spec.id} default expected {spec.def}, got {iv.DefaultValue}");
                Assert(iv.Range.X == spec.min && iv.Range.Y == spec.max, $"{spec.id} range expected [{spec.min},{spec.max}], got [{iv.Range.X},{iv.Range.Y}]");
                Assert(iv.StepValue == spec.step, $"{spec.id} step expected {spec.step}, got {iv.StepValue}");
                Assert(iv.SyncMode == SettingSyncMode.ServerAuthority, $"{spec.id} must be ServerAuthority");
                Assert(iv.IsAllowedToSet != null && iv.IsAllowedToSet(iv, null), $"{spec.id} must allow local/server null client");
            }

            // Verify 6 BooleanSettings (1 ServerAuthority + 5 ClientPermissiveDesync)
            Assert(byId[ShieldDefinitions.SettingAllowDouble360Stacking] is BooleanSetting dbl &&
                   !dbl.DefaultValue &&
                   dbl.SyncMode == SettingSyncMode.ServerAuthority &&
                   dbl.IsAllowedToSet != null &&
                   dbl.IsAllowedToSet(dbl, null),
                "AllowDouble360Stacking schema mismatch");

            Assert(byId[ShieldDefinitions.SettingShowSonarOverlay] is BooleanSetting sonar &&
                   sonar.DefaultValue &&
                   sonar.SyncMode == SettingSyncMode.ClientPermissiveDesync,
                "ShowSonarOverlay must default true with ClientPermissiveDesync");

            Assert(byId[ShieldDefinitions.SettingEnableAmbientHum] is BooleanSetting hum &&
                   hum.DefaultValue &&
                   hum.SyncMode == SettingSyncMode.ClientPermissiveDesync,
                "EnableAmbientHum must default true with ClientPermissiveDesync");

            Assert(byId[ShieldDefinitions.SettingColorblindSafeMode] is BooleanSetting cb &&
                   !cb.DefaultValue &&
                   cb.SyncMode == SettingSyncMode.ClientPermissiveDesync,
                "ColorblindSafeMode must default false with ClientPermissiveDesync");

            Assert(byId[ShieldDefinitions.SettingShowNumericReadouts] is BooleanSetting numReadouts &&
                   !numReadouts.DefaultValue &&
                   numReadouts.SyncMode == SettingSyncMode.ClientPermissiveDesync,
                "ShowNumericReadouts must default false with ClientPermissiveDesync");

            Assert(byId[ShieldDefinitions.SettingShowOverheadShieldBars] is BooleanSetting overheadBars &&
                   !overheadBars.DefaultValue &&
                   overheadBars.SyncMode == SettingSyncMode.ClientPermissiveDesync,
                "ShowOverheadShieldBars must default false with ClientPermissiveDesync");

            // Verify 4 client-local NoSync personal/turret HUD mode & rebindable keybind settings
            var hudModeSetting = byId[ShieldDefinitions.SettingPersonalShieldHudMode] as AegisCycleStringSetting;
            Assert(hudModeSetting != null &&
                   hudModeSetting.DefaultValue == PersonalShieldHudModeUtil.ValueDockedCompact &&
                   hudModeSetting.CurrentMode == PersonalShieldHudMode.DockedCompact &&
                   hudModeSetting.SyncMode == SettingSyncMode.NoSync,
                "PersonalShieldHudMode must be AegisCycleStringSetting defaulting to DockedCompact with NoSync");

            var toggleKeySetting = byId[ShieldDefinitions.SettingPersonalShieldToggleKey] as AegisKeyBindSetting;
            Assert(toggleKeySetting != null &&
                   toggleKeySetting.DefaultValue == "F" &&
                   toggleKeySetting.GetDisplayLabel() == "F" &&
                   !toggleKeySetting.IsUnbound &&
                   toggleKeySetting.SyncMode == SettingSyncMode.NoSync,
                "PersonalShieldToggleKey must be AegisKeyBindSetting defaulting to F with NoSync");

            var turretKeySetting = byId[ShieldDefinitions.SettingTurretShieldToggleKey] as AegisKeyBindSetting;
            Assert(turretKeySetting != null &&
                   turretKeySetting.DefaultValue == "F" &&
                   turretKeySetting.GetDisplayLabel() == "F" &&
                   !turretKeySetting.IsUnbound &&
                   turretKeySetting.SyncMode == SettingSyncMode.NoSync,
                "TurretShieldToggleKey must be AegisKeyBindSetting defaulting to F with NoSync");

            var dischargeKeySetting = byId[ShieldDefinitions.SettingVanguardDischargeKey] as AegisKeyBindSetting;
            Assert(dischargeKeySetting != null &&
                   dischargeKeySetting.DefaultValue == "K" &&
                   dischargeKeySetting.GetDisplayLabel() == "K" &&
                   !dischargeKeySetting.IsUnbound &&
                   dischargeKeySetting.SyncMode == SettingSyncMode.NoSync,
                "VanguardDischargeKey must be AegisKeyBindSetting defaulting to K with NoSync");

            Assert(toggleKeySetting!.IsMutuallyExclusiveWith(turretKeySetting) &&
                   turretKeySetting!.IsMutuallyExclusiveWith(toggleKeySetting) &&
                   !toggleKeySetting.IsMutuallyExclusiveWith(dischargeKeySetting) &&
                   !turretKeySetting.IsMutuallyExclusiveWith(dischargeKeySetting),
                "PersonalShieldToggleKey and TurretShieldToggleKey must be mutually exclusive with each other, but not with VanguardDischargeKey");

            // Fresh ShieldModSettings defaults keep Barotrauma diegetic UI flags off and Option 3/4B defaults active
            var freshDefaults = new ShieldModSettings();
            Assert(!freshDefaults.ShowNumericReadouts && !freshDefaults.ShowOverheadShieldBars,
                "Fresh ShieldModSettings must default ShowNumericReadouts and ShowOverheadShieldBars to false");
            Assert(freshDefaults.PersonalShieldHudMode == PersonalShieldHudMode.DockedCompact &&
                   freshDefaults.PersonalShieldToggleKey == "F" &&
                   freshDefaults.TurretShieldToggleKey == "F" &&
                   freshDefaults.VanguardDischargeKey == "K",
                "Fresh ShieldModSettings must default PersonalShieldHudMode=DockedCompact, ToggleKey=F, TurretKey=F, DischargeKey=K");

            TestPersonalHudModeAndKeyBindSettings(hudModeSetting!, toggleKeySetting!, turretKeySetting!, dischargeKeySetting!);
            TestPersonalShieldInputPolicyAndCrushConfirm();

            // Non-finite + out-of-range sanitization (guards Barotrauma FloatSetting/IntSetting lack of clamping on Load/ReadMessage)
            var nonFinite = ShieldDefinitions.BuildSanitizedSettings(
                float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.NaN,
                outerPaddingPx: -999, crushDepthBufferMeters: 999999,
                allowDouble360: true, showSonarOverlay: false,
                shieldVfxOpacity: float.NaN, screenBreakFlashIntensity: float.PositiveInfinity,
                shieldAudioVolume: float.NegativeInfinity, enableAmbientHum: false, colorblindSafeMode: true,
                showNumericReadouts: true, showOverheadShieldBars: true);
            AssertNear(nonFinite.PersonalShieldHpScale, 1.0f, 1e-4f, "NaN PersonalShieldHpScale fallback");
            AssertNear(nonFinite.SubShieldHpScale, 1.0f, 1e-4f, "+Inf SubShieldHpScale fallback");
            AssertNear(nonFinite.SubShieldPowerScale, 1.0f, 1e-4f, "-Inf SubShieldPowerScale fallback");
            AssertNear(nonFinite.EmpDamageMultiplier, 3.5f, 1e-4f, "NaN EmpDamageMultiplier fallback");
            AssertNear(nonFinite.OuterEnvelopePaddingPx, 20f, 1e-4f, "Low OuterEnvelopePaddingPx clamps to 20");
            AssertNear(nonFinite.CrushDepthBufferMeters, 1500f, 1e-4f, "High CrushDepthBufferMeters clamps to 1500");
            Assert(nonFinite.AllowDouble360Stacking && !nonFinite.ShowSonarOverlay, "Bool values preserved");
            AssertNear(nonFinite.ShieldVfxOpacity, 1.0f, 1e-4f, "NaN ShieldVfxOpacity fallback");
            AssertNear(nonFinite.ScreenBreakFlashIntensity, 1.0f, 1e-4f, "+Inf ScreenBreakFlashIntensity fallback");
            AssertNear(nonFinite.ShieldAudioVolume, 1.0f, 1e-4f, "-Inf ShieldAudioVolume fallback");
            Assert(!nonFinite.EnableAmbientHum && nonFinite.ColorblindSafeMode, "Client bool accessibility values preserved");
            Assert(nonFinite.ShowNumericReadouts && nonFinite.ShowOverheadShieldBars, "15-arg UI authenticity bool flags preserved");

            var clampedHigh = ShieldDefinitions.BuildSanitizedSettings(
                12.0f, 0.01f, 99.0f, 0.1f,
                outerPaddingPx: 800, crushDepthBufferMeters: -25,
                allowDouble360: false, showSonarOverlay: true,
                shieldVfxOpacity: 0.05f, screenBreakFlashIntensity: 5.0f,
                shieldAudioVolume: 9.0f, enableAmbientHum: true, colorblindSafeMode: false);
            AssertNear(clampedHigh.PersonalShieldHpScale, 3.0f, 1e-4f, "High PersonalShieldHpScale clamps to 3.0");
            AssertNear(clampedHigh.SubShieldHpScale, 0.25f, 1e-4f, "Low SubShieldHpScale clamps to 0.25");
            AssertNear(clampedHigh.SubShieldPowerScale, 3.0f, 1e-4f, "High SubShieldPowerScale clamps to 3.0");
            AssertNear(clampedHigh.EmpDamageMultiplier, 1.0f, 1e-4f, "Low EmpDamageMultiplier clamps to 1.0");
            AssertNear(clampedHigh.OuterEnvelopePaddingPx, 200f, 1e-4f, "High OuterEnvelopePaddingPx clamps to 200");
            AssertNear(clampedHigh.CrushDepthBufferMeters, 0f, 1e-4f, "Negative CrushDepthBufferMeters clamps to 0");
            AssertNear(clampedHigh.ShieldVfxOpacity, 0.3f, 1e-4f, "Low ShieldVfxOpacity clamps to 0.3");
            AssertNear(clampedHigh.ScreenBreakFlashIntensity, 1.0f, 1e-4f, "High ScreenBreakFlashIntensity clamps to 1.0");
            AssertNear(clampedHigh.ShieldAudioVolume, 1.5f, 1e-4f, "High ShieldAudioVolume clamps to 1.5");
            Assert(!clampedHigh.ShowNumericReadouts && !clampedHigh.ShowOverheadShieldBars,
                "Backward-compatible 13-arg BuildSanitizedSettings defaults UI authenticity flags to false");
        }

        private static void TestPersonalHudModeAndKeyBindSettings(
            AegisCycleStringSetting hudModeSetting,
            AegisKeyBindSetting toggleKeySetting,
            AegisKeyBindSetting turretKeySetting,
            AegisKeyBindSetting dischargeKeySetting)
        {
            // 1. PersonalShieldHudModeUtil parsing, cycling, and serialization
            Assert(PersonalShieldHudModeUtil.Parse(null) == PersonalShieldHudMode.DockedCompact, "Null HUD mode defaults DockedCompact");
            Assert(PersonalShieldHudModeUtil.Parse("garbage") == PersonalShieldHudMode.DockedCompact, "Unknown HUD mode defaults DockedCompact");
            Assert(PersonalShieldHudModeUtil.Parse("autohidenominal") == PersonalShieldHudMode.AutoHideNominal, "Case-insensitive AutoHideNominal");
            Assert(PersonalShieldHudModeUtil.Parse("  HIDDEN ") == PersonalShieldHudMode.Hidden, "Trimmed case-insensitive Hidden");
            Assert(PersonalShieldHudModeUtil.Next(PersonalShieldHudMode.DockedCompact) == PersonalShieldHudMode.AutoHideNominal, "Cycle DockedCompact -> AutoHideNominal");
            Assert(PersonalShieldHudModeUtil.Next(PersonalShieldHudMode.AutoHideNominal) == PersonalShieldHudMode.Hidden, "Cycle AutoHideNominal -> Hidden");
            Assert(PersonalShieldHudModeUtil.Next(PersonalShieldHudMode.Hidden) == PersonalShieldHudMode.DockedCompact, "Cycle Hidden -> DockedCompact");

            var modeEl = new XElement("Setting");
            hudModeSetting.Load(new XElement("Setting", new XAttribute("value", "AutoHideNominal")));
            Assert(hudModeSetting.CurrentMode == PersonalShieldHudMode.AutoHideNominal, "CycleSetting Load AutoHideNominal");
            hudModeSetting.Save(modeEl);
            Assert(modeEl.Attribute("value")?.Value == "AutoHideNominal", "CycleSetting Save AutoHideNominal");
            hudModeSetting.Load(new XElement("Setting", new XAttribute("value", "NotAMode")));
            Assert(hudModeSetting.CurrentMode == PersonalShieldHudMode.DockedCompact, "CycleSetting invalid XML falls back DockedCompact");

            var modeWrite = new WriteOnlyMessage();
            hudModeSetting.Load(new XElement("Setting", new XAttribute("value", "Hidden")));
            hudModeSetting.WriteMessage(modeWrite);
            var modeRead = new ReadOnlyMessage(modeWrite.Buffer, isCompressed: false, 0, modeWrite.LengthBytes, sender: null);
            hudModeSetting.ResetToDefault();
            Assert(hudModeSetting.CurrentMode == PersonalShieldHudMode.DockedCompact, "CycleSetting ResetToDefault restores DockedCompact");
            hudModeSetting.ReadMessage(modeRead);
            Assert(hudModeSetting.CurrentMode == PersonalShieldHudMode.Hidden, "CycleSetting WriteMessage/ReadMessage round-trip");

            // 2. AegisKeyBindSetting parsing, normalization (incl. Mouse3/Mouse4/Mouse5), formatting, XML & network round-trip
            Assert(AegisKeyBindSetting.NormalizeValue("f") == "F", "Normalize lowercase f -> F");
            Assert(AegisKeyBindSetting.NormalizeValue("  k ") == "K", "Normalize trimmed k -> K");
            Assert(AegisKeyBindSetting.NormalizeValue("MiddleMouse") == "Mouse3", "Normalize MiddleMouse -> Mouse3");
            Assert(AegisKeyBindSetting.NormalizeValue("MMB") == "Mouse3", "Normalize MMB -> Mouse3");
            Assert(AegisKeyBindSetting.NormalizeValue("MouseButton3") == "Mouse3", "Normalize MouseButton3 -> Mouse3");
            Assert(AegisKeyBindSetting.NormalizeValue("XButton1") == "Mouse4", "Normalize XButton1 -> Mouse4");
            Assert(AegisKeyBindSetting.NormalizeValue("MouseButton5") == "Mouse5", "Normalize MouseButton5 -> Mouse5");
            Assert(AegisKeyBindSetting.NormalizeValue("1") == "D1", "Normalize 1 -> D1");
            Assert(AegisKeyBindSetting.NormalizeValue("Escape") == AegisKeyBindSetting.UnboundValue, "Escape rejected to None");
            Assert(AegisKeyBindSetting.NormalizeValue("") == AegisKeyBindSetting.UnboundValue, "Empty rejected to None");
            Assert(AegisKeyBindSetting.NormalizeValue("InvalidKeyToken") == AegisKeyBindSetting.UnboundValue, "Unknown token rejected to None");

            Assert(AegisKeyBindSetting.FormatDisplayLabel("F") == "F", "Display F");
            Assert(AegisKeyBindSetting.FormatDisplayLabel("D1") == "1", "Display D1 -> 1");
            Assert(AegisKeyBindSetting.FormatDisplayLabel("MiddleMouse") == "Mouse3", "Display MiddleMouse -> Mouse3");
            Assert(AegisKeyBindSetting.FormatDisplayLabel("XButton1") == "Mouse4", "Display XButton1 -> Mouse4");
            Assert(AegisKeyBindSetting.FormatDisplayLabel("OemTilde") == "~", "Display OemTilde -> ~");
            Assert(AegisKeyBindSetting.FormatDisplayLabel("None") == string.Empty, "Display None -> empty");

            Assert(AegisKeyBindSetting.TryParseBinding("F", out int vkF, out int mbF) && vkF == 'F' && mbF == 0, "Shared parse F");
            Assert(AegisKeyBindSetting.TryParseBinding("Mouse3", out int vkM3, out int mb3) && vkM3 == 0 && mb3 == AegisKeyBindSetting.MouseButton3, "Shared parse Mouse3");
            Assert(AegisKeyBindSetting.TryParseBinding("MMB", out int vkMmb, out int mbMmb) && vkMmb == 0 && mbMmb == AegisKeyBindSetting.MouseButton3, "Shared parse MMB -> Mouse3");
            Assert(AegisKeyBindSetting.TryParseBinding("Mouse4", out int vkM4, out int mb4) && vkM4 == 0 && mb4 == AegisKeyBindSetting.MouseButton4, "Shared parse Mouse4");
            Assert(AegisKeyBindSetting.TryParseBinding("XButton2", out int vkM5, out int mb5) && vkM5 == 0 && mb5 == AegisKeyBindSetting.MouseButton5, "Shared parse XButton2 -> Mouse5");
            Assert(!AegisKeyBindSetting.TryParseBinding("None", out int _, out int _), "Shared parse None returns false");
            Assert(!AegisKeyBindSetting.TryParseBinding("Escape", out int _, out int _), "Shared parse Escape returns false");
#if CLIENT
            Assert(AegisKeyBindSetting.TryParseBinding("F", out Microsoft.Xna.Framework.Input.Keys kF, out int cmbF) &&
                   kF == Microsoft.Xna.Framework.Input.Keys.F && cmbF == 0, "Client parse Keys.F");
            Assert(AegisKeyBindSetting.TryParseBinding("MiddleMouse", out Microsoft.Xna.Framework.Input.Keys kM3, out int cmb3) &&
                   kM3 == Microsoft.Xna.Framework.Input.Keys.None && cmb3 == AegisKeyBindSetting.MouseButton3, "Client parse MiddleMouse -> Mouse3");
            Assert(AegisKeyBindSetting.TryParseBinding("Mouse5", out Microsoft.Xna.Framework.Input.Keys kM5, out int cmb5) &&
                   kM5 == Microsoft.Xna.Framework.Input.Keys.None && cmb5 == AegisKeyBindSetting.MouseButton5, "Client parse Mouse5");
            Assert(!AegisKeyBindSetting.TryParseBinding("None", out Microsoft.Xna.Framework.Input.Keys _, out int _), "Client parse None returns false");
#endif

            var keyEl = new XElement("Setting");
            toggleKeySetting.Load(new XElement("Setting", new XAttribute("value", "XButton1")));
            Assert(toggleKeySetting.Value == "Mouse4" && toggleKeySetting.GetDisplayLabel() == "Mouse4" && !toggleKeySetting.IsUnbound,
                "KeyBindSetting Load normalizes XButton1 -> Mouse4");
            toggleKeySetting.Save(keyEl);
            Assert(keyEl.Attribute("value")?.Value == "Mouse4", "KeyBindSetting Save writes Mouse4");

            var turretKeyEl = new XElement("Setting");
            turretKeySetting.Load(new XElement("Setting", new XAttribute("value", "MiddleMouse")));
            Assert(turretKeySetting.Value == "Mouse3" && turretKeySetting.GetDisplayLabel() == "Mouse3" && !turretKeySetting.IsUnbound,
                "TurretShieldToggleKey Load normalizes MiddleMouse -> Mouse3");
            turretKeySetting.Save(turretKeyEl);
            Assert(turretKeyEl.Attribute("value")?.Value == "Mouse3", "TurretShieldToggleKey Save writes Mouse3");

            turretKeySetting.Load(new XElement("Setting", new XAttribute("value", "None")));
            Assert(turretKeySetting.IsUnbound && turretKeySetting.GetDisplayLabel() == string.Empty,
                "TurretShieldToggleKey None marks IsUnbound and empty display label");

            toggleKeySetting.Load(new XElement("Setting", new XAttribute("value", "None")));
            Assert(toggleKeySetting.IsUnbound && toggleKeySetting.GetDisplayLabel() == string.Empty,
                "KeyBindSetting None marks IsUnbound and empty display label");

            var keyWrite = new WriteOnlyMessage();
            toggleKeySetting.Load(new XElement("Setting", new XAttribute("value", "Mouse5")));
            toggleKeySetting.WriteMessage(keyWrite);
            var keyRead = new ReadOnlyMessage(keyWrite.Buffer, isCompressed: false, 0, keyWrite.LengthBytes, sender: null);
            toggleKeySetting.ResetToDefault();
            Assert(toggleKeySetting.Value == "F", "KeyBindSetting ResetToDefault restores F");
            toggleKeySetting.ReadMessage(keyRead);
            Assert(toggleKeySetting.Value == "Mouse5", "KeyBindSetting WriteMessage/ReadMessage round-trip");
            Assert(!AegisKeyBindSetting.IsAnyCapturing && !AegisKeyBindSetting.CancelActiveCapture(),
                "No active capture in headless test");

            // 3. Conflict-detection matrix (mutually exclusive Personal/Turret allowed; Vanguard & vanilla collisions flagged)
            var vanillaSample = new (string ActionName, string CanonicalBinding)[]
            {
                ("Use", "E"),
                ("Command", "Mouse3"),
                ("Ragdoll", "Space")
            };

            var siblingsDefaultF = new (string Identifier, string DisplayName, string Binding, bool MutuallyExclusive)[]
            {
                (ShieldDefinitions.SettingTurretShieldToggleKey, "Toggle Turret Shield Key", "F", true),
                (ShieldDefinitions.SettingVanguardDischargeKey, "Vanguard Phase Discharge Key", "K", false)
            };
            Assert(AegisKeyBindSetting.EvaluateConflicts("F", ShieldDefinitions.SettingPersonalShieldToggleKey, siblingsDefaultF, vanillaSample).Count == 0,
                "PersonalShieldToggleKey=F sharing F with mutually-exclusive TurretShieldToggleKey=F must report 0 conflicts");

            var personalVsVanguard = AegisKeyBindSetting.EvaluateConflicts("K", ShieldDefinitions.SettingPersonalShieldToggleKey, siblingsDefaultF, vanillaSample);
            Assert(personalVsVanguard.Count == 1 && !personalVsVanguard[0].IsVanilla && personalVsVanguard[0].ConflictingName.Contains("Vanguard"),
                "PersonalShieldToggleKey colliding with VanguardDischargeKey must flag sibling conflict");

            var turretSiblings = new (string Identifier, string DisplayName, string Binding, bool MutuallyExclusive)[]
            {
                (ShieldDefinitions.SettingPersonalShieldToggleKey, "Toggle Personal Shield Key", "F", true),
                (ShieldDefinitions.SettingVanguardDischargeKey, "Vanguard Phase Discharge Key", "K", false)
            };
            var turretVsVanguard = AegisKeyBindSetting.EvaluateConflicts("K", ShieldDefinitions.SettingTurretShieldToggleKey, turretSiblings, vanillaSample);
            Assert(turretVsVanguard.Count == 1 && !turretVsVanguard[0].IsVanilla,
                "TurretShieldToggleKey colliding with VanguardDischargeKey must flag sibling conflict");

            var vanillaKeyConflict = AegisKeyBindSetting.EvaluateConflicts("E", ShieldDefinitions.SettingPersonalShieldToggleKey, siblingsDefaultF, vanillaSample);
            Assert(vanillaKeyConflict.Count == 1 && vanillaKeyConflict[0].IsVanilla && vanillaKeyConflict[0].ConflictingName == "Use",
                "Binding to vanilla E (Use) must flag vanilla conflict");

            var vanillaMouse3Conflict = AegisKeyBindSetting.EvaluateConflicts("MiddleMouse", ShieldDefinitions.SettingTurretShieldToggleKey, turretSiblings, vanillaSample);
            Assert(vanillaMouse3Conflict.Count == 1 && vanillaMouse3Conflict[0].IsVanilla && vanillaMouse3Conflict[0].ConflictingName == "Command",
                "Binding to MiddleMouse (Mouse3) must flag vanilla Command conflict");

            Assert(AegisKeyBindSetting.EvaluateConflicts("None", ShieldDefinitions.SettingPersonalShieldToggleKey, siblingsDefaultF, vanillaSample).Count == 0,
                "Unbound key must never report conflicts");

            // 4. MP Client-local XML persistence preserving previously saved local ServerAuthority settings untouched
            IReadOnlyList<ISetting> freshSet = ShieldDefinitions.CreateNativeSettings();
            var freshById = new Dictionary<string, ISetting>(StringComparer.Ordinal);
            for (int i = 0; i < freshSet.Count; i++) { freshById[freshSet[i].Identifier.Value] = freshSet[i]; }

            // Simulate MP server pushing a live override onto ServerAuthority PersonalShieldHpScale (2.25f)
            // while local disk XML previously held the player's local SP value (1.5)
            ((FloatSetting)freshById[ShieldDefinitions.SettingPersonalShieldHpScale]).Value = 2.25f;
            ((BooleanSetting)freshById[ShieldDefinitions.SettingShowSonarOverlay]).Value = false;
            ((AegisKeyBindSetting)freshById[ShieldDefinitions.SettingPersonalShieldToggleKey]).Value = "Mouse4";
            ((AegisKeyBindSetting)freshById[ShieldDefinitions.SettingTurretShieldToggleKey]).Value = "Mouse3";
            ((AegisKeyBindSetting)freshById[ShieldDefinitions.SettingVanguardDischargeKey]).Value = "K"; // equals default -> omitted

            var existingDiskXml = new XElement("Settings",
                new XElement("Setting",
                    new XAttribute("identifier", ShieldDefinitions.SettingPersonalShieldHpScale),
                    new XAttribute("value", "1.5")),
                new XElement("Setting",
                    new XAttribute("identifier", ShieldDefinitions.SettingPersonalShieldToggleKey),
                    new XAttribute("value", "G")),
                new XElement("Setting",
                    new XAttribute("identifier", ShieldDefinitions.SettingVanguardDischargeKey),
                    new XAttribute("value", "J")));

            string tempXmlPath = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"aegis_mp_settings_test_{Guid.NewGuid():N}.xml");
            try
            {
                existingDiskXml.Save(tempXmlPath);
                bool persisted = AegisKeyBindSetting.TryPersistClientLocalSettings(
                    settingsService: null,
                    overrideFilePath: tempXmlPath,
                    overrideSettings: freshSet);
                Assert(persisted && System.IO.File.Exists(tempXmlPath),
                    "TryPersistClientLocalSettings must write merged settings XML cleanly");

                XElement reloadedDoc = XElement.Load(tempXmlPath);
                var reloadedEls = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
                foreach (XElement el in reloadedDoc.Elements("Setting"))
                {
                    string? id = el.Attribute("identifier")?.Value;
                    if (!string.IsNullOrWhiteSpace(id)) { reloadedEls[id] = el; }
                }

                Assert(reloadedEls.TryGetValue(ShieldDefinitions.SettingPersonalShieldHpScale, out var hpEl) &&
                       hpEl.Attribute("value")?.Value == "1.5",
                    "MP client-local save must preserve previously saved ServerAuthority disk value (1.5) instead of writing MP server override (2.25)");
                Assert(reloadedEls.TryGetValue(ShieldDefinitions.SettingPersonalShieldToggleKey, out var pKeyEl) &&
                       pKeyEl.Attribute("value")?.Value == "Mouse4",
                    "MP client-local save must persist updated PersonalShieldToggleKey=Mouse4");
                Assert(reloadedEls.TryGetValue(ShieldDefinitions.SettingTurretShieldToggleKey, out var tKeyEl) &&
                       tKeyEl.Attribute("value")?.Value == "Mouse3",
                    "MP client-local save must persist updated TurretShieldToggleKey=Mouse3");
                Assert(reloadedEls.ContainsKey(ShieldDefinitions.SettingShowSonarOverlay),
                    "MP client-local save must persist modified ClientPermissiveDesync ShowSonarOverlay=false");
                Assert(!reloadedEls.ContainsKey(ShieldDefinitions.SettingVanguardDischargeKey),
                    "MP client-local save must omit client-local settings reset back to DefaultValue");

                // Round-trip load back into clean setting instances (mirrors Barotrauma SettingsService.Load())
                IReadOnlyList<ISetting> loadedSet = ShieldDefinitions.CreateNativeSettings();
                var loadedById = new Dictionary<string, ISetting>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < loadedSet.Count; i++) { loadedById[loadedSet[i].Identifier.Value] = loadedSet[i]; }
                foreach (var kv in reloadedEls)
                {
                    if (loadedById.TryGetValue(kv.Key, out var targetSetting))
                    {
                        targetSetting.Load(kv.Value);
                    }
                }
                AssertNear(((FloatSetting)loadedById[ShieldDefinitions.SettingPersonalShieldHpScale]).Value, 1.5f, 1e-4f,
                    "Reloaded ServerAuthority setting retains preserved local value 1.5");
                Assert(((AegisKeyBindSetting)loadedById[ShieldDefinitions.SettingPersonalShieldToggleKey]).Value == "Mouse4",
                    "Reloaded PersonalShieldToggleKey == Mouse4");
                Assert(((AegisKeyBindSetting)loadedById[ShieldDefinitions.SettingTurretShieldToggleKey]).Value == "Mouse3",
                    "Reloaded TurretShieldToggleKey == Mouse3");
                Assert(((AegisKeyBindSetting)loadedById[ShieldDefinitions.SettingVanguardDischargeKey]).Value == "K",
                    "Reloaded omitted VanguardDischargeKey stays at default K");
                Assert(!((BooleanSetting)loadedById[ShieldDefinitions.SettingShowSonarOverlay]).Value,
                    "Reloaded ShowSonarOverlay == false");
            }
            finally
            {
                try { if (System.IO.File.Exists(tempXmlPath)) { System.IO.File.Delete(tempXmlPath); } } catch { }
            }

            // Restore test setting instances to defaults cleanly
            hudModeSetting.ResetToDefault();
            toggleKeySetting.ResetToDefault();
            turretKeySetting.ResetToDefault();
            dischargeKeySetting.ResetToDefault();
        }

        private static void TestPersonalShieldInputPolicyAndCrushConfirm()
        {
            // 1. Primary toggle target selection determinism
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(ReadOnlySpan<PersonalShieldInputPolicy.PersonalShieldTargetCandidate>.Empty) == 0,
                "Empty candidates -> 0");

            // Sole Bag Helios (ON or OFF) -> picks Helios
            var soleHeliosOff = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(10, ShieldCategory.Personal360, InvSlotType.Bag, isEnabled: false, isOperational: false, isInterferenceDisabled: false, interferencePriority: 1, isProsthetic: false)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(soleHeliosOff) == 10, "Sole disabled Helios selected to turn back ON");

            // OuterClothes Vanguard (ON, prio 2) + Bag Helios (ON, prio 1, interfered) -> picks Vanguard
            var vanguardAndHeliosActive = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(10, ShieldCategory.Personal360, InvSlotType.Bag, true, false, true, 1, false),
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(20, ShieldCategory.Personal360, InvSlotType.OuterClothes, true, true, false, 2, false)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(vanguardAndHeliosActive) == 20, "Active OuterClothes Vanguard beats interfered Bag Helios");

            // OuterClothes Vanguard OFF + Bag Helios ON (not interfered) -> picks active Helios
            var vanguardOffHeliosOn = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(10, ShieldCategory.Personal360, InvSlotType.Bag, true, true, false, 1, false),
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(20, ShieldCategory.Personal360, InvSlotType.OuterClothes, false, false, false, 2, false)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(vanguardOffHeliosOn) == 10, "When OuterClothes is OFF and Bag Helios is ON, primary key targets active Helios");

            // Both 360° OFF -> re-enables highest-priority OuterClothes (Vanguard)
            var both360Off = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(10, ShieldCategory.Personal360, InvSlotType.Bag, false, false, false, 1, false),
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(20, ShieldCategory.Personal360, InvSlotType.OuterClothes, false, false, false, 2, false)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(both360Off) == 20, "When both 360° are OFF, primary key prefers OuterClothes over Bag");

            // 360° takes precedence over held Buckler; held Buckler works as fallback when no 360° is worn
            var suitAndBuckler = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(30, ShieldCategory.PersonalDirectional, InvSlotType.LeftHand, true, true, false, 0, false),
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(40, ShieldCategory.Personal360, InvSlotType.OuterClothes, true, true, false, 2, false)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(suitAndBuckler) == 40, "360° suit takes precedence over held Buckler");

            var bucklerAndProsthetic = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(50, ShieldCategory.PersonalDirectional, InvSlotType.LeftHandProsthetic, true, true, false, 0, true),
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(30, ShieldCategory.PersonalDirectional, InvSlotType.LeftHand, true, true, false, 0, false)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(bucklerAndProsthetic) == 30, "Fallback targets held Buckler, never prosthetic");

            var prostheticOnly = new[]
            {
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(50, ShieldCategory.PersonalDirectional, InvSlotType.LeftHandProsthetic, true, true, false, 0, true),
                new PersonalShieldInputPolicy.PersonalShieldTargetCandidate(51, ShieldCategory.PersonalDirectional, InvSlotType.RightHandProsthetic, true, true, false, 0, true)
            };
            Assert(PersonalShieldInputPolicy.SelectPrimaryToggleTargetId(prostheticOnly) == 0, "Prosthetic arms are never targeted by primary toggle key");

            // 2. Universal emergency crush-depth confirmation rules (Vanguard 4000m, Combat Suit 5000m/6000m, Abyssal Suit 6300m/7000m)
            Assert(PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(4000f, true, true, true, 120f, 0f),
                "Vanguard 4000m emergency seal in flooded water requires confirm above 0m base");
            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(4000f, true, true, false, 2500f, 0f),
                "Vanguard in dry unpressurized hull does not require confirm");
            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(4000f, false, false, true, 2500f, 0f),
                "Turning Vanguard ON never requires confirm");

            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(6000f, true, true, true, 5000f, 5000f),
                "Combat Suit at 5000m hull limit does not require confirm");
            Assert(PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(6000f, true, true, true, 5001f, 5000f),
                "Combat Suit past 5000m hull limit requires confirm");
            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(6000f, true, false, true, 5500f, 5000f),
                "Collapsed Combat Suit does not require confirm");

            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(7000f, true, true, true, 6300f, 6300f),
                "Abyssal Suit at 6300m hull limit does not require confirm");
            Assert(PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(7000f, true, true, true, 6301f, 6300f),
                "Abyssal Suit past 6300m hull limit requires confirm");
            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(7000f, true, true, true, float.NaN, 6300f),
                "NaN depth safely returns false");
            Assert(!PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(0f, true, true, true, 6500f, 0f),
                "Non-emergency shield (Helios) never requires crush-depth confirm");

            // 3. Double-tap confirmation state machine (0.65 s window)
            ushort pendingId = 0;
            double pendingUntil = 0.0;
            Assert(PersonalShieldInputPolicy.EvaluateConfirmTap(100, requiresConfirm: false, now: 10.0, ref pendingId, ref pendingUntil),
                "No confirmation needed executes immediately");
            Assert(pendingId == 0, "Pending cleared when confirmation not required");

            Assert(!PersonalShieldInputPolicy.EvaluateConfirmTap(100, requiresConfirm: true, now: 10.0, ref pendingId, ref pendingUntil),
                "First tap arms confirm window and blocks immediate toggle");
            Assert(PersonalShieldInputPolicy.IsConfirmPending(100, 10.30, pendingId, pendingUntil), "Confirm pending within 0.65s");
            Assert(!PersonalShieldInputPolicy.IsConfirmPending(200, 10.30, pendingId, pendingUntil), "Confirm not pending for different item");
            Assert(PersonalShieldInputPolicy.EvaluateConfirmTap(100, requiresConfirm: true, now: 10.60, ref pendingId, ref pendingUntil),
                "Second tap within 0.65s confirms toggle");
            Assert(pendingId == 0 && !PersonalShieldInputPolicy.IsConfirmPending(100, 10.61, pendingId, pendingUntil),
                "Pending state cleared immediately after confirmation");

            // Expiry re-arms window instead of confirming
            Assert(!PersonalShieldInputPolicy.EvaluateConfirmTap(100, requiresConfirm: true, now: 20.0, ref pendingId, ref pendingUntil),
                "First tap at t=20 arms confirm window");
            Assert(!PersonalShieldInputPolicy.IsConfirmPending(100, 20.66, pendingId, pendingUntil), "Expired past 0.65s");
            Assert(!PersonalShieldInputPolicy.EvaluateConfirmTap(100, requiresConfirm: true, now: 20.70, ref pendingId, ref pendingUntil),
                "Tap after window expiry re-arms instead of confirming");
            Assert(PersonalShieldInputPolicy.IsConfirmPending(100, 21.0, pendingId, pendingUntil), "Re-armed window stays active");
        }

        private static void TestNativeNetPacketRoundTripAndBounds()
        {
            // Verify locked opcode enum values
            Assert((byte)AegisNetHeader.StateBatch == 0, "StateBatch == 0");
            Assert((byte)AegisNetHeader.Hit == 1, "Hit == 1");
            Assert((byte)AegisNetHeader.Break == 2, "Break == 2");
            Assert((byte)AegisNetHeader.Discharge == 3, "Discharge == 3");
            Assert((byte)AegisNetHeader.Control == 4, "Control == 4");
            Assert((byte)AegisNetHeader.RequestSync == 5, "RequestSync == 5");
            Assert((byte)AegisNetHeader.CyberArc == 6, "CyberArc == 6");

            // Verify byte capacitor encoding (255 = none, 0..100 = percent)
            Assert(AegisShieldStateRecord.EncodeCapacitorPct(-1f) == 255, "-1 -> 255");
            Assert(AegisShieldStateRecord.EncodeCapacitorPct(float.NaN) == 255, "NaN -> 255");
            Assert(AegisShieldStateRecord.EncodeCapacitorPct(0f) == 0, "0 -> 0");
            Assert(AegisShieldStateRecord.EncodeCapacitorPct(84.4f) == 84, "84.4 -> 84");
            Assert(AegisShieldStateRecord.EncodeCapacitorPct(150f) == 100, "150 -> 100");
            AssertNear(AegisShieldStateRecord.DecodeCapacitorPct(255), -1f, 1e-4f, "255 -> -1");
            AssertNear(AegisShieldStateRecord.DecodeCapacitorPct(84), 84f, 1e-4f, "84 -> 84");

            // Verify CreateSafe never leaves null Entries and enforces ArrayMaxSize=64 cap
            var emptyBatch = AegisStateBatchPacket.CreateSafe(null);
            Assert(emptyBatch.Entries != null && emptyBatch.Entries.Length == 0, "CreateSafe(null) returns non-null empty array");
            var oversizedBatch = AegisStateBatchPacket.CreateSafe(new AegisShieldStateRecord[96]);
            Assert(oversizedBatch.Entries.Length == AegisStateBatchPacket.MaxEntries, "CreateSafe caps oversized batch at 64");

            FieldInfo? entriesField = typeof(AegisStateBatchPacket).GetField(nameof(AegisStateBatchPacket.Entries));
            var netAttr = entriesField?.GetCustomAttribute<NetworkSerialize>();
            Assert(netAttr != null && netAttr.ArrayMaxSize == AegisStateBatchPacket.MaxEntries,
                "AegisStateBatchPacket.Entries must declare [NetworkSerialize(ArrayMaxSize = 64)]");

            // Real Barotrauma INetSerializableStruct wire round-trip for all 7 packet types
            try
            {
                ushort domeFlagsTeam2 = AegisShieldStateRecord.PackOwnerTeamFlags(0x0401, CharacterTeamType.Team2, hasExplicitOwnerTeam: true);
                var batchIn = AegisStateBatchPacket.CreateSafe(new[]
                {
                    new AegisShieldStateRecord
                    {
                        ItemId = 412,
                        Hp = 875.5f,
                        MaxHp = 1200f,
                        Flags = 0x0315,
                        AngleQuant = 128,
                        PhaseQuant = 200,
                        PowerKwQuant = 2200,
                        CapPctQuant = 84,
                        RechargePctQuant = 65,
                        MountCenterQuant = AegisShieldStateRecord.EncodeMountCenter(90f, true),
                        MountSweepQuant = AegisShieldStateRecord.EncodeMountSweep(180f, true),
                        LockoutTenths = AegisShieldStateRecord.EncodeLockoutTenths(8.42f),
                        EmpLockoutTenths = AegisShieldStateRecord.EncodeLockoutTenths(5.15f)
                    },
                    new AegisShieldStateRecord
                    {
                        ItemId = 999,
                        Hp = 150f,
                        MaxHp = 150f,
                        Flags = domeFlagsTeam2,
                        AngleQuant = 113,
                        PhaseQuant = 0,
                        PowerKwQuant = 0,
                        CapPctQuant = AegisShieldStateRecord.NoCapacitorByte,
                        RechargePctQuant = 100,
                        MountCenterQuant = 0,
                        MountSweepQuant = 0,
                        LockoutTenths = 0,
                        EmpLockoutTenths = 0
                    }
                });
                var batchOut = NetRoundTrip(batchIn);
                AegisShieldStateRecord[] outEntries = batchOut.Entries ?? Array.Empty<AegisShieldStateRecord>();
                Assert(outEntries.Length == 2, "StateBatch entry count round-trip");
                Assert(outEntries[0].ItemId == 412 && outEntries[0].Flags == 0x0315 && outEntries[0].CapPctQuant == 84,
                    "StateBatch[0] fields round-trip");
                Assert(outEntries[0].LockoutTenths == 85 && outEntries[0].EmpLockoutTenths == 52,
                    "StateBatch[0] LockoutTenths & EmpLockoutTenths round-trip");
                Assert(AegisShieldStateRecord.TryDecodeMountLimits(outEntries[0].MountCenterQuant, outEntries[0].MountSweepQuant, out float rtMc, out float rtMs),
                    "StateBatch[0] mount limits decode");
                AssertNear(rtMc, 90f, 0.01f, "StateBatch[0] MountCenter 90 deg");
                AssertNear(rtMs, 180f, 0.01f, "StateBatch[0] MountSweep 180 deg");
                AssertNear(outEntries[0].Hp, 875.5f, 0.01f, "StateBatch[0] Hp");
                Assert(outEntries[1].ItemId == 999 && outEntries[1].CapPctQuant == 255 && outEntries[1].AngleQuant == 113 &&
                       outEntries[1].MountCenterQuant == 0 && outEntries[1].MountSweepQuant == 0,
                    "StateBatch[1] fields round-trip");
                Assert(AegisShieldStateRecord.DecodeOwnerTeam(outEntries[1].Flags, out bool rtHasOwner) == CharacterTeamType.Team2 && rtHasOwner,
                    "StateBatch[1] packed OwnerTeam bits 12..13 round-trip as Team2");

                var hitOut = NetRoundTrip(new AegisHitPacket { ItemId = 77, RelX = -320, RelY = 145, IntensityQuant = 190, HitFlags = 0x57 });
                Assert(hitOut.ItemId == 77 && hitOut.RelX == -320 && hitOut.RelY == 145 && hitOut.IntensityQuant == 190 && hitOut.HitFlags == 0x57,
                    "AegisHitPacket round-trip");

                var breakOut = NetRoundTrip(new AegisBreakPacket
                {
                    ItemId = 88,
                    WorldX = 1234.5f,
                    WorldY = -567.25f,
                    BreakFlags = 0x05,
                    ShieldColor = new Color(126, 242, 255, 255)
                });
                Assert(breakOut.ItemId == 88 && breakOut.BreakFlags == 0x05 &&
                       breakOut.ShieldColor.R == 126 && breakOut.ShieldColor.G == 242 && breakOut.ShieldColor.B == 255,
                    "AegisBreakPacket round-trip");
                AssertNear(breakOut.WorldX, 1234.5f, 0.01f, "AegisBreakPacket WorldX");
                AssertNear(breakOut.WorldY, -567.25f, 0.01f, "AegisBreakPacket WorldY");

                var disOut = NetRoundTrip(new AegisDischargePacket
                {
                    ItemId = 99,
                    WorldX = -42.5f,
                    WorldY = 88.75f,
                    RadiusPx = 220f,
                    IntensityQuant = 210,
                    ShieldColor = new Color(255, 165, 255, 255)
                });
                Assert(disOut.ItemId == 99 && disOut.IntensityQuant == 210 &&
                       disOut.ShieldColor.R == 255 && disOut.ShieldColor.G == 165 && disOut.ShieldColor.B == 255,
                    "AegisDischargePacket round-trip");
                AssertNear(disOut.RadiusPx, 220f, 0.01f, "AegisDischargePacket RadiusPx");

                var ctrlOut = NetRoundTrip(new AegisControlPacket
                {
                    ItemId = 321,
                    OpCode = (byte)ShieldControlOp.SetDomeRadius,
                    Value = 240f,
                    TargetItemId = 0
                });
                Assert(ctrlOut.ItemId == 321 && ctrlOut.OpCode == (byte)ShieldControlOp.SetDomeRadius && ctrlOut.TargetItemId == 0,
                    "AegisControlPacket round-trip (grid target=0)");
                AssertNear(ctrlOut.Value, 240f, 0.01f, "AegisControlPacket Value");

                var ctrlScopedOut = NetRoundTrip(new AegisControlPacket
                {
                    ItemId = 400,
                    OpCode = (byte)ShieldControlOp.SetFixedMode,
                    Value = 1f,
                    TargetItemId = 777
                });
                Assert(ctrlScopedOut.ItemId == 400 &&
                       ctrlScopedOut.OpCode == (byte)ShieldControlOp.SetFixedMode &&
                       ctrlScopedOut.TargetItemId == 777,
                    "AegisControlPacket round-trip (per-unit TargetItemId=777)");
                AssertNear(ctrlScopedOut.Value, 1f, 0.01f, "AegisControlPacket scoped Value");

                var syncOut = NetRoundTrip(new AegisRequestSyncPacket { Version = 2 });
                Assert(syncOut.Version == 2, "AegisRequestSyncPacket round-trip");

                var cyberOut = NetRoundTrip(new AegisCyberArcPacket
                {
                    ItemId = 515,
                    Flags = AegisCyberArcPacket.FlagOverloadOrDisrupt | AegisCyberArcPacket.FlagFulgurium,
                    StartX = 120.5f,
                    StartY = -45.25f,
                    EndX = 640.0f,
                    EndY = 90.5f,
                    ChainCount = 2,
                    Chain1X = 720.0f,
                    Chain1Y = 140.0f,
                    Chain2X = 810.25f,
                    Chain2Y = 60.75f,
                    ArcColor = new Color(255, 224, 120, 255)
                });
                Assert(cyberOut.ItemId == 515 &&
                       cyberOut.Flags == (AegisCyberArcPacket.FlagOverloadOrDisrupt | AegisCyberArcPacket.FlagFulgurium) &&
                       cyberOut.ChainCount == 2 &&
                       cyberOut.ArcColor.R == 255 && cyberOut.ArcColor.G == 224 && cyberOut.ArcColor.B == 120,
                    "AegisCyberArcPacket round-trip");
                AssertNear(cyberOut.StartX, 120.5f, 0.01f, "AegisCyberArcPacket StartX");
                AssertNear(cyberOut.EndY, 90.5f, 0.01f, "AegisCyberArcPacket EndY");
                AssertNear(cyberOut.Chain2X, 810.25f, 0.01f, "AegisCyberArcPacket Chain2X");
            }
            finally
            {
                // Keep NetSerializableProperties free of collectible-ALC plugin Type roots when headless
                PurgeNetCacheIfHeadless();
            }
        }

        private static void TestNativeUnloadStaticRootsCleared()
        {
            // When running inside a live Barotrauma session, verify unload primitives non-destructively
            if (AegisShieldsMod.Instance != null)
            {
                using (PreserveStateStoreScope())
                {
                    ShieldStateStore.ResetAll();
                    Assert(ShieldStateStore.AllTrackedStates.Count == 0, "ResetAll cleared live snapshot temporarily");
                }
                Assert(AegisServices.IsInitialized, "Live session services remain intact");
                return;
            }

            // Headless full static-root cleanup verification (isolated so XML-merged definitions stay intact afterwards)
            using var defsScope = PreserveDefinitionsScope();
            using var stateScope = PreserveStateStoreScope();
            using var hubScope = PreserveEventHubScope();
            using var ctrlScope = PreserveControlDispatcherScope();

            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

            AegisServices.Init();
            ShieldDefinitions.RegisterNativeSettings(null);
            var dummyItem = (Item)RuntimeHelpers.GetUninitializedObject(typeof(Item));
            var dummyState = new ShieldRuntimeState(dummyItem, heliosDef);
            ShieldStateStore.RegisterStateForTesting(dummyItem, dummyState);

            // Seed static caches on PersonalShieldManager, ProstheticWeaponManager, and Client HUD/Renderer before teardown
            var statusLightsField = typeof(PersonalShieldManager).GetField("_statusLightsCache", TestStaticNonPubFlags);
            var syncExtrasField = typeof(PersonalShieldManager).GetField("_syncExtrasCache", TestStaticNonPubFlags);
            if (statusLightsField?.GetValue(null) is ConditionalWeakTable<Item, LightComponent[]> statusLightsTable)
            {
                statusLightsTable.AddOrUpdate(dummyItem, Array.Empty<LightComponent>());
            }

            int tickHits = 0;
            ShieldEventHub.OnServerTick += _ => tickHits++;
            ShieldControlDispatcher.OnPersonalControlRequested += (_, _, _, _) => true;

            // Execute exact Dispose/Stop teardown sequence
            Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
            Patches.SubmarineDamagePatches.ClearRuntimeCaches();
            Patches.PersonalDamagePatches.ClearRuntimeCaches();
            Patches.ExteriorMountPatches.ClearRuntimeCaches();
            SubmarineShieldManager.ClearRuntimeCaches();
            PersonalShieldManager.ClearRuntimeCaches();
            ProstheticWeaponManager.ClearRuntimeCaches();
#if CLIENT
            Client.ShieldInterfaceHud.ClearScratchLists();
            Client.ClientShieldDrawUtils.ResetLogThrottle();
#endif
            ShieldStateStore.ResetAll();
            ShieldDefinitions.Reset();
            ShieldEventHub.ClearAllSubscribers();
            ShieldControlDispatcher.ClearSubscribers();
            AegisNetPacketCache.PurgePluginTypesFromNetCache();
            AegisServices.Reset();

            Assert(!AegisServices.IsInitialized, "AegisServices.IsInitialized must be false after Reset");
            Assert(AegisServices.HarmonyProvider == null &&
                   AegisServices.GameNetwork == null &&
                   AegisServices.Settings == null &&
                   AegisServices.DebugConsole == null &&
                   AegisServices.ContentPackages == null &&
                   AegisServices.SimpleHooks == null,
                "All 6 AegisServices properties must be null after Reset");
            Assert(ShieldStateStore.AllTrackedStates.Count == 0, "AllTrackedStates empty after ResetAll");
            Assert(!ShieldStateStore.TryGet(dummyItem, out _), "Weak table empty after ResetAll");
            Assert(ShieldDefinitions.PersonalShieldHudModeSetting == null &&
                   ShieldDefinitions.PersonalShieldToggleKeySetting == null &&
                   ShieldDefinitions.TurretShieldToggleKeySetting == null &&
                   ShieldDefinitions.VanguardDischargeKeySetting == null &&
                   !AegisKeyBindSetting.IsAnyCapturing,
                "Custom keybind/HUD-mode settings and capture state must be cleared on ShieldDefinitions.Reset()");

            if (statusLightsField?.GetValue(null) is ConditionalWeakTable<Item, LightComponent[]> postStatusLights)
            {
                Assert(!postStatusLights.TryGetValue(dummyItem, out _),
                    "PersonalShieldManager._statusLightsCache must be cleared on unload");
            }
            if (syncExtrasField?.GetValue(null) is System.Collections.IEnumerable)
            {
                // Cleared via ClearRuntimeCaches
            }

            ShieldEventHub.RaiseServerTick(0.016f);
            Assert(tickHits == 0, "Cleared ShieldEventHub must not invoke stale handlers");

            var ctrlType = typeof(ShieldControlDispatcher);
            Assert(ctrlType.GetField("_onPersonalControlRequested", TestStaticNonPubFlags)?.GetValue(null) == null,
                "Cleared ShieldControlDispatcher._onPersonalControlRequested must be null");
            Assert(ctrlType.GetField("_onSubmarineControlRequested", TestStaticNonPubFlags)?.GetValue(null) == null,
                "Cleared ShieldControlDispatcher._onSubmarineControlRequested must be null");
            var pCache = ctrlType.GetField("_personalControlCache", TestStaticNonPubFlags)?.GetValue(null) as Array;
            var sCache = ctrlType.GetField("_subControlCache", TestStaticNonPubFlags)?.GetValue(null) as Array;
            Assert(pCache != null && pCache.Length == 0, "Cleared ShieldControlDispatcher._personalControlCache must be empty");
            Assert(sCache != null && sCache.Length == 0, "Cleared ShieldControlDispatcher._subControlCache must be empty");

            // Verify Patches static caches & active target guards are cleared
            Assert(typeof(Patches.PersonalDamagePatches).GetField("_applyAttackTarget", TestStaticNonPubFlags)?.GetValue(null) == null,
                "PersonalDamagePatches._applyAttackTarget must be null after ClearRuntimeCaches");
            object? subAttackCtx = typeof(Patches.SubmarineDamagePatches).GetField("_activeStructureAttack", TestStaticNonPubFlags)?.GetValue(null);
            Assert(subAttackCtx != null && subAttackCtx.GetType().GetField("Target")?.GetValue(subAttackCtx) == null,
                "SubmarineDamagePatches._activeStructureAttack.Target must be null after ClearRuntimeCaches");
            Assert(!(bool)(typeof(Patches.SubmarineDamagePatches).GetField("_inUpdateDepthDamage", TestStaticNonPubFlags)?.GetValue(null) ?? true),
                "SubmarineDamagePatches._inUpdateDepthDamage must be false after ClearRuntimeCaches");

#if CLIENT
            // Verify Client HUD static scratch collections are empty after ClearScratchLists
            var hudType = typeof(Client.ShieldInterfaceHud);
            foreach (var f in hudType.GetFields(TestStaticNonPubFlags))
            {
                if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(List<>))
                {
                    if (f.GetValue(null) is System.Collections.ICollection col)
                    {
                        Assert(col.Count == 0, $"Client ShieldInterfaceHud static list '{f.Name}' must be empty after ClearScratchLists");
                    }
                }
            }
#endif
        }

        private static void TestNativeCompatV1SaveAttributesRoundTrip()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSanctuaryDome, out var domeDef), "Missing sanctuary_dome_projector");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Missing vanguard_phase_harness");

            // 1. v1.0 submarine shield core save XML loaded & re-saved via real ShieldStateStore.LoadStateFromXml / SaveStateToXml;
            // legacy aegis_silent & aegis_phase attributes are safely ignored without poisoning Flags bits 1 or 3.
            var v1CoreXml = new XElement("Item",
                new XAttribute("identifier", ShieldDefinitions.IdSubCore360),
                new XAttribute("aegis_angle", "405.5"),
                new XAttribute("aegis_fixed", "true"),
                new XAttribute("aegis_recharge", "0.650"),
                new XAttribute("aegis_enabled", "true"),
                new XAttribute("aegis_silent", "true"),
                new XAttribute("aegis_phase", "true"),
                new XAttribute("aegis_focus", "true"),
                new XAttribute("aegis_hp", "1000.0"),
                new XAttribute("aegis_maxhp", "1305.0"));

            var coreState = new ShieldRuntimeState(null!, coreDef);
            ShieldStateStore.LoadStateFromXml(coreState, v1CoreXml);

            AssertNear(coreState.FacingAngleDeg, 45.5f, 0.01f, "v1 aegis_angle normalized");
            Assert(coreState.FixedMode && coreState.IsEnabled && coreState.FocusMode, "v1 discrete flags preserved");
            ushort v1Flags = coreState.PackStateFlags();
            Assert((v1Flags & (1 << 1)) == 0 && (v1Flags & (1 << 3)) == 0,
                "Legacy aegis_silent/aegis_phase ignored; reserved bits 1 & 3 stay 0");
            // Even if a legacy/malformed sync packet sets reserved bits 1 & 3, ApplySyncedState ignores them cleanly
            coreState.ApplySyncedState(coreState.CurrentHp, coreState.MaxHp, (ushort)(v1Flags | (1 << 1) | (1 << 3)), coreState.FacingAngleDeg, 0f);
            ushort repacked = coreState.PackStateFlags();
            Assert((repacked & (1 << 1)) == 0 && (repacked & (1 << 3)) == 0,
                "ApplySyncedState ignores reserved bits 1 & 3");
            AssertNear(coreState.RechargeRatePct, 0.65f, 0.001f, "v1 aegis_recharge preserved");
            AssertNear(coreState.MaxHp, 1305f, 0.01f, "v1 upgraded aegis_maxhp preserved");
            AssertNear(coreState.CurrentHp, 1000f, 0.01f, "v1 aegis_hp preserved");

            // Full Save -> Load round-trip via production helpers
            var savedCoreXml = new XElement("Item", new XAttribute("identifier", ShieldDefinitions.IdSubCore360));
            ShieldStateStore.SaveStateToXml(coreState, savedCoreXml);
            var reloadedCore = new ShieldRuntimeState(null!, coreDef);
            ShieldStateStore.LoadStateFromXml(reloadedCore, savedCoreXml);
            AssertNear(reloadedCore.FacingAngleDeg, 45.5f, 0.1f, "Round-tripped aegis_angle");
            Assert(reloadedCore.FixedMode && reloadedCore.IsEnabled && reloadedCore.FocusMode, "Round-tripped discrete flags");
            AssertNear(reloadedCore.RechargeRatePct, 0.65f, 0.001f, "Round-tripped aegis_recharge");
            AssertNear(reloadedCore.MaxHp, 1305f, 0.1f, "Round-tripped aegis_maxhp");
            AssertNear(reloadedCore.CurrentHp, 1000f, 0.1f, "Round-tripped aegis_hp");

            // 2. Sanctuary Dome radius + OwnerTeam persistence + NaN rejection
            var v1DomeXml = new XElement("Item",
                new XAttribute("identifier", ShieldDefinitions.IdSanctuaryDome),
                new XAttribute("aegis_domeradius", "240"),
                new XAttribute("aegis_owner_team", ((int)CharacterTeamType.Team2).ToString()));
            var domeState = new ShieldRuntimeState(null!, domeDef);
            ShieldStateStore.LoadStateFromXml(domeState, v1DomeXml);
            AssertNear(domeState.DomeRadiusPx, 240f, 0.01f, "v1 aegis_domeradius preserved");
            Assert(domeState.HasExplicitOwnerTeam && domeState.OwnerTeam == CharacterTeamType.Team2, "aegis_owner_team preserved");

            var savedDomeXml = new XElement("Item", new XAttribute("identifier", ShieldDefinitions.IdSanctuaryDome));
            ShieldStateStore.SaveStateToXml(domeState, savedDomeXml);
            var reloadedDome = new ShieldRuntimeState(null!, domeDef);
            ShieldStateStore.LoadStateFromXml(reloadedDome, savedDomeXml);
            AssertNear(reloadedDome.DomeRadiusPx, 240f, 0.1f, "Round-tripped aegis_domeradius");
            Assert(reloadedDome.HasExplicitOwnerTeam && reloadedDome.OwnerTeam == CharacterTeamType.Team2, "Round-tripped aegis_owner_team");
            Assert(!ShieldStateStore.TryReadFiniteFloat("NaN", out _), "v1 corrupted NaN domeradius rejected");

            // 3. Vanguard phase charge + bridge console angle
            var v1VangXml = new XElement("Item",
                new XAttribute("identifier", ShieldDefinitions.IdVanguardHarness),
                new XAttribute("aegis_phasecharge", "72.5"));
            var vangState = new ShieldRuntimeState(null!, vanguardDef);
            ShieldStateStore.LoadStateFromXml(vangState, v1VangXml);
            AssertNear(vangState.PhaseCharge, 72.5f, 0.1f, "v1 aegis_phasecharge preserved via LoadStateFromXml");

            var savedVangXml = new XElement("Item", new XAttribute("identifier", ShieldDefinitions.IdVanguardHarness));
            ShieldStateStore.SaveStateToXml(vangState, savedVangXml);
            var reloadedVang = new ShieldRuntimeState(null!, vanguardDef);
            ShieldStateStore.LoadStateFromXml(reloadedVang, savedVangXml);
            AssertNear(reloadedVang.PhaseCharge, 72.5f, 0.1f, "Round-tripped aegis_phasecharge");

            Assert(ShieldStateStore.TryReadFiniteFloat("-45.0", out float consoleRaw), "Read aegis_console_angle");
            AssertNear(ShieldMath.NormalizeAngleDeg(consoleRaw), 315.0f, 0.01f, "v1 aegis_console_angle normalized");
        }

        private static void TestAuditSyncFlagsBit11AndHasPower()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

            var auth = new ShieldRuntimeState(null!, heliosDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 80f,
                RechargeDelayTimer = 3.0f
            };
            // During recharge delay, bit 11 (IsRecharging) MUST be 0
            ushort flagsDelay = auth.PackStateFlags();
            Assert((flagsDelay & (1 << 11)) == 0, "Bit 11 must be 0 during recharge delay");

            // Once recharge delay expires with power & HP < MaxHp, bit 11 MUST be 1
            auth.RechargeDelayTimer = 0f;
            ushort flagsRech = auth.PackStateFlags();
            Assert((flagsRech & (1 << 11)) != 0, "Bit 11 must be 1 while actively recharging");

            // Client applies synced state -> SyncedIsRecharging reflects bit 11, HasPower reflects IsEnabled && !noPower
            var client = new ShieldRuntimeState(null!, heliosDef);
            client.ApplySyncedState(80f, 150f, flagsDelay, 0f, 0f);
            Assert(client.HasPower && !client.SyncedIsRecharging, "Client sees HasPower=true and SyncedIsRecharging=false during delay");

            client.ApplySyncedState(80f, 150f, flagsRech, 0f, 0f);
            Assert(client.HasPower && client.SyncedIsRecharging, "Client sees SyncedIsRecharging=true when bit 11 is set");

            // Disabled shield (bit 0 = 0, bit 10 = 0) must NOT falsely report HasPower=true
            client.ApplySyncedState(80f, 150f, 0, 0f, 0f);
            Assert(!client.IsEnabled && !client.HasPower && !client.SyncedIsRecharging, "Disabled shield sync must keep HasPower=false");

            // Enabled shield with bit 10 (NoPower) set must report HasPower=false
            client.ApplySyncedState(80f, 150f, (ushort)((1 << 0) | (1 << 10)), 0f, 0f);
            Assert(client.IsEnabled && !client.HasPower, "NoPower bit 10 must clear HasPower");
        }

        private sealed class FakeDlcTierRow
        {
            public int Index { get; }
            public System.Collections.Immutable.ImmutableHashSet<Identifier> Prefabs { get; }
            public FakeDlcTierRow(int index, System.Collections.Immutable.ImmutableHashSet<Identifier> prefabs)
            {
                Index = index;
                Prefabs = prefabs;
            }
        }

        private sealed class FakeDlcTechnologyTier
        {
            public Identifier Identifier { get; }
            public Color Color { get; }
            public string UnlockText { get; }
            public System.Collections.Immutable.ImmutableArray<FakeDlcTierRow> Rows { get; }

            public FakeDlcTechnologyTier(
                Identifier identifier,
                Color color,
                string unlockText,
                System.Collections.Immutable.ImmutableArray<FakeDlcTierRow> rows)
            {
                Identifier = identifier;
                Color = color;
                UnlockText = unlockText;
                Rows = rows;
            }
        }

        private sealed class FakeDlcTechnologyTreePrefab
        {
            public System.Collections.Immutable.ImmutableArray<FakeDlcTechnologyTier> Tiers;
        }

        private static void TestAuditDlcTechTreeNoGridCollision()
        {
            // 1. Verify DlcInteropPatches.TechTreeInjections matches expected rows and never collides with ANY
            // of the 32 vanilla Home & Harbor TechnologyTree.xml (tier:category:row) slots (including alien:power:1 descendantturrets!).
            FieldInfo? field = typeof(Patches.DlcInteropPatches).GetField(
                "TechTreeInjections",
                TestStaticNonPubFlags);
            Assert(field != null, "DlcInteropPatches.TechTreeInjections field exists");
            var injections = field!.GetValue(null) as (string TierId, int RowIndex, string TechId)[];
            Assert(injections != null && injections.Length == 3, "Expected 3 DLC TechTreeInjections");

            bool phaseAtAlienRow2 = false;
            for (int i = 0; i < injections!.Length; i++)
            {
                if (injections[i].TechId == "aegis_phase_shielding")
                {
                    phaseAtAlienRow2 = injections[i].TierId == "alien" && injections[i].RowIndex == 2;
                }
            }
            Assert(phaseAtAlienRow2, "aegis_phase_shielding must be placed at ('alien', 2) to avoid colliding with descendantturrets at ('alien', 1)");

            var expectedCategories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Resolve ShieldTechnologies.xml reliably in both live game and headless CoreCLR CI
            string? techXmlPath = ResolveModContentFile("DLC_HomeAndHarbor", "ShieldTechnologies.xml");
            Assert(!string.IsNullOrEmpty(techXmlPath) && File.Exists(techXmlPath),
                $"Could not locate Content/DLC_HomeAndHarbor/ShieldTechnologies.xml (OwnPackage='{AegisShieldsMod.OwnPackage?.Dir}', AEGIS_MOD_DIR='{Environment.GetEnvironmentVariable("AEGIS_MOD_DIR")}', LastMergedXmlPath='{ShieldDefinitions.LastMergedXmlPath}')");

            var doc = XDocument.Load(techXmlPath!);
            foreach (var el in doc.Descendants("Technology"))
            {
                string id = el.Attribute("identifier")?.Value ?? string.Empty;
                string cat = el.Attribute("category")?.Value ?? string.Empty;
                if (!string.IsNullOrEmpty(id))
                {
                    expectedCategories[id] = cat;
                }
            }

            Assert(expectedCategories.Count >= 3,
                $"Expected >= 3 <Technology> nodes in ShieldTechnologies.xml, found {expectedCategories.Count}");

            // Complete table of all 32 occupied vanilla Home & Harbor TechnologyTree.xml (tier:category:row) slots
            var occupiedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                // Basic tier (11 tree nodes)
                "basic:habitation:0", // outpostessentials
                "basic:power:1",      // powergrid
                "basic:materials:1",  // mining
                "basic:habitation:1", // dwellerfacilities
                "basic:farming:1",    // basicfarming
                "basic:security:1",   // militia
                "basic:power:2",      // engineering
                "basic:science:2",    // sterilefacilities
                "basic:farming:2",    // biofuel
                "basic:security:2",   // basicsecurity
                "basic:materials:3",  // materialprocessing

                // Advanced tier (11 tree nodes)
                "advanced:power:0",      // advancedengineering
                "advanced:materials:0",  // constructionmaterials
                "advanced:habitation:0", // dwellerutilities
                "advanced:farming:0",    // ranching
                "advanced:materials:1",  // shipyard
                "advanced:farming:1",    // aquafarming
                "advanced:security:1",   // professionalsecurity
                "advanced:science:2",    // alienresearch
                "advanced:materials:2",  // computersystems
                "advanced:habitation:2", // leisure
                "advanced:farming:2",    // faunacontainment

                // Alien tier (10 tree nodes)
                "alien:materials:0", // alienmaterialprocessing
                "alien:security:0",  // gloopweaponry
                "alien:power:1",     // descendantturrets (former P0 collision!)
                "alien:science:1",   // cyberneticenhancement
                "alien:materials:1", // rocketlaunchinfrastructure
                "alien:security:1",  // experimentalweaponry
                "alien:materials:2", // advancedsolidstatefuels
                "alien:farming:2",   // cyberraptors
                "alien:security:2",  // combatimplants
                "alien:science:3"    // advancedguidancesystems
            };

            for (int i = 0; i < injections.Length; i++)
            {
                var (tierId, rowIdx, techId) = injections[i];
                Assert(expectedCategories.TryGetValue(techId, out string? cat) && !string.IsNullOrEmpty(cat),
                    $"Missing category for DLC tech '{techId}'");
                string slotKey = $"{tierId}:{cat}:{rowIdx}";
                Assert(occupiedSlots.Add(slotKey), $"DLC tech '{techId}' collides on TechTree grid slot '{slotKey}'!");
            }

            // 2. Verify Home & Harbor devicecatalog core limits are aligned to maxPerOutpost=1, maxPerModule=1
            FieldInfo? catalogEntriesField = typeof(Patches.DlcInteropPatches).GetField("DeviceCatalogEntries", TestStaticNonPubFlags);
            Assert(catalogEntriesField != null, "DlcInteropPatches.DeviceCatalogEntries field exists");
            var catalogEntries = catalogEntriesField!.GetValue(null) as Array;
            Assert(catalogEntries != null && catalogEntries.Length == 6, "Expected 6 DeviceCatalogEntries");
            int checkedCores = 0;
            foreach (object? entry in catalogEntries!)
            {
                Assert(entry != null, "CatalogEntrySpec non-null");
                Type et = entry!.GetType();
                string itemId = (string)et.GetField("ItemId")!.GetValue(entry)!;
                if (itemId == ShieldDefinitions.IdSubCore360 || itemId == ShieldDefinitions.IdSubPhaseEmp)
                {
                    int maxOutpost = (int)et.GetField("MaxPerOutpost")!.GetValue(entry)!;
                    int maxModule = (int)et.GetField("MaxPerModule")!.GetValue(entry)!;
                    Assert(maxOutpost == 1 && maxModule == 1,
                        $"Core '{itemId}' must have maxPerOutpost=1 & maxPerModule=1 (got {maxOutpost}/{maxModule})");
                    checkedCores++;
                }
            }
            Assert(checkedCores == 2, "Verified outpost/module limits on both submarine shield cores");

            // 3. Verify surgical unload removes ONLY Aegis's 3 tech IDs while preserving a third-party mod's injected tech
            var fakeTree = new FakeDlcTechnologyTreePrefab
            {
                Tiers = System.Collections.Immutable.ImmutableArray.Create(
                    new FakeDlcTechnologyTier(
                        new Identifier("advanced"), Color.White, "adv",
                        System.Collections.Immutable.ImmutableArray.Create(
                            new FakeDlcTierRow(1, System.Collections.Immutable.ImmutableHashSet.Create(
                                new Identifier("shipyard"),
                                new Identifier("aegis_hull_containment"),
                                new Identifier("other_mod_tech_a"))),
                            new FakeDlcTierRow(2, System.Collections.Immutable.ImmutableHashSet.Create(
                                new Identifier("alienresearch"),
                                new Identifier("aegis_personal_shielding"))))),
                    new FakeDlcTechnologyTier(
                        new Identifier("alien"), Color.White, "alien",
                        System.Collections.Immutable.ImmutableArray.Create(
                            new FakeDlcTierRow(2, System.Collections.Immutable.ImmutableHashSet.Create(
                                new Identifier("combatimplants"),
                                new Identifier("aegis_phase_shielding"),
                                new Identifier("other_mod_tech_b"))))))
            };

            FieldInfo tiersField = typeof(FakeDlcTechnologyTreePrefab).GetField(nameof(FakeDlcTechnologyTreePrefab.Tiers))!;
            int removed = Patches.DlcInteropPatches.SurgicallyRemoveAegisTechNodes(
                fakeTree,
                tiersField,
                typeof(FakeDlcTechnologyTier),
                typeof(FakeDlcTierRow),
                createdTierRows: null);

            Assert(removed == 3, $"SurgicallyRemoveAegisTechNodes must remove all 3 Aegis tech IDs (removed {removed})");
            var advRow1 = fakeTree.Tiers[0].Rows[0].Prefabs;
            var advRow2 = fakeTree.Tiers[0].Rows[1].Prefabs;
            var alienRow2 = fakeTree.Tiers[1].Rows[0].Prefabs;
            Assert(!advRow1.Contains(new Identifier("aegis_hull_containment")), "aegis_hull_containment removed");
            Assert(advRow1.Contains(new Identifier("shipyard")) && advRow1.Contains(new Identifier("other_mod_tech_a")),
                "Surgical removal preserves vanilla 'shipyard' and third-party 'other_mod_tech_a'");
            Assert(!advRow2.Contains(new Identifier("aegis_personal_shielding")) && advRow2.Contains(new Identifier("alienresearch")),
                "aegis_personal_shielding removed while preserving 'alienresearch'");
            Assert(!alienRow2.Contains(new Identifier("aegis_phase_shielding")) &&
                   alienRow2.Contains(new Identifier("combatimplants")) &&
                   alienRow2.Contains(new Identifier("other_mod_tech_b")),
                "aegis_phase_shielding removed while preserving 'combatimplants' and third-party 'other_mod_tech_b'");
        }

        private static string? ResolveModContentFile(params string[] relativeContentParts)
        {
            static string? TryFromModDir(string? modDir, string[] parts)
            {
                if (string.IsNullOrEmpty(modDir)) { return null; }
                var all = new string[parts.Length + 2];
                all[0] = modDir;
                all[1] = "Content";
                Array.Copy(parts, 0, all, 2, parts.Length);
                string candidate = Path.Combine(all);
                return File.Exists(candidate) ? candidate : null;
            }

            string? path = TryFromModDir(AegisShieldsMod.OwnPackage?.Dir, relativeContentParts);
            if (path != null) { return path; }

            path = TryFromModDir(Environment.GetEnvironmentVariable("AEGIS_MOD_DIR"), relativeContentParts);
            if (path != null) { return path; }

            string? mergedXml = ShieldDefinitions.LastMergedXmlPath;
            if (!string.IsNullOrEmpty(mergedXml))
            {
                string? contentDir = Path.GetDirectoryName(mergedXml);
                string? modDir = contentDir != null ? Path.GetDirectoryName(contentDir) : null;
                path = TryFromModDir(modDir, relativeContentParts);
                if (path != null) { return path; }
            }

            return null;
        }

        private static void TestPersistenceItemLoadMultiParamBinding()
        {
            var loadMethod = ShieldStateStore.FindItemLoadMethod();
            Assert(loadMethod != null, "ShieldStateStore.FindItemLoadMethod must resolve Barotrauma.Item.Load across 4-param & 5-param game builds");
            Assert(loadMethod!.IsStatic && loadMethod.Name == nameof(Item.Load), "Resolved method must be static Item.Load");

            var ps = loadMethod.GetParameters();
            Assert(ps.Length >= 4, $"Item.Load must accept >= 4 parameters (found {ps.Length})");
            Assert(ps[0].ParameterType == typeof(ContentXElement), "Item.Load param[0] must be ContentXElement");
            Assert(ps[1].ParameterType == typeof(Submarine), "Item.Load param[1] must be Submarine");
            Assert(ps[2].ParameterType == typeof(IdRemap), "Item.Load param[2] must be IdRemap");
            Assert(ps[3].ParameterType == typeof(bool), "Item.Load param[3] must be bool");
        }

        private static void TestPersistencePendingSwapHpResetAndTurretLimits()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCoreDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterSmallDef), "Missing subshield_emitter_small");

            // 1. Outpost docked (pendingswap saved, but Barotrauma kept original prefab) -> NOT a prefab swap yet
            var coreSwapXml = new XElement("Item",
                new XAttribute("identifier", ShieldDefinitions.IdSubCore360),
                new XAttribute("pendingswap", ShieldDefinitions.IdSubPhaseEmp),
                new XAttribute("aegis_enabled", "true"),
                new XAttribute("aegis_focus", "true"),
                new XAttribute("aegis_angle", "135.0"),
                new XAttribute("aegis_recharge", "0.720"),
                new XAttribute("aegis_hp", "310.0"),
                new XAttribute("aegis_maxhp", "900.0"),
                new XAttribute("aegis_phasecharge", "85.0"));

            Assert(!ShieldStateStore.IsPrefabSwapElement(coreSwapXml, ShieldDefinitions.IdSubCore360),
                "Docked pendingswap where loaded prefab still matches original identifier must NOT trigger swap HP reset");
            Assert(ShieldStateStore.IsPrefabSwapElement(coreSwapXml, ShieldDefinitions.IdSubPhaseEmp),
                "Executed pendingswap where loaded prefab matches pendingswap target MUST trigger swap HP reset");

            // 2. Executed Base Core -> Heavy Core swap resets HP to full Heavy capacity while preserving settings
            var swappedCoreState = new ShieldRuntimeState(null!, heavyCoreDef);
            ShieldStateStore.LoadStateFromXml(swappedCoreState, coreSwapXml, isPrefabSwap: true);

            float expectedHeavyMax = ShieldDefinitions.GetEffectiveMaxHp(heavyCoreDef, false, 0);
            AssertNear(swappedCoreState.MaxHp, expectedHeavyMax, 0.01f, "Swapped Heavy Core MaxHp resets to full Heavy capacity");
            AssertNear(swappedCoreState.CurrentHp, expectedHeavyMax, 0.01f, "Swapped Heavy Core CurrentHp boots at full Heavy capacity");
            Assert(swappedCoreState.IsEnabled, "Swapped Heavy Core preserves IsEnabled");
            Assert(swappedCoreState.FocusMode, "Swapped Heavy Core preserves FocusMode");
            AssertNear(swappedCoreState.FacingAngleDeg, 135f, 0.01f, "Swapped Heavy Core preserves FacingAngleDeg");
            AssertNear(swappedCoreState.RechargeRatePct, 0.720f, 0.001f, "Swapped Heavy Core preserves RechargeRatePct");
            AssertNear(swappedCoreState.PhaseCharge, 0f, 0.001f, "Swapped Heavy Core resets stale PhaseCharge to 0");

            // 3. Campaign vanilla turret -> Bastion directional emitter swap captures <Turret RotationLimits> (Orca dorsal cutout)
            var turretSwapXml = new XElement("Item",
                new XAttribute("identifier", "coilgun"),
                new XAttribute("pendingswap", ShieldDefinitions.IdSubEmitterSmall),
                new XElement("Turret", new XAttribute("RotationLimits", "-90.07, 12.18")));

            Assert(ShieldStateStore.IsPrefabSwapElement(turretSwapXml, ShieldDefinitions.IdSubEmitterSmall),
                "Vanilla coilgun -> subshield_emitter_small pendingswap detected as prefab swap");
            Assert(ShieldStateStore.TryReadTurretRotationLimitsFromXml(turretSwapXml, out float minCw, out float maxCw),
                "TryReadTurretRotationLimitsFromXml parses child <Turret RotationLimits>");
            AssertNear(minCw, -90.07f, 0.01f, "Parsed RotationLimits minCw");
            AssertNear(maxCw, 12.18f, 0.01f, "Parsed RotationLimits maxCw");

            var swappedEmitterState = new ShieldRuntimeState(null!, emitterSmallDef);
            ShieldStateStore.LoadStateFromXml(swappedEmitterState, turretSwapXml, isPrefabSwap: true);
            Assert(swappedEmitterState.HasExplicitMountLimits, "Swapped emitter captures explicit mount limits from vanilla Turret");
            AssertNear(swappedEmitterState.MountCenterDeg, 38.945f, 0.02f, "Orca cutout MountCenterDeg preserved");
            AssertNear(swappedEmitterState.MountSweepDeg, 102.25f, 0.02f, "Orca cutout MountSweepDeg preserved");
            AssertNear(swappedEmitterState.FacingAngleDeg, 38.945f, 0.02f, "Swapped emitter defaults FacingAngleDeg to cutout center");
        }

        private static void TestUpgradesRebootHardeningAndEfficiencyLv6Floor()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyDef), "Missing subshield_phase_emp");

            // 1. Canonical upgrade & swap identifier contract check
            Assert(ShieldDefinitions.UpgradeIdCapacity == "aegis_shield_capacity" && ShieldDefinitions.UpgradeCapacity == ShieldDefinitions.UpgradeIdCapacity,
                "UpgradeIdCapacity constant matches XML");
            Assert(ShieldDefinitions.UpgradeIdRecharge == "aegis_shield_recharge" && ShieldDefinitions.UpgradeRecharge == ShieldDefinitions.UpgradeIdRecharge,
                "UpgradeIdRecharge constant matches XML");
            Assert(ShieldDefinitions.UpgradeIdEfficiency == "aegis_shield_efficiency" && ShieldDefinitions.UpgradeEfficiency == ShieldDefinitions.UpgradeIdEfficiency,
                "UpgradeIdEfficiency constant matches XML");
            Assert(ShieldDefinitions.UpgradeIdReboot == "aegis_shield_reboot", "UpgradeIdReboot constant matches XML");
            Assert(ShieldDefinitions.UpgradeIdHardening == "aegis_shield_hardening", "UpgradeIdHardening constant matches XML");
            Assert(ShieldDefinitions.UpgradeIdCapacitorOverhaul == "aegis_capacitor_overhaul", "UpgradeIdCapacitorOverhaul constant matches XML");
            Assert(ShieldDefinitions.SwapIdShieldCore == "shieldcore", "SwapIdShieldCore constant matches XML");
            Assert(ShieldDefinitions.SwapIdShieldRetrofit == "shieldretrofit", "SwapIdShieldRetrofit constant matches XML");

            // 2. Rapid Recovery Coils (aegis_shield_reboot): -10%/lvl, floored at 0.50x
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(-1), 1.00f, 0.0001f, "Reboot mult lv -1");
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(0), 1.00f, 0.0001f, "Reboot mult lv 0");
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(1), 0.90f, 0.0001f, "Reboot mult lv 1");
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(3), 0.70f, 0.0001f, "Reboot mult lv 3");
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(4), 0.60f, 0.0001f, "Reboot mult lv 4 (Scout +1)");
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(5), 0.50f, 0.0001f, "Reboot mult lv 5 floor");
            AssertNear(ShieldMath.ComputeRebootTimeMultiplier(8), 0.50f, 0.0001f, "Reboot mult clamped at 0.50x");

            // 3. Phase-Insulated Dampeners (aegis_shield_hardening): -8% EMP/Energy dmg & -10% wear per lvl, floored at 0.70x
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(-1), 1.00f, 0.0001f, "Hardening dmg mult lv -1");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(0), 1.00f, 0.0001f, "Hardening dmg mult lv 0");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(1), 0.92f, 0.0001f, "Hardening dmg mult lv 1");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(3), 0.76f, 0.0001f, "Hardening dmg mult lv 3");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(4), 0.70f, 0.0001f, "Hardening dmg mult lv 4 (Attack +1 hits 0.70x floor)");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(6), 0.70f, 0.0001f, "Hardening dmg mult clamped at 0.70x");

            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(-1), 1.00f, 0.0001f, "Hardening wear mult lv -1");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(0), 1.00f, 0.0001f, "Hardening wear mult lv 0");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(1), 0.90f, 0.0001f, "Hardening wear mult lv 1");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(3), 0.70f, 0.0001f, "Hardening wear mult lv 3 floor");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(4), 0.70f, 0.0001f, "Hardening wear mult lv 4 floor");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(6), 0.70f, 0.0001f, "Hardening wear mult clamped at 0.70x");

            // Multiplicative EMP hardening stacking on Heavy Core (0.45 * 0.76 = 0.342 > 0.15 floor)
            float heavyHardenedEmp = heavyDef.EmpMultiplier * ShieldMath.ComputeHardeningDamageMultiplier(3);
            var heavyAbs = ShieldMath.ComputeAbsorption(1800f, 100f, isEmp: true, isEnergy: false, heavyHardenedEmp, heavyDef.EnergyMultiplier, isUnderwater: false);
            AssertNear(heavyAbs.Absorbed, 100f * heavyHardenedEmp, 0.05f, "Heavy Core + Lv.3 Hardening stacks multiplicatively without floor distortion");

            // 4. Harmonic Power Efficiency (aegis_shield_efficiency): -6%/lvl across Lv.0..5+ (Transport +1 hits exact 0.70x floor at Lv.5)
            float baseKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                coreDef, isEnabled: true, isOperational: true, isRecharging: false,
                isCollapsed: false, isEmpDisrupted: false, overchargeMode: false,
                rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            float lv3Kw = ShieldMath.ComputeSubmarinePowerDemandKw(
                coreDef, isEnabled: true, isOperational: true, isRecharging: false,
                isCollapsed: false, isEmpDisrupted: false, overchargeMode: false,
                rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 3);
            float lv5Kw = ShieldMath.ComputeSubmarinePowerDemandKw(
                coreDef, isEnabled: true, isOperational: true, isRecharging: false,
                isCollapsed: false, isEmpDisrupted: false, overchargeMode: false,
                rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 5);
            float lv6Kw = ShieldMath.ComputeSubmarinePowerDemandKw(
                coreDef, isEnabled: true, isOperational: true, isRecharging: false,
                isCollapsed: false, isEmpDisrupted: false, overchargeMode: false,
                rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 6);
            float lv8Kw = ShieldMath.ComputeSubmarinePowerDemandKw(
                coreDef, isEnabled: true, isOperational: true, isRecharging: false,
                isCollapsed: false, isEmpDisrupted: false, overchargeMode: false,
                rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 8);

            AssertNear(lv3Kw, baseKw * 0.82f, 0.05f, "Efficiency Lv.3 scales kW to 0.82x");
            AssertNear(lv5Kw, baseKw * 0.70f, 0.05f, "Efficiency Lv.5 (Transport +1) hits exact 0.70x floor");
            AssertNear(lv6Kw, baseKw * 0.70f, 0.05f, "Efficiency Lv.6 remains clamped at 0.70x floor");
            AssertNear(lv8Kw, baseKw * 0.70f, 0.05f, "Efficiency Lv.8 remains clamped at 0.70x floor");

            // 5. Shield Recharge Rate (aegis_shield_recharge): +15%/lvl across Lv.0..5 + rebalanced submarine base rates
            float bonusPerLvl = ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel;
            AssertNear(bonusPerLvl, 0.15f, 0.0001f, "GlobalRules.UpgradeRechargeBonusPerLevel = 0.15");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(-1, bonusPerLvl), 1.00f, 0.0001f, "Recharge mult lv -1");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(0, bonusPerLvl), 1.00f, 0.0001f, "Recharge mult lv 0");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(1, bonusPerLvl), 1.15f, 0.0001f, "Recharge mult lv 1 (T1)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(2, bonusPerLvl), 1.30f, 0.0001f, "Recharge mult lv 2 (T2)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(3, bonusPerLvl), 1.45f, 0.0001f, "Recharge mult lv 3");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(4, bonusPerLvl), 1.60f, 0.0001f, "Recharge mult lv 4 (T3)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(5, bonusPerLvl), 1.75f, 0.0001f, "Recharge mult lv 5 (Scout +1)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(6, bonusPerLvl), 1.90f, 0.0001f, "Recharge mult lv 6");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(3, float.NaN), 1.00f, 0.0001f, "Recharge mult NaN bonus safe");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(3, -0.5f), 1.00f, 0.0001f, "Recharge mult negative bonus safe");

            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emSmallDef), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterLarge, out var emLargeDef), "Missing subshield_emitter_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmallDef), "Missing subshield_retrofit_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retLargeDef), "Missing subshield_retrofit_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing subshield_breachseal");

            AssertNear(coreDef.RechargeRate, 20f, 0.01f, "Base Core base RechargeRate = 20 HP/s");
            AssertNear(heavyDef.RechargeRate, 40f, 0.01f, "Heavy Core base RechargeRate = 40 HP/s");
            AssertNear(emSmallDef.RechargeRate, 30f, 0.01f, "Small Turret base RechargeRate = 30 HP/s");
            AssertNear(emLargeDef.RechargeRate, 40f, 0.01f, "Heavy Turret base RechargeRate = 40 HP/s");
            AssertNear(retSmallDef.RechargeRate, 18f, 0.01f, "Small Retrofit base RechargeRate = 18 HP/s");
            AssertNear(retLargeDef.RechargeRate, 32f, 0.01f, "Heavy Retrofit base RechargeRate = 32 HP/s");
            AssertNear(breachDef.RechargeRate, 25f, 0.01f, "Breach-Seal base RechargeRate = 25 HP/s");
            AssertNear(coreDef.RechargeRate * ShieldMath.ComputeRechargeRateMultiplier(4, bonusPerLvl), 32f, 0.01f, "Base Core Lv.4 effective RechargeRate = 32 HP/s");
            AssertNear(heavyDef.RechargeRate * ShieldMath.ComputeRechargeRateMultiplier(4, bonusPerLvl), 64f, 0.01f, "Heavy Core Lv.4 effective RechargeRate = 64 HP/s");
        }

        private static void TestQualityMultiplierAndEffectiveMaxHpStacking()
        {
            // 1. Exact clamping & per-tier +8% / +16% / +24% curve for personal shields & deployables
            AssertNear(ShieldMath.QualityMultiplier(-5), 1.00f, 1e-4f, "QualityMultiplier(-5) clamps to 1.00");
            AssertNear(ShieldMath.QualityMultiplier(-1), 1.00f, 1e-4f, "QualityMultiplier(-1) clamps to 1.00");
            AssertNear(ShieldMath.QualityMultiplier(0), 1.00f, 1e-4f, "QualityMultiplier(0) == 1.00");
            AssertNear(ShieldMath.QualityMultiplier(1), 1.08f, 1e-4f, "QualityMultiplier(1) == 1.08");
            AssertNear(ShieldMath.QualityMultiplier(2), 1.16f, 1e-4f, "QualityMultiplier(2) == 1.16");
            AssertNear(ShieldMath.QualityMultiplier(3), 1.24f, 1e-4f, "QualityMultiplier(3) == 1.24");
            AssertNear(ShieldMath.QualityMultiplier(4), 1.24f, 1e-4f, "QualityMultiplier(4) clamps to 1.24");
            AssertNear(ShieldMath.QualityMultiplier(99), 1.24f, 1e-4f, "QualityMultiplier(99) clamps to 1.24");

            // 1b. Exact clamping & per-tier +5% / +10% / +15% curve for submarine shields & turret add-ons
            AssertNear(ShieldMath.SubmarineQualityBonusPerTier, 0.05f, 1e-4f, "SubmarineQualityBonusPerTier == 0.05");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(-5), 1.00f, 1e-4f, "SubmarineQualityMultiplier(-5) clamps to 1.00");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(-1), 1.00f, 1e-4f, "SubmarineQualityMultiplier(-1) clamps to 1.00");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(0), 1.00f, 1e-4f, "SubmarineQualityMultiplier(0) == 1.00");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(1), 1.05f, 1e-4f, "SubmarineQualityMultiplier(1) == 1.05");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(2), 1.10f, 1e-4f, "SubmarineQualityMultiplier(2) == 1.10");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(3), 1.15f, 1e-4f, "SubmarineQualityMultiplier(3) == 1.15");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(4), 1.15f, 1e-4f, "SubmarineQualityMultiplier(4) clamps to 1.15");
            AssertNear(ShieldMath.SubmarineQualityMultiplier(99), 1.15f, 1e-4f, "SubmarineQualityMultiplier(99) clamps to 1.15");

            // 2. Personal shield Max HP stacking multiplicatively with Fulgurium cell (+20%)
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Helios def exists");
            float heliosQ0 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: false, capacityUpgradeLevel: 0, itemQuality: 0);
            float heliosQ3 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: false, capacityUpgradeLevel: 0, itemQuality: 3);
            AssertNear(heliosQ3, heliosQ0 * 1.24f, 0.05f, "Personal shield Q3 MaxHp == 1.24x Q0");

            float heliosFulgQ0 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: true, capacityUpgradeLevel: 0, itemQuality: 0);
            float heliosFulgQ3 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: true, capacityUpgradeLevel: 0, itemQuality: 3);
            AssertNear(heliosFulgQ3, heliosFulgQ0 * 1.24f, 0.05f, "Personal shield Q3 stacks multiplicatively with Fulgurium cell");

            // 3. Submarine shield Max HP stacks Outpost Capacity upgrades (+12%/lvl; Lv.5 = 1.60x) multiplicatively with Quality (+5%/+10%/+15%)
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "Base 360 core def exists");
            float coreUpg5Q0 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 0);
            float coreUpg5Q1 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 1);
            float coreUpg5Q2 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 2);
            float coreUpg5Q3 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 3);
            AssertNear(coreUpg5Q0, coreDef.MaxHp * 1.60f * ShieldDefinitions.Settings.SubShieldHpScale, 0.1f, "Submarine shield Lv.5 Capacity Q0 == 1.60x");
            AssertNear(coreUpg5Q1, coreUpg5Q0 * 1.05f, 0.1f, "Submarine shield Lv.5 + Q1 stacks multiplicatively (1.05x)");
            AssertNear(coreUpg5Q2, coreUpg5Q0 * 1.10f, 0.1f, "Submarine shield Lv.5 + Q2 stacks multiplicatively (1.10x)");
            AssertNear(coreUpg5Q3, coreUpg5Q0 * 1.15f, 0.1f, "Submarine shield Lv.5 + Q3 stacks multiplicatively (1.15x)");
            AssertNear(
                ShieldDefinitions.GetEffectiveMaxHp(coreDef, false, 5, -2),
                coreUpg5Q0,
                0.01f,
                "Negative itemQuality clamps cleanly in GetEffectiveMaxHp");

            // 4. GetEffectiveQuality resolves regular Item.Quality vs TurretAddonQuality cleanly
            Assert(ShieldDefinitions.GetEffectiveQuality(null) == 0, "GetEffectiveQuality(null) == 0");
            var mockCoreItem = CreateTestItem(6101, ShieldDefinitions.IdSubCore360);
            var qComp = (Quality)RuntimeHelpers.GetUninitializedObject(typeof(Quality));
            typeof(Quality).GetField("qualityLevel", TestInstFlags)?.SetValue(qComp, 2);
            typeof(Item).GetField("qualityComponent", TestInstFlags)?.SetValue(mockCoreItem, qComp);
            RegisterMockComponent(mockCoreItem, qComp);
            var coreState = new ShieldRuntimeState(mockCoreItem, coreDef);
            Assert(ShieldDefinitions.GetEffectiveQuality(coreState) == 2, "GetEffectiveQuality reads non-addon Item.Quality (2)");

            var addonDef = RequireDef(ShieldDefinitions.IdTurretShieldAddonSmall);
            var hostTurret = CreateTestItem(6102, "coilgun");
            var addonState = new ShieldRuntimeState(hostTurret, addonDef) { TurretAddon = TurretAddonTier.Small, TurretAddonQuality = 3 };
            Assert(ShieldDefinitions.GetEffectiveQuality(addonState) == 3, "GetEffectiveQuality reads TurretAddonQuality (3) over host turret Q0");
            addonState.TurretAddonQuality = 99;
            Assert(addonState.TurretAddonQuality == 3 && ShieldDefinitions.GetEffectiveQuality(addonState) == 3, "TurretAddonQuality clamps high values to 3");
            addonState.TurretAddonQuality = -4;
            Assert(addonState.TurretAddonQuality == 0 && ShieldDefinitions.GetEffectiveQuality(addonState) == 0, "TurretAddonQuality clamps negative values to 0");
        }

        private static void TestProstheticWeaponQualityMultiplierNoDoubleDip()
        {
            // 1. Without XML <Quality> bonus (0), falls back cleanly to ShieldMath.QualityMultiplier(effectiveQuality)
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0f, -1), 1.00f, 1e-4f, "Weapon quality fallback Q(-1)");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0f, 0), 1.00f, 1e-4f, "Weapon quality fallback Q0");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0f, 1), 1.08f, 1e-4f, "Weapon quality fallback Q1");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0f, 2), 1.16f, 1e-4f, "Weapon quality fallback Q2");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0f, 3), 1.24f, 1e-4f, "Weapon quality fallback Q3");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0f, 7), 1.24f, 1e-4f, "Weapon quality fallback Q7 clamped");

            // 2. With XML <Quality> bonus present, uses (1 + xmlBonus) directly with ZERO double-dipping
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0.08f, 1), 1.08f, 1e-4f, "Weapon XML Q1 no double-dip");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0.16f, 2), 1.16f, 1e-4f, "Weapon XML Q2 no double-dip");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0.24f, 3), 1.24f, 1e-4f, "Weapon XML Q3 no double-dip");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(0.30f, 3), 1.30f, 1e-4f, "Weapon custom XML 0.30 respected without double-dip");

            // 3. Non-finite XML bonus safely falls back to ShieldMath.QualityMultiplier
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(float.NaN, 2), 1.16f, 1e-4f, "NaN xmlBonus falls back to Q2");
            AssertNear(ProstheticWeaponManager.ComputeWeaponQualityMultiplier(float.PositiveInfinity, 3), 1.24f, 1e-4f, "Inf xmlBonus falls back to Q3");

            // 4. End-to-end Blade & Arc damage scaling with Quality 3 (1.24x)
            var bladeQ0 = ProstheticWeaponManager.ComputeBladeStrikeParams(ProstheticWeaponManager.ProfileUranium, 1.0f, 1.0f);
            var bladeQ3 = ProstheticWeaponManager.ComputeBladeStrikeParams(ProstheticWeaponManager.ProfileUranium, 1.0f, ShieldMath.QualityMultiplier(3));
            AssertNear(bladeQ3.BurnDamage, bladeQ0.BurnDamage * 1.24f, 0.01f, "Blade Q3 burn scales 1.24x");
            AssertNear(bladeQ3.LacerationDamage, bladeQ0.LacerationDamage * 1.24f, 0.01f, "Blade Q3 laceration scales 1.24x");
            AssertNear(bladeQ3.ItemDamageBonus, bladeQ0.ItemDamageBonus * 1.24f, 0.01f, "Blade Q3 item damage scales 1.24x");

            var arcQ0 = ProstheticWeaponManager.ComputeArcDamageParams(true, ProstheticWeaponManager.ProfileUranium, 1.0f, 1.0f, isPrimary: true);
            var arcQ3 = ProstheticWeaponManager.ComputeArcDamageParams(true, ProstheticWeaponManager.ProfileUranium, 1.0f, ShieldMath.QualityMultiplier(3), isPrimary: true);
            AssertNear(arcQ3.ElectricShock, arcQ0.ElectricShock * 1.24f, 0.01f, "Arc Q3 overload shock scales 1.24x");
            AssertNear(arcQ3.InternalDamage, arcQ0.InternalDamage * 1.24f, 0.01f, "Arc Q3 overload internal damage scales 1.24x");
        }

        private static void TestQualityRechargeStackingAndShopTooltipFormatting()
        {
            // Submarine recharge upgrade (+15%/lvl) stacks with SubmarineQualityMultiplier (+5%/+10%/+15%); Personal Q3 = +24%
            float upgMult = ShieldMath.ComputeRechargeRateMultiplier(4, 0.15f); // 1.60x
            float subQ3Mult = ShieldMath.SubmarineQualityMultiplier(3);        // 1.15x
            float q3Mult = ShieldMath.QualityMultiplier(3);                    // 1.24x
            AssertNear(20f * upgMult, 32.0f, 0.05f, "Base Core Lv.4 Q0 Recharge == 32.0 HP/s");
            AssertNear(20f * upgMult * subQ3Mult, 36.8f, 0.05f, "Base Core Lv.4 Q3 Recharge == 36.8 HP/s");
            AssertNear(18f * q3Mult, 22.32f, 0.05f, "Personal Helios Q3 Recharge == 22.32 HP/s");

#if CLIENT
            // Vanilla-exact inline Quality.AddTooltipInfo bonus formatter across all craftable categories
            const string green = "144,238,144,255";
            string heliosTip = Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdHelios360, 3, green);
            Assert(heliosTip.Contains($"  ‖color:{green}‖+24%‖color:end‖", StringComparison.Ordinal) &&
                   heliosTip.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2,
                $"Personal shield Q3 emits 2 vanilla-formatted +24% lines (got: '{heliosTip}')");

            string domeTip = Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdSanctuaryDome, 2, green);
            Assert(domeTip.Contains($"  ‖color:{green}‖+16%‖color:end‖", StringComparison.Ordinal) &&
                   domeTip.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2,
                $"Sanctuary Dome Q2 emits 2 vanilla-formatted +16% lines (got: '{domeTip}')");

            string bladeArmTip = Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdAegisBladeArm, 3, green);
            Assert(bladeArmTip.Contains($"  ‖color:{green}‖+24%‖color:end‖", StringComparison.Ordinal) &&
                   bladeArmTip.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1,
                $"aegis_blade_arm Q3 emits 1 vanilla-formatted +24% damage line (got: '{bladeArmTip}')");

            string arcArmTip = Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdAegisArcArm, 1, green);
            Assert(arcArmTip.Contains($"  ‖color:{green}‖+8%‖color:end‖", StringComparison.Ordinal) &&
                   arcArmTip.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1,
                $"aegis_arc_arm Q1 emits 1 vanilla-formatted +8% damage line (got: '{arcArmTip}')");

            string subCoreTip = Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdSubCore360, 3, green);
            Assert(subCoreTip.Contains($"  ‖color:{green}‖+15%‖color:end‖", StringComparison.Ordinal) &&
                   subCoreTip.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2,
                $"subshield_core_360 Q3 emits 2 vanilla-formatted +15% lines (got: '{subCoreTip}')");

            string turretModTip = Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdTurretShieldModuleSmall, 2, green);
            Assert(turretModTip.Contains($"  ‖color:{green}‖+10%‖color:end‖", StringComparison.Ordinal) &&
                   turretModTip.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 2,
                $"bastion_turret_module_small Q2 emits 2 vanilla-formatted +10% lines (got: '{turretModTip}')");

            Assert(string.IsNullOrEmpty(Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdSubCapacitor, 3, green)),
                "subshield_capacitor emits no custom shield quality lines (native Condition only)");
            Assert(string.IsNullOrEmpty(Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdSubConsole, 3, green)),
                "subshield_console emits no custom shield quality lines (native Condition only)");
            Assert(string.IsNullOrEmpty(Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdAegisEnergyBlade, 3, green)),
                "aegis_energy_blade emits no duplicate custom quality lines (uses native XML StrikingPowerMultiplier)");
            Assert(string.IsNullOrEmpty(Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdAegisArcEmitter, 3, green)),
                "aegis_arc_emitter emits no duplicate custom quality lines (uses native XML FirepowerMultiplier)");
            Assert(string.IsNullOrEmpty(Client.PersonalShieldInputController.FormatQualityBonusLines(ShieldDefinitions.IdHelios360, 0, green)),
                "Quality 0 emits no custom quality lines");
            Assert(string.IsNullOrEmpty(Client.PersonalShieldInputController.FormatQualityBonusLines("wrench", 3, green)),
                "Non-Aegis item emits no custom quality lines");

            // BlueprintShopTooltipPatch pure formatting, idempotency, and null guards
            string learned = "This recipe has already been learned.";
            string unlearned = "This recipe has not been learned yet.";

            string withLearned = Client.BlueprintShopTooltipPatch.CombineTooltipWithBlueprintStatus(
                "Aegis Schematic", learned, unlearned, allUnlocked: true, colorHex: "76FF7A");
            Assert(withLearned == "Aegis Schematic\n‖color:76FF7A‖This recipe has already been learned.‖color:end‖",
                "Shop tooltip appends green learned status line");

            string withUnlearned = Client.BlueprintShopTooltipPatch.CombineTooltipWithBlueprintStatus(
                "Aegis Schematic", learned, unlearned, allUnlocked: false, colorHex: "FFD84A");
            Assert(withUnlearned == "Aegis Schematic\n‖color:FFD84A‖This recipe has not been learned yet.‖color:end‖",
                "Shop tooltip appends yellow unlearned status line");

            // Idempotency: never duplicate when status text is already present
            string dedupLearned = Client.BlueprintShopTooltipPatch.CombineTooltipWithBlueprintStatus(
                withLearned, learned, unlearned, allUnlocked: true, colorHex: "76FF7A");
            Assert(dedupLearned == withLearned, "Shop tooltip must not duplicate existing learned line");

            string dedupUnlearned = Client.BlueprintShopTooltipPatch.CombineTooltipWithBlueprintStatus(
                withUnlearned, learned, unlearned, allUnlocked: false, colorHex: "FFD84A");
            Assert(dedupUnlearned == withUnlearned, "Shop tooltip must not duplicate existing unlearned line");

            // Null / empty session & recipe guards
            Assert(!Client.BlueprintShopTooltipPatch.AreAllRecipesUnlocked(null, null, null), "Null recipes/session -> false");
            Assert(!Client.BlueprintShopTooltipPatch.AreAllRecipesUnlocked(Array.Empty<Identifier>(), null, null), "Empty recipes -> false");
            Assert(Client.BlueprintShopTooltipPatch.FormatBlueprintStatusSuffix("", "FFFFFF") == string.Empty, "Empty status text -> empty suffix");
#endif
        }

        private static void DummyBadParamNamePatch(Character __instance, float nonExistentParamName) { }
        private static void DummyBadParamTypePatch(Character __instance, string stun) { }

        private static void TestAllHarmonyTargetsResolveAndBindParameters()
        {
            const BindingFlags PatchMethodFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var distinctTargets = new HashSet<MethodInfo>();
            int totalHandlersValidated = 0;

            void VerifyHook(string label, MethodInfo? target, Type patchDeclaringType, params string[] patchMethodNames)
            {
                Assert(target != null, $"Harmony target lookup returned null for {label}");
                distinctTargets.Add(target!);
                Assert(patchMethodNames != null && patchMethodNames.Length > 0, $"No patch handlers listed for {label}");

                for (int i = 0; i < patchMethodNames!.Length; i++)
                {
                    string patchName = patchMethodNames[i];
                    MethodInfo? patchMethod = patchDeclaringType.GetMethod(patchName, PatchMethodFlags);
                    Assert(patchMethod != null, $"Patch handler {patchDeclaringType.Name}.{patchName} not found for {label}");
                    bool valid = Patches.HarmonyTargetResolver.ValidatePatchParameters(target!, patchMethod!, out string err);
                    Assert(valid, $"Harmony parameter binding failed for {label} -> {patchDeclaringType.Name}.{patchName}: {err}");
                    totalHandlersValidated++;
                }
            }

            // 1. AegisShieldsMod lifecycle hooks (4 distinct targets, 4 handlers)
            VerifyHook(
                "GameSession.Update(float)",
                AccessTools.Method(typeof(GameSession), nameof(GameSession.Update), new[] { typeof(float) }),
                typeof(AegisShieldsMod),
                "GameSessionUpdatePostfix");
            VerifyHook(
                "GameSession.StartRound(LevelData, bool, ...)",
                AegisShieldsMod.FindStartRoundMethod(),
                typeof(AegisShieldsMod),
                "GameSessionStartRoundPostfix");

            var endRoundMethods = Patches.HarmonyTargetResolver.FindAllDeclaredMethods(
                typeof(GameSession),
                nameof(GameSession.EndRound),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert(endRoundMethods.Count > 0, "GameSession.EndRound must resolve at least 1 overload");
            for (int i = 0; i < endRoundMethods.Count; i++)
            {
                VerifyHook(
                    $"GameSession.EndRound[{i}]",
                    endRoundMethods[i],
                    typeof(AegisShieldsMod),
                    "GameSessionEndRoundPostfix");
            }

            VerifyHook(
                "Submarine.Unload()",
                AccessTools.Method(typeof(Submarine), nameof(Submarine.Unload), Type.EmptyTypes),
                typeof(AegisShieldsMod),
                "SubmarineUnloadPostfix");

            // 2. ShieldStateStore persistence hooks (2 distinct targets, 2 handlers)
            VerifyHook(
                "Item.Save(XElement)",
                AccessTools.Method(typeof(Item), nameof(Item.Save), new[] { typeof(XElement) }),
                typeof(ShieldStateStore),
                "ItemSavePostfix");
            VerifyHook(
                "Item.Load(ContentXElement, Submarine, IdRemap, ...)",
                ShieldStateStore.FindItemLoadMethod(),
                typeof(ShieldStateStore),
                "ItemLoadPostfix");

            // 3. PersonalDamagePatches hooks (10 distinct targets, 12 handlers)
            MethodInfo? damageLimbTarget = Patches.PersonalDamagePatches.FindDamageLimbMethod();
            VerifyHook(
                "Character.ApplyAttack(...)",
                Patches.PersonalDamagePatches.FindApplyAttackMethod(),
                typeof(Patches.PersonalDamagePatches),
                "ApplyAttackPrefix", "ApplyAttackFinalizer");
            VerifyHook(
                "Character.DamageLimb(...)",
                damageLimbTarget,
                typeof(Patches.PersonalDamagePatches),
                "DamageLimbPrefix");
            VerifyHook(
                "MeleeWeapon.HandleImpact(Fixture)",
                AccessTools.Method(typeof(MeleeWeapon), "HandleImpact", new[] { typeof(Fixture) }),
                typeof(Patches.PersonalDamagePatches),
                "MeleeWeaponHandleImpactPostfix");
            VerifyHook(
                "MeleeWeapon.Update(float, Camera)",
                AccessTools.Method(typeof(MeleeWeapon), nameof(MeleeWeapon.Update), new[] { typeof(float), typeof(Camera) }),
                typeof(Patches.PersonalDamagePatches),
                "MeleeWeaponUpdatePrefix", "MeleeWeaponUpdatePostfix");
            VerifyHook(
                "AnimController.UpdateAnimationsAfterPhysicsStep()",
                Patches.PersonalDamagePatches.FindAnimUpdateAfterPhysicsMethod(),
                typeof(Patches.PersonalDamagePatches),
                "AnimControllerUpdateAfterPhysicsPostfix");
            VerifyHook(
                "Character.ApplyMovementLimits(Vector2, float)",
                Patches.PersonalDamagePatches.FindApplyMovementLimitsMethod(),
                typeof(Patches.PersonalDamagePatches),
                "ApplyMovementLimitsPostfix");
            VerifyHook(
                "Propulsion.Use(float, Character)",
                Patches.PersonalDamagePatches.FindPropulsionUseMethod(),
                typeof(Patches.PersonalDamagePatches),
                "PropulsionUsePrefix");
            VerifyHook(
                "CharacterInventory.CanBePutInSlot(Item, int, bool, bool)",
                Patches.PersonalDamagePatches.FindCanBePutInSlotMethod(),
                typeof(Patches.PersonalDamagePatches),
                "CharacterInventoryCanBePutInSlotPostfix");
            VerifyHook(
                "RangedWeapon.Use(float, Character)",
                Patches.PersonalDamagePatches.FindRangedWeaponUseMethod(),
                typeof(Patches.PersonalDamagePatches),
                "RangedWeaponUsePostfix");
            VerifyHook(
                "RangedWeapon.FindProjectile(bool)",
                Patches.PersonalDamagePatches.FindRangedWeaponFindProjectileMethod(),
                typeof(Patches.PersonalDamagePatches),
                "RangedWeaponFindProjectilePrefix");
            VerifyHook(
                "MeleeWeapon.Use(float, Character)",
                Patches.PersonalDamagePatches.FindMeleeWeaponUseMethod(),
                typeof(Patches.PersonalDamagePatches),
                "MeleeWeaponUsePrefix");
            VerifyHook(
                "StatusEffect.Apply(float, Entity, IReadOnlyList<ISerializableEntity>, Vector2?)",
                Patches.PersonalDamagePatches.FindStatusEffectApplyMethod(),
                typeof(Patches.PersonalDamagePatches),
                "StatusEffectApplyPrefix", "StatusEffectApplyFinalizer");

            // 4. SubmarineShieldManager hooks (10 Client / 11 Server distinct targets, 12 Client / 14 Server handlers)
            VerifyHook(
                "Powered.GetCurrentPowerConsumption(Connection)",
                AccessTools.Method(typeof(Powered), nameof(Powered.GetCurrentPowerConsumption), new[] { typeof(Connection) }),
                typeof(SubmarineShieldManager),
                "PoweredGetConsumptionPostfix");
            VerifyHook(
                "ConnectionPanel.ReceiveSignal(Signal, Connection)",
                AccessTools.Method(typeof(ConnectionPanel), nameof(ConnectionPanel.ReceiveSignal), new[] { typeof(Signal), typeof(Connection) }),
                typeof(SubmarineShieldManager),
                "ConnectionPanelReceiveSignalPostfix");
            VerifyHook(
                "CustomInterface.ReceiveSignal(Signal, Connection)",
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.ReceiveSignal), new[] { typeof(Signal), typeof(Connection) }),
                typeof(SubmarineShieldManager),
                "CustomInterfaceReceiveSignalPrefix");
            VerifyHook(
                "CustomInterface.TickBoxToggled(CustomInterfaceElement, bool)",
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.TickBoxToggled), new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(bool) }),
                typeof(SubmarineShieldManager),
                "CustomInterfaceTickBoxPostfix");
            VerifyHook(
                "CustomInterface.ButtonClicked(CustomInterfaceElement, Character)",
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.ButtonClicked), new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(Character) }),
                typeof(SubmarineShieldManager),
                "CustomInterfaceButtonPostfix");
            VerifyHook(
                "Gap.GetWaterFlowFromOutside(Hull, float, ...)",
                SubmarineShieldManager.FindGapWaterFlowMethod(),
                typeof(SubmarineShieldManager),
                "GapGetWaterFlowPostfix");
            VerifyHook(
                "Gap.UpdateRoomToOut(float, Hull)",
                AccessTools.Method(typeof(Gap), "UpdateRoomToOut", new[] { typeof(float), typeof(Hull) }),
                typeof(SubmarineShieldManager),
                "GapUpdateRoomToOutPrefix", "GapUpdateRoomToOutFinalizer");
            VerifyHook(
                "Hull.set_LethalPressure",
                AccessTools.PropertySetter(typeof(Hull), nameof(Hull.LethalPressure)),
                typeof(SubmarineShieldManager),
                "HullSetLethalPressurePrefix");
#if SERVER
            VerifyHook(
                "CustomInterface.ServerEventRead(IReadMessage, Client)",
                Patches.HarmonyTargetResolver.FindMethodByPrefix(
                    typeof(CustomInterface),
                    nameof(CustomInterface.ServerEventRead),
                    new[] { typeof(IReadMessage), typeof(Barotrauma.Networking.Client) },
                    preferredExactLength: 2),
                typeof(SubmarineShieldManager),
                "CustomInterfaceServerEventReadPrefix", "CustomInterfaceServerEventReadFinalizer");
#endif
            VerifyHook(
                "Controller.Pick(Character)",
                AccessTools.Method(typeof(Controller), nameof(Controller.Pick), new[] { typeof(Character) }),
                typeof(SubmarineShieldManager),
                "ControllerPickPrefix", "ControllerPickPostfix");
            VerifyHook(
                "Submarine.FlipX(List<Submarine>)",
                AccessTools.Method(typeof(Submarine), nameof(Submarine.FlipX), new[] { typeof(List<Submarine>) }),
                typeof(SubmarineShieldManager),
                "SubmarineFlipXPostfix");

            // 5. SubmarineDamagePatches hooks (9 distinct targets, 14 handlers)
            VerifyHook(
                "Structure.AddDamage(int, float, Character, ...)",
                Patches.SubmarineDamagePatches.FindStructureAddDamageIndexMethod(),
                typeof(Patches.SubmarineDamagePatches),
                "StructureAddDamageIndexPrefix");
            VerifyHook(
                "Structure.AddDamage(Character, Vector2, Attack, Vector2, float, ...)",
                Patches.SubmarineDamagePatches.FindStructureAddDamageAttackMethod(),
                typeof(Patches.SubmarineDamagePatches),
                "StructureAddDamageAttackPrefix", "AttackMultiplierFinalizer");
            VerifyHook(
                "Item.AddDamage(Character, Vector2, Attack, Vector2, float, ...)",
                Patches.SubmarineDamagePatches.FindItemAddDamageMethod(),
                typeof(Patches.SubmarineDamagePatches),
                "ItemAddDamagePrefix", "AttackMultiplierFinalizer");
            VerifyHook(
                "Explosion.Explode(Vector2, Entity, Character, ...)",
                Patches.SubmarineDamagePatches.FindExplosionExplodeMethod(),
                typeof(Patches.SubmarineDamagePatches),
                "ExplosionExplodePrefix", "ExplosionExplodeFinalizer");
            VerifyHook(
                "Explosion.DamageCharacters(Vector2, Attack, float, Entity, Character, float, ...)",
                Patches.SubmarineDamagePatches.FindExplosionDamageCharactersMethod(),
                typeof(Patches.SubmarineDamagePatches),
                "ExplosionDamageCharactersPrefix", "ExplosionDamageCharactersFinalizer");
            VerifyHook(
                "Item.set_Condition",
                AccessTools.PropertySetter(typeof(Item), nameof(Item.Condition)),
                typeof(Patches.SubmarineDamagePatches),
                "ItemSetConditionPrefix");
            VerifyHook(
                "PowerContainer.set_Charge",
                AccessTools.PropertySetter(typeof(PowerContainer), nameof(PowerContainer.Charge)),
                typeof(Patches.SubmarineDamagePatches),
                "PowerContainerSetChargePrefix");
            VerifyHook(
                "Item.ApplyStatusEffects(ActionType, float, Character, Limb, ...)",
                Patches.SubmarineDamagePatches.FindItemApplyStatusEffectsMethod(),
                typeof(Patches.SubmarineDamagePatches),
                "ItemApplyStatusEffectsPrefix");
            VerifyHook(
                "SubmarineBody.UpdateDepthDamage(float)",
                AccessTools.Method(typeof(SubmarineBody), "UpdateDepthDamage", new[] { typeof(float) }),
                typeof(Patches.SubmarineDamagePatches),
                "SubmarineBodyUpdateDepthDamagePrefix", "SubmarineBodyUpdateDepthDamageFinalizer");

            // 6. ProjectileInterceptPatches hooks (5 distinct targets, 6 handlers)
            VerifyHook(
                "Projectile.Launch(Character, Vector2, float, float, float, ...)",
                Patches.ProjectileInterceptPatches.FindProjectileLaunchMethod(),
                typeof(Patches.ProjectileInterceptPatches),
                "ProjectileLaunchPrefix");
            VerifyHook(
                "Projectile.Use(Character, float, ...)",
                Patches.ProjectileInterceptPatches.FindProjectileUseMethod(),
                typeof(Patches.ProjectileInterceptPatches),
                "ProjectileUsePrefix");
            VerifyHook(
                "Projectile.DoLaunch(Vector2)",
                AccessTools.Method(typeof(Projectile), "DoLaunch", new[] { typeof(Vector2) }),
                typeof(Patches.ProjectileInterceptPatches),
                "ProjectileDoLaunchPostfix");
            VerifyHook(
                "Projectile.Update(float, Camera)",
                AccessTools.Method(typeof(Projectile), nameof(Projectile.Update), new[] { typeof(float), typeof(Camera) }),
                typeof(Patches.ProjectileInterceptPatches),
                "ProjectileUpdatePrefix");
            VerifyHook(
                "Projectile.DoHitscan(Vector2)",
                AccessTools.Method(typeof(Projectile), "DoHitscan", new[] { typeof(Vector2) }),
                typeof(Patches.ProjectileInterceptPatches),
                "ProjectileDoHitscanPrefix", "ProjectileDoHitscanFinalizer");

            // 7. ExteriorMountPatches hooks (6 distinct targets, 9 handlers on Client & Server)
            VerifyHook(
                "Holdable.CanBeAttached(Character, bool, ...)",
                Patches.ExteriorMountPatches.FindCanBeAttachedDirectMethod(),
                typeof(Patches.ExteriorMountPatches),
                "CanBeAttachedPostfix");
            VerifyHook(
                "Holdable.CanBeAttached(Character, ref IEnumerable<Item>, ...)",
                Patches.ExteriorMountPatches.FindCanBeAttachedOverlapMethod(),
                typeof(Patches.ExteriorMountPatches),
                "CanBeAttachedPostfix");
            VerifyHook(
                "Holdable.CanBeDeattached()",
                AccessTools.Method(typeof(Holdable), nameof(Holdable.CanBeDeattached), Type.EmptyTypes),
                typeof(Patches.ExteriorMountPatches),
                "CanBeDeattachedPostfix");
            VerifyHook(
                "Holdable.AttachToWall()",
                AccessTools.Method(typeof(Holdable), nameof(Holdable.AttachToWall), Type.EmptyTypes),
                typeof(Patches.ExteriorMountPatches),
                "AttachToWallPrefix", "AttachToWallPostfix");
            VerifyHook(
                "Holdable.Use(float, Character)",
                Patches.ExteriorMountPatches.FindHoldableUseMethod(),
                typeof(Patches.ExteriorMountPatches),
                "HoldableUsePrefix", "HoldableUseFinalizer");
#if CLIENT
            VerifyHook(
                "Holdable.ClientEventRead(IReadMessage, float)",
                Patches.ExteriorMountPatches.FindClientEventReadMethod(),
                typeof(Patches.ExteriorMountPatches),
                "ClientEventReadPrefix", "ClientEventReadFinalizer");
#elif SERVER
            VerifyHook(
                "Holdable.ServerEventRead(IReadMessage, Client)",
                Patches.ExteriorMountPatches.FindServerEventReadMethod(),
                typeof(Patches.ExteriorMountPatches),
                "ServerEventReadPrefix", "ServerEventReadFinalizer");
#endif

#if CLIENT
            // 8. Client-only renderer, sonar, HUD & settings hooks (13 distinct targets, 13 handlers)
            VerifyHook(
                "LightManager.DebugDrawVertices(SpriteBatch)",
                AccessTools.Method(typeof(LightManager), nameof(LightManager.DebugDrawVertices), new[] { typeof(SpriteBatch) }),
                typeof(Client.ShieldWorldRenderer),
                "LightManagerDebugDrawVerticesPostfix");
            VerifyHook(
                "CharacterHUD.Draw(SpriteBatch, Character, Camera)",
                AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Draw), new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) }),
                typeof(Client.ShieldWorldRenderer),
                "CharacterHudDrawPostfix");
            VerifyHook(
                "Item.Draw(SpriteBatch, bool, bool, Color?, float?, ...)",
                Client.ShieldWorldRenderer.FindItemDrawMethod(),
                typeof(Client.ShieldWorldRenderer),
                "ItemDrawPostfix");
            VerifyHook(
                "Sonar.DrawSonar(SpriteBatch, Rectangle)",
                AccessTools.Method(typeof(Sonar), "DrawSonar", new[] { typeof(SpriteBatch), typeof(Rectangle) }),
                typeof(Client.ShieldSonarOverlay),
                "DrawSonarPostfix");
            VerifyHook(
                "CustomInterface.CreateGUI()",
                AccessTools.Method(typeof(CustomInterface), "CreateGUI", Type.EmptyTypes),
                typeof(Client.ShieldInterfaceHud),
                "CreateGuiPostfix");
            VerifyHook(
                "CustomInterface.UpdateHUDComponentSpecific(Character, float, Camera)",
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) }),
                typeof(Client.ShieldInterfaceHud),
                "UpdateHudPostfix");
            VerifyHook(
                "Controller.DrawHUD(SpriteBatch, Character)",
                AccessTools.Method(typeof(Controller), nameof(Controller.DrawHUD), new[] { typeof(SpriteBatch), typeof(Character) }),
                typeof(Client.ShieldInterfaceHud),
                "ControllerDrawHudPostfix");
            VerifyHook(
                "Holdable.DrawHUD(SpriteBatch, Character)",
                AccessTools.Method(typeof(Holdable), nameof(Holdable.DrawHUD), new[] { typeof(SpriteBatch), typeof(Character) }),
                typeof(Client.ShieldInterfaceHud),
                "HoldableDrawHudPostfix");
            VerifyHook(
                "ItemPrefab.GetTooltip(Character)",
                Client.BlueprintShopTooltipPatch.FindItemPrefabGetTooltipMethod(),
                typeof(Client.BlueprintShopTooltipPatch),
                "ItemPrefabGetTooltipPostfix");
            VerifyHook(
                "SettingsMenu.CreateControlsTab()",
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.CreateControlsTab), Type.EmptyTypes),
                typeof(Client.PersonalShieldInputController),
                "SettingsMenuCreateControlsTabPostfix");
            VerifyHook(
                "SettingsMenu.ApplyInstalledModChanges()",
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.ApplyInstalledModChanges), Type.EmptyTypes),
                typeof(Client.PersonalShieldInputController),
                "SettingsMenuApplyInstalledModChangesPostfix");
            VerifyHook(
                "SettingsMenu.SelectTab(SettingsMenu.Tab)",
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.SelectTab), new[] { typeof(SettingsMenu.Tab) }),
                typeof(Client.PersonalShieldInputController),
                "SettingsMenuSelectTabPostfix");
            VerifyHook(
                "SettingsMenu.Close()",
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.Close), Type.EmptyTypes),
                typeof(Client.PersonalShieldInputController),
                "SettingsMenuClosePostfix");
            VerifyHook(
                "Quality.AddTooltipInfo(ref LocalizedString, ref LocalizedString)",
                AccessTools.Method(typeof(Quality), nameof(Quality.AddTooltipInfo), new[] { typeof(LocalizedString).MakeByRefType(), typeof(LocalizedString).MakeByRefType() }),
                typeof(Client.PersonalShieldInputController),
                "QualityAddTooltipInfoPostfix");

            Assert(distinctTargets.Count == 62, $"Expected 62 distinct Client Harmony target methods, validated {distinctTargets.Count}");
            Assert(totalHandlersValidated == 76, $"Expected 76 Client Harmony patch handlers, validated {totalHandlersValidated}");
#else
            Assert(distinctTargets.Count == 49, $"Expected 49 distinct Server Harmony target methods, validated {distinctTargets.Count}");
            Assert(totalHandlersValidated == 64, $"Expected 64 Server Harmony patch handlers, validated {totalHandlersValidated}");
#endif

            // Negative validator checks: confirm misspelled parameter name and incompatible type are rejected
            MethodInfo badNameMethod = typeof(SelfTests).GetMethod(nameof(DummyBadParamNamePatch), PatchMethodFlags)!;
            MethodInfo badTypeMethod = typeof(SelfTests).GetMethod(nameof(DummyBadParamTypePatch), PatchMethodFlags)!;
            Assert(!Patches.HarmonyTargetResolver.ValidatePatchParameters(damageLimbTarget!, badNameMethod, out _),
                "ValidatePatchParameters must reject misspelled parameter names");
            Assert(!Patches.HarmonyTargetResolver.ValidatePatchParameters(damageLimbTarget!, badTypeMethod, out _),
                "ValidatePatchParameters must reject incompatible parameter types");
        }
    }
}

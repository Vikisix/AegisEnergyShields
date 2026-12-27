using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    public static partial class SelfTests
    {
        private static void TestDouble360Stacking()
        {
            var heliosState = CreateTestShieldState(ShieldDefinitions.IdHelios360, isEnabled: true);
            var vanguardState = CreateTestShieldState(ShieldDefinitions.IdVanguardHarness, isEnabled: true);
            var pair = new List<ShieldRuntimeState> { heliosState, vanguardState };

            // Default: double-360 disallowed -> Helios (priority 1) disabled, Vanguard (priority 2) active
            PersonalShieldManager.EvaluatePersonalStacking(pair, allowDouble360: false, out var disabled);
            Assert(ReferenceEquals(disabled, heliosState), "Lower-priority Helios should be disabled");
            Assert(heliosState.IsInterferenceDisabled, "Helios InterferenceDisabled=true");
            Assert(!vanguardState.IsInterferenceDisabled, "Vanguard InterferenceDisabled=false");

            // Server override AllowDouble360Stacking=true -> both active
            PersonalShieldManager.EvaluatePersonalStacking(pair, allowDouble360: true, out var disabledOverride);
            Assert(disabledOverride == null, "No shield disabled when AllowDouble360Stacking=true");
            Assert(!heliosState.IsInterferenceDisabled && !vanguardState.IsInterferenceDisabled, "Both shields enabled");

            // Also verify Vanguard Phase Discharge friendly-fire targeting parity (invoked here while SelfTests.cs stays untouched)
            TestVanguardPhaseDischargeFriendlyFireVanillaParity();
        }

        private static void TestAfflictionClassification()
        {
            // Survival afflictions bypassed
            Assert(ShieldDefinitions.IsBypassedAffliction("oxygenlow"), "oxygenlow bypassed");
            Assert(ShieldDefinitions.IsBypassedAffliction("pressure"), "pressure bypassed");
            Assert(ShieldDefinitions.IsBypassedAffliction("radiationsickness"), "radiation bypassed");
            Assert(ShieldDefinitions.IsBypassedAffliction("poison"), "poison bypassed");
            Assert(ShieldDefinitions.IsBypassedAffliction("huskinfection"), "husk bypassed");
            Assert(ShieldDefinitions.IsBypassedAffliction("bloodloss"), "bloodloss bypassed");
            Assert(ShieldDefinitions.IsBypassedAffliction("organdamage"), "organdamage bypassed");

            // Combat afflictions NOT bypassed
            Assert(!ShieldDefinitions.IsBypassedAffliction("gunshotwound"), "gunshotwound absorbed");
            Assert(!ShieldDefinitions.IsBypassedAffliction("bitewounds"), "bitewounds absorbed");
            Assert(!ShieldDefinitions.IsBypassedAffliction("lacerations"), "lacerations absorbed");
            Assert(!ShieldDefinitions.IsBypassedAffliction("blunttrauma"), "blunttrauma absorbed");
            Assert(!ShieldDefinitions.IsBypassedAffliction("explosiondamage"), "explosiondamage absorbed");

            // EMP & energy detection
            Assert(ShieldDefinitions.IsEmpAffliction("emp"), "emp detected");
            Assert(ShieldDefinitions.IsEnergyAffliction("burn"), "burn detected as energy");
        }

        private static void TestDefinitionsCompleteness()
        {
            string[] expected =
            {
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit,
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdTurretShieldAddonSmall,
                ShieldDefinitions.IdTurretShieldAddonLarge,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubBreachSeal,
                ShieldDefinitions.IdSubPhaseEmp
            };

            foreach (string id in expected)
            {
                var def = RequireDef(id);
                Assert(def.MaxHp > 0f, $"{id} MaxHp must be > 0");
                Assert(def.ArcWidthDegrees > 0f && def.ArcWidthDegrees <= 360f, $"{id} ArcWidthDegrees valid");
                Assert(def.RechargeRate > 0f, $"{id} RechargeRate must be > 0");
            }

            var combatSuit = RequireDef(ShieldDefinitions.IdAegisCombatDivingSuit);
            Assert(combatSuit.Category == ShieldCategory.Personal360 && combatSuit.Slot == "OuterClothes", "Combat diving suit Personal360/OuterClothes");
            AssertNear(combatSuit.MaxHp, 140f, 1e-4f, "Combat diving suit MaxHp == 140");
            AssertNear(combatSuit.EmergencyPressureProtectionMeters, 6000f, 1e-4f, "Combat diving suit pressure boost == 6000m");
            Assert(combatSuit.UnderwaterSealed, "Combat diving suit UnderwaterSealed == true");
            Assert(combatSuit.InterferencePriority == 2, "Combat diving suit InterferencePriority == 2");
            AssertNear(combatSuit.FrontEfficiencyMultiplier, 1.0f, 1e-4f, "Combat diving suit has no frontal reduction");
            AssertNear(combatSuit.PhaseDischargeRadiusPx, 0f, 1e-4f, "Combat diving suit has no phase discharge");

            var abyssSuit = RequireDef(ShieldDefinitions.IdAegisAbyssDivingSuit);
            Assert(abyssSuit.Category == ShieldCategory.Personal360 && abyssSuit.Slot == "OuterClothes", "Abyssal diving suit Personal360/OuterClothes");
            AssertNear(abyssSuit.MaxHp, 220f, 1e-4f, "Abyssal diving suit MaxHp == 220");
            AssertNear(abyssSuit.FrontArcDegrees, 180f, 1e-4f, "Abyssal diving suit FrontArcDegrees == 180");
            AssertNear(abyssSuit.FrontEfficiencyMultiplier, 0.75f, 1e-4f, "Abyssal diving suit FrontEfficiencyMultiplier == 0.75");
            AssertNear(abyssSuit.EmpMultiplier, 2.75f, 1e-4f, "Abyssal diving suit EmpMultiplier == 2.75");
            AssertNear(abyssSuit.EmergencyPressureProtectionMeters, 7000f, 1e-4f, "Abyssal diving suit pressure boost == 7000m");
            Assert(abyssSuit.UnderwaterSealed, "Abyssal diving suit UnderwaterSealed == true");
            Assert(abyssSuit.InterferencePriority == 2, "Abyssal diving suit InterferencePriority == 2");
            AssertNear(abyssSuit.PhaseDischargeRadiusPx, 0f, 1e-4f, "Abyssal diving suit has no phase discharge");
        }

        private static void TestBug1NoFalseRechargingWithoutBattery()
        {
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);

            // Fresh personal shield equipped with NO battery: HasPower=false, full HP retained (no artificial decay to 0)
            var helios = CreateTestShieldState(ShieldDefinitions.IdHelios360, isEnabled: true, hasPower: false);
            Assert(helios.GetStatusKind() == ShieldStatusKind.NoBattery, "Unpowered Helios must report NoBattery");
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(helios), "Unpowered Helios must not absorb hits even at full HP");

            // Even if partially depleted with delay=0 and no battery, must NEVER show Recharging
            helios.CurrentHp = helios.MaxHp * 0.4f;
            helios.RechargeDelayTimer = 0f;
            Assert(helios.GetStatusKind() == ShieldStatusKind.NoBattery, "Depleted unpowered Helios must report NoBattery, not Recharging");

            // Same check for Aegis-IV and Vanguard
            var aegis = CreateTestShieldState(ShieldDefinitions.IdAegisDirectional, isEnabled: true, hasPower: false, currentHp: 50f);
            var vanguard = CreateTestShieldState(ShieldDefinitions.IdVanguardHarness, isEnabled: true, hasPower: false, currentHp: 100f);
            Assert(aegis.GetStatusKind() == ShieldStatusKind.NoBattery, "Unpowered Aegis-IV must report NoBattery");
            Assert(vanguard.GetStatusKind() == ShieldStatusKind.NoBattery, "Unpowered Vanguard must report NoBattery");

            // MP sync round-trip preserves HasPower=false via bit 10 even when CurrentHp == MaxHp
            helios.CurrentHp = helios.MaxHp;
            ushort packedNoPower = helios.PackStateFlags();
            Assert((packedNoPower & (1 << 10)) != 0, "Bit 10 (NoPower) must be set when HasPower=false");
            var rx = new ShieldRuntimeState(null!, heliosDef);
            rx.ApplySyncedState(helios.MaxHp, helios.MaxHp, packedNoPower, 0f, 0f, 0f, -1f, 1.0f);
            Assert(!rx.HasPower, "Synced client must preserve HasPower=false when bit 10 is set");
            Assert(rx.GetStatusKind() == ShieldStatusKind.NoBattery, "Synced client unpowered Helios must report NoBattery");

            // Inserting a fresh battery restores Online immediately without false 0->100% recharge
            helios.HasPower = true;
            Assert(helios.GetStatusKind() == ShieldStatusKind.Online, "Powered full-HP Helios must report Online");
        }

        private static void TestBug2HeliosBeltInterferenceAndNoBattery()
        {
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);
            Assert(heliosDef.Slot.Equals("Bag", StringComparison.OrdinalIgnoreCase), "Helios slot must be Bag");

            var helios = CreateTestShieldState(ShieldDefinitions.IdHelios360, isEnabled: true, hasPower: false);
            var vanguard = CreateTestShieldState(ShieldDefinitions.IdVanguardHarness, isEnabled: true, hasPower: true);

            // Wearing Helios alone without battery -> NoBattery
            Assert(helios.GetStatusKind() == ShieldStatusKind.NoBattery, "Helios without battery must report NoBattery");

            // Wearing Helios + Vanguard with Double-360 disallowed -> Helios reports Interference (not generic Off)
            helios.HasPower = true;
            var pair = new List<ShieldRuntimeState> { helios, vanguard };
            PersonalShieldManager.EvaluatePersonalStacking(pair, allowDouble360: false, out var disabled);
            Assert(ReferenceEquals(disabled, helios), "Helios must be lower-priority disabled shield");
            Assert(helios.IsInterferenceDisabled, "Helios IsInterferenceDisabled must be true");
            Assert(helios.GetStatusKind() == ShieldStatusKind.Interference, "Interference-disabled Helios must report ShieldStatusKind.Interference");
            Assert(vanguard.GetStatusKind() == ShieldStatusKind.Online, "Higher-priority Vanguard must remain Online");

            // Network flag sync preserves Interference status
            ushort packed = helios.PackStateFlags();
            var rx = new ShieldRuntimeState(null!, heliosDef);
            rx.ApplySyncedState(helios.CurrentHp, helios.MaxHp, packed, 0f, 0f, 0f, -1f, 1.0f);
            Assert(rx.IsInterferenceDisabled, "Synced Helios must retain IsInterferenceDisabled");
            Assert(rx.GetStatusKind() == ShieldStatusKind.Interference, "Synced Helios must report Interference");

            // Manually turned OFF -> Off
            helios.IsEnabled = false;
            Assert(helios.GetStatusKind() == ShieldStatusKind.Off, "Manually disabled Helios must report Off");
        }

        private static void TestBug4DomeRadiusPowerScaleClampingAndQuantization()
        {
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);

            // Starts OFF by default with 100..280 px adjustable radius bounds (default 180 px)
            Assert(!domeDef.DefaultEnabled, "sanctuary_dome_projector must default to DefaultEnabled=false");
            AssertNear(domeDef.RadiusPx, 180f, 0.01f, "Dome default RadiusPx");
            AssertNear(domeDef.MinRadiusPx, 100f, 0.01f, "Dome MinRadiusPx");
            AssertNear(domeDef.MaxRadiusPx, 280f, 0.01f, "Dome MaxRadiusPx");

            var dome = new ShieldRuntimeState(null!, domeDef);
            Assert(!dome.IsEnabled, "Fresh Sanctuary Dome runtime state must start OFF");
            AssertNear(dome.DomeRadiusPx, 180f, 0.01f, "Fresh Sanctuary Dome radius must default to 180 px");
            Assert(dome.GetStatusKind() == ShieldStatusKind.Off, "Fresh Sanctuary Dome status must be Off");

            // Enabled unwired dome without battery -> NoBattery
            dome.IsEnabled = true;
            dome.HasPower = false;
            dome.LastVoltage = 0f;
            dome.LivePowerDemandKw = 0f;
            Assert(dome.GetStatusKind() == ShieldStatusKind.NoBattery, "Unwired unpowered enabled dome must report NoBattery");

            // Non-linear radius power scaling: clamp((max(60, r) / 180)^1.5, 0.70, 2.25)
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(180f), 1.00f, 0.001f, "180px scale = 1.00x");
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(100f), 0.70f, 0.001f, "100px clamps to 0.70x");
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(280f), MathF.Pow(280f / 180f, 1.5f), 0.005f, "280px scale ~1.94x");
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(600f), 2.25f, 0.001f, "600px clamps to 2.25x");
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(float.NaN), 1.00f, 0.001f, "NaN radius scale -> 1.00x");

            // ShieldControlOp.SetDomeRadius clamping [100..280]
            Assert((byte)ShieldControlOp.SetDomeRadius == 9, "SetDomeRadius op code must be 9");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetDomeRadius, 40f), 100f, 0.01f, "Low radius clamps to 100");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetDomeRadius, 180f), 180f, 0.01f, "Default radius 180 preserved");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetDomeRadius, 240f), 240f, 0.01f, "240 px radius preserved");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetDomeRadius, 500f), 280f, 0.01f, "High radius clamps to 280");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetDomeRadius, float.NaN), 180f, 0.01f, "NaN radius clamps to 180");

            // Byte quantization round-trip (<0.75 px error across 100..280 px)
            float[] radii = { 100f, 120f, 150f, 180f, 220f, 250f, 280f };
            foreach (float r in radii)
            {
                byte q = ShieldRuntimeState.QuantizeDomeRadius(r);
                float deq = ShieldRuntimeState.DequantizeDomeRadius(q);
                AssertNear(deq, r, 0.75f, $"DomeRadius quantization round-trip ({r})");
            }
            Assert(ShieldRuntimeState.QuantizeDomeRadius(20f) == 0, "Sub-min radius quantizes to 0");
            Assert(ShieldRuntimeState.QuantizeDomeRadius(999f) == 255, "Super-max radius quantizes to 255");
        }

        private static void TestBug7DirectionalAimFlagsBit9AndIdleDrainZero()
        {
            var bucklerDef = RequireDef(ShieldDefinitions.IdAegisDirectional);
            var prostDef = RequireDef(ShieldDefinitions.IdAegisProsthetic);

            // Both directional personal shields require right-click aim to project
            Assert(bucklerDef.AutoActivateOnAim, "aegis_directional_shield must have AutoActivateOnAim=true");
            Assert(prostDef.AutoActivateOnAim, "aegis_prosthetic_arm must have AutoActivateOnAim=true");
            Assert(!ShieldControlDispatcher.IsCharacterAiming(null), "IsCharacterAiming(null) must return false");

            // Retracted (IsAimProjecting=false): ZERO idle drain, cannot absorb hits, bit 9 = 0
            var buckler = CreateTestShieldState(ShieldDefinitions.IdAegisDirectional, isEnabled: true, hasPower: true);
            buckler.IsAimProjecting = false;
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(buckler), "Retracted Aegis-IV must not absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(buckler), 0f, 1e-4f, "Retracted Aegis-IV idle drain must be 0");
            ushort flagsRetracted = buckler.PackStateFlags();
            Assert((flagsRetracted & (1 << 9)) == 0, "Bit 9 must be 0 when IsAimProjecting=false");

            // Depleted retracted shield STILL recharges after delay
            var rechStep = ShieldMath.StepRechargeState(buckler.MaxHp * 0.5f, buckler.MaxHp, 0f, 0f, 0f, bucklerDef.RechargeRate, 100f, 1.0f);
            Assert(rechStep.HpRestored > 15f, "Retracted shield must still recharge depleted HP");

            // Aiming (IsAimProjecting=true): absorbs hits, burns tuned active drain (0.40/s Aegis-IV), bit 9 = 1
            buckler.IsAimProjecting = true;
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(buckler), "Aiming Aegis-IV must absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(buckler), 0.40f, 1e-4f, "Aiming Aegis-IV active drain = 0.40/s");
            ushort flagsAiming = buckler.PackStateFlags();
            Assert((flagsAiming & (1 << 9)) != 0, "Bit 9 must be set when IsAimProjecting=true");

            // MP sync round-trip restores IsAimProjecting cleanly (both true and false)
            var rx = new ShieldRuntimeState(null!, bucklerDef);
            rx.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, flagsAiming, 35f, 0f, 0f, -1f, 1.0f);
            Assert(rx.IsAimProjecting, "Synced client must restore IsAimProjecting=true from bit 9");
            rx.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, flagsRetracted, 35f, 0f, 0f, -1f, 1.0f);
            Assert(!rx.IsAimProjecting, "Synced client must clear IsAimProjecting=false when bit 9 is 0");

            // Prosthetic arm uses 140 deg Heavy Bulwark curved arc and matches exact RMB-only drain rules (0/s retracted, 0.40/s aiming after 0.35s ramp-up)
            AssertNear(prostDef.ArcWidthDegrees, 140f, 0.01f, "Aegis-Link prosthetic arm uses 140 deg Heavy Bulwark arc");
            var prost = CreateTestShieldState(ShieldDefinitions.IdAegisProsthetic, isEnabled: true, hasPower: true);
            prost.IsAimProjecting = false;
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(prost), "Retracted Aegis-Link must not absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(prost), 0f, 1e-4f, "Retracted Aegis-Link idle drain must be 0");
            PersonalShieldManager.StepProstheticProjectionTimers(prost, isCharAiming: true, dt: PersonalShieldManager.ProstheticProjectionRampUpSec);
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(prost), "Aiming Aegis-Link after 0.35s ramp-up must absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(prost), 0.40f, 1e-4f, "Aiming Aegis-Link active drain = 0.40/s");

            // MP sync round-trip for non-immobilizing ramp-up prosthetic restores/clears AimProjectElapsedSec from bit 9
            ushort prostFlagsAiming = prost.PackStateFlags();
            Assert((prostFlagsAiming & (1 << 9)) != 0, "Bit 9 must be set on aiming Aegis-Link after 0.35s ramp-up");
            prost.IsAimProjecting = false;
            ushort prostFlagsRetracted = prost.PackStateFlags();
            Assert((prostFlagsRetracted & (1 << 9)) == 0, "Bit 9 must be 0 on retracted Aegis-Link");

            var prostRx = new ShieldRuntimeState(null!, prostDef);
            prostRx.ApplySyncedState(prost.CurrentHp, prost.MaxHp, prostFlagsAiming, 35f, 0f, 0f, -1f, 1.0f);
            Assert(prostRx.IsAimProjecting, "Synced client must restore Aegis-Link IsAimProjecting=true from bit 9");
            AssertNear(prostRx.AimProjectElapsedSec, 0.35f, 1e-4f, "Synced client must restore Aegis-Link AimProjectElapsedSec == 0.35s from bit 9");
            prostRx.ApplySyncedState(prost.CurrentHp, prost.MaxHp, prostFlagsRetracted, 35f, 0f, 0f, -1f, 1.0f);
            Assert(!prostRx.IsAimProjecting, "Synced client must clear Aegis-Link IsAimProjecting=false when bit 9 is 0");
            AssertNear(prostRx.AimProjectElapsedSec, 0f, 1e-4f, "Synced client must clear Aegis-Link AimProjectElapsedSec == 0s when bit 9 is 0");
        }

        private static void TestAuditEnergyAfflictionsExcludesEmp()
        {
            Assert(ShieldDefinitions.IsEmpAffliction("emp"), "emp must be classified as EMP");
            Assert(!ShieldDefinitions.IsEnergyAffliction("emp"), "emp must NOT be classified as generic energy (avoids 1.5x vs 3.5x misclassification)");
            Assert(ShieldDefinitions.IsEnergyAffliction("burn"), "burn classified as energy");
            Assert(ShieldDefinitions.IsEnergyAffliction("electricshock"), "electricshock classified as energy");
            Assert(ShieldDefinitions.IsEnergyAffliction("electricalburn"), "electricalburn classified as energy");
        }

        /// <summary>
        /// Verifies active battery drain, immediate impact battery cost, valid equip slots, and 0f snap
        /// across all 7 battery-powered personal/dome shield items (original 5 + 2 shielded diving suits).
        /// </summary>
        private static void TestActiveBatteryDrainAll5ItemsImpactSlotsAndZeroSnap()
        {
            var aegisDef = RequireDef(ShieldDefinitions.IdAegisDirectional);
            var prostDef = RequireDef(ShieldDefinitions.IdAegisProsthetic);
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);
            var vanguardDef = RequireDef(ShieldDefinitions.IdVanguardHarness);
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);
            var combatSuitDef = RequireDef(ShieldDefinitions.IdAegisCombatDivingSuit);
            var abyssSuitDef = RequireDef(ShieldDefinitions.IdAegisAbyssDivingSuit);

            // 1. Verify tuned continuous active drain & immediate impact battery cost across all 7 battery items
            AssertNear(aegisDef.IdleBatteryDrainPerSec, 0.40f, 1e-4f, "Aegis-IV active drain 0.40/s");
            AssertNear(aegisDef.ImpactBatteryCostPerHp, 0.05f, 1e-4f, "Aegis-IV impact cost 0.05/HP");
            AssertNear(prostDef.IdleBatteryDrainPerSec, 0.40f, 1e-4f, "Aegis-Link active drain 0.40/s");
            AssertNear(prostDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Aegis-Link impact cost 0.04/HP");
            AssertNear(heliosDef.IdleBatteryDrainPerSec, 0.25f, 1e-4f, "Helios-360 active drain 0.25/s");
            AssertNear(heliosDef.ImpactBatteryCostPerHp, 0.05f, 1e-4f, "Helios-360 impact cost 0.05/HP");
            AssertNear(vanguardDef.IdleBatteryDrainPerSec, 0.35f, 1e-4f, "Vanguard active drain 0.35/s");
            AssertNear(vanguardDef.ImpactBatteryCostPerHp, 0.05f, 1e-4f, "Vanguard impact cost 0.05/HP");
            AssertNear(domeDef.IdleBatteryDrainPerSec, 0.40f, 1e-4f, "Sanctuary Dome active drain 0.40/s");
            AssertNear(domeDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Sanctuary Dome impact cost 0.04/HP");
            AssertNear(combatSuitDef.IdleBatteryDrainPerSec, 0.28f, 1e-4f, "Combat Diving Suit active drain 0.28/s");
            AssertNear(combatSuitDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Combat Diving Suit impact cost 0.04/HP");
            AssertNear(abyssSuitDef.IdleBatteryDrainPerSec, 0.32f, 1e-4f, "Abyssal Diving Suit active drain 0.32/s");
            AssertNear(abyssSuitDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Abyssal Diving Suit impact cost 0.04/HP");

            // 2. Verify active continuous idle drain rules (RMB-only for directional, always-on for 360)
            var heliosState = CreateTestShieldState(ShieldDefinitions.IdHelios360, isEnabled: true, hasPower: true);
            heliosState.IsUnderwater = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(heliosState), 0.25f, 1e-4f, "Helios active dry drain 0.25/s");
            heliosState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(heliosState), 0.25f * 1.25f, 1e-4f, "Helios underwater drain 0.3125/s");
            heliosState.IsEnabled = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(heliosState), 0f, 1e-4f, "Helios disabled drain 0/s");

            var vanguardState = CreateTestShieldState(ShieldDefinitions.IdVanguardHarness, isEnabled: true, hasPower: true);
            vanguardState.IsUnderwater = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(vanguardState), 0.35f, 1e-4f, "Vanguard active dry drain 0.35/s");
            vanguardState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(vanguardState), 0.35f * 1.25f, 1e-4f, "Vanguard underwater drain 0.4375/s");

            var aegisState = CreateTestShieldState(ShieldDefinitions.IdAegisDirectional, isEnabled: true, hasPower: true);
            aegisState.IsAimProjecting = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(aegisState), 0f, 1e-4f, "Aegis-IV retracted drain 0/s");
            aegisState.IsAimProjecting = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(aegisState), 0.40f, 1e-4f, "Aegis-IV raised drain 0.40/s");

            // 3. Immediate impact & ability battery costs (0 when on wired grid power)
            AssertNear(PersonalShieldManager.AegisBashBatteryCost, 8.0f, 1e-4f, "AegisBashBatteryCost == 8.0");
            AssertNear(PersonalShieldManager.VanguardDischargeBatteryCost, 12.0f, 1e-4f, "VanguardDischargeBatteryCost == 12.0");
            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(aegisDef, 100f, onGridPower: false), 5.0f, 1e-4f, "Personal 100 HP impact -> 5.0 battery");
            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(domeDef, 100f, onGridPower: false), 4.0f, 1e-4f, "Battery dome 100 HP impact -> 4.0 battery");
            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(domeDef, 100f, onGridPower: true), 0f, 1e-4f, "Grid-powered dome impact battery cost == 0");
            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(heliosDef, 0f, onGridPower: false), 0f, 1e-4f, "Zero damage impact cost == 0");
            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(heliosDef, float.NaN, onGridPower: false), 0f, 1e-4f, "NaN damage impact cost == 0");

            // 4. Slot filtering prevents ghost drain when carrying 360° or Sanctuary Dome in hands
            Assert(PersonalShieldManager.IsValidActiveEquipSlot(aegisDef, InvSlotType.LeftHand), "Aegis-IV valid in LeftHand");
            Assert(PersonalShieldManager.IsValidActiveEquipSlot(aegisDef, InvSlotType.RightHand), "Aegis-IV valid in RightHand");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(aegisDef, InvSlotType.Bag), "Aegis-IV stowed in Bag must NOT be active");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(aegisDef, InvSlotType.OuterClothes), "Aegis-IV invalid in OuterClothes");

            Assert(PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.LeftHandProsthetic), "Prosthetic valid in LeftHandProsthetic");
            Assert(PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.RightHandProsthetic), "Prosthetic valid in RightHandProsthetic");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.LeftHand), "Prosthetic invalid in LeftHand");

            Assert(PersonalShieldManager.IsValidActiveEquipSlot(heliosDef, InvSlotType.Bag), "Helios valid in Bag");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(heliosDef, InvSlotType.LeftHand), "Hand-held Helios must NOT drain");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(heliosDef, InvSlotType.RightHand), "Hand-held Helios must NOT drain");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(heliosDef, InvSlotType.OuterClothes), "Helios invalid in OuterClothes");

            Assert(PersonalShieldManager.IsValidActiveEquipSlot(vanguardDef, InvSlotType.OuterClothes), "Vanguard valid in OuterClothes");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(vanguardDef, InvSlotType.LeftHand), "Hand-held Vanguard must NOT drain");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(vanguardDef, InvSlotType.Bag), "Vanguard invalid in Bag");

            Assert(PersonalShieldManager.IsValidActiveEquipSlot(combatSuitDef, InvSlotType.OuterClothes), "Combat Diving Suit valid in OuterClothes");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(combatSuitDef, InvSlotType.LeftHand), "Hand-held Combat Diving Suit must NOT drain");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(combatSuitDef, InvSlotType.Bag), "Combat Diving Suit invalid in Bag");

            Assert(PersonalShieldManager.IsValidActiveEquipSlot(abyssSuitDef, InvSlotType.OuterClothes), "Abyssal Diving Suit valid in OuterClothes");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(abyssSuitDef, InvSlotType.LeftHand), "Hand-held Abyssal Diving Suit must NOT drain");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(abyssSuitDef, InvSlotType.Bag), "Abyssal Diving Suit invalid in Bag");

            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(combatSuitDef, 100f, onGridPower: false), 4.0f, 1e-4f, "Combat Diving Suit 100 HP impact -> 4.0 battery");
            AssertNear(PersonalShieldManager.ComputeImpactBatteryCost(abyssSuitDef, 100f, onGridPower: false), 4.0f, 1e-4f, "Abyssal Diving Suit 100 HP impact -> 4.0 battery");

            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(domeDef, InvSlotType.LeftHand), "Sanctuary Dome must never activate via character hand slot");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(domeDef, InvSlotType.RightHand), "Sanctuary Dome must never activate via character hand slot");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(domeDef, InvSlotType.Bag), "Sanctuary Dome must never activate via Bag slot");

            // 5. Clean 0f battery snap (fixes 0.01f floor bug)
            AssertNear(PersonalShieldManager.BatterySnapZeroThreshold, 0.01f, 1e-5f, "BatterySnapZeroThreshold == 0.01");
            AssertNear(PersonalShieldManager.ComputePostDrainBatteryCondition(50f, 1.0f), 49.0f, 1e-4f, "Normal drain preserves precision");
            AssertNear(PersonalShieldManager.ComputePostDrainBatteryCondition(0.015f, 0.008f), 0f, 1e-5f, "Residual 0.007 <= 0.01 snaps cleanly to 0f");
            AssertNear(PersonalShieldManager.ComputePostDrainBatteryCondition(0.02f, 0.01f), 0f, 1e-5f, "Residual 0.01 <= 0.01 snaps cleanly to 0f");
            AssertNear(PersonalShieldManager.ComputePostDrainBatteryCondition(0.5f, 2.0f), 0f, 1e-5f, "Overdrain clamps cleanly to 0f");
        }

        private static void TestPersonalProstheticAmbidextrousAndCompactArc()
        {
            var prostDef = RequireDef(ShieldDefinitions.IdAegisProsthetic);

            Assert(prostDef.Category == ShieldCategory.PersonalDirectional,
                "aegis_prosthetic_arm must use PersonalDirectional category");
            Assert(prostDef.Slot.IndexOf("LeftHandProsthetic", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   prostDef.Slot.IndexOf("RightHandProsthetic", StringComparison.OrdinalIgnoreCase) >= 0,
                $"aegis_prosthetic_arm Slot must list both LeftHandProsthetic and RightHandProsthetic (got '{prostDef.Slot}')");

            Assert(PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.LeftHandProsthetic),
                "aegis_prosthetic_arm must be valid in LeftHandProsthetic");
            Assert(PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.RightHandProsthetic),
                "aegis_prosthetic_arm must be valid in RightHandProsthetic");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.LeftHand),
                "Uninstalled aegis_prosthetic_arm held in LeftHand must not activate");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.RightHand),
                "Uninstalled aegis_prosthetic_arm held in RightHand must not activate");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.Bag),
                "aegis_prosthetic_arm stowed in Bag must not activate");
            Assert(!PersonalShieldManager.IsValidActiveEquipSlot(prostDef, InvSlotType.OuterClothes),
                "aegis_prosthetic_arm in OuterClothes must not activate");

            Assert(prostDef.AutoActivateOnAim, "aegis_prosthetic_arm must project only on right-click aim");
            Assert(prostDef.OneWayFriendlyFire, "aegis_prosthetic_arm must allow one-way outward friendly fire");
            Assert(!prostDef.ImmobilizeWhileProjecting, "aegis_prosthetic_arm must allow movement (ImmobilizeWhileProjecting=false)");
            AssertNear(prostDef.AimMoveSpeedMultiplier, 0.60f, 1e-4f, "aegis_prosthetic_arm AimMoveSpeedMultiplier == 0.60");
            AssertNear(prostDef.ProjectionRampUpSec, 0.35f, 1e-4f, "aegis_prosthetic_arm ProjectionRampUpSec == 0.35s");
            Assert(prostDef.ProtectAlliesInArc, "aegis_prosthetic_arm must shelter allies behind its Heavy Bulwark arc");

            // Heavy Bulwark combat & economy stats
            AssertNear(prostDef.MaxHp, 180f, 0.01f, "aegis_prosthetic_arm Heavy Bulwark MaxHp == 180");
            AssertNear(prostDef.ArcWidthDegrees, 140f, 0.01f, "aegis_prosthetic_arm Heavy Bulwark arc width == 140 deg");
            AssertNear(prostDef.RadiusPx, 125f, 0.01f, "aegis_prosthetic_arm Heavy Bulwark radius == 125 px");
            AssertNear(prostDef.RechargeRate, 16f, 0.01f, "aegis_prosthetic_arm recharge rate == 16 HP/s");
            AssertNear(prostDef.RechargeDelay, 5.0f, 0.01f, "aegis_prosthetic_arm recharge delay == 5.0s");
            AssertNear(prostDef.CollapseLockout, 8.5f, 0.01f, "aegis_prosthetic_arm collapse lockout == 8.5s");
            AssertNear(prostDef.EmpLockoutDuration, 8.0f, 0.01f, "aegis_prosthetic_arm EMP lockout == 8.0s");
            AssertNear(prostDef.IdleBatteryDrainPerSec, 0.40f, 1e-4f, "aegis_prosthetic_arm idle drain == 0.40/s");
            AssertNear(prostDef.RechargeBatteryCostPerHp, 0.20f, 1e-4f, "aegis_prosthetic_arm recharge cost == 0.20/HP");
            AssertNear(prostDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "aegis_prosthetic_arm impact cost == 0.04/HP");
            Assert(Patches.PersonalDamagePatches.FindAnimUpdateAfterPhysicsMethod() != null,
                "AnimController.UpdateAnimationsAfterPhysicsStep() must resolve for prosthetic HandIK arm raise");

            // Heavy Bulwark body-anchored curved arc invariants (shared across Client & Server via ShieldMath)
            const float defaultRadius = ShieldMath.ProstheticDefaultRadiusPx;
            const float backOff = ShieldMath.ProstheticArcCenterBackOffsetPx;
            const float innerRatio = ShieldMath.ProstheticArcInnerRatio;
            const float featherRatio = ShieldMath.ProstheticArcFeatherRatio;
            float outerR = PersonalShieldManager.GetEffectiveProstheticRadius(prostDef);
            float halfArcRad = prostDef.ArcWidthDegrees * 0.5f * ShieldMath.DegToRad;

            AssertNear(defaultRadius, 125f, 1e-4f, "ProstheticDefaultRadiusPx == 125");
            AssertNear(outerR, 125f, 1e-4f, "Effective prosthetic radius == 125");
            Assert(backOff > 0f && backOff < outerR * 0.35f,
                $"Prosthetic arc back-offset ({backOff}) must sit slightly behind character torso");
            Assert(innerRatio > 0.5f && innerRatio < 0.95f && featherRatio > 0.02f && featherRatio < 0.25f,
                $"Prosthetic ratios must stay in sane bounds (inner={innerRatio}, feather={featherRatio})");

            float chordPx = 2f * outerR * MathF.Sin(halfArcRad);
            float aegisCoreHeightPx = 2f * (ShieldMath.AegisStraightBarrierSpriteHeightPx * 0.5f * 0.5f - 4f);
            Assert(chordPx >= 220f && chordPx <= 250f && chordPx > aegisCoreHeightPx * 1.6f,
                $"Heavy Bulwark chord ({chordPx:F1} px) must span ~234.9 px (>1.6x Aegis-IV core {aegisCoreHeightPx:F1} px)");

            // Verify shared body-anchored arc center & hit-VFX crest projection helper
            Vector2 charPos = new Vector2(100f, 50f);
            Vector2 aimDir = Vector2.UnitX;
            Vector2 arcCenter = ShieldMath.ComputeProstheticArcCenter(charPos, aimDir);
            AssertNear(arcCenter.X, charPos.X - backOff, 1e-3f, "Bulwark arcCenter.X offset behind character torso");
            AssertNear(arcCenter.Y, charPos.Y, 1e-3f, "Bulwark arcCenter.Y aligned with character torso");

            Vector2 apexPt = ShieldMath.ProjectPointOntoProstheticArc(charPos, aimDir, aimDir, prostDef.ArcWidthDegrees, outerR);
            AssertNear(apexPt.X, charPos.X + (outerR - backOff), 1e-3f, "Bulwark apex X standoff ahead of torso");
            AssertNear(apexPt.Y, charPos.Y, 1e-3f, "Bulwark apex Y aligned with aim");

            Vector2 diagDir = ShieldMath.AngleDegToVector(40f);
            Vector2 diagPt = ShieldMath.ProjectPointOntoProstheticArc(charPos, aimDir, diagDir, prostDef.ArcWidthDegrees, outerR);
            AssertNear(Vector2.Distance(diagPt, arcCenter), outerR, 1e-3f, "Projected 40 deg hit sits on 125 px outer crest");
            Assert(diagPt.X > charPos.X, "Projected 40 deg hit sits ahead of torso");

            Vector2 clampedPt = ShieldMath.ProjectPointOntoProstheticArc(charPos, aimDir, ShieldMath.AngleDegToVector(120f), prostDef.ArcWidthDegrees, outerR);
            Vector2 expectedTip = arcCenter + ShieldMath.AngleDegToVector(70f) * outerR;
            AssertNear(clampedPt.X, expectedTip.X, 1e-3f, "Out-of-arc hit clamps X cleanly to +70 deg tip");
            AssertNear(clampedPt.Y, expectedTip.Y, 1e-3f, "Out-of-arc hit clamps Y cleanly to +70 deg tip");

            Vector2 zeroFallbackPt = ShieldMath.ProjectPointOntoProstheticArc(charPos, aimDir, Vector2.Zero, prostDef.ArcWidthDegrees, outerR);
            AssertNear(zeroFallbackPt.X, apexPt.X, 1e-3f, "Zero hitDir falls back to bulwark apex X");
            AssertNear(zeroFallbackPt.Y, apexPt.Y, 1e-3f, "Zero hitDir falls back to bulwark apex Y");

#if CLIENT
            AssertNear(Client.ShieldWorldRenderer.ProstheticDefaultRadiusPx, defaultRadius, 1e-4f, "Renderer defaultRadius matches ShieldMath");
            AssertNear(Client.ShieldWorldRenderer.ProstheticArcCenterBackOffsetPx, backOff, 1e-4f, "Renderer back-offset matches ShieldMath");
            AssertNear(Client.ShieldWorldRenderer.ProstheticArcInnerRatio, innerRatio, 1e-4f, "Renderer innerRatio matches ShieldMath");
            AssertNear(Client.ShieldWorldRenderer.ProstheticArcFeatherRatio, featherRatio, 1e-4f, "Renderer featherRatio matches ShieldMath");
#endif
        }

        private static void TestPersonalProstheticBulwarkAllyCoverAndOutwardFriendlyFire()
        {
            Vector2 bearerPos = new Vector2(1000f, 500f);
            Vector2 aimDir = Vector2.UnitX;
            const float facingDeg = 0f;
            const float radiusPx = ShieldMath.ProstheticDefaultRadiusPx; // 125 px
            const float arcWidthDeg = 140f;
            Vector2 arcCenter = ShieldMath.ComputeProstheticArcCenter(bearerPos, aimDir); // (982, 500)

            // 1. Bearer coverage: frontal & diagonal external threats blocked; rear flank bypasses
            Assert(ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(300f, 0f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out Vector2 frontHit,
                    out float frontAng),
                "External frontal threat must be blocked for bearer");
            AssertNear(Vector2.Distance(frontHit, arcCenter), radiusPx, 0.25f, "Frontal hit lands on 125 px arc crest");
            AssertNear(frontAng, 0f, 0.5f, "Frontal hit angle == 0 deg");

            Assert(ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(160f, 300f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out _,
                    out _),
                "Diagonal threat inside 140 deg arc must be blocked for bearer");

            Assert(!ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(-300f, 0f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out _,
                    out _),
                "Rear threat at 180 deg must bypass 140 deg bulwark");

            // Close-range melee inside pocket: frontal blocked, rear bypasses
            Assert(ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(55f, 10f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out Vector2 meleeHit,
                    out _),
                "Close-range frontal melee inside pocket must be blocked for bearer");
            AssertNear(Vector2.Distance(meleeHit, arcCenter), radiusPx, 0.25f, "Close melee VFX projects onto outer crest");

            Assert(!ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(-45f, 5f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out _,
                    out _),
                "Close-range rear melee inside pocket must bypass bulwark");

            // 2. Ally cover: pocket ally & shadow-behind ally blocked; far-behind, front-exposed, and rear-flanked allies NOT blocked
            Vector2 pocketAlly = bearerPos + new Vector2(-50f, 45f);
            Assert(ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: false,
                    attackOrigin: bearerPos + new Vector2(320f, 20f),
                    targetPos: pocketAlly,
                    limbHitPos: pocketAlly,
                    out Vector2 allyHit,
                    out _),
                "Sheltered ally inside concave pocket must be protected from frontal attack");
            AssertNear(Vector2.Distance(allyHit, arcCenter), radiusPx, 0.25f, "Ally cover hit lands on bulwark outer crest");

            Vector2 shadowAlly = bearerPos + new Vector2(-210f, 0f);
            Assert(ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: false,
                    attackOrigin: bearerPos + new Vector2(320f, 0f),
                    targetPos: shadowAlly,
                    limbHitPos: shadowAlly,
                    out _,
                    out _),
                "Ally standing behind bulwark shadow (<= 2.2 * radiusPx) must be protected from frontal attack");

            Vector2 farAlly = bearerPos + new Vector2(-400f, 0f);
            Assert(!ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: false,
                    attackOrigin: bearerPos + new Vector2(320f, 0f),
                    targetPos: farAlly,
                    limbHitPos: farAlly,
                    out _,
                    out _),
                "Ally beyond max behind-shelter distance must NOT be covered");

            Vector2 exposedFrontAlly = bearerPos + new Vector2(200f, 0f);
            Assert(!ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: false,
                    attackOrigin: bearerPos + new Vector2(350f, 0f),
                    targetPos: exposedFrontAlly,
                    limbHitPos: exposedFrontAlly,
                    out _,
                    out _),
                "Ally standing IN FRONT of the bulwark must NOT be covered");

            Assert(!ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: false,
                    attackOrigin: bearerPos + new Vector2(-420f, 0f),
                    targetPos: pocketAlly,
                    limbHitPos: pocketAlly,
                    out _,
                    out _),
                "Rear flank attack against sheltered ally must NOT be blocked");

            // 3. One-way outward friendly fire & swept segment/ray interception
            Assert(ShieldMath.IsOutwardFriendlyBulwarkShot(
                    launchPos: bearerPos + new Vector2(-40f, 0f),
                    hitPos: arcCenter + new Vector2(radiusPx, 0f),
                    velocity: new Vector2(100f, 0f),
                    arcCenter, aimDir, radiusPx, isFriendlyTeam: true),
                "Friendly shot from inside pocket firing outward must pass through");

            Assert(ShieldMath.IsOutwardFriendlyBulwarkShot(
                    launchPos: bearerPos + new Vector2(-50f, 145f),
                    hitPos: arcCenter + ShieldMath.AngleDegToVector(60f) * radiusPx,
                    velocity: new Vector2(100f, -35f),
                    arcCenter, aimDir, radiusPx, isFriendlyTeam: true),
                "Friendly shot from behind shoulder firing forward must pass through");

            Assert(!ShieldMath.IsOutwardFriendlyBulwarkShot(
                    launchPos: bearerPos + new Vector2(-50f, 145f),
                    hitPos: arcCenter + ShieldMath.AngleDegToVector(60f) * radiusPx,
                    velocity: new Vector2(100f, -35f),
                    arcCenter, aimDir, radiusPx, isFriendlyTeam: false),
                "Hostile shot must never pass one-way friendly fire check");

            Assert(!ShieldMath.IsOutwardFriendlyBulwarkShot(
                    launchPos: bearerPos + new Vector2(300f, 0f),
                    hitPos: arcCenter + new Vector2(radiusPx, 0f),
                    velocity: new Vector2(-100f, 0f),
                    arcCenter, aimDir, radiusPx, isFriendlyTeam: true),
                "Shot from in front firing back into shield must NOT be treated as outward");

            // Swept segment & hitscan ray on the 145 px / 170 deg bulwark arc
            Assert(ShieldMath.TryIntersectSegmentTurretArc(
                    bearerPos + new Vector2(300f, 40f),
                    bearerPos + new Vector2(-100f, 40f),
                    arcCenter, radiusPx, facingDeg, arcWidthDeg,
                    out Vector2 segHit, out float segT, out _),
                "Incoming frontal projectile segment must intersect bulwark arc");
            Assert(segT > 0f && segT < 1f && Vector2.Distance(segHit, arcCenter) <= radiusPx + 0.5f,
                "Segment hit sits cleanly on bulwark arc");

            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                    bearerPos,
                    bearerPos + new Vector2(300f, 0f),
                    arcCenter, radiusPx, facingDeg, arcWidthDeg,
                    out _, out _, out _),
                "Outward projectile starting inside bulwark pocket must pass through unblocked");

            Assert(ShieldMath.TryIntersectRayTurretArc(
                    bearerPos + new Vector2(400f, 0f),
                    -Vector2.UnitX,
                    800f,
                    arcCenter, radiusPx, facingDeg, arcWidthDeg,
                    out Vector2 rayHit, out float rayDist, out float rayAng),
                "Incoming frontal hitscan laser must intercept bulwark arc");
            AssertNear(rayDist, 400f - (radiusPx - ShieldMath.ProstheticArcCenterBackOffsetPx), 0.5f,
                "Hitscan intercept distance matches 145 px outer crest standoff");
            AssertNear(rayAng, 0f, 0.5f, "Frontal hitscan impact angle == 0 deg");
            AssertNear(Vector2.Distance(rayHit, arcCenter), radiusPx, 0.5f, "Hitscan hit sits on 145 px crest");
        }

        private static void TestPersonalProstheticSingleArmLimitAndImmobilizeLock()
        {
            var prostDef = RequireDef(ShieldDefinitions.IdAegisProsthetic);
            var aegisDef = RequireDef(ShieldDefinitions.IdAegisDirectional);
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);

            // 1. Prosthetic definition classification
            Assert(PersonalShieldManager.IsProstheticShieldDef(prostDef), "aegis_prosthetic_arm must classify as prosthetic shield");
            Assert(!PersonalShieldManager.IsProstheticShieldDef(aegisDef), "Aegis-IV must NOT classify as prosthetic shield");
            Assert(!PersonalShieldManager.IsProstheticShieldDef(heliosDef), "Helios-360 must NOT classify as prosthetic shield");
            Assert(!PersonalShieldManager.IsProstheticShieldDef(null), "null def must NOT classify as prosthetic shield");

            // 2. Single-arm installation gate (Left OR Right, never both; moving single arm Left<->Right allowed)
            Assert(PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.LeftHandProsthetic, true, true),
                "Must reject installing a second prosthetic shield in LeftHandProsthetic when Right holds one");
            Assert(PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.RightHandProsthetic, true, true),
                "Must reject installing a second prosthetic shield in RightHandProsthetic when Left holds one");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.LeftHandProsthetic, true, false),
                "Must allow installing prosthetic shield in LeftHandProsthetic when Right is empty or same item");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.RightHandProsthetic, true, false),
                "Must allow moving the same prosthetic shield to RightHandProsthetic");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.Any, true, true),
                "Must allow carrying a spare prosthetic arm in backpack/Any inventory slot");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.Bag, true, true),
                "Must allow storing a spare prosthetic arm in Bag slot");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.RightHandProsthetic, false, true),
                "Must allow installing a non-shield prosthetic in the opposite arm");

            // 3. Heavy Bulwark mobile advance (0.60x speed while operational & aiming; no immobilization; 1.0x immediately on release/break/power/EMP/disable)
            var prostState = CreateTestShieldState(ShieldDefinitions.IdAegisProsthetic, isEnabled: true, hasPower: true, currentHp: prostDef.MaxHp);
            prostState.EmpLockoutTimer = 0f;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: true),
                "aegis_prosthetic_arm must NOT immobilize wearer while aiming");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(prostState, isAiming: true), 0.60f, 1e-4f,
                "Operational prosthetic bulwark must apply 0.60x move speed while aiming (RMB held)");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(prostState, isAiming: false), 1.0f, 1e-4f,
                "Prosthetic bulwark must immediately restore 1.0x move speed when RMB is released");

            prostState.CurrentHp = 0f;
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(prostState, isAiming: true), 1.0f, 1e-4f,
                "Broken prosthetic bulwark (0 HP) must immediately restore 1.0x move speed");
            prostState.CurrentHp = prostDef.MaxHp;

            prostState.HasPower = false;
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(prostState, isAiming: true), 1.0f, 1e-4f,
                "Unpowered prosthetic bulwark must immediately restore 1.0x move speed");
            prostState.HasPower = true;

            prostState.IsEnabled = false;
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(prostState, isAiming: true), 1.0f, 1e-4f,
                "Toggled-OFF prosthetic bulwark must allow full 1.0x mobile gunplay while aiming");
            prostState.IsEnabled = true;

            prostState.EmpLockoutTimer = 4.0f;
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(prostState, isAiming: true), 1.0f, 1e-4f,
                "EMP-disrupted prosthetic bulwark must immediately restore 1.0x move speed");
            prostState.EmpLockoutTimer = 0f;

            var aegisState = CreateTestShieldState(ShieldDefinitions.IdAegisDirectional, isEnabled: true, hasPower: true, currentHp: aegisDef.MaxHp);
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(aegisState, isAiming: true),
                "Handheld Aegis-IV Buckler must NOT immobilize wearer while aiming");

            // Optional ImmobilizeWhileProjecting support for custom XML definitions (zero sticky lockouts on release/break/power/EMP/disable)
            var customAimAnchorDef = new ShieldDefinition
            {
                Identifier = "test_aim_anchor",
                AutoActivateOnAim = true,
                ImmobilizeWhileProjecting = true,
                MaxHp = 100f
            };
            var customAimAnchor = new ShieldRuntimeState(null!, customAimAnchorDef) { IsEnabled = true, HasPower = true, CurrentHp = 100f };
            Assert(PersonalShieldManager.ShouldImmobilizeForState(customAimAnchor, isAiming: true),
                "Custom ImmobilizeWhileProjecting shield immobilizes while aiming");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(customAimAnchor, isAiming: true), 0f, 1e-4f,
                "Custom ImmobilizeWhileProjecting shield returns 0x speed while aiming");
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(customAimAnchor, isAiming: false),
                "Custom ImmobilizeWhileProjecting shield unlocks when not aiming and no linger");
            customAimAnchor.CurrentHp = 0f;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(customAimAnchor, isAiming: true),
                "Broken custom ImmobilizeWhileProjecting shield unlocks movement");
            customAimAnchor.CurrentHp = 100f;
            customAimAnchor.HasPower = false;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(customAimAnchor, isAiming: true),
                "Unpowered custom ImmobilizeWhileProjecting shield unlocks movement");
            customAimAnchor.HasPower = true;
            customAimAnchor.IsEnabled = false;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(customAimAnchor, isAiming: true),
                "Disabled custom ImmobilizeWhileProjecting shield unlocks movement");
            customAimAnchor.IsEnabled = true;
            customAimAnchor.EmpLockoutTimer = 4.0f;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(customAimAnchor, isAiming: true),
                "EMP-disrupted custom ImmobilizeWhileProjecting shield unlocks movement");

            var customAlwaysOnDef = new ShieldDefinition
            {
                Identifier = "test_always_anchor",
                AutoActivateOnAim = false,
                ImmobilizeWhileProjecting = true,
                MaxHp = 100f
            };
            var customState = new ShieldRuntimeState(null!, customAlwaysOnDef) { IsEnabled = true, HasPower = true, CurrentHp = 100f };
            Assert(PersonalShieldManager.ShouldImmobilizeForState(customState, isAiming: false),
                "Non-AutoActivateOnAim immobilizer locks whenever operational");

            // 4. Cosmetic energyshield_anchored affliction is bypassed by shield absorption & ExplosionContextScope tracks bulwarks
            Assert(ShieldDefinitions.AfflictionAnchored == "energyshield_anchored",
                "AfflictionAnchored constant matches XML identifier");
            Assert(ShieldDefinitions.IsBypassedAffliction(ShieldDefinitions.AfflictionAnchored, "shielddebuff", false),
                "energyshield_anchored must be in BypassedAfflictionIds so shields never absorb the cosmetic badge");

            var scope = new ExplosionContextScope(Vector2.Zero, 250f, 0f, null, null);
            Assert(scope.EvaluatedPersonalBulwarkIds.Add(42), "ExplosionContextScope tracks evaluated bulwark item IDs");
            Assert(scope.EvaluatedPersonalBulwarkIds.Contains(42), "EvaluatedPersonalBulwarkIds prevents per-limb double-drain");
        }

        private static void TestProstheticWeaponBladePoweredVsUnpoweredAndBatteryDrain()
        {
            // 1. Unpowered weak fallback: zero drain and zero hardlight plasma bonus
            var unpowered = ProstheticWeaponManager.ComputeBladeStrikeParams(hasPower: false, isFulgurium: false);
            Assert(!unpowered.IsPowered, "Unpowered blade must report IsPowered == false");
            AssertNear(unpowered.BatteryCost, 0f, 1e-4f, "Unpowered blade battery cost");
            AssertNear(unpowered.BurnDamage, 0f, 1e-4f, "Unpowered blade burn bonus");
            AssertNear(unpowered.LacerationDamage, 0f, 1e-4f, "Unpowered blade laceration bonus");
            AssertNear(unpowered.EmpDamage, 0f, 1e-4f, "Unpowered blade EMP bonus");
            AssertNear(unpowered.Penetration, 0f, 1e-4f, "Unpowered blade penetration");

            // 2. Standard powered cell strike
            var std = ProstheticWeaponManager.ComputeBladeStrikeParams(hasPower: true, isFulgurium: false, meleeSkillMult: 1.0f, qualityMult: 1.0f);
            Assert(std.IsPowered, "Powered standard blade must report IsPowered == true");
            AssertNear(std.BatteryCost, ProstheticWeaponManager.BladeBatteryCostStd, 1e-4f, "Standard blade battery drain (4.5%)");
            AssertNear(std.BurnDamage, 14f, 1e-4f, "Standard blade burn bonus");
            AssertNear(std.LacerationDamage, 6f, 1e-4f, "Standard blade laceration bonus");
            AssertNear(std.EmpDamage, 16f, 1e-4f, "Standard blade shield-disruption EMP");
            AssertNear(std.Penetration, 0.20f, 1e-4f, "Standard blade penetration");
            AssertNear(std.ItemDamageBonus, 14f, 1e-4f, "Standard blade alien-device cut bonus");

            // 3. Fulgurium powered strike (+25% damage, higher penetration/EMP, lower fuel rod drain: 4.5 * 0.78 = 3.51)
            var fulg = ProstheticWeaponManager.ComputeBladeStrikeParams(hasPower: true, isFulgurium: true, meleeSkillMult: 1.0f, qualityMult: 1.0f);
            Assert(fulg.IsPowered, "Powered Fulgurium blade must report IsPowered == true");
            AssertNear(fulg.BatteryCost, ProstheticWeaponManager.BladeBatteryCostFulgurium, 1e-4f, "Fulgurium blade fuel rod drain (3.51)");
            Assert(fulg.BatteryCost < std.BatteryCost, "Fulgurium must draw less fuel rod condition per strike");
            AssertNear(fulg.BurnDamage, 17.5f, 1e-4f, "Fulgurium blade burn (+25%)");
            AssertNear(fulg.LacerationDamage, 7.5f, 1e-4f, "Fulgurium blade lacerations (+25%)");
            AssertNear(fulg.EmpDamage, 22f, 1e-4f, "Fulgurium blade shield-disruption EMP");
            AssertNear(fulg.Penetration, 0.35f, 1e-4f, "Fulgurium blade penetration");
            AssertNear(fulg.ItemDamageBonus, 20f, 1e-4f, "Fulgurium blade alien-device cut bonus");

            // 4. Skill/quality scaling & NaN clamp safety + zero-snap battery drain
            var scaled = ProstheticWeaponManager.ComputeBladeStrikeParams(true, false, meleeSkillMult: 1.5f, qualityMult: 1.2f);
            AssertNear(scaled.BurnDamage, 14f * 1.5f * 1.2f, 1e-3f, "Scaled blade burn");
            var nanSafe = ProstheticWeaponManager.ComputeBladeStrikeParams(true, false, meleeSkillMult: float.NaN, qualityMult: float.PositiveInfinity);
            Assert(float.IsFinite(nanSafe.BurnDamage) && nanSafe.BurnDamage > 0f, "Non-finite multipliers must clamp safely");
            AssertNear(PersonalShieldManager.ComputePostDrainBatteryCondition(4.505f, std.BatteryCost), 0f, 1e-4f,
                "Residual <= 0.01 battery condition snaps cleanly to 0");
        }

        private static void TestProstheticWeaponArcOverloadAndAlienMachinePredicates()
        {
            // 1. Alien/Machine runtime predicates (strictly IsMachine || ancientalien -> Full; biological EmpVulnerability > 0 -> Partial)
            Assert(ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: true, empVulnerability: 0f, group: "human"),
                "IsMachine=true (Defensebot/Guardian) must trigger full overload");
            Assert(ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: 0f, group: "ancientalien"),
                "Group=ancientalien (Swarmfeeder/Cyborgworm/Jove) must trigger full overload");
            Assert(!ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: 0.5f, group: "custom"),
                "Biological EmpVulnerability > 0 must NOT trigger full Alien/Machine overload");
            Assert(ProstheticWeaponManager.ClassifyArcTargetOverload(isMachine: false, empVulnerability: 0.5f, group: "custom") == ProstheticWeaponManager.ArcTargetOverloadKind.PartialEmpVulnerable,
                "Biological EmpVulnerability > 0 must classify as PartialEmpVulnerable");
            Assert(!ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: 0f, group: "crawler"),
                "Organic non-alien creature must NOT trigger overload");
            Assert(!ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: float.NaN, group: "human"),
                "Organic human with NaN EMP vulnerability must NOT trigger overload");

            // 2. Baseline vs Alien/Machine Overload damage numbers (std & Fulgurium)
            var baseOrg = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: false, isFulgurium: false, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(baseOrg.BatteryCost, 10.0f, 1e-4f, "Standard Arc battery cost");
            AssertNear(baseOrg.OverloadMultiplier, 1.0f, 1e-4f, "Baseline overload multiplier == 1.0");
            AssertNear(baseOrg.ElectricShock, 14f, 1e-4f, "Baseline electricshock");
            AssertNear(baseOrg.Burn, 14f, 1e-4f, "Baseline burn");
            AssertNear(baseOrg.InternalDamage, 0f, 1e-4f, "Baseline internaldamage == 0");
            AssertNear(baseOrg.Stun, 0.35f, 1e-4f, "Baseline stun == 0.35s");
            AssertNear(baseOrg.Emp, 15f, 1e-4f, "Baseline EMP");
            AssertNear(baseOrg.DeviceDamage, 40f, 1e-4f, "Primary alien device damage");

            var alienStd = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: true, isFulgurium: false, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(alienStd.OverloadMultiplier, 2.35f, 1e-4f, "Alien/machine std overload == 2.35x");
            AssertNear(alienStd.ElectricShock, 14f * 2.35f, 1e-3f, "Alien/machine std electricshock");
            AssertNear(alienStd.Burn, 14f * 2.35f, 1e-3f, "Alien/machine std burn");
            AssertNear(alienStd.InternalDamage, 22f, 1e-4f, "Alien/machine std internaldamage bypasses guardian burn resist");
            AssertNear(alienStd.Emp, 45f, 1e-4f, "Alien/machine std flat EMP spike");

            var alienFulg = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: true, isFulgurium: true, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: false);
            AssertNear(alienFulg.BatteryCost, ProstheticWeaponManager.ArcBatteryCostFulgurium, 1e-4f, "Fulgurium Arc fuel rod drain (10.0 * 0.78 = 7.80)");
            AssertNear(alienFulg.OverloadMultiplier, 2.50f, 1e-4f, "Alien/machine Fulgurium overload == 2.50x");
            AssertNear(alienFulg.InternalDamage, 28f, 1e-4f, "Alien/machine Fulgurium internaldamage");
            AssertNear(alienFulg.Emp, 55f, 1e-4f, "Alien/machine Fulgurium flat EMP spike");
            AssertNear(alienFulg.DeviceDamage, 25f * 1.25f, 1e-3f, "Chain Fulgurium alien device damage");
        }

        private static void TestProstheticWeaponArcTeamSafeFilterAndFriendlySubProtection()
        {
            // 1. Team-safety rules: spare same team & Team1 <-> FriendlyNPC; allow hostile teams & monsters (None)
            Assert(ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.Team1, CharacterTeamType.Team1),
                "Same crew team (Team1 <-> Team1) must be spared");
            Assert(ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.Team1, CharacterTeamType.FriendlyNPC),
                "Team1 <-> FriendlyNPC must be spared");
            Assert(ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1),
                "FriendlyNPC <-> Team1 must be spared");
            Assert(ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.Team2, CharacterTeamType.Team2),
                "Same PvP team (Team2 <-> Team2) must be spared");
            Assert(!ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.Team1, CharacterTeamType.Team2),
                "Opposing team (Team1 vs Team2) must be targetable");
            Assert(!ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.Team1, CharacterTeamType.None),
                "Monsters/Guardians (Team None) must be targetable");
            Assert(!ProstheticWeaponManager.IsFriendlyTeamPair(CharacterTeamType.None, CharacterTeamType.None),
                "None <-> None must not be treated as friendly");

            // 2. Hostile alien ruin device predicate: hit alien ruin electronics, spare friendly sub & artifacts
            Assert(ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: true, isArtifact: false, isInInventory: false, isIndestructible: false,
                    condition: 300f, subIsRuin: true, subIsFriendly: false),
                "Alien ruin turret/generator must be targetable");
            Assert(!ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: false, isArtifact: false, isInInventory: false, isIndestructible: false,
                    condition: 100f, subIsRuin: false, subIsFriendly: true),
                "Friendly sub junction boxes/electronics must NEVER be damaged");
            Assert(!ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: true, isArtifact: false, isInInventory: false, isIndestructible: false,
                    condition: 100f, subIsRuin: false, subIsFriendly: true),
                "Alien-tagged item placed on a friendly sub must be spared");
            Assert(!ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: true, isArtifact: true, isInInventory: false, isIndestructible: false,
                    condition: 100f, subIsRuin: true, subIsFriendly: false),
                "Lootable alien artifacts in ruins must NEVER be destroyed");
            Assert(!ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: true, isArtifact: false, isInInventory: true, isIndestructible: false,
                    condition: 100f, subIsRuin: true, subIsFriendly: false),
                "Carried items in inventories must NEVER be damaged");
            Assert(!ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: true, isArtifact: false, isInInventory: false, isIndestructible: true,
                    condition: 100f, subIsRuin: true, subIsFriendly: false),
                "Indestructible devices must be skipped");
            Assert(!ProstheticWeaponManager.IsHostileAlienDeviceMeta(
                    hasAlienTag: true, isArtifact: false, isInInventory: false, isIndestructible: false,
                    condition: 0f, subIsRuin: true, subIsFriendly: false),
                "Already-broken devices (0 condition) must be skipped");
        }

        private static void TestProstheticWeaponArcChainSelectionFalloffAndMaxHops()
        {
            Vector2 primaryPos = new Vector2(100f, 100f);
            const uint primaryKey = 0x10000001u;

            var candidates = new List<ProstheticWeaponManager.ArcChainCandidate>
            {
                // Same as primary target -> must be skipped
                new ProstheticWeaponManager.ArcChainCandidate(primaryKey, new Vector2(100f, 100f), priority: 0),
                // Closer regular enemy (priority 2, dist 60 px)
                new ProstheticWeaponManager.ArcChainCandidate(0x10000002u, new Vector2(160f, 100f), priority: 2),
                // Alien machine farther away (priority 0, dist 150 px) -> MUST win hop 1 due to higher priority!
                new ProstheticWeaponManager.ArcChainCandidate(0x10000003u, new Vector2(250f, 100f), priority: 0),
                // Hostile alien turret 180 px from hop-1 (330 px from primary -> reachable ONLY from hop-1!)
                new ProstheticWeaponManager.ArcChainCandidate(0x20000004u, new Vector2(430f, 100f), priority: 1),
                // Out of range from both primary and hop-1 (> 220 px)
                new ProstheticWeaponManager.ArcChainCandidate(0x10000005u, new Vector2(900f, 900f), priority: 0)
            };

            var selected = new List<ProstheticWeaponManager.ArcChainSelection>(2);
            ProstheticWeaponManager.SelectArcChainHops(
                primaryPos, primaryKey, candidates,
                ProstheticWeaponManager.ArcMaxChainHops,
                ProstheticWeaponManager.ArcChainRangePx,
                selected);

            Assert(selected.Count == 2, $"Expected exactly 2 chain hops, got {selected.Count}");
            Assert(selected[0].EntityKey == 0x10000003u && selected[0].Priority == 0,
                "Hop 1 must prioritize Alien/Machine candidate over closer generic enemy");
            AssertNear(selected[0].FalloffMultiplier, ProstheticWeaponManager.ArcChainHop1Falloff, 1e-4f,
                "Hop 1 falloff must be 0.65");
            Assert(selected[1].EntityKey == 0x20000004u && selected[1].Priority == 1,
                "Hop 2 must chain from Hop 1 to hostile alien device (priority 1) ahead of generic enemy (priority 2)");
            AssertNear(selected[1].FalloffMultiplier, ProstheticWeaponManager.ArcChainHop2Falloff, 1e-4f,
                "Hop 2 falloff must be 0.45");

            // Respect maxHops cap even if more candidates exist
            var capped = new List<ProstheticWeaponManager.ArcChainSelection>(2);
            ProstheticWeaponManager.SelectArcChainHops(primaryPos, primaryKey, candidates, maxHops: 1, maxHopRangePx: 220f, capped);
            Assert(capped.Count == 1, "maxHops=1 must cap selections at 1");
        }

        private static void TestProstheticWeaponCyberArcPacketRoundTripAndBounds()
        {
            Assert((byte)AegisNetHeader.CyberArc == 6, "AegisNetHeader.CyberArc must equal 6");
            Assert(AegisCyberArcPacket.FlagBladeSlash == 1, "FlagBladeSlash == 1 << 0");
            Assert(AegisCyberArcPacket.FlagOverloadOrDisrupt == 2, "FlagOverloadOrDisrupt == 1 << 1");
            Assert(AegisCyberArcPacket.FlagFulgurium == 4, "FlagFulgurium == 1 << 2");
            Assert(AegisCyberArcPacket.FlagDarkCore == 8, "FlagDarkCore == 1 << 3");

            // Verify ShieldEventHub.OnCyberWeaponVfx dispatch & unsubscribe safety in isolation (never triggers live VFX/net!)
            using (PreserveEventHubScope())
            {
                int received = 0;
                ushort lastId = 0;
                byte lastFlags = 0;
                Action<CyberWeaponVfxEventArgs> handler = args =>
                {
                    received++;
                    lastId = args.ItemId;
                    lastFlags = args.Flags;
                };

                ShieldEventHub.OnCyberWeaponVfx += handler;
                try
                {
                    ShieldEventHub.RaiseCyberWeaponVfx(new CyberWeaponVfxEventArgs(
                        itemId: 707,
                        flags: AegisCyberArcPacket.FlagBladeSlash | AegisCyberArcPacket.FlagDarkCore,
                        startWorld: new Vector2(10f, 20f),
                        endWorld: new Vector2(90f, 35f),
                        chainCount: 0,
                        chain1World: new Vector2(0.5f, 76f),
                        chain2World: Vector2.Zero,
                        arcColor: ProstheticWeaponManager.ProfileThorium.PrimaryColor));

                    Assert(received == 1 && lastId == 707 &&
                           lastFlags == (AegisCyberArcPacket.FlagBladeSlash | AegisCyberArcPacket.FlagDarkCore),
                        "ShieldEventHub.OnCyberWeaponVfx must deliver exact payload including FlagDarkCore");
                }
                finally
                {
                    ShieldEventHub.OnCyberWeaponVfx -= handler;
                }
            }

            // Real Barotrauma INetSerializableStruct wire round-trip for both blade slash & Thorium dark-core arc bolt variants
            try
            {
                var slashOut = NetRoundTrip(new AegisCyberArcPacket
                {
                    ItemId = 901,
                    Flags = AegisCyberArcPacket.FlagBladeSlash | AegisCyberArcPacket.FlagOverloadOrDisrupt | AegisCyberArcPacket.FlagDarkCore,
                    StartX = -50.5f,
                    StartY = 12.25f,
                    EndX = 24.75f,
                    EndY = 48.0f,
                    ChainCount = 0,
                    Chain1X = 0.785f,
                    Chain1Y = 76f,
                    Chain2X = 0f,
                    Chain2Y = 0f,
                    ArcColor = ProstheticWeaponManager.ProfileThorium.PrimaryColor
                });
                Assert(slashOut.ItemId == 901 &&
                       slashOut.Flags == (AegisCyberArcPacket.FlagBladeSlash | AegisCyberArcPacket.FlagOverloadOrDisrupt | AegisCyberArcPacket.FlagDarkCore) &&
                       slashOut.ChainCount == 0 &&
                       slashOut.ArcColor == ProstheticWeaponManager.ProfileThorium.PrimaryColor,
                    "AegisCyberArcPacket dark-core blade slash round-trip");
                AssertNear(slashOut.Chain1X, 0.785f, 0.001f, "Blade slash swingAngle preserved");
                AssertNear(slashOut.Chain1Y, 76f, 0.01f, "Blade slash length preserved");

                var arcOut = NetRoundTrip(new AegisCyberArcPacket
                {
                    ItemId = 902,
                    Flags = AegisCyberArcPacket.FlagOverloadOrDisrupt | AegisCyberArcPacket.FlagFulgurium,
                    StartX = 100f,
                    StartY = -20f,
                    EndX = 420f,
                    EndY = 15f,
                    ChainCount = 2,
                    Chain1X = 510f,
                    Chain1Y = 40f,
                    Chain2X = 600f,
                    Chain2Y = -10f,
                    ArcColor = ProstheticWeaponManager.ProfileVolatileFulgurium.PrimaryColor
                });
                Assert(arcOut.ItemId == 902 &&
                       arcOut.Flags == (AegisCyberArcPacket.FlagOverloadOrDisrupt | AegisCyberArcPacket.FlagFulgurium) &&
                       arcOut.ChainCount == 2 &&
                       arcOut.ArcColor == ProstheticWeaponManager.ProfileVolatileFulgurium.PrimaryColor,
                    "AegisCyberArcPacket Volatile Fulgurium chain-arc round-trip");
            }
            finally
            {
                PurgeNetCacheIfHeadless();
            }
        }

        private static void TestProstheticWeaponDualProstheticPairingAllowsBulwarkPlusWeaponArm()
        {
            // 1. Canonical ID constants match XML identifiers & stay OUTSIDE ShieldDefinitions.Definitions
            Assert(ShieldDefinitions.IdAegisBladeArm == "aegis_blade_arm", "IdAegisBladeArm constant");
            Assert(ShieldDefinitions.IdAegisEnergyBlade == "aegis_energy_blade", "IdAegisEnergyBlade constant");
            Assert(ShieldDefinitions.IdAegisArcArm == "aegis_arc_arm", "IdAegisArcArm constant");
            Assert(ShieldDefinitions.IdAegisArcEmitter == "aegis_arc_emitter", "IdAegisArcEmitter constant");
            Assert(!ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisBladeArm, out _),
                "aegis_blade_arm must NOT be registered in ShieldDefinitions.Definitions");
            Assert(!ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisArcArm, out _),
                "aegis_arc_arm must NOT be registered in ShieldDefinitions.Definitions");

            // 2. Built-in fallback audio definitions exist for both cybernetic weapon sound events
            Assert(ShieldDefinitions.TryGetSound("EnergyBladeSlash", out var bladeSfx) && bladeSfx.VanillaPaths.Length > 0,
                "EnergyBladeSlash sound event must resolve with vanilla fallback paths");
            Assert(ShieldDefinitions.TryGetSound("ArcDisruptorFire", out var arcSfx) && arcSfx.VanillaPaths.Length > 0,
                "ArcDisruptorFire sound event must resolve with vanilla fallback paths");

            // 3. Single-arm shield-cap allows Bulwark Shield Arm (Left) + Blade or Arc Arm (Right) (and vice versa),
            //    while still blocking 2x Bulwark Shield Arms simultaneously!
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.RightHandProsthetic, isItemProstheticShield: false, oppositeSlotHasDifferentProstheticShield: true),
                "Installing Blade/Arc arm in RightHandProsthetic alongside Bulwark Shield Arm in Left must be ALLOWED");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.LeftHandProsthetic, isItemProstheticShield: false, oppositeSlotHasDifferentProstheticShield: true),
                "Installing Blade/Arc arm in LeftHandProsthetic alongside Bulwark Shield Arm in Right must be ALLOWED");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.LeftHandProsthetic, isItemProstheticShield: true, oppositeSlotHasDifferentProstheticShield: false),
                "Installing Bulwark Shield Arm in Left alongside Blade/Arc arm in Right must be ALLOWED");
            Assert(PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.RightHandProsthetic, isItemProstheticShield: true, oppositeSlotHasDifferentProstheticShield: true),
                "Installing two Bulwark Shield Arms simultaneously must remain REJECTED");
        }

        private static void TestProstheticWeaponFuelRodProfilesAll5KindsPaletteAndScaling()
        {
            // 1. IsFuelRod item recognition (matches reactorfuel tag + 4 vanilla IDs; rejects batteries & tanks)
            Assert(!ProstheticWeaponManager.IsFuelRod(null), "null item is not a fuel rod");
            var uraniumItem = CreateTestTaggedItem(930, "fuelrod", "smallitem", "reactorfuel");
            var thoriumItem = CreateTestTaggedItem(931, "thoriumfuelrod", "smallitem"); // ID match even without tag
            var fulgItem = CreateTestTaggedItem(932, "fulguriumfuelrod", "smallitem", "reactorfuel");
            var volatileItem = CreateTestTaggedItem(933, "fulguriumfuelrodvolatile", "smallitem", "reactorfuel");
            var moddedRod = CreateTestTaggedItem(934, "mod_plutonium_rod", "smallitem", "reactorfuel");
            var batteryItem = CreateTestTaggedItem(935, "batterycell", "smallitem", "mobilebattery");
            var oxyTank = CreateTestTaggedItem(936, "oxygentank", "smallitem", "oxygensource");

            Assert(ProstheticWeaponManager.IsFuelRod(uraniumItem), "fuelrod must match IsFuelRod");
            Assert(ProstheticWeaponManager.IsFuelRod(thoriumItem), "thoriumfuelrod ID must match IsFuelRod");
            Assert(ProstheticWeaponManager.IsFuelRod(fulgItem), "fulguriumfuelrod must match IsFuelRod");
            Assert(ProstheticWeaponManager.IsFuelRod(volatileItem), "fulguriumfuelrodvolatile must match IsFuelRod");
            Assert(ProstheticWeaponManager.IsFuelRod(moddedRod), "modded reactorfuel-tagged item must match IsFuelRod");
            Assert(!ProstheticWeaponManager.IsFuelRod(batteryItem), "batterycell must NOT match IsFuelRod");
            Assert(!ProstheticWeaponManager.IsFuelRod(oxyTank), "oxygentank must NOT match IsFuelRod");

            // 2. ResolveFuelRodProfile exact stats & palette for None + all 5 FuelRodKind variants
            var none = ProstheticWeaponManager.ResolveFuelRodProfile((string?)null);
            Assert(none.Kind == ProstheticWeaponManager.FuelRodKind.None && !none.IsPowered && !none.IsFulgurium && !none.IsDarkCore,
                "Null/empty rod resolves to unpowered None profile");
            Assert(none.PrimaryColor == Color.Transparent && none.EdgeColor == Color.Transparent &&
                   none.CoreColor == Color.Transparent && none.LightColor == Color.Transparent,
                "None profile colors must be transparent");
            Assert(ProstheticWeaponManager.ResolveFuelRodProfile(Identifier.Empty).Kind == ProstheticWeaponManager.FuelRodKind.None,
                "Identifier.Empty resolves to None");

            var ur = ProstheticWeaponManager.ResolveFuelRodProfile("fuelrod");
            Assert(ur.Kind == ProstheticWeaponManager.FuelRodKind.Uranium && ur.IsPowered && !ur.IsFulgurium && !ur.IsDarkCore, "Uranium flags");
            Assert(ProstheticWeaponManager.ResolveFuelRodProfile("FUELROD").Kind == ProstheticWeaponManager.FuelRodKind.Uranium, "Case-insensitive rod resolution");
            AssertNear(ur.DamageMult, 1.00f, 1e-4f, "Uranium DamageMult");
            AssertNear(ur.DrainMult, 1.00f, 1e-4f, "Uranium DrainMult");
            AssertNear(ur.BladeEmp, 16f, 1e-4f, "Uranium BladeEmp");
            AssertNear(ur.BladePenetration, 0.20f, 1e-4f, "Uranium BladePenetration");
            AssertNear(ur.BladeItemBonus, 14f, 1e-4f, "Uranium BladeItemBonus");
            AssertNear(ur.ArcOverloadMult, 2.35f, 1e-4f, "Uranium ArcOverloadMult");
            AssertNear(ur.ArcOverloadInternal, 22f, 1e-4f, "Uranium ArcOverloadInternal");
            AssertNear(ur.ArcOverloadEmp, 45f, 1e-4f, "Uranium ArcOverloadEmp");
            AssertNear(ur.ArcShieldHitRaw, 44f, 1e-4f, "Uranium ArcShieldHitRaw");
            Assert(ur.PrimaryColor == new Color(82, 255, 122, 255) &&
                   ur.EdgeColor == new Color(184, 255, 202, 255) &&
                   ur.CoreColor == new Color(232, 255, 240, 255) &&
                   ur.LightColor == new Color(82, 255, 122, 160), "Uranium Reactor Green palette");

            var th = ProstheticWeaponManager.ResolveFuelRodProfile("thoriumfuelrod");
            Assert(th.Kind == ProstheticWeaponManager.FuelRodKind.Thorium && th.IsPowered && !th.IsFulgurium && th.IsDarkCore, "Thorium IsDarkCore=true");
            AssertNear(th.DamageMult, 1.12f, 1e-4f, "Thorium DamageMult");
            AssertNear(th.DrainMult, 0.85f, 1e-4f, "Thorium DrainMult");
            AssertNear(th.BladeEmp, 18f, 1e-4f, "Thorium BladeEmp");
            AssertNear(th.BladePenetration, 0.25f, 1e-4f, "Thorium BladePenetration");
            AssertNear(th.BladeItemBonus, 16f, 1e-4f, "Thorium BladeItemBonus");
            AssertNear(th.ArcOverloadMult, 2.42f, 1e-4f, "Thorium ArcOverloadMult");
            AssertNear(th.ArcOverloadInternal, 24f, 1e-4f, "Thorium ArcOverloadInternal");
            AssertNear(th.ArcOverloadEmp, 48f, 1e-4f, "Thorium ArcOverloadEmp");
            AssertNear(th.ArcShieldHitRaw, 48f, 1e-4f, "Thorium ArcShieldHitRaw");
            Assert(th.PrimaryColor == new Color(20, 24, 30, 255) &&
                   th.EdgeColor == new Color(200, 212, 224, 255) &&
                   th.CoreColor == new Color(11, 14, 18, 255) &&
                   th.LightColor == new Color(196, 210, 226, 145), "Thorium Obsidian/Silver palette");

            var fu = ProstheticWeaponManager.ResolveFuelRodProfile("fulguriumfuelrod");
            Assert(fu.Kind == ProstheticWeaponManager.FuelRodKind.Fulgurium && fu.IsPowered && fu.IsFulgurium && !fu.IsDarkCore, "Fulgurium flags");
            AssertNear(fu.DamageMult, 1.25f, 1e-4f, "Fulgurium DamageMult");
            AssertNear(fu.DrainMult, 0.78f, 1e-4f, "Fulgurium DrainMult");
            AssertNear(fu.BladeEmp, 22f, 1e-4f, "Fulgurium BladeEmp");
            AssertNear(fu.BladePenetration, 0.35f, 1e-4f, "Fulgurium BladePenetration");
            AssertNear(fu.BladeItemBonus, 20f, 1e-4f, "Fulgurium BladeItemBonus");
            AssertNear(fu.ArcOverloadMult, 2.50f, 1e-4f, "Fulgurium ArcOverloadMult");
            AssertNear(fu.ArcOverloadInternal, 28f, 1e-4f, "Fulgurium ArcOverloadInternal");
            AssertNear(fu.ArcOverloadEmp, 55f, 1e-4f, "Fulgurium ArcOverloadEmp");
            AssertNear(fu.ArcShieldHitRaw, 56f, 1e-4f, "Fulgurium ArcShieldHitRaw");
            Assert(fu.PrimaryColor == new Color(255, 122, 26, 255) &&
                   fu.EdgeColor == new Color(255, 210, 128, 255) &&
                   fu.CoreColor == new Color(255, 240, 204, 255) &&
                   fu.LightColor == new Color(255, 122, 26, 170), "Fulgurium Orange palette");

            var vo = ProstheticWeaponManager.ResolveFuelRodProfile("fulguriumfuelrodvolatile");
            Assert(vo.Kind == ProstheticWeaponManager.FuelRodKind.VolatileFulgurium && vo.IsPowered && vo.IsFulgurium && !vo.IsDarkCore, "Volatile Fulgurium flags");
            AssertNear(vo.DamageMult, 1.38f, 1e-4f, "Volatile DamageMult");
            AssertNear(vo.DrainMult, 0.72f, 1e-4f, "Volatile DrainMult");
            AssertNear(vo.BladeEmp, 28f, 1e-4f, "Volatile BladeEmp");
            AssertNear(vo.BladePenetration, 0.40f, 1e-4f, "Volatile BladePenetration");
            AssertNear(vo.BladeItemBonus, 24f, 1e-4f, "Volatile BladeItemBonus");
            AssertNear(vo.ArcOverloadMult, 2.65f, 1e-4f, "Volatile ArcOverloadMult");
            AssertNear(vo.ArcOverloadInternal, 34f, 1e-4f, "Volatile ArcOverloadInternal");
            AssertNear(vo.ArcOverloadEmp, 65f, 1e-4f, "Volatile ArcOverloadEmp");
            AssertNear(vo.ArcShieldHitRaw, 64f, 1e-4f, "Volatile ArcShieldHitRaw");
            Assert(vo.PrimaryColor == new Color(255, 53, 32, 255) &&
                   vo.EdgeColor == new Color(255, 158, 102, 255) &&
                   vo.CoreColor == new Color(255, 228, 196, 255) &&
                   vo.LightColor == new Color(255, 58, 34, 175), "Volatile Crimson-Orange palette");

            var ge = ProstheticWeaponManager.ResolveFuelRodProfile(new Identifier("mod_plutonium_rod"));
            Assert(ge.Kind == ProstheticWeaponManager.FuelRodKind.Generic && ge.IsPowered && !ge.IsFulgurium && !ge.IsDarkCore, "Generic flags");
            AssertNear(ge.DamageMult, ur.DamageMult, 1e-4f, "Generic DamageMult matches Uranium");
            AssertNear(ge.DrainMult, ur.DrainMult, 1e-4f, "Generic DrainMult matches Uranium");
            AssertNear(ge.ArcShieldHitRaw, ur.ArcShieldHitRaw, 1e-4f, "Generic ArcShieldHitRaw matches Uranium");
            Assert(ge.PrimaryColor == new Color(110, 245, 255, 255) &&
                   ge.EdgeColor == new Color(184, 250, 255, 255) &&
                   ge.CoreColor == new Color(232, 253, 255, 255) &&
                   ge.LightColor == new Color(110, 245, 255, 155), "Generic Aegis Cyan palette");

            // 3. Profile-driven blade & arc combat scaling across Thorium and Volatile Fulgurium
            var thBlade = ProstheticWeaponManager.ComputeBladeStrikeParams(th);
            Assert(thBlade.IsPowered, "Thorium blade strike is powered");
            AssertNear(thBlade.BatteryCost, 4.5f * 0.85f, 1e-4f, "Thorium blade drain == 3.825");
            AssertNear(thBlade.BurnDamage, 14f * 1.12f, 1e-3f, "Thorium blade burn == 1.12x");
            AssertNear(thBlade.EmpDamage, 18f, 1e-4f, "Thorium blade EMP");
            AssertNear(thBlade.Penetration, 0.25f, 1e-4f, "Thorium blade penetration");

            var voBlade = ProstheticWeaponManager.ComputeBladeStrikeParams(vo);
            AssertNear(voBlade.BatteryCost, 4.5f * 0.72f, 1e-4f, "Volatile blade drain == 3.24");
            AssertNear(voBlade.BurnDamage, 14f * 1.38f, 1e-3f, "Volatile blade burn == 1.38x");
            AssertNear(voBlade.EmpDamage, 28f, 1e-4f, "Volatile blade EMP");
            AssertNear(voBlade.Penetration, 0.40f, 1e-4f, "Volatile blade penetration");
            AssertNear(voBlade.ItemDamageBonus, 24f, 1e-4f, "Volatile blade item bonus");

            var voArc = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: true, vo, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(voArc.BatteryCost, 10.0f * 0.72f, 1e-4f, "Volatile arc drain == 7.20");
            AssertNear(voArc.OverloadMultiplier, 2.65f, 1e-4f, "Volatile arc overload == 2.65x");
            AssertNear(voArc.InternalDamage, 34f, 1e-4f, "Volatile arc internal damage");
            AssertNear(voArc.Emp, 65f, 1e-4f, "Volatile arc EMP spike");
            AssertNear(voArc.DeviceDamage, 40f * 1.38f, 1e-3f, "Volatile primary alien device damage");
        }

        private static void TestProstheticWeaponBladeSweepPointToSegmentAndSegmentMath()
        {
            // 1. PointToSegmentDistSq exact interior, endpoint, degenerate, and NaN cases
            Vector2 a = new Vector2(0f, 0f);
            Vector2 b = new Vector2(100f, 0f);
            AssertNear(ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(50f, 0f), a, b), 0f, 1e-4f, "Point on segment midpoint");
            AssertNear(ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(50f, 10f), a, b), 100f, 1e-4f, "Point 10px perpendicular from segment");
            AssertNear(ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(-6f, 8f), a, b), 100f, 1e-4f, "Point past start endpoint clamps to A");
            AssertNear(ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(103f, 4f), a, b), 25f, 1e-4f, "Point past end endpoint clamps to B");
            AssertNear(ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(3f, 4f), a, a), 25f, 1e-4f, "Degenerate zero-length segment");
            Assert(float.IsPositiveInfinity(ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(float.NaN, 0f), a, b)),
                "NaN point returns +Infinity");

            // 2. Centered origin="0.5,0.5" blade segment (-28 px .. +36 px, total 64 px) across left/right/rotated poses
            ProstheticWeaponManager.ComputeBladeWorldSegment(new Vector2(100f, 50f), 0f, 1f, out Vector2 hiltR, out Vector2 tipR);
            AssertNear(hiltR.X, 72f, 1e-3f, "Right-facing hilt X (-28)");
            AssertNear(hiltR.Y, 50f, 1e-3f, "Right-facing hilt Y");
            AssertNear(tipR.X, 136f, 1e-3f, "Right-facing tip X (+36)");
            AssertNear(tipR.Y, 50f, 1e-3f, "Right-facing tip Y");
            AssertNear(Vector2.Distance(hiltR, tipR), 64f, 1e-3f, "Blade segment length == 64 px");

            ProstheticWeaponManager.ComputeBladeWorldSegment(new Vector2(100f, 50f), 0f, -1f, out Vector2 hiltL, out Vector2 tipL);
            AssertNear(hiltL.X, 128f, 1e-3f, "Left-facing hilt X (+28)");
            AssertNear(tipL.X, 64f, 1e-3f, "Left-facing tip X (-36)");

            // 3. Anti-tunneling swept path catches a target standing squarely between prev (+45 deg) and cur (-45 deg) ticks
            ProstheticWeaponManager.ComputeBladeWorldSegment(Vector2.Zero, MathF.PI * 0.25f, 1f, out Vector2 prevHilt, out Vector2 prevTip);
            ProstheticWeaponManager.ComputeBladeWorldSegment(Vector2.Zero, -MathF.PI * 0.25f, 1f, out Vector2 curHilt, out Vector2 curTip);
            Vector2 tunneledTarget = new Vector2(curTip.X, 0f); // Straight ahead along chord [prevTip, curTip]
            float staticDistSq = ProstheticWeaponManager.PointToSegmentDistSq(tunneledTarget, curHilt, curTip);
            float sweptDistSq = ProstheticWeaponManager.ComputeMinSweptBladeDistSq(
                tunneledTarget, curHilt, curTip, hasPrev: true, prevHilt, prevTip);
            Assert(staticDistSq > 16f * 16f, "Static single-tick segment alone would miss tunneled target outside 16px edge");
            AssertNear(sweptDistSq, 0f, 1e-3f, "Swept tip segment intersects tunneled target with 0 error");
        }

        private static void TestProstheticWeaponFindProjectileGuardResolvesAndSuppressesArcEmitter()
        {
            MethodInfo? findProj = Patches.PersonalDamagePatches.FindRangedWeaponFindProjectileMethod();
            Assert(findProj != null, "FindRangedWeaponFindProjectileMethod must resolve RangedWeapon.FindProjectile(bool)");
            Assert(findProj!.ReturnType == typeof(Projectile), "RangedWeapon.FindProjectile return type must be Projectile");

            MethodInfo? prefix = typeof(Patches.PersonalDamagePatches).GetMethod(
                "RangedWeaponFindProjectilePrefix",
                TestStaticAnyFlags);
            Assert(prefix != null, "RangedWeaponFindProjectilePrefix handler must exist");
            Assert(Patches.HarmonyTargetResolver.ValidatePatchParameters(findProj, prefix!, out string bindErr),
                $"RangedWeaponFindProjectilePrefix must bind cleanly: {bindErr}");

            // Verify runtime prefix logic suppresses aegis_arc_emitter (returns false, __result = null) and passes normal guns through
            var arcItem = CreateTestItem(940, ShieldDefinitions.IdAegisArcEmitter);
            var arcRw = (RangedWeapon)RuntimeHelpers.GetUninitializedObject(typeof(RangedWeapon));
            typeof(ItemComponent).GetField("item", TestInstFlags)!.SetValue(arcRw, arcItem);

            var dummyProj = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
            object?[] arcArgs = { arcRw, dummyProj };
            bool arcContinue = (bool)prefix!.Invoke(null, arcArgs)!;
            Assert(!arcContinue && arcArgs[1] == null,
                "RangedWeaponFindProjectilePrefix must return false and null __result for aegis_arc_emitter");

            var smgItem = CreateTestItem(941, "smg");
            var smgRw = (RangedWeapon)RuntimeHelpers.GetUninitializedObject(typeof(RangedWeapon));
            typeof(ItemComponent).GetField("item", TestInstFlags)!.SetValue(smgRw, smgItem);

            object?[] smgArgs = { smgRw, dummyProj };
            bool smgContinue = (bool)prefix.Invoke(null, smgArgs)!;
            Assert(smgContinue && ReferenceEquals(smgArgs[1], dummyProj),
                "RangedWeaponFindProjectilePrefix must pass non-arc weapons through untouched");
        }

        private static void TestBladeInstabilityAndAgitationMath()
        {
            // 1. Strict FuelRodProfile.Instability tier values & ordering
            AssertNear(ProstheticWeaponManager.ProfileNone.Instability, 0.00f, 1e-4f, "None instability");
            AssertNear(ProstheticWeaponManager.ProfileGeneric.Instability, 0.15f, 1e-4f, "Generic instability");
            AssertNear(ProstheticWeaponManager.ProfileUranium.Instability, 0.28f, 1e-4f, "Uranium instability");
            AssertNear(ProstheticWeaponManager.ProfileThorium.Instability, 0.48f, 1e-4f, "Thorium instability");
            AssertNear(ProstheticWeaponManager.ProfileFulgurium.Instability, 0.72f, 1e-4f, "Fulgurium instability");
            AssertNear(ProstheticWeaponManager.ProfileVolatileFulgurium.Instability, 1.00f, 1e-4f, "Volatile Fulgurium instability");

            // 2. Unpowered profile returns all-zero BladeAgitationState even when aiming & swinging
            var noneState = ProstheticWeaponManager.ComputeBladeAgitation(
                in ProstheticWeaponManager.ProfileNone, conditionRatio: 0.1f, isAiming: true, isSwinging: true);
            AssertNear(noneState.EffectiveInstability, 0f, 1e-4f, "Unpowered EffectiveInstability == 0");
            AssertNear(noneState.WaveSpeedHz, 0f, 1e-4f, "Unpowered WaveSpeedHz == 0");
            AssertNear(noneState.JitterAmpPx, 0f, 1e-4f, "Unpowered JitterAmpPx == 0");
            AssertNear(noneState.SparkRatePerSec, 0f, 1e-4f, "Unpowered SparkRatePerSec == 0");
            AssertNear(noneState.SputterFactor, 0f, 1e-4f, "Unpowered SputterFactor == 0");
            AssertNear(noneState.CollarVentIntensity, 0f, 1e-4f, "Unpowered CollarVentIntensity == 0");
            AssertNear(noneState.TendrilChance, 0f, 1e-4f, "Unpowered TendrilChance == 0");
            AssertNear(noneState.LightFlicker, 0f, 1e-4f, "Unpowered LightFlicker == 0");
            AssertNear(noneState.LightFlickerSpeed, 0f, 1e-4f, "Unpowered LightFlickerSpeed == 0");

            // 3. Monotonic instability progression across all 5 powered rod tiers at full condition
            var ge = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileGeneric, 1.0f, false, false);
            var ur = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileUranium, 1.0f, false, false);
            var th = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileThorium, 1.0f, false, false);
            var fu = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileFulgurium, 1.0f, false, false);
            var vo = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileVolatileFulgurium, 1.0f, false, false);

            Assert(ge.EffectiveInstability < ur.EffectiveInstability &&
                   ur.EffectiveInstability < th.EffectiveInstability &&
                   th.EffectiveInstability < fu.EffectiveInstability &&
                   fu.EffectiveInstability < vo.EffectiveInstability,
                "EffectiveInstability must increase strictly Generic < Uranium < Thorium < Fulgurium < Volatile");
            Assert(ge.WaveSpeedHz < ur.WaveSpeedHz && ur.WaveSpeedHz < th.WaveSpeedHz &&
                   th.WaveSpeedHz < fu.WaveSpeedHz && fu.WaveSpeedHz < vo.WaveSpeedHz,
                "WaveSpeedHz must increase strictly across fuel rod tiers");
            Assert(ge.JitterAmpPx < ur.JitterAmpPx && ur.JitterAmpPx < th.JitterAmpPx &&
                   th.JitterAmpPx < fu.JitterAmpPx && fu.JitterAmpPx < vo.JitterAmpPx,
                "JitterAmpPx must increase strictly across fuel rod tiers");
            Assert(ge.SparkRatePerSec < ur.SparkRatePerSec && ur.SparkRatePerSec < th.SparkRatePerSec &&
                   th.SparkRatePerSec < fu.SparkRatePerSec && fu.SparkRatePerSec < vo.SparkRatePerSec,
                "SparkRatePerSec must increase strictly across fuel rod tiers");
            Assert(ge.LightFlicker < ur.LightFlicker && ur.LightFlicker < th.LightFlicker &&
                   th.LightFlicker < fu.LightFlicker && fu.LightFlicker < vo.LightFlicker,
                "LightFlicker must increase strictly across fuel rod tiers");
            Assert(ge.LightFlickerSpeed < ur.LightFlickerSpeed && ur.LightFlickerSpeed < th.LightFlickerSpeed &&
                   th.LightFlickerSpeed < fu.LightFlickerSpeed && fu.LightFlickerSpeed < vo.LightFlickerSpeed,
                "LightFlickerSpeed must increase strictly across fuel rod tiers");

            AssertNear(ge.CollarVentIntensity, 0f, 1e-4f, "Idle Generic has no collar vent plume");
            AssertNear(ur.CollarVentIntensity, 0f, 1e-4f, "Idle Uranium has no collar vent plume");
            Assert(fu.CollarVentIntensity > 0.30f && vo.CollarVentIntensity > fu.CollarVentIntensity,
                "Fulgurium and Volatile Fulgurium drive strong collar vent plumes");
            Assert(th.TendrilChance > 0f && fu.TendrilChance > th.TendrilChance && vo.TendrilChance > fu.TendrilChance,
                "Branching edge tendrils ramp from Thorium through Fulgurium and Volatile");

            // 4. Aiming (+0.18), swinging (+0.38), ceiling clamp (1.50), and low-fuel (<25%) sputter stress
            var urAim = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileUranium, 1.0f, true, false);
            var urSwing = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileUranium, 1.0f, true, true);
            AssertNear(urAim.EffectiveInstability, 0.28f + 0.18f, 1e-4f, "Uranium aiming agitation boost");
            AssertNear(urSwing.EffectiveInstability, 0.28f + 0.18f + 0.38f, 1e-4f, "Uranium aiming+swinging agitation boost");

            var urLowFuel = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileUranium, 0.05f, false, false);
            Assert(urLowFuel.EffectiveInstability > ur.EffectiveInstability + 0.20f, "Low fuel (<25%) adds instability stress");
            Assert(urLowFuel.SputterFactor > 0.50f && urLowFuel.SputterFactor > ur.SputterFactor, "Low fuel (<25%) drives sputter");

            var voPeak = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileVolatileFulgurium, 0.01f, true, true);
            AssertNear(voPeak.EffectiveInstability, 1.50f, 1e-4f, "Peak Volatile low-fuel swing clamps cleanly at 1.50");
            Assert(voPeak.LightFlicker <= 0.58f && voPeak.LightFlickerSpeed <= 11.5f, "Peak light flicker stays bounded");

            // 5. NaN / Infinity / out-of-range condition clamping safety
            var nanCond = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileFulgurium, float.NaN, false, false);
            var infCond = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileFulgurium, float.PositiveInfinity, false, false);
            var negCond = ProstheticWeaponManager.ComputeBladeAgitation(in ProstheticWeaponManager.ProfileFulgurium, -3.5f, false, false);
            Assert(float.IsFinite(nanCond.EffectiveInstability) && float.IsFinite(nanCond.JitterAmpPx) &&
                   float.IsFinite(infCond.EffectiveInstability) && float.IsFinite(negCond.SputterFactor),
                "Non-finite and negative conditionRatio inputs clamp cleanly to finite outputs");
            AssertNear(nanCond.EffectiveInstability, fu.EffectiveInstability, 1e-4f, "NaN conditionRatio defaults to full condition (1.0)");
            AssertNear(negCond.EffectiveInstability, fu.EffectiveInstability + 0.35f, 1e-4f, "Negative conditionRatio clamps to 0.0 (max low-fuel stress)");

            // 6. Optional one-shot vanilla sound definitions registered in ShieldDefinitions
            Assert(ShieldDefinitions.TryGetSound("EnergyBladeIgnite", out var igniteSfx) &&
                   igniteSfx.VanillaPaths.Length >= 2 && !igniteSfx.Loop,
                "EnergyBladeIgnite sound definition must resolve with vanilla one-shot paths");
            Assert(ShieldDefinitions.TryGetSound("EnergyBladeCrackle", out var crackleSfx) &&
                   crackleSfx.VanillaPaths.Length >= 5 && !crackleSfx.Loop,
                "EnergyBladeCrackle sound definition must resolve with vanilla one-shot paths");
        }

        private static void TestPersonalDivingSuitUnderwaterSealedBypassDrainAndEmpKeepCooling()
        {
            var combatDef = RequireDef(ShieldDefinitions.IdAegisCombatDivingSuit);
            var abyssDef = RequireDef(ShieldDefinitions.IdAegisAbyssDivingSuit);
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);
            var vanguardDef = RequireDef(ShieldDefinitions.IdVanguardHarness);

            Assert(combatDef.UnderwaterSealed, "Combat Diving Suit must be UnderwaterSealed");
            Assert(abyssDef.UnderwaterSealed, "Abyssal Diving Suit must be UnderwaterSealed");
            Assert(!heliosDef.UnderwaterSealed, "Helios-360 must NOT be UnderwaterSealed");
            Assert(!vanguardDef.UnderwaterSealed, "Vanguard Harness must NOT be UnderwaterSealed");

            // 1. Underwater idle drain: diving suits stay at 1.0x underwater while unsealed shields pay 1.25x
            var combatState = CreateTestShieldState(ShieldDefinitions.IdAegisCombatDivingSuit, isEnabled: true, hasPower: true);
            combatState.IsUnderwater = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(combatState), 0.28f, 1e-4f, "Combat suit dry drain == 0.28/s");
            combatState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(combatState), 0.28f, 1e-4f, "Combat suit underwater drain stays 0.28/s (no 1.25x penalty)");

            var abyssState = CreateTestShieldState(ShieldDefinitions.IdAegisAbyssDivingSuit, isEnabled: true, hasPower: true);
            abyssState.IsUnderwater = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(abyssState), 0.32f, 1e-4f, "Abyssal suit dry drain == 0.32/s");
            abyssState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(abyssState), 0.32f, 1e-4f, "Abyssal suit underwater drain stays 0.32/s (no 1.25x penalty)");

            // 2. Underwater EMP & Energy damage bypass underwater 1.25x/1.15x penalties, while KEEPING -0.5s water-cooling recharge delay bonus
            using var hubScope = PreserveEventHubScope();
            var mgr = new PersonalShieldManager();

            var combatEmpState = CreateTestShieldState(ShieldDefinitions.IdAegisCombatDivingSuit, isEnabled: true, hasPower: true, currentHp: 140f);
            combatEmpState.IsUnderwater = true;
            combatEmpState.MaxHp = 140f;
            var combatEmpRes = mgr.ApplyDamageToShieldState(combatEmpState, rawDamage: 20f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            AssertNear(combatEmpRes.Absorbed, 70f, 0.01f, "Combat suit underwater EMP skips 1.25x penalty (70 dmg)");
            AssertNear(combatEmpState.CurrentHp, 70f, 0.01f, "Combat suit HP after underwater EMP == 70");
            AssertNear(combatEmpState.EmpLockoutTimer, 7.5f, 0.01f, "Combat suit underwater EMP lockout stays 7.5s (no 1.25x penalty)");
            AssertNear(combatEmpState.RechargeDelayTimer, 4.5f, 0.01f, "Combat suit underwater water-cooling keeps -0.5s bonus (5.0 -> 4.5s)");

            var combatEnergyState = CreateTestShieldState(ShieldDefinitions.IdAegisCombatDivingSuit, isEnabled: true, hasPower: true, currentHp: 140f);
            combatEnergyState.IsUnderwater = true;
            combatEnergyState.MaxHp = 140f;
            var combatEnergyRes = mgr.ApplyDamageToShieldState(combatEnergyState, rawDamage: 40f, isEmp: false, isEnergy: true, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            AssertNear(combatEnergyRes.Absorbed, 60f, 0.01f, "Combat suit underwater energy skips 1.15x penalty (60 dmg)");
            AssertNear(combatEnergyState.CurrentHp, 80f, 0.01f, "Combat suit HP after underwater energy == 80");
            AssertNear(combatEnergyState.RechargeDelayTimer, 4.5f, 0.01f, "Combat suit underwater energy hit keeps -0.5s cooling");

            var abyssEmpState = CreateTestShieldState(ShieldDefinitions.IdAegisAbyssDivingSuit, isEnabled: true, hasPower: true, currentHp: 220f);
            abyssEmpState.IsUnderwater = true;
            abyssEmpState.MaxHp = 220f;
            var abyssEmpRes = mgr.ApplyDamageToShieldState(abyssEmpState, rawDamage: 20f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            AssertNear(abyssEmpRes.Absorbed, 55f, 0.01f, "Abyssal suit underwater EMP uses hardened 2.75x without 1.25x penalty (55 dmg)");
            AssertNear(abyssEmpState.CurrentHp, 165f, 0.01f, "Abyssal suit HP after underwater EMP == 165");
            AssertNear(abyssEmpState.EmpLockoutTimer, 0f, 0.01f, "EMP-hardened Abyssal suit non-breaking EMP hit must NOT trigger full offline EMP lockout");
            AssertNear(abyssEmpState.RechargeDelayTimer, 5.0f * 1.25f, 0.05f, "Abyssal suit non-breaking EMP hit stalls recharge delay by 1.25x");

            // Breaking EMP hit on Abyssal suit DOES trigger full 6.0s EMP lockout (without underwater 1.25x penalty)
            var abyssEmpBreakState = CreateTestShieldState(ShieldDefinitions.IdAegisAbyssDivingSuit, isEnabled: true, hasPower: true, currentHp: 220f);
            abyssEmpBreakState.IsUnderwater = true;
            abyssEmpBreakState.MaxHp = 220f;
            var abyssEmpBreakRes = mgr.ApplyDamageToShieldState(abyssEmpBreakState, rawDamage: 90f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            Assert(abyssEmpBreakRes.Broke, "90 raw EMP (247.5 eff) breaks 220 HP Abyssal suit");
            AssertNear(abyssEmpBreakState.EmpLockoutTimer, 6.0f, 0.01f, "Broken Abyssal suit underwater EMP lockout stays 6.0s (no 1.25x penalty)");

            var abyssFrontState = CreateTestShieldState(ShieldDefinitions.IdAegisAbyssDivingSuit, isEnabled: true, hasPower: true, currentHp: 220f);
            abyssFrontState.IsUnderwater = true;
            abyssFrontState.MaxHp = 220f;
            var abyssFrontRes = mgr.ApplyDamageToShieldState(abyssFrontState, rawDamage: 100f, isEmp: false, isEnergy: false, Vector2.Zero, 0f, abyssDef.FrontEfficiencyMultiplier, emitHitVfx: false);
            AssertNear(abyssFrontRes.Absorbed, 75f, 0.01f, "Abyssal suit 180-deg frontal arc takes 0.75x damage (75 dmg)");
            AssertNear(abyssFrontState.CurrentHp, 145f, 0.01f, "Abyssal suit HP after frontal hit == 145");

            // 3. Contrast unsealed Vanguard underwater: still pays 1.25x EMP damage & 1.25x EMP lockout on collapse (collapse-only threshold)
            var vangEmpState = CreateTestShieldState(ShieldDefinitions.IdVanguardHarness, isEnabled: true, hasPower: true, currentHp: 260f);
            vangEmpState.IsUnderwater = true;
            vangEmpState.MaxHp = 260f;
            var vangEmpRes = mgr.ApplyDamageToShieldState(vangEmpState, rawDamage: 20f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            AssertNear(vangEmpRes.Absorbed, 87.5f, 0.01f, "Unsealed Vanguard still pays 1.25x underwater EMP (20 * 3.5 * 1.25 = 87.5)");
            AssertNear(vangEmpState.EmpLockoutTimer, 0f, 0.01f, "Phase-hardened Vanguard non-breaking EMP hit must NOT trigger full offline EMP lockout");

            var vangEmpBreakState = CreateTestShieldState(ShieldDefinitions.IdVanguardHarness, isEnabled: true, hasPower: true, currentHp: 260f);
            vangEmpBreakState.IsUnderwater = true;
            vangEmpBreakState.MaxHp = 260f;
            var vangEmpBreakRes = mgr.ApplyDamageToShieldState(vangEmpBreakState, rawDamage: 80f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            Assert(vangEmpBreakRes.Broke, "80 raw underwater EMP breaks 260 HP Vanguard");
            AssertNear(vangEmpBreakState.EmpLockoutTimer, 10.0f, 0.01f, "Broken unsealed Vanguard underwater EMP lockout pays 1.25x (8.0 * 1.25 = 10.0s)");
        }

        private static void TestPersonalDivingSuitPressureBoostAndInstantClampOnCollapse()
        {
            var combatDef = RequireDef(ShieldDefinitions.IdAegisCombatDivingSuit);
            var abyssDef = RequireDef(ShieldDefinitions.IdAegisAbyssDivingSuit);
            var vanguardDef = RequireDef(ShieldDefinitions.IdVanguardHarness);

            // 1. Combat EVA Suit: 5000m base XML hull -> 6000m shield-boosted -> instant clamp back to 5000m on collapse/EMP/unpowered/OFF
            var character = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            var combatItem = CreateTestWearableItem(910, ShieldDefinitions.IdAegisCombatDivingSuit, 5000f);
            var combatState = new ShieldRuntimeState(combatItem, combatDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 140f,
                MaxHp = 140f,
                OwnerCharacter = character
            };

            character.PressureProtection = 5000f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Operational Combat Suit boosts PressureProtection to 6000m");
            Assert(combatState.AppliedPressureBoost, "AppliedPressureBoost set true when Combat Suit boosts pressure");

            // Confirm Barotrauma's monotonic setter alone would stay latched at 6000m even after XML OnWearing writes 5000m
            character.PressureProtection = 5000f;
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Barotrauma PressureProtection setter is monotonic (stays latched at 6000m)");

            // Shield collapses -> must IMMEDIATELY clamp character.pressureProtection back to 5000m
            combatState.CurrentHp = 0f;
            combatState.LockoutTimer = combatDef.CollapseLockout;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 5000f, 0.01f, "Collapsed Combat Suit clamps pressureProtection immediately to 5000m");
            Assert(!combatState.AppliedPressureBoost, "AppliedPressureBoost cleared after collapse clamp");

            // Re-enable -> EMP lockout clamps back to 5000m
            combatState.CurrentHp = 140f;
            combatState.LockoutTimer = 0f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Recovered Combat Suit restores 6000m boost");
            combatState.EmpLockoutTimer = 7.5f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 5000f, 0.01f, "EMP-locked Combat Suit clamps immediately to 5000m");
            Assert(!combatState.AppliedPressureBoost, "AppliedPressureBoost cleared after EMP clamp");

            // Re-enable -> battery drained clamps back to 5000m
            combatState.EmpLockoutTimer = 0f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Post-EMP Combat Suit restores 6000m boost");
            combatState.HasPower = false;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 5000f, 0.01f, "Unpowered Combat Suit clamps immediately to 5000m");

            // Re-enable -> toggle OFF clamps back to 5000m
            combatState.HasPower = true;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Re-powered Combat Suit restores 6000m boost");
            combatState.IsEnabled = false;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 5000f, 0.01f, "Disabled Combat Suit clamps immediately to 5000m");

            // 2. Abyssal Aegis Suit: 6300m base hull -> 7000m shield-boosted -> instant clamp back to 6300m; Husk/gene immunity untouched!
            var abyssChar = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            abyssChar.abilityFlags = AbilityFlags.ImmuneToPressure;
            var abyssItem = CreateTestWearableItem(911, ShieldDefinitions.IdAegisAbyssDivingSuit, 6300f);
            var abyssState = new ShieldRuntimeState(abyssItem, abyssDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 220f,
                MaxHp = 220f,
                OwnerCharacter = abyssChar
            };

            abyssChar.PressureProtection = 6300f;
            PersonalShieldManager.SyncPressureProtectionForState(abyssChar, abyssState);
            AssertNear(abyssChar.PressureProtection, 7000f, 0.01f, "Operational Abyssal Suit boosts PressureProtection to 7000m");
            Assert(abyssState.AppliedPressureBoost, "Abyssal Suit sets AppliedPressureBoost");

            abyssState.CurrentHp = 0f;
            abyssState.LockoutTimer = abyssDef.CollapseLockout;
            PersonalShieldManager.SyncPressureProtectionForState(abyssChar, abyssState);
            AssertNear(abyssChar.PressureProtection, 6300f, 0.01f, "Collapsed Abyssal Suit clamps immediately to 6300m hull depth");
            Assert(!abyssState.AppliedPressureBoost, "Abyssal Suit clears AppliedPressureBoost");
            Assert(abyssChar.abilityFlags.HasFlag(AbilityFlags.ImmuneToPressure), "Pressure clamp must NEVER clear AbilityFlags.ImmuneToPressure (Husk/gene immunity)");

            // 3. Vanguard Harness (0m base wearable): 4000m shield-boosted -> instant clamp back to 0m on collapse
            var vangChar = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            var vangItem = CreateTestWearableItem(912, ShieldDefinitions.IdVanguardHarness, 0f);
            var vangState = new ShieldRuntimeState(vangItem, vanguardDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 260f,
                MaxHp = 260f,
                OwnerCharacter = vangChar
            };

            PersonalShieldManager.SyncPressureProtectionForState(vangChar, vangState);
            AssertNear(vangChar.PressureProtection, 4000f, 0.01f, "Operational Vanguard boosts PressureProtection to 4000m");
            vangState.CurrentHp = 0f;
            vangState.LockoutTimer = vanguardDef.CollapseLockout;
            PersonalShieldManager.SyncPressureProtectionForState(vangChar, vangState);
            AssertNear(vangChar.PressureProtection, 0f, 0.01f, "Collapsed Vanguard clamps PressureProtection immediately to 0m");
        }

        private static void TestPersonalDivingSuitIsShieldStatusLightPreservesHeadlamp()
        {
            Assert(!PersonalShieldManager.IsShieldStatusLight(null), "null LightComponent returns false");

            var headlamp = (LightComponent)RuntimeHelpers.GetUninitializedObject(typeof(LightComponent));
            headlamp.PowerConsumption = 10f;
            headlamp.CastShadows = true;
            Assert(!PersonalShieldManager.IsShieldStatusLight(headlamp), "Diving suit headlamp (10 kW, CastShadows=true) must NOT be treated as shield status light");

            var poweredNoShadow = (LightComponent)RuntimeHelpers.GetUninitializedObject(typeof(LightComponent));
            poweredNoShadow.PowerConsumption = 10f;
            poweredNoShadow.CastShadows = false;
            Assert(!PersonalShieldManager.IsShieldStatusLight(poweredNoShadow), "Powered light (10 kW, CastShadows=false) must NOT be treated as shield status light");

            var shadowZeroPower = (LightComponent)RuntimeHelpers.GetUninitializedObject(typeof(LightComponent));
            shadowZeroPower.PowerConsumption = 0f;
            shadowZeroPower.CastShadows = true;
            Assert(!PersonalShieldManager.IsShieldStatusLight(shadowZeroPower), "Shadow-casting zero-power light must NOT be treated as shield status light");

            var shieldGlow = (LightComponent)RuntimeHelpers.GetUninitializedObject(typeof(LightComponent));
            shieldGlow.PowerConsumption = 0f;
            shieldGlow.CastShadows = false;
            Assert(PersonalShieldManager.IsShieldStatusLight(shieldGlow), "Aegis shield status light (0 kW, CastShadows=false) must return true");
        }

        private static void TestPersonalDivingSuitBatteryFilterIgnoresOxygenTank()
        {
            Assert(!PersonalShieldManager.IsBatteryCell(null), "null item is not a battery cell");

            var batteryCell = CreateTestTaggedItem(920, "batterycell", "smallitem", "loadable", "mobilebattery");
            var fulgCell = CreateTestTaggedItem(921, "fulguriumbatterycell", "smallitem", "loadable", "mobilebattery");
            var modBattery = CreateTestTaggedItem(922, "mod_heavy_battery_pack", "smallitem");
            var oxygenTank = CreateTestTaggedItem(923, "oxygentank", "smallitem", "oxygensource", "refillableoxygensource");
            var oxygeniteTank = CreateTestTaggedItem(924, "oxygenitetank", "smallitem", "oxygensource");
            var weldingFuel = CreateTestTaggedItem(925, "weldingfueltank", "smallitem", "weldingtoolfuel");

            Assert(PersonalShieldManager.IsBatteryCell(batteryCell), "batterycell (mobilebattery) must match IsBatteryCell");
            Assert(PersonalShieldManager.IsBatteryCell(fulgCell), "fulguriumbatterycell (mobilebattery) must match IsBatteryCell");
            Assert(PersonalShieldManager.IsBatteryCell(modBattery), "custom battery identifier fallback must match IsBatteryCell");
            Assert(!PersonalShieldManager.IsBatteryCell(oxygenTank), "oxygentank must be IGNORED by IsBatteryCell");
            Assert(!PersonalShieldManager.IsBatteryCell(oxygeniteTank), "oxygenitetank must be IGNORED by IsBatteryCell");
            Assert(!PersonalShieldManager.IsBatteryCell(weldingFuel), "weldingfueltank must be IGNORED by IsBatteryCell");
        }

        private static void TestPersonalDivingSuitStackingAndPairingWithHeliosBulwarkAndWeaponArms()
        {
            var combatDef = RequireDef(ShieldDefinitions.IdAegisCombatDivingSuit);
            var abyssDef = RequireDef(ShieldDefinitions.IdAegisAbyssDivingSuit);
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);
            var bulwarkDef = RequireDef(ShieldDefinitions.IdAegisProsthetic);

            // 1. Both diving suits are OuterClothes Personal360 shields — never active in Bag/hands/prosthetic slots
            foreach (var suitDef in new[] { combatDef, abyssDef })
            {
                Assert(PersonalShieldManager.IsValidActiveEquipSlot(suitDef, InvSlotType.OuterClothes), $"{suitDef.Identifier} valid in OuterClothes");
                Assert(!PersonalShieldManager.IsValidActiveEquipSlot(suitDef, InvSlotType.Bag), $"{suitDef.Identifier} invalid in Bag");
                Assert(!PersonalShieldManager.IsValidActiveEquipSlot(suitDef, InvSlotType.LeftHand), $"{suitDef.Identifier} invalid in LeftHand");
                Assert(!PersonalShieldManager.IsValidActiveEquipSlot(suitDef, InvSlotType.RightHand), $"{suitDef.Identifier} invalid in RightHand");
                Assert(!PersonalShieldManager.IsValidActiveEquipSlot(suitDef, InvSlotType.LeftHandProsthetic), $"{suitDef.Identifier} invalid in LeftHandProsthetic");
                Assert(!PersonalShieldManager.IsValidActiveEquipSlot(suitDef, InvSlotType.RightHandProsthetic), $"{suitDef.Identifier} invalid in RightHandProsthetic");
                Assert(!PersonalShieldManager.IsProstheticShieldDef(suitDef), $"{suitDef.Identifier} is NOT a prosthetic shield");

                // 2. Double-360 stacking with Helios-360 (priority 1): Diving Suit (priority 2) wins by default; AllowDouble360Stacking=true enables both
                var heliosState = new ShieldRuntimeState(null!, heliosDef) { IsEnabled = true };
                var suitState = new ShieldRuntimeState(null!, suitDef) { IsEnabled = true };
                var pair = new List<ShieldRuntimeState> { heliosState, suitState };

                PersonalShieldManager.EvaluatePersonalStacking(pair, allowDouble360: false, out var disabled);
                Assert(ReferenceEquals(disabled, heliosState), $"Helios-360 (prio 1) must be interference-disabled under {suitDef.Identifier} (prio 2)");
                Assert(heliosState.IsInterferenceDisabled && !suitState.IsInterferenceDisabled,
                    $"{suitDef.Identifier} remains active while Helios-360 is disabled");

                PersonalShieldManager.EvaluatePersonalStacking(pair, allowDouble360: true, out var disabledOverride);
                Assert(disabledOverride == null && !heliosState.IsInterferenceDisabled && !suitState.IsInterferenceDisabled,
                    $"AllowDouble360Stacking=true enables both Helios-360 and {suitDef.Identifier}");
            }

            // 3. Pairing with Bulwark Shield Arm + Cybernetic Weapon Arms (Blade/Arc) is unrestricted
            Assert(PersonalShieldManager.IsProstheticShieldDef(bulwarkDef), "Bulwark arm is a prosthetic shield");
            Assert(bulwarkDef.Category == ShieldCategory.PersonalDirectional && bulwarkDef.InterferencePriority == 0,
                "Bulwark arm is directional (priority 0) so it pairs cleanly alongside an OuterClothes Personal360 diving suit");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.LeftHandProsthetic, isItemProstheticShield: true, oppositeSlotHasDifferentProstheticShield: false),
                "Diving suit wearer can equip Bulwark Shield Arm in LeftHandProsthetic alongside a Blade/Arc weapon arm in RightHandProsthetic");
            Assert(!PersonalShieldManager.ShouldRejectDualProstheticSlot(InvSlotType.RightHandProsthetic, isItemProstheticShield: false, oppositeSlotHasDifferentProstheticShield: true),
                "Diving suit wearer can equip Blade/Arc weapon arm in RightHandProsthetic alongside Bulwark Shield Arm in LeftHandProsthetic");
        }

        private static void TestVanguardPhaseDischargeFriendlyFireVanillaParity()
        {
            var subA = CreateTestSubmarine(CharacterTeamType.Team1);
            var subB = CreateTestSubmarine(CharacterTeamType.Team2);

            var userTeam1 = CreateTestCharacter(CharacterTeamType.Team1, sub: subA);
            var crewTeam1 = CreateTestCharacter(CharacterTeamType.Team1, sub: subA);
            var combatPetTeam1 = CreateTestCharacter(CharacterTeamType.Team1, sub: subA); // e.g. Mudraptor_pet (inheritteam="true")
            var userTeam2 = CreateTestCharacter(CharacterTeamType.Team2, sub: subA);
            var crewTeam2 = CreateTestCharacter(CharacterTeamType.Team2, sub: subA);
            var friendlyNpcOrPet = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: false, sub: subA); // Outpost NPC / hatched pet
            var hostileGuard = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: true, sub: subA);
            var monster = CreateTestCharacter(CharacterTeamType.None, sub: subA);

            var deadTarget = CreateTestCharacter(CharacterTeamType.None, isDead: true, sub: subA);
            var removedTarget = CreateTestCharacter(CharacterTeamType.None, sub: subA);
            typeof(Entity).GetField("<Removed>k__BackingField", TestInstFlags)?.SetValue(removedTarget, true);
            Assert(removedTarget.Removed, "Mock removedTarget.Removed must be true");

            var otherSubTarget = CreateTestCharacter(CharacterTeamType.None, sub: subB);
            var evaTarget = CreateTestCharacter(CharacterTeamType.None, sub: null);
            var evaUser = CreateTestCharacter(CharacterTeamType.Team1, sub: null);
            var evaCrew = CreateTestCharacter(CharacterTeamType.Team1, sub: null);

            // 1. Null and wearer self -> ALWAYS false regardless of AllowFriendlyFire
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(null, crewTeam1, allowFriendlyFire: true),
                "Null user must return false");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, null, allowFriendlyFire: true),
                "Null target must return false");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, userTeam1, allowFriendlyFire: true),
                "Wearer self must be excluded when AllowFriendlyFire=true");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, userTeam1, allowFriendlyFire: false),
                "Wearer self must be excluded when AllowFriendlyFire=false");

            // 2. Same-team crewmates & inheritteam combat pets -> true when FF ON (SP / MP FF ON), false when FF OFF
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, crewTeam1, allowFriendlyFire: true),
                "Team1 crewmate must be affected when AllowFriendlyFire=true");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, crewTeam1, allowFriendlyFire: false),
                "Team1 crewmate must be spared when AllowFriendlyFire=false");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, combatPetTeam1, allowFriendlyFire: true),
                "Same-team combat pet (Team1) must be affected when AllowFriendlyFire=true");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, combatPetTeam1, allowFriendlyFire: false),
                "Same-team combat pet (Team1) must be spared when AllowFriendlyFire=false");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam2, crewTeam2, allowFriendlyFire: true),
                "Team2 crewmate must be affected when AllowFriendlyFire=true");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam2, crewTeam2, allowFriendlyFire: false),
                "Team2 crewmate must be spared when AllowFriendlyFire=false");

            // 3. FriendlyNPC (peaceful outpost NPCs & hatched pets) -> true in BOTH FF ON and FF OFF (exact vanilla Character.DamageLimb parity)
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, friendlyNpcOrPet, allowFriendlyFire: true),
                "FriendlyNPC / hatched pet must be affected when AllowFriendlyFire=true");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, friendlyNpcOrPet, allowFriendlyFire: false),
                "FriendlyNPC / hatched pet must be affected when AllowFriendlyFire=false (vanilla DamageLimb parity)");

            // 4. Hostiles (opposing team, TeamID.None monsters, turned-hostile FriendlyNPC) -> ALWAYS true
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, userTeam2, allowFriendlyFire: true),
                "Opposing Team2 enemy must be affected when AllowFriendlyFire=true");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, userTeam2, allowFriendlyFire: false),
                "Opposing Team2 enemy must be affected when AllowFriendlyFire=false");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam2, userTeam1, allowFriendlyFire: false),
                "Opposing Team1 enemy (from Team2 wearer) must be affected when AllowFriendlyFire=false");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, monster, allowFriendlyFire: true),
                "Monster (TeamID.None) must be affected when AllowFriendlyFire=true");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, monster, allowFriendlyFire: false),
                "Monster (TeamID.None) must be affected when AllowFriendlyFire=false");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, hostileGuard, allowFriendlyFire: true),
                "Turned-hostile FriendlyNPC must be affected when AllowFriendlyFire=true");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, hostileGuard, allowFriendlyFire: false),
                "Turned-hostile FriendlyNPC must be affected when AllowFriendlyFire=false");

            // 5. Dead, removed, and cross-submarine targets -> ALWAYS false; same EVA space -> respects FF
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, deadTarget, allowFriendlyFire: true),
                "Dead target must be excluded");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, removedTarget, allowFriendlyFire: true),
                "Removed target must be excluded");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, otherSubTarget, allowFriendlyFire: true),
                "Target on different submarine must be excluded");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(userTeam1, evaTarget, allowFriendlyFire: true),
                "Exterior EVA target must be excluded for indoor wearer");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(evaUser, monster, allowFriendlyFire: true),
                "Indoor target must be excluded for exterior EVA wearer");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(evaUser, evaTarget, allowFriendlyFire: false),
                "Exterior EVA monster must be affected by exterior EVA wearer");
            Assert(PersonalShieldManager.ShouldPhaseDischargeAffectTarget(evaUser, evaCrew, allowFriendlyFire: true),
                "Exterior EVA crewmate must be affected when AllowFriendlyFire=true");
            Assert(!PersonalShieldManager.ShouldPhaseDischargeAffectTarget(evaUser, evaCrew, allowFriendlyFire: false),
                "Exterior EVA crewmate must be spared when AllowFriendlyFire=false");

            // 6. Live session sanity check for IsFriendlyFireAllowed()
            if (Assembly.GetEntryAssembly() != null)
            {
                bool expectedFf = GameMain.NetworkMember == null ||
                                  (GameMain.NetworkMember.ServerSettings?.AllowFriendlyFire ?? true);
                Assert(PersonalShieldManager.IsFriendlyFireAllowed() == expectedFf,
                    "Live session IsFriendlyFireAllowed() must match vanilla NetworkMember / ServerSettings.AllowFriendlyFire");
            }
        }
    }
}

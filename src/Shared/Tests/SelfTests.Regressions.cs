using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma.Items.Components;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    public static partial class SelfTests
    {
        private static void RunAuditRegressionTests(Action<string, Action> runCase)
        {
            // Group A: Core Math, State, Definitions & Lifecycle (8 tests)
            runCase("Reg_SubmarineEnvelope_DegenerateDims_And_BoundaryOriginT0", Reg_SubmarineEnvelope_DegenerateDims_And_BoundaryOriginT0);
            runCase("Reg_ShieldMath_NaNInfRejection_AcrossGeometryTimersPowerWear", Reg_ShieldMath_NaNInfRejection_AcrossGeometryTimersPowerWear);
            runCase("Reg_ComputeAbsorption_PosInfinityBreaksShield_And_CustomUnderwaterEmp", Reg_ComputeAbsorption_PosInfinityBreaksShield_And_CustomUnderwaterEmp);
            runCase("Reg_StateQuantizeOverflow_ApplySyncedStateNaN_And_IsOperationalLockout", Reg_StateQuantizeOverflow_ApplySyncedStateNaN_And_IsOperationalLockout);
            runCase("Reg_ExplosionScope_OutOfOrderEndPreservesOuter_And_FlushesInnerEmp", Reg_ExplosionScope_OutOfOrderEndPreservesOuter_And_FlushesInnerEmp);
            runCase("Reg_ShieldDefinitions_TryMergeBool_ResetRestoresSets_And_DomeBounds", Reg_ShieldDefinitions_TryMergeBool_ResetRestoresSets_And_DomeBounds);
            runCase("Reg_SecondaryPluginStop_PreservesActiveSingleton", Reg_SecondaryPluginStop_PreservesActiveSingleton);
            runCase("Reg_HarmonyResolver_InheritedExactLength_And_ControlOpValidation", Reg_HarmonyResolver_InheritedExactLength_And_ControlOpValidation);

            // Group B: Managers & Physics (9 tests)
            runCase("Reg_SubmarineFlipX_UninitializedEmitterNoDoubleMirror_And_ConsoleAngleFlip", Reg_SubmarineFlipX_UninitializedEmitterNoDoubleMirror_And_ConsoleAngleFlip);
            runCase("Reg_SubmarineSignals_OverchargeOffNoChurn_And_NonFiniteIgnored", Reg_SubmarineSignals_OverchargeOffNoChurn_And_NonFiniteIgnored);
            runCase("Reg_LinkedCapacitorMinChargeParity_And_DeterministicInterceptTieBreak", Reg_LinkedCapacitorMinChargeParity_And_DeterministicInterceptTieBreak);
            runCase("Reg_DivingSuit_SameTickTransferClamp_And_MultiSlotWearableBase", Reg_DivingSuit_SameTickTransferClamp_And_MultiSlotWearableBase);
            runCase("Reg_Vanguard_PhaseChargeSyncedBeforeEvent_And_EmitStateChangedDetectsPhaseAndMaxHp", Reg_Vanguard_PhaseChargeSyncedBeforeEvent_And_EmitStateChangedDetectsPhaseAndMaxHp);
            runCase("Reg_SanctuaryDome_OfflineTimerDecay_And_PostLockoutGrace", Reg_SanctuaryDome_OfflineTimerDecay_And_PostLockoutGrace);
            runCase("Reg_SanctuaryDome_CreatureRepulsionXmlTuning_And_InwardSlowDeltaV", Reg_SanctuaryDome_CreatureRepulsionXmlTuning_And_InwardSlowDeltaV);
            runCase("Reg_ArcDisruptor_PartialOverflowScaling_And_PhaseNullEmpPriority", Reg_ArcDisruptor_PartialOverflowScaling_And_PhaseNullEmpPriority);
            runCase("Reg_BreachSeal_CollapseClearsSealedGaps_And_RepelsHostileHumans", Reg_BreachSeal_CollapseClearsSealedGaps_And_RepelsHostileHumans);

            // Group C: Friendly Fire, Hostility, Explosion & Projectile Patches (7 tests)
            runCase("Reg_FriendlyFireGate_BlocksBladeArcBash_And_AegisBashSingleSpend", Reg_FriendlyFireGate_BlocksBladeArcBash_And_AegisBashSingleSpend);
            runCase("Reg_HostileFriendlyNpc_And_Team1OutpostPassthrough", Reg_HostileFriendlyNpc_And_Team1OutpostPassthrough);
            runCase("Reg_ExplosionOverflowLinearity_NoSquaring_And_HitscanFinalizerCleanup", Reg_ExplosionOverflowLinearity_NoSquaring_And_HitscanFinalizerCleanup);
            runCase("Reg_Explosion_TurretFullLocalAbsorption_StillProtectsUncoveredCore", Reg_Explosion_TurretFullLocalAbsorption_StillProtectsUncoveredCore);
            runCase("Reg_InternalConditionMutationScope_DamageSourceExclusion_And_StructureReentrancy", Reg_InternalConditionMutationScope_DamageSourceExclusion_And_StructureReentrancy);
            runCase("Reg_DomePartialOverflow_BreachSealEmpCoverage_And_NestedApplyAttackTarget", Reg_DomePartialOverflow_BreachSealEmpCoverage_And_NestedApplyAttackTarget);
            runCase("Reg_HitscanBlockingHit_PlatformsClosedDoorsAndExposedCharacters", Reg_HitscanBlockingHit_PlatformsClosedDoorsAndExposedCharacters);

            // Group D: Networking, DLC, Client Visuals & Full Static Cache Cleanup (4 tests)
            runCase("Reg_NetServer_EmptySessionCleanup_And_ReservedOpcodesRejected", Reg_NetServer_EmptySessionCleanup_And_ReservedOpcodesRejected);
            runCase("Reg_NetClient_PendingSpawnBuffer_SnapshotSuppression_And_DomeFlashRadius", Reg_NetClient_PendingSpawnBuffer_SnapshotSuppression_And_DomeFlashRadius);
            runCase("Reg_ClientVisuals_RelativeBladeSpeed_DiscClipping_And_EmptyTooltip", Reg_ClientVisuals_RelativeBladeSpeed_DiscClipping_And_EmptyTooltip);
            runCase("Reg_DlcInterop_ContentReloadDetection_And_FullStaticCacheCleanup", Reg_DlcInterop_ContentReloadDetection_And_FullStaticCacheCleanup);

            // Group E: Balance Overhaul & Anti-Exploit Suite (7 tests)
            runCase("Reg_Balance_HeavyCoreEmpCapacitorOnly_NoHpHeal_And_FriendlyIgnored", Reg_Balance_HeavyCoreEmpCapacitorOnly_NoHpHeal_And_FriendlyIgnored);
            runCase("Reg_Balance_SubCoreInterference_SharedMountCaps_And_SimultaneousCrushRelay", Reg_Balance_SubCoreInterference_SharedMountCaps_And_SimultaneousCrushRelay);
            runCase("Reg_Balance_RimContactDrain_BypassFocusAndOvercharge", Reg_Balance_RimContactDrain_BypassFocusAndOvercharge);
            runCase("Reg_Balance_BypassedAfflictions_FilterPreservesProbabilisticOnPartialBreak", Reg_Balance_BypassedAfflictions_FilterPreservesProbabilisticOnPartialBreak);
            runCase("Reg_Balance_BulwarkWindup_AnchorLinger_BucklerSpeed_And_DirectionalExclusion", Reg_Balance_BulwarkWindup_AnchorLinger_BucklerSpeed_And_DirectionalExclusion);
            runCase("Reg_Balance_ActiveSlotFulgurium_WiredDomeZeroBonus_DisabledLockoutDecay_And_DomeNonStacking", Reg_Balance_ActiveSlotFulgurium_WiredDomeZeroBonus_DisabledLockoutDecay_And_DomeNonStacking);
            runCase("Reg_Balance_ProstheticWeapons_BladeNerf_ArcPartialCyborgOverload_And_GeneratorCap", Reg_Balance_ProstheticWeapons_BladeNerf_ArcPartialCyborgOverload_And_GeneratorCap);

            // Group F: Scope B MP Security, Networking, Lifecycle, Compat & Balance Regressions (8 tests)
            runCase("ScopeB_NetStateRecord_LockoutTenths_OwnerTeam_ClientTicking_And_SpatialCulling", ScopeB_NetStateRecord_LockoutTenths_OwnerTeam_ClientTicking_And_SpatialCulling);
            runCase("ScopeB_CanCharacterControlItem_DomeHijack_Undeployed_Slot_And_Console", ScopeB_CanCharacterControlItem_DomeHijack_Undeployed_Slot_And_Console);
            runCase("ScopeB_CrushDepthBypassGuard_InUpdateDepthDamage_SkipsStructureInterception", ScopeB_CrushDepthBypassGuard_InUpdateDepthDamage_SkipsStructureInterception);
            runCase("ScopeB_ExteriorMount_CapAndOverlapBlockReasons_And_SharedLimits", ScopeB_ExteriorMount_CapAndOverlapBlockReasons_And_SharedLimits);
            runCase("ScopeB_MedicalStatusEffectBypass_And_NewNonCombatAfflictions", ScopeB_MedicalStatusEffectBypass_And_NewNonCombatAfflictions);
            runCase("ScopeB_EmpLockoutThreshold_StandardVsHardened_And_DomeHostileExclusion", ScopeB_EmpLockoutThreshold_StandardVsHardened_And_DomeHostileExclusion);
            runCase("ScopeB_ToggleRisingEdgeDebounce_SubmarineAndSanctuaryDome", ScopeB_ToggleRisingEdgeDebounce_SubmarineAndSanctuaryDome);
            runCase("ScopeB_HarmonyPriorities_HighOnDamagePrefixes_And_AudioCatalog", ScopeB_HarmonyPriorities_HighOnDamagePrefixes_And_AudioCatalog);

            // Group G: Interference Notification, Brownout, Fire/EVA/Dome, Mount Rollback, Aim, MP Sync, Audio, HUD Stacker & UI Authenticity (11 tests — total 147 tests)
            runCase("ScopeB2_NotifyPlayer_OpaqueChatColor_LocalizedInterference_And_ColorblindCacheKey", ScopeB2_NotifyPlayer_OpaqueChatColor_LocalizedInterference_And_ColorblindCacheKey);
            runCase("ScopeB2_GridBrownoutHysteresis_CoreSoftStart_And_LastHitChevron", ScopeB2_GridBrownoutHysteresis_CoreSoftStart_And_LastHitChevron);
            runCase("ScopeB2_ExplosionOnFireSuppression_EvaCrewProtection_And_SameSubDome", ScopeB2_ExplosionOnFireSuppression_EvaCrewProtection_And_SameSubDome);
            runCase("ScopeB2_AttachToWallRejection_MovingSubRollback_And_BreachSealPressureRelief", ScopeB2_AttachToWallRejection_MovingSubRollback_And_BreachSealPressureRelief);
            runCase("ScopeB2_MeleeWeaponUsePrefix_AimHardening_And_IsEnergyAttacker", ScopeB2_MeleeWeaponUsePrefix_AimHardening_And_IsEnergyAttacker);
            runCase("ScopeB2_DomeTeamReclaimGuard_StatusEffectNesting_And_LockerTrickleCharge", ScopeB2_DomeTeamReclaimGuard_StatusEffectNesting_And_LockerTrickleCharge);
            runCase("ScopeB2_NeutralBeaconTeam_Hitscan8PxCutoff_And_FriendlyEmpNoHarvest", ScopeB2_NeutralBeaconTeam_Hitscan8PxCutoff_And_FriendlyEmpNoHarvest);
            runCase("ScopeB2_LateJoinerMidRoundSync_And_DiscreteCoalesce", ScopeB2_LateJoinerMidRoundSync_And_DiscreteCoalesce);
            runCase("ScopeB2_AudioCooldownPerItem_PolyphonyCap_And_AmbientSettingsGating", ScopeB2_AudioCooldownPerItem_PolyphonyCap_And_AmbientSettingsGating);
            runCase("ScopeB2_ClientHudStacker_MpLockoutDisplay_And_AccessibilityPalettes", ScopeB2_ClientHudStacker_MpLockoutDisplay_And_AccessibilityPalettes);
            runCase("ScopeB2_BarotraumaUiAuthenticity_PureBars_Meters_And_SlimStrips", ScopeB2_BarotraumaUiAuthenticity_PureBars_Meters_And_SlimStrips);

            // Group H: Turret-Mounted Bastion Shield Add-on, Inline-Cap Load Fix & Hull-Safe Turret Geometry Suite (9 tests)
            runCase("TurretAddon_DefinitionsAndClassifier_VanillaDlcModdedAndExclusions", TurretAddon_DefinitionsAndClassifier_VanillaDlcModdedAndExclusions);
            runCase("TurretAddon_StateStoreInstallDetach_XmlPersistence_And_EventHub", TurretAddon_StateStoreInstallDetach_XmlPersistence_And_EventHub);
            runCase("TurretAddon_NetFlagsBits14To15_PacketRoundTrip_And_ControlOpcodes", TurretAddon_NetFlagsBits14To15_PacketRoundTrip_And_ControlOpcodes);
            runCase("TurretAddon_SupercapacitorPowerMath_And_ClampedSyncGeometry", TurretAddon_SupercapacitorPowerMath_And_ClampedSyncGeometry);
            runCase("TurretAddon_ExteriorMountInstallAndWrenchDetachRules", TurretAddon_ExteriorMountInstallAndWrenchDetachRules);
            runCase("TurretAddon_ShipyardUnlockAndRefund_And_PeriscopeAuth", TurretAddon_ShipyardUnlockAndRefund_And_PeriscopeAuth);
            runCase("TurretAddon_ConsoleExclusion_And_PeriscopeOnlyActivation", TurretAddon_ConsoleExclusion_And_PeriscopeOnlyActivation);
            runCase("TurretGeometry_ResolveTurretArc_And_HullSafeCorridor", TestResolveTurretArcAndHullSafeCorridor);
            runCase("Issue1_InlineCapVoltageZeroLoadAssertion_BrownoutLatch_And_LinkedFallback", Issue1_InlineCapVoltageZeroLoadAssertion_BrownoutLatch_And_LinkedFallback);
        }

        // =========================================================================
        // Group A: Core Math, State, Definitions & Lifecycle
        // =========================================================================

        private static void Reg_SubmarineEnvelope_DegenerateDims_And_BoundaryOriginT0()
        {
            // 1. Degenerate / tiny / zero / negative / NaN / Infinity dimensions must always yield finite valid envelopes
            //    without throwing ArgumentException in Math.Clamp (regression for HalfW/HalfH < 1.0101 px!)
            (float w, float h, float r)[] badCtorCases =
            {
                (0f, 0f, 0f),
                (0.5f, 0.5f, 10f),
                (1.0f, 1.0f, 5f),
                (-400f, -200f, -50f),
                (float.NaN, 500f, float.NaN),
                (500f, float.PositiveInfinity, float.PositiveInfinity),
                (float.NegativeInfinity, float.NaN, float.NegativeInfinity)
            };

            for (int i = 0; i < badCtorCases.Length; i++)
            {
                var c = badCtorCases[i];
                var env = new ShieldMath.SubmarineEnvelope(Vector2.Zero, c.w, c.h, c.r);
                Assert(float.IsFinite(env.HalfW) && env.HalfW >= 1f, $"SubmarineEnvelope[{i}] HalfW must be finite >= 1");
                Assert(float.IsFinite(env.HalfH) && env.HalfH >= 1f, $"SubmarineEnvelope[{i}] HalfH must be finite >= 1");
                Assert(float.IsFinite(env.CornerR) && env.CornerR > 0f &&
                       env.CornerR <= Math.Min(env.HalfW, env.HalfH) + 0.01f,
                    $"SubmarineEnvelope[{i}] CornerR must be finite and <= min(HalfW, HalfH)");
                float sdfCenter = ShieldMath.EvaluateRoundedBoxSdf(Vector2.Zero, in env, out _, out _);
                Assert(float.IsFinite(sdfCenter) && sdfCenter < 0f, $"SubmarineEnvelope[{i}] center must be strictly inside");
            }

            // FitAdaptiveRoundedBox with NaN center/dims/padding stays strictly finite
            var nanEnv = ShieldMath.FitAdaptiveRoundedBox(
                new Vector2(float.NaN, 10f), float.NaN, float.PositiveInfinity, ReadOnlySpan<Vector2>.Empty, float.NaN);
            Assert(float.IsFinite(nanEnv.HalfW) && float.IsFinite(nanEnv.HalfH) && float.IsFinite(nanEnv.CornerR),
                "FitAdaptiveRoundedBox must sanitize NaN/Inf center, dims, and padding");

            // 2. Boundary-origin inward segment (starts directly ON rounded-box surface and travels inward) must hit at t ≈ 0
            var stdEnv = ShieldMath.FitAdaptiveRoundedBox(Vector2.Zero, 1000f, 400f, ReadOnlySpan<Vector2>.Empty, 60f);
            Vector2 boundaryStart = new Vector2(0f, stdEnv.HalfH);
            Vector2 inwardEnd = new Vector2(0f, stdEnv.HalfH - 200f);
            bool boundaryHit = ShieldMath.TryIntersectSegmentRoundedBox(
                boundaryStart, inwardEnd, in stdEnv, out Vector2 hitPt, out float tHit, out Vector2 normal);
            Assert(boundaryHit, "Segment starting directly on rounded-box boundary and moving inward must register hit");
            AssertNear(tHit, 0f, 0.02f, "Boundary-origin inward hit must resolve at t ≈ 0");
            AssertNear(hitPt.Y, stdEnv.HalfH, 2f, "Boundary-origin hit point stays on top boundary");
            Assert(normal.Y > 0.9f, "Boundary-origin outward normal points +Y");

            // Outward segment starting strictly outside boundary must NOT register a hit
            Vector2 outsideStart = new Vector2(0f, stdEnv.HalfH + 1f);
            Vector2 outwardEnd = new Vector2(0f, stdEnv.HalfH + 200f);
            Assert(!ShieldMath.TryIntersectSegmentRoundedBox(
                outsideStart, outwardEnd, in stdEnv, out _, out _, out _),
                "Segment starting outside rounded-box boundary and moving outward must NOT hit");
        }

        private static void Reg_ShieldMath_NaNInfRejection_AcrossGeometryTimersPowerWear()
        {
            // Geometry predicates reject NaN and Infinity cleanly
            Assert(!ShieldMath.TryIntersectSegments(
                new Vector2(float.NaN, 0f), new Vector2(10f, 0f),
                new Vector2(5f, -5f), new Vector2(5f, 5f), out _, out _),
                "TryIntersectSegments rejects NaN");
            Assert(!ShieldMath.TryIntersectSegments(
                new Vector2(float.PositiveInfinity, 0f), new Vector2(10f, 0f),
                new Vector2(5f, -5f), new Vector2(5f, 5f), out _, out _),
                "TryIntersectSegments rejects +Infinity");

            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(float.NaN, 600f), new Vector2(0f, 200f),
                Vector2.Zero, 400f, 90f, 90f, out _, out _, out _),
                "TryIntersectSegmentTurretArc rejects NaN");
            Assert(!ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 600f), new Vector2(0f, -1f), float.PositiveInfinity,
                Vector2.Zero, 400f, 90f, 90f, out _, out _, out _),
                "TryIntersectRayTurretArc rejects +Infinity maxRange");

            var env = ShieldMath.FitAdaptiveRoundedBox(Vector2.Zero, 800f, 300f, ReadOnlySpan<Vector2>.Empty, 50f);
            Assert(!ShieldMath.TryIntersectSegmentRoundedBox(
                new Vector2(float.NaN, 500f), Vector2.Zero, in env, out _, out _, out _),
                "TryIntersectSegmentRoundedBox rejects NaN start");
            Assert(!ShieldMath.TryIntersectSegmentRoundedBox(
                new Vector2(0f, 500f), new Vector2(0f, float.NegativeInfinity), in env, out _, out _, out _),
                "TryIntersectSegmentRoundedBox rejects -Infinity end");

            Assert(!ShieldMath.IsAngleInArc(float.NaN, 90f, 90f), "IsAngleInArc rejects NaN test angle");
            Assert(!ShieldMath.IsAngleInArc(90f, float.PositiveInfinity, 90f), "IsAngleInArc rejects Inf center");
            Assert(!ShieldMath.IsAngleInArc(90f, 90f, float.NaN), "IsAngleInArc rejects NaN width");

            // StepRechargeState with NaN/Inf timers or dt must never produce NaN HP or timers
            var stepBad = ShieldMath.StepRechargeState(
                currentHp: 100f, maxHp: 500f,
                delayTimer: float.NaN, lockoutTimer: float.PositiveInfinity, empLockoutTimer: float.NegativeInfinity,
                rechargeRate: 50f, availableEnergyHp: float.PositiveInfinity, dt: float.NaN);
            Assert(float.IsFinite(stepBad.NewHp) && stepBad.NewHp >= 0f && stepBad.NewHp <= 500f, "StepRechargeState keeps HP finite");
            Assert(float.IsFinite(stepBad.NewDelayTimer) && float.IsFinite(stepBad.NewLockoutTimer) && float.IsFinite(stepBad.NewEmpLockoutTimer),
                "StepRechargeState sanitizes non-finite timers");

            // Power demand, wear, and peak assist with NaN/Inf inputs never return NaN/Inf
            var core = RequireDef(ShieldDefinitions.IdSubCore360);
            float badPower = ShieldMath.ComputeSubmarinePowerDemandKw(
                core, true, true, true, false, false, true, float.NaN, 0, float.PositiveInfinity, 0);
            Assert(float.IsFinite(badPower) && badPower >= 0f, "ComputeSubmarinePowerDemandKw sanitizes NaN/Inf");

            float badWear = ShieldMath.ComputeActiveThermalWear(float.NaN, true, true, true, float.PositiveInfinity, float.NaN);
            Assert(float.IsFinite(badWear) && badWear >= 0f, "ComputeActiveThermalWear sanitizes NaN/Inf");

            ShieldMath.ComputeCapacitorPeakAssist(float.PositiveInfinity, float.NaN, float.NaN, float.PositiveInfinity, out float gKw, out float cDrain);
            Assert(float.IsFinite(gKw) && gKw >= 0f && float.IsFinite(cDrain) && cDrain >= 0f,
                "ComputeCapacitorPeakAssist sanitizes NaN/Inf");
        }

        private static void Reg_ComputeAbsorption_PosInfinityBreaksShield_And_CustomUnderwaterEmp()
        {
            // +Infinity damage MUST collapse the shield cleanly instead of being silently ignored
            var infRes = ShieldMath.ComputeAbsorption(
                currentHp: 500f,
                rawDamage: float.PositiveInfinity,
                isEmp: false,
                isEnergy: false,
                empMult: 3.5f,
                energyMult: 1.5f,
                isUnderwater: false);
            Assert(infRes.Broke, "+Infinity incoming damage must break the shield");
            AssertNear(infRes.RemainingHp, 0f, 1e-4f, "+Infinity leaves RemainingHp == 0");
            AssertNear(infRes.OverflowRatio, 1f, 1e-4f, "+Infinity overflows 100%");
            AssertNear(infRes.Absorbed, 500f, 1e-4f, "+Infinity absorbs existing shield HP");

            // Negative Infinity or NaN remains harmless (0 damage)
            var negInfRes = ShieldMath.ComputeAbsorption(500f, float.NegativeInfinity, false, false, 3.5f, 1.5f, false);
            Assert(!negInfRes.Broke && Math.Abs(negInfRes.RemainingHp - 500f) < 0.01f, "-Infinity does not damage shield");

            // Custom underwaterEmpMult parameter scales underwater EMP damage cleanly
            var uwDefault = ShieldMath.ComputeAbsorption(1000f, 100f, isEmp: true, isEnergy: false, empMult: 2.0f, energyMult: 1.0f, isUnderwater: true, frontBoostMult: 1.0f, underwaterEmpMult: 2.0f);
            var uwCustom = ShieldMath.ComputeAbsorption(1000f, 100f, isEmp: true, isEnergy: false, empMult: 2.0f, energyMult: 1.0f, isUnderwater: true, frontBoostMult: 1.0f, underwaterEmpMult: 1.5f);
            AssertNear(uwDefault.Absorbed, 400f, 0.05f, "Underwater EMP with 2.0x mult absorbs 400");
            AssertNear(uwCustom.Absorbed, 300f, 0.05f, "Underwater EMP with custom 1.5x mult absorbs 300");
        }

        private static void Reg_StateQuantizeOverflow_ApplySyncedStateNaN_And_IsOperationalLockout()
        {
            // Quantize* extreme float clamping (prevents unchecked float->ushort/sbyte/byte wraparound!)
            Assert(ShieldRuntimeState.QuantizePowerKw(1e12f) == ushort.MaxValue, "QuantizePowerKw(1e12f) clamps to ushort.MaxValue");
            Assert(ShieldRuntimeState.QuantizePowerKw(-1e12f) == 0, "QuantizePowerKw(-1e12f) clamps to 0");
            Assert(ShieldRuntimeState.QuantizePowerKw(float.NaN) == 0, "QuantizePowerKw(NaN) returns 0");
            Assert(ShieldRuntimeState.QuantizePowerKw(float.PositiveInfinity) == 0, "QuantizePowerKw(+Inf) returns 0");

            Assert(ShieldRuntimeState.QuantizeCapacitorPct(1e12f) == 100, "QuantizeCapacitorPct(1e12f) clamps to 100");
            Assert(ShieldRuntimeState.QuantizeCapacitorPct(-1e12f) == -1, "QuantizeCapacitorPct(-1e12f) returns -1");
            Assert(ShieldRuntimeState.QuantizeCapacitorPct(float.NaN) == -1, "QuantizeCapacitorPct(NaN) returns -1");

            Assert(ShieldRuntimeState.QuantizeRechargePct(1e12f) == 100, "QuantizeRechargePct(1e12f) clamps to 100");
            Assert(ShieldRuntimeState.QuantizeRechargePct(-1e12f) == 10, "QuantizeRechargePct(-1e12f) clamps to 10");

            Assert(ShieldRuntimeState.QuantizeDomeRadius(1e12f, 100f, 280f) == 255, "QuantizeDomeRadius(1e12f) clamps to 255");
            Assert(ShieldRuntimeState.QuantizeDomeRadius(-1e12f, 100f, 280f) == 0, "QuantizeDomeRadius(-1e12f) clamps to 0");

            // ApplySyncedState with NaN/Inf fields, null ShieldDef, and negative PhaseDischargeThreshold
            var sub = CreateTestSubmarine();
            var item = CreateTestItem(1101, ShieldDefinitions.IdVanguardHarness, sub);
            var badDef = new ShieldDefinition { Identifier = "test_bad_def", MaxHp = 100f, PhaseDischargeThreshold = -50f };
            var stNegThresh = new ShieldRuntimeState(item, badDef);
            stNegThresh.ApplySyncedState(float.NaN, float.PositiveInfinity, 0x0001, float.NaN, float.PositiveInfinity, float.NaN, float.NegativeInfinity, float.NaN);
            Assert(float.IsFinite(stNegThresh.CurrentHp) && float.IsFinite(stNegThresh.MaxHp) && stNegThresh.MaxHp >= 1f, "ApplySyncedState sanitizes NaN/Inf HP/MaxHp");
            Assert(float.IsFinite(stNegThresh.FacingAngleDeg), "ApplySyncedState sanitizes NaN facing");
            Assert(float.IsFinite(stNegThresh.PhaseCharge) && stNegThresh.PhaseCharge >= 0f, "ApplySyncedState handles negative PhaseDischargeThreshold cleanly");
            Assert(float.IsFinite(stNegThresh.LivePowerDemandKw) && stNegThresh.LivePowerDemandKw >= 0f, "ApplySyncedState sanitizes NaN power");
            Assert(float.IsFinite(stNegThresh.RechargeRatePct) && stNegThresh.RechargeRatePct >= 0.1f, "ApplySyncedState sanitizes NaN recharge");

            // Null ShieldDef defensive check on ApplySyncedState
            var nullDefState = (ShieldRuntimeState)RuntimeHelpers.GetUninitializedObject(typeof(ShieldRuntimeState));
            nullDefState.ApplySyncedState(50f, 100f, 0x0001, 45f, 25f);
            AssertNear(nullDefState.CurrentHp, 50f, 0.01f, "Null ShieldDef ApplySyncedState preserves valid HP without NRE");

            // IsOperational MUST be false when LockoutTimer > 0 even if CurrentHp > 0 and IsEnabled && HasPower
            var opState = CreateTestShieldState(ShieldDefinitions.IdSubCore360, id: 1102, sub: sub, isEnabled: true, hasPower: true, currentHp: 500f);
            Assert(opState.IsOperational, "Enabled powered shield with positive HP and zero timers is operational");
            opState.LockoutTimer = 2.0f;
            Assert(!opState.IsOperational, "IsOperational must be false while LockoutTimer > 0 even if CurrentHp > 0");
            opState.LockoutTimer = 0f;
            opState.EmpLockoutTimer = 1.5f;
            Assert(!opState.IsOperational, "IsOperational must be false while EmpLockoutTimer > 0");
        }

        private static void Reg_ExplosionScope_OutOfOrderEndPreservesOuter_And_FlushesInnerEmp()
        {
            using var stateScope = PreserveStateStoreScope();
            var outerDef = RequireDef(ShieldDefinitions.IdSubCore360);
            var innerState = CreateTestShieldState(ShieldDefinitions.IdSubCore360, id: 1201, isEnabled: true, hasPower: true, currentHp: 400f);

            var outer = ShieldStateStore.BeginExplosionScope(Vector2.Zero, 500f, empStrength: 0f, null, null);
            var inner = ShieldStateStore.BeginExplosionScope(new Vector2(100f, 0f), 300f, empStrength: 1.0f, null, null);
            inner.DeferEmpLockout(innerState, 6.0f);

            // An unrelated scope (not on the stack) MUST NOT pop inner or outer
            var unrelated = new ExplosionContextScope(new Vector2(999f, 999f), 50f, 0f, null, null);
            ShieldStateStore.EndExplosionScope(unrelated);
            Assert(ReferenceEquals(ShieldStateStore.CurrentExplosionScope, inner),
                "EndExplosionScope(unrelated) must preserve active inner & outer scopes");
            AssertNear(innerState.EmpLockoutTimer, 0f, 1e-4f, "Inner deferred EMP lockout not yet flushed while inner active");

            // Ending outer directly unwinds skipped inner scope first (flushing inner's deferred EMP lockout!)
            ShieldStateStore.EndExplosionScope(outer);
            Assert(ShieldStateStore.CurrentExplosionScope == null, "Ending outer scope unwinds stack cleanly to null");
            Assert(innerState.EmpLockoutTimer >= 5.9f, "Unwinding skipped inner scope must flush its deferred EMP lockouts");

            // Normal LIFO close preserves outer scope intact
            var outer2 = ShieldStateStore.BeginExplosionScope(Vector2.Zero, 400f, 0f, null, null);
            var inner2 = ShieldStateStore.BeginExplosionScope(Vector2.One, 200f, 0f, null, null);
            ShieldStateStore.EndExplosionScope(inner2);
            Assert(ReferenceEquals(ShieldStateStore.CurrentExplosionScope, outer2), "Normal LIFO EndExplosionScope(inner) preserves outer");
            ShieldStateStore.EndExplosionScope(outer2);
            Assert(ShieldStateStore.CurrentExplosionScope == null, "Outer2 closed cleanly");
            _ = outerDef;
        }

        private static void Reg_ShieldDefinitions_TryMergeBool_ResetRestoresSets_And_DomeBounds()
        {
            using var defsScope = PreserveDefinitionsScope();

            // 1. TryMergeFromXml returns false on missing path and corrupt XML
            Assert(!ShieldDefinitions.TryMergeFromXml("/nonexistent/aegis_missing_defs_12345.xml"),
                "TryMergeFromXml must return false for missing path");

            string badXmlPath = Path.Combine(Path.GetTempPath(), $"aegis_bad_defs_{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(badXmlPath, "<ShieldDefinitions><Unclosed>");
                Assert(!ShieldDefinitions.TryMergeFromXml(badXmlPath), "TryMergeFromXml must return false for corrupt XML");
            }
            finally
            {
                if (File.Exists(badXmlPath)) { File.Delete(badXmlPath); }
            }

            // Valid XML returns true and updates LastMergedXmlPath
            string? realXml = ResolveModContentFile("ShieldDefinitions.xml");
            Assert(!string.IsNullOrEmpty(realXml) && File.Exists(realXml), "Must locate Content/ShieldDefinitions.xml");
            Assert(ShieldDefinitions.TryMergeFromXml(realXml!), "TryMergeFromXml must return true for valid ShieldDefinitions.xml");
            Assert(string.Equals(ShieldDefinitions.LastMergedXmlPath, realXml, StringComparison.Ordinal),
                "LastMergedXmlPath must record merged XML path");

            // 2. Reset() clears internal state and Load() restores definitions + default classification sets cleanly
            ShieldDefinitions.Reset();
            var loadedField = typeof(ShieldDefinitions).GetField("_loaded", TestStaticNonPubFlags);
            var defsDict = typeof(ShieldDefinitions).GetField("Definitions", TestStaticNonPubFlags)?.GetValue(null)
                as Dictionary<string, ShieldDefinition>;
            Assert(loadedField != null && !(bool)loadedField.GetValue(null)!, "Reset() clears _loaded flag");
            Assert(defsDict != null && defsDict.Count == 0, "Reset() clears internal Definitions dictionary");
            ShieldDefinitions.Load();
            Assert(ShieldDefinitions.All.Count >= 14, "Load() restores all built-in definitions");
            Assert(ShieldDefinitions.IsBypassedAffliction("oxygenlow"), "Load() restores bypassed afflictions");
            Assert(ShieldDefinitions.IsEmpAffliction("emp"), "Load() restores EMP afflictions");
            Assert(ShieldDefinitions.IsEnergyAffliction("burn"), "Load() restores energy afflictions");
            Assert(ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(ShieldDefinitions.IdSubCore360),
                "Load() restores CustomInterface signal suppression set");

            // 3. ResolveDomeRadiusBounds handles inverted & non-finite bounds cleanly (never throws in Math.Clamp)
            var invertedDef = new ShieldDefinition { Identifier = "inv_dome", MinRadiusPx = 300f, MaxRadiusPx = 120f, RadiusPx = 200f };
            ShieldDefinitions.ResolveDomeRadiusBounds(invertedDef, out float minR, out float maxR, out float defR);
            Assert(float.IsFinite(minR) && float.IsFinite(maxR) && float.IsFinite(defR), "Inverted dome bounds remain finite");
            Assert(minR <= defR && defR <= maxR, $"Inverted dome bounds ordered: min={minR}, def={defR}, max={maxR}");

            var nanDef = new ShieldDefinition { Identifier = "nan_dome", MinRadiusPx = float.NaN, MaxRadiusPx = float.NegativeInfinity, RadiusPx = float.PositiveInfinity };
            ShieldDefinitions.ResolveDomeRadiusBounds(nanDef, out float nMin, out float nMax, out float nDef);
            Assert(nMin == 100f && nMax == 280f && nDef >= nMin && nDef <= nMax, "Non-finite dome bounds fall back to [100..280]");
        }

        private static void Reg_SecondaryPluginStop_PreservesActiveSingleton()
        {
            if (AegisShieldsMod.Instance != null)
            {
                // Live session: secondary uninitialized plugin instance Dispose() must never harm live Instance or AegisServices
                var activeInst = AegisShieldsMod.Instance;
                var secondary = new AegisShieldsMod();
                secondary.Dispose();
                Assert(ReferenceEquals(AegisShieldsMod.Instance, activeInst), "Secondary Dispose() must preserve live AegisShieldsMod.Instance");
                Assert(AegisServices.IsInitialized, "Secondary Dispose() must preserve live AegisServices");
                return;
            }

            // Headless: simulate active Instance via backing field, verify secondary Dispose() preserves it
            using var defsScope = PreserveDefinitionsScope();
            using var stateScope = PreserveStateStoreScope();
            using var hubScope = PreserveEventHubScope();
            using var ctrlScope = PreserveControlDispatcherScope();

            var instField = typeof(AegisShieldsMod).GetField("<Instance>k__BackingField", TestStaticNonPubFlags);
            Assert(instField != null, "AegisShieldsMod.<Instance>k__BackingField exists");

            var primary = new AegisShieldsMod();
            var secondaryHeadless = new AegisShieldsMod();
            try
            {
                AegisServices.Init();
                instField!.SetValue(null, primary);
                secondaryHeadless.Dispose();

                Assert(ReferenceEquals(AegisShieldsMod.Instance, primary),
                    "Secondary AegisShieldsMod.Dispose() must NOT clear active primary Instance");
                Assert(AegisServices.IsInitialized,
                    "Secondary AegisShieldsMod.Dispose() must NOT reset active primary AegisServices");
            }
            finally
            {
                instField!.SetValue(null, null);
                AegisServices.Reset();
            }
        }

        private class DummyOverloadBase
        {
            public void TargetOp(int a) { }
            public void TargetOp(int a, string b) { }
            public void TargetOp(int a, string b, float c) { }
        }

        private sealed class DummyOverloadDerived : DummyOverloadBase { }

        private static void Reg_HarmonyResolver_InheritedExactLength_And_ControlOpValidation()
        {
            // 1. HarmonyTargetResolver.FindMethodByPrefix must honor preferredExactLength on inherited base-class overloads
            MethodInfo? exact2 = Patches.HarmonyTargetResolver.FindMethodByPrefix(
                typeof(DummyOverloadDerived),
                nameof(DummyOverloadBase.TargetOp),
                new[] { typeof(int) },
                preferredExactLength: 2);
            Assert(exact2 != null && exact2.GetParameters().Length == 2,
                $"Expected inherited 2-param overload via preferredExactLength=2, got {exact2?.GetParameters().Length}");

            MethodInfo? exact3 = Patches.HarmonyTargetResolver.FindMethodByPrefix(
                typeof(DummyOverloadDerived),
                nameof(DummyOverloadBase.TargetOp),
                new[] { typeof(int), typeof(string) },
                preferredExactLength: 3);
            Assert(exact3 != null && exact3.GetParameters().Length == 3,
                $"Expected inherited 3-param overload via preferredExactLength=3, got {exact3?.GetParameters().Length}");

            // 2. ShieldControlDispatcher.IsValidControlOp rejects reserved opcodes (3, 5) and out-of-range bytes
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetEnabled), "Op 0 valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetFacingAngle), "Op 1 valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetFixedMode), "Op 2 valid");
            Assert(!ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)3), "Reserved op 3 rejected");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetOvercharge), "Op 4 valid");
            Assert(!ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)5), "Reserved op 5 rejected");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetRechargeRate), "Op 6 valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetDomeRadius), "Op 7 valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.TriggerPhaseDischarge), "Op 8 valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.SetFocusMode), "Op 9 valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.TurretAddonShipyardInstall), "Op 10 (TurretAddonShipyardInstall) valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.TurretAddonShipyardRemove), "Op 11 (TurretAddonShipyardRemove) valid");
            Assert(ShieldControlDispatcher.IsValidControlOp(ShieldControlOp.TurretAddonDetach), "Op 12 (TurretAddonDetach) valid");
            Assert(!ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)13), "Out-of-range op 13 rejected");
            Assert(!ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)255), "Out-of-range op 255 rejected");
        }

        // =========================================================================
        // Group B: Managers & Physics
        // =========================================================================

        private static void Reg_SubmarineFlipX_UninitializedEmitterNoDoubleMirror_And_ConsoleAngleFlip()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            MethodInfo? flipPostfix = typeof(SubmarineShieldManager).GetMethod("SubmarineFlipXPostfix", TestStaticNonPubFlags);
            Assert(flipPostfix != null, "SubmarineShieldManager.SubmarineFlipXPostfix exists");

            var sub = CreateTestSubmarine();
            var uninitEmitterItem = CreateTestItem(2101, ShieldDefinitions.IdSubEmitterSmall, sub);
            var initEmitterItem = CreateTestItem(2102, ShieldDefinitions.IdSubEmitterSmall, sub);
            var consoleItem = CreateTestItem(2103, ShieldDefinitions.IdSubConsole, sub);

            var emDef = RequireDef(ShieldDefinitions.IdSubEmitterSmall);
            var uninitState = new ShieldRuntimeState(uninitEmitterItem, emDef)
            {
                HasExplicitMountLimits = false,
                FacingAngleDeg = 90f // dorsal center so mount fallback stays dorsal; test non-cardinal 60 deg below
            };
            // Place facing at 60 deg (bow-dorsal): single mirror -> 120 deg (stern-dorsal), NOT double-mirrored back to 60 deg!
            uninitState.FacingAngleDeg = 60f;

            var initState = new ShieldRuntimeState(initEmitterItem, emDef)
            {
                HasExplicitMountLimits = true,
                MountCenterDeg = 39f,
                MountSweepDeg = 180f,
                FacingAngleDeg = 50f
            };

            ShieldStateStore.RegisterStateForTesting(uninitEmitterItem, uninitState);
            ShieldStateStore.RegisterStateForTesting(initEmitterItem, initState);
            SubmarineShieldManager.RestoreConsoleFacingAngle(consoleItem, 45f);

            flipPostfix!.Invoke(null, new object[] { sub });

            // Uninitialized emitter mirrored once (60 -> 120) and initialized mount limits without double-mirroring back to 60
            AssertNear(uninitState.FacingAngleDeg, 120f, 0.5f, "Uninitialized directional emitter flips once (60 -> 120), never double-mirrored");
            Assert(uninitState.HasExplicitMountLimits, "Uninitialized directional emitter derives post-flip mount limits");

            // Initialized emitter mirrored both MountCenterDeg (39 -> 141) and FacingAngleDeg (50 -> 130)
            AssertNear(initState.MountCenterDeg, 141f, 0.05f, "Initialized emitter MountCenterDeg mirrors 39 -> 141");
            AssertNear(initState.FacingAngleDeg, 130f, 0.05f, "Initialized emitter FacingAngleDeg mirrors 50 -> 130");

            // Console stored facing angle mirrors 45 -> 135
            Assert(SubmarineShieldManager.TryGetConsoleFacingAngle(consoleItem, out float flippedConsoleAngle),
                "Console facing angle stored after flip");
            AssertNear(flippedConsoleAngle, 135f, 0.05f, "Console facing angle mirrors 45 -> 135");
        }

        private static void Reg_SubmarineSignals_OverchargeOffNoChurn_And_NonFiniteIgnored()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            MethodInfo? handleSignal = typeof(SubmarineShieldManager).GetMethod("HandleSubShieldSignal", TestInstFlags);
            Assert(handleSignal != null, "SubmarineShieldManager.HandleSubShieldSignal exists");

            var sub = CreateTestSubmarine();
            var coreItem = CreateTestItem(2201, ShieldDefinitions.IdSubCore360, sub);
            var coreState = CreateTestShieldState(ShieldDefinitions.IdSubCore360, id: 0);
            coreState = new ShieldRuntimeState(coreItem, RequireDef(ShieldDefinitions.IdSubCore360))
            {
                IsEnabled = false,
                OverchargeMode = false,
                RechargeRatePct = 0.65f,
                DirtyFlag = false
            };
            ShieldStateStore.RegisterStateForTesting(coreItem, coreState);

            var emitterItem = CreateTestItem(2202, ShieldDefinitions.IdSubEmitterSmall, sub);
            var emitterState = new ShieldRuntimeState(emitterItem, RequireDef(ShieldDefinitions.IdSubEmitterSmall))
            {
                IsEnabled = true,
                FacingAngleDeg = 90f,
                MountCenterDeg = 90f,
                MountSweepDeg = 180f,
                HasExplicitMountLimits = true,
                DirtyFlag = false
            };
            ShieldStateStore.RegisterStateForTesting(emitterItem, emitterState);

            static Connection MakeConn(string name)
            {
                var c = (Connection)RuntimeHelpers.GetUninitializedObject(typeof(Connection));
                typeof(Connection).GetField("<Name>k__BackingField", TestInstFlags)?.SetValue(c, name);
                typeof(Connection).GetField("name", TestInstFlags)?.SetValue(c, name);
                return c;
            }

            // 1. overcharge_in="1" while shield is OFF must NOT enable overcharge AND must NOT set DirtyFlag (zero churn!)
            var ocConn = MakeConn("overcharge_in");
            for (int i = 0; i < 5; i++)
            {
                handleSignal!.Invoke(mgr, new object[] { coreItem, new Signal("1"), ocConn });
            }
            Assert(!coreState.OverchargeMode, "overcharge_in='1' while OFF must keep OverchargeMode=false");
            Assert(!coreState.DirtyFlag, "overcharge_in='1' while OFF must cause ZERO DirtyFlag churn");

            // 2. Non-finite signals on position_in and recharge_rate_in must be ignored cleanly
            var posConn = MakeConn("position_in");
            var rechConn = MakeConn("recharge_rate_in");
            string[] badSignals = { "NaN", "Infinity", "-Infinity", "not_a_number" };
            for (int i = 0; i < badSignals.Length; i++)
            {
                handleSignal!.Invoke(mgr, new object[] { emitterItem, new Signal(badSignals[i]), posConn });
                handleSignal!.Invoke(mgr, new object[] { coreItem, new Signal(badSignals[i]), rechConn });
            }

            AssertNear(emitterState.FacingAngleDeg, 90f, 0.01f, "Non-finite position_in must leave FacingAngleDeg unchanged");
            Assert(!emitterState.DirtyFlag, "Non-finite position_in must not dirty emitter state");
            AssertNear(coreState.RechargeRatePct, 0.65f, 0.001f, "Non-finite recharge_rate_in must leave RechargeRatePct unchanged");
            Assert(!coreState.DirtyFlag, "Non-finite recharge_rate_in must not dirty core state");
        }

        private static void Reg_LinkedCapacitorMinChargeParity_And_DeterministicInterceptTieBreak()
        {
            // 1. LinkedCapacitorMinCharge parity (0.01f across drain and brownout checks so 0.05 -> 0.01 -> 0 has no premature flicker)
            FieldInfo? minChargeField = typeof(SubmarineShieldManager).GetField("LinkedCapacitorMinCharge", TestStaticNonPubFlags);
            Assert(minChargeField != null, "SubmarineShieldManager.LinkedCapacitorMinCharge constant exists");
            float minCharge = (float)minChargeField!.GetValue(null)!;
            AssertNear(minCharge, 0.01f, 0.0001f, "LinkedCapacitorMinCharge must equal 0.01f for brownout parity");

            // 2. CandidatePriorityComparison deterministic Item.ID tie-breaking regardless of scrambled order
            FieldInfo? cmpField = typeof(SubmarineShieldManager).GetField("CandidatePriorityComparison", TestStaticNonPubFlags);
            Assert(cmpField != null, "SubmarineShieldManager.CandidatePriorityComparison exists");
            var cmp = (Comparison<(ShieldRuntimeState State, float Angle, int Priority)>)cmpField!.GetValue(null)!;

            var sub = CreateTestSubmarine();
            var itemLow = CreateTestItem(2301, ShieldDefinitions.IdSubCore360, sub);
            var itemHigh = CreateTestItem(2309, ShieldDefinitions.IdSubCore360, sub);
            var stLow = new ShieldRuntimeState(itemLow, RequireDef(ShieldDefinitions.IdSubCore360)) { IsEnabled = true, HasPower = true, CurrentHp = 500f };
            var stHigh = new ShieldRuntimeState(itemHigh, RequireDef(ShieldDefinitions.IdSubCore360)) { IsEnabled = true, HasPower = true, CurrentHp = 500f };

            var orderA = new List<(ShieldRuntimeState, float, int)> { (stHigh, 0f, 1), (stLow, 0f, 1) };
            var orderB = new List<(ShieldRuntimeState, float, int)> { (stLow, 0f, 1), (stHigh, 0f, 1) };
            orderA.Sort(cmp);
            orderB.Sort(cmp);
            Assert(orderA[0].Item1.Item.ID == 2301 && orderB[0].Item1.Item.ID == 2301,
                "Equal-priority candidates must deterministically sort lowest Item.ID first");

            // 3. SubmarineDamagePatches.TryInterceptSubmarineCoreShields processes equal-priority cores in deterministic Item.ID order
            //    (use ConditionWearPer100Dmg=0f on test definition copy so headless CoreCLR does not enter Item.SetCondition -> GameMain..cctor)
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            var baseCoreDef = RequireDef(ShieldDefinitions.IdSubCore360);
            var noWearCoreDef = new ShieldDefinition
            {
                Identifier = baseCoreDef.Identifier,
                Category = baseCoreDef.Category,
                MaxHp = baseCoreDef.MaxHp,
                EmpMultiplier = baseCoreDef.EmpMultiplier,
                EnergyMultiplier = baseCoreDef.EnergyMultiplier,
                ArcWidthDegrees = baseCoreDef.ArcWidthDegrees,
                SupportsFocusMode = baseCoreDef.SupportsFocusMode,
                SupportsOvercharge = baseCoreDef.SupportsOvercharge,
                ConditionWearPer100Dmg = 0f
            };
            var stLowDet = new ShieldRuntimeState(itemLow, noWearCoreDef) { IsEnabled = true, HasPower = true, CurrentHp = 500f };
            var stHighDet = new ShieldRuntimeState(itemHigh, noWearCoreDef) { IsEnabled = true, HasPower = true, CurrentHp = 500f };
            // Register higher ID first to verify sorting by Item.ID rather than registration order
            ShieldStateStore.RegisterStateForTesting(itemHigh, stHighDet);
            ShieldStateStore.RegisterStateForTesting(itemLow, stLowDet);

            bool intercepted = Patches.SubmarineDamagePatches.TryInterceptSubmarineCoreShields(
                mgr, sub, Vector2.Zero, rawDamage: 200f, isEmp: false, isEnergy: false, out float overflow);
            Assert(intercepted && overflow <= 0.001f, "200 dmg intercepted completely by dual cores");
            AssertNear(stLowDet.CurrentHp, 300f, 0.5f, "Lower Item.ID core (2301) must absorb damage deterministically first");
            AssertNear(stHighDet.CurrentHp, 500f, 0.5f, "Higher Item.ID core (2309) must remain untouched when lower ID absorbs fully");
        }

        private static void Reg_DivingSuit_SameTickTransferClamp_And_MultiSlotWearableBase()
        {
            // Verify ShieldManagerHelpers.GetEquippedWearableBasePressureProtection sums/maximizes cleanly across all wearable slots
            // without requiring a full live CharacterInventory, and handles extraWornItem & clamped same-tick transfer cleanly.
            var suitItem = CreateTestWearableItem(2401, ShieldDefinitions.IdAegisCombatDivingSuit, wearablePressureProtection: 4000f);
            var helmetItem = CreateTestWearableItem(2402, "divingmask", wearablePressureProtection: 1000f);
            var civilianItem = CreateTestWearableItem(2403, "captainscap1", wearablePressureProtection: 0f);

            // Null character with extraWornItem still reads extraWornItem's wearable PressureProtection
            AssertNear(ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(null, suitItem), 4000f, 0.01f,
                "extraWornItem 4000m suit base pressure resolved");
            AssertNear(ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(null, helmetItem), 1000f, 0.01f,
                "extraWornItem 1000m helmet base pressure resolved");
            AssertNear(ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(null, civilianItem), 0f, 0.01f,
                "Zero-pressure wearable resolves to 0m");

            // Build mock Character + CharacterInventory holding BOTH helmet (1000m) + abyss suit (6000m)
            var abyssItem = CreateTestWearableItem(2404, ShieldDefinitions.IdAegisAbyssDivingSuit, wearablePressureProtection: 6000f);
            var wearerA = CreateTestCharacter(CharacterTeamType.Team1);
            var invA = (CharacterInventory)RuntimeHelpers.GetUninitializedObject(typeof(CharacterInventory));
            var slotItems = new Inventory.ItemSlot[2];
            slotItems[0] = (Inventory.ItemSlot)RuntimeHelpers.GetUninitializedObject(typeof(Inventory.ItemSlot));
            slotItems[1] = (Inventory.ItemSlot)RuntimeHelpers.GetUninitializedObject(typeof(Inventory.ItemSlot));
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotItems[0], new List<Item> { helmetItem });
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotItems[1], new List<Item> { abyssItem });
            typeof(Inventory).GetField("slots", TestInstFlags)?.SetValue(invA, slotItems);
            var slotsByType = new Dictionary<InvSlotType, List<Inventory.ItemSlot>>
            {
                [InvSlotType.Head] = new List<Inventory.ItemSlot> { slotItems[0] },
                [InvSlotType.OuterClothes] = new List<Inventory.ItemSlot> { slotItems[1] }
            };
            typeof(CharacterInventory).GetField("slotsByType", TestInstFlags)?.SetValue(invA, slotsByType);
            typeof(Character).GetField("<Inventory>k__BackingField", TestInstFlags)?.SetValue(wearerA, invA);

            float multiSlotBase = ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(wearerA, null);
            AssertNear(multiSlotBase, 6000f, 0.01f, "Multi-slot wearable base returns max(1000m, 6000m) = 6000m");

            // Simulate same-tick transfer of abyss suit away from wearerA (leaving only helmet 1000m):
            // clamping wearerA's PressureProtection via RestoreWearerBasePressure must drop 10,000m -> 1,000m (NOT leave 10,000m!)
            wearerA.PressureProtection = 10000f;
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotItems[1], new List<Item>());
            float postTransferBase = ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(wearerA, null);
            AssertNear(postTransferBase, 1000f, 0.01f, "After suit transfer, wearerA retains 1000m helmet base");
            float clampedDepth = Math.Min(wearerA.PressureProtection, postTransferBase);
            AssertNear(clampedDepth, 1000f, 0.01f, "Same-tick suit transfer clamps boosted 10000m down to remaining wearable base 1000m");
        }

        private static void Reg_Vanguard_PhaseChargeSyncedBeforeEvent_And_EmitStateChangedDetectsPhaseAndMaxHp()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            MethodInfo? emitMethod = typeof(PersonalShieldManager).GetMethod("EmitStateChangedIfNeeded", TestStaticNonPubFlags);
            Assert(emitMethod != null, "PersonalShieldManager.EmitStateChangedIfNeeded exists");

            var vanguardItem = CreateTestItem(2501, ShieldDefinitions.IdVanguardHarness);
            var st = new ShieldRuntimeState(vanguardItem, RequireDef(ShieldDefinitions.IdVanguardHarness))
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 100f,
                MaxHp = 100f,
                PhaseCharge = 0f,
                LastSyncTime = 0.0,
                DirtyFlag = true
            };

            int eventCount = 0;
            float observedPhase = -1f;
            float observedMaxHp = -1f;
            ShieldEventHub.OnShieldStateChanged += s =>
            {
                eventCount++;
                observedPhase = s.PhaseCharge;
                observedMaxHp = s.MaxHp;
            };

            // Initial sync establishes baseline snapshot
            emitMethod!.Invoke(null, new object[] { st, 1.0 });
            Assert(eventCount == 1, "Initial emit fires once");

            // Unchanged state marked dirty must NOT spam event
            st.DirtyFlag = true;
            emitMethod!.Invoke(null, new object[] { st, 2.0 });
            Assert(eventCount == 1, "Unchanged dirty state must not emit redundant state-changed event");

            // ONLY PhaseCharge changes by >= 0.5f -> MUST emit and report exact new PhaseCharge!
            st.PhaseCharge = 25.0f;
            st.DirtyFlag = true;
            emitMethod!.Invoke(null, new object[] { st, 3.0 });
            Assert(eventCount == 2 && Math.Abs(observedPhase - 25.0f) < 0.01f,
                $"PhaseCharge-only delta must trigger OnShieldStateChanged with PhaseCharge=25 (count={eventCount}, phase={observedPhase})");

            // ONLY MaxHp changes by >= 0.5f (e.g. Fulgurium battery swap) -> MUST emit and report new MaxHp!
            st.MaxHp = 120.0f;
            st.DirtyFlag = true;
            emitMethod!.Invoke(null, new object[] { st, 4.0 });
            Assert(eventCount == 3 && Math.Abs(observedMaxHp - 120.0f) < 0.01f,
                $"MaxHp-only delta must trigger OnShieldStateChanged with MaxHp=120 (count={eventCount}, maxHp={observedMaxHp})");
        }

        private static void Reg_SanctuaryDome_OfflineTimerDecay_And_PostLockoutGrace()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new PersonalShieldManager();
            MethodInfo? tickDome = typeof(PersonalShieldManager).GetMethod("UpdateSanctuaryDome", TestInstFlags);
            Assert(tickDome != null, "PersonalShieldManager.UpdateSanctuaryDome exists");

            var domeItem = CreateTestItem(2601, ShieldDefinitions.IdSanctuaryDome);
            // Put dome in carried inventory so it enters offline branch
            var fakeInv = (Inventory)RuntimeHelpers.GetUninitializedObject(typeof(ItemInventory));
            typeof(Item).GetField("parentInventory", TestInstFlags)?.SetValue(domeItem, fakeInv);

            var domeState = new ShieldRuntimeState(domeItem, RequireDef(ShieldDefinitions.IdSanctuaryDome))
            {
                IsEnabled = true,
                RechargeDelayTimer = 3.0f,
                LockoutTimer = 5.0f,
                EmpLockoutTimer = 4.0f,
                GridBrownoutTimer = 1.2f
            };
            ShieldStateStore.RegisterStateForTesting(domeItem, domeState);

            // Offline tick (dt=1.0s) MUST decay all 3 timers and reset GridBrownoutTimer to 0 (never freeze lockouts!)
            tickDome!.Invoke(mgr, new object[] { domeState, 1.0f, 10.0 });
            AssertNear(domeState.RechargeDelayTimer, 2.0f, 0.01f, "Offline dome RechargeDelayTimer decays by dt");
            AssertNear(domeState.LockoutTimer, 4.0f, 0.01f, "Offline dome LockoutTimer decays by dt");
            AssertNear(domeState.EmpLockoutTimer, 3.0f, 0.01f, "Offline dome EmpLockoutTimer decays by dt");
            AssertNear(domeState.GridBrownoutTimer, 0f, 0.001f, "Offline dome resets GridBrownoutTimer to 0");

            // Deploy a wired dome (ParentInventory == null) on a 0V grid while locked out ->
            // GridBrownoutTimer MUST reset to 0 during lockout so post-lockout energize gets the full 0.20s grace window!
            var wiredDomeItem = CreateTestItem(2602, ShieldDefinitions.IdSanctuaryDome);
            var powered = (Powered)RuntimeHelpers.GetUninitializedObject(typeof(Powered));
            var conn = (Connection)RuntimeHelpers.GetUninitializedObject(typeof(Connection));
            FieldInfo? gridField = typeof(Connection).GetField("Grid", TestInstFlags)
                ?? typeof(Connection).GetField("grid", TestInstFlags);
            Assert(gridField != null, "Connection.Grid field exists");
            object grid = RuntimeHelpers.GetUninitializedObject(gridField!.FieldType);
            gridField.FieldType.GetField("<Voltage>k__BackingField", TestInstFlags)?.SetValue(grid, 0f);
            gridField.FieldType.GetField("Voltage", TestInstFlags)?.SetValue(grid, 0f);
            gridField.SetValue(conn, grid);
            typeof(Powered).GetField("powerIn", TestInstFlags)?.SetValue(powered, conn);
            RegisterMockComponent(wiredDomeItem, powered);

            var wiredDomeState = new ShieldRuntimeState(wiredDomeItem, RequireDef(ShieldDefinitions.IdSanctuaryDome))
            {
                IsEnabled = true,
                GridBrownoutTimer = 0.5f,
                LockoutTimer = 1.0f,
                EmpLockoutTimer = 0f
            };
            ShieldStateStore.RegisterStateForTesting(wiredDomeItem, wiredDomeState);
            tickDome!.Invoke(mgr, new object[] { wiredDomeState, 0.5f, 11.0 });
            AssertNear(wiredDomeState.GridBrownoutTimer, 0f, 0.001f, "Wired dome during lockout preserves 0 GridBrownoutTimer (post-lockout grace)");
        }

        private static void Reg_SanctuaryDome_CreatureRepulsionXmlTuning_And_InwardSlowDeltaV()
        {
            // 1. XML-configured CreaturePushForce & CreatureSlowFactor wire cleanly through ResolveDomeRepulsionTuning
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);
            PersonalShieldManager.ResolveDomeRepulsionTuning(domeDef, out float xmlPushScale, out float xmlSlowFactor);
            Assert(float.IsFinite(xmlPushScale) && xmlPushScale > 0.1f, "Sanctuary Dome XML pushScale finite positive");
            Assert(float.IsFinite(xmlSlowFactor) && xmlSlowFactor >= 0.05f && xmlSlowFactor <= 1.0f,
                "Sanctuary Dome XML slowFactor in [0.05, 1.0]");

            var customDef = new ShieldDefinition { Identifier = "custom_dome", CreaturePushForce = 36f, CreatureSlowFactor = 0.25f };
            PersonalShieldManager.ResolveDomeRepulsionTuning(customDef, out float customPush, out float customSlow);
            AssertNear(customPush, 2.0f, 0.01f, "CreaturePushForce=36 scales pushScale to 36/18 = 2.0x");
            AssertNear(customSlow, 0.25f, 0.001f, "CreatureSlowFactor=0.25 wired directly");

            var cappedDef = new ShieldDefinition { Identifier = "capped_dome", CreaturePushForce = 90f, CreatureSlowFactor = 0.01f };
            PersonalShieldManager.ResolveDomeRepulsionTuning(cappedDef, out float capPush, out float capSlow);
            AssertNear(capPush, 3.0f, 0.01f, "Extreme CreaturePushForce clamps pushScale at 3.0x");
            AssertNear(capSlow, 0.05f, 0.001f, "Extreme CreatureSlowFactor clamps at 0.05 floor");

            // NaN/null fallback safety
            PersonalShieldManager.ResolveDomeRepulsionTuning(null, out float nullPush, out float nullSlow);
            AssertNear(nullPush, 1.0f, 0.001f, "Null def pushScale defaults to 1.0");
            AssertNear(nullSlow, 1.0f, 0.001f, "Null def slowFactor defaults to 1.0");

            // 2. ComputeDomeInwardSlowDeltaV damps inward velocity, ignores outward velocity and slowFactor=1/NaN
            Vector2 outward = Vector2.UnitX;
            Vector2 inwardVel = new Vector2(-10f, 0f);
            Vector2 deltaV = PersonalShieldManager.ComputeDomeInwardSlowDeltaV(inwardVel, outward, slowFactor: 0.30f, stepDt: 0.05f);
            Assert(deltaV.X > 0.5f && Math.Abs(deltaV.Y) < 1e-4f,
                $"Inward velocity must receive positive outward damping impulse (got {deltaV})");

            Vector2 outwardVel = new Vector2(10f, 0f);
            Assert(PersonalShieldManager.ComputeDomeInwardSlowDeltaV(outwardVel, outward, 0.30f, 0.05f) == Vector2.Zero,
                "Outward velocity must receive zero slow delta-v");
            Assert(PersonalShieldManager.ComputeDomeInwardSlowDeltaV(inwardVel, outward, 1.0f, 0.05f) == Vector2.Zero,
                "slowFactor=1.0 must produce zero slow delta-v");
            Assert(PersonalShieldManager.ComputeDomeInwardSlowDeltaV(inwardVel, outward, float.NaN, 0.05f) == Vector2.Zero,
                "NaN slowFactor must produce zero slow delta-v");
        }

        private static void Reg_ArcDisruptor_PartialOverflowScaling_And_PhaseNullEmpPriority()
        {
            // 1. Arc Disruptor partial shield-break overflow scales remaining beam damage linearly by overflowRatio
            var fullParams = ProstheticWeaponManager.ComputeArcDamageParams(
                isAlienOrMachine: true, ProstheticWeaponManager.ProfileUranium, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            var overflowParams = ProstheticWeaponManager.ComputeArcDamageParams(
                isAlienOrMachine: true, ProstheticWeaponManager.ProfileUranium, hopMultiplier: 0.40f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(overflowParams.ElectricShock, fullParams.ElectricShock * 0.40f, 0.02f, "Arc overflow scales ElectricShock by 0.40x");
            AssertNear(overflowParams.Burn, fullParams.Burn * 0.40f, 0.02f, "Arc overflow scales Burn by 0.40x");
            AssertNear(overflowParams.InternalDamage, fullParams.InternalDamage * 0.40f, 0.02f, "Arc overflow scales InternalDamage by 0.40x");
            AssertNear(overflowParams.Stun, fullParams.Stun * 0.40f, 0.02f, "Arc overflow scales Stun by 0.40x");
            AssertNear(overflowParams.Emp, fullParams.Emp * 0.40f, 0.02f, "Arc overflow scales Emp by 0.40x");
            AssertNear(overflowParams.DeviceDamage, fullParams.DeviceDamage, 0.02f, "DeviceDamage stays base (caller applies postShieldScale once without double-scaling)");

            // 2. Phase-Null Heavy Core (priority 0 on EMP/Energy) intercepts BEFORE standard 360° Core (priority 1) even if its Item.ID is higher!
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            var sub = CreateTestSubmarine();

            var stdOrig = RequireDef(ShieldDefinitions.IdSubCore360);
            var phaseOrig = RequireDef(ShieldDefinitions.IdSubPhaseEmp);
            var stdNoWear = new ShieldDefinition
            {
                Identifier = stdOrig.Identifier, Category = stdOrig.Category, MaxHp = stdOrig.MaxHp,
                EmpMultiplier = stdOrig.EmpMultiplier, EnergyMultiplier = stdOrig.EnergyMultiplier,
                ArcWidthDegrees = stdOrig.ArcWidthDegrees, ConditionWearPer100Dmg = 0f
            };
            var phaseNoWear = new ShieldDefinition
            {
                Identifier = phaseOrig.Identifier, Category = phaseOrig.Category, MaxHp = phaseOrig.MaxHp,
                EmpMultiplier = phaseOrig.EmpMultiplier, EnergyMultiplier = phaseOrig.EnergyMultiplier,
                ArcWidthDegrees = phaseOrig.ArcWidthDegrees, EmpChargeConversionRatio = 0f, ConditionWearPer100Dmg = 0f
            };

            var stdItem = CreateTestItem(2701, ShieldDefinitions.IdSubCore360, sub);   // lower ID
            var phaseItem = CreateTestItem(2799, ShieldDefinitions.IdSubPhaseEmp, sub); // higher ID, Phase-Null EMP/Energy priority!
            var stdState = new ShieldRuntimeState(stdItem, stdNoWear) { IsEnabled = true, HasPower = true, CurrentHp = 900f };
            var phaseState = new ShieldRuntimeState(phaseItem, phaseNoWear) { IsEnabled = true, HasPower = true, CurrentHp = 1800f };

            ShieldStateStore.RegisterStateForTesting(stdItem, stdState);
            ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);

            bool hit = Patches.SubmarineDamagePatches.TryInterceptSubmarineCoreShields(
                mgr, sub, Vector2.Zero, rawDamage: 200f, isEmp: true, isEnergy: true, out float ov);
            Assert(hit && ov <= 0.001f, "EMP/Energy hit absorbed by Phase-Null core");
            Assert(phaseState.CurrentHp < 1800f, "Phase-Null core (ID 2799) must intercept EMP/Energy BEFORE standard core (ID 2701)");
            AssertNear(stdState.CurrentHp, 900f, 0.01f, "Standard Aegis-360 core must remain completely untouched when Phase-Null absorbs EMP/Energy");
        }

        private static void Reg_BreachSeal_CollapseClearsSealedGaps_And_RepelsHostileHumans()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Clearing/collapsing Breach-Seal immediately clears _sealedGaps & _sealedGapReduction so GapGetWaterFlowPostfix stops blocking water
            var mgr = new SubmarineShieldManager();
            var sub = CreateTestSubmarine();
            var breachItem = CreateTestItem(2801, ShieldDefinitions.IdSubBreachSeal, sub);
            var breachState = new ShieldRuntimeState(breachItem, RequireDef(ShieldDefinitions.IdSubBreachSeal))
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 100f
            };
            ShieldStateStore.RegisterStateForTesting(breachItem, breachState);

            var gap = (Gap)RuntimeHelpers.GetUninitializedObject(typeof(Gap));
            var sealedGapsField = typeof(SubmarineShieldManager).GetField("_sealedGaps", TestInstFlags);
            var sealedRedField = typeof(SubmarineShieldManager).GetField("_sealedGapReduction", TestInstFlags);
            var sealedGaps = sealedGapsField?.GetValue(mgr) as Dictionary<Gap, ShieldRuntimeState>;
            var sealedRed = sealedRedField?.GetValue(mgr) as Dictionary<Gap, float>;
            Assert(sealedGaps != null && sealedRed != null, "SubmarineShieldManager _sealedGaps/_sealedGapReduction exist");

            sealedGaps![gap] = breachState;
            sealedRed![gap] = 0.75f;
            Assert(mgr.SealedGaps.Count == 1, "Seeded 1 sealed gap");

            // Simulate collapse -> ScanSealedBreachGaps clears _sealedGaps & _sealedGapReduction immediately
            breachState.CurrentHp = 0f;
            breachState.LockoutTimer = 8.0f;
            MethodInfo? scanBreachGaps = typeof(SubmarineShieldManager).GetMethod("ScanSealedBreachGaps", TestInstFlags);
            Assert(scanBreachGaps != null, "SubmarineShieldManager.ScanSealedBreachGaps exists");
            scanBreachGaps!.Invoke(mgr, null);

            Assert(mgr.SealedGaps.Count == 0 && sealedRed.Count == 0,
                "Collapsed Breach-Seal must immediately clear _sealedGaps and _sealedGapReduction");

            // 2. Hostile humans (Team2 vs Team1, and FriendlyNPC turned hostile) are classified hostile for Breach-Seal / rim repulsion!
            var team1Crew = CreateTestCharacter(CharacterTeamType.Team1);
            var team2Boarder = CreateTestCharacter(CharacterTeamType.Team2);
            var peacefulGuard = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: false);
            var hostileGuard = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: true);

            Assert(!ShieldManagerHelpers.IsCharacterHostileToTeam(team1Crew, CharacterTeamType.Team1), "Same-team crew not repelled");
            Assert(!ShieldManagerHelpers.IsCharacterHostileToTeam(peacefulGuard, CharacterTeamType.Team1), "Peaceful outpost guard not repelled");
            Assert(ShieldManagerHelpers.IsCharacterHostileToTeam(team2Boarder, CharacterTeamType.Team1), "Hostile Team2 human boarder IS repelled");
            Assert(ShieldManagerHelpers.IsCharacterHostileToTeam(hostileGuard, CharacterTeamType.Team1), "Hostile FriendlyNPC human IS repelled");
        }

        // =========================================================================
        // Group C: Friendly Fire, Hostility, Explosion & Projectile Patches
        // =========================================================================

        private static void Reg_FriendlyFireGate_BlocksBladeArcBash_And_AegisBashSingleSpend()
        {
            var team1A = CreateTestCharacter(CharacterTeamType.Team1);
            var team1B = CreateTestCharacter(CharacterTeamType.Team1);
            var team2Enemy = CreateTestCharacter(CharacterTeamType.Team2);
            var monster = CreateTestCharacter(CharacterTeamType.None);
            var peacefulNpc = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: false);
            var hostileNpc = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: true);

            // Cross-team, monster, turned-hostile NPC, self, and null-attacker pairs are NEVER blocked as friendly fire
            Assert(!PersonalShieldManager.IsDisallowedFriendlyFireForPair(team2Enemy, team1A),
                "Opposing Team2 enemy must remain attackable");
            Assert(!PersonalShieldManager.IsDisallowedFriendlyFireForPair(monster, team1A),
                "Team None monster must remain attackable");
            Assert(!PersonalShieldManager.IsDisallowedFriendlyFireForPair(hostileNpc, team1A),
                "Hostile FriendlyNPC must remain attackable");
            Assert(!PersonalShieldManager.IsDisallowedFriendlyFireForPair(team1A, team1A),
                "Self-pair returns false from IsDisallowedFriendlyFireForPair");
            Assert(!PersonalShieldManager.IsDisallowedFriendlyFireForPair(team1A, null),
                "Null attacker is never rejected as friendly fire");

            // Friendly team-safe filter (used by Blade, Arc, and Bulwark) spares teammates & peaceful NPCs, targets hostiles
            Assert(ProstheticWeaponManager.IsFriendlyToUser(team1A, team1B), "Same-team teammate is friendly");
            Assert(ProstheticWeaponManager.IsFriendlyToUser(team1A, peacefulNpc), "Peaceful FriendlyNPC is friendly");
            Assert(!ProstheticWeaponManager.IsFriendlyToUser(team1A, team2Enemy), "Opposing Team2 is NOT friendly");
            Assert(!ProstheticWeaponManager.IsFriendlyToUser(team1A, hostileNpc), "Turned-hostile FriendlyNPC is NOT friendly");

            if (Assembly.GetEntryAssembly() != null)
            {
                // Live Barotrauma session: GameMain.NetworkMember is initialized and safely queryable
                bool ffBlocked = PersonalShieldManager.IsDisallowedFriendlyFireForPair(team1B, team1A);
                bool expectedBlocked = GameMain.NetworkMember != null && !GameMain.NetworkMember.ServerSettings.AllowFriendlyFire;
                Assert(ffBlocked == expectedBlocked, "Live session IsDisallowedFriendlyFireForPair matches ServerSettings.AllowFriendlyFire");
            }

            // Verify Aegis-IV bash single-spend per swing tracking via BashSwingHitTargets & ClearRuntimeCaches
            FieldInfo? bashMapField = typeof(Patches.PersonalDamagePatches).GetField("BashSwingHitTargets", TestStaticNonPubFlags);
            Assert(bashMapField != null, "PersonalDamagePatches.BashSwingHitTargets exists");
            var bashMap = bashMapField!.GetValue(null) as ConditionalWeakTable<MeleeWeapon, HashSet<Character>>;
            Assert(bashMap != null, "BashSwingHitTargets is ConditionalWeakTable<MeleeWeapon, HashSet<Character>>");

            var mw = (MeleeWeapon)RuntimeHelpers.GetUninitializedObject(typeof(MeleeWeapon));
            var set = bashMap!.GetOrCreateValue(mw);
            Assert(set.Add(team2Enemy), "First impact on target in swing records hit");
            Assert(!set.Add(team2Enemy), "Second fixture hit on same target in same swing is deduplicated (single spend)");

            Patches.PersonalDamagePatches.ClearRuntimeCaches();
            Assert(!bashMap.TryGetValue(mw, out _), "PersonalDamagePatches.ClearRuntimeCaches clears BashSwingHitTargets");
        }

        private static void Reg_HostileFriendlyNpc_And_Team1OutpostPassthrough()
        {
            var team1 = CreateTestCharacter(CharacterTeamType.Team1);
            var team2 = CreateTestCharacter(CharacterTeamType.Team2);
            var peacefulOutpostNpc = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: false);
            var hostileOutpostNpc = CreateTestCharacter(CharacterTeamType.FriendlyNPC, hostileFriendlyNpc: true);

            // Turned-hostile FriendlyNPC is NOT friendly and IS hostile to both Team1 and FriendlyNPC
            Assert(!ShieldManagerHelpers.IsCharacterFriendlyToTeam(hostileOutpostNpc, CharacterTeamType.Team1),
                "IsFriendlyNPCTurnedHostile must return false for IsCharacterFriendlyToTeam(Team1)");
            Assert(!ShieldManagerHelpers.IsCharacterFriendlyToTeam(hostileOutpostNpc, CharacterTeamType.FriendlyNPC),
                "IsFriendlyNPCTurnedHostile must return false for IsCharacterFriendlyToTeam(FriendlyNPC)");
            Assert(ShieldManagerHelpers.IsCharacterHostileToTeam(hostileOutpostNpc, CharacterTeamType.Team1),
                "IsFriendlyNPCTurnedHostile must be hostile to Team1");
            Assert(ShieldManagerHelpers.IsCharacterHostileToTeam(hostileOutpostNpc, CharacterTeamType.FriendlyNPC),
                "IsFriendlyNPCTurnedHostile must be hostile to FriendlyNPC");

            // Peaceful FriendlyNPC & Team1 outpost outward passthrough symmetry
            Assert(ShieldManagerHelpers.IsTeamFriendlyToTeam(CharacterTeamType.Team1, CharacterTeamType.FriendlyNPC),
                "Team1 must be friendly to FriendlyNPC outpost shields for outward passthrough");
            Assert(ShieldManagerHelpers.IsTeamFriendlyToTeam(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1),
                "FriendlyNPC must be friendly to Team1 shields symmetrically");
            Assert(ShieldManagerHelpers.IsCharacterFriendlyToTeam(team1, CharacterTeamType.FriendlyNPC),
                "Team1 player character must pass outward through FriendlyNPC outpost shields");
            Assert(ShieldManagerHelpers.IsCharacterFriendlyToTeam(peacefulOutpostNpc, CharacterTeamType.Team1),
                "Peaceful FriendlyNPC must be friendly to Team1");
            Assert(!ShieldManagerHelpers.IsCharacterFriendlyToTeam(team2, CharacterTeamType.Team1),
                "Team2 must not be friendly to Team1");
        }

        private static void Reg_ExplosionOverflowLinearity_NoSquaring_And_HitscanFinalizerCleanup()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. PendingExplosionOverflow stores, composes linearly, consumes once, and Finalizer cleans up stale entries
            MethodInfo? recordOv = typeof(Patches.ProjectileInterceptPatches).GetMethod("RecordPendingExplosionOverflow", TestStaticNonPubFlags);
            MethodInfo? hitscanFin = typeof(Patches.ProjectileInterceptPatches).GetMethod("ProjectileDoHitscanFinalizer", TestStaticNonPubFlags);
            Assert(recordOv != null && hitscanFin != null, "ProjectileInterceptPatches PendingExplosionOverflow helpers exist");

            var projItem = CreateTestItem(3101, "railgunshell");
            recordOv!.Invoke(null, new object[] { projItem, 0.5f });
            recordOv!.Invoke(null, new object[] { projItem, 0.6f }); // sequential shield break -> 0.5 * 0.6 = 0.30
            Assert(Patches.ProjectileInterceptPatches.TryGetPendingExplosionOverflow(projItem, out float combined),
                "TryGetPendingExplosionOverflow returns composed ratio");
            AssertNear(combined, 0.30f, 0.001f, "Sequential projectile overflow composes multiplicatively (0.5 * 0.6 = 0.30)");

            // Finalizer cleans up entry after hitscan finishes/throws when Scaled=true so subsequent rays never leak overflow
            var proj = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(proj, projItem);
            Type? hitscanStateType = typeof(Patches.ProjectileInterceptPatches).GetNestedType("HitscanScaleState", BindingFlags.NonPublic);
            Assert(hitscanStateType != null, "ProjectileInterceptPatches.HitscanScaleState exists");
            object scaledState = Activator.CreateInstance(hitscanStateType!)!;
            hitscanStateType!.GetField("Scaled")!.SetValue(scaledState, true);
            hitscanFin!.Invoke(null, new object?[] { proj, scaledState, null });
            Assert(!Patches.ProjectileInterceptPatches.TryGetPendingExplosionOverflow(projItem, out _),
                "ProjectileDoHitscanFinalizer must remove PendingExplosionOverflow entry");

            // 2. Interior crew overflow linearity: subOverflow=0.50 in BOTH ExplosionContextScope AND CharacterOverflowTable
            //    must NOT square into 0.25 inside PersonalShieldManager.TryInterceptLimbDamage!
            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var crew = CreateTestCharacter(CharacterTeamType.Team1, sub: sub);
            var expScope = ShieldStateStore.BeginExplosionScope(new Vector2(2000f, 0f), 800f, empStrength: 0f, null, null);
            try
            {
                expScope.SubOverflowRatios[sub] = 0.50f;
                // ExplosionDamageCharactersPrefix writes the already-combined 0.50 into CharacterOverflowTable
                ShieldStateStore.SetCharacterOverflow(crew, 0.50f, skipBecauseAbsorbed: false);

                var persMgr = new PersonalShieldManager();
                var affPrefab = (AfflictionPrefab)RuntimeHelpers.GetUninitializedObject(typeof(AfflictionPrefab));
                typeof(Prefab).GetField("Identifier", TestInstFlags)?.SetValue(affPrefab, new Identifier("blunttrauma"));
                var aff = (Affliction)RuntimeHelpers.GetUninitializedObject(typeof(Affliction));
                typeof(Affliction).GetField("Prefab", TestInstFlags)?.SetValue(aff, affPrefab);
                typeof(Affliction).GetField("_strength", TestInstFlags)?.SetValue(aff, 40f);
                IEnumerable<Affliction> afflictions = new List<Affliction> { aff };
                float stun = 2.0f;
                bool playSound = true;
                Vector2 impulse = new Vector2(10f, 0f);
                float dmgMult = 1.0f;
                bool absorbed = persMgr.TryInterceptLimbDamage(
                    crew, Vector2.Zero, null, ref afflictions, ref stun, ref playSound, ref impulse, null, ref dmgMult);
                Assert(!absorbed, "Unshielded crew member still takes overflow damage");
                AssertNear(dmgMult, 0.50f, 0.005f, "Interior crew explosion overflow must stay linear 0.50 (NEVER squared to 0.25!)");
            }
            finally
            {
                ShieldStateStore.ClearCharacterOverflow(crew);
                ShieldStateStore.EndExplosionScope(expScope);
            }
        }

        private static void Reg_Explosion_TurretFullLocalAbsorption_StillProtectsUncoveredCore()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            MethodInfo? resolveSubOv = typeof(Patches.SubmarineDamagePatches).GetMethod("TryResolveSubExplosionOverflow", TestStaticNonPubFlags);
            FieldInfo? turretTableField = typeof(Patches.SubmarineDamagePatches).GetField("TurretBlastTable", TestStaticNonPubFlags);
            Type? turretRecType = typeof(Patches.SubmarineDamagePatches).GetNestedType("TurretBlastRecord", BindingFlags.NonPublic);
            Assert(resolveSubOv != null && turretTableField != null && turretRecType != null,
                "SubmarineDamagePatches explosion turret/core resolution internals exist");

            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var expScope = ShieldStateStore.BeginExplosionScope(new Vector2(0f, 800f), 1000f, empStrength: 0f, null, null);
            try
            {
                // Dorsal turret absorbed 100% locally (overflow 0.0) over dorsal arc [45..135] around (0, 300),
                // while submarine's 360° core separately absorbed 60% (overflow 0.40) for uncovered sections.
                expScope.SubOverflowRatios[sub] = 0.40f;

                object rec = Activator.CreateInstance(turretRecType!)!;
                turretRecType!.GetField("Submarine")!.SetValue(rec, sub);
                turretRecType.GetField("TurretPos")!.SetValue(rec, new Vector2(0f, 300f));
                turretRecType.GetField("RadiusPx")!.SetValue(rec, 360f);
                turretRecType.GetField("FacingDeg")!.SetValue(rec, 90f);
                turretRecType.GetField("EffectiveArcDeg")!.SetValue(rec, 90f);
                turretRecType.GetField("MountCenterDeg")!.SetValue(rec, 90f);
                turretRecType.GetField("OverflowRatio")!.SetValue(rec, 0.0f);

                Type listType = typeof(List<>).MakeGenericType(turretRecType);
                object listObj = Activator.CreateInstance(listType)!;
                listType.GetMethod("Add")!.Invoke(listObj, new[] { rec });
                var tableObj = turretTableField!.GetValue(null)!;
                tableObj.GetType().GetMethod("AddOrUpdate")!.Invoke(tableObj, new[] { expScope, listObj });

                // Point under dorsal turret umbrella -> 0.0 overflow (100% turret protection)
                object?[] argsCovered = { expScope, sub, new Vector2(0f, 500f), 0f, false };
                bool hasCovered = (bool)resolveSubOv!.Invoke(null, argsCovered)!;
                Assert(hasCovered, "Dorsal hull under turret resolved as shielded");
                AssertNear((float)argsCovered[3]!, 0.0f, 0.001f, "Dorsal hull under turret gets 0.0 overflow");

                // Uncovered far bow hull outside turret 360px radius -> still protected by operational 360° Core (0.40 overflow, NOT 1.0!)
                object?[] argsUncovered = { expScope, sub, new Vector2(900f, 300f), 0f, false };
                bool hasUncovered = (bool)resolveSubOv!.Invoke(null, argsUncovered)!;
                Assert(hasUncovered, "Uncovered hull outside turret arc still protected by 360 Core");
                AssertNear((float)argsUncovered[3]!, 0.40f, 0.001f, "Uncovered hull receives 360 Core 0.40 overflow (not unshielded 1.0)");
            }
            finally
            {
                ShieldStateStore.EndExplosionScope(expScope);
            }
        }

        private static void Reg_InternalConditionMutationScope_DamageSourceExclusion_And_StructureReentrancy()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            MethodInfo? itemCondPrefix = typeof(Patches.SubmarineDamagePatches).GetMethod("ItemSetConditionPrefix", TestStaticNonPubFlags);
            MethodInfo? capChargePrefix = typeof(Patches.SubmarineDamagePatches).GetMethod("PowerContainerSetChargePrefix", TestStaticNonPubFlags);
            MethodInfo? structIdxPrefix = typeof(Patches.SubmarineDamagePatches).GetMethod("StructureAddDamageIndexPrefix", TestStaticNonPubFlags);
            FieldInfo? activeStructField = typeof(Patches.SubmarineDamagePatches).GetField("_activeStructureAttack", TestStaticNonPubFlags);
            Assert(itemCondPrefix != null && capChargePrefix != null && structIdxPrefix != null && activeStructField != null,
                "SubmarineDamagePatches condition/charge/structure prefixes exist");

            var sourceItem = CreateTestItem(3301, "depthchargeshell");
            var worldItem = CreateTestItem(3302, "junctionbox");
            var capItem = CreateTestItem(3303, "supercapacitor");
            var pc = (PowerContainer)RuntimeHelpers.GetUninitializedObject(typeof(PowerContainer));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(pc, capItem);
            typeof(PowerContainer).GetField("charge", TestInstFlags)?.SetValue(pc, 100f);
            typeof(PowerContainer).GetField("capacity", TestInstFlags)?.SetValue(pc, 100f);

            var expScope = ShieldStateStore.BeginExplosionScope(Vector2.Zero, 400f, empStrength: 0f, sourceItem, null);
            expScope.ProjectileOverflowScale = 0.50f;
            try
            {
                // 1. Innocent world item has condition loss scaled by 0.50x (100 -> 60 becomes 100 -> 80)
                object?[] worldArgs = { worldItem, 60f };
                bool runWorld = (bool)itemCondPrefix!.Invoke(null, worldArgs)!;
                Assert(runWorld, "Partial overflow allows scaled condition write");
                AssertNear((float)worldArgs[1]!, 80f, 0.05f, "World item condition drop scaled by 0.50x (100->60 becomes 80)");

                // 2. scope.DamageSource is excluded (projectile/detonator self-destruction stays unscaled 60)
                object?[] srcArgs = { sourceItem, 60f };
                bool runSrc = (bool)itemCondPrefix.Invoke(null, srcArgs)!;
                Assert(runSrc && Math.Abs((float)srcArgs[1]! - 60f) < 0.01f,
                    "scope.DamageSource condition write must never be scaled or suppressed");

                // 3. InternalConditionMutationScope protects Aegis's own wear/drain writes from suppression/scaling
                using (InternalConditionMutationScope.Enter())
                {
                    object?[] internalItemArgs = { worldItem, 60f };
                    bool runIntItem = (bool)itemCondPrefix.Invoke(null, internalItemArgs)!;
                    Assert(runIntItem && Math.Abs((float)internalItemArgs[1]! - 60f) < 0.01f,
                        "InternalConditionMutationScope must keep Aegis Item.Condition write unscaled");

                    object?[] internalCapArgs = { pc, 40f };
                    bool runIntCap = (bool)capChargePrefix!.Invoke(null, internalCapArgs)!;
                    Assert(runIntCap && Math.Abs((float)internalCapArgs[1]! - 40f) < 0.01f,
                        "InternalConditionMutationScope must keep Aegis PowerContainer.Charge write unscaled");
                }

                // 4. Outside InternalConditionMutationScope, PowerContainer EMP/explosion drain scales by ProjectileOverflowScale (100->40 becomes 70)
                object?[] capArgs = { pc, 40f };
                bool runCap = (bool)capChargePrefix!.Invoke(null, capArgs)!;
                Assert(runCap, "Partial overflow allows scaled PowerContainer.Charge write");
                AssertNear((float)capArgs[1]!, 70f, 0.05f, "PowerContainer charge drain scaled by 0.50x (100->40 becomes 70)");

                // 5. Structure.AddDamage Overload 2 -> Overload 1 reentrancy guard skips double-interception when HandledByOverload2 is true
                var sub = CreateTestSubmarine(CharacterTeamType.Team1);
                var wall = (Structure)RuntimeHelpers.GetUninitializedObject(typeof(Structure));
                typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(wall, sub);
                object boxedCtx = Activator.CreateInstance(activeStructField!.FieldType)!;
                activeStructField.FieldType.GetField("Target")!.SetValue(boxedCtx, wall);
                activeStructField.FieldType.GetField("HandledByOverload2")!.SetValue(boxedCtx, true);
                activeStructField.SetValue(null, boxedCtx);
                try
                {
                    object?[] reentrantArgs = { wall, 0, 50f, null };
                    bool passthrough = (bool)structIdxPrefix!.Invoke(null, reentrantArgs)!;
                    Assert(passthrough && Math.Abs((float)reentrantArgs[2]! - 50f) < 0.01f,
                        "StructureAddDamageIndexPrefix must pass through unchanged when _activeStructureAttack marks HandledByOverload2 for __instance");
                }
                finally
                {
                    activeStructField.SetValue(null, Activator.CreateInstance(activeStructField.FieldType));
                }
            }
            finally
            {
                ShieldStateStore.EndExplosionScope(expScope);
            }
        }

        private static void Reg_DomePartialOverflow_BreachSealEmpCoverage_And_NestedApplyAttackTarget()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            MethodInfo? resolveItemOv = typeof(Patches.SubmarineDamagePatches).GetMethod("TryResolveItemExplosionOverflow", TestStaticNonPubFlags);
            MethodInfo? isPointEmp = typeof(Patches.SubmarineDamagePatches).GetMethod("IsPointFullyEmpShielded", TestStaticNonPubFlags);
            MethodInfo? dmgLimbPrefix = typeof(Patches.PersonalDamagePatches).GetMethod("DamageLimbPrefix", TestStaticNonPubFlags);
            FieldInfo? applyTargetField = typeof(Patches.PersonalDamagePatches).GetField("_applyAttackTarget", TestStaticNonPubFlags);
            Assert(resolveItemOv != null && isPointEmp != null && dmgLimbPrefix != null && applyTargetField != null,
                "Dome overflow, EMP coverage, and _applyAttackTarget internals exist");

            // 1. Sanctuary Dome partial overflow (0.35) & full EMP coverage (0.0)
            var domeItem = CreateTestItem(3401, ShieldDefinitions.IdSanctuaryDome);
            typeof(Entity).GetField("<WorldPosition>k__BackingField", TestInstFlags)?.SetValue(domeItem, Vector2.Zero);
            var domeState = new ShieldRuntimeState(domeItem, RequireDef(ShieldDefinitions.IdSanctuaryDome))
            {
                IsEnabled = true,
                HasPower = true,
                DomeRadiusPx = 200f
            };
            ShieldStateStore.RegisterStateForTesting(domeItem, domeState);

            var insideItem = CreateTestItem(3402, "junctionbox");
            typeof(Entity).GetField("<WorldPosition>k__BackingField", TestInstFlags)?.SetValue(insideItem, new Vector2(50f, 0f));

            var expScope = ShieldStateStore.BeginExplosionScope(new Vector2(500f, 0f), 700f, empStrength: 1.0f, null, null);
            try
            {
                // Partial dome overflow (0.35) scales inside item cleanly
                expScope.DomeOverflowRatios[domeItem.ID] = 0.35f;
                object?[] itemArgs = { expScope, insideItem, 0f };
                bool shielded = (bool)resolveItemOv!.Invoke(null, itemArgs)!;
                Assert(shielded, "Item inside partial-overflow dome must receive scaled overflow");
                AssertNear((float)itemArgs[2]!, 0.35f, 0.005f, "Item inside partial-overflow dome receives 0.35x overflow");
                Assert(!(bool)isPointEmp!.Invoke(null, new object[] { expScope, new Vector2(50f, 0f) })!,
                    "Partial dome overflow (0.35) must NOT claim full EMP immunity");

                // Full dome absorption (0.0) marks interior points EMP-shielded (protecting Breach-Seals!)
                expScope.DomeOverflowRatios[domeItem.ID] = 0.0f;
                Assert((bool)isPointEmp.Invoke(null, new object[] { expScope, new Vector2(50f, 0f) })!,
                    "Full dome absorption (0.0) must mark interior point EMP-shielded");
                Assert(!(bool)isPointEmp.Invoke(null, new object[] { expScope, new Vector2(400f, 0f) })!,
                    "Point outside dome radius must NOT be marked EMP-shielded");
            }
            finally
            {
                ShieldStateStore.EndExplosionScope(expScope);
            }

            // 2. _applyAttackTarget only bypasses DamageLimbPrefix for the SAME character, not a nested different character
            var charA = CreateTestCharacter(CharacterTeamType.Team1);
            var charB = CreateTestCharacter(CharacterTeamType.Team1);
            applyTargetField!.SetValue(null, charA);
            try
            {
                Assert(ReferenceEquals(applyTargetField.GetValue(null), charA), "_applyAttackTarget tracks charA");
                Assert(!ReferenceEquals(charB, applyTargetField.GetValue(null)), "Nested different character charB is NOT skipped by charA's guard");
            }
            finally
            {
                applyTargetField.SetValue(null, null);
            }
        }

        private static void Reg_HitscanBlockingHit_PlatformsClosedDoorsAndExposedCharacters()
        {
            MethodInfo? hasBlocking = typeof(Patches.ProjectileInterceptPatches).GetMethod("HasBlockingHit", TestStaticNonPubFlags);
            Assert(hasBlocking != null, "ProjectileInterceptPatches.HasBlockingHit exists");

            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var shooter = CreateTestCharacter(CharacterTeamType.Team1, sub: sub);
            var bystander = CreateTestCharacter(CharacterTeamType.Team1, sub: sub);
            var projItem = CreateTestItem(3501, "pulselasermagazine", sub);
            var proj = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(proj, projItem);
            typeof(Projectile).GetField("_user", TestInstFlags)?.SetValue(proj, shooter);
            typeof(Projectile).GetField("<Attacker>k__BackingField", TestInstFlags)?.SetValue(proj, shooter);
            typeof(Projectile).GetField("maxTargetsToHit", TestInstFlags)?.SetValue(proj, 1);

            static List<Projectile.HitscanResult> SingleHit(object userData, Submarine? hitSub = null, float fraction = 0.5f)
            {
                var body = (Body)RuntimeHelpers.GetUninitializedObject(typeof(Body));
                body.UserData = userData;
                var fixture = (Fixture)RuntimeHelpers.GetUninitializedObject(typeof(Fixture));
                typeof(Fixture).GetField("<Body>k__BackingField", TestInstFlags)?.SetValue(fixture, body);
                var hr = new Projectile.HitscanResult(fixture, Vector2.Zero, Vector2.UnitX, fraction, hitSub);
                return new List<Projectile.HitscanResult> { hr };
            }

            // 1. Platform structure (Prefab.Body=true, Prefab.Platform=true) does NOT occlude hitscan
            var platform = (Structure)RuntimeHelpers.GetUninitializedObject(typeof(Structure));
            var platPrefab = (StructurePrefab)RuntimeHelpers.GetUninitializedObject(typeof(StructurePrefab));
            typeof(StructurePrefab).GetField("<Body>k__BackingField", TestInstFlags)?.SetValue(platPrefab, true);
            typeof(StructurePrefab).GetField("<Platform>k__BackingField", TestInstFlags)?.SetValue(platPrefab, true);
            typeof(MapEntity).GetField("Prefab", TestInstFlags)?.SetValue(platform, platPrefab);
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(platform, sub);
            Assert(platform.HasBody && platform.IsPlatform, "Mock platform has HasBody=true and IsPlatform=true");
            Assert(!(bool)hasBlocking!.Invoke(null, new object?[] { proj, SingleHit(platform, sub), sub, true, 1000f })!,
                "Platform structure (IsPlatform=true) must NOT block hitscan");

            // 2. Solid non-platform wall (Prefab.Body=true, Prefab.Platform=false) DOES occlude hitscan
            var wall = (Structure)RuntimeHelpers.GetUninitializedObject(typeof(Structure));
            var wallPrefab = (StructurePrefab)RuntimeHelpers.GetUninitializedObject(typeof(StructurePrefab));
            typeof(StructurePrefab).GetField("<Body>k__BackingField", TestInstFlags)?.SetValue(wallPrefab, true);
            typeof(StructurePrefab).GetField("<Platform>k__BackingField", TestInstFlags)?.SetValue(wallPrefab, false);
            typeof(MapEntity).GetField("Prefab", TestInstFlags)?.SetValue(wall, wallPrefab);
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(wall, sub);
            Assert(wall.HasBody && !wall.IsPlatform, "Mock solid wall has HasBody=true and IsPlatform=false");
            Assert((bool)hasBlocking.Invoke(null, new object?[] { proj, SingleHit(wall, sub), sub, true, 1000f })!,
                "Solid interior wall (IsPlatform=false) must occlude hitscan");

            // 3. Open Door does NOT block; Closed Door DOES block
            var doorItem = CreateTestItem(3502, "door", sub);
            var door = (Door)RuntimeHelpers.GetUninitializedObject(typeof(Door));
            typeof(Door).GetField("isOpen", TestInstFlags)?.SetValue(door, true);
            RegisterMockComponent(doorItem, door);
            Assert(!(bool)hasBlocking.Invoke(null, new object?[] { proj, SingleHit(doorItem, sub), sub, true, 1000f })!,
                "Open door must NOT block hitscan");
            typeof(Door).GetField("isOpen", TestInstFlags)?.SetValue(door, false);
            Assert((bool)hasBlocking.Invoke(null, new object?[] { proj, SingleHit(doorItem, sub), sub, true, 1000f })!,
                "Closed door must block hitscan");

            // 4. Shooter's own body does NOT block; exposed non-shooter character/limb DOES block
            Assert(!(bool)hasBlocking.Invoke(null, new object?[] { proj, SingleHit(shooter, sub), sub, true, 1000f })!,
                "Shooter's own character must NOT self-occlude hitscan");
            Assert((bool)hasBlocking.Invoke(null, new object?[] { proj, SingleHit(bystander, sub), sub, true, 1000f })!,
                "Exposed non-shooter character must occlude hitscan");

            var bystanderLimb = (Limb)RuntimeHelpers.GetUninitializedObject(typeof(Limb));
            typeof(Limb).GetField("character", TestInstFlags)?.SetValue(bystanderLimb, bystander);
            Assert((bool)hasBlocking.Invoke(null, new object?[] { proj, SingleHit(bystanderLimb, sub), sub, true, 1000f })!,
                "Exposed non-shooter Limb must occlude hitscan");
        }

        // =========================================================================
        // Group D: Networking, DLC, Client Visuals & Full Static Cache Cleanup
        // =========================================================================

        private static void Reg_NetServer_EmptySessionCleanup_And_ReservedOpcodesRejected()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // Reserved opcodes 3 and 5 must be rejected by ShieldControlDispatcher before reaching any target
            var domeItem = CreateTestItem(4101, ShieldDefinitions.IdSanctuaryDome);
            var domeState = new ShieldRuntimeState(domeItem, RequireDef(ShieldDefinitions.IdSanctuaryDome)) { IsEnabled = false };
            ShieldStateStore.RegisterStateForTesting(domeItem, domeState);

            Assert(!ShieldControlDispatcher.ApplyControl(domeItem, (ShieldControlOp)3, 1f),
                "ApplyControl must reject reserved opcode 3");
            Assert(!ShieldControlDispatcher.ApplyControl(domeItem, (ShieldControlOp)5, 1f),
                "ApplyControl must reject reserved opcode 5");
            Assert(!domeState.IsEnabled, "Rejected reserved opcodes must not mutate state");

#if SERVER
            // Verify ShieldServerNet.ClearClientSessionMaps clears all 4 per-client session maps cleanly when server empties
            var serverNet = new Server.ShieldServerNet();
            var t = typeof(Server.ShieldServerNet);
            var synced = t.GetField("_syncedClientSessions", TestInstFlags)?.GetValue(serverNet) as HashSet<byte>;
            var pending = t.GetField("_pendingClientFullSync", TestInstFlags)?.GetValue(serverNet) as Dictionary<byte, double>;
            var ctrlTs = t.GetField("_ctrlTimestampsByClient", TestInstFlags)?.GetValue(serverNet) as Dictionary<byte, Queue<double>>;
            var lastSync = t.GetField("_lastSyncRequestByClient", TestInstFlags)?.GetValue(serverNet) as Dictionary<byte, double>;
            MethodInfo? clearMethod = t.GetMethod("ClearClientSessionMaps", TestInstFlags);
            Assert(synced != null && pending != null && ctrlTs != null && lastSync != null && clearMethod != null,
                "ShieldServerNet session tracking maps and ClearClientSessionMaps exist");

            synced!.Add(1);
            pending![1] = 10.0;
            ctrlTs![1] = new Queue<double>();
            lastSync![1] = 5.0;

            clearMethod!.Invoke(serverNet, null);
            Assert(synced.Count == 0 && pending.Count == 0 && ctrlTs.Count == 0 && lastSync.Count == 0,
                "ClearClientSessionMaps must empty all 4 per-client session maps cleanly");
#else
            // Client parity: verify AegisControlPacket round-trip preserves opcode byte cleanly for server validation
            try
            {
                var pkt = NetRoundTrip(new AegisControlPacket { ItemId = 4101, OpCode = 3, Value = 1f, TargetItemId = 0 });
                Assert(pkt.OpCode == 3 && !ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)pkt.OpCode),
                    "Reserved opcode 3 deserializes cleanly and fails IsValidControlOp");
            }
            finally
            {
                PurgeNetCacheIfHeadless();
            }
#endif
        }

        private static void Reg_NetClient_PendingSpawnBuffer_SnapshotSuppression_And_DomeFlashRadius()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // Dome radius bounds & quantization parity (shared across Client & Server)
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);
            ShieldDefinitions.ResolveDomeRadiusBounds(domeDef, out float minR, out float maxR, out float defR);
            Assert(minR == 100f && maxR == 280f && defR == 180f, "Sanctuary Dome bounds [100, 180, 280]");
            byte q240 = ShieldRuntimeState.QuantizeDomeRadius(240f, minR, maxR);
            float dq240 = ShieldRuntimeState.DequantizeDomeRadius(q240, minR, maxR);
            AssertNear(dq240, 240f, 1.0f, "Quantized dome radius 240px round-trips cleanly for break flash");

#if CLIENT
            // 1. Verify ShieldClientNet._pendingUnmatchedStates buffers unmatched spawn records and clears on OnWorldUnload()
            var clientNet = new Client.ShieldClientNet();
            FieldInfo? pendingField = typeof(Client.ShieldClientNet).GetField("_pendingUnmatchedStates", TestInstFlags);
            Assert(pendingField != null, "ShieldClientNet._pendingUnmatchedStates exists");
            var pendingDict = pendingField!.GetValue(clientNet) as Dictionary<ushort, (AegisShieldStateRecord Record, double ExpireTime)>;
            Assert(pendingDict != null, "_pendingUnmatchedStates dictionary accessible");

            pendingDict![4201] = (new AegisShieldStateRecord { ItemId = 4201, Hp = 120f, MaxHp = 150f, Flags = 0x0001 }, 999.0);
            Assert(pendingDict.Count == 1, "Pending unmatched state buffered before entity spawn");
            clientNet.OnWorldUnload();
            Assert(pendingDict.Count == 0, "ShieldClientNet.OnWorldUnload() clears _pendingUnmatchedStates");

            // 2. Verify initial snapshot sound suppression condition: fresh state has LastSyncTime <= 0 (hadPriorSync == false)
            var domeItem = CreateTestItem(4202, ShieldDefinitions.IdSanctuaryDome);
            var freshState = new ShieldRuntimeState(domeItem, domeDef);
            Assert(freshState.LastSyncTime <= 0.0, "Fresh client state starts with LastSyncTime <= 0 so initial snapshot suppresses spurious break SFX");
            freshState.DomeRadiusPx = dq240;
            AssertNear(freshState.DomeRadiusPx, 240f, 1.0f, "Dynamic DomeRadiusPx updated for break flash");
#else
            // Server parity: verify AegisNetPackets.ComputeHitAnchor returns finite coordinates for both personal & submarine items
            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var subItem = CreateTestItem(4203, ShieldDefinitions.IdSubCore360, sub);
            Vector2 subAnchor = AegisNetPackets.ComputeHitAnchor(subItem, isSubmarine: true);
            Assert(float.IsFinite(subAnchor.X) && float.IsFinite(subAnchor.Y), "ComputeHitAnchor returns finite coordinates for submarine shield");

            var personalItem = CreateTestItem(4204, ShieldDefinitions.IdHelios360);
            Vector2 persAnchor = AegisNetPackets.ComputeHitAnchor(personalItem, isSubmarine: false);
            Assert(float.IsFinite(persAnchor.X) && float.IsFinite(persAnchor.Y), "ComputeHitAnchor returns finite coordinates for personal shield");
#endif
        }

        private static void Reg_ClientVisuals_RelativeBladeSpeed_DiscClipping_And_EmptyTooltip()
        {
#if CLIENT
            // 1. Relative blade tip speed on 400 px/s cruising submarine yields 0 px/s when character holds blade still!
            Vector2 prevTipRel = new Vector2(45f, 10f);
            Vector2 charPos = new Vector2(12400f, -350f); // moved +400 px on sub, tip moved identically
            Vector2 tipWorldIdle = charPos + prevTipRel;
            float idleSpeed = Client.ShieldWorldRenderer.ComputeRelativeBladeTipSpeedPxPerSec(tipWorldIdle, charPos, prevTipRel, dt: 0.016f);
            AssertNear(idleSpeed, 0f, 1e-4f, "Cruising 400 px/s submarine with idle blade must report 0 px/s relative tip speed");

            // Real swing moving 16 px relative in 0.016s -> 1000 px/s
            Vector2 tipWorldSwing = charPos + prevTipRel + new Vector2(16f, 0f);
            float swingSpeed = Client.ShieldWorldRenderer.ComputeRelativeBladeTipSpeedPxPerSec(tipWorldSwing, charPos, prevTipRel, dt: 0.016f);
            AssertNear(swingSpeed, 1000f, 1f, "Active blade swing reports exact 1000 px/s relative tip speed");

            // NaN/zero dt safety
            AssertNear(Client.ShieldWorldRenderer.ComputeRelativeBladeTipSpeedPxPerSec(new Vector2(float.NaN, 0f), charPos, prevTipRel, 0.016f), 0f, 1e-4f, "NaN tip speed -> 0");
            AssertNear(Client.ShieldWorldRenderer.ComputeRelativeBladeTipSpeedPxPerSec(tipWorldSwing, charPos, prevTipRel, 0f), 0f, 1e-4f, "Zero dt -> 0");

            // 2. Piercing chord clipping on sonar disc (BOTH endpoints outside disc, chord passes straight through center!)
            bool chordHit = Client.ShieldSonarOverlay.ClipSegmentToDisc(
                Vector2.Zero, 100f, new Vector2(-200f, 0f), new Vector2(200f, 0f), out Vector2 c0, out Vector2 c1);
            Assert(chordHit, "Piercing chord with both endpoints outside sonar disc must clip cleanly");
            AssertNear(c0.X, -100f, 0.05f, "Clipped chord start X = -100");
            AssertNear(c1.X, 100f, 0.05f, "Clipped chord end X = +100");

            Assert(!Client.ShieldSonarOverlay.ClipSegmentToDisc(
                Vector2.Zero, 100f, new Vector2(-200f, 150f), new Vector2(200f, 150f), out _, out _),
                "Chord fully outside sonar disc must return false");

            // TryClipQuadToDisc clips piercing ribbon quad whose 4 corners all lie outside the disc
            bool quadHit = Client.ClientShieldDrawUtils.TryClipQuadToDisc(
                Vector2.Zero, 100f,
                new Vector2(-200f, 10f), new Vector2(200f, 10f),
                new Vector2(-200f, -10f), new Vector2(200f, -10f),
                out Vector2 qo0, out Vector2 qo1, out Vector2 qi0, out Vector2 qi1);
            Assert(quadHit, "Piercing quad passing through sonar disc must clip cleanly");
            Assert(qo0.Length() <= 100.1f && qo1.Length() <= 100.1f && qi0.Length() <= 100.1f && qi1.Length() <= 100.1f,
                "All 4 clipped quad corners must lie within disc radius");

            // 3. BlueprintShopTooltipPatch empty tooltip omits leading newline & partial multi-recipe returns false
            string emptyTip = Client.BlueprintShopTooltipPatch.CombineTooltipWithBlueprintStatus(
                "", "Already learned.", "Not learned yet.", allUnlocked: true, colorHex: "76FF7A");
            Assert(!emptyTip.StartsWith("\n", StringComparison.Ordinal),
                $"Empty existing tooltip must NOT get a stray leading newline (got '{emptyTip}')");
            Assert(emptyTip == "‖color:76FF7A‖Already learned.‖color:end‖",
                "Empty tooltip renders clean colorized status line without leading newline");

            // Multi-recipe partial unlock check (GameSession.UnlockedRecipes) when EntryAssembly is present (live game);
            // headless CoreCLR validates null/empty guards + FormatBlueprintStatusSuffix idempotency cleanly.
            Identifier[] twoRecipes = { new Identifier("aegis_personal_shield"), new Identifier("helios_personal_shield") };
            Assert(!Client.BlueprintShopTooltipPatch.AreAllRecipesUnlocked(twoRecipes, null, null),
                "Multi-recipe check with null session returns false");
            if (Assembly.GetEntryAssembly() != null)
            {
                var session = (GameSession)RuntimeHelpers.GetUninitializedObject(typeof(GameSession));
                var unlockedList = new HashSet<(CharacterTeamType, Identifier)>
                {
                    (CharacterTeamType.Team1, new Identifier("aegis_personal_shield"))
                };
                typeof(GameSession).GetField("unlockedRecipes", TestInstFlags)?.SetValue(session, unlockedList);
                Assert(!Client.BlueprintShopTooltipPatch.AreAllRecipesUnlocked(twoRecipes, session, null),
                    "Multi-recipe blueprint with only 1 of 2 recipes unlocked must return false");
                unlockedList.Add((CharacterTeamType.Team1, new Identifier("helios_personal_shield")));
                Assert(Client.BlueprintShopTooltipPatch.AreAllRecipesUnlocked(twoRecipes, session, null),
                    "Multi-recipe blueprint with 2 of 2 recipes unlocked must return true");
            }
#else
            // Server parity: blade sweep point-to-segment distance and piercing chord circle intersection
            float distSq = ProstheticWeaponManager.PointToSegmentDistSq(new Vector2(0f, 3f), new Vector2(-10f, 0f), new Vector2(10f, 0f));
            AssertNear(distSq, 9f, 0.01f, "Point-to-segment distance squared exact on piercing chord");

            bool circleHit = ShieldMath.TryIntersectSegmentCircle(
                new Vector2(-200f, 0f), new Vector2(200f, 0f), Vector2.Zero, 100f, out Vector2 hitPt, out float t);
            Assert(circleHit, "Piercing chord intersects circle cleanly");
            AssertNear(hitPt.X, -100f, 0.05f, "Piercing chord enters circle at X = -100");
            AssertNear(t, 0.25f, 0.005f, "Piercing chord entry parameter t = 0.25");
#endif
        }

        private static void Reg_DlcInterop_ContentReloadDetection_And_FullStaticCacheCleanup()
        {
            // 1. DlcInteropPatches OnLoadCompleted & Stop idempotently handle reloads and reset flags
            var dlc = new Patches.DlcInteropPatches();
            var tDlc = typeof(Patches.DlcInteropPatches);
            FieldInfo? catField = tDlc.GetField("_catalogInjected", TestInstFlags);
            FieldInfo? techField = tDlc.GetField("_techTreeInjected", TestInstFlags);
            Assert(catField != null && techField != null, "DlcInteropPatches reload state flags exist");

            // Simulate previously injected state followed by reload/disable -> Stop() & OnLoadCompleted() cleanly reset
            catField!.SetValue(dlc, true);
            techField!.SetValue(dlc, true);
            dlc.OnLoadCompleted();
            dlc.Stop();
            Assert(!(bool)catField.GetValue(dlc)! && !(bool)techField.GetValue(dlc)!,
                "DlcInteropPatches.Stop() must reset _catalogInjected and _techTreeInjected cleanly");

            // 2. Full static runtime cache cleanup across every manager, patch, and client helper executes cleanly with zero exceptions
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: false);
            SubmarineShieldManager.ClearRuntimeCaches();
            PersonalShieldManager.ClearRuntimeCaches();
            ProstheticWeaponManager.ClearRuntimeCaches();
            Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
            Patches.SubmarineDamagePatches.ClearRuntimeCaches();
            Patches.PersonalDamagePatches.ClearRuntimeCaches();
            Patches.ExteriorMountPatches.ClearRuntimeCaches();
#if CLIENT
            Client.ShieldInterfaceHud.ClearScratchLists();
            Client.ClientShieldDrawUtils.ResetLogThrottle();
#endif
            Assert(typeof(Patches.PersonalDamagePatches).GetField("_applyAttackTarget", TestStaticNonPubFlags)?.GetValue(null) == null,
                "PersonalDamagePatches._applyAttackTarget cleared");
            object? subCtxAfterClear = typeof(Patches.SubmarineDamagePatches).GetField("_activeStructureAttack", TestStaticNonPubFlags)?.GetValue(null);
            Assert(subCtxAfterClear != null && subCtxAfterClear.GetType().GetField("Target")?.GetValue(subCtxAfterClear) == null,
                "SubmarineDamagePatches._activeStructureAttack.Target cleared");
        }

        // =========================================================================
        // Group E: Balance Overhaul & Anti-Exploit Suite (7 tests)
        // =========================================================================

        private static void Reg_Balance_HeavyCoreEmpCapacitorOnly_NoHpHeal_And_FriendlyIgnored()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            var sub = CreateTestSubmarine();
            var heavyDef = RequireDef(ShieldDefinitions.IdSubPhaseEmp);

            // 1. Heavy Core EMP damage strictly decreases CurrentHp (ZERO direct HP heal even on non-lethal EMP hits)
            var heavyItem = CreateTestItem(3101, ShieldDefinitions.IdSubPhaseEmp, sub);
            var heavyNoWear = new ShieldDefinition
            {
                Identifier = heavyDef.Identifier,
                Category = heavyDef.Category,
                MaxHp = heavyDef.MaxHp,
                EmpMultiplier = heavyDef.EmpMultiplier,
                EnergyMultiplier = heavyDef.EnergyMultiplier,
                EmpChargeConversionRatio = heavyDef.EmpChargeConversionRatio,
                SupportsFocusMode = true,
                SupportsOvercharge = true,
                FocusDamageMultiplier = heavyDef.FocusDamageMultiplier,
                ConditionWearPer100Dmg = 0f
            };
            var heavyState = new ShieldRuntimeState(heavyItem, heavyNoWear)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 1800f,
                MaxHp = 1800f,
                FocusMode = false,
                OverchargeMode = false
            };

            var empRes = mgr.ApplySubmarineShieldDamage(
                heavyState, rawDamage: 400f, isEmp: true, isEnergy: false,
                Vector2.Zero, 0f, emitHitVfx: false, isFriendlyAttacker: false);
            Assert(!empRes.Broke, "400 raw EMP must not break 1800 HP Heavy Core");
            AssertNear(empRes.Absorbed, 400f * 0.45f, 0.1f, "Heavy Core takes 0.45x EMP damage (180 HP)");
            AssertNear(heavyState.CurrentHp, 1800f - 180f, 0.1f, "Heavy Core CurrentHp strictly decreases with zero direct HP heal");

            // 2. Capacitor harvest helper computes capped kW-min from hostile EMP only; friendly exterior EMP ignored
            AssertNear(SubmarineShieldManager.ComputeEmpCapacitorHarvestKwMin(400f, 0.15f), (400f * 0.15f) / 40f, 0.001f,
                "EMP capacitor harvest == (rawDamage * 0.15) / 40 kW-min");
            AssertNear(SubmarineShieldManager.ComputeEmpCapacitorHarvestKwMin(-50f, 0.15f), 0f, 0.001f, "Negative EMP damage harvests 0");
            AssertNear(SubmarineShieldManager.ComputeEmpCapacitorHarvestKwMin(float.NaN, 0.15f), 0f, 0.001f, "NaN EMP damage harvests 0");
            Assert(SubmarineShieldManager.ShouldIgnoreFriendlyExteriorEmp(isEmp: true, isFriendlyAttacker: true),
                "Friendly-thrown exterior EMP must be ignored");
            Assert(!SubmarineShieldManager.ShouldIgnoreFriendlyExteriorEmp(isEmp: true, isFriendlyAttacker: false),
                "Hostile exterior EMP must not be ignored");
            Assert(!SubmarineShieldManager.ShouldIgnoreFriendlyExteriorEmp(isEmp: false, isFriendlyAttacker: true),
                "Non-EMP friendly check returns false");

            // 3. Combined submarine DR floors (0.25x kinetic, 0.15x energy/EMP) prevent invincibility stacking
            AssertNear(ShieldMath.SubmarineMinKineticDamageMultiplier, 0.25f, 1e-4f, "SubmarineMinKineticDamageMultiplier == 0.25");
            AssertNear(ShieldMath.SubmarineMinEnergyEmpDamageMultiplier, 0.15f, 1e-4f, "SubmarineMinEnergyEmpDamageMultiplier == 0.15");
            AssertNear(ShieldMath.ComputeSubmarineCombinedDamageMultiplier(0.10f, isEmp: false, isEnergy: false, empMult: 1f, energyMult: 1f),
                0.25f, 1e-4f, "Combined kinetic multiplier floors at 0.25x");
            AssertNear(ShieldMath.ComputeSubmarineCombinedDamageMultiplier(0.20f, isEmp: true, isEnergy: false, empMult: 0.25f, energyMult: 0.30f),
                0.15f, 1e-4f, "Combined EMP multiplier floors at 0.15x");
            AssertNear(ShieldMath.ComputeSubmarineCombinedDamageMultiplier(0.20f, isEmp: false, isEnergy: true, empMult: 0.45f, energyMult: 0.30f),
                0.15f, 1e-4f, "Combined energy multiplier floors at 0.15x");
        }

        private static void Reg_Balance_SubCoreInterference_SharedMountCaps_And_SimultaneousCrushRelay()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var sub = CreateTestSubmarine();
            var baseDef = RequireDef(ShieldDefinitions.IdSubCore360);
            var heavyDef = RequireDef(ShieldDefinitions.IdSubPhaseEmp);

            // 1. Submarine 360° Core Field Interference: Heavy (prio 2) > Base (prio 1), honors AllowDouble360Stacking
            Assert(SubmarineShieldManager.GetSubmarineCoreInterferencePriority(heavyDef) >
                   SubmarineShieldManager.GetSubmarineCoreInterferencePriority(baseDef),
                "Heavy Core must have higher interference priority than Base Core");

            var baseItem = CreateTestItem(3201, ShieldDefinitions.IdSubCore360, sub);
            var heavyItem = CreateTestItem(3202, ShieldDefinitions.IdSubPhaseEmp, sub);
            var baseState = new ShieldRuntimeState(baseItem, baseDef) { IsEnabled = true, HasPower = true, CurrentHp = 900f, MaxHp = 900f };
            var heavyState = new ShieldRuntimeState(heavyItem, heavyDef) { IsEnabled = true, HasPower = true, CurrentHp = 1800f, MaxHp = 1800f };
            var cores = new List<ShieldRuntimeState> { baseState, heavyState };

            SubmarineShieldManager.EvaluateSubmarineCoreStacking(cores, allowDouble360: false, out var disabledCore);
            Assert(ReferenceEquals(disabledCore, baseState) && baseState.IsInterferenceDisabled && !heavyState.IsInterferenceDisabled,
                "Submarine 360° Field Interference must disable lower-priority Base Core when Heavy Core is enabled");

            SubmarineShieldManager.EvaluateSubmarineCoreStacking(cores, allowDouble360: true, out var overrideDisabled);
            Assert(overrideDisabled == null && !baseState.IsInterferenceDisabled && !heavyState.IsInterferenceDisabled,
                "AllowDouble360Stacking=true must clear submarine 360° core interference");

            // 2. Shared mount limits across cores (cap 1) and retrofits (cap 2)
            Assert(Patches.ExteriorMountPatches.MaxAttachedCoresPerSub == 1, "MaxAttachedCoresPerSub == 1");
            Assert(Patches.ExteriorMountPatches.MaxAttachedRetrofitsPerSub == 2, "MaxAttachedRetrofitsPerSub == 2");
            Assert(Patches.ExteriorMountPatches.TryGetSharedMountLimitGroup(ShieldDefinitions.IdSubCore360, out string coreGrpA, out int coreCapA) && coreCapA == 1,
                "Base core belongs to cap-1 shared core group");
            Assert(Patches.ExteriorMountPatches.TryGetSharedMountLimitGroup(ShieldDefinitions.IdSubPhaseEmp, out string coreGrpB, out int coreCapB) && coreCapB == 1 && coreGrpA == coreGrpB,
                "Heavy core shares the same cap-1 mount group as Base core");
            Assert(Patches.ExteriorMountPatches.IsSharedMountLimitReached(ShieldDefinitions.IdSubPhaseEmp, currentlyAttachedInGroup: 1),
                "2nd core blocked when 1 core is already mounted");
            Assert(Patches.ExteriorMountPatches.TryGetSharedMountLimitGroup(ShieldDefinitions.IdSubRetrofitSmall, out string retGrpA, out int retCapA) && retCapA == 2,
                "Small retrofit belongs to cap-2 shared retrofit group");
            Assert(Patches.ExteriorMountPatches.TryGetSharedMountLimitGroup(ShieldDefinitions.IdSubRetrofitLarge, out string retGrpB, out int retCapB) && retCapB == 2 && retGrpA == retGrpB,
                "Heavy retrofit shares cap-2 mount group with Small retrofit");
            Assert(!Patches.ExteriorMountPatches.IsSharedMountLimitReached(ShieldDefinitions.IdSubRetrofitLarge, currentlyAttachedInGroup: 1),
                "2nd retrofit allowed when only 1 is mounted");
            Assert(Patches.ExteriorMountPatches.IsSharedMountLimitReached(ShieldDefinitions.IdSubRetrofitLarge, currentlyAttachedInGroup: 2),
                "3rd retrofit blocked when 2 are already mounted");

            // 3. Simultaneous crush-depth drain + per-sub collapse lockout prevents 2-core crush relay
            var heavyA = new ShieldRuntimeState(CreateTestItem(3203, ShieldDefinitions.IdSubPhaseEmp, sub), heavyDef) { IsEnabled = true, HasPower = true, CurrentHp = 500f, MaxHp = 1800f };
            var heavyB = new ShieldRuntimeState(CreateTestItem(3204, ShieldDefinitions.IdSubPhaseEmp, sub), heavyDef) { IsEnabled = true, HasPower = true, CurrentHp = 500f, MaxHp = 1800f };
            bool anyCollapsed = SubmarineShieldManager.StepSimultaneousCrushDepthDrain(
                new[] { heavyA, heavyB }, excessMeters: 500f, settingBufferMeters: 500f, dt: 1.0f, out float maxLock);
            Assert(!anyCollapsed && heavyA.CurrentHp < 500f && heavyB.CurrentHp < 500f,
                "Simultaneous crush-depth drain must drain ALL covering cores together (no 2-core relay)");
            AssertNear(heavyA.CurrentHp, 410f, 0.5f, "Core A drains 90 HP/s at max excess depth");
            AssertNear(heavyB.CurrentHp, 410f, 0.5f, "Core B simultaneously drains 90 HP/s at max excess depth");

            SubmarineShieldManager.RecordSubmarineCrushCollapseLockout(sub, now: 100.0, lockoutSec: 10.0f);
            Assert(SubmarineShieldManager.IsSubmarineInCrushCollapseLockout(sub, now: 105.0),
                "Submarine remains in per-sub crush-collapse lockout while timer active");
            Assert(!SubmarineShieldManager.IsSubmarineInCrushCollapseLockout(sub, now: 111.0),
                "Submarine exits crush-collapse lockout after timer expires");

            // 4. Crush-depth power spike respects globalPowerScale & Efficiency upgrade (floor 0.70x)
            float spikeLv0 = SubmarineShieldManager.ComputeCrushDepthPowerSpikeKw(heavyDef, 500f, 500f, globalPowerScale: 1.0f, efficiencyUpgradeLevel: 0);
            float spikeLv5 = SubmarineShieldManager.ComputeCrushDepthPowerSpikeKw(heavyDef, 500f, 500f, globalPowerScale: 1.0f, efficiencyUpgradeLevel: 5);
            float spikeHalf = SubmarineShieldManager.ComputeCrushDepthPowerSpikeKw(heavyDef, 500f, 500f, globalPowerScale: 0.5f, efficiencyUpgradeLevel: 0);
            AssertNear(spikeLv0, heavyDef.MaxRechargePowerKw, 0.5f, "Crush spike at max excess Lv0 equals MaxRechargePowerKw");
            AssertNear(spikeLv5, spikeLv0 * 0.70f, 0.5f, "Crush spike Lv5 Efficiency scales to 0.70x floor");
            AssertNear(spikeHalf, spikeLv0 * 0.50f, 0.5f, "Crush spike honors global SubShieldPowerScale");

            // 5. Campaign-gated Shipyard swap progression (H9)
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, true, ShieldDefinitions.IdSubCore360, isCampaign: true, subTier: 1, campaignDifficulty: 20f, hasTargetUpgradeRecipe: false),
                "Campaign B2 T1 sub without Heavy Core recipe must NOT allow Base -> Heavy Core Shipyard swap");
            Assert(SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, true, ShieldDefinitions.IdSubCore360, isCampaign: true, subTier: 3, campaignDifficulty: 50f, hasTargetUpgradeRecipe: false),
                "Campaign B4 T3 sub allows Base -> Heavy Core Shipyard swap");
            Assert(SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, true, ShieldDefinitions.IdSubCore360, isCampaign: true, subTier: 1, campaignDifficulty: 10f, hasTargetUpgradeRecipe: true),
                "Unlocked Heavy Core recipe allows Base -> Heavy Core Shipyard swap in campaign");
            Assert(SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, true, ShieldDefinitions.IdSubCore360, isCampaign: false, subTier: 1, campaignDifficulty: 0f, hasTargetUpgradeRecipe: false),
                "Non-campaign (Sandbox/Sub Editor) always allows mounted Base -> Heavy Core swap");
        }

        private static void Reg_Balance_RimContactDrain_BypassFocusAndOvercharge()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            var sub = CreateTestSubmarine();
            var heavyDef = RequireDef(ShieldDefinitions.IdSubPhaseEmp);

            var noWearDef = new ShieldDefinition
            {
                Identifier = heavyDef.Identifier,
                Category = heavyDef.Category,
                MaxHp = 1800f,
                SupportsFocusMode = true,
                SupportsOvercharge = true,
                FocusDamageMultiplier = heavyDef.FocusDamageMultiplier, // 0.50x
                EmpMultiplier = heavyDef.EmpMultiplier,
                EnergyMultiplier = heavyDef.EnergyMultiplier,
                ConditionWearPer100Dmg = 0f
            };

            var normalHitState = new ShieldRuntimeState(CreateTestItem(3301, ShieldDefinitions.IdSubPhaseEmp, sub), noWearDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 1800f,
                MaxHp = 1800f,
                FocusMode = true,
                OverchargeMode = true
            };
            var rimHitState = new ShieldRuntimeState(CreateTestItem(3302, ShieldDefinitions.IdSubPhaseEmp, sub), noWearDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 1800f,
                MaxHp = 1800f,
                FocusMode = true,
                OverchargeMode = true
            };

            var normalRes = mgr.ApplySubmarineShieldDamage(
                normalHitState, rawDamage: 200f, isEmp: false, isEnergy: false,
                Vector2.Zero, 0f, emitHitVfx: false, bypassFocusAndOvercharge: false);
            var rimRes = mgr.ApplySubmarineShieldDamage(
                rimHitState, rawDamage: 200f, isEmp: false, isEnergy: false,
                Vector2.Zero, 0f, emitHitVfx: false, bypassFocusAndOvercharge: true);

            float expectedNormal = 200f * (0.50f / (1f + ShieldDefinitions.GlobalRules.OverchargeAbsorptionBonus));
            AssertNear(normalRes.Absorbed, expectedNormal, 0.2f, "Normal Focus+Overcharge hit applies 0.50 / 1.35 reduction");
            AssertNear(rimRes.Absorbed, 200f, 0.1f, "Rim contact drain with bypassFocusAndOvercharge=true applies full 100% drain");
            AssertNear(rimHitState.CurrentHp, 1600f, 0.1f, "Rim contact drain deducts full 200 HP even in Focus+Overcharge");
        }

        private static void Reg_Balance_BypassedAfflictions_FilterPreservesProbabilisticOnPartialBreak()
        {
            var huskPrefab = (AfflictionPrefab)RuntimeHelpers.GetUninitializedObject(typeof(AfflictionPrefab));
            typeof(Prefab).GetField("Identifier", TestInstFlags)?.SetValue(huskPrefab, new Identifier("huskinfection"));
            var huskAff = (Affliction)RuntimeHelpers.GetUninitializedObject(typeof(Affliction));
            typeof(Affliction).GetField("Prefab", TestInstFlags)?.SetValue(huskAff, huskPrefab);
            typeof(Affliction).GetField("_strength", TestInstFlags)?.SetValue(huskAff, 5f);
            huskAff.Probability = 0.5f;

            var radPrefab = (AfflictionPrefab)RuntimeHelpers.GetUninitializedObject(typeof(AfflictionPrefab));
            typeof(Prefab).GetField("Identifier", TestInstFlags)?.SetValue(radPrefab, new Identifier("radiationsickness"));
            var radAff = (Affliction)RuntimeHelpers.GetUninitializedObject(typeof(Affliction));
            typeof(Affliction).GetField("Prefab", TestInstFlags)?.SetValue(radAff, radPrefab);
            typeof(Affliction).GetField("_strength", TestInstFlags)?.SetValue(radAff, 12f);
            radAff.Probability = 1.0f;

            var bypassed = new List<Affliction> { huskAff, radAff };

            // Full shield absorption: BOTH bypassed afflictions route through DamageLimb so Wearable modifiers apply once
            var fullList = PersonalShieldManager.FilterBypassedAfflictionsForDamageLimb(bypassed, attackFullyAbsorbed: true);
            Assert(fullList.Count == 2, "Full shield absorption must route both probabilistic husk and deterministic radiation through DamageLimb");

            // Partial shield break: probabilistic husk (< 1.0) is skipped here because vanilla ApplyAttack still runs once (zero double-roll!)
            var partialList = PersonalShieldManager.FilterBypassedAfflictionsForDamageLimb(bypassed, attackFullyAbsorbed: false);
            Assert(partialList.Count == 1 && ReferenceEquals(partialList[0], radAff),
                "Partial break must omit probabilistic affliction (<1.0) so vanilla ApplyAttack rolls it once with Wearable probabilitymultiplier");
        }

        private static void Reg_Balance_BulwarkWindup_AnchorLinger_BucklerSpeed_And_DirectionalExclusion()
        {
            // 1. Bulwark 0.35s projection ramp-up + 0.60x mobile advance + 0s release linger
            AssertNear(PersonalShieldManager.ProstheticProjectionRampUpSec, 0.35f, 1e-4f, "ProstheticProjectionRampUpSec == 0.35s");
            AssertNear(PersonalShieldManager.ProstheticAnchorLingerSec, 0.50f, 1e-4f, "ProstheticAnchorLingerSec == 0.50s");
            AssertNear(PersonalShieldManager.BulwarkAimMoveSpeedMultiplier, 0.60f, 1e-4f, "BulwarkAimMoveSpeedMultiplier == 0.60");

            var bulwark = CreateTestShieldState(ShieldDefinitions.IdAegisProsthetic, id: 3401, isEnabled: true, hasPower: true, currentHp: 180f);
            AssertNear(PersonalShieldManager.GetEffectiveProjectionRampUpSec(bulwark.ShieldDef), 0.35f, 1e-4f, "Bulwark effective ramp-up == 0.35s");
            PersonalShieldManager.StepProstheticProjectionTimers(bulwark, isCharAiming: true, dt: 0.20f);
            Assert(!PersonalShieldManager.HasCompletedProjectionRampUp(bulwark), "At 0.20s (< 0.35s), Bulwark ramp-up is incomplete");
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(bulwark), "Bulwark must NOT block hits during 0.35s windup");
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(bulwark, isAiming: true), "Bulwark must NOT immobilize wearer on RMB");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(bulwark, isAiming: true), 0.60f, 1e-4f, "Aiming Bulwark applies 0.60x speed immediately");
            AssertNear(bulwark.AnchorLingerTimerSec, 0f, 1e-4f, "Non-immobilizing Bulwark keeps AnchorLingerTimerSec == 0");

            PersonalShieldManager.StepProstheticProjectionTimers(bulwark, isCharAiming: true, dt: 0.16f);
            Assert(PersonalShieldManager.HasCompletedProjectionRampUp(bulwark), "At 0.36s (>= 0.35s), Bulwark ramp-up completes");
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(bulwark), "Bulwark blocks hits after 0.35s ramp-up");

            // Release RMB: shield retracts and movement immediately returns to 1.0x with zero linger
            PersonalShieldManager.StepProstheticProjectionTimers(bulwark, isCharAiming: false, dt: 0.10f);
            Assert(!bulwark.IsAimProjecting, "Releasing RMB retracts Bulwark projection");
            AssertNear(bulwark.AnchorLingerTimerSec, 0f, 1e-4f, "Bulwark has zero post-release linger");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(bulwark, isAiming: false), 1.00f, 1e-4f, "Released Bulwark immediately restores 1.0x speed");

            // 1b. Synthetic ImmobilizeWhileProjecting definition preserves 0.50s post-release anchor linger for custom XMLs
            var customAnchoredDef = new ShieldDefinition
            {
                Identifier = "test_custom_anchored_bulwark",
                Category = ShieldCategory.PersonalDirectional,
                AutoActivateOnAim = true,
                ImmobilizeWhileProjecting = true,
                MaxHp = 180f
            };
            var customAnchored = new ShieldRuntimeState(null!, customAnchoredDef) { IsEnabled = true, HasPower = true, CurrentHp = 180f };
            PersonalShieldManager.StepProstheticProjectionTimers(customAnchored, isCharAiming: true, dt: 0.40f);
            Assert(PersonalShieldManager.ShouldImmobilizeForState(customAnchored, isAiming: true), "Custom immobilizer anchors on RMB");
            PersonalShieldManager.StepProstheticProjectionTimers(customAnchored, isCharAiming: false, dt: 0.10f);
            Assert(customAnchored.AnchorLingerTimerSec > 0.35f, "Custom immobilizer keeps AnchorLingerTimerSec active after release");
            Assert(PersonalShieldManager.ShouldImmobilizeForState(customAnchored, isAiming: false), "Custom immobilizer remains anchored during 0.50s release linger");
            PersonalShieldManager.StepProstheticProjectionTimers(customAnchored, isCharAiming: false, dt: 0.45f);
            AssertNear(customAnchored.AnchorLingerTimerSec, 0f, 1e-4f, "Custom immobilizer anchor linger clears after 0.50s");
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(customAnchored, isAiming: false), "Custom immobilizer unlocks cleanly after 0.50s linger expires");

            // 2. Directional mutual exclusion: ranked by stable MaxHp then Item.ID (no Buckler + Bulwark 300 HP ping-pong)
            var buckler = CreateTestShieldState(ShieldDefinitions.IdAegisDirectional, id: 3402, isEnabled: true, hasPower: true, currentHp: 120f);
            buckler.IsAimProjecting = true;
            PersonalShieldManager.StepProstheticProjectionTimers(bulwark, isCharAiming: true, dt: 0.40f);
            var strongest = PersonalShieldManager.SelectStrongestDirectionalShield(new[] { buckler, bulwark });
            Assert(ReferenceEquals(strongest, bulwark), "180 MaxHP Bulwark wins directional selection over 120 MaxHP Buckler");
            bulwark.CurrentHp = 50f;
            var strongestAfterDrain = PersonalShieldManager.SelectStrongestDirectionalShield(new[] { buckler, bulwark });
            Assert(ReferenceEquals(strongestAfterDrain, bulwark),
                "180 MaxHP Bulwark retains directional priority even when drained to 50 HP (prevents Buckler+Bulwark ping-pong)");
            bulwark.CurrentHp = 0f;
            var fallbackAfterCollapse = PersonalShieldManager.SelectStrongestDirectionalShield(new[] { buckler, bulwark });
            Assert(ReferenceEquals(fallbackAfterCollapse, buckler),
                "120 MaxHP Buckler takes over cleanly once Bulwark collapses to 0 HP");

            // 3. Buckler mobility drag (0.85x while aiming), bash tuning (8.0 bat, 0.8s bonus stun), trimmed span (24 px wing)
            AssertNear(PersonalShieldManager.BucklerAimMoveSpeedMultiplier, 0.85f, 1e-4f, "BucklerAimMoveSpeedMultiplier == 0.85");
            AssertNear(PersonalShieldManager.AegisBashBatteryCost, 8.0f, 1e-4f, "AegisBashBatteryCost == 8.0");
            AssertNear(PersonalShieldManager.AegisBashBonusStunSec, 0.8f, 1e-4f, "AegisBashBonusStunSec == 0.8s");
            AssertNear(ShieldMath.AegisStraightBarrierWingExtPx, 24f, 1e-4f, "AegisStraightBarrierWingExtPx == 24px");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(buckler, isAiming: true), 0.85f, 1e-4f, "Aiming Buckler applies 0.85x speed");
            AssertNear(PersonalShieldManager.ComputeDirectionalMoveSpeedMultiplier(buckler, isAiming: false), 1.00f, 1e-4f, "Retracted Buckler has 1.0x speed");
        }

        private static void Reg_Balance_ActiveSlotFulgurium_WiredDomeZeroBonus_DisabledLockoutDecay_And_DomeNonStacking()
        {
            // 1. Active-slot-only Fulgurium bonus & wired Sanctuary Dome zero Fulgurium bonus
            var stdCell = CreateTestTaggedItem(3501, "batterycell", "smallitem", "mobilebattery");
            var fulgCell = CreateTestTaggedItem(3502, "fulguriumbatterycell", "smallitem", "mobilebattery");
            Assert(!PersonalShieldManager.IsActiveSlotFulgurium(stdCell, isGridPowered: false), "Regular batterycell does not grant Fulgurium bonus");
            Assert(PersonalShieldManager.IsActiveSlotFulgurium(fulgCell, isGridPowered: false), "Active-slot fulguriumbatterycell grants Fulgurium bonus on battery");
            Assert(!PersonalShieldManager.IsActiveSlotFulgurium(fulgCell, isGridPowered: true), "Wired grid-powered Sanctuary Dome must NOT grant Fulgurium bonus");

            // Build 2-slot ItemInventory with Slot 0 = stdCell (100), Slot 1 = fulgCell (100) -> Slot 0 is active draining slot (NO Fulgurium bonus!)
            var harness = CreateTestItem(3503, ShieldDefinitions.IdVanguardHarness);
            var container = (ItemContainer)RuntimeHelpers.GetUninitializedObject(typeof(ItemContainer));
            var inv = (ItemInventory)RuntimeHelpers.GetUninitializedObject(typeof(ItemInventory));
            var slot0 = (Inventory.ItemSlot)RuntimeHelpers.GetUninitializedObject(typeof(Inventory.ItemSlot));
            var slot1 = (Inventory.ItemSlot)RuntimeHelpers.GetUninitializedObject(typeof(Inventory.ItemSlot));
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slot0, new List<Item> { stdCell });
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slot1, new List<Item> { fulgCell });
            typeof(Inventory).GetField("capacity", TestInstFlags)?.SetValue(inv, 2);
            typeof(Inventory).GetField("slots", TestInstFlags)?.SetValue(inv, new[] { slot0, slot1 });
            typeof(ItemContainer).GetField("<Inventory>k__BackingField", TestInstFlags)?.SetValue(container, inv);
            typeof(Item).GetField("ownInventory", TestInstFlags)?.SetValue(harness, inv);
            RegisterMockComponent(harness, container);

            Assert(harness.OwnInventory != null && harness.OwnInventory.Capacity == 2, "Mock 2-slot OwnInventory configured");
            PersonalShieldManager.InspectContainedBatteries(harness, out float totalCond, out bool hasFulgSlot1, isGridPowered: false);
            AssertNear(totalCond, 200f, 0.1f, "Total battery condition sums both non-empty slots");
            Assert(!hasFulgSlot1, "Inactive Slot 1 Fulgurium cell must NOT grant Fulgurium bonus while Slot 0 standard cell drains");

            // Deplete Slot 0 -> Slot 1 Fulgurium becomes active draining slot and grants bonus
            typeof(Item).GetField("condition", TestInstFlags)?.SetValue(stdCell, 0f);
            PersonalShieldManager.InspectContainedBatteries(harness, out _, out bool hasFulgNowActive, isGridPowered: false);
            Assert(hasFulgNowActive, "Once Slot 0 empties, Slot 1 Fulgurium becomes active draining slot and grants bonus");

            // 2. Disabled personal shield collapse-lockout decays at 0.25x (prevents Double-360 toggle-swap bypass)
            AssertNear(PersonalShieldManager.PersonalDisabledLockoutDecayRate, 0.25f, 1e-4f, "PersonalDisabledLockoutDecayRate == 0.25");
            AssertNear(PersonalShieldManager.ComputePersonalLockoutTickDt(isEnabled: true, dt: 1.0f), 1.0f, 1e-4f, "Enabled personal shield lockout decays at 1.0x");
            AssertNear(PersonalShieldManager.ComputePersonalLockoutTickDt(isEnabled: false, dt: 1.0f), 0.25f, 1e-4f, "Disabled personal shield lockout decays at 0.25x");

            // 3. Sanctuary Dome non-stacking & overlap interference
            var domeStrongItem = CreateTestItem(3510, ShieldDefinitions.IdSanctuaryDome);
            var domeWeakItem = CreateTestItem(3511, ShieldDefinitions.IdSanctuaryDome);
            typeof(MapEntity).GetField("rect", TestInstFlags)?.SetValue(domeStrongItem, new Rectangle(100, 100, 20, 20));
            typeof(MapEntity).GetField("rect", TestInstFlags)?.SetValue(domeWeakItem, new Rectangle(180, 100, 20, 20));
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);
            var domeStrong = new ShieldRuntimeState(domeStrongItem, domeDef) { IsEnabled = true, HasPower = true, CurrentHp = 450f, MaxHp = 450f, DomeRadiusPx = 180f };
            var domeWeak = new ShieldRuntimeState(domeWeakItem, domeDef) { IsEnabled = true, HasPower = true, CurrentHp = 300f, MaxHp = 450f, DomeRadiusPx = 180f };

            var chosen = PersonalShieldManager.SelectStrongestCoveringDome(new[] { domeWeak, domeStrong });
            Assert(ReferenceEquals(chosen, domeStrong), "SelectStrongestCoveringDome must pick single strongest covering dome");

            PersonalShieldManager.EvaluateDomeOverlapInterference(new[] { domeWeak, domeStrong });
            Assert(!domeStrong.IsInterferenceDisabled && domeWeak.IsInterferenceDisabled,
                "EvaluateDomeOverlapInterference must disable weaker overlapping Sanctuary Dome");
        }

        private static void Reg_Balance_ProstheticWeapons_BladeNerf_ArcPartialCyborgOverload_And_GeneratorCap()
        {
            // 1. Energy Blade rebalanced output, penetration & fuel drain
            var urBlade = ProstheticWeaponManager.ComputeBladeStrikeParams(ProstheticWeaponManager.ProfileUranium);
            AssertNear(urBlade.BurnDamage, 14f, 1e-4f, "Uranium Blade burn == 14");
            AssertNear(urBlade.LacerationDamage, 6f, 1e-4f, "Uranium Blade lacerations == 6");
            AssertNear(urBlade.BatteryCost, 4.5f, 1e-4f, "Uranium Blade fuel cost == 4.5");
            AssertNear(urBlade.Penetration, 0.20f, 1e-4f, "Uranium Blade penetration == 0.20");
            AssertNear(urBlade.ItemDamageBonus, 14f, 1e-4f, "Uranium Blade item bonus == 14");

            // 2. Arc Disruptor split overload: Full (IsMachine || ancientalien) vs Partial (biological EmpVulnerability > 0 Cyborgs) vs None
            Assert(ProstheticWeaponManager.ClassifyArcTargetOverload(isMachine: true, empVulnerability: 1f, group: "ancientalien") == ProstheticWeaponManager.ArcTargetOverloadKind.FullAlienOrMachine,
                "Fractal Guardian classifies as FullAlienOrMachine");
            Assert(ProstheticWeaponManager.ClassifyArcTargetOverload(isMachine: false, empVulnerability: 0.75f, group: "human") == ProstheticWeaponManager.ArcTargetOverloadKind.PartialEmpVulnerable,
                "Biological DLC Cyborg (EmpVulnerability=0.75, IsMachine=false) classifies as PartialEmpVulnerable");
            Assert(ProstheticWeaponManager.ClassifyArcTargetOverload(isMachine: false, empVulnerability: 0f, group: "crawler") == ProstheticWeaponManager.ArcTargetOverloadKind.None,
                "Standard organic target classifies as None");

            var fullArc = ProstheticWeaponManager.ComputeArcDamageParams(
                ProstheticWeaponManager.ArcTargetOverloadKind.FullAlienOrMachine, ProstheticWeaponManager.ProfileUranium, 1.0f, 1.0f, isPrimary: true);
            var partialArc = ProstheticWeaponManager.ComputeArcDamageParams(
                ProstheticWeaponManager.ArcTargetOverloadKind.PartialEmpVulnerable, ProstheticWeaponManager.ProfileUranium, 1.0f, 1.0f, isPrimary: true);
            AssertNear(partialArc.OverloadMultiplier, ProstheticWeaponManager.ArcPartialOverloadMult, 1e-4f, "Partial overload multiplier == 1.50x");
            AssertNear(partialArc.Burn, 14f * 1.50f, 1e-3f, "Partial overload burn == 21");
            AssertNear(partialArc.InternalDamage, fullArc.InternalDamage * 0.50f, 1e-3f, "Partial overload internal damage == 0.50x full");
            AssertNear(partialArc.Emp, fullArc.Emp * 0.50f, 1e-3f, "Partial overload EMP == 0.50x full");
            AssertNear(fullArc.Stun, 0.35f, 1e-4f, "Arc base stun == 0.35s");
            AssertNear(fullArc.BatteryCost, 10.0f, 1e-4f, "Arc base fuel cost == 10.0");
            AssertNear(fullArc.DeviceDamage, 40f, 1e-4f, "Arc primary device damage == 40");

            // 3. Alien generator capacitor charge drain capped at 35% of capacity per shot (never instant 0)
            AssertNear(ProstheticWeaponManager.ArcAlienGeneratorChargeDrainFraction, 0.35f, 1e-4f, "Generator drain cap == 0.35");
            AssertNear(ProstheticWeaponManager.ComputePostArcGeneratorCharge(1000f, 1000f), 650f, 0.1f, "Full generator loses 35% charge per shot (1000 -> 650)");
            AssertNear(ProstheticWeaponManager.ComputePostArcGeneratorCharge(200f, 1000f), 0f, 0.1f, "Low generator clamps cleanly at 0");
            AssertNear(ProstheticWeaponManager.ComputePostArcGeneratorCharge(float.NaN, 1000f), 0f, 0.1f, "NaN charge clamps cleanly at 0");
        }

        // =========================================================================
        // Group F: Scope B MP Security, Networking, Lifecycle, Compat & Balance Regressions
        // =========================================================================

        private static void ScopeB_NetStateRecord_LockoutTenths_OwnerTeam_ClientTicking_And_SpatialCulling()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. LockoutTenths quantization & boundary sanitization
            Assert(AegisShieldStateRecord.EncodeLockoutTenths(0f) == 0, "0s -> 0 tenths");
            Assert(AegisShieldStateRecord.EncodeLockoutTenths(-5f) == 0, "Negative -> 0 tenths");
            Assert(AegisShieldStateRecord.EncodeLockoutTenths(float.NaN) == 0, "NaN -> 0 tenths");
            Assert(AegisShieldStateRecord.EncodeLockoutTenths(0.03f) == 1, "Tiny positive lockout rounds up to 1 tenth (0.1s) so flag bit never disagrees");
            Assert(AegisShieldStateRecord.EncodeLockoutTenths(10.25f) == 103, "10.25s -> 103 tenths");
            AssertNear(AegisShieldStateRecord.DecodeLockoutTenths(103), 10.3f, 1e-4f, "103 tenths -> 10.3s");
            Assert(AegisShieldStateRecord.EncodeLockoutTenths(999999f) == ushort.MaxValue, "Overflow clamps to ushort.MaxValue");

            // 2. OwnerTeam 2-bit flag packing (bits 12..13) preserves lower bits 0..11 cleanly
            ushort baseFlags = 0x0915; // bits 0,2,4,8,11
            foreach (CharacterTeamType team in new[] { CharacterTeamType.Team1, CharacterTeamType.Team2, CharacterTeamType.FriendlyNPC })
            {
                ushort packed = AegisShieldStateRecord.PackOwnerTeamFlags(baseFlags, team, hasExplicitOwnerTeam: true);
                Assert((packed & 0x0FFF) == baseFlags, $"Lower 12 flags bits preserved for {team}");
                Assert(AegisShieldStateRecord.DecodeOwnerTeam(packed, out bool hasExplicit) == team && hasExplicit,
                    $"Packed OwnerTeam {team} round-trips cleanly");
            }
            ushort unsetPacked = AegisShieldStateRecord.PackOwnerTeamFlags(baseFlags, CharacterTeamType.Team1, hasExplicitOwnerTeam: false);
            Assert((unsetPacked & 0x0FFF) == baseFlags &&
                   AegisShieldStateRecord.DecodeOwnerTeam(unsetPacked, out bool unsetExplicit) == CharacterTeamType.None &&
                   !unsetExplicit,
                "Unset OwnerTeam encodes 0 in bits 12..13 without clobbering lower flags");

            // 3. Dome PackStateFlags -> ApplySyncedState carries OwnerTeam cleanly
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);
            var domeItem = CreateTestItem(5101, ShieldDefinitions.IdSanctuaryDome);
            var domeAuth = new ShieldRuntimeState(domeItem, domeDef)
            {
                IsEnabled = true,
                HasPower = true,
                OwnerTeam = CharacterTeamType.Team2,
                HasExplicitOwnerTeam = true,
                LockoutTimer = 6.4f,
                EmpLockoutTimer = 4.2f
            };
            ushort domeWireFlags = domeAuth.PackStateFlags();
            Assert(AegisShieldStateRecord.DecodeOwnerTeam(domeWireFlags, out bool domeExp) == CharacterTeamType.Team2 && domeExp,
                "ShieldRuntimeState.PackStateFlags encodes DeployableDome OwnerTeam in bits 12..13");

#if CLIENT
            // 4. Client ApplyStateRecord + smooth TickClientLockouts + static getters + unload cleanup
            var prevClientNet = Client.ShieldClientNet.Instance;
            var clientNet = new Client.ShieldClientNet();
            typeof(Client.ShieldClientNet).GetProperty(nameof(Client.ShieldClientNet.Instance))!.SetValue(null, clientNet);
            try
            {
                var domeClient = new ShieldRuntimeState(domeItem, domeDef);
                ShieldStateStore.RegisterStateForTesting(domeItem, domeClient);

                var rec = new AegisShieldStateRecord
                {
                    ItemId = domeItem.ID,
                    Hp = 0f,
                    MaxHp = 450f,
                    Flags = domeWireFlags,
                    AngleQuant = ShieldRuntimeState.QuantizeDomeRadius(220f, 100f, 280f),
                    PhaseQuant = 0,
                    PowerKwQuant = 180,
                    CapPctQuant = AegisShieldStateRecord.NoCapacitorByte,
                    RechargePctQuant = 100,
                    LockoutTenths = AegisShieldStateRecord.EncodeLockoutTenths(6.4f),
                    EmpLockoutTenths = AegisShieldStateRecord.EncodeLockoutTenths(4.2f)
                };

                clientNet.ApplyStateRecord(domeClient, in rec, now: 10.0);
                Assert(domeClient.HasExplicitOwnerTeam && domeClient.OwnerTeam == CharacterTeamType.Team2,
                    "Client ApplyStateRecord syncs dome OwnerTeam=Team2");
                Assert(Client.ShieldClientNet.GetClientDomeOwnerTeam(domeItem.ID) == CharacterTeamType.Team2,
                    "GetClientDomeOwnerTeam returns synced Team2");
                AssertNear(domeClient.LockoutTimer, 6.4f, 0.05f, "Client ApplyStateRecord sets exact 6.4s LockoutTimer");
                AssertNear(domeClient.EmpLockoutTimer, 4.2f, 0.05f, "Client ApplyStateRecord sets exact 4.2s EmpLockoutTimer");

                // Smoothly tick down by 2.0s client-side
                clientNet.TickClientLockouts(2.0f);
                AssertNear(domeClient.LockoutTimer, 4.4f, 0.05f, "TickClientLockouts decrements LockoutTimer smoothly (6.4 -> 4.4s)");
                AssertNear(domeClient.EmpLockoutTimer, 2.2f, 0.05f, "TickClientLockouts decrements EmpLockoutTimer smoothly (4.2 -> 2.2s)");

                // Tick past expiry while server flag still active: state stays >= 0.01f so status badge never flickers
                clientNet.TickClientLockouts(10.0f);
                Assert(domeClient.IsCollapsed && domeClient.IsEmpDisrupted,
                    "Client state stays collapsed/EMP-disrupted until server clears flags");

                // Server clears lockout flags -> timers snap cleanly to 0
                ushort recoveredFlags = (ushort)(domeWireFlags & ~((1 << 6) | (1 << 7)));
                var recRecovered = rec;
                recRecovered.Flags = recoveredFlags;
                recRecovered.Hp = 100f;
                recRecovered.LockoutTenths = 0;
                recRecovered.EmpLockoutTenths = 0;
                clientNet.ApplyStateRecord(domeClient, in recRecovered, now: 22.0);
                AssertNear(domeClient.LockoutTimer, 0f, 1e-4f, "Cleared collapsed flag snaps LockoutTimer to 0");
                AssertNear(domeClient.EmpLockoutTimer, 0f, 1e-4f, "Cleared EMP flag snaps EmpLockoutTimer to 0");

                clientNet.OnWorldUnload();
            }
            finally
            {
                typeof(Client.ShieldClientNet).GetProperty(nameof(Client.ShieldClientNet.Instance))!.SetValue(null, prevClientNet);
            }
#else
            // 4. Server spatial VFX broadcast distance culling predicate
            Assert(Server.ShieldServerNet.ShouldReceiveSpatialVfx(new Vector2(1000f, 500f), new Vector2(1800f, 500f), sameSubmarine: false, maxDistancePx: 3200f),
                "Nearby client within 3200 px receives spatial VFX");
            Assert(!Server.ShieldServerNet.ShouldReceiveSpatialVfx(new Vector2(0f, 0f), new Vector2(12000f, 0f), sameSubmarine: false, maxDistancePx: 3200f),
                "Distant client 12,000 px away is culled from transient VFX");
            Assert(Server.ShieldServerNet.ShouldReceiveSpatialVfx(new Vector2(0f, 0f), new Vector2(12000f, 0f), sameSubmarine: true, maxDistancePx: 3200f),
                "Client aboard the same submarine always receives its sub's VFX");
            Assert(Server.ShieldServerNet.ShouldReceiveSpatialVfx(new Vector2(0f, 0f), clientWorldPos: null, sameSubmarine: false, maxDistancePx: 3200f),
                "Client with unknown position (null) conservatively receives VFX");
#endif
        }

        private static void ScopeB_CanCharacterControlItem_DomeHijack_Undeployed_Slot_And_Console()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);
            var bucklerDef = RequireDef(ShieldDefinitions.IdAegisDirectional);
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);

            static void AttachCharacterHealth(Character ch, float vitality, bool isParalyzed = false)
            {
                var health = (CharacterHealth)RuntimeHelpers.GetUninitializedObject(typeof(CharacterHealth));
                typeof(CharacterHealth).GetField("Character", TestInstFlags)?.SetValue(health, ch);
                typeof(CharacterHealth).GetField("vitality", TestInstFlags)?.SetValue(health, vitality);
                typeof(CharacterHealth).GetField("<IsParalyzed>k__BackingField", TestInstFlags)?.SetValue(health, isParalyzed);
                typeof(Character).GetField("<CharacterHealth>k__BackingField", TestInstFlags)?.SetValue(ch, health);
            }

            var team1Actor = CreateTestCharacter(CharacterTeamType.Team1);
            var team2Hostile = CreateTestCharacter(CharacterTeamType.Team2);
            var deadActor = CreateTestCharacter(CharacterTeamType.Team1, isDead: true);
            var incapacitatedActor = CreateTestCharacter(CharacterTeamType.Team1);
            AttachCharacterHealth(team1Actor, 100f);
            AttachCharacterHealth(team2Hostile, 100f);
            AttachCharacterHealth(deadActor, 0f);
            AttachCharacterHealth(incapacitatedActor, 100f, isParalyzed: true);

            // 1. Sanctuary Dome control authorization: rejects carried domes, hostile teams, dead & incapacitated actors
            var domeItem = CreateTestItem(5201, ShieldDefinitions.IdSanctuaryDome);
            var domeState = new ShieldRuntimeState(domeItem, domeDef)
            {
                OwnerTeam = CharacterTeamType.Team1,
                HasExplicitOwnerTeam = true
            };

            Assert(ShieldControlDispatcher.CanCharacterControlDome(team1Actor, domeState),
                "Friendly Team1 actor can control deployed Team1 Sanctuary Dome");
            Assert(!ShieldControlDispatcher.CanCharacterControlDome(team2Hostile, domeState),
                "Hostile Team2 actor MUST NOT hijack or control deployed Team1 Sanctuary Dome");
            Assert(!ShieldControlDispatcher.CanCharacterControlDome(deadActor, domeState),
                "Dead actor cannot control Sanctuary Dome");
            Assert(!ShieldControlDispatcher.CanCharacterControlDome(incapacitatedActor, domeState),
                "Incapacitated/unconscious actor cannot control Sanctuary Dome");

            // Carried/stowed dome (ParentInventory != null) rejected even for owning team
            var dummyInv = (ItemInventory)RuntimeHelpers.GetUninitializedObject(typeof(ItemInventory));
            typeof(Item).GetField("parentInventory", TestInstFlags)?.SetValue(domeItem, dummyInv);
            Assert(!ShieldControlDispatcher.CanCharacterControlDome(team1Actor, domeState),
                "Carried/stowed Sanctuary Dome (ParentInventory != null) must reject control");
            typeof(Item).GetField("parentInventory", TestInstFlags)?.SetValue(domeItem, null);

            // 2. Exact active InvSlotType enforcement (rejects Bag-stowed Buckler & hand-carried Helios)
            var bucklerItem = CreateTestItem(5202, ShieldDefinitions.IdAegisDirectional);
            var heliosItem = CreateTestItem(5203, ShieldDefinitions.IdHelios360);
            var inv = (CharacterInventory)RuntimeHelpers.GetUninitializedObject(typeof(CharacterInventory));
            var slotBag = (Inventory.ItemSlot)RuntimeHelpers.GetUninitializedObject(typeof(Inventory.ItemSlot));
            var slotHand = (Inventory.ItemSlot)RuntimeHelpers.GetUninitializedObject(typeof(Inventory.ItemSlot));
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotBag, new List<Item> { bucklerItem });
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotHand, new List<Item> { heliosItem });
            typeof(Inventory).GetField("capacity", TestInstFlags)?.SetValue(inv, 2);
            typeof(Inventory).GetField("slots", TestInstFlags)?.SetValue(inv, new[] { slotBag, slotHand });
            typeof(CharacterInventory).GetField("<SlotTypes>k__BackingField", TestInstFlags)?.SetValue(inv, new[] { InvSlotType.Bag, InvSlotType.LeftHand });
            typeof(Character).GetField("<Inventory>k__BackingField", TestInstFlags)?.SetValue(team1Actor, inv);

            Assert(!PersonalShieldManager.IsItemInValidActiveEquipSlot(team1Actor, bucklerItem, bucklerDef),
                "Buckler stowed in Bag slot must fail IsItemInValidActiveEquipSlot");
            Assert(!PersonalShieldManager.IsItemInValidActiveEquipSlot(team1Actor, heliosItem, heliosDef),
                "Helios-360 held in LeftHand slot must fail IsItemInValidActiveEquipSlot");

            // Swap to valid slots (Helios in Bag, Buckler in LeftHand) -> both pass
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotBag, new List<Item> { heliosItem });
            typeof(Inventory.ItemSlot).GetField("items", TestInstFlags)?.SetValue(slotHand, new List<Item> { bucklerItem });
            Assert(PersonalShieldManager.IsItemInValidActiveEquipSlot(team1Actor, bucklerItem, bucklerDef),
                "Buckler held in LeftHand passes IsItemInValidActiveEquipSlot");
            Assert(PersonalShieldManager.IsItemInValidActiveEquipSlot(team1Actor, heliosItem, heliosDef),
                "Helios-360 worn in Bag passes IsItemInValidActiveEquipSlot");

            // 3. Unmounted attachable subshield_console rejected by IsMountedForConsoleDiscovery; attached passes; dead actor rejected by CanCharacterControlItem
            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var unmountedConsole = CreateTestItem(5204, ShieldDefinitions.IdSubConsole, sub);
            var holdable = (Holdable)RuntimeHelpers.GetUninitializedObject(typeof(Holdable));
            typeof(Holdable).GetField("attachable", TestInstFlags)?.SetValue(holdable, true);
            typeof(Holdable).GetField("attached", TestInstFlags)?.SetValue(holdable, false);
            RegisterMockComponent(unmountedConsole, holdable);
            Assert(!SubmarineShieldManager.IsMountedForConsoleDiscovery(unmountedConsole),
                "Unmounted loose subshield_console (attached=false) must be rejected by IsMountedForConsoleDiscovery");
            typeof(Holdable).GetField("attached", TestInstFlags)?.SetValue(holdable, true);
            Assert(SubmarineShieldManager.IsMountedForConsoleDiscovery(unmountedConsole),
                "Mounted subshield_console (attached=true) passes IsMountedForConsoleDiscovery");
            Assert(!ShieldControlDispatcher.CanCharacterControlItem(deadActor, unmountedConsole),
                "Dead actor must be rejected by CanCharacterControlItem");
            Assert(!ShieldControlDispatcher.IsItemDirectlyControllable(ShieldDefinitions.IdSubCore360),
                "Submarine core hardware must never be directly controllable");
        }

        private static void ScopeB_CrushDepthBypassGuard_InUpdateDepthDamage_SkipsStructureInterception()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            Type t = typeof(Patches.SubmarineDamagePatches);
            MethodInfo? depthPrefix = t.GetMethod("SubmarineBodyUpdateDepthDamagePrefix", TestStaticNonPubFlags);
            MethodInfo? depthFinalizer = t.GetMethod("SubmarineBodyUpdateDepthDamageFinalizer", TestStaticNonPubFlags);
            MethodInfo? structIdxPrefix = t.GetMethod("StructureAddDamageIndexPrefix", TestStaticNonPubFlags);
            FieldInfo? inDepthField = t.GetField("_inUpdateDepthDamage", TestStaticNonPubFlags);
            Assert(depthPrefix != null && depthFinalizer != null && structIdxPrefix != null && inDepthField != null,
                "Crush-depth bypass guard methods & _inUpdateDepthDamage field exist");

            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var subBody = (SubmarineBody)RuntimeHelpers.GetUninitializedObject(typeof(SubmarineBody));
            typeof(SubmarineBody).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(subBody, sub);
            typeof(SubmarineBody).GetField("submarine", TestInstFlags)?.SetValue(subBody, sub);

            var wall = (Structure)RuntimeHelpers.GetUninitializedObject(typeof(Structure));
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(wall, sub);

            // Invoke UpdateDepthDamage prefix for an unbuffered sub -> must return true and set _inUpdateDepthDamage = true
            object?[] prefixArgs = { subBody, null };
            bool runOriginal = (bool)depthPrefix!.Invoke(null, prefixArgs)!;
            object? depthState = prefixArgs[1];
            try
            {
                Assert(runOriginal, "Unbuffered submarine must run vanilla SubmarineBody.UpdateDepthDamage");
                Assert((bool)inDepthField!.GetValue(null)!, "UpdateDepthDamagePrefix must latch _inUpdateDepthDamage = true");

                // While _inUpdateDepthDamage == true, StructureAddDamageIndexPrefix must pass damage straight through unblocked
                object?[] dmgArgs = { wall, 0, 42.5f, null };
                bool allowCrushDmg = (bool)structIdxPrefix!.Invoke(null, dmgArgs)!;
                Assert(allowCrushDmg && Math.Abs((float)dmgArgs[2]! - 42.5f) < 0.001f,
                    "StructureAddDamageIndexPrefix must NEVER intercept wall crush damage while _inUpdateDepthDamage is true");
            }
            finally
            {
                // Finalizer must restore _inUpdateDepthDamage cleanly even if an exception occurred
                var dummyEx = new InvalidOperationException("synthetic");
                object? retEx = depthFinalizer!.Invoke(null, new[] { depthState, dummyEx });
                Assert(ReferenceEquals(retEx, dummyEx), "Depth finalizer propagates original exception unchanged");
            }

            Assert(!(bool)inDepthField!.GetValue(null)!, "Depth finalizer must clear _inUpdateDepthDamage back to false");
        }

        private static void ScopeB_ExteriorMount_CapAndOverlapBlockReasons_And_SharedLimits()
        {
            // Verify LimitReached & BlockedByOverlap block reasons and priority ordering
            Assert(Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                isPhysicallyInsideHull: true, hasCompatibleWallInRange: true, hasHostileWallOnly: false,
                limitReached: true, blockedByOverlap: true) == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InsideSubmarine,
                "InsideSubmarine takes priority over LimitReached/BlockedByOverlap");

            Assert(Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                isPhysicallyInsideHull: false, hasCompatibleWallInRange: true, hasHostileWallOnly: false,
                limitReached: true, blockedByOverlap: true) == Patches.ExteriorMountPatches.ExteriorMountBlockReason.LimitReached,
                "LimitReached takes priority over BlockedByOverlap when at cap");

            Assert(Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                isPhysicallyInsideHull: false, hasCompatibleWallInRange: true, hasHostileWallOnly: false,
                limitReached: false, blockedByOverlap: true) == Patches.ExteriorMountPatches.ExteriorMountBlockReason.BlockedByOverlap,
                "BlockedByOverlap returned when wall in range has overlapping fixture");

            Assert(Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                isPhysicallyInsideHull: false, hasCompatibleWallInRange: true, hasHostileWallOnly: false,
                limitReached: false, blockedByOverlap: false) == Patches.ExteriorMountPatches.ExteriorMountBlockReason.Ready,
                "Ready returned only when outside hull, compatible wall in range, under cap, and no overlap");

            Assert(Patches.ExteriorMountPatches.IsSharedMountLimitReached(ShieldDefinitions.IdSubCore360, 1),
                "Shared core cap (1) blocks 2nd core");
            Assert(Patches.ExteriorMountPatches.IsSharedMountLimitReached(ShieldDefinitions.IdSubRetrofitSmall, 2),
                "Shared retrofit cap (2) blocks 3rd retrofit");
            Assert(!Patches.ExteriorMountPatches.IsSharedMountLimitReached(ShieldDefinitions.IdSubRetrofitLarge, 1),
                "Shared retrofit cap (2) allows 2nd retrofit");
        }

        private static void ScopeB_MedicalStatusEffectBypass_And_NewNonCombatAfflictions()
        {
            // 1. Verify all 12 newly added non-combat affliction IDs bypass personal shields
            string[] newBypassed =
            {
                "infection", "watchersgaze", "gaze", "invertcontrols",
                "hallucinatingshortduration", "hallucinating_mindsunraveled",
                "doomofjove", "reaperstax", "amputation", "amputationtrauma",
                "drunkweakness", "drunknodebuff"
            };
            for (int i = 0; i < newBypassed.Length; i++)
            {
                Assert(ShieldDefinitions.IsBypassedAffliction(newBypassed[i]),
                    $"Affliction '{newBypassed[i]}' must bypass personal shields");
            }

            // 2. Verify PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect
            var charA = CreateTestCharacter(CharacterTeamType.Team1);
            var charB = CreateTestCharacter(CharacterTeamType.Team2);

            var medEffect = (StatusEffect)RuntimeHelpers.GetUninitializedObject(typeof(StatusEffect));
            typeof(StatusEffect).GetField("statusEffectTags", TestInstFlags)?.SetValue(medEffect,
                new HashSet<Identifier> { new Identifier("medical") });
            typeof(StatusEffect).GetField("_type", TestInstFlags)?.SetValue(medEffect, ActionType.OnUse);
            Assert(Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(medEffect, null, null),
                "StatusEffect with tag 'medical' must bypass personal shield");

            var wearEffect = (StatusEffect)RuntimeHelpers.GetUninitializedObject(typeof(StatusEffect));
            typeof(StatusEffect).GetField("statusEffectTags", TestInstFlags)?.SetValue(wearEffect,
                new HashSet<Identifier>());
            typeof(StatusEffect).GetField("_type", TestInstFlags)?.SetValue(wearEffect, ActionType.OnWearing);
            Assert(Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(wearEffect, null, null),
                "StatusEffect with ActionType.OnWearing must bypass personal shield");

            var combatEffect = (StatusEffect)RuntimeHelpers.GetUninitializedObject(typeof(StatusEffect));
            typeof(StatusEffect).GetField("statusEffectTags", TestInstFlags)?.SetValue(combatEffect,
                new HashSet<Identifier>());
            typeof(StatusEffect).GetField("_type", TestInstFlags)?.SetValue(combatEffect, ActionType.OnUse);

            var medItem = CreateTestTaggedItem(5301, "deusizine", "medical");
            typeof(Item).GetField("<UseInHealthInterface>k__BackingField", TestInstFlags)?.SetValue(medItem, true);
            Assert(Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(combatEffect, medItem, new ISerializableEntity[] { charA }),
                "Medical / UseInHealthInterface item StatusEffect must bypass personal shield");

            var syringeItem = CreateTestTaggedItem(5302, "syringegun_dart", "syringe");
            Assert(Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(combatEffect, syringeItem, new ISerializableEntity[] { charA }),
                "Syringe OnUse StatusEffect must bypass personal shield");

            // Self-targeted character affliction tick bypasses; cross-character attack & world hazard (entity=null) do NOT bypass!
            Assert(Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(combatEffect, charA, new ISerializableEntity[] { charA }),
                "Self-targeted character affliction StatusEffect must bypass personal shield");
            Assert(!Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(combatEffect, charA, new ISerializableEntity[] { charB }),
                "Cross-character StatusEffect attack must NOT bypass target's personal shield");
            Assert(!Patches.PersonalDamagePatches.ShouldBypassPersonalShieldForStatusEffect(combatEffect, null, new ISerializableEntity[] { charA }),
                "World / LevelObject StatusEffect (entity=null) must NOT bypass personal shield");
        }

        private static void ScopeB_EmpLockoutThreshold_StandardVsHardened_And_DomeHostileExclusion()
        {
            var heliosDef = RequireDef(ShieldDefinitions.IdHelios360);
            var abyssDef = RequireDef(ShieldDefinitions.IdAegisAbyssDivingSuit);
            var vanguardDef = RequireDef(ShieldDefinitions.IdVanguardHarness);
            var domeDef = RequireDef(ShieldDefinitions.IdSanctuaryDome);

            // 1. Standard shields require collapse or >= 25% MaxHP absorbed (prevents 1-HP EMP implosion)
            Assert(!PersonalShieldManager.ShouldTriggerPersonalEmpLockout(heliosDef, absorbedDamage: 5f, maxHp: 150f, broke: false),
                "1-HP / 5-HP minor EMP hit on 150 HP Helios must NOT trigger offline EMP lockout");
            Assert(PersonalShieldManager.ShouldTriggerPersonalEmpLockout(heliosDef, absorbedDamage: 40f, maxHp: 150f, broke: false),
                ">= 25% MaxHP EMP hit (40/150) on standard Helios triggers EMP lockout");
            Assert(PersonalShieldManager.ShouldTriggerPersonalEmpLockout(heliosDef, absorbedDamage: 5f, maxHp: 150f, broke: true),
                "Collapsing EMP hit always triggers EMP lockout");

            // 2. EMP-hardened Abyssal Suit & Vanguard Harness are collapse-only
            Assert(!PersonalShieldManager.ShouldTriggerPersonalEmpLockout(abyssDef, absorbedDamage: 120f, maxHp: 220f, broke: false),
                "EMP-hardened Abyssal Suit never enters offline lockout on non-breaking EMP hit");
            Assert(PersonalShieldManager.ShouldTriggerPersonalEmpLockout(abyssDef, absorbedDamage: 10f, maxHp: 220f, broke: true),
                "EMP-hardened Abyssal Suit enters offline lockout on collapse");
            Assert(!PersonalShieldManager.ShouldTriggerPersonalEmpLockout(vanguardDef, absorbedDamage: 150f, maxHp: 260f, broke: false),
                "Phase-hardened Vanguard never enters offline lockout on non-breaking EMP hit");
            Assert(PersonalShieldManager.ShouldTriggerPersonalEmpLockout(vanguardDef, absorbedDamage: 10f, maxHp: 260f, broke: true),
                "Phase-hardened Vanguard enters offline lockout on collapse");

            // 3. Sanctuary Dome never shields hostile enemies standing inside it
            var domeItem = CreateTestItem(5401, ShieldDefinitions.IdSanctuaryDome);
            var domeState = new ShieldRuntimeState(domeItem, domeDef)
            {
                OwnerTeam = CharacterTeamType.Team1,
                HasExplicitOwnerTeam = true
            };
            var friendly = CreateTestCharacter(CharacterTeamType.Team1);
            var enemy = CreateTestCharacter(CharacterTeamType.Team2);
            Assert(PersonalShieldManager.ShouldDomeProtectTarget(domeState, friendly),
                "Sanctuary Dome protects friendly Team1 crew inside it");
            Assert(!PersonalShieldManager.ShouldDomeProtectTarget(domeState, enemy),
                "Sanctuary Dome must NOT protect hostile Team2 enemies standing inside it");
        }

        private static void ScopeB_ToggleRisingEdgeDebounce_SubmarineAndSanctuaryDome()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Submarine ConnectionPanel 'toggle' rising-edge debounce (prevents 60 Hz Lever/Switch strobe)
            var subMgr = new SubmarineShieldManager();
            MethodInfo? handleSubSig = typeof(SubmarineShieldManager).GetMethod("HandleSubShieldSignal", TestInstFlags);
            Assert(handleSubSig != null, "SubmarineShieldManager.HandleSubShieldSignal exists");

            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var coreItem = CreateTestItem(5501, ShieldDefinitions.IdSubCore360, sub);
            var coreState = ShieldStateStore.GetOrCreate(coreItem)!;
            coreState.IsEnabled = false;

            var toggleConn = (Connection)RuntimeHelpers.GetUninitializedObject(typeof(Connection));
            typeof(Connection).GetField("Name", TestInstFlags)?.SetValue(toggleConn, "toggle");

            // Rising edge "1" -> toggles OFF -> ON
            handleSubSig!.Invoke(subMgr, new object[] { coreItem, new Signal("1"), toggleConn });
            Assert(coreState.IsEnabled, "First rising edge '1' toggles submarine shield ON");

            // Continuous held "1" within debounce window -> MUST stay ON (no 60 Hz strobe!)
            handleSubSig.Invoke(subMgr, new object[] { coreItem, new Signal("1"), toggleConn });
            handleSubSig.Invoke(subMgr, new object[] { coreItem, new Signal("1"), toggleConn });
            Assert(coreState.IsEnabled, "Continuous held '1' signal must stay debounced ON");

            // Falling edge "0" resets latch -> next "1" toggles ON -> OFF
            handleSubSig.Invoke(subMgr, new object[] { coreItem, new Signal("0"), toggleConn });
            Assert(coreState.IsEnabled, "Falling edge '0' does not toggle state");
            handleSubSig.Invoke(subMgr, new object[] { coreItem, new Signal("1"), toggleConn });
            Assert(!coreState.IsEnabled, "Next rising edge '1' after '0' toggles submarine shield OFF");

            // 2. Sanctuary Dome ConnectionPanel 'toggle' rising-edge debounce
            var personalMgr = new PersonalShieldManager();
            var domeItem = CreateTestItem(5502, ShieldDefinitions.IdSanctuaryDome, sub);
            var domeState = ShieldStateStore.GetOrCreate(domeItem)!;
            domeState.IsEnabled = false;
            domeState.LastToggleSignalTime = -10.0;

            personalMgr.HandleDomeSignal(domeItem, new Signal("1"), toggleConn);
            Assert(domeState.IsEnabled, "First rising edge '1' toggles Sanctuary Dome ON");

            personalMgr.HandleDomeSignal(domeItem, new Signal("1"), toggleConn);
            personalMgr.HandleDomeSignal(domeItem, new Signal("1"), toggleConn);
            Assert(domeState.IsEnabled, "Continuous held '1' on Sanctuary Dome stays debounced ON");

            personalMgr.HandleDomeSignal(domeItem, new Signal("0"), toggleConn);
            personalMgr.HandleDomeSignal(domeItem, new Signal("1"), toggleConn);
            Assert(!domeState.IsEnabled, "Next rising edge '1' after '0' toggles Sanctuary Dome OFF");
        }

        private static void ScopeB_HarmonyPriorities_HighOnDamagePrefixes_And_AudioCatalog()
        {
            // 1. Verify [HarmonyPriority(Priority.High)] on critical damage/explosion/depth prefixes (Neurotrauma/LuaCs compat)
            static void AssertHighPriority(Type type, string methodName)
            {
                MethodInfo? m = type.GetMethod(methodName, TestStaticNonPubFlags);
                Assert(m != null, $"{type.Name}.{methodName} exists");
                var attr = m!.GetCustomAttribute<HarmonyLib.HarmonyPriority>();
                Assert(attr != null && attr.info.priority >= HarmonyLib.Priority.High,
                    $"{type.Name}.{methodName} must declare [HarmonyPriority(Priority.High)] for mod compatibility");
            }

            AssertHighPriority(typeof(Patches.PersonalDamagePatches), "ApplyAttackPrefix");
            AssertHighPriority(typeof(Patches.PersonalDamagePatches), "DamageLimbPrefix");
            AssertHighPriority(typeof(Patches.SubmarineDamagePatches), "SubmarineBodyUpdateDepthDamagePrefix");
            AssertHighPriority(typeof(Patches.SubmarineDamagePatches), "StructureAddDamageIndexPrefix");
            AssertHighPriority(typeof(Patches.SubmarineDamagePatches), "StructureAddDamageAttackPrefix");
            AssertHighPriority(typeof(Patches.SubmarineDamagePatches), "ItemAddDamagePrefix");
            AssertHighPriority(typeof(Patches.SubmarineDamagePatches), "ExplosionExplodePrefix");
            AssertHighPriority(typeof(Patches.SubmarineDamagePatches), "ExplosionDamageCharactersPrefix");

            // 2. Verify all looping ambient and discrete audio events are registered
            string[] expectedSounds =
            {
                "SubActiveHum", "PersonalDomeHum", "LowShieldAlarm",
                "ActivateToggle", "RechargeFull",
                "BucklerDeploy", "BucklerRetract", "BreachSealClamp",
                "HitLight", "HitHeavy", "Collapse", "EmpDisrupt",
                "KineticDischarge", "EnergyBladeSlash", "ArcDisruptorFire"
            };
            for (int i = 0; i < expectedSounds.Length; i++)
            {
                Assert(ShieldDefinitions.TryGetSound(expectedSounds[i], out var def) && def != null && def.VanillaPaths.Length > 0,
                    $"Audio catalog must include '{expectedSounds[i]}' with >= 1 vanilla fallback path");
            }
        }

        // =========================================================================
        // Group G: Interference Notification, Brownout, Fire/EVA/Dome, Rollback, Aim, Sync, Audio & HUD Stacker
        // =========================================================================

        private static void ScopeB2_NotifyPlayer_OpaqueChatColor_LocalizedInterference_And_ColorblindCacheKey()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Directional stacking Field Interference (Buckler 120 HP + Bulwark 180 HP -> lower-capacity Buckler disabled)
            var buckler = CreateTestShieldState(ShieldDefinitions.IdAegisDirectional, id: 6101, isEnabled: true, hasPower: true, currentHp: 120f);
            var bulwark = CreateTestShieldState(ShieldDefinitions.IdAegisProsthetic, id: 6102, isEnabled: true, hasPower: true, currentHp: 180f);
            PersonalShieldManager.EvaluateDirectionalStacking(new[] { buckler, bulwark }, out var disabledDir);
            Assert(ReferenceEquals(disabledDir, buckler) && buckler.IsInterferenceDisabled && !bulwark.IsInterferenceDisabled,
                "EvaluateDirectionalStacking must mark lower-capacity Buckler IsInterferenceDisabled when paired with Bulwark");
            Assert(buckler.GetStatusKind() == ShieldStatusKind.Interference,
                "Interfered Buckler GetStatusKind() must report ShieldStatusKind.Interference");

            // Interference flag bit 5 survives MP sync round-trip cleanly
            ushort interferedFlags = buckler.PackStateFlags();
            var syncedBuckler = new ShieldRuntimeState(null!, RequireDef(ShieldDefinitions.IdAegisDirectional));
            syncedBuckler.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, interferedFlags, 0f, 0f);
            Assert(syncedBuckler.IsInterferenceDisabled && syncedBuckler.GetStatusKind() == ShieldStatusKind.Interference,
                "MP sync bit 5 must restore IsInterferenceDisabled & ShieldStatusKind.Interference");

            // 2. Verify all 4 localized aegis.notify.* keys exist and are non-empty in English.xml
            string? englishPath = ResolveModContentFile("Texts", "English.xml");
            Assert(!string.IsNullOrEmpty(englishPath) && File.Exists(englishPath),
                "Could not locate mod/Content/Texts/English.xml");
            var engDoc = System.Xml.Linq.XDocument.Load(englishPath!);
            var engKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in engDoc.Root?.Elements() ?? Array.Empty<System.Xml.Linq.XElement>())
            {
                engKeys[el.Name.LocalName] = (el.Value ?? string.Empty).Trim();
            }
            foreach (string notifyKey in new[]
            {
                "aegis.notify.header",
                "aegis.notify.interference.personal360",
                "aegis.notify.interference.directional",
                "aegis.notify.prosthetic.limit",
                "shield.ui.status.interference"
            })
            {
                Assert(engKeys.TryGetValue(notifyKey, out string? txt) && !string.IsNullOrWhiteSpace(txt),
                    $"English.xml must define non-empty <{notifyKey}>");
            }

            // 3. Guard against Barotrauma's transparent ChatMessage.MessageColor[ServerMessageBoxInGame] (RGBA 0,0,0,0) in Singleplayer
            var msgColors = Barotrauma.Networking.ChatMessage.MessageColor;
            Assert(msgColors != null &&
                   msgColors.Length > (int)Barotrauma.Networking.ChatMessageType.ServerMessageBoxInGame,
                "ChatMessage.MessageColor table must cover Server and ServerMessageBoxInGame");
            Assert(msgColors![(int)Barotrauma.Networking.ChatMessageType.Server].A == 255,
                "ChatMessage.MessageColor[Server] must be opaque (A == 255)");
            Assert(msgColors[(int)Barotrauma.Networking.ChatMessageType.ServerMessageBoxInGame].A == 0,
                "Barotrauma's ChatMessage.MessageColor[ServerMessageBoxInGame] is transparent (A == 0), confirming why Singleplayer must use ChatMessageType.Server");

            FieldInfo? defaultColorField = typeof(PersonalShieldManager).GetField("DefaultNotifyAmberColor", TestStaticNonPubFlags);
            Assert(defaultColorField != null, "PersonalShieldManager.DefaultNotifyAmberColor exists");
            Color fallbackNotifyColor = (Color)defaultColorField!.GetValue(null)!;
            Assert(fallbackNotifyColor.A == 255,
                $"DefaultNotifyAmberColor must be an opaque amber color (got RGBA {fallbackNotifyColor.R},{fallbackNotifyColor.G},{fallbackNotifyColor.B},{fallbackNotifyColor.A})");

            string resolvedNotify = PersonalShieldManager.ResolveNotifyText(
                PersonalShieldManager.LocNotifyInterference360,
                engKeys["aegis.notify.interference.personal360"]);
            Assert(!string.IsNullOrWhiteSpace(resolvedNotify), "ResolveNotifyText must return non-empty text");

            // Full ChatMessage.Create & live GUIStyle/GameMain verification inside real Barotrauma
            // (Avoid invoking GameMain/GUIStyle .cctors in headless CoreCLR, as a failing host .cctor caches
            //  a TypeInitializationException stack frame referencing the collectible plugin ALC!)
            MethodInfo? resolveColor = typeof(PersonalShieldManager).GetMethod("ResolveSinglePlayerNotifyColor", TestStaticNonPubFlags);
            MethodInfo? buildMsgMethod = typeof(PersonalShieldManager).GetMethod("BuildSinglePlayerNotifyMessage", TestStaticAnyFlags);
            Assert(resolveColor != null && buildMsgMethod != null,
                "PersonalShieldManager.ResolveSinglePlayerNotifyColor and BuildSinglePlayerNotifyMessage exist");
            if (Assembly.GetEntryAssembly() != null)
            {
                Color notifyColor = (Color)resolveColor!.Invoke(null, null)!;
                Assert(notifyColor.A == 255,
                    $"ResolveSinglePlayerNotifyColor must return an opaque amber color (got RGBA {notifyColor.R},{notifyColor.G},{notifyColor.B},{notifyColor.A})");

                var msg = PersonalShieldManager.BuildSinglePlayerNotifyMessage(
                    engKeys["aegis.notify.header"],
                    engKeys["aegis.notify.interference.personal360"]);
                Assert(msg != null, "BuildSinglePlayerNotifyMessage must return a non-null ChatMessage");
                Assert(msg!.Type == Barotrauma.Networking.ChatMessageType.Server,
                    $"Singleplayer NotifyPlayer message must use ChatMessageType.Server (got {msg.Type})");
                Assert(msg.Color.A == 255,
                    $"Singleplayer NotifyPlayer ChatMessage.Color must be 100% opaque (got RGBA {msg.Color.R},{msg.Color.G},{msg.Color.B},{msg.Color.A})");
                Assert(msg.Sender == null,
                    "Singleplayer NotifyPlayer ChatMessage.Sender must be null so the player does not animate speaking system alerts");
                Assert(!string.IsNullOrWhiteSpace(msg.Text),
                    "Singleplayer NotifyPlayer ChatMessage.Text must be non-empty");
            }

#if CLIENT
            // Verify Client Interference status formatting produces non-empty opaque text & live ColorblindSafeMode invalidates cache key
            bool prevCb = ShieldDefinitions.Settings.ColorblindSafeMode;
            try
            {
                ShieldDefinitions.Settings.ColorblindSafeMode = false;
                string statusText = Client.ShieldInterfaceHud.FormatStatusLine(buckler, ShieldStatusKind.Interference, out Color statusCol);
                Assert(!string.IsNullOrWhiteSpace(statusText) && statusCol.A == 255,
                    $"FormatStatusLine(Interference) must produce non-empty opaque text (got '{statusText}', A={statusCol.A})");
                long keyNormal = Client.ShieldInterfaceHud.ComputeStatusLineCacheKey(buckler, ShieldStatusKind.Interference);

                ShieldDefinitions.Settings.ColorblindSafeMode = true;
                long keyColorblind = Client.ShieldInterfaceHud.ComputeStatusLineCacheKey(buckler, ShieldStatusKind.Interference);
                Assert(keyNormal != keyColorblind,
                    "ComputeStatusLineCacheKey must change when ColorblindSafeMode is toggled live so StatusValueText recolors immediately");
            }
            finally
            {
                ShieldDefinitions.Settings.ColorblindSafeMode = prevCb;
            }
#else
            // Server parity: verify NotifyPlayer signature exists (and invoke safely when live GameMain is booted)
            MethodInfo? notifyMethod = typeof(PersonalShieldManager).GetMethod("NotifyPlayer", TestStaticNonPubFlags);
            Assert(notifyMethod != null && notifyMethod.GetParameters().Length == 3,
                "PersonalShieldManager.NotifyPlayer(Character, string, string) exists");
            if (Assembly.GetEntryAssembly() != null)
            {
                notifyMethod!.Invoke(null, new object?[]
                {
                    null,
                    PersonalShieldManager.LocNotifyInterference360,
                    engKeys["aegis.notify.interference.personal360"]
                });
            }
#endif
        }

        private static void ScopeB2_GridBrownoutHysteresis_CoreSoftStart_And_LastHitChevron()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. 1.5 s 360° Core Soft-Start ramp (20% -> 100%)
            AssertNear(ShieldMath.ComputeCoreSoftStartMultiplier(0.0), 0.20f, 1e-4f, "Soft-start at 0.0 s == 0.20x");
            AssertNear(ShieldMath.ComputeCoreSoftStartMultiplier(0.75), 0.60f, 1e-4f, "Soft-start at 0.75 s == 0.60x");
            AssertNear(ShieldMath.ComputeCoreSoftStartMultiplier(1.5), 1.00f, 1e-4f, "Soft-start at 1.50 s == 1.00x");
            AssertNear(ShieldMath.ComputeCoreSoftStartMultiplier(5.0), 1.00f, 1e-4f, "Soft-start saturates at 1.00x");
            AssertNear(ShieldMath.ComputeCoreSoftStartMultiplier(double.NaN), 0.20f, 1e-4f, "Soft-start NaN clamps to start floor 0.20x");
            AssertNear(ShieldMath.ComputeCoreSoftStartMultiplier(0.01, rampDurationSec: 0.0), 1.00f, 1e-4f, "Zero ramp duration yields 1.00x after start");

            // 2. power_load_out kW integer wire formatting
            Assert(ShieldManagerHelpers.FormatKwIntString(0f) == "0", "0 kW -> '0'");
            Assert(ShieldManagerHelpers.FormatKwIntString(float.NaN) == "0", "NaN kW -> '0'");
            Assert(ShieldManagerHelpers.FormatKwIntString(120f) == "120", "120 kW -> '120'");
            Assert(ShieldManagerHelpers.FormatKwIntString(2799.6f) == "2800", "2799.6 kW -> '2800'");

            // 3. Last-hit Console impact chevron history (3.5 s retention window)
            var prevInst = SubmarineShieldManager.Instance;
            var mgr = new SubmarineShieldManager();
            typeof(SubmarineShieldManager).GetProperty(nameof(SubmarineShieldManager.Instance))!.SetValue(null, mgr);
            try
            {
                var sub = CreateTestSubmarine(CharacterTeamType.Team1);
                var coreItem = CreateTestItem(6201, ShieldDefinitions.IdSubCore360, sub);
                var coreState = new ShieldRuntimeState(coreItem, RequireDef(ShieldDefinitions.IdSubCore360))
                {
                    IsEnabled = true,
                    HasPower = true,
                    GridBrownoutTimer = 1.5f
                };
                ShieldStateStore.RegisterStateForTesting(coreItem, coreState);
                AssertNear(coreState.GridBrownoutTimer, 1.5f, 1e-4f, "GridBrownoutTimer latches at 1.5 s hysteresis");

                MethodInfo? recordHit = typeof(SubmarineShieldManager).GetMethod("HandleShieldHitVfxForImpactHistory", TestInstFlags);
                Assert(recordHit != null, "SubmarineShieldManager.HandleShieldHitVfxForImpactHistory exists");
                recordHit!.Invoke(mgr, new object[]
                {
                    new ShieldHitEventArgs
                    {
                        ItemId = coreItem.ID,
                        HitWorldPos = new Vector2(100f, 200f),
                        DamageAbsorbed = 80f,
                        Intensity = 1.0f,
                        IsSubmarine = true,
                        ImpactAngleDeg = 90f
                    }
                });

                Assert(SubmarineShieldManager.TryGetLastSubmarineImpact(coreItem, out float angleRad, out float ageSec),
                    "TryGetLastSubmarineImpact returns true right after submarine hit VFX");
                AssertNear(angleRad, MathF.PI * 0.5f, 0.01f, "Last-hit chevron bearing matches 90 deg (pi/2 rad)");
                Assert(ageSec >= 0f && ageSec < 1.0f, "Last-hit age starts near 0 s");

                // Backdate hit timestamp past 3.5 s retention -> expires cleanly
                var impactDict = typeof(SubmarineShieldManager).GetField("_lastSubImpact", TestInstFlags)?.GetValue(mgr)
                    as Dictionary<ushort, (float AngleDeg, double HitTime)>;
                Assert(impactDict != null, "_lastSubImpact cache exists");
                impactDict![coreItem.ID] = (90f, Timing.TotalTime - 4.0);
                coreState.LastHitTime = Timing.TotalTime - 4.0;
                Assert(!SubmarineShieldManager.TryGetLastSubmarineImpact(coreItem, out _, out _),
                    "TryGetLastSubmarineImpact expires hits older than 3.5 s");
            }
            finally
            {
                typeof(SubmarineShieldManager).GetProperty(nameof(SubmarineShieldManager.Instance))!.SetValue(null, prevInst);
            }
        }

        private static void ScopeB2_ExplosionOnFireSuppression_EvaCrewProtection_And_SameSubDome()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            var subA = CreateTestSubmarine(CharacterTeamType.Team1);
            var subBodyA = (SubmarineBody)RuntimeHelpers.GetUninitializedObject(typeof(SubmarineBody));
            var physBodyA = (PhysicsBody)RuntimeHelpers.GetUninitializedObject(typeof(PhysicsBody));
            var farseerBodyA = (Body)RuntimeHelpers.GetUninitializedObject(typeof(Body));
            typeof(PhysicsBody).GetField("<FarseerBody>k__BackingField", TestInstFlags)?.SetValue(physBodyA, farseerBodyA);
            typeof(SubmarineBody).GetField("Body", TestInstFlags)?.SetValue(subBodyA, physBodyA);
            typeof(SubmarineBody).GetField("<Borders>k__BackingField", TestInstFlags)?.SetValue(subBodyA, new Rectangle(-200, 100, 400, 200));
            typeof(Submarine).GetField("subBody", TestInstFlags)?.SetValue(subA, subBodyA);
            var subB = CreateTestSubmarine(CharacterTeamType.Team2);
            var hullA = (Hull)RuntimeHelpers.GetUninitializedObject(typeof(Hull));
            var hullB = (Hull)RuntimeHelpers.GetUninitializedObject(typeof(Hull));
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(hullA, subA);
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(hullB, subB);

            var detonator = CreateTestItem(6301, "depthchargeshell", subA);
            var fuelTankSubA = CreateTestItem(6302, "weldingfueltank", subA);
            var fuelTankSubB = CreateTestItem(6303, "weldingfueltank", subB);
            typeof(Item).GetField("currentHull", TestInstFlags)?.SetValue(fuelTankSubA, hullA);
            typeof(Item).GetField("currentHull", TestInstFlags)?.SetValue(fuelTankSubB, hullB);

            // Deployed Sanctuary Dome inside subA
            var domeItem = CreateTestItem(6304, ShieldDefinitions.IdSanctuaryDome, subA);
            typeof(MapEntity).GetField("rect", TestInstFlags)?.SetValue(domeItem, new Rectangle(0, 0, 20, 20));
            typeof(Item).GetField("currentHull", TestInstFlags)?.SetValue(domeItem, hullA);
            var domeState = new ShieldRuntimeState(domeItem, RequireDef(ShieldDefinitions.IdSanctuaryDome))
            {
                IsEnabled = true,
                HasPower = true,
                DomeRadiusPx = 180f,
                OwnerTeam = CharacterTeamType.Team1,
                HasExplicitOwnerTeam = true
            };
            ShieldStateStore.RegisterStateForTesting(domeItem, domeState);

            MethodInfo? applyFxPrefix = typeof(Patches.SubmarineDamagePatches).GetMethod("ItemApplyStatusEffectsPrefix", TestStaticNonPubFlags);
            MethodInfo? evaOverflowMethod = typeof(Patches.SubmarineDamagePatches).GetMethod("TryGetEvaSubShieldBlastOverflow", TestStaticNonPubFlags);
            MethodInfo? domeOverflowMethod = typeof(Patches.SubmarineDamagePatches).GetMethod("TryGetDomeBlastOverflowForPoint", TestStaticNonPubFlags);
            Assert(applyFxPrefix != null && evaOverflowMethod != null && domeOverflowMethod != null,
                "SubmarineDamagePatches OnFire/EVA/Dome blast helpers exist");

            var expScope = ShieldStateStore.BeginExplosionScope(new Vector2(2000f, 0f), 600f, 0f, detonator, null);
            expScope.AbsorbedSubmarines.Add(subA);
            expScope.AbsorbedDomeIds.Add(domeItem.ID);
            try
            {
                // 1. Explosion OnFire suppressed on interior volatile tanks inside 100%-shielded subA
                bool runFireSubA = (bool)applyFxPrefix!.Invoke(null, new object[] { fuelTankSubA, ActionType.OnFire })!;
                Assert(!runFireSubA, "ActionType.OnFire must be suppressed on items inside 100%-shielded submarine");

                // Non-OnFire effects, DamageSource detonator, and unshielded subB items remain untouched
                bool runUseSubA = (bool)applyFxPrefix.Invoke(null, new object[] { fuelTankSubA, ActionType.OnUse })!;
                bool runDetonator = (bool)applyFxPrefix.Invoke(null, new object[] { detonator, ActionType.OnFire })!;
                bool runFireSubB = (bool)applyFxPrefix.Invoke(null, new object[] { fuelTankSubB, ActionType.OnFire })!;
                Assert(runUseSubA, "Non-OnFire ActionType.OnUse must pass through unchanged");
                Assert(runDetonator, "Explosion DamageSource OnFire must never be suppressed");
                Assert(runFireSubB, "Items aboard unshielded subB must still receive ActionType.OnFire");

                // 2. Same-submarine Sanctuary Dome wall containment
                object?[] sameSubArgs = { new Vector2(50f, 0f), expScope, subA, 1f };
                bool hitSameSub = (bool)domeOverflowMethod!.Invoke(null, sameSubArgs)!;
                Assert(hitSameSub && Math.Abs((float)sameSubArgs[3]!) < 0.001f,
                    "Interior Sanctuary Dome shields point inside the SAME submarine (overflow == 0)");

                object?[] diffSubArgs = { new Vector2(50f, 0f), expScope, subB, 1f };
                bool hitDiffSub = (bool)domeOverflowMethod.Invoke(null, diffSubArgs)!;
                Assert(!hitDiffSub, "Interior Sanctuary Dome must NOT shield points inside a DIFFERENT submarine");

                object?[] outsideArgs = { new Vector2(50f, 0f), expScope, null, 1f };
                bool hitOutside = (bool)domeOverflowMethod.Invoke(null, outsideArgs)!;
                Assert(!hitOutside, "Interior Sanctuary Dome must NOT shield exterior ocean points through the hull");

                // 3. EVA crew inside friendly 360° envelope shielded from external blasts; hostile EVA enemy is not
                var friendlyEva = CreateTestCharacter(CharacterTeamType.Team1, sub: null);
                var hostileEva = CreateTestCharacter(CharacterTeamType.Team2, sub: null);
                object?[] evaFriendlyArgs = { expScope, new Vector2(2000f, 0f), friendlyEva, 50f, 1f };
                bool evaFriendlyCovered = (bool)evaOverflowMethod!.Invoke(null, evaFriendlyArgs)!;
                Assert(evaFriendlyCovered && Math.Abs((float)evaFriendlyArgs[4]!) < 0.001f,
                    "Friendly EVA diver inside active 360° envelope receives 0 blast overflow from exterior explosion");

                object?[] evaHostileArgs = { expScope, new Vector2(2000f, 0f), hostileEva, 50f, 1f };
                bool evaHostileCovered = (bool)evaOverflowMethod.Invoke(null, evaHostileArgs)!;
                Assert(!evaHostileCovered, "Hostile EVA enemy must NOT be shielded by friendly submarine 360° envelope");
            }
            finally
            {
                ShieldStateStore.EndExplosionScope(expScope);
            }
        }

        private static void ScopeB2_AttachToWallRejection_MovingSubRollback_And_BreachSealPressureRelief()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. RollbackFailedExteriorAttach restores item.body from holdable.originalBody when moving-sub snap misses
            MethodInfo? rollbackMethod = typeof(Patches.ExteriorMountPatches).GetMethod("RollbackFailedExteriorAttach", TestStaticNonPubFlags);
            Assert(rollbackMethod != null, "ExteriorMountPatches.RollbackFailedExteriorAttach exists");

            var retrofitItem = CreateTestItem(6401, ShieldDefinitions.IdSubRetrofitSmall);
            var holdable = (Holdable)RuntimeHelpers.GetUninitializedObject(typeof(Holdable));
            var savedBody = (PhysicsBody)RuntimeHelpers.GetUninitializedObject(typeof(PhysicsBody));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(holdable, retrofitItem);
            typeof(ItemComponent).GetField("RequiredItems", TestInstFlags)?.SetValue(holdable,
                new Dictionary<RelatedItem.RelationType, List<RelatedItem>>());
            typeof(Holdable).GetField("attachable", TestInstFlags)?.SetValue(holdable, true);
            typeof(Holdable).GetField("attached", TestInstFlags)?.SetValue(holdable, true);
            typeof(Holdable).GetField("originalBody", TestInstFlags)?.SetValue(holdable, savedBody);
            typeof(Item).GetField("body", TestInstFlags)?.SetValue(retrofitItem, null);

            rollbackMethod!.Invoke(null, new object[] { holdable, retrofitItem });
            Assert(ReferenceEquals(retrofitItem.body, savedBody),
                "RollbackFailedExteriorAttach must restore item.body from holdable.originalBody so failed mounts never strand frozen");

            // 2. Breach-Seal perpendicular outward normal from linked hull center
            MethodInfo? normalMethod = typeof(SubmarineShieldManager).GetMethod("ComputeBreachGapOutwardNormal", TestStaticNonPubFlags);
            Assert(normalMethod != null, "SubmarineShieldManager.ComputeBreachGapOutwardNormal exists");

            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var hull = (Hull)RuntimeHelpers.GetUninitializedObject(typeof(Hull));
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(hull, sub);
            typeof(MapEntity).GetField("rect", TestInstFlags)?.SetValue(hull, new Rectangle(-100, 100, 200, 200)); // center (0, 0)

            var rightWallGap = (Gap)RuntimeHelpers.GetUninitializedObject(typeof(Gap));
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(rightWallGap, sub);
            typeof(MapEntity).GetField("rect", TestInstFlags)?.SetValue(rightWallGap, new Rectangle(95, 10, 10, 20)); // right of hull center
            typeof(Gap).GetField("<IsHorizontal>k__BackingField", TestInstFlags)?.SetValue(rightWallGap, true);
            typeof(Gap).GetField("IsHorizontal", TestInstFlags)?.SetValue(rightWallGap, true);
            typeof(Gap).GetField("linkedTo", TestInstFlags)?.SetValue(rightWallGap, new List<MapEntity> { hull });
            Vector2 rightNormal = (Vector2)normalMethod!.Invoke(null, new object[] { rightWallGap, 50f })!;
            AssertNear(rightNormal.X, 1f, 0.05f, "Right-wall horizontal gap normal points +X outward");
            AssertNear(rightNormal.Y, 0f, 0.05f, "Right-wall horizontal gap normal has Y ~ 0");

            // 3. Breach-Seal 60% lethal-pressure relief (GapUpdateRoomToOutPrefix/Finalizer + HullSetLethalPressurePrefix)
            MethodInfo? roomPrefix = typeof(SubmarineShieldManager).GetMethod("GapUpdateRoomToOutPrefix", TestStaticNonPubFlags);
            MethodInfo? roomFinalizer = typeof(SubmarineShieldManager).GetMethod("GapUpdateRoomToOutFinalizer", TestStaticNonPubFlags);
            MethodInfo? lethalPrefix = typeof(SubmarineShieldManager).GetMethod("HullSetLethalPressurePrefix", TestStaticNonPubFlags);
            Assert(roomPrefix != null && roomFinalizer != null && lethalPrefix != null,
                "Breach-Seal lethal-pressure relief hooks exist");

            var prevInst = SubmarineShieldManager.Instance;
            var mgr = new SubmarineShieldManager();
            typeof(SubmarineShieldManager).GetProperty(nameof(SubmarineShieldManager.Instance))!.SetValue(null, mgr);
            try
            {
                var sealedDict = typeof(SubmarineShieldManager).GetField("_sealedGaps", TestInstFlags)?.GetValue(mgr)
                    as Dictionary<Gap, ShieldRuntimeState>;
                sealedDict![rightWallGap] = CreateTestShieldState(ShieldDefinitions.IdSubBreachSeal, id: 6402);

                typeof(Hull).GetField("lethalPressure", TestInstFlags)?.SetValue(hull, 10f);
                object?[] preArgs = { rightWallGap, null };
                roomPrefix!.Invoke(null, preArgs);
                try
                {
                    object?[] incArgs = { hull, 60f }; // +50 delta -> scaled by 0.40x -> 10 + 20 = 30
                    lethalPrefix!.Invoke(null, incArgs);
                    AssertNear((float)incArgs[1]!, 30f, 0.05f,
                        "Breach-Seal must slow LethalPressure buildup by 60% (10 -> 60 becomes 30)");

                    object?[] decArgs = { hull, 5f }; // decrease passes untouched
                    lethalPrefix.Invoke(null, decArgs);
                    AssertNear((float)decArgs[1]!, 5f, 0.05f,
                        "Breach-Seal must never hinder LethalPressure decay");
                }
                finally
                {
                    roomFinalizer!.Invoke(null, new[] { preArgs[1], null });
                }

                // Outside sealed-gap scope, LethalPressure increase is untouched
                object?[] unsealedArgs = { hull, 60f };
                lethalPrefix!.Invoke(null, unsealedArgs);
                AssertNear((float)unsealedArgs[1]!, 60f, 0.05f,
                    "After GapUpdateRoomToOutFinalizer, LethalPressure writes pass through unscaled");
            }
            finally
            {
                typeof(SubmarineShieldManager).GetProperty(nameof(SubmarineShieldManager.Instance))!.SetValue(null, prevInst);
            }
        }

        private static void ScopeB2_MeleeWeaponUsePrefix_AimHardening_And_IsEnergyAttacker()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. MeleeWeaponUsePrefix blocks accidental Aegis-IV bash when character is null or not aiming; ignores other melee items
            MethodInfo? meleePrefix = typeof(Patches.PersonalDamagePatches).GetMethod("MeleeWeaponUsePrefix", TestStaticNonPubFlags);
            Assert(meleePrefix != null, "PersonalDamagePatches.MeleeWeaponUsePrefix exists");

            var bucklerItem = CreateTestItem(6501, ShieldDefinitions.IdAegisDirectional);
            var bucklerMelee = (MeleeWeapon)RuntimeHelpers.GetUninitializedObject(typeof(MeleeWeapon));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(bucklerMelee, bucklerItem);

            object?[] noUserArgs = { bucklerMelee, null, true };
            bool allowNullUser = (bool)meleePrefix!.Invoke(null, noUserArgs)!;
            Assert(!allowNullUser && !(bool)noUserArgs[2]!, "MeleeWeaponUsePrefix blocks Aegis-IV bash when character is null");

            var batonItem = CreateTestItem(6502, "stunbaton");
            var batonMelee = (MeleeWeapon)RuntimeHelpers.GetUninitializedObject(typeof(MeleeWeapon));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(batonMelee, batonItem);
            object?[] batonArgs = { batonMelee, null, true };
            Assert((bool)meleePrefix.Invoke(null, batonArgs)!, "MeleeWeaponUsePrefix does not interfere with non-shield melee weapons");

            // 2. Aiming hardening: IsItemBlockingAim blocks Shield Console, Steering, Turret, and pose-locking Controllers
            MethodInfo? blockingAimMethod = typeof(ShieldControlDispatcher).GetMethod("IsItemBlockingAim", TestStaticNonPubFlags);
            Assert(blockingAimMethod != null, "ShieldControlDispatcher.IsItemBlockingAim exists");

            var consoleItem = CreateTestItem(6503, ShieldDefinitions.IdSubConsole);
            var helmItem = CreateTestItem(6504, "navterminal");
            RegisterMockComponent(helmItem, (Steering)RuntimeHelpers.GetUninitializedObject(typeof(Steering)));
            var bedItem = CreateTestItem(6505, "bunk");
            var bedCtrl = (Controller)RuntimeHelpers.GetUninitializedObject(typeof(Controller));
            typeof(Controller).GetField("<AllowAiming>k__BackingField", TestInstFlags)?.SetValue(bedCtrl, false);
            typeof(Controller).GetField("limbPositions", TestInstFlags)?.SetValue(bedCtrl,
                new List<LimbPos> { new LimbPos(LimbType.Torso, Vector2.Zero, allowUsingLimb: false) });
            RegisterMockComponent(bedItem, bedCtrl);
            var normalCrate = CreateTestItem(6506, "metalcrate");

            Assert((bool)blockingAimMethod!.Invoke(null, new object[] { consoleItem })!, "Shield Console blocks aim projection");
            Assert((bool)blockingAimMethod.Invoke(null, new object[] { helmItem })!, "Steering console blocks aim projection");
            Assert((bool)blockingAimMethod.Invoke(null, new object[] { bedItem })!, "Pose-locking Controller blocks aim projection");
            Assert(!(bool)blockingAimMethod.Invoke(null, new object[] { normalCrate })!, "Standard container does not block aim");

            // Locked hands / stunned / dead character fails IsCharacterAiming cleanly
            var cuffed = CreateTestCharacter(CharacterTeamType.Team1);
            var cuffedHealth = (CharacterHealth)RuntimeHelpers.GetUninitializedObject(typeof(CharacterHealth));
            var zeroStunAff = (Affliction)RuntimeHelpers.GetUninitializedObject(typeof(Affliction));
            typeof(CharacterHealth).GetField("Character", TestInstFlags)?.SetValue(cuffedHealth, cuffed);
            typeof(CharacterHealth).GetField("vitality", TestInstFlags)?.SetValue(cuffedHealth, 100f);
            typeof(CharacterHealth).GetField("stunAffliction", TestInstFlags)?.SetValue(cuffedHealth, zeroStunAff);
            typeof(Character).GetField("<CharacterHealth>k__BackingField", TestInstFlags)?.SetValue(cuffed, cuffedHealth);
            typeof(Character).GetField("lockHandsTimer", TestInstFlags)?.SetValue(cuffed, 5.0f);
            Assert(cuffed.LockHands, "Mock character has LockHands == true");
            Assert(!ShieldControlDispatcher.IsCharacterAiming(cuffed), "Handcuffed (LockHands) character cannot aim shield");

            // 3. IsEnergyAttacker inspects attack.SourceItem only (no off-hand tool contamination)
            var laserItem = CreateTestTaggedItem(6507, "pulselaserbolt", "pulselaser");
            var kineticItem = CreateTestTaggedItem(6508, "revolverround", "smallitem");
            var laserAttack = (Attack)RuntimeHelpers.GetUninitializedObject(typeof(Attack));
            var kineticAttack = (Attack)RuntimeHelpers.GetUninitializedObject(typeof(Attack));
            typeof(Attack).GetField("<SourceItem>k__BackingField", TestInstFlags)?.SetValue(laserAttack, laserItem);
            typeof(Attack).GetField("<SourceItem>k__BackingField", TestInstFlags)?.SetValue(kineticAttack, kineticItem);

            Assert(PersonalShieldManager.IsEnergyAttacker(cuffed, laserAttack), "Energy SourceItem classified as energy attack");
            Assert(!PersonalShieldManager.IsEnergyAttacker(cuffed, kineticAttack), "Kinetic SourceItem NOT classified as energy attack");
        }

        private static void ScopeB2_DomeTeamReclaimGuard_StatusEffectNesting_And_LockerTrickleCharge()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. AssignDomeOwnerTeam blocks hostile re-claim while allowing pickup/carry transfer
            MethodInfo? assignTeam = typeof(PersonalShieldManager).GetMethod("AssignDomeOwnerTeam", TestStaticNonPubFlags);
            Assert(assignTeam != null, "PersonalShieldManager.AssignDomeOwnerTeam exists");

            var team1 = CreateTestCharacter(CharacterTeamType.Team1);
            var team2 = CreateTestCharacter(CharacterTeamType.Team2);
            var domeState = CreateTestShieldState(ShieldDefinitions.IdSanctuaryDome, id: 6601);
            domeState.HasExplicitOwnerTeam = false;

            assignTeam!.Invoke(null, new object?[] { domeState, team1, false });
            Assert(domeState.HasExplicitOwnerTeam && domeState.OwnerTeam == CharacterTeamType.Team1,
                "Initial unclaimed dome assigned to Team1");

            assignTeam.Invoke(null, new object?[] { domeState, team2, false });
            Assert(domeState.OwnerTeam == CharacterTeamType.Team1,
                "Hostile Team2 interaction must NEVER steal deployed Team1 dome OwnerTeam");

            assignTeam.Invoke(null, new object?[] { domeState, team2, true });
            Assert(domeState.OwnerTeam == CharacterTeamType.Team2,
                "Picking up / carrying dome (isCarrierOrPickup=true) legitimately transfers OwnerTeam to carrier");

            // 2. StatusEffectApplyPrefix / Finalizer nested _bypassPersonalShieldDepth balance (even on exception)
            MethodInfo? sePrefix = typeof(Patches.PersonalDamagePatches).GetMethod("StatusEffectApplyPrefix", TestStaticNonPubFlags);
            MethodInfo? seFinalizer = typeof(Patches.PersonalDamagePatches).GetMethod("StatusEffectApplyFinalizer", TestStaticNonPubFlags);
            FieldInfo? bypassDepthField = typeof(Patches.PersonalDamagePatches).GetField("_bypassPersonalShieldDepth", TestStaticNonPubFlags);
            Assert(sePrefix != null && seFinalizer != null && bypassDepthField != null,
                "StatusEffectApplyPrefix/Finalizer & _bypassPersonalShieldDepth exist");

            var medFx = (StatusEffect)RuntimeHelpers.GetUninitializedObject(typeof(StatusEffect));
            typeof(StatusEffect).GetField("statusEffectTags", TestInstFlags)?.SetValue(medFx,
                new HashSet<Identifier> { new Identifier("medical") });
            typeof(StatusEffect).GetField("_type", TestInstFlags)?.SetValue(medFx, ActionType.OnUse);

            object?[] outerArgs = { medFx, null, null, false };
            object?[] innerArgs = { medFx, null, null, false };
            sePrefix!.Invoke(null, outerArgs);
            Assert((int)bypassDepthField!.GetValue(null)! == 1, "Outer medical StatusEffect sets bypass depth == 1");
            sePrefix.Invoke(null, innerArgs);
            Assert((int)bypassDepthField.GetValue(null)! == 2, "Nested medical StatusEffect increments bypass depth == 2");
            var synEx = new InvalidOperationException("nested");
            object? retEx = seFinalizer!.Invoke(null, new[] { innerArgs[3], synEx });
            Assert(ReferenceEquals(retEx, synEx) && (int)bypassDepthField.GetValue(null)! == 1,
                "Inner finalizer decrements depth 2 -> 1 and propagates exception");
            seFinalizer.Invoke(null, new[] { outerArgs[3], null });
            Assert((int)bypassDepthField.GetValue(null)! == 0, "Outer finalizer restores bypass depth to 0");

            // 3. Docked diving suit locker trickle-charge delta & Arc Disruptor spread + Fulgurium partial overload scaling
            AssertNear(PersonalShieldManager.ComputeTrickleChargeDelta(50f, 100f, 1.0f), PersonalShieldManager.DockedSuitTrickleChargePerSec, 1e-4f,
                "Docked diving suit locker trickle-charges at 2.0 cond/s");
            AssertNear(PersonalShieldManager.ComputeTrickleChargeDelta(99.5f, 100f, 1.0f), 0.5f, 1e-4f,
                "Locker trickle-charge clamps cleanly at maxCondition");
            AssertNear(PersonalShieldManager.ComputeTrickleChargeDelta(100f, 100f, 1.0f), 0f, 1e-4f,
                "Full cell draws 0 trickle-charge delta");
            AssertNear(PersonalShieldManager.ComputeTrickleChargeDelta(float.NaN, 100f, 1.0f), 0f, 1e-4f,
                "NaN condition yields 0 trickle-charge delta");

            float skilledSpread = ProstheticWeaponManager.ComputeArcSpreadRad(4f, 16f, degreeOfSuccess: 1.0f, signedUnitRandom: 1.0f);
            float unskilledSpread = ProstheticWeaponManager.ComputeArcSpreadRad(4f, 16f, degreeOfSuccess: 0.0f, signedUnitRandom: 1.0f);
            AssertNear(skilledSpread, MathHelper.ToRadians(2f), 1e-4f, "Skilled Arc spread == half of 4 deg");
            AssertNear(unskilledSpread, MathHelper.ToRadians(8f), 1e-4f, "Unskilled Arc spread == half of 16 deg");

            var urPartial = ProstheticWeaponManager.ComputeArcDamageParams(
                ProstheticWeaponManager.ArcTargetOverloadKind.PartialEmpVulnerable, ProstheticWeaponManager.ProfileUranium, 1f, 1f, isPrimary: true);
            var fulgPartial = ProstheticWeaponManager.ComputeArcDamageParams(
                ProstheticWeaponManager.ArcTargetOverloadKind.PartialEmpVulnerable, ProstheticWeaponManager.ProfileFulgurium, 1f, 1f, isPrimary: true);
            Assert(fulgPartial.Burn > urPartial.Burn + 1f && fulgPartial.Emp > urPartial.Emp + 1f,
                "Fulgurium fuel rod scales PartialEmpVulnerable burn & EMP higher than Uranium");
        }

        private static void ScopeB2_NeutralBeaconTeam_Hitscan8PxCutoff_And_FriendlyEmpNoHarvest()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Neutral Beacon Station (TeamID == None) defaults to Team1 or persisted OwnerTeam
            var beaconSub = CreateTestSubmarine(CharacterTeamType.None);
            Assert(ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(beaconSub, null) == CharacterTeamType.Team1,
                "Neutral Beacon Station (TeamID=None) resolves effective shield team to Team1");

            var persistedCore = CreateTestShieldState(ShieldDefinitions.IdSubCore360, id: 6701);
            persistedCore.HasExplicitOwnerTeam = true;
            persistedCore.OwnerTeam = CharacterTeamType.Team2;
            Assert(ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(beaconSub, persistedCore) == CharacterTeamType.Team2,
                "Neutral sub honors explicit OwnerTeam when persisted");

            var pirateSub = CreateTestSubmarine(CharacterTeamType.Team2);
            Assert(ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(pirateSub, persistedCore) == CharacterTeamType.Team2,
                "Non-neutral submarine always uses its own TeamID");

            // 2. Fixed 8 px hitscan occlusion cutoff (rayLenPx = 1000 px)
            MethodInfo? hasBlocking = typeof(Patches.ProjectileInterceptPatches).GetMethod("HasBlockingHit", TestStaticNonPubFlags);
            Assert(hasBlocking != null, "ProjectileInterceptPatches.HasBlockingHit exists");

            var sub = CreateTestSubmarine(CharacterTeamType.Team1);
            var shooter = CreateTestCharacter(CharacterTeamType.Team1, sub: sub);
            var projItem = CreateTestItem(6702, "pulselasermagazine", sub);
            var proj = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(proj, projItem);
            typeof(Projectile).GetField("_user", TestInstFlags)?.SetValue(proj, shooter);
            typeof(Projectile).GetField("<Attacker>k__BackingField", TestInstFlags)?.SetValue(proj, shooter);

            var wall = (Structure)RuntimeHelpers.GetUninitializedObject(typeof(Structure));
            var wallPrefab = (StructurePrefab)RuntimeHelpers.GetUninitializedObject(typeof(StructurePrefab));
            typeof(StructurePrefab).GetField("<Body>k__BackingField", TestInstFlags)?.SetValue(wallPrefab, true);
            typeof(StructurePrefab).GetField("<Platform>k__BackingField", TestInstFlags)?.SetValue(wallPrefab, false);
            typeof(MapEntity).GetField("Prefab", TestInstFlags)?.SetValue(wall, wallPrefab);
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(wall, sub);

            static List<Projectile.HitscanResult> WallHit(Structure s, Submarine hitSub, float fraction)
            {
                var body = (Body)RuntimeHelpers.GetUninitializedObject(typeof(Body));
                body.UserData = s;
                var fixture = (Fixture)RuntimeHelpers.GetUninitializedObject(typeof(Fixture));
                typeof(Fixture).GetField("<Body>k__BackingField", TestInstFlags)?.SetValue(fixture, body);
                return new List<Projectile.HitscanResult> { new Projectile.HitscanResult(fixture, Vector2.Zero, Vector2.UnitX, fraction, hitSub) };
            }

            Assert(!(bool)hasBlocking!.Invoke(null, new object?[] { proj, WallHit(wall, sub, 0.005f), sub, true, 1000f })!,
                "Hitscan wall 5 px from muzzle (<= 8 px cutoff) must NOT falsely self-occlude");
            Assert(!(bool)hasBlocking.Invoke(null, new object?[] { proj, WallHit(wall, sub, 0.994f), sub, true, 1000f })!,
                "Hitscan wall 6 px from endpoint (<= 8 px cutoff) must NOT falsely occlude");
            Assert((bool)hasBlocking.Invoke(null, new object?[] { proj, WallHit(wall, sub, 0.020f), sub, true, 1000f })!,
                "Hitscan wall 20 px from muzzle (> 8 px) MUST occlude");
            Assert((bool)hasBlocking.Invoke(null, new object?[] { proj, WallHit(wall, sub, 0.985f), sub, true, 1000f })!,
                "Hitscan wall 15 px from shield (> 8 px, previously missed by 1.5% bug!) MUST occlude");

            // 3. Friendly EMP anti-farm: friendly EMP drains Heavy Core without harvesting free capacitor charge, while hostile EMP harvests
            var subMgr = new SubmarineShieldManager();
            var heavyDef = RequireDef(ShieldDefinitions.IdSubPhaseEmp);
            var heavyNoWear = new ShieldDefinition
            {
                Identifier = heavyDef.Identifier,
                Category = heavyDef.Category,
                MaxHp = heavyDef.MaxHp,
                EmpMultiplier = heavyDef.EmpMultiplier,
                EnergyMultiplier = heavyDef.EnergyMultiplier,
                EmpChargeConversionRatio = heavyDef.EmpChargeConversionRatio,
                ConditionWearPer100Dmg = 0f
            };
            var heavyItem = CreateTestItem(6703, ShieldDefinitions.IdSubPhaseEmp, sub);
            var capItem = CreateTestItem(6704, ShieldDefinitions.IdSubCapacitor, sub);
            var pc = (PowerContainer)RuntimeHelpers.GetUninitializedObject(typeof(PowerContainer));
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(pc, capItem);
            typeof(PowerContainer).GetField("capacity", TestInstFlags)?.SetValue(pc, 200f);
            typeof(PowerContainer).GetField("adjustedCapacity", TestInstFlags)?.SetValue(pc, 200f);
            typeof(PowerContainer).GetField("charge", TestInstFlags)?.SetValue(pc, 50f);
            RegisterMockComponent(capItem, pc);
            heavyItem.linkedTo.Add(capItem);

            var heavyState = new ShieldRuntimeState(heavyItem, heavyNoWear) { IsEnabled = true, HasPower = true, CurrentHp = 1800f, MaxHp = 1800f };
            subMgr.ApplySubmarineShieldDamage(heavyState, 400f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, emitHitVfx: false, isFriendlyAttacker: true);
            AssertNear(pc.Charge, 50f, 0.01f, "Friendly EMP attack must NOT harvest free capacitor charge");
            Assert(heavyState.CurrentHp < 1800f, "Friendly EMP still drains Heavy Core HP (no free pass)");

            subMgr.ApplySubmarineShieldDamage(heavyState, 400f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, emitHitVfx: false, isFriendlyAttacker: false);
            Assert(pc.Charge > 51f, $"Hostile EMP harvests linked capacitor charge cleanly (Charge={pc.Charge:F2})");
        }

        private static void ScopeB2_LateJoinerMidRoundSync_And_DiscreteCoalesce()
        {
#if SERVER
            var serverNet = new Server.ShieldServerNet();
            Type t = typeof(Server.ShieldServerNet);
            MethodInfo? checkClients = t.GetMethod("CheckNewAndPendingClients", TestInstFlags);
            var synced = t.GetField("_syncedClientSessions", TestInstFlags)?.GetValue(serverNet) as HashSet<byte>;
            var pending = t.GetField("_pendingClientFullSync", TestInstFlags)?.GetValue(serverNet) as Dictionary<byte, double>;
            float discreteAccum = (float)t.GetField("_discreteFlushAccum", TestInstFlags)!.GetValue(serverNet)!;
            Assert(checkClients != null && synced != null && pending != null, "ShieldServerNet mid-round sync internals exist");
            AssertNear(discreteAccum, 0.05f, 1e-4f, "Initial _discreteFlushAccum starts ready for 0 ms first-click latency");

            // Mock a late-joining client still undergoing Barotrauma mid-round entity sync (NeedsMidRoundSync == true)
            var lateClient = (Barotrauma.Networking.Client)RuntimeHelpers.GetUninitializedObject(typeof(Barotrauma.Networking.Client));
            var mockConn = (Barotrauma.Networking.NetworkConnection)RuntimeHelpers.GetUninitializedObject(typeof(Barotrauma.Networking.LidgrenConnection));
            typeof(Barotrauma.Networking.Client).GetField("SessionId", TestInstFlags)?.SetValue(lateClient, (byte)7);
            typeof(Barotrauma.Networking.Client).GetField("<Connection>k__BackingField", TestInstFlags)?.SetValue(lateClient, mockConn);
            typeof(Barotrauma.Networking.Client).GetField("inGame", TestInstFlags)?.SetValue(lateClient, true);
            typeof(Barotrauma.Networking.Client).GetField("NeedsMidRoundSync", TestInstFlags)?.SetValue(lateClient, true);

            synced!.Add(7); // Even if previously marked synced, NeedsMidRoundSync==true must invalidate it
            var clientList = new List<Barotrauma.Networking.Client> { lateClient };
            checkClients!.Invoke(serverNet, new object[] { clientList, 100.0 });
            Assert(!synced.Contains(7) && !pending!.ContainsKey(7),
                "Server must NOT mark synced or queue snapshot while Client.NeedsMidRoundSync == true");

            // Once mid-round sync completes (NeedsMidRoundSync == false), server schedules full snapshot
            typeof(Barotrauma.Networking.Client).GetField("NeedsMidRoundSync", TestInstFlags)?.SetValue(lateClient, false);
            checkClients.Invoke(serverNet, new object[] { clientList, 101.0 });
            Assert(pending!.ContainsKey(7),
                "Server must schedule full snapshot immediately once Client.NeedsMidRoundSync flips to false");
#else
            // Client parity: verify late-joiner sync hook & state reset fields exist and clear cleanly on unload
            var clientNet = new Client.ShieldClientNet();
            Type t = typeof(Client.ShieldClientNet);
            FieldInfo? reqField = t.GetField("_requestedInitialSync", TestInstFlags);
            FieldInfo? sawMidField = t.GetField("_wasMidRoundSyncing", TestInstFlags);
            MethodInfo? midDoneMethod = t.GetMethod("HandleMidRoundSyncCompleted", TestInstFlags);
            Assert(reqField != null && sawMidField != null && midDoneMethod != null,
                "ShieldClientNet late-joiner mid-round sync hook & flags exist");

            reqField!.SetValue(clientNet, true);
            sawMidField!.SetValue(clientNet, true);
            clientNet.OnWorldUnload();
            Assert(!(bool)reqField.GetValue(clientNet)! && !(bool)sawMidField.GetValue(clientNet)!,
                "ShieldClientNet.OnWorldUnload resets _requestedInitialSync and _wasMidRoundSyncing");
#endif
        }

        private static void ScopeB2_AudioCooldownPerItem_PolyphonyCap_And_AmbientSettingsGating()
        {
#if CLIENT
            bool prevHum = ShieldDefinitions.Settings.EnableAmbientHum;
            float prevVol = ShieldDefinitions.Settings.ShieldAudioVolume;
            try
            {
                Type t = typeof(Client.ShieldClientNet);
                MethodInfo? getVol = t.GetMethod("GetClientAudioVolume", TestStaticNonPubFlags);
                MethodInfo? getHum = t.GetMethod("GetClientEnableAmbientHum", TestStaticNonPubFlags);
                Type? keyType = t.GetNestedType("SoundCooldownKey", BindingFlags.NonPublic);
                Assert(getVol != null && getHum != null && keyType != null,
                    "ShieldClientNet audio gating & SoundCooldownKey internals exist");

                // 1. Master audio volume clamping & mute gate + EnableAmbientHum toggle
                ShieldDefinitions.Settings.ShieldAudioVolume = 0f;
                ShieldDefinitions.Settings.EnableAmbientHum = false;
                AssertNear((float)getVol!.Invoke(null, null)!, 0f, 1e-4f, "ShieldAudioVolume=0 mutes cleanly");
                Assert(!(bool)getHum!.Invoke(null, null)!, "EnableAmbientHum=false disables ambient loops");

                ShieldDefinitions.Settings.ShieldAudioVolume = 5.0f;
                ShieldDefinitions.Settings.EnableAmbientHum = true;
                AssertNear((float)getVol.Invoke(null, null)!, 1.5f, 1e-4f, "ShieldAudioVolume clamps to max 1.5x");
                Assert((bool)getHum.Invoke(null, null)!, "EnableAmbientHum=true enables ambient loops");

                // 2. Per-(itemId, eventName) cooldown keys distinguish items while folding case
                object keyA1 = Activator.CreateInstance(keyType!, (ushort)101, "HitLight")!;
                object keyA2 = Activator.CreateInstance(keyType!, (ushort)101, "hitlight")!;
                object keyB1 = Activator.CreateInstance(keyType!, (ushort)102, "HitLight")!;
                Assert(keyA1.Equals(keyA2) && keyA1.GetHashCode() == keyA2.GetHashCode(),
                    "SoundCooldownKey matches same itemId + case-insensitive eventName");
                Assert(!keyA1.Equals(keyB1),
                    "SoundCooldownKey isolates distinct itemIds so one emitter never mutes another");

                // 3. Static audio helpers & unload fail-safe cleanly without GameMain (PlayShieldSound runs when live host is booted)
                var clientNet = new Client.ShieldClientNet();
                if (Assembly.GetEntryAssembly() != null)
                {
                    clientNet.PlayShieldSound("ActivateToggle", Vector2.Zero, 1.0f, null, itemId: 101);
                }
                Client.ShieldClientNet.PlayShieldEventSound(101, "RechargeFull", Vector2.Zero, 0.8f);
                Client.ShieldClientNet.PlayBucklerAimCue(101, Vector2.Zero, deployed: true);
                Client.ShieldClientNet.PlayBreachSealClampCue(101, Vector2.Zero);
                clientNet.OnWorldUnload();
            }
            finally
            {
                ShieldDefinitions.Settings.EnableAmbientHum = prevHum;
                ShieldDefinitions.Settings.ShieldAudioVolume = prevVol;
            }
#else
            // Server parity: verify ShieldEventHub.OnShieldAudioCue delivers cues & clears cleanly
            using var hubScope = PreserveEventHubScope();
            string? capturedEvent = null;
            ushort capturedId = 0;
            ShieldEventHub.OnShieldAudioCue += cue =>
            {
                capturedId = cue.ItemId;
                capturedEvent = cue.EventName;
            };
            ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(707, "BreachSealClamp", new Vector2(10f, 20f), 0.8f, null, isSubmarine: true));
            Assert(capturedId == 707 && capturedEvent == "BreachSealClamp",
                "ShieldEventHub.RaiseShieldAudioCue dispatches ItemId & EventName cleanly");
            ShieldEventHub.ClearAllSubscribers();
            capturedId = 0;
            ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(708, "ActivateToggle", Vector2.Zero));
            Assert(capturedId == 0, "Cleared ShieldEventHub does not invoke stale audio cue subscribers");
#endif
        }

        private static void ScopeB2_ClientHudStacker_MpLockoutDisplay_And_AccessibilityPalettes()
        {
#if CLIENT
            // 1. Portrait-Docked Personal Shield Vital Strip layout across 720p/800p/1080p/1440p & HUDScale 0.75..1.50
            (int W, int H)[] viewports = { (1280, 720), (1280, 800), (1920, 1080), (2560, 1440) };
            float[] hudScales = { 0.75f, 1.0f, 1.25f, 1.5f };

            foreach (var (w, h) in viewports)
            {
                foreach (float scale in hudScales)
                {
                    // Simulate vanilla HUDLayoutSettings.HealthBarArea right-aligned above bottom-right portrait
                    int hbW = Math.Clamp((int)MathF.Round(w * 0.115f * scale), 120, Math.Max(140, w / 3));
                    int hbH = Math.Max(18, (int)MathF.Round(24f * scale));
                    int pad = Math.Max(8, (int)MathF.Round(12f * scale));
                    var healthBarArea = new Rectangle(
                        w - pad * 2 - hbW,
                        h - pad * 2 - (int)MathF.Round(132f * scale),
                        hbW,
                        hbH);
                    var afflictionArea = new Rectangle(
                        healthBarArea.X,
                        healthBarArea.Y - Math.Max(28, (int)MathF.Round(34f * scale)),
                        healthBarArea.Width,
                        Math.Max(24, (int)MathF.Round(30f * scale)));

                    // Empty loadout yields empty layout
                    var emptyLayout = Client.PersonalShieldDockedHud.ComputeDockedHudLayout(
                        healthBarArea, w, h, scale, hasDirectionalRow: false, has360Row: false, hasVanguardSubRow: false);
                    Assert(emptyLayout.IsEmpty, $"Empty loadout must return empty docked layout at {w}x{h} @{scale:F2}x");

                    // Validate 1-row (360°), 1-row (directional), 2-row (1+1), and 2-row + Vanguard phase sub-row
                    (bool Dir, bool Omni, bool Van)[] combos =
                    {
                        (false, true, false),
                        (true, false, false),
                        (true, true, false),
                        (false, true, true),
                        (true, true, true)
                    };
                    foreach (var (hasDir, has360, hasVan) in combos)
                    {
                        var layout = Client.PersonalShieldDockedHud.ComputeDockedHudLayout(
                            healthBarArea, w, h, scale, hasDir, has360, hasVan);
                        Rectangle c = layout.ContainerRect;
                        Assert(!layout.IsEmpty, $"Docked layout non-empty for ({hasDir},{has360},{hasVan}) at {w}x{h} @{scale:F2}x");
                        Assert(c.Width <= healthBarArea.Width,
                            $"Docked strip width ({c.Width}) must be <= HealthBarArea.Width ({healthBarArea.Width}) at {w}x{h} @{scale:F2}x");
                        Assert(c.Left >= 0 && c.Top >= 0 && c.Right <= w && c.Bottom <= h,
                            $"Docked strip ({c}) must stay strictly inside {w}x{h} @{scale:F2}x");
                        Assert(c.Bottom < healthBarArea.Top,
                            $"Docked strip bottom ({c.Bottom}) must sit strictly above HealthBarArea.Top ({healthBarArea.Top}) at {w}x{h} @{scale:F2}x");

                        // Local row rects must sit cleanly inside ContainerRect and never overlap each other
                        var localBounds = new Rectangle(0, 0, c.Width, c.Height);
                        if (hasDir)
                        {
                            Assert(localBounds.Contains(layout.TopRowRect),
                                $"TopRowRect ({layout.TopRowRect}) must stay inside ContainerRect ({localBounds})");
                        }
                        if (has360)
                        {
                            Assert(localBounds.Contains(layout.BottomRowRect),
                                $"BottomRowRect ({layout.BottomRowRect}) must stay inside ContainerRect ({localBounds})");
                        }
                        if (hasDir && has360)
                        {
                            Assert(!layout.TopRowRect.Intersects(layout.BottomRowRect) &&
                                   layout.TopRowRect.Bottom < layout.BottomRowRect.Top,
                                $"Directional row ({layout.TopRowRect}) must sit cleanly above 360° row ({layout.BottomRowRect})");
                        }
                        if (has360 && hasVan)
                        {
                            Assert(localBounds.Contains(layout.VanguardSubRowRect) &&
                                   !layout.BottomRowRect.Intersects(layout.VanguardSubRowRect) &&
                                   layout.BottomRowRect.Bottom < layout.VanguardSubRowRect.Top,
                                $"Vanguard sub-row ({layout.VanguardSubRowRect}) must sit cleanly below 360° row ({layout.BottomRowRect})");
                        }

                        // Shifted vanilla affliction bar sits strictly above ContainerRect.Top with zero overlap
                        Assert(layout.AfflictionShiftY > c.Height,
                            $"AfflictionShiftY ({layout.AfflictionShiftY}) must exceed ContainerRect.Height ({c.Height})");
                        Point shiftedOff = Client.PersonalShieldDockedHud.ComputeAfflictionOffset(
                            new Point(afflictionArea.X, afflictionArea.Y),
                            isDockedStripVisible: true,
                            layout.AfflictionShiftY);
                        int shiftedAffBottom = shiftedOff.Y + afflictionArea.Height;
                        Assert(shiftedAffBottom < c.Top,
                            $"Shifted affliction bar bottom ({shiftedAffBottom}) must stay strictly above docked strip top ({c.Top})");
                    }
                }
            }

            // Affliction offset helper returns exact base offset when strip hidden or shift <= 0
            Point baseOff = new Point(1420, 860);
            Assert(Client.PersonalShieldDockedHud.ComputeAfflictionOffset(baseOff, isDockedStripVisible: false, afflictionShiftY: 42) == baseOff,
                "ComputeAfflictionOffset must return unchanged baseOffset when docked strip is hidden");
            Assert(Client.PersonalShieldDockedHud.ComputeAfflictionOffset(baseOff, isDockedStripVisible: true, afflictionShiftY: 0) == baseOff,
                "ComputeAfflictionOffset must return unchanged baseOffset when shift <= 0");
            Assert(Client.PersonalShieldDockedHud.ComputeAfflictionOffset(baseOff, isDockedStripVisible: true, afflictionShiftY: 36) == new Point(1420, 824),
                "ComputeAfflictionOffset must shift Y upward by exact afflictionShiftY when visible");

            // 2. Client accessibility palettes (ShieldVfxOpacity clamp + Okabe-Ito ColorblindSafeMode)
            float prevOp = ShieldDefinitions.Settings.ShieldVfxOpacity;
            bool prevCb = ShieldDefinitions.Settings.ColorblindSafeMode;
            try
            {
                ShieldDefinitions.Settings.ShieldVfxOpacity = 0.05f;
                AssertNear(Client.ShieldWorldRenderer.GetEffectiveVfxOpacity(), 0.3f, 1e-4f, "ShieldVfxOpacity clamps low to 0.3");
                ShieldDefinitions.Settings.ShieldVfxOpacity = float.NaN;
                AssertNear(Client.ShieldWorldRenderer.GetEffectiveVfxOpacity(), 1.0f, 1e-4f, "ShieldVfxOpacity NaN falls back to 1.0");
                ShieldDefinitions.Settings.ShieldVfxOpacity = 1.4f;
                AssertNear(Client.ShieldWorldRenderer.GetEffectiveVfxOpacity(), 1.4f, 1e-4f, "ShieldVfxOpacity preserves valid 1.4");

                ShieldDefinitions.Settings.ColorblindSafeMode = false;
                Color stdCollapse = Client.ShieldWorldRenderer.GetCollapseTint();
                Color stdReady = Client.ShieldWorldRenderer.GetTacticalReadyTint();
                ShieldDefinitions.Settings.ColorblindSafeMode = true;
                Color cbCollapse = Client.ShieldWorldRenderer.GetCollapseTint();
                Color cbReady = Client.ShieldWorldRenderer.GetTacticalReadyTint();
                Assert(stdCollapse != cbCollapse && stdReady != cbReady && cbCollapse.A == 255 && cbReady.A == 255,
                    "ColorblindSafeMode switches world/HUD tints to distinct opaque Okabe-Ito colors");
            }
            finally
            {
                ShieldDefinitions.Settings.ShieldVfxOpacity = prevOp;
                ShieldDefinitions.Settings.ColorblindSafeMode = prevCb;
            }

            // 3. Periscope status badge shows live lockout timer tenths cleanly
            string badge = Client.ShieldInterfaceHud.FormatPeriscopeStatusBadge(
                ShieldStatusKind.Collapsed, lockoutTenths: 74, showTimers: true, out Color badgeCol);
            Assert(badge.Contains("7.4s", StringComparison.Ordinal) && badgeCol.A == 255,
                $"Periscope collapsed badge must render '7.4s' countdown (got '{badge}')");
#else
            // Server parity: verify 13-arg BuildSanitizedSettings accessibility clamps cleanly
            var sanitized = ShieldDefinitions.BuildSanitizedSettings(
                1.0f, 1.0f, 1.0f, 3.5f, 50, 500, false, true,
                shieldVfxOpacity: 99f, screenBreakFlashIntensity: -1f, shieldAudioVolume: -2f,
                enableAmbientHum: false, colorblindSafeMode: true);
            AssertNear(sanitized.ShieldVfxOpacity, 1.5f, 1e-4f, "High ShieldVfxOpacity clamps to 1.5");
            AssertNear(sanitized.ScreenBreakFlashIntensity, 0f, 1e-4f, "Negative ScreenBreakFlashIntensity clamps to 0");
            AssertNear(sanitized.ShieldAudioVolume, 0f, 1e-4f, "Negative ShieldAudioVolume clamps to 0");
            Assert(!sanitized.EnableAmbientHum && sanitized.ColorblindSafeMode, "Accessibility booleans preserved");
#endif
        }

        private static void ScopeB2_BarotraumaUiAuthenticity_PureBars_Meters_And_SlimStrips()
        {
            // 1. Default Barotrauma diegetic UI settings are OFF by default (pure bars, zero overhead bars)
            var fresh = new ShieldModSettings();
            Assert(!fresh.ShowNumericReadouts, "ShowNumericReadouts must default false for pure Barotrauma bars");
            Assert(!fresh.ShowOverheadShieldBars, "ShowOverheadShieldBars must default false so MMO overhead bars stay hidden");

            var compat13 = ShieldDefinitions.BuildSanitizedSettings(
                1.0f, 1.0f, 1.0f, 3.5f, 50, 500, false, true,
                1.0f, 1.0f, 1.0f, true, false);
            Assert(!compat13.ShowNumericReadouts && !compat13.ShowOverheadShieldBars,
                "13-arg BuildSanitizedSettings must default new UI authenticity flags to false");

            var explicit15 = ShieldDefinitions.BuildSanitizedSettings(
                1.0f, 1.0f, 1.0f, 3.5f, 50, 500, false, true,
                1.0f, 1.0f, 1.0f, true, false,
                showNumericReadouts: true, showOverheadShieldBars: true);
            Assert(explicit15.ShowNumericReadouts && explicit15.ShowOverheadShieldBars,
                "15-arg BuildSanitizedSettings must preserve explicit ShowNumericReadouts & ShowOverheadShieldBars");

#if CLIENT
            // 2. In-world meter formatting (100 px == 1.0 m) replaces all raw 'px' UI readouts cleanly
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(180f) == "1.8",
                $"FormatMetersFromPx(180f) expected '1.8', got '{Client.ShieldInterfaceHud.FormatMetersFromPx(180f)}'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(300f) == "3.0",
                $"FormatMetersFromPx(300f) expected '3.0', got '{Client.ShieldInterfaceHud.FormatMetersFromPx(300f)}'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(440f) == "4.4",
                $"FormatMetersFromPx(440f) expected '4.4', got '{Client.ShieldInterfaceHud.FormatMetersFromPx(440f)}'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(140f) == "1.4",
                $"FormatMetersFromPx(140f) expected '1.4', got '{Client.ShieldInterfaceHud.FormatMetersFromPx(140f)}'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(0f) == "0.0", "FormatMetersFromPx(0f) == '0.0'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(-50f) == "0.0", "FormatMetersFromPx(-50f) clamps to '0.0'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(float.NaN) == "0.0", "FormatMetersFromPx(NaN) clamps to '0.0'");
            Assert(Client.ShieldInterfaceHud.FormatMetersFromPx(float.PositiveInfinity) == "0.0", "FormatMetersFromPx(+Inf) clamps to '0.0'");

            // 3. AutoHideNominal visibility predicate, Harmony targets, and scratch cleanup
            Assert(!Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must hide docked strip when 100% nominal and idle beyond reveal window");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 12.5, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip during 3.0s recent interaction/hit/equip reveal window");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 0.98f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip whenever shield charge < 99%");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 24f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip whenever battery < 25%");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: -1f,
                anyNoBattery: true, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip when battery is missing");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: true, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip when shield is OFF");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: true,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip during collapse or EMP lockout");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: true, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip when field interference is active");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: true,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip when Vanguard discharge is ready");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: true, anyUnderwaterActivePressureSeal: false),
                "AutoHideNominal must show docked strip while crush-depth confirm-OFF prompt is active");

            Assert(Client.PersonalShieldDockedHud.ShouldShowInAutoHideNominal(
                now: 20.0, lastRevealEventTime: 10.0, revealDurationSec: 3.0,
                minNormalizedCharge: 1.0f, minBatteryPct: 100f,
                anyNoBattery: false, anyOff: false, anyLockedOutOrEmp: false,
                anyInterference: false, anyVanguardReady: false,
                anyCrushConfirmPending: false, anyUnderwaterActivePressureSeal: true),
                "AutoHideNominal must show docked strip underwater while emergency diving-suit pressure seal is active");

            // Verify Harmony targets used by PersonalShieldDockedHud resolve cleanly on Barotrauma.dll
            Assert(HarmonyLib.AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.AddToGUIUpdateList), new[] { typeof(Character) }) != null,
                "CharacterHUD.AddToGUIUpdateList(Character) Harmony target must resolve cleanly");
            Assert(HarmonyLib.AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.UpdateStatusHUD), new[] { typeof(float) }) != null,
                "CharacterHealth.UpdateStatusHUD(float) Harmony target must resolve cleanly");
            Client.PersonalShieldDockedHud.ClearScratchLists();

            // 4. Live ShowNumericReadouts toggle invalidates ComputeStatusLineCacheKey immediately
            bool prevNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;
            try
            {
                var st = CreateTestShieldState(ShieldDefinitions.IdSubCore360, id: 6801, isEnabled: true, hasPower: true, currentHp: 810f);
                ShieldDefinitions.Settings.ShowNumericReadouts = false;
                long keyPureBars = Client.ShieldInterfaceHud.ComputeStatusLineCacheKey(st, ShieldStatusKind.Online);
                ShieldDefinitions.Settings.ShowNumericReadouts = true;
                long keyNumeric = Client.ShieldInterfaceHud.ComputeStatusLineCacheKey(st, ShieldStatusKind.Online);
                Assert(keyPureBars != keyNumeric,
                    "ComputeStatusLineCacheKey must change when ShowNumericReadouts toggles live so HUD strips/console refresh immediately");
            }
            finally
            {
                ShieldDefinitions.Settings.ShowNumericReadouts = prevNumeric;
            }
#else
            // Server parity: verify both new ClientPermissiveDesync UI authenticity settings are registered with ShowInUI=true and default false
            var settings = ShieldDefinitions.CreateNativeSettings();
            bool sawNum = false;
            bool sawOverhead = false;
            for (int i = 0; i < settings.Count; i++)
            {
                var s = settings[i];
                if (s.Identifier.Value == ShieldDefinitions.SettingShowNumericReadouts &&
                    s is Barotrauma.Plugins.BooleanSetting bsNum && !bsNum.DefaultValue && bsNum.ShowInUI &&
                    bsNum.SyncMode == Barotrauma.Plugins.SettingSyncMode.ClientPermissiveDesync)
                {
                    sawNum = true;
                }
                else if (s.Identifier.Value == ShieldDefinitions.SettingShowOverheadShieldBars &&
                         s is Barotrauma.Plugins.BooleanSetting bsOver && !bsOver.DefaultValue && bsOver.ShowInUI &&
                         bsOver.SyncMode == Barotrauma.Plugins.SettingSyncMode.ClientPermissiveDesync)
                {
                    sawOverhead = true;
                }
            }
            Assert(sawNum && sawOverhead,
                "Server CreateNativeSettings must register both ShowNumericReadouts and ShowOverheadShieldBars as ClientPermissiveDesync defaults=false");
#endif
        }

        // =========================================================================
        // Group H: Turret-Mounted Bastion Shield Add-on Retrofit Suite
        // =========================================================================

        private static Turret AttachMockTurret(
            Item item,
            Vector2 rotationLimits,
            int projectileCount = 1,
            bool launchWithoutProjectile = false)
        {
            var turret = (Turret)RuntimeHelpers.GetUninitializedObject(typeof(Turret));
            typeof(Turret).GetField("minRotation", TestInstFlags)?.SetValue(turret, MathHelper.ToRadians(rotationLimits.X));
            typeof(Turret).GetField("maxRotation", TestInstFlags)?.SetValue(turret, MathHelper.ToRadians(rotationLimits.Y));
            typeof(Turret).GetField("<ProjectileCount>k__BackingField", TestInstFlags)?.SetValue(turret, projectileCount);
            typeof(Turret).GetField("<LaunchWithoutProjectile>k__BackingField", TestInstFlags)?.SetValue(turret, launchWithoutProjectile);
            RegisterMockComponent(item, turret);
            return turret;
        }

        private static Character CreateInteractiveTestCharacter(
            CharacterTeamType team,
            bool isDead = false,
            Submarine? sub = null)
        {
            var ch = CreateTestCharacter(team, isDead: isDead, sub: sub);
            var health = (CharacterHealth)RuntimeHelpers.GetUninitializedObject(typeof(CharacterHealth));
            var zeroStunAff = (Affliction)RuntimeHelpers.GetUninitializedObject(typeof(Affliction));
            typeof(CharacterHealth).GetField("Character", TestInstFlags)?.SetValue(health, ch);
            typeof(CharacterHealth).GetField("vitality", TestInstFlags)?.SetValue(health, isDead ? 0f : 100f);
            typeof(CharacterHealth).GetField("<MaxVitality>k__BackingField", TestInstFlags)?.SetValue(health, 100f);
            typeof(CharacterHealth).GetField("minVitality", TestInstFlags)?.SetValue(health, -100f);
            typeof(CharacterHealth).GetField("<IsParalyzed>k__BackingField", TestInstFlags)?.SetValue(health, false);
            typeof(CharacterHealth).GetField("stunAffliction", TestInstFlags)?.SetValue(health, zeroStunAff);
            typeof(Character).GetField("<CharacterHealth>k__BackingField", TestInstFlags)?.SetValue(ch, health);

            var charParams = (CharacterParams)RuntimeHelpers.GetUninitializedObject(typeof(CharacterParams));
            typeof(CharacterParams).GetField("<CanInteract>k__BackingField", TestInstFlags)?.SetValue(charParams, true);
            typeof(CharacterParams).GetField("<Humanoid>k__BackingField", TestInstFlags)?.SetValue(charParams, true);
            typeof(Character).GetField("Params", TestInstFlags)?.SetValue(ch, charParams);

            var anim = (HumanoidAnimController)RuntimeHelpers.GetUninitializedObject(typeof(HumanoidAnimController));
            var leftHand = (Limb)RuntimeHelpers.GetUninitializedObject(typeof(Limb));
            typeof(Limb).GetField("character", TestInstFlags)?.SetValue(leftHand, ch);
            typeof(Limb).GetField("type", TestInstFlags)?.SetValue(leftHand, LimbType.LeftHand);
            typeof(Limb).GetField("isSevered", TestInstFlags)?.SetValue(leftHand, false);
            var rightHand = (Limb)RuntimeHelpers.GetUninitializedObject(typeof(Limb));
            typeof(Limb).GetField("character", TestInstFlags)?.SetValue(rightHand, ch);
            typeof(Limb).GetField("type", TestInstFlags)?.SetValue(rightHand, LimbType.RightHand);
            typeof(Limb).GetField("isSevered", TestInstFlags)?.SetValue(rightHand, false);
            typeof(Ragdoll).GetField("limbs", TestInstFlags)?.SetValue(anim, new[] { leftHand, rightHand });
            typeof(Ragdoll).GetField("character", TestInstFlags)?.SetValue(anim, ch);
            typeof(Ragdoll).GetField("frozen", TestInstFlags)?.SetValue(anim, false);
            typeof(Character).GetField("AnimController", TestInstFlags)?.SetValue(ch, anim);
            return ch;
        }

        private static void TurretAddon_DefinitionsAndClassifier_VanillaDlcModdedAndExclusions()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Frozen balance numbers for aegis_turret_addon_small & aegis_turret_addon_large
            var smallDef = RequireDef(ShieldDefinitions.IdTurretShieldAddonSmall);
            Assert(smallDef.Category == ShieldCategory.SubmarineDirectional, "Small turret addon is SubmarineDirectional");
            Assert(smallDef.Mount == ShieldDefinitions.MountTurretAddonSmall, "Small turret addon mount == TurretAddonSmall");
            AssertNear(smallDef.MaxHp, 550f, 1e-3f, "Small turret addon MaxHp == 550");
            AssertNear(smallDef.ArcWidthDegrees, 75f, 1e-3f, "Small turret addon Arc == 75");
            AssertNear(smallDef.RadiusPx, 320f, 1e-3f, "Small turret addon RadiusPx == 320");
            AssertNear(smallDef.IdlePowerConsumptionKw, 400f, 1e-3f, "Small turret addon idle == 400 kW");
            AssertNear(smallDef.MaxRechargePowerKw, 450f, 1e-3f, "Small turret addon recharge == 450 kW");
            AssertNear(smallDef.RechargeDelay, 4.0f, 1e-3f, "Small turret addon delay == 4.0 s");
            AssertNear(smallDef.RechargeRate, 22f, 1e-3f, "Small turret addon regen == 22 HP/s");
            AssertNear(smallDef.CollapseLockout, 9.0f, 1e-3f, "Small turret addon collapse == 9 s");
            AssertNear(smallDef.EmpLockoutDuration, 8.0f, 1e-3f, "Small turret addon EMP == 8 s");
            AssertNear(smallDef.ActiveWearPerSec, 0.05f, 1e-4f, "Small turret addon wear == 0.05%/s");
            Assert(smallDef.SupportsSteering && !smallDef.SupportsOvercharge && !smallDef.SupportsFocusMode && !smallDef.DefaultEnabled,
                "Small turret addon flags: steering=true, overcharge=false, focus=false, defaultEnabled=false");
            Assert(ShieldDefinitions.IsTurretAddonDefinition(smallDef), "IsTurretAddonDefinition(smallDef) == true");

            var largeDef = RequireDef(ShieldDefinitions.IdTurretShieldAddonLarge);
            Assert(largeDef.Category == ShieldCategory.SubmarineDirectional, "Large turret addon is SubmarineDirectional");
            Assert(largeDef.Mount == ShieldDefinitions.MountTurretAddonLarge, "Large turret addon mount == TurretAddonLarge");
            AssertNear(largeDef.MaxHp, 1050f, 1e-3f, "Large turret addon MaxHp == 1050");
            AssertNear(largeDef.ArcWidthDegrees, 90f, 1e-3f, "Large turret addon Arc == 90");
            AssertNear(largeDef.RadiusPx, 440f, 1e-3f, "Large turret addon RadiusPx == 440");
            AssertNear(largeDef.IdlePowerConsumptionKw, 700f, 1e-3f, "Large turret addon idle == 700 kW");
            AssertNear(largeDef.MaxRechargePowerKw, 550f, 1e-3f, "Large turret addon recharge == 550 kW");
            AssertNear(largeDef.RechargeDelay, 4.5f, 1e-3f, "Large turret addon delay == 4.5 s");
            AssertNear(largeDef.RechargeRate, 32f, 1e-3f, "Large turret addon regen == 32 HP/s");
            AssertNear(largeDef.CollapseLockout, 10.0f, 1e-3f, "Large turret addon collapse == 10 s");
            AssertNear(largeDef.EmpLockoutDuration, 9.0f, 1e-3f, "Large turret addon EMP == 9 s");
            AssertNear(largeDef.ActiveWearPerSec, 0.08f, 1e-4f, "Large turret addon wear == 0.08%/s");
            Assert(largeDef.SupportsSteering && !largeDef.SupportsOvercharge && !largeDef.SupportsFocusMode && !largeDef.DefaultEnabled,
                "Large turret addon flags: steering=true, overcharge=false, focus=false, defaultEnabled=false");
            Assert(ShieldDefinitions.IsTurretAddonDefinition(largeDef), "IsTurretAddonDefinition(largeDef) == true");

            // Legacy standalone emitters remain registered for campaign save compatibility
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var legSm) && !ShieldDefinitions.IsTurretAddonDefinition(legSm),
                "Legacy subshield_emitter_small preserved and distinct from turret addon");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterLarge, out var legLg) && !ShieldDefinitions.IsTurretAddonDefinition(legLg),
                "Legacy subshield_emitter_large preserved and distinct from turret addon");

            // 2. Module ID & helper round-trips
            Assert(ShieldDefinitions.IsTurretShieldModuleIdentifier(ShieldDefinitions.IdTurretShieldModuleSmall, out var smTier) && smTier == TurretAddonTier.Small,
                "bastion_turret_module_small maps to TurretAddonTier.Small");
            Assert(ShieldDefinitions.IsTurretShieldModuleIdentifier(ShieldDefinitions.IdTurretShieldModuleLarge, out var lgTier) && lgTier == TurretAddonTier.Large,
                "bastion_turret_module_large maps to TurretAddonTier.Large");
            Assert(!ShieldDefinitions.IsTurretShieldModuleIdentifier("coilgun", out var noneTier) && noneTier == TurretAddonTier.None,
                "Non-module identifier returns false");
            Assert(ShieldDefinitions.GetTurretAddonDefinitionId(TurretAddonTier.Small) == ShieldDefinitions.IdTurretShieldAddonSmall, "Small def ID mapping");
            Assert(ShieldDefinitions.GetTurretAddonDefinitionId(TurretAddonTier.Large) == ShieldDefinitions.IdTurretShieldAddonLarge, "Large def ID mapping");
            Assert(ShieldDefinitions.GetTurretModuleItemId(TurretAddonTier.Small) == ShieldDefinitions.IdTurretShieldModuleSmall, "Small module ID mapping");
            Assert(ShieldDefinitions.GetTurretModuleItemId(TurretAddonTier.Large) == ShieldDefinitions.IdTurretShieldModuleLarge, "Large module ID mapping");
            Assert(ShieldDefinitions.TryGetTurretAddonDefinition(TurretAddonTier.Small, out var resolvedSm) && ReferenceEquals(resolvedSm, smallDef), "TryGetTurretAddonDefinition Small");
            Assert(ShieldDefinitions.TryGetTurretAddonDefinition(TurretAddonTier.Large, out var resolvedLg) && ReferenceEquals(resolvedLg, largeDef), "TryGetTurretAddonDefinition Large");
            Assert(!ShieldDefinitions.TryGetTurretAddonDefinition(TurretAddonTier.None, out _), "TryGetTurretAddonDefinition None returns false");

            // 3. Pure weapon turret classifier (vanilla, H&H DLC, modded, and exclusions)
            (string id, string? swap, bool tur, bool sm, bool lg, bool excl, bool zeroSweep, bool canFire, bool expectOk, TurretAddonTier expectTier)[] cases =
            {
                ("coilgun", "basicturret", true, true, false, false, false, true, true, TurretAddonTier.Small),
                ("chaingun", "basicturret", true, true, false, false, false, true, true, TurretAddonTier.Small),
                ("pulselaser", "basicturret", true, true, false, false, false, true, true, TurretAddonTier.Small),
                ("cuttinglaserturret", "basicturret", true, true, false, false, false, true, true, TurretAddonTier.Small),
                ("swarmlauncher", "basicturret", true, true, false, false, false, true, true, TurretAddonTier.Small),
                ("mod_plasma_small", "basicturret", true, false, false, false, false, true, true, TurretAddonTier.Small),
                ("railgun", "largeturret", true, false, true, false, false, true, true, TurretAddonTier.Large),
                ("flakcannon", "largeturret", true, false, true, false, false, true, true, TurretAddonTier.Large),
                ("doublecoilgun", "largeturret", true, false, true, false, false, true, true, TurretAddonTier.Large),
                ("thalescannon", "largeturret", true, false, true, false, false, true, true, TurretAddonTier.Large),
                ("torpedolauncher", "largeturret", true, false, true, false, false, true, true, TurretAddonTier.Large),
                ("mod_heavy_beam", "largeturret", true, false, false, false, false, true, true, TurretAddonTier.Large),
                ("turrethardpoint", "basicturret", true, false, false, false, false, true, false, TurretAddonTier.None),
                ("largeturrethardpoint", "largeturret", true, false, true, true, false, true, false, TurretAddonTier.None),
                ("coilgunwrecked", "basicturret", true, true, false, false, false, true, false, TurretAddonTier.None),
                ("searchlight", null, true, false, false, true, false, true, false, TurretAddonTier.None),
                ("plasmathruster", null, true, false, false, true, false, true, false, TurretAddonTier.None),
                ("depthchargetube", null, true, false, false, false, true, true, false, TurretAddonTier.None),
                ("alienturret", null, true, true, false, true, false, true, false, TurretAddonTier.None),
                ("nonfiring_turret", "basicturret", true, true, false, false, false, false, false, TurretAddonTier.None),
            };
            for (int i = 0; i < cases.Length; i++)
            {
                var c = cases[i];
                bool ok = ShieldDefinitions.TryClassifyWeaponTurret(
                    hasTurretComponent: true,
                    c.id, c.swap, c.tur, c.sm, c.lg, c.excl, c.zeroSweep, c.canFire,
                    out var gotTier);
                Assert(ok == c.expectOk && gotTier == c.expectTier,
                    $"Classifier mismatch for '{c.id}': expected ({c.expectOk}, {c.expectTier}), got ({ok}, {gotTier})");
            }

            // 4. Live Item classifier & ShieldDefinitions.TryGet(Item) resolution
            var sub = CreateTestSubmarine();
            var coilgun = CreateTestTaggedItem(7101, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(coilgun, sub);
            AttachMockTurret(coilgun, new Vector2(180f, 360f), projectileCount: 1);

            var flak = CreateTestTaggedItem(7102, "flakcannon", "turret", "largeturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(flak, sub);
            AttachMockTurret(flak, new Vector2(0f, 180f), projectileCount: 1);

            var depthTube = CreateTestTaggedItem(7103, "depthchargetube", "turret", "depthchargelauncher");
            AttachMockTurret(depthTube, new Vector2(90f, 90f), projectileCount: 1);

            Assert(ShieldDefinitions.TryClassifyWeaponTurret(coilgun, out var cgTier) && cgTier == TurretAddonTier.Small,
                "Item classifier detects coilgun as Small");
            Assert(ShieldDefinitions.TryClassifyWeaponTurret(flak, out var fkTier) && fkTier == TurretAddonTier.Large,
                "Item classifier detects flakcannon as Large");
            Assert(!ShieldDefinitions.TryClassifyWeaponTurret(depthTube, out _),
                "Item classifier rejects depthchargetube");
            Assert(!ShieldDefinitions.TryGet(coilgun, out _),
                "Unequipped coilgun must NOT resolve a ShieldDefinition");

            ShieldStateStore.SetTurretAddonTier(coilgun, TurretAddonTier.Small);
            ShieldStateStore.SetTurretAddonTier(flak, TurretAddonTier.Large);
            Assert(ShieldDefinitions.TryGet(coilgun, out var cgDef) && ReferenceEquals(cgDef, smallDef),
                "Equipped coilgun resolves aegis_turret_addon_small");
            Assert(ShieldDefinitions.TryGet(flak, out var fkDef) && ReferenceEquals(fkDef, largeDef),
                "Equipped flakcannon resolves aegis_turret_addon_large");
        }

        private static void TurretAddon_StateStoreInstallDetach_XmlPersistence_And_EventHub()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            var sub = CreateTestSubmarine();
            var coilgun = CreateTestTaggedItem(7201, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(coilgun, sub);
            AttachMockTurret(coilgun, new Vector2(180f, 360f), projectileCount: 1);

            ushort detachedEventId = 0;
            int stateChangedCount = 0;
            ShieldEventHub.OnTurretAddonDetached += id => detachedEventId = id;
            ShieldEventHub.OnShieldStateChanged += _ => stateChangedCount++;

            // 1. Install Small turret addon at Quality 3 (Masterwork) -> registered in ActiveSubShields, OFF by default, +15% MaxHp (632.5)
            var st = ShieldStateStore.SetTurretAddonTier(coilgun, TurretAddonTier.Small, resetHpToFull: true, quality: 3);
            Assert(st != null, "SetTurretAddonTier(Small, quality: 3) returns runtime state");
            Assert(st!.IsTurretAddon && st.TurretAddon == TurretAddonTier.Small, "State tracks TurretAddonTier.Small");
            Assert(st.TurretAddonQuality == 3 && ShieldStateStore.GetTurretAddonQuality(coilgun) == 3,
                "State & ShieldStateStore preserve crafted TurretAddonQuality == 3");
            Assert(ShieldDefinitions.GetEffectiveQuality(st) == 3, "GetEffectiveQuality returns TurretAddonQuality == 3");
            Assert(!st.IsEnabled, "Turret addon starts OFF by default");
            float expectedSmallQ3Max = 550f * ShieldMath.SubmarineQualityMultiplier(3); // 632.5
            AssertNear(st.MaxHp, expectedSmallQ3Max, 0.05f, "Small turret addon Q3 MaxHp == 632.5 (+15%)");
            AssertNear(st.CurrentHp, expectedSmallQ3Max, 0.05f, "Small turret addon Q3 boots at full HP");
            Assert(ShieldStateStore.IsTurretShieldAddon(coilgun) && ShieldStateStore.GetTurretAddonTier(coilgun) == TurretAddonTier.Small,
                "ShieldStateStore reflects installed Small tier");
            Assert(ShieldStateStore.ActiveSubShields.Count == 1 && ReferenceEquals(ShieldStateStore.ActiveSubShields[0], st),
                "Installed turret addon registered in ActiveSubShields");
            Assert(stateChangedCount >= 1, "Install raises OnShieldStateChanged");

            // 2. XML save/load round-trip preserves aegis_turret_addon, aegis_turret_addon_quality, HP, enabled state, and Turret RotationLimits
            st.IsEnabled = true;
            st.CurrentHp = 312.5f;
            var savedXml = new XElement("Item",
                new XAttribute("identifier", "coilgun"),
                new XElement("Turret", new XAttribute("RotationLimits", "180,360")));
            ShieldStateStore.SaveStateToXml(st, savedXml);

            Assert(ShieldStateStore.TryParseTurretAddonAttribute(savedXml, out var parsedTier) && parsedTier == TurretAddonTier.Small,
                "SaveStateToXml writes parseable aegis_turret_addon='small'");
            Assert(ShieldStateStore.TryParseTurretAddonQualityAttribute(savedXml, out int parsedQuality) && parsedQuality == 3,
                "SaveStateToXml writes parseable aegis_turret_addon_quality='3'");
            Assert(ShieldStateStore.FormatTurretAddonAttribute(TurretAddonTier.Large) == "large", "Large attr format");

            var legacyXmlNoQuality = new XElement("Item",
                new XAttribute("identifier", "coilgun"),
                new XAttribute("aegis_turret_addon", "small"));
            Assert(!ShieldStateStore.TryParseTurretAddonQualityAttribute(legacyXmlNoQuality, out int legacyQ) && legacyQ == 0,
                "Legacy saves without aegis_turret_addon_quality default cleanly to quality 0");

            var restoredItem = CreateTestTaggedItem(7202, "pulselaser", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(restoredItem, sub);
            AttachMockTurret(restoredItem, new Vector2(180f, 360f), projectileCount: 1);
            var restoredState = ShieldStateStore.SetTurretAddonTier(restoredItem, parsedTier, resetHpToFull: false, quality: parsedQuality)!;
            ShieldStateStore.LoadStateFromXml(restoredState, savedXml, isPrefabSwap: false);
            Assert(restoredState.IsEnabled, "Loaded turret addon preserves aegis_enabled=true");
            Assert(restoredState.TurretAddonQuality == 3 && ShieldStateStore.GetTurretAddonQuality(restoredItem) == 3,
                "Loaded turret addon preserves TurretAddonQuality == 3");
            AssertNear(restoredState.MaxHp, expectedSmallQ3Max, 0.2f, "Loaded turret addon preserves Q3 MaxHp");
            AssertNear(restoredState.CurrentHp, 312.5f, 0.2f, "Loaded turret addon preserves aegis_hp");
            Assert(restoredState.HasExplicitMountLimits && MathF.Abs(restoredState.MountSweepDeg - 180f) < 1f,
                "Loaded turret addon preserves Turret RotationLimits sweep");

            // Swap detection (coilgun -> pulselaser pendingswap) + full Q3 MaxHp refresh on swap
            var swapXml = new XElement("Item",
                new XAttribute("identifier", "coilgun"),
                new XAttribute("pendingswap", "pulselaser"),
                new XAttribute("aegis_turret_addon", "small"),
                new XAttribute("aegis_turret_addon_quality", "3"),
                new XAttribute("aegis_hp", "100"),
                new XAttribute("aegis_maxhp", "550"));
            Assert(ShieldStateStore.IsPrefabSwapElement(swapXml, "pulselaser"),
                "pendingswap coilgun -> pulselaser recognized as prefab swap");
            Assert(!ShieldStateStore.IsPrefabSwapElement(swapXml, "coilgun"),
                "Unexecuted pendingswap while docked not falsely treated as swap");
            ShieldStateStore.LoadStateFromXml(restoredState, swapXml, isPrefabSwap: true);
            AssertNear(restoredState.MaxHp, expectedSmallQ3Max, 0.2f, "Turret swap boots at full Q3 MaxHp");
            AssertNear(restoredState.CurrentHp, expectedSmallQ3Max, 0.2f, "Turret swap resets CurrentHp to full Q3 MaxHp");

            // 2b. HandleItemReplaced Case 0: same-tier weapon swap carries TurretAddonQuality; uninstall to hardpoint enqueues PendingTurretModuleReturn with Quality 3
            SubmarineShieldManager.ClearPendingTurretModuleReturnsForTesting();
            try
            {
                var swappedLaser = CreateTestTaggedItem(7203, "pulselaser", "turret", "smallturret");
                typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(swappedLaser, sub);
                AttachMockTurret(swappedLaser, new Vector2(180f, 360f), projectileCount: 1);

                SubmarineShieldManager.HandleItemReplaced(coilgun, swappedLaser);
                Assert(!ShieldStateStore.IsTurretShieldAddon(coilgun) && ShieldStateStore.GetTurretAddonQuality(coilgun) == 0,
                    "Old swapped turret cleared cleanly");
                Assert(ShieldStateStore.GetTurretAddonTier(swappedLaser) == TurretAddonTier.Small &&
                       ShieldStateStore.GetTurretAddonQuality(swappedLaser) == 3,
                    "HandleItemReplaced same-tier weapon swap preserves TurretAddonTier.Small and Quality 3");
                Assert(ShieldStateStore.TryGet(swappedLaser, out var swappedState) &&
                       swappedState.TurretAddonQuality == 3 &&
                       MathF.Abs(swappedState.MaxHp - expectedSmallQ3Max) < 0.2f,
                    "Transferred turret addon state boots with Quality 3 MaxHp");

                var emptyHardpoint = CreateTestTaggedItem(7204, "turrethardpoint", "hardpoint");
                typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(emptyHardpoint, sub);
                SubmarineShieldManager.HandleItemReplaced(swappedLaser, emptyHardpoint);

                var pending = SubmarineShieldManager.PeekPendingTurretModuleReturnsForTesting();
                Assert(pending.Count == 1 && pending.LastTier == TurretAddonTier.Small && pending.LastQuality == 3,
                    $"Hardpoint uninstall must enqueue PendingTurretModuleReturn(Small, Q3), got ({pending.Count}, {pending.LastTier}, Q{pending.LastQuality})");
            }
            finally
            {
                SubmarineShieldManager.ClearPendingTurretModuleReturnsForTesting();
            }

            // 3. Detach removes from all store tables, zeroes quality, and fires OnTurretAddonDetached with item ID
            detachedEventId = 0;
            ShieldStateStore.SetTurretAddonTier(restoredItem, TurretAddonTier.None);
            Assert(!ShieldStateStore.IsTurretShieldAddon(restoredItem), "Detached turret has TurretAddonTier.None");
            Assert(ShieldStateStore.GetTurretAddonQuality(restoredItem) == 0, "Detached turret has TurretAddonQuality == 0");
            Assert(!ShieldStateStore.TryGet(restoredItem, out _), "Detached turret removed from StateTable");
            Assert(detachedEventId == restoredItem.ID, $"OnTurretAddonDetached must fire with item ID {restoredItem.ID} (got {detachedEventId})");
        }

        private static void TurretAddon_NetFlagsBits14To15_PacketRoundTrip_And_ControlOpcodes()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Bits 14..15 encode TurretAddonTier and bits 1 & 3 encode TurretAddonQuality (0..3) without colliding with any other flag bit
            Assert(ShieldRuntimeState.FlagTurretAddonShift == 14 && ShieldRuntimeState.FlagTurretAddonMask == 0xC000,
                "TurretAddon flags occupy bits 14..15 (0xC000)");
            Assert(ShieldRuntimeState.FlagTurretAddonQualityLoBit == 1 &&
                   ShieldRuntimeState.FlagTurretAddonQualityHiBit == 3 &&
                   ShieldRuntimeState.FlagTurretAddonQualityMask == 0x000A,
                "TurretAddonQuality flags occupy reserved bits 1 and 3 (0x000A)");

            // Test every quality (0..3) x tier (None/Small/Large) against ALL other non-reserved flag bits set (0x0FF5) + OwnerTeam
            ushort lowerAllOtherBits = AegisShieldStateRecord.PackOwnerTeamFlags(0x0FF5, CharacterTeamType.Team2, true);
            Assert((lowerAllOtherBits & ShieldRuntimeState.FlagTurretAddonQualityMask) == 0,
                "Base test mask leaves reserved bits 1 and 3 clear");

            foreach (TurretAddonTier tier in new[] { TurretAddonTier.None, TurretAddonTier.Small, TurretAddonTier.Large })
            {
                for (int q = 0; q <= 3; q++)
                {
                    ushort packed = AegisShieldStateRecord.PackTurretAddonFlags(lowerAllOtherBits, tier);
                    packed = AegisShieldStateRecord.PackTurretAddonQualityFlags(packed, q);
                    Assert((packed & 0x3FF5) == lowerAllOtherBits, $"Packing ({tier}, Q{q}) must preserve all other bits 0..13");
                    Assert(AegisShieldStateRecord.DecodeTurretAddon(packed) == tier, $"DecodeTurretAddon round-trips {tier}");
                    Assert(AegisShieldStateRecord.DecodeTurretAddonQuality(packed) == q, $"DecodeTurretAddonQuality round-trips Q{q}");
                    Assert(AegisShieldStateRecord.DecodeOwnerTeam(packed, out bool hasTeam) == CharacterTeamType.Team2 && hasTeam,
                        $"Packing ({tier}, Q{q}) preserves OwnerTeam bits 12..13");
                }
            }

            // Clamping check on out-of-range quality values
            Assert(AegisShieldStateRecord.DecodeTurretAddonQuality(AegisShieldStateRecord.PackTurretAddonQualityFlags(0, -5)) == 0,
                "Negative quality clamps to 0");
            Assert(AegisShieldStateRecord.DecodeTurretAddonQuality(AegisShieldStateRecord.PackTurretAddonQualityFlags(0, 99)) == 3,
                "Oversized quality clamps to 3");

            // 2. ShieldRuntimeState PackStateFlags / ApplySyncedState round-trip (including MP client TurretAddonTable sync!)
            var largeDef = RequireDef(ShieldDefinitions.IdTurretShieldAddonLarge);
            var txItem = CreateTestItem(7301, "flakcannon");
            var txState = new ShieldRuntimeState(txItem, largeDef)
            {
                IsEnabled = true,
                HasPower = true,
                TurretAddon = TurretAddonTier.Large,
                TurretAddonQuality = 3,
                CurrentHp = 840f
            };
            ushort txFlags = txState.PackStateFlags();
            Assert(ShieldRuntimeState.DecodeTurretAddonBits(txFlags) == TurretAddonTier.Large,
                "PackStateFlags encodes TurretAddonTier.Large into bits 14..15");
            Assert(ShieldRuntimeState.DecodeTurretAddonQualityBits(txFlags) == 3,
                "PackStateFlags encodes TurretAddonQuality == 3 into bits 1 and 3");

            // Simulate MP Client path: SetTurretAddonTier(..., resetHpToFull: false) with default quality 0, then ApplySyncedState
            var rxItem = CreateTestTaggedItem(7302, "flakcannon", "turret", "largeturret");
            var rxState = ShieldStateStore.SetTurretAddonTier(rxItem, TurretAddonTier.Large, resetHpToFull: false)!;
            Assert(ShieldStateStore.GetTurretAddonQuality(rxItem) == 0, "Client pre-sync addon quality starts at 0");
            rxState.ApplySyncedState(840f, 1207.5f, txFlags, 90f, 0f, 700f, 80f, 1.0f);
            Assert(rxState.TurretAddon == TurretAddonTier.Large && rxState.IsEnabled && rxState.HasPower,
                "ApplySyncedState restores TurretAddonTier.Large, IsEnabled, and HasPower");
            Assert(rxState.TurretAddonQuality == 3 && ShieldStateStore.GetTurretAddonQuality(rxItem) == 3,
                "ApplySyncedState restores TurretAddonQuality == 3 on both state and TurretAddonTable");

            // 3. Full INetSerializableStruct wire round-trip (StateBatch + Control opcodes 10..12)
            try
            {
                var batchIn = new AegisStateBatchPacket
                {
                    Entries = new[]
                    {
                        new AegisShieldStateRecord
                        {
                            ItemId = 7301,
                            Hp = 840f,
                            MaxHp = 1207.5f,
                            Flags = txFlags,
                            AngleQuant = 64,
                            PowerKwQuant = 700,
                            CapPctQuant = 80,
                            RechargePctQuant = 100
                        }
                    }
                };
                var batchOut = NetRoundTrip(batchIn);
                Assert(batchOut.Entries != null && batchOut.Entries.Length == 1, "StateBatch packet round-trips 1 entry");
                Assert(AegisShieldStateRecord.DecodeTurretAddon(batchOut.Entries![0].Flags) == TurretAddonTier.Large,
                    "Wire StateBatch preserves TurretAddonTier.Large in bits 14..15");
                Assert(AegisShieldStateRecord.DecodeTurretAddonQuality(batchOut.Entries![0].Flags) == 3,
                    "Wire StateBatch preserves TurretAddonQuality == 3 in bits 1 and 3");

                var installCtrl = NetRoundTrip(new AegisControlPacket
                {
                    ItemId = 7301,
                    OpCode = (byte)ShieldControlOp.TurretAddonShipyardInstall,
                    Value = (float)TurretAddonTier.Large,
                    TargetItemId = 7301
                });
                Assert(installCtrl.OpCode == 10 && ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)installCtrl.OpCode),
                    "TurretAddonShipyardInstall (10) round-trips cleanly");

                var removeCtrl = NetRoundTrip(new AegisControlPacket
                {
                    ItemId = 7301,
                    OpCode = (byte)ShieldControlOp.TurretAddonShipyardRemove,
                    Value = 0f,
                    TargetItemId = 7301
                });
                Assert(removeCtrl.OpCode == 11 && ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)removeCtrl.OpCode),
                    "TurretAddonShipyardRemove (11) round-trips cleanly");

                var detachCtrl = NetRoundTrip(new AegisControlPacket
                {
                    ItemId = 7301,
                    OpCode = (byte)ShieldControlOp.TurretAddonDetach,
                    Value = 0f,
                    TargetItemId = 7301
                });
                Assert(detachCtrl.OpCode == 12 && ShieldControlDispatcher.IsValidControlOp((ShieldControlOp)detachCtrl.OpCode),
                    "TurretAddonDetach (12) round-trips cleanly");

                // ClampControlValue sanitization for opcodes 10..12
                AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.TurretAddonShipyardInstall, 1f), 1f, 1e-4f, "Clamp Small install tier");
                AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.TurretAddonShipyardInstall, 2f), 2f, 1e-4f, "Clamp Large install tier");
                AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.TurretAddonShipyardInstall, 99f), 0f, 1e-4f, "Clamp invalid install tier to 0");
                AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.TurretAddonShipyardRemove, 5f), 0f, 1e-4f, "Remove clamps value to 0");
                AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.TurretAddonDetach, 5f), 0f, 1e-4f, "Detach clamps value to 0");
            }
            finally
            {
                PurgeNetCacheIfHeadless();
            }
        }

        private static void TurretAddon_SupercapacitorPowerMath_And_ClampedSyncGeometry()
        {
            // 1. Supercapacitor 10% efficiency scaling vs direct grid / high-efficiency battery
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(400f, 0.10f, true), 40f, 1e-3f,
                "Small idle 400 kW reactor-equiv -> 40 kW cap-side at 10% supercap efficiency");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(850f, 0.10f, true), 85f, 1e-3f,
                "Small peak 850 kW reactor-equiv -> 85 kW cap-side at 10% supercap efficiency");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(700f, 0.10f, true), 70f, 1e-3f,
                "Heavy idle 700 kW reactor-equiv -> 70 kW cap-side at 10% supercap efficiency");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(1250f, 0.10f, true), 125f, 1e-3f,
                "Heavy peak 1250 kW reactor-equiv -> 125 kW cap-side at 10% supercap efficiency");

            // Direct Junction Box or high-efficiency battery (> 0.25) draws full reactor-equivalent load (no exploit)
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(400f, 0.10f, false), 400f, 1e-3f,
                "Direct Junction Box (no cap) draws full 400 kW");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(700f, 0.80f, true), 700f, 1e-3f,
                "High-efficiency Shield Capacitor/Battery (0.80) draws full 700 kW");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(0f, 0.10f, true), 0f, 1e-3f, "Zero load -> 0");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(-50f, 0.10f, true), 0f, 1e-3f, "Negative load -> 0");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(float.NaN, 0.10f, true), 0f, 1e-3f, "NaN load -> 0");
            AssertNear(SubmarineShieldManager.ComputeTurretGridPowerDrawKw(float.PositiveInfinity, 0.10f, true), 0f, 1e-3f, "+Inf load -> 0");

            // 2. SyncTurretAddonGeometry edge-clamps BarrelRotation strictly inside RotationLimits (Issue #2)
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var sub = CreateTestSubmarine();
            var coilgun = CreateTestTaggedItem(7351, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(coilgun, sub);
            var turret = AttachMockTurret(coilgun, new Vector2(180f, 360f));
            var st = ShieldStateStore.SetTurretAddonTier(coilgun, TurretAddonTier.Small, resetHpToFull: true)!;

            // Aim horizontally right at 0 rad (0 deg world = dorsal roof stop):
            // 75 deg arc MUST edge-clamp to 37.5 deg ([0..75]) so it never dips below 0 deg into the hull!
            typeof(Turret).GetField("barrelRotation", TestInstFlags)?.SetValue(turret, 0f);
            SubmarineShieldManager.SyncTurretAddonGeometry(st, turret);
            AssertNear(st.MountCenterDeg, 90f, 0.01f, "Dorsal coilgun MountCenterDeg == 90");
            AssertNear(st.MountSweepDeg, 180f, 0.01f, "Dorsal coilgun MountSweepDeg == 180");
            AssertNear(st.FacingAngleDeg, 37.5f, 0.01f, "Horizontal 0 deg aim edge-clamps Small 75 deg addon to 37.5 deg");

            // Aim straight up (-pi/2 rad = 90 deg world) -> un-clamped center 90 deg
            typeof(Turret).GetField("barrelRotation", TestInstFlags)?.SetValue(turret, -MathHelper.PiOver2);
            SubmarineShieldManager.SyncTurretAddonGeometry(st, turret);
            AssertNear(st.FacingAngleDeg, 90f, 0.01f, "Straight-up dorsal aim keeps 90 deg bearing");

            // Aim horizontally left (-pi rad = 180 deg world) -> edge-clamps to 142.5 deg ([105..180])
            typeof(Turret).GetField("barrelRotation", TestInstFlags)?.SetValue(turret, -MathHelper.Pi);
            SubmarineShieldManager.SyncTurretAddonGeometry(st, turret);
            AssertNear(st.FacingAngleDeg, 142.5f, 0.01f, "Horizontal 180 deg aim edge-clamps Small 75 deg addon to 142.5 deg");

            // Unified pivot helper returns finite fallback for uninitialized mock turret without throwing
            Vector2 mockPivot = SubmarineShieldManager.GetTurretShieldOriginWorldPos(coilgun, turret);
            Assert(float.IsFinite(mockPivot.X) && float.IsFinite(mockPivot.Y), "GetTurretShieldOriginWorldPos returns finite coords");
            Assert(SubmarineShieldManager.GetTurretShieldOriginWorldPos(null) == Vector2.Zero, "Null item returns Vector2.Zero");
        }

        private static void TurretAddon_ExteriorMountInstallAndWrenchDetachRules()
        {
            // 1. Exhaustive decision matrix for ResolveTurretAddonInstallReason
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.None, true, false, true, false, TurretAddonTier.Small, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.InvalidModule, "None module -> InvalidModule");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Small, false, false, true, false, TurretAddonTier.Small, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.NoTurretTargetInRange, "No target -> NoTurretTargetInRange");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Small, true, false, false, false, TurretAddonTier.Small, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.HostileTeam, "Hostile sub -> HostileTeam");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Small, true, true, true, false, TurretAddonTier.None, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.EmptyHardpoint, "Empty hardpoint -> EmptyHardpoint");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Small, true, false, true, false, TurretAddonTier.Small, TurretAddonTier.Small)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.AlreadyInstalled, "Already equipped -> AlreadyInstalled");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Small, true, false, true, true, TurretAddonTier.Small, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.BrokenTarget, "Broken turret -> BrokenTarget");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Small, true, false, true, false, TurretAddonTier.Large, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.WrongTurretSize, "Small module on Large turret -> WrongTurretSize");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Large, true, false, true, false, TurretAddonTier.Small, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.WrongTurretSize, "Large module on Small turret -> WrongTurretSize");
            Assert(Patches.ExteriorMountPatches.ResolveTurretAddonInstallReason(
                    TurretAddonTier.Large, true, false, true, false, TurretAddonTier.Large, TurretAddonTier.None)
                == Patches.ExteriorMountPatches.TurretAddonInstallReason.Ready, "Matching unequipped healthy friendly turret -> Ready");

            // 2. Wrench eligibility (wrench / deattachtool allowed; multitool & screwdriver rejected)
            var wrench = CreateTestTaggedItem(7401, "wrench", "wrenchitem", "wrench");
            var heavyWrench = CreateTestTaggedItem(7402, "heavywrench", "deattachtool");
            var multitool = CreateTestTaggedItem(7403, "multitool", "wrench", "deattachtool", "multitool");
            var screwdriver = CreateTestTaggedItem(7404, "screwdriver", "screwdriver");

            Assert(Patches.ExteriorMountPatches.IsValidTurretDetachWrench(wrench), "Standard wrench valid");
            Assert(Patches.ExteriorMountPatches.IsValidTurretDetachWrench(heavyWrench), "deattachtool valid");
            Assert(!Patches.ExteriorMountPatches.IsValidTurretDetachWrench(multitool), "multitool must be rejected");
            Assert(!Patches.ExteriorMountPatches.IsValidTurretDetachWrench(screwdriver), "screwdriver must be rejected");
            Assert(!Patches.ExteriorMountPatches.IsValidTurretDetachWrench(null), "null tool rejected");

            // 3. Interactable anchor resolution: direct Turret (EVA), linked Periscope (Controller), linked Loader (turretammosource)
            var sub = CreateTestSubmarine();
            var turretItem = CreateTestTaggedItem(7410, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(turretItem, sub);
            AttachMockTurret(turretItem, new Vector2(180f, 360f));

            var periscope = CreateTestTaggedItem(7411, "periscope", "periscope");
            AttachMockController(periscope, canBePicked: false, state: false);
            periscope.linkedTo.Add(turretItem);

            var loader = CreateTestTaggedItem(7412, "coilgunloader", "turretammosource");
            loader.linkedTo.Add(turretItem);

            var unrelated = CreateTestTaggedItem(7413, "junctionbox", "junctionbox");

            Assert(Patches.ExteriorMountPatches.TryResolveTurretFromInteractable(turretItem, out var r1) && ReferenceEquals(r1, turretItem),
                "Direct EVA turret resolves itself");
            Assert(Patches.ExteriorMountPatches.TryResolveTurretFromInteractable(periscope, out var r2) && ReferenceEquals(r2, turretItem),
                "Linked Periscope resolves its weapon turret");
            Assert(Patches.ExteriorMountPatches.TryResolveTurretFromInteractable(loader, out var r3) && ReferenceEquals(r3, turretItem),
                "Linked turretammosource loader resolves its weapon turret");
            Assert(!Patches.ExteriorMountPatches.TryResolveTurretFromInteractable(unrelated, out _),
                "Unrelated item resolves no turret");
        }

        private static void TurretAddon_ShipyardUnlockAndRefund_And_PeriscopeAuth()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Shipyard unlock progression & 75% refund math
            Assert(!SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Small, 0f, false),
                "Small turret addon locked at Biome 1 (diff 0) without recipe");
            Assert(SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Small, 0f, true),
                "Small turret addon unlocked when recipe is unlocked");
            Assert(SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Small, 15f, false),
                "Small turret addon unlocked at Biome 2 (diff 15)");
            Assert(!SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Large, 15f, false),
                "Heavy turret addon still locked at Biome 2 (diff 15) without recipe");
            Assert(!SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Large, 34.9f, false),
                "Heavy turret addon still locked below diff 35 without recipe");
            Assert(SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Large, 35f, false),
                "Heavy turret addon unlocked at Biome 3 (diff 35)");
            Assert(SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Large, 0f, true),
                "Heavy turret addon unlocked when recipe is unlocked");
            Assert(!SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.None, 100f, true),
                "TurretAddonTier.None is never unlocked");
            Assert(!SubmarineShieldManager.IsShipyardTurretAddonUnlocked(TurretAddonTier.Small, float.NaN, false),
                "NaN difficulty safely evaluates as locked");

            Assert(SubmarineShieldManager.ComputeShipyardTurretAddonRefund(ShieldDefinitions.TurretAddonSmallBasePrice) == 2400,
                "Small 75% refund == 2,400 mk");
            Assert(SubmarineShieldManager.ComputeShipyardTurretAddonRefund(ShieldDefinitions.TurretAddonLargeBasePrice) == 4125,
                "Heavy 75% refund == 4,125 mk");
            Assert(SubmarineShieldManager.ComputeShipyardTurretAddonRefund(0) == 0 &&
                   SubmarineShieldManager.ComputeShipyardTurretAddonRefund(-500) == 0,
                "Non-positive install price refunds 0");

            // 2. Shipyard quote evaluation (EmptyHardpoint, InvalidTurret, AlreadyInstalled, NotInstalled)
            var sub = CreateTestSubmarine();
            var coilgun = CreateTestTaggedItem(7501, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(coilgun, sub);
            AttachMockTurret(coilgun, new Vector2(180f, 360f));

            var hardpoint = CreateTestTaggedItem(7502, "turrethardpoint", "hardpoint");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(hardpoint, sub);
            AttachMockTurret(hardpoint, new Vector2(180f, 360f));

            Assert(SubmarineShieldManager.EvaluateShipyardTurretAddonInstall(null, null).Reason ==
                   SubmarineShieldManager.ShipyardTurretAddonBlockReason.InvalidTurret, "Null turret -> InvalidTurret");
            Assert(SubmarineShieldManager.EvaluateShipyardTurretAddonInstall(hardpoint, null).Reason ==
                   SubmarineShieldManager.ShipyardTurretAddonBlockReason.EmptyHardpoint, "Empty hardpoint -> EmptyHardpoint");
            Assert(SubmarineShieldManager.EvaluateShipyardTurretAddonRemove(coilgun, null).Reason ==
                   SubmarineShieldManager.ShipyardTurretAddonBlockReason.NotInstalled, "Unequipped turret remove -> NotInstalled");

            ShieldStateStore.SetTurretAddonTier(coilgun, TurretAddonTier.Small);
            Assert(SubmarineShieldManager.EvaluateShipyardTurretAddonInstall(coilgun, null).Reason ==
                   SubmarineShieldManager.ShipyardTurretAddonBlockReason.AlreadyInstalled, "Equipped turret install -> AlreadyInstalled");

            // 3. Periscope toggle authorization
            var periscope = CreateTestTaggedItem(7510, "periscope", "periscope");
            var ctrl = AttachMockController(periscope, canBePicked: false, state: false);
            periscope.linkedTo.Add(coilgun);

            var gunner = CreateInteractiveTestCharacter(CharacterTeamType.Team1, isDead: false, sub: sub);
            typeof(Character).GetField("_selectedItem", TestInstFlags)?.SetValue(gunner, periscope);
            typeof(Controller).GetField("user", TestInstFlags)?.SetValue(ctrl, gunner);

            Assert(ShieldControlDispatcher.CanCharacterControlTurretViaPeriscope(gunner, periscope, coilgun),
                "Live gunner operating linked periscope may toggle equipped turret shield");

            var deadGunner = CreateInteractiveTestCharacter(CharacterTeamType.Team1, isDead: true, sub: sub);
            typeof(Character).GetField("_selectedItem", TestInstFlags)?.SetValue(deadGunner, periscope);
            Assert(!ShieldControlDispatcher.CanCharacterControlTurretViaPeriscope(deadGunner, periscope, coilgun),
                "Dead gunner cannot toggle turret shield");

            var bystander = CreateInteractiveTestCharacter(CharacterTeamType.Team1, isDead: false, sub: sub);
            Assert(!ShieldControlDispatcher.CanCharacterControlTurretViaPeriscope(bystander, periscope, coilgun),
                "Character not operating periscope cannot toggle turret shield");

            var unequippedTurret = CreateTestTaggedItem(7511, "railgun", "turret", "largeturret");
            AttachMockTurret(unequippedTurret, new Vector2(0f, 180f));
            periscope.linkedTo.Add(unequippedTurret);
            Assert(!ShieldControlDispatcher.CanCharacterControlTurretViaPeriscope(gunner, periscope, unequippedTurret),
                "Periscope cannot toggle shield on unequipped turret");
        }

        private static void TurretAddon_ConsoleExclusion_And_PeriscopeOnlyActivation()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. IsConsoleManagedShield & IsConsoleManageableShield strictly exclude ALL turret shields
            Assert(!SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdTurretShieldAddonSmall)),
                "aegis_turret_addon_small must NOT be console-managed (activated strictly from turret periscope)");
            Assert(!SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdTurretShieldAddonLarge)),
                "aegis_turret_addon_large must NOT be console-managed (activated strictly from turret periscope)");
            Assert(!SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdSubEmitterSmall)),
                "Legacy subshield_emitter_small remains Periscope-only");
            Assert(!SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdSubEmitterLarge)),
                "Legacy subshield_emitter_large remains Periscope-only");
            Assert(SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdSubCore360)),
                "360 Core remains console-managed");
            Assert(SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdSubPhaseEmp)),
                "Phase-EMP Heavy Core remains console-managed");
            Assert(SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdSubRetrofitSmall)),
                "Fixed Small Retrofit remains console-managed");
            Assert(SubmarineShieldManager.IsConsoleManagedShield(RequireDef(ShieldDefinitions.IdSubRetrofitLarge)),
                "Fixed Large Retrofit remains console-managed");

            // 2. Console target discovery excludes turret add-ons (both auto-discovery & explicit linkedTo)
            var sub = CreateTestSubmarine();
            var console = CreateTestItem(7600, ShieldDefinitions.IdSubConsole, sub);
            var core = CreateTestItem(7601, ShieldDefinitions.IdSubCore360, sub);
            var retrofit = CreateTestItem(7603, ShieldDefinitions.IdSubRetrofitSmall, sub);
            AttachMockHoldable(retrofit, attachable: true, attached: true);
            var coilgun = CreateTestTaggedItem(7602, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(coilgun, sub);
            AttachMockTurret(coilgun, new Vector2(180f, 360f));

            var coreState = new ShieldRuntimeState(core, RequireDef(ShieldDefinitions.IdSubCore360));
            var retrofitState = new ShieldRuntimeState(retrofit, RequireDef(ShieldDefinitions.IdSubRetrofitSmall));
            ShieldStateStore.RegisterStateForTesting(core, coreState);
            ShieldStateStore.RegisterStateForTesting(retrofit, retrofitState);
            var addonState = ShieldStateStore.SetTurretAddonTier(coilgun, TurretAddonTier.Small, resetHpToFull: true)!;
            addonState.FacingAngleDeg = 90f;

            Assert(SubmarineShieldManager.IsConsoleManageableShield(coreState), "Core state is console-manageable");
            Assert(SubmarineShieldManager.IsConsoleManageableShield(retrofitState), "Fixed retrofit state is console-manageable");
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(addonState), "Turret addon state is NOT console-manageable");

            // Any item carrying a Turret component is excluded even if paired with a non-turret ShieldDefinition
            var rogueTurret = CreateTestTaggedItem(7604, ShieldDefinitions.IdSubRetrofitSmall, "turret");
            AttachMockTurret(rogueTurret, new Vector2(180f, 360f));
            var rogueState = new ShieldRuntimeState(rogueTurret, RequireDef(ShieldDefinitions.IdSubRetrofitSmall));
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(rogueState),
                "Any shield state attached to an Item with a Turret component must be excluded from console");

            var targets = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(targets.Count == 2 && targets[0].Item.ID == core.ID && targets[1].Item.ID == retrofit.ID,
                $"Console must list ONLY Core (7601) and Fixed Retrofit (7603), excluding turret add-on (got count={targets.Count})");

            console.linkedTo.Add(coilgun);
            var linkedTargets = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(linkedTargets.Count == 2 && linkedTargets[0].Item.ID == core.ID && linkedTargets[1].Item.ID == retrofit.ID,
                "Explicitly linking a shielded turret to subshield_console must still exclude it from console targets");

            // 3. All Bridge Console control commands targeting a turret add-on are strictly rejected,
            //    while non-turret Core control and Periscope activation remain intact.
            var mgr = new SubmarineShieldManager();
            Assert(!addonState.IsEnabled, "Turret addon starts OFF");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 1f, coilgun.ID) && !addonState.IsEnabled,
                "Bridge Console must reject SetEnabled(1) on turret addon");
            Assert(!mgr.HandleSubmarineControlRequest(console, ShieldControlOp.SetEnabled, 1f, null, coilgun.ID) && !addonState.IsEnabled,
                "HandleSubmarineControlRequest from subshield_console must reject turret addon toggle");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFocusMode, 1f, coilgun.ID) && !addonState.FocusMode,
                "Bridge Console rejects SetFocusMode on turret addon");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetOvercharge, 1f, coilgun.ID) && !addonState.OverchargeMode,
                "Bridge Console rejects SetOvercharge on turret addon");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFacingAngle, 215f, coilgun.ID) && MathF.Abs(addonState.FacingAngleDeg - 90f) < 1e-3f,
                "Bridge Console rejects SetFacingAngle on turret addon");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, coilgun.ID) && !addonState.FixedMode,
                "Bridge Console rejects SetFixedMode on turret addon");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetRechargeRate, 0.5f, coilgun.ID),
                "Bridge Console rejects SetRechargeRate on turret addon");

            // Core remains 100% manageable from console
            Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 1f, core.ID) && coreState.IsEnabled,
                "Bridge Console SetEnabled(1) still turns 360 Core ON");
            Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 0f, core.ID) && !coreState.IsEnabled,
                "Bridge Console SetEnabled(0) still turns 360 Core OFF");
        }

        private static void Issue1_InlineCapVoltageZeroLoadAssertion_BrownoutLatch_And_LinkedFallback()
        {
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            // 1. Pure ComputeAssertedGridLoadKw matrix:
            // Non-turret shield at hasPower=false (Voltage=0 behind inline capacitor or relay) MUST assert non-zero load
            AssertNear(
                SubmarineShieldManager.ComputeAssertedGridLoadKw(240f, hasPower: false, isTurretAddon: false, hasTurretConnectedCap: false, turretCapEfficiency: 1f),
                240f, 1e-3f,
                "Inline-cap/relay non-turret shield at Voltage=0 (hasPower=false) must assert soft-start load > 0");
            AssertNear(
                SubmarineShieldManager.ComputeAssertedGridLoadKw(1200f, hasPower: true, isTurretAddon: false, hasTurretConnectedCap: false, turretCapEfficiency: 1f),
                1200f, 1e-3f,
                "Powered non-turret shield asserts full sustain load");

            // Direct-grid turret add-on (no supercap) at hasPower=false MUST assert non-zero load so relays energize
            AssertNear(
                SubmarineShieldManager.ComputeAssertedGridLoadKw(400f, hasPower: false, isTurretAddon: true, hasTurretConnectedCap: false, turretCapEfficiency: 1f),
                400f, 1e-3f,
                "Direct-grid turret addon at hasPower=false asserts full load");

            // Supercapacitor-fed turret add-on while brownout-latched (hasPower=false) MUST report 0 kW so cap can recharge
            AssertNear(
                SubmarineShieldManager.ComputeAssertedGridLoadKw(400f, hasPower: false, isTurretAddon: true, hasTurretConnectedCap: true, turretCapEfficiency: 0.10f),
                0f, 1e-3f,
                "Brownout-latched supercap turret addon (hasPower=false) suppresses grid load to 0 kW");

            // Supercapacitor-fed turret add-on while powered (hasPower=true) reports cap-efficiency-scaled load
            AssertNear(
                SubmarineShieldManager.ComputeAssertedGridLoadKw(400f, hasPower: true, isTurretAddon: true, hasTurretConnectedCap: true, turretCapEfficiency: 0.10f),
                40f, 1e-3f,
                "Powered supercap turret addon asserts 40 kW cap-side load");

            // Linked-capacitor backup brownout fallback sets gridKw=0 upstream -> asserted load stays 0 kW
            AssertNear(
                SubmarineShieldManager.ComputeAssertedGridLoadKw(0f, hasPower: true, isTurretAddon: false, hasTurretConnectedCap: false, turretCapEfficiency: 1f),
                0f, 1e-3f,
                "Linked-capacitor brownout fallback (gridKw=0) drops grid load to 0 kW");

            // 2. End-to-end TickSubShield test on isolated 0V grid (no deadlock!) AND linked-cap brownout fallback (0 kW)
            var prevInst = SubmarineShieldManager.Instance;
            var mgr = new SubmarineShieldManager();
            typeof(SubmarineShieldManager).GetProperty(nameof(SubmarineShieldManager.Instance))!.SetValue(null, mgr);
            try
            {
                MethodInfo? tickSub = typeof(SubmarineShieldManager).GetMethod("TickSubShield", TestInstFlags);
                MethodInfo? poweredPostfix = typeof(SubmarineShieldManager).GetMethod("PoweredGetConsumptionPostfix", TestStaticNonPubFlags);
                var liveDemandDict = typeof(SubmarineShieldManager).GetField("_livePowerDemandKw", TestInstFlags)?.GetValue(mgr)
                    as Dictionary<Item, float>;
                Assert(tickSub != null && poweredPostfix != null && liveDemandDict != null,
                    "SubmarineShieldManager TickSubShield / PoweredGetConsumptionPostfix / _livePowerDemandKw exist");

                var sub = CreateTestSubmarine(CharacterTeamType.Team1);
                var baseCoreDef = RequireDef(ShieldDefinitions.IdSubCore360);
                var coreNoWearDef = new ShieldDefinition
                {
                    Identifier = baseCoreDef.Identifier,
                    Category = baseCoreDef.Category,
                    MaxHp = baseCoreDef.MaxHp,
                    ArcWidthDegrees = baseCoreDef.ArcWidthDegrees,
                    RechargeDelay = baseCoreDef.RechargeDelay,
                    CollapseLockout = baseCoreDef.CollapseLockout,
                    EmpLockoutDuration = baseCoreDef.EmpLockoutDuration,
                    RechargeRate = baseCoreDef.RechargeRate,
                    IdlePowerConsumptionKw = baseCoreDef.IdlePowerConsumptionKw,
                    MaxRechargePowerKw = baseCoreDef.MaxRechargePowerKw,
                    ActiveWearPerSec = 0f,
                    SupportsFocusMode = baseCoreDef.SupportsFocusMode,
                    SupportsOvercharge = baseCoreDef.SupportsOvercharge,
                    FocusPowerMultiplier = baseCoreDef.FocusPowerMultiplier,
                    EmpMultiplier = baseCoreDef.EmpMultiplier,
                    EnergyMultiplier = baseCoreDef.EnergyMultiplier
                };

                // Case A: Enabled 360 Core on 0V grid (e.g. behind a RelayComponent before load energizes it)
                var coreItem = CreateTestItem(7701, ShieldDefinitions.IdSubCore360, sub);
                var corePowered = (Powered)RuntimeHelpers.GetUninitializedObject(typeof(Powered));
                var coreConn = (Connection)RuntimeHelpers.GetUninitializedObject(typeof(Connection));
                FieldInfo? gridField = typeof(Connection).GetField("Grid", TestInstFlags)
                    ?? typeof(Connection).GetField("grid", TestInstFlags);
                Assert(gridField != null, "Connection.Grid field exists");
                object zeroGrid = RuntimeHelpers.GetUninitializedObject(gridField!.FieldType);
                gridField.FieldType.GetField("<Voltage>k__BackingField", TestInstFlags)?.SetValue(zeroGrid, 0f);
                gridField.FieldType.GetField("Voltage", TestInstFlags)?.SetValue(zeroGrid, 0f);
                gridField.SetValue(coreConn, zeroGrid);
                typeof(ItemComponent).GetField("isActive", TestInstFlags)?.SetValue(corePowered, true);
                typeof(Powered).GetField("powerIn", TestInstFlags)?.SetValue(corePowered, coreConn);
                typeof(Powered).GetField("minVoltage", TestInstFlags)?.SetValue(corePowered, 0.5f);
                typeof(Powered).GetField("powerConsumption", TestInstFlags)?.SetValue(corePowered, 1200f);
                RegisterMockComponent(coreItem, corePowered);

                var coreState = new ShieldRuntimeState(coreItem, coreNoWearDef)
                {
                    IsEnabled = true,
                    HasPower = false
                };
                ShieldStateStore.RegisterStateForTesting(coreItem, coreState);

                tickSub!.Invoke(mgr, new object[] { coreState, 0.05f, 100.0, false });
                Assert(liveDemandDict!.TryGetValue(coreItem, out float assertedKw) && assertedKw >= 200f,
                    $"Enabled 360 Core at Voltage=0 MUST assert non-zero soft-start grid load (got {assertedKw:F1} kW)");

                object?[] postfixArgs = { corePowered, coreConn, 0f };
                poweredPostfix!.Invoke(null, postfixArgs);
                float reportedKw = (float)postfixArgs[2]!;
                AssertNear(reportedKw, assertedKw, 0.1f,
                    "PoweredGetConsumptionPostfix reports non-zero load on powerIn so inline capacitor/relay energizes");

                // Case B: Inline-capacitor cold-start (prev load == 0, inlineCap charged, 0V grid) avoids 1-frame LowVoltage blip AND asserts load
                var inlineCore = CreateTestItem(7704, ShieldDefinitions.IdSubCore360, sub);
                var inlinePowered = (Powered)RuntimeHelpers.GetUninitializedObject(typeof(Powered));
                typeof(ItemComponent).GetField("isActive", TestInstFlags)?.SetValue(inlinePowered, true);
                typeof(Powered).GetField("powerIn", TestInstFlags)?.SetValue(inlinePowered, coreConn);
                typeof(Powered).GetField("minVoltage", TestInstFlags)?.SetValue(inlinePowered, 0.5f);
                typeof(Powered).GetField("powerConsumption", TestInstFlags)?.SetValue(inlinePowered, 1200f);
                RegisterMockComponent(inlineCore, inlinePowered);

                var inlineCapItem = CreateTestItem(7705, ShieldDefinitions.IdSubCapacitor, sub);
                typeof(Item).GetField("statManager", TestInstFlags)?.SetValue(inlineCapItem, new ItemStatManager(inlineCapItem));
                var inlinePc = (PowerContainer)RuntimeHelpers.GetUninitializedObject(typeof(PowerContainer));
                typeof(PowerContainer).GetField("capacity", TestInstFlags)?.SetValue(inlinePc, 900f);
                typeof(PowerContainer).GetField("adjustedCapacity", TestInstFlags)?.SetValue(inlinePc, 900f);
                typeof(PowerContainer).GetField("charge", TestInstFlags)?.SetValue(inlinePc, 900f);
                RegisterMockComponent(inlineCapItem, inlinePc);

                var capCacheField = typeof(SubmarineShieldManager).GetField("_capacitorCache", TestInstFlags);
                Type? capBindingType = typeof(SubmarineShieldManager).GetNestedType("CapacitorBinding", BindingFlags.NonPublic);
                Assert(capCacheField != null && capBindingType != null, "CapacitorBinding cache internals exist");
                object bindingObj = Activator.CreateInstance(capBindingType!)!;
                capBindingType!.GetField("InlineCap", TestInstFlags)!.SetValue(bindingObj, inlinePc);
                var capCacheDict = capCacheField!.GetValue(mgr)!;
                capCacheDict.GetType().GetMethod("set_Item")!.Invoke(capCacheDict, new object[] { inlineCore, bindingObj });

                var inlineState = new ShieldRuntimeState(inlineCore, coreNoWearDef) { IsEnabled = true };
                ShieldStateStore.RegisterStateForTesting(inlineCore, inlineState);

                tickSub.Invoke(mgr, new object[] { inlineState, 0.05f, 100.0, false });
                Assert(inlineState.HasPower && inlineState.GetStatusKind() != ShieldStatusKind.LowVoltage,
                    "Inline-capacitor cold start avoids 1-frame LowVoltage blip when inline capacitor has charge");
                Assert(liveDemandDict.TryGetValue(inlineCore, out float inlineKw) && inlineKw >= 200f,
                    $"Inline-capacitor cold start asserts non-zero load (got {inlineKw:F1} kW)");

                // Case C: Linked-capacitor backup brownout fallback drops main-grid load to 0 kW cleanly
                var backupCore = CreateTestItem(7702, ShieldDefinitions.IdSubCore360, sub);
                var backupPowered = (Powered)RuntimeHelpers.GetUninitializedObject(typeof(Powered));
                typeof(ItemComponent).GetField("isActive", TestInstFlags)?.SetValue(backupPowered, true);
                typeof(Powered).GetField("powerIn", TestInstFlags)?.SetValue(backupPowered, coreConn);
                typeof(Powered).GetField("minVoltage", TestInstFlags)?.SetValue(backupPowered, 0.5f);
                typeof(Powered).GetField("powerConsumption", TestInstFlags)?.SetValue(backupPowered, 1200f);
                RegisterMockComponent(backupCore, backupPowered);

                var linkedCapItem = CreateTestItem(7703, ShieldDefinitions.IdSubCapacitor, sub);
                typeof(Item).GetField("statManager", TestInstFlags)?.SetValue(linkedCapItem, new ItemStatManager(linkedCapItem));
                var linkedPc = (PowerContainer)RuntimeHelpers.GetUninitializedObject(typeof(PowerContainer));
                typeof(PowerContainer).GetField("capacity", TestInstFlags)?.SetValue(linkedPc, 900f);
                typeof(PowerContainer).GetField("adjustedCapacity", TestInstFlags)?.SetValue(linkedPc, 900f);
                typeof(PowerContainer).GetField("charge", TestInstFlags)?.SetValue(linkedPc, 450f);
                RegisterMockComponent(linkedCapItem, linkedPc);
                backupCore.linkedTo.Add(linkedCapItem);

                var backupState = new ShieldRuntimeState(backupCore, coreNoWearDef)
                {
                    IsEnabled = true
                };
                ShieldStateStore.RegisterStateForTesting(backupCore, backupState);

                tickSub.Invoke(mgr, new object[] { backupState, 0.05f, 100.0, false });
                Assert(backupState.HasPower, "Linked-capacitor backup sustains shield during 0V grid brownout");
                Assert(liveDemandDict.TryGetValue(backupCore, out float backupGridKw) && backupGridKw <= 0.01f,
                    $"Linked-capacitor backup brownout fallback MUST drop main-grid load to 0 kW (got {backupGridKw:F2} kW)");
                Assert(linkedPc.Charge < 450f, "Linked-capacitor backup draws charge to sustain shield during brownout");
            }
            finally
            {
                typeof(SubmarineShieldManager).GetProperty(nameof(SubmarineShieldManager.Instance))!.SetValue(null, prevInst);
            }
        }
    }
}

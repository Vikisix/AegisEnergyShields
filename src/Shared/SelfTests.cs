using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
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
    /// <summary>
    /// Built-in automated test suite invoked via F3 console command <c>aegis_selftest</c>.
    /// Verifies ShieldMath geometry (~140 px outer ellipse swept + hitscan, 180 px Sanctuary Dome,
    /// 0/360 angle wrapping, outward friendly-fire filter), absorption/overflow math, EMP/energy/underwater
    /// multipliers, recharge/collapse/EMP timer stepping, double-360 stacking rules, survival bypass rules,
    /// and ShieldDefinitions completeness.
    /// </summary>
    public static class SelfTests
    {
        public readonly struct TestSummary
        {
            public readonly int Passed;
            public readonly int Failed;
            public readonly List<string> Logs;

            public TestSummary(int passed, int failed, List<string> logs)
            {
                Passed = passed;
                Failed = failed;
                Logs = logs;
            }
        }

        public static TestSummary RunAll()
        {
            int passed = 0;
            int failed = 0;
            var logs = new List<string>();

            void RunCase(string name, Action body)
            {
                try
                {
                    body();
                    passed++;
                    logs.Add($"[PASS] {name}");
                }
                catch (Exception ex)
                {
                    failed++;
                    logs.Add($"[FAIL] {name}: {ex.Message}");
                }
            }

            RunCase("Angle_Normalization_And_Wrap", TestAngleWrap);
            RunCase("Angle_Arc_Coverage_Wraparound", TestArcCoverage);
            RunCase("Ellipse_140px_SweptSegment_HitAndMiss", TestEllipseSweptSegment);
            RunCase("Ellipse_140px_HitscanRay_HitAndCutoff", TestEllipseHitscanRay);
            RunCase("SanctuaryDome_180px_SweptAndHitscan", TestDomeCircleIntersections);
            RunCase("OutwardFriendlyShot_OneWayFilter", TestOutwardFriendlyFilter);
            RunCase("Absorption_Full_And_OverflowBleedThrough", TestAbsorptionAndOverflow);
            RunCase("Absorption_EMP_Energy_Underwater_FrontBoost", TestMultipliers);
            RunCase("StateStep_Delay_Lockout_EmpLockout_Recharge", TestStateStepTimers);
            RunCase("Stacking_Double360_Interference_And_Override", TestDouble360Stacking);
            RunCase("Afflictions_Bypass_Emp_Energy_Classification", TestAfflictionClassification);
            RunCase("Definitions_All14Shields_Valid", TestDefinitionsCompleteness);

            // Dedicated regression tests for UI, PowerContainer, Grid Load, and Power Balance fixes
            RunCase("Bug1B_CustomInterfaceSignalSuppression", TestBug1BCustomInterfaceSignalSuppression);
            RunCase("Bug1C_StatusClassification_And_TelemetryQuantization", TestBug1CStatusAndTelemetry);
            RunCase("Bug2A2B_Capacitor_SustainDuration_And_RechargeMath", TestBug2A2BCapacitorMath);
            RunCase("Bug2C_PrimaryPoweredGuard_ExcludesLightAndCapacitor", TestBug2CPrimaryPoweredGuard);
            RunCase("Bug2D_LinkedCapacitor_PeakAssist_And_DefaultStates", TestBug2DPeakAssistAndDefaults);
            RunCase("PowerBalance_Aegis360_Draw_And_ThermalWear", TestPowerBalanceAndThermalWear);

            // Diegetic UI, Focus Mode, Two-Tier 360° Cores, 16-bit Control Protocol & Submarine Diagram regression tests
            RunCase("FocusMode_Coverage_DrainMult_And_Knockback", TestFocusModeCoverageDrainAndKnockback);
            RunCase("FocusMode_PowerDraw_And_CrushDepthDisabled", TestFocusModePowerAndCrushDepth);
            RunCase("TwoTierCores_BaseVsHeavy_Stats_EmpAndFocus", TestTwoTierCoresBaseVsHeavyAndVanguard);
            RunCase("ControlProtocol_Flags16_And_RechargeQuantization", TestControlProtocolFlagsAndQuantization);
            RunCase("DiagramCoordinate_BearingConversion", TestDiagramBearingConversion);

            // Playtest polish regression tests (Bugs #1, #2, #4, #7, #8)
            RunCase("Bug1_NoFalseRecharging_WithoutBattery", TestBug1NoFalseRechargingWithoutBattery);
            RunCase("Bug2_HeliosBelt_StatusInterference_And_NoBattery", TestBug2HeliosBeltInterferenceAndNoBattery);
            RunCase("Bug4_DomeRadius_PowerScale_Clamping_And_Quantization", TestBug4DomeRadiusPowerScaleClampingAndQuantization);
            RunCase("Bug7_DirectionalAim_FlagsBit9_And_IdleDrainZero", TestBug7DirectionalAimFlagsBit9AndIdleDrainZero);
            RunCase("Bug8_ConformalEllipseArc_AlwaysOutsideSubmarine", TestBug8ConformalEllipseArcAlwaysOutsideSubmarine);

            // BaroModDoc compliance regression tests (persistence, unload hygiene, cached events, reliable net sync)
            RunCase("Persistence_FiniteFloat_And_RechargeClamp", TestPersistenceFiniteFloatAndRechargeClamp);
            RunCase("Persistence_TwoTierCores_And_UpgradedMaxHp_RoundTrip", TestPersistenceTwoTierCoresAndUpgradedMaxHp);
            RunCase("StateStore_ResetAll_ClearsConditionalWeakTables_And_ReRegisters", TestStateStoreResetAllClearsWeakTables);
            RunCase("EventHub_CachedInvocationDispatch_And_UnsubscribeSafety", TestEventHubCachedDispatchAndUnsubscribeSafety);
            RunCase("NetSync_RequiresReliableStateSync_DiscreteVsContinuous", TestRequiresReliableStateSync);

            // Native Barotrauma v1.15+ IBarotraumaPlugin migration regression tests
            RunCase("NativePlugin_Lifecycle_Init_OnContentLoaded_Dispose_Idempotent", TestNativePluginLifecycleIdempotent);
            RunCase("NativeSettings_All8Settings_Schema_Bounds_And_NonFiniteClamp", TestNativeSettingsSchemaAndClamp);
            RunCase("NativeNet_PacketPayload_RoundTrip_And_BoundsRejection", TestNativeNetPacketRoundTripAndBounds);
            RunCase("NativeUnload_StaticRootsCleared_AfterDispose", TestNativeUnloadStaticRootsCleared);
            RunCase("NativeCompat_V1SaveAttributes_RoundTrip", TestNativeCompatV1SaveAttributesRoundTrip);

            // Audit regression tests
            RunCase("Audit_ElongatedEllipse_OutwardFriendlyShot", TestAuditElongatedEllipseOutwardFriendlyShot);
            RunCase("Audit_ComputeAbsorption_HardenedMultipliers_And_NaN", TestAuditComputeAbsorptionHardenedAndNaN);
            RunCase("Audit_PeriscopeAngle_ClockwiseToWorldCCW", TestAuditPeriscopeAngleConversion);
            RunCase("Audit_SyncFlags_IsRechargingBit11_And_HasPower", TestAuditSyncFlagsBit11AndHasPower);
            RunCase("Audit_EnergyAfflictions_ExcludesEmp", TestAuditEnergyAfflictionsExcludesEmp);
            RunCase("Audit_DlcTechTree_NoGridCollision", TestAuditDlcTechTreeNoGridCollision);

            // Console-only generators & per-unit console control regression tests
            RunCase("ConsoleOnly_DirectGeneratorControlRejected", TestConsoleOnlyDirectGeneratorControlRejected);
            RunCase("Console_DeterministicTargetOrder_And_SetFixedMode", TestConsoleDeterministicOrderAndSetFixedMode);
            RunCase("Console_PerUnitTargetItemId_Scoping_And_OutOfGridRejection", TestConsolePerUnitTargetScopingAndOutOfGridRejection);
            RunCase("Console_NoAllGrid_IndividualManualActivation_PreservesStacking", TestConsoleNoAllGridIndividualManualActivationPreservesStacking);

            // Straight handheld barrier geometry & active battery drain regression tests
            RunCase("StraightBarrier_Basis_Segment_And_BlockMath", TestStraightBarrierBasisSegmentAndBlockMath);
            RunCase("ActiveBatteryDrain_All5Items_ImpactCost_Slots_And_ZeroSnap", TestActiveBatteryDrainAll5ItemsImpactSlotsAndZeroSnap);

            // Turret rotation limits, turret-anchored local umbrella geometry & fixed retrofit barrier tests
            RunCase("Turret_RotationLimits_CW_To_World_RoundTrip", TestTurretRotationLimitsCwToWorldRoundTrip);
            RunCase("Turret_ClampBearing_EdgeClampA1_And_MirrorFlipX", TestTurretClampBearingEdgeClampAndFlipX);
            RunCase("Turret_LocalCoverage_MeleeUnderDish_And_OutOfRange", TestTurretLocalCoverageMeleeAndOutOfRange);
            RunCase("Turret_SegmentAndRay_InwardHit_And_OutwardPassthrough", TestTurretSegmentAndRayInwardHitAndOutwardPassthrough);
            RunCase("Turret_MountQuantization_Persistence_And_ConsoleClamp", TestTurretMountQuantizationPersistenceAndConsoleClamp);
            RunCase("Retrofit_FixedBarrier_AutoEnable_Snap_And_ConsoleFilter", TestRetrofitFixedBarrierAutoEnableSnapAndConsoleFilter);

            // Outpost Station Upgrades, Item.Load 5-param / pendingswap persistence, AllowSwapping gating, full-body Personal 360° aura, Adaptive Rounded Box & Strict Rim Repulsion
            RunCase("Persistence_ItemLoad_MultiParam_Binding", TestPersistenceItemLoadMultiParamBinding);
            RunCase("Persistence_PendingSwap_HpReset_And_TurretLimits", TestPersistencePendingSwapHpResetAndTurretLimits);
            RunCase("Upgrades_Reboot_Hardening_And_EfficiencyLv6Floor", TestUpgradesRebootHardeningAndEfficiencyLv6Floor);
            RunCase("Swappable_Attachable_AllowSwapping_MountedGating", TestSwappableAttachableAllowSwappingMountedGating);
            RunCase("Personal360_FullBodyEnvelope_StandingSwimmingCrouching", TestPersonal360FullBodyEnvelopeStandingSwimmingCrouching);
            RunCase("SubmarineEnvelope_AdaptiveRoundedBox_Overhang_Sdf_And_Intersections", TestSubmarineEnvelopeAdaptiveRoundedBoxOverhangSdfAndIntersections);
            RunCase("RimRepulsion_StrictAntiCheese_MassCurve_And_TeamGating", TestRimRepulsionStrictAntiCheeseMassCurveAndTeamGating);

            // Local 1-click Breach-Seal switch, Periscope Hybrid T3 turret control & streamlined Bridge Console scope
            RunCase("ConsoleScope_CoresAndRetrofitsOnly_ExcludesTurretsAndBreachSeal", TestConsoleScopeCoresAndRetrofitsOnlyExcludesTurretsAndBreachSeal);
            RunCase("Periscope_HybridT3_TapToggle_HoldOvercharge_And_ButtonPulse", TestPeriscopeHybridT3TapToggleHoldOverchargeAndButtonPulse);
            RunCase("BreachSeal_LocalSwitch_MountedGating_And_ControllerSync", TestBreachSealLocalSwitchMountedGatingAndControllerSync);
            RunCase("BreachSeal_Capping_RoomScoping_Spillover_And_TrafficLightVisuals", TestBreachSealCappingRoomScopingSpilloverAndTrafficLightVisuals);

            // Heavy Bulwark Aegis-Link prosthetic arm: geometry, ally cover, single-arm install limit & RMB anchor lock
            RunCase("Personal_ProstheticAmbidextrousAndCompactArc", TestPersonalProstheticAmbidextrousAndCompactArc);
            RunCase("Personal_ProstheticBulwark_AllyCover_And_OutwardFriendlyFire", TestPersonalProstheticBulwarkAllyCoverAndOutwardFriendlyFire);
            RunCase("Personal_Prosthetic_SingleArmLimit_And_ImmobilizeLock", TestPersonalProstheticSingleArmLimitAndImmobilizeLock);

            // Cybernetic weapon prosthetics: Hardlight Energy Blade & Anti-Alien Arc Disruptor (fuel rods, dark-core & swept blade)
            RunCase("ProstheticWeapon_Blade_PoweredVsUnpowered_Fulgurium_And_BatteryDrain", TestProstheticWeaponBladePoweredVsUnpoweredAndBatteryDrain);
            RunCase("ProstheticWeapon_Arc_OverloadMultipliers_And_AlienMachinePredicates", TestProstheticWeaponArcOverloadAndAlienMachinePredicates);
            RunCase("ProstheticWeapon_Arc_TeamSafeFilter_And_FriendlySubProtection", TestProstheticWeaponArcTeamSafeFilterAndFriendlySubProtection);
            RunCase("ProstheticWeapon_Arc_ChainSelection_Falloff_And_MaxHops", TestProstheticWeaponArcChainSelectionFalloffAndMaxHops);
            RunCase("ProstheticWeapon_CyberArcPacket_RoundTrip_Flags_And_Bounds", TestProstheticWeaponCyberArcPacketRoundTripAndBounds);
            RunCase("ProstheticWeapon_DualProstheticPairing_AllowsBulwarkPlusWeaponArm", TestProstheticWeaponDualProstheticPairingAllowsBulwarkPlusWeaponArm);
            RunCase("ProstheticWeapon_FuelRodProfiles_All5Kinds_PaletteAndScaling", TestProstheticWeaponFuelRodProfilesAll5KindsPaletteAndScaling);
            RunCase("ProstheticWeapon_BladeSweep_PointToSegmentDistSq_And_SegmentMath", TestProstheticWeaponBladeSweepPointToSegmentAndSegmentMath);
            RunCase("ProstheticWeapon_FindProjectileGuard_ResolvesAndSuppressesArcEmitter", TestProstheticWeaponFindProjectileGuardResolvesAndSuppressesArcEmitter);
            RunCase("ProstheticWeapon_BladeInstability_And_AgitationMath", TestBladeInstabilityAndAgitationMath);
            RunCase("LeftArm_LeftForearm_LeftHand_BehindArmOcclusion_And_DepthGuards", TestLeftArmLeftForearmLeftHandBehindArmOcclusionAndDepthGuards);

            // 2-tier Combat Shielded Diving Suits: UnderwaterSealed, PressureProtection instant clamp, headlamp preservation, battery filter & stacking
            RunCase("Personal_DivingSuit_UnderwaterSealed_BypassDrainAndEmp_KeepCooling", TestPersonalDivingSuitUnderwaterSealedBypassDrainAndEmpKeepCooling);
            RunCase("Personal_DivingSuit_PressureBoost_And_InstantClampOnCollapse", TestPersonalDivingSuitPressureBoostAndInstantClampOnCollapse);
            RunCase("Personal_DivingSuit_IsShieldStatusLight_PreservesHeadlamp", TestPersonalDivingSuitIsShieldStatusLightPreservesHeadlamp);
            RunCase("Personal_DivingSuit_BatteryFilter_IgnoresOxygenTank", TestPersonalDivingSuitBatteryFilterIgnoresOxygenTank);
            RunCase("Personal_DivingSuit_StackingAndPairing_WithHeliosBulwarkAndWeaponArms", TestPersonalDivingSuitStackingAndPairingWithHeliosBulwarkAndWeaponArms);

            // Exterior EVA hull mount attach flow, team compatibility, fresh-vs-reload classification, placement guards & flush body snap
            RunCase("ExteriorMount_AttachFlow_TeamFilter_ReloadAndBlockReasons", TestExteriorMountAttachFlowTeamFilterReloadAndBlockReasons);
            RunCase("ExteriorMount_EvaluatePlacement_NullInvalidAndTagGuards", TestExteriorMountEvaluatePlacementNullInvalidAndTagGuards);
            RunCase("ExteriorMount_BodySurfaceSnap_FlushOffsetsAndClamping", TestExteriorMountBodySurfaceSnapFlushOffsetsAndClamping);

            // Crafting quality scaling (+8%/+16%/+24%), prosthetic weapon no-double-dip, recharge stacking & Client shop tooltip QoL
            RunCase("Quality_Multiplier_Clamping_And_EffectiveMaxHp_Stacking", TestQualityMultiplierAndEffectiveMaxHpStacking);
            RunCase("Quality_ProstheticWeapon_Multiplier_NoDoubleDip_And_Scaling", TestProstheticWeaponQualityMultiplierNoDoubleDip);
            RunCase("Quality_RechargeStacking_And_ShopTooltip_Formatting", TestQualityRechargeStackingAndShopTooltipFormatting);

            // Version-resilient Harmony target resolution & exact patch-parameter binding — total 93 tests
            RunCase("Harmony_AllTargetsResolveAndBindParameters", TestAllHarmonyTargetsResolveAndBindParameters);

            return new TestSummary(passed, failed, logs);
        }

        public static void RunAndPrint()
        {
            var summary = RunAll();
            PrintLine("=== Aegis Energy Shields Self-Test Suite ===", Color.Cyan);
            for (int i = 0; i < summary.Logs.Count; i++)
            {
                string line = summary.Logs[i];
                Color c = line.StartsWith("[PASS]", StringComparison.Ordinal) ? Color.LightGreen : Color.OrangeRed;
                PrintLine(line, c);
            }

            Color totalColor = summary.Failed == 0 ? Color.LightGreen : Color.Red;
            PrintLine(
                $"=== Result: {summary.Passed} passed, {summary.Failed} failed ===",
                totalColor);
        }

        private static void PrintLine(string line, Color color)
        {
            try
            {
                var console = AegisServices.DebugConsole;
                if (console != null)
                {
                    console.NewMessage(line, color);
                    return;
                }
                DebugConsole.NewMessage(line, color);
            }
            catch { }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) { throw new Exception(msg); }
        }

        private static void AssertNear(float actual, float expected, float tol, string label)
        {
            if (Math.Abs(actual - expected) > tol)
            {
                throw new Exception($"{label}: expected {expected:F4} +/- {tol:F4}, got {actual:F4}");
            }
        }

        private static void TestAngleWrap()
        {
            AssertNear(ShieldMath.NormalizeAngleDeg(0f), 0f, 1e-3f, "Norm(0)");
            AssertNear(ShieldMath.NormalizeAngleDeg(360f), 0f, 1e-3f, "Norm(360)");
            AssertNear(ShieldMath.NormalizeAngleDeg(-30f), 330f, 1e-3f, "Norm(-30)");
            AssertNear(ShieldMath.NormalizeAngleDeg(750f), 30f, 1e-3f, "Norm(750)");

            AssertNear(ShieldMath.DeltaAngleDeg(10f, 350f), 20f, 1e-3f, "Delta(10,350)");
            AssertNear(ShieldMath.DeltaAngleDeg(350f, 10f), -20f, 1e-3f, "Delta(350,10)");
            AssertNear(Math.Abs(ShieldMath.DeltaAngleDeg(0f, 180f)), 180f, 1e-3f, "Delta(0,180)");
        }

        private static void TestArcCoverage()
        {
            // 140-deg arc centered at 0 deg covers [290, 360) U [0, 70]
            Assert(ShieldMath.IsAngleInArc(0f, 0f, 140f), "0 in 140@0");
            Assert(ShieldMath.IsAngleInArc(355f, 0f, 140f), "355 in 140@0");
            Assert(ShieldMath.IsAngleInArc(295f, 0f, 140f), "295 in 140@0");
            Assert(ShieldMath.IsAngleInArc(69f, 0f, 140f), "69 in 140@0");
            Assert(!ShieldMath.IsAngleInArc(90f, 0f, 140f), "90 NOT in 140@0");
            Assert(!ShieldMath.IsAngleInArc(180f, 0f, 140f), "180 NOT in 140@0");
            Assert(!ShieldMath.IsAngleInArc(260f, 0f, 140f), "260 NOT in 140@0");

            // 110-deg arc centered at 350 deg wraps past 0 to 45 deg
            Assert(ShieldMath.IsAngleInArc(40f, 350f, 110f), "40 in 110@350");
            Assert(!ShieldMath.IsAngleInArc(60f, 350f, 110f), "60 NOT in 110@350");

            // 360-deg full coverage
            Assert(ShieldMath.IsAngleInArc(213f, 12f, 360f), "Any angle in 360");
        }

        private static void TestEllipseSweptSegment()
        {
            // Simulated sub half-extents (600 x 250) + 140 px outer envelope => rx=740, ry=390
            Vector2 center = new Vector2(1000f, 500f);
            float rx = 740f;
            float ry = 390f;

            // Incoming shot from right crossing boundary at x = 1740
            bool hit = ShieldMath.TryIntersectSegmentEllipse(
                new Vector2(2000f, 500f),
                new Vector2(1500f, 500f),
                center, rx, ry,
                out Vector2 hitPos, out float t);

            Assert(hit, "Frontal swept shot should hit ellipse");
            AssertNear(hitPos.X, 1740f, 1.0f, "Ellipse hit X");
            AssertNear(hitPos.Y, 500f, 1.0f, "Ellipse hit Y");
            AssertNear(t, (2000f - 1740f) / 500f, 0.01f, "Ellipse hit t");

            // Diagonal shot from top-right
            bool diagHit = ShieldMath.TryIntersectSegmentEllipse(
                new Vector2(1740f, 1000f),
                new Vector2(1000f, 500f),
                center, rx, ry,
                out Vector2 diagPos, out float diagT);
            Assert(diagHit && diagT > 0f && diagT < 1f, "Diagonal shot should intersect ellipse");
            float normEq = ((diagPos.X - center.X) / rx) * ((diagPos.X - center.X) / rx) +
                           ((diagPos.Y - center.Y) / ry) * ((diagPos.Y - center.Y) / ry);
            AssertNear(normEq, 1.0f, 0.01f, "Diagonal hit lies on ellipse boundary");

            // Shot flying well above the envelope should miss
            bool miss = ShieldMath.TryIntersectSegmentEllipse(
                new Vector2(0f, 1200f),
                new Vector2(2000f, 1200f),
                center, rx, ry,
                out _, out _);
            Assert(!miss, "Overhead shot should miss ellipse");
        }

        private static void TestEllipseHitscanRay()
        {
            Vector2 center = new Vector2(0f, 0f);
            float rx = 740f;
            float ry = 390f;

            // Pulse laser fired downward from y=900 with range 2000 hits top of envelope at y=390
            bool hit = ShieldMath.TryIntersectRayEllipse(
                new Vector2(0f, 900f),
                new Vector2(0f, -1f),
                2000f,
                center, rx, ry,
                out Vector2 hitPos, out float t);

            Assert(hit, "Vertical hitscan laser should hit envelope");
            AssertNear(hitPos.X, 0f, 1.0f, "Hitscan X");
            AssertNear(hitPos.Y, 390f, 1.0f, "Hitscan Y");
            AssertNear(t, (900f - 390f) / 2000f, 0.01f, "Hitscan t");

            // Short-range laser stopping before envelope must NOT hit
            bool shortMiss = ShieldMath.TryIntersectRayEllipse(
                new Vector2(0f, 900f),
                new Vector2(0f, -1f),
                400f,
                center, rx, ry,
                out _, out _);
            Assert(!shortMiss, "Out-of-range laser should not hit envelope");
        }

        private static void TestDomeCircleIntersections()
        {
            Vector2 domeCenter = new Vector2(200f, 100f);
            float radius = 180f;

            // Swept bullet from left crossing x = 20
            bool swept = ShieldMath.TryIntersectSegmentCircle(
                new Vector2(-100f, 100f),
                new Vector2(100f, 100f),
                domeCenter, radius,
                out Vector2 hitPos, out float t);
            Assert(swept, "Incoming shot should hit 180px Sanctuary Dome");
            AssertNear(hitPos.X, 20f, 1.0f, "Dome swept X");
            AssertNear(t, 120f / 200f, 0.01f, "Dome swept t");

            // Hitscan laser from outside right hitting x = 380
            bool ray = ShieldMath.TryIntersectRayCircle(
                new Vector2(600f, 100f),
                new Vector2(-1f, 0f),
                500f,
                domeCenter, radius,
                out Vector2 rayHit, out _);
            Assert(ray, "Hitscan laser should hit 180px Sanctuary Dome");
            AssertNear(rayHit.X, 380f, 1.0f, "Dome ray X");
        }

        private static void TestOutwardFriendlyFilter()
        {
            Vector2 center = new Vector2(0f, 0f);
            Vector2 hitRight = new Vector2(180f, 0f);

            // Friendly firing from inside dome outward -> PASS
            bool friendlyOut = ShieldMath.IsOutwardFriendlyShot(
                launchPos: new Vector2(20f, 0f),
                hitPos: hitRight,
                vel: new Vector2(500f, 0f),
                envCenter: center,
                isInsideOrigin: true,
                isFriendlyTeam: true);
            Assert(friendlyOut, "Friendly shot originating inside going outward must pass");

            // Hostile firing from outside dome inward -> BLOCK
            bool hostileIn = ShieldMath.IsOutwardFriendlyShot(
                launchPos: new Vector2(400f, 0f),
                hitPos: hitRight,
                vel: new Vector2(-500f, 0f),
                envCenter: center,
                isInsideOrigin: false,
                isFriendlyTeam: false);
            Assert(!hostileIn, "Hostile incoming shot must be blocked");

            // Hostile firing from inside outward -> BLOCK (not friendly team)
            bool hostileOut = ShieldMath.IsOutwardFriendlyShot(
                launchPos: new Vector2(20f, 0f),
                hitPos: hitRight,
                vel: new Vector2(500f, 0f),
                envCenter: center,
                isInsideOrigin: true,
                isFriendlyTeam: false);
            Assert(!hostileOut, "Hostile team shot should not receive friendly pass-through");

            // Friendly outside firing straight inward at shield -> BLOCK (protect against friendly fire from outside)
            bool friendlyInwardFromOutside = ShieldMath.IsOutwardFriendlyShot(
                launchPos: new Vector2(400f, 0f),
                hitPos: hitRight,
                vel: new Vector2(-500f, 0f),
                envCenter: center,
                isInsideOrigin: false,
                isFriendlyTeam: true);
            Assert(!friendlyInwardFromOutside, "Inward shot from outside should be intercepted");
        }

        private static void TestAbsorptionAndOverflow()
        {
            // Full absorption
            var full = ShieldMath.ComputeAbsorption(150f, 40f, false, false, 3.5f, 1.5f, false, 1.0f);
            AssertNear(full.Absorbed, 40f, 1e-3f, "Full absorb amount");
            AssertNear(full.RemainingHp, 110f, 1e-3f, "Full absorb rem HP");
            AssertNear(full.OverflowRatio, 0f, 1e-3f, "Full absorb overflow");
            Assert(!full.Broke, "Shield should not break");

            // Massive hit breaks shield & bleeds 75% excess through (25 HP vs 100 damage)
            var broke = ShieldMath.ComputeAbsorption(25f, 100f, false, false, 3.5f, 1.5f, false, 1.0f);
            AssertNear(broke.Absorbed, 25f, 1e-3f, "Partial absorb amount");
            AssertNear(broke.RemainingHp, 0f, 1e-3f, "Partial absorb rem HP");
            AssertNear(broke.OverflowRatio, 0.75f, 1e-3f, "Partial absorb overflow ratio");
            Assert(broke.Broke, "Shield must report Broke=true");

            // Already-depleted shield passes 100% damage through
            var empty = ShieldMath.ComputeAbsorption(0f, 60f, false, false, 3.5f, 1.5f, false, 1.0f);
            AssertNear(empty.OverflowRatio, 1.0f, 1e-3f, "Depleted overflow");
            Assert(!empty.Broke, "Already-empty shield does not re-trigger break");
        }

        private static void TestMultipliers()
        {
            // Dry EMP 3.5x: 20 raw -> 70 effective
            var empDry = ShieldMath.ComputeAbsorption(150f, 20f, isEmp: true, isEnergy: false, 3.5f, 1.5f, isUnderwater: false, 1.0f);
            AssertNear(empDry.EffectiveDamage, 70f, 1e-3f, "EMP dry 3.5x");

            // Underwater EMP 3.5x * 1.25 = 4.375x: 20 raw -> 87.5 effective
            var empWet = ShieldMath.ComputeAbsorption(150f, 20f, isEmp: true, isEnergy: false, 3.5f, 1.5f, isUnderwater: true, 1.0f);
            AssertNear(empWet.EffectiveDamage, 87.5f, 1e-3f, "EMP underwater +25%");

            // Dry energy weapon 1.5x: 40 raw -> 60 effective
            var energy = ShieldMath.ComputeAbsorption(150f, 40f, isEmp: false, isEnergy: true, 3.5f, 1.5f, isUnderwater: false, 1.0f);
            AssertNear(energy.EffectiveDamage, 60f, 1e-3f, "Energy 1.5x");

            // Vanguard frontal boost 0.70x: 100 raw -> 70 effective
            var vanguardFront = ShieldMath.ComputeAbsorption(260f, 100f, isEmp: false, isEnergy: false, 3.5f, 1.5f, isUnderwater: false, frontBoostMult: 0.70f);
            AssertNear(vanguardFront.EffectiveDamage, 70f, 1e-3f, "Vanguard front 0.70x");
        }

        private static void TestStateStepTimers()
        {
            // During recharge delay, HP must not restore
            var s1 = ShieldMath.StepRechargeState(50f, 150f, delayTimer: 3.0f, lockoutTimer: 0f, empLockoutTimer: 0f, rechargeRate: 20f, availableEnergyHp: 100f, dt: 1.0f);
            AssertNear(s1.NewHp, 50f, 1e-3f, "No recharge during delay");
            AssertNear(s1.NewDelayTimer, 2.0f, 1e-3f, "Delay decrements");

            // During EMP lockout, HP must not restore even if delay is 0
            var s2 = ShieldMath.StepRechargeState(0f, 150f, delayTimer: 0f, lockoutTimer: 0f, empLockoutTimer: 5.0f, rechargeRate: 20f, availableEnergyHp: 100f, dt: 1.0f);
            AssertNear(s2.NewHp, 0f, 1e-3f, "No recharge during EMP lockout");
            AssertNear(s2.NewEmpLockoutTimer, 4.0f, 1e-3f, "EMP lockout decrements");

            // Active recharge capped by available battery energy
            var s3 = ShieldMath.StepRechargeState(100f, 150f, 0f, 0f, 0f, rechargeRate: 20f, availableEnergyHp: 8f, dt: 1.0f);
            AssertNear(s3.NewHp, 108f, 1e-3f, "Battery-capped recharge");
            AssertNear(s3.HpRestored, 8f, 1e-3f, "HpRestored equals energy cap");

            // Reaching full charge clamps at maxHp and sets JustRechargedFull
            var s4 = ShieldMath.StepRechargeState(145f, 150f, 0f, 0f, 0f, rechargeRate: 20f, availableEnergyHp: 50f, dt: 1.0f);
            AssertNear(s4.NewHp, 150f, 1e-3f, "Clamps at maxHp");
            Assert(s4.JustRechargedFull, "JustRechargedFull flag set");
        }

        private static void TestDouble360Stacking()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Helios def exists");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Vanguard def exists");

            var heliosState = new ShieldRuntimeState(null!, heliosDef) { IsEnabled = true };
            var vanguardState = new ShieldRuntimeState(null!, vanguardDef) { IsEnabled = true };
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
            ShieldDefinitions.EnsureLoaded();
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
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubBreachSeal,
                ShieldDefinitions.IdSubPhaseEmp
            };

            foreach (string id in expected)
            {
                Assert(ShieldDefinitions.TryGet(id, out var def), $"Missing ShieldDefinition for '{id}'");
                Assert(def.MaxHp > 0f, $"{id} MaxHp must be > 0");
                Assert(def.ArcWidthDegrees > 0f && def.ArcWidthDegrees <= 360f, $"{id} ArcWidthDegrees valid");
                Assert(def.RechargeRate > 0f, $"{id} RechargeRate must be > 0");
            }

            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisCombatDivingSuit, out var combatSuit), "Combat diving suit def exists");
            Assert(combatSuit.Category == ShieldCategory.Personal360 && combatSuit.Slot == "OuterClothes", "Combat diving suit Personal360/OuterClothes");
            AssertNear(combatSuit.MaxHp, 170f, 1e-4f, "Combat diving suit MaxHp == 170");
            AssertNear(combatSuit.EmergencyPressureProtectionMeters, 6000f, 1e-4f, "Combat diving suit pressure boost == 6000m");
            Assert(combatSuit.UnderwaterSealed, "Combat diving suit UnderwaterSealed == true");
            Assert(combatSuit.InterferencePriority == 2, "Combat diving suit InterferencePriority == 2");
            AssertNear(combatSuit.FrontEfficiencyMultiplier, 1.0f, 1e-4f, "Combat diving suit has no frontal reduction");
            AssertNear(combatSuit.PhaseDischargeRadiusPx, 0f, 1e-4f, "Combat diving suit has no phase discharge");

            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisAbyssDivingSuit, out var abyssSuit), "Abyssal diving suit def exists");
            Assert(abyssSuit.Category == ShieldCategory.Personal360 && abyssSuit.Slot == "OuterClothes", "Abyssal diving suit Personal360/OuterClothes");
            AssertNear(abyssSuit.MaxHp, 280f, 1e-4f, "Abyssal diving suit MaxHp == 280");
            AssertNear(abyssSuit.FrontArcDegrees, 180f, 1e-4f, "Abyssal diving suit FrontArcDegrees == 180");
            AssertNear(abyssSuit.FrontEfficiencyMultiplier, 0.75f, 1e-4f, "Abyssal diving suit FrontEfficiencyMultiplier == 0.75");
            AssertNear(abyssSuit.EmpMultiplier, 2.0f, 1e-4f, "Abyssal diving suit EmpMultiplier == 2.0");
            AssertNear(abyssSuit.EmergencyPressureProtectionMeters, 10000f, 1e-4f, "Abyssal diving suit pressure boost == 10000m");
            Assert(abyssSuit.UnderwaterSealed, "Abyssal diving suit UnderwaterSealed == true");
            Assert(abyssSuit.InterferencePriority == 2, "Abyssal diving suit InterferencePriority == 2");
            AssertNear(abyssSuit.PhaseDischargeRadiusPx, 0f, 1e-4f, "Abyssal diving suit has no phase discharge");
        }

        private static void TestBug1BCustomInterfaceSignalSuppression()
        {
            ShieldDefinitions.EnsureLoaded();
            string[] shouldSuppress =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubBreachSeal,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubConsole
            };
            foreach (string id in shouldSuppress)
            {
                Assert(ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(id),
                    $"Expected CustomInterface signal suppression=true for '{id}'");
            }

            string[] shouldNotSuppress =
            {
                "junctionbox",
                "reactor1",
                "door",
                "",
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit
            };
            foreach (string id in shouldNotSuppress)
            {
                Assert(!ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(id),
                    $"Expected CustomInterface signal suppression=false for '{id}'");
            }
            Assert(!ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(null), "null identifier must return false");
        }

        private static void TestBug1CStatusAndTelemetry()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "subshield_core_360 exists");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "subshield_breachseal exists");

            // Off (default for core)
            var st = new ShieldRuntimeState(null!, coreDef);
            Assert(st.GetStatusKind() == ShieldStatusKind.Off, "Default core status must be Off");

            // Online
            st.IsEnabled = true;
            st.HasPower = true;
            st.CurrentHp = st.MaxHp;
            st.OverchargeMode = false;
            st.RechargeDelayTimer = 0f;
            st.LockoutTimer = 0f;
            st.EmpLockoutTimer = 0f;
            Assert(st.GetStatusKind() == ShieldStatusKind.Online, "Powered full-HP core status must be Online");

            // Recharging
            st.CurrentHp = st.MaxHp * 0.5f;
            Assert(st.GetStatusKind() == ShieldStatusKind.Recharging, "Damaged recharging core must be Recharging");

            // Overcharged
            st.OverchargeMode = true;
            Assert(st.GetStatusKind() == ShieldStatusKind.Overcharged, "Overcharged core must be Overcharged");

            // LowVoltage
            st.OverchargeMode = false;
            st.HasPower = false;
            Assert(st.GetStatusKind() == ShieldStatusKind.LowVoltage, "Unpowered enabled core must be LowVoltage");

            // Collapsed
            st.HasPower = true;
            st.LockoutTimer = 8.0f;
            Assert(st.GetStatusKind() == ShieldStatusKind.Collapsed, "Locked-out core must be Collapsed");

            // EmpDisrupted (highest operational fault priority)
            st.EmpLockoutTimer = 5.0f;
            Assert(st.GetStatusKind() == ShieldStatusKind.EmpDisrupted, "EMP-locked core must be EmpDisrupted");

            // Breach-seal starts OFF by default (local 1-click switch), then ArmedStandby & Sealing once engaged
            var breach = new ShieldRuntimeState(null!, breachDef);
            breach.HasPower = true;
            breach.CurrentHp = breach.MaxHp;
            breach.ActiveSealedBreachCount = 0;
            Assert(breach.GetStatusKind() == ShieldStatusKind.Off, "Default breach seal status must be Off");
            breach.IsEnabled = true;
            Assert(breach.GetStatusKind() == ShieldStatusKind.ArmedStandby, "Enabled idle breach seal must be ArmedStandby");
            breach.ActiveSealedBreachCount = 2;
            Assert(breach.GetStatusKind() == ShieldStatusKind.Sealing, "Active breach seal must be Sealing");

            // Lossless telemetry quantization round-trip
            float[] kwCases = { 0f, 60f, 450f, 1100f, 2200f, 4800f, 6000f };
            foreach (float kw in kwCases)
            {
                ushort q = ShieldRuntimeState.QuantizePowerKw(kw);
                AssertNear(ShieldRuntimeState.DequantizePowerKw(q), kw, 0.01f, $"PowerKw round-trip ({kw})");
            }

            float[] capCases = { -1f, 0f, 25f, 84f, 100f };
            foreach (float pct in capCases)
            {
                sbyte q = ShieldRuntimeState.QuantizeCapacitorPct(pct);
                AssertNear(ShieldRuntimeState.DequantizeCapacitorPct(q), pct, 0.01f, $"CapPct round-trip ({pct})");
            }

            // 7-arg ApplySyncedState applies quantized telemetry cleanly
            st.ApplySyncedState(900f, 1200f, st.PackStateFlags(), 90f, 0f, 2200f, 84f);
            AssertNear(st.LivePowerDemandKw, 2200f, 0.01f, "Synced LivePowerDemandKw");
            AssertNear(st.LinkedCapacitorChargePct, 84f, 0.01f, "Synced LinkedCapacitorChargePct");
        }

        private static void TestBug2A2BCapacitorMath()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastionSmall), "Missing subshield_emitter_small");

            // Base Core (1,200 kW sustain) on 1,800 kW*min Shield Capacitor Bank => 90s sustain
            float baseSustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                baseCore, isEnabled: true, isOperational: true, isRecharging: false, isCollapsed: false,
                isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0,
                globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            AssertNear(baseSustainKw, 1200f, 0.5f, "Base Core sustain kW");
            AssertNear(ShieldMath.ComputeCapacitorSustainSeconds(1800f, baseSustainKw), 90f, 0.05f, "1800 kW-min @ Base Core sustain");

            // Heavy Core (2,400 kW sustain) on 1,800 kW*min Shield Capacitor Bank => 45s sustain
            float heavySustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                heavyCore, isEnabled: true, isOperational: true, isRecharging: false, isCollapsed: false,
                isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0,
                globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            AssertNear(heavySustainKw, 2400f, 0.5f, "Heavy Core sustain kW");
            AssertNear(ShieldMath.ComputeCapacitorSustainSeconds(1800f, heavySustainKw), 45f, 0.05f, "1800 kW-min @ Heavy Core sustain");

            // Bastion Small (450 kW sustain) on 900 kW*min loader bank => 120s sustain
            float bastionSustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                bastionSmall, isEnabled: true, isOperational: true, isRecharging: false, isCollapsed: false,
                isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0,
                globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            AssertNear(bastionSustainKw, 450f, 0.5f, "Bastion Small sustain kW");
            AssertNear(ShieldMath.ComputeCapacitorSustainSeconds(900f, bastionSustainKw), 120f, 0.05f, "900 kW-min loader @ Bastion Small sustain");
        }

        private static void TestBug2CPrimaryPoweredGuard()
        {
            Assert(ShieldDefinitions.IsPrimaryPoweredComponent(typeof(Powered)), "Base Powered must return true");
            Assert(!ShieldDefinitions.IsPrimaryPoweredComponent(typeof(LightComponent)), "LightComponent must return false (no 2x load)");
            Assert(!ShieldDefinitions.IsPrimaryPoweredComponent(typeof(PowerContainer)), "PowerContainer must return false");
            Assert(!ShieldDefinitions.IsPrimaryPoweredComponent(null), "null type must return false");
        }

        private static void TestBug2DPeakAssistAndDefaults()
        {
            ShieldDefinitions.EnsureLoaded();

            string[] defaultOffSubs =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubBreachSeal
            };
            foreach (string id in defaultOffSubs)
            {
                Assert(ShieldDefinitions.TryGet(id, out var d), $"Missing def {id}");
                Assert(!d.DefaultEnabled, $"{id} must default to DefaultEnabled=false");
                var runtime = new ShieldRuntimeState(null!, d);
                Assert(!runtime.IsEnabled, $"{id} runtime state must initialize OFF");
            }

            string[] defaultOnSubs =
            {
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge
            };
            foreach (string id in defaultOnSubs)
            {
                Assert(ShieldDefinitions.TryGet(id, out var d), $"Missing def {id}");
                Assert(d.DefaultEnabled, $"{id} must default to DefaultEnabled=true (auto-active once installed & powered)");
                Assert(new ShieldRuntimeState(null!, d).IsEnabled, $"{id} runtime state must initialize ON");
            }

            // Peak assist: 4,800 kW total vs 2,200 kW sustain => 2,600 kW spike offloaded onto 450 kW*min cap
            ShieldMath.ComputeCapacitorPeakAssist(4800f, 2200f, 450f, 1.0f, out float gridKw, out float capDrain);
            AssertNear(gridKw, 2200f, 0.5f, "Full peak assist leaves sustain load on grid");
            AssertNear(capDrain, 2600f / 60f, 0.05f, "Full peak assist capacitor drain kW-min");

            // Partial cap: only 20 kW*min left => clamps drain at 20 kW*min (= 1,200 kW for 1s), grid gets 3,600 kW
            ShieldMath.ComputeCapacitorPeakAssist(4800f, 2200f, 20f, 1.0f, out float partialGridKw, out float partialDrain);
            AssertNear(partialDrain, 20f, 0.01f, "Capacitor drain must never exceed available charge");
            AssertNear(partialGridKw, 3600f, 0.5f, "Remaining unassisted spike falls back to grid");

            // No spike (total == sustain): zero capacitor drain
            ShieldMath.ComputeCapacitorPeakAssist(2200f, 2200f, 450f, 1.0f, out float idleGridKw, out float idleDrain);
            AssertNear(idleGridKw, 2200f, 0.01f, "Idle grid kW unchanged");
            AssertNear(idleDrain, 0f, 0.001f, "Idle does not drain linked peak-assist capacitor");
        }

        private static void TestPowerBalanceAndThermalWear()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breach), "Missing subshield_breachseal");

            float ocWear = ShieldDefinitions.GlobalRules.OverchargeConditionDecayPerSec;

            // Base Core (Aegis-360) OFF -> 0 kW + 0 wear
            float offKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, isEnabled: false, isOperational: false, isRecharging: false, isCollapsed: false, isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            float offWear = ShieldMath.ComputeActiveThermalWear(baseCore.ActiveWearPerSec, isEnabled: false, isOperational: false, overchargeMode: false, ocWear, 1f);
            AssertNear(offKw, 0f, 0.01f, "Base Core OFF draw");
            AssertNear(offWear, 0f, 0.001f, "Base Core OFF wear");

            // Base Core ON full HP -> 1,200 kW + 0.10%/s wear
            float onKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float onWear = ShieldMath.ComputeActiveThermalWear(baseCore.ActiveWearPerSec, true, true, false, ocWear, 1f);
            AssertNear(onKw, 1200f, 0.5f, "Base Core ON sustain draw");
            AssertNear(onWear, 0.10f, 0.001f, "Base Core ON thermal wear");

            // Base Core 100% recharge -> 2,800 kW (1200 + 1600)
            float rechKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, true, false, false, false, 1f, 0, 1f, 0);
            AssertNear(rechKw, 2800f, 0.5f, "Base Core 100% recharge draw");

            // Base Core 100% recharge + Overcharge -> 3,500 kW + (0.10 + 2.50 = 2.60%/s) wear
            float ocKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, true, false, false, true, 1f, 0, 1f, 0);
            float ocWearTotal = ShieldMath.ComputeActiveThermalWear(baseCore.ActiveWearPerSec, true, true, true, ocWear, 1f);
            AssertNear(ocKw, 3500f, 0.5f, "Base Core Overcharge peak draw");
            AssertNear(ocWearTotal, 2.60f, 0.01f, "Base Core Overcharge thermal wear");

            // Heavy Core (Aegis-720) ON sustain -> 2,400 kW + 0.18%/s wear; recharge -> 5,200 kW; Overcharge -> 6,500 kW + 2.68%/s wear
            float heavyOnKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float heavyWear = ShieldMath.ComputeActiveThermalWear(heavyCore.ActiveWearPerSec, true, true, false, ocWear, 1f);
            float heavyRechKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, true, false, false, false, 1f, 0, 1f, 0);
            float heavyOcKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, true, false, false, true, 1f, 0, 1f, 0);
            float heavyOcWear = ShieldMath.ComputeActiveThermalWear(heavyCore.ActiveWearPerSec, true, true, true, ocWear, 1f);
            AssertNear(heavyOnKw, 2400f, 0.5f, "Heavy Core ON sustain draw");
            AssertNear(heavyWear, 0.18f, 0.001f, "Heavy Core ON thermal wear");
            AssertNear(heavyRechKw, 5200f, 0.5f, "Heavy Core 100% recharge draw");
            AssertNear(heavyOcKw, 6500f, 0.5f, "Heavy Core Overcharge peak draw");
            AssertNear(heavyOcWear, 2.68f, 0.01f, "Heavy Core Overcharge thermal wear");

            // Bastion Small ON sustain -> 450 kW + 0 idle wear
            float bastionKw = ShieldMath.ComputeSubmarinePowerDemandKw(bastion, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float bastionWear = ShieldMath.ComputeActiveThermalWear(bastion.ActiveWearPerSec, true, true, false, ocWear, 1f);
            AssertNear(bastionKw, 450f, 0.5f, "Bastion Small sustain draw");
            AssertNear(bastionWear, 0f, 0.001f, "Bastion Small zero idle wear");

            // Breach-Seal armed standby (60 kW) vs sealing 1/2 (1,200 kW) & 2/2 cap (2,600 kW, clamped above cap)
            float breachIdle = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float breachOne = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 1, 1f, 0);
            float breachTwo = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 2, 1f, 0);
            float breachOverCap = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 3, 1f, 0);
            AssertNear(breachIdle, 60f, 0.5f, "Breach-Seal armed draw");
            AssertNear(breachOne, 1200f, 0.5f, "Breach-Seal 1/2-breach draw");
            AssertNear(breachTwo, 2600f, 0.5f, "Breach-Seal 2/2-cap draw");
            AssertNear(breachOverCap, 2600f, 0.5f, "Breach-Seal over-cap clamped draw");
        }

        private static void TestFocusModeCoverageDrainAndKnockback()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");

            // Base Core (Aegis-360) Focus Mode: 30 deg arc (+/-15 deg), 0.35x drain (~2,571.4 eff. HP), 1.50x knockback
            Assert(baseCore.SupportsFocusMode, "subshield_core_360 must support Focus Mode");
            AssertNear(ShieldMath.ComputeEffectiveArcWidthDeg(baseCore, focusMode: false), 360f, 0.01f, "Base Core 360 arc");
            float focusArc = ShieldMath.ComputeEffectiveArcWidthDeg(baseCore, focusMode: true);
            AssertNear(focusArc, 30f, 0.01f, "Base Core Focus 30 arc");

            // Aimed bow (0 deg): +/-15 deg protected, flanks outside +/-15 deg exposed
            Assert(ShieldMath.IsAngleInArc(0f, 0f, focusArc), "Bow 0 deg covered");
            Assert(ShieldMath.IsAngleInArc(12f, 0f, focusArc), "12 deg covered");
            Assert(ShieldMath.IsAngleInArc(348f, 0f, focusArc), "348 deg covered");
            Assert(!ShieldMath.IsAngleInArc(20f, 0f, focusArc), "20 deg outside +/-15 deg Focus arc");
            Assert(!ShieldMath.IsAngleInArc(340f, 0f, focusArc), "340 deg outside +/-15 deg Focus arc");
            Assert(!ShieldMath.IsAngleInArc(90f, 0f, focusArc), "Dorsal flank 90 deg exposed");
            Assert(!ShieldMath.IsAngleInArc(180f, 0f, focusArc), "Stern flank 180 deg exposed");
            Assert(!ShieldMath.IsAngleInArc(270f, 0f, focusArc), "Ventral flank 270 deg exposed");

            float coreDrainMult = ShieldMath.ComputeFocusDamageMultiplier(baseCore, focusMode: true);
            AssertNear(coreDrainMult, 0.35f, 0.001f, "Base Core Focus damage mult 0.35x");
            // 900 HP / 0.35 = 2571.43 eff. HP => taking 2400 raw damage drains 840 HP and leaves 60 HP!
            var coreAbs = ShieldMath.ComputeAbsorption(baseCore.MaxHp, 2400f, false, false, 3.5f, 1.5f, false, frontBoostMult: coreDrainMult);
            AssertNear(coreAbs.Absorbed, 840f, 0.5f, "Base Core Focus absorbs 2400 raw as 840 shield HP");
            AssertNear(coreAbs.RemainingHp, 60f, 0.5f, "Base Core Focus remaining HP");
            Assert(!coreAbs.Broke, "Base Core Focus must survive 2400 raw damage (~2571 eff HP)");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(baseCore, focusMode: true), 1.50f, 0.001f, "Base Core Focus +50% knockback");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(baseCore, focusMode: false), 1.00f, 0.001f, "Base Core 360 1.0x knockback");

            // Heavy Core (Aegis-720) Focus Mode: 30 deg arc (+/-15 deg), 0.35x drain (~5,142.9 eff. HP), 1.50x knockback
            Assert(heavyCore.SupportsFocusMode, "subshield_phase_emp must support Focus Mode");
            AssertNear(ShieldMath.ComputeEffectiveArcWidthDeg(heavyCore, true), 30f, 0.01f, "Heavy Core Focus 30 arc");
            float heavyDrainMult = ShieldMath.ComputeFocusDamageMultiplier(heavyCore, true);
            AssertNear(heavyDrainMult, 0.35f, 0.001f, "Heavy Core Focus damage mult 0.35x");
            var heavyAbs = ShieldMath.ComputeAbsorption(heavyCore.MaxHp, 4800f, false, false, 0.25f, 0.30f, false, frontBoostMult: heavyDrainMult);
            AssertNear(heavyAbs.Absorbed, 1680f, 0.5f, "Heavy Core Focus absorbs 4800 raw as 1680 shield HP");
            AssertNear(heavyAbs.RemainingHp, 120f, 0.5f, "Heavy Core Focus remaining HP");
            Assert(!heavyAbs.Broke, "Heavy Core Focus must survive 4800 raw damage (~5143 eff HP)");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(heavyCore, true), 1.50f, 0.001f, "Heavy Core Focus +50% knockback");

            // Dedicated Bastion Small directional keeps its 90 deg local umbrella arc (360 px, 180 deg sweep) and does not toggle Focus Mode
            Assert(!bastion.SupportsFocusMode, "Bastion Small SupportsFocusMode must be false");
            AssertNear(bastion.ArcWidthDegrees, 90f, 0.01f, "Bastion Small keeps 90 deg directional arc");
            AssertNear(bastion.RadiusPx, 360f, 0.01f, "Bastion Small local umbrella radius 360 px");
            AssertNear(bastion.DefaultSweepDegrees, 180f, 0.01f, "Bastion Small default sweep 180 deg");
            AssertNear(ShieldMath.ComputeFocusDamageMultiplier(bastion, true), 1.0f, 0.001f, "Bastion unaffected by focus flag");
        }

        private static void TestFocusModePowerAndCrushDepth()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");

            // Base Core: 1,200 kW (360) -> 780 kW (Focus 0.65x)
            float core360Kw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: false);
            float coreFocusKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: true);
            AssertNear(core360Kw, 1200f, 0.5f, "Base Core 360 sustain 1200 kW");
            AssertNear(coreFocusKw, 780f, 0.5f, "Base Core Focus sustain 780 kW");

            // Heavy Core: 2,400 kW (360) -> 1,560 kW (Focus 0.65x)
            float heavy360Kw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: false);
            float heavyFocusKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: true);
            AssertNear(heavy360Kw, 2400f, 0.5f, "Heavy Core 360 sustain 2400 kW");
            AssertNear(heavyFocusKw, 1560f, 0.5f, "Heavy Core Focus sustain 1560 kW");

            // Scaled Crush-Depth Buffer: Base = 0.60x (+300 m at 500 m setting), Heavy = 1.00x (+500 m), Bastion = 0 m
            AssertNear(baseCore.GetEffectiveCrushDepthBufferMeters(500f), 300f, 0.01f, "Base Core +300 m crush buffer");
            AssertNear(heavyCore.GetEffectiveCrushDepthBufferMeters(500f), 500f, 0.01f, "Heavy Core +500 m crush buffer");
            AssertNear(baseCore.GetEffectiveCrushDepthBufferMeters(1000f), 600f, 0.01f, "Base Core scales linearly with setting");
            AssertNear(bastion.GetEffectiveCrushDepthBufferMeters(500f), 0f, 0.01f, "Directional emitter has 0 m crush buffer");

            // Both 360° cores buffer crush depth ONLY in 360 mode, never in Focus Mode or when OFF
            Assert(ShieldMath.CanBufferCrushDepth(baseCore, isEnabled: true, isOperational: true, focusMode: false), "Base Core 360 mode buffers crush depth");
            Assert(!ShieldMath.CanBufferCrushDepth(baseCore, isEnabled: true, isOperational: true, focusMode: true), "Base Core Focus disables crush depth buffer");
            Assert(!ShieldMath.CanBufferCrushDepth(baseCore, isEnabled: false, isOperational: true, focusMode: false), "OFF Base Core cannot buffer crush depth");
            Assert(ShieldMath.CanBufferCrushDepth(heavyCore, isEnabled: true, isOperational: true, focusMode: false), "Heavy Core 360 mode buffers crush depth");
            Assert(!ShieldMath.CanBufferCrushDepth(heavyCore, isEnabled: true, isOperational: true, focusMode: true), "Heavy Core Focus disables crush depth buffer");
            Assert(!ShieldMath.CanBufferCrushDepth(bastion, isEnabled: true, isOperational: true, focusMode: false), "Directional emitter does not buffer crush depth");
        }

        private static void TestTwoTierCoresBaseVsHeavyAndVanguard()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguard), "Missing vanguard_phase_harness");

            // Two-tier progression: Heavy Core has 2x HP, 2x sustain kW, 2x regen, stronger crush buffer, and EMP hardening
            AssertNear(baseCore.MaxHp, 900f, 0.5f, "Base Core MaxHp = 900");
            AssertNear(baseCore.RechargeRate, 20f, 0.5f, "Base Core RechargeRate = 20");
            AssertNear(baseCore.IdlePowerConsumptionKw, 1200f, 0.5f, "Base Core IdlePower = 1200 kW");
            AssertNear(baseCore.MaxRechargePowerKw, 1600f, 0.5f, "Base Core MaxRechargePower = 1600 kW");
            AssertNear(baseCore.CrushDrainPerSecAtMaxDepth, 75f, 0.5f, "Base Core CrushDrain = 75 HP/s");

            AssertNear(heavyCore.MaxHp, 1800f, 0.5f, "Heavy Core MaxHp = 1800");
            AssertNear(heavyCore.RechargeRate, 40f, 0.5f, "Heavy Core RechargeRate = 40");
            AssertNear(heavyCore.IdlePowerConsumptionKw, 2400f, 0.5f, "Heavy Core IdlePower = 2400 kW");
            AssertNear(heavyCore.MaxRechargePowerKw, 2800f, 0.5f, "Heavy Core MaxRechargePower = 2800 kW");
            AssertNear(heavyCore.CrushDrainPerSecAtMaxDepth, 90f, 0.5f, "Heavy Core CrushDrain = 90 HP/s");
            AssertNear(heavyCore.EmpMultiplier, 0.25f, 0.001f, "Heavy Core EMP mult 0.25x");
            AssertNear(heavyCore.EmpChargeConversionRatio, 0.35f, 0.001f, "Heavy Core EMP charge absorb 35%");
            AssertNear(heavyCore.EnergyMultiplier, 0.30f, 0.001f, "Heavy Core Energy mult 0.30x");

            // Focus Mode toggles cleanly via ApplyFocusMode with reserved stealth/silent bits 1 & 3 always 0
            var st = new ShieldRuntimeState(null!, heavyCore) { IsEnabled = true, HasPower = true };
            ShieldControlDispatcher.ApplyFocusMode(st, true);
            Assert(st.FocusMode, "ApplyFocusMode(true) enables FocusMode on Heavy Core");
            ushort flags = st.PackStateFlags();
            Assert((flags & (1 << 1)) == 0 && (flags & (1 << 3)) == 0, "Reserved Flags bits 1 and 3 must always pack as 0");
            ShieldControlDispatcher.ApplyFocusMode(st, false);
            Assert(!st.FocusMode, "ApplyFocusMode(false) clears FocusMode");

            // Removed opcodes 3 and 5 safely sanitize to 0
            AssertNear(ShieldControlDispatcher.ClampControlValue((ShieldControlOp)3, 1f), 0f, 0.001f, "Reserved opcode 3 ignored");
            AssertNear(ShieldControlDispatcher.ClampControlValue((ShieldControlOp)5, 1f), 0f, 0.001f, "Reserved opcode 5 ignored");

            // Vanguard Phase Discharge remains 100% intact after stealth removal
            AssertNear(vanguard.PhaseDischargeRadiusPx, 220f, 0.5f, "Vanguard PhaseDischargeRadiusPx intact");
            AssertNear(vanguard.PhaseDischargeThreshold, 100f, 0.5f, "Vanguard PhaseDischargeThreshold intact");
            AssertNear(vanguard.PhaseChargePerAbsorbedHp, 0.5f, 0.01f, "Vanguard PhaseChargePerAbsorbedHp intact");
            Assert((byte)ShieldControlOp.TriggerPhaseDischarge == 8, "TriggerPhaseDischarge opcode stays 8");
        }

        private static void TestControlProtocolFlagsAndQuantization()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core), "Missing subshield_core_360");

            var st = new ShieldRuntimeState(null!, core)
            {
                IsEnabled = true,
                OverchargeMode = true,
                FocusMode = true,
                RechargeRatePct = 0.65f
            };

            ushort packed = st.PackStateFlags();
            Assert((packed & (1 << 0)) != 0, "Bit 0 IsEnabled set");
            Assert((packed & (1 << 4)) != 0, "Bit 4 OverchargeMode set");
            Assert((packed & (1 << 8)) != 0, "Bit 8 FocusMode set");

            var rx = new ShieldRuntimeState(null!, core);
            rx.ApplySyncedState(900f, 1200f, packed, 45f, 0f, 1760f, 84f, ShieldRuntimeState.DequantizeRechargePct(ShieldRuntimeState.QuantizeRechargePct(0.65f)));
            Assert(rx.IsEnabled && rx.OverchargeMode && rx.FocusMode, "8-arg ApplySyncedState restores bit-8 FocusMode");
            AssertNear(rx.RechargeRatePct, 0.65f, 0.011f, "RechargeRatePct round-trip");

            // Recharge quantization clamping [10..100]
            Assert(ShieldRuntimeState.QuantizeRechargePct(0.02f) == 10, "Low recharge clamps to 10");
            Assert(ShieldRuntimeState.QuantizeRechargePct(2.5f) == 100, "High recharge clamps to 100");
            AssertNear(ShieldRuntimeState.DequantizeRechargePct(10), 0.10f, 0.001f, "Dequantize 10 -> 0.10");
            AssertNear(ShieldRuntimeState.DequantizeRechargePct(100), 1.00f, 0.001f, "Dequantize 100 -> 1.00");

            // ClampControlValue sanitization
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetEnabled, float.NaN), 0f, 0.001f, "NaN toggle -> 0");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetFacingAngle, float.NaN), 0f, 0.001f, "NaN angle -> 0");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetFacingAngle, 375f), 15f, 0.001f, "Wrap 375 -> 15");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetFacingAngle, -30f), 330f, 0.001f, "Wrap -30 -> 330");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetRechargeRate, 0.02f), 0.10f, 0.001f, "Clamp recharge 0.02 -> 0.10");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetRechargeRate, 5.0f), 1.00f, 0.001f, "Clamp recharge 5.0 -> 1.00");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetRechargeRate, float.NaN), 0.10f, 0.001f, "Clamp recharge NaN -> 0.10");
        }

        private static void TestDiagramBearingConversion()
        {
            // Screen coordinates: +X right, +Y down -> World bearings: 0 bow/right, 90 dorsal/up, 180 stern/left, 270 ventral/down
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(1f, 0f)), 0f, 0.01f, "(1,0) -> 0 deg bow");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(0f, -1f)), 90f, 0.01f, "(0,-1) -> 90 deg dorsal/up");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(-1f, 0f)), 180f, 0.01f, "(-1,0) -> 180 deg stern");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(0f, 1f)), 270f, 0.01f, "(0,1) -> 270 deg ventral/down");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(1f, -1f)), 45f, 0.01f, "(1,-1) -> 45 deg dorsal-bow");
        }

        private static void TestBug1NoFalseRechargingWithoutBattery()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisDirectional, out var aegisDef), "Missing aegis_directional_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Missing vanguard_phase_harness");

            // Fresh personal shield equipped with NO battery: HasPower=false, full HP retained (no artificial decay to 0)
            var helios = new ShieldRuntimeState(null!, heliosDef)
            {
                IsEnabled = true,
                HasPower = false
            };
            Assert(helios.GetStatusKind() == ShieldStatusKind.NoBattery, "Unpowered Helios must report NoBattery");
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(helios), "Unpowered Helios must not absorb hits even at full HP");

            // Even if partially depleted with delay=0 and no battery, must NEVER show Recharging
            helios.CurrentHp = helios.MaxHp * 0.4f;
            helios.RechargeDelayTimer = 0f;
            Assert(helios.GetStatusKind() == ShieldStatusKind.NoBattery, "Depleted unpowered Helios must report NoBattery, not Recharging");

            // Same check for Aegis-IV and Vanguard
            var aegis = new ShieldRuntimeState(null!, aegisDef) { IsEnabled = true, HasPower = false, CurrentHp = 50f };
            var vanguard = new ShieldRuntimeState(null!, vanguardDef) { IsEnabled = true, HasPower = false, CurrentHp = 100f };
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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Missing vanguard_phase_harness");
            Assert(heliosDef.Slot.Equals("Bag", StringComparison.OrdinalIgnoreCase), "Helios slot must be Bag");

            var helios = new ShieldRuntimeState(null!, heliosDef) { IsEnabled = true, HasPower = false };
            var vanguard = new ShieldRuntimeState(null!, vanguardDef) { IsEnabled = true, HasPower = true };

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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSanctuaryDome, out var domeDef), "Missing sanctuary_dome_projector");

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

            // Non-linear radius power scaling: clamp((max(60, r) / 180)^1.5, 0.45, 2.25)
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(180f), 1.00f, 0.001f, "180px scale = 1.00x");
            AssertNear(ShieldMath.ComputeDomeRadiusPowerScale(100f), 0.45f, 0.001f, "100px clamps to 0.45x");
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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisDirectional, out var bucklerDef), "Missing aegis_directional_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisProsthetic, out var prostDef), "Missing aegis_prosthetic_arm");

            // Both directional personal shields require right-click aim to project
            Assert(bucklerDef.AutoActivateOnAim, "aegis_directional_shield must have AutoActivateOnAim=true");
            Assert(prostDef.AutoActivateOnAim, "aegis_prosthetic_arm must have AutoActivateOnAim=true");
            Assert(!ShieldControlDispatcher.IsCharacterAiming(null), "IsCharacterAiming(null) must return false");

            // Retracted (IsAimProjecting=false): ZERO idle drain, cannot absorb hits, bit 9 = 0
            var buckler = new ShieldRuntimeState(null!, bucklerDef)
            {
                IsEnabled = true,
                HasPower = true,
                IsAimProjecting = false
            };
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(buckler), "Retracted Aegis-IV must not absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(buckler), 0f, 1e-4f, "Retracted Aegis-IV idle drain must be 0");
            ushort flagsRetracted = buckler.PackStateFlags();
            Assert((flagsRetracted & (1 << 9)) == 0, "Bit 9 must be 0 when IsAimProjecting=false");

            // Depleted retracted shield STILL recharges after delay
            var rechStep = ShieldMath.StepRechargeState(buckler.MaxHp * 0.5f, buckler.MaxHp, 0f, 0f, 0f, bucklerDef.RechargeRate, 100f, 1.0f);
            Assert(rechStep.HpRestored > 15f, "Retracted shield must still recharge depleted HP");

            // Aiming (IsAimProjecting=true): absorbs hits, burns tuned active drain (1.00/s Aegis-IV), bit 9 = 1
            buckler.IsAimProjecting = true;
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(buckler), "Aiming Aegis-IV must absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(buckler), 1.00f, 1e-4f, "Aiming Aegis-IV active drain = 1.00/s");
            ushort flagsAiming = buckler.PackStateFlags();
            Assert((flagsAiming & (1 << 9)) != 0, "Bit 9 must be set when IsAimProjecting=true");

            // MP sync round-trip restores IsAimProjecting cleanly (both true and false)
            var rx = new ShieldRuntimeState(null!, bucklerDef);
            rx.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, flagsAiming, 35f, 0f, 0f, -1f, 1.0f);
            Assert(rx.IsAimProjecting, "Synced client must restore IsAimProjecting=true from bit 9");
            rx.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, flagsRetracted, 35f, 0f, 0f, -1f, 1.0f);
            Assert(!rx.IsAimProjecting, "Synced client must clear IsAimProjecting=false when bit 9 is 0");

            // Prosthetic arm uses 170 deg Heavy Bulwark curved arc and matches exact RMB-only drain rules (0/s retracted, 1.10/s aiming)
            AssertNear(prostDef.ArcWidthDegrees, 170f, 0.01f, "Aegis-Link prosthetic arm uses 170 deg Heavy Bulwark arc");
            var prost = new ShieldRuntimeState(null!, prostDef) { IsEnabled = true, HasPower = true, IsAimProjecting = false };
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(prost), "Retracted Aegis-Link must not absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(prost), 0f, 1e-4f, "Retracted Aegis-Link idle drain must be 0");
            prost.IsAimProjecting = true;
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(prost), "Aiming Aegis-Link must absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(prost), 1.10f, 1e-4f, "Aiming Aegis-Link active drain = 1.10/s");
        }

        private static void TestBug8ConformalEllipseArcAlwaysOutsideSubmarine()
        {
            // Elongated submarine hull (semi-axes 1660 x 360) + outer shield envelope => rx=1710, ry=410 (50 px pad)
            Vector2 center = new Vector2(500f, -200f);
            const float hullRx = 1660f;
            const float hullRy = 360f;
            const float envRx = 1710f;
            const float envRy = 410f;

            // Exact cardinal radii
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 0f), envRx, 0.05f, "Ellipse radius @ 0 deg");
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 90f), envRy, 0.05f, "Ellipse radius @ 90 deg");
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 180f), envRx, 0.05f, "Ellipse radius @ 180 deg");
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 270f), envRy, 0.05f, "Ellipse radius @ 270 deg");

            // Sweep all four 30-deg Focus arcs (facing +/- 15 deg) AND 110-deg Bastion directional arcs (facing +/- 55 deg)
            float[] facings = { 0f, 90f, 180f, 270f };
            float[] arcWidths = { 30f, 110f };
            const int samples = 24;
            foreach (float arcWidth in arcWidths)
            {
                float halfArc = arcWidth * 0.5f;
                foreach (float facing in facings)
                {
                    for (int s = 0; s <= samples; s++)
                    {
                        float theta = facing - halfArc + (arcWidth * s / samples);
                        Vector2 p = ShieldMath.SampleEllipsePoint(center, envRx, envRy, theta);

                        // Must lie strictly on the outer envelope ellipse
                        float nx = (p.X - center.X) / envRx;
                        float ny = (p.Y - center.Y) / envRy;
                        AssertNear(nx * nx + ny * ny, 1.0f, 0.005f, $"Sample on outer ellipse ({arcWidth} deg) @ {theta:F1} deg");

                        // Must NEVER cut inside the submarine hull ellipse
                        Assert(!ShieldMath.IsPointInsideEllipse(p, center, hullRx, hullRy),
                            $"Conformal {arcWidth} deg arc @ {theta:F1} deg cut inside submarine hull ({p.X - center.X:F1}, {p.Y - center.Y:F1})");

                        // Dorsal/ventral arcs must stay strictly outside roof/keel y = +/-360
                        if (Math.Abs(facing - 90f) < 0.1f || Math.Abs(facing - 270f) < 0.1f)
                        {
                            Assert(Math.Abs(p.Y - center.Y) > hullRy + 10f,
                                $"Dorsal/ventral {arcWidth} deg arc @ {theta:F1} deg must clear hull roof/keel {hullRy} (got |dy|={Math.Abs(p.Y - center.Y):F1})");
                        }
                    }
                }
            }

            // Bow 30-deg Focus arc edge (+/-15 deg) conforms smoothly near ~1,182 px on 1710x410
            float bowFocusEdgeRadius = ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 15f);
            Assert(bowFocusEdgeRadius < 1300f && bowFocusEdgeRadius > 1050f,
                $"Bow 30-deg Focus arc edge at 15 deg must conform near ~1182 px, got {bowFocusEdgeRadius:F1}");

            // Bow 110-deg Bastion arc edge (+/-55 deg) conforms tightly near ~493 px
            float bowBastionEdgeRadius = ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 55f);
            Assert(bowBastionEdgeRadius < 560f && bowBastionEdgeRadius > 450f,
                $"Bow 110-deg Bastion arc edge at 55 deg must conform near ~493 px, got {bowBastionEdgeRadius:F1}");
        }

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
            ShieldDefinitions.EnsureLoaded();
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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

            var liveSnapshot = ShieldStateStore.SnapshotTrackedForTesting();
            try
            {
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
            finally
            {
                ShieldStateStore.RestoreSnapshotForTesting(liveSnapshot);
            }
        }

        private static void TestEventHubCachedDispatchAndUnsubscribeSafety()
        {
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

            try
            {
                ShieldEventHub.OnServerTick += handlerA;
                ShieldEventHub.OnServerTick += handlerB;

                ShieldEventHub.RaiseServerTick(0f);
                Assert(countA == 1 && countB == 1, $"First raise expected (1,1), got ({countA},{countB})");

                ShieldEventHub.RaiseServerTick(0f);
                Assert(countA == 1 && countB == 2, $"Second raise expected (1,2) after self-unsubscribe, got ({countA},{countB})");
            }
            finally
            {
                ShieldEventHub.OnServerTick -= handlerA;
                ShieldEventHub.OnServerTick -= handlerB;
            }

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

            // Headless unit-test path: verify Init service probe, settings registration, and idempotent double-Dispose()
            try
            {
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
            finally
            {
                ShieldDefinitions.Load();
            }
        }

        private static void TestNativeSettingsSchemaAndClamp()
        {
            IReadOnlyList<ISetting> settings = ShieldDefinitions.CreateNativeSettings();
            Assert(settings.Count == 8, $"Expected exactly 8 native settings, got {settings.Count}");

            var byId = new Dictionary<string, ISetting>(StringComparer.Ordinal);
            for (int i = 0; i < settings.Count; i++)
            {
                ISetting s = settings[i];
                Assert(s.ShowInUI, $"Setting '{s.Identifier}' must set ShowInUI=true (Barotrauma defaults to false)");
                byId[s.Identifier.Value] = s;
            }

            Assert(byId.Count == 8, "All 8 native setting identifiers must be unique");

            // Verify 4 FloatSettings (slider mode, exact ranges, ServerAuthority, admin permission)
            (string id, float def, float min, float max, float step)[] floatSpecs =
            {
                (ShieldDefinitions.SettingPersonalShieldHpScale, 1.0f, 0.25f, 3.0f, 0.05f),
                (ShieldDefinitions.SettingSubShieldHpScale, 1.0f, 0.25f, 3.0f, 0.05f),
                (ShieldDefinitions.SettingSubShieldPowerScale, 1.0f, 0.25f, 3.0f, 0.05f),
                (ShieldDefinitions.SettingEmpDamageMultiplier, 3.5f, 1.0f, 8.0f, 0.25f)
            };

            foreach (var spec in floatSpecs)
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

            // Verify 2 BooleanSettings (ServerAuthority vs ClientPermissiveDesync)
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

            // Non-finite + out-of-range sanitization (guards Barotrauma FloatSetting/IntSetting lack of clamping on Load/ReadMessage)
            var nonFinite = ShieldDefinitions.BuildSanitizedSettings(
                float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.NaN,
                outerPaddingPx: -999, crushDepthBufferMeters: 999999,
                allowDouble360: true, showSonarOverlay: false);
            AssertNear(nonFinite.PersonalShieldHpScale, 1.0f, 1e-4f, "NaN PersonalShieldHpScale fallback");
            AssertNear(nonFinite.SubShieldHpScale, 1.0f, 1e-4f, "+Inf SubShieldHpScale fallback");
            AssertNear(nonFinite.SubShieldPowerScale, 1.0f, 1e-4f, "-Inf SubShieldPowerScale fallback");
            AssertNear(nonFinite.EmpDamageMultiplier, 3.5f, 1e-4f, "NaN EmpDamageMultiplier fallback");
            AssertNear(nonFinite.OuterEnvelopePaddingPx, 20f, 1e-4f, "Low OuterEnvelopePaddingPx clamps to 20");
            AssertNear(nonFinite.CrushDepthBufferMeters, 1500f, 1e-4f, "High CrushDepthBufferMeters clamps to 1500");
            Assert(nonFinite.AllowDouble360Stacking && !nonFinite.ShowSonarOverlay, "Bool values preserved");

            var clampedHigh = ShieldDefinitions.BuildSanitizedSettings(
                12.0f, 0.01f, 99.0f, 0.1f,
                outerPaddingPx: 800, crushDepthBufferMeters: -25,
                allowDouble360: false, showSonarOverlay: true);
            AssertNear(clampedHigh.PersonalShieldHpScale, 3.0f, 1e-4f, "High PersonalShieldHpScale clamps to 3.0");
            AssertNear(clampedHigh.SubShieldHpScale, 0.25f, 1e-4f, "Low SubShieldHpScale clamps to 0.25");
            AssertNear(clampedHigh.SubShieldPowerScale, 3.0f, 1e-4f, "High SubShieldPowerScale clamps to 3.0");
            AssertNear(clampedHigh.EmpDamageMultiplier, 1.0f, 1e-4f, "Low EmpDamageMultiplier clamps to 1.0");
            AssertNear(clampedHigh.OuterEnvelopePaddingPx, 200f, 1e-4f, "High OuterEnvelopePaddingPx clamps to 200");
            AssertNear(clampedHigh.CrushDepthBufferMeters, 0f, 1e-4f, "Negative CrushDepthBufferMeters clamps to 0");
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

            // Real Barotrauma INetSerializableStruct wire round-trip for all 6 packet types
            try
            {
                static T RoundTrip<T>(T value) where T : struct, INetSerializableStruct
                {
                    var writeMsg = new WriteOnlyMessage();
                    value.Write(writeMsg);
                    var readMsg = new ReadOnlyMessage(writeMsg.Buffer, isCompressed: false, 0, writeMsg.LengthBytes, sender: null);
                    return INetSerializableStruct.Read<T>(readMsg);
                }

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
                        MountSweepQuant = AegisShieldStateRecord.EncodeMountSweep(180f, true)
                    },
                    new AegisShieldStateRecord
                    {
                        ItemId = 999,
                        Hp = 150f,
                        MaxHp = 150f,
                        Flags = 0x0401,
                        AngleQuant = 113,
                        PhaseQuant = 0,
                        PowerKwQuant = 0,
                        CapPctQuant = AegisShieldStateRecord.NoCapacitorByte,
                        RechargePctQuant = 100,
                        MountCenterQuant = 0,
                        MountSweepQuant = 0
                    }
                });
                var batchOut = RoundTrip(batchIn);
                AegisShieldStateRecord[] outEntries = batchOut.Entries ?? Array.Empty<AegisShieldStateRecord>();
                Assert(outEntries.Length == 2, "StateBatch entry count round-trip");
                Assert(outEntries[0].ItemId == 412 && outEntries[0].Flags == 0x0315 && outEntries[0].CapPctQuant == 84,
                    "StateBatch[0] fields round-trip");
                Assert(AegisShieldStateRecord.TryDecodeMountLimits(outEntries[0].MountCenterQuant, outEntries[0].MountSweepQuant, out float rtMc, out float rtMs),
                    "StateBatch[0] mount limits decode");
                AssertNear(rtMc, 90f, 0.01f, "StateBatch[0] MountCenter 90 deg");
                AssertNear(rtMs, 180f, 0.01f, "StateBatch[0] MountSweep 180 deg");
                AssertNear(outEntries[0].Hp, 875.5f, 0.01f, "StateBatch[0] Hp");
                Assert(outEntries[1].ItemId == 999 && outEntries[1].CapPctQuant == 255 && outEntries[1].AngleQuant == 113 &&
                       outEntries[1].MountCenterQuant == 0 && outEntries[1].MountSweepQuant == 0,
                    "StateBatch[1] fields round-trip");

                var hitOut = RoundTrip(new AegisHitPacket { ItemId = 77, RelX = -320, RelY = 145, IntensityQuant = 190, HitFlags = 0x57 });
                Assert(hitOut.ItemId == 77 && hitOut.RelX == -320 && hitOut.RelY == 145 && hitOut.IntensityQuant == 190 && hitOut.HitFlags == 0x57,
                    "AegisHitPacket round-trip");

                var breakOut = RoundTrip(new AegisBreakPacket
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

                var disOut = RoundTrip(new AegisDischargePacket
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

                var ctrlOut = RoundTrip(new AegisControlPacket
                {
                    ItemId = 321,
                    OpCode = (byte)ShieldControlOp.SetDomeRadius,
                    Value = 240f,
                    TargetItemId = 0
                });
                Assert(ctrlOut.ItemId == 321 && ctrlOut.OpCode == (byte)ShieldControlOp.SetDomeRadius && ctrlOut.TargetItemId == 0,
                    "AegisControlPacket round-trip (grid target=0)");
                AssertNear(ctrlOut.Value, 240f, 0.01f, "AegisControlPacket Value");

                var ctrlScopedOut = RoundTrip(new AegisControlPacket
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

                var syncOut = RoundTrip(new AegisRequestSyncPacket { Version = 2 });
                Assert(syncOut.Version == 2, "AegisRequestSyncPacket round-trip");

                var cyberOut = RoundTrip(new AegisCyberArcPacket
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
                // Keep NetSerializableProperties free of collectible-ALC plugin Type roots
                AegisNetPacketCache.PurgePluginTypesFromNetCache();
            }
        }

        private static void TestNativeUnloadStaticRootsCleared()
        {
            // When running inside a live Barotrauma session, verify unload primitives non-destructively
            if (AegisShieldsMod.Instance != null)
            {
                var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
                try
                {
                    ShieldStateStore.ResetAll();
                    Assert(ShieldStateStore.AllTrackedStates.Count == 0, "ResetAll cleared live snapshot temporarily");
                }
                finally
                {
                    ShieldStateStore.RestoreSnapshotForTesting(snapshot);
                }
                Assert(AegisServices.IsInitialized, "Live session services remain intact");
                return;
            }

            // Headless full static-root cleanup verification
            var liveSnapshot = ShieldStateStore.SnapshotTrackedForTesting();
            try
            {
                ShieldDefinitions.EnsureLoaded();
                Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

                AegisServices.Init();
                ShieldDefinitions.RegisterNativeSettings(null);
                var dummyItem = (Item)RuntimeHelpers.GetUninitializedObject(typeof(Item));
                ShieldStateStore.RegisterStateForTesting(dummyItem, new ShieldRuntimeState(dummyItem, heliosDef));

                int tickHits = 0;
                ShieldEventHub.OnServerTick += _ => tickHits++;
                ShieldControlDispatcher.OnPersonalControlRequested += (_, _, _, _) => true;

                // Execute exact Dispose/Stop teardown sequence
                Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
                SubmarineShieldManager.ClearRuntimeCaches();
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
                       AegisServices.ContentPackages == null,
                    "All 5 AegisServices properties must be null after Reset");
                Assert(ShieldStateStore.AllTrackedStates.Count == 0, "AllTrackedStates empty after ResetAll");
                Assert(!ShieldStateStore.TryGet(dummyItem, out _), "Weak table empty after ResetAll");

                ShieldEventHub.RaiseServerTick(0.016f);
                Assert(tickHits == 0, "Cleared ShieldEventHub must not invoke stale handlers");

                const BindingFlags staticNonPub = BindingFlags.Static | BindingFlags.NonPublic;
                var ctrlType = typeof(ShieldControlDispatcher);
                Assert(ctrlType.GetField("_onPersonalControlRequested", staticNonPub)?.GetValue(null) == null,
                    "Cleared ShieldControlDispatcher._onPersonalControlRequested must be null");
                Assert(ctrlType.GetField("_onSubmarineControlRequested", staticNonPub)?.GetValue(null) == null,
                    "Cleared ShieldControlDispatcher._onSubmarineControlRequested must be null");
                var pCache = ctrlType.GetField("_personalControlCache", staticNonPub)?.GetValue(null) as Array;
                var sCache = ctrlType.GetField("_subControlCache", staticNonPub)?.GetValue(null) as Array;
                Assert(pCache != null && pCache.Length == 0, "Cleared ShieldControlDispatcher._personalControlCache must be empty");
                Assert(sCache != null && sCache.Length == 0, "Cleared ShieldControlDispatcher._subControlCache must be empty");
            }
            finally
            {
                ShieldDefinitions.Load();
                ShieldStateStore.RestoreSnapshotForTesting(liveSnapshot);
            }
        }

        private static void TestNativeCompatV1SaveAttributesRoundTrip()
        {
            ShieldDefinitions.EnsureLoaded();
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

        private static void TestAuditElongatedEllipseOutwardFriendlyShot()
        {
            // Elongated submarine envelope: rx = 1400, ry = 450 (aspect ~3.1:1)
            Vector2 center = new Vector2(0f, 0f);
            float rx = 1400f;
            float ry = 450f;

            // Bow-dorsal turret inside the envelope firing upward-sternward (-220, +480)
            Vector2 launch = new Vector2(900f, 260f);
            Vector2 vel = new Vector2(-220f, 480f);
            Vector2 dir = Vector2.Normalize(vel);
            Assert(ShieldMath.TryIntersectRayEllipse(launch, dir, 2000f, center, rx, ry, out Vector2 hitPos, out _),
                "Upward-sternward bow-dorsal shot intersects top of elongated ellipse");

            // Note: Radial vector (hitPos - center) has large +X, so dot(vel, hitPos - center) could be negative,
            // whereas the TRUE outward ellipse normal (dx/rx^2, dy/ry^2) points mostly +Y so dot(vel, normal) > 0!
            bool passes = ShieldMath.IsOutwardFriendlyShot(launch, hitPos, vel, center, rx, ry, isInsideOrigin: true, isFriendlyTeam: true);
            Assert(passes, "Bow-dorsal turret firing upward-sternward must pass cleanly through elongated ellipse");

            // Hostile shot from outside heading inward at the exact same point must be blocked
            Vector2 outsideOrigin = hitPos + dir * 300f;
            bool blockedInward = ShieldMath.IsOutwardFriendlyShot(outsideOrigin, hitPos, -vel, center, rx, ry, isInsideOrigin: false, isFriendlyTeam: true);
            Assert(!blockedInward, "Inward shot from outside must be blocked on elongated ellipse");

            // Hostile team firing from inside outward must NOT pass
            bool blockedHostile = ShieldMath.IsOutwardFriendlyShot(launch, hitPos, vel, center, rx, ry, isInsideOrigin: true, isFriendlyTeam: false);
            Assert(!blockedHostile, "Hostile shot from inside must not receive friendly pass-through");
        }

        private static void TestAuditComputeAbsorptionHardenedAndNaN()
        {
            // Heavy Core hardened multipliers (< 1.0) must NOT be clamped up to 1.0!
            var empRes = ShieldMath.ComputeAbsorption(1800f, 100f, isEmp: true, isEnergy: false, empMult: 0.25f, energyMult: 0.30f, isUnderwater: false, frontBoostMult: 1.0f);
            AssertNear(empRes.EffectiveDamage, 25f, 0.01f, "EMP hardened 0.25x multiplier preserved");
            AssertNear(empRes.RemainingHp, 1775f, 0.01f, "EMP hardened remaining HP");

            var energyRes = ShieldMath.ComputeAbsorption(1800f, 100f, isEmp: false, isEnergy: true, empMult: 0.25f, energyMult: 0.30f, isUnderwater: false, frontBoostMult: 1.0f);
            AssertNear(energyRes.EffectiveDamage, 30f, 0.01f, "Energy hardened 0.30x multiplier preserved");
            AssertNear(energyRes.RemainingHp, 1770f, 0.01f, "Energy hardened remaining HP");

            // Non-finite inputs must never poison RemainingHp or OverflowRatio with NaN/Infinity
            var nanDmg = ShieldMath.ComputeAbsorption(500f, float.NaN, false, false, 3.5f, 1.5f, false, 1.0f);
            Assert(float.IsFinite(nanDmg.RemainingHp) && float.IsFinite(nanDmg.OverflowRatio), "NaN rawDamage produces finite result");
            AssertNear(nanDmg.RemainingHp, 500f, 0.01f, "NaN rawDamage leaves HP untouched");

            var infDmg = ShieldMath.ComputeAbsorption(500f, float.PositiveInfinity, false, false, 3.5f, 1.5f, false, 1.0f);
            Assert(float.IsFinite(infDmg.RemainingHp) && float.IsFinite(infDmg.OverflowRatio), "+Inf rawDamage produces finite result");

            var nanHp = ShieldMath.ComputeAbsorption(float.NaN, 50f, false, false, 3.5f, 1.5f, false, 1.0f);
            Assert(float.IsFinite(nanHp.RemainingHp) && float.IsFinite(nanHp.OverflowRatio), "NaN currentHp produces finite result");
            AssertNear(nanHp.RemainingHp, 0f, 0.01f, "NaN currentHp treated as 0");
            AssertNear(nanHp.OverflowRatio, 1f, 0.01f, "NaN currentHp overflows 100%");
        }

        private static void TestAuditPeriscopeAngleConversion()
        {
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(0f), 0f, 1e-3f, "Periscope 0 -> World 0");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(90f), 270f, 1e-3f, "Periscope 90 (down) -> World 270");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(180f), 180f, 1e-3f, "Periscope 180 -> World 180");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(270f), 90f, 1e-3f, "Periscope 270 (up) -> World 90");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(-90f), 90f, 1e-3f, "Periscope -90 (up) -> World 90");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(45f), 315f, 1e-3f, "Periscope 45 -> World 315");
        }

        private static void TestAuditSyncFlagsBit11AndHasPower()
        {
            ShieldDefinitions.EnsureLoaded();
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

        private static void TestAuditEnergyAfflictionsExcludesEmp()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.IsEmpAffliction("emp"), "emp must be classified as EMP");
            Assert(!ShieldDefinitions.IsEnergyAffliction("emp"), "emp must NOT be classified as generic energy (avoids 1.5x vs 3.5x misclassification)");
            Assert(ShieldDefinitions.IsEnergyAffliction("burn"), "burn classified as energy");
            Assert(ShieldDefinitions.IsEnergyAffliction("electricshock"), "electricshock classified as energy");
            Assert(ShieldDefinitions.IsEnergyAffliction("electricalburn"), "electricalburn classified as energy");
        }

        private static void TestAuditDlcTechTreeNoGridCollision()
        {
            // Verify DlcInteropPatches.TechTreeInjections matches expected rows and never collides with
            // vanilla Home & Harbor's advancedguidancesystems at (tier="alien", category="science", row=3).
            FieldInfo? field = typeof(Patches.DlcInteropPatches).GetField(
                "TechTreeInjections",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert(field != null, "DlcInteropPatches.TechTreeInjections field exists");
            var injections = field!.GetValue(null) as (string TierId, int RowIndex, string TechId)[];
            Assert(injections != null && injections.Length == 3, "Expected 3 DLC TechTreeInjections");

            var expectedCategories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["aegis_personal_shielding"] = "security",
                ["aegis_hull_containment"] = "power",
                ["aegis_phase_shielding"] = "power"
            };

            // If ShieldTechnologies.xml is accessible via OwnPackage, cross-check live XML categories too
            string? modDir = AegisShieldsMod.OwnPackage?.Dir;
            if (!string.IsNullOrEmpty(modDir))
            {
                string techXmlPath = System.IO.Path.Combine(modDir, "Content", "DLC_HomeAndHarbor", "ShieldTechnologies.xml");
                if (System.IO.File.Exists(techXmlPath))
                {
                    var doc = XDocument.Load(techXmlPath);
                    foreach (var el in doc.Descendants("Technology"))
                    {
                        string id = el.Attribute("identifier")?.Value ?? string.Empty;
                        string cat = el.Attribute("category")?.Value ?? string.Empty;
                        if (!string.IsNullOrEmpty(id))
                        {
                            expectedCategories[id] = cat;
                        }
                    }
                }
            }

            var occupiedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                // Vanilla Home & Harbor TechnologyTree.xml row-3 alien science node
                "alien:science:3"
            };

            for (int i = 0; i < injections!.Length; i++)
            {
                var (tierId, rowIdx, techId) = injections[i];
                Assert(expectedCategories.TryGetValue(techId, out string? cat) && !string.IsNullOrEmpty(cat),
                    $"Missing category for DLC tech '{techId}'");
                string slotKey = $"{tierId}:{cat}:{rowIdx}";
                Assert(occupiedSlots.Add(slotKey), $"DLC tech '{techId}' collides on TechTree grid slot '{slotKey}'!");
            }
        }

        private static Item CreateTestItem(ushort id, string prefabId, Submarine? sub = null)
        {
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var prefab = (ItemPrefab)RuntimeHelpers.GetUninitializedObject(typeof(ItemPrefab));
            typeof(Prefab).GetField("Identifier", instFlags)?.SetValue(prefab, new Identifier(prefabId));

            var item = (Item)RuntimeHelpers.GetUninitializedObject(typeof(Item));
            typeof(Entity).GetField("ID", instFlags)?.SetValue(item, id);
            typeof(Entity).GetField("<Submarine>k__BackingField", instFlags)?.SetValue(item, sub);
            typeof(MapEntity).GetField("Prefab", instFlags)?.SetValue(item, prefab);
            typeof(MapEntity).GetField("linkedTo", instFlags)?.SetValue(item, new List<MapEntity>());
            typeof(Item).GetField("components", instFlags)?.SetValue(item, new List<ItemComponent>());
            typeof(Item).GetField("componentsByType", instFlags)?.SetValue(item, new Dictionary<Type, List<ItemComponent>>());
            typeof(Item).GetField("condition", instFlags)?.SetValue(item, 100f);
            typeof(Item).GetField("<MaxCondition>k__BackingField", instFlags)?.SetValue(item, 100f);
            return item;
        }

        private static void TestConsoleOnlyDirectGeneratorControlRejected()
        {
            ShieldDefinitions.EnsureLoaded();

            string[] hardwareOnlyIds =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubBreachSeal
            };

            string[] directlyControllableIds =
            {
                ShieldDefinitions.IdSubConsole,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit
            };

            for (int i = 0; i < hardwareOnlyIds.Length; i++)
            {
                Assert(!ShieldControlDispatcher.IsItemDirectlyControllable(hardwareOnlyIds[i]),
                    $"Hardware-only submarine shield '{hardwareOnlyIds[i]}' must reject direct UI/packet control");
            }

            for (int i = 0; i < directlyControllableIds.Length; i++)
            {
                Assert(ShieldControlDispatcher.IsItemDirectlyControllable(directlyControllableIds[i]),
                    $"Console / personal / dome item '{directlyControllableIds[i]}' must remain directly controllable");
            }

            Assert(!ShieldControlDispatcher.IsItemDirectlyControllable(null), "Null prefabId must return false");
            Assert(!ShieldControlDispatcher.IsItemDirectlyControllable("reactor1"), "Non-shield item must return false");

            var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
            SubmarineShieldManager? tempMgr = null;
            if (SubmarineShieldManager.Instance == null)
            {
                tempMgr = new SubmarineShieldManager();
                ShieldControlDispatcher.OnSubmarineControlRequested += tempMgr.HandleSubmarineControlRequest;
            }

            try
            {
                var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
                for (int i = 0; i < hardwareOnlyIds.Length; i++)
                {
                    string id = hardwareOnlyIds[i];
                    Assert(ShieldDefinitions.TryGet(id, out var def), $"Missing definition for '{id}'");
                    var genItem = CreateTestItem((ushort)(100 + i), id, sub);
                    var st = new ShieldRuntimeState(genItem, def) { IsEnabled = false };
                    ShieldStateStore.RegisterStateForTesting(genItem, st);

                    bool applied = ShieldControlDispatcher.ApplyControl(genItem, ShieldControlOp.SetEnabled, 1f);
                    Assert(!applied, $"ApplyControl must reject direct SetEnabled on hardware-only '{id}'");
                    Assert(!st.IsEnabled, $"State of hardware-only '{id}' must remain unchanged after rejected ApplyControl");

                    var mgr = SubmarineShieldManager.Instance ?? tempMgr!;
                    bool handledDirect = mgr.HandleSubmarineControlRequest(genItem, ShieldControlOp.SetEnabled, 1f, null, 0);
                    Assert(!handledDirect, $"HandleSubmarineControlRequest must reject non-console '{id}'");
                }
            }
            finally
            {
                if (tempMgr != null)
                {
                    ShieldControlDispatcher.OnSubmarineControlRequested -= tempMgr.HandleSubmarineControlRequest;
                }
                ShieldStateStore.RestoreSnapshotForTesting(snapshot);
            }
        }

        private static void TestConsoleDeterministicOrderAndSetFixedMode()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core360Def), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var phaseDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterDef), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retrofitDef), "Missing subshield_retrofit_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing subshield_breachseal");

            var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
            var mgr = SubmarineShieldManager.Instance ?? new SubmarineShieldManager();

            try
            {
                ShieldStateStore.ResetAll();
                var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
                var console = CreateTestItem(5, ShieldDefinitions.IdSubConsole, sub);

                // Register in scrambled order (BreachSeal, Retrofit, Emitter, PhaseCore, Core360)
                var breachItem = CreateTestItem(50, ShieldDefinitions.IdSubBreachSeal, sub);
                var retrofitItem = CreateTestItem(40, ShieldDefinitions.IdSubRetrofitLarge, sub);
                var emitterItem = CreateTestItem(20, ShieldDefinitions.IdSubEmitterSmall, sub);
                var phaseItem = CreateTestItem(30, ShieldDefinitions.IdSubPhaseEmp, sub);
                var coreItem = CreateTestItem(10, ShieldDefinitions.IdSubCore360, sub);

                var breachState = new ShieldRuntimeState(breachItem, breachDef);
                var retrofitState = new ShieldRuntimeState(retrofitItem, retrofitDef) { FixedMode = false };
                var emitterState = new ShieldRuntimeState(emitterItem, emitterDef) { FixedMode = false };
                var phaseState = new ShieldRuntimeState(phaseItem, phaseDef) { FixedMode = false };
                var coreState = new ShieldRuntimeState(coreItem, core360Def) { FixedMode = false };

                ShieldStateStore.RegisterStateForTesting(breachItem, breachState);
                ShieldStateStore.RegisterStateForTesting(retrofitItem, retrofitState);
                ShieldStateStore.RegisterStateForTesting(emitterItem, emitterState);
                ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);
                ShieldStateStore.RegisterStateForTesting(coreItem, coreState);

                var ordered = SubmarineShieldManager.GetConsoleTargetShields(console);
                Assert(ordered.Count == 3, $"Expected 3 console-managed targets (Cores + Retrofits only), got {ordered.Count}");
                Assert(ordered[0].Item.ID == 10, "Order[0] must be Aegis-360 Core (ID 10)");
                Assert(ordered[1].Item.ID == 30, "Order[1] must be Aegis-720 Heavy Core (ID 30)");
                Assert(ordered[2].Item.ID == 40, "Order[2] must be Fixed EVA Retrofit (ID 40)");

                // Bulk targetItemId=0 is strictly rejected (no All-Grid mode), and per-unit SetFixedMode returns false on Cores/Fixed Retrofits
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, targetItemId: 0),
                    "Console bulk SetFixedMode(targetItemId=0) must be rejected");
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, coreItem.ID),
                    "Per-unit SetFixedMode on Core360 must return false");
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, phaseItem.ID),
                    "Per-unit SetFixedMode on Heavy Core must return false");
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, retrofitItem.ID),
                    "Per-unit SetFixedMode on Fixed Retrofit must return false");
                Assert(!emitterState.FixedMode && !retrofitState.FixedMode && !coreState.FixedMode && !phaseState.FixedMode && !breachState.FixedMode,
                    "No shield should enter FixedMode via Console SetFixedMode");
            }
            finally
            {
                ShieldStateStore.RestoreSnapshotForTesting(snapshot);
            }
        }

        private static void TestConsolePerUnitTargetScopingAndOutOfGridRejection()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core360Def), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var phaseDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterDef), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retrofitDef), "Missing subshield_retrofit_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing subshield_breachseal");

            var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
            SubmarineShieldManager? tempMgr = null;
            if (SubmarineShieldManager.Instance == null)
            {
                tempMgr = new SubmarineShieldManager();
                ShieldControlDispatcher.OnSubmarineControlRequested += tempMgr.HandleSubmarineControlRequest;
            }
            var mgr = SubmarineShieldManager.Instance ?? tempMgr!;

            try
            {
                ShieldStateStore.ResetAll();
                var subA = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
                var subB = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));

                var consoleA = CreateTestItem(1, ShieldDefinitions.IdSubConsole, subA);
                var coreItem = CreateTestItem(11, ShieldDefinitions.IdSubCore360, subA);
                var phaseItem = CreateTestItem(12, ShieldDefinitions.IdSubPhaseEmp, subA);
                var emitterItem = CreateTestItem(13, ShieldDefinitions.IdSubEmitterSmall, subA);
                var retrofitItem = CreateTestItem(14, ShieldDefinitions.IdSubRetrofitLarge, subA);
                var breachItem = CreateTestItem(15, ShieldDefinitions.IdSubBreachSeal, subA);
                var foreignCoreItem = CreateTestItem(99, ShieldDefinitions.IdSubCore360, subB);

                var coreState = new ShieldRuntimeState(coreItem, core360Def) { IsEnabled = false, FacingAngleDeg = 0f, RechargeRatePct = 0.60f };
                var phaseState = new ShieldRuntimeState(phaseItem, phaseDef) { IsEnabled = false, FacingAngleDeg = 0f, FocusMode = false, RechargeRatePct = 0.60f };
                var emitterState = new ShieldRuntimeState(emitterItem, emitterDef) { IsEnabled = false, FixedMode = false, FacingAngleDeg = 90f };
                var retrofitState = new ShieldRuntimeState(retrofitItem, retrofitDef) { IsEnabled = false, FixedMode = false, FacingAngleDeg = 180f };
                var breachState = new ShieldRuntimeState(breachItem, breachDef) { IsEnabled = true };
                var foreignState = new ShieldRuntimeState(foreignCoreItem, core360Def) { IsEnabled = false };

                ShieldStateStore.RegisterStateForTesting(coreItem, coreState);
                ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);
                ShieldStateStore.RegisterStateForTesting(emitterItem, emitterState);
                ShieldStateStore.RegisterStateForTesting(retrofitItem, retrofitState);
                ShieldStateStore.RegisterStateForTesting(breachItem, breachState);
                ShieldStateStore.RegisterStateForTesting(foreignCoreItem, foreignState);

                bool RunConsoleOp(ShieldControlOp op, float val, ushort targetId)
                {
                    if (AegisShieldsMod.IsAuthoritative)
                    {
                        return ShieldControlDispatcher.ApplyControl(consoleA, op, val, actor: null, targetItemId: targetId);
                    }
                    return mgr.HandleConsoleControl(consoleA, op, val, targetId);
                }

                // 1. Periscope turrets & local Breach-Seals are strictly rejected by Bridge Console per-unit targeting
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, emitterItem.ID),
                    "Console must reject per-unit SetEnabled on Periscope-operated Bastion turret");
                Assert(!emitterState.IsEnabled, "Rejected Bastion turret must remain disabled");
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, breachItem.ID),
                    "Console must reject per-unit SetEnabled on locally toggled Breach-Seal");
                Assert(breachState.IsEnabled, "Rejected Breach-Seal must remain unchanged");

                // 2. Per-unit SetEnabled affects ONLY retrofitItem
                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, retrofitItem.ID), "Per-unit SetEnabled on fixed retrofit must succeed");
                Assert(retrofitState.IsEnabled, "Targeted fixed retrofit must be enabled");
                Assert(!coreState.IsEnabled && !phaseState.IsEnabled && !emitterState.IsEnabled && breachState.IsEnabled,
                    "Non-targeted shields must remain unchanged by per-unit SetEnabled");

                // 3. Per-unit SetFixedMode is cleanly rejected on cores, fixed retrofits, and excluded turrets
                Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, coreItem.ID), "SetFixedMode on 360 core must return false");
                Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, retrofitItem.ID), "SetFixedMode on fixed retrofit must return false");
                Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, emitterItem.ID), "SetFixedMode on excluded turret must return false");

                // 4. Per-unit SetFacingAngle affects ONLY coreItem
                Assert(RunConsoleOp(ShieldControlOp.SetFacingAngle, 215f, coreItem.ID), "Per-unit SetFacingAngle on core must succeed");
                AssertNear(coreState.FacingAngleDeg, 215f, 0.01f, "Targeted core angle updated to 215");
                AssertNear(emitterState.FacingAngleDeg, 90f, 0.01f, "Excluded emitter angle unchanged");
                AssertNear(phaseState.FacingAngleDeg, 0f, 0.01f, "Untargeted phase core angle unchanged");

                // 5. Per-unit SetFocusMode affects ONLY phaseItem
                Assert(RunConsoleOp(ShieldControlOp.SetFocusMode, 1f, phaseItem.ID), "Per-unit SetFocusMode on phase core must succeed");
                Assert(phaseState.FocusMode && !coreState.FocusMode, "Only targeted phase core should have FocusMode=true");

                // 6. Per-unit SetRechargeRate affects ONLY coreItem
                Assert(RunConsoleOp(ShieldControlOp.SetRechargeRate, 0.35f, coreItem.ID), "Per-unit SetRechargeRate on core must succeed");
                AssertNear(coreState.RechargeRatePct, 0.35f, 0.001f, "Targeted core recharge rate updated");
                AssertNear(phaseState.RechargeRatePct, 0.60f, 0.001f, "Untargeted phase core recharge rate unchanged");

                // 7. Out-of-grid TargetItemId rejection (foreign submarine shield & unknown ID)
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, foreignCoreItem.ID),
                    "Console must reject TargetItemId belonging to another submarine");
                Assert(!foreignState.IsEnabled, "Foreign submarine shield must remain disabled");
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, 65000),
                    "Console must reject unknown TargetItemId");

                // 8. Explicit linkedTo scoping rejects unlinked console-managed units AND ignores linked turrets/breach-seals
                consoleA.linkedTo.Add(coreItem);
                consoleA.linkedTo.Add(emitterItem);
                consoleA.linkedTo.Add(breachItem);
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, retrofitItem.ID),
                    "Explicitly linked console must reject unlinked retrofit on the same submarine");
                Assert(retrofitState.IsEnabled, "Unlinked retrofit must remain unchanged when rejected");
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, emitterItem.ID),
                    "Explicitly linked Bastion turret must still be excluded from Console control");
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, breachItem.ID),
                    "Explicitly linked Breach-Seal must still be excluded from Console control");
                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, coreItem.ID),
                    "Explicitly linked console must allow controlling linked core");
                Assert(coreState.IsEnabled, "Linked core must now be enabled");
            }
            finally
            {
                if (tempMgr != null)
                {
                    ShieldControlDispatcher.OnSubmarineControlRequested -= tempMgr.HandleSubmarineControlRequest;
                }
                ShieldStateStore.RestoreSnapshotForTesting(snapshot);
            }
        }

        private static void TestConsoleNoAllGridIndividualManualActivationPreservesStacking()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core360Def), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var phaseDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retrofitDef), "Missing subshield_retrofit_small");

            var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
            SubmarineShieldManager? tempMgr = null;
            if (SubmarineShieldManager.Instance == null)
            {
                tempMgr = new SubmarineShieldManager();
                ShieldControlDispatcher.OnSubmarineControlRequested += tempMgr.HandleSubmarineControlRequest;
            }
            var mgr = SubmarineShieldManager.Instance ?? tempMgr!;

            try
            {
                ShieldStateStore.ResetAll();
                var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));

                var console = CreateTestItem(600, ShieldDefinitions.IdSubConsole, sub);
                var coreItem = CreateTestItem(601, ShieldDefinitions.IdSubCore360, sub);
                var phaseItem = CreateTestItem(602, ShieldDefinitions.IdSubPhaseEmp, sub);
                var retrofitItem = CreateTestItem(603, ShieldDefinitions.IdSubRetrofitSmall, sub);
                AttachMockHoldable(retrofitItem, attachable: true, attached: true);

                var coreState = new ShieldRuntimeState(coreItem, core360Def)
                {
                    IsEnabled = false,
                    OverchargeMode = false,
                    FocusMode = false,
                    FixedMode = false,
                    FacingAngleDeg = 15f,
                    RechargeRatePct = 0.60f
                };
                var phaseState = new ShieldRuntimeState(phaseItem, phaseDef)
                {
                    IsEnabled = false,
                    OverchargeMode = false,
                    FocusMode = false,
                    FixedMode = false,
                    FacingAngleDeg = 45f,
                    RechargeRatePct = 0.60f
                };
                var retrofitState = new ShieldRuntimeState(retrofitItem, retrofitDef)
                {
                    IsEnabled = false,
                    OverchargeMode = false,
                    FocusMode = false,
                    FixedMode = false,
                    MountCenterDeg = 90f,
                    FacingAngleDeg = 90f,
                    HasExplicitMountLimits = true,
                    RechargeRatePct = 0.60f
                };

                ShieldStateStore.RegisterStateForTesting(coreItem, coreState);
                ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);
                ShieldStateStore.RegisterStateForTesting(retrofitItem, retrofitState);

                bool RunConsoleOp(ShieldControlOp op, float val, ushort targetId)
                {
                    if (AegisShieldsMod.IsAuthoritative)
                    {
                        return ShieldControlDispatcher.ApplyControl(console, op, val, actor: null, targetItemId: targetId);
                    }
                    return mgr.HandleConsoleControl(console, op, val, targetId);
                }

                // 1. Bulk targetItemId == 0 must be strictly rejected across EVERY ShieldControlOp with zero mutations
                ShieldControlOp[] allConsoleOps =
                {
                    ShieldControlOp.SetEnabled,
                    ShieldControlOp.SetFocusMode,
                    ShieldControlOp.SetOvercharge,
                    ShieldControlOp.SetFixedMode,
                    ShieldControlOp.SetFacingAngle,
                    ShieldControlOp.SetRechargeRate
                };
                float[] testValues = { 1f, 1f, 1f, 1f, 225f, 0.25f };

                for (int i = 0; i < allConsoleOps.Length; i++)
                {
                    Assert(!RunConsoleOp(allConsoleOps[i], testValues[i], 0),
                        $"Console must reject bulk targetItemId=0 for {allConsoleOps[i]}");
                }

                Assert(!coreState.IsEnabled && !phaseState.IsEnabled && !retrofitState.IsEnabled,
                    "Rejected targetItemId=0 SetEnabled must not enable any shield");
                Assert(!coreState.OverchargeMode && !phaseState.OverchargeMode && !retrofitState.OverchargeMode,
                    "Rejected targetItemId=0 SetOvercharge must not overcharge any shield");
                Assert(!coreState.FocusMode && !phaseState.FocusMode && !retrofitState.FocusMode,
                    "Rejected targetItemId=0 SetFocusMode must not focus any shield");
                Assert(!coreState.FixedMode && !phaseState.FixedMode && !retrofitState.FixedMode,
                    "Rejected targetItemId=0 SetFixedMode must not mutate FixedMode");
                AssertNear(coreState.FacingAngleDeg, 15f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not mutate core angle");
                AssertNear(phaseState.FacingAngleDeg, 45f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not mutate heavy core angle");
                AssertNear(retrofitState.FacingAngleDeg, 90f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not mutate retrofit angle");
                AssertNear(coreState.RechargeRatePct, 0.60f, 0.001f, "Rejected targetItemId=0 SetRechargeRate must not mutate core recharge");
                AssertNear(phaseState.RechargeRatePct, 0.60f, 0.001f, "Rejected targetItemId=0 SetRechargeRate must not mutate heavy core recharge");
                AssertNear(retrofitState.RechargeRatePct, 0.60f, 0.001f, "Rejected targetItemId=0 SetRechargeRate must not mutate retrofit recharge");

                // 2. Individual manual activation preserves multi-shield stacking (activating B keeps A active!)
                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, coreItem.ID), "Manual enable of Base Core must succeed");
                Assert(coreState.IsEnabled && !phaseState.IsEnabled && !retrofitState.IsEnabled,
                    "Only Base Core should be enabled after first individual activation");

                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, phaseItem.ID), "Manual enable of Heavy Core must succeed");
                Assert(coreState.IsEnabled && phaseState.IsEnabled && !retrofitState.IsEnabled,
                    "Activating Heavy Core manually must leave Base Core ON (multi-shield stacking preserved)");

                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, retrofitItem.ID), "Manual enable of Retrofit must succeed");
                Assert(coreState.IsEnabled && phaseState.IsEnabled && retrofitState.IsEnabled,
                    "All three manually activated console shields must remain ON simultaneously");

                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 0f, phaseItem.ID), "Manual disable of Heavy Core must succeed");
                Assert(coreState.IsEnabled && !phaseState.IsEnabled && retrofitState.IsEnabled,
                    "Disabling one shield must leave the other stacked shields ON");

                // 3. Target selection & cycling strictly visits 1..N (zero All-Grid slot 0) and auto-selects active or first unit
                var ordered = SubmarineShieldManager.GetConsoleTargetShields(console);
                Assert(ordered.Count == 3 && ordered[0].Item.ID == 601 && ordered[1].Item.ID == 602 && ordered[2].Item.ID == 603,
                    "Deterministic target order must be [Base Core, Heavy Core, Retrofit]");

                // All OFF + unselected (0) -> auto-selects index 0 (first unit)
                coreState.IsEnabled = false;
                phaseState.IsEnabled = false;
                retrofitState.IsEnabled = false;
                ushort selId = 0;
                var picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(ordered, ref selId, out int selIdx, out bool changed);
                Assert(picked != null && selId == 601 && selIdx == 0 && changed,
                    "Unselected console with all shields OFF must auto-select first unit (601), never 0");

                // Active unit present + unselected (0) -> auto-selects first enabled unit (602)
                phaseState.IsEnabled = true;
                selId = 0;
                picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(ordered, ref selId, out selIdx, out changed);
                Assert(picked != null && selId == 602 && selIdx == 1 && changed,
                    "Unselected console must auto-select currently enabled unit (602)");

                // Forward cycle strictly visits 602 -> 603 -> 601 -> 602 (never 0!)
                ushort n1 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, 602, +1);
                ushort n2 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, n1, +1);
                ushort n3 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, n2, +1);
                Assert(n1 == 603 && n2 == 601 && n3 == 602,
                    $"Forward console cycle must wrap strictly over individual units (got {n1}, {n2}, {n3})");

                // Backward cycle strictly visits 602 -> 601 -> 603 -> 602 (never 0!)
                ushort p1 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, 602, -1);
                ushort p2 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, p1, -1);
                ushort p3 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, p2, -1);
                Assert(p1 == 601 && p2 == 603 && p3 == 602,
                    $"Backward console cycle must wrap strictly over individual units (got {p1}, {p2}, {p3})");

                // Detaching/removing currently selected unit (602) auto-selects active remaining unit (603)
                retrofitState.IsEnabled = true;
                var afterDetach = new List<ShieldRuntimeState> { coreState, retrofitState };
                selId = 602;
                picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(afterDetach, ref selId, out selIdx, out changed);
                Assert(picked != null && selId == 603 && selIdx == 1 && changed,
                    "Detaching selected unit must auto-select active remaining unit (603), never 0");

                // Single target stays fixed on that unit; empty list returns null / 0
                var singleList = new List<ShieldRuntimeState> { coreState };
                Assert(SubmarineShieldManager.ComputeNextConsoleTargetId(singleList, 601, +1) == 601 &&
                       SubmarineShieldManager.ComputeNextConsoleTargetId(singleList, 601, -1) == 601,
                    "Single-target cycle must remain on that unit");

                var emptyList = new List<ShieldRuntimeState>();
                selId = 603;
                picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(emptyList, ref selId, out selIdx, out changed);
                Assert(picked == null && selId == 0 && selIdx == -1 && changed,
                    "Empty target list must cleanly reset selection to 0 / null");
                Assert(SubmarineShieldManager.ComputeNextConsoleTargetId(emptyList, 0, +1) == 0,
                    "Cycling empty target list must return 0");
            }
            finally
            {
                if (tempMgr != null)
                {
                    ShieldControlDispatcher.OnSubmarineControlRequested -= tempMgr.HandleSubmarineControlRequest;
                }
                ShieldStateStore.RestoreSnapshotForTesting(snapshot);
            }
        }

        private static void TestStraightBarrierBasisSegmentAndBlockMath()
        {
            // 1. ComputeStraightBarrierBasis orthogonality & unit length across all quadrants for dir = +1 and -1
            float[] testAnglesDeg = { 0f, 30f, 45f, 90f, 135f, 180f, -30f, -45f, -90f };
            float[] dirs = { 1f, -1f };
            foreach (float d in dirs)
            {
                foreach (float deg in testAnglesDeg)
                {
                    ShieldMath.ComputeStraightBarrierBasis(deg * ShieldMath.DegToRad, d, out Vector2 fwd, out Vector2 edge);
                    AssertNear(fwd.Length(), 1f, 1e-4f, $"Forward unit length ({deg} deg, dir={d})");
                    AssertNear(edge.Length(), 1f, 1e-4f, $"EdgeAxis unit length ({deg} deg, dir={d})");
                    AssertNear(Vector2.Dot(fwd, edge), 0f, 1e-4f, $"Forward/Edge orthogonality ({deg} deg, dir={d})");
                }
            }

            // Exact cardinal / flipped orientation vectors
            ShieldMath.ComputeStraightBarrierBasis(0f, 1f, out Vector2 rFwd, out Vector2 rEdge);
            AssertNear(rFwd.X, 1f, 1e-4f, "Right-facing 0 deg forward X");
            AssertNear(rFwd.Y, 0f, 1e-4f, "Right-facing 0 deg forward Y");
            AssertNear(rEdge.X, 0f, 1e-4f, "Right-facing 0 deg vertical edge X");
            AssertNear(rEdge.Y, 1f, 1e-4f, "Right-facing 0 deg vertical edge Y");

            ShieldMath.ComputeStraightBarrierBasis(0f, -1f, out Vector2 lFwd, out Vector2 lEdge);
            AssertNear(lFwd.X, -1f, 1e-4f, "Left-facing 0 deg forward X");
            AssertNear(lFwd.Y, 0f, 1e-4f, "Left-facing 0 deg forward Y");
            AssertNear(lEdge.X, 0f, 1e-4f, "Left-facing 0 deg vertical edge X");
            AssertNear(lEdge.Y, 1f, 1e-4f, "Left-facing 0 deg vertical edge Y");

            // Overhead horizontal shield when aiming straight up (+90 deg, dir=+1)
            ShieldMath.ComputeStraightBarrierBasis(90f * ShieldMath.DegToRad, 1f, out Vector2 upFwd, out Vector2 upEdge);
            AssertNear(upFwd.X, 0f, 1e-4f, "Up-aiming forward X");
            AssertNear(upFwd.Y, 1f, 1e-4f, "Up-aiming forward Y");
            AssertNear(MathF.Abs(upEdge.X), 1f, 1e-4f, "Up-aiming horizontal edge X");
            AssertNear(upEdge.Y, 0f, 1e-4f, "Up-aiming horizontal edge Y");

            // Left-facing up-left aiming (-30 deg, dir=-1 -> world bearing 150 deg)
            ShieldMath.ComputeStraightBarrierBasis(-30f * ShieldMath.DegToRad, -1f, out Vector2 ulFwd, out Vector2 ulEdge);
            AssertNear(ulFwd.X, -0.866025f, 1e-3f, "Left-facing up-left forward X");
            AssertNear(ulFwd.Y, 0.5f, 1e-3f, "Left-facing up-left forward Y");
            AssertNear(Vector2.Dot(ulFwd, ulEdge), 0f, 1e-4f, "Left-facing up-left orthogonal");

            // 2. TryIntersectSegments
            Assert(ShieldMath.TryIntersectSegments(
                new Vector2(200f, 0f), new Vector2(0f, 0f),
                new Vector2(66f, -112f), new Vector2(66f, 112f),
                out Vector2 segHit, out float segT), "Perpendicular segment crossing");
            AssertNear(segHit.X, 66f, 1e-3f, "Segment hit X");
            AssertNear(segHit.Y, 0f, 1e-3f, "Segment hit Y");
            AssertNear(segT, (200f - 66f) / 200f, 1e-3f, "Segment hit t");

            Assert(!ShieldMath.TryIntersectSegments(
                new Vector2(200f, 150f), new Vector2(0f, 150f),
                new Vector2(66f, -112f), new Vector2(66f, 112f),
                out _, out _), "High shot passing above straight barrier must miss");

            // 3. TryTestStraightBarrierBlock (right-facing vertical wall at x=66, barrierHalfH=112)
            Vector2 targetPos = Vector2.Zero;
            Vector2 faceRight = new Vector2(66f, 0f);
            const float barrierHalfH = 112f;

            // Head-on frontal hit
            Assert(ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(300f, 0f), targetPos, new Vector2(10f, 0f),
                faceRight, rFwd, rEdge, barrierHalfH, out Vector2 hitFront), "Head-on shot blocked");
            AssertNear(hitFront.X, 66f, 1e-2f, "Head-on hit X");
            AssertNear(hitFront.Y, 0f, 1e-2f, "Head-on hit Y");

            // Diagonal shot hitting upper straight wing
            Assert(ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(250f, 140f), targetPos, new Vector2(0f, 40f),
                faceRight, rFwd, rEdge, barrierHalfH, out Vector2 hitDiag), "Diagonal upper-wing shot blocked");
            AssertNear(hitDiag.X, 66f, 1e-2f, "Diagonal hit X");
            Assert(hitDiag.Y > 60f && hitDiag.Y < 80f, $"Diagonal hit Y near upper wing (~66.4), got {hitDiag.Y:F1}");

            // Outside-wing flank miss
            Assert(!ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(120f, 260f), targetPos, new Vector2(0f, 30f),
                faceRight, rFwd, rEdge, barrierHalfH, out _), "Outside-wing flank shot must bypass");

            // Rear attack bypass
            Assert(!ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(-200f, 0f), targetPos, new Vector2(-10f, 0f),
                faceRight, rFwd, rEdge, barrierHalfH, out _), "Rear attack must bypass straight barrier");

            // Close-range frontal melee fallback (lunge inside 66 px standoff)
            Assert(ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(45f, 20f), targetPos, new Vector2(15f, 10f),
                faceRight, rFwd, rEdge, barrierHalfH, out Vector2 hitMelee), "Close-range frontal melee blocked");
            AssertNear(hitMelee.X, 66f, 1e-2f, "Close melee hit clamped to barrier plane");
            AssertNear(hitMelee.Y, 20f, 1e-2f, "Close melee hit Y");

            // Left-facing (dir = -1): blocks from left, bypasses from right
            Vector2 faceLeft = new Vector2(-66f, 0f);
            Assert(ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(-300f, 30f), targetPos, new Vector2(-10f, 10f),
                faceLeft, lFwd, lEdge, barrierHalfH, out Vector2 hitLeft), "Left-facing frontal shot blocked");
            AssertNear(hitLeft.X, -66f, 1e-2f, "Left-facing hit X");
            Assert(!ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(200f, 0f), targetPos, new Vector2(10f, 0f),
                faceLeft, lFwd, lEdge, barrierHalfH, out _), "Left-facing rear attack must bypass");

            // Overhead horizontal wall (+90 deg): blocks from above, bypasses from below
            Vector2 faceUp = new Vector2(0f, 66f);
            Assert(ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(20f, 300f), targetPos, new Vector2(0f, 20f),
                faceUp, upFwd, upEdge, barrierHalfH, out Vector2 hitUp), "Overhead shot blocked");
            AssertNear(hitUp.Y, 66f, 1e-2f, "Overhead hit Y");
            Assert(!ShieldMath.TryTestStraightBarrierBlock(
                new Vector2(0f, -200f), targetPos, new Vector2(0f, -10f),
                faceUp, upFwd, upEdge, barrierHalfH, out _), "Underfoot rear attack bypasses overhead barrier");
        }

        private static void TestActiveBatteryDrainAll5ItemsImpactSlotsAndZeroSnap()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisDirectional, out var aegisDef), "Missing aegis_directional_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisProsthetic, out var prostDef), "Missing aegis_prosthetic_arm");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Missing vanguard_phase_harness");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSanctuaryDome, out var domeDef), "Missing sanctuary_dome_projector");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisCombatDivingSuit, out var combatSuitDef), "Missing aegis_combat_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisAbyssDivingSuit, out var abyssSuitDef), "Missing aegis_abyss_divingsuit");

            // 1. Verify tuned continuous active drain & immediate impact battery cost across all 7 battery items
            AssertNear(aegisDef.IdleBatteryDrainPerSec, 1.00f, 1e-4f, "Aegis-IV active drain 1.00/s");
            AssertNear(aegisDef.ImpactBatteryCostPerHp, 0.05f, 1e-4f, "Aegis-IV impact cost 0.05/HP");
            AssertNear(prostDef.IdleBatteryDrainPerSec, 1.10f, 1e-4f, "Aegis-Link active drain 1.10/s");
            AssertNear(prostDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Aegis-Link impact cost 0.04/HP");
            AssertNear(heliosDef.IdleBatteryDrainPerSec, 1.00f, 1e-4f, "Helios-360 active drain 1.00/s");
            AssertNear(heliosDef.ImpactBatteryCostPerHp, 0.05f, 1e-4f, "Helios-360 impact cost 0.05/HP");
            AssertNear(vanguardDef.IdleBatteryDrainPerSec, 1.40f, 1e-4f, "Vanguard active drain 1.40/s");
            AssertNear(vanguardDef.ImpactBatteryCostPerHp, 0.05f, 1e-4f, "Vanguard impact cost 0.05/HP");
            AssertNear(domeDef.IdleBatteryDrainPerSec, 1.40f, 1e-4f, "Sanctuary Dome active drain 1.40/s");
            AssertNear(domeDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Sanctuary Dome impact cost 0.04/HP");
            AssertNear(combatSuitDef.IdleBatteryDrainPerSec, 0.95f, 1e-4f, "Combat Diving Suit active drain 0.95/s");
            AssertNear(combatSuitDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Combat Diving Suit impact cost 0.04/HP");
            AssertNear(abyssSuitDef.IdleBatteryDrainPerSec, 1.25f, 1e-4f, "Abyssal Diving Suit active drain 1.25/s");
            AssertNear(abyssSuitDef.ImpactBatteryCostPerHp, 0.04f, 1e-4f, "Abyssal Diving Suit impact cost 0.04/HP");

            // 2. Verify active continuous idle drain rules (RMB-only for directional, always-on for 360)
            var heliosState = new ShieldRuntimeState(null!, heliosDef) { IsEnabled = true, HasPower = true, IsUnderwater = false };
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(heliosState), 1.00f, 1e-4f, "Helios active dry drain 1.00/s");
            heliosState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(heliosState), 1.25f, 1e-4f, "Helios underwater drain 1.25/s");
            heliosState.IsEnabled = false;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(heliosState), 0f, 1e-4f, "Helios disabled drain 0/s");

            var vanguardState = new ShieldRuntimeState(null!, vanguardDef) { IsEnabled = true, HasPower = true, IsUnderwater = false };
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(vanguardState), 1.40f, 1e-4f, "Vanguard active dry drain 1.40/s");
            vanguardState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(vanguardState), 1.75f, 1e-4f, "Vanguard underwater drain 1.75/s");

            var aegisState = new ShieldRuntimeState(null!, aegisDef) { IsEnabled = true, HasPower = true, IsAimProjecting = false };
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(aegisState), 0f, 1e-4f, "Aegis-IV retracted drain 0/s");
            aegisState.IsAimProjecting = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(aegisState), 1.00f, 1e-4f, "Aegis-IV raised drain 1.00/s");

            // 3. Immediate impact & ability battery costs (0 when on wired grid power)
            AssertNear(PersonalShieldManager.AegisBashBatteryCost, 4.0f, 1e-4f, "AegisBashBatteryCost == 4.0");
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

        private static void TestTurretRotationLimitsCwToWorldRoundTrip()
        {
            // 1. Vanilla coilgun dorsal default (180, 360) -> center 90 deg (up), sweep 180 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(180f, 360f, out float center, out float sweep);
            AssertNear(center, 90f, 0.01f, "Coilgun dorsal mount center = 90");
            AssertNear(sweep, 180f, 0.01f, "Coilgun dorsal sweep = 180");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out float minCw, out float maxCw);
            AssertNear(minCw, 180f, 0.01f, "Coilgun inverse minCW = 180");
            AssertNear(maxCw, 360f, 0.01f, "Coilgun inverse maxCW = 360");

            // 2. Dugong ventral coilgun (-0.56, 180.95) -> center 269.805 deg (down), sweep 181.51 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(-0.56f, 180.95f, out center, out sweep);
            AssertNear(center, 269.805f, 0.01f, "Dugong ventral center = 269.805");
            AssertNear(sweep, 181.51f, 0.01f, "Dugong ventral sweep = 181.51");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out minCw, out maxCw);
            ShieldMath.ConvertTurretRotationLimitsToWorld(minCw, maxCw, out float rtCenter, out float rtSweep);
            AssertNear(rtCenter, center, 0.01f, "Dugong ventral round-trip center");
            AssertNear(rtSweep, sweep, 0.01f, "Dugong ventral round-trip sweep");

            // 3. Orca recessed bow-dorsal coilgun (-90.07, 12.18) -> center 38.945 deg, sweep 102.25 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(-90.07f, 12.18f, out center, out sweep);
            AssertNear(center, 38.945f, 0.01f, "Orca bow-dorsal center = 38.945");
            AssertNear(sweep, 102.25f, 0.01f, "Orca bow-dorsal sweep = 102.25");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out minCw, out maxCw);
            ShieldMath.ConvertTurretRotationLimitsToWorld(minCw, maxCw, out rtCenter, out rtSweep);
            AssertNear(rtCenter, center, 0.01f, "Orca bow-dorsal round-trip center");
            AssertNear(rtSweep, sweep, 0.01f, "Orca bow-dorsal round-trip sweep");

            // 4. Winterhalter angled stern-ventral coilgun (47.06, 193.81) -> center 239.565 deg, sweep 146.75 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(47.06f, 193.81f, out center, out sweep);
            AssertNear(center, 239.565f, 0.01f, "Winterhalter stern-ventral center = 239.565");
            AssertNear(sweep, 146.75f, 0.01f, "Winterhalter stern-ventral sweep = 146.75");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out minCw, out maxCw);
            AssertNear(minCw, 47.06f, 0.01f, "Winterhalter inverse minCW = 47.06");
            AssertNear(maxCw, 193.81f, 0.01f, "Winterhalter inverse maxCW = 193.81");

            // 5. Defensive NaN and inverted-limit sanitization
            ShieldMath.ConvertTurretRotationLimitsToWorld(float.NaN, 180f, out center, out sweep);
            AssertNear(center, 90f, 0.01f, "NaN rotation limits fallback center 90");
            AssertNear(sweep, 180f, 0.01f, "NaN rotation limits fallback sweep 180");
            ShieldMath.ConvertTurretRotationLimitsToWorld(360f, 180f, out center, out sweep);
            AssertNear(center, 90f, 0.01f, "Inverted limits swap cleanly to center 90");
            AssertNear(sweep, 180f, 0.01f, "Inverted limits swap cleanly to sweep 180");
        }

        private static void TestTurretClampBearingEdgeClampAndFlipX()
        {
            // Verify all 4 directional definitions carry exact approved radii, arcs, and default sweeps
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSanctuaryDome, out var domeDef), "Missing sanctuary_dome_projector");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emSmall), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterLarge, out var emLarge), "Missing subshield_emitter_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmall), "Missing subshield_retrofit_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retLarge), "Missing subshield_retrofit_large");

            AssertNear(emSmall.RadiusPx, 360f, 0.01f, "Emitter Small radius 360");
            AssertNear(emSmall.ArcWidthDegrees, 90f, 0.01f, "Emitter Small arc 90");
            AssertNear(emSmall.DefaultSweepDegrees, 180f, 0.01f, "Emitter Small sweep 180");
            Assert(emSmall.SupportsSteering && !emSmall.SupportsFixedMode, "Emitter Small is periscope-steerable without Console Fixed Lock");
            AssertNear(emLarge.RadiusPx, 500f, 0.01f, "Emitter Large radius 500");
            AssertNear(emLarge.ArcWidthDegrees, 105f, 0.01f, "Emitter Large arc 105");
            AssertNear(emLarge.DefaultSweepDegrees, 180f, 0.01f, "Emitter Large sweep 180");
            Assert(emLarge.SupportsSteering && !emLarge.SupportsFixedMode, "Emitter Large is periscope-steerable without Console Fixed Lock");
            AssertNear(retSmall.RadiusPx, 300f, 0.01f, "Retrofit Small radius 300");
            AssertNear(retSmall.ArcWidthDegrees, 110f, 0.01f, "Retrofit Small fixed arc 110");
            AssertNear(retSmall.DefaultSweepDegrees, 110f, 0.01f, "Retrofit Small fixed sweep 110");
            Assert(!retSmall.SupportsSteering && !retSmall.SupportsFixedMode, "Retrofit Small must be fixed-only");
            AssertNear(retLarge.RadiusPx, 440f, 0.01f, "Retrofit Large radius 440");
            AssertNear(retLarge.ArcWidthDegrees, 120f, 0.01f, "Retrofit Large fixed arc 120");
            AssertNear(retLarge.DefaultSweepDegrees, 120f, 0.01f, "Retrofit Large fixed sweep 120");
            Assert(!retLarge.SupportsSteering && !retLarge.SupportsFixedMode, "Retrofit Large must be fixed-only");

            // Monotonic umbrella hierarchy: SanctuaryMax (280) < SmallRetrofit (300) < SmallTurret (360) < HeavyRetrofit (440) < HeavyTurret (500)
            Assert(domeDef.MaxRadiusPx < retSmall.RadiusPx &&
                   retSmall.RadiusPx < emSmall.RadiusPx &&
                   emSmall.RadiusPx < retLarge.RadiusPx &&
                   retLarge.RadiusPx < emLarge.RadiusPx,
                "Directional shield radii must follow monotonic hierarchy: SanctuaryMax < SmallRetrofit < SmallTurret < HeavyRetrofit < HeavyTurret");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(null), 360f, 0.01f, "Null fallback turret radius 360");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubEmitterSmall }), 360f, 0.01f, "Small Turret fallback radius 360");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubEmitterLarge }), 500f, 0.01f, "Heavy Turret fallback radius 500");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubRetrofitSmall }), 300f, 0.01f, "Small Retrofit fallback radius 300");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubRetrofitLarge }), 440f, 0.01f, "Heavy Retrofit fallback radius 440");

            // 1. Dorsal 180 deg sweep with 90 deg arc -> halfTravel = +/-45 deg -> legal bearing [45, 135]
            float bIn = ShieldMath.ClampTurretBearing(115f, 90f, 180f, 90f, out bool clamped);
            AssertNear(bIn, 115f, 0.01f, "In-sweep dorsal bearing unchanged");
            Assert(!clamped, "In-sweep dorsal bearing not clamped");

            float bBowStop = ShieldMath.ClampTurretBearing(10f, 90f, 180f, 90f, out clamped);
            AssertNear(bBowStop, 45f, 0.01f, "Bow over-travel clamps to 45 deg edge-stop");
            Assert(clamped, "Bow over-travel flagged clamped");

            float bSternStop = ShieldMath.ClampTurretBearing(175f, 90f, 180f, 90f, out clamped);
            AssertNear(bSternStop, 135f, 0.01f, "Stern over-travel clamps to 135 deg edge-stop");
            Assert(clamped, "Stern over-travel flagged clamped");

            float bThroughHull = ShieldMath.ClampTurretBearing(270f, 90f, 180f, 90f, out clamped);
            Assert(clamped && (Math.Abs(bThroughHull - 45f) < 0.05f || Math.Abs(bThroughHull - 135f) < 0.05f),
                "Through-hull opposite bearing clamps strictly to dorsal stop");

            // 2. Bow wraparound turret (mountCenter=0, sweep=180, arc=90 -> legal [315..360) U [0..45])
            float bWrapOk = ShieldMath.ClampTurretBearing(345f, 0f, 180f, 90f, out clamped);
            AssertNear(bWrapOk, 345f, 0.01f, "Bow wraparound 345 deg inside legal travel");
            Assert(!clamped, "Bow wraparound 345 deg not clamped");

            float bWrapLow = ShieldMath.ClampTurretBearing(290f, 0f, 180f, 90f, out clamped);
            AssertNear(bWrapLow, 315f, 0.01f, "Bow wraparound 290 deg clamps to 315 deg stop");
            Assert(clamped, "Bow wraparound 290 deg flagged clamped");

            // 3. Recessed Orca mount (sweep 102.25 deg) with Heavy Emitter (arc 105 deg > sweep)
            float effArc = ShieldMath.ComputeEffectiveTurretArc(105f, 102.25f);
            AssertNear(effArc, 102.25f, 0.01f, "Effective turret arc clamps to recessed mount sweep");
            float bRecessed = ShieldMath.ClampTurretBearing(75f, 38.945f, 102.25f, 105f, out clamped);
            AssertNear(bRecessed, 38.945f, 0.01f, "Recessed mount with arc >= sweep locks bearing at mountCenter");
            Assert(clamped, "Recessed off-center bearing flagged clamped");

            // 4. MirrorAngleHorizontalDeg (Submarine.FlipX)
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(0f), 180f, 0.01f, "FlipX 0 -> 180");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(180f), 0f, 0.01f, "FlipX 180 -> 0");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(90f), 90f, 0.01f, "FlipX 90 -> 90");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(270f), 270f, 0.01f, "FlipX 270 -> 270");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(39f), 141f, 0.01f, "FlipX 39 -> 141");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(240f), 300f, 0.01f, "FlipX 240 -> 300");
        }

        private static void TestTurretLocalCoverageMeleeAndOutOfRange()
        {
            Vector2 turretPos = new Vector2(100f, 460f);
            const float radiusPx = 480f;
            const float facingDeg = 90f;
            const float effectiveArcDeg = 90f;
            const float mountCenterDeg = 90f;

            // 1. In-range frontal hit above dorsal turret
            bool hitFront = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: new Vector2(120f, 760f),
                attackOrigin: new Vector2(120f, 920f),
                out float dist);
            Assert(hitFront, "In-range frontal dorsal hit must be covered");
            Assert(dist <= radiusPx, "Frontal hit distance within radius");

            // 2. Direct monster bite on outer hull wall directly UNDER the dorsal turret dish (with attacker above)
            Vector2 wallUnderDish = new Vector2(100f, 430f); // 30 px below dish (angle 270 deg from turret!)
            bool biteWithAttacker = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: wallUnderDish,
                attackOrigin: new Vector2(100f, 540f),
                out _);
            Assert(biteWithAttacker, "Monster bite directly under dorsal turret dish must be covered via attackOrigin");

            // 3. Direct hull damage under dorsal turret dish when attackOrigin == null (inward -mountNormal*60 offset)
            bool biteNullOrigin = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: wallUnderDish,
                attackOrigin: null,
                out _);
            Assert(biteNullOrigin, "Null-origin hull damage directly under dorsal turret dish must be covered");

            // 4. Far bow hull section outside turret 480 px local radius must NOT be covered
            bool farMiss = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: new Vector2(820f, 430f), // 720 px away
                attackOrigin: new Vector2(820f, 560f),
                out float farDist);
            Assert(!farMiss && farDist > radiusPx, "Far bow hull outside 480 px turret umbrella must NOT be covered");

            // 5. Opposite-side ventral hull bite below dorsal turret must NOT be covered (both with & without attacker)
            Vector2 ventralWall = new Vector2(100f, 160f); // 300 px below turret (within 480 px radius, wrong side!)
            Assert(!ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: ventralWall,
                attackOrigin: new Vector2(100f, 40f),
                out _), "Ventral attacker under dorsal turret must NOT be covered");
            Assert(!ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: ventralWall,
                attackOrigin: null,
                out _), "Null-origin ventral hull under dorsal turret must NOT be covered");

            // 6. Surface hit point right on the 480 px boundary passes float tolerance cleanly
            Assert(ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: turretPos + new Vector2(0f, radiusPx + 0.1f),
                attackOrigin: turretPos + new Vector2(0f, radiusPx + 200f),
                out _), "Boundary surface hit passes tolerance cleanly");
        }

        private static void TestTurretSegmentAndRayInwardHitAndOutwardPassthrough()
        {
            Vector2 turretPos = new Vector2(0f, 0f);
            const float radiusPx = 480f;
            const float facingDeg = 90f;
            const float effectiveArcDeg = 90f; // [45..135]

            // 1. Inward swept projectile entering the dorsal arc from outside
            bool segHit = ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(0f, 680f),
                new Vector2(0f, 280f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out Vector2 hitPt, out float tSeg, out float hitAngle);
            Assert(segHit, "Inward dorsal segment must intercept turret umbrella");
            AssertNear(hitPt.X, 0f, 0.5f, "Inward hit X = 0");
            AssertNear(hitPt.Y, 480f, 0.5f, "Inward hit Y = 480");
            AssertNear(tSeg, 0.5f, 0.01f, "Inward hit t = 0.5");
            AssertNear(hitAngle, 90f, 0.5f, "Inward hit angle = 90");

            // 2. Outward friendly shot starting inside the turret circle must pass through cleanly
            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(0f, 120f),
                new Vector2(0f, 700f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Friendly outward shot starting inside circle must pass through");

            // 3. Shot entering from outside outside-arc flank (0 deg bow) misses 90+/-45 dorsal arc
            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(700f, 0f),
                new Vector2(200f, 0f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Out-of-arc bow shot must miss dorsal turret arc");

            // 4. Far-away shot passing completely outside 480 px range misses
            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(800f, 680f),
                new Vector2(800f, 280f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Far-end shot outside 480 px radius must miss");

            // 5. Hitscan ray inward hit agrees with segment hit & respects maxRangePx
            bool rayHit = ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 680f),
                new Vector2(0f, -1f),
                maxRangePx: 500f,
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out Vector2 rayPt, out float rayDist, out float rayAngle);
            Assert(rayHit, "Inward dorsal hitscan ray must intercept turret umbrella");
            AssertNear(rayPt.Y, 480f, 0.5f, "Ray hit Y = 480");
            AssertNear(rayDist, 200f, 0.5f, "Ray distance = 200 px");
            AssertNear(rayAngle, 90f, 0.5f, "Ray angle = 90 deg");

            // 6. Outward friendly hitscan ray from inside umbrella passes through
            Assert(!ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 100f),
                new Vector2(0f, 1f),
                maxRangePx: 1000f,
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Outward hitscan ray from inside turret umbrella must pass through");

            // 7. Short ray stopping before the 480 px umbrella misses
            Assert(!ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 800f),
                new Vector2(0f, -1f),
                maxRangePx: 200f,
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Ray stopping before umbrella surface must miss");
        }

        private static void TestTurretMountQuantizationPersistenceAndConsoleClamp()
        {
            // 1. AegisShieldStateRecord mount quantization exact cardinals + vanilla recessed cutouts + 0 unset
            Assert(!AegisShieldStateRecord.TryDecodeMountLimits(0, 0, out _, out _), "0/0 mount bytes decode as unset");
            Assert(!AegisShieldStateRecord.TryDecodeMountLimits(64, 0, out _, out _), "Partial 0 sweep decodes as unset");
            Assert(AegisShieldStateRecord.EncodeMountCenter(90f, hasExplicitLimits: false) == 0, "Non-explicit center encodes 0");
            Assert(AegisShieldStateRecord.EncodeMountSweep(180f, hasExplicitLimits: false) == 0, "Non-explicit sweep encodes 0");

            float[] cardinalCenters = { 0f, 90f, 180f, 270f };
            float[] standardSweeps = { 10f, 160f, 180f, 360f };
            for (int i = 0; i < cardinalCenters.Length; i++)
            {
                byte qc = AegisShieldStateRecord.EncodeMountCenter(cardinalCenters[i], true);
                byte qs = AegisShieldStateRecord.EncodeMountSweep(standardSweeps[i], true);
                Assert(AegisShieldStateRecord.TryDecodeMountLimits(qc, qs, out float dc, out float ds), "Cardinal mount decode");
                AssertNear(dc, cardinalCenters[i], 0.01f, $"Exact cardinal center {cardinalCenters[i]}");
                AssertNear(ds, standardSweeps[i], 0.01f, $"Exact standard sweep {standardSweeps[i]}");
            }

            // Recessed Orca & Winterhalter round-trip within <= 0.8 deg quantization resolution
            byte orcaC = AegisShieldStateRecord.EncodeMountCenter(38.945f, true);
            byte orcaS = AegisShieldStateRecord.EncodeMountSweep(102.25f, true);
            Assert(AegisShieldStateRecord.TryDecodeMountLimits(orcaC, orcaS, out float orcaDc, out float orcaDs), "Orca mount decode");
            Assert(Math.Abs(ShieldMath.DeltaAngleDeg(orcaDc, 38.945f)) <= 0.8f, "Orca center quantization <= 0.8 deg");
            Assert(Math.Abs(orcaDs - 102.25f) <= 0.8f, "Orca sweep quantization <= 0.8 deg");

            // 2. XML save/load round-trip of aegis_mount_center & aegis_mount_sweep with bearing clamp on load
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterDef), "Missing subshield_emitter_small");
            var savedState = new ShieldRuntimeState(null!, emitterDef)
            {
                MountCenterDeg = 270f,
                MountSweepDeg = 180f,
                HasExplicitMountLimits = true,
                FacingAngleDeg = 240f,
                IsEnabled = true
            };
            var xel = new XElement("Item");
            ShieldStateStore.SaveStateToXml(savedState, xel);
            Assert(xel.Attribute("aegis_mount_center") != null && xel.Attribute("aegis_mount_sweep") != null,
                "SaveStateToXml writes aegis_mount_center and aegis_mount_sweep for directional emitters");

            var loadedState = new ShieldRuntimeState(null!, emitterDef);
            ShieldStateStore.LoadStateFromXml(loadedState, xel);
            Assert(loadedState.HasExplicitMountLimits, "LoadStateFromXml restores HasExplicitMountLimits");
            AssertNear(loadedState.MountCenterDeg, 270f, 0.1f, "Loaded MountCenterDeg = 270");
            AssertNear(loadedState.MountSweepDeg, 180f, 0.1f, "Loaded MountSweepDeg = 180");
            AssertNear(loadedState.FacingAngleDeg, 240f, 0.1f, "Loaded FacingAngleDeg = 240");

            // Out-of-sweep saved angle clamps cleanly on load
            xel.SetAttributeValue("aegis_angle", "90.0");
            var clampedLoad = new ShieldRuntimeState(null!, emitterDef);
            ShieldStateStore.LoadStateFromXml(clampedLoad, xel);
            Assert(Math.Abs(ShieldMath.DeltaAngleDeg(clampedLoad.FacingAngleDeg, 270f)) <= 45.1f,
                "Out-of-sweep aegis_angle clamps cleanly into ventral legal stops on load");

            // 3. SubmarineShieldManager.ClampFacingForShield enforces mount stops cleanly
            float clampedDorsal = SubmarineShieldManager.ClampFacingForShield(savedState, 190f);
            AssertNear(clampedDorsal, 225f, 0.01f, "Ventral 270+/-45 emitter clamps 190 deg to 225 deg stop");
        }

        private static void AttachMockHoldable(Item item, bool attachable, bool attached)
        {
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var holdable = (Holdable)RuntimeHelpers.GetUninitializedObject(typeof(Holdable));
            typeof(ItemComponent).GetField("item", instFlags)?.SetValue(holdable, item);
            typeof(Holdable).GetField("attachable", instFlags)?.SetValue(holdable, attachable);
            typeof(Holdable).GetField("attached", instFlags)?.SetValue(holdable, attached);

            var compList = typeof(Item).GetField("components", instFlags)?.GetValue(item) as List<ItemComponent>;
            compList?.Add(holdable);
            var byType = typeof(Item).GetField("componentsByType", instFlags)?.GetValue(item) as Dictionary<Type, List<ItemComponent>>;
            if (byType != null)
            {
                if (!byType.TryGetValue(typeof(Holdable), out var typedList))
                {
                    typedList = new List<ItemComponent>();
                    byType[typeof(Holdable)] = typedList;
                }
                typedList.Add(holdable);
            }
        }

        private static void TestRetrofitFixedBarrierAutoEnableSnapAndConsoleFilter()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmallDef), "Missing subshield_retrofit_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retLargeDef), "Missing subshield_retrofit_large");

            // 1. Legacy save XML with rotated aegis_angle, 160 deg sweep, and aegis_fixed=true snaps cleanly to MountCenterDeg
            var legacyXml = new XElement("Item",
                new XAttribute("aegis_angle", "125.0"),
                new XAttribute("aegis_mount_center", "90.0"),
                new XAttribute("aegis_mount_sweep", "160.0"),
                new XAttribute("aegis_fixed", "true"),
                new XAttribute("aegis_enabled", "true"));
            var loadedRet = new ShieldRuntimeState(null!, retSmallDef);
            ShieldStateStore.LoadStateFromXml(loadedRet, legacyXml);
            Assert(loadedRet.HasExplicitMountLimits, "Loaded retrofit retains explicit mount limits");
            AssertNear(loadedRet.MountCenterDeg, 90f, 0.01f, "Loaded retrofit MountCenterDeg = 90");
            AssertNear(loadedRet.FacingAngleDeg, 90f, 0.01f, "Legacy rotated retrofit aegis_angle snaps to MountCenterDeg");
            AssertNear(loadedRet.MountSweepDeg, 110f, 0.01f, "Loaded retrofit MountSweepDeg snaps to fixed arc 110");
            Assert(!loadedRet.FixedMode, "Fixed-only retrofit clears legacy aegis_fixed flag on load");

            // 2. GetTurretMountLimits enforces fixed sweep == arcWidth and snaps stale facing angles back to MountCenterDeg
            var heavyRetState = new ShieldRuntimeState(null!, retLargeDef)
            {
                MountCenterDeg = 270f,
                MountSweepDeg = 160f,
                FacingAngleDeg = 215f,
                HasExplicitMountLimits = true
            };
            SubmarineShieldManager.GetTurretMountLimits(
                heavyRetState,
                out float mc,
                out float ms,
                out float effArc,
                out float radiusPx);
            AssertNear(mc, 270f, 0.01f, "Heavy retrofit mountCenter = 270");
            AssertNear(ms, 120f, 0.01f, "Heavy retrofit mountSweep locks to 120");
            AssertNear(effArc, 120f, 0.01f, "Heavy retrofit effectiveArc = 120");
            AssertNear(radiusPx, 440f, 0.01f, "Heavy retrofit radius = 440");
            AssertNear(heavyRetState.FacingAngleDeg, 270f, 0.01f, "GetTurretMountLimits snaps stale retrofit facing to mountCenter");

            // 3. Console discovery excludes unmounted spares (shelf/inventory), includes installed barriers,
            //    and rejects SetFacingAngle & SetFixedMode while allowing Power/Overcharge/Recharge control
            var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
            var mgr = SubmarineShieldManager.Instance ?? new SubmarineShieldManager();
            try
            {
                ShieldStateStore.ResetAll();
                var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
                var console = CreateTestItem(500, ShieldDefinitions.IdSubConsole, sub);

                var mountedRetrofit = CreateTestItem(501, ShieldDefinitions.IdSubRetrofitSmall, sub);
                AttachMockHoldable(mountedRetrofit, attachable: true, attached: true);

                var shelfSpareRetrofit = CreateTestItem(502, ShieldDefinitions.IdSubRetrofitLarge, sub);
                AttachMockHoldable(shelfSpareRetrofit, attachable: true, attached: false);

                var stowedRetrofit = CreateTestItem(503, ShieldDefinitions.IdSubRetrofitSmall, sub);
                AttachMockHoldable(stowedRetrofit, attachable: true, attached: true);
                var fakeInv = (Inventory)RuntimeHelpers.GetUninitializedObject(typeof(ItemInventory));
                typeof(Item).GetField("parentInventory", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(stowedRetrofit, fakeInv);

                var mountedState = new ShieldRuntimeState(mountedRetrofit, retSmallDef)
                {
                    MountCenterDeg = 90f,
                    FacingAngleDeg = 90f,
                    HasExplicitMountLimits = true
                };
                var shelfState = new ShieldRuntimeState(shelfSpareRetrofit, retLargeDef);
                var stowedState = new ShieldRuntimeState(stowedRetrofit, retSmallDef);

                Assert(mountedState.IsEnabled, "Mounted retrofit initializes auto-enabled (DefaultEnabled=true)");
                Assert(SubmarineShieldManager.IsMountedForConsoleDiscovery(mountedRetrofit), "Attached exterior retrofit must be discovered by console");
                Assert(!SubmarineShieldManager.IsMountedForConsoleDiscovery(shelfSpareRetrofit), "Unattached shelf spare must be excluded from console");
                Assert(!SubmarineShieldManager.IsMountedForConsoleDiscovery(stowedRetrofit), "Inventory-stowed retrofit must be excluded from console");

                ShieldStateStore.RegisterStateForTesting(mountedRetrofit, mountedState);
                ShieldStateStore.RegisterStateForTesting(shelfSpareRetrofit, shelfState);
                ShieldStateStore.RegisterStateForTesting(stowedRetrofit, stowedState);

                var discovered = SubmarineShieldManager.GetConsoleTargetShields(console);
                Assert(discovered.Count == 1 && discovered[0].Item.ID == 501,
                    $"Console auto-discovery must include only the mounted retrofit (count={discovered.Count})");

                // Per-unit SetFacingAngle & SetFixedMode rejected; Power, Overcharge, Recharge succeed
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFacingAngle, 180f, mountedRetrofit.ID),
                    "Per-unit SetFacingAngle must be rejected on fixed retrofit");
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, mountedRetrofit.ID),
                    "Per-unit SetFixedMode must be rejected on fixed retrofit");
                AssertNear(mountedState.FacingAngleDeg, 90f, 0.01f, "Fixed retrofit facing stays locked at 90");

                // Bulk targetItemId=0 SetFacingAngle must be strictly rejected and leave fixed retrofit untouched
                Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFacingAngle, 210f, targetItemId: 0),
                    "Console bulk targetItemId=0 SetFacingAngle must be rejected");
                AssertNear(mountedState.FacingAngleDeg, 90f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not rotate fixed retrofit");

                // Power toggle, Overcharge, and Recharge Rate work cleanly on fixed retrofit
                Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 0f, mountedRetrofit.ID) && !mountedState.IsEnabled,
                    "Console can toggle fixed retrofit OFF");
                Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 1f, mountedRetrofit.ID) && mountedState.IsEnabled,
                    "Console can toggle fixed retrofit back ON");
                Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetOvercharge, 1f, mountedRetrofit.ID) && mountedState.OverchargeMode,
                    "Console can toggle Overcharge on fixed retrofit");
                Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetRechargeRate, 0.55f, mountedRetrofit.ID) &&
                       Math.Abs(mountedState.RechargeRatePct - 0.55f) < 0.001f,
                    "Console can tune Recharge Rate on fixed retrofit");
            }
            finally
            {
                ShieldStateStore.RestoreSnapshotForTesting(snapshot);
            }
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
            ShieldDefinitions.EnsureLoaded();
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
            ShieldDefinitions.EnsureLoaded();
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

            // 3. Phase-Insulated Dampeners (aegis_shield_hardening): -12% EMP/Energy dmg & -15% wear per lvl, floored at 0.50x
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(-1), 1.00f, 0.0001f, "Hardening dmg mult lv -1");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(0), 1.00f, 0.0001f, "Hardening dmg mult lv 0");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(1), 0.88f, 0.0001f, "Hardening dmg mult lv 1");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(3), 0.64f, 0.0001f, "Hardening dmg mult lv 3");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(4), 0.52f, 0.0001f, "Hardening dmg mult lv 4 (Attack +1)");
            AssertNear(ShieldMath.ComputeHardeningDamageMultiplier(6), 0.50f, 0.0001f, "Hardening dmg mult clamped at 0.50x");

            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(-1), 1.00f, 0.0001f, "Hardening wear mult lv -1");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(0), 1.00f, 0.0001f, "Hardening wear mult lv 0");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(1), 0.85f, 0.0001f, "Hardening wear mult lv 1");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(3), 0.55f, 0.0001f, "Hardening wear mult lv 3");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(4), 0.50f, 0.0001f, "Hardening wear mult lv 4 floor");
            AssertNear(ShieldMath.ComputeHardeningWearMultiplier(6), 0.50f, 0.0001f, "Hardening wear mult clamped at 0.50x");

            // Multiplicative EMP hardening stacking on Heavy Core (0.25 * 0.64 = 0.16 > 0.05 floor)
            float heavyHardenedEmp = heavyDef.EmpMultiplier * ShieldMath.ComputeHardeningDamageMultiplier(3);
            var heavyAbs = ShieldMath.ComputeAbsorption(1800f, 100f, isEmp: true, isEnergy: false, heavyHardenedEmp, heavyDef.EnergyMultiplier, isUnderwater: false);
            AssertNear(heavyAbs.Absorbed, 100f * heavyHardenedEmp, 0.05f, "Heavy Core + Lv.3 Hardening stacks multiplicatively without floor distortion");

            // 4. Harmonic Power Efficiency (aegis_shield_efficiency) across Lv.0..6+ (Transport +1 hits exact 0.40x floor at Lv.6)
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

            AssertNear(lv3Kw, baseKw * 0.70f, 0.05f, "Efficiency Lv.3 scales kW to 0.70x");
            AssertNear(lv5Kw, baseKw * 0.50f, 0.05f, "Efficiency Lv.5 scales kW to 0.50x");
            AssertNear(lv6Kw, baseKw * 0.40f, 0.05f, "Efficiency Lv.6 (Transport +1) hits exact 0.40x floor");
            AssertNear(lv8Kw, baseKw * 0.40f, 0.05f, "Efficiency Lv.8 remains clamped at 0.40x floor");

            // 5. Shield Recharge Rate (aegis_shield_recharge): +35%/lvl across Lv.0..6 + all 7 lowered submarine base rates
            float bonusPerLvl = ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel;
            AssertNear(bonusPerLvl, 0.35f, 0.0001f, "GlobalRules.UpgradeRechargeBonusPerLevel = 0.35");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(-1, bonusPerLvl), 1.00f, 0.0001f, "Recharge mult lv -1");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(0, bonusPerLvl), 1.00f, 0.0001f, "Recharge mult lv 0");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(1, bonusPerLvl), 1.35f, 0.0001f, "Recharge mult lv 1");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(2, bonusPerLvl), 1.70f, 0.0001f, "Recharge mult lv 2 (T1)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(3, bonusPerLvl), 2.05f, 0.0001f, "Recharge mult lv 3 (T2)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(4, bonusPerLvl), 2.40f, 0.0001f, "Recharge mult lv 4");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(5, bonusPerLvl), 2.75f, 0.0001f, "Recharge mult lv 5 (T3)");
            AssertNear(ShieldMath.ComputeRechargeRateMultiplier(6, bonusPerLvl), 3.10f, 0.0001f, "Recharge mult lv 6 (Scout +1)");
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
            AssertNear(emLargeDef.RechargeRate, 55f, 0.01f, "Heavy Turret base RechargeRate = 55 HP/s");
            AssertNear(retSmallDef.RechargeRate, 25f, 0.01f, "Small Retrofit base RechargeRate = 25 HP/s");
            AssertNear(retLargeDef.RechargeRate, 45f, 0.01f, "Heavy Retrofit base RechargeRate = 45 HP/s");
            AssertNear(breachDef.RechargeRate, 25f, 0.01f, "Breach-Seal base RechargeRate = 25 HP/s");
            AssertNear(coreDef.RechargeRate * ShieldMath.ComputeRechargeRateMultiplier(5, bonusPerLvl), 55f, 0.01f, "Base Core Lv.5 effective RechargeRate = 55 HP/s");
            AssertNear(heavyDef.RechargeRate * ShieldMath.ComputeRechargeRateMultiplier(5, bonusPerLvl), 110f, 0.01f, "Heavy Core Lv.5 effective RechargeRate = 110 HP/s");
        }

        private static void TestSwappableAttachableAllowSwappingMountedGating()
        {
            // 1. Pure truth-table check on ComputeAttachableAllowSwapping
            Assert(SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, true),
                "Mounted attachable swappable shield must allow swapping");
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, false),
                "Unmounted attachable swappable spare must NOT allow swapping");
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(true, false, true),
                "Non-attachable swappable item must return false from attachable helper");
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(false, true, true),
                "Non-swappable attachable item must NOT allow swapping");

            // 2. Runtime SyncAttachableAllowSwapping gating on mock Items
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var swappableField = typeof(ItemPrefab).GetField("<SwappableItem>k__BackingField", instFlags);
            Assert(swappableField != null, "ItemPrefab.<SwappableItem>k__BackingField must exist for swappable test");

            var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));

            // Mounted swappable core (starts AllowSwapping=false as on vanilla Player subs -> flips to true when mounted, false when detached)
            var coreItem = CreateTestItem(601, ShieldDefinitions.IdSubCore360, sub);
            var mockSwap = (SwappableItem)RuntimeHelpers.GetUninitializedObject(typeof(SwappableItem));
            swappableField!.SetValue(coreItem.Prefab, mockSwap);
            AttachMockHoldable(coreItem, attachable: true, attached: true);
            coreItem.AllowSwapping = false;

            SubmarineShieldManager.SyncAttachableAllowSwapping(coreItem, mounted: true);
            Assert(coreItem.AllowSwapping, "Mounted swappable core must flip AllowSwapping to true on vanilla subs");

            SubmarineShieldManager.SyncAttachableAllowSwapping(coreItem, mounted: false);
            Assert(!coreItem.AllowSwapping, "Detached/stowed swappable core spare must flip AllowSwapping back to false");

            // Non-attachable turret hardpoint emitter must NOT have its AllowSwapping modified by SyncAttachableAllowSwapping
            var turretEmitter = CreateTestItem(602, ShieldDefinitions.IdSubEmitterSmall, sub);
            swappableField.SetValue(turretEmitter.Prefab, mockSwap);
            turretEmitter.AllowSwapping = true;
            SubmarineShieldManager.SyncAttachableAllowSwapping(turretEmitter, mounted: false);
            Assert(turretEmitter.AllowSwapping, "Non-attachable turret emitter AllowSwapping must remain untouched");

            // Non-swappable attachable device (breach seal) must remain AllowSwapping=false even when mounted
            var breachSeal = CreateTestItem(603, ShieldDefinitions.IdSubBreachSeal, sub);
            AttachMockHoldable(breachSeal, attachable: true, attached: true);
            breachSeal.AllowSwapping = false;
            SubmarineShieldManager.SyncAttachableAllowSwapping(breachSeal, mounted: true);
            Assert(!breachSeal.AllowSwapping, "Non-swappable breach seal must stay AllowSwapping=false");
        }

        private static bool IsPointInsideOrientedEnvelope(ShieldMath.OrientedBodyEnvelope env, Vector2 worldPoint)
        {
            Vector2 axisUp = env.AxisUpWorld;
            Vector2 axisRight = new Vector2(axisUp.Y, -axisUp.X);
            Vector2 d = worldPoint - env.CenterWorld;
            float u = Vector2.Dot(d, axisUp) / Math.Max(1f, env.MajorRadiusPx);
            float v = Vector2.Dot(d, axisRight) / Math.Max(1f, env.MinorRadiusPx);
            return (u * u + v * v) <= 1.0005f;
        }

        private static void TestPersonal360FullBodyEnvelopeStandingSwimmingCrouching()
        {
            Vector2 torso = new Vector2(120f, 340f);

            // 1. Standing human (exact HumanDefaultRagdoll proportions relative to Torso)
            ReadOnlySpan<ShieldMath.BodyLimbSample> standing = stackalloc ShieldMath.BodyLimbSample[]
            {
                new(torso + new Vector2(0f, 39.9f), 32f, 18f, 24f),     // Head
                new(torso, 22f, 22f, 28f),                               // Torso
                new(torso + new Vector2(0f, -26.7f), 22f, 22f, 28f),     // Waist
                new(torso + new Vector2(-6f, -48.8f), 18f, 18f, 22f),    // LeftThigh
                new(torso + new Vector2(6f, -48.8f), 18f, 18f, 22f),     // RightThigh
                new(torso + new Vector2(-10f, -89.0f), 18f, 18f, 22f),   // LeftLeg
                new(torso + new Vector2(10f, -89.0f), 18f, 18f, 22f),    // RightLeg
                new(torso + new Vector2(-12f, -112.6f), 16f, 18f, 22f),  // LeftFoot
                new(torso + new Vector2(12f, -112.6f), 16f, 18f, 22f),   // RightFoot
                new(torso + new Vector2(-14f, -8f), 16f, 16f, 22f),      // LeftArm
                new(torso + new Vector2(14f, -8f), 16f, 16f, 22f),       // RightArm
            };

            var standEnv = ShieldMath.FitOrientedBodyEnvelope(
                standing,
                torso,
                spineBottomWorld: torso + new Vector2(0f, -112.6f),
                spineTopWorld: torso + new Vector2(0f, 39.9f),
                hasValidSpine: true);

            AssertNear(standEnv.AxisUpWorld.X, 0f, 0.01f, "Standing AxisUpWorld.X");
            AssertNear(standEnv.AxisUpWorld.Y, 1f, 0.01f, "Standing AxisUpWorld.Y");
            Assert(standEnv.CenterWorld.Y < torso.Y - 20f && standEnv.CenterWorld.Y > torso.Y - 40f,
                $"Standing center must sit around hip/belt below torso (got dy={standEnv.CenterWorld.Y - torso.Y:F1})");
            Assert(standEnv.MajorRadiusPx >= 100f && standEnv.MajorRadiusPx <= 122f,
                $"Standing MajorRadiusPx expected ~104-112 px (got {standEnv.MajorRadiusPx:F1})");
            Assert(IsPointInsideOrientedEnvelope(standEnv, torso + new Vector2(0f, 68f)),
                "Standing full-body aura must enclose head + helmet top (+68 px)");
            Assert(IsPointInsideOrientedEnvelope(standEnv, torso + new Vector2(-14f, -125f)) &&
                   IsPointInsideOrientedEnvelope(standEnv, torso + new Vector2(14f, -125f)),
                "Standing full-body aura must enclose both boot soles (-125 px)");
            Assert(IsPointInsideOrientedEnvelope(standEnv, torso + new Vector2(-10f, -89f)) &&
                   IsPointInsideOrientedEnvelope(standEnv, torso + new Vector2(10f, -89f)),
                "Standing full-body aura must enclose knees & calves (-89 px)");

            // 2. Swimming horizontally (+X head-first)
            ReadOnlySpan<ShieldMath.BodyLimbSample> swimming = stackalloc ShieldMath.BodyLimbSample[]
            {
                new(torso + new Vector2(39.9f, 0f), 32f, 18f, 24f),      // Head
                new(torso, 22f, 22f, 28f),                               // Torso
                new(torso + new Vector2(-26.7f, 0f), 22f, 22f, 28f),     // Waist
                new(torso + new Vector2(-89.0f, -8f), 18f, 18f, 22f),    // LeftLeg
                new(torso + new Vector2(-89.0f, 8f), 18f, 18f, 22f),     // RightLeg
                new(torso + new Vector2(-112.6f, -10f), 16f, 18f, 22f),  // LeftFoot
                new(torso + new Vector2(-112.6f, 10f), 16f, 18f, 22f),   // RightFoot
            };

            var swimEnv = ShieldMath.FitOrientedBodyEnvelope(
                swimming,
                torso,
                spineBottomWorld: torso + new Vector2(-112.6f, 0f),
                spineTopWorld: torso + new Vector2(39.9f, 0f),
                hasValidSpine: true);

            AssertNear(swimEnv.AxisUpWorld.X, 1f, 0.01f, "Horizontal swim AxisUpWorld.X = +1");
            AssertNear(swimEnv.AxisUpWorld.Y, 0f, 0.01f, "Horizontal swim AxisUpWorld.Y = 0");
            Assert(IsPointInsideOrientedEnvelope(swimEnv, torso + new Vector2(68f, 0f)),
                "Horizontal swim aura must enclose helmet front (+68 px along +X)");
            Assert(IsPointInsideOrientedEnvelope(swimEnv, torso + new Vector2(-125f, -10f)) &&
                   IsPointInsideOrientedEnvelope(swimEnv, torso + new Vector2(-125f, 10f)),
                "Horizontal swim aura must enclose both fins (-125 px along -X)");

            // 3. Crouching shrinks MajorRadiusPx cleanly while still enclosing head and boots
            ReadOnlySpan<ShieldMath.BodyLimbSample> crouching = stackalloc ShieldMath.BodyLimbSample[]
            {
                new(torso + new Vector2(0f, 20f), 32f, 18f, 24f),
                new(torso, 22f, 22f, 28f),
                new(torso + new Vector2(-14f, -34f), 18f, 18f, 22f),
                new(torso + new Vector2(14f, -34f), 18f, 18f, 22f),
                new(torso + new Vector2(-10f, -64f), 16f, 18f, 22f),
                new(torso + new Vector2(10f, -64f), 16f, 18f, 22f),
            };

            var crouchEnv = ShieldMath.FitOrientedBodyEnvelope(
                crouching,
                torso,
                spineBottomWorld: torso + new Vector2(0f, -64f),
                spineTopWorld: torso + new Vector2(0f, 20f),
                hasValidSpine: true);

            Assert(crouchEnv.MajorRadiusPx < standEnv.MajorRadiusPx - 20f && crouchEnv.MajorRadiusPx >= 56f,
                $"Crouching must shrink MajorRadiusPx cleanly (stand={standEnv.MajorRadiusPx:F1}, crouch={crouchEnv.MajorRadiusPx:F1})");
            Assert(IsPointInsideOrientedEnvelope(crouchEnv, torso + new Vector2(0f, 48f)) &&
                   IsPointInsideOrientedEnvelope(crouchEnv, torso + new Vector2(-10f, -76f)) &&
                   IsPointInsideOrientedEnvelope(crouchEnv, torso + new Vector2(10f, -76f)),
                "Crouching aura must still enclose head and both boots");

            // 4. Outstretched rifle hands (v = +120 px, ClampLateralReach = true) must NOT balloon MinorRadiusPx
            ReadOnlySpan<ShieldMath.BodyLimbSample> aiming = stackalloc ShieldMath.BodyLimbSample[]
            {
                new(torso + new Vector2(0f, 39.9f), 32f, 18f, 24f),
                new(torso, 22f, 22f, 28f),
                new(torso + new Vector2(-12f, -112.6f), 16f, 18f, 22f),
                new(torso + new Vector2(12f, -112.6f), 16f, 18f, 22f),
                new(torso + new Vector2(95f, 4f), 14f, 14f, 16f, clampLateralReach: true),
                new(torso + new Vector2(120f, 5f), 14f, 14f, 16f, clampLateralReach: true),
            };

            var aimEnv = ShieldMath.FitOrientedBodyEnvelope(
                aiming,
                torso,
                spineBottomWorld: torso + new Vector2(0f, -112.6f),
                spineTopWorld: torso + new Vector2(0f, 39.9f),
                hasValidSpine: true);

            Assert(aimEnv.MinorRadiusPx <= 76f,
                $"Outstretched ClampLateralReach hands must not balloon MinorRadiusPx (got {aimEnv.MinorRadiusPx:F1})");

            // 5. Empty, all-NaN, or severed/invalid spine fallbacks stay finite and well-formed
            var defaultEnv = ShieldMath.CreateDefaultPersonal360Envelope(torso);
            var emptyEnv = ShieldMath.FitOrientedBodyEnvelope(
                ReadOnlySpan<ShieldMath.BodyLimbSample>.Empty,
                torso,
                Vector2.Zero,
                Vector2.Zero,
                hasValidSpine: false);
            AssertNear(emptyEnv.CenterWorld.X, defaultEnv.CenterWorld.X, 0.01f, "Empty fallback Center.X");
            AssertNear(emptyEnv.CenterWorld.Y, defaultEnv.CenterWorld.Y, 0.01f, "Empty fallback Center.Y");
            AssertNear(emptyEnv.MajorRadiusPx, 104f, 0.01f, "Empty fallback MajorRadiusPx");
            AssertNear(emptyEnv.MinorRadiusPx, 48f, 0.01f, "Empty fallback MinorRadiusPx");

            ReadOnlySpan<ShieldMath.BodyLimbSample> nanSamples = stackalloc ShieldMath.BodyLimbSample[]
            {
                new(new Vector2(float.NaN, float.PositiveInfinity), 20f, 20f, 20f)
            };
            var nanEnv = ShieldMath.FitOrientedBodyEnvelope(nanSamples, torso, torso, torso, hasValidSpine: true);
            AssertNear(nanEnv.MajorRadiusPx, 104f, 0.01f, "NaN-only fallback MajorRadiusPx");
            AssertNear(nanEnv.AxisUpWorld.Y, 1f, 0.01f, "Degenerate spine defaults AxisUpWorld upright");
        }

        private static void TestSubmarineEnvelopeAdaptiveRoundedBoxOverhangSdfAndIntersections()
        {
            Vector2 center = new Vector2(500f, -200f);

            // 1. Boxy submarine (AegisProvingGround 2400x544, sharp corners at (+-1200, +-272)) @ pad = 50 px
            ReadOnlySpan<Vector2> boxyHull = stackalloc Vector2[]
            {
                center + new Vector2(-1200f, -272f),
                center + new Vector2(1200f, -272f),
                center + new Vector2(1200f, 272f),
                center + new Vector2(-1200f, 272f),
            };

            var boxyPill = ShieldMath.FitAdaptiveRoundedBox(center, 1200f, 272f, boxyHull, paddingPx: 50f);
            // Soft pill floor (minCr=65) yields ~+77 px overhang (vs +547 px old ellipse) and R ~ 142 px
            Assert(boxyPill.HalfW > 1270f && boxyPill.HalfW < 1285f,
                $"Boxy sub HalfW should be ~1277 px (+77 overhang, got {boxyPill.HalfW:F1})");
            Assert(boxyPill.HalfH > 342f && boxyPill.HalfH < 357f,
                $"Boxy sub HalfH should be ~349 px (+77 overhang, got {boxyPill.HalfH:F1})");
            Assert(boxyPill.CornerR > 135f && boxyPill.CornerR < 150f,
                $"Boxy sub CornerR should be ~142 px (got {boxyPill.CornerR:F1})");
            for (int i = 0; i < boxyHull.Length; i++)
            {
                float cornerSdf = ShieldMath.EvaluateRoundedBoxSdf(boxyHull[i], in boxyPill, out _, out _);
                Assert(cornerSdf <= -49.5f,
                    $"Every boxy hull corner must stay >= 50 px inside shield (corner {i} sdf={cornerSdf:F2})");
            }

            // Exact zero-floor check yields exact +50 px overhang & R = 50 px
            var boxyExact = ShieldMath.FitAdaptiveRoundedBox(center, 1200f, 272f, boxyHull, paddingPx: 50f, minCornerFloorPx: 0f);
            AssertNear(boxyExact.HalfW, 1250f, 0.1f, "Zero-floor boxy HalfW = hw + pad");
            AssertNear(boxyExact.HalfH, 322f, 0.1f, "Zero-floor boxy HalfH = hh + pad");
            AssertNear(boxyExact.CornerR, 50f, 0.1f, "Zero-floor boxy CornerR = pad");

            // 2. Tapered submarine (Orca-like 4208x1008 with beveled bow/stern corners) stays at exact +50 px overhang
            ReadOnlySpan<Vector2> taperedHull = stackalloc Vector2[]
            {
                center + new Vector2(-2104f, 0f),
                center + new Vector2(-1750f, 504f),
                center + new Vector2(1750f, 504f),
                center + new Vector2(2104f, 0f),
                center + new Vector2(1750f, -504f),
                center + new Vector2(-1750f, -504f),
            };
            var taperedEnv = ShieldMath.FitAdaptiveRoundedBox(center, 2104f, 504f, taperedHull, paddingPx: 50f);
            AssertNear(taperedEnv.HalfW, 2154f, 0.2f, "Tapered sub bow overhang stays exact +50 px");
            AssertNear(taperedEnv.HalfH, 554f, 0.2f, "Tapered sub top overhang stays exact +50 px");
            Assert(taperedEnv.CornerR > 250f, $"Tapered sub keeps generous aerodynamic CornerR (got {taperedEnv.CornerR:F1})");

            // 3. SDF, closest surface point & unit outward normals
            float bowSdf = ShieldMath.EvaluateRoundedBoxSdf(center + new Vector2(boxyPill.HalfW + 30f, 10f), in boxyPill, out Vector2 bowPt, out Vector2 bowNorm);
            AssertNear(bowSdf, 30f, 0.05f, "Bow flat face SDF = +30");
            AssertNear(bowPt.X, center.X + boxyPill.HalfW, 0.05f, "Bow closest surface X");
            AssertNear(bowNorm.X, 1f, 0.001f, "Bow outward normal X = +1");
            AssertNear(bowNorm.Y, 0f, 0.001f, "Bow outward normal Y = 0");

            float invSqrt2 = 1f / MathF.Sqrt(2f);
            Vector2 diagProbe = center + new Vector2(
                boxyPill.InnerHalfW + (boxyPill.CornerR + 20f) * invSqrt2,
                boxyPill.InnerHalfH + (boxyPill.CornerR + 20f) * invSqrt2);
            float cornerProbeSdf = ShieldMath.EvaluateRoundedBoxSdf(diagProbe, in boxyPill, out _, out Vector2 cornerNorm);
            AssertNear(cornerProbeSdf, 20f, 0.05f, "45-deg corner probe SDF = +20");
            AssertNear(cornerNorm.X, invSqrt2, 0.005f, "45-deg corner normal X");
            AssertNear(cornerNorm.Y, invSqrt2, 0.005f, "45-deg corner normal Y");

            Assert(ShieldMath.IsPointInsideRoundedBox(center, in boxyPill), "Center is inside rounded box");
            Assert(!ShieldMath.IsPointInsideRoundedBox(diagProbe, in boxyPill), "External corner probe is outside rounded box");

            // 4. Exact O(1) swept segment, hitscan ray & one-way outward friendly-fire checks
            bool bowHit = ShieldMath.TryIntersectSegmentRoundedBox(
                center + new Vector2(boxyPill.HalfW + 200f, 0f),
                center + new Vector2(boxyPill.HalfW - 200f, 0f),
                in boxyPill,
                out Vector2 bowHitPt,
                out float bowT,
                out Vector2 bowHitNorm);
            Assert(bowHit, "Inward horizontal bow shot hits rounded box");
            AssertNear(bowHitPt.X, center.X + boxyPill.HalfW, 0.1f, "Bow hit X matches HalfW");
            AssertNear(bowT, 0.5f, 0.002f, "Bow hit t = 0.5");
            AssertNear(bowHitNorm.X, 1f, 0.002f, "Bow hit normal = +X");

            Vector2 diagDir = Vector2.Normalize(center - diagProbe);
            bool cornerRayHit = ShieldMath.TryIntersectRayRoundedBox(
                diagProbe,
                diagDir,
                200f,
                in boxyPill,
                out Vector2 cornerHitPt,
                out float cornerDist,
                out Vector2 cornerHitNorm);
            Assert(cornerRayHit && cornerDist > 15f && cornerDist < 25f,
                $"Diagonal corner ray hits exact rounded corner arc (hit={cornerRayHit}, dist={cornerDist:F2})");
            AssertNear(ShieldMath.EvaluateRoundedBoxSdf(cornerHitPt, in boxyPill, out _, out _), 0f, 0.1f,
                "Diagonal ray hit lies strictly on rounded-box boundary");
            AssertNear(cornerHitNorm.Length(), 1f, 0.002f, "Corner hit normal is unit length");

            bool cornerMiss = ShieldMath.TryIntersectSegmentRoundedBox(
                center + new Vector2(boxyPill.HalfW + 120f, boxyPill.HalfH - 40f),
                center + new Vector2(boxyPill.HalfW - 40f, boxyPill.HalfH + 120f),
                in boxyPill,
                out _,
                out _,
                out _);
            Assert(!cornerMiss, "Segment skimming outside rounded corner cleanly misses");

            // Outward shot from inside exits boundary & passes friendly-fire rule
            Vector2 turretLaunch = center + new Vector2(400f, 120f);
            Vector2 fireDir = Vector2.Normalize(new Vector2(0.8f, 0.6f));
            bool exitHit = ShieldMath.TryIntersectRayRoundedBox(
                turretLaunch, fireDir, 2000f, in boxyPill, out Vector2 exitPt, out _, out _);
            Assert(exitHit, "Outward shot from inside finds boundary exit");
            Assert(ShieldMath.IsOutwardFriendlyShot(turretLaunch, exitPt, fireDir * 50f, in boxyPill, originInside: true, isFriendly: true),
                "Friendly outward shot passes unblocked");
            Assert(!ShieldMath.IsOutwardFriendlyShot(turretLaunch, exitPt, fireDir * 50f, in boxyPill, originInside: true, isFriendly: false),
                "Hostile outward shot is NOT bypassed");
            Assert(!ShieldMath.IsOutwardFriendlyShot(diagProbe, cornerHitPt, diagDir * 50f, in boxyPill, originInside: false, isFriendly: true),
                "Friendly inward shot from outside is blocked");

            // 5. Polar sampling (0..355 deg) lies strictly on surface with C1 unit normals
            for (int deg = 0; deg < 360; deg += 5)
            {
                ShieldMath.SampleRoundedBoxAtBearing(in boxyPill, deg, out Vector2 sp, out Vector2 sn);
                float spSdf = ShieldMath.EvaluateRoundedBoxSdf(sp, in boxyPill, out _, out _);
                Assert(Math.Abs(spSdf) < 0.15f, $"SampleRoundedBoxAtBearing({deg}) lies on surface (sdf={spSdf:F3})");
                AssertNear(sn.Length(), 1f, 0.002f, $"SampleRoundedBoxAtBearing({deg}) normal unit length");
                float sampledDeg = ShieldMath.VectorToAngleDeg(sp - boxyPill.Center);
                Assert(Math.Abs(ShieldMath.DeltaAngleDeg(sampledDeg, deg)) < 0.1f,
                    $"SampleRoundedBoxAtBearing({deg}) matches requested polar bearing (got {sampledDeg:F2})");
            }
        }

        private static void TestRimRepulsionStrictAntiCheeseMassCurveAndTeamGating()
        {
            // 1. Mass resistance factor decreases smoothly from small swarmers to Abyssal leviathans
            float mfHuman = ShieldMath.ComputeRimRepulsionMassFactor(9.5f);
            float mfCrawler = ShieldMath.ComputeRimRepulsionMassFactor(19f);
            float mfHammerhead = ShieldMath.ComputeRimRepulsionMassFactor(198f);
            float mfMoloch = ShieldMath.ComputeRimRepulsionMassFactor(988f);
            float mfEndworm = ShieldMath.ComputeRimRepulsionMassFactor(5237f);

            Assert(mfHuman >= mfCrawler && mfCrawler > mfHammerhead && mfHammerhead > mfMoloch && mfMoloch > mfEndworm,
                $"Mass resistance must decrease monotonically across tiers ({mfHuman:F2},{mfCrawler:F2},{mfHammerhead:F2},{mfMoloch:F2},{mfEndworm:F2})");
            AssertNear(mfEndworm, 0.16f, 0.005f, "Endworm hits 0.16 mass resistance floor");

            // 2. Bounce deltaV cancels inward speed, never boosts retreating targets, scales by mass & Focus 1.50x
            Vector2 outNormal = Vector2.UnitX;
            Vector2 crawlerBounce = ShieldMath.ComputeRimBounceDeltaV(
                relVelSim: new Vector2(-5f, 0f), outNormal, mass: 19f, boostMult: 1.0f, maxOutwardSpeedCap: 13.5f, out float crawlerInward);
            AssertNear(crawlerInward, 5f, 0.01f, "Charging Crawler inward speed = 5");
            Assert(crawlerBounce.X > 10f && Math.Abs(crawlerBounce.Y) < 0.01f,
                $"Charging Crawler gets crisp outward bounce (dv.X={crawlerBounce.X:F2})");

            Vector2 retreating = ShieldMath.ComputeRimBounceDeltaV(
                relVelSim: new Vector2(15f, 0f), outNormal, mass: 19f, boostMult: 1.0f, maxOutwardSpeedCap: 13.5f, out float retreatInward);
            AssertNear(retreatInward, 0f, 0.001f, "Retreating creature inward speed = 0");
            AssertNear(retreating.Length(), 0f, 0.001f, "Already-retreating creature gets zero extra acceleration");

            Vector2 hammerheadBounce = ShieldMath.ComputeRimBounceDeltaV(
                new Vector2(-5f, 0f), outNormal, mass: 198f, boostMult: 1.0f, maxOutwardSpeedCap: 13.5f, out _);
            Vector2 endwormBounce = ShieldMath.ComputeRimBounceDeltaV(
                new Vector2(-5f, 0f), outNormal, mass: 5237f, boostMult: 1.0f, maxOutwardSpeedCap: 13.5f, out _);
            Assert(crawlerBounce.X > hammerheadBounce.X && hammerheadBounce.X > endwormBounce.X && endwormBounce.X > 1.5f,
                $"Bounce strength scales cleanly with mass (crawler={crawlerBounce.X:F2}, hh={hammerheadBounce.X:F2}, worm={endwormBounce.X:F2})");

            Vector2 focusBounce = ShieldMath.ComputeRimBounceDeltaV(
                new Vector2(-3f, 0f), outNormal, mass: 198f, boostMult: 1.50f, maxOutwardSpeedCap: 13.5f, out _);
            Vector2 normalBounce = ShieldMath.ComputeRimBounceDeltaV(
                new Vector2(-3f, 0f), outNormal, mass: 198f, boostMult: 1.0f, maxOutwardSpeedCap: 13.5f, out _);
            Assert(focusBounce.X > normalBounce.X + 1.0f,
                $"Focus 1.50x knockback boost increases Hammerhead bounce ({normalBounce.X:F2} -> {focusBounce.X:F2})");

            // 3. Strict anti-cheese rim contact shield HP drain (even stationary rim-grinding drains HP!)
            float stationaryCrawlerDrain = ShieldMath.ComputeRimContactDrain(19f, 0f);
            float chargingCrawlerDrain = ShieldMath.ComputeRimContactDrain(19f, 5f);
            float hammerheadDrain = ShieldMath.ComputeRimContactDrain(198f, 6f);
            float molochDrain = ShieldMath.ComputeRimContactDrain(988f, 4f);
            float endwormDrain = ShieldMath.ComputeRimContactDrain(5237f, 5f);

            Assert(stationaryCrawlerDrain >= 25f, $"Stationary rim-grinding Crawler still drains >= 25 HP (got {stationaryCrawlerDrain:F1})");
            Assert(chargingCrawlerDrain >= 35f && chargingCrawlerDrain <= 48f, $"Charging Crawler drain ~41 HP (got {chargingCrawlerDrain:F1})");
            Assert(hammerheadDrain >= 110f && hammerheadDrain <= 145f, $"Charging Hammerhead drain ~122 HP (got {hammerheadDrain:F1})");
            Assert(molochDrain >= 200f && molochDrain <= 260f, $"Moloch drain ~230 HP (got {molochDrain:F1})");
            AssertNear(endwormDrain, 260f, 0.01f, "Endworm hits strict 260 HP per-contact cap");

            // 4. Enemy-only team gating (friendly crew/NPCs pass freely; pirates & monsters repelled; corpses skipped)
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var teamField = typeof(Character).GetField("teamID", instFlags);
            var deadField = typeof(Character).GetField("isDead", instFlags);
            Assert(teamField != null && deadField != null, "Character.teamID and Character.isDead fields must exist");

            Character MakeMockChar(CharacterTeamType team, bool isDead)
            {
                var ch = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
                teamField!.SetValue(ch, team);
                deadField!.SetValue(ch, isDead);
                return ch;
            }

            Assert(!SubmarineShieldManager.IsHostileToTeam(MakeMockChar(CharacterTeamType.Team1, false), CharacterTeamType.Team1),
                "Same-team crew must NEVER be repelled");
            Assert(!SubmarineShieldManager.IsHostileToTeam(MakeMockChar(CharacterTeamType.FriendlyNPC, false), CharacterTeamType.Team1),
                "Friendly NPC must NEVER be repelled by player sub");
            Assert(SubmarineShieldManager.IsHostileToTeam(MakeMockChar(CharacterTeamType.Team2, false), CharacterTeamType.Team1),
                "Hostile pirate human (Team2) MUST be repelled");
            Assert(SubmarineShieldManager.IsHostileToTeam(MakeMockChar(CharacterTeamType.None, false), CharacterTeamType.Team1),
                "Hostile Europa monster (None) MUST be repelled");
            Assert(!SubmarineShieldManager.IsHostileToTeam(MakeMockChar(CharacterTeamType.None, true), CharacterTeamType.Team1),
                "Dead monster corpse must NOT be repelled or drain shield HP");
        }
        private static Controller AttachMockController(Item item, bool canBePicked, bool state)
        {
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var controller = (Controller)RuntimeHelpers.GetUninitializedObject(typeof(Controller));
            typeof(ItemComponent).GetField("item", instFlags)?.SetValue(controller, item);
            typeof(ItemComponent).GetField("canBePicked", instFlags)?.SetValue(controller, canBePicked);
            typeof(Controller).GetField("state", instFlags)?.SetValue(controller, state);

            var compList = typeof(Item).GetField("components", instFlags)?.GetValue(item) as List<ItemComponent>;
            compList?.Add(controller);
            var byType = typeof(Item).GetField("componentsByType", instFlags)?.GetValue(item) as Dictionary<Type, List<ItemComponent>>;
            if (byType != null)
            {
                if (!byType.TryGetValue(typeof(Controller), out var typedList))
                {
                    typedList = new List<ItemComponent>();
                    byType[typeof(Controller)] = typedList;
                }
                typedList.Add(controller);
            }
            return controller;
        }

        private static void TestConsoleScopeCoresAndRetrofitsOnlyExcludesTurretsAndBreachSeal()
        {
            ShieldDefinitions.EnsureLoaded();

            string[] consoleManaged =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge
            };
            for (int i = 0; i < consoleManaged.Length; i++)
            {
                Assert(ShieldDefinitions.TryGet(consoleManaged[i], out var def), $"Missing def '{consoleManaged[i]}'");
                Assert(SubmarineShieldManager.IsConsoleManagedShield(def),
                    $"'{consoleManaged[i]}' MUST be managed by Bridge subshield_console");
            }

            string[] consoleExcluded =
            {
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubBreachSeal,
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit
            };
            for (int i = 0; i < consoleExcluded.Length; i++)
            {
                Assert(ShieldDefinitions.TryGet(consoleExcluded[i], out var def), $"Missing def '{consoleExcluded[i]}'");
                Assert(!SubmarineShieldManager.IsConsoleManagedShield(def),
                    $"'{consoleExcluded[i]}' MUST NOT be managed by Bridge subshield_console");
            }
            Assert(!SubmarineShieldManager.IsConsoleManagedShield(null), "null ShieldDefinition must return false");

            // Confirm GetConsoleTargetShields filters BOTH explicit linkedTo AND same-sub discovery
            var snapshot = ShieldStateStore.SnapshotTrackedForTesting();
            try
            {
                ShieldStateStore.ResetAll();
                var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
                var console = CreateTestItem(700, ShieldDefinitions.IdSubConsole, sub);

                Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "Missing core");
                Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emSmallDef), "Missing emitter small");
                Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterLarge, out var emLargeDef), "Missing emitter large");
                Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing breach seal");
                Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmallDef), "Missing retrofit small");

                var core = CreateTestItem(701, ShieldDefinitions.IdSubCore360, sub);
                var emSmall = CreateTestItem(702, ShieldDefinitions.IdSubEmitterSmall, sub);
                var emLarge = CreateTestItem(703, ShieldDefinitions.IdSubEmitterLarge, sub);
                var breach = CreateTestItem(704, ShieldDefinitions.IdSubBreachSeal, sub);
                var retSmall = CreateTestItem(705, ShieldDefinitions.IdSubRetrofitSmall, sub);

                ShieldStateStore.RegisterStateForTesting(core, new ShieldRuntimeState(core, coreDef));
                ShieldStateStore.RegisterStateForTesting(emSmall, new ShieldRuntimeState(emSmall, emSmallDef));
                ShieldStateStore.RegisterStateForTesting(emLarge, new ShieldRuntimeState(emLarge, emLargeDef));
                ShieldStateStore.RegisterStateForTesting(breach, new ShieldRuntimeState(breach, breachDef));
                ShieldStateStore.RegisterStateForTesting(retSmall, new ShieldRuntimeState(retSmall, retSmallDef));

                var autoTargets = SubmarineShieldManager.GetConsoleTargetShields(console);
                Assert(autoTargets.Count == 2 && autoTargets[0].Item.ID == 701 && autoTargets[1].Item.ID == 705,
                    $"Auto-discovery must yield only Core + Retrofit (count={autoTargets.Count})");

                // Even if a legacy sub explicitly links turrets & breach-seals to console, they stay excluded
                console.linkedTo.Add(emSmall);
                console.linkedTo.Add(emLarge);
                console.linkedTo.Add(breach);
                var filteredLinks = SubmarineShieldManager.GetConsoleTargetShields(console);
                Assert(filteredLinks.Count == 2 && filteredLinks[0].Item.ID == 701 && filteredLinks[1].Item.ID == 705,
                    "Legacy console links to turrets/breach-seals must be ignored cleanly");
            }
            finally
            {
                ShieldStateStore.RestoreSnapshotForTesting(snapshot);
            }
        }

        private static void TestPeriscopeHybridT3TapToggleHoldOverchargeAndButtonPulse()
        {
            var ts = default(SubmarineShieldManager.PeriscopeTriggerState);
            bool isEnabled = false;
            bool overcharge = false;

            // 1. Click LMB when OFF -> turns shield ON immediately (0 ms latency); holding past 0.45 s from OFF never surges
            bool changed = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 10.00, true, ref isEnabled, ref overcharge);
            Assert(changed && isEnabled && !overcharge, "Rising edge while OFF must enable shield immediately without overcharge");
            Assert(ts.TriggerHeld && ts.TriggerStartedFromOff, "State must record TriggerHeld & TriggerStartedFromOff");

            for (int i = 1; i <= 12; i++)
            {
                double t = 10.00 + i * 0.05; // up to 10.60 s (0.60 s held)
                bool cont = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!cont && isEnabled && !overcharge, "Holding from OFF must keep shield ON without triggering overcharge");
            }

            // Release (> 0.12 s without signal) -> stays ON cleanly
            bool relFromOff = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 10.75, true, ref isEnabled, ref overcharge);
            Assert(!relFromOff && isEnabled && !overcharge && !ts.TriggerHeld,
                "Releasing press that started from OFF must keep shield ON and clear TriggerHeld");

            // 2. Quick tap (< 0.45 s) when ON -> toggles shield OFF cleanly on release
            bool tapStart = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 12.00, true, ref isEnabled, ref overcharge);
            Assert(!tapStart && isEnabled && !overcharge && ts.TriggerHeld && !ts.TriggerStartedFromOff,
                "Rising edge while ON must arm tap/hold without dropping shield prematurely");
            for (int i = 1; i <= 4; i++)
            {
                double t = 12.00 + i * 0.05; // continuous hold through 12.20 s (0.20 s < 0.45 s)
                bool tapMid = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!tapMid && isEnabled && !overcharge, "Short hold (< 0.45 s) stays ON without overcharge");
            }
            bool tapRelease = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 12.35, true, ref isEnabled, ref overcharge);
            Assert(tapRelease && !isEnabled && !overcharge && !ts.TriggerHeld,
                "Releasing quick tap (< 0.45 s) while ON must toggle shield OFF");

            // 3. Hold (>= 0.45 s) when ON -> engages Overcharge Surge until release, keeping shield ON!
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 14.00, true, ref isEnabled, ref overcharge);
            SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 14.15, true, ref isEnabled, ref overcharge);
            Assert(isEnabled && !overcharge && !ts.TriggerHeld, "Re-enabled for hold-overcharge test");

            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 15.00, true, ref isEnabled, ref overcharge);
            for (int i = 1; i <= 8; i++)
            {
                double t = 15.00 + i * 0.05; // continuous hold through 15.40 s
                bool contPre = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!contPre && isEnabled && !overcharge, "Pre-threshold continuous hold must not engage Overcharge early");
            }
            bool preThreshold = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 15.44, true, ref isEnabled, ref overcharge);
            Assert(!preThreshold && isEnabled && !overcharge, "At 0.44 s (< 0.45 s), Overcharge must not engage yet");

            bool hitThreshold = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 15.46, true, ref isEnabled, ref overcharge);
            Assert(hitThreshold && isEnabled && overcharge && ts.TriggerHoldOverchargeActive,
                "Holding >= 0.45 s while ON must engage Overcharge Surge");

            // Tick release after holding Overcharge -> disengages Overcharge while keeping shield ON
            bool releaseOc = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 15.65, true, ref isEnabled, ref overcharge);
            Assert(releaseOc && isEnabled && !overcharge && !ts.TriggerHeld && !ts.TriggerHoldOverchargeActive,
                "Releasing after Overcharge Surge must drop Overcharge and keep turret shield ON");

            // 4. StepPeriscopeTriggerTick also engages Overcharge between signal frames & explicit "0" ends immediately
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 18.00, true, ref isEnabled, ref overcharge);
            for (int i = 1; i <= 8; i++)
            {
                double t = 18.00 + i * 0.05; // continuous hold through 18.40 s
                bool contTick = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!contTick && isEnabled && !overcharge, "Continuous hold up to 0.40 s stays below Overcharge threshold");
            }
            bool tickOc = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 18.48, true, ref isEnabled, ref overcharge);
            Assert(tickOc && isEnabled && overcharge, "Tick crossing 0.45 s while signal still fresh engages Overcharge");
            bool explicitZero = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, false, 18.50, true, ref isEnabled, ref overcharge);
            Assert(explicitZero && isEnabled && !overcharge && !ts.TriggerHeld,
                "Explicit '0' signal drops Overcharge immediately while keeping shield ON");

            // Explicit '0' on quick tap while ON turns shield OFF immediately
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 20.00, true, ref isEnabled, ref overcharge);
            bool explicitTapOff = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, false, 20.08, true, ref isEnabled, ref overcharge);
            Assert(explicitTapOff && !isEnabled && !overcharge && !ts.TriggerHeld,
                "Explicit '0' after short press while ON turns shield OFF immediately");

            // 5. Vanilla single-frame button pulse toggles cleanly ON -> OFF
            bool btnOn = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 22.00, true, ref isEnabled, ref overcharge);
            Assert(btnOn && isEnabled, "Single button pulse while OFF turns shield ON");
            SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 22.15, true, ref isEnabled, ref overcharge);
            Assert(isEnabled && !ts.TriggerHeld, "Single button pulse release timeout preserves ON");

            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 24.00, true, ref isEnabled, ref overcharge);
            bool btnOff = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 24.15, true, ref isEnabled, ref overcharge);
            Assert(btnOff && !isEnabled && !ts.TriggerHeld, "Second single button pulse turns shield OFF");

            // 6. supportsOvercharge=false never enables Overcharge even when held >= 0.45 s
            isEnabled = true;
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 26.00, false, ref isEnabled, ref overcharge);
            for (int i = 1; i <= 12; i++)
            {
                double t = 26.00 + i * 0.05; // continuous hold through 26.60 s (0.60 s held)
                bool noOc = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, false, ref isEnabled, ref overcharge);
                Assert(!noOc && !overcharge, "supportsOvercharge=false must never engage Overcharge");
            }
        }

        private static void TestBreachSealLocalSwitchMountedGatingAndControllerSync()
        {
            // 1. Pure mounted-gating predicate for subshield_breachseal <Controller>
            Assert(SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: true, isMounted: true),
                "Mounted subshield_breachseal must allow 1-click local Controller pick");
            Assert(!SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: true, isMounted: false),
                "Detached/loose subshield_breachseal must disable Controller pick so [E] picks up the item");
            Assert(!SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: false, isMounted: true),
                "Non-breach-seal item must return false");
            Assert(!SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: false, isMounted: false),
                "Non-breach-seal unmounted item must return false");

            // 2. SyncBreachSealController mirrors mounted CanBePicked & enabled State on subshield_breachseal only
            var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
            var breachItem = CreateTestItem(801, ShieldDefinitions.IdSubBreachSeal, sub);
            AttachMockHoldable(breachItem, attachable: true, attached: true);
            var breachCtrl = AttachMockController(breachItem, canBePicked: false, state: false);

            SubmarineShieldManager.SyncBreachSealController(breachItem, mounted: true, enabled: false, syncNetworkEvent: false);
            Assert(breachCtrl.CanBePicked && !breachCtrl.State,
                "Mounted OFF breach seal must set CanBePicked=true and State=false");

            SubmarineShieldManager.SyncBreachSealController(breachItem, mounted: true, enabled: true, syncNetworkEvent: false);
            Assert(breachCtrl.CanBePicked && breachCtrl.State,
                "Mounted ON breach seal must sync State=true (e.g. Water Detector / set_state circuit sync)");

            SubmarineShieldManager.SyncBreachSealController(breachItem, mounted: false, enabled: false, syncNetworkEvent: false);
            Assert(!breachCtrl.CanBePicked && !breachCtrl.State,
                "Detached breach seal must set CanBePicked=false so loose item pickup works cleanly");

            // 3. Non-breach-seal item with a Controller is never mutated by SyncBreachSealController
            var otherItem = CreateTestItem(802, ShieldDefinitions.IdSubCore360, sub);
            var otherCtrl = AttachMockController(otherItem, canBePicked: true, state: true);
            SubmarineShieldManager.SyncBreachSealController(otherItem, mounted: false, enabled: false, syncNetworkEvent: false);
            Assert(otherCtrl.CanBePicked && otherCtrl.State,
                "SyncBreachSealController must leave non-breach-seal items completely untouched");
        }

        private static void TestBreachSealCappingRoomScopingSpilloverAndTrafficLightVisuals()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef),
                "Missing subshield_breachseal definition");

            // 1. Approved balance defaults & GlobalRules
            var rules = ShieldDefinitions.GlobalRules;
            AssertNear(rules.BreachSealRadiusPx, 300f, 0.01f, "GlobalRules.BreachSealRadiusPx = 300");
            AssertNear(rules.BreachSealFloodReduction, 0.75f, 0.001f, "GlobalRules.BreachSealFloodReduction = 0.75");
            Assert(rules.BreachSealMaxSealedBreaches == 2, "GlobalRules.BreachSealMaxSealedBreaches = 2");
            Assert(rules.BreachSealSameRoomOnly, "GlobalRules.BreachSealSameRoomOnly = true");

            AssertNear(breachDef.RadiusPx, 300f, 0.01f, "subshield_breachseal RadiusPx = 300");
            AssertNear(breachDef.FloodReduction, 0.75f, 0.001f, "subshield_breachseal FloodReduction = 0.75");
            Assert(breachDef.MaxSealedBreaches == 2, "subshield_breachseal MaxSealedBreaches = 2");
            Assert(breachDef.SameRoomOnly, "subshield_breachseal SameRoomOnly = true");

            // 2. Severity-first priority (Size * Open^2), cap=2 enforcement, same-room scoping & radius cutoff
            int[] allowedHullsRoomA = { 10, 11 }; // Hull 10 + linked/doorless Hull 11; Hull 20 is adjacent walled room
            var singleSeal = new[]
            {
                new ShieldMath.BreachSealCandidate(
                    sealIndex: 0,
                    itemId: 500,
                    submarineKey: 1,
                    subLocalPos: new Vector2(0f, 0f),
                    radiusPx: 300f,
                    maxSealedBreaches: 2,
                    sameRoomOnly: true,
                    allowedHullsStart: 0,
                    allowedHullsCount: 2)
            };

            var gapsSingle = new List<ShieldMath.BreachGapCandidate>
            {
                // Gap 0: pinhole leak in same room (Size=96, Open=0.35 -> sev=11.76) — nearest, should lose to worse leaks!
                new ShieldMath.BreachGapCandidate(0, 1, 10, new Vector2(40f, 0f), new Rectangle(40, 0, 96, 16), 96f, 0.35f),
                // Gap 1: major blowout in same room (Size=96, Open=1.0 -> sev=96.0) — MUST be sealed #1
                new ShieldMath.BreachGapCandidate(1, 1, 10, new Vector2(180f, 0f), new Rectangle(180, 0, 96, 16), 96f, 1.0f),
                // Gap 2: medium blowout in linked hull 11 (Size=96, Open=0.75 -> sev=54.0) — MUST be sealed #2
                new ShieldMath.BreachGapCandidate(2, 1, 11, new Vector2(220f, 0f), new Rectangle(220, 0, 96, 16), 96f, 0.75f),
                // Gap 3: huge blowout in adjacent closed room Hull 20 (only 80 px away!) — MUST be rejected by sameRoomOnly
                new ShieldMath.BreachGapCandidate(3, 1, 20, new Vector2(80f, 0f), new Rectangle(80, 0, 96, 16), 120f, 1.0f),
                // Gap 4: huge blowout in same room but outside 300 px radius (310 px) — MUST be rejected by radius
                new ShieldMath.BreachGapCandidate(4, 1, 10, new Vector2(310f, 0f), new Rectangle(310, 0, 96, 16), 120f, 1.0f),
            };

            Span<int> countsSingle = stackalloc int[1];
            var assignments = new List<(int GapIndex, int SealIndex)>(8);
            ShieldMath.AssignBreachSealGaps(gapsSingle, singleSeal, allowedHullsRoomA, countsSingle, assignments);

            Assert(countsSingle[0] == 2 && assignments.Count == 2,
                $"Single seal must cap at 2 breaches, got count={countsSingle[0]}, assignments={assignments.Count}");
            Assert(assignments[0].GapIndex == 1 && assignments[1].GapIndex == 2,
                $"Severity-first must seal worst eligible breaches (1 then 2), got ({assignments[0].GapIndex}, {assignments[1].GapIndex})");

            // 3. Deterministic sub-local Rect tie-breaking when severities are identical (scrambled input order -> identical result)
            var tieOrderA = new List<ShieldMath.BreachGapCandidate>
            {
                new ShieldMath.BreachGapCandidate(0, 1, 10, new Vector2(200f, 0f), new Rectangle(200, 100, 96, 16), 96f, 0.75f),
                new ShieldMath.BreachGapCandidate(1, 1, 10, new Vector2(50f, 0f),  new Rectangle(50, 100, 96, 16),  96f, 0.75f),
                new ShieldMath.BreachGapCandidate(2, 1, 10, new Vector2(120f, 0f), new Rectangle(120, 100, 96, 16), 96f, 0.75f),
            };
            var tieOrderB = new List<ShieldMath.BreachGapCandidate>
            {
                new ShieldMath.BreachGapCandidate(9, 1, 10, new Vector2(120f, 0f), new Rectangle(120, 100, 96, 16), 96f, 0.75f),
                new ShieldMath.BreachGapCandidate(8, 1, 10, new Vector2(200f, 0f), new Rectangle(200, 100, 96, 16), 96f, 0.75f),
                new ShieldMath.BreachGapCandidate(7, 1, 10, new Vector2(50f, 0f),  new Rectangle(50, 100, 96, 16),  96f, 0.75f),
            };
            var tieAssignA = new List<(int GapIndex, int SealIndex)>(4);
            var tieAssignB = new List<(int GapIndex, int SealIndex)>(4);
            ShieldMath.AssignBreachSealGaps(tieOrderA, singleSeal, allowedHullsRoomA, countsSingle, tieAssignA);
            ShieldMath.AssignBreachSealGaps(tieOrderB, singleSeal, allowedHullsRoomA, countsSingle, tieAssignB);
            Assert(tieAssignA.Count == 2 && tieAssignB.Count == 2, "Tie-break must seal exactly 2");
            Assert(tieAssignA[0].GapIndex == 1 && tieAssignA[1].GapIndex == 2, "OrderA picks Rect.X=50 then 120");
            Assert(tieAssignB[0].GapIndex == 7 && tieAssignB[1].GapIndex == 9, "OrderB picks identical Rect.X=50 then 120 regardless of GapIndex/order");

            // 4. Multi-projector spillover (2 overlapping seals in same room with 5 gaps -> 2 + 2 = 4 sealed, smallest left unsealed)
            int[] allowedTwoSeals = { 10, 10 };
            var twoSeals = new[]
            {
                new ShieldMath.BreachSealCandidate(0, itemId: 601, submarineKey: 1, new Vector2(0f, 0f),   300f, 2, true, 0, 1),
                new ShieldMath.BreachSealCandidate(1, itemId: 602, submarineKey: 1, new Vector2(120f, 0f), 300f, 2, true, 1, 1),
            };
            var fiveGaps = new List<ShieldMath.BreachGapCandidate>
            {
                // All 5 closer to Seal 0 (x=0..40), so Seal 0 takes top 2 and gaps #3 & #4 MUST spill over to Seal 1!
                new ShieldMath.BreachGapCandidate(0, 1, 10, new Vector2(10f, 0f), new Rectangle(10, 0, 96, 16), 96f, 1.00f),
                new ShieldMath.BreachGapCandidate(1, 1, 10, new Vector2(20f, 0f), new Rectangle(20, 0, 96, 16), 96f, 0.90f),
                new ShieldMath.BreachGapCandidate(2, 1, 10, new Vector2(30f, 0f), new Rectangle(30, 0, 96, 16), 96f, 0.80f),
                new ShieldMath.BreachGapCandidate(3, 1, 10, new Vector2(40f, 0f), new Rectangle(40, 0, 96, 16), 96f, 0.70f),
                new ShieldMath.BreachGapCandidate(4, 1, 10, new Vector2(50f, 0f), new Rectangle(50, 0, 96, 16), 96f, 0.30f),
            };
            Span<int> countsTwo = stackalloc int[2];
            ShieldMath.AssignBreachSealGaps(fiveGaps, twoSeals, allowedTwoSeals, countsTwo, assignments);
            Assert(countsTwo[0] == 2 && countsTwo[1] == 2 && assignments.Count == 4,
                $"Two overlapping seals must split 2+2=4 via spillover, got ({countsTwo[0]}, {countsTwo[1]}), total={assignments.Count}");
            Assert(assignments[0] == (0, 0) && assignments[1] == (1, 0) && assignments[2] == (2, 1) && assignments[3] == (3, 1),
                "Seal 0 must take top 2 breaches (0,1), Seal 1 must absorb spillover (2,3), and smallest (4) stays unsealed");

            // 5. Option A Traffic-Light visual state-color resolver (all 9 states)
            var vDetached = ShieldMath.ResolveBreachSealLightVisual(false, false, false, false, false, 1f, 0, 2);
            Assert(vDetached.Kind == ShieldMath.BreachSealVisualKind.DetachedOff && !vDetached.LightOn && !vDetached.DrawBezelRing,
                "Detached Breach-Seal must be unlit smoked glass (LightOn=false, no ring)");

            var vOff = ShieldMath.ResolveBreachSealLightVisual(true, false, true, false, false, 1f, 0, 2);
            Assert(vOff.Kind == ShieldMath.BreachSealVisualKind.MountedOff && vOff.LightOn &&
                   vOff.LightColor == new Color(215, 42, 54, 195) && vOff.RangePx == 55f && vOff.PulseFrequency == 0f && !vOff.DrawBezelRing,
                "Mounted OFF Breach-Seal must show steady dim Crimson Red pilot light (#D72A36, range 55, no pulse/ring)");

            var vStandby = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 1f, 0, 2);
            Assert(vStandby.Kind == ShieldMath.BreachSealVisualKind.ArmedStandby && vStandby.LightOn &&
                   vStandby.LightColor == new Color(40, 255, 145, 250) && vStandby.RangePx == 175f &&
                   vStandby.DrawBezelRing && !vStandby.BezelRingPulse,
                "ON Armed Standby must show vivid Emerald Green (#28FF91, range 175) + steady bezel ring");

            var vSealing = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 0.85f, 1, 2);
            Assert(vSealing.Kind == ShieldMath.BreachSealVisualKind.Sealing && vSealing.LightOn &&
                   vSealing.LightColor == new Color(96, 255, 232, 255) && vSealing.RangePx == 220f &&
                   vSealing.PulseFrequency >= 3.0f && vSealing.DrawBezelRing && vSealing.BezelRingPulse,
                "ON Sealing (1/2) must show blazing Electric Cyan-Emerald (#60FFE8, range 220) + pulsing bezel ring");

            var vSealingCap = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 0.85f, 2, 2);
            Assert(vSealingCap.Kind == ShieldMath.BreachSealVisualKind.SealingAtCap && vSealingCap.LightOn &&
                   vSealingCap.RangePx > vSealing.RangePx && vSealingCap.PulseFrequency > vSealing.PulseFrequency &&
                   vSealingCap.BezelRingAlpha > vSealing.BezelRingAlpha,
                "ON Sealing at Cap (2/2) must be brighter/faster than 1/2 sealing");

            var vLowV = ShieldMath.ResolveBreachSealLightVisual(true, true, false, false, false, 1f, 0, 2);
            Assert(vLowV.Kind == ShieldMath.BreachSealVisualKind.LowVoltage && vLowV.LightOn &&
                   vLowV.LightColor == new Color(255, 158, 44, 240) && vLowV.RangePx == 145f && vLowV.DrawBezelRing,
                "ON Low Voltage must show pulsing Warning Amber (#FF9E2C, range 145)");

            var vLowHp = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 0.25f, 1, 2);
            Assert(vLowHp.Kind == ShieldMath.BreachSealVisualKind.LowHp && vLowHp.LightOn &&
                   vLowHp.LightColor == new Color(255, 158, 44, 240) && vLowHp.RangePx == 145f && vLowHp.DrawBezelRing,
                "ON Low HP (<40%) must show pulsing Warning Amber (#FF9E2C, range 145)");

            var vCollapsed = ShieldMath.ResolveBreachSealLightVisual(true, true, true, true, false, 0f, 0, 2);
            Assert(vCollapsed.Kind == ShieldMath.BreachSealVisualKind.Collapsed && vCollapsed.LightOn &&
                   vCollapsed.LightColor == new Color(255, 46, 67, 255) && vCollapsed.PulseFrequency >= 6.0f &&
                   vCollapsed.RangePx > vOff.RangePx,
                "ON Collapsed must fast-strobe Crimson Red (#FF2E43, >=6 Hz, wider range than dim OFF)");

            var vEmp = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, true, 0.5f, 0, 2);
            Assert(vEmp.Kind == ShieldMath.BreachSealVisualKind.EmpDisrupted && vEmp.LightOn &&
                   vEmp.LightColor == new Color(200, 100, 255, 255) && vEmp.PulseFrequency >= 5.5f,
                "ON EMP Disrupted must fast-strobe Electric Violet (#C864FF, >=5.5 Hz)");

#if CLIENT
            // 6. Client HUD status formatting shows Sealing (N/M)
            var hudState = new ShieldRuntimeState(null!, breachDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = breachDef.MaxHp,
                ActiveSealedBreachCount = 1
            };
            string statusOne = Client.ShieldInterfaceHud.FormatStatusLine(hudState, ShieldStatusKind.Sealing, out _);
            Assert(statusOne.Contains("(1/2)", StringComparison.Ordinal), $"Expected Sealing (1/2), got '{statusOne}'");
            hudState.ActiveSealedBreachCount = 2;
            string statusTwo = Client.ShieldInterfaceHud.FormatStatusLine(hudState, ShieldStatusKind.Sealing, out _);
            Assert(statusTwo.Contains("(2/2)", StringComparison.Ordinal), $"Expected Sealing (2/2), got '{statusTwo}'");
#endif
        }

        private static void TestPersonalProstheticAmbidextrousAndCompactArc()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisProsthetic, out var prostDef),
                "Missing aegis_prosthetic_arm definition");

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
            Assert(prostDef.ImmobilizeWhileProjecting, "aegis_prosthetic_arm must immobilize wearer while projecting");
            Assert(prostDef.ProtectAlliesInArc, "aegis_prosthetic_arm must shelter allies behind its Heavy Bulwark arc");

            // Heavy Bulwark combat & economy stats
            AssertNear(prostDef.MaxHp, 260f, 0.01f, "aegis_prosthetic_arm Heavy Bulwark MaxHp == 260");
            AssertNear(prostDef.ArcWidthDegrees, 170f, 0.01f, "aegis_prosthetic_arm Heavy Bulwark arc width == 170 deg");
            AssertNear(prostDef.RadiusPx, 145f, 0.01f, "aegis_prosthetic_arm Heavy Bulwark radius == 145 px");
            AssertNear(prostDef.RechargeRate, 22f, 0.01f, "aegis_prosthetic_arm recharge rate == 22 HP/s");
            AssertNear(prostDef.RechargeDelay, 5.0f, 0.01f, "aegis_prosthetic_arm recharge delay == 5.0s");
            AssertNear(prostDef.CollapseLockout, 8.5f, 0.01f, "aegis_prosthetic_arm collapse lockout == 8.5s");
            AssertNear(prostDef.EmpLockoutDuration, 8.0f, 0.01f, "aegis_prosthetic_arm EMP lockout == 8.0s");
            AssertNear(prostDef.IdleBatteryDrainPerSec, 1.10f, 1e-4f, "aegis_prosthetic_arm idle drain == 1.10/s");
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

            AssertNear(defaultRadius, 145f, 1e-4f, "ProstheticDefaultRadiusPx == 145");
            AssertNear(outerR, 145f, 1e-4f, "Effective prosthetic radius == 145");
            Assert(backOff > 0f && backOff < outerR * 0.35f,
                $"Prosthetic arc back-offset ({backOff}) must sit slightly behind character torso");
            Assert(innerRatio > 0.5f && innerRatio < 0.95f && featherRatio > 0.02f && featherRatio < 0.25f,
                $"Prosthetic ratios must stay in sane bounds (inner={innerRatio}, feather={featherRatio})");

            float chordPx = 2f * outerR * MathF.Sin(halfArcRad);
            float aegisCoreHeightPx = 2f * (ShieldMath.AegisStraightBarrierSpriteHeightPx * 0.5f * 0.5f - 4f);
            Assert(chordPx >= 260f && chordPx <= 310f && chordPx > aegisCoreHeightPx * 2.0f,
                $"Heavy Bulwark chord ({chordPx:F1} px) must span ~288.9 px (>2x Aegis-IV core {aegisCoreHeightPx:F1} px)");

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
            AssertNear(Vector2.Distance(diagPt, arcCenter), outerR, 1e-3f, "Projected 40 deg hit sits on 145 px outer crest");
            Assert(diagPt.X > charPos.X, "Projected 40 deg hit sits ahead of torso");

            Vector2 clampedPt = ShieldMath.ProjectPointOntoProstheticArc(charPos, aimDir, ShieldMath.AngleDegToVector(120f), prostDef.ArcWidthDegrees, outerR);
            Vector2 expectedTip = arcCenter + ShieldMath.AngleDegToVector(85f) * outerR;
            AssertNear(clampedPt.X, expectedTip.X, 1e-3f, "Out-of-arc hit clamps X cleanly to +85 deg tip");
            AssertNear(clampedPt.Y, expectedTip.Y, 1e-3f, "Out-of-arc hit clamps Y cleanly to +85 deg tip");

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
            const float radiusPx = ShieldMath.ProstheticDefaultRadiusPx; // 145 px
            const float arcWidthDeg = 170f;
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
            AssertNear(Vector2.Distance(frontHit, arcCenter), radiusPx, 0.25f, "Frontal hit lands on 145 px arc crest");
            AssertNear(frontAng, 0f, 0.5f, "Frontal hit angle == 0 deg");

            Assert(ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(20f, 300f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out _,
                    out _),
                "Steep overhead threat inside 170 deg arc must be blocked for bearer");

            Assert(!ShieldMath.TryTestBulwarkArcBlock(
                    arcCenter, radiusPx, aimDir, facingDeg, arcWidthDeg, bearerPos,
                    isBearerTarget: true,
                    attackOrigin: bearerPos + new Vector2(-300f, 0f),
                    targetPos: bearerPos,
                    limbHitPos: bearerPos,
                    out _,
                    out _),
                "Rear threat at 180 deg must bypass 170 deg bulwark");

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
                    launchPos: bearerPos + new Vector2(-50f, 175f),
                    hitPos: arcCenter + ShieldMath.AngleDegToVector(75f) * radiusPx,
                    velocity: new Vector2(100f, -35f),
                    arcCenter, aimDir, radiusPx, isFriendlyTeam: true),
                "Friendly shot from behind shoulder firing forward must pass through");

            Assert(!ShieldMath.IsOutwardFriendlyBulwarkShot(
                    launchPos: bearerPos + new Vector2(-50f, 175f),
                    hitPos: arcCenter + ShieldMath.AngleDegToVector(75f) * radiusPx,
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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisProsthetic, out var prostDef), "Missing aegis_prosthetic_arm");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisDirectional, out var aegisDef), "Missing aegis_directional_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");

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

            // 3. Stateless immobilize-while-projecting gate (zero sticky lockouts on release/break/power/EMP/disable)
            var prostState = new ShieldRuntimeState(null!, prostDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = prostDef.MaxHp,
                EmpLockoutTimer = 0f
            };
            Assert(PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: true),
                "Operational prosthetic bulwark must immobilize while aiming (RMB held)");
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: false),
                "Prosthetic bulwark must immediately unlock movement when RMB is released");

            prostState.CurrentHp = 0f;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: true),
                "Broken prosthetic bulwark (0 HP) must immediately unlock movement");
            prostState.CurrentHp = prostDef.MaxHp;

            prostState.HasPower = false;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: true),
                "Unpowered prosthetic bulwark must immediately unlock movement");
            prostState.HasPower = true;

            prostState.IsEnabled = false;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: true),
                "Toggled-OFF prosthetic bulwark must allow full mobile gunplay while aiming");
            prostState.IsEnabled = true;

            prostState.EmpLockoutTimer = 4.0f;
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(prostState, isAiming: true),
                "EMP-disrupted prosthetic bulwark must immediately unlock movement");
            prostState.EmpLockoutTimer = 0f;

            var aegisState = new ShieldRuntimeState(null!, aegisDef) { IsEnabled = true, HasPower = true, CurrentHp = aegisDef.MaxHp };
            Assert(!PersonalShieldManager.ShouldImmobilizeForState(aegisState, isAiming: true),
                "Handheld Aegis-IV Buckler must NOT immobilize wearer while aiming");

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
            AssertNear(std.BatteryCost, ProstheticWeaponManager.BladeBatteryCostStd, 1e-4f, "Standard blade battery drain (2.5%)");
            AssertNear(std.BurnDamage, 24f, 1e-4f, "Standard blade burn bonus");
            AssertNear(std.LacerationDamage, 12f, 1e-4f, "Standard blade laceration bonus");
            AssertNear(std.EmpDamage, 16f, 1e-4f, "Standard blade shield-disruption EMP");
            AssertNear(std.Penetration, 0.35f, 1e-4f, "Standard blade penetration");
            AssertNear(std.ItemDamageBonus, 28f, 1e-4f, "Standard blade alien-device cut bonus");

            // 3. Fulgurium powered strike (+25% damage, higher penetration/EMP, lower fuel rod drain: 2.5 * 0.78 = 1.95)
            var fulg = ProstheticWeaponManager.ComputeBladeStrikeParams(hasPower: true, isFulgurium: true, meleeSkillMult: 1.0f, qualityMult: 1.0f);
            Assert(fulg.IsPowered, "Powered Fulgurium blade must report IsPowered == true");
            AssertNear(fulg.BatteryCost, ProstheticWeaponManager.BladeBatteryCostFulgurium, 1e-4f, "Fulgurium blade fuel rod drain (1.95)");
            Assert(fulg.BatteryCost < std.BatteryCost, "Fulgurium must draw less fuel rod condition per strike");
            AssertNear(fulg.BurnDamage, 30f, 1e-4f, "Fulgurium blade burn (+25%)");
            AssertNear(fulg.LacerationDamage, 15f, 1e-4f, "Fulgurium blade lacerations (+25%)");
            AssertNear(fulg.EmpDamage, 22f, 1e-4f, "Fulgurium blade shield-disruption EMP");
            AssertNear(fulg.Penetration, 0.50f, 1e-4f, "Fulgurium blade penetration");
            AssertNear(fulg.ItemDamageBonus, 35f, 1e-4f, "Fulgurium blade alien-device cut bonus");

            // 4. Skill/quality scaling & NaN clamp safety + zero-snap battery drain
            var scaled = ProstheticWeaponManager.ComputeBladeStrikeParams(true, false, meleeSkillMult: 1.5f, qualityMult: 1.2f);
            AssertNear(scaled.BurnDamage, 24f * 1.5f * 1.2f, 1e-3f, "Scaled blade burn");
            var nanSafe = ProstheticWeaponManager.ComputeBladeStrikeParams(true, false, meleeSkillMult: float.NaN, qualityMult: float.PositiveInfinity);
            Assert(float.IsFinite(nanSafe.BurnDamage) && nanSafe.BurnDamage > 0f, "Non-finite multipliers must clamp safely");
            AssertNear(PersonalShieldManager.ComputePostDrainBatteryCondition(2.505f, std.BatteryCost), 0f, 1e-4f,
                "Residual <= 0.01 battery condition snaps cleanly to 0");
        }

        private static void TestProstheticWeaponArcOverloadAndAlienMachinePredicates()
        {
            // 1. Alien/Machine runtime predicates (matches Fractal/Portal Guardians, Repair Bots, Defensebot, Swarmfeeder, Jove)
            Assert(ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: true, empVulnerability: 0f, group: "human"),
                "IsMachine=true (Defensebot/Guardian) must trigger overload");
            Assert(ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: 0f, group: "ancientalien"),
                "Group=ancientalien (Swarmfeeder/Cyborgworm/Jove) must trigger overload");
            Assert(ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: 0.5f, group: "custom"),
                "EmpVulnerability > 0 must trigger overload");
            Assert(!ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: 0f, group: "crawler"),
                "Organic non-alien creature must NOT trigger overload");
            Assert(!ProstheticWeaponManager.IsAlienOrMachineTarget(isMachine: false, empVulnerability: float.NaN, group: "human"),
                "Organic human with NaN EMP vulnerability must NOT trigger overload");

            // 2. Baseline vs Alien/Machine Overload damage numbers (std & Fulgurium)
            var baseOrg = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: false, isFulgurium: false, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(baseOrg.BatteryCost, 5.5f, 1e-4f, "Standard Arc battery cost");
            AssertNear(baseOrg.OverloadMultiplier, 1.0f, 1e-4f, "Baseline overload multiplier == 1.0");
            AssertNear(baseOrg.ElectricShock, 14f, 1e-4f, "Baseline electricshock");
            AssertNear(baseOrg.Burn, 14f, 1e-4f, "Baseline burn");
            AssertNear(baseOrg.InternalDamage, 0f, 1e-4f, "Baseline internaldamage == 0");
            AssertNear(baseOrg.Emp, 15f, 1e-4f, "Baseline EMP");
            AssertNear(baseOrg.DeviceDamage, 65f, 1e-4f, "Primary alien device damage");

            var alienStd = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: true, isFulgurium: false, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(alienStd.OverloadMultiplier, 2.35f, 1e-4f, "Alien/machine std overload == 2.35x");
            AssertNear(alienStd.ElectricShock, 14f * 2.35f, 1e-3f, "Alien/machine std electricshock");
            AssertNear(alienStd.Burn, 14f * 2.35f, 1e-3f, "Alien/machine std burn");
            AssertNear(alienStd.InternalDamage, 22f, 1e-4f, "Alien/machine std internaldamage bypasses guardian burn resist");
            AssertNear(alienStd.Emp, 45f, 1e-4f, "Alien/machine std flat EMP spike");

            var alienFulg = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: true, isFulgurium: true, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: false);
            AssertNear(alienFulg.BatteryCost, ProstheticWeaponManager.ArcBatteryCostFulgurium, 1e-4f, "Fulgurium Arc fuel rod drain (5.5 * 0.78 = 4.29)");
            AssertNear(alienFulg.OverloadMultiplier, 2.50f, 1e-4f, "Alien/machine Fulgurium overload == 2.50x");
            AssertNear(alienFulg.InternalDamage, 28f, 1e-4f, "Alien/machine Fulgurium internaldamage");
            AssertNear(alienFulg.Emp, 55f, 1e-4f, "Alien/machine Fulgurium flat EMP spike");
            AssertNear(alienFulg.DeviceDamage, 45f * 1.25f, 1e-3f, "Chain Fulgurium alien device damage");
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

            // Verify ShieldEventHub.OnCyberWeaponVfx dispatch & unsubscribe safety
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

            // Real Barotrauma INetSerializableStruct wire round-trip for both blade slash & Thorium dark-core arc bolt variants
            try
            {
                static T RoundTrip<T>(T value) where T : struct, INetSerializableStruct
                {
                    var writeMsg = new WriteOnlyMessage();
                    value.Write(writeMsg);
                    var readMsg = new ReadOnlyMessage(writeMsg.Buffer, isCompressed: false, 0, writeMsg.LengthBytes, sender: null);
                    return INetSerializableStruct.Read<T>(readMsg);
                }

                var slashOut = RoundTrip(new AegisCyberArcPacket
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

                var arcOut = RoundTrip(new AegisCyberArcPacket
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
                AegisNetPacketCache.PurgePluginTypesFromNetCache();
            }
        }

        private static void TestProstheticWeaponDualProstheticPairingAllowsBulwarkPlusWeaponArm()
        {
            ShieldDefinitions.EnsureLoaded();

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
            AssertNear(ur.BladePenetration, 0.35f, 1e-4f, "Uranium BladePenetration");
            AssertNear(ur.BladeItemBonus, 28f, 1e-4f, "Uranium BladeItemBonus");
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
            AssertNear(th.BladePenetration, 0.40f, 1e-4f, "Thorium BladePenetration");
            AssertNear(th.BladeItemBonus, 30f, 1e-4f, "Thorium BladeItemBonus");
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
            AssertNear(fu.BladePenetration, 0.50f, 1e-4f, "Fulgurium BladePenetration");
            AssertNear(fu.BladeItemBonus, 35f, 1e-4f, "Fulgurium BladeItemBonus");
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
            AssertNear(vo.BladePenetration, 0.60f, 1e-4f, "Volatile BladePenetration");
            AssertNear(vo.BladeItemBonus, 42f, 1e-4f, "Volatile BladeItemBonus");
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
            AssertNear(thBlade.BatteryCost, 2.5f * 0.85f, 1e-4f, "Thorium blade drain == 2.125");
            AssertNear(thBlade.BurnDamage, 24f * 1.12f, 1e-3f, "Thorium blade burn == 1.12x");
            AssertNear(thBlade.EmpDamage, 18f, 1e-4f, "Thorium blade EMP");
            AssertNear(thBlade.Penetration, 0.40f, 1e-4f, "Thorium blade penetration");

            var voBlade = ProstheticWeaponManager.ComputeBladeStrikeParams(vo);
            AssertNear(voBlade.BatteryCost, 2.5f * 0.72f, 1e-4f, "Volatile blade drain == 1.80");
            AssertNear(voBlade.BurnDamage, 24f * 1.38f, 1e-3f, "Volatile blade burn == 1.38x");
            AssertNear(voBlade.EmpDamage, 28f, 1e-4f, "Volatile blade EMP");
            AssertNear(voBlade.Penetration, 0.60f, 1e-4f, "Volatile blade penetration");
            AssertNear(voBlade.ItemDamageBonus, 42f, 1e-4f, "Volatile blade item bonus");

            var voArc = ProstheticWeaponManager.ComputeArcDamageParams(isAlienOrMachine: true, vo, hopMultiplier: 1.0f, rangedScaleMult: 1.0f, isPrimary: true);
            AssertNear(voArc.BatteryCost, 5.5f * 0.72f, 1e-4f, "Volatile arc drain == 3.96");
            AssertNear(voArc.OverloadMultiplier, 2.65f, 1e-4f, "Volatile arc overload == 2.65x");
            AssertNear(voArc.InternalDamage, 34f, 1e-4f, "Volatile arc internal damage");
            AssertNear(voArc.Emp, 65f, 1e-4f, "Volatile arc EMP spike");
            AssertNear(voArc.DeviceDamage, 65f * 1.38f, 1e-3f, "Volatile primary alien device damage");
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
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert(prefix != null, "RangedWeaponFindProjectilePrefix handler must exist");
            Assert(Patches.HarmonyTargetResolver.ValidatePatchParameters(findProj, prefix!, out string bindErr),
                $"RangedWeaponFindProjectilePrefix must bind cleanly: {bindErr}");

            // Verify runtime prefix logic suppresses aegis_arc_emitter (returns false, __result = null) and passes normal guns through
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var arcItem = CreateTestItem(940, ShieldDefinitions.IdAegisArcEmitter);
            var arcRw = (RangedWeapon)RuntimeHelpers.GetUninitializedObject(typeof(RangedWeapon));
            typeof(ItemComponent).GetField("item", instFlags)!.SetValue(arcRw, arcItem);

            var dummyProj = (Projectile)RuntimeHelpers.GetUninitializedObject(typeof(Projectile));
            object?[] arcArgs = { arcRw, dummyProj };
            bool arcContinue = (bool)prefix!.Invoke(null, arcArgs)!;
            Assert(!arcContinue && arcArgs[1] == null,
                "RangedWeaponFindProjectilePrefix must return false and null __result for aegis_arc_emitter");

            var smgItem = CreateTestItem(941, "smg");
            var smgRw = (RangedWeapon)RuntimeHelpers.GetUninitializedObject(typeof(RangedWeapon));
            typeof(ItemComponent).GetField("item", instFlags)!.SetValue(smgRw, smgItem);

            object?[] smgArgs = { smgRw, dummyProj };
            bool smgContinue = (bool)prefix.Invoke(null, smgArgs)!;
            Assert(smgContinue && ReferenceEquals(smgArgs[1], dummyProj),
                "RangedWeaponFindProjectilePrefix must pass non-arc weapons through untouched");
        }

        private static void TestBladeInstabilityAndAgitationMath()
        {
            ShieldDefinitions.EnsureLoaded();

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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisCombatDivingSuit, out var combatDef), "Missing aegis_combat_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisAbyssDivingSuit, out var abyssDef), "Missing aegis_abyss_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Missing vanguard_phase_harness");

            Assert(combatDef.UnderwaterSealed, "Combat Diving Suit must be UnderwaterSealed");
            Assert(abyssDef.UnderwaterSealed, "Abyssal Diving Suit must be UnderwaterSealed");
            Assert(!heliosDef.UnderwaterSealed, "Helios-360 must NOT be UnderwaterSealed");
            Assert(!vanguardDef.UnderwaterSealed, "Vanguard Harness must NOT be UnderwaterSealed");

            // 1. Underwater idle drain: diving suits stay at 1.0x underwater while unsealed shields pay 1.25x
            var combatState = new ShieldRuntimeState(null!, combatDef) { IsEnabled = true, HasPower = true, IsUnderwater = false };
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(combatState), 0.95f, 1e-4f, "Combat suit dry drain == 0.95/s");
            combatState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(combatState), 0.95f, 1e-4f, "Combat suit underwater drain stays 0.95/s (no 1.25x penalty)");

            var abyssState = new ShieldRuntimeState(null!, abyssDef) { IsEnabled = true, HasPower = true, IsUnderwater = false };
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(abyssState), 1.25f, 1e-4f, "Abyssal suit dry drain == 1.25/s");
            abyssState.IsUnderwater = true;
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(abyssState), 1.25f, 1e-4f, "Abyssal suit underwater drain stays 1.25/s (no 1.25x penalty)");

            // 2. Underwater EMP & Energy damage bypass underwater 1.25x/1.15x penalties, while KEEPING -0.5s water-cooling recharge delay bonus
            var mgr = new PersonalShieldManager();

            var combatEmpState = new ShieldRuntimeState(null!, combatDef) { IsEnabled = true, HasPower = true, IsUnderwater = true, CurrentHp = 170f, MaxHp = 170f };
            var combatEmpRes = mgr.ApplyDamageToShieldState(combatEmpState, rawDamage: 20f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            // 20 * 3.5 = 70 (no 1.25x underwater EMP penalty)
            AssertNear(combatEmpRes.Absorbed, 70f, 0.01f, "Combat suit underwater EMP skips 1.25x penalty (70 dmg)");
            AssertNear(combatEmpState.CurrentHp, 100f, 0.01f, "Combat suit HP after underwater EMP == 100");
            AssertNear(combatEmpState.EmpLockoutTimer, 7.5f, 0.01f, "Combat suit underwater EMP lockout stays 7.5s (no 1.25x penalty)");
            AssertNear(combatEmpState.RechargeDelayTimer, 4.5f, 0.01f, "Combat suit underwater water-cooling keeps -0.5s bonus (5.0 -> 4.5s)");

            var combatEnergyState = new ShieldRuntimeState(null!, combatDef) { IsEnabled = true, HasPower = true, IsUnderwater = true, CurrentHp = 170f, MaxHp = 170f };
            var combatEnergyRes = mgr.ApplyDamageToShieldState(combatEnergyState, rawDamage: 40f, isEmp: false, isEnergy: true, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            // 40 * 1.5 = 60 (no 1.15x underwater energy penalty)
            AssertNear(combatEnergyRes.Absorbed, 60f, 0.01f, "Combat suit underwater energy skips 1.15x penalty (60 dmg)");
            AssertNear(combatEnergyState.CurrentHp, 110f, 0.01f, "Combat suit HP after underwater energy == 110");
            AssertNear(combatEnergyState.RechargeDelayTimer, 4.5f, 0.01f, "Combat suit underwater energy hit keeps -0.5s cooling");

            var abyssEmpState = new ShieldRuntimeState(null!, abyssDef) { IsEnabled = true, HasPower = true, IsUnderwater = true, CurrentHp = 280f, MaxHp = 280f };
            var abyssEmpRes = mgr.ApplyDamageToShieldState(abyssEmpState, rawDamage: 20f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            // 20 * 2.0 = 40 (hardened EMP mult, no 1.25x underwater EMP penalty)
            AssertNear(abyssEmpRes.Absorbed, 40f, 0.01f, "Abyssal suit underwater EMP uses hardened 2.0x without 1.25x penalty (40 dmg)");
            AssertNear(abyssEmpState.CurrentHp, 240f, 0.01f, "Abyssal suit HP after underwater EMP == 240");
            AssertNear(abyssEmpState.EmpLockoutTimer, 6.0f, 0.01f, "Abyssal suit underwater EMP lockout stays 6.0s");
            AssertNear(abyssEmpState.RechargeDelayTimer, 4.0f, 0.01f, "Abyssal suit underwater water-cooling keeps -0.5s bonus (4.5 -> 4.0s)");

            var abyssFrontState = new ShieldRuntimeState(null!, abyssDef) { IsEnabled = true, HasPower = true, IsUnderwater = true, CurrentHp = 280f, MaxHp = 280f };
            var abyssFrontRes = mgr.ApplyDamageToShieldState(abyssFrontState, rawDamage: 100f, isEmp: false, isEnergy: false, Vector2.Zero, 0f, abyssDef.FrontEfficiencyMultiplier, emitHitVfx: false);
            AssertNear(abyssFrontRes.Absorbed, 75f, 0.01f, "Abyssal suit 180-deg frontal arc takes 0.75x damage (75 dmg)");
            AssertNear(abyssFrontState.CurrentHp, 205f, 0.01f, "Abyssal suit HP after frontal hit == 205");

            // 3. Contrast unsealed Vanguard underwater: still pays 1.25x EMP damage & 1.25x EMP lockout duration
            var vangEmpState = new ShieldRuntimeState(null!, vanguardDef) { IsEnabled = true, HasPower = true, IsUnderwater = true, CurrentHp = 260f, MaxHp = 260f };
            var vangEmpRes = mgr.ApplyDamageToShieldState(vangEmpState, rawDamage: 20f, isEmp: true, isEnergy: false, Vector2.Zero, 0f, 1.0f, emitHitVfx: false);
            AssertNear(vangEmpRes.Absorbed, 87.5f, 0.01f, "Unsealed Vanguard still pays 1.25x underwater EMP (20 * 3.5 * 1.25 = 87.5)");
            AssertNear(vangEmpState.EmpLockoutTimer, 10.0f, 0.01f, "Unsealed Vanguard underwater EMP lockout pays 1.25x (8.0 * 1.25 = 10.0s)");
        }

        private static Item CreateTestWearableItem(ushort id, string prefabId, float wearablePressureProtection)
        {
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var item = CreateTestItem(id, prefabId);
            if (wearablePressureProtection > 0f)
            {
                var wearable = (Wearable)RuntimeHelpers.GetUninitializedObject(typeof(Wearable));
                typeof(Wearable).GetField("PressureProtection", instFlags)?.SetValue(wearable, wearablePressureProtection);
                var comps = (List<ItemComponent>)typeof(Item).GetField("components", instFlags)!.GetValue(item)!;
                var compsByType = (Dictionary<Type, List<ItemComponent>>)typeof(Item).GetField("componentsByType", instFlags)!.GetValue(item)!;
                comps.Add(wearable);
                compsByType[typeof(Wearable)] = new List<ItemComponent> { wearable };
            }
            return item;
        }

        private static void TestPersonalDivingSuitPressureBoostAndInstantClampOnCollapse()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisCombatDivingSuit, out var combatDef), "Missing aegis_combat_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisAbyssDivingSuit, out var abyssDef), "Missing aegis_abyss_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguardDef), "Missing vanguard_phase_harness");

            // 1. Combat EVA Suit: 4000m base XML hull -> 6000m shield-boosted -> instant clamp back to 4000m on collapse/EMP/unpowered/OFF
            var character = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            var combatItem = CreateTestWearableItem(910, ShieldDefinitions.IdAegisCombatDivingSuit, 4000f);
            var combatState = new ShieldRuntimeState(combatItem, combatDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 170f,
                MaxHp = 170f,
                OwnerCharacter = character
            };

            character.PressureProtection = 4000f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Operational Combat Suit boosts PressureProtection to 6000m");
            Assert(combatState.AppliedPressureBoost, "AppliedPressureBoost set true when Combat Suit boosts pressure");

            // Confirm Barotrauma's monotonic setter alone would stay latched at 6000m even after XML OnWearing writes 4000m
            character.PressureProtection = 4000f;
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Barotrauma PressureProtection setter is monotonic (stays latched at 6000m)");

            // Shield collapses -> must IMMEDIATELY clamp character.pressureProtection back to 4000m
            combatState.CurrentHp = 0f;
            combatState.LockoutTimer = combatDef.CollapseLockout;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 4000f, 0.01f, "Collapsed Combat Suit clamps pressureProtection immediately to 4000m");
            Assert(!combatState.AppliedPressureBoost, "AppliedPressureBoost cleared after collapse clamp");

            // Re-enable -> EMP lockout clamps back to 4000m
            combatState.CurrentHp = 170f;
            combatState.LockoutTimer = 0f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Recovered Combat Suit restores 6000m boost");
            combatState.EmpLockoutTimer = 7.5f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 4000f, 0.01f, "EMP-locked Combat Suit clamps immediately to 4000m");
            Assert(!combatState.AppliedPressureBoost, "AppliedPressureBoost cleared after EMP clamp");

            // Re-enable -> battery drained clamps back to 4000m
            combatState.EmpLockoutTimer = 0f;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Post-EMP Combat Suit restores 6000m boost");
            combatState.HasPower = false;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 4000f, 0.01f, "Unpowered Combat Suit clamps immediately to 4000m");

            // Re-enable -> toggle OFF clamps back to 4000m
            combatState.HasPower = true;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 6000f, 0.01f, "Re-powered Combat Suit restores 6000m boost");
            combatState.IsEnabled = false;
            PersonalShieldManager.SyncPressureProtectionForState(character, combatState);
            AssertNear(character.PressureProtection, 4000f, 0.01f, "Disabled Combat Suit clamps immediately to 4000m");

            // 2. Abyssal Aegis Suit: 5750m base hull -> 10000m shield-boosted -> instant clamp back to 5750m; Husk/gene immunity untouched!
            var abyssChar = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            abyssChar.abilityFlags = AbilityFlags.ImmuneToPressure;
            var abyssItem = CreateTestWearableItem(911, ShieldDefinitions.IdAegisAbyssDivingSuit, 5750f);
            var abyssState = new ShieldRuntimeState(abyssItem, abyssDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = 280f,
                MaxHp = 280f,
                OwnerCharacter = abyssChar
            };

            abyssChar.PressureProtection = 5750f;
            PersonalShieldManager.SyncPressureProtectionForState(abyssChar, abyssState);
            AssertNear(abyssChar.PressureProtection, 10000f, 0.01f, "Operational Abyssal Suit boosts PressureProtection to 10000m");
            Assert(abyssState.AppliedPressureBoost, "Abyssal Suit sets AppliedPressureBoost");

            abyssState.CurrentHp = 0f;
            abyssState.LockoutTimer = abyssDef.CollapseLockout;
            PersonalShieldManager.SyncPressureProtectionForState(abyssChar, abyssState);
            AssertNear(abyssChar.PressureProtection, 5750f, 0.01f, "Collapsed Abyssal Suit clamps immediately to 5750m hull depth");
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

        private static Item CreateTestTaggedItem(ushort id, string prefabId, params string[] prefabTags)
        {
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var item = CreateTestItem(id, prefabId);
            typeof(Item).GetField("tags", instFlags)?.SetValue(item, new HashSet<Identifier>());
            var tagBuilder = ImmutableHashSet.CreateBuilder<Identifier>();
            for (int i = 0; i < prefabTags.Length; i++)
            {
                tagBuilder.Add(new Identifier(prefabTags[i]));
            }
            typeof(ItemPrefab).GetField("tags", instFlags)?.SetValue(item.Prefab, tagBuilder.ToImmutable());
            return item;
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
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisCombatDivingSuit, out var combatDef), "Missing aegis_combat_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisAbyssDivingSuit, out var abyssDef), "Missing aegis_abyss_divingsuit");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Missing helios_personal_shield");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdAegisProsthetic, out var bulwarkDef), "Missing aegis_prosthetic_arm");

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

        private static void TestLeftArmLeftForearmLeftHandBehindArmOcclusionAndDepthGuards()
        {
            // 1. Hand-slot routing: LeftHand (always behind arm regardless of Dir) routes to BackToFront Item.Draw pass;
            //    RightHand (always foreground arm) remains in the post-lighting additive pass.
            Assert(ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: false),
                "LeftHand prosthetic weapon must route to BackToFront Item.Draw pass");
            Assert(!ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: true),
                "RightHand prosthetic weapon must stay in post-lighting additive pass");

            // 2. LightSource.OverrideLightSpriteAlpha policy: suppress LightSprite bleed outdoors/zoomed-out on LeftHand,
            //    preserve default XML alpha (null) on RightHand.
            float? leftAlpha = ShieldMath.ResolveProstheticLightSpriteAlphaOverride(isRightHand: false);
            float? rightAlpha = ShieldMath.ResolveProstheticLightSpriteAlphaOverride(isRightHand: true);
            Assert(leftAlpha.HasValue && MathF.Abs(leftAlpha.Value) < 1e-6f,
                $"LeftHand OverrideLightSpriteAlpha must be 0f (got {leftAlpha})");
            Assert(!rightAlpha.HasValue,
                $"RightHand OverrideLightSpriteAlpha must be null (got {rightAlpha})");

            // 3. Idle ember gating: LeftHand suppresses post-lighting idle sparks unless aiming or swinging; RightHand always allows.
            Assert(!ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand: false, isAiming: false, isSwinging: false),
                "LeftHand idle blade must NOT spawn post-lighting embers over foreground leg");
            Assert(ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand: false, isAiming: true, isSwinging: false),
                "LeftHand aiming blade must spawn embers");
            Assert(ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand: false, isAiming: false, isSwinging: true),
                "LeftHand swinging blade must spawn embers");
            Assert(ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand: false, isAiming: true, isSwinging: true),
                "LeftHand aiming+swinging blade must spawn embers");
            Assert(ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand: true, isAiming: false, isSwinging: false),
                "RightHand idle blade must still spawn embers");
            Assert(ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand: true, isAiming: true, isSwinging: true),
                "RightHand aiming+swinging blade must spawn embers");

            // 4. Full truth table for ItemDrawPostfix guard: ONLY valid LeftHand Submarine.DrawBack call passes.
            Assert(ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: true, editing: false, hasOverrideColor: false, hasHighlightBlur: false, hasCustomEffect: false, isRightHand: false),
                "Valid LeftHand back pass with no override/blur/effect must be accepted");
            Assert(!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: false, editing: false, hasOverrideColor: false, hasHighlightBlur: false, hasCustomEffect: false, isRightHand: false),
                "Front/over-water pass (back=false) must be rejected");
            Assert(!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: true, editing: true, hasOverrideColor: false, hasHighlightBlur: false, hasCustomEffect: false, isRightHand: false),
                "SubEditor pass (editing=true) must be rejected");
            Assert(!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: true, editing: false, hasOverrideColor: true, hasHighlightBlur: false, hasCustomEffect: false, isRightHand: false),
                "LightManager.<RenderLightMap>g__DrawCharacters silhouette pass (overrideColor=Black) must be rejected");
            Assert(!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: true, editing: false, hasOverrideColor: false, hasHighlightBlur: true, hasCustomEffect: false, isRightHand: false),
                "LightManager.UpdateHighlights blur pass (highlightBlurDistance != null) must be rejected");
            Assert(!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: true, editing: false, hasOverrideColor: false, hasHighlightBlur: false, hasCustomEffect: true, isRightHand: false),
                "Custom effect pass (SolidColorEffect != null) must be rejected");
            Assert(!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                back: true, editing: false, hasOverrideColor: false, hasHighlightBlur: false, hasCustomEffect: false, isRightHand: true),
                "Foreground RightHand must be rejected in behind-arm ItemDrawPostfix");

            // 5. Exact HumanDefaultRagdoll.xml depth inequality chain across Ragdoll.GetDepthOffset() and wearable counts:
            //    RightForearm(0.01) < RightHand(0.015) < RightArm(0.02) < Head(0.05) < Torso(0.06)
            //    < RightThigh(0.12) < Waist/RightLeg(0.121) < RightFoot(0.122)
            //    < LeftThigh(0.13) < LeftLeg(0.131) < LeftFoot(0.132)
            //    < [all behind-hand sub-layers in strict descending BackToFront painter order]
            //    < heldDepth < LeftArm(0.14) < LeftForearm(0.15) < LeftHand(0.16)
            const float rightArmBase = 0.02f;
            const float headBase = 0.05f;
            const float torsoBase = 0.06f;
            const float rightThighBase = 0.12f;
            const float waistAndRightLegBase = 0.121f;
            const float leftThighBase = 0.13f;
            const float leftLegBase = 0.131f;
            const float leftFootBase = 0.132f;
            const float leftArmBase = 0.14f;
            const float leftForearmBase = 0.15f;
            const float leftHandBase = 0.16f;

            Assert(rightArmBase < headBase && headBase < torsoBase && torsoBase < rightThighBase &&
                   rightThighBase < waistAndRightLegBase && waistAndRightLegBase < leftThighBase &&
                   leftThighBase < leftLegBase && leftLegBase < leftFootBase &&
                   leftFootBase < leftArmBase && leftArmBase < leftForearmBase && leftForearmBase < leftHandBase,
                "HumanDefaultRagdoll.xml baseline limb depth hierarchy invariant");

            float[] depthOffsets = { -0.0005f, 0f, 0.0005f, 0.005f };
            int[] wearableCounts = { 0, 1, 3, 6 };
            int[] stackSizes = { 6, 3 }; // 6-layer Energy Blade stack & 3-layer Arc Emitter stack

            for (int o = 0; o < depthOffsets.Length; o++)
            {
                float off = depthOffsets[o];
                float effLeftFoot = leftFootBase + off;
                float effLeftArm = leftArmBase + off;
                float effLeftForearm = leftForearmBase + off;
                float effLeftHand = leftHandBase + off;

                for (int w = 0; w < wearableCounts.Length; w++)
                {
                    int wearables = wearableCounts[w];
                    float held = ShieldMath.ComputeBehindHandHeldDepth(leftArmBase, wearables, off, leftFootBase);
                    Assert(float.IsFinite(held), $"heldDepth must be finite (off={off}, w={wearables})");
                    Assert(held > effLeftFoot, $"heldDepth ({held}) must be strictly behind LeftFoot ({effLeftFoot})");
                    Assert(held < effLeftArm, $"heldDepth ({held}) must be strictly ahead of LeftArm ({effLeftArm})");
                    Assert(held < effLeftForearm && held < effLeftHand,
                        $"heldDepth ({held}) must be strictly ahead of LeftForearm ({effLeftForearm}) and LeftHand ({effLeftHand})");

                    for (int s = 0; s < stackSizes.Length; s++)
                    {
                        int layerCount = stackSizes[s];
                        float prevDepth = held;
                        for (int idx = 0; idx < layerCount; idx++)
                        {
                            float sub = ShieldMath.ComputeBehindHandSubLayerDepth(held, idx, layerCount, effLeftFoot);
                            Assert(float.IsFinite(sub), $"subLayer[{idx}/{layerCount}] must be finite");
                            Assert(sub > effLeftFoot,
                                $"subLayer[{idx}/{layerCount}] ({sub}) must be strictly behind LeftFoot ({effLeftFoot}) [off={off}, w={wearables}]");
                            Assert(sub < prevDepth,
                                $"subLayer[{idx}/{layerCount}] ({sub}) must be strictly smaller (closer) than previous depth ({prevDepth}) for BackToFront painter order");
                            Assert(sub < effLeftArm,
                                $"subLayer[{idx}/{layerCount}] ({sub}) must stay strictly ahead of LeftArm ({effLeftArm})");
                            prevDepth = sub;
                        }
                    }
                }
            }

            // 6. Extreme/non-finite hardening: huge wearable count & NaN/Infinity never jump ahead of LeftFoot or behind LeftArm
            float hugeWearableHeld = ShieldMath.ComputeBehindHandHeldDepth(leftArmBase, 10000, 0f, leftFootBase);
            Assert(hugeWearableHeld > leftFootBase && hugeWearableHeld < leftArmBase,
                $"Huge wearable count heldDepth ({hugeWearableHeld}) must stay strictly inside (LeftFoot, LeftArm)");
            float nanHeld = ShieldMath.ComputeBehindHandHeldDepth(float.NaN, -5, float.PositiveInfinity, float.NaN);
            Assert(float.IsFinite(nanHeld) && nanHeld > leftFootBase && nanHeld < leftArmBase,
                $"Non-finite inputs must fall back safely inside (LeftFoot, LeftArm), got {nanHeld}");
            float nanSub = ShieldMath.ComputeBehindHandSubLayerDepth(float.NaN, 0, 6, float.NaN);
            Assert(float.IsFinite(nanSub) && nanSub > leftFootBase && nanSub < leftArmBase,
                $"Non-finite sub-layer must stay finite inside (LeftFoot, LeftArm), got {nanSub}");
        }

        private static void TestExteriorMountAttachFlowTeamFilterReloadAndBlockReasons()
        {
            // 1. IsCompatibleMountTeam: same team, FriendlyNPC (outposts), and None (wrecks/beacons/test structures) allowed;
            //    opposing teams (Team2 vs Team1) rejected; null requiredTeam allows any wall.
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team1, CharacterTeamType.Team1),
                "Team1 player must be allowed to mount on Team1 submarine");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1),
                "Team1 player must be allowed to mount on FriendlyNPC outpost hull");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.None, CharacterTeamType.Team1),
                "Team1 player must be allowed to mount on neutral/None test/beacon/wreck hull");
            Assert(!Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team2, CharacterTeamType.Team1),
                "Team1 player must be blocked from mounting on hostile Team2 submarine");
            Assert(!Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team1, CharacterTeamType.Team2),
                "Team2 player must be blocked from mounting on opposing Team1 submarine");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team2, CharacterTeamType.Team2),
                "Team2 player must be allowed to mount on Team2 submarine");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team2),
                "Team2 player must be allowed to mount on FriendlyNPC outpost hull");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team2, null),
                "Null requiredTeam must match any submarine wall");

            // 2. ClassifyIsReload: SP fresh (open water & airlock-edge where PrevSubmarine != null), MP Server, and MP Client
            //    (where Drop() cleared Picker AND forceSubmarine set PrevSubmarine != null) MUST all classify as fresh attach (false).
            //    Only calls with no fresh-attach/network context AND PrevSubmarine != null classify as save/map reload (true).
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: false, hasPrevSubmarine: false),
                "SP open-water fresh attach must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: false, hasPrevSubmarine: true),
                "SP airlock-edge fresh attach (PrevSubmarine != null) must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: true, hasPrevSubmarine: false),
                "MP server fresh attach must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: true, hasPrevSubmarine: true),
                "MP client fresh attach (forceSubmarine set PrevSubmarine != null, Picker == null) must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: false, isNetworkSync: true, hasPrevSubmarine: true),
                "Network sync attach must NOT classify as reload even without local Holdable.Use context");
            Assert(Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: false, isNetworkSync: false, hasPrevSubmarine: true),
                "Genuine map/save reload (RefreshAttachedState -> AttachToWall with PrevSubmarine != null) MUST classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: false, isNetworkSync: false, hasPrevSubmarine: false),
                "Detached world item without PrevSubmarine must NOT classify as reload");

            // 3. ResolveExteriorMountBlockReason: indoor, airlock-hysteresis EVA ready, hostile-only hull, and out-of-range
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: true, hasCompatibleWallInRange: true, hasHostileWallOnly: false)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InsideSubmarine,
                "Player physically inside hull must always return InsideSubmarine even if an outer wall is nearby");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: true, hasCompatibleWallInRange: false, hasHostileWallOnly: true)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InsideSubmarine,
                "InsideSubmarine must take priority over HostileTeam");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false, hasCompatibleWallInRange: true, hasHostileWallOnly: false)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.Ready,
                "Physical EVA diver near compatible outer hull (including open-airlock gap hysteresis) must return Ready");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false, hasCompatibleWallInRange: false, hasHostileWallOnly: true)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.HostileTeam,
                "Physical EVA diver near only a hostile team hull must return HostileTeam");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false, hasCompatibleWallInRange: false, hasHostileWallOnly: false)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.NoOuterHullInRange,
                "Physical EVA diver in open water with no outer hull within range must return NoOuterHullInRange");
        }

        private static void TestExteriorMountEvaluatePlacementNullInvalidAndTagGuards()
        {
            const BindingFlags instFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            // Null item / null user / untagged item / non-reattachable item must fail closed with InvalidTarget
            var pNullBoth = Patches.ExteriorMountPatches.EvaluateExteriorMountPlacement(null, null, Vector2.Zero);
            Assert(!pNullBoth.IsReady && pNullBoth.Reason == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget,
                "Null item & null user must yield InvalidTarget");

            var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
            var nonExteriorItem = CreateTestItem(901, ShieldDefinitions.IdSubCore360, sub);
            typeof(Item).GetField("tags", instFlags)?.SetValue(nonExteriorItem, new HashSet<Identifier>());
            typeof(ItemPrefab).GetField("tags", instFlags)?.SetValue(nonExteriorItem.Prefab, ImmutableHashSet<Identifier>.Empty);
            AttachMockHoldable(nonExteriorItem, attachable: true, attached: false);
            var dummyUser = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            var pUntagged = Patches.ExteriorMountPatches.EvaluateExteriorMountPlacement(nonExteriorItem, dummyUser, new Vector2(100f, 100f));
            Assert(!pUntagged.IsReady && pUntagged.Reason == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget,
                "Item without aegis_exterior_mountable tag must yield InvalidTarget");

            var taggedNonReattachable = CreateTestItem(902, ShieldDefinitions.IdSubRetrofitSmall, sub);
            typeof(Item).GetField("tags", instFlags)?.SetValue(
                taggedNonReattachable,
                new HashSet<Identifier> { Patches.ExteriorMountPatches.ExteriorMountableTag });
            typeof(ItemPrefab).GetField("tags", instFlags)?.SetValue(taggedNonReattachable.Prefab, ImmutableHashSet<Identifier>.Empty);
            AttachMockHoldable(taggedNonReattachable, attachable: true, attached: false);
            var pNoReattach = Patches.ExteriorMountPatches.EvaluateExteriorMountPlacement(taggedNonReattachable, dummyUser, new Vector2(100f, 100f));
            Assert(!pNoReattach.IsReady && pNoReattach.Reason == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget,
                "Exterior-tagged Holdable with Reattachable=false must yield InvalidTarget");

            // ExteriorMountPlacement.IsReady must be true iff Reason == Ready
            var readyStruct = new Patches.ExteriorMountPatches.ExteriorMountPlacement
            {
                Reason = Patches.ExteriorMountPatches.ExteriorMountBlockReason.Ready,
                FacingDeg = 90f,
                WallRotDeg = 0f,
                OutwardNormal = Vector2.UnitY
            };
            Assert(readyStruct.IsReady, "Placement with Reason=Ready must report IsReady=true");
            var blockedStruct = new Patches.ExteriorMountPatches.ExteriorMountPlacement
            {
                Reason = Patches.ExteriorMountPatches.ExteriorMountBlockReason.NoOuterHullInRange
            };
            Assert(!blockedStruct.IsReady, "Placement with Reason=NoOuterHullInRange must report IsReady=false");
        }

        private static void TestExteriorMountBodySurfaceSnapFlushOffsetsAndClamping()
        {
            const float SmallHalfH = Patches.ExteriorMountPatches.DefaultSmallPodHalfHeightPx; // 24 px
            const float LargeHalfH = Patches.ExteriorMountPatches.DefaultLargePodHalfHeightPx; // 28 px

            // 1. ComputeMountCenterOffsetPx & GetPodHalfHeightPx defaults/floors
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(SmallHalfH), 20f, 0.01f, "Small pod center offset must be 24 - 4 = 20 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(LargeHalfH), 24f, 0.01f, "Large pod center offset must be 28 - 4 = 24 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(float.NaN), 20f, 0.01f, "NaN pod half-height must fall back to Small offset 20 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(0f), 20f, 0.01f, "Zero pod half-height must fall back to Small offset 20 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(10f), 8f, 0.01f, "Tiny pod center offset must clamp at 8 px floor");
            AssertNear(Patches.ExteriorMountPatches.GetPodHalfHeightPx(null), SmallHalfH, 0.01f, "Null item half-height must default to Small 24 px");

            var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
            var smallMock = CreateTestItem(903, ShieldDefinitions.IdSubRetrofitSmall, sub);
            var largeMock = CreateTestItem(904, ShieldDefinitions.IdSubRetrofitLarge, sub);
            AssertNear(Patches.ExteriorMountPatches.GetPodHalfHeightPx(smallMock), SmallHalfH, 0.01f, "Small retrofit prefab half-height must resolve to 24 px");
            AssertNear(Patches.ExteriorMountPatches.GetPodHalfHeightPx(largeMock), LargeHalfH, 0.01f, "Large retrofit prefab half-height must resolve to 28 px");

            // 2. Dorsal shella0deg (rect Y=272..368, bodyheight=72, bodyoffset=(0,-12) -> solid body top Y=344)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-436f, 400f), new Vector2(142f, 320f), new Vector2(0f, -12f),
                Vector2.UnitX, Vector2.UnitY, 2308f, 72f, isHorizontal: true, SmallHalfH,
                out Vector2 face, out Vector2 snap);
            AssertNear(face.X, -436f, 0.01f, "Dorsal Small hullFace X");
            AssertNear(face.Y, 344f, 0.01f, "Dorsal Small hullFace Y must hit solid body top 344 (not WorldRect 368)");
            AssertNear(snap.Y, 364f, 0.01f, "Dorsal Small snap Y must seat flush at 364 (feet 340 embedded 4 px)");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-436f, 400f), new Vector2(142f, 320f), new Vector2(0f, -12f),
                Vector2.UnitX, Vector2.UnitY, 2308f, 72f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(face.Y, 344f, 0.01f, "Dorsal Large hullFace Y");
            AssertNear(snap.Y, 368f, 0.01f, "Dorsal Large snap Y must seat flush at 368 (feet 340 embedded 4 px)");

            // 3. Ventral shella0deg FlippedY=true (bodyoffset=(0,+12) -> solid body bottom Y=-336)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(100f, -400f), new Vector2(0f, -312f), new Vector2(0f, 12f),
                Vector2.UnitX, -Vector2.UnitY, 2592f, 72f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.Y, -336f, 0.01f, "Ventral FlippedY Small hullFace Y");
            AssertNear(snap.Y, -356f, 0.01f, "Ventral FlippedY Small snap Y");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(100f, -400f), new Vector2(0f, -312f), new Vector2(0f, 12f),
                Vector2.UnitX, -Vector2.UnitY, 2592f, 72f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(snap.Y, -360f, 0.01f, "Ventral FlippedY Large snap Y");

            // 4. Stern shella90deg (bodywidth=72, bodyoffset=(+12,0) -> solid body left X=-1268)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-1320f, 40f), new Vector2(-1244f, 0f), new Vector2(12f, 0f),
                Vector2.UnitY, -Vector2.UnitX, 72f, 600f, isHorizontal: false, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, -1268f, 0.01f, "Stern Small hullFace X");
            AssertNear(snap.X, -1288f, 0.01f, "Stern Small snap X");
            AssertNear(snap.Y, 40f, 0.01f, "Stern Small snap Y");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-1320f, 40f), new Vector2(-1244f, 0f), new Vector2(12f, 0f),
                Vector2.UnitY, -Vector2.UnitX, 72f, 600f, isHorizontal: false, LargeHalfH,
                out face, out snap);
            AssertNear(snap.X, -1292f, 0.01f, "Stern Large snap X");

            // 5. Bow shella90deg FlippedX=true (bodyoffset=(-12,0) -> solid body right X=+1268)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(1320f, -25f), new Vector2(1244f, 0f), new Vector2(-12f, 0f),
                Vector2.UnitY, Vector2.UnitX, 72f, 600f, isHorizontal: false, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, 1268f, 0.01f, "Bow FlippedX Small hullFace X");
            AssertNear(snap.X, 1288f, 0.01f, "Bow FlippedX Small snap X");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(1320f, -25f), new Vector2(1244f, 0f), new Vector2(-12f, 0f),
                Vector2.UnitY, Vector2.UnitX, 72f, 600f, isHorizontal: false, LargeHalfH,
                out face, out snap);
            AssertNear(snap.X, 1292f, 0.01f, "Bow FlippedX Large snap X");

            // 6. Sloped 45° shella45deg (bodyW=180, bodyH=45, bodyoffset=(-5,-10)) — must use 22.5 body half-thickness, NOT WorldRect 108!
            float invSqrt2 = 1f / MathF.Sqrt(2f);
            Vector2 dir45 = new Vector2(invSqrt2, invSqrt2);
            Vector2 out45 = new Vector2(-invSqrt2, invSqrt2);
            Vector2 center45 = new Vector2(500f, 200f) + new Vector2(-5f, -10f);
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                center45 + out45 * 60f, new Vector2(500f, 200f), new Vector2(-5f, -10f),
                dir45, out45, 180f, 45f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(Vector2.Dot(face - center45, out45), 22.5f, 0.01f, "Sloped 45° hullFace normal distance must equal BodyHeight/2 = 22.5 px");
            AssertNear(Vector2.Dot(snap - center45, out45), 42.5f, 0.01f, "Sloped 45° Small snap normal distance must equal 22.5 + 20 = 42.5 px");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                center45 + out45 * 60f, new Vector2(500f, 200f), new Vector2(-5f, -10f),
                dir45, out45, 180f, 45f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(Vector2.Dot(snap - center45, out45), 46.5f, 0.01f, "Sloped 45° Large snap normal distance must equal 22.5 + 24 = 46.5 px");

            // 7. Zero-padding shells (sshella02 bodyH=80 & icewall bodyH=96) and wall-end clamping along dir
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(20f, 180f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 400f, 80f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.Y, 140f, 0.01f, "Zero-padding sshella02 hullFace Y");
            AssertNear(snap.Y, 160f, 0.01f, "Zero-padding sshella02 Small snap Y");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-30f, 200f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 300f, 96f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(face.Y, 148f, 0.01f, "Zero-padding icewall hullFace Y");
            AssertNear(snap.Y, 172f, 0.01f, "Zero-padding icewall Large snap Y");

            // Clamping past +halfLen and -halfLen along dir
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(500f, 180f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 400f, 80f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, 200f, 0.01f, "Query past +halfLen must clamp hullFace X to +200");
            AssertNear(snap.X, 200f, 0.01f, "Query past +halfLen must clamp snap X to +200");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-500f, 180f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 400f, 80f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, -200f, 0.01f, "Query past -halfLen must clamp hullFace X to -200");
            AssertNear(snap.X, -200f, 0.01f, "Query past -halfLen must clamp snap X to -200");
        }

        private static void TestQualityMultiplierAndEffectiveMaxHpStacking()
        {
            // 1. Exact clamping & per-tier +8% / +16% / +24% curve
            AssertNear(ShieldMath.QualityMultiplier(-5), 1.00f, 1e-4f, "QualityMultiplier(-5) clamps to 1.00");
            AssertNear(ShieldMath.QualityMultiplier(-1), 1.00f, 1e-4f, "QualityMultiplier(-1) clamps to 1.00");
            AssertNear(ShieldMath.QualityMultiplier(0), 1.00f, 1e-4f, "QualityMultiplier(0) == 1.00");
            AssertNear(ShieldMath.QualityMultiplier(1), 1.08f, 1e-4f, "QualityMultiplier(1) == 1.08");
            AssertNear(ShieldMath.QualityMultiplier(2), 1.16f, 1e-4f, "QualityMultiplier(2) == 1.16");
            AssertNear(ShieldMath.QualityMultiplier(3), 1.24f, 1e-4f, "QualityMultiplier(3) == 1.24");
            AssertNear(ShieldMath.QualityMultiplier(4), 1.24f, 1e-4f, "QualityMultiplier(4) clamps to 1.24");
            AssertNear(ShieldMath.QualityMultiplier(99), 1.24f, 1e-4f, "QualityMultiplier(99) clamps to 1.24");

            // 2. Personal shield Max HP stacking multiplicatively with Fulgurium cell (+20%)
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdHelios360, out var heliosDef), "Helios def exists");
            float heliosQ0 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: false, capacityUpgradeLevel: 0, itemQuality: 0);
            float heliosQ3 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: false, capacityUpgradeLevel: 0, itemQuality: 3);
            AssertNear(heliosQ3, heliosQ0 * 1.24f, 0.05f, "Personal shield Q3 MaxHp == 1.24x Q0");

            float heliosFulgQ0 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: true, capacityUpgradeLevel: 0, itemQuality: 0);
            float heliosFulgQ3 = ShieldDefinitions.GetEffectiveMaxHp(heliosDef, hasFulguriumCell: true, capacityUpgradeLevel: 0, itemQuality: 3);
            AssertNear(heliosFulgQ3, heliosFulgQ0 * 1.24f, 0.05f, "Personal shield Q3 stacks multiplicatively with Fulgurium cell");

            // 3. Submarine shield Max HP stacking multiplicatively with Outpost Capacity upgrades (Lv.5 = 1.75x)
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "Base 360 core def exists");
            float coreUpg5Q0 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 0);
            float coreUpg5Q1 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 1);
            float coreUpg5Q2 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 2);
            float coreUpg5Q3 = ShieldDefinitions.GetEffectiveMaxHp(coreDef, hasFulguriumCell: false, capacityUpgradeLevel: 5, itemQuality: 3);
            AssertNear(coreUpg5Q1, coreUpg5Q0 * 1.08f, 0.1f, "Submarine shield Lv.5 + Q1 MaxHp == 1.08x");
            AssertNear(coreUpg5Q2, coreUpg5Q0 * 1.16f, 0.1f, "Submarine shield Lv.5 + Q2 MaxHp == 1.16x");
            AssertNear(coreUpg5Q3, coreUpg5Q0 * 1.24f, 0.1f, "Submarine shield Lv.5 + Q3 MaxHp == 1.24x");
            AssertNear(
                ShieldDefinitions.GetEffectiveMaxHp(coreDef, false, 5, -2),
                coreUpg5Q0,
                0.01f,
                "Negative itemQuality clamps to 1.00x in GetEffectiveMaxHp");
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
            // Submarine recharge upgrade (+35%/lvl) stacks multiplicatively with item quality (+8%/lvl)
            float upgMult = ShieldMath.ComputeRechargeRateMultiplier(5, 0.35f); // 2.75x
            float q3Mult = ShieldMath.QualityMultiplier(3);                     // 1.24x
            AssertNear(20f * upgMult * q3Mult, 68.2f, 0.05f, "Base Core Lv.5 Recharge + Q3 == 68.2 HP/s");

#if CLIENT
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

            // 4. SubmarineShieldManager hooks (8 distinct targets, 9 handlers)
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
                "Controller.Pick(Character)",
                AccessTools.Method(typeof(Controller), nameof(Controller.Pick), new[] { typeof(Character) }),
                typeof(SubmarineShieldManager),
                "ControllerPickPrefix", "ControllerPickPostfix");
            VerifyHook(
                "Submarine.FlipX(List<Submarine>)",
                AccessTools.Method(typeof(Submarine), nameof(Submarine.FlipX), new[] { typeof(List<Submarine>) }),
                typeof(SubmarineShieldManager),
                "SubmarineFlipXPostfix");

            // 5. SubmarineDamagePatches hooks (8 distinct targets, 12 handlers)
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
                "SubmarineBody.UpdateDepthDamage(float)",
                AccessTools.Method(typeof(SubmarineBody), "UpdateDepthDamage", new[] { typeof(float) }),
                typeof(Patches.SubmarineDamagePatches),
                "SubmarineBodyUpdateDepthDamagePrefix");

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
            // 8. Client-only renderer, sonar & HUD hooks (8 distinct targets, 8 handlers)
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

            Assert(distinctTargets.Count == 52, $"Expected 52 distinct Client Harmony target methods, validated {distinctTargets.Count}");
            Assert(totalHandlersValidated == 63, $"Expected 63 Client Harmony patch handlers, validated {totalHandlersValidated}");
#else
            Assert(distinctTargets.Count == 43, $"Expected 43 distinct Server Harmony target methods, validated {distinctTargets.Count}");
            Assert(totalHandlersValidated == 54, $"Expected 54 Server Harmony patch handlers, validated {totalHandlersValidated}");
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

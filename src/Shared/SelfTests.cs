using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Built-in automated test suite invoked via F3 console command <c>aegis_selftest</c> and
    /// headless CoreCLR CI (<c>AegisCoreClrRunner</c>).
    /// Split across domain-focused <c>partial class SelfTests</c> files under <c>src/Shared/Tests/</c>.
    /// </summary>
    public static partial class SelfTests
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
            // Ensure definitions are loaded once for the entire suite (individual reset tests
            // use PreserveDefinitionsScope() so XML-merged definitions are never wiped mid-suite).
            ShieldDefinitions.EnsureLoaded();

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

            // ---- Baseline 93 Tests (100% preserved across domain partial files) ----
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

            // Heavy Bulwark Aegis-Link prosthetic arm: geometry, ally cover, single-arm install limit, 0.60x aim mobility & optional anchor lock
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

            // Version-resilient Harmony target resolution & exact patch-parameter binding
            RunCase("Harmony_AllTargetsResolveAndBindParameters", TestAllHarmonyTargetsResolveAndBindParameters);

            // ---- Wave 1–4 Audit & Balance Regression Suite (35 comprehensive regression tests — total 128 tests) ----
            RunAuditRegressionTests(RunCase);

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
            if (!float.IsFinite(actual) || Math.Abs(actual - expected) > tol)
            {
                throw new Exception($"{label}: expected {expected:F4} +/- {tol:F4}, got {actual:F4}");
            }
        }
    }
}

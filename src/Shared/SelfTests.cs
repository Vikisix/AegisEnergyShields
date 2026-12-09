using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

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
            RunCase("Definitions_All12Shields_Valid", TestDefinitionsCompleteness);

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

            // Console-only generators & per-unit console control regression tests — total 47 tests
            RunCase("ConsoleOnly_DirectGeneratorControlRejected", TestConsoleOnlyDirectGeneratorControlRejected);
            RunCase("Console_DeterministicTargetOrder_And_SetFixedMode", TestConsoleDeterministicOrderAndSetFixedMode);
            RunCase("Console_PerUnitTargetItemId_Scoping_And_OutOfGridRejection", TestConsolePerUnitTargetScopingAndOutOfGridRejection);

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
                ShieldDefinitions.IdAegisProsthetic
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

            // Breach-seal ArmedStandby & Sealing
            var breach = new ShieldRuntimeState(null!, breachDef);
            breach.HasPower = true;
            breach.CurrentHp = breach.MaxHp;
            breach.ActiveSealedBreachCount = 0;
            Assert(breach.GetStatusKind() == ShieldStatusKind.ArmedStandby, "Idle breach seal must be ArmedStandby");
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
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubPhaseEmp
            };
            foreach (string id in defaultOffSubs)
            {
                Assert(ShieldDefinitions.TryGet(id, out var d), $"Missing def {id}");
                Assert(!d.DefaultEnabled, $"{id} must default to DefaultEnabled=false");
                var runtime = new ShieldRuntimeState(null!, d);
                Assert(!runtime.IsEnabled, $"{id} runtime state must initialize OFF");
            }

            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing breach seal def");
            Assert(breachDef.DefaultEnabled, "subshield_breachseal must default to DefaultEnabled=true");
            Assert(new ShieldRuntimeState(null!, breachDef).IsEnabled, "Breach seal runtime state must initialize ON");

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

            // Breach-Seal armed standby (60 kW) vs sealing 1 (1,200 kW) & 3 breaches (2,600 kW)
            float breachIdle = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float breachOne = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 1, 1f, 0);
            float breachThree = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 3, 1f, 0);
            AssertNear(breachIdle, 60f, 0.5f, "Breach-Seal armed draw");
            AssertNear(breachOne, 1200f, 0.5f, "Breach-Seal 1-breach draw");
            AssertNear(breachThree, 2600f, 0.5f, "Breach-Seal 3-breach draw");
        }

        private static void TestFocusModeCoverageDrainAndKnockback()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");

            // Base Core (Aegis-360) Focus Mode: 110 deg arc, 0.55x drain (~1,636.4 eff. HP), 1.30x knockback
            Assert(baseCore.SupportsFocusMode, "subshield_core_360 must support Focus Mode");
            AssertNear(ShieldMath.ComputeEffectiveArcWidthDeg(baseCore, focusMode: false), 360f, 0.01f, "Base Core 360 arc");
            float focusArc = ShieldMath.ComputeEffectiveArcWidthDeg(baseCore, focusMode: true);
            AssertNear(focusArc, 110f, 0.01f, "Base Core Focus 110 arc");

            // Aimed bow (0 deg): +/-55 deg protected, dorsal/stern/ventral flanks exposed
            Assert(ShieldMath.IsAngleInArc(0f, 0f, focusArc), "Bow 0 deg covered");
            Assert(ShieldMath.IsAngleInArc(50f, 0f, focusArc), "50 deg covered");
            Assert(ShieldMath.IsAngleInArc(310f, 0f, focusArc), "310 deg covered");
            Assert(!ShieldMath.IsAngleInArc(90f, 0f, focusArc), "Dorsal flank 90 deg exposed");
            Assert(!ShieldMath.IsAngleInArc(180f, 0f, focusArc), "Stern flank 180 deg exposed");
            Assert(!ShieldMath.IsAngleInArc(270f, 0f, focusArc), "Ventral flank 270 deg exposed");

            float coreDrainMult = ShieldMath.ComputeFocusDamageMultiplier(baseCore, focusMode: true);
            AssertNear(coreDrainMult, 0.55f, 0.001f, "Base Core Focus damage mult 0.55x");
            // 900 HP / 0.55 = 1636.36 eff. HP => taking 1500 raw damage drains 825 HP and leaves 75 HP!
            var coreAbs = ShieldMath.ComputeAbsorption(baseCore.MaxHp, 1500f, false, false, 3.5f, 1.5f, false, frontBoostMult: coreDrainMult);
            AssertNear(coreAbs.Absorbed, 825f, 0.5f, "Base Core Focus absorbs 1500 raw as 825 shield HP");
            AssertNear(coreAbs.RemainingHp, 75f, 0.5f, "Base Core Focus remaining HP");
            Assert(!coreAbs.Broke, "Base Core Focus must survive 1500 raw damage (~1636 eff HP)");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(baseCore, focusMode: true), 1.30f, 0.001f, "Base Core Focus +30% knockback");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(baseCore, focusMode: false), 1.00f, 0.001f, "Base Core 360 1.0x knockback");

            // Heavy Core (Aegis-720) Focus Mode: 110 deg arc, 0.55x drain (~3,272.7 eff. HP), 1.30x knockback
            Assert(heavyCore.SupportsFocusMode, "subshield_phase_emp must support Focus Mode");
            AssertNear(ShieldMath.ComputeEffectiveArcWidthDeg(heavyCore, true), 110f, 0.01f, "Heavy Core Focus arc");
            float heavyDrainMult = ShieldMath.ComputeFocusDamageMultiplier(heavyCore, true);
            AssertNear(heavyDrainMult, 0.55f, 0.001f, "Heavy Core Focus damage mult 0.55x");
            var heavyAbs = ShieldMath.ComputeAbsorption(heavyCore.MaxHp, 3000f, false, false, 0.25f, 0.30f, false, frontBoostMult: heavyDrainMult);
            AssertNear(heavyAbs.Absorbed, 1650f, 0.5f, "Heavy Core Focus absorbs 3000 raw as 1650 shield HP");
            AssertNear(heavyAbs.RemainingHp, 150f, 0.5f, "Heavy Core Focus remaining HP");
            Assert(!heavyAbs.Broke, "Heavy Core Focus must survive 3000 raw damage (~3272 eff HP)");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(heavyCore, true), 1.30f, 0.001f, "Heavy Core Focus +30% knockback");

            // Dedicated Bastion directional does not toggle Focus Mode
            Assert(!bastion.SupportsFocusMode, "Bastion Small SupportsFocusMode must be false");
            AssertNear(ShieldMath.ComputeFocusDamageMultiplier(bastion, true), 1.0f, 0.001f, "Bastion unaffected by focus flag");
        }

        private static void TestFocusModePowerAndCrushDepth()
        {
            ShieldDefinitions.EnsureLoaded();
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");

            // Base Core: 1,200 kW (360) -> 960 kW (Focus 0.80x)
            float core360Kw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: false);
            float coreFocusKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: true);
            AssertNear(core360Kw, 1200f, 0.5f, "Base Core 360 sustain 1200 kW");
            AssertNear(coreFocusKw, 960f, 0.5f, "Base Core Focus sustain 960 kW");

            // Heavy Core: 2,400 kW (360) -> 1,920 kW (Focus 0.80x)
            float heavy360Kw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: false);
            float heavyFocusKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: true);
            AssertNear(heavy360Kw, 2400f, 0.5f, "Heavy Core 360 sustain 2400 kW");
            AssertNear(heavyFocusKw, 1920f, 0.5f, "Heavy Core Focus sustain 1920 kW");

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

            // Two-tier progression: Heavy Core has 2x HP, 2x sustain kW, higher regen, stronger crush buffer, and EMP hardening
            AssertNear(baseCore.MaxHp, 900f, 0.5f, "Base Core MaxHp = 900");
            AssertNear(baseCore.RechargeRate, 75f, 0.5f, "Base Core RechargeRate = 75");
            AssertNear(baseCore.IdlePowerConsumptionKw, 1200f, 0.5f, "Base Core IdlePower = 1200 kW");
            AssertNear(baseCore.MaxRechargePowerKw, 1600f, 0.5f, "Base Core MaxRechargePower = 1600 kW");
            AssertNear(baseCore.CrushDrainPerSecAtMaxDepth, 75f, 0.5f, "Base Core CrushDrain = 75 HP/s");

            AssertNear(heavyCore.MaxHp, 1800f, 0.5f, "Heavy Core MaxHp = 1800");
            AssertNear(heavyCore.RechargeRate, 130f, 0.5f, "Heavy Core RechargeRate = 130");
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

            // Aiming (IsAimProjecting=true): absorbs hits, burns normal idle drain, bit 9 = 1
            buckler.IsAimProjecting = true;
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(buckler), "Aiming Aegis-IV must absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(buckler), bucklerDef.IdleBatteryDrainPerSec, 1e-4f, "Aiming Aegis-IV idle drain");
            ushort flagsAiming = buckler.PackStateFlags();
            Assert((flagsAiming & (1 << 9)) != 0, "Bit 9 must be set when IsAimProjecting=true");

            // MP sync round-trip restores IsAimProjecting cleanly (both true and false)
            var rx = new ShieldRuntimeState(null!, bucklerDef);
            rx.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, flagsAiming, 35f, 0f, 0f, -1f, 1.0f);
            Assert(rx.IsAimProjecting, "Synced client must restore IsAimProjecting=true from bit 9");
            rx.ApplySyncedState(buckler.CurrentHp, buckler.MaxHp, flagsRetracted, 35f, 0f, 0f, -1f, 1.0f);
            Assert(!rx.IsAimProjecting, "Synced client must clear IsAimProjecting=false when bit 9 is 0");

            // Prosthetic arm matches the exact same idle-drain-zero & aim-gate rules
            var prost = new ShieldRuntimeState(null!, prostDef) { IsEnabled = true, HasPower = true, IsAimProjecting = false };
            Assert(!PersonalShieldManager.CanAbsorbPersonalHit(prost), "Retracted Aegis-Link must not absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(prost), 0f, 1e-4f, "Retracted Aegis-Link idle drain must be 0");
            prost.IsAimProjecting = true;
            Assert(PersonalShieldManager.CanAbsorbPersonalHit(prost), "Aiming Aegis-Link must absorb hits");
            AssertNear(PersonalShieldManager.ComputePersonalIdleDrainPerSec(prost), prostDef.IdleBatteryDrainPerSec, 1e-4f, "Aiming Aegis-Link idle drain");
        }

        private static void TestBug8ConformalEllipseArcAlwaysOutsideSubmarine()
        {
            // Elongated submarine hull (semi-axes 1660 x 360) + 140 px outer shield envelope => rx=1800, ry=500
            Vector2 center = new Vector2(500f, -200f);
            const float hullRx = 1660f;
            const float hullRy = 360f;
            const float envRx = 1800f;
            const float envRy = 500f;

            // Exact cardinal radii
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 0f), envRx, 0.05f, "Ellipse radius @ 0 deg");
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 90f), envRy, 0.05f, "Ellipse radius @ 90 deg");
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 180f), envRx, 0.05f, "Ellipse radius @ 180 deg");
            AssertNear(ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 270f), envRy, 0.05f, "Ellipse radius @ 270 deg");

            // Sweep all four 110-deg Focus arcs (facing +/- 55 deg)
            float[] facings = { 0f, 90f, 180f, 270f };
            const int samples = 24;
            foreach (float facing in facings)
            {
                for (int s = 0; s <= samples; s++)
                {
                    float theta = facing - 55f + (110f * s / samples);
                    Vector2 p = ShieldMath.SampleEllipsePoint(center, envRx, envRy, theta);

                    // Must lie strictly on the outer envelope ellipse
                    float nx = (p.X - center.X) / envRx;
                    float ny = (p.Y - center.Y) / envRy;
                    AssertNear(nx * nx + ny * ny, 1.0f, 0.005f, $"Sample on outer ellipse @ {theta:F1} deg");

                    // Must NEVER cut inside the submarine hull ellipse
                    Assert(!ShieldMath.IsPointInsideEllipse(p, center, hullRx, hullRy),
                        $"Conformal Focus arc @ {theta:F1} deg cut inside submarine hull ({p.X - center.X:F1}, {p.Y - center.Y:F1})");

                    // Dorsal/ventral Focus arcs must stay strictly outside roof/keel y = +/-360
                    // (old circular bug dropped to 500 * sin(35 deg) = 286.8 < 360!)
                    if (Math.Abs(facing - 90f) < 0.1f || Math.Abs(facing - 270f) < 0.1f)
                    {
                        Assert(Math.Abs(p.Y - center.Y) > hullRy + 10f,
                            $"Dorsal/ventral Focus arc @ {theta:F1} deg must clear hull roof/keel {hullRy} (got |dy|={Math.Abs(p.Y - center.Y):F1})");
                    }
                }
            }

            // Bow Focus arc edge (+/-55 deg) must conform tightly to hull (~599 px) instead of old 1800 px circle floating in empty ocean
            float bowEdgeRadius = ShieldMath.ComputeEllipseRadiusAtAngle(envRx, envRy, 55f);
            Assert(bowEdgeRadius < 700f && bowEdgeRadius > 550f,
                $"Bow Focus arc edge at 55 deg must conform near ~599 px, got {bowEdgeRadius:F1}");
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
                (ShieldDefinitions.SettingOuterEnvelopePaddingPx, 140, 40, 300, 10),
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
            AssertNear(nonFinite.OuterEnvelopePaddingPx, 40f, 1e-4f, "Low OuterEnvelopePaddingPx clamps to 40");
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
            AssertNear(clampedHigh.OuterEnvelopePaddingPx, 300f, 1e-4f, "High OuterEnvelopePaddingPx clamps to 300");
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
                        RechargePctQuant = 65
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
                        RechargePctQuant = 100
                    }
                });
                var batchOut = RoundTrip(batchIn);
                AegisShieldStateRecord[] outEntries = batchOut.Entries ?? Array.Empty<AegisShieldStateRecord>();
                Assert(outEntries.Length == 2, "StateBatch entry count round-trip");
                Assert(outEntries[0].ItemId == 412 && outEntries[0].Flags == 0x0315 && outEntries[0].CapPctQuant == 84,
                    "StateBatch[0] fields round-trip");
                AssertNear(outEntries[0].Hp, 875.5f, 0.01f, "StateBatch[0] Hp");
                Assert(outEntries[1].ItemId == 999 && outEntries[1].CapPctQuant == 255 && outEntries[1].AngleQuant == 113,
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
                ShieldDefinitions.IdAegisProsthetic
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
                Assert(ordered.Count == 5, $"Expected 5 console targets, got {ordered.Count}");
                Assert(ordered[0].Item.ID == 10, "Order[0] must be Aegis-360 Core (ID 10)");
                Assert(ordered[1].Item.ID == 30, "Order[1] must be Aegis-720 Heavy Core (ID 30)");
                Assert(ordered[2].Item.ID == 20, "Order[2] must be Directional Emitter (ID 20, lower ID first)");
                Assert(ordered[3].Item.ID == 40, "Order[3] must be Directional Retrofit (ID 40, higher ID second)");
                Assert(ordered[4].Item.ID == 50, "Order[4] must be Breach-Seal (ID 50)");

                // All-Grid SetFixedMode (targetItemId=0) toggles all SupportsFixedMode targets only
                bool lockedAll = mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, targetItemId: 0);
                Assert(lockedAll, "Console All-Grid SetFixedMode(1) must return true when directional shields exist");
                Assert(emitterState.FixedMode && retrofitState.FixedMode, "Both directional emitters must enter FixedMode");
                Assert(!coreState.FixedMode && !phaseState.FixedMode && !breachState.FixedMode,
                    "Non-fixed-mode shields must not have FixedMode enabled");

                bool unlockedAll = mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 0f, targetItemId: 0);
                Assert(unlockedAll, "Console All-Grid SetFixedMode(0) must return true");
                Assert(!emitterState.FixedMode && !retrofitState.FixedMode, "Both directional emitters must exit FixedMode");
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

                // 1. Per-unit SetEnabled affects ONLY emitterItem
                Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, emitterItem.ID), "Per-unit SetEnabled on emitter must succeed");
                Assert(emitterState.IsEnabled, "Targeted emitter must be enabled");
                Assert(!coreState.IsEnabled && !phaseState.IsEnabled && !retrofitState.IsEnabled && breachState.IsEnabled,
                    "Non-targeted shields must remain unchanged by per-unit SetEnabled");

                // 2. Per-unit SetFixedMode affects ONLY emitterItem and rejects unsupported coreItem
                Assert(RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, emitterItem.ID), "Per-unit SetFixedMode on emitter must succeed");
                Assert(emitterState.FixedMode && !retrofitState.FixedMode, "Only targeted emitter should have FixedMode=true");
                Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, coreItem.ID), "SetFixedMode on 360 core must return false");

                // 3. Per-unit SetFacingAngle affects ONLY coreItem
                Assert(RunConsoleOp(ShieldControlOp.SetFacingAngle, 215f, coreItem.ID), "Per-unit SetFacingAngle on core must succeed");
                AssertNear(coreState.FacingAngleDeg, 215f, 0.01f, "Targeted core angle updated to 215");
                AssertNear(emitterState.FacingAngleDeg, 90f, 0.01f, "Untargeted emitter angle unchanged");
                AssertNear(phaseState.FacingAngleDeg, 0f, 0.01f, "Untargeted phase core angle unchanged");

                // 4. Per-unit SetFocusMode affects ONLY phaseItem
                Assert(RunConsoleOp(ShieldControlOp.SetFocusMode, 1f, phaseItem.ID), "Per-unit SetFocusMode on phase core must succeed");
                Assert(phaseState.FocusMode && !coreState.FocusMode, "Only targeted phase core should have FocusMode=true");

                // 5. Per-unit SetRechargeRate affects ONLY coreItem
                Assert(RunConsoleOp(ShieldControlOp.SetRechargeRate, 0.35f, coreItem.ID), "Per-unit SetRechargeRate on core must succeed");
                AssertNear(coreState.RechargeRatePct, 0.35f, 0.001f, "Targeted core recharge rate updated");
                AssertNear(phaseState.RechargeRatePct, 0.60f, 0.001f, "Untargeted phase core recharge rate unchanged");

                // 6. Out-of-grid TargetItemId rejection (foreign submarine shield & unknown ID)
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, foreignCoreItem.ID),
                    "Console must reject TargetItemId belonging to another submarine");
                Assert(!foreignState.IsEnabled, "Foreign submarine shield must remain disabled");
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, 65000),
                    "Console must reject unknown TargetItemId");

                // 7. Explicit linkedTo scoping rejects unlinked shields even on the same submarine
                consoleA.linkedTo.Add(coreItem);
                Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, emitterItem.ID),
                    "Explicitly linked console must reject unlinked shield on the same submarine");
                Assert(emitterState.IsEnabled, "Unlinked emitter must remain unchanged when rejected");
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
    }
}

using System;
using System.Collections.Generic;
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

            return new TestSummary(passed, failed, logs);
        }

        public static void RunAndPrint()
        {
            var summary = RunAll();
            DebugConsole.NewMessage("=== Aegis Energy Shields Self-Test Suite ===", Color.Cyan);
            for (int i = 0; i < summary.Logs.Count; i++)
            {
                string line = summary.Logs[i];
                Color c = line.StartsWith("[PASS]", StringComparison.Ordinal) ? Color.LightGreen : Color.OrangeRed;
                DebugConsole.NewMessage(line, c);
            }

            Color totalColor = summary.Failed == 0 ? Color.LightGreen : Color.Red;
            DebugConsole.NewMessage(
                $"=== Result: {summary.Passed} passed, {summary.Failed} failed ===",
                totalColor);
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
    }
}

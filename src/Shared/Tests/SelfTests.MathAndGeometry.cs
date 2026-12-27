using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    public static partial class SelfTests
    {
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

        private static void TestDiagramBearingConversion()
        {
            // Screen coordinates: +X right, +Y down -> World bearings: 0 bow/right, 90 dorsal/up, 180 stern/left, 270 ventral/down
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(1f, 0f)), 0f, 0.01f, "(1,0) -> 0 deg bow");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(0f, -1f)), 90f, 0.01f, "(0,-1) -> 90 deg dorsal/up");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(-1f, 0f)), 180f, 0.01f, "(-1,0) -> 180 deg stern");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(0f, 1f)), 270f, 0.01f, "(0,1) -> 270 deg ventral/down");
            AssertNear(ShieldMath.ScreenDeltaToWorldBearingDeg(new Vector2(1f, -1f)), 45f, 0.01f, "(1,-1) -> 45 deg dorsal-bow");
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
            var teamField = typeof(Character).GetField("teamID", TestInstFlags);
            var deadField = typeof(Character).GetField("isDead", TestInstFlags);
            Assert(teamField != null && deadField != null, "Character.teamID and Character.isDead fields must exist");

            Assert(!SubmarineShieldManager.IsHostileToTeam(CreateTestCharacter(CharacterTeamType.Team1, false), CharacterTeamType.Team1),
                "Same-team crew must NEVER be repelled");
            Assert(!SubmarineShieldManager.IsHostileToTeam(CreateTestCharacter(CharacterTeamType.FriendlyNPC, false), CharacterTeamType.Team1),
                "Friendly NPC must NEVER be repelled by player sub");
            Assert(SubmarineShieldManager.IsHostileToTeam(CreateTestCharacter(CharacterTeamType.Team2, false), CharacterTeamType.Team1),
                "Hostile pirate human (Team2) MUST be repelled");
            Assert(SubmarineShieldManager.IsHostileToTeam(CreateTestCharacter(CharacterTeamType.None, false), CharacterTeamType.Team1),
                "Hostile Europa monster (None) MUST be repelled");
            Assert(!SubmarineShieldManager.IsHostileToTeam(CreateTestCharacter(CharacterTeamType.None, true), CharacterTeamType.Team1),
                "Dead monster corpse must NOT be repelled or drain shield HP");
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

        private static void TestResolveTurretArcAndHullSafeCorridor()
        {
            // 1. ResolveTurretArc (Option A edge-clamping: keeps full arc width inside [corridorCenter - sweep/2, corridorCenter + sweep/2])
            // Dorsal coilgun (mc=90, ms=180 -> legal [0, 180], small addon arc=75):
            // Aimed straight up (90 deg) -> centered at 90 deg, full 75 deg span [52.5..127.5]
            ShieldMath.ResolveTurretArc(90f, 90f, 180f, 75f, out float cMid, out float aMid);
            AssertNear(cMid, 90f, 0.01f, "Dorsal mid bearing unchanged");
            AssertNear(aMid, 75f, 0.01f, "Dorsal mid preserves full 75 deg arc");

            // Aimed horizontally right at 0 deg (exact AegisProvingGround coilgun_dorsal stop!) -> slides to 37.5 deg so [0..75] NEVER dips < 0 deg
            ShieldMath.ResolveTurretArc(0f, 90f, 180f, 75f, out float cBow, out float aBow);
            AssertNear(cBow, 37.5f, 0.01f, "Dorsal 0 deg bow stop slides arc center to 37.5 deg");
            AssertNear(aBow, 75f, 0.01f, "Dorsal 0 deg bow stop keeps full 75 deg arc");
            Assert(ShieldMath.IsAngleInArc(0f, cBow, aBow), "Barrel direction 0 deg stays covered at lower arc edge");
            Assert(!ShieldMath.IsAngleInArc(355f, cBow, aBow), "Interior hull angle -5 deg (355 deg) strictly excluded");

            // Aimed horizontally left at 180 deg -> slides to 142.5 deg so [105..180] NEVER dips > 180 deg
            ShieldMath.ResolveTurretArc(180f, 90f, 180f, 75f, out float cStern, out float aStern);
            AssertNear(cStern, 142.5f, 0.01f, "Dorsal 180 deg stern stop slides arc center to 142.5 deg");
            AssertNear(aStern, 75f, 0.01f, "Dorsal 180 deg stern stop keeps full 75 deg arc");
            Assert(!ShieldMath.IsAngleInArc(185f, cStern, aStern), "Interior hull angle 185 deg strictly excluded");

            // Ventral flak cannon (mc=270, ms=180 -> legal [180, 360], large addon arc=90) aimed horizontally at 180 deg -> slides to 225 deg
            ShieldMath.ResolveTurretArc(180f, 270f, 180f, 90f, out float cVentral, out float aVentral);
            AssertNear(cVentral, 225f, 0.01f, "Ventral 180 deg stop slides large 90 deg arc center to 225 deg");
            AssertNear(aVentral, 90f, 0.01f, "Ventral 180 deg stop keeps full 90 deg arc");
            Assert(!ShieldMath.IsAngleInArc(175f, cVentral, aVentral), "Ventral interior angle 175 deg strictly excluded");

            // Bow wraparound turret (mc=0, ms=180 -> legal [270..360) U [0..90], arc=75) aimed at 280 deg -> slides to 307.5 deg
            ShieldMath.ResolveTurretArc(280f, 0f, 180f, 75f, out float cWrap, out float aWrap);
            AssertNear(cWrap, 307.5f, 0.01f, "Bow wraparound 280 deg slides cleanly to 307.5 deg");
            AssertNear(aWrap, 75f, 0.01f, "Bow wraparound preserves full 75 deg arc");

            // Narrow recessed mount (Orca 102.25 deg with Heavy 105 deg emitter -> effective arc clamps to 102.25 deg, locked at center)
            ShieldMath.ResolveTurretArc(10f, 38.945f, 102.25f, 105f, out float cRec, out float aRec);
            AssertNear(cRec, 38.945f, 0.02f, "Narrow recessed mount locks arc center at corridor center");
            AssertNear(aRec, 102.25f, 0.02f, "Narrow recessed mount clamps effective arc to corridor sweep");

            // Non-finite sanitization
            ShieldMath.ResolveTurretArc(float.NaN, 90f, float.PositiveInfinity, float.NaN, out float cNan, out float aNan);
            Assert(float.IsFinite(cNan) && float.IsFinite(aNan) && aNan >= 5f,
                $"Non-finite ResolveTurretArc inputs produce finite result ({cNan}, {aNan})");

            // 2. ComputeHullSafeAngularCorridor — exact no-op on flat vanilla roof (AegisProvingGround layout)
            // Hull rect in Barotrauma sub-local coords (+Y up): X=-400..1200, top Y=276, height=256 (bottom Y=20)
            ReadOnlySpan<Rectangle> flatRoofHulls = stackalloc Rectangle[]
            {
                new Rectangle(-400, 276, 832, 256),
                new Rectangle(432, 276, 768, 256)
            };
            ShieldMath.ComputeHullSafeAngularCorridor(
                originSubLocal: new Vector2(163f, 417f),
                innerRadiusPx: 286f,
                outerRadiusPx: 338f,
                mountCenterDeg: 90f,
                mountSweepDeg: 180f,
                hullRectsSubLocal: flatRoofHulls,
                out float flatCenter,
                out float flatSweep);
            AssertNear(flatCenter, 90f, 0.01f, "Vanilla flat-roof corridor center unchanged (no-op)");
            AssertNear(flatSweep, 180f, 0.01f, "Vanilla flat-roof corridor sweep unchanged (no-op)");

            // 3. Protruding conning tower on the bow side (custom workshop sub with overly wide 180 deg limits):
            // Tower spans X=[180..420], Y=[276..560] -> Barotrauma Rectangle(180, 560, 240, 284)
            ReadOnlySpan<Rectangle> conningTowerHulls = stackalloc Rectangle[]
            {
                new Rectangle(-400, 276, 832, 256),
                new Rectangle(180, 560, 240, 284)
            };
            Vector2 turretLocal = new Vector2(0f, 396f);
            ShieldMath.ComputeHullSafeAngularCorridor(
                turretLocal,
                innerRadiusPx: 286f,
                outerRadiusPx: 338f,
                mountCenterDeg: 90f,
                mountSweepDeg: 180f,
                hullRectsSubLocal: conningTowerHulls,
                out float towerCenter,
                out float towerSweep);
            Assert(towerSweep < 160f && towerSweep >= 100f,
                $"Protruding conning tower must narrow corridor cleanly (got sweep={towerSweep:F1})");
            Assert(towerCenter > 95f,
                $"Safe corridor center must shift away from bow conning tower toward stern (got center={towerCenter:F1})");

            // Aiming straight into the bow conning tower (0 deg) resolves strictly outside the tower rect!
            ShieldMath.ResolveTurretArc(0f, towerCenter, towerSweep, 75f, out float safeAimCenter, out float safeAimArc);
            float halfSafeArc = safeAimArc * 0.5f;
            for (int s = 0; s <= 24; s++)
            {
                float deg = safeAimCenter - halfSafeArc + (safeAimArc * s / 24f);
                Vector2 dir = ShieldMath.AngleDegToVector(deg);
                foreach (float r in new[] { 286f, 320f, 338f })
                {
                    Vector2 pt = turretLocal + dir * r;
                    bool inTower = pt.X >= 180f && pt.X <= 420f && pt.Y >= 276f && pt.Y <= 560f;
                    bool inRoofHull = pt.X >= -400f && pt.X <= 432f && pt.Y >= 20f && pt.Y <= 276f;
                    Assert(!inTower && !inRoofHull,
                        $"Resolved hull-safe arc sample @ {deg:F1} deg (r={r}) must never penetrate conning tower or roof hull (pt={pt})");
                }
            }

            // 4. Fixed EVA retrofit bolted adjacent to an L-shaped protruding stern bulkhead (X=[-420..-180], Y=[276..600])
            ReadOnlySpan<Rectangle> stepHulls = stackalloc Rectangle[]
            {
                new Rectangle(-420, 600, 240, 324)
            };
            ShieldMath.ComputeHullSafeAngularCorridor(
                originSubLocal: new Vector2(0f, 388f),
                innerRadiusPx: 266f,
                outerRadiusPx: 318f,
                mountCenterDeg: 90f,
                mountSweepDeg: 90f,
                hullRectsSubLocal: stepHulls,
                out float retCenter,
                out float retSweep);
            Assert(retSweep < 89f && retCenter < 90f,
                $"Fixed retrofit adjacent to stern wall trims stern flank cleanly (center={retCenter:F1}, sweep={retSweep:F1})");

            // 5. Pathological mountCenterDeg overhang fallback + empty/NaN guards
            ReadOnlySpan<Rectangle> overheadBlock = stackalloc Rectangle[]
            {
                new Rectangle(-60, 760, 120, 120) // directly overhead at y=[640..760], X=[-60..60]
            };
            ShieldMath.ComputeHullSafeAngularCorridor(
                originSubLocal: new Vector2(0f, 396f),
                innerRadiusPx: 286f,
                outerRadiusPx: 338f,
                mountCenterDeg: 90f,
                mountSweepDeg: 180f,
                hullRectsSubLocal: overheadBlock,
                out float ovCenter,
                out float ovSweep);
            Assert(ovSweep >= 60f && ovSweep < 100f && Math.Abs(ShieldMath.DeltaAngleDeg(ovCenter, 90f)) > 20f,
                $"Overhead center blockage falls back to widest clear side corridor (center={ovCenter:F1}, sweep={ovSweep:F1})");

            ShieldMath.ComputeHullSafeAngularCorridor(
                new Vector2(float.NaN, 0f), 286f, 338f, 90f, 180f, conningTowerHulls,
                out float nanCorC, out float nanCorS);
            AssertNear(nanCorC, 90f, 0.01f, "NaN origin safely returns original center");
            AssertNear(nanCorS, 180f, 0.01f, "NaN origin safely returns original sweep");
        }
    }
}

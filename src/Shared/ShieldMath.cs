using System;
using FarseerPhysics;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Pure result struct for shield damage absorption and overflow bleed-through.
    /// </summary>
    public readonly struct AbsorptionResult
    {
        /// <summary>Amount of Shield HP actually removed from the shield pool.</summary>
        public readonly float Absorbed;

        /// <summary>Remaining Shield HP after absorption (clamped &gt;= 0).</summary>
        public readonly float RemainingHp;

        /// <summary>
        /// Fraction of incoming attack that bleeds through to the target [0, 1].
        /// 0 = 100% absorbed; 1 = shield was already depleted or absorbed nothing;
        /// (0, 1) = shield broke mid-hit and excess damage overflows proportionally.
        /// </summary>
        public readonly float OverflowRatio;

        /// <summary>True if the shield transitioned from &gt; 0 HP to 0 HP on this hit.</summary>
        public readonly bool Broke;

        /// <summary>Effective damage presented to the shield pool after multipliers.</summary>
        public readonly float EffectiveDamage;

        public AbsorptionResult(float absorbed, float remainingHp, float overflowRatio, bool broke, float effectiveDamage)
        {
            Absorbed = absorbed;
            RemainingHp = remainingHp;
            OverflowRatio = overflowRatio;
            Broke = broke;
            EffectiveDamage = effectiveDamage;
        }
    }

    /// <summary>
    /// Pure result struct for deterministic shield timer &amp; recharge stepping.
    /// </summary>
    public readonly struct ShieldStepResult
    {
        public readonly float NewHp;
        public readonly float NewDelayTimer;
        public readonly float NewLockoutTimer;
        public readonly float NewEmpLockoutTimer;
        public readonly float HpRestored;
        public readonly bool JustRechargedFull;

        public ShieldStepResult(
            float newHp,
            float newDelayTimer,
            float newLockoutTimer,
            float newEmpLockoutTimer,
            float hpRestored,
            bool justRechargedFull)
        {
            NewHp = newHp;
            NewDelayTimer = newDelayTimer;
            NewLockoutTimer = newLockoutTimer;
            NewEmpLockoutTimer = newEmpLockoutTimer;
            HpRestored = hpRestored;
            JustRechargedFull = justRechargedFull;
        }
    }

    /// <summary>
    /// Pure static, allocation-free math, geometry, absorption, and state-stepping functions
    /// shared across Personal Shields, Sanctuary Domes, Submarine Shields, and <see cref="SelfTests"/>.
    /// </summary>
    public static class ShieldMath
    {
        public const float DegToRad = (float)(Math.PI / 180.0);
        public const float RadToDeg = (float)(180.0 / Math.PI);
        private const float Epsilon = 1e-5f;

        /// <summary>Normalizes any angle in degrees into [0, 360).</summary>
        public static float NormalizeAngleDeg(float deg)
        {
            if (float.IsNaN(deg) || float.IsInfinity(deg)) { return 0f; }
            float m = deg % 360f;
            if (m < 0f) { m += 360f; }
            if (m >= 360f) { m -= 360f; }
            return m;
        }

        /// <summary>Signed shortest angular difference (aDeg - bDeg) in [-180, 180].</summary>
        public static float DeltaAngleDeg(float aDeg, float bDeg)
        {
            float d = NormalizeAngleDeg(aDeg - bDeg);
            if (d > 180f) { d -= 360f; }
            return d;
        }

        /// <summary>
        /// Returns true if <paramref name="testAngleDeg"/> falls within <paramref name="arcWidthDeg"/>
        /// centered on <paramref name="facingAngleDeg"/> (handles 0/360 wraparound seamlessly).
        /// </summary>
        public static bool IsAngleInArc(float testAngleDeg, float facingAngleDeg, float arcWidthDeg)
        {
            if (arcWidthDeg <= 0f) { return false; }
            if (arcWidthDeg >= 360f) { return true; }
            float halfArc = arcWidthDeg * 0.5f;
            return Math.Abs(DeltaAngleDeg(testAngleDeg, facingAngleDeg)) <= halfArc + 1e-4f;
        }

        /// <summary>Converts a 2D direction vector into degrees [0, 360) using Barotrauma world coords (+X right, +Y up).</summary>
        public static float VectorToAngleDeg(Vector2 dir)
        {
            if (dir.LengthSquared() < Epsilon * Epsilon) { return 0f; }
            return NormalizeAngleDeg((float)Math.Atan2(dir.Y, dir.X) * RadToDeg);
        }

        /// <summary>Converts degrees into a unit 2D vector.</summary>
        public static Vector2 AngleDegToVector(float deg)
        {
            float rad = deg * DegToRad;
            return new Vector2((float)Math.Cos(rad), (float)Math.Sin(rad));
        }

        /// <summary>
        /// Computes the outer shield ellipse surrounding a submarine or outpost hull,
        /// circumscribing its convex hull vertices so corner rooms/turrets stay inside the envelope
        /// and expanding by <paramref name="paddingPx"/> (default ~140 px).
        /// </summary>
        public static bool TryGetSubmarineEnvelope(
            Submarine? sub,
            float paddingPx,
            out Vector2 centerWorld,
            out float rx,
            out float ry,
            bool useDrawPosition = false)
        {
            if (sub == null || sub.Removed || sub.SubBody == null)
            {
                centerWorld = Vector2.Zero;
                rx = 0f;
                ry = 0f;
                return false;
            }

            Rectangle borders = sub.Borders;
            if (borders.Width <= 0 || borders.Height <= 0)
            {
                centerWorld = Vector2.Zero;
                rx = 0f;
                ry = 0f;
                return false;
            }

            // In Barotrauma, Submarine.Borders is in sub-local coordinates (+X right, +Y up):
            // X = minX, Y = maxY (top), Width = maxX - minX, Height = maxY - minY.
            float localCenterX = borders.X + borders.Width * 0.5f;
            float localCenterY = borders.Y - borders.Height * 0.5f;
            Vector2 subOrigin = useDrawPosition ? (sub.DrawPosition + sub.HiddenSubPosition) : sub.WorldPosition;
            centerWorld = subOrigin + new Vector2(localCenterX, localCenterY);

            float halfW = Math.Max(64f, borders.Width * 0.5f);
            float halfH = Math.Max(48f, borders.Height * 0.5f);

            // Scale base ellipse minimally to circumscribe actual convex hull corners (HullVertices are in sub-local sim units)
            float cornerScale = 1.0f;
            var hullVerts = sub.SubBody.HullVertices;
            if (hullVerts != null && hullVerts.Count > 0)
            {
                float maxR2 = 1.0f;
                for (int i = 0; i < hullVerts.Count; i++)
                {
                    Vector2 disp = ConvertUnits.ToDisplayUnits(hullVerts[i]);
                    float nx = (disp.X - localCenterX) / halfW;
                    float ny = (disp.Y - localCenterY) / halfH;
                    float r2 = nx * nx + ny * ny;
                    if (r2 > maxR2) { maxR2 = r2; }
                }
                cornerScale = Math.Clamp(MathF.Sqrt(maxR2), 1.0f, 1.42f);
            }

            float pad = Math.Max(16f, paddingPx);
            rx = halfW * cornerScale + pad;
            ry = halfH * cornerScale + pad;
            return true;
        }

        /// <summary>
        /// Exact polar radius on an axis-aligned ellipse of semi-axes (<paramref name="rx"/>, <paramref name="ry"/>)
        /// at Barotrauma world bearing <paramref name="bearingDeg"/> (0 deg bow/+X, 90 deg dorsal/+Y, 180 deg stern/-X, 270 deg ventral/-Y).
        /// Shared single source of truth for conformal outer-ellipse arcs across world rendering, MiniMap diagram, and sonar overlays.
        /// </summary>
        public static float ComputeEllipseRadiusAtAngle(float rx, float ry, float bearingDeg)
        {
            float a = Math.Max(0f, rx);
            float b = Math.Max(0f, ry);
            if (a <= Epsilon || b <= Epsilon) { return 0f; }

            float rad = NormalizeAngleDeg(bearingDeg) * DegToRad;
            float c = MathF.Cos(rad);
            float s = MathF.Sin(rad);
            float denomSq = (b * c) * (b * c) + (a * s) * (a * s);
            return (a * b) / MathF.Sqrt(Math.Max(1e-6f, denomSq));
        }

        /// <summary>
        /// Samples a world-space point on an axis-aligned ellipse (<paramref name="center"/>, <paramref name="rx"/>, <paramref name="ry"/>)
        /// at polar world bearing <paramref name="bearingDeg"/> (+X right, +Y up).
        /// </summary>
        public static Vector2 SampleEllipsePoint(Vector2 center, float rx, float ry, float bearingDeg)
        {
            float r = ComputeEllipseRadiusAtAngle(rx, ry, bearingDeg);
            float rad = NormalizeAngleDeg(bearingDeg) * DegToRad;
            return new Vector2(center.X + r * MathF.Cos(rad), center.Y + r * MathF.Sin(rad));
        }

        /// <summary>
        /// Scales Sanctuary Dome wired kW and battery drain non-linearly with adjustable radius relative to 180 px:
        /// <c>clamp((max(60, radiusPx) / 180)^1.5, 0.45, 2.25)</c>.
        /// </summary>
        public static float ComputeDomeRadiusPowerScale(float radiusPx)
        {
            if (!float.IsFinite(radiusPx)) { return 1.0f; }
            float clampedRadius = Math.Max(60f, radiusPx);
            return Math.Clamp(MathF.Pow(clampedRadius / 180f, 1.5f), 0.45f, 2.25f);
        }

        /// <summary>Returns true if <paramref name="point"/> lies strictly inside or on the ellipse.</summary>
        public static bool IsPointInsideEllipse(Vector2 point, Vector2 center, float rx, float ry)
        {
            if (rx <= Epsilon || ry <= Epsilon) { return false; }
            float nx = (point.X - center.X) / rx;
            float ny = (point.Y - center.Y) / ry;
            return (nx * nx + ny * ny) <= 1.0f;
        }

        /// <summary>Returns true if <paramref name="point"/> lies inside or on the circle.</summary>
        public static bool IsPointInsideCircle(Vector2 point, Vector2 center, float radius)
        {
            if (radius <= Epsilon) { return false; }
            float dx = point.X - center.X;
            float dy = point.Y - center.Y;
            return (dx * dx + dy * dy) <= radius * radius;
        }

        /// <summary>
        /// Swept line-segment intersection against an axis-aligned ellipse.
        /// Finds the earliest entry intersection <paramref name="t"/> in [0, 1] along p0 -&gt; p1.
        /// If p0 is already inside and p1 exits, returns the boundary crossing t in [0, 1].
        /// </summary>
        public static bool TryIntersectSegmentEllipse(
            Vector2 p0,
            Vector2 p1,
            Vector2 center,
            float rx,
            float ry,
            out Vector2 hitWorldPos,
            out float t)
        {
            hitWorldPos = Vector2.Zero;
            t = 0f;
            if (rx <= Epsilon || ry <= Epsilon) { return false; }

            // Transform into normalized unit-circle coordinates
            float ox = (p0.X - center.X) / rx;
            float oy = (p0.Y - center.Y) / ry;
            float dx = (p1.X - p0.X) / rx;
            float dy = (p1.Y - p0.Y) / ry;

            float a = dx * dx + dy * dy;
            float b = 2f * (ox * dx + oy * dy);
            float c = ox * ox + oy * oy - 1f;

            if (a < 1e-10f)
            {
                // Degenerate zero-length segment: hit only if on boundary
                if (Math.Abs(c) <= 1e-3f)
                {
                    hitWorldPos = p0;
                    t = 0f;
                    return true;
                }
                return false;
            }

            float disc = b * b - 4f * a * c;
            if (disc < 0f) { return false; }

            float sqrtDisc = (float)Math.Sqrt(disc);
            float inv2A = 0.5f / a;
            float t0 = (-b - sqrtDisc) * inv2A;
            float t1 = (-b + sqrtDisc) * inv2A;

            if (t0 >= 0f && t0 <= 1f)
            {
                t = t0;
                hitWorldPos = p0 + (p1 - p0) * t;
                return true;
            }

            if (t1 >= 0f && t1 <= 1f)
            {
                t = t1;
                hitWorldPos = p0 + (p1 - p0) * t;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Hitscan ray intersection against an axis-aligned ellipse up to <paramref name="maxRange"/>.
        /// Returns normalized <paramref name="t"/> in [0, 1] along <paramref name="origin"/> -&gt; origin + unit(dir)*maxRange.
        /// </summary>
        public static bool TryIntersectRayEllipse(
            Vector2 origin,
            Vector2 dir,
            float maxRange,
            Vector2 center,
            float rx,
            float ry,
            out Vector2 hitWorldPos,
            out float t)
        {
            hitWorldPos = Vector2.Zero;
            t = 0f;
            if (!float.IsFinite(maxRange) || maxRange <= Epsilon) { return false; }
            float lenSq = dir.LengthSquared();
            if (!float.IsFinite(lenSq) || lenSq < 1e-10f) { return false; }
            Vector2 unitDir = dir / (float)Math.Sqrt(lenSq);
            Vector2 endPos = origin + unitDir * maxRange;
            return TryIntersectSegmentEllipse(origin, endPos, center, rx, ry, out hitWorldPos, out t);
        }

        /// <summary>
        /// Swept line-segment intersection against a circle (e.g., Sanctuary Dome 180 px radius).
        /// Returns earliest boundary intersection <paramref name="t"/> in [0, 1].
        /// </summary>
        public static bool TryIntersectSegmentCircle(
            Vector2 p0,
            Vector2 p1,
            Vector2 center,
            float radius,
            out Vector2 hitWorldPos,
            out float t)
        {
            return TryIntersectSegmentEllipse(p0, p1, center, radius, radius, out hitWorldPos, out t);
        }

        /// <summary>
        /// Hitscan ray intersection against a circle up to <paramref name="maxRange"/>.
        /// </summary>
        public static bool TryIntersectRayCircle(
            Vector2 origin,
            Vector2 dir,
            float maxRange,
            Vector2 center,
            float radius,
            out Vector2 hitWorldPos,
            out float t)
        {
            return TryIntersectRayEllipse(origin, dir, maxRange, center, radius, radius, out hitWorldPos, out t);
        }

        /// <summary>
        /// Evaluates the one-way outward friendly-fire rule for circular barriers (e.g., Sanctuary Deployable Domes).
        /// Returns true if the shot should pass through UNBLOCKED.
        /// </summary>
        public static bool IsOutwardFriendlyShot(
            Vector2 launchPos,
            Vector2 hitPos,
            Vector2 vel,
            Vector2 envCenter,
            bool isInsideOrigin,
            bool isFriendlyTeam)
        {
            return IsOutwardFriendlyShot(launchPos, hitPos, vel, envCenter, 1f, 1f, isInsideOrigin, isFriendlyTeam);
        }

        /// <summary>
        /// Evaluates the one-way outward friendly-fire rule for elliptical submarine envelopes and circular domes,
        /// using the true outward ellipse normal <c>((x-cx)/rx^2, (y-cy)/ry^2)</c> so turrets firing across
        /// elongated submarine spines are never falsely classified as inward hits.
        /// Returns true if the shot should pass through UNBLOCKED.
        /// </summary>
        public static bool IsOutwardFriendlyShot(
            Vector2 launchPos,
            Vector2 hitPos,
            Vector2 vel,
            Vector2 envCenter,
            float rx,
            float ry,
            bool isInsideOrigin,
            bool isFriendlyTeam)
        {
            if (!isFriendlyTeam) { return false; }

            float invRx2 = rx > Epsilon ? 1f / (rx * rx) : 1f;
            float invRy2 = ry > Epsilon ? 1f / (ry * ry) : 1f;

            Vector2 rel = hitPos - envCenter;
            if (rel.LengthSquared() < Epsilon * Epsilon)
            {
                rel = launchPos - envCenter;
            }
            Vector2 outward = new Vector2(rel.X * invRx2, rel.Y * invRy2);
            float dot = Vector2.Dot(vel, outward);

            // Friendly shots originating inside the envelope pass outward freely
            if (isInsideOrigin)
            {
                return dot >= -Epsilon;
            }

            // Friendly fire originating outside and traveling outward away from the envelope (grazing exit) passes
            Vector2 launchRel = launchPos - envCenter;
            Vector2 launchOutward = new Vector2(launchRel.X * invRx2, launchRel.Y * invRy2);
            return dot > Epsilon && Vector2.Dot(launchOutward, vel) > 0f;
        }

        /// <summary>
        /// Computes shield absorption, remaining HP, overflow bleed-through ratio, and collapse flag.
        /// Preserves anti-shield-gating overflow so lethal hits bleed excess damage through cleanly.
        /// </summary>
        public static AbsorptionResult ComputeAbsorption(
            float currentHp,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            float empMult,
            float energyMult,
            bool isUnderwater,
            float frontBoostMult = 1.0f)
        {
            float safeHp = float.IsFinite(currentHp) ? Math.Max(0f, currentHp) : 0f;
            if (!float.IsFinite(rawDamage) || rawDamage <= 0f)
            {
                return new AbsorptionResult(0f, safeHp, 0f, false, 0f);
            }

            if (safeHp <= Epsilon)
            {
                return new AbsorptionResult(0f, 0f, 1f, false, rawDamage);
            }

            float safeFront = float.IsFinite(frontBoostMult) ? Math.Max(0.1f, frontBoostMult) : 1.0f;
            float mult = safeFront;
            if (isEmp)
            {
                float safeEmp = float.IsFinite(empMult) ? Math.Max(0.05f, empMult) : 1.0f;
                mult *= safeEmp;
                if (isUnderwater) { mult *= 1.25f; }
            }
            else if (isEnergy)
            {
                float safeEnergy = float.IsFinite(energyMult) ? Math.Max(0.05f, energyMult) : 1.0f;
                mult *= safeEnergy;
                if (isUnderwater) { mult *= 1.15f; }
            }

            float effectiveDamage = rawDamage * mult;
            if (!float.IsFinite(effectiveDamage) || effectiveDamage <= Epsilon)
            {
                return new AbsorptionResult(0f, safeHp, 0f, false, 0f);
            }

            if (safeHp >= effectiveDamage)
            {
                float rem = safeHp - effectiveDamage;
                bool brokeExact = rem <= Epsilon;
                if (brokeExact) { rem = 0f; }
                return new AbsorptionResult(effectiveDamage, rem, 0f, brokeExact, effectiveDamage);
            }

            // Partial absorption: shield breaks and proportional overflow bleeds through
            float absorbed = safeHp;
            float overflowRatio = Math.Clamp((effectiveDamage - absorbed) / effectiveDamage, 0f, 1f);
            return new AbsorptionResult(absorbed, 0f, overflowRatio, true, effectiveDamage);
        }

        /// <summary>
        /// Deterministic shield timer and recharge stepper.
        /// Recharge only begins once delay, collapse lockout, and EMP lockout have all reached 0.
        /// <paramref name="availableEnergyHp"/> caps how much HP the power source (battery/capacitor) can supply this tick.
        /// </summary>
        public static ShieldStepResult StepRechargeState(
            float currentHp,
            float maxHp,
            float delayTimer,
            float lockoutTimer,
            float empLockoutTimer,
            float rechargeRate,
            float availableEnergyHp,
            float dt)
        {
            if (dt <= 0f || maxHp <= 0f)
            {
                return new ShieldStepResult(
                    Math.Clamp(currentHp, 0f, Math.Max(0f, maxHp)),
                    Math.Max(0f, delayTimer),
                    Math.Max(0f, lockoutTimer),
                    Math.Max(0f, empLockoutTimer),
                    0f,
                    false);
            }

            float clampedHp = Math.Clamp(currentHp, 0f, maxHp);
            float newDelay = Math.Max(0f, delayTimer - dt);
            float newLockout = Math.Max(0f, lockoutTimer - dt);
            float newEmpLockout = Math.Max(0f, empLockoutTimer - dt);

            if (newDelay > 0f || newLockout > 0f || newEmpLockout > 0f || clampedHp >= maxHp - Epsilon || rechargeRate <= 0f || availableEnergyHp <= 0f)
            {
                return new ShieldStepResult(clampedHp, newDelay, newLockout, newEmpLockout, 0f, false);
            }

            float desired = Math.Min(maxHp - clampedHp, rechargeRate * dt);
            float restored = Math.Min(desired, availableEnergyHp);
            float nextHp = Math.Min(maxHp, clampedHp + restored);
            bool justFull = (clampedHp < maxHp - Epsilon) && (nextHp >= maxHp - Epsilon);
            if (justFull) { nextHp = maxHp; }

            return new ShieldStepResult(nextHp, 0f, 0f, 0f, restored, justFull);
        }

        /// <summary>
        /// Computes exact dynamic submarine/outpost shield electrical load in kW.
        /// Guarantees 0 kW when disabled, models two-tier 360° Core sustain + combat recharge + Overcharge (+25%),
        /// Focus Mode sustain scaling (0.80x when focused), Breach-Seal standby vs active breach burst,
        /// and Shipyard efficiency upgrades.
        /// </summary>
        public static float ComputeSubmarinePowerDemandKw(
            ShieldDefinition def,
            bool isEnabled,
            bool isOperational,
            bool isRecharging,
            bool isCollapsed,
            bool isEmpDisrupted,
            bool overchargeMode,
            float rechargeRatePct,
            int sealedBreachCount,
            float globalPowerScale,
            int efficiencyUpgradeLevel,
            bool focusMode = false)
        {
            if (def == null || !isEnabled || isEmpDisrupted) { return 0f; }

            float upgradeStep = ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel;
            float effMult = Math.Max(0.4f, 1.0f - upgradeStep * Math.Max(0, efficiencyUpgradeLevel));
            float scale = Math.Max(0.1f, globalPowerScale) * effMult;
            float clampedRate = Math.Clamp(rechargeRatePct, 0f, 1f);

            float rawKw;
            if (def.Category == ShieldCategory.SubmarineBreachSeal)
            {
                if (isCollapsed && !isRecharging) { return 0f; }

                if (sealedBreachCount > 0 && isOperational)
                {
                    float minBurst = Math.Max(def.IdlePowerConsumptionKw, def.ActiveBurstPowerMinKw);
                    float maxBurst = Math.Max(minBurst, def.ActiveBurstPowerMaxKw);
                    float t = Math.Clamp((sealedBreachCount - 1) / 2f, 0f, 1f);
                    rawKw = minBurst + (maxBurst - minBurst) * t;
                }
                else
                {
                    rawKw = def.IdlePowerConsumptionKw;
                }

                if (isRecharging)
                {
                    rawKw = Math.Max(rawKw, def.IdlePowerConsumptionKw + def.MaxRechargePowerKw * clampedRate);
                }

                return rawKw * scale;
            }

            // Base 360, Heavy 360 (EMP-hardened), and Directional Arc emitters
            if (isCollapsed && !isRecharging) { return 0f; }

            float sustainKw = def.IdlePowerConsumptionKw;
            if (focusMode && def.SupportsFocusMode)
            {
                sustainKw *= Math.Max(0.1f, def.FocusPowerMultiplier);
            }

            rawKw = sustainKw;
            if (isRecharging)
            {
                rawKw += def.MaxRechargePowerKw * clampedRate;
            }

            if (overchargeMode && def.SupportsOvercharge)
            {
                rawKw *= 1.25f;
            }

            return rawKw * scale;
        }

        /// <summary>
        /// Returns effective angular coverage width in degrees, narrowing to <c>FocusArcWidthDeg</c>
        /// when Focus Mode is active on a Focus-capable 360 core.
        /// </summary>
        public static float ComputeEffectiveArcWidthDeg(ShieldDefinition def, bool focusMode)
        {
            if (def == null) { return 0f; }
            return (focusMode && def.SupportsFocusMode) ? def.FocusArcWidthDeg : def.ArcWidthDegrees;
        }

        /// <summary>
        /// Returns incoming damage drain multiplier for Focus Mode (0.55x on Base and Heavy 360° cores).
        /// </summary>
        public static float ComputeFocusDamageMultiplier(ShieldDefinition def, bool focusMode)
        {
            if (def == null) { return 1f; }
            return (focusMode && def.SupportsFocusMode) ? Math.Clamp(def.FocusDamageMultiplier, 0.1f, 2f) : 1f;
        }

        /// <summary>
        /// Returns melee repulsion knockback multiplier for Focus Mode (1.30x on Base and Heavy 360° cores).
        /// </summary>
        public static float ComputeFocusKnockbackMultiplier(ShieldDefinition def, bool focusMode)
        {
            if (def == null) { return 1f; }
            return (focusMode && def.SupportsFocusMode) ? (1f + Math.Max(0f, def.FocusKnockbackBonus)) : 1f;
        }

        /// <summary>
        /// Returns true only when a shield supports Crush-Depth buffering, is active/operational, AND is in full 360° mode
        /// (Focused Directional mode leaves flanks exposed and disables crush-depth protection).
        /// </summary>
        public static bool CanBufferCrushDepth(ShieldDefinition def, bool isEnabled, bool isOperational, bool focusMode)
        {
            return def != null && def.BufferCrushDepth && isEnabled && isOperational && !focusMode;
        }

        /// <summary>
        /// Converts a UI screen-space delta (X right, Y down) into Barotrauma world-space bearing degrees [0, 360)
        /// (0° bow/right, 90° dorsal/up, 180° stern/left, 270° ventral/down).
        /// </summary>
        public static float ScreenDeltaToWorldBearingDeg(Vector2 screenDelta)
        {
            return VectorToAngleDeg(new Vector2(screenDelta.X, -screenDelta.Y));
        }

        /// <summary>
        /// Splits combat recharge power spikes (load exceeding <paramref name="sustainKw"/>) onto a linked
        /// shield capacitor buffer without ever draining the capacitor below 0 kW-min.
        /// </summary>
        public static void ComputeCapacitorPeakAssist(
            float totalDemandKw,
            float sustainKw,
            float availableCapKwMin,
            float dt,
            out float gridKw,
            out float capDrainKwMin)
        {
            float total = Math.Max(0f, totalDemandKw);
            float sustain = Math.Max(0f, sustainKw);
            float spikeKw = Math.Max(0f, total - sustain);

            if (spikeKw <= Epsilon || availableCapKwMin <= Epsilon || dt <= 0f)
            {
                gridKw = total;
                capDrainKwMin = 0f;
                return;
            }

            float neededKwMin = spikeKw * (dt / 60f);
            float actualDrainKwMin = Math.Min(availableCapKwMin, neededKwMin);
            float assistedKw = actualDrainKwMin * (60f / dt);

            capDrainKwMin = actualDrainKwMin;
            gridKw = Math.Max(0f, total - assistedKw);
        }

        /// <summary>
        /// Returns how many seconds a capacitor bank of <paramref name="capacityKwMin"/> kW-min can sustain
        /// a continuous load of <paramref name="drawKw"/> kW: <c>(capacityKwMin * 60) / drawKw</c>.
        /// </summary>
        public static float ComputeCapacitorSustainSeconds(float capacityKwMin, float drawKw)
        {
            if (capacityKwMin <= 0f || drawKw <= Epsilon) { return 0f; }
            return (capacityKwMin * 60f) / drawKw;
        }

        /// <summary>
        /// Computes condition thermal wear over <paramref name="dt"/> seconds while a shield emitter is actively
        /// powered and operational. Always returns 0 when disabled or not operational.
        /// </summary>
        public static float ComputeActiveThermalWear(
            float activeWearPerSec,
            bool isEnabled,
            bool isOperational,
            bool overchargeMode,
            float overchargeWearPerSec,
            float dt)
        {
            if (!isEnabled || !isOperational || dt <= 0f) { return 0f; }
            float rate = Math.Max(0f, activeWearPerSec);
            if (overchargeMode)
            {
                rate += Math.Max(0f, overchargeWearPerSec);
            }
            return rate * dt;
        }
    }
}

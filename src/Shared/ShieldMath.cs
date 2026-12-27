using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
        public const float AegisStraightBarrierWingExtPx = 24f;
        public const float AegisStraightBarrierSpriteWidthPx = 64f;
        public const float AegisStraightBarrierSpriteHeightPx = 296f;

        // Heavy Bulwark body-anchored directional arc geometry for aegis_prosthetic_arm
        // (shared across renderer, mid-flight interception, melee/explosion ally cover, and self-tests)
        public const float ProstheticEmitterForwardOffsetPx = 4f;
        public const float ProstheticDefaultRadiusPx = 125f;

        // Combined submarine DR floors (prevents multiplicative Focus + Overcharge + Hardening invulnerability)
        public const float SubmarineMinKineticDamageMultiplier = 0.25f;
        public const float SubmarineMinEnergyEmpDamageMultiplier = 0.15f;
        public const float ProstheticArcCenterBackOffsetPx = 18f;
        public const float ProstheticArcInnerRatio = 0.76f;
        public const float ProstheticArcFeatherRatio = 0.11f;
        public const float ProstheticAllyShelterBehindMaxMult = 2.2f;
        private const float Epsilon = 1e-5f;

        private static bool IsFiniteVec(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

        private static bool TryNormalize(Vector2 v, out Vector2 unit, float minLenSq = 1e-8f)
        {
            if (!IsFiniteVec(v))
            {
                unit = Vector2.Zero;
                return false;
            }
            float lenSq = v.LengthSquared();
            if (!float.IsFinite(lenSq) || lenSq < minLenSq)
            {
                unit = Vector2.Zero;
                return false;
            }
            unit = MathF.Abs(lenSq - 1f) > 1e-4f ? (v / MathF.Sqrt(lenSq)) : v;
            return true;
        }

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
            if (!float.IsFinite(testAngleDeg) || !float.IsFinite(facingAngleDeg) || !float.IsFinite(arcWidthDeg) || arcWidthDeg <= 0f)
            {
                return false;
            }
            if (arcWidthDeg >= 360f) { return true; }
            float halfArc = arcWidthDeg * 0.5f;
            return Math.Abs(DeltaAngleDeg(testAngleDeg, facingAngleDeg)) <= halfArc + 1e-4f;
        }

        /// <summary>Converts a 2D direction vector into degrees [0, 360) using Barotrauma world coords (+X right, +Y up).</summary>
        public static float VectorToAngleDeg(Vector2 dir)
        {
            if (!IsFiniteVec(dir) || dir.LengthSquared() < Epsilon * Epsilon) { return 0f; }
            return NormalizeAngleDeg((float)Math.Atan2(dir.Y, dir.X) * RadToDeg);
        }

        /// <summary>Converts degrees into a unit 2D vector.</summary>
        public static Vector2 AngleDegToVector(float deg)
        {
            float rad = NormalizeAngleDeg(deg) * DegToRad;
            (float sin, float cos) = MathF.SinCos(rad);
            return new Vector2(cos, sin);
        }

        private static bool TryGetSubmarineBounds(
            Submarine? sub,
            bool useDrawPosition,
            out Vector2 subOrigin,
            out float localCenterX,
            out float localCenterY,
            out Vector2 centerWorld,
            out Rectangle borders)
        {
            if (sub == null || sub.Removed || sub.SubBody == null)
            {
                subOrigin = Vector2.Zero;
                localCenterX = 0f;
                localCenterY = 0f;
                centerWorld = Vector2.Zero;
                borders = default;
                return false;
            }

            borders = sub.Borders;
            if (borders.Width <= 0 || borders.Height <= 0)
            {
                subOrigin = Vector2.Zero;
                localCenterX = 0f;
                localCenterY = 0f;
                centerWorld = Vector2.Zero;
                return false;
            }

            // In Barotrauma, Submarine.Borders is in sub-local coordinates (+X right, +Y up):
            // X = minX, Y = maxY (top), Width = maxX - minX, Height = maxY - minY.
            localCenterX = borders.X + borders.Width * 0.5f;
            localCenterY = borders.Y - borders.Height * 0.5f;
            subOrigin = useDrawPosition ? (sub.DrawPosition + sub.HiddenSubPosition) : sub.WorldPosition;
            centerWorld = subOrigin + new Vector2(localCenterX, localCenterY);
            if (!IsFiniteVec(centerWorld))
            {
                subOrigin = Vector2.Zero;
                localCenterX = 0f;
                localCenterY = 0f;
                centerWorld = Vector2.Zero;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Computes a submarine's world-space hull center in O(1) without scanning <c>HullVertices</c>.
        /// </summary>
        public static bool TryGetSubmarineCenter(
            Submarine? sub,
            out Vector2 centerWorld,
            bool useDrawPosition = false)
        {
            return TryGetSubmarineBounds(sub, useDrawPosition, out _, out _, out _, out centerWorld, out _);
        }

        /// <summary>
        /// Computes the outer shield ellipse surrounding a submarine or outpost hull,
        /// circumscribing its convex hull vertices so corner rooms/turrets stay inside the envelope
        /// and expanding by <paramref name="paddingPx"/> (default ~50 px).
        /// </summary>
        public static bool TryGetSubmarineEnvelope(
            Submarine? sub,
            float paddingPx,
            out Vector2 centerWorld,
            out float rx,
            out float ry,
            bool useDrawPosition = false)
        {
            if (!TryGetSubmarineBounds(sub, useDrawPosition, out _, out float localCenterX, out float localCenterY, out centerWorld, out Rectangle borders))
            {
                rx = 0f;
                ry = 0f;
                return false;
            }

            float halfW = Math.Max(64f, borders.Width * 0.5f);
            float halfH = Math.Max(48f, borders.Height * 0.5f);

            // Scale base ellipse minimally to circumscribe actual convex hull corners (HullVertices are in sub-local sim units)
            float cornerScale = 1.0f;
            var hullVerts = sub!.SubBody.HullVertices;
            if (hullVerts != null && hullVerts.Count > 0)
            {
                float maxR2 = 1.0f;
                for (int i = 0; i < hullVerts.Count; i++)
                {
                    Vector2 disp = ConvertUnits.ToDisplayUnits(hullVerts[i]);
                    if (!IsFiniteVec(disp)) { continue; }
                    float nx = (disp.X - localCenterX) / halfW;
                    float ny = (disp.Y - localCenterY) / halfH;
                    float r2 = nx * nx + ny * ny;
                    if (float.IsFinite(r2) && r2 > maxR2) { maxR2 = r2; }
                }
                cornerScale = Math.Clamp(MathF.Sqrt(maxR2), 1.0f, 1.42f);
            }

            float pad = float.IsFinite(paddingPx) ? Math.Max(16f, paddingPx) : 50f;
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
            if (!float.IsFinite(rx) || !float.IsFinite(ry)) { return 0f; }
            float a = Math.Max(0f, rx);
            float b = Math.Max(0f, ry);
            if (a <= Epsilon || b <= Epsilon) { return 0f; }

            float rad = NormalizeAngleDeg(bearingDeg) * DegToRad;
            (float s, float c) = MathF.SinCos(rad);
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
        /// <c>clamp((max(60, radiusPx) / 180)^1.5, 0.70, 2.25)</c>.
        /// </summary>
        public static float ComputeDomeRadiusPowerScale(float radiusPx)
        {
            if (!float.IsFinite(radiusPx)) { return 1.0f; }
            float clampedRadius = Math.Max(60f, radiusPx);
            return Math.Clamp(MathF.Pow(clampedRadius / 180f, 1.5f), 0.70f, 2.25f);
        }

        /// <summary>Returns true if <paramref name="point"/> lies strictly inside or on the ellipse.</summary>
        public static bool IsPointInsideEllipse(Vector2 point, Vector2 center, float rx, float ry)
        {
            if (!IsFiniteVec(point) || !IsFiniteVec(center) || !float.IsFinite(rx) || !float.IsFinite(ry) || rx <= Epsilon || ry <= Epsilon)
            {
                return false;
            }
            float nx = (point.X - center.X) / rx;
            float ny = (point.Y - center.Y) / ry;
            return (nx * nx + ny * ny) <= 1.0f;
        }

        /// <summary>Returns true if <paramref name="point"/> lies inside or on the circle.</summary>
        public static bool IsPointInsideCircle(Vector2 point, Vector2 center, float radius)
        {
            if (!IsFiniteVec(point) || !IsFiniteVec(center) || !float.IsFinite(radius) || radius <= Epsilon)
            {
                return false;
            }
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
            if (!IsFiniteVec(p0) || !IsFiniteVec(p1) || !IsFiniteVec(center) ||
                !float.IsFinite(rx) || !float.IsFinite(ry) || rx <= Epsilon || ry <= Epsilon)
            {
                return false;
            }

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
            if (!IsFiniteVec(origin) || !float.IsFinite(maxRange) || maxRange <= Epsilon) { return false; }
            if (!TryNormalize(dir, out Vector2 unitDir, 1e-10f)) { return false; }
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
        /// Computes the strictly orthogonal world-space (+X right, +Y up) basis vectors for a vertically
        /// oriented handheld shield (<c>aegis_directional_shield</c>) from its physics body rotation and facing direction.
        /// <paramref name="forward"/> points outward from the shield face toward incoming threats;
        /// <paramref name="edgeAxis"/> runs bottom-to-top along the shield's physical blade/emitter edges.
        /// </summary>
        public static void ComputeStraightBarrierBasis(
            float bodyRotationRad,
            float dir,
            out Vector2 forward,
            out Vector2 edgeAxis)
        {
            float rot = float.IsFinite(bodyRotationRad) ? bodyRotationRad : 0f;
            float d = dir < 0f ? -1f : 1f;
            float c = MathF.Cos(rot);
            float s = MathF.Sin(rot);
            forward = new Vector2(c * d, s * d);
            edgeAxis = new Vector2(-s, c);
        }

        /// <summary>
        /// Resolves the world-space straight planar barrier geometry for <c>aegis_directional_shield</c>,
        /// anchored directly to the item's live physics body when enabled (or falling back to bearer aim).
        /// Shared single source of truth across world rendering, melee/limb blocking, and mid-flight projectile interception.
        /// </summary>
        public static bool TryGetPersonalStraightBarrier(
            Item? item,
            Character? bearer,
            float fallbackAimDeg,
            out Vector2 faceCenter,
            out Vector2 forward,
            out Vector2 edgeAxis,
            out float shieldHalfH,
            out float barrierHalfH)
        {
            float scale = item != null && float.IsFinite(item.Scale) ? Math.Max(0.1f, item.Scale) : 0.5f;
            shieldHalfH = AegisStraightBarrierSpriteHeightPx * scale * 0.5f - 4f;
            barrierHalfH = shieldHalfH + AegisStraightBarrierWingExtPx;
            float frontFaceOffset = AegisStraightBarrierSpriteWidthPx * scale * 0.5f * 0.62f + 4f;

            Vector2 origin;
            if (item != null && !item.Removed && item.body is { Enabled: true })
            {
                ComputeStraightBarrierBasis(item.body.Rotation, item.body.Dir, out forward, out edgeAxis);
                origin = item.WorldPosition;
            }
            else if (bearer != null && !bearer.Removed)
            {
                float rad = NormalizeAngleDeg(fallbackAimDeg) * DegToRad;
                float c = MathF.Cos(rad);
                float s = MathF.Sin(rad);
                forward = new Vector2(c, s);
                edgeAxis = new Vector2(-s, c);
                origin = bearer.WorldPosition + forward * 52f;
            }
            else if (item != null && !item.Removed)
            {
                float rad = NormalizeAngleDeg(fallbackAimDeg) * DegToRad;
                float c = MathF.Cos(rad);
                float s = MathF.Sin(rad);
                forward = new Vector2(c, s);
                edgeAxis = new Vector2(-s, c);
                origin = item.WorldPosition;
            }
            else
            {
                faceCenter = Vector2.Zero;
                forward = Vector2.UnitX;
                edgeAxis = Vector2.UnitY;
                return false;
            }

            faceCenter = origin + forward * frontFaceOffset;
            return true;
        }

        /// <summary>
        /// 2D line-segment intersection between ray segment [<paramref name="p0"/>, <paramref name="p1"/>]
        /// and barrier segment [<paramref name="a"/>, <paramref name="b"/>].
        /// Returns true on hit with earliest normalized <paramref name="tAlongRay"/> in [0, 1].
        /// </summary>
        public static bool TryIntersectSegments(
            Vector2 p0,
            Vector2 p1,
            Vector2 a,
            Vector2 b,
            out Vector2 hitPoint,
            out float tAlongRay)
        {
            hitPoint = Vector2.Zero;
            tAlongRay = 0f;
            if (!IsFiniteVec(p0) || !IsFiniteVec(p1) || !IsFiniteVec(a) || !IsFiniteVec(b))
            {
                return false;
            }

            Vector2 r = p1 - p0;
            Vector2 s = b - a;
            Vector2 qp = a - p0;

            float denom = r.X * s.Y - r.Y * s.X;
            float qpCrossR = qp.X * r.Y - qp.Y * r.X;

            if (MathF.Abs(denom) > 1e-6f)
            {
                float t = (qp.X * s.Y - qp.Y * s.X) / denom;
                float u = qpCrossR / denom;
                if (t >= -1e-4f && t <= 1f + 1e-4f && u >= -1e-4f && u <= 1f + 1e-4f)
                {
                    tAlongRay = Math.Clamp(t, 0f, 1f);
                    hitPoint = p0 + r * tAlongRay;
                    return true;
                }
                return false;
            }

            // Collinear / degenerate fallback
            float rLenSq = r.LengthSquared();
            if (rLenSq < 1e-8f)
            {
                // Point p0 on segment [a, b]
                float sLenSq = s.LengthSquared();
                if (sLenSq < 1e-8f) { return false; }
                Vector2 pa = p0 - a;
                float cross = pa.X * s.Y - pa.Y * s.X;
                if (MathF.Abs(cross) > 1e-3f * MathF.Sqrt(sLenSq)) { return false; }
                float u0 = Vector2.Dot(pa, s) / sLenSq;
                if (u0 >= -1e-4f && u0 <= 1f + 1e-4f)
                {
                    hitPoint = p0;
                    tAlongRay = 0f;
                    return true;
                }
                return false;
            }

            if (MathF.Abs(qpCrossR) > 1e-3f * MathF.Sqrt(rLenSq))
            {
                return false;
            }

            float tA = Vector2.Dot(a - p0, r) / rLenSq;
            float tB = Vector2.Dot(b - p0, r) / rLenSq;
            float tMin = MathF.Min(tA, tB);
            float tMax = MathF.Max(tA, tB);
            if (tMax < -1e-4f || tMin > 1f + 1e-4f)
            {
                return false;
            }

            tAlongRay = Math.Clamp(MathF.Max(0f, tMin), 0f, 1f);
            hitPoint = p0 + r * tAlongRay;
            return true;
        }

        /// <summary>
        /// Evaluates whether an incoming attack from <paramref name="attackOrigin"/> toward a shield bearer
        /// at <paramref name="targetPos"/> / <paramref name="limbHitPos"/> is intercepted by a straight planar
        /// hardlight barrier centered at <paramref name="faceCenter"/>.
        /// Rejects attacks originating behind the bearer (<c>Dot(attackOrigin - targetPos, forward) &lt;= 0</c>),
        /// tests both [<paramref name="attackOrigin"/> -&gt; <paramref name="limbHitPos"/>] and fallback
        /// [<paramref name="attackOrigin"/> -&gt; <paramref name="targetPos"/>] against the barrier segment,
        /// and handles close-range frontal melee lunges inside the shield standoff margin.
        /// </summary>
        public static bool TryTestStraightBarrierBlock(
            Vector2 attackOrigin,
            Vector2 targetPos,
            Vector2 limbHitPos,
            Vector2 faceCenter,
            Vector2 forward,
            Vector2 edgeAxis,
            float barrierHalfH,
            out Vector2 barrierHitPos,
            float edgeTolerancePx = 6f,
            float closeMeleeMarginPx = 36f)
        {
            barrierHitPos = IsFiniteVec(faceCenter) ? faceCenter : Vector2.Zero;
            if (!IsFiniteVec(attackOrigin) || !IsFiniteVec(targetPos) || !IsFiniteVec(limbHitPos) ||
                !IsFiniteVec(faceCenter) || !float.IsFinite(barrierHalfH) || barrierHalfH <= Epsilon)
            {
                return false;
            }

            if (!TryNormalize(forward, out Vector2 unitFwd) || !TryNormalize(edgeAxis, out Vector2 unitEdge))
            {
                return false;
            }

            // Reject attacks originating behind (or strictly sideways to) the bearer relative to shield forward
            Vector2 toOrigin = attackOrigin - targetPos;
            float originDot = Vector2.Dot(toOrigin, unitFwd);
            if (toOrigin.LengthSquared() > Epsilon * Epsilon)
            {
                if (originDot <= 0f) { return false; }
            }
            else if (Vector2.Dot(limbHitPos - targetPos, unitFwd) <= 0f)
            {
                return false;
            }

            float safeTol = float.IsFinite(edgeTolerancePx) ? Math.Max(0f, edgeTolerancePx) : 0f;
            float safeMeleeMargin = float.IsFinite(closeMeleeMarginPx) ? Math.Max(0f, closeMeleeMarginPx) : 0f;
            float halfSpan = barrierHalfH + safeTol;
            Vector2 segA = faceCenter - unitEdge * halfSpan;
            Vector2 segB = faceCenter + unitEdge * halfSpan;

            if (TryIntersectSegments(attackOrigin, limbHitPos, segA, segB, out Vector2 hitPt, out _))
            {
                barrierHitPos = hitPt;
                return true;
            }

            if (Vector2.DistanceSquared(limbHitPos, targetPos) > Epsilon * Epsilon &&
                TryIntersectSegments(attackOrigin, targetPos, segA, segB, out hitPt, out _))
            {
                barrierHitPos = hitPt;
                return true;
            }

            // Close-range frontal melee fallback: attacker lunged inside shield standoff directly in front of barrier face
            if (originDot > 0f)
            {
                float originDist = MathF.Sqrt(toOrigin.LengthSquared());
                float shieldDist = Vector2.Distance(faceCenter, targetPos);
                float signedAlong = Vector2.Dot(attackOrigin - faceCenter, unitEdge);
                if (originDist <= shieldDist + safeMeleeMargin &&
                    MathF.Abs(signedAlong) <= halfSpan)
                {
                    float clampedAlong = Math.Clamp(signedAlong, -barrierHalfH, barrierHalfH);
                    barrierHitPos = faceCenter + unitEdge * clampedAlong;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Computes the Heavy Bulwark prosthetic shield's body-anchored center of curvature slightly behind
        /// <paramref name="characterWorldPos"/> along <c>-aimDir</c> so the large curved barrier wraps cleanly
        /// around the wearer and sheltered allies while keeping the forearm emitter inside the inner arc.
        /// </summary>
        public static Vector2 ComputeProstheticArcCenter(Vector2 characterWorldPos, Vector2 aimDir)
        {
            if (!TryNormalize(aimDir, out Vector2 unitAim))
            {
                return characterWorldPos;
            }
            return characterWorldPos - unitAim * ProstheticArcCenterBackOffsetPx;
        }

        /// <summary>
        /// Projects a world-space threat/hit direction onto the outer crest of the Heavy Bulwark prosthetic
        /// arc centered at <see cref="ComputeProstheticArcCenter"/>, clamping the angular offset
        /// within <c>±arcWidthDeg / 2</c> of <paramref name="aimDir"/> so hit ripples and crest glints
        /// always land directly on the rendered bulwark arc.
        /// </summary>
        public static Vector2 ProjectPointOntoProstheticArc(
            Vector2 characterWorldPos,
            Vector2 aimDir,
            Vector2 hitDir,
            float arcWidthDeg,
            float radiusPx = ProstheticDefaultRadiusPx)
        {
            if (!TryNormalize(aimDir, out Vector2 unitAim))
            {
                unitAim = Vector2.UnitX;
            }

            Vector2 arcCenter = characterWorldPos - unitAim * ProstheticArcCenterBackOffsetPx;
            float safeRadius = (float.IsFinite(radiusPx) && radiusPx > 0f) ? radiusPx : ProstheticDefaultRadiusPx;
            float halfArcDeg = Math.Clamp(float.IsFinite(arcWidthDeg) ? arcWidthDeg : 170f, 10f, 359f) * 0.5f;

            float aimDeg = VectorToAngleDeg(unitAim);
            float hitLenSq = hitDir.LengthSquared();
            float clampedDeg = aimDeg;
            if (IsFiniteVec(hitDir) && float.IsFinite(hitLenSq) && hitLenSq >= 1e-8f)
            {
                float hitDeg = VectorToAngleDeg(hitDir);
                float delta = Math.Clamp(DeltaAngleDeg(hitDeg, aimDeg), -halfArcDeg, halfArcDeg);
                clampedDeg = NormalizeAngleDeg(aimDeg + delta);
            }

            return arcCenter + AngleDegToVector(clampedDeg) * safeRadius;
        }

        /// <summary>
        /// Evaluates the one-way outward friendly-fire rule for the Heavy Bulwark curved directional arc.
        /// Allows friendly fire originating inside the pocket moving outward AND allies standing further back
        /// behind the bulwark shooting forward past its curved shoulders to pass through UNBLOCKED.
        /// </summary>
        public static bool IsOutwardFriendlyBulwarkShot(
            Vector2 launchPos,
            Vector2 hitPos,
            Vector2 velocity,
            Vector2 arcCenter,
            Vector2 aimDir,
            float radiusPx,
            bool isFriendlyTeam)
        {
            if (!isFriendlyTeam) { return false; }

            float safeR = (float.IsFinite(radiusPx) && radiusPx > Epsilon) ? radiusPx : ProstheticDefaultRadiusPx;
            bool originInside = IsPointInsideCircle(launchPos, arcCenter, safeR);
            if (IsOutwardFriendlyShot(launchPos, hitPos, velocity, arcCenter, safeR, safeR, originInside, isFriendlyTeam: true))
            {
                return true;
            }

            if (!originInside && TryNormalize(aimDir, out Vector2 unitAim))
            {
                if (Vector2.Dot(launchPos - arcCenter, unitAim) <= safeR * 0.25f &&
                    Vector2.Dot(velocity, unitAim) > 0f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Evaluates whether an incoming attack from <paramref name="attackOrigin"/> toward the bearer or a
        /// sheltered ally behind a Heavy Bulwark curved directional arc is intercepted.
        /// External attacks are tested geometrically against the outer arc via <see cref="TryIntersectSegmentTurretArc"/>;
        /// close-quarters melee lunges inside the pocket are blocked only from the frontal arc (flanking/rear attacks bypass).
        /// </summary>
        public static bool TryTestBulwarkArcBlock(
            Vector2 arcCenter,
            float radiusPx,
            Vector2 aimDir,
            float facingDeg,
            float arcWidthDeg,
            Vector2 bearerPos,
            bool isBearerTarget,
            Vector2 attackOrigin,
            Vector2 targetPos,
            Vector2 limbHitPos,
            out Vector2 arcHitPos,
            out float hitAngleDeg)
        {
            arcHitPos = IsFiniteVec(limbHitPos) ? limbHitPos : Vector2.Zero;
            hitAngleDeg = NormalizeAngleDeg(facingDeg);

            if (!IsFiniteVec(arcCenter) || !IsFiniteVec(bearerPos) || !IsFiniteVec(attackOrigin) ||
                !IsFiniteVec(targetPos) || !IsFiniteVec(limbHitPos) ||
                !float.IsFinite(facingDeg) || !float.IsFinite(radiusPx) || radiusPx <= Epsilon ||
                !float.IsFinite(arcWidthDeg) || arcWidthDeg <= 0f)
            {
                return false;
            }

            if (!TryNormalize(aimDir, out Vector2 unitAim))
            {
                unitAim = AngleDegToVector(facingDeg);
            }

            // 1. Non-bearer allies must sit inside the concave pocket or in the shadow behind the arc plane
            if (!isBearerTarget)
            {
                Vector2 targetRel = targetPos - arcCenter;
                float targetDistSq = targetRel.LengthSquared();
                float pocketR = radiusPx + 12f;
                float maxBehindR = radiusPx * ProstheticAllyShelterBehindMaxMult;
                bool inPocket = targetDistSq <= pocketR * pocketR;
                bool inBehindShadow = !inPocket &&
                                      targetDistSq <= maxBehindR * maxBehindR &&
                                      Vector2.Dot(targetRel, unitAim) <= 0f;
                if (!inPocket && !inBehindShadow)
                {
                    return false;
                }
            }

            float originDistSq = Vector2.DistanceSquared(attackOrigin, arcCenter);

            // 2. External threat: exact swept intersection against the outer circular bulwark arc
            if (originDistSq > radiusPx * radiusPx)
            {
                if (TryIntersectSegmentTurretArc(
                        attackOrigin,
                        limbHitPos,
                        arcCenter,
                        radiusPx,
                        facingDeg,
                        arcWidthDeg,
                        out Vector2 hitPt,
                        out _,
                        out float ang))
                {
                    arcHitPos = hitPt;
                    hitAngleDeg = ang;
                    return true;
                }

                if (Vector2.DistanceSquared(limbHitPos, targetPos) > Epsilon * Epsilon &&
                    TryIntersectSegmentTurretArc(
                        attackOrigin,
                        targetPos,
                        arcCenter,
                        radiusPx,
                        facingDeg,
                        arcWidthDeg,
                        out hitPt,
                        out _,
                        out ang))
                {
                    arcHitPos = hitPt;
                    hitAngleDeg = ang;
                    return true;
                }

                return false;
            }

            // 3. Close-quarters melee lunge originating inside the pocket: block frontal arc, allow rear/flank bypass
            Vector2 toThreat = attackOrigin - bearerPos;
            if (toThreat.LengthSquared() < 1f)
            {
                return false;
            }

            float threatAngle = VectorToAngleDeg(toThreat);
            if (!IsAngleInArc(threatAngle, facingDeg, arcWidthDeg))
            {
                return false;
            }

            if (!isBearerTarget)
            {
                // Close-range attacker inside the pocket is only blocked for an ally if the bearer stands between them
                if (Vector2.Dot(toThreat, unitAim) <= 0f ||
                    Vector2.Dot(targetPos - bearerPos, unitAim) > 0f)
                {
                    return false;
                }
            }

            arcHitPos = ProjectPointOntoProstheticArc(bearerPos, unitAim, toThreat, arcWidthDeg, radiusPx);
            hitAngleDeg = VectorToAngleDeg(arcHitPos - arcCenter);
            return true;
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
            float frontBoostMult = 1.0f,
            float underwaterEmpMult = 1.25f,
            float underwaterEnergyMult = -1f)
        {
            float safeHp = float.IsFinite(currentHp) ? Math.Max(0f, currentHp) : 0f;
            if (float.IsPositiveInfinity(rawDamage))
            {
                if (safeHp <= Epsilon)
                {
                    return new AbsorptionResult(0f, 0f, 1f, false, float.MaxValue);
                }
                return new AbsorptionResult(safeHp, 0f, 1f, true, float.MaxValue);
            }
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
                float safeUwEmp = float.IsFinite(underwaterEmpMult) ? Math.Max(0.1f, underwaterEmpMult) : 1.25f;
                mult *= safeEmp;
                if (isUnderwater) { mult *= safeUwEmp; }
            }
            else if (isEnergy)
            {
                float safeEnergy = float.IsFinite(energyMult) ? Math.Max(0.05f, energyMult) : 1.0f;
                float rulesUwEnergy = ShieldDefinitions.GlobalRules.UnderwaterEnergyMultiplier;
                float defaultUwEnergy = float.IsFinite(rulesUwEnergy) ? Math.Max(0.1f, rulesUwEnergy) : 1.15f;
                float safeUwEnergy = (float.IsFinite(underwaterEnergyMult) && underwaterEnergyMult > 0f)
                    ? Math.Max(0.1f, underwaterEnergyMult)
                    : defaultUwEnergy;
                mult *= safeEnergy;
                if (isUnderwater) { mult *= safeUwEnergy; }
            }

            float effectiveDamage = rawDamage * mult;
            if (float.IsPositiveInfinity(effectiveDamage))
            {
                return new AbsorptionResult(safeHp, 0f, 1f, true, float.MaxValue);
            }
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

        private static float StepFiniteTimer(float timer, float dt)
        {
            if (float.IsNaN(timer) || float.IsPositiveInfinity(timer)) { return 1f; }
            if (!float.IsFinite(timer)) { return 0f; }
            return Math.Max(0f, timer - dt);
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
            float safeMaxHp = float.IsFinite(maxHp) ? Math.Max(0f, maxHp) : 0f;
            float clampedHp = float.IsFinite(currentHp) ? Math.Clamp(currentHp, 0f, safeMaxHp) : 0f;

            if (!float.IsFinite(dt) || dt <= 0f || safeMaxHp <= 0f)
            {
                return new ShieldStepResult(
                    clampedHp,
                    StepFiniteTimer(delayTimer, 0f),
                    StepFiniteTimer(lockoutTimer, 0f),
                    StepFiniteTimer(empLockoutTimer, 0f),
                    0f,
                    false);
            }

            float newDelay = StepFiniteTimer(delayTimer, dt);
            float newLockout = StepFiniteTimer(lockoutTimer, dt);
            float newEmpLockout = StepFiniteTimer(empLockoutTimer, dt);
            float safeRate = float.IsFinite(rechargeRate) ? Math.Max(0f, rechargeRate) : 0f;
            float safeAvail = float.IsPositiveInfinity(availableEnergyHp)
                ? float.MaxValue
                : (float.IsFinite(availableEnergyHp) ? Math.Max(0f, availableEnergyHp) : 0f);

            if (newDelay > 0f || newLockout > 0f || newEmpLockout > 0f || clampedHp >= safeMaxHp - Epsilon || safeRate <= 0f || safeAvail <= 0f)
            {
                return new ShieldStepResult(clampedHp, newDelay, newLockout, newEmpLockout, 0f, false);
            }

            float desired = Math.Min(safeMaxHp - clampedHp, safeRate * dt);
            float restored = Math.Min(desired, safeAvail);
            if (!float.IsFinite(restored) || restored < 0f) { restored = 0f; }
            float nextHp = Math.Min(safeMaxHp, clampedHp + restored);
            bool justFull = (clampedHp < safeMaxHp - Epsilon) && (nextHp >= safeMaxHp - Epsilon);
            if (justFull) { nextHp = safeMaxHp; }

            return new ShieldStepResult(nextHp, 0f, 0f, 0f, restored, justFull);
        }

        /// <summary>
        /// Computes exact dynamic submarine/outpost shield electrical load in kW.
        /// Guarantees 0 kW when disabled, models two-tier 360° Core sustain + combat recharge + Overcharge (+25%),
        /// Focus Mode sustain scaling (0.65x when focused), Breach-Seal standby vs active breach burst,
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

            float upgradeStep = float.IsFinite(ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel)
                ? Math.Max(0f, ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel)
                : 0f;
            float effMult = Math.Max(0.70f, 1.0f - upgradeStep * Math.Max(0, efficiencyUpgradeLevel));
            float safeGlobalScale = float.IsFinite(globalPowerScale) ? Math.Max(0.1f, globalPowerScale) : 1.0f;
            float scale = safeGlobalScale * effMult;
            float clampedRate = float.IsFinite(rechargeRatePct) ? Math.Clamp(rechargeRatePct, 0f, 1f) : 0f;
            float idleKw = float.IsFinite(def.IdlePowerConsumptionKw) ? Math.Max(0f, def.IdlePowerConsumptionKw) : 0f;
            float maxRechKw = float.IsFinite(def.MaxRechargePowerKw) ? Math.Max(0f, def.MaxRechargePowerKw) : 0f;

            float rawKw;
            if (def.Category == ShieldCategory.SubmarineBreachSeal)
            {
                if (isCollapsed && !isRecharging) { return 0f; }

                if (sealedBreachCount > 0 && isOperational)
                {
                    float minBurstCfg = float.IsFinite(def.ActiveBurstPowerMinKw) ? def.ActiveBurstPowerMinKw : 0f;
                    float maxBurstCfg = float.IsFinite(def.ActiveBurstPowerMaxKw) ? def.ActiveBurstPowerMaxKw : 0f;
                    float minBurst = Math.Max(idleKw, minBurstCfg);
                    float maxBurst = Math.Max(minBurst, maxBurstCfg);
                    int effectiveCap = def.MaxSealedBreaches > 0
                        ? def.MaxSealedBreaches
                        : Math.Max(1, ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches);
                    float denom = Math.Max(1f, effectiveCap - 1f);
                    float t = Math.Clamp((sealedBreachCount - 1) / denom, 0f, 1f);
                    rawKw = minBurst + (maxBurst - minBurst) * t;
                }
                else
                {
                    rawKw = idleKw;
                }

                if (isRecharging)
                {
                    rawKw = Math.Max(rawKw, idleKw + maxRechKw * clampedRate);
                }

                float breachTotal = rawKw * scale;
                return float.IsFinite(breachTotal) ? Math.Max(0f, breachTotal) : 0f;
            }

            // Base 360, Heavy 360 (EMP-hardened), and Directional Arc emitters
            if (isCollapsed && !isRecharging) { return 0f; }

            float sustainKw = idleKw;
            if (focusMode && def.SupportsFocusMode)
            {
                float focusMult = float.IsFinite(def.FocusPowerMultiplier) ? Math.Max(0.1f, def.FocusPowerMultiplier) : 1.0f;
                sustainKw *= focusMult;
            }

            rawKw = sustainKw;
            if (isRecharging)
            {
                rawKw += maxRechKw * clampedRate;
            }

            if (overchargeMode && def.SupportsOvercharge)
            {
                rawKw *= 1.25f;
            }

            float totalKw = rawKw * scale;
            return float.IsFinite(totalKw) ? Math.Max(0f, totalKw) : 0f;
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
        /// Returns incoming damage drain multiplier for Focus Mode (0.50x on Base and Heavy 360° cores).
        /// </summary>
        public static float ComputeFocusDamageMultiplier(ShieldDefinition def, bool focusMode)
        {
            if (def == null) { return 1f; }
            return (focusMode && def.SupportsFocusMode) ? Math.Clamp(def.FocusDamageMultiplier, 0.1f, 2f) : 1f;
        }

        /// <summary>
        /// Computes the combined incoming damage multiplier for a submarine shield after stacking Focus Mode,
        /// Overcharge, and type/Hardening multipliers, enforcing hard lower floors
        /// (<see cref="SubmarineMinKineticDamageMultiplier"/> = 0.25x kinetic,
        /// <see cref="SubmarineMinEnergyEmpDamageMultiplier"/> = 0.15x energy/EMP) so multiplicative stacking
        /// cannot produce near-invulnerable effective HP.
        /// </summary>
        public static float ComputeSubmarineCombinedDamageMultiplier(
            float baseScaleMult,
            bool isEmp,
            bool isEnergy,
            float empMult,
            float energyMult)
        {
            float safeBase = float.IsFinite(baseScaleMult) ? Math.Max(0.05f, baseScaleMult) : 1.0f;
            if (isEmp)
            {
                float safeEmp = float.IsFinite(empMult) ? Math.Max(0.05f, empMult) : 1.0f;
                return Math.Max(SubmarineMinEnergyEmpDamageMultiplier, safeBase * safeEmp);
            }
            if (isEnergy)
            {
                float safeEnergy = float.IsFinite(energyMult) ? Math.Max(0.05f, energyMult) : 1.0f;
                return Math.Max(SubmarineMinEnergyEmpDamageMultiplier, safeBase * safeEnergy);
            }
            return Math.Max(SubmarineMinKineticDamageMultiplier, safeBase);
        }

        /// <summary>
        /// Returns melee repulsion knockback multiplier for Focus Mode (1.50x on Base and Heavy 360° cores).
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
            float total = float.IsFinite(totalDemandKw) ? Math.Max(0f, totalDemandKw) : 0f;
            float sustain = float.IsFinite(sustainKw) ? Math.Max(0f, sustainKw) : 0f;
            float availCap = float.IsFinite(availableCapKwMin) ? Math.Max(0f, availableCapKwMin) : 0f;
            float spikeKw = Math.Max(0f, total - sustain);

            if (spikeKw <= Epsilon || availCap <= Epsilon || !float.IsFinite(dt) || dt <= 0f)
            {
                gridKw = total;
                capDrainKwMin = 0f;
                return;
            }

            float neededKwMin = spikeKw * (dt / 60f);
            if (!float.IsFinite(neededKwMin) || neededKwMin <= 0f)
            {
                gridKw = total;
                capDrainKwMin = 0f;
                return;
            }
            float actualDrainKwMin = Math.Min(availCap, neededKwMin);
            float assistedKw = actualDrainKwMin * (60f / dt);

            capDrainKwMin = actualDrainKwMin;
            gridKw = float.IsFinite(assistedKw) ? Math.Max(0f, total - assistedKw) : total;
        }

        /// <summary>
        /// Returns how many seconds a capacitor bank of <paramref name="capacityKwMin"/> kW-min can sustain
        /// a continuous load of <paramref name="drawKw"/> kW: <c>(capacityKwMin * 60) / drawKw</c>.
        /// </summary>
        public static float ComputeCapacitorSustainSeconds(float capacityKwMin, float drawKw)
        {
            if (!float.IsFinite(capacityKwMin) || !float.IsFinite(drawKw) || capacityKwMin <= 0f || drawKw <= Epsilon)
            {
                return 0f;
            }
            float seconds = (capacityKwMin * 60f) / drawKw;
            return float.IsFinite(seconds) ? seconds : 0f;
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
            if (!isEnabled || !isOperational || !float.IsFinite(dt) || dt <= 0f) { return 0f; }
            float rate = float.IsFinite(activeWearPerSec) ? Math.Max(0f, activeWearPerSec) : 0f;
            if (overchargeMode && float.IsFinite(overchargeWearPerSec))
            {
                rate += Math.Max(0f, overchargeWearPerSec);
            }
            float wear = rate * dt;
            return float.IsFinite(wear) ? wear : 0f;
        }

        // ---- Outpost Station Upgrade & Crafting Quality Multipliers ----

        /// <summary>
        /// Returns the scaling multiplier applied to crafted personal shield, deployable dome,
        /// and prosthetic weapon output by item quality level:
        /// Quality 0 = 1.00x, Quality 1 (Good) = 1.08x, Quality 2 (Excellent) = 1.16x, Quality 3 (Masterwork) = 1.24x.
        /// Clamps out-of-range inputs safely into [0, 3].
        /// </summary>
        public static float QualityMultiplier(int quality) => 1.0f + 0.08f * Math.Clamp(quality, 0, 3);

        /// <summary>Per-quality-tier bonus (+5%) applied to crafted submarine shields and turret shield add-ons.</summary>
        public const float SubmarineQualityBonusPerTier = 0.05f;

        /// <summary>
        /// Returns the modest scaling multiplier applied to crafted submarine shield and turret add-on
        /// Max HP and Recharge Rate by item quality level:
        /// Quality 0 = 1.00x, Quality 1 (Good) = 1.05x, Quality 2 (Excellent) = 1.10x, Quality 3 (Masterwork) = 1.15x.
        /// Stacks multiplicatively with Outpost Shipyard upgrades without overshadowing them.
        /// Clamps out-of-range inputs safely into [0, 3].
        /// </summary>
        public static float SubmarineQualityMultiplier(int quality) =>
            1.0f + SubmarineQualityBonusPerTier * Math.Clamp(quality, 0, 3);

        /// <summary>
        /// Returns the multiplier applied to submarine shield recharge speed (HP/s) from the
        /// <c>aegis_shield_recharge</c> (Shield Recharge Rate) station upgrade:
        /// <c>1 + max(0, bonusPerLevel) * max(0, rechargeLevel)</c> (default +15% per level).
        /// </summary>
        public static float ComputeRechargeRateMultiplier(int rechargeLevel, float bonusPerLevel)
        {
            float safeBonus = float.IsFinite(bonusPerLevel) ? Math.Max(0f, bonusPerLevel) : 0f;
            return 1f + safeBonus * Math.Max(0, rechargeLevel);
        }

        /// <summary>
        /// Returns the multiplier applied to post-hit recharge delay, collapse lockout, and EMP lockout durations
        /// from the <c>aegis_shield_reboot</c> (Rapid Recovery Coils) station upgrade: -10% per level, floored at 0.50x.
        /// </summary>
        public static float ComputeRebootTimeMultiplier(int rebootLevel)
        {
            return Math.Clamp(1f - 0.10f * Math.Max(0, rebootLevel), 0.50f, 1f);
        }

        /// <summary>
        /// Returns the multiplier applied to incoming EMP and Energy damage multipliers from the
        /// <c>aegis_shield_hardening</c> (Phase-Insulated Dampeners) station upgrade:
        /// <c>-UpgradeHardeningReductionPerLevel</c> (default -8%) per level, floored at 0.70x.
        /// </summary>
        public static float ComputeHardeningDamageMultiplier(int hardeningLevel)
        {
            float step = ShieldDefinitions.GlobalRules.UpgradeHardeningReductionPerLevel;
            float safeStep = float.IsFinite(step) ? Math.Max(0f, step) : 0.08f;
            return Math.Clamp(1f - safeStep * Math.Max(0, hardeningLevel), 0.70f, 1f);
        }

        /// <summary>
        /// Returns the multiplier applied to active thermal emitter wear from the
        /// <c>aegis_shield_hardening</c> (Phase-Insulated Dampeners) station upgrade: -10% per level, floored at 0.70x.
        /// </summary>
        public static float ComputeHardeningWearMultiplier(int hardeningLevel)
        {
            return Math.Clamp(1f - 0.10f * Math.Max(0, hardeningLevel), 0.70f, 1f);
        }

        // ---- Turret Rotation Limits & Turret-Anchored Local Shield Geometry ----

        /// <summary>
        /// Converts Barotrauma <c>Turret.RotationLimits</c> (clockwise degrees, e.g. <c>(180, 360)</c> for dorsal coilgun)
        /// into Aegis world-space CCW bearing center and total sweep width in degrees.
        /// </summary>
        public static void ConvertTurretRotationLimitsToWorld(
            float minCwDeg,
            float maxCwDeg,
            out float mountCenterDeg,
            out float mountSweepDeg)
        {
            if (!float.IsFinite(minCwDeg) || !float.IsFinite(maxCwDeg))
            {
                mountCenterDeg = 90f;
                mountSweepDeg = 180f;
                return;
            }

            if (maxCwDeg < minCwDeg)
            {
                float tmp = minCwDeg;
                minCwDeg = maxCwDeg;
                maxCwDeg = tmp;
            }

            mountCenterDeg = NormalizeAngleDeg(-0.5f * (minCwDeg + maxCwDeg));
            mountSweepDeg = Math.Clamp(maxCwDeg - minCwDeg, 10f, 360f);
        }

        /// <summary>
        /// Exact inverse of <see cref="ConvertTurretRotationLimitsToWorld"/>: converts an Aegis world CCW
        /// turret mount center and sweep into Barotrauma clockwise <c>Turret.RotationLimits</c> degrees.
        /// </summary>
        public static void ConvertWorldMountToTurretRotationLimits(
            float mountCenterDeg,
            float mountSweepDeg,
            out float minCwDeg,
            out float maxCwDeg)
        {
            float centerWorld = NormalizeAngleDeg(mountCenterDeg);
            float sweep = float.IsFinite(mountSweepDeg) ? Math.Clamp(mountSweepDeg, 10f, 360f) : 180f;
            float centerCw = NormalizeAngleDeg(-centerWorld);
            float halfSweep = sweep * 0.5f;
            minCwDeg = centerCw - halfSweep;
            maxCwDeg = centerCw + halfSweep;
        }

        /// <summary>
        /// Computes a turret shield's effective arc width inside its physical mount sweep so narrow recessed
        /// hardpoints (e.g. Orca's 102.25° bow-dorsal cutout) cleanly constrain wide emitter arcs.
        /// </summary>
        public static float ComputeEffectiveTurretArc(float arcWidthDeg, float mountSweepDeg)
        {
            float arc = float.IsFinite(arcWidthDeg) ? arcWidthDeg : 90f;
            float sweep = float.IsFinite(mountSweepDeg) ? mountSweepDeg : 180f;
            return Math.Clamp(Math.Min(arc, sweep), 5f, 360f);
        }

        /// <summary>
        /// Edge-Clamps (Option A1) a desired world bearing into a turret's legal traversal stops so the
        /// projected barrier's outer edges stay strictly within <c>[mountCenter - sweep/2, mountCenter + sweep/2]</c>.
        /// </summary>
        public static float ClampTurretBearing(
            float desiredDeg,
            float mountCenterDeg,
            float mountSweepDeg,
            float arcWidthDeg,
            out bool wasClamped)
        {
            float center = NormalizeAngleDeg(mountCenterDeg);
            float sweep = float.IsFinite(mountSweepDeg) ? Math.Clamp(mountSweepDeg, 10f, 360f) : 180f;
            float effectiveArc = ComputeEffectiveTurretArc(arcWidthDeg, sweep);
            float halfTravel = Math.Max(0f, (sweep - effectiveArc) * 0.5f);

            float desired = NormalizeAngleDeg(desiredDeg);
            float delta = DeltaAngleDeg(desired, center);
            if (Math.Abs(delta) > halfTravel + 1e-3f)
            {
                wasClamped = true;
                float clampedDelta = Math.Clamp(delta, -halfTravel, halfTravel);
                return NormalizeAngleDeg(center + clampedDelta);
            }

            wasClamped = false;
            return desired;
        }

        /// <summary>
        /// Single source of truth resolving a turret directional shield's world-space arc center and effective
        /// angular span strictly inside its legal exterior corridor
        /// <c>[corridorCenterDeg - corridorSweepDeg/2, corridorCenterDeg + corridorSweepDeg/2]</c>.
        /// Uses Option A edge-clamping (sliding the arc center inward near physical stops while keeping full
        /// <c>min(desiredArcDeg, corridorSweepDeg)</c> angular coverage) so world rendering, sonar, console minimap,
        /// projectile/hitscan interception, explosions, and rim repulsion agree to the exact degree and never enter the hull.
        /// </summary>
        public static void ResolveTurretArc(
            float desiredFacingDeg,
            float corridorCenterDeg,
            float corridorSweepDeg,
            float desiredArcDeg,
            out float resolvedCenterDeg,
            out float resolvedArcDeg)
        {
            float safeSweep = float.IsFinite(corridorSweepDeg) ? Math.Clamp(corridorSweepDeg, 10f, 360f) : 180f;
            float safeDesiredArc = float.IsFinite(desiredArcDeg) ? Math.Clamp(desiredArcDeg, 5f, 360f) : 90f;
            resolvedArcDeg = ComputeEffectiveTurretArc(safeDesiredArc, safeSweep);
            resolvedCenterDeg = ClampTurretBearing(
                desiredFacingDeg,
                corridorCenterDeg,
                safeSweep,
                resolvedArcDeg,
                out _);
        }

        private static bool DoesRaySegmentIntersectHullRects(
            Vector2 origin,
            float angleDeg,
            float innerRadiusPx,
            float outerRadiusPx,
            ReadOnlySpan<Rectangle> hullRectsSubLocal)
        {
            float rad = NormalizeAngleDeg(angleDeg) * DegToRad;
            (float dy, float dx) = MathF.SinCos(rad);

            for (int i = 0; i < hullRectsSubLocal.Length; i++)
            {
                Rectangle rect = hullRectsSubLocal[i];
                if (rect.Width <= 0 || rect.Height <= 0) { continue; }

                // Barotrauma Hull.Rect convention (+X right, +Y up): X=minX, Y=maxY (top), extends down to Y-Height.
                float minX = rect.X;
                float maxX = rect.X + rect.Width;
                float maxY = rect.Y;
                float minY = rect.Y - rect.Height;

                float tMin = innerRadiusPx;
                float tMax = outerRadiusPx;

                if (MathF.Abs(dx) < 1e-6f)
                {
                    if (origin.X < minX || origin.X > maxX) { continue; }
                }
                else
                {
                    float invX = 1f / dx;
                    float tx0 = (minX - origin.X) * invX;
                    float tx1 = (maxX - origin.X) * invX;
                    if (tx0 > tx1) { (tx0, tx1) = (tx1, tx0); }
                    if (tx0 > tMin) { tMin = tx0; }
                    if (tx1 < tMax) { tMax = tx1; }
                    if (tMin > tMax) { continue; }
                }

                if (MathF.Abs(dy) < 1e-6f)
                {
                    if (origin.Y < minY || origin.Y > maxY) { continue; }
                }
                else
                {
                    float invY = 1f / dy;
                    float ty0 = (minY - origin.Y) * invY;
                    float ty1 = (maxY - origin.Y) * invY;
                    if (ty0 > ty1) { (ty0, ty1) = (ty1, ty0); }
                    if (ty0 > tMin) { tMin = ty0; }
                    if (ty1 < tMax) { tMax = ty1; }
                    if (tMin > tMax) { continue; }
                }

                if (tMin <= tMax)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Narrows a directional shield's exterior angular corridor
        /// <c>[mountCenterDeg - mountSweepDeg/2, mountCenterDeg + mountSweepDeg/2]</c> against submarine-local
        /// interior <see cref="Hull"/> rectangles (Barotrauma convention: <c>X=minX, Y=maxY, Width, Height</c>, +Y up).
        /// Sweeps outward from <paramref name="mountCenterDeg"/> in both <c>+</c> (CCW) and <c>-</c> (CW) directions
        /// at 1° increments across the radial arc band <c>[innerRadiusPx, outerRadiusPx]</c> and stops before entering
        /// any interior room rectangle. Exact no-op on vanilla submarines where <c>Turret.RotationLimits</c> already
        /// clear all hulls; protects custom workshop submarines with overly wide limits and fixed EVA retrofits bolted
        /// adjacent to concave hull structures.
        /// </summary>
        public static void ComputeHullSafeAngularCorridor(
            Vector2 originSubLocal,
            float innerRadiusPx,
            float outerRadiusPx,
            float mountCenterDeg,
            float mountSweepDeg,
            ReadOnlySpan<Rectangle> hullRectsSubLocal,
            out float safeCenterDeg,
            out float safeSweepDeg)
        {
            float center = NormalizeAngleDeg(mountCenterDeg);
            float sweep = float.IsFinite(mountSweepDeg) ? Math.Clamp(mountSweepDeg, 10f, 360f) : 180f;
            safeCenterDeg = center;
            safeSweepDeg = sweep;

            if (!IsFiniteVec(originSubLocal) || hullRectsSubLocal.Length == 0 ||
                !float.IsFinite(outerRadiusPx) || outerRadiusPx <= Epsilon)
            {
                return;
            }

            float rOut = Math.Max(1f, outerRadiusPx);
            float rIn = float.IsFinite(innerRadiusPx) ? Math.Clamp(innerRadiusPx, 1f, rOut) : rOut;
            float halfSweep = sweep * 0.5f;
            int maxSteps = (int)MathF.Floor(halfSweep);

            if (!DoesRaySegmentIntersectHullRects(originSubLocal, center, rIn, rOut, hullRectsSubLocal))
            {
                float posLimit = 0f;
                bool hitPos = false;
                for (int step = 1; step <= maxSteps; step++)
                {
                    if (DoesRaySegmentIntersectHullRects(originSubLocal, center + step, rIn, rOut, hullRectsSubLocal))
                    {
                        hitPos = true;
                        break;
                    }
                    posLimit = step;
                }
                if (!hitPos && halfSweep > maxSteps + 1e-3f)
                {
                    if (!DoesRaySegmentIntersectHullRects(originSubLocal, center + halfSweep, rIn, rOut, hullRectsSubLocal))
                    {
                        posLimit = halfSweep;
                    }
                    else
                    {
                        hitPos = true;
                    }
                }

                float negLimit = 0f;
                bool hitNeg = false;
                for (int step = 1; step <= maxSteps; step++)
                {
                    if (DoesRaySegmentIntersectHullRects(originSubLocal, center - step, rIn, rOut, hullRectsSubLocal))
                    {
                        hitNeg = true;
                        break;
                    }
                    negLimit = -step;
                }
                if (!hitNeg && halfSweep > maxSteps + 1e-3f)
                {
                    if (!DoesRaySegmentIntersectHullRects(originSubLocal, center - halfSweep, rIn, rOut, hullRectsSubLocal))
                    {
                        negLimit = -halfSweep;
                    }
                    else
                    {
                        hitNeg = true;
                    }
                }

                if (!hitPos && !hitNeg)
                {
                    return;
                }

                float rawSpan = posLimit - negLimit;
                float midOffset = 0.5f * (negLimit + posLimit);
                safeCenterDeg = NormalizeAngleDeg(center + midOffset);
                safeSweepDeg = Math.Clamp(rawSpan, 10f, sweep);
                return;
            }

            // Fallback when mountCenterDeg itself intersects a hull overhang: select the widest contiguous clear run.
            bool inRun = false;
            int runStart = 0;
            int bestStart = 0;
            int bestEnd = 0;
            int bestLen = -1;
            for (int step = -maxSteps; step <= maxSteps; step++)
            {
                bool clear = !DoesRaySegmentIntersectHullRects(originSubLocal, center + step, rIn, rOut, hullRectsSubLocal);
                if (clear)
                {
                    if (!inRun)
                    {
                        inRun = true;
                        runStart = step;
                    }
                    int len = step - runStart;
                    if (len > bestLen)
                    {
                        bestLen = len;
                        bestStart = runStart;
                        bestEnd = step;
                    }
                }
                else
                {
                    inRun = false;
                }
            }

            if (bestLen >= 10)
            {
                safeCenterDeg = NormalizeAngleDeg(center + 0.5f * (bestStart + bestEnd));
                safeSweepDeg = Math.Clamp((float)bestLen, 10f, sweep);
            }
        }

        /// <summary>Mirrors a Barotrauma world CCW bearing horizontally across the vertical axis (for <c>Submarine.FlipX</c>).</summary>
        public static float MirrorAngleHorizontalDeg(float worldDeg)
        {
            return NormalizeAngleDeg(180f - NormalizeAngleDeg(worldDeg));
        }

        /// <summary>
        /// Evaluates whether a turret-anchored local circular shield umbrella covers <paramref name="protectedPoint"/>.
        /// Requires <c>Distance(protectedPoint, turretPos) &lt;= radiusPx</c> (with +0.5 px float surface tolerance)
        /// and evaluates arc angle from <c>attackOrigin - turretPos</c> when provided, or from an inward-offset
        /// reference <c>turretPos - mountNormal * 60</c> when null so monster bites directly beneath a dorsal
        /// turret dish are reliably covered while opposite-side or out-of-range hull hits miss cleanly.
        /// </summary>
        public static bool TryTestTurretLocalCoverage(
            Vector2 turretPos,
            float radiusPx,
            float facingDeg,
            float effectiveArcDeg,
            float mountCenterDeg,
            Vector2 protectedPoint,
            Vector2? attackOrigin,
            out float distanceToTurret)
        {
            if (!IsFiniteVec(turretPos) || !IsFiniteVec(protectedPoint) ||
                !float.IsFinite(facingDeg) || !float.IsFinite(mountCenterDeg) ||
                !float.IsFinite(radiusPx) || radiusPx <= Epsilon ||
                !float.IsFinite(effectiveArcDeg) || effectiveArcDeg <= 0f ||
                (attackOrigin.HasValue && !IsFiniteVec(attackOrigin.Value)))
            {
                distanceToTurret = float.PositiveInfinity;
                return false;
            }

            distanceToTurret = Vector2.Distance(protectedPoint, turretPos);
            if (!float.IsFinite(distanceToTurret) || distanceToTurret > radiusPx + 0.5f)
            {
                return false;
            }

            if (effectiveArcDeg >= 359.5f)
            {
                return true;
            }

            if (attackOrigin.HasValue)
            {
                Vector2 originDelta = attackOrigin.Value - turretPos;
                if (originDelta.LengthSquared() >= 1f)
                {
                    float originAngle = VectorToAngleDeg(originDelta);
                    return IsAngleInArc(originAngle, facingDeg, effectiveArcDeg);
                }
            }

            Vector2 mountNormal = AngleDegToVector(mountCenterDeg);
            Vector2 shiftedOrigin = turretPos - mountNormal * 60f;
            Vector2 refDelta = protectedPoint - shiftedOrigin;
            float fallbackAngle = refDelta.LengthSquared() >= 1f
                ? VectorToAngleDeg(refDelta)
                : NormalizeAngleDeg(mountCenterDeg);
            return IsAngleInArc(fallbackAngle, facingDeg, effectiveArcDeg);
        }

        /// <summary>
        /// Swept segment intersection against a turret-anchored local circular shield arc with one-way inward entry:
        /// ignores shots starting inside the umbrella or moving outward (<c>Dot(p1 - p0, hitPoint - turretPos) &gt;= 0</c>)
        /// and requires the boundary entry point's bearing to fall inside <paramref name="effectiveArcDeg"/>.
        /// </summary>
        public static bool TryIntersectSegmentTurretArc(
            Vector2 p0,
            Vector2 p1,
            Vector2 turretPos,
            float radiusPx,
            float facingDeg,
            float effectiveArcDeg,
            out Vector2 hitPoint,
            out float tAlongSegment,
            out float hitAngleDeg)
        {
            hitPoint = Vector2.Zero;
            tAlongSegment = 0f;
            hitAngleDeg = 0f;

            if (!IsFiniteVec(p0) || !IsFiniteVec(p1) || !IsFiniteVec(turretPos) ||
                !float.IsFinite(facingDeg) || !float.IsFinite(radiusPx) || radiusPx <= Epsilon ||
                !float.IsFinite(effectiveArcDeg) || effectiveArcDeg <= 0f)
            {
                return false;
            }

            Vector2 rel0 = p0 - turretPos;
            float c = rel0.LengthSquared() - (radiusPx * radiusPx);
            if (c < -1e-2f)
            {
                // One-way pass-through: projectiles originating inside the turret umbrella are never blocked
                return false;
            }

            Vector2 seg = p1 - p0;
            float a = seg.LengthSquared();
            if (a < 1e-10f)
            {
                return false;
            }

            float b = 2f * Vector2.Dot(rel0, seg);
            float disc = b * b - 4f * a * c;
            if (disc < 0f)
            {
                return false;
            }

            float t0 = (-b - MathF.Sqrt(disc)) / (2f * a);
            if (t0 < 0f && t0 > -1e-3f)
            {
                t0 = 0f;
            }
            if (t0 < 0f || t0 > 1f)
            {
                return false;
            }

            Vector2 candidate = p0 + seg * t0;
            Vector2 radial = candidate - turretPos;
            if (Vector2.Dot(seg, radial) >= 0f)
            {
                return false;
            }

            float angle = VectorToAngleDeg(radial);
            if (!IsAngleInArc(angle, facingDeg, effectiveArcDeg))
            {
                return false;
            }

            hitPoint = candidate;
            tAlongSegment = t0;
            hitAngleDeg = angle;
            return true;
        }

        /// <summary>
        /// Hitscan ray intersection against a turret-anchored local circular shield arc with one-way inward entry.
        /// </summary>
        public static bool TryIntersectRayTurretArc(
            Vector2 origin,
            Vector2 unitDir,
            float maxRangePx,
            Vector2 turretPos,
            float radiusPx,
            float facingDeg,
            float effectiveArcDeg,
            out Vector2 hitPoint,
            out float distanceAlongRay,
            out float hitAngleDeg)
        {
            hitPoint = Vector2.Zero;
            distanceAlongRay = 0f;
            hitAngleDeg = 0f;

            if (!IsFiniteVec(origin) || !IsFiniteVec(turretPos) || !float.IsFinite(maxRangePx) || maxRangePx <= Epsilon)
            {
                return false;
            }

            if (!TryNormalize(unitDir, out Vector2 dir, 1e-10f))
            {
                return false;
            }

            if (!TryIntersectSegmentTurretArc(
                origin,
                origin + dir * maxRangePx,
                turretPos,
                radiusPx,
                facingDeg,
                effectiveArcDeg,
                out hitPoint,
                out float t,
                out hitAngleDeg))
            {
                return false;
            }

            distanceAlongRay = t * maxRangePx;
            return true;
        }

        // ---- Personal 360° Full-Body Oriented Aura Envelope ----

        /// <summary>
        /// Single limb sample (world position + directional aura clearances) used to fit a full-body
        /// oriented personal 360° shield ellipse around a character in any posture (standing, walking,
        /// crouching, climbing, swimming, or ragdolling).
        /// </summary>
        public readonly struct BodyLimbSample
        {
            public readonly Vector2 WorldPos;
            public readonly float TopClearancePx;
            public readonly float BottomClearancePx;
            public readonly float LateralClearancePx;
            public readonly bool ClampLateralReach;

            public BodyLimbSample(
                Vector2 worldPos,
                float topClearancePx,
                float bottomClearancePx,
                float lateralClearancePx,
                bool clampLateralReach = false)
            {
                WorldPos = worldPos;
                TopClearancePx = topClearancePx;
                BottomClearancePx = bottomClearancePx;
                LateralClearancePx = lateralClearancePx;
                ClampLateralReach = clampLateralReach;
            }
        }

        /// <summary>
        /// World-space oriented ellipse fitted to a character's full body from head/helmet to boots.
        /// </summary>
        public readonly struct OrientedBodyEnvelope
        {
            public readonly Vector2 CenterWorld;
            public readonly Vector2 AxisUpWorld;
            public readonly float MajorRadiusPx;
            public readonly float MinorRadiusPx;

            public OrientedBodyEnvelope(Vector2 centerWorld, Vector2 axisUpWorld, float majorRadiusPx, float minorRadiusPx)
            {
                CenterWorld = centerWorld;
                AxisUpWorld = axisUpWorld;
                MajorRadiusPx = majorRadiusPx;
                MinorRadiusPx = minorRadiusPx;
            }
        }

        /// <summary>
        /// Fallback full-body upright envelope anchored around human hips/belt (<c>Torso - 29 px</c>)
        /// when ragdoll limb data is unavailable or <c>SimplePhysicsEnabled</c> is active.
        /// </summary>
        public static OrientedBodyEnvelope CreateDefaultPersonal360Envelope(Vector2 torsoWorldPos)
            => new OrientedBodyEnvelope(torsoWorldPos + new Vector2(0f, -29f), new Vector2(0f, 1f), 104f, 48f);

        private static bool TryProjectLimbSample(
            in BodyLimbSample s,
            Vector2 torsoWorldPos,
            Vector2 axisUp,
            Vector2 axisRight,
            out float u,
            out float v,
            out float top,
            out float bot,
            out float lat)
        {
            if (!IsFiniteVec(s.WorldPos))
            {
                u = v = top = bot = lat = 0f;
                return false;
            }

            Vector2 d = s.WorldPos - torsoWorldPos;
            u = Vector2.Dot(d, axisUp);
            v = Vector2.Dot(d, axisRight);
            if (!float.IsFinite(u) || !float.IsFinite(v))
            {
                top = bot = lat = 0f;
                return false;
            }

            if (s.ClampLateralReach)
            {
                v = Math.Clamp(v, -56f, 56f);
            }

            top = float.IsFinite(s.TopClearancePx) ? Math.Max(0f, s.TopClearancePx) : 0f;
            bot = float.IsFinite(s.BottomClearancePx) ? Math.Max(0f, s.BottomClearancePx) : 0f;
            lat = float.IsFinite(s.LateralClearancePx) ? Math.Max(0f, s.LateralClearancePx) : 0f;
            return true;
        }

        /// <summary>
        /// Fits a minimal spine-aligned full-body ellipse enclosing all valid <paramref name="samples"/>
        /// with their visual clearances while softly clamping outstretched hand/forearm lateral reach
        /// so aiming weapons or tools never balloons the aura.
        /// </summary>
        public static OrientedBodyEnvelope FitOrientedBodyEnvelope(
            ReadOnlySpan<BodyLimbSample> samples,
            Vector2 torsoWorldPos,
            Vector2 spineBottomWorld,
            Vector2 spineTopWorld,
            bool hasValidSpine)
        {
            if (samples.Length == 0 || !IsFiniteVec(torsoWorldPos))
            {
                return CreateDefaultPersonal360Envelope(IsFiniteVec(torsoWorldPos) ? torsoWorldPos : Vector2.Zero);
            }

            Vector2 axisUp = new Vector2(0f, 1f);
            if (hasValidSpine && IsFiniteVec(spineBottomWorld) && IsFiniteVec(spineTopWorld) &&
                TryNormalize(spineTopWorld - spineBottomWorld, out Vector2 spineUnit, minLenSq: 16f))
            {
                axisUp = spineUnit;
            }

            // World +Y up right-hand normal perpendicular to axisUp
            Vector2 axisRight = new Vector2(axisUp.Y, -axisUp.X);

            float minU = float.PositiveInfinity;
            float maxU = float.NegativeInfinity;
            float minV = float.PositiveInfinity;
            float maxV = float.NegativeInfinity;
            int validCount = 0;

            for (int i = 0; i < samples.Length; i++)
            {
                if (!TryProjectLimbSample(in samples[i], torsoWorldPos, axisUp, axisRight, out float u, out float v, out float top, out float bot, out float lat))
                {
                    continue;
                }

                if (u - bot < minU) { minU = u - bot; }
                if (u + top > maxU) { maxU = u + top; }
                if (v - lat < minV) { minV = v - lat; }
                if (v + lat > maxV) { maxV = v + lat; }
                validCount++;
            }

            if (validCount == 0 || !float.IsFinite(minU) || !float.IsFinite(maxU) || !float.IsFinite(minV) || !float.IsFinite(maxV))
            {
                return CreateDefaultPersonal360Envelope(torsoWorldPos);
            }

            float centerU = 0.5f * (minU + maxU);
            float centerV = 0.5f * (minV + maxV);
            float majorR = Math.Clamp(0.5f * (maxU - minU) + 2f, 56f, 134f);
            float minorR = Math.Clamp(0.5f * (maxV - minV) + 6f, 40f, 76f);

            // Minimal elliptical containment pass over each limb's 4 cardinal clearance points so
            // feet, knees, and head never poke outside the curved ends of the ellipse.
            float invMajorSq = 1f / (majorR * majorR);
            float invMinorSq = 1f / (minorR * minorR);
            float maxNormSq = 1f;

            for (int i = 0; i < samples.Length; i++)
            {
                if (!TryProjectLimbSample(in samples[i], torsoWorldPos, axisUp, axisRight, out float u, out float v, out float top, out float bot, out float lat))
                {
                    continue;
                }

                float du = u - centerU;
                float dv = v - centerV;

                float duTop = du + top;
                float duBot = du - bot;
                float dvPos = dv + lat;
                float dvNeg = dv - lat;

                float nTop = duTop * duTop * invMajorSq + dv * dv * invMinorSq;
                float nBot = duBot * duBot * invMajorSq + dv * dv * invMinorSq;
                float nPos = du * du * invMajorSq + dvPos * dvPos * invMinorSq;
                float nNeg = du * du * invMajorSq + dvNeg * dvNeg * invMinorSq;

                if (nTop > maxNormSq) { maxNormSq = nTop; }
                if (nBot > maxNormSq) { maxNormSq = nBot; }
                if (nPos > maxNormSq) { maxNormSq = nPos; }
                if (nNeg > maxNormSq) { maxNormSq = nNeg; }
            }

            if (maxNormSq > 1f)
            {
                float scale = Math.Clamp(MathF.Sqrt(maxNormSq), 1f, 1.18f);
                majorR = Math.Min(138f, majorR * scale);
                minorR = Math.Min(80f, minorR * scale);
            }

            Vector2 centerWorld = torsoWorldPos + axisUp * centerU + axisRight * centerV;
            return new OrientedBodyEnvelope(centerWorld, axisUp, majorR, minorR);
        }

        // ---- Hull-Conformal Submarine 360° Adaptive Rounded Box & Kinetic Rim Repulsion ----

        /// <summary>
        /// Mild aesthetic corner bevel floor (px) applied only to boxy/rectangular submarines
        /// (e.g. Dugong, Aegis Proving Ground) so rounded corners look sleek while keeping bow/top
        /// overhang dramatically tighter than an ellipse (~77 px vs ~547-756 px).
        /// Tapered submarines (Orca, Winterhalter, Berilia) naturally exceed this floor at exact +pad.
        /// </summary>
        public const float DefaultSubmarineMinCornerFloorPx = 65f;

        /// <summary>
        /// Exact Minkowski-expanded rounded rectangle (inner core box <c>[-InnerHalfW, InnerHalfW] x [-InnerHalfH, InnerHalfH]</c>
        /// dilated by circle of radius <c>CornerR</c>) used as the single source of truth for submarine 360° core
        /// projectile/laser/explosion interception, kinetic rim repulsion, world rendering, Sonar, and Console MiniMap.
        /// </summary>
        public readonly struct SubmarineEnvelope
        {
            public readonly Vector2 Center;
            public readonly float HalfW;
            public readonly float HalfH;
            public readonly float CornerR;
            public readonly float InnerHalfW;
            public readonly float InnerHalfH;

            public SubmarineEnvelope(Vector2 center, float halfW, float halfH, float cornerR)
            {
                Center = IsFiniteVec(center) ? center : Vector2.Zero;
                HalfW = float.IsFinite(halfW) ? Math.Max(1f, halfW) : 1f;
                HalfH = float.IsFinite(halfH) ? Math.Max(1f, halfH) : 1f;
                float maxCorner = 0.99f * Math.Min(HalfW, HalfH);
                float minCorner = Math.Min(1f, maxCorner);
                float safeCornerR = float.IsFinite(cornerR) ? cornerR : minCorner;
                CornerR = Math.Clamp(safeCornerR, minCorner, maxCorner);
                InnerHalfW = Math.Max(0f, HalfW - CornerR);
                InnerHalfH = Math.Max(0f, HalfH - CornerR);
            }
        }

        /// <summary>
        /// Closed-form O(N) adaptive rounded-box fit around a submarine's hull bounds and convex hull vertices.
        /// Guarantees every vertex in <paramref name="hullVerticesWorld"/> has at least <paramref name="paddingPx"/>
        /// perpendicular clearance outside the hull while eliminating ellipse corner bloat.
        /// </summary>
        public static SubmarineEnvelope FitAdaptiveRoundedBox(
            Vector2 center,
            float baseHalfW,
            float baseHalfH,
            ReadOnlySpan<Vector2> hullVerticesWorld,
            float paddingPx,
            float minCornerFloorPx = DefaultSubmarineMinCornerFloorPx)
        {
            Vector2 safeCenter = IsFiniteVec(center) ? center : Vector2.Zero;
            float hw = float.IsFinite(baseHalfW) ? Math.Max(64f, baseHalfW) : 64f;
            float hh = float.IsFinite(baseHalfH) ? Math.Max(48f, baseHalfH) : 48f;
            float pad = float.IsFinite(paddingPx) ? Math.Max(16f, paddingPx) : 50f;

            // Expand baseHalfW/baseHalfH if any hull vertex lies slightly outside Borders
            int validVerts = 0;
            for (int i = 0; i < hullVerticesWorld.Length; i++)
            {
                Vector2 v = hullVerticesWorld[i];
                if (!IsFiniteVec(v)) { continue; }
                float ax = Math.Abs(v.X - safeCenter.X);
                float ay = Math.Abs(v.Y - safeCenter.Y);
                if (!float.IsFinite(ax) || !float.IsFinite(ay)) { continue; }
                if (ax > hw) { hw = ax; }
                if (ay > hh) { hh = ay; }
                validVerts++;
            }

            float minDim = Math.Min(hw, hh);
            float maxBevelCap = 0.65f * minDim;
            float minFloor = float.IsFinite(minCornerFloorPx)
                ? Math.Clamp(minCornerFloorPx, 0f, maxBevelCap)
                : 0f;

            if (validVerts == 0)
            {
                float fallbackCr = Math.Clamp(Math.Max(minFloor, 0.30f * minDim), 1f, maxBevelCap);
                return new SubmarineEnvelope(safeCenter, hw + pad, hh + pad, fallbackCr + pad);
            }

            // Closed-form maximum corner bevel cr that encloses all hull vertices with ZERO bow/top overhang bloat:
            // (cr - dx)^2 + (cr - dy)^2 <= cr^2  ==>  cr <= dx + dy + sqrt(2 * dx * dy)
            float crExact = maxBevelCap;
            for (int i = 0; i < hullVerticesWorld.Length; i++)
            {
                Vector2 v = hullVerticesWorld[i];
                if (!IsFiniteVec(v)) { continue; }
                float dx = Math.Max(0f, hw - Math.Abs(v.X - safeCenter.X));
                float dy = Math.Max(0f, hh - Math.Abs(v.Y - safeCenter.Y));
                float crV = dx + dy + MathF.Sqrt(2f * dx * dy);
                if (crV < crExact)
                {
                    crExact = crV;
                }
            }

            float effCr = Math.Max(crExact, minFloor);
            float innerBx = Math.Max(0f, hw - effCr);
            float innerBy = Math.Max(0f, hh - effCr);

            // When minCornerFloorPx > crExact (boxy subs), find exact minimum corner radius R_pre >= effCr
            // that strictly encloses every hull vertex around inner core (innerBx, innerBy) before adding +pad.
            float preCornerR = effCr;
            if (effCr > crExact + 1e-3f)
            {
                float maxVertDist = effCr;
                for (int i = 0; i < hullVerticesWorld.Length; i++)
                {
                    Vector2 v = hullVerticesWorld[i];
                    if (!IsFiniteVec(v)) { continue; }
                    float qx = Math.Max(0f, Math.Abs(v.X - safeCenter.X) - innerBx);
                    float qy = Math.Max(0f, Math.Abs(v.Y - safeCenter.Y) - innerBy);
                    float d = MathF.Sqrt(qx * qx + qy * qy);
                    if (d > maxVertDist) { maxVertDist = d; }
                }
                preCornerR = maxVertDist;
            }

            float cornerR = preCornerR + pad;
            float outerHalfW = innerBx + cornerR;
            float outerHalfH = innerBy + cornerR;
            return new SubmarineEnvelope(safeCenter, outerHalfW, outerHalfH, cornerR);
        }

        /// <summary>
        /// Smooth soft-start electrical load ramp applied when a 360° Submarine Shield Core toggles ON,
        /// ramping from <paramref name="startFraction"/> (20%) to 100% over <paramref name="rampDurationSec"/> (1.5 s)
        /// to prevent sudden reactor grid voltage shocks and junction-box fires on vanilla fission submarines.
        /// </summary>
        public static float ComputeCoreSoftStartMultiplier(
            double elapsedSec,
            double rampDurationSec = 1.5,
            float startFraction = 0.20f)
        {
            float floor = float.IsFinite(startFraction) ? Math.Clamp(startFraction, 0.05f, 1.0f) : 0.20f;
            if (!double.IsFinite(elapsedSec) || elapsedSec <= 0.0) { return floor; }
            if (!double.IsFinite(rampDurationSec) || rampDurationSec <= 1e-4) { return 1.0f; }
            double t = Math.Clamp(elapsedSec / rampDurationSec, 0.0, 1.0);
            return Math.Clamp(floor + (1.0f - floor) * (float)t, floor, 1.0f);
        }

        private sealed class CachedRoundedBoxEntry
        {
            public Rectangle Borders;
            public int HullVertCount;
            public bool FlippedX;
            public float PaddingPx;
            public float LocalCenterX;
            public float LocalCenterY;
            public float HalfW;
            public float HalfH;
            public float CornerR;
            public bool Valid;
        }

        private static readonly ConditionalWeakTable<Submarine, CachedRoundedBoxEntry> RoundedBoxCache =
            new ConditionalWeakTable<Submarine, CachedRoundedBoxEntry>();

        /// <summary>Invalidates cached local rounded-box geometry for <paramref name="sub"/> (e.g. after <c>Submarine.FlipX</c>).</summary>
        internal static void InvalidateSubmarineEnvelopeCache(Submarine? sub)
        {
            if (sub != null)
            {
                RoundedBoxCache.Remove(sub);
            }
        }

        /// <summary>Clears all cached submarine rounded-box envelope entries on world unload / plugin teardown.</summary>
        internal static void ClearSubmarineEnvelopeCache()
        {
            RoundedBoxCache.Clear();
        }

        /// <summary>
        /// Computes a submarine's tight hull-conformal adaptive rounded-box 360° shield envelope.
        /// Caches static local hull bounds per <see cref="Submarine"/> (invalidated on <c>FlipX</c> or dimension/padding changes)
        /// for O(1) zero-allocation lookups even on custom submarines with &gt;64 hull vertices.
        /// Pass <paramref name="useDrawPosition"/> = <c>true</c> from client renderers so the shield
        /// tracks <c>sub.DrawPosition</c> smoothly without sub-motion jitter.
        /// </summary>
        public static bool TryGetSubmarineRoundedBox(
            Submarine? sub,
            float paddingPx,
            out SubmarineEnvelope env,
            bool useDrawPosition = false)
        {
            if (!TryGetSubmarineBounds(sub, useDrawPosition, out Vector2 subOrigin, out float localCenterX, out float localCenterY, out Vector2 centerWorld, out Rectangle borders))
            {
                env = default;
                return false;
            }

            float pad = float.IsFinite(paddingPx) ? Math.Max(16f, paddingPx) : 50f;
            var hullVerts = sub!.SubBody.HullVertices;
            int vertCount = hullVerts?.Count ?? 0;
            bool flippedX = sub.FlippedX;

            if (RoundedBoxCache.TryGetValue(sub, out var cached) &&
                cached.Valid &&
                cached.Borders == borders &&
                cached.HullVertCount == vertCount &&
                cached.FlippedX == flippedX &&
                MathF.Abs(cached.PaddingPx - pad) <= 0.01f)
            {
                env = new SubmarineEnvelope(
                    subOrigin + new Vector2(cached.LocalCenterX, cached.LocalCenterY),
                    cached.HalfW,
                    cached.HalfH,
                    cached.CornerR);
                return true;
            }

            float halfW = Math.Max(64f, borders.Width * 0.5f);
            float halfH = Math.Max(48f, borders.Height * 0.5f);
            Vector2 localCenter = new Vector2(localCenterX, localCenterY);

            SubmarineEnvelope localEnv;
            if (hullVerts != null && vertCount > 0)
            {
                Span<Vector2> localVerts = vertCount <= 64 ? stackalloc Vector2[vertCount] : new Vector2[vertCount];
                for (int i = 0; i < vertCount; i++)
                {
                    localVerts[i] = ConvertUnits.ToDisplayUnits(hullVerts[i]);
                }
                localEnv = FitAdaptiveRoundedBox(localCenter, halfW, halfH, localVerts, pad);
            }
            else
            {
                localEnv = FitAdaptiveRoundedBox(localCenter, halfW, halfH, ReadOnlySpan<Vector2>.Empty, pad);
            }

            var entry = RoundedBoxCache.GetOrCreateValue(sub);
            entry.Borders = borders;
            entry.HullVertCount = vertCount;
            entry.FlippedX = flippedX;
            entry.PaddingPx = pad;
            entry.LocalCenterX = localEnv.Center.X;
            entry.LocalCenterY = localEnv.Center.Y;
            entry.HalfW = localEnv.HalfW;
            entry.HalfH = localEnv.HalfH;
            entry.CornerR = localEnv.CornerR;
            entry.Valid = true;

            env = new SubmarineEnvelope(centerWorld, localEnv.HalfW, localEnv.HalfH, localEnv.CornerR);
            return true;
        }

        /// <summary>
        /// Exact closed-form signed distance function (SDF) for a <see cref="SubmarineEnvelope"/> rounded box:
        /// returns <c>&lt; 0</c> strictly inside, <c>0</c> on the surface, and <c>&gt; 0</c> outside,
        /// along with the exact closest point on the shield boundary and unit outward normal.
        /// </summary>
        public static float EvaluateRoundedBoxSdf(
            Vector2 point,
            in SubmarineEnvelope env,
            out Vector2 closestSurfacePoint,
            out Vector2 outwardNormal)
        {
            float dx = point.X - env.Center.X;
            float dy = point.Y - env.Center.Y;
            float bx = env.InnerHalfW;
            float by = env.InnerHalfH;
            float r = env.CornerR;

            float absX = Math.Abs(dx);
            float absY = Math.Abs(dy);

            // Outside inner core rectangle (always true everywhere near or outside the rim!)
            if (absX > bx || absY > by)
            {
                float clampedX = Math.Clamp(dx, -bx, bx);
                float clampedY = Math.Clamp(dy, -by, by);
                float vx = dx - clampedX;
                float vy = dy - clampedY;
                float len = MathF.Sqrt(vx * vx + vy * vy);
                if (len > 1e-6f)
                {
                    float invLen = 1f / len;
                    outwardNormal = new Vector2(vx * invLen, vy * invLen);
                }
                else
                {
                    outwardNormal = Vector2.UnitY;
                }
                closestSurfacePoint = new Vector2(
                    env.Center.X + clampedX + outwardNormal.X * r,
                    env.Center.Y + clampedY + outwardNormal.Y * r);
                return len - r;
            }

            // Strictly inside inner core rectangle: push toward nearest flat face
            float qx = absX - bx; // <= 0
            float qy = absY - by; // <= 0
            if (qx > qy)
            {
                float sx = dx >= 0f ? 1f : -1f;
                outwardNormal = new Vector2(sx, 0f);
                closestSurfacePoint = new Vector2(env.Center.X + sx * env.HalfW, point.Y);
                return qx - r;
            }
            else
            {
                float sy = dy >= 0f ? 1f : -1f;
                outwardNormal = new Vector2(0f, sy);
                closestSurfacePoint = new Vector2(point.X, env.Center.Y + sy * env.HalfH);
                return qy - r;
            }
        }

        /// <summary>Returns true if <paramref name="point"/> lies inside or on the rounded-box boundary.</summary>
        public static bool IsPointInsideRoundedBox(Vector2 point, in SubmarineEnvelope env)
        {
            float dx = Math.Abs(point.X - env.Center.X) - env.InnerHalfW;
            float dy = Math.Abs(point.Y - env.Center.Y) - env.InnerHalfH;
            float qx = Math.Max(0f, dx);
            float qy = Math.Max(0f, dy);
            return (qx * qx + qy * qy) <= env.CornerR * env.CornerR;
        }

        private static bool TryIntersectLineAabb(
            Vector2 a,
            Vector2 d,
            float halfX,
            float halfY,
            out float tEnter,
            out float tExit)
        {
            tEnter = float.NegativeInfinity;
            tExit = float.PositiveInfinity;
            if (!IsFiniteVec(a) || !IsFiniteVec(d) || !float.IsFinite(halfX) || !float.IsFinite(halfY))
            {
                return false;
            }

            if (Math.Abs(d.X) < 1e-8f)
            {
                if (a.X < -halfX || a.X > halfX) { return false; }
            }
            else
            {
                float invX = 1f / d.X;
                float t1 = (-halfX - a.X) * invX;
                float t2 = (halfX - a.X) * invX;
                if (t1 > t2) { (t1, t2) = (t2, t1); }
                if (t1 > tEnter) { tEnter = t1; }
                if (t2 < tExit) { tExit = t2; }
                if (tEnter > tExit) { return false; }
            }

            if (Math.Abs(d.Y) < 1e-8f)
            {
                if (a.Y < -halfY || a.Y > halfY) { return false; }
            }
            else
            {
                float invY = 1f / d.Y;
                float t1 = (-halfY - a.Y) * invY;
                float t2 = (halfY - a.Y) * invY;
                if (t1 > t2) { (t1, t2) = (t2, t1); }
                if (t1 > tEnter) { tEnter = t1; }
                if (t2 < tExit) { tExit = t2; }
                if (tEnter > tExit) { return false; }
            }

            return true;
        }

        private static bool TryIntersectLineDisk(
            Vector2 a,
            Vector2 d,
            float cx,
            float cy,
            float radius,
            out float tEnter,
            out float tExit)
        {
            tEnter = 0f;
            tExit = 0f;
            float ox = a.X - cx;
            float oy = a.Y - cy;
            float aa = d.X * d.X + d.Y * d.Y;
            if (aa < 1e-10f) { return false; }
            float bb = 2f * (ox * d.X + oy * d.Y);
            float cc = ox * ox + oy * oy - radius * radius;
            float disc = bb * bb - 4f * aa * cc;
            if (disc < 0f) { return false; }
            float sqrtDisc = MathF.Sqrt(disc);
            float inv2A = 0.5f / aa;
            tEnter = (-bb - sqrtDisc) * inv2A;
            tExit = (-bb + sqrtDisc) * inv2A;
            return true;
        }

        /// <summary>
        /// Exact O(1) analytical swept segment intersection against a convex <see cref="SubmarineEnvelope"/> rounded box.
        /// Decomposes the rounded box into its exact convex union (2 orthogonal slabs + 4 corner disks) so there are
        /// zero corner seams and zero iterative solvers.
        /// Returns earliest entry <paramref name="tAlongSegment"/> in [0, 1], or boundary exit if <paramref name="p0"/> starts inside.
        /// </summary>
        public static bool TryIntersectSegmentRoundedBox(
            Vector2 p0,
            Vector2 p1,
            in SubmarineEnvelope env,
            out Vector2 hitPoint,
            out float tAlongSegment,
            out Vector2 outwardNormal)
        {
            hitPoint = Vector2.Zero;
            tAlongSegment = 0f;
            outwardNormal = Vector2.UnitY;

            if (!IsFiniteVec(p0) || !IsFiniteVec(p1) || !IsFiniteVec(env.Center) ||
                !float.IsFinite(env.HalfW) || !float.IsFinite(env.HalfH) || !float.IsFinite(env.CornerR) ||
                env.HalfW <= Epsilon || env.HalfH <= Epsilon || env.CornerR <= Epsilon)
            {
                return false;
            }

            Vector2 a = p0 - env.Center;
            Vector2 d = p1 - p0;
            if (d.LengthSquared() < 1e-10f)
            {
                float sdf = EvaluateRoundedBoxSdf(p0, in env, out _, out outwardNormal);
                if (Math.Abs(sdf) <= 1e-2f)
                {
                    hitPoint = p0;
                    tAlongSegment = 0f;
                    return true;
                }
                return false;
            }

            float unionEnter = float.PositiveInfinity;
            float unionExit = float.NegativeInfinity;
            bool hitAny = false;

            // 1. Horizontal slab [-HalfW, HalfW] x [-InnerHalfH, InnerHalfH]
            if (TryIntersectLineAabb(a, d, env.HalfW, env.InnerHalfH, out float t0, out float t1))
            {
                hitAny = true;
                if (t0 < unionEnter) { unionEnter = t0; }
                if (t1 > unionExit) { unionExit = t1; }
            }

            // 2. Vertical slab [-InnerHalfW, InnerHalfW] x [-HalfH, HalfH]
            if (TryIntersectLineAabb(a, d, env.InnerHalfW, env.HalfH, out t0, out t1))
            {
                hitAny = true;
                if (t0 < unionEnter) { unionEnter = t0; }
                if (t1 > unionExit) { unionExit = t1; }
            }

            // 3. Four corner disks at (+-InnerHalfW, +-InnerHalfH) of radius CornerR
            float bx = env.InnerHalfW;
            float by = env.InnerHalfH;
            float r = env.CornerR;

            if (TryIntersectLineDisk(a, d, bx, by, r, out t0, out t1))
            {
                hitAny = true;
                if (t0 < unionEnter) { unionEnter = t0; }
                if (t1 > unionExit) { unionExit = t1; }
            }
            if (TryIntersectLineDisk(a, d, -bx, by, r, out t0, out t1))
            {
                hitAny = true;
                if (t0 < unionEnter) { unionEnter = t0; }
                if (t1 > unionExit) { unionExit = t1; }
            }
            if (TryIntersectLineDisk(a, d, bx, -by, r, out t0, out t1))
            {
                hitAny = true;
                if (t0 < unionEnter) { unionEnter = t0; }
                if (t1 > unionExit) { unionExit = t1; }
            }
            if (TryIntersectLineDisk(a, d, -bx, -by, r, out t0, out t1))
            {
                hitAny = true;
                if (t0 < unionEnter) { unionEnter = t0; }
                if (t1 > unionExit) { unionExit = t1; }
            }

            if (!hitAny) { return false; }

            // Tolerate boundary-origin inward segments where float rounding leaves unionEnter slightly negative
            if (unionEnter < 0f && unionEnter > -1e-4f && unionExit > 0f &&
                EvaluateRoundedBoxSdf(p0, in env, out _, out _) >= -1e-2f)
            {
                unionEnter = 0f;
            }

            if (unionEnter >= 0f && unionEnter <= 1f)
            {
                tAlongSegment = unionEnter;
                hitPoint = p0 + d * unionEnter;
                EvaluateRoundedBoxSdf(hitPoint, in env, out _, out outwardNormal);
                return true;
            }

            if (unionExit >= 0f && unionExit <= 1f)
            {
                tAlongSegment = unionExit;
                hitPoint = p0 + d * unionExit;
                EvaluateRoundedBoxSdf(hitPoint, in env, out _, out outwardNormal);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Exact O(1) analytical hitscan ray intersection against a <see cref="SubmarineEnvelope"/> rounded box.
        /// </summary>
        public static bool TryIntersectRayRoundedBox(
            Vector2 origin,
            Vector2 unitDir,
            float maxRangePx,
            in SubmarineEnvelope env,
            out Vector2 hitPoint,
            out float distanceAlongRay,
            out Vector2 outwardNormal)
        {
            hitPoint = Vector2.Zero;
            distanceAlongRay = 0f;
            outwardNormal = Vector2.UnitY;

            if (!IsFiniteVec(origin) || !float.IsFinite(maxRangePx) || maxRangePx <= Epsilon) { return false; }
            if (!TryNormalize(unitDir, out Vector2 dir, 1e-10f)) { return false; }
            if (!TryIntersectSegmentRoundedBox(origin, origin + dir * maxRangePx, in env, out hitPoint, out float t, out outwardNormal))
            {
                return false;
            }

            distanceAlongRay = t * maxRangePx;
            return true;
        }

        /// <summary>
        /// Samples the exact boundary point and C1-continuous outward unit normal on a <see cref="SubmarineEnvelope"/>
        /// along polar world bearing <paramref name="bearingDeg"/> (0° bow/+X, 90° dorsal/+Y, 180° stern/-X, 270° ventral/-Y).
        /// Shared across world 30° Focus Mode arcs, Sonar, Console MiniMap, and hit ticks.
        /// </summary>
        public static void SampleRoundedBoxAtBearing(
            in SubmarineEnvelope env,
            float bearingDeg,
            out Vector2 surfacePoint,
            out Vector2 outwardNormal)
        {
            float rad = NormalizeAngleDeg(bearingDeg) * DegToRad;
            float ux = MathF.Cos(rad);
            float uy = MathF.Sin(rad);
            float ax = Math.Abs(ux);
            float ay = Math.Abs(uy);
            float bx = env.InnerHalfW;
            float by = env.InnerHalfH;
            float r = env.CornerR;

            // 1. Vertical bow/stern flat edge: x = +-HalfW, |y| <= InnerHalfH
            if (ax > 1e-6f)
            {
                float tVert = env.HalfW / ax;
                if (tVert * ay <= by + 1e-4f)
                {
                    surfacePoint = new Vector2(env.Center.X + ux * tVert, env.Center.Y + uy * tVert);
                    outwardNormal = new Vector2(ux >= 0f ? 1f : -1f, 0f);
                    return;
                }
            }

            // 2. Horizontal dorsal/ventral flat deck: y = +-HalfH, |x| <= InnerHalfW
            if (ay > 1e-6f)
            {
                float tHoriz = env.HalfH / ay;
                if (tHoriz * ax <= bx + 1e-4f)
                {
                    surfacePoint = new Vector2(env.Center.X + ux * tHoriz, env.Center.Y + uy * tHoriz);
                    outwardNormal = new Vector2(0f, uy >= 0f ? 1f : -1f);
                    return;
                }
            }

            // 3. Corner circular arc centered at (sx * bx, sy * by) with radius CornerR
            float sx = ux >= 0f ? 1f : -1f;
            float sy = uy >= 0f ? 1f : -1f;
            float bDot = ax * bx + ay * by;
            float c = bx * bx + by * by - r * r;
            float disc = Math.Max(0f, bDot * bDot - c);
            float tCorner = bDot + MathF.Sqrt(disc);

            float lx = ux * tCorner;
            float ly = uy * tCorner;
            surfacePoint = new Vector2(env.Center.X + lx, env.Center.Y + ly);

            float nx = lx - sx * bx;
            float ny = ly - sy * by;
            float nLen = MathF.Sqrt(nx * nx + ny * ny);
            outwardNormal = nLen > 1e-6f
                ? new Vector2(nx / nLen, ny / nLen)
                : new Vector2(ux, uy);
        }

        /// <summary>
        /// One-way outward friendly-fire rule for <see cref="SubmarineEnvelope"/> rounded boxes using the exact
        /// convex outward surface normal at <paramref name="hitPos"/> (and <paramref name="launchPos"/> for outside grazing shots).
        /// </summary>
        public static bool IsOutwardFriendlyShot(
            Vector2 launchPos,
            Vector2 hitPos,
            Vector2 vel,
            in SubmarineEnvelope env,
            bool originInside,
            bool isFriendly)
        {
            if (!isFriendly) { return false; }

            EvaluateRoundedBoxSdf(hitPos, in env, out _, out Vector2 hitOutward);
            float dot = Vector2.Dot(vel, hitOutward);
            if (originInside)
            {
                return dot >= -Epsilon;
            }

            EvaluateRoundedBoxSdf(launchPos, in env, out _, out Vector2 launchOutward);
            return dot > Epsilon && Vector2.Dot(launchOutward, vel) > 0f;
        }

        /// <summary>
        /// Smooth mass-resistance factor for kinetic shield rim repulsion across Barotrauma's creature hierarchy:
        /// Human/Crawler/Mudraptor (~1.10-1.15), Hammerhead (~0.49), Moloch (~0.29), Latcher/Charybdis/Endworm (~0.16-0.21).
        /// </summary>
        public static float ComputeRimRepulsionMassFactor(float mass)
        {
            float safeMass = float.IsFinite(mass) ? Math.Max(10f, mass) : 25f;
            return Math.Clamp(MathF.Pow(25f / safeMass, 0.34f), 0.16f, 1.15f);
        }

        /// <summary>
        /// Computes the uniform outward velocity change <c>deltaV</c> (Farseer sim units, m/s) needed to arrest inward
        /// relative momentum and bounce a hostile creature off a shield rim without boosting retreating targets.
        /// </summary>
        public static Vector2 ComputeRimBounceDeltaV(
            Vector2 relVelSim,
            Vector2 outwardNormalWorld,
            float mass,
            float boostMult,
            float maxOutwardSpeedCap,
            out float inwardRelSpeedSim,
            float baseTargetSpeedSim = 7.0f)
        {
            inwardRelSpeedSim = 0f;
            if (!TryNormalize(outwardNormalWorld, out Vector2 n)) { return Vector2.Zero; }
            Vector2 safeRel = IsFiniteVec(relVelSim) ? relVelSim : Vector2.Zero;

            float outwardRelSpeed = Vector2.Dot(safeRel, n);
            inwardRelSpeedSim = Math.Max(0f, -outwardRelSpeed);

            float massFactor = ComputeRimRepulsionMassFactor(mass);
            float safeBoost = float.IsFinite(boostMult) ? Math.Clamp(boostMult, 0.2f, 3.0f) : 1.0f;
            float safeCap = float.IsFinite(maxOutwardSpeedCap) ? Math.Clamp(maxOutwardSpeedCap, 1.0f, 18.0f) : 13.5f;
            float safeBase = float.IsFinite(baseTargetSpeedSim) ? Math.Max(0.5f, baseTargetSpeedSim) : 7.0f;

            float targetOutSpeed = Math.Clamp(
                safeBase * massFactor * safeBoost + inwardRelSpeedSim * (0.35f * massFactor),
                0.8f,
                safeCap);

            // Never accelerate a creature that is already retreating faster than targetOutSpeed
            if (outwardRelSpeed >= targetOutSpeed)
            {
                return Vector2.Zero;
            }

            // Arrest inward speed proportionally to mass resistance so Abyssals grind through momentum naturally
            float cancelRatio = Math.Clamp(0.30f + 0.70f * massFactor, 0.35f, 1.0f);
            float cancelInward = inwardRelSpeedSim * cancelRatio;
            float accelOutward = Math.Max(0f, targetOutSpeed - Math.Max(0f, outwardRelSpeed));
            float pushMag = Math.Clamp(cancelInward + accelOutward, 0.4f, safeCap + inwardRelSpeedSim);
            return n * pushMag;
        }

        /// <summary>
        /// Strict anti-cheese shield HP drain per rim-contact tick (0.40 s cooldown), scaling with creature mass and
        /// inward ram velocity so grinding or swarming monsters always consume shield HP and reset Recharge Delay:
        /// Crawler/Mudraptor (~35-42 HP), Hammerhead (~122 HP), Moloch (~230 HP), Abyssals (260 HP cap).
        /// </summary>
        public static float ComputeRimContactDrain(float mass, float inwardRelSpeedSim)
        {
            float safeMass = float.IsFinite(mass) ? Math.Max(1f, mass) : 15f;
            float safeInward = float.IsFinite(inwardRelSpeedSim) ? Math.Max(0f, inwardRelSpeedSim) : 0f;
            float drain = 12f
                + 3.0f * MathF.Pow(safeMass, 0.56f)
                + 2.8f * safeInward * MathF.Sqrt(safeMass / 20f);
            return Math.Clamp(drain, 14f, 260f);
        }

        // ---- Hardlight Breach-Seal Deterministic Capping, Room Scoping, Spillover & Traffic-Light Visuals ----

        /// <summary>
        /// Value-type exterior breach candidate in submarine-local coordinates for deterministic MP-safe
        /// severity prioritization and per-projector capping (never uses unsynced dynamic <c>Gap.ID</c>).
        /// </summary>
        public readonly struct BreachGapCandidate
        {
            public readonly int GapIndex;
            public readonly int SubmarineKey;
            public readonly int TargetHullKey;
            public readonly Vector2 SubLocalPos;
            public readonly Rectangle SubLocalRect;
            public readonly float SeverityScore;

            public BreachGapCandidate(
                int gapIndex,
                int submarineKey,
                int targetHullKey,
                Vector2 subLocalPos,
                Rectangle subLocalRect,
                float size,
                float open)
            {
                GapIndex = gapIndex;
                SubmarineKey = submarineKey;
                TargetHullKey = targetHullKey;
                SubLocalPos = subLocalPos;
                SubLocalRect = subLocalRect;
                float safeSize = float.IsFinite(size) ? Math.Max(0f, size) : 0f;
                float safeOpen = float.IsFinite(open) ? Math.Clamp(open, 0f, 1f) : 0f;
                // Mirrors Barotrauma Gap.GetWaterFlowFromOutside water inflow scaling (Size * Open^2)
                SeverityScore = safeSize * safeOpen * safeOpen;
            }
        }

        /// <summary>
        /// Value-type operational <c>subshield_breachseal</c> candidate referencing a slice of eligible
        /// room/linked-hull keys in an external flat buffer.
        /// </summary>
        public readonly struct BreachSealCandidate
        {
            public readonly int SealIndex;
            public readonly ushort ItemId;
            public readonly int SubmarineKey;
            public readonly Vector2 SubLocalPos;
            public readonly float RadiusPx;
            public readonly int MaxSealedBreaches;
            public readonly bool SameRoomOnly;
            public readonly int AllowedHullsStart;
            public readonly int AllowedHullsCount;

            public BreachSealCandidate(
                int sealIndex,
                ushort itemId,
                int submarineKey,
                Vector2 subLocalPos,
                float radiusPx,
                int maxSealedBreaches,
                bool sameRoomOnly,
                int allowedHullsStart,
                int allowedHullsCount)
            {
                SealIndex = sealIndex;
                ItemId = itemId;
                SubmarineKey = submarineKey;
                SubLocalPos = subLocalPos;
                RadiusPx = float.IsFinite(radiusPx) ? Math.Max(1f, radiusPx) : 300f;
                MaxSealedBreaches = Math.Max(0, maxSealedBreaches);
                SameRoomOnly = sameRoomOnly;
                AllowedHullsStart = Math.Max(0, allowedHullsStart);
                AllowedHullsCount = Math.Max(0, allowedHullsCount);
            }
        }

        private static readonly Comparison<BreachGapCandidate> BreachGapPriorityComparison =
            static (a, b) => CompareBreachGapPriority(in a, in b);

        /// <summary>
        /// Strict weak ordering for exterior hull breaches: highest water inflow severity (<c>Size * Open^2</c>) first,
        /// deterministically tie-broken by submarine-local <c>Gap.Rect</c> geometry (identical across Server and MP Clients).
        /// </summary>
        public static int CompareBreachGapPriority(in BreachGapCandidate a, in BreachGapCandidate b)
        {
            int sev = b.SeverityScore.CompareTo(a.SeverityScore);
            if (sev != 0) { return sev; }

            int rx = a.SubLocalRect.X.CompareTo(b.SubLocalRect.X);
            if (rx != 0) { return rx; }

            int ry = a.SubLocalRect.Y.CompareTo(b.SubLocalRect.Y);
            if (ry != 0) { return ry; }

            int rw = a.SubLocalRect.Width.CompareTo(b.SubLocalRect.Width);
            if (rw != 0) { return rw; }

            int rh = a.SubLocalRect.Height.CompareTo(b.SubLocalRect.Height);
            if (rh != 0) { return rh; }

            return a.GapIndex.CompareTo(b.GapIndex);
        }

        /// <summary>
        /// Deterministically assigns prioritized exterior hull breaches to eligible operational Breach-Seal projectors
        /// respecting per-projector radius, optional same-room hull scoping, and per-projector breach caps —
        /// with automatic spillover to secondary overlapping projectors when the nearest unit reaches capacity.
        /// </summary>
        public static void AssignBreachSealGaps(
            List<BreachGapCandidate> gapCandidates,
            ReadOnlySpan<BreachSealCandidate> seals,
            ReadOnlySpan<int> allowedHullKeys,
            Span<int> sealAssignedCounts,
            List<(int GapIndex, int SealIndex)> assignments)
        {
            assignments?.Clear();
            sealAssignedCounts.Clear();
            if (assignments == null || gapCandidates == null || gapCandidates.Count == 0 ||
                seals.Length == 0 || sealAssignedCounts.Length < seals.Length)
            {
                return;
            }

            if (gapCandidates.Count > 1)
            {
                gapCandidates.Sort(BreachGapPriorityComparison);
            }

            for (int g = 0; g < gapCandidates.Count; g++)
            {
                BreachGapCandidate gap = gapCandidates[g];
                int bestSealPos = -1;
                float bestDistSq = float.MaxValue;
                ushort bestItemId = ushort.MaxValue;

                for (int s = 0; s < seals.Length; s++)
                {
                    ref readonly BreachSealCandidate seal = ref seals[s];
                    if (seal.SubmarineKey != gap.SubmarineKey) { continue; }
                    if (seal.MaxSealedBreaches > 0 && sealAssignedCounts[s] >= seal.MaxSealedBreaches) { continue; }

                    if (seal.SameRoomOnly)
                    {
                        if (gap.TargetHullKey <= 0 || seal.AllowedHullsCount <= 0) { continue; }
                        int end = Math.Min(allowedHullKeys.Length, seal.AllowedHullsStart + seal.AllowedHullsCount);
                        bool hullMatches = false;
                        for (int h = seal.AllowedHullsStart; h < end; h++)
                        {
                            if (allowedHullKeys[h] == gap.TargetHullKey)
                            {
                                hullMatches = true;
                                break;
                            }
                        }
                        if (!hullMatches) { continue; }
                    }

                    float distSq = Vector2.DistanceSquared(seal.SubLocalPos, gap.SubLocalPos);
                    if (!float.IsFinite(distSq) || distSq > seal.RadiusPx * seal.RadiusPx) { continue; }

                    if (bestSealPos < 0 || distSq < bestDistSq || (distSq == bestDistSq && seal.ItemId < bestItemId))
                    {
                        bestDistSq = distSq;
                        bestItemId = seal.ItemId;
                        bestSealPos = s;
                    }
                }

                if (bestSealPos >= 0)
                {
                    sealAssignedCounts[bestSealPos]++;
                    assignments.Add((gap.GapIndex, seals[bestSealPos].SealIndex));
                }
            }
        }

        /// <summary>Canonical visual status buckets for <c>subshield_breachseal</c> Option A Traffic-Light indicators.</summary>
        public enum BreachSealVisualKind
        {
            DetachedOff,
            MountedOff,
            ArmedStandby,
            Sealing,
            SealingAtCap,
            LowVoltage,
            LowHp,
            Collapsed,
            EmpDisrupted
        }

        /// <summary>
        /// Pure visual descriptor for <c>subshield_breachseal</c>'s neutral-white emissive <c>LightComponent</c>
        /// and post-lighting bezel status ring (shared between <c>ShieldWorldRenderer</c> and <c>SelfTests</c>).
        /// </summary>
        public readonly struct BreachSealLightVisual
        {
            public readonly BreachSealVisualKind Kind;
            public readonly bool LightOn;
            public readonly Color LightColor;
            public readonly float RangePx;
            public readonly float PulseFrequency;
            public readonly float PulseAmount;
            public readonly bool DrawBezelRing;
            public readonly Color BezelRingColor;
            public readonly float BezelRingAlpha;
            public readonly bool BezelRingPulse;

            public BreachSealLightVisual(
                BreachSealVisualKind kind,
                bool lightOn,
                Color lightColor,
                float rangePx,
                float pulseFrequency,
                float pulseAmount,
                bool drawBezelRing,
                Color bezelRingColor,
                float bezelRingAlpha,
                bool bezelRingPulse)
            {
                Kind = kind;
                LightOn = lightOn;
                LightColor = lightColor;
                RangePx = rangePx;
                PulseFrequency = pulseFrequency;
                PulseAmount = pulseAmount;
                DrawBezelRing = drawBezelRing;
                BezelRingColor = bezelRingColor;
                BezelRingAlpha = bezelRingAlpha;
                BezelRingPulse = bezelRingPulse;
            }
        }

        private static readonly BreachSealLightVisual VisualDetachedOff = new BreachSealLightVisual(
            BreachSealVisualKind.DetachedOff, false, Color.Transparent, 0f, 0f, 0f, false, Color.Transparent, 0f, false);
        private static readonly BreachSealLightVisual VisualMountedOff = new BreachSealLightVisual(
            BreachSealVisualKind.MountedOff, true, new Color(215, 42, 54, 195), 55f, 0f, 0f, false, Color.Transparent, 0f, false);
        private static readonly BreachSealLightVisual VisualEmpDisrupted = new BreachSealLightVisual(
            BreachSealVisualKind.EmpDisrupted, true, new Color(200, 100, 255, 255), 155f, 6.0f, 0.65f, true, new Color(200, 100, 255, 255), 0.52f, true);
        private static readonly BreachSealLightVisual VisualCollapsed = new BreachSealLightVisual(
            BreachSealVisualKind.Collapsed, true, new Color(255, 46, 67, 255), 155f, 6.5f, 0.75f, true, new Color(255, 46, 67, 255), 0.58f, true);
        private static readonly BreachSealLightVisual VisualLowVoltage = new BreachSealLightVisual(
            BreachSealVisualKind.LowVoltage, true, new Color(255, 158, 44, 240), 145f, 3.2f, 0.45f, true, new Color(255, 158, 44, 255), 0.44f, true);
        private static readonly BreachSealLightVisual VisualLowHp = new BreachSealLightVisual(
            BreachSealVisualKind.LowHp, true, new Color(255, 158, 44, 240), 145f, 3.2f, 0.45f, true, new Color(255, 158, 44, 255), 0.54f, true);
        private static readonly BreachSealLightVisual VisualSealingAtCap = new BreachSealLightVisual(
            BreachSealVisualKind.SealingAtCap, true, new Color(130, 255, 244, 255), 230f, 4.5f, 0.30f, true, new Color(96, 255, 232, 255), 0.88f, true);
        private static readonly BreachSealLightVisual VisualSealing = new BreachSealLightVisual(
            BreachSealVisualKind.Sealing, true, new Color(96, 255, 232, 255), 220f, 3.5f, 0.25f, true, new Color(96, 255, 232, 255), 0.76f, true);
        private static readonly BreachSealLightVisual VisualArmedStandby = new BreachSealLightVisual(
            BreachSealVisualKind.ArmedStandby, true, new Color(40, 255, 145, 250), 175f, 0.5f, 0.08f, true, new Color(40, 255, 145, 255), 0.36f, false);

        /// <summary>
        /// Resolves the Option A Traffic-Light indicator palette for a <c>subshield_breachseal</c> unit:
        /// Detached = unlit smoked glass; Mounted OFF = steady dim Crimson Red; ON Standby = vivid Bright Emerald Green;
        /// ON Sealing = blazing Electric Cyan-Emerald (brighter/faster at cap); Low Voltage / Low HP (&lt;40%) = pulsing
        /// Warning Amber-Orange; Collapsed = fast-strobe Crimson Red; EMP Disrupted = fast-strobe Electric Violet.
        /// </summary>
        public static BreachSealLightVisual ResolveBreachSealLightVisual(
            bool isMounted,
            bool isEnabled,
            bool hasPower,
            bool isCollapsed,
            bool isEmpDisrupted,
            float normalizedCharge,
            int sealedBreachCount,
            int maxSealedBreaches)
        {
            if (!isMounted) { return VisualDetachedOff; }
            if (!isEnabled) { return VisualMountedOff; }
            if (isEmpDisrupted) { return VisualEmpDisrupted; }
            if (isCollapsed) { return VisualCollapsed; }
            if (!hasPower) { return VisualLowVoltage; }

            float safeCharge = float.IsFinite(normalizedCharge) ? Math.Clamp(normalizedCharge, 0f, 1f) : 0f;
            if (safeCharge < 0.40f) { return VisualLowHp; }

            if (sealedBreachCount > 0)
            {
                bool atCap = maxSealedBreaches > 0 && sealedBreachCount >= maxSealedBreaches;
                return atCap ? VisualSealingAtCap : VisualSealing;
            }

            return VisualArmedStandby;
        }

        // ---- Behind-Arm (LeftArm / LeftForearm / LeftHand) Prosthetic Occlusion & BackToFront Depth Math ----

        /// <summary>Matches Barotrauma <c>Item.&lt;Draw&gt;g__GetHeldItemDepth</c> / <c>Limb.Draw</c> depth step (<c>1e-6f</c>).</summary>
        public const float BehindArmDepthStep = 1e-6f;

        /// <summary>Vanilla <c>HumanDefaultRagdoll.xml</c> <c>LeftArm</c> base depth (always behind torso/legs/right arm regardless of facing Dir).</summary>
        public const float DefaultHumanLeftArmDepth = 0.14f;

        /// <summary>Vanilla <c>HumanDefaultRagdoll.xml</c> <c>LeftFoot</c> base depth (deepest foreground body/leg limb in front of <c>LeftArm</c>).</summary>
        public const float DefaultHumanLeftFootDepth = 0.132f;

        /// <summary>
        /// In Barotrauma, <c>LeftArm</c>/<c>LeftForearm</c>/<c>LeftHand</c> (<c>0.14..0.16</c>) is ALWAYS the behind arm
        /// regardless of <c>AnimController.Dir</c>. Route behind-arm (<c>LeftHand</c>) prosthetic weapon glow into
        /// <c>Item.Draw</c>'s <c>SpriteSortMode.BackToFront</c> pass so foreground torso/legs/right arm occlude it natively.
        /// </summary>
        public static bool ShouldRouteHeldProstheticToBackPass(bool isRightHand) => !isRightHand;

        /// <summary>
        /// Suppresses idle post-lighting spark/ember shedding on a behind-arm (<c>LeftHand</c>) energy blade while
        /// hanging tucked behind the body; allows embers whenever on the foreground arm or actively aiming/swinging.
        /// </summary>
        public static bool ShouldSpawnIdleBladeEmbers(bool isRightHand, bool isAiming, bool isSwinging) =>
            isRightHand || isAiming || isSwinging;

        /// <summary>
        /// Returns <c>0f</c> on <c>LeftHand</c> to suppress <c>LightSource.DrawSprite</c> bleeding through the character's
        /// legs/diving suit in <c>LightMap</c> outdoors or when zoomed out (<c>cam.Zoom &lt;= 0.5</c>), while preserving
        /// radial <c>DrawLightVolume</c> illumination; returns <c>null</c> on <c>RightHand</c> to keep default XML sprite alpha.
        /// </summary>
        public static float? ResolveProstheticLightSpriteAlphaOverride(bool isRightHand) =>
            isRightHand ? null : 0f;

        /// <summary>
        /// Strict guard for drawing behind-arm prosthetic glow inside <c>Item.Draw</c>'s <c>Submarine.DrawBack</c>
        /// <c>SpriteSortMode.BackToFront</c> pass. Rejects front/over-water calls, Sub Editor rendering,
        /// <c>LightManager.&lt;RenderLightMap&gt;g__DrawCharacters</c> black silhouette passes (<c>overrideColor</c>),
        /// <c>LightManager.UpdateHighlights</c> (<c>highlightBlurDistance</c> / <c>SolidColorEffect</c>), and foreground <c>RightHand</c>.
        /// </summary>
        public static bool ShouldDrawBehindHandInItemDrawPostfix(
            bool back,
            bool editing,
            bool hasOverrideColor,
            bool hasHighlightBlur,
            bool hasCustomEffect,
            bool isRightHand) =>
            back && !editing && !hasOverrideColor && !hasHighlightBlur && !hasCustomEffect && !isRightHand;

        /// <summary>
        /// Computes the <c>SpriteSortMode.BackToFront</c> held-item depth for a behind-arm (<c>LeftHand</c>) prosthetic weapon,
        /// matching Barotrauma's <c>Item.&lt;Draw&gt;g__GetHeldItemDepth(LimbType.LeftHand, ...)</c> while staying strictly
        /// behind <paramref name="leftFootDepth"/> + <paramref name="depthOffset"/> and strictly ahead of
        /// <paramref name="leftArmDepth"/> + <paramref name="depthOffset"/>.
        /// </summary>
        public static float ComputeBehindHandHeldDepth(
            float leftArmDepth,
            int leftArmWearableCount,
            float depthOffset,
            float leftFootDepth = DefaultHumanLeftFootDepth)
        {
            float safeLeftArm = float.IsFinite(leftArmDepth) ? leftArmDepth : DefaultHumanLeftArmDepth;
            float safeLeftFoot = float.IsFinite(leftFootDepth) ? leftFootDepth : DefaultHumanLeftFootDepth;
            float safeOffset = float.IsFinite(depthOffset) ? depthOffset : 0f;
            int safeWearables = Math.Clamp(leftArmWearableCount, 0, 64);

            float armTarget = Math.Clamp(safeLeftArm + safeOffset, 0.002f, 0.999f);
            float footTarget = Math.Clamp(safeLeftFoot + safeOffset, 0.0005f, Math.Max(0.0005f, armTarget - BehindArmDepthStep));

            float span = armTarget - footTarget;
            float maxDepth = armTarget - BehindArmDepthStep;
            float minDepth = span > 0.002f
                ? (footTarget + 0.001f)
                : (footTarget + span * 0.5f);
            if (minDepth > maxDepth)
            {
                minDepth = maxDepth;
            }

            float rawHeld = armTarget - (2 + safeWearables) * BehindArmDepthStep;
            return Math.Clamp(rawHeld, minDepth, maxDepth);
        }

        /// <summary>
        /// Computes a strictly monotonic <c>SpriteSortMode.BackToFront</c> sub-layer depth inside
        /// <c>(minDepthExclusive, heldDepth)</c> for procedural behind-arm weapon layers:
        /// <paramref name="layerIndex"/> = <c>0</c> is deepest (drawn first: outer halo / trail),
        /// <paramref name="layerIndex"/> = <paramref name="layerCount"/> - 1 is closest (drawn last: core / flare),
        /// while every layer stays strictly behind <paramref name="minDepthExclusive"/> (<c>LeftFoot + depthOffset</c>).
        /// </summary>
        public static float ComputeBehindHandSubLayerDepth(
            float heldDepth,
            int layerIndex,
            int layerCount,
            float minDepthExclusive)
        {
            float safeHeld = float.IsFinite(heldDepth)
                ? Math.Clamp(heldDepth, 0.001f, 0.999f)
                : (DefaultHumanLeftArmDepth - 2f * BehindArmDepthStep);
            float safeMin = float.IsFinite(minDepthExclusive)
                ? Math.Clamp(minDepthExclusive, 0f, safeHeld)
                : DefaultHumanLeftFootDepth;
            int safeCount = Math.Max(1, layerCount);
            int clampedIdx = Math.Clamp(layerIndex, 0, safeCount - 1);

            float availSpan = safeHeld - safeMin;
            if (availSpan <= 1e-6f)
            {
                return safeHeld;
            }

            float step = Math.Min(0.0001f, availSpan / (safeCount + 2f));
            float depth = safeHeld - (clampedIdx + 1) * step;
            return Math.Clamp(depth, safeMin + step * 0.5f, safeHeld - step * 0.5f);
        }
    }
}

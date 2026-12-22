using System;
using System.Collections.Generic;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Shared zero-allocation Client UI/Sonar/World drawing primitives, disc clipping,
    /// attachable checks, and 5-second rate-limited error/warning logging.
    /// </summary>
    internal static class ClientShieldDrawUtils
    {
        internal const int MaxUiArcSegments = 64;
        private const double ErrorLogThrottleIntervalSec = 5.0;
        private const int MaxTrackedLogKeys = 64;

        internal static readonly VertexPositionColorTexture[] SharedArcVerts =
            new VertexPositionColorTexture[MaxUiArcSegments * 4];

        private static readonly Dictionary<string, double> LastThrottledLogTimes =
            new Dictionary<string, double>(16, StringComparer.Ordinal);

        internal static void ResetLogThrottle()
        {
            LastThrottledLogTimes.Clear();
        }

        private static bool ShouldLogThrottled(string key)
        {
            double now = Timing.TotalTime;
            if (LastThrottledLogTimes.TryGetValue(key, out double lastTime) &&
                now >= lastTime &&
                (now - lastTime) < ErrorLogThrottleIntervalSec)
            {
                return false;
            }

            if (LastThrottledLogTimes.Count >= MaxTrackedLogKeys && !LastThrottledLogTimes.ContainsKey(key))
            {
                LastThrottledLogTimes.Clear();
            }

            LastThrottledLogTimes[key] = now;
            return true;
        }

        internal static void LogThrottledClientError(string key, string context, Exception ex)
        {
            if (!ShouldLogThrottled(key)) { return; }
            AegisShieldsMod.LogError($"{context}: {ex.Message}");
        }

        internal static void LogThrottledClientWarning(string key, string context, Exception ex)
        {
            if (!ShouldLogThrottled(key)) { return; }
            AegisShieldsMod.LogWarning($"{context}: {ex.Message}");
        }

        internal static bool IsDetachedAttachable(Item? item)
        {
            if (item == null) { return false; }
            var holdable = item.GetComponent<Holdable>();
            return holdable != null && holdable.Attachable && !holdable.Attached;
        }

        internal static void DrawRectBorder(SpriteBatch sb, Rectangle rect, Color color, int thickness = 1)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || rect.Width <= 0 || rect.Height <= 0 || thickness <= 0) { return; }
            int t = Math.Min(thickness, Math.Min(rect.Width, rect.Height));
            sb.Draw(tex, new Rectangle(rect.X, rect.Y, rect.Width, t), color);
            sb.Draw(tex, new Rectangle(rect.X, rect.Bottom - t, rect.Width, t), color);
            sb.Draw(tex, new Rectangle(rect.X, rect.Y + t, t, Math.Max(0, rect.Height - t * 2)), color);
            sb.Draw(tex, new Rectangle(rect.Right - t, rect.Y + t, t, Math.Max(0, rect.Height - t * 2)), color);
        }

        internal static Vector2 SampleUiEllipsePoint(Vector2 center, float rx, float ry, float worldBearingDeg)
        {
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(rx, ry, worldBearingDeg);
            float drawRad = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
            return new Vector2(center.X + MathF.Cos(drawRad) * r, center.Y + MathF.Sin(drawRad) * r);
        }

        internal static bool ClipSegmentToDisc(
            Vector2 discCenter,
            float discRadius,
            Vector2 p0,
            Vector2 p1,
            out Vector2 c0,
            out Vector2 c1)
        {
            return ClipSegmentToDiscParametric(discCenter, discRadius, p0, p1, out c0, out c1, out _, out _);
        }

        internal static bool ClipSegmentToDiscParametric(
            Vector2 discCenter,
            float discRadius,
            Vector2 p0,
            Vector2 p1,
            out Vector2 c0,
            out Vector2 c1,
            out float tEnter,
            out float tExit)
        {
            c0 = p0;
            c1 = p1;
            tEnter = 0f;
            tExit = 1f;

            if (!float.IsFinite(discRadius) || discRadius <= 0f ||
                !float.IsFinite(discCenter.X) || !float.IsFinite(discCenter.Y) ||
                !float.IsFinite(p0.X) || !float.IsFinite(p0.Y) ||
                !float.IsFinite(p1.X) || !float.IsFinite(p1.Y))
            {
                return false;
            }

            Vector2 a = p0 - discCenter;
            Vector2 b = p1 - discCenter;
            float rSq = discRadius * discRadius;
            bool aIn = a.LengthSquared() <= rSq;
            bool bIn = b.LengthSquared() <= rSq;
            if (aIn && bIn)
            {
                return true;
            }

            Vector2 d = b - a;
            float A = Vector2.Dot(d, d);
            if (A <= 1e-6f)
            {
                return false;
            }

            float B = 2f * Vector2.Dot(a, d);
            float C = Vector2.Dot(a, a) - rSq;
            float disc = B * B - 4f * A * C;
            if (disc < 0f)
            {
                return false;
            }

            float sqrtD = MathF.Sqrt(disc);
            float inv2A = 0.5f / A;
            tEnter = Math.Max(0f, (-B - sqrtD) * inv2A);
            tExit = Math.Min(1f, (-B + sqrtD) * inv2A);
            if (tEnter >= tExit)
            {
                return false;
            }

            c0 = p0 + d * tEnter;
            c1 = p0 + d * tExit;
            return true;
        }

        /// <summary>
        /// Analytically clips a CW arc-band quad (<paramref name="out0"/>, <paramref name="out1"/>,
        /// <paramref name="in0"/>, <paramref name="in1"/>) against a circular disc without radial pinching
        /// or dropping piercing chords whose 4 corners all lie outside the disc.
        /// </summary>
        internal static bool TryClipQuadToDisc(
            Vector2 discCenter,
            float discRadius,
            Vector2 out0,
            Vector2 out1,
            Vector2 in0,
            Vector2 in1,
            out Vector2 cOut0,
            out Vector2 cOut1,
            out Vector2 cIn0,
            out Vector2 cIn1)
        {
            float rSq = discRadius * discRadius;
            if (Vector2.DistanceSquared(out0, discCenter) <= rSq &&
                Vector2.DistanceSquared(out1, discCenter) <= rSq &&
                Vector2.DistanceSquared(in0, discCenter) <= rSq &&
                Vector2.DistanceSquared(in1, discCenter) <= rSq)
            {
                cOut0 = out0;
                cOut1 = out1;
                cIn0 = in0;
                cIn1 = in1;
                return true;
            }

            bool outHit = ClipSegmentToDiscParametric(discCenter, discRadius, out0, out1, out Vector2 co0, out Vector2 co1, out float tOut0, out float tOut1);
            bool inHit = ClipSegmentToDiscParametric(discCenter, discRadius, in0, in1, out Vector2 ci0, out Vector2 ci1, out float tIn0, out float tIn1);

            if (outHit && inHit)
            {
                cOut0 = co0;
                cOut1 = co1;
                cIn0 = ci0;
                cIn1 = ci1;
            }
            else if (inHit)
            {
                cIn0 = ci0;
                cIn1 = ci1;
                Vector2 pOut0 = Vector2.Lerp(out0, out1, tIn0);
                Vector2 pOut1 = Vector2.Lerp(out0, out1, tIn1);
                cOut0 = ResolveDiscCapPoint(discCenter, discRadius, rSq, cIn0, cIn1, pOut0, pOut1, 0.20f);
                cOut1 = ResolveDiscCapPoint(discCenter, discRadius, rSq, cIn1, cIn0, pOut1, pOut0, 0.20f);
                if (Vector2.DistanceSquared(cOut0, cIn0) < 0.04f && Vector2.DistanceSquared(cOut1, cIn1) < 0.04f)
                {
                    return false;
                }
            }
            else if (outHit)
            {
                cOut0 = co0;
                cOut1 = co1;
                Vector2 pIn0 = Vector2.Lerp(in0, in1, tOut0);
                Vector2 pIn1 = Vector2.Lerp(in0, in1, tOut1);
                cIn0 = ResolveDiscCapPoint(discCenter, discRadius, rSq, cOut0, cOut1, pIn0, pIn1, 0.20f);
                cIn1 = ResolveDiscCapPoint(discCenter, discRadius, rSq, cOut1, cOut0, pIn1, pIn0, 0.20f);
                if (Vector2.DistanceSquared(cOut0, cIn0) < 0.04f && Vector2.DistanceSquared(cOut1, cIn1) < 0.04f)
                {
                    return false;
                }
            }
            else
            {
                cOut0 = cOut1 = cIn0 = cIn1 = Vector2.Zero;
                return false;
            }

            if (Vector2.DistanceSquared(cOut0, cOut1) < 1e-4f &&
                Vector2.DistanceSquared(cIn0, cIn1) < 1e-4f)
            {
                return false;
            }

            // Preserve front-facing CW winding under CullCounterClockwiseFace
            float cross1 = (cOut1.X - cOut0.X) * (cIn0.Y - cOut0.Y) - (cOut1.Y - cOut0.Y) * (cIn0.X - cOut0.X);
            float cross2 = (cIn1.X - cOut1.X) * (cIn0.Y - cOut1.Y) - (cIn1.Y - cOut1.Y) * (cIn0.X - cOut1.X);
            if (cross1 < 0f && cross2 < 0f)
            {
                (cOut0, cOut1) = (cOut1, cOut0);
                (cIn0, cIn1) = (cIn1, cIn0);
            }

            return true;
        }

        private static Vector2 ResolveDiscCapPoint(
            Vector2 discCenter,
            float discRadius,
            float rSq,
            Vector2 basePt,
            Vector2 otherBasePt,
            Vector2 targetPt,
            Vector2 otherTargetPt,
            float nudgeT)
        {
            if (Vector2.DistanceSquared(basePt, discCenter) < rSq * 0.998f)
            {
                return ClipSegmentToDiscParametric(discCenter, discRadius, basePt, targetPt, out _, out Vector2 exitPt, out _, out _)
                    ? exitPt
                    : basePt;
            }

            Vector2 midBase = Vector2.Lerp(basePt, otherBasePt, nudgeT);
            Vector2 midTarget = Vector2.Lerp(targetPt, otherTargetPt, nudgeT);
            return ClipSegmentToDiscParametric(discCenter, discRadius, midBase, midTarget, out _, out Vector2 capPt, out _, out _)
                ? capPt
                : basePt;
        }

        internal static void DrawClippedLine(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 p0,
            Vector2 p1,
            Color color,
            float thickness,
            bool useGuiLine = false)
        {
            if (discRadius > 0f)
            {
                if (!ClipSegmentToDisc(discCenter, discRadius, p0, p1, out p0, out p1))
                {
                    return;
                }
            }

            if (useGuiLine)
            {
                GUI.DrawLine(sb, p0, p1, color, width: thickness);
            }
            else
            {
                ShapeExtensions.DrawLine(sb, p0, p1, color, thickness);
            }
        }

        internal static void DrawEllipticalArcBand(
            SpriteBatch sb,
            Vector2 center,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float depth,
            Vector2 discCenter = default,
            float discRadius = 0f)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, MaxUiArcSegments);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            Vector2 out0 = SampleUiEllipsePoint(center, outerRx, outerRy, startDeg);
            Vector2 in0 = SampleUiEllipsePoint(center, innerRx, innerRy, startDeg);
            bool clipToDisc = discRadius > 0f;
            int quadCount = 0;

            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                Vector2 out1 = SampleUiEllipsePoint(center, outerRx, outerRy, nextDeg);
                Vector2 in1 = SampleUiEllipsePoint(center, innerRx, innerRy, nextDeg);

                Vector2 cOut0 = out0;
                Vector2 cOut1 = out1;
                Vector2 cIn0 = in0;
                Vector2 cIn1 = in1;
                bool emit = !clipToDisc || TryClipQuadToDisc(discCenter, discRadius, out0, out1, in0, in1, out cOut0, out cOut1, out cIn0, out cIn1);

                if (emit)
                {
                    int q = quadCount * 4;
                    SharedArcVerts[q + 0] = new VertexPositionColorTexture(new Vector3(cOut0.X, cOut0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SharedArcVerts[q + 1] = new VertexPositionColorTexture(new Vector3(cOut1.X, cOut1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SharedArcVerts[q + 2] = new VertexPositionColorTexture(new Vector3(cIn0.X, cIn0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SharedArcVerts[q + 3] = new VertexPositionColorTexture(new Vector3(cIn1.X, cIn1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    quadCount++;
                }

                out0 = out1;
                in0 = in1;
            }

            if (quadCount > 0)
            {
                sb.Draw(tex, SharedArcVerts, depth, quadCount);
            }
        }

        internal static void DrawEllipticalArcOutline(
            SpriteBatch sb,
            Vector2 center,
            float rx,
            float ry,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness,
            bool dashed = false,
            bool useGuiLine = false,
            Vector2 discCenter = default,
            float discRadius = 0f)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;
            Vector2 prev = SampleUiEllipsePoint(center, rx, ry, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 next = SampleUiEllipsePoint(center, rx, ry, startDeg + i * stepDeg);
                if (!dashed || (i & 1) == 0)
                {
                    DrawClippedLine(sb, discCenter, discRadius, prev, next, color, thickness, useGuiLine);
                }
                prev = next;
            }
        }

        internal static void DrawEllipticalSectorTicks(
            SpriteBatch sb,
            Vector2 center,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            Color color,
            float endThickness = 1.5f,
            float midThickness = 1.8f,
            bool useGuiLine = false,
            Vector2 discCenter = default,
            float discRadius = 0f)
        {
            float leftDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float rightDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float clampedInRx = Math.Max(4f, innerRx);
            float clampedInRy = Math.Max(4f, innerRy);

            DrawClippedLine(
                sb,
                discCenter,
                discRadius,
                SampleUiEllipsePoint(center, clampedInRx, clampedInRy, leftDeg),
                SampleUiEllipsePoint(center, outerRx, outerRy, leftDeg),
                color,
                endThickness,
                useGuiLine);
            DrawClippedLine(
                sb,
                discCenter,
                discRadius,
                SampleUiEllipsePoint(center, clampedInRx, clampedInRy, rightDeg),
                SampleUiEllipsePoint(center, outerRx, outerRy, rightDeg),
                color,
                endThickness,
                useGuiLine);

            Vector2 midStart = SampleUiEllipsePoint(center, outerRx, outerRy, facingDegWorld);
            Vector2 midEnd = SampleUiEllipsePoint(center, outerRx + 4.5f, outerRy + 4.5f, facingDegWorld);
            DrawClippedLine(sb, discCenter, discRadius, midStart, midEnd, color, midThickness, useGuiLine);
        }
    }
}

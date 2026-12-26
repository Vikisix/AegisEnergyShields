using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // ---- Shared Barotrauma-Descendants Atmospheric Hardlight Palette ----

        internal static readonly Color EmpDisruptedPlum = new Color(164, 108, 194, 255);
        internal static readonly Color CollapseCrimson = new Color(214, 62, 72, 255);
        internal static readonly Color LowIndustrialAmber = new Color(228, 140, 54, 255);
        internal static readonly Color TacticalMarineTeal = new Color(98, 192, 168, 255);
        internal static readonly Color TacticalAmber = new Color(224, 148, 68, 255);
        internal static readonly Color TacticalCrimson = new Color(218, 70, 78, 255);

        // Okabe-Ito colorblind-safe high-contrast state tints (protanopia / deuteranopia safe)
        private static readonly Color CbEmpMagenta = new Color(212, 122, 224, 255);
        private static readonly Color CbCollapseVermilion = new Color(230, 104, 34, 255);
        private static readonly Color CbLowGoldYellow = new Color(245, 204, 68, 255);
        private static readonly Color CbReadySkyBlue = new Color(86, 196, 240, 255);

        internal static float GetEffectiveVfxOpacity()
        {
            float raw = ShieldDefinitions.Settings.ShieldVfxOpacity;
            return float.IsFinite(raw) ? Math.Clamp(raw, 0.3f, 1.5f) : 1.0f;
        }

        internal static Color GetCollapseTint() =>
            ShieldDefinitions.Settings.ColorblindSafeMode ? CbCollapseVermilion : CollapseCrimson;

        internal static Color GetEmpTint() =>
            ShieldDefinitions.Settings.ColorblindSafeMode ? CbEmpMagenta : EmpDisruptedPlum;

        internal static Color GetTacticalReadyTint() =>
            ShieldDefinitions.Settings.ColorblindSafeMode ? CbReadySkyBlue : TacticalMarineTeal;

        internal static Color GetTacticalWarnTint() =>
            ShieldDefinitions.Settings.ColorblindSafeMode ? CbLowGoldYellow : TacticalAmber;

        internal static Color GetTacticalBlockedTint() =>
            ShieldDefinitions.Settings.ColorblindSafeMode ? CbCollapseVermilion : TacticalCrimson;

        internal readonly struct HardlightPalette
        {
            public readonly Color UnderVeilRgb;
            public readonly Color OuterHazeRgb;
            public readonly Color BodyPlasmaRgb;
            public readonly Color CrestHotRgb;
            public readonly float AlphaMult;
            public readonly float HitBoost;
            public readonly float TremorAmpPx;
            public readonly float SputterScale;

            public HardlightPalette(
                Color underVeilRgb,
                Color outerHazeRgb,
                Color bodyPlasmaRgb,
                Color crestHotRgb,
                float alphaMult,
                float hitBoost,
                float tremorAmpPx,
                float sputterScale)
            {
                UnderVeilRgb = underVeilRgb;
                OuterHazeRgb = outerHazeRgb;
                BodyPlasmaRgb = bodyPlasmaRgb;
                CrestHotRgb = crestHotRgb;
                AlphaMult = alphaMult;
                HitBoost = hitBoost;
                TremorAmpPx = tremorAmpPx;
                SputterScale = sputterScale;
            }
        }

        private static void RgbToHsv(Color c, out float hDeg, out float s, out float v)
        {
            float r = c.R / 255f;
            float g = c.G / 255f;
            float b = c.B / 255f;
            float max = MathF.Max(r, MathF.Max(g, b));
            float min = MathF.Min(r, MathF.Min(g, b));
            float delta = max - min;

            v = max;
            s = max > 1e-5f ? (delta / max) : 0f;

            if (delta <= 1e-5f)
            {
                hDeg = 0f;
                return;
            }

            float h;
            if (max == r)
            {
                h = ((g - b) / delta) % 6f;
            }
            else if (max == g)
            {
                h = (b - r) / delta + 2f;
            }
            else
            {
                h = (r - g) / delta + 4f;
            }

            hDeg = h * 60f;
            if (hDeg < 0f) { hDeg += 360f; }
        }

        private static Color HsvToRgb(float hDeg, float s, float v)
        {
            float h = ((hDeg % 360f) + 360f) % 360f;
            float sc = Math.Clamp(s, 0f, 1f);
            float vc = Math.Clamp(v, 0f, 1f);
            float c = vc * sc;
            float x = c * (1f - MathF.Abs(((h / 60f) % 2f) - 1f));
            float m = vc - c;

            float r, g, b;
            if (h < 60f) { r = c; g = x; b = 0f; }
            else if (h < 120f) { r = x; g = c; b = 0f; }
            else if (h < 180f) { r = 0f; g = c; b = x; }
            else if (h < 240f) { r = 0f; g = x; b = c; }
            else if (h < 300f) { r = x; g = 0f; b = c; }
            else { r = c; g = 0f; b = x; }

            return new Color(
                (byte)Math.Clamp((int)MathF.Round((r + m) * 255f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round((g + m) * 255f), 0, 255),
                (byte)Math.Clamp((int)MathF.Round((b + m) * 255f), 0, 255),
                (byte)255);
        }

        /// <summary>
        /// Grades any shield XML nominal color into the cohesive 4-stop Barotrauma-Descendants
        /// atmospheric palette (smoked dark under-veil, muted outer haze, painterly plasma body,
        /// pale luminous crest) without double-darkening already muted colors.
        /// </summary>
        internal static void ResolveNominalBaroPalette(
            Color rawShieldColor,
            out Color nomUnder,
            out Color nomOuter,
            out Color nomBody,
            out Color nomCrest)
        {
            RgbToHsv(rawShieldColor, out float h, out float s, out float v);

            // Soften ungraded hot bubblegum-magenta (#FFA5FF) gently toward Descendants plum-violet (~284°)
            if (h >= 292f && h <= 322f && v > 0.88f && s > 0.20f)
            {
                h -= 15f;
            }

            float sBody = Math.Min(s, 0.54f);
            float vBody = Math.Clamp(v, 0.74f, 0.86f);
            nomBody = HsvToRgb(h, sBody, vBody);

            float sOuter = sBody > 0.04f ? Math.Clamp(sBody * 1.18f, 0.22f, 0.66f) : sBody;
            nomOuter = HsvToRgb(h, sOuter, vBody * 0.80f);

            float sUnder = sBody > 0.04f ? Math.Clamp(sBody * 1.28f, 0.24f, 0.72f) : sBody;
            Color rawUnder = HsvToRgb(h, sUnder, 0.19f);
            nomUnder = Color.Lerp(rawUnder, new Color(12, 22, 30, 255), 0.26f);

            nomCrest = Color.Lerp(nomBody, new Color(236, 248, 252, 255), 0.65f);
        }

        internal static Color GradeAtmosphericColor(Color rawColor)
        {
            ResolveNominalBaroPalette(rawColor, out _, out _, out Color nomBody, out _);
            return nomBody;
        }

        internal static HardlightPalette ApplyBaroHardlightPalette(
            ShieldRuntimeState state,
            ushort itemId,
            double now,
            bool applyWorldOpacity = true)
        {
            float pct = state.NormalizedCharge;
            bool colorblindSafe = ShieldDefinitions.Settings.ColorblindSafeMode;
            ResolveNominalBaroPalette(
                state.ShieldDef.ShieldColor,
                out Color nomUnder,
                out Color nomOuter,
                out Color nomBody,
                out Color nomCrest);

            Color under;
            Color outer;
            Color body;
            Color crest;
            float alphaMult = 1.0f;
            float tremorAmp = 0f;
            float sputter = 1.0f;

            if (pct < 0.15f)
            {
                if (colorblindSafe)
                {
                    under = new Color(52, 22, 8, 255);
                    outer = new Color(204, 86, 22, 255);
                    body = CbCollapseVermilion;
                    crest = new Color(255, 222, 186, 255);
                }
                else
                {
                    under = new Color(46, 12, 16, 255);
                    outer = new Color(188, 44, 54, 255);
                    body = CollapseCrimson;
                    crest = new Color(248, 196, 198, 255);
                }
                tremorAmp = 1.35f;

                // Unstable critical sputter + deterministic partial dropouts (still legible in combat)
                uint dropStep = (uint)(now * 16.0);
                float r = 0.5f + 0.5f * HashSignedUnit(unchecked(((uint)itemId * 2246822519u) ^ (dropStep * 2654435761u)));
                sputter = r < 0.22f ? 0.38f : (0.72f + 0.28f * (0.5f + 0.5f * MathF.Sin((float)(now * 24.0))));
                alphaMult = sputter;
            }
            else if (pct < 0.40f)
            {
                float t = (pct - 0.15f) / 0.25f;
                float blend = t * 0.55f;
                Color lowUnder = colorblindSafe ? new Color(46, 36, 10, 255) : new Color(42, 22, 10, 255);
                Color lowOuter = colorblindSafe ? new Color(218, 174, 44, 255) : new Color(206, 114, 38, 255);
                Color lowBody = colorblindSafe ? CbLowGoldYellow : LowIndustrialAmber;
                Color lowCrest = colorblindSafe ? new Color(255, 244, 196, 255) : new Color(250, 222, 178, 255);
                under = Color.Lerp(lowUnder, nomUnder, blend);
                outer = Color.Lerp(lowOuter, nomOuter, blend);
                body = Color.Lerp(lowBody, nomBody, blend);
                crest = Color.Lerp(lowCrest, nomCrest, blend);
                tremorAmp = MathHelper.Lerp(0.85f, 0.25f, t);
            }
            else
            {
                under = nomUnder;
                outer = nomOuter;
                body = nomBody;
                crest = nomCrest;
            }

            if (state.OverchargeMode)
            {
                outer = Color.Lerp(outer, nomCrest, 0.18f);
                body = Color.Lerp(body, nomCrest, 0.24f);
                alphaMult *= 1.12f;
            }

            double hitAge = now - state.LastHitTime;
            float hitBoost = hitAge < 0.50 ? (float)Math.Clamp(1.0 - hitAge / 0.50, 0.0, 1.0) : 0f;
            if (hitBoost > 0f)
            {
                body = Color.Lerp(body, nomCrest, hitBoost * 0.30f);
            }

            if (applyWorldOpacity)
            {
                alphaMult *= GetEffectiveVfxOpacity();
            }

            return new HardlightPalette(under, outer, body, crest, alphaMult, hitBoost, tremorAmp, sputter);
        }

        private Texture2D? ResolveHardlightFieldTexture()
        {
            if (_hardlightFieldTexture is { IsDisposed: false } hf) { return hf; }
            if (_hexGridTexture is { IsDisposed: false } hg) { return hg; }
            return null;
        }

        // ---- Procedural Mesh, Unified Hardlight Ribbon & Geometry Helpers (Zero-Allocation) ----

        private static void DrawDepthLine(
            SpriteBatch sb,
            Vector2 start,
            Vector2 end,
            Color color,
            float thickness,
            float depth)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex == null || thickness <= 0f || color.A == 0) { return; }

            Vector2 delta = end - start;
            float len = delta.Length();
            if (!float.IsFinite(len) || len <= 1e-4f) { return; }

            float angle = MathF.Atan2(delta.Y, delta.X);
            float invW = 1f / Math.Max(1, whiteTex.Width);
            float invH = 1f / Math.Max(1, whiteTex.Height);
            sb.Draw(
                whiteTex,
                start,
                null,
                color,
                angle,
                new Vector2(0f, whiteTex.Height * 0.5f),
                new Vector2(len * invW, thickness * invH),
                SpriteEffects.None,
                depth);
        }

        private static void DrawLineOptDepth(
            SpriteBatch sb,
            Vector2 start,
            Vector2 end,
            Color color,
            float thickness,
            float? depth)
        {
            if (depth.HasValue)
            {
                DrawDepthLine(sb, start, end, color, thickness, depth.Value);
            }
            else
            {
                ShapeExtensions.DrawLine(sb, start, end, color, thickness);
            }
        }

        private static void DrawWorldDashedLine(
            SpriteBatch sb,
            Vector2 start,
            Vector2 end,
            float dashLen,
            float gapLen,
            Color color,
            float thickness)
        {
            Vector2 delta = end - start;
            float totalLen = delta.Length();
            if (totalLen <= 1f || dashLen <= 0.5f) { return; }

            Vector2 dir = delta / totalLen;
            float dist = 0f;
            float step = dashLen + Math.Max(1f, gapLen);
            while (dist < totalLen)
            {
                float segEnd = Math.Min(totalLen, dist + dashLen);
                ShapeExtensions.DrawLine(sb, start + dir * dist, start + dir * segEnd, color, thickness);
                dist += step;
            }
        }

        private static Vector2 SampleOrientedDrawEllipsePoint(
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float majorR,
            float minorR,
            float worldBearingDeg)
        {
            float drawRad = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
            Vector2 dirDraw = new Vector2(MathF.Cos(drawRad), MathF.Sin(drawRad));
            float lx = Vector2.Dot(dirDraw, axisMajorDraw);
            float ly = Vector2.Dot(dirDraw, axisMinorDraw);
            float denomSq = (lx * lx) / (majorR * majorR) + (ly * ly) / (minorR * minorR);
            float r = denomSq > 1e-10f ? (1f / MathF.Sqrt(denomSq)) : Math.Min(majorR, minorR);
            return centerDraw + dirDraw * r;
        }

        private static void SampleCircularArcDraw(
            Vector2 centerDraw,
            float radius,
            float facingDegWorld,
            float arcWidthDeg,
            Span<Vector2> pts,
            Span<Vector2> norms,
            Span<float> bearings,
            Span<float> sCoords)
        {
            int segs = pts.Length - 1;
            if (segs <= 0) { return; }

            // Sweep world bearing DECREASING so draw-space (+Y down) traversal is CW
            float startWorldDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepWorldDeg = -arcWidthDeg / segs;
            float arcHalfLen = radius * (arcWidthDeg * ShieldMath.DegToRad * 0.5f);

            for (int i = 0; i <= segs; i++)
            {
                float frac = (float)i / segs;
                float deg = startWorldDeg + i * stepWorldDeg;
                float drawRad = -deg * ShieldMath.DegToRad;
                Vector2 n = new Vector2(MathF.Cos(drawRad), MathF.Sin(drawRad));
                pts[i] = centerDraw + n * radius;
                norms[i] = n;
                bearings[i] = deg;
                sCoords[i] = MathHelper.Lerp(-arcHalfLen, arcHalfLen, frac);
            }
        }

        private static void SampleOrientedEllipseDraw(
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float majorR,
            float minorR,
            Span<Vector2> pts,
            Span<Vector2> norms,
            Span<float> bearings)
        {
            int segs = pts.Length - 1;
            if (segs <= 0) { return; }

            float step = MathHelper.TwoPi / segs;
            float invMaj = 1f / Math.Max(1f, majorR);
            float invMin = 1f / Math.Max(1f, minorR);

            for (int i = 0; i < segs; i++)
            {
                float a = i * step;
                float c = MathF.Cos(a);
                float s = MathF.Sin(a);
                Vector2 rel = axisMajorDraw * (majorR * c) + axisMinorDraw * (minorR * s);
                Vector2 nRaw = axisMajorDraw * (c * invMaj) + axisMinorDraw * (s * invMin);
                float nLen = nRaw.Length();
                Vector2 n = nLen > 1e-5f ? (nRaw / nLen) : axisMajorDraw;

                pts[i] = centerDraw + rel;
                norms[i] = n;
                bearings[i] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
            }

            pts[segs] = pts[0];
            norms[segs] = norms[0];
            bearings[segs] = bearings[0];
        }

        private static void SampleOrientedEllipticalArcDraw(
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float majorR,
            float minorR,
            float facingDegWorld,
            float arcWidthDeg,
            Span<Vector2> pts,
            Span<Vector2> norms,
            Span<float> bearings,
            Span<float> sCoords)
        {
            int segs = pts.Length - 1;
            if (segs <= 0) { return; }

            // Sweep world bearing DECREASING so draw-space (+Y down) traversal is CW
            float startWorldDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepWorldDeg = -arcWidthDeg / segs;
            float invMajSq = 1f / Math.Max(1f, majorR * majorR);
            float invMinSq = 1f / Math.Max(1f, minorR * minorR);
            float accumS = 0f;

            for (int i = 0; i <= segs; i++)
            {
                float deg = startWorldDeg + i * stepWorldDeg;
                Vector2 pt = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, majorR, minorR, deg);
                Vector2 rel = pt - centerDraw;
                float lx = Vector2.Dot(rel, axisMajorDraw);
                float ly = Vector2.Dot(rel, axisMinorDraw);
                Vector2 nRaw = axisMajorDraw * (lx * invMajSq) + axisMinorDraw * (ly * invMinSq);
                float nLen = nRaw.Length();
                Vector2 n = nLen > 1e-5f ? (nRaw / nLen) : axisMajorDraw;

                if (i > 0)
                {
                    accumS += Vector2.Distance(pts[i - 1], pt);
                }

                pts[i] = pt;
                norms[i] = n;
                bearings[i] = deg;
                sCoords[i] = accumS;
            }

            float midS = accumS * 0.5f;
            for (int i = 0; i <= segs; i++)
            {
                sCoords[i] -= midS;
            }
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            if (Math.Abs(edge1 - edge0) < 1e-6f) { return x >= edge1 ? 1f : 0f; }
            float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        internal static float ComputeArcEndpointFade(float u, float featherFraction)
        {
            if (featherFraction <= 1e-4f) { return 1f; }
            float edge = Math.Min(u, 1f - u);
            return SmoothStep(0f, featherFraction, edge);
        }

        internal static float ComputeImpactLobe(float worldBearingDeg, float impactAngleDeg, float hitBoost, float halfSpanDeg = 35f)
        {
            if (hitBoost <= 0.001f || halfSpanDeg <= 1f) { return 0f; }
            float delta = Math.Abs(ShieldMath.DeltaAngleDeg(worldBearingDeg, impactAngleDeg));
            if (delta >= halfSpanDeg) { return 0f; }
            float c = MathF.Cos((delta / halfSpanDeg) * MathHelper.PiOver2);
            return c * c * hitBoost;
        }

        private static void SampleRoundedBoxPerimeterDraw(
            in ShieldMath.SubmarineEnvelope env,
            Span<Vector2> pts,
            Span<Vector2> norms,
            Span<float> bearings)
        {
            Vector2 centerDraw = WorldToDraw(env.Center);
            float ix = Math.Max(0f, env.InnerHalfW);
            float iy = Math.Max(0f, env.InnerHalfH);
            float r = Math.Max(1f, env.CornerR);

            int idx = 0;
            const int eSegs = RoundedBoxEdgeSegments;
            const int cSegs = RoundedBoxCornerSegments;

            // 1. Top flat edge (left -> right, draw normal UP = (0, -1))
            for (int k = 0; k < eSegs; k++)
            {
                float t = (float)k / eSegs;
                Vector2 rel = new Vector2(MathHelper.Lerp(-ix, ix, t), -(iy + r));
                pts[idx] = centerDraw + rel;
                norms[idx] = new Vector2(0f, -1f);
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 2. Top-Right 90° corner arc (-Pi/2 -> 0 CW in draw space)
            for (int k = 0; k < cSegs; k++)
            {
                float a = -MathHelper.PiOver2 + ((float)k / cSegs) * MathHelper.PiOver2;
                Vector2 n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                Vector2 rel = new Vector2(ix, -iy) + n * r;
                pts[idx] = centerDraw + rel;
                norms[idx] = n;
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 3. Right flat edge (top -> bottom, draw normal RIGHT = (+1, 0))
            for (int k = 0; k < eSegs; k++)
            {
                float t = (float)k / eSegs;
                Vector2 rel = new Vector2(ix + r, MathHelper.Lerp(-iy, iy, t));
                pts[idx] = centerDraw + rel;
                norms[idx] = new Vector2(1f, 0f);
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 4. Bottom-Right 90° corner arc (0 -> +Pi/2 CW in draw space)
            for (int k = 0; k < cSegs; k++)
            {
                float a = ((float)k / cSegs) * MathHelper.PiOver2;
                Vector2 n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                Vector2 rel = new Vector2(ix, iy) + n * r;
                pts[idx] = centerDraw + rel;
                norms[idx] = n;
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 5. Bottom flat edge (right -> left, draw normal DOWN = (0, +1))
            for (int k = 0; k < eSegs; k++)
            {
                float t = (float)k / eSegs;
                Vector2 rel = new Vector2(MathHelper.Lerp(ix, -ix, t), iy + r);
                pts[idx] = centerDraw + rel;
                norms[idx] = new Vector2(0f, 1f);
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 6. Bottom-Left 90° corner arc (+Pi/2 -> +Pi CW in draw space)
            for (int k = 0; k < cSegs; k++)
            {
                float a = MathHelper.PiOver2 + ((float)k / cSegs) * MathHelper.PiOver2;
                Vector2 n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                Vector2 rel = new Vector2(-ix, iy) + n * r;
                pts[idx] = centerDraw + rel;
                norms[idx] = n;
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 7. Left flat edge (bottom -> top, draw normal LEFT = (-1, 0))
            for (int k = 0; k < eSegs; k++)
            {
                float t = (float)k / eSegs;
                Vector2 rel = new Vector2(-(ix + r), MathHelper.Lerp(iy, -iy, t));
                pts[idx] = centerDraw + rel;
                norms[idx] = new Vector2(-1f, 0f);
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // 8. Top-Left 90° corner arc (+Pi -> +3Pi/2 CW in draw space)
            for (int k = 0; k < cSegs; k++)
            {
                float a = MathHelper.Pi + ((float)k / cSegs) * MathHelper.PiOver2;
                Vector2 n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                Vector2 rel = new Vector2(-ix, -iy) + n * r;
                pts[idx] = centerDraw + rel;
                norms[idx] = n;
                bearings[idx] = ShieldMath.VectorToAngleDeg(new Vector2(rel.X, -rel.Y));
                idx++;
            }

            // Close loop cleanly back to vertex 0
            pts[idx] = pts[0];
            norms[idx] = norms[0];
            bearings[idx] = bearings[0];
        }

        /// <summary>
        /// Emits a quad into <see cref="_meshVerts"/> with an optional CW-winding guard in draw space
        /// (+X right, +Y down) so quads rendered under MonoGame's default <c>CullCounterClockwise</c>
        /// rasterizer never backface-cull regardless of item flip direction (<c>Dir = +1 / -1</c>).
        /// </summary>
        private void EmitQuadUv(
            int quadIdx,
            Vector2 out0,
            Vector2 out1,
            Vector2 in0,
            Vector2 in1,
            Color outCol0,
            Color outCol1,
            Color inCol0,
            Color inCol1,
            Vector2 uvOut0,
            Vector2 uvOut1,
            Vector2 uvIn0,
            Vector2 uvIn1,
            bool ensureCwWinding)
        {
            if (ensureCwWinding)
            {
                float cross1 = (out1.X - out0.X) * (in0.Y - out0.Y) - (out1.Y - out0.Y) * (in0.X - out0.X);
                float cross2 = (in1.X - out1.X) * (in0.Y - out1.Y) - (in1.Y - out1.Y) * (in0.X - out1.X);
                if (cross1 < 0f || (MathF.Abs(cross1) < 1e-5f && cross2 < 0f))
                {
                    (out0, out1) = (out1, out0);
                    (in0, in1) = (in1, in0);
                    (outCol0, outCol1) = (outCol1, outCol0);
                    (inCol0, inCol1) = (inCol1, inCol0);
                    (uvOut0, uvOut1) = (uvOut1, uvOut0);
                    (uvIn0, uvIn1) = (uvIn1, uvIn0);
                }
            }

            int q = quadIdx * 4;
            _meshVerts[q + 0] = MakeVert(out0, outCol0, uvOut0.X, uvOut0.Y);
            _meshVerts[q + 1] = MakeVert(out1, outCol1, uvOut1.X, uvOut1.Y);
            _meshVerts[q + 2] = MakeVert(in0, inCol0, uvIn0.X, uvIn0.Y);
            _meshVerts[q + 3] = MakeVert(in1, inCol1, uvIn1.X, uvIn1.Y);
        }

        /// <summary>
        /// Draws a zero-allocation 2-band feathered curved ribbon (inner edge -&gt; spine -&gt; outer edge)
        /// along an arbitrary draw-space polyline <paramref name="spinePts"/> with per-vertex outward normals,
        /// longitudinal fade weights, and localized impact lobe boosts.
        /// Supports flat UVs, curve-aligned local UVs (<paramref name="useLocalUv"/>), or seamless
        /// hull/character-anchored planar UVs (<paramref name="usePlanarUv"/>) for closed loops.
        /// </summary>
        private void DrawCurvedRibbonTwoBand(
            SpriteBatch sb,
            Texture2D tex,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<Vector2> normals,
            ReadOnlySpan<float> sCoords,
            ReadOnlySpan<float> envWeights,
            ReadOnlySpan<float> hitLobes,
            float innerOffset,
            float outerOffset,
            Color baseTint,
            Color flashTint,
            float peakAlpha,
            float lobeAlphaBoost,
            float flashLerpScale,
            bool useLocalUv,
            float invTile,
            float uScroll,
            float vScroll,
            bool ensureCwWinding,
            float layerDepth,
            bool usePlanarUv = false,
            Vector2 uvOriginDraw = default)
        {
            int segs = spinePts.Length - 1;
            if (segs <= 0 || segs * 2 > MaxMeshQuads) { return; }

            Vector2 flatUv = new Vector2(0.5f, 0.5f);
            float uInner = innerOffset * invTile + vScroll;
            float uSpine = vScroll;
            float uOuter = outerOffset * invTile + vScroll;

            int quadIdx = 0;
            for (int i = 0; i < segs; i++)
            {
                float w0 = envWeights[i];
                float w1 = envWeights[i + 1];
                if (w0 <= 1e-4f && w1 <= 1e-4f) { continue; }

                float lobe0 = hitLobes[i];
                float lobe1 = hitLobes[i + 1];
                Color tint0 = (lobe0 > 0.001f && flashLerpScale > 0f) ? Color.Lerp(baseTint, flashTint, Math.Clamp(lobe0 * flashLerpScale, 0f, 1f)) : baseTint;
                Color tint1 = (lobe1 > 0.001f && flashLerpScale > 0f) ? Color.Lerp(baseTint, flashTint, Math.Clamp(lobe1 * flashLerpScale, 0f, 1f)) : baseTint;

                float a0 = Math.Clamp((peakAlpha + lobe0 * lobeAlphaBoost) * w0, 0f, 1f);
                float a1 = Math.Clamp((peakAlpha + lobe1 * lobeAlphaBoost) * w1, 0f, 1f);
                if (a0 <= 1e-4f && a1 <= 1e-4f) { continue; }

                Color spineCol0 = WithAdditiveAlpha(tint0, a0);
                Color spineCol1 = WithAdditiveAlpha(tint1, a1);
                Color zeroCol0 = WithAdditiveAlpha(tint0, 0f);
                Color zeroCol1 = WithAdditiveAlpha(tint1, 0f);

                Vector2 c0 = spinePts[i];
                Vector2 c1 = spinePts[i + 1];
                Vector2 n0 = normals[i];
                Vector2 n1 = normals[i + 1];

                Vector2 back0 = c0 + n0 * innerOffset;
                Vector2 back1 = c1 + n1 * innerOffset;
                Vector2 front0 = c0 + n0 * outerOffset;
                Vector2 front1 = c1 + n1 * outerOffset;

                if (usePlanarUv && invTile > 0f)
                {
                    Vector2 uvC0 = new Vector2((c0.X - uvOriginDraw.X) * invTile + uScroll, (c0.Y - uvOriginDraw.Y) * invTile + vScroll);
                    Vector2 uvC1 = new Vector2((c1.X - uvOriginDraw.X) * invTile + uScroll, (c1.Y - uvOriginDraw.Y) * invTile + vScroll);
                    Vector2 uvB0 = new Vector2((back0.X - uvOriginDraw.X) * invTile + uScroll, (back0.Y - uvOriginDraw.Y) * invTile + vScroll);
                    Vector2 uvB1 = new Vector2((back1.X - uvOriginDraw.X) * invTile + uScroll, (back1.Y - uvOriginDraw.Y) * invTile + vScroll);
                    Vector2 uvF0 = new Vector2((front0.X - uvOriginDraw.X) * invTile + uScroll, (front0.Y - uvOriginDraw.Y) * invTile + vScroll);
                    Vector2 uvF1 = new Vector2((front1.X - uvOriginDraw.X) * invTile + uScroll, (front1.Y - uvOriginDraw.Y) * invTile + vScroll);

                    EmitQuadUv(quadIdx++, c0, c1, back0, back1, spineCol0, spineCol1, zeroCol0, zeroCol1, uvC0, uvC1, uvB0, uvB1, ensureCwWinding);
                    EmitQuadUv(quadIdx++, front0, front1, c0, c1, zeroCol0, zeroCol1, spineCol0, spineCol1, uvF0, uvF1, uvC0, uvC1, ensureCwWinding);
                }
                else if (useLocalUv && sCoords.Length > i + 1)
                {
                    float v0 = sCoords[i] * invTile - uScroll;
                    float v1 = sCoords[i + 1] * invTile - uScroll;

                    EmitQuadUv(
                        quadIdx++,
                        c0, c1, back0, back1,
                        spineCol0, spineCol1, zeroCol0, zeroCol1,
                        new Vector2(uSpine, v0), new Vector2(uSpine, v1),
                        new Vector2(uInner, v0), new Vector2(uInner, v1),
                        ensureCwWinding);

                    EmitQuadUv(
                        quadIdx++,
                        front0, front1, c0, c1,
                        zeroCol0, zeroCol1, spineCol0, spineCol1,
                        new Vector2(uOuter, v0), new Vector2(uOuter, v1),
                        new Vector2(uSpine, v0), new Vector2(uSpine, v1),
                        ensureCwWinding);
                }
                else
                {
                    EmitQuadUv(
                        quadIdx++,
                        c0, c1, back0, back1,
                        spineCol0, spineCol1, zeroCol0, zeroCol1,
                        flatUv, flatUv, flatUv, flatUv,
                        ensureCwWinding);

                    EmitQuadUv(
                        quadIdx++,
                        front0, front1, c0, c1,
                        zeroCol0, zeroCol1, spineCol0, spineCol1,
                        flatUv, flatUv, flatUv, flatUv,
                        ensureCwWinding);
                }
            }

            if (quadIdx > 0)
            {
                sb.Draw(tex, _meshVerts, layerDepth, quadIdx);
            }
        }

        /// <summary>
        /// Pass 0 helper: draws a smoked dark-slate contrast under-veil strictly beneath the additive
        /// hardlight passes inside Barotrauma's existing <c>NonPremultiplied</c> batch (CW-winding guarded).
        /// </summary>
        private void DrawContourUnderVeil(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> pts,
            ReadOnlySpan<Vector2> norms,
            ReadOnlySpan<float> bearings,
            float innerOffset,
            float outerOffset,
            float endpointFeatherFrac,
            in HardlightPalette pal,
            float peakAlpha,
            float lobeAlphaBoost,
            float impactAngleDeg,
            float impactHalfSpanDeg,
            float layerDepth)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            int count = pts.Length;
            if (whiteTex == null || count < 2 || count > 65 || (count - 1) * 2 > MaxMeshQuads) { return; }

            int segs = count - 1;
            Span<float> envWeights = stackalloc float[count];
            Span<float> hitLobes = stackalloc float[count];

            for (int i = 0; i < count; i++)
            {
                envWeights[i] = endpointFeatherFrac > 1e-4f
                    ? ComputeArcEndpointFade((float)i / segs, endpointFeatherFrac)
                    : 1f;
                hitLobes[i] = ComputeImpactLobe(bearings[i], impactAngleDeg, pal.HitBoost, impactHalfSpanDeg);
            }

            DrawCurvedRibbonTwoBand(
                sb,
                whiteTex,
                pts,
                norms,
                ReadOnlySpan<float>.Empty,
                envWeights,
                hitLobes,
                innerOffset: innerOffset,
                outerOffset: outerOffset,
                baseTint: pal.UnderVeilRgb,
                flashTint: pal.UnderVeilRgb,
                peakAlpha: peakAlpha,
                lobeAlphaBoost: lobeAlphaBoost,
                flashLerpScale: 0f,
                useLocalUv: false,
                invTile: 0f,
                uScroll: 0f,
                vScroll: 0f,
                ensureCwWinding: true,
                layerDepth: layerDepth);
        }

        /// <summary>
        /// Unified Barotrauma-Native Hardlight Shield Pass (Buckler standard):
        /// atmospheric outer haze + marbled painterly <c>hardlight_field.png</c> body plasma +
        /// optional subtle hit-only weathered hex shimmer + dual-layer tapered harmonic crest ribbons
        /// (zero raw <c>ShapeExtensions.DrawLine</c>).
        /// </summary>
        private void DrawThreeStopHardlightContour(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> pts,
            ReadOnlySpan<Vector2> norms,
            ReadOnlySpan<float> bearings,
            ReadOnlySpan<float> sCoords,
            bool isClosedLoop,
            Vector2 uvOriginDraw,
            float innerNormalOffset,
            float outerFeather,
            float fieldOuterFeatherScale,
            float endpointFeatherFrac,
            in HardlightPalette pal,
            float hazeBasePeak,
            float hazeLobeBoost,
            float fieldBasePeak,
            float fieldLobeBoost,
            float hexHitLobeBoost,
            float crestBaseAlpha,
            float crestLobeBoost,
            float crestHalfWidthPx,
            float hitCrestWidthBoostPx,
            float impactAngleDeg,
            float impactHalfSpanDeg,
            float uScroll,
            float vScroll,
            float invTile,
            ushort itemId,
            double now,
            float hazeDepth,
            float fieldDepth,
            float hexHitDepth,
            float crestOuterDepth,
            float crestInnerDepth)
        {
            int count = pts.Length;
            if (count < 2 || count > 65 || (count - 1) * 2 > MaxMeshQuads) { return; }

            int segs = count - 1;
            Span<float> envWeights = stackalloc float[count];
            Span<float> hitLobes = stackalloc float[count];
            Span<float> shimmer = stackalloc float[count];
            Span<float> outerHalfW = stackalloc float[count];
            Span<float> innerHalfW = stackalloc float[count];

            float nowF = (float)now;
            float salt = itemId * 0.47f;

            for (int i = 0; i < count; i++)
            {
                float frac = (float)i / segs;
                float env = isClosedLoop ? 1f : ComputeArcEndpointFade(frac, endpointFeatherFrac);
                float lobe = ComputeImpactLobe(bearings[i], impactAngleDeg, pal.HitBoost, impactHalfSpanDeg);

                float wave;
                if (isClosedLoop)
                {
                    float theta = frac * MathHelper.TwoPi;
                    float w1 = MathF.Sin(theta * 3f - nowF * 2.8f);
                    float w2 = MathF.Sin(theta * 5f + nowF * 4.4f + salt);
                    wave = 0.5f + 0.5f * (w1 * 0.65f + w2 * 0.35f);
                }
                else
                {
                    float sVal = sCoords.Length > i ? sCoords[i] : (frac * 180f);
                    float w1 = MathF.Sin(sVal * 0.045f - nowF * 3.4f);
                    float w2 = MathF.Sin(sVal * 0.095f + nowF * 5.2f + salt);
                    wave = 0.5f + 0.5f * (w1 * 0.65f + w2 * 0.35f);
                }

                float sh = 0.85f + 0.15f * wave;
                float taper = 1f;
                if (!isClosedLoop)
                {
                    float uEdge = MathF.Abs(2f * frac - 1f);
                    taper = MathF.Pow(Math.Max(0f, 1f - uEdge * uEdge), 0.72f);
                }

                float hw = (crestHalfWidthPx * taper + lobe * hitCrestWidthBoostPx) * (0.88f + 0.12f * sh);
                envWeights[i] = env;
                hitLobes[i] = lobe;
                shimmer[i] = sh;
                outerHalfW[i] = hw;
                innerHalfW[i] = hw * 0.42f;
            }

            if (isClosedLoop)
            {
                shimmer[segs] = shimmer[0];
                hitLobes[segs] = hitLobes[0];
                outerHalfW[segs] = outerHalfW[0];
                innerHalfW[segs] = innerHalfW[0];
            }

            Texture2D? whiteTex = GUI.WhiteTexture;

            // Pass 1a: Soft atmospheric outer halo (0 -> peak @ shield surface -> 0 outer ocean dissolve)
            if (whiteTex != null)
            {
                DrawCurvedRibbonTwoBand(
                    sb,
                    whiteTex,
                    pts,
                    norms,
                    ReadOnlySpan<float>.Empty,
                    envWeights,
                    hitLobes,
                    innerOffset: innerNormalOffset,
                    outerOffset: outerFeather,
                    baseTint: pal.OuterHazeRgb,
                    flashTint: pal.CrestHotRgb,
                    peakAlpha: hazeBasePeak,
                    lobeAlphaBoost: hazeLobeBoost,
                    flashLerpScale: 0.42f,
                    useLocalUv: false,
                    invTile: 0f,
                    uScroll: 0f,
                    vScroll: 0f,
                    ensureCwWinding: false,
                    layerDepth: hazeDepth);
            }

            // Pass 1b: Painterly marbled hardlight plasma field (hardlight_field.png)
            Texture2D? fieldTex = ResolveHardlightFieldTexture();
            if (fieldTex != null)
            {
                bool usePlanar = isClosedLoop || sCoords.Length < count;
                DrawCurvedRibbonTwoBand(
                    sb,
                    fieldTex,
                    pts,
                    norms,
                    usePlanar ? ReadOnlySpan<float>.Empty : sCoords,
                    envWeights,
                    hitLobes,
                    innerOffset: innerNormalOffset,
                    outerOffset: outerFeather * fieldOuterFeatherScale,
                    baseTint: pal.BodyPlasmaRgb,
                    flashTint: pal.CrestHotRgb,
                    peakAlpha: fieldBasePeak,
                    lobeAlphaBoost: fieldLobeBoost,
                    flashLerpScale: 0.55f,
                    useLocalUv: !usePlanar,
                    invTile: invTile,
                    uScroll: uScroll,
                    vScroll: vScroll,
                    ensureCwWinding: false,
                    layerDepth: fieldDepth,
                    usePlanarUv: usePlanar,
                    uvOriginDraw: uvOriginDraw);
            }

            // Pass 1c: Ultra-subtle weathered hex interference ripple strictly inside localized impact lobes
            if (hexHitLobeBoost > 0.005f && pal.HitBoost > 0.04f && _hexGridTexture is { IsDisposed: false } hexTex)
            {
                DrawCurvedRibbonTwoBand(
                    sb,
                    hexTex,
                    pts,
                    norms,
                    ReadOnlySpan<float>.Empty,
                    envWeights,
                    hitLobes,
                    innerOffset: innerNormalOffset * 0.78f,
                    outerOffset: outerFeather * 0.65f,
                    baseTint: pal.BodyPlasmaRgb,
                    flashTint: pal.CrestHotRgb,
                    peakAlpha: 0f,
                    lobeAlphaBoost: hexHitLobeBoost,
                    flashLerpScale: 0.60f,
                    useLocalUv: false,
                    invTile: invTile * 1.15f,
                    uScroll: uScroll * 0.6f,
                    vScroll: vScroll * 0.6f,
                    ensureCwWinding: false,
                    layerDepth: hexHitDepth,
                    usePlanarUv: true,
                    uvOriginDraw: uvOriginDraw);
            }

            // Pass 2: Dual-layer tapered harmonic leading deflection crest + incandescent inner core
            if (whiteTex != null)
            {
                DrawCurvedTaperedCrestRibbon(
                    sb,
                    whiteTex,
                    pts,
                    norms,
                    outerHalfW,
                    envWeights,
                    hitLobes,
                    shimmer,
                    baseTint: pal.BodyPlasmaRgb,
                    flashTint: pal.CrestHotRgb,
                    baseAlpha: crestBaseAlpha,
                    lobeAlphaBoost: crestLobeBoost,
                    flashLerpScale: 0.65f,
                    layerDepth: crestOuterDepth);

                DrawCurvedTaperedCrestRibbon(
                    sb,
                    whiteTex,
                    pts,
                    norms,
                    innerHalfW,
                    envWeights,
                    hitLobes,
                    shimmer,
                    baseTint: pal.CrestHotRgb,
                    flashTint: Color.White,
                    baseAlpha: crestBaseAlpha * 0.72f,
                    lobeAlphaBoost: crestLobeBoost * 1.15f,
                    flashLerpScale: 0.75f,
                    layerDepth: crestInnerDepth);
            }
        }

        /// <summary>
        /// Draws a smoothly tapered, zero-allocation curved leading-crest ribbon with per-vertex
        /// half-widths and harmonic shimmer (replacing hard-edged <c>ShapeExtensions.DrawLine</c>).
        /// </summary>
        private void DrawCurvedTaperedCrestRibbon(
            SpriteBatch sb,
            Texture2D whiteTex,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<Vector2> normals,
            ReadOnlySpan<float> halfWidths,
            ReadOnlySpan<float> envWeights,
            ReadOnlySpan<float> hitLobes,
            ReadOnlySpan<float> shimmer,
            Color baseTint,
            Color flashTint,
            float baseAlpha,
            float lobeAlphaBoost,
            float flashLerpScale,
            float layerDepth)
        {
            int segs = spinePts.Length - 1;
            if (segs <= 0 || segs * 2 > MaxMeshQuads) { return; }

            Vector2 flatUv = new Vector2(0.5f, 0.5f);
            int quadIdx = 0;

            for (int i = 0; i < segs; i++)
            {
                float hw0 = halfWidths[i];
                float hw1 = halfWidths[i + 1];
                if (hw0 <= 0.05f && hw1 <= 0.05f) { continue; }

                float w0 = envWeights[i];
                float w1 = envWeights[i + 1];
                if (w0 <= 1e-4f && w1 <= 1e-4f) { continue; }

                float lobe0 = hitLobes[i];
                float lobe1 = hitLobes[i + 1];
                Color tint0 = lobe0 > 0.001f ? Color.Lerp(baseTint, flashTint, Math.Clamp(lobe0 * flashLerpScale, 0f, 1f)) : baseTint;
                Color tint1 = lobe1 > 0.001f ? Color.Lerp(baseTint, flashTint, Math.Clamp(lobe1 * flashLerpScale, 0f, 1f)) : baseTint;

                float a0 = Math.Clamp((baseAlpha * shimmer[i] + lobe0 * lobeAlphaBoost) * w0, 0f, 1f);
                float a1 = Math.Clamp((baseAlpha * shimmer[i + 1] + lobe1 * lobeAlphaBoost) * w1, 0f, 1f);

                Color cCol0 = WithAdditiveAlpha(tint0, a0);
                Color cCol1 = WithAdditiveAlpha(tint1, a1);
                Color zCol0 = WithAdditiveAlpha(tint0, 0f);
                Color zCol1 = WithAdditiveAlpha(tint1, 0f);

                Vector2 p0 = spinePts[i];
                Vector2 p1 = spinePts[i + 1];
                Vector2 n0 = normals[i];
                Vector2 n1 = normals[i + 1];

                Vector2 in0 = p0 - n0 * hw0;
                Vector2 in1 = p1 - n1 * hw1;
                Vector2 out0 = p0 + n0 * hw0;
                Vector2 out1 = p1 + n1 * hw1;

                EmitQuadUv(quadIdx++, p0, p1, in0, in1, cCol0, cCol1, zCol0, zCol1, flatUv, flatUv, flatUv, flatUv, ensureCwWinding: false);
                EmitQuadUv(quadIdx++, out0, out1, p0, p1, zCol0, zCol1, cCol0, cCol1, flatUv, flatUv, flatUv, flatUv, ensureCwWinding: false);
            }

            if (quadIdx > 0)
            {
                sb.Draw(whiteTex, _meshVerts, layerDepth, quadIdx);
            }
        }

        /// <summary>
        /// Draws a clean feathered closed circular ring ribbon (outer halo + tight core),
        /// replacing raw polygonal <c>DrawEllipseOutline</c> calls on world shield rings, pulses &amp; halos.
        /// </summary>
        private void DrawCircularTaperedRingRibbon(
            SpriteBatch sb,
            Vector2 centerDraw,
            float radius,
            int segments,
            Color outerTint,
            Color coreTint,
            float outerAlpha,
            float coreAlpha,
            float halfWidthPx,
            float layerDepth)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex == null || radius <= 1f || halfWidthPx <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 12, Math.Min(56, MaxMeshQuads / 2));
            int count = segs + 1;
            Span<Vector2> pts = stackalloc Vector2[count];
            Span<Vector2> norms = stackalloc Vector2[count];
            Span<float> outerHw = stackalloc float[count];
            Span<float> innerHw = stackalloc float[count];
            Span<float> ones = stackalloc float[count];
            Span<float> zeros = stackalloc float[count];

            float step = MathHelper.TwoPi / segs;
            for (int i = 0; i < segs; i++)
            {
                float a = i * step;
                Vector2 n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                pts[i] = centerDraw + n * radius;
                norms[i] = n;
                outerHw[i] = halfWidthPx;
                innerHw[i] = halfWidthPx * 0.42f;
                ones[i] = 1f;
                zeros[i] = 0f;
            }
            pts[segs] = pts[0];
            norms[segs] = norms[0];
            outerHw[segs] = halfWidthPx;
            innerHw[segs] = halfWidthPx * 0.42f;
            ones[segs] = 1f;
            zeros[segs] = 0f;

            if (outerAlpha > 0.005f)
            {
                DrawCurvedTaperedCrestRibbon(
                    sb, whiteTex, pts, norms, outerHw, ones, zeros, ones,
                    outerTint, coreTint, outerAlpha, 0f, 0f, layerDepth);
            }
            if (coreAlpha > 0.005f)
            {
                DrawCurvedTaperedCrestRibbon(
                    sb, whiteTex, pts, norms, innerHw, ones, zeros, ones,
                    coreTint, Color.White, coreAlpha, 0f, 0f, Math.Max(0.001f, layerDepth - 0.001f));
            }
        }

        /// <summary>
        /// Draws soft feathered dashed ribbon segments along a polyline (used for collapsed / EMP
        /// reboot flicker previews instead of raw jagged <c>DrawLine</c> dashes).
        /// </summary>
        private void DrawDashedFeatheredRibbon(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> pts,
            ReadOnlySpan<Vector2> norms,
            Color tint,
            float alpha,
            float halfWidthPx,
            float layerDepth)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            int segs = pts.Length - 1;
            if (whiteTex == null || segs <= 0 || alpha <= 0.005f) { return; }

            Vector2 flatUv = new Vector2(0.5f, 0.5f);
            Color cCol = WithAdditiveAlpha(tint, alpha);
            Color zCol = WithAdditiveAlpha(tint, 0f);
            int quadIdx = 0;

            for (int i = 0; i < segs && quadIdx + 2 <= MaxMeshQuads; i += 2)
            {
                Vector2 p0 = pts[i];
                Vector2 p1 = pts[i + 1];
                Vector2 n0 = norms[i];
                Vector2 n1 = norms[i + 1];

                EmitQuadUv(quadIdx++, p0, p1, p0 - n0 * halfWidthPx, p1 - n1 * halfWidthPx, cCol, cCol, zCol, zCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding: false);
                EmitQuadUv(quadIdx++, p0 + n0 * halfWidthPx, p1 + n1 * halfWidthPx, p0, p1, zCol, zCol, cCol, cCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding: false);
            }

            if (quadIdx > 0)
            {
                sb.Draw(whiteTex, _meshVerts, layerDepth, quadIdx);
            }
        }

        /// <summary>
        /// Draws a mitered 5-quad feathered rectangle (solid core + 4 seamless outward-fading skirts)
        /// for Breach-Seal smoked under-veils and atmospheric outer haze panes.
        /// </summary>
        private void DrawFeatheredRectVeil(
            SpriteBatch sb,
            Vector2 tl,
            Vector2 tr,
            Vector2 bl,
            Vector2 br,
            Color coreTint,
            float coreAlpha,
            float featherPx,
            bool ensureCwWinding,
            float layerDepth)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex == null || coreAlpha <= 0.004f) { return; }

            Vector2 flatUv = new Vector2(0.5f, 0.5f);
            Color cCol = WithAdditiveAlpha(coreTint, coreAlpha);
            Color zCol = WithAdditiveAlpha(coreTint, 0f);

            float f = Math.Max(0.5f, featherPx);
            Vector2 tlOut = new Vector2(tl.X - f, tl.Y - f);
            Vector2 trOut = new Vector2(tr.X + f, tr.Y - f);
            Vector2 blOut = new Vector2(bl.X - f, bl.Y + f);
            Vector2 brOut = new Vector2(br.X + f, br.Y + f);

            EmitQuadUv(0, tl, tr, bl, br, cCol, cCol, cCol, cCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding);
            EmitQuadUv(1, tlOut, trOut, tl, tr, zCol, zCol, cCol, cCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding);
            EmitQuadUv(2, bl, br, blOut, brOut, cCol, cCol, zCol, zCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding);
            EmitQuadUv(3, tlOut, tl, blOut, bl, zCol, cCol, zCol, cCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding);
            EmitQuadUv(4, tr, trOut, br, brOut, cCol, zCol, cCol, zCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding);

            sb.Draw(whiteTex, _meshVerts, layerDepth, 5);
        }

        /// <summary>
        /// Draws a soft feathered tapered projection cone (2 edge-faded quads) bridging an emitter point
        /// <paramref name="startPt"/> (half-width <paramref name="startHalfW"/>) to a target point
        /// <paramref name="endPt"/> (half-width <paramref name="endHalfW"/>) in draw space.
        /// </summary>
        private void DrawFeatheredEmitterCone(
            SpriteBatch sb,
            Texture2D whiteTex,
            Vector2 startPt,
            Vector2 endPt,
            float startHalfW,
            float endHalfW,
            Color startTint,
            Color endTint,
            float startAlpha,
            float endAlpha,
            float layerDepth)
        {
            Vector2 delta = endPt - startPt;
            float len = delta.Length();
            if (!float.IsFinite(len) || len < 0.5f) { return; }

            Vector2 dir = delta / len;
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            Vector2 flatUv = new Vector2(0.5f, 0.5f);

            Color sCol = WithAdditiveAlpha(startTint, startAlpha);
            Color eCol = WithAdditiveAlpha(endTint, endAlpha);
            Color sZero = WithAdditiveAlpha(startTint, 0f);
            Color eZero = WithAdditiveAlpha(endTint, 0f);

            Vector2 sL = startPt - perp * startHalfW;
            Vector2 sR = startPt + perp * startHalfW;
            Vector2 eL = endPt - perp * endHalfW;
            Vector2 eR = endPt + perp * endHalfW;

            EmitQuadUv(0, startPt, endPt, sL, eL, sCol, eCol, sZero, eZero, flatUv, flatUv, flatUv, flatUv, ensureCwWinding: false);
            EmitQuadUv(1, sR, eR, startPt, endPt, sZero, eZero, sCol, eCol, flatUv, flatUv, flatUv, flatUv, ensureCwWinding: false);
            sb.Draw(whiteTex, _meshVerts, layerDepth, 2);
        }

        private static void DrawDashedCircularArcOutline(
            SpriteBatch sb,
            Vector2 centerDraw,
            float radius,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;
            float r0 = -startDeg * ShieldMath.DegToRad;
            Vector2 prev = new Vector2(centerDraw.X + MathF.Cos(r0) * radius, centerDraw.Y + MathF.Sin(r0) * radius);
            for (int i = 1; i <= segs; i++)
            {
                float rad = -(startDeg + i * stepDeg) * ShieldMath.DegToRad;
                Vector2 cur = new Vector2(centerDraw.X + MathF.Cos(rad) * radius, centerDraw.Y + MathF.Sin(rad) * radius);
                if ((i & 1) == 0)
                {
                    ShapeExtensions.DrawLine(sb, prev, cur, color, thickness);
                }
                prev = cur;
            }
        }

        private void DrawFieldDisc(
            SpriteBatch sb,
            Texture2D tex,
            Vector2 centerDraw,
            float radius,
            int segments,
            Color centerColor,
            Color rimColor,
            float uvScroll,
            float invTile,
            bool ensureCwWinding,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 8, MaxMeshQuads);
            float step = MathHelper.TwoPi / segs;
            bool useTexUv = invTile > 0f;
            Vector2 centerUv = useTexUv ? new Vector2(uvScroll, uvScroll * 0.35f) : new Vector2(0.5f, 0.5f);

            for (int i = 0; i < segs; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;
                Vector2 rel0 = new Vector2(radius * MathF.Cos(a0), radius * MathF.Sin(a0));
                Vector2 rel1 = new Vector2(radius * MathF.Cos(a1), radius * MathF.Sin(a1));
                Vector2 out0 = centerDraw + rel0;
                Vector2 out1 = centerDraw + rel1;

                Vector2 uv0 = useTexUv
                    ? new Vector2(rel0.X * invTile + uvScroll, rel0.Y * invTile + uvScroll * 0.35f)
                    : centerUv;
                Vector2 uv1 = useTexUv
                    ? new Vector2(rel1.X * invTile + uvScroll, rel1.Y * invTile + uvScroll * 0.35f)
                    : centerUv;

                EmitQuadUv(
                    i,
                    out0, out1, centerDraw, centerDraw,
                    rimColor, rimColor, centerColor, centerColor,
                    uv0, uv1, centerUv, centerUv,
                    ensureCwWinding);
            }

            sb.Draw(tex, _meshVerts, layerDepth, segs);
        }

        private static VertexPositionColorTexture MakeVert(Vector2 pos, Color color, float u, float v)
        {
            return new VertexPositionColorTexture(new Vector3(pos.X, pos.Y, 0f), color, new Vector2(u, v));
        }

        // ---- Color, Angle, Distortion & Bounds Math Helpers ----

        private static void SubmitPositionalDistortion(Camera cam, Vector2 worldPos, float strength, float radiusPx)
        {
            if (strength <= 0.002f || radiusPx <= 4f) { return; }
            int w = GameMain.GraphicsWidth;
            int h = GameMain.GraphicsHeight;
            if (w <= 0 || h <= 0) { return; }

            var gs = GameMain.GameScreen;
            if (gs == null) { return; }

            Vector2 screenPx = cam.WorldToScreen(worldPos);
            Vector2 uv = new Vector2(screenPx.X / w, screenPx.Y / h);
            gs.AddPositionalDistortion(uv, Math.Clamp(strength, 0f, 0.14f), Math.Clamp(radiusPx, 16f, 450f));
        }

        private static Color WithAdditiveAlpha(Color rgb, float alpha)
        {
            return new Color(rgb, Math.Clamp(alpha, 0f, 1f));
        }

        internal static Color GetShieldDisplayColor(ShieldRuntimeState state, double now, out float alphaMult, out float hitBoost)
        {
            HardlightPalette pal = ApplyBaroHardlightPalette(state, state.Item?.ID ?? 0, now, applyWorldOpacity: false);
            alphaMult = pal.AlphaMult;
            hitBoost = pal.HitBoost;
            return pal.BodyPlasmaRgb;
        }

        private static float ResolveCharacterFacingDeg(Character character, ShieldRuntimeState state)
        {
            if (ReferenceEquals(character, Character.Controlled))
            {
                Vector2 cursorWorld = character.CursorWorldPosition;
                if (float.IsFinite(cursorWorld.X) && float.IsFinite(cursorWorld.Y))
                {
                    Vector2 delta = cursorWorld - character.DrawPosition;
                    if (delta.LengthSquared() > 4f)
                    {
                        return ShieldMath.VectorToAngleDeg(delta);
                    }
                }
            }
            return state.FacingAngleDeg;
        }

        private static Vector2 WorldToDraw(Vector2 worldPos)
        {
            return new Vector2(worldPos.X, -worldPos.Y);
        }

        internal static bool IsBoundsNearWorldView(Vector2 centerWorld, float halfW, float halfH, Rectangle worldView)
        {
            if (!float.IsFinite(centerWorld.X) || !float.IsFinite(centerWorld.Y) ||
                !float.IsFinite(halfW) || !float.IsFinite(halfH))
            {
                return false;
            }

            // Camera.WorldView in Barotrauma has X=left, Y=top (maxY), Width, Height
            float viewLeft = worldView.X;
            float viewRight = worldView.X + worldView.Width;
            float viewTop = worldView.Y;
            float viewBottom = worldView.Y - worldView.Height;

            return (centerWorld.X + halfW >= viewLeft) &&
                   (centerWorld.X - halfW <= viewRight) &&
                   (centerWorld.Y + halfH >= viewBottom) &&
                   (centerWorld.Y - halfH <= viewTop);
        }
    }
}

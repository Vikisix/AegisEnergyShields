using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // ---- Procedural Mesh, 3-Stop Shell & Geometry Helpers (Zero-Allocation) ----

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

        private void EmitFadingQuad(
            int quadIdx,
            Vector2 out0,
            Vector2 out1,
            Vector2 in0,
            Vector2 in1,
            Color outCol0,
            Color outCol1,
            Color inCol0,
            Color inCol1,
            float uvScroll,
            float invTile)
        {
            int q = quadIdx * 4;
            if (invTile > 0f)
            {
                _meshVerts[q + 0] = MakeVert(out0, outCol0, out0.X * invTile + uvScroll, out0.Y * invTile);
                _meshVerts[q + 1] = MakeVert(out1, outCol1, out1.X * invTile + uvScroll, out1.Y * invTile);
                _meshVerts[q + 2] = MakeVert(in0, inCol0, in0.X * invTile + uvScroll, in0.Y * invTile);
                _meshVerts[q + 3] = MakeVert(in1, inCol1, in1.X * invTile + uvScroll, in1.Y * invTile);
            }
            else
            {
                _meshVerts[q + 0] = MakeVert(out0, outCol0, 0.5f, 0.5f);
                _meshVerts[q + 1] = MakeVert(out1, outCol1, 0.5f, 0.5f);
                _meshVerts[q + 2] = MakeVert(in0, inCol0, 0.5f, 0.5f);
                _meshVerts[q + 3] = MakeVert(in1, inCol1, 0.5f, 0.5f);
            }
        }

        private void DrawThreeStopContourShell(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> pts,
            ReadOnlySpan<Vector2> norms,
            ReadOnlySpan<float> bearings,
            float innerNormalOffset,
            float outerFeather,
            float hexOuterFeatherScale,
            float endpointFeatherFrac,
            Color tint,
            Color flashTint,
            float mistBasePeak,
            float mistLobeBoost,
            float hexBasePeak,
            float hexLobeBoost,
            float crestBaseAlpha,
            float crestLobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float uvScroll,
            float invTile,
            float mistInnerDepth,
            float mistOuterDepth,
            float hexInnerDepth,
            float hexOuterDepth,
            float crestThickness)
        {
            // 1. Soft 3-stop parallel energy mist (0.0 -> peak @ envelope -> 0.0 outer ocean dissolve)
            if (GUI.WhiteTexture != null)
            {
                DrawContourFadingStrip(
                    sb, GUI.WhiteTexture, pts, norms, bearings,
                    innerNormalOffset: innerNormalOffset, outerNormalOffset: 0f,
                    endpointFeatherFrac: endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: mistInnerDepth);

                DrawContourFadingStrip(
                    sb, GUI.WhiteTexture, pts, norms, bearings,
                    innerNormalOffset: 0f, outerNormalOffset: outerFeather,
                    endpointFeatherFrac: endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: mistOuterDepth);
            }

            // 2. Scrolled 3-stop hex lattice (world-space planar UVs — zero stretching along decks or corners)
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float hexOuterFeather = outerFeather * hexOuterFeatherScale;
                DrawContourFadingStrip(
                    sb, hexTex, pts, norms, bearings,
                    innerNormalOffset: innerNormalOffset, outerNormalOffset: 0f,
                    endpointFeatherFrac: endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll, invTile: invTile, layerDepth: hexInnerDepth);

                DrawContourFadingStrip(
                    sb, hexTex, pts, norms, bearings,
                    innerNormalOffset: 0f, outerNormalOffset: hexOuterFeather,
                    endpointFeatherFrac: endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll, invTile: invTile, layerDepth: hexOuterDepth);
            }

            // 3. Delicate shimmer crest with localized impact flare
            DrawContourCrestLine(
                sb, pts, bearings, endpointFeatherFrac: endpointFeatherFrac,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost, thickness: crestThickness);
        }

        private void DrawThreeStopCircularArc(
            SpriteBatch sb,
            Vector2 centerDraw,
            float innerR,
            float outerR,
            float outerFeather,
            float hexOuterFeatherScale,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            float endpointFeatherFrac,
            Color tint,
            Color flashTint,
            float mistBasePeak,
            float mistLobeBoost,
            float hexBasePeak,
            float hexLobeBoost,
            float crestBaseAlpha,
            float crestLobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float uvScroll,
            float invTile,
            float mistInnerDepth,
            float mistOuterDepth,
            float hexInnerDepth,
            float hexOuterDepth,
            float crestThickness)
        {
            if (GUI.WhiteTexture != null)
            {
                DrawFadingCircularArcStrip(
                    sb, GUI.WhiteTexture, centerDraw,
                    innerR, outerR,
                    facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: mistInnerDepth);

                DrawFadingCircularArcStrip(
                    sb, GUI.WhiteTexture, centerDraw,
                    outerR, outerR + outerFeather,
                    facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: mistOuterDepth);
            }

            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float hexOuterR = outerR + outerFeather * hexOuterFeatherScale;
                DrawFadingCircularArcStrip(
                    sb, hexTex, centerDraw,
                    innerR, outerR,
                    facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll, invTile: invTile, layerDepth: hexInnerDepth);

                DrawFadingCircularArcStrip(
                    sb, hexTex, centerDraw,
                    outerR, hexOuterR,
                    facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll, invTile: invTile, layerDepth: hexOuterDepth);
            }

            DrawFadingCircularArcCrest(
                sb, centerDraw, outerR,
                facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost, thickness: crestThickness);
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

        private void DrawOrientedEllipticalFadingBand(
            SpriteBatch sb,
            Texture2D tex,
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float innerMajor,
            float innerMinor,
            float outerMajor,
            float outerMinor,
            int segments,
            Color baseTint,
            Color flashTint,
            float innerBaseAlpha,
            float outerBaseAlpha,
            float innerLobeBoost,
            float outerLobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float impactHalfSpanDeg,
            float uvScroll,
            float invTile,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 8, MaxMeshQuads);
            float step = MathHelper.TwoPi / segs;

            Vector2 outRel0 = axisMajorDraw * outerMajor;
            Vector2 out0 = centerDraw + outRel0;
            Vector2 in0 = centerDraw + axisMajorDraw * innerMajor;
            float bearing0 = ShieldMath.VectorToAngleDeg(new Vector2(outRel0.X, -outRel0.Y));
            float lobe0 = ComputeImpactLobe(bearing0, impactAngleDeg, hitBoost, impactHalfSpanDeg);
            Color tint0 = lobe0 > 0.001f ? Color.Lerp(baseTint, flashTint, lobe0 * 0.55f) : baseTint;
            Color inCol0 = WithAdditiveAlpha(tint0, innerBaseAlpha + lobe0 * innerLobeBoost);
            Color outCol0 = WithAdditiveAlpha(tint0, outerBaseAlpha + lobe0 * outerLobeBoost);

            for (int i = 0; i < segs; i++)
            {
                float a1 = (i + 1) * step;
                float c1 = MathF.Cos(a1), s1 = MathF.Sin(a1);
                Vector2 outRel1 = axisMajorDraw * (outerMajor * c1) + axisMinorDraw * (outerMinor * s1);
                Vector2 inRel1 = axisMajorDraw * (innerMajor * c1) + axisMinorDraw * (innerMinor * s1);
                Vector2 out1 = centerDraw + outRel1;
                Vector2 in1 = centerDraw + inRel1;

                float bearing1 = ShieldMath.VectorToAngleDeg(new Vector2(outRel1.X, -outRel1.Y));
                float lobe1 = ComputeImpactLobe(bearing1, impactAngleDeg, hitBoost, impactHalfSpanDeg);
                Color tint1 = lobe1 > 0.001f ? Color.Lerp(baseTint, flashTint, lobe1 * 0.55f) : baseTint;
                Color inCol1 = WithAdditiveAlpha(tint1, innerBaseAlpha + lobe1 * innerLobeBoost);
                Color outCol1 = WithAdditiveAlpha(tint1, outerBaseAlpha + lobe1 * outerLobeBoost);

                EmitFadingQuad(i, out0, out1, in0, in1, outCol0, outCol1, inCol0, inCol1, uvScroll, invTile);

                out0 = out1;
                in0 = in1;
                inCol0 = inCol1;
                outCol0 = outCol1;
            }

            sb.Draw(tex, _meshVerts, layerDepth, segs);
        }

        private static void DrawOrientedEllipticalCrestLine(
            SpriteBatch sb,
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float majorR,
            float minorR,
            int segments,
            Color baseTint,
            Color flashTint,
            float baseAlpha,
            float lobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float impactHalfSpanDeg,
            float thickness)
        {
            int segs = Math.Max(8, segments);
            float step = MathHelper.TwoPi / segs;
            Vector2 prev = centerDraw + axisMajorDraw * majorR;
            for (int i = 1; i <= segs; i++)
            {
                float a = i * step;
                Vector2 cur = centerDraw + axisMajorDraw * (majorR * MathF.Cos(a)) + axisMinorDraw * (minorR * MathF.Sin(a));
                float aMid = (i - 0.5f) * step;
                Vector2 midRel = axisMajorDraw * (majorR * MathF.Cos(aMid)) + axisMinorDraw * (minorR * MathF.Sin(aMid));
                float bearing = ShieldMath.VectorToAngleDeg(new Vector2(midRel.X, -midRel.Y));
                float lobe = ComputeImpactLobe(bearing, impactAngleDeg, hitBoost, impactHalfSpanDeg);
                Color segTint = lobe > 0.001f ? Color.Lerp(baseTint, flashTint, lobe * 0.65f) : baseTint;
                float segAlpha = Math.Clamp(baseAlpha + lobe * lobeBoost, 0f, 0.96f);
                ShapeExtensions.DrawLine(sb, prev, cur, WithAdditiveAlpha(segTint, segAlpha), thickness);
                prev = cur;
            }
        }

        private void DrawOrientedEllipticalArcStrip(
            SpriteBatch sb,
            Texture2D tex,
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float innerMajor,
            float innerMinor,
            float outerMajor,
            float outerMinor,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            float endpointFeatherFrac,
            Color tint,
            float innerAlpha,
            float outerAlpha,
            float uvScroll,
            float invTile,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 4, MaxMeshQuads);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under CullCounterClockwiseFace)
            float startWorldDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            Vector2 out0 = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, outerMajor, outerMinor, startWorldDeg);
            Vector2 in0 = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, innerMajor, innerMinor, startWorldDeg);
            float fade0 = ComputeArcEndpointFade(0f, endpointFeatherFrac);
            Color inCol0 = WithAdditiveAlpha(tint, innerAlpha * fade0);
            Color outCol0 = WithAdditiveAlpha(tint, outerAlpha * fade0);

            for (int i = 0; i < segs; i++)
            {
                float u1 = (float)(i + 1) / segs;
                float deg1 = startWorldDeg + (i + 1) * stepDeg;
                Vector2 out1 = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, outerMajor, outerMinor, deg1);
                Vector2 in1 = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, innerMajor, innerMinor, deg1);
                float fade1 = ComputeArcEndpointFade(u1, endpointFeatherFrac);
                Color inCol1 = WithAdditiveAlpha(tint, innerAlpha * fade1);
                Color outCol1 = WithAdditiveAlpha(tint, outerAlpha * fade1);

                EmitFadingQuad(i, out0, out1, in0, in1, outCol0, outCol1, inCol0, inCol1, uvScroll, invTile);

                out0 = out1;
                in0 = in1;
                inCol0 = inCol1;
                outCol0 = outCol1;
            }

            sb.Draw(tex, _meshVerts, layerDepth, segs);
        }

        private static void DrawOrientedEllipticalArcCrest(
            SpriteBatch sb,
            Vector2 centerDraw,
            Vector2 axisMajorDraw,
            Vector2 axisMinorDraw,
            float majorR,
            float minorR,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            float endpointFeatherFrac,
            Color tint,
            float peakAlpha,
            float thickness)
        {
            int segs = Math.Max(4, segments);
            float startWorldDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepWorldDeg = arcWidthDeg / segs;

            Vector2 prev = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, majorR, minorR, startWorldDeg);
            for (int i = 1; i <= segs; i++)
            {
                float deg = startWorldDeg + i * stepWorldDeg;
                Vector2 cur = SampleOrientedDrawEllipsePoint(centerDraw, axisMajorDraw, axisMinorDraw, majorR, minorR, deg);
                float uMid = (i - 0.5f) / segs;
                float angFade = ComputeArcEndpointFade(uMid, endpointFeatherFrac);
                if (angFade > 0.002f)
                {
                    ShapeExtensions.DrawLine(sb, prev, cur, WithAdditiveAlpha(tint, peakAlpha * angFade), thickness);
                }
                prev = cur;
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

        private void DrawContourFadingStrip(
            SpriteBatch sb,
            Texture2D tex,
            ReadOnlySpan<Vector2> pts,
            ReadOnlySpan<Vector2> norms,
            ReadOnlySpan<float> bearings,
            float innerNormalOffset,
            float outerNormalOffset,
            float endpointFeatherFrac,
            Color baseTint,
            Color flashTint,
            float innerBaseAlpha,
            float outerBaseAlpha,
            float innerLobeBoost,
            float outerLobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float uvScroll,
            float invTile,
            float layerDepth)
        {
            if (pts.Length < 2 || norms.Length < pts.Length || bearings.Length < pts.Length) { return; }

            int segs = Math.Min(pts.Length - 1, MaxMeshQuads);
            Vector2 out0 = pts[0] + norms[0] * outerNormalOffset;
            Vector2 in0 = pts[0] + norms[0] * innerNormalOffset;
            float fade0 = endpointFeatherFrac > 1e-4f ? ComputeArcEndpointFade(0f, endpointFeatherFrac) : 1f;
            float lobe0 = ComputeImpactLobe(bearings[0], impactAngleDeg, hitBoost);
            Color tint0 = lobe0 > 0.001f ? Color.Lerp(baseTint, flashTint, lobe0 * 0.55f) : baseTint;
            Color inCol0 = WithAdditiveAlpha(tint0, (innerBaseAlpha + lobe0 * innerLobeBoost) * fade0);
            Color outCol0 = WithAdditiveAlpha(tint0, (outerBaseAlpha + lobe0 * outerLobeBoost) * fade0);

            for (int i = 0; i < segs; i++)
            {
                int nextIdx = i + 1;
                Vector2 out1 = pts[nextIdx] + norms[nextIdx] * outerNormalOffset;
                Vector2 in1 = pts[nextIdx] + norms[nextIdx] * innerNormalOffset;
                float fade1 = endpointFeatherFrac > 1e-4f ? ComputeArcEndpointFade((float)nextIdx / segs, endpointFeatherFrac) : 1f;
                float lobe1 = ComputeImpactLobe(bearings[nextIdx], impactAngleDeg, hitBoost);
                Color tint1 = lobe1 > 0.001f ? Color.Lerp(baseTint, flashTint, lobe1 * 0.55f) : baseTint;
                Color inCol1 = WithAdditiveAlpha(tint1, (innerBaseAlpha + lobe1 * innerLobeBoost) * fade1);
                Color outCol1 = WithAdditiveAlpha(tint1, (outerBaseAlpha + lobe1 * outerLobeBoost) * fade1);

                EmitFadingQuad(i, out0, out1, in0, in1, outCol0, outCol1, inCol0, inCol1, uvScroll, invTile);

                out0 = out1;
                in0 = in1;
                inCol0 = inCol1;
                outCol0 = outCol1;
            }

            sb.Draw(tex, _meshVerts, layerDepth, segs);
        }

        private static void DrawContourCrestLine(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> pts,
            ReadOnlySpan<float> bearings,
            float endpointFeatherFrac,
            Color baseTint,
            Color flashTint,
            float baseAlpha,
            float lobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float thickness)
        {
            int segs = pts.Length - 1;
            if (segs <= 0) { return; }

            for (int i = 0; i < segs; i++)
            {
                float angFade = endpointFeatherFrac > 1e-4f
                    ? ComputeArcEndpointFade((i + 0.5f) / segs, endpointFeatherFrac)
                    : 1f;
                if (angFade <= 0.002f) { continue; }

                float midBearing = ShieldMath.NormalizeAngleDeg(
                    bearings[i] + ShieldMath.DeltaAngleDeg(bearings[i + 1], bearings[i]) * 0.5f);
                float lobe = ComputeImpactLobe(midBearing, impactAngleDeg, hitBoost);
                Color segTint = lobe > 0.001f ? Color.Lerp(baseTint, flashTint, lobe * 0.65f) : baseTint;
                float segAlpha = Math.Clamp((baseAlpha + lobe * lobeBoost) * angFade, 0f, 0.96f);
                ShapeExtensions.DrawLine(sb, pts[i], pts[i + 1], WithAdditiveAlpha(segTint, segAlpha), thickness);
            }
        }

        private static void DrawDashedContourOutline(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> pts,
            Color color,
            float thickness)
        {
            int segs = pts.Length - 1;
            for (int i = 0; i < segs; i++)
            {
                if ((i & 1) == 0)
                {
                    ShapeExtensions.DrawLine(sb, pts[i], pts[i + 1], color, thickness);
                }
            }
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
            float layerDepth)
        {
            int segs = spinePts.Length - 1;
            if (segs <= 0 || segs * 2 > MaxMeshQuads) { return; }

            Vector2 flatUv = new Vector2(0.5f, 0.5f);
            // Map U across transverse bow thickness and V along bow length so vertical atmospheric
            // scan-striations in hardlight_field.png run parallel to the barrier spine.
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

                if (useLocalUv)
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

        private void DrawFadingCircularArcStrip(
            SpriteBatch sb,
            Texture2D tex,
            Vector2 centerDraw,
            float innerR,
            float outerR,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            float endpointFeatherFrac,
            Color baseTint,
            Color flashTint,
            float innerBaseAlpha,
            float outerBaseAlpha,
            float innerLobeBoost,
            float outerLobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float uvScroll,
            float invTile,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 4, MaxMeshQuads);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under CullCounterClockwiseFace)
            float startWorldDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepWorldDeg = -arcWidthDeg / segs;

            float deg0 = startWorldDeg;
            float drawRad0 = -deg0 * ShieldMath.DegToRad;
            float c0 = MathF.Cos(drawRad0), s0 = MathF.Sin(drawRad0);
            Vector2 out0 = new Vector2(centerDraw.X + outerR * c0, centerDraw.Y + outerR * s0);
            Vector2 in0 = new Vector2(centerDraw.X + innerR * c0, centerDraw.Y + innerR * s0);
            float fade0 = ComputeArcEndpointFade(0f, endpointFeatherFrac);
            float lobe0 = ComputeImpactLobe(deg0, impactAngleDeg, hitBoost);
            Color tint0 = lobe0 > 0.001f ? Color.Lerp(baseTint, flashTint, lobe0 * 0.55f) : baseTint;
            Color inCol0 = WithAdditiveAlpha(tint0, (innerBaseAlpha + lobe0 * innerLobeBoost) * fade0);
            Color outCol0 = WithAdditiveAlpha(tint0, (outerBaseAlpha + lobe0 * outerLobeBoost) * fade0);

            for (int i = 0; i < segs; i++)
            {
                float u1 = (float)(i + 1) / segs;
                float deg1 = startWorldDeg + (i + 1) * stepWorldDeg;
                float drawRad1 = -deg1 * ShieldMath.DegToRad;
                float c1 = MathF.Cos(drawRad1), s1 = MathF.Sin(drawRad1);

                Vector2 out1 = new Vector2(centerDraw.X + outerR * c1, centerDraw.Y + outerR * s1);
                Vector2 in1 = new Vector2(centerDraw.X + innerR * c1, centerDraw.Y + innerR * s1);
                float fade1 = ComputeArcEndpointFade(u1, endpointFeatherFrac);
                float lobe1 = ComputeImpactLobe(deg1, impactAngleDeg, hitBoost);
                Color tint1 = lobe1 > 0.001f ? Color.Lerp(baseTint, flashTint, lobe1 * 0.55f) : baseTint;
                Color inCol1 = WithAdditiveAlpha(tint1, (innerBaseAlpha + lobe1 * innerLobeBoost) * fade1);
                Color outCol1 = WithAdditiveAlpha(tint1, (outerBaseAlpha + lobe1 * outerLobeBoost) * fade1);

                EmitFadingQuad(i, out0, out1, in0, in1, outCol0, outCol1, inCol0, inCol1, uvScroll, invTile);

                out0 = out1;
                in0 = in1;
                inCol0 = inCol1;
                outCol0 = outCol1;
            }

            sb.Draw(tex, _meshVerts, layerDepth, segs);
        }

        private static void DrawFadingCircularArcCrest(
            SpriteBatch sb,
            Vector2 centerDraw,
            float outerR,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            float endpointFeatherFrac,
            Color baseTint,
            Color flashTint,
            float baseAlpha,
            float lobeBoost,
            float impactAngleDeg,
            float hitBoost,
            float thickness)
        {
            int segs = Math.Max(4, segments);
            float startWorldDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepWorldDeg = arcWidthDeg / segs;

            float startDrawRad = -startWorldDeg * ShieldMath.DegToRad;
            Vector2 prevOuter = centerDraw + new Vector2(MathF.Cos(startDrawRad), MathF.Sin(startDrawRad)) * outerR;
            for (int i = 1; i <= segs; i++)
            {
                float deg = startWorldDeg + i * stepWorldDeg;
                float drawRad = -deg * ShieldMath.DegToRad;
                Vector2 curOuter = centerDraw + new Vector2(MathF.Cos(drawRad), MathF.Sin(drawRad)) * outerR;
                float uMid = (i - 0.5f) / segs;
                float angFade = ComputeArcEndpointFade(uMid, endpointFeatherFrac);
                if (angFade > 0.002f)
                {
                    float midDeg = startWorldDeg + (i - 0.5f) * stepWorldDeg;
                    float lobe = ComputeImpactLobe(midDeg, impactAngleDeg, hitBoost);
                    Color segTint = lobe > 0.001f ? Color.Lerp(baseTint, flashTint, lobe * 0.65f) : baseTint;
                    float segAlpha = Math.Clamp((baseAlpha + lobe * lobeBoost) * angFade, 0f, 0.96f);
                    ShapeExtensions.DrawLine(sb, prevOuter, curOuter, WithAdditiveAlpha(segTint, segAlpha), thickness);
                }
                prevOuter = curOuter;
            }
        }

        private void DrawHexDisc(
            SpriteBatch sb,
            Texture2D hexTex,
            Vector2 centerDraw,
            float radius,
            int segments,
            Color centerColor,
            Color rimColor,
            float uvScroll,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 8, MaxMeshQuads);
            float invTile = 1f / 112f;
            float step = MathHelper.TwoPi / segs;

            Vector2 centerUv = new Vector2(centerDraw.X * invTile + uvScroll, centerDraw.Y * invTile);
            var centerVert = new VertexPositionColorTexture(new Vector3(centerDraw, 0f), centerColor, centerUv);

            for (int i = 0; i < segs; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;
                Vector2 out0 = new Vector2(centerDraw.X + radius * (float)Math.Cos(a0), centerDraw.Y + radius * (float)Math.Sin(a0));
                Vector2 out1 = new Vector2(centerDraw.X + radius * (float)Math.Cos(a1), centerDraw.Y + radius * (float)Math.Sin(a1));

                int q = i * 4;
                _meshVerts[q + 0] = MakeVert(out0, rimColor, out0.X * invTile + uvScroll, out0.Y * invTile);
                _meshVerts[q + 1] = MakeVert(out1, rimColor, out1.X * invTile + uvScroll, out1.Y * invTile);
                _meshVerts[q + 2] = centerVert;
                _meshVerts[q + 3] = centerVert;
            }

            sb.Draw(hexTex, _meshVerts, layerDepth, segs);
        }

        private static VertexPositionColorTexture MakeVert(Vector2 pos, Color color, float u, float v)
        {
            return new VertexPositionColorTexture(new Vector3(pos.X, pos.Y, 0f), color, new Vector2(u, v));
        }

        private static void DrawEllipseOutline(SpriteBatch sb, Vector2 centerDraw, float rx, float ry, int segments, Color color, float thickness)
        {
            float step = MathHelper.TwoPi / segments;
            Vector2 prev = new Vector2(centerDraw.X + rx, centerDraw.Y);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * step;
                Vector2 cur = new Vector2(centerDraw.X + rx * (float)Math.Cos(a), centerDraw.Y + ry * (float)Math.Sin(a));
                ShapeExtensions.DrawLine(sb, prev, cur, color, thickness);
                prev = cur;
            }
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
            float pct = state.NormalizedCharge;
            Color nominal = state.ShieldDef.ShieldColor;
            Color low = state.ShieldDef.LowColor;
            Color critical = state.ShieldDef.CollapseColor;

            Color result;
            alphaMult = 1.0f;

            if (pct < 0.15f)
            {
                result = critical;
                // Unstable critical flicker below 15%
                alphaMult = 0.42f + 0.58f * (0.5f + 0.5f * (float)Math.Sin(now * 26.0));
            }
            else if (pct < 0.40f)
            {
                float t = (pct - 0.15f) / 0.25f;
                result = Color.Lerp(low, nominal, t * 0.65f);
            }
            else
            {
                result = nominal;
            }

            if (state.OverchargeMode)
            {
                result = Color.Lerp(result, new Color(232, 253, 255, 255), 0.30f);
                alphaMult *= 1.18f;
            }

            double hitAge = now - state.LastHitTime;
            hitBoost = hitAge < 0.50 ? (float)Math.Clamp(1.0 - hitAge / 0.50, 0.0, 1.0) : 0f;
            if (hitBoost > 0f)
            {
                result = Color.Lerp(result, new Color(232, 253, 255, 255), hitBoost * 0.55f);
            }

            return result;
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

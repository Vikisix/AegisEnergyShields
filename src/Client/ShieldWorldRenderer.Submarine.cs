using System;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // ---- Submarine 360 (Base & Heavy) & Directional Arc Rendering ----

        private void DrawSubmarineShields(SpriteBatch sb, Camera cam, double now)
        {
            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count == 0) { return; }

            float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            Rectangle worldView = cam.WorldView;

            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.ParentInventory != null) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled || ClientShieldDrawUtils.IsDetachedAttachable(item)) { continue; }

                Submarine? sub = item.Submarine;
                if (sub == null || sub.Removed) { continue; }

                // Turret & exterior retrofit emitters project a turret-anchored local circular shield umbrella
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    SubmarineShieldManager.GetTurretMountLimits(
                        state,
                        out float mountCenterDeg,
                        out float mountSweepDeg,
                        out float effectiveArcDeg,
                        out float localRadiusPx);

                    if (!IsBoundsNearWorldView(item.DrawPosition, localRadiusPx + 80f, localRadiusPx + 80f, worldView))
                    {
                        continue;
                    }

                    DrawSubmarineTurretUmbrella(sb, state, mountCenterDeg, mountSweepDeg, effectiveArcDeg, localRadiusPx, now);
                    continue;
                }

                if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out ShieldMath.SubmarineEnvelope env, useDrawPosition: true))
                {
                    continue;
                }

                // View-frustum cull with generous padding
                if (!IsBoundsNearWorldView(env.Center, env.HalfW + 80f, env.HalfH + 80f, worldView))
                {
                    continue;
                }

                bool isFocusedCore = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                if (isFocusedCore)
                {
                    DrawSubmarineFocusArc(sb, state, in env, now);
                }
                else
                {
                    DrawSubmarine360Shell(sb, state, in env, now);
                }
            }
        }

        private void DrawSubmarine360Shell(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in ShieldMath.SubmarineEnvelope env,
            double now)
        {
            Span<Vector2> pts = stackalloc Vector2[RoundedBoxTotalSegments + 1];
            Span<Vector2> norms = stackalloc Vector2[RoundedBoxTotalSegments + 1];
            Span<float> bearings = stackalloc float[RoundedBoxTotalSegments + 1];
            SampleRoundedBoxPerimeterDraw(in env, pts, norms, bearings);

            // Collapsed / EMP-disrupted reboot flicker preview (faint dashed contour segments)
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float pulse = 0.18f + 0.22f * (0.5f + 0.5f * (float)Math.Sin(now * 16.0));
                    Color failCol = WithAdditiveAlpha(
                        state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor,
                        pulse);
                    DrawDashedContourOutline(sb, pts, failCol, 2.2f);
                }
                return;
            }

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.86f + 0.14f * (0.5f + 0.5f * (float)Math.Sin(now * 1.8));

            // Tighter hull-hugging parallel inner fade band (guarded against corner inversion) + smooth outer ocean feather
            float minHalf = Math.Min(env.HalfW, env.HalfH);
            float maxSafeBand = Math.Max(12f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
            float shellBand = Math.Clamp(minHalf * 0.12f, 22f, Math.Min(56f, maxSafeBand));
            float outerFeather = Math.Clamp(minHalf * 0.06f, 18f, 24f);

            DrawThreeStopContourShell(
                sb, pts, norms, bearings,
                innerNormalOffset: -shellBand,
                outerFeather: outerFeather,
                hexOuterFeatherScale: 0.85f,
                endpointFeatherFrac: 0f,
                tint, flashTint,
                mistBasePeak: Math.Clamp((0.10f * breath + hitBoost * 0.20f) * alphaMult, 0.02f, 0.65f),
                mistLobeBoost: 0.26f * alphaMult,
                hexBasePeak: Math.Clamp((0.14f * breath + hitBoost * 0.24f) * alphaMult, 0.03f, 0.78f),
                hexLobeBoost: 0.32f * alphaMult,
                crestBaseAlpha: Math.Clamp((0.24f * breath + hitBoost * 0.38f) * alphaMult, 0.06f, 0.92f),
                crestLobeBoost: 0.34f * alphaMult,
                impactAngleDeg: state.LastImpactAngleDeg,
                hitBoost: hitBoost,
                uvScroll: (float)(now * 0.045),
                invTile: 1f / 160f,
                mistInnerDepth: 0.064f,
                mistOuterDepth: 0.062f,
                hexInnerDepth: 0.058f,
                hexOuterDepth: 0.056f,
                crestThickness: 1.8f);
        }

        private void DrawSubmarineFocusArc(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in ShieldMath.SubmarineEnvelope env,
            double now)
        {
            float effectiveArcDeg = Math.Clamp(
                ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true),
                15f,
                359f);

            float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
            const int arcSegments = 32;
            Span<Vector2> pts = stackalloc Vector2[arcSegments + 1];
            Span<Vector2> norms = stackalloc Vector2[arcSegments + 1];
            Span<float> bearings = stackalloc float[arcSegments + 1];

            // Sweep world bearing DECREASING so draw-space (+Y down) traversal is CW (front-facing under CullCounterClockwiseFace)
            float startWorldDeg = facingDeg + effectiveArcDeg * 0.5f;
            float stepDeg = -effectiveArcDeg / arcSegments;
            for (int i = 0; i <= arcSegments; i++)
            {
                float deg = startWorldDeg + i * stepDeg;
                ShieldMath.SampleRoundedBoxAtBearing(in env, deg, out Vector2 worldPt, out Vector2 worldNorm);
                pts[i] = WorldToDraw(worldPt);
                norms[i] = new Vector2(worldNorm.X, -worldNorm.Y);
                bearings[i] = deg;
            }

            // Focused 360° cores trace the EXACT hull-conformal rounded-box shell minus the unused 330°.
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float blink = 0.18f + 0.24f * (0.5f + 0.5f * (float)Math.Sin(now * 18.0));
                    Color failCol = WithAdditiveAlpha(
                        state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor,
                        blink);
                    DrawDashedContourOutline(sb, pts, failCol, 2.4f);
                }
                return;
            }

            float minHalf = Math.Min(env.HalfW, env.HalfH);
            float maxSafeBand = Math.Max(14f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
            float bandWidth = Math.Clamp(minHalf * 0.14f, 26f, Math.Min(56f, maxSafeBand));

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.0));

            DrawThreeStopContourShell(
                sb, pts, norms, bearings,
                innerNormalOffset: -bandWidth,
                outerFeather: 22f,
                hexOuterFeatherScale: 0.82f,
                endpointFeatherFrac: 0.16f,
                tint, flashTint,
                mistBasePeak: Math.Clamp((0.20f * breath + hitBoost * 0.20f) * alphaMult, 0.04f, 0.72f),
                mistLobeBoost: 0.26f * alphaMult,
                hexBasePeak: Math.Clamp((0.28f * breath + hitBoost * 0.24f) * alphaMult, 0.05f, 0.84f),
                hexLobeBoost: 0.32f * alphaMult,
                crestBaseAlpha: Math.Clamp((0.48f * breath + hitBoost * 0.32f) * alphaMult, 0.12f, 0.95f),
                crestLobeBoost: 0.30f * alphaMult,
                impactAngleDeg: state.LastImpactAngleDeg,
                hitBoost: hitBoost,
                uvScroll: (float)(now * 0.08),
                invTile: 1f / 150f,
                mistInnerDepth: 0.062f,
                mistOuterDepth: 0.060f,
                hexInnerDepth: 0.056f,
                hexOuterDepth: 0.054f,
                crestThickness: 2.6f);
        }

        private void DrawSubmarineTurretUmbrella(
            SpriteBatch sb,
            ShieldRuntimeState state,
            float mountCenterDeg,
            float mountSweepDeg,
            float effectiveArcDeg,
            float localRadiusPx,
            double now)
        {
            Item? item = state.Item;
            if (item == null || item.Removed) { return; }

            Vector2 turretDraw = WorldToDraw(item.DrawPosition);
            float visualFacingDeg = ResolveVisualTurretFacingDeg(state, mountCenterDeg, mountSweepDeg, effectiveArcDeg);
            float arcDeg = Math.Clamp(effectiveArcDeg, 15f, 359f);
            bool isLarge = state.ShieldDef.MaxHp >= 1500f;

            // Collapsed / EMP-disrupted reboot preview anchored on the turret
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float blink = 0.18f + 0.24f * (0.5f + 0.5f * (float)Math.Sin(now * 18.0));
                    Color failCol = WithAdditiveAlpha(
                        state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor,
                        blink);
                    DrawDashedCircularArcOutline(sb, turretDraw, localRadiusPx, visualFacingDeg, arcDeg, 28, failCol, 2.4f);
                }
                return;
            }

            float bandWidth = isLarge ? 48f : 34f;
            float outerFeather = isLarge ? 24f : 18f;
            float innerR = Math.Max(24f, localRadiusPx - bandWidth);

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.0));
            float crestBaseAlpha = Math.Clamp((0.36f * breath + hitBoost * 0.34f) * alphaMult, 0.10f, 0.94f);

            DrawThreeStopCircularArc(
                sb, turretDraw, innerR, localRadiusPx,
                outerFeather: outerFeather,
                hexOuterFeatherScale: 0.82f,
                facingDegWorld: visualFacingDeg,
                arcWidthDeg: arcDeg,
                segments: 32,
                endpointFeatherFrac: 0.18f,
                tint, flashTint,
                mistBasePeak: Math.Clamp((0.12f * breath + hitBoost * 0.20f) * alphaMult, 0.03f, 0.70f),
                mistLobeBoost: 0.26f * alphaMult,
                hexBasePeak: Math.Clamp((0.18f * breath + hitBoost * 0.24f) * alphaMult, 0.04f, 0.82f),
                hexLobeBoost: 0.32f * alphaMult,
                crestBaseAlpha: crestBaseAlpha,
                crestLobeBoost: 0.32f * alphaMult,
                impactAngleDeg: state.LastImpactAngleDeg,
                hitBoost: hitBoost,
                uvScroll: (float)(now * 0.075),
                invTile: 1f / 150f,
                mistInnerDepth: 0.062f,
                mistOuterDepth: 0.060f,
                hexInnerDepth: 0.056f,
                hexOuterDepth: 0.054f,
                crestThickness: isLarge ? 2.4f : 2.0f);

            // 4. Subtle additive projection filaments & emitter glints:
            //    - Rotating Bastion hardpoint turrets project from a single focal barrel muzzle.
            //    - Fixed bolted hull retrofit pods project from twin shoulder flanges along the blister plate.
            bool isTurretHardpoint = TryGetTurretBarrelSprite(item, out _, out _, out bool isLargeBarrel);
            float facingDrawRad = -visualFacingDeg * ShieldMath.DegToRad;
            Vector2 facingDirDraw = new Vector2(MathF.Cos(facingDrawRad), MathF.Sin(facingDrawRad));
            float filamentTargetR = innerR + bandWidth * 0.35f;

            if (isTurretHardpoint && state.ShieldDef.SupportsSteering)
            {
                float barrelLen = (isLargeBarrel ? 384f * 0.58f : 256f * 0.54f) * item.Scale;
                Vector2 muzzleDraw = turretDraw + facingDirDraw * barrelLen;

                if (filamentTargetR > barrelLen + 20f)
                {
                    float centerBeamAlpha = Math.Clamp((0.12f * breath + hitBoost * 0.22f) * alphaMult, 0.03f, 0.42f);
                    float sideBeamAlpha = Math.Clamp((0.08f * breath + hitBoost * 0.16f) * alphaMult, 0.02f, 0.32f);
                    float sideOffsetDeg = arcDeg * 0.28f;

                    Vector2 centerEnd = turretDraw + facingDirDraw * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, muzzleDraw, centerEnd, WithAdditiveAlpha(tint, centerBeamAlpha), 1.5f);

                    float leftRad = -(visualFacingDeg + sideOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 leftEnd = turretDraw + new Vector2(MathF.Cos(leftRad), MathF.Sin(leftRad)) * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, muzzleDraw, leftEnd, WithAdditiveAlpha(tint, sideBeamAlpha), 1.1f);

                    float rightRad = -(visualFacingDeg - sideOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 rightEnd = turretDraw + new Vector2(MathF.Cos(rightRad), MathF.Sin(rightRad)) * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, muzzleDraw, rightEnd, WithAdditiveAlpha(tint, sideBeamAlpha), 1.1f);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float flareScale = (isLarge ? 0.36f : 0.28f) + 0.06f * (float)Math.Sin(now * 4.5);
                    sb.Draw(
                        atlasTex,
                        muzzleDraw,
                        RectGlowFlare,
                        WithAdditiveAlpha(tint, Math.Clamp(crestBaseAlpha * 0.58f, 0.08f, 0.60f)),
                        0f,
                        AtlasFxOrigin,
                        flareScale,
                        SpriteEffects.None,
                        0.04f);
                }
            }
            else
            {
                // Fixed hull-welded retrofit blister pod: twin emitter flanges at ±42 px (Small) / ±54 px (Large) @ 0.5x scale
                float flangeHalfSpanPx = (isLarge ? 108f : 84f) * item.Scale;
                float flangeOutwardPx = (isLarge ? 26f : 24f) * item.Scale;
                Vector2 tangentDraw = new Vector2(-facingDirDraw.Y, facingDirDraw.X);
                Vector2 flangeCenter = turretDraw + facingDirDraw * flangeOutwardPx;
                Vector2 flangeLeft = flangeCenter - tangentDraw * flangeHalfSpanPx;
                Vector2 flangeRight = flangeCenter + tangentDraw * flangeHalfSpanPx;

                if (filamentTargetR > flangeOutwardPx + 24f)
                {
                    float outerBeamAlpha = Math.Clamp((0.11f * breath + hitBoost * 0.20f) * alphaMult, 0.03f, 0.38f);
                    float innerBeamAlpha = Math.Clamp((0.07f * breath + hitBoost * 0.14f) * alphaMult, 0.02f, 0.28f);
                    float outerOffsetDeg = arcDeg * 0.35f;
                    float innerOffsetDeg = arcDeg * 0.12f;

                    float leftOuterRad = -(visualFacingDeg + outerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 leftOuterEnd = turretDraw + new Vector2(MathF.Cos(leftOuterRad), MathF.Sin(leftOuterRad)) * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, flangeLeft, leftOuterEnd, WithAdditiveAlpha(tint, outerBeamAlpha), 1.3f);

                    float leftInnerRad = -(visualFacingDeg + innerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 leftInnerEnd = turretDraw + new Vector2(MathF.Cos(leftInnerRad), MathF.Sin(leftInnerRad)) * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, flangeLeft, leftInnerEnd, WithAdditiveAlpha(tint, innerBeamAlpha), 1.0f);

                    float rightOuterRad = -(visualFacingDeg - outerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 rightOuterEnd = turretDraw + new Vector2(MathF.Cos(rightOuterRad), MathF.Sin(rightOuterRad)) * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, flangeRight, rightOuterEnd, WithAdditiveAlpha(tint, outerBeamAlpha), 1.3f);

                    float rightInnerRad = -(visualFacingDeg - innerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 rightInnerEnd = turretDraw + new Vector2(MathF.Cos(rightInnerRad), MathF.Sin(rightInnerRad)) * filamentTargetR;
                    ShapeExtensions.DrawLine(sb, flangeRight, rightInnerEnd, WithAdditiveAlpha(tint, innerBeamAlpha), 1.0f);
                }

                // Subtle hardlight bridge bar tying the two fixed hull emitter flanges together
                ShapeExtensions.DrawLine(sb, flangeLeft, flangeRight, WithAdditiveAlpha(tint, Math.Clamp(crestBaseAlpha * 0.30f, 0.05f, 0.36f)), 1.4f);

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float flangeFlareScale = (isLarge ? 0.24f : 0.20f) + 0.04f * (float)Math.Sin(now * 4.5);
                    Color flangeCol = WithAdditiveAlpha(tint, Math.Clamp(crestBaseAlpha * 0.52f, 0.08f, 0.54f));
                    sb.Draw(atlasTex, flangeLeft, RectGlowFlare, flangeCol, 0f, AtlasFxOrigin, flangeFlareScale, SpriteEffects.None, 0.04f);
                    sb.Draw(atlasTex, flangeRight, RectGlowFlare, flangeCol, 0f, AtlasFxOrigin, flangeFlareScale, SpriteEffects.None, 0.04f);
                }
            }
        }

        // ---- World-Space Periscope Gunner Traversal Stop Fan ----

        private void DrawPeriscopeTurretStops(SpriteBatch sb, Camera cam)
        {
            Character? localChar = Character.Controlled;
            if (localChar == null || localChar.Removed || localChar.IsDead) { return; }
            if (localChar.ViewTarget is not Item viewItem || viewItem.Removed || viewItem.ParentInventory != null) { return; }
            if (!ShieldDefinitions.TryGet(viewItem, out ShieldDefinition? vtDef) || vtDef == null) { return; }
            if (vtDef.Category != ShieldCategory.SubmarineDirectional || !vtDef.SupportsSteering) { return; }

            ShieldRuntimeState? state = ShieldStateStore.TryGet(viewItem, out var st) ? st : null;

            float mountCenterDeg;
            float mountSweepDeg;
            float effectiveArcDeg;
            float localRadiusPx;
            float visualFacingDeg;

            if (state != null)
            {
                SubmarineShieldManager.GetTurretMountLimits(
                    state,
                    out mountCenterDeg,
                    out mountSweepDeg,
                    out effectiveArcDeg,
                    out localRadiusPx);
                visualFacingDeg = ResolveVisualTurretFacingDeg(state, mountCenterDeg, mountSweepDeg, effectiveArcDeg);
            }
            else
            {
                mountCenterDeg = ShieldMath.NormalizeAngleDeg((viewItem.FlippedY ? 270f : 90f) - viewItem.Rotation);
                mountSweepDeg = Math.Clamp(vtDef.DefaultSweepDegrees, 10f, 360f);
                effectiveArcDeg = ShieldMath.ComputeEffectiveTurretArc(vtDef.ArcWidthDegrees, mountSweepDeg);
                localRadiusPx = vtDef.RadiusPx > 1f ? vtDef.RadiusPx : 360f;
                visualFacingDeg = mountCenterDeg;
            }

            if (!IsBoundsNearWorldView(viewItem.DrawPosition, localRadiusPx + 80f, localRadiusPx + 80f, cam.WorldView))
            {
                return;
            }

            Vector2 turretDraw = WorldToDraw(viewItem.DrawPosition);
            bool isTurretHardpoint = TryGetTurretBarrelSprite(viewItem, out _, out _, out bool isLargeBarrel);
            bool isLarge = vtDef.MaxHp >= 1500f;

            // Detect whether cursor or barrel is pressing against a physical hull traversal stop
            bool cursorClamped = false;
            float cursorDeltaFromCenter = 0f;
            Vector2 cursorWorld = localChar.CursorWorldPosition;
            if (float.IsFinite(cursorWorld.X) && float.IsFinite(cursorWorld.Y))
            {
                Vector2 toCursor = cursorWorld - viewItem.DrawPosition;
                if (toCursor.LengthSquared() > 16f)
                {
                    float cursorDeg = ShieldMath.VectorToAngleDeg(toCursor);
                    ShieldMath.ClampTurretBearing(cursorDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out cursorClamped);
                    cursorDeltaFromCenter = ShieldMath.DeltaAngleDeg(cursorDeg, mountCenterDeg);
                }
            }

            float halfTravel = Math.Max(0f, (mountSweepDeg - effectiveArcDeg) * 0.5f);
            float barrelDeltaFromCenter = ShieldMath.DeltaAngleDeg(visualFacingDeg, mountCenterDeg);
            bool barrelAtStop = mountSweepDeg < 359f && halfTravel > 1f && Math.Abs(barrelDeltaFromCenter) >= halfTravel - 0.8f;
            bool atStop = cursorClamped || barrelAtStop;
            float stopSideSign = cursorClamped ? cursorDeltaFromCenter : barrelDeltaFromCenter;

            Color guideCyan = vtDef.ShieldColor;
            Color stopAmber = new Color(255, 168, 72, 255);

            // 1. Faint dashed circular arc across the turret's legal sweep corridor [mountCenter - sweep/2 .. mountCenter + sweep/2]
            int sweepSegs = Math.Clamp((int)MathF.Round(mountSweepDeg / 4.5f), 16, 72);
            DrawDashedCircularArcOutline(
                sb,
                turretDraw,
                localRadiusPx,
                mountCenterDeg,
                mountSweepDeg,
                sweepSegs,
                WithAdditiveAlpha(guideCyan, 0.20f),
                1.6f);

            // While the shield is OFF / inactive, draw a subtle inner preview arc showing projected umbrella span
            if (state == null || !state.IsEnabled || !state.IsOperational)
            {
                float previewR = Math.Max(28f, localRadiusPx - 10f);
                int previewSegs = Math.Clamp((int)MathF.Round(effectiveArcDeg / 4.5f), 12, 36);
                DrawDashedCircularArcOutline(
                    sb,
                    turretDraw,
                    previewR,
                    visualFacingDeg,
                    effectiveArcDeg,
                    previewSegs,
                    WithAdditiveAlpha(guideCyan, 0.16f),
                    1.5f);
            }

            // 2. Two crisp radial stop spokes + outward stop brackets at minSweep and maxSweep
            if (mountSweepDeg < 359f)
            {
                float minStopDeg = mountCenterDeg - mountSweepDeg * 0.5f;
                float maxStopDeg = mountCenterDeg + mountSweepDeg * 0.5f;
                float spokeStartR = Math.Min(localRadiusPx * 0.24f, isLarge ? 115f : 82f);

                bool minStopHit = atStop && stopSideSign < 0f;
                bool maxStopHit = atStop && stopSideSign > 0f;

                DrawPeriscopeStopBoundary(sb, turretDraw, minStopDeg, spokeStartR, localRadiusPx, inwardTangentSign: +1f, minStopHit ? stopAmber : guideCyan, minStopHit);
                DrawPeriscopeStopBoundary(sb, turretDraw, maxStopDeg, spokeStartR, localRadiusPx, inwardTangentSign: -1f, maxStopHit ? stopAmber : guideCyan, maxStopHit);
            }

            // 3. Subtle dashed aim sightline along the live slewed barrel direction (tints amber at physical stop)
            float barrelLen = isTurretHardpoint
                ? (isLargeBarrel ? 384f * 0.58f : 256f * 0.54f) * viewItem.Scale
                : (isLarge ? 22f : 18f);
            float facingDrawRad = -visualFacingDeg * ShieldMath.DegToRad;
            Vector2 facingDirDraw = new Vector2(MathF.Cos(facingDrawRad), MathF.Sin(facingDrawRad));
            Vector2 sightStart = turretDraw + facingDirDraw * barrelLen;
            Vector2 sightEnd = turretDraw + facingDirDraw * (localRadiusPx + 24f);
            Color sightCol = atStop ? stopAmber : guideCyan;

            DrawWorldDashedLine(
                sb,
                sightStart,
                sightEnd,
                dashLen: 14f,
                gapLen: 12f,
                WithAdditiveAlpha(sightCol, atStop ? 0.34f : 0.22f),
                1.4f);

            // Crisp bearing center tick right on the umbrella perimeter
            Vector2 rimPt = turretDraw + facingDirDraw * localRadiusPx;
            Vector2 tangentDraw = new Vector2(-facingDirDraw.Y, facingDirDraw.X);
            ShapeExtensions.DrawLine(
                sb,
                rimPt - tangentDraw * 8f,
                rimPt + tangentDraw * 8f,
                WithAdditiveAlpha(sightCol, atStop ? 0.50f : 0.34f),
                1.8f);
        }

        // ---- World-Space EVA Exterior Retrofit Flush-Snap & Shield Arc Preview ----

        private static bool IsLocalPlayerAimingExteriorRetrofit()
        {
            return TryGetLocalAimedExteriorRetrofit(out _, out _, out _);
        }

        internal static bool TryGetLocalHeldExteriorRetrofit(
            bool requireAiming,
            out Character? controlled,
            out Item? retrofitItem,
            out Holdable? holdable)
        {
            controlled = null;
            retrofitItem = null;
            holdable = null;

            if (Screen.Selected == GameMain.SubEditorScreen) { return false; }

            Character? localChar = Character.Controlled;
            if (localChar == null || localChar.Removed || localChar.IsDead) { return false; }
            if (requireAiming && !localChar.IsKeyDown(InputType.Aim)) { return false; }

            var inv = localChar.Inventory;
            if (inv == null) { return false; }

            Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
            if (IsUnattachedExteriorRetrofit(right, out Holdable? rightHoldable))
            {
                controlled = localChar;
                retrofitItem = right;
                holdable = rightHoldable;
                return true;
            }

            Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
            if (!ReferenceEquals(left, right) && IsUnattachedExteriorRetrofit(left, out Holdable? leftHoldable))
            {
                controlled = localChar;
                retrofitItem = left;
                holdable = leftHoldable;
                return true;
            }

            return false;
        }

        private static bool TryGetLocalAimedExteriorRetrofit(
            out Character? controlled,
            out Item? retrofitItem,
            out Holdable? holdable)
        {
            return TryGetLocalHeldExteriorRetrofit(requireAiming: true, out controlled, out retrofitItem, out holdable);
        }

        private static bool IsUnattachedExteriorRetrofit(Item? item, out Holdable? holdable)
        {
            holdable = null;
            if (item == null || item.Removed) { return false; }
            if (!item.HasTag(ExteriorMountPatches.ExteriorMountableTag)) { return false; }
            var h = item.GetComponent<Holdable>();
            if (h == null || !h.Attachable || h.Attached) { return false; }
            holdable = h;
            return true;
        }

        private void DrawExteriorRetrofitPlacementPreview(SpriteBatch sb, Camera cam, double now)
        {
            if (!TryGetLocalAimedExteriorRetrofit(out Character? controlled, out Item? item, out Holdable? holdable) ||
                controlled == null || item == null || holdable == null)
            {
                return;
            }

            Vector2 attachWorldPos = holdable.GetAttachPosition(controlled, useWorldCoordinates: true);
            if (attachWorldPos == Vector2.Zero || !float.IsFinite(attachWorldPos.X) || !float.IsFinite(attachWorldPos.Y))
            {
                attachWorldPos = controlled.CursorWorldPosition;
            }

            ExteriorMountPatches.ExteriorMountPlacement placement =
                ExteriorMountPatches.EvaluateExteriorMountPlacement(item, controlled, attachWorldPos);

            float arcWidthDeg = 110f;
            float radiusPx = 300f;
            if (ShieldDefinitions.TryGet(item, out ShieldDefinition? def) && def != null)
            {
                if (def.ArcWidthDegrees > 1f) { arcWidthDeg = Math.Clamp(def.ArcWidthDegrees, 10f, 360f); }
                if (def.RadiusPx > 1f) { radiusPx = def.RadiusPx; }
            }

            float pulse = 0.80f + 0.20f * MathF.Sin((float)(now * 5.0));

            if (placement.IsReady)
            {
                if (!IsBoundsNearWorldView(placement.SnapWorldPos, radiusPx + 100f, radiusPx + 100f, cam.WorldView))
                {
                    return;
                }

                Color emerald = new Color(78, 240, 174, 255);
                Vector2 snapDraw = WorldToDraw(placement.SnapWorldPos);

                // Orthonormal draw-space basis (+X right, +Y down) aligned to the outer wall normal / WallRotDeg
                Vector2 normalWorld = placement.OutwardNormal.LengthSquared() > 1e-4f
                    ? Vector2.Normalize(placement.OutwardNormal)
                    : ShieldMath.AngleDegToVector(placement.FacingDeg);
                Vector2 normalDraw = new Vector2(normalWorld.X, -normalWorld.Y);
                Vector2 tangentDraw = new Vector2(-normalDraw.Y, normalDraw.X);

                float podHalfW = item.Rect.Width > 8 ? item.Rect.Width * 0.5f : (radiusPx > 350f ? 80f : 64f);
                float podHalfH = ExteriorMountPatches.GetPodHalfHeightPx(item);

                // 1. Flush wall-rotated pod footprint outline at placement.SnapWorldPos
                Vector2 c0 = snapDraw - tangentDraw * podHalfW - normalDraw * podHalfH; // inner-left
                Vector2 c1 = snapDraw + tangentDraw * podHalfW - normalDraw * podHalfH; // inner-right
                Vector2 c2 = snapDraw + tangentDraw * podHalfW + normalDraw * podHalfH; // outer-right
                Vector2 c3 = snapDraw - tangentDraw * podHalfW + normalDraw * podHalfH; // outer-left

                Color outlineCol = WithAdditiveAlpha(emerald, 0.78f * pulse);
                ShapeExtensions.DrawLine(sb, c0, c1, outlineCol, 2.2f);
                ShapeExtensions.DrawLine(sb, c1, c2, outlineCol, 2.2f);
                ShapeExtensions.DrawLine(sb, c2, c3, outlineCol, 2.2f);
                ShapeExtensions.DrawLine(sb, c3, c0, outlineCol, 2.2f);

                // Center anchor crosshair + outward normal arrow tick
                Color reticleCol = WithAdditiveAlpha(emerald, 0.88f * pulse);
                ShapeExtensions.DrawLine(sb, snapDraw - tangentDraw * 9f, snapDraw + tangentDraw * 9f, reticleCol, 1.8f);
                ShapeExtensions.DrawLine(sb, snapDraw - normalDraw * 9f, snapDraw + normalDraw * 14f, reticleCol, 1.8f);

                // 2. Leader tick & flush clamp bar on the exact solid outer hull body face
                float centerOffsetPx = ExteriorMountPatches.ComputeMountCenterOffsetPx(podHalfH);
                Vector2 hullFaceDraw = placement.HullFaceWorldPos != Vector2.Zero
                    ? WorldToDraw(placement.HullFaceWorldPos)
                    : (snapDraw - normalDraw * centerOffsetPx);
                Color clampCol = WithAdditiveAlpha(emerald, 0.68f * pulse);
                ShapeExtensions.DrawLine(
                    sb,
                    hullFaceDraw - tangentDraw * (podHalfW * 0.90f),
                    hullFaceDraw + tangentDraw * (podHalfW * 0.90f),
                    clampCol,
                    2.6f);
                ShapeExtensions.DrawLine(sb, snapDraw, hullFaceDraw, reticleCol, 2.0f);
                float strutOffset = podHalfW * 0.58f;
                Vector2 innerMid = snapDraw - normalDraw * Math.Min(podHalfH, centerOffsetPx * 0.65f);
                ShapeExtensions.DrawLine(sb, innerMid - tangentDraw * strutOffset, hullFaceDraw - tangentDraw * strutOffset, clampCol, 1.6f);
                ShapeExtensions.DrawLine(sb, innerMid + tangentDraw * strutOffset, hullFaceDraw + tangentDraw * strutOffset, clampCol, 1.6f);

                // Subtle dashed snap tether from cursor aim point when snapped from a distance
                Vector2 cursorDraw = WorldToDraw(attachWorldPos);
                if (Vector2.DistanceSquared(cursorDraw, snapDraw) > 400f)
                {
                    DrawWorldDashedLine(sb, cursorDraw, snapDraw, dashLen: 8f, gapLen: 8f, WithAdditiveAlpha(emerald, 0.34f), 1.3f);
                }

                // 3. Translucent dashed 110°/120° outward shield coverage arc preview (300 / 440 px)
                int arcSegs = Math.Clamp((int)MathF.Round(arcWidthDeg / 3.8f), 18, 48);
                DrawDashedCircularArcOutline(
                    sb,
                    snapDraw,
                    radiusPx,
                    placement.FacingDeg,
                    arcWidthDeg,
                    arcSegs,
                    WithAdditiveAlpha(emerald, 0.52f * pulse),
                    2.2f);
                DrawDashedCircularArcOutline(
                    sb,
                    snapDraw,
                    Math.Max(24f, radiusPx - 10f),
                    placement.FacingDeg,
                    arcWidthDeg,
                    arcSegs,
                    WithAdditiveAlpha(emerald, 0.22f * pulse),
                    1.4f);

                // Radial sector boundary spokes + outward center bearing tick
                float startR = Math.Max(podHalfH + 6f, 28f);
                float halfArc = arcWidthDeg * 0.5f;
                DrawPreviewArcSpoke(sb, snapDraw, placement.FacingDeg - halfArc, startR, radiusPx, emerald, pulse);
                DrawPreviewArcSpoke(sb, snapDraw, placement.FacingDeg + halfArc, startR, radiusPx, emerald, pulse);

                Vector2 rimCenter = snapDraw + normalDraw * radiusPx;
                ShapeExtensions.DrawLine(sb, rimCenter - tangentDraw * 9f, rimCenter + tangentDraw * 9f, WithAdditiveAlpha(emerald, 0.65f * pulse), 2.0f);
                ShapeExtensions.DrawLine(sb, rimCenter, rimCenter + normalDraw * 12f, WithAdditiveAlpha(emerald, 0.65f * pulse), 2.0f);
            }
            else
            {
                if (!IsBoundsNearWorldView(attachWorldPos, 80f, 80f, cam.WorldView))
                {
                    return;
                }

                // Blocked placement indicator (crimson for hostile hull, amber for inside-hull / out-of-range)
                Color blockedCol = placement.Reason == ExteriorMountPatches.ExteriorMountBlockReason.HostileTeam
                    ? new Color(255, 76, 86, 255)
                    : new Color(255, 168, 72, 255);
                Vector2 pt = WorldToDraw(attachWorldPos);

                const float arm = 14f;
                Color xCol = WithAdditiveAlpha(blockedCol, 0.72f * pulse);
                ShapeExtensions.DrawLine(sb, pt + new Vector2(-arm, -arm), pt + new Vector2(arm, arm), xCol, 2.4f);
                ShapeExtensions.DrawLine(sb, pt + new Vector2(-arm, arm), pt + new Vector2(arm, -arm), xCol, 2.4f);

                const float ringR = 22f;
                Color ringCol = WithAdditiveAlpha(blockedCol, 0.42f * pulse);
                Vector2 d0 = pt + new Vector2(0f, -ringR);
                Vector2 d1 = pt + new Vector2(ringR, 0f);
                Vector2 d2 = pt + new Vector2(0f, ringR);
                Vector2 d3 = pt + new Vector2(-ringR, 0f);
                ShapeExtensions.DrawLine(sb, d0, d1, ringCol, 1.5f);
                ShapeExtensions.DrawLine(sb, d1, d2, ringCol, 1.5f);
                ShapeExtensions.DrawLine(sb, d2, d3, ringCol, 1.5f);
                ShapeExtensions.DrawLine(sb, d3, d0, ringCol, 1.5f);
            }
        }

        private static void DrawPreviewArcSpoke(
            SpriteBatch sb,
            Vector2 originDraw,
            float worldAngleDeg,
            float startR,
            float endR,
            Color tint,
            float pulse)
        {
            float drawRad = -worldAngleDeg * ShieldMath.DegToRad;
            Vector2 dirDraw = new Vector2(MathF.Cos(drawRad), MathF.Sin(drawRad));
            DrawWorldDashedLine(
                sb,
                originDraw + dirDraw * startR,
                originDraw + dirDraw * endR,
                dashLen: 14f,
                gapLen: 12f,
                WithAdditiveAlpha(tint, 0.34f * pulse),
                1.5f);
            ShapeExtensions.DrawLine(
                sb,
                originDraw + dirDraw * Math.Max(startR, endR - 10f),
                originDraw + dirDraw * (endR + 10f),
                WithAdditiveAlpha(tint, 0.62f * pulse),
                2.0f);
        }

        private static void DrawPeriscopeStopBoundary(
            SpriteBatch sb,
            Vector2 turretDraw,
            float stopDegWorld,
            float spokeStartR,
            float radiusPx,
            float inwardTangentSign,
            Color tint,
            bool highlighted)
        {
            float drawRad = -stopDegWorld * ShieldMath.DegToRad;
            Vector2 dirDraw = new Vector2(MathF.Cos(drawRad), MathF.Sin(drawRad));
            // CCW (+world angle) tangent in draw space (+Y down) is (sin, -cos)
            Vector2 ccwTangentDraw = new Vector2(MathF.Sin(drawRad), -MathF.Cos(drawRad));

            Vector2 spokeStart = turretDraw + dirDraw * spokeStartR;
            Vector2 rimPt = turretDraw + dirDraw * radiusPx;
            DrawWorldDashedLine(
                sb,
                spokeStart,
                rimPt,
                dashLen: 16f,
                gapLen: 12f,
                WithAdditiveAlpha(tint, highlighted ? 0.42f : 0.26f),
                highlighted ? 1.8f : 1.5f);

            // Solid perimeter stop tick + inward corner cap
            Vector2 tickInner = turretDraw + dirDraw * Math.Max(spokeStartR, radiusPx - 14f);
            Vector2 tickOuter = turretDraw + dirDraw * (radiusPx + 18f);
            Color tickCol = WithAdditiveAlpha(tint, highlighted ? 0.62f : 0.38f);
            ShapeExtensions.DrawLine(sb, tickInner, tickOuter, tickCol, highlighted ? 2.4f : 2.0f);
            ShapeExtensions.DrawLine(sb, rimPt, rimPt + ccwTangentDraw * (11f * inwardTangentSign), tickCol, highlighted ? 2.0f : 1.6f);
        }

        // ---- Hardlight Breach-Seal Lattice Over Open Gaps ----

        private void DrawBreachSeals(SpriteBatch sb, Camera cam, double now)
        {
            var seals = ShieldStateStore.ActiveBreachSeals;
            if (seals.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            float pulse = 0.72f + 0.28f * (0.5f + 0.5f * (float)Math.Sin(now * 6.5));
            _projectingSealIds.Clear();

            // Single source of truth: render lattices strictly for gaps actively assigned in SubmarineShieldManager.SealedGaps
            var sealedGaps = SubmarineShieldManager.Instance?.SealedGaps;
            if (sealedGaps != null && sealedGaps.Count > 0)
            {
                foreach (var kvp in sealedGaps)
                {
                    Gap? gap = kvp.Key;
                    ShieldRuntimeState? seal = kvp.Value;
                    Item? item = seal?.Item;
                    if (gap == null || gap.Removed || gap.Submarine == null || gap.Submarine.Removed || gap.Open <= 0.05f)
                    {
                        continue;
                    }
                    if (seal == null || item == null || item.Removed || item.ParentInventory != null) { continue; }
                    if (!seal.IsOperational || !ReferenceEquals(item.Submarine, gap.Submarine) || ClientShieldDrawUtils.IsDetachedAttachable(item))
                    {
                        continue;
                    }

                    _projectingSealIds.Add(item.ID);

                    Vector2 gapWorld = gap.DrawPosition;
                    if (!IsBoundsNearWorldView(gapWorld, Math.Max(32f, gap.Rect.Width), Math.Max(32f, gap.Rect.Height), worldView))
                    {
                        continue;
                    }

                    Color tint = GetShieldDisplayColor(seal, now, out float alphaMult, out float hitBoost);
                    float alpha = Math.Clamp((0.68f + hitBoost * 0.25f) * pulse * alphaMult, 0.2f, 1.0f);
                    Vector2 emitterDraw = WorldToDraw(item.DrawPosition);

                    DrawBreachLattice(sb, emitterDraw, gap, tint, alpha);
                }
            }

            // Draw Traffic-Light bezel status halo on mounted ON/Fault Breach-Seal units
            int defaultMaxCap = ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches;
            for (int i = 0; i < seals.Count; i++)
            {
                var state = seals[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed) { continue; }

                bool isMounted = item.ParentInventory == null && item.Submarine != null && !ClientShieldDrawUtils.IsDetachedAttachable(item);
                if (!isMounted) { continue; }

                int maxCap = state.ShieldDef.MaxSealedBreaches > 0 ? state.ShieldDef.MaxSealedBreaches : defaultMaxCap;
                int effectiveSealedCount = _projectingSealIds.Contains(item.ID)
                    ? Math.Max(1, state.ActiveSealedBreachCount)
                    : state.ActiveSealedBreachCount;

                var vis = ShieldMath.ResolveBreachSealLightVisual(
                    isMounted,
                    state.IsEnabled,
                    state.HasPower,
                    state.IsCollapsed,
                    state.IsEmpDisrupted,
                    state.NormalizedCharge,
                    effectiveSealedCount,
                    maxCap);
                if (!vis.DrawBezelRing) { continue; }

                Vector2 emitterWorld = item.DrawPosition;
                if (!IsBoundsNearWorldView(emitterWorld, 48f, 48f, worldView)) { continue; }

                float ringPulse = vis.BezelRingPulse
                    ? (0.62f + 0.38f * (0.5f + 0.5f * (float)Math.Sin(now * Math.Max(1.0f, vis.PulseFrequency * 2.2f))))
                    : 1.0f;
                float ringR = vis.Kind == ShieldMath.BreachSealVisualKind.Sealing || vis.Kind == ShieldMath.BreachSealVisualKind.SealingAtCap
                    ? (16f + 3.5f * ringPulse)
                    : 15.5f;
                float thickness = vis.Kind == ShieldMath.BreachSealVisualKind.Sealing || vis.Kind == ShieldMath.BreachSealVisualKind.SealingAtCap
                    ? 2.2f
                    : 1.6f;
                float ringAlpha = Math.Clamp(vis.BezelRingAlpha * ringPulse, 0.16f, 0.95f);

                DrawEllipseOutline(sb, WorldToDraw(emitterWorld), ringR, ringR, 20, WithAdditiveAlpha(vis.BezelRingColor, ringAlpha), thickness);
            }
        }

        private void DrawBreachLattice(SpriteBatch sb, Vector2 emitterDraw, Gap gap, Color tint, float alpha)
        {
            float w = Math.Max(18f, gap.Rect.Width);
            float h = Math.Max(18f, gap.Rect.Height);
            Vector2 centerDraw = WorldToDraw(gap.DrawPosition);
            Vector2 tl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y - h * 0.5f);
            Vector2 tr = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y - h * 0.5f);
            Vector2 bl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y + h * 0.5f);
            Vector2 br = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y + h * 0.5f);

            // Translucent hex-grid fill over the breach opening
            Texture2D? fillTex = (_hexGridTexture is { IsDisposed: false } ht) ? ht : GUI.WhiteTexture;
            if (fillTex != null)
            {
                Rectangle dest = new Rectangle((int)Math.Round(tl.X), (int)Math.Round(tl.Y), (int)Math.Round(w), (int)Math.Round(h));
                sb.Draw(fillTex, dest, new Rectangle(0, 0, (int)Math.Max(16, w), (int)Math.Max(16, h)), WithAdditiveAlpha(tint, alpha * 0.30f));
            }

            // Perimeter glowing hardlight frame (WithAdditiveAlpha avoids alpha-squaring under BlendState.Additive)
            Color barCol = WithAdditiveAlpha(tint, alpha);
            ShapeExtensions.DrawLine(sb, tl, tr, barCol, 2.5f);
            ShapeExtensions.DrawLine(sb, tr, br, barCol, 2.5f);
            ShapeExtensions.DrawLine(sb, br, bl, barCol, 2.5f);
            ShapeExtensions.DrawLine(sb, bl, tl, barCol, 2.5f);

            // Lattice energy bars across the gap
            float spacing = 14f;
            Color innerBarCol = WithAdditiveAlpha(tint, alpha * 0.78f);
            Color midBarCol = WithAdditiveAlpha(tint, alpha * 0.90f);
            if (w >= h)
            {
                int bars = Math.Clamp((int)(w / spacing), 2, 16);
                for (int b = 1; b < bars; b++)
                {
                    float x = tl.X + (w * b / bars);
                    ShapeExtensions.DrawLine(sb, new Vector2(x, tl.Y), new Vector2(x, bl.Y), innerBarCol, 2.0f);
                }
                ShapeExtensions.DrawLine(sb, new Vector2(tl.X, centerDraw.Y), new Vector2(tr.X, centerDraw.Y), midBarCol, 2.2f);
            }
            else
            {
                int bars = Math.Clamp((int)(h / spacing), 2, 16);
                for (int b = 1; b < bars; b++)
                {
                    float y = tl.Y + (h * b / bars);
                    ShapeExtensions.DrawLine(sb, new Vector2(tl.X, y), new Vector2(tr.X, y), innerBarCol, 2.0f);
                }
                ShapeExtensions.DrawLine(sb, new Vector2(centerDraw.X, tl.Y), new Vector2(centerDraw.X, bl.Y), midBarCol, 2.2f);
            }

            // Subtle diagonal stabilizer cross + projector beam tether
            Color diagCol = WithAdditiveAlpha(tint, alpha * 0.35f);
            ShapeExtensions.DrawLine(sb, tl, br, diagCol, 1.5f);
            ShapeExtensions.DrawLine(sb, tr, bl, diagCol, 1.5f);
            ShapeExtensions.DrawLine(sb, emitterDraw, centerDraw, WithAdditiveAlpha(tint, alpha * 0.22f), 1.5f);
        }

        // ---- Sanctuary Deployable Dome (180 px Emerald Hex Dome + Animated Pulse Ring) ----

        private void DrawSanctuaryDomes(SpriteBatch sb, Camera cam, double now)
        {
            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;

            for (int i = 0; i < domes.Count; i++)
            {
                var state = domes[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.ParentInventory != null) { continue; }
                if (!state.IsEnabled || !state.HasPower || !state.IsOperational) { continue; }

                float radius = state.DomeRadiusPx > 1f
                    ? state.DomeRadiusPx
                    : (state.ShieldDef.RadiusPx > 1f
                        ? state.ShieldDef.RadiusPx
                        : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx);
                Vector2 centerWorld = item.DrawPosition;

                if (!IsBoundsNearWorldView(centerWorld, radius + 40f, radius + 40f, worldView))
                {
                    continue;
                }

                Vector2 centerDraw = WorldToDraw(centerWorld);
                Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);

                // 1. Translucent hex-textured dome disc
                if (_hexGridTexture is { IsDisposed: false } hexTex)
                {
                    float fillAlpha = Math.Clamp((0.18f + hitBoost * 0.26f) * alphaMult, 0.06f, 0.55f);
                    DrawHexDisc(sb, hexTex, centerDraw, radius, 40, WithAdditiveAlpha(tint, fillAlpha * 0.26f), WithAdditiveAlpha(tint, fillAlpha * 0.85f), (float)(now * 0.06), 0.06f);
                }

                // 2. Glowing outer containment rim via GUI.DrawDonutSection + localized rim repulsion / impact flare
                float rimAlpha = Math.Clamp((0.68f + hitBoost * 0.30f) * alphaMult, 0.22f, 1.0f);
                float domeOuterR = Math.Max(14f, radius);
                float domeInnerR = Math.Max(2f, domeOuterR - 11f);
                GUI.DrawDonutSection(sb, centerDraw, new Barotrauma.Range<float>(domeInnerR, domeOuterR), MathHelper.TwoPi, tint * (rimAlpha * 0.45f), 0.055f, 0f);
                DrawEllipseOutline(sb, centerDraw, radius, radius, 48, tint * rimAlpha, 3.0f);

                if (hitBoost > 0.01f)
                {
                    Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.62f);
                    float impactDeg = state.LastImpactAngleDeg;
                    const float lobeSpanDeg = 90f; // ±45° localized rim glow around impact / creature bounce-off
                    float flarePeak = Math.Clamp(hitBoost * 0.56f * alphaMult, 0.06f, 0.78f);

                    if (GUI.WhiteTexture != null)
                    {
                        DrawFadingCircularArcStrip(
                            sb, GUI.WhiteTexture, centerDraw,
                            Math.Max(4f, radius - 18f), radius,
                            impactDeg, lobeSpanDeg, 20, endpointFeatherFrac: 0.35f,
                            tint, flashTint,
                            innerBaseAlpha: 0f, outerBaseAlpha: flarePeak * 0.65f,
                            innerLobeBoost: 0f, outerLobeBoost: flarePeak * 0.55f,
                            impactDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.048f);

                        DrawFadingCircularArcStrip(
                            sb, GUI.WhiteTexture, centerDraw,
                            radius, radius + 14f,
                            impactDeg, lobeSpanDeg, 20, endpointFeatherFrac: 0.35f,
                            tint, flashTint,
                            innerBaseAlpha: flarePeak * 0.65f, outerBaseAlpha: 0f,
                            innerLobeBoost: flarePeak * 0.55f, outerLobeBoost: 0f,
                            impactDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.047f);
                    }

                    DrawFadingCircularArcCrest(
                        sb, centerDraw, radius + 1.5f,
                        impactDeg, lobeSpanDeg, 20, endpointFeatherFrac: 0.35f,
                        tint, flashTint,
                        baseAlpha: flarePeak * 0.72f, lobeBoost: 0.42f * alphaMult,
                        impactDeg, hitBoost, thickness: 3.4f);
                }

                // 3. Animated outward pulse ring
                float pulseT = (float)((now * 0.55) % 1.0);
                float pulseR = radius * (0.28f + 0.72f * pulseT);
                float pulseA = (1.0f - pulseT) * 0.52f * alphaMult;
                DrawEllipseOutline(sb, centerDraw, pulseR, pulseR, 40, tint * pulseA, 2.2f);

                // 4. Pylon core glow flare
                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float s = 0.55f + 0.08f * (float)Math.Sin(now * 4.0);
                    sb.Draw(atlasTex, centerDraw, RectGlowFlare, tint * (rimAlpha * 0.7f), 0f, AtlasFxOrigin, s, SpriteEffects.None, 0.045f);
                }
            }
        }
    }
}

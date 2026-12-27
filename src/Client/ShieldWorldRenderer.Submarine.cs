using System;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // ---- Pass 0 (NonPremultiplied, CW-Guarded): Smoked Atmospheric Under-Veils ----

        private void DrawSubmarineUnderVeils(SpriteBatch sb, Camera cam, double now)
        {
            if (GUI.WhiteTexture == null) { return; }
            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count == 0) { return; }

            float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            Rectangle worldView = cam.WorldView;

            const int arcSegs = 32;
            Span<Vector2> arcPts = stackalloc Vector2[arcSegs + 1];
            Span<Vector2> arcNorms = stackalloc Vector2[arcSegs + 1];
            Span<float> arcBearings = stackalloc float[arcSegs + 1];
            Span<float> arcSCoords = stackalloc float[arcSegs + 1];

            Span<Vector2> boxPts = stackalloc Vector2[RoundedBoxTotalSegments + 1];
            Span<Vector2> boxNorms = stackalloc Vector2[RoundedBoxTotalSegments + 1];
            Span<float> boxBearings = stackalloc float[RoundedBoxTotalSegments + 1];

            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.ParentInventory != null) { continue; }
                if (!state.IsEnabled || !state.IsOperational || state.IsInterferenceDisabled || ClientShieldDrawUtils.IsDetachedAttachable(item)) { continue; }

                Submarine? sub = item.Submarine;
                if (sub == null || sub.Removed) { continue; }

                HardlightPalette pal = ApplyBaroHardlightPalette(state, item.ID, now);
                if (pal.AlphaMult <= 0.02f) { continue; }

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

                    Turret? weaponTurret = state.IsTurretAddon ? item.GetComponent<Turret>() : null;
                    Vector2 turretDraw = weaponTurret != null
                        ? weaponTurret.GetDrawPos()
                        : WorldToDraw(item.DrawPosition);
                    float desiredFacingDeg = weaponTurret != null
                        ? -MathHelper.ToDegrees(weaponTurret.BarrelRotation)
                        : ResolveVisualTurretFacingDeg(state, mountCenterDeg, mountSweepDeg, effectiveArcDeg);
                    ShieldMath.ResolveTurretArc(
                        desiredFacingDeg,
                        mountCenterDeg,
                        mountSweepDeg,
                        effectiveArcDeg,
                        out float visualFacingDeg,
                        out float arcDeg);
                    if (arcDeg <= 0.5f)
                    {
                        continue;
                    }
                    arcDeg = Math.Clamp(arcDeg, 1f, 359f);
                    bool isLarge = state.IsTurretAddon
                        ? state.TurretAddon == TurretAddonTier.Large
                        : state.ShieldDef.MaxHp >= 1500f;
                    float bandWidth = isLarge ? 46f : 34f;
                    float outerFeather = isLarge ? 20f : 14f;

                    _frameSubOperationalScratch.Add(new FrameSubOperationalCache(
                        item.ID,
                        isDirectional: true,
                        in pal,
                        default,
                        mountCenterDeg,
                        mountSweepDeg,
                        effectiveArcDeg,
                        localRadiusPx));

                    SampleCircularArcDraw(turretDraw, localRadiusPx, visualFacingDeg, arcDeg, arcPts, arcNorms, arcBearings, arcSCoords);

                    float veilPeak = Math.Clamp((0.18f + pal.HitBoost * 0.06f) * Math.Min(1.35f, pal.AlphaMult), 0f, 0.34f);
                    DrawContourUnderVeil(
                        sb, arcPts, arcNorms, arcBearings,
                        innerOffset: -bandWidth * 0.48f,
                        outerOffset: outerFeather * 0.55f,
                        endpointFeatherFrac: 0.18f,
                        in pal,
                        peakAlpha: veilPeak,
                        lobeAlphaBoost: 0.05f,
                        impactAngleDeg: state.LastImpactAngleDeg,
                        impactHalfSpanDeg: 35f,
                        layerDepth: 0.066f);
                    continue;
                }

                if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out ShieldMath.SubmarineEnvelope env, useDrawPosition: true))
                {
                    continue;
                }
                if (!IsBoundsNearWorldView(env.Center, env.HalfW + 80f, env.HalfH + 80f, worldView))
                {
                    continue;
                }

                _frameSubOperationalScratch.Add(new FrameSubOperationalCache(
                    item.ID,
                    isDirectional: false,
                    in pal,
                    in env,
                    0f,
                    0f,
                    0f,
                    0f));

                float minHalf = Math.Min(env.HalfW, env.HalfH);
                float maxSafeBand = Math.Max(14f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
                float shellBand = Math.Clamp(minHalf * 0.12f, 22f, Math.Min(54f, maxSafeBand));
                float outerFeath = Math.Clamp(minHalf * 0.05f, 12f, 18f);

                bool isFocusedCore = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                if (isFocusedCore)
                {
                    float effectiveArcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);
                    float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                    SampleSubmarineFocusArcDraw(in env, facingDeg, effectiveArcDeg, arcPts, arcNorms, arcBearings, arcSCoords);

                    float veilPeak = Math.Clamp((0.20f + pal.HitBoost * 0.06f) * Math.Min(1.35f, pal.AlphaMult), 0f, 0.36f);
                    DrawContourUnderVeil(
                        sb, arcPts, arcNorms, arcBearings,
                        innerOffset: -shellBand * 0.55f,
                        outerOffset: outerFeath * 0.65f,
                        endpointFeatherFrac: 0.16f,
                        in pal,
                        peakAlpha: veilPeak,
                        lobeAlphaBoost: 0.05f,
                        impactAngleDeg: state.LastImpactAngleDeg,
                        impactHalfSpanDeg: 35f,
                        layerDepth: 0.066f);
                }
                else
                {
                    SampleRoundedBoxPerimeterDraw(in env, boxPts, boxNorms, boxBearings);

                    float veilPeak = Math.Clamp((0.16f + pal.HitBoost * 0.06f) * Math.Min(1.35f, pal.AlphaMult), 0f, 0.32f);
                    DrawContourUnderVeil(
                        sb, boxPts, boxNorms, boxBearings,
                        innerOffset: -shellBand * 0.50f,
                        outerOffset: outerFeath * 0.60f,
                        endpointFeatherFrac: 0f,
                        in pal,
                        peakAlpha: veilPeak,
                        lobeAlphaBoost: 0.05f,
                        impactAngleDeg: state.LastImpactAngleDeg,
                        impactHalfSpanDeg: 35f,
                        layerDepth: 0.066f);
                }
            }
        }

        private void DrawBreachSealUnderVeils(SpriteBatch sb, Camera cam, double now)
        {
            if (GUI.WhiteTexture == null) { return; }
            var sealedGaps = SubmarineShieldManager.Instance?.SealedGaps;
            if (sealedGaps == null || sealedGaps.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            foreach (var kvp in sealedGaps)
            {
                Gap? gap = kvp.Key;
                ShieldRuntimeState? seal = kvp.Value;
                Item? item = seal?.Item;
                if (gap == null || gap.Removed || gap.Submarine == null || gap.Submarine.Removed || gap.Open <= 0.05f) { continue; }
                if (seal == null || item == null || item.Removed || item.ParentInventory != null) { continue; }
                if (!seal.IsOperational || !ReferenceEquals(item.Submarine, gap.Submarine) || ClientShieldDrawUtils.IsDetachedAttachable(item)) { continue; }

                Vector2 gapWorld = gap.DrawPosition;
                if (!IsBoundsNearWorldView(gapWorld, Math.Max(32f, gap.Rect.Width), Math.Max(32f, gap.Rect.Height), worldView))
                {
                    continue;
                }

                HardlightPalette pal = ApplyBaroHardlightPalette(seal, item.ID, now);
                float w = Math.Max(18f, gap.Rect.Width);
                float h = Math.Max(18f, gap.Rect.Height);
                Vector2 centerDraw = WorldToDraw(gapWorld);
                Vector2 tl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y - h * 0.5f);
                Vector2 tr = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y - h * 0.5f);
                Vector2 bl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y + h * 0.5f);
                Vector2 br = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y + h * 0.5f);

                float veilAlpha = Math.Clamp((0.30f + pal.HitBoost * 0.08f) * Math.Min(1.05f, pal.AlphaMult), 0.08f, 0.42f);
                DrawFeatheredRectVeil(sb, tl, tr, bl, br, pal.UnderVeilRgb, veilAlpha, featherPx: 7f, ensureCwWinding: true, layerDepth: 0.064f);
            }
        }

        private void DrawSanctuaryDomeUnderVeils(SpriteBatch sb, Camera cam, double now)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex == null) { return; }
            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            const int rimSegs = 40;
            Span<Vector2> pts = stackalloc Vector2[rimSegs + 1];
            Span<Vector2> norms = stackalloc Vector2[rimSegs + 1];
            Span<float> bearings = stackalloc float[rimSegs + 1];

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
                if (!IsBoundsNearWorldView(centerWorld, radius + 40f, radius + 40f, worldView)) { continue; }

                HardlightPalette pal = ApplyBaroHardlightPalette(state, item.ID, now);
                if (pal.AlphaMult <= 0.02f) { continue; }

                Vector2 centerDraw = WorldToDraw(centerWorld);
                float aScale = Math.Min(1.05f, pal.AlphaMult);

                // Subtle smoked atmospheric dome interior + contrast backing rim
                DrawFieldDisc(
                    sb,
                    whiteTex,
                    centerDraw,
                    radius,
                    segments: 40,
                    centerColor: WithAdditiveAlpha(pal.UnderVeilRgb, 0.05f * aScale),
                    rimColor: WithAdditiveAlpha(pal.UnderVeilRgb, 0.13f * aScale),
                    uvScroll: 0f,
                    invTile: 0f,
                    ensureCwWinding: true,
                    layerDepth: 0.068f);

                SampleCircularLoopDraw(centerDraw, radius, pts, norms, bearings);

                float veilPeak = Math.Clamp((0.18f + pal.HitBoost * 0.06f) * aScale, 0f, 0.28f);
                DrawContourUnderVeil(
                    sb, pts, norms, bearings,
                    innerOffset: -18f,
                    outerOffset: 10f,
                    endpointFeatherFrac: 0f,
                    in pal,
                    peakAlpha: veilPeak,
                    lobeAlphaBoost: 0.06f,
                    impactAngleDeg: state.LastImpactAngleDeg,
                    impactHalfSpanDeg: 45f,
                    layerDepth: 0.066f);
            }
        }

        private static void SampleSubmarineFocusArcDraw(
            in ShieldMath.SubmarineEnvelope env,
            float facingDeg,
            float effectiveArcDeg,
            Span<Vector2> pts,
            Span<Vector2> norms,
            Span<float> bearings,
            Span<float> sCoords)
        {
            int segs = pts.Length - 1;
            if (segs <= 0) { return; }

            // Sweep world bearing DECREASING so draw-space (+Y down) traversal is CW
            float startWorldDeg = facingDeg + effectiveArcDeg * 0.5f;
            float stepDeg = -effectiveArcDeg / segs;
            float accumS = 0f;

            for (int i = 0; i <= segs; i++)
            {
                float deg = startWorldDeg + i * stepDeg;
                ShieldMath.SampleRoundedBoxAtBearing(in env, deg, out Vector2 worldPt, out Vector2 worldNorm);
                Vector2 pt = WorldToDraw(worldPt);
                if (i > 0)
                {
                    accumS += Vector2.Distance(pts[i - 1], pt);
                }
                pts[i] = pt;
                norms[i] = new Vector2(worldNorm.X, -worldNorm.Y);
                bearings[i] = deg;
                sCoords[i] = accumS;
            }

            float midS = accumS * 0.5f;
            for (int i = 0; i <= segs; i++)
            {
                sCoords[i] -= midS;
            }
        }

        private static void SampleCircularLoopDraw(
            Vector2 centerDraw,
            float radius,
            Span<Vector2> pts,
            Span<Vector2> norms,
            Span<float> bearings)
        {
            int segs = pts.Length - 1;
            if (segs <= 0) { return; }

            float step = MathHelper.TwoPi / segs;
            for (int i = 0; i < segs; i++)
            {
                float a = i * step;
                Vector2 n = new Vector2(MathF.Cos(a), MathF.Sin(a));
                pts[i] = centerDraw + n * radius;
                norms[i] = n;
                bearings[i] = ShieldMath.VectorToAngleDeg(new Vector2(n.X, -n.Y));
            }
            pts[segs] = pts[0];
            norms[segs] = norms[0];
            bearings[segs] = bearings[0];
        }

        private bool TryFindFrameSubOperationalCache(ushort itemId, out FrameSubOperationalCache cached)
        {
            for (int i = 0; i < _frameSubOperationalScratch.Count; i++)
            {
                if (_frameSubOperationalScratch[i].ItemId == itemId)
                {
                    cached = _frameSubOperationalScratch[i];
                    return true;
                }
            }
            cached = default;
            return false;
        }

        // ---- Pass 1 (Additive): Submarine 360 (Base & Heavy) & Directional Arc Rendering ----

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

                FrameSubOperationalCache cached = default;
                bool hasCached = state.IsOperational && TryFindFrameSubOperationalCache(item.ID, out cached);

                // Turret & exterior retrofit emitters project a turret-anchored local circular shield umbrella
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    float mountCenterDeg, mountSweepDeg, effectiveArcDeg, localRadiusPx;
                    HardlightPalette? cachedPal = null;
                    if (hasCached && cached.IsDirectional)
                    {
                        mountCenterDeg = cached.MountCenterDeg;
                        mountSweepDeg = cached.MountSweepDeg;
                        effectiveArcDeg = cached.EffectiveArcDeg;
                        localRadiusPx = cached.LocalRadiusPx;
                        cachedPal = cached.Palette;
                    }
                    else
                    {
                        SubmarineShieldManager.GetTurretMountLimits(
                            state,
                            out mountCenterDeg,
                            out mountSweepDeg,
                            out effectiveArcDeg,
                            out localRadiusPx);

                        if (!IsBoundsNearWorldView(item.DrawPosition, localRadiusPx + 80f, localRadiusPx + 80f, worldView))
                        {
                            continue;
                        }
                    }

                    DrawSubmarineTurretUmbrella(sb, state, mountCenterDeg, mountSweepDeg, effectiveArcDeg, localRadiusPx, now, cachedPal);
                    continue;
                }

                ShieldMath.SubmarineEnvelope env;
                HardlightPalette? coreCachedPal = null;
                if (hasCached && !cached.IsDirectional)
                {
                    env = cached.Envelope;
                    coreCachedPal = cached.Palette;
                }
                else
                {
                    if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out env, useDrawPosition: true))
                    {
                        continue;
                    }

                    // View-frustum cull with generous padding
                    if (!IsBoundsNearWorldView(env.Center, env.HalfW + 80f, env.HalfH + 80f, worldView))
                    {
                        continue;
                    }
                }

                bool isFocusedCore = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                if (isFocusedCore)
                {
                    DrawSubmarineFocusArc(sb, state, in env, now, coreCachedPal);
                }
                else
                {
                    DrawSubmarine360Shell(sb, state, in env, now, coreCachedPal);
                }
            }
        }

        private void DrawSubmarine360Shell(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in ShieldMath.SubmarineEnvelope env,
            double now,
            HardlightPalette? precomputedPal = null)
        {
            Span<Vector2> pts = stackalloc Vector2[RoundedBoxTotalSegments + 1];
            Span<Vector2> norms = stackalloc Vector2[RoundedBoxTotalSegments + 1];
            Span<float> bearings = stackalloc float[RoundedBoxTotalSegments + 1];
            SampleRoundedBoxPerimeterDraw(in env, pts, norms, bearings);

            // Collapsed / EMP-disrupted reboot flicker preview (soft feathered dashed ribbon)
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float pulse = (0.16f + 0.22f * (0.5f + 0.5f * MathF.Sin((float)(now * 14.0)))) * GetEffectiveVfxOpacity();
                    Color failTint = state.IsEmpDisrupted ? GetEmpTint() : GetCollapseTint();
                    DrawDashedFeatheredRibbon(sb, pts, norms, failTint, pulse, halfWidthPx: 2.2f, layerDepth: 0.056f);
                }
                return;
            }

            ushort itemId = state.Item?.ID ?? 0;
            HardlightPalette pal = precomputedPal ?? ApplyBaroHardlightPalette(state, itemId, now);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * 1.8)));

            // Tighter hull-hugging parallel inner fade band (guarded against corner inversion) + smooth outer ocean feather
            float minHalf = Math.Min(env.HalfW, env.HalfH);
            float maxSafeBand = Math.Max(12f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
            float shellBand = Math.Clamp(minHalf * 0.12f, 22f, Math.Min(56f, maxSafeBand));
            float outerFeather = Math.Clamp(minHalf * 0.06f, 18f, 24f);

            DrawThreeStopHardlightContour(
                sb,
                pts,
                norms,
                bearings,
                ReadOnlySpan<float>.Empty,
                isClosedLoop: true,
                uvOriginDraw: WorldToDraw(env.Center),
                innerNormalOffset: -shellBand,
                outerFeather: outerFeather,
                fieldOuterFeatherScale: 0.85f,
                endpointFeatherFrac: 0f,
                in pal,
                hazeBasePeak: Math.Clamp((0.11f * breath + pal.HitBoost * 0.16f) * pal.AlphaMult, 0.02f, 0.54f),
                hazeLobeBoost: 0.24f * pal.AlphaMult,
                fieldBasePeak: Math.Clamp((0.28f * breath + pal.HitBoost * 0.22f) * pal.AlphaMult, 0.04f, 0.76f),
                fieldLobeBoost: 0.34f * pal.AlphaMult,
                hexHitLobeBoost: 0.16f * pal.AlphaMult,
                crestBaseAlpha: Math.Clamp((0.36f * breath + pal.HitBoost * 0.28f) * pal.AlphaMult, 0.08f, 0.88f),
                crestLobeBoost: 0.36f * pal.AlphaMult,
                crestHalfWidthPx: 2.3f,
                hitCrestWidthBoostPx: 1.4f,
                impactAngleDeg: state.LastImpactAngleDeg,
                impactHalfSpanDeg: 35f,
                uScroll: (float)(now * 0.032),
                vScroll: (float)(now * 0.014),
                invTile: 1f / 180f,
                itemId: itemId,
                now: now,
                hazeDepth: 0.062f,
                fieldDepth: 0.058f,
                hexHitDepth: 0.055f,
                crestOuterDepth: 0.050f,
                crestInnerDepth: 0.048f);
        }

        private void DrawSubmarineFocusArc(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in ShieldMath.SubmarineEnvelope env,
            double now,
            HardlightPalette? precomputedPal = null)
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
            Span<float> sCoords = stackalloc float[arcSegments + 1];
            SampleSubmarineFocusArcDraw(in env, facingDeg, effectiveArcDeg, pts, norms, bearings, sCoords);

            // Focused 360° cores trace the EXACT hull-conformal rounded-box shell minus the unused 330°.
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float blink = (0.18f + 0.22f * (0.5f + 0.5f * MathF.Sin((float)(now * 16.0)))) * GetEffectiveVfxOpacity();
                    Color failTint = state.IsEmpDisrupted ? GetEmpTint() : GetCollapseTint();
                    DrawDashedFeatheredRibbon(sb, pts, norms, failTint, blink, halfWidthPx: 2.5f, layerDepth: 0.056f);
                }
                return;
            }

            float minHalf = Math.Min(env.HalfW, env.HalfH);
            float maxSafeBand = Math.Max(14f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
            float bandWidth = Math.Clamp(minHalf * 0.14f, 26f, Math.Min(56f, maxSafeBand));

            ushort itemId = state.Item?.ID ?? 0;
            HardlightPalette pal = precomputedPal ?? ApplyBaroHardlightPalette(state, itemId, now);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * 2.0)));

            DrawThreeStopHardlightContour(
                sb,
                pts,
                norms,
                bearings,
                sCoords,
                isClosedLoop: false,
                uvOriginDraw: WorldToDraw(env.Center),
                innerNormalOffset: -bandWidth,
                outerFeather: 22f,
                fieldOuterFeatherScale: 0.82f,
                endpointFeatherFrac: 0.16f,
                in pal,
                hazeBasePeak: Math.Clamp((0.18f * breath + pal.HitBoost * 0.18f) * pal.AlphaMult, 0.04f, 0.62f),
                hazeLobeBoost: 0.26f * pal.AlphaMult,
                fieldBasePeak: Math.Clamp((0.40f * breath + pal.HitBoost * 0.24f) * pal.AlphaMult, 0.06f, 0.82f),
                fieldLobeBoost: 0.34f * pal.AlphaMult,
                hexHitLobeBoost: 0.18f * pal.AlphaMult,
                crestBaseAlpha: Math.Clamp((0.52f * breath + pal.HitBoost * 0.28f) * pal.AlphaMult, 0.12f, 0.92f),
                crestLobeBoost: 0.34f * pal.AlphaMult,
                crestHalfWidthPx: 3.1f,
                hitCrestWidthBoostPx: 1.5f,
                impactAngleDeg: state.LastImpactAngleDeg,
                impactHalfSpanDeg: 35f,
                uScroll: (float)(now * 0.075),
                vScroll: (float)(now * 0.024),
                invTile: 1f / 155f,
                itemId: itemId,
                now: now,
                hazeDepth: 0.060f,
                fieldDepth: 0.056f,
                hexHitDepth: 0.053f,
                crestOuterDepth: 0.048f,
                crestInnerDepth: 0.046f);
        }

        private void DrawSubmarineTurretUmbrella(
            SpriteBatch sb,
            ShieldRuntimeState state,
            float mountCenterDeg,
            float mountSweepDeg,
            float effectiveArcDeg,
            float localRadiusPx,
            double now,
            HardlightPalette? precomputedPal = null)
        {
            Item? item = state.Item;
            if (item == null || item.Removed) { return; }

            Turret? weaponTurret = state.IsTurretAddon ? item.GetComponent<Turret>() : null;
            Vector2 turretDraw = weaponTurret != null
                ? weaponTurret.GetDrawPos()
                : WorldToDraw(item.DrawPosition);
            float desiredFacingDeg = weaponTurret != null
                ? -MathHelper.ToDegrees(weaponTurret.BarrelRotation)
                : ResolveVisualTurretFacingDeg(state, mountCenterDeg, mountSweepDeg, effectiveArcDeg);
            ShieldMath.ResolveTurretArc(
                desiredFacingDeg,
                mountCenterDeg,
                mountSweepDeg,
                effectiveArcDeg,
                out float visualFacingDeg,
                out float arcDeg);
            if (arcDeg <= 0.5f) { return; }
            arcDeg = Math.Clamp(arcDeg, 1f, 359f);
            bool isLarge = state.IsTurretAddon
                ? state.TurretAddon == TurretAddonTier.Large
                : state.ShieldDef.MaxHp >= 1500f;

            const int segs = 32;
            Span<Vector2> pts = stackalloc Vector2[segs + 1];
            Span<Vector2> norms = stackalloc Vector2[segs + 1];
            Span<float> bearings = stackalloc float[segs + 1];
            Span<float> sCoords = stackalloc float[segs + 1];
            SampleCircularArcDraw(turretDraw, localRadiusPx, visualFacingDeg, arcDeg, pts, norms, bearings, sCoords);

            // Collapsed / EMP-disrupted reboot preview anchored on the turret
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float blink = (0.18f + 0.22f * (0.5f + 0.5f * MathF.Sin((float)(now * 16.0)))) * GetEffectiveVfxOpacity();
                    Color failTint = state.IsEmpDisrupted ? GetEmpTint() : GetCollapseTint();
                    DrawDashedFeatheredRibbon(sb, pts, norms, failTint, blink, halfWidthPx: 2.3f, layerDepth: 0.056f);
                }
                return;
            }

            float bandWidth = isLarge ? 48f : 34f;
            float outerFeather = isLarge ? 24f : 18f;
            float innerR = Math.Max(24f, localRadiusPx - bandWidth);

            ushort itemId = item.ID;
            HardlightPalette pal = precomputedPal ?? ApplyBaroHardlightPalette(state, itemId, now);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * 2.0)));
            float crestBaseAlpha = Math.Clamp((0.46f * breath + pal.HitBoost * 0.28f) * pal.AlphaMult, 0.10f, 0.90f);

            DrawThreeStopHardlightContour(
                sb,
                pts,
                norms,
                bearings,
                sCoords,
                isClosedLoop: false,
                uvOriginDraw: turretDraw,
                innerNormalOffset: -bandWidth,
                outerFeather: outerFeather,
                fieldOuterFeatherScale: 0.82f,
                endpointFeatherFrac: 0.18f,
                in pal,
                hazeBasePeak: Math.Clamp((0.14f * breath + pal.HitBoost * 0.18f) * pal.AlphaMult, 0.03f, 0.60f),
                hazeLobeBoost: 0.24f * pal.AlphaMult,
                fieldBasePeak: Math.Clamp((0.36f * breath + pal.HitBoost * 0.24f) * pal.AlphaMult, 0.05f, 0.80f),
                fieldLobeBoost: 0.34f * pal.AlphaMult,
                hexHitLobeBoost: 0.18f * pal.AlphaMult,
                crestBaseAlpha: crestBaseAlpha,
                crestLobeBoost: 0.34f * pal.AlphaMult,
                crestHalfWidthPx: isLarge ? 3.0f : 2.5f,
                hitCrestWidthBoostPx: 1.4f,
                impactAngleDeg: state.LastImpactAngleDeg,
                impactHalfSpanDeg: 35f,
                uScroll: (float)(now * 0.08),
                vScroll: (float)(now * 0.025),
                invTile: 1f / 145f,
                itemId: itemId,
                now: now,
                hazeDepth: 0.060f,
                fieldDepth: 0.056f,
                hexHitDepth: 0.053f,
                crestOuterDepth: 0.048f,
                crestInnerDepth: 0.046f);

            // Feathered atmospheric focusing cones & emitter glints (ZERO raw DrawLine!):
            //  - Turret-mounted Bastion Shield addons project twin focusing cones & glints from their static collar emitter tips.
            //  - Legacy rotating Bastion hardpoint turrets project from a single focal barrel muzzle.
            //  - Fixed bolted hull retrofit pods project from twin shoulder flanges along the blister plate.
            Texture2D? whiteTex = GUI.WhiteTexture;
            float facingDrawRad = -visualFacingDeg * ShieldMath.DegToRad;
            Vector2 facingDirDraw = new Vector2(MathF.Cos(facingDrawRad), MathF.Sin(facingDrawRad));
            float filamentTargetR = innerR + bandWidth * 0.35f;

            if (weaponTurret != null)
            {
                TurretAddonGeometry geom = ComputeTurretAddonGeometry(weaponTurret, state.TurretAddon);
                Vector2 tipLeft = geom.LeftTipDraw;
                Vector2 tipRight = geom.RightTipDraw;

                if (whiteTex != null && filamentTargetR > 48f)
                {
                    float outerOffsetDeg = arcDeg * 0.34f;
                    float innerOffsetDeg = arcDeg * 0.11f;

                    float leftOuterRad = -(visualFacingDeg + outerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 leftOuterEnd = turretDraw + new Vector2(MathF.Cos(leftOuterRad), MathF.Sin(leftOuterRad)) * filamentTargetR;
                    float leftInnerRad = -(visualFacingDeg + innerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 leftInnerEnd = turretDraw + new Vector2(MathF.Cos(leftInnerRad), MathF.Sin(leftInnerRad)) * filamentTargetR;
                    float rightOuterRad = -(visualFacingDeg - outerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 rightOuterEnd = turretDraw + new Vector2(MathF.Cos(rightOuterRad), MathF.Sin(rightOuterRad)) * filamentTargetR;
                    float rightInnerRad = -(visualFacingDeg - innerOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 rightInnerEnd = turretDraw + new Vector2(MathF.Cos(rightInnerRad), MathF.Sin(rightInnerRad)) * filamentTargetR;

                    // Dynamically pair each static collar emitter tip with the closer arc wing so focusing beams
                    // NEVER cross over on ventral, bow/stern, angled, FlippedX/Y, or edge-clamped mounts.
                    float directCostSq = Vector2.DistanceSquared(tipLeft, leftOuterEnd) + Vector2.DistanceSquared(tipRight, rightOuterEnd);
                    float swappedCostSq = Vector2.DistanceSquared(tipLeft, rightOuterEnd) + Vector2.DistanceSquared(tipRight, leftOuterEnd);
                    Vector2 tipForLeftWing = directCostSq <= swappedCostSq ? tipLeft : tipRight;
                    Vector2 tipForRightWing = directCostSq <= swappedCostSq ? tipRight : tipLeft;

                    // Soft atmospheric projection fans from both flanking collar emitter tips
                    float fanAlpha = Math.Clamp((0.10f * breath + pal.HitBoost * 0.14f) * pal.AlphaMult, 0.02f, 0.28f);
                    DrawFeatheredEmitterCone(sb, whiteTex, tipForLeftWing, leftOuterEnd, isLarge ? 3.2f : 2.4f, isLarge ? 28f : 20f, pal.OuterHazeRgb, pal.BodyPlasmaRgb, fanAlpha, fanAlpha * 0.16f, 0.055f);
                    DrawFeatheredEmitterCone(sb, whiteTex, tipForRightWing, rightOuterEnd, isLarge ? 3.2f : 2.4f, isLarge ? 28f : 20f, pal.OuterHazeRgb, pal.BodyPlasmaRgb, fanAlpha, fanAlpha * 0.16f, 0.055f);

                    // Twin crisp focusing cones + incandescent core filaments
                    float outerConeAlpha = Math.Clamp((0.16f * breath + pal.HitBoost * 0.19f) * pal.AlphaMult, 0.03f, 0.42f);
                    float innerConeAlpha = Math.Clamp((0.12f * breath + pal.HitBoost * 0.15f) * pal.AlphaMult, 0.02f, 0.34f);

                    DrawFeatheredEmitterCone(sb, whiteTex, tipForLeftWing, leftOuterEnd, isLarge ? 2.2f : 1.7f, isLarge ? 5.6f : 4.4f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, outerConeAlpha, outerConeAlpha * 0.20f, 0.050f);
                    DrawFeatheredEmitterCone(sb, whiteTex, tipForLeftWing, leftOuterEnd, 0.85f, 1.6f, pal.CrestHotRgb, pal.BodyPlasmaRgb, outerConeAlpha * 1.10f, outerConeAlpha * 0.24f, 0.047f);
                    DrawFeatheredEmitterCone(sb, whiteTex, tipForLeftWing, leftInnerEnd, 1.5f, 4.0f, pal.OuterHazeRgb, pal.OuterHazeRgb, innerConeAlpha, innerConeAlpha * 0.18f, 0.051f);

                    DrawFeatheredEmitterCone(sb, whiteTex, tipForRightWing, rightOuterEnd, isLarge ? 2.2f : 1.7f, isLarge ? 5.6f : 4.4f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, outerConeAlpha, outerConeAlpha * 0.20f, 0.050f);
                    DrawFeatheredEmitterCone(sb, whiteTex, tipForRightWing, rightOuterEnd, 0.85f, 1.6f, pal.CrestHotRgb, pal.BodyPlasmaRgb, outerConeAlpha * 1.10f, outerConeAlpha * 0.24f, 0.047f);
                    DrawFeatheredEmitterCone(sb, whiteTex, tipForRightWing, rightInnerEnd, 1.5f, 4.0f, pal.OuterHazeRgb, pal.OuterHazeRgb, innerConeAlpha, innerConeAlpha * 0.18f, 0.051f);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float tipFlareScale = (isLarge ? 0.26f : 0.20f) + 0.04f * MathF.Sin((float)(now * 4.8));
                    Color outerFlare = WithAdditiveAlpha(pal.BodyPlasmaRgb, Math.Clamp(crestBaseAlpha * 0.56f, 0.08f, 0.62f));
                    Color coreFlare = WithAdditiveAlpha(pal.CrestHotRgb, Math.Clamp(crestBaseAlpha * 0.66f, 0.08f, 0.72f));
                    sb.Draw(atlasTex, tipLeft, RectGlowFlare, outerFlare, 0f, AtlasFxOrigin, tipFlareScale, SpriteEffects.None, 0.042f);
                    sb.Draw(atlasTex, tipRight, RectGlowFlare, outerFlare, 0f, AtlasFxOrigin, tipFlareScale, SpriteEffects.None, 0.042f);
                    sb.Draw(atlasTex, tipLeft, RectGlowFlare, coreFlare, 0f, AtlasFxOrigin, tipFlareScale * 0.48f, SpriteEffects.None, 0.041f);
                    sb.Draw(atlasTex, tipRight, RectGlowFlare, coreFlare, 0f, AtlasFxOrigin, tipFlareScale * 0.48f, SpriteEffects.None, 0.041f);
                }
                return;
            }

            bool isTurretHardpoint = TryGetTurretBarrelSprite(item, out _, out _, out bool isLargeBarrel);
            if (isTurretHardpoint && state.ShieldDef.SupportsSteering)
            {
                Vector2 barrelPivotDraw = WorldToDraw(GetTurretBarrelPivotWorldPos(item, isLargeBarrel));
                float barrelLen = GetTurretBarrelMuzzleDistPx(isLargeBarrel, item.Scale);
                Vector2 muzzleDraw = barrelPivotDraw + facingDirDraw * barrelLen;

                if (whiteTex != null && filamentTargetR > barrelLen + 12f)
                {
                    float sideOffsetDeg = arcDeg * 0.28f;
                    Vector2 centerEnd = turretDraw + facingDirDraw * filamentTargetR;
                    float leftRad = -(visualFacingDeg + sideOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 leftEnd = turretDraw + new Vector2(MathF.Cos(leftRad), MathF.Sin(leftRad)) * filamentTargetR;
                    float rightRad = -(visualFacingDeg - sideOffsetDeg) * ShieldMath.DegToRad;
                    Vector2 rightEnd = turretDraw + new Vector2(MathF.Cos(rightRad), MathF.Sin(rightRad)) * filamentTargetR;

                    // Soft atmospheric projection fan from turret emitter muzzle
                    float fanAlpha = Math.Clamp((0.11f * breath + pal.HitBoost * 0.14f) * pal.AlphaMult, 0.02f, 0.30f);
                    DrawFeatheredEmitterCone(
                        sb, whiteTex, muzzleDraw, centerEnd,
                        startHalfW: isLarge ? 4.5f : 3.2f,
                        endHalfW: isLarge ? 42f : 28f,
                        startTint: pal.OuterHazeRgb,
                        endTint: pal.BodyPlasmaRgb,
                        startAlpha: fanAlpha,
                        endAlpha: fanAlpha * 0.18f,
                        layerDepth: 0.055f);

                    // 3 feathered focusing cones + delicate incandescent core filaments
                    float centerConeAlpha = Math.Clamp((0.18f * breath + pal.HitBoost * 0.20f) * pal.AlphaMult, 0.03f, 0.44f);
                    float sideConeAlpha = Math.Clamp((0.13f * breath + pal.HitBoost * 0.16f) * pal.AlphaMult, 0.02f, 0.34f);

                    DrawFeatheredEmitterCone(sb, whiteTex, muzzleDraw, centerEnd, isLarge ? 2.4f : 1.9f, isLarge ? 6.5f : 5.0f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, centerConeAlpha, centerConeAlpha * 0.20f, 0.050f);
                    DrawFeatheredEmitterCone(sb, whiteTex, muzzleDraw, centerEnd, 0.9f, 1.8f, pal.CrestHotRgb, pal.BodyPlasmaRgb, centerConeAlpha * 1.15f, centerConeAlpha * 0.28f, 0.047f);

                    DrawFeatheredEmitterCone(sb, whiteTex, muzzleDraw, leftEnd, 1.8f, 4.8f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, sideConeAlpha, sideConeAlpha * 0.18f, 0.050f);
                    DrawFeatheredEmitterCone(sb, whiteTex, muzzleDraw, rightEnd, 1.8f, 4.8f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, sideConeAlpha, sideConeAlpha * 0.18f, 0.050f);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float flareScale = (isLarge ? 0.32f : 0.24f) + 0.05f * MathF.Sin((float)(now * 4.5));
                    Color outerFlare = WithAdditiveAlpha(pal.BodyPlasmaRgb, Math.Clamp(crestBaseAlpha * 0.56f, 0.08f, 0.62f));
                    Color coreFlare = WithAdditiveAlpha(pal.CrestHotRgb, Math.Clamp(crestBaseAlpha * 0.64f, 0.08f, 0.72f));
                    sb.Draw(atlasTex, muzzleDraw, RectGlowFlare, outerFlare, 0f, AtlasFxOrigin, flareScale, SpriteEffects.None, 0.042f);
                    sb.Draw(atlasTex, muzzleDraw, RectGlowFlare, coreFlare, 0f, AtlasFxOrigin, flareScale * 0.48f, SpriteEffects.None, 0.041f);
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

                if (whiteTex != null)
                {
                    if (filamentTargetR > flangeOutwardPx + 24f)
                    {
                        float outerConeAlpha = Math.Clamp((0.15f * breath + pal.HitBoost * 0.18f) * pal.AlphaMult, 0.03f, 0.40f);
                        float innerConeAlpha = Math.Clamp((0.11f * breath + pal.HitBoost * 0.14f) * pal.AlphaMult, 0.02f, 0.32f);
                        float outerOffsetDeg = arcDeg * 0.35f;
                        float innerOffsetDeg = arcDeg * 0.12f;

                        float leftOuterRad = -(visualFacingDeg + outerOffsetDeg) * ShieldMath.DegToRad;
                        Vector2 leftOuterEnd = turretDraw + new Vector2(MathF.Cos(leftOuterRad), MathF.Sin(leftOuterRad)) * filamentTargetR;
                        float leftInnerRad = -(visualFacingDeg + innerOffsetDeg) * ShieldMath.DegToRad;
                        Vector2 leftInnerEnd = turretDraw + new Vector2(MathF.Cos(leftInnerRad), MathF.Sin(leftInnerRad)) * filamentTargetR;
                        float rightOuterRad = -(visualFacingDeg - outerOffsetDeg) * ShieldMath.DegToRad;
                        Vector2 rightOuterEnd = turretDraw + new Vector2(MathF.Cos(rightOuterRad), MathF.Sin(rightOuterRad)) * filamentTargetR;
                        float rightInnerRad = -(visualFacingDeg - innerOffsetDeg) * ShieldMath.DegToRad;
                        Vector2 rightInnerEnd = turretDraw + new Vector2(MathF.Cos(rightInnerRad), MathF.Sin(rightInnerRad)) * filamentTargetR;

                        DrawFeatheredEmitterCone(sb, whiteTex, flangeLeft, leftOuterEnd, 2.0f, 5.5f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, outerConeAlpha, outerConeAlpha * 0.20f, 0.050f);
                        DrawFeatheredEmitterCone(sb, whiteTex, flangeLeft, leftInnerEnd, 1.5f, 4.2f, pal.OuterHazeRgb, pal.OuterHazeRgb, innerConeAlpha, innerConeAlpha * 0.18f, 0.051f);
                        DrawFeatheredEmitterCone(sb, whiteTex, flangeRight, rightOuterEnd, 2.0f, 5.5f, pal.BodyPlasmaRgb, pal.OuterHazeRgb, outerConeAlpha, outerConeAlpha * 0.20f, 0.050f);
                        DrawFeatheredEmitterCone(sb, whiteTex, flangeRight, rightInnerEnd, 1.5f, 4.2f, pal.OuterHazeRgb, pal.OuterHazeRgb, innerConeAlpha, innerConeAlpha * 0.18f, 0.051f);
                    }

                    // Soft feathered hardlight bridge bar tying the two fixed hull emitter flanges together
                    float bridgeAlpha = Math.Clamp(crestBaseAlpha * 0.34f, 0.05f, 0.42f);
                    DrawFeatheredEmitterCone(sb, whiteTex, flangeLeft, flangeRight, 2.6f, 2.6f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, bridgeAlpha, bridgeAlpha, 0.049f);
                    DrawFeatheredEmitterCone(sb, whiteTex, flangeLeft, flangeRight, 1.0f, 1.0f, pal.CrestHotRgb, pal.CrestHotRgb, bridgeAlpha * 0.85f, bridgeAlpha * 0.85f, 0.048f);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float flangeFlareScale = (isLarge ? 0.22f : 0.18f) + 0.035f * MathF.Sin((float)(now * 4.5));
                    Color flangeCol = WithAdditiveAlpha(pal.BodyPlasmaRgb, Math.Clamp(crestBaseAlpha * 0.52f, 0.08f, 0.56f));
                    Color flangeCore = WithAdditiveAlpha(pal.CrestHotRgb, Math.Clamp(crestBaseAlpha * 0.60f, 0.08f, 0.64f));
                    sb.Draw(atlasTex, flangeLeft, RectGlowFlare, flangeCol, 0f, AtlasFxOrigin, flangeFlareScale, SpriteEffects.None, 0.042f);
                    sb.Draw(atlasTex, flangeRight, RectGlowFlare, flangeCol, 0f, AtlasFxOrigin, flangeFlareScale, SpriteEffects.None, 0.042f);
                    sb.Draw(atlasTex, flangeLeft, RectGlowFlare, flangeCore, 0f, AtlasFxOrigin, flangeFlareScale * 0.48f, SpriteEffects.None, 0.041f);
                    sb.Draw(atlasTex, flangeRight, RectGlowFlare, flangeCore, 0f, AtlasFxOrigin, flangeFlareScale * 0.48f, SpriteEffects.None, 0.041f);
                }
            }
        }

        // ---- Pass B (Additive): Post-Lighting Turret Mount Collar Emissive Aperture Masks ----

        private void DrawTurretAddonEmissives(SpriteBatch sb, Camera cam, double now)
        {
            Texture2D? atlasTex = _turretAtlasTexture;
            if (atlasTex == null || atlasTex.IsDisposed) { return; }

            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            float vfxOpacity = GetEffectiveVfxOpacity();
            if (vfxOpacity <= 0.01f) { return; }

            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || !state.IsTurretAddon || item == null || item.Removed || !item.Visible || item.IsHidden || item.ParentInventory != null)
                {
                    continue;
                }
                // OFF / interference-disabled addons stay unlit (dark hardware lenses from Pass A)
                if (!state.IsEnabled || state.IsInterferenceDisabled) { continue; }

                Turret? weaponTurret = item.GetComponent<Turret>();
                if (weaponTurret == null) { continue; }
                if (!IsBoundsNearWorldView(item.DrawPosition, 300f, 300f, worldView)) { continue; }

                Color collarTint;

                if (state.IsEmpDisrupted)
                {
                    float pulse = (0.42f + 0.43f * (0.5f + 0.5f * MathF.Sin((float)(now * 9.0)))) * vfxOpacity;
                    collarTint = WithAdditiveAlpha(GetEmpTint(), pulse);
                }
                else if (state.IsCollapsed)
                {
                    float pulse = (0.38f + 0.44f * (0.5f + 0.5f * MathF.Sin((float)(now * 11.0)))) * vfxOpacity;
                    collarTint = WithAdditiveAlpha(GetCollapseTint(), pulse);
                }
                else if (!state.HasPower)
                {
                    // 14 Hz dim amber brownout flicker
                    float flicker = (0.18f + 0.30f * (0.5f + 0.5f * MathF.Sin((float)(now * 14.0)))) * vfxOpacity;
                    collarTint = WithAdditiveAlpha(GetTacticalWarnTint(), flicker);
                }
                else
                {
                    HardlightPalette pal = ApplyBaroHardlightPalette(state, item.ID, now);
                    float breath = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * 2.4)));
                    float collarAlpha = Math.Clamp((0.78f * breath + pal.HitBoost * 0.22f) * pal.AlphaMult, 0.22f, 1.0f);
                    collarTint = WithAdditiveAlpha(pal.BodyPlasmaRgb, collarAlpha);
                }

                TurretAddonGeometry geom = ComputeTurretAddonGeometry(weaponTurret, state.TurretAddon);
                DrawTurretAddonCollarSprites(sb, atlasTex, in geom, emissive: true, collarTint, layerDepth: 0.044f);
            }
        }

        // ---- World-Space Periscope Gunner Traversal Stop Fan ----

        private void DrawPeriscopeTurretStops(SpriteBatch sb, Camera cam)
        {
            Character? localChar = Character.Controlled;
            if (localChar == null || localChar.Removed || localChar.IsDead) { return; }
            if (localChar.ViewTarget is not Item viewItem || viewItem.Removed || viewItem.ParentInventory != null) { return; }
            // Keep vanilla weapon turrets' periscope sights clean & uncluttered (traversal stop fan is only for legacy standalone shield turrets)
            if (ShieldStateStore.IsTurretShieldAddon(viewItem)) { return; }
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
                float slewedFacingDeg = ResolveVisualTurretFacingDeg(state, mountCenterDeg, mountSweepDeg, effectiveArcDeg);
                ShieldMath.ResolveTurretArc(
                    slewedFacingDeg,
                    mountCenterDeg,
                    mountSweepDeg,
                    effectiveArcDeg,
                    out visualFacingDeg,
                    out effectiveArcDeg);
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

            Color guideCyan = GradeAtmosphericColor(vtDef.ShieldColor);
            Color stopAmber = TacticalAmber;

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
                ? GetTurretBarrelMuzzleDistPx(isLargeBarrel, viewItem.Scale)
                : (isLarge ? 22f : 18f);
            float facingDrawRad = -visualFacingDeg * ShieldMath.DegToRad;
            Vector2 facingDirDraw = new Vector2(MathF.Cos(facingDrawRad), MathF.Sin(facingDrawRad));
            Vector2 sightOriginDraw = isTurretHardpoint
                ? WorldToDraw(GetTurretBarrelPivotWorldPos(viewItem, isLargeBarrel))
                : turretDraw;
            Vector2 sightStart = sightOriginDraw + facingDirDraw * barrelLen;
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

                Color emerald = GetTacticalReadyTint();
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

                Color outlineCol = WithAdditiveAlpha(emerald, 0.72f * pulse);
                ShapeExtensions.DrawLine(sb, c0, c1, outlineCol, 2.2f);
                ShapeExtensions.DrawLine(sb, c1, c2, outlineCol, 2.2f);
                ShapeExtensions.DrawLine(sb, c2, c3, outlineCol, 2.2f);
                ShapeExtensions.DrawLine(sb, c3, c0, outlineCol, 2.2f);

                // Center anchor crosshair + outward normal arrow tick
                Color reticleCol = WithAdditiveAlpha(emerald, 0.82f * pulse);
                ShapeExtensions.DrawLine(sb, snapDraw - tangentDraw * 9f, snapDraw + tangentDraw * 9f, reticleCol, 1.8f);
                ShapeExtensions.DrawLine(sb, snapDraw - normalDraw * 9f, snapDraw + normalDraw * 14f, reticleCol, 1.8f);

                // 2. Leader tick & flush clamp bar on the exact solid outer hull body face
                float centerOffsetPx = ExteriorMountPatches.ComputeMountCenterOffsetPx(podHalfH);
                Vector2 hullFaceDraw = placement.HullFaceWorldPos != Vector2.Zero
                    ? WorldToDraw(placement.HullFaceWorldPos)
                    : (snapDraw - normalDraw * centerOffsetPx);
                Color clampCol = WithAdditiveAlpha(emerald, 0.64f * pulse);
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
                    WithAdditiveAlpha(emerald, 0.50f * pulse),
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
                ShapeExtensions.DrawLine(sb, rimCenter - tangentDraw * 9f, rimCenter + tangentDraw * 9f, WithAdditiveAlpha(emerald, 0.62f * pulse), 2.0f);
                ShapeExtensions.DrawLine(sb, rimCenter, rimCenter + normalDraw * 12f, WithAdditiveAlpha(emerald, 0.62f * pulse), 2.0f);
            }
            else
            {
                Vector2 blockedWorldPos =
                    (placement.Reason == ExteriorMountPatches.ExteriorMountBlockReason.BlockedByOverlap ||
                     placement.Reason == ExteriorMountPatches.ExteriorMountBlockReason.LimitReached) &&
                    placement.SnapWorldPos != Vector2.Zero &&
                    float.IsFinite(placement.SnapWorldPos.X) &&
                    float.IsFinite(placement.SnapWorldPos.Y)
                        ? placement.SnapWorldPos
                        : attachWorldPos;

                if (!IsBoundsNearWorldView(blockedWorldPos, 80f, 80f, cam.WorldView))
                {
                    return;
                }

                // Blocked placement indicator (crimson/vermilion for hostile hull or sub cap limit; amber/gold for overlap, inside-hull, or out-of-range)
                Color blockedCol =
                    (placement.Reason == ExteriorMountPatches.ExteriorMountBlockReason.HostileTeam ||
                     placement.Reason == ExteriorMountPatches.ExteriorMountBlockReason.LimitReached)
                        ? GetTacticalBlockedTint()
                        : GetTacticalWarnTint();
                Vector2 pt = WorldToDraw(blockedWorldPos);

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

        // ---- Hardlight Breach-Seal Painterly Containment Fields Over Open Gaps ----

        private void DrawBreachSeals(SpriteBatch sb, Camera cam, double now)
        {
            var seals = ShieldStateStore.ActiveBreachSeals;
            if (seals.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            float pulse = 0.84f + 0.16f * (0.5f + 0.5f * MathF.Sin((float)(now * 4.2)));
            _projectingSealIds.Clear();

            // Single source of truth: render containment fields strictly for gaps actively assigned in SubmarineShieldManager.SealedGaps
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

                    HardlightPalette pal = ApplyBaroHardlightPalette(seal, item.ID, now);
                    float alpha = Math.Clamp((0.76f + pal.HitBoost * 0.22f) * pulse * pal.AlphaMult, 0.20f, 1.0f);
                    Vector2 emitterDraw = WorldToDraw(item.DrawPosition);

                    DrawBreachContainmentField(sb, emitterDraw, gap, in pal, alpha, now);
                }
            }

            // Draw feathered Traffic-Light bezel status halo on mounted ON/Fault Breach-Seal units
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
                    ? (0.64f + 0.36f * (0.5f + 0.5f * MathF.Sin((float)(now * Math.Max(1.0f, vis.PulseFrequency * 2.2f)))))
                    : 1.0f;
                float ringR = vis.Kind == ShieldMath.BreachSealVisualKind.Sealing || vis.Kind == ShieldMath.BreachSealVisualKind.SealingAtCap
                    ? (16f + 3.2f * ringPulse)
                    : 15.5f;
                float halfW = vis.Kind == ShieldMath.BreachSealVisualKind.Sealing || vis.Kind == ShieldMath.BreachSealVisualKind.SealingAtCap
                    ? 2.2f
                    : 1.6f;
                float ringAlpha = Math.Clamp(vis.BezelRingAlpha * ringPulse, 0.16f, 0.88f);
                Color ringTint = GradeAtmosphericColor(vis.BezelRingColor);
                Color ringCore = Color.Lerp(ringTint, new Color(236, 248, 250, 255), 0.55f);

                DrawCircularTaperedRingRibbon(
                    sb,
                    WorldToDraw(emitterWorld),
                    ringR,
                    segments: 24,
                    outerTint: ringTint,
                    coreTint: ringCore,
                    outerAlpha: ringAlpha,
                    coreAlpha: ringAlpha * 0.65f,
                    halfWidthPx: halfW,
                    layerDepth: 0.044f);
            }
        }

        private void DrawBreachContainmentField(
            SpriteBatch sb,
            Vector2 emitterDraw,
            Gap gap,
            in HardlightPalette pal,
            float alpha,
            double now)
        {
            float w = Math.Max(18f, gap.Rect.Width);
            float h = Math.Max(18f, gap.Rect.Height);
            Vector2 centerDraw = WorldToDraw(gap.DrawPosition);
            Vector2 tl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y - h * 0.5f);
            Vector2 tr = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y - h * 0.5f);
            Vector2 bl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y + h * 0.5f);
            Vector2 br = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y + h * 0.5f);

            Texture2D? whiteTex = GUI.WhiteTexture;

            // 1. Soft atmospheric outer haze spilling gently across the torn hull margins
            DrawFeatheredRectVeil(sb, tl, tr, bl, br, pal.OuterHazeRgb, alpha * 0.22f, featherPx: 9f, ensureCwWinding: false, layerDepth: 0.058f);

            // 2. Dual counter-scrolling marbled hardlight_field.png pressurized containment membrane
            Texture2D? fieldTex = ResolveHardlightFieldTexture();
            if (fieldTex != null)
            {
                float invTile = 1f / 96f;
                float u0 = 0f;
                float u1 = w * invTile;
                float v0 = 0f;
                float v1 = h * invTile;

                float scrollA = (float)(now * 0.085);
                Color layerACol = WithAdditiveAlpha(pal.BodyPlasmaRgb, alpha * 0.46f);
                EmitQuadUv(
                    0, tl, tr, bl, br,
                    layerACol, layerACol, layerACol, layerACol,
                    new Vector2(u0 + scrollA, v0),
                    new Vector2(u1 + scrollA, v0),
                    new Vector2(u0 + scrollA, v1),
                    new Vector2(u1 + scrollA, v1),
                    ensureCwWinding: false);
                sb.Draw(fieldTex, _meshVerts, 0.055f, 1);

                float scrollB = -(float)(now * 0.055);
                Color layerBCol = WithAdditiveAlpha(Color.Lerp(pal.BodyPlasmaRgb, pal.CrestHotRgb, 0.26f), alpha * 0.22f);
                EmitQuadUv(
                    0, tl, tr, bl, br,
                    layerBCol, layerBCol, layerBCol, layerBCol,
                    new Vector2(u0 + 0.37f, v0 + scrollB),
                    new Vector2(u1 + 0.37f, v0 + scrollB),
                    new Vector2(u0 + 0.37f, v1 + scrollB),
                    new Vector2(u1 + 0.37f, v1 + scrollB),
                    ensureCwWinding: false);
                sb.Draw(fieldTex, _meshVerts, 0.054f, 1);
            }

            // 3. Subtle low-alpha weathered structural hex micro-weave under pressure (never loud neon)
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float hexAlpha = Math.Clamp((0.06f + pal.HitBoost * 0.14f) * alpha, 0f, 0.24f);
                if (hexAlpha > 0.005f)
                {
                    float invHex = 1f / 84f;
                    float hScroll = (float)(now * 0.03);
                    Color hexCol = WithAdditiveAlpha(pal.BodyPlasmaRgb, hexAlpha);
                    EmitQuadUv(
                        0, tl, tr, bl, br,
                        hexCol, hexCol, hexCol, hexCol,
                        new Vector2(hScroll, 0f),
                        new Vector2(w * invHex + hScroll, 0f),
                        new Vector2(hScroll, h * invHex),
                        new Vector2(w * invHex + hScroll, h * invHex),
                        ensureCwWinding: false);
                    sb.Draw(hexTex, _meshVerts, 0.053f, 1);
                }
            }

            // 4. Feathered perimeter hull-clamp rails + sparse atmospheric containment ribs + projector cone (ZERO DrawLine!)
            if (whiteTex != null)
            {
                float railAlpha = Math.Clamp(alpha * 0.62f, 0.14f, 0.84f);
                float coreAlpha = Math.Clamp(alpha * 0.56f, 0.10f, 0.80f);

                DrawFeatheredEmitterCone(sb, whiteTex, tl, tr, 3.2f, 3.2f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, railAlpha, railAlpha, 0.050f);
                DrawFeatheredEmitterCone(sb, whiteTex, tr, br, 3.2f, 3.2f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, railAlpha, railAlpha, 0.050f);
                DrawFeatheredEmitterCone(sb, whiteTex, br, bl, 3.2f, 3.2f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, railAlpha, railAlpha, 0.050f);
                DrawFeatheredEmitterCone(sb, whiteTex, bl, tl, 3.2f, 3.2f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, railAlpha, railAlpha, 0.050f);

                DrawFeatheredEmitterCone(sb, whiteTex, tl, tr, 1.15f, 1.15f, pal.CrestHotRgb, pal.CrestHotRgb, coreAlpha, coreAlpha, 0.048f);
                DrawFeatheredEmitterCone(sb, whiteTex, tr, br, 1.15f, 1.15f, pal.CrestHotRgb, pal.CrestHotRgb, coreAlpha, coreAlpha, 0.048f);
                DrawFeatheredEmitterCone(sb, whiteTex, br, bl, 1.15f, 1.15f, pal.CrestHotRgb, pal.CrestHotRgb, coreAlpha, coreAlpha, 0.048f);
                DrawFeatheredEmitterCone(sb, whiteTex, bl, tl, 1.15f, 1.15f, pal.CrestHotRgb, pal.CrestHotRgb, coreAlpha, coreAlpha, 0.048f);

                // Sparse soft harmonic containment ribs spanning across the breach + central spine
                float longSpan = MathF.Max(w, h);
                int ribs = Math.Clamp((int)(longSpan / 36f), 1, 5);
                for (int r = 1; r <= ribs; r++)
                {
                    float frac = (float)r / (ribs + 1);
                    float ribWave = 0.72f + 0.28f * (0.5f + 0.5f * MathF.Sin((float)(now * 5.0 - frac * 4.5f)));
                    float ribOuterA = alpha * 0.24f * ribWave;
                    float ribCoreA = alpha * 0.34f * ribWave;

                    Vector2 a, b;
                    if (w >= h)
                    {
                        float x = MathHelper.Lerp(tl.X, tr.X, frac);
                        a = new Vector2(x, tl.Y);
                        b = new Vector2(x, bl.Y);
                    }
                    else
                    {
                        float y = MathHelper.Lerp(tl.Y, bl.Y, frac);
                        a = new Vector2(tl.X, y);
                        b = new Vector2(tr.X, y);
                    }

                    DrawFeatheredEmitterCone(sb, whiteTex, a, b, 4.2f, 4.2f, pal.OuterHazeRgb, pal.OuterHazeRgb, ribOuterA, ribOuterA, 0.051f);
                    DrawFeatheredEmitterCone(sb, whiteTex, a, b, 1.3f, 1.3f, pal.CrestHotRgb, pal.CrestHotRgb, ribCoreA, ribCoreA, 0.049f);
                }

                // Soft central pressure-spine along the breach long axis
                Vector2 midA = w >= h ? new Vector2(tl.X, centerDraw.Y) : new Vector2(centerDraw.X, tl.Y);
                Vector2 midB = w >= h ? new Vector2(tr.X, centerDraw.Y) : new Vector2(centerDraw.X, bl.Y);
                DrawFeatheredEmitterCone(sb, whiteTex, midA, midB, 2.8f, 2.8f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, alpha * 0.30f, alpha * 0.30f, 0.050f);
                DrawFeatheredEmitterCone(sb, whiteTex, midA, midB, 1.0f, 1.0f, pal.CrestHotRgb, pal.CrestHotRgb, alpha * 0.38f, alpha * 0.38f, 0.049f);

                // Feathered projector beam cone tethering the wall emitter unit to the sealed breach
                float endHalfW = Math.Clamp(MathF.Min(w, h) * 0.30f, 7f, 22f);
                DrawFeatheredEmitterCone(sb, whiteTex, emitterDraw, centerDraw, 2.4f, endHalfW, pal.OuterHazeRgb, pal.OuterHazeRgb, alpha * 0.16f, alpha * 0.04f, 0.052f);
                DrawFeatheredEmitterCone(sb, whiteTex, emitterDraw, centerDraw, 0.9f, 2.2f, pal.BodyPlasmaRgb, pal.BodyPlasmaRgb, alpha * 0.24f, alpha * 0.07f, 0.049f);
            }

            // 5. Soft anchor bloom at the breach center & emitter lens
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float nodeScale = 0.18f + 0.03f * MathF.Sin((float)(now * 5.0));
                sb.Draw(atlasTex, centerDraw, RectGlowFlare, WithAdditiveAlpha(pal.BodyPlasmaRgb, alpha * 0.32f), 0f, AtlasFxOrigin, nodeScale, SpriteEffects.None, 0.045f);
            }
        }

        // ---- Sanctuary Deployable Dome (Painterly Sea-Emerald Hardlight Dome + Feathered Pulse Ribbon) ----

        private void DrawSanctuaryDomes(SpriteBatch sb, Camera cam, double now)
        {
            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            const int rimSegs = 48;
            Span<Vector2> pts = stackalloc Vector2[rimSegs + 1];
            Span<Vector2> norms = stackalloc Vector2[rimSegs + 1];
            Span<float> bearings = stackalloc float[rimSegs + 1];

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
                ushort itemId = item.ID;
                HardlightPalette pal = ApplyBaroHardlightPalette(state, itemId, now);
                if (pal.AlphaMult <= 0.02f) { continue; }

                float breath = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * 2.1)));

                // 1. Painterly marbled hardlight_field.png translucent dome interior fill
                Texture2D? fieldTex = ResolveHardlightFieldTexture();
                if (fieldTex != null)
                {
                    float fillAlpha = Math.Clamp((0.18f * breath + pal.HitBoost * 0.20f) * pal.AlphaMult, 0.05f, 0.48f);
                    DrawFieldDisc(
                        sb,
                        fieldTex,
                        centerDraw,
                        radius,
                        segments: 40,
                        centerColor: WithAdditiveAlpha(pal.OuterHazeRgb, fillAlpha * 0.24f),
                        rimColor: WithAdditiveAlpha(pal.BodyPlasmaRgb, fillAlpha * 0.78f),
                        uvScroll: (float)(now * 0.045),
                        invTile: 1f / 128f,
                        ensureCwWinding: false,
                        layerDepth: 0.062f);
                }

                // 2. Unified Barotrauma-Native Hardlight Dome Rim (outer haze + hardlight_field + hit-only hex + dual tapered crest)
                SampleCircularLoopDraw(centerDraw, radius, pts, norms, bearings);

                float rimAlpha = Math.Clamp((0.54f * breath + pal.HitBoost * 0.28f) * pal.AlphaMult, 0.14f, 0.92f);
                DrawThreeStopHardlightContour(
                    sb,
                    pts,
                    norms,
                    bearings,
                    ReadOnlySpan<float>.Empty,
                    isClosedLoop: true,
                    uvOriginDraw: centerDraw,
                    innerNormalOffset: -22f,
                    outerFeather: 16f,
                    fieldOuterFeatherScale: 0.82f,
                    endpointFeatherFrac: 0f,
                    in pal,
                    hazeBasePeak: Math.Clamp((0.16f * breath + pal.HitBoost * 0.18f) * pal.AlphaMult, 0.04f, 0.56f),
                    hazeLobeBoost: 0.28f * pal.AlphaMult,
                    fieldBasePeak: Math.Clamp((0.34f * breath + pal.HitBoost * 0.22f) * pal.AlphaMult, 0.06f, 0.78f),
                    fieldLobeBoost: 0.36f * pal.AlphaMult,
                    hexHitLobeBoost: 0.20f * pal.AlphaMult,
                    crestBaseAlpha: rimAlpha,
                    crestLobeBoost: 0.38f * pal.AlphaMult,
                    crestHalfWidthPx: 2.8f,
                    hitCrestWidthBoostPx: 1.6f,
                    impactAngleDeg: state.LastImpactAngleDeg,
                    impactHalfSpanDeg: 45f,
                    uScroll: (float)(now * 0.055),
                    vScroll: (float)(now * 0.022),
                    invTile: 1f / 128f,
                    itemId: itemId,
                    now: now,
                    hazeDepth: 0.058f,
                    fieldDepth: 0.055f,
                    hexHitDepth: 0.052f,
                    crestOuterDepth: 0.048f,
                    crestInnerDepth: 0.046f);

                // 3. Soft feathered animated outward pulse ribbon (replaces raw polygonal DrawEllipseOutline)
                float pulseT = (float)((now * 0.55) % 1.0);
                float pulseR = radius * (0.28f + 0.72f * pulseT);
                float pulseA = (1.0f - pulseT) * (1.0f - pulseT * 0.35f) * 0.44f * pal.AlphaMult;
                DrawCircularTaperedRingRibbon(
                    sb,
                    centerDraw,
                    pulseR,
                    segments: 40,
                    outerTint: pal.BodyPlasmaRgb,
                    coreTint: pal.CrestHotRgb,
                    outerAlpha: pulseA,
                    coreAlpha: pulseA * 0.65f,
                    halfWidthPx: MathHelper.Lerp(3.0f, 1.4f, pulseT),
                    layerDepth: 0.049f);

                // 4. Pylon core atmospheric double-bloom flare
                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float s = 0.48f + 0.07f * MathF.Sin((float)(now * 4.0));
                    sb.Draw(atlasTex, centerDraw, RectGlowFlare, WithAdditiveAlpha(pal.BodyPlasmaRgb, rimAlpha * 0.62f), 0f, AtlasFxOrigin, s, SpriteEffects.None, 0.044f);
                    sb.Draw(atlasTex, centerDraw, RectGlowFlare, WithAdditiveAlpha(pal.CrestHotRgb, rimAlpha * 0.70f), 0f, AtlasFxOrigin, s * 0.45f, SpriteEffects.None, 0.043f);
                }
            }
        }
    }
}

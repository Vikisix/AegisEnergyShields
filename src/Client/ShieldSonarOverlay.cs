using System;
using System.Collections.Generic;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Renders tactical color-coded shield sector arcs &amp; 360-degree status rings on submarine
    /// <c>navterminal</c> / <c>sonarmonitor</c> screens via a Harmony Postfix on <see cref="Sonar.DrawSonar"/>,
    /// and updates the controlled character's world-space personal shield HUD bar via
    /// <see cref="Character.UpdateHUDProgressBar"/> with smooth out-of-combat fadeout at 100%.
    /// </summary>
    public sealed class ShieldSonarOverlay
    {
        public static ShieldSonarOverlay? Instance { get; private set; }

        private const double FullChargeFadeDelaySec = 2.5;
        private const double RecentHitHoldSec = 3.5;
        private const float PruneIntervalSec = 5.0f;

        private readonly Dictionary<ushort, float> _lastObservedCharge = new Dictionary<ushort, float>();
        private readonly Dictionary<ushort, double> _lastHudActivityTime = new Dictionary<ushort, double>();
        private readonly List<ShieldRuntimeState> _hudScratch = new List<ShieldRuntimeState>(4);
        private readonly List<ushort> _staleIdsScratch = new List<ushort>(8);

        private float _pruneAccum;
        private bool _hadActiveOverheadBars;
        private bool _initialized;

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            RegisterPatches(harmony);

            ShieldEventHub.OnClientTick += TickHudProgressBars;
            ShieldEventHub.OnRoundStarted += HandleRoundReset;
            ShieldEventHub.OnRoundEnded += HandleRoundReset;
        }

        public void OnLoadCompleted()
        {
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnClientTick -= TickHudProgressBars;
            ShieldEventHub.OnRoundStarted -= HandleRoundReset;
            ShieldEventHub.OnRoundEnded -= HandleRoundReset;

            HandleRoundReset();
            ClientShieldDrawUtils.ResetLogThrottle();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundReset()
        {
            _lastObservedCharge.Clear();
            _lastHudActivityTime.Clear();
            _hudScratch.Clear();
            _staleIdsScratch.Clear();
            _pruneAccum = 0f;
            _hadActiveOverheadBars = false;
        }

        // ---- Harmony Patch Registration ----

        internal static void RegisterPatches(Harmony harmony)
        {
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Sonar), "DrawSonar", new[] { typeof(SpriteBatch), typeof(Rectangle) }),
                typeof(ShieldSonarOverlay),
                "ShieldSonarOverlay: Failed to locate Sonar.DrawSonar(SpriteBatch, Rectangle).",
                postfix: nameof(DrawSonarPostfix));
        }

        // ---- Sonar Tactical Shield Overlay ----

        private static void DrawSonarPostfix(Sonar __instance, SpriteBatch spriteBatch, Rectangle rect)
        {
            if (Instance == null || !ShieldDefinitions.Settings.ShowSonarOverlay) { return; }
            if (__instance == null || spriteBatch == null) { return; }
            if (ShieldStateStore.ActiveSubShields.Count == 0) { return; }

            Item? sonarItem = __instance.Item;
            if (sonarItem == null || sonarItem.Removed || sonarItem.Condition <= 0f || sonarItem.ParentInventory != null) { return; }

            // Skip handheld / mineral sonar modes (only draw on submarine-mounted navterminal / sonarmonitor displays)
            if (__instance.DetectSubmarineWalls) { return; }

            Submarine? ownSub = sonarItem.Submarine;
            if (ownSub == null || ownSub.Removed) { return; }

            // Require powered sonar display and active transducer signal when UseTransducers is enabled
            if (__instance.MinVoltage > 0f && __instance.Voltage < __instance.MinVoltage) { return; }
            if (__instance.DisplayRadius <= 8f || __instance.DisplayScale <= 1e-5f) { return; }

            if (__instance.UseTransducers)
            {
                float maxSignal = 0f;
                var transducers = __instance.connectedTransducers;
                if (transducers != null)
                {
                    for (int i = 0; i < transducers.Count; i++)
                    {
                        maxSignal = Math.Max(maxSignal, transducers[i].SignalStrength);
                    }
                }
                if (maxSignal <= 0f) { return; }
            }

            try
            {
                DrawSubmarineShieldOverlayOnSonar(__instance, spriteBatch, ownSub);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError("ShieldSonarOverlay.DrawSonar", "ShieldSonarOverlay.DrawSonar error", ex);
            }
        }

        private static void DrawSubmarineShieldOverlayOnSonar(Sonar sonar, SpriteBatch sb, Submarine ownSub)
        {
            float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            if (!ShieldMath.TryGetSubmarineRoundedBox(ownSub, padPx, out ShieldMath.SubmarineEnvelope worldEnv, useDrawPosition: true))
            {
                return;
            }

            Vector2 transducerPos = sonar.GetTransducerPos() + sonar.DisplayOffset;
            Vector2 relWorld = worldEnv.Center - transducerPos;
            Vector2 discCenter = sonar.center;
            float discRadius = Math.Max(8f, sonar.DisplayRadius - 2f);
            float scale = sonar.DisplayScale;
            Vector2 subScreenPos = discCenter + new Vector2(relWorld.X, -relWorld.Y) * scale;

            // Keep exact 1:1 sonar display scale even at 3x-4x zoom; clip segments/bands cleanly to the sonar disc bezel
            float sonarHalfW = Math.Max(14f, worldEnv.HalfW * scale);
            float sonarHalfH = Math.Max(10f, worldEnv.HalfH * scale);
            float cornerScale = worldEnv.HalfH > 1f ? (sonarHalfH / worldEnv.HalfH) : scale;
            float sonarCornerR = Math.Clamp(worldEnv.CornerR * cornerScale, 2f, Math.Min(sonarHalfW, sonarHalfH) * 0.99f);
            var sonarEnv = new ShieldMath.SubmarineEnvelope(Vector2.Zero, sonarHalfW, sonarHalfH, sonarCornerR);

            // Skip only if the entire shield contour + turret umbrella reach lies outside the circular sonar disc
            float maxExtent = Math.Max(sonarHalfW, sonarHalfH) + Math.Max(28f, 520f * scale);
            if (Vector2.Distance(subScreenPos, discCenter) > discRadius + maxExtent)
            {
                return;
            }

            var subShields = ShieldStateStore.ActiveSubShields;
            double now = Timing.TotalTime;
            int core360StackIndex = 0;
            bool colorblindSafe = ShieldDefinitions.Settings.ColorblindSafeMode;

            // Smoothly attenuate sonar shield overlay at far zoomed-out scales so multi-emitter subs
            // never obscure nearby sonar contacts around the center of the display.
            float zoomAtten = Math.Clamp((scale - 0.010f) / 0.028f, 0.54f, 1.0f);
            float minTurretSonarR = scale < 0.028f ? 7.5f : 10f;

            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.ParentInventory != null || item.Submarine != ownSub) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled || ClientShieldDrawUtils.IsDetachedAttachable(item)) { continue; }

                bool operational = state.IsOperational;
                bool rebooting = !operational && (state.IsCollapsed || state.IsEmpDisrupted);
                if (!operational && !rebooting) { continue; }

                float pct = state.NormalizedCharge;
                Color baseCol;
                float alpha;

                if (rebooting)
                {
                    float blink = 0.25f + 0.50f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0));
                    baseCol = state.IsEmpDisrupted ? ShieldWorldRenderer.GetEmpTint() : ShieldWorldRenderer.GetCollapseTint();
                    alpha = blink * 0.75f * zoomAtten;
                }
                else
                {
                    baseCol = ShieldWorldRenderer.GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
                    alpha = Math.Clamp((0.72f + hitBoost * 0.28f) * alphaMult * zoomAtten, 0.20f, 1.0f);
                }

                bool dashedStateOutline = rebooting || (colorblindSafe && pct < 0.40f);
                bool isFocusedCore = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    SubmarineShieldManager.GetTurretMountLimits(
                        state,
                        out float mountCenterDeg,
                        out float mountSweepDeg,
                        out float effectiveArcDeg,
                        out float localRadiusPx);

                    Turret? weaponTurret = state.IsTurretAddon ? item.GetComponent<Turret>() : null;
                    Vector2 turretWorldPos = weaponTurret != null
                        ? new Vector2(weaponTurret.GetDrawPos().X, -weaponTurret.GetDrawPos().Y)
                        : item.DrawPosition;
                    Vector2 relTurretWorld = turretWorldPos - transducerPos;
                    Vector2 turretScreenPos = discCenter + new Vector2(relTurretWorld.X, -relTurretWorld.Y) * scale;
                    float sonarR = Math.Max(minTurretSonarR, localRadiusPx * scale);

                    if (Vector2.Distance(turretScreenPos, discCenter) > discRadius + sonarR + 12f)
                    {
                        continue;
                    }

                    float bandThick = Math.Clamp(sonarR * 0.14f, 3.5f, 6.5f);
                    float innerR = Math.Max(4f, sonarR - bandThick);
                    float desiredFacingDeg;
                    if (weaponTurret != null)
                    {
                        desiredFacingDeg = -MathHelper.ToDegrees(weaponTurret.BarrelRotation);
                    }
                    else if (state.ShieldDef.SupportsSteering)
                    {
                        desiredFacingDeg = state.FacingAngleDeg;
                    }
                    else
                    {
                        desiredFacingDeg = mountCenterDeg;
                    }

                    ShieldMath.ResolveTurretArc(
                        desiredFacingDeg,
                        mountCenterDeg,
                        mountSweepDeg,
                        effectiveArcDeg,
                        out float facingDeg,
                        out float arcDeg);
                    if (arcDeg <= 0.5f)
                    {
                        continue;
                    }
                    arcDeg = Math.Clamp(arcDeg, 1f, 359f);

                    // Subtle dashed legal turret sweep reference arc + physical stop ticks (steerable turrets only)
                    if (state.ShieldDef.SupportsSteering && mountSweepDeg < 359f)
                    {
                        ClientShieldDrawUtils.DrawEllipticalArcOutline(
                            sb, turretScreenPos, sonarR, sonarR, mountCenterDeg, mountSweepDeg, 24,
                            baseCol * (alpha * 0.16f), 1.0f, dashed: true, useGuiLine: false, discCenter, discRadius);
                        float minStopDeg = mountCenterDeg - mountSweepDeg * 0.5f;
                        float maxStopDeg = mountCenterDeg + mountSweepDeg * 0.5f;
                        float stopInnerR = Math.Max(3f, innerR - 1f);
                        ClientShieldDrawUtils.DrawClippedLine(
                            sb, discCenter, discRadius,
                            ClientShieldDrawUtils.SampleUiEllipsePoint(turretScreenPos, stopInnerR, stopInnerR, minStopDeg),
                            ClientShieldDrawUtils.SampleUiEllipsePoint(turretScreenPos, sonarR + 2f, sonarR + 2f, minStopDeg),
                            baseCol * (alpha * 0.24f), 1.0f);
                        ClientShieldDrawUtils.DrawClippedLine(
                            sb, discCenter, discRadius,
                            ClientShieldDrawUtils.SampleUiEllipsePoint(turretScreenPos, stopInnerR, stopInnerR, maxStopDeg),
                            ClientShieldDrawUtils.SampleUiEllipsePoint(turretScreenPos, sonarR + 2f, sonarR + 2f, maxStopDeg),
                            baseCol * (alpha * 0.24f), 1.0f);
                    }

                    // Small glowing turret mount dot (when mount lies inside the sonar disc)
                    if (GUI.WhiteTexture != null && Vector2.DistanceSquared(turretScreenPos, discCenter) <= discRadius * discRadius)
                    {
                        sb.Draw(GUI.WhiteTexture, turretScreenPos, null, baseCol * (alpha * 0.90f), 0f, new Vector2(0.5f, 0.5f), 4.0f, SpriteEffects.None, 0.014f);
                    }

                    // Turret-anchored local backing band
                    ClientShieldDrawUtils.DrawEllipticalArcBand(
                        sb, turretScreenPos, innerR, innerR, sonarR, sonarR, facingDeg, arcDeg, 24,
                        baseCol * (alpha * 0.24f), 0.02f, discCenter, discRadius);

                    // Charge-proportional active sector fill centered on facingDeg
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(2.5f, arcDeg * pct);
                        ClientShieldDrawUtils.DrawEllipticalArcBand(
                            sb, turretScreenPos, innerR, innerR, sonarR, sonarR, facingDeg, fillArcDeg, 24,
                            baseCol * (alpha * 0.86f), 0.015f, discCenter, discRadius);
                    }

                    // Crisp outer rim + radial boundary ticks & center facing pointer
                    ClientShieldDrawUtils.DrawEllipticalArcOutline(
                        sb, turretScreenPos, sonarR, sonarR, facingDeg, arcDeg, 24,
                        baseCol * (alpha * 0.92f), 1.5f, dashed: dashedStateOutline, useGuiLine: false, discCenter, discRadius);
                    ClientShieldDrawUtils.DrawEllipticalSectorTicks(
                        sb, turretScreenPos, innerR - 1.5f, innerR - 1.5f, sonarR + 2.5f, sonarR + 2.5f, facingDeg, arcDeg,
                        baseCol * alpha, endThickness: 1.5f, midThickness: 1.8f, useGuiLine: false, discCenter, discRadius);
                }
                else if (isFocusedCore)
                {
                    // Concentrated 30-deg Focus Mode hull-conformal rounded-box wedge on a 360-capable core
                    float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                    float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);

                    // Faint 360-deg conformal reference contour showing flanks are unshielded while focused
                    DrawSonarRoundedBoxOutline(sb, discCenter, discRadius, subScreenPos, in sonarEnv, 0f, 48, baseCol * (alpha * 0.18f), 1.0f);

                    // Conformal backing + concentrated charge fill wedge
                    DrawSonarRoundedBoxArcBand(sb, discCenter, discRadius, subScreenPos, in sonarEnv, -6.0f, 1.5f, facingDeg, arcDeg, 28, baseCol * (alpha * 0.28f), 0.022f);
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(2.5f, arcDeg * pct);
                        DrawSonarRoundedBoxArcBand(sb, discCenter, discRadius, subScreenPos, in sonarEnv, -6.0f, 1.5f, facingDeg, fillArcDeg, 28, baseCol * (alpha * 0.92f), 0.016f);
                    }

                    DrawSonarRoundedBoxArcOutline(sb, discCenter, discRadius, subScreenPos, in sonarEnv, 1.5f, facingDeg, arcDeg, 28, baseCol * alpha, 1.8f, dashed: dashedStateOutline);
                    DrawSonarRoundedBoxSectorTicks(sb, discCenter, discRadius, subScreenPos, in sonarEnv, -8.0f, 4.5f, facingDeg, arcDeg, baseCol * alpha);
                }
                else
                {
                    // 360-deg hull-conformal rounded-box Base (Aegis-360) or Heavy (Aegis-720) Shield Core.
                    // Offset each additional active 360° core inward by -5.5 px so stacked Base + Heavy cores remain distinct.
                    float stackOffset = core360StackIndex * -5.5f;
                    core360StackIndex++;
                    float outerOff = ClampSonarInnerOffset(in sonarEnv, stackOffset);
                    float innerOff = ClampSonarInnerOffset(in sonarEnv, stackOffset - 4.5f);

                    // Dim full 360-deg conformal track ring
                    if (innerOff < outerOff - 0.5f)
                    {
                        DrawSonarRoundedBoxArcBand(sb, discCenter, discRadius, subScreenPos, in sonarEnv, innerOff, outerOff, 90f, 360f, 48, baseCol * (alpha * 0.22f), 0.025f);

                        // Charge-proportional conformal arc centered at dorsal 90°
                        if (operational && pct > 0.01f)
                        {
                            float fillDeg = 360f * Math.Clamp(pct, 0.02f, 1f);
                            DrawSonarRoundedBoxArcBand(sb, discCenter, discRadius, subScreenPos, in sonarEnv, innerOff, outerOff, 90f, fillDeg, 48, baseCol * (alpha * 0.78f), 0.02f);
                        }
                    }

                    DrawSonarRoundedBoxOutline(sb, discCenter, discRadius, subScreenPos, in sonarEnv, outerOff, 48, baseCol * (alpha * 0.88f), 1.4f, dashed: dashedStateOutline);
                }
            }
        }

        internal static bool ClipSegmentToDisc(
            Vector2 discCenter,
            float discRadius,
            Vector2 p0,
            Vector2 p1,
            out Vector2 c0,
            out Vector2 c1) =>
            ClientShieldDrawUtils.ClipSegmentToDisc(discCenter, discRadius, p0, p1, out c0, out c1);

        private static void SampleSonarRoundedBoxPointAndNormal(
            Vector2 center,
            in ShieldMath.SubmarineEnvelope sonarEnv,
            float worldBearingDeg,
            out Vector2 screenPt,
            out Vector2 screenOutNorm)
        {
            ShieldMath.SampleRoundedBoxAtBearing(in sonarEnv, worldBearingDeg, out Vector2 worldPt, out Vector2 worldNorm);
            screenPt = center + new Vector2(worldPt.X, -worldPt.Y);
            screenOutNorm = new Vector2(worldNorm.X, -worldNorm.Y);
        }

        internal static float ClampSonarInnerOffset(in ShieldMath.SubmarineEnvelope sonarEnv, float requestedInnerOffset)
        {
            if (!float.IsFinite(requestedInnerOffset)) { return 0f; }
            if (requestedInnerOffset >= 0f) { return requestedInnerOffset; }
            float maxInset = Math.Max(1.5f, Math.Min(sonarEnv.CornerR, Math.Min(sonarEnv.HalfW, sonarEnv.HalfH)) - 1.5f);
            return -Math.Min(-requestedInnerOffset, maxInset);
        }

        private static void DrawSonarRoundedBoxArcBand(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            in ShieldMath.SubmarineEnvelope sonarEnv,
            float innerOffsetPx,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float depth)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, ClientShieldDrawUtils.MaxUiArcSegments);
            float safeInner = ClampSonarInnerOffset(in sonarEnv, innerOffsetPx);
            float safeOuter = ClampSonarInnerOffset(in sonarEnv, outerOffsetPx);
            // Sweep world bearing DECREASING so draw-space (+Y down) traversal is CW (front-facing under CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, startDeg, out Vector2 p0, out Vector2 n0);
            Vector2 out0 = p0 + n0 * safeOuter;
            Vector2 in0 = p0 + n0 * safeInner;
            int quadCount = 0;
            var verts = ClientShieldDrawUtils.SharedArcVerts;

            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, nextDeg, out Vector2 p1, out Vector2 n1);
                Vector2 out1 = p1 + n1 * safeOuter;
                Vector2 in1 = p1 + n1 * safeInner;

                if (ClientShieldDrawUtils.TryClipQuadToDisc(
                        discCenter, discRadius,
                        out0, out1, in0, in1,
                        out Vector2 cOut0, out Vector2 cOut1, out Vector2 cIn0, out Vector2 cIn1))
                {
                    int q = quadCount * 4;
                    verts[q + 0] = new VertexPositionColorTexture(new Vector3(cOut0.X, cOut0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    verts[q + 1] = new VertexPositionColorTexture(new Vector3(cOut1.X, cOut1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    verts[q + 2] = new VertexPositionColorTexture(new Vector3(cIn0.X, cIn0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    verts[q + 3] = new VertexPositionColorTexture(new Vector3(cIn1.X, cIn1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    quadCount++;
                }

                out0 = out1;
                in0 = in1;
            }

            if (quadCount > 0)
            {
                sb.Draw(tex, verts, depth, quadCount);
            }
        }

        private static void DrawSonarRoundedBoxArcOutline(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            in ShieldMath.SubmarineEnvelope sonarEnv,
            float normalOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness,
            bool dashed = false)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;
            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, startDeg, out Vector2 p0, out Vector2 n0);
            Vector2 prev = p0 + n0 * normalOffsetPx;
            for (int i = 1; i <= segs; i++)
            {
                SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, startDeg + i * stepDeg, out Vector2 p1, out Vector2 n1);
                Vector2 cur = p1 + n1 * normalOffsetPx;
                if (!dashed || (i & 1) == 1)
                {
                    ClientShieldDrawUtils.DrawClippedLine(sb, discCenter, discRadius, prev, cur, color, thickness);
                }
                prev = cur;
            }
        }

        private static void DrawSonarRoundedBoxOutline(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            in ShieldMath.SubmarineEnvelope sonarEnv,
            float normalOffsetPx,
            int segments,
            Color color,
            float thickness,
            bool dashed = false)
        {
            DrawSonarRoundedBoxArcOutline(sb, discCenter, discRadius, center, in sonarEnv, normalOffsetPx, 0f, 360f, segments, color, thickness, dashed);
        }

        private static void DrawSonarRoundedBoxSectorTicks(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            in ShieldMath.SubmarineEnvelope sonarEnv,
            float innerOffsetPx,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            Color color)
        {
            float safeInner = ClampSonarInnerOffset(in sonarEnv, innerOffsetPx);
            float leftDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float rightDeg = facingDegWorld - arcWidthDeg * 0.5f;

            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, leftDeg, out Vector2 pL, out Vector2 nL);
            ClientShieldDrawUtils.DrawClippedLine(sb, discCenter, discRadius, pL + nL * safeInner, pL + nL * outerOffsetPx, color, 1.5f);

            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, rightDeg, out Vector2 pR, out Vector2 nR);
            ClientShieldDrawUtils.DrawClippedLine(sb, discCenter, discRadius, pR + nR * safeInner, pR + nR * outerOffsetPx, color, 1.5f);

            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, facingDegWorld, out Vector2 pM, out Vector2 nM);
            ClientShieldDrawUtils.DrawClippedLine(sb, discCenter, discRadius, pM + nM * outerOffsetPx, pM + nM * (outerOffsetPx + 4.5f), color, 1.8f);
        }

        // ---- Personal World-Space HUD Progress Bar (Character.UpdateHUDProgressBar) ----

        private void TickHudProgressBars(float dt)
        {
            if (dt > 0f)
            {
                _pruneAccum += dt;
                if (_pruneAccum >= PruneIntervalSec)
                {
                    _pruneAccum = 0f;
                    PruneStaleHudTracking();
                }
            }

            Character? controlled = Character.Controlled;
            if (controlled == null || controlled.Removed || controlled.IsDead || !controlled.IsHuman || controlled.Inventory == null)
            {
                return;
            }

            // Default OFF for authentic Barotrauma immersion; immediately remove any active bars when toggled off live.
            if (!ShieldDefinitions.Settings.ShowOverheadShieldBars)
            {
                if (_hadActiveOverheadBars)
                {
                    ClearActivePersonalOverheadBars(controlled);
                    _hadActiveOverheadBars = false;
                }
                return;
            }

            _hudScratch.Clear();
            CollectEquippedPersonalForHud(controlled, InvSlotType.OuterClothes, _hudScratch);
            CollectEquippedPersonalForHud(controlled, InvSlotType.Bag, _hudScratch);
            CollectEquippedPersonalForHud(controlled, InvSlotType.LeftHand, _hudScratch);
            CollectEquippedPersonalForHud(controlled, InvSlotType.RightHand, _hudScratch);
            CollectEquippedPersonalForHud(controlled, InvSlotType.LeftHandProsthetic, _hudScratch);
            CollectEquippedPersonalForHud(controlled, InvSlotType.RightHandProsthetic, _hudScratch);

            if (_hudScratch.Count == 0) { return; }

            double now = Timing.TotalTime;
            bool aimingNow = ShieldControlDispatcher.IsCharacterAiming(controlled);
            const int maxVisibleOverheadBars = 2;

            // Evaluate visibility & urgency first so multi-shield loadouts (up to 4 items) show at most
            // the 2 highest-urgency compact overhead bars instead of towering 154 px into ceilings/speech bubbles.
            int candidateCount = _hudScratch.Count;
            Span<int> candIndices = stackalloc int[Math.Min(8, candidateCount)];
            Span<int> candUrgency = stackalloc int[Math.Min(8, candidateCount)];
            int visibleCandCount = 0;

            for (int i = 0; i < candidateCount && visibleCandCount < candIndices.Length; i++)
            {
                var state = _hudScratch[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled || !state.HasPower) { continue; }

                ushort id = item.ID;
                float pct = state.NormalizedCharge;

                // First sighting on equip: record baseline charge WITHOUT triggering a false 2.5s activity bar!
                if (!_lastObservedCharge.TryGetValue(id, out float prevPct))
                {
                    _lastObservedCharge[id] = pct;
                }
                else if (Math.Abs(prevPct - pct) >= 0.004f)
                {
                    _lastObservedCharge[id] = pct;
                    _lastHudActivityTime[id] = now;
                }

                // Do not show overhead bar when an aim-activated directional shield is retracted at full charge
                bool aimProjecting = !state.ShieldDef.AutoActivateOnAim || aimingNow || state.IsAimProjecting;
                if (state.ShieldDef.AutoActivateOnAim && !aimProjecting && pct >= 0.995f && !state.IsCollapsed && !state.IsEmpDisrupted)
                {
                    continue;
                }

                bool recentlyHit = (now - state.LastHitTime) < RecentHitHoldSec;
                bool recentlyChanged = _lastHudActivityTime.TryGetValue(id, out double lastAct) && (now - lastAct) < FullChargeFadeDelaySec;
                bool phaseReady = state.ShieldDef.PhaseDischargeRadiusPx > 0f && state.PhaseCharge >= 35f;

                // Show while damaged, recharging, collapsed, EMP-disrupted, phase-ready, or shortly after combat;
                // Stop updating at 100% out of combat so Barotrauma's HUDProgressBar.FadeTimer smoothly fades it out!
                bool shouldShow = pct < 0.995f || state.IsCollapsed || state.IsEmpDisrupted || recentlyHit || recentlyChanged || phaseReady;
                if (!shouldShow)
                {
                    continue;
                }

                int urgency;
                if (state.IsEmpDisrupted || state.IsCollapsed) { urgency = 500; }
                else if (pct < 0.40f) { urgency = 400 + (int)((1f - pct) * 90f); }
                else if (recentlyHit) { urgency = 300 + (int)((1f - pct) * 90f); }
                else if (pct < 0.995f) { urgency = 200 + (int)((1f - pct) * 90f); }
                else if (phaseReady) { urgency = 150; }
                else { urgency = 100; }

                candIndices[visibleCandCount] = i;
                candUrgency[visibleCandCount] = urgency;
                visibleCandCount++;
            }

            // Simple insertion sort descending by urgency (tiny stackalloc array of <= 6 elements)
            for (int a = 1; a < visibleCandCount; a++)
            {
                int keyIdx = candIndices[a];
                int keyUrg = candUrgency[a];
                int b = a - 1;
                while (b >= 0 && candUrgency[b] < keyUrg)
                {
                    candIndices[b + 1] = candIndices[b];
                    candUrgency[b + 1] = candUrgency[b];
                    b--;
                }
                candIndices[b + 1] = keyIdx;
                candUrgency[b + 1] = keyUrg;
            }

            int emitCount = Math.Min(visibleCandCount, maxVisibleOverheadBars);
            for (int barSlot = 0; barSlot < emitCount; barSlot++)
            {
                var state = _hudScratch[candIndices[barSlot]];
                var item = state.Item!;
                float pct = state.NormalizedCharge;
                bool phaseReady = state.ShieldDef.PhaseDischargeRadiusPx > 0f && state.PhaseCharge >= 35f;

                string textTag;
                if (state.IsEmpDisrupted)
                {
                    textTag = "shield.hud.empdisrupted";
                }
                else if (state.IsCollapsed)
                {
                    textTag = "shield.hud.collapsed";
                }
                else if (phaseReady)
                {
                    textTag = "shield.hud.phasecharged";
                }
                else if (state.IsRechargingState)
                {
                    textTag = "shield.hud.recharging";
                }
                else
                {
                    textTag = "shield.hud.active";
                }

                // HUDProgressBar.WorldPosition setter subtracts parentSub.DrawPosition and Draw() adds it back;
                // always pass world-space interpolated DrawPosition with compact 18 px vertical spacing!
                Vector2 barPos = controlled.DrawPosition + new Vector2(0f, 76f + barSlot * 18f);

                Color emptyCol = state.IsEmpDisrupted
                    ? ShieldWorldRenderer.GetEmpTint()
                    : ShieldWorldRenderer.GetCollapseTint();
                Color fullCol = ShieldDefinitions.Settings.ColorblindSafeMode
                    ? ShieldWorldRenderer.GetTacticalReadyTint()
                    : ShieldWorldRenderer.GradeAtmosphericColor(state.ShieldDef.ShieldColor);

                try
                {
                    // Pass vanilla Item (not plugin ShieldRuntimeState) as key so Barotrauma's
                    // Character.hudProgressBars dictionary can never pin our collectible ALC on unload!
                    controlled.UpdateHUDProgressBar(
                        item,
                        barPos,
                        pct,
                        emptyCol,
                        fullCol,
                        textTag);
                    _hadActiveOverheadBars = true;
                }
                catch
                {
                    // Non-critical HUD display
                }
            }

            _hudScratch.Clear();
        }

        private void ClearActivePersonalOverheadBars(Character controlled)
        {
            try
            {
                var bars = controlled.hudProgressBars;
                if (bars == null || bars.Count == 0) { return; }

                _hudScratch.Clear();
                CollectEquippedPersonalForHud(controlled, InvSlotType.OuterClothes, _hudScratch);
                CollectEquippedPersonalForHud(controlled, InvSlotType.Bag, _hudScratch);
                CollectEquippedPersonalForHud(controlled, InvSlotType.LeftHand, _hudScratch);
                CollectEquippedPersonalForHud(controlled, InvSlotType.RightHand, _hudScratch);
                CollectEquippedPersonalForHud(controlled, InvSlotType.LeftHandProsthetic, _hudScratch);
                CollectEquippedPersonalForHud(controlled, InvSlotType.RightHandProsthetic, _hudScratch);

                for (int i = 0; i < _hudScratch.Count; i++)
                {
                    var item = _hudScratch[i]?.Item;
                    if (item != null)
                    {
                        bars.Remove(item);
                    }
                }
                _hudScratch.Clear();
            }
            catch
            {
                _hudScratch.Clear();
            }
        }

        private void PruneStaleHudTracking()
        {
            if (_lastObservedCharge.Count > 0)
            {
                _staleIdsScratch.Clear();
                foreach (var kv in _lastObservedCharge)
                {
                    var st = ShieldStateStore.FindByItemId(kv.Key);
                    if (st == null || st.Item == null || st.Item.Removed)
                    {
                        _staleIdsScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleIdsScratch.Count; i++)
                {
                    _lastObservedCharge.Remove(_staleIdsScratch[i]);
                }
                _staleIdsScratch.Clear();
            }

            if (_lastHudActivityTime.Count > 0)
            {
                _staleIdsScratch.Clear();
                foreach (var kv in _lastHudActivityTime)
                {
                    var st = ShieldStateStore.FindByItemId(kv.Key);
                    if (st == null || st.Item == null || st.Item.Removed)
                    {
                        _staleIdsScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleIdsScratch.Count; i++)
                {
                    _lastHudActivityTime.Remove(_staleIdsScratch[i]);
                }
                _staleIdsScratch.Clear();
            }
        }

        private static void CollectEquippedPersonalForHud(Character character, InvSlotType slot, List<ShieldRuntimeState> results)
        {
            var item = character.Inventory?.GetItemInLimbSlot(slot);
            if (item == null || item.Removed) { return; }

            if (!ShieldStateStore.TryGet(item, out var state) || state == null || !state.ShieldDef.IsPersonal) { return; }

            // Stowed Aegis-IV in Bag slot is not active
            if (slot == InvSlotType.Bag && state.ShieldDef.Category == ShieldCategory.PersonalDirectional) { return; }

            for (int i = 0; i < results.Count; i++)
            {
                if (ReferenceEquals(results[i], state)) { return; }
            }
            results.Add(state);
        }
    }
}

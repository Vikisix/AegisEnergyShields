using System;
using System.Collections.Generic;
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
        private const int MaxSonarArcSegments = 64;

        private static readonly VertexPositionColorTexture[] SonarArcVerts =
            new VertexPositionColorTexture[MaxSonarArcSegments * 4];

        private readonly Dictionary<ushort, float> _lastObservedCharge = new Dictionary<ushort, float>();
        private readonly Dictionary<ushort, double> _lastHudActivityTime = new Dictionary<ushort, double>();
        private readonly List<ShieldRuntimeState> _hudScratch = new List<ShieldRuntimeState>(4);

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
        }

        // ---- Harmony Patch Registration ----

        internal static void RegisterPatches(Harmony harmony)
        {
            var drawSonar = AccessTools.Method(
                typeof(Sonar),
                "DrawSonar",
                new[] { typeof(SpriteBatch), typeof(Rectangle) });
            if (drawSonar != null)
            {
                harmony.Patch(
                    drawSonar,
                    postfix: new HarmonyMethod(typeof(ShieldSonarOverlay), nameof(DrawSonarPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ShieldSonarOverlay: Failed to locate Sonar.DrawSonar(SpriteBatch, Rectangle).");
            }
        }

        // ---- Sonar Tactical Shield Overlay ----

        private static void DrawSonarPostfix(Sonar __instance, SpriteBatch spriteBatch, Rectangle rect)
        {
            if (!ShieldDefinitions.Settings.ShowSonarOverlay) { return; }
            if (__instance == null || spriteBatch == null) { return; }
            if (ShieldStateStore.ActiveSubShields.Count == 0) { return; }

            Item? sonarItem = __instance.Item;
            if (sonarItem == null || sonarItem.Removed || sonarItem.ParentInventory != null) { return; }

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
                AegisShieldsMod.LogError($"ShieldSonarOverlay.DrawSonar error: {ex.Message}");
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

            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.ParentInventory != null || item.Submarine != ownSub) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled) { continue; }
                var holdable = item.GetComponent<Holdable>();
                if (holdable != null && holdable.Attachable && !holdable.Attached) { continue; }

                bool operational = state.IsOperational;
                bool rebooting = !operational && (state.IsCollapsed || state.IsEmpDisrupted);
                if (!operational && !rebooting) { continue; }

                float pct = state.NormalizedCharge;
                Color baseCol;
                float alpha;

                if (rebooting)
                {
                    float blink = 0.25f + 0.50f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0));
                    baseCol = state.IsEmpDisrupted ? new Color(195, 110, 255, 255) : state.ShieldDef.CollapseColor;
                    alpha = blink * 0.75f;
                }
                else
                {
                    baseCol = ShieldWorldRenderer.GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
                    alpha = Math.Clamp((0.72f + hitBoost * 0.28f) * alphaMult, 0.25f, 1.0f);
                }

                bool isFocusedCore = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    SubmarineShieldManager.GetTurretMountLimits(
                        state,
                        out float mountCenterDeg,
                        out float mountSweepDeg,
                        out float effectiveArcDeg,
                        out float localRadiusPx);

                    Vector2 relTurretWorld = item.DrawPosition - transducerPos;
                    Vector2 turretScreenPos = discCenter + new Vector2(relTurretWorld.X, -relTurretWorld.Y) * sonar.DisplayScale;
                    float sonarR = Math.Max(10f, localRadiusPx * sonar.DisplayScale);

                    if (Vector2.Distance(turretScreenPos, discCenter) > discRadius + sonarR + 12f)
                    {
                        continue;
                    }

                    float bandThick = Math.Clamp(sonarR * 0.14f, 3.5f, 6.5f);
                    float innerR = Math.Max(4f, sonarR - bandThick);
                    float arcDeg = Math.Clamp(effectiveArcDeg, 10f, 359f);
                    float facingDeg = state.ShieldDef.SupportsSteering
                        ? ShieldMath.ClampTurretBearing(
                            state.FacingAngleDeg,
                            mountCenterDeg,
                            mountSweepDeg,
                            arcDeg,
                            out _)
                        : ShieldMath.NormalizeAngleDeg(mountCenterDeg);

                    // Subtle dashed legal turret sweep reference arc + physical stop ticks (steerable turrets only)
                    if (state.ShieldDef.SupportsSteering && mountSweepDeg < 359f)
                    {
                        DrawSonarDashedArcOutline(sb, discCenter, discRadius, turretScreenPos, sonarR, mountCenterDeg, mountSweepDeg, 24, baseCol * (alpha * 0.16f), 1.0f);
                        float minStopDeg = mountCenterDeg - mountSweepDeg * 0.5f;
                        float maxStopDeg = mountCenterDeg + mountSweepDeg * 0.5f;
                        DrawClippedLine(sb, discCenter, discRadius, SampleSonarEllipsePoint(turretScreenPos, Math.Max(3f, innerR - 1f), Math.Max(3f, innerR - 1f), minStopDeg), SampleSonarEllipsePoint(turretScreenPos, sonarR + 2f, sonarR + 2f, minStopDeg), baseCol * (alpha * 0.24f), 1.0f);
                        DrawClippedLine(sb, discCenter, discRadius, SampleSonarEllipsePoint(turretScreenPos, Math.Max(3f, innerR - 1f), Math.Max(3f, innerR - 1f), maxStopDeg), SampleSonarEllipsePoint(turretScreenPos, sonarR + 2f, sonarR + 2f, maxStopDeg), baseCol * (alpha * 0.24f), 1.0f);
                    }

                    // Small glowing turret mount dot (when mount lies inside the sonar disc)
                    if (GUI.WhiteTexture != null && Vector2.DistanceSquared(turretScreenPos, discCenter) <= discRadius * discRadius)
                    {
                        sb.Draw(GUI.WhiteTexture, turretScreenPos, null, baseCol * (alpha * 0.90f), 0f, new Vector2(0.5f, 0.5f), 4.0f, SpriteEffects.None, 0.014f);
                    }

                    // Turret-anchored local backing band
                    DrawSonarEllipticalArcBand(sb, discCenter, discRadius, turretScreenPos, innerR, innerR, sonarR, sonarR, facingDeg, arcDeg, 24, baseCol * (alpha * 0.24f), 0.02f);

                    // Charge-proportional active sector fill centered on facingDeg
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(2.5f, arcDeg * pct);
                        DrawSonarEllipticalArcBand(sb, discCenter, discRadius, turretScreenPos, innerR, innerR, sonarR, sonarR, facingDeg, fillArcDeg, 24, baseCol * (alpha * 0.86f), 0.015f);
                    }

                    // Crisp outer rim + radial boundary ticks & center facing pointer
                    DrawSonarEllipticalArcOutline(sb, discCenter, discRadius, turretScreenPos, sonarR, sonarR, facingDeg, arcDeg, 24, baseCol * (alpha * 0.92f), 1.5f);
                    DrawSonarEllipticalSectorTicks(sb, discCenter, discRadius, turretScreenPos, innerR - 1.5f, innerR - 1.5f, sonarR + 2.5f, sonarR + 2.5f, facingDeg, arcDeg, baseCol * alpha);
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

                    DrawSonarRoundedBoxArcOutline(sb, discCenter, discRadius, subScreenPos, in sonarEnv, 1.5f, facingDeg, arcDeg, 28, baseCol * alpha, 1.8f);
                    DrawSonarRoundedBoxSectorTicks(sb, discCenter, discRadius, subScreenPos, in sonarEnv, -8.0f, 4.5f, facingDeg, arcDeg, baseCol * alpha);
                }
                else
                {
                    // 360-deg hull-conformal rounded-box Base (Aegis-360) or Heavy (Aegis-720) Shield Core
                    // Dim full 360-deg conformal track ring
                    DrawSonarRoundedBoxArcBand(sb, discCenter, discRadius, subScreenPos, in sonarEnv, -4.5f, 0f, 90f, 360f, 48, baseCol * (alpha * 0.22f), 0.025f);

                    // Charge-proportional conformal arc centered at dorsal 90°
                    if (operational && pct > 0.01f)
                    {
                        float fillDeg = 360f * Math.Clamp(pct, 0.02f, 1f);
                        DrawSonarRoundedBoxArcBand(sb, discCenter, discRadius, subScreenPos, in sonarEnv, -4.5f, 0f, 90f, fillDeg, 48, baseCol * (alpha * 0.78f), 0.02f);
                    }

                    DrawSonarRoundedBoxOutline(sb, discCenter, discRadius, subScreenPos, in sonarEnv, 0f, 48, baseCol * (alpha * 0.88f), 1.4f);
                }
            }
        }

        private static Vector2 SampleSonarEllipsePoint(Vector2 center, float rx, float ry, float worldBearingDeg)
        {
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(rx, ry, worldBearingDeg);
            float drawRad = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
            return new Vector2(center.X + MathF.Cos(drawRad) * r, center.Y + MathF.Sin(drawRad) * r);
        }

        private static Vector2 ClampPointToDisc(Vector2 discCenter, float discRadius, Vector2 pt)
        {
            Vector2 d = pt - discCenter;
            float lenSq = d.LengthSquared();
            float rSq = discRadius * discRadius;
            if (lenSq <= rSq || lenSq <= 1e-6f) { return pt; }
            return discCenter + d * (discRadius / MathF.Sqrt(lenSq));
        }

        private static bool ClipSegmentToDisc(Vector2 discCenter, float discRadius, Vector2 p0, Vector2 p1, out Vector2 c0, out Vector2 c1)
        {
            Vector2 a = p0 - discCenter;
            Vector2 b = p1 - discCenter;
            float rSq = discRadius * discRadius;
            bool aIn = a.LengthSquared() <= rSq;
            bool bIn = b.LengthSquared() <= rSq;
            if (aIn && bIn)
            {
                c0 = p0;
                c1 = p1;
                return true;
            }

            Vector2 d = b - a;
            float A = Vector2.Dot(d, d);
            if (A <= 1e-6f)
            {
                c0 = p0;
                c1 = p1;
                return false;
            }

            float B = 2f * Vector2.Dot(a, d);
            float C = Vector2.Dot(a, a) - rSq;
            float disc = B * B - 4f * A * C;
            if (disc < 0f)
            {
                c0 = p0;
                c1 = p1;
                return false;
            }

            float sqrtD = MathF.Sqrt(disc);
            float inv2A = 0.5f / A;
            float tEnter = Math.Max(0f, (-B - sqrtD) * inv2A);
            float tExit = Math.Min(1f, (-B + sqrtD) * inv2A);
            if (tEnter >= tExit)
            {
                c0 = p0;
                c1 = p1;
                return false;
            }

            c0 = p0 + d * tEnter;
            c1 = p0 + d * tExit;
            return true;
        }

        private static void DrawClippedLine(SpriteBatch sb, Vector2 discCenter, float discRadius, Vector2 p0, Vector2 p1, Color color, float thickness)
        {
            if (ClipSegmentToDisc(discCenter, discRadius, p0, p1, out Vector2 c0, out Vector2 c1))
            {
                ShapeExtensions.DrawLine(sb, c0, c1, color, thickness);
            }
        }

        private static void DrawSonarEllipticalArcBand(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float depth)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, MaxSonarArcSegments);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            float discRSq = discRadius * discRadius;
            Vector2 out0 = SampleSonarEllipsePoint(center, outerRx, outerRy, startDeg);
            Vector2 in0 = SampleSonarEllipsePoint(center, innerRx, innerRy, startDeg);
            int quadCount = 0;

            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                Vector2 out1 = SampleSonarEllipsePoint(center, outerRx, outerRy, nextDeg);
                Vector2 in1 = SampleSonarEllipsePoint(center, innerRx, innerRy, nextDeg);

                bool anyInside =
                    Vector2.DistanceSquared(out0, discCenter) <= discRSq ||
                    Vector2.DistanceSquared(out1, discCenter) <= discRSq ||
                    Vector2.DistanceSquared(in0, discCenter) <= discRSq ||
                    Vector2.DistanceSquared(in1, discCenter) <= discRSq;

                if (anyInside)
                {
                    Vector2 cOut0 = ClampPointToDisc(discCenter, discRadius, out0);
                    Vector2 cOut1 = ClampPointToDisc(discCenter, discRadius, out1);
                    Vector2 cIn0 = ClampPointToDisc(discCenter, discRadius, in0);
                    Vector2 cIn1 = ClampPointToDisc(discCenter, discRadius, in1);

                    int q = quadCount * 4;
                    SonarArcVerts[q + 0] = new VertexPositionColorTexture(new Vector3(cOut0.X, cOut0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SonarArcVerts[q + 1] = new VertexPositionColorTexture(new Vector3(cOut1.X, cOut1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SonarArcVerts[q + 2] = new VertexPositionColorTexture(new Vector3(cIn0.X, cIn0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SonarArcVerts[q + 3] = new VertexPositionColorTexture(new Vector3(cIn1.X, cIn1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    quadCount++;
                }

                out0 = out1;
                in0 = in1;
            }

            if (quadCount > 0)
            {
                sb.Draw(tex, SonarArcVerts, depth, quadCount);
            }
        }

        private static void DrawSonarEllipticalArcOutline(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            float rx,
            float ry,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;
            Vector2 prev = SampleSonarEllipsePoint(center, rx, ry, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 cur = SampleSonarEllipsePoint(center, rx, ry, startDeg + i * stepDeg);
                DrawClippedLine(sb, discCenter, discRadius, prev, cur, color, thickness);
                prev = cur;
            }
        }

        private static void DrawSonarDashedArcOutline(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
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
            Vector2 prev = SampleSonarEllipsePoint(center, radius, radius, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 cur = SampleSonarEllipsePoint(center, radius, radius, startDeg + i * stepDeg);
                if ((i & 1) == 0)
                {
                    DrawClippedLine(sb, discCenter, discRadius, prev, cur, color, thickness);
                }
                prev = cur;
            }
        }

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

        private static float ClampSonarInnerOffset(in ShieldMath.SubmarineEnvelope sonarEnv, float requestedInnerOffset)
        {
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

            int segs = Math.Clamp(segments, 4, MaxSonarArcSegments);
            float safeInner = ClampSonarInnerOffset(in sonarEnv, innerOffsetPx);
            // Sweep world bearing DECREASING so draw-space (+Y down) traversal is CW (front-facing under CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            float discRSq = discRadius * discRadius;
            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, startDeg, out Vector2 p0, out Vector2 n0);
            Vector2 out0 = p0 + n0 * outerOffsetPx;
            Vector2 in0 = p0 + n0 * safeInner;
            int quadCount = 0;

            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, nextDeg, out Vector2 p1, out Vector2 n1);
                Vector2 out1 = p1 + n1 * outerOffsetPx;
                Vector2 in1 = p1 + n1 * safeInner;

                bool anyInside =
                    Vector2.DistanceSquared(out0, discCenter) <= discRSq ||
                    Vector2.DistanceSquared(out1, discCenter) <= discRSq ||
                    Vector2.DistanceSquared(in0, discCenter) <= discRSq ||
                    Vector2.DistanceSquared(in1, discCenter) <= discRSq;

                if (anyInside)
                {
                    Vector2 cOut0 = ClampPointToDisc(discCenter, discRadius, out0);
                    Vector2 cOut1 = ClampPointToDisc(discCenter, discRadius, out1);
                    Vector2 cIn0 = ClampPointToDisc(discCenter, discRadius, in0);
                    Vector2 cIn1 = ClampPointToDisc(discCenter, discRadius, in1);

                    int q = quadCount * 4;
                    SonarArcVerts[q + 0] = new VertexPositionColorTexture(new Vector3(cOut0.X, cOut0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SonarArcVerts[q + 1] = new VertexPositionColorTexture(new Vector3(cOut1.X, cOut1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SonarArcVerts[q + 2] = new VertexPositionColorTexture(new Vector3(cIn0.X, cIn0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    SonarArcVerts[q + 3] = new VertexPositionColorTexture(new Vector3(cIn1.X, cIn1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                    quadCount++;
                }

                out0 = out1;
                in0 = in1;
            }

            if (quadCount > 0)
            {
                sb.Draw(tex, SonarArcVerts, depth, quadCount);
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
            float thickness)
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
                DrawClippedLine(sb, discCenter, discRadius, prev, cur, color, thickness);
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
            float thickness)
        {
            DrawSonarRoundedBoxArcOutline(sb, discCenter, discRadius, center, in sonarEnv, normalOffsetPx, 0f, 360f, segments, color, thickness);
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
            DrawClippedLine(sb, discCenter, discRadius, pL + nL * safeInner, pL + nL * outerOffsetPx, color, 1.5f);

            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, rightDeg, out Vector2 pR, out Vector2 nR);
            DrawClippedLine(sb, discCenter, discRadius, pR + nR * safeInner, pR + nR * outerOffsetPx, color, 1.5f);

            SampleSonarRoundedBoxPointAndNormal(center, in sonarEnv, facingDegWorld, out Vector2 pM, out Vector2 nM);
            DrawClippedLine(sb, discCenter, discRadius, pM + nM * outerOffsetPx, pM + nM * (outerOffsetPx + 4.5f), color, 1.8f);
        }

        private static void DrawSonarEllipticalSectorTicks(
            SpriteBatch sb,
            Vector2 discCenter,
            float discRadius,
            Vector2 center,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            Color color)
        {
            float leftDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float rightDeg = facingDegWorld - arcWidthDeg * 0.5f;

            DrawClippedLine(
                sb,
                discCenter,
                discRadius,
                SampleSonarEllipsePoint(center, Math.Max(4f, innerRx), Math.Max(4f, innerRy), leftDeg),
                SampleSonarEllipsePoint(center, outerRx, outerRy, leftDeg),
                color,
                1.5f);
            DrawClippedLine(
                sb,
                discCenter,
                discRadius,
                SampleSonarEllipsePoint(center, Math.Max(4f, innerRx), Math.Max(4f, innerRy), rightDeg),
                SampleSonarEllipsePoint(center, outerRx, outerRy, rightDeg),
                color,
                1.5f);

            Vector2 midStart = SampleSonarEllipsePoint(center, outerRx, outerRy, facingDegWorld);
            Vector2 midEnd = SampleSonarEllipsePoint(center, outerRx + 4.5f, outerRy + 4.5f, facingDegWorld);
            DrawClippedLine(sb, discCenter, discRadius, midStart, midEnd, color, 1.8f);
        }

        // ---- Personal World-Space HUD Progress Bar (Character.UpdateHUDProgressBar) ----

        private void TickHudProgressBars(float dt)
        {
            Character? controlled = Character.Controlled;
            if (controlled == null || controlled.Removed || controlled.IsDead || !controlled.IsHuman || controlled.Inventory == null)
            {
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
            int barSlot = 0;

            for (int i = 0; i < _hudScratch.Count; i++)
            {
                var state = _hudScratch[i];
                if (state?.Item == null || state.Item.Removed) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled || !state.HasPower) { continue; }

                ushort id = state.Item.ID;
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
                bool aimingNow = ShieldControlDispatcher.IsCharacterAiming(controlled);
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
                // always pass world-space interpolated DrawPosition!
                Vector2 barPos = controlled.DrawPosition + new Vector2(0f, 82f + barSlot * 24f);
                barSlot++;

                Color emptyCol = state.IsEmpDisrupted ? new Color(185, 95, 255, 255) : state.ShieldDef.CollapseColor;
                Color fullCol = state.ShieldDef.ShieldColor;

                try
                {
                    controlled.UpdateHUDProgressBar(
                        state,
                        barPos,
                        pct,
                        emptyCol,
                        fullCol,
                        textTag);
                }
                catch
                {
                    // Non-critical HUD display
                }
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

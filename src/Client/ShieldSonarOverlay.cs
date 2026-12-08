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
        private const int MaxSonarArcSegments = 48;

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
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;
        }

        public void OnLoadCompleted()
        {
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnClientTick -= TickHudProgressBars;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            _lastObservedCharge.Clear();
            _lastHudActivityTime.Clear();
            _hudScratch.Clear();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundEnded()
        {
            _lastObservedCharge.Clear();
            _lastHudActivityTime.Clear();
            _hudScratch.Clear();
        }

        // ---- Harmony Patch Registration ----

        private static void RegisterPatches(Harmony harmony)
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
                AegisShieldsMod.LogError("ShieldSonarOverlay: Failed to locate Sonar.DrawSonar(SpriteBatch, Rectangle)!");
            }
        }

        // ---- Sonar Tactical Shield Overlay ----

        private static void DrawSonarPostfix(Sonar __instance, SpriteBatch spriteBatch, Rectangle rect)
        {
            if (!ShieldDefinitions.Settings.ShowSonarOverlay) { return; }
            if (__instance == null || spriteBatch == null) { return; }
            if (ShieldStateStore.ActiveSubShields.Count == 0) { return; }

            Item? sonarItem = __instance.Item;
            if (sonarItem == null || sonarItem.Removed) { return; }

            // Only draw submarine shield overlay on submarine-mounted navterminal / sonarmonitor screens
            Submarine? ownSub = sonarItem.Submarine;
            if (ownSub == null || ownSub.Removed) { return; }

            // Require powered sonar display
            if (__instance.MinVoltage > 0f && __instance.Voltage < __instance.MinVoltage) { return; }
            if (__instance.DisplayRadius <= 8f || __instance.DisplayScale <= 1e-5f) { return; }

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
            if (!ShieldMath.TryGetSubmarineEnvelope(ownSub, padPx, out Vector2 envCenterWorld, out float rx, out float ry))
            {
                return;
            }

            Vector2 transducerPos = sonar.GetTransducerPos();
            Vector2 relWorld = envCenterWorld - transducerPos;
            Vector2 subScreenPos = sonar.center + new Vector2(relWorld.X, -relWorld.Y) * sonar.DisplayScale;

            float maxDisplayR = sonar.DisplayRadius;
            // Skip if submarine center is outside the visible sonar disc
            if (Vector2.DistanceSquared(subScreenPos, sonar.center) > (maxDisplayR * 0.92f) * (maxDisplayR * 0.92f))
            {
                return;
            }

            // Compute conformal elliptical radii hugging the elongated submarine silhouette inside the sonar disc
            float rawSonarRx = Math.Max(14f, rx * sonar.DisplayScale);
            float rawSonarRy = Math.Max(10f, ry * sonar.DisplayScale);
            float maxAxis = Math.Max(rawSonarRx, rawSonarRy);
            float clampScale = maxAxis > maxDisplayR * 0.78f ? (maxDisplayR * 0.78f) / maxAxis : 1f;
            float sonarRx = Math.Max(14f, rawSonarRx * clampScale);
            float sonarRy = Math.Max(10f, rawSonarRy * clampScale);

            var subShields = ShieldStateStore.ActiveSubShields;
            double now = Timing.TotalTime;
            int directionalIndex = 0;

            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.Submarine != ownSub) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled) { continue; }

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
                    float ringOffset = 5.5f + (directionalIndex % 3) * 5.0f;
                    directionalIndex++;

                    float outerRx = Math.Min(maxDisplayR * 0.88f, sonarRx + ringOffset);
                    float outerRy = Math.Min(maxDisplayR * 0.88f, sonarRy + ringOffset);
                    float innerRx = Math.Max(8f, outerRx - 5.5f);
                    float innerRy = Math.Max(6f, outerRy - 5.5f);

                    float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                    float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, state.FocusMode), 15f, 359f);

                    // Conformal elliptical backing band
                    DrawSonarEllipticalArcBand(sb, subScreenPos, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 28, baseCol * (alpha * 0.24f), 0.02f);

                    // Charge-proportional active sector fill centered on facingDeg
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(4f, arcDeg * pct);
                        DrawSonarEllipticalArcBand(sb, subScreenPos, innerRx, innerRy, outerRx, outerRy, facingDeg, fillArcDeg, 28, baseCol * (alpha * 0.86f), 0.015f);
                    }

                    // Crisp outer rim + radial boundary ticks & center facing pointer
                    DrawSonarEllipticalArcOutline(sb, subScreenPos, outerRx, outerRy, facingDeg, arcDeg, 28, baseCol * (alpha * 0.92f), 1.5f);
                    DrawSonarEllipticalSectorTicks(sb, subScreenPos, innerRx - 1.5f, innerRy - 1.5f, outerRx + 2.5f, outerRy + 2.5f, facingDeg, arcDeg, baseCol * alpha);
                }
                else if (isFocusedCore)
                {
                    // Concentrated 110-deg Focus Mode conformal elliptical wedge on a 360-capable core
                    float outerRx = Math.Min(maxDisplayR * 0.86f, sonarRx + 1.5f);
                    float outerRy = Math.Min(maxDisplayR * 0.86f, sonarRy + 1.5f);
                    float innerRx = Math.Max(8f, sonarRx - 6.0f);
                    float innerRy = Math.Max(6f, sonarRy - 6.0f);

                    float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                    float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);

                    // Faint 360-deg conformal reference ellipse showing flanks are unshielded while focused
                    DrawSonarEllipseOutline(sb, subScreenPos, sonarRx, sonarRy, 40, baseCol * (alpha * 0.18f), 1.0f);

                    // Conformal backing + concentrated charge fill wedge
                    DrawSonarEllipticalArcBand(sb, subScreenPos, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 28, baseCol * (alpha * 0.28f), 0.022f);
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(6f, arcDeg * pct);
                        DrawSonarEllipticalArcBand(sb, subScreenPos, innerRx, innerRy, outerRx, outerRy, facingDeg, fillArcDeg, 28, baseCol * (alpha * 0.92f), 0.016f);
                    }

                    DrawSonarEllipticalArcOutline(sb, subScreenPos, outerRx, outerRy, facingDeg, arcDeg, 28, baseCol * alpha, 1.8f);
                    DrawSonarEllipticalSectorTicks(sb, subScreenPos, innerRx - 2f, innerRy - 2f, outerRx + 3f, outerRy + 3f, facingDeg, arcDeg, baseCol * alpha);
                }
                else
                {
                    // 360-deg conformal elliptical Base (Aegis-360) or Heavy (Aegis-720) Shield Core
                    float innerRx = Math.Max(8f, sonarRx - 4.5f);
                    float innerRy = Math.Max(6f, sonarRy - 4.5f);

                    // Dim full 360-deg conformal track ring
                    DrawSonarEllipticalArcBand(sb, subScreenPos, innerRx, innerRy, sonarRx, sonarRy, 90f, 360f, 40, baseCol * (alpha * 0.22f), 0.025f);

                    // Charge-proportional conformal arc centered at dorsal 90°
                    if (operational && pct > 0.01f)
                    {
                        float fillDeg = 360f * Math.Clamp(pct, 0.02f, 1f);
                        DrawSonarEllipticalArcBand(sb, subScreenPos, innerRx, innerRy, sonarRx, sonarRy, 90f, fillDeg, 40, baseCol * (alpha * 0.78f), 0.02f);
                    }

                    DrawSonarEllipseOutline(sb, subScreenPos, sonarRx, sonarRy, 40, baseCol * (alpha * 0.88f), 1.4f);
                }
            }
        }

        private static Vector2 SampleSonarEllipsePoint(Vector2 center, float rx, float ry, float worldBearingDeg)
        {
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(rx, ry, worldBearingDeg);
            float drawRad = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
            return new Vector2(center.X + MathF.Cos(drawRad) * r, center.Y + MathF.Sin(drawRad) * r);
        }

        private static void DrawSonarEllipticalArcBand(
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
            float depth)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, MaxSonarArcSegments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;

            Vector2 out0 = SampleSonarEllipsePoint(center, outerRx, outerRy, startDeg);
            Vector2 in0 = SampleSonarEllipsePoint(center, innerRx, innerRy, startDeg);

            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                Vector2 out1 = SampleSonarEllipsePoint(center, outerRx, outerRy, nextDeg);
                Vector2 in1 = SampleSonarEllipsePoint(center, innerRx, innerRy, nextDeg);

                int q = i * 4;
                SonarArcVerts[q + 0] = new VertexPositionColorTexture(new Vector3(out0.X, out0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                SonarArcVerts[q + 1] = new VertexPositionColorTexture(new Vector3(out1.X, out1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                SonarArcVerts[q + 2] = new VertexPositionColorTexture(new Vector3(in0.X, in0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                SonarArcVerts[q + 3] = new VertexPositionColorTexture(new Vector3(in1.X, in1.Y, 0f), color, new Vector2(0.5f, 0.5f));

                out0 = out1;
                in0 = in1;
            }

            sb.Draw(tex, SonarArcVerts, depth, segs);
        }

        private static void DrawSonarEllipticalArcOutline(
            SpriteBatch sb,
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
                ShapeExtensions.DrawLine(sb, prev, cur, color, thickness);
                prev = cur;
            }
        }

        private static void DrawSonarEllipseOutline(
            SpriteBatch sb,
            Vector2 center,
            float rx,
            float ry,
            int segments,
            Color color,
            float thickness)
        {
            DrawSonarEllipticalArcOutline(sb, center, rx, ry, 0f, 360f, segments, color, thickness);
        }

        private static void DrawSonarEllipticalSectorTicks(
            SpriteBatch sb,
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

            ShapeExtensions.DrawLine(
                sb,
                SampleSonarEllipsePoint(center, Math.Max(4f, innerRx), Math.Max(4f, innerRy), leftDeg),
                SampleSonarEllipsePoint(center, outerRx, outerRy, leftDeg),
                color,
                1.5f);
            ShapeExtensions.DrawLine(
                sb,
                SampleSonarEllipsePoint(center, Math.Max(4f, innerRx), Math.Max(4f, innerRy), rightDeg),
                SampleSonarEllipsePoint(center, outerRx, outerRy, rightDeg),
                color,
                1.5f);

            Vector2 midStart = SampleSonarEllipsePoint(center, outerRx, outerRy, facingDegWorld);
            Vector2 midEnd = SampleSonarEllipsePoint(center, outerRx + 4.5f, outerRy + 4.5f, facingDegWorld);
            ShapeExtensions.DrawLine(sb, midStart, midEnd, color, 1.8f);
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
                else if (state.HasPower && pct < 0.995f && state.RechargeDelayTimer <= 0f)
                {
                    textTag = "shield.hud.recharging";
                }
                else
                {
                    textTag = "shield.hud.active";
                }

                // HUDProgressBar.Draw adds parentSub.DrawPosition when inside a submarine; pass sub-local Position inside a sub!
                Vector2 anchorPos = controlled.Submarine != null ? controlled.Position : controlled.WorldPosition;
                Vector2 barPos = anchorPos + new Vector2(0f, 82f + barSlot * 24f);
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

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }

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

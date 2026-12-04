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

            // Compute a readable radius hugging the submarine icon cleanly inside the sonar screen
            float avgWorldR = (rx + ry) * 0.5f;
            float baseSonarR = Math.Clamp(avgWorldR * sonar.DisplayScale, 18f, maxDisplayR * 0.72f);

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
                    float ringOffset = 6f + (directionalIndex % 3) * 5.5f;
                    directionalIndex++;

                    float innerR = Math.Min(maxDisplayR * 0.84f, baseSonarR + ringOffset);
                    float outerR = Math.Min(maxDisplayR * 0.90f, innerR + 5.5f);
                    if (outerR <= innerR + 1f) { continue; }

                    float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                    float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, state.FocusMode), 15f, 359f);
                    float arcRad = arcDeg * ShieldMath.DegToRad;
                    float rotRad = ShieldWorldRenderer.WorldArcToDonutRotation(facingDeg, arcDeg);

                    // Dim backing sector showing full angular coverage
                    GUI.DrawDonutSection(sb, subScreenPos, new Barotrauma.Range<float>(innerR, outerR), arcRad, baseCol * (alpha * 0.24f), 0.02f, rotRad);

                    // Active charge fill proportionally centered within the directional sector
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(4f, arcDeg * pct);
                        float fillArcRad = fillArcDeg * ShieldMath.DegToRad;
                        float fillRotRad = ShieldWorldRenderer.WorldArcToDonutRotation(facingDeg, fillArcDeg);
                        GUI.DrawDonutSection(sb, subScreenPos, new Barotrauma.Range<float>(innerR, outerR), fillArcRad, baseCol * (alpha * 0.85f), 0.015f, fillRotRad);
                    }

                    // Crisp sector boundary ticks & center facing pointer
                    DrawSonarSectorTicks(sb, subScreenPos, innerR - 1.5f, outerR + 2.5f, facingDeg, arcDeg, baseCol * alpha);
                }
                else if (isFocusedCore)
                {
                    // Concentrated 110-deg Focus Mode wedge on a 360-capable Containment / Phase-Null Core
                    float innerR = Math.Max(10f, baseSonarR - 6f);
                    float outerR = Math.Min(maxDisplayR * 0.88f, baseSonarR + 1.5f);
                    if (outerR <= innerR + 1f) { continue; }

                    float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                    float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);
                    float arcRad = arcDeg * ShieldMath.DegToRad;
                    float rotRad = ShieldWorldRenderer.WorldArcToDonutRotation(facingDeg, arcDeg);

                    // Faint 360-deg reference ring showing flanks are unshielded while focused
                    ShapeExtensions.DrawCircle(sb, subScreenPos, baseSonarR, 40, baseCol * (alpha * 0.16f), 1.0f);

                    // Dim backing sector for the focused 110-deg envelope
                    GUI.DrawDonutSection(sb, subScreenPos, new Barotrauma.Range<float>(innerR, outerR), arcRad, baseCol * (alpha * 0.28f), 0.022f, rotRad);

                    // Concentrated charge fill wedge
                    if (operational && pct > 0.01f)
                    {
                        float fillArcDeg = Math.Max(6f, arcDeg * pct);
                        float fillArcRad = fillArcDeg * ShieldMath.DegToRad;
                        float fillRotRad = ShieldWorldRenderer.WorldArcToDonutRotation(facingDeg, fillArcDeg);
                        GUI.DrawDonutSection(sb, subScreenPos, new Barotrauma.Range<float>(innerR, outerR), fillArcRad, baseCol * (alpha * 0.92f), 0.016f, fillRotRad);
                    }

                    DrawSonarSectorTicks(sb, subScreenPos, innerR - 2f, outerR + 3f, facingDeg, arcDeg, baseCol * alpha);
                }
                else
                {
                    // 360-deg Hull Containment Core or Phase-Null Core
                    float innerR = Math.Max(10f, baseSonarR - 4.5f);
                    float outerR = baseSonarR;

                    // Dim full 360-deg track ring
                    GUI.DrawDonutSection(sb, subScreenPos, new Barotrauma.Range<float>(innerR, outerR), MathHelper.TwoPi, baseCol * (alpha * 0.22f), 0.025f, 0f);

                    // Charge-proportional arc starting at 12 o'clock (rotationRad = 0)
                    if (operational && pct > 0.01f)
                    {
                        float fillRad = MathHelper.TwoPi * Math.Clamp(pct, 0.02f, 1f);
                        GUI.DrawDonutSection(sb, subScreenPos, new Barotrauma.Range<float>(innerR, outerR), fillRad, baseCol * (alpha * 0.78f), 0.02f, 0f);
                    }

                    ShapeExtensions.DrawCircle(sb, subScreenPos, outerR, 40, baseCol * (alpha * 0.88f), 1.4f);
                }
            }
        }

        private static void DrawSonarSectorTicks(
            SpriteBatch sb,
            Vector2 center,
            float innerR,
            float outerR,
            float facingDegWorld,
            float arcWidthDeg,
            Color color)
        {
            float leftDrawRad = -(facingDegWorld + arcWidthDeg * 0.5f) * ShieldMath.DegToRad;
            float rightDrawRad = -(facingDegWorld - arcWidthDeg * 0.5f) * ShieldMath.DegToRad;
            float midDrawRad = -facingDegWorld * ShieldMath.DegToRad;

            Vector2 dLeft = new Vector2((float)Math.Cos(leftDrawRad), (float)Math.Sin(leftDrawRad));
            Vector2 dRight = new Vector2((float)Math.Cos(rightDrawRad), (float)Math.Sin(rightDrawRad));
            Vector2 dMid = new Vector2((float)Math.Cos(midDrawRad), (float)Math.Sin(midDrawRad));

            ShapeExtensions.DrawLine(sb, center + dLeft * innerR, center + dLeft * outerR, color, 1.5f);
            ShapeExtensions.DrawLine(sb, center + dRight * innerR, center + dRight * outerR, color, 1.5f);
            ShapeExtensions.DrawLine(sb, center + dMid * outerR, center + dMid * (outerR + 4.5f), color, 1.8f);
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
                if (!state.IsEnabled || state.IsInterferenceDisabled) { continue; }

                ushort id = state.Item.ID;
                float pct = state.NormalizedCharge;

                if (!_lastObservedCharge.TryGetValue(id, out float prevPct) || Math.Abs(prevPct - pct) >= 0.004f)
                {
                    _lastObservedCharge[id] = pct;
                    _lastHudActivityTime[id] = now;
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
                else if (pct < 0.995f && state.RechargeDelayTimer <= 0f)
                {
                    textTag = "shield.hud.recharging";
                }
                else
                {
                    textTag = "shield.hud.active";
                }

                Vector2 barWorldPos = controlled.WorldPosition + new Vector2(0f, 82f + barSlot * 24f);
                barSlot++;

                Color emptyCol = state.IsEmpDisrupted ? new Color(185, 95, 255, 255) : state.ShieldDef.CollapseColor;
                Color fullCol = state.ShieldDef.ShieldColor;

                try
                {
                    controlled.UpdateHUDProgressBar(
                        state,
                        barWorldPos,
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

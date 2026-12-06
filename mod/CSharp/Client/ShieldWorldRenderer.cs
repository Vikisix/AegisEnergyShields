using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Additive world-space renderer for all Aegis Energy Shield archetypes:
    /// <list type="bullet">
    ///   <item><description>Submarine &amp; Outpost 360-deg &amp; Phase-Null conformal elliptical hex-grid containment shells.</description></item>
    ///   <item><description>Bastion &amp; Exterior Retrofit directional arcs via <see cref="GUI.DrawDonutSection"/> + rim highlights.</description></item>
    ///   <item><description>Hardlight Breach-Seal emerald lattice bars across actively sealed exterior <see cref="Gap"/>s.</description></item>
    ///   <item><description>Sanctuary Deployable Dome 180 px translucent hex dome + animated pulse ring.</description></item>
    ///   <item><description>Personal Directional hardlight arcs &amp; Personal 360-deg contour auras (respecting Silent Mode).</description></item>
    ///   <item><description>Localized impact ripples, spark glow flares, collapse shatter bursts, Vanguard discharge waves, and crimson screen-edge flash.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldWorldRenderer
    {
        public static ShieldWorldRenderer? Instance { get; private set; }

        private static readonly Rectangle RectHitRipple = new Rectangle(0, 256, 128, 128);
        private static readonly Rectangle RectGlowFlare = new Rectangle(128, 256, 128, 128);
        private static readonly Vector2 AtlasFxOrigin = new Vector2(64f, 64f);

        private const int MaxRipples = 96;
        private const int MaxDischargeRings = 24;
        private const int EllipseSegments = 60;
        private const int MaxMeshQuads = 72;

        private enum RippleKind : byte
        {
            Hit = 0,
            BreakBurst = 1
        }

        private struct ActiveRipple
        {
            public Vector2 WorldPos;
            public Color Color;
            public float Age;
            public float Duration;
            public float StartRadius;
            public float EndRadius;
            public float Intensity;
            public float ImpactAngleDeg;
            public bool IsEmp;
            public RippleKind Kind;
        }

        private struct ActiveDischargeRing
        {
            public Vector2 WorldPos;
            public Color Color;
            public float Age;
            public float Duration;
            public float MaxRadius;
            public float Intensity;
        }

        private struct SavedSpriteBatchState
        {
            public bool WasBegun;
            public SpriteSortMode SortMode;
            public BlendState? BlendState;
            public SamplerState? SamplerState;
            public DepthStencilState? DepthStencilState;
            public RasterizerState? RasterizerState;
            public Effect? Effect;
            public Matrix? TransformMatrix;
        }

        // Cached reflection accessors for MonoGame SpriteBatch internal state so we ALWAYS restore exact caller state
        private static FieldInfo? _sbBeginCalledField;
        private static FieldInfo? _sbSortModeField;
        private static FieldInfo? _sbBlendStateField;
        private static FieldInfo? _sbSamplerStateField;
        private static FieldInfo? _sbDepthStencilField;
        private static FieldInfo? _sbRasterizerField;
        private static FieldInfo? _sbMatrixField;
        private static bool _sbFieldsResolved;

        private readonly List<ActiveRipple> _ripples = new List<ActiveRipple>(MaxRipples);
        private readonly List<ActiveDischargeRing> _dischargeRings = new List<ActiveDischargeRing>(MaxDischargeRings);
        private readonly VertexPositionColorTexture[] _meshVerts = new VertexPositionColorTexture[MaxMeshQuads * 4];

        private Texture2D? _hexGridTexture;
        private Texture2D? _uiAtlasTexture;
        private bool _texturesAttempted;

        private float _screenBreakFlashTimer;
        private float _screenBreakFlashDuration = 0.75f;
        private float _screenBreakFlashStrength;
        private bool _screenBreakFlashIsEmp;
        private float _lightSyncAccum;
        private bool _initialized;

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            ResolveSpriteBatchFields();
            RegisterPatches(harmony);

            ShieldEventHub.OnClientTick += TickClient;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;
        }

        public void OnLoadCompleted()
        {
            // Textures load lazily on the main render thread on first frame
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnClientTick -= TickClient;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            _ripples.Clear();
            _dischargeRings.Clear();
            _screenBreakFlashTimer = 0f;
            _screenBreakFlashStrength = 0f;
            _screenBreakFlashIsEmp = false;
            _lightSyncAccum = 0f;

            DisposeTextures();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundEnded()
        {
            _ripples.Clear();
            _dischargeRings.Clear();
            _screenBreakFlashTimer = 0f;
            _screenBreakFlashStrength = 0f;
            _screenBreakFlashIsEmp = false;
            _lightSyncAccum = 0f;
        }

        // ---- Public VFX Spawn API (called by ShieldClientNet in both SP & MP) ----

        public void SpawnHitRipple(
            Vector2 hitWorldPos,
            Color shieldColor,
            float intensity,
            bool isSubmarine,
            bool isDome,
            bool isEmp,
            float impactAngleDeg)
        {
            if (_ripples.Count >= MaxRipples)
            {
                _ripples.RemoveAt(0);
            }

            Color col = isEmp ? new Color(170, 120, 255, 255) : shieldColor;
            float clampedInt = Math.Clamp(intensity, 0.25f, 1.8f);

            _ripples.Add(new ActiveRipple
            {
                WorldPos = hitWorldPos,
                Color = col,
                Age = 0f,
                Duration = isSubmarine ? 0.50f : 0.38f,
                StartRadius = isSubmarine ? 24f : (isDome ? 16f : 10f),
                EndRadius = (isSubmarine ? 155f : (isDome ? 95f : 56f)) * (0.75f + clampedInt * 0.35f),
                Intensity = clampedInt,
                ImpactAngleDeg = impactAngleDeg,
                IsEmp = isEmp,
                Kind = RippleKind.Hit
            });
        }

        public void SpawnBreakBurst(
            Vector2 worldPos,
            Color shieldColor,
            bool isSubmarine,
            bool isDome,
            bool isEmp)
        {
            if (_ripples.Count >= MaxRipples)
            {
                _ripples.RemoveAt(0);
            }

            Color col = isEmp ? new Color(210, 110, 255, 255) : new Color(255, 59, 78, 255);
            _ripples.Add(new ActiveRipple
            {
                WorldPos = worldPos,
                Color = col,
                Age = 0f,
                Duration = isSubmarine ? 0.85f : 0.65f,
                StartRadius = isSubmarine ? 55f : 22f,
                EndRadius = isSubmarine ? 360f : (isDome ? 230f : 140f),
                Intensity = isSubmarine ? 1.6f : 1.25f,
                ImpactAngleDeg = 0f,
                IsEmp = isEmp,
                Kind = RippleKind.BreakBurst
            });
        }

        public void SpawnDischargeRing(Vector2 worldPos, float radiusPx, Color shieldColor, float intensity)
        {
            if (_dischargeRings.Count >= MaxDischargeRings)
            {
                _dischargeRings.RemoveAt(0);
            }

            _dischargeRings.Add(new ActiveDischargeRing
            {
                WorldPos = worldPos,
                Color = shieldColor,
                Age = 0f,
                Duration = 0.55f,
                MaxRadius = Math.Clamp(radiusPx, 48f, 500f),
                Intensity = Math.Clamp(intensity, 0.4f, 1.8f)
            });
        }

        public void TriggerScreenBreakFlash(float strength, bool isEmp)
        {
            _screenBreakFlashDuration = 0.75f;
            _screenBreakFlashTimer = _screenBreakFlashDuration;
            _screenBreakFlashStrength = Math.Max(_screenBreakFlashStrength, Math.Clamp(strength, 0.2f, 1.0f));
            _screenBreakFlashIsEmp = isEmp;
        }

        // ---- Per-Frame Client Decay & LightComponent Pulse Sync ----

        private void TickClient(float dt)
        {
            if (dt <= 0f) { return; }

            for (int i = _ripples.Count - 1; i >= 0; i--)
            {
                var r = _ripples[i];
                r.Age += dt;
                if (r.Age >= r.Duration)
                {
                    _ripples.RemoveAt(i);
                }
                else
                {
                    _ripples[i] = r;
                }
            }

            for (int i = _dischargeRings.Count - 1; i >= 0; i--)
            {
                var d = _dischargeRings[i];
                d.Age += dt;
                if (d.Age >= d.Duration)
                {
                    _dischargeRings.RemoveAt(i);
                }
                else
                {
                    _dischargeRings[i] = d;
                }
            }

            if (_screenBreakFlashTimer > 0f)
            {
                _screenBreakFlashTimer = Math.Max(0f, _screenBreakFlashTimer - dt);
                if (_screenBreakFlashTimer <= 0f)
                {
                    _screenBreakFlashStrength = 0f;
                }
            }

            _lightSyncAccum += dt;
            if (_lightSyncAccum >= 0.10f)
            {
                _lightSyncAccum = 0f;
                SyncClientShieldLights();
            }
        }

        private static void SyncClientShieldLights()
        {
            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count == 0) { return; }

            double now = Timing.TotalTime;
            for (int i = 0; i < all.Count; i++)
            {
                var state = all[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed) { continue; }

                var light = item.GetComponent<LightComponent>();
                if (light == null) { continue; }

                bool operational = state.IsOperational;
                bool shouldBeOn = operational && !state.SilentMode && !state.IsCollapsed && !state.IsEmpDisrupted;

                if (shouldBeOn && state.ShieldDef.AutoActivateOnAim)
                {
                    Character? owner = state.OwnerCharacter ?? item.ParentInventory?.Owner as Character;
                    shouldBeOn = owner != null && !owner.Removed && IsDirectionalShieldAimProjecting(owner, state);
                }

                if (shouldBeOn && state.ShieldDef.Category == ShieldCategory.DeployableDome && item.ParentInventory != null)
                {
                    shouldBeOn = false;
                }

                light.IsOn = shouldBeOn;
                if (!shouldBeOn) { continue; }

                float pct = state.NormalizedCharge;
                bool recentHit = (now - state.LastHitTime) < 0.35;

                if (recentHit)
                {
                    light.LightColor = Color.Lerp(state.ShieldDef.ShieldColor, new Color(232, 253, 255, 255), 0.7f);
                    light.PulseFrequency = 8.0f;
                    light.PulseAmount = 0.45f;
                }
                else if (pct < 0.15f)
                {
                    light.LightColor = state.ShieldDef.CollapseColor;
                    light.PulseFrequency = 6.5f;
                    light.PulseAmount = 0.75f;
                }
                else if (pct < 0.40f)
                {
                    light.LightColor = state.ShieldDef.LowColor;
                    light.PulseFrequency = 3.2f;
                    light.PulseAmount = 0.45f;
                }
                else if (state.PhaseMode)
                {
                    light.LightColor = new Color(163, 73, 164, 255);
                    light.PulseFrequency = 0.35f;
                    light.PulseAmount = 0.12f;
                }
                else if (state.OverchargeMode)
                {
                    light.LightColor = Color.Lerp(state.ShieldDef.ShieldColor, Color.White, 0.35f);
                    light.PulseFrequency = 2.4f;
                    light.PulseAmount = 0.30f;
                }
                else
                {
                    light.LightColor = state.ShieldDef.ShieldColor;
                    light.PulseFrequency = 0.65f;
                    light.PulseAmount = 0.16f;
                }
            }
        }

        // ---- Harmony Patch Registration ----

        private static void RegisterPatches(Harmony harmony)
        {
            var subDrawFront = AccessTools.Method(
                typeof(Submarine),
                nameof(Submarine.DrawFront),
                new[] { typeof(SpriteBatch), typeof(bool), typeof(Predicate<MapEntity>) });
            if (subDrawFront != null)
            {
                harmony.Patch(
                    subDrawFront,
                    postfix: new HarmonyMethod(typeof(ShieldWorldRenderer), nameof(SubmarineDrawFrontPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ShieldWorldRenderer: Failed to locate Submarine.DrawFront!");
            }

            var charDraw = AccessTools.Method(
                typeof(Character),
                nameof(Character.Draw),
                new[] { typeof(SpriteBatch), typeof(Camera) });
            if (charDraw != null)
            {
                harmony.Patch(
                    charDraw,
                    postfix: new HarmonyMethod(typeof(ShieldWorldRenderer), nameof(CharacterDrawPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ShieldWorldRenderer: Failed to locate Character.Draw!");
            }

            var hudDraw = AccessTools.Method(
                typeof(CharacterHUD),
                nameof(CharacterHUD.Draw),
                new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) });
            if (hudDraw != null)
            {
                harmony.Patch(
                    hudDraw,
                    postfix: new HarmonyMethod(typeof(ShieldWorldRenderer), nameof(CharacterHudDrawPostfix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("ShieldWorldRenderer: Could not locate CharacterHUD.Draw for break screen flash.");
            }
        }

        // ---- Harmony Postfix: Submarine.DrawFront ----

        private static void SubmarineDrawFrontPostfix(SpriteBatch spriteBatch, bool editing)
        {
            if (editing || spriteBatch == null) { return; }
            var inst = Instance;
            if (inst == null) { return; }
            if (Screen.Selected != GameMain.GameScreen) { return; }

            Camera? cam = GameMain.GameScreen?.Cam;
            if (cam == null) { return; }

            bool hasAnySubWork =
                ShieldStateStore.ActiveSubShields.Count > 0 ||
                ShieldStateStore.ActiveBreachSeals.Count > 0 ||
                ShieldStateStore.ActiveDomes.Count > 0 ||
                inst._ripples.Count > 0 ||
                inst._dischargeRings.Count > 0;
            if (!hasAnySubWork) { return; }

            inst.EnsureTexturesLoaded();

            var saved = CaptureSpriteBatchState(spriteBatch, SpriteSortMode.BackToFront, cam.Transform);
            if (!saved.WasBegun) { return; }

            try
            {
                spriteBatch.End();
                spriteBatch.Begin(
                    SpriteSortMode.Deferred,
                    BlendState.Additive,
                    SamplerState.LinearWrap,
                    DepthStencilState.None,
                    null,
                    null,
                    cam.Transform);

                double now = Timing.TotalTime;
                inst.DrawSubmarineShields(spriteBatch, cam, now);
                inst.DrawBreachSeals(spriteBatch, cam, now);
                inst.DrawSanctuaryDomes(spriteBatch, cam, now);
                inst.DrawRipplesAndDischarges(spriteBatch, cam, now);

                spriteBatch.End();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldWorldRenderer.SubmarineDrawFront error: {ex.Message}");
                try { spriteBatch.End(); } catch { }
            }
            finally
            {
                RestoreSpriteBatchState(spriteBatch, saved);
            }
        }

        // ---- Harmony Postfix: Character.Draw ----

        private static void CharacterDrawPostfix(Character __instance, SpriteBatch spriteBatch, Camera cam)
        {
            var inst = Instance;
            if (inst == null || __instance == null || spriteBatch == null || cam == null) { return; }
            if (__instance.Removed || __instance.IsDead || !__instance.IsHuman) { return; }
            if (Screen.Selected != GameMain.GameScreen) { return; }

            var dirShield = GetRenderableDirectionalShield(__instance);
            var fullShield = PersonalShieldManager.GetActive360Shield(__instance);

            if (dirShield == null && fullShield == null) { return; }

            double now = Timing.TotalTime;
            bool drawFull = fullShield != null && ShouldRenderPersonal360(fullShield, now);
            bool drawDir = dirShield != null;
            if (!drawDir && !drawFull) { return; }

            inst.EnsureTexturesLoaded();

            var saved = CaptureSpriteBatchState(spriteBatch, SpriteSortMode.Deferred, cam.Transform);
            if (!saved.WasBegun) { return; }

            try
            {
                spriteBatch.End();
                spriteBatch.Begin(
                    SpriteSortMode.Deferred,
                    BlendState.Additive,
                    SamplerState.LinearWrap,
                    DepthStencilState.None,
                    null,
                    null,
                    cam.Transform);

                if (drawFull && fullShield != null)
                {
                    inst.DrawPersonal360Shield(spriteBatch, __instance, fullShield, now);
                }
                if (drawDir && dirShield != null)
                {
                    inst.DrawPersonalDirectionalShield(spriteBatch, __instance, dirShield, now);
                }

                spriteBatch.End();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldWorldRenderer.CharacterDraw error: {ex.Message}");
                try { spriteBatch.End(); } catch { }
            }
            finally
            {
                RestoreSpriteBatchState(spriteBatch, saved);
            }
        }

        // ---- Harmony Postfix: CharacterHUD.Draw (Crimson Screen-Edge Break Flash) ----

        private static void CharacterHudDrawPostfix(SpriteBatch spriteBatch, Character character)
        {
            var inst = Instance;
            if (inst == null || spriteBatch == null || inst._screenBreakFlashTimer <= 0f) { return; }
            if (!ReferenceEquals(character, Character.Controlled)) { return; }
            if (GUI.WhiteTexture == null) { return; }

            float norm = Math.Clamp(inst._screenBreakFlashTimer / Math.Max(0.01f, inst._screenBreakFlashDuration), 0f, 1f);
            float alpha = norm * norm * 0.42f * inst._screenBreakFlashStrength;
            if (alpha <= 0.005f) { return; }

            int w = GameMain.GraphicsWidth;
            int h = GameMain.GraphicsHeight;
            if (w <= 0 || h <= 0) { return; }

            Color baseCol = inst._screenBreakFlashIsEmp
                ? new Color(185, 90, 255, 255)
                : new Color(255, 59, 78, 255);

            // Layered soft edge vignette (outer dense strip + wider subtle inner bleed)
            DrawScreenEdgeFrame(spriteBatch, w, h, Math.Max(14, Math.Min(w, h) / 48), baseCol * alpha);
            DrawScreenEdgeFrame(spriteBatch, w, h, Math.Max(34, Math.Min(w, h) / 18), baseCol * (alpha * 0.35f));
        }

        private static void DrawScreenEdgeFrame(SpriteBatch sb, int w, int h, int thickness, Color color)
        {
            Texture2D tex = GUI.WhiteTexture;
            sb.Draw(tex, new Rectangle(0, 0, w, thickness), color);
            sb.Draw(tex, new Rectangle(0, h - thickness, w, thickness), color);
            sb.Draw(tex, new Rectangle(0, thickness, thickness, Math.Max(0, h - thickness * 2)), color);
            sb.Draw(tex, new Rectangle(w - thickness, thickness, thickness, Math.Max(0, h - thickness * 2)), color);
        }

        // ---- Submarine 360 / Phase-Null & Directional Arc Rendering ----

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
                if (state == null || item == null || item.Removed) { continue; }
                if (!state.IsEnabled || state.IsInterferenceDisabled) { continue; }

                Submarine? sub = item.Submarine;
                if (sub == null || sub.Removed) { continue; }
                if (!ShieldMath.TryGetSubmarineEnvelope(sub, padPx, out Vector2 centerWorld, out float rx, out float ry))
                {
                    continue;
                }

                // View-frustum cull with generous padding
                if (!IsBoundsNearWorldView(centerWorld, rx + 80f, ry + 80f, worldView))
                {
                    continue;
                }

                bool isFocusedCore = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional || isFocusedCore)
                {
                    DrawSubmarineDirectionalArc(sb, state, centerWorld, rx, ry, now, isFocusedCore);
                }
                else
                {
                    DrawSubmarine360Shell(sb, state, centerWorld, rx, ry, now);
                }
            }
        }

        private void DrawSubmarine360Shell(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 centerWorld,
            float rx,
            float ry,
            double now)
        {
            Vector2 centerDraw = WorldToDraw(centerWorld);

            // Collapsed / EMP-disrupted reboot flicker preview (faint dashed segments)
            if (!state.IsOperational)
            {
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float pulse = 0.20f + 0.25f * (0.5f + 0.5f * (float)Math.Sin(now * 16.0));
                    Color failCol = (state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor) * pulse;
                    DrawDashedEllipseOutline(sb, centerDraw, rx, ry, EllipseSegments, failCol, 2.5f);
                }
                return;
            }

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            float baseRimAlpha = Math.Clamp((0.55f + hitBoost * 0.40f) * alphaMult, 0.12f, 0.98f);
            float hexAlpha = Math.Clamp((0.20f + hitBoost * 0.35f) * alphaMult, 0.05f, 0.72f);

            // 1. Conformal hex-grid band along the outer hull envelope
            float shellBand = Math.Clamp(Math.Min(rx, ry) * 0.14f, 36f, 78f);
            if (_hexGridTexture != null)
            {
                float uvScroll = (float)(now * 0.045);
                DrawEllipticalHexBand(
                    sb,
                    _hexGridTexture,
                    centerDraw,
                    rx - shellBand,
                    ry - shellBand,
                    rx,
                    ry,
                    EllipseSegments,
                    tint * (hexAlpha * 0.12f),
                    tint * hexAlpha,
                    uvScroll,
                    0.06f);
            }

            // 2. Soft wide additive glow halo + crisp bright outer containment rim
            DrawEllipseOutline(sb, centerDraw, rx, ry, EllipseSegments, tint * (baseRimAlpha * 0.30f), 11f);
            DrawEllipseOutline(sb, centerDraw, rx, ry, EllipseSegments, tint * baseRimAlpha, 3.2f);

            // 3. Subtle inner harmonic contour line
            float breath = 1.0f + 0.004f * (float)Math.Sin(now * 2.4);
            DrawEllipseOutline(sb, centerDraw, (rx - 14f) * breath, (ry - 14f) * breath, EllipseSegments, tint * (baseRimAlpha * 0.32f), 1.5f);

            // 4. Phase-Null stealth ripple ring
            if (state.PhaseMode)
            {
                float phaseWave = (float)((now * 0.35) % 1.0);
                float prx = rx * (0.88f + 0.12f * phaseWave);
                float pry = ry * (0.88f + 0.12f * phaseWave);
                DrawEllipseOutline(sb, centerDraw, prx, pry, 48, new Color(255, 165, 255, 255) * ((1f - phaseWave) * 0.35f), 2.0f);
            }
        }

        private void DrawSubmarineDirectionalArc(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 centerWorld,
            float rx,
            float ry,
            double now,
            bool isFocusedCore = false)
        {
            float effectiveArcDeg = Math.Clamp(
                ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, state.FocusMode),
                15f,
                359f);

            Vector2 centerDraw = WorldToDraw(centerWorld);
            float facingDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);

            // Focused 360° cores trace the EXACT outer hull envelope (rx, ry) — literally the 360° shell minus the unused 250°.
            // Bastion / Retrofit directional emitters wrap conformally just outside (rx, ry) so elongated subs never clip!
            float pad = isFocusedCore ? 0f : (state.ShieldDef.MaxHp >= 1500f ? 18f : 14f);
            float outerRx = rx + pad;
            float outerRy = ry + pad;

            if (!state.IsOperational)
            {
                // Draw subtle conformal rebooting sector outline if collapsed/EMP-disrupted with power
                if ((state.IsCollapsed || state.IsEmpDisrupted) && state.HasPower)
                {
                    float blink = 0.18f + 0.24f * (0.5f + 0.5f * (float)Math.Sin(now * 18.0));
                    Color failCol = (state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor) * blink;
                    DrawDashedEllipticalArcOutline(sb, centerDraw, outerRx, outerRy, facingDeg, effectiveArcDeg, 28, failCol, 2.8f);
                }
                return;
            }

            float bandWidth = isFocusedCore
                ? Math.Clamp(Math.Min(rx, ry) * 0.16f, 44f, 84f)
                : (state.ShieldDef.MaxHp >= 1500f ? 44f : 34f);
            float innerRx = Math.Max(16f, outerRx - bandWidth);
            float innerRy = Math.Max(16f, outerRy - bandWidth);

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            float baseBand = isFocusedCore ? 0.34f : 0.26f;
            float bandAlpha = Math.Clamp((baseBand + hitBoost * 0.36f) * alphaMult, 0.08f, 0.86f);
            float rimAlpha = Math.Clamp(((isFocusedCore ? 0.86f : 0.74f) + hitBoost * 0.26f) * alphaMult, 0.22f, 1.0f);

            const int arcSegments = 32;

            // 1. Soft additive conformal elliptical backing band
            if (GUI.WhiteTexture != null)
            {
                DrawEllipticalArcQuadStrip(
                    sb,
                    GUI.WhiteTexture,
                    centerDraw,
                    innerRx,
                    innerRy,
                    outerRx,
                    outerRy,
                    facingDeg,
                    effectiveArcDeg,
                    arcSegments,
                    tint * (bandAlpha * 0.16f),
                    tint * (bandAlpha * 0.82f),
                    0f,
                    0f,
                    0.06f);
            }

            // 2. Layered tiled scrolled hex-grid texture along the conformal elliptical arc
            if (_hexGridTexture != null)
            {
                DrawEllipticalArcQuadStrip(
                    sb,
                    _hexGridTexture,
                    centerDraw,
                    innerRx,
                    innerRy,
                    outerRx,
                    outerRy,
                    facingDeg,
                    effectiveArcDeg,
                    arcSegments,
                    tint * (bandAlpha * 0.22f),
                    tint * (bandAlpha * (isFocusedCore ? 1.32f : 1.15f)),
                    (float)(now * 0.08),
                    1f / 150f,
                    0.055f);
            }

            // 3. Wide soft additive outer glow halo + crisp outer containment rim + radial end-caps
            DrawEllipticalArcRimAndCaps(
                sb,
                centerDraw,
                innerRx,
                innerRy,
                outerRx,
                outerRy,
                facingDeg,
                effectiveArcDeg,
                arcSegments,
                tint * (rimAlpha * (isFocusedCore ? 0.38f : 0.28f)),
                isFocusedCore ? 13.0f : 9.5f,
                drawCaps: false);

            DrawEllipticalArcRimAndCaps(
                sb,
                centerDraw,
                innerRx,
                innerRy,
                outerRx,
                outerRy,
                facingDeg,
                effectiveArcDeg,
                arcSegments,
                tint * rimAlpha,
                isFocusedCore ? 3.8f : 3.0f,
                drawCaps: true);

            // 4. Subtle inner harmonic contour line matching 360° shell feel
            if (isFocusedCore)
            {
                float breath = 1.0f + 0.004f * (float)Math.Sin(now * 2.4);
                DrawEllipticalArcRimAndCaps(
                    sb,
                    centerDraw,
                    innerRx,
                    innerRy,
                    Math.Max(16f, (outerRx - 14f) * breath),
                    Math.Max(16f, (outerRy - 14f) * breath),
                    facingDeg,
                    effectiveArcDeg,
                    arcSegments,
                    tint * (rimAlpha * 0.36f),
                    1.6f,
                    drawCaps: false);
            }

            // 5. Emitter focal glow at the mounted hardware item itself (skip for interior Focused 360° cores)
            if (!isFocusedCore && state.Item != null && !state.Item.Removed)
            {
                Vector2 emitterDraw = WorldToDraw(state.Item.WorldPosition);
                ShapeExtensions.DrawCircle(sb, emitterDraw, 14f, 16, tint * (rimAlpha * 0.7f), 2.0f);
                if (_uiAtlasTexture != null)
                {
                    float flareScale = 0.38f + 0.08f * (float)Math.Sin(now * 4.5);
                    sb.Draw(
                        _uiAtlasTexture,
                        emitterDraw,
                        RectGlowFlare,
                        tint * (rimAlpha * 0.65f),
                        0f,
                        AtlasFxOrigin,
                        flareScale,
                        SpriteEffects.None,
                        0.04f);
                }
            }
        }

        // ---- Hardlight Breach-Seal Lattice Over Open Gaps ----

        private void DrawBreachSeals(SpriteBatch sb, Camera cam, double now)
        {
            var seals = ShieldStateStore.ActiveBreachSeals;
            if (seals.Count == 0) { return; }

            var gaps = Gap.GapList;
            if (gaps == null || gaps.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;

            for (int i = 0; i < seals.Count; i++)
            {
                var state = seals[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || !state.IsOperational) { continue; }
                Submarine? sub = item.Submarine;
                if (sub == null || sub.Removed) { continue; }

                float sealRadius = state.ShieldDef.RadiusPx > 1f
                    ? state.ShieldDef.RadiusPx
                    : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
                float sealRadiusSq = sealRadius * sealRadius;
                Vector2 emitterWorld = item.WorldPosition;
                Vector2 emitterDraw = WorldToDraw(emitterWorld);

                if (!IsBoundsNearWorldView(emitterWorld, sealRadius + 64f, sealRadius + 64f, worldView))
                {
                    continue;
                }

                Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
                float pulse = 0.72f + 0.28f * (0.5f + 0.5f * (float)Math.Sin(now * 6.5));
                float alpha = Math.Clamp((0.68f + hitBoost * 0.25f) * pulse * alphaMult, 0.2f, 1.0f);

                bool anySealed = false;

                for (int g = 0; g < gaps.Count; g++)
                {
                    var gap = gaps[g];
                    if (gap == null || gap.Removed || gap.Submarine != sub) { continue; }
                    if (gap.IsRoomToRoom || gap.ConnectedDoor != null || gap.Open <= 0.05f) { continue; }

                    Vector2 gapWorld = gap.WorldPosition;
                    if (Vector2.DistanceSquared(emitterWorld, gapWorld) > sealRadiusSq) { continue; }

                    anySealed = true;
                    DrawBreachLattice(sb, emitterDraw, gap, tint, alpha, now);
                }

                if (anySealed)
                {
                    // Subtle projector emitter ring when actively projecting breach patches
                    ShapeExtensions.DrawCircle(sb, emitterDraw, 16f + 3f * pulse, 18, tint * (alpha * 0.7f), 2.0f);
                }
            }
        }

        private void DrawBreachLattice(SpriteBatch sb, Vector2 emitterDraw, Gap gap, Color tint, float alpha, double now)
        {
            float w = Math.Max(18f, gap.Rect.Width);
            float h = Math.Max(18f, gap.Rect.Height);
            Vector2 centerDraw = WorldToDraw(gap.WorldPosition);
            Vector2 tl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y - h * 0.5f);
            Vector2 tr = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y - h * 0.5f);
            Vector2 bl = new Vector2(centerDraw.X - w * 0.5f, centerDraw.Y + h * 0.5f);
            Vector2 br = new Vector2(centerDraw.X + w * 0.5f, centerDraw.Y + h * 0.5f);

            // Translucent hex-grid fill over the breach opening
            Texture2D fillTex = _hexGridTexture ?? GUI.WhiteTexture;
            if (fillTex != null)
            {
                Rectangle dest = new Rectangle((int)Math.Round(tl.X), (int)Math.Round(tl.Y), (int)Math.Round(w), (int)Math.Round(h));
                sb.Draw(fillTex, dest, new Rectangle(0, 0, (int)Math.Max(16, w), (int)Math.Max(16, h)), tint * (alpha * 0.35f));
            }

            // Perimeter glowing hardlight frame
            Color barCol = tint * alpha;
            ShapeExtensions.DrawLine(sb, tl, tr, barCol, 2.5f);
            ShapeExtensions.DrawLine(sb, tr, br, barCol, 2.5f);
            ShapeExtensions.DrawLine(sb, br, bl, barCol, 2.5f);
            ShapeExtensions.DrawLine(sb, bl, tl, barCol, 2.5f);

            // Lattice energy bars across the gap
            float spacing = 14f;
            if (w >= h)
            {
                int bars = Math.Clamp((int)(w / spacing), 2, 16);
                for (int b = 1; b < bars; b++)
                {
                    float x = tl.X + (w * b / bars);
                    ShapeExtensions.DrawLine(sb, new Vector2(x, tl.Y), new Vector2(x, bl.Y), tint * (alpha * 0.78f), 2.0f);
                }
                ShapeExtensions.DrawLine(sb, new Vector2(tl.X, centerDraw.Y), new Vector2(tr.X, centerDraw.Y), tint * (alpha * 0.9f), 2.2f);
            }
            else
            {
                int bars = Math.Clamp((int)(h / spacing), 2, 16);
                for (int b = 1; b < bars; b++)
                {
                    float y = tl.Y + (h * b / bars);
                    ShapeExtensions.DrawLine(sb, new Vector2(tl.X, y), new Vector2(tr.X, y), tint * (alpha * 0.78f), 2.0f);
                }
                ShapeExtensions.DrawLine(sb, new Vector2(centerDraw.X, tl.Y), new Vector2(centerDraw.X, bl.Y), tint * (alpha * 0.9f), 2.2f);
            }

            // Subtle diagonal stabilizer cross + projector beam tether
            ShapeExtensions.DrawLine(sb, tl, br, tint * (alpha * 0.35f), 1.5f);
            ShapeExtensions.DrawLine(sb, tr, bl, tint * (alpha * 0.35f), 1.5f);
            ShapeExtensions.DrawLine(sb, emitterDraw, centerDraw, tint * (alpha * 0.22f), 1.5f);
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
                Vector2 centerWorld = item.WorldPosition;

                if (!IsBoundsNearWorldView(centerWorld, radius + 40f, radius + 40f, worldView))
                {
                    continue;
                }

                Vector2 centerDraw = WorldToDraw(centerWorld);
                Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);

                // 1. Translucent hex-textured dome disc
                if (_hexGridTexture != null)
                {
                    float fillAlpha = Math.Clamp((0.18f + hitBoost * 0.26f) * alphaMult, 0.06f, 0.60f);
                    DrawHexDisc(sb, _hexGridTexture, centerDraw, radius, 40, tint * (fillAlpha * 0.35f), tint * fillAlpha, (float)(now * 0.06), 0.06f);
                }

                // 2. Glowing outer containment rim via GUI.DrawDonutSection
                float rimAlpha = Math.Clamp((0.68f + hitBoost * 0.30f) * alphaMult, 0.22f, 1.0f);
                float domeOuterR = Math.Max(14f, radius);
                float domeInnerR = Math.Max(2f, domeOuterR - 11f);
                GUI.DrawDonutSection(sb, centerDraw, new Barotrauma.Range<float>(domeInnerR, domeOuterR), MathHelper.TwoPi, tint * (rimAlpha * 0.45f), 0.055f, 0f);
                ShapeExtensions.DrawCircle(sb, centerDraw, radius, 48, tint * rimAlpha, 3.0f);

                // 3. Animated outward pulse ring
                float pulseT = (float)((now * 0.55) % 1.0);
                float pulseR = radius * (0.28f + 0.72f * pulseT);
                float pulseA = (1.0f - pulseT) * 0.52f * alphaMult;
                ShapeExtensions.DrawCircle(sb, centerDraw, pulseR, 40, tint * pulseA, 2.2f);

                // 4. Pylon core glow flare
                if (_uiAtlasTexture != null)
                {
                    float s = 0.55f + 0.08f * (float)Math.Sin(now * 4.0);
                    sb.Draw(_uiAtlasTexture, centerDraw, RectGlowFlare, tint * (rimAlpha * 0.7f), 0f, AtlasFxOrigin, s, SpriteEffects.None, 0.045f);
                }
            }
        }

        // ---- Personal Shields (Directional Frontal Arc & 360 Contour) ----

        private static bool IsDirectionalShieldAimProjecting(Character character, ShieldRuntimeState state)
        {
            if (character == null || character.Removed || character.IsDead) { return false; }
            if (!state.ShieldDef.AutoActivateOnAim) { return true; }

            // Local controlled character & authoritative SP read live InputType.Aim for 0-latency feedback;
            // remote MP characters respect server-synced aegis_state bit 9 (IsAimProjecting) without clobbering.
            if (ReferenceEquals(character, Character.Controlled) || AegisShieldsMod.IsAuthoritative)
            {
                return ShieldControlDispatcher.IsCharacterAiming(character);
            }
            return state.IsAimProjecting || ShieldControlDispatcher.IsCharacterAiming(character);
        }

        private static ShieldRuntimeState? GetRenderableDirectionalShield(Character character)
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            if (TryGetRenderableDirectionalSlot(character!, inv.GetItemInLimbSlot(InvSlotType.LeftHand), out var st)) { return st; }
            if (TryGetRenderableDirectionalSlot(character!, inv.GetItemInLimbSlot(InvSlotType.RightHand), out st)) { return st; }
            if (TryGetRenderableDirectionalSlot(character!, inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic), out st)) { return st; }
            if (TryGetRenderableDirectionalSlot(character!, inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), out st)) { return st; }
            return null;
        }

        private static bool TryGetRenderableDirectionalSlot(Character character, Item? item, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            var st = ShieldStateStore.GetOrCreate(item);
            if (st == null || st.ShieldDef.Category != ShieldCategory.PersonalDirectional || !st.IsOperational)
            {
                return false;
            }
            if (!IsDirectionalShieldAimProjecting(character, st))
            {
                return false;
            }
            state = st;
            return true;
        }

        private static bool ShouldRenderPersonal360(ShieldRuntimeState state, double now)
        {
            if (!state.IsOperational) { return false; }
            if (state.SilentMode)
            {
                // Silent Mode suppresses idle contour glow; briefly flash only when taking a hit
                return (now - state.LastHitTime) < 0.45;
            }
            return true;
        }

        private void DrawPersonalDirectionalShield(SpriteBatch sb, Character character, ShieldRuntimeState state, double now)
        {
            Vector2 centerDraw = WorldToDraw(character.WorldPosition);
            float facingDeg = ResolveCharacterFacingDeg(character, state);
            float arcDeg = Math.Clamp(state.ShieldDef.ArcWidthDegrees, 30f, 240f);
            float arcRad = arcDeg * ShieldMath.DegToRad;
            float rotRad = WorldArcToDonutRotation(facingDeg, arcDeg);

            bool isProsthetic = state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisProsthetic, StringComparison.OrdinalIgnoreCase);
            float outerR = isProsthetic ? 50f : 62f;
            float innerR = outerR - (isProsthetic ? 11f : 14f);

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            float bandAlpha = Math.Clamp((0.36f + hitBoost * 0.42f) * alphaMult, 0.14f, 0.90f);
            float rimAlpha = Math.Clamp((0.78f + hitBoost * 0.22f) * alphaMult, 0.30f, 1.0f);

            // Swept directional hardlight buckler arc via GUI.DrawDonutSection
            GUI.DrawDonutSection(sb, centerDraw, new Barotrauma.Range<float>(innerR, outerR), arcRad, tint * bandAlpha, 0.05f, rotRad);

            if (_hexGridTexture != null)
            {
                DrawCircularArcHexBand(
                    sb,
                    _hexGridTexture,
                    centerDraw,
                    innerR,
                    outerR,
                    facingDeg,
                    arcDeg,
                    14,
                    tint * (bandAlpha * 0.35f),
                    tint * (bandAlpha * 1.1f),
                    (float)(now * 0.12),
                    0.048f);
            }

            GUI.DrawDonutSection(sb, centerDraw, new Barotrauma.Range<float>(outerR - 3.5f, outerR + 1.5f), arcRad, tint * rimAlpha, 0.045f, rotRad);
            DrawArcRimAndCaps(sb, centerDraw, innerR, outerR, facingDeg, arcDeg, 16, tint * rimAlpha, 2.2f);

            // Apex glint along center of aimed arc
            if (_uiAtlasTexture != null)
            {
                Vector2 aimDir = ShieldMath.AngleDegToVector(facingDeg);
                Vector2 apexDraw = centerDraw + new Vector2(aimDir.X, -aimDir.Y) * outerR;
                sb.Draw(_uiAtlasTexture, apexDraw, RectGlowFlare, tint * (rimAlpha * 0.55f), 0f, AtlasFxOrigin, 0.26f, SpriteEffects.None, 0.04f);
            }
        }

        private void DrawPersonal360Shield(SpriteBatch sb, Character character, ShieldRuntimeState state, double now)
        {
            Vector2 centerDraw = WorldToDraw(character.WorldPosition);
            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);

            float pct = state.NormalizedCharge;
            double hitAge = now - state.LastHitTime;

            // Clearly visible idle contour at 100% + bright flare-on-hit (Silent Mode suppresses idle to 0%)
            float visibility;
            if (state.SilentMode)
            {
                visibility = (float)Math.Clamp(1.0 - hitAge / 0.45, 0.0, 1.0) * 0.78f;
            }
            else if (pct >= 0.995f && hitAge > 2.2)
            {
                visibility = 0.36f + 0.05f * (float)Math.Sin(now * 2.4);
            }
            else
            {
                float dmgVis = Math.Clamp((1f - pct) * 0.65f + 0.42f, 0.42f, 0.90f);
                visibility = Math.Clamp(Math.Max(dmgVis, 0.40f + hitBoost * 0.58f), 0.36f, 0.98f);
            }

            visibility *= alphaMult;
            if (visibility <= 0.02f) { return; }

            float rx = 38f;
            float ry = 60f;

            // 1. Subtle hex-grid body contour band
            if (_hexGridTexture != null && visibility > 0.12f)
            {
                DrawEllipticalHexBand(
                    sb,
                    _hexGridTexture,
                    centerDraw,
                    rx - 14f,
                    ry - 18f,
                    rx,
                    ry,
                    28,
                    tint * (visibility * 0.14f),
                    tint * (visibility * 0.50f),
                    (float)(now * 0.09),
                    0.055f);
            }

            // 2. Soft halo + crisp glowing contour rim
            DrawEllipseOutline(sb, centerDraw, rx, ry, 32, tint * (visibility * 0.36f), 6.5f);
            DrawEllipseOutline(sb, centerDraw, rx, ry, 32, tint * Math.Clamp(visibility * 1.15f, 0f, 1f), 2.2f);

            // 3. Vanguard Phase-Capacitor Harness: frontal 180-deg efficiency arc + phase-ready pulse
            if (state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdVanguardHarness, StringComparison.OrdinalIgnoreCase))
            {
                float frontFacing = (character.AnimController != null && character.AnimController.Dir < 0f) ? 180f : 0f;
                float frontArcRad = Math.Clamp(state.ShieldDef.FrontArcDegrees, 60f, 240f) * ShieldMath.DegToRad;
                float frontRot = WorldArcToDonutRotation(frontFacing, state.ShieldDef.FrontArcDegrees);
                GUI.DrawDonutSection(sb, centerDraw, new Barotrauma.Range<float>(44f, 49f), frontArcRad, tint * (visibility * 0.55f), 0.05f, frontRot);

                if (state.PhaseCharge >= 35f)
                {
                    float readyPulse = 0.45f + 0.55f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
                    ShapeExtensions.DrawCircle(sb, centerDraw, 48f + 4f * readyPulse, 28, new Color(255, 165, 255, 255) * (0.50f * readyPulse), 2.2f);
                }
            }
        }

        // ---- Impact Ripples, Spark Flares, Shatter Bursts & Vanguard Discharge Rings ----

        private void DrawRipplesAndDischarges(SpriteBatch sb, Camera cam, double now)
        {
            Rectangle worldView = cam.WorldView;

            for (int i = 0; i < _ripples.Count; i++)
            {
                var r = _ripples[i];
                if (!IsBoundsNearWorldView(r.WorldPos, r.EndRadius + 32f, r.EndRadius + 32f, worldView)) { continue; }

                float t = Math.Clamp(r.Age / Math.Max(0.01f, r.Duration), 0f, 1f);
                float easeOut = 1f - (1f - t) * (1f - t);
                float radius = MathHelper.Lerp(r.StartRadius, r.EndRadius, easeOut);
                float alpha = (1f - t) * (1f - t * 0.5f);
                Vector2 posDraw = WorldToDraw(r.WorldPos);

                if (_uiAtlasTexture != null)
                {
                    float rippleScale = (radius * 2f) / 128f;
                    sb.Draw(
                        _uiAtlasTexture,
                        posDraw,
                        RectHitRipple,
                        r.Color * (alpha * 0.92f),
                        t * 1.4f,
                        AtlasFxOrigin,
                        rippleScale,
                        SpriteEffects.None,
                        0.03f);

                    // Fast central spark flash
                    if (t < 0.45f)
                    {
                        float flashAlpha = (1f - t / 0.45f);
                        float flareScale = ((radius * 1.15f) / 128f) * (0.8f + 0.4f * r.Intensity);
                        sb.Draw(
                            _uiAtlasTexture,
                            posDraw,
                            RectGlowFlare,
                            Color.Lerp(r.Color, Color.White, 0.65f) * flashAlpha,
                            -t * 2.0f,
                            AtlasFxOrigin,
                            flareScale,
                            SpriteEffects.None,
                            0.025f);
                    }
                }
                else
                {
                    ShapeExtensions.DrawCircle(sb, posDraw, radius, 28, r.Color * alpha, 2.5f);
                }

                // Directional spark streaks / shatter shards
                if (r.Kind == RippleKind.BreakBurst)
                {
                    // Multi-ring shatter burst
                    ShapeExtensions.DrawCircle(sb, posDraw, radius * 0.72f, 32, r.Color * (alpha * 0.7f), 3.0f);
                    for (int k = 0; k < 10; k++)
                    {
                        float ang = k * (MathHelper.TwoPi / 10f) + t * 0.8f;
                        Vector2 dir = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
                        Vector2 p0 = posDraw + dir * (radius * 0.45f);
                        Vector2 p1 = posDraw + dir * (radius * 1.05f);
                        ShapeExtensions.DrawLine(sb, p0, p1, Color.Lerp(r.Color, Color.White, 0.4f) * alpha, 2.2f);
                    }
                }
                else if (t < 0.35f)
                {
                    float sparkAlpha = 1f - t / 0.35f;
                    float baseAng = -r.ImpactAngleDeg * ShieldMath.DegToRad;
                    for (int s = -2; s <= 2; s++)
                    {
                        float ang = baseAng + s * 0.38f;
                        Vector2 dir = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
                        Vector2 p0 = posDraw + dir * (radius * 0.25f);
                        Vector2 p1 = posDraw + dir * (radius * 0.92f);
                        ShapeExtensions.DrawLine(sb, p0, p1, Color.White * (sparkAlpha * 0.75f), 1.8f);
                    }
                }
            }

            for (int i = 0; i < _dischargeRings.Count; i++)
            {
                var d = _dischargeRings[i];
                if (!IsBoundsNearWorldView(d.WorldPos, d.MaxRadius + 32f, d.MaxRadius + 32f, worldView)) { continue; }

                float t = Math.Clamp(d.Age / Math.Max(0.01f, d.Duration), 0f, 1f);
                float easeOut = 1f - (1f - t) * (1f - t) * (1f - t);
                float outerR = Math.Max(14f, d.MaxRadius * easeOut);
                float innerR = Math.Max(4f, outerR - MathHelper.Lerp(32f, 10f, t));
                float alpha = (1f - t) * Math.Clamp(d.Intensity, 0.5f, 1.2f);
                Vector2 posDraw = WorldToDraw(d.WorldPos);

                GUI.DrawDonutSection(sb, posDraw, new Barotrauma.Range<float>(innerR, outerR), MathHelper.TwoPi, d.Color * (alpha * 0.55f), 0.03f, 0f);
                ShapeExtensions.DrawCircle(sb, posDraw, outerR, 40, Color.Lerp(d.Color, Color.White, 0.5f) * alpha, 3.0f);

                if (_uiAtlasTexture != null)
                {
                    sb.Draw(
                        _uiAtlasTexture,
                        posDraw,
                        RectHitRipple,
                        d.Color * (alpha * 0.85f),
                        t * 2.5f,
                        AtlasFxOrigin,
                        (outerR * 2f) / 128f,
                        SpriteEffects.None,
                        0.025f);
                }
            }
        }

        // ---- Procedural Mesh & Geometry Helpers (Zero-Allocation) ----

        private void DrawEllipticalHexBand(
            SpriteBatch sb,
            Texture2D hexTex,
            Vector2 centerDraw,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            int segments,
            Color innerColor,
            Color outerColor,
            float uvScroll,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 8, MaxMeshQuads);
            float invTile = 1f / 160f;
            float step = MathHelper.TwoPi / segs;

            for (int i = 0; i < segs; i++)
            {
                float a0 = i * step;
                float a1 = (i + 1) * step;
                float c0 = (float)Math.Cos(a0), s0 = (float)Math.Sin(a0);
                float c1 = (float)Math.Cos(a1), s1 = (float)Math.Sin(a1);

                Vector2 out0 = new Vector2(centerDraw.X + outerRx * c0, centerDraw.Y + outerRy * s0);
                Vector2 out1 = new Vector2(centerDraw.X + outerRx * c1, centerDraw.Y + outerRy * s1);
                Vector2 in0 = new Vector2(centerDraw.X + innerRx * c0, centerDraw.Y + innerRy * s0);
                Vector2 in1 = new Vector2(centerDraw.X + innerRx * c1, centerDraw.Y + innerRy * s1);

                int q = i * 4;
                _meshVerts[q + 0] = MakeVert(out0, outerColor, out0.X * invTile + uvScroll, out0.Y * invTile);
                _meshVerts[q + 1] = MakeVert(out1, outerColor, out1.X * invTile + uvScroll, out1.Y * invTile);
                _meshVerts[q + 2] = MakeVert(in0, innerColor, in0.X * invTile + uvScroll, in0.Y * invTile);
                _meshVerts[q + 3] = MakeVert(in1, innerColor, in1.X * invTile + uvScroll, in1.Y * invTile);
            }

            sb.Draw(hexTex, _meshVerts, layerDepth, segs);
        }

        private void DrawEllipticalArcQuadStrip(
            SpriteBatch sb,
            Texture2D tex,
            Vector2 centerDraw,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color innerColor,
            Color outerColor,
            float uvScroll,
            float invTile,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 4, MaxMeshQuads);
            float startWorldDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;

            float deg0 = startWorldDeg;
            Vector2 out0 = SampleDrawEllipsePoint(centerDraw, outerRx, outerRy, deg0);
            Vector2 in0 = SampleDrawEllipsePoint(centerDraw, innerRx, innerRy, deg0);

            for (int i = 0; i < segs; i++)
            {
                float deg1 = startWorldDeg + (i + 1) * stepDeg;
                Vector2 out1 = SampleDrawEllipsePoint(centerDraw, outerRx, outerRy, deg1);
                Vector2 in1 = SampleDrawEllipsePoint(centerDraw, innerRx, innerRy, deg1);

                int q = i * 4;
                if (invTile > 0f)
                {
                    _meshVerts[q + 0] = MakeVert(out0, outerColor, out0.X * invTile + uvScroll, out0.Y * invTile);
                    _meshVerts[q + 1] = MakeVert(out1, outerColor, out1.X * invTile + uvScroll, out1.Y * invTile);
                    _meshVerts[q + 2] = MakeVert(in0, innerColor, in0.X * invTile + uvScroll, in0.Y * invTile);
                    _meshVerts[q + 3] = MakeVert(in1, innerColor, in1.X * invTile + uvScroll, in1.Y * invTile);
                }
                else
                {
                    _meshVerts[q + 0] = MakeVert(out0, outerColor, 0.5f, 0.5f);
                    _meshVerts[q + 1] = MakeVert(out1, outerColor, 0.5f, 0.5f);
                    _meshVerts[q + 2] = MakeVert(in0, innerColor, 0.5f, 0.5f);
                    _meshVerts[q + 3] = MakeVert(in1, innerColor, 0.5f, 0.5f);
                }

                out0 = out1;
                in0 = in1;
            }

            sb.Draw(tex, _meshVerts, layerDepth, segs);
        }

        private static void DrawEllipticalArcRimAndCaps(
            SpriteBatch sb,
            Vector2 centerDraw,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness,
            bool drawCaps)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float endDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;

            Vector2 prevOut = SampleDrawEllipsePoint(centerDraw, outerRx, outerRy, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 curOut = SampleDrawEllipsePoint(centerDraw, outerRx, outerRy, startDeg + i * stepDeg);
                ShapeExtensions.DrawLine(sb, prevOut, curOut, color, thickness);
                prevOut = curOut;
            }

            if (drawCaps)
            {
                Vector2 startIn = SampleDrawEllipsePoint(centerDraw, innerRx, innerRy, startDeg);
                Vector2 startOut = SampleDrawEllipsePoint(centerDraw, outerRx, outerRy, startDeg);
                Vector2 endIn = SampleDrawEllipsePoint(centerDraw, innerRx, innerRy, endDeg);
                Vector2 endOut = SampleDrawEllipsePoint(centerDraw, outerRx, outerRy, endDeg);
                ShapeExtensions.DrawLine(sb, startIn, startOut, color * 0.92f, thickness * 0.85f);
                ShapeExtensions.DrawLine(sb, endIn, endOut, color * 0.92f, thickness * 0.85f);
            }
        }

        private static void DrawDashedEllipticalArcOutline(
            SpriteBatch sb,
            Vector2 centerDraw,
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
            Vector2 prev = SampleDrawEllipsePoint(centerDraw, rx, ry, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 cur = SampleDrawEllipsePoint(centerDraw, rx, ry, startDeg + i * stepDeg);
                if ((i & 1) == 0)
                {
                    ShapeExtensions.DrawLine(sb, prev, cur, color, thickness);
                }
                prev = cur;
            }
        }

        private static Vector2 SampleDrawEllipsePoint(Vector2 centerDraw, float rx, float ry, float worldBearingDeg)
        {
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(rx, ry, worldBearingDeg);
            float drawRad = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
            return new Vector2(centerDraw.X + MathF.Cos(drawRad) * r, centerDraw.Y + MathF.Sin(drawRad) * r);
        }

        private void DrawCircularArcHexBand(
            SpriteBatch sb,
            Texture2D hexTex,
            Vector2 centerDraw,
            float innerR,
            float outerR,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color innerColor,
            Color outerColor,
            float uvScroll,
            float layerDepth)
        {
            int segs = Math.Clamp(segments, 4, MaxMeshQuads);
            float invTile = 1f / 128f;

            // Sweep CW in draw-space (+Y down): world angle decreases from facing + halfArc to facing - halfArc
            // Draw angle corresponding to world angle w is (-w)
            float startDrawRad = -(facingDegWorld + arcWidthDeg * 0.5f) * ShieldMath.DegToRad;
            float sweepRad = arcWidthDeg * ShieldMath.DegToRad;
            float step = sweepRad / segs;

            for (int i = 0; i < segs; i++)
            {
                float a0 = startDrawRad + i * step;
                float a1 = startDrawRad + (i + 1) * step;
                float c0 = (float)Math.Cos(a0), s0 = (float)Math.Sin(a0);
                float c1 = (float)Math.Cos(a1), s1 = (float)Math.Sin(a1);

                Vector2 out0 = new Vector2(centerDraw.X + outerR * c0, centerDraw.Y + outerR * s0);
                Vector2 out1 = new Vector2(centerDraw.X + outerR * c1, centerDraw.Y + outerR * s1);
                Vector2 in0 = new Vector2(centerDraw.X + innerR * c0, centerDraw.Y + innerR * s0);
                Vector2 in1 = new Vector2(centerDraw.X + innerR * c1, centerDraw.Y + innerR * s1);

                int q = i * 4;
                _meshVerts[q + 0] = MakeVert(out0, outerColor, out0.X * invTile + uvScroll, out0.Y * invTile);
                _meshVerts[q + 1] = MakeVert(out1, outerColor, out1.X * invTile + uvScroll, out1.Y * invTile);
                _meshVerts[q + 2] = MakeVert(in0, innerColor, in0.X * invTile + uvScroll, in0.Y * invTile);
                _meshVerts[q + 3] = MakeVert(in1, innerColor, in1.X * invTile + uvScroll, in1.Y * invTile);
            }

            sb.Draw(hexTex, _meshVerts, layerDepth, segs);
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

        private static void DrawDashedEllipseOutline(SpriteBatch sb, Vector2 centerDraw, float rx, float ry, int segments, Color color, float thickness)
        {
            float step = MathHelper.TwoPi / segments;
            Vector2 prev = new Vector2(centerDraw.X + rx, centerDraw.Y);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * step;
                Vector2 cur = new Vector2(centerDraw.X + rx * (float)Math.Cos(a), centerDraw.Y + ry * (float)Math.Sin(a));
                if ((i & 1) == 0)
                {
                    ShapeExtensions.DrawLine(sb, prev, cur, color, thickness);
                }
                prev = cur;
            }
        }

        private static void DrawArcRimAndCaps(
            SpriteBatch sb,
            Vector2 centerDraw,
            float innerR,
            float outerR,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness)
        {
            float startDrawRad = -(facingDegWorld + arcWidthDeg * 0.5f) * ShieldMath.DegToRad;
            float endDrawRad = -(facingDegWorld - arcWidthDeg * 0.5f) * ShieldMath.DegToRad;
            float step = (endDrawRad - startDrawRad) / segments;

            Vector2 prevOuter = centerDraw + new Vector2((float)Math.Cos(startDrawRad), (float)Math.Sin(startDrawRad)) * outerR;
            for (int i = 1; i <= segments; i++)
            {
                float a = startDrawRad + i * step;
                Vector2 curOuter = centerDraw + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * outerR;
                ShapeExtensions.DrawLine(sb, prevOuter, curOuter, color, thickness);
                prevOuter = curOuter;
            }

            // Crisp radial boundary end-caps
            Vector2 dirStart = new Vector2((float)Math.Cos(startDrawRad), (float)Math.Sin(startDrawRad));
            Vector2 dirEnd = new Vector2((float)Math.Cos(endDrawRad), (float)Math.Sin(endDrawRad));
            ShapeExtensions.DrawLine(sb, centerDraw + dirStart * innerR, centerDraw + dirStart * outerR, color * 0.9f, thickness * 0.85f);
            ShapeExtensions.DrawLine(sb, centerDraw + dirEnd * innerR, centerDraw + dirEnd * outerR, color * 0.9f, thickness * 0.85f);
        }

        // ---- Color, Angle & Bounds Math Helpers ----

        /// <summary>
        /// Converts a Barotrauma world-space arc (centered on <paramref name="facingDegWorld"/> with +Y UP)
        /// into the exact <c>rotationRad</c> expected by <see cref="GUI.DrawDonutSection"/> (which starts at
        /// screen-UP (0,-1) and sweeps clockwise in +Y DOWN space).
        /// </summary>
        internal static float WorldArcToDonutRotation(float facingDegWorld, float arcWidthDeg)
        {
            float startWorldRad = (facingDegWorld + arcWidthDeg * 0.5f) * ShieldMath.DegToRad;
            return MathHelper.PiOver2 - startWorldRad;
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

            if (state.PhaseMode)
            {
                result = Color.Lerp(result, new Color(200, 120, 255, 255), 0.45f);
                alphaMult *= 0.52f;
            }
            else if (state.OverchargeMode)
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
                Vector2 delta = character.CursorWorldPosition - character.WorldPosition;
                if (delta.LengthSquared() > 4f)
                {
                    return ShieldMath.VectorToAngleDeg(delta);
                }
            }
            return state.FacingAngleDeg;
        }

        private static Vector2 WorldToDraw(Vector2 worldPos)
        {
            return new Vector2(worldPos.X, -worldPos.Y);
        }

        private static bool IsBoundsNearWorldView(Vector2 centerWorld, float halfW, float halfH, Rectangle worldView)
        {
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

        // ---- Texture Loading & Cleanup ----

        private void EnsureTexturesLoaded()
        {
            if (_texturesAttempted) { return; }
            _texturesAttempted = true;

            try
            {
                var pkg = AegisShieldsMod.OwnPackage ?? ShieldDefinitions.FindOwnContentPackage();
                string? modDir = pkg?.Dir;
                if (string.IsNullOrEmpty(modDir))
                {
                    AegisShieldsMod.LogWarning("ShieldWorldRenderer: OwnPackage.Dir unavailable; using geometric fallback visuals.");
                    return;
                }

                string hexPath = Path.Combine(modDir, "Content", "Textures", "hex_grid.png");
                if (File.Exists(hexPath))
                {
                    _hexGridTexture = TextureLoader.FromFile(hexPath, compress: false, mipmap: false);
                }
                else
                {
                    AegisShieldsMod.LogWarning($"ShieldWorldRenderer: Missing texture at {hexPath}");
                }

                string atlasPath = Path.Combine(modDir, "Content", "Textures", "AegisUIAtlas.png");
                if (File.Exists(atlasPath))
                {
                    _uiAtlasTexture = TextureLoader.FromFile(atlasPath, compress: false, mipmap: false);
                }
                else
                {
                    AegisShieldsMod.LogWarning($"ShieldWorldRenderer: Missing texture at {atlasPath}");
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldWorldRenderer texture load warning: {ex.Message}");
            }
        }

        private void DisposeTextures()
        {
            try
            {
                if (_hexGridTexture != null && !_hexGridTexture.IsDisposed)
                {
                    _hexGridTexture.Dispose();
                }
            }
            catch { }
            _hexGridTexture = null;

            try
            {
                if (_uiAtlasTexture != null && !_uiAtlasTexture.IsDisposed)
                {
                    _uiAtlasTexture.Dispose();
                }
            }
            catch { }
            _uiAtlasTexture = null;
            _texturesAttempted = false;
        }

        // ---- SpriteBatch State Capture & Restore ----

        private static void ResolveSpriteBatchFields()
        {
            if (_sbFieldsResolved) { return; }
            _sbFieldsResolved = true;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            Type sbType = typeof(SpriteBatch);
            _sbBeginCalledField = sbType.GetField("_beginCalled", flags);
            _sbSortModeField = sbType.GetField("_sortMode", flags);
            _sbBlendStateField = sbType.GetField("_blendState", flags);
            _sbSamplerStateField = sbType.GetField("_samplerState", flags);
            _sbDepthStencilField = sbType.GetField("_depthStencilState", flags);
            _sbRasterizerField = sbType.GetField("_rasterizerState", flags);
            _sbMatrixField = sbType.GetField("_matrix", flags);
        }

        private static SavedSpriteBatchState CaptureSpriteBatchState(SpriteBatch sb, SpriteSortMode fallbackSort, Matrix fallbackTransform)
        {
            var s = new SavedSpriteBatchState
            {
                WasBegun = true,
                SortMode = fallbackSort,
                BlendState = BlendState.NonPremultiplied,
                SamplerState = null,
                DepthStencilState = DepthStencilState.None,
                RasterizerState = null,
                Effect = null,
                TransformMatrix = fallbackTransform
            };

            try
            {
                if (_sbBeginCalledField != null && _sbBeginCalledField.GetValue(sb) is bool begun)
                {
                    s.WasBegun = begun;
                }
                if (_sbSortModeField != null && _sbSortModeField.GetValue(sb) is SpriteSortMode sm)
                {
                    s.SortMode = sm;
                }
                if (_sbBlendStateField != null)
                {
                    s.BlendState = _sbBlendStateField.GetValue(sb) as BlendState ?? BlendState.NonPremultiplied;
                }
                if (_sbSamplerStateField != null)
                {
                    s.SamplerState = _sbSamplerStateField.GetValue(sb) as SamplerState;
                }
                if (_sbDepthStencilField != null)
                {
                    s.DepthStencilState = _sbDepthStencilField.GetValue(sb) as DepthStencilState ?? DepthStencilState.None;
                }
                if (_sbRasterizerField != null)
                {
                    s.RasterizerState = _sbRasterizerField.GetValue(sb) as RasterizerState;
                }
                if (_sbMatrixField != null)
                {
                    s.TransformMatrix = _sbMatrixField.GetValue(sb) as Matrix? ?? fallbackTransform;
                }
                s.Effect = sb.GetCurrentEffect();
            }
            catch
            {
                // Fall back to verified Barotrauma GameScreen defaults
            }

            return s;
        }

        private static void RestoreSpriteBatchState(SpriteBatch sb, SavedSpriteBatchState saved)
        {
            if (!saved.WasBegun) { return; }
            try
            {
                sb.Begin(
                    saved.SortMode,
                    saved.BlendState,
                    saved.SamplerState,
                    saved.DepthStencilState,
                    saved.RasterizerState,
                    saved.Effect,
                    saved.TransformMatrix);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldWorldRenderer failed to restore SpriteBatch: {ex.Message}");
            }
        }
    }
}

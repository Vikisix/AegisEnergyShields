using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using Barotrauma.Lights;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Post-lighting additive world-space renderer for all Aegis Energy Shield archetypes,
    /// hooked via a Harmony Postfix on <see cref="LightManager.DebugDrawVertices"/> (inside
    /// <c>GameScreen.DrawMap</c> after <c>LightMap</c> multiplication and before <c>LosEffect</c>):
    /// <list type="bullet">
    ///   <item><description>Submarine &amp; Outpost Base (Aegis-360) &amp; Heavy (Aegis-720) conformal elliptical hex-grid containment shells and Focus Mode arcs.</description></item>
    ///   <item><description>Bastion Turret &amp; Exterior Retrofit turret-anchored local circular shield umbrellas, rotating turret barrels, and lockstep emissive glow.</description></item>
    ///   <item><description>Hardlight Breach-Seal emerald lattice bars across actively sealed exterior <see cref="Gap"/>s.</description></item>
    ///   <item><description>Sanctuary Deployable Dome adjustable translucent hex dome + animated pulse ring.</description></item>
    ///   <item><description>Personal Directional hardlight arcs &amp; Personal 360-deg contour auras.</description></item>
    ///   <item><description>Localized impact ripples, spark glow flares, collapse shatter bursts, Vanguard discharge waves, positional distortion pulses, and crimson screen-edge flash.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldWorldRenderer
    {
        public static ShieldWorldRenderer? Instance { get; private set; }

        private static readonly Rectangle RectHitRipple = new Rectangle(0, 256, 128, 128);
        private static readonly Rectangle RectGlowFlare = new Rectangle(128, 256, 128, 128);
        private static readonly Vector2 AtlasFxOrigin = new Vector2(64f, 64f);

        // Rotating turret barrel sprites inside SubShieldTurrets.png (shared with Item.Sprite.Texture — never disposed by us)
        private static readonly Identifier PrefabIdSubEmitterSmall = new Identifier(ShieldDefinitions.IdSubEmitterSmall);
        private static readonly Identifier PrefabIdSubEmitterLarge = new Identifier(ShieldDefinitions.IdSubEmitterLarge);
        private static readonly Rectangle RectSmallTurretBarrel = new Rectangle(384, 0, 128, 256);
        private static readonly Vector2 OriginSmallTurretBarrel = new Vector2(64f, 256f * 0.78f);
        private static readonly Rectangle RectLargeTurretBarrel = new Rectangle(704, 256, 256, 384);
        private static readonly Vector2 OriginLargeTurretBarrel = new Vector2(128f, 384f * 0.78f);
        private const float TurretVisualSlewSpeedDegPerSec = 220f;

        private const int MaxRipples = 96;
        private const int MaxDischargeRings = 24;
        private const int MaxCyberArcBolts = 32;
        private const int MaxBladeSlashes = 32;
        private const int MaxBladeEmbers = 96;
        private const int BladeTrailSampleCount = 6;
        private const int BladePolylineSegments = 7;
        private const int BladePolylineVertCount = BladePolylineSegments + 1;
        private const float CyberArcBoltDurationSec = 0.22f;
        private const float BladeSlashDurationSec = 0.18f;
        private const float BladeIgniteDurationSec = 0.22f;
        private const float BladeCollapseDurationSec = 0.14f;
        private const float BladeTrailSampleIntervalSec = 0.016f;
        private const float BladeTrailMaxAgeSec = 0.13f;
        private const int RoundedBoxEdgeSegments = 6;
        private const int RoundedBoxCornerSegments = 8;
        private const int RoundedBoxTotalSegments = (RoundedBoxEdgeSegments + RoundedBoxCornerSegments) * 4;
        private const int MaxMeshQuads = 72;

        // Heavy Bulwark body-anchored arc geometry for aegis_prosthetic_arm (single source of truth in ShieldMath)
        internal const float ProstheticDefaultRadiusPx = ShieldMath.ProstheticDefaultRadiusPx;
        internal const float ProstheticArcCenterBackOffsetPx = ShieldMath.ProstheticArcCenterBackOffsetPx;
        internal const float ProstheticArcInnerRatio = ShieldMath.ProstheticArcInnerRatio;
        internal const float ProstheticArcFeatherRatio = ShieldMath.ProstheticArcFeatherRatio;
        private const float ProstheticEmitterForwardOffsetPx = 4f;

        private static readonly InvSlotType[] DirectionalRenderSlots =
        {
            InvSlotType.LeftHand,
            InvSlotType.RightHand,
            InvSlotType.LeftHandProsthetic,
            InvSlotType.RightHandProsthetic
        };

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

        private struct ActiveCyberArcBolt
        {
            public Vector2 StartWorld;
            public Vector2 EndWorld;
            public byte ChainCount;
            public Vector2 Chain1World;
            public Vector2 Chain2World;
            public Color Color;
            public bool IsOverload;
            public bool IsFulgurium;
            public bool IsDarkCore;
            public uint Seed;
            public float Age;
            public float Duration;
        }

        private struct ActiveBladeSlash
        {
            public Vector2 StartWorld;
            public Vector2 EndWorld;
            public Color Color;
            public bool IsDisrupt;
            public bool IsFulgurium;
            public bool IsDarkCore;
            public float Age;
            public float Duration;
        }

        private struct BladeTrailSample
        {
            public Vector2 HiltWorld;
            public Vector2 TipWorld;
            public float Age;
        }

        [InlineArray(BladeTrailSampleCount)]
        private struct BladeTrailRing
        {
            private BladeTrailSample _element0;
        }

        private struct BladeAnimState
        {
            public float IgnitionProgress;
            public float AgitationSmoothed;
            public float TipSpeedPxPerSec;
            public Vector2 PrevTipWorld;
            public bool HasPrevTip;
            public bool WasPowered;
            public ProstheticWeaponManager.FuelRodKind LastRodKind;
            public ProstheticWeaponManager.FuelRodProfile LastProfile;
            public float EmberSpawnAccum;
            public float CrackleSfxCooldown;
            public float TrailSampleAccum;
            public int TrailCount;
            public BladeTrailRing Trail;
            public double LastSeenTime;
        }

        private struct ActiveBladeEmber
        {
            public Vector2 WorldPos;
            public Vector2 VelocityWorld;
            public Color Color;
            public Color CoreColor;
            public float Size;
            public float Age;
            public float Duration;
            public bool IsDarkCore;
            public bool IsStreak;
        }

        private struct SmoothedPersonalAura
        {
            public Vector2 RelCenterWorld;
            public float AxisAngleRad;
            public float MajorRadiusPx;
            public float MinorRadiusPx;
            public double LastUpdateTime;
        }

        private readonly List<ActiveRipple> _ripples = new List<ActiveRipple>(MaxRipples);
        private readonly List<ActiveDischargeRing> _dischargeRings = new List<ActiveDischargeRing>(MaxDischargeRings);
        private readonly List<ActiveCyberArcBolt> _cyberArcBolts = new List<ActiveCyberArcBolt>(MaxCyberArcBolts);
        private readonly List<ActiveBladeSlash> _bladeSlashes = new List<ActiveBladeSlash>(MaxBladeSlashes);
        private readonly List<ActiveBladeEmber> _bladeEmbers = new List<ActiveBladeEmber>(MaxBladeEmbers);
        private readonly VertexPositionColorTexture[] _meshVerts = new VertexPositionColorTexture[MaxMeshQuads * 4];
        private readonly HashSet<ushort> _projectingSealIds = new HashSet<ushort>();
        private readonly Dictionary<ushort, float> _visualBarrelAngles = new Dictionary<ushort, float>();
        private readonly Dictionary<ushort, SmoothedPersonalAura> _personalAuraCache = new Dictionary<ushort, SmoothedPersonalAura>();
        private readonly Dictionary<ushort, BladeAnimState> _bladeAnimStates = new Dictionary<ushort, BladeAnimState>();
        private readonly List<ushort> _stalePersonalAuraIds = new List<ushort>(16);
        private uint _cyberVfxSeedCounter = 1u;

        private Texture2D? _hexGridTexture;
        private Texture2D? _uiAtlasTexture;
        private double _nextTextureRetryTime;

        private float _screenBreakFlashTimer;
        private float _screenBreakFlashDuration = 0.75f;
        private float _screenBreakFlashStrength;
        private bool _screenBreakFlashIsEmp;
        private float _lightSyncAccum;
        private float _personalAuraPruneAccum;
        private bool _initialized;

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            RegisterPatches(harmony);

            ShieldEventHub.OnClientTick += TickClient;
            ShieldEventHub.OnRoundStarted += ClearTransientVfx;
            ShieldEventHub.OnRoundEnded += ClearTransientVfx;
        }

        public void OnLoadCompleted()
        {
            // Allow an immediate texture load retry once all content packages are ready
            _nextTextureRetryTime = 0.0;
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnClientTick -= TickClient;
            ShieldEventHub.OnRoundStarted -= ClearTransientVfx;
            ShieldEventHub.OnRoundEnded -= ClearTransientVfx;

            ClearTransientVfx();
            DisposeTextures();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void ClearTransientVfx()
        {
            _ripples.Clear();
            _dischargeRings.Clear();
            _cyberArcBolts.Clear();
            _bladeSlashes.Clear();
            _bladeEmbers.Clear();
            _projectingSealIds.Clear();
            _visualBarrelAngles.Clear();
            _personalAuraCache.Clear();
            _bladeAnimStates.Clear();
            _stalePersonalAuraIds.Clear();
            _screenBreakFlashTimer = 0f;
            _screenBreakFlashStrength = 0f;
            _screenBreakFlashIsEmp = false;
            _lightSyncAccum = 0f;
            _personalAuraPruneAccum = 0f;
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

        public void EnqueueCyberArcBolt(
            Vector2 startWorld,
            Vector2 endWorld,
            byte chainCount,
            Vector2 chain1World,
            Vector2 chain2World,
            Color arcColor,
            bool isOverload,
            bool isFulgurium,
            bool isDarkCore = false)
        {
            if (!float.IsFinite(startWorld.X) || !float.IsFinite(startWorld.Y) ||
                !float.IsFinite(endWorld.X) || !float.IsFinite(endWorld.Y))
            {
                return;
            }

            if (_cyberArcBolts.Count >= MaxCyberArcBolts)
            {
                _cyberArcBolts.RemoveAt(0);
            }

            byte clampedChains = (byte)Math.Clamp((int)chainCount, 0, 2);
            if (clampedChains >= 1 && (!float.IsFinite(chain1World.X) || !float.IsFinite(chain1World.Y)))
            {
                clampedChains = 0;
            }
            if (clampedChains >= 2 && (!float.IsFinite(chain2World.X) || !float.IsFinite(chain2World.Y)))
            {
                clampedChains = 1;
            }

            Color resolvedColor = arcColor.A == 0
                ? (isDarkCore
                    ? new Color(20, 24, 30, 255)
                    : (isFulgurium ? new Color(255, 122, 26, 255) : new Color(82, 255, 122, 255)))
                : arcColor;

            _cyberArcBolts.Add(new ActiveCyberArcBolt
            {
                StartWorld = startWorld,
                EndWorld = endWorld,
                ChainCount = clampedChains,
                Chain1World = chain1World,
                Chain2World = chain2World,
                Color = resolvedColor,
                IsOverload = isOverload,
                IsFulgurium = isFulgurium,
                IsDarkCore = isDarkCore,
                Seed = unchecked(++_cyberVfxSeedCounter * 747796405u + 2891336453u),
                Age = 0f,
                Duration = CyberArcBoltDurationSec
            });
        }

        public void EnqueueBladeSlash(
            Vector2 startWorld,
            Vector2 endWorld,
            Color slashColor,
            bool isDisrupt,
            bool isFulgurium,
            bool isDarkCore = false)
        {
            if (!float.IsFinite(startWorld.X) || !float.IsFinite(startWorld.Y) ||
                !float.IsFinite(endWorld.X) || !float.IsFinite(endWorld.Y))
            {
                return;
            }

            if (_bladeSlashes.Count >= MaxBladeSlashes)
            {
                _bladeSlashes.RemoveAt(0);
            }

            Color resolvedColor = slashColor.A == 0
                ? (isDarkCore
                    ? new Color(20, 24, 30, 255)
                    : (isFulgurium ? new Color(255, 122, 26, 255) : new Color(82, 255, 122, 255)))
                : slashColor;

            _bladeSlashes.Add(new ActiveBladeSlash
            {
                StartWorld = startWorld,
                EndWorld = endWorld,
                Color = resolvedColor,
                IsDisrupt = isDisrupt,
                IsFulgurium = isFulgurium,
                IsDarkCore = isDarkCore,
                Age = 0f,
                Duration = BladeSlashDurationSec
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

            for (int i = _cyberArcBolts.Count - 1; i >= 0; i--)
            {
                var b = _cyberArcBolts[i];
                b.Age += dt;
                if (b.Age >= b.Duration)
                {
                    _cyberArcBolts.RemoveAt(i);
                }
                else
                {
                    _cyberArcBolts[i] = b;
                }
            }

            for (int i = _bladeSlashes.Count - 1; i >= 0; i--)
            {
                var s = _bladeSlashes[i];
                s.Age += dt;
                if (s.Age >= s.Duration)
                {
                    _bladeSlashes.RemoveAt(i);
                }
                else
                {
                    _bladeSlashes[i] = s;
                }
            }

            if (_bladeEmbers.Count > 0)
            {
                float drag = MathF.Exp(-dt * 3.8f);
                for (int i = _bladeEmbers.Count - 1; i >= 0; i--)
                {
                    var e = _bladeEmbers[i];
                    e.Age += dt;
                    if (e.Age >= e.Duration)
                    {
                        _bladeEmbers.RemoveAt(i);
                        continue;
                    }
                    e.WorldPos += e.VelocityWorld * dt;
                    e.VelocityWorld *= drag;
                    e.VelocityWorld.Y += (e.IsStreak ? 14f : 28f) * dt;
                    _bladeEmbers[i] = e;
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

            TickTurretBarrelSlew(dt);
            TickBladeAnimations(dt);

            _personalAuraPruneAccum += dt;
            if (_personalAuraPruneAccum >= 5.0f)
            {
                _personalAuraPruneAccum = 0f;
                PruneStalePersonalAuras(Timing.TotalTime);
            }

            _lightSyncAccum += dt;
            if (_lightSyncAccum >= 0.10f)
            {
                _lightSyncAccum = 0f;
                SyncClientShieldLights();
            }
        }

        private void PruneStalePersonalAuras(double now)
        {
            if (_personalAuraCache.Count > 0)
            {
                _stalePersonalAuraIds.Clear();
                foreach (var kv in _personalAuraCache)
                {
                    if (now - kv.Value.LastUpdateTime > 5.0)
                    {
                        _stalePersonalAuraIds.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _stalePersonalAuraIds.Count; i++)
                {
                    _personalAuraCache.Remove(_stalePersonalAuraIds[i]);
                }
                _stalePersonalAuraIds.Clear();
            }

            if (_bladeAnimStates.Count > 0)
            {
                _stalePersonalAuraIds.Clear();
                foreach (var kv in _bladeAnimStates)
                {
                    if (now - kv.Value.LastSeenTime > 5.0)
                    {
                        _stalePersonalAuraIds.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _stalePersonalAuraIds.Count; i++)
                {
                    _bladeAnimStates.Remove(_stalePersonalAuraIds[i]);
                }
                _stalePersonalAuraIds.Clear();
            }
        }

        private void TickBladeAnimations(float dt)
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            double now = Timing.TotalTime;
            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                if (right != null && !right.Removed && !right.IsHidden && ProstheticWeaponManager.IsBladeWeapon(right))
                {
                    TickSingleBladeAnimation(c, right, isRightHand: true, dt, now);
                }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                if (left != null && !left.Removed && !left.IsHidden && !ReferenceEquals(left, right) &&
                    ProstheticWeaponManager.IsBladeWeapon(left))
                {
                    TickSingleBladeAnimation(c, left, isRightHand: false, dt, now);
                }
            }
        }

        private void TickSingleBladeAnimation(Character character, Item item, bool isRightHand, float dt, double now)
        {
            ushort id = item.ID;
            bool hadState = _bladeAnimStates.TryGetValue(id, out BladeAnimState st);
            bool isFreshDeploy = !hadState || (now - st.LastSeenTime) > 0.35;

            bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;

            ComputeEnergyBladeGeometry(
                character, item, isRightHand,
                out Vector2 fwdDraw, out Vector2 perpDraw,
                out Vector2 emitterPosDraw, out Vector2 bladeStartDraw,
                out _, out _, out Vector2 bladeTipDraw, out _);

            Vector2 hiltWorld = new Vector2(bladeStartDraw.X, -bladeStartDraw.Y);
            Vector2 tipWorld = new Vector2(bladeTipDraw.X, -bladeTipDraw.Y);
            Vector2 emitterWorld = new Vector2(emitterPosDraw.X, -emitterPosDraw.Y);
            Vector2 fwdWorld = new Vector2(fwdDraw.X, -fwdDraw.Y);
            Vector2 perpWorld = new Vector2(perpDraw.X, -perpDraw.Y);

            // Track world-space tip speed (enables live swing trails & bursts on both SP and remote MP clients)
            if (!isFreshDeploy && st.HasPrevTip && dt > 1e-4f)
            {
                float rawSpeed = Vector2.Distance(tipWorld, st.PrevTipWorld) / dt;
                if (!float.IsFinite(rawSpeed) || rawSpeed > 4000f)
                {
                    rawSpeed = 0f;
                    st.TrailCount = 0;
                }
                st.TipSpeedPxPerSec = MathHelper.Lerp(st.TipSpeedPxPerSec, rawSpeed, Math.Clamp(dt * 18f, 0f, 1f));
            }
            else
            {
                st.TipSpeedPxPerSec = 0f;
                st.TrailCount = 0;
            }
            st.PrevTipWorld = tipWorld;
            st.HasPrevTip = true;

            // Age existing swing trail samples and prune expired tail samples
            if (st.TrailCount > 0)
            {
                for (int k = 0; k < st.TrailCount; k++)
                {
                    BladeTrailSample sample = st.Trail[k];
                    sample.Age += dt;
                    st.Trail[k] = sample;
                }
                while (st.TrailCount > 0 && st.Trail[st.TrailCount - 1].Age >= BladeTrailMaxAgeSec)
                {
                    st.TrailCount--;
                }
            }

            // Detect deploy / power-on / rod hot-swap ignition vs fuel-exhaustion sputter-collapse
            if (hasPower)
            {
                bool rodSwapped = st.WasPowered &&
                                  st.LastRodKind != ProstheticWeaponManager.FuelRodKind.None &&
                                  st.LastRodKind != profile.Kind;
                bool justIgnited = isFreshDeploy || !st.WasPowered || rodSwapped;

                if (justIgnited)
                {
                    st.IgnitionProgress = rodSwapped ? 0.12f : 0.02f;
                    st.CrackleSfxCooldown = 0.65f + (1f - Math.Clamp(profile.Instability, 0f, 1f)) * 1.4f;
                    st.EmberSpawnAccum = 0f;

                    float ignitePitch = Math.Clamp(0.95f + profile.Instability * 0.22f, 0.85f, 1.35f);
                    ShieldClientNet.Instance?.PlayShieldSound("EnergyBladeIgnite", emitterWorld, volumeScale: 1.0f, freqOverride: ignitePitch);

                    bool allowIgniteBurst = ShieldMath.ShouldSpawnIdleBladeEmbers(
                        isRightHand,
                        ShieldControlDispatcher.IsCharacterAiming(character),
                        isSwinging: false);
                    if (allowIgniteBurst)
                    {
                        int burstCount = 3 + (int)MathF.Round(profile.Instability * 4f);
                        for (int b = 0; b < burstCount; b++)
                        {
                            SpawnBladeEmber(emitterWorld, fwdWorld, perpWorld, in profile, isCollarVent: false, isSwingBurst: true);
                        }
                    }
                }

                st.IgnitionProgress = Math.Min(1f, st.IgnitionProgress + dt / BladeIgniteDurationSec);
                st.WasPowered = true;
                st.LastRodKind = profile.Kind;
                st.LastProfile = profile;
            }
            else
            {
                if (st.IgnitionProgress > 0f)
                {
                    st.IgnitionProgress = Math.Max(0f, st.IgnitionProgress - dt / BladeCollapseDurationSec);
                }
                st.WasPowered = false;
                st.LastRodKind = ProstheticWeaponManager.FuelRodKind.None;
            }

            ProstheticWeaponManager.FuelRodProfile activeProfile = hasPower ? profile : st.LastProfile;
            var melee = item.GetComponent<MeleeWeapon>();
            bool isSwinging = (melee != null && (melee.Hitting || melee.hitPos > 0.05f)) || st.TipSpeedPxPerSec > 220f;
            bool isAiming = ShieldControlDispatcher.IsCharacterAiming(character);
            var agitation = ProstheticWeaponManager.ComputeBladeAgitation(
                in activeProfile,
                hasPower ? condRatio : 0f,
                isAiming,
                isSwinging);

            float targetAgit = agitation.EffectiveInstability;
            float smoothRate = targetAgit >= st.AgitationSmoothed ? 16.0f : 4.5f;
            st.AgitationSmoothed = MathHelper.Lerp(st.AgitationSmoothed, targetAgit, Math.Clamp(dt * smoothRate, 0f, 1f));

            // Record live world-space swing ribbon samples while moving/swinging
            if (st.IgnitionProgress > 0.20f && (isSwinging || st.TipSpeedPxPerSec > 180f))
            {
                st.TrailSampleAccum += dt;
                if (st.TrailCount == 0 || st.TrailSampleAccum >= BladeTrailSampleIntervalSec)
                {
                    st.TrailSampleAccum = 0f;
                    float extFrac = EaseOutCubic(st.IgnitionProgress);
                    Vector2 extTipWorld = Vector2.Lerp(hiltWorld, tipWorld, extFrac);
                    int maxIdx = Math.Min(st.TrailCount, BladeTrailSampleCount - 1);
                    for (int k = maxIdx; k > 0; k--)
                    {
                        st.Trail[k] = st.Trail[k - 1];
                    }
                    st.Trail[0] = new BladeTrailSample
                    {
                        HiltWorld = hiltWorld,
                        TipWorld = extTipWorld,
                        Age = 0f
                    };
                    if (st.TrailCount < BladeTrailSampleCount)
                    {
                        st.TrailCount++;
                    }
                }
            }

            // Instability-driven world-space spark/ember shedding + swing tip fling bursts
            if (hasPower && st.IgnitionProgress > 0.35f && agitation.SparkRatePerSec > 0f &&
                ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand, isAiming, isSwinging))
            {
                float rate = agitation.SparkRatePerSec * (isSwinging ? 1.55f : 1.0f);
                st.EmberSpawnAccum += rate * dt;
                int spawned = 0;
                float extFrac = EaseOutCubic(st.IgnitionProgress);
                Vector2 extTipWorld = Vector2.Lerp(hiltWorld, tipWorld, extFrac);

                while (st.EmberSpawnAccum >= 1f && spawned < 4)
                {
                    st.EmberSpawnAccum -= 1f;
                    spawned++;

                    uint rSeed = unchecked(++_cyberVfxSeedCounter * 747796405u + id * 2246822519u);
                    float u01 = 0.5f + 0.5f * HashSignedUnit(rSeed);
                    bool collarVent = agitation.CollarVentIntensity > 0.30f && u01 < 0.28f;
                    Vector2 spawnPos = collarVent
                        ? emitterWorld
                        : (isSwinging && u01 > 0.55f
                            ? extTipWorld
                            : Vector2.Lerp(hiltWorld, extTipWorld, 0.12f + 0.84f * u01));
                    SpawnBladeEmber(spawnPos, fwdWorld, perpWorld, in profile, collarVent, isSwinging);
                }

                if (st.EmberSpawnAccum > 4f)
                {
                    st.EmberSpawnAccum = 4f;
                }
            }

            // Subtle periodic one-shot electric crackle SFX (only for unstable rods / dying fuel: eff >= 0.45)
            if (hasPower && st.IgnitionProgress > 0.70f && agitation.EffectiveInstability >= 0.45f)
            {
                st.CrackleSfxCooldown -= dt;
                if (st.CrackleSfxCooldown <= 0f)
                {
                    float normUnstable = Math.Clamp((agitation.EffectiveInstability - 0.45f) / 1.05f, 0f, 1f);
                    float baseInterval = MathHelper.Lerp(3.5f, 0.9f, normUnstable);
                    float jitterMult = 0.75f + 0.50f * (0.5f + 0.5f * HashSignedUnit(unchecked(++_cyberVfxSeedCounter * 2654435761u)));
                    st.CrackleSfxCooldown = Math.Max(0.55f, baseInterval * jitterMult);

                    float volScale = Math.Clamp(0.65f + normUnstable * 0.45f, 0.55f, 1.15f);
                    float pitch = Math.Clamp(0.92f + agitation.EffectiveInstability * 0.16f, 0.88f, 1.28f);
                    ShieldClientNet.Instance?.PlayShieldSound("EnergyBladeCrackle", Vector2.Lerp(hiltWorld, tipWorld, 0.5f), volScale, freqOverride: pitch);
                }
            }

            st.LastSeenTime = now;
            _bladeAnimStates[id] = st;
        }

        private void SpawnBladeEmber(
            Vector2 spawnWorld,
            Vector2 fwdWorld,
            Vector2 perpWorld,
            in ProstheticWeaponManager.FuelRodProfile profile,
            bool isCollarVent,
            bool isSwingBurst)
        {
            if (!float.IsFinite(spawnWorld.X) || !float.IsFinite(spawnWorld.Y)) { return; }

            if (_bladeEmbers.Count >= MaxBladeEmbers)
            {
                _bladeEmbers.RemoveAt(0);
            }

            uint s0 = unchecked(++_cyberVfxSeedCounter * 747796405u + 2891336453u);
            float n1 = HashSignedUnit(s0);
            float n2 = HashSignedUnit(unchecked(s0 ^ 0xA511E9B3u));
            float n3 = 0.5f + 0.5f * HashSignedUnit(unchecked(s0 ^ 0x63D83595u));

            Vector2 vel;
            bool isStreak;
            float duration;
            float size;
            if (isCollarVent)
            {
                float side = n1 >= 0f ? 1f : -1f;
                Vector2 ventDir = Vector2.Normalize(-fwdWorld * 0.79f + perpWorld * (side * 0.62f));
                vel = ventDir * (75f + n3 * 70f) + perpWorld * (n2 * 18f);
                isStreak = true;
                duration = 0.18f + n3 * 0.14f;
                size = 2.4f + n3 * 1.4f;
            }
            else if (isSwingBurst)
            {
                vel = fwdWorld * (40f + n3 * 95f) + perpWorld * (n1 * (65f + profile.Instability * 55f));
                isStreak = profile.Instability >= 0.45f || n3 > 0.40f;
                duration = 0.20f + n3 * 0.18f;
                size = 2.4f + n3 * 1.8f;
            }
            else
            {
                float speedScale = 24f + profile.Instability * 68f;
                vel = fwdWorld * (n2 * speedScale * 0.45f) + perpWorld * (n1 * speedScale) + new Vector2(0f, 12f + n3 * 18f);
                isStreak = profile.Instability >= 0.68f && n3 > 0.35f;
                duration = 0.24f + n3 * (profile.Instability >= 0.70f ? 0.22f : 0.30f);
                size = 2.0f + n3 * (1.2f + profile.Instability * 1.4f);
            }

            Color emberCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
            Color emberCore = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.65f) : profile.CoreColor;

            _bladeEmbers.Add(new ActiveBladeEmber
            {
                WorldPos = spawnWorld + perpWorld * (n1 * 2.5f),
                VelocityWorld = vel,
                Color = emberCol,
                CoreColor = emberCore,
                Size = size,
                Age = 0f,
                Duration = duration,
                IsDarkCore = profile.IsDarkCore,
                IsStreak = isStreak
            });
        }

        private static float EaseOutCubic(float t)
        {
            float inv = 1f - Math.Clamp(t, 0f, 1f);
            return 1f - inv * inv * inv;
        }

        private static bool TryGetTurretBarrelSprite(Item? item, out Rectangle srcRect, out Vector2 origin, out bool isLarge)
        {
            var prefab = item?.Prefab;
            if (prefab != null)
            {
                if (prefab.Identifier == PrefabIdSubEmitterSmall)
                {
                    srcRect = RectSmallTurretBarrel;
                    origin = OriginSmallTurretBarrel;
                    isLarge = false;
                    return true;
                }
                if (prefab.Identifier == PrefabIdSubEmitterLarge)
                {
                    srcRect = RectLargeTurretBarrel;
                    origin = OriginLargeTurretBarrel;
                    isLarge = true;
                    return true;
                }
            }
            srcRect = default;
            origin = default;
            isLarge = false;
            return false;
        }

        private float ResolveVisualTurretFacingDeg(
            ShieldRuntimeState state,
            float mountCenterDeg,
            float mountSweepDeg,
            float effectiveArcDeg)
        {
            if (!state.ShieldDef.SupportsSteering)
            {
                return ShieldMath.NormalizeAngleDeg(mountCenterDeg);
            }
            var item = state.Item;
            float targetDeg = ShieldMath.ClampTurretBearing(
                state.FacingAngleDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out _);
            if (item != null && _visualBarrelAngles.TryGetValue(item.ID, out float visualDeg))
            {
                return ShieldMath.ClampTurretBearing(
                    visualDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out _);
            }
            return targetDeg;
        }

        private void TickTurretBarrelSlew(float dt)
        {
            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count == 0) { return; }

            float maxStep = TurretVisualSlewSpeedDegPerSec * dt;
            for (int i = 0; i < subShields.Count; i++)
            {
                var state = subShields[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed || item.ParentInventory != null) { continue; }
                if (state.ShieldDef.Category != ShieldCategory.SubmarineDirectional || !state.ShieldDef.SupportsSteering) { continue; }

                SubmarineShieldManager.GetTurretMountLimits(
                    state,
                    out float mountCenterDeg,
                    out float mountSweepDeg,
                    out float effectiveArcDeg,
                    out _);

                float targetDeg = ShieldMath.ClampTurretBearing(
                    state.FacingAngleDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out _);

                float visualDeg;
                if (!_visualBarrelAngles.TryGetValue(item.ID, out float currentDeg))
                {
                    visualDeg = targetDeg;
                }
                else if (mountSweepDeg >= 359.5f)
                {
                    float diff = ShieldMath.DeltaAngleDeg(targetDeg, currentDeg);
                    visualDeg = Math.Abs(diff) <= maxStep
                        ? targetDeg
                        : ShieldMath.NormalizeAngleDeg(currentDeg + Math.Sign(diff) * maxStep);
                }
                else
                {
                    // Interpolate strictly in mount-relative signed offset space so the barrel never slews through the hull
                    float curOffset = ShieldMath.DeltaAngleDeg(currentDeg, mountCenterDeg);
                    float tgtOffset = ShieldMath.DeltaAngleDeg(targetDeg, mountCenterDeg);
                    if (Math.Abs(curOffset) > mountSweepDeg * 0.5f + 1f)
                    {
                        visualDeg = targetDeg;
                    }
                    else
                    {
                        float delta = tgtOffset - curOffset;
                        visualDeg = Math.Abs(delta) <= maxStep
                            ? targetDeg
                            : ShieldMath.NormalizeAngleDeg(mountCenterDeg + curOffset + Math.Sign(delta) * maxStep);
                    }
                }

                _visualBarrelAngles[item.ID] = visualDeg;

                // Keep the emitter turret's glowing emissive LightSprite locked 1:1 with the slewing barrel
                if (TryGetTurretBarrelSprite(item, out _, out _, out _))
                {
                    var light = item.GetComponent<LightComponent>();
                    if (light != null)
                    {
                        float desiredDrawRot = MathHelper.PiOver2 - visualDeg * ShieldMath.DegToRad;
                        bool lightFlippedY = ((light.Light?.LightSpriteEffect ?? item.SpriteEffects) & SpriteEffects.FlipVertically) != 0;
                        float lightTargetDrawRot = lightFlippedY ? (desiredDrawRot + MathHelper.Pi) : desiredDrawRot;
                        light.Rotation = lightTargetDrawRot - item.RotationRad;
                    }
                }
            }
        }

        private static void SyncClientShieldLights()
        {
            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count > 0)
            {
                double now = Timing.TotalTime;
                for (int i = 0; i < all.Count; i++)
                {
                    var state = all[i];
                    var item = state?.Item;
                    if (state == null || item == null || item.Removed) { continue; }

                    if (state.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
                    {
                        bool isMounted = item.ParentInventory == null && item.Submarine != null && !IsDetachedAttachable(item);
                        int maxCap = state.ShieldDef.MaxSealedBreaches > 0
                            ? state.ShieldDef.MaxSealedBreaches
                            : ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches;
                        var vis = ShieldMath.ResolveBreachSealLightVisual(
                            isMounted,
                            state.IsEnabled,
                            state.HasPower,
                            state.IsCollapsed,
                            state.IsEmpDisrupted,
                            state.NormalizedCharge,
                            state.ActiveSealedBreachCount,
                            maxCap);
                        ApplyLightComponents(
                            item,
                            vis.LightOn,
                            vis.LightColor,
                            vis.PulseFrequency,
                            vis.PulseAmount,
                            rangeOverride: vis.RangePx);
                        continue;
                    }

                    bool operational = state.IsOperational;
                    bool shouldBeOn = operational && !state.IsCollapsed && !state.IsEmpDisrupted;

                    if (shouldBeOn && state.ShieldDef.AutoActivateOnAim)
                    {
                        Character? owner = state.OwnerCharacter ?? item.ParentInventory?.Owner as Character;
                        shouldBeOn = owner != null && !owner.Removed && !owner.IsDead && IsDirectionalShieldAimProjecting(owner, state);
                    }

                    if (shouldBeOn && state.ShieldDef.Category == ShieldCategory.Personal360)
                    {
                        shouldBeOn = IsEquippedPersonal360OnLivingHuman(item);
                    }

                    if (shouldBeOn && state.ShieldDef.Category == ShieldCategory.DeployableDome && item.ParentInventory != null)
                    {
                        shouldBeOn = false;
                    }

                    if (shouldBeOn && state.ShieldDef.IsSubmarine)
                    {
                        if (item.ParentInventory != null || IsDetachedAttachable(item))
                        {
                            shouldBeOn = false;
                        }
                    }

                    float pct = state.NormalizedCharge;
                    bool recentHit = (now - state.LastHitTime) < 0.35;
                    Color targetColor;
                    float pulseFreq;
                    float pulseAmt;
                    if (recentHit)
                    {
                        targetColor = Color.Lerp(state.ShieldDef.ShieldColor, new Color(232, 253, 255, 255), 0.7f);
                        pulseFreq = 8.0f;
                        pulseAmt = 0.45f;
                    }
                    else if (pct < 0.15f)
                    {
                        targetColor = state.ShieldDef.CollapseColor;
                        pulseFreq = 6.5f;
                        pulseAmt = 0.75f;
                    }
                    else if (pct < 0.40f)
                    {
                        targetColor = state.ShieldDef.LowColor;
                        pulseFreq = 3.2f;
                        pulseAmt = 0.45f;
                    }
                    else if (state.OverchargeMode)
                    {
                        targetColor = Color.Lerp(state.ShieldDef.ShieldColor, Color.White, 0.35f);
                        pulseFreq = 2.4f;
                        pulseAmt = 0.30f;
                    }
                    else
                    {
                        targetColor = state.ShieldDef.ShieldColor;
                        pulseFreq = 0.65f;
                        pulseAmt = 0.16f;
                    }

                    ApplyLightComponents(item, shouldBeOn, targetColor, pulseFreq, pulseAmt);
                }
            }

            SyncProstheticWeaponLights();
        }

        private static void SyncProstheticWeaponLights()
        {
            var items = Item.ItemList;
            if (items == null || items.Count == 0) { return; }

            var renderer = Instance;
            for (int i = 0; i < items.Count; i++)
            {
                Item? item = items[i];
                if (item == null || item.Removed) { continue; }

                bool isBladeWeapon = ProstheticWeaponManager.IsBladeWeapon(item);
                bool isArcEmitter = !isBladeWeapon && ProstheticWeaponManager.IsArcEmitter(item);
                if (isBladeWeapon || isArcEmitter)
                {
                    bool shouldBeOn = false;
                    bool isRightHand = true;
                    ProstheticWeaponManager.FuelRodProfile profile = default;
                    float condRatio = 0f;
                    Character? activeOwner = null;

                    if (!item.IsHidden &&
                        item.ParentInventory?.Owner is Character owner &&
                        !owner.Removed && !owner.IsDead && owner.IsHuman && owner.Inventory != null)
                    {
                        bool inRight = ReferenceEquals(owner.Inventory.GetItemInLimbSlot(InvSlotType.RightHand), item);
                        bool inLeft = !inRight && ReferenceEquals(owner.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand), item);
                        if (inRight || inLeft)
                        {
                            isRightHand = inRight;
                            if (ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool hasPower, out profile, out condRatio) && hasPower)
                            {
                                shouldBeOn = true;
                                activeOwner = owner;
                            }
                        }
                    }

                    Color targetColor = profile.LightColor;
                    float pulseFreq = condRatio < 0.15f
                        ? 6.0f
                        : (profile.Kind == ProstheticWeaponManager.FuelRodKind.VolatileFulgurium
                            ? 3.6f
                            : (isBladeWeapon ? 2.6f : 2.0f));
                    float pulseAmt = condRatio < 0.15f ? 0.65f : 0.22f;
                    float flicker = 0f;
                    float flickerSpeed = 1f;

                    if (isBladeWeapon && shouldBeOn)
                    {
                        float igniteAlpha = 1f;
                        bool isSwinging = false;
                        if (renderer != null && renderer._bladeAnimStates.TryGetValue(item.ID, out var bladeAnim))
                        {
                            igniteAlpha = EaseOutCubic(bladeAnim.IgnitionProgress);
                            isSwinging = bladeAnim.TipSpeedPxPerSec > 220f;
                        }
                        var melee = item.GetComponent<MeleeWeapon>();
                        if (melee != null && (melee.Hitting || melee.hitPos > 0.05f))
                        {
                            isSwinging = true;
                        }
                        bool isAiming = activeOwner != null && ShieldControlDispatcher.IsCharacterAiming(activeOwner);
                        var agitation = ProstheticWeaponManager.ComputeBladeAgitation(in profile, condRatio, isAiming, isSwinging);

                        int scaledAlpha = Math.Clamp((int)MathF.Round(profile.LightColor.A * igniteAlpha), 0, 255);
                        targetColor = new Color(profile.LightColor.R, profile.LightColor.G, profile.LightColor.B, scaledAlpha);
                        pulseFreq = Math.Clamp(agitation.WaveSpeedHz * 0.42f, 1.2f, 8.5f);
                        pulseAmt = Math.Clamp(0.14f + agitation.EffectiveInstability * 0.28f + agitation.SputterFactor * 0.35f, 0.12f, 0.80f);
                        flicker = agitation.LightFlicker;
                        flickerSpeed = agitation.LightFlickerSpeed;
                    }

                    float? lightSpriteAlphaOverride = ShieldMath.ResolveProstheticLightSpriteAlphaOverride(isRightHand);
                    ApplyLightComponents(
                        item,
                        shouldBeOn,
                        targetColor,
                        pulseFreq,
                        pulseAmt,
                        flicker,
                        flickerSpeed,
                        setLightSpriteAlphaOverride: true,
                        lightSpriteAlphaOverride: lightSpriteAlphaOverride);
                    continue;
                }

                bool isBladeArm = ProstheticWeaponManager.IsBladeArm(item);
                bool isArcArm = !isBladeArm && ProstheticWeaponManager.IsArcArm(item);
                if (isBladeArm || isArcArm)
                {
                    bool shouldBeOn = false;
                    bool isDeployed = false;
                    ProstheticWeaponManager.FuelRodProfile profile = default;

                    if (item.ParentInventory?.Owner is Character owner &&
                        !owner.Removed && !owner.IsDead && owner.IsHuman && owner.Inventory != null &&
                        (ReferenceEquals(owner.Inventory.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic), item) ||
                         ReferenceEquals(owner.Inventory.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), item)))
                    {
                        if (ProstheticWeaponManager.TryGetParentArmFuelState(item, out isDeployed, out bool hasPower, out profile) && hasPower)
                        {
                            shouldBeOn = true;
                        }
                    }

                    int baseAlpha = profile.LightColor.A;
                    int alpha = isDeployed
                        ? Math.Clamp(baseAlpha, 120, 185)
                        : Math.Clamp((int)MathF.Round(baseAlpha * 0.48f), 55, 95);
                    Color targetColor = new Color(profile.LightColor.R, profile.LightColor.G, profile.LightColor.B, alpha);
                    float pulseFreq = isDeployed ? 2.2f : 0.75f;
                    float pulseAmt = isDeployed ? 0.22f : 0.14f;
                    float flicker = 0f;
                    float flickerSpeed = 1f;

                    if (isBladeArm && shouldBeOn)
                    {
                        var armAgit = ProstheticWeaponManager.ComputeBladeAgitation(in profile, 1f, isAiming: false, isSwinging: false);
                        flicker = armAgit.LightFlicker * (isDeployed ? 0.65f : 0.30f);
                        flickerSpeed = armAgit.LightFlickerSpeed * (isDeployed ? 0.85f : 0.55f);
                    }

                    ApplyLightComponents(item, shouldBeOn, targetColor, pulseFreq, pulseAmt, flicker, flickerSpeed);
                }
            }
        }

        private static void ApplyLightComponents(
            Item item,
            bool shouldBeOn,
            Color targetColor,
            float pulseFreq,
            float pulseAmt,
            float flicker = 0f,
            float flickerSpeed = 1f,
            float? rangeOverride = null,
            bool setLightSpriteAlphaOverride = false,
            float? lightSpriteAlphaOverride = null)
        {
            foreach (var light in item.GetComponents<LightComponent>())
            {
                // Preserve non-shield lights such as diving suit headlamps (powerconsumption > 0 or castshadows = true)
                if (light == null || !PersonalShieldManager.IsShieldStatusLight(light)) { continue; }

                if (setLightSpriteAlphaOverride && light.Light != null)
                {
                    light.Light.OverrideLightSpriteAlpha = lightSpriteAlphaOverride;
                }

                // For wearable-nested lights (e.g. ambidextrous Left/Right prosthetic Wearables),
                // only enable the LightComponent whose Wearable is currently attached to a limb body.
                bool lightShouldBeOn = shouldBeOn && (light.Parent is not Wearable || light.ParentBody != null);
                light.IsOn = lightShouldBeOn;
                if (!lightShouldBeOn) { continue; }

                if (rangeOverride.HasValue && rangeOverride.Value > 0f)
                {
                    light.Range = rangeOverride.Value;
                }
                light.LightColor = targetColor;
                light.PulseFrequency = pulseFreq;
                light.PulseAmount = pulseAmt;
                light.Flicker = flicker;
                light.FlickerSpeed = flickerSpeed;
            }
        }

        private static bool IsDetachedAttachable(Item item)
        {
            var holdable = item.GetComponent<Holdable>();
            return holdable != null && holdable.Attachable && !holdable.Attached;
        }

        private static bool IsEquippedPersonal360OnLivingHuman(Item item)
        {
            if (item.ParentInventory?.Owner is not Character owner) { return false; }
            if (owner.Removed || owner.IsDead || !owner.IsHuman || owner.Inventory == null) { return false; }
            return ReferenceEquals(owner.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes), item) ||
                   ReferenceEquals(owner.Inventory.GetItemInLimbSlot(InvSlotType.Bag), item);
        }

        // ---- Harmony Patch Registration ----

        internal static MethodInfo? FindItemDrawMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Item),
                nameof(Item.Draw),
                new[] { typeof(SpriteBatch), typeof(bool), typeof(bool), typeof(Color?), typeof(float?) },
                preferredExactLength: 6);

        internal static void RegisterPatches(Harmony harmony)
        {
            var debugDrawVertices = AccessTools.Method(
                typeof(LightManager),
                nameof(LightManager.DebugDrawVertices),
                new[] { typeof(SpriteBatch) });
            if (debugDrawVertices != null)
            {
                harmony.Patch(
                    debugDrawVertices,
                    postfix: new HarmonyMethod(typeof(ShieldWorldRenderer), nameof(LightManagerDebugDrawVerticesPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ShieldWorldRenderer: Failed to locate LightManager.DebugDrawVertices(SpriteBatch).");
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
                AegisShieldsMod.LogPatchLookupMiss("ShieldWorldRenderer: Could not locate CharacterHUD.Draw(SpriteBatch, Character, Camera).");
            }

            var itemDraw = FindItemDrawMethod();
            if (itemDraw != null)
            {
                harmony.Patch(
                    itemDraw,
                    postfix: new HarmonyMethod(typeof(ShieldWorldRenderer), nameof(ItemDrawPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ShieldWorldRenderer: Could not locate Item.Draw(SpriteBatch, bool, bool, Color?, float?, ...).");
            }
        }

        // ---- Harmony Postfix: Item.Draw (Rotating Bastion Shield Turret Barrels + Behind-Arm Prosthetic Occlusion) ----

        private static void ItemDrawPostfix(
            Item __instance,
            SpriteBatch spriteBatch,
            bool editing,
            bool back,
            Color? overrideColor,
            float? overrideDepth,
            float? highlightBlurDistance)
        {
            if (__instance == null || __instance.Removed || !__instance.Visible || spriteBatch == null)
            {
                return;
            }

            // Behind-arm (LeftHand) deployed energy blade & arc emitter draw inside the shared
            // GameScreen.DrawMap SpriteSortMode.BackToFront pass so foreground torso/legs/right arm occlude them natively.
            if (back)
            {
                if (!editing && !__instance.IsHidden && Screen.Selected == GameMain.GameScreen)
                {
                    Instance?.TryDrawBehindHandProstheticWeapon(
                        spriteBatch,
                        __instance,
                        editing,
                        overrideColor,
                        highlightBlurDistance);
                }
                return;
            }

            // Exterior shield turrets draw in the front (over-water) pass; skip non-world items
            if (__instance.ParentInventory != null)
            {
                return;
            }
            if (!editing && __instance.IsHidden)
            {
                return;
            }
            if (!TryGetTurretBarrelSprite(__instance, out Rectangle barrelRect, out Vector2 barrelOrigin, out _))
            {
                return;
            }

            Texture2D? turretTex = __instance.Sprite?.Texture;
            if (turretTex == null || turretTex.IsDisposed)
            {
                return;
            }

            float visualFacingDeg;
            if (!editing && ShieldStateStore.TryGet(__instance, out ShieldRuntimeState? state) && state != null)
            {
                SubmarineShieldManager.GetTurretMountLimits(
                    state,
                    out float mountCenterDeg,
                    out float mountSweepDeg,
                    out float effectiveArcDeg,
                    out _);

                var inst = Instance;
                visualFacingDeg = inst != null
                    ? inst.ResolveVisualTurretFacingDeg(state, mountCenterDeg, mountSweepDeg, effectiveArcDeg)
                    : ShieldMath.ClampTurretBearing(state.FacingAngleDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out _);
            }
            else
            {
                // Sub Editor & pre-scan fallback: point straight out along the hull mount normal
                visualFacingDeg = ShieldMath.NormalizeAngleDeg((__instance.FlippedY ? 270f : 90f) - __instance.Rotation);
            }

            Color drawColor = overrideColor ?? __instance.SpriteColor;
            if (editing && SubEditorScreen.TransparentWiringMode && SubEditorScreen.IsWiringMode())
            {
                drawColor *= 0.15f;
            }

            float baseDepth = overrideDepth ?? __instance.GetDrawDepth();
            float barrelDepth = Math.Clamp(baseDepth + 0.002f, 0.001f, 0.999f);
            float drawRot = MathHelper.PiOver2 - visualFacingDeg * ShieldMath.DegToRad;

            spriteBatch.Draw(
                turretTex,
                WorldToDraw(__instance.DrawPosition),
                barrelRect,
                drawColor,
                drawRot,
                barrelOrigin,
                __instance.Scale,
                SpriteEffects.None,
                barrelDepth);
        }

        // ---- Behind-Arm (LeftHand) Depth-Sorted Prosthetic Weapon Rendering (Inside Item.Draw BackToFront Pass) ----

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

        private void TryDrawBehindHandProstheticWeapon(
            SpriteBatch sb,
            Item item,
            bool editing,
            Color? overrideColor,
            float? highlightBlurDistance)
        {
            bool isBlade = ProstheticWeaponManager.IsBladeWeapon(item);
            bool isArc = !isBlade && ProstheticWeaponManager.IsArcEmitter(item);
            if (!isBlade && !isArc) { return; }

            if (item.ParentInventory is not CharacterInventory charInv ||
                charInv.Owner is not Character owner ||
                owner.Removed || owner.IsDead || !owner.Enabled || !owner.IsHuman ||
                owner.InvisibleTimer > 0f)
            {
                return;
            }

            bool isRightHand = ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.RightHand), item);
            bool isLeftHand = !isRightHand && ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.LeftHand), item);
            if (!isLeftHand) { return; }

            bool hasCustomEffect = sb.GetCurrentEffect() != null;
            if (!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                    back: true,
                    editing: editing,
                    hasOverrideColor: overrideColor.HasValue,
                    hasHighlightBlur: highlightBlurDistance.HasValue,
                    hasCustomEffect: hasCustomEffect,
                    isRightHand: false))
            {
                return;
            }

            EnsureTexturesLoaded();

            float leftArmDepth = ShieldMath.DefaultHumanLeftArmDepth;
            float minForegroundDepth = ShieldMath.DefaultHumanLeftFootDepth;
            int leftArmWearableCount = 0;
            float depthOffset = 0f;

            if (owner.AnimController is { SimplePhysicsEnabled: false } anim)
            {
                depthOffset = anim.GetDepthOffset();
                var leftArm = anim.GetLimb(LimbType.LeftArm, excludeSevered: true);
                if (leftArm?.ActiveSprite != null)
                {
                    leftArmDepth = leftArm.ActiveSprite.Depth;
                    foreach (var w in leftArm.ActiveWearingItems)
                    {
                        if (w?.Sprite != null)
                        {
                            leftArmWearableCount++;
                        }
                    }
                }

                float deepestFront = 0f;
                var leftFoot = anim.GetLimb(LimbType.LeftFoot, excludeSevered: true);
                if (leftFoot?.ActiveSprite != null) { deepestFront = Math.Max(deepestFront, leftFoot.ActiveSprite.Depth); }
                var leftLeg = anim.GetLimb(LimbType.LeftLeg, excludeSevered: true);
                if (leftLeg?.ActiveSprite != null) { deepestFront = Math.Max(deepestFront, leftLeg.ActiveSprite.Depth); }
                var rightFoot = anim.GetLimb(LimbType.RightFoot, excludeSevered: true);
                if (rightFoot?.ActiveSprite != null) { deepestFront = Math.Max(deepestFront, rightFoot.ActiveSprite.Depth); }
                if (deepestFront > 0f && deepestFront < leftArmDepth)
                {
                    minForegroundDepth = deepestFront;
                }
            }

            float heldDepth = ShieldMath.ComputeBehindHandHeldDepth(leftArmDepth, leftArmWearableCount, depthOffset, minForegroundDepth);
            float minDepthExclusive = Math.Clamp(minForegroundDepth + depthOffset, 0f, heldDepth);
            double now = Timing.TotalTime;

            if (isBlade)
            {
                bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;
                if (hasPower)
                {
                    DrawBehindHandEnergyBlade(sb, owner, item, in profile, condRatio, isCollapsing: false, heldDepth, minDepthExclusive, now);
                }
                else if (_bladeAnimStates.TryGetValue(item.ID, out var collapseState) &&
                         collapseState.IgnitionProgress > 0.01f &&
                         collapseState.LastProfile.IsPowered)
                {
                    DrawBehindHandEnergyBlade(sb, owner, item, in collapseState.LastProfile, 0f, isCollapsing: true, heldDepth, minDepthExclusive, now);
                }
                return;
            }

            if (ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool arcPower, out var arcProfile, out float arcCondRatio) && arcPower)
            {
                DrawBehindHandArcEmitter(sb, owner, item, in arcProfile, arcCondRatio, heldDepth, minDepthExclusive, now);
            }
        }

        private void DrawBehindHandEnergyBlade(
            SpriteBatch sb,
            Character character,
            Item item,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            bool isCollapsing,
            float heldDepth,
            float minDepthExclusive,
            double now)
        {
            ComputeEnergyBladeGeometry(
                character, item, isRightHand: false,
                out Vector2 fwdDraw, out Vector2 perpDraw,
                out Vector2 emitterPos, out Vector2 bladeStart,
                out _, out _, out Vector2 bladeTip, out float halfThick);

            float bladeLen = Math.Max(18f, Vector2.Distance(bladeStart, bladeTip));
            ResolveBladeAnimAndAgitation(
                character, item, in profile, conditionRatio, isCollapsing,
                out BladeAnimState animState, out bool hasAnimState,
                out var agitation, out float ignitionProgress);

            if (ignitionProgress <= 0.01f) { return; }

            float smoothedEff = hasAnimState ? animState.AgitationSmoothed : agitation.EffectiveInstability;
            float eff = Math.Max(agitation.EffectiveInstability, smoothedEff);
            float powerScale = ComputeBladeSputterScale(in agitation, ignitionProgress, isCollapsing, item.ID, now);

            Span<Vector2> spinePts = stackalloc Vector2[BladePolylineVertCount];
            Span<float> widthMod = stackalloc float[BladePolylineVertCount];
            Span<float> waveBright = stackalloc float[BladePolylineVertCount];
            ComputeAnimatedBladePolyline(
                bladeStart, fwdDraw, perpDraw, bladeLen, ignitionProgress,
                in agitation, smoothedEff, item.ID, now,
                spinePts, widthMod, waveBright);

            Vector2 liveTip = spinePts[BladePolylineSegments];
            bool isVolatile = profile.Kind == ProstheticWeaponManager.FuelRodKind.VolatileFulgurium;

            // Strictly monotonic BackToFront sub-layer depths inside (LeftFoot + depthOffset, heldDepth)
            const int layerCount = 6;
            float dHalo = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 0, layerCount, minDepthExclusive);
            float dBody = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 1, layerCount, minDepthExclusive);
            float dEdge = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 2, layerCount, minDepthExclusive);
            float dCore = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 3, layerCount, minDepthExclusive);
            float dCoreInner = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 4, layerCount, minDepthExclusive);
            float dFlare = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 5, layerCount, minDepthExclusive);

            // 1. Live swing motion ribbon trail (CW-wound for CullCounterClockwise BackToFront batch)
            if (hasAnimState && animState.TrailCount >= 1)
            {
                DrawBehindHandBladeMotionTrail(sb, in animState, bladeStart, liveTip, in profile, powerScale, dHalo, dCore);
            }

            if (profile.IsDarkCore)
            {
                Color smokyHaloCol = Color.Lerp(profile.EdgeColor, new Color(148, 164, 182, 255), 0.35f);
                Color rimCol = profile.EdgeColor;
                Color glintCol = Color.Lerp(profile.EdgeColor, Color.White, 0.58f);
                Color charcoalBase = profile.PrimaryColor;
                Color obsidianBase = profile.CoreColor;

                for (int k = 0; k < BladePolylineSegments; k++)
                {
                    float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                    float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                    float bWave = (waveBright[k] + waveBright[k + 1]) * 0.5f;
                    float segHalf = Math.Max(0.8f, halfThick * taperMid * wScale);

                    // Smoky silver-gray outer aura
                    Color haloCol = WithAdditiveAlpha(smokyHaloCol, (0.38f + 0.14f * bWave) * powerScale);
                    DrawDepthLine(sb, spinePts[k], spinePts[k + 1], haloCol, segHalf * 2.45f, dHalo);

                    // Crisp animated silver-white beveled cutting edges
                    float off0 = halfThick * GetBladeProfileTaper(k) * widthMod[k] * 1.02f;
                    float off1 = halfThick * GetBladeProfileTaper(k + 1) * widthMod[k + 1] * 1.02f;
                    Vector2 up0 = spinePts[k] + perpDraw * off0;
                    Vector2 up1 = spinePts[k + 1] + perpDraw * off1;
                    Vector2 lo0 = spinePts[k] - perpDraw * off0;
                    Vector2 lo1 = spinePts[k + 1] - perpDraw * off1;

                    float edgeThick = MathHelper.Lerp(1.95f, 1.20f, (float)k / BladePolylineSegments);
                    Color edgeOuter = WithAdditiveAlpha(rimCol, (0.90f + 0.08f * bWave) * powerScale);
                    Color edgeInner = WithAdditiveAlpha(glintCol, (0.72f + 0.22f * bWave) * powerScale);
                    DrawDepthLine(sb, up0, up1, edgeOuter, edgeThick, dBody);
                    DrawDepthLine(sb, lo0, lo1, edgeOuter, edgeThick, dBody);
                    DrawDepthLine(sb, up0, up1, edgeInner, edgeThick * 0.50f, dEdge);
                    DrawDepthLine(sb, lo0, lo1, edgeInner, edgeThick * 0.50f, dEdge);

                    // Opaque obsidian-black dark core synced vertex-for-vertex with silver edges
                    Vector2 p0 = k == 0 ? Vector2.Lerp(spinePts[0], spinePts[1], 0.14f) : spinePts[k];
                    Vector2 p1 = k == BladePolylineSegments - 1 ? Vector2.Lerp(spinePts[k], spinePts[k + 1], 0.86f) : spinePts[k + 1];
                    DrawDepthLine(sb, p0, p1, WithAdditiveAlpha(charcoalBase, 0.92f * powerScale), segHalf * 1.24f, dCore);
                    DrawDepthLine(sb, p0, p1, WithAdditiveAlpha(obsidianBase, 0.98f * powerScale), segHalf * 0.82f, dCoreInner);
                }

                if (agitation.TendrilChance > 0.05f && ignitionProgress > 0.45f)
                {
                    DrawBehindHandBladeEdgeTendrils(sb, spinePts, widthMod, fwdDraw, perpDraw, halfThick, rimCol, glintCol, in agitation, eff, powerScale, item.ID, now, dBody, dEdge);
                }
                if (agitation.CollarVentIntensity > 0.05f)
                {
                    DrawBehindHandBladeCollarVents(sb, emitterPos, fwdDraw, perpDraw, rimCol, glintCol, agitation.CollarVentIntensity, powerScale, item.ID, now, dBody, dEdge);
                }
                DrawBehindHandBladeEndFlares(sb, emitterPos, liveTip, rimCol, glintCol, ignitionProgress, isCollapsing, isVolatile, eff, powerScale, waveBright[BladePolylineSegments], item.ID, now, dFlare);
                return;
            }

            Color outerCol = profile.PrimaryColor;
            Color edgeTint = profile.EdgeColor;
            Color coreCol = profile.CoreColor;

            // 2. NonPremultiplied-calibrated multi-segment plasma body, beveled edges, and incandescent central spine
            for (int k = 0; k < BladePolylineSegments; k++)
            {
                float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                float bWave = (waveBright[k] + waveBright[k + 1]) * 0.5f;
                float segHalf = Math.Max(0.8f, halfThick * taperMid * wScale);

                // Soft translucent neon outer halo
                Color haloCol = WithAdditiveAlpha(outerCol, ((isVolatile ? 0.36f : 0.30f) + 0.12f * bWave) * powerScale);
                DrawDepthLine(sb, spinePts[k], spinePts[k + 1], haloCol, segHalf * 2.25f, dHalo);

                // Rich saturated turbulent plasma body (calibrated for NonPremultiplied alpha blending)
                Color bodyTint = Color.Lerp(outerCol, edgeTint, 0.40f + 0.35f * bWave);
                Color bodyCol = WithAdditiveAlpha(bodyTint, (0.78f + 0.14f * bWave) * powerScale);
                DrawDepthLine(sb, spinePts[k], spinePts[k + 1], bodyCol, segHalf * 1.16f, dBody);

                // Crisp beveled cutting-edge contours
                float off0 = halfThick * GetBladeProfileTaper(k) * widthMod[k] * 0.90f;
                float off1 = halfThick * GetBladeProfileTaper(k + 1) * widthMod[k + 1] * 0.90f;
                Vector2 up0 = spinePts[k] + perpDraw * off0;
                Vector2 up1 = spinePts[k + 1] + perpDraw * off1;
                Vector2 lo0 = spinePts[k] - perpDraw * off0;
                Vector2 lo1 = spinePts[k + 1] - perpDraw * off1;
                Color edgeCol = WithAdditiveAlpha(edgeTint, (0.76f + 0.18f * bWave) * powerScale);
                float bevelThick = MathHelper.Lerp(1.35f, 0.90f, (float)k / BladePolylineSegments);
                DrawDepthLine(sb, up0, up1, edgeCol, bevelThick, dEdge);
                DrawDepthLine(sb, lo0, lo1, edgeCol, bevelThick, dEdge);

                // Rolling incandescent central spine
                Color spineCol = WithAdditiveAlpha(coreCol, (0.90f + 0.08f * bWave) * powerScale);
                float spineThick = Math.Max(0.90f, segHalf * (0.48f + 0.18f * bWave));
                DrawDepthLine(sb, spinePts[k], spinePts[k + 1], spineCol, spineThick, dCore);

                // White-hot inner filament accent
                Color hotCol = WithAdditiveAlpha(Color.White, (0.70f + 0.22f * bWave) * powerScale);
                DrawDepthLine(sb, spinePts[k], spinePts[k + 1], hotCol, Math.Max(0.65f, spineThick * 0.45f), dCoreInner);
            }

            if (agitation.TendrilChance > 0.05f && ignitionProgress > 0.45f)
            {
                DrawBehindHandBladeEdgeTendrils(sb, spinePts, widthMod, fwdDraw, perpDraw, halfThick, outerCol, coreCol, in agitation, eff, powerScale, item.ID, now, dEdge, dCore);
            }
            if (agitation.CollarVentIntensity > 0.05f)
            {
                DrawBehindHandBladeCollarVents(sb, emitterPos, fwdDraw, perpDraw, outerCol, coreCol, agitation.CollarVentIntensity, powerScale, item.ID, now, dEdge, dCore);
            }
            DrawBehindHandBladeEndFlares(sb, emitterPos, liveTip, outerCol, coreCol, ignitionProgress, isCollapsing, isVolatile, eff, powerScale, waveBright[BladePolylineSegments], item.ID, now, dFlare);

            // Subtle emitter collar heat-distortion shimmer on overcharged Volatile Fulgurium swings/aim only
            Camera? cam = GameMain.GameScreen?.Cam;
            if (cam != null && isVolatile && eff >= 1.10f && ignitionProgress > 0.65f &&
                ShieldControlDispatcher.IsCharacterAiming(character))
            {
                Vector2 emitterWorld = new Vector2(emitterPos.X, -emitterPos.Y);
                float shimmerPulse = 0.6f + 0.4f * MathF.Sin((float)(now * 26.0 + item.ID));
                SubmitPositionalDistortion(cam, emitterWorld, 0.014f * shimmerPulse * Math.Min(1.4f, eff), 44f);
            }
        }

        private void DrawBehindHandBladeMotionTrail(
            SpriteBatch sb,
            in BladeAnimState animState,
            Vector2 liveHiltDraw,
            Vector2 liveTipDraw,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float powerScale,
            float outerDepth,
            float darkCoreDepth)
        {
            if (GUI.WhiteTexture == null) { return; }

            Span<Vector2> hilts = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<Vector2> tips = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<float> ages = stackalloc float[BladeTrailSampleCount + 1];
            hilts[0] = liveHiltDraw;
            tips[0] = liveTipDraw;
            ages[0] = 0f;
            int count = 1;

            for (int k = 0; k < animState.TrailCount; k++)
            {
                BladeTrailSample s = animState.Trail[k];
                Vector2 hDraw = WorldToDraw(s.HiltWorld);
                Vector2 tDraw = WorldToDraw(s.TipWorld);
                if (Vector2.DistanceSquared(tDraw, tips[count - 1]) < 2.25f) { continue; }
                hilts[count] = hDraw;
                tips[count] = tDraw;
                ages[count] = s.Age;
                count++;
            }

            if (count < 2) { return; }

            Color ribbonCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
            Color tipEdgeCol = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.55f) : profile.EdgeColor;

            int quadCount = Math.Min(count - 1, MaxMeshQuads);
            for (int k = 0; k < quadCount; k++)
            {
                float t0 = Math.Clamp(ages[k] / BladeTrailMaxAgeSec, 0f, 1f);
                float t1 = Math.Clamp(ages[k + 1] / BladeTrailMaxAgeSec, 0f, 1f);
                float fade0 = (1f - t0) * (1f - t0) * powerScale;
                float fade1 = (1f - t1) * (1f - t1) * powerScale;

                Vector2 v0 = tips[k];
                Vector2 v1 = tips[k + 1];
                Vector2 v2 = hilts[k];
                Vector2 v3 = hilts[k + 1];

                Color c0 = WithAdditiveAlpha(ribbonCol, (profile.IsDarkCore ? 0.52f : 0.46f) * fade0);
                Color c1 = WithAdditiveAlpha(ribbonCol, (profile.IsDarkCore ? 0.52f : 0.46f) * fade1);
                Color c2 = WithAdditiveAlpha(ribbonCol, 0.12f * fade0);
                Color c3 = WithAdditiveAlpha(ribbonCol, 0.12f * fade1);

                // Enforce CW 2D winding so CullCounterClockwise in BackToFront batch never backface-culls
                float cross = (v1.X - v0.X) * (v2.Y - v0.Y) - (v1.Y - v0.Y) * (v2.X - v0.X);
                if (cross < 0f)
                {
                    (v0, v1) = (v1, v0);
                    (v2, v3) = (v3, v2);
                    (c0, c1) = (c1, c0);
                    (c2, c3) = (c3, c2);
                }

                int q = k * 4;
                _meshVerts[q + 0] = MakeVert(v0, c0, 0.5f, 0.5f);
                _meshVerts[q + 1] = MakeVert(v1, c1, 0.5f, 0.5f);
                _meshVerts[q + 2] = MakeVert(v2, c2, 0.5f, 0.5f);
                _meshVerts[q + 3] = MakeVert(v3, c3, 0.5f, 0.5f);

                DrawDepthLine(sb, tips[k], tips[k + 1], WithAdditiveAlpha(tipEdgeCol, 0.80f * fade0), MathHelper.Lerp(2.3f, 0.7f, t0), outerDepth);
            }

            sb.Draw(GUI.WhiteTexture, _meshVerts, outerDepth, quadCount);

            if (profile.IsDarkCore)
            {
                for (int k = 0; k < quadCount; k++)
                {
                    float t0 = Math.Clamp(ages[k] / BladeTrailMaxAgeSec, 0f, 1f);
                    float t1 = Math.Clamp(ages[k + 1] / BladeTrailMaxAgeSec, 0f, 1f);
                    float fade0 = (1f - t0) * (1f - t0) * powerScale;
                    float fade1 = (1f - t1) * (1f - t1) * powerScale;

                    Vector2 v0 = Vector2.Lerp(hilts[k], tips[k], 0.94f);
                    Vector2 v1 = Vector2.Lerp(hilts[k + 1], tips[k + 1], 0.94f);
                    Vector2 v2 = Vector2.Lerp(hilts[k], tips[k], 0.12f);
                    Vector2 v3 = Vector2.Lerp(hilts[k + 1], tips[k + 1], 0.12f);

                    Color c0 = WithAdditiveAlpha(profile.CoreColor, 0.84f * fade0);
                    Color c1 = WithAdditiveAlpha(profile.CoreColor, 0.84f * fade1);
                    Color c2 = WithAdditiveAlpha(profile.PrimaryColor, 0.34f * fade0);
                    Color c3 = WithAdditiveAlpha(profile.PrimaryColor, 0.34f * fade1);

                    float cross = (v1.X - v0.X) * (v2.Y - v0.Y) - (v1.Y - v0.Y) * (v2.X - v0.X);
                    if (cross < 0f)
                    {
                        (v0, v1) = (v1, v0);
                        (v2, v3) = (v3, v2);
                        (c0, c1) = (c1, c0);
                        (c2, c3) = (c3, c2);
                    }

                    int q = k * 4;
                    _meshVerts[q + 0] = MakeVert(v0, c0, 0.5f, 0.5f);
                    _meshVerts[q + 1] = MakeVert(v1, c1, 0.5f, 0.5f);
                    _meshVerts[q + 2] = MakeVert(v2, c2, 0.5f, 0.5f);
                    _meshVerts[q + 3] = MakeVert(v3, c3, 0.5f, 0.5f);
                }

                sb.Draw(GUI.WhiteTexture, _meshVerts, darkCoreDepth, quadCount);
            }
        }

        private static void DrawBehindHandBladeEdgeTendrils(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<float> widthMod,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            float halfThick,
            Color outerCol,
            Color coreCol,
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float eff,
            float powerScale,
            ushort itemId,
            double now,
            float outerDepth,
            float coreDepth)
        {
            int maxTendrils = eff >= 0.90f ? 3 : (eff >= 0.52f ? 2 : 1);
            uint tendrilStep = (uint)(now * (18.0 + eff * 14.0));
            Span<Vector2> pts = stackalloc Vector2[4];

            for (int tIdx = 0; tIdx < maxTendrils; tIdx++)
            {
                uint seed = unchecked(((uint)itemId * 747796405u) ^ (tendrilStep * 2654435761u) ^ ((uint)(tIdx + 1) * 2246822519u));
                float gate = 0.5f + 0.5f * HashSignedUnit(seed);
                if (gate > agitation.TendrilChance) { continue; }

                int segA = 1 + (int)((seed >> 8) % (BladePolylineSegments - 2));
                int segB = Math.Min(BladePolylineSegments, segA + 1 + (int)((seed >> 12) & 1u));
                float side = ((seed & 1u) == 0u) ? 1f : -1f;
                float reach = (4.5f + eff * 7.5f) * (0.65f + 0.35f * (0.5f + 0.5f * HashSignedUnit(unchecked(seed ^ 0x517CC1B7u))));

                float offA = halfThick * GetBladeProfileTaper(segA) * widthMod[segA] * 0.92f;
                float offB = halfThick * GetBladeProfileTaper(segB) * widthMod[segB] * 0.92f;
                Vector2 p0 = spinePts[segA] + perpDraw * (side * offA);
                Vector2 p3 = ((seed & 2u) == 0u)
                    ? (spinePts[segB] + perpDraw * (side * offB))
                    : (Vector2.Lerp(spinePts[segA], spinePts[segB], 0.85f) + perpDraw * (side * (offA + reach * 1.15f)) + fwdDraw * 4f);

                float j1 = HashSignedUnit(unchecked(seed ^ 0xA511E9B3u));
                float j2 = HashSignedUnit(unchecked(seed ^ 0x63D83595u));
                pts[0] = p0;
                pts[1] = Vector2.Lerp(p0, p3, 0.35f) + perpDraw * (side * (reach * (0.65f + 0.35f * MathF.Abs(j1)))) + fwdDraw * (j2 * 3.5f);
                pts[2] = Vector2.Lerp(p0, p3, 0.70f) + perpDraw * (side * (reach * (0.50f + 0.45f * MathF.Abs(j2)))) - fwdDraw * (j1 * 3.0f);
                pts[3] = p3;

                Color oCol = WithAdditiveAlpha(outerCol, 0.78f * powerScale);
                Color cCol = WithAdditiveAlpha(coreCol, 0.94f * powerScale);
                for (int k = 0; k < 3; k++)
                {
                    DrawDepthLine(sb, pts[k], pts[k + 1], oCol, 1.75f, outerDepth);
                    DrawDepthLine(sb, pts[k], pts[k + 1], cCol, 0.80f, coreDepth);
                }
            }
        }

        private static void DrawBehindHandBladeCollarVents(
            SpriteBatch sb,
            Vector2 emitterPos,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            Color outerCol,
            Color coreCol,
            float ventIntensity,
            float powerScale,
            ushort itemId,
            double now,
            float outerDepth,
            float coreDepth)
        {
            const float cos38 = 0.78801f;
            const float sin38 = 0.61566f;
            uint ventStep = (uint)(now * 28.0);

            for (int side = -1; side <= 1; side += 2)
            {
                uint seed = unchecked(((uint)itemId * 2246822519u) ^ (ventStep * 2654435761u) ^ (side > 0 ? 0x13579BDFu : 0x2468ACE0u));
                float flicker = 0.68f + 0.32f * (0.5f + 0.5f * HashSignedUnit(seed));
                float jetLen = (6.5f + 13.5f * ventIntensity) * flicker;

                Vector2 ventDir = -fwdDraw * cos38 + perpDraw * (side * sin38);
                Vector2 root = emitterPos + perpDraw * (side * 2.2f);
                Vector2 mid = root + ventDir * (jetLen * 0.55f);
                Vector2 tip = root + ventDir * jetLen;

                Color halo = WithAdditiveAlpha(outerCol, 0.54f * ventIntensity * powerScale);
                Color core = WithAdditiveAlpha(coreCol, 0.90f * ventIntensity * powerScale);
                DrawDepthLine(sb, root, mid, halo, 3.8f * (0.7f + 0.3f * ventIntensity), outerDepth);
                DrawDepthLine(sb, mid, tip, halo, 1.8f, outerDepth);
                DrawDepthLine(sb, root, mid, core, 1.55f, coreDepth);
                DrawDepthLine(sb, mid, tip, core, 0.75f, coreDepth);
            }
        }

        private void DrawBehindHandBladeEndFlares(
            SpriteBatch sb,
            Vector2 emitterPos,
            Vector2 liveTip,
            Color outerCol,
            Color coreCol,
            float ignitionProgress,
            bool isCollapsing,
            bool isVolatile,
            float eff,
            float powerScale,
            float tipWaveBright,
            ushort itemId,
            double now,
            float flareDepth)
        {
            if (_uiAtlasTexture is not { IsDisposed: false } atlasTex) { return; }

            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * (7.5 + eff * 6.0) + itemId * 0.37));
            float emitterScale = (0.16f + 0.03f * pulse + eff * 0.035f) * (isVolatile ? 1.15f : 1.0f);
            Color emitterGlow = WithAdditiveAlpha(Color.Lerp(outerCol, Color.White, 0.45f), Math.Clamp(0.82f * powerScale, 0f, 1f));
            sb.Draw(atlasTex, emitterPos, RectGlowFlare, emitterGlow, (float)(now * 1.4), AtlasFxOrigin, emitterScale, SpriteEffects.None, flareDepth);

            float tipScale = (0.095f + 0.025f * tipWaveBright + eff * 0.025f) * (isVolatile ? 1.18f : 1.0f);
            Color tipGlow = WithAdditiveAlpha(coreCol, Math.Clamp((0.70f + 0.22f * tipWaveBright) * powerScale, 0f, 1f));
            sb.Draw(atlasTex, liveTip, RectGlowFlare, tipGlow, -(float)(now * 1.8), AtlasFxOrigin, tipScale, SpriteEffects.None, flareDepth);

            if (!isCollapsing && ignitionProgress > 0.02f && ignitionProgress < 0.94f)
            {
                float flashAlpha = (1f - ignitionProgress) * 0.88f;
                float flashScale = 0.26f + (1f - ignitionProgress) * 0.22f;
                sb.Draw(atlasTex, liveTip, RectGlowFlare, WithAdditiveAlpha(coreCol, flashAlpha), ignitionProgress * 2.4f, AtlasFxOrigin, flashScale, SpriteEffects.None, flareDepth);

                float ringRadius = MathHelper.Lerp(8f, 34f, ignitionProgress);
                sb.Draw(atlasTex, emitterPos, RectHitRipple, WithAdditiveAlpha(outerCol, flashAlpha * 0.70f), ignitionProgress * 1.8f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, flareDepth);
            }
        }

        private void DrawBehindHandArcEmitter(
            SpriteBatch sb,
            Character character,
            Item item,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            float heldDepth,
            float minDepthExclusive,
            double now)
        {
            ComputeArcEmitterGeometry(character, item, isRightHand: false, now, out Vector2 muzzlePos, out Vector2 prongTop, out Vector2 sparkMid, out Vector2 prongBot);

            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * 9.0 + item.ID * 0.53));
            float powerScale = conditionRatio < 0.15f
                ? (0.45f + 0.55f * (0.5f + 0.5f * MathF.Sin((float)(now * 26.0))))
                : (0.80f + 0.20f * pulse);

            const int layerCount = 3;
            float dOuter = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 0, layerCount, minDepthExclusive);
            float dInner = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 1, layerCount, minDepthExclusive);
            float dFlare = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 2, layerCount, minDepthExclusive);

            Color outerCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
            Color coreCol = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.65f) : profile.CoreColor;

            float outerAlpha = profile.IsDarkCore ? 0.90f : 0.78f;
            DrawDepthLine(sb, prongTop, sparkMid, WithAdditiveAlpha(outerCol, outerAlpha * powerScale), profile.IsDarkCore ? 2.2f : 1.8f, dOuter);
            DrawDepthLine(sb, sparkMid, prongBot, WithAdditiveAlpha(outerCol, outerAlpha * powerScale), profile.IsDarkCore ? 2.2f : 1.8f, dOuter);

            if (profile.IsDarkCore)
            {
                Color obsidianCol = WithAdditiveAlpha(profile.CoreColor, 0.96f * powerScale);
                DrawDepthLine(sb, prongTop, sparkMid, obsidianCol, 1.25f, dInner);
                DrawDepthLine(sb, sparkMid, prongBot, obsidianCol, 1.25f, dInner);
                DrawDepthLine(sb, muzzlePos - new Vector2(1.5f, 0f), muzzlePos + new Vector2(1.5f, 0f), WithAdditiveAlpha(profile.PrimaryColor, 0.90f * powerScale), 3.0f, dInner);
            }
            else
            {
                DrawDepthLine(sb, prongTop, sparkMid, WithAdditiveAlpha(coreCol, 0.92f * powerScale), 0.90f, dInner);
                DrawDepthLine(sb, sparkMid, prongBot, WithAdditiveAlpha(coreCol, 0.92f * powerScale), 0.90f, dInner);
            }

            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float glowScale = (0.14f + 0.03f * pulse) * (profile.IsFulgurium ? 1.14f : 1.0f);
                sb.Draw(atlasTex, muzzlePos, RectGlowFlare, WithAdditiveAlpha(outerCol, (profile.IsDarkCore ? 0.78f : 0.72f) * powerScale), 0f, AtlasFxOrigin, glowScale, SpriteEffects.None, dFlare);
            }
        }

        // ---- Harmony Postfix: LightManager.DebugDrawVertices (Post-Lighting, Pre-LOS World Shield Pass) ----

        private static void LightManagerDebugDrawVerticesPostfix(SpriteBatch spriteBatch)
        {
            var inst = Instance;
            if (inst == null || spriteBatch == null) { return; }
            if (Screen.Selected != GameMain.GameScreen) { return; }

            Camera? cam = GameMain.GameScreen?.Cam;
            if (cam == null) { return; }

            if (ShieldStateStore.AllTrackedStates.Count == 0 &&
                inst._ripples.Count == 0 &&
                inst._dischargeRings.Count == 0 &&
                inst._cyberArcBolts.Count == 0 &&
                inst._bladeSlashes.Count == 0 &&
                inst._bladeEmbers.Count == 0 &&
                Character.Controlled?.ViewTarget is not Item &&
                !HasAnyDeployedProstheticWeapon() &&
                !IsLocalPlayerAimingExteriorRetrofit())
            {
                return;
            }

            inst.EnsureTexturesLoaded();

            // Inside GameScreen.DrawMap:167 the active batch is guaranteed to be:
            // Deferred, NonPremultiplied, LinearWrap, DepthStencilState.None, null, null, cam.Transform
            double now = Timing.TotalTime;
            bool endedOuter = false;
            bool restoredOuter = false;
            bool hasDarkCore = false;
            try
            {
                spriteBatch.End();
                endedOuter = true;

                spriteBatch.Begin(
                    SpriteSortMode.Deferred,
                    BlendState.Additive,
                    SamplerState.LinearWrap,
                    DepthStencilState.None,
                    RasterizerState.CullNone,
                    null,
                    cam.Transform);

                inst.DrawSubmarineShields(spriteBatch, cam, now);
                inst.DrawPeriscopeTurretStops(spriteBatch, cam);
                inst.DrawExteriorRetrofitPlacementPreview(spriteBatch, cam, now);
                inst.DrawBreachSeals(spriteBatch, cam, now);
                inst.DrawSanctuaryDomes(spriteBatch, cam, now);
                inst.DrawPersonalShields(spriteBatch, cam, now);
                hasDarkCore |= inst.DrawDeployedProstheticWeapons(spriteBatch, cam, now);
                inst.DrawRipplesAndDischarges(spriteBatch, cam, now);
                hasDarkCore |= inst.DrawCyberWeaponVfx(spriteBatch, cam);
                hasDarkCore |= inst.DrawBladeEmbers(spriteBatch, cam);

                spriteBatch.End();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldWorldRenderer.PostLightingPass error: {ex.Message}");
                if (endedOuter)
                {
                    try { spriteBatch.End(); } catch { }
                }
            }
            finally
            {
                if (endedOuter)
                {
                    try
                    {
                        spriteBatch.Begin(
                            SpriteSortMode.Deferred,
                            BlendState.NonPremultiplied,
                            SamplerState.LinearWrap,
                            DepthStencilState.None,
                            null,
                            null,
                            cam.Transform);
                        restoredOuter = true;
                    }
                    catch (Exception ex)
                    {
                        AegisShieldsMod.LogError($"ShieldWorldRenderer failed to restore SpriteBatch: {ex.Message}");
                    }
                }
            }

            // Render alpha-blended opaque obsidian-black inner cores for Thorium dark-core blades,
            // emitters, slashes, and lightning bolts straight inside the restored NonPremultiplied batch
            // so the black core is never washed out by the additive silver outer halo (zero extra flush).
            if (restoredOuter && hasDarkCore)
            {
                try
                {
                    inst.DrawDarkCoreOverlays(spriteBatch, cam, now);
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogError($"ShieldWorldRenderer.DarkCorePass error: {ex.Message}");
                }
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
                if (!state.IsEnabled || state.IsInterferenceDisabled || IsDetachedAttachable(item)) { continue; }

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
                    Color failCol = (state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor) * pulse;
                    DrawDashedContourOutline(sb, pts, failCol, 2.2f);
                }
                return;
            }

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.86f + 0.14f * (0.5f + 0.5f * (float)Math.Sin(now * 1.8));
            float impactAngleDeg = state.LastImpactAngleDeg;

            // Tighter hull-hugging parallel inner fade band (guarded against corner inversion) + smooth outer ocean feather
            float minHalf = Math.Min(env.HalfW, env.HalfH);
            float maxSafeBand = Math.Max(12f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
            float shellBand = Math.Clamp(minHalf * 0.12f, 22f, Math.Min(56f, maxSafeBand));
            float outerFeather = Math.Clamp(minHalf * 0.06f, 18f, 24f);

            float mistBasePeak = Math.Clamp((0.10f * breath + hitBoost * 0.20f) * alphaMult, 0.02f, 0.65f);
            float mistLobeBoost = 0.26f * alphaMult;
            float hexBasePeak = Math.Clamp((0.14f * breath + hitBoost * 0.24f) * alphaMult, 0.03f, 0.78f);
            float hexLobeBoost = 0.32f * alphaMult;
            float crestBaseAlpha = Math.Clamp((0.24f * breath + hitBoost * 0.38f) * alphaMult, 0.06f, 0.92f);
            float crestLobeBoost = 0.34f * alphaMult;

            // 1. Soft 3-stop parallel energy mist (0.0 -> peak @ envelope -> 0.0 outer ocean dissolve)
            if (GUI.WhiteTexture != null)
            {
                DrawContourFadingStrip(
                    sb, GUI.WhiteTexture, pts, norms, bearings,
                    innerNormalOffset: -shellBand, outerNormalOffset: 0f,
                    endpointFeatherFrac: 0f,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.064f);

                DrawContourFadingStrip(
                    sb, GUI.WhiteTexture, pts, norms, bearings,
                    innerNormalOffset: 0f, outerNormalOffset: outerFeather,
                    endpointFeatherFrac: 0f,
                    tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.062f);
            }

            // 2. Scrolled 3-stop hex lattice (world-space planar UVs — zero stretching along decks or corners)
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float uvScroll = (float)(now * 0.045);
                float hexOuterFeather = outerFeather * 0.85f;
                DrawContourFadingStrip(
                    sb, hexTex, pts, norms, bearings,
                    innerNormalOffset: -shellBand, outerNormalOffset: 0f,
                    endpointFeatherFrac: 0f,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 160f, layerDepth: 0.058f);

                DrawContourFadingStrip(
                    sb, hexTex, pts, norms, bearings,
                    innerNormalOffset: 0f, outerNormalOffset: hexOuterFeather,
                    endpointFeatherFrac: 0f,
                    tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 160f, layerDepth: 0.056f);
            }

            // 3. Single delicate shimmer crest with localized impact flare
            DrawContourCrestLine(
                sb, pts, bearings, endpointFeatherFrac: 0f,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost, thickness: 1.8f);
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
                    Color failCol = (state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor) * blink;
                    DrawDashedContourOutline(sb, pts, failCol, 2.4f);
                }
                return;
            }

            float minHalf = Math.Min(env.HalfW, env.HalfH);
            float maxSafeBand = Math.Max(14f, Math.Min(env.CornerR - 6f, minHalf * 0.45f));
            float bandWidth = Math.Clamp(minHalf * 0.14f, 26f, Math.Min(56f, maxSafeBand));
            const float outerFeather = 22f;

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.0));
            float impactAngleDeg = state.LastImpactAngleDeg;
            const float endFeatherFrac = 0.16f;

            float mistBasePeak = Math.Clamp((0.20f * breath + hitBoost * 0.20f) * alphaMult, 0.04f, 0.72f);
            float mistLobeBoost = 0.26f * alphaMult;
            float hexBasePeak = Math.Clamp((0.28f * breath + hitBoost * 0.24f) * alphaMult, 0.05f, 0.84f);
            float hexLobeBoost = 0.32f * alphaMult;
            float crestBaseAlpha = Math.Clamp((0.48f * breath + hitBoost * 0.32f) * alphaMult, 0.12f, 0.95f);
            float crestLobeBoost = 0.30f * alphaMult;

            // 1. Soft 3-stop additive conformal mist with smoothstep angular endpoint taper (0.0 at ends)
            if (GUI.WhiteTexture != null)
            {
                DrawContourFadingStrip(
                    sb, GUI.WhiteTexture, pts, norms, bearings,
                    innerNormalOffset: -bandWidth, outerNormalOffset: 0f,
                    endpointFeatherFrac: endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.062f);

                DrawContourFadingStrip(
                    sb, GUI.WhiteTexture, pts, norms, bearings,
                    innerNormalOffset: 0f, outerNormalOffset: outerFeather,
                    endpointFeatherFrac: endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.060f);
            }

            // 2. Layered tiled scrolled hex-grid 3-stop strip along the conformal Focus arc
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float uvScroll = (float)(now * 0.08);
                float hexOuterFeather = outerFeather * 0.82f;
                DrawContourFadingStrip(
                    sb, hexTex, pts, norms, bearings,
                    innerNormalOffset: -bandWidth, outerNormalOffset: 0f,
                    endpointFeatherFrac: endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 150f, layerDepth: 0.056f);

                DrawContourFadingStrip(
                    sb, hexTex, pts, norms, bearings,
                    innerNormalOffset: 0f, outerNormalOffset: hexOuterFeather,
                    endpointFeatherFrac: endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 150f, layerDepth: 0.054f);
            }

            // 3. Delicate angular-tapered crest line (no harsh radial end-caps in world space)
            DrawContourCrestLine(
                sb, pts, bearings, endpointFeatherFrac: endFeatherFrac,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost,
                thickness: 2.6f);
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
                    Color failCol = (state.IsEmpDisrupted ? new Color(185, 100, 255, 255) : state.ShieldDef.CollapseColor) * blink;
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
            float impactAngleDeg = state.LastImpactAngleDeg;
            const float endFeatherFrac = 0.18f;
            const int arcSegments = 32;

            float mistBasePeak = Math.Clamp((0.12f * breath + hitBoost * 0.20f) * alphaMult, 0.03f, 0.70f);
            float mistLobeBoost = 0.26f * alphaMult;
            float hexBasePeak = Math.Clamp((0.18f * breath + hitBoost * 0.24f) * alphaMult, 0.04f, 0.82f);
            float hexLobeBoost = 0.32f * alphaMult;
            float crestBaseAlpha = Math.Clamp((0.36f * breath + hitBoost * 0.34f) * alphaMult, 0.10f, 0.94f);
            float crestLobeBoost = 0.32f * alphaMult;

            // 1. Soft 3-stop additive turret-anchored circular mist (0 -> peak -> 0 radially + 18% angular fade)
            if (GUI.WhiteTexture != null)
            {
                DrawFadingCircularArcStrip(
                    sb, GUI.WhiteTexture, turretDraw,
                    innerR, localRadiusPx,
                    visualFacingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.062f);

                DrawFadingCircularArcStrip(
                    sb, GUI.WhiteTexture, turretDraw,
                    localRadiusPx, localRadiusPx + outerFeather,
                    visualFacingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.060f);
            }

            // 2. Layered tiled scrolled hex-grid 3-stop strip along the circular turret umbrella
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float uvScroll = (float)(now * 0.075);
                float hexOuterFeather = outerFeather * 0.82f;
                DrawFadingCircularArcStrip(
                    sb, hexTex, turretDraw,
                    innerR, localRadiusPx,
                    visualFacingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 150f, layerDepth: 0.056f);

                DrawFadingCircularArcStrip(
                    sb, hexTex, turretDraw,
                    localRadiusPx, localRadiusPx + hexOuterFeather,
                    visualFacingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 150f, layerDepth: 0.054f);
            }

            // 3. Delicate angular-tapered crest line with localized impact glow lobe
            DrawFadingCircularArcCrest(
                sb, turretDraw, localRadiusPx,
                visualFacingDeg, arcDeg, arcSegments, endFeatherFrac,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost,
                thickness: isLarge ? 2.4f : 2.0f);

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
            Vector2 toCursor = localChar.CursorWorldPosition - viewItem.DrawPosition;
            if (toCursor.LengthSquared() > 16f)
            {
                float cursorDeg = ShieldMath.VectorToAngleDeg(toCursor);
                ShieldMath.ClampTurretBearing(cursorDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out cursorClamped);
                cursorDeltaFromCenter = ShieldMath.DeltaAngleDeg(cursorDeg, mountCenterDeg);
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

        private static bool TryGetLocalAimedExteriorRetrofit(
            out Character? controlled,
            out Item? retrofitItem,
            out Holdable? holdable)
        {
            controlled = null;
            retrofitItem = null;
            holdable = null;

            if (Screen.Selected == GameMain.SubEditorScreen) { return false; }

            Character? localChar = Character.Controlled;
            if (localChar == null || localChar.Removed || localChar.IsDead || !localChar.IsKeyDown(InputType.Aim))
            {
                return false;
            }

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
                    if (!seal.IsOperational || !ReferenceEquals(item.Submarine, gap.Submarine) || IsDetachedAttachable(item))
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

                    DrawBreachLattice(sb, emitterDraw, gap, tint, alpha, now);
                }
            }

            // Draw Option A Traffic-Light bezel status halo on mounted ON/Fault Breach-Seal units
            // (calm steady emerald ring on Standby, bold pulsing cyan-emerald ring while Sealing, pulsing warning rim on Faults)
            int defaultMaxCap = ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches;
            for (int i = 0; i < seals.Count; i++)
            {
                var state = seals[i];
                var item = state?.Item;
                if (state == null || item == null || item.Removed) { continue; }

                bool isMounted = item.ParentInventory == null && item.Submarine != null && !IsDetachedAttachable(item);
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

                DrawEllipseOutline(sb, WorldToDraw(emitterWorld), ringR, ringR, 20, vis.BezelRingColor * ringAlpha, thickness);
            }
        }

        private void DrawBreachLattice(SpriteBatch sb, Vector2 emitterDraw, Gap gap, Color tint, float alpha, double now)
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

        // ---- Personal Shields (Directional Frontal Arc & 360 Contour) ----

        private void DrawPersonalShields(SpriteBatch sb, Camera cam, double now)
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            bool allowDouble360 = ShieldDefinitions.Settings.AllowDouble360Stacking;

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                if (!IsBoundsNearWorldView(c.DrawPosition, 260f, 260f, worldView)) { continue; }

                // Check OuterClothes & Bag 360° personal shields (read-only TryGet)
                ShieldRuntimeState? outer360 = TryGetRenderable360Slot(inv.GetItemInLimbSlot(InvSlotType.OuterClothes));
                ShieldRuntimeState? bag360 = TryGetRenderable360Slot(inv.GetItemInLimbSlot(InvSlotType.Bag));
                if (bag360 != null && ReferenceEquals(bag360, outer360))
                {
                    bag360 = null;
                }

                bool drawOuter360 = outer360 != null;
                bool drawBag360 = bag360 != null && (outer360 == null || allowDouble360);
                if (drawOuter360 || drawBag360)
                {
                    ShieldMath.OrientedBodyEnvelope bodyEnv = ResolvePersonal360Envelope(c, now);
                    bool dualStacked = drawOuter360 && drawBag360;

                    // Inner layer (Helios Belt in Bag) sits at nominal full-body fit;
                    // Outer layer (OuterClothes 360° shield: Vanguard Harness or Shielded Diving Suit) expands cleanly outward when both are stacked.
                    if (drawBag360)
                    {
                        DrawPersonal360Shield(
                            sb, c, bag360!, bodyEnv, now,
                            majorOffsetPx: 0f,
                            minorOffsetPx: 0f,
                            idleAlphaScale: dualStacked ? 0.78f : 1.0f);
                    }
                    if (drawOuter360)
                    {
                        DrawPersonal360Shield(
                            sb, c, outer360!, bodyEnv, now,
                            majorOffsetPx: dualStacked ? 9f : 0f,
                            minorOffsetPx: dualStacked ? 8f : 0f,
                            idleAlphaScale: 1.0f);
                    }
                }

                // Check Directional buckler / prosthetic arm shield(s) across all directional slots
                // (supports single Left or Right prosthetic, and handheld + prosthetic)
                ShieldRuntimeState? drawn0 = null, drawn1 = null, drawn2 = null;
                for (int s = 0; s < DirectionalRenderSlots.Length; s++)
                {
                    InvSlotType slot = DirectionalRenderSlots[s];
                    if (!TryGetRenderableDirectionalSlot(c, inv.GetItemInLimbSlot(slot), slot, out var dirShield))
                    {
                        continue;
                    }
                    if (ReferenceEquals(dirShield, drawn0) || ReferenceEquals(dirShield, drawn1) || ReferenceEquals(dirShield, drawn2))
                    {
                        continue;
                    }
                    if (drawn0 == null) { drawn0 = dirShield; }
                    else if (drawn1 == null) { drawn1 = dirShield; }
                    else if (drawn2 == null) { drawn2 = dirShield; }

                    DrawPersonalDirectionalShield(sb, c, dirShield, slot, now);
                }
            }
        }

        private static ShieldRuntimeState? TryGetRenderable360Slot(Item? item)
        {
            if (item == null || item.Removed) { return null; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return null; }
            if (st.ShieldDef.Category != ShieldCategory.Personal360 || !st.IsOperational) { return null; }
            return st;
        }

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

        private static bool TryGetRenderableDirectionalSlot(Character character, Item? item, InvSlotType slot, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return false; }
            if (st.ShieldDef.Category != ShieldCategory.PersonalDirectional ||
                !st.IsOperational ||
                !PersonalShieldManager.IsValidActiveEquipSlot(st.ShieldDef, slot))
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

        private void DrawPersonalDirectionalShield(SpriteBatch sb, Character character, ShieldRuntimeState state, InvSlotType equippedSlot, double now)
        {
            bool isProsthetic = state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisProsthetic, StringComparison.OrdinalIgnoreCase);
            if (isProsthetic)
            {
                DrawPersonalProstheticArc(sb, character, state, equippedSlot, now);
            }
            else
            {
                DrawPersonalStraightBarrier(sb, character, state, now);
            }
        }

        private void DrawPersonalStraightBarrier(SpriteBatch sb, Character character, ShieldRuntimeState state, double now)
        {
            Item? item = state.Item;
            float scale = item != null ? Math.Max(0.1f, item.Scale) : 0.5f;
            float shieldHalfH = ShieldMath.AegisStraightBarrierSpriteHeightPx * scale * 0.5f - 4f;
            float barrierHalfH = shieldHalfH + ShieldMath.AegisStraightBarrierWingExtPx;
            float frontFaceOffset = ShieldMath.AegisStraightBarrierSpriteWidthPx * scale * 0.5f * 0.62f + 4f;

            Vector2 shieldDrawPos;
            Vector2 worldFwd;
            Vector2 worldEdge;
            if (item?.body != null && item.body.Enabled)
            {
                shieldDrawPos = WorldToDraw(item.body.DrawPosition);
                ShieldMath.ComputeStraightBarrierBasis(item.body.DrawRotation, item.body.Dir, out worldFwd, out worldEdge);
            }
            else
            {
                float facingDeg = ResolveCharacterFacingDeg(character, state);
                float aimRad = facingDeg * ShieldMath.DegToRad;
                worldFwd = new Vector2(MathF.Cos(aimRad), MathF.Sin(aimRad));
                worldEdge = new Vector2(-worldFwd.Y, worldFwd.X);
                shieldDrawPos = WorldToDraw(character.DrawPosition + worldFwd * 52f);
            }

            Vector2 forwardDraw = new Vector2(worldFwd.X, -worldFwd.Y);
            Vector2 edgeAxisDraw = new Vector2(worldEdge.X, -worldEdge.Y);
            Vector2 faceCenter = shieldDrawPos + forwardDraw * frontFaceOffset;

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            float breath = 0.90f + 0.10f * (0.5f + 0.5f * (float)Math.Sin(now * 2.6));
            float mistPeak = Math.Clamp((0.16f * breath + hitBoost * 0.36f) * alphaMult, 0.05f, 0.72f);
            float hexPeak = Math.Clamp((0.24f * breath + hitBoost * 0.46f) * alphaMult, 0.08f, 0.85f);
            float crestAlpha = Math.Clamp((0.55f * breath + hitBoost * 0.43f) * alphaMult, 0.18f, 0.98f);

            // 1. Soft 3-stop fading planar mist across the shield face + straight top/bottom wings
            if (GUI.WhiteTexture != null)
            {
                DrawStraightBarrierQuadStrip(
                    sb, GUI.WhiteTexture, faceCenter, forwardDraw, edgeAxisDraw,
                    shieldHalfH, barrierHalfH,
                    backOffset: -6f, frontOffset: 16f,
                    tint, mistPeak, useLocalUv: false, uvScroll: 0f, layerDepth: 0.054f);
            }

            // 2. Shield-local tiled hex lattice (zero shearing as player rotates aim in 360°)
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                DrawStraightBarrierQuadStrip(
                    sb, hexTex, faceCenter, forwardDraw, edgeAxisDraw,
                    shieldHalfH, barrierHalfH,
                    backOffset: -5f, frontOffset: 13f,
                    tint, hexPeak, useLocalUv: true, uvScroll: (float)(now * 0.32), layerDepth: 0.050f);
            }

            // 3. Straight tapered leading crest line along faceCenter (solid between physical edges, smoothstep fade on wings)
            Vector2 botProng = faceCenter - edgeAxisDraw * shieldHalfH;
            Vector2 topProng = faceCenter + edgeAxisDraw * shieldHalfH;
            ShapeExtensions.DrawLine(sb, botProng, topProng, WithAdditiveAlpha(tint, crestAlpha * 0.92f), 2.2f);

            const int wingSteps = 4;
            float wingLen = barrierHalfH - shieldHalfH;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 prevPt = faceCenter + edgeAxisDraw * (side * shieldHalfH);
                for (int k = 1; k <= wingSteps; k++)
                {
                    float frac = (float)k / wingSteps;
                    float midFrac = (k - 0.5f) / wingSteps;
                    float segFade = SmoothStep(0f, 1f, 1f - midFrac);
                    Vector2 curPt = faceCenter + edgeAxisDraw * (side * (shieldHalfH + wingLen * frac));
                    ShapeExtensions.DrawLine(sb, prevPt, curPt, WithAdditiveAlpha(tint, crestAlpha * segFade), 2.2f);
                    prevPt = curPt;
                }
            }

            // 4. Emitter-prong flares right at the physical top & bottom edges of the handheld shield + hit glint
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float prongScale = 0.17f + 0.025f * (float)Math.Sin(now * 6.0) + hitBoost * 0.09f;
                Color prongCol = WithAdditiveAlpha(tint, crestAlpha * 0.65f);
                sb.Draw(atlasTex, topProng, RectGlowFlare, prongCol, 0f, AtlasFxOrigin, prongScale, SpriteEffects.None, 0.042f);
                sb.Draw(atlasTex, botProng, RectGlowFlare, prongCol, 0f, AtlasFxOrigin, prongScale, SpriteEffects.None, 0.042f);

                if (hitBoost > 0.01f && state.LastHitWorldPos != Vector2.Zero)
                {
                    Vector2 hitRel = WorldToDraw(state.LastHitWorldPos) - faceCenter;
                    float projAlongEdge = Math.Clamp(Vector2.Dot(hitRel, edgeAxisDraw), -barrierHalfH, barrierHalfH);
                    Vector2 glintPos = faceCenter + edgeAxisDraw * projAlongEdge;
                    Color flashCol = WithAdditiveAlpha(Color.Lerp(tint, Color.White, 0.55f), hitBoost * 0.90f);
                    sb.Draw(atlasTex, glintPos, RectGlowFlare, flashCol, 0f, AtlasFxOrigin, 0.28f + hitBoost * 0.14f, SpriteEffects.None, 0.038f);
                }
            }
        }

        private void DrawPersonalProstheticArc(SpriteBatch sb, Character character, ShieldRuntimeState state, InvSlotType equippedSlot, double now)
        {
            bool isRight = equippedSlot == InvSlotType.RightHandProsthetic;
            LimbType forearmType = isRight ? LimbType.RightForearm : LimbType.LeftForearm;
            LimbType handType = isRight ? LimbType.RightHand : LimbType.LeftHand;

            Vector2 charWorld = character.DrawPosition;
            Vector2 baseEmitterWorld = charWorld;
            if (character.AnimController is { SimplePhysicsEnabled: false } anim)
            {
                var forearm = anim.GetLimb(forearmType, excludeSevered: true);
                var hand = anim.GetLimb(handType, excludeSevered: true);

                bool hasForearm = forearm != null && !forearm.Removed && !forearm.IsSevered && forearm.body != null;
                bool hasHand = hand != null && !hand.Removed && !hand.IsSevered && hand.body != null;

                Vector2 candidate = baseEmitterWorld;
                if (hasForearm && hasHand)
                {
                    candidate = Vector2.Lerp(forearm!.DrawPosition, hand!.DrawPosition, 0.35f);
                }
                else if (hasForearm)
                {
                    candidate = forearm!.DrawPosition;
                }
                else if (hasHand)
                {
                    candidate = hand!.DrawPosition;
                }

                if (float.IsFinite(candidate.X) && float.IsFinite(candidate.Y) &&
                    Vector2.DistanceSquared(candidate, charWorld) <= 220f * 220f)
                {
                    baseEmitterWorld = candidate;
                }
            }

            float facingDeg;
            if (ReferenceEquals(character, Character.Controlled) || AegisShieldsMod.IsAuthoritative)
            {
                Vector2 cursorDelta = character.CursorWorldPosition - charWorld;
                facingDeg = cursorDelta.LengthSquared() > 4f
                    ? ShieldMath.VectorToAngleDeg(cursorDelta)
                    : ResolveCharacterFacingDeg(character, state);
            }
            else
            {
                facingDeg = ResolveCharacterFacingDeg(character, state);
            }

            Vector2 aimDir = ShieldMath.AngleDegToVector(facingDeg);
            Vector2 emitterWorld = baseEmitterWorld + aimDir * ProstheticEmitterForwardOffsetPx;
            Vector2 arcCenterWorld = ShieldMath.ComputeProstheticArcCenter(charWorld, aimDir);
            Vector2 emitterDraw = WorldToDraw(emitterWorld);
            Vector2 arcCenterDraw = WorldToDraw(arcCenterWorld);
            float arcDeg = Math.Clamp(state.ShieldDef.ArcWidthDegrees, 30f, 359f);

            float outerR = state.ShieldDef.RadiusPx > 1f ? state.ShieldDef.RadiusPx : ProstheticDefaultRadiusPx;
            float bandWidth = Math.Clamp(outerR * (1f - ProstheticArcInnerRatio), 18f, 38f);
            float innerR = Math.Max(16f, outerR - bandWidth);
            float outerFeather = Math.Clamp(outerR * ProstheticArcFeatherRatio, 8f, 18f);
            float outerFeatherR = outerR + outerFeather;
            float hexOuterR = outerR + outerFeather * 0.80f;
            const int arcSegments = 28;
            const float endFeatherFrac = 0.16f;

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.4));

            float impactAngleDeg = state.LastImpactAngleDeg;
            bool hasLocalizedHit = hitBoost > 0.01f && state.LastHitWorldPos != Vector2.Zero;
            if (hasLocalizedHit)
            {
                Vector2 hitDelta = state.LastHitWorldPos - arcCenterWorld;
                if (hitDelta.LengthSquared() >= 1e-4f)
                {
                    float rawHitDeg = ShieldMath.VectorToAngleDeg(hitDelta);
                    float halfArc = arcDeg * 0.5f;
                    impactAngleDeg = ShieldMath.NormalizeAngleDeg(
                        facingDeg + Math.Clamp(ShieldMath.DeltaAngleDeg(rawHitDeg, facingDeg), -halfArc, halfArc));
                }
            }

            float mistBasePeak = Math.Clamp((0.14f * breath + hitBoost * 0.22f) * alphaMult, 0.04f, 0.72f);
            float mistLobeBoost = 0.28f * alphaMult;
            float hexBasePeak = Math.Clamp((0.20f * breath + hitBoost * 0.26f) * alphaMult, 0.05f, 0.84f);
            float hexLobeBoost = 0.34f * alphaMult;
            float crestBaseAlpha = Math.Clamp((0.42f * breath + hitBoost * 0.34f) * alphaMult, 0.12f, 0.96f);
            float crestLobeBoost = 0.36f * alphaMult;

            // 1. Soft 3-stop radial + angular-tapered bulwark holo-mist (0.0 -> peak -> 0.0) with localized impact lobe
            if (GUI.WhiteTexture != null)
            {
                DrawFadingCircularArcStrip(
                    sb, GUI.WhiteTexture, arcCenterDraw, innerR, outerR,
                    facingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.054f);

                DrawFadingCircularArcStrip(
                    sb, GUI.WhiteTexture, arcCenterDraw, outerR, outerFeatherR,
                    facingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll: 0f, invTile: 0f, layerDepth: 0.052f);
            }

            // 2. Scrolled 3-stop hex lattice across the heavy directional bulwark arc
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float uvScroll = (float)(now * 0.10);
                DrawFadingCircularArcStrip(
                    sb, hexTex, arcCenterDraw, innerR, outerR,
                    facingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 128f, layerDepth: 0.049f);

                DrawFadingCircularArcStrip(
                    sb, hexTex, arcCenterDraw, outerR, hexOuterR,
                    facingDeg, arcDeg, arcSegments, endFeatherFrac,
                    tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, uvScroll, invTile: 1f / 128f, layerDepth: 0.047f);
            }

            // 3. Three additive projector fan filaments linking the forearm emitter plate to the inner bulwark arc
            float filamentTargetR = innerR + bandWidth * 0.35f;
            if (Vector2.DistanceSquared(emitterDraw, arcCenterDraw) < filamentTargetR * filamentTargetR)
            {
                float centerBeamAlpha = Math.Clamp((0.18f * breath + hitBoost * 0.24f) * alphaMult, 0.04f, 0.48f);
                float sideBeamAlpha = Math.Clamp((0.12f * breath + hitBoost * 0.18f) * alphaMult, 0.03f, 0.36f);
                float shoulderOffsetDeg = arcDeg * 0.32f;

                Vector2 apexInnerDraw = arcCenterDraw + new Vector2(aimDir.X, -aimDir.Y) * filamentTargetR;
                float leftShoulderRad = -(facingDeg - shoulderOffsetDeg) * ShieldMath.DegToRad;
                float rightShoulderRad = -(facingDeg + shoulderOffsetDeg) * ShieldMath.DegToRad;
                Vector2 leftShoulderDraw = arcCenterDraw + new Vector2(MathF.Cos(leftShoulderRad), MathF.Sin(leftShoulderRad)) * filamentTargetR;
                Vector2 rightShoulderDraw = arcCenterDraw + new Vector2(MathF.Cos(rightShoulderRad), MathF.Sin(rightShoulderRad)) * filamentTargetR;

                ShapeExtensions.DrawLine(sb, emitterDraw, apexInnerDraw, WithAdditiveAlpha(tint, centerBeamAlpha), 1.5f);
                ShapeExtensions.DrawLine(sb, emitterDraw, leftShoulderDraw, WithAdditiveAlpha(tint, sideBeamAlpha), 1.15f);
                ShapeExtensions.DrawLine(sb, emitterDraw, rightShoulderDraw, WithAdditiveAlpha(tint, sideBeamAlpha), 1.15f);
            }

            // 4. Angular-tapered bulwark crest with localized impact glow lobe
            DrawFadingCircularArcCrest(
                sb, arcCenterDraw, outerR, facingDeg, arcDeg, arcSegments, endFeatherFrac,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost, thickness: 2.3f);

            // 5. Forearm emitter-node flare + bulwark apex & localized impact glint
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float nodeScale = 0.16f + 0.02f * (float)Math.Sin(now * 6.0) + hitBoost * 0.06f;
                Color nodeCol = WithAdditiveAlpha(Color.Lerp(tint, Color.White, 0.25f), Math.Clamp(crestBaseAlpha * 0.85f, 0.14f, 0.88f));
                sb.Draw(atlasTex, emitterDraw, RectGlowFlare, nodeCol, 0f, AtlasFxOrigin, nodeScale, SpriteEffects.None, 0.042f);

                Vector2 apexDraw = arcCenterDraw + new Vector2(aimDir.X, -aimDir.Y) * outerR;
                Color apexCol = (!hasLocalizedHit && hitBoost > 0.01f)
                    ? WithAdditiveAlpha(flashTint, Math.Clamp(crestBaseAlpha * 0.65f + hitBoost * 0.35f, 0.20f, 0.98f))
                    : WithAdditiveAlpha(tint, Math.Clamp(crestBaseAlpha * 0.56f, 0.10f, 0.62f));
                float apexScale = (!hasLocalizedHit && hitBoost > 0.01f) ? (0.24f + hitBoost * 0.10f) : 0.20f;
                sb.Draw(atlasTex, apexDraw, RectGlowFlare, apexCol, 0f, AtlasFxOrigin, apexScale, SpriteEffects.None, 0.040f);

                if (hasLocalizedHit)
                {
                    Vector2 hitGlintWorld = arcCenterWorld + ShieldMath.AngleDegToVector(impactAngleDeg) * outerR;
                    Color hitCol = WithAdditiveAlpha(flashTint, Math.Clamp(hitBoost * 0.94f, 0.20f, 0.98f));
                    sb.Draw(atlasTex, WorldToDraw(hitGlintWorld), RectGlowFlare, hitCol, 0f, AtlasFxOrigin, 0.28f + hitBoost * 0.14f, SpriteEffects.None, 0.038f);
                }
            }
        }

        private ShieldMath.OrientedBodyEnvelope ResolvePersonal360Envelope(Character character, double now)
        {
            Vector2 torsoPos = character.DrawPosition;
            ShieldMath.OrientedBodyEnvelope raw;

            var anim = character.AnimController;
            var limbs = anim?.Limbs;
            if (anim == null || anim.SimplePhysicsEnabled || limbs == null || limbs.Length == 0)
            {
                raw = ShieldMath.CreateDefaultPersonal360Envelope(torsoPos);
            }
            else
            {
                Span<ShieldMath.BodyLimbSample> samples = stackalloc ShieldMath.BodyLimbSample[24];
                int sampleCount = 0;

                bool hasHead = false;
                Vector2 headPos = Vector2.Zero;
                bool hasTorso = false;
                Vector2 torsoLimbPos = torsoPos;
                bool hasWaist = false;
                Vector2 waistPos = Vector2.Zero;
                Vector2 feetSum = Vector2.Zero;
                int feetCount = 0;
                Vector2 legsSum = Vector2.Zero;
                int legsCount = 0;
                Vector2 thighsSum = Vector2.Zero;
                int thighsCount = 0;

                for (int i = 0; i < limbs.Length && sampleCount < samples.Length; i++)
                {
                    Limb? limb = limbs[i];
                    if (limb == null || limb.Removed || limb.IsSevered || limb.body == null) { continue; }

                    Vector2 pos = limb.DrawPosition;
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) { continue; }
                    // Guard against glitched/stretched physics limbs exploding the aura radius
                    if (Vector2.DistanceSquared(pos, torsoPos) > 260f * 260f) { continue; }

                    switch (limb.type)
                    {
                        case LimbType.Head:
                            hasHead = true;
                            headPos = pos;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 32f, 18f, 24f);
                            break;
                        case LimbType.Torso:
                            hasTorso = true;
                            torsoLimbPos = pos;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 22f, 22f, 28f);
                            break;
                        case LimbType.Waist:
                            hasWaist = true;
                            waistPos = pos;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 22f, 22f, 28f);
                            break;
                        case LimbType.LeftThigh:
                        case LimbType.RightThigh:
                            thighsSum += pos;
                            thighsCount++;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 18f, 18f, 22f);
                            break;
                        case LimbType.LeftLeg:
                        case LimbType.RightLeg:
                            legsSum += pos;
                            legsCount++;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 18f, 18f, 22f);
                            break;
                        case LimbType.LeftFoot:
                        case LimbType.RightFoot:
                            feetSum += pos;
                            feetCount++;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 16f, 18f, 22f);
                            break;
                        case LimbType.LeftArm:
                        case LimbType.RightArm:
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 16f, 16f, 22f);
                            break;
                        case LimbType.LeftForearm:
                        case LimbType.RightForearm:
                        case LimbType.LeftHand:
                        case LimbType.RightHand:
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 14f, 14f, 16f, clampLateralReach: true);
                            break;
                    }
                }

                Vector2 spineTop = hasHead ? headPos : (hasTorso ? torsoLimbPos : torsoPos);
                bool hasBottom = false;
                Vector2 spineBottom = torsoPos;
                if (feetCount > 0)
                {
                    spineBottom = feetSum / feetCount;
                    hasBottom = true;
                }
                else if (legsCount > 0)
                {
                    spineBottom = legsSum / legsCount;
                    hasBottom = true;
                }
                else if (thighsCount > 0)
                {
                    spineBottom = thighsSum / thighsCount;
                    hasBottom = true;
                }
                else if (hasWaist)
                {
                    spineBottom = waistPos;
                    hasBottom = true;
                }

                bool hasValidSpine = hasBottom && Vector2.DistanceSquared(spineBottom, spineTop) > 16f;
                raw = sampleCount > 0
                    ? ShieldMath.FitOrientedBodyEnvelope(samples.Slice(0, sampleCount), torsoPos, spineBottom, spineTop, hasValidSpine)
                    : ShieldMath.CreateDefaultPersonal360Envelope(torsoPos);
            }

            Vector2 rawRelCenter = raw.CenterWorld - torsoPos;
            float rawAxisAngleRad = MathF.Atan2(raw.AxisUpWorld.Y, raw.AxisUpWorld.X);
            ushort charId = character.ID;

            if (_personalAuraCache.TryGetValue(charId, out SmoothedPersonalAura prev) &&
                now - prev.LastUpdateTime <= 0.5)
            {
                float dt = (float)Math.Clamp(now - prev.LastUpdateTime, 0.0, 0.15);
                if (dt > 1e-5f)
                {
                    float kPos = 1f - MathF.Exp(-dt / 0.08f);
                    float kAng = 1f - MathF.Exp(-dt / 0.09f);
                    float kExpand = 1f - MathF.Exp(-dt / 0.06f);
                    float kShrink = 1f - MathF.Exp(-dt / 0.20f);

                    prev.RelCenterWorld = Vector2.Lerp(prev.RelCenterWorld, rawRelCenter, kPos);
                    float angDiff = MathHelper.WrapAngle(rawAxisAngleRad - prev.AxisAngleRad);
                    prev.AxisAngleRad = MathHelper.WrapAngle(prev.AxisAngleRad + angDiff * kAng);

                    prev.MajorRadiusPx += (raw.MajorRadiusPx - prev.MajorRadiusPx) * (raw.MajorRadiusPx >= prev.MajorRadiusPx ? kExpand : kShrink);
                    prev.MinorRadiusPx += (raw.MinorRadiusPx - prev.MinorRadiusPx) * (raw.MinorRadiusPx >= prev.MinorRadiusPx ? kExpand : kShrink);
                    prev.LastUpdateTime = now;
                    _personalAuraCache[charId] = prev;
                }

                return new ShieldMath.OrientedBodyEnvelope(
                    torsoPos + prev.RelCenterWorld,
                    new Vector2(MathF.Cos(prev.AxisAngleRad), MathF.Sin(prev.AxisAngleRad)),
                    prev.MajorRadiusPx,
                    prev.MinorRadiusPx);
            }

            _personalAuraCache[charId] = new SmoothedPersonalAura
            {
                RelCenterWorld = rawRelCenter,
                AxisAngleRad = rawAxisAngleRad,
                MajorRadiusPx = raw.MajorRadiusPx,
                MinorRadiusPx = raw.MinorRadiusPx,
                LastUpdateTime = now
            };
            return raw;
        }

        private void DrawPersonal360Shield(
            SpriteBatch sb,
            Character character,
            ShieldRuntimeState state,
            ShieldMath.OrientedBodyEnvelope bodyEnv,
            double now,
            float majorOffsetPx = 0f,
            float minorOffsetPx = 0f,
            float idleAlphaScale = 1.0f)
        {
            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            if (alphaMult <= 0.02f) { return; }

            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.62f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.2));
            float pct = state.NormalizedCharge;
            float dmgBoost = pct < 0.995f ? Math.Clamp((1f - pct) * 0.35f, 0f, 0.35f) : 0f;
            float idleScale = Math.Clamp(idleAlphaScale + dmgBoost, 0.55f, 1.35f);
            float impactAngleDeg = state.LastImpactAngleDeg;

            Vector2 centerDraw = WorldToDraw(bodyEnv.CenterWorld);
            Vector2 axisMajorDraw = new Vector2(bodyEnv.AxisUpWorld.X, -bodyEnv.AxisUpWorld.Y);
            float axisLenSq = axisMajorDraw.LengthSquared();
            if (axisLenSq > 1e-6f)
            {
                axisMajorDraw /= MathF.Sqrt(axisLenSq);
            }
            else
            {
                axisMajorDraw = new Vector2(0f, -1f);
            }
            // Right-handed CW perpendicular in draw space (+X right, +Y down) for front-facing quad winding at all tilts
            Vector2 axisMinorDraw = new Vector2(-axisMajorDraw.Y, axisMajorDraw.X);

            float majorR = Math.Max(48f, bodyEnv.MajorRadiusPx + majorOffsetPx);
            float minorR = Math.Max(34f, bodyEnv.MinorRadiusPx + minorOffsetPx);
            float innerMajor = Math.Max(18f, majorR - 18f);
            float innerMinor = Math.Max(14f, minorR - 14f);
            const float outerFeatherMajor = 10f;
            const float outerFeatherMinor = 9f;
            const int bodySegments = 36;
            const float impactLobeHalfSpan = 42f;

            float mistBasePeak = Math.Clamp((0.10f * breath * idleScale + hitBoost * 0.28f) * alphaMult, 0.02f, 0.62f);
            float mistLobeBoost = 0.30f * alphaMult;
            float hexBasePeak = Math.Clamp((0.15f * breath * idleScale + hitBoost * 0.34f) * alphaMult, 0.03f, 0.76f);
            float hexLobeBoost = 0.36f * alphaMult;
            float crestBaseAlpha = Math.Clamp((0.28f * breath * idleScale + hitBoost * 0.44f) * alphaMult, 0.07f, 0.94f);
            float crestLobeBoost = 0.42f * alphaMult;

            // 1. Soft 3-stop additive full-body energy mist (0.0 -> peak -> 0.0 outer dissolve)
            if (GUI.WhiteTexture != null)
            {
                DrawOrientedEllipticalFadingBand(
                    sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                    innerMajor, innerMinor, majorR, minorR,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll: 0f, invTile: 0f, layerDepth: 0.058f);

                DrawOrientedEllipticalFadingBand(
                    sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR, minorR, majorR + outerFeatherMajor, minorR + outerFeatherMinor,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll: 0f, invTile: 0f, layerDepth: 0.056f);
            }

            // 2. Scrolled 3-stop hex lattice following the full-body oriented contour
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float uvScroll = (float)(now * 0.085);
                DrawOrientedEllipticalFadingBand(
                    sb, hexTex, centerDraw, axisMajorDraw, axisMinorDraw,
                    innerMajor, innerMinor, majorR, minorR,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll, invTile: 1f / 96f, layerDepth: 0.054f);

                DrawOrientedEllipticalFadingBand(
                    sb, hexTex, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR, minorR, majorR + outerFeatherMajor * 0.85f, minorR + outerFeatherMinor * 0.85f,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll, invTile: 1f / 96f, layerDepth: 0.052f);
            }

            // 3. Delicate shimmer crest with ±42° localized impact glow lobe
            DrawOrientedEllipticalCrestLine(
                sb, centerDraw, axisMajorDraw, axisMinorDraw,
                majorR, minorR, bodySegments,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost, impactLobeHalfSpan,
                thickness: 1.6f);

            // 4. Conformal full-body frontal efficiency arc (Vanguard Phase Harness 0.70x, Abyssal Shield Diving Suit 0.75x)
            if (state.ShieldDef.FrontEfficiencyMultiplier < 0.999f)
            {
                float frontFacing = (character.AnimController != null && character.AnimController.Dir < 0f) ? 180f : 0f;
                float frontArcDeg = Math.Clamp(state.ShieldDef.FrontArcDegrees, 60f, 240f);
                const int frontSegs = 24;
                const float frontFeather = 0.18f;

                if (GUI.WhiteTexture != null)
                {
                    float frontBandAlpha = Math.Clamp((0.18f * breath + hitBoost * 0.24f) * alphaMult, 0.04f, 0.60f);
                    DrawOrientedEllipticalArcStrip(
                        sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                        Math.Max(14f, majorR - 5f), Math.Max(10f, minorR - 4f),
                        majorR + 2.5f, minorR + 2.5f,
                        frontFacing, frontArcDeg, frontSegs, frontFeather,
                        tint, innerAlpha: 0f, outerAlpha: frontBandAlpha,
                        uvScroll: 0f, invTile: 0f, layerDepth: 0.050f);

                    DrawOrientedEllipticalArcStrip(
                        sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                        majorR + 2.5f, minorR + 2.5f,
                        majorR + 8f, minorR + 7.5f,
                        frontFacing, frontArcDeg, frontSegs, frontFeather,
                        tint, innerAlpha: frontBandAlpha, outerAlpha: 0f,
                        uvScroll: 0f, invTile: 0f, layerDepth: 0.049f);
                }

                DrawOrientedEllipticalArcCrest(
                    sb, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR + 2.5f, minorR + 2.5f,
                    frontFacing, frontArcDeg, frontSegs, frontFeather,
                    Color.Lerp(tint, flashTint, 0.30f),
                    peakAlpha: Math.Clamp(crestBaseAlpha * 0.72f, 0.10f, 0.78f),
                    thickness: 1.8f);
            }

            // 5. Full-body phase-ready pulse (shields with active Phase Discharge capability, e.g. Vanguard Phase Harness)
            if (state.ShieldDef.PhaseDischargeRadiusPx > 0f && state.PhaseCharge >= 35f)
            {
                float readyPulse = 0.45f + 0.55f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
                float pulseOff = 4f + 4f * readyPulse;
                DrawOrientedEllipticalCrestLine(
                    sb, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR + pulseOff, minorR + pulseOff, 32,
                    new Color(255, 165, 255, 255), Color.White,
                    baseAlpha: 0.44f * readyPulse * alphaMult,
                    lobeBoost: 0f, impactAngleDeg: 0f, hitBoost: 0f,
                    impactHalfSpanDeg: impactLobeHalfSpan,
                    thickness: 1.8f);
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

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float rippleScale = (radius * 2f) / 128f;
                    sb.Draw(
                        atlasTex,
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
                            atlasTex,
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
                    DrawEllipseOutline(sb, posDraw, radius, radius, 28, r.Color * alpha, 2.5f);
                }

                // Per-frame decaying positional screen distortion pulse (GameScreen consumes & clears after DrawMap)
                if (r.Kind == RippleKind.BreakBurst && t < 0.80f)
                {
                    SubmitPositionalDistortion(cam, r.WorldPos, (1f - t / 0.80f) * 0.075f * r.Intensity, radius);
                }
                else if (r.Kind == RippleKind.Hit && t < 0.45f && r.Intensity >= 0.45f)
                {
                    SubmitPositionalDistortion(cam, r.WorldPos, (1f - t / 0.45f) * 0.035f * r.Intensity, radius * 0.85f);
                }

                // Directional spark streaks / shatter shards
                if (r.Kind == RippleKind.BreakBurst)
                {
                    // Multi-ring shatter burst
                    float innerBurstR = radius * 0.72f;
                    DrawEllipseOutline(sb, posDraw, innerBurstR, innerBurstR, 32, r.Color * (alpha * 0.7f), 3.0f);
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
                DrawEllipseOutline(sb, posDraw, outerR, outerR, 40, Color.Lerp(d.Color, Color.White, 0.5f) * alpha, 3.0f);

                if (t < 0.85f)
                {
                    SubmitPositionalDistortion(cam, d.WorldPos, (1f - t / 0.85f) * 0.085f * d.Intensity, outerR);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    sb.Draw(
                        atlasTex,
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

        // ---- Cybernetic Prosthetic Weapon Glow, Hardlight Slash Crescents & Arc Disruptor Lightning ----

        private static bool HasAnyDeployedProstheticWeapon()
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return false; }

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                if (right != null && !right.Removed &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: true) &&
                    (ProstheticWeaponManager.IsBladeWeapon(right) || ProstheticWeaponManager.IsArcEmitter(right)))
                {
                    return true;
                }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                if (left != null && !left.Removed && !ReferenceEquals(left, right) &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: false) &&
                    (ProstheticWeaponManager.IsBladeWeapon(left) || ProstheticWeaponManager.IsArcEmitter(left)))
                {
                    return true;
                }
            }

            return false;
        }

        private bool DrawDeployedProstheticWeapons(SpriteBatch sb, Camera cam, double now)
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return false; }

            bool hasDarkCore = false;
            Rectangle worldView = cam.WorldView;
            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                if (!IsBoundsNearWorldView(c.DrawPosition, 200f, 200f, worldView)) { continue; }

                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                if (right != null && !right.Removed && !right.IsHidden &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: true))
                {
                    hasDarkCore |= DrawDeployedProstheticWeaponInHand(sb, cam, c, right, isRightHand: true, now);
                }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                if (left != null && !left.Removed && !left.IsHidden && !ReferenceEquals(left, right) &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: false))
                {
                    hasDarkCore |= DrawDeployedProstheticWeaponInHand(sb, cam, c, left, isRightHand: false, now);
                }
            }

            return hasDarkCore;
        }

        private bool DrawDeployedProstheticWeaponInHand(
            SpriteBatch sb,
            Camera cam,
            Character character,
            Item item,
            bool isRightHand,
            double now)
        {
            if (ProstheticWeaponManager.IsBladeWeapon(item))
            {
                bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;
                if (hasPower)
                {
                    DrawDeployedEnergyBladeGlow(sb, cam, character, item, isRightHand, in profile, condRatio, isCollapsing: false, now);
                    return profile.IsDarkCore;
                }

                // Render brief 0.14s sputter-collapse tail if fuel just ran dry
                if (_bladeAnimStates.TryGetValue(item.ID, out var collapseState) &&
                    collapseState.IgnitionProgress > 0.01f &&
                    collapseState.LastProfile.IsPowered)
                {
                    DrawDeployedEnergyBladeGlow(sb, cam, character, item, isRightHand, in collapseState.LastProfile, 0f, isCollapsing: true, now);
                    return collapseState.LastProfile.IsDarkCore;
                }
                return false;
            }

            if (ProstheticWeaponManager.IsArcEmitter(item))
            {
                if (ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool hasPower, out var profile, out float condRatio) && hasPower)
                {
                    DrawDeployedArcEmitterGlow(sb, character, item, isRightHand, in profile, condRatio, now);
                    return profile.IsDarkCore;
                }
            }

            return false;
        }

        private static void ResolveHeldWeaponDrawBasis(
            Character character,
            Item item,
            bool isRightHand,
            out Vector2 anchorDraw,
            out Vector2 fwdDraw,
            out Vector2 perpDraw)
        {
            if (item.body != null && item.body.Enabled)
            {
                anchorDraw = WorldToDraw(item.body.DrawPosition);
                ShieldMath.ComputeStraightBarrierBasis(item.body.DrawRotation, item.body.Dir, out Vector2 worldFwd, out Vector2 worldEdge);
                fwdDraw = new Vector2(worldFwd.X, -worldFwd.Y);
                perpDraw = new Vector2(worldEdge.X, -worldEdge.Y);
                return;
            }

            Vector2 fallbackWorld = character.DrawPosition;
            if (character.AnimController is { SimplePhysicsEnabled: false } anim)
            {
                var hand = anim.GetLimb(isRightHand ? LimbType.RightHand : LimbType.LeftHand, excludeSevered: true);
                if (hand != null && !hand.Removed && !hand.IsSevered && hand.body != null &&
                    float.IsFinite(hand.DrawPosition.X) && float.IsFinite(hand.DrawPosition.Y))
                {
                    fallbackWorld = hand.DrawPosition;
                }
            }

            Vector2 dirWorld = character.CursorWorldPosition - fallbackWorld;
            if (!float.IsFinite(dirWorld.X) || !float.IsFinite(dirWorld.Y) || dirWorld.LengthSquared() < 4f)
            {
                dirWorld = new Vector2(character.AnimController != null && character.AnimController.Dir < 0f ? -1f : 1f, 0f);
            }
            else
            {
                dirWorld.Normalize();
            }

            anchorDraw = WorldToDraw(fallbackWorld);
            fwdDraw = new Vector2(dirWorld.X, -dirWorld.Y);
            perpDraw = new Vector2(-fwdDraw.Y, fwdDraw.X);
        }

        private static void ComputeEnergyBladeGeometry(
            Character character,
            Item item,
            bool isRightHand,
            out Vector2 fwdDraw,
            out Vector2 perpDraw,
            out Vector2 emitterPos,
            out Vector2 bladeStart,
            out Vector2 bladeShoulder,
            out Vector2 bladeUpperMid,
            out Vector2 bladeTip,
            out float halfThick)
        {
            ResolveHeldWeaponDrawBasis(character, item, isRightHand, out Vector2 anchorDraw, out fwdDraw, out perpDraw);

            float scale = float.IsFinite(item.Scale) ? Math.Max(0.1f, item.Scale) : 0.5f;
            float spriteW = item.Sprite != null && item.Sprite.size.X > 1f ? item.Sprite.size.X : 112f;
            float spriteH = item.Sprite != null && item.Sprite.size.Y > 1f ? item.Sprite.size.Y : 28f;
            float originX = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.X)) ? Math.Clamp(item.Sprite.Origin.X, 0f, spriteW) : spriteW * 0.5f;
            float originY = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.Y)) ? Math.Clamp(item.Sprite.Origin.Y, 0f, spriteH) : spriteH * 0.5f;

            float centerOffY = (originY - spriteH * 0.5f) * scale;
            Vector2 spineBase = anchorDraw + perpDraw * centerOffY;

            // Bare mechanical wrist hilt occupies x = 0..~37% of blade_weapon_extended;
            // plasma blade projects cleanly from collar (34%) to the 1:1 physics tip (+31..32 px).
            float emitterX = (spriteW * 0.34f - originX) * scale;
            float bladeStartX = (spriteW * 0.32f - originX) * scale;
            float bladeTipX = (spriteW * 1.07f - originX) * scale;
            float bladeLen = Math.Max(18f, bladeTipX - bladeStartX);
            halfThick = Math.Clamp(spriteH * scale * 0.30f, 3.0f, 6.8f);

            emitterPos = spineBase + fwdDraw * emitterX;
            bladeStart = spineBase + fwdDraw * bladeStartX;
            bladeShoulder = bladeStart + fwdDraw * (bladeLen * 0.22f);
            bladeUpperMid = bladeStart + fwdDraw * (bladeLen * 0.66f);
            bladeTip = bladeStart + fwdDraw * bladeLen;
        }

        private static void ComputeArcEmitterGeometry(
            Character character,
            Item item,
            bool isRightHand,
            double now,
            out Vector2 muzzlePos,
            out Vector2 prongTop,
            out Vector2 sparkMid,
            out Vector2 prongBot)
        {
            ResolveHeldWeaponDrawBasis(character, item, isRightHand, out Vector2 anchorDraw, out Vector2 fwdDraw, out Vector2 perpDraw);

            float scale = float.IsFinite(item.Scale) ? Math.Max(0.1f, item.Scale) : 0.5f;
            float spriteW = item.Sprite != null && item.Sprite.size.X > 1f ? item.Sprite.size.X : 120f;
            float spriteH = item.Sprite != null && item.Sprite.size.Y > 1f ? item.Sprite.size.Y : 36f;
            float originX = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.X)) ? Math.Clamp(item.Sprite.Origin.X, 0f, spriteW) : spriteW * 0.5f;
            float originY = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.Y)) ? Math.Clamp(item.Sprite.Origin.Y, 0f, spriteH) : spriteH * 0.5f;

            float centerOffY = (originY - spriteH * 0.5f) * scale;
            Vector2 spineBase = anchorDraw + perpDraw * centerOffY;

            float muzzleX = (spriteW * 0.94f - originX) * scale;
            float prongHalfSep = Math.Clamp(spriteH * scale * 0.28f, 3.2f, 7.5f);
            muzzlePos = spineBase + fwdDraw * muzzleX;
            prongTop = muzzlePos + perpDraw * prongHalfSep;
            prongBot = muzzlePos - perpDraw * prongHalfSep;

            uint crackleStep = (uint)(now * 22.0);
            float jitter = HashSignedUnit((uint)item.ID ^ (crackleStep * 2654435761u)) * 3.0f;
            sparkMid = muzzlePos + fwdDraw * (2.5f + MathF.Abs(jitter) * 0.6f) + perpDraw * (jitter * 0.5f);
        }

        private static float GetBladeProfileTaper(int vertIndex)
        {
            return vertIndex switch
            {
                0 => 0.56f,
                1 => 1.00f,
                2 => 0.96f,
                3 => 0.86f,
                4 => 0.72f,
                5 => 0.54f,
                6 => 0.32f,
                _ => 0.00f
            };
        }

        private void ResolveBladeAnimAndAgitation(
            Character character,
            Item item,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            bool isCollapsing,
            out BladeAnimState animState,
            out bool hasAnimState,
            out ProstheticWeaponManager.BladeAgitationState agitation,
            out float ignitionProgress)
        {
            hasAnimState = _bladeAnimStates.TryGetValue(item.ID, out animState);
            ignitionProgress = hasAnimState ? Math.Clamp(animState.IgnitionProgress, 0f, 1f) : 1f;

            var melee = item.GetComponent<MeleeWeapon>();
            bool isSwinging = (melee != null && (melee.Hitting || melee.hitPos > 0.05f)) ||
                              (hasAnimState && animState.TipSpeedPxPerSec > 220f);
            bool isAiming = ShieldControlDispatcher.IsCharacterAiming(character);
            agitation = ProstheticWeaponManager.ComputeBladeAgitation(
                in profile,
                isCollapsing ? 0f : conditionRatio,
                isAiming,
                isSwinging);
        }

        private static float ComputeBladeSputterScale(
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float ignitionProgress,
            bool isCollapsing,
            ushort itemId,
            double now)
        {
            float baseScale = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * (agitation.WaveSpeedHz * 2.1f) + itemId * 0.37f)));
            float sputter = isCollapsing ? Math.Max(0.85f, agitation.SputterFactor) : agitation.SputterFactor;
            if (sputter > 0.02f)
            {
                uint dropStep = (uint)(now * (18.0 + agitation.EffectiveInstability * 14.0));
                float r = 0.5f + 0.5f * HashSignedUnit(unchecked(((uint)itemId * 2246822519u) ^ (dropStep * 2654435761u)));
                if (r < sputter * 0.32f)
                {
                    baseScale *= MathHelper.Lerp(1f, 0.32f, sputter);
                }
            }
            return Math.Clamp(baseScale * Math.Clamp(ignitionProgress * 1.4f, 0.15f, 1f), 0.10f, 1.15f);
        }

        private static void ComputeAnimatedBladePolyline(
            Vector2 bladeStart,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            float bladeLen,
            float ignitionProgress,
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float smoothedInstability,
            ushort itemId,
            double now,
            Span<Vector2> spinePts,
            Span<float> widthMod,
            Span<float> waveBright)
        {
            float eff = Math.Max(agitation.EffectiveInstability, smoothedInstability);
            float extFrac = EaseOutCubic(Math.Clamp(ignitionProgress, 0f, 1f));
            float crackleHz = 14f + Math.Clamp(eff, 0f, 1.5f) * 12f;
            uint animStep = (uint)(now * crackleHz);
            uint stepSalt = unchecked(((uint)itemId * 747796405u) ^ (animStep * 2654435761u));

            // High-instability plasma blades visibly surge in tip length
            float tipSurge = eff > 0.35f
                ? HashSignedUnit(unchecked(stepSalt ^ 0x9E3779B9u)) * MathF.Min(4.8f, (eff - 0.35f) * 4.2f)
                : 0f;
            float curLen = Math.Max(4f, bladeLen * extFrac + tipSurge * extFrac);

            float waveSpeed = agitation.WaveSpeedHz;
            float jitterAmp = agitation.JitterAmpPx * extFrac;

            for (int k = 0; k < BladePolylineVertCount; k++)
            {
                float frac = (float)k / BladePolylineSegments;
                float env = MathF.Sin(frac * MathHelper.Pi);

                // Dual-harmonic plasma pulse rolling from emitter collar -> tip
                float wave1 = 0.5f + 0.5f * MathF.Sin(frac * 9.5f - (float)(now * waveSpeed * MathHelper.TwoPi * 0.55));
                float wave2 = 0.5f + 0.5f * MathF.Sin(frac * 17.0f - (float)(now * waveSpeed * MathHelper.TwoPi * 0.92) + itemId * 0.7f);
                float combinedWave = wave1 * 0.70f + wave2 * 0.30f;

                Vector2 pt = bladeStart + fwdDraw * (curLen * frac);
                if (k > 0 && k < BladePolylineSegments)
                {
                    float smoothSnake = MathF.Sin(frac * 8.5f - (float)(now * waveSpeed * 3.8)) * jitterAmp * 0.24f * env;
                    float kinkLat = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 2246822519u))) * jitterAmp * 0.62f * env;
                    float kinkLon = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 3266489917u) ^ 0x517CC1B7u)) * jitterAmp * 0.14f * env;
                    pt += perpDraw * (smoothSnake + kinkLat) + fwdDraw * kinkLon;
                }
                else if (k == BladePolylineSegments)
                {
                    float tipWobble = HashSignedUnit(unchecked(stepSalt ^ 0x517CC1B7u)) * jitterAmp * 0.26f;
                    pt += perpDraw * tipWobble;
                }

                spinePts[k] = pt;
                widthMod[k] = Math.Clamp(1.0f + (combinedWave - 0.35f) * (0.20f + MathF.Min(0.45f, eff * 0.32f)), 0.72f, 1.55f);
                waveBright[k] = combinedWave;
            }
        }

        private void DrawDeployedEnergyBladeGlow(
            SpriteBatch sb,
            Camera cam,
            Character character,
            Item item,
            bool isRightHand,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            bool isCollapsing,
            double now)
        {
            ComputeEnergyBladeGeometry(
                character, item, isRightHand,
                out Vector2 fwdDraw, out Vector2 perpDraw,
                out Vector2 emitterPos, out Vector2 bladeStart,
                out _, out _, out Vector2 bladeTip, out float halfThick);

            float bladeLen = Math.Max(18f, Vector2.Distance(bladeStart, bladeTip));
            ResolveBladeAnimAndAgitation(
                character, item, in profile, conditionRatio, isCollapsing,
                out BladeAnimState animState, out bool hasAnimState,
                out var agitation, out float ignitionProgress);

            if (ignitionProgress <= 0.01f) { return; }

            float smoothedEff = hasAnimState ? animState.AgitationSmoothed : agitation.EffectiveInstability;
            float eff = Math.Max(agitation.EffectiveInstability, smoothedEff);
            float powerScale = ComputeBladeSputterScale(in agitation, ignitionProgress, isCollapsing, item.ID, now);

            Span<Vector2> spinePts = stackalloc Vector2[BladePolylineVertCount];
            Span<float> widthMod = stackalloc float[BladePolylineVertCount];
            Span<float> waveBright = stackalloc float[BladePolylineVertCount];
            ComputeAnimatedBladePolyline(
                bladeStart, fwdDraw, perpDraw, bladeLen, ignitionProgress,
                in agitation, smoothedEff, item.ID, now,
                spinePts, widthMod, waveBright);

            Vector2 liveTip = spinePts[BladePolylineSegments];
            bool isVolatile = profile.Kind == ProstheticWeaponManager.FuelRodKind.VolatileFulgurium;

            // 1. Live swing motion ribbon trail (additive plasma fan + tip arc)
            if (hasAnimState && animState.TrailCount >= 1)
            {
                DrawBladeMotionTrail(sb, in animState, bladeStart, liveTip, in profile, powerScale);
            }

            if (profile.IsDarkCore)
            {
                // Thorium dark-core additive pass: smoky charcoal-silver animated outer halo,
                // jagged silver-white beveled cutting edges, forked edge tendrils, and pale silver glints.
                // (Opaque obsidian-black 7-segment core + dark swing ribbon draw immediately afterward in DrawDarkCoreOverlays.)
                Color smokyHaloCol = Color.Lerp(profile.EdgeColor, new Color(148, 164, 182, 255), 0.35f);
                Color rimCol = profile.EdgeColor;
                Color glintCol = Color.Lerp(profile.EdgeColor, Color.White, 0.58f);

                for (int k = 0; k < BladePolylineSegments; k++)
                {
                    float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                    float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                    float bWave = (waveBright[k] + waveBright[k + 1]) * 0.5f;
                    float segHalf = Math.Max(0.8f, halfThick * taperMid * wScale);

                    // Smoky silver-gray outer aura
                    Color haloCol = WithAdditiveAlpha(smokyHaloCol, (0.34f + 0.14f * bWave) * powerScale);
                    ShapeExtensions.DrawLine(sb, spinePts[k], spinePts[k + 1], haloCol, segHalf * 2.45f);

                    // Crisp animated silver-white beveled cutting edges framing the dark core
                    float off0 = halfThick * GetBladeProfileTaper(k) * widthMod[k] * 1.02f;
                    float off1 = halfThick * GetBladeProfileTaper(k + 1) * widthMod[k + 1] * 1.02f;
                    Vector2 up0 = spinePts[k] + perpDraw * off0;
                    Vector2 up1 = spinePts[k + 1] + perpDraw * off1;
                    Vector2 lo0 = spinePts[k] - perpDraw * off0;
                    Vector2 lo1 = spinePts[k + 1] - perpDraw * off1;

                    float edgeThick = MathHelper.Lerp(1.90f, 1.15f, (float)k / BladePolylineSegments);
                    Color edgeOuter = WithAdditiveAlpha(rimCol, (0.86f + 0.12f * bWave) * powerScale);
                    Color edgeInner = WithAdditiveAlpha(glintCol, (0.60f + 0.24f * bWave) * powerScale);
                    ShapeExtensions.DrawLine(sb, up0, up1, edgeOuter, edgeThick);
                    ShapeExtensions.DrawLine(sb, lo0, lo1, edgeOuter, edgeThick);
                    ShapeExtensions.DrawLine(sb, up0, up1, edgeInner, edgeThick * 0.50f);
                    ShapeExtensions.DrawLine(sb, lo0, lo1, edgeInner, edgeThick * 0.50f);
                }

                // Forked silver edge lightning tendrils
                if (agitation.TendrilChance > 0.05f && ignitionProgress > 0.45f)
                {
                    DrawBladeEdgeTendrils(sb, spinePts, widthMod, fwdDraw, perpDraw, halfThick, rimCol, glintCol, in agitation, eff, powerScale, item.ID, now);
                }

                // Wrist collar vents (if swinging/agitated enough to exceed threshold)
                if (agitation.CollarVentIntensity > 0.05f)
                {
                    DrawBladeCollarVents(sb, emitterPos, fwdDraw, perpDraw, rimCol, glintCol, agitation.CollarVentIntensity, powerScale, item.ID, now);
                }

                // Emitter core, tip glint & ignition flash bloom
                DrawBladeEndFlares(sb, emitterPos, liveTip, rimCol, glintCol, ignitionProgress, isCollapsing, isVolatile, eff, powerScale, waveBright[BladePolylineSegments], item.ID, now);
                return;
            }

            Color outerCol = profile.PrimaryColor;
            Color edgeTint = profile.EdgeColor;
            Color coreCol = profile.CoreColor;

            // 2. Multi-segment animated plasma body, beveled edges, and rolling hot spine
            for (int k = 0; k < BladePolylineSegments; k++)
            {
                float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                float bWave = (waveBright[k] + waveBright[k + 1]) * 0.5f;
                float segHalf = Math.Max(0.8f, halfThick * taperMid * wScale);

                // Soft outer plasma halo
                Color haloCol = WithAdditiveAlpha(outerCol, ((isVolatile ? 0.34f : 0.28f) + 0.12f * bWave) * powerScale);
                ShapeExtensions.DrawLine(sb, spinePts[k], spinePts[k + 1], haloCol, segHalf * 2.25f);

                // Vibrant turbulent plasma body
                Color bodyTint = Color.Lerp(outerCol, edgeTint, 0.38f + 0.35f * bWave);
                Color bodyCol = WithAdditiveAlpha(bodyTint, (0.56f + 0.20f * bWave) * powerScale);
                ShapeExtensions.DrawLine(sb, spinePts[k], spinePts[k + 1], bodyCol, segHalf * 1.12f);

                // Jagged beveled cutting-edge contours
                float off0 = halfThick * GetBladeProfileTaper(k) * widthMod[k] * 0.90f;
                float off1 = halfThick * GetBladeProfileTaper(k + 1) * widthMod[k + 1] * 0.90f;
                Vector2 up0 = spinePts[k] + perpDraw * off0;
                Vector2 up1 = spinePts[k + 1] + perpDraw * off1;
                Vector2 lo0 = spinePts[k] - perpDraw * off0;
                Vector2 lo1 = spinePts[k + 1] - perpDraw * off1;
                Color edgeCol = WithAdditiveAlpha(edgeTint, (0.50f + 0.26f * bWave) * powerScale);
                float bevelThick = MathHelper.Lerp(1.30f, 0.85f, (float)k / BladePolylineSegments);
                ShapeExtensions.DrawLine(sb, up0, up1, edgeCol, bevelThick);
                ShapeExtensions.DrawLine(sb, lo0, lo1, edgeCol, bevelThick);

                // Rolling incandescent central spine
                Color spineCol = WithAdditiveAlpha(coreCol, (0.82f + 0.16f * bWave) * powerScale);
                float spineThick = Math.Max(0.85f, segHalf * (0.42f + 0.18f * bWave));
                ShapeExtensions.DrawLine(sb, spinePts[k], spinePts[k + 1], spineCol, spineThick);
            }

            // 3. Branching edge lightning tendrils (Fulgurium / Volatile / swinging / dying fuel)
            if (agitation.TendrilChance > 0.05f && ignitionProgress > 0.45f)
            {
                DrawBladeEdgeTendrils(sb, spinePts, widthMod, fwdDraw, perpDraw, halfThick, outerCol, coreCol, in agitation, eff, powerScale, item.ID, now);
            }

            // 4. Twin rearward wrist-collar thermal vent plumes (Fulgurium / Volatile / high agitation)
            if (agitation.CollarVentIntensity > 0.05f)
            {
                DrawBladeCollarVents(sb, emitterPos, fwdDraw, perpDraw, outerCol, coreCol, agitation.CollarVentIntensity, powerScale, item.ID, now);
            }

            // 5. Emitter core flare, razor tip glint & ignition flash bloom
            DrawBladeEndFlares(sb, emitterPos, liveTip, outerCol, coreCol, ignitionProgress, isCollapsing, isVolatile, eff, powerScale, waveBright[BladePolylineSegments], item.ID, now);

            // 6. Subtle emitter collar heat-distortion shimmer on overcharged Volatile Fulgurium swings/aim
            if (isVolatile && eff >= 1.10f && ignitionProgress > 0.65f)
            {
                Vector2 emitterWorld = new Vector2(emitterPos.X, -emitterPos.Y);
                float shimmerPulse = 0.6f + 0.4f * MathF.Sin((float)(now * 26.0 + item.ID));
                SubmitPositionalDistortion(cam, emitterWorld, 0.014f * shimmerPulse * Math.Min(1.4f, eff), 44f);
            }
        }

        private void DrawBladeEndFlares(
            SpriteBatch sb,
            Vector2 emitterPos,
            Vector2 liveTip,
            Color outerCol,
            Color coreCol,
            float ignitionProgress,
            bool isCollapsing,
            bool isVolatile,
            float eff,
            float powerScale,
            float tipWaveBright,
            ushort itemId,
            double now)
        {
            if (_uiAtlasTexture is not { IsDisposed: false } atlasTex) { return; }

            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * (7.5 + eff * 6.0) + itemId * 0.37));
            float emitterScale = (0.16f + 0.03f * pulse + eff * 0.035f) * (isVolatile ? 1.15f : 1.0f);
            Color emitterGlow = WithAdditiveAlpha(Color.Lerp(outerCol, Color.White, 0.40f), Math.Clamp(0.84f * powerScale, 0f, 1f));
            sb.Draw(atlasTex, emitterPos, RectGlowFlare, emitterGlow, (float)(now * 1.4), AtlasFxOrigin, emitterScale, SpriteEffects.None, 0.041f);

            float tipScale = (0.095f + 0.025f * tipWaveBright + eff * 0.025f) * (isVolatile ? 1.18f : 1.0f);
            Color tipGlow = WithAdditiveAlpha(coreCol, Math.Clamp((0.68f + 0.24f * tipWaveBright) * powerScale, 0f, 1f));
            sb.Draw(atlasTex, liveTip, RectGlowFlare, tipGlow, -(float)(now * 1.8), AtlasFxOrigin, tipScale, SpriteEffects.None, 0.040f);

            // Ignition flash bloom & small expanding ring while extending (0.02..0.94)
            if (!isCollapsing && ignitionProgress > 0.02f && ignitionProgress < 0.94f)
            {
                float flashAlpha = (1f - ignitionProgress) * 0.92f;
                float flashScale = 0.26f + (1f - ignitionProgress) * 0.22f;
                sb.Draw(atlasTex, liveTip, RectGlowFlare, WithAdditiveAlpha(coreCol, flashAlpha), ignitionProgress * 2.4f, AtlasFxOrigin, flashScale, SpriteEffects.None, 0.038f);

                float ringRadius = MathHelper.Lerp(8f, 34f, ignitionProgress);
                sb.Draw(atlasTex, emitterPos, RectHitRipple, WithAdditiveAlpha(outerCol, flashAlpha * 0.72f), ignitionProgress * 1.8f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, 0.039f);
            }
        }

        private static void DrawBladeEdgeTendrils(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<float> widthMod,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            float halfThick,
            Color outerCol,
            Color coreCol,
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float eff,
            float powerScale,
            ushort itemId,
            double now)
        {
            int maxTendrils = eff >= 0.90f ? 3 : (eff >= 0.52f ? 2 : 1);
            uint tendrilStep = (uint)(now * (18.0 + eff * 14.0));
            Span<Vector2> pts = stackalloc Vector2[4];

            for (int tIdx = 0; tIdx < maxTendrils; tIdx++)
            {
                uint seed = unchecked(((uint)itemId * 747796405u) ^ (tendrilStep * 2654435761u) ^ ((uint)(tIdx + 1) * 2246822519u));
                float gate = 0.5f + 0.5f * HashSignedUnit(seed);
                if (gate > agitation.TendrilChance) { continue; }

                int segA = 1 + (int)((seed >> 8) % (BladePolylineSegments - 2));
                int segB = Math.Min(BladePolylineSegments, segA + 1 + (int)((seed >> 12) & 1u));
                float side = ((seed & 1u) == 0u) ? 1f : -1f;
                float reach = (4.5f + eff * 7.5f) * (0.65f + 0.35f * (0.5f + 0.5f * HashSignedUnit(unchecked(seed ^ 0x517CC1B7u))));

                float offA = halfThick * GetBladeProfileTaper(segA) * widthMod[segA] * 0.92f;
                float offB = halfThick * GetBladeProfileTaper(segB) * widthMod[segB] * 0.92f;
                Vector2 p0 = spinePts[segA] + perpDraw * (side * offA);
                Vector2 p3 = ((seed & 2u) == 0u)
                    ? (spinePts[segB] + perpDraw * (side * offB))
                    : (Vector2.Lerp(spinePts[segA], spinePts[segB], 0.85f) + perpDraw * (side * (offA + reach * 1.15f)) + fwdDraw * 4f);

                float j1 = HashSignedUnit(unchecked(seed ^ 0xA511E9B3u));
                float j2 = HashSignedUnit(unchecked(seed ^ 0x63D83595u));
                pts[0] = p0;
                pts[1] = Vector2.Lerp(p0, p3, 0.35f) + perpDraw * (side * (reach * (0.65f + 0.35f * MathF.Abs(j1)))) + fwdDraw * (j2 * 3.5f);
                pts[2] = Vector2.Lerp(p0, p3, 0.70f) + perpDraw * (side * (reach * (0.50f + 0.45f * MathF.Abs(j2)))) - fwdDraw * (j1 * 3.0f);
                pts[3] = p3;

                Color oCol = WithAdditiveAlpha(outerCol, 0.72f * powerScale);
                Color cCol = WithAdditiveAlpha(coreCol, 0.92f * powerScale);
                for (int k = 0; k < 3; k++)
                {
                    ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], oCol, 1.75f);
                    ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], cCol, 0.78f);
                }
            }
        }

        private static void DrawBladeCollarVents(
            SpriteBatch sb,
            Vector2 emitterPos,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            Color outerCol,
            Color coreCol,
            float ventIntensity,
            float powerScale,
            ushort itemId,
            double now)
        {
            // Twin angled rearward plasma exhaust plumes (±38° from -fwdDraw) at the emitter collar
            const float cos38 = 0.78801f;
            const float sin38 = 0.61566f;
            uint ventStep = (uint)(now * 28.0);

            for (int side = -1; side <= 1; side += 2)
            {
                uint seed = unchecked(((uint)itemId * 2246822519u) ^ (ventStep * 2654435761u) ^ (side > 0 ? 0x13579BDFu : 0x2468ACE0u));
                float flicker = 0.68f + 0.32f * (0.5f + 0.5f * HashSignedUnit(seed));
                float jetLen = (6.5f + 13.5f * ventIntensity) * flicker;

                Vector2 ventDir = -fwdDraw * cos38 + perpDraw * (side * sin38);
                Vector2 root = emitterPos + perpDraw * (side * 2.2f);
                Vector2 mid = root + ventDir * (jetLen * 0.55f);
                Vector2 tip = root + ventDir * jetLen;

                Color halo = WithAdditiveAlpha(outerCol, 0.48f * ventIntensity * powerScale);
                Color core = WithAdditiveAlpha(coreCol, 0.86f * ventIntensity * powerScale);
                ShapeExtensions.DrawLine(sb, root, mid, halo, 3.8f * (0.7f + 0.3f * ventIntensity));
                ShapeExtensions.DrawLine(sb, mid, tip, halo, 1.8f);
                ShapeExtensions.DrawLine(sb, root, mid, core, 1.55f);
                ShapeExtensions.DrawLine(sb, mid, tip, core, 0.75f);
            }
        }

        private void DrawBladeMotionTrail(
            SpriteBatch sb,
            in BladeAnimState animState,
            Vector2 liveHiltDraw,
            Vector2 liveTipDraw,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float powerScale)
        {
            if (GUI.WhiteTexture == null) { return; }

            Span<Vector2> hilts = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<Vector2> tips = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<float> ages = stackalloc float[BladeTrailSampleCount + 1];
            int count = 0;

            hilts[0] = liveHiltDraw;
            tips[0] = liveTipDraw;
            ages[0] = 0f;
            count = 1;

            for (int k = 0; k < animState.TrailCount; k++)
            {
                BladeTrailSample s = animState.Trail[k];
                Vector2 hDraw = WorldToDraw(s.HiltWorld);
                Vector2 tDraw = WorldToDraw(s.TipWorld);
                if (Vector2.DistanceSquared(tDraw, tips[count - 1]) < 2.25f) { continue; }
                hilts[count] = hDraw;
                tips[count] = tDraw;
                ages[count] = s.Age;
                count++;
            }

            if (count < 2) { return; }

            Color ribbonCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
            Color tipEdgeCol = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.55f) : profile.EdgeColor;

            int quadCount = Math.Min(count - 1, MaxMeshQuads);
            for (int k = 0; k < quadCount; k++)
            {
                float t0 = Math.Clamp(ages[k] / BladeTrailMaxAgeSec, 0f, 1f);
                float t1 = Math.Clamp(ages[k + 1] / BladeTrailMaxAgeSec, 0f, 1f);
                float fade0 = (1f - t0) * (1f - t0) * powerScale;
                float fade1 = (1f - t1) * (1f - t1) * powerScale;

                Color cTip0 = WithAdditiveAlpha(ribbonCol, (profile.IsDarkCore ? 0.52f : 0.44f) * fade0);
                Color cTip1 = WithAdditiveAlpha(ribbonCol, (profile.IsDarkCore ? 0.52f : 0.44f) * fade1);
                Color cHilt0 = WithAdditiveAlpha(ribbonCol, 0.10f * fade0);
                Color cHilt1 = WithAdditiveAlpha(ribbonCol, 0.10f * fade1);

                int q = k * 4;
                _meshVerts[q + 0] = MakeVert(tips[k], cTip0, 0.5f, 0.5f);
                _meshVerts[q + 1] = MakeVert(tips[k + 1], cTip1, 0.5f, 0.5f);
                _meshVerts[q + 2] = MakeVert(hilts[k], cHilt0, 0.5f, 0.5f);
                _meshVerts[q + 3] = MakeVert(hilts[k + 1], cHilt1, 0.5f, 0.5f);

                // Crisp luminous leading edge sweep along the blade tip trajectory
                ShapeExtensions.DrawLine(sb, tips[k], tips[k + 1], WithAdditiveAlpha(tipEdgeCol, 0.78f * fade0), MathHelper.Lerp(2.3f, 0.7f, t0));
            }

            sb.Draw(GUI.WhiteTexture, _meshVerts, 0.044f, quadCount);
        }

        private void DrawBladeDarkCoreTrail(
            SpriteBatch sb,
            in BladeAnimState animState,
            Vector2 liveHiltDraw,
            Vector2 liveTipDraw,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float powerScale)
        {
            if (GUI.WhiteTexture == null) { return; }

            Span<Vector2> hilts = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<Vector2> tips = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<float> ages = stackalloc float[BladeTrailSampleCount + 1];
            int count = 0;

            hilts[0] = Vector2.Lerp(liveHiltDraw, liveTipDraw, 0.12f);
            tips[0] = Vector2.Lerp(liveHiltDraw, liveTipDraw, 0.94f);
            ages[0] = 0f;
            count = 1;

            for (int k = 0; k < animState.TrailCount; k++)
            {
                BladeTrailSample s = animState.Trail[k];
                Vector2 hDraw = WorldToDraw(s.HiltWorld);
                Vector2 tDraw = WorldToDraw(s.TipWorld);
                Vector2 insetH = Vector2.Lerp(hDraw, tDraw, 0.12f);
                Vector2 insetT = Vector2.Lerp(hDraw, tDraw, 0.94f);
                if (Vector2.DistanceSquared(insetT, tips[count - 1]) < 2.25f) { continue; }
                hilts[count] = insetH;
                tips[count] = insetT;
                ages[count] = s.Age;
                count++;
            }

            if (count < 2) { return; }

            int quadCount = Math.Min(count - 1, MaxMeshQuads);
            for (int k = 0; k < quadCount; k++)
            {
                float t0 = Math.Clamp(ages[k] / BladeTrailMaxAgeSec, 0f, 1f);
                float t1 = Math.Clamp(ages[k + 1] / BladeTrailMaxAgeSec, 0f, 1f);
                float fade0 = (1f - t0) * (1f - t0) * powerScale;
                float fade1 = (1f - t1) * (1f - t1) * powerScale;

                Vector2 v0 = tips[k];
                Vector2 v1 = tips[k + 1];
                Vector2 v2 = hilts[k];
                Vector2 v3 = hilts[k + 1];

                Color c0 = WithAdditiveAlpha(profile.CoreColor, 0.84f * fade0);
                Color c1 = WithAdditiveAlpha(profile.CoreColor, 0.84f * fade1);
                Color c2 = WithAdditiveAlpha(profile.PrimaryColor, 0.34f * fade0);
                Color c3 = WithAdditiveAlpha(profile.PrimaryColor, 0.34f * fade1);

                // Enforce CW 2D winding so restored NonPremultiplied batch (CullCounterClockwise)
                // never backface-culls either clockwise or counter-clockwise dark-core swings.
                float cross = (v1.X - v0.X) * (v2.Y - v0.Y) - (v1.Y - v0.Y) * (v2.X - v0.X);
                if (cross < 0f)
                {
                    (v0, v1) = (v1, v0);
                    (v2, v3) = (v3, v2);
                    (c0, c1) = (c1, c0);
                    (c2, c3) = (c3, c2);
                }

                int q = k * 4;
                _meshVerts[q + 0] = MakeVert(v0, c0, 0.5f, 0.5f);
                _meshVerts[q + 1] = MakeVert(v1, c1, 0.5f, 0.5f);
                _meshVerts[q + 2] = MakeVert(v2, c2, 0.5f, 0.5f);
                _meshVerts[q + 3] = MakeVert(v3, c3, 0.5f, 0.5f);
            }

            sb.Draw(GUI.WhiteTexture, _meshVerts, 0.043f, quadCount);
        }

        private bool DrawBladeEmbers(SpriteBatch sb, Camera cam)
        {
            if (_bladeEmbers.Count == 0) { return false; }

            bool hasDarkCore = false;
            Rectangle worldView = cam.WorldView;
            Texture2D? atlasTex = _uiAtlasTexture is { IsDisposed: false } t ? t : null;

            for (int i = 0; i < _bladeEmbers.Count; i++)
            {
                var e = _bladeEmbers[i];
                if (e.IsDarkCore) { hasDarkCore = true; }
                if (!IsBoundsNearWorldView(e.WorldPos, 32f, 32f, worldView)) { continue; }

                float norm = Math.Clamp(e.Age / Math.Max(0.01f, e.Duration), 0f, 1f);
                float alpha = (1f - norm) * (1f - norm * 0.45f);
                if (alpha <= 0.01f) { continue; }

                Vector2 posDraw = WorldToDraw(e.WorldPos);
                if (e.IsStreak)
                {
                    Vector2 velDraw = new Vector2(e.VelocityWorld.X, -e.VelocityWorld.Y);
                    float speed = velDraw.Length();
                    Vector2 dir = speed > 1e-3f ? (velDraw / speed) : Vector2.UnitY;
                    float streakLen = Math.Clamp(speed * 0.045f, 3.5f, 14f) * (1f - norm * 0.4f);
                    Vector2 tail = posDraw - dir * streakLen;
                    ShapeExtensions.DrawLine(sb, tail, posDraw, WithAdditiveAlpha(e.Color, alpha * 0.85f), e.Size * 0.72f);
                    ShapeExtensions.DrawLine(sb, Vector2.Lerp(tail, posDraw, 0.45f), posDraw, WithAdditiveAlpha(e.CoreColor, alpha * 0.96f), Math.Max(0.75f, e.Size * 0.36f));
                }
                else if (atlasTex != null)
                {
                    float flareScale = (e.Size * (1f - norm * 0.35f)) / 42f;
                    sb.Draw(atlasTex, posDraw, RectGlowFlare, WithAdditiveAlpha(e.Color, alpha * 0.90f), norm * 1.5f, AtlasFxOrigin, flareScale, SpriteEffects.None, 0.036f);
                    sb.Draw(atlasTex, posDraw, RectGlowFlare, WithAdditiveAlpha(e.CoreColor, alpha * 0.85f), 0f, AtlasFxOrigin, flareScale * 0.52f, SpriteEffects.None, 0.035f);
                }
                else
                {
                    float r = e.Size * (1f - norm * 0.35f);
                    ShapeExtensions.DrawLine(sb, posDraw - new Vector2(r, 0f), posDraw + new Vector2(r, 0f), WithAdditiveAlpha(e.CoreColor, alpha), r);
                }
            }

            return hasDarkCore;
        }

        private void DrawBladeDarkCoreEmbers(SpriteBatch sb, Rectangle worldView)
        {
            if (_bladeEmbers.Count == 0) { return; }

            Color obsidianCol = new Color(11, 14, 18, 255);
            for (int i = 0; i < _bladeEmbers.Count; i++)
            {
                var e = _bladeEmbers[i];
                if (!e.IsDarkCore) { continue; }
                if (!IsBoundsNearWorldView(e.WorldPos, 32f, 32f, worldView)) { continue; }

                float norm = Math.Clamp(e.Age / Math.Max(0.01f, e.Duration), 0f, 1f);
                float alpha = (1f - norm) * 0.92f;
                if (alpha <= 0.02f) { continue; }

                Vector2 posDraw = WorldToDraw(e.WorldPos);
                float r = Math.Max(0.9f, e.Size * 0.42f * (1f - norm * 0.35f));
                ShapeExtensions.DrawLine(sb, posDraw - new Vector2(r, 0f), posDraw + new Vector2(r, 0f), WithAdditiveAlpha(obsidianCol, alpha), r * 2.0f);
            }
        }

        private void DrawDeployedArcEmitterGlow(
            SpriteBatch sb,
            Character character,
            Item item,
            bool isRightHand,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            double now)
        {
            ComputeArcEmitterGeometry(character, item, isRightHand, now, out Vector2 muzzlePos, out Vector2 prongTop, out Vector2 sparkMid, out Vector2 prongBot);

            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * 9.0 + item.ID * 0.53));
            float powerScale = conditionRatio < 0.15f
                ? (0.45f + 0.55f * (0.5f + 0.5f * MathF.Sin((float)(now * 26.0))))
                : (0.80f + 0.20f * pulse);

            Color outerCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
            Color coreCol = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.65f) : profile.CoreColor;

            // Crackling spark bridging the twin emitter prongs
            float outerAlpha = profile.IsDarkCore ? 0.88f : 0.62f;
            ShapeExtensions.DrawLine(sb, prongTop, sparkMid, WithAdditiveAlpha(outerCol, outerAlpha * powerScale), profile.IsDarkCore ? 2.2f : 1.7f);
            ShapeExtensions.DrawLine(sb, sparkMid, prongBot, WithAdditiveAlpha(outerCol, outerAlpha * powerScale), profile.IsDarkCore ? 2.2f : 1.7f);
            ShapeExtensions.DrawLine(sb, prongTop, sparkMid, WithAdditiveAlpha(coreCol, 0.86f * powerScale), 0.85f);
            ShapeExtensions.DrawLine(sb, sparkMid, prongBot, WithAdditiveAlpha(coreCol, 0.86f * powerScale), 0.85f);

            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float glowScale = (0.14f + 0.03f * pulse) * (profile.IsFulgurium ? 1.14f : 1.0f);
                sb.Draw(atlasTex, muzzlePos, RectGlowFlare, WithAdditiveAlpha(outerCol, (profile.IsDarkCore ? 0.78f : 0.70f) * powerScale), 0f, AtlasFxOrigin, glowScale, SpriteEffects.None, 0.041f);
            }
        }

        private bool DrawCyberWeaponVfx(SpriteBatch sb, Camera cam)
        {
            if (_bladeSlashes.Count == 0 && _cyberArcBolts.Count == 0) { return false; }

            bool hasDarkCore = false;
            Rectangle worldView = cam.WorldView;
            for (int i = 0; i < _bladeSlashes.Count; i++)
            {
                var slash = _bladeSlashes[i];
                if (slash.IsDarkCore) { hasDarkCore = true; }
                DrawBladeSlashCrescent(sb, cam, in slash, worldView);
            }

            for (int i = 0; i < _cyberArcBolts.Count; i++)
            {
                var bolt = _cyberArcBolts[i];
                if (bolt.IsDarkCore) { hasDarkCore = true; }
                DrawCyberArcBolt(sb, cam, in bolt, worldView);
            }

            return hasDarkCore;
        }

        private void DrawDarkCoreOverlays(SpriteBatch sb, Camera cam, double now)
        {
            Rectangle worldView = cam.WorldView;

            // 1. Deployed Thorium dark-core blades & arc emitters
            var chars = Character.CharacterList;
            if (chars != null)
            {
                for (int i = 0; i < chars.Count; i++)
                {
                    Character? c = chars[i];
                    if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                    var inv = c.Inventory;
                    if (inv == null) { continue; }
                    if (!IsBoundsNearWorldView(c.DrawPosition, 200f, 200f, worldView)) { continue; }

                    Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                    if (right != null && !right.Removed && !right.IsHidden &&
                        !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: true))
                    {
                        DrawDeployedDarkCoreWeaponInHand(sb, c, right, isRightHand: true, now);
                    }

                    Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                    if (left != null && !left.Removed && !left.IsHidden && !ReferenceEquals(left, right) &&
                        !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: false))
                    {
                        DrawDeployedDarkCoreWeaponInHand(sb, c, left, isRightHand: false, now);
                    }
                }
            }

            // 2. Thorium obsidian-black slash crescents
            for (int i = 0; i < _bladeSlashes.Count; i++)
            {
                var slash = _bladeSlashes[i];
                if (slash.IsDarkCore)
                {
                    DrawBladeSlashDarkCore(sb, in slash, worldView);
                }
            }

            // 3. Thorium obsidian-black arc disruptor lightning bolt cores
            for (int i = 0; i < _cyberArcBolts.Count; i++)
            {
                var bolt = _cyberArcBolts[i];
                if (bolt.IsDarkCore)
                {
                    DrawCyberArcBoltDarkCore(sb, in bolt, worldView);
                }
            }

            // 4. Thorium obsidian-black ember flecks inside additive silver sparks
            DrawBladeDarkCoreEmbers(sb, worldView);
        }

        private void DrawDeployedDarkCoreWeaponInHand(
            SpriteBatch sb,
            Character character,
            Item item,
            bool isRightHand,
            double now)
        {
            if (ProstheticWeaponManager.IsBladeWeapon(item))
            {
                bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;
                bool isCollapsing = false;
                if (!hasPower)
                {
                    if (_bladeAnimStates.TryGetValue(item.ID, out var collapseState) &&
                        collapseState.IgnitionProgress > 0.01f &&
                        collapseState.LastProfile.IsPowered &&
                        collapseState.LastProfile.IsDarkCore)
                    {
                        profile = collapseState.LastProfile;
                        condRatio = 0f;
                        isCollapsing = true;
                    }
                    else
                    {
                        return;
                    }
                }
                else if (!profile.IsDarkCore)
                {
                    return;
                }

                ComputeEnergyBladeGeometry(
                    character, item, isRightHand,
                    out Vector2 fwdDraw, out Vector2 perpDraw,
                    out _, out Vector2 bladeStart,
                    out _, out _, out Vector2 bladeTip, out float halfThick);

                float bladeLen = Math.Max(18f, Vector2.Distance(bladeStart, bladeTip));
                ResolveBladeAnimAndAgitation(
                    character, item, in profile, condRatio, isCollapsing,
                    out BladeAnimState animState, out bool hasAnimState,
                    out var agitation, out float ignitionProgress);

                if (ignitionProgress <= 0.01f) { return; }

                float smoothedEff = hasAnimState ? animState.AgitationSmoothed : agitation.EffectiveInstability;
                float powerScale = ComputeBladeSputterScale(in agitation, ignitionProgress, isCollapsing, item.ID, now);

                Span<Vector2> spinePts = stackalloc Vector2[BladePolylineVertCount];
                Span<float> widthMod = stackalloc float[BladePolylineVertCount];
                Span<float> waveBright = stackalloc float[BladePolylineVertCount];
                ComputeAnimatedBladePolyline(
                    bladeStart, fwdDraw, perpDraw, bladeLen, ignitionProgress,
                    in agitation, smoothedEff, item.ID, now,
                    spinePts, widthMod, waveBright);

                // 1. Winding-safe NonPremultiplied obsidian-black swing motion ribbon
                if (hasAnimState && animState.TrailCount >= 1)
                {
                    DrawBladeDarkCoreTrail(sb, in animState, bladeStart, spinePts[BladePolylineSegments], in profile, powerScale);
                }

                // 2. Animated 7-segment obsidian-black core synced vertex-for-vertex with additive silver edges
                Color charcoalBase = profile.PrimaryColor;
                Color obsidianBase = profile.CoreColor;
                for (int k = 0; k < BladePolylineSegments; k++)
                {
                    float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                    float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                    float segHalf = Math.Max(0.6f, halfThick * taperMid * wScale);

                    Vector2 p0 = k == 0 ? Vector2.Lerp(spinePts[0], spinePts[1], 0.14f) : spinePts[k];
                    Vector2 p1 = k == BladePolylineSegments - 1 ? Vector2.Lerp(spinePts[k], spinePts[k + 1], 0.86f) : spinePts[k + 1];

                    ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(charcoalBase, 0.90f * powerScale), segHalf * 1.24f);
                    ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(obsidianBase, 0.97f * powerScale), segHalf * 0.82f);
                }
                return;
            }

            if (ProstheticWeaponManager.IsArcEmitter(item))
            {
                if (ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool hasPower, out var profile, out float condRatio) &&
                    hasPower && profile.IsDarkCore)
                {
                    ComputeArcEmitterGeometry(character, item, isRightHand, now, out Vector2 muzzlePos, out Vector2 prongTop, out Vector2 sparkMid, out Vector2 prongBot);

                    float powerScale = condRatio < 0.15f
                        ? (0.45f + 0.55f * (0.5f + 0.5f * MathF.Sin((float)(now * 26.0))))
                        : 1.0f;

                    Color obsidianCol = WithAdditiveAlpha(profile.CoreColor, 0.94f * powerScale);
                    ShapeExtensions.DrawLine(sb, prongTop, sparkMid, obsidianCol, 1.25f);
                    ShapeExtensions.DrawLine(sb, sparkMid, prongBot, obsidianCol, 1.25f);
                    ShapeExtensions.DrawLine(sb, muzzlePos - new Vector2(1.5f, 0f), muzzlePos + new Vector2(1.5f, 0f), WithAdditiveAlpha(profile.PrimaryColor, 0.88f * powerScale), 3.0f);
                }
            }
        }

        private void DrawBladeSlashCrescent(SpriteBatch sb, Camera cam, in ActiveBladeSlash slash, Rectangle worldView)
        {
            Vector2 boundsCenter = (slash.StartWorld + slash.EndWorld) * 0.5f;
            float boundsHalf = Vector2.Distance(slash.StartWorld, slash.EndWorld) * 0.5f + 128f;
            if (!IsBoundsNearWorldView(boundsCenter, boundsHalf, boundsHalf, worldView)) { return; }

            float t = Math.Clamp(slash.Age / Math.Max(0.01f, slash.Duration), 0f, 1f);
            float alpha = (1f - t) * (1f - t * 0.40f);
            if (alpha <= 0.01f) { return; }

            Vector2 delta = slash.EndWorld - slash.StartWorld;
            float rawDist = delta.Length();
            Vector2 unitDir = rawDist >= 4f ? (delta / rawDist) : Vector2.UnitX;
            float arcRadius = Math.Clamp(rawDist, 36f, 88f);
            Vector2 arcCenterWorld = slash.EndWorld - unitDir * arcRadius;
            Vector2 arcCenterDraw = WorldToDraw(arcCenterWorld);

            float impactDeg = ShieldMath.VectorToAngleDeg(unitDir);
            float sweepDeg = slash.IsDisrupt ? 116f : 92f;
            float expand = t * 14f;
            float outerR = arcRadius + expand;
            float innerR = Math.Max(14f, arcRadius - 6f + expand * 0.7f);
            float coreR = outerR + (slash.IsDarkCore ? 2.4f : 1.5f);

            const int segs = 14;
            float startDeg = impactDeg - sweepDeg * 0.5f;
            float stepDeg = sweepDeg / segs;

            Color trailCol = slash.IsDarkCore ? new Color(204, 216, 230, 255) : slash.Color;
            Color coreCol = slash.IsDarkCore
                ? new Color(242, 248, 255, 255)
                : Color.Lerp(trailCol, Color.White, slash.IsFulgurium ? 0.65f : 0.78f);
            float outerThick = MathHelper.Lerp(slash.IsDisrupt ? 5.6f : 4.2f, 1.1f, t) * (slash.IsDarkCore ? 1.45f : 1.0f);
            float innerThick = MathHelper.Lerp(2.4f, 0.7f, t) * (slash.IsDarkCore ? 1.15f : 1.0f);
            float coreThick = MathHelper.Lerp(slash.IsDisrupt ? 2.4f : 1.9f, 0.6f, t) * (slash.IsDarkCore ? 1.15f : 1.0f);

            float startDrawRad = -startDeg * ShieldMath.DegToRad;
            Vector2 prevDir = new Vector2(MathF.Cos(startDrawRad), MathF.Sin(startDrawRad));
            for (int k = 1; k <= segs; k++)
            {
                float curDeg = startDeg + k * stepDeg;
                float curDrawRad = -curDeg * ShieldMath.DegToRad;
                Vector2 curDir = new Vector2(MathF.Cos(curDrawRad), MathF.Sin(curDrawRad));

                float uMid = (k - 0.5f) / segs;
                float taper = ComputeArcEndpointFade(uMid, 0.32f);
                if (taper > 0.01f)
                {
                    ShapeExtensions.DrawLine(sb, arcCenterDraw + prevDir * innerR, arcCenterDraw + curDir * innerR, WithAdditiveAlpha(trailCol, alpha * (slash.IsDarkCore ? 0.55f : 0.36f) * taper), innerThick);
                    ShapeExtensions.DrawLine(sb, arcCenterDraw + prevDir * outerR, arcCenterDraw + curDir * outerR, WithAdditiveAlpha(trailCol, alpha * (slash.IsDarkCore ? 0.80f : 0.76f) * taper), outerThick);
                    ShapeExtensions.DrawLine(sb, arcCenterDraw + prevDir * coreR, arcCenterDraw + curDir * coreR, WithAdditiveAlpha(coreCol, alpha * 0.96f * taper), coreThick);
                }

                prevDir = curDir;
            }

            Vector2 impactDraw = WorldToDraw(slash.EndWorld);
            Vector2 tangentDraw = new Vector2(unitDir.Y, unitDir.X);
            Vector2 fwdDraw = new Vector2(unitDir.X, -unitDir.Y);

            // Tangential plasma sparks spraying off the cut point
            int sparkPairs = slash.IsDisrupt ? 3 : 2;
            float sparkReach = MathHelper.Lerp(10f, slash.IsDisrupt ? 44f : 28f, t);
            for (int s = 1; s <= sparkPairs; s++)
            {
                float sign = (s % 2 == 0) ? 1f : -1f;
                Vector2 dir = Vector2.Normalize(tangentDraw * (sign * (0.75f + 0.15f * s)) + fwdDraw * (0.28f * s));
                Vector2 p0 = impactDraw + dir * (sparkReach * 0.30f);
                Vector2 p1 = impactDraw + dir * sparkReach;
                ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(coreCol, alpha * 0.88f), slash.IsDisrupt ? 1.8f : 1.4f);
            }

            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float flareScale = (slash.IsDisrupt ? 0.54f : 0.34f) * (0.70f + 0.55f * (1f - t));
                sb.Draw(atlasTex, impactDraw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.96f), -t * 1.8f, AtlasFxOrigin, flareScale, SpriteEffects.None, 0.028f);

                if (slash.IsDisrupt)
                {
                    float ringRadius = MathHelper.Lerp(14f, 62f, t);
                    sb.Draw(atlasTex, impactDraw, RectHitRipple, WithAdditiveAlpha(trailCol, alpha * 0.88f), t * 2.2f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, 0.030f);
                }
            }

            if (slash.IsDisrupt && t < 0.65f)
            {
                SubmitPositionalDistortion(cam, slash.EndWorld, (1f - t / 0.65f) * 0.038f, 84f);
            }
        }

        private static void DrawBladeSlashDarkCore(SpriteBatch sb, in ActiveBladeSlash slash, Rectangle worldView)
        {
            Vector2 boundsCenter = (slash.StartWorld + slash.EndWorld) * 0.5f;
            float boundsHalf = Vector2.Distance(slash.StartWorld, slash.EndWorld) * 0.5f + 128f;
            if (!IsBoundsNearWorldView(boundsCenter, boundsHalf, boundsHalf, worldView)) { return; }

            float t = Math.Clamp(slash.Age / Math.Max(0.01f, slash.Duration), 0f, 1f);
            float alpha = (1f - t) * (1f - t * 0.40f);
            if (alpha <= 0.01f) { return; }

            Vector2 delta = slash.EndWorld - slash.StartWorld;
            float rawDist = delta.Length();
            Vector2 unitDir = rawDist >= 4f ? (delta / rawDist) : Vector2.UnitX;
            float arcRadius = Math.Clamp(rawDist, 36f, 88f);
            Vector2 arcCenterWorld = slash.EndWorld - unitDir * arcRadius;
            Vector2 arcCenterDraw = WorldToDraw(arcCenterWorld);

            float impactDeg = ShieldMath.VectorToAngleDeg(unitDir);
            float sweepDeg = slash.IsDisrupt ? 116f : 92f;
            float outerR = arcRadius + t * 14f;

            const int segs = 14;
            float startDeg = impactDeg - sweepDeg * 0.5f;
            float stepDeg = sweepDeg / segs;

            Color charcoalCol = new Color(20, 24, 30, 255);
            Color obsidianCol = new Color(11, 14, 18, 255);
            float sheathThick = MathHelper.Lerp(slash.IsDisrupt ? 4.8f : 3.6f, 1.0f, t);
            float coreThick = MathHelper.Lerp(slash.IsDisrupt ? 3.0f : 2.2f, 0.65f, t);

            float startDrawRad = -startDeg * ShieldMath.DegToRad;
            Vector2 prevDir = new Vector2(MathF.Cos(startDrawRad), MathF.Sin(startDrawRad));
            for (int k = 1; k <= segs; k++)
            {
                float curDeg = startDeg + k * stepDeg;
                float curDrawRad = -curDeg * ShieldMath.DegToRad;
                Vector2 curDir = new Vector2(MathF.Cos(curDrawRad), MathF.Sin(curDrawRad));

                float uMid = (k - 0.5f) / segs;
                float taper = ComputeArcEndpointFade(uMid, 0.32f);
                if (taper > 0.01f)
                {
                    Vector2 p0 = arcCenterDraw + prevDir * outerR;
                    Vector2 p1 = arcCenterDraw + curDir * outerR;
                    ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(charcoalCol, alpha * 0.88f * taper), sheathThick);
                    ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(obsidianCol, alpha * 0.96f * taper), coreThick);
                }

                prevDir = curDir;
            }
        }

        private void DrawCyberArcBolt(SpriteBatch sb, Camera cam, in ActiveCyberArcBolt bolt, Rectangle worldView)
        {
            if (!IsArcBoltNearWorldView(in bolt, worldView)) { return; }

            float t = Math.Clamp(bolt.Age / Math.Max(0.01f, bolt.Duration), 0f, 1f);
            float alpha = (1f - t) * (1f - t * 0.35f);
            if (alpha <= 0.01f) { return; }

            uint animStep = (uint)(bolt.Age / 0.036f);
            Color outerCol = bolt.IsDarkCore ? new Color(196, 212, 228, 255) : bolt.Color;
            Color coreCol = bolt.IsDarkCore ? new Color(242, 248, 255, 255) : Color.Lerp(outerCol, Color.White, 0.82f);

            float primaryOuterThick = MathHelper.Lerp(bolt.IsOverload ? 3.8f : 3.0f, 1.3f, t) * (bolt.IsDarkCore ? 1.38f : 1.0f);
            float primaryCoreThick = MathHelper.Lerp(bolt.IsOverload ? 1.8f : 1.4f, 0.65f, t);
            float primaryJitter = bolt.IsOverload ? 20f : 15f;

            // Primary beam Start -> End (6-10 jagged segments)
            DrawJaggedLightningSegment(
                sb, bolt.StartWorld, bolt.EndWorld,
                outerCol, coreCol, alpha,
                primaryOuterThick, primaryCoreThick, primaryJitter,
                bolt.Seed, animStep, minSegs: 6, maxSegs: 10,
                isDarkCoreOuterPass: bolt.IsDarkCore);

            // Secondary braided overload filament on Anti-Alien / EMP overload hits (keeps rod's signature color!)
            if (bolt.IsOverload)
            {
                Color overloadTint = bolt.IsDarkCore
                    ? new Color(224, 234, 245, 255)
                    : Color.Lerp(outerCol, Color.White, 0.25f);
                DrawJaggedLightningSegment(
                    sb, bolt.StartWorld, bolt.EndWorld,
                    overloadTint, coreCol, alpha * 0.58f,
                    primaryOuterThick * 0.58f, primaryCoreThick * 0.55f, primaryJitter * 1.25f,
                    bolt.Seed ^ 0xA511E9B3u, animStep + 1u, minSegs: 6, maxSegs: 9,
                    isDarkCoreOuterPass: bolt.IsDarkCore);
            }

            // Chain hop 1: End -> Chain1
            if (bolt.ChainCount >= 1)
            {
                DrawJaggedLightningSegment(
                    sb, bolt.EndWorld, bolt.Chain1World,
                    outerCol, coreCol, alpha * 0.88f,
                    primaryOuterThick * 0.82f, primaryCoreThick * 0.82f, 14f,
                    bolt.Seed ^ 0x63D83595u, animStep, minSegs: 6, maxSegs: 8,
                    isDarkCoreOuterPass: bolt.IsDarkCore);
            }

            // Chain hop 2: Chain1 -> Chain2
            if (bolt.ChainCount >= 2)
            {
                DrawJaggedLightningSegment(
                    sb, bolt.Chain1World, bolt.Chain2World,
                    outerCol, coreCol, alpha * 0.74f,
                    primaryOuterThick * 0.68f, primaryCoreThick * 0.68f, 12f,
                    bolt.Seed ^ 0x9E3779B9u, animStep, minSegs: 6, maxSegs: 8,
                    isDarkCoreOuterPass: bolt.IsDarkCore);
            }

            // Node flares at muzzle, primary impact, and chain jump nodes
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                Vector2 muzzleDraw = WorldToDraw(bolt.StartWorld);
                Vector2 endDraw = WorldToDraw(bolt.EndWorld);

                float muzzleScale = (0.26f + (bolt.IsFulgurium ? 0.06f : 0f)) * (1f - t * 0.45f);
                sb.Draw(atlasTex, muzzleDraw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.90f), t * 1.5f, AtlasFxOrigin, muzzleScale, SpriteEffects.None, 0.029f);

                float impactScale = (bolt.IsOverload ? 0.62f : 0.40f) * (0.75f + 0.50f * (1f - t));
                sb.Draw(atlasTex, endDraw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.98f), -t * 2.2f, AtlasFxOrigin, impactScale, SpriteEffects.None, 0.026f);

                if (bolt.IsOverload && t < 0.78f)
                {
                    float overloadT = t / 0.78f;
                    float ringRadius = MathHelper.Lerp(18f, 88f, overloadT);
                    Color ringCol = bolt.IsDarkCore ? new Color(210, 222, 236, 255) : outerCol;
                    sb.Draw(atlasTex, endDraw, RectHitRipple, WithAdditiveAlpha(ringCol, (1f - overloadT) * 0.90f), overloadT * 2.4f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, 0.028f);
                }

                if (bolt.ChainCount >= 1)
                {
                    Vector2 c1Draw = WorldToDraw(bolt.Chain1World);
                    float c1Scale = (bolt.IsOverload ? 0.42f : 0.30f) * (0.75f + 0.45f * (1f - t));
                    sb.Draw(atlasTex, c1Draw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.90f), t * 2.0f, AtlasFxOrigin, c1Scale, SpriteEffects.None, 0.027f);
                }

                if (bolt.ChainCount >= 2)
                {
                    Vector2 c2Draw = WorldToDraw(bolt.Chain2World);
                    float c2Scale = (bolt.IsOverload ? 0.34f : 0.24f) * (0.75f + 0.45f * (1f - t));
                    sb.Draw(atlasTex, c2Draw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.82f), -t * 2.0f, AtlasFxOrigin, c2Scale, SpriteEffects.None, 0.027f);
                }
            }

            if (bolt.IsOverload && t < 0.72f)
            {
                SubmitPositionalDistortion(cam, bolt.EndWorld, (1f - t / 0.72f) * 0.045f, 112f);
            }
        }

        private static void DrawCyberArcBoltDarkCore(SpriteBatch sb, in ActiveCyberArcBolt bolt, Rectangle worldView)
        {
            if (!IsArcBoltNearWorldView(in bolt, worldView)) { return; }

            float t = Math.Clamp(bolt.Age / Math.Max(0.01f, bolt.Duration), 0f, 1f);
            float alpha = (1f - t) * (1f - t * 0.35f);
            if (alpha <= 0.01f) { return; }

            uint animStep = (uint)(bolt.Age / 0.036f);
            float primaryCoreThick = MathHelper.Lerp(bolt.IsOverload ? 1.8f : 1.4f, 0.65f, t);
            float primaryJitter = bolt.IsOverload ? 20f : 15f;

            // Primary obsidian-black void bolt core (exact same polyline vertices as additive silver outer glow)
            DrawJaggedLightningDarkCoreSegment(
                sb, bolt.StartWorld, bolt.EndWorld,
                alpha, primaryCoreThick * 1.75f, primaryCoreThick * 1.15f, primaryJitter,
                bolt.Seed, animStep, minSegs: 6, maxSegs: 10);

            if (bolt.IsOverload)
            {
                DrawJaggedLightningDarkCoreSegment(
                    sb, bolt.StartWorld, bolt.EndWorld,
                    alpha * 0.75f, primaryCoreThick * 1.05f, primaryCoreThick * 0.65f, primaryJitter * 1.25f,
                    bolt.Seed ^ 0xA511E9B3u, animStep + 1u, minSegs: 6, maxSegs: 9);
            }

            if (bolt.ChainCount >= 1)
            {
                DrawJaggedLightningDarkCoreSegment(
                    sb, bolt.EndWorld, bolt.Chain1World,
                    alpha * 0.90f, primaryCoreThick * 1.42f, primaryCoreThick * 0.92f, 14f,
                    bolt.Seed ^ 0x63D83595u, animStep, minSegs: 6, maxSegs: 8);
            }

            if (bolt.ChainCount >= 2)
            {
                DrawJaggedLightningDarkCoreSegment(
                    sb, bolt.Chain1World, bolt.Chain2World,
                    alpha * 0.78f, primaryCoreThick * 1.18f, primaryCoreThick * 0.76f, 12f,
                    bolt.Seed ^ 0x9E3779B9u, animStep, minSegs: 6, maxSegs: 8);
            }
        }

        private static bool IsArcBoltNearWorldView(in ActiveCyberArcBolt bolt, Rectangle worldView)
        {
            float minX = MathF.Min(bolt.StartWorld.X, bolt.EndWorld.X);
            float maxX = MathF.Max(bolt.StartWorld.X, bolt.EndWorld.X);
            float minY = MathF.Min(bolt.StartWorld.Y, bolt.EndWorld.Y);
            float maxY = MathF.Max(bolt.StartWorld.Y, bolt.EndWorld.Y);
            if (bolt.ChainCount >= 1)
            {
                minX = MathF.Min(minX, bolt.Chain1World.X);
                maxX = MathF.Max(maxX, bolt.Chain1World.X);
                minY = MathF.Min(minY, bolt.Chain1World.Y);
                maxY = MathF.Max(maxY, bolt.Chain1World.Y);
            }
            if (bolt.ChainCount >= 2)
            {
                minX = MathF.Min(minX, bolt.Chain2World.X);
                maxX = MathF.Max(maxX, bolt.Chain2World.X);
                minY = MathF.Min(minY, bolt.Chain2World.Y);
                maxY = MathF.Max(maxY, bolt.Chain2World.Y);
            }

            Vector2 boundsCenter = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            float halfW = (maxX - minX) * 0.5f + 64f;
            float halfH = (maxY - minY) * 0.5f + 64f;
            return IsBoundsNearWorldView(boundsCenter, halfW, halfH, worldView);
        }

        private static int ComputeJaggedLightningPoints(
            Vector2 startWorld,
            Vector2 endWorld,
            float maxJitterPx,
            uint seed,
            uint animStep,
            int minSegs,
            int maxSegs,
            Span<Vector2> pts)
        {
            Vector2 a = WorldToDraw(startWorld);
            Vector2 b = WorldToDraw(endWorld);
            Vector2 diff = b - a;
            float len = diff.Length();
            if (len < 2f) { return 0; }

            int segs = Math.Clamp((int)MathF.Round(len / 52f), Math.Max(2, minSegs), Math.Min(pts.Length - 1, maxSegs));
            Vector2 dir = diff / len;
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            float jitterAmp = MathF.Min(maxJitterPx, len * 0.14f);
            float segLen = len / segs;

            pts[0] = a;
            pts[segs] = b;

            uint stepSalt = unchecked(seed ^ (animStep * 2654435761u));
            for (int k = 1; k < segs; k++)
            {
                float frac = (float)k / segs;
                float env = MathF.Sin(frac * MathHelper.Pi);
                float latNoise = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 2246822519u)));
                float lonNoise = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 3266489917u) ^ 0x517CC1B7u));
                Vector2 basePt = a + diff * frac;
                pts[k] = basePt + perp * (latNoise * jitterAmp * env) + dir * (lonNoise * segLen * 0.16f);
            }

            return segs;
        }

        private static void DrawJaggedLightningSegment(
            SpriteBatch sb,
            Vector2 startWorld,
            Vector2 endWorld,
            Color outerColor,
            Color coreColor,
            float alpha,
            float outerThickness,
            float coreThickness,
            float maxJitterPx,
            uint seed,
            uint animStep,
            int minSegs,
            int maxSegs,
            bool isDarkCoreOuterPass = false)
        {
            Span<Vector2> pts = stackalloc Vector2[11];
            int segs = ComputeJaggedLightningPoints(startWorld, endWorld, maxJitterPx, seed, animStep, minSegs, maxSegs, pts);
            if (segs <= 0) { return; }

            Color haloCol = WithAdditiveAlpha(outerColor, alpha * (isDarkCoreOuterPass ? 0.50f : 0.34f));
            Color bodyCol = WithAdditiveAlpha(outerColor, alpha * (isDarkCoreOuterPass ? 0.94f : 0.86f));
            Color innerCol = WithAdditiveAlpha(coreColor, alpha * 0.98f);
            float haloThick = outerThickness * (isDarkCoreOuterPass ? 2.25f : 2.1f);

            for (int k = 0; k < segs; k++)
            {
                ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], haloCol, haloThick);
                ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], bodyCol, outerThickness);
                if (!isDarkCoreOuterPass)
                {
                    ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], innerCol, coreThickness);
                }
            }
        }

        private static void DrawJaggedLightningDarkCoreSegment(
            SpriteBatch sb,
            Vector2 startWorld,
            Vector2 endWorld,
            float alpha,
            float sheathThickness,
            float coreThickness,
            float maxJitterPx,
            uint seed,
            uint animStep,
            int minSegs,
            int maxSegs)
        {
            Span<Vector2> pts = stackalloc Vector2[11];
            int segs = ComputeJaggedLightningPoints(startWorld, endWorld, maxJitterPx, seed, animStep, minSegs, maxSegs, pts);
            if (segs <= 0) { return; }

            Color charcoalCol = WithAdditiveAlpha(new Color(20, 24, 30, 255), alpha * 0.92f);
            Color obsidianCol = WithAdditiveAlpha(new Color(11, 14, 18, 255), alpha * 0.97f);

            for (int k = 0; k < segs; k++)
            {
                ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], charcoalCol, sheathThickness);
                ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], obsidianCol, coreThickness);
            }
        }

        private static float HashSignedUnit(uint seed)
        {
            unchecked
            {
                seed ^= seed >> 16;
                seed *= 0x7FEB352Du;
                seed ^= seed >> 15;
                seed *= 0x846CA68Bu;
                seed ^= seed >> 16;
                return ((seed & 0xFFFFu) / 32767.5f) - 1f;
            }
        }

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

        // ---- Procedural Mesh & Geometry Helpers (Zero-Allocation) ----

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

                int q = i * 4;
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

                int q = i * 4;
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

        private static float ComputeArcEndpointFade(float u, float featherFraction)
        {
            if (featherFraction <= 1e-4f) { return 1f; }
            float edge = Math.Min(u, 1f - u);
            return SmoothStep(0f, featherFraction, edge);
        }

        private static float ComputeImpactLobe(float worldBearingDeg, float impactAngleDeg, float hitBoost, float halfSpanDeg = 35f)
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
            int segs = Math.Clamp(pts.Length - 1, 1, MaxMeshQuads);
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

                int q = i * 4;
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

        private void DrawStraightBarrierQuadStrip(
            SpriteBatch sb,
            Texture2D tex,
            Vector2 faceCenter,
            Vector2 forwardDraw,
            Vector2 edgeAxisDraw,
            float shieldHalfH,
            float barrierHalfH,
            float backOffset,
            float frontOffset,
            Color tint,
            float peakAlpha,
            bool useLocalUv,
            float uvScroll,
            float layerDepth)
        {
            // 5 longitudinal stations along edgeAxisDraw x 2 transverse fade bands = 8 quads (zero allocation)
            Span<float> stations = stackalloc float[5] { -barrierHalfH, -shieldHalfH, 0f, shieldHalfH, barrierHalfH };
            Span<float> weights = stackalloc float[5] { 0f, 1.0f, 0.90f, 1.0f, 0f };
            const float invTile = 1f / 64f;
            Color zeroCol = WithAdditiveAlpha(tint, 0f);

            int quadIdx = 0;
            for (int i = 0; i < 4; i++)
            {
                float s0 = stations[i];
                float s1 = stations[i + 1];
                Color crestCol0 = WithAdditiveAlpha(tint, peakAlpha * weights[i]);
                Color crestCol1 = WithAdditiveAlpha(tint, peakAlpha * weights[i + 1]);

                Vector2 c0 = faceCenter + edgeAxisDraw * s0;
                Vector2 c1 = faceCenter + edgeAxisDraw * s1;
                Vector2 back0 = c0 + forwardDraw * backOffset;
                Vector2 back1 = c1 + forwardDraw * backOffset;
                Vector2 front0 = c0 + forwardDraw * frontOffset;
                Vector2 front1 = c1 + forwardDraw * frontOffset;

                if (useLocalUv)
                {
                    float u0 = s0 * invTile;
                    float u1 = s1 * invTile;
                    float vBack = backOffset * invTile - uvScroll;
                    float vCrest = -uvScroll;
                    float vFront = frontOffset * invTile - uvScroll;

                    // Band 1: back edge (alpha=0) -> crest (peak)
                    int qBack = quadIdx * 4;
                    _meshVerts[qBack + 0] = MakeVert(c0, crestCol0, u0, vCrest);
                    _meshVerts[qBack + 1] = MakeVert(c1, crestCol1, u1, vCrest);
                    _meshVerts[qBack + 2] = MakeVert(back0, zeroCol, u0, vBack);
                    _meshVerts[qBack + 3] = MakeVert(back1, zeroCol, u1, vBack);
                    quadIdx++;

                    // Band 2: crest (peak) -> front outer halo (alpha=0)
                    int qFront = quadIdx * 4;
                    _meshVerts[qFront + 0] = MakeVert(front0, zeroCol, u0, vFront);
                    _meshVerts[qFront + 1] = MakeVert(front1, zeroCol, u1, vFront);
                    _meshVerts[qFront + 2] = MakeVert(c0, crestCol0, u0, vCrest);
                    _meshVerts[qFront + 3] = MakeVert(c1, crestCol1, u1, vCrest);
                    quadIdx++;
                }
                else
                {
                    int qBack = quadIdx * 4;
                    _meshVerts[qBack + 0] = MakeVert(c0, crestCol0, 0.5f, 0.5f);
                    _meshVerts[qBack + 1] = MakeVert(c1, crestCol1, 0.5f, 0.5f);
                    _meshVerts[qBack + 2] = MakeVert(back0, zeroCol, 0.5f, 0.5f);
                    _meshVerts[qBack + 3] = MakeVert(back1, zeroCol, 0.5f, 0.5f);
                    quadIdx++;

                    int qFront = quadIdx * 4;
                    _meshVerts[qFront + 0] = MakeVert(front0, zeroCol, 0.5f, 0.5f);
                    _meshVerts[qFront + 1] = MakeVert(front1, zeroCol, 0.5f, 0.5f);
                    _meshVerts[qFront + 2] = MakeVert(c0, crestCol0, 0.5f, 0.5f);
                    _meshVerts[qFront + 3] = MakeVert(c1, crestCol1, 0.5f, 0.5f);
                    quadIdx++;
                }
            }

            sb.Draw(tex, _meshVerts, layerDepth, quadIdx);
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
            float innerAlpha,
            float outerAlpha,
            float uvScroll,
            float invTile,
            float layerDepth)
        {
            DrawFadingCircularArcStrip(
                sb, tex, centerDraw,
                innerR, outerR,
                facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                baseTint, baseTint,
                innerAlpha, outerAlpha,
                innerLobeBoost: 0f, outerLobeBoost: 0f,
                impactAngleDeg: 0f, hitBoost: 0f,
                uvScroll, invTile, layerDepth);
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

                int q = i * 4;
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
            Color tint,
            float peakAlpha,
            float thickness)
        {
            DrawFadingCircularArcCrest(
                sb, centerDraw, outerR,
                facingDegWorld, arcWidthDeg, segments, endpointFeatherFrac,
                tint, tint, peakAlpha,
                lobeBoost: 0f, impactAngleDeg: 0f, hitBoost: 0f,
                thickness);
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
                Vector2 delta = character.CursorWorldPosition - character.DrawPosition;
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
            bool hexReady = _hexGridTexture is { IsDisposed: false };
            bool atlasReady = _uiAtlasTexture is { IsDisposed: false };
            if (hexReady && atlasReady) { return; }

            double now = Timing.TotalTime;
            if (now < _nextTextureRetryTime) { return; }
            _nextTextureRetryTime = now + 3.0;

            try
            {
                var pkg = AegisShieldsMod.OwnPackage ?? ShieldDefinitions.FindOwnContentPackage();
                string? modDir = pkg?.Dir;
                if (string.IsNullOrEmpty(modDir))
                {
                    AegisShieldsMod.LogWarning("ShieldWorldRenderer: OwnPackage.Dir unavailable; retrying texture load later.");
                    return;
                }

                if (!hexReady)
                {
                    string hexPath = Path.Combine(modDir, "Content", "Textures", "hex_grid.png");
                    if (File.Exists(hexPath))
                    {
                        _hexGridTexture = TextureLoader.FromFile(hexPath, compress: false, mipmap: false);
                    }
                    else
                    {
                        AegisShieldsMod.LogWarning($"ShieldWorldRenderer: Missing texture at {hexPath}");
                    }
                }

                if (!atlasReady)
                {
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
            _nextTextureRetryTime = 0.0;
        }
    }
}

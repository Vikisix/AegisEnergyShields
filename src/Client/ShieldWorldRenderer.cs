using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using Barotrauma.Lights;
using Barotrauma.Particles;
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
    ///   <item><description>Submarine &amp; Outpost Base (Aegis-360) &amp; Heavy (Aegis-720) conformal rounded-box hex-grid containment shells and Focus Mode arcs.</description></item>
    ///   <item><description>Bastion Turret &amp; Exterior Retrofit turret-anchored local circular shield umbrellas, rotating turret barrels, and lockstep emissive glow.</description></item>
    ///   <item><description>Hardlight Breach-Seal emerald lattice bars across actively sealed exterior <see cref="Gap"/>s.</description></item>
    ///   <item><description>Sanctuary Deployable Dome adjustable translucent hex dome + animated pulse ring.</description></item>
    ///   <item><description>Personal Directional hardlight arcs &amp; Personal 360-deg contour auras.</description></item>
    ///   <item><description>Cybernetic prosthetic weapons (Energy Blade &amp; Arc Disruptor) with character-relative motion trails and dark-core overlays.</description></item>
    ///   <item><description>Localized impact ripples, spark glow flares, collapse shatter bursts, Vanguard discharge waves, positional distortion pulses, and crimson screen-edge flash.</description></item>
    /// </list>
    /// </summary>
    public sealed partial class ShieldWorldRenderer
    {
        public static ShieldWorldRenderer? Instance { get; private set; }

        private static readonly Rectangle RectHitRipple = new Rectangle(0, 256, 128, 128);
        private static readonly Rectangle RectGlowFlare = new Rectangle(128, 256, 128, 128);
        internal static readonly Rectangle RectDirectionalShieldIcon = new Rectangle(384, 0, 128, 128);
        private static readonly Vector2 AtlasFxOrigin = new Vector2(64f, 64f);

        // Turret-mounted Bastion Shield addon sprite layout inside SubShieldTurrets.png (1024x1024, verified via sprite_manifest.json)
        private static readonly Rectangle RectAddonSponsonSmall = new Rectangle(256, 0, 96, 224);
        private static readonly Rectangle RectAddonSponsonSmallEmissive = new Rectangle(928, 0, 96, 224);
        private static readonly Rectangle RectAddonHubSmall = new Rectangle(704, 792, 96, 96);
        private static readonly Rectangle RectAddonHubSmallEmissive = new Rectangle(808, 792, 96, 96);
        private static readonly Rectangle RectAddonSponsonLarge = new Rectangle(448, 256, 128, 304);
        private static readonly Rectangle RectAddonSponsonLargeEmissive = new Rectangle(576, 256, 128, 304);
        private static readonly Rectangle RectAddonHubLarge = new Rectangle(704, 640, 144, 144);
        private static readonly Rectangle RectAddonHubLargeEmissive = new Rectangle(864, 640, 144, 144);

        // Exact inner mounting rail origins & top emitter tip lens centroids (measured from packed cells in SubShieldTurrets.png)
        private const float AddonSmallBracketOriginX = 8f;    // inner bolted rail at x=6 (+2px overlap into carriage)
        private const float AddonSmallPivotOriginY = 190f;    // 224 * 0.85 pivot
        private const float AddonSmallTipCentroidX = 45.7f;
        private const float AddonSmallTipCentroidY = 20.9f;
        private const float AddonLargeBracketOriginX = 6f;    // inner bolted rail at x=4 (+2px overlap into carriage)
        private const float AddonLargePivotOriginY = 258f;    // 304 * 0.85 pivot
        private const float AddonLargeTipCentroidX = 60.3f;
        private const float AddonLargeTipCentroidY = 34.0f;

        private readonly struct TurretAddonGeometry
        {
            public readonly Vector2 PivotDraw;
            public readonly Vector2 FwdDraw;
            public readonly Vector2 RightDraw;
            public readonly Vector2 LeftPosDraw;
            public readonly Vector2 RightPosDraw;
            public readonly Vector2 LeftTipDraw;
            public readonly Vector2 RightTipDraw;
            public readonly float DrawRot;
            public readonly float Scale;
            public readonly bool IsLarge;

            public TurretAddonGeometry(
                Vector2 pivotDraw,
                Vector2 fwdDraw,
                Vector2 rightDraw,
                Vector2 leftPosDraw,
                Vector2 rightPosDraw,
                Vector2 leftTipDraw,
                Vector2 rightTipDraw,
                float drawRot,
                float scale,
                bool isLarge)
            {
                PivotDraw = pivotDraw;
                FwdDraw = fwdDraw;
                RightDraw = rightDraw;
                LeftPosDraw = leftPosDraw;
                RightPosDraw = rightPosDraw;
                LeftTipDraw = leftTipDraw;
                RightTipDraw = rightTipDraw;
                DrawRot = drawRot;
                Scale = scale;
                IsLarge = isLarge;
            }
        }

        // Rotating turret barrel sprites inside SubShieldTurrets.png (shared with Item.Sprite.Texture — never disposed by us)
        private static readonly Identifier PrefabIdSubEmitterSmall = new Identifier(ShieldDefinitions.IdSubEmitterSmall);
        private static readonly Identifier PrefabIdSubEmitterLarge = new Identifier(ShieldDefinitions.IdSubEmitterLarge);
        private static readonly Rectangle RectSmallTurretBarrel = new Rectangle(384, 0, 128, 256);
        private const float SmallTurretBarrelPivotFracY = 0.88f;
        private const float SmallTurretBarrelMuzzleSpanFrac = 0.86f;
        private const float SmallTurretBasePivotOffsetSpriteY = -58f; // Base bearing y=186/256 (+58px down from center 128 -> -58 world +Y)
        private static readonly Vector2 OriginSmallTurretBarrel = new Vector2(64f, 256f * SmallTurretBarrelPivotFracY);
        private static readonly Rectangle RectLargeTurretBarrel = new Rectangle(704, 256, 256, 384);
        private const float LargeTurretBarrelPivotFracY = 0.90f;
        private const float LargeTurretBarrelMuzzleSpanFrac = 0.89f;
        private const float LargeTurretBasePivotOffsetSpriteY = -56f; // Base bearing y=248/384 (+56px down from center 192 -> -56 world +Y)
        private static readonly Vector2 OriginLargeTurretBarrel = new Vector2(128f, 384f * LargeTurretBarrelPivotFracY);
        private const float TurretVisualSlewSpeedDegPerSec = 220f;

        private static Vector2 GetTurretBarrelPivotWorldPos(Item item, bool isLargeBarrel)
        {
            float spriteY = isLargeBarrel ? LargeTurretBasePivotOffsetSpriteY : SmallTurretBasePivotOffsetSpriteY;
            Vector2 offset = new Vector2(0f, spriteY * item.Scale);
            if (item.FlippedY) { offset.Y = -offset.Y; }
            offset = Vector2.Transform(offset, Matrix.CreateRotationZ(-item.RotationRad));
            return item.DrawPosition + offset;
        }

        private static float GetTurretBarrelMuzzleDistPx(bool isLargeBarrel, float itemScale)
        {
            float barrelPx = isLargeBarrel
                ? 384f * LargeTurretBarrelMuzzleSpanFrac
                : 256f * SmallTurretBarrelMuzzleSpanFrac;
            return barrelPx * itemScale;
        }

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
        private const float BucklerDeployDurationSec = 0.16f;
        private const float BucklerRetractDurationSec = 0.12f;
        private const int BucklerBowSegments = 20;
        private const int BucklerBowVertCount = BucklerBowSegments + 1;
        private const int RoundedBoxEdgeSegments = 6;
        private const int RoundedBoxCornerSegments = 8;
        private const int RoundedBoxTotalSegments = (RoundedBoxEdgeSegments + RoundedBoxCornerSegments) * 4;
        private const int MaxMeshQuads = 144;

        // Vanilla particle prefab identifiers (never cache ParticlePrefab in static fields for collectible ALC unload safety)
        private static readonly Identifier ParticleIdPlasmaSpark = new Identifier("plasmaspark");
        private static readonly Identifier ParticleIdElectricShock = new Identifier("ElectricShock");
        private static readonly Identifier ParticleIdArtifactSpark = new Identifier("artifactspark");
        private static readonly Identifier ParticleIdFlareBubbles = new Identifier("FlareBubbles");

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
            public Vector2 HiltRel;
            public Vector2 TipRel;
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
            public Vector2 PrevTipRel;
            public bool HasPrevTip;
            public bool WasPowered;
            public ProstheticWeaponManager.FuelRodKind LastRodKind;
            public ProstheticWeaponManager.FuelRodProfile LastProfile;
            public float EmberSpawnAccum;
            public float CrackleSfxCooldown;
            public float TrailSampleAccum;
            public int TrailSubId;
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

        private readonly struct DarkCoreHandDrawRef
        {
            public readonly Character Character;
            public readonly Item Item;
            public readonly bool IsRightHand;

            public DarkCoreHandDrawRef(Character character, Item item, bool isRightHand)
            {
                Character = character;
                Item = item;
                IsRightHand = isRightHand;
            }
        }

        private struct BucklerAnimState
        {
            public float DeployProgress;
            public bool WasProjecting;
            public double LastHitTimeSeen;
            public float IdleParticleAccum;
            public float BubbleAccum;
            public double LastSeenTime;
        }

        private readonly struct BucklerUnderlayDrawRef
        {
            public readonly Character Character;
            public readonly ShieldRuntimeState State;
            public readonly float DeployProgress;

            public BucklerUnderlayDrawRef(Character character, ShieldRuntimeState state, float deployProgress)
            {
                Character = character;
                State = state;
                DeployProgress = deployProgress;
            }
        }

        // Per-frame scratch structs shared between Pass 0 (Under-Veils) and Pass 1 (Additive Shields)
        // so limb scans, submarine rounded-box bounds, turret limits, and palettes are computed once per frame.
        private readonly struct FrameSubOperationalCache
        {
            public readonly ushort ItemId;
            public readonly bool IsDirectional;
            public readonly HardlightPalette Palette;
            public readonly ShieldMath.SubmarineEnvelope Envelope;
            public readonly float MountCenterDeg;
            public readonly float MountSweepDeg;
            public readonly float EffectiveArcDeg;
            public readonly float LocalRadiusPx;

            public FrameSubOperationalCache(
                ushort itemId,
                bool isDirectional,
                in HardlightPalette palette,
                in ShieldMath.SubmarineEnvelope envelope,
                float mountCenterDeg,
                float mountSweepDeg,
                float effectiveArcDeg,
                float localRadiusPx)
            {
                ItemId = itemId;
                IsDirectional = isDirectional;
                Palette = palette;
                Envelope = envelope;
                MountCenterDeg = mountCenterDeg;
                MountSweepDeg = mountSweepDeg;
                EffectiveArcDeg = effectiveArcDeg;
                LocalRadiusPx = localRadiusPx;
            }
        }

        private readonly struct FramePersonal360Cache
        {
            public readonly Character Character;
            public readonly ShieldMath.OrientedBodyEnvelope BodyEnv;
            public readonly ShieldRuntimeState? Outer360;
            public readonly ShieldRuntimeState? Bag360;
            public readonly HardlightPalette OuterPal;
            public readonly HardlightPalette BagPal;

            public FramePersonal360Cache(
                Character character,
                in ShieldMath.OrientedBodyEnvelope bodyEnv,
                ShieldRuntimeState? outer360,
                ShieldRuntimeState? bag360,
                in HardlightPalette outerPal,
                in HardlightPalette bagPal)
            {
                Character = character;
                BodyEnv = bodyEnv;
                Outer360 = outer360;
                Bag360 = bag360;
                OuterPal = outerPal;
                BagPal = bagPal;
            }
        }

        private readonly List<ActiveRipple> _ripples = new List<ActiveRipple>(MaxRipples);
        private readonly List<ActiveDischargeRing> _dischargeRings = new List<ActiveDischargeRing>(MaxDischargeRings);
        private readonly List<ActiveCyberArcBolt> _cyberArcBolts = new List<ActiveCyberArcBolt>(MaxCyberArcBolts);
        private readonly List<ActiveBladeSlash> _bladeSlashes = new List<ActiveBladeSlash>(MaxBladeSlashes);
        private readonly List<ActiveBladeEmber> _bladeEmbers = new List<ActiveBladeEmber>(MaxBladeEmbers);
        private readonly VertexPositionColorTexture[] _meshVerts = new VertexPositionColorTexture[MaxMeshQuads * 4];
        private readonly HashSet<ushort> _projectingSealIds = new HashSet<ushort>();
        private readonly Dictionary<ushort, float> _visualBarrelAngles = new Dictionary<ushort, float>();
        private readonly Dictionary<Identifier, float> _turretSponsonSpanCache = new Dictionary<Identifier, float>(16);
        private readonly Dictionary<ushort, SmoothedPersonalAura> _personalAuraCache = new Dictionary<ushort, SmoothedPersonalAura>();
        private readonly Dictionary<ushort, BladeAnimState> _bladeAnimStates = new Dictionary<ushort, BladeAnimState>();
        private readonly Dictionary<ushort, BucklerAnimState> _bucklerAnimStates = new Dictionary<ushort, BucklerAnimState>(8);
        private readonly Dictionary<int, byte> _baseLightAlphas = new Dictionary<int, byte>(32);
        private readonly List<ushort> _staleIdsScratch = new List<ushort>(16);
        private readonly List<int> _staleLightKeysScratch = new List<int>(16);
        private readonly HashSet<ushort> _activeSubShieldIdsScratch = new HashSet<ushort>();
        private readonly HashSet<Item> _litProstheticItems = new HashSet<Item>();
        private readonly HashSet<Item> _activeProstheticScratch = new HashSet<Item>();
        private readonly List<Item> _staleLitProsthetics = new List<Item>(8);
        private readonly List<DarkCoreHandDrawRef> _darkCoreHandsScratch = new List<DarkCoreHandDrawRef>(4);
        private readonly List<BucklerUnderlayDrawRef> _bucklerUnderlayScratch = new List<BucklerUnderlayDrawRef>(4);
        private readonly List<FrameSubOperationalCache> _frameSubOperationalScratch = new List<FrameSubOperationalCache>(8);
        private readonly List<FramePersonal360Cache> _framePersonal360Scratch = new List<FramePersonal360Cache>(8);
        private uint _cyberVfxSeedCounter = 1u;

        private Texture2D? _hexGridTexture;
        private Texture2D? _hardlightFieldTexture;
        private Texture2D? _uiAtlasTexture;
        private Texture2D? _turretAtlasTexture;
        private double _nextTextureRetryTime;

        internal Texture2D? UiAtlasTexture
        {
            get
            {
                if (_uiAtlasTexture == null || _uiAtlasTexture.IsDisposed)
                {
                    EnsureTexturesLoaded();
                }
                return _uiAtlasTexture is { IsDisposed: false } tex ? tex : null;
            }
        }

        private float _screenBreakFlashTimer;
        private float _screenBreakFlashDuration = 0.75f;
        private float _screenBreakFlashStrength;
        private bool _screenBreakFlashIsEmp;
        private float _lightSyncAccum;
        private float _cachePruneAccum;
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
            ClientShieldDrawUtils.ResetLogThrottle();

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
            _turretSponsonSpanCache.Clear();
            _personalAuraCache.Clear();
            _bladeAnimStates.Clear();
            _bucklerAnimStates.Clear();
            _baseLightAlphas.Clear();
            _staleIdsScratch.Clear();
            _staleLightKeysScratch.Clear();
            _activeSubShieldIdsScratch.Clear();
            _litProstheticItems.Clear();
            _activeProstheticScratch.Clear();
            _staleLitProsthetics.Clear();
            _darkCoreHandsScratch.Clear();
            _bucklerUnderlayScratch.Clear();
            _frameSubOperationalScratch.Clear();
            _framePersonal360Scratch.Clear();
            _screenBreakFlashTimer = 0f;
            _screenBreakFlashStrength = 0f;
            _screenBreakFlashIsEmp = false;
            _lightSyncAccum = 0f;
            _cachePruneAccum = 0f;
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

            Color col = isEmp ? GetEmpTint() : GradeAtmosphericColor(shieldColor);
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

            // Vanilla Barotrauma sparks on submarine / dome impacts (Buckler spawns its own dedicated sparks)
            if ((isSubmarine || isDome) &&
                GameMain.ParticleManager is { } pm &&
                GameMain.GameScreen?.Cam is { } cam &&
                IsBoundsNearWorldView(hitWorldPos, 240f, 240f, cam.WorldView))
            {
                int sparkCount = isSubmarine ? 4 : 3;
                float baseRad = impactAngleDeg * ShieldMath.DegToRad;
                Color sparkTint = Color.Lerp(col, new Color(230, 246, 250, 255), 0.35f);
                for (int k = 0; k < sparkCount; k++)
                {
                    uint s = unchecked(++_cyberVfxSeedCounter * 747796405u + 2891336453u);
                    float spread = HashSignedUnit(s) * 0.95f;
                    float speedFrac = 0.5f + 0.5f * HashSignedUnit(unchecked(s ^ 0xA511E9B3u));
                    float ang = baseRad + spread;
                    Vector2 vel = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * (110f + speedFrac * 145f);
                    SpawnBaroParticle(pm, ParticleIdPlasmaSpark, hitWorldPos, vel, sparkTint, (isSubmarine ? 0.65f : 0.50f) + 0.20f * speedFrac, hullGuess: null);
                }
            }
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

            Color col = isEmp ? GetEmpTint() : GetCollapseTint();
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

            if (GameMain.ParticleManager is { } pm &&
                GameMain.GameScreen?.Cam is { } cam &&
                IsBoundsNearWorldView(worldPos, 380f, 380f, cam.WorldView))
            {
                int sparkCount = isSubmarine ? 8 : 6;
                Color sparkTint = Color.Lerp(col, new Color(242, 232, 236, 255), 0.30f);
                for (int k = 0; k < sparkCount; k++)
                {
                    uint s = unchecked(++_cyberVfxSeedCounter * 747796405u + 2246822519u);
                    float ang = (k / (float)sparkCount) * MathHelper.TwoPi + HashSignedUnit(s) * 0.35f;
                    float speedFrac = 0.5f + 0.5f * HashSignedUnit(unchecked(s ^ 0x63D83595u));
                    Vector2 vel = new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * ((isSubmarine ? 160f : 115f) + speedFrac * 150f);
                    SpawnBaroParticle(pm, ParticleIdPlasmaSpark, worldPos, vel, sparkTint, (isSubmarine ? 0.78f : 0.55f) + 0.25f * speedFrac, hullGuess: null);
                }
                uint shockSeed = unchecked(++_cyberVfxSeedCounter * 2654435761u);
                SpawnBaroParticle(pm, ParticleIdElectricShock, worldPos, Vector2.Zero, sparkTint, isSubmarine ? 0.28f : 0.18f, hullGuess: null, rotation: HashSignedUnit(shockSeed) * MathHelper.Pi);
            }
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
                if (r.Age >= r.Duration) { _ripples.RemoveAt(i); }
                else { _ripples[i] = r; }
            }

            for (int i = _dischargeRings.Count - 1; i >= 0; i--)
            {
                var d = _dischargeRings[i];
                d.Age += dt;
                if (d.Age >= d.Duration) { _dischargeRings.RemoveAt(i); }
                else { _dischargeRings[i] = d; }
            }

            for (int i = _cyberArcBolts.Count - 1; i >= 0; i--)
            {
                var b = _cyberArcBolts[i];
                b.Age += dt;
                if (b.Age >= b.Duration) { _cyberArcBolts.RemoveAt(i); }
                else { _cyberArcBolts[i] = b; }
            }

            for (int i = _bladeSlashes.Count - 1; i >= 0; i--)
            {
                var s = _bladeSlashes[i];
                s.Age += dt;
                if (s.Age >= s.Duration) { _bladeSlashes.RemoveAt(i); }
                else { _bladeSlashes[i] = s; }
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
            TickBucklerAnimations(dt);

            _cachePruneAccum += dt;
            if (_cachePruneAccum >= 5.0f)
            {
                _cachePruneAccum = 0f;
                PruneStaleCaches(Timing.TotalTime);
            }

            _lightSyncAccum += dt;
            if (_lightSyncAccum >= 0.10f)
            {
                _lightSyncAccum = 0f;
                SyncClientShieldLights();
            }
        }

        private void PruneStaleCaches(double now)
        {
            if (_personalAuraCache.Count > 0)
            {
                _staleIdsScratch.Clear();
                foreach (var kv in _personalAuraCache)
                {
                    if (now - kv.Value.LastUpdateTime > 5.0)
                    {
                        _staleIdsScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleIdsScratch.Count; i++)
                {
                    _personalAuraCache.Remove(_staleIdsScratch[i]);
                }
                _staleIdsScratch.Clear();
            }

            if (_bladeAnimStates.Count > 0)
            {
                _staleIdsScratch.Clear();
                foreach (var kv in _bladeAnimStates)
                {
                    if (now - kv.Value.LastSeenTime > 5.0)
                    {
                        _staleIdsScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleIdsScratch.Count; i++)
                {
                    _bladeAnimStates.Remove(_staleIdsScratch[i]);
                }
                _staleIdsScratch.Clear();
            }

            if (_bucklerAnimStates.Count > 0)
            {
                _staleIdsScratch.Clear();
                foreach (var kv in _bucklerAnimStates)
                {
                    if (now - kv.Value.LastSeenTime > 5.0)
                    {
                        _staleIdsScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleIdsScratch.Count; i++)
                {
                    _bucklerAnimStates.Remove(_staleIdsScratch[i]);
                }
                _staleIdsScratch.Clear();
            }

            if (_baseLightAlphas.Count > 0)
            {
                _activeSubShieldIdsScratch.Clear();
                var allTracked = ShieldStateStore.AllTrackedStates;
                for (int i = 0; i < allTracked.Count; i++)
                {
                    Item? it = allTracked[i]?.Item;
                    if (it != null && !it.Removed)
                    {
                        _activeSubShieldIdsScratch.Add(it.ID);
                    }
                }

                _staleLightKeysScratch.Clear();
                foreach (var kv in _baseLightAlphas)
                {
                    ushort itemId = (ushort)(kv.Key >> 8);
                    if (!_activeSubShieldIdsScratch.Contains(itemId))
                    {
                        _staleLightKeysScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleLightKeysScratch.Count; i++)
                {
                    _baseLightAlphas.Remove(_staleLightKeysScratch[i]);
                }
                _staleLightKeysScratch.Clear();
                _activeSubShieldIdsScratch.Clear();
            }

            if (_visualBarrelAngles.Count > 0)
            {
                _activeSubShieldIdsScratch.Clear();
                var subShields = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < subShields.Count; i++)
                {
                    Item? it = subShields[i]?.Item;
                    if (it != null && !it.Removed)
                    {
                        _activeSubShieldIdsScratch.Add(it.ID);
                    }
                }

                _staleIdsScratch.Clear();
                foreach (var kv in _visualBarrelAngles)
                {
                    if (!_activeSubShieldIdsScratch.Contains(kv.Key))
                    {
                        _staleIdsScratch.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _staleIdsScratch.Count; i++)
                {
                    _visualBarrelAngles.Remove(_staleIdsScratch[i]);
                }
                _staleIdsScratch.Clear();
                _activeSubShieldIdsScratch.Clear();
            }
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
                if (state.IsTurretAddon) { continue; }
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

                // Keep the emitter turret's glowing emissive LightSprite locked 1:1 with the slewing barrel pivot
                if (TryGetTurretBarrelSprite(item, out _, out _, out bool isLargeBarrel))
                {
                    var light = item.GetComponent<LightComponent>();
                    if (light != null)
                    {
                        float pivotSpriteY = isLargeBarrel ? LargeTurretBasePivotOffsetSpriteY : SmallTurretBasePivotOffsetSpriteY;
                        if (MathF.Abs(light.LightOffset.X) > 0.01f || MathF.Abs(light.LightOffset.Y - pivotSpriteY) > 0.01f)
                        {
                            light.LightOffset = new Vector2(0f, pivotSpriteY);
                        }
                        float desiredDrawRot = MathHelper.PiOver2 - visualDeg * ShieldMath.DegToRad;
                        bool lightFlippedY = ((light.Light?.LightSpriteEffect ?? item.SpriteEffects) & SpriteEffects.FlipVertically) != 0;
                        float lightTargetDrawRot = lightFlippedY ? (desiredDrawRot + MathHelper.Pi) : desiredDrawRot;
                        light.Rotation = lightTargetDrawRot - item.RotationRad;
                    }
                }
            }
        }

        private void SyncClientShieldLights()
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

                    // Never mutate vanilla/modded weapon turret muzzle/spotlight LightComponents;
                    // turret-mounted Bastion Shields render their own post-lighting additive emissive masks.
                    if (state.IsTurretAddon) { continue; }

                    if (state.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
                    {
                        bool isMounted = item.ParentInventory == null && item.Submarine != null && !ClientShieldDrawUtils.IsDetachedAttachable(item);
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

                    bool isAegisBuckler = state.ShieldDef.Identifier.Equals(
                        ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase);

                    if (isAegisBuckler)
                    {
                        Character? owner = state.OwnerCharacter ?? item.ParentInventory?.Owner as Character;
                        bool ownerAlive = owner != null && !owner.Removed && !owner.IsDead;
                        bool aimingNow = shouldBeOn && ownerAlive && IsDirectionalShieldAimProjecting(owner!, state);
                        float deployFrac = 0f;
                        if (_bucklerAnimStates.TryGetValue(item.ID, out BucklerAnimState bAnim))
                        {
                            deployFrac = EaseOutCubic(bAnim.DeployProgress);
                        }
                        else if (aimingNow)
                        {
                            deployFrac = 1f;
                        }

                        bool lightOn = shouldBeOn && ownerAlive && (aimingNow || deployFrac > 0.02f);
                        if (!lightOn)
                        {
                            ApplyLightComponents(item, shouldBeOn: false, Color.Transparent, 0f, 0f);
                            continue;
                        }

                        float bPct = state.NormalizedCharge;
                        bool bRecentHit = (now - state.LastHitTime) < 0.35;
                        Color bColor;
                        float bBaseAlpha;
                        float bBaseRange;
                        float bPulseFreq;
                        float bPulseAmt;
                        float bFlicker;
                        float bFlickerSpeed;

                        if (bPct < 0.15f)
                        {
                            bColor = new Color(224, 58, 68, 255);
                            bBaseAlpha = 155f;
                            bBaseRange = 165f;
                            bPulseFreq = 6.5f;
                            bPulseAmt = 0.65f;
                            bFlicker = 0.72f;
                            bFlickerSpeed = 6.5f;
                        }
                        else if (bPct < 0.40f)
                        {
                            float lt = (bPct - 0.15f) / 0.25f;
                            bColor = Color.Lerp(new Color(235, 142, 52, 255), new Color(78, 184, 212, 255), lt * 0.55f);
                            bBaseAlpha = 145f;
                            bBaseRange = 175f;
                            bPulseFreq = 3.2f;
                            bPulseAmt = 0.42f;
                            bFlicker = 0.55f;
                            bFlickerSpeed = 4.2f;
                        }
                        else if (state.OverchargeMode)
                        {
                            bColor = Color.Lerp(new Color(78, 184, 212, 255), new Color(180, 240, 250, 255), 0.35f);
                            bBaseAlpha = 160f;
                            bBaseRange = 200f;
                            bPulseFreq = 2.2f;
                            bPulseAmt = 0.26f;
                            bFlicker = 0.16f;
                            bFlickerSpeed = 2.0f;
                        }
                        else
                        {
                            bColor = new Color(78, 184, 212, 255);
                            bBaseAlpha = 135f;
                            bBaseRange = 185f;
                            bPulseFreq = 0.80f;
                            bPulseAmt = 0.14f;
                            bFlicker = 0.12f;
                            bFlickerSpeed = 1.6f;
                        }

                        if (bRecentHit)
                        {
                            bColor = Color.Lerp(bColor, new Color(208, 246, 252, 255), 0.60f);
                            bBaseAlpha = Math.Max(bBaseAlpha, 195f);
                            bBaseRange = 185f * 1.25f;
                            bPulseFreq = 8.0f;
                            bPulseAmt = 0.40f;
                            bFlicker = Math.Max(bFlicker, 0.40f);
                            bFlickerSpeed = Math.Max(bFlickerSpeed, 5.5f);
                        }

                        byte finalAlpha = (byte)Math.Clamp((int)MathF.Round(bBaseAlpha * deployFrac), 0, 255);
                        float finalRange = MathHelper.Lerp(110f, bBaseRange, deployFrac);
                        ApplyLightComponents(
                            item,
                            shouldBeOn: finalAlpha > 2,
                            new Color(bColor.R, bColor.G, bColor.B, finalAlpha),
                            bPulseFreq,
                            bPulseAmt,
                            flicker: bFlicker,
                            flickerSpeed: bFlickerSpeed,
                            rangeOverride: finalRange,
                            preserveXmlAlpha: false);
                        continue;
                    }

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
                        if (item.ParentInventory != null || ClientShieldDrawUtils.IsDetachedAttachable(item))
                        {
                            shouldBeOn = false;
                        }
                    }

                    float pct = state.NormalizedCharge;
                    bool recentHit = (now - state.LastHitTime) < 0.35;
                    HardlightPalette lightPal = ApplyBaroHardlightPalette(state, item.ID, now, applyWorldOpacity: false);
                    Color targetColor;
                    float pulseFreq;
                    float pulseAmt;
                    float alphaScale = 1.0f;
                    if (recentHit)
                    {
                        targetColor = Color.Lerp(lightPal.BodyPlasmaRgb, lightPal.CrestHotRgb, 0.65f);
                        pulseFreq = 8.0f;
                        pulseAmt = 0.45f;
                        alphaScale = 1.30f;
                    }
                    else if (pct < 0.15f)
                    {
                        targetColor = lightPal.BodyPlasmaRgb;
                        pulseFreq = 6.5f;
                        pulseAmt = 0.72f;
                        alphaScale = 1.12f;
                    }
                    else if (pct < 0.40f)
                    {
                        targetColor = lightPal.BodyPlasmaRgb;
                        pulseFreq = 3.2f;
                        pulseAmt = 0.42f;
                        alphaScale = 1.05f;
                    }
                    else if (state.OverchargeMode)
                    {
                        targetColor = Color.Lerp(lightPal.BodyPlasmaRgb, lightPal.CrestHotRgb, 0.32f);
                        pulseFreq = 2.4f;
                        pulseAmt = 0.28f;
                        alphaScale = 1.15f;
                    }
                    else
                    {
                        targetColor = lightPal.BodyPlasmaRgb;
                        pulseFreq = 0.65f;
                        pulseAmt = 0.15f;
                    }

                    ApplyLightComponents(
                        item,
                        shouldBeOn,
                        targetColor,
                        pulseFreq,
                        pulseAmt,
                        preserveXmlAlpha: true,
                        alphaScale: alphaScale);
                }
            }

            SyncProstheticWeaponLights();
        }

        private void SyncProstheticWeaponLights()
        {
            _activeProstheticScratch.Clear();

            var chars = Character.CharacterList;
            if (chars != null)
            {
                for (int i = 0; i < chars.Count; i++)
                {
                    Character? owner = chars[i];
                    if (owner == null || owner.Removed || owner.IsDead || !owner.IsHuman || owner.Inventory == null)
                    {
                        continue;
                    }

                    var inv = owner.Inventory;
                    Item? rightHand = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                    if (rightHand != null && !rightHand.Removed)
                    {
                        SyncHeldProstheticWeaponLight(owner, rightHand, isRightHand: true);
                    }

                    Item? leftHand = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                    if (leftHand != null && !leftHand.Removed && !ReferenceEquals(leftHand, rightHand))
                    {
                        SyncHeldProstheticWeaponLight(owner, leftHand, isRightHand: false);
                    }

                    Item? leftArm = inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
                    if (leftArm != null && !leftArm.Removed)
                    {
                        SyncEquippedProstheticArmLight(leftArm);
                    }

                    Item? rightArm = inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
                    if (rightArm != null && !rightArm.Removed && !ReferenceEquals(rightArm, leftArm))
                    {
                        SyncEquippedProstheticArmLight(rightArm);
                    }
                }
            }

            // Turn off lights on any previously lit prosthetic items that were dropped, stowed, unpowered, or orphaned
            if (_litProstheticItems.Count > 0)
            {
                _staleLitProsthetics.Clear();
                foreach (Item tracked in _litProstheticItems)
                {
                    if (tracked == null || tracked.Removed || !_activeProstheticScratch.Contains(tracked))
                    {
                        _staleLitProsthetics.Add(tracked!);
                    }
                }

                for (int i = 0; i < _staleLitProsthetics.Count; i++)
                {
                    Item stale = _staleLitProsthetics[i];
                    _litProstheticItems.Remove(stale);
                    if (stale != null && !stale.Removed)
                    {
                        bool isWeapon = ProstheticWeaponManager.IsBladeWeapon(stale) || ProstheticWeaponManager.IsArcEmitter(stale);
                        ApplyLightComponents(
                            stale,
                            shouldBeOn: false,
                            Color.Transparent,
                            pulseFreq: 0f,
                            pulseAmt: 0f,
                            setLightSpriteAlphaOverride: isWeapon,
                            lightSpriteAlphaOverride: null);
                    }
                }
                _staleLitProsthetics.Clear();
            }

            _activeProstheticScratch.Clear();
        }

        private void SyncHeldProstheticWeaponLight(Character owner, Item item, bool isRightHand)
        {
            bool isBladeWeapon = ProstheticWeaponManager.IsBladeWeapon(item);
            bool isArcEmitter = !isBladeWeapon && ProstheticWeaponManager.IsArcEmitter(item);
            if (!isBladeWeapon && !isArcEmitter) { return; }

            if (item.IsHidden ||
                !ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool hasPower, out var profile, out float condRatio) ||
                !hasPower)
            {
                return;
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

            if (isBladeWeapon)
            {
                float igniteAlpha = 1f;
                bool isSwinging = false;
                if (_bladeAnimStates.TryGetValue(item.ID, out var bladeAnim))
                {
                    igniteAlpha = EaseOutCubic(bladeAnim.IgnitionProgress);
                    isSwinging = bladeAnim.TipSpeedPxPerSec > 220f;
                }
                var melee = item.GetComponent<MeleeWeapon>();
                if (melee != null && (melee.Hitting || melee.hitPos > 0.05f))
                {
                    isSwinging = true;
                }
                bool isAiming = ShieldControlDispatcher.IsCharacterAiming(owner);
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
                shouldBeOn: true,
                targetColor,
                pulseFreq,
                pulseAmt,
                flicker,
                flickerSpeed,
                setLightSpriteAlphaOverride: true,
                lightSpriteAlphaOverride: lightSpriteAlphaOverride);
            _activeProstheticScratch.Add(item);
            _litProstheticItems.Add(item);
        }

        private void SyncEquippedProstheticArmLight(Item item)
        {
            bool isBladeArm = ProstheticWeaponManager.IsBladeArm(item);
            bool isArcArm = !isBladeArm && ProstheticWeaponManager.IsArcArm(item);
            if (!isBladeArm && !isArcArm) { return; }

            if (!ProstheticWeaponManager.TryGetParentArmFuelState(item, out bool isDeployed, out bool hasPower, out var profile) || !hasPower)
            {
                return;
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

            if (isBladeArm)
            {
                var armAgit = ProstheticWeaponManager.ComputeBladeAgitation(in profile, 1f, isAiming: false, isSwinging: false);
                flicker = armAgit.LightFlicker * (isDeployed ? 0.65f : 0.30f);
                flickerSpeed = armAgit.LightFlickerSpeed * (isDeployed ? 0.85f : 0.55f);
            }

            ApplyLightComponents(item, shouldBeOn: true, targetColor, pulseFreq, pulseAmt, flicker, flickerSpeed);
            _activeProstheticScratch.Add(item);
            _litProstheticItems.Add(item);
        }

        private void ApplyLightComponents(
            Item item,
            bool shouldBeOn,
            Color targetColor,
            float pulseFreq,
            float pulseAmt,
            float flicker = 0f,
            float flickerSpeed = 1f,
            float? rangeOverride = null,
            bool setLightSpriteAlphaOverride = false,
            float? lightSpriteAlphaOverride = null,
            bool preserveXmlAlpha = false,
            float alphaScale = 1f)
        {
            var components = item.Components;
            if (components == null) { return; }

            for (int i = 0; i < components.Count; i++)
            {
                // Preserve non-shield lights such as diving suit headlamps (powerconsumption > 0 or castshadows = true)
                if (components[i] is not LightComponent light || !PersonalShieldManager.IsShieldStatusLight(light))
                {
                    continue;
                }

                byte preservedAlpha = targetColor.A;
                if (preserveXmlAlpha)
                {
                    int key = (item.ID << 8) | (i & 0xFF);
                    if (!_baseLightAlphas.TryGetValue(key, out byte baseAlpha))
                    {
                        baseAlpha = light.LightColor.A > 0 ? light.LightColor.A : (byte)135;
                        _baseLightAlphas[key] = baseAlpha;
                    }
                    preservedAlpha = (byte)Math.Clamp((int)MathF.Round(baseAlpha * alphaScale), 1, 235);
                }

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
                light.LightColor = preserveXmlAlpha
                    ? new Color(targetColor.R, targetColor.G, targetColor.B, preservedAlpha)
                    : targetColor;
                light.PulseFrequency = pulseFreq;
                light.PulseAmount = pulseAmt;
                light.Flicker = flicker;
                light.FlickerSpeed = flickerSpeed;
            }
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

        internal static MethodInfo? FindTurretDrawMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Turret),
                nameof(Turret.Draw),
                new[] { typeof(SpriteBatch), typeof(bool), typeof(float), typeof(Color?) },
                preferredExactLength: 4);

        internal static void RegisterPatches(Harmony harmony)
        {
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(LightManager), nameof(LightManager.DebugDrawVertices), new[] { typeof(SpriteBatch) }),
                typeof(ShieldWorldRenderer),
                "ShieldWorldRenderer: Failed to locate LightManager.DebugDrawVertices(SpriteBatch).",
                postfix: nameof(LightManagerDebugDrawVerticesPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.Draw), new[] { typeof(SpriteBatch), typeof(Character), typeof(Camera) }),
                typeof(ShieldWorldRenderer),
                "ShieldWorldRenderer: Could not locate CharacterHUD.Draw(SpriteBatch, Character, Camera).",
                postfix: nameof(CharacterHudDrawPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                FindItemDrawMethod(),
                typeof(ShieldWorldRenderer),
                "ShieldWorldRenderer: Could not locate Item.Draw(SpriteBatch, bool, bool, Color?, float?, ...).",
                postfix: nameof(ItemDrawPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                FindTurretDrawMethod(),
                typeof(ShieldWorldRenderer),
                "ShieldWorldRenderer: Could not locate Turret.Draw(SpriteBatch, bool, float, Color?).",
                postfix: nameof(TurretDrawPostfix));
        }

        private float ResolveTurretSponsonHalfSpanTexPx(Turret turret, TurretAddonTier tier)
        {
            bool isLarge = tier == TurretAddonTier.Large;
            Identifier prefabId = turret.Item?.Prefab?.Identifier ?? Identifier.Empty;
            if (!prefabId.IsEmpty && _turretSponsonSpanCache.TryGetValue(prefabId, out float cached))
            {
                return cached;
            }

            float measuredWidth = 0f;
            if (turret.RailSprite != null && turret.RailSpriteSpin <= 0.001f)
            {
                measuredWidth = MathF.Max(measuredWidth, turret.RailSprite.size.X);
            }
            if (turret.BarrelSprite != null)
            {
                measuredWidth = MathF.Max(measuredWidth, turret.BarrelSprite.size.X);
            }

            float minSpan = isLarge ? 108f : 44f;
            float maxSpan = isLarge ? 162f : 84f;
            float fallbackSpan = isLarge ? 128f : 62f;
            float resolved = measuredWidth > 1f
                ? Math.Clamp(measuredWidth * 0.44f, minSpan, maxSpan)
                : fallbackSpan;

            if (!prefabId.IsEmpty)
            {
                _turretSponsonSpanCache[prefabId] = resolved;
            }
            return resolved;
        }

        private TurretAddonGeometry ComputeTurretAddonGeometry(Turret turret, TurretAddonTier tier)
        {
            bool isLarge = tier == TurretAddonTier.Large;
            float scale = turret.Item?.Scale ?? 0.5f;
            if (!float.IsFinite(scale) || scale <= 0.01f) { scale = 0.5f; }

            // Exact draw-space trunnion pivot incorporating rotation, scale, FlipX/Y, and Submarine.DrawPosition (NEVER recoil!)
            Vector2 pivotDraw = turret.GetDrawPos();
            float barrelRot = turret.BarrelRotation;
            Vector2 fwdDraw = new Vector2(MathF.Cos(barrelRot), MathF.Sin(barrelRot));
            Vector2 rightDraw = new Vector2(-fwdDraw.Y, fwdDraw.X);
            float drawRot = barrelRot + MathHelper.PiOver2;

            float halfSpanTexPx = ResolveTurretSponsonHalfSpanTexPx(turret, tier);
            float mountFwdTexPx = isLarge ? 18f : 12f;

            Vector2 mountCenter = pivotDraw + fwdDraw * (mountFwdTexPx * scale);
            Vector2 rightPos = mountCenter + rightDraw * (halfSpanTexPx * scale);
            Vector2 leftPos = mountCenter - rightDraw * (halfSpanTexPx * scale);

            float bracketX = isLarge ? AddonLargeBracketOriginX : AddonSmallBracketOriginX;
            float pivotY = isLarge ? AddonLargePivotOriginY : AddonSmallPivotOriginY;
            float tipX = isLarge ? AddonLargeTipCentroidX : AddonSmallTipCentroidX;
            float tipY = isLarge ? AddonLargeTipCentroidY : AddonSmallTipCentroidY;
            float tipFwdTexPx = pivotY - tipY;
            float tipOutTexPx = tipX - bracketX;

            Vector2 rightTip = rightPos + fwdDraw * (tipFwdTexPx * scale) + rightDraw * (tipOutTexPx * scale);
            Vector2 leftTip = leftPos + fwdDraw * (tipFwdTexPx * scale) - rightDraw * (tipOutTexPx * scale);

            return new TurretAddonGeometry(
                pivotDraw,
                fwdDraw,
                rightDraw,
                leftPos,
                rightPos,
                leftTip,
                rightTip,
                drawRot,
                scale,
                isLarge);
        }

        private static void ResolveTurretAddonSpriteOrigins(
            bool isLarge,
            out Rectangle sponsonRect,
            out Vector2 rightSponsonOrigin,
            out Vector2 leftSponsonOrigin,
            out Rectangle hubRect,
            out Vector2 hubOrigin)
        {
            sponsonRect = isLarge ? RectAddonSponsonLarge : RectAddonSponsonSmall;
            hubRect = isLarge ? RectAddonHubLarge : RectAddonHubSmall;

            // Sponson is authored pointing straight UP with the bolted mounting bracket along the LEFT edge.
            float bracketX = isLarge ? AddonLargeBracketOriginX : AddonSmallBracketOriginX;
            float pivotY = isLarge ? AddonLargePivotOriginY : AddonSmallPivotOriginY;
            rightSponsonOrigin = new Vector2(bracketX, pivotY);
            // MonoGame FlipHorizontally mirrors around texture X -> invert origin.X so the mirrored bracket bolts flush on the left flank!
            leftSponsonOrigin = new Vector2(sponsonRect.Width - bracketX, pivotY);
            hubOrigin = new Vector2(hubRect.Width * 0.5f, hubRect.Height * 0.5f);
        }

        // ---- Harmony Postfix: Turret.Draw (Pass A: Scene-Lit Bolted Bastion Shield Sponsons & Trunnion Hub) ----

        private static void TurretDrawPostfix(
            Turret __instance,
            SpriteBatch spriteBatch,
            bool editing,
            float itemDepth,
            Color? overrideColor)
        {
            var inst = Instance;
            if (inst == null || __instance == null || spriteBatch == null) { return; }

            Item? item = __instance.Item;
            if (item == null || item.Removed || !item.Visible || item.ParentInventory != null) { return; }
            if (!editing && item.IsHidden) { return; }

            TurretAddonTier tier = ShieldStateStore.GetTurretAddonTier(item);
            if (tier == TurretAddonTier.None) { return; }

            inst.EnsureTexturesLoaded();
            Texture2D? atlasTex = inst._turretAtlasTexture;
            if (atlasTex == null || atlasTex.IsDisposed) { return; }

            try
            {
                TurretAddonGeometry geom = inst.ComputeTurretAddonGeometry(__instance, tier);
                ResolveTurretAddonSpriteOrigins(
                    geom.IsLarge,
                    out Rectangle sponsonRect,
                    out Vector2 rightSponsonOrigin,
                    out Vector2 leftSponsonOrigin,
                    out Rectangle hubRect,
                    out Vector2 hubOrigin);

                Color drawColor = overrideColor ?? item.SpriteColor;
                if (editing && SubEditorScreen.TransparentWiringMode && SubEditorScreen.IsWiringMode())
                {
                    drawColor *= 0.15f;
                }

                float baseDepth = itemDepth >= 0f ? itemDepth : item.GetDrawDepth();
                float sponsonDepth = Math.Clamp(baseDepth + 0.0015f, 0.001f, 0.999f);
                float hubDepth = Math.Clamp(baseDepth - 0.0004f, 0.001f, 0.999f);

                // Left & Right mirrored emitter sponsons flanking the barrel/rail (behind base dome rim)
                spriteBatch.Draw(
                    atlasTex,
                    geom.RightPosDraw,
                    sponsonRect,
                    drawColor,
                    geom.DrawRot,
                    rightSponsonOrigin,
                    geom.Scale,
                    SpriteEffects.None,
                    sponsonDepth);

                spriteBatch.Draw(
                    atlasTex,
                    geom.LeftPosDraw,
                    sponsonRect,
                    drawColor,
                    geom.DrawRot,
                    leftSponsonOrigin,
                    geom.Scale,
                    SpriteEffects.FlipHorizontally,
                    sponsonDepth);

                // Center bolted trunnion clamp hub cap (in front of turret base)
                spriteBatch.Draw(
                    atlasTex,
                    geom.PivotDraw,
                    hubRect,
                    drawColor,
                    geom.DrawRot,
                    hubOrigin,
                    geom.Scale,
                    SpriteEffects.None,
                    hubDepth);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(
                    "ShieldWorldRenderer.TurretDraw",
                    $"ShieldWorldRenderer.TurretDrawPostfix error on {item.Prefab?.Identifier}",
                    ex);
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
                if (!editing &&
                    !__instance.IsHidden &&
                    __instance.ParentInventory is CharacterInventory &&
                    Screen.Selected == GameMain.GameScreen)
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
            if (!TryGetTurretBarrelSprite(__instance, out Rectangle barrelRect, out Vector2 barrelOrigin, out bool isLargeBarrel))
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
            Vector2 barrelPivotDraw = WorldToDraw(GetTurretBarrelPivotWorldPos(__instance, isLargeBarrel));

            spriteBatch.Draw(
                turretTex,
                barrelPivotDraw,
                barrelRect,
                drawColor,
                drawRot,
                barrelOrigin,
                __instance.Scale,
                SpriteEffects.None,
                barrelDepth);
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
            // Deferred, NonPremultiplied, LinearWrap, DepthStencilState.None, null (CullCounterClockwise), null, cam.Transform
            double now = Timing.TotalTime;
            bool endedOuter = false;
            bool restoredOuter = false;
            bool hasDarkCore = false;
            inst._darkCoreHandsScratch.Clear();
            inst._bucklerUnderlayScratch.Clear();
            inst._frameSubOperationalScratch.Clear();
            inst._framePersonal360Scratch.Clear();

            // Pass 0: Draw smoked dark-slate contrast under-veils for ALL operational shields
            // (Submarine 360/Focus/Turrets, Breach-Seals, Sanctuary Domes, Buckler, Prosthetic & Personal 360°)
            // inside the existing NonPremultiplied batch BEFORE ending it (0 extra flushes, CW-winding guarded).
            try
            {
                inst.DrawSubmarineUnderVeils(spriteBatch, cam, now);
                inst.DrawBreachSealUnderVeils(spriteBatch, cam, now);
                inst.DrawSanctuaryDomeUnderVeils(spriteBatch, cam, now);
                inst.DrawPersonalUnderVeils(spriteBatch, cam, now);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError("ShieldWorldRenderer.UnderVeilPass", "ShieldWorldRenderer.UnderVeilPass error", ex);
            }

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
                inst.DrawTurretAddonEmissives(spriteBatch, cam, now);
                inst.DrawPeriscopeTurretStops(spriteBatch, cam);
                inst.DrawExteriorRetrofitPlacementPreview(spriteBatch, cam, now);
                inst.DrawBreachSeals(spriteBatch, cam, now);
                inst.DrawSanctuaryDomes(spriteBatch, cam, now);
                hasDarkCore |= inst.DrawPersonalShieldsAndProstheticWeapons(spriteBatch, cam, now);
                inst.DrawRipplesAndDischarges(spriteBatch, cam, now);
                hasDarkCore |= inst.DrawCyberWeaponVfx(spriteBatch, cam);
                hasDarkCore |= inst.DrawBladeEmbers(spriteBatch, cam);

                spriteBatch.End();
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError("ShieldWorldRenderer.PostLightingPass", "ShieldWorldRenderer.PostLightingPass error", ex);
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
                        ClientShieldDrawUtils.LogThrottledClientError("ShieldWorldRenderer.RestoreBatch", "ShieldWorldRenderer failed to restore SpriteBatch", ex);
                    }
                }
            }

            // Render alpha-blended opaque obsidian-black inner cores for Thorium dark-core blades,
            // emitters, slashes, and lightning bolts straight inside the restored NonPremultiplied batch
            // so the black core is never washed out by the additive silver outer halo (zero extra flush).
            try
            {
                if (restoredOuter && hasDarkCore)
                {
                    inst.DrawDarkCoreOverlays(spriteBatch, cam, now);
                }
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError("ShieldWorldRenderer.DarkCorePass", "ShieldWorldRenderer.DarkCorePass error", ex);
            }
            finally
            {
                inst._darkCoreHandsScratch.Clear();
                inst._bucklerUnderlayScratch.Clear();
                inst._frameSubOperationalScratch.Clear();
                inst._framePersonal360Scratch.Clear();
            }
        }

        // ---- Harmony Postfix: CharacterHUD.Draw (Crimson Screen-Edge Break Flash) ----

        private static void CharacterHudDrawPostfix(SpriteBatch spriteBatch, Character character)
        {
            var inst = Instance;
            if (inst == null || spriteBatch == null || inst._screenBreakFlashTimer <= 0f) { return; }
            if (GUI.DisableHUD) { return; }
            if (!ReferenceEquals(character, Character.Controlled)) { return; }
            if (GUI.WhiteTexture == null) { return; }

            float intensitySetting = Math.Clamp(ShieldDefinitions.Settings.ScreenBreakFlashIntensity, 0f, 1f);
            if (intensitySetting <= 0.005f) { return; }

            float norm = Math.Clamp(inst._screenBreakFlashTimer / Math.Max(0.01f, inst._screenBreakFlashDuration), 0f, 1f);
            float alpha = norm * norm * 0.42f * inst._screenBreakFlashStrength * intensitySetting;
            if (alpha <= 0.005f) { return; }

            int w = GameMain.GraphicsWidth;
            int h = GameMain.GraphicsHeight;
            if (w <= 0 || h <= 0) { return; }

            Color baseCol = inst._screenBreakFlashIsEmp
                ? GetEmpTint()
                : GetCollapseTint();

            var screenRect = new Rectangle(0, 0, w, h);
            // Layered soft edge vignette (outer dense strip + wider subtle inner bleed)
            ClientShieldDrawUtils.DrawRectBorder(spriteBatch, screenRect, baseCol * alpha, Math.Max(14, Math.Min(w, h) / 48));
            ClientShieldDrawUtils.DrawRectBorder(spriteBatch, screenRect, baseCol * (alpha * 0.35f), Math.Max(34, Math.Min(w, h) / 18));
        }

        // ---- Texture Loading & Cleanup ----

        private void EnsureTexturesLoaded()
        {
            bool hexReady = _hexGridTexture is { IsDisposed: false };
            bool fieldReady = _hardlightFieldTexture is { IsDisposed: false };
            bool atlasReady = _uiAtlasTexture is { IsDisposed: false };
            bool turretAtlasReady = _turretAtlasTexture is { IsDisposed: false };
            if (hexReady && fieldReady && atlasReady && turretAtlasReady) { return; }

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

                if (!fieldReady)
                {
                    string fieldPath = Path.Combine(modDir, "Content", "Textures", "hardlight_field.png");
                    if (File.Exists(fieldPath))
                    {
                        _hardlightFieldTexture = TextureLoader.FromFile(fieldPath, compress: false, mipmap: false);
                    }
                    else
                    {
                        AegisShieldsMod.LogWarning($"ShieldWorldRenderer: Missing texture at {fieldPath}");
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

                if (!turretAtlasReady)
                {
                    string turretAtlasPath = Path.Combine(modDir, "Content", "Textures", "SubShieldTurrets.png");
                    if (File.Exists(turretAtlasPath))
                    {
                        _turretAtlasTexture = TextureLoader.FromFile(turretAtlasPath, compress: false, mipmap: false);
                    }
                    else
                    {
                        AegisShieldsMod.LogWarning($"ShieldWorldRenderer: Missing texture at {turretAtlasPath}");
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
                if (_hardlightFieldTexture != null && !_hardlightFieldTexture.IsDisposed)
                {
                    _hardlightFieldTexture.Dispose();
                }
            }
            catch { }
            _hardlightFieldTexture = null;

            try
            {
                if (_uiAtlasTexture != null && !_uiAtlasTexture.IsDisposed)
                {
                    _uiAtlasTexture.Dispose();
                }
            }
            catch { }
            _uiAtlasTexture = null;

            try
            {
                if (_turretAtlasTexture != null && !_turretAtlasTexture.IsDisposed)
                {
                    _turretAtlasTexture.Dispose();
                }
            }
            catch { }
            _turretAtlasTexture = null;
            _nextTextureRetryTime = 0.0;
        }
    }
}

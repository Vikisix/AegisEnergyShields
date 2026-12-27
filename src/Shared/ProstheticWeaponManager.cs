using System;
using System.Collections.Generic;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Authoritative shared module managing the two Aegis cybernetic weapon prosthetics:
    /// <list type="bullet">
    ///   <item><description>Hardlight Energy Blade Arm (<c>aegis_blade_arm</c> + child <c>aegis_energy_blade</c>): fuel-rod powered plasma edge with per-rod scaling/colors, anti-tunneling swept arc detection, shield-disruption EMP bonus, alien-device cutting, and unpowered weak fallback.</description></item>
    ///   <item><description>Anti-Alien Arc/EMP Disruptor Arm (<c>aegis_arc_arm</c> + child <c>aegis_arc_emitter</c>): fuel-rod powered 650 px multi-sub hitscan arc raycast with anti-alien/machine overload, ruin device neutralization, hostile shield interception, and team-safe 2-hop chain-arc.</description></item>
    /// </list>
    /// Automatically discovered and managed by <see cref="AegisShieldsMod"/> via <see cref="IAegisSharedModule"/>.
    /// </summary>
    public sealed class ProstheticWeaponManager : IAegisSharedModule
    {
        public static ProstheticWeaponManager? Instance { get; private set; }

        // Prefab / Tag / Affliction Identifiers
        private static readonly Identifier IdBladeArm = new Identifier(ShieldDefinitions.IdAegisBladeArm);
        private static readonly Identifier IdEnergyBlade = new Identifier(ShieldDefinitions.IdAegisEnergyBlade);
        private static readonly Identifier IdArcArm = new Identifier(ShieldDefinitions.IdAegisArcArm);
        private static readonly Identifier IdArcEmitter = new Identifier(ShieldDefinitions.IdAegisArcEmitter);

        private static readonly Identifier TagReactorFuel = new Identifier("reactorfuel");
        private static readonly Identifier IdUraniumRod = new Identifier("fuelrod");
        private static readonly Identifier IdThoriumRod = new Identifier("thoriumfuelrod");
        private static readonly Identifier IdFulguriumRod = new Identifier("fulguriumfuelrod");
        private static readonly Identifier IdVolatileFulguriumRod = new Identifier("fulguriumfuelrodvolatile");
        private static readonly Identifier TagAlien = new Identifier("alien");
        private static readonly Identifier TagAlienArtifact = new Identifier("alienartifact");
        private static readonly Identifier TagSmallAlienArtifact = new Identifier("smallalienartifact");

        private static readonly Identifier AffIdBurn = new Identifier("burn");
        private static readonly Identifier AffIdLacerations = new Identifier("lacerations");
        private static readonly Identifier AffIdElectricShock = new Identifier("electricshock");
        private static readonly Identifier AffIdInternalDamage = new Identifier("internaldamage");
        private static readonly Identifier AffIdEmp = new Identifier("emp");
        private static readonly Identifier IdQualityLevel = new Identifier("QualityLevel");
        private static readonly Func<Item?, bool> IsFuelRodFilter = IsFuelRod;

        // Energy Blade balance & anti-tunneling sweep geometry constants
        public const float BladeBatteryCostStd = 4.5f;
        public const float BladeBatteryCostFulgurium = 3.51f; // BladeBatteryCostStd * 0.78f (Fulgurium fuel rod)
        public const float BladeBaseBurn = 14f;
        public const float BladeBaseLacerations = 6f;
        public const float BladeEmpStd = 16f;
        public const float BladeEmpFulgurium = 22f;
        public const float BladePenetrationStd = 0.20f;
        public const float BladePenetrationFulgurium = 0.35f;
        public const float BladeItemBonusStd = 14f;
        public const float BladeItemBonusFulgurium = 20f;
        public const float BladeFulguriumDamageMult = 1.25f;

        public const float BladeSweepHiltOffsetPx = -28f;
        public const float BladeSweepTipOffsetPx = 36f;
        public const float BladeSweepEdgeRadiusPx = 16f;

        // Arc Disruptor balance constants
        public const float ArcBatteryCostStd = 10.0f;
        public const float ArcBatteryCostFulgurium = 7.80f; // ArcBatteryCostStd * 0.78f (Fulgurium fuel rod)
        public const float ArcMaxRangePx = 650f;
        public const float ArcChainRangePx = 220f;
        public const int ArcMaxChainHops = 2;
        public const float ArcChainHop1Falloff = 0.65f;
        public const float ArcChainHop2Falloff = 0.45f;

        public const float ArcBaseShock = 14f;
        public const float ArcBaseBurn = 14f;
        public const float ArcBaseStun = 0.35f;
        public const float ArcBaseEmp = 15f;
        public const float ArcFulguriumDamageMult = 1.25f;

        public const float ArcPartialOverloadMult = 1.50f;
        public const float ArcPartialOverloadInternalScale = 0.50f;
        public const float ArcPartialOverloadEmpScale = 0.50f;
        public const float ArcOverloadMultStd = 2.35f;
        public const float ArcOverloadMultFulgurium = 2.50f;
        public const float ArcOverloadInternalStd = 22f;
        public const float ArcOverloadInternalFulgurium = 28f;
        public const float ArcOverloadEmpStd = 45f;
        public const float ArcOverloadEmpFulgurium = 55f;

        public const float ArcDeviceDamagePrimary = 40f;
        public const float ArcDeviceDamageChain = 25f;
        public const float ArcAlienGeneratorChargeDrainFraction = 0.35f;
        public const float ArcShieldHitRawStd = 44f;
        public const float ArcShieldHitRawFulgurium = 56f;

        // Canonical VFX palette (legacy constants retained for compatibility; rod profiles drive live colors)
        public static readonly Color BladeColorStd = new Color(110, 245, 255, 255);
        public static readonly Color BladeColorFulgurium = new Color(255, 232, 140, 255);
        public static readonly Color ArcColorStd = new Color(138, 196, 255, 255);
        public static readonly Color ArcColorOverload = new Color(196, 128, 255, 255);
        public static readonly Color ArcColorFulgurium = new Color(255, 224, 120, 255);

        private static readonly Category ArcRayCollisionCategories =
            Category.Cat1 | Category.Cat2 | Category.Cat6 | Category.Cat7 | Category.Cat8 | Category.Cat10;

        private static readonly Category CollisionWallOrLevel =
            Physics.CollisionWall | Physics.CollisionLevel;

        /// <summary>Reactor fuel rod classification driving prosthetic weapon damage, endurance, and color palette.</summary>
        public enum FuelRodKind : byte
        {
            None = 0,
            Uranium = 1,
            Thorium = 2,
            Fulgurium = 3,
            VolatileFulgurium = 4,
            Generic = 5
        }

        /// <summary>
        /// Anti-Alien Arc Disruptor overload tier classification:
        /// restricts full 2.35–2.65x overload to true machines/ancient aliens while granting a partial
        /// 1.50x overload to biological EMP-vulnerable targets (e.g. Home &amp; Harbor DLC Cyborgs).
        /// </summary>
        public enum ArcTargetOverloadKind : byte
        {
            None = 0,
            PartialEmpVulnerable = 1,
            FullAlienOrMachine = 2
        }

        /// <summary>
        /// Locked immutable combat scaling and color profile for a reactor fuel rod inserted into
        /// <c>aegis_energy_blade</c> or <c>aegis_arc_emitter</c>.
        /// </summary>
        public readonly struct FuelRodProfile
        {
            public FuelRodKind Kind { get; }
            public bool IsPowered { get; }
            public bool IsFulgurium { get; }
            public bool IsDarkCore { get; }
            public float DamageMult { get; }
            public float DrainMult { get; }
            public float BladeEmp { get; }
            public float BladePenetration { get; }
            public float BladeItemBonus { get; }
            public float ArcOverloadMult { get; }
            public float ArcOverloadInternal { get; }
            public float ArcOverloadEmp { get; }
            public float ArcShieldHitRaw { get; }
            public Color PrimaryColor { get; }
            public Color EdgeColor { get; }
            public Color CoreColor { get; }
            public Color LightColor { get; }
            public float Instability { get; }

            public FuelRodProfile(
                FuelRodKind kind,
                bool isPowered,
                bool isFulgurium,
                bool isDarkCore,
                float damageMult,
                float drainMult,
                float bladeEmp,
                float bladePenetration,
                float bladeItemBonus,
                float arcOverloadMult,
                float arcOverloadInternal,
                float arcOverloadEmp,
                float arcShieldHitRaw,
                Color primaryColor,
                Color edgeColor,
                Color coreColor,
                Color lightColor,
                float instability = 0f)
            {
                Kind = kind;
                IsPowered = isPowered;
                IsFulgurium = isFulgurium;
                IsDarkCore = isDarkCore;
                DamageMult = damageMult;
                DrainMult = drainMult;
                BladeEmp = bladeEmp;
                BladePenetration = bladePenetration;
                BladeItemBonus = bladeItemBonus;
                ArcOverloadMult = arcOverloadMult;
                ArcOverloadInternal = arcOverloadInternal;
                ArcOverloadEmp = arcOverloadEmp;
                ArcShieldHitRaw = arcShieldHitRaw;
                PrimaryColor = primaryColor;
                EdgeColor = edgeColor;
                CoreColor = coreColor;
                LightColor = lightColor;
                Instability = instability;
            }
        }

        /// <summary>
        /// Pure deterministic animation &amp; instability parameters for the Hardlight Energy Blade,
        /// driven by inserted reactor fuel rod instability, remaining rod condition, aiming, and swinging.
        /// </summary>
        public readonly struct BladeAgitationState
        {
            public float EffectiveInstability { get; }
            public float WaveSpeedHz { get; }
            public float JitterAmpPx { get; }
            public float SparkRatePerSec { get; }
            public float SputterFactor { get; }
            public float CollarVentIntensity { get; }
            public float TendrilChance { get; }
            public float LightFlicker { get; }
            public float LightFlickerSpeed { get; }

            public BladeAgitationState(
                float effectiveInstability,
                float waveSpeedHz,
                float jitterAmpPx,
                float sparkRatePerSec,
                float sputterFactor,
                float collarVentIntensity,
                float tendrilChance,
                float lightFlicker,
                float lightFlickerSpeed)
            {
                EffectiveInstability = effectiveInstability;
                WaveSpeedHz = waveSpeedHz;
                JitterAmpPx = jitterAmpPx;
                SparkRatePerSec = sparkRatePerSec;
                SputterFactor = sputterFactor;
                CollarVentIntensity = collarVentIntensity;
                TendrilChance = tendrilChance;
                LightFlicker = lightFlicker;
                LightFlickerSpeed = lightFlickerSpeed;
            }
        }

        public static readonly FuelRodProfile ProfileNone = new FuelRodProfile(
            kind: FuelRodKind.None,
            isPowered: false,
            isFulgurium: false,
            isDarkCore: false,
            damageMult: 0f,
            drainMult: 0f,
            bladeEmp: 0f,
            bladePenetration: 0f,
            bladeItemBonus: 0f,
            arcOverloadMult: 1f,
            arcOverloadInternal: 0f,
            arcOverloadEmp: 0f,
            arcShieldHitRaw: 0f,
            primaryColor: Color.Transparent,
            edgeColor: Color.Transparent,
            coreColor: Color.Transparent,
            lightColor: Color.Transparent,
            instability: 0.00f);

        public static readonly FuelRodProfile ProfileUranium = new FuelRodProfile(
            kind: FuelRodKind.Uranium,
            isPowered: true,
            isFulgurium: false,
            isDarkCore: false,
            damageMult: 1.00f,
            drainMult: 1.00f,
            bladeEmp: 16f,
            bladePenetration: 0.20f,
            bladeItemBonus: 14f,
            arcOverloadMult: 2.35f,
            arcOverloadInternal: 22f,
            arcOverloadEmp: 45f,
            arcShieldHitRaw: 44f,
            primaryColor: new Color(82, 255, 122, 255),
            edgeColor: new Color(184, 255, 202, 255),
            coreColor: new Color(232, 255, 240, 255),
            lightColor: new Color(82, 255, 122, 160),
            instability: 0.28f);

        public static readonly FuelRodProfile ProfileThorium = new FuelRodProfile(
            kind: FuelRodKind.Thorium,
            isPowered: true,
            isFulgurium: false,
            isDarkCore: true,
            damageMult: 1.12f,
            drainMult: 0.85f,
            bladeEmp: 18f,
            bladePenetration: 0.25f,
            bladeItemBonus: 16f,
            arcOverloadMult: 2.42f,
            arcOverloadInternal: 24f,
            arcOverloadEmp: 48f,
            arcShieldHitRaw: 48f,
            primaryColor: new Color(20, 24, 30, 255),
            edgeColor: new Color(200, 212, 224, 255),
            coreColor: new Color(11, 14, 18, 255),
            lightColor: new Color(196, 210, 226, 145),
            instability: 0.48f);

        public static readonly FuelRodProfile ProfileFulgurium = new FuelRodProfile(
            kind: FuelRodKind.Fulgurium,
            isPowered: true,
            isFulgurium: true,
            isDarkCore: false,
            damageMult: 1.25f,
            drainMult: 0.78f,
            bladeEmp: 22f,
            bladePenetration: 0.35f,
            bladeItemBonus: 20f,
            arcOverloadMult: 2.50f,
            arcOverloadInternal: 28f,
            arcOverloadEmp: 55f,
            arcShieldHitRaw: 56f,
            primaryColor: new Color(255, 122, 26, 255),
            edgeColor: new Color(255, 210, 128, 255),
            coreColor: new Color(255, 240, 204, 255),
            lightColor: new Color(255, 122, 26, 170),
            instability: 0.72f);

        public static readonly FuelRodProfile ProfileVolatileFulgurium = new FuelRodProfile(
            kind: FuelRodKind.VolatileFulgurium,
            isPowered: true,
            isFulgurium: true,
            isDarkCore: false,
            damageMult: 1.38f,
            drainMult: 0.72f,
            bladeEmp: 28f,
            bladePenetration: 0.40f,
            bladeItemBonus: 24f,
            arcOverloadMult: 2.65f,
            arcOverloadInternal: 34f,
            arcOverloadEmp: 65f,
            arcShieldHitRaw: 64f,
            primaryColor: new Color(255, 53, 32, 255),
            edgeColor: new Color(255, 158, 102, 255),
            coreColor: new Color(255, 228, 196, 255),
            lightColor: new Color(255, 58, 34, 175),
            instability: 1.00f);

        public static readonly FuelRodProfile ProfileGeneric = new FuelRodProfile(
            kind: FuelRodKind.Generic,
            isPowered: true,
            isFulgurium: false,
            isDarkCore: false,
            damageMult: 1.00f,
            drainMult: 1.00f,
            bladeEmp: 16f,
            bladePenetration: 0.20f,
            bladeItemBonus: 14f,
            arcOverloadMult: 2.35f,
            arcOverloadInternal: 22f,
            arcOverloadEmp: 45f,
            arcShieldHitRaw: 44f,
            primaryColor: new Color(110, 245, 255, 255),
            edgeColor: new Color(184, 250, 255, 255),
            coreColor: new Color(232, 253, 255, 255),
            lightColor: new Color(110, 245, 255, 155),
            instability: 0.15f);

        /// <summary>Pure computed stats for a single Energy Blade melee strike.</summary>
        public readonly struct BladeStrikeParams
        {
            public bool IsPowered { get; }
            public float BatteryCost { get; }
            public float BurnDamage { get; }
            public float LacerationDamage { get; }
            public float EmpDamage { get; }
            public float Penetration { get; }
            public float ItemDamageBonus { get; }

            public BladeStrikeParams(
                bool isPowered,
                float batteryCost,
                float burnDamage,
                float lacerationDamage,
                float empDamage,
                float penetration,
                float itemDamageBonus)
            {
                IsPowered = isPowered;
                BatteryCost = batteryCost;
                BurnDamage = burnDamage;
                LacerationDamage = lacerationDamage;
                EmpDamage = empDamage;
                Penetration = penetration;
                ItemDamageBonus = itemDamageBonus;
            }
        }

        /// <summary>Pure computed stats for a single Arc Disruptor hit (primary or chain hop).</summary>
        public readonly struct ArcDamageParams
        {
            public float BatteryCost { get; }
            public float OverloadMultiplier { get; }
            public float ElectricShock { get; }
            public float Burn { get; }
            public float InternalDamage { get; }
            public float Stun { get; }
            public float Emp { get; }
            public float DeviceDamage { get; }

            public ArcDamageParams(
                float batteryCost,
                float overloadMultiplier,
                float electricShock,
                float burn,
                float internalDamage,
                float stun,
                float emp,
                float deviceDamage)
            {
                BatteryCost = batteryCost;
                OverloadMultiplier = overloadMultiplier;
                ElectricShock = electricShock;
                Burn = burn;
                InternalDamage = internalDamage;
                Stun = stun;
                Emp = emp;
                DeviceDamage = deviceDamage;
            }
        }

        /// <summary>Candidate target record fed into the deterministic chain-arc selector.</summary>
        public readonly struct ArcChainCandidate
        {
            public uint EntityKey { get; }
            public Vector2 WorldPos { get; }
            public int Priority { get; } // 0 = Alien/Machine char, 1 = Hostile Alien Device, 2 = Other hostile char

            public ArcChainCandidate(uint entityKey, Vector2 worldPos, int priority)
            {
                EntityKey = entityKey;
                WorldPos = worldPos;
                Priority = priority;
            }
        }

        /// <summary>Selected chain-arc hop output with exact falloff multiplier.</summary>
        public readonly struct ArcChainSelection
        {
            public uint EntityKey { get; }
            public Vector2 WorldPos { get; }
            public int Priority { get; }
            public float FalloffMultiplier { get; }

            public ArcChainSelection(uint entityKey, Vector2 worldPos, int priority, float falloffMultiplier)
            {
                EntityKey = entityKey;
                WorldPos = worldPos;
                Priority = priority;
                FalloffMultiplier = falloffMultiplier;
            }
        }

        private struct RayHitRecord
        {
            public Fixture Fixture;
            public Vector2 WorldPos;
            public float Fraction;
        }

        private struct BladeSwingPrevState
        {
            public Vector2 HiltWorld;
            public Vector2 TipWorld;
        }

        private readonly List<Affliction> _scratchAfflictions = new List<Affliction>(6);
        private readonly List<RayHitRecord> _scratchRayHits = new List<RayHitRecord>(32);
        private readonly HashSet<Body> _scratchIgnoredBodies = new HashSet<Body>();
        private readonly List<ArcChainCandidate> _scratchCandidates = new List<ArcChainCandidate>(32);
        private readonly List<ArcChainSelection> _scratchSelectedHops = new List<ArcChainSelection>(ArcMaxChainHops);
        private readonly Dictionary<uint, Character> _scratchCharLookup = new Dictionary<uint, Character>(32);
        private readonly Dictionary<uint, Item> _scratchItemLookup = new Dictionary<uint, Item>(32);
        private readonly Dictionary<ushort, BladeSwingPrevState> _prevBladeSwingByItemId = new Dictionary<ushort, BladeSwingPrevState>(8);
        private readonly Random _arcSpreadRng = new Random();
        private readonly Func<Fixture, Vector2, Vector2, float, float> _arcRayCallback;
        private Item? _activeRayEmitter;
        private Character? _activeRayUser;
        private Submarine? _activeRaySub;
        private float _qualitySyncAccum;
        private float _clientQualitySyncAccum;

        public ProstheticWeaponManager()
        {
            _arcRayCallback = OnArcRayHit;
        }

        public void Initialize(Harmony harmony)
        {
            Instance = this;
            _qualitySyncAccum = 0f;
            _clientQualitySyncAccum = 0f;
            ShieldEventHub.OnRoundStarted += ClearScratchBuffers;
            ShieldEventHub.OnRoundEnded += ClearScratchBuffers;
            ShieldEventHub.OnServerTick += OnServerTick;
            ShieldEventHub.OnClientTick += OnClientTick;
        }

        public void OnLoadCompleted()
        {
        }

        public void OnWorldUnload()
        {
            ClearScratchBuffers();
        }

        public void Stop()
        {
            ShieldEventHub.OnRoundStarted -= ClearScratchBuffers;
            ShieldEventHub.OnRoundEnded -= ClearScratchBuffers;
            ShieldEventHub.OnServerTick -= OnServerTick;
            ShieldEventHub.OnClientTick -= OnClientTick;
            ClearScratchBuffers();
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        internal static void ClearRuntimeCaches()
        {
            Instance?.ClearScratchBuffers();
        }

        private void OnServerTick(float dt)
        {
            if (!AegisShieldsMod.IsAuthoritative || !float.IsFinite(dt) || dt <= 0f) { return; }

            _qualitySyncAccum += dt;
            if (_qualitySyncAccum < 0.5f) { return; }
            _qualitySyncAccum = 0f;

            SyncAllEquippedProstheticWeaponQuality();
        }

        private void OnClientTick(float dt)
        {
            // In Singleplayer or Listen-Server Host, OnServerTick already mirrors parent -> child quality.
            // On Multiplayer Clients, Item.Quality is not IServerSerializable after SpawnWithId, so mirror locally.
            if (AegisShieldsMod.IsAuthoritative || !float.IsFinite(dt) || dt <= 0f) { return; }

            _clientQualitySyncAccum += dt;
            if (_clientQualitySyncAccum < 0.5f) { return; }
            _clientQualitySyncAccum = 0f;

            SyncAllEquippedProstheticWeaponQuality();
        }

        private static void SyncAllEquippedProstheticWeaponQuality()
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.IsHuman || c.Inventory == null) { continue; }

                Item? leftArm = c.Inventory.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
                if (IsBladeArm(leftArm) || IsArcArm(leftArm))
                {
                    SyncArmChildQuality(leftArm);
                }

                Item? rightArm = c.Inventory.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
                if (IsBladeArm(rightArm) || IsArcArm(rightArm))
                {
                    SyncArmChildQuality(rightArm);
                }
            }
        }

        private void ClearScratchBuffers()
        {
            _scratchAfflictions.Clear();
            _scratchRayHits.Clear();
            _scratchIgnoredBodies.Clear();
            _scratchCandidates.Clear();
            _scratchSelectedHops.Clear();
            _scratchCharLookup.Clear();
            _scratchItemLookup.Clear();
            _prevBladeSwingByItemId.Clear();
            _activeRayEmitter = null;
            _activeRayUser = null;
            _activeRaySub = null;
            _qualitySyncAccum = 0f;
            _clientQualitySyncAccum = 0f;
        }

        // ---- Locked Public Static Helpers (consumed by ShieldWorldRenderer & tests) ----

        public static bool IsBladeWeapon(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdEnergyBlade;
        }

        public static bool IsArcEmitter(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdArcEmitter;
        }

        public static bool IsBladeArm(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdBladeArm;
        }

        public static bool IsArcArm(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdArcArm;
        }

        public static bool IsFuelRod(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (item.HasTag(TagReactorFuel)) { return true; }
            if (item.Prefab == null) { return false; }
            Identifier id = item.Prefab.Identifier;
            return id == IdUraniumRod ||
                   id == IdThoriumRod ||
                   id == IdFulguriumRod ||
                   id == IdVolatileFulguriumRod;
        }

        public static FuelRodProfile ResolveFuelRodProfile(Identifier rodId)
        {
            if (rodId.IsEmpty) { return ProfileNone; }
            if (rodId == IdUraniumRod) { return ProfileUranium; }
            if (rodId == IdThoriumRod) { return ProfileThorium; }
            if (rodId == IdFulguriumRod) { return ProfileFulgurium; }
            if (rodId == IdVolatileFulguriumRod) { return ProfileVolatileFulgurium; }
            return ProfileGeneric;
        }

        public static FuelRodProfile ResolveFuelRodProfile(string? rodId)
        {
            if (string.IsNullOrWhiteSpace(rodId)) { return ProfileNone; }
            return ResolveFuelRodProfile(new Identifier(rodId.Trim()));
        }

        public static bool TryGetWeaponFuelState(
            Item? weaponItem,
            out bool hasPower,
            out FuelRodProfile profile,
            out float conditionRatio)
        {
            hasPower = false;
            profile = ProfileNone;
            conditionRatio = 0f;

            if (weaponItem == null || weaponItem.Removed)
            {
                return false;
            }

            var ownInv = weaponItem.OwnInventory;
            if (ownInv == null)
            {
                return true;
            }

            float totalCond = 0f;
            float totalMax = 0f;
            int cap = ownInv.Capacity;
            for (int i = 0; i < cap; i++)
            {
                Item? contained = ownInv.GetItemAt(i);
                if (!IsFuelRod(contained) || contained!.Condition <= 0f) { continue; }

                totalCond += contained.Condition;
                totalMax += Math.Max(1f, contained.MaxCondition);

                FuelRodProfile candProfile = contained.Prefab != null
                    ? ResolveFuelRodProfile(contained.Prefab.Identifier)
                    : ProfileGeneric;

                if (!hasPower || candProfile.DamageMult > profile.DamageMult)
                {
                    profile = candProfile;
                    hasPower = true;
                }
            }

            conditionRatio = totalMax > 0f ? Math.Clamp(totalCond / totalMax, 0f, 1f) : 0f;
            return true;
        }

        public static bool TryGetParentArmFuelState(
            Item? armItem,
            out bool isDeployed,
            out bool hasPower,
            out FuelRodProfile profile)
        {
            isDeployed = false;
            hasPower = false;
            profile = ProfileNone;

            if (armItem == null || armItem.Removed)
            {
                return false;
            }

            bool isBlade = IsBladeArm(armItem);
            bool isArc = !isBlade && IsArcArm(armItem);
            if (!isBlade && !isArc)
            {
                return false;
            }

            var swappable = armItem.GetComponent<SwappableProsthetic>();
            if (swappable != null && swappable.Mode > 0)
            {
                isDeployed = true;
            }

            Item? childWeapon = FindChildWeaponForArm(armItem, isBlade, isArc, out bool deployedInHand);
            if (deployedInHand)
            {
                isDeployed = true;
            }

            if (childWeapon != null)
            {
                TryGetWeaponFuelState(childWeapon, out hasPower, out profile, out _);
            }

            return true;
        }

        private static Item? FindChildWeaponForArm(Item armItem, bool isBlade, bool isArc, out bool deployedInHand)
        {
            deployedInHand = false;

            // Mode 0 (retracted): child weapon sits inside armItem.OwnInventory
            var ownInv = armItem.OwnInventory;
            if (ownInv != null)
            {
                int cap = ownInv.Capacity;
                for (int i = 0; i < cap; i++)
                {
                    Item? cand = ownInv.GetItemAt(i);
                    if (cand != null && !cand.Removed && ((isBlade && IsBladeWeapon(cand)) || (isArc && IsArcEmitter(cand))))
                    {
                        return cand;
                    }
                }
            }

            // Mode 1 (deployed): child weapon sits in wearer's matching hand slot
            if (armItem.ParentInventory is CharacterInventory charInv)
            {
                Item? handItem = null;
                if (charInv.IsInLimbSlot(armItem, InvSlotType.LeftHandProsthetic))
                {
                    handItem = charInv.GetItemInLimbSlot(InvSlotType.LeftHand);
                }
                else if (charInv.IsInLimbSlot(armItem, InvSlotType.RightHandProsthetic))
                {
                    handItem = charInv.GetItemInLimbSlot(InvSlotType.RightHand);
                }

                if (handItem != null && !handItem.Removed && ((isBlade && IsBladeWeapon(handItem)) || (isArc && IsArcEmitter(handItem))))
                {
                    deployedInHand = true;
                    return handItem;
                }
            }

            return null;
        }

        public static bool TryGetWeaponBatteryState(
            Item? weaponItem,
            out bool hasPower,
            out bool isFulgurium,
            out float conditionRatio)
        {
            bool ok = TryGetWeaponFuelState(weaponItem, out hasPower, out FuelRodProfile profile, out conditionRatio);
            isFulgurium = hasPower && profile.IsFulgurium;
            return ok;
        }

        public static bool TryGetParentArmBatteryState(
            Item? armItem,
            out bool isDeployed,
            out bool hasPower,
            out bool isFulgurium)
        {
            bool ok = TryGetParentArmFuelState(armItem, out isDeployed, out hasPower, out FuelRodProfile profile);
            isFulgurium = hasPower && profile.IsFulgurium;
            return ok;
        }

        /// <summary>
        /// Computes the effective quality damage multiplier for a prosthetic child weapon without double-dipping:
        /// uses the child item's XML &lt;Quality&gt; stat bonus (<c>1 + xmlQualityBonus</c>) when declared and non-zero,
        /// otherwise falls back to <see cref="ShieldMath.QualityMultiplier"/> for <paramref name="effectiveQuality"/>.
        /// </summary>
        public static float ComputeWeaponQualityMultiplier(float xmlQualityBonus, int effectiveQuality)
        {
            if (float.IsFinite(xmlQualityBonus) && xmlQualityBonus > 1e-4f)
            {
                return Math.Clamp(1f + xmlQualityBonus, 1.0f, 3.0f);
            }
            return ShieldMath.QualityMultiplier(effectiveQuality);
        }

        /// <summary>
        /// Locates the parent <c>aegis_blade_arm</c> or <c>aegis_arc_arm</c> owning <paramref name="weaponItem"/>,
        /// handling both Mode 0 (retracted inside arm inventory) and Mode 1 (deployed in wearer's matching hand slot).
        /// </summary>
        public static Item? FindParentWeaponArm(Item? weaponItem, Character? user)
        {
            if (weaponItem == null || weaponItem.Removed) { return null; }

            bool isBlade = IsBladeWeapon(weaponItem);
            bool isArc = !isBlade && IsArcEmitter(weaponItem);
            if (!isBlade && !isArc) { return null; }

            if (weaponItem.ParentInventory?.Owner is Item ownerItem && !ownerItem.Removed &&
                ((isBlade && IsBladeArm(ownerItem)) || (isArc && IsArcArm(ownerItem))))
            {
                return ownerItem;
            }

            CharacterInventory? charInv = (weaponItem.ParentInventory as CharacterInventory) ?? user?.Inventory;
            if (charInv == null) { return null; }

            if (charInv.IsInLimbSlot(weaponItem, InvSlotType.LeftHand))
            {
                Item? leftArm = charInv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
                if (leftArm != null && !leftArm.Removed && ((isBlade && IsBladeArm(leftArm)) || (isArc && IsArcArm(leftArm))))
                {
                    return leftArm;
                }
            }
            else if (charInv.IsInLimbSlot(weaponItem, InvSlotType.RightHand))
            {
                Item? rightArm = charInv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
                if (rightArm != null && !rightArm.Removed && ((isBlade && IsBladeArm(rightArm)) || (isArc && IsArcArm(rightArm))))
                {
                    return rightArm;
                }
            }

            // Fallback scan of both prosthetic slots in case hand/slot binding transitioned mid-frame
            Item? candLeft = charInv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
            if (candLeft != null && !candLeft.Removed && ((isBlade && IsBladeArm(candLeft)) || (isArc && IsArcArm(candLeft))))
            {
                return candLeft;
            }
            Item? candRight = charInv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
            if (candRight != null && !candRight.Removed && ((isBlade && IsBladeArm(candRight)) || (isArc && IsArcArm(candRight))))
            {
                return candRight;
            }

            return null;
        }

        private static void SetItemQualityAndSync(Item item, int quality)
        {
            if (item.Quality == quality) { return; }
            item.Quality = quality;

            var net = GameMain.NetworkMember;
            if (net is { IsServer: true })
            {
                try
                {
                    var qualityComp = item.GetComponent<Quality>();
                    if (qualityComp?.SerializableProperties != null &&
                        qualityComp.SerializableProperties.TryGetValue(IdQualityLevel, out SerializableProperty? prop) &&
                        prop != null)
                    {
                        net.CreateEntityEvent(item, new Item.ChangePropertyEventData(prop, qualityComp));
                    }
                }
                catch
                {
                    // Defensive fallback in headless test environments
                }
            }
        }

        /// <summary>
        /// Propagates the parent prosthetic arm's crafted <see cref="Item.Quality"/> onto its spawned child weapon
        /// (<c>aegis_energy_blade</c> or <c>aegis_arc_emitter</c>) and returns the effective clamped quality [0..3].
        /// </summary>
        public static int SyncChildWeaponQuality(Item? weaponItem, Character? user)
        {
            if (weaponItem == null || weaponItem.Removed) { return 0; }

            Item? parentArm = FindParentWeaponArm(weaponItem, user);
            if (parentArm != null)
            {
                int armQuality = Math.Clamp(parentArm.Quality, 0, 3);
                SetItemQualityAndSync(weaponItem, armQuality);
                return Math.Max(armQuality, Math.Clamp(weaponItem.Quality, 0, 3));
            }

            return Math.Clamp(weaponItem.Quality, 0, 3);
        }

        /// <summary>
        /// Propagates <paramref name="armItem"/>'s <see cref="Item.Quality"/> onto its child weapon whether stored
        /// inside <c>OwnInventory</c> (Mode 0) or deployed in the wearer's matching hand slot (Mode 1).
        /// </summary>
        public static void SyncArmChildQuality(Item? armItem)
        {
            if (armItem == null || armItem.Removed) { return; }

            bool isBlade = IsBladeArm(armItem);
            bool isArc = !isBlade && IsArcArm(armItem);
            if (!isBlade && !isArc) { return; }

            int armQuality = Math.Clamp(armItem.Quality, 0, 3);
            Item? childWeapon = FindChildWeaponForArm(armItem, isBlade, isArc, out _);
            if (childWeapon != null)
            {
                SetItemQualityAndSync(childWeapon, armQuality);
            }
        }

        // ---- Pure Testable Math & Predicate Helpers ----

        /// <summary>
        /// Returns the squared Euclidean distance from <paramref name="point"/> to the closed segment
        /// [<paramref name="segA"/>, <paramref name="segB"/>]. Safe for degenerate and non-finite inputs.
        /// </summary>
        public static float PointToSegmentDistSq(Vector2 point, Vector2 segA, Vector2 segB)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
                !float.IsFinite(segA.X) || !float.IsFinite(segA.Y) ||
                !float.IsFinite(segB.X) || !float.IsFinite(segB.Y))
            {
                return float.PositiveInfinity;
            }

            Vector2 ab = segB - segA;
            float abLenSq = ab.LengthSquared();
            if (!float.IsFinite(abLenSq) || abLenSq <= 1e-8f)
            {
                return Vector2.DistanceSquared(point, segA);
            }

            float t = Math.Clamp(Vector2.Dot(point - segA, ab) / abLenSq, 0f, 1f);
            Vector2 closest = segA + ab * t;
            return Vector2.DistanceSquared(point, closest);
        }

        /// <summary>
        /// Computes the Energy Blade's centered world-space plasma segment [<paramref name="hiltWorld"/>, <paramref name="tipWorld"/>]
        /// spanning <see cref="BladeSweepHiltOffsetPx"/> (-28 px) to <see cref="BladeSweepTipOffsetPx"/> (+36 px)
        /// along the blade's world forward axis.
        /// </summary>
        public static void ComputeBladeWorldSegment(
            Vector2 bodyWorldPos,
            float bodyRotationRad,
            float bodyDir,
            out Vector2 hiltWorld,
            out Vector2 tipWorld)
        {
            ShieldMath.ComputeStraightBarrierBasis(bodyRotationRad, bodyDir, out Vector2 worldFwd, out _);
            hiltWorld = bodyWorldPos + worldFwd * BladeSweepHiltOffsetPx;
            tipWorld = bodyWorldPos + worldFwd * BladeSweepTipOffsetPx;
        }

        /// <summary>
        /// Computes the minimum squared distance from <paramref name="targetWorld"/> to the current blade segment
        /// [<paramref name="hiltWorld"/>, <paramref name="tipWorld"/>] and (when <paramref name="hasPrev"/> is true)
        /// the swept tip path [<paramref name="prevTipWorld"/>, <paramref name="tipWorld"/>] and swept mid-blade path
        /// [<c>prevMid</c>, <c>mid</c>] to eliminate high-speed swing tunneling.
        /// </summary>
        public static float ComputeMinSweptBladeDistSq(
            Vector2 targetWorld,
            Vector2 hiltWorld,
            Vector2 tipWorld,
            bool hasPrev,
            Vector2 prevHiltWorld,
            Vector2 prevTipWorld)
        {
            float minDistSq = PointToSegmentDistSq(targetWorld, hiltWorld, tipWorld);
            if (hasPrev)
            {
                float tipSweepSq = PointToSegmentDistSq(targetWorld, prevTipWorld, tipWorld);
                if (tipSweepSq < minDistSq) { minDistSq = tipSweepSq; }

                Vector2 midWorld = (hiltWorld + tipWorld) * 0.5f;
                Vector2 prevMidWorld = (prevHiltWorld + prevTipWorld) * 0.5f;
                float midSweepSq = PointToSegmentDistSq(targetWorld, prevMidWorld, midWorld);
                if (midSweepSq < minDistSq) { minDistSq = midSweepSq; }
            }
            return minDistSq;
        }

        /// <summary>
        /// Computes deterministic, strictly non-damaging visual/audio instability and agitation curves
        /// for <c>aegis_energy_blade</c> from its inserted <paramref name="profile"/>, remaining
        /// <paramref name="conditionRatio"/>, aiming stance, and active swing state.
        /// Returns all zeros when unpowered; clamps NaN/Infinity inputs safely.
        /// </summary>
        public static BladeAgitationState ComputeBladeAgitation(
            in FuelRodProfile profile,
            float conditionRatio,
            bool isAiming,
            bool isSwinging)
        {
            if (!profile.IsPowered)
            {
                return default;
            }

            float safeCond = float.IsFinite(conditionRatio) ? Math.Clamp(conditionRatio, 0f, 1f) : 1f;
            float baseInst = float.IsFinite(profile.Instability) ? Math.Clamp(profile.Instability, 0f, 1.5f) : 0f;
            float lowFuelStress = safeCond < 0.25f ? ((0.25f - safeCond) / 0.25f) * 0.35f : 0f;

            float eff = Math.Clamp(
                baseInst + lowFuelStress + (isAiming ? 0.18f : 0f) + (isSwinging ? 0.38f : 0f),
                0f,
                1.5f);

            float waveSpeedHz = 2.4f + eff * 6.8f;
            float jitterAmpPx = 0.35f + MathF.Pow(eff, 1.35f) * 3.8f;
            float sparkRatePerSec = 1.5f + MathF.Pow(eff, 1.5f) * 24f;
            float sputterFactor = Math.Clamp(
                (lowFuelStress / 0.35f) * 0.70f + MathF.Max(0f, eff - 0.55f) * 0.45f,
                0f,
                1f);
            float collarVentIntensity = Math.Clamp(
                MathF.Max(0f, eff - 0.40f) * 1.15f + (isSwinging ? 0.25f : 0f),
                0f,
                1f);
            float tendrilChance = Math.Clamp(MathF.Max(0f, eff - 0.30f) * 0.95f, 0f, 1f);
            float lightFlicker = Math.Clamp(0.03f + eff * 0.34f + sputterFactor * 0.14f, 0f, 0.58f);
            float lightFlickerSpeed = Math.Clamp(1.5f + eff * 6.5f, 0.5f, 11.5f);

            return new BladeAgitationState(
                effectiveInstability: eff,
                waveSpeedHz: waveSpeedHz,
                jitterAmpPx: jitterAmpPx,
                sparkRatePerSec: sparkRatePerSec,
                sputterFactor: sputterFactor,
                collarVentIntensity: collarVentIntensity,
                tendrilChance: tendrilChance,
                lightFlicker: lightFlicker,
                lightFlickerSpeed: lightFlickerSpeed);
        }

        public static BladeStrikeParams ComputeBladeStrikeParams(
            FuelRodProfile profile,
            float meleeSkillMult = 1.0f,
            float qualityMult = 1.0f)
        {
            if (!profile.IsPowered)
            {
                return new BladeStrikeParams(false, 0f, 0f, 0f, 0f, 0f, 0f);
            }

            float safeMelee = float.IsFinite(meleeSkillMult) ? Math.Clamp(meleeSkillMult, 0.25f, 4.0f) : 1.0f;
            float safeQual = float.IsFinite(qualityMult) ? Math.Clamp(qualityMult, 0.5f, 3.0f) : 1.0f;
            float totalScale = safeMelee * safeQual * profile.DamageMult;

            return new BladeStrikeParams(
                isPowered: true,
                batteryCost: BladeBatteryCostStd * profile.DrainMult,
                burnDamage: BladeBaseBurn * totalScale,
                lacerationDamage: BladeBaseLacerations * totalScale,
                empDamage: profile.BladeEmp,
                penetration: profile.BladePenetration,
                itemDamageBonus: profile.BladeItemBonus * safeQual);
        }

        public static BladeStrikeParams ComputeBladeStrikeParams(
            bool hasPower,
            bool isFulgurium,
            float meleeSkillMult = 1.0f,
            float qualityMult = 1.0f)
        {
            FuelRodProfile profile = hasPower
                ? (isFulgurium ? ProfileFulgurium : ProfileUranium)
                : ProfileNone;
            return ComputeBladeStrikeParams(profile, meleeSkillMult, qualityMult);
        }

        public static ArcTargetOverloadKind ClassifyArcTargetOverload(bool isMachine, float empVulnerability, string? group)
        {
            if (isMachine ||
                (!string.IsNullOrEmpty(group) && group.Equals("ancientalien", StringComparison.OrdinalIgnoreCase)))
            {
                return ArcTargetOverloadKind.FullAlienOrMachine;
            }
            if (float.IsFinite(empVulnerability) && empVulnerability > 0f)
            {
                return ArcTargetOverloadKind.PartialEmpVulnerable;
            }
            return ArcTargetOverloadKind.None;
        }

        public static ArcTargetOverloadKind ClassifyArcTargetOverload(Character? character)
        {
            if (character == null || character.Removed) { return ArcTargetOverloadKind.None; }
            return ClassifyArcTargetOverload(
                character.IsMachine,
                character.EmpVulnerability,
                character.Group.Value);
        }

        public static bool IsAlienOrMachineTarget(bool isMachine, float empVulnerability, string? group)
        {
            return ClassifyArcTargetOverload(isMachine, empVulnerability, group) == ArcTargetOverloadKind.FullAlienOrMachine;
        }

        public static bool IsAlienOrMachineTarget(Character? character)
        {
            return ClassifyArcTargetOverload(character) == ArcTargetOverloadKind.FullAlienOrMachine;
        }

        public static ArcDamageParams ComputeArcDamageParams(
            ArcTargetOverloadKind overloadKind,
            FuelRodProfile profile,
            float hopMultiplier = 1.0f,
            float rangedScaleMult = 1.0f,
            bool isPrimary = true)
        {
            float safeHop = float.IsFinite(hopMultiplier) ? Math.Clamp(hopMultiplier, 0f, 1.0f) : 1.0f;
            float safeRanged = float.IsFinite(rangedScaleMult) ? Math.Clamp(rangedScaleMult, 0.25f, 4.0f) : 1.0f;
            float dmgMult = profile.IsPowered ? profile.DamageMult : 1.0f;
            float fuelCost = profile.IsPowered ? (ArcBatteryCostStd * profile.DrainMult) : 0f;
            float deviceBase = isPrimary ? ArcDeviceDamagePrimary : ArcDeviceDamageChain;

            if (overloadKind == ArcTargetOverloadKind.FullAlienOrMachine)
            {
                float overloadMult = profile.IsPowered ? profile.ArcOverloadMult : ArcOverloadMultStd;
                float overloadInternal = profile.IsPowered ? profile.ArcOverloadInternal : ArcOverloadInternalStd;
                float overloadEmp = profile.IsPowered ? profile.ArcOverloadEmp : ArcOverloadEmpStd;
                float scale = safeRanged * safeHop;
                return new ArcDamageParams(
                    batteryCost: fuelCost,
                    overloadMultiplier: overloadMult,
                    electricShock: ArcBaseShock * overloadMult * scale,
                    burn: ArcBaseBurn * overloadMult * scale,
                    internalDamage: overloadInternal * scale,
                    stun: ArcBaseStun * safeHop,
                    emp: overloadEmp * safeHop,
                    deviceDamage: deviceBase * dmgMult);
            }

            if (overloadKind == ArcTargetOverloadKind.PartialEmpVulnerable)
            {
                float partialMult = ArcPartialOverloadMult * dmgMult;
                float overloadInternal = (profile.IsPowered ? profile.ArcOverloadInternal : ArcOverloadInternalStd) * ArcPartialOverloadInternalScale;
                float overloadEmp = (profile.IsPowered ? profile.ArcOverloadEmp : ArcOverloadEmpStd) * ArcPartialOverloadEmpScale;
                float scale = safeRanged * safeHop;
                return new ArcDamageParams(
                    batteryCost: fuelCost,
                    overloadMultiplier: partialMult,
                    electricShock: ArcBaseShock * partialMult * scale,
                    burn: ArcBaseBurn * partialMult * scale,
                    internalDamage: overloadInternal * scale,
                    stun: ArcBaseStun * safeHop,
                    emp: overloadEmp * safeHop,
                    deviceDamage: deviceBase * dmgMult);
            }

            float normScale = dmgMult * safeRanged * safeHop;
            return new ArcDamageParams(
                batteryCost: fuelCost,
                overloadMultiplier: 1.0f,
                electricShock: ArcBaseShock * normScale,
                burn: ArcBaseBurn * normScale,
                internalDamage: 0f,
                stun: ArcBaseStun * safeHop,
                emp: ArcBaseEmp * dmgMult * safeHop,
                deviceDamage: deviceBase * dmgMult);
        }

        public static ArcDamageParams ComputeArcDamageParams(
            bool isAlienOrMachine,
            FuelRodProfile profile,
            float hopMultiplier = 1.0f,
            float rangedScaleMult = 1.0f,
            bool isPrimary = true)
        {
            return ComputeArcDamageParams(
                isAlienOrMachine ? ArcTargetOverloadKind.FullAlienOrMachine : ArcTargetOverloadKind.None,
                profile,
                hopMultiplier,
                rangedScaleMult,
                isPrimary);
        }

        public static ArcDamageParams ComputeArcDamageParams(
            bool isAlienOrMachine,
            bool isFulgurium,
            float hopMultiplier = 1.0f,
            float rangedScaleMult = 1.0f,
            bool isPrimary = true)
        {
            FuelRodProfile profile = isFulgurium ? ProfileFulgurium : ProfileUranium;
            return ComputeArcDamageParams(isAlienOrMachine, profile, hopMultiplier, rangedScaleMult, isPrimary);
        }

        /// <summary>
        /// Pure testable helper computing signed angular spread offset in radians for an Arc Disruptor shot
        /// from XML <c>spread</c> / <c>unskilledspread</c> degrees, skill <paramref name="degreeOfSuccess"/> [0..1],
        /// and a signed unit sample in [-1, 1].
        /// </summary>
        public static float ComputeArcSpreadRad(
            float baseSpreadDeg,
            float unskilledSpreadDeg,
            float degreeOfSuccess,
            float signedUnitRandom)
        {
            float safeBase = float.IsFinite(baseSpreadDeg) ? Math.Max(0f, baseSpreadDeg) : 0f;
            float safeUnskilled = float.IsFinite(unskilledSpreadDeg) ? Math.Max(safeBase, unskilledSpreadDeg) : safeBase;
            float safeSuccess = float.IsFinite(degreeOfSuccess) ? Math.Clamp(degreeOfSuccess, 0f, 1f) : 1f;
            float spreadDeg = MathHelper.Lerp(safeUnskilled, safeBase, safeSuccess);
            float clampedSample = float.IsFinite(signedUnitRandom) ? Math.Clamp(signedUnitRandom, -1f, 1f) : 0f;
            return MathHelper.ToRadians(spreadDeg) * 0.5f * clampedSample;
        }

        /// <summary>
        /// Pure alien-generator charge drain helper: caps PowerContainer charge drain at
        /// <see cref="ArcAlienGeneratorChargeDrainFraction"/> (35% of max capacity) per Arc Disruptor hit.
        /// </summary>
        public static float ComputePostArcGeneratorCharge(float currentCharge, float maxCapacity)
        {
            if (!float.IsFinite(currentCharge) || currentCharge <= 0f) { return 0f; }
            float refCap = (float.IsFinite(maxCapacity) && maxCapacity > 0f) ? maxCapacity : currentCharge;
            float drain = refCap * ArcAlienGeneratorChargeDrainFraction;
            return Math.Max(0f, currentCharge - drain);
        }

        public static bool IsFriendlyTeamPair(CharacterTeamType userTeam, CharacterTeamType targetTeam)
        {
            return ShieldManagerHelpers.IsTeamFriendlyToTeam(userTeam, targetTeam);
        }

        public static bool IsFriendlyToUser(Character? user, Character? target)
        {
            return ShieldManagerHelpers.IsCharacterFriendlyToBearer(user, target);
        }

        public static bool IsFriendlySub(Submarine? sub, Character? user)
        {
            if (sub == null || sub.Removed || user == null) { return false; }
            if (sub.Info != null && sub.Info.IsRuin) { return false; }
            if (user.IsFriendlyNPCTurnedHostile) { return false; }
            return ShieldManagerHelpers.IsTeamFriendlyToTeam(user.TeamID, sub.TeamID);
        }

        public static bool IsHostileAlienDeviceMeta(
            bool hasAlienTag,
            bool isArtifact,
            bool isInInventory,
            bool isIndestructible,
            float condition,
            bool subIsRuin,
            bool subIsFriendly)
        {
            if (isInInventory || isIndestructible || !float.IsFinite(condition) || condition <= 0f)
            {
                return false;
            }
            if (!hasAlienTag || isArtifact)
            {
                return false;
            }
            return subIsRuin || !subIsFriendly;
        }

        public static bool IsHostileAlienDevice(Item? item, Character? user)
        {
            if (item == null || item.Removed) { return false; }
            bool hasAlienTag = item.HasTag(TagAlien);
            if (!hasAlienTag) { return false; }
            bool isArtifact = item.HasTag(TagAlienArtifact) || item.HasTag(TagSmallAlienArtifact);
            bool subIsRuin = item.Submarine?.Info?.IsRuin ?? false;
            bool subIsFriendly = IsFriendlySub(item.Submarine, user);

            // Protect dropped portable alien loot (alienpistol, alienpowercell, aliencircuitry):
            // only target fixed or attached alien machinery.
            var pickable = item.GetComponent<Pickable>();
            if (pickable != null && !pickable.IsAttached)
            {
                return false;
            }

            return IsHostileAlienDeviceMeta(
                hasAlienTag: true,
                isArtifact: isArtifact,
                isInInventory: item.ParentInventory != null,
                isIndestructible: item.Indestructible,
                condition: item.Condition,
                subIsRuin: subIsRuin,
                subIsFriendly: subIsFriendly);
        }

        /// <summary>
        /// Pure deterministic chain-arc hop selector (up to <paramref name="maxHops"/> jumps).
        /// For each hop from the current anchor point, selects the highest-priority (lowest <see cref="ArcChainCandidate.Priority"/>),
        /// nearest unvisited candidate within <paramref name="maxHopRangePx"/>.
        /// </summary>
        public static void SelectArcChainHops(
            Vector2 primaryAnchorWorld,
            uint primaryEntityKey,
            IReadOnlyList<ArcChainCandidate> candidates,
            int maxHops,
            float maxHopRangePx,
            List<ArcChainSelection> results)
        {
            results.Clear();
            if (candidates == null || candidates.Count == 0 || maxHops <= 0 || maxHopRangePx <= 1f)
            {
                return;
            }

            int clampedMaxHops = Math.Min(maxHops, ArcMaxChainHops);
            float maxDistSq = maxHopRangePx * maxHopRangePx;

            uint visited0 = primaryEntityKey;
            uint visited1 = 0u;
            Vector2 currentAnchor = primaryAnchorWorld;

            for (int hop = 0; hop < clampedMaxHops; hop++)
            {
                int bestIdx = -1;
                int bestPriority = int.MaxValue;
                float bestDistSq = float.MaxValue;

                for (int i = 0; i < candidates.Count; i++)
                {
                    var cand = candidates[i];
                    if (cand.EntityKey == visited0 || (hop > 0 && cand.EntityKey == visited1))
                    {
                        continue;
                    }

                    float distSq = Vector2.DistanceSquared(currentAnchor, cand.WorldPos);
                    if (distSq > maxDistSq || !float.IsFinite(distSq))
                    {
                        continue;
                    }

                    if (cand.Priority < bestPriority ||
                        (cand.Priority == bestPriority && distSq < bestDistSq))
                    {
                        bestPriority = cand.Priority;
                        bestDistSq = distSq;
                        bestIdx = i;
                    }
                }

                if (bestIdx < 0)
                {
                    break;
                }

                var chosen = candidates[bestIdx];
                float falloff = hop == 0 ? ArcChainHop1Falloff : ArcChainHop2Falloff;
                results.Add(new ArcChainSelection(chosen.EntityKey, chosen.WorldPos, chosen.Priority, falloff));

                if (hop == 0) { visited1 = chosen.EntityKey; }
                currentAnchor = chosen.WorldPos;
            }
        }

        // ---- 1. Hardlight Energy Blade Authoritative Combat Pipeline ----

        /// <summary>
        /// Anti-tunneling swept segment detection invoked from <c>MeleeWeapon.Update</c> postfix for
        /// <c>aegis_energy_blade</c>. Covers both the current blade plasma segment and the swept path from the
        /// previous swing tick so fast <c>SetTransformIgnoreContacts</c> swings never tunnel past crew or monsters.
        /// Routes hits through <c>melee.hitTargets.Add(hitChar); melee.HandleImpact(hitFixture);</c> so vanilla
        /// XML attack damage, shield interception, fuel-rod drain, sound, and rod-colored slash VFX fire once.
        /// </summary>
        public void UpdateBladeSwingSweep(MeleeWeapon melee)
        {
            if (!AegisShieldsMod.IsAuthoritative || melee?.Item == null)
            {
                return;
            }

            Item bladeItem = melee.Item;
            if (!IsBladeWeapon(bladeItem)) { return; }

            ushort itemId = bladeItem.ID;
            if (bladeItem.Removed || !melee.hitting)
            {
                _prevBladeSwingByItemId.Remove(itemId);
                return;
            }

            Character? user = melee.User;
            if (user == null || user.Removed || user.IsDead || bladeItem.body == null || !bladeItem.body.Enabled)
            {
                _prevBladeSwingByItemId.Remove(itemId);
                return;
            }

            if (HasHitCharacterTarget(melee))
            {
                return;
            }

            ComputeBladeWorldSegment(
                bladeItem.WorldPosition,
                bladeItem.body.Rotation,
                bladeItem.body.Dir,
                out Vector2 hiltWorld,
                out Vector2 tipWorld);

            if (!float.IsFinite(hiltWorld.X) || !float.IsFinite(hiltWorld.Y) ||
                !float.IsFinite(tipWorld.X) || !float.IsFinite(tipWorld.Y))
            {
                return;
            }

            bool hasPrev = _prevBladeSwingByItemId.TryGetValue(itemId, out BladeSwingPrevState prevState);
            if (hasPrev && Vector2.DistanceSquared(prevState.TipWorld, tipWorld) > 250f * 250f)
            {
                hasPrev = false;
            }

            _prevBladeSwingByItemId[itemId] = new BladeSwingPrevState
            {
                HiltWorld = hiltWorld,
                TipWorld = tipWorld
            };

            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            Vector2 bladeCenter = (hiltWorld + tipWorld) * 0.5f;
            bool hasAimSource = user.AnimController?.Collider != null;
            Vector2 aimSourceSim = hasAimSource ? user.AnimController!.AimSourceSimPos : Vector2.Zero;
            Vector2 userSubSimPos = user.Submarine?.SimPosition ?? Vector2.Zero;

            Character? bestChar = null;
            Fixture? bestFixture = null;
            float bestDistSq = float.MaxValue;

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead ||
                    ReferenceEquals(c, user) || ReferenceEquals(c, melee.picker) ||
                    c.IgnoreMeleeWeapons ||
                    PersonalShieldManager.IsDisallowedFriendlyFireForPair(c, user) ||
                    ShouldSkipAiFriendlyMeleeTarget(user, c))
                {
                    continue;
                }

                var anim = c.AnimController;
                if (anim == null) { continue; }

                Vector2 charWorld = c.WorldPosition;
                if (!float.IsFinite(charWorld.X) || !float.IsFinite(charWorld.Y) ||
                    Vector2.DistanceSquared(charWorld, bladeCenter) > 800f * 800f)
                {
                    continue;
                }

                if (anim.SimplePhysicsEnabled)
                {
                    PhysicsBody? collider = anim.Collider ?? anim.MainLimb?.body;
                    if (collider == null || !collider.Enabled || collider.FarseerBody == null) { continue; }

                    float hitRadius = BladeSweepEdgeRadiusPx + GetBodyApproxRadiusPx(collider);
                    float distSq = ComputeMinSweptBladeDistSq(
                        charWorld, hiltWorld, tipWorld, hasPrev, prevState.HiltWorld, prevState.TipWorld);
                    if (distSq > hitRadius * hitRadius || distSq >= bestDistSq) { continue; }

                    Fixture? fixture = GetFirstSolidFixture(collider);
                    if (fixture == null) { continue; }

                    if (hasAimSource)
                    {
                        Vector2 targetSimInUserFrame = ConvertUnits.ToSimUnits(charWorld) - userSubSimPos;
                        if (Submarine.PickBody(aimSourceSim, targetSimInUserFrame, null, CollisionWallOrLevel, ignoreSensors: true) != null)
                        {
                            continue;
                        }
                    }

                    bestDistSq = distSq;
                    bestChar = c;
                    bestFixture = fixture;
                    continue;
                }

                Limb[]? limbs = anim.Limbs;
                if (limbs == null || limbs.Length == 0) { continue; }

                for (int l = 0; l < limbs.Length; l++)
                {
                    Limb? limb = limbs[l];
                    if (limb == null || limb.Removed || limb.IsSevered ||
                        limb.body == null || !limb.body.Enabled || limb.body.FarseerBody == null)
                    {
                        continue;
                    }

                    Vector2 limbWorld = limb.WorldPosition;
                    if (!float.IsFinite(limbWorld.X) || !float.IsFinite(limbWorld.Y)) { continue; }

                    float hitRadius = BladeSweepEdgeRadiusPx + GetBodyApproxRadiusPx(limb.body);
                    float distSq = ComputeMinSweptBladeDistSq(
                        limbWorld, hiltWorld, tipWorld, hasPrev, prevState.HiltWorld, prevState.TipWorld);
                    if (distSq > hitRadius * hitRadius || distSq >= bestDistSq) { continue; }

                    Fixture? fixture = GetFirstSolidFixture(limb.body);
                    if (fixture == null) { continue; }

                    if (hasAimSource)
                    {
                        Vector2 targetSimInUserFrame = ConvertUnits.ToSimUnits(limbWorld) - userSubSimPos;
                        if (Submarine.PickBody(aimSourceSim, targetSimInUserFrame, null, CollisionWallOrLevel, ignoreSensors: true) != null)
                        {
                            continue;
                        }
                    }

                    bestDistSq = distSq;
                    bestChar = c;
                    bestFixture = fixture;
                }
            }

            if (bestChar != null && bestFixture != null)
            {
                melee.hitTargets?.Add(bestChar);
                melee.HandleImpact(bestFixture);
            }
        }

        private static bool HasHitCharacterTarget(MeleeWeapon melee)
        {
            var targets = melee.hitTargets;
            if (targets == null || targets.Count == 0) { return false; }
            foreach (Entity e in targets)
            {
                if (e is Character) { return true; }
            }
            return false;
        }

        private static bool ShouldSkipAiFriendlyMeleeTarget(Character user, Character target)
        {
            // Mirrors vanilla MeleeWeapon.OnCollision's AI-only friendly-fire check:
            // player swings always damage both crew members and monsters, while AI bots avoid slashing allies.
            if (user.IsPlayer) { return false; }
            if (user.AIController is HumanAIController humanAI &&
                humanAI.Enabled &&
                humanAI.ObjectiveManager?.CurrentObjective is AIObjectiveCombat combatObjective &&
                !ReferenceEquals(combatObjective.Enemy, target) &&
                humanAI.IsFriendly(target, onlySameTeam: true))
            {
                return true;
            }
            return false;
        }

        private static float GetBodyApproxRadiusPx(PhysicsBody pb)
        {
            float w = float.IsFinite(pb.Width) ? MathF.Max(0f, pb.Width) : 0f;
            float h = float.IsFinite(pb.Height) ? MathF.Max(0f, pb.Height) : 0f;
            float r = float.IsFinite(pb.Radius) ? MathF.Max(0f, pb.Radius) : 0f;
            float approxRadiusSim = (w + h) * 0.25f + r;
            return Math.Clamp(ConvertUnits.ToDisplayUnits(approxRadiusSim), 8f, 84f);
        }

        private static Fixture? GetFirstSolidFixture(PhysicsBody pb)
        {
            var fixtures = pb.FarseerBody?.FixtureList;
            if (fixtures == null || fixtures.Count == 0) { return null; }
            for (int i = 0; i < fixtures.Count; i++)
            {
                var f = fixtures[i];
                if (f != null && !f.IsSensor && f.Body != null)
                {
                    return f;
                }
            }
            return fixtures[0]?.Body != null ? fixtures[0] : null;
        }

        public void HandleBladeImpact(MeleeWeapon melee, Fixture targetFixture)
        {
            if (!AegisShieldsMod.IsAuthoritative || melee?.Item == null || melee.Item.Removed || targetFixture?.Body == null)
            {
                return;
            }

            Item bladeItem = melee.Item;
            if (!IsBladeWeapon(bladeItem)) { return; }

            Character? user = melee.User;

            // Unpowered fallback: base XML <Attack> already ran inside MeleeWeapon.HandleImpact; skip plasma bonus & VFX
            if (!TryGetWeaponFuelState(bladeItem, out bool hasPower, out FuelRodProfile profile, out _) || !hasPower || !profile.IsPowered)
            {
                return;
            }

            // Classify hit entity (Limb, SimplePhysics Character, Item, or Structure)
            Character? hitChar = null;
            Limb? hitLimb = null;
            Item? hitItem = null;
            Structure? hitStructure = null;
            Vector2 hitWorldPos = bladeItem.WorldPosition;

            object? ud = targetFixture.Body.UserData;
            if (ud is Limb limb && limb.character != null)
            {
                hitLimb = limb;
                hitChar = limb.character;
                hitWorldPos = limb.WorldPosition;
            }
            else if (ud is Character ch)
            {
                hitChar = ch;
                hitLimb = ch.AnimController?.MainLimb;
                hitWorldPos = ch.WorldPosition;
            }
            else
            {
                hitItem = (ud as Item) ?? TriggerComponent.GetTriggerComponentItem(targetFixture);
                if (hitItem != null)
                {
                    hitWorldPos = hitItem.WorldPosition;
                }
                else if (ud is Structure structure)
                {
                    hitStructure = structure;
                    hitWorldPos = bladeItem.WorldPosition;
                }
            }

            // Ignore self-hits, dead targets, disallowed friendly fire, non-damageable props, or indestructible/removed structures BEFORE spending charge
            if (hitChar != null &&
                (hitChar.Removed || hitChar.IsDead || ReferenceEquals(hitChar, user) || hitLimb == null || hitLimb.Removed ||
                 PersonalShieldManager.IsDisallowedFriendlyFireForPair(hitChar, user)))
            {
                return;
            }
            if (hitChar == null && hitItem == null && hitStructure == null)
            {
                return;
            }

            bool hitItemIsHostileAlien = false;
            if (hitItem != null)
            {
                if (hitItem.Removed || hitItem.Condition <= 0f || hitItem.Indestructible)
                {
                    return;
                }
                hitItemIsHostileAlien = IsHostileAlienDevice(hitItem, user);
                bool hitItemDamageable = hitItemIsHostileAlien || (hitItem.Prefab != null && hitItem.Prefab.DamagedByMeleeWeapons);
                if (!hitItemDamageable)
                {
                    return;
                }
            }

            int hitStructureSectionIdx = -1;
            if (hitStructure != null)
            {
                if (hitStructure.Removed || hitStructure.Indestructible)
                {
                    return;
                }
                hitStructureSectionIdx = hitStructure.FindSectionIndex(bladeItem.WorldPosition, world: true);
                if (hitStructureSectionIdx < 0)
                {
                    return;
                }
            }

            int effectiveQuality = SyncChildWeaponQuality(bladeItem, user);
            float meleeSkillMult = 1f + (user?.GetStatValue(StatTypes.MeleeAttackMultiplier) ?? 0f);
            float qualityMult = ComputeWeaponQualityMultiplier(
                bladeItem.GetQualityModifier(Quality.StatType.StrikingPowerMultiplier),
                effectiveQuality);
            BladeStrikeParams strike = ComputeBladeStrikeParams(profile, meleeSkillMult, qualityMult);

            // Spend fuel rod condition cleanly (snapping residual <= 0.01 to 0 for native MP OnItemBroken sync)
            ConsumeContainedFuelRodCondition(bladeItem, strike.BatteryCost);

            bool disruptedShield = false;

            if (hitChar != null && hitLimb != null)
            {
                // Detect if target currently has an operational personal shield (for overload/disrupt VFX flag)
                disruptedShield = PersonalShieldManager.GetActiveDirectionalShieldReadOnly(hitChar) != null ||
                                  PersonalShieldManager.GetActive360ShieldReadOnly(hitChar) != null;

                _scratchAfflictions.Clear();
                try
                {
                    TryAddAffliction(_scratchAfflictions, AffIdBurn, strike.BurnDamage, user);
                    TryAddAffliction(_scratchAfflictions, AffIdLacerations, strike.LacerationDamage, user);
                    TryAddAffliction(_scratchAfflictions, AffIdEmp, strike.EmpDamage, user);

                    if (_scratchAfflictions.Count > 0)
                    {
                        Vector2 dir = hitWorldPos - (user != null ? user.WorldPosition : bladeItem.WorldPosition);
                        Vector2 impulse = dir.LengthSquared() > 1f ? Vector2.Normalize(dir) * 4f : Vector2.Zero;

                        // Flows cleanly through PersonalDamagePatches.DamageLimbPrefix because _applyAttackDepth == 0
                        hitChar.DamageLimb(
                            worldPosition: hitWorldPos,
                            hitLimb: hitLimb,
                            afflictions: _scratchAfflictions,
                            stun: 0f,
                            playSound: false,
                            attackImpulse: impulse,
                            attacker: user,
                            damageMultiplier: 1.0f,
                            allowStacking: true,
                            penetration: strike.Penetration);
                    }
                }
                finally
                {
                    _scratchAfflictions.Clear();
                }
            }
            else if (hitItem != null)
            {
                float itemDmg = hitItemIsHostileAlien
                    ? strike.ItemDamageBonus
                    : strike.ItemDamageBonus * 0.5f;
                hitItem.Condition = Math.Max(0f, hitItem.Condition - itemDmg);
                disruptedShield = hitItemIsHostileAlien;
            }
            else if (hitStructure != null && hitStructureSectionIdx >= 0)
            {
                // Light hardlight scorch on destructible hulls/ruin walls
                hitStructure.AddDamage(hitStructureSectionIdx, 6f * profile.DamageMult * qualityMult, user);
            }

            // Compute blade orientation & emit CyberWeaponVfxEventArgs (FlagBladeSlash)
            Vector2 startWorld = user != null ? user.WorldPosition : bladeItem.WorldPosition;
            float swingAngle = bladeItem.body != null
                ? (bladeItem.body.Dir >= 0f ? bladeItem.body.Rotation : bladeItem.body.Rotation - MathF.PI)
                : 0f;
            float bladeLenPx = 76f;

            byte flags = AegisCyberArcPacket.FlagBladeSlash;
            if (disruptedShield) { flags |= AegisCyberArcPacket.FlagOverloadOrDisrupt; }
            if (profile.IsFulgurium) { flags |= AegisCyberArcPacket.FlagFulgurium; }
            if (profile.IsDarkCore) { flags |= AegisCyberArcPacket.FlagDarkCore; }

            Color vfxColor = profile.PrimaryColor;

            ShieldEventHub.RaiseCyberWeaponVfx(new CyberWeaponVfxEventArgs(
                itemId: bladeItem.ID,
                flags: flags,
                startWorld: startWorld,
                endWorld: hitWorldPos,
                chainCount: 0,
                chain1World: new Vector2(swingAngle, bladeLenPx),
                chain2World: Vector2.Zero,
                arcColor: vfxColor));
        }

        // ---- 2. Anti-Alien Arc/EMP Disruptor Authoritative Combat Pipeline ----

        public void HandleArcDisruptorUse(RangedWeapon weapon, Character? user)
        {
            if (!AegisShieldsMod.IsAuthoritative || weapon?.Item == null || weapon.Item.Removed)
            {
                return;
            }

            Item emitterItem = weapon.Item;
            if (!IsArcEmitter(emitterItem)) { return; }

            if (!TryGetWeaponFuelState(emitterItem, out bool hasPower, out FuelRodProfile profile, out _) || !hasPower || !profile.IsPowered)
            {
                return;
            }

            float fuelCost = ArcBatteryCostStd * profile.DrainMult;
            ConsumeContainedFuelRodCondition(emitterItem, fuelCost);

            // Resolve barrel start & firing vector in world coordinates
            Vector2 barrelOffsetDisplay = ConvertUnits.ToDisplayUnits(weapon.TransformedBarrelPos);
            Vector2 startWorld = emitterItem.WorldPosition + barrelOffsetDisplay;

            float aimAngleRad;
            if (emitterItem.body != null)
            {
                aimAngleRad = emitterItem.body.Dir >= 0f
                    ? emitterItem.body.Rotation
                    : emitterItem.body.Rotation - MathF.PI;
            }
            else if (user != null)
            {
                Vector2 delta = user.CursorWorldPosition - startWorld;
                aimAngleRad = delta.LengthSquared() > 1f
                    ? MathF.Atan2(delta.Y, delta.X)
                    : (user.AnimController != null && user.AnimController.Dir < 0f ? MathF.PI : 0f);
            }
            else
            {
                aimAngleRad = 0f;
            }

            // Honor XML spread / unskilledspread via vanilla RangedWeapon.GetSpread(user) (returns cone width in radians)
            float spreadRad = weapon.GetSpread(user);
            if (float.IsFinite(spreadRad) && spreadRad > 1e-4f)
            {
                float signedUnit = (float)(_arcSpreadRng.NextDouble() * 2.0 - 1.0);
                aimAngleRad += spreadRad * 0.5f * signedUnit;
            }

            Vector2 unitDir = new Vector2(MathF.Cos(aimAngleRad), MathF.Sin(aimAngleRad));
            Vector2 maxEndWorld = startWorld + unitDir * ArcMaxRangePx;

            // Light recoil impulse on weapon body (vanilla RangedWeapon only recoils when a Projectile spawns)
            if (emitterItem.body != null)
            {
                emitterItem.body.ApplyLinearImpulse(-unitDir * Math.Max(0.5f, emitterItem.body.Mass) * 18f, 32f);
            }

            // Collect bodies to ignore (shooter's own limbs & held shield pushers, zero enumerator allocations)
            _scratchIgnoredBodies.Clear();
            try
            {
                var anim = user?.AnimController;
                if (anim != null)
                {
                    if (anim.Collider?.FarseerBody != null)
                    {
                        _scratchIgnoredBodies.Add(anim.Collider.FarseerBody);
                    }
                    Limb[]? limbs = anim.Limbs;
                    if (limbs != null)
                    {
                        for (int i = 0; i < limbs.Length; i++)
                        {
                            var fb = limbs[i]?.body?.FarseerBody;
                            if (fb != null) { _scratchIgnoredBodies.Add(fb); }
                        }
                    }
                }
                var userInv = user?.Inventory;
                if (userInv != null)
                {
                    AddHeldItemPusherToIgnored(userInv.GetItemInLimbSlot(InvSlotType.LeftHand));
                    AddHeldItemPusherToIgnored(userInv.GetItemInLimbSlot(InvSlotType.RightHand));
                }

                // 1. Multi-submarine physical hitscan raycast (origin sub, open water, other loaded subs)
                PerformMultiSubArcRaycast(emitterItem, user, startWorld, maxEndWorld, out RayHitRecord primaryRayHit, out bool hasPhysicalHit);

                Vector2 endWorld = hasPhysicalHit ? primaryRayHit.WorldPos : maxEndWorld;
                float physicalDistPx = hasPhysicalHit
                    ? Vector2.Distance(startWorld, primaryRayHit.WorldPos)
                    : ArcMaxRangePx;

                // 2. Hostile shield interception along [startWorld, endWorld] (with outward friendly passthrough!)
                int effectiveQuality = SyncChildWeaponQuality(emitterItem, user);
                float qualityMult = ComputeWeaponQualityMultiplier(
                    emitterItem.GetQualityModifier(Quality.StatType.FirepowerMultiplier),
                    effectiveQuality);
                float rangedScaleMult = (qualityMult + (user?.GetStatValue(StatTypes.RangedAttackMultiplier) ?? 0f)) *
                                        Math.Max(0.1f, weapon.WeaponDamageModifier);

                bool hitShieldBlocked = TryInterceptHostileShieldAlongRay(
                    startWorld,
                    unitDir,
                    physicalDistPx,
                    user,
                    emitterItem.Submarine,
                    profile,
                    qualityMult,
                    out Vector2 shieldHitPos,
                    out bool shieldAbsorbedFully,
                    out float shieldOverflowRatio);

                bool anyOverload = false;
                Vector2 chain1World = Vector2.Zero;
                Vector2 chain2World = Vector2.Zero;
                byte chainCount = 0;

                if (hitShieldBlocked)
                {
                    anyOverload = true;
                    if (shieldAbsorbedFully)
                    {
                        endWorld = shieldHitPos;
                        EmitArcVfx(emitterItem, startWorld, endWorld, 0, Vector2.Zero, Vector2.Zero, anyOverload, profile);
                        return;
                    }
                }

                float postShieldScale = hitShieldBlocked ? Math.Clamp(shieldOverflowRatio, 0f, 1f) : 1.0f;

                // 3. Apply primary hit damage & resolve chain-arc anchor
                uint primaryEntityKey = 0u;
                Submarine? primaryAnchorSub = emitterItem.Submarine;
                bool allowChainArc = false;

                if (hasPhysicalHit && primaryRayHit.Fixture?.Body != null && postShieldScale > 0.001f)
                {
                    object? ud = primaryRayHit.Fixture.Body.UserData;
                    Character? hitChar = null;
                    Limb? hitLimb = null;
                    Item? hitItem = null;

                    if (ud is Limb limb && limb.character != null)
                    {
                        hitLimb = limb;
                        hitChar = limb.character;
                    }
                    else if (ud is Character ch)
                    {
                        hitChar = ch;
                        hitLimb = ch.AnimController?.MainLimb;
                    }
                    else
                    {
                        hitItem = (ud as Item) ?? TriggerComponent.GetTriggerComponentItem(primaryRayHit.Fixture);
                    }

                    if (hitChar != null && !hitChar.Removed && !hitChar.IsDead && !ReferenceEquals(hitChar, user))
                    {
                        if (!PersonalShieldManager.IsDisallowedFriendlyFireForPair(hitChar, user))
                        {
                            ArcTargetOverloadKind overloadKind = ClassifyArcTargetOverload(hitChar);
                            if (overloadKind != ArcTargetOverloadKind.None) { anyOverload = true; }

                            ArcDamageParams dmg = ComputeArcDamageParams(
                                overloadKind: overloadKind,
                                profile: profile,
                                hopMultiplier: postShieldScale,
                                rangedScaleMult: rangedScaleMult,
                                isPrimary: true);

                            ApplyArcCharacterDamage(hitChar, hitLimb, endWorld, unitDir, user, dmg, overloadKind);

                            primaryEntityKey = EncodeCharacterKey(hitChar.ID);
                            primaryAnchorSub = hitChar.Submarine;
                            allowChainArc = !IsFriendlyToUser(user, hitChar);
                        }
                    }
                    else if (hitItem != null && IsHostileAlienDevice(hitItem, user))
                    {
                        anyOverload = true;
                        ArcDamageParams dmg = ComputeArcDamageParams(
                            isAlienOrMachine: true,
                            profile: profile,
                            hopMultiplier: postShieldScale,
                            rangedScaleMult: rangedScaleMult,
                            isPrimary: true);

                        ApplyArcAlienDeviceDamage(hitItem, dmg.DeviceDamage * postShieldScale);

                        primaryEntityKey = EncodeItemKey(hitItem.ID);
                        primaryAnchorSub = hitItem.Submarine;
                        allowChainArc = true;
                    }
                }

                // 4. Team-safe 2-hop chain-arc (220 px radius, 0.65x / 0.45x falloff, scaled by postShieldScale)
                if (allowChainArc && postShieldScale > 0.001f)
                {
                    ExecuteTeamSafeChainArc(
                        primaryAnchorWorld: endWorld,
                        primaryAnchorSub: primaryAnchorSub,
                        primaryEntityKey: primaryEntityKey,
                        user: user,
                        profile: profile,
                        rangedScaleMult: rangedScaleMult,
                        damageScale: postShieldScale,
                        ref anyOverload,
                        out chainCount,
                        out chain1World,
                        out chain2World);
                }

                EmitArcVfx(emitterItem, startWorld, endWorld, chainCount, chain1World, chain2World, anyOverload, profile);
            }
            finally
            {
                _scratchIgnoredBodies.Clear();
                _scratchRayHits.Clear();
                _scratchCandidates.Clear();
                _scratchSelectedHops.Clear();
                _scratchCharLookup.Clear();
                _scratchItemLookup.Clear();
                _scratchAfflictions.Clear();
                _activeRayEmitter = null;
                _activeRayUser = null;
                _activeRaySub = null;
            }
        }

        private void AddHeldItemPusherToIgnored(Item? held)
        {
            var pusher = held?.GetComponent<Holdable>()?.Pusher?.FarseerBody;
            if (pusher != null)
            {
                _scratchIgnoredBodies.Add(pusher);
            }
        }

        private void PerformMultiSubArcRaycast(
            Item emitterItem,
            Character? user,
            Vector2 startWorld,
            Vector2 endWorld,
            out RayHitRecord bestHit,
            out bool foundHit)
        {
            bestHit = default;
            foundHit = false;
            _scratchRayHits.Clear();

            if (GameMain.World == null) { return; }

            Vector2 startSimWorld = ConvertUnits.ToSimUnits(startWorld);
            Vector2 endSimWorld = ConvertUnits.ToSimUnits(endWorld);
            Submarine? originSub = emitterItem.Submarine;

            // 1. Origin submarine local space
            if (originSub != null && !originSub.Removed)
            {
                CastArcRayInSpace(
                    emitterItem,
                    user,
                    startSimWorld - originSub.SimPosition,
                    endSimWorld - originSub.SimPosition,
                    originSub);
            }

            // 2. Open world space (exterior hulls, open-water creatures, level Voronoi walls)
            CastArcRayInSpace(emitterItem, user, startSimWorld, endSimWorld, null);

            // 3. Other loaded submarines / ruins whose world AABB intersects the ray AABB
            var loadedSubs = Submarine.Loaded;
            if (loadedSubs != null && loadedSubs.Count > 0)
            {
                float rayMinX = Math.Min(startWorld.X, endWorld.X) - 64f;
                float rayMaxX = Math.Max(startWorld.X, endWorld.X) + 64f;
                float rayMinY = Math.Min(startWorld.Y, endWorld.Y) - 64f;
                float rayMaxY = Math.Max(startWorld.Y, endWorld.Y) + 64f;

                for (int i = 0; i < loadedSubs.Count; i++)
                {
                    Submarine? otherSub = loadedSubs[i];
                    if (otherSub == null || otherSub.Removed || ReferenceEquals(otherSub, originSub))
                    {
                        continue;
                    }

                    Rectangle borders = otherSub.Borders;
                    if (borders.Width > 0 && borders.Height > 0)
                    {
                        Vector2 subPos = otherSub.WorldPosition;
                        float subMinX = subPos.X + borders.X;
                        float subMaxX = subMinX + borders.Width;
                        float subMaxY = subPos.Y + borders.Y;
                        float subMinY = subMaxY - borders.Height;
                        if (rayMaxX < subMinX || rayMinX > subMaxX || rayMaxY < subMinY || rayMinY > subMaxY)
                        {
                            continue;
                        }
                    }

                    CastArcRayInSpace(
                        emitterItem,
                        user,
                        startSimWorld - otherSub.SimPosition,
                        endSimWorld - otherSub.SimPosition,
                        otherSub);
                }
            }

            if (_scratchRayHits.Count == 0) { return; }

            float minFraction = float.MaxValue;
            int bestIdx = -1;
            for (int i = 0; i < _scratchRayHits.Count; i++)
            {
                if (_scratchRayHits[i].Fraction < minFraction)
                {
                    minFraction = _scratchRayHits[i].Fraction;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                bestHit = _scratchRayHits[bestIdx];
                foundHit = true;
            }
        }

        private void CastArcRayInSpace(
            Item emitterItem,
            Character? user,
            Vector2 rayStartSim,
            Vector2 rayEndSim,
            Submarine? sub)
        {
            if (Vector2.DistanceSquared(rayStartSim, rayEndSim) < 1e-6f) { return; }

            _activeRayEmitter = emitterItem;
            _activeRayUser = user;
            _activeRaySub = sub;
            try
            {
                GameMain.World.RayCast(_arcRayCallback, rayStartSim, rayEndSim, ArcRayCollisionCategories);
            }
            finally
            {
                _activeRayEmitter = null;
                _activeRayUser = null;
                _activeRaySub = null;
            }
        }

        private float OnArcRayHit(Fixture fixture, Vector2 point, Vector2 normal, float fraction)
        {
            if (fixture?.Body == null || fixture.IsSensor) { return -1f; }
            if (_scratchIgnoredBodies.Contains(fixture.Body)) { return -1f; }

            object? ud = fixture.Body.UserData;
            if (ud is LevelObject levelObj && (levelObj.Prefab == null || !levelObj.Prefab.TakeLevelWallDamage)) { return -1f; }
            if (ud is VineTile || ud is Gap || ud is Hull || fixture.UserData is Hull || ud as string == "ruinroom")
            {
                return -1f;
            }
            if (ud is Holdable { CanPush: false }) { return -1f; }

            if (fixture.CollidesWith == Category.None && fixture.CollisionCategories != Category.Cat10)
            {
                return -1f;
            }

            Submarine? sub = _activeRaySub;
            // Submarine coordinate space filtering (prevents ghost hits across sub/world boundaries)
            if (sub != null)
            {
                if (ud is Voronoi2.VoronoiCell) { return -1f; }
                if (ud is Entity ent && ent.Submarine != sub) { return -1f; }
                if (ud is Limb { character: var limbChar } && limbChar?.Submarine != sub) { return -1f; }
                if (fixture.Body == Level.Loaded?.TopBarrier || fixture.Body == Level.Loaded?.BottomBarrier)
                {
                    return -1f;
                }
            }
            else
            {
                if (ud is Entity ent && ent.Submarine != null) { return -1f; }
                if (ud is Limb { character: var limbChar } && limbChar?.Submarine != null) { return -1f; }
            }

            Item? emitterItem = _activeRayEmitter;
            Character? user = _activeRayUser;

            Item? hitItem = (ud as Item) ?? TriggerComponent.GetTriggerComponentItem(fixture);
            if (hitItem != null)
            {
                if (ReferenceEquals(hitItem, emitterItem) || hitItem.Removed || hitItem.Condition <= 0f)
                {
                    return -1f;
                }
                bool damageable = (hitItem.Prefab != null && hitItem.Prefab.DamagedByProjectiles) ||
                                  hitItem.GetComponent<Door>() != null ||
                                  IsHostileAlienDevice(hitItem, user);
                if (!damageable)
                {
                    return -1f;
                }
            }

            if (ud is Limb { character: var ch } && (ch == null || ch.Removed || ch.IsDead || ReferenceEquals(ch, user)))
            {
                return -1f;
            }
            if (ud is Character directCh && (directCh.Removed || directCh.IsDead || ReferenceEquals(directCh, user)))
            {
                return -1f;
            }

            Vector2 worldPos = ConvertUnits.ToDisplayUnits(sub != null ? (point + sub.SimPosition) : point);
            if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Y)) { return -1f; }

            _scratchRayHits.Add(new RayHitRecord
            {
                Fixture = fixture,
                WorldPos = worldPos,
                Fraction = Math.Clamp(fraction, 0f, 1f)
            });

            return 1f;
        }

        private static bool TryInterceptHostileShieldAlongRay(
            Vector2 startWorld,
            Vector2 unitDir,
            float maxDistPx,
            Character? attacker,
            Submarine? launchSub,
            FuelRodProfile profile,
            float qualityMult,
            out Vector2 bestHitPos,
            out bool absorbedFully,
            out float overflowRatio)
        {
            bestHitPos = startWorld + unitDir * maxDistPx;
            absorbedFully = false;
            overflowRatio = 1.0f;

            if (ShieldStateStore.ActiveSubShields.Count == 0 &&
                ShieldStateStore.ActiveDomes.Count == 0 &&
                ShieldStateStore.ActivePersonalShields.Count == 0)
            {
                return false;
            }

            float bestT = maxDistPx;
            Submarine? bestCoreSub = null;
            ShieldRuntimeState? bestSubTurret = null;
            float bestSubTurretAngle = 0f;
            ShieldRuntimeState? bestDome = null;
            ShieldRuntimeState? bestPersonalBarrier = null;
            float bestPersonalAngleDeg = 0f;

            // 1. Submarine Core 360 / Phase-EMP envelopes & Turret umbrellas
            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count > 0)
            {
                float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                var loadedSubs = Submarine.Loaded;
                if (loadedSubs != null)
                {
                    for (int i = 0; i < loadedSubs.Count; i++)
                    {
                        var sub = loadedSubs[i];
                        if (sub == null || sub.Removed || IsFriendlySub(sub, attacker)) { continue; }
                        if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out ShieldMath.SubmarineEnvelope env)) { continue; }
                        if (!ShieldMath.TryIntersectRayRoundedBox(startWorld, unitDir, bestT, in env, out Vector2 hitPos, out float distPx, out _))
                        {
                            continue;
                        }
                        if (distPx >= bestT) { continue; }

                        bool anyCoreCovers = false;
                        for (int j = 0; j < subShields.Count; j++)
                        {
                            var st = subShields[j];
                            if (st?.Item != null && !st.Item.Removed && st.IsOperational &&
                                st.ShieldDef.Category != ShieldCategory.SubmarineDirectional &&
                                ReferenceEquals(st.Item.Submarine, sub) &&
                                SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitPos, out _))
                            {
                                anyCoreCovers = true;
                                break;
                            }
                        }
                        if (!anyCoreCovers) { continue; }

                        bestT = distPx;
                        bestHitPos = hitPos;
                        bestCoreSub = sub;
                        bestSubTurret = null;
                        bestDome = null;
                        bestPersonalBarrier = null;
                    }
                }

                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional) { continue; }
                    var ownerSub = st.Item.Submarine;
                    if (ownerSub == null || ownerSub.Removed || IsFriendlySub(ownerSub, attacker)) { continue; }

                    SubmarineShieldManager.GetTurretMountLimits(
                        st, out float mountCenterDeg, out float mountSweepDeg, out float effectiveArcDeg, out float localRadiusPx);
                    ShieldMath.ResolveTurretArc(
                        st.FacingAngleDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg,
                        out float resolvedFacingDeg, out float resolvedArcDeg);
                    Vector2 turretOrigin = SubmarineShieldManager.GetTurretShieldOriginWorldPos(st.Item);
                    if (!ShieldMath.TryIntersectRayTurretArc(
                        startWorld, unitDir, bestT, turretOrigin, localRadiusPx,
                        resolvedFacingDeg, resolvedArcDeg, out Vector2 hitPos, out float distPx, out float hitAngleDeg))
                    {
                        continue;
                    }
                    if (distPx >= bestT) { continue; }

                    bestT = distPx;
                    bestHitPos = hitPos;
                    bestCoreSub = null;
                    bestSubTurret = st;
                    bestSubTurretAngle = hitAngleDeg;
                    bestDome = null;
                    bestPersonalBarrier = null;
                }
            }

            // 2. Sanctuary Deployable Domes (one-way outward friendly passthrough)
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || dome.Item.Removed || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                float radius = dome.DomeRadiusPx > 1f
                    ? dome.DomeRadiusPx
                    : (dome.ShieldDef.RadiusPx > 1f ? dome.ShieldDef.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx);
                Vector2 center = dome.Item.WorldPosition;

                if (!ShieldMath.TryIntersectRayCircle(startWorld, unitDir, bestT, center, radius, out Vector2 hitPos, out float tNorm))
                {
                    continue;
                }
                float distPx = tNorm * bestT;
                if (distPx >= bestT) { continue; }

                CharacterTeamType domeTeam = PersonalShieldManager.ResolveDomeOwnerTeam(dome);
                bool isFriendly = ShieldManagerHelpers.IsCharacterFriendlyToTeam(attacker, domeTeam) ||
                                  (attacker == null && launchSub != null && ShieldManagerHelpers.IsTeamFriendlyToTeam(launchSub.TeamID, domeTeam));
                if (isFriendly) { continue; }

                bestT = distPx;
                bestHitPos = hitPos;
                bestCoreSub = null;
                bestSubTurret = null;
                bestDome = dome;
                bestPersonalBarrier = null;
            }

            // 3. Actively raised Personal Directional Barriers & Heavy Bulwark Prosthetic Arcs
            var personal = ShieldStateStore.ActivePersonalShields;
            Vector2 endWorld = startWorld + unitDir * bestT;
            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }

                if (PersonalShieldManager.TryResolveActiveStraightBarrier(
                        st, attacker, unitDir, out Character? bearer,
                        out Vector2 faceCenter, out Vector2 forward, out Vector2 edgeAxis, out float halfH) &&
                    bearer != null && !IsFriendlyToUser(attacker, bearer))
                {
                    float halfSpan = halfH + 6f;
                    if (ShieldMath.TryIntersectSegments(
                            startWorld, endWorld,
                            faceCenter - edgeAxis * halfSpan,
                            faceCenter + edgeAxis * halfSpan,
                            out Vector2 hitPos, out float tNorm))
                    {
                        float distPx = tNorm * bestT;
                        if (distPx < bestT)
                        {
                            bestT = distPx;
                            endWorld = startWorld + unitDir * bestT;
                            bestHitPos = hitPos;
                            bestCoreSub = null;
                            bestSubTurret = null;
                            bestDome = null;
                            bestPersonalBarrier = st;
                            bestPersonalAngleDeg = ShieldMath.VectorToAngleDeg(forward);
                        }
                    }
                    continue;
                }

                if (PersonalShieldManager.TryResolveActiveProstheticBulwark(
                        st, attacker, out Character? bulwarkBearer, out _,
                        out Vector2 arcCenter, out Vector2 aimDir, out float facingDeg, out float radiusPx, out float arcWidthDeg) &&
                    bulwarkBearer != null)
                {
                    if (!ShieldMath.TryIntersectRayTurretArc(
                            startWorld, unitDir, bestT, arcCenter, radiusPx,
                            facingDeg, arcWidthDeg, out Vector2 hitPos, out float distPx, out float hitAngleDeg))
                    {
                        continue;
                    }
                    if (distPx >= bestT) { continue; }

                    bool isFriendly = PersonalShieldManager.IsFriendlyToBearer(bulwarkBearer, attacker, launchSub);
                    if (isFriendly) { continue; }

                    bestT = distPx;
                    endWorld = startWorld + unitDir * bestT;
                    bestHitPos = hitPos;
                    bestCoreSub = null;
                    bestSubTurret = null;
                    bestDome = null;
                    bestPersonalBarrier = st;
                    bestPersonalAngleDeg = hitAngleDeg;
                }
            }

            if (bestCoreSub == null && bestSubTurret == null && bestDome == null && bestPersonalBarrier == null)
            {
                return false;
            }

            float safeQuality = float.IsFinite(qualityMult) ? Math.Clamp(qualityMult, 0.5f, 3.0f) : 1.0f;
            float shieldRawDmg = (profile.IsPowered ? profile.ArcShieldHitRaw : ArcShieldHitRawStd) * safeQuality;
            float overflow = 1.0f;

            if (bestCoreSub != null && SubmarineShieldManager.Instance != null)
            {
                // Delegate to SubmarineShieldManager so Phase-Null EMP/Energy priority and stacked core cascading apply!
                SubmarineShieldManager.Instance.TryInterceptSubmarineAttack(
                    bestCoreSub,
                    bestHitPos,
                    startWorld,
                    shieldRawDmg,
                    isEmp: true,
                    isEnergy: true,
                    isCrushDepth: false,
                    attacker: attacker,
                    out _,
                    out overflow);
            }
            else if (bestSubTurret != null && SubmarineShieldManager.Instance != null)
            {
                var res = SubmarineShieldManager.Instance.ApplySubmarineShieldDamage(
                    bestSubTurret, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, bestSubTurretAngle);
                overflow = res.OverflowRatio;
            }
            else if (bestDome != null && PersonalShieldManager.Instance != null)
            {
                float ang = ShieldMath.VectorToAngleDeg(bestHitPos - bestDome.Item.WorldPosition);
                var res = PersonalShieldManager.Instance.ApplyDamageToShieldState(
                    bestDome, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, ang, 1.0f);
                overflow = res.OverflowRatio;
            }
            else if (bestPersonalBarrier != null && PersonalShieldManager.Instance != null)
            {
                var res = PersonalShieldManager.Instance.ApplyDamageToShieldState(
                    bestPersonalBarrier, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, bestPersonalAngleDeg, 1.0f);
                overflow = res.OverflowRatio;
            }

            overflowRatio = Math.Clamp(overflow, 0f, 1f);
            absorbedFully = overflowRatio <= 0.001f;
            return true;
        }

        private static bool HasClearChainLos(Vector2 fromWorld, Vector2 toWorld, Submarine? sub)
        {
            if (GameMain.World == null) { return true; }
            Vector2 subSim = sub != null && !sub.Removed ? sub.SimPosition : Vector2.Zero;
            Vector2 fromSim = ConvertUnits.ToSimUnits(fromWorld) - subSim;
            Vector2 toSim = ConvertUnits.ToSimUnits(toWorld) - subSim;
            if (Vector2.DistanceSquared(fromSim, toSim) < 1e-4f) { return true; }
            return Submarine.PickBody(fromSim, toSim, null, CollisionWallOrLevel, ignoreSensors: true) == null;
        }

        private void ExecuteTeamSafeChainArc(
            Vector2 primaryAnchorWorld,
            Submarine? primaryAnchorSub,
            uint primaryEntityKey,
            Character? user,
            FuelRodProfile profile,
            float rangedScaleMult,
            float damageScale,
            ref bool anyOverload,
            out byte chainCount,
            out Vector2 chain1World,
            out Vector2 chain2World)
        {
            chainCount = 0;
            chain1World = Vector2.Zero;
            chain2World = Vector2.Zero;

            _scratchCandidates.Clear();
            _scratchSelectedHops.Clear();
            _scratchCharLookup.Clear();
            _scratchItemLookup.Clear();

            try
            {
                // Pre-cull radius = ArcMaxChainHops * ArcChainRangePx (440 px) around primary hit
                float maxSearchDist = ArcChainRangePx * ArcMaxChainHops + 32f;
                float maxSearchSq = maxSearchDist * maxSearchDist;
                float firstHopRangeSq = ArcChainRangePx * ArcChainRangePx;

                // 1. Gather hostile characters on the same submarine/open-water space (strictly skipping allies & wall-occluded 1st-hop targets)
                var chars = Character.CharacterList;
                if (chars != null)
                {
                    for (int i = 0; i < chars.Count; i++)
                    {
                        var ch = chars[i];
                        if (ch == null || ch.Removed || ch.IsDead) { continue; }
                        if (!ReferenceEquals(ch.Submarine, primaryAnchorSub)) { continue; }
                        if (IsFriendlyToUser(user, ch)) { continue; }

                        Vector2 pos = ch.WorldPosition;
                        float distSq = Vector2.DistanceSquared(primaryAnchorWorld, pos);
                        if (distSq > maxSearchSq) { continue; }

                        uint key = EncodeCharacterKey(ch.ID);
                        if (key == primaryEntityKey) { continue; }

                        if (distSq <= firstHopRangeSq && !HasClearChainLos(primaryAnchorWorld, pos, primaryAnchorSub))
                        {
                            continue;
                        }

                        int priority = IsAlienOrMachineTarget(ch) ? 0 : 2;
                        _scratchCandidates.Add(new ArcChainCandidate(key, pos, priority));
                        _scratchCharLookup[key] = ch;
                    }
                }

                // 2. Gather hostile alien ruin devices ONLY inside ruins or when primary hit was a hostile alien device
                // (avoids scanning 2000-5000+ global Item.ItemList entries on normal non-ruin shots)
                bool scanAlienDevices = (primaryAnchorSub?.Info?.IsRuin ?? false) || (primaryEntityKey & 0x20000000u) != 0u;
                var items = scanAlienDevices ? Item.ItemList : null;
                if (items != null)
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var it = items[i];
                        if (it == null || it.Removed || !ReferenceEquals(it.Submarine, primaryAnchorSub)) { continue; }
                        if (!IsHostileAlienDevice(it, user)) { continue; }

                        Vector2 pos = it.WorldPosition;
                        float distSq = Vector2.DistanceSquared(primaryAnchorWorld, pos);
                        if (distSq > maxSearchSq) { continue; }

                        uint key = EncodeItemKey(it.ID);
                        if (key == primaryEntityKey) { continue; }

                        if (distSq <= firstHopRangeSq && !HasClearChainLos(primaryAnchorWorld, pos, primaryAnchorSub))
                        {
                            continue;
                        }

                        _scratchCandidates.Add(new ArcChainCandidate(key, pos, priority: 1));
                        _scratchItemLookup[key] = it;
                    }
                }

                if (_scratchCandidates.Count == 0) { return; }

                SelectArcChainHops(
                    primaryAnchorWorld,
                    primaryEntityKey,
                    _scratchCandidates,
                    ArcMaxChainHops,
                    ArcChainRangePx,
                    _scratchSelectedHops);

                Vector2 prevPos = primaryAnchorWorld;
                for (int i = 0; i < _scratchSelectedHops.Count; i++)
                {
                    var hop = _scratchSelectedHops[i];
                    if (!HasClearChainLos(prevPos, hop.WorldPos, primaryAnchorSub))
                    {
                        break;
                    }

                    Vector2 hopDir = hop.WorldPos - prevPos;
                    Vector2 unitHopDir = hopDir.LengthSquared() > 1f ? Vector2.Normalize(hopDir) : Vector2.UnitX;
                    float effectiveHopScale = hop.FalloffMultiplier * damageScale;

                    if (_scratchCharLookup.TryGetValue(hop.EntityKey, out Character? targetChar) &&
                        targetChar != null && !targetChar.Removed && !targetChar.IsDead)
                    {
                        ArcTargetOverloadKind overloadKind = ClassifyArcTargetOverload(targetChar);
                        if (overloadKind != ArcTargetOverloadKind.None) { anyOverload = true; }

                        ArcDamageParams dmg = ComputeArcDamageParams(
                            overloadKind: overloadKind,
                            profile: profile,
                            hopMultiplier: effectiveHopScale,
                            rangedScaleMult: rangedScaleMult,
                            isPrimary: false);

                        ApplyArcCharacterDamage(
                            targetChar,
                            targetChar.AnimController?.MainLimb,
                            hop.WorldPos,
                            unitHopDir,
                            user,
                            dmg,
                            overloadKind);
                    }
                    else if (_scratchItemLookup.TryGetValue(hop.EntityKey, out Item? targetItem) &&
                             targetItem != null && !targetItem.Removed && targetItem.Condition > 0f)
                    {
                        anyOverload = true;
                        ArcDamageParams dmg = ComputeArcDamageParams(
                            overloadKind: ArcTargetOverloadKind.FullAlienOrMachine,
                            profile: profile,
                            hopMultiplier: effectiveHopScale,
                            rangedScaleMult: rangedScaleMult,
                            isPrimary: false);

                        ApplyArcAlienDeviceDamage(targetItem, dmg.DeviceDamage * effectiveHopScale);
                    }

                    if (chainCount == 0) { chain1World = hop.WorldPos; }
                    else if (chainCount == 1) { chain2World = hop.WorldPos; }
                    chainCount++;
                    prevPos = hop.WorldPos;
                }
            }
            finally
            {
                _scratchCandidates.Clear();
                _scratchSelectedHops.Clear();
                _scratchCharLookup.Clear();
                _scratchItemLookup.Clear();
            }
        }

        private void ApplyArcCharacterDamage(
            Character target,
            Limb? targetLimb,
            Vector2 hitWorldPos,
            Vector2 unitDir,
            Character? attacker,
            ArcDamageParams dmg,
            ArcTargetOverloadKind overloadKind)
        {
            if (PersonalShieldManager.IsDisallowedFriendlyFireForPair(target, attacker)) { return; }

            Limb? limb = (targetLimb != null && !targetLimb.Removed)
                ? targetLimb
                : target.AnimController?.MainLimb;
            if (limb == null || limb.Removed) { return; }

            _scratchAfflictions.Clear();
            try
            {
                TryAddAffliction(_scratchAfflictions, AffIdElectricShock, dmg.ElectricShock, attacker);
                TryAddAffliction(_scratchAfflictions, AffIdBurn, dmg.Burn, attacker);
                if (dmg.InternalDamage > 0.01f)
                {
                    TryAddAffliction(_scratchAfflictions, AffIdInternalDamage, dmg.InternalDamage, attacker);
                }
                if (dmg.Emp > 0.01f)
                {
                    TryAddAffliction(_scratchAfflictions, AffIdEmp, dmg.Emp, attacker);
                }

                if (_scratchAfflictions.Count == 0) { return; }

                float penetration = overloadKind == ArcTargetOverloadKind.FullAlienOrMachine
                    ? 0.50f
                    : (overloadKind == ArcTargetOverloadKind.PartialEmpVulnerable ? 0.35f : 0.20f);
                target.DamageLimb(
                    worldPosition: hitWorldPos,
                    hitLimb: limb,
                    afflictions: _scratchAfflictions,
                    stun: dmg.Stun,
                    playSound: false,
                    attackImpulse: unitDir * 3.5f,
                    attacker: attacker,
                    damageMultiplier: 1.0f,
                    allowStacking: true,
                    penetration: penetration);
            }
            finally
            {
                _scratchAfflictions.Clear();
            }
        }

        private static void ApplyArcAlienDeviceDamage(Item alienDevice, float damage)
        {
            if (alienDevice == null || alienDevice.Removed || alienDevice.Indestructible || damage <= 0f)
            {
                return;
            }

            alienDevice.Condition = Math.Max(0f, alienDevice.Condition - damage);

            // Cap stored energy drain on alien generators (e.g. aliengenerator_new PowerContainer) to 35% of max capacity per shot
            var powerContainer = alienDevice.GetComponent<PowerContainer>();
            if (powerContainer != null && powerContainer.Charge > 0f)
            {
                powerContainer.Charge = ComputePostArcGeneratorCharge(powerContainer.Charge, powerContainer.Capacity);
            }
        }

        private static void EmitArcVfx(
            Item emitterItem,
            Vector2 startWorld,
            Vector2 endWorld,
            byte chainCount,
            Vector2 chain1World,
            Vector2 chain2World,
            bool isOverload,
            FuelRodProfile profile)
        {
            byte flags = 0;
            if (isOverload) { flags |= AegisCyberArcPacket.FlagOverloadOrDisrupt; }
            if (profile.IsFulgurium) { flags |= AegisCyberArcPacket.FlagFulgurium; }
            if (profile.IsDarkCore) { flags |= AegisCyberArcPacket.FlagDarkCore; }

            Color color = isOverload
                ? (profile.IsDarkCore ? profile.PrimaryColor : Color.Lerp(profile.PrimaryColor, profile.EdgeColor, 0.25f))
                : profile.PrimaryColor;

            ShieldEventHub.RaiseCyberWeaponVfx(new CyberWeaponVfxEventArgs(
                itemId: emitterItem.ID,
                flags: flags,
                startWorld: startWorld,
                endWorld: endWorld,
                chainCount: chainCount,
                chain1World: chain1World,
                chain2World: chain2World,
                arcColor: color));
        }

        // ---- Shared Internal Utility Helpers ----

        private static uint EncodeCharacterKey(ushort charId) => 0x10000000u | charId;
        private static uint EncodeItemKey(ushort itemId) => 0x20000000u | itemId;

        private static float ConsumeContainedFuelRodCondition(Item weaponItem, float amount)
        {
            return ShieldManagerHelpers.ConsumeContainedItemCondition(
                weaponItem,
                amount,
                IsFuelRodFilter,
                PersonalShieldManager.BatterySnapZeroThreshold);
        }

        private static void TryAddAffliction(List<Affliction> list, Identifier id, float strength, Character? source)
        {
            if (!float.IsFinite(strength) || strength <= 0.001f) { return; }
            if (AfflictionPrefab.Prefabs.TryGet(id, out AfflictionPrefab? prefab) && prefab != null)
            {
                list.Add(prefab.Instantiate(strength, source));
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Unified status classification for submarine, outpost, and personal shield management UIs.
    /// </summary>
    public enum ShieldStatusKind
    {
        Off,
        Online,
        Recharging,
        Overcharged,
        LowVoltage,
        Collapsed,
        EmpDisrupted,
        ArmedStandby,
        Sealing,
        Interference,
        NoBattery
    }

    /// <summary>
    /// Per-item runtime shield state attached via <see cref="ConditionalWeakTable{TKey, TValue}"/>
    /// (uses standard vanilla XML components for 100% save/sub compatibility and GC-safe item cleanup).
    /// </summary>
    public sealed class ShieldRuntimeState
    {
        public Item Item { get; }
        public ShieldDefinition ShieldDef { get; set; }

        public float CurrentHp { get; set; }
        public float MaxHp { get; set; }
        public float RechargeDelayTimer { get; set; }
        public float LockoutTimer { get; set; }
        public float EmpLockoutTimer { get; set; }

        public float FacingAngleDeg { get; set; }
        public float MountCenterDeg { get; set; } = 90f;
        public float MountSweepDeg { get; set; } = 180f;
        public bool HasExplicitMountLimits { get; set; }
        public float DomeRadiusPx { get; set; } = 180f;
        public bool FixedMode { get; set; }
        public bool IsEnabled { get; set; } = true;
        public bool OverchargeMode { get; set; }
        public bool FocusMode { get; set; }
        public bool IsAimProjecting { get; set; }

        public float PhaseCharge { get; set; }
        public float RechargeRatePct { get; set; } = 1.0f;
        public float LastImpactAngleDeg { get; set; }
        public double LastHitTime { get; set; } = -999.0;
        public Vector2 LastHitWorldPos { get; set; }
        public bool IsInterferenceDisabled { get; set; }
        public bool DirtyFlag { get; set; } = true;

        /// <summary>Persisted faction/team ownership for DeployableDome so player domes remain friendly in wrecks/beacons/pirate subs.</summary>
        public CharacterTeamType OwnerTeam { get; set; } = CharacterTeamType.Team1;
        public bool HasExplicitOwnerTeam { get; set; }

        /// <summary>Turret-mounted Bastion Shield Emitter tier attached to an existing weapon turret (None for standalone prefabs).</summary>
        public TurretAddonTier TurretAddon { get; set; } = TurretAddonTier.None;
        public bool IsTurretAddon => TurretAddon != TurretAddonTier.None;

        private int _turretAddonQuality;

        /// <summary>Crafted Quality tier [0..3] of an installed Bastion Turret Shield Add-on module (0 when Normal or non-addon).</summary>
        public int TurretAddonQuality
        {
            get => _turretAddonQuality;
            set => _turretAddonQuality = Math.Clamp(value, 0, 3);
        }

        // Auxiliary runtime & telemetry fields (not persisted)
        public bool HasPower { get; set; } = false;
        public bool SyncedIsRecharging { get; set; }
        public bool HasFulguriumCell { get; set; }
        public bool IsUnderwater { get; set; }
        public bool AppliedPressureBoost { get; set; }
        public Character? OwnerCharacter { get; set; }
        public double LastSyncTime { get; set; } = -999.0;
        public double LastSignalEmitTime { get; set; } = -999.0;
        /// <summary>Last timestamp a continuous truthy signal toggled a DeployableDome via wiring (rising-edge debounce).</summary>
        public double LastToggleSignalTime { get; set; } = -999.0;
        public float GridBrownoutTimer { get; set; }
        /// <summary>Elapsed seconds of continuous RMB aim projection on ramp-up shields (e.g. Prosthetic Bulwark 0.35 s windup).</summary>
        public float AimProjectElapsedSec { get; set; }
        /// <summary>Remaining seconds of post-release movement anchor linger after dropping RMB on ImmobilizeWhileProjecting shields (0.50 s).</summary>
        public float AnchorLingerTimerSec { get; set; }
        /// <summary>Client-only prediction timestamp of last active aim frame for ImmobilizeWhileProjecting anchor linger.</summary>
        public double LastAimAnchorTime { get; set; } = -999.0;
        public bool NotifiedInterference { get; set; }
        public bool UiInitialized { get; set; }
        public float LastSyncedHp { get; set; } = -1f;
        public ushort LastSyncedFlags { get; set; }
        public float LastSyncedDomeRadius { get; set; } = -1f;
        public float LastSyncedFacingAngleDeg { get; set; } = -999f;
        public float LastSyncedPowerKw { get; set; } = -1f;

        /// <summary>Authoritative live electrical load in kW (0 when OFF).</summary>
        public float LivePowerDemandKw;

        /// <summary>Connected/inline shield capacitor charge percentage (0..100), or -1 when no capacitor is connected.</summary>
        public float LinkedCapacitorChargePct = -1f;

        /// <summary>Last sampled grid voltage ratio on the primary Powered component.</summary>
        public float LastVoltage;

        /// <summary>Active hull breaches currently sealed by a Hardlight Breach-Seal projector.</summary>
        public int ActiveSealedBreachCount;

        public ShieldRuntimeState(Item item, ShieldDefinition def)
        {
            Item = item;
            ShieldDef = def;
            IsEnabled = def.DefaultEnabled;
            if (ShieldDefinitions.IsTurretAddonDefinition(def))
            {
                TurretAddon = def.Identifier.Equals(ShieldDefinitions.IdTurretShieldAddonLarge, StringComparison.OrdinalIgnoreCase)
                    ? TurretAddonTier.Large
                    : TurretAddonTier.Small;
            }
            MountSweepDeg = (def.Category == ShieldCategory.SubmarineDirectional && !def.SupportsSteering)
                ? Math.Clamp(def.ArcWidthDegrees, 10f, 360f)
                : (def.DefaultSweepDegrees > 1f ? Math.Clamp(def.DefaultSweepDegrees, 10f, 360f) : 180f);
            DomeRadiusPx = def.RadiusPx > 1f ? def.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx;
            int initialQuality = ShieldDefinitions.IsTurretAddonDefinition(def)
                ? _turretAddonQuality
                : Math.Clamp(item?.Quality ?? 0, 0, 3);
            MaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, itemQuality: initialQuality);
            CurrentHp = MaxHp;
            LivePowerDemandKw = 0f;
            AppliedPressureBoost = false;
        }

        public float NormalizedCharge => MaxHp > 0.001f ? Math.Clamp(CurrentHp / MaxHp, 0f, 1f) : 0f;
        public bool IsCollapsed => LockoutTimer > 0f;
        public bool IsEmpDisrupted => EmpLockoutTimer > 0f;
        public bool IsOperational =>
            Item != null &&
            !Item.Removed &&
            IsEnabled &&
            !IsInterferenceDisabled &&
            HasPower &&
            LockoutTimer <= 0f &&
            EmpLockoutTimer <= 0f &&
            CurrentHp > 0.001f;

        public bool IsRechargingState =>
            AegisShieldsMod.IsAuthoritative
                ? (IsEnabled && HasPower && LockoutTimer <= 0f && EmpLockoutTimer <= 0f && CurrentHp < MaxHp - 0.5f && RechargeDelayTimer <= 0f)
                : SyncedIsRecharging;

        /// <summary>Returns the canonical UI status kind for this shield.</summary>
        public ShieldStatusKind GetStatusKind()
        {
            if (!IsEnabled) { return ShieldStatusKind.Off; }
            if (IsInterferenceDisabled) { return ShieldStatusKind.Interference; }
            if (EmpLockoutTimer > 0f) { return ShieldStatusKind.EmpDisrupted; }
            if (LockoutTimer > 0f) { return ShieldStatusKind.Collapsed; }
            if (!HasPower)
            {
                bool isBatteryPowered = ShieldDef != null &&
                    (ShieldDef.Category == ShieldCategory.PersonalDirectional ||
                     ShieldDef.Category == ShieldCategory.Personal360 ||
                     (ShieldDef.Category == ShieldCategory.DeployableDome && LastVoltage <= 0.01f && LivePowerDemandKw <= 0.01f));
                return isBatteryPowered ? ShieldStatusKind.NoBattery : ShieldStatusKind.LowVoltage;
            }

            if (ShieldDef != null && ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
            {
                if (ActiveSealedBreachCount > 0) { return ShieldStatusKind.Sealing; }
                if (IsRechargingState) { return ShieldStatusKind.Recharging; }
                return ShieldStatusKind.ArmedStandby;
            }

            if (OverchargeMode && CurrentHp > 0.001f) { return ShieldStatusKind.Overcharged; }
            if (IsRechargingState) { return ShieldStatusKind.Recharging; }
            return ShieldStatusKind.Online;
        }

        /// <summary>Quantizes live power demand kW into a compact ushort (1 kW steps, 0..65535 kW).</summary>
        public static ushort QuantizePowerKw(float kw)
        {
            if (!float.IsFinite(kw) || kw <= 0f) { return 0; }
            return (ushort)MathF.Round(Math.Clamp(kw, 0f, ushort.MaxValue));
        }

        /// <summary>Dequantizes a network-synced power demand ushort back to kW.</summary>
        public static float DequantizePowerKw(ushort quantized)
        {
            return quantized;
        }

        /// <summary>Quantizes linked capacitor charge % into a signed byte (-1 = none, 0..100 = percent).</summary>
        public static sbyte QuantizeCapacitorPct(float pct)
        {
            if (!float.IsFinite(pct) || pct < 0f) { return -1; }
            return (sbyte)MathF.Round(Math.Clamp(pct, 0f, 100f));
        }

        /// <summary>Dequantizes a network-synced capacitor percentage sbyte (-1f = none, 0..100f = percent).</summary>
        public static float DequantizeCapacitorPct(sbyte quantized)
        {
            return quantized < 0 ? -1f : quantized;
        }

        /// <summary>Quantizes recharge rate [0.1..1.0] into a compact percentage byte [10..100].</summary>
        public static byte QuantizeRechargePct(float rate)
        {
            if (!float.IsFinite(rate)) { return 100; }
            return (byte)MathF.Round(Math.Clamp(rate * 100f, 10f, 100f));
        }

        /// <summary>Dequantizes a network-synced recharge percentage byte [10..100] back to [0.1..1.0].</summary>
        public static float DequantizeRechargePct(byte quantized)
        {
            return Math.Clamp((int)quantized, 10, 100) / 100f;
        }

        /// <summary>Quantizes Sanctuary Dome radius [minR..maxR] into a single byte [0..255] (&lt;0.71 px resolution for 100..280 px).</summary>
        public static byte QuantizeDomeRadius(float radiusPx, float minR = 100f, float maxR = 280f)
        {
            float safeMin = float.IsFinite(minR) ? minR : 100f;
            float safeMax = float.IsFinite(maxR) ? Math.Max(safeMin, maxR) : Math.Max(safeMin, 280f);
            if (!float.IsFinite(radiusPx)) { return QuantizeDomeRadius(180f, safeMin, safeMax); }
            float span = Math.Max(1f, safeMax - safeMin);
            float t = Math.Clamp((radiusPx - safeMin) / span, 0f, 1f);
            return (byte)MathF.Round(t * 255f);
        }

        /// <summary>Dequantizes a network-synced Sanctuary Dome radius byte [0..255] back to [minR..maxR] px.</summary>
        public static float DequantizeDomeRadius(byte q, float minR = 100f, float maxR = 280f)
        {
            float safeMin = float.IsFinite(minR) ? minR : 100f;
            float safeMax = float.IsFinite(maxR) ? Math.Max(safeMin, maxR) : Math.Max(safeMin, 280f);
            float span = Math.Max(1f, safeMax - safeMin);
            return safeMin + (q / 255f) * span;
        }

        /// <summary>Bit offset for DeployableDome OwnerTeam encoding inside 16-bit packed state flags (bits 12..13).</summary>
        public const int FlagOwnerTeamShift = 12;

        /// <summary>Bit mask for DeployableDome OwnerTeam encoding inside 16-bit packed state flags (bits 12..13).</summary>
        public const ushort FlagOwnerTeamMask = 0x3000;

        /// <summary>Bit offset for TurretAddonTier encoding inside 16-bit packed state flags (bits 14..15).</summary>
        public const int FlagTurretAddonShift = 14;

        /// <summary>Bit mask for TurretAddonTier encoding inside 16-bit packed state flags (bits 14..15).</summary>
        public const ushort FlagTurretAddonMask = 0xC000;

        /// <summary>Bit index for the low bit (LSB) of 2-bit crafted TurretAddonQuality (0..3) inside packed state flags.</summary>
        public const int FlagTurretAddonQualityLoBit = 1;

        /// <summary>Bit index for the high bit (MSB) of 2-bit crafted TurretAddonQuality (0..3) inside packed state flags.</summary>
        public const int FlagTurretAddonQualityHiBit = 3;

        /// <summary>Bit mask covering reserved bits 1 and 3 used to encode TurretAddonQuality (0..3) inside packed state flags.</summary>
        public const ushort FlagTurretAddonQualityMask = (1 << FlagTurretAddonQualityLoBit) | (1 << FlagTurretAddonQualityHiBit);

        /// <summary>Encodes crafted TurretAddonQuality (0..3) into reserved bits 1 (LSB) and 3 (MSB).</summary>
        public static ushort EncodeTurretAddonQualityBits(int quality)
        {
            int q = Math.Clamp(quality, 0, 3);
            ushort bits = 0;
            if ((q & 1) != 0) { bits |= 1 << FlagTurretAddonQualityLoBit; }
            if ((q & 2) != 0) { bits |= 1 << FlagTurretAddonQualityHiBit; }
            return bits;
        }

        /// <summary>Decodes crafted TurretAddonQuality (0..3) from bits 1 (LSB) and 3 (MSB) of packed state flags.</summary>
        public static int DecodeTurretAddonQualityBits(ushort flags)
        {
            int lo = (flags & (1 << FlagTurretAddonQualityLoBit)) != 0 ? 1 : 0;
            int hi = (flags & (1 << FlagTurretAddonQualityHiBit)) != 0 ? 2 : 0;
            return lo | hi;
        }

        /// <summary>Encodes <see cref="TurretAddonTier"/> into bits 14..15 (0=None, 1=Small, 2=Large).</summary>
        public static ushort EncodeTurretAddonBits(TurretAddonTier tier)
        {
            return tier switch
            {
                TurretAddonTier.Small => (ushort)(1 << FlagTurretAddonShift),
                TurretAddonTier.Large => (ushort)(2 << FlagTurretAddonShift),
                _ => 0
            };
        }

        /// <summary>Decodes <see cref="TurretAddonTier"/> from bits 14..15 of packed state flags.</summary>
        public static TurretAddonTier DecodeTurretAddonBits(ushort flags)
        {
            int code = (flags >> FlagTurretAddonShift) & 0x3;
            return code switch
            {
                1 => TurretAddonTier.Small,
                2 => TurretAddonTier.Large,
                _ => TurretAddonTier.None
            };
        }

        /// <summary>Encodes DeployableDome <see cref="OwnerTeam"/> into bits 12..13 (0=unset, 1=Team1, 2=Team2, 3=FriendlyNPC).</summary>
        public static ushort EncodeOwnerTeamBits(CharacterTeamType team, bool hasExplicitOwnerTeam)
        {
            if (!hasExplicitOwnerTeam) { return 0; }
            return team switch
            {
                CharacterTeamType.Team1 => (ushort)(1 << FlagOwnerTeamShift),
                CharacterTeamType.Team2 => (ushort)(2 << FlagOwnerTeamShift),
                CharacterTeamType.FriendlyNPC => (ushort)(3 << FlagOwnerTeamShift),
                _ => 0
            };
        }

        /// <summary>Decodes DeployableDome <see cref="OwnerTeam"/> from bits 12..13 of packed state flags.</summary>
        public static bool TryDecodeOwnerTeamBits(ushort flags, out CharacterTeamType team)
        {
            int code = (flags >> FlagOwnerTeamShift) & 0x3;
            switch (code)
            {
                case 1:
                    team = CharacterTeamType.Team1;
                    return true;
                case 2:
                    team = CharacterTeamType.Team2;
                    return true;
                case 3:
                    team = CharacterTeamType.FriendlyNPC;
                    return true;
                default:
                    team = CharacterTeamType.None;
                    return false;
            }
        }

        /// <summary>
        /// Packs boolean mode &amp; status flags into a 16-bit bitmask
        /// (bit 0 IsEnabled, bit 1 TurretAddonQuality LSB, bit 2 FixedMode, bit 3 TurretAddonQuality MSB, bit 4 OverchargeMode,
        /// bit 5 IsInterferenceDisabled, bit 6 EmpLockout, bit 7 Collapsed, bit 8 FocusMode,
        /// bit 9 IsAimProjecting, bit 10 NoPower, bit 11 IsRecharging,
        /// bits 12..13 DeployableDome OwnerTeam [0=unset,1=Team1,2=Team2,3=FriendlyNPC],
        /// bits 14..15 TurretAddonTier [0=None,1=Small,2=Large]).
        /// </summary>
        public ushort PackStateFlags()
        {
            ushort f = 0;
            if (IsEnabled) { f |= 1 << 0; }
            // Bit 1: TurretAddonQuality LSB (packed below when TurretAddon != None)
            if (FixedMode) { f |= 1 << 2; }
            // Bit 3: TurretAddonQuality MSB (packed below when TurretAddon != None)
            if (OverchargeMode) { f |= 1 << 4; }
            if (IsInterferenceDisabled) { f |= 1 << 5; }
            if (EmpLockoutTimer > 0f) { f |= 1 << 6; }
            if (LockoutTimer > 0f) { f |= 1 << 7; }
            if (FocusMode) { f |= 1 << 8; }
            if (IsAimProjecting) { f |= 1 << 9; }
            if (!HasPower) { f |= 1 << 10; }
            if (IsEnabled && HasPower && LockoutTimer <= 0f && EmpLockoutTimer <= 0f &&
                CurrentHp < MaxHp - 0.5f && RechargeDelayTimer <= 0f)
            {
                f |= 1 << 11;
            }
            if (ShieldDef != null && ShieldDef.Category == ShieldCategory.DeployableDome && HasExplicitOwnerTeam)
            {
                f |= EncodeOwnerTeamBits(OwnerTeam, true);
            }
            if (TurretAddon != TurretAddonTier.None)
            {
                f |= EncodeTurretAddonBits(TurretAddon);
                if (_turretAddonQuality > 0)
                {
                    f |= EncodeTurretAddonQualityBits(_turretAddonQuality);
                }
            }
            return f;
        }

        /// <summary>Applies packed client-received state flags from authoritative server sync (legacy 5-arg overload).</summary>
        public void ApplySyncedState(float currentHp, float maxHp, ushort flags, float facingAngleDeg, float phaseCharge)
        {
            ApplySyncedState(currentHp, maxHp, flags, facingAngleDeg, phaseCharge, LivePowerDemandKw, LinkedCapacitorChargePct, RechargeRatePct);
        }

        /// <summary>Applies packed client-received state flags and live power/capacitor telemetry (legacy 7-arg overload).</summary>
        public void ApplySyncedState(
            float currentHp,
            float maxHp,
            ushort flags,
            float facingAngleDeg,
            float phaseCharge,
            float livePowerKw,
            float linkedCapPct)
        {
            ApplySyncedState(currentHp, maxHp, flags, facingAngleDeg, phaseCharge, livePowerKw, linkedCapPct, RechargeRatePct);
        }

        /// <summary>Applies full 16-bit flags, Focus Mode, recharge rate, and live power/capacitor telemetry from server sync.</summary>
        public void ApplySyncedState(
            float currentHp,
            float maxHp,
            ushort flags,
            float facingAngleDeg,
            float phaseCharge,
            float livePowerKw,
            float linkedCapPct,
            float rechargeRatePct)
        {
            float fallbackMaxHp = float.IsFinite(MaxHp) && MaxHp >= 1f ? MaxHp : 1f;
            MaxHp = float.IsFinite(maxHp) ? Math.Max(1f, maxHp) : fallbackMaxHp;
            CurrentHp = float.IsFinite(currentHp) ? Math.Clamp(currentHp, 0f, MaxHp) : 0f;
            FacingAngleDeg = ShieldMath.NormalizeAngleDeg(facingAngleDeg);

            float maxPhase = ShieldDef != null && float.IsFinite(ShieldDef.PhaseDischargeThreshold)
                ? Math.Max(1f, ShieldDef.PhaseDischargeThreshold)
                : 100f;
            PhaseCharge = float.IsFinite(phaseCharge) ? Math.Clamp(phaseCharge, 0f, maxPhase) : 0f;

            IsEnabled = (flags & (1 << 0)) != 0;
            // Bit 1 reserved (formerly SilentMode)
            FixedMode = (flags & (1 << 2)) != 0;
            // Bit 3 reserved (formerly PhaseMode)
            OverchargeMode = (flags & (1 << 4)) != 0;
            IsInterferenceDisabled = (flags & (1 << 5)) != 0;
            FocusMode = (flags & (1 << 8)) != 0;
            IsAimProjecting = (flags & (1 << 9)) != 0;
            float rampUpSec = PersonalShieldManager.GetEffectiveProjectionRampUpSec(ShieldDef);
            if (rampUpSec > 0f)
            {
                AimProjectElapsedSec = IsAimProjecting ? rampUpSec : 0f;
            }
            bool noPowerFlag = (flags & (1 << 10)) != 0;
            SyncedIsRecharging = (flags & (1 << 11)) != 0;

            if (ShieldDef != null && ShieldDef.Category == ShieldCategory.DeployableDome)
            {
                if (TryDecodeOwnerTeamBits(flags, out var syncedOwnerTeam))
                {
                    OwnerTeam = syncedOwnerTeam;
                    HasExplicitOwnerTeam = true;
                }
                else
                {
                    HasExplicitOwnerTeam = false;
                }
            }

            TurretAddonTier syncedAddonTier = DecodeTurretAddonBits(flags);
            int syncedAddonQuality = DecodeTurretAddonQualityBits(flags);
            if (syncedAddonTier != TurretAddonTier.None)
            {
                TurretAddon = syncedAddonTier;
                TurretAddonQuality = syncedAddonQuality;
                ShieldStateStore.SyncTurretAddonQualityRecord(Item, syncedAddonQuality);
            }
            else if (ShieldDef != null && ShieldDefinitions.IsTurretAddonDefinition(ShieldDef))
            {
                TurretAddon = TurretAddonTier.None;
                TurretAddonQuality = 0;
                ShieldStateStore.SyncTurretAddonQualityRecord(Item, 0);
            }

            bool empActive = (flags & (1 << 6)) != 0;
            bool collapsed = (flags & (1 << 7)) != 0;
            if (empActive && EmpLockoutTimer <= 0f) { EmpLockoutTimer = 1f; }
            else if (!empActive) { EmpLockoutTimer = 0f; }

            if (collapsed && LockoutTimer <= 0f) { LockoutTimer = 1f; }
            else if (!collapsed) { LockoutTimer = 0f; }

            LivePowerDemandKw = (IsEnabled && float.IsFinite(livePowerKw)) ? Math.Max(0f, livePowerKw) : 0f;
            LinkedCapacitorChargePct = (!float.IsFinite(linkedCapPct) || linkedCapPct < 0f) ? -1f : Math.Clamp(linkedCapPct, 0f, 100f);
            RechargeRatePct = float.IsFinite(rechargeRatePct) ? Math.Clamp(rechargeRatePct, 0.1f, 1.0f) : 1.0f;
            HasPower = IsEnabled && !noPowerFlag;
        }

        /// <summary>Applies authoritative server-synced lockout countdown seconds (e.g. from LockoutTenths / EmpLockoutTenths) on MP clients.</summary>
        public void ApplySyncedLockoutTimers(float lockoutSec, float empLockoutSec)
        {
            LockoutTimer = float.IsFinite(lockoutSec) ? Math.Max(0f, lockoutSec) : 0f;
            EmpLockoutTimer = float.IsFinite(empLockoutSec) ? Math.Max(0f, empLockoutSec) : 0f;
        }

        public void MarkDirty()
        {
            DirtyFlag = true;
        }
    }

    /// <summary>
    /// Scoped explosion context pushed on <c>Explosion.Explode</c> Prefix and popped in Finalizer.
    /// Prevents external blasts/EMP absorbed by a submarine shield or Sanctuary Dome from double-draining
    /// interior crew, personal shields, or ship equipment.
    /// </summary>
    public sealed class ExplosionContextScope
    {
        public Vector2 WorldPosition { get; private set; }
        public float Range { get; private set; }
        public float EmpStrength { get; private set; }
        public Entity? DamageSource { get; private set; }
        public Character? Attacker { get; private set; }

        public HashSet<Submarine> AbsorbedSubmarines { get; } = new HashSet<Submarine>();
        public HashSet<Submarine> EvaluatedSubmarines { get; } = new HashSet<Submarine>();
        public Dictionary<Submarine, float> SubOverflowRatios { get; } = new Dictionary<Submarine, float>();
        public HashSet<ushort> AbsorbedDomeIds { get; } = new HashSet<ushort>();
        public Dictionary<ushort, float> DomeOverflowRatios { get; } = new Dictionary<ushort, float>();
        public HashSet<ushort> EvaluatedPersonalBulwarkIds { get; } = new HashSet<ushort>();
        public HashSet<ushort> DedupEmpCharacterIds { get; } = new HashSet<ushort>();
        public List<(ShieldRuntimeState State, float LockoutSec)> PendingEmpLockouts { get; } =
            new List<(ShieldRuntimeState, float)>();
        public float ProjectileOverflowScale { get; set; } = 1.0f;

        /// <summary>
        /// Optional callback registered during <c>Explosion.Explode</c> to query whether a world point
        /// is already shielded from EMP by an operational turret umbrella or Sanctuary Dome (used by Breach-Seal EMP gating).
        /// </summary>
        public Func<Vector2, bool>? IsPointEmpShielded { get; set; }

        public ExplosionContextScope(
            Vector2 worldPosition,
            float range,
            float empStrength,
            Entity? damageSource,
            Character? attacker)
        {
            Initialize(worldPosition, range, empStrength, damageSource, attacker);
        }

        internal void Initialize(
            Vector2 worldPosition,
            float range,
            float empStrength,
            Entity? damageSource,
            Character? attacker)
        {
            WorldPosition = worldPosition;
            Range = range;
            EmpStrength = empStrength;
            DamageSource = damageSource;
            Attacker = attacker;
            ProjectileOverflowScale = 1.0f;
            IsPointEmpShielded = null;
        }

        internal void ResetForPool()
        {
            WorldPosition = Vector2.Zero;
            Range = 0f;
            EmpStrength = 0f;
            DamageSource = null;
            Attacker = null;
            AbsorbedSubmarines.Clear();
            EvaluatedSubmarines.Clear();
            SubOverflowRatios.Clear();
            AbsorbedDomeIds.Clear();
            DomeOverflowRatios.Clear();
            EvaluatedPersonalBulwarkIds.Clear();
            DedupEmpCharacterIds.Clear();
            PendingEmpLockouts.Clear();
            ProjectileOverflowScale = 1.0f;
            IsPointEmpShielded = null;
        }

        public bool IsSubmarineFullyShielded(Submarine? sub)
        {
            return sub != null && AbsorbedSubmarines.Contains(sub);
        }

        public float GetSubmarineOverflowRatio(Submarine? sub)
        {
            if (sub == null) { return ProjectileOverflowScale; }
            if (AbsorbedSubmarines.Contains(sub)) { return 0f; }
            return SubOverflowRatios.TryGetValue(sub, out float ratio) ? ratio : ProjectileOverflowScale;
        }

        public void DeferEmpLockout(ShieldRuntimeState state, float lockoutSec)
        {
            if (state == null || lockoutSec <= 0f) { return; }
            for (int i = 0; i < PendingEmpLockouts.Count; i++)
            {
                if (ReferenceEquals(PendingEmpLockouts[i].State, state))
                {
                    if (lockoutSec > PendingEmpLockouts[i].LockoutSec)
                    {
                        PendingEmpLockouts[i] = (state, lockoutSec);
                    }
                    return;
                }
            }
            PendingEmpLockouts.Add((state, lockoutSec));
        }

        public void FlushPendingEmpLockouts()
        {
            for (int i = 0; i < PendingEmpLockouts.Count; i++)
            {
                var (st, sec) = PendingEmpLockouts[i];
                if (st?.Item != null && !st.Item.Removed)
                {
                    st.EmpLockoutTimer = Math.Max(st.EmpLockoutTimer, sec);
                    st.MarkDirty();
                }
            }
            PendingEmpLockouts.Clear();
        }

        public bool TryClaimEmpOnCharacter(Character? character)
        {
            if (character == null) { return false; }
            return DedupEmpCharacterIds.Add(character.ID);
        }
    }

    /// <summary>
    /// Per-character transient overflow scaling carried across nested damage calls.
    /// </summary>
    public sealed class OverflowScale
    {
        public float Ratio = 1f;
        public bool SkipBecauseAbsorbed;
    }

    /// <summary>
    /// Central runtime store for all tracked personal, dome, submarine, and breach-seal shields,
    /// plus scoped explosion/EMP deduplication and campaign XML save/load persistence.
    /// </summary>
    public static class ShieldStateStore
    {
        private static readonly object SyncLock = new object();
        private const int ExplosionScopePoolCap = 4;

        private sealed class TurretAddonRecord
        {
            public TurretAddonTier Tier;
            public int Quality;
        }

        private static ConditionalWeakTable<Item, ShieldRuntimeState> StateTable =
            new ConditionalWeakTable<Item, ShieldRuntimeState>();

        private static ConditionalWeakTable<Item, TurretAddonRecord> TurretAddonTable =
            new ConditionalWeakTable<Item, TurretAddonRecord>();

        private static List<ShieldRuntimeState> _activePersonalShields = new List<ShieldRuntimeState>();
        private static List<ShieldRuntimeState> _activeDomes = new List<ShieldRuntimeState>();
        private static List<ShieldRuntimeState> _activeSubShields = new List<ShieldRuntimeState>();
        private static List<ShieldRuntimeState> _activeBreachSeals = new List<ShieldRuntimeState>();
        private static List<ShieldRuntimeState> _allTracked = new List<ShieldRuntimeState>();

        private static Stack<ExplosionContextScope> ExplosionStack = new Stack<ExplosionContextScope>();
        private static Stack<ExplosionContextScope> ExplosionScopePool = new Stack<ExplosionContextScope>(ExplosionScopePoolCap);

        private static ConditionalWeakTable<Character, OverflowScale> CharacterOverflowTable =
            new ConditionalWeakTable<Character, OverflowScale>();

        // Snapshot read-only views (callers should iterate via Copy* or standard indexed loops on main thread)
        public static IReadOnlyList<ShieldRuntimeState> ActivePersonalShields => _activePersonalShields;
        public static IReadOnlyList<ShieldRuntimeState> ActiveDomes => _activeDomes;
        public static IReadOnlyList<ShieldRuntimeState> ActiveSubShields => _activeSubShields;
        public static IReadOnlyList<ShieldRuntimeState> ActiveBreachSeals => _activeBreachSeals;
        public static IReadOnlyList<ShieldRuntimeState> AllTrackedStates => _allTracked;

        public static ExplosionContextScope? CurrentExplosionScope
        {
            get
            {
                lock (SyncLock)
                {
                    return ExplosionStack.Count > 0 ? ExplosionStack.Peek() : null;
                }
            }
        }

        /// <summary>
        /// Gets existing runtime state for a shield item or creates &amp; registers it if the item matches a known definition.
        /// </summary>
        public static ShieldRuntimeState? GetOrCreate(Item? item)
        {
            if (item == null || item.Removed) { return null; }

            if (StateTable.TryGetValue(item, out var existing))
            {
                return existing;
            }

            if (!ShieldDefinitions.TryGet(item, out var def))
            {
                return null;
            }

            lock (SyncLock)
            {
                if (StateTable.TryGetValue(item, out existing))
                {
                    return existing;
                }

                var created = new ShieldRuntimeState(item, def);
                StateTable.Add(item, created);
                RegisterInCategoryList(created);
                return created;
            }
        }

        public static bool TryGet(Item? item, out ShieldRuntimeState state)
        {
            if (item == null)
            {
                state = null!;
                return false;
            }
            return StateTable.TryGetValue(item, out state!);
        }

        /// <summary>Returns the installed <see cref="TurretAddonTier"/> on <paramref name="item"/>, or <see cref="TurretAddonTier.None"/>.</summary>
        public static TurretAddonTier GetTurretAddonTier(Item? item)
        {
            if (item == null || item.Removed) { return TurretAddonTier.None; }
            return TurretAddonTable.TryGetValue(item, out var rec) && rec != null
                ? rec.Tier
                : TurretAddonTier.None;
        }

        /// <summary>Returns <c>true</c> if <paramref name="item"/> currently has a Bastion Turret Shield Add-on installed.</summary>
        public static bool IsTurretShieldAddon(Item? item) =>
            GetTurretAddonTier(item) != TurretAddonTier.None;

        /// <summary>Returns the crafted Quality tier [0..3] of an installed Bastion Turret Shield Add-on on <paramref name="item"/>, or 0.</summary>
        public static int GetTurretAddonQuality(Item? item)
        {
            if (item == null || item.Removed) { return 0; }
            if (TurretAddonTable.TryGetValue(item, out var rec) && rec != null && rec.Tier != TurretAddonTier.None)
            {
                return Math.Clamp(rec.Quality, 0, 3);
            }
            return 0;
        }

        internal static void SyncTurretAddonQualityRecord(Item? item, int quality)
        {
            if (item == null || item.Removed) { return; }
            lock (SyncLock)
            {
                if (TurretAddonTable.TryGetValue(item, out var rec) && rec != null)
                {
                    rec.Quality = rec.Tier != TurretAddonTier.None ? Math.Clamp(quality, 0, 3) : 0;
                }
            }
        }

        /// <summary>
        /// Installs, updates, or detaches a Bastion Turret Shield Add-on on an existing weapon turret <paramref name="item"/>.
        /// Keeps <see cref="ActiveSubShields"/> and <see cref="AllTrackedStates"/> synchronized and notifies
        /// <see cref="ShieldEventHub"/> (including <see cref="ShieldEventHub.RaiseTurretAddonDetached"/> on detach
        /// so Multiplayer servers immediately broadcast a clear record to clients).
        /// </summary>
        public static ShieldRuntimeState? SetTurretAddonTier(
            Item? item,
            TurretAddonTier tier,
            bool resetHpToFull = true,
            int quality = 0)
        {
            if (item == null || item.Removed) { return null; }

            if (tier == TurretAddonTier.None)
            {
                bool hadAddon = false;
                lock (SyncLock)
                {
                    if (TurretAddonTable.TryGetValue(item, out var rec) && rec != null && rec.Tier != TurretAddonTier.None)
                    {
                        hadAddon = true;
                    }
                    TurretAddonTable.Remove(item);

                    if (StateTable.TryGetValue(item, out var prevState) && prevState != null)
                    {
                        prevState.TurretAddon = TurretAddonTier.None;
                        prevState.TurretAddonQuality = 0;
                        prevState.IsEnabled = false;
                        prevState.LivePowerDemandKw = 0f;
                        RemoveFromCategoryLists(prevState);
                        StateTable.Remove(item);
                    }
                }

                SubmarineShieldManager.ClearTurretAddonItemCaches(item);
                if (hadAddon)
                {
                    ShieldEventHub.RaiseTurretAddonDetached(item.ID);
                }
                return null;
            }

            if (!ShieldDefinitions.TryGetTurretAddonDefinition(tier, out var def))
            {
                return null;
            }

            int clampedQuality = Math.Clamp(quality, 0, 3);
            ShieldRuntimeState state;
            lock (SyncLock)
            {
                var rec = TurretAddonTable.GetOrCreateValue(item);
                rec.Tier = tier;
                rec.Quality = clampedQuality;

                if (StateTable.TryGetValue(item, out var existing) && existing != null)
                {
                    state = existing;
                    bool categoryChanged = state.ShieldDef == null || state.ShieldDef.Category != def.Category;
                    state.ShieldDef = def;
                    state.TurretAddon = tier;
                    state.TurretAddonQuality = clampedQuality;
                    if (categoryChanged)
                    {
                        RemoveFromCategoryLists(state);
                        RegisterInCategoryList(state);
                    }
                    float newMaxHp = ShieldDefinitions.GetEffectiveMaxHp(
                        def,
                        hasFulguriumCell: false,
                        capacityUpgradeLevel: SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdCapacity),
                        itemQuality: clampedQuality);
                    state.MaxHp = newMaxHp;
                    if (resetHpToFull)
                    {
                        state.CurrentHp = newMaxHp;
                        state.LockoutTimer = 0f;
                        state.EmpLockoutTimer = 0f;
                        state.RechargeDelayTimer = 0f;
                    }
                    else
                    {
                        state.CurrentHp = Math.Clamp(state.CurrentHp, 0f, newMaxHp);
                    }
                }
                else
                {
                    state = new ShieldRuntimeState(item, def)
                    {
                        TurretAddon = tier,
                        TurretAddonQuality = clampedQuality,
                        IsEnabled = def.DefaultEnabled
                    };
                    float upgradedMaxHp = ShieldDefinitions.GetEffectiveMaxHp(
                        def,
                        hasFulguriumCell: false,
                        capacityUpgradeLevel: SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdCapacity),
                        itemQuality: clampedQuality);
                    state.MaxHp = upgradedMaxHp;
                    state.CurrentHp = upgradedMaxHp;
                    StateTable.Add(item, state);
                    RegisterInCategoryList(state);
                }
            }

            var turret = item.GetComponent<Turret>();
            if (turret != null)
            {
                SubmarineShieldManager.SyncTurretAddonGeometry(state, turret);
            }
            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
            return state;
        }

        public static ShieldRuntimeState? FindByItemId(ushort itemId)
        {
            if (itemId == 0) { return null; }
            lock (SyncLock)
            {
                for (int i = 0; i < _allTracked.Count; i++)
                {
                    var st = _allTracked[i];
                    if (st.Item != null && !st.Item.Removed && st.Item.ID == itemId)
                    {
                        return st;
                    }
                }
            }

            if (Entity.FindEntityByID(itemId) is Item item)
            {
                return GetOrCreate(item);
            }
            return null;
        }

        private static void RemoveFromCategoryLists(ShieldRuntimeState state)
        {
            _allTracked.Remove(state);
            _activePersonalShields.Remove(state);
            _activeDomes.Remove(state);
            _activeSubShields.Remove(state);
            _activeBreachSeals.Remove(state);
        }

        private static void RegisterInCategoryList(ShieldRuntimeState state)
        {
            _allTracked.Add(state);
            switch (state.ShieldDef.Category)
            {
                case ShieldCategory.PersonalDirectional:
                case ShieldCategory.Personal360:
                    _activePersonalShields.Add(state);
                    break;
                case ShieldCategory.DeployableDome:
                    _activeDomes.Add(state);
                    break;
                case ShieldCategory.SubmarineBreachSeal:
                    _activeBreachSeals.Add(state);
                    break;
                case ShieldCategory.Submarine360:
                case ShieldCategory.SubmarineDirectional:
                case ShieldCategory.SubmarinePhaseEmp:
                    _activeSubShields.Add(state);
                    break;
            }
        }

        /// <summary>Removes entries whose underlying <see cref="Item"/> was removed/disposed.</summary>
        public static void PruneRemoved()
        {
            lock (SyncLock)
            {
                PruneList(_activePersonalShields);
                PruneList(_activeDomes);
                PruneList(_activeSubShields);
                PruneList(_activeBreachSeals);
                PruneList(_allTracked);
            }
        }

        private static void PruneList(List<ShieldRuntimeState> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var st = list[i];
                if (st == null || st.Item == null || st.Item.Removed)
                {
                    list.RemoveAt(i);
                }
            }
        }

        /// <summary>Clears transient per-frame/per-explosion scopes without wiping persistent shield states.</summary>
        public static void ClearTransientCombatScopes()
        {
            lock (SyncLock)
            {
                ExplosionStack.Clear();
                CharacterOverflowTable.Clear();
            }
        }

        public static void ResetAll()
        {
            lock (SyncLock)
            {
                _activePersonalShields.Clear();
                _activeDomes.Clear();
                _activeSubShields.Clear();
                _activeBreachSeals.Clear();
                _allTracked.Clear();
                ExplosionStack.Clear();
                ExplosionScopePool.Clear();
                StateTable.Clear();
                TurretAddonTable.Clear();
                CharacterOverflowTable.Clear();
            }
        }

        /// <summary>
        /// Determines whether a networked state delta carries a discrete mode/setting change that
        /// must be sent via <c>DeliveryMethod.Reliable</c> (flags, recharge slider, or Sanctuary Dome radius),
        /// versus continuous telemetry (HP, directional aim angle, power kW) which may remain <c>Unreliable</c>.
        /// </summary>
        public static bool RequiresReliableStateSync(
            ushort prevFlags,
            ushort curFlags,
            byte prevRechargeQuant,
            byte curRechargeQuant,
            ushort prevAngleQuant,
            ushort curAngleQuant,
            ShieldCategory category)
        {
            if (prevFlags != curFlags) { return true; }
            if (prevRechargeQuant != curRechargeQuant) { return true; }
            if (category == ShieldCategory.DeployableDome && prevAngleQuant != curAngleQuant) { return true; }
            return false;
        }

        internal static bool TryReadFiniteFloat(string? raw, out float value)
        {
            if (!string.IsNullOrWhiteSpace(raw) &&
                float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
                float.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }
            value = 0f;
            return false;
        }

        internal static float ClampPersistedRechargeRate(float raw)
        {
            if (!float.IsFinite(raw)) { return 1.0f; }
            return Math.Clamp(raw, 0.1f, 1.0f);
        }

        internal static void ApplyPersistedHpAndMaxHp(
            ShieldRuntimeState state,
            float savedHp,
            bool hasSavedMaxHp,
            float savedMaxHp)
        {
            if (state == null) { return; }

            if (hasSavedMaxHp && float.IsFinite(savedMaxHp) && savedMaxHp >= 10f)
            {
                float maxReasonable = Math.Max(state.MaxHp * 10f, 100000f);
                state.MaxHp = Math.Clamp(savedMaxHp, 10f, maxReasonable);
            }

            if (float.IsFinite(savedHp))
            {
                state.CurrentHp = Math.Clamp(savedHp, 0f, state.MaxHp);
            }
            else
            {
                state.CurrentHp = Math.Clamp(state.CurrentHp, 0f, state.MaxHp);
            }
        }

        /// <summary>
        /// Isolates all <see cref="ShieldStateStore"/> tables, tracked lists, explosion stack, pool,
        /// and character overflow table for the duration of a test scope so in-game <c>aegis_selftest</c>
        /// runs never disturb live session shields or in-flight combat scopes.
        /// </summary>
        internal readonly struct IsolatedTestScope : IDisposable
        {
            private readonly bool _active;
            private readonly ConditionalWeakTable<Item, ShieldRuntimeState> _stateTable;
            private readonly ConditionalWeakTable<Item, TurretAddonRecord> _turretAddonTable;
            private readonly List<ShieldRuntimeState> _personal;
            private readonly List<ShieldRuntimeState> _domes;
            private readonly List<ShieldRuntimeState> _subs;
            private readonly List<ShieldRuntimeState> _breachSeals;
            private readonly List<ShieldRuntimeState> _all;
            private readonly Stack<ExplosionContextScope> _explosionStack;
            private readonly Stack<ExplosionContextScope> _explosionPool;
            private readonly ConditionalWeakTable<Character, OverflowScale> _charOverflow;

            internal IsolatedTestScope(bool active)
            {
                _active = active;
                lock (SyncLock)
                {
                    _stateTable = StateTable;
                    _turretAddonTable = TurretAddonTable;
                    _personal = _activePersonalShields;
                    _domes = _activeDomes;
                    _subs = _activeSubShields;
                    _breachSeals = _activeBreachSeals;
                    _all = _allTracked;
                    _explosionStack = ExplosionStack;
                    _explosionPool = ExplosionScopePool;
                    _charOverflow = CharacterOverflowTable;

                    StateTable = new ConditionalWeakTable<Item, ShieldRuntimeState>();
                    TurretAddonTable = new ConditionalWeakTable<Item, TurretAddonRecord>();
                    _activePersonalShields = new List<ShieldRuntimeState>();
                    _activeDomes = new List<ShieldRuntimeState>();
                    _activeSubShields = new List<ShieldRuntimeState>();
                    _activeBreachSeals = new List<ShieldRuntimeState>();
                    _allTracked = new List<ShieldRuntimeState>();
                    ExplosionStack = new Stack<ExplosionContextScope>();
                    ExplosionScopePool = new Stack<ExplosionContextScope>(ExplosionScopePoolCap);
                    CharacterOverflowTable = new ConditionalWeakTable<Character, OverflowScale>();
                }
            }

            public void Dispose()
            {
                if (!_active) { return; }
                lock (SyncLock)
                {
                    StateTable = _stateTable;
                    TurretAddonTable = _turretAddonTable;
                    _activePersonalShields = _personal;
                    _activeDomes = _domes;
                    _activeSubShields = _subs;
                    _activeBreachSeals = _breachSeals;
                    _allTracked = _all;
                    ExplosionStack = _explosionStack;
                    ExplosionScopePool = _explosionPool;
                    CharacterOverflowTable = _charOverflow;
                }
            }
        }

        internal static IsolatedTestScope BeginIsolatedTestScope() => new IsolatedTestScope(true);

        internal static List<ShieldRuntimeState> SnapshotTrackedForTesting()
        {
            lock (SyncLock)
            {
                return new List<ShieldRuntimeState>(_allTracked);
            }
        }

        internal static void RegisterStateForTesting(Item item, ShieldRuntimeState state)
        {
            if (item == null || state == null) { return; }
            lock (SyncLock)
            {
                bool existed = StateTable.TryGetValue(item, out var prev);
                StateTable.AddOrUpdate(item, state);
                if (existed && prev != null && !ReferenceEquals(prev, state))
                {
                    RemoveFromCategoryLists(prev);
                }
                if (!existed || !ReferenceEquals(prev, state))
                {
                    RegisterInCategoryList(state);
                }
            }
        }

        internal static void RestoreSnapshotForTesting(List<ShieldRuntimeState> snapshot)
        {
            lock (SyncLock)
            {
                _activePersonalShields.Clear();
                _activeDomes.Clear();
                _activeSubShields.Clear();
                _activeBreachSeals.Clear();
                _allTracked.Clear();
                StateTable.Clear();
                TurretAddonTable.Clear();

                if (snapshot == null) { return; }
                for (int i = 0; i < snapshot.Count; i++)
                {
                    var st = snapshot[i];
                    if (st?.Item == null || st.Item.Removed) { continue; }
                    if (StateTable.TryGetValue(st.Item, out var prev) && !ReferenceEquals(prev, st))
                    {
                        RemoveFromCategoryLists(prev);
                    }
                    else if (ReferenceEquals(prev, st))
                    {
                        continue;
                    }
                    StateTable.AddOrUpdate(st.Item, st);
                    if (st.TurretAddon != TurretAddonTier.None)
                    {
                        var rec = TurretAddonTable.GetOrCreateValue(st.Item);
                        rec.Tier = st.TurretAddon;
                        rec.Quality = Math.Clamp(st.TurretAddonQuality, 0, 3);
                    }
                    RegisterInCategoryList(st);
                }
            }
        }

        // ---- Explosion Context Stack ----

        public static ExplosionContextScope BeginExplosionScope(
            Vector2 worldPosition,
            float range,
            float empStrength,
            Entity? damageSource,
            Character? attacker)
        {
            lock (SyncLock)
            {
                ExplosionContextScope scope;
                if (ExplosionScopePool.Count > 0)
                {
                    scope = ExplosionScopePool.Pop();
                    scope.Initialize(worldPosition, range, empStrength, damageSource, attacker);
                }
                else
                {
                    scope = new ExplosionContextScope(worldPosition, range, empStrength, damageSource, attacker);
                }
                ExplosionStack.Push(scope);
                return scope;
            }
        }

        public static void EndExplosionScope(ExplosionContextScope? expected = null)
        {
            lock (SyncLock)
            {
                if (ExplosionStack.Count == 0) { return; }
                if (expected == null || ReferenceEquals(ExplosionStack.Peek(), expected))
                {
                    var top = ExplosionStack.Pop();
                    ReturnExplosionScopeToPoolLocked(top);
                    return;
                }

                // Never wipe unrelated outer scopes if expected is stale/already removed
                if (!ExplosionStack.Contains(expected))
                {
                    return;
                }

                // Unwind defensively when an exception skipped a nested pop, flushing skipped EMP lockouts
                while (ExplosionStack.Count > 0)
                {
                    var top = ExplosionStack.Pop();
                    if (ReferenceEquals(top, expected))
                    {
                        ReturnExplosionScopeToPoolLocked(top);
                        break;
                    }
                    top.FlushPendingEmpLockouts();
                    ReturnExplosionScopeToPoolLocked(top);
                }
            }
        }

        private static void ReturnExplosionScopeToPoolLocked(ExplosionContextScope scope)
        {
            scope.ResetForPool();
            if (ExplosionScopePool.Count < ExplosionScopePoolCap)
            {
                ExplosionScopePool.Push(scope);
            }
        }

        // ---- Character Overflow Context ----

        public static void SetCharacterOverflow(Character character, float ratio, bool skipBecauseAbsorbed)
        {
            if (character == null) { return; }
            var entry = CharacterOverflowTable.GetOrCreateValue(character);
            entry.Ratio = Math.Clamp(ratio, 0f, 1f);
            entry.SkipBecauseAbsorbed = skipBecauseAbsorbed;
        }

        public static bool TryPeekCharacterOverflow(Character? character, out OverflowScale scale)
        {
            if (character == null)
            {
                scale = null!;
                return false;
            }
            return CharacterOverflowTable.TryGetValue(character, out scale!);
        }

        public static void ClearCharacterOverflow(Character? character)
        {
            if (character == null) { return; }
            CharacterOverflowTable.Remove(character);
        }

        // ---- Campaign Save / Load Persistence (Item.Save / Item.Load Harmony Postfixes) ----

        /// <summary>
        /// Locates Barotrauma's static <c>Item.Load(ContentXElement, Submarine, IdRemap, ...)</c> overload
        /// across game versions (4 parameters on v1.15.34.1 and 5 parameters on v1.15.38.1+).
        /// </summary>
        internal static MethodInfo? FindItemLoadMethod() =>
            Patches.HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Item),
                nameof(Item.Load),
                new[] { typeof(ContentXElement), typeof(Submarine), typeof(IdRemap), typeof(bool) },
                BindingFlags.Public | BindingFlags.Static) ??
            Patches.HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Item),
                nameof(Item.Load),
                new[] { typeof(ContentXElement), typeof(Submarine), typeof(IdRemap) },
                BindingFlags.Public | BindingFlags.Static);

        internal static void RegisterPersistencePatches(Harmony harmony)
        {
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Item), nameof(Item.Save), new[] { typeof(XElement) }),
                typeof(ShieldStateStore),
                "ShieldStateStore: Could not locate Item.Save(XElement) for shield persistence.",
                postfix: nameof(ItemSavePostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                FindItemLoadMethod(),
                typeof(ShieldStateStore),
                "ShieldStateStore: Could not locate Item.Load(ContentXElement, Submarine, IdRemap, ...) for shield persistence.",
                postfix: nameof(ItemLoadPostfix));
        }

        internal static string FormatTurretAddonAttribute(TurretAddonTier tier) => tier switch
        {
            TurretAddonTier.Small => "small",
            TurretAddonTier.Large => "large",
            _ => string.Empty
        };

        internal static bool TryParseTurretAddonAttribute(XElement? el, out TurretAddonTier tier)
        {
            tier = TurretAddonTier.None;
            if (el == null) { return false; }
            string? raw = GetAttributeValueIgnoreCase(el, "aegis_turret_addon");
            if (string.IsNullOrWhiteSpace(raw)) { return false; }

            if (raw.Equals("small", StringComparison.OrdinalIgnoreCase) || raw.Equals("1", StringComparison.Ordinal))
            {
                tier = TurretAddonTier.Small;
                return true;
            }
            if (raw.Equals("large", StringComparison.OrdinalIgnoreCase) || raw.Equals("heavy", StringComparison.OrdinalIgnoreCase) || raw.Equals("2", StringComparison.Ordinal))
            {
                tier = TurretAddonTier.Large;
                return true;
            }
            return false;
        }

        internal static bool TryParseTurretAddonQualityAttribute(XElement? el, out int quality)
        {
            quality = 0;
            if (el == null) { return false; }
            string? raw = GetAttributeValueIgnoreCase(el, "aegis_turret_addon_quality");
            if (string.IsNullOrWhiteSpace(raw)) { return false; }
            if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            {
                quality = Math.Clamp(parsed, 0, 3);
                return true;
            }
            return false;
        }

        internal static void SaveStateToXml(ShieldRuntimeState state, XElement target)
        {
            if (state == null || target == null) { return; }

            if (state.TurretAddon != TurretAddonTier.None)
            {
                target.SetAttributeValue("aegis_turret_addon", FormatTurretAddonAttribute(state.TurretAddon));
                if (state.TurretAddonQuality > 0)
                {
                    target.SetAttributeValue("aegis_turret_addon_quality", state.TurretAddonQuality.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    target.Attribute("aegis_turret_addon_quality")?.Remove();
                }
            }
            else
            {
                target.Attribute("aegis_turret_addon")?.Remove();
                target.Attribute("aegis_turret_addon_quality")?.Remove();
            }
            target.SetAttributeValue("aegis_angle", state.FacingAngleDeg.ToString("F1", CultureInfo.InvariantCulture));
            target.SetAttributeValue("aegis_fixed", state.FixedMode ? "true" : "false");
            target.SetAttributeValue("aegis_recharge", ClampPersistedRechargeRate(state.RechargeRatePct).ToString("F3", CultureInfo.InvariantCulture));
            target.SetAttributeValue("aegis_enabled", state.IsEnabled ? "true" : "false");
            target.SetAttributeValue("aegis_focus", state.FocusMode ? "true" : "false");
            target.SetAttributeValue("aegis_hp", state.CurrentHp.ToString("F1", CultureInfo.InvariantCulture));
            target.SetAttributeValue("aegis_maxhp", state.MaxHp.ToString("F1", CultureInfo.InvariantCulture));
            if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional && state.HasExplicitMountLimits)
            {
                target.SetAttributeValue("aegis_mount_center", ShieldMath.NormalizeAngleDeg(state.MountCenterDeg).ToString("F1", CultureInfo.InvariantCulture));
                target.SetAttributeValue("aegis_mount_sweep", Math.Clamp(state.MountSweepDeg, 10f, 360f).ToString("F1", CultureInfo.InvariantCulture));
            }
            if (state.ShieldDef.PhaseDischargeRadiusPx > 0f)
            {
                target.SetAttributeValue("aegis_phasecharge", state.PhaseCharge.ToString("F1", CultureInfo.InvariantCulture));
            }
            if (state.ShieldDef.Category == ShieldCategory.DeployableDome)
            {
                target.SetAttributeValue("aegis_domeradius", state.DomeRadiusPx.ToString("F0", CultureInfo.InvariantCulture));
                if (state.HasExplicitOwnerTeam)
                {
                    target.SetAttributeValue("aegis_owner_team", state.OwnerTeam.ToString());
                }
            }
        }

        /// <summary>
        /// Returns true when <paramref name="xel"/> represents a campaign Outpost <c>pendingswap</c>
        /// that instantiated a different prefab (<paramref name="loadedPrefabId"/>) than the saved <c>identifier</c>.
        /// Returns false while docked at an Outpost where Barotrauma has not executed <c>pendingswap</c> yet.
        /// </summary>
        internal static bool IsPrefabSwapElement(XElement? xel, string? loadedPrefabId)
        {
            if (xel == null || string.IsNullOrWhiteSpace(loadedPrefabId)) { return false; }

            string? origId = GetAttributeValueIgnoreCase(xel, "identifier");
            string? pendingSwap = GetAttributeValueIgnoreCase(xel, "pendingswap");

            if (!string.IsNullOrWhiteSpace(pendingSwap) &&
                string.Equals(pendingSwap, loadedPrefabId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(origId, loadedPrefabId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(origId) &&
                !string.Equals(origId, loadedPrefabId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Reads <c>&lt;Turret RotationLimits="minCw,maxCw" /&gt;</c> from a saved vanilla turret element
        /// so campaign Outpost <c>pendingswap</c> swaps from vanilla turrets into directional shield emitters
        /// preserve exact submarine hull cutout limits (e.g., Orca / Winterhalter).
        /// </summary>
        internal static bool TryReadTurretRotationLimitsFromXml(XElement? itemXel, out float minCwDeg, out float maxCwDeg)
        {
            minCwDeg = 0f;
            maxCwDeg = 0f;
            if (itemXel == null) { return false; }

            foreach (var child in itemXel.Elements())
            {
                if (!child.Name.LocalName.Equals("Turret", StringComparison.OrdinalIgnoreCase)) { continue; }
                string? rawLimits = GetAttributeValueIgnoreCase(child, "RotationLimits");
                if (string.IsNullOrWhiteSpace(rawLimits)) { continue; }

                string[] parts = rawLimits.Split(',');
                if (parts.Length >= 2 &&
                    TryReadFiniteFloat(parts[0].Trim(), out float parsedMin) &&
                    TryReadFiniteFloat(parts[1].Trim(), out float parsedMax))
                {
                    minCwDeg = parsedMin;
                    maxCwDeg = parsedMax;
                    return true;
                }
            }
            return false;
        }

        internal static void LoadStateFromXml(ShieldRuntimeState state, XElement xel, bool isPrefabSwap = false)
        {
            if (state == null || xel == null) { return; }

            bool hasAngle = TryReadFloat(xel, "aegis_angle", out float angle);
            if (hasAngle)
            {
                state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(angle);
            }
            bool hasMountCenter = TryReadFloat(xel, "aegis_mount_center", out float savedMountCenter);
            bool hasMountSweep = TryReadFloat(xel, "aegis_mount_sweep", out float savedMountSweep);
            if (hasMountCenter || hasMountSweep)
            {
                if (hasMountCenter)
                {
                    state.MountCenterDeg = ShieldMath.NormalizeAngleDeg(savedMountCenter);
                }
                if (hasMountSweep)
                {
                    state.MountSweepDeg = Math.Clamp(savedMountSweep, 10f, 360f);
                }
                state.HasExplicitMountLimits = true;
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    if (!state.ShieldDef.SupportsSteering)
                    {
                        state.MountSweepDeg = Math.Clamp(state.ShieldDef.ArcWidthDegrees, 10f, 360f);
                        state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(state.MountCenterDeg);
                    }
                    else
                    {
                        state.FacingAngleDeg = ShieldMath.ClampTurretBearing(
                            state.FacingAngleDeg,
                            state.MountCenterDeg,
                            state.MountSweepDeg,
                            state.ShieldDef.ArcWidthDegrees,
                            out _);
                    }
                }
            }
            else if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional &&
                     state.ShieldDef.SupportsSteering &&
                     TryReadTurretRotationLimitsFromXml(xel, out float minCwDeg, out float maxCwDeg))
            {
                ShieldMath.ConvertTurretRotationLimitsToWorld(
                    minCwDeg,
                    maxCwDeg,
                    out float mountCenterDeg,
                    out float mountSweepDeg);
                state.MountCenterDeg = mountCenterDeg;
                state.MountSweepDeg = mountSweepDeg;
                state.HasExplicitMountLimits = true;
                state.FacingAngleDeg = hasAngle
                    ? ShieldMath.ClampTurretBearing(
                        state.FacingAngleDeg,
                        mountCenterDeg,
                        mountSweepDeg,
                        state.ShieldDef.ArcWidthDegrees,
                        out _)
                    : mountCenterDeg;
            }
            if (TryReadBool(xel, "aegis_fixed", out bool fixedMode))
            {
                state.FixedMode = (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional && !state.ShieldDef.SupportsFixedMode)
                    ? false
                    : fixedMode;
            }
            if (TryReadFloat(xel, "aegis_recharge", out float rechargePct))
            {
                state.RechargeRatePct = ClampPersistedRechargeRate(rechargePct);
            }
            if (TryReadBool(xel, "aegis_enabled", out bool enabled))
            {
                state.IsEnabled = enabled;
            }
            // Legacy aegis_silent & aegis_phase attributes from pre-stealth-removal saves are intentionally ignored.
            if (TryReadBool(xel, "aegis_focus", out bool focus))
            {
                state.FocusMode = focus && state.ShieldDef.SupportsFocusMode;
            }

            if (state.IsTurretAddon && TryParseTurretAddonQualityAttribute(xel, out int savedAddonQuality))
            {
                state.TurretAddonQuality = savedAddonQuality;
                SyncTurretAddonQualityRecord(state.Item, savedAddonQuality);
            }

            if (isPrefabSwap)
            {
                // On Outpost Shipyard prefab swap (e.g. Base Core -> Heavy Core, Small -> Heavy Retrofit, or turret swap),
                // skip stale aegis_hp/aegis_maxhp so the newly installed unit boots at full upgraded/quality capacity.
                int capLevel = state.Item != null
                    ? SubmarineShieldManager.GetUpgradeLevel(state.Item, ShieldDefinitions.UpgradeIdCapacity)
                    : 0;
                int itemQuality = ShieldDefinitions.GetEffectiveQuality(state);
                float freshMaxHp = ShieldDefinitions.GetEffectiveMaxHp(state.ShieldDef, false, capLevel, itemQuality);
                state.MaxHp = freshMaxHp;
                state.CurrentHp = freshMaxHp;
                state.PhaseCharge = 0f;
            }
            else
            {
                bool hasSavedMaxHp = TryReadFloat(xel, "aegis_maxhp", out float savedMaxHp);
                if (TryReadFloat(xel, "aegis_hp", out float savedHp))
                {
                    ApplyPersistedHpAndMaxHp(state, savedHp, hasSavedMaxHp, savedMaxHp);
                }
                else if (hasSavedMaxHp && savedMaxHp >= 10f)
                {
                    ApplyPersistedHpAndMaxHp(state, state.CurrentHp, true, savedMaxHp);
                }

                if (state.ShieldDef.PhaseDischargeRadiusPx > 0f &&
                    TryReadFloat(xel, "aegis_phasecharge", out float savedPhaseCharge))
                {
                    state.PhaseCharge = Math.Clamp(savedPhaseCharge, 0f, Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold));
                }
            }

            if (TryReadFloat(xel, "aegis_domeradius", out float domeRadius))
            {
                ShieldDefinitions.ResolveDomeRadiusBounds(state.ShieldDef, out float minR, out float maxR, out _);
                state.DomeRadiusPx = Math.Clamp(domeRadius, minR, maxR);
            }

            string? rawTeam = xel.Attribute("aegis_owner_team")?.Value;
            if (!string.IsNullOrWhiteSpace(rawTeam) &&
                Enum.TryParse<CharacterTeamType>(rawTeam, true, out var parsedTeam) &&
                (parsedTeam == CharacterTeamType.Team1 || parsedTeam == CharacterTeamType.Team2 || parsedTeam == CharacterTeamType.FriendlyNPC))
            {
                state.OwnerTeam = parsedTeam;
                state.HasExplicitOwnerTeam = true;
            }
        }

        private static void ItemSavePostfix(Item __instance, XElement __result)
        {
            if (__instance == null || __result == null) { return; }

            string? prefabId = __instance.Prefab?.Identifier.Value;
            if (!string.IsNullOrEmpty(prefabId) &&
                prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (SubmarineShieldManager.TryGetConsoleFacingAngle(__instance, out float consoleAngle) &&
                        float.IsFinite(consoleAngle))
                    {
                        __result.SetAttributeValue("aegis_console_angle", ShieldMath.NormalizeAngleDeg(consoleAngle).ToString("F1", CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogError($"Item.Save console persistence error: {ex.Message}");
                }
                return;
            }

            if (!TryGet(__instance, out var state)) { return; }

            try
            {
                SaveStateToXml(state, __result);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Item.Save persistence error on {__instance.Prefab?.Identifier}: {ex.Message}");
            }
        }

        private static void ItemLoadPostfix(ContentXElement element, Item __result)
        {
            if (__result == null || element == null) { return; }

            string? prefabId = __result.Prefab?.Identifier.Value;
            if (!string.IsNullOrEmpty(prefabId) &&
                prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    XElement? consoleXel = element.Element;
                    if (consoleXel != null && TryReadFloat(consoleXel, "aegis_console_angle", out float consoleAngle))
                    {
                        SubmarineShieldManager.RestoreConsoleFacingAngle(__result, ShieldMath.NormalizeAngleDeg(consoleAngle));
                    }
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogError($"Item.Load console persistence error: {ex.Message}");
                }
                return;
            }

            XElement? xel = element.Element;
            if (xel != null && TryParseTurretAddonAttribute(xel, out TurretAddonTier savedAddonTier))
            {
                try
                {
                    TryParseTurretAddonQualityAttribute(xel, out int savedAddonQuality);
                    bool isSwap = IsPrefabSwapElement(xel, prefabId);
                    if (ShieldDefinitions.TryClassifyWeaponTurret(__result, out TurretAddonTier liveTier))
                    {
                        TurretAddonTier resolvedTier = liveTier == savedAddonTier ? savedAddonTier : liveTier;
                        var addonState = SetTurretAddonTier(__result, resolvedTier, resetHpToFull: isSwap, quality: savedAddonQuality);
                        if (addonState != null)
                        {
                            LoadStateFromXml(addonState, xel, isPrefabSwap: isSwap);
                            addonState.TurretAddon = resolvedTier;
                            addonState.TurretAddonQuality = savedAddonQuality;
                            SyncTurretAddonQualityRecord(__result, savedAddonQuality);
                            var turretComp = __result.GetComponent<Turret>();
                            if (turretComp != null)
                            {
                                SubmarineShieldManager.SyncTurretAddonGeometry(addonState, turretComp);
                            }
                            addonState.MarkDirty();
                        }
                    }
                    else if (isSwap && __result.Submarine != null)
                    {
                        // Turret was uninstalled back to an empty hardpoint via Outpost pendingswap:
                        // defer returning the detached physical module item (preserving crafted quality) once the round starts.
                        SubmarineShieldManager.EnqueuePendingTurretModuleReturn(__result.Submarine, __result.Position, savedAddonTier, savedAddonQuality);
                    }
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogError($"Item.Load turret addon persistence error on {__result.Prefab?.Identifier}: {ex.Message}");
                }
                return;
            }

            if (!ShieldDefinitions.TryGet(__result, out _)) { return; }

            try
            {
                var state = GetOrCreate(__result);
                if (state == null) { return; }

                if (xel == null) { return; }

                bool isPrefabSwap = IsPrefabSwapElement(xel, prefabId);
                LoadStateFromXml(state, xel, isPrefabSwap);

                if (state.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
                {
                    bool mounted = __result.Submarine != null && SubmarineShieldManager.IsMountedForConsoleDiscovery(__result);
                    SubmarineShieldManager.SyncBreachSealController(__result, mounted, state.IsEnabled, syncNetworkEvent: false);
                }

                if (state.ShieldDef.Category == ShieldCategory.DeployableDome)
                {
                    var trig = __result.GetComponent<TriggerComponent>();
                    if (trig != null)
                    {
                        trig.Radius = state.DomeRadiusPx / Math.Max(0.05f, __result.Scale);
                        if (trig.PhysicsBody != null)
                        {
                            trig.PhysicsBody.Submarine = __result.Submarine;
                            trig.SetPhysicsBodyPosition();
                        }
                    }
                }
                state.MarkDirty();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Item.Load persistence error on {__result.Prefab?.Identifier}: {ex.Message}");
            }
        }

        private static string? GetAttributeValueIgnoreCase(XElement el, string name)
        {
            var direct = el.Attribute(name);
            if (direct != null) { return direct.Value; }
            foreach (var attr in el.Attributes())
            {
                if (attr.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return attr.Value;
                }
            }
            return null;
        }

        private static bool TryReadFloat(XElement el, string name, out float val)
        {
            var attr = el.Attribute(name);
            return TryReadFiniteFloat(attr?.Value, out val);
        }

        private static bool TryReadBool(XElement el, string name, out bool val)
        {
            var attr = el.Attribute(name);
            if (attr != null && bool.TryParse(attr.Value, out val))
            {
                return true;
            }
            val = false;
            return false;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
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

        // Auxiliary runtime & telemetry fields (not persisted)
        public bool HasPower { get; set; } = false;
        public bool SyncedIsRecharging { get; set; }
        public bool HasFulguriumCell { get; set; }
        public bool IsUnderwater { get; set; }
        public Character? OwnerCharacter { get; set; }
        public double LastSyncTime { get; set; } = -999.0;
        public double LastSignalEmitTime { get; set; } = -999.0;
        public float GridBrownoutTimer { get; set; }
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
            DomeRadiusPx = def.RadiusPx > 1f ? def.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx;
            MaxHp = ShieldDefinitions.GetEffectiveMaxHp(def);
            CurrentHp = MaxHp;
            LivePowerDemandKw = 0f;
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
            if (float.IsNaN(kw) || float.IsInfinity(kw) || kw <= 0f) { return 0; }
            int rounded = (int)Math.Round(kw);
            return (ushort)Math.Clamp(rounded, 0, ushort.MaxValue);
        }

        /// <summary>Dequantizes a network-synced power demand ushort back to kW.</summary>
        public static float DequantizePowerKw(ushort quantized)
        {
            return quantized;
        }

        /// <summary>Quantizes linked capacitor charge % into a signed byte (-1 = none, 0..100 = percent).</summary>
        public static sbyte QuantizeCapacitorPct(float pct)
        {
            if (float.IsNaN(pct) || float.IsInfinity(pct) || pct < 0f) { return -1; }
            int rounded = (int)Math.Round(pct);
            return (sbyte)Math.Clamp(rounded, 0, 100);
        }

        /// <summary>Dequantizes a network-synced capacitor percentage sbyte (-1f = none, 0..100f = percent).</summary>
        public static float DequantizeCapacitorPct(sbyte quantized)
        {
            return quantized < 0 ? -1f : quantized;
        }

        /// <summary>Quantizes recharge rate [0.1..1.0] into a compact percentage byte [10..100].</summary>
        public static byte QuantizeRechargePct(float rate)
        {
            if (float.IsNaN(rate) || float.IsInfinity(rate)) { return 100; }
            return (byte)Math.Clamp((int)MathF.Round(rate * 100f), 10, 100);
        }

        /// <summary>Dequantizes a network-synced recharge percentage byte [10..100] back to [0.1..1.0].</summary>
        public static float DequantizeRechargePct(byte quantized)
        {
            return Math.Clamp((int)quantized, 10, 100) / 100f;
        }

        /// <summary>Quantizes Sanctuary Dome radius [minR..maxR] into a single byte [0..255] (&lt;0.71 px resolution for 100..280 px).</summary>
        public static byte QuantizeDomeRadius(float radiusPx, float minR = 100f, float maxR = 280f)
        {
            if (!float.IsFinite(radiusPx)) { return QuantizeDomeRadius(180f, minR, maxR); }
            float span = Math.Max(1f, maxR - minR);
            float t = Math.Clamp((radiusPx - minR) / span, 0f, 1f);
            return (byte)Math.Clamp((int)MathF.Round(t * 255f), 0, 255);
        }

        /// <summary>Dequantizes a network-synced Sanctuary Dome radius byte [0..255] back to [minR..maxR] px.</summary>
        public static float DequantizeDomeRadius(byte q, float minR = 100f, float maxR = 280f)
        {
            float span = Math.Max(1f, maxR - minR);
            return minR + (q / 255f) * span;
        }

        /// <summary>
        /// Packs boolean mode &amp; status flags into a 16-bit bitmask
        /// (bit 0 IsEnabled, bit 1 reserved, bit 2 FixedMode, bit 3 reserved, bit 4 OverchargeMode,
        /// bit 5 IsInterferenceDisabled, bit 6 EmpLockout, bit 7 Collapsed, bit 8 FocusMode,
        /// bit 9 IsAimProjecting, bit 10 NoPower, bit 11 IsRecharging, bits 12..15 reserved).
        /// </summary>
        public ushort PackStateFlags()
        {
            ushort f = 0;
            if (IsEnabled) { f |= 1 << 0; }
            // Bit 1 reserved (formerly SilentMode)
            if (FixedMode) { f |= 1 << 2; }
            // Bit 3 reserved (formerly PhaseMode)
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
            MaxHp = Math.Max(1f, maxHp);
            CurrentHp = Math.Clamp(currentHp, 0f, MaxHp);
            FacingAngleDeg = ShieldMath.NormalizeAngleDeg(facingAngleDeg);
            PhaseCharge = Math.Clamp(phaseCharge, 0f, ShieldDef.PhaseDischargeThreshold);

            IsEnabled = (flags & (1 << 0)) != 0;
            // Bit 1 reserved (formerly SilentMode)
            FixedMode = (flags & (1 << 2)) != 0;
            // Bit 3 reserved (formerly PhaseMode)
            OverchargeMode = (flags & (1 << 4)) != 0;
            IsInterferenceDisabled = (flags & (1 << 5)) != 0;
            FocusMode = (flags & (1 << 8)) != 0;
            IsAimProjecting = (flags & (1 << 9)) != 0;
            bool noPowerFlag = (flags & (1 << 10)) != 0;
            SyncedIsRecharging = (flags & (1 << 11)) != 0;

            bool empActive = (flags & (1 << 6)) != 0;
            bool collapsed = (flags & (1 << 7)) != 0;
            if (empActive && EmpLockoutTimer <= 0f) { EmpLockoutTimer = 1f; }
            else if (!empActive) { EmpLockoutTimer = 0f; }

            if (collapsed && LockoutTimer <= 0f) { LockoutTimer = 1f; }
            else if (!collapsed) { LockoutTimer = 0f; }

            LivePowerDemandKw = IsEnabled ? Math.Max(0f, livePowerKw) : 0f;
            LinkedCapacitorChargePct = linkedCapPct < 0f ? -1f : Math.Clamp(linkedCapPct, 0f, 100f);
            RechargeRatePct = Math.Clamp(rechargeRatePct, 0.1f, 1.0f);
            HasPower = IsEnabled && !noPowerFlag;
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
        public Vector2 WorldPosition { get; }
        public float Range { get; }
        public float EmpStrength { get; }
        public Entity? DamageSource { get; }
        public Character? Attacker { get; }

        public HashSet<Submarine> AbsorbedSubmarines { get; } = new HashSet<Submarine>();
        public HashSet<Submarine> EvaluatedSubmarines { get; } = new HashSet<Submarine>();
        public Dictionary<Submarine, float> SubOverflowRatios { get; } = new Dictionary<Submarine, float>();
        public HashSet<ushort> AbsorbedDomeIds { get; } = new HashSet<ushort>();
        public HashSet<ushort> DedupEmpCharacterIds { get; } = new HashSet<ushort>();
        public List<(ShieldRuntimeState State, float LockoutSec)> PendingEmpLockouts { get; } =
            new List<(ShieldRuntimeState, float)>();
        public float ProjectileOverflowScale { get; set; } = 1.0f;

        public ExplosionContextScope(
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

        private static readonly ConditionalWeakTable<Item, ShieldRuntimeState> StateTable =
            new ConditionalWeakTable<Item, ShieldRuntimeState>();

        private static readonly List<ShieldRuntimeState> _activePersonalShields = new List<ShieldRuntimeState>();
        private static readonly List<ShieldRuntimeState> _activeDomes = new List<ShieldRuntimeState>();
        private static readonly List<ShieldRuntimeState> _activeSubShields = new List<ShieldRuntimeState>();
        private static readonly List<ShieldRuntimeState> _activeBreachSeals = new List<ShieldRuntimeState>();
        private static readonly List<ShieldRuntimeState> _allTracked = new List<ShieldRuntimeState>();

        private static readonly Stack<ExplosionContextScope> ExplosionStack = new Stack<ExplosionContextScope>();

        private static readonly ConditionalWeakTable<Character, OverflowScale> CharacterOverflowTable =
            new ConditionalWeakTable<Character, OverflowScale>();

        // Snapshot read-only views (callers should iterate via Copy* or standard indexed loops on main thread)
        public static IReadOnlyList<ShieldRuntimeState> ActivePersonalShields => _activePersonalShields;
        public static IReadOnlyList<ShieldRuntimeState> ActiveDomes => _activeDomes;
        public static IReadOnlyList<ShieldRuntimeState> ActiveSubShields => _activeSubShields;
        public static IReadOnlyList<ShieldRuntimeState> ActiveBreachSeals => _activeBreachSeals;
        public static IReadOnlyList<ShieldRuntimeState> AllTrackedStates => _allTracked;

        public static ExplosionContextScope? CurrentExplosionScope =>
            ExplosionStack.Count > 0 ? ExplosionStack.Peek() : null;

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

        public static ShieldRuntimeState? FindByItemId(ushort itemId)
        {
            if (itemId == 0) { return null; }
            for (int i = 0; i < _allTracked.Count; i++)
            {
                var st = _allTracked[i];
                if (st.Item != null && !st.Item.Removed && st.Item.ID == itemId)
                {
                    return st;
                }
            }

            if (Entity.FindEntityByID(itemId) is Item item)
            {
                return GetOrCreate(item);
            }
            return null;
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
                StateTable.Clear();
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

        internal static List<ShieldRuntimeState> SnapshotTrackedForTesting()
        {
            lock (SyncLock)
            {
                return new List<ShieldRuntimeState>(_allTracked);
            }
        }

        internal static void RegisterStateForTesting(Item item, ShieldRuntimeState state)
        {
            lock (SyncLock)
            {
                StateTable.Add(item, state);
                RegisterInCategoryList(state);
            }
        }

        internal static void RestoreSnapshotForTesting(List<ShieldRuntimeState> snapshot)
        {
            lock (SyncLock)
            {
                ResetAll();
                for (int i = 0; i < snapshot.Count; i++)
                {
                    var st = snapshot[i];
                    if (st?.Item == null || st.Item.Removed) { continue; }
                    StateTable.Add(st.Item, st);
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
            var scope = new ExplosionContextScope(worldPosition, range, empStrength, damageSource, attacker);
            ExplosionStack.Push(scope);
            return scope;
        }

        public static void EndExplosionScope(ExplosionContextScope? expected = null)
        {
            if (ExplosionStack.Count == 0) { return; }
            if (expected == null || ReferenceEquals(ExplosionStack.Peek(), expected))
            {
                ExplosionStack.Pop();
            }
            else
            {
                // Unwind defensively if an exception skipped a nested pop
                while (ExplosionStack.Count > 0)
                {
                    var top = ExplosionStack.Pop();
                    if (ReferenceEquals(top, expected)) { break; }
                }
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

        internal static void RegisterPersistencePatches(Harmony harmony)
        {
            var saveMethod = AccessTools.Method(typeof(Item), nameof(Item.Save), new[] { typeof(XElement) });
            if (saveMethod != null)
            {
                harmony.Patch(
                    saveMethod,
                    postfix: new HarmonyMethod(typeof(ShieldStateStore), nameof(ItemSavePostfix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("Could not locate Item.Save(XElement) for shield persistence.");
            }

            var loadMethod = AccessTools.Method(
                typeof(Item),
                nameof(Item.Load),
                new[] { typeof(ContentXElement), typeof(Submarine), typeof(IdRemap), typeof(bool) });
            if (loadMethod != null)
            {
                harmony.Patch(
                    loadMethod,
                    postfix: new HarmonyMethod(typeof(ShieldStateStore), nameof(ItemLoadPostfix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("Could not locate Item.Load(ContentXElement, Submarine, IdRemap, bool) for shield persistence.");
            }
        }

        internal static void SaveStateToXml(ShieldRuntimeState state, XElement target)
        {
            if (state == null || target == null) { return; }

            target.SetAttributeValue("aegis_angle", state.FacingAngleDeg.ToString("F1", CultureInfo.InvariantCulture));
            target.SetAttributeValue("aegis_fixed", state.FixedMode ? "true" : "false");
            target.SetAttributeValue("aegis_recharge", ClampPersistedRechargeRate(state.RechargeRatePct).ToString("F3", CultureInfo.InvariantCulture));
            target.SetAttributeValue("aegis_enabled", state.IsEnabled ? "true" : "false");
            target.SetAttributeValue("aegis_focus", state.FocusMode ? "true" : "false");
            target.SetAttributeValue("aegis_hp", state.CurrentHp.ToString("F1", CultureInfo.InvariantCulture));
            target.SetAttributeValue("aegis_maxhp", state.MaxHp.ToString("F1", CultureInfo.InvariantCulture));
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

        internal static void LoadStateFromXml(ShieldRuntimeState state, XElement xel)
        {
            if (state == null || xel == null) { return; }

            if (TryReadFloat(xel, "aegis_angle", out float angle))
            {
                state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(angle);
            }
            if (TryReadBool(xel, "aegis_fixed", out bool fixedMode))
            {
                state.FixedMode = fixedMode;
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

            if (TryReadFloat(xel, "aegis_domeradius", out float domeRadius))
            {
                float minR = state.ShieldDef.MinRadiusPx > 1f ? state.ShieldDef.MinRadiusPx : 100f;
                float maxR = state.ShieldDef.MaxRadiusPx >= minR ? state.ShieldDef.MaxRadiusPx : 280f;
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

            if (!ShieldDefinitions.TryGet(__result, out _)) { return; }

            try
            {
                var state = GetOrCreate(__result);
                if (state == null) { return; }

                XElement? xel = element.Element;
                if (xel == null) { return; }

                LoadStateFromXml(state, xel);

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

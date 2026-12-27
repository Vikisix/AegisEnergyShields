using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Server-authoritative manager for all 7 personal energy shields:
    /// Aegis-IV Directional Buckler, Helios-360 Containment Belt, Sanctuary Dome Projector,
    /// Vanguard Phase-Capacitor Harness, Aegis-Link Cybernetic Shield Arm,
    /// Aegis-EVA Combat Containment Suit, and Abyssal Aegis-Phase Diving Suit.
    /// Automatically discovered and initialized by <see cref="AegisShieldsMod"/>.
    /// </summary>
    public sealed class PersonalShieldManager : IAegisSharedModule
    {
        public static PersonalShieldManager? Instance { get; private set; }

        private static readonly Identifier IdAfflictionActive = new Identifier(ShieldDefinitions.AfflictionShieldActive);
        private static readonly Identifier IdAfflictionEmp = new Identifier(ShieldDefinitions.AfflictionShieldEmpDisrupted);
        private static readonly Identifier IdAfflictionAnchored = new Identifier(ShieldDefinitions.AfflictionAnchored);
        private static readonly Identifier IdStun = new Identifier("stun");
        private static readonly Identifier IdEmp = new Identifier("emp");
        private static readonly Identifier IdBleeding = new Identifier("bleeding");
        private static readonly Identifier TagMobileBattery = new Identifier("mobilebattery");
        private static readonly Identifier IdFulguriumBattery = new Identifier("fulguriumbatterycell");
        private static readonly Identifier TagDivingSuitContainer = new Identifier("divingsuitcontainer");

        private static readonly InvSlotType[] AnySlotOnly =
        {
            InvSlotType.Any
        };

        private static readonly InvSlotType[] DirectionalSlots =
        {
            InvSlotType.LeftHand,
            InvSlotType.RightHand,
            InvSlotType.LeftHandProsthetic,
            InvSlotType.RightHandProsthetic
        };

        private sealed class SyncSnapshotExtras
        {
            public float LastSyncedPhaseCharge = -1f;
            public float LastSyncedMaxHp = -1f;
        }

        private static readonly ConditionalWeakTable<Item, LightComponent[]> _statusLightsCache =
            new ConditionalWeakTable<Item, LightComponent[]>();
        private static readonly ConditionalWeakTable<ShieldRuntimeState, SyncSnapshotExtras> _syncExtrasCache =
            new ConditionalWeakTable<ShieldRuntimeState, SyncSnapshotExtras>();

        private double _lastWorldScanTime = -999.0;
        private double _lastHudAfflictionSyncTime = -999.0;

        private readonly RimRepulsionTracker _domeRimTracker = new RimRepulsionTracker(
            stepIntervalSec: 0.05f,
            maxStepDtSec: 0.15f,
            contactCooldownSec: 0.40,
            vfxCooldownSec: 0.20,
            pruneIntervalSec: 5.0,
            contactStaleAgeSec: 10.0,
            vfxStaleAgeSec: 10.0);

        // Reusable scratch buffers to keep per-tick GC minimal
        private readonly List<ShieldRuntimeState> _scratch360 = new List<ShieldRuntimeState>(4);
        private readonly List<ShieldRuntimeState> _scratchDirectional = new List<ShieldRuntimeState>(4);
        private readonly List<ShieldRuntimeState> _scratchEquipped = new List<ShieldRuntimeState>(4);
        private readonly HashSet<ShieldRuntimeState> _visitedPersonalTick = new HashSet<ShieldRuntimeState>();
        private readonly List<Affliction> _scratchBypassed = new List<Affliction>(4);
        private readonly List<Affliction> _scratchWaveAfflictions = new List<Affliction>(2);
        private bool _bypassedScratchInUse;

        public void Initialize(Harmony harmony)
        {
            Instance = this;
            Patches.PersonalDamagePatches.Register(harmony);
            ShieldEventHub.OnServerTick += TickServer;
            ShieldEventHub.OnRoundStarted += HandleRoundStarted;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;
            ShieldControlDispatcher.OnPersonalControlRequested += HandlePersonalControlRequest;
        }

        public void OnLoadCompleted()
        {
            ScanWorldShieldItems();
        }

        public void OnWorldUnload()
        {
            ClearRuntimeCaches();
        }

        public void Stop()
        {
            ShieldEventHub.OnServerTick -= TickServer;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;
            ShieldControlDispatcher.OnPersonalControlRequested -= HandlePersonalControlRequest;
            ResetDomeRimCaches();
            ClearStaticCaches();
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        internal static void ClearRuntimeCaches()
        {
            Instance?.ResetDomeRimCaches();
            ClearStaticCaches();
        }

        private static void ClearStaticCaches()
        {
            _statusLightsCache.Clear();
            _syncExtrasCache.Clear();
        }

        private void HandleRoundStarted()
        {
            ResetDomeRimCaches();
        }

        private void HandleRoundEnded()
        {
            _lastWorldScanTime = -999.0;
            _lastHudAfflictionSyncTime = -999.0;
            ResetDomeRimCaches();
        }

        private void ResetDomeRimCaches()
        {
            _domeRimTracker.Clear();
            _scratch360.Clear();
            _scratchDirectional.Clear();
            _scratchEquipped.Clear();
            _visitedPersonalTick.Clear();
            _scratchBypassed.Clear();
            _scratchWaveAfflictions.Clear();
            _bypassedScratchInUse = false;
        }

        /// <summary>
        /// Pure testable helper enforcing directional barrier Field Interference when a wearer equips
        /// multiple enabled directional personal shields simultaneously (e.g. Buckler + Prosthetic Bulwark).
        /// Uses stable <see cref="IsStrongerDirectionalCandidate"/> ranking (<c>MaxHp</c>, then <c>Item.ID</c>)
        /// so lower-ranked barriers cannot ping-pong or relay for 300 HP.
        /// </summary>
        public static void EvaluateDirectionalStacking(
            IReadOnlyList<ShieldRuntimeState> equippedDirectionalShields,
            out ShieldRuntimeState? disabledShield)
        {
            disabledShield = null;
            if (equippedDirectionalShields == null || equippedDirectionalShields.Count == 0) { return; }

            if (equippedDirectionalShields.Count == 1)
            {
                equippedDirectionalShields[0].IsInterferenceDisabled = false;
                return;
            }

            ShieldRuntimeState? winner = null;
            for (int i = 0; i < equippedDirectionalShields.Count; i++)
            {
                var st = equippedDirectionalShields[i];
                if (!st.IsEnabled) { continue; }
                if (IsStrongerDirectionalCandidate(st, winner))
                {
                    winner = st;
                }
            }

            for (int i = 0; i < equippedDirectionalShields.Count; i++)
            {
                var st = equippedDirectionalShields[i];
                if (winner != null && !ReferenceEquals(st, winner) && st.IsEnabled)
                {
                    st.IsInterferenceDisabled = true;
                    disabledShield = st;
                }
                else
                {
                    st.IsInterferenceDisabled = false;
                }
            }
        }

        /// <summary>
        /// Pure testable helper implementing the Double-360 Field Interference stacking rule.
        /// Keeps the highest-priority enabled 360-degree personal emitter active and disables all lower-priority
        /// 360-degree emitters when <paramref name="allowDouble360"/> is false.
        /// </summary>
        public static void EvaluatePersonalStacking(
            IReadOnlyList<ShieldRuntimeState> equipped360Shields,
            bool allowDouble360,
            out ShieldRuntimeState? disabledShield)
        {
            disabledShield = null;
            if (equipped360Shields == null || equipped360Shields.Count == 0) { return; }

            if (allowDouble360 || equipped360Shields.Count == 1)
            {
                for (int i = 0; i < equipped360Shields.Count; i++)
                {
                    equipped360Shields[i].IsInterferenceDisabled = false;
                }
                return;
            }

            // Find highest priority enabled 360-degree shield (Vanguard priority 2 > Helios priority 1)
            ShieldRuntimeState? winner = null;
            for (int i = 0; i < equipped360Shields.Count; i++)
            {
                var st = equipped360Shields[i];
                if (!st.IsEnabled) { continue; }
                if (winner == null || st.ShieldDef.InterferencePriority > winner.ShieldDef.InterferencePriority)
                {
                    winner = st;
                }
            }

            for (int i = 0; i < equipped360Shields.Count; i++)
            {
                var st = equipped360Shields[i];
                if (winner != null && !ReferenceEquals(st, winner) && st.IsEnabled)
                {
                    st.IsInterferenceDisabled = true;
                    disabledShield = st;
                }
                else
                {
                    st.IsInterferenceDisabled = false;
                }
            }
        }

        /// <summary>
        /// Pure testable absorption gate for personal shields.
        /// Requires operational state, active right-click aiming (<see cref="ShieldRuntimeState.IsAimProjecting"/>)
        /// for <c>AutoActivateOnAim</c> directional shields, and completed projection ramp-up
        /// (<see cref="GetEffectiveProjectionRampUpSec"/>) for windup-gated shields (e.g. 0.35 s on Heavy Bulwark).
        /// </summary>
        public static bool CanAbsorbPersonalHit(ShieldRuntimeState? state)
        {
            if (state == null || state.ShieldDef == null) { return false; }
            if (!state.IsEnabled ||
                state.IsInterferenceDisabled ||
                !state.HasPower ||
                state.LockoutTimer > 0f ||
                state.EmpLockoutTimer > 0f ||
                state.CurrentHp <= 0.001f)
            {
                return false;
            }
            if (state.Item != null && state.Item.Removed) { return false; }
            if (state.ShieldDef.AutoActivateOnAim && !state.IsAimProjecting)
            {
                return false;
            }
            if (AegisShieldsMod.IsAuthoritative &&
                state.ShieldDef.AutoActivateOnAim &&
                GetEffectiveProjectionRampUpSec(state.ShieldDef) > 0f &&
                !HasCompletedProjectionRampUp(state))
            {
                return false;
            }
            return true;
        }

        public const float ProstheticProjectionRampUpSec = 0.35f;
        public const float ProstheticAnchorLingerSec = 0.50f;
        public const float PersonalDisabledLockoutDecayRate = 0.25f;
        public const float PersonalEmpLockoutDamageThresholdFraction = 0.25f;
        public const float BucklerAimMoveSpeedMultiplier = 0.85f;
        public const float BulwarkAimMoveSpeedMultiplier = 0.60f;
        public const float DockedSuitTrickleChargePerSec = 2.0f;
        public const float DomeFriendlyBleedStabilizePerSec = 1.5f;
        public const double DomeToggleSignalDebounceSec = 0.15;

        public const string LocNotifyHeader = "aegis.notify.header";
        public const string LocNotifyInterference360 = "aegis.notify.interference.personal360";
        public const string LocNotifyInterferenceDirectional = "aegis.notify.interference.directional";
        public const string LocNotifyProstheticLimit = "aegis.notify.prosthetic.limit";

        private static readonly Color DefaultNotifyAmberColor = new Color(255, 175, 64, 255);

        internal const float AegisBashBatteryCost = 8.0f;
        internal const float AegisBashBonusStunSec = 0.8f;
        internal const float VanguardDischargeBatteryCost = 12.0f;
        internal const float BatterySnapZeroThreshold = 0.01f;

        /// <summary>
        /// Pure testable EMP lockout threshold rule for personal shields and Sanctuary Domes:
        /// EMP-hardened deep/phase rigs (<c>EmpMultiplier &lt; 3.0f</c> or <c>PhaseDischargeRadiusPx &gt; 0f</c>,
        /// i.e. Abyssal Suit and Vanguard Harness) only enter full offline EMP lockout on shield collapse,
        /// while standard personal shields and domes trigger lockout on collapse or when a single EMP hit
        /// absorbs at least 25% of <paramref name="maxHp"/>.
        /// </summary>
        public static bool ShouldTriggerPersonalEmpLockout(
            ShieldDefinition? def,
            float absorbedDamage,
            float maxHp,
            bool broke)
        {
            if (broke) { return true; }
            if (def == null) { return false; }

            bool isEmpHardened = def.EmpMultiplier < 3.0f || def.PhaseDischargeRadiusPx > 0f;
            if (isEmpHardened)
            {
                return false;
            }

            float safeMax = float.IsFinite(maxHp) && maxHp > 1f ? maxHp : 1f;
            float safeAbsorbed = float.IsFinite(absorbedDamage) ? Math.Max(0f, absorbedDamage) : 0f;
            return safeAbsorbed >= safeMax * PersonalEmpLockoutDamageThresholdFraction;
        }

        /// <summary>
        /// Pure testable helper checking whether a deployed Sanctuary Dome should shield <paramref name="target"/>:
        /// returns <c>false</c> for hostile targets standing inside a friendly dome so enemies never receive free cover.
        /// </summary>
        public static bool ShouldDomeProtectTarget(ShieldRuntimeState? dome, Character? target)
        {
            if (dome == null || target == null || target.Removed || target.IsDead) { return false; }
            return !ShieldManagerHelpers.IsCharacterHostileToTeam(target, ResolveDomeOwnerTeam(dome));
        }

        /// <summary>
        /// Returns the continuous RMB projection ramp-up duration in seconds for <paramref name="def"/>:
        /// uses explicit <see cref="ShieldDefinition.ProjectionRampUpSec"/> when finite and positive,
        /// falling back to <see cref="ProstheticProjectionRampUpSec"/> (0.35 s) for custom
        /// <see cref="ShieldDefinition.ImmobilizeWhileProjecting"/> shields.
        /// </summary>
        public static float GetEffectiveProjectionRampUpSec(ShieldDefinition? def)
        {
            if (def == null) { return 0f; }
            if (float.IsFinite(def.ProjectionRampUpSec) && def.ProjectionRampUpSec > 0f)
            {
                return def.ProjectionRampUpSec;
            }
            return def.ImmobilizeWhileProjecting ? ProstheticProjectionRampUpSec : 0f;
        }

        /// <summary>
        /// Returns true when <paramref name="state"/> either does not require projection ramp-up
        /// or has held RMB aim continuously for at least <see cref="GetEffectiveProjectionRampUpSec"/>.
        /// </summary>
        public static bool HasCompletedProjectionRampUp(ShieldRuntimeState? state)
        {
            if (state == null || state.ShieldDef == null)
            {
                return true;
            }
            float rampUpSec = GetEffectiveProjectionRampUpSec(state.ShieldDef);
            if (rampUpSec <= 0f)
            {
                return true;
            }
            return float.IsFinite(state.AimProjectElapsedSec) &&
                   state.AimProjectElapsedSec >= rampUpSec - 1e-4f;
        }

        /// <summary>
        /// Pure testable timer step for ramp-up shields (e.g. Heavy Bulwark 0.35 s continuous RMB windup)
        /// and optional <c>ImmobilizeWhileProjecting</c> shields (0.50 s post-release anchor linger).
        /// Non-immobilizing ramp-up shields keep <see cref="ShieldRuntimeState.AnchorLingerTimerSec"/> at 0 s
        /// with zero release linger, and both timers clear immediately on collapse, EMP, power loss, or toggle OFF.
        /// </summary>
        public static bool StepProstheticProjectionTimers(ShieldRuntimeState? state, bool isCharAiming, float dt)
        {
            if (state == null || state.ShieldDef == null) { return false; }
            var def = state.ShieldDef;
            bool operational = state.IsEnabled &&
                               !state.IsInterferenceDisabled &&
                               state.HasPower &&
                               state.LockoutTimer <= 0f &&
                               state.EmpLockoutTimer <= 0f &&
                               state.CurrentHp > 0.001f &&
                               (state.Item == null || !state.Item.Removed);

            float rampUpSec = GetEffectiveProjectionRampUpSec(def);
            bool hasRampUp = rampUpSec > 0f;
            bool hasImmobilize = def.ImmobilizeWhileProjecting;

            if (!hasRampUp && !hasImmobilize)
            {
                bool active = operational && (!def.AutoActivateOnAim || isCharAiming);
                if (def.AutoActivateOnAim)
                {
                    state.IsAimProjecting = active;
                }
                return active;
            }

            if (!operational)
            {
                state.AimProjectElapsedSec = 0f;
                state.AnchorLingerTimerSec = 0f;
                state.LastAimAnchorTime = -999.0;
                state.IsAimProjecting = false;
                return false;
            }

            float safeDt = float.IsFinite(dt) && dt > 0f ? dt : 0f;
            if (isCharAiming)
            {
                state.AimProjectElapsedSec = hasRampUp
                    ? Math.Min(rampUpSec, state.AimProjectElapsedSec + safeDt)
                    : 0f;
                if (hasImmobilize)
                {
                    state.AnchorLingerTimerSec = ProstheticAnchorLingerSec;
                }
                else
                {
                    state.AnchorLingerTimerSec = 0f;
                    state.LastAimAnchorTime = -999.0;
                }
                bool ready = HasCompletedProjectionRampUp(state);
                state.IsAimProjecting = ready;
                return ready;
            }

            state.AimProjectElapsedSec = 0f;
            state.IsAimProjecting = false;
            if (hasImmobilize && state.AnchorLingerTimerSec > 0f)
            {
                state.AnchorLingerTimerSec = Math.Max(0f, state.AnchorLingerTimerSec - safeDt);
            }
            else if (!hasImmobilize)
            {
                state.AnchorLingerTimerSec = 0f;
                state.LastAimAnchorTime = -999.0;
            }
            return false;
        }

        /// <summary>
        /// Computes effective lockout decay delta-time for wearable personal shields.
        /// Toggling a collapsed/EMP-disrupted personal shield OFF slows lockout decay to 25%
        /// (<see cref="PersonalDisabledLockoutDecayRate"/>) so swapping OFF a broken OuterClothes
        /// shield to activate a Bag Helios-360 cannot bypass collapse lockout.
        /// </summary>
        public static float ComputePersonalLockoutTickDt(bool isEnabled, float dt)
        {
            if (!float.IsFinite(dt) || dt <= 0f) { return 0f; }
            return isEnabled ? dt : (dt * PersonalDisabledLockoutDecayRate);
        }

        /// <summary>
        /// Stable directional barrier ranking: prefers higher <see cref="ShieldRuntimeState.MaxHp"/>,
        /// then lower <see cref="Item.ID"/> (never flipping on live <see cref="ShieldRuntimeState.CurrentHp"/>,
        /// eliminating Buckler + Bulwark 300 HP ping-pong).
        /// </summary>
        internal static bool IsStrongerDirectionalCandidate(ShieldRuntimeState candidate, ShieldRuntimeState? currentBest)
        {
            if (currentBest == null) { return true; }
            if (candidate.MaxHp > currentBest.MaxHp + 0.001f) { return true; }
            if (currentBest.MaxHp > candidate.MaxHp + 0.001f) { return false; }
            ushort candId = candidate.Item?.ID ?? ushort.MaxValue;
            ushort bestId = currentBest.Item?.ID ?? ushort.MaxValue;
            return candId < bestId;
        }

        /// <summary>
        /// Deterministic strength comparison between two active Sanctuary Domes:
        /// prefers higher <see cref="ShieldRuntimeState.CurrentHp"/>, then higher <see cref="ShieldRuntimeState.MaxHp"/>,
        /// then lower <see cref="Item.ID"/>.
        /// </summary>
        internal static bool IsStrongerShieldCandidate(ShieldRuntimeState candidate, ShieldRuntimeState? currentBest)
        {
            if (currentBest == null) { return true; }
            if (candidate.CurrentHp > currentBest.CurrentHp + 0.001f) { return true; }
            if (currentBest.CurrentHp > candidate.CurrentHp + 0.001f) { return false; }
            if (candidate.MaxHp > currentBest.MaxHp + 0.001f) { return true; }
            if (currentBest.MaxHp > candidate.MaxHp + 0.001f) { return false; }
            ushort candId = candidate.Item?.ID ?? ushort.MaxValue;
            ushort bestId = currentBest.Item?.ID ?? ushort.MaxValue;
            return candId < bestId;
        }

        /// <summary>
        /// Pure directional mutual-exclusion selector: given active operational directional shields
        /// on the same character (e.g. handheld Buckler + prosthetic Bulwark), returns only the single
        /// highest-ranked active shield by stable <c>MaxHp</c> then <c>Item.ID</c> (never stacking or ping-ponging).
        /// </summary>
        public static ShieldRuntimeState? SelectStrongestDirectionalShield(IReadOnlyList<ShieldRuntimeState>? candidates)
        {
            if (candidates == null || candidates.Count == 0) { return null; }
            ShieldRuntimeState? best = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                var st = candidates[i];
                if (st == null || !CanAbsorbPersonalHit(st)) { continue; }
                if (IsStrongerDirectionalCandidate(st, best))
                {
                    best = st;
                }
            }
            return best;
        }

        /// <summary>
        /// Pure Sanctuary Dome non-stacking selector: returns only the single strongest operational
        /// Sanctuary Dome among <paramref name="coveringDomes"/>.
        /// </summary>
        public static ShieldRuntimeState? SelectStrongestCoveringDome(IReadOnlyList<ShieldRuntimeState>? coveringDomes)
        {
            if (coveringDomes == null || coveringDomes.Count == 0) { return null; }
            ShieldRuntimeState? best = null;
            for (int i = 0; i < coveringDomes.Count; i++)
            {
                var dome = coveringDomes[i];
                if (dome == null ||
                    !dome.IsEnabled ||
                    dome.IsInterferenceDisabled ||
                    !dome.HasPower ||
                    dome.LockoutTimer > 0f ||
                    dome.EmpLockoutTimer > 0f ||
                    dome.CurrentHp <= 0.001f)
                {
                    continue;
                }
                if (dome.Item != null && (dome.Item.Removed || dome.Item.ParentInventory != null)) { continue; }
                if (IsStrongerShieldCandidate(dome, best))
                {
                    best = dome;
                }
            }
            return best;
        }

        /// <summary>
        /// Enforces Sanctuary Dome non-stacking Field Interference across deployed overlapping domes:
        /// whenever two deployed, enabled, intact domes on the same submarine (or both in open water)
        /// have overlapping radii (<c>dist &lt; rA + rB</c>), the lower-ranked dome is marked
        /// <see cref="ShieldRuntimeState.IsInterferenceDisabled"/> so stacked domes cannot cascade or relay.
        /// Stable ranking uses higher <see cref="ShieldRuntimeState.MaxHp"/> then lower <see cref="Item.ID"/>.
        /// </summary>
        public static void EvaluateDomeOverlapInterference(IReadOnlyList<ShieldRuntimeState>? domes)
        {
            if (domes == null || domes.Count == 0) { return; }

            if (domes.Count == 1)
            {
                var sole = domes[0];
                if (sole != null && sole.IsInterferenceDisabled)
                {
                    sole.IsInterferenceDisabled = false;
                    sole.MarkDirty();
                }
                return;
            }

            int count = domes.Count;
            ulong prevMask = 0UL;
            ulong eligibleMask = 0UL;
            for (int i = 0; i < count; i++)
            {
                var d = domes[i];
                if (d == null) { continue; }
                if (i < 64 && d.IsInterferenceDisabled) { prevMask |= (1UL << i); }
                bool eligible = d.Item != null &&
                                !d.Item.Removed &&
                                d.Item.ParentInventory == null &&
                                d.IsEnabled &&
                                d.Item.Condition > 0.1f;
                if (eligible)
                {
                    if (i < 64) { eligibleMask |= (1UL << i); }
                }
                else
                {
                    d.IsInterferenceDisabled = false;
                }
            }

            // Greedy rank-order selection (higher MaxHp, tie-break lower Item.ID) so overlapping clusters
            // and chains A-B-C resolve deterministically without swapping winners mid-collapse.
            ulong resolvedMask = 0UL;
            int limit = Math.Min(count, 64);
            while (true)
            {
                int winnerIdx = -1;
                ShieldRuntimeState? winner = null;
                for (int i = 0; i < limit; i++)
                {
                    ulong bit = 1UL << i;
                    if ((eligibleMask & bit) == 0UL || (resolvedMask & bit) != 0UL) { continue; }
                    var cand = domes[i];
                    if (cand == null) { continue; }
                    if (winner == null ||
                        cand.MaxHp > winner.MaxHp + 0.5f ||
                        (Math.Abs(cand.MaxHp - winner.MaxHp) <= 0.5f && (cand.Item?.ID ?? ushort.MaxValue) < (winner.Item?.ID ?? ushort.MaxValue)))
                    {
                        winner = cand;
                        winnerIdx = i;
                    }
                }

                if (winnerIdx < 0 || winner == null) { break; }

                resolvedMask |= (1UL << winnerIdx);
                winner.IsInterferenceDisabled = false;

                float rWin = GetEffectiveDomeRadius(winner);
                Vector2 posWin = winner.Item!.WorldPosition;
                Submarine? subWin = winner.Item.Submarine;

                for (int j = 0; j < limit; j++)
                {
                    ulong jBit = 1UL << j;
                    if ((eligibleMask & jBit) == 0UL || (resolvedMask & jBit) != 0UL) { continue; }
                    var other = domes[j];
                    if (other?.Item == null) { continue; }
                    if (!ReferenceEquals(other.Item.Submarine, subWin)) { continue; }

                    float sumR = rWin + GetEffectiveDomeRadius(other);
                    if (Vector2.DistanceSquared(posWin, other.Item.WorldPosition) < sumR * sumR)
                    {
                        other.IsInterferenceDisabled = true;
                        resolvedMask |= jBit;
                    }
                }
            }

            for (int i = 0; i < limit; i++)
            {
                var d = domes[i];
                if (d == null) { continue; }
                bool prevDisabled = (prevMask & (1UL << i)) != 0UL;
                if (prevDisabled != d.IsInterferenceDisabled)
                {
                    d.MarkDirty();
                }
            }
        }

        /// <summary>
        /// Computes live per-second idle battery drain for an equipped personal shield.
        /// Guarantees 0 drain when unpowered, disabled, interference-disabled, EMP-locked, or retracted
        /// (<c>AutoActivateOnAim &amp;&amp; !IsAimProjecting</c>).
        /// </summary>
        public static float ComputePersonalIdleDrainPerSec(ShieldRuntimeState? state)
        {
            if (state == null || state.ShieldDef == null) { return 0f; }
            var def = state.ShieldDef;
            if (!state.HasPower ||
                !state.IsEnabled ||
                state.IsInterferenceDisabled ||
                state.EmpLockoutTimer > 0f ||
                state.LockoutTimer > 0f ||
                state.CurrentHp <= 0.001f)
            {
                return 0f;
            }
            if (def.AutoActivateOnAim && !state.IsAimProjecting)
            {
                return 0f;
            }
            bool applyUnderwaterPenalty = state.IsUnderwater && !def.UnderwaterSealed;
            float drainMult = applyUnderwaterPenalty ? ShieldDefinitions.GlobalRules.UnderwaterDrainMultiplier : 1.0f;
            return Math.Max(0f, def.IdleBatteryDrainPerSec) * drainMult;
        }

        /// <summary>
        /// Computes immediate battery condition drain incurred when a personal/dome shield absorbs combat damage.
        /// Returns 0 when powered by submarine grid wiring or when damage/cost is non-positive.
        /// </summary>
        public static float ComputeImpactBatteryCost(ShieldDefinition? def, float absorbedDamage, bool onGridPower)
        {
            if (def == null || onGridPower || !float.IsFinite(absorbedDamage) || absorbedDamage <= 0f) { return 0f; }
            return absorbedDamage * Math.Max(0f, def.ImpactBatteryCostPerHp);
        }

        /// <summary>
        /// Pure battery condition post-drain helper that snaps residual sub-threshold charge (&lt;= 0.01)
        /// cleanly to 0 so Barotrauma fires <c>OnItemBroken</c> and instant multiplayer condition sync.
        /// </summary>
        public static float ComputePostDrainBatteryCondition(float currentCondition, float drainAmount)
        {
            return ShieldManagerHelpers.ComputePostDrainCondition(currentCondition, drainAmount, BatterySnapZeroThreshold);
        }

        /// <summary>
        /// Enforces valid active equipment slots per personal shield category so stowed, carried-in-hands 360° rigs,
        /// uninstalled prosthetics, and hand-carried deployable domes never drain battery or project fields.
        /// </summary>
        public static bool IsValidActiveEquipSlot(ShieldDefinition? def, InvSlotType slot)
        {
            if (def == null || !def.IsPersonal) { return false; }

            switch (def.Category)
            {
                case ShieldCategory.PersonalDirectional:
                    if (!string.IsNullOrEmpty(def.Slot) &&
                        def.Slot.IndexOf("Prosthetic", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return slot == InvSlotType.LeftHandProsthetic || slot == InvSlotType.RightHandProsthetic;
                    }
                    return slot == InvSlotType.LeftHand || slot == InvSlotType.RightHand;

                case ShieldCategory.Personal360:
                    if (string.Equals(def.Slot, "Bag", StringComparison.OrdinalIgnoreCase))
                    {
                        return slot == InvSlotType.Bag;
                    }
                    if (string.Equals(def.Slot, "OuterClothes", StringComparison.OrdinalIgnoreCase))
                    {
                        return slot == InvSlotType.OuterClothes;
                    }
                    return slot == InvSlotType.Bag || slot == InvSlotType.OuterClothes;

                case ShieldCategory.DeployableDome:
                    return false;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Validates that <paramref name="item"/> is currently equipped in an exact active inventory slot
        /// permitted by <see cref="IsValidActiveEquipSlot"/> on <paramref name="ch"/> (rejecting Bag-stowed
        /// Bucklers, hand-carried 360° rigs, and uninstalled prosthetics).
        /// </summary>
        public static bool IsItemInValidActiveEquipSlot(Character? ch, Item? item, ShieldDefinition? def)
        {
            if (ch == null || ch.Removed || ch.Inventory == null || item == null || item.Removed || def == null)
            {
                return false;
            }

            var inv = ch.Inventory;
            var slots = inv.SlotTypes;
            if (slots == null)
            {
                return ch.HasEquippedItem(item);
            }

            for (int i = 0; i < slots.Length; i++)
            {
                if (ReferenceEquals(inv.GetItemAt(i), item) && IsValidActiveEquipSlot(def, slots[i]))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Returns true if <paramref name="def"/> is a cybernetic prosthetic personal shield
        /// (e.g. <c>aegis_prosthetic_arm</c>), subject to the single-arm installation limit.
        /// </summary>
        public static bool IsProstheticShieldDef(ShieldDefinition? def)
        {
            return def != null &&
                   def.Category == ShieldCategory.PersonalDirectional &&
                   !string.IsNullOrEmpty(def.Slot) &&
                   def.Slot.IndexOf("Prosthetic", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Returns true if <paramref name="item"/> is an installed or unequipped prosthetic shield item.
        /// </summary>
        public static bool IsProstheticShieldItem(Item? item)
        {
            return item != null &&
                   !item.Removed &&
                   ShieldDefinitions.TryGet(item, out var def) &&
                   IsProstheticShieldDef(def);
        }

        /// <summary>
        /// Pure testable single-arm installation rule: rejects placing a prosthetic shield into
        /// <see cref="InvSlotType.LeftHandProsthetic"/> or <see cref="InvSlotType.RightHandProsthetic"/>
        /// when the opposite prosthetic slot already holds a different prosthetic shield item.
        /// </summary>
        public static bool ShouldRejectDualProstheticSlot(
            InvSlotType targetSlot,
            bool isItemProstheticShield,
            bool oppositeSlotHasDifferentProstheticShield)
        {
            if (!isItemProstheticShield || !oppositeSlotHasDifferentProstheticShield) { return false; }
            return targetSlot == InvSlotType.LeftHandProsthetic || targetSlot == InvSlotType.RightHandProsthetic;
        }

        /// <summary>
        /// Evaluates whether putting <paramref name="item"/> into slot <paramref name="slotIndex"/> of
        /// <paramref name="inv"/> would violate the single-arm prosthetic shield limit.
        /// Moving the same installed arm from Left to Right (or swapping on the same arm) remains allowed.
        /// </summary>
        public static bool ShouldRejectDualProstheticEquip(CharacterInventory? inv, Item? item, int slotIndex)
        {
            if (inv == null || item == null || item.Removed || inv.SlotTypes == null) { return false; }
            if (slotIndex < 0 || slotIndex >= inv.SlotTypes.Length) { return false; }

            InvSlotType targetSlot = inv.SlotTypes[slotIndex];
            if (targetSlot != InvSlotType.LeftHandProsthetic && targetSlot != InvSlotType.RightHandProsthetic)
            {
                return false;
            }

            if (!IsProstheticShieldItem(item))
            {
                return false;
            }

            InvSlotType oppositeSlot = targetSlot == InvSlotType.LeftHandProsthetic
                ? InvSlotType.RightHandProsthetic
                : InvSlotType.LeftHandProsthetic;
            var oppositeItem = inv.GetItemInLimbSlot(oppositeSlot);
            bool oppositeHasDifferent = oppositeItem != null &&
                                        !oppositeItem.Removed &&
                                        !ReferenceEquals(oppositeItem, item) &&
                                        IsProstheticShieldItem(oppositeItem);

            return ShouldRejectDualProstheticSlot(targetSlot, true, oppositeHasDifferent);
        }

        /// <summary>
        /// Pure testable movement-lock gate: returns true when <paramref name="state"/> represents an
        /// operational shield configured with <see cref="ShieldDefinition.ImmobilizeWhileProjecting"/>
        /// that is actively projecting (including RMB hold-to-aim when <c>AutoActivateOnAim</c> is set).
        /// </summary>
        public static bool ShouldImmobilizeForState(ShieldRuntimeState? state, bool isAiming)
        {
            if (state == null || state.ShieldDef == null) { return false; }
            if (!state.ShieldDef.ImmobilizeWhileProjecting) { return false; }
            if (!state.IsEnabled ||
                state.IsInterferenceDisabled ||
                !state.HasPower ||
                state.LockoutTimer > 0f ||
                state.EmpLockoutTimer > 0f ||
                state.CurrentHp <= 0.001f)
            {
                return false;
            }
            if (state.Item != null && state.Item.Removed) { return false; }
            if (state.ShieldDef.AutoActivateOnAim && !isAiming && state.AnchorLingerTimerSec <= 0f) { return false; }
            return true;
        }

        /// <summary>
        /// Pure movement speed multiplier for a directional personal shield:
        /// returns <c>0f</c> when immobilized by an active/lingering <c>ImmobilizeWhileProjecting</c> shield,
        /// the configured <see cref="ShieldDefinition.AimMoveSpeedMultiplier"/> (e.g. <c>0.85f</c> for
        /// <c>aegis_directional_shield</c>, <c>0.60f</c> for <c>aegis_prosthetic_arm</c>) while operational
        /// and projecting, and <c>1.0f</c> otherwise.
        /// </summary>
        public static float ComputeDirectionalMoveSpeedMultiplier(ShieldRuntimeState? state, bool isAiming)
        {
            if (state == null || state.ShieldDef == null) { return 1.0f; }
            if (ShouldImmobilizeForState(state, isAiming)) { return 0f; }

            float aimSpeedMult = float.IsFinite(state.ShieldDef.AimMoveSpeedMultiplier)
                ? Math.Clamp(state.ShieldDef.AimMoveSpeedMultiplier, 0f, 1.0f)
                : 1.0f;
            if (aimSpeedMult >= 0.999f) { return 1.0f; }

            if (!state.IsEnabled ||
                state.IsInterferenceDisabled ||
                !state.HasPower ||
                state.LockoutTimer > 0f ||
                state.EmpLockoutTimer > 0f ||
                state.CurrentHp <= 0.001f)
            {
                return 1.0f;
            }
            if (state.Item != null && state.Item.Removed) { return 1.0f; }
            if (state.ShieldDef.AutoActivateOnAim && !isAiming) { return 1.0f; }
            return aimSpeedMult;
        }

        /// <summary>
        /// Computes the combined movement speed multiplier for <paramref name="character"/> across all equipped
        /// directional personal shields (<c>0f</c> for optional <c>ImmobilizeWhileProjecting</c> anchor/linger,
        /// <c>0.60f</c> for raised Aegis-Link Heavy Bulwark, <c>0.85f</c> for raised Aegis-IV Hardlight Buckler,
        /// <c>1.0f</c> otherwise).
        /// </summary>
        public static float GetCharacterShieldMoveSpeedMultiplier(Character? character)
        {
            if (character == null || character.Removed || character.IsDead || character.Inventory == null)
            {
                return 1.0f;
            }

            var inv = character.Inventory;
            float mult = 1.0f;
            for (int i = 0; i < DirectionalSlots.Length; i++)
            {
                InvSlotType slot = DirectionalSlots[i];
                var item = inv.GetItemInLimbSlot(slot);
                if (item == null || item.Removed) { continue; }
                if (!ShieldStateStore.TryGet(item, out var st) || st == null) { continue; }
                if (!IsValidActiveEquipSlot(st.ShieldDef, slot)) { continue; }

                bool isAiming =
#if CLIENT
                    (AegisShieldsMod.IsAuthoritative || ReferenceEquals(character, Character.Controlled))
                        ? ShieldControlDispatcher.IsCharacterAiming(character)
                        : (st.IsAimProjecting || ShieldControlDispatcher.IsCharacterAiming(character));
#else
                    ShieldControlDispatcher.IsCharacterAiming(character);
#endif

                if (!AegisShieldsMod.IsAuthoritative && st.ShieldDef.ImmobilizeWhileProjecting)
                {
                    SyncClientAnchorLingerPrediction(st, isAiming);
                }

                float slotMult = ComputeDirectionalMoveSpeedMultiplier(st, isAiming);
                if (slotMult < mult)
                {
                    mult = slotMult;
                    if (mult <= 0f) { return 0f; }
                }
            }

            return mult;
        }

        private static void SyncClientAnchorLingerPrediction(ShieldRuntimeState st, bool isAiming)
        {
            if (!st.IsOperational)
            {
                st.AnchorLingerTimerSec = 0f;
                st.LastAimAnchorTime = -999.0;
                return;
            }

            double now = Timing.TotalTime;
            if (isAiming)
            {
                st.AnchorLingerTimerSec = ProstheticAnchorLingerSec;
                st.LastAimAnchorTime = now;
            }
            else if (st.LastAimAnchorTime > 0.0)
            {
                double elapsed = now - st.LastAimAnchorTime;
                st.AnchorLingerTimerSec = (elapsed >= 0.0 && elapsed < ProstheticAnchorLingerSec)
                    ? (float)(ProstheticAnchorLingerSec - elapsed)
                    : 0f;
            }
        }

        /// <summary>
        /// Stateless live movement-lock check called by Harmony movement &amp; propulsion hooks on
        /// Singleplayer, Dedicated Server, and Multiplayer Client prediction.
        /// Guarantees zero sticky lockouts when the shield breaks, loses power, gets EMP'd, is toggled off, or is unequipped.
        /// </summary>
        public static bool ShouldImmobilizeCharacter(Character? character)
        {
            if (character == null || character.Removed || character.IsDead || character.Inventory == null)
            {
                return false;
            }

            var inv = character.Inventory;
            for (int i = 0; i < DirectionalSlots.Length; i++)
            {
                InvSlotType slot = DirectionalSlots[i];
                var item = inv.GetItemInLimbSlot(slot);
                if (item == null || item.Removed) { continue; }
                if (!ShieldStateStore.TryGet(item, out var st) || st == null) { continue; }
                if (!st.ShieldDef.ImmobilizeWhileProjecting || !IsValidActiveEquipSlot(st.ShieldDef, slot)) { continue; }

                bool isAiming =
#if CLIENT
                    (AegisShieldsMod.IsAuthoritative || ReferenceEquals(character, Character.Controlled))
                        ? ShieldControlDispatcher.IsCharacterAiming(character)
                        : (st.IsAimProjecting || ShieldControlDispatcher.IsCharacterAiming(character));
#else
                    ShieldControlDispatcher.IsCharacterAiming(character);
#endif
                if (!AegisShieldsMod.IsAuthoritative)
                {
                    SyncClientAnchorLingerPrediction(st, isAiming);
                }

                if (ShouldImmobilizeForState(st, isAiming))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Server-authoritative runtime failsafe evicting a second installed prosthetic shield arm
        /// (e.g. from legacy saves, sub editor spawns, or console commands that bypass inventory slot checks).
        /// </summary>
        private static void EnforceSingleProstheticEquipped(Character character)
        {
            if (character == null || character.Inventory == null) { return; }
            var inv = character.Inventory;

            var leftItem = inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
            var rightItem = inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
            if (leftItem == null || rightItem == null || leftItem.Removed || rightItem.Removed) { return; }
            if (ReferenceEquals(leftItem, rightItem)) { return; }
            if (!IsProstheticShieldItem(leftItem) || !IsProstheticShieldItem(rightItem)) { return; }

            bool movedToAny = inv.TryPutItem(rightItem, character, AnySlotOnly, createNetworkEvent: true);
            if (!movedToAny && ReferenceEquals(inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), rightItem))
            {
                rightItem.Drop(character, createNetworkEvent: true, setTransform: true);
            }

            NotifyPlayer(
                character,
                LocNotifyProstheticLimit,
                "Only one Aegis-Link Cybernetic Shield Arm can be installed at a time.");
        }

        /// <summary>
        /// Resolves the friendly team for a deployed Sanctuary Dome.
        /// Prefers explicit persisted <see cref="ShieldRuntimeState.OwnerTeam"/> (updated when players deploy/toggle),
        /// never inheriting <see cref="CharacterTeamType.None"/> from wrecks, beacons, or abandoned outposts.
        /// </summary>
        public static CharacterTeamType ResolveDomeOwnerTeam(ShieldRuntimeState? dome)
        {
            if (dome == null) { return CharacterTeamType.Team1; }
            if (dome.HasExplicitOwnerTeam)
            {
                return dome.OwnerTeam;
            }

            var subTeam = dome.Item?.Submarine?.TeamID;
            if (subTeam == CharacterTeamType.Team1 || subTeam == CharacterTeamType.Team2)
            {
                return subTeam.Value;
            }

            var mainTeam = Submarine.MainSub?.TeamID;
            if (mainTeam == CharacterTeamType.Team1 || mainTeam == CharacterTeamType.Team2)
            {
                return mainTeam.Value;
            }

            return CharacterTeamType.Team1;
        }

        private static void AssignDomeOwnerTeam(ShieldRuntimeState state, Character? actor, bool isCarrierOrPickup = false)
        {
            if (state.ShieldDef.Category != ShieldCategory.DeployableDome || actor == null) { return; }
            if (actor.TeamID != CharacterTeamType.Team1 && actor.TeamID != CharacterTeamType.Team2) { return; }

            // Only update OwnerTeam when picked up/carried, initially unclaimed, or operated by a friendly teammate.
            // Hostile actors can never hijack a deployed dome's OwnerTeam.
            if (!isCarrierOrPickup &&
                state.HasExplicitOwnerTeam &&
                !ShieldManagerHelpers.IsCharacterFriendlyToTeam(actor, state.OwnerTeam))
            {
                return;
            }

            if (!state.HasExplicitOwnerTeam || state.OwnerTeam != actor.TeamID)
            {
                state.OwnerTeam = actor.TeamID;
                state.HasExplicitOwnerTeam = true;
                state.MarkDirty();
            }
        }

        private static void EmitAudioCue(
            ShieldRuntimeState state,
            string eventName,
            Vector2 worldPos,
            float volumeScale = 1.0f,
            float? freqOverride = null)
        {
            if (state?.Item == null || state.Item.Removed || string.IsNullOrEmpty(eventName)) { return; }
            ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(
                itemId: state.Item.ID,
                eventName: eventName,
                worldPos: worldPos,
                volumeScale: volumeScale,
                freqOverride: freqOverride,
                isSubmarine: state.ShieldDef?.IsSubmarine ?? false));
        }

        internal static bool IsPoweredDivingSuitLocker(Item? containerItem)
        {
            if (containerItem == null || containerItem.Removed) { return false; }
            if (!containerItem.HasTag(TagDivingSuitContainer)) { return false; }
            var powered = containerItem.GetComponent<Powered>();
            if (powered == null) { return false; }
            float minVoltage = powered.MinVoltage > 0.01f ? powered.MinVoltage : 0.5f;
            return powered.Voltage >= minVoltage;
        }

        internal static float ComputeTrickleChargeDelta(float currentCondition, float maxCondition, float dt)
        {
            if (!float.IsFinite(currentCondition) || !float.IsFinite(maxCondition) || !float.IsFinite(dt) || dt <= 0f)
            {
                return 0f;
            }
            if (currentCondition >= maxCondition - 0.01f) { return 0f; }
            return Math.Min(maxCondition - currentCondition, DockedSuitTrickleChargePerSec * dt);
        }

        private static void TryTrickleChargeDockedSuitBatteries(Item? suitItem, float dt)
        {
            if (suitItem == null || suitItem.Removed || dt <= 0f) { return; }
            if (suitItem.ParentInventory?.Owner is not Item locker || !IsPoweredDivingSuitLocker(locker))
            {
                return;
            }

            var ownInv = suitItem.OwnInventory;
            if (ownInv == null) { return; }

            int cap = ownInv.Capacity;
            for (int i = 0; i < cap; i++)
            {
                var cell = ownInv.GetItemAt(i);
                if (!IsBatteryCell(cell)) { continue; }
                float maxCond = Math.Max(1f, cell!.MaxCondition);
                float delta = ComputeTrickleChargeDelta(cell.Condition, maxCond, dt);
                if (delta <= 0f) { continue; }

                using (InternalConditionMutationScope.Enter())
                {
                    cell.Condition = Math.Min(maxCond, cell.Condition + delta);
                }
                // Trickle-charge one battery cell at a time at 2.0/s (smooth, balanced for dual-cell suits)
                return;
            }
        }

        /// <summary>
        /// Main authoritative tick invoked from <see cref="ShieldEventHub.OnServerTick"/>.
        /// Updates equipped personal shields, stacking interference, batteries, recharge timers,
        /// Sanctuary Domes, and vanilla HUD buff afflictions.
        /// </summary>
        public void TickServer(float dt)
        {
            if (dt <= 0f || !AegisShieldsMod.IsAuthoritative) { return; }

            double now = Timing.TotalTime;
            if (now - _lastWorldScanTime >= 1.5)
            {
                _lastWorldScanTime = now;
                ScanWorldShieldItems();
            }

            bool syncAfflictions = (now - _lastHudAfflictionSyncTime) >= 0.25;
            if (syncAfflictions)
            {
                _lastHudAfflictionSyncTime = now;
            }

            // 1. Update equipped shields on every living human character
            _visitedPersonalTick.Clear();
            var chars = Character.CharacterList;
            for (int cIdx = 0; cIdx < chars.Count; cIdx++)
            {
                var character = chars[cIdx];
                if (character == null || character.Removed || character.IsDead || !character.IsHuman || character.Inventory == null)
                {
                    continue;
                }

                UpdateCharacterShields(character, dt, now, syncAfflictions);
            }

            // 1b. Sweep unequipped, dropped, Bag-stowed, or dead-wearer personal shields so lights/flags/timers don't freeze
            var allPersonal = ShieldStateStore.ActivePersonalShields;
            for (int i = 0; i < allPersonal.Count; i++)
            {
                var st = allPersonal[i];
                if (st?.Item == null || st.Item.Removed || _visitedPersonalTick.Contains(st)) { continue; }
                TickUnequippedPersonalShield(st, dt, now);
            }
            _visitedPersonalTick.Clear();
            _scratch360.Clear();
            _scratchDirectional.Clear();
            _scratchEquipped.Clear();

            // 2. Enforce Sanctuary Dome overlap interference & update deployed projectors in the world
            var domes = ShieldStateStore.ActiveDomes;
            EvaluateDomeOverlapInterference(domes);
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome == null || dome.Item == null || dome.Item.Removed) { continue; }
                UpdateSanctuaryDome(dome, dt, now);
            }

            // 2b. 20 Hz strict anti-cheese rim repulsion pass for operational Sanctuary Domes
            if (_domeRimTracker.TryAdvanceStep(dt, now, out float domeStepDt))
            {
                TickSanctuaryDomeRimRepulsion(domeStepDt, now);
            }
        }

        private static void ClampPressureProtectionToCurrentGear(Character? character, Item? extraWornItem = null)
        {
            if (character == null || character.Removed) { return; }

            float targetDepth = ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(character, extraWornItem);
            var inv = character.Inventory;
            if (inv != null)
            {
                var currentOuter = inv.GetItemInLimbSlot(InvSlotType.OuterClothes);
                if (currentOuter != null && !currentOuter.Removed &&
                    ShieldStateStore.TryGet(currentOuter, out var currentState) &&
                    currentState?.ShieldDef != null &&
                    currentState.ShieldDef.EmergencyPressureProtectionMeters > 0f &&
                    currentState.IsOperational &&
                    currentState.LockoutTimer <= 0f)
                {
                    targetDepth = Math.Max(targetDepth, currentState.ShieldDef.EmergencyPressureProtectionMeters);
                }
            }

            character.pressureProtection = Math.Min(character.pressureProtection, targetDepth);
        }

        private static void TickUnequippedPersonalShield(ShieldRuntimeState state, float dt, double now)
        {
            var prevOwner = state.OwnerCharacter;
            if (state.AppliedPressureBoost)
            {
                ClampPressureProtectionToCurrentGear(prevOwner);
                state.AppliedPressureBoost = false;
            }

            bool changed = state.HasPower || state.IsAimProjecting || state.IsInterferenceDisabled;
            state.OwnerCharacter = null;
            state.HasPower = false;
            state.IsAimProjecting = false;
            state.AimProjectElapsedSec = 0f;
            state.AnchorLingerTimerSec = 0f;
            state.LastAimAnchorTime = -999.0;
            state.IsInterferenceDisabled = false;
            state.NotifiedInterference = false;

            // Unequipped/stowed/dropped collapsed shields decay lockout at the same 0.25x rate as disabled rigs
            // so dragging a broken Vanguard/Suit off OuterClothes cannot bypass collapse lockout.
            float lockoutDt = ComputePersonalLockoutTickDt(isEnabled: false, dt);
            if (state.RechargeDelayTimer > 0f) { state.RechargeDelayTimer = Math.Max(0f, state.RechargeDelayTimer - dt); }
            if (state.LockoutTimer > 0f)
            {
                state.LockoutTimer = Math.Max(0f, state.LockoutTimer - lockoutDt);
                if (state.LockoutTimer <= 0f) { changed = true; }
            }
            if (state.EmpLockoutTimer > 0f)
            {
                state.EmpLockoutTimer = Math.Max(0f, state.EmpLockoutTimer - lockoutDt);
                if (state.EmpLockoutTimer <= 0f) { changed = true; }
            }

            // P2 QoL: trickle-charge battery cells inside Aegis diving suits docked in powered divingsuitlockers
            if (state.ShieldDef.UnderwaterSealed && state.Item != null && !state.Item.Removed)
            {
                TryTrickleChargeDockedSuitBatteries(state.Item, dt);
            }

            UpdateShieldLight(state, false);
            if (changed)
            {
                state.MarkDirty();
                EmitStateChangedIfNeeded(state, now);
            }
        }

        private void ScanWorldShieldItems()
        {
            var items = Item.ItemList;
            if (items == null) { return; }
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || item.Removed) { continue; }
                if (ShieldDefinitions.TryGet(item, out var def) && def.IsPersonal)
                {
                    ShieldStateStore.GetOrCreate(item);
                }
            }
        }

        private void UpdateCharacterShields(Character character, float dt, double now, bool syncAfflictions)
        {
            EnforceSingleProstheticEquipped(character);

            _scratchEquipped.Clear();
            _scratch360.Clear();
            _scratchDirectional.Clear();

            CollectEquippedShield(character, InvSlotType.LeftHand, _scratchEquipped, _scratch360, _scratchDirectional);
            CollectEquippedShield(character, InvSlotType.RightHand, _scratchEquipped, _scratch360, _scratchDirectional);
            int countBeforeProsthetics = _scratchEquipped.Count;
            CollectEquippedShield(character, InvSlotType.LeftHandProsthetic, _scratchEquipped, _scratch360, _scratchDirectional);
            // Single-arm failsafe: never tick/activate a second prosthetic shield if Left already holds one
            if (_scratchEquipped.Count == countBeforeProsthetics)
            {
                CollectEquippedShield(character, InvSlotType.RightHandProsthetic, _scratchEquipped, _scratch360, _scratchDirectional);
            }
            CollectEquippedShield(character, InvSlotType.Bag, _scratchEquipped, _scratch360, _scratchDirectional);
            CollectEquippedShield(character, InvSlotType.OuterClothes, _scratchEquipped, _scratch360, _scratchDirectional);

            if (_scratchEquipped.Count == 0)
            {
                if (syncAfflictions)
                {
                    ClearHudAfflictions(character);
                }
                else if (character.CharacterHealth != null &&
                         character.CharacterHealth.GetAfflictionStrengthByIdentifier(IdAfflictionAnchored, true) > 0f)
                {
                    character.CharacterHealth.ReduceAfflictionOnAllLimbs(IdAfflictionAnchored, 1000f);
                }
                return;
            }

            // Enforce double-360 Field Interference (marking dirty on any state transition without heap allocations)
            uint prevInterferenceMask = 0u;
            for (int i = 0; i < _scratch360.Count; i++)
            {
                _visitedPersonalTick.Add(_scratch360[i]);
                if (i < 32 && _scratch360[i].IsInterferenceDisabled)
                {
                    prevInterferenceMask |= (1u << i);
                }
            }

            EvaluatePersonalStacking(_scratch360, ShieldDefinitions.Settings.AllowDouble360Stacking, out var disabled360);
            if (disabled360 != null && !disabled360.NotifiedInterference)
            {
                disabled360.NotifiedInterference = true;
                disabled360.MarkDirty();
                NotifyPlayer(
                    character,
                    LocNotifyInterference360,
                    "Field Interference: Multiple 360° shield emitters detected. Lower-priority shield disabled.");
            }
            for (int i = 0; i < _scratch360.Count; i++)
            {
                if (!_scratch360[i].IsInterferenceDisabled)
                {
                    _scratch360[i].NotifiedInterference = false;
                }
                bool prevDisabled = i < 32 && ((prevInterferenceMask & (1u << i)) != 0u);
                if (prevDisabled != _scratch360[i].IsInterferenceDisabled)
                {
                    _scratch360[i].MarkDirty();
                }
            }

            // Enforce directional barrier Field Interference (e.g. Buckler + Prosthetic Bulwark) with stable MaxHp/ID ranking
            uint prevDirInterferenceMask = 0u;
            for (int i = 0; i < _scratchDirectional.Count; i++)
            {
                _visitedPersonalTick.Add(_scratchDirectional[i]);
                if (i < 32 && _scratchDirectional[i].IsInterferenceDisabled)
                {
                    prevDirInterferenceMask |= (1u << i);
                }
            }

            EvaluateDirectionalStacking(_scratchDirectional, out var disabledDir);
            if (disabledDir != null && !disabledDir.NotifiedInterference)
            {
                disabledDir.NotifiedInterference = true;
                disabledDir.MarkDirty();
                NotifyPlayer(
                    character,
                    LocNotifyInterferenceDirectional,
                    "Field Interference: Multiple directional shield barriers detected. Lower-capacity barrier disabled.");
            }
            for (int i = 0; i < _scratchDirectional.Count; i++)
            {
                if (!_scratchDirectional[i].IsInterferenceDisabled)
                {
                    _scratchDirectional[i].NotifiedInterference = false;
                }
                bool prevDisabled = i < 32 && ((prevDirInterferenceMask & (1u << i)) != 0u);
                if (prevDisabled != _scratchDirectional[i].IsInterferenceDisabled)
                {
                    _scratchDirectional[i].MarkDirty();
                }
            }

            bool isUnderwater = character.InWater;
            bool isCharAiming = ShieldControlDispatcher.IsCharacterAiming(character);
            float aimAngle = GetCharacterAimAngleDeg(character);
            float bestActivePct = 0f;
            float maxEmpTimer = 0f;
            bool anyActive = false;
            bool anyAnchored = false;

            for (int i = 0; i < _scratchEquipped.Count; i++)
            {
                var state = _scratchEquipped[i];
                _visitedPersonalTick.Add(state);
                var def = state.ShieldDef;
                // Same-tick suit transfer protection: clamp previous owner's monotonic pressureProtection before reassigning owner
                if (state.AppliedPressureBoost &&
                    state.OwnerCharacter != null &&
                    !ReferenceEquals(state.OwnerCharacter, character))
                {
                    ClampPressureProtectionToCurrentGear(state.OwnerCharacter);
                    state.AppliedPressureBoost = false;
                }
                state.OwnerCharacter = character;
                state.IsUnderwater = isUnderwater;
                EnsureInitialTickBoxState(state);

                // Inspect contained battery cells across all ItemContainer slots
                InspectContainedBatteries(state.Item, out float totalBatteryCondition, out bool hasFulgurium);
                state.HasFulguriumCell = hasFulgurium;

                int itemQuality = state.Item.Quality;
                float targetMaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, hasFulgurium, itemQuality: itemQuality);
                if (Math.Abs(state.MaxHp - targetMaxHp) > 0.5f)
                {
                    float ratio = state.MaxHp > 0.01f ? state.CurrentHp / state.MaxHp : 1f;
                    state.MaxHp = targetMaxHp;
                    state.CurrentHp = Math.Clamp(ratio * state.MaxHp, 0f, state.MaxHp);
                    state.MarkDirty();
                }

                bool hasBatteryPower = totalBatteryCondition > 0f;
                bool prevHasPower = state.HasPower;
                state.HasPower = hasBatteryPower && state.IsEnabled && !state.IsInterferenceDisabled;
                if (state.HasPower != prevHasPower)
                {
                    state.MarkDirty();
                }

                // Server-authoritative right-click hold-to-aim projection (never reads AnimController.aiming!)
                // Ramp-up shields (e.g. Prosthetic Bulwark 0.35 s windup) and optional ImmobilizeWhileProjecting shields step timers here.
                bool prevAimProjecting = state.IsAimProjecting;
                if (GetEffectiveProjectionRampUpSec(def) > 0f || def.ImmobilizeWhileProjecting)
                {
                    StepProstheticProjectionTimers(state, isCharAiming, dt);
                }
                else
                {
                    state.IsAimProjecting = def.AutoActivateOnAim && state.IsOperational && isCharAiming;
                }
                if (state.IsAimProjecting != prevAimProjecting)
                {
                    state.MarkDirty();
                    if (def.AutoActivateOnAim)
                    {
                        EmitAudioCue(
                            state,
                            state.IsAimProjecting ? "BucklerDeploy" : "BucklerRetract",
                            character.WorldPosition,
                            volumeScale: 0.78f);
                    }
                }

                // Update facing angle for directional & frontal-boosted shields
                if (def.Category == ShieldCategory.PersonalDirectional)
                {
                    if (!def.AutoActivateOnAim || state.IsAimProjecting)
                    {
                        if (Math.Abs(ShieldMath.DeltaAngleDeg(aimAngle, state.FacingAngleDeg)) >= 1.5f)
                        {
                            state.FacingAngleDeg = aimAngle;
                            if (state.IsAimProjecting)
                            {
                                state.MarkDirty();
                            }
                        }
                    }
                }
                else if (def.FrontEfficiencyMultiplier < 0.999f)
                {
                    state.FacingAngleDeg = character.AnimController != null && character.AnimController.Dir < 0f ? 180f : 0f;
                }

                // Drain idle battery ONLY when active and (for AutoActivateOnAim) actively aiming
                float idleDrainPerSec = ComputePersonalIdleDrainPerSec(state);
                if (idleDrainPerSec > 0f && totalBatteryCondition > 0f)
                {
                    bool wasPowered = state.HasPower;
                    float idleDrain = idleDrainPerSec * dt;
                    totalBatteryCondition = ConsumeContainedBatteryCondition(state.Item, idleDrain);
                    if (totalBatteryCondition <= 0f)
                    {
                        HandleBatteryDepletedPowerDown(state, wasPowered, character.WorldPosition);
                    }
                }

                // Step recharge timers & HP restoration (still recharges depleted HP while retracted!)
                // Toggling a collapsed/EMP-disrupted personal shield OFF slows lockout decay to 25% so
                // swapping OFF a broken OuterClothes shield to activate Bag Helios cannot bypass lockout.
                float rechargeRate = def.RechargeRate
                    * (hasFulgurium ? ShieldDefinitions.GlobalRules.FulguriumRechargeMultiplier : 1.0f)
                    * ShieldMath.QualityMultiplier(itemQuality);
                float costPerHp = Math.Max(0.01f, def.RechargeBatteryCostPerHp);
                float availableEnergyHp = state.HasPower ? (totalBatteryCondition / costPerHp) : 0f;

                if (state.IsEnabled)
                {
                    var step = ShieldMath.StepRechargeState(
                        state.CurrentHp,
                        state.MaxHp,
                        state.RechargeDelayTimer,
                        state.LockoutTimer,
                        state.EmpLockoutTimer,
                        rechargeRate,
                        availableEnergyHp,
                        dt);

                    state.CurrentHp = step.NewHp;
                    state.RechargeDelayTimer = step.NewDelayTimer;
                    state.LockoutTimer = step.NewLockoutTimer;
                    state.EmpLockoutTimer = step.NewEmpLockoutTimer;

                    if (step.HpRestored > 0f)
                    {
                        bool wasPowered = state.HasPower;
                        float rechargeDrain = step.HpRestored * costPerHp;
                        totalBatteryCondition = ConsumeContainedBatteryCondition(state.Item, rechargeDrain);
                        if (totalBatteryCondition <= 0f)
                        {
                            HandleBatteryDepletedPowerDown(state, wasPowered, character.WorldPosition);
                        }
                        state.MarkDirty();
                    }

                    if (step.JustRechargedFull && state.HasPower)
                    {
                        EmitAudioCue(state, "RechargeFull", character.WorldPosition, volumeScale: 0.75f);
                    }
                }
                else
                {
                    float lockoutDt = ComputePersonalLockoutTickDt(isEnabled: false, dt);
                    if (state.RechargeDelayTimer > 0f)
                    {
                        state.RechargeDelayTimer = Math.Max(0f, state.RechargeDelayTimer - dt);
                    }
                    if (state.LockoutTimer > 0f)
                    {
                        state.LockoutTimer = Math.Max(0f, state.LockoutTimer - lockoutDt);
                        if (state.LockoutTimer <= 0f) { state.MarkDirty(); }
                    }
                    if (state.EmpLockoutTimer > 0f)
                    {
                        state.EmpLockoutTimer = Math.Max(0f, state.EmpLockoutTimer - lockoutDt);
                        if (state.EmpLockoutTimer <= 0f) { state.MarkDirty(); }
                    }
                }

                // Bug #1 fix: Do NOT decay CurrentHp to 0 when !HasPower (no battery inserted).
                // IsOperational is already false whenever !HasPower, so inserting a battery later will not trigger a false 0->100% recharge bar.

                // Shield-boosted pressure seal (Vanguard 4000m, Combat EVA 6000m, Abyssal Aegis 7000m) with instant clamp on loss
                SyncPressureProtectionForState(character, state);

                // Update LightComponent visual feedback (retracted AutoActivateOnAim shields keep LightComponent OFF)
                UpdateShieldLight(state, state.IsOperational && (!def.AutoActivateOnAim || state.IsAimProjecting));

                // Mirror Aegis-IV physical riotshield condition to Shield HP so vanilla Holdable body never breaks prematurely
                if (def.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
                {
                    float targetCond = Math.Max(1f, state.NormalizedCharge * state.Item.MaxCondition);
                    if (Math.Abs(state.Item.Condition - targetCond) > 1.0f)
                    {
                        using (InternalConditionMutationScope.Enter())
                        {
                            state.Item.Condition = targetCond;
                        }
                    }
                }

                bool isProjecting = state.IsOperational && (!def.AutoActivateOnAim || state.IsAimProjecting);
                if (isProjecting)
                {
                    anyActive = true;
                    bestActivePct = Math.Max(bestActivePct, state.NormalizedCharge * 100f);
                }
                if (ShouldImmobilizeForState(state, isCharAiming))
                {
                    anyAnchored = true;
                }
                if (state.EmpLockoutTimer > maxEmpTimer)
                {
                    maxEmpTimer = state.EmpLockoutTimer;
                }

                EmitStateChangedIfNeeded(state, now);
            }

            var health = character.CharacterHealth;
            bool currentlyHasAnchored = health != null &&
                                        health.GetAfflictionStrengthByIdentifier(IdAfflictionAnchored, true) > 0.1f;
            if (syncAfflictions)
            {
                SyncHudAfflictions(character, anyActive ? bestActivePct : 0f, maxEmpTimer, anyAnchored);
            }
            else if (health != null && anyAnchored != currentlyHasAnchored)
            {
                SyncSingleAffliction(health, character.AnimController?.MainLimb, IdAfflictionAnchored, anyAnchored ? 100f : 0f);
            }
        }

        private void UpdateSanctuaryDome(ShieldRuntimeState state, float dt, double now)
        {
            var item = state.Item;
            var def = state.ShieldDef;
            if (item.ParentInventory?.Owner is Character carrier && !carrier.Removed)
            {
                AssignDomeOwnerTeam(state, carrier, isCarrierOrPickup: true);
                state.OwnerCharacter = carrier;
            }
            else
            {
                state.OwnerCharacter = null;
            }
            EnsureInitialTickBoxState(state);

            // Clamp adjustable dome radius into definition bounds
            ShieldDefinitions.ResolveDomeRadiusBounds(def, out float minR, out float maxR, out _);
            float domeRadius = Math.Clamp(state.DomeRadiusPx, minR, maxR);
            if (Math.Abs(domeRadius - state.DomeRadiusPx) > 0.01f)
            {
                state.DomeRadiusPx = domeRadius;
            }

            // Only deploy/activate when explicitly enabled, placed in world, intact (Condition > 0), and not interference-disabled
            bool isDeployed = item.ParentInventory == null;
            bool isIntact = item.Condition > 0.1f;
            var powered = SubmarineShieldManager.GetPrimaryPowered(item);
            if (!isDeployed || !state.IsEnabled || !isIntact || state.IsInterferenceDisabled)
            {
                bool changed = state.HasPower || state.LivePowerDemandKw > 0.01f;
                state.HasPower = false;
                state.LivePowerDemandKw = 0f;
                state.LastVoltage = 0f;
                state.GridBrownoutTimer = 0f;

                // Decay lockout & delay timers while carried/disabled so lockouts never freeze permanently
                if (state.RechargeDelayTimer > 0f) { state.RechargeDelayTimer = Math.Max(0f, state.RechargeDelayTimer - dt); }
                if (state.LockoutTimer > 0f)
                {
                    state.LockoutTimer = Math.Max(0f, state.LockoutTimer - dt);
                    if (state.LockoutTimer <= 0f) { changed = true; }
                }
                if (state.EmpLockoutTimer > 0f)
                {
                    state.EmpLockoutTimer = Math.Max(0f, state.EmpLockoutTimer - dt);
                    if (state.EmpLockoutTimer <= 0f) { changed = true; }
                }

                if (powered != null)
                {
                    powered.IsActive = false;
                    powered.PowerConsumption = 0f;
                }
                UpdateShieldLight(state, false);
                SyncDomeTrigger(item, state, active: false);
                if (isDeployed && now - state.LastSignalEmitTime >= 0.25)
                {
                    state.LastSignalEmitTime = now;
                    item.SendSignal(ShieldManagerHelpers.FormatPctIntString(state.NormalizedCharge * 100f), "shield_hp_out");
                    item.SendSignal("0", "state_out");
                }
                if (changed)
                {
                    state.MarkDirty();
                }
                EmitStateChangedIfNeeded(state, now);
                return;
            }

            // Inspect true grid connection via powered.powerIn.Grid and use a fixed 0.3f minimum voltage
            // (Powered.MinVoltage getter returns 0 when PowerConsumption <= 0, which previously caused 30 Hz oscillation).
            const float domeMinVoltage = 0.3f;
            bool hasGridWire = powered?.powerIn?.Grid != null;
            float gridVoltage = hasGridWire ? powered!.powerIn!.Grid!.Voltage : 0f;
            float radiusScale = ShieldMath.ComputeDomeRadiusPowerScale(state.DomeRadiusPx);

            bool needsRecharge = state.CurrentHp < state.MaxHp - 0.5f &&
                                 state.RechargeDelayTimer <= 0f &&
                                 state.LockoutTimer <= 0f &&
                                 state.EmpLockoutTimer <= 0f;

            // Always assert load on a wired grid while enabled and not locked out so isolated batteries/capacitors energize cleanly
            bool assertingGridLoad = hasGridWire && state.EmpLockoutTimer <= 0f && state.LockoutTimer <= 0f;
            float targetWiredKw = 0f;
            if (assertingGridLoad)
            {
                float baseKw = needsRecharge ? def.MaxRechargePowerKw : def.IdlePowerConsumptionKw;
                targetWiredKw = Math.Max(0f, baseKw) * radiusScale;
                if (powered != null)
                {
                    powered.IsActive = true;
                    powered.PowerConsumption = targetWiredKw;
                }
            }
            else if (powered != null)
            {
                powered.IsActive = false;
                powered.PowerConsumption = 0f;
            }

            bool gridPowered = hasGridWire && gridVoltage >= domeMinVoltage;
            if (gridPowered || (hasGridWire && !assertingGridLoad))
            {
                // Keep brownout timer reset during lockouts (powered.IsActive == false) so post-lockout grid startup gets the full 0.20s grace window
                state.GridBrownoutTimer = 0f;
            }
            else if (hasGridWire)
            {
                state.GridBrownoutTimer += dt;
            }
            else
            {
                state.GridBrownoutTimer = 1f;
            }

            // Allow a brief 0.20 s grid startup window before falling back to internal batteries
            bool useBatteryFallback = !gridPowered && (!hasGridWire || state.GridBrownoutTimer >= 0.20f);

            // Inspect contained batteries: grant Fulgurium bonus ONLY from the actively draining battery slot,
            // and NEVER while running on submarine/outpost grid power (closes passive Slot 1 & wired Fulgurium exploits).
            InspectContainedBatteries(item, out float totalBatteryCondition, out bool hasFulgurium, isGridPowered: gridPowered);

            state.HasFulguriumCell = hasFulgurium;
            int itemQuality = item.Quality;
            float targetMaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, hasFulgurium, itemQuality: itemQuality);
            if (Math.Abs(state.MaxHp - targetMaxHp) > 0.5f)
            {
                float ratio = state.MaxHp > 0.01f ? state.CurrentHp / state.MaxHp : 1f;
                state.MaxHp = targetMaxHp;
                state.CurrentHp = Math.Clamp(ratio * state.MaxHp, 0f, state.MaxHp);
                state.MarkDirty();
            }

            bool hasBatteryPower = useBatteryFallback && totalBatteryCondition > 0f;
            bool prevHasPower = state.HasPower;
            state.HasPower = gridPowered || hasBatteryPower;
            if (state.HasPower != prevHasPower)
            {
                state.MarkDirty();
            }
            state.IsUnderwater = item.InWater;
            state.LastVoltage = gridVoltage;

            float liveKw = hasGridWire ? targetWiredKw : 0f;
            if (Math.Abs(liveKw - state.LivePowerDemandKw) >= 1.0f)
            {
                state.MarkDirty();
            }
            state.LivePowerDemandKw = liveKw;

            // When unwired (or grid brownout) & enabled, drain contained mobilebattery cells across ALL ItemContainer slots
            if (!gridPowered && hasBatteryPower && state.EmpLockoutTimer <= 0f && state.LockoutTimer <= 0f && state.CurrentHp > 0.001f)
            {
                float drainMult = (state.IsUnderwater && !def.UnderwaterSealed) ? ShieldDefinitions.GlobalRules.UnderwaterDrainMultiplier : 1.0f;
                float idleDrain = def.IdleBatteryDrainPerSec * radiusScale * drainMult * dt;
                if (idleDrain > 0f)
                {
                    bool wasPowered = state.HasPower;
                    totalBatteryCondition = ConsumeContainedBatteryCondition(item, idleDrain);
                    if (totalBatteryCondition <= 0f)
                    {
                        HandleBatteryDepletedPowerDown(state, wasPowered, item.WorldPosition);
                    }
                }
            }

            float rechargeRate = def.RechargeRate
                * (hasFulgurium ? ShieldDefinitions.GlobalRules.FulguriumRechargeMultiplier : 1.0f)
                * ShieldMath.QualityMultiplier(itemQuality);
            float costPerHp = Math.Max(0.01f, def.RechargeBatteryCostPerHp);
            float availableEnergyHp = gridPowered
                ? rechargeRate * dt
                : (state.HasPower ? totalBatteryCondition / costPerHp : 0f);

            var step = ShieldMath.StepRechargeState(
                state.CurrentHp,
                state.MaxHp,
                state.RechargeDelayTimer,
                state.LockoutTimer,
                state.EmpLockoutTimer,
                rechargeRate,
                availableEnergyHp,
                dt);

            state.CurrentHp = step.NewHp;
            state.RechargeDelayTimer = step.NewDelayTimer;
            state.LockoutTimer = step.NewLockoutTimer;
            state.EmpLockoutTimer = step.NewEmpLockoutTimer;

            if (step.HpRestored > 0f)
            {
                if (!gridPowered)
                {
                    bool wasPowered = state.HasPower;
                    float rechargeDrain = step.HpRestored * costPerHp;
                    totalBatteryCondition = ConsumeContainedBatteryCondition(item, rechargeDrain);
                    if (totalBatteryCondition <= 0f)
                    {
                        HandleBatteryDepletedPowerDown(state, wasPowered, item.WorldPosition);
                    }
                }
                state.MarkDirty();
            }

            if (step.JustRechargedFull && state.HasPower)
            {
                EmitAudioCue(state, "RechargeFull", item.WorldPosition, volumeScale: 0.80f);
            }

            bool operational = state.IsOperational;

            // P2 Medic Synergy: operational Sanctuary Domes gently stabilize bleeding on living friendly crew inside
            if (operational)
            {
                ApplyDomeFriendlyBleedStabilization(state, dt);
            }

            // Apply configured light active condition wear when running on wired submarine/outpost grid power
            if (gridPowered && operational && item.Condition > 0f)
            {
                float wiredWearPerSec = Math.Max(def.ActiveWearPerSec, def.ConditionWearPerSecActive);
                if (float.IsFinite(wiredWearPerSec) && wiredWearPerSec > 0f)
                {
                    float wearDelta = wiredWearPerSec * radiusScale * dt;
                    if (wearDelta > 0f)
                    {
                        using (InternalConditionMutationScope.Enter())
                        {
                            item.Condition = Math.Max(0f, item.Condition - wearDelta);
                        }
                    }
                }
            }

            UpdateShieldLight(state, operational);
            SyncDomeTrigger(item, state, operational);

            // Emit Sanctuary Dome ConnectionPanel telemetry outputs (shield_hp_out, state_out) on a dedicated 4 Hz timer
            if (now - state.LastSignalEmitTime >= 0.25)
            {
                state.LastSignalEmitTime = now;
                item.SendSignal(ShieldManagerHelpers.FormatPctIntString(state.NormalizedCharge * 100f), "shield_hp_out");
                item.SendSignal(operational ? "1" : "0", "state_out");
            }

            EmitStateChangedIfNeeded(state, now);
        }

        private static float GetEffectiveDomeRadius(ShieldRuntimeState dome)
        {
            if (dome == null) { return ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx; }
            if (dome.DomeRadiusPx > 1f) { return dome.DomeRadiusPx; }
            if (dome.ShieldDef != null && dome.ShieldDef.RadiusPx > 1f) { return dome.ShieldDef.RadiusPx; }
            return ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx;
        }

        private static void SyncDomeTrigger(Item item, ShieldRuntimeState state, bool active)
        {
            var trig = item?.GetComponent<TriggerComponent>();
            if (trig == null) { return; }

            float desiredRawRadius = GetEffectiveDomeRadius(state) / Math.Max(0.05f, item!.Scale);
            if (Math.Abs(trig.Radius - desiredRawRadius) > 0.5f)
            {
                trig.Radius = desiredRawRadius;
                if (trig.PhysicsBody != null)
                {
                    trig.PhysicsBody.Submarine = item.Submarine;
                    trig.SetPhysicsBodyPosition();
                }
            }

            if (trig.IsActive != active)
            {
                trig.IsActive = active;
            }
        }

        private static void ApplyDomeFriendlyBleedStabilization(ShieldRuntimeState dome, float dt)
        {
            if (dome?.Item == null || dome.Item.Removed || !dome.IsOperational || dt <= 0f) { return; }
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            float radius = GetEffectiveDomeRadius(dome);
            float radiusSq = radius * radius;
            Vector2 domePos = dome.Item.WorldPosition;
            Submarine? domeSub = dome.Item.Submarine;
            CharacterTeamType domeTeam = ResolveDomeOwnerTeam(dome);
            float reduceAmt = DomeFriendlyBleedStabilizePerSec * dt;

            for (int i = 0; i < chars.Count; i++)
            {
                var c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.IsHuman || c.CharacterHealth == null) { continue; }
                if (!ReferenceEquals(c.Submarine, domeSub)) { continue; }
                if (!ShieldManagerHelpers.IsCharacterFriendlyToTeam(c, domeTeam)) { continue; }
                if (Vector2.DistanceSquared(c.WorldPosition, domePos) > radiusSq) { continue; }

                if (c.CharacterHealth.GetAfflictionStrengthByIdentifier(IdBleeding, true) > 0.01f)
                {
                    c.CharacterHealth.ReduceAfflictionOnAllLimbs(IdBleeding, reduceAmt);
                }
            }
        }

        internal static void ResolveDomeRepulsionTuning(
            ShieldDefinition? def,
            out float pushScale,
            out float slowFactor)
        {
            float rawPush = def != null && float.IsFinite(def.CreaturePushForce) ? def.CreaturePushForce : 18.0f;
            pushScale = rawPush > 0f ? Math.Clamp(rawPush / 18.0f, 0.1f, 3.0f) : 0f;
            slowFactor = def != null && float.IsFinite(def.CreatureSlowFactor)
                ? Math.Clamp(def.CreatureSlowFactor, 0.05f, 1.0f)
                : 1.0f;
        }

        internal static Vector2 ComputeDomeInwardSlowDeltaV(
            Vector2 relVelSim,
            Vector2 outwardUnit,
            float slowFactor,
            float stepDt)
        {
            if (!float.IsFinite(slowFactor) || slowFactor >= 0.999f || !float.IsFinite(stepDt) || stepDt <= 0f)
            {
                return Vector2.Zero;
            }
            float inwardSpeed = -Vector2.Dot(relVelSim, outwardUnit);
            if (!float.IsFinite(inwardSpeed) || inwardSpeed <= 0.05f)
            {
                return Vector2.Zero;
            }
            float clampedSlow = Math.Clamp(slowFactor, 0.05f, 1.0f);
            float dampFraction = Math.Clamp((1f - clampedSlow) * stepDt * 8f, 0f, 1f - clampedSlow);
            return outwardUnit * (inwardSpeed * dampFraction);
        }

        private void TickSanctuaryDomeRimRepulsion(float stepDt, double now)
        {
            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0) { return; }

            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || dome.Item.Removed || dome.Item.ParentInventory != null || !dome.IsOperational)
                {
                    continue;
                }
                ApplyDomeHostileRepulsion(dome, stepDt, now);
            }
        }

        private void ApplyDomeHostileRepulsion(ShieldRuntimeState dome, float stepDt, double now)
        {
            float radius = GetEffectiveDomeRadius(dome);
            Vector2 domePos = dome.Item.WorldPosition;
            CharacterTeamType domeTeam = ResolveDomeOwnerTeam(dome);
            Submarine? domeSub = dome.Item.Submarine;
            Vector2 refVelSim = domeSub != null ? domeSub.Velocity : Vector2.Zero;
            float innerThreshold = 0.55f * radius;
            ResolveDomeRepulsionTuning(dome.ShieldDef, out float pushScale, out float slowFactor);
            float pushCapScale = Math.Clamp(pushScale, 0.5f, 2.0f);

            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            for (int i = 0; i < chars.Count; i++)
            {
                if (!dome.IsOperational) { break; }

                var c = chars[i];
                if (!ShieldManagerHelpers.IsCharacterHostileToTeam(c, domeTeam)) { continue; }
                // Indoor domes never push exterior fish through hull walls; EVA domes never push indoor crew
                if (!ReferenceEquals(c!.Submarine, domeSub)) { continue; }

                var collider = c.AnimController?.Collider;
                var mainBody = c.AnimController?.MainLimb?.body;
                var refBody = (collider != null && !collider.Removed) ? collider : mainBody;
                if (refBody == null || refBody.Removed) { continue; }

                float charRadiusPx = Math.Clamp(
                    ConvertUnits.ToDisplayUnits(Math.Max(refBody.Radius, Math.Max(refBody.Width, refBody.Height) * 0.5f)),
                    16f,
                    160f);

                Vector2 delta = c.WorldPosition - domePos;
                float distSq = delta.LengthSquared();
                float outerMax = radius + charRadiusPx + 16f;
                if (distSq > outerMax * outerMax) { continue; }

                float dist = distSq > 1e-4f ? MathF.Sqrt(distSq) : 0f;
                Vector2 outward = dist >= 1f
                    ? delta / dist
                    : (c.AnimController != null && c.AnimController.Dir < 0f ? Vector2.UnitX : -Vector2.UnitX);

                float mass = Math.Max(10f, c.Mass);
                Vector2 relVelSim = refBody.LinearVelocity - refVelSim;
                float contactAngleDeg = ShieldMath.VectorToAngleDeg(outward);
                Vector2 rimHitPos = domePos + outward * radius;

                float rimIntensity = mass < 80f
                    ? Math.Clamp(0.34f + (mass / 80f) * 0.09f, 0.34f, 0.43f)
                    : Math.Clamp(0.55f + Math.Min(1f, (mass - 80f) / 320f) * 0.30f, 0.55f, 0.85f);

                Vector2 slowDeltaV = ComputeDomeInwardSlowDeltaV(relVelSim, outward, slowFactor, stepDt);

                if (dist >= innerThreshold)
                {
                    // Outer rim band: strict anti-cheese contact drain + CreaturePushForce/CreatureSlowFactor repulsion
                    Vector2 bounceDeltaV;
                    float inwardRelSpeedSim;
                    if (pushScale > 0f)
                    {
                        bounceDeltaV = ShieldMath.ComputeRimBounceDeltaV(
                            relVelSim,
                            outward,
                            mass,
                            boostMult: pushScale,
                            maxOutwardSpeedCap: 6.5f * pushCapScale,
                            out inwardRelSpeedSim);
                    }
                    else
                    {
                        bounceDeltaV = Vector2.Zero;
                        inwardRelSpeedSim = Math.Max(0f, -Vector2.Dot(relVelSim, outward));
                    }

                    if (_domeRimTracker.TryConsumeContactCooldown(dome.Item.ID, c.ID, now))
                    {
                        float contactDrain = ShieldMath.ComputeRimContactDrain(mass, inwardRelSpeedSim);
                        bool allowVfx = _domeRimTracker.CanEmitVfx(dome.Item.ID, now);

                        var res = ApplyDamageToShieldState(
                            dome,
                            contactDrain,
                            isEmp: false,
                            isEnergy: false,
                            rimHitPos,
                            contactAngleDeg,
                            frontBoostMult: 1.0f,
                            emitHitVfx: allowVfx,
                            hitVfxIntensityOverride: rimIntensity);

                        if (allowVfx && (res.Absorbed > 0f || res.Broke))
                        {
                            _domeRimTracker.MarkVfxEmitted(dome.Item.ID, now);
                        }

                        // Strict anti-cheese: if contact collapsed the dome, skip bounce so enemy smashes straight in
                        if (!dome.IsOperational) { break; }

                        Vector2 totalBounce = bounceDeltaV.LengthSquared() > 1e-4f ? bounceDeltaV : slowDeltaV;
                        if (totalBounce.LengthSquared() > 1e-4f)
                        {
                            SubmarineShieldManager.ApplyUniformRagdollImpulse(c, totalBounce, refVelSim, maxSpeedPad: 5f);
                        }
                    }
                    else
                    {
                        // Continuous anti-creep drag + inward slow damping between 0.40s drain ticks while operational
                        float antiCreepScale = RimRepulsionTracker.ComputeAntiCreepScale(stepDt);
                        Vector2 dragDeltaV = (bounceDeltaV * antiCreepScale) + slowDeltaV;
                        if (dragDeltaV.LengthSquared() > 1e-4f)
                        {
                            SubmarineShieldManager.ApplyUniformRagdollImpulse(c, dragDeltaV, refVelSim, maxSpeedPad: 3f);
                        }
                    }
                }
                else
                {
                    // Deep inside (e.g., boarder caught inside on deploy): gentle 0.4x escort + 0.6x drain
                    float inwardRelSpeedSim = Math.Max(0f, -Vector2.Dot(relVelSim, outward));
                    if (_domeRimTracker.TryConsumeContactCooldown(dome.Item.ID, c.ID, now))
                    {
                        float contactDrain = ShieldMath.ComputeRimContactDrain(mass, inwardRelSpeedSim) * 0.6f;
                        bool allowVfx = _domeRimTracker.CanEmitVfx(dome.Item.ID, now);

                        var res = ApplyDamageToShieldState(
                            dome,
                            contactDrain,
                            isEmp: false,
                            isEnergy: false,
                            rimHitPos,
                            contactAngleDeg,
                            frontBoostMult: 1.0f,
                            emitHitVfx: allowVfx,
                            hitVfxIntensityOverride: rimIntensity);

                        if (allowVfx && (res.Absorbed > 0f || res.Broke))
                        {
                            _domeRimTracker.MarkVfxEmitted(dome.Item.ID, now);
                        }

                        if (!dome.IsOperational) { break; }
                    }

                    Vector2 escortDeltaV = pushScale > 0f
                        ? ShieldMath.ComputeRimBounceDeltaV(
                            relVelSim,
                            outward,
                            mass,
                            boostMult: 0.4f * pushScale,
                            maxOutwardSpeedCap: 3.5f * pushCapScale,
                            out _)
                        : Vector2.Zero;
                    Vector2 totalEscort = escortDeltaV + slowDeltaV;
                    if (totalEscort.LengthSquared() > 1e-4f)
                    {
                        SubmarineShieldManager.ApplyUniformRagdollImpulse(c, totalEscort, refVelSim, maxSpeedPad: 2f);
                    }
                }
            }
        }

        // ---- Combat Interception Pipeline ----

        internal static bool IsDisallowedFriendlyFireForPair(Character target, Character? attacker)
            => IsDisallowedFriendlyFire(target, attacker, null);

        private static bool IsDisallowedFriendlyFire(Character target, Character? attacker, IEnumerable<Affliction>? afflictions)
        {
            if (attacker == null || ReferenceEquals(attacker, target)) { return false; }
            if (!attacker.IsOnPlayerTeam || attacker.TeamID != target.TeamID) { return false; }
            if (GameMain.NetworkMember == null || GameMain.NetworkMember.ServerSettings.AllowFriendlyFire) { return false; }
            if (afflictions != null)
            {
                foreach (var aff in afflictions)
                {
                    if (aff?.Prefab != null && aff.Prefab.IsBuff) { return false; }
                }
            }
            return true;
        }

#if CLIENT
        /// <summary>
        /// Read-only client damage prediction check for multiplayer clients: suppresses false client-side
        /// blood decals, hit sounds, knockback, and predicted stun when a synced operational shield covers the hit.
        /// </summary>
        public bool PredictClientAttackBlocked(
            Character target,
            Character? attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection)
        {
            if (target == null || target.Removed || target.IsDead || attack == null) { return false; }
            if (IsDisallowedFriendlyFire(target, attacker, attack.Afflictions?.Keys)) { return false; }

            if (!AnalyzeAfflictions(attack.Afflictions?.Keys, attack.DamageMultiplier, attack.Stun, out float dmg, out _, out _, out bool hasAny, null) || !hasAny)
            {
                return false;
            }
            if (dmg <= 0.001f) { return false; }

            Vector2 origin = attacker != null ? attacker.WorldPosition : (worldPosition - impulseDirection * 120f);
            return PredictClientShieldCoverage(target, attacker, origin, worldPosition, impulseDirection, dmg);
        }

        public bool PredictClientLimbBlocked(
            Character target,
            Vector2 worldPosition,
            IEnumerable<Affliction> afflictions,
            float stun,
            Character? attacker,
            float damageMultiplier)
        {
            if (target == null || target.Removed || target.IsDead || afflictions == null || damageMultiplier <= 0f) { return false; }
            if (IsDisallowedFriendlyFire(target, attacker, afflictions)) { return false; }

            if (!AnalyzeAfflictions(afflictions, damageMultiplier, stun, out float dmg, out _, out _, out bool hasAny, null) || !hasAny)
            {
                return false;
            }
            if (dmg <= 0.001f) { return false; }

            Vector2 origin = attacker != null ? attacker.WorldPosition : worldPosition;
            return PredictClientShieldCoverage(target, attacker, origin, worldPosition, worldPosition - origin, dmg);
        }

        private static bool PredictClientShieldCoverage(
            Character target,
            Character? attacker,
            Vector2 attackOrigin,
            Vector2 limbHitPos,
            Vector2 impulseDir,
            float estimatedDamage)
        {
            // Check synced Sanctuary Domes (same submarine only; non-stacking: single strongest covering dome)
            var domes = ShieldStateStore.ActiveDomes;
            ShieldRuntimeState? strongestDome = null;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }
                if (!ReferenceEquals(dome.Item.Submarine, target.Submarine)) { continue; }
                if (!ShouldDomeProtectTarget(dome, target)) { continue; }
                float r = GetEffectiveDomeRadius(dome);
                Vector2 c = dome.Item.WorldPosition;
                if (ShieldMath.IsPointInsideCircle(target.WorldPosition, c, r) &&
                    !ShieldMath.IsPointInsideCircle(attackOrigin, c, r))
                {
                    if (IsStrongerShieldCandidate(dome, strongestDome))
                    {
                        strongestDome = dome;
                    }
                }
            }
            if (strongestDome != null && strongestDome.CurrentHp >= estimatedDamage)
            {
                return true;
            }

            // Check synced allied Heavy Bulwark arcs sheltering this character
            var personal = ShieldStateStore.ActivePersonalShields;
            if (personal.Count > 0)
            {
                float blockingBulwarkHp = 0f;
                Vector2 effectiveOrigin = (attackOrigin - target.WorldPosition).LengthSquared() >= 1f
                    ? attackOrigin
                    : (target.WorldPosition - impulseDir * 120f);
                for (int i = 0; i < personal.Count; i++)
                {
                    var st = personal[i];
                    if (!TryResolveActiveProstheticBulwark(
                            st,
                            attacker,
                            out Character? bearer,
                            out _,
                            out Vector2 arcCenter,
                            out Vector2 aimDir,
                            out float facingDeg,
                            out float radiusPx,
                            out float arcWidthDeg) ||
                        bearer == null ||
                        ReferenceEquals(bearer, target) ||
                        !ReferenceEquals(bearer.Submarine, target.Submarine) ||
                        !IsFriendlyToBearer(bearer, target))
                    {
                        continue;
                    }

                    if (ShieldMath.TryTestBulwarkArcBlock(
                            arcCenter,
                            radiusPx,
                            aimDir,
                            facingDeg,
                            arcWidthDeg,
                            bearer.WorldPosition,
                            isBearerTarget: false,
                            effectiveOrigin,
                            target.WorldPosition,
                            limbHitPos,
                            out _,
                            out _))
                    {
                        blockingBulwarkHp += st.CurrentHp;
                        if (blockingBulwarkHp >= estimatedDamage)
                        {
                            return true;
                        }
                    }
                }
            }

            // Check synced Directional Shield (read-only TryGet; directional mutual exclusion: single strongest active directional shield)
            var inv = target.Inventory;
            if (inv != null)
            {
                ShieldRuntimeState? strongestDir = null;
                ShieldRuntimeState? seen0 = null, seen1 = null, seen2 = null;
                for (int i = 0; i < DirectionalSlots.Length; i++)
                {
                    InvSlotType slot = DirectionalSlots[i];
                    var item = inv.GetItemInLimbSlot(slot);
                    if (!TryGetOperationalPersonalReadOnly(item, ShieldCategory.PersonalDirectional, out var dirShield) ||
                        !IsValidActiveEquipSlot(dirShield.ShieldDef, slot) ||
                        !CanAbsorbPersonalHit(dirShield))
                    {
                        continue;
                    }
                    if (ReferenceEquals(dirShield, seen0) || ReferenceEquals(dirShield, seen1) || ReferenceEquals(dirShield, seen2))
                    {
                        continue;
                    }
                    if (seen0 == null) { seen0 = dirShield; }
                    else if (seen1 == null) { seen1 = dirShield; }
                    else if (seen2 == null) { seen2 = dirShield; }

                    if (IsDirectionalShieldBlockingHit(dirShield, target, slot, attackOrigin, limbHitPos, impulseDir, dirShield.FacingAngleDeg, out _, out _))
                    {
                        if (IsStrongerDirectionalCandidate(dirShield, strongestDir))
                        {
                            strongestDir = dirShield;
                        }
                    }
                }

                if (strongestDir != null && strongestDir.CurrentHp >= estimatedDamage)
                {
                    return true;
                }
            }

            // Check synced 360 Shield (read-only TryGet)
            var fullShield = GetActive360ShieldReadOnly(target);
            if (fullShield != null && fullShield.IsOperational && fullShield.CurrentHp >= estimatedDamage)
            {
                return true;
            }

            return false;
        }
#endif

        private static bool IsDirectionalShieldBlockingHit(
            ShieldRuntimeState dirShield,
            Character bearer,
            InvSlotType equippedSlot,
            Vector2 attackOrigin,
            Vector2 limbHitPos,
            Vector2 fallbackImpulseDir,
            float aimAngleDeg,
            out Vector2 shieldHitPos,
            out float impactAngleDeg)
        {
            shieldHitPos = limbHitPos;
            Vector2 toThreat = attackOrigin - bearer.WorldPosition;
            if (toThreat.LengthSquared() < 1f) { toThreat = -fallbackImpulseDir; }
            impactAngleDeg = ShieldMath.VectorToAngleDeg(toThreat);

            // Aegis-IV projects a straight planar barrier anchored to the handheld shield item;
            // Aegis-Link Cybernetic Arm projects a body-anchored 170° / 145 px Heavy Bulwark arc.
            if (dirShield.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                if (!ShieldMath.TryGetPersonalStraightBarrier(
                        dirShield.Item,
                        bearer,
                        aimAngleDeg,
                        out Vector2 faceCenter,
                        out Vector2 forward,
                        out Vector2 edgeAxis,
                        out _,
                        out float barrierHalfH))
                {
                    return false;
                }

                Vector2 effectiveOrigin = (attackOrigin - bearer.WorldPosition).LengthSquared() >= 1f
                    ? attackOrigin
                    : (bearer.WorldPosition - fallbackImpulseDir * 120f);

                if (ShieldMath.TryTestStraightBarrierBlock(
                        effectiveOrigin,
                        bearer.WorldPosition,
                        limbHitPos,
                        faceCenter,
                        forward,
                        edgeAxis,
                        barrierHalfH,
                        out Vector2 barrierHit))
                {
                    shieldHitPos = barrierHit;
                    impactAngleDeg = ShieldMath.VectorToAngleDeg(forward);
                    return true;
                }

                return false;
            }

            if (dirShield.ShieldDef.ProtectAlliesInArc)
            {
                Vector2 effectiveOrigin = (attackOrigin - bearer.WorldPosition).LengthSquared() >= 1f
                    ? attackOrigin
                    : (bearer.WorldPosition - fallbackImpulseDir * 120f);
                Vector2 aimDir = ShieldMath.AngleDegToVector(aimAngleDeg);
                Vector2 arcCenter = ShieldMath.ComputeProstheticArcCenter(bearer.WorldPosition, aimDir);
                float radiusPx = GetEffectiveProstheticRadius(dirShield.ShieldDef);

                if (ShieldMath.TryTestBulwarkArcBlock(
                        arcCenter,
                        radiusPx,
                        aimDir,
                        aimAngleDeg,
                        dirShield.ShieldDef.ArcWidthDegrees,
                        bearer.WorldPosition,
                        isBearerTarget: true,
                        effectiveOrigin,
                        bearer.WorldPosition,
                        limbHitPos,
                        out Vector2 arcHit,
                        out float hitAng))
                {
                    shieldHitPos = arcHit;
                    impactAngleDeg = hitAng;
                    return true;
                }

                return false;
            }

            bool blocked = toThreat.LengthSquared() > 1f &&
                           ShieldMath.IsAngleInArc(impactAngleDeg, aimAngleDeg, dirShield.ShieldDef.ArcWidthDegrees);
            if (blocked && IsProstheticShieldDef(dirShield.ShieldDef))
            {
                Vector2 aimDir = ShieldMath.AngleDegToVector(aimAngleDeg);
                float radiusPx = GetEffectiveProstheticRadius(dirShield.ShieldDef);
                shieldHitPos = ShieldMath.ProjectPointOntoProstheticArc(
                    bearer.WorldPosition,
                    aimDir,
                    toThreat,
                    dirShield.ShieldDef.ArcWidthDegrees,
                    radiusPx);
            }
            return blocked;
        }

        /// <summary>
        /// Intercepts an incoming <see cref="Attack"/> against a <see cref="Character"/>.
        /// Enforces layered absorption order: Sanctuary Dome -&gt; Personal Directional -&gt; Personal 360.
        /// Preserves bypassed survival afflictions (<c>huskinfection</c>, <c>poison</c>, <c>paralysis</c>, etc.)
        /// even when physical damage is absorbed.
        /// Returns true if the attack was 100% absorbed (<paramref name="overflowRatio"/> == 0).
        /// </summary>
        public bool TryInterceptCharacterAttack(
            Character target,
            Character? attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection,
            Limb? targetLimb,
            out float overflowRatio)
        {
            return TryInterceptCharacterAttack(
                target,
                attacker,
                worldPosition,
                attack,
                impulseDirection,
                targetLimb,
                out overflowRatio,
                out _);
        }

        public bool TryInterceptCharacterAttack(
            Character target,
            Character? attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection,
            Limb? targetLimb,
            out float overflowRatio,
            out float postRemoteRatio)
        {
            overflowRatio = 1f;
            postRemoteRatio = 1f;
            if (target == null || target.Removed || target.IsDead || attack == null) { return false; }
            if (IsDisallowedFriendlyFire(target, attacker, attack.Afflictions?.Keys)) { return false; }

            // 1. Check active ExplosionContextScope: if target is inside a submarine whose sub shield absorbed the blast, block cleanly!
            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null && target.Submarine != null && target.CurrentHull != null)
            {
                if (expScope.IsSubmarineFullyShielded(target.Submarine))
                {
                    overflowRatio = 0f;
                    postRemoteRatio = 0f;
                    return true;
                }
                float subOverflow = expScope.GetSubmarineOverflowRatio(target.Submarine);
                if (subOverflow < 0.999f)
                {
                    overflowRatio *= subOverflow;
                }
            }

            postRemoteRatio = overflowRatio;

            // 2. Analyze attack afflictions + legacy Attack.Stun; collect any bypassed survival afflictions (re-entrancy safe)
            bool useBypassedScratch = !_bypassedScratchInUse;
            List<Affliction> bypassedList;
            if (useBypassedScratch)
            {
                _bypassedScratchInUse = true;
                bypassedList = _scratchBypassed;
                bypassedList.Clear();
            }
            else
            {
                bypassedList = new List<Affliction>(4);
            }

            try
            {
                if (!AnalyzeAfflictions(attack.Afflictions?.Keys, attack.DamageMultiplier, attack.Stun, out float absorbableDamage, out bool hasEmp, out bool hasEnergy, out bool hasAnyAbsorbable, bypassedList))
                {
                    return false;
                }
                if (!hasAnyAbsorbable || absorbableDamage <= 0.001f) { return false; }

                // Detect energy/EMP attackers using attack.SourceItem only (no off-hand tool contamination)
                if (IsEnergyAttacker(attacker, attack))
                {
                    hasEnergy = true;
                }

                float remainingRatio = overflowRatio;
                Vector2 attackOrigin = expScope != null
                    ? expScope.WorldPosition
                    : (attacker != null ? attacker.WorldPosition : (worldPosition - impulseDirection * 120f));

                // 3. Layer 1: Sanctuary Dome (remote physical barrier — blocks bypassed afflictions too!)
                if (TryInterceptDomeForTarget(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage * remainingRatio, hasEmp, hasEnergy, attacker, out float domeOverflow))
                {
                    remainingRatio *= domeOverflow;
                }

                // 3b. Layer 1.5: Allied Heavy Bulwark Arc (remote physical barrier — blocks bypassed afflictions too!)
                if (remainingRatio > 0.001f &&
                    TryInterceptAlliedBulwarkForTarget(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage * remainingRatio, hasEmp, hasEnergy, attacker, out float bulwarkOverflow))
                {
                    remainingRatio *= bulwarkOverflow;
                }

                // Capture ratio AFTER remote physical barriers (Sub/Dome/Allied Bulwark) so a melee Husk bite blocked
                // outside a Sanctuary Dome or Allied Bulwark NEVER leaks huskinfection/poison onto sheltered allies!
                postRemoteRatio = Math.Clamp(remainingRatio, 0f, 1f);

                // 4. Layer 2: Personal Directional Shield(s) (LeftHand/RightHand Aegis-IV straight barrier, Left/Right Prosthetic Aegis-Link Heavy Bulwark)
                if (remainingRatio > 0.001f)
                {
                    remainingRatio = AbsorbWithPersonalDirectionalLayers(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage, remainingRatio, hasEmp, hasEnergy);
                }

                // 5. Layer 3: Personal 360-degree Shield(s) (OuterClothes Vanguard Harness, Bag Helios-360)
                if (remainingRatio > 0.001f)
                {
                    remainingRatio = AbsorbWithPersonal360Layers(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage, remainingRatio, hasEmp, hasEnergy);
                }

                overflowRatio = Math.Clamp(remainingRatio, 0f, 1f);
                bool fullyAbsorbed = overflowRatio <= 0.001f;

                // Preserve bypassed survival afflictions ONLY for the fraction absorbed by the wearer's own personal shields
                // (never undoing remote Submarine, Sanctuary Dome, or Allied Bulwark barrier protection), routing through
                // vanilla Character.DamageLimb (skipped by DamageLimbPrefix via _applyAttackTarget) so Barotrauma evaluates
                // Affliction.Probability, Wearable DamageModifier.ProbabilityMultiplier, DamageMultiplier, and limb armor cleanly.
                float personalAbsorbedFraction = Math.Max(0f, postRemoteRatio - overflowRatio);
                if (bypassedList.Count > 0 && personalAbsorbedFraction > 0.001f)
                {
                    Limb? applyLimb = (targetLimb != null && !targetLimb.Removed)
                        ? targetLimb
                        : target.AnimController?.MainLimb;
                    if (applyLimb != null && !applyLimb.Removed)
                    {
                        var bypassedToApply = FilterBypassedAfflictionsForDamageLimb(bypassedList, fullyAbsorbed);
                        float bypassedMult = attack.DamageMultiplier * personalAbsorbedFraction;
                        if (bypassedToApply.Count > 0 && float.IsFinite(bypassedMult) && bypassedMult > 0.0001f)
                        {
                            target.DamageLimb(
                                worldPosition: worldPosition,
                                hitLimb: applyLimb,
                                afflictions: bypassedToApply,
                                stun: 0f,
                                playSound: false,
                                attackImpulse: Vector2.Zero,
                                attacker: attacker,
                                damageMultiplier: bypassedMult,
                                allowStacking: true,
                                penetration: attack.Penetration);
                        }
                    }
                }

                return fullyAbsorbed;
            }
            finally
            {
                if (useBypassedScratch)
                {
                    _scratchBypassed.Clear();
                    _bypassedScratchInUse = false;
                }
            }
        }

        /// <summary>
        /// Filters bypassed survival afflictions (e.g. <c>huskinfection</c>, <c>radiationsickness</c>, <c>poison</c>)
        /// for routing through <see cref="Character.DamageLimb"/> after <see cref="TryInterceptCharacterAttack"/>.
        /// On partial breaks, skips probabilistic afflictions (<c>Probability &lt; 1</c>) because vanilla
        /// <c>Character.ApplyAttack</c> will still run once and roll their probability with Wearable modifiers.
        /// </summary>
        internal static List<Affliction> FilterBypassedAfflictionsForDamageLimb(
            IReadOnlyList<Affliction>? bypassedList,
            bool attackFullyAbsorbed)
        {
            var result = new List<Affliction>(bypassedList?.Count ?? 0);
            if (bypassedList == null) { return result; }
            for (int i = 0; i < bypassedList.Count; i++)
            {
                var aff = bypassedList[i];
                if (aff?.Prefab == null || aff.Strength <= 0f) { continue; }
                if (!attackFullyAbsorbed && float.IsFinite(aff.Probability) && aff.Probability < 0.999f)
                {
                    continue;
                }
                result.Add(aff);
            }
            return result;
        }

        private float AbsorbWithPersonalDirectionalLayers(
            Character target,
            Vector2 attackOrigin,
            Vector2 worldPosition,
            Vector2 fallbackDir,
            float baseAbsorbableDamage,
            float remainingRatio,
            bool hasEmp,
            bool hasEnergy)
        {
            var inv = target.Inventory;
            if (inv == null || remainingRatio <= 0.001f) { return remainingRatio; }

            var expScope = ShieldStateStore.CurrentExplosionScope;
            float aimAngle = GetCharacterAimAngleDeg(target);
            ShieldRuntimeState? seen0 = null, seen1 = null, seen2 = null;

            // Directional mutual exclusion: when both Aegis-IV Buckler and Aegis-Link Prosthetic Bulwark
            // are active simultaneously on the same character, only the single highest-HP blocking directional
            // shield absorbs (never cascading or stacking both directional layers).
            ShieldRuntimeState? bestShield = null;
            Vector2 bestHitPos = worldPosition;
            float bestImpactAngle = 0f;

            for (int i = 0; i < DirectionalSlots.Length; i++)
            {
                InvSlotType slot = DirectionalSlots[i];
                var item = inv.GetItemInLimbSlot(slot);
                if (!TryGetOperationalDirectional(target, item, slot, out var dirShield))
                {
                    continue;
                }
                if (expScope != null && dirShield.Item != null && expScope.EvaluatedPersonalBulwarkIds.Contains(dirShield.Item.ID))
                {
                    continue;
                }
                if (ReferenceEquals(dirShield, seen0) || ReferenceEquals(dirShield, seen1) || ReferenceEquals(dirShield, seen2))
                {
                    continue;
                }
                if (seen0 == null) { seen0 = dirShield; }
                else if (seen1 == null) { seen1 = dirShield; }
                else if (seen2 == null) { seen2 = dirShield; }

                dirShield.FacingAngleDeg = aimAngle;
                if (IsDirectionalShieldBlockingHit(
                        dirShield,
                        target,
                        slot,
                        attackOrigin,
                        worldPosition,
                        fallbackDir,
                        aimAngle,
                        out Vector2 shieldHitPos,
                        out float impactAngle))
                {
                    if (IsStrongerDirectionalCandidate(dirShield, bestShield))
                    {
                        bestShield = dirShield;
                        bestHitPos = shieldHitPos;
                        bestImpactAngle = impactAngle;
                    }
                }
            }

            if (bestShield != null)
            {
                var res = ApplyDamageToShieldState(
                    bestShield,
                    baseAbsorbableDamage * remainingRatio,
                    hasEmp,
                    hasEnergy,
                    bestHitPos,
                    bestImpactAngle,
                    1.0f);
                remainingRatio *= res.OverflowRatio;
            }

            return remainingRatio;
        }

        private float AbsorbWithPersonal360Layers(
            Character target,
            Vector2 attackOrigin,
            Vector2 worldPosition,
            Vector2 fallbackDir,
            float baseAbsorbableDamage,
            float remainingRatio,
            bool hasEmp,
            bool hasEnergy)
        {
            var inv = target.Inventory;
            if (inv == null) { return remainingRatio; }

            Vector2 toThreat = attackOrigin - target.WorldPosition;
            if (toThreat.LengthSquared() < 1f) { toThreat = -fallbackDir; }
            bool hasDir = toThreat.LengthSquared() > 1f;
            float incomingAngle = ShieldMath.VectorToAngleDeg(toThreat);

            for (int pass = 0; pass < 2 && remainingRatio > 0.001f; pass++)
            {
                InvSlotType slot = pass == 0 ? InvSlotType.OuterClothes : InvSlotType.Bag;
                var item = inv.GetItemInLimbSlot(slot);
                if (!TryGetOperationalPersonal(item, ShieldCategory.Personal360, out var fullShield) ||
                    !IsValidActiveEquipSlot(fullShield.ShieldDef, slot))
                {
                    continue;
                }

                // Refresh Vanguard facing immediately from AnimController.Dir (eliminates 1-tick turn lag)
                if (fullShield.ShieldDef.FrontEfficiencyMultiplier < 0.999f)
                {
                    fullShield.FacingAngleDeg = target.AnimController != null && target.AnimController.Dir < 0f ? 180f : 0f;
                }

                float frontMult = 1.0f;
                if (fullShield.ShieldDef.FrontEfficiencyMultiplier < 0.999f &&
                    hasDir &&
                    ShieldMath.IsAngleInArc(incomingAngle, fullShield.FacingAngleDeg, fullShield.ShieldDef.FrontArcDegrees))
                {
                    frontMult = fullShield.ShieldDef.FrontEfficiencyMultiplier;
                }

                var res = ApplyDamageToShieldState(
                    fullShield,
                    baseAbsorbableDamage * remainingRatio,
                    hasEmp,
                    hasEnergy,
                    worldPosition,
                    incomingAngle,
                    frontMult);

                remainingRatio *= res.OverflowRatio;

                // Only cascade to a second 360 shield if AllowDouble360Stacking is enabled
                if (!ShieldDefinitions.Settings.AllowDouble360Stacking) { break; }
            }

            return remainingRatio;
        }

        /// <summary>
        /// Intercepts direct <see cref="Character.DamageLimb"/> calls (explosions, hazards, direct affliction damage)
        /// that did not pass through <see cref="Character.ApplyAttack"/>.
        /// Preserves bypassed survival afflictions (e.g. poison, huskinfection, paralysis) unscaled.
        /// </summary>
        public bool TryInterceptLimbDamage(
            Character target,
            Vector2 worldPosition,
            Limb? hitLimb,
            ref IEnumerable<Affliction> afflictions,
            ref float stun,
            ref bool playSound,
            ref Vector2 attackImpulse,
            Character? attacker,
            ref float damageMultiplier)
        {
            if (target == null || target.Removed || target.IsDead || afflictions == null) { return false; }
            if (damageMultiplier <= 0f) { return false; }
            if (IsDisallowedFriendlyFire(target, attacker, afflictions)) { return false; }

            // Check ExplosionContextScope for full submarine shield protection first, then apply per-character overflow
            // pushed by ExplosionDamageCharactersPrefix (single multiplicative combiner — avoiding subOverflow^2!).
            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null && target.Submarine != null && target.CurrentHull != null &&
                expScope.IsSubmarineFullyShielded(target.Submarine))
            {
                stun = 0f;
                damageMultiplier = 0f;
                return true;
            }

            if (ShieldStateStore.TryPeekCharacterOverflow(target, out var charOverflow) && charOverflow != null)
            {
                if (charOverflow.SkipBecauseAbsorbed)
                {
                    stun = 0f;
                    damageMultiplier = 0f;
                    return true;
                }
                if (charOverflow.Ratio < 0.999f)
                {
                    damageMultiplier *= charOverflow.Ratio;
                    stun *= charOverflow.Ratio;
                }
            }
            else if (expScope != null && target.Submarine != null && target.CurrentHull != null)
            {
                float subOverflow = expScope.GetSubmarineOverflowRatio(target.Submarine);
                if (subOverflow < 0.999f)
                {
                    damageMultiplier *= subOverflow;
                    stun *= subOverflow;
                }
            }

            bool useBypassedScratch = !_bypassedScratchInUse;
            List<Affliction> bypassedList;
            if (useBypassedScratch)
            {
                _bypassedScratchInUse = true;
                bypassedList = _scratchBypassed;
                bypassedList.Clear();
            }
            else
            {
                bypassedList = new List<Affliction>(4);
            }

            try
            {
                if (!AnalyzeAfflictions(afflictions, damageMultiplier, stun, out float absorbableDamage, out bool hasEmp, out bool hasEnergy, out bool hasAnyAbsorbable, bypassedList))
                {
                    return false;
                }

                // Dedup EMP within the same explosion scope so one EMP blast never triggers EMP multiplier twice on a character
                if (hasEmp && expScope != null && !expScope.TryClaimEmpOnCharacter(target))
                {
                    hasEmp = false;
                }

                if (!hasAnyAbsorbable || absorbableDamage <= 0.001f) { return false; }

                // Prefer explosion epicenter over thrower position so grenades behind a wearer test the true blast direction
                Vector2 origin = expScope != null
                    ? expScope.WorldPosition
                    : (attacker != null ? attacker.WorldPosition : worldPosition);

                float remainingRatio = 1f;

                // Layer 1: Sanctuary Dome
                if (TryInterceptDomeForTarget(target, origin, worldPosition, worldPosition - origin, absorbableDamage, hasEmp, hasEnergy, attacker, out float domeOverflow))
                {
                    remainingRatio *= domeOverflow;
                }

                // Layer 1.5: Allied Heavy Bulwark Arc
                if (remainingRatio > 0.001f &&
                    TryInterceptAlliedBulwarkForTarget(target, origin, worldPosition, worldPosition - origin, absorbableDamage * remainingRatio, hasEmp, hasEnergy, attacker, out float bulwarkOverflow))
                {
                    remainingRatio *= bulwarkOverflow;
                }

                float postRemoteRatio = Math.Clamp(remainingRatio, 0f, 1f);

                // Layer 2: Directional Personal Shield(s) (straight barrier for Aegis-IV, Heavy Bulwark arc for Prosthetic Arm)
                if (remainingRatio > 0.001f)
                {
                    remainingRatio = AbsorbWithPersonalDirectionalLayers(target, origin, worldPosition, worldPosition - origin, absorbableDamage, remainingRatio, hasEmp, hasEnergy);
                }

                // Layer 3: 360-degree Personal Shield(s)
                if (remainingRatio > 0.001f)
                {
                    remainingRatio = AbsorbWithPersonal360Layers(target, origin, worldPosition, worldPosition - origin, absorbableDamage, remainingRatio, hasEmp, hasEnergy);
                }

                if (remainingRatio <= 0.001f)
                {
                    stun = 0f;
                    playSound = false;
                    attackImpulse = Vector2.Zero;

                    // Only let bypassed survival afflictions pass when absorbed by the wearer's own personal shield
                    // (remote Sanctuary Dome / Allied Bulwark full blocks stop bypassed afflictions too).
                    if (bypassedList.Count > 0 && postRemoteRatio > 0.001f)
                    {
                        if (postRemoteRatio < 0.999f)
                        {
                            damageMultiplier *= postRemoteRatio;
                        }
                        afflictions = new List<Affliction>(bypassedList);
                        return false;
                    }

                    damageMultiplier = 0f;
                    return true;
                }

                if (remainingRatio < 0.999f)
                {
                    stun *= remainingRatio;
                    attackImpulse *= remainingRatio;

                    if (bypassedList.Count > 0)
                    {
                        // Scale absorbable afflictions by remainingRatio while scaling bypassed afflictions only by remote barrier overflow
                        var mixed = new List<Affliction>();
                        foreach (var aff in afflictions)
                        {
                            if (aff?.Prefab == null || aff.Strength <= 0f) { continue; }
                            string aid = aff.Prefab.Identifier.Value;
                            string atype = aff.Prefab.AfflictionType.Value;
                            if (ShieldDefinitions.IsBypassedAffliction(aid, atype, aff.Prefab.IsBuff))
                            {
                                if (postRemoteRatio < 0.999f)
                                {
                                    mixed.Add(aff.Prefab.Instantiate(aff.Strength * postRemoteRatio, attacker));
                                }
                                else
                                {
                                    mixed.Add(aff);
                                }
                            }
                            else
                            {
                                mixed.Add(aff.Prefab.Instantiate(aff.Strength * remainingRatio, attacker));
                            }
                        }
                        afflictions = mixed;
                    }
                    else
                    {
                        damageMultiplier *= remainingRatio;
                    }
                }
                return false;
            }
            finally
            {
                if (useBypassedScratch)
                {
                    _scratchBypassed.Clear();
                    _bypassedScratchInUse = false;
                }
            }
        }

        /// <summary>
        /// Public interception entry point for Sanctuary Deployable Domes (used by both personal combat
        /// and Wave 2's projectile/hitscan outer-envelope interceptors).
        /// Applies the one-way outward friendly-fire rule automatically.
        /// </summary>
        public bool TryInterceptDomeAttack(
            Vector2 launchPos,
            Vector2 segmentStart,
            Vector2 segmentEnd,
            Vector2 velocity,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            Submarine? launchSub,
            out ShieldRuntimeState? hitDome,
            out Vector2 hitWorldPos,
            out float overflowRatio)
        {
            hitDome = null;
            hitWorldPos = segmentEnd;
            overflowRatio = 1f;

            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0 || rawDamage <= 0f) { return false; }

            float bestT = float.MaxValue;
            ShieldRuntimeState? bestDome = null;
            Vector2 bestPos = segmentEnd;
            float bestRadius = 0f;
            Vector2 bestCenter = Vector2.Zero;

            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                float radius = GetEffectiveDomeRadius(dome);
                Vector2 domeCenter = dome.Item.WorldPosition;

                if (!ShieldMath.TryIntersectSegmentCircle(segmentStart, segmentEnd, domeCenter, radius, out Vector2 candidateHit, out float t))
                {
                    continue;
                }

                // Check one-way outward friendly fire using persisted dome OwnerTeam & canonical hostility helper
                CharacterTeamType domeTeam = ResolveDomeOwnerTeam(dome);
                bool isFriendly = ShieldManagerHelpers.IsCharacterFriendlyToTeam(attacker, domeTeam) ||
                                  (attacker == null && launchSub != null && ShieldManagerHelpers.IsTeamFriendlyToTeam(launchSub.TeamID, domeTeam));
                bool originInside = ShieldMath.IsPointInsideCircle(launchPos, domeCenter, radius);

                if (dome.ShieldDef.OneWayFriendlyFire &&
                    ShieldMath.IsOutwardFriendlyShot(launchPos, candidateHit, velocity, domeCenter, radius, radius, originInside, isFriendly))
                {
                    continue;
                }

                bool takeCandidate;
                if (bestDome == null)
                {
                    takeCandidate = true;
                }
                else
                {
                    float sumR = radius + bestRadius;
                    bool overlapsBest = ReferenceEquals(dome.Item.Submarine, bestDome.Item?.Submarine) &&
                                        Vector2.DistanceSquared(domeCenter, bestCenter) < sumR * sumR;
                    takeCandidate = overlapsBest
                        ? IsStrongerShieldCandidate(dome, bestDome)
                        : t < bestT;
                }

                if (takeCandidate)
                {
                    bestT = t;
                    bestDome = dome;
                    bestPos = candidateHit;
                    bestRadius = radius;
                    bestCenter = domeCenter;
                }
            }

            if (bestDome?.Item == null) { return false; }

            float impactAngle = ShieldMath.VectorToAngleDeg(bestPos - bestDome.Item.WorldPosition);
            var res = ApplyDamageToShieldState(bestDome, rawDamage, isEmp, isEnergy, bestPos, impactAngle, 1.0f);

            hitDome = bestDome;
            hitWorldPos = bestPos;
            overflowRatio = res.OverflowRatio;
            return true;
        }

        internal bool TryInterceptDomeForTarget(
            Character target,
            Vector2 attackOrigin,
            Vector2 hitPos,
            Vector2 velocity,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            out float overflowRatio)
        {
            overflowRatio = 1f;
            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0 || rawDamage <= 0.001f) { return false; }

            // Non-stacking rule: pick ONLY the single strongest covering Sanctuary Dome (never cascade across overlapping domes)
            ShieldRuntimeState? bestDome = null;
            Vector2 bestCenter = Vector2.Zero;
            float bestRadius = 0f;

            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || dome.Item.Removed || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }
                // Indoor domes must not shield exterior targets across hull walls (or vice versa)
                if (!ReferenceEquals(dome.Item.Submarine, target.Submarine)) { continue; }
                // Never shield hostile enemies standing inside a friendly Sanctuary Dome
                if (!ShouldDomeProtectTarget(dome, target)) { continue; }

                float radius = GetEffectiveDomeRadius(dome);
                Vector2 center = dome.Item.WorldPosition;

                // Target must be inside the Sanctuary Dome while the threat originated outside
                bool targetInside = ShieldMath.IsPointInsideCircle(target.WorldPosition, center, radius);
                bool originInside = ShieldMath.IsPointInsideCircle(attackOrigin, center, radius);
                if (!targetInside || originInside) { continue; }

                if (IsStrongerShieldCandidate(dome, bestDome))
                {
                    bestDome = dome;
                    bestCenter = center;
                    bestRadius = radius;
                }
            }

            if (bestDome == null) { return false; }

            Vector2 boundaryHit = hitPos;
            if (ShieldMath.TryIntersectSegmentCircle(attackOrigin, target.WorldPosition, bestCenter, bestRadius, out Vector2 bPos, out _))
            {
                boundaryHit = bPos;
            }

            float impactAngle = ShieldMath.VectorToAngleDeg(boundaryHit - bestCenter);
            var res = ApplyDamageToShieldState(bestDome, rawDamage, isEmp, isEnergy, boundaryHit, impactAngle, 1.0f);
            if (res.Absorbed > 0f || res.Broke)
            {
                overflowRatio = Math.Clamp(res.OverflowRatio, 0f, 1f);
                return true;
            }

            return false;
        }

        internal static float GetEffectiveProstheticRadius(ShieldDefinition? def)
        {
            if (def != null && def.RadiusPx > 1f)
            {
                return def.RadiusPx;
            }
            return ShieldMath.ProstheticDefaultRadiusPx;
        }

        internal static bool IsFriendlyToBearer(Character bearer, Character? other, Submarine? otherSub = null)
        {
            return ShieldManagerHelpers.IsCharacterFriendlyToBearer(bearer, other, otherSub);
        }

        /// <summary>
        /// Shared bearer, slot, aiming, operational, and friendly-fire preamble used by both
        /// <see cref="TryResolveActiveProstheticBulwark"/> and <see cref="TryResolveActiveStraightBarrier"/>.
        /// </summary>
        private static bool TryResolveDirectionalBarrierBearer(
            ShieldRuntimeState state,
            Character? attacker,
            InvSlotType slotA,
            InvSlotType slotB,
            out Character? bearer,
            out InvSlotType equippedSlot,
            out float facingDeg)
        {
            equippedSlot = InvSlotType.None;
            facingDeg = 0f;

            bearer = state.OwnerCharacter ?? state.Item.ParentInventory?.Owner as Character;
            if (bearer == null || bearer.Removed || bearer.IsDead || bearer.Inventory == null)
            {
                return false;
            }

            if (ReferenceEquals(bearer.Inventory.GetItemInLimbSlot(slotA), state.Item))
            {
                equippedSlot = slotA;
            }
            else if (ReferenceEquals(bearer.Inventory.GetItemInLimbSlot(slotB), state.Item))
            {
                equippedSlot = slotB;
            }
            else
            {
                return false;
            }

            if (!IsValidActiveEquipSlot(state.ShieldDef, equippedSlot))
            {
                return false;
            }

            if (AegisShieldsMod.IsAuthoritative && state.ShieldDef.AutoActivateOnAim && state.IsOperational)
            {
                bool aimingNow = ShieldControlDispatcher.IsCharacterAiming(bearer);
                if (GetEffectiveProjectionRampUpSec(state.ShieldDef) > 0f)
                {
                    if (!aimingNow)
                    {
                        state.AimProjectElapsedSec = 0f;
                        if (state.IsAimProjecting)
                        {
                            state.IsAimProjecting = false;
                            state.MarkDirty();
                        }
                    }
                    else
                    {
                        bool ready = HasCompletedProjectionRampUp(state);
                        if (state.IsAimProjecting != ready)
                        {
                            state.IsAimProjecting = ready;
                            state.MarkDirty();
                        }
                    }
                }
                else if (state.IsAimProjecting != aimingNow)
                {
                    state.IsAimProjecting = aimingNow;
                    state.MarkDirty();
                }
            }

            if (!CanAbsorbPersonalHit(state))
            {
                return false;
            }

            // Directional mutual exclusion: if this bearer has multiple active directional shields raised
            // (e.g. handheld Buckler + prosthetic Bulwark), only the single highest-HP barrier intercepts.
            if (!IsStrongestActiveDirectionalForBearer(bearer, state))
            {
                return false;
            }

            if (attacker != null && ReferenceEquals(attacker, bearer))
            {
                return false;
            }

            if (IsDisallowedFriendlyFire(bearer, attacker, null))
            {
                return false;
            }

            facingDeg = AegisShieldsMod.IsAuthoritative ? GetCharacterAimAngleDeg(bearer) : state.FacingAngleDeg;
            return true;
        }

        /// <summary>
        /// Resolves an actively raised Heavy Bulwark prosthetic directional arc (<see cref="ShieldDefinition.ProtectAlliesInArc"/>)
        /// for mid-flight projectile/hitscan wall interception, ally melee cover, and blast sheltering.
        /// </summary>
        internal static bool TryResolveActiveProstheticBulwark(
            ShieldRuntimeState? state,
            Character? attacker,
            out Character? bearer,
            out InvSlotType equippedSlot,
            out Vector2 arcCenter,
            out Vector2 aimDir,
            out float facingDeg,
            out float radiusPx,
            out float arcWidthDeg)
        {
            bearer = null;
            equippedSlot = InvSlotType.None;
            arcCenter = Vector2.Zero;
            aimDir = Vector2.UnitX;
            facingDeg = 0f;
            radiusPx = ShieldMath.ProstheticDefaultRadiusPx;
            arcWidthDeg = 140f;

            if (state?.Item == null || state.Item.Removed || state.ShieldDef == null) { return false; }
            if (!state.ShieldDef.ProtectAlliesInArc || state.ShieldDef.Category != ShieldCategory.PersonalDirectional)
            {
                return false;
            }

            if (!TryResolveDirectionalBarrierBearer(
                    state,
                    attacker,
                    InvSlotType.LeftHandProsthetic,
                    InvSlotType.RightHandProsthetic,
                    out bearer,
                    out equippedSlot,
                    out facingDeg))
            {
                return false;
            }

            aimDir = ShieldMath.AngleDegToVector(facingDeg);
            arcCenter = ShieldMath.ComputeProstheticArcCenter(bearer!.WorldPosition, aimDir);
            radiusPx = GetEffectiveProstheticRadius(state.ShieldDef);
            arcWidthDeg = state.ShieldDef.ArcWidthDegrees;
            return true;
        }

        private bool TryInterceptAlliedBulwarkForTarget(
            Character target,
            Vector2 attackOrigin,
            Vector2 limbHitPos,
            Vector2 fallbackImpulseDir,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            out float overflowRatio)
        {
            overflowRatio = 1f;
            var personal = ShieldStateStore.ActivePersonalShields;
            if (personal.Count == 0 || rawDamage <= 0.001f) { return false; }

            var expScope = ShieldStateStore.CurrentExplosionScope;
            Vector2 effectiveOrigin = (attackOrigin - target.WorldPosition).LengthSquared() >= 1f
                ? attackOrigin
                : (target.WorldPosition - fallbackImpulseDir * 120f);

            float remainingRatio = 1f;
            bool anyAbsorbed = false;

            for (int i = 0; i < personal.Count && remainingRatio > 0.001f; i++)
            {
                var st = personal[i];
                if (expScope != null && st?.Item != null && expScope.EvaluatedPersonalBulwarkIds.Contains(st.Item.ID))
                {
                    continue;
                }

                if (!TryResolveActiveProstheticBulwark(
                        st,
                        attacker,
                        out Character? bearer,
                        out _,
                        out Vector2 arcCenter,
                        out Vector2 aimDir,
                        out float facingDeg,
                        out float radiusPx,
                        out float arcWidthDeg) ||
                    bearer == null ||
                    ReferenceEquals(bearer, target) ||
                    !ReferenceEquals(bearer.Submarine, target.Submarine) ||
                    !IsFriendlyToBearer(bearer, target))
                {
                    continue;
                }

                if (!ShieldMath.TryTestBulwarkArcBlock(
                        arcCenter,
                        radiusPx,
                        aimDir,
                        facingDeg,
                        arcWidthDeg,
                        bearer.WorldPosition,
                        isBearerTarget: false,
                        effectiveOrigin,
                        target.WorldPosition,
                        limbHitPos,
                        out Vector2 arcHitPos,
                        out float hitAngleDeg))
                {
                    continue;
                }

                st!.FacingAngleDeg = facingDeg;
                var res = ApplyDamageToShieldState(st, rawDamage * remainingRatio, isEmp, isEnergy, arcHitPos, hitAngleDeg, 1.0f);
                if (res.Absorbed > 0f || res.Broke)
                {
                    anyAbsorbed = true;
                    remainingRatio *= res.OverflowRatio;
                }
            }

            overflowRatio = anyAbsorbed ? Math.Clamp(remainingRatio, 0f, 1f) : 1f;
            return anyAbsorbed;
        }

        /// <summary>
        /// Resolves an actively raised <c>aegis_directional_shield</c> straight planar barrier for mid-flight
        /// projectile and hitscan wall interception. Skips the bearer's own shots, disallowed friendly fire,
        /// and outward/rear shots (<c>Dot(shotDir, forward) &gt;= 0</c>) so teammates behind the shield can shoot through.
        /// </summary>
        internal static bool TryResolveActiveStraightBarrier(
            ShieldRuntimeState? state,
            Character? attacker,
            Vector2 shotDir,
            out Character? bearer,
            out Vector2 faceCenter,
            out Vector2 forward,
            out Vector2 edgeAxis,
            out float barrierHalfH)
        {
            bearer = null;
            faceCenter = Vector2.Zero;
            forward = Vector2.UnitX;
            edgeAxis = Vector2.UnitY;
            barrierHalfH = 0f;

            if (state?.Item == null || state.Item.Removed || state.ShieldDef == null) { return false; }
            if (!state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!TryResolveDirectionalBarrierBearer(
                    state,
                    attacker,
                    InvSlotType.LeftHand,
                    InvSlotType.RightHand,
                    out bearer,
                    out _,
                    out float aimDeg))
            {
                return false;
            }

            if (!ShieldMath.TryGetPersonalStraightBarrier(
                    state.Item,
                    bearer!,
                    aimDeg,
                    out faceCenter,
                    out forward,
                    out edgeAxis,
                    out _,
                    out barrierHalfH))
            {
                return false;
            }

            // Allow outward shots (bearer or teammates firing past the shield) and do not block attacks hitting from behind
            if (Vector2.Dot(shotDir, forward) >= 0f)
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Mid-flight swept-segment interception against actively raised <c>aegis_directional_shield</c>
        /// straight hardlight barriers AND Heavy Bulwark prosthetic arcs (<see cref="ShieldDefinition.ProtectAlliesInArc"/>),
        /// protecting both the bearer and teammates behind the shield while permitting one-way outward friendly fire.
        /// </summary>
        public bool TryInterceptPersonalBarrierAttack(
            Vector2 segmentStart,
            Vector2 segmentEnd,
            Vector2 velocity,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            out ShieldRuntimeState? hitShield,
            out Vector2 hitWorldPos,
            out float overflowRatio,
            Vector2? launchWorldPos = null,
            Submarine? launchSub = null)
        {
            hitShield = null;
            hitWorldPos = segmentEnd;
            overflowRatio = 1f;

            var personal = ShieldStateStore.ActivePersonalShields;
            if (personal.Count == 0 || rawDamage <= 0f) { return false; }

            Vector2 effectiveLaunchPos = launchWorldPos ?? segmentStart;
            float bestT = float.MaxValue;
            ShieldRuntimeState? bestShield = null;
            Vector2 bestPos = segmentEnd;
            float bestImpactAngleDeg = 0f;

            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (TryResolveActiveStraightBarrier(
                        st,
                        attacker,
                        velocity,
                        out _,
                        out Vector2 faceCenter,
                        out Vector2 forward,
                        out Vector2 edgeAxis,
                        out float barrierHalfH))
                {
                    float halfSpan = barrierHalfH + 6f;
                    Vector2 segA = faceCenter - edgeAxis * halfSpan;
                    Vector2 segB = faceCenter + edgeAxis * halfSpan;
                    if (ShieldMath.TryIntersectSegments(segmentStart, segmentEnd, segA, segB, out Vector2 candidateHit, out float t) &&
                        t < bestT)
                    {
                        bestT = t;
                        bestShield = st;
                        bestPos = candidateHit;
                        bestImpactAngleDeg = ShieldMath.VectorToAngleDeg(forward);
                    }
                    continue;
                }

                if (TryResolveActiveProstheticBulwark(
                        st,
                        attacker,
                        out Character? bearer,
                        out _,
                        out Vector2 arcCenter,
                        out Vector2 aimDir,
                        out float facingDeg,
                        out float radiusPx,
                        out float arcWidthDeg) &&
                    bearer != null)
                {
                    if (!ShieldMath.TryIntersectSegmentTurretArc(
                            segmentStart,
                            segmentEnd,
                            arcCenter,
                            radiusPx,
                            facingDeg,
                            arcWidthDeg,
                            out Vector2 candidateHit,
                            out float t,
                            out float hitAngleDeg))
                    {
                        continue;
                    }

                    if (t >= bestT) { continue; }

                    bool isFriendly = IsFriendlyToBearer(bearer, attacker, launchSub);
                    if (st.ShieldDef.OneWayFriendlyFire &&
                        ShieldMath.IsOutwardFriendlyBulwarkShot(
                            effectiveLaunchPos,
                            candidateHit,
                            velocity,
                            arcCenter,
                            aimDir,
                            radiusPx,
                            isFriendly))
                    {
                        continue;
                    }

                    bestT = t;
                    bestShield = st;
                    bestPos = candidateHit;
                    bestImpactAngleDeg = hitAngleDeg;
                }
            }

            if (bestShield == null) { return false; }

            var res = ApplyDamageToShieldState(bestShield, rawDamage, isEmp, isEnergy, bestPos, bestImpactAngleDeg, 1.0f);
            hitShield = bestShield;
            hitWorldPos = bestPos;
            overflowRatio = res.OverflowRatio;
            return true;
        }

        /// <summary>
        /// Core damage application helper on a <see cref="ShieldRuntimeState"/>.
        /// Applies EMP/energy/underwater/frontal multipliers, immediate impact battery drain, updates timers &amp; lockouts, and raises VFX events.
        /// </summary>
        public AbsorptionResult ApplyDamageToShieldState(
            ShieldRuntimeState state,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Vector2 hitWorldPos,
            float impactAngleDeg,
            float frontBoostMult,
            bool emitHitVfx = true,
            float? hitVfxIntensityOverride = null)
        {
            var def = state.ShieldDef;
            float empMult = ShieldDefinitions.GetEffectiveEmpMultiplier(def);
            bool applyUnderwaterPenalty = state.IsUnderwater && !def.UnderwaterSealed;

            var res = ShieldMath.ComputeAbsorption(
                state.CurrentHp,
                rawDamage,
                isEmp,
                isEnergy,
                empMult,
                def.EnergyMultiplier,
                applyUnderwaterPenalty,
                frontBoostMult,
                underwaterEmpMult: ShieldDefinitions.GlobalRules.UnderwaterEmpMultiplier);

            if (res.Absorbed <= 0f && !res.Broke) { return res; }

            state.CurrentHp = res.RemainingHp;
            state.LastImpactAngleDeg = ShieldMath.NormalizeAngleDeg(impactAngleDeg);
            state.LastHitTime = Timing.TotalTime;
            state.LastHitWorldPos = hitWorldPos;

            // Vanguard Phase Charge accumulation BEFORE raising ShieldEventHub.RaiseShieldStateChanged
            if (res.Absorbed > 0f && def.PhaseDischargeRadiusPx > 0f)
            {
                float gain = res.Absorbed * def.PhaseChargePerAbsorbedHp;
                state.PhaseCharge = Math.Min(def.PhaseDischargeThreshold, state.PhaseCharge + gain);
            }

            // Deduct immediate impact battery drain for battery-powered personal/dome shields
            if (res.Absorbed > 0f && def.IsPersonal && state.Item != null && !state.Item.Removed)
            {
                bool onGridPower = IsDomeOnGridPower(state);
                float impactBatteryCost = ComputeImpactBatteryCost(def, res.Absorbed, onGridPower);
                if (impactBatteryCost > 0f)
                {
                    bool wasPowered = state.HasPower;
                    float remainingBattery = ConsumeContainedBatteryCondition(state.Item, impactBatteryCost);
                    if (remainingBattery <= 0f && wasPowered)
                    {
                        if (res.Broke)
                        {
                            // Collapse VFX is raised right below; just clear power state without double-firing audio
                            state.HasPower = false;
                            state.IsAimProjecting = false;
                        }
                        else
                        {
                            HandleBatteryDepletedPowerDown(state, wasPowered: true, hitWorldPos);
                        }
                    }
                }
            }

            // Underwater cooling shortens recharge delay by 0.5s
            float delay = Math.Max(0.5f, def.RechargeDelay - (state.IsUnderwater ? ShieldDefinitions.GlobalRules.UnderwaterDelayBonusSeconds : 0f));
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, delay);

            if (res.Broke)
            {
                state.LockoutTimer = Math.Max(state.LockoutTimer, def.CollapseLockout);
                state.AimProjectElapsedSec = 0f;
                state.AnchorLingerTimerSec = 0f;
                state.LastAimAnchorTime = -999.0;
                state.IsAimProjecting = false;
            }
            if (isEmp)
            {
                if (ShouldTriggerPersonalEmpLockout(def, res.Absorbed, state.MaxHp, res.Broke))
                {
                    float empLock = def.EmpLockoutDuration * (applyUnderwaterPenalty ? ShieldDefinitions.GlobalRules.UnderwaterEmpMultiplier : 1.0f);
                    var scope = ShieldStateStore.CurrentExplosionScope;
                    if (scope != null)
                    {
                        // Defer EMP lockout until Explosion.Explode finishes all limbs so Limb #1 does not bypass Limbs #2..#12
                        scope.DeferEmpLockout(state, empLock);
                    }
                    else
                    {
                        state.EmpLockoutTimer = Math.Max(state.EmpLockoutTimer, empLock);
                    }
                    state.AimProjectElapsedSec = 0f;
                    state.AnchorLingerTimerSec = 0f;
                    state.LastAimAnchorTime = -999.0;
                    state.IsAimProjecting = false;
                }
                else
                {
                    // Minor non-breaking EMP hit pauses recharge slightly without dropping diving pressure seals
                    state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, delay * 1.25f);
                }
            }

            if (state.AppliedPressureBoost && state.OwnerCharacter != null && !state.IsOperational)
            {
                SyncPressureProtectionForState(state.OwnerCharacter, state);
            }

            state.MarkDirty();

            float intensity = hitVfxIntensityOverride ??
                              (state.MaxHp > 1f ? Math.Clamp(res.Absorbed / (state.MaxHp * 0.35f), 0.25f, 1.5f) : 1f);
            bool isDome = def.Category == ShieldCategory.DeployableDome;

            ushort itemId = state.Item?.ID ?? 0;

            if (emitHitVfx || res.Broke)
            {
                ShieldEventHub.RaiseShieldHitVfx(new ShieldHitEventArgs
                {
                    ItemId = itemId,
                    HitWorldPos = hitWorldPos,
                    DamageAbsorbed = res.Absorbed,
                    Intensity = intensity,
                    IsEmp = isEmp,
                    Broke = res.Broke,
                    IsSubmarine = def.IsSubmarine,
                    IsDome = isDome,
                    ImpactAngleDeg = state.LastImpactAngleDeg,
                    ShieldColor = def.ShieldColor
                });
            }

            if (res.Broke)
            {
                ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                {
                    ItemId = itemId,
                    WorldPos = hitWorldPos,
                    IsEmp = isEmp,
                    IsSubmarine = def.IsSubmarine,
                    IsDome = isDome,
                    ShieldColor = def.CollapseColor
                });
            }

            ShieldEventHub.RaiseShieldStateChanged(state);
            return res;
        }

        internal static bool HasClearDischargeLos(Vector2 fromWorld, Vector2 toWorld, Submarine? sub)
        {
            if (GameMain.World == null) { return true; }
            Vector2 subSim = sub != null && !sub.Removed ? sub.SimPosition : Vector2.Zero;
            Vector2 fromSim = ConvertUnits.ToSimUnits(fromWorld) - subSim;
            Vector2 toSim = ConvertUnits.ToSimUnits(toWorld) - subSim;
            if (Vector2.DistanceSquared(fromSim, toSim) < 1e-4f) { return true; }
            return Submarine.PickBody(fromSim, toSim, null, Physics.CollisionWall | Physics.CollisionLevel, ignoreSensors: true) == null;
        }

        /// <summary>
        /// Returns <c>true</c> when friendly fire is allowed under vanilla Barotrauma rules:
        /// always <c>true</c> in Singleplayer (<c>GameMain.NetworkMember == null</c>), and governed by
        /// <see cref="ServerSettings.AllowFriendlyFire"/> in Multiplayer.
        /// </summary>
        internal static bool IsFriendlyFireAllowed()
            => GameMain.NetworkMember == null ||
               (GameMain.NetworkMember.ServerSettings?.AllowFriendlyFire ?? true);

        /// <summary>
        /// Pure testable target filter for the Vanguard Phase-Capacitor Harness radial Phase Discharge,
        /// matching vanilla gun / <see cref="Character.DamageLimb"/> friendly-fire parity:
        /// always excludes <c>null</c>, removed, dead, wearer self, and cross-submarine targets;
        /// blocks same-team player-faction targets only when <paramref name="allowFriendlyFire"/> is <c>false</c>.
        /// </summary>
        internal static bool ShouldPhaseDischargeAffectTarget(
            Character? user,
            Character? target,
            bool allowFriendlyFire)
        {
            if (user == null || target == null || target.Removed || target.IsDead) { return false; }
            if (ReferenceEquals(target, user)) { return false; }
            if (!ReferenceEquals(target.Submarine, user.Submarine)) { return false; }
            if (!allowFriendlyFire && user.IsOnPlayerTeam && user.TeamID == target.TeamID)
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Triggers the Vanguard Phase-Capacitor Harness's short-range non-lethal Kinetic/EMP Stagger Wave
        /// when accumulated <c>PhaseCharge &gt;= 35</c>.
        /// Enforces solid-wall LOS, mirrors vanilla <see cref="Character.DamageLimb"/> friendly-fire parity,
        /// and routes stun/EMP through <see cref="Character.DamageLimb"/> so target shields and armor resistances apply cleanly.
        /// </summary>
        public bool TryTriggerVanguardDischarge(Character? user, ShieldRuntimeState state)
        {
            if (user == null || user.Removed || user.IsDead || user.IsIncapacitated || user.Stun > 0f) { return false; }
            var def = state.ShieldDef;
            if (def.PhaseDischargeRadiusPx <= 0f) { return false; }
            if (!state.IsEnabled || state.IsInterferenceDisabled ||
                state.PhaseCharge < 35f || !state.HasPower || state.LockoutTimer > 0f || state.EmpLockoutTimer > 0f)
            {
                return false;
            }

            float chargeFraction = Math.Clamp(state.PhaseCharge / Math.Max(1f, def.PhaseDischargeThreshold), 0.35f, 1.0f);
            state.PhaseCharge = 0f;
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, def.RechargeDelay * 0.6f);
            if (state.Item != null && !state.Item.Removed)
            {
                bool wasPowered = state.HasPower;
                float remainingBattery = ConsumeContainedBatteryCondition(state.Item, VanguardDischargeBatteryCost);
                if (remainingBattery <= 0f && wasPowered)
                {
                    HandleBatteryDepletedPowerDown(state, wasPowered: true, user.WorldPosition);
                }
            }
            state.MarkDirty();

            Vector2 origin = user.WorldPosition;
            Vector2 refVelSim = user.Submarine != null ? user.Submarine.Velocity : Vector2.Zero;
            float radius = def.PhaseDischargeRadiusPx;
            bool allowFriendlyFire = IsFriendlyFireAllowed();

            AfflictionPrefab.Prefabs.TryGet(IdStun, out var stunPrefab);
            AfflictionPrefab.Prefabs.TryGet(IdEmp, out var empPrefab);

            var chars = Character.CharacterList;
            for (int i = 0; i < chars.Count; i++)
            {
                var target = chars[i];
                if (!ShouldPhaseDischargeAffectTarget(user, target, allowFriendlyFire)) { continue; }

                Vector2 delta = target.WorldPosition - origin;
                float distSq = delta.LengthSquared();
                if (distSq > radius * radius) { continue; }

                // Enforce solid wall / level terrain LOS so discharges cannot stun through locked bulkheads
                if (!HasClearDischargeLos(origin, target.WorldPosition, user.Submarine))
                {
                    continue;
                }

                float dist = (float)Math.Sqrt(distSq);
                float falloff = Math.Clamp(1.0f - (dist / radius) * 0.5f, 0.35f, 1.0f);
                Vector2 dir = distSq >= 0.01f
                    ? delta / dist
                    : (user.AnimController != null && user.AnimController.Dir < 0f ? -Vector2.UnitX : Vector2.UnitX);

                Limb? mainLimb = target.AnimController?.MainLimb;
                bool blockedByShield = false;

                if (mainLimb != null && !mainLimb.Removed && (stunPrefab != null || empPrefab != null))
                {
                    _scratchWaveAfflictions.Clear();
                    try
                    {
                        if (stunPrefab != null)
                        {
                            _scratchWaveAfflictions.Add(stunPrefab.Instantiate(def.PhaseDischargeStun * chargeFraction * falloff, user));
                        }
                        if (empPrefab != null)
                        {
                            _scratchWaveAfflictions.Add(empPrefab.Instantiate(25f * chargeFraction * falloff, user));
                        }

                        if (_scratchWaveAfflictions.Count > 0)
                        {
                            Patches.PersonalDamagePatches.LastLimbDamageFullyAbsorbed = false;
                            target.DamageLimb(
                                worldPosition: target.WorldPosition,
                                hitLimb: mainLimb,
                                afflictions: _scratchWaveAfflictions,
                                stun: 0f,
                                playSound: false,
                                attackImpulse: Vector2.Zero,
                                attacker: user,
                                damageMultiplier: 1.0f,
                                allowStacking: true,
                                penetration: 0f);
                            blockedByShield = Patches.PersonalDamagePatches.LastLimbDamageFullyAbsorbed;
                        }
                    }
                    finally
                    {
                        _scratchWaveAfflictions.Clear();
                    }
                }

                if (!blockedByShield)
                {
                    float pushSpeedSim = Math.Clamp((def.PhaseDischargeImpulse / 18f) * chargeFraction * falloff, 1.5f, 10f);
                    SubmarineShieldManager.ApplyUniformRagdollImpulse(target, dir * pushSpeedSim, refVelSim, maxSpeedPad: 6f);
                }
            }

            ShieldEventHub.RaiseShieldDischargeVfx(new ShieldDischargeEventArgs
            {
                ItemId = state.Item?.ID ?? 0,
                WorldPos = origin,
                RadiusPx = radius,
                Intensity = chargeFraction,
                ShieldColor = def.ShieldColor
            });
            ShieldEventHub.RaiseShieldStateChanged(state);
            return true;
        }

        /// <summary>
        /// Spends 15% of Aegis-IV's Shield HP on a successful melee bash to deliver the kinetic repulse
        /// stun + knockback bonus (unpowered/OFF bucklers only deal the light base physical hit).
        /// Routes stun through <see cref="Character.DamageLimb"/> so enemy shields &amp; armor resist cleanly.
        /// </summary>
        public bool TrySpendBashCharge(Character? user, Item shieldItem, Character? targetChar, Limb? targetLimb, Vector2 impactWorldPos)
        {
            if (shieldItem == null || !ShieldDefinitions.TryGet(shieldItem, out var def)) { return false; }
            if (def.BashChargeCostFraction <= 0f) { return false; }
            if (targetChar != null && IsDisallowedFriendlyFireForPair(targetChar, user)) { return false; }

            var state = ShieldStateStore.GetOrCreate(shieldItem);
            if (state == null || !state.IsOperational) { return false; }

            float cost = state.MaxHp * def.BashChargeCostFraction;
            if (state.CurrentHp < cost) { return false; }

            state.CurrentHp = Math.Max(0f, state.CurrentHp - cost);
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, def.RechargeDelay * 0.5f);
            {
                bool wasPowered = state.HasPower;
                float remainingBattery = ConsumeContainedBatteryCondition(shieldItem, AegisBashBatteryCost);
                if (remainingBattery <= 0f && wasPowered)
                {
                    HandleBatteryDepletedPowerDown(state, wasPowered: true, impactWorldPos);
                }
            }
            state.MarkDirty();

            // Apply powered kinetic repulse bonus (stun + shove) routed through shield/armor-aware DamageLimb
            if (targetChar != null && !targetChar.Removed && !targetChar.IsDead)
            {
                Limb? applyLimb = (targetLimb != null && !targetLimb.Removed) ? targetLimb : targetChar.AnimController?.MainLimb;
                bool blockedByShield = false;

                if (applyLimb != null && !applyLimb.Removed && AfflictionPrefab.Prefabs.TryGet(IdStun, out var stunPrefab) && stunPrefab != null)
                {
                    _scratchWaveAfflictions.Clear();
                    try
                    {
                        _scratchWaveAfflictions.Add(stunPrefab.Instantiate(AegisBashBonusStunSec, user));
                        Patches.PersonalDamagePatches.LastLimbDamageFullyAbsorbed = false;
                        targetChar.DamageLimb(
                            worldPosition: impactWorldPos,
                            hitLimb: applyLimb,
                            afflictions: _scratchWaveAfflictions,
                            stun: 0f,
                            playSound: false,
                            attackImpulse: Vector2.Zero,
                            attacker: user,
                            damageMultiplier: 1.0f,
                            allowStacking: true,
                            penetration: 0f);
                        blockedByShield = Patches.PersonalDamagePatches.LastLimbDamageFullyAbsorbed;
                    }
                    finally
                    {
                        _scratchWaveAfflictions.Clear();
                    }
                }

                if (!blockedByShield)
                {
                    Vector2 pushOrigin = user != null ? user.WorldPosition : shieldItem.WorldPosition;
                    Vector2 delta = impactWorldPos - pushOrigin;
                    Vector2 dir = delta.LengthSquared() >= 1f
                        ? Vector2.Normalize(delta)
                        : (user?.AnimController != null && user.AnimController.Dir < 0f ? -Vector2.UnitX : Vector2.UnitX);

                    var collider = targetChar.AnimController?.Collider;
                    var body = targetLimb?.body ?? targetChar.AnimController?.MainLimb?.body;
                    Vector2 bonusImpulse = dir * 16f;
                    if (collider != null && !collider.Removed)
                    {
                        collider.ApplyLinearImpulse(bonusImpulse, 14f);
                    }
                    if (body != null && !body.Removed && !ReferenceEquals(body, collider))
                    {
                        body.ApplyLinearImpulse(bonusImpulse, 14f);
                    }
                }
            }

            ShieldEventHub.RaiseShieldDischargeVfx(new ShieldDischargeEventArgs
            {
                ItemId = shieldItem.ID,
                WorldPos = impactWorldPos,
                RadiusPx = 90f,
                Intensity = 0.7f,
                ShieldColor = def.ShieldColor
            });
            ShieldEventHub.RaiseShieldStateChanged(state);
            return true;
        }

        public void HandleCustomInterfaceToggle(Item item, CustomInterface.CustomInterfaceElement element, bool newState, int elementIndex, Character? user = null)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || element == null) { return; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }
            if ((user != null && !ShieldControlDispatcher.CanCharacterControlItem(user, item)) ||
                (state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                 (item.ParentInventory != null || (user != null && !ShieldControlDispatcher.CanCharacterControlDome(user, state)))))
            {
                SyncCustomInterfaceElementStates(state);
                return;
            }

            AssignDomeOwnerTeam(state, user);

            bool prevEnabled = state.IsEnabled;
            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();
            if (key.Contains("active") || key.Contains("toggle") || key.Contains("power") || key.Contains("enable") || key.Contains("shield") || elementIndex == 0)
            {
                state.IsEnabled = newState;
                if (!state.IsEnabled)
                {
                    state.AimProjectElapsedSec = 0f;
                    state.AnchorLingerTimerSec = 0f;
                    state.LastAimAnchorTime = -999.0;
                    state.IsAimProjecting = false;
                    if (state.AppliedPressureBoost && state.OwnerCharacter != null)
                    {
                        SyncPressureProtectionForState(state.OwnerCharacter, state);
                    }
                }
            }

            if (state.IsEnabled != prevEnabled)
            {
                EmitAudioCue(
                    state,
                    "ActivateToggle",
                    user != null ? user.WorldPosition : item.WorldPosition,
                    volumeScale: 0.80f,
                    freqOverride: state.IsEnabled ? 1.06f : 0.86f);
            }

            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
        }

        public void HandleCustomInterfaceButton(Item item, CustomInterface.CustomInterfaceElement element, Character? user, int elementIndex)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || element == null) { return; }
            if (user != null && !ShieldControlDispatcher.CanCharacterControlItem(user, item)) { return; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }
            if (state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                (item.ParentInventory != null || (user != null && !ShieldControlDispatcher.CanCharacterControlDome(user, state))))
            {
                return;
            }

            AssignDomeOwnerTeam(state, user);

            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();
            bool isToggleBtn = key.Contains("toggle") || key.Contains("power") || key.Contains("active");
            bool isDischargeBtn = key.Contains("discharge") || key.Contains("pulse") || key.Contains("phase");
            if (isToggleBtn && !isDischargeBtn)
            {
                state.IsEnabled = !state.IsEnabled;
                if (!state.IsEnabled)
                {
                    state.AimProjectElapsedSec = 0f;
                    state.AnchorLingerTimerSec = 0f;
                    state.LastAimAnchorTime = -999.0;
                    state.IsAimProjecting = false;
                    if (state.AppliedPressureBoost && state.OwnerCharacter != null)
                    {
                        SyncPressureProtectionForState(state.OwnerCharacter, state);
                    }
                }
                SyncCustomInterfaceElementStates(state);
                EmitAudioCue(
                    state,
                    "ActivateToggle",
                    user != null ? user.WorldPosition : item.WorldPosition,
                    volumeScale: 0.80f,
                    freqOverride: state.IsEnabled ? 1.06f : 0.86f);
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
            else if (isDischargeBtn || (state.ShieldDef.PhaseDischargeRadiusPx > 0f && !isToggleBtn))
            {
                TryTriggerVanguardDischarge(user ?? state.OwnerCharacter, state);
            }
        }

        /// <summary>
        /// Handles Barotrauma-native diegetic UI control commands routed through <see cref="ShieldControlDispatcher"/>
        /// for all 7 personal shields and deployed Sanctuary Dome Projectors.
        /// </summary>
        private bool HandlePersonalControlRequest(Item item, ShieldControlOp op, float value, Character? actor)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || item.Removed || !float.IsFinite(value)) { return false; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return false; }
            if (state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                (item.ParentInventory != null || (actor != null && !ShieldControlDispatcher.CanCharacterControlDome(actor, state))))
            {
                return false;
            }

            AssignDomeOwnerTeam(state, actor);

            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                    bool nextEnabled = value >= 0.5f;
                    bool toggled = state.IsEnabled != nextEnabled;
                    state.IsEnabled = nextEnabled;
                    if (!state.IsEnabled)
                    {
                        state.AimProjectElapsedSec = 0f;
                        state.AnchorLingerTimerSec = 0f;
                        state.LastAimAnchorTime = -999.0;
                        state.IsAimProjecting = false;
                        if (state.AppliedPressureBoost && state.OwnerCharacter != null)
                        {
                            SyncPressureProtectionForState(state.OwnerCharacter, state);
                        }
                    }
                    SyncCustomInterfaceElementStates(state);
                    if (toggled)
                    {
                        EmitAudioCue(
                            state,
                            "ActivateToggle",
                            actor != null ? actor.WorldPosition : item.WorldPosition,
                            volumeScale: 0.80f,
                            freqOverride: state.IsEnabled ? 1.06f : 0.86f);
                    }
                    return true;

                case ShieldControlOp.TriggerPhaseDischarge:
                    if (value < 0.5f) { return false; }
                    return TryTriggerVanguardDischarge(actor ?? state.OwnerCharacter, state);

                case ShieldControlOp.SetDomeRadius:
                    if (state.ShieldDef.Category != ShieldCategory.DeployableDome) { return false; }
                    ShieldDefinitions.ResolveDomeRadiusBounds(state.ShieldDef, out float minR, out float maxR, out _);
                    state.DomeRadiusPx = Math.Clamp(value, minR, maxR);
                    SyncDomeTrigger(item, state, state.IsEnabled && state.IsOperational);
                    state.MarkDirty();
                    return true;

                default:
                    return false;
            }
        }

        private static void SyncCustomInterfaceElementStates(ShieldRuntimeState state)
        {
            var ci = state.Item?.GetComponent<CustomInterface>();
            if (ci?.customInterfaceElementList == null) { return; }

            for (int i = 0; i < ci.customInterfaceElementList.Count; i++)
            {
                var elem = ci.customInterfaceElementList[i];
                if (elem == null) { continue; }
                string key = $"{elem.Signal} {elem.Label}".ToLowerInvariant();
                if (i == 0 || key.Contains("toggle") || key.Contains("active"))
                {
                    elem.State = state.IsEnabled;
                }
            }
        }

        /// <summary>
        /// Handles <see cref="ConnectionPanel"/> input signals (<c>toggle</c>, <c>set_state</c>)
        /// for deployable personal items such as <c>sanctuary_dome_projector</c>.
        /// </summary>
        public void HandleDomeSignal(Item item, Signal signal, Connection connection)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || connection == null) { return; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || state.ShieldDef.Category != ShieldCategory.DeployableDome) { return; }

            string pin = connection.Name ?? string.Empty;
            string val = (signal.value ?? string.Empty).Trim();

            if (pin.Equals("toggle", StringComparison.OrdinalIgnoreCase))
            {
                if (ShieldManagerHelpers.IsTruthySignal(val))
                {
                    double now = Timing.TotalTime;
                    if (now - state.LastToggleSignalTime < DomeToggleSignalDebounceSec)
                    {
                        // Continuous truthy stream (lever/motion detector): stay latched until signal drops
                        state.LastToggleSignalTime = now;
                        return;
                    }
                    state.LastToggleSignalTime = now;
                    state.IsEnabled = !state.IsEnabled;
                    SyncCustomInterfaceElementStates(state);
                    state.MarkDirty();
                    EmitAudioCue(state, "ActivateToggle", item.WorldPosition, 0.80f, state.IsEnabled ? 1.06f : 0.86f);
                    ShieldEventHub.RaiseShieldStateChanged(state);
                }
                else
                {
                    // Falsy signal resets rising-edge latch immediately
                    state.LastToggleSignalTime = -999.0;
                }
            }
            else if (pin.Equals("set_state", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(val))
                {
                    bool next = ShieldManagerHelpers.IsTruthySignal(val);
                    if (state.IsEnabled != next)
                    {
                        state.IsEnabled = next;
                        SyncCustomInterfaceElementStates(state);
                        state.MarkDirty();
                        EmitAudioCue(state, "ActivateToggle", item.WorldPosition, 0.80f, state.IsEnabled ? 1.06f : 0.86f);
                        ShieldEventHub.RaiseShieldStateChanged(state);
                    }
                }
            }
        }

        private static void EnsureInitialTickBoxState(ShieldRuntimeState state)
        {
            if (state.UiInitialized || state.Item == null) { return; }
            state.UiInitialized = true;
            SyncCustomInterfaceElementStates(state);
        }

        // ---- Lookup & Helper Utilities ----

        public static ShieldRuntimeState? GetActiveDirectionalShield(Character character)
            => GetActiveDirectionalShieldCore(character, readOnly: false);

        public static ShieldRuntimeState? GetActiveDirectionalShieldReadOnly(Character character)
            => GetActiveDirectionalShieldCore(character, readOnly: true);

        private static ShieldRuntimeState? GetActiveDirectionalShieldCore(Character character, bool readOnly)
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            for (int i = 0; i < DirectionalSlots.Length; i++)
            {
                InvSlotType slot = DirectionalSlots[i];
                var item = inv.GetItemInLimbSlot(slot);
                if (readOnly)
                {
                    if (TryGetOperationalPersonalReadOnly(item, ShieldCategory.PersonalDirectional, out var st) &&
                        IsValidActiveEquipSlot(st.ShieldDef, slot) &&
                        CanAbsorbPersonalHit(st))
                    {
                        return st;
                    }
                }
                else if (TryGetOperationalDirectional(character!, item, slot, out var st))
                {
                    return st;
                }
            }

            return null;
        }

        private static bool IsStrongestActiveDirectionalForBearer(Character bearer, ShieldRuntimeState candidate)
        {
            var inv = bearer?.Inventory;
            if (inv == null || candidate == null) { return true; }

            ShieldRuntimeState? strongest = null;
            for (int i = 0; i < DirectionalSlots.Length; i++)
            {
                InvSlotType slot = DirectionalSlots[i];
                var item = inv.GetItemInLimbSlot(slot);
                if (!TryGetOperationalPersonalReadOnly(item, ShieldCategory.PersonalDirectional, out var st) ||
                    !IsValidActiveEquipSlot(st.ShieldDef, slot) ||
                    !CanAbsorbPersonalHit(st))
                {
                    continue;
                }
                if (IsStrongerDirectionalCandidate(st, strongest))
                {
                    strongest = st;
                }
            }

            return strongest == null || ReferenceEquals(strongest, candidate);
        }

        private static bool TryGetOperationalDirectional(Character character, Item? item, InvSlotType slot, out ShieldRuntimeState state)
        {
            state = null!;
            if (!TryGetOperationalPersonal(item, ShieldCategory.PersonalDirectional, out var st) ||
                !IsValidActiveEquipSlot(st.ShieldDef, slot))
            {
                return false;
            }

            if (st.ShieldDef.AutoActivateOnAim)
            {
                bool aimingNow = ShieldControlDispatcher.IsCharacterAiming(character);
                if (GetEffectiveProjectionRampUpSec(st.ShieldDef) > 0f)
                {
                    if (!aimingNow)
                    {
                        st.AimProjectElapsedSec = 0f;
                        if (st.IsAimProjecting)
                        {
                            st.IsAimProjecting = false;
                            st.MarkDirty();
                        }
                    }
                    else
                    {
                        bool ready = HasCompletedProjectionRampUp(st);
                        if (st.IsAimProjecting != ready)
                        {
                            st.IsAimProjecting = ready;
                            st.MarkDirty();
                        }
                    }
                }
                else if (st.IsAimProjecting != aimingNow)
                {
                    st.IsAimProjecting = aimingNow;
                    st.MarkDirty();
                }
            }

            if (!CanAbsorbPersonalHit(st))
            {
                return false;
            }

            state = st;
            return true;
        }

        public static ShieldRuntimeState? GetActive360Shield(Character character)
            => GetActive360ShieldCore(character, readOnly: false);

        public static ShieldRuntimeState? GetActive360ShieldReadOnly(Character character)
            => GetActive360ShieldCore(character, readOnly: true);

        private static ShieldRuntimeState? GetActive360ShieldCore(Character character, bool readOnly)
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            // Check higher-priority OuterClothes (Vanguard) first, then Bag (Helios)
            var outer = inv.GetItemInLimbSlot(InvSlotType.OuterClothes);
            if (TryGetOperationalPersonalCore(outer, ShieldCategory.Personal360, readOnly, out var st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.OuterClothes))
            {
                return st;
            }

            var bag = inv.GetItemInLimbSlot(InvSlotType.Bag);
            if (TryGetOperationalPersonalCore(bag, ShieldCategory.Personal360, readOnly, out st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.Bag))
            {
                return st;
            }

            return null;
        }

        private static bool TryGetOperationalPersonalReadOnly(Item? item, ShieldCategory category, out ShieldRuntimeState state)
            => TryGetOperationalPersonalCore(item, category, readOnly: true, out state);

        private static bool TryGetOperationalPersonal(Item? item, ShieldCategory category, out ShieldRuntimeState state)
            => TryGetOperationalPersonalCore(item, category, readOnly: false, out state);

        private static bool TryGetOperationalPersonalCore(Item? item, ShieldCategory category, bool readOnly, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            var st = (!readOnly && AegisShieldsMod.IsAuthoritative)
                ? ShieldStateStore.GetOrCreate(item)
                : (ShieldStateStore.TryGet(item, out var existing) ? existing : null);
            if (st == null || st.ShieldDef.Category != category || !st.IsOperational) { return false; }
            state = st;
            return true;
        }

        private static void CollectEquippedShield(
            Character character,
            InvSlotType slot,
            List<ShieldRuntimeState> allOut,
            List<ShieldRuntimeState> full360Out,
            List<ShieldRuntimeState> directionalOut)
        {
            var item = character.Inventory?.GetItemInLimbSlot(slot);
            if (item == null || item.Removed) { return; }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }

            // Avoid duplicates (e.g., 2H items occupying both hands)
            for (int i = 0; i < allOut.Count; i++)
            {
                if (ReferenceEquals(allOut[i], state)) { return; }
            }

            // Enforce strict valid active slot filtering (blocks Bag-stowed Aegis-IV, hand-carried 360° rigs,
            // uninstalled prosthetics in hands, and hand-carried Sanctuary Dome Projectors)
            if (!IsValidActiveEquipSlot(state.ShieldDef, slot))
            {
                return;
            }

            allOut.Add(state);
            if (state.ShieldDef.Category == ShieldCategory.Personal360)
            {
                full360Out.Add(state);
            }
            else if (state.ShieldDef.Category == ShieldCategory.PersonalDirectional)
            {
                directionalOut.Add(state);
            }
        }

        private static float GetCharacterAimAngleDeg(Character character)
        {
            Vector2 delta = character.CursorWorldPosition - character.WorldPosition;
            if (delta.LengthSquared() > 4f)
            {
                return ShieldMath.VectorToAngleDeg(delta);
            }
            return (character.AnimController != null && character.AnimController.Dir < 0f) ? 180f : 0f;
        }

        internal static bool IsBatteryCell(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.HasTag(TagMobileBattery) ||
                   (item.Prefab?.Identifier.Value.IndexOf("battery", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// Distinguishes Aegis shield status glow lights (<c>powerconsumption="0"</c>, <c>castshadows="false"</c>)
        /// from functional diving suit helmet headlamps (<c>powerconsumption="10"</c>, <c>castshadows="true"</c>)
        /// so shield light pulsing/shutoff never alters or disables a diver's headlamp.
        /// </summary>
        internal static bool IsShieldStatusLight(LightComponent? light) =>
            light != null && light.PowerConsumption <= 0.001f && !light.CastShadows;

        /// <summary>
        /// Applies shield-boosted pressure protection while operational and immediately clamps
        /// Barotrauma's monotonic <see cref="Character.pressureProtection"/> field back to the worn
        /// suit's base <see cref="Wearable.PressureProtection"/> on collapse, EMP, battery drain, or toggle OFF.
        /// Never touches <see cref="Character.IsImmuneToPressure"/> (Husk/gene/talent immunity).
        /// </summary>
        internal static void SyncPressureProtectionForState(Character? character, ShieldRuntimeState? state)
        {
            if (character == null || character.Removed || state == null || state.ShieldDef == null) { return; }

            var def = state.ShieldDef;
            if (def.EmergencyPressureProtectionMeters > 0f && state.IsOperational && state.LockoutTimer <= 0f)
            {
                character.PressureProtection = Math.Max(character.PressureProtection, def.EmergencyPressureProtectionMeters);
                state.AppliedPressureBoost = true;
            }
            else if (state.AppliedPressureBoost)
            {
                // Scan all worn clothing slots (OuterClothes, InnerClothes, Head, Bag, Headset); include state.Item
                // as extraWornItem when character.Inventory is null (headless unit-test mocks).
                Item? extraWorn = character.Inventory == null && state.Item != null && !state.Item.Removed
                    ? state.Item
                    : null;
                float baseWearableDepth = ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(character, extraWorn);
                character.pressureProtection = Math.Min(character.pressureProtection, baseWearableDepth);
                state.AppliedPressureBoost = false;
            }
        }

        private static bool IsDomeOnGridPower(ShieldRuntimeState state)
        {
            if (state?.ShieldDef == null || state.ShieldDef.Category != ShieldCategory.DeployableDome || state.Item == null)
            {
                return false;
            }
            var powered = SubmarineShieldManager.GetPrimaryPowered(state.Item);
            return powered?.powerIn?.Grid != null && powered.powerIn.Grid.Voltage >= 0.3f;
        }

        private static void HandleBatteryDepletedPowerDown(ShieldRuntimeState state, bool wasPowered, Vector2 worldPos)
        {
            state.HasPower = false;
            state.IsAimProjecting = false;
            state.AimProjectElapsedSec = 0f;
            state.AnchorLingerTimerSec = 0f;
            state.LastAimAnchorTime = -999.0;
            if (state.AppliedPressureBoost && state.OwnerCharacter != null)
            {
                SyncPressureProtectionForState(state.OwnerCharacter, state);
            }
            state.MarkDirty();

            if (!wasPowered || state.Item == null || state.Item.Removed) { return; }

            ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
            {
                ItemId = state.Item.ID,
                WorldPos = worldPos,
                IsEmp = false,
                IsSubmarine = false,
                IsDome = state.ShieldDef.Category == ShieldCategory.DeployableDome,
                ShieldColor = state.ShieldDef.LowColor
            });
            ShieldEventHub.RaiseShieldStateChanged(state);
        }

        /// <summary>
        /// Pure Fulgurium bonus gate: grants the Fulgurium HP/recharge bonus ONLY when the actively
        /// draining battery slot contains a non-empty <c>fulguriumbatterycell</c> AND the shield is
        /// NOT running on wired grid power.
        /// </summary>
        internal static bool IsActiveSlotFulgurium(Item? activeDrainingBattery, bool isGridPowered = false)
        {
            if (isGridPowered || activeDrainingBattery == null || activeDrainingBattery.Removed || activeDrainingBattery.Condition <= 0f)
            {
                return false;
            }
            return activeDrainingBattery.Prefab != null &&
                   activeDrainingBattery.Prefab.Identifier == IdFulguriumBattery;
        }

        internal static void InspectContainedBatteries(
            Item containerItem,
            out float totalCondition,
            out bool hasFulgurium,
            bool isGridPowered = false)
        {
            ShieldManagerHelpers.InspectContainedItems(
                containerItem,
                IsBatteryCellFilter,
                out totalCondition,
                out Item? activeBattery);
            hasFulgurium = IsActiveSlotFulgurium(activeBattery, isGridPowered);
        }

        private static readonly Func<Item?, bool> IsBatteryCellFilter = IsBatteryCell;

        private static float ConsumeContainedBatteryCondition(Item containerItem, float amount)
        {
            return ShieldManagerHelpers.ConsumeContainedItemCondition(
                containerItem,
                amount,
                IsBatteryCellFilter,
                BatterySnapZeroThreshold);
        }

        private static bool AnalyzeAfflictions(
            IEnumerable<Affliction>? afflictions,
            float damageMultiplier,
            float legacyStun,
            out float absorbableDamage,
            out bool hasEmp,
            out bool hasEnergy,
            out bool hasAnyAbsorbable,
            List<Affliction>? bypassedOut)
        {
            absorbableDamage = 0f;
            hasEmp = false;
            hasEnergy = false;
            hasAnyAbsorbable = false;

            if (afflictions != null)
            {
                foreach (var aff in afflictions)
                {
                    if (aff == null || aff.Strength <= 0f) { continue; }
                    string id = aff.Prefab != null ? aff.Prefab.Identifier.Value : (aff.Identifier.ToString() ?? string.Empty);
                    string affType = aff.Prefab != null ? (aff.Prefab.AfflictionType.ToString() ?? string.Empty) : string.Empty;
                    bool isBuff = aff.Prefab?.IsBuff ?? false;

                    if (ShieldDefinitions.IsEmpAffliction(id, affType))
                    {
                        hasEmp = true;
                        hasAnyAbsorbable = true;
                        absorbableDamage += aff.Strength * damageMultiplier * 0.5f;
                        continue;
                    }

                    if (ShieldDefinitions.IsBypassedAffliction(id, affType, isBuff))
                    {
                        bypassedOut?.Add(aff);
                        continue;
                    }

                    if (ShieldDefinitions.IsEnergyAffliction(id, affType))
                    {
                        hasEnergy = true;
                    }

                    hasAnyAbsorbable = true;
                    // Weight stun lightly when estimating raw shield HP damage so stun batons don't 1-shot shields unless EMP
                    float weight = string.Equals(id, "stun", StringComparison.OrdinalIgnoreCase) ? 4.0f : 1.0f;
                    absorbableDamage += aff.Strength * damageMultiplier * weight;
                }
            }

            // Account for legacy Attack.Stun / direct stun parameter even when no Affliction entries exist
            if (legacyStun > 0.001f)
            {
                hasAnyAbsorbable = true;
                absorbableDamage += legacyStun * 4.0f;
            }

            return hasAnyAbsorbable;
        }

        internal static bool IsEnergyAttacker(Character? attacker, Attack? attack = null)
        {
            if (attack?.SourceItem != null)
            {
                return ShieldDefinitions.IsEnergyWeaponItem(attack.SourceItem);
            }

            if (attacker == null) { return false; }

            string species = attacker.SpeciesName.ToString() ?? string.Empty;
            if (species.IndexOf("pentalith", StringComparison.OrdinalIgnoreCase) >= 0 ||
                species.IndexOf("fractalguardian", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return false;
        }

        private static LightComponent[] GetCachedStatusLights(Item item)
        {
            if (_statusLightsCache.TryGetValue(item, out var cached))
            {
                return cached;
            }

            List<LightComponent>? found = null;
            foreach (var light in item.GetComponents<LightComponent>())
            {
                if (IsShieldStatusLight(light))
                {
                    found ??= new List<LightComponent>(2);
                    found.Add(light);
                }
            }

            LightComponent[] arr = found != null ? found.ToArray() : Array.Empty<LightComponent>();
            _statusLightsCache.AddOrUpdate(item, arr);
            return arr;
        }

        private static void UpdateShieldLight(ShieldRuntimeState state, bool shouldBeOn)
        {
            // On clients (Singleplayer & MP Client), ShieldWorldRenderer.SyncClientShieldLights is the single
            // owner of LightComponent pulse/color so 60 Hz server ticks don't overwrite hit-flash/critical pulses.
            if (state.Item == null) { return; }

            LightComponent[] lights = GetCachedStatusLights(state.Item);
            if (lights.Length == 0) { return; }

            if (!shouldBeOn)
            {
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i].IsOn)
                    {
                        lights[i].IsOn = false;
                    }
                }
                return;
            }

#if CLIENT
            for (int i = 0; i < lights.Length; i++)
            {
                var light = lights[i];
                bool lightAllowed = light.Parent is not Wearable || light.ParentBody != null;
                if (!lightAllowed && light.IsOn)
                {
                    light.IsOn = false;
                }
            }
#else
            float pct = state.NormalizedCharge;
            Color lightColor = pct <= 0.25f ? state.ShieldDef.LowColor : state.ShieldDef.ShieldColor;
            float pulseFreq = pct <= 0.25f ? 4.0f : 0.6f;
            float pulseAmt = pct <= 0.25f ? 0.55f : 0.15f;

            for (int i = 0; i < lights.Length; i++)
            {
                var light = lights[i];
                bool lightAllowed = light.Parent is not Wearable || light.ParentBody != null;
                light.IsOn = lightAllowed;
                if (!lightAllowed) { continue; }

                light.LightColor = lightColor;
                light.PulseFrequency = pulseFreq;
                light.PulseAmount = pulseAmt;
            }
#endif
        }

        private static void SyncHudAfflictions(Character character, float activeShieldPct, float empLockoutSec, bool isAnchored)
        {
            var health = character.CharacterHealth;
            if (health == null) { return; }

            var mainLimb = character.AnimController?.MainLimb;
            SyncSingleAffliction(health, mainLimb, IdAfflictionActive, activeShieldPct);
            SyncSingleAffliction(health, mainLimb, IdAfflictionEmp, empLockoutSec > 0.1f ? Math.Clamp(empLockoutSec * 10f, 5f, 100f) : 0f);
            SyncSingleAffliction(health, mainLimb, IdAfflictionAnchored, isAnchored ? 100f : 0f);
        }

        private static void ClearHudAfflictions(Character character)
        {
            var health = character.CharacterHealth;
            if (health == null) { return; }

            if (health.GetAfflictionStrengthByIdentifier(IdAfflictionActive, true) > 0f)
            {
                health.ReduceAfflictionOnAllLimbs(IdAfflictionActive, 1000f);
            }
            if (health.GetAfflictionStrengthByIdentifier(IdAfflictionEmp, true) > 0f)
            {
                health.ReduceAfflictionOnAllLimbs(IdAfflictionEmp, 1000f);
            }
            if (health.GetAfflictionStrengthByIdentifier(IdAfflictionAnchored, true) > 0f)
            {
                health.ReduceAfflictionOnAllLimbs(IdAfflictionAnchored, 1000f);
            }
        }

        private static void SyncSingleAffliction(CharacterHealth health, Limb? mainLimb, Identifier id, float targetStrength)
        {
            if (targetStrength <= 0.1f)
            {
                if (health.GetAfflictionStrengthByIdentifier(id, true) > 0f)
                {
                    health.ReduceAfflictionOnAllLimbs(id, 1000f);
                }
                return;
            }

            var existing = health.GetAffliction(id, true);
            if (existing != null)
            {
                if (Math.Abs(existing.Strength - targetStrength) > 0.5f)
                {
                    existing.SetStrength(targetStrength);
                }
            }
            else if (AfflictionPrefab.Prefabs.TryGet(id, out var prefab) && prefab != null)
            {
                health.ApplyAffliction(mainLimb, prefab.Instantiate(targetStrength, null), false, false, true);
            }
        }

        private static void EmitStateChangedIfNeeded(ShieldRuntimeState state, double now)
        {
            if (!state.DirtyFlag) { return; }
            if (now - state.LastSyncTime < 0.10) { return; }

            var extras = _syncExtrasCache.GetOrCreateValue(state);
            ushort flags = state.PackStateFlags();
            bool hpChanged = Math.Abs(state.CurrentHp - state.LastSyncedHp) >= 0.5f;
            bool maxHpChanged = Math.Abs(state.MaxHp - extras.LastSyncedMaxHp) >= 0.5f;
            bool phaseChanged = state.ShieldDef.PhaseDischargeRadiusPx > 0f &&
                                Math.Abs(state.PhaseCharge - extras.LastSyncedPhaseCharge) >= 0.5f;
            bool flagsChanged = flags != state.LastSyncedFlags;
            bool radiusChanged = state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                                 Math.Abs(state.DomeRadiusPx - state.LastSyncedDomeRadius) >= 0.5f;
            bool angleChanged = state.ShieldDef.Category == ShieldCategory.PersonalDirectional &&
                                state.IsAimProjecting &&
                                Math.Abs(ShieldMath.DeltaAngleDeg(state.FacingAngleDeg, state.LastSyncedFacingAngleDeg)) >= 3.0f;
            bool powerChanged = state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                                Math.Abs(state.LivePowerDemandKw - state.LastSyncedPowerKw) >= 1.0f;

            if (hpChanged || maxHpChanged || phaseChanged || flagsChanged || radiusChanged || angleChanged || powerChanged)
            {
                state.LastSyncedHp = state.CurrentHp;
                extras.LastSyncedMaxHp = state.MaxHp;
                extras.LastSyncedPhaseCharge = state.PhaseCharge;
                state.LastSyncedFlags = flags;
                state.LastSyncedDomeRadius = state.DomeRadiusPx;
                state.LastSyncedFacingAngleDeg = state.FacingAngleDeg;
                state.LastSyncedPowerKw = state.LivePowerDemandKw;
                state.LastSyncTime = now;
                state.DirtyFlag = false;
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
            else
            {
                state.DirtyFlag = false;
            }
        }

        internal static string ResolveNotifyText(string key, string englishFallback)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    LocalizedString loc = TextManager.Get(key).Fallback(englishFallback);
                    string resolved = loc?.Value ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(resolved))
                    {
                        return resolved;
                    }
                }
            }
            catch
            {
                // Headless runner fallback when TextManager tables are not initialized
            }
            return englishFallback;
        }

        private static Color ResolveSinglePlayerNotifyColor()
        {
#if CLIENT
            try
            {
                var styled = GUIStyle.Orange;
                if (styled != null && styled.Value.A > 0)
                {
                    return styled.Value;
                }
            }
            catch
            {
                // Headless runner fallback when GUIStyle is not initialized
            }
#endif
            return DefaultNotifyAmberColor;
        }

        /// <summary>
        /// Constructs an opaque amber system alert <see cref="ChatMessage"/> (<see cref="ChatMessageType.Server"/>,
        /// <c>Sender == null</c>, <c>Color.A == 255</c>) for Singleplayer delivery via
        /// <c>CrewManager.AddSinglePlayerChatMessage(ChatMessage)</c>.
        /// Avoids Barotrauma's <see cref="ChatMessageType.ServerMessageBoxInGame"/> Singleplayer trap where
        /// <c>ChatMessage.MessageColor[11]</c> is unassigned <c>RGBA(0,0,0,0)</c> (rendering an empty box).
        /// </summary>
        internal static ChatMessage BuildSinglePlayerNotifyMessage(string header, string text)
        {
            string safeHeader = string.IsNullOrWhiteSpace(header) ? "Aegis Shield System" : header;
            string safeText = text ?? string.Empty;
            Color amber = ResolveSinglePlayerNotifyColor();
            return ChatMessage.Create(
                senderName: safeHeader,
                text: safeText,
                type: ChatMessageType.Server,
                sender: null,
                client: null,
                changeType: PlayerConnectionChangeType.None,
                textColor: amber);
        }

        private static void NotifyPlayer(Character character, string textKey, string fallbackMessage)
        {
            try
            {
                string message = ResolveNotifyText(textKey, fallbackMessage);
#if SERVER
                var server = GameMain.Server;
                var clients = server?.ConnectedClients;
                if (server != null && clients != null)
                {
                    Client? ownerClient = null;
                    for (int i = 0; i < clients.Count; i++)
                    {
                        var cl = clients[i];
                        if (cl != null && ReferenceEquals(cl.Character, character))
                        {
                            ownerClient = cl;
                            break;
                        }
                    }
                    if (ownerClient != null)
                    {
                        server.SendDirectChatMessage(message, ownerClient, ChatMessageType.ServerMessageBoxInGame);
                    }
                }
#endif
#if CLIENT
                if (GameMain.IsSingleplayer && ReferenceEquals(Character.Controlled, character))
                {
                    string header = ResolveNotifyText(LocNotifyHeader, "Aegis Shield System");
                    ChatMessage chatMsg = BuildSinglePlayerNotifyMessage(header, message);
                    GameMain.GameSession?.CrewManager?.AddSinglePlayerChatMessage(chatMsg);
                }
#endif
            }
            catch
            {
                // Non-critical HUD notification
            }
        }
    }
}

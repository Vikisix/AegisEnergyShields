using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma.Items.Components;

namespace AegisEnergyShields
{
    /// <summary>
    /// Thread-local reentrant suppression guard marking Aegis's own internal item condition and
    /// capacitor charge writes (shield wear, back-EMF surge, battery/fuel drain, explosion pre-evaluation)
    /// so <c>ItemSetConditionPrefix</c> and <c>PowerContainerSetChargePrefix</c> never suppress or scale
    /// Aegis's own mutations while an <see cref="ExplosionContextScope"/> is active.
    /// </summary>
    public readonly struct InternalConditionMutationScope : IDisposable
    {
        [ThreadStatic]
        private static int _depth;

        private readonly bool _active;

        private InternalConditionMutationScope(bool active)
        {
            _active = active;
        }

        /// <summary>True while the current thread is executing an internal Aegis condition/charge write.</summary>
        public static bool IsSuppressed => _depth > 0;

        /// <summary>Enters a nested suppression scope. Always pair with a <c>using</c> block.</summary>
        public static InternalConditionMutationScope Enter()
        {
            _depth++;
            return new InternalConditionMutationScope(true);
        }

        public void Dispose()
        {
            if (_active && _depth > 0)
            {
                _depth--;
            }
        }
    }

    /// <summary>
    /// Shared zero-allocation rim-repulsion cadence, per-pair contact cooldown, VFX throttle,
    /// periodic stale-entry pruning, and anti-creep drag scaling state machine shared across
    /// <see cref="SubmarineShieldManager"/> and <see cref="PersonalShieldManager"/>.
    /// </summary>
    public sealed class RimRepulsionTracker
    {
        private readonly float _stepIntervalSec;
        private readonly float _maxStepDtSec;
        private readonly double _contactCooldownSec;
        private readonly double _vfxCooldownSec;
        private readonly double _pruneIntervalSec;
        private readonly double _contactStaleAgeSec;
        private readonly double _vfxStaleAgeSec;

        private float _accumSec;
        private double _lastPruneTime;
        private readonly Dictionary<uint, double> _contactLastTime = new Dictionary<uint, double>(16);
        private readonly Dictionary<ushort, double> _vfxLastTime = new Dictionary<ushort, double>(8);
        private readonly List<uint> _staleContactKeys = new List<uint>(16);
        private readonly List<ushort> _staleVfxKeys = new List<ushort>(8);

        public RimRepulsionTracker(
            float stepIntervalSec = 0.05f,
            float maxStepDtSec = 0.15f,
            double contactCooldownSec = 0.40,
            double vfxCooldownSec = 0.25,
            double pruneIntervalSec = 5.0,
            double contactStaleAgeSec = 5.0,
            double vfxStaleAgeSec = 5.0)
        {
            _stepIntervalSec = float.IsFinite(stepIntervalSec) && stepIntervalSec > 0f ? stepIntervalSec : 0.05f;
            _maxStepDtSec = float.IsFinite(maxStepDtSec) && maxStepDtSec >= _stepIntervalSec ? maxStepDtSec : Math.Max(_stepIntervalSec, 0.15f);
            _contactCooldownSec = double.IsFinite(contactCooldownSec) && contactCooldownSec >= 0.0 ? contactCooldownSec : 0.40;
            _vfxCooldownSec = double.IsFinite(vfxCooldownSec) && vfxCooldownSec >= 0.0 ? vfxCooldownSec : 0.25;
            _pruneIntervalSec = double.IsFinite(pruneIntervalSec) && pruneIntervalSec > 0.0 ? pruneIntervalSec : 5.0;
            _contactStaleAgeSec = double.IsFinite(contactStaleAgeSec) && contactStaleAgeSec > 0.0 ? contactStaleAgeSec : 5.0;
            _vfxStaleAgeSec = double.IsFinite(vfxStaleAgeSec) && vfxStaleAgeSec > 0.0 ? vfxStaleAgeSec : 5.0;
        }

        public int TrackedContactCount => _contactLastTime.Count;
        public int TrackedVfxCount => _vfxLastTime.Count;

        public static uint MakePairKey(ushort shieldItemId, ushort characterId)
            => ((uint)shieldItemId << 16) | characterId;

        /// <summary>
        /// Accumulates <paramref name="dt"/> against the configured step interval (default 20 Hz / 0.05 s),
        /// runs lazy zero-alloc stale pruning when due, and returns <c>true</c> with bounded <paramref name="stepDt"/>
        /// when a repulsion step should execute.
        /// </summary>
        public bool TryAdvanceStep(float dt, double now, out float stepDt)
        {
            if (!float.IsFinite(dt) || dt <= 0f)
            {
                stepDt = 0f;
                return false;
            }

            _accumSec += dt;
            if (_accumSec < _stepIntervalSec)
            {
                stepDt = 0f;
                return false;
            }

            stepDt = Math.Min(_accumSec, _maxStepDtSec);
            _accumSec = 0f;
            PruneIfDue(now);
            return true;
        }

        /// <summary>
        /// Lazily prunes both stale contact-cooldown pairs and stale VFX throttle timestamps
        /// with zero heap allocations.
        /// </summary>
        public void PruneIfDue(double now)
        {
            if (!double.IsFinite(now)) { return; }
            if (now >= _lastPruneTime && (now - _lastPruneTime) < _pruneIntervalSec)
            {
                return;
            }

            _lastPruneTime = now;

            if (_contactLastTime.Count > 0)
            {
                _staleContactKeys.Clear();
                foreach (var kvp in _contactLastTime)
                {
                    if (now < kvp.Value || (now - kvp.Value) > _contactStaleAgeSec)
                    {
                        _staleContactKeys.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < _staleContactKeys.Count; i++)
                {
                    _contactLastTime.Remove(_staleContactKeys[i]);
                }
                _staleContactKeys.Clear();
            }

            if (_vfxLastTime.Count > 0)
            {
                _staleVfxKeys.Clear();
                foreach (var kvp in _vfxLastTime)
                {
                    if (now < kvp.Value || (now - kvp.Value) > _vfxStaleAgeSec)
                    {
                        _staleVfxKeys.Add(kvp.Key);
                    }
                }
                for (int i = 0; i < _staleVfxKeys.Count; i++)
                {
                    _vfxLastTime.Remove(_staleVfxKeys[i]);
                }
                _staleVfxKeys.Clear();
            }
        }

        public bool IsContactCooldownElapsed(ushort shieldItemId, ushort characterId, double now)
        {
            uint pairKey = MakePairKey(shieldItemId, characterId);
            return !_contactLastTime.TryGetValue(pairKey, out double lastTime) ||
                   now < lastTime ||
                   (now - lastTime) >= _contactCooldownSec;
        }

        public void MarkContact(ushort shieldItemId, ushort characterId, double now)
        {
            if (!double.IsFinite(now)) { return; }
            _contactLastTime[MakePairKey(shieldItemId, characterId)] = now;
        }

        public bool TryConsumeContactCooldown(ushort shieldItemId, ushort characterId, double now)
        {
            if (!IsContactCooldownElapsed(shieldItemId, characterId, now))
            {
                return false;
            }
            MarkContact(shieldItemId, characterId, now);
            return true;
        }

        public bool CanEmitVfx(ushort shieldItemId, double now)
        {
            return !_vfxLastTime.TryGetValue(shieldItemId, out double lastTime) ||
                   now < lastTime ||
                   (now - lastTime) >= _vfxCooldownSec;
        }

        public void MarkVfxEmitted(ushort shieldItemId, double now)
        {
            if (!double.IsFinite(now)) { return; }
            _vfxLastTime[shieldItemId] = now;
        }

        /// <summary>
        /// Computes continuous anti-creep drag scaling applied between full bounce/drain ticks.
        /// </summary>
        public static float ComputeAntiCreepScale(
            float stepDt,
            float baseScale = 0.25f,
            float minScale = 0.12f,
            float maxScale = 0.40f)
        {
            if (!float.IsFinite(stepDt) || stepDt <= 0f) { return minScale; }
            float lo = float.IsFinite(minScale) ? Math.Max(0f, minScale) : 0.12f;
            float hi = float.IsFinite(maxScale) ? Math.Max(lo, maxScale) : Math.Max(lo, 0.40f);
            float b = float.IsFinite(baseScale) ? Math.Max(0f, baseScale) : 0.25f;
            return Math.Clamp(b * stepDt * 15f, lo, hi);
        }

        public void Clear()
        {
            _accumSec = 0f;
            _lastPruneTime = 0.0;
            _contactLastTime.Clear();
            _vfxLastTime.Clear();
            _staleContactKeys.Clear();
            _staleVfxKeys.Clear();
        }
    }

    /// <summary>
    /// Shared zero-allocation utility helpers used across <see cref="SubmarineShieldManager"/>,
    /// <see cref="PersonalShieldManager"/>, <see cref="ProstheticWeaponManager"/>, Harmony patches,
    /// and client/server networking.
    /// </summary>
    public static class ShieldManagerHelpers
    {
        private static readonly string[] IntStringTable = BuildIntStringTable(360);

        private static readonly InvSlotType[] WearablePressureSlots =
        {
            InvSlotType.OuterClothes,
            InvSlotType.InnerClothes,
            InvSlotType.Head,
            InvSlotType.Bag,
            InvSlotType.Headset
        };

        private static string[] BuildIntStringTable(int maxInclusive)
        {
            var table = new string[maxInclusive + 1];
            for (int i = 0; i <= maxInclusive; i++)
            {
                table[i] = i.ToString(CultureInfo.InvariantCulture);
            }
            return table;
        }

        // ---- Canonical Team & Hostility Helpers ----

        /// <summary>
        /// Resolves the effective faction team for a submarine/outpost shield.
        /// Neutral structures such as Beacon Stations (<see cref="CharacterTeamType.None"/>)
        /// fall back to the shield's explicit <see cref="ShieldRuntimeState.OwnerTeam"/> (or <see cref="CharacterTeamType.Team1"/>)
        /// so crew who bolt shields onto a Beacon Station are never treated as hostiles by their own shield rim.
        /// </summary>
        public static CharacterTeamType ResolveEffectiveSubmarineShieldTeam(
            Submarine? sub,
            ShieldRuntimeState? state = null)
        {
            if (sub != null && sub.TeamID != CharacterTeamType.None)
            {
                return sub.TeamID;
            }
            if (state != null && state.HasExplicitOwnerTeam && state.OwnerTeam != CharacterTeamType.None)
            {
                return state.OwnerTeam;
            }
            return CharacterTeamType.Team1;
        }

        /// <summary>
        /// Returns <c>true</c> if two non-<c>None</c> teams are mutually friendly under Barotrauma's
        /// canonical <see cref="Character.IsOnFriendlyTeam(CharacterTeamType, CharacterTeamType)"/> rules
        /// (symmetric for <c>Team1 &lt;-&gt; FriendlyNPC</c>).
        /// </summary>
        public static bool IsTeamFriendlyToTeam(CharacterTeamType teamA, CharacterTeamType teamB)
        {
            if (teamA == CharacterTeamType.None || teamB == CharacterTeamType.None) { return false; }
            return Character.IsOnFriendlyTeam(teamA, teamB);
        }

        /// <summary>
        /// Canonical friendliness check honoring <see cref="Character.IsOnFriendlyTeam(CharacterTeamType, CharacterTeamType)"/>
        /// symmetrically while treating <see cref="Character.IsFriendlyNPCTurnedHostile"/> outpost guards as non-friendly.
        /// </summary>
        public static bool IsCharacterFriendlyToTeam(Character? target, CharacterTeamType team)
        {
            if (target == null || target.Removed) { return false; }
            if (team == CharacterTeamType.None || target.TeamID == CharacterTeamType.None) { return false; }
            return Character.IsOnFriendlyTeam(target.TeamID, team) && !target.IsFriendlyNPCTurnedHostile;
        }

        /// <summary>
        /// Canonical friendliness check relative to a shield/weapon <paramref name="bearer"/>,
        /// handling self, same-team/allied NPCs, hostile-turned outpost guards, and optional
        /// unmanned submarine fallback (<paramref name="targetSub"/>) when <paramref name="target"/> is null.
        /// </summary>
        public static bool IsCharacterFriendlyToBearer(
            Character? bearer,
            Character? target,
            Submarine? targetSub = null)
        {
            if (bearer == null || bearer.Removed) { return false; }

            if (target != null)
            {
                if (ReferenceEquals(bearer, target)) { return true; }
                if (target.Removed) { return false; }

                if (!bearer.IsFriendlyNPCTurnedHostile)
                {
                    return IsCharacterFriendlyToTeam(target, bearer.TeamID);
                }

                // A hostile-turned outpost guard is only allied with other hostile guards of its own team.
                return target.IsFriendlyNPCTurnedHostile &&
                       bearer.TeamID != CharacterTeamType.None &&
                       target.TeamID == bearer.TeamID;
            }

            if (targetSub != null && !targetSub.Removed && !bearer.IsFriendlyNPCTurnedHostile)
            {
                return IsTeamFriendlyToTeam(targetSub.TeamID, bearer.TeamID);
            }

            return false;
        }

        /// <summary>
        /// Returns <c>true</c> when <paramref name="target"/> is a living, conscious, non-incapacitated
        /// hostile target relative to <paramref name="team"/> (friendly crew, bots, and peaceful allied
        /// NPCs return <c>false</c>; monsters, pirates, and hostile-turned outpost guards return <c>true</c>).
        /// </summary>
        public static bool IsCharacterHostileToTeam(Character? target, CharacterTeamType team)
        {
            if (target == null || target.Removed || target.IsDead) { return false; }
            if (target.CharacterHealth != null && (target.IsUnconscious || target.IsIncapacitated))
            {
                return false;
            }
            return !IsCharacterFriendlyToTeam(target, team);
        }

        // ---- Contained Battery / Fuel Condition Helpers ----

        /// <summary>
        /// Pure post-drain condition computation snapping residual sub-threshold charge (&lt;= threshold)
        /// cleanly to <c>0f</c> so Barotrauma fires <c>OnItemBroken</c> and instant multiplayer sync.
        /// </summary>
        public static float ComputePostDrainCondition(
            float currentCondition,
            float drainAmount,
            float snapZeroThreshold = 0.01f)
        {
            if (!float.IsFinite(currentCondition) || currentCondition <= 0f) { return 0f; }
            if (!float.IsFinite(drainAmount) || drainAmount <= 0f) { return currentCondition; }
            float threshold = float.IsFinite(snapZeroThreshold) ? Math.Max(0f, snapZeroThreshold) : 0.01f;
            float next = currentCondition - drainAmount;
            return next <= threshold ? 0f : next;
        }

        /// <summary>
        /// Inspects contained items in <paramref name="containerItem"/>'s <c>OwnInventory</c> matching
        /// <paramref name="itemFilter"/> in the exact slot priority order used by <see cref="ConsumeContainedItemCondition"/>:
        /// sums <paramref name="totalCondition"/> across all matching non-empty items and outputs
        /// <paramref name="activeDrainingItem"/> (the first non-empty matching slot that will actually drain next).
        /// </summary>
        public static void InspectContainedItems(
            Item? containerItem,
            Func<Item?, bool> itemFilter,
            out float totalCondition,
            out Item? activeDrainingItem)
        {
            totalCondition = 0f;
            activeDrainingItem = null;
            var ownInv = containerItem?.OwnInventory;
            if (ownInv == null || itemFilter == null) { return; }

            int capacity = ownInv.Capacity;
            for (int i = 0; i < capacity; i++)
            {
                Item? contained = ownInv.GetItemAt(i);
                if (contained == null || contained.Removed || contained.Condition <= 0f || !itemFilter(contained))
                {
                    continue;
                }

                if (activeDrainingItem == null)
                {
                    activeDrainingItem = contained;
                }
                totalCondition += contained.Condition;
            }
        }

        /// <summary>
        /// Drains up to <paramref name="amount"/> condition across matching items in
        /// <paramref name="containerItem"/>'s <c>OwnInventory</c> inside an
        /// <see cref="InternalConditionMutationScope"/> so explosion prefixes never block Aegis's own drain.
        /// Returns the remaining total condition across all matching items.
        /// </summary>
        public static float ConsumeContainedItemCondition(
            Item? containerItem,
            float amount,
            Func<Item?, bool> itemFilter,
            float snapZeroThreshold = 0.01f)
        {
            var ownInv = containerItem?.OwnInventory;
            if (ownInv == null || itemFilter == null) { return 0f; }

            float remaining = float.IsFinite(amount) ? Math.Max(0f, amount) : 0f;
            float totalLeft = 0f;
            int capacity = ownInv.Capacity;

            using (InternalConditionMutationScope.Enter())
            {
                for (int i = 0; i < capacity; i++)
                {
                    Item? contained = ownInv.GetItemAt(i);
                    if (contained == null || contained.Removed || contained.Condition <= 0f || !itemFilter(contained))
                    {
                        continue;
                    }

                    if (remaining > 0f)
                    {
                        float current = contained.Condition;
                        float take = Math.Min(current, remaining);
                        contained.Condition = ComputePostDrainCondition(current, take, snapZeroThreshold);
                        remaining = Math.Max(0f, remaining - take);
                    }

                    if (contained.Condition > 0f)
                    {
                        totalLeft += contained.Condition;
                    }
                }
            }

            return totalLeft;
        }

        // ---- Circuit Signal, Mount & Pressure Protection Helpers ----

        /// <summary>
        /// Evaluates a Barotrauma circuit signal string as truthy/falsy while safely rejecting
        /// <c>"0"</c>, <c>"false"</c>, whitespace, and non-finite numeric strings (<c>"NaN"</c>, <c>"Infinity"</c>).
        /// </summary>
        public static bool IsTruthySignal(string? val)
        {
            if (string.IsNullOrWhiteSpace(val)) { return false; }
            ReadOnlySpan<char> trimmed = val.AsSpan().Trim();
            if (trimmed.Equals("0", StringComparison.Ordinal) ||
                trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float num))
            {
                return float.IsFinite(num) && MathF.Abs(num) > 0.001f;
            }
            return true;
        }

        /// <summary>
        /// Returns <c>true</c> when <paramref name="item"/> is installed in the world (not removed,
        /// not inside an inventory/crate, and not an unattached <see cref="Holdable"/> spare).
        /// </summary>
        public static bool IsItemMounted(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (item.ParentInventory != null) { return false; }
            var holdable = item.GetComponent<Holdable>();
            if (holdable != null && holdable.Attachable && !holdable.Attached)
            {
                return false;
            }
            return true;
        }

        /// <summary>Zero-allocation string lookup for integer bearing signals in <c>[0, 360]</c>.</summary>
        public static string FormatAngleIntString(int angleDeg)
        {
            if ((uint)angleDeg <= 360u) { return IntStringTable[angleDeg]; }
            int norm = angleDeg % 360;
            if (norm < 0) { norm += 360; }
            return IntStringTable[norm];
        }

        /// <summary>Zero-allocation string lookup for floating-point bearing signals rounded into <c>[0, 359]</c>.</summary>
        public static string FormatAngleIntString(float angleDeg)
        {
            if (!float.IsFinite(angleDeg)) { return IntStringTable[0]; }
            int rounded = (int)MathF.Round(ShieldMath.NormalizeAngleDeg(angleDeg));
            if (rounded >= 360) { rounded = 0; }
            return IntStringTable[Math.Clamp(rounded, 0, 360)];
        }

        /// <summary>Zero-allocation string lookup for integer percentage signals clamped to <c>[0, 100]</c>.</summary>
        public static string FormatPctIntString(int pct)
        {
            return IntStringTable[Math.Clamp(pct, 0, 100)];
        }

        /// <summary>Formats a non-negative electrical power load in kW as an invariant integer string (zero-alloc for 0..360).</summary>
        public static string FormatKwIntString(float kw)
        {
            if (!float.IsFinite(kw) || kw <= 0.5f) { return IntStringTable[0]; }
            int rounded = (int)MathF.Round(Math.Clamp(kw, 0f, 1_000_000f));
            if ((uint)rounded <= 360u) { return IntStringTable[rounded]; }
            return rounded.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Zero-allocation string lookup for floating-point percentage signals clamped to <c>[0, 100]</c>.</summary>
        public static string FormatPctIntString(float pct)
        {
            if (!float.IsFinite(pct)) { return IntStringTable[0]; }
            int rounded = (int)MathF.Round(Math.Clamp(pct, 0f, 100f));
            return IntStringTable[Math.Clamp(rounded, 0, 100)];
        }

        /// <summary>
        /// Scans all worn clothing/gear slots on <paramref name="character"/> (<c>OuterClothes</c>,
        /// <c>InnerClothes</c>, <c>Head</c>, <c>Bag</c>, <c>Headset</c>) for the maximum finite
        /// <see cref="Wearable.PressureProtection"/> value. Optionally includes <paramref name="extraWornItem"/>
        /// when the caller knows that item is currently worn (e.g. headless unit-test mocks without an inventory).
        /// </summary>
        public static float GetEquippedWearableBasePressureProtection(
            Character? character,
            Item? extraWornItem = null)
        {
            float maxDepth = 0f;

            var inv = character != null && !character.Removed ? character.Inventory : null;
            if (inv != null)
            {
                for (int i = 0; i < WearablePressureSlots.Length; i++)
                {
                    Item? slotItem = inv.GetItemInLimbSlot(WearablePressureSlots[i]);
                    if (slotItem == null || slotItem.Removed) { continue; }
                    var wearable = slotItem.GetComponent<Wearable>();
                    if (wearable != null && float.IsFinite(wearable.PressureProtection) && wearable.PressureProtection > maxDepth)
                    {
                        maxDepth = wearable.PressureProtection;
                    }
                }
            }

            if (extraWornItem != null && !extraWornItem.Removed)
            {
                var extraWearable = extraWornItem.GetComponent<Wearable>();
                if (extraWearable != null && float.IsFinite(extraWearable.PressureProtection) && extraWearable.PressureProtection > maxDepth)
                {
                    maxDepth = extraWearable.PressureProtection;
                }
            }

            return maxDepth;
        }
    }
}

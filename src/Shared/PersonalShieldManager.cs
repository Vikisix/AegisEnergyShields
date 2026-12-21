using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Server-authoritative manager for all 5 personal energy shields:
    /// Aegis-IV Directional Buckler, Helios-360 Containment Belt, Sanctuary Dome Projector,
    /// Vanguard Phase-Capacitor Harness, and Aegis-Link Cybernetic Shield Arm.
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
        private static readonly Identifier TagMobileBattery = new Identifier("mobilebattery");
        private static readonly Identifier IdFulguriumBattery = new Identifier("fulguriumbatterycell");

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

        private const float DomeRimTickIntervalSec = 0.05f; // 20 Hz rim repulsion pass
        private const double DomeRimContactCooldownSec = 0.40;
        private const double DomeRimVfxThrottleSec = 0.20; // max 5/s per dome
        private const double DomeRimPruneIntervalSec = 5.0;

        private double _lastWorldScanTime = -999.0;
        private double _lastHudAfflictionSyncTime = -999.0;
        private float _domeRimAccum;
        private double _lastDomeRimPruneTime = -999.0;

        // Reusable scratch buffers to keep per-tick GC minimal
        private readonly List<ShieldRuntimeState> _scratch360 = new List<ShieldRuntimeState>(4);
        private readonly List<ShieldRuntimeState> _scratchEquipped = new List<ShieldRuntimeState>(4);
        private readonly HashSet<ShieldRuntimeState> _visitedPersonalTick = new HashSet<ShieldRuntimeState>();
        private readonly List<Affliction> _scratchBypassed = new List<Affliction>(4);
        private readonly Dictionary<uint, double> _domeRimContactCooldowns = new Dictionary<uint, double>();
        private readonly Dictionary<ushort, double> _domeRimVfxLastTime = new Dictionary<ushort, double>();
        private readonly List<uint> _scratchExpiredRimKeys = new List<uint>(16);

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

        public void Stop()
        {
            ShieldEventHub.OnServerTick -= TickServer;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;
            ShieldControlDispatcher.OnPersonalControlRequested -= HandlePersonalControlRequest;
            ResetDomeRimCaches();
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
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
            _domeRimAccum = 0f;
            _lastDomeRimPruneTime = -999.0;
            _domeRimContactCooldowns.Clear();
            _domeRimVfxLastTime.Clear();
            _scratchExpiredRimKeys.Clear();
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
        /// Requires operational state AND active right-click aiming (<see cref="ShieldRuntimeState.IsAimProjecting"/>)
        /// for <c>AutoActivateOnAim</c> directional shields (<c>aegis_directional_shield</c>, <c>aegis_prosthetic_arm</c>).
        /// </summary>
        public static bool CanAbsorbPersonalHit(ShieldRuntimeState? state)
        {
            if (state == null || state.ShieldDef == null) { return false; }
            if (!state.IsEnabled ||
                state.IsInterferenceDisabled ||
                !state.HasPower ||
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
            return true;
        }

        internal const float AegisBashBatteryCost = 4.0f;
        internal const float VanguardDischargeBatteryCost = 12.0f;
        internal const float BatterySnapZeroThreshold = 0.01f;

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
            if (!float.IsFinite(currentCondition) || currentCondition <= 0f) { return 0f; }
            if (!float.IsFinite(drainAmount) || drainAmount <= 0f) { return currentCondition; }
            float next = currentCondition - drainAmount;
            return next <= BatterySnapZeroThreshold ? 0f : next;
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
            if (state.ShieldDef.AutoActivateOnAim && !isAiming) { return false; }
            return true;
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

            NotifyPlayer(character, "Only one Aegis-Link Cybernetic Shield Arm can be installed at a time.");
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

        private static void AssignDomeOwnerTeam(ShieldRuntimeState state, Character? actor)
        {
            if (state.ShieldDef.Category != ShieldCategory.DeployableDome || actor == null) { return; }
            if (actor.TeamID == CharacterTeamType.Team1 || actor.TeamID == CharacterTeamType.Team2)
            {
                if (!state.HasExplicitOwnerTeam || state.OwnerTeam != actor.TeamID)
                {
                    state.OwnerTeam = actor.TeamID;
                    state.HasExplicitOwnerTeam = true;
                }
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

            // 2. Update deployed Sanctuary Dome Projectors in the world
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome == null || dome.Item == null || dome.Item.Removed) { continue; }
                UpdateSanctuaryDome(dome, dt, now);
            }

            // 2b. 20 Hz strict anti-cheese rim repulsion pass for operational Sanctuary Domes
            _domeRimAccum += dt;
            if (_domeRimAccum >= DomeRimTickIntervalSec)
            {
                _domeRimAccum = 0f;
                TickSanctuaryDomeRimRepulsion(now);
            }
        }

        private static void TickUnequippedPersonalShield(ShieldRuntimeState state, float dt, double now)
        {
            var prevOwner = state.OwnerCharacter;
            if (state.AppliedPressureBoost)
            {
                if (prevOwner != null && !prevOwner.Removed)
                {
                    float targetDepth = 0f;
                    var currentOuter = prevOwner.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
                    if (currentOuter != null && !currentOuter.Removed)
                    {
                        var wearable = currentOuter.GetComponent<Wearable>();
                        if (wearable != null && float.IsFinite(wearable.PressureProtection))
                        {
                            targetDepth = Math.Max(0f, wearable.PressureProtection);
                        }
                        if (ShieldStateStore.TryGet(currentOuter, out var currentState) &&
                            currentState?.ShieldDef != null &&
                            currentState.ShieldDef.EmergencyPressureProtectionMeters > 0f &&
                            currentState.IsOperational &&
                            currentState.LockoutTimer <= 0f)
                        {
                            targetDepth = Math.Max(targetDepth, currentState.ShieldDef.EmergencyPressureProtectionMeters);
                        }
                    }
                    prevOwner.pressureProtection = Math.Min(prevOwner.pressureProtection, targetDepth);
                }
                state.AppliedPressureBoost = false;
            }

            bool changed = state.HasPower || state.IsAimProjecting || state.IsInterferenceDisabled;
            state.OwnerCharacter = null;
            state.HasPower = false;
            state.IsAimProjecting = false;
            state.IsInterferenceDisabled = false;
            state.NotifiedInterference = false;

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

            CollectEquippedShield(character, InvSlotType.LeftHand, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.RightHand, _scratchEquipped, _scratch360);
            int countBeforeProsthetics = _scratchEquipped.Count;
            CollectEquippedShield(character, InvSlotType.LeftHandProsthetic, _scratchEquipped, _scratch360);
            // Single-arm failsafe: never tick/activate a second prosthetic shield if Left already holds one
            if (_scratchEquipped.Count == countBeforeProsthetics)
            {
                CollectEquippedShield(character, InvSlotType.RightHandProsthetic, _scratchEquipped, _scratch360);
            }
            CollectEquippedShield(character, InvSlotType.Bag, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.OuterClothes, _scratchEquipped, _scratch360);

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

            // Enforce double-360 Field Interference (marking dirty on any state transition)
            for (int i = 0; i < _scratch360.Count; i++)
            {
                _visitedPersonalTick.Add(_scratch360[i]);
            }
            bool[]? prevInterference = _scratch360.Count > 0 ? new bool[_scratch360.Count] : null;
            if (prevInterference != null)
            {
                for (int i = 0; i < _scratch360.Count; i++) { prevInterference[i] = _scratch360[i].IsInterferenceDisabled; }
            }

            EvaluatePersonalStacking(_scratch360, ShieldDefinitions.Settings.AllowDouble360Stacking, out var disabled360);
            if (disabled360 != null && !disabled360.NotifiedInterference)
            {
                disabled360.NotifiedInterference = true;
                disabled360.MarkDirty();
                NotifyPlayer(character, "Field Interference: Multiple 360-deg shield emitters detected. Lower-priority shield disabled.");
            }
            for (int i = 0; i < _scratch360.Count; i++)
            {
                if (!_scratch360[i].IsInterferenceDisabled)
                {
                    _scratch360[i].NotifiedInterference = false;
                }
                if (prevInterference != null && prevInterference[i] != _scratch360[i].IsInterferenceDisabled)
                {
                    _scratch360[i].MarkDirty();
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
                bool nextAimProjecting = def.AutoActivateOnAim && state.IsOperational && isCharAiming;
                if (state.IsAimProjecting != nextAimProjecting)
                {
                    state.IsAimProjecting = nextAimProjecting;
                    state.MarkDirty();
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
                float rechargeRate = def.RechargeRate
                    * (hasFulgurium ? ShieldDefinitions.GlobalRules.FulguriumRechargeMultiplier : 1.0f)
                    * ShieldMath.QualityMultiplier(itemQuality);
                float costPerHp = Math.Max(0.01f, def.RechargeBatteryCostPerHp);
                float availableEnergyHp = state.HasPower ? (totalBatteryCondition / costPerHp) : 0f;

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

                // Bug #1 fix: Do NOT decay CurrentHp to 0 when !HasPower (no battery inserted).
                // IsOperational is already false whenever !HasPower, so inserting a battery later will not trigger a false 0->100% recharge bar.

                // Shield-boosted pressure seal (Vanguard 4000m, Combat EVA 6000m, Abyssal Aegis 10000m) with instant clamp on loss
                SyncPressureProtectionForState(character, state);

                // Update LightComponent visual feedback (retracted AutoActivateOnAim shields keep LightComponent OFF)
                UpdateShieldLight(state, state.IsOperational && (!def.AutoActivateOnAim || state.IsAimProjecting));

                // Mirror Aegis-IV physical riotshield condition to Shield HP so vanilla Holdable body never breaks prematurely
                if (def.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
                {
                    float targetCond = Math.Max(1f, state.NormalizedCharge * state.Item.MaxCondition);
                    if (Math.Abs(state.Item.Condition - targetCond) > 1.0f)
                    {
                        state.Item.Condition = targetCond;
                    }
                }

                bool isProjecting = state.IsOperational && (!def.AutoActivateOnAim || state.IsAimProjecting);
                if (isProjecting)
                {
                    anyActive = true;
                    bestActivePct = Math.Max(bestActivePct, state.NormalizedCharge * 100f);
                    if (def.ImmobilizeWhileProjecting)
                    {
                        anyAnchored = true;
                    }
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
                AssignDomeOwnerTeam(state, carrier);
                state.OwnerCharacter = carrier;
            }
            else
            {
                state.OwnerCharacter = null;
            }
            EnsureInitialTickBoxState(state);

            // Clamp adjustable dome radius into definition bounds
            float minR = def.MinRadiusPx > 1f ? def.MinRadiusPx : 100f;
            float maxR = def.MaxRadiusPx >= minR ? def.MaxRadiusPx : 280f;
            float domeRadius = Math.Clamp(state.DomeRadiusPx, minR, maxR);
            if (Math.Abs(domeRadius - state.DomeRadiusPx) > 0.01f)
            {
                state.DomeRadiusPx = domeRadius;
            }

            // Only deploy/activate when explicitly enabled, placed in world, and intact (Condition > 0)
            bool isDeployed = item.ParentInventory == null;
            bool isIntact = item.Condition > 0.1f;
            var powered = SubmarineShieldManager.GetPrimaryPowered(item);
            if (!isDeployed || !state.IsEnabled || !isIntact)
            {
                bool changed = state.HasPower || state.LivePowerDemandKw > 0.01f;
                state.HasPower = false;
                state.LivePowerDemandKw = 0f;
                state.LastVoltage = 0f;
                state.GridBrownoutTimer = 0f;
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
                    item.SendSignal(((int)Math.Round(state.NormalizedCharge * 100f)).ToString(CultureInfo.InvariantCulture), "shield_hp_out");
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

            // Always assert load on a wired grid while enabled so isolated batteries/capacitors energize on the next tick
            float targetWiredKw = 0f;
            if (hasGridWire && state.EmpLockoutTimer <= 0f && !(state.LockoutTimer > 0f && !needsRecharge))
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
            if (gridPowered)
            {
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

            // Always inspect contained batteries even when wired so inserted Fulgurium cells keep +20% MaxHp
            // seamlessly across wired <-> battery brownout transitions (batteries are only drained when !gridPowered).
            InspectContainedBatteries(item, out float totalBatteryCondition, out bool hasFulgurium);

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

            bool operational = state.IsOperational;
            UpdateShieldLight(state, operational);
            SyncDomeTrigger(item, state, operational);

            // Emit Sanctuary Dome ConnectionPanel telemetry outputs (shield_hp_out, state_out) on a dedicated 4 Hz timer
            if (now - state.LastSignalEmitTime >= 0.25)
            {
                state.LastSignalEmitTime = now;
                item.SendSignal(((int)Math.Round(state.NormalizedCharge * 100f)).ToString(CultureInfo.InvariantCulture), "shield_hp_out");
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

        private void TickSanctuaryDomeRimRepulsion(double now)
        {
            if (now - _lastDomeRimPruneTime >= DomeRimPruneIntervalSec)
            {
                _lastDomeRimPruneTime = now;
                if (_domeRimContactCooldowns.Count > 0)
                {
                    _scratchExpiredRimKeys.Clear();
                    foreach (var kvp in _domeRimContactCooldowns)
                    {
                        if (now - kvp.Value > 10.0)
                        {
                            _scratchExpiredRimKeys.Add(kvp.Key);
                        }
                    }
                    for (int i = 0; i < _scratchExpiredRimKeys.Count; i++)
                    {
                        _domeRimContactCooldowns.Remove(_scratchExpiredRimKeys[i]);
                    }
                    _scratchExpiredRimKeys.Clear();
                }
            }

            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count == 0) { return; }

            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || dome.Item.Removed || dome.Item.ParentInventory != null || !dome.IsOperational)
                {
                    continue;
                }
                ApplyDomeHostileRepulsion(dome, now);
            }
        }

        private void ApplyDomeHostileRepulsion(ShieldRuntimeState dome, double now)
        {
            float radius = GetEffectiveDomeRadius(dome);
            Vector2 domePos = dome.Item.WorldPosition;
            CharacterTeamType domeTeam = ResolveDomeOwnerTeam(dome);
            Submarine? domeSub = dome.Item.Submarine;
            Vector2 refVelSim = domeSub != null ? domeSub.Velocity : Vector2.Zero;
            float innerThreshold = 0.55f * radius;

            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            for (int i = 0; i < chars.Count; i++)
            {
                if (!dome.IsOperational) { break; }

                var c = chars[i];
                if (!SubmarineShieldManager.IsHostileToTeam(c, domeTeam)) { continue; }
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

                uint pairKey = ((uint)dome.Item.ID << 16) | c.ID;
                bool cooldownElapsed = !_domeRimContactCooldowns.TryGetValue(pairKey, out double lastContact) ||
                                       (now - lastContact) >= DomeRimContactCooldownSec;

                float rimIntensity = mass < 80f
                    ? Math.Clamp(0.34f + (mass / 80f) * 0.09f, 0.34f, 0.43f)
                    : Math.Clamp(0.55f + Math.Min(1f, (mass - 80f) / 320f) * 0.30f, 0.55f, 0.85f);

                if (dist >= innerThreshold)
                {
                    // Outer rim band: strict anti-cheese contact drain + uniform ragdoll bounce
                    Vector2 bounceDeltaV = ShieldMath.ComputeRimBounceDeltaV(
                        relVelSim,
                        outward,
                        mass,
                        boostMult: 1.0f,
                        maxOutwardSpeedCap: 6.5f,
                        out float inwardRelSpeedSim);

                    if (cooldownElapsed)
                    {
                        _domeRimContactCooldowns[pairKey] = now;
                        float contactDrain = ShieldMath.ComputeRimContactDrain(mass, inwardRelSpeedSim);
                        bool allowVfx = !_domeRimVfxLastTime.TryGetValue(dome.Item.ID, out double lastVfx) ||
                                        (now - lastVfx) >= DomeRimVfxThrottleSec;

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
                            _domeRimVfxLastTime[dome.Item.ID] = now;
                        }

                        // Strict anti-cheese: if contact collapsed the dome, skip bounce so enemy smashes straight in
                        if (!dome.IsOperational) { break; }

                        if (bounceDeltaV.LengthSquared() > 1e-4f)
                        {
                            SubmarineShieldManager.ApplyUniformRagdollImpulse(c, bounceDeltaV, refVelSim, maxSpeedPad: 5f);
                        }
                    }
                    else if (bounceDeltaV.LengthSquared() > 1e-4f)
                    {
                        // Gentle 0.25x anti-creep rim drag between 0.40s drain ticks while operational
                        SubmarineShieldManager.ApplyUniformRagdollImpulse(c, bounceDeltaV * 0.25f, refVelSim, maxSpeedPad: 3f);
                    }
                }
                else
                {
                    // Deep inside (e.g., boarder caught inside on deploy): gentle 0.4x (<= 3.5 m/s) escort + 0.6x drain
                    float inwardRelSpeedSim = Math.Max(0f, -Vector2.Dot(relVelSim, outward));
                    if (cooldownElapsed)
                    {
                        _domeRimContactCooldowns[pairKey] = now;
                        float contactDrain = ShieldMath.ComputeRimContactDrain(mass, inwardRelSpeedSim) * 0.6f;
                        bool allowVfx = !_domeRimVfxLastTime.TryGetValue(dome.Item.ID, out double lastVfx) ||
                                        (now - lastVfx) >= DomeRimVfxThrottleSec;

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
                            _domeRimVfxLastTime[dome.Item.ID] = now;
                        }

                        if (!dome.IsOperational) { break; }
                    }

                    Vector2 escortDeltaV = ShieldMath.ComputeRimBounceDeltaV(
                        relVelSim,
                        outward,
                        mass,
                        boostMult: 0.4f,
                        maxOutwardSpeedCap: 3.5f,
                        out _);
                    if (escortDeltaV.LengthSquared() > 1e-4f)
                    {
                        SubmarineShieldManager.ApplyUniformRagdollImpulse(c, escortDeltaV, refVelSim, maxSpeedPad: 2f);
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
            // Check synced Sanctuary Domes
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }
                float r = GetEffectiveDomeRadius(dome);
                Vector2 c = dome.Item.WorldPosition;
                if (ShieldMath.IsPointInsideCircle(target.WorldPosition, c, r) &&
                    !ShieldMath.IsPointInsideCircle(attackOrigin, c, r) &&
                    dome.CurrentHp >= estimatedDamage)
                {
                    return true;
                }
            }

            // Check synced allied Heavy Bulwark arcs sheltering this character
            var personal = ShieldStateStore.ActivePersonalShields;
            if (personal.Count > 0)
            {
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

                    if (st.CurrentHp >= estimatedDamage &&
                        ShieldMath.TryTestBulwarkArcBlock(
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
                        return true;
                    }
                }
            }

            // Check synced Directional Shield(s) (read-only TryGet; straight planar barrier for Aegis-IV, 170° Heavy Bulwark arc for Prosthetic Arm)
            var inv = target.Inventory;
            if (inv != null)
            {
                float blockingDirHp = 0f;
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
                        blockingDirHp += dirShield.CurrentHp;
                        if (blockingDirHp >= estimatedDamage)
                        {
                            return true;
                        }
                    }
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
            overflowRatio = 1f;
            if (target == null || target.Removed || target.IsDead || attack == null) { return false; }
            if (IsDisallowedFriendlyFire(target, attacker, attack.Afflictions?.Keys)) { return false; }

            // 1. Check active ExplosionContextScope: if target is inside a submarine whose sub shield absorbed the blast, block cleanly!
            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null && target.Submarine != null && target.CurrentHull != null)
            {
                if (expScope.IsSubmarineFullyShielded(target.Submarine))
                {
                    overflowRatio = 0f;
                    return true;
                }
                float subOverflow = expScope.GetSubmarineOverflowRatio(target.Submarine);
                if (subOverflow < 0.999f)
                {
                    overflowRatio *= subOverflow;
                }
            }

            // 2. Analyze attack afflictions + legacy Attack.Stun; collect any bypassed survival afflictions
            _scratchBypassed.Clear();
            if (!AnalyzeAfflictions(attack.Afflictions?.Keys, attack.DamageMultiplier, attack.Stun, out float absorbableDamage, out bool hasEmp, out bool hasEnergy, out bool hasAnyAbsorbable, _scratchBypassed))
            {
                return false;
            }
            if (!hasAnyAbsorbable || absorbableDamage <= 0.001f) { return false; }

            // Detect energy/EMP attackers (Pentaliths, Thales, Sarissa, Stun Baton)
            if (attacker != null && IsEnergyAttacker(attacker))
            {
                hasEnergy = true;
            }

            float remainingRatio = overflowRatio;
            Vector2 attackOrigin = expScope != null
                ? expScope.WorldPosition
                : (attacker != null ? attacker.WorldPosition : (worldPosition - impulseDirection * 120f));

            // 3. Layer 1: Sanctuary Dome (protects characters inside from external attacks)
            if (TryInterceptDomeForTarget(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage * remainingRatio, hasEmp, hasEnergy, attacker, out float domeOverflow))
            {
                remainingRatio *= domeOverflow;
            }

            // 3b. Layer 1.5: Allied Heavy Bulwark Arc (shelters teammates behind a raised prosthetic bulwark)
            if (remainingRatio > 0.001f &&
                TryInterceptAlliedBulwarkForTarget(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage * remainingRatio, hasEmp, hasEnergy, attacker, out float bulwarkOverflow))
            {
                remainingRatio *= bulwarkOverflow;
            }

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

            // Preserve bypassed survival afflictions (e.g., huskinfection, poison, paralysis) at full unscaled strength
            if (_scratchBypassed.Count > 0 && overflowRatio < 0.999f && target.CharacterHealth != null)
            {
                float missingFraction = 1f - overflowRatio;
                Limb? applyLimb = targetLimb ?? target.AnimController?.MainLimb;
                for (int i = 0; i < _scratchBypassed.Count; i++)
                {
                    var bypassed = _scratchBypassed[i];
                    if (bypassed?.Prefab == null) { continue; }
                    float strength = bypassed.Strength * attack.DamageMultiplier * missingFraction;
                    if (strength > 0.0001f)
                    {
                        target.CharacterHealth.ApplyAffliction(
                            applyLimb,
                            bypassed.Prefab.Instantiate(strength, attacker),
                            allowStacking: true,
                            recalculateVitality: true);
                    }
                }
            }

            return fullyAbsorbed;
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

            for (int i = 0; i < DirectionalSlots.Length && remainingRatio > 0.001f; i++)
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
                    var res = ApplyDamageToShieldState(
                        dirShield,
                        baseAbsorbableDamage * remainingRatio,
                        hasEmp,
                        hasEnergy,
                        shieldHitPos,
                        impactAngle,
                        1.0f);
                    remainingRatio *= res.OverflowRatio;
                }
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

                // Vanguard Phase Charge accumulation on blocked damage
                if (res.Absorbed > 0f && fullShield.ShieldDef.PhaseDischargeRadiusPx > 0f)
                {
                    float gain = res.Absorbed * fullShield.ShieldDef.PhaseChargePerAbsorbedHp;
                    fullShield.PhaseCharge = Math.Min(fullShield.ShieldDef.PhaseDischargeThreshold, fullShield.PhaseCharge + gain);
                }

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

            // Check ExplosionContextScope for submarine shield protection
            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null && target.Submarine != null && target.CurrentHull != null)
            {
                if (expScope.IsSubmarineFullyShielded(target.Submarine))
                {
                    stun = 0f;
                    damageMultiplier = 0f;
                    return true;
                }
                float subOverflow = expScope.GetSubmarineOverflowRatio(target.Submarine);
                if (subOverflow < 0.999f)
                {
                    damageMultiplier *= subOverflow;
                    stun *= subOverflow;
                }
            }

            // Apply per-character overflow scale pushed by ExplosionDamageCharactersPrefix (partial sub overflow)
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

            _scratchBypassed.Clear();
            if (!AnalyzeAfflictions(afflictions, damageMultiplier, stun, out float absorbableDamage, out bool hasEmp, out bool hasEnergy, out bool hasAnyAbsorbable, _scratchBypassed))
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

                if (_scratchBypassed.Count > 0)
                {
                    // Let ONLY the bypassed survival afflictions pass through unscaled with zero stun/knockback/hit sound
                    afflictions = new List<Affliction>(_scratchBypassed);
                    return false;
                }

                damageMultiplier = 0f;
                return true;
            }

            if (remainingRatio < 0.999f)
            {
                stun *= remainingRatio;
                attackImpulse *= remainingRatio;

                if (_scratchBypassed.Count > 0)
                {
                    // Scale absorbable afflictions by remainingRatio while preserving bypassed afflictions unscaled
                    var mixed = new List<Affliction>();
                    foreach (var aff in afflictions)
                    {
                        if (aff?.Prefab == null || aff.Strength <= 0f) { continue; }
                        string aid = aff.Prefab.Identifier.Value;
                        string atype = aff.Prefab.AfflictionType.Value;
                        if (ShieldDefinitions.IsBypassedAffliction(aid, atype, aff.Prefab.IsBuff))
                        {
                            mixed.Add(aff);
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

                if (t >= bestT) { continue; }

                // Check one-way outward friendly fire using persisted dome OwnerTeam
                CharacterTeamType domeTeam = ResolveDomeOwnerTeam(dome);
                bool isFriendly = (attacker != null && (attacker.TeamID == domeTeam || (domeTeam == CharacterTeamType.Team1 && attacker.TeamID == CharacterTeamType.FriendlyNPC))) ||
                                  (launchSub != null && launchSub.TeamID == domeTeam);
                bool originInside = ShieldMath.IsPointInsideCircle(launchPos, domeCenter, radius);

                if (dome.ShieldDef.OneWayFriendlyFire &&
                    ShieldMath.IsOutwardFriendlyShot(launchPos, candidateHit, velocity, domeCenter, radius, radius, originInside, isFriendly))
                {
                    continue;
                }

                bestT = t;
                bestDome = dome;
                bestPos = candidateHit;
            }

            if (bestDome == null) { return false; }

            float impactAngle = ShieldMath.VectorToAngleDeg(bestPos - bestDome.Item.WorldPosition);
            var res = ApplyDamageToShieldState(bestDome, rawDamage, isEmp, isEnergy, bestPos, impactAngle, 1.0f);

            hitDome = bestDome;
            hitWorldPos = bestPos;
            overflowRatio = res.OverflowRatio;
            return true;
        }

        private bool TryInterceptDomeForTarget(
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
            if (domes.Count == 0) { return false; }

            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                float radius = GetEffectiveDomeRadius(dome);
                Vector2 center = dome.Item.WorldPosition;

                // Target must be inside the Sanctuary Dome while the threat originated outside
                bool targetInside = ShieldMath.IsPointInsideCircle(target.WorldPosition, center, radius);
                bool originInside = ShieldMath.IsPointInsideCircle(attackOrigin, center, radius);
                if (!targetInside || originInside) { continue; }

                Vector2 boundaryHit = hitPos;
                if (ShieldMath.TryIntersectSegmentCircle(attackOrigin, target.WorldPosition, center, radius, out Vector2 bPos, out _))
                {
                    boundaryHit = bPos;
                }

                float impactAngle = ShieldMath.VectorToAngleDeg(boundaryHit - center);
                var res = ApplyDamageToShieldState(dome, rawDamage, isEmp, isEnergy, boundaryHit, impactAngle, 1.0f);
                overflowRatio = res.OverflowRatio;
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
            if (bearer == null) { return false; }
            if (other != null)
            {
                if (ReferenceEquals(bearer, other)) { return true; }
                if (other.TeamID == bearer.TeamID) { return true; }
                if ((bearer.TeamID == CharacterTeamType.Team1 && other.TeamID == CharacterTeamType.FriendlyNPC) ||
                    (bearer.TeamID == CharacterTeamType.FriendlyNPC && other.TeamID == CharacterTeamType.Team1))
                {
                    return true;
                }
            }
            if (otherSub != null && otherSub.TeamID == bearer.TeamID)
            {
                return true;
            }
            return false;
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
            arcWidthDeg = 170f;

            if (state?.Item == null || state.Item.Removed || state.ShieldDef == null) { return false; }
            if (!state.ShieldDef.ProtectAlliesInArc || state.ShieldDef.Category != ShieldCategory.PersonalDirectional)
            {
                return false;
            }

            bearer = state.OwnerCharacter ?? state.Item.ParentInventory?.Owner as Character;
            if (bearer == null || bearer.Removed || bearer.IsDead || bearer.Inventory == null)
            {
                return false;
            }

            if (ReferenceEquals(bearer.Inventory.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic), state.Item))
            {
                equippedSlot = InvSlotType.LeftHandProsthetic;
            }
            else if (ReferenceEquals(bearer.Inventory.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), state.Item))
            {
                equippedSlot = InvSlotType.RightHandProsthetic;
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
                if (state.IsAimProjecting != aimingNow)
                {
                    state.IsAimProjecting = aimingNow;
                    state.MarkDirty();
                }
            }

            if (!CanAbsorbPersonalHit(state))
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
            aimDir = ShieldMath.AngleDegToVector(facingDeg);
            arcCenter = ShieldMath.ComputeProstheticArcCenter(bearer.WorldPosition, aimDir);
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

            for (int i = 0; i < personal.Count; i++)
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
                var res = ApplyDamageToShieldState(st, rawDamage, isEmp, isEnergy, arcHitPos, hitAngleDeg, 1.0f);
                overflowRatio = res.OverflowRatio;
                return true;
            }

            return false;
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

            if (state?.Item == null || state.Item.Removed) { return false; }
            if (!state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bearer = state.OwnerCharacter ?? state.Item.ParentInventory?.Owner as Character;
            if (bearer == null || bearer.Removed || bearer.IsDead || bearer.Inventory == null)
            {
                return false;
            }

            bool inHand = ReferenceEquals(bearer.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand), state.Item) ||
                          ReferenceEquals(bearer.Inventory.GetItemInLimbSlot(InvSlotType.RightHand), state.Item);
            if (!inHand)
            {
                return false;
            }

            if (AegisShieldsMod.IsAuthoritative && state.ShieldDef.AutoActivateOnAim && state.IsOperational)
            {
                bool aimingNow = ShieldControlDispatcher.IsCharacterAiming(bearer);
                if (state.IsAimProjecting != aimingNow)
                {
                    state.IsAimProjecting = aimingNow;
                    state.MarkDirty();
                }
            }

            if (!CanAbsorbPersonalHit(state))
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

            float aimDeg = AegisShieldsMod.IsAuthoritative ? GetCharacterAimAngleDeg(bearer) : state.FacingAngleDeg;
            if (!ShieldMath.TryGetPersonalStraightBarrier(
                    state.Item,
                    bearer,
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
                frontBoostMult);

            if (res.Absorbed <= 0f && !res.Broke) { return res; }

            state.CurrentHp = res.RemainingHp;
            state.LastImpactAngleDeg = ShieldMath.NormalizeAngleDeg(impactAngleDeg);
            state.LastHitTime = Timing.TotalTime;
            state.LastHitWorldPos = hitWorldPos;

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
            }
            if (isEmp)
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

        /// <summary>
        /// Triggers the Vanguard Phase-Capacitor Harness's short-range non-lethal Kinetic/EMP Stagger Wave
        /// when accumulated <c>PhaseCharge &gt;= 35</c>.
        /// </summary>
        public bool TryTriggerVanguardDischarge(Character? user, ShieldRuntimeState state)
        {
            if (user == null || user.Removed || user.IsDead || user.IsIncapacitated || user.Stun > 0f) { return false; }
            var def = state.ShieldDef;
            if (def.PhaseDischargeRadiusPx <= 0f) { return false; }
            if (state.PhaseCharge < 35f || !state.HasPower || state.EmpLockoutTimer > 0f) { return false; }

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
            float radius = def.PhaseDischargeRadiusPx;

            AfflictionPrefab.Prefabs.TryGet(IdStun, out var stunPrefab);
            AfflictionPrefab.Prefabs.TryGet(IdEmp, out var empPrefab);

            var chars = Character.CharacterList;
            for (int i = 0; i < chars.Count; i++)
            {
                var target = chars[i];
                if (target == null || target.Removed || target.IsDead || ReferenceEquals(target, user)) { continue; }
                // Spare friendly teammates (and FriendlyNPC for Team1 users)
                if (target.TeamID == user.TeamID || (user.TeamID == CharacterTeamType.Team1 && target.TeamID == CharacterTeamType.FriendlyNPC)) { continue; }

                Vector2 delta = target.WorldPosition - origin;
                float distSq = delta.LengthSquared();
                if (distSq > radius * radius) { continue; }

                float dist = (float)Math.Sqrt(distSq);
                float falloff = Math.Clamp(1.0f - (dist / radius) * 0.5f, 0.35f, 1.0f);
                Vector2 dir = distSq >= 0.01f
                    ? delta / dist
                    : (user.AnimController != null && user.AnimController.Dir < 0f ? -Vector2.UnitX : Vector2.UnitX);

                if (stunPrefab != null && target.CharacterHealth != null)
                {
                    target.CharacterHealth.ApplyAffliction(
                        target.AnimController?.MainLimb,
                        stunPrefab.Instantiate(def.PhaseDischargeStun * chargeFraction * falloff, user),
                        true,
                        false,
                        true);
                }
                if (empPrefab != null && target.CharacterHealth != null)
                {
                    target.CharacterHealth.ApplyAffliction(
                        target.AnimController?.MainLimb,
                        empPrefab.Instantiate(25f * chargeFraction * falloff, user),
                        true,
                        false,
                        true);
                }

                var collider = target.AnimController?.Collider;
                var body = target.AnimController?.MainLimb?.body;
                Vector2 impulse = dir * def.PhaseDischargeImpulse * chargeFraction * falloff * 0.12f;
                if (collider != null && !collider.Removed)
                {
                    collider.ApplyLinearImpulse(impulse, 12f);
                }
                if (body != null && !body.Removed && !ReferenceEquals(body, collider))
                {
                    body.ApplyLinearImpulse(impulse, 12f);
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
        /// </summary>
        public bool TrySpendBashCharge(Character? user, Item shieldItem, Character? targetChar, Limb? targetLimb, Vector2 impactWorldPos)
        {
            if (shieldItem == null || !ShieldDefinitions.TryGet(shieldItem, out var def)) { return false; }
            if (def.BashChargeCostFraction <= 0f) { return false; }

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

            // Apply powered kinetic repulse bonus (stun + shove) to the struck target
            if (targetChar != null && !targetChar.Removed && !targetChar.IsDead)
            {
                if (AfflictionPrefab.Prefabs.TryGet(IdStun, out var stunPrefab) && targetChar.CharacterHealth != null)
                {
                    targetChar.CharacterHealth.ApplyAffliction(
                        targetLimb ?? targetChar.AnimController?.MainLimb,
                        stunPrefab.Instantiate(1.6f, user),
                        allowStacking: true,
                        recalculateVitality: true);
                }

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
            if (user != null && !ShieldControlDispatcher.CanCharacterControlItem(user, item)) { return; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }

            AssignDomeOwnerTeam(state, user);

            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();
            if (key.Contains("active") || key.Contains("toggle") || key.Contains("power") || key.Contains("enable") || key.Contains("shield") || elementIndex == 0)
            {
                state.IsEnabled = newState;
                if (!state.IsEnabled && state.AppliedPressureBoost && state.OwnerCharacter != null)
                {
                    SyncPressureProtectionForState(state.OwnerCharacter, state);
                }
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

            AssignDomeOwnerTeam(state, user);

            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();
            if (key.Contains("discharge") || key.Contains("pulse") || key.Contains("phase") ||
                state.ShieldDef.PhaseDischargeRadiusPx > 0f)
            {
                TryTriggerVanguardDischarge(user ?? state.OwnerCharacter, state);
            }
            else if (key.Contains("toggle") || key.Contains("power") || key.Contains("active"))
            {
                state.IsEnabled = !state.IsEnabled;
                if (!state.IsEnabled && state.AppliedPressureBoost && state.OwnerCharacter != null)
                {
                    SyncPressureProtectionForState(state.OwnerCharacter, state);
                }
                SyncCustomInterfaceElementStates(state);
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
        }

        /// <summary>
        /// Handles Barotrauma-native diegetic UI control commands routed through <see cref="ShieldControlDispatcher"/>
        /// for all 5 personal shields and deployed Sanctuary Dome Projectors.
        /// </summary>
        private bool HandlePersonalControlRequest(Item item, ShieldControlOp op, float value, Character? actor)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || item.Removed) { return false; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return false; }

            AssignDomeOwnerTeam(state, actor);

            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                    state.IsEnabled = value >= 0.5f;
                    if (!state.IsEnabled && state.AppliedPressureBoost && state.OwnerCharacter != null)
                    {
                        SyncPressureProtectionForState(state.OwnerCharacter, state);
                    }
                    SyncCustomInterfaceElementStates(state);
                    return true;

                case ShieldControlOp.TriggerPhaseDischarge:
                    if (value < 0.5f) { return false; }
                    return TryTriggerVanguardDischarge(actor ?? state.OwnerCharacter, state);

                case ShieldControlOp.SetDomeRadius:
                    if (state.ShieldDef.Category != ShieldCategory.DeployableDome) { return false; }
                    float minR = state.ShieldDef.MinRadiusPx > 1f ? state.ShieldDef.MinRadiusPx : 100f;
                    float maxR = state.ShieldDef.MaxRadiusPx >= minR ? state.ShieldDef.MaxRadiusPx : 280f;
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
                if (IsTruthySignal(val))
                {
                    state.IsEnabled = !state.IsEnabled;
                    SyncCustomInterfaceElementStates(state);
                    state.MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(state);
                }
            }
            else if (pin.Equals("set_state", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(val))
                {
                    bool next = IsTruthySignal(val);
                    if (state.IsEnabled != next)
                    {
                        state.IsEnabled = next;
                        SyncCustomInterfaceElementStates(state);
                        state.MarkDirty();
                        ShieldEventHub.RaiseShieldStateChanged(state);
                    }
                }
            }
        }

        private static bool IsTruthySignal(string val)
        {
            if (string.IsNullOrEmpty(val)) { return false; }
            if (val.Equals("0", StringComparison.Ordinal) || val.Equals("false", StringComparison.OrdinalIgnoreCase)) { return false; }
            if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float num))
            {
                return Math.Abs(num) > 0.001f;
            }
            return true;
        }

        private static void EnsureInitialTickBoxState(ShieldRuntimeState state)
        {
            if (state.UiInitialized || state.Item == null) { return; }
            state.UiInitialized = true;
            var ci = state.Item.GetComponent<CustomInterface>();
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

        // ---- Lookup & Helper Utilities ----

        public static ShieldRuntimeState? GetActiveDirectionalShield(Character character)
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            var left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
            if (TryGetOperationalDirectional(character!, left, InvSlotType.LeftHand, out var st)) { return st; }

            var right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
            if (TryGetOperationalDirectional(character!, right, InvSlotType.RightHand, out st)) { return st; }

            var leftProst = inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
            if (TryGetOperationalDirectional(character!, leftProst, InvSlotType.LeftHandProsthetic, out st)) { return st; }

            var rightProst = inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
            if (TryGetOperationalDirectional(character!, rightProst, InvSlotType.RightHandProsthetic, out st)) { return st; }

            return null;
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
                if (st.IsAimProjecting != aimingNow)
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
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            // Check higher-priority OuterClothes (Vanguard) first, then Bag (Helios)
            var outer = inv.GetItemInLimbSlot(InvSlotType.OuterClothes);
            if (TryGetOperationalPersonal(outer, ShieldCategory.Personal360, out var st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.OuterClothes))
            {
                return st;
            }

            var bag = inv.GetItemInLimbSlot(InvSlotType.Bag);
            if (TryGetOperationalPersonal(bag, ShieldCategory.Personal360, out st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.Bag))
            {
                return st;
            }

            return null;
        }

        public static ShieldRuntimeState? GetActiveDirectionalShieldReadOnly(Character character)
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            var left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
            if (TryGetOperationalPersonalReadOnly(left, ShieldCategory.PersonalDirectional, out var st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.LeftHand) && CanAbsorbPersonalHit(st))
            {
                return st;
            }

            var right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
            if (TryGetOperationalPersonalReadOnly(right, ShieldCategory.PersonalDirectional, out st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.RightHand) && CanAbsorbPersonalHit(st))
            {
                return st;
            }

            var leftProst = inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
            if (TryGetOperationalPersonalReadOnly(leftProst, ShieldCategory.PersonalDirectional, out st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.LeftHandProsthetic) && CanAbsorbPersonalHit(st))
            {
                return st;
            }

            var rightProst = inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
            if (TryGetOperationalPersonalReadOnly(rightProst, ShieldCategory.PersonalDirectional, out st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.RightHandProsthetic) && CanAbsorbPersonalHit(st))
            {
                return st;
            }

            return null;
        }

        public static ShieldRuntimeState? GetActive360ShieldReadOnly(Character character)
        {
            var inv = character?.Inventory;
            if (inv == null) { return null; }

            var outer = inv.GetItemInLimbSlot(InvSlotType.OuterClothes);
            if (TryGetOperationalPersonalReadOnly(outer, ShieldCategory.Personal360, out var st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.OuterClothes))
            {
                return st;
            }

            var bag = inv.GetItemInLimbSlot(InvSlotType.Bag);
            if (TryGetOperationalPersonalReadOnly(bag, ShieldCategory.Personal360, out st) &&
                IsValidActiveEquipSlot(st.ShieldDef, InvSlotType.Bag))
            {
                return st;
            }

            return null;
        }

        private static bool TryGetOperationalPersonalReadOnly(Item? item, ShieldCategory category, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return false; }
            if (st.ShieldDef.Category != category || !st.IsOperational) { return false; }
            state = st;
            return true;
        }

        private static bool TryGetOperationalPersonal(Item? item, ShieldCategory category, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            var st = AegisShieldsMod.IsAuthoritative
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
            List<ShieldRuntimeState> full360Out)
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
                float baseWearableDepth = 0f;
                var wearable = state.Item != null && !state.Item.Removed ? state.Item.GetComponent<Wearable>() : null;
                if (wearable != null && float.IsFinite(wearable.PressureProtection))
                {
                    baseWearableDepth = Math.Max(0f, wearable.PressureProtection);
                }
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

        private static void InspectContainedBatteries(Item containerItem, out float totalCondition, out bool hasFulgurium)
        {
            totalCondition = 0f;
            hasFulgurium = false;
            var ownInv = containerItem?.OwnInventory;
            if (ownInv == null) { return; }

            int capacity = ownInv.Capacity;
            for (int i = 0; i < capacity; i++)
            {
                var contained = ownInv.GetItemAt(i);
                if (!IsBatteryCell(contained) || contained!.Condition <= 0f) { continue; }
                totalCondition += contained.Condition;
                if (contained.Prefab != null && contained.Prefab.Identifier == IdFulguriumBattery)
                {
                    hasFulgurium = true;
                }
            }
        }

        private static float ConsumeContainedBatteryCondition(Item containerItem, float amount)
        {
            var ownInv = containerItem?.OwnInventory;
            if (ownInv == null) { return 0f; }

            float remaining = Math.Max(0f, amount);
            float totalLeft = 0f;
            int capacity = ownInv.Capacity;
            for (int i = 0; i < capacity; i++)
            {
                var contained = ownInv.GetItemAt(i);
                if (!IsBatteryCell(contained) || contained!.Condition <= 0f) { continue; }

                if (remaining > 0f)
                {
                    float current = contained.Condition;
                    float take = Math.Min(current, remaining);
                    contained.Condition = ComputePostDrainBatteryCondition(current, take);
                    remaining = Math.Max(0f, remaining - take);
                }

                if (contained.Condition > 0f)
                {
                    totalLeft += contained.Condition;
                }
            }
            return totalLeft;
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

        private static bool IsEnergyAttacker(Character attacker)
        {
            string species = attacker.SpeciesName.ToString() ?? string.Empty;
            if (species.IndexOf("pentalith", StringComparison.OrdinalIgnoreCase) >= 0 ||
                species.IndexOf("fractalguardian", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (attacker.HeldItems != null)
            {
                foreach (var held in attacker.HeldItems)
                {
                    if (ShieldDefinitions.IsEnergyWeaponItem(held))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void UpdateShieldLight(ShieldRuntimeState state, bool shouldBeOn)
        {
            // On clients (Singleplayer & MP Client), ShieldWorldRenderer.SyncClientShieldLights is the single
            // owner of LightComponent pulse/color so 60 Hz server ticks don't overwrite hit-flash/critical pulses.
            if (state.Item == null) { return; }

#if CLIENT
            foreach (var light in state.Item.GetComponents<LightComponent>())
            {
                if (!IsShieldStatusLight(light)) { continue; }
                bool lightAllowed = shouldBeOn && (light.Parent is not Wearable || light.ParentBody != null);
                if (!lightAllowed)
                {
                    light.IsOn = false;
                }
            }
#else
            float pct = state.NormalizedCharge;
            Color lightColor = pct <= 0.25f ? state.ShieldDef.LowColor : state.ShieldDef.ShieldColor;
            float pulseFreq = pct <= 0.25f ? 4.0f : 0.6f;
            float pulseAmt = pct <= 0.25f ? 0.55f : 0.15f;

            foreach (var light in state.Item.GetComponents<LightComponent>())
            {
                if (!IsShieldStatusLight(light)) { continue; }
                bool lightAllowed = shouldBeOn && (light.Parent is not Wearable || light.ParentBody != null);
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

            ushort flags = state.PackStateFlags();
            bool hpChanged = Math.Abs(state.CurrentHp - state.LastSyncedHp) >= 0.5f;
            bool flagsChanged = flags != state.LastSyncedFlags;
            bool radiusChanged = state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                                 Math.Abs(state.DomeRadiusPx - state.LastSyncedDomeRadius) >= 0.5f;
            bool angleChanged = state.ShieldDef.Category == ShieldCategory.PersonalDirectional &&
                                state.IsAimProjecting &&
                                Math.Abs(ShieldMath.DeltaAngleDeg(state.FacingAngleDeg, state.LastSyncedFacingAngleDeg)) >= 3.0f;
            bool powerChanged = state.ShieldDef.Category == ShieldCategory.DeployableDome &&
                                Math.Abs(state.LivePowerDemandKw - state.LastSyncedPowerKw) >= 1.0f;

            if (hpChanged || flagsChanged || radiusChanged || angleChanged || powerChanged)
            {
                state.LastSyncedHp = state.CurrentHp;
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

        private static void NotifyPlayer(Character character, string message)
        {
            try
            {
#if SERVER
                var server = GameMain.Server;
                if (server != null)
                {
                    var ownerClient = server.ConnectedClients?.FirstOrDefault(c => ReferenceEquals(c.Character, character));
                    if (ownerClient != null)
                    {
                        server.SendDirectChatMessage(message, ownerClient, ChatMessageType.ServerMessageBoxInGame);
                    }
                }
#endif
#if CLIENT
                if (GameMain.IsSingleplayer && ReferenceEquals(Character.Controlled, character))
                {
                    GameMain.GameSession?.CrewManager?.AddSinglePlayerChatMessage(
                        "Aegis Shield System",
                        message,
                        ChatMessageType.ServerMessageBoxInGame,
                        character);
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

using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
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
        private static readonly Identifier IdStun = new Identifier("stun");
        private static readonly Identifier IdEmp = new Identifier("emp");
        private static readonly Identifier TagMobileBattery = new Identifier("mobilebattery");
        private static readonly Identifier IdFulguriumBattery = new Identifier("fulguriumbatterycell");

        private double _lastWorldScanTime = -999.0;
        private double _lastHudAfflictionSyncTime = -999.0;

        // Reusable scratch buffers to keep per-tick GC minimal
        private readonly List<ShieldRuntimeState> _scratch360 = new List<ShieldRuntimeState>(4);
        private readonly List<ShieldRuntimeState> _scratchEquipped = new List<ShieldRuntimeState>(4);

        public void Initialize(Harmony harmony)
        {
            Instance = this;
            Patches.PersonalDamagePatches.Register(harmony);
            ShieldEventHub.OnServerTick += TickServer;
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
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;
            ShieldControlDispatcher.OnPersonalControlRequested -= HandlePersonalControlRequest;
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundEnded()
        {
            _lastWorldScanTime = -999.0;
            _lastHudAfflictionSyncTime = -999.0;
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

        /// <summary>
        /// Computes live per-second idle battery drain for an equipped personal shield.
        /// Guarantees 0 drain when unpowered, disabled, silent, EMP-locked, or retracted
        /// (<c>AutoActivateOnAim &amp;&amp; !IsAimProjecting</c>).
        /// </summary>
        public static float ComputePersonalIdleDrainPerSec(ShieldRuntimeState? state)
        {
            if (state == null || state.ShieldDef == null) { return 0f; }
            var def = state.ShieldDef;
            if (!state.HasPower ||
                !state.IsEnabled ||
                state.IsInterferenceDisabled ||
                state.SilentMode ||
                state.EmpLockoutTimer > 0f)
            {
                return 0f;
            }
            if (def.AutoActivateOnAim && !state.IsAimProjecting)
            {
                return 0f;
            }
            float drainMult = state.IsUnderwater ? ShieldDefinitions.GlobalRules.UnderwaterDrainMultiplier : 1.0f;
            return Math.Max(0f, def.IdleBatteryDrainPerSec) * drainMult;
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

            // 2. Update deployed Sanctuary Dome Projectors in the world
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome == null || dome.Item == null || dome.Item.Removed) { continue; }
                UpdateSanctuaryDome(dome, dt, now);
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
            _scratchEquipped.Clear();
            _scratch360.Clear();

            CollectEquippedShield(character, InvSlotType.LeftHand, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.RightHand, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.LeftHandProsthetic, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.RightHandProsthetic, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.Bag, _scratchEquipped, _scratch360);
            CollectEquippedShield(character, InvSlotType.OuterClothes, _scratchEquipped, _scratch360);

            if (_scratchEquipped.Count == 0)
            {
                if (syncAfflictions)
                {
                    ClearHudAfflictions(character);
                }
                return;
            }

            // Enforce double-360 Field Interference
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
            }

            bool isUnderwater = character.InWater;
            bool isCharAiming = ShieldControlDispatcher.IsCharacterAiming(character);
            float aimAngle = GetCharacterAimAngleDeg(character);
            float bestActivePct = 0f;
            float maxEmpTimer = 0f;
            bool anyActive = false;

            for (int i = 0; i < _scratchEquipped.Count; i++)
            {
                var state = _scratchEquipped[i];
                var def = state.ShieldDef;
                state.OwnerCharacter = character;
                state.IsUnderwater = isUnderwater;
                EnsureInitialTickBoxState(state);

                // Inspect contained battery cells across all ItemContainer slots
                InspectContainedBatteries(state.Item, out float totalBatteryCondition, out bool hasFulgurium);
                state.HasFulguriumCell = hasFulgurium;

                float targetMaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, hasFulgurium);
                if (Math.Abs(state.MaxHp - targetMaxHp) > 0.5f)
                {
                    float ratio = state.MaxHp > 0.01f ? state.CurrentHp / state.MaxHp : 1f;
                    state.MaxHp = targetMaxHp;
                    state.CurrentHp = Math.Clamp(ratio * state.MaxHp, 0f, state.MaxHp);
                    state.MarkDirty();
                }

                bool hasBatteryPower = totalBatteryCondition > 0.01f;
                bool prevHasPower = state.HasPower;
                state.HasPower = hasBatteryPower && state.IsEnabled && !state.IsInterferenceDisabled;
                if (state.HasPower != prevHasPower)
                {
                    state.MarkDirty();
                }

                // Check EMP affliction on wearer (XML EMP sources apply affliction 'emp')
                float charEmp = character.CharacterHealth?.GetAfflictionStrengthByIdentifier(IdEmp, true) ?? 0f;
                if (charEmp > 5f && state.EmpLockoutTimer < def.EmpLockoutDuration * 0.5f)
                {
                    ApplyEmpDisruption(state, charEmp * 0.4f, character.WorldPosition);
                }

                // Bug #7: Server-authoritative right-click hold-to-aim projection (never reads AnimController.aiming!)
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
                else if (def.Identifier.Equals(ShieldDefinitions.IdVanguardHarness, StringComparison.OrdinalIgnoreCase))
                {
                    state.FacingAngleDeg = character.AnimController != null && character.AnimController.Dir < 0f ? 180f : 0f;
                }

                // Drain idle battery ONLY when active, not silent, and (for AutoActivateOnAim) actively aiming
                float idleDrainPerSec = ComputePersonalIdleDrainPerSec(state);
                if (idleDrainPerSec > 0f && totalBatteryCondition > 0.01f)
                {
                    float idleDrain = idleDrainPerSec * dt;
                    ConsumeContainedBatteryCondition(state.Item, idleDrain);
                    totalBatteryCondition = Math.Max(0f, totalBatteryCondition - idleDrain);
                    if (totalBatteryCondition <= 0.01f)
                    {
                        state.HasPower = false;
                        state.IsAimProjecting = false;
                        state.MarkDirty();
                    }
                }

                // Step recharge timers & HP restoration (still recharges depleted HP while retracted!)
                float rechargeRate = def.RechargeRate * (hasFulgurium ? ShieldDefinitions.GlobalRules.FulguriumRechargeMultiplier : 1.0f);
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
                    float rechargeDrain = step.HpRestored * costPerHp;
                    ConsumeContainedBatteryCondition(state.Item, rechargeDrain);
                    totalBatteryCondition = Math.Max(0f, totalBatteryCondition - rechargeDrain);
                    if (totalBatteryCondition <= 0.01f)
                    {
                        state.HasPower = false;
                        state.IsAimProjecting = false;
                    }
                    state.MarkDirty();
                }

                // Bug #1 fix: Do NOT decay CurrentHp to 0 when !HasPower (no battery inserted).
                // IsOperational is already false whenever !HasPower, so inserting a battery later will not trigger a false 0->100% recharge bar.

                // Vanguard emergency 4000m pressure seal while powered & operational
                if (def.EmergencyPressureProtectionMeters > 0f &&
                    state.HasPower &&
                    state.CurrentHp > 0.5f &&
                    state.EmpLockoutTimer <= 0f)
                {
                    character.PressureProtection = Math.Max(character.PressureProtection, def.EmergencyPressureProtectionMeters);
                }

                // Update LightComponent visual feedback (retracted AutoActivateOnAim shields keep LightComponent OFF)
                UpdateShieldLight(state, state.IsOperational && !state.SilentMode && (!def.AutoActivateOnAim || state.IsAimProjecting));

                // Mirror Aegis-IV physical riotshield condition to Shield HP so vanilla Holdable body never breaks prematurely
                if (def.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
                {
                    float targetCond = Math.Max(1f, state.NormalizedCharge * state.Item.MaxCondition);
                    if (Math.Abs(state.Item.Condition - targetCond) > 1.0f)
                    {
                        state.Item.Condition = targetCond;
                    }
                }

                if (state.IsOperational && (!def.AutoActivateOnAim || state.IsAimProjecting))
                {
                    anyActive = true;
                    bestActivePct = Math.Max(bestActivePct, state.NormalizedCharge * 100f);
                }
                if (state.EmpLockoutTimer > maxEmpTimer)
                {
                    maxEmpTimer = state.EmpLockoutTimer;
                }

                EmitStateChangedIfNeeded(state, now);
            }

            if (syncAfflictions)
            {
                SyncHudAfflictions(character, anyActive ? bestActivePct : 0f, maxEmpTimer);
            }
        }

        private void UpdateSanctuaryDome(ShieldRuntimeState state, float dt, double now)
        {
            var item = state.Item;
            var def = state.ShieldDef;
            state.OwnerCharacter = null;
            EnsureInitialTickBoxState(state);

            // Clamp adjustable dome radius into definition bounds
            float minR = def.MinRadiusPx > 1f ? def.MinRadiusPx : 100f;
            float maxR = def.MaxRadiusPx >= minR ? def.MaxRadiusPx : 280f;
            float domeRadius = Math.Clamp(state.DomeRadiusPx, minR, maxR);
            if (Math.Abs(domeRadius - state.DomeRadiusPx) > 0.01f)
            {
                state.DomeRadiusPx = domeRadius;
            }

            // Bug #4: Only deploy/activate when explicitly enabled AND placed in world (never when OFF!)
            bool isDeployed = item.ParentInventory == null;
            var powered = item.GetComponent<Powered>();
            if (!isDeployed || !state.IsEnabled)
            {
                bool changed = state.HasPower || state.LivePowerDemandKw > 0.01f;
                state.HasPower = false;
                state.LivePowerDemandKw = 0f;
                state.LastVoltage = 0f;
                if (powered != null)
                {
                    powered.IsActive = false;
                    powered.PowerConsumption = 0f;
                }
                UpdateShieldLight(state, false);
                SyncDomeTrigger(item, state, active: false);
                if (changed)
                {
                    state.MarkDirty();
                }
                EmitStateChangedIfNeeded(state, now);
                return;
            }

            // Bug #4: Inspect true grid connection via powered.powerIn.Grid (NEVER read powered.Voltage when unwired —
            // Barotrauma's Powered.get_Voltage() returns 1.0f when unwired & PowerConsumption <= 0!).
            bool hasGridWire = powered?.powerIn?.Grid != null;
            float gridVoltage = hasGridWire ? powered!.powerIn!.Grid!.Voltage : 0f;
            bool gridPowered = hasGridWire && gridVoltage >= Math.Max(0.1f, powered!.MinVoltage);
            float radiusScale = ShieldMath.ComputeDomeRadiusPowerScale(state.DomeRadiusPx);

            bool hasFulgurium = false;
            float totalBatteryCondition = 0f;
            if (!gridPowered)
            {
                InspectContainedBatteries(item, out totalBatteryCondition, out hasFulgurium);
            }

            state.HasFulguriumCell = hasFulgurium;
            float targetMaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, hasFulgurium);
            if (Math.Abs(state.MaxHp - targetMaxHp) > 0.5f)
            {
                float ratio = state.MaxHp > 0.01f ? state.CurrentHp / state.MaxHp : 1f;
                state.MaxHp = targetMaxHp;
                state.CurrentHp = Math.Clamp(ratio * state.MaxHp, 0f, state.MaxHp);
                state.MarkDirty();
            }

            bool hasBatteryPower = !gridPowered && totalBatteryCondition > 0.01f;
            bool prevHasPower = state.HasPower;
            state.HasPower = gridPowered || hasBatteryPower;
            if (state.HasPower != prevHasPower)
            {
                state.MarkDirty();
            }
            state.IsUnderwater = item.InWater;
            state.LastVoltage = gridVoltage;

            bool needsRecharge = state.CurrentHp < state.MaxHp - 0.5f &&
                                 state.RechargeDelayTimer <= 0f &&
                                 state.LockoutTimer <= 0f &&
                                 state.EmpLockoutTimer <= 0f;

            if (gridPowered)
            {
                float baseKw = needsRecharge ? def.MaxRechargePowerKw : def.IdlePowerConsumptionKw;
                float scaledKw = Math.Max(0f, baseKw) * radiusScale;
                state.LivePowerDemandKw = scaledKw;
                if (powered != null)
                {
                    powered.IsActive = true;
                    powered.PowerConsumption = scaledKw;
                }
                if (Math.Abs(scaledKw - state.LastSyncedPowerKw) >= 1.0f)
                {
                    state.MarkDirty();
                }
            }
            else
            {
                if (state.LivePowerDemandKw > 0.01f)
                {
                    state.MarkDirty();
                }
                state.LivePowerDemandKw = 0f;
                if (powered != null)
                {
                    powered.IsActive = false;
                    powered.PowerConsumption = 0f;
                }
            }

            // When unwired (or grid dead) & enabled, ALWAYS drain contained mobilebattery cells across ALL ItemContainer slots
            if (!gridPowered && hasBatteryPower && state.EmpLockoutTimer <= 0f && state.LockoutTimer <= 0f)
            {
                float drainMult = state.IsUnderwater ? ShieldDefinitions.GlobalRules.UnderwaterDrainMultiplier : 1.0f;
                float idleDrain = def.IdleBatteryDrainPerSec * radiusScale * drainMult * dt;
                if (idleDrain > 0f)
                {
                    ConsumeContainedBatteryCondition(item, idleDrain);
                    totalBatteryCondition = Math.Max(0f, totalBatteryCondition - idleDrain);
                    if (totalBatteryCondition <= 0.01f)
                    {
                        state.HasPower = false;
                        state.MarkDirty();
                    }
                }
            }

            float rechargeRate = def.RechargeRate * (hasFulgurium ? ShieldDefinitions.GlobalRules.FulguriumRechargeMultiplier : 1.0f);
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
                    float rechargeDrain = step.HpRestored * costPerHp;
                    ConsumeContainedBatteryCondition(item, rechargeDrain);
                    totalBatteryCondition = Math.Max(0f, totalBatteryCondition - rechargeDrain);
                    if (totalBatteryCondition <= 0.01f)
                    {
                        state.HasPower = false;
                    }
                }
                state.MarkDirty();
            }

            bool operational = state.IsOperational;
            UpdateShieldLight(state, operational);
            SyncDomeTrigger(item, state, operational);

            if (operational)
            {
                ApplyDomeHostileRepulsion(state, dt);
            }

            // Emit Sanctuary Dome ConnectionPanel telemetry outputs (shield_hp_out, state_out)
            if (now - state.LastSyncTime >= 0.25)
            {
                item.SendSignal(((int)Math.Round(state.NormalizedCharge * 100f)).ToString(), "shield_hp_out");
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
            }

            if (trig.IsActive != active)
            {
                trig.IsActive = active;
            }
        }

        private static void ApplyDomeHostileRepulsion(ShieldRuntimeState dome, float dt)
        {
            var def = dome.ShieldDef;
            float radius = GetEffectiveDomeRadius(dome);
            Vector2 domePos = dome.Item.WorldPosition;
            CharacterTeamType domeTeam = dome.Item.Submarine?.TeamID ?? CharacterTeamType.Team1;

            var chars = Character.CharacterList;
            for (int i = 0; i < chars.Count; i++)
            {
                var c = chars[i];
                if (c == null || c.Removed || c.IsDead) { continue; }
                // Friendly crew & friendly NPCs move freely inside Sanctuary Dome
                if (c.TeamID == domeTeam || c.TeamID == CharacterTeamType.FriendlyNPC) { continue; }

                Vector2 delta = c.WorldPosition - domePos;
                float distSq = delta.LengthSquared();
                float maxRange = radius + 28f;
                if (distSq > maxRange * maxRange || distSq < 1f) { continue; }

                var mainBody = c.AnimController?.MainLimb?.body;
                if (mainBody == null || mainBody.Removed) { continue; }

                float dist = (float)Math.Sqrt(distSq);
                Vector2 outward = delta / dist;

                // Dampen inward velocity and push hostile creatures/boarders back toward the perimeter
                float inwardSpeed = -Vector2.Dot(mainBody.LinearVelocity, outward);
                if (inwardSpeed > 0.1f)
                {
                    mainBody.LinearVelocity *= Math.Clamp(def.CreatureSlowFactor, 0.2f, 0.95f);
                }
                mainBody.ApplyLinearImpulse(outward * def.CreaturePushForce * dt * 8f, 6f);
            }
        }

        // ---- Combat Interception Pipeline ----

        /// <summary>
        /// Intercepts an incoming <see cref="Attack"/> against a <see cref="Character"/>.
        /// Enforces layered absorption order: Sanctuary Dome -&gt; Personal Directional -&gt; Personal 360.
        /// Returns true if the attack was 100% absorbed (<paramref name="overflowRatio"/> == 0).
        /// </summary>
        public bool TryInterceptCharacterAttack(
            Character target,
            Character? attacker,
            Vector2 worldPosition,
            Attack attack,
            float deltaTime,
            Vector2 impulseDirection,
            Limb? targetLimb,
            out float overflowRatio)
        {
            overflowRatio = 1f;
            if (target == null || target.Removed || target.IsDead || attack == null) { return false; }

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

            // 2. Analyze attack afflictions: compute absorbable damage, EMP & energy flags; skip pure bypassed afflictions
            if (!AnalyzeAfflictions(attack.Afflictions?.Keys, attack.DamageMultiplier, out float absorbableDamage, out bool hasEmp, out bool hasEnergy, out bool hasAnyAbsorbable))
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
            Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : (worldPosition - impulseDirection * 120f);

            // 3. Layer 1: Sanctuary Dome (protects characters inside from external attacks)
            if (TryInterceptDomeForTarget(target, attackOrigin, worldPosition, impulseDirection, absorbableDamage * remainingRatio, hasEmp, hasEnergy, attacker, out float domeOverflow))
            {
                remainingRatio *= domeOverflow;
                if (remainingRatio <= 0.001f)
                {
                    overflowRatio = 0f;
                    return true;
                }
            }

            // 4. Layer 2: Personal Directional Shield (LeftHand Aegis-IV or LeftHandProsthetic Aegis-Link)
            var dirShield = GetActiveDirectionalShield(target);
            if (dirShield != null && CanAbsorbPersonalHit(dirShield))
            {
                Vector2 toThreat = attackOrigin - target.WorldPosition;
                if (toThreat.LengthSquared() < 1f) { toThreat = -impulseDirection; }
                float incomingAngle = ShieldMath.VectorToAngleDeg(toThreat);
                float aimAngle = GetCharacterAimAngleDeg(target);
                dirShield.FacingAngleDeg = aimAngle;

                if (ShieldMath.IsAngleInArc(incomingAngle, aimAngle, dirShield.ShieldDef.ArcWidthDegrees))
                {
                    var res = ApplyDamageToShieldState(
                        dirShield,
                        absorbableDamage * remainingRatio,
                        hasEmp,
                        hasEnergy,
                        worldPosition,
                        incomingAngle,
                        1.0f);
                    remainingRatio *= res.OverflowRatio;
                    if (remainingRatio <= 0.001f)
                    {
                        overflowRatio = 0f;
                        return true;
                    }
                }
            }

            // 5. Layer 3: Personal 360-degree Shield (Bag Helios-360 or OuterClothes Vanguard Harness)
            var fullShield = GetActive360Shield(target);
            if (fullShield != null && fullShield.IsOperational)
            {
                Vector2 toThreat = attackOrigin - target.WorldPosition;
                if (toThreat.LengthSquared() < 1f) { toThreat = -impulseDirection; }
                float incomingAngle = ShieldMath.VectorToAngleDeg(toThreat);

                // Vanguard frontal efficiency bonus (30% lower drain within 180-deg frontal arc)
                float frontMult = 1.0f;
                if (fullShield.ShieldDef.FrontEfficiencyMultiplier < 0.999f &&
                    ShieldMath.IsAngleInArc(incomingAngle, fullShield.FacingAngleDeg, fullShield.ShieldDef.FrontArcDegrees))
                {
                    frontMult = fullShield.ShieldDef.FrontEfficiencyMultiplier;
                }

                var res = ApplyDamageToShieldState(
                    fullShield,
                    absorbableDamage * remainingRatio,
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
            }

            overflowRatio = Math.Clamp(remainingRatio, 0f, 1f);
            return overflowRatio <= 0.001f;
        }

        /// <summary>
        /// Intercepts direct <see cref="Character.DamageLimb"/> calls (explosions, hazards, direct affliction damage)
        /// that did not pass through <see cref="Character.ApplyAttack"/>.
        /// </summary>
        public bool TryInterceptLimbDamage(
            Character target,
            Vector2 worldPosition,
            Limb? hitLimb,
            IEnumerable<Affliction>? afflictions,
            ref float stun,
            Character? attacker,
            ref float damageMultiplier)
        {
            if (target == null || target.Removed || target.IsDead || afflictions == null) { return false; }
            if (damageMultiplier <= 0f) { return false; }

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

            if (!AnalyzeAfflictions(afflictions, damageMultiplier, out float absorbableDamage, out bool hasEmp, out bool hasEnergy, out bool hasAnyAbsorbable))
            {
                return false;
            }

            // Dedup EMP within the same explosion scope so one EMP blast never hits a character's shield twice
            if (hasEmp && expScope != null && !expScope.TryClaimEmpOnCharacter(target))
            {
                hasEmp = false;
            }

            if (!hasAnyAbsorbable || absorbableDamage <= 0.001f) { return false; }

            Vector2 origin = attacker != null
                ? attacker.WorldPosition
                : (expScope != null ? expScope.WorldPosition : worldPosition);

            float remainingRatio = 1f;

            // Layer 1: Sanctuary Dome
            if (TryInterceptDomeForTarget(target, origin, worldPosition, worldPosition - origin, absorbableDamage, hasEmp, hasEnergy, attacker, out float domeOverflow))
            {
                remainingRatio *= domeOverflow;
                if (remainingRatio <= 0.001f)
                {
                    stun = 0f;
                    damageMultiplier = 0f;
                    return true;
                }
            }

            // Layer 2: Directional Personal Shield
            var dirShield = GetActiveDirectionalShield(target);
            if (dirShield != null && CanAbsorbPersonalHit(dirShield))
            {
                Vector2 toThreat = origin - target.WorldPosition;
                float incomingAngle = ShieldMath.VectorToAngleDeg(toThreat);
                float aimAngle = GetCharacterAimAngleDeg(target);
                dirShield.FacingAngleDeg = aimAngle;
                if (toThreat.LengthSquared() > 1f &&
                    ShieldMath.IsAngleInArc(incomingAngle, aimAngle, dirShield.ShieldDef.ArcWidthDegrees))
                {
                    var res = ApplyDamageToShieldState(dirShield, absorbableDamage * remainingRatio, hasEmp, hasEnergy, worldPosition, incomingAngle, 1.0f);
                    remainingRatio *= res.OverflowRatio;
                    if (remainingRatio <= 0.001f)
                    {
                        stun = 0f;
                        damageMultiplier = 0f;
                        return true;
                    }
                }
            }

            // Layer 3: 360-degree Personal Shield
            var fullShield = GetActive360Shield(target);
            if (fullShield != null && fullShield.IsOperational)
            {
                Vector2 toThreat = origin - target.WorldPosition;
                float incomingAngle = ShieldMath.VectorToAngleDeg(toThreat);
                float frontMult = 1.0f;
                if (fullShield.ShieldDef.FrontEfficiencyMultiplier < 0.999f &&
                    toThreat.LengthSquared() > 1f &&
                    ShieldMath.IsAngleInArc(incomingAngle, fullShield.FacingAngleDeg, fullShield.ShieldDef.FrontArcDegrees))
                {
                    frontMult = fullShield.ShieldDef.FrontEfficiencyMultiplier;
                }

                var res = ApplyDamageToShieldState(fullShield, absorbableDamage * remainingRatio, hasEmp, hasEnergy, worldPosition, incomingAngle, frontMult);
                if (res.Absorbed > 0f && fullShield.ShieldDef.PhaseDischargeRadiusPx > 0f)
                {
                    fullShield.PhaseCharge = Math.Min(
                        fullShield.ShieldDef.PhaseDischargeThreshold,
                        fullShield.PhaseCharge + res.Absorbed * fullShield.ShieldDef.PhaseChargePerAbsorbedHp);
                }
                remainingRatio *= res.OverflowRatio;
            }

            if (remainingRatio <= 0.001f)
            {
                stun = 0f;
                damageMultiplier = 0f;
                return true;
            }

            if (remainingRatio < 0.999f)
            {
                damageMultiplier *= remainingRatio;
                stun *= remainingRatio;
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

                // Check one-way outward friendly fire
                CharacterTeamType domeTeam = dome.Item.Submarine?.TeamID ?? CharacterTeamType.Team1;
                bool isFriendly = (attacker != null && (attacker.TeamID == domeTeam || attacker.TeamID == CharacterTeamType.FriendlyNPC)) ||
                                  (launchSub != null && launchSub.TeamID == domeTeam);
                bool originInside = ShieldMath.IsPointInsideCircle(launchPos, domeCenter, radius);

                if (dome.ShieldDef.OneWayFriendlyFire &&
                    ShieldMath.IsOutwardFriendlyShot(launchPos, candidateHit, velocity, domeCenter, originInside, isFriendly))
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

        /// <summary>
        /// Core damage application helper on a <see cref="ShieldRuntimeState"/>.
        /// Applies EMP/energy/underwater/frontal multipliers, updates timers &amp; lockouts, and raises VFX events.
        /// </summary>
        public AbsorptionResult ApplyDamageToShieldState(
            ShieldRuntimeState state,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Vector2 hitWorldPos,
            float impactAngleDeg,
            float frontBoostMult)
        {
            var def = state.ShieldDef;
            float empMult = ShieldDefinitions.GetEffectiveEmpMultiplier(def);

            var res = ShieldMath.ComputeAbsorption(
                state.CurrentHp,
                rawDamage,
                isEmp,
                isEnergy,
                empMult,
                def.EnergyMultiplier,
                state.IsUnderwater,
                frontBoostMult);

            if (res.Absorbed <= 0f && !res.Broke) { return res; }

            state.CurrentHp = res.RemainingHp;
            state.LastImpactAngleDeg = ShieldMath.NormalizeAngleDeg(impactAngleDeg);
            state.LastHitTime = Timing.TotalTime;
            state.LastHitWorldPos = hitWorldPos;

            // Underwater cooling shortens recharge delay by 0.5s
            float delay = Math.Max(0.5f, def.RechargeDelay - (state.IsUnderwater ? ShieldDefinitions.GlobalRules.UnderwaterDelayBonusSeconds : 0f));
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, delay);

            if (res.Broke)
            {
                state.LockoutTimer = Math.Max(state.LockoutTimer, def.CollapseLockout);
            }
            if (isEmp)
            {
                float empLock = def.EmpLockoutDuration * (state.IsUnderwater ? ShieldDefinitions.GlobalRules.UnderwaterEmpMultiplier : 1.0f);
                state.EmpLockoutTimer = Math.Max(state.EmpLockoutTimer, empLock);
            }

            state.MarkDirty();

            float intensity = state.MaxHp > 1f ? Math.Clamp(res.Absorbed / (state.MaxHp * 0.35f), 0.25f, 1.5f) : 1f;
            bool isDome = def.Category == ShieldCategory.DeployableDome;

            ShieldEventHub.RaiseShieldHitVfx(new ShieldHitEventArgs
            {
                ItemId = state.Item.ID,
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

            if (res.Broke)
            {
                ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                {
                    ItemId = state.Item.ID,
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

        private void ApplyEmpDisruption(ShieldRuntimeState state, float empDamage, Vector2 worldPos)
        {
            ApplyDamageToShieldState(state, empDamage, true, true, worldPos, 0f, 1.0f);
        }

        // ---- Special Abilities & CustomInterface Callbacks ----

        /// <summary>
        /// Triggers the Vanguard Phase-Capacitor Harness's short-range non-lethal Kinetic/EMP Stagger Wave
        /// when accumulated <c>PhaseCharge &gt;= 35</c>.
        /// </summary>
        public bool TryTriggerVanguardDischarge(Character? user, ShieldRuntimeState state)
        {
            if (user == null || user.Removed || user.IsDead) { return false; }
            var def = state.ShieldDef;
            if (def.PhaseDischargeRadiusPx <= 0f) { return false; }
            if (state.PhaseCharge < 35f || !state.HasPower) { return false; }

            float chargeFraction = Math.Clamp(state.PhaseCharge / Math.Max(1f, def.PhaseDischargeThreshold), 0.35f, 1.0f);
            state.PhaseCharge = 0f;
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, def.RechargeDelay * 0.6f);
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
                // Spare friendly teammates
                if (target.TeamID == user.TeamID || target.TeamID == CharacterTeamType.FriendlyNPC) { continue; }

                Vector2 delta = target.WorldPosition - origin;
                float distSq = delta.LengthSquared();
                if (distSq > radius * radius || distSq < 0.01f) { continue; }

                float dist = (float)Math.Sqrt(distSq);
                float falloff = Math.Clamp(1.0f - (dist / radius) * 0.5f, 0.35f, 1.0f);
                Vector2 dir = delta / dist;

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

                var body = target.AnimController?.MainLimb?.body;
                if (body != null && !body.Removed)
                {
                    body.ApplyLinearImpulse(dir * def.PhaseDischargeImpulse * chargeFraction * falloff * 0.12f, 12f);
                }
            }

            ShieldEventHub.RaiseShieldDischargeVfx(new ShieldDischargeEventArgs
            {
                ItemId = state.Item.ID,
                WorldPos = origin,
                RadiusPx = radius,
                Intensity = chargeFraction,
                ShieldColor = def.ShieldColor
            });
            ShieldEventHub.RaiseShieldStateChanged(state);
            return true;
        }

        /// <summary>
        /// Spends 15% of Aegis-IV's Shield HP on a successful melee bash to deliver a kinetic repulse pulse.
        /// </summary>
        public bool TrySpendBashCharge(Character? user, Item shieldItem, Vector2 impactWorldPos)
        {
            if (shieldItem == null || !ShieldDefinitions.TryGet(shieldItem, out var def)) { return false; }
            if (def.BashChargeCostFraction <= 0f) { return false; }

            var state = ShieldStateStore.GetOrCreate(shieldItem);
            if (state == null || !state.IsOperational) { return false; }

            float cost = state.MaxHp * def.BashChargeCostFraction;
            if (state.CurrentHp < cost) { return false; }

            state.CurrentHp = Math.Max(0f, state.CurrentHp - cost);
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, def.RechargeDelay * 0.5f);
            state.MarkDirty();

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

        public void HandleCustomInterfaceToggle(Item item, CustomInterface.CustomInterfaceElement element, bool newState, int elementIndex)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || element == null) { return; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }

            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();
            if (key.Contains("silent"))
            {
                state.SilentMode = newState;
            }
            else if (key.Contains("active") || key.Contains("toggle") || key.Contains("power") || key.Contains("enable") || key.Contains("shield") || elementIndex == 0)
            {
                state.IsEnabled = newState;
            }
            else if (state.ShieldDef.SupportsSilentMode && elementIndex == 1)
            {
                state.SilentMode = newState;
            }

            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
        }

        public void HandleCustomInterfaceButton(Item item, CustomInterface.CustomInterfaceElement element, Character? user, int elementIndex)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || element == null) { return; }
            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null || !state.ShieldDef.IsPersonal) { return; }

            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();
            if (key.Contains("discharge") || key.Contains("pulse") || key.Contains("phase") ||
                state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdVanguardHarness, StringComparison.OrdinalIgnoreCase))
            {
                TryTriggerVanguardDischarge(user ?? state.OwnerCharacter, state);
            }
            else if (key.Contains("toggle") || key.Contains("power") || key.Contains("active"))
            {
                state.IsEnabled = !state.IsEnabled;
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

            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                    state.IsEnabled = value >= 0.5f;
                    SyncCustomInterfaceElementStates(state);
                    return true;

                case ShieldControlOp.SetSilentMode:
                    if (!state.ShieldDef.SupportsSilentMode) { return false; }
                    state.SilentMode = value >= 0.5f;
                    SyncCustomInterfaceElementStates(state);
                    return true;

                case ShieldControlOp.TriggerPhaseDischarge:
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
                if (key.Contains("silent"))
                {
                    elem.State = state.SilentMode;
                }
                else if (i == 0 || key.Contains("toggle") || key.Contains("active"))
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
                if (!string.IsNullOrEmpty(val) && val != "0")
                {
                    state.IsEnabled = !state.IsEnabled;
                    state.MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(state);
                }
            }
            else if (pin.Equals("set_state", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(val))
                {
                    bool next = val != "0" && !val.Equals("false", StringComparison.OrdinalIgnoreCase);
                    if (state.IsEnabled != next)
                    {
                        state.IsEnabled = next;
                        state.MarkDirty();
                        ShieldEventHub.RaiseShieldStateChanged(state);
                    }
                }
            }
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
                if (key.Contains("silent"))
                {
                    elem.State = state.SilentMode;
                }
                else if (i == 0 || key.Contains("toggle") || key.Contains("active"))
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
            if (TryGetOperationalDirectional(character!, left, out var st)) { return st; }

            var right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
            if (TryGetOperationalDirectional(character!, right, out st)) { return st; }

            var leftProst = inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
            if (TryGetOperationalDirectional(character!, leftProst, out st)) { return st; }

            var rightProst = inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic);
            if (TryGetOperationalDirectional(character!, rightProst, out st)) { return st; }

            return null;
        }

        private static bool TryGetOperationalDirectional(Character character, Item? item, out ShieldRuntimeState state)
        {
            state = null!;
            if (!TryGetOperationalPersonal(item, ShieldCategory.PersonalDirectional, out var st))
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
            if (TryGetOperationalPersonal(outer, ShieldCategory.Personal360, out var st)) { return st; }

            var bag = inv.GetItemInLimbSlot(InvSlotType.Bag);
            if (TryGetOperationalPersonal(bag, ShieldCategory.Personal360, out st)) { return st; }

            return null;
        }

        private static bool TryGetOperationalPersonal(Item? item, ShieldCategory category, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            var st = ShieldStateStore.GetOrCreate(item);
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

            // Bag slot holds Helios-360 active, while Aegis-IV stowed in Bag is NOT active
            if (slot == InvSlotType.Bag && state.ShieldDef.Category == ShieldCategory.PersonalDirectional)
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

        private static bool IsBatteryCell(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.HasTag(TagMobileBattery) ||
                   (item.Prefab?.Identifier.Value.IndexOf("battery", StringComparison.OrdinalIgnoreCase) >= 0);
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
                if (!IsBatteryCell(contained) || contained!.Condition <= 0.01f) { continue; }
                totalCondition += contained.Condition;
                if (contained.Prefab != null && contained.Prefab.Identifier == IdFulguriumBattery)
                {
                    hasFulgurium = true;
                }
            }
        }

        private static void ConsumeContainedBatteryCondition(Item containerItem, float amount)
        {
            if (amount <= 0f) { return; }
            var ownInv = containerItem?.OwnInventory;
            if (ownInv == null) { return; }

            float remaining = amount;
            int capacity = ownInv.Capacity;
            for (int i = 0; i < capacity; i++)
            {
                if (remaining <= 0f) { break; }
                var contained = ownInv.GetItemAt(i);
                if (!IsBatteryCell(contained) || contained!.Condition <= 0.01f) { continue; }

                float take = Math.Min(contained.Condition, remaining);
                contained.Condition = Math.Max(0f, contained.Condition - take);
                remaining -= take;
            }
        }

        private static bool AnalyzeAfflictions(
            IEnumerable<Affliction>? afflictions,
            float damageMultiplier,
            out float absorbableDamage,
            out bool hasEmp,
            out bool hasEnergy,
            out bool hasAnyAbsorbable)
        {
            absorbableDamage = 0f;
            hasEmp = false;
            hasEnergy = false;
            hasAnyAbsorbable = false;

            if (afflictions == null) { return false; }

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
            var light = state.Item?.GetComponent<LightComponent>();
            if (light == null) { return; }

            light.IsOn = shouldBeOn;
            if (!shouldBeOn) { return; }

            float pct = state.NormalizedCharge;
            light.LightColor = pct <= 0.25f ? state.ShieldDef.LowColor : state.ShieldDef.ShieldColor;
            light.PulseFrequency = pct <= 0.25f ? 4.0f : 0.6f;
            light.PulseAmount = pct <= 0.25f ? 0.55f : 0.15f;
        }

        private static void SyncHudAfflictions(Character character, float activeShieldPct, float empLockoutSec)
        {
            var health = character.CharacterHealth;
            if (health == null) { return; }

            SyncSingleAffliction(health, character.AnimController?.MainLimb, IdAfflictionActive, activeShieldPct);
            SyncSingleAffliction(health, character.AnimController?.MainLimb, IdAfflictionEmp, empLockoutSec > 0.1f ? Math.Clamp(empLockoutSec * 10f, 5f, 100f) : 0f);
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

using System;
using Barotrauma.Items.Components;
using NetClient = Barotrauma.Networking.Client;

namespace AegisEnergyShields
{
    /// <summary>
    /// Wire-level operation codes for Client -&gt; Server <see cref="AegisNetHeader.Control"/> diegetic machine UI controls
    /// and direct Singleplayer calls.
    /// </summary>
    public enum ShieldControlOp : byte
    {
        SetEnabled = 0,
        SetFocusMode = 1,
        SetOvercharge = 2,
        // 3 reserved (removed Phase Stealth)
        SetFixedMode = 4,
        // 5 reserved (removed Silent Mode)
        SetFacingAngle = 6,
        SetRechargeRate = 7,
        TriggerPhaseDischarge = 8,
        SetDomeRadius = 9,
        TurretAddonShipyardInstall = 10,
        TurretAddonShipyardRemove = 11,
        TurretAddonDetach = 12
    }

    /// <summary>
    /// Authoritative control dispatcher connecting Barotrauma-native diegetic UI widgets
    /// (Singleplayer direct calls and Multiplayer <see cref="AegisNetHeader.Control"/> server packets) to
    /// <see cref="PersonalShieldManager"/> and <see cref="SubmarineShieldManager"/>.
    /// </summary>
    public static class ShieldControlDispatcher
    {
        private static readonly object EventLock = new object();

        // NOTE: SelfTests reflects these exact private static field names — do not rename.
        private static Func<Item, ShieldControlOp, float, Character?, ushort, bool>? _onSubmarineControlRequested;
        private static volatile Func<Item, ShieldControlOp, float, Character?, ushort, bool>[] _subControlCache =
            Array.Empty<Func<Item, ShieldControlOp, float, Character?, ushort, bool>>();
        private static double _subControlErrTime = -999.0;
        private static int _subControlErrSuppressed;

        private static Func<Item, ShieldControlOp, float, Character?, bool>? _onPersonalControlRequested;
        private static volatile Func<Item, ShieldControlOp, float, Character?, bool>[] _personalControlCache =
            Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();
        private static double _personalControlErrTime = -999.0;
        private static int _personalControlErrSuppressed;

        /// <summary>Subscribed by <c>SubmarineShieldManager</c> for <c>subshield_console</c> (individual per-unit control).</summary>
        public static event Func<Item, ShieldControlOp, float, Character?, ushort, bool>? OnSubmarineControlRequested
        {
            add { if (value != null) { lock (EventLock) { _subControlCache = ShieldEventHub.CombineAndSnapshot(ref _onSubmarineControlRequested, value); } } }
            remove { if (value != null) { lock (EventLock) { _subControlCache = ShieldEventHub.RemoveAndSnapshot(ref _onSubmarineControlRequested, value); } } }
        }

        /// <summary>Subscribed by <see cref="PersonalShieldManager"/> for all 7 personal shields and deployed Sanctuary Dome.</summary>
        public static event Func<Item, ShieldControlOp, float, Character?, bool>? OnPersonalControlRequested
        {
            add { if (value != null) { lock (EventLock) { _personalControlCache = ShieldEventHub.CombineAndSnapshot(ref _onPersonalControlRequested, value); } } }
            remove { if (value != null) { lock (EventLock) { _personalControlCache = ShieldEventHub.RemoveAndSnapshot(ref _onPersonalControlRequested, value); } } }
        }

        /// <summary>
        /// Returns <c>true</c> only for active, non-reserved <see cref="ShieldControlOp"/> opcodes
        /// (rejecting reserved opcodes <c>3</c>, <c>5</c>, and any out-of-range values &gt; <c>SetDomeRadius</c>).
        /// </summary>
        public static bool IsValidControlOp(ShieldControlOp op)
        {
            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                case ShieldControlOp.SetFocusMode:
                case ShieldControlOp.SetOvercharge:
                case ShieldControlOp.SetFixedMode:
                case ShieldControlOp.SetFacingAngle:
                case ShieldControlOp.SetRechargeRate:
                case ShieldControlOp.TriggerPhaseDischarge:
                case ShieldControlOp.SetDomeRadius:
                case ShieldControlOp.TurretAddonShipyardInstall:
                case ShieldControlOp.TurretAddonShipyardRemove:
                case ShieldControlOp.TurretAddonDetach:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Sanitizes and clamps a raw control payload value according to <paramref name="op"/>.
        /// Rejects NaN/Infinity safely, wraps angles to [0, 360), clamps recharge rates to [0.1, 1.0],
        /// respects configured Sanctuary Dome min/max radius bounds, and normalizes boolean toggles to 0f / 1f.
        /// </summary>
        public static float ClampControlValue(ShieldControlOp op, float value, ShieldDefinition? def = null)
        {
            if (op == ShieldControlOp.SetDomeRadius)
            {
                ShieldDefinitions.ResolveDomeRadiusBounds(def, out float minR, out float maxR, out float defaultR);
                return float.IsFinite(value) ? Math.Clamp(value, minR, maxR) : defaultR;
            }

            if (!float.IsFinite(value))
            {
                if (op == ShieldControlOp.SetRechargeRate) { return 0.1f; }
                return 0f;
            }

            switch (op)
            {
                case ShieldControlOp.SetFacingAngle:
                    return ShieldMath.NormalizeAngleDeg(value);

                case ShieldControlOp.SetRechargeRate:
                    return Math.Clamp(value, 0.1f, 1.0f);

                case ShieldControlOp.SetEnabled:
                case ShieldControlOp.SetFocusMode:
                case ShieldControlOp.SetOvercharge:
                case ShieldControlOp.SetFixedMode:
                case ShieldControlOp.TriggerPhaseDischarge:
                    return value >= 0.5f ? 1f : 0f;

                case ShieldControlOp.TurretAddonShipyardInstall:
                {
                    int rounded = (int)MathF.Round(value);
                    return rounded == (int)TurretAddonTier.Large
                        ? (float)TurretAddonTier.Large
                        : (rounded == (int)TurretAddonTier.Small ? (float)TurretAddonTier.Small : 0f);
                }

                case ShieldControlOp.TurretAddonShipyardRemove:
                case ShieldControlOp.TurretAddonDetach:
                    return 0f;

                default:
                    return 0f;
            }
        }

        /// <summary>
        /// Server-authoritative aim check using <see cref="Character.IsKeyDown(InputType)"/> with
        /// <see cref="InputType.Aim"/> (synced over MP via <c>InputNetFlags.Aim</c>).
        /// Excludes locked hands, climbing, CPR, dragging/picking, pose-locking controllers (beds, periscopes,
        /// turrets, helm/steering consoles, shield console), and <c>!CanAim</c> states.
        /// Never reads <c>HumanoidAnimController.aiming</c>, which Barotrauma clears at the end of
        /// <c>UpdateAnim()</c> before <c>OnServerTick</c> and <c>Character.Draw</c> run.
        /// </summary>
        public static bool IsCharacterAiming(Character? c)
        {
            if (c == null ||
                c.Removed ||
                c.IsDead ||
                c.IsIncapacitated ||
                c.IsRagdolled ||
                c.Stun > 0f ||
                c.LockHands ||
                c.IsClimbing ||
                c.SelectedCharacter != null ||
                c.PickingItem != null ||
                !c.IsKeyDown(InputType.Aim))
            {
                return false;
            }

            var anim = c.AnimController;
            if (anim != null && (!c.CanAim || anim.Anim == AnimController.Animation.CPR))
            {
                return false;
            }

            if (IsItemBlockingAim(c.SelectedItem) || IsItemBlockingAim(c.SelectedSecondaryItem))
            {
                return false;
            }

            return true;
        }

        private static bool IsItemBlockingAim(Item? item)
        {
            if (item == null || item.Removed) { return false; }

            var ctrl = item.GetComponent<Controller>();
            if (ctrl != null && (ctrl.ControlCharacterPose || !ctrl.AllowAiming))
            {
                return true;
            }

            if (item.GetComponent<Steering>() != null || item.GetComponent<Turret>() != null)
            {
                return true;
            }

            if (item.Prefab != null &&
                item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        /// <summary>
        /// Pure testable authorization rule for deployed Sanctuary Dome control:
        /// rejects carried/stowed domes (<c>ParentInventory != null</c>) and rejects hostile teams once
        /// <see cref="ShieldRuntimeState.HasExplicitOwnerTeam"/> is established.
        /// </summary>
        public static bool CanCharacterControlDome(Character? actor, ShieldRuntimeState? domeState)
        {
            if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated)
            {
                return false;
            }
            if (domeState?.Item == null || domeState.Item.Removed || domeState.Item.ParentInventory != null)
            {
                return false;
            }
            if (domeState.HasExplicitOwnerTeam &&
                !ShieldManagerHelpers.IsCharacterFriendlyToTeam(actor, domeState.OwnerTeam))
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Applies Focus Directional Mode on shields that support it (e.g. Base and Heavy 360° cores).
        /// </summary>
        public static void ApplyFocusMode(ShieldRuntimeState? state, bool enabled)
        {
            if (state == null || state.ShieldDef == null) { return; }
            state.FocusMode = enabled && state.ShieldDef.SupportsFocusMode;
        }

        /// <summary>
        /// Returns <c>true</c> if the item identifier is permitted to receive direct UI/packet control commands
        /// (<c>subshield_console</c>, personal shields, and deployed <c>sanctuary_dome_projector</c>).
        /// Returns <c>false</c> for submarine shield hardware (cores, directional emitters, retrofits, breach-seals),
        /// which are managed strictly via <c>subshield_console</c> or <c>ConnectionPanel</c> circuit signals.
        /// </summary>
        internal static bool IsItemDirectlyControllable(string? prefabId)
        {
            if (string.IsNullOrEmpty(prefabId)) { return false; }
            if (prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!ShieldDefinitions.TryGet(prefabId, out var def))
            {
                return false;
            }
            return !def.IsSubmarine;
        }

        /// <summary>
        /// Server-authoritative validation for toggling a turret-mounted Bastion shield via its linked/wired
        /// Periscope (<see cref="Controller"/>). Requires the actor to be alive, conscious, capable of interacting,
        /// actively operating <paramref name="periscope"/>, and <paramref name="periscope"/> targeting the equipped
        /// <paramref name="turret"/>.
        /// </summary>
        public static bool CanCharacterControlTurretViaPeriscope(Character? actor, Item? periscope, Item? turret)
        {
            if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated || !actor.CanInteract)
            {
                return false;
            }
            if (periscope == null || periscope.Removed || turret == null || turret.Removed)
            {
                return false;
            }
            if (!ShieldStateStore.IsTurretShieldAddon(turret))
            {
                return false;
            }

            var ctrl = periscope.GetComponent<Controller>();
            if (ctrl == null) { return false; }

            bool operatingPeriscope =
                ReferenceEquals(actor.SelectedItem, periscope) ||
                ReferenceEquals(actor.SelectedSecondaryItem, periscope) ||
                ReferenceEquals(ctrl.User, actor);
            if (!operatingPeriscope) { return false; }

            Item? focusTarget = Patches.ExteriorMountPatches.ResolvePeriscopeTargetTurretSideEffectFree(periscope);
            return ReferenceEquals(focusTarget, turret);
        }

        /// <summary>
        /// Unified server-authoritative request authorization covering direct items (<see cref="CanCharacterControlItem"/>),
        /// Periscope turret shield toggles (<see cref="CanCharacterControlTurretViaPeriscope"/>), Shipyard Customize-tab
        /// per-turret install/remove requests, and wrench detachment requests.
        /// </summary>
        public static bool CanCharacterControlRequest(
            Character? actor,
            Item? item,
            ShieldControlOp op,
            ushort targetItemId = 0,
            NetClient? netClient = null)
        {
            if (!IsValidControlOp(op) || item == null || item.Removed)
            {
                return false;
            }

            if (op == ShieldControlOp.TurretAddonShipyardInstall)
            {
                if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated) { return false; }
                return SubmarineShieldManager.EvaluateShipyardTurretAddonInstall(item, actor, netClient).CanExecute;
            }

            if (op == ShieldControlOp.TurretAddonShipyardRemove)
            {
                if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated) { return false; }
                return SubmarineShieldManager.EvaluateShipyardTurretAddonRemove(item, actor, netClient).CanExecute;
            }

            if (op == ShieldControlOp.TurretAddonDetach)
            {
                if (actor == null || actor.Removed || actor.IsDead || actor.IsIncapacitated || !actor.CanInteract)
                {
                    return false;
                }
                Item? wrench = Patches.ExteriorMountPatches.FindHeldTurretDetachWrench(actor);
                if (wrench == null) { return false; }
                Item? targetTurret = targetItemId != 0
                    ? Entity.FindEntityByID(targetItemId) as Item
                    : (Patches.ExteriorMountPatches.TryResolveTurretFromInteractable(item, out var resolved) ? resolved : null);
                if (targetTurret == null || !ShieldStateStore.IsTurretShieldAddon(targetTurret)) { return false; }
                var candidate = Patches.ExteriorMountPatches.EvaluateTurretAddonDetach(wrench, actor, item.WorldPosition);
                return candidate.IsReady && ReferenceEquals(candidate.TargetTurret, targetTurret);
            }

            if (op == ShieldControlOp.SetEnabled &&
                targetItemId != 0 &&
                item.GetComponent<Controller>() != null &&
                Entity.FindEntityByID(targetItemId) is Item targetTurretItem)
            {
                return CanCharacterControlTurretViaPeriscope(actor, item, targetTurretItem);
            }

            if (item.Prefab != null &&
                item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                if (targetItemId == 0)
                {
                    return false;
                }
                if (Entity.FindEntityByID(targetItemId) is Item consoleTarget)
                {
                    if (consoleTarget.Removed ||
                        ShieldStateStore.IsTurretShieldAddon(consoleTarget) ||
                        consoleTarget.GetComponent<Turret>() != null)
                    {
                        return false;
                    }
                    if (ShieldStateStore.TryGet(consoleTarget, out var consoleTargetState) &&
                        !SubmarineShieldManager.IsConsoleManageableShield(consoleTargetState))
                    {
                        return false;
                    }
                }
            }

            return CanCharacterControlItem(actor, item);
        }

        /// <summary>
        /// Server-authoritative ownership &amp; interaction reach check for control requests.
        /// Personal wearables require <see cref="Character.HasEquippedItem(Item, bool, InvSlotType)"/>;
        /// <c>subshield_console</c> and deployed Sanctuary Domes require active selection or interaction reach.
        /// Submarine shield generators, emitters, retrofits, and breach-seals are hardware-only (console or circuit controlled)
        /// and always return <c>false</c> for direct character UI/packet control.
        /// </summary>
        public static bool CanCharacterControlItem(Character? ch, Item? item)
        {
            if (ch == null || ch.Removed || ch.IsDead || ch.IsIncapacitated || !ch.CanInteract)
            {
                return false;
            }
            if (item == null || item.Removed || item.Prefab == null)
            {
                return false;
            }

            string id = item.Prefab.Identifier.Value;
            if (!IsItemDirectlyControllable(id))
            {
                return false;
            }

            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                if (!SubmarineShieldManager.IsMountedForConsoleDiscovery(item))
                {
                    return false;
                }
                return ch.IsAnySelectedItem(item) || ch.CanInteractWith(item);
            }

            if (!ShieldDefinitions.TryGet(id, out var def))
            {
                return false;
            }

            if (def.Category == ShieldCategory.PersonalDirectional || def.Category == ShieldCategory.Personal360)
            {
                return PersonalShieldManager.IsItemInValidActiveEquipSlot(ch, item, def);
            }

            // Deployed Sanctuary Dome Projectors: must be placed in world (not in any inventory)
            // and never controllable by hostile teams once owned.
            if (item.ParentInventory != null)
            {
                return false;
            }
            if (ShieldStateStore.TryGet(item, out var domeState) && domeState != null &&
                !CanCharacterControlDome(ch, domeState))
            {
                return false;
            }
            return ch.IsAnySelectedItem(item) || ch.CanInteractWith(item);
        }

        /// <summary>
        /// Applies a sanitized control command authoritatively on Singleplayer or Server,
        /// routing to the owning shield manager and marking state dirty for network sync.
        /// For <c>subshield_console</c>, <paramref name="targetItemId"/> must be a non-zero mounted shield item ID
        /// scoping the command strictly to that unit (<c>0</c> is rejected for console control and used only for direct personal/dome items).
        /// </summary>
        public static bool ApplyControl(
            Item? item,
            ShieldControlOp op,
            float value,
            Character? actor = null,
            ushort targetItemId = 0)
        {
            return ApplyControlInternal(item, op, value, actor, targetItemId, netClient: null);
        }

        /// <summary>
        /// Server-authoritative Shipyard Customize-tab control entry point carrying the requesting
        /// Multiplayer <see cref="NetClient"/> so <c>CampaignMode.TryPurchase</c> and wallet refunds target
        /// the real player's wallet cleanly.
        /// </summary>
        public static bool ApplyShipyardTurretAddonControl(
            Item? turret,
            ShieldControlOp op,
            float value,
            Character? actor = null,
            NetClient? netClient = null)
        {
            if (op != ShieldControlOp.TurretAddonShipyardInstall &&
                op != ShieldControlOp.TurretAddonShipyardRemove)
            {
                return false;
            }
            return ApplyControlInternal(turret, op, value, actor, turret?.ID ?? 0, netClient);
        }

        private static bool ApplyControlInternal(
            Item? item,
            ShieldControlOp op,
            float value,
            Character? actor,
            ushort targetItemId,
            NetClient? netClient)
        {
            if (!IsValidControlOp(op))
            {
                return false;
            }

            if (!AegisShieldsMod.IsAuthoritative || item == null || item.Removed || item.Prefab == null)
            {
                return false;
            }

            // Shipyard per-turret Bastion Shield Add-on install/remove
            if (op == ShieldControlOp.TurretAddonShipyardInstall)
            {
                return SubmarineShieldManager.TryExecuteShipyardTurretAddonInstall(item, actor, netClient, out _);
            }
            if (op == ShieldControlOp.TurretAddonShipyardRemove)
            {
                return SubmarineShieldManager.TryExecuteShipyardTurretAddonRemove(item, actor, netClient, out _);
            }

            // Explicit wrench detachment request
            if (op == ShieldControlOp.TurretAddonDetach)
            {
                if (actor == null) { return false; }
                Item? wrench = Patches.ExteriorMountPatches.FindHeldTurretDetachWrench(actor);
                if (wrench == null) { return false; }
                return Patches.ExteriorMountPatches.TryDetachTurretAddonWithWrench(wrench, actor, item.WorldPosition, out _);
            }

            // Periscope HUD button toggle for turret-mounted Bastion shield
            if (op == ShieldControlOp.SetEnabled &&
                targetItemId != 0 &&
                item.GetComponent<Controller>() != null)
            {
                Item? targetTurret = Entity.FindEntityByID(targetItemId) as Item;
                if (targetTurret == null || targetTurret.Removed || !ShieldStateStore.IsTurretShieldAddon(targetTurret))
                {
                    return false;
                }
                if (actor != null && !CanCharacterControlTurretViaPeriscope(actor, item, targetTurret))
                {
                    return false;
                }
                float clampedPeriscopeVal = ClampControlValue(op, value, null);
                return InvokeSubHandlers(_subControlCache, item, op, clampedPeriscopeVal, actor, targetItemId);
            }

            if (actor != null && !CanCharacterControlItem(actor, item))
            {
                return false;
            }

            string id = item.Prefab.Identifier.Value;
            ShieldDefinitions.TryGet(id, out var itemDef);
            float clamped = ClampControlValue(op, value, itemDef);
            bool handled = false;

            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                handled = InvokeSubHandlers(_subControlCache, item, op, clamped, actor, targetItemId);
            }
            else if (itemDef != null && itemDef.IsSubmarine)
            {
                // Hardware-only: reject direct submarine shield control even without an actor
                return false;
            }
            else if (itemDef != null && itemDef.IsPersonal)
            {
                handled = InvokeHandlers(_personalControlCache, item, op, clamped, actor);
            }

            if (handled && ShieldStateStore.TryGet(item, out var state))
            {
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
            }

            return handled;
        }

        internal readonly struct IsolatedTestScope : IDisposable
        {
            private readonly bool _active;
            private readonly Func<Item, ShieldControlOp, float, Character?, ushort, bool>? _sub;
            private readonly Func<Item, ShieldControlOp, float, Character?, ushort, bool>[] _subCache;
            private readonly Func<Item, ShieldControlOp, float, Character?, bool>? _personal;
            private readonly Func<Item, ShieldControlOp, float, Character?, bool>[] _personalCache;

            internal IsolatedTestScope(bool active)
            {
                _active = active;
                lock (EventLock)
                {
                    _sub = _onSubmarineControlRequested;
                    _subCache = _subControlCache;
                    _personal = _onPersonalControlRequested;
                    _personalCache = _personalControlCache;

                    _onSubmarineControlRequested = null;
                    _subControlCache = Array.Empty<Func<Item, ShieldControlOp, float, Character?, ushort, bool>>();
                    _onPersonalControlRequested = null;
                    _personalControlCache = Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();
                    _subControlErrTime = -999.0;
                    _subControlErrSuppressed = 0;
                    _personalControlErrTime = -999.0;
                    _personalControlErrSuppressed = 0;
                }
            }

            public void Dispose()
            {
                if (!_active) { return; }
                lock (EventLock)
                {
                    _onSubmarineControlRequested = _sub;
                    _subControlCache = _subCache;
                    _onPersonalControlRequested = _personal;
                    _personalControlCache = _personalCache;
                    _subControlErrTime = -999.0;
                    _subControlErrSuppressed = 0;
                    _personalControlErrTime = -999.0;
                    _personalControlErrSuppressed = 0;
                }
            }
        }

        internal static IsolatedTestScope BeginIsolatedTestScope() => new IsolatedTestScope(true);

        public static void ClearSubscribers()
        {
            lock (EventLock)
            {
                _onSubmarineControlRequested = null;
                _subControlCache = Array.Empty<Func<Item, ShieldControlOp, float, Character?, ushort, bool>>();
                _onPersonalControlRequested = null;
                _personalControlCache = Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();
                _subControlErrTime = -999.0;
                _subControlErrSuppressed = 0;
                _personalControlErrTime = -999.0;
                _personalControlErrSuppressed = 0;
            }
        }

        private static bool InvokeSubHandlers(
            Func<Item, ShieldControlOp, float, Character?, ushort, bool>[] handlers,
            Item item,
            ShieldControlOp op,
            float value,
            Character? actor,
            ushort targetItemId)
        {
            if (handlers.Length == 0) { return false; }
            bool anyHandled = false;
            for (int i = 0; i < handlers.Length; i++)
            {
                try
                {
                    if (handlers[i](item, op, value, actor, targetItemId))
                    {
                        anyHandled = true;
                    }
                }
                catch (Exception ex)
                {
                    ShieldEventHub.LogThrottledHandlerError(
                        $"ShieldControlDispatcher({op})",
                        ex,
                        ref _subControlErrTime,
                        ref _subControlErrSuppressed);
                }
            }
            return anyHandled;
        }

        private static bool InvokeHandlers(
            Func<Item, ShieldControlOp, float, Character?, bool>[] handlers,
            Item item,
            ShieldControlOp op,
            float value,
            Character? actor)
        {
            if (handlers.Length == 0) { return false; }
            bool anyHandled = false;
            for (int i = 0; i < handlers.Length; i++)
            {
                try
                {
                    if (handlers[i](item, op, value, actor))
                    {
                        anyHandled = true;
                    }
                }
                catch (Exception ex)
                {
                    ShieldEventHub.LogThrottledHandlerError(
                        $"ShieldControlDispatcher({op})",
                        ex,
                        ref _personalControlErrTime,
                        ref _personalControlErrSuppressed);
                }
            }
            return anyHandled;
        }
    }
}

using System;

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
        SetDomeRadius = 9
    }

    /// <summary>
    /// Authoritative control dispatcher connecting Barotrauma-native diegetic UI widgets
    /// (Singleplayer direct calls and Multiplayer <see cref="AegisNetHeader.Control"/> server packets) to
    /// <see cref="PersonalShieldManager"/> and <see cref="SubmarineShieldManager"/>.
    /// </summary>
    public static class ShieldControlDispatcher
    {
        private static readonly object EventLock = new object();

        private static Func<Item, ShieldControlOp, float, Character?, bool>? _onSubmarineControlRequested;
        private static Func<Item, ShieldControlOp, float, Character?, bool>[] _subControlCache =
            Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();

        private static Func<Item, ShieldControlOp, float, Character?, bool>? _onPersonalControlRequested;
        private static Func<Item, ShieldControlOp, float, Character?, bool>[] _personalControlCache =
            Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();

        /// <summary>Subscribed by <c>SubmarineShieldManager</c> for submarine/outpost shields and <c>subshield_console</c>.</summary>
        public static event Func<Item, ShieldControlOp, float, Character?, bool>? OnSubmarineControlRequested
        {
            add { Subscribe(ref _onSubmarineControlRequested, ref _subControlCache, value); }
            remove { Unsubscribe(ref _onSubmarineControlRequested, ref _subControlCache, value); }
        }

        /// <summary>Subscribed by <see cref="PersonalShieldManager"/> for all 5 personal shields and deployed Sanctuary Dome.</summary>
        public static event Func<Item, ShieldControlOp, float, Character?, bool>? OnPersonalControlRequested
        {
            add { Subscribe(ref _onPersonalControlRequested, ref _personalControlCache, value); }
            remove { Unsubscribe(ref _onPersonalControlRequested, ref _personalControlCache, value); }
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
                ShieldDefinition? domeDef = def;
                if (domeDef == null)
                {
                    ShieldDefinitions.TryGet(ShieldDefinitions.IdSanctuaryDome, out domeDef);
                }
                float minR = domeDef != null && domeDef.MinRadiusPx > 1f ? domeDef.MinRadiusPx : 100f;
                float maxR = domeDef != null && domeDef.MaxRadiusPx >= minR ? domeDef.MaxRadiusPx : 280f;
                float defaultR = domeDef != null && domeDef.RadiusPx > 1f
                    ? Math.Clamp(domeDef.RadiusPx, minR, maxR)
                    : Math.Clamp(ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx, minR, maxR);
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

                default:
                    return 0f;
            }
        }

        /// <summary>
        /// Server-authoritative aim check using <see cref="Character.IsKeyDown(InputType)"/> with
        /// <see cref="InputType.Aim"/> (synced over MP via <c>InputNetFlags.Aim</c>).
        /// Never reads <c>HumanoidAnimController.aiming</c>, which Barotrauma clears at the end of
        /// <c>UpdateAnim()</c> before <c>OnServerTick</c> and <c>Character.Draw</c> run.
        /// </summary>
        public static bool IsCharacterAiming(Character? c)
        {
            return c != null &&
                   !c.Removed &&
                   !c.IsDead &&
                   !c.IsIncapacitated &&
                   !c.IsRagdolled &&
                   c.Stun <= 0f &&
                   c.IsKeyDown(InputType.Aim);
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
        /// Server-authoritative ownership &amp; interaction reach check for control requests.
        /// Personal wearables require <see cref="Character.HasEquippedItem(Item, bool, InvSlotType)"/>;
        /// submarine shields, consoles, and deployed Sanctuary Domes require active selection or interaction reach.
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
            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return ch.IsAnySelectedItem(item) || ch.CanInteractWith(item);
            }

            if (!ShieldDefinitions.TryGet(id, out var def))
            {
                return false;
            }

            if (def.Category == ShieldCategory.PersonalDirectional || def.Category == ShieldCategory.Personal360)
            {
                return ch.HasEquippedItem(item);
            }

            // Submarine shields, breach-seals, and deployed Sanctuary Dome Projectors
            return ch.IsAnySelectedItem(item) || ch.CanInteractWith(item);
        }

        /// <summary>
        /// Applies a sanitized control command authoritatively on Singleplayer or Server,
        /// routing to the owning shield manager and marking state dirty for network sync.
        /// </summary>
        public static bool ApplyControl(Item? item, ShieldControlOp op, float value, Character? actor = null)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || item.Removed || item.Prefab == null)
            {
                return false;
            }

            if (actor != null && !CanCharacterControlItem(actor, item))
            {
                return false;
            }

            string id = item.Prefab.Identifier.Value;
            ShieldDefinitions.TryGet(id, out var itemDef);
            float clamped = ClampControlValue(op, value, itemDef);
            bool handled = false;

            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase) ||
                (itemDef != null && itemDef.IsSubmarine))
            {
                handled = InvokeHandlers(_subControlCache, item, op, clamped, actor);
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

        public static void ClearSubscribers()
        {
            lock (EventLock)
            {
                _onSubmarineControlRequested = null;
                _subControlCache = Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();
                _onPersonalControlRequested = null;
                _personalControlCache = Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>();
            }
        }

        private static void Subscribe(
            ref Func<Item, ShieldControlOp, float, Character?, bool>? multicast,
            ref Func<Item, ShieldControlOp, float, Character?, bool>[] cache,
            Func<Item, ShieldControlOp, float, Character?, bool>? handler)
        {
            if (handler == null) { return; }
            lock (EventLock)
            {
                multicast = (Func<Item, ShieldControlOp, float, Character?, bool>?)Delegate.Combine(multicast, handler);
                cache = BuildSnapshot(multicast);
            }
        }

        private static void Unsubscribe(
            ref Func<Item, ShieldControlOp, float, Character?, bool>? multicast,
            ref Func<Item, ShieldControlOp, float, Character?, bool>[] cache,
            Func<Item, ShieldControlOp, float, Character?, bool>? handler)
        {
            if (handler == null) { return; }
            lock (EventLock)
            {
                multicast = (Func<Item, ShieldControlOp, float, Character?, bool>?)Delegate.Remove(multicast, handler);
                cache = BuildSnapshot(multicast);
            }
        }

        private static Func<Item, ShieldControlOp, float, Character?, bool>[] BuildSnapshot(
            Func<Item, ShieldControlOp, float, Character?, bool>? multicast)
        {
            if (multicast == null) { return Array.Empty<Func<Item, ShieldControlOp, float, Character?, bool>>(); }
            Delegate[] raw = multicast.GetInvocationList();
            var arr = new Func<Item, ShieldControlOp, float, Character?, bool>[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                arr[i] = (Func<Item, ShieldControlOp, float, Character?, bool>)raw[i];
            }
            return arr;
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
                    AegisShieldsMod.LogError($"ShieldControlDispatcher handler error ({op}): {ex.Message}");
                }
            }
            return anyHandled;
        }
    }
}

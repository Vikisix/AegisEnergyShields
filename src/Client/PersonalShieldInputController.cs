using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-side personal shield keyboard/mouse-side-button input controller, native Settings Escape
    /// capture guard (<see cref="PluginHandleEscapeKeyDelegate"/>), and native equipped-slot tooltip
    /// enricher (<see cref="PluginItemSlotGetTooltipDelegate"/>).
    /// Dispatches all state changes through <see cref="ShieldClientNet.SendOrApplyControl"/> (zero new packets).
    /// </summary>
    internal sealed class PersonalShieldInputController
    {
        public static PersonalShieldInputController? Instance { get; private set; }

        private static ushort _pendingCrushConfirmItemId;
        private static double _pendingCrushConfirmUntil;

        private bool _initialized;
        private bool _escapeHookRegistered;
        private bool _slotTooltipHookRegistered;

        /// <summary>Timestamp (<see cref="Timing.TotalTime"/>) of the last user-initiated hotkey or HUD toggle/discharge.</summary>
        public static double LastUserShieldInteractionTime { get; private set; } = -999.0;

        /// <summary>Returns <c>true</c> while <paramref name="itemId"/> is within its 0.65 s crush-depth confirm-OFF window.</summary>
        public static bool IsCrushDepthConfirmPending(ushort itemId, double now) =>
            PersonalShieldInputPolicy.IsConfirmPending(itemId, now, _pendingCrushConfirmItemId, _pendingCrushConfirmUntil);

        /// <summary>Records an explicit docked-HUD click interaction (keeps AutoHideNominal awake and clears pending depth prompts).</summary>
        public static void NotifyHudClickInteraction(ushort itemId)
        {
            LastUserShieldInteractionTime = Timing.TotalTime;
            if (itemId != 0 && _pendingCrushConfirmItemId == itemId)
            {
                _pendingCrushConfirmItemId = 0;
                _pendingCrushConfirmUntil = 0.0;
            }
        }

        /// <summary>
        /// Returns the localized Barotrauma native FireMode key label for an installed <c>aegis_prosthetic_arm</c>
        /// (<see cref="InputType.PreviousFireMode"/> for <c>LeftHandProsthetic</c>,
        /// <see cref="InputType.NextFireMode"/> for <c>RightHandProsthetic</c>), matching vanilla <see cref="SwappableProsthetic"/>.
        /// </summary>
        public static string GetProstheticArmKeyLabel(Item item, Character? wearer)
        {
            if (item == null || item.Removed)
            {
                return string.Empty;
            }

            InvSlotType slot = ResolveInstalledProstheticSlot(item, wearer);
            if (slot != InvSlotType.LeftHandProsthetic && slot != InvSlotType.RightHandProsthetic)
            {
                return string.Empty;
            }

            InputType inputType = slot == InvSlotType.LeftHandProsthetic
                ? InputType.PreviousFireMode
                : InputType.NextFireMode;

            try
            {
                string keyText = GameSettings.CurrentConfig.KeyMap.KeyBindText(inputType).Value;
                if (!string.IsNullOrWhiteSpace(keyText) &&
                    !keyText.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    return keyText;
                }
            }
            catch
            {
                // Fallback when GameSettings.CurrentConfig is unavailable in headless runs
            }

            return inputType == InputType.PreviousFireMode ? "N" : "M";
        }

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            ResetTransientState();

            ShieldEventHub.OnClientTick += HandleClientTick;
            ShieldEventHub.OnRoundStarted += HandleRoundBoundary;
            ShieldEventHub.OnRoundEnded += HandleRoundBoundary;

            RegisterSimpleHooks();
        }

        public void OnLoadCompleted()
        {
            if (!_initialized) { return; }
            RegisterSimpleHooks();
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnClientTick -= HandleClientTick;
            ShieldEventHub.OnRoundStarted -= HandleRoundBoundary;
            ShieldEventHub.OnRoundEnded -= HandleRoundBoundary;

            DeregisterSimpleHooks();
            AegisKeyBindSetting.CancelActiveCapture();
            ResetTransientState();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private static void ResetTransientState()
        {
            _pendingCrushConfirmItemId = 0;
            _pendingCrushConfirmUntil = 0.0;
            LastUserShieldInteractionTime = -999.0;
        }

        private void HandleRoundBoundary()
        {
            ResetTransientState();
        }

        private void RegisterSimpleHooks()
        {
            var hooks = AegisServices.SimpleHooks;
            if (hooks == null) { return; }

            if (!_escapeHookRegistered)
            {
                try
                {
                    hooks.RegisterHook<PluginHandleEscapeKeyDelegate>(HandleEscapeKeyHook);
                    _escapeHookRegistered = true;
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogWarning($"PersonalShieldInputController failed to register Escape hook: {ex.Message}");
                }
            }

            if (!_slotTooltipHookRegistered)
            {
                try
                {
                    hooks.RegisterHook<PluginItemSlotGetTooltipDelegate>(HandleItemSlotGetTooltipHook);
                    _slotTooltipHookRegistered = true;
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogWarning($"PersonalShieldInputController failed to register SlotTooltip hook: {ex.Message}");
                }
            }
        }

        private void DeregisterSimpleHooks()
        {
            var hooks = AegisServices.SimpleHooks;
            if (hooks == null)
            {
                _escapeHookRegistered = false;
                _slotTooltipHookRegistered = false;
                return;
            }

            if (_escapeHookRegistered)
            {
                _escapeHookRegistered = false;
                try { hooks.DeregisterHook<PluginHandleEscapeKeyDelegate>(HandleEscapeKeyHook); }
                catch { }
            }

            if (_slotTooltipHookRegistered)
            {
                _slotTooltipHookRegistered = false;
                try { hooks.DeregisterHook<PluginItemSlotGetTooltipDelegate>(HandleItemSlotGetTooltipHook); }
                catch { }
            }
        }

        private static bool HandleEscapeKeyHook()
        {
            // Consumes Escape before GameMain.Update -> GUI.TogglePauseMenu() so cancelling key capture
            // never dismisses SettingsMenu or the in-game Pause Menu.
            return AegisKeyBindSetting.CancelActiveCapture();
        }

        private void HandleClientTick(float deltaTime)
        {
            if (!_initialized) { return; }

            double now = Timing.TotalTime;
            if (_pendingCrushConfirmItemId != 0 && now > _pendingCrushConfirmUntil)
            {
                _pendingCrushConfirmItemId = 0;
                _pendingCrushConfirmUntil = 0.0;
            }

            if (!CanProcessGameplayHotkeys(out Character? controlled))
            {
                return;
            }

            Character ch = controlled!;
            bool inPoseLockingController = IsOperatingPoseLockingController(ch);

            // 1. Native FireMode toggles (PreviousFireMode=N / NextFireMode=M) for aegis_prosthetic_arm
            HandleProstheticArmFireModeInputs(ch, now);

            // 2. Custom mod keybinds (skipped while seated at pose-locking controllers like AbyssalDrones console / periscopes)
            if (inPoseLockingController)
            {
                return;
            }

            AegisKeyBindSetting? toggleSetting = ShieldDefinitions.PersonalShieldToggleKeySetting;
            if (toggleSetting != null && toggleSetting.IsHit())
            {
                HandlePrimaryShieldToggleHotkey(ch, now);
            }

            AegisKeyBindSetting? dischargeSetting = ShieldDefinitions.VanguardDischargeKeySetting;
            if (dischargeSetting != null && dischargeSetting.IsHit())
            {
                HandleVanguardDischargeHotkey(ch, now);
            }
        }

        private static bool CanProcessGameplayHotkeys(out Character? controlled)
        {
            controlled = null;

            if (Screen.Selected != GameMain.GameScreen)
            {
                return false;
            }

            if (Character.DisableControls ||
                GUI.InputBlockingMenuOpen ||
                GUI.PauseMenuOpen ||
                GUI.SettingsMenuOpen ||
                DebugConsole.IsOpen ||
                ConversationAction.IsDialogOpen ||
                AegisKeyBindSetting.IsAnyCapturing)
            {
                return false;
            }

            if (GUI.KeyboardDispatcher != null && GUI.KeyboardDispatcher.Subscriber != null)
            {
                return false;
            }

            Character? ch = Character.Controlled;
            if (ch == null || ch.Removed || ch.IsDead || ch.IsIncapacitated || ch.Inventory == null)
            {
                return false;
            }

            controlled = ch;
            return true;
        }

        private static bool IsOperatingPoseLockingController(Character ch)
        {
            Item? sel = ch.SelectedItem;
            if (sel != null && !sel.Removed &&
                sel.GetComponent<Controller>() is { ControlCharacterPose: true })
            {
                return true;
            }

            Item? sec = ch.SelectedSecondaryItem;
            if (sec != null && !sec.Removed &&
                sec.GetComponent<Controller>() is { ControlCharacterPose: true })
            {
                return true;
            }

            return false;
        }

        private static void HandlePrimaryShieldToggleHotkey(Character ch, double now)
        {
            Item? targetItem = PersonalShieldInputPolicy.ResolvePrimaryToggleTarget(ch, out InvSlotType matchedSlot);
            if (targetItem == null || targetItem.Removed)
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(targetItem);
            if (state?.ShieldDef == null)
            {
                return;
            }

            bool nextEnabled = !state.IsEnabled;

            // Universal emergency crush-depth double-tap confirmation guard (Vanguard 4000m, Combat Suit 6000m, Abyssal Suit 7000m)
            bool requiresConfirm = false;
            if (!nextEnabled && state.ShieldDef.EmergencyPressureProtectionMeters > 0f && !ch.IsImmuneToPressure)
            {
                bool inWaterOrLethalPressure =
                    ch.InWater ||
                    ch.CurrentHull == null ||
                    ch.CurrentHull.LethalPressure > 0f;
                float currentDepthMeters = ResolveCharacterDepthMeters(ch);
                float wearableBaseDepth = ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(ch);

                requiresConfirm = PersonalShieldInputPolicy.ShouldRequireCrushDepthConfirm(
                    state.ShieldDef.EmergencyPressureProtectionMeters,
                    state.IsEnabled,
                    state.IsOperational,
                    inWaterOrLethalPressure,
                    currentDepthMeters,
                    wearableBaseDepth);
            }

            if (!PersonalShieldInputPolicy.EvaluateConfirmTap(
                targetItem.ID,
                requiresConfirm,
                now,
                ref _pendingCrushConfirmItemId,
                ref _pendingCrushConfirmUntil))
            {
                // First tap armed the 0.65 s confirm window: wake AutoHideNominal HUD, warn audibly, and flash slot amber
                LastUserShieldInteractionTime = now;
                ShieldClientNet.PlayShieldEventSound(targetItem.ID, "BucklerRetract", ch.WorldPosition, 0.78f, 1.35f);
                FlashInventorySlot(ch.Inventory, matchedSlot, GUIStyle.Orange.Value);
                return;
            }

            LastUserShieldInteractionTime = now;
            if (ShieldClientNet.SendOrApplyControl(targetItem, ShieldControlOp.SetEnabled, nextEnabled ? 1f : 0f))
            {
                if (!AegisShieldsMod.IsAuthoritative)
                {
                    ShieldClientNet.PlayShieldEventSound(
                        targetItem.ID,
                        "ActivateToggle",
                        ch.WorldPosition,
                        0.72f,
                        nextEnabled ? 1.06f : 0.86f);
                }
                FlashInventorySlot(ch.Inventory, matchedSlot, nextEnabled ? state.ShieldDef.ShieldColor : GUIStyle.Orange.Value);
            }
        }

        private static void HandleProstheticArmFireModeInputs(Character ch, double now)
        {
            if (ch.LockHands || ch.IsIncapacitated || ch.Inventory == null)
            {
                return;
            }

            bool prevHit = PlayerInput.KeyHit(InputType.PreviousFireMode);
            bool nextHit = PlayerInput.KeyHit(InputType.NextFireMode);
            if (!prevHit && !nextHit)
            {
                return;
            }

            if (prevHit)
            {
                TryToggleProstheticInSlot(ch, InvSlotType.LeftHandProsthetic, now);
            }
            if (nextHit)
            {
                TryToggleProstheticInSlot(ch, InvSlotType.RightHandProsthetic, now);
            }
        }

        private static void TryToggleProstheticInSlot(Character ch, InvSlotType prostheticSlot, double now)
        {
            Item? item = ch.Inventory?.GetItemInLimbSlot(prostheticSlot);
            if (item == null || item.Removed || !PersonalShieldManager.IsProstheticShieldItem(item))
            {
                return;
            }

            if (IsAnotherItemTakingFireModeInput(ch, item))
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state?.ShieldDef == null)
            {
                return;
            }

            bool nextEnabled = !state.IsEnabled;
            LastUserShieldInteractionTime = now;

            if (ShieldClientNet.SendOrApplyControl(item, ShieldControlOp.SetEnabled, nextEnabled ? 1f : 0f))
            {
                if (!AegisShieldsMod.IsAuthoritative)
                {
                    ShieldClientNet.PlayShieldEventSound(
                        item.ID,
                        "ActivateToggle",
                        ch.WorldPosition,
                        0.72f,
                        nextEnabled ? 1.06f : 0.86f);
                }
                FlashInventorySlot(ch.Inventory, prostheticSlot, nextEnabled ? state.ShieldDef.ShieldColor : GUIStyle.Orange.Value);
            }
        }

        private static void HandleVanguardDischargeHotkey(Character ch, double now)
        {
            Item? outer = ch.Inventory?.GetItemInLimbSlot(InvSlotType.OuterClothes);
            if (outer == null || outer.Removed)
            {
                return;
            }

            if (!ShieldDefinitions.TryGet(outer, out ShieldDefinition? def) ||
                def == null ||
                def.PhaseDischargeRadiusPx <= 0f)
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(outer);
            if (state == null ||
                !state.IsEnabled ||
                !state.HasPower ||
                state.IsEmpDisrupted ||
                state.IsInterferenceDisabled ||
                state.PhaseCharge < 35f)
            {
                return;
            }

            LastUserShieldInteractionTime = now;
            if (ShieldClientNet.SendOrApplyControl(outer, ShieldControlOp.TriggerPhaseDischarge, 1f))
            {
                FlashInventorySlot(ch.Inventory, InvSlotType.OuterClothes, def.ShieldColor);
            }
        }

        /// <summary>
        /// Mirrors vanilla <see cref="SwappableProsthetic.IsAnotherItemTakingFireModeInput"/> without requiring a
        /// <see cref="SwappableProsthetic"/> component on <c>aegis_prosthetic_arm</c>.
        /// </summary>
        private static bool IsAnotherItemTakingFireModeInput(Character character, Item prostheticItem)
        {
            var selectedCi = character.SelectedItem?.GetComponent<CustomInterface>();
            if (selectedCi?.GetKeyBinds != null)
            {
                foreach (InputType bind in selectedCi.GetKeyBinds)
                {
                    if (bind == InputType.NextFireMode || bind == InputType.PreviousFireMode)
                    {
                        return true;
                    }
                }
            }

            if (character.HeldItems != null)
            {
                foreach (Item held in character.HeldItems)
                {
                    if (held == null || held.Removed || ReferenceEquals(held, prostheticItem))
                    {
                        continue;
                    }
                    if (held.GetComponent<Sprayer>() != null)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static InvSlotType ResolveInstalledProstheticSlot(Item item, Character? wearer)
        {
            CharacterInventory? inv = wearer?.Inventory ?? (item.ParentInventory as CharacterInventory);
            if (inv == null)
            {
                return InvSlotType.None;
            }

            if (ReferenceEquals(inv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic), item))
            {
                return InvSlotType.LeftHandProsthetic;
            }
            if (ReferenceEquals(inv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), item))
            {
                return InvSlotType.RightHandProsthetic;
            }
            return InvSlotType.None;
        }

        private static float ResolveCharacterDepthMeters(Character ch)
        {
            try
            {
                if (Level.Loaded != null)
                {
                    float d = Level.Loaded.GetRealWorldDepth(ch.WorldPosition.Y);
                    if (float.IsFinite(d)) { return Math.Max(0f, d); }
                }
                if (ch.Submarine != null && float.IsFinite(ch.Submarine.RealWorldDepth))
                {
                    return Math.Max(0f, ch.Submarine.RealWorldDepth);
                }
            }
            catch { }
            return 0f;
        }

        private static void FlashInventorySlot(CharacterInventory? inv, InvSlotType slotType, Color highlightColor)
        {
            if (inv == null || slotType == InvSlotType.None) { return; }
            try
            {
                int slotIdx = inv.FindLimbSlot(slotType);
                if (slotIdx >= 0 && inv.visualSlots != null && slotIdx < inv.visualSlots.Length && inv.visualSlots[slotIdx] != null)
                {
                    inv.visualSlots[slotIdx].ShowBorderHighlight(highlightColor, 0.1f, 0.9f, 0.5f);
                }
                else
                {
                    SwappableProsthetic.FlashSlot(inv, slotType);
                }
            }
            catch { }
        }

        // ---- Native Barotrauma v1.15 Equipped-Slot Tooltip Hook ----

        private static void HandleItemSlotGetTooltipHook(
            ref LocalizedString existingTooltip,
            Item item,
            IEnumerable<Item> itemsInSlot,
            Character character)
        {
            if (item == null || item.Removed) { return; }
            if (!ShieldDefinitions.TryGet(item, out ShieldDefinition? def) || def == null) { return; }
            if (!def.IsPersonal || def.Category == ShieldCategory.DeployableDome) { return; }

            Character? owner = character ?? (item.ParentInventory?.Owner as Character);
            if (owner == null || owner.Removed || !PersonalShieldManager.IsItemInValidActiveEquipSlot(owner, item, def))
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return; }

            int hpInt = (int)Math.Round(Math.Max(0f, state.CurrentHp));
            int maxHpInt = (int)Math.Round(Math.Max(1f, state.MaxHp));
            int pctInt = (int)Math.Round(Math.Clamp(state.NormalizedCharge, 0f, 1f) * 100f);
            string batStr = FormatContainedBatteryPct(item);

            string statusTemplate = ResolveLoc(
                "shield.ui.slottip.status",
                "Shield: {hp}/{max} ({pct}%) · Battery {bat}%");
            string statusLine = statusTemplate
                .Replace("{hp}", hpInt.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{max}", maxHpInt.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{pct}", pctInt.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{bat}", batStr, StringComparison.Ordinal);

            string append = $"\n‖color:gui.blue‖{statusLine}‖end‖";

            string toggleKey = PersonalShieldManager.IsProstheticShieldDef(def)
                ? GetProstheticArmKeyLabel(item, owner)
                : (ReferenceEquals(PersonalShieldInputPolicy.ResolvePrimaryToggleTarget(owner), item)
                    ? ShieldDefinitions.GetPersonalShieldToggleKeyDisplay()
                    : string.Empty);

            if (!string.IsNullOrEmpty(toggleKey))
            {
                string toggleTemplate = ResolveLoc("shield.ui.slottip.toggle", "[{key}] Toggle shield");
                string toggleLine = toggleTemplate
                    .Replace("{key}", toggleKey, StringComparison.Ordinal)
                    .Replace("[key]", toggleKey, StringComparison.Ordinal);
                append += $"\n‖color:gui.orange‖{toggleLine}‖end‖";
            }

            if (def.PhaseDischargeRadiusPx > 0f)
            {
                string dischargeKey = ShieldDefinitions.GetVanguardDischargeKeyDisplay();
                if (!string.IsNullOrEmpty(dischargeKey))
                {
                    string dischargeTemplate = ResolveLoc("shield.ui.slottip.discharge", "[{key}] Phase Discharge");
                    string dischargeLine = dischargeTemplate
                        .Replace("{key}", dischargeKey, StringComparison.Ordinal)
                        .Replace("[key]", dischargeKey, StringComparison.Ordinal);
                    append += $"\n‖color:gui.orange‖{dischargeLine}‖end‖";
                }
            }

            existingTooltip = string.IsNullOrEmpty(existingTooltip?.Value)
                ? (LocalizedString)append.TrimStart('\n')
                : existingTooltip + append;
        }

        private static string FormatContainedBatteryPct(Item item)
        {
            try
            {
                var container = item.GetComponent<ItemContainer>();
                var inv = container?.Inventory;
                if (inv == null) { return "--"; }

                float sum = 0f;
                int count = 0;
                int cap = inv.Capacity;
                for (int i = 0; i < cap; i++)
                {
                    Item? contained = inv.GetItemAt(i);
                    if (contained == null || contained.Removed || !PersonalShieldManager.IsBatteryCell(contained))
                    {
                        continue;
                    }
                    sum += Math.Clamp(contained.ConditionPercentage, 0f, 100f);
                    count++;
                }

                return count > 0 ? ((int)Math.Round(sum / count)).ToString(CultureInfo.InvariantCulture) : "--";
            }
            catch
            {
                return "--";
            }
        }

        private static string ResolveLoc(string key, string fallback)
        {
            try
            {
                string val = TextManager.Get(key).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
            catch { }
            return fallback;
        }
    }
}

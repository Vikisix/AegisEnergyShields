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
    /// Client-side personal &amp; turret shield keyboard/mouse-button input controller, native Settings Escape
    /// capture guard (<see cref="PluginHandleEscapeKeyDelegate"/>), native Settings -&gt; Controls keybind
    /// shortcut footer, MP client-local settings persistence guard, vanilla-exact inline
    /// <see cref="Quality.AddTooltipInfo"/> custom stat postfix, and native equipped-slot tooltip
    /// enricher (<see cref="PluginItemSlotGetTooltipDelegate"/>).
    /// Dispatches all state changes through <see cref="ShieldClientNet.SendOrApplyControl"/> (zero new packets).
    /// </summary>
    internal sealed class PersonalShieldInputController
    {
        public static PersonalShieldInputController? Instance { get; private set; }

        private const double TurretToggleDebounceSec = 0.25;

        private static ushort _pendingCrushConfirmItemId;
        private static double _pendingCrushConfirmUntil;
        private static double _lastTurretToggleTime = -999.0;

        private readonly List<WeakReference<GUIFrame>> _trackedControlsFooters =
            new List<WeakReference<GUIFrame>>(4);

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

            RegisterSettingsMenuPatches(harmony);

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
            DisposeControlsTabFooters();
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
            _lastTurretToggleTime = -999.0;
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
            // Consumes Escape ONLY while actively capturing on Settings -> Mod Settings so cancelling
            // key capture never dismisses SettingsMenu/Pause Menu, while switching tabs cleanly drops
            // any stale capture without swallowing Escape.
            return AegisKeyBindSetting.CancelActiveCaptureIfOnModSettings();
        }

        private void HandleClientTick(float deltaTime)
        {
            if (!_initialized) { return; }

            if (AegisKeyBindSetting.IsAnyCapturing && !AegisKeyBindSetting.IsModSettingsTabActive())
            {
                AegisKeyBindSetting.CancelActiveCapture();
            }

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

            // 1. Native FireMode toggles (PreviousFireMode=N / NextFireMode=M) for aegis_prosthetic_arm
            HandleProstheticArmFireModeInputs(ch, now);

            // 2. While operating a Bastion-equipped turret controller (including modded periscopes without
            //    <limbposition> / ControlCharacterPose), route dedicated TurretShieldToggleKey and skip
            //    personal shield hotkeys cleanly.
            if (TryResolveOperatedBastionTurret(ch, out Item? operatedPeriscope, out Item? operatedTurret))
            {
                TryHandleTurretShieldHotkey(operatedPeriscope!, operatedTurret!, now);
                return;
            }

            if (IsOperatingPoseLockingController(ch))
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

        private static void TryHandleTurretShieldHotkey(Item periscope, Item turret, double now)
        {
            AegisKeyBindSetting? turretKey = ShieldDefinitions.TurretShieldToggleKeySetting;
            if (turretKey == null || !turretKey.IsHit())
            {
                return;
            }

            if (_lastTurretToggleTime >= 0.0 &&
                now >= _lastTurretToggleTime &&
                (now - _lastTurretToggleTime) < TurretToggleDebounceSec)
            {
                return;
            }

            _lastTurretToggleTime = now;
            bool dispatched;
            bool nextEnabled = false;

            var hud = ShieldInterfaceHud.Instance;
            if (hud != null)
            {
                dispatched = hud.TryTogglePeriscopeTurretShieldFromHotkey(periscope, turret, out nextEnabled);
            }
            else
            {
                var state = ShieldStateStore.GetOrCreate(turret);
                if (state == null || !state.IsTurretAddon) { return; }
                nextEnabled = !state.IsEnabled;
                dispatched = ShieldClientNet.SendPeriscopeTurretShieldToggle(periscope, turret, nextEnabled);
            }

            if (dispatched && !AegisShieldsMod.IsAuthoritative)
            {
                ShieldClientNet.PlayShieldEventSound(
                    turret.ID,
                    "ActivateToggle",
                    turret.WorldPosition,
                    0.72f,
                    nextEnabled ? 1.06f : 0.86f);
            }
        }

        private static bool TryResolveOperatedBastionTurret(
            Character ch,
            out Item? periscope,
            out Item? turret)
        {
            if (TryResolveBastionTurretFromCandidate(ch.SelectedItem, out turret))
            {
                periscope = ch.SelectedItem;
                return true;
            }

            if (TryResolveBastionTurretFromCandidate(ch.SelectedSecondaryItem, out turret))
            {
                periscope = ch.SelectedSecondaryItem;
                return true;
            }

            periscope = null;
            turret = null;
            return false;
        }

        private static bool TryResolveBastionTurretFromCandidate(Item? item, out Item? turret)
        {
            turret = null;
            if (item == null || item.Removed) { return false; }
            if (item.GetComponent<Controller>() == null) { return false; }

            Item? target = Patches.ExteriorMountPatches.ResolvePeriscopeTargetTurretSideEffectFree(item);
            if (target != null && !target.Removed &&
                target.GetComponent<Turret>() != null &&
                ShieldStateStore.IsTurretShieldAddon(target))
            {
                turret = target;
                return true;
            }

            return false;
        }

        // ---- SettingsMenu Harmony Postfixes (Controls Tab Shortcut, Capture Cleanup & MP Client Local Persistence) ----

        internal static void RegisterSettingsMenuPatches(Harmony harmony)
        {
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.CreateControlsTab), Type.EmptyTypes),
                typeof(PersonalShieldInputController),
                "PersonalShieldInputController: failed to locate SettingsMenu.CreateControlsTab().",
                postfix: nameof(SettingsMenuCreateControlsTabPostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.ApplyInstalledModChanges), Type.EmptyTypes),
                typeof(PersonalShieldInputController),
                "PersonalShieldInputController: failed to locate SettingsMenu.ApplyInstalledModChanges().",
                postfix: nameof(SettingsMenuApplyInstalledModChangesPostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.SelectTab), new[] { typeof(SettingsMenu.Tab) }),
                typeof(PersonalShieldInputController),
                "PersonalShieldInputController: failed to locate SettingsMenu.SelectTab(SettingsMenu.Tab).",
                postfix: nameof(SettingsMenuSelectTabPostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(SettingsMenu), nameof(SettingsMenu.Close), Type.EmptyTypes),
                typeof(PersonalShieldInputController),
                "PersonalShieldInputController: failed to locate SettingsMenu.Close().",
                postfix: nameof(SettingsMenuClosePostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(
                    typeof(Quality),
                    nameof(Quality.AddTooltipInfo),
                    new[] { typeof(LocalizedString).MakeByRefType(), typeof(LocalizedString).MakeByRefType() }),
                typeof(PersonalShieldInputController),
                "PersonalShieldInputController: failed to locate Quality.AddTooltipInfo(ref LocalizedString, ref LocalizedString).",
                postfix: nameof(QualityAddTooltipInfoPostfix));
        }

        // ---- Vanilla-Exact Inline Quality.AddTooltipInfo Harmony Postfix ----

        /// <summary>
        /// Formats custom Aegis crafted-quality bonus lines using Barotrauma's exact native
        /// <see cref="Quality.AddTooltipInfo"/> rich-text style (<c>\n  ‖color:{token}‖+{pct}%‖color:end‖ {label}</c>).
        /// Returns <see cref="string.Empty"/> for Q0, non-Aegis items, capacitor/console machines, and
        /// deployed prosthetic child weapons (which already declare native XML weapon QualityStats).
        /// </summary>
        internal static string FormatQualityBonusLines(string? prefabId, int quality, string greenColorToken)
        {
            int clampedQuality = Math.Clamp(quality, 0, 3);
            if (clampedQuality <= 0 || string.IsNullOrWhiteSpace(prefabId))
            {
                return string.Empty;
            }

            // Capacitor/console only use native Condition; child weapons already declare native Striking/Firepower XML stats.
            if (prefabId.Equals(ShieldDefinitions.IdSubCapacitor, StringComparison.OrdinalIgnoreCase) ||
                prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase) ||
                prefabId.Equals("subshield_capacitor_loader", StringComparison.OrdinalIgnoreCase) ||
                prefabId.Equals(ShieldDefinitions.IdAegisEnergyBlade, StringComparison.OrdinalIgnoreCase) ||
                prefabId.Equals(ShieldDefinitions.IdAegisArcEmitter, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            string colorToken = string.IsNullOrWhiteSpace(greenColorToken) ? "gui.green" : greenColorToken;

            if (prefabId.Equals(ShieldDefinitions.IdAegisBladeArm, StringComparison.OrdinalIgnoreCase))
            {
                int pct = (int)Math.Round((ShieldMath.QualityMultiplier(clampedQuality) - 1f) * 100f);
                if (pct <= 0) { return string.Empty; }
                string label = ResolveLoc("shield.ui.quality.bladedamage", "Hardlight Blade Damage");
                return $"\n  ‖color:{colorToken}‖+{pct.ToString(CultureInfo.InvariantCulture)}%‖color:end‖ {label}";
            }

            if (prefabId.Equals(ShieldDefinitions.IdAegisArcArm, StringComparison.OrdinalIgnoreCase))
            {
                int pct = (int)Math.Round((ShieldMath.QualityMultiplier(clampedQuality) - 1f) * 100f);
                if (pct <= 0) { return string.Empty; }
                string label = ResolveLoc("shield.ui.quality.arcdamage", "Arc Disruptor Damage");
                return $"\n  ‖color:{colorToken}‖+{pct.ToString(CultureInfo.InvariantCulture)}%‖color:end‖ {label}";
            }

            if (ShieldDefinitions.IsTurretShieldModuleIdentifier(prefabId, out _))
            {
                int pct = (int)Math.Round((ShieldMath.SubmarineQualityMultiplier(clampedQuality) - 1f) * 100f);
                if (pct <= 0) { return string.Empty; }
                string pctStr = pct.ToString(CultureInfo.InvariantCulture);
                string capLabel = ResolveLoc("shield.ui.quality.capacity", "Shield Capacity");
                string rechLabel = ResolveLoc("shield.ui.quality.recharge", "Shield Recharge");
                return $"\n  ‖color:{colorToken}‖+{pctStr}%‖color:end‖ {capLabel}\n  ‖color:{colorToken}‖+{pctStr}%‖color:end‖ {rechLabel}";
            }

            if (ShieldDefinitions.TryGet(prefabId, out ShieldDefinition? def) && def != null)
            {
                float mult = def.IsSubmarine
                    ? ShieldMath.SubmarineQualityMultiplier(clampedQuality)
                    : ShieldMath.QualityMultiplier(clampedQuality);
                int pct = (int)Math.Round((mult - 1f) * 100f);
                if (pct <= 0) { return string.Empty; }
                string pctStr = pct.ToString(CultureInfo.InvariantCulture);
                string capLabel = ResolveLoc("shield.ui.quality.capacity", "Shield Capacity");
                string rechLabel = ResolveLoc("shield.ui.quality.recharge", "Shield Recharge");
                return $"\n  ‖color:{colorToken}‖+{pctStr}%‖color:end‖ {capLabel}\n  ‖color:{colorToken}‖+{pctStr}%‖color:end‖ {rechLabel}";
            }

            return string.Empty;
        }

        private static void QualityAddTooltipInfoPostfix(
            Quality __instance,
            ref LocalizedString name,
            ref LocalizedString description)
        {
            if (__instance == null || __instance.QualityLevel <= 0) { return; }
            Item? item = __instance.Item;
            if (item == null || item.Removed || item.Prefab == null) { return; }

            try
            {
                string greenToken;
                try
                {
                    greenToken = XMLExtensions.ToStringHex(GUIStyle.Green);
                }
                catch
                {
                    greenToken = "gui.green";
                }

                string bonusLines = FormatQualityBonusLines(
                    item.Prefab.Identifier.Value,
                    __instance.QualityLevel,
                    greenToken);
                if (!string.IsNullOrEmpty(bonusLines))
                {
                    description = description == null
                        ? (LocalizedString)bonusLines
                        : description + (LocalizedString)bonusLines;
                }
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(
                    "PersonalShieldInputController.QualityTooltip",
                    "PersonalShieldInputController Quality.AddTooltipInfo postfix error",
                    ex);
            }
        }

        private static void SettingsMenuSelectTabPostfix(SettingsMenu.Tab tab)
        {
            if (tab != SettingsMenu.Tab.ModSettings && AegisKeyBindSetting.IsAnyCapturing)
            {
                AegisKeyBindSetting.CancelActiveCapture();
            }
        }

        private static void SettingsMenuClosePostfix()
        {
            if (AegisKeyBindSetting.IsAnyCapturing)
            {
                AegisKeyBindSetting.CancelActiveCapture();
            }
        }

        private static void SettingsMenuApplyInstalledModChangesPostfix()
        {
            try
            {
                if (GameMain.Client != null)
                {
                    AegisKeyBindSetting.TryPersistClientLocalSettings(AegisServices.Settings);
                }
                ShieldDefinitions.RefreshSettings();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"PersonalShieldInputController MP settings persist error: {ex.Message}");
            }
        }

        private static void SettingsMenuCreateControlsTabPostfix(SettingsMenu __instance)
        {
            var inst = Instance;
            if (inst == null || __instance == null) { return; }

            try
            {
                inst.InjectControlsTabKeybindShortcut(__instance);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"PersonalShieldInputController Controls tab shortcut error: {ex.Message}");
            }
        }

        private void InjectControlsTabKeybindShortcut(SettingsMenu menu)
        {
            if (menu.tabContents == null ||
                !menu.tabContents.TryGetValue(SettingsMenu.Tab.Controls, out var controlsEntry) ||
                controlsEntry.Item2 == null)
            {
                return;
            }

            GUIFrame controlsFrame = controlsEntry.Item2;
            GUILayoutGroup? centerLayout = controlsFrame.GetChild<GUILayoutGroup>();
            if (centerLayout == null) { return; }

            // Shrink keyMapList slightly so the Aegis shortcut bar fits cleanly above the Reset row with zero clipping
            GUIListBox? keyMapList = centerLayout.GetChild<GUIListBox>();
            if (keyMapList?.RectTransform != null && keyMapList.RectTransform.RelativeSize.Y > 0.62f)
            {
                keyMapList.RectTransform.RelativeSize = new Vector2(keyMapList.RectTransform.RelativeSize.X, 0.60f);
            }

            // Locate vanilla bottom Reset horizontal layout so we can keep it as the final child
            GUILayoutGroup? resetRow = null;
            foreach (GUIComponent child in centerLayout.Children)
            {
                if (child is GUILayoutGroup lg && lg.IsHorizontal)
                {
                    resetRow = lg;
                }
            }

            var footerFrame = new GUIFrame(
                new RectTransform(new Vector2(2.0f, 0.085f), centerLayout.RectTransform, Anchor.TopCenter)
                {
                    MinSize = new Point(0, Math.Max(36, GUI.IntScale(40f)))
                },
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(0.96f, 0.84f), footerFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = Math.Max(8, GUI.IntScale(10f)),
                CanBeFocused = false
            };

            var textCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.64f, 1.0f), row.RectTransform),
                isHorizontal: false,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            string headerText = ResolveLoc("shield.ui.controls.header", "Aegis Energy Shields Keybinds");
            _ = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.46f), textCol.RectTransform),
                headerText,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var summaryBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.54f), textCol.RectTransform),
                FormatControlsTabKeySummary(),
                textColor: GUIStyle.TextColorNormal.Value * 0.88f,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            summaryBlock.OnAddedToGUIUpdateList = comp =>
            {
                if (comp is GUITextBlock tb)
                {
                    string expected = FormatControlsTabKeySummary();
                    if (!string.Equals(tb.Text?.SanitizedValue, expected, StringComparison.Ordinal))
                    {
                        tb.Text = expected;
                    }
                }
            };

            string btnText = ResolveLoc("shield.ui.controls.configure", "Configure in Mod Settings…");
            var openBtn = new GUIButton(
                new RectTransform(new Vector2(0.36f, 0.82f), row.RectTransform),
                btnText,
                Alignment.Center,
                style: "GUIButtonSmall")
            {
                ClickSound = GUISoundType.Select
            };
            openBtn.OnClicked = (_, _) => NavigateToAegisModSettings();

            if (resetRow?.RectTransform != null)
            {
                resetRow.RectTransform.SetAsLastChild();
            }

            centerLayout.Recalculate();
            TrackControlsFooter(footerFrame);
        }

        private static string FormatControlsTabKeySummary()
        {
            string unbound = ResolveLoc("shield.ui.keybind.unbound", "Unbound");
            string pKey = ShieldDefinitions.GetPersonalShieldToggleKeyDisplay();
            string tKey = ShieldDefinitions.GetTurretShieldToggleKeyDisplay();
            string dKey = ShieldDefinitions.GetVanguardDischargeKeyDisplay();

            string tpl = ResolveLoc(
                "shield.ui.controls.summary",
                "Personal: [{personal}] · Turret: [{turret}] · Discharge: [{discharge}]");

            return tpl
                .Replace("{personal}", string.IsNullOrEmpty(pKey) ? unbound : pKey, StringComparison.Ordinal)
                .Replace("{turret}", string.IsNullOrEmpty(tKey) ? unbound : tKey, StringComparison.Ordinal)
                .Replace("{discharge}", string.IsNullOrEmpty(dKey) ? unbound : dKey, StringComparison.Ordinal);
        }

        private static bool NavigateToAegisModSettings()
        {
            try
            {
                SettingsMenu? menu = SettingsMenu.Instance;
                if (menu == null) { return false; }

                menu.SelectTab(SettingsMenu.Tab.ModSettings);

                if (menu.tabContents != null &&
                    menu.tabContents.TryGetValue(SettingsMenu.Tab.ModSettings, out var modEntry) &&
                    modEntry.Item2 != null)
                {
                    TrySelectAegisInModSettingsTree(modEntry.Item2);
                }
                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"NavigateToAegisModSettings failed: {ex.Message}");
                return false;
            }
        }

        private static bool TrySelectAegisInModSettingsTree(GUIComponent root)
        {
            if (root == null) { return false; }

            if (root is GUIListBox lb && lb.Content != null)
            {
                ContentPackage? ownPkg = AegisShieldsMod.OwnPackage ?? ShieldDefinitions.FindOwnContentPackage();
                foreach (GUIComponent child in lb.Content.Children)
                {
                    if (child?.UserData is ContentPackage pkg)
                    {
                        bool match = (ownPkg != null && ReferenceEquals(pkg, ownPkg)) ||
                                     pkg.NameMatches(ShieldDefinitions.ModDisplayName) ||
                                     (pkg.Dir != null && pkg.Dir.IndexOf("AegisEnergyShields", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (match)
                        {
                            lb.Select(pkg, force: GUIListBox.Force.Yes);
                            return true;
                        }
                    }
                }
            }

            if (root.Children != null)
            {
                foreach (GUIComponent child in root.Children)
                {
                    if (TrySelectAegisInModSettingsTree(child))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void TrackControlsFooter(GUIFrame footer)
        {
            for (int i = _trackedControlsFooters.Count - 1; i >= 0; i--)
            {
                if (!_trackedControlsFooters[i].TryGetTarget(out _))
                {
                    _trackedControlsFooters.RemoveAt(i);
                }
            }
            _trackedControlsFooters.Add(new WeakReference<GUIFrame>(footer));
        }

        private void DisposeControlsTabFooters()
        {
            for (int i = 0; i < _trackedControlsFooters.Count; i++)
            {
                if (_trackedControlsFooters[i].TryGetTarget(out GUIFrame? frame) && frame != null)
                {
                    AegisKeyBindSetting.ClearUiTreeCallbacks(frame);
                    try
                    {
                        frame.ClearChildren();
                        if (frame.RectTransform != null)
                        {
                            frame.RectTransform.Parent = null;
                        }
                    }
                    catch { }
                }
            }
            _trackedControlsFooters.Clear();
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

            bool isProsthetic = PersonalShieldManager.IsProstheticShieldDef(def);
            string toggleKey = isProsthetic
                ? GetProstheticArmKeyLabel(item, owner)
                : (ReferenceEquals(PersonalShieldInputPolicy.ResolvePrimaryToggleTarget(owner), item)
                    ? ShieldDefinitions.GetPersonalShieldToggleKeyDisplay()
                    : string.Empty);

            bool showedCustomKey = false;
            if (!string.IsNullOrEmpty(toggleKey))
            {
                string toggleTemplate = ResolveLoc("shield.ui.slottip.toggle", "[{key}] Toggle shield");
                string toggleLine = toggleTemplate
                    .Replace("{key}", toggleKey, StringComparison.Ordinal);
                append += $"\n‖color:gui.orange‖{toggleLine}‖end‖";
                if (!isProsthetic) { showedCustomKey = true; }
            }

            if (def.PhaseDischargeRadiusPx > 0f)
            {
                string dischargeKey = ShieldDefinitions.GetVanguardDischargeKeyDisplay();
                if (!string.IsNullOrEmpty(dischargeKey))
                {
                    string dischargeTemplate = ResolveLoc("shield.ui.slottip.discharge", "[{key}] Phase Discharge");
                    string dischargeLine = dischargeTemplate
                        .Replace("{key}", dischargeKey, StringComparison.Ordinal);
                    append += $"\n‖color:gui.orange‖{dischargeLine}‖end‖";
                    showedCustomKey = true;
                }
            }

            if (showedCustomKey)
            {
                string rebindHint = ResolveLoc("shield.ui.rebindhint", "Rebind in Settings → Mod Settings");
                append += $"\n{rebindHint}";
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

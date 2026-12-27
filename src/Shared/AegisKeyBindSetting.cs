using System;
using System.Collections.Generic;
using System.Text;
using System.Xml.Linq;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
#if CLIENT
using Microsoft.Xna.Framework.Input;
#endif

namespace AegisEnergyShields
{
    /// <summary>
    /// Display mode for the client-local personal shield docked HUD strip above the bottom-right health bar.
    /// </summary>
    public enum PersonalShieldHudMode
    {
        DockedCompact = 0,
        AutoHideNominal = 1,
        Hidden = 2
    }

    /// <summary>
    /// Pure serialization, cycling, and localization helper for <see cref="PersonalShieldHudMode"/>.
    /// </summary>
    public static class PersonalShieldHudModeUtil
    {
        public const string ValueDockedCompact = "DockedCompact";
        public const string ValueAutoHideNominal = "AutoHideNominal";
        public const string ValueHidden = "Hidden";

        public static PersonalShieldHudMode Parse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return PersonalShieldHudMode.DockedCompact;
            }

            string trimmed = raw.Trim();
            if (trimmed.Equals(ValueAutoHideNominal, StringComparison.OrdinalIgnoreCase))
            {
                return PersonalShieldHudMode.AutoHideNominal;
            }
            if (trimmed.Equals(ValueHidden, StringComparison.OrdinalIgnoreCase))
            {
                return PersonalShieldHudMode.Hidden;
            }
            if (trimmed.Equals(ValueDockedCompact, StringComparison.OrdinalIgnoreCase))
            {
                return PersonalShieldHudMode.DockedCompact;
            }
            return PersonalShieldHudMode.DockedCompact;
        }

        public static string ToSettingValue(PersonalShieldHudMode mode) => mode switch
        {
            PersonalShieldHudMode.AutoHideNominal => ValueAutoHideNominal,
            PersonalShieldHudMode.Hidden => ValueHidden,
            _ => ValueDockedCompact
        };

        public static PersonalShieldHudMode Next(PersonalShieldHudMode mode) => mode switch
        {
            PersonalShieldHudMode.DockedCompact => PersonalShieldHudMode.AutoHideNominal,
            PersonalShieldHudMode.AutoHideNominal => PersonalShieldHudMode.Hidden,
            _ => PersonalShieldHudMode.DockedCompact
        };

        public static string GetLocalizedDisplayName(PersonalShieldHudMode mode)
        {
            (string key, string fallback) = mode switch
            {
                PersonalShieldHudMode.AutoHideNominal => ("shield.ui.hudmode.autohidenominal", "Auto-Hide When Nominal"),
                PersonalShieldHudMode.Hidden => ("shield.ui.hudmode.hidden", "Hidden (Hotkeys Only)"),
                _ => ("shield.ui.hudmode.dockedcompact", "Docked Compact")
            };

            try
            {
                string val = TextManager.Get(key).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
            catch
            {
                // Headless CoreCLR test environment without loaded TextManager
            }

            return fallback;
        }
    }

    /// <summary>
    /// Client-local <see cref="SettingSyncMode.NoSync"/> string setting cycling through
    /// <see cref="PersonalShieldHudMode"/> values via a native click-to-cycle button in Settings -&gt; Mod Settings.
    /// </summary>
    public sealed class AegisCycleStringSetting : BaseSetting<string>
    {
        public LocalizedString Label { get; set; }
        public LocalizedString ToolTip { get; set; }

#if CLIENT
        private GUIButton? _cycleButton;
#endif

        public AegisCycleStringSetting(
            Identifier identifier,
            string defaultValue,
            LocalizedString label,
            LocalizedString? toolTip = null)
            : base(identifier, NormalizeModeValue(defaultValue))
        {
            Label = label;
            ToolTip = toolTip ?? LocalizedString.EmptyString;
            SyncMode = SettingSyncMode.NoSync;
            ShowInUI = true;
            PendingValue = Value;
            AegisKeyBindSetting.TrackCycleSetting(this);
        }

        public PersonalShieldHudMode CurrentMode => PersonalShieldHudModeUtil.Parse(Value);

        private static string NormalizeModeValue(string? raw) =>
            PersonalShieldHudModeUtil.ToSettingValue(PersonalShieldHudModeUtil.Parse(raw));

        public override void Load(XElement element)
        {
            string raw = element?.Attribute("value")?.Value ?? DefaultValue;
            string normalized = NormalizeModeValue(raw);
            Value = normalized;
            PendingValue = normalized;
        }

        public override void Save(XElement element)
        {
            element?.SetAttributeValue("value", NormalizeModeValue(Value));
        }

        public override void WriteMessage(IWriteMessage writeMessage)
        {
            writeMessage.WriteString(NormalizeModeValue(Value));
        }

        public override void ReadMessage(IReadMessage readMessage)
        {
            string normalized = NormalizeModeValue(readMessage.ReadString());
            Value = normalized;
            PendingValue = normalized;
        }

        public override void Apply()
        {
            PendingValue = NormalizeModeValue(PendingValue);
            base.Apply();
            ShieldDefinitions.RefreshSettings();
#if CLIENT
            if (GameMain.Client != null)
            {
                AegisKeyBindSetting.TryPersistClientLocalSettings(AegisServices.Settings);
            }
            RefreshButtonVisual();
#endif
        }

        public override void Revert()
        {
            base.Revert();
            PendingValue = NormalizeModeValue(Value);
#if CLIENT
            RefreshButtonVisual();
#endif
        }

        public override void ResetToDefault()
        {
            base.ResetToDefault();
            string normalized = NormalizeModeValue(DefaultValue);
            Value = normalized;
            PendingValue = normalized;
            ShieldDefinitions.RefreshSettings();
#if CLIENT
            if (GUI.SettingsMenuOpen && SettingsMenu.Instance != null)
            {
                AegisKeyBindSetting.TryPersistClientLocalSettings(AegisServices.Settings);
            }
            RefreshButtonVisual();
#endif
        }

#if CLIENT
        public override void CreateUI()
        {
            DisposeUi();

            MainUI = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.12f), parent: null), style: null)
            {
                CanBeFocused = false
            };

            var layout = new GUILayoutGroup(
                new RectTransform(Vector2.One, MainUI.RectTransform, Anchor.Center),
                isHorizontal: false)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            var labelBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.40f), layout.RectTransform),
                Label,
                textAlignment: Alignment.CenterLeft)
            {
                CanBeFocused = false
            };
            if (!string.IsNullOrEmpty(ToolTip?.Value))
            {
                labelBlock.ToolTip = ToolTip;
            }

            var btn = new GUIButton(
                new RectTransform(new Vector2(1.0f, 0.60f), layout.RectTransform),
                PersonalShieldHudModeUtil.GetLocalizedDisplayName(PersonalShieldHudModeUtil.Parse(PendingValue)),
                Alignment.Center,
                style: "GUIButtonSmall")
            {
                ClickSound = GUISoundType.Select
            };
            if (!string.IsNullOrEmpty(ToolTip?.Value))
            {
                btn.ToolTip = ToolTip;
            }

            btn.OnClicked = (_, _) =>
            {
                if (!CanClientEdit) { return false; }
                PersonalShieldHudMode next = PersonalShieldHudModeUtil.Next(PersonalShieldHudModeUtil.Parse(PendingValue));
                PendingValue = PersonalShieldHudModeUtil.ToSettingValue(next);
                RefreshButtonVisual();
                return true;
            };

            btn.OnAddedToGUIUpdateList = _ =>
            {
                RefreshButtonVisual();
            };

            _cycleButton = btn;
        }

        private void RefreshButtonVisual()
        {
            if (_cycleButton == null) { return; }
            _cycleButton.Enabled = CanClientEdit;
            string expected = PersonalShieldHudModeUtil.GetLocalizedDisplayName(PersonalShieldHudModeUtil.Parse(PendingValue));
            if (_cycleButton.Text.Value != expected)
            {
                _cycleButton.Text = expected;
            }
        }
#endif

        public void DisposeUi()
        {
#if CLIENT
            if (_cycleButton != null)
            {
                _cycleButton.OnClicked = null;
                _cycleButton.OnAddedToGUIUpdateList = null;
                _cycleButton = null;
            }

            if (MainUI != null)
            {
                AegisKeyBindSetting.ClearUiTreeCallbacks(MainUI);
                try
                {
                    MainUI.ClearChildren();
                    if (MainUI.RectTransform != null)
                    {
                        MainUI.RectTransform.Parent = null;
                    }
                }
                catch { }
                MainUI = null;
            }
#endif
        }
    }

    /// <summary>
    /// Describes a binding collision between an <see cref="AegisKeyBindSetting"/> and either a vanilla
    /// Barotrauma keybind or a non-mutually-exclusive sibling Aegis keybind.
    /// </summary>
    public readonly struct KeyBindConflict
    {
        public readonly bool IsVanilla;
        public readonly string ConflictingName;

        public KeyBindConflict(bool isVanilla, string conflictingName)
        {
            IsVanilla = isVanilla;
            ConflictingName = conflictingName ?? string.Empty;
        }
    }

    /// <summary>
    /// Client-local <see cref="SettingSyncMode.NoSync"/> rebindable key/mouse-button setting
    /// (<see cref="BaseSetting{T}"/> over <see cref="string"/> for <c>IEquatable&lt;string&gt;</c> and
    /// OS-independent Server DLL compilation without <c>MonoGame.Framework</c>).
    /// Renders a native click-to-capture keybind button inside Barotrauma's Settings -&gt; Mod Settings panel,
    /// supports keyboard keys plus <c>Mouse3</c>/<c>Mouse4</c>/<c>Mouse5</c>, detects vanilla and sibling
    /// conflicts, and persists client-local preferences cleanly in both Singleplayer and Multiplayer.
    /// </summary>
    public sealed class AegisKeyBindSetting : BaseSetting<string>
    {
        public const string UnboundValue = "None";
        public const int MouseButtonNone = 0;
        public const int MouseButton3 = 3;
        public const int MouseButton4 = 4;
        public const int MouseButton5 = 5;

        private readonly struct KeySpec
        {
            public readonly string CanonicalName;
            public readonly int VirtualKeyCode;
            public readonly string DisplayLabel;

            public KeySpec(string canonicalName, int virtualKeyCode, string displayLabel)
            {
                CanonicalName = canonicalName;
                VirtualKeyCode = virtualKeyCode;
                DisplayLabel = displayLabel;
            }
        }

        private static readonly Dictionary<string, KeySpec> KeySpecsByAlias = BuildKeySpecTable();
        private static readonly List<WeakReference<AegisKeyBindSetting>> TrackedKeySettings =
            new List<WeakReference<AegisKeyBindSetting>>(4);
        private static readonly List<WeakReference<AegisCycleStringSetting>> TrackedCycleSettings =
            new List<WeakReference<AegisCycleStringSetting>>(4);

        private static AegisKeyBindSetting? _activeCapture;

        public LocalizedString Label { get; set; }
        public LocalizedString ToolTip { get; set; }

        /// <summary>
        /// Setting identifiers whose gameplay context is mutually exclusive with this setting
        /// (e.g., on-foot <c>PersonalShieldToggleKey</c> vs periscope <c>TurretShieldToggleKey</c>),
        /// allowing them to share the same key without triggering a sibling conflict warning.
        /// </summary>
        public HashSet<string> MutuallyExclusiveIdentifiers { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

#if CLIENT
        private GUIButton? _bindButton;
        private GUICustomComponent? _capturePoller;
        private bool _captureStartedThisFrame;
        private Color _defaultBtnColor;
        private Color _defaultBtnTextColor;
        private Color _defaultBtnOutlineColor;
        private bool _hasDefaultBtnColors;
        private int _cachedConflictHash = int.MinValue;
        private bool _cachedHasConflict;
        private string _cachedConflictTooltip = string.Empty;
        private string? _appliedBtnTooltip;
#endif

        public AegisKeyBindSetting(
            Identifier identifier,
            string defaultValue,
            LocalizedString label,
            LocalizedString? toolTip = null)
            : base(identifier, NormalizeValue(defaultValue))
        {
            Label = label;
            ToolTip = toolTip ?? LocalizedString.EmptyString;
            SyncMode = SettingSyncMode.NoSync;
            ShowInUI = true;
            PendingValue = Value;
            TrackKeySetting(this);
        }

        public static bool IsAnyCapturing => _activeCapture != null;

        public bool IsUnbound =>
            string.Equals(NormalizeValue(Value), UnboundValue, StringComparison.OrdinalIgnoreCase);

        public string GetDisplayLabel() => FormatDisplayLabel(Value);

        public bool IsMutuallyExclusiveWith(AegisKeyBindSetting? other)
        {
            if (other == null) { return false; }
            return MutuallyExclusiveIdentifiers.Contains(other.Identifier.Value) ||
                   other.MutuallyExclusiveIdentifiers.Contains(Identifier.Value);
        }

        /// <summary>
        /// Cancels any active keybind capture in Settings -&gt; Mod Settings.
        /// Returns <c>true</c> if a capture was active and cancelled.
        /// </summary>
        public static bool CancelActiveCapture()
        {
            AegisKeyBindSetting? active = _activeCapture;
            if (active == null)
            {
                return false;
            }

            _activeCapture = null;
#if CLIENT
            active._captureStartedThisFrame = false;
            active.RefreshButtonVisual();
#endif
            return true;
        }

        /// <summary>
        /// Cancels any active capture and returns <c>true</c> ONLY if the user is still viewing
        /// Settings -&gt; Mod Settings (so <c>PluginHandleEscapeKeyDelegate</c> consumes <c>Esc</c>
        /// while actively capturing, without swallowing <c>Esc</c> after switching away to another tab).
        /// </summary>
        public static bool CancelActiveCaptureIfOnModSettings()
        {
            if (_activeCapture == null)
            {
                return false;
            }

#if CLIENT
            bool stillOnModSettings = IsModSettingsTabActive();
            CancelActiveCapture();
            return stillOnModSettings;
#else
            return CancelActiveCapture();
#endif
        }

#if CLIENT
        internal static bool IsModSettingsTabActive()
        {
            try
            {
                return GUI.SettingsMenuOpen &&
                       SettingsMenu.Instance != null &&
                       SettingsMenu.Instance.CurrentTab == SettingsMenu.Tab.ModSettings;
            }
            catch
            {
                return false;
            }
        }

        private static void RefreshAllTrackedButtonVisuals()
        {
            for (int i = TrackedKeySettings.Count - 1; i >= 0; i--)
            {
                if (!TrackedKeySettings[i].TryGetTarget(out var setting) || setting == null)
                {
                    TrackedKeySettings.RemoveAt(i);
                    continue;
                }
                setting._cachedConflictHash = int.MinValue;
                setting.RefreshButtonVisual();
            }
        }
#endif

        /// <summary>
        /// Pure testable conflict evaluator checking <paramref name="rawBinding"/> against sibling Aegis
        /// keybinds (respecting <c>MutuallyExclusive</c> context pairs) and vanilla Barotrauma bindings.
        /// </summary>
        public static List<KeyBindConflict> EvaluateConflicts(
            string? rawBinding,
            string? selfIdentifier,
            IEnumerable<(string Identifier, string DisplayName, string Binding, bool MutuallyExclusive)>? siblingBindings,
            IEnumerable<(string ActionName, string CanonicalBinding)>? vanillaBindings = null)
        {
            var results = new List<KeyBindConflict>();
            string normalized = NormalizeValue(rawBinding);
            if (normalized.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase))
            {
                return results;
            }

            if (siblingBindings != null)
            {
                foreach (var sib in siblingBindings)
                {
                    if (sib.MutuallyExclusive) { continue; }
                    if (!string.IsNullOrEmpty(selfIdentifier) &&
                        string.Equals(sib.Identifier, selfIdentifier, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string sibNorm = NormalizeValue(sib.Binding);
                    if (!sibNorm.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(sibNorm, normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        string name = !string.IsNullOrWhiteSpace(sib.DisplayName) ? sib.DisplayName : sib.Identifier;
                        results.Add(new KeyBindConflict(isVanilla: false, name));
                    }
                }
            }

            if (vanillaBindings != null)
            {
                HashSet<string>? seenActions = null;
                foreach (var vb in vanillaBindings)
                {
                    string vanNorm = NormalizeValue(vb.CanonicalBinding);
                    if (!vanNorm.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(vanNorm, normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        string actionName = vb.ActionName ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(actionName)) { continue; }
                        seenActions ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (seenActions.Add(actionName))
                        {
                            results.Add(new KeyBindConflict(isVanilla: true, actionName));
                        }
                    }
                }
            }

            return results;
        }

        /// <summary>
        /// Resolves Barotrauma's native per-mod XML settings path
        /// (<c>&lt;SaveFolder&gt;/&lt;SanitizedModName&gt;Settings.xml</c>) matching <c>SettingsService.settingsFilePath</c>.
        /// </summary>
        public static string? ResolveSettingsFilePath(ISettingsService? settingsService)
        {
            if (settingsService == null) { return null; }
            try
            {
                string? saveFolder = settingsService.SaveFolder;
                if (string.IsNullOrWhiteSpace(saveFolder)) { return null; }
                string trimmed = saveFolder.TrimEnd(
                    System.IO.Path.DirectorySeparatorChar,
                    System.IO.Path.AltDirectorySeparatorChar);
                string leaf = System.IO.Path.GetFileName(trimmed);
                if (string.IsNullOrWhiteSpace(leaf))
                {
                    leaf = settingsService.ContentPackage?.Name ?? ShieldDefinitions.ModDisplayName;
                }
                return System.IO.Path.Combine(saveFolder, leaf + "Settings.xml");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Pure XML merge preserving all previously saved local <see cref="SettingSyncMode.ServerAuthority"/>
        /// elements (never overwriting disk with live MP server overrides) while updating all client-local
        /// (<see cref="SettingSyncMode.NoSync"/> and <see cref="SettingSyncMode.ClientPermissiveDesync"/>)
        /// entries in exact Barotrauma <c>SettingsService</c> XML format.
        /// </summary>
        public static XElement MergeClientLocalSettingsXml(
            XElement? existingRoot,
            IEnumerable<ISetting>? registeredSettings)
        {
            var merged = new XElement("Settings");
            if (registeredSettings == null)
            {
                if (existingRoot != null)
                {
                    foreach (XElement child in existingRoot.Elements())
                    {
                        merged.Add(new XElement(child));
                    }
                }
                return merged;
            }

            var settingsList = new List<ISetting>();
            var byId = new Dictionary<string, ISetting>(StringComparer.OrdinalIgnoreCase);
            foreach (ISetting setting in registeredSettings)
            {
                if (setting == null || setting.Identifier.IsEmpty) { continue; }
                settingsList.Add(setting);
                byId[setting.Identifier.Value] = setting;
            }

            // 1. Preserve existing disk entries for ServerAuthority settings (and any unknown/legacy entries)
            if (existingRoot != null)
            {
                var preservedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (XElement el in existingRoot.Elements())
                {
                    if (!el.Name.LocalName.Equals("Setting", StringComparison.OrdinalIgnoreCase))
                    {
                        merged.Add(new XElement(el));
                        continue;
                    }

                    string? id = el.Attribute("identifier")?.Value;
                    if (string.IsNullOrWhiteSpace(id)) { continue; }

                    if (byId.TryGetValue(id, out ISetting? matched))
                    {
                        if (matched.SyncMode == SettingSyncMode.ServerAuthority && preservedIds.Add(id))
                        {
                            merged.Add(new XElement(el));
                        }
                        // Client-local (NoSync / ClientPermissiveDesync) entries are regenerated below
                    }
                    else if (preservedIds.Add(id))
                    {
                        merged.Add(new XElement(el));
                    }
                }
            }

            // 2. Write all non-default client-local (NoSync + ClientPermissiveDesync) settings
            for (int i = 0; i < settingsList.Count; i++)
            {
                ISetting setting = settingsList[i];
                if (setting.SyncMode == SettingSyncMode.ServerAuthority) { continue; }
                if (!setting.ShouldSave()) { continue; }

                var settingEl = new XElement("Setting", new XAttribute("identifier", setting.Identifier.Value));
                setting.Save(settingEl);
                merged.Add(settingEl);
            }

            return merged;
        }

        /// <summary>
        /// Safely persists all client-local (<see cref="SettingSyncMode.NoSync"/> /
        /// <see cref="SettingSyncMode.ClientPermissiveDesync"/>) settings to Barotrauma's native per-mod
        /// XML file without touching previously saved <see cref="SettingSyncMode.ServerAuthority"/> entries.
        /// Works around Barotrauma's <c>SettingsMenu.ApplyInstalledModChanges</c> skipping
        /// <c>SettingsService.Save()</c> while connected as a Multiplayer client, and ensures Mod Settings
        /// Reset-to-Default persists across restarts.
        /// </summary>
        public static bool TryPersistClientLocalSettings(
            ISettingsService? settingsService,
            string? overrideFilePath = null,
            IEnumerable<ISetting>? overrideSettings = null)
        {
            string? filePath = !string.IsNullOrWhiteSpace(overrideFilePath)
                ? overrideFilePath
                : ResolveSettingsFilePath(settingsService);
            IEnumerable<ISetting>? settings = overrideSettings ?? settingsService?.RegisteredSettings;

            if (string.IsNullOrWhiteSpace(filePath) || settings == null)
            {
                return false;
            }

            try
            {
                XElement? existing = null;
                if (System.IO.File.Exists(filePath))
                {
                    try
                    {
                        existing = XElement.Load(filePath);
                    }
                    catch
                    {
                        existing = null;
                    }
                }

                XElement merged = MergeClientLocalSettingsXml(existing, settings);

                string? dir = System.IO.Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    System.IO.Directory.CreateDirectory(dir);
                }

                string tmpPath = filePath + ".tmp";
                try
                {
                    merged.Save(tmpPath);
                    System.IO.File.Move(tmpPath, filePath, overwrite: true);
                }
                catch
                {
                    try { if (System.IO.File.Exists(tmpPath)) { System.IO.File.Delete(tmpPath); } } catch { }
                    merged.Save(filePath);
                }

                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Failed to persist client-local Aegis settings: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Tears down all tracked custom setting UI trees, callbacks, and capture state for clean
        /// collectible <c>PluginLoadContext</c> unloading under <c>PluginUnloadVerifier</c>.
        /// </summary>
        public static void DisposeAllUi()
        {
            CancelActiveCapture();

            for (int i = 0; i < TrackedKeySettings.Count; i++)
            {
                if (TrackedKeySettings[i].TryGetTarget(out var setting) && setting != null)
                {
                    setting.DisposeUi();
                }
            }
            TrackedKeySettings.Clear();

            for (int i = 0; i < TrackedCycleSettings.Count; i++)
            {
                if (TrackedCycleSettings[i].TryGetTarget(out var cycle) && cycle != null)
                {
                    cycle.DisposeUi();
                }
            }
            TrackedCycleSettings.Clear();
        }

        internal static void TrackCycleSetting(AegisCycleStringSetting setting)
        {
            PruneAndTrack(TrackedCycleSettings, setting);
        }

        private static void TrackKeySetting(AegisKeyBindSetting setting)
        {
            PruneAndTrack(TrackedKeySettings, setting);
        }

        private static void PruneAndTrack<T>(List<WeakReference<T>> list, T instance) where T : class
        {
            bool exists = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].TryGetTarget(out T? target) || target == null)
                {
                    list.RemoveAt(i);
                }
                else if (ReferenceEquals(target, instance))
                {
                    exists = true;
                }
            }
            if (!exists)
            {
                list.Add(new WeakReference<T>(instance));
            }
        }

        /// <summary>
        /// Shared platform-independent binding parser returning an XNA virtual key code (<paramref name="keyCode"/>)
        /// or mouse button (<see cref="MouseButton3"/> / <see cref="MouseButton4"/> / <see cref="MouseButton5"/>).
        /// Returns <c>false</c> for <c>"None"</c>, empty strings, <c>Escape</c>, or unrecognized tokens.
        /// </summary>
        public static bool TryParseBinding(string? raw, out int keyCode, out int mouseButton)
        {
            keyCode = 0;
            mouseButton = MouseButtonNone;

            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            if (trimmed.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Unbound", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Escape", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Esc", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (trimmed.Equals("Mouse3", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MouseButton3", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MiddleMouse", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MMB", StringComparison.OrdinalIgnoreCase))
            {
                mouseButton = MouseButton3;
                return true;
            }

            if (trimmed.Equals("Mouse4", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MouseButton4", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("XButton1", StringComparison.OrdinalIgnoreCase))
            {
                mouseButton = MouseButton4;
                return true;
            }

            if (trimmed.Equals("Mouse5", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MouseButton5", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("XButton2", StringComparison.OrdinalIgnoreCase))
            {
                mouseButton = MouseButton5;
                return true;
            }

            if (KeySpecsByAlias.TryGetValue(trimmed, out KeySpec spec))
            {
                keyCode = spec.VirtualKeyCode;
                return keyCode != 0;
            }

            return false;
        }

#if CLIENT
        /// <summary>
        /// Client-side binding parser outputting a MonoGame <see cref="Keys"/> value or mouse button
        /// (<see cref="MouseButton3"/> / <see cref="MouseButton4"/> / <see cref="MouseButton5"/>).
        /// </summary>
        public static bool TryParseBinding(string? raw, out Keys key, out int mouseButton)
        {
            key = Keys.None;
            mouseButton = MouseButtonNone;

            if (TryParseBinding(raw, out int keyCode, out int mb))
            {
                if (mb != MouseButtonNone)
                {
                    mouseButton = mb;
                    return true;
                }
                if (keyCode != 0)
                {
                    key = (Keys)keyCode;
                    return key != Keys.None && key != Keys.Escape;
                }
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string trimmed = raw.Trim();
            if (Enum.TryParse<Keys>(trimmed, ignoreCase: true, out Keys parsed) &&
                parsed != Keys.None &&
                parsed != Keys.Escape &&
                parsed != Keys.LeftWindows &&
                parsed != Keys.RightWindows)
            {
                key = parsed;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Returns <c>true</c> on the rising-edge frame this setting's bound key or mouse button is pressed.
        /// </summary>
        public bool IsHit()
        {
            if (!TryParseBinding(Value, out Keys key, out int mouseButton))
            {
                return false;
            }

            if (mouseButton == MouseButton3)
            {
                return PlayerInput.MidButtonClicked();
            }
            if (mouseButton == MouseButton4)
            {
                return PlayerInput.Mouse4ButtonClicked();
            }
            if (mouseButton == MouseButton5)
            {
                return PlayerInput.Mouse5ButtonClicked();
            }
            return key != Keys.None && PlayerInput.KeyHit(key);
        }
#endif

        /// <summary>
        /// Normalizes any raw key/mouse-button string into its canonical stored form
        /// (e.g. <c>"f"</c> -&gt; <c>"F"</c>, <c>"MiddleMouse"</c> -&gt; <c>"Mouse3"</c>,
        /// <c>"XButton1"</c> -&gt; <c>"Mouse4"</c>, invalid/<c>"Escape"</c>/empty -&gt; <c>"None"</c>).
        /// </summary>
        public static string NormalizeValue(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return UnboundValue;
            }

            string trimmed = raw.Trim();
            if (trimmed.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Unbound", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Escape", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Esc", StringComparison.OrdinalIgnoreCase))
            {
                return UnboundValue;
            }

            if (trimmed.Equals("Mouse3", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MouseButton3", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MiddleMouse", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MMB", StringComparison.OrdinalIgnoreCase))
            {
                return "Mouse3";
            }

            if (trimmed.Equals("Mouse4", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MouseButton4", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("XButton1", StringComparison.OrdinalIgnoreCase))
            {
                return "Mouse4";
            }

            if (trimmed.Equals("Mouse5", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("MouseButton5", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("XButton2", StringComparison.OrdinalIgnoreCase))
            {
                return "Mouse5";
            }

            if (KeySpecsByAlias.TryGetValue(trimmed, out KeySpec spec))
            {
                return spec.CanonicalName;
            }

#if CLIENT
            if (Enum.TryParse<Keys>(trimmed, ignoreCase: true, out Keys parsed) &&
                parsed != Keys.None &&
                parsed != Keys.Escape &&
                parsed != Keys.LeftWindows &&
                parsed != Keys.RightWindows)
            {
                return parsed.ToString();
            }
#endif

            return UnboundValue;
        }

        /// <summary>
        /// Formats a stored binding into a compact HUD/tooltip key label (or <see cref="string.Empty"/> if unbound).
        /// </summary>
        public static string FormatDisplayLabel(string? raw)
        {
            string normalized = NormalizeValue(raw);
            if (normalized.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            if (normalized.Equals("Mouse3", StringComparison.OrdinalIgnoreCase))
            {
                return "Mouse3";
            }
            if (normalized.Equals("Mouse4", StringComparison.OrdinalIgnoreCase))
            {
                return "Mouse4";
            }
            if (normalized.Equals("Mouse5", StringComparison.OrdinalIgnoreCase))
            {
                return "Mouse5";
            }
            if (KeySpecsByAlias.TryGetValue(normalized, out KeySpec spec))
            {
                return spec.DisplayLabel;
            }
            return normalized;
        }

        public override void Load(XElement element)
        {
            string raw = element?.Attribute("value")?.Value ?? DefaultValue;
            string normalized = NormalizeValue(raw);
            Value = normalized;
            PendingValue = normalized;
        }

        public override void Save(XElement element)
        {
            element?.SetAttributeValue("value", NormalizeValue(Value));
        }

        public override void WriteMessage(IWriteMessage writeMessage)
        {
            writeMessage.WriteString(NormalizeValue(Value));
        }

        public override void ReadMessage(IReadMessage readMessage)
        {
            string normalized = NormalizeValue(readMessage.ReadString());
            Value = normalized;
            PendingValue = normalized;
        }

        public override void Apply()
        {
            if (ReferenceEquals(_activeCapture, this))
            {
                CancelActiveCapture();
            }
            PendingValue = NormalizeValue(PendingValue);
            base.Apply();
            ShieldDefinitions.RefreshSettings();
#if CLIENT
            if (GameMain.Client != null)
            {
                TryPersistClientLocalSettings(AegisServices.Settings);
            }
            RefreshAllTrackedButtonVisuals();
#endif
        }

        public override void Revert()
        {
            if (ReferenceEquals(_activeCapture, this))
            {
                CancelActiveCapture();
            }
            base.Revert();
            PendingValue = NormalizeValue(Value);
#if CLIENT
            RefreshAllTrackedButtonVisuals();
#endif
        }

        public override void ResetToDefault()
        {
            if (ReferenceEquals(_activeCapture, this))
            {
                CancelActiveCapture();
            }
            base.ResetToDefault();
            string normalized = NormalizeValue(DefaultValue);
            Value = normalized;
            PendingValue = normalized;
            ShieldDefinitions.RefreshSettings();
#if CLIENT
            if (GUI.SettingsMenuOpen && SettingsMenu.Instance != null)
            {
                TryPersistClientLocalSettings(AegisServices.Settings);
            }
            RefreshAllTrackedButtonVisuals();
#endif
        }

#if CLIENT
        public override void CreateUI()
        {
            DisposeUi();

            MainUI = new GUIFrame(new RectTransform(new Vector2(1.0f, 0.12f), parent: null), style: null)
            {
                CanBeFocused = false
            };

            var layout = new GUILayoutGroup(
                new RectTransform(Vector2.One, MainUI.RectTransform, Anchor.Center),
                isHorizontal: false)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            var labelBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.40f), layout.RectTransform),
                Label,
                textAlignment: Alignment.CenterLeft)
            {
                CanBeFocused = false
            };
            if (!string.IsNullOrEmpty(ToolTip?.Value))
            {
                labelBlock.ToolTip = ToolTip;
            }

            var btn = new GUIButton(
                new RectTransform(new Vector2(1.0f, 0.60f), layout.RectTransform),
                FormatButtonText(hasConflict: false),
                Alignment.Center,
                style: "GUIButtonSmall")
            {
                ClickSound = GUISoundType.Select
            };

            _defaultBtnColor = btn.Color;
            _defaultBtnTextColor = btn.TextColor;
            _defaultBtnOutlineColor = btn.OutlineColor;
            _hasDefaultBtnColors = true;
            _cachedConflictHash = int.MinValue;
            _cachedHasConflict = false;
            _cachedConflictTooltip = string.Empty;
            _appliedBtnTooltip = null;

            btn.OnClicked = (_, _) =>
            {
                if (!CanClientEdit) { return false; }

                if (ReferenceEquals(_activeCapture, this))
                {
                    CancelActiveCapture();
                    return true;
                }

                CancelActiveCapture();
                _activeCapture = this;
                _captureStartedThisFrame = true;
                RefreshButtonVisual();
                return true;
            };

            btn.OnAddedToGUIUpdateList = _ =>
            {
                RefreshButtonVisual();
            };

            _capturePoller = new GUICustomComponent(
                new RectTransform(Point.Zero, MainUI.RectTransform),
                onDraw: null,
                onUpdate: (_, _) => PollCaptureAndRightClick())
            {
                CanBeFocused = false,
                IgnoreLayoutGroups = true
            };

            _bindButton = btn;
            RefreshButtonVisual();
        }

        private void PollCaptureAndRightClick()
        {
            if (_bindButton == null) { return; }

            if (!IsModSettingsTabActive())
            {
                if (ReferenceEquals(_activeCapture, this))
                {
                    CancelActiveCapture();
                }
                return;
            }

            // Right-click over the keybind button clears the binding cleanly to "None"
            if (CanClientEdit &&
                PlayerInput.SecondaryMouseButtonClicked() &&
                GUI.MouseOn != null &&
                (ReferenceEquals(GUI.MouseOn, _bindButton) || _bindButton.IsParentOf(GUI.MouseOn, recursive: true)))
            {
                if (ReferenceEquals(_activeCapture, this))
                {
                    CancelActiveCapture();
                }
                PendingValue = UnboundValue;
                RefreshAllTrackedButtonVisuals();
                return;
            }

            if (!ReferenceEquals(_activeCapture, this))
            {
                return;
            }

            // Same-frame LMB guard: wait one tick after clicking the button so the initiating click isn't processed
            if (_captureStartedThisFrame)
            {
                _captureStartedThisFrame = false;
                return;
            }

            if (PlayerInput.KeyHit(Keys.Escape))
            {
                CancelActiveCapture();
                return;
            }

            // Clicking elsewhere with LMB cancels capture instead of trapping input
            if (PlayerInput.PrimaryMouseButtonClicked() &&
                (GUI.MouseOn == null || (!ReferenceEquals(GUI.MouseOn, _bindButton) && !_bindButton.IsParentOf(GUI.MouseOn, recursive: true))))
            {
                CancelActiveCapture();
                return;
            }

            if (PlayerInput.MidButtonClicked())
            {
                CommitCapturedBinding("Mouse3");
                return;
            }

            if (PlayerInput.Mouse4ButtonClicked())
            {
                CommitCapturedBinding("Mouse4");
                return;
            }

            if (PlayerInput.Mouse5ButtonClicked())
            {
                CommitCapturedBinding("Mouse5");
                return;
            }

            KeyboardState curKeys = PlayerInput.GetKeyboardState;
            KeyboardState prevKeys = PlayerInput.GetOldKeyboardState;
            Keys[] pressed = curKeys.GetPressedKeys();
            for (int i = 0; i < pressed.Length; i++)
            {
                Keys k = pressed[i];
                if (k == Keys.None ||
                    k == Keys.Escape ||
                    k == Keys.LeftWindows ||
                    k == Keys.RightWindows ||
                    prevKeys.IsKeyDown(k))
                {
                    continue;
                }

                string normalized = NormalizeValue(k.ToString());
                if (!normalized.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase))
                {
                    CommitCapturedBinding(normalized);
                    return;
                }
            }
        }

        private void CommitCapturedBinding(string canonicalValue)
        {
            _activeCapture = null;
            _captureStartedThisFrame = false;
            PendingValue = NormalizeValue(canonicalValue);
            RefreshAllTrackedButtonVisuals();
        }

        private string FormatButtonText(bool hasConflict)
        {
            if (ReferenceEquals(_activeCapture, this))
            {
                return ResolveLoc("shield.ui.keybind.pressanykey", "Press key... (Esc)");
            }

            string display = FormatDisplayLabel(PendingValue);
            if (string.IsNullOrEmpty(display))
            {
                return ResolveLoc("shield.ui.keybind.unbound", "Unbound");
            }
            return hasConflict ? $"{display} (!)" : display;
        }

        private static bool TryConvertKeyOrMouseToCanonical(KeyOrMouse km, out string canonical)
        {
            canonical = UnboundValue;
            if (km is null) { return false; }

            if (km.MouseButton == MouseButton.MiddleMouse)
            {
                canonical = "Mouse3";
                return true;
            }
            if (km.MouseButton == MouseButton.MouseButton4)
            {
                canonical = "Mouse4";
                return true;
            }
            if (km.MouseButton == MouseButton.MouseButton5)
            {
                canonical = "Mouse5";
                return true;
            }
            if (km.MouseButton == MouseButton.None && km.Key != Keys.None)
            {
                string norm = NormalizeValue(km.Key.ToString());
                if (!norm.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase))
                {
                    canonical = norm;
                    return true;
                }
            }
            return false;
        }

        private static string ResolveVanillaInventorySlotLabel(int oneBasedIndex)
        {
            try
            {
                string vanillaKey = "inventoryslotkeybind";
                string val = TextManager
                    .GetWithVariable(vanillaKey, "[slotnumber]", (LocalizedString)oneBasedIndex.ToString())
                    .Fallback($"Inventory Slot {oneBasedIndex}").Value;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val;
                }
            }
            catch { }
            return $"Inventory Slot {oneBasedIndex}";
        }

        private static int ComputeLiveConflictFingerprint(string pendingNormalized)
        {
            unchecked
            {
                int h = StringComparer.OrdinalIgnoreCase.GetHashCode(pendingNormalized);
                for (int i = 0; i < TrackedKeySettings.Count; i++)
                {
                    if (TrackedKeySettings[i].TryGetTarget(out var s) && s != null)
                    {
                        string sp = NormalizeValue(s.PendingValue);
                        h = (h * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(s.Identifier.Value);
                        h = (h * 397) ^ StringComparer.OrdinalIgnoreCase.GetHashCode(sp);
                    }
                }
                try
                {
                    var keyMap = GameSettings.CurrentConfig.KeyMap.Bindings;
                    if (keyMap != null)
                    {
                        foreach (var kv in keyMap)
                        {
                            if (TryConvertKeyOrMouseToCanonical(kv.Value, out string can) &&
                                string.Equals(can, pendingNormalized, StringComparison.OrdinalIgnoreCase))
                            {
                                h = (h * 397) ^ ((int)kv.Key + 17);
                            }
                        }
                    }
                    var invMap = GameSettings.CurrentConfig.InventoryKeyMap.Bindings;
                    if (!invMap.IsDefault)
                    {
                        for (int i = 0; i < invMap.Length; i++)
                        {
                            if (TryConvertKeyOrMouseToCanonical(invMap[i], out string can) &&
                                string.Equals(can, pendingNormalized, StringComparison.OrdinalIgnoreCase))
                            {
                                h = (h * 397) ^ (1000 + i);
                            }
                        }
                    }
                }
                catch { }
                return h;
            }
        }

        private void RefreshConflictCache()
        {
            string pendingNorm = NormalizeValue(PendingValue);
            int fp = ComputeLiveConflictFingerprint(pendingNorm);
            if (fp == _cachedConflictHash) { return; }
            _cachedConflictHash = fp;

            if (pendingNorm.Equals(UnboundValue, StringComparison.OrdinalIgnoreCase))
            {
                _cachedHasConflict = false;
                _cachedConflictTooltip = BuildButtonTooltip(null);
                return;
            }

            var siblings = new List<(string Identifier, string DisplayName, string Binding, bool MutuallyExclusive)>(TrackedKeySettings.Count);
            for (int i = 0; i < TrackedKeySettings.Count; i++)
            {
                if (!TrackedKeySettings[i].TryGetTarget(out var other) || other == null || ReferenceEquals(other, this))
                {
                    continue;
                }
                string otherName = !string.IsNullOrWhiteSpace(other.Label?.Value)
                    ? other.Label!.Value
                    : other.Identifier.Value;
                siblings.Add((other.Identifier.Value, otherName, other.PendingValue, IsMutuallyExclusiveWith(other)));
            }

            var vanilla = new List<(string ActionName, string CanonicalBinding)>();
            try
            {
                var keyMap = GameSettings.CurrentConfig.KeyMap.Bindings;
                if (keyMap != null)
                {
                    foreach (var kv in keyMap)
                    {
                        if (!TryConvertKeyOrMouseToCanonical(kv.Value, out string can)) { continue; }
                        string actionLabel = ResolveLoc($"inputtype.{kv.Key}", kv.Key.ToString());
                        vanilla.Add((actionLabel, can));
                    }
                }
                var invMap = GameSettings.CurrentConfig.InventoryKeyMap.Bindings;
                if (!invMap.IsDefault)
                {
                    for (int i = 0; i < invMap.Length; i++)
                    {
                        if (!TryConvertKeyOrMouseToCanonical(invMap[i], out string can)) { continue; }
                        vanilla.Add((ResolveVanillaInventorySlotLabel(i + 1), can));
                    }
                }
            }
            catch { }

            List<KeyBindConflict> conflicts = EvaluateConflicts(pendingNorm, Identifier.Value, siblings, vanilla);
            _cachedHasConflict = conflicts.Count > 0;
            _cachedConflictTooltip = BuildButtonTooltip(conflicts);
        }

        private string BuildButtonTooltip(List<KeyBindConflict>? conflicts)
        {
            var sb = new StringBuilder(160);
            if (!string.IsNullOrEmpty(ToolTip?.Value))
            {
                sb.Append(ToolTip.Value).Append('\n');
            }
            sb.Append(ResolveLoc("shield.ui.keybind.unbindtip", "Right-click to clear binding"));

            if (conflicts != null && conflicts.Count > 0)
            {
                string vanillaTpl = ResolveLoc("shield.ui.keybind.conflict.vanilla", "Warning: conflicts with vanilla {action}");
                string siblingTpl = ResolveLoc("shield.ui.keybind.conflict.sibling", "Warning: conflicts with {action}");
                for (int i = 0; i < conflicts.Count; i++)
                {
                    var c = conflicts[i];
                    string line = (c.IsVanilla ? vanillaTpl : siblingTpl)
                        .Replace("{action}", c.ConflictingName, StringComparison.Ordinal);
                    sb.Append('\n').Append(line);
                }
            }
            return sb.ToString();
        }

        private void RefreshButtonVisual()
        {
            if (_bindButton == null) { return; }

            bool capturing = ReferenceEquals(_activeCapture, this);
            RefreshConflictCache();
            bool showConflict = !capturing && _cachedHasConflict;

            _bindButton.Enabled = CanClientEdit;
            _bindButton.Selected = capturing;

            if (_hasDefaultBtnColors)
            {
                if (showConflict)
                {
                    Color warn = GUIStyle.Orange.Value;
                    _bindButton.Color = warn;
                    _bindButton.TextColor = warn;
                    _bindButton.OutlineColor = warn;
                }
                else
                {
                    _bindButton.Color = _defaultBtnColor;
                    _bindButton.TextColor = _defaultBtnTextColor;
                    _bindButton.OutlineColor = _defaultBtnOutlineColor;
                }
            }

            if (!string.Equals(_appliedBtnTooltip, _cachedConflictTooltip, StringComparison.Ordinal))
            {
                _appliedBtnTooltip = _cachedConflictTooltip;
                _bindButton.ToolTip = _cachedConflictTooltip;
            }

            string expected = FormatButtonText(showConflict);
            if (_bindButton.Text.Value != expected)
            {
                _bindButton.Text = expected;
            }
        }

        internal static void ClearUiTreeCallbacks(GUIComponent? root)
        {
            if (root == null) { return; }
            try
            {
                root.OnAddedToGUIUpdateList = null;
                if (root is GUIButton btn)
                {
                    btn.OnClicked = null;
                    btn.OnPressed = null;
                    btn.OnButtonDown = null;
                }
                else if (root is GUICustomComponent cc)
                {
                    cc.OnUpdate = null;
                    cc.OnDraw = null;
                }
                else if (root is GUITickBox tb)
                {
                    tb.OnSelected = null;
                }

                if (root.Children != null)
                {
                    foreach (GUIComponent child in root.Children)
                    {
                        ClearUiTreeCallbacks(child);
                    }
                }
            }
            catch { }
        }
#endif

        public void DisposeUi()
        {
            if (ReferenceEquals(_activeCapture, this))
            {
                _activeCapture = null;
            }

#if CLIENT
            _captureStartedThisFrame = false;
            _hasDefaultBtnColors = false;
            _cachedConflictHash = int.MinValue;
            _cachedHasConflict = false;
            _cachedConflictTooltip = string.Empty;
            _appliedBtnTooltip = null;
            if (_bindButton != null)
            {
                _bindButton.OnClicked = null;
                _bindButton.OnAddedToGUIUpdateList = null;
                _bindButton = null;
            }
            if (_capturePoller != null)
            {
                _capturePoller.OnUpdate = null;
                _capturePoller.OnDraw = null;
                _capturePoller = null;
            }
            if (MainUI != null)
            {
                ClearUiTreeCallbacks(MainUI);
                try
                {
                    MainUI.ClearChildren();
                    if (MainUI.RectTransform != null)
                    {
                        MainUI.RectTransform.Parent = null;
                    }
                }
                catch { }
                MainUI = null;
            }
#endif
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
            catch
            {
                // Headless CoreCLR test environment
            }
            return fallback;
        }

        private static Dictionary<string, KeySpec> BuildKeySpecTable()
        {
            var dict = new Dictionary<string, KeySpec>(StringComparer.OrdinalIgnoreCase);

            void Add(string canonical, int vk, string display, params string[] aliases)
            {
                var spec = new KeySpec(canonical, vk, display);
                dict[canonical] = spec;
                for (int i = 0; i < aliases.Length; i++)
                {
                    dict[aliases[i]] = spec;
                }
            }

            for (char c = 'A'; c <= 'Z'; c++)
            {
                string name = c.ToString();
                Add(name, c, name);
            }

            for (int d = 0; d <= 9; d++)
            {
                string digit = d.ToString();
                Add("D" + digit, 48 + d, digit, digit);
                Add("NumPad" + digit, 96 + d, "Num" + digit, "Num" + digit);
            }

            for (int f = 1; f <= 12; f++)
            {
                string fn = "F" + f;
                Add(fn, 111 + f, fn);
            }

            Add("Space", 32, "Space");
            Add("Tab", 9, "Tab");
            Add("Enter", 13, "Enter", "Return");
            Add("Back", 8, "Backspace", "Backspace");
            Add("Insert", 45, "Ins", "Ins");
            Add("Delete", 46, "Del", "Del");
            Add("Home", 36, "Home");
            Add("End", 35, "End");
            Add("PageUp", 33, "PgUp", "PgUp");
            Add("PageDown", 34, "PgDn", "PgDn");
            Add("Left", 37, "Left");
            Add("Up", 38, "Up");
            Add("Right", 39, "Right");
            Add("Down", 40, "Down");
            Add("CapsLock", 20, "Caps");
            Add("LeftShift", 160, "LShift");
            Add("RightShift", 161, "RShift");
            Add("LeftControl", 162, "LCtrl");
            Add("RightControl", 163, "RCtrl");
            Add("LeftAlt", 164, "LAlt");
            Add("RightAlt", 165, "RAlt");
            Add("OemTilde", 192, "~", "`", "~");
            Add("OemMinus", 189, "-", "-");
            Add("OemPlus", 187, "=", "=", "+");
            Add("OemOpenBrackets", 219, "[", "[");
            Add("OemCloseBrackets", 221, "]", "]");
            Add("OemPipe", 220, "\\", "\\");
            Add("OemSemicolon", 186, ";", ";");
            Add("OemQuotes", 222, "'", "'");
            Add("OemComma", 188, ",", ",");
            Add("OemPeriod", 190, ".", ".");
            Add("OemQuestion", 191, "/", "/");

            return dict;
        }
    }

    /// <summary>
    /// Pure shared input targeting and crush-depth safety confirmation policy for personal shields.
    /// Deterministic and directly unit-testable on both Client and Server without live Barotrauma UI.
    /// </summary>
    public static class PersonalShieldInputPolicy
    {
        public const double CrushDepthConfirmWindowSec = 0.65;

        public readonly struct PersonalShieldTargetCandidate
        {
            public readonly ushort ItemId;
            public readonly ShieldCategory Category;
            public readonly InvSlotType Slot;
            public readonly bool IsEnabled;
            public readonly bool IsOperational;
            public readonly bool IsInterferenceDisabled;
            public readonly int InterferencePriority;
            public readonly bool IsProsthetic;

            public PersonalShieldTargetCandidate(
                ushort itemId,
                ShieldCategory category,
                InvSlotType slot,
                bool isEnabled,
                bool isOperational,
                bool isInterferenceDisabled,
                int interferencePriority,
                bool isProsthetic)
            {
                ItemId = itemId;
                Category = category;
                Slot = slot;
                IsEnabled = isEnabled;
                IsOperational = isOperational;
                IsInterferenceDisabled = isInterferenceDisabled;
                InterferencePriority = interferencePriority;
                IsProsthetic = isProsthetic;
            }
        }

        private static readonly InvSlotType[] PrimaryToggleScanOrder =
        {
            InvSlotType.OuterClothes,
            InvSlotType.Bag,
            InvSlotType.LeftHand,
            InvSlotType.RightHand
        };

        /// <summary>
        /// Deterministic target selector for the Primary Personal Shield Toggle hotkey:
        /// <list type="number">
        ///   <item><description>Highest-priority active (enabled &amp; non-interfered) 360° shield (<c>OuterClothes</c> &gt; <c>Bag</c>).</description></item>
        ///   <item><description>Else highest-priority equipped 360° shield (<c>OuterClothes</c> &gt; <c>Bag</c>) so pressing the key re-enables it.</description></item>
        ///   <item><description>Else held directional Buckler (<c>LeftHand</c> / <c>RightHand</c>, never prosthetic arm).</description></item>
        /// </list>
        /// Never targets <c>aegis_prosthetic_arm</c> (which uses native FireMode keys <c>N</c>/<c>M</c>).
        /// </summary>
        public static ushort SelectPrimaryToggleTargetId(ReadOnlySpan<PersonalShieldTargetCandidate> candidates)
        {
            if (candidates.Length == 0)
            {
                return 0;
            }

            // Pass 1: Highest-priority active (enabled & not interference-disabled) 360° shield
            int bestActive360 = -1;
            for (int i = 0; i < candidates.Length; i++)
            {
                ref readonly var c = ref candidates[i];
                if (c.ItemId == 0 || c.Category != ShieldCategory.Personal360 || c.IsProsthetic) { continue; }
                if (!c.IsEnabled || c.IsInterferenceDisabled) { continue; }
                if (bestActive360 < 0 || IsHigherPriority360(in c, in candidates[bestActive360]))
                {
                    bestActive360 = i;
                }
            }
            if (bestActive360 >= 0)
            {
                return candidates[bestActive360].ItemId;
            }

            // Pass 2: Any equipped 360° shield (preferring higher priority, then OuterClothes > Bag)
            int bestAny360 = -1;
            for (int i = 0; i < candidates.Length; i++)
            {
                ref readonly var c = ref candidates[i];
                if (c.ItemId == 0 || c.Category != ShieldCategory.Personal360 || c.IsProsthetic) { continue; }
                if (bestAny360 < 0 || IsHigherPriority360(in c, in candidates[bestAny360]))
                {
                    bestAny360 = i;
                }
            }
            if (bestAny360 >= 0)
            {
                return candidates[bestAny360].ItemId;
            }

            // Pass 3: Fallback to held directional Buckler (LeftHand > RightHand; never prosthetic)
            int bestBuckler = -1;
            for (int i = 0; i < candidates.Length; i++)
            {
                ref readonly var c = ref candidates[i];
                if (c.ItemId == 0 || c.Category != ShieldCategory.PersonalDirectional || c.IsProsthetic) { continue; }
                if (c.Slot != InvSlotType.LeftHand && c.Slot != InvSlotType.RightHand) { continue; }
                if (bestBuckler < 0 || IsHigherPriorityBuckler(in c, in candidates[bestBuckler]))
                {
                    bestBuckler = i;
                }
            }
            return bestBuckler >= 0 ? candidates[bestBuckler].ItemId : (ushort)0;
        }

        private static bool IsHigherPriority360(in PersonalShieldTargetCandidate a, in PersonalShieldTargetCandidate b)
        {
            if (a.InterferencePriority != b.InterferencePriority)
            {
                return a.InterferencePriority > b.InterferencePriority;
            }
            int rankA = GetSlotRank360(a.Slot);
            int rankB = GetSlotRank360(b.Slot);
            if (rankA != rankB)
            {
                return rankA > rankB;
            }
            if (a.IsOperational != b.IsOperational)
            {
                return a.IsOperational;
            }
            return a.ItemId < b.ItemId;
        }

        private static bool IsHigherPriorityBuckler(in PersonalShieldTargetCandidate a, in PersonalShieldTargetCandidate b)
        {
            int rankA = a.Slot == InvSlotType.LeftHand ? 2 : 1;
            int rankB = b.Slot == InvSlotType.LeftHand ? 2 : 1;
            if (rankA != rankB)
            {
                return rankA > rankB;
            }
            if (a.IsEnabled != b.IsEnabled)
            {
                return a.IsEnabled;
            }
            return a.ItemId < b.ItemId;
        }

        private static int GetSlotRank360(InvSlotType slot) => slot switch
        {
            InvSlotType.OuterClothes => 2,
            InvSlotType.Bag => 1,
            _ => 0
        };

        /// <summary>
        /// Resolves the equipped <see cref="Item"/> targeted by the Primary Personal Shield Toggle hotkey on
        /// <paramref name="character"/> (ignoring stowed/carried items and prosthetic arms).
        /// </summary>
        public static Item? ResolvePrimaryToggleTarget(Character? character, out InvSlotType matchedSlot)
        {
            matchedSlot = InvSlotType.None;
            if (character == null || character.Removed || character.IsDead || character.Inventory == null)
            {
                return null;
            }

            CharacterInventory inv = character.Inventory;
            Span<PersonalShieldTargetCandidate> candidates = stackalloc PersonalShieldTargetCandidate[PrimaryToggleScanOrder.Length];
            Item?[] matchedItems = new Item?[PrimaryToggleScanOrder.Length];
            int count = 0;

            for (int i = 0; i < PrimaryToggleScanOrder.Length; i++)
            {
                InvSlotType slot = PrimaryToggleScanOrder[i];
                Item? item = inv.GetItemInLimbSlot(slot);
                if (item == null || item.Removed) { continue; }

                bool duplicate = false;
                for (int k = 0; k < count; k++)
                {
                    if (ReferenceEquals(matchedItems[k], item))
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (duplicate) { continue; }

                if (!ShieldDefinitions.TryGet(item, out ShieldDefinition? def) || def == null) { continue; }
                if (!PersonalShieldManager.IsValidActiveEquipSlot(def, slot)) { continue; }
                if (PersonalShieldManager.IsProstheticShieldDef(def)) { continue; }

                var state = ShieldStateStore.GetOrCreate(item);
                bool enabled = state != null ? state.IsEnabled : def.DefaultEnabled;
                bool operational = state != null && state.IsOperational;
                bool interfered = state != null && state.IsInterferenceDisabled;

                candidates[count] = new PersonalShieldTargetCandidate(
                    item.ID,
                    def.Category,
                    slot,
                    enabled,
                    operational,
                    interfered,
                    def.InterferencePriority,
                    isProsthetic: false);
                matchedItems[count] = item;
                count++;
            }

            if (count == 0)
            {
                return null;
            }

            ushort winnerId = SelectPrimaryToggleTargetId(candidates.Slice(0, count));
            for (int i = 0; i < count; i++)
            {
                if (candidates[i].ItemId == winnerId && matchedItems[i] != null)
                {
                    matchedSlot = candidates[i].Slot;
                    return matchedItems[i];
                }
            }

            return null;
        }

        public static Item? ResolvePrimaryToggleTarget(Character? character) =>
            ResolvePrimaryToggleTarget(character, out _);

        /// <summary>
        /// Universal emergency crush-depth double-tap guard covering ALL emergency-seal personal shields
        /// (<c>vanguard_phase_harness</c> 4,000 m / 0 m base, <c>aegis_combat_divingsuit</c> 6,000 m / 5,000 m base,
        /// and <c>aegis_abyss_divingsuit</c> 7,000 m / 6,300 m base).
        /// Returns <c>true</c> only when toggling the shield OFF would expose the wearer to lethal depth pressure.
        /// </summary>
        public static bool ShouldRequireCrushDepthConfirm(
            float emergencyPressureProtectionMeters,
            bool isEnabled,
            bool isOperational,
            bool inWaterOrLethalPressure,
            float currentDepthMeters,
            float wearableBasePressureProtectionMeters)
        {
            if (!float.IsFinite(emergencyPressureProtectionMeters) || emergencyPressureProtectionMeters <= 0f)
            {
                return false;
            }
            if (!isEnabled || !isOperational || !inWaterOrLethalPressure)
            {
                return false;
            }
            if (!float.IsFinite(currentDepthMeters))
            {
                return false;
            }

            float safeBase = float.IsFinite(wearableBasePressureProtectionMeters)
                ? Math.Max(0f, wearableBasePressureProtectionMeters)
                : 0f;
            return currentDepthMeters > safeBase;
        }

        /// <summary>
        /// Evaluates a hotkey press against the <see cref="CrushDepthConfirmWindowSec"/> (0.65 s) double-tap gate.
        /// Returns <c>true</c> when the toggle should execute immediately (either no confirmation needed or
        /// confirmed by a second tap within the window), or <c>false</c> when the first tap arms confirmation.
        /// </summary>
        public static bool EvaluateConfirmTap(
            ushort itemId,
            bool requiresConfirm,
            double now,
            ref ushort pendingItemId,
            ref double pendingUntil)
        {
            if (!requiresConfirm || itemId == 0 || !double.IsFinite(now))
            {
                pendingItemId = 0;
                pendingUntil = 0.0;
                return true;
            }

            if (pendingItemId == itemId && now <= pendingUntil)
            {
                pendingItemId = 0;
                pendingUntil = 0.0;
                return true;
            }

            pendingItemId = itemId;
            pendingUntil = now + CrushDepthConfirmWindowSec;
            return false;
        }

        /// <summary>Returns <c>true</c> while <paramref name="itemId"/> is actively awaiting a second confirm tap.</summary>
        public static bool IsConfirmPending(ushort itemId, double now, ushort pendingItemId, double pendingUntil) =>
            itemId != 0 && double.IsFinite(now) && pendingItemId == itemId && now <= pendingUntil;
    }
}

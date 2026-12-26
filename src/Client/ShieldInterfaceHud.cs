using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Standard Barotrauma-native machine and equipment HUD layer for Aegis Energy Shields
    /// (<c>subshield_console</c>, Periscope Gunner HUD for Bastion Shield Turrets, EVA Retrofit Placement HUD,
    /// <c>sanctuary_dome_projector</c>, and personal wearables).
    /// </summary>
    public sealed partial class ShieldInterfaceHud
    {
        public static ShieldInterfaceHud? Instance { get; private set; }

        // Standard Barotrauma UI palette (live GUIStyle lookups + subtle Descendants plum/teal;
        // switches cleanly to Okabe-Ito protanopia/deuteranopia-safe hues when ColorblindSafeMode is enabled)
        private static bool IsColorblindSafe => ShieldDefinitions.Settings.ColorblindSafeMode;
        private static Color UiTextNormal => GUIStyle.TextColorNormal.Value;
        private static Color UiTextBright => GUIStyle.TextColorBright.Value;
        private static Color UiGreen => IsColorblindSafe ? CbSkyBlue : GUIStyle.Green.Value;
        private static Color UiBlue => IsColorblindSafe ? CbSkyBlue : GUIStyle.Blue.Value;
        private static Color UiOrange => IsColorblindSafe ? CbGoldYellow : GUIStyle.Orange.Value;
        private static Color UiRed => IsColorblindSafe ? CbVermilion : GUIStyle.Red.Value;

        private static readonly Color CbSkyBlue = new Color(86, 196, 240, 255);
        private static readonly Color CbGoldYellow = new Color(245, 204, 68, 255);
        private static readonly Color CbVermilion = new Color(230, 104, 34, 255);
        private static readonly Color CbMagenta = new Color(212, 122, 224, 255);
        private static readonly Color CbMagentaDim = new Color(148, 86, 158, 255);

        private static readonly Color UiVioletBase = new Color(172, 122, 196, 255);
        private static readonly Color UiVioletDimBase = new Color(122, 92, 146, 255);
        private static readonly Color UiMarineTealBase = new Color(102, 184, 174, 255);
        private static Color UiViolet => IsColorblindSafe ? CbMagenta : UiVioletBase;
        private static Color UiVioletDim => IsColorblindSafe ? CbMagentaDim : UiVioletDimBase;
        private static Color UiMarineTeal => IsColorblindSafe ? CbSkyBlue : UiMarineTealBase;
        private static readonly Color UiOverchargeIce = new Color(156, 214, 224, 255);
        private static readonly Color UiMutedWarm = new Color(170, 165, 142, 255);
        private static readonly Color UiPanelTint = new Color(225, 232, 238, 255);

        private const double SliderPostDragGuardSec = 0.60;
        private const double SwitchPostClickGuardSec = 0.35;
        private const double HitTickFadeDurationSec = 3.5;
        private const int MaxDiagramArcSegments = 48;

        internal enum PanelArchetype : byte
        {
            None = 0,
            SubConsole = 1,
            PersonalDirectional = 2,
            PersonalHelios = 3,
            PersonalVanguard = 4,
            DeployableDome = 5
        }

        private sealed class DiegeticPanel
        {
            public Item Item = null!;
            public PanelArchetype Archetype;
            public GUIFrame RootFrame = null!;
            public Point CachedGuiFrameSize;

            // Submarine MiniMap viewport (lazy-built in UpdateHUDComponentSpecific)
            public GUIFrame? ViewportFrame;
            public GUIFrame? MiniMapHost;
            public GUIFrame? MiniMapFrame;
            public GUICustomComponent? DiagramOverlay;
            public Submarine? CachedSub;
            public Rectangle CachedDockedBorders;
            public bool HasCachedDockedBorders;
            public int CachedDockedCount = -1;
            public double NextDockedBordersCheckTime;
            public Point CachedMiniMapHostSize;
            public bool MiniMapBuildAttempted;
            public Vector2 DiagramCenterUi;
            public bool HiddenForBagStow;

            // Console cardinal quick-aim bar (Bow / Dorsal / Stern / Ventral) for Focus-capable cores
            public GUIFrame? QuickAimBar;
            public GUIButton? AimBowButton;
            public GUIButton? AimDorsalButton;
            public GUIButton? AimSternButton;
            public GUIButton? AimVentralButton;

            // Tracked auto-scaled text blocks & tile captions for dynamic resize re-normalization
            public readonly List<GUITextBlock> AutoScaledTextBlocks = new List<GUITextBlock>(16);
            public readonly List<GUITextBlock> TileCaptionBlocks = new List<GUITextBlock>(8);

            // Console per-unit target selector (0 strictly when no console-managed shields are connected)
            public ushort SelectedTargetItemId;
            public GUIButton? TargetPrevButton;
            public GUIButton? TargetNextButton;
            public GUIFrame? TargetLabelFrame;
            public GUITextBlock? TargetLabelText;
            public GUIFrame? PowerLoadTileFrame;
            public bool SelectedUnitIsFixedBarrier;
            public float FixedBarrierBearingDeg;
            public float TileCaptionBaseScale = 1.0f;

            // Dynamic console tile captions (relabelled cleanly when cycling Cores / Fixed Retrofits)
            public GUITextBlock? RightTelemetryCaptionText;
            public GUITextBlock? LeftSwitchCaptionText;
            public GUITextBlock? ModeCaptionText;

            // Interactive drag & anti-snapback guards
            public bool SuppressCallbacks;
            public bool IsDraggingAim;
            public double LastDiagramUpdateTime;
            public float LocalAimAngleDeg;
            public float LastSentAimDeg = float.NaN;
            public float LastSentSliderVal = float.NaN;
            public double AimLockUntil;
            public double SliderLockUntil;
            public double PowerLockUntil;
            public double FocusLockUntil;
            public double OverchargeLockUntil;

            // Controls & status indicators
            public GUIButton? PowerButton;
            public GUITickBox? PowerLed;

            public GUIButton? FocusSwitch;
            public GUITickBox? FocusLed;

            public GUIButton? OverchargeSwitch;
            public GUITickBox? OverchargeLed;

            public GUIButton? DischargeButton;

            public GUIScrollBar? RechargeSlider;
            public GUIFrame? RechargeSliderTrackFill;
            public GUITextBlock? RechargePctText;

            public GUIScrollBar? DomeRadiusSlider;
            public GUIFrame? DomeRadiusTrackFill;
            public GUITextBlock? DomeRadiusText;
            public float LocalDomeRadiusPx = 180f;

            public GUIProgressBar? IntegrityBar;
            public GUITextBlock? IntegrityValueText;

            public GUIProgressBar? SecondaryBar; // Capacitor (Console) or Phase Charge (Vanguard)
            public GUITextBlock? SecondaryValueText;

            public GUITextBlock? StatusValueText;
            public GUITextBlock? GridValueText;
            public GUITextBlock? CapValueText;
            public GUITextBlock? ExtraBadgeText;
            public GUITextBlock? AimValueText;

            // String & integer key caches to avoid per-frame string/RichString/layout allocations
            public int CachedLocVersion = -1;
            public bool CachedShowNumericReadouts;
            public string CacheTargetLabel = string.Empty;
            public string CacheTargetUnitName = string.Empty;
            public long CacheTargetSelectorKey = long.MinValue;
            public string CacheRightTelemetryCaption = string.Empty;
            public string CacheLeftSwitchCaption = string.Empty;
            public string CacheModeCaption = string.Empty;
            public string CacheStatus = string.Empty;
            public long CacheStatusKey = long.MinValue;
            public string CacheIntegrity = string.Empty;
            public string CacheSecondary = string.Empty;
            public string CacheGrid = string.Empty;
            public string CacheCap = string.Empty;
            public string CacheExtra = string.Empty;
            public string CacheAim = string.Empty;
            public string CacheSlider = string.Empty;
            public string CacheTargetTooltip = string.Empty;
            public string CacheIntegrityTooltip = string.Empty;
            public string CachePowerLoadTooltip = string.Empty;
            public string CacheRechargeTooltip = string.Empty;
            public string CacheFocusSwitchTooltip = string.Empty;
            public string CachePersonalIntegrityTooltip = string.Empty;
            public string CachePersonalPhaseTooltip = string.Empty;

            public int CacheHpInt = int.MinValue;
            public int CacheMaxHpInt = int.MinValue;
            public int CachePctInt = int.MinValue;
            public int CacheGridInt = int.MinValue;
            public int CacheCapInt = int.MinValue;
            public int CacheRightMetricKey = int.MinValue;
            public int CacheModeBadgeKey = int.MinValue;
            public int CacheDomeCoverageKey = int.MinValue;
            public int CacheAimDeg = int.MinValue;
            public int CacheSliderInt = int.MinValue;
            public int CachePhasePct = int.MinValue;
            public int CacheCellPct = int.MinValue;
            public int CacheUpgradeLevelKey = int.MinValue;
            public int CacheUpgradeTipMaxHpInt = int.MinValue;
            public int CacheUpgradeTipRechTenths = int.MinValue;

            // Per-panel diagram / schematic caption caches
            public int CacheSchematicRadInt = int.MinValue;
            public int CacheSchematicScaleHundredths = int.MinValue;
            public string CacheSchematicRadText = string.Empty;
            public string CacheSchematicPwrText = string.Empty;
            public int CacheDiagramCaptionMode = -1;
            public int CacheDiagramCaptionDeg = int.MinValue;
            public string CacheDiagramCaptionText = string.Empty;
        }

        private static readonly List<ShieldRuntimeState> ConsoleTargetScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<ShieldRuntimeState> ValidTargetScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<(CustomInterface Ci, DiegeticPanel Panel, int Width, int Height)> PersonalStripLayoutScratch =
            new List<(CustomInterface, DiegeticPanel, int, int)>(8);
        private static readonly Dictionary<string, string> LocCache = new Dictionary<string, string>(64, StringComparer.Ordinal);
        private static LanguageIdentifier _cachedLocLanguage = LanguageIdentifier.None;
        private static int _locVersion;

        private readonly ConditionalWeakTable<CustomInterface, DiegeticPanel> _panels =
            new ConditionalWeakTable<CustomInterface, DiegeticPanel>();

        private readonly List<WeakReference<GUIFrame>> _trackedRoots = new List<WeakReference<GUIFrame>>(32);
        private readonly List<WeakReference<CustomInterface>> _trackedHosts = new List<WeakReference<CustomInterface>>(32);
        // Reusable Vanilla GUIStyle overlay widgets (instance-scoped & disposed on Stop/round-end for clean ALC unload)
        private GUIFrame? _periscopeFrame;
        private GUIProgressBar? _periscopeIntegrityBar;
        private GUIProgressBar? _periscopeCapacitorBar;
        private GUIFrame? _retrofitPromptFrame;
        private bool _initialized;

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            RegisterPatches(harmony);
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;
        }

        public void OnLoadCompleted()
        {
            ClearLocalizationCaches();
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            for (int i = 0; i < _trackedHosts.Count; i++)
            {
                if (_trackedHosts[i].TryGetTarget(out var ci) && ci != null)
                {
                    if (_panels.TryGetValue(ci, out var panel))
                    {
                        if (panel.HiddenForBagStow && ci.GuiFrame != null)
                        {
                            try { ci.GuiFrame.Visible = true; } catch { }
                            panel.HiddenForBagStow = false;
                        }
                        ClearPanelDelegatesAndChildren(panel);
                    }
                    try
                    {
                        if (ci.uiElementContainer != null)
                        {
                            ci.uiElementContainer.Visible = true;
                            ci.uiElementContainer.IgnoreLayoutGroups = false;
                        }
                    }
                    catch { }
                }
            }

            for (int i = 0; i < _trackedRoots.Count; i++)
            {
                if (_trackedRoots[i].TryGetTarget(out var root) && root != null)
                {
                    ClearComponentTreeCallbacks(root);
                    try
                    {
                        root.ClearChildren();
                        if (root.RectTransform != null)
                        {
                            root.RectTransform.Parent = null;
                        }
                    }
                    catch { }
                }
            }

            _trackedRoots.Clear();
            _trackedHosts.Clear();
            _panels.Clear();
            DisposeOverlayWidgets();
            ClearScratchLists();
            ClearLocalizationCaches();
            ClientShieldDrawUtils.ResetLogThrottle();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        internal static void ClearScratchLists()
        {
            ConsoleTargetScratch.Clear();
            ValidTargetScratch.Clear();
            PersonalStripLayoutScratch.Clear();
        }

        private static void ClearLocalizationCaches()
        {
            LocCache.Clear();
            _locVersion++;
            ResetPeriscopeHudCache();
            ResetRetrofitHudCache();
        }

        private static void EnsureLocCacheLanguageCurrent()
        {
            try
            {
                LanguageIdentifier currentLang = GameSettings.CurrentConfig.Language;
                if (currentLang != _cachedLocLanguage)
                {
                    _cachedLocLanguage = currentLang;
                    ClearLocalizationCaches();
                }
            }
            catch
            {
                // Headless test environments may not initialize GameSettings.CurrentConfig
            }
        }

        private static void ClearPanelDelegatesAndChildren(DiegeticPanel? panel)
        {
            if (panel == null) { return; }
            try
            {
                if (panel.DiagramOverlay != null)
                {
                    panel.DiagramOverlay.OnDraw = null;
                    panel.DiagramOverlay.OnUpdate = null;
                }
                if (panel.TargetPrevButton != null) { panel.TargetPrevButton.OnClicked = null; }
                if (panel.TargetNextButton != null) { panel.TargetNextButton.OnClicked = null; }
                if (panel.AimBowButton != null) { panel.AimBowButton.OnClicked = null; }
                if (panel.AimDorsalButton != null) { panel.AimDorsalButton.OnClicked = null; }
                if (panel.AimSternButton != null) { panel.AimSternButton.OnClicked = null; }
                if (panel.AimVentralButton != null) { panel.AimVentralButton.OnClicked = null; }
                if (panel.PowerButton != null) { panel.PowerButton.OnClicked = null; }
                if (panel.FocusSwitch != null) { panel.FocusSwitch.OnClicked = null; }
                if (panel.OverchargeSwitch != null) { panel.OverchargeSwitch.OnClicked = null; }
                if (panel.DischargeButton != null) { panel.DischargeButton.OnClicked = null; }
                if (panel.RechargeSlider != null)
                {
                    panel.RechargeSlider.OnMoved = null;
                    panel.RechargeSlider.OnReleased = null;
                }
                if (panel.DomeRadiusSlider != null)
                {
                    panel.DomeRadiusSlider.OnMoved = null;
                    panel.DomeRadiusSlider.OnReleased = null;
                }

                panel.AutoScaledTextBlocks.Clear();
                panel.TileCaptionBlocks.Clear();
                panel.QuickAimBar = null;
                panel.AimBowButton = null;
                panel.AimDorsalButton = null;
                panel.AimSternButton = null;
                panel.AimVentralButton = null;
                panel.IsDraggingAim = false;
                panel.SelectedUnitIsFixedBarrier = false;
                panel.FixedBarrierBearingDeg = 0f;
                panel.CachedSub = null;
                panel.HasCachedDockedBorders = false;
                panel.CachedDockedBorders = Rectangle.Empty;
                panel.CachedDockedCount = -1;
                panel.NextDockedBordersCheckTime = 0.0;
                InvalidateAllPanelCaches(panel);
                panel.CacheTargetTooltip = string.Empty;
                panel.CacheIntegrityTooltip = string.Empty;
                panel.CachePowerLoadTooltip = string.Empty;
                panel.CacheRechargeTooltip = string.Empty;
                panel.CacheFocusSwitchTooltip = string.Empty;
                panel.CachePersonalIntegrityTooltip = string.Empty;
                panel.CachePersonalPhaseTooltip = string.Empty;
                panel.TargetLabelFrame = null;
                panel.PowerLoadTileFrame = null;

                if (panel.RootFrame != null)
                {
                    ClearComponentTreeCallbacks(panel.RootFrame);
                }
                panel.MiniMapHost?.ClearChildren();
                panel.MiniMapFrame = null;
                panel.RootFrame?.ClearChildren();
                if (panel.RootFrame?.RectTransform != null)
                {
                    panel.RootFrame.RectTransform.Parent = null;
                }
            }
            catch { }
        }

        private static void ClearComponentTreeCallbacks(GUIComponent? root)
        {
            if (root == null) { return; }
            try
            {
                if (root is GUIButton btn)
                {
                    btn.OnClicked = null;
                }
                else if (root is GUIScrollBar sb)
                {
                    sb.OnMoved = null;
                    sb.OnReleased = null;
                }
                else if (root is GUITickBox tb)
                {
                    tb.OnSelected = null;
                }
                else if (root is GUICustomComponent cc)
                {
                    cc.OnDraw = null;
                    cc.OnUpdate = null;
                }

                if (root.Children != null)
                {
                    foreach (var child in root.Children)
                    {
                        ClearComponentTreeCallbacks(child);
                    }
                }
            }
            catch { }
        }

        private void HandleRoundEnded()
        {
            PruneDeadWeakRefs(_trackedRoots);
            PruneDeadWeakRefs(_trackedHosts);
            DisposeOverlayWidgets();
            ClearScratchLists();
            ResetPeriscopeHudCache();
            ResetRetrofitHudCache();
        }

        private void DisposeOverlayWidgets()
        {
            DisposeSingleOverlayWidget(ref _periscopeFrame);
            DisposeSingleOverlayWidget(ref _periscopeIntegrityBar);
            DisposeSingleOverlayWidget(ref _periscopeCapacitorBar);
            DisposeSingleOverlayWidget(ref _retrofitPromptFrame);

            static void DisposeSingleOverlayWidget<T>(ref T? widget) where T : GUIComponent
            {
                if (widget == null) { return; }
                try
                {
                    widget.ClearChildren();
                    if (widget.RectTransform != null) { widget.RectTransform.Parent = null; }
                }
                catch { }
                widget = null;
            }
        }

        // ---- Harmony Patch Registration ----

        internal static void RegisterPatches(Harmony harmony)
        {
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CustomInterface), "CreateGUI", Type.EmptyTypes),
                typeof(ShieldInterfaceHud),
                "ShieldInterfaceHud: Failed to locate CustomInterface.CreateGUI().",
                postfix: nameof(CreateGuiPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.UpdateHUDComponentSpecific), new[] { typeof(Character), typeof(float), typeof(Camera) }),
                typeof(ShieldInterfaceHud),
                "ShieldInterfaceHud: Failed to locate CustomInterface.UpdateHUDComponentSpecific(Character, float, Camera).",
                postfix: nameof(UpdateHudPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Controller), nameof(Controller.DrawHUD), new[] { typeof(SpriteBatch), typeof(Character) }),
                typeof(ShieldInterfaceHud),
                "ShieldInterfaceHud: Failed to locate Controller.DrawHUD(SpriteBatch, Character).",
                postfix: nameof(ControllerDrawHudPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Holdable), nameof(Holdable.DrawHUD), new[] { typeof(SpriteBatch), typeof(Character) }),
                typeof(ShieldInterfaceHud),
                "ShieldInterfaceHud: Failed to locate Holdable.DrawHUD(SpriteBatch, Character).",
                postfix: nameof(HoldableDrawHudPostfix));
        }

        // ---- Harmony Postfix: CustomInterface.CreateGUI & UpdateHUDComponentSpecific ----

        private static void CreateGuiPostfix(CustomInterface __instance)
        {
            var inst = Instance;
            if (inst == null || __instance == null) { return; }
            if (__instance.GuiFrame == null || __instance.uiElementContainer == null) { return; }

            Item? item = __instance.Item;
            if (item == null || item.Removed) { return; }

            PanelArchetype archetype = ClassifyArchetype(item);
            if (archetype == PanelArchetype.None) { return; }

            try
            {
                inst.BuildDiegeticPanel(__instance, item, archetype);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError("ShieldInterfaceHud.CreateGUI", $"ShieldInterfaceHud.CreateGUI error on {item.Prefab?.Identifier}", ex);
            }
        }

        private static PanelArchetype ClassifyArchetype(Item item)
        {
            string? id = item.Prefab?.Identifier.Value;
            if (string.IsNullOrEmpty(id)) { return PanelArchetype.None; }

            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return PanelArchetype.SubConsole;
            }

            if (!ShieldDefinitions.TryGet(id, out var def))
            {
                return PanelArchetype.None;
            }

            // Submarine shield generators/emitters are managed exclusively via subshield_console
            switch (def.Category)
            {
                case ShieldCategory.PersonalDirectional:
                    return PanelArchetype.PersonalDirectional;
                case ShieldCategory.Personal360:
                    return def.PhaseDischargeRadiusPx > 0f
                        ? PanelArchetype.PersonalVanguard
                        : PanelArchetype.PersonalHelios;
                case ShieldCategory.DeployableDome:
                    return PanelArchetype.DeployableDome;
                default:
                    return PanelArchetype.None;
            }
        }

        private static void UpdateHudPostfix(CustomInterface __instance)
        {
            var inst = Instance;
            if (inst == null || __instance == null) { return; }

            if (!inst._panels.TryGetValue(__instance, out var panel)) { return; }
            if (panel.Item == null || panel.Item.Removed) { return; }

            try
            {
                if (__instance.uiElementContainer != null)
                {
                    __instance.uiElementContainer.Visible = false;
                }

                // Hide Aegis-IV directional buckler HUD whenever stowed in Bag (only show when held in hand / prosthetic)
                if (panel.Archetype == PanelArchetype.PersonalDirectional && IsDirectionalShieldStowedInBag(panel.Item))
                {
                    panel.HiddenForBagStow = true;
                    panel.RootFrame.Visible = false;
                    if (__instance.GuiFrame != null) { __instance.GuiFrame.Visible = false; }
                    panel.IsDraggingAim = false;
                    return;
                }

                if (panel.HiddenForBagStow)
                {
                    panel.HiddenForBagStow = false;
                    if (__instance.GuiFrame != null) { __instance.GuiFrame.Visible = true; }
                }

                if (__instance.GuiFrame != null)
                {
                    panel.RootFrame.Visible = __instance.GuiFrame.Visible;
                    if (!__instance.GuiFrame.Visible)
                    {
                        panel.IsDraggingAim = false;
                        return;
                    }

                    // Dynamic screen-safe vertical stacker for ALL active personal shield HUD strips
                    // (eliminates off-screen prosthetic clipping at all resolutions and 720p/800p strip overlap)
                    if (IsPersonalStripArchetype(panel.Archetype))
                    {
                        inst.RepackActivePersonalStrips();
                    }

                    // Keep root container synchronized if GuiFrame resizes without re-invoking CreateGUI
                    Point frameSize = __instance.GuiFrame.Rect.Size;
                    if (frameSize != panel.CachedGuiFrameSize && frameSize.X > 40 && frameSize.Y > 40)
                    {
                        bool isMachinePanel = panel.Archetype == PanelArchetype.SubConsole || panel.Archetype == PanelArchetype.DeployableDome;
                        ComputeInnerFrameRect(__instance, isMachinePanel, out Point innerSize, out Point innerOffset);
                        panel.RootFrame.RectTransform.NonScaledSize = innerSize;
                        panel.RootFrame.RectTransform.AbsoluteOffset = innerOffset;
                        panel.RootFrame.ForceLayoutRecalculation();
                        ClampSliderThumbSize(panel.RechargeSlider);
                        ClampSliderThumbSize(panel.DomeRadiusSlider);
                        if (panel.AutoScaledTextBlocks.Count > 0 || panel.TileCaptionBlocks.Count > 0)
                        {
                            FinalizeAutoScaledTextBlocks(
                                panel.AutoScaledTextBlocks,
                                panel.TileCaptionBlocks.Count > 0 ? panel.TileCaptionBlocks : null,
                                out float resizedCaptionScale);
                            if (panel.TileCaptionBlocks.Count > 0)
                            {
                                panel.TileCaptionBaseScale = resizedCaptionScale;
                            }
                        }
                        panel.CachedGuiFrameSize = frameSize;
                    }
                }

                EnsureLocCacheLanguageCurrent();
                bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;
                if (panel.CachedLocVersion != _locVersion || panel.CachedShowNumericReadouts != showNumeric)
                {
                    panel.CachedLocVersion = _locVersion;
                    panel.CachedShowNumericReadouts = showNumeric;
                    InvalidateAllPanelCaches(panel);
                }

                inst.RefreshPanelState(panel, allowMiniMapBuild: true);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError("ShieldInterfaceHud.UpdateHUD", $"ShieldInterfaceHud.UpdateHUD error on {panel.Item.Prefab?.Identifier}", ex);
            }
        }

        // ---- Shared WeakRef, Localization & Zero-Alloc UI Setter Helpers ----

        private static void PruneDeadWeakRefs<T>(List<WeakReference<T>> list, T? addUnique = null) where T : class
        {
            bool alreadyTracked = false;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (!list[i].TryGetTarget(out T? existing) || existing == null)
                {
                    list.RemoveAt(i);
                }
                else if (addUnique != null && ReferenceEquals(existing, addUnique))
                {
                    alreadyTracked = true;
                }
            }
            if (addUnique != null && !alreadyTracked)
            {
                list.Add(new WeakReference<T>(addUnique));
            }
        }

        private static string GetLoc(string tag, string fallback)
        {
            EnsureLocCacheLanguageCurrent();
            if (LocCache.TryGetValue(tag, out string? cached))
            {
                return cached;
            }

            string resolved = fallback;
            try
            {
                string val = TextManager.Get(tag).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    resolved = val;
                }
            }
            catch { }

            LocCache[tag] = resolved;
            return resolved;
        }

        private static string GetLocWithVar(string tag, string varName, string varValue, string fallback)
        {
            EnsureLocCacheLanguageCurrent();
            try
            {
                string val = TextManager.GetWithVariable(tag, varName, varValue).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
        }

        private static bool IsPersonalStripArchetype(PanelArchetype archetype) =>
            archetype == PanelArchetype.PersonalDirectional ||
            archetype == PanelArchetype.PersonalHelios ||
            archetype == PanelArchetype.PersonalVanguard;

        private static string GetLocWithVars(string tag, string var1, string val1, string var2, string val2, string fallback)
        {
            EnsureLocCacheLanguageCurrent();
            try
            {
                string val = TextManager.GetWithVariables(tag, (var1, val1), (var2, val2)).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
        }

        private static string GetLocWithThreeVars(
            string tag,
            string var1, string val1,
            string var2, string val2,
            string var3, string val3,
            string fallback)
        {
            EnsureLocCacheLanguageCurrent();
            try
            {
                string val = TextManager.GetWithVariables(tag, (var1, val1), (var2, val2), (var3, val3)).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
        }

        private static bool SetToolTipIfChanged(GUIComponent? comp, ref string cache, string nextTip)
        {
            if (comp == null) { return false; }
            if (string.Equals(cache, nextTip, StringComparison.Ordinal)) { return false; }
            cache = nextTip;
            comp.ToolTip = nextTip;
            return true;
        }

        private static void SetRelativeSizeIfChanged(RectTransform? rt, Vector2 target)
        {
            if (rt == null) { return; }
            Vector2 cur = rt.RelativeSize;
            if (Math.Abs(cur.X - target.X) > 1e-4f || Math.Abs(cur.Y - target.Y) > 1e-4f)
            {
                rt.RelativeSize = target;
            }
        }

        private static void SetDynamicCaptionIfChanged(
            GUITextBlock? block,
            ref string cache,
            string nextText,
            float baseNormalizedScale)
        {
            if (block == null) { return; }
            if (string.Equals(cache, nextText, StringComparison.Ordinal)) { return; }

            cache = nextText;
            // Temporarily pause auto-scale while swapping text so scale starts from the normalized sibling scale,
            // then re-enable auto-scale so any longer caption shrinks cleanly to fit without overflowing.
            block.AutoScaleHorizontal = false;
            block.AutoScaleVertical = false;
            block.Text = nextText;
            block.TextScale = baseNormalizedScale;
            block.AutoScaleHorizontal = true;
            block.AutoScaleVertical = true;
        }

        /// <summary>
        /// Converts Barotrauma display pixels (<c>100 px = 1.0 m</c>, matching <c>Physics.DisplayToSimUnit</c>)
        /// into a clean in-world meter readout formatted to one decimal place (e.g. <c>180 -&gt; "1.8"</c>).
        /// </summary>
        internal static string FormatMetersFromPx(float px)
        {
            if (!float.IsFinite(px) || px < 0f) { px = 0f; }
            return (px * 0.01f).ToString("F1", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Returns true when <paramref name="text"/> consists strictly of printable ASCII characters
        /// (plus degree/middle-dot/multiply/minus glyphs safe in <c>SourceCodePro-Semibold</c>).
        /// Prevents applying <see cref="GUIStyle.MonospacedFont"/> to Cyrillic/CJK/localized prose.
        /// </summary>
        private static bool IsAsciiTelemetry(string? text)
        {
            if (string.IsNullOrEmpty(text)) { return true; }
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch <= 0x7F || ch == '°' || ch == '×' || ch == '–' || ch == '—' || ch == '·')
                {
                    continue;
                }
                return false;
            }
            return true;
        }

        private static void SetNumericTextIfChanged(GUITextBlock? block, ref string cache, string nextText, Color nextColor)
        {
            if (block == null) { return; }
            GUIFont targetFont = IsAsciiTelemetry(nextText)
                ? (GUIStyle.MonospacedFont ?? GUIStyle.Font)
                : GUIStyle.Font;
            if (targetFont != null && !ReferenceEquals(block.Font, targetFont))
            {
                block.Font = targetFont;
            }
            SetTextIfChanged(block, ref cache, nextText, nextColor);
        }

        private static void SetTextIfChanged(GUITextBlock? block, ref string cache, string nextText, Color nextColor)
        {
            if (block == null) { return; }
            if (!string.Equals(cache, nextText, StringComparison.Ordinal))
            {
                cache = nextText;
                block.Text = nextText;
            }
            if (block.TextColor != nextColor)
            {
                block.TextColor = nextColor;
            }
        }
    }
}

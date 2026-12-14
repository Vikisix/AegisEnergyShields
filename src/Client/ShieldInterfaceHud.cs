using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Standard Barotrauma-native machine and equipment HUD layer for Aegis Energy Shields
    /// (<c>subshield_console</c>, <c>sanctuary_dome_projector</c>, and personal wearables).
    /// <list type="bullet">
    ///   <item><description>Submarine shield generators/emitters are managed centrally via the <c>subshield_console</c> (which supports both <c>All Grid</c> fleet control and per-unit target cycling with dynamic Focus Mode / Fixed Lock, Overcharge, Crush Buffer, EMP Resistance, and Breach-Seal telemetry).</description></item>
    ///   <item><description>Uses <c>InnerFrameDark</c> tiles with safe bezel inset, <c>SmallFont</c> uppercase captions normalized together via <see cref="GUITextBlock.AutoScaleAndNormalize(IEnumerable{GUITextBlock}, bool, bool, float?)"/>, <c>AutoScaleHorizontal</c> + <c>AutoScaleVertical</c> value/header text, a centered fixed-aspect <c>ScaleBasis.BothHeight</c> toggle group, and single top-down <see cref="GUIComponent.ForceLayoutRecalculation"/>.</description></item>
    ///   <item><description>Builds interactive submarine hull diagrams lazily via <see cref="MiniMap.CreateMiniMap(Submarine, GUIComponent, MiniMapSettings)"/> with scissored conformal elliptical shield overlays, selected-unit highlighting, and click/drag bearing aiming.</description></item>
    ///   <item><description>Builds a 2-column Barotrauma machine screen for <c>sanctuary_dome_projector</c> (schematic preview + adjustable <c>100–280 px</c> radius lever) and compact non-overlapping native equipment strips for personal wearables with <c>CanBeFocused = false</c> on all decorative elements.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldInterfaceHud
    {
        public static ShieldInterfaceHud? Instance { get; private set; }

        // Standard Barotrauma UI palette (live GUIStyle lookups + subtle Heavy Core / Vanguard violet accent)
        private static Color UiTextNormal => GUIStyle.TextColorNormal.Value;
        private static Color UiTextBright => GUIStyle.TextColorBright.Value;
        private static Color UiGreen => GUIStyle.Green.Value;
        private static Color UiBlue => GUIStyle.Blue.Value;
        private static Color UiOrange => GUIStyle.Orange.Value;
        private static Color UiRed => GUIStyle.Red.Value;

        private static readonly Color UiViolet = new Color(205, 155, 245, 255);
        private static readonly Color UiMutedWarm = new Color(170, 165, 142, 255);
        private static readonly Color UiPanelTint = new Color(225, 232, 238, 255);

        private const double SliderPostDragGuardSec = 0.60;
        private const double SwitchPostClickGuardSec = 0.35;
        private const double HitTickFadeDurationSec = 3.0;
        private const int MaxDiagramArcSegments = 48;

        private static readonly VertexPositionColorTexture[] DiagramArcVerts =
            new VertexPositionColorTexture[MaxDiagramArcSegments * 4];

        private enum PanelArchetype : byte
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
            public CustomInterface Host = null!;
            public Item Item = null!;
            public PanelArchetype Archetype;
            public GUIFrame RootFrame = null!;

            // Submarine MiniMap viewport (lazy-built in UpdateHUDComponentSpecific)
            public GUIFrame? ViewportFrame;
            public GUIFrame? MiniMapHost;
            public GUIFrame? MiniMapFrame;
            public GUICustomComponent? DiagramOverlay;
            public Submarine? CachedSub;
            public int CachedDockCount = -1;
            public Point CachedMiniMapHostSize;
            public bool MiniMapBuildAttempted;
            public Vector2 DiagramCenterUi;
            public Vector2 SelectedPinUi;
            public bool HasSelectedPinUi;
            public Vector2 AimOriginUi;
            public bool IsAimAtStop;
            public bool HiddenForBagStow;

            // Console per-unit target selector (0 = All Grid)
            public ushort SelectedTargetItemId;
            public GUIButton? TargetPrevButton;
            public GUIButton? TargetNextButton;
            public GUIFrame? TargetLabelFrame;
            public GUITextBlock? TargetLabelText;
            public GUIFrame? PowerLoadTileFrame;
            public bool LeftSwitchIsFixedMode;
            public bool SelectedUnitIsFixedBarrier;
            public float FixedBarrierBearingDeg;
            public float TileCaptionBaseScale = 1.0f;

            // Dynamic console tile captions (relabelled cleanly when cycling All Grid / Core / Directional / Breach-Seal)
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
            public double FixedLockUntil;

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
            public string CacheTargetLabel = string.Empty;
            public string CacheRightTelemetryCaption = string.Empty;
            public string CacheLeftSwitchCaption = string.Empty;
            public string CacheModeCaption = string.Empty;
            public string CacheStatus = string.Empty;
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

            public int CacheHpInt = int.MinValue;
            public int CacheMaxHpInt = int.MinValue;
            public int CachePctInt = int.MinValue;
            public int CacheGridInt = int.MinValue;
            public int CacheCapInt = int.MinValue;
            public int CacheAimDeg = int.MinValue;
            public int CacheSliderInt = int.MinValue;
            public int CachePhasePct = int.MinValue;
            public int CacheCellPct = int.MinValue;
            public int CacheFleetCores = int.MinValue;
            public int CacheFleetArcs = int.MinValue;
            public int CacheFleetSeals = int.MinValue;
            public int CacheUpgradeLevelKey = int.MinValue;
            public int CacheUpgradeTipMaxHpInt = int.MinValue;
        }

        private static readonly List<ShieldRuntimeState> ConsoleTargetScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<ShieldRuntimeState> ValidTargetScratch = new List<ShieldRuntimeState>(8);
        private static readonly Dictionary<string, string> LocCache = new Dictionary<string, string>(64, StringComparer.Ordinal);

        private readonly ConditionalWeakTable<CustomInterface, DiegeticPanel> _panels =
            new ConditionalWeakTable<CustomInterface, DiegeticPanel>();

        private readonly List<WeakReference<GUIFrame>> _trackedRoots = new List<WeakReference<GUIFrame>>(32);
        private readonly List<WeakReference<CustomInterface>> _trackedHosts = new List<WeakReference<CustomInterface>>(32);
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
            LocCache.Clear();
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
            ConsoleTargetScratch.Clear();
            ValidTargetScratch.Clear();
            LocCache.Clear();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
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

                panel.IsDraggingAim = false;
                panel.SelectedPinUi = Vector2.Zero;
                panel.HasSelectedPinUi = false;
                panel.AimOriginUi = Vector2.Zero;
                panel.IsAimAtStop = false;
                panel.LeftSwitchIsFixedMode = false;
                panel.SelectedUnitIsFixedBarrier = false;
                panel.FixedBarrierBearingDeg = 0f;
                panel.CacheUpgradeLevelKey = int.MinValue;
                panel.CacheUpgradeTipMaxHpInt = int.MinValue;
                panel.CacheTargetTooltip = string.Empty;
                panel.CacheIntegrityTooltip = string.Empty;
                panel.CachePowerLoadTooltip = string.Empty;
                panel.CacheRechargeTooltip = string.Empty;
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
            PruneDeadTrackedRefs();
        }

        // ---- Harmony Patch Registration ----

        private static void RegisterPatches(Harmony harmony)
        {
            var createGui = AccessTools.Method(typeof(CustomInterface), "CreateGUI", Type.EmptyTypes);
            if (createGui != null)
            {
                harmony.Patch(
                    createGui,
                    postfix: new HarmonyMethod(typeof(ShieldInterfaceHud), nameof(CreateGuiPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ShieldInterfaceHud: Failed to locate CustomInterface.CreateGUI()!");
            }

            var updateHud = AccessTools.Method(
                typeof(CustomInterface),
                nameof(CustomInterface.UpdateHUDComponentSpecific),
                new[] { typeof(Character), typeof(float), typeof(Camera) });
            if (updateHud != null)
            {
                harmony.Patch(
                    updateHud,
                    postfix: new HarmonyMethod(typeof(ShieldInterfaceHud), nameof(UpdateHudPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ShieldInterfaceHud: Failed to locate CustomInterface.UpdateHUDComponentSpecific!");
            }
        }

        // ---- Harmony Postfix: CustomInterface.CreateGUI ----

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
                AegisShieldsMod.LogError($"ShieldInterfaceHud.CreateGUI error on {item.Prefab?.Identifier}: {ex.Message}");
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
                    return id.Equals(ShieldDefinitions.IdVanguardHarness, StringComparison.OrdinalIgnoreCase)
                        ? PanelArchetype.PersonalVanguard
                        : PanelArchetype.PersonalHelios;
                case ShieldCategory.DeployableDome:
                    return PanelArchetype.DeployableDome;
                default:
                    return PanelArchetype.None;
            }
        }

        private static bool IsSubmarinePanel(PanelArchetype archetype)
        {
            return archetype == PanelArchetype.SubConsole;
        }

        // ---- Panel Construction ----

        private void BuildDiegeticPanel(CustomInterface ci, Item item, PanelArchetype archetype)
        {
            if (_panels.TryGetValue(ci, out var oldPanel))
            {
                ClearPanelDelegatesAndChildren(oldPanel);
                _panels.Remove(ci);
            }

            // Hide legacy CustomInterface checkbox stack cleanly while keeping XML StatusEffects alive
            ci.uiElementContainer.Visible = false;
            ci.uiElementContainer.IgnoreLayoutGroups = true;

            bool isSub = IsSubmarinePanel(archetype);
            bool isMachinePanel = isSub || archetype == PanelArchetype.DeployableDome;
            ComputeInnerFrameRect(ci, isMachinePanel, out Point innerSize, out Point innerOffset);

            var rootRt = new RectTransform(innerSize, ci.GuiFrame.RectTransform, Anchor.Center)
            {
                AbsoluteOffset = innerOffset
            };

            var rootFrame = new GUIFrame(rootRt, style: null)
            {
                CanBeFocused = false
            };

            var panel = new DiegeticPanel
            {
                Host = ci,
                Item = item,
                Archetype = archetype,
                RootFrame = rootFrame
            };

            if (isSub)
            {
                BuildSubmarineMachinePanel(panel);
            }
            else if (archetype == PanelArchetype.DeployableDome)
            {
                BuildSanctuaryDomeMachinePanel(panel);
            }
            else
            {
                BuildPersonalStripPanel(panel);
            }

            _panels.Add(ci, panel);
            PruneAndTrackRoot(rootFrame);
            PruneAndTrackHost(ci);

            // Populate initial telemetry immediately (MiniMap itself remains lazy until first UpdateHUD)
            RefreshPanelState(panel, allowMiniMapBuild: false);
        }

        private static void ComputeInnerFrameRect(CustomInterface ci, bool isMachinePanel, out Point innerSize, out Point innerOffset)
        {
            Point frameSize = ci.GuiFrame.Rect.Size;
            Point margin = GUIStyle.ItemFrameMargin;
            Point offset = GUIStyle.ItemFrameOffset;

            if (isMachinePanel)
            {
                int w = frameSize.X - margin.X;
                int h = frameSize.Y - margin.Y;
                if (w < 180 || h < 140)
                {
                    Point fallback = ci.uiElementContainer.Rect.Size;
                    w = Math.Max(180, fallback.X > 60 ? fallback.X : frameSize.X - 24);
                    h = Math.Max(140, fallback.Y > 60 ? fallback.Y : frameSize.Y - 40);
                    offset = ci.uiElementContainer.RectTransform.AbsoluteOffset;
                }
                innerSize = new Point(w, h);
                innerOffset = offset;
                return;
            }

            // Compact personal HUD strips: preserve tight 78..130 px height cleanly without clipping
            int pw = Math.Max(150, frameSize.X - Math.Min(margin.X, 18));
            int ph = Math.Max(48, frameSize.Y - Math.Min(margin.Y, 20));
            innerSize = new Point(pw, ph);
            innerOffset = new Point(
                Math.Clamp(offset.X, -8, 8),
                Math.Clamp(offset.Y, -6, 10));
        }

        // ---- Submarine Console Two-Column Standard Barotrauma Machine Panel ----

        private void BuildSubmarineMachinePanel(DiegeticPanel panel)
        {
            var splitLayout = new GUILayoutGroup(
                new RectTransform(Vector2.One, panel.RootFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = Math.Max(6, GUI.IntScale(8f)),
                CanBeFocused = false
            };

            const float leftFrac = 0.51f;
            const float rightFrac = 1.0f - leftFrac;

            // LEFT COLUMN: Recessed submarine MiniMap viewport + scissored conformal shield overlay
            var viewport = new GUIFrame(
                new RectTransform(new Vector2(leftFrac, 1.0f), splitLayout.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };
            panel.ViewportFrame = viewport;

            // Offset slightly upward so the hull wireframe sits centered above the bottom bearing/hint captions
            var miniMapHost = new GUIFrame(
                new RectTransform(new Vector2(0.76f, 0.66f), viewport.RectTransform, Anchor.Center)
                {
                    RelativeOffset = new Vector2(0f, -0.04f)
                },
                style: null)
            {
                CanBeFocused = false
            };
            panel.MiniMapHost = miniMapHost;

            var overlay = new GUICustomComponent(
                new RectTransform(Vector2.One, viewport.RectTransform, Anchor.Center),
                onDraw: (sb, comp) => DrawSubmarineDiagramOverlay(panel, sb, comp),
                onUpdate: (dt, comp) => UpdateDiagramInteraction(panel, comp))
            {
                CanBeFocused = true
            };
            panel.DiagramOverlay = overlay;

            // RIGHT COLUMN: Standard Barotrauma machine control deck
            var deckFrame = new GUIFrame(
                new RectTransform(new Vector2(rightFrac, 1.0f), splitLayout.RectTransform),
                style: "InnerFrame",
                color: UiPanelTint)
            {
                CanBeFocused = false
            };

            var deckLayout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.95f), deckFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = Math.Max(4, GUI.IntScale(5f)),
                CanBeFocused = false
            };

            var tileCaptions = new List<GUITextBlock>(8);
            var autoScaleBlocks = new List<GUITextBlock>(16);

            // Row 0: Item Title Header + 2px HorizontalLine (0.052 + 0.004)
            BuildDeviceTitleHeader(deckLayout, panel.Item.Name, 0.052f, autoScaleBlocks);

            // Row 1: Compact Per-Unit / All Grid Target Selector (0.068)
            BuildTargetSelectorRow(panel, deckLayout, 0.068f, autoScaleBlocks);

            // Row 2: Power Button + Indicator Light + Power Label | Status Tile (0.124)
            BuildPowerAndStatusRow(panel, deckLayout, 0.124f, tileCaptions, autoScaleBlocks);

            // Row 3: 2-Column Telemetry Strip (0.108)
            string rightTelemetryTitle = GetLoc("shield.ui.fleet", "Connected Shields");
            BuildTelemetryPairRow(
                panel,
                deckLayout,
                0.108f,
                GetLoc("shield.ui.powerload", "Power Load"),
                rightTelemetryTitle,
                tileCaptions,
                autoScaleBlocks,
                out _,
                out panel.RightTelemetryCaptionText,
                hoverableLeftTile: true);
            panel.CacheRightTelemetryCaption = rightTelemetryTitle;

            // Row 4: Unobstructed Integrity progress block (0.106)
            BuildStandardProgressBlock(
                deckLayout,
                0.106f,
                GetLoc("shield.ui.integrity", "Integrity"),
                autoScaleBlocks,
                out panel.IntegrityBar,
                out panel.IntegrityValueText,
                hoverableBar: true);

            // Row 5: Unobstructed Capacitor progress block (0.102)
            BuildStandardProgressBlock(
                deckLayout,
                0.102f,
                GetLoc("shield.ui.capacitor", "Capacitor"),
                autoScaleBlocks,
                out panel.SecondaryBar,
                out panel.SecondaryValueText);

            // Row 6: Focus Mode (30°) / Fixed Lock + Overcharge switch pair (0.122)
            string initialLeftSwitchLabel = GetLoc("shield.ui.focusmode", "Focus Mode (30°)");
            BuildSwitchPairRow(
                deckLayout,
                0.122f,
                initialLeftSwitchLabel,
                "IndicatorLightYellow",
                out panel.FocusSwitch,
                out panel.FocusLed,
                out panel.LeftSwitchCaptionText,
                () => HandleLeftConsoleSwitchClick(panel),
                GetLoc("shield.ui.overcharge", "Overcharge"),
                "IndicatorLightRed",
                out panel.OverchargeSwitch,
                out panel.OverchargeLed,
                out _,
                () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil),
                tileCaptions);
            panel.CacheLeftSwitchCaption = initialLeftSwitchLabel;

            // Row 7: Bearing & Mode / Special Telemetry pair (0.108)
            BuildConsoleBearingAndModeRow(panel, deckLayout, 0.108f, tileCaptions, autoScaleBlocks);

            // Row 8: Recharge Rate slider (0.106) — Row sum = 0.900, leaving ~10% for 9 spacing gaps
            BuildRechargeSliderRow(panel, deckLayout, 0.106f, autoScaleBlocks);

            // Single top-down layout pass so every child Rect is final BEFORE normalizing font scales
            splitLayout.ForceLayoutRecalculation();
            ClampSliderThumbSize(panel.RechargeSlider);
            FinalizeAutoScaledTextBlocks(autoScaleBlocks, tileCaptions, out panel.TileCaptionBaseScale);
        }

        // ---- Standard Barotrauma Sanctuary Dome Projector Machine Panel (540x340..1200x760) ----

        private void BuildSanctuaryDomeMachinePanel(DiegeticPanel panel)
        {
            var splitLayout = new GUILayoutGroup(
                new RectTransform(Vector2.One, panel.RootFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = Math.Max(6, GUI.IntScale(8f)),
                CanBeFocused = false
            };

            // LEFT COLUMN (46%): Dark recessed Dome Radius schematic preview
            var viewport = new GUIFrame(
                new RectTransform(new Vector2(0.46f, 1.0f), splitLayout.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };
            panel.ViewportFrame = viewport;

            panel.DiagramOverlay = new GUICustomComponent(
                new RectTransform(Vector2.One, viewport.RectTransform, Anchor.Center),
                onDraw: (sb, comp) => DrawSanctuaryDomeSchematic(panel, sb, comp))
            {
                CanBeFocused = false
            };

            // RIGHT COLUMN (54%): Standard Barotrauma control deck
            var deckFrame = new GUIFrame(
                new RectTransform(new Vector2(0.54f, 1.0f), splitLayout.RectTransform),
                style: "InnerFrame",
                color: UiPanelTint)
            {
                CanBeFocused = false
            };

            var deckLayout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.95f), deckFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = Math.Max(4, GUI.IntScale(5f)),
                CanBeFocused = false
            };

            var tileCaptions = new List<GUITextBlock>(4);
            var autoScaleBlocks = new List<GUITextBlock>(12);

            // Row 0: Title + HorizontalLine (0.070 + 0.005)
            BuildDeviceTitleHeader(deckLayout, panel.Item.Name, 0.070f, autoScaleBlocks);

            // Row 1: Power + Status row (0.185)
            BuildPowerAndStatusRow(panel, deckLayout, 0.185f, tileCaptions, autoScaleBlocks);

            // Row 2: Power Source + Power Draw telemetry pair (0.150)
            BuildTelemetryPairRow(
                panel,
                deckLayout,
                0.150f,
                GetLoc("shield.ui.powersource", "Power Source"),
                GetLoc("shield.ui.domepower", "Power Draw"),
                tileCaptions,
                autoScaleBlocks,
                out _,
                out _);

            // Row 3: Unobstructed Integrity progress block (0.155)
            BuildStandardProgressBlock(
                deckLayout,
                0.155f,
                GetLoc("shield.ui.integrity", "Integrity"),
                autoScaleBlocks,
                out panel.IntegrityBar,
                out panel.IntegrityValueText);

            // Row 4: Dome Radius lever (0.195)
            BuildDomeRadiusSliderRow(panel, deckLayout, 0.195f, autoScaleBlocks);

            // Row 5: Clean coverage summary readout (0.135) — Row sum = 0.895, leaving ~10.5% for 6 gaps
            BuildInfoStatusRow(
                panel,
                deckLayout,
                0.135f,
                GetLocWithVars("shield.ui.domecoverage", "[radius]", "180", "[scale]", "1.00", "Coverage: 180 px (1.00× power)"),
                UiGreen,
                autoScaleBlocks);

            splitLayout.ForceLayoutRecalculation();
            ClampSliderThumbSize(panel.DomeRadiusSlider);
            FinalizeAutoScaledTextBlocks(autoScaleBlocks, tileCaptions, out panel.TileCaptionBaseScale);
        }

        // ---- Shared Barotrauma Standard Widget Builders ----

        private static void BuildDeviceTitleHeader(
            GUILayoutGroup parent,
            string titleText,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            var titleBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform, minSize: new Point(0, 18)),
                titleText ?? string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(titleBlock);

            _ = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.004f), parent.RectTransform, minSize: new Point(0, 2), maxSize: new Point(4000, 2)),
                style: "HorizontalLine")
            {
                CanBeFocused = false
            };
        }

        private void BuildTargetSelectorRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            string targetTip = GetLoc(
                "shield.ui.target.tooltip",
                "Switch between controlling the entire shield grid or an individual shield unit");

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform, minSize: new Point(0, 22)),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            var prevBtn = new GUIButton(
                new RectTransform(new Vector2(1.05f, 0.96f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "<",
                Alignment.Center,
                style: "GUIButtonSmallFreeScale")
            {
                ClickSound = GUISoundType.Select,
                ToolTip = targetTip
            };
            if (prevBtn.TextBlock != null)
            {
                prevBtn.TextBlock.Font = GUIStyle.Font;
                prevBtn.TextBlock.Padding = Vector4.Zero;
                prevBtn.TextBlock.AutoScaleHorizontal = true;
                prevBtn.TextBlock.AutoScaleVertical = true;
                autoScaleBlocks.Add(prevBtn.TextBlock);
            }
            prevBtn.OnClicked = (_, _) =>
            {
                CycleConsoleTarget(panel, -1);
                return true;
            };

            var labelBox = new GUIFrame(
                new RectTransform(new Vector2(0.76f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = true,
                ToolTip = targetTip
            };

            string initialTarget = GetLoc("shield.ui.target.allgrid", "All Grid");
            var labelText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.80f), labelBox.RectTransform, Anchor.Center),
                initialTarget,
                textColor: UiTextBright,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false,
                ToolTip = targetTip
            };
            autoScaleBlocks.Add(labelText);

            var nextBtn = new GUIButton(
                new RectTransform(new Vector2(1.05f, 0.96f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                ">",
                Alignment.Center,
                style: "GUIButtonSmallFreeScale")
            {
                ClickSound = GUISoundType.Select,
                ToolTip = targetTip
            };
            if (nextBtn.TextBlock != null)
            {
                nextBtn.TextBlock.Font = GUIStyle.Font;
                nextBtn.TextBlock.Padding = Vector4.Zero;
                nextBtn.TextBlock.AutoScaleHorizontal = true;
                nextBtn.TextBlock.AutoScaleVertical = true;
                autoScaleBlocks.Add(nextBtn.TextBlock);
            }
            nextBtn.OnClicked = (_, _) =>
            {
                CycleConsoleTarget(panel, +1);
                return true;
            };

            panel.TargetPrevButton = prevBtn;
            panel.TargetNextButton = nextBtn;
            panel.TargetLabelFrame = labelBox;
            panel.TargetLabelText = labelText;
            panel.CacheTargetLabel = initialTarget;
        }

        private void BuildPowerAndStatusRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> tileCaptions,
            List<GUITextBlock> autoScaleBlocks)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            // Left: InnerFrameDark tile (avoids PowerButtonFrame's 116px bottom 9-slice bleed)
            var pwrFrame = new GUIFrame(
                new RectTransform(new Vector2(0.48f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var pwrInner = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.78f), pwrFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = Math.Max(4, GUI.IntScale(6f)),
                CanBeFocused = false
            };

            string powerLabel = GetLoc("PowerLabel", "Power");
            var pwrBtn = new GUIButton(
                new RectTransform(new Vector2(0.90f, 0.90f), pwrInner.RectTransform, scaleBasis: ScaleBasis.Smallest),
                string.Empty,
                style: "PowerButton")
            {
                ClickSound = GUISoundType.UISwitch,
                ToolTip = powerLabel
            };
            pwrBtn.OnClicked = (_, _) =>
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetEnabled, ref panel.PowerLockUntil);
                return true;
            };

            var pwrLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.46f, 0.46f), pwrInner.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightPower");

            var pwrText = new GUITextBlock(
                new RectTransform(new Vector2(0.55f, 0.80f), pwrInner.RectTransform),
                powerLabel,
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(pwrText);

            panel.PowerButton = pwrBtn;
            panel.PowerLed = pwrLed;

            // Right: Clean InnerFrameDark Status Tile (matching all other stat tiles)
            var statusFrame = new GUIFrame(
                new RectTransform(new Vector2(0.52f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var statusCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.78f), statusFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var statusCaption = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.42f), statusCol.RectTransform),
                GetLoc("shield.ui.status", "Status"),
                textColor: UiMutedWarm,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                ForceUpperCase = ForceUpperCase.Yes,
                Padding = new Vector4(4f, 0f, 4f, 0f),
                CanBeFocused = false
            };
            tileCaptions.Add(statusCaption);

            panel.StatusValueText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.58f), statusCol.RectTransform),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.StatusValueText);
        }

        private static void BuildTelemetryPairRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            string leftTitle,
            string rightTitle,
            List<GUITextBlock> tileCaptions,
            List<GUITextBlock> autoScaleBlocks,
            out GUITextBlock leftCaption,
            out GUITextBlock rightCaption,
            bool hoverableLeftTile = false)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            leftCaption = BuildTelemetryTile(row, 0.50f, leftTitle, tileCaptions, autoScaleBlocks, out panel.GridValueText, out GUIFrame leftBox, hoverable: hoverableLeftTile);
            if (hoverableLeftTile)
            {
                panel.PowerLoadTileFrame = leftBox;
            }
            rightCaption = BuildTelemetryTile(row, 0.50f, rightTitle, tileCaptions, autoScaleBlocks, out panel.CapValueText, out _, hoverable: false);
        }

        private static GUITextBlock BuildTelemetryTile(
            GUILayoutGroup parent,
            float widthFrac,
            string title,
            List<GUITextBlock> tileCaptions,
            List<GUITextBlock> autoScaleBlocks,
            out GUITextBlock valueBlock,
            out GUIFrame box,
            bool hoverable = false)
        {
            box = new GUIFrame(
                new RectTransform(new Vector2(widthFrac, 1.0f), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = hoverable
            };

            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.78f), box.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.42f), col.RectTransform),
                title,
                textColor: UiMutedWarm,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                ForceUpperCase = ForceUpperCase.Yes,
                Padding = new Vector4(4f, 0f, 4f, 0f),
                CanBeFocused = false
            };
            tileCaptions.Add(lbl);

            valueBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                string.Empty,
                textColor: UiTextBright,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(valueBlock);

            return lbl;
        }

        private static void BuildStandardProgressBlock(
            GUILayoutGroup parent,
            float heightFrac,
            string title,
            List<GUITextBlock> autoScaleBlocks,
            out GUIProgressBar bar,
            out GUITextBlock valueText,
            bool hoverableBar = false)
        {
            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            // Vanilla PowerContainer header row ABOVE the bar (unobstructed bar below)
            var headerRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.44f), col.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(0.42f, 1.0f), headerRow.RectTransform),
                title,
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(lbl);

            valueText = new GUITextBlock(
                new RectTransform(new Vector2(0.58f, 1.0f), headerRow.RectTransform),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(valueText);

            bar = new GUIProgressBar(
                new RectTransform(new Vector2(1.0f, 0.56f), col.RectTransform),
                barSize: 1.0f,
                color: UiBlue,
                style: "DeviceProgressBar",
                showFrame: true)
            {
                CanBeFocused = hoverableBar
            };
        }

        private static void BuildSwitchPairRow(
            GUILayoutGroup parent,
            float heightFrac,
            string leftLabel,
            string leftLedStyle,
            out GUIButton leftSwitch,
            out GUITickBox leftLed,
            out GUITextBlock leftCaption,
            Action onLeftClick,
            string rightLabel,
            string rightLedStyle,
            out GUIButton rightSwitch,
            out GUITickBox rightLed,
            out GUITextBlock rightCaption,
            Action onRightClick,
            List<GUITextBlock> tileCaptions,
            string? leftToolTip = null,
            string? rightToolTip = null)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            leftCaption = BuildSingleSwitchTile(row, 0.50f, leftLabel, leftLedStyle, tileCaptions, out leftSwitch, out leftLed, onLeftClick, leftToolTip);
            rightCaption = BuildSingleSwitchTile(row, 0.50f, rightLabel, rightLedStyle, tileCaptions, out rightSwitch, out rightLed, onRightClick, rightToolTip);
        }

        private static GUITextBlock BuildSingleSwitchTile(
            GUILayoutGroup parent,
            float widthFrac,
            string label,
            string ledStyle,
            List<GUITextBlock> tileCaptions,
            out GUIButton switchBtn,
            out GUITickBox led,
            Action onClick,
            string? toolTip = null)
        {
            var tile = new GUIFrame(
                new RectTransform(new Vector2(widthFrac, 1.0f), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.80f), tile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.40f), col.RectTransform),
                label,
                textColor: UiMutedWarm,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                ForceUpperCase = ForceUpperCase.Yes,
                Padding = new Vector4(4f, 0f, 4f, 0f),
                CanBeFocused = false
            };
            tileCaptions.Add(lbl);

            // Centered fixed-aspect LED + SwitchHorizontal pair (no GUILayoutGroup stretch distortion)
            var ctrlHost = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.60f), col.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };

            var ctrlGroup = new GUIFrame(
                new RectTransform(new Vector2(2.62f, 0.92f), ctrlHost.RectTransform, Anchor.Center, scaleBasis: ScaleBasis.BothHeight),
                style: null)
            {
                CanBeFocused = false
            };

            led = CreateIndicatorLed(
                new RectTransform(new Vector2(0.76f, 0.76f), ctrlGroup.RectTransform, Anchor.CenterLeft, scaleBasis: ScaleBasis.BothHeight),
                ledStyle);

            switchBtn = new GUIButton(
                new RectTransform(new Vector2(1.76f, 0.98f), ctrlGroup.RectTransform, Anchor.CenterRight, scaleBasis: ScaleBasis.BothHeight),
                string.Empty,
                style: "SwitchHorizontal")
            {
                ClickSound = GUISoundType.UISwitch,
                ToolTip = string.IsNullOrEmpty(toolTip) ? label : toolTip
            };
            switchBtn.OnClicked = (_, _) =>
            {
                onClick();
                return true;
            };

            return lbl;
        }

        private static void BuildConsoleBearingAndModeRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> tileCaptions,
            List<GUITextBlock> autoScaleBlocks)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            var aimTile = new GUIFrame(
                new RectTransform(new Vector2(0.50f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var aimCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.78f), aimTile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var bearingTitle = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.42f), aimCol.RectTransform),
                GetLoc("shield.ui.bearing", "Bearing"),
                textColor: UiMutedWarm,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                ForceUpperCase = ForceUpperCase.Yes,
                Padding = new Vector4(4f, 0f, 4f, 0f),
                CanBeFocused = false
            };
            tileCaptions.Add(bearingTitle);

            panel.AimValueText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.58f), aimCol.RectTransform),
                "000°",
                textColor: UiBlue,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.AimValueText);

            var modeTile = new GUIFrame(
                new RectTransform(new Vector2(0.50f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var modeCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.78f), modeTile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            string initialModeTitle = GetLoc("shield.ui.mode", "Mode");
            var modeTitle = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.42f), modeCol.RectTransform),
                initialModeTitle,
                textColor: UiMutedWarm,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                ForceUpperCase = ForceUpperCase.Yes,
                Padding = new Vector4(4f, 0f, 4f, 0f),
                CanBeFocused = false
            };
            tileCaptions.Add(modeTitle);
            panel.ModeCaptionText = modeTitle;
            panel.CacheModeCaption = initialModeTitle;

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.58f), modeCol.RectTransform),
                GetLoc("shield.ui.mode.360", "360° Shield"),
                textColor: UiMutedWarm,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.ExtraBadgeText);
        }

        private static void BuildInfoStatusRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            string initialText,
            Color initialColor,
            List<GUITextBlock> autoScaleBlocks)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.78f), frame.RectTransform, Anchor.Center),
                initialText,
                textColor: initialColor,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.ExtraBadgeText);
        }

        private static void FinalizeAutoScaledTextBlocks(
            List<GUITextBlock> autoScaleBlocks,
            List<GUITextBlock>? tileCaptions,
            out float captionBaseScale)
        {
            // Reset TextScale to 1f after top-down ForceLayoutRecalculation so blocks never stay stuck at a tiny pre-layout scale
            for (int i = 0; i < autoScaleBlocks.Count; i++)
            {
                var tb = autoScaleBlocks[i];
                if (tb == null) { continue; }
                tb.TextScale = 1f;
                tb.SetTextPos();
            }

            captionBaseScale = 1.0f;
            if (tileCaptions != null && tileCaptions.Count > 0)
            {
                for (int i = 0; i < tileCaptions.Count; i++)
                {
                    tileCaptions[i].AutoScaleHorizontal = false;
                    tileCaptions[i].AutoScaleVertical = false;
                    tileCaptions[i].TextScale = 1f;
                }
                GUITextBlock.AutoScaleAndNormalize(tileCaptions, scaleHorizontal: true, scaleVertical: true);
                captionBaseScale = Math.Clamp(tileCaptions[0].TextScale, 0.25f, 1.0f);
            }
        }

        private static void ClampSliderThumbSize(GUIScrollBar? slider)
        {
            if (slider?.Bar?.RectTransform == null) { return; }
            int h = slider.Rect.Height;
            if (h > 4)
            {
                // DeviceSliderSeeThrough thumb sprite is 44x41 (~1.07 aspect); keep proportional without overstretching
                int maxW = Math.Max(16, (int)MathF.Round(h * 1.15f));
                slider.Bar.RectTransform.MaxSize = new Point(maxW, int.MaxValue);
            }
        }

        private static void BuildRechargeSliderRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            var headerRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.42f), col.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(0.68f, 1.0f), headerRow.RectTransform),
                GetLoc("rechargerate", "Recharge rate"),
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(lbl);

            panel.RechargePctText = new GUITextBlock(
                new RectTransform(new Vector2(0.32f, 1.0f), headerRow.RectTransform),
                "100%",
                textColor: UiBlue,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.RechargePctText);

            var sliderHost = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };

            var trackFill = new GUIFrame(
                new RectTransform(new Vector2(0.90f, 0.36f), sliderHost.RectTransform, Anchor.CenterLeft)
                {
                    RelativeOffset = new Vector2(0.05f, 0f)
                },
                style: null,
                color: UiBlue * 0.55f)
            {
                CanBeFocused = false
            };
            panel.RechargeSliderTrackFill = trackFill;

            var slider = new GUIScrollBar(
                new RectTransform(Vector2.One, sliderHost.RectTransform, Anchor.Center),
                barSize: 0.14f,
                style: "DeviceSliderSeeThrough",
                isHorizontal: true)
            {
                Range = new Vector2(0.10f, 1.00f),
                StepValue = 0.05f,
                BarScrollValue = 1.0f
            };

            slider.OnMoved = (sb, scroll) =>
            {
                if (panel.SuppressCallbacks) { return false; }
                float rate = Math.Clamp(sb.BarScrollValue, 0.10f, 1.00f);
                panel.SliderLockUntil = Timing.TotalTime + SliderPostDragGuardSec;
                UpdateSliderTrackVisual(panel, rate);
                if (!float.IsNaN(panel.LastSentSliderVal) && Math.Abs(panel.LastSentSliderVal - rate) < 0.005f)
                {
                    return true;
                }
                panel.LastSentSliderVal = rate;
                ShieldClientNet.SendOrApplyControl(
                    panel.Item,
                    ShieldControlOp.SetRechargeRate,
                    rate,
                    isContinuousDrag: true,
                    isDragEnd: false,
                    targetItemId: panel.SelectedTargetItemId);
                return true;
            };

            slider.OnReleased = (sb, scroll) =>
            {
                if (panel.SuppressCallbacks) { return false; }
                float rate = Math.Clamp(sb.BarScrollValue, 0.10f, 1.00f);
                panel.SliderLockUntil = Timing.TotalTime + SliderPostDragGuardSec;
                panel.LastSentSliderVal = rate;
                UpdateSliderTrackVisual(panel, rate);
                ShieldClientNet.SendOrApplyControl(
                    panel.Item,
                    ShieldControlOp.SetRechargeRate,
                    rate,
                    isContinuousDrag: true,
                    isDragEnd: true,
                    targetItemId: panel.SelectedTargetItemId);
                return true;
            };

            panel.RechargeSlider = slider;
        }

        private static void BuildDomeRadiusSliderRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            ShieldDefinitions.TryGet(panel.Item, out var def);
            float minR = def != null && def.MinRadiusPx > 1f ? def.MinRadiusPx : 100f;
            float maxR = def != null && def.MaxRadiusPx > minR ? def.MaxRadiusPx : 280f;
            float defR = def != null && def.RadiusPx > 1f ? Math.Clamp(def.RadiusPx, minR, maxR) : 180f;
            panel.LocalDomeRadiusPx = defR;

            string radiusTip = GetLoc("shield.tooltip.domeradius", "Adjusts dome radius (100-280 px). Larger domes draw more battery or grid power.");

            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            var headerRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.42f), col.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(0.52f, 1.0f), headerRow.RectTransform),
                GetLoc("shield.ui.domeradius", "Dome Radius"),
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(lbl);

            panel.DomeRadiusText = new GUITextBlock(
                new RectTransform(new Vector2(0.48f, 1.0f), headerRow.RectTransform),
                $"{(int)Math.Round(defR)} px (1.00×)",
                textColor: UiGreen,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.DomeRadiusText);

            var sliderHost = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };

            var trackFill = new GUIFrame(
                new RectTransform(new Vector2(0.90f, 0.36f), sliderHost.RectTransform, Anchor.CenterLeft)
                {
                    RelativeOffset = new Vector2(0.05f, 0f)
                },
                style: null,
                color: UiGreen * 0.55f)
            {
                CanBeFocused = false
            };
            panel.DomeRadiusTrackFill = trackFill;

            float normStep = 10f / Math.Max(10f, maxR - minR);
            var slider = new GUIScrollBar(
                new RectTransform(Vector2.One, sliderHost.RectTransform, Anchor.Center),
                barSize: 0.14f,
                style: "DeviceSliderSeeThrough",
                isHorizontal: true)
            {
                Range = new Vector2(minR, maxR),
                Step = normStep,
                BarScrollValue = defR,
                ToolTip = radiusTip
            };

            slider.OnMoved = (sb, scroll) =>
            {
                if (panel.SuppressCallbacks) { return false; }
                float snapped = Math.Clamp(MathF.Round(sb.BarScrollValue / 10f) * 10f, minR, maxR);
                panel.LocalDomeRadiusPx = snapped;
                panel.SliderLockUntil = Timing.TotalTime + SliderPostDragGuardSec;
                UpdateDomeRadiusTrackVisual(panel, snapped, minR, maxR);
                if (!float.IsNaN(panel.LastSentSliderVal) && Math.Abs(panel.LastSentSliderVal - snapped) < 0.5f)
                {
                    return true;
                }
                panel.LastSentSliderVal = snapped;
                ShieldClientNet.SendOrApplyControl(
                    panel.Item,
                    ShieldControlOp.SetDomeRadius,
                    snapped,
                    isContinuousDrag: true,
                    isDragEnd: false);
                return true;
            };

            slider.OnReleased = (sb, scroll) =>
            {
                if (panel.SuppressCallbacks) { return false; }
                float snapped = Math.Clamp(MathF.Round(sb.BarScrollValue / 10f) * 10f, minR, maxR);
                panel.LocalDomeRadiusPx = snapped;
                panel.SliderLockUntil = Timing.TotalTime + SliderPostDragGuardSec;
                panel.LastSentSliderVal = snapped;
                UpdateDomeRadiusTrackVisual(panel, snapped, minR, maxR);
                ShieldClientNet.SendOrApplyControl(
                    panel.Item,
                    ShieldControlOp.SetDomeRadius,
                    snapped,
                    isContinuousDrag: true,
                    isDragEnd: true);
                return true;
            };

            panel.DomeRadiusSlider = slider;
        }

        // ---- Compact Standard Personal Wearable HUD Strips ----

        private void BuildPersonalStripPanel(DiegeticPanel panel)
        {
            var col = new GUILayoutGroup(
                new RectTransform(Vector2.One, panel.RootFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 3,
                CanBeFocused = false
            };

            var autoScaleBlocks = new List<GUITextBlock>(6);

            switch (panel.Archetype)
            {
                case PanelArchetype.PersonalDirectional:
                case PanelArchetype.PersonalHelios:
                    BuildPersonalTopBarRow(panel, col, 0.54f, autoScaleBlocks);
                    BuildPersonalFooterPillRow(panel, col, 0.40f, autoScaleBlocks);
                    break;

                case PanelArchetype.PersonalVanguard:
                    BuildPersonalTopBarRow(panel, col, 0.34f, autoScaleBlocks);
                    BuildCompactProgressBarRow(col, 0.24f, autoScaleBlocks, out panel.SecondaryBar, out panel.SecondaryValueText);
                    BuildVanguardDischargeRow(panel, col, 0.36f, autoScaleBlocks);
                    break;
            }

            col.ForceLayoutRecalculation();
            FinalizeAutoScaledTextBlocks(autoScaleBlocks, tileCaptions: null, out _);
        }

        private void BuildPersonalTopBarRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            var pwrBtn = new GUIButton(
                new RectTransform(new Vector2(0.92f, 0.92f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                string.Empty,
                style: "PowerButton")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true,
                ToolTip = GetLoc("PowerLabel", "Power")
            };
            pwrBtn.OnClicked = (_, _) =>
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetEnabled, ref panel.PowerLockUntil);
                return true;
            };

            var pwrLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.68f, 0.68f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightPower");

            panel.PowerButton = pwrBtn;
            panel.PowerLed = pwrLed;

            panel.IntegrityBar = new GUIProgressBar(
                new RectTransform(new Vector2(0.72f, 0.92f), row.RectTransform),
                barSize: 1.0f,
                color: UiBlue,
                style: "DeviceProgressBar",
                showFrame: true)
            {
                CanBeFocused = false
            };

            panel.IntegrityValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), panel.IntegrityBar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextBright,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                Shadow = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.IntegrityValueText);
        }

        private static void BuildCompactProgressBarRow(
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks,
            out GUIProgressBar bar,
            out GUITextBlock valueText)
        {
            bar = new GUIProgressBar(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                barSize: 0.0f,
                color: UiViolet,
                style: "DeviceProgressBar",
                showFrame: true)
            {
                CanBeFocused = false
            };

            valueText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), bar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextBright,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                Shadow = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(valueText);
        }

        private static void BuildPersonalFooterPillRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            panel.StatusValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.78f), frame.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.StatusValueText);
        }

        private static void BuildVanguardDischargeRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<GUITextBlock> autoScaleBlocks)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            var dischargeBtn = new GUIButton(
                new RectTransform(new Vector2(0.54f, 0.96f), row.RectTransform),
                GetLoc("shield.ui.discharge", "Discharge"),
                textAlignment: Alignment.Center,
                style: "DeviceButton")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true
            };
            if (dischargeBtn.TextBlock != null)
            {
                dischargeBtn.TextBlock.Font = GUIStyle.SmallFont;
                dischargeBtn.TextBlock.Padding = new Vector4(4f, 0f, 4f, 0f);
                dischargeBtn.TextBlock.AutoScaleHorizontal = true;
                dischargeBtn.TextBlock.AutoScaleVertical = true;
                autoScaleBlocks.Add(dischargeBtn.TextBlock);
            }
            dischargeBtn.OnClicked = (_, _) =>
            {
                ShieldClientNet.SendOrApplyControl(panel.Item, ShieldControlOp.TriggerPhaseDischarge, 1f);
                return true;
            };
            panel.DischargeButton = dischargeBtn;

            var cellBox = new GUIFrame(
                new RectTransform(new Vector2(0.46f, 0.96f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };
            panel.StatusValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.78f), cellBox.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(4f, 0f, 4f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(panel.StatusValueText);
        }

        // ---- Harmony Postfix: CustomInterface.UpdateHUDComponentSpecific ----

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
                }

                inst.RefreshPanelState(panel, allowMiniMapBuild: true);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldInterfaceHud.UpdateHUD error on {panel.Item.Prefab?.Identifier}: {ex.Message}");
            }
        }

        // ---- Live Panel State Refresh & Lazy MiniMap Builder ----

        private void RefreshPanelState(DiegeticPanel panel, bool allowMiniMapBuild)
        {
            if (allowMiniMapBuild && IsSubmarinePanel(panel.Archetype))
            {
                EnsureMiniMapUpToDate(panel);
            }

            if (panel.Archetype == PanelArchetype.SubConsole)
            {
                RefreshConsolePanel(panel);
                return;
            }

            var state = ShieldStateStore.GetOrCreate(panel.Item);
            if (state == null) { return; }

            if (panel.Archetype == PanelArchetype.DeployableDome)
            {
                RefreshSanctuaryDomePanel(panel, state);
            }
            else
            {
                RefreshPersonalStripPanel(panel, state);
            }
        }

        private static void EnsureMiniMapUpToDate(DiegeticPanel panel)
        {
            if (panel.MiniMapHost == null) { return; }

            Submarine? sub = panel.Item.Submarine;
            if (sub == null || sub.Removed)
            {
                if (panel.MiniMapFrame != null || panel.MiniMapBuildAttempted)
                {
                    panel.MiniMapHost.ClearChildren();
                    panel.MiniMapFrame = null;
                    panel.CachedSub = null;
                    panel.CachedDockCount = -1;
                    panel.MiniMapBuildAttempted = false;
                }
                return;
            }

            Point hostSize = panel.MiniMapHost.Rect.Size;
            if (hostSize.X < 24 || hostSize.Y < 24) { return; }

            int dockCount = CountDockedSubmarines(sub);
            bool contextChanged =
                !ReferenceEquals(panel.CachedSub, sub) ||
                panel.CachedDockCount != dockCount ||
                panel.CachedMiniMapHostSize != hostSize;

            if (!contextChanged && (panel.MiniMapFrame != null || panel.MiniMapBuildAttempted))
            {
                return;
            }

            panel.MiniMapHost.ClearChildren();
            panel.MiniMapFrame = null;
            panel.MiniMapBuildAttempted = true;

            try
            {
                // Always pass MiniMapSettings.Default (uninitialized struct throws ArgumentException in Barotrauma)
                GUIFrame mmFrame = MiniMap.CreateMiniMap(sub, panel.MiniMapHost, MiniMapSettings.Default);
                if (mmFrame != null)
                {
                    mmFrame.CanBeFocused = false;
                    foreach (var child in mmFrame.GetAllChildren())
                    {
                        if (child != null) { child.CanBeFocused = false; }
                    }
                    panel.MiniMapFrame = mmFrame;
                }
                panel.CachedSub = sub;
                panel.CachedDockCount = dockCount;
                panel.CachedMiniMapHostSize = hostSize;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldInterfaceHud MiniMap build skipped: {ex.Message}");
                panel.CachedSub = sub;
                panel.CachedDockCount = dockCount;
                panel.CachedMiniMapHostSize = hostSize;
            }
        }

        private static int CountDockedSubmarines(Submarine sub)
        {
            try
            {
                var docked = sub.DockedTo;
                if (docked == null) { return 0; }
                int count = 0;
                foreach (var d in docked)
                {
                    if (d != null && !d.Removed) { count++; }
                }
                return count;
            }
            catch
            {
                return 0;
            }
        }

        private static void CollectValidConsoleTargets(Item consoleItem, List<ShieldRuntimeState> results)
        {
            results.Clear();
            Submarine? sub = consoleItem?.Submarine;
            if (sub == null || sub.Removed) { return; }

            SubmarineShieldManager.GetConsoleTargetShields(consoleItem!, ConsoleTargetScratch);
            for (int i = 0; i < ConsoleTargetScratch.Count; i++)
            {
                var st = ConsoleTargetScratch[i];
                if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                if (IsDetachedAttachable(st.Item)) { continue; }
                results.Add(st);
            }
        }

        private static ShieldRuntimeState? ResolveSelectedConsoleTarget(
            DiegeticPanel panel,
            List<ShieldRuntimeState> validTargets,
            out int selectedIndex)
        {
            selectedIndex = -1;
            if (panel.SelectedTargetItemId == 0) { return null; }

            for (int i = 0; i < validTargets.Count; i++)
            {
                if (validTargets[i].Item.ID == panel.SelectedTargetItemId)
                {
                    selectedIndex = i;
                    return validTargets[i];
                }
            }

            // Target removed or detached -> cleanly fall back to All Grid
            panel.SelectedTargetItemId = 0;
            InvalidateConsoleRefreshCaches(panel);
            return null;
        }

        private static void InvalidateConsoleRefreshCaches(DiegeticPanel panel)
        {
            panel.CacheHpInt = int.MinValue;
            panel.CacheMaxHpInt = int.MinValue;
            panel.CachePctInt = int.MinValue;
            panel.CacheGridInt = int.MinValue;
            panel.CacheCapInt = int.MinValue;
            panel.CacheAimDeg = int.MinValue;
            panel.CacheSliderInt = int.MinValue;
            panel.CacheFleetCores = int.MinValue;
            panel.CacheFleetArcs = int.MinValue;
            panel.CacheFleetSeals = int.MinValue;
            panel.CacheUpgradeLevelKey = int.MinValue;
            panel.CacheUpgradeTipMaxHpInt = int.MinValue;
        }

        private static void CycleConsoleTarget(DiegeticPanel panel, int delta)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
            int count = ValidTargetScratch.Count;
            if (count == 0)
            {
                panel.SelectedTargetItemId = 0;
                InvalidateConsoleRefreshCaches(panel);
                RefreshConsolePanel(panel);
                return;
            }

            // Cycle order: 0 = All Grid, 1..count = deterministic sorted targets
            int curSlot = 0;
            if (panel.SelectedTargetItemId != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (ValidTargetScratch[i].Item.ID == panel.SelectedTargetItemId)
                    {
                        curSlot = i + 1;
                        break;
                    }
                }
            }

            int totalSlots = count + 1;
            int nextSlot = ((curSlot + delta) % totalSlots + totalSlots) % totalSlots;
            panel.SelectedTargetItemId = nextSlot == 0 ? (ushort)0 : ValidTargetScratch[nextSlot - 1].Item.ID;

            // Reset anti-snapback locks & drag state so controls immediately reflect the newly selected target
            panel.IsDraggingAim = false;
            panel.SelectedPinUi = Vector2.Zero;
            panel.HasSelectedPinUi = false;
            panel.AimOriginUi = Vector2.Zero;
            panel.IsAimAtStop = false;
            panel.LeftSwitchIsFixedMode = false;
            panel.SelectedUnitIsFixedBarrier = false;
            panel.FixedBarrierBearingDeg = 0f;
            panel.AimLockUntil = 0.0;
            panel.SliderLockUntil = 0.0;
            panel.PowerLockUntil = 0.0;
            panel.FocusLockUntil = 0.0;
            panel.OverchargeLockUntil = 0.0;
            panel.FixedLockUntil = 0.0;
            panel.LastSentAimDeg = float.NaN;
            panel.LastSentSliderVal = float.NaN;
            InvalidateConsoleRefreshCaches(panel);

            RefreshConsolePanel(panel);
        }

        private static string FormatTargetSelectorLabel(
            List<ShieldRuntimeState> validTargets,
            ShieldRuntimeState? selected,
            int selectedIndex,
            out Color labelColor)
        {
            int count = validTargets.Count;
            if (count == 0)
            {
                labelColor = UiMutedWarm;
                return GetLoc("shield.ui.target.none", "No Shields Linked");
            }

            if (selected == null || selectedIndex < 0)
            {
                labelColor = UiTextBright;
                return FormatAllGridLabel(count);
            }

            string unitName = selected.Item.Name ?? selected.ShieldDef.Identifier;
            int sameNameTotal = 0;
            int sameNameOrdinal = 0;
            for (int i = 0; i < count; i++)
            {
                string otherName = validTargets[i].Item.Name ?? validTargets[i].ShieldDef.Identifier;
                if (string.Equals(otherName, unitName, StringComparison.OrdinalIgnoreCase))
                {
                    sameNameTotal++;
                    if (i <= selectedIndex) { sameNameOrdinal++; }
                }
            }

            labelColor = selected.ShieldDef.Category switch
            {
                ShieldCategory.SubmarinePhaseEmp => UiViolet,
                ShieldCategory.SubmarineBreachSeal => UiGreen,
                _ => UiBlue
            };

            return sameNameTotal > 1
                ? $"{selectedIndex + 1}/{count} · {unitName} #{sameNameOrdinal}"
                : $"{selectedIndex + 1}/{count} · {unitName}";
        }

        private static void RefreshConsolePanel(DiegeticPanel panel)
        {
            double now = Timing.TotalTime;
            CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
            ShieldRuntimeState? selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out int selectedIndex);

            bool hasTargets = ValidTargetScratch.Count > 0;
            if (panel.TargetPrevButton != null) { panel.TargetPrevButton.Enabled = hasTargets; }
            if (panel.TargetNextButton != null) { panel.TargetNextButton.Enabled = hasTargets; }

            string targetLabel = FormatTargetSelectorLabel(ValidTargetScratch, selected, selectedIndex, out Color targetCol);
            SetTextIfChanged(panel.TargetLabelText, ref panel.CacheTargetLabel, targetLabel, targetCol);

            if (selected != null)
            {
                RefreshConsoleSelectedUnit(panel, selected, now);
            }
            else
            {
                RefreshConsoleAllGrid(panel, ValidTargetScratch, now);
            }
        }

        private static void RefreshConsoleAllGrid(DiegeticPanel panel, List<ShieldRuntimeState> validTargets, double now)
        {
            panel.LeftSwitchIsFixedMode = false;
            panel.SelectedUnitIsFixedBarrier = false;
            panel.FixedBarrierBearingDeg = 0f;

            // Restore All Grid captions
            SetDynamicCaptionIfChanged(
                panel.RightTelemetryCaptionText,
                ref panel.CacheRightTelemetryCaption,
                GetLoc("shield.ui.fleet", "Connected Shields"),
                panel.TileCaptionBaseScale);

            string focusTitle = GetLoc("shield.ui.focusmode", "Focus Mode (30°)");
            SetDynamicCaptionIfChanged(
                panel.LeftSwitchCaptionText,
                ref panel.CacheLeftSwitchCaption,
                focusTitle,
                panel.TileCaptionBaseScale);
            if (panel.FocusSwitch != null) { panel.FocusSwitch.ToolTip = focusTitle; }

            SetDynamicCaptionIfChanged(
                panel.ModeCaptionText,
                ref panel.CacheModeCaption,
                GetLoc("shield.ui.mode", "Mode"),
                panel.TileCaptionBaseScale);

            int totalCount = validTargets.Count;
            int onlineCount = 0;
            int collapsedOrEmpCount = 0;
            int enabledPrimaryCount = 0;
            int enabledAnyCount = 0;
            int coreCount = 0;
            int arcCount = 0;
            int sealCount = 0;
            bool hasFocusCapable = false;
            bool anyFocus = false;
            bool hasOverchargeCapable = false;
            bool anyOvercharge = false;
            float totalHp = 0f;
            float totalMaxHp = 0f;
            float totalKw = 0f;
            float capSum = 0f;
            int capCount = 0;
            float rateSum = 0f;
            int rateCount = 0;
            float firstAimAngle = panel.LocalAimAngleDeg;
            bool foundAimAngle = false;
            float fallbackCoreAngle = panel.LocalAimAngleDeg;
            bool foundFallbackCoreAngle = false;

            for (int i = 0; i < totalCount; i++)
            {
                var st = validTargets[i];
                if (st.IsOperational) { onlineCount++; }
                else if (st.IsCollapsed || st.IsEmpDisrupted) { collapsedOrEmpCount++; }
                if (st.IsEnabled) { enabledAnyCount++; }

                if (st.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
                {
                    sealCount++;
                }
                else
                {
                    if (st.IsEnabled) { enabledPrimaryCount++; }
                    if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { arcCount++; }
                    else { coreCount++; }

                    if (st.ShieldDef.SupportsFocusMode)
                    {
                        hasFocusCapable = true;
                        if (st.FocusMode) { anyFocus = true; }
                        if (!foundFallbackCoreAngle)
                        {
                            fallbackCoreAngle = st.FacingAngleDeg;
                            foundFallbackCoreAngle = true;
                        }
                    }
                    if (st.ShieldDef.SupportsOvercharge)
                    {
                        hasOverchargeCapable = true;
                        if (st.OverchargeMode) { anyOvercharge = true; }
                    }

                    if (!foundAimAngle && ((st.ShieldDef.Category == ShieldCategory.SubmarineDirectional && st.ShieldDef.SupportsSteering) || st.FocusMode))
                    {
                        firstAimAngle = st.FacingAngleDeg;
                        foundAimAngle = true;
                    }

                    rateSum += Math.Clamp(st.RechargeRatePct, 0.1f, 1.0f);
                    rateCount++;
                }

                totalHp += st.CurrentHp;
                totalMaxHp += st.MaxHp;
                totalKw += ResolveDisplayPowerKw(st.Item, st);

                if (st.LinkedCapacitorChargePct >= 0f)
                {
                    capSum += st.LinkedCapacitorChargePct;
                    capCount++;
                }
            }

            bool masterOn = (coreCount + arcCount) > 0 ? enabledPrimaryCount > 0 : enabledAnyCount > 0;
            if (panel.PowerButton != null) { panel.PowerButton.Enabled = totalCount > 0; }
            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, masterOn);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = masterOn; }
            }

            // Status tile
            string statusLine;
            Color statusCol;
            if (totalCount == 0)
            {
                statusLine = GetLoc("shield.ui.nosubshields", "No shields connected");
                statusCol = UiMutedWarm;
            }
            else if (onlineCount > 0)
            {
                statusLine = $"{onlineCount}/{totalCount} {GetLoc("shield.ui.status.online", "Online")}";
                statusCol = anyOvercharge ? UiTextBright : UiGreen;
            }
            else if (masterOn)
            {
                statusLine = $"0/{totalCount} {GetLoc("shield.ui.status.online", "Online")}";
                statusCol = collapsedOrEmpCount > 0 ? UiRed : UiOrange;
            }
            else
            {
                statusLine = GetLoc("shield.ui.status.off", "Off");
                statusCol = UiMutedWarm;
            }
            SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, statusLine, statusCol);

            // Power Load & Connected Shields telemetry tiles
            int kwInt = (int)Math.Round(totalKw);
            Color kwCol = totalKw > 1f ? UiTextBright : UiMutedWarm;
            if (kwInt != panel.CacheGridInt)
            {
                panel.CacheGridInt = kwInt;
                string kwUnit = GetLoc("kilowatt", "kW");
                SetTextIfChanged(panel.GridValueText, ref panel.CacheGrid, $"{kwInt.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}", kwCol);
            }
            else if (panel.GridValueText != null && panel.GridValueText.TextColor != kwCol)
            {
                panel.GridValueText.TextColor = kwCol;
            }

            if (coreCount != panel.CacheFleetCores || arcCount != panel.CacheFleetArcs || sealCount != panel.CacheFleetSeals)
            {
                panel.CacheFleetCores = coreCount;
                panel.CacheFleetArcs = arcCount;
                panel.CacheFleetSeals = sealCount;
                string fleetStr = totalCount > 0
                    ? GetLocWithVars3(
                        "shield.ui.fleetsummary",
                        "[cores]", coreCount.ToString(CultureInfo.InvariantCulture),
                        "[arcs]", arcCount.ToString(CultureInfo.InvariantCulture),
                        "[seals]", sealCount.ToString(CultureInfo.InvariantCulture),
                        $"{coreCount}C · {arcCount}A · {sealCount}S")
                    : "--";
                SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, fleetStr, UiTextNormal);
            }

            // Aggregate Integrity block
            float avgPct = totalMaxHp > 1f ? Math.Clamp(totalHp / totalMaxHp, 0f, 1f) : 0f;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = avgPct;
                panel.IntegrityBar.Color = totalCount == 0 || onlineCount == 0
                    ? UiMutedWarm
                    : (avgPct < 0.15f ? UiRed : (avgPct < 0.40f ? UiOrange : UiBlue));
            }
            int hpInt = totalCount > 0 ? (int)Math.Round(totalHp) : -1;
            int maxHpInt = totalCount > 0 ? (int)Math.Round(totalMaxHp) : -1;
            int pctInt = (int)Math.Round(avgPct * 100f);
            if (hpInt != panel.CacheHpInt || maxHpInt != panel.CacheMaxHpInt || pctInt != panel.CachePctInt)
            {
                panel.CacheHpInt = hpInt;
                panel.CacheMaxHpInt = maxHpInt;
                panel.CachePctInt = pctInt;
                string integrityLine = totalCount > 0 ? $"{hpInt:N0} / {maxHpInt:N0} ({pctInt}%)" : "--";
                SetTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, integrityLine, UiTextNormal);
            }

            // Aggregate Capacitor block
            float capAvgPct = capCount > 0 ? Math.Clamp(capSum / capCount, 0f, 100f) : -1f;
            if (panel.SecondaryBar != null)
            {
                panel.SecondaryBar.BarSize = capAvgPct >= 0f ? capAvgPct / 100f : 0f;
                panel.SecondaryBar.Color = capAvgPct < 0f
                    ? UiMutedWarm
                    : (capAvgPct < 20f ? UiOrange : UiGreen);
            }
            int capAvgInt = capAvgPct >= 0f ? (int)Math.Round(capAvgPct) : -1;
            Color capBarCol = capAvgInt >= 0 ? UiTextNormal : UiMutedWarm;
            if (capAvgInt != panel.CacheCapInt)
            {
                panel.CacheCapInt = capAvgInt;
                string capBarLine = capAvgInt >= 0
                    ? $"{capAvgInt}%"
                    : GetLoc("shield.ui.directgrid", "Direct Grid");
                SetTextIfChanged(panel.SecondaryValueText, ref panel.CacheSecondary, capBarLine, capBarCol);
            }
            else if (panel.SecondaryValueText != null && panel.SecondaryValueText.TextColor != capBarCol)
            {
                panel.SecondaryValueText.TextColor = capBarCol;
            }

            // Switches
            if (panel.FocusSwitch != null && now >= panel.FocusLockUntil)
            {
                panel.FocusSwitch.Enabled = hasFocusCapable;
                panel.FocusSwitch.Selected = anyFocus;
                SetLedState(panel.FocusLed, anyFocus);
            }
            if (panel.OverchargeSwitch != null && now >= panel.OverchargeLockUntil)
            {
                panel.OverchargeSwitch.Enabled = hasOverchargeCapable;
                panel.OverchargeSwitch.Selected = anyOvercharge;
                SetLedState(panel.OverchargeLed, anyOvercharge);
            }

            // Bearing + mode summary
            if (!foundAimAngle)
            {
                if (SubmarineShieldManager.TryGetConsoleState(panel.Item, out _, out _, out _, out float consoleFacing, out _))
                {
                    firstAimAngle = consoleFacing;
                }
                else if (foundFallbackCoreAngle)
                {
                    firstAimAngle = fallbackCoreAngle;
                }
            }
            if (!panel.IsDraggingAim && now >= panel.AimLockUntil)
            {
                panel.LocalAimAngleDeg = firstAimAngle;
            }
            float dispAngle = (panel.IsDraggingAim || now < panel.AimLockUntil)
                ? panel.LocalAimAngleDeg
                : firstAimAngle;
            int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(dispAngle))) % 360;
            if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
            {
                panel.CacheAimDeg = deg;
                SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", UiBlue);
            }
            else if (panel.AimValueText != null && panel.AimValueText.TextColor != UiBlue)
            {
                panel.AimValueText.TextColor = UiBlue;
            }

            string modeBadge = anyOvercharge
                ? GetLoc("shield.ui.overcharge", "Overcharge")
                : (anyFocus ? GetLoc("shield.ui.focusmode", "Focus Mode (30°)") : GetLoc("shield.ui.mode.360", "360° Shield"));
            SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, modeBadge, anyOvercharge ? UiTextBright : (anyFocus ? UiBlue : UiMutedWarm));

            if (panel.RechargeSlider != null) { panel.RechargeSlider.Enabled = rateCount > 0; }
            float avgRate = rateCount > 0 ? Math.Clamp(rateSum / rateCount, 0.1f, 1.0f) : 1.0f;
            SyncRechargeSliderVisual(panel, avgRate, now, dimmed: rateCount == 0);
            UpdateConsoleUpgradeTooltips(panel, unitItem: null, allTargets: validTargets, effectiveMaxHpInt: maxHpInt);
        }

        private static void RefreshConsoleSelectedUnit(DiegeticPanel panel, ShieldRuntimeState unit, double now)
        {
            var cat = unit.ShieldDef.Category;
            bool isDirectional = cat == ShieldCategory.SubmarineDirectional;
            bool isFixedBarrier = isDirectional && !unit.ShieldDef.SupportsSteering && !unit.ShieldDef.SupportsFixedMode;
            bool isBreachSeal = cat == ShieldCategory.SubmarineBreachSeal;
            bool isHeavyCore = cat == ShieldCategory.SubmarinePhaseEmp;
            bool isBaseCore = cat == ShieldCategory.Submarine360;

            float unitMountCenterDeg = 90f;
            float unitEffectiveArcDeg = unit.ShieldDef.ArcWidthDegrees;
            if (isDirectional)
            {
                SubmarineShieldManager.GetTurretMountLimits(
                    unit,
                    out unitMountCenterDeg,
                    out _,
                    out unitEffectiveArcDeg,
                    out _);
            }

            panel.LeftSwitchIsFixedMode = isDirectional && unit.ShieldDef.SupportsFixedMode;
            panel.SelectedUnitIsFixedBarrier = isFixedBarrier;
            var status = unit.GetStatusKind();

            // Unit Power
            if (panel.PowerButton != null) { panel.PowerButton.Enabled = true; }
            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, unit.IsEnabled);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = unit.IsEnabled; }
            }

            // Unit Status
            string statusLine = FormatStatusLine(unit, status, out Color statusCol);
            SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, statusLine, statusCol);

            // Left Telemetry: Unit Power Load (or Low Voltage %)
            float kw = ResolveDisplayPowerKw(unit.Item, unit);
            int voltPct = ResolveDisplayVoltagePct(unit.Item, unit);
            int gridKey = status == ShieldStatusKind.LowVoltage ? -(voltPct + 1) : (int)Math.Round(kw);
            Color gridCol = status == ShieldStatusKind.LowVoltage ? UiOrange : (unit.IsEnabled ? UiTextBright : UiMutedWarm);
            if (gridKey != panel.CacheGridInt)
            {
                panel.CacheGridInt = gridKey;
                string kwUnit = GetLoc("kilowatt", "kW");
                string gridLine = status == ShieldStatusKind.LowVoltage
                    ? GetLocWithVar("shield.ui.voltage", "[pct]", voltPct.ToString(CultureInfo.InvariantCulture), $"Voltage: {voltPct}%")
                    : $"{((int)Math.Round(kw)).ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
                SetTextIfChanged(panel.GridValueText, ref panel.CacheGrid, gridLine, gridCol);
            }
            else if (panel.GridValueText != null && panel.GridValueText.TextColor != gridCol)
            {
                panel.GridValueText.TextColor = gridCol;
            }

            // Right Telemetry: Archetype-specific key metric
            if (isHeavyCore)
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.emp", "EMP Res"),
                    panel.TileCaptionBaseScale);

                float effEmp = ShieldDefinitions.GetEffectiveEmpMultiplier(unit.ShieldDef);
                int resistPct = (int)Math.Round(Math.Clamp((1f - effEmp) * 100f, 0f, 100f));
                SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, $"{resistPct}%", UiViolet);
            }
            else if (isBaseCore)
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.crush", "Crush Buffer"),
                    panel.TileCaptionBaseScale);

                string crushVal = FormatUnitCrushBufferValue(unit, out Color crushCol);
                SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, crushVal, crushCol);
            }
            else if (isDirectional)
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                if (isFixedBarrier)
                {
                    string fixedBarrierLabel = GetLoc("shield.ui.fixedbarrier", "Fixed Barrier");
                    SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, fixedBarrierLabel, unit.IsEnabled ? UiBlue : UiMutedWarm);
                }
                else
                {
                    string dirMode = unit.FixedMode
                        ? GetLoc("shield.ui.fixedlock", "Fixed Lock")
                        : GetLoc("shield.ui.steerable", "Steerable");
                    SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, dirMode, unit.FixedMode ? UiOrange : UiBlue);
                }
            }
            else
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetBreachesCaption(),
                    panel.TileCaptionBaseScale);

                int openInRadius = CountOpenExteriorGapsNear(unit.Item, unit);
                int displayCount = Math.Max(unit.ActiveSealedBreachCount, openInRadius);
                Color breachCol = displayCount > 0 ? (unit.IsOperational ? UiGreen : UiRed) : UiMutedWarm;
                SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, displayCount.ToString(CultureInfo.InvariantCulture), breachCol);
            }

            // Unit Integrity Bar
            float pct = unit.NormalizedCharge;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = pct;
                panel.IntegrityBar.Color = GetIntegrityBarColor(unit, status);
            }
            int hpInt = (int)Math.Round(unit.CurrentHp);
            int maxHpInt = (int)Math.Round(unit.MaxHp);
            int pctInt = (int)Math.Round(pct * 100f);
            if (hpInt != panel.CacheHpInt || maxHpInt != panel.CacheMaxHpInt || pctInt != panel.CachePctInt)
            {
                panel.CacheHpInt = hpInt;
                panel.CacheMaxHpInt = maxHpInt;
                panel.CachePctInt = pctInt;
                SetTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, $"{hpInt:N0} / {maxHpInt:N0} ({pctInt}%)", UiTextNormal);
            }

            // Unit Capacitor Bar
            float capPct = unit.LinkedCapacitorChargePct;
            if (panel.SecondaryBar != null)
            {
                panel.SecondaryBar.BarSize = capPct >= 0f ? Math.Clamp(capPct / 100f, 0f, 1f) : 0f;
                panel.SecondaryBar.Color = capPct < 0f
                    ? UiMutedWarm
                    : (capPct < 20f ? UiOrange : UiGreen);
            }
            int capInt = capPct >= 0f ? (int)Math.Round(capPct) : -1;
            Color capBarCol = capInt >= 0 ? UiTextNormal : UiMutedWarm;
            if (capInt != panel.CacheCapInt)
            {
                panel.CacheCapInt = capInt;
                string capBarLine = capInt >= 0
                    ? $"{capInt}%"
                    : GetLoc("shield.ui.directgrid", "Direct Grid");
                SetTextIfChanged(panel.SecondaryValueText, ref panel.CacheSecondary, capBarLine, capBarCol);
            }
            else if (panel.SecondaryValueText != null && panel.SecondaryValueText.TextColor != capBarCol)
            {
                panel.SecondaryValueText.TextColor = capBarCol;
            }

            // Switches: Left adapts between Focus Mode (30°), Fixed Lock (turrets), and latched Fixed Barrier (retrofits)
            string leftCaption = isFixedBarrier
                ? GetLoc("shield.ui.fixedbarrier", "Fixed Barrier")
                : (isDirectional
                    ? GetLoc("shield.ui.fixedlock", "Fixed Lock")
                    : GetLoc("shield.ui.focusmode", "Focus Mode (30°)"));
            SetDynamicCaptionIfChanged(
                panel.LeftSwitchCaptionText,
                ref panel.CacheLeftSwitchCaption,
                leftCaption,
                panel.TileCaptionBaseScale);

            if (panel.FocusSwitch != null)
            {
                panel.FocusSwitch.ToolTip = leftCaption;
                if (isFixedBarrier)
                {
                    // Permanently latched hardware-fixed mount (un-toggleable)
                    panel.FocusSwitch.Enabled = false;
                    panel.FocusSwitch.Selected = true;
                    SetLedState(panel.FocusLed, true);
                }
                else if (isDirectional)
                {
                    if (now >= panel.FixedLockUntil)
                    {
                        bool fixedOn = unit.FixedMode && unit.ShieldDef.SupportsFixedMode;
                        panel.FocusSwitch.Enabled = unit.ShieldDef.SupportsFixedMode;
                        panel.FocusSwitch.Selected = fixedOn;
                        SetLedState(panel.FocusLed, fixedOn);
                    }
                }
                else
                {
                    if (now >= panel.FocusLockUntil)
                    {
                        bool focusOn = unit.FocusMode && unit.ShieldDef.SupportsFocusMode;
                        panel.FocusSwitch.Enabled = unit.ShieldDef.SupportsFocusMode;
                        panel.FocusSwitch.Selected = focusOn;
                        SetLedState(panel.FocusLed, focusOn);
                    }
                }
            }

            if (panel.OverchargeSwitch != null && now >= panel.OverchargeLockUntil)
            {
                bool ocOn = unit.OverchargeMode && unit.ShieldDef.SupportsOvercharge;
                panel.OverchargeSwitch.Enabled = unit.ShieldDef.SupportsOvercharge;
                panel.OverchargeSwitch.Selected = ocOn;
                SetLedState(panel.OverchargeLed, ocOn);
            }

            // Bottom-Left Tile: Bearing
            if (isBreachSeal)
            {
                panel.CacheAimDeg = int.MinValue;
                SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, "--", UiMutedWarm);
            }
            else if (isFixedBarrier)
            {
                float fixedDeg = ShieldMath.NormalizeAngleDeg(unitMountCenterDeg);
                panel.FixedBarrierBearingDeg = fixedDeg;
                panel.LocalAimAngleDeg = fixedDeg;
                int deg = ((int)Math.Round(fixedDeg)) % 360;
                Color fixedCol = unit.IsEnabled ? UiBlue : UiMutedWarm;
                if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
                {
                    panel.CacheAimDeg = deg;
                    SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", fixedCol);
                }
                else if (panel.AimValueText != null && panel.AimValueText.TextColor != fixedCol)
                {
                    panel.AimValueText.TextColor = fixedCol;
                }
            }
            else
            {
                if (!panel.IsDraggingAim && now >= panel.AimLockUntil)
                {
                    panel.LocalAimAngleDeg = unit.FacingAngleDeg;
                }
                float dispAngle = (panel.IsDraggingAim || now < panel.AimLockUntil)
                    ? panel.LocalAimAngleDeg
                    : unit.FacingAngleDeg;
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(dispAngle))) % 360;
                bool atStop = isDirectional && panel.IsAimAtStop && (panel.IsDraggingAim || now < panel.AimLockUntil);
                Color aimCol = (isDirectional && (unit.FixedMode || atStop)) ? UiOrange : UiBlue;
                if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
                {
                    panel.CacheAimDeg = deg;
                    SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", aimCol);
                }
                else if (panel.AimValueText != null && panel.AimValueText.TextColor != aimCol)
                {
                    panel.AimValueText.TextColor = aimCol;
                }
            }

            // Bottom-Right Tile: Mode / Special Telemetry (Crush Buffer on Heavy Core, Mode/Arc/Radius on others)
            if (isHeavyCore)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.crush", "Crush Buffer"),
                    panel.TileCaptionBaseScale);

                string crushVal = FormatUnitCrushBufferValue(unit, out Color crushCol);
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, crushVal, crushCol);
            }
            else if (isDirectional)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int arcDeg = (int)Math.Round(Math.Clamp(unitEffectiveArcDeg, 1f, 360f));
                string badge = unit.OverchargeMode
                    ? GetLoc("shield.ui.overcharge", "Overcharge")
                    : (isFixedBarrier ? $"{arcDeg}° Fixed" : $"{arcDeg}° Arc");
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, badge, unit.OverchargeMode ? UiTextBright : UiBlue);
            }
            else if (isBreachSeal)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                float rad = unit.ShieldDef.RadiusPx > 1f
                    ? unit.ShieldDef.RadiusPx
                    : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
                SetTextIfChanged(
                    panel.ExtraBadgeText,
                    ref panel.CacheExtra,
                    $"{(int)Math.Round(rad)} px",
                    unit.IsOperational ? UiGreen : UiMutedWarm);
            }
            else
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                string modeBadge = unit.OverchargeMode
                    ? GetLoc("shield.ui.overcharge", "Overcharge")
                    : (unit.FocusMode ? GetLoc("shield.ui.focusmode", "Focus Mode (30°)") : GetLoc("shield.ui.mode.360", "360° Shield"));
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, modeBadge, unit.OverchargeMode ? UiTextBright : (unit.FocusMode ? UiBlue : UiMutedWarm));
            }

            // Recharge Slider
            if (panel.RechargeSlider != null) { panel.RechargeSlider.Enabled = !isBreachSeal; }
            SyncRechargeSliderVisual(panel, isBreachSeal ? 1.0f : unit.RechargeRatePct, now, dimmed: isBreachSeal);
            UpdateConsoleUpgradeTooltips(panel, unitItem: unit.Item, allTargets: null, effectiveMaxHpInt: maxHpInt);
        }

        private static void ReadConsoleUpgradeLevels(
            Item? unitItem,
            IReadOnlyList<ShieldRuntimeState>? allTargets,
            out int capLvl,
            out int effLvl,
            out int recLvl,
            out int rebLvl,
            out int hardLvl)
        {
            capLvl = 0;
            effLvl = 0;
            recLvl = 0;
            rebLvl = 0;
            hardLvl = 0;

            if (unitItem != null)
            {
                capLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdCapacity);
                effLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdEfficiency);
                recLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdRecharge);
                rebLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdReboot);
                hardLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdHardening);
                return;
            }

            if (allTargets == null) { return; }
            for (int i = 0; i < allTargets.Count; i++)
            {
                var item = allTargets[i]?.Item;
                if (item == null || item.Removed) { continue; }
                capLvl = Math.Max(capLvl, SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdCapacity));
                effLvl = Math.Max(effLvl, SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdEfficiency));
                recLvl = Math.Max(recLvl, SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdRecharge));
                rebLvl = Math.Max(rebLvl, SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdReboot));
                hardLvl = Math.Max(hardLvl, SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdHardening));
            }
        }

        internal static string BuildUpgradeSummaryTooltip(Item? unitItem, IReadOnlyList<ShieldRuntimeState>? allTargets)
        {
            ReadConsoleUpgradeLevels(unitItem, allTargets, out int capLvl, out int effLvl, out int recLvl, out int rebLvl, out int hardLvl);
            return FormatUpgradeSummary(isGrid: unitItem == null, capLvl, effLvl, recLvl, rebLvl, hardLvl);
        }

        private static string FormatUpgradeSummary(
            bool isGrid,
            int capLvl,
            int effLvl,
            int recLvl,
            int rebLvl,
            int hardLvl)
        {
            string header = GetLoc("shield.ui.upgrades.header", "Upgrades");
            string prefix = isGrid ? $"Grid {header}" : header;

            if (capLvl <= 0 && effLvl <= 0 && recLvl <= 0 && rebLvl <= 0 && hardLvl <= 0)
            {
                return $"{prefix}: {GetLoc("shield.ui.upgrades.none", "No Outpost upgrades installed")}";
            }

            var sb = new StringBuilder(128);
            sb.Append(prefix).Append(": ");
            bool first = true;

            if (capLvl > 0)
            {
                int capPct = (int)Math.Round(ShieldDefinitions.GlobalRules.UpgradeCapacityBonusPerLevel * capLvl * 100f);
                AppendPart(sb, ref first, $"Capacity Lv.{capLvl} (+{capPct}% HP)");
            }
            if (effLvl > 0)
            {
                float effMult = Math.Max(0.4f, 1f - ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel * effLvl);
                int effRedPct = (int)Math.Round((1f - effMult) * 100f);
                AppendPart(sb, ref first, $"Efficiency Lv.{effLvl} (-{effRedPct}% kW)");
            }
            if (recLvl > 0)
            {
                int recPct = (int)Math.Round(ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel * recLvl * 100f);
                AppendPart(sb, ref first, $"Recharge Lv.{recLvl} (+{recPct}%)");
            }
            if (rebLvl > 0)
            {
                int rebRedPct = (int)Math.Round((1f - ShieldMath.ComputeRebootTimeMultiplier(rebLvl)) * 100f);
                AppendPart(sb, ref first, $"Reboot Lv.{rebLvl} (-{rebRedPct}% Delay)");
            }
            if (hardLvl > 0)
            {
                int empRedPct = (int)Math.Round((1f - ShieldMath.ComputeHardeningDamageMultiplier(hardLvl)) * 100f);
                int wearRedPct = (int)Math.Round((1f - ShieldMath.ComputeHardeningWearMultiplier(hardLvl)) * 100f);
                AppendPart(sb, ref first, $"Hardening Lv.{hardLvl} (-{empRedPct}% EMP, -{wearRedPct}% Wear)");
            }

            return sb.ToString();

            static void AppendPart(StringBuilder builder, ref bool isFirst, string part)
            {
                if (!isFirst) { builder.Append(" · "); }
                builder.Append(part);
                isFirst = false;
            }
        }

        private static void UpdateConsoleUpgradeTooltips(
            DiegeticPanel panel,
            Item? unitItem,
            IReadOnlyList<ShieldRuntimeState>? allTargets,
            int effectiveMaxHpInt)
        {
            ReadConsoleUpgradeLevels(unitItem, allTargets, out int capLvl, out int effLvl, out int recLvl, out int rebLvl, out int hardLvl);

            bool isGrid = unitItem == null;
            int levelKey = ((isGrid ? 1 : 0) << 20)
                | (Math.Clamp(capLvl, 0, 15) << 16)
                | (Math.Clamp(effLvl, 0, 15) << 12)
                | (Math.Clamp(recLvl, 0, 15) << 8)
                | (Math.Clamp(rebLvl, 0, 15) << 4)
                | Math.Clamp(hardLvl, 0, 15);

            if (levelKey == panel.CacheUpgradeLevelKey && effectiveMaxHpInt == panel.CacheUpgradeTipMaxHpInt)
            {
                return;
            }
            panel.CacheUpgradeLevelKey = levelKey;
            panel.CacheUpgradeTipMaxHpInt = effectiveMaxHpInt;

            string noneStr = GetLoc("shield.ui.upgrades.none", "No Outpost upgrades installed");

            // 1) Target Selector: selector hint + full 5-upgrade summary
            string baseTargetHint = GetLoc(
                "shield.ui.target.tooltip",
                "Switch between controlling the entire shield grid or an individual shield unit");
            string summaryLine = FormatUpgradeSummary(isGrid, capLvl, effLvl, recLvl, rebLvl, hardLvl);
            string targetTooltip = $"{baseTargetHint}\n{summaryLine}";
            if (SetToolTipIfChanged(panel.TargetLabelFrame, ref panel.CacheTargetTooltip, targetTooltip) &&
                panel.TargetLabelText != null)
            {
                panel.TargetLabelText.ToolTip = targetTooltip;
            }

            // 2) Integrity Bar: Capacity + total effective HP
            string integrityLbl = GetLoc("shield.ui.integrity", "Integrity");
            string capPart;
            if (capLvl > 0)
            {
                int capPct = (int)Math.Round(ShieldDefinitions.GlobalRules.UpgradeCapacityBonusPerLevel * capLvl * 100f);
                capPart = $"Capacity Lv.{capLvl} (+{capPct}% HP)";
            }
            else
            {
                capPart = noneStr;
            }
            string integrityTip = effectiveMaxHpInt > 0
                ? $"{integrityLbl}: {effectiveMaxHpInt.ToString("N0", CultureInfo.InvariantCulture)} HP · {capPart}"
                : $"{integrityLbl}: -- · {capPart}";
            SetToolTipIfChanged(panel.IntegrityBar, ref panel.CacheIntegrityTooltip, integrityTip);

            // 3) Power Load Tile: Efficiency (-X% kW)
            string powerLbl = GetLoc("shield.ui.powerload", "Power Load");
            string powerTip;
            if (effLvl > 0)
            {
                float effMult = Math.Max(0.4f, 1f - ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel * effLvl);
                int effRedPct = (int)Math.Round((1f - effMult) * 100f);
                powerTip = $"{powerLbl}: Efficiency Lv.{effLvl} (-{effRedPct}% kW)";
            }
            else
            {
                powerTip = $"{powerLbl}: {noneStr}";
            }
            SetToolTipIfChanged(panel.PowerLoadTileFrame, ref panel.CachePowerLoadTooltip, powerTip);

            // 4) Recharge Rate Slider (track + thumb): Recharge (+X%) & Reboot (-X% Delay)
            string rechargeLbl = GetLoc("rechargerate", "Recharge rate");
            string rechargeTip;
            if (recLvl > 0 || rebLvl > 0)
            {
                var rsb = new StringBuilder(96);
                rsb.Append(rechargeLbl).Append(": ");
                if (recLvl > 0)
                {
                    int recPct = (int)Math.Round(ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel * recLvl * 100f);
                    rsb.Append($"Recharge Lv.{recLvl} (+{recPct}%)");
                }
                if (rebLvl > 0)
                {
                    if (recLvl > 0) { rsb.Append(" · "); }
                    int rebRedPct = (int)Math.Round((1f - ShieldMath.ComputeRebootTimeMultiplier(rebLvl)) * 100f);
                    rsb.Append($"Reboot Lv.{rebLvl} (-{rebRedPct}% Delay)");
                }
                rechargeTip = rsb.ToString();
            }
            else
            {
                rechargeTip = $"{rechargeLbl}: {noneStr}";
            }
            if (SetToolTipIfChanged(panel.RechargeSlider, ref panel.CacheRechargeTooltip, rechargeTip) &&
                panel.RechargeSlider?.Bar != null)
            {
                panel.RechargeSlider.Bar.ToolTip = rechargeTip;
            }
        }

        private static bool SetToolTipIfChanged(GUIComponent? comp, ref string cache, string nextTip)
        {
            if (comp == null) { return false; }
            if (string.Equals(cache, nextTip, StringComparison.Ordinal)) { return false; }
            cache = nextTip;
            comp.ToolTip = nextTip;
            return true;
        }

        private static string FormatUnitCrushBufferValue(ShieldRuntimeState unit, out Color color)
        {
            bool crushReady = ShieldMath.CanBufferCrushDepth(unit.ShieldDef, unit.IsEnabled, unit.IsOperational, unit.FocusMode);
            int crushMeters = (int)Math.Round(
                unit.ShieldDef.GetEffectiveCrushDepthBufferMeters(ShieldDefinitions.Settings.CrushDepthBufferMeters));
            if (unit.FocusMode)
            {
                color = UiOrange;
                return "360° Only";
            }
            color = crushReady ? UiGreen : UiMutedWarm;
            return $"+{crushMeters} m";
        }

        private static void RefreshSanctuaryDomePanel(DiegeticPanel panel, ShieldRuntimeState state)
        {
            double now = Timing.TotalTime;
            var status = state.GetStatusKind();

            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, state.IsEnabled);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = state.IsEnabled; }
            }

            string statusLine = FormatStatusLine(state, status, out Color statusCol);
            SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, statusLine, statusCol);

            // Real electrical grid check (never use Powered.Voltage on unwired 0 kW items!)
            var powered = FindPrimaryPowered(panel.Item);
            bool hasGridWire = powered?.powerIn?.Grid != null;
            bool gridPowered = hasGridWire && powered!.powerIn!.Grid!.Voltage >= Math.Max(0.1f, powered.MinVoltage);
            float cellPct = GetContainedBatteryPct(panel.Item);

            float minR = state.ShieldDef.MinRadiusPx > 1f ? state.ShieldDef.MinRadiusPx : 100f;
            float maxR = state.ShieldDef.MaxRadiusPx > minR ? state.ShieldDef.MaxRadiusPx : 280f;
            bool userDragging = panel.DomeRadiusSlider != null &&
                                (ReferenceEquals(GUIScrollBar.DraggingBar, panel.DomeRadiusSlider) || now < panel.SliderLockUntil);
            float liveRadius = Math.Clamp(userDragging ? panel.LocalDomeRadiusPx : state.DomeRadiusPx, minR, maxR);
            if (!userDragging)
            {
                panel.LocalDomeRadiusPx = liveRadius;
            }
            float pwrScale = ShieldMath.ComputeDomeRadiusPowerScale(liveRadius);

            string kwUnit = GetLoc("kilowatt", "kW");
            string sourceText;
            Color sourceCol;
            if (gridPowered)
            {
                float kw = state.IsEnabled ? ResolveDisplayPowerKw(panel.Item, state) : 0f;
                sourceText = $"{GetLoc("shield.ui.directgrid", "Direct Grid")}: {kw.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
                sourceCol = state.IsEnabled ? UiGreen : UiMutedWarm;
            }
            else if (cellPct > 0.1f)
            {
                sourceText = $"{GetLoc("shield.ui.cell", "Battery")}: {(int)Math.Round(cellPct)}%";
                sourceCol = cellPct < 20f ? UiOrange : UiTextBright;
            }
            else
            {
                sourceText = GetLoc("shield.ui.nobattery", "No Battery");
                sourceCol = UiOrange;
            }
            SetTextIfChanged(panel.GridValueText, ref panel.CacheGrid, sourceText, sourceCol);

            string scaleStr = pwrScale.ToString("F2", CultureInfo.InvariantCulture);
            SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, $"{scaleStr}×", pwrScale > 1.35f ? UiOrange : UiTextBright);

            float pct = state.NormalizedCharge;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = pct;
                panel.IntegrityBar.Color = GetIntegrityBarColor(state, status);
            }
            string hpLine = $"{(int)Math.Round(state.CurrentHp):N0} / {(int)Math.Round(state.MaxHp):N0} ({(int)Math.Round(pct * 100f)}%)";
            SetTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, hpLine, UiTextNormal);

            if (panel.DomeRadiusSlider != null)
            {
                if (!userDragging)
                {
                    panel.SuppressCallbacks = true;
                    try
                    {
                        if (Math.Abs(panel.DomeRadiusSlider.BarScrollValue - liveRadius) > 0.5f)
                        {
                            panel.DomeRadiusSlider.BarScrollValue = liveRadius;
                        }
                    }
                    finally
                    {
                        panel.SuppressCallbacks = false;
                    }
                }
                UpdateDomeRadiusTrackVisual(panel, liveRadius, minR, maxR);
            }

            string radInt = ((int)Math.Round(liveRadius)).ToString(CultureInfo.InvariantCulture);
            string coverageLine = GetLocWithVars(
                "shield.ui.domecoverage",
                "[radius]", radInt,
                "[scale]", scaleStr,
                $"Coverage: {radInt} px ({scaleStr}× power)");
            SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, coverageLine, state.IsOperational ? UiGreen : UiMutedWarm);
        }

        private static void RefreshPersonalStripPanel(DiegeticPanel panel, ShieldRuntimeState state)
        {
            double now = Timing.TotalTime;
            var status = state.GetStatusKind();

            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, state.IsEnabled);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = state.IsEnabled; }
            }

            float pct = state.NormalizedCharge;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = pct;
                panel.IntegrityBar.Color = GetIntegrityBarColor(state, status);
            }
            int hpInt = (int)Math.Round(state.CurrentHp);
            int maxHpInt = (int)Math.Round(state.MaxHp);
            int pctInt = (int)Math.Round(pct * 100f);
            if (hpInt != panel.CacheHpInt || maxHpInt != panel.CacheMaxHpInt || pctInt != panel.CachePctInt)
            {
                panel.CacheHpInt = hpInt;
                panel.CacheMaxHpInt = maxHpInt;
                panel.CachePctInt = pctInt;
                string hpLine = $"{hpInt} / {maxHpInt} ({pctInt}%)";
                SetTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, hpLine, UiTextBright);
            }

            float cellPct = GetContainedBatteryPct(panel.Item);
            int cellInt = cellPct >= 0f ? (int)Math.Round(cellPct) : -1;
            string statusShort = FormatShortPersonalStatus(state, status, out Color statusCol);

            switch (panel.Archetype)
            {
                case PanelArchetype.PersonalDirectional:
                {
                    bool aiming = ShieldControlDispatcher.IsCharacterAiming(Character.Controlled) || state.IsAimProjecting;
                    string dirStatus = statusShort;
                    Color dirCol = statusCol;
                    if (state.ShieldDef.AutoActivateOnAim &&
                        status == ShieldStatusKind.Online &&
                        !aiming)
                    {
                        dirStatus = GetLoc("shield.ui.holdrmb", "Hold RMB to aim");
                        dirCol = UiTextNormal;
                    }
                    int combinedKey = ((int)status << 12) | ((aiming ? 1 : 0) << 11) | (cellInt + 2);
                    if (combinedKey != panel.CacheCellPct)
                    {
                        panel.CacheCellPct = combinedKey;
                        string lblBattery = GetLoc("shield.ui.cell", "Battery");
                        string cellStr = cellInt >= 0 ? $"{lblBattery} {cellInt}%" : $"{lblBattery} --";
                        SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, $"{dirStatus} | {cellStr}", dirCol);
                    }
                    else if (panel.StatusValueText != null && panel.StatusValueText.TextColor != dirCol)
                    {
                        panel.StatusValueText.TextColor = dirCol;
                    }
                    break;
                }

                case PanelArchetype.PersonalHelios:
                {
                    int combinedKey = ((int)status << 12) | (cellInt + 2);
                    if (combinedKey != panel.CacheCellPct)
                    {
                        panel.CacheCellPct = combinedKey;
                        string lblBattery = GetLoc("shield.ui.cell", "Battery");
                        string cellStr = cellInt >= 0 ? $"{lblBattery} {cellInt}%" : $"{lblBattery} --";
                        SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, $"{statusShort} | {cellStr}", statusCol);
                    }
                    else if (panel.StatusValueText != null && panel.StatusValueText.TextColor != statusCol)
                    {
                        panel.StatusValueText.TextColor = statusCol;
                    }
                    break;
                }

                case PanelArchetype.PersonalVanguard:
                {
                    float maxPhase = Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
                    float phaseNorm = Math.Clamp(state.PhaseCharge / maxPhase, 0f, 1f);
                    if (panel.SecondaryBar != null)
                    {
                        panel.SecondaryBar.BarSize = phaseNorm;
                        panel.SecondaryBar.Color = state.PhaseCharge >= 35f ? UiViolet : new Color(138, 102, 174, 255);
                    }
                    int phasePctInt = (int)Math.Round(phaseNorm * 100f);
                    if (phasePctInt != panel.CachePhasePct)
                    {
                        panel.CachePhasePct = phasePctInt;
                        string phaseStr = $"{GetLoc("shield.ui.phasecharge", "Phase Charge")}: {phasePctInt}%";
                        SetTextIfChanged(panel.SecondaryValueText, ref panel.CacheSecondary, phaseStr, UiTextBright);
                    }

                    bool canDischarge = state.IsEnabled && state.HasPower && !state.IsEmpDisrupted && !state.IsInterferenceDisabled && state.PhaseCharge >= 35f;
                    if (panel.DischargeButton != null)
                    {
                        panel.DischargeButton.Enabled = canDischarge;
                        panel.DischargeButton.Selected = canDischarge;
                    }
                    bool useStatusFooter = status == ShieldStatusKind.NoBattery ||
                                           status == ShieldStatusKind.Interference ||
                                           status == ShieldStatusKind.EmpDisrupted;
                    Color vanguardFooterCol = useStatusFooter
                        ? statusCol
                        : (cellInt >= 0 && cellInt < 15 ? UiOrange : UiTextNormal);
                    int footerKey = ((int)status << 12) | (cellInt + 2);
                    if (footerKey != panel.CacheCellPct)
                    {
                        panel.CacheCellPct = footerKey;
                        string lblBattery = GetLoc("shield.ui.cell", "Battery");
                        string cellStr = cellInt >= 0 ? $"{lblBattery} {cellInt}%" : $"{lblBattery} --";
                        string vanguardFooter = useStatusFooter ? statusShort : cellStr;
                        SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, vanguardFooter, vanguardFooterCol);
                    }
                    else if (panel.StatusValueText != null && panel.StatusValueText.TextColor != vanguardFooterCol)
                    {
                        panel.StatusValueText.TextColor = vanguardFooterCol;
                    }
                    break;
                }
            }
        }

        // ---- Interactive Click / Drag Bearing Aiming on Submarine Diagram ----

        private static bool CanAimDiagram(DiegeticPanel panel)
        {
            return CanAimDiagram(panel, out _);
        }

        private static bool CanAimDiagram(DiegeticPanel panel, out ShieldRuntimeState? selectedTarget)
        {
            selectedTarget = null;
            if (panel.Archetype != PanelArchetype.SubConsole) { return false; }
            if (panel.SelectedTargetItemId == 0) { return true; }

            CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
            var selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out _);
            selectedTarget = selected;
            if (selected == null) { return true; }

            if (selected.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal) { return false; }
            if (selected.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { return selected.ShieldDef.SupportsSteering && !selected.FixedMode; }
            return selected.ShieldDef.SupportsFocusMode;
        }

        private static void UpdateDiagramInteraction(DiegeticPanel panel, GUICustomComponent comp)
        {
            double now = Timing.TotalTime;
            if (panel.IsDraggingAim && panel.LastDiagramUpdateTime > 0.0 && (now - panel.LastDiagramUpdateTime) > 0.25)
            {
                // Auto-cancel stale drag if the HUD was closed/suspended while mouse button was held
                panel.IsDraggingAim = false;
                panel.IsAimAtStop = false;
            }
            panel.LastDiagramUpdateTime = now;

            if (panel.Item == null || panel.Item.Removed || !panel.RootFrame.Visible)
            {
                panel.IsDraggingAim = false;
                panel.IsAimAtStop = false;
                return;
            }

            if (!CanAimDiagram(panel, out ShieldRuntimeState? selectedTarget))
            {
                panel.IsDraggingAim = false;
                panel.IsAimAtStop = false;
                return;
            }

            if (!panel.IsDraggingAim && now >= panel.AimLockUntil)
            {
                panel.IsAimAtStop = false;
            }

            bool isSelectedTurret = selectedTarget != null &&
                                    selectedTarget.ShieldDef.Category == ShieldCategory.SubmarineDirectional;
            Vector2 aimOrigin = isSelectedTurret && panel.HasSelectedPinUi
                ? panel.SelectedPinUi
                : (panel.AimOriginUi != Vector2.Zero ? panel.AimOriginUi : panel.DiagramCenterUi);
            if (aimOrigin == Vector2.Zero)
            {
                aimOrigin = comp.Rect.Center.ToVector2();
            }

            Vector2 mousePos = PlayerInput.MousePosition;

            if (!panel.IsDraggingAim)
            {
                if (PlayerInput.PrimaryMouseButtonDown() &&
                    GUI.MouseOn == comp &&
                    comp.Rect.Contains(mousePos))
                {
                    panel.IsDraggingAim = true;
                    panel.LastSentAimDeg = float.NaN;
                    ApplyDiagramAimFromMouse(panel, selectedTarget, aimOrigin, mousePos, isDragEnd: false);
                }
            }
            else
            {
                if (PlayerInput.PrimaryMouseButtonHeld())
                {
                    ApplyDiagramAimFromMouse(panel, selectedTarget, aimOrigin, mousePos, isDragEnd: false);
                }
                else
                {
                    ApplyDiagramAimFromMouse(panel, selectedTarget, aimOrigin, mousePos, isDragEnd: true);
                    panel.IsDraggingAim = false;
                }
            }
        }

        private static void ApplyDiagramAimFromMouse(
            DiegeticPanel panel,
            ShieldRuntimeState? selectedTarget,
            Vector2 aimOrigin,
            Vector2 mousePos,
            bool isDragEnd)
        {
            Vector2 delta = mousePos - aimOrigin;
            if (delta.LengthSquared() >= 16f)
            {
                float rawDeg = ShieldMath.ScreenDeltaToWorldBearingDeg(delta);
                if (selectedTarget != null &&
                    selectedTarget.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    SubmarineShieldManager.GetTurretMountLimits(
                        selectedTarget,
                        out float mountCenterDeg,
                        out float mountSweepDeg,
                        out _,
                        out _);
                    panel.LocalAimAngleDeg = ShieldMath.ClampTurretBearing(
                        rawDeg,
                        mountCenterDeg,
                        mountSweepDeg,
                        selectedTarget.ShieldDef.ArcWidthDegrees,
                        out bool wasClamped);
                    panel.IsAimAtStop = wasClamped;
                }
                else
                {
                    panel.LocalAimAngleDeg = rawDeg;
                    panel.IsAimAtStop = false;
                }
            }
            panel.AimLockUntil = Timing.TotalTime + 0.45;

            if (!isDragEnd && !float.IsNaN(panel.LastSentAimDeg) &&
                Math.Abs(ShieldMath.DeltaAngleDeg(panel.LocalAimAngleDeg, panel.LastSentAimDeg)) < 0.5f)
            {
                return;
            }

            panel.LastSentAimDeg = panel.LocalAimAngleDeg;
            ShieldClientNet.SendOrApplyControl(
                panel.Item,
                ShieldControlOp.SetFacingAngle,
                panel.LocalAimAngleDeg,
                isContinuousDrag: true,
                isDragEnd: isDragEnd,
                targetItemId: panel.SelectedTargetItemId);
        }

        // ---- Live Scissored MiniMap Tactical Overlay Drawing ----

        private static void DrawSubmarineDiagramOverlay(DiegeticPanel panel, SpriteBatch sb, GUICustomComponent comp)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            Rectangle clipRect = comp.Rect;
            if (clipRect.Width < 12 || clipRect.Height < 12) { return; }

            Submarine? sub = panel.Item.Submarine;
            if (sub == null || sub.Removed)
            {
                panel.DiagramCenterUi = clipRect.Center.ToVector2();
                panel.SelectedPinUi = Vector2.Zero;
                panel.HasSelectedPinUi = false;
                panel.AimOriginUi = panel.DiagramCenterUi;
                panel.IsAimAtStop = false;
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nosubshields", "No shields connected"), UiMutedWarm);
                return;
            }

            // Match vanilla MiniMap.CreateMiniMap / MiniMap.DrawHUDFront coordinate space
            Rectangle dockedBorders = sub.GetDockedBorders(allowDifferentTeam: false);
            dockedBorders.Location += sub.WorldPosition.ToPoint();
            RectangleF worldBorders = dockedBorders;
            RectangleF parentUiRect = panel.MiniMapFrame != null && panel.MiniMapFrame.Rect.Width > 8 && panel.MiniMapFrame.Rect.Height > 8
                ? (RectangleF)panel.MiniMapFrame.Rect
                : (RectangleF)(panel.MiniMapHost?.Rect ?? clipRect);

            // MiniMap.ScaleRectToUI returns coordinates relative to (0,0) -> ALWAYS add parentUiRect.Location
            float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            Vector2 envCenterUi;
            float uiRx;
            float uiRy;
            if (ShieldMath.TryGetSubmarineEnvelope(sub, padPx, out Vector2 envCenterWorld, out float worldRx, out float worldRy))
            {
                RectangleF envWorldRect = new RectangleF(
                    envCenterWorld.X - worldRx,
                    envCenterWorld.Y + worldRy,
                    worldRx * 2f,
                    worldRy * 2f);
                RectangleF envUiRect = MiniMap.ScaleRectToUI(envWorldRect, parentUiRect, worldBorders);
                envCenterUi = parentUiRect.Location + envUiRect.Center;
                uiRx = Math.Max(18f, envUiRect.Width * 0.5f);
                uiRy = Math.Max(14f, envUiRect.Height * 0.5f);
            }
            else
            {
                envCenterUi = parentUiRect.Center;
                uiRx = Math.Max(18f, parentUiRect.Width * 0.52f);
                uiRy = Math.Max(14f, parentUiRect.Height * 0.52f);
            }

            panel.DiagramCenterUi = envCenterUi;

            Rectangle prevScissor = sb.GraphicsDevice.ScissorRectangle;
            Rectangle effectiveScissor = (prevScissor.Width > 0 && prevScissor.Height > 0)
                ? Rectangle.Intersect(prevScissor, clipRect)
                : clipRect;

            if (effectiveScissor.Width <= 0 || effectiveScissor.Height <= 0) { return; }

            bool restarted = false;
            try
            {
                sb.End();
                sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                restarted = true;
                sb.GraphicsDevice.ScissorRectangle = effectiveScissor;

                double now = Timing.TotalTime;
                float uiScaleX = parentUiRect.Width / Math.Max(1f, worldBorders.Width);
                float uiScaleY = parentUiRect.Height / Math.Max(1f, worldBorders.Height);

                DrawDiagramGridCrosshair(sb, clipRect, envCenterUi);
                DrawConsoleFleetOverlay(panel, sb, sub, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, uiScaleX, uiScaleY, now, clipRect);
                DrawDiagramCaptions(panel, sb, clipRect, now);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldInterfaceHud diagram draw error: {ex.Message}");
            }
            finally
            {
                if (restarted)
                {
                    try { sb.End(); } catch { }
                    sb.GraphicsDevice.ScissorRectangle = prevScissor;
                    sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                }
            }
        }

        private static void DrawSanctuaryDomeSchematic(DiegeticPanel panel, SpriteBatch sb, GUICustomComponent comp)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            Rectangle clipRect = comp.Rect;
            if (clipRect.Width < 20 || clipRect.Height < 20) { return; }

            var state = ShieldStateStore.GetOrCreate(panel.Item);
            if (state == null) { return; }

            Rectangle prevScissor = sb.GraphicsDevice.ScissorRectangle;
            Rectangle effectiveScissor = (prevScissor.Width > 0 && prevScissor.Height > 0)
                ? Rectangle.Intersect(prevScissor, clipRect)
                : clipRect;
            if (effectiveScissor.Width <= 0 || effectiveScissor.Height <= 0) { return; }

            bool restarted = false;
            try
            {
                sb.End();
                sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                restarted = true;
                sb.GraphicsDevice.ScissorRectangle = effectiveScissor;

                double now = Timing.TotalTime;
                float minR = state.ShieldDef.MinRadiusPx > 1f ? state.ShieldDef.MinRadiusPx : 100f;
                float maxR = state.ShieldDef.MaxRadiusPx > minR ? state.ShieldDef.MaxRadiusPx : 280f;
                bool userDragging = panel.DomeRadiusSlider != null &&
                                    (ReferenceEquals(GUIScrollBar.DraggingBar, panel.DomeRadiusSlider) || now < panel.SliderLockUntil);
                float curR = Math.Clamp(userDragging ? panel.LocalDomeRadiusPx : state.DomeRadiusPx, minR, maxR);
                float pwrScale = ShieldMath.ComputeDomeRadiusPowerScale(curR);

                var font = GUIStyle.SmallFont;
                float captionReserve = font != null ? font.MeasureString("Ag").Y + 14f : 26f;

                Vector2 center = new Vector2(clipRect.Center.X, clipRect.Top + (clipRect.Height - captionReserve) * 0.5f);
                float maxPreviewR = Math.Max(18f, Math.Min(clipRect.Width - 24f, clipRect.Height - captionReserve - 20f) * 0.46f);
                float minPreviewR = maxPreviewR * (minR / maxR);
                float curPreviewR = maxPreviewR * (curR / maxR);

                DrawDiagramGridCrosshair(sb, clipRect, center);
                DrawUiEllipseOutline(sb, center, maxPreviewR, maxPreviewR, 44, UiMutedWarm * 0.35f, 1.2f, dashed: true);
                DrawUiEllipseOutline(sb, center, minPreviewR, minPreviewR, 32, UiMutedWarm * 0.22f, 1.0f, dashed: true);

                var status = state.GetStatusKind();
                Color domeCol = status switch
                {
                    ShieldStatusKind.Off => UiMutedWarm,
                    ShieldStatusKind.NoBattery => UiOrange,
                    ShieldStatusKind.LowVoltage => UiOrange,
                    ShieldStatusKind.Collapsed => UiRed,
                    ShieldStatusKind.EmpDisrupted => UiViolet,
                    _ => UiGreen
                };
                float ringAlpha = state.IsOperational ? 0.92f : (state.IsEnabled ? 0.55f : 0.35f);

                DrawUiEllipticalArcBand(sb, center, Math.Max(4f, curPreviewR - 9f), Math.Max(4f, curPreviewR - 9f), curPreviewR, curPreviewR, 90f, 360f, 40, domeCol * (ringAlpha * 0.22f), 0.025f);
                DrawUiEllipseOutline(sb, center, curPreviewR + 1.5f, curPreviewR + 1.5f, 44, domeCol * (ringAlpha * 0.28f), 5.0f, dashed: false);
                DrawUiEllipseOutline(sb, center, curPreviewR, curPreviewR, 44, domeCol * ringAlpha, 2.2f, dashed: !state.IsEnabled);

                if (state.IsOperational)
                {
                    float pulseT = (float)((now * 0.55) % 1.0);
                    float pulseR = curPreviewR * (0.24f + 0.76f * pulseT);
                    DrawUiEllipseOutline(sb, center, pulseR, pulseR, 36, domeCol * ((1f - pulseT) * 0.55f), 1.6f, dashed: false);
                }

                DrawGlowDot(sb, center, 7.5f, domeCol * (state.IsEnabled ? 0.95f : 0.45f));

                if (font != null)
                {
                    int inset = Math.Max(10, GUI.IntScale(10f));
                    string radTxt = $"{GetLoc("shield.ui.radius", "Radius")}: {(int)Math.Round(curR)} px";
                    Vector2 radSz = font.MeasureString(radTxt);
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Left + inset, clipRect.Bottom - radSz.Y - inset),
                        radTxt,
                        UiTextNormal,
                        backgroundColor: Color.Black * 0.75f,
                        backgroundPadding: 4,
                        font: font);

                    string pwrTxt = $"{GetLoc("shield.ui.domepower", "Power Draw")}: {pwrScale.ToString("F2", CultureInfo.InvariantCulture)}×";
                    Vector2 pwrSz = font.MeasureString(pwrTxt);
                    if (clipRect.Width > radSz.X + pwrSz.X + inset * 2 + 12f)
                    {
                        GUI.DrawString(
                            sb,
                            new Vector2(clipRect.Right - pwrSz.X - inset, clipRect.Bottom - pwrSz.Y - inset),
                            pwrTxt,
                            pwrScale > 1.35f ? UiOrange : UiTextNormal,
                            backgroundColor: Color.Black * 0.75f,
                            backgroundPadding: 4,
                            font: font);
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldInterfaceHud dome schematic draw error: {ex.Message}");
            }
            finally
            {
                if (restarted)
                {
                    try { sb.End(); } catch { }
                    sb.GraphicsDevice.ScissorRectangle = prevScissor;
                    sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                }
            }
        }

        private static void DrawDiagramGridCrosshair(SpriteBatch sb, Rectangle clipRect, Vector2 center)
        {
            Color gridCol = new Color(90, 145, 165, 34);
            GUI.DrawLine(sb, new Vector2(clipRect.Left + 4, center.Y), new Vector2(clipRect.Right - 4, center.Y), gridCol, width: 1f);
            GUI.DrawLine(sb, new Vector2(center.X, clipRect.Top + 4), new Vector2(center.X, clipRect.Bottom - 4), gridCol, width: 1f);
        }

        private static void DrawConsoleFleetOverlay(
            DiegeticPanel panel,
            SpriteBatch sb,
            Submarine sub,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            Vector2 envCenterUi,
            float uiRx,
            float uiRy,
            float uiScaleX,
            float uiScaleY,
            double now,
            Rectangle clipRect)
        {
            panel.HasSelectedPinUi = false;
            panel.SelectedPinUi = Vector2.Zero;
            panel.AimOriginUi = envCenterUi;

            CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
            int drawnCount = ValidTargetScratch.Count;
            if (drawnCount == 0)
            {
                panel.IsAimAtStop = false;
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nosubshields", "No shields connected"), UiMutedWarm);
                return;
            }

            float uiAvgScale = (uiScaleX + uiScaleY) * 0.5f;
            float maxClipR = Math.Max(clipRect.Width, clipRect.Height) * 1.5f;
            ushort selectedId = panel.SelectedTargetItemId;
            ShieldRuntimeState? selectedState = null;
            float selectedLocalRxUi = uiRx;
            float selectedLocalRyUi = uiRy;
            bool hasAnyBreachSeal = false;
            bool isAimPreviewActive = panel.IsDraggingAim || now < panel.AimLockUntil;
            float? dragAngle = isAimPreviewActive
                ? panel.LocalAimAngleDeg
                : (float?)null;

            // Pass 1: Draw cores, turret-anchored directional emitters, and breach-seal coverage rings
            // (dim non-selected units when focusing a single target)
            for (int i = 0; i < drawnCount; i++)
            {
                var st = ValidTargetScratch[i];
                bool isSelected = selectedId != 0 && st.Item.ID == selectedId;
                if (isSelected) { selectedState = st; }
                float alphaScale = (selectedId == 0 || isSelected) ? 1.0f : 0.28f;
                float? unitAngleOverride = (selectedId == 0 || isSelected) ? dragAngle : null;

                if (st.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
                {
                    hasAnyBreachSeal = true;
                    if (isSelected && st.Item != null && !st.Item.Removed)
                    {
                        panel.SelectedPinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                        panel.HasSelectedPinUi = true;
                    }
                    DrawBreachSealCoverageRingOnDiagram(sb, st, parentUiRect, worldBorders, uiAvgScale, alphaScale, highlightPin: isSelected);
                }
                else if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    if (st.Item == null || st.Item.Removed) { continue; }
                    Vector2 pinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                    SubmarineShieldManager.GetTurretMountLimits(
                        st,
                        out float mountCenterDeg,
                        out float mountSweepDeg,
                        out float effectiveArcDeg,
                        out float localRadiusPx);

                    float localRxUi = Math.Clamp(localRadiusPx * uiScaleX, 14f, maxClipR);
                    float localRyUi = Math.Clamp(localRadiusPx * uiScaleY, 14f, maxClipR);

                    if (isSelected)
                    {
                        panel.SelectedPinUi = pinUi;
                        panel.HasSelectedPinUi = true;
                        panel.AimOriginUi = pinUi;
                        selectedLocalRxUi = localRxUi;
                        selectedLocalRyUi = localRyUi;
                    }

                    // Do not live-preview drag rotation on fixed barriers or Fixed-Lock turrets; steerable turrets clamp individually
                    float? turretAngleOverride = (st.ShieldDef.SupportsSteering && !st.FixedMode && (selectedId == 0 || isSelected)) ? dragAngle : null;
                    DrawDirectionalOverlayOnDiagram(
                        sb,
                        st,
                        pinUi,
                        localRxUi,
                        localRyUi,
                        mountCenterDeg,
                        mountSweepDeg,
                        effectiveArcDeg,
                        now,
                        turretAngleOverride,
                        alphaScale,
                        highlightPin: isSelected,
                        showSubtleSweep: selectedId == 0);
                    DrawRecentHitTick(sb, st, pinUi, localRxUi, localRyUi, now, alphaScale);
                }
                else
                {
                    DrawCoreOverlayOnDiagram(sb, st, envCenterUi, uiRx, uiRy, now, unitAngleOverride, alphaScale);
                    if (isSelected && st.Item != null && !st.Item.Removed)
                    {
                        Vector2 corePin = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                        panel.SelectedPinUi = corePin;
                        panel.HasSelectedPinUi = true;
                        DrawSelectedUnitReticle(sb, corePin, now);
                    }
                    DrawRecentHitTick(sb, st, envCenterUi, uiRx, uiRy, now, alphaScale);
                }
            }

            if (selectedState == null || selectedState.ShieldDef.Category != ShieldCategory.SubmarineDirectional || !selectedState.ShieldDef.SupportsSteering)
            {
                panel.IsAimAtStop = false;
            }

            // Pass 2: Draw open exterior breach markers ONCE across all linked breach seals so sealed gaps aren't overdrawn red
            if (hasAnyBreachSeal)
            {
                DrawConsoleBreachGapMarkers(sb, sub, ValidTargetScratch, parentUiRect, worldBorders, now);
            }

            // Show live dashed aim vector when dragging OR when a steerable/focused single unit is selected
            bool selectedIsTurret = selectedState != null && selectedState.ShieldDef.Category == ShieldCategory.SubmarineDirectional;
            if (selectedIsTurret)
            {
                if (selectedState!.ShieldDef.SupportsSteering && !selectedState.FixedMode)
                {
                    Vector2 origin = panel.HasSelectedPinUi ? panel.SelectedPinUi : envCenterUi;
                    if (isAimPreviewActive)
                    {
                        float aimDeg = panel.LocalAimAngleDeg;
                        float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(selectedLocalRxUi, selectedLocalRyUi, aimDeg) + 10f;
                        Color aimVecCol = panel.IsAimAtStop ? (UiOrange * 0.95f) : (UiBlue * 0.90f);
                        DrawDashedAimVector(sb, origin, aimDeg, aimR, aimVecCol);
                    }
                    else
                    {
                        float aimDeg = selectedState.FacingAngleDeg;
                        float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(selectedLocalRxUi, selectedLocalRyUi, aimDeg) + 8f;
                        DrawDashedAimVector(sb, origin, aimDeg, aimR, UiBlue * 0.55f);
                    }
                }
            }
            else if (isAimPreviewActive)
            {
                float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, panel.LocalAimAngleDeg) + 12f;
                DrawDashedAimVector(sb, envCenterUi, panel.LocalAimAngleDeg, aimR, UiBlue * 0.90f);
            }
            else if (selectedState != null && selectedState.ShieldDef.SupportsFocusMode && selectedState.FocusMode)
            {
                float aimDeg = selectedState.FacingAngleDeg;
                float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, aimDeg) + 10f;
                DrawDashedAimVector(sb, envCenterUi, aimDeg, aimR, UiBlue * 0.55f);
            }
        }

        private static void DrawSelectedUnitReticle(SpriteBatch sb, Vector2 pinUi, double now)
        {
            float pulse = 0.65f + 0.35f * (0.5f + 0.5f * (float)Math.Sin(now * 6.0));
            float r = 9.5f + pulse * 2.5f;
            DrawUiEllipseOutline(sb, pinUi, r, r, 20, UiTextBright * (0.75f + 0.25f * pulse), 1.8f, dashed: false);
        }

        private static void DrawCoreOverlayOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 centerUi,
            float uiRx,
            float uiRy,
            double now,
            float? overrideAngleDeg,
            float alphaScale = 1.0f)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float baseAlpha);
            float alpha = baseAlpha * alphaScale;
            bool isFocused = state.FocusMode && state.ShieldDef.SupportsFocusMode;

            if (!state.IsEnabled)
            {
                DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 40, UiMutedWarm * (0.25f * alphaScale), 1.2f, dashed: true);
                return;
            }

            if (isFocused)
            {
                // Faint 360° reference shell showing flanks are exposed
                DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 40, col * (alpha * 0.22f), 1.0f, dashed: true);

                float facingDeg = ShieldMath.NormalizeAngleDeg(overrideAngleDeg ?? state.FacingAngleDeg);
                float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);

                float outerRx = uiRx + 2.5f;
                float outerRy = uiRy + 2.5f;
                float innerRx = Math.Max(8f, uiRx - 10f);
                float innerRy = Math.Max(6f, uiRy - 10f);

                DrawUiEllipticalArcBand(sb, centerUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 28, col * (alpha * 0.26f), 0.02f);
                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(2.5f, arcDeg * state.NormalizedCharge);
                    DrawUiEllipticalArcBand(sb, centerUi, innerRx, innerRy, outerRx, outerRy, facingDeg, fillDeg, 28, col * (alpha * 0.86f), 0.015f);
                }

                DrawUiEllipticalArcOutline(sb, centerUi, outerRx, outerRy, facingDeg, arcDeg, 28, UiTextBright * (alpha * 0.90f), 2.4f);
                DrawUiEllipticalSectorEndTicks(sb, centerUi, innerRx - 2f, innerRy - 2f, outerRx + 4f, outerRy + 4f, facingDeg, arcDeg, col * alpha);
            }
            else
            {
                if (!state.IsOperational)
                {
                    float blink = (0.22f + 0.30f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0))) * alphaScale;
                    DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 44, col * blink, 2.0f, dashed: true);
                    return;
                }

                DrawUiEllipseOutline(sb, centerUi, uiRx + 2f, uiRy + 2f, 44, col * (alpha * 0.26f), 6.0f, dashed: false);
                DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 44, col * (alpha * 0.88f), 2.2f, dashed: false);
            }
        }

        private static void DrawDirectionalOverlayOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 pinUi,
            float localRxUi,
            float localRyUi,
            float mountCenterDeg,
            float mountSweepDeg,
            float effectiveArcDeg,
            double now,
            float? overrideAngleDeg,
            float alphaScale = 1.0f,
            bool highlightPin = false,
            bool showSubtleSweep = false)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float baseAlpha);
            float alpha = baseAlpha * alphaScale;

            float outerRx = localRxUi;
            float outerRy = localRyUi;
            float bandDepth = Math.Clamp(Math.Min(outerRx, outerRy) * 0.22f, 5.5f, 11f);
            float innerRx = Math.Max(6f, outerRx - bandDepth);
            float innerRy = Math.Max(6f, outerRy - bandDepth);

            // 1) Dotted legal traversal sweep cone & mechanical stop spokes (steerable turrets only)
            bool isSteerable = state.ShieldDef.SupportsSteering;
            if (isSteerable && (highlightPin || showSubtleSweep))
            {
                float sweepAlpha = highlightPin
                    ? (state.FixedMode ? 0.16f : 0.42f)
                    : (state.FixedMode ? 0.07f : 0.14f);
                Color sweepCol = UiMutedWarm * sweepAlpha;

                if (mountSweepDeg >= 359.5f)
                {
                    DrawUiEllipseOutline(sb, pinUi, outerRx, outerRy, 40, sweepCol, highlightPin ? 1.2f : 1.0f, dashed: true);
                }
                else
                {
                    DrawUiEllipticalArcDashed(
                        sb,
                        pinUi,
                        outerRx,
                        outerRy,
                        mountCenterDeg,
                        mountSweepDeg,
                        sweepCol,
                        highlightPin ? 1.3f : 1.0f);

                    if (highlightPin)
                    {
                        float halfSweep = mountSweepDeg * 0.5f;
                        float minSweepDeg = mountCenterDeg - halfSweep;
                        float maxSweepDeg = mountCenterDeg + halfSweep;
                        Color spokeCol = UiMutedWarm * (sweepAlpha * 0.90f);

                        Vector2 minOuter = SampleUiEllipsePoint(pinUi, outerRx, outerRy, minSweepDeg);
                        Vector2 maxOuter = SampleUiEllipsePoint(pinUi, outerRx, outerRy, maxSweepDeg);
                        DrawDashedSegment(sb, pinUi, minOuter, startSkipPx: 8f, dashLen: 5f, gapLen: 4f, spokeCol, thickness: 1.2f);
                        DrawDashedSegment(sb, pinUi, maxOuter, startSkipPx: 8f, dashLen: 5f, gapLen: 4f, spokeCol, thickness: 1.2f);

                        Vector2 minTip = SampleUiEllipsePoint(pinUi, outerRx + 4f, outerRy + 4f, minSweepDeg);
                        Vector2 maxTip = SampleUiEllipsePoint(pinUi, outerRx + 4f, outerRy + 4f, maxSweepDeg);
                        GUI.DrawLine(sb, minOuter, minTip, sweepCol, width: 1.6f);
                        GUI.DrawLine(sb, maxOuter, maxTip, sweepCol, width: 1.6f);
                    }
                }
            }

            // 2) Turret-anchored coverage arc (fixed barriers stay locked on mountCenterDeg; steerable turrets clamp live during drag)
            float facingDeg = !isSteerable
                ? ShieldMath.NormalizeAngleDeg(mountCenterDeg)
                : (overrideAngleDeg.HasValue
                    ? ShieldMath.ClampTurretBearing(
                        overrideAngleDeg.Value,
                        mountCenterDeg,
                        mountSweepDeg,
                        state.ShieldDef.ArcWidthDegrees,
                        out _)
                    : ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg));
            float arcDeg = Math.Clamp(effectiveArcDeg, 5f, 359f);

            if (!state.IsEnabled)
            {
                DrawUiEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 24, UiMutedWarm * (0.18f * alphaScale), 0.025f);
                if (highlightPin)
                {
                    DrawUiEllipticalArcOutline(sb, pinUi, outerRx, outerRy, facingDeg, arcDeg, 24, UiTextBright * 0.50f, 1.5f);
                }
            }
            else
            {
                DrawUiEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 24, col * (alpha * 0.25f), 0.022f);

                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(4f, arcDeg * state.NormalizedCharge);
                    DrawUiEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, facingDeg, fillDeg, 24, col * (alpha * 0.85f), 0.016f);
                }

                DrawUiEllipticalArcOutline(sb, pinUi, outerRx, outerRy, facingDeg, arcDeg, 24, (highlightPin ? UiTextBright : col) * (alpha * 0.92f), highlightPin ? 2.2f : 1.8f);
                DrawUiEllipticalSectorEndTicks(sb, pinUi, innerRx - 1.5f, innerRy - 1.5f, outerRx + 3.5f, outerRy + 3.5f, facingDeg, arcDeg, col * alpha);
            }

            // 3) Draw emitter mount pin and selection reticle cleanly on top
            DrawGlowDot(sb, pinUi, highlightPin ? 7.5f : 6.5f, col * ((state.IsEnabled ? 0.90f : 0.40f) * alphaScale));
            if (highlightPin)
            {
                DrawSelectedUnitReticle(sb, pinUi, now);
            }
        }

        private static void DrawBreachSealCoverageRingOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            float uiAvgScale,
            float alphaScale = 1.0f,
            bool highlightPin = false)
        {
            if (state.Item == null || state.Item.Removed) { return; }

            Vector2 emitterUi = parentUiRect.Location + MiniMap.ScaleRectToUI(state.Item, parentUiRect, worldBorders).Center;
            float radiusWorld = state.ShieldDef.RadiusPx > 1f
                ? state.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
            float radiusUi = Math.Clamp(radiusWorld * uiAvgScale, 12f, 160f);

            Color sealCol = state.IsOperational ? UiGreen : (state.IsEnabled ? UiOrange : UiMutedWarm);
            float ringAlpha = (state.IsOperational ? 0.72f : 0.30f) * alphaScale;

            DrawGlowDot(sb, emitterUi, highlightPin ? 8f : 7f, sealCol * ((state.IsEnabled ? 0.95f : 0.40f) * alphaScale));
            if (highlightPin)
            {
                DrawSelectedUnitReticle(sb, emitterUi, Timing.TotalTime);
            }
            DrawUiEllipseOutline(sb, emitterUi, radiusUi, radiusUi, 36, sealCol * ringAlpha, highlightPin ? 2.2f : 1.8f, dashed: false);
            float innerRingR = Math.Max(4f, radiusUi - 3f);
            DrawUiEllipseOutline(sb, emitterUi, innerRingR, innerRingR, 36, sealCol * (ringAlpha * 0.28f), 4.0f, dashed: false);
        }

        private static void DrawConsoleBreachGapMarkers(
            SpriteBatch sb,
            Submarine sub,
            List<ShieldRuntimeState> targets,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            double now)
        {
            var gaps = Gap.GapList;
            if (gaps == null) { return; }

            float pulse = 0.55f + 0.45f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));

            for (int i = 0; i < gaps.Count; i++)
            {
                var gap = gaps[i];
                if (gap == null || gap.Removed || gap.Submarine != sub) { continue; }
                if (gap.IsRoomToRoom || gap.ConnectedDoor != null || gap.IsHidden || gap.Open <= 0.05f) { continue; }

                bool sealedByAny = false;
                Vector2 gapWorld = gap.WorldPosition;
                for (int s = 0; s < targets.Count; s++)
                {
                    var st = targets[s];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineBreachSeal) { continue; }
                    float r = st.ShieldDef.RadiusPx > 1f ? st.ShieldDef.RadiusPx : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
                    if (Vector2.DistanceSquared(st.Item.WorldPosition, gapWorld) <= r * r)
                    {
                        sealedByAny = true;
                        break;
                    }
                }

                Vector2 gapUi = parentUiRect.Location + MiniMap.ScaleRectToUI(gap, parentUiRect, worldBorders).Center;
                Color gapCol = sealedByAny ? UiGreen : UiRed;
                DrawGlowDot(sb, gapUi, 6.5f + pulse * 3f, gapCol * pulse);
                float markerR = 6f + pulse * 4f;
                DrawUiEllipseOutline(sb, gapUi, markerR, markerR, 16, gapCol * (0.85f * pulse), 1.6f, dashed: false);
            }
        }

        private static void DrawRecentHitTick(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 centerUi,
            float uiRx,
            float uiRy,
            double now,
            float alphaScale = 1.0f)
        {
            double age = now - state.LastHitTime;
            if (age < 0.0 || age > HitTickFadeDurationSec) { return; }

            float fade = 1f - (float)(age / HitTickFadeDurationSec);
            float alpha = fade * fade * alphaScale;
            float angleDeg = ShieldMath.NormalizeAngleDeg(state.LastImpactAngleDeg);
            float radDraw = -angleDeg * ShieldMath.DegToRad;
            Vector2 dir = new Vector2((float)Math.Cos(radDraw), (float)Math.Sin(radDraw));
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, angleDeg);

            Vector2 pInner = centerUi + dir * Math.Max(4f, r - 6f);
            Vector2 pOuter = centerUi + dir * (r + 12f);
            GUI.DrawLine(sb, pInner, pOuter, UiRed * alpha, width: 3.0f);
            DrawGlowDot(sb, centerUi + dir * (r + 3f), 7f * (0.6f + 0.4f * fade), UiRed * alpha);
        }

        private static void DrawDiagramCaptions(DiegeticPanel panel, SpriteBatch sb, Rectangle clipRect, double now)
        {
            var font = GUIStyle.SmallFont;
            if (font == null) { return; }

            int inset = Math.Max(10, GUI.IntScale(10f));

            if (CanAimDiagram(panel))
            {
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(panel.LocalAimAngleDeg))) % 360;
                string aimTxt = $"{GetLoc("shield.ui.bearing", "Bearing")}: {deg:D3}°";
                Vector2 aimSz = font.MeasureString(aimTxt);
                Color aimCaptionCol = (panel.IsAimAtStop && (panel.IsDraggingAim || now < panel.AimLockUntil))
                    ? UiOrange
                    : UiTextNormal;
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - aimSz.Y - inset),
                    aimTxt,
                    aimCaptionCol,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);

                string hint = GetLoc("shield.ui.clickdragaim", "Click or drag diagram to aim");
                Vector2 hintSz = font.MeasureString(hint);
                if (clipRect.Width > aimSz.X + hintSz.X + inset * 2 + 12f)
                {
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Right - hintSz.X - inset, clipRect.Bottom - hintSz.Y - inset),
                        hint,
                        UiMutedWarm,
                        backgroundColor: Color.Black * 0.75f,
                        backgroundPadding: 4,
                        font: font);
                }
            }
            else if (panel.SelectedUnitIsFixedBarrier)
            {
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(panel.FixedBarrierBearingDeg))) % 360;
                string fixedTxt = $"{GetLoc("shield.ui.fixedbarrier", "Fixed Barrier")} · {deg:D3}°";
                Vector2 fixedSz = font.MeasureString(fixedTxt);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - fixedSz.Y - inset),
                    fixedTxt,
                    UiBlue,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);
            }
            else if (panel.LeftSwitchIsFixedMode)
            {
                string lockTxt = GetLoc("shield.ui.fixedlock", "Fixed Lock");
                Vector2 lockSz = font.MeasureString(lockTxt);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - lockSz.Y - inset),
                    lockTxt,
                    UiOrange,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);
            }
        }

        private static void DrawCenteredDiagramNote(SpriteBatch sb, Rectangle rect, string text, Color color)
        {
            var font = GUIStyle.Font ?? GUIStyle.SmallFont;
            if (font == null || string.IsNullOrEmpty(text)) { return; }
            Vector2 sz = font.MeasureString(text);
            Vector2 pos = rect.Center.ToVector2() - sz * 0.5f;
            GUI.DrawString(sb, pos, text, color, backgroundColor: Color.Black * 0.75f, backgroundPadding: 4, font: font);
        }

        private static void DrawDashedAimVector(SpriteBatch sb, Vector2 origin, float worldAngleDeg, float length, Color color)
        {
            float radDraw = -ShieldMath.NormalizeAngleDeg(worldAngleDeg) * ShieldMath.DegToRad;
            Vector2 dir = new Vector2((float)Math.Cos(radDraw), (float)Math.Sin(radDraw));

            const float dashLen = 7f;
            const float gapLen = 5f;
            float dist = 6f;
            while (dist < length)
            {
                float end = Math.Min(length, dist + dashLen);
                GUI.DrawLine(sb, origin + dir * dist, origin + dir * end, color, width: 1.6f);
                dist += dashLen + gapLen;
            }

            Vector2 tip = origin + dir * length;
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            GUI.DrawLine(sb, tip, tip - dir * 6f + perp * 4f, color, width: 1.8f);
            GUI.DrawLine(sb, tip, tip - dir * 6f - perp * 4f, color, width: 1.8f);
        }

        private static void DrawUiEllipseOutline(
            SpriteBatch sb,
            Vector2 center,
            float rx,
            float ry,
            int segments,
            Color color,
            float thickness,
            bool dashed)
        {
            float step = MathHelper.TwoPi / segments;
            Vector2 prev = new Vector2(center.X + rx, center.Y);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * step;
                Vector2 next = new Vector2(center.X + (float)Math.Cos(a) * rx, center.Y + (float)Math.Sin(a) * ry);
                if (!dashed || (i & 1) == 0)
                {
                    GUI.DrawLine(sb, prev, next, color, width: thickness);
                }
                prev = next;
            }
        }

        private static Vector2 SampleUiEllipsePoint(Vector2 center, float rx, float ry, float worldBearingDeg)
        {
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(rx, ry, worldBearingDeg);
            float drawRad = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
            return new Vector2(center.X + MathF.Cos(drawRad) * r, center.Y + MathF.Sin(drawRad) * r);
        }

        private static void DrawUiEllipticalArcBand(
            SpriteBatch sb,
            Vector2 center,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float depth)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, MaxDiagramArcSegments);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under GameMain.ScissorTestEnable / CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            Vector2 out0 = SampleUiEllipsePoint(center, outerRx, outerRy, startDeg);
            Vector2 in0 = SampleUiEllipsePoint(center, innerRx, innerRy, startDeg);

            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                Vector2 out1 = SampleUiEllipsePoint(center, outerRx, outerRy, nextDeg);
                Vector2 in1 = SampleUiEllipsePoint(center, innerRx, innerRy, nextDeg);

                int q = i * 4;
                DiagramArcVerts[q + 0] = new VertexPositionColorTexture(new Vector3(out0.X, out0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                DiagramArcVerts[q + 1] = new VertexPositionColorTexture(new Vector3(out1.X, out1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                DiagramArcVerts[q + 2] = new VertexPositionColorTexture(new Vector3(in0.X, in0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                DiagramArcVerts[q + 3] = new VertexPositionColorTexture(new Vector3(in1.X, in1.Y, 0f), color, new Vector2(0.5f, 0.5f));

                out0 = out1;
                in0 = in1;
            }

            sb.Draw(tex, DiagramArcVerts, depth, segs);
        }

        private static void DrawUiEllipticalArcOutline(
            SpriteBatch sb,
            Vector2 center,
            float rx,
            float ry,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;
            Vector2 prev = SampleUiEllipsePoint(center, rx, ry, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 next = SampleUiEllipsePoint(center, rx, ry, startDeg + i * stepDeg);
                GUI.DrawLine(sb, prev, next, color, width: thickness);
                prev = next;
            }
        }

        private static void DrawUiEllipticalArcDashed(
            SpriteBatch sb,
            Vector2 center,
            float rx,
            float ry,
            float centerDegWorld,
            float sweepDeg,
            Color color,
            float thickness)
        {
            if (sweepDeg <= 0.5f) { return; }
            float avgR = (rx + ry) * 0.5f;
            float arcLenPx = avgR * sweepDeg * ShieldMath.DegToRad;
            int segs = Math.Clamp((int)MathF.Round(arcLenPx / 5.0f), 11, 95);
            if ((segs & 1) == 0) { segs++; }

            float startDeg = centerDegWorld - sweepDeg * 0.5f;
            float stepDeg = sweepDeg / segs;
            Vector2 prev = SampleUiEllipsePoint(center, rx, ry, startDeg);
            for (int i = 1; i <= segs; i++)
            {
                Vector2 next = SampleUiEllipsePoint(center, rx, ry, startDeg + i * stepDeg);
                if ((i & 1) == 1)
                {
                    GUI.DrawLine(sb, prev, next, color, width: thickness);
                }
                prev = next;
            }
        }

        private static void DrawDashedSegment(
            SpriteBatch sb,
            Vector2 start,
            Vector2 end,
            float startSkipPx,
            float dashLen,
            float gapLen,
            Color color,
            float thickness)
        {
            Vector2 delta = end - start;
            float totalLen = delta.Length();
            if (totalLen <= startSkipPx + 1f) { return; }

            Vector2 dir = delta / totalLen;
            float dist = startSkipPx;
            while (dist < totalLen)
            {
                float segEnd = Math.Min(totalLen, dist + dashLen);
                GUI.DrawLine(sb, start + dir * dist, start + dir * segEnd, color, width: thickness);
                dist += dashLen + gapLen;
            }
        }

        private static void DrawUiEllipticalSectorEndTicks(
            SpriteBatch sb,
            Vector2 center,
            float innerRx,
            float innerRy,
            float outerRx,
            float outerRy,
            float facingDegWorld,
            float arcWidthDeg,
            Color color)
        {
            float leftDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float rightDeg = facingDegWorld - arcWidthDeg * 0.5f;

            GUI.DrawLine(
                sb,
                SampleUiEllipsePoint(center, Math.Max(4f, innerRx), Math.Max(4f, innerRy), leftDeg),
                SampleUiEllipsePoint(center, outerRx, outerRy, leftDeg),
                color,
                width: 1.6f);
            GUI.DrawLine(
                sb,
                SampleUiEllipsePoint(center, Math.Max(4f, innerRx), Math.Max(4f, innerRy), rightDeg),
                SampleUiEllipsePoint(center, outerRx, outerRy, rightDeg),
                color,
                width: 1.6f);

            Vector2 midStart = SampleUiEllipsePoint(center, outerRx, outerRy, facingDegWorld);
            Vector2 midEnd = SampleUiEllipsePoint(center, outerRx + 4.5f, outerRy + 4.5f, facingDegWorld);
            GUI.DrawLine(sb, midStart, midEnd, color, width: 2.0f);
        }

        private static void DrawGlowDot(SpriteBatch sb, Vector2 pos, float radius, Color color)
        {
            var uiSprite = GUIStyle.UIGlowSolidCircular?.Value;
            if (uiSprite?.Sprite != null)
            {
                float diameter = radius * 2.2f;
                float scale = diameter / Math.Max(1f, uiSprite.Sprite.size.X);
                uiSprite.Sprite.Draw(sb, pos, color, uiSprite.Sprite.Origin, 0f, scale);
            }
            else
            {
                DrawUiEllipseOutline(sb, pos, radius, radius, 12, color, 2.0f, dashed: false);
            }
        }

        private static bool IsDirectionalShieldStowedInBag(Item item)
        {
            if (item == null || item.Removed) { return false; }
            if (item.ParentInventory is not CharacterInventory charInv) { return false; }
            return ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.Bag), item) &&
                   !ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.LeftHand), item) &&
                   !ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.RightHand), item) &&
                   !ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic), item) &&
                   !ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), item);
        }

        // ---- Control Toggle & Slider Sync Helpers ----

        private static void HandleLeftConsoleSwitchClick(DiegeticPanel panel)
        {
            if (panel.SelectedUnitIsFixedBarrier) { return; }
            if (panel.LeftSwitchIsFixedMode)
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFixedMode, ref panel.FixedLockUntil);
            }
            else
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil);
            }
        }

        private static void ToggleConsoleOrShieldFlag(DiegeticPanel panel, ShieldControlOp op, ref double lockUntil)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            double now = Timing.TotalTime;
            bool currentVal;
            if (now < lockUntil && TryGetOptimisticButtonState(panel, op, out bool optimisticVal))
            {
                // During the MP round-trip guard window, toggle from the optimistic UI button state so rapid double-clicks work
                currentVal = optimisticVal;
            }
            else
            {
                currentVal = ReadCurrentToggleState(panel, op);
            }

            bool nextVal = !currentVal;
            lockUntil = now + SwitchPostClickGuardSec;

            ApplyOptimisticToggleVisual(panel, op, nextVal);

            ushort targetId = panel.Archetype == PanelArchetype.SubConsole ? panel.SelectedTargetItemId : (ushort)0;
            ShieldClientNet.SendOrApplyControl(
                panel.Item,
                op,
                nextVal ? 1f : 0f,
                isContinuousDrag: false,
                isDragEnd: false,
                targetItemId: targetId);
        }

        private static bool TryGetOptimisticButtonState(DiegeticPanel panel, ShieldControlOp op, out bool selected)
        {
            GUIButton? btn = op switch
            {
                ShieldControlOp.SetEnabled => panel.PowerButton,
                ShieldControlOp.SetFocusMode => panel.FocusSwitch,
                ShieldControlOp.SetFixedMode => panel.FocusSwitch,
                ShieldControlOp.SetOvercharge => panel.OverchargeSwitch,
                _ => null
            };
            if (btn != null)
            {
                selected = btn.Selected;
                return true;
            }
            selected = false;
            return false;
        }

        private static bool ReadCurrentToggleState(DiegeticPanel panel, ShieldControlOp op)
        {
            if (panel.Archetype == PanelArchetype.SubConsole)
            {
                CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
                if (ValidTargetScratch.Count == 0) { return false; }

                if (panel.SelectedTargetItemId != 0)
                {
                    var selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out _);
                    if (selected != null)
                    {
                        return op switch
                        {
                            ShieldControlOp.SetEnabled => selected.IsEnabled,
                            ShieldControlOp.SetFocusMode => selected.ShieldDef.SupportsFocusMode && selected.FocusMode,
                            ShieldControlOp.SetOvercharge => selected.ShieldDef.SupportsOvercharge && selected.OverchargeMode,
                            ShieldControlOp.SetFixedMode => selected.ShieldDef.SupportsFixedMode && selected.FixedMode,
                            _ => false
                        };
                    }
                }

                switch (op)
                {
                    case ShieldControlOp.SetEnabled:
                    {
                        bool hasPrimary = false;
                        bool anyPrimaryEnabled = false;
                        bool anyEnabled = false;
                        for (int i = 0; i < ValidTargetScratch.Count; i++)
                        {
                            var st = ValidTargetScratch[i];
                            if (st.IsEnabled) { anyEnabled = true; }
                            if (st.ShieldDef.Category != ShieldCategory.SubmarineBreachSeal)
                            {
                                hasPrimary = true;
                                if (st.IsEnabled) { anyPrimaryEnabled = true; }
                            }
                        }
                        return hasPrimary ? anyPrimaryEnabled : anyEnabled;
                    }
                    case ShieldControlOp.SetFocusMode:
                        for (int i = 0; i < ValidTargetScratch.Count; i++)
                        {
                            var st = ValidTargetScratch[i];
                            if (st.ShieldDef.SupportsFocusMode && st.FocusMode) { return true; }
                        }
                        return false;
                    case ShieldControlOp.SetOvercharge:
                        for (int i = 0; i < ValidTargetScratch.Count; i++)
                        {
                            var st = ValidTargetScratch[i];
                            if (st.ShieldDef.SupportsOvercharge && st.OverchargeMode) { return true; }
                        }
                        return false;
                    case ShieldControlOp.SetFixedMode:
                        for (int i = 0; i < ValidTargetScratch.Count; i++)
                        {
                            var st = ValidTargetScratch[i];
                            if (st.ShieldDef.SupportsFixedMode && st.FixedMode) { return true; }
                        }
                        return false;
                    default:
                        return false;
                }
            }

            var state = ShieldStateStore.GetOrCreate(panel.Item);
            if (state == null) { return false; }

            return op switch
            {
                ShieldControlOp.SetEnabled => state.IsEnabled,
                ShieldControlOp.SetFocusMode => state.FocusMode,
                ShieldControlOp.SetOvercharge => state.OverchargeMode,
                ShieldControlOp.SetFixedMode => state.FixedMode,
                _ => false
            };
        }

        private static void ApplyOptimisticToggleVisual(DiegeticPanel panel, ShieldControlOp op, bool nextVal)
        {
            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                    if (panel.PowerButton != null) { panel.PowerButton.Selected = nextVal; }
                    SetLedState(panel.PowerLed, nextVal);
                    break;
                case ShieldControlOp.SetFocusMode:
                case ShieldControlOp.SetFixedMode:
                    if (panel.FocusSwitch != null) { panel.FocusSwitch.Selected = nextVal; }
                    SetLedState(panel.FocusLed, nextVal);
                    break;
                case ShieldControlOp.SetOvercharge:
                    if (panel.OverchargeSwitch != null) { panel.OverchargeSwitch.Selected = nextVal; }
                    SetLedState(panel.OverchargeLed, nextVal);
                    break;
            }
        }

        private static void SyncRechargeSliderVisual(DiegeticPanel panel, float authRate, double now, bool dimmed = false)
        {
            var slider = panel.RechargeSlider;
            if (slider == null) { return; }

            bool userDragging = !dimmed && (ReferenceEquals(GUIScrollBar.DraggingBar, slider) || now < panel.SliderLockUntil);
            float clamped = Math.Clamp(authRate, 0.10f, 1.00f);

            if (!userDragging)
            {
                panel.SuppressCallbacks = true;
                try
                {
                    if (Math.Abs(slider.BarScrollValue - clamped) > 0.005f)
                    {
                        slider.BarScrollValue = clamped;
                    }
                }
                finally
                {
                    panel.SuppressCallbacks = false;
                }
            }

            float displayRate = userDragging ? Math.Clamp(slider.BarScrollValue, 0.10f, 1.00f) : clamped;
            UpdateSliderTrackVisual(panel, displayRate, dimmed);
        }

        private static void UpdateSliderTrackVisual(DiegeticPanel panel, float rate, bool dimmed = false)
        {
            int pct = dimmed ? -1 : (int)Math.Round(Math.Clamp(rate, 0.10f, 1.00f) * 100f);
            Color pctCol = dimmed ? UiMutedWarm : UiBlue;
            if (pct != panel.CacheSliderInt)
            {
                panel.CacheSliderInt = pct;
                string txt = dimmed ? "--" : $"{pct}%";
                SetTextIfChanged(panel.RechargePctText, ref panel.CacheSlider, txt, pctCol);
            }
            else if (panel.RechargePctText != null && panel.RechargePctText.TextColor != pctCol)
            {
                panel.RechargePctText.TextColor = pctCol;
            }

            if (panel.RechargeSliderTrackFill != null)
            {
                float fillNorm = dimmed ? 0.04f : Math.Clamp((rate - 0.10f) / 0.90f, 0.04f, 1.0f);
                panel.RechargeSliderTrackFill.RectTransform.RelativeSize = new Vector2(0.90f * fillNorm, 0.36f);
                panel.RechargeSliderTrackFill.Color = dimmed ? UiMutedWarm * 0.25f : UiBlue * 0.55f;
            }
        }

        private static void UpdateDomeRadiusTrackVisual(DiegeticPanel panel, float radiusPx, float minR, float maxR)
        {
            int radInt = (int)Math.Round(radiusPx);
            if (radInt != panel.CacheSliderInt)
            {
                panel.CacheSliderInt = radInt;
                float pwrScale = ShieldMath.ComputeDomeRadiusPowerScale(radiusPx);
                string radTxt = $"{radInt} px ({pwrScale.ToString("F2", CultureInfo.InvariantCulture)}×)";
                SetTextIfChanged(panel.DomeRadiusText, ref panel.CacheSlider, radTxt, pwrScale > 1.35f ? UiOrange : UiGreen);
            }

            if (panel.DomeRadiusTrackFill != null)
            {
                float fillNorm = Math.Clamp((radiusPx - minR) / Math.Max(1f, maxR - minR), 0.04f, 1.0f);
                panel.DomeRadiusTrackFill.RectTransform.RelativeSize = new Vector2(0.90f * fillNorm, 0.36f);
            }
        }

        // ---- Telemetry, Formatting & Utility Helpers ----

        private static int CountOpenExteriorGapsNear(Item item, ShieldRuntimeState state)
        {
            Submarine? sub = item.Submarine;
            var gaps = Gap.GapList;
            if (sub == null || sub.Removed || gaps == null) { return 0; }

            float r = state.ShieldDef.RadiusPx > 1f
                ? state.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
            float rSq = r * r;
            Vector2 pos = item.WorldPosition;

            int count = 0;
            for (int i = 0; i < gaps.Count; i++)
            {
                var g = gaps[i];
                if (g == null || g.Removed || g.Submarine != sub) { continue; }
                if (g.IsRoomToRoom || g.ConnectedDoor != null || g.IsHidden || g.Open <= 0.05f) { continue; }
                if (Vector2.DistanceSquared(pos, g.WorldPosition) <= rSq) { count++; }
            }
            return count;
        }

        private static bool IsDetachedAttachable(Item item)
        {
            var holdable = item.GetComponent<Holdable>();
            return holdable != null && holdable.Attachable && !holdable.Attached;
        }

        private static float GetContainedBatteryPct(Item item)
        {
            try
            {
                var container = item.GetComponent<ItemContainer>();
                var inv = container?.Inventory;
                if (inv == null) { return -1f; }

                float sum = 0f;
                int count = 0;
                int capacity = inv.Capacity;
                for (int i = 0; i < capacity; i++)
                {
                    var contained = inv.GetItemAt(i);
                    if (contained == null || contained.Removed) { continue; }
                    sum += Math.Clamp(contained.ConditionPercentage, 0f, 100f);
                    count++;
                }
                return count > 0 ? sum / count : -1f;
            }
            catch
            {
                return -1f;
            }
        }

        private static Color ResolveDiagramShieldColor(ShieldRuntimeState state, double now, out float alpha)
        {
            if (!state.IsEnabled || state.IsInterferenceDisabled)
            {
                alpha = 0.25f;
                return UiMutedWarm;
            }
            if (state.IsEmpDisrupted)
            {
                alpha = 0.70f;
                return UiViolet;
            }
            if (state.IsCollapsed)
            {
                alpha = 0.70f;
                return UiRed;
            }

            Color col = ShieldWorldRenderer.GetShieldDisplayColor(state, now, out float aMult, out float hitBoost);
            alpha = Math.Clamp((0.82f + hitBoost * 0.18f) * aMult, 0.30f, 1.0f);
            return col;
        }

        private static string FormatStatusLine(ShieldRuntimeState state, ShieldStatusKind status, out Color color)
        {
            bool showTimers = AegisShieldsMod.IsAuthoritative;
            switch (status)
            {
                case ShieldStatusKind.Off:
                    color = UiMutedWarm;
                    return GetLoc("shield.ui.status.off", "Off");
                case ShieldStatusKind.Interference:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.interference", "Interference");
                case ShieldStatusKind.NoBattery:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.nobattery", "No Battery");
                case ShieldStatusKind.Online:
                    color = state.FocusMode ? UiBlue : UiGreen;
                    return state.FocusMode
                        ? GetLoc("shield.ui.focusmode", "Focus Mode (30°)")
                        : GetLoc("shield.ui.status.online", "Online");
                case ShieldStatusKind.Recharging:
                    color = UiBlue;
                    return GetLoc("shield.ui.status.recharging", "Recharging");
                case ShieldStatusKind.Overcharged:
                    color = UiTextBright;
                    return GetLoc("shield.ui.status.overcharged", "Overcharged");
                case ShieldStatusKind.LowVoltage:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.lowvoltage", "Low Voltage");
                case ShieldStatusKind.Collapsed:
                    color = UiRed;
                    string lblCollapsed = GetLoc("shield.ui.status.collapsed", "Collapsed");
                    return (showTimers && state.LockoutTimer > 0.05f)
                        ? $"{lblCollapsed} ({state.LockoutTimer.ToString("F1", CultureInfo.InvariantCulture)}s)"
                        : lblCollapsed;
                case ShieldStatusKind.EmpDisrupted:
                    color = UiViolet;
                    string lblEmp = GetLoc("shield.ui.status.empdisrupted", "EMP Disrupted");
                    return (showTimers && state.EmpLockoutTimer > 0.05f)
                        ? $"{lblEmp} ({state.EmpLockoutTimer.ToString("F1", CultureInfo.InvariantCulture)}s)"
                        : lblEmp;
                case ShieldStatusKind.ArmedStandby:
                    color = UiGreen;
                    return GetLoc("shield.ui.status.armed", "Standby");
                case ShieldStatusKind.Sealing:
                    color = UiGreen;
                    string lblSeal = GetLoc("shield.ui.status.sealing", "Sealing");
                    return state.ActiveSealedBreachCount > 0 ? $"{lblSeal} ({state.ActiveSealedBreachCount})" : lblSeal;
                default:
                    color = UiMutedWarm;
                    return GetLoc("shield.ui.status.off", "Off");
            }
        }

        private static string FormatShortPersonalStatus(ShieldRuntimeState state, ShieldStatusKind status, out Color color)
        {
            switch (status)
            {
                case ShieldStatusKind.Off:
                    color = UiMutedWarm;
                    return GetLoc("shield.ui.status.off", "Off");
                case ShieldStatusKind.Interference:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.interference", "Interference");
                case ShieldStatusKind.NoBattery:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.nobattery", "No Battery");
                case ShieldStatusKind.EmpDisrupted:
                    color = UiViolet;
                    return GetLoc("shield.ui.status.empdisrupted", "EMP Disrupted");
                case ShieldStatusKind.Collapsed:
                    color = UiRed;
                    return GetLoc("shield.ui.status.collapsed", "Collapsed");
                case ShieldStatusKind.LowVoltage:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.lowvoltage", "Low Voltage");
                case ShieldStatusKind.Recharging:
                    color = UiBlue;
                    return GetLoc("shield.ui.status.recharging", "Recharging");
                default:
                    color = UiGreen;
                    return GetLoc("shield.ui.status.online", "Online");
            }
        }

        private static Color GetIntegrityBarColor(ShieldRuntimeState state, ShieldStatusKind status)
        {
            if (status == ShieldStatusKind.Off) { return UiMutedWarm; }
            if (status == ShieldStatusKind.Interference || status == ShieldStatusKind.NoBattery || status == ShieldStatusKind.LowVoltage) { return UiOrange; }
            if (status == ShieldStatusKind.EmpDisrupted) { return UiViolet; }
            if (status == ShieldStatusKind.Collapsed) { return UiRed; }

            float pct = state.NormalizedCharge;
            if (pct < 0.15f) { return UiRed; }
            if (pct < 0.40f) { return UiOrange; }
            if (state.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp) { return UiViolet; }
            if (state.ShieldDef.Category == ShieldCategory.DeployableDome || state.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal) { return UiGreen; }
            return UiBlue;
        }

        private static float ResolveDisplayPowerKw(Item item, ShieldRuntimeState state)
        {
            if (!state.IsEnabled) { return 0f; }
            if (state.LivePowerDemandKw > 0.01f) { return state.LivePowerDemandKw; }

            var powered = FindPrimaryPowered(item);
            if (powered != null && powered.CurrPowerConsumption > 0.01f)
            {
                return powered.CurrPowerConsumption;
            }
            return 0f;
        }

        private static int ResolveDisplayVoltagePct(Item item, ShieldRuntimeState state)
        {
            var powered = FindPrimaryPowered(item);
            float v = powered != null ? powered.Voltage : state.LastVoltage;
            if (float.IsNaN(v) || float.IsInfinity(v) || v < 0f) { v = 0f; }
            return (int)Math.Round(Math.Clamp(v, 0f, 1.5f) * 100f);
        }

        private static Powered? FindPrimaryPowered(Item item)
        {
            if (item?.Components == null) { return null; }
            for (int i = 0; i < item.Components.Count; i++)
            {
                var comp = item.Components[i];
                if (comp is Powered p && ShieldDefinitions.IsPrimaryPoweredComponent(comp.GetType()))
                {
                    return p;
                }
            }
            return null;
        }

        private static GUITickBox CreateIndicatorLed(RectTransform rt, string style)
        {
            var led = new GUITickBox(rt, string.Empty, style: style)
            {
                CanBeFocused = false,
                PlaySoundOnSelect = false
            };
            if (led.Box != null) { led.Box.CanBeFocused = false; }
            if (led.TextBlock != null)
            {
                led.TextBlock.Visible = false;
                led.TextBlock.CanBeFocused = false;
            }
            return led;
        }

        private static void SetLedState(GUITickBox? led, bool lit)
        {
            if (led != null && led.Selected != lit)
            {
                led.SetSelected(lit, callOnSelected: false);
            }
        }

        private void PruneAndTrackRoot(GUIFrame rootFrame)
        {
            for (int i = _trackedRoots.Count - 1; i >= 0; i--)
            {
                if (!_trackedRoots[i].TryGetTarget(out _))
                {
                    _trackedRoots.RemoveAt(i);
                }
            }
            _trackedRoots.Add(new WeakReference<GUIFrame>(rootFrame));
        }

        private void PruneAndTrackHost(CustomInterface host)
        {
            bool alreadyTracked = false;
            for (int i = _trackedHosts.Count - 1; i >= 0; i--)
            {
                if (!_trackedHosts[i].TryGetTarget(out var existing))
                {
                    _trackedHosts.RemoveAt(i);
                }
                else if (ReferenceEquals(existing, host))
                {
                    alreadyTracked = true;
                }
            }
            if (!alreadyTracked)
            {
                _trackedHosts.Add(new WeakReference<CustomInterface>(host));
            }
        }

        private void PruneDeadTrackedRefs()
        {
            for (int i = _trackedRoots.Count - 1; i >= 0; i--)
            {
                if (!_trackedRoots[i].TryGetTarget(out _))
                {
                    _trackedRoots.RemoveAt(i);
                }
            }
            for (int i = _trackedHosts.Count - 1; i >= 0; i--)
            {
                if (!_trackedHosts[i].TryGetTarget(out _))
                {
                    _trackedHosts.RemoveAt(i);
                }
            }
        }

        private static string GetLoc(string tag, string fallback)
        {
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
            try
            {
                string val = TextManager.GetWithVariable(tag, varName, varValue).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
        }

        private static string GetLocWithVars(string tag, string var1, string val1, string var2, string val2, string fallback)
        {
            try
            {
                string val = TextManager.GetWithVariables(tag, (var1, val1), (var2, val2)).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
        }

        private static string GetLocWithVars3(
            string tag,
            string var1, string val1,
            string var2, string val2,
            string var3, string val3,
            string fallback)
        {
            try
            {
                string val = TextManager.GetWithVariables(tag, (var1, val1), (var2, val2), (var3, val3)).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
        }

        private static string FormatAllGridLabel(int count)
        {
            string fmt = GetLoc("shield.ui.target.allgridfmt", "All Grid ({0})");
            string countStr = count.ToString(CultureInfo.InvariantCulture);
            if (fmt.Contains("{0}", StringComparison.Ordinal))
            {
                try
                {
                    return string.Format(CultureInfo.InvariantCulture, fmt, countStr);
                }
                catch { }
            }
            if (fmt.Contains("[count]", StringComparison.Ordinal))
            {
                return fmt.Replace("[count]", countStr, StringComparison.Ordinal);
            }
            return $"{GetLoc("shield.ui.target.allgrid", "All Grid")} ({countStr})";
        }

        private static string GetBreachesCaption()
        {
            string raw = GetLoc("shield.ui.breaches", "Breaches");
            int varIdx = raw.IndexOf("[count]", StringComparison.Ordinal);
            if (varIdx >= 0)
            {
                string trimmed = raw.Substring(0, varIdx).Trim().TrimEnd(':').Trim();
                return string.IsNullOrEmpty(trimmed) ? "Breaches" : trimmed;
            }
            return raw;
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

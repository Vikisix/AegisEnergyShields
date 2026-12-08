using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Standard Barotrauma-native machine and equipment HUD layer for all 13 Aegis Energy Shield prefabs.
    /// <list type="bullet">
    ///   <item><description>Follows vanilla <see cref="Reactor"/>, <see cref="Pump"/>, <see cref="PowerContainer"/>, <see cref="Fabricator"/>, and <see cref="MiniMap"/> templates: <c>item.Name</c> title bar in <see cref="GUIStyle.SubHeadingFont"/> + <c>HorizontalLine</c>, <c>PowerButtonFrame</c> + <c>IndicatorLightPower</c>, unobstructed <c>DeviceProgressBar</c> / <c>DeviceSliderSeeThrough</c> header blocks, <see cref="GUITextBlock.AutoScaleAndNormalize(GUITextBlock[])"/> on paired tiles, and warm <see cref="GUIStyle"/> semantic colors.</description></item>
    ///   <item><description>Builds interactive submarine hull diagrams lazily via <see cref="MiniMap.CreateMiniMap(Submarine, GUIComponent, MiniMapSettings)"/> with scissored conformal elliptical shield overlays (360° hull shells, 110° Focus Mode wedges, Bastion emitter pins/arcs, Breach-Seal 400 px coverage circles &amp; pulsing open breaches, fading crimson hit ticks) and click/drag bearing aiming.</description></item>
    ///   <item><description>Builds a 2-column Barotrauma machine screen for <c>sanctuary_dome_projector</c> (schematic preview + adjustable <c>100–280 px</c> radius lever) and compact non-overlapping native equipment strips for personal wearables with <c>CanBeFocused = false</c> on all decorative elements.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldInterfaceHud
    {
        public static ShieldInterfaceHud? Instance { get; private set; }

        // Standard Barotrauma UI palette (live GUIStyle lookups + subtle Heavy Core / Vanguard violet accent)
        private static Color UiTextNormal => GUIStyle.TextColorNormal.Value;
        private static Color UiTextBright => GUIStyle.TextColorBright.Value;
        private static Color UiTextDim => GUIStyle.TextColorDim.Value;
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
            SubCore360 = 2,
            SubPhaseEmp = 3,
            SubDirectional = 4,
            SubBreachSeal = 5,
            PersonalDirectional = 6,
            PersonalHelios = 7,
            PersonalVanguard = 8,
            DeployableDome = 9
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
            public bool HiddenForBagStow;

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

            public GUIButton? FixedSwitch;
            public GUITickBox? FixedLed;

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

            public GUITickBox? CrushLed;
            public GUITextBlock? CrushText;

            public GUITextBlock? StatusValueText;
            public GUITextBlock? GridValueText;
            public GUITextBlock? CapValueText;
            public GUITextBlock? ExtraBadgeText;
            public GUITextBlock? AimValueText;

            // String & integer key caches to avoid per-frame string/RichString/layout allocations
            public string CacheStatus = string.Empty;
            public string CacheIntegrity = string.Empty;
            public string CacheSecondary = string.Empty;
            public string CacheGrid = string.Empty;
            public string CacheCap = string.Empty;
            public string CacheExtra = string.Empty;
            public string CacheAim = string.Empty;
            public string CacheSlider = string.Empty;
            public string CacheCrush = string.Empty;

            public int CacheHpInt = int.MinValue;
            public int CacheMaxHpInt = int.MinValue;
            public int CachePctInt = int.MinValue;
            public int CacheGridInt = int.MinValue;
            public int CacheCapInt = int.MinValue;
            public int CacheExtraInt = int.MinValue;
            public int CacheAimDeg = int.MinValue;
            public bool CacheAimFixed;
            public int CacheSliderInt = int.MinValue;
            public int CachePhasePct = int.MinValue;
            public int CacheCellPct = int.MinValue;
            public int CacheFleetCores = int.MinValue;
            public int CacheFleetArcs = int.MinValue;
            public int CacheFleetSeals = int.MinValue;
            public int CacheEmpResistPct = int.MinValue;
        }

        private static readonly List<ShieldRuntimeState> ConsoleTargetScratch = new List<ShieldRuntimeState>(8);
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
                if (panel.PowerButton != null) { panel.PowerButton.OnClicked = null; }
                if (panel.FocusSwitch != null) { panel.FocusSwitch.OnClicked = null; }
                if (panel.OverchargeSwitch != null) { panel.OverchargeSwitch.OnClicked = null; }
                if (panel.FixedSwitch != null) { panel.FixedSwitch.OnClicked = null; }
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

            switch (def.Category)
            {
                case ShieldCategory.Submarine360:
                    return PanelArchetype.SubCore360;
                case ShieldCategory.SubmarinePhaseEmp:
                    return PanelArchetype.SubPhaseEmp;
                case ShieldCategory.SubmarineDirectional:
                    return PanelArchetype.SubDirectional;
                case ShieldCategory.SubmarineBreachSeal:
                    return PanelArchetype.SubBreachSeal;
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
            return archetype == PanelArchetype.SubConsole ||
                   archetype == PanelArchetype.SubCore360 ||
                   archetype == PanelArchetype.SubPhaseEmp ||
                   archetype == PanelArchetype.SubDirectional ||
                   archetype == PanelArchetype.SubBreachSeal;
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

        // ---- Submarine & Console Two-Column Standard Barotrauma Machine Panels ----

        private void BuildSubmarineMachinePanel(DiegeticPanel panel)
        {
            var splitLayout = new GUILayoutGroup(
                new RectTransform(Vector2.One, panel.RootFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 8,
                CanBeFocused = false
            };

            float leftFrac = panel.Archetype == PanelArchetype.SubConsole ? 0.52f : 0.50f;
            float rightFrac = 1.0f - leftFrac;

            // LEFT COLUMN: Recessed submarine MiniMap viewport + scissored conformal shield overlay
            var viewport = new GUIFrame(
                new RectTransform(new Vector2(leftFrac, 1.0f), splitLayout.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };
            panel.ViewportFrame = viewport;

            var miniMapHost = new GUIFrame(
                new RectTransform(new Vector2(0.76f, 0.68f), viewport.RectTransform, Anchor.Center),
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
                CanBeFocused = panel.Archetype != PanelArchetype.SubBreachSeal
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
                new RectTransform(new Vector2(0.94f, 0.94f), deckFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            var normalizePairs = new List<(GUITextBlock A, GUITextBlock B)>(4);

            // Row 0: Standard Item Title Header (SubHeadingFont) + 2px HorizontalLine
            BuildDeviceTitleHeader(deckLayout, panel.Item.Name);

            // Row 1: Vanilla Pump-style PowerButtonFrame + IndicatorLightPower + Status tile
            BuildPowerAndStatusRow(panel, deckLayout, panel.Archetype == PanelArchetype.SubConsole ? 0.16f : 0.17f);

            // Row 2: Vanilla PowerContainer-style 2-column telemetry strip
            string rightTelemetryTitle = panel.Archetype == PanelArchetype.SubConsole
                ? GetLoc("shield.ui.fleet", "Fleet")
                : GetLoc("shield.ui.capacitor", "Capacitor");
            BuildTelemetryPairRow(
                panel,
                deckLayout,
                panel.Archetype == PanelArchetype.SubConsole ? 0.13f : 0.14f,
                GetLoc("shield.ui.powerload", "Power Load"),
                rightTelemetryTitle,
                normalizePairs);

            // Row 3: Unobstructed PowerContainer-style Integrity progress block
            BuildStandardProgressBlock(
                deckLayout,
                panel.Archetype == PanelArchetype.SubConsole ? 0.13f : 0.15f,
                GetLoc("shield.ui.integrity", "Integrity"),
                out panel.IntegrityBar,
                out panel.IntegrityValueText);

            // Row 4 & 5: Archetype-specific controls and levers
            switch (panel.Archetype)
            {
                case PanelArchetype.SubConsole:
                    BuildStandardProgressBlock(
                        deckLayout,
                        0.12f,
                        GetLoc("shield.ui.capacitor", "Capacitor"),
                        out panel.SecondaryBar,
                        out panel.SecondaryValueText);

                    BuildSwitchPairRow(
                        deckLayout,
                        0.15f,
                        GetLoc("shield.ui.focusmode", "Focus Mode (110°)"),
                        "IndicatorLightYellow",
                        out panel.FocusSwitch,
                        out panel.FocusLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil),
                        GetLoc("shield.ui.overcharge", "Overcharge"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil),
                        normalizePairs);

                    BuildConsoleBearingAndModeRow(panel, deckLayout, 0.14f, normalizePairs);

                    BuildRechargeSliderRow(panel, deckLayout, 0.15f);
                    break;

                case PanelArchetype.SubCore360:
                    BuildSwitchPairRow(
                        deckLayout,
                        0.17f,
                        GetLoc("shield.ui.focusmode", "Focus Mode (110°)"),
                        "IndicatorLightYellow",
                        out panel.FocusSwitch,
                        out panel.FocusLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil),
                        GetLoc("shield.ui.overcharge", "Overcharge"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil),
                        normalizePairs);

                    BuildCrushStatusRow(panel, deckLayout, 0.11f);
                    BuildRechargeSliderRow(panel, deckLayout, 0.17f);
                    break;

                case PanelArchetype.SubPhaseEmp:
                    BuildSwitchPairRow(
                        deckLayout,
                        0.17f,
                        GetLoc("shield.ui.focusmode", "Focus Mode (110°)"),
                        "IndicatorLightYellow",
                        out panel.FocusSwitch,
                        out panel.FocusLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil),
                        GetLoc("shield.ui.overcharge", "Overcharge"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil),
                        normalizePairs);

                    BuildHeavyCoreStatusRow(panel, deckLayout, 0.11f);
                    BuildRechargeSliderRow(panel, deckLayout, 0.17f);
                    break;

                case PanelArchetype.SubDirectional:
                    BuildSwitchPairRow(
                        deckLayout,
                        0.17f,
                        GetLoc("shield.ui.fixedlock", "Fixed Lock"),
                        "IndicatorLightYellow",
                        out panel.FixedSwitch,
                        out panel.FixedLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFixedMode, ref panel.FixedLockUntil),
                        GetLoc("shield.ui.overcharge", "Overcharge"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil),
                        normalizePairs);

                    BuildBearingReadoutRow(panel, deckLayout, 0.11f);
                    BuildRechargeSliderRow(panel, deckLayout, 0.17f);
                    break;

                case PanelArchetype.SubBreachSeal:
                    BuildInfoStatusRow(
                        panel,
                        deckLayout,
                        0.18f,
                        GetLocWithVar("shield.ui.breaches", "[count]", "0", "Open Breaches: 0"),
                        UiGreen);
                    break;
            }

            deckLayout.Recalculate();
            splitLayout.Recalculate();

            // Normalize paired header font scales AFTER parent layouts have computed final child Rects
            for (int i = 0; i < normalizePairs.Count; i++)
            {
                GUITextBlock.AutoScaleAndNormalize(normalizePairs[i].A, normalizePairs[i].B);
            }
        }

        // ---- Standard Barotrauma Sanctuary Dome Projector Machine Panel (500x300..620x380) ----

        private void BuildSanctuaryDomeMachinePanel(DiegeticPanel panel)
        {
            var splitLayout = new GUILayoutGroup(
                new RectTransform(Vector2.One, panel.RootFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 8,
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
                new RectTransform(new Vector2(0.94f, 0.94f), deckFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 5,
                CanBeFocused = false
            };

            var normalizePairs = new List<(GUITextBlock A, GUITextBlock B)>(2);

            // Row 0: Title + HorizontalLine
            BuildDeviceTitleHeader(deckLayout, panel.Item.Name);

            // Row 1: PowerButtonFrame + IndicatorLightPower + Status tile
            BuildPowerAndStatusRow(panel, deckLayout, 0.19f);

            // Row 2: Power Source + Power Draw telemetry pair
            BuildTelemetryPairRow(
                panel,
                deckLayout,
                0.15f,
                GetLoc("shield.ui.powersource", "Power Source"),
                GetLoc("shield.ui.domepower", "Power Draw"),
                normalizePairs);

            // Row 3: Unobstructed Integrity progress block
            BuildStandardProgressBlock(
                deckLayout,
                0.16f,
                GetLoc("shield.ui.integrity", "Integrity"),
                out panel.IntegrityBar,
                out panel.IntegrityValueText);

            // Row 4: Dome Radius lever (100-280 px, step 10 px, 0.60s post-drag guard)
            BuildDomeRadiusSliderRow(panel, deckLayout, 0.21f);

            // Row 5: Clean coverage summary readout
            BuildInfoStatusRow(
                panel,
                deckLayout,
                0.11f,
                GetLocWithVars("shield.ui.domecoverage", "[radius]", "180", "[scale]", "1.00", "Coverage: 180 px (1.00× power)"),
                UiGreen);

            deckLayout.Recalculate();
            splitLayout.Recalculate();

            for (int i = 0; i < normalizePairs.Count; i++)
            {
                GUITextBlock.AutoScaleAndNormalize(normalizePairs[i].A, normalizePairs[i].B);
            }
        }

        // ---- Shared Barotrauma Standard Widget Builders ----

        private static void BuildDeviceTitleHeader(GUILayoutGroup parent, string titleText)
        {
            var titleBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.08f), parent.RectTransform, minSize: new Point(0, 18)),
                titleText ?? string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var divider = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.01f), parent.RectTransform, minSize: new Point(0, 2), maxSize: new Point(4000, 2)),
                style: "HorizontalLine")
            {
                CanBeFocused = false
            };
        }

        private void BuildPowerAndStatusRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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

            // Left: Vanilla Pump / Reactor PowerButtonFrame + PowerButton + IndicatorLightPower
            var pwrFrame = new GUIFrame(
                new RectTransform(new Vector2(0.46f, 1.0f), row.RectTransform),
                style: "PowerButtonFrame")
            {
                CanBeFocused = false
            };

            var pwrInner = new GUILayoutGroup(
                new RectTransform(new Vector2(0.90f, 0.84f), pwrFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            string powerLabel = GetLoc("PowerLabel", "Power");
            var pwrBtn = new GUIButton(
                new RectTransform(new Vector2(0.88f, 0.88f), pwrInner.RectTransform, scaleBasis: ScaleBasis.Smallest),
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

            var pwrLed = new GUITickBox(
                new RectTransform(new Vector2(0.62f, 0.80f), pwrInner.RectTransform),
                powerLabel,
                font: GUIStyle.SubHeadingFont,
                style: "IndicatorLightPower")
            {
                CanBeFocused = false,
                PlaySoundOnSelect = false
            };
            if (pwrLed.Box != null) { pwrLed.Box.CanBeFocused = false; }
            if (pwrLed.TextBlock != null)
            {
                pwrLed.TextBlock.OverrideTextColor(UiTextNormal);
                pwrLed.TextBlock.AutoScaleHorizontal = true;
                pwrLed.TextBlock.CanBeFocused = false;
            }

            panel.PowerButton = pwrBtn;
            panel.PowerLed = pwrLed;

            // Right: Clean InnerFrameDark Status Pill
            var statusFrame = new GUIFrame(
                new RectTransform(new Vector2(0.54f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var statusCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.88f), statusFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var statusCaption = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.38f), statusCol.RectTransform),
                GetLoc("shield.ui.status", "Status"),
                textColor: UiTextDim,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.StatusValueText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.62f), statusCol.RectTransform),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            pwrInner.Recalculate();
            statusCol.Recalculate();
            row.Recalculate();
        }

        private static void BuildTelemetryPairRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            string leftTitle,
            string rightTitle,
            List<(GUITextBlock A, GUITextBlock B)> normalizePairs)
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

            var leftLabel = BuildTelemetryTile(row, 0.50f, leftTitle, out panel.GridValueText);
            var rightLabel = BuildTelemetryTile(row, 0.50f, rightTitle, out panel.CapValueText);
            normalizePairs.Add((leftLabel, rightLabel));

            row.Recalculate();
        }

        private static GUITextBlock BuildTelemetryTile(
            GUILayoutGroup parent,
            float widthFrac,
            string title,
            out GUITextBlock valueBlock)
        {
            var box = new GUIFrame(
                new RectTransform(new Vector2(widthFrac, 1.0f), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.88f), box.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.44f), col.RectTransform),
                title,
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            valueBlock = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.56f), col.RectTransform),
                string.Empty,
                textColor: UiTextBright,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            col.Recalculate();
            return lbl;
        }

        private static void BuildStandardProgressBlock(
            GUILayoutGroup parent,
            float heightFrac,
            string title,
            out GUIProgressBar bar,
            out GUITextBlock valueText)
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

            // Vanilla PowerContainer header row ABOVE the bar (unobstructed bar below!)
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
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            valueText = new GUITextBlock(
                new RectTransform(new Vector2(0.58f, 1.0f), headerRow.RectTransform),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            bar = new GUIProgressBar(
                new RectTransform(new Vector2(1.0f, 0.56f), col.RectTransform),
                barSize: 1.0f,
                color: UiBlue,
                style: "DeviceProgressBar",
                showFrame: true)
            {
                CanBeFocused = false
            };

            headerRow.Recalculate();
            col.Recalculate();
        }

        private static void BuildSwitchPairRow(
            GUILayoutGroup parent,
            float heightFrac,
            string leftLabel,
            string leftLedStyle,
            out GUIButton leftSwitch,
            out GUITickBox leftLed,
            Action onLeftClick,
            string rightLabel,
            string rightLedStyle,
            out GUIButton rightSwitch,
            out GUITickBox rightLed,
            Action onRightClick,
            List<(GUITextBlock A, GUITextBlock B)> normalizePairs,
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

            var leftText = BuildSingleSwitchTile(row, 0.5f, leftLabel, leftLedStyle, out leftSwitch, out leftLed, onLeftClick, leftToolTip);
            var rightText = BuildSingleSwitchTile(row, 0.5f, rightLabel, rightLedStyle, out rightSwitch, out rightLed, onRightClick, rightToolTip);
            normalizePairs.Add((leftText, rightText));

            row.Recalculate();
        }

        private static GUITextBlock BuildSingleSwitchTile(
            GUILayoutGroup parent,
            float widthFrac,
            string label,
            string ledStyle,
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
                new RectTransform(new Vector2(0.92f, 0.88f), tile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.44f), col.RectTransform),
                label,
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var ctrlRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.56f), col.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            led = CreateIndicatorLed(
                new RectTransform(new Vector2(0.78f, 0.78f), ctrlRow.RectTransform, scaleBasis: ScaleBasis.Smallest),
                ledStyle);

            switchBtn = new GUIButton(
                new RectTransform(new Vector2(0.62f, 0.92f), ctrlRow.RectTransform),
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

            ctrlRow.Recalculate();
            col.Recalculate();
            return lbl;
        }

        private static void BuildConsoleBearingAndModeRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            List<(GUITextBlock A, GUITextBlock B)> normalizePairs)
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
                new RectTransform(new Vector2(0.92f, 0.88f), aimTile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var bearingTitle = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.46f), aimCol.RectTransform),
                GetLoc("shield.ui.bearing", "Bearing"),
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.AimValueText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.54f), aimCol.RectTransform),
                "000°",
                textColor: UiBlue,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var modeTile = new GUIFrame(
                new RectTransform(new Vector2(0.50f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var modeCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.88f), modeTile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            var modeTitle = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.46f), modeCol.RectTransform),
                GetLoc("shield.ui.mode", "Mode"),
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.54f), modeCol.RectTransform),
                GetLoc("shield.ui.mode.360", "360° Shield"),
                textColor: UiMutedWarm,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            normalizePairs.Add((bearingTitle, modeTitle));

            aimCol.Recalculate();
            modeCol.Recalculate();
            row.Recalculate();
        }

        private static void BuildHeavyCoreStatusRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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

            var crushTile = new GUIFrame(
                new RectTransform(new Vector2(0.54f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var crushRow = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.84f), crushTile.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            panel.CrushLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.80f, 0.80f), crushRow.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightGreen");

            panel.CrushText = new GUITextBlock(
                new RectTransform(new Vector2(0.84f, 1.0f), crushRow.RectTransform),
                GetLoc("shield.ui.crush360only", "Crush Buffer (360° only)"),
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var empTile = new GUIFrame(
                new RectTransform(new Vector2(0.46f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.86f), empTile.RectTransform, Anchor.Center),
                GetLocWithVar("shield.ui.empresist", "[pct]", "75", "EMP Resistance: 75%"),
                textColor: UiViolet,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            crushRow.Recalculate();
            row.Recalculate();
        }

        private static void BuildCrushStatusRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.84f), frame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            panel.CrushLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.82f, 0.82f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightGreen");

            panel.CrushText = new GUITextBlock(
                new RectTransform(new Vector2(0.86f, 1.0f), row.RectTransform),
                GetLoc("shield.ui.crush360only", "Crush Buffer (360° only)"),
                textColor: UiTextNormal,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            row.Recalculate();
        }

        private static void BuildBearingReadoutRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.86f), frame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                CanBeFocused = false
            };

            var lbl = new GUITextBlock(
                new RectTransform(new Vector2(0.40f, 1.0f), row.RectTransform),
                GetLoc("shield.ui.bearing", "Bearing"),
                textColor: UiTextNormal,
                font: GUIStyle.SubHeadingFont,
                textAlignment: Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.AimValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.60f, 1.0f), row.RectTransform),
                "000°",
                textColor: UiBlue,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            row.Recalculate();
        }

        private static void BuildInfoStatusRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac, string initialText, Color initialColor)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), frame.RectTransform, Anchor.Center),
                initialText,
                textColor: initialColor,
                font: GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private static void BuildRechargeSliderRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.RechargePctText = new GUITextBlock(
                new RectTransform(new Vector2(0.32f, 1.0f), headerRow.RectTransform),
                "100%",
                textColor: UiBlue,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var sliderHost = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };

            var trackFill = new GUIFrame(
                new RectTransform(new Vector2(0.92f, 0.34f), sliderHost.RectTransform, Anchor.CenterLeft)
                {
                    RelativeOffset = new Vector2(0.04f, 0f)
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
                    isDragEnd: false);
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
                    isDragEnd: true);
                return true;
            };

            panel.RechargeSlider = slider;
            headerRow.Recalculate();
            col.Recalculate();
        }

        private static void BuildDomeRadiusSliderRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.DomeRadiusText = new GUITextBlock(
                new RectTransform(new Vector2(0.48f, 1.0f), headerRow.RectTransform),
                $"{(int)Math.Round(defR)} px (1.00×)",
                textColor: UiGreen,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var sliderHost = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };

            var trackFill = new GUIFrame(
                new RectTransform(new Vector2(0.92f, 0.34f), sliderHost.RectTransform, Anchor.CenterLeft)
                {
                    RelativeOffset = new Vector2(0.04f, 0f)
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
            headerRow.Recalculate();
            col.Recalculate();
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

            switch (panel.Archetype)
            {
                case PanelArchetype.PersonalDirectional:
                case PanelArchetype.PersonalHelios:
                    BuildPersonalTopBarRow(panel, col, 0.58f);
                    BuildPersonalFooterPillRow(panel, col, 0.42f);
                    break;

                case PanelArchetype.PersonalVanguard:
                    BuildPersonalTopBarRow(panel, col, 0.36f);
                    BuildCompactProgressBarRow(col, 0.24f, out panel.SecondaryBar, out panel.SecondaryValueText);
                    BuildVanguardDischargeRow(panel, col, 0.40f);
                    break;
            }

            col.Recalculate();
        }

        private void BuildPersonalTopBarRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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
                new RectTransform(new Vector2(0.94f, 0.92f), panel.IntegrityBar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextBright,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                Shadow = true,
                CanBeFocused = false
            };

            row.Recalculate();
        }

        private static void BuildCompactProgressBarRow(
            GUILayoutGroup parent,
            float heightFrac,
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
                new RectTransform(new Vector2(0.94f, 0.92f), bar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextBright,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                Shadow = true,
                CanBeFocused = false
            };
        }

        private static void BuildPersonalFooterPillRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            panel.StatusValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.88f), frame.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private static void BuildVanguardDischargeRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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
                dischargeBtn.TextBlock.AutoScaleHorizontal = true;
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
                new RectTransform(new Vector2(0.92f, 0.86f), cellBox.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            row.Recalculate();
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

            if (IsSubmarinePanel(panel.Archetype))
            {
                RefreshSubmarineDevicePanel(panel, state);
            }
            else if (panel.Archetype == PanelArchetype.DeployableDome)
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

        private static void RefreshSubmarineDevicePanel(DiegeticPanel panel, ShieldRuntimeState state)
        {
            double now = Timing.TotalTime;
            var status = state.GetStatusKind();

            // Power LED & button
            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, state.IsEnabled);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = state.IsEnabled; }
            }

            // Status pill
            string statusLine = FormatStatusLine(state, status, out Color statusCol);
            SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, statusLine, statusCol);

            // Telemetry Row: Power Load (kW) + Capacitor % / Voltage warning
            float kw = ResolveDisplayPowerKw(panel.Item, state);
            int voltPct = ResolveDisplayVoltagePct(panel.Item, state);
            int gridKey = status == ShieldStatusKind.LowVoltage ? -(voltPct + 1) : (int)Math.Round(kw);
            Color gridCol = status == ShieldStatusKind.LowVoltage ? UiOrange : (state.IsEnabled ? UiTextBright : UiMutedWarm);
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

            int capKey = state.LinkedCapacitorChargePct >= 0f ? (int)Math.Round(state.LinkedCapacitorChargePct) : -1;
            Color capCol = capKey >= 0 ? (capKey < 20 ? UiOrange : UiBlue) : UiMutedWarm;
            if (capKey != panel.CacheCapInt)
            {
                panel.CacheCapInt = capKey;
                string capLine = capKey >= 0
                    ? $"{capKey}%"
                    : GetLoc("shield.ui.directgrid", "Direct Grid");
                SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, capLine, capCol);
            }
            else if (panel.CapValueText != null && panel.CapValueText.TextColor != capCol)
            {
                panel.CapValueText.TextColor = capCol;
            }

            // Integrity block (value text in header row above unobstructed bar)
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
                string integrityLine = $"{hpInt:N0} / {maxHpInt:N0} ({pctInt}%)";
                SetTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, integrityLine, UiTextNormal);
            }

            // Mode switches
            if (panel.FocusSwitch != null && now >= panel.FocusLockUntil)
            {
                bool focus = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                panel.FocusSwitch.Selected = focus;
                panel.FocusSwitch.Enabled = state.ShieldDef.SupportsFocusMode;
                SetLedState(panel.FocusLed, focus);
            }

            if (panel.OverchargeSwitch != null && now >= panel.OverchargeLockUntil)
            {
                bool oc = state.OverchargeMode && state.ShieldDef.SupportsOvercharge;
                panel.OverchargeSwitch.Selected = oc;
                panel.OverchargeSwitch.Enabled = state.ShieldDef.SupportsOvercharge;
                SetLedState(panel.OverchargeLed, oc);
            }

            if (panel.FixedSwitch != null && now >= panel.FixedLockUntil)
            {
                panel.FixedSwitch.Selected = state.FixedMode;
                SetLedState(panel.FixedLed, state.FixedMode);
            }

            // Crush-Depth Buffer LED on both Base Core (Aegis-360) and Heavy Core (Aegis-720)
            if ((panel.Archetype == PanelArchetype.SubCore360 || panel.Archetype == PanelArchetype.SubPhaseEmp) &&
                panel.CrushText != null)
            {
                bool crushReady = ShieldMath.CanBufferCrushDepth(state.ShieldDef, state.IsEnabled, state.IsOperational, state.FocusMode);
                SetLedState(panel.CrushLed, crushReady);
                int crushMeters = (int)Math.Round(
                    state.ShieldDef.GetEffectiveCrushDepthBufferMeters(ShieldDefinitions.Settings.CrushDepthBufferMeters));
                string crushLabel = state.FocusMode
                    ? GetLoc("shield.ui.crush360only", "Crush Buffer (360° only)")
                    : GetLocWithVar(
                        "shield.ui.crushready",
                        "[meters]",
                        crushMeters.ToString(CultureInfo.InvariantCulture),
                        $"Crush Buffer (+{crushMeters} m)");
                Color crushCol = crushReady ? UiGreen : (state.FocusMode ? UiOrange : UiMutedWarm);
                SetTextIfChanged(panel.CrushText, ref panel.CacheCrush, crushLabel, crushCol);
            }

            // Directional Bearing readout
            if (panel.Archetype == PanelArchetype.SubDirectional && panel.AimValueText != null)
            {
                float dispAngle = (panel.IsDraggingAim || now < panel.AimLockUntil)
                    ? panel.LocalAimAngleDeg
                    : state.FacingAngleDeg;
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(dispAngle))) % 360;
                Color aimCol = state.FixedMode ? UiOrange : UiBlue;
                if (deg != panel.CacheAimDeg || state.FixedMode != panel.CacheAimFixed)
                {
                    panel.CacheAimDeg = deg;
                    panel.CacheAimFixed = state.FixedMode;
                    string modeStr = state.FixedMode
                        ? GetLoc("shield.ui.fixedlock", "Fixed Lock")
                        : GetLoc("shield.ui.steerable", "Steerable");
                    string aimLine = $"{deg:D3}° ({modeStr})";
                    SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, aimLine, aimCol);
                }
                else if (panel.AimValueText.TextColor != aimCol)
                {
                    panel.AimValueText.TextColor = aimCol;
                }
            }

            // Heavy Core EMP resistance badge (computed dynamically from effective EMP multiplier)
            if (panel.Archetype == PanelArchetype.SubPhaseEmp && panel.ExtraBadgeText != null)
            {
                float effEmp = ShieldDefinitions.GetEffectiveEmpMultiplier(state.ShieldDef);
                int resistPct = (int)Math.Round(Math.Clamp((1f - effEmp) * 100f, 0f, 100f));
                if (resistPct != panel.CacheEmpResistPct)
                {
                    panel.CacheEmpResistPct = resistPct;
                    string pctStr = resistPct.ToString(CultureInfo.InvariantCulture);
                    string empTag = GetLocWithVar("shield.ui.empresist", "[pct]", pctStr, $"EMP Resistance: {pctStr}%");
                    SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, empTag, UiViolet);
                }
            }

            // Breach-Seal open breaches counter
            if (panel.Archetype == PanelArchetype.SubBreachSeal && panel.ExtraBadgeText != null)
            {
                int openInRadius = CountOpenExteriorGapsNear(panel.Item, state);
                int displayCount = Math.Max(state.ActiveSealedBreachCount, openInRadius);
                Color breachCol = displayCount > 0 ? (state.IsOperational ? UiGreen : UiRed) : UiMutedWarm;
                if (displayCount != panel.CacheExtraInt)
                {
                    panel.CacheExtraInt = displayCount;
                    string breachLine = GetLocWithVar("shield.ui.breaches", "[count]", displayCount.ToString(CultureInfo.InvariantCulture), $"Open Breaches: {displayCount}");
                    SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, breachLine, breachCol);
                }
                else if (panel.ExtraBadgeText.TextColor != breachCol)
                {
                    panel.ExtraBadgeText.TextColor = breachCol;
                }
            }

            // Recharge Rate slider
            SyncRechargeSliderVisual(panel, state.RechargeRatePct, now);
        }

        private static void RefreshConsolePanel(DiegeticPanel panel)
        {
            double now = Timing.TotalTime;
            Submarine? sub = panel.Item.Submarine;

            int totalCount = 0;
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

            if (sub != null && !sub.Removed)
            {
                SubmarineShieldManager.GetConsoleTargetShields(panel.Item, ConsoleTargetScratch);
                for (int i = 0; i < ConsoleTargetScratch.Count; i++)
                {
                    var st = ConsoleTargetScratch[i];
                    if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                    if (IsDetachedAttachable(st.Item)) { continue; }

                    totalCount++;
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

                        if (!foundAimAngle && (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional || st.FocusMode))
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
            }

            bool masterOn = (coreCount + arcCount) > 0 ? enabledPrimaryCount > 0 : enabledAnyCount > 0;
            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, masterOn);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = masterOn; }
            }

            // Status pill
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

            // Power Load & Fleet telemetry tiles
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
            if (deg != panel.CacheAimDeg)
            {
                panel.CacheAimDeg = deg;
                SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", UiBlue);
            }

            string modeBadge = anyOvercharge
                ? GetLoc("shield.ui.overcharge", "Overcharge")
                : (anyFocus ? GetLoc("shield.ui.focusmode", "Focus Mode (110°)") : GetLoc("shield.ui.mode.360", "360° Shield"));
            SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, modeBadge, anyOvercharge ? UiTextBright : (anyFocus ? UiBlue : UiMutedWarm));

            float avgRate = rateCount > 0 ? Math.Clamp(rateSum / rateCount, 0.1f, 1.0f) : 1.0f;
            SyncRechargeSliderVisual(panel, avgRate, now);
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
            if (panel.Archetype == PanelArchetype.SubBreachSeal) { return false; }
            if (panel.Archetype == PanelArchetype.SubConsole) { return true; }

            var state = ShieldStateStore.GetOrCreate(panel.Item);
            if (state == null) { return false; }

            if (panel.Archetype == PanelArchetype.SubDirectional)
            {
                return !state.FixedMode;
            }

            return state.ShieldDef.SupportsFocusMode;
        }

        private static void UpdateDiagramInteraction(DiegeticPanel panel, GUICustomComponent comp)
        {
            double now = Timing.TotalTime;
            if (panel.IsDraggingAim && panel.LastDiagramUpdateTime > 0.0 && (now - panel.LastDiagramUpdateTime) > 0.25)
            {
                // Auto-cancel stale drag if the HUD was closed/suspended while mouse button was held
                panel.IsDraggingAim = false;
            }
            panel.LastDiagramUpdateTime = now;

            if (panel.Item == null || panel.Item.Removed || !panel.RootFrame.Visible)
            {
                panel.IsDraggingAim = false;
                return;
            }

            if (!CanAimDiagram(panel))
            {
                panel.IsDraggingAim = false;
                return;
            }

            Vector2 mousePos = PlayerInput.MousePosition;
            Vector2 center = panel.DiagramCenterUi;
            if (center == Vector2.Zero)
            {
                center = comp.Rect.Center.ToVector2();
            }

            if (!panel.IsDraggingAim)
            {
                if (PlayerInput.PrimaryMouseButtonDown() &&
                    GUI.MouseOn == comp &&
                    comp.Rect.Contains(mousePos))
                {
                    panel.IsDraggingAim = true;
                    panel.LastSentAimDeg = float.NaN;
                    ApplyDiagramAimFromMouse(panel, center, mousePos, isDragEnd: false);
                }
            }
            else
            {
                if (PlayerInput.PrimaryMouseButtonHeld())
                {
                    ApplyDiagramAimFromMouse(panel, center, mousePos, isDragEnd: false);
                }
                else
                {
                    ApplyDiagramAimFromMouse(panel, center, mousePos, isDragEnd: true);
                    panel.IsDraggingAim = false;
                }
            }
        }

        private static void ApplyDiagramAimFromMouse(DiegeticPanel panel, Vector2 center, Vector2 mousePos, bool isDragEnd)
        {
            Vector2 delta = mousePos - center;
            if (delta.LengthSquared() >= 16f)
            {
                panel.LocalAimAngleDeg = ShieldMath.ScreenDeltaToWorldBearingDeg(delta);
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
                isDragEnd: isDragEnd);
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
                float uiAvgScale = (uiScaleX + uiScaleY) * 0.5f;

                DrawDiagramGridCrosshair(sb, clipRect, envCenterUi);

                if (panel.Archetype == PanelArchetype.SubConsole)
                {
                    DrawConsoleFleetOverlay(panel, sb, sub, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, uiAvgScale, now, clipRect);
                }
                else
                {
                    var state = ShieldStateStore.GetOrCreate(panel.Item);
                    if (state != null)
                    {
                        DrawSingleShieldDiagramOverlay(panel, sb, sub, state, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, uiAvgScale, now, clipRect);
                    }
                }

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
                    string radTxt = $"{GetLoc("shield.ui.radius", "Radius")}: {(int)Math.Round(curR)} px";
                    Vector2 radSz = font.MeasureString(radTxt);
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Left + 8, clipRect.Bottom - radSz.Y - 8),
                        radTxt,
                        UiTextNormal,
                        backgroundColor: Color.Black * 0.75f,
                        backgroundPadding: 4,
                        font: font);

                    string pwrTxt = $"{GetLoc("shield.ui.domepower", "Power Draw")}: {pwrScale.ToString("F2", CultureInfo.InvariantCulture)}×";
                    Vector2 pwrSz = font.MeasureString(pwrTxt);
                    if (clipRect.Width > radSz.X + pwrSz.X + 28f)
                    {
                        GUI.DrawString(
                            sb,
                            new Vector2(clipRect.Right - pwrSz.X - 8, clipRect.Bottom - pwrSz.Y - 8),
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
            float uiAvgScale,
            double now,
            Rectangle clipRect)
        {
            SubmarineShieldManager.GetConsoleTargetShields(panel.Item, ConsoleTargetScratch);

            int drawnCount = 0;
            int dirIndex = 0;
            bool hasAnyBreachSeal = false;

            // Pass 1: Draw cores, directional emitters, and breach-seal coverage rings
            for (int i = 0; i < ConsoleTargetScratch.Count; i++)
            {
                var st = ConsoleTargetScratch[i];
                if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                if (IsDetachedAttachable(st.Item)) { continue; }
                drawnCount++;

                if (st.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
                {
                    hasAnyBreachSeal = true;
                    DrawBreachSealCoverageRingOnDiagram(sb, st, parentUiRect, worldBorders, uiAvgScale);
                }
                else if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    DrawDirectionalOverlayOnDiagram(sb, st, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, dirIndex++, now, overrideAngleDeg: null);
                    DrawRecentHitTick(sb, st, envCenterUi, uiRx, uiRy, now);
                }
                else
                {
                    DrawCoreOverlayOnDiagram(sb, st, envCenterUi, uiRx, uiRy, now, overrideAngleDeg: null);
                    DrawRecentHitTick(sb, st, envCenterUi, uiRx, uiRy, now);
                }
            }

            // Pass 2: Draw open exterior breach markers ONCE across all linked breach seals so sealed gaps aren't overdrawn red
            if (hasAnyBreachSeal)
            {
                DrawConsoleBreachGapMarkers(sb, sub, ConsoleTargetScratch, parentUiRect, worldBorders, now);
            }

            if (drawnCount == 0)
            {
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nosubshields", "No shields connected"), UiMutedWarm);
                return;
            }

            if (panel.IsDraggingAim || now < panel.AimLockUntil)
            {
                float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, panel.LocalAimAngleDeg) + 12f;
                DrawDashedAimVector(sb, envCenterUi, panel.LocalAimAngleDeg, aimR, UiBlue * 0.90f);
            }
        }

        private static void DrawSingleShieldDiagramOverlay(
            DiegeticPanel panel,
            SpriteBatch sb,
            Submarine sub,
            ShieldRuntimeState state,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            Vector2 envCenterUi,
            float uiRx,
            float uiRy,
            float uiAvgScale,
            double now,
            Rectangle clipRect)
        {
            float? overrideAngle = (panel.IsDraggingAim || now < panel.AimLockUntil)
                ? panel.LocalAimAngleDeg
                : (float?)null;

            switch (panel.Archetype)
            {
                case PanelArchetype.SubCore360:
                case PanelArchetype.SubPhaseEmp:
                    DrawCoreOverlayOnDiagram(sb, state, envCenterUi, uiRx, uiRy, now, overrideAngle);
                    DrawRecentHitTick(sb, state, envCenterUi, uiRx, uiRy, now);
                    if (state.FocusMode || panel.IsDraggingAim || now < panel.AimLockUntil)
                    {
                        float aimDeg = overrideAngle ?? state.FacingAngleDeg;
                        float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, aimDeg) + 10f;
                        DrawDashedAimVector(sb, envCenterUi, aimDeg, aimR, UiBlue * (panel.IsDraggingAim ? 0.92f : 0.55f));
                    }
                    break;

                case PanelArchetype.SubDirectional:
                    DrawDirectionalOverlayOnDiagram(sb, state, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, 0, now, overrideAngle);
                    DrawRecentHitTick(sb, state, envCenterUi, uiRx, uiRy, now);
                    if (!state.FixedMode)
                    {
                        float aimDeg = overrideAngle ?? state.FacingAngleDeg;
                        float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, aimDeg) + 10f;
                        DrawDashedAimVector(sb, envCenterUi, aimDeg, aimR, UiBlue * (panel.IsDraggingAim ? 0.92f : 0.45f));
                    }
                    break;

                case PanelArchetype.SubBreachSeal:
                    DrawBreachSealOverlayOnDiagram(sb, sub, state, parentUiRect, worldBorders, uiAvgScale, now);
                    break;
            }
        }

        private static void DrawCoreOverlayOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 centerUi,
            float uiRx,
            float uiRy,
            double now,
            float? overrideAngleDeg)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float alpha);
            bool isFocused = state.FocusMode && state.ShieldDef.SupportsFocusMode;

            if (!state.IsEnabled)
            {
                DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 40, UiMutedWarm * 0.25f, 1.2f, dashed: true);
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
                    float fillDeg = Math.Max(6f, arcDeg * state.NormalizedCharge);
                    DrawUiEllipticalArcBand(sb, centerUi, innerRx, innerRy, outerRx, outerRy, facingDeg, fillDeg, 28, col * (alpha * 0.86f), 0.015f);
                }

                DrawUiEllipticalArcOutline(sb, centerUi, outerRx, outerRy, facingDeg, arcDeg, 28, UiTextBright * (alpha * 0.90f), 2.4f);
                DrawUiEllipticalSectorEndTicks(sb, centerUi, innerRx - 2f, innerRy - 2f, outerRx + 4f, outerRy + 4f, facingDeg, arcDeg, col * alpha);
            }
            else
            {
                if (!state.IsOperational)
                {
                    float blink = 0.22f + 0.30f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0));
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
            RectangleF parentUiRect,
            RectangleF worldBorders,
            Vector2 envCenterUi,
            float uiRx,
            float uiRy,
            int stackIdx,
            double now,
            float? overrideAngleDeg)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float alpha);

            if (state.Item != null && !state.Item.Removed)
            {
                Vector2 pinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(state.Item, parentUiRect, worldBorders).Center;
                DrawGlowDot(sb, pinUi, 6.5f, col * (state.IsEnabled ? 0.90f : 0.35f));
            }

            float facingDeg = ShieldMath.NormalizeAngleDeg(overrideAngleDeg ?? state.FacingAngleDeg);
            float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, state.FocusMode), 15f, 359f);

            float ringPad = 6f + (stackIdx % 3) * 5f;
            float outerRx = uiRx + ringPad;
            float outerRy = uiRy + ringPad;
            float innerRx = Math.Max(8f, outerRx - 9.0f);
            float innerRy = Math.Max(6f, outerRy - 9.0f);

            if (!state.IsEnabled)
            {
                DrawUiEllipticalArcBand(sb, envCenterUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 24, UiMutedWarm * 0.18f, 0.025f);
                return;
            }

            DrawUiEllipticalArcBand(sb, envCenterUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 24, col * (alpha * 0.25f), 0.022f);

            if (state.IsOperational && state.NormalizedCharge > 0.01f)
            {
                float fillDeg = Math.Max(5f, arcDeg * state.NormalizedCharge);
                DrawUiEllipticalArcBand(sb, envCenterUi, innerRx, innerRy, outerRx, outerRy, facingDeg, fillDeg, 24, col * (alpha * 0.85f), 0.016f);
            }

            DrawUiEllipticalArcOutline(sb, envCenterUi, outerRx, outerRy, facingDeg, arcDeg, 24, col * (alpha * 0.92f), 1.8f);
            DrawUiEllipticalSectorEndTicks(sb, envCenterUi, innerRx - 1.5f, innerRy - 1.5f, outerRx + 3.5f, outerRy + 3.5f, facingDeg, arcDeg, col * alpha);
        }

        private static void DrawBreachSealCoverageRingOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            float uiAvgScale)
        {
            if (state.Item == null || state.Item.Removed) { return; }

            Vector2 emitterUi = parentUiRect.Location + MiniMap.ScaleRectToUI(state.Item, parentUiRect, worldBorders).Center;
            float radiusWorld = state.ShieldDef.RadiusPx > 1f
                ? state.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
            float radiusUi = Math.Clamp(radiusWorld * uiAvgScale, 12f, 160f);

            Color sealCol = state.IsOperational ? UiGreen : (state.IsEnabled ? UiOrange : UiMutedWarm);
            float ringAlpha = state.IsOperational ? 0.72f : 0.30f;

            DrawGlowDot(sb, emitterUi, 7f, sealCol * (state.IsEnabled ? 0.95f : 0.40f));
            DrawUiEllipseOutline(sb, emitterUi, radiusUi, radiusUi, 36, sealCol * ringAlpha, 1.8f, dashed: false);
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

        private static void DrawBreachSealOverlayOnDiagram(
            SpriteBatch sb,
            Submarine sub,
            ShieldRuntimeState state,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            float uiAvgScale,
            double now)
        {
            if (state.Item == null || state.Item.Removed) { return; }

            DrawBreachSealCoverageRingOnDiagram(sb, state, parentUiRect, worldBorders, uiAvgScale);

            var gaps = Gap.GapList;
            if (gaps == null) { return; }

            float pulse = 0.55f + 0.45f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
            float radiusWorld = state.ShieldDef.RadiusPx > 1f
                ? state.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
            float radiusSq = radiusWorld * radiusWorld;
            Vector2 emitterWorld = state.Item.WorldPosition;

            for (int i = 0; i < gaps.Count; i++)
            {
                var gap = gaps[i];
                if (gap == null || gap.Removed || gap.Submarine != sub) { continue; }
                if (gap.IsRoomToRoom || gap.ConnectedDoor != null || gap.IsHidden || gap.Open <= 0.05f) { continue; }

                Vector2 gapUi = parentUiRect.Location + MiniMap.ScaleRectToUI(gap, parentUiRect, worldBorders).Center;
                bool inRange = Vector2.DistanceSquared(emitterWorld, gap.WorldPosition) <= radiusSq;
                bool sealedNow = inRange && state.IsOperational;

                Color gapCol = sealedNow ? UiGreen : UiRed;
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
            double now)
        {
            double age = now - state.LastHitTime;
            if (age < 0.0 || age > HitTickFadeDurationSec) { return; }

            float fade = 1f - (float)(age / HitTickFadeDurationSec);
            float alpha = fade * fade;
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

            if (CanAimDiagram(panel))
            {
                float aimDeg = panel.LocalAimAngleDeg;
                if (!panel.IsDraggingAim && now >= panel.AimLockUntil && panel.Archetype != PanelArchetype.SubConsole)
                {
                    if (ShieldStateStore.TryGet(panel.Item, out var st))
                    {
                        aimDeg = st.FacingAngleDeg;
                    }
                }
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(aimDeg))) % 360;
                string aimTxt = $"{GetLoc("shield.ui.bearing", "Bearing")}: {deg:D3}°";
                Vector2 aimSz = font.MeasureString(aimTxt);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + 8, clipRect.Bottom - aimSz.Y - 8),
                    aimTxt,
                    UiTextNormal,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);

                string hint = GetLoc("shield.ui.clickdragaim", "Click or drag diagram to aim");
                Vector2 hintSz = font.MeasureString(hint);
                if (clipRect.Width > aimSz.X + hintSz.X + 28f)
                {
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Right - hintSz.X - 8, clipRect.Bottom - hintSz.Y - 8),
                        hint,
                        UiMutedWarm,
                        backgroundColor: Color.Black * 0.75f,
                        backgroundPadding: 4,
                        font: font);
                }
            }
            else if (panel.Archetype == PanelArchetype.SubDirectional)
            {
                string lockTxt = GetLoc("shield.ui.fixedlock", "Fixed Lock");
                Vector2 lockSz = font.MeasureString(lockTxt);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + 8, clipRect.Bottom - lockSz.Y - 8),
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

            ShieldClientNet.SendOrApplyControl(
                panel.Item,
                op,
                nextVal ? 1f : 0f,
                isContinuousDrag: false,
                isDragEnd: false);
        }

        private static bool TryGetOptimisticButtonState(DiegeticPanel panel, ShieldControlOp op, out bool selected)
        {
            GUIButton? btn = op switch
            {
                ShieldControlOp.SetEnabled => panel.PowerButton,
                ShieldControlOp.SetFocusMode => panel.FocusSwitch,
                ShieldControlOp.SetOvercharge => panel.OverchargeSwitch,
                ShieldControlOp.SetFixedMode => panel.FixedSwitch,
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
                SubmarineShieldManager.GetConsoleTargetShields(panel.Item, ConsoleTargetScratch);
                if (ConsoleTargetScratch.Count == 0) { return false; }

                switch (op)
                {
                    case ShieldControlOp.SetEnabled:
                    {
                        bool hasPrimary = false;
                        bool anyPrimaryEnabled = false;
                        bool anyEnabled = false;
                        for (int i = 0; i < ConsoleTargetScratch.Count; i++)
                        {
                            var st = ConsoleTargetScratch[i];
                            if (st?.Item == null || st.Item.Removed) { continue; }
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
                        for (int i = 0; i < ConsoleTargetScratch.Count; i++)
                        {
                            var st = ConsoleTargetScratch[i];
                            if (st != null && st.ShieldDef.SupportsFocusMode && st.FocusMode) { return true; }
                        }
                        return false;
                    case ShieldControlOp.SetOvercharge:
                        for (int i = 0; i < ConsoleTargetScratch.Count; i++)
                        {
                            var st = ConsoleTargetScratch[i];
                            if (st != null && st.ShieldDef.SupportsOvercharge && st.OverchargeMode) { return true; }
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
                    if (panel.FocusSwitch != null) { panel.FocusSwitch.Selected = nextVal; }
                    SetLedState(panel.FocusLed, nextVal);
                    break;
                case ShieldControlOp.SetOvercharge:
                    if (panel.OverchargeSwitch != null) { panel.OverchargeSwitch.Selected = nextVal; }
                    SetLedState(panel.OverchargeLed, nextVal);
                    break;
                case ShieldControlOp.SetFixedMode:
                    if (panel.FixedSwitch != null) { panel.FixedSwitch.Selected = nextVal; }
                    SetLedState(panel.FixedLed, nextVal);
                    break;
            }
        }

        private static void SyncRechargeSliderVisual(DiegeticPanel panel, float authRate, double now)
        {
            var slider = panel.RechargeSlider;
            if (slider == null) { return; }

            bool userDragging = ReferenceEquals(GUIScrollBar.DraggingBar, slider) || now < panel.SliderLockUntil;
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
            UpdateSliderTrackVisual(panel, displayRate);
        }

        private static void UpdateSliderTrackVisual(DiegeticPanel panel, float rate)
        {
            int pct = (int)Math.Round(Math.Clamp(rate, 0.10f, 1.00f) * 100f);
            if (pct != panel.CacheSliderInt)
            {
                panel.CacheSliderInt = pct;
                SetTextIfChanged(panel.RechargePctText, ref panel.CacheSlider, $"{pct}%", UiBlue);
            }

            if (panel.RechargeSliderTrackFill != null)
            {
                float fillNorm = Math.Clamp((rate - 0.10f) / 0.90f, 0.04f, 1.0f);
                panel.RechargeSliderTrackFill.RectTransform.RelativeSize = new Vector2(0.92f * fillNorm, 0.34f);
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
                panel.DomeRadiusTrackFill.RectTransform.RelativeSize = new Vector2(0.92f * fillNorm, 0.34f);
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
                        ? GetLoc("shield.ui.focusmode", "Focus Mode (110°)")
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

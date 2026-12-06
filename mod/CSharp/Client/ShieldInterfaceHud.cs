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
    /// Barotrauma-native diegetic machine interface layer for all 13 Aegis Energy Shield prefabs.
    /// <list type="bullet">
    ///   <item><description>Hides <see cref="CustomInterface.uiElementContainer"/> (preserving XML <c>&lt;StatusEffect&gt;</c> host behavior) and mounts bespoke diegetic panels inside <see cref="CustomInterface.GuiFrame"/> using vanilla <c>Style.xml</c> assets (<c>InnerFrameDark</c>, <c>PowerButton</c>, <c>SwitchHorizontal</c>, <c>DeviceSliderSeeThrough</c>, <c>DeviceProgressBar</c>, <c>DigitalFrameDark</c>, <c>IndicatorLight*</c>).</description></item>
    ///   <item><description>Builds interactive submarine hull diagrams lazily via <see cref="MiniMap.CreateMiniMap(Submarine, GUIComponent, MiniMapSettings)"/> with scissored live shield overlays (360° conformal hull shells, 110° Focus Mode wedges, Bastion emitter pins/arcs, Breach-Seal 400 px coverage circles &amp; pulsing open breaches, fading crimson hit ticks) and click/drag bearing aiming.</description></item>
    ///   <item><description>Builds compact, non-intrusive native equipment HUD strips for all 5 personal / deployable shields with <c>CanBeFocused = false</c> on all decorative elements so world &amp; weapon inputs never leak.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldInterfaceHud
    {
        public static ShieldInterfaceHud? Instance { get; private set; }

        // Descendant / Barotrauma diegetic palette
        private static readonly Color ColorNominalCyan = new Color(126, 242, 255, 255);
        private static readonly Color ColorFocusCyan = new Color(165, 250, 255, 255);
        private static readonly Color ColorEmerald = new Color(79, 224, 176, 255);
        private static readonly Color ColorViolet = new Color(216, 148, 255, 255);
        private static readonly Color ColorAmber = new Color(255, 168, 66, 255);
        private static readonly Color ColorCrimson = new Color(255, 64, 82, 255);
        private static readonly Color ColorOffSlate = new Color(148, 164, 178, 255);
        private static readonly Color ColorBrightCore = new Color(236, 253, 255, 255);
        private static readonly Color ColorDigitalGreen = new Color(118, 240, 175, 255);
        private static readonly Color ColorPanelTint = new Color(225, 232, 238, 255);
        private static readonly Color ColorSubtleText = new Color(196, 212, 224, 255);
        private static readonly Color ColorMutedText = new Color(138, 154, 166, 255);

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
            public Vector2 DiagramCenterUi;

            // Interactive drag & anti-snapback guards
            public bool SuppressCallbacks;
            public bool IsDraggingAim;
            public float LocalAimAngleDeg;
            public double AimLockUntil;
            public double SliderLockUntil;
            public double PowerLockUntil;
            public double FocusLockUntil;
            public double OverchargeLockUntil;
            public double PhaseLockUntil;
            public double FixedLockUntil;
            public double SilentLockUntil;

            // Controls & status indicators
            public GUIButton? PowerButton;
            public GUITickBox? PowerLed;

            public GUIButton? FocusSwitch;
            public GUITickBox? FocusLed;

            public GUIButton? OverchargeSwitch;
            public GUITickBox? OverchargeLed;

            public GUIButton? PhaseSwitch;
            public GUITickBox? PhaseLed;

            public GUIButton? FixedSwitch;
            public GUITickBox? FixedLed;

            public GUIButton? SilentSwitch;
            public GUITickBox? SilentLed;

            public GUIButton? DischargeButton;

            public GUIScrollBar? RechargeSlider;
            public GUIFrame? RechargeSliderTrackFill;
            public GUITextBlock? RechargePctText;

            public GUIScrollBar? DomeRadiusSlider;
            public GUIFrame? DomeRadiusTrackFill;
            public GUITextBlock? DomeRadiusText;
            public float LocalDomeRadiusPx = 180f;

            public GUIProgressBar? IntegrityBar;
            public GUITextBlock? IntegrityOverlayText;

            public GUIProgressBar? SecondaryBar; // Capacitor (Console) or Phase Charge (Vanguard)
            public GUITextBlock? SecondaryOverlayText;

            public GUITickBox? CrushLed;
            public GUITextBlock? CrushText;

            public GUITextBlock? StatusBadgeText;
            public GUITextBlock? GridReadoutText;
            public GUITextBlock? CapReadoutText;
            public GUITextBlock? ExtraBadgeText;
            public GUITextBlock? AimReadoutText;

            // String caches to avoid per-frame RichString/layout allocations
            public string CacheStatus = string.Empty;
            public string CacheIntegrity = string.Empty;
            public string CacheSecondary = string.Empty;
            public string CacheGrid = string.Empty;
            public string CacheCap = string.Empty;
            public string CacheExtra = string.Empty;
            public string CacheAim = string.Empty;
            public string CacheRechargePct = string.Empty;
            public string CacheCrush = string.Empty;
        }

        private readonly ConditionalWeakTable<CustomInterface, DiegeticPanel> _panels =
            new ConditionalWeakTable<CustomInterface, DiegeticPanel>();

        private readonly List<WeakReference<GUIFrame>> _trackedRoots = new List<WeakReference<GUIFrame>>(32);
        private bool _initialized;

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            RegisterPatches(harmony);
        }

        public void OnLoadCompleted()
        {
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            for (int i = 0; i < _trackedRoots.Count; i++)
            {
                if (_trackedRoots[i].TryGetTarget(out var root) && root.RectTransform != null)
                {
                    try { root.RectTransform.Parent = null; } catch { }
                }
            }
            _trackedRoots.Clear();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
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
            // Cleanly detach any prior injected panel on GUI rebuild (e.g., resolution change)
            if (_panels.TryGetValue(ci, out var oldPanel))
            {
                if (oldPanel.RootFrame?.RectTransform != null)
                {
                    oldPanel.RootFrame.RectTransform.Parent = null;
                }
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
                BuildSubmarineMachinePanel(panel, innerSize);
            }
            else if (archetype == PanelArchetype.DeployableDome)
            {
                BuildSanctuaryDomeMachinePanel(panel, innerSize);
            }
            else
            {
                BuildPersonalStripPanel(panel, innerSize);
            }

            _panels.Add(ci, panel);
            PruneAndTrackRoot(rootFrame);

            // Populate initial frame state immediately (MiniMap itself remains lazy until first UpdateHUD)
            RefreshPanelState(panel, allowMiniMapBuild: false);
        }

        private static void ComputeInnerFrameRect(CustomInterface ci, bool isSub, out Point innerSize, out Point innerOffset)
        {
            Point frameSize = ci.GuiFrame.Rect.Size;
            Point margin = GUIStyle.ItemFrameMargin;
            Point offset = GUIStyle.ItemFrameOffset;

            if (isSub)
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

            // Compact personal & dome HUD strips: respect tight frame heights (78..132 px) without clipping
            int pw = Math.Max(150, frameSize.X - Math.Min(margin.X, 18));
            int ph = Math.Max(48, frameSize.Y - Math.Min(margin.Y, 20));
            innerSize = new Point(pw, ph);
            innerOffset = new Point(
                Math.Clamp(offset.X, -8, 8),
                Math.Clamp(offset.Y, -6, 10));
        }

        // ---- Submarine & Console Two-Column Diegetic Machine Panels ----

        private void BuildSubmarineMachinePanel(DiegeticPanel panel, Point innerSize)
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

            float leftFrac = panel.Archetype == PanelArchetype.SubConsole ? 0.54f : 0.52f;
            float rightFrac = 1.0f - leftFrac;

            // LEFT COLUMN: Dark recessed submarine MiniMap viewport + live scissored shield overlay
            var viewport = new GUIFrame(
                new RectTransform(new Vector2(leftFrac, 1.0f), splitLayout.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };
            panel.ViewportFrame = viewport;

            // Inset MiniMap host so 360-deg shield ellipses & directional arcs have breathing room around hull
            var miniMapHost = new GUIFrame(
                new RectTransform(new Vector2(0.76f, 0.68f), viewport.RectTransform, Anchor.Center),
                style: null)
            {
                CanBeFocused = false
            };
            panel.MiniMapHost = miniMapHost;

            // Interactive full-viewport overlay drawn ON TOP of the MiniMap hull diagram
            var overlay = new GUICustomComponent(
                new RectTransform(Vector2.One, viewport.RectTransform, Anchor.Center),
                onDraw: (sb, comp) => DrawSubmarineDiagramOverlay(panel, sb, comp),
                onUpdate: (dt, comp) => UpdateDiagramInteraction(panel, comp))
            {
                CanBeFocused = panel.Archetype != PanelArchetype.SubBreachSeal
            };
            panel.DiagramOverlay = overlay;

            // RIGHT COLUMN: Barotrauma machine control deck
            var deckFrame = new GUIFrame(
                new RectTransform(new Vector2(rightFrac, 1.0f), splitLayout.RectTransform),
                style: "InnerFrame",
                color: ColorPanelTint)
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

            // 1. TOP HEADER ROW: PowerButtonFrame + IndicatorLightPower + PowerButton + Status Digital Badge
            BuildPowerHeaderRow(panel, deckLayout);

            // 2. DIGITAL TELEMETRY STRIP: Grid Draw kW / Voltage % + Capacitor / Extra Readout
            BuildDigitalTelemetryRow(panel, deckLayout);

            // 3. INTEGRITY PROGRESS BAR (DeviceProgressBar)
            BuildDeviceProgressRow(
                deckLayout,
                heightFrac: panel.Archetype == PanelArchetype.SubConsole ? 0.12f : 0.13f,
                out panel.IntegrityBar,
                out panel.IntegrityOverlayText);

            // 4. ARCHETYPE-SPECIFIC CONTROL DECK
            switch (panel.Archetype)
            {
                case PanelArchetype.SubConsole:
                    // Secondary Capacitor aggregate bar
                    BuildDeviceProgressRow(
                        deckLayout,
                        heightFrac: 0.10f,
                        out panel.SecondaryBar,
                        out panel.SecondaryOverlayText);

                    // Row A: FOCUS 110° + OVERCHARGE switches
                    BuildSwitchPairRow(
                        panel,
                        deckLayout,
                        0.15f,
                        GetLoc("shield.ui.mode.focus", "FOCUS 110°"),
                        "IndicatorLightYellow",
                        out panel.FocusSwitch,
                        out panel.FocusLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil),
                        GetLoc("shield.ui.overcharge", "OVERCHARGE"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil));

                    // Row B: PHASE STEALTH switch + AIM / Fleet badge
                    BuildConsolePhaseAndAimRow(panel, deckLayout, 0.14f);

                    // Bottom: RECHARGE RATE slider
                    BuildRechargeSliderRow(panel, deckLayout, 0.16f);
                    break;

                case PanelArchetype.SubCore360:
                    // Row A: FOCUS 110° + OVERCHARGE switches
                    BuildSwitchPairRow(
                        panel,
                        deckLayout,
                        0.17f,
                        GetLoc("shield.ui.mode.focus", "FOCUS 110°"),
                        "IndicatorLightYellow",
                        out panel.FocusSwitch,
                        out panel.FocusLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil),
                        GetLoc("shield.ui.overcharge", "OVERCHARGE"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil));

                    // Row B: Crush-Depth Buffer LED status indicator
                    BuildCrushStatusRow(panel, deckLayout, 0.13f);

                    // Bottom: RECHARGE RATE slider
                    BuildRechargeSliderRow(panel, deckLayout, 0.18f);
                    break;

                case PanelArchetype.SubPhaseEmp:
                    // Row A: FOCUS 110° + PHASE STEALTH (mutually exclusive!)
                    BuildSwitchPairRow(
                        panel,
                        deckLayout,
                        0.16f,
                        GetLoc("shield.ui.mode.focus", "FOCUS 110°"),
                        "IndicatorLightYellow",
                        out panel.FocusSwitch,
                        out panel.FocusLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil),
                        GetLoc("shield.ui.mode.stealth", "PHASE STEALTH"),
                        "IndicatorLightGreen",
                        out panel.PhaseSwitch,
                        out panel.PhaseLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetPhaseMode, ref panel.PhaseLockUntil),
                        rightToolTip: GetLoc("shield.tooltip.phasestealth", "Drops idle draw to 300 kW and lowers submarine sonar/AI noise by 40%, at -60% kinetic HP (turns off Focus Mode)."));

                    // Row B: OVERCHARGE switch + EMP 0.25x / Absorb passive status badge
                    BuildPhaseOverchargeAndBadgeRow(panel, deckLayout, 0.16f);

                    // Bottom: RECHARGE RATE slider
                    BuildRechargeSliderRow(panel, deckLayout, 0.17f);
                    break;

                case PanelArchetype.SubDirectional:
                    // Row A: FIXED LOCK + OVERCHARGE switches
                    BuildSwitchPairRow(
                        panel,
                        deckLayout,
                        0.17f,
                        GetLoc("shield.ui.mode.fixed", "FIXED LOCK"),
                        "IndicatorLightYellow",
                        out panel.FixedSwitch,
                        out panel.FixedLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFixedMode, ref panel.FixedLockUntil),
                        GetLoc("shield.ui.overcharge", "OVERCHARGE"),
                        "IndicatorLightRed",
                        out panel.OverchargeSwitch,
                        out panel.OverchargeLed,
                        () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil));

                    // Row B: Digital AIM Bearing readout
                    BuildAimBadgeRow(panel, deckLayout, 0.13f);

                    // Bottom: RECHARGE RATE slider
                    BuildRechargeSliderRow(panel, deckLayout, 0.18f);
                    break;

                case PanelArchetype.SubBreachSeal:
                    // Open Breaches tactical counter + 400px radius badge
                    BuildInfoBadgeRow(panel, deckLayout, 0.22f, $"{GetLoc("shield.ui.breaches", "OPEN BREACHES")}: 0", ColorEmerald);
                    break;
            }

            deckLayout.Recalculate();
            splitLayout.Recalculate();
        }

        private void BuildPowerHeaderRow(DiegeticPanel panel, GUILayoutGroup parent)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.20f), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            // Recessed PowerButtonFrame containing LED + PowerButton
            var pwrFrame = new GUIFrame(
                new RectTransform(new Vector2(0.34f, 1.0f), row.RectTransform),
                style: "PowerButtonFrame")
            {
                CanBeFocused = false
            };

            var pwrInner = new GUILayoutGroup(
                new RectTransform(new Vector2(0.88f, 0.84f), pwrFrame.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.Center)
            {
                Stretch = false,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            var pwrLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.32f, 0.62f), pwrInner.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightPower");

            var pwrBtn = new GUIButton(
                new RectTransform(new Vector2(0.58f, 0.92f), pwrInner.RectTransform, scaleBasis: ScaleBasis.Smallest),
                string.Empty,
                style: "PowerButton")
            {
                ClickSound = GUISoundType.UISwitch,
                ToolTip = GetLoc("shield.ui.power", "POWER")
            };
            pwrBtn.OnClicked = (btn, _) =>
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetEnabled, ref panel.PowerLockUntil);
                return true;
            };

            panel.PowerLed = pwrLed;
            panel.PowerButton = pwrBtn;

            // Digital Status Display Box
            var statusFrame = new GUIFrame(
                new RectTransform(new Vector2(0.66f, 0.92f), row.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };

            panel.StatusBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.86f), statusFrame.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ColorNominalCyan,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            pwrInner.Recalculate();
            row.Recalculate();
        }

        private static void BuildDigitalTelemetryRow(DiegeticPanel panel, GUILayoutGroup parent)
        {
            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.14f), parent.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 5,
                CanBeFocused = false
            };

            var gridBox = new GUIFrame(
                new RectTransform(new Vector2(0.56f, 1.0f), row.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };
            panel.GridReadoutText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), gridBox.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ColorDigitalGreen,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            var capBox = new GUIFrame(
                new RectTransform(new Vector2(0.44f, 1.0f), row.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };
            panel.CapReadoutText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), capBox.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ColorSubtleText,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            row.Recalculate();
        }

        private static void BuildDeviceProgressRow(
            GUILayoutGroup parent,
            float heightFrac,
            out GUIProgressBar bar,
            out GUITextBlock overlayText)
        {
            bar = new GUIProgressBar(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                barSize: 1.0f,
                color: ColorNominalCyan,
                style: "DeviceProgressBar",
                showFrame: true)
            {
                CanBeFocused = false
            };

            overlayText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), bar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: Color.White,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                Shadow = true,
                CanBeFocused = false
            };
        }

        private static void BuildSwitchPairRow(
            DiegeticPanel panel,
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

            BuildSingleSwitchTile(row, 0.5f, leftLabel, leftLedStyle, out leftSwitch, out leftLed, onLeftClick, leftToolTip);
            BuildSingleSwitchTile(row, 0.5f, rightLabel, rightLedStyle, out rightSwitch, out rightLed, onRightClick, rightToolTip);
            row.Recalculate();
        }

        private static void BuildSingleSwitchTile(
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
                new RectTransform(new Vector2(1.0f, 0.42f), col.RectTransform),
                label,
                textColor: GUIStyle.TextColorNormal.Value,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            var ctrlRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.Center)
            {
                Stretch = false,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            led = CreateIndicatorLed(
                new RectTransform(new Vector2(0.26f, 0.82f), ctrlRow.RectTransform, scaleBasis: ScaleBasis.Smallest),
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
        }

        private void BuildConsolePhaseAndAimRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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

            BuildSingleSwitchTile(
                row,
                0.5f,
                GetLoc("shield.ui.mode.stealth", "PHASE STEALTH"),
                "IndicatorLightGreen",
                out panel.PhaseSwitch,
                out panel.PhaseLed,
                () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetPhaseMode, ref panel.PhaseLockUntil),
                GetLoc("shield.tooltip.phasestealth", "Drops idle draw to 300 kW and lowers submarine sonar/AI noise by 40%, at -60% kinetic HP (turns off Focus Mode)."));

            var aimTile = new GUIFrame(
                new RectTransform(new Vector2(0.5f, 1.0f), row.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };

            var aimCol = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.88f), aimTile.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.Center)
            {
                Stretch = true,
                AbsoluteSpacing = 1,
                CanBeFocused = false
            };

            panel.AimReadoutText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.54f), aimCol.RectTransform),
                $"{GetLoc("shield.ui.aim", "AIM")}: 000°",
                textColor: ColorNominalCyan,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.46f), aimCol.RectTransform),
                string.Empty,
                textColor: ColorMutedText,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            aimCol.Recalculate();
            row.Recalculate();
        }

        private void BuildPhaseOverchargeAndBadgeRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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

            BuildSingleSwitchTile(
                row,
                0.5f,
                GetLoc("shield.ui.overcharge", "OVERCHARGE"),
                "IndicatorLightRed",
                out panel.OverchargeSwitch,
                out panel.OverchargeLed,
                () => ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetOvercharge, ref panel.OverchargeLockUntil));

            var badgeTile = new GUIFrame(
                new RectTransform(new Vector2(0.5f, 1.0f), row.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.86f), badgeTile.RectTransform, Anchor.Center),
                GetLoc("shield.ui.empbonus", "EMP 0.25x / ABSORB"),
                textColor: ColorViolet,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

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
                new RectTransform(new Vector2(0.14f, 0.85f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightGreen");

            panel.CrushText = new GUITextBlock(
                new RectTransform(new Vector2(0.86f, 1.0f), row.RectTransform),
                GetLoc("shield.ui.crush360only", "CRUSH BUFFER: 360° ONLY"),
                textColor: ColorSubtleText,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            row.Recalculate();
        }

        private static void BuildInfoBadgeRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac, string initialText, Color initialColor)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };

            panel.ExtraBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), frame.RectTransform, Anchor.Center),
                initialText,
                textColor: initialColor,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
        }

        private static void BuildAimBadgeRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };

            panel.AimReadoutText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.86f), frame.RectTransform, Anchor.Center),
                $"{GetLoc("shield.ui.aim", "AIM")}: 000°",
                textColor: ColorNominalCyan,
                font: GUIStyle.DigitalFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
        }

        private static void BuildRechargeSliderRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            var box = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.88f), box.RectTransform, Anchor.Center),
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
                GetLoc("shield.ui.recharge", "RECHARGE RATE"),
                textColor: GUIStyle.TextColorNormal.Value,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.RechargePctText = new GUITextBlock(
                new RectTransform(new Vector2(0.32f, 1.0f), headerRow.RectTransform),
                "100%",
                textColor: ColorNominalCyan,
                font: GUIStyle.DigitalFont,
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

            // Colored recessed track fill behind DeviceSliderSeeThrough
            var trackFill = new GUIFrame(
                new RectTransform(new Vector2(0.92f, 0.34f), sliderHost.RectTransform, Anchor.CenterLeft)
                {
                    RelativeOffset = new Vector2(0.04f, 0f)
                },
                style: null,
                color: ColorNominalCyan * 0.55f)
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
                Step = 0.05f,
                BarScrollValue = 1.0f
            };

            slider.OnMoved = (sb, scroll) =>
            {
                if (panel.SuppressCallbacks) { return false; }
                float rate = Math.Clamp(sb.BarScrollValue, 0.10f, 1.00f);
                panel.SliderLockUntil = Timing.TotalTime + SliderPostDragGuardSec;
                UpdateSliderTrackVisual(panel, rate);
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

        // ---- Barotrauma-Native Sanctuary Dome Projector Machine Panel (500x300..620x380) ----

        private void BuildSanctuaryDomeMachinePanel(DiegeticPanel panel, Point innerSize)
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

            // LEFT COLUMN (48%): Dark recessed Dome Radius schematic preview
            var viewport = new GUIFrame(
                new RectTransform(new Vector2(0.48f, 1.0f), splitLayout.RectTransform),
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

            // RIGHT COLUMN (52%): Barotrauma machine control deck
            var deckFrame = new GUIFrame(
                new RectTransform(new Vector2(0.52f, 1.0f), splitLayout.RectTransform),
                style: "InnerFrame",
                color: ColorPanelTint)
            {
                CanBeFocused = false
            };

            var deckLayout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.94f), deckFrame.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 6,
                CanBeFocused = false
            };

            // 1. PowerButtonFrame + IndicatorLightPower + PowerButton + Digital Status Badge
            BuildPowerHeaderRow(panel, deckLayout);

            // 2. Digital Source (GRID kW / CELL % / NO BATTERY) + Power Scale readout
            BuildDigitalTelemetryRow(panel, deckLayout);

            // 3. Shield Integrity DeviceProgressBar
            BuildDeviceProgressRow(deckLayout, 0.16f, out panel.IntegrityBar, out panel.IntegrityOverlayText);

            // 4. Adjustable Radius Lever (100-280 px, step 10 px, 0.60s post-drag guard)
            BuildDomeRadiusSliderRow(panel, deckLayout, 0.28f);

            // 5. Passive dome mode badge
            BuildInfoBadgeRow(panel, deckLayout, 0.14f, GetLoc("shield.ui.dome", "180px DOME"), ColorEmerald);

            deckLayout.Recalculate();
            splitLayout.Recalculate();
        }

        private static void BuildDomeRadiusSliderRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            ShieldDefinitions.TryGet(panel.Item, out var def);
            float minR = def != null && def.MinRadiusPx > 1f ? def.MinRadiusPx : 100f;
            float maxR = def != null && def.MaxRadiusPx > minR ? def.MaxRadiusPx : 280f;
            float defR = def != null && def.RadiusPx > 1f ? Math.Clamp(def.RadiusPx, minR, maxR) : 180f;
            panel.LocalDomeRadiusPx = defR;

            string radiusTip = GetLoc("shield.tooltip.domeradius", "Adjusts dome radius (100-280 px). Larger domes draw more battery or grid power.");

            var box = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };

            var col = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.88f), box.RectTransform, Anchor.Center),
                isHorizontal: false,
                childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 3,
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
                new RectTransform(new Vector2(0.58f, 1.0f), headerRow.RectTransform),
                GetLoc("shield.ui.radius", "RADIUS"),
                textColor: GUIStyle.TextColorNormal.Value,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.CenterLeft)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.DomeRadiusText = new GUITextBlock(
                new RectTransform(new Vector2(0.42f, 1.0f), headerRow.RectTransform),
                $"{(int)Math.Round(defR)} px",
                textColor: ColorEmerald,
                font: GUIStyle.DigitalFont,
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
                color: ColorEmerald * 0.58f)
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

        // ---- Compact Personal & Deployable Dome Native Strips ----

        private void BuildPersonalStripPanel(DiegeticPanel panel, Point innerSize)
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
                    BuildPersonalTopBarRow(panel, col, 0.62f);
                    BuildPersonalFooterTextRow(panel, col, 0.38f);
                    break;

                case PanelArchetype.PersonalHelios:
                    BuildPersonalTopBarRow(panel, col, 0.46f);
                    BuildHeliosSilentRow(panel, col, 0.54f);
                    break;

                case PanelArchetype.PersonalVanguard:
                    BuildPersonalTopBarRow(panel, col, 0.38f);
                    BuildDeviceProgressRow(col, 0.22f, out panel.SecondaryBar, out panel.SecondaryOverlayText);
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
                new RectTransform(new Vector2(0.18f, 0.94f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                string.Empty,
                style: "PowerButton")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true,
                ToolTip = GetLoc("shield.ui.power", "POWER")
            };
            pwrBtn.OnClicked = (_, _) =>
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetEnabled, ref panel.PowerLockUntil);
                return true;
            };

            var pwrLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.10f, 0.68f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightPower");

            panel.PowerButton = pwrBtn;
            panel.PowerLed = pwrLed;

            panel.IntegrityBar = new GUIProgressBar(
                new RectTransform(new Vector2(0.72f, 0.92f), row.RectTransform),
                barSize: 1.0f,
                color: ColorNominalCyan,
                style: "DeviceProgressBar",
                showFrame: true)
            {
                CanBeFocused = false
            };

            panel.IntegrityOverlayText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.92f), panel.IntegrityBar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: Color.White,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                Shadow = true,
                CanBeFocused = false
            };

            row.Recalculate();
        }

        private static void BuildPersonalFooterTextRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
        {
            var frame = new GUIFrame(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };

            panel.StatusBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.88f), frame.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ColorNominalCyan,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };
        }

        private void BuildHeliosSilentRow(DiegeticPanel panel, GUILayoutGroup parent, float heightFrac)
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

            // Silent Mode toggle button + LED
            var silentWrap = new GUIFrame(
                new RectTransform(new Vector2(0.46f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = false
            };
            var silentRow = new GUILayoutGroup(
                new RectTransform(new Vector2(0.92f, 0.86f), silentWrap.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 3,
                CanBeFocused = false
            };

            panel.SilentLed = CreateIndicatorLed(
                new RectTransform(new Vector2(0.20f, 0.72f), silentRow.RectTransform, scaleBasis: ScaleBasis.Smallest),
                "IndicatorLightGreen");

            var silentLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.42f, 1.0f), silentRow.RectTransform),
                GetLoc("shield.ui.silent", "SILENT"),
                textColor: GUIStyle.TextColorNormal.Value,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            panel.SilentSwitch = new GUIButton(
                new RectTransform(new Vector2(0.38f, 0.86f), silentRow.RectTransform),
                string.Empty,
                style: "SwitchHorizontal")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true,
                ToolTip = GetLoc("shield.tooltip.silentmode", "Hides shield glow and hum so divers stay quiet near monsters. Shield still blocks damage.")
            };
            panel.SilentSwitch.OnClicked = (_, _) =>
            {
                ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetSilentMode, ref panel.SilentLockUntil);
                return true;
            };

            // Status + Cell % badge
            var statusBox = new GUIFrame(
                new RectTransform(new Vector2(0.54f, 1.0f), row.RectTransform),
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };
            panel.StatusBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.86f), statusBox.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ColorNominalCyan,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                CanBeFocused = false
            };

            silentRow.Recalculate();
            row.Recalculate();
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
                GetLoc("shield.ui.discharge", "DISCHARGE"),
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
                style: "DigitalFrameDark")
            {
                CanBeFocused = false
            };
            panel.StatusBadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.86f), cellBox.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ColorViolet,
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
                // Keep legacy checkbox container hidden and mirror GuiFrame visibility
                if (__instance.uiElementContainer != null)
                {
                    __instance.uiElementContainer.Visible = false;
                }

                // Hide Aegis-IV directional buckler HUD whenever stowed in Bag (only show when held in hand / prosthetic)
                if (panel.Archetype == PanelArchetype.PersonalDirectional && IsDirectionalShieldStowedInBag(panel.Item))
                {
                    panel.RootFrame.Visible = false;
                    if (__instance.GuiFrame != null) { __instance.GuiFrame.Visible = false; }
                    panel.IsDraggingAim = false;
                    return;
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
                if (panel.MiniMapFrame != null)
                {
                    panel.MiniMapHost.ClearChildren();
                    panel.MiniMapFrame = null;
                    panel.CachedSub = null;
                    panel.CachedDockCount = -1;
                }
                return;
            }

            Point hostSize = panel.MiniMapHost.Rect.Size;
            if (hostSize.X < 24 || hostSize.Y < 24) { return; }

            int dockCount = CountDockedSubmarines(sub);
            bool needsRebuild =
                panel.MiniMapFrame == null ||
                !ReferenceEquals(panel.CachedSub, sub) ||
                panel.CachedDockCount != dockCount ||
                panel.CachedMiniMapHostSize != hostSize;

            if (!needsRebuild) { return; }

            panel.MiniMapHost.ClearChildren();
            panel.MiniMapFrame = null;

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

            // Status digital badge
            string statusLine = FormatStatusLine(state, status, out Color statusCol);
            SetTextIfChanged(panel.StatusBadgeText, ref panel.CacheStatus, statusLine, statusCol);

            // Grid kW + Voltage %
            float kw = ResolveDisplayPowerKw(panel.Item, state);
            int voltPct = ResolveDisplayVoltagePct(panel.Item, state);
            string gridLine = $"{kw.ToString("N0", CultureInfo.InvariantCulture)} kW  {voltPct}% V";
            Color gridCol = status == ShieldStatusKind.LowVoltage ? ColorAmber : (state.IsEnabled ? ColorDigitalGreen : ColorMutedText);
            SetTextIfChanged(panel.GridReadoutText, ref panel.CacheGrid, gridLine, gridCol);

            // Capacitor % or DIRECT GRID
            string lblCap = GetLoc("shield.ui.capacitor", "CAPACITOR");
            string capLine = state.LinkedCapacitorChargePct >= 0f
                ? $"{lblCap} {(int)Math.Round(state.LinkedCapacitorChargePct)}%"
                : GetLoc("shield.ui.directgrid", "DIRECT GRID");
            Color capCol = state.LinkedCapacitorChargePct >= 0f
                ? (state.LinkedCapacitorChargePct < 20f ? ColorAmber : ColorNominalCyan)
                : ColorMutedText;
            SetTextIfChanged(panel.CapReadoutText, ref panel.CacheCap, capLine, capCol);

            // Integrity DeviceProgressBar
            float pct = state.NormalizedCharge;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = pct;
                panel.IntegrityBar.Color = GetIntegrityBarColor(state, status);
            }
            string integrityLine = $"{(int)Math.Round(state.CurrentHp)} / {(int)Math.Round(state.MaxHp)}  ({(int)Math.Round(pct * 100f)}%)";
            SetTextIfChanged(panel.IntegrityOverlayText, ref panel.CacheIntegrity, integrityLine, Color.White);

            // Focus switch
            if (panel.FocusSwitch != null && now >= panel.FocusLockUntil)
            {
                bool focus = state.FocusMode && state.ShieldDef.SupportsFocusMode;
                panel.FocusSwitch.Selected = focus;
                panel.FocusSwitch.Enabled = state.ShieldDef.SupportsFocusMode;
                SetLedState(panel.FocusLed, focus);
            }

            // Overcharge switch
            if (panel.OverchargeSwitch != null && now >= panel.OverchargeLockUntil)
            {
                bool oc = state.OverchargeMode && state.ShieldDef.SupportsOvercharge;
                panel.OverchargeSwitch.Selected = oc;
                panel.OverchargeSwitch.Enabled = state.ShieldDef.SupportsOvercharge;
                SetLedState(panel.OverchargeLed, oc);
            }

            // Phase Stealth switch
            if (panel.PhaseSwitch != null && now >= panel.PhaseLockUntil)
            {
                bool ph = state.PhaseMode && state.ShieldDef.SupportsPhaseMode;
                panel.PhaseSwitch.Selected = ph;
                panel.PhaseSwitch.Enabled = state.ShieldDef.SupportsPhaseMode;
                SetLedState(panel.PhaseLed, ph);
            }

            // Fixed Quadrant Lock switch
            if (panel.FixedSwitch != null && now >= panel.FixedLockUntil)
            {
                panel.FixedSwitch.Selected = state.FixedMode;
                SetLedState(panel.FixedLed, state.FixedMode);
            }

            // Crush-Depth Buffer LED on Aegis-360
            if (panel.Archetype == PanelArchetype.SubCore360 && panel.CrushText != null)
            {
                bool crushReady = ShieldMath.CanBufferCrushDepth(state.ShieldDef, state.IsEnabled, state.IsOperational, state.FocusMode);
                SetLedState(panel.CrushLed, crushReady);
                string crushLabel = state.FocusMode
                    ? GetLoc("shield.ui.crush360only", "CRUSH BUFFER: 360° ONLY")
                    : GetLoc("shield.ui.crushready", "CRUSH +500m READY");
                Color crushCol = crushReady ? ColorEmerald : (state.FocusMode ? ColorAmber : ColorMutedText);
                SetTextIfChanged(panel.CrushText, ref panel.CacheCrush, crushLabel, crushCol);
            }

            // Directional Aim digital readout
            if (panel.Archetype == PanelArchetype.SubDirectional && panel.AimReadoutText != null)
            {
                float dispAngle = (panel.IsDraggingAim || now < panel.AimLockUntil)
                    ? panel.LocalAimAngleDeg
                    : state.FacingAngleDeg;
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(dispAngle))) % 360;
                string modeStr = state.FixedMode
                    ? GetLoc("shield.ui.mode.fixed", "FIXED LOCK")
                    : GetLoc("shield.ui.mode.steer", "STEERABLE");
                string aimLine = $"{GetLoc("shield.ui.aim", "AIM")}: {deg:D3}°  [{modeStr}]";
                SetTextIfChanged(panel.AimReadoutText, ref panel.CacheAim, aimLine, state.FixedMode ? ColorAmber : ColorNominalCyan);
            }

            // Phase-Null EMP badge
            if (panel.Archetype == PanelArchetype.SubPhaseEmp && panel.ExtraBadgeText != null)
            {
                string modeTag = state.PhaseMode
                    ? GetLoc("shield.ui.mode.stealth", "PHASE STEALTH")
                    : (state.FocusMode ? GetLoc("shield.ui.mode.focus", "FOCUS 110°") : GetLoc("shield.ui.empbonus", "EMP 0.25x / ABSORB"));
                Color modeCol = state.PhaseMode ? ColorViolet : (state.FocusMode ? ColorFocusCyan : ColorNominalCyan);
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, modeTag, modeCol);
            }

            // Breach-Seal open breaches counter
            if (panel.Archetype == PanelArchetype.SubBreachSeal && panel.ExtraBadgeText != null)
            {
                int openInRadius = CountOpenExteriorGapsNear(panel.Item, state);
                int displayCount = Math.Max(state.ActiveSealedBreachCount, openInRadius);
                string breachLine = $"{GetLoc("shield.ui.breaches", "OPEN BREACHES")}: {displayCount}";
                Color breachCol = displayCount > 0 ? (state.IsOperational ? ColorEmerald : ColorCrimson) : ColorMutedText;
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, breachLine, breachCol);
            }

            // Recharge Rate slider (respecting active drag + 0.6s post-drag guard)
            SyncRechargeSliderVisual(panel, state.RechargeRatePct, now);
        }

        private static void RefreshConsolePanel(DiegeticPanel panel)
        {
            double now = Timing.TotalTime;
            Submarine? sub = panel.Item.Submarine;

            int totalCount = 0;
            int onlineCount = 0;
            int enabledPrimaryCount = 0;
            int enabledAnyCount = 0;
            int coreCount = 0;
            int arcCount = 0;
            int sealCount = 0;
            bool hasFocusCapable = false;
            bool anyFocus = false;
            bool hasOverchargeCapable = false;
            bool anyOvercharge = false;
            bool hasPhaseCapable = false;
            bool anyPhase = false;
            float totalHp = 0f;
            float totalMaxHp = 0f;
            float totalKw = 0f;
            float capSum = 0f;
            int capCount = 0;
            float rateSum = 0f;
            int rateCount = 0;
            float firstAimAngle = panel.LocalAimAngleDeg;
            bool foundAimAngle = false;

            if (sub != null && !sub.Removed)
            {
                var subShields = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }

                    totalCount++;
                    if (st.IsOperational) { onlineCount++; }
                    if (st.IsEnabled) { enabledPrimaryCount++; enabledAnyCount++; }

                    if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { arcCount++; }
                    else { coreCount++; }

                    if (st.ShieldDef.SupportsFocusMode)
                    {
                        hasFocusCapable = true;
                        if (st.FocusMode) { anyFocus = true; }
                    }
                    if (st.ShieldDef.SupportsOvercharge)
                    {
                        hasOverchargeCapable = true;
                        if (st.OverchargeMode) { anyOvercharge = true; }
                    }
                    if (st.ShieldDef.SupportsPhaseMode)
                    {
                        hasPhaseCapable = true;
                        if (st.PhaseMode) { anyPhase = true; }
                    }

                    if (!foundAimAngle && (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional || st.FocusMode))
                    {
                        firstAimAngle = st.FacingAngleDeg;
                        foundAimAngle = true;
                    }

                    totalHp += st.CurrentHp;
                    totalMaxHp += st.MaxHp;
                    totalKw += ResolveDisplayPowerKw(st.Item, st);
                    rateSum += Math.Clamp(st.RechargeRatePct, 0.1f, 1.0f);
                    rateCount++;

                    if (st.LinkedCapacitorChargePct >= 0f)
                    {
                        capSum += st.LinkedCapacitorChargePct;
                        capCount++;
                    }
                }

                var seals = ShieldStateStore.ActiveBreachSeals;
                for (int i = 0; i < seals.Count; i++)
                {
                    var st = seals[i];
                    if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }

                    totalCount++;
                    sealCount++;
                    if (st.IsOperational) { onlineCount++; }
                    if (st.IsEnabled) { enabledAnyCount++; }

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

            // Status header
            string statusLine;
            Color statusCol;
            if (totalCount == 0)
            {
                statusLine = GetLoc("shield.ui.nodetectedshields", "NO SUBMARINE SHIELDS DETECTED");
                statusCol = ColorMutedText;
            }
            else if (onlineCount > 0)
            {
                statusLine = $"{onlineCount}/{totalCount} {GetLoc("shield.ui.status.online", "ONLINE")}";
                statusCol = anyOvercharge ? ColorBrightCore : (anyPhase ? ColorViolet : ColorNominalCyan);
            }
            else
            {
                statusLine = GetLoc("shield.ui.status.off", "OFF (STANDBY)");
                statusCol = ColorOffSlate;
            }
            SetTextIfChanged(panel.StatusBadgeText, ref panel.CacheStatus, statusLine, statusCol);

            // Digital Grid kW + Fleet count
            string gridLine = $"{totalKw.ToString("N0", CultureInfo.InvariantCulture)} kW";
            SetTextIfChanged(panel.GridReadoutText, ref panel.CacheGrid, gridLine, totalKw > 1f ? ColorDigitalGreen : ColorMutedText);

            string fleetStr = $"{GetLoc("shield.ui.fleet", "FLEET")}: {coreCount}C/{arcCount}A/{sealCount}S";
            SetTextIfChanged(panel.CapReadoutText, ref panel.CacheCap, fleetStr, ColorSubtleText);

            // Aggregate Integrity Bar
            float avgPct = totalMaxHp > 1f ? Math.Clamp(totalHp / totalMaxHp, 0f, 1f) : 0f;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = avgPct;
                panel.IntegrityBar.Color = totalCount == 0 || onlineCount == 0
                    ? ColorOffSlate
                    : (avgPct < 0.15f ? ColorCrimson : (avgPct < 0.40f ? ColorAmber : ColorNominalCyan));
            }
            string integrityLine = totalCount > 0
                ? $"{GetLoc("shield.ui.integrity", "INTEGRITY")}: {(int)Math.Round(totalHp)} / {(int)Math.Round(totalMaxHp)} ({(int)Math.Round(avgPct * 100f)}%)"
                : $"{GetLoc("shield.ui.integrity", "INTEGRITY")}: --";
            SetTextIfChanged(panel.IntegrityOverlayText, ref panel.CacheIntegrity, integrityLine, Color.White);

            // Aggregate Capacitor Bar
            float capAvgPct = capCount > 0 ? Math.Clamp(capSum / capCount, 0f, 100f) : -1f;
            if (panel.SecondaryBar != null)
            {
                panel.SecondaryBar.BarSize = capAvgPct >= 0f ? capAvgPct / 100f : 0f;
                panel.SecondaryBar.Color = capAvgPct < 0f
                    ? ColorOffSlate
                    : (capAvgPct < 20f ? ColorAmber : ColorEmerald);
            }
            string capBarLine = capAvgPct >= 0f
                ? $"{GetLoc("shield.ui.capacitor", "CAPACITOR")}: {(int)Math.Round(capAvgPct)}%"
                : GetLoc("shield.ui.directgrid", "DIRECT GRID");
            SetTextIfChanged(panel.SecondaryOverlayText, ref panel.CacheSecondary, capBarLine, capAvgPct >= 0f ? Color.White : ColorMutedText);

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
            if (panel.PhaseSwitch != null && now >= panel.PhaseLockUntil)
            {
                panel.PhaseSwitch.Enabled = hasPhaseCapable;
                panel.PhaseSwitch.Selected = anyPhase;
                SetLedState(panel.PhaseLed, anyPhase);
            }

            // Aim readout + active mode badge
            if (!foundAimAngle &&
                SubmarineShieldManager.TryGetConsoleState(panel.Item, out _, out _, out _, out _, out float consoleFacing, out _))
            {
                firstAimAngle = consoleFacing;
            }
            if (!panel.IsDraggingAim && now >= panel.AimLockUntil)
            {
                panel.LocalAimAngleDeg = firstAimAngle;
            }
            float dispAngle = (panel.IsDraggingAim || now < panel.AimLockUntil)
                ? panel.LocalAimAngleDeg
                : firstAimAngle;
            int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(dispAngle))) % 360;
            SetTextIfChanged(panel.AimReadoutText, ref panel.CacheAim, $"{GetLoc("shield.ui.aim", "AIM")}: {deg:D3}°", ColorNominalCyan);

            string modeBadge = anyOvercharge
                ? GetLoc("shield.ui.overcharge", "OVERCHARGE")
                : (anyPhase
                    ? GetLoc("shield.ui.mode.stealth", "PHASE STEALTH")
                    : (anyFocus ? GetLoc("shield.ui.mode.focus", "FOCUS 110°") : GetLoc("shield.ui.mode.360", "360° BUBBLE")));
            SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, modeBadge, anyOvercharge ? ColorBrightCore : (anyPhase ? ColorViolet : ColorSubtleText));

            // Fleet recharge rate slider
            float avgRate = rateCount > 0 ? Math.Clamp(rateSum / rateCount, 0.1f, 1.0f) : 1.0f;
            SyncRechargeSliderVisual(panel, avgRate, now);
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

            // Primary HP bar
            float pct = state.NormalizedCharge;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = pct;
                panel.IntegrityBar.Color = GetIntegrityBarColor(state, status);
            }
            string hpLine = $"{(int)Math.Round(state.CurrentHp)}/{(int)Math.Round(state.MaxHp)} ({(int)Math.Round(pct * 100f)}%)";
            SetTextIfChanged(panel.IntegrityOverlayText, ref panel.CacheIntegrity, hpLine, Color.White);

            // Battery cell charge %
            float cellPct = GetContainedBatteryPct(panel.Item);
            string lblCell = GetLoc("shield.ui.cell", "CELL");
            string cellStr = cellPct >= 0f ? $"{lblCell} {(int)Math.Round(cellPct)}%" : $"{lblCell} --";

            string statusShort = FormatShortPersonalStatus(state, status, out Color statusCol);

            switch (panel.Archetype)
            {
                case PanelArchetype.PersonalDirectional:
                    bool aiming = ShieldControlDispatcher.IsCharacterAiming(Character.Controlled) || state.IsAimProjecting;
                    string dirStatus = statusShort;
                    Color dirCol = statusCol;
                    if (state.ShieldDef.AutoActivateOnAim &&
                        status == ShieldStatusKind.Online &&
                        !aiming)
                    {
                        dirStatus = GetLoc("shield.ui.aimhold", "HOLD RMB TO AIM");
                        dirCol = ColorSubtleText;
                    }
                    string dirLine = $"{dirStatus} | {cellStr}";
                    SetTextIfChanged(panel.StatusBadgeText, ref panel.CacheStatus, dirLine, dirCol);
                    break;

                case PanelArchetype.PersonalHelios:
                    if (panel.SilentSwitch != null && now >= panel.SilentLockUntil)
                    {
                        panel.SilentSwitch.Selected = state.SilentMode;
                        SetLedState(panel.SilentLed, state.SilentMode);
                    }
                    string heliosLine = $"{statusShort} | {cellStr}";
                    SetTextIfChanged(panel.StatusBadgeText, ref panel.CacheStatus, heliosLine, statusCol);
                    break;

                case PanelArchetype.PersonalVanguard:
                    float maxPhase = Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
                    float phaseNorm = Math.Clamp(state.PhaseCharge / maxPhase, 0f, 1f);
                    if (panel.SecondaryBar != null)
                    {
                        panel.SecondaryBar.BarSize = phaseNorm;
                        panel.SecondaryBar.Color = state.PhaseCharge >= 35f ? ColorViolet : new Color(130, 88, 175, 255);
                    }
                    string phaseStr = $"{GetLoc("shield.ui.phasecharge", "PHASE CHARGE")}: {(int)Math.Round(phaseNorm * 100f)}%";
                    SetTextIfChanged(panel.SecondaryOverlayText, ref panel.CacheSecondary, phaseStr, Color.White);

                    bool canDischarge = state.IsEnabled && state.HasPower && !state.IsEmpDisrupted && !state.IsInterferenceDisabled && state.PhaseCharge >= 35f;
                    if (panel.DischargeButton != null)
                    {
                        panel.DischargeButton.Enabled = canDischarge;
                        panel.DischargeButton.Selected = canDischarge;
                    }
                    string vanguardFooter = (status == ShieldStatusKind.NoBattery || status == ShieldStatusKind.Interference || status == ShieldStatusKind.EmpDisrupted)
                        ? statusShort
                        : cellStr;
                    Color vanguardFooterCol = (status == ShieldStatusKind.NoBattery || status == ShieldStatusKind.Interference)
                        ? statusCol
                        : (cellPct >= 0f && cellPct < 15f ? ColorAmber : ColorViolet);
                    SetTextIfChanged(panel.StatusBadgeText, ref panel.CacheStatus, vanguardFooter, vanguardFooterCol);
                    break;
            }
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
            SetTextIfChanged(panel.StatusBadgeText, ref panel.CacheStatus, statusLine, statusCol);

            // Live power source check using real electrical grid (never broken Powered.Voltage on unwired 0 kW!)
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

            string sourceText;
            Color sourceCol;
            if (gridPowered)
            {
                float kw = state.IsEnabled ? ResolveDisplayPowerKw(panel.Item, state) : 0f;
                sourceText = $"GRID {kw.ToString("N0", CultureInfo.InvariantCulture)} kW";
                sourceCol = state.IsEnabled ? ColorDigitalGreen : ColorMutedText;
            }
            else if (cellPct > 0.1f)
            {
                sourceText = $"{GetLoc("shield.ui.cell", "CELL")} {(int)Math.Round(cellPct)}%";
                sourceCol = cellPct < 20f ? ColorAmber : ColorEmerald;
            }
            else
            {
                sourceText = GetLoc("shield.ui.status.nobattery", "NO BATTERY");
                sourceCol = ColorAmber;
            }
            SetTextIfChanged(panel.GridReadoutText, ref panel.CacheGrid, sourceText, sourceCol);

            string scaleText = $"{GetLoc("shield.ui.powerscale", "PWR SCALE")} {pwrScale.ToString("F2", CultureInfo.InvariantCulture)}x";
            SetTextIfChanged(panel.CapReadoutText, ref panel.CacheCap, scaleText, pwrScale > 1.35f ? ColorAmber : ColorSubtleText);

            float pct = state.NormalizedCharge;
            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = pct;
                panel.IntegrityBar.Color = GetIntegrityBarColor(state, status);
            }
            string hpLine = $"{(int)Math.Round(state.CurrentHp)} / {(int)Math.Round(state.MaxHp)}  ({(int)Math.Round(pct * 100f)}%)";
            SetTextIfChanged(panel.IntegrityOverlayText, ref panel.CacheIntegrity, hpLine, Color.White);

            // Sync Radius slider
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

            string badgeLine = $"{(int)Math.Round(liveRadius)}px {GetLoc("shield.ui.dome", "180px DOME").Replace("180px ", string.Empty)}";
            SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, badgeLine, state.IsOperational ? ColorEmerald : ColorMutedText);
        }

        private static void UpdateDomeRadiusTrackVisual(DiegeticPanel panel, float radiusPx, float minR, float maxR)
        {
            SetTextIfChanged(panel.DomeRadiusText, ref panel.CacheRechargePct, $"{(int)Math.Round(radiusPx)} px", ColorEmerald);
            if (panel.DomeRadiusTrackFill != null)
            {
                float fillNorm = Math.Clamp((radiusPx - minR) / Math.Max(1f, maxR - minR), 0.04f, 1.0f);
                panel.DomeRadiusTrackFill.RectTransform.RelativeSize = new Vector2(0.92f * fillNorm, 0.34f);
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

                Vector2 center = new Vector2(clipRect.Center.X, clipRect.Top + (clipRect.Height - 18) * 0.5f);
                float maxPreviewR = Math.Max(18f, Math.Min(clipRect.Width - 24, clipRect.Height - 40) * 0.46f);
                float minPreviewR = maxPreviewR * (minR / maxR);
                float curPreviewR = maxPreviewR * (curR / maxR);

                // Grid crosshair & max/min radius reference rings
                DrawDiagramGridCrosshair(sb, clipRect, center);
                DrawUiEllipseOutline(sb, center, maxPreviewR, maxPreviewR, 44, ColorMutedText * 0.35f, 1.2f, dashed: true);
                DrawUiEllipseOutline(sb, center, minPreviewR, minPreviewR, 32, ColorMutedText * 0.22f, 1.0f, dashed: true);

                // Live dome circle preview
                var status = state.GetStatusKind();
                Color domeCol = status switch
                {
                    ShieldStatusKind.Off => ColorOffSlate,
                    ShieldStatusKind.NoBattery => ColorAmber,
                    ShieldStatusKind.LowVoltage => ColorAmber,
                    ShieldStatusKind.Collapsed => ColorCrimson,
                    ShieldStatusKind.EmpDisrupted => ColorViolet,
                    _ => ColorEmerald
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

                // Central pylon beacon dot
                DrawGlowDot(sb, center, 7.5f, domeCol * (state.IsEnabled ? 0.95f : 0.45f));

                // Bottom captions: RADIUS + PWR SCALE
                var font = GUIStyle.SmallFont;
                if (font != null)
                {
                    string radTxt = $"{GetLoc("shield.ui.radius", "RADIUS")}: {(int)Math.Round(curR)} px";
                    GUI.DrawString(sb, new Vector2(clipRect.Left + 8, clipRect.Bottom - 20), radTxt, domeCol * 0.95f, font: font);

                    string pwrTxt = $"{GetLoc("shield.ui.powerscale", "PWR SCALE")}: {pwrScale.ToString("F2", CultureInfo.InvariantCulture)}x";
                    Vector2 pwrSz = font.MeasureString(pwrTxt);
                    if (clipRect.Width > pwrSz.X + 110f)
                    {
                        GUI.DrawString(sb, new Vector2(clipRect.Right - pwrSz.X - 8, clipRect.Bottom - 20), pwrTxt, ColorSubtleText * 0.90f, font: font);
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

            // Aegis-360 & Phase-Null allow aiming directly (especially when in 110° Focus Mode or pre-aiming)
            return state.ShieldDef.SupportsFocusMode;
        }

        private static void UpdateDiagramInteraction(DiegeticPanel panel, GUICustomComponent comp)
        {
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
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nodetectedshields", "NO SUBMARINE SHIELDS DETECTED"), ColorMutedText);
                return;
            }

            // Compute exact MiniMap worldBorders & UI rect matching vanilla MiniMap.CreateMiniMap / MiniMap.DrawHUDFront
            Rectangle dockedBorders = sub.GetDockedBorders(allowDifferentTeam: false);
            dockedBorders.Location += sub.WorldPosition.ToPoint();
            RectangleF worldBorders = dockedBorders;
            RectangleF parentUiRect = panel.MiniMapFrame != null && panel.MiniMapFrame.Rect.Width > 8 && panel.MiniMapFrame.Rect.Height > 8
                ? (RectangleF)panel.MiniMapFrame.Rect
                : (RectangleF)(panel.MiniMapHost?.Rect ?? clipRect);

            // Compute submarine shield envelope in UI pixels via Barotrauma's MiniMap.ScaleRectToUI
            // (ScaleRectToUI passes skipOffset: true, returning coordinates relative to (0,0) -> add parentUiRect.Location)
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

            // Clip all vector overlays strictly inside the dark viewport frame (matching MiniMap.DrawHUDFront)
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

                // Bottom-left AIM / bottom-right click-to-aim caption inside viewport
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
            int drawnCount = 0;
            var subShields = ShieldStateStore.ActiveSubShields;
            int dirIndex = 0;

            for (int i = 0; i < subShields.Count; i++)
            {
                var st = subShields[i];
                if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }
                drawnCount++;

                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    DrawDirectionalOverlayOnDiagram(sb, st, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, dirIndex++, now, overrideAngleDeg: null);
                }
                else
                {
                    DrawCoreOverlayOnDiagram(sb, st, envCenterUi, uiRx, uiRy, now, overrideAngleDeg: null);
                }
                DrawRecentHitTick(sb, st, envCenterUi, uiRx, uiRy, now);
            }

            var seals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < seals.Count; i++)
            {
                var st = seals[i];
                if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }
                drawnCount++;
                DrawBreachSealOverlayOnDiagram(sb, sub, st, parentUiRect, worldBorders, uiAvgScale, now);
            }

            if (drawnCount == 0)
            {
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nodetectedshields", "NO SUBMARINE SHIELDS DETECTED"), ColorMutedText);
                return;
            }

            // Draw dashed interactive aiming vector while dragging (or right after drag)
            if (panel.IsDraggingAim || now < panel.AimLockUntil)
            {
                float aimR = Math.Max(uiRx, uiRy) + 12f;
                DrawDashedAimVector(sb, envCenterUi, panel.LocalAimAngleDeg, aimR, ColorFocusCyan * 0.85f);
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
                        DrawDashedAimVector(sb, envCenterUi, aimDeg, aimR, ColorFocusCyan * (panel.IsDraggingAim ? 0.90f : 0.55f));
                    }
                    break;

                case PanelArchetype.SubDirectional:
                    DrawDirectionalOverlayOnDiagram(sb, state, parentUiRect, worldBorders, envCenterUi, uiRx, uiRy, 0, now, overrideAngle);
                    DrawRecentHitTick(sb, state, envCenterUi, uiRx, uiRy, now);
                    if (!state.FixedMode)
                    {
                        float aimDeg = overrideAngle ?? state.FacingAngleDeg;
                        float aimR = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, aimDeg) + 10f;
                        DrawDashedAimVector(sb, envCenterUi, aimDeg, aimR, ColorNominalCyan * (panel.IsDraggingAim ? 0.92f : 0.45f));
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
                // Dim dashed standby envelope outline
                DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 40, ColorOffSlate * 0.25f, 1.2f, dashed: true);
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

                // Conformal elliptical 110° backing band + charge-filled concentrated wedge
                DrawUiEllipticalArcBand(sb, centerUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 28, col * (alpha * 0.26f), 0.02f);
                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(6f, arcDeg * state.NormalizedCharge);
                    DrawUiEllipticalArcBand(sb, centerUi, innerRx, innerRy, outerRx, outerRy, facingDeg, fillDeg, 28, col * (alpha * 0.86f), 0.015f);
                }

                // Bright outer conformal rim & radial sector boundary ticks
                DrawUiEllipticalArcOutline(sb, centerUi, outerRx, outerRy, facingDeg, arcDeg, 28, ColorBrightCore * (alpha * 0.90f), 2.4f);
                DrawUiEllipticalSectorEndTicks(sb, centerUi, innerRx - 2f, innerRy - 2f, outerRx + 4f, outerRy + 4f, facingDeg, arcDeg, col * alpha);
            }
            else
            {
                // Full 360° conformal hull shield envelope
                if (!state.IsOperational)
                {
                    float blink = 0.22f + 0.30f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0));
                    DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 44, col * blink, 2.0f, dashed: true);
                    return;
                }

                DrawUiEllipseOutline(sb, centerUi, uiRx + 2f, uiRy + 2f, 44, col * (alpha * 0.26f), 6.0f, dashed: false);
                DrawUiEllipseOutline(sb, centerUi, uiRx, uiRy, 44, col * (alpha * 0.88f), 2.2f, dashed: false);

                if (state.PhaseMode)
                {
                    float wave = (float)((now * 0.45) % 1.0);
                    DrawUiEllipseOutline(sb, centerUi, uiRx * (0.85f + 0.15f * wave), uiRy * (0.85f + 0.15f * wave), 36, ColorViolet * ((1f - wave) * 0.45f), 1.4f, dashed: false);
                }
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

            // Emitter hardware mount pin on the submarine silhouette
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
                DrawUiEllipticalArcBand(sb, envCenterUi, innerRx, innerRy, outerRx, outerRy, facingDeg, arcDeg, 24, ColorOffSlate * 0.18f, 0.025f);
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

            Vector2 emitterUi = parentUiRect.Location + MiniMap.ScaleRectToUI(state.Item, parentUiRect, worldBorders).Center;
            float radiusWorld = state.ShieldDef.RadiusPx > 1f
                ? state.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
            float radiusUi = Math.Clamp(radiusWorld * uiAvgScale, 12f, 160f);

            Color sealCol = state.IsOperational ? ColorEmerald : (state.IsEnabled ? ColorAmber : ColorOffSlate);
            float ringAlpha = state.IsOperational ? 0.72f : 0.30f;

            // Emitter location pin & 400 px coverage circle
            DrawGlowDot(sb, emitterUi, 7f, sealCol * (state.IsEnabled ? 0.95f : 0.40f));
            ShapeExtensions.DrawCircle(sb, emitterUi, radiusUi, 36, sealCol * ringAlpha, 1.8f);
            ShapeExtensions.DrawCircle(sb, emitterUi, Math.Max(4f, radiusUi - 3f), 36, sealCol * (ringAlpha * 0.28f), 4.0f);

            // Highlight open exterior hull gaps (pulsing emerald if sealed in range, pulsing crimson if unsealed)
            var gaps = Gap.GapList;
            if (gaps == null) { return; }

            float pulse = 0.55f + 0.45f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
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

                Color gapCol = sealedNow ? ColorEmerald : ColorCrimson;
                DrawGlowDot(sb, gapUi, 6.5f + pulse * 3f, gapCol * pulse);
                ShapeExtensions.DrawCircle(sb, gapUi, 6f + pulse * 4f, 16, gapCol * (0.85f * pulse), 1.6f);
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
            GUI.DrawLine(sb, pInner, pOuter, ColorCrimson * alpha, width: 3.0f);
            DrawGlowDot(sb, centerUi + dir * (r + 3f), 7f * (0.6f + 0.4f * fade), ColorCrimson * alpha);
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
                string aimTxt = $"{GetLoc("shield.ui.aim", "AIM")}: {deg:D3}°";
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + 8, clipRect.Bottom - 20),
                    aimTxt,
                    ColorNominalCyan * 0.90f,
                    font: font);

                string hint = GetLoc("shield.ui.clicktoaim", "Click / drag diagram to aim");
                Vector2 hintSize = font.MeasureString(hint);
                if (clipRect.Width > hintSize.X + 95f)
                {
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Right - hintSize.X - 8, clipRect.Bottom - 20),
                        hint,
                        ColorMutedText * 0.85f,
                        font: font);
                }
            }
            else if (panel.Archetype == PanelArchetype.SubDirectional)
            {
                string lockTxt = GetLoc("shield.ui.mode.fixed", "FIXED LOCK");
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + 8, clipRect.Bottom - 20),
                    lockTxt,
                    ColorAmber * 0.90f,
                    font: font);
            }
        }

        private static void DrawCenteredDiagramNote(SpriteBatch sb, Rectangle rect, string text, Color color)
        {
            var font = GUIStyle.SmallFont;
            if (font == null || string.IsNullOrEmpty(text)) { return; }
            Vector2 sz = font.MeasureString(text);
            Vector2 pos = rect.Center.ToVector2() - sz * 0.5f;
            GUI.DrawString(sb, pos, text, color, font: font);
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

            // Arrowhead tip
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
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;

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
                ShapeExtensions.DrawCircle(sb, pos, radius, 12, color, 2.0f);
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

        // ---- Control Toggle Helpers ----

        private static void ToggleConsoleOrShieldFlag(DiegeticPanel panel, ShieldControlOp op, ref double lockUntil)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            bool currentVal = ReadCurrentToggleState(panel, op);
            bool nextVal = !currentVal;
            lockUntil = Timing.TotalTime + SwitchPostClickGuardSec;

            // Immediate tactile visual response (confirmed/corrected on next server delta sync)
            ApplyOptimisticToggleVisual(panel, op, nextVal);

            ShieldClientNet.SendOrApplyControl(
                panel.Item,
                op,
                nextVal ? 1f : 0f,
                isContinuousDrag: false,
                isDragEnd: false);
        }

        private static bool ReadCurrentToggleState(DiegeticPanel panel, ShieldControlOp op)
        {
            if (panel.Archetype == PanelArchetype.SubConsole)
            {
                Submarine? sub = panel.Item.Submarine;
                if (sub == null || sub.Removed) { return false; }

                switch (op)
                {
                    case ShieldControlOp.SetEnabled:
                        return HasAnySubShieldMatching(sub, s => s.IsEnabled, preferNonBreachSeal: true);
                    case ShieldControlOp.SetFocusMode:
                        return HasAnySubShieldMatching(sub, s => s.ShieldDef.SupportsFocusMode && s.FocusMode, preferNonBreachSeal: false);
                    case ShieldControlOp.SetOvercharge:
                        return HasAnySubShieldMatching(sub, s => s.ShieldDef.SupportsOvercharge && s.OverchargeMode, preferNonBreachSeal: false);
                    case ShieldControlOp.SetPhaseMode:
                        return HasAnySubShieldMatching(sub, s => s.ShieldDef.SupportsPhaseMode && s.PhaseMode, preferNonBreachSeal: false);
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
                ShieldControlOp.SetPhaseMode => state.PhaseMode,
                ShieldControlOp.SetFixedMode => state.FixedMode,
                ShieldControlOp.SetSilentMode => state.SilentMode,
                _ => false
            };
        }

        private static void ApplyOptimisticToggleVisual(DiegeticPanel panel, ShieldControlOp op, bool nextVal)
        {
            double lockTime = Timing.TotalTime + SwitchPostClickGuardSec;
            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                    if (panel.PowerButton != null) { panel.PowerButton.Selected = nextVal; }
                    SetLedState(panel.PowerLed, nextVal);
                    break;
                case ShieldControlOp.SetFocusMode:
                    if (panel.FocusSwitch != null) { panel.FocusSwitch.Selected = nextVal; }
                    SetLedState(panel.FocusLed, nextVal);
                    // Mutual exclusion with Phase Stealth
                    if (nextVal && panel.PhaseSwitch != null)
                    {
                        panel.PhaseSwitch.Selected = false;
                        SetLedState(panel.PhaseLed, false);
                        panel.PhaseLockUntil = lockTime;
                    }
                    break;
                case ShieldControlOp.SetOvercharge:
                    if (panel.OverchargeSwitch != null) { panel.OverchargeSwitch.Selected = nextVal; }
                    SetLedState(panel.OverchargeLed, nextVal);
                    break;
                case ShieldControlOp.SetPhaseMode:
                    if (panel.PhaseSwitch != null) { panel.PhaseSwitch.Selected = nextVal; }
                    SetLedState(panel.PhaseLed, nextVal);
                    // Mutual exclusion with Focus Mode
                    if (nextVal && panel.FocusSwitch != null)
                    {
                        panel.FocusSwitch.Selected = false;
                        SetLedState(panel.FocusLed, false);
                        panel.FocusLockUntil = lockTime;
                    }
                    break;
                case ShieldControlOp.SetFixedMode:
                    if (panel.FixedSwitch != null) { panel.FixedSwitch.Selected = nextVal; }
                    SetLedState(panel.FixedLed, nextVal);
                    break;
                case ShieldControlOp.SetSilentMode:
                    if (panel.SilentSwitch != null) { panel.SilentSwitch.Selected = nextVal; }
                    SetLedState(panel.SilentLed, nextVal);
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
            SetTextIfChanged(panel.RechargePctText, ref panel.CacheRechargePct, $"{pct}%", ColorNominalCyan);

            if (panel.RechargeSliderTrackFill != null)
            {
                float fillNorm = Math.Clamp((rate - 0.10f) / 0.90f, 0.04f, 1.0f);
                panel.RechargeSliderTrackFill.RectTransform.RelativeSize = new Vector2(0.92f * fillNorm, 0.34f);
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

        private static bool HasAnySubShieldMatching(Submarine sub, Func<ShieldRuntimeState, bool> predicate, bool preferNonBreachSeal)
        {
            bool foundPrimary = false;
            var subs = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subs.Count; i++)
            {
                var st = subs[i];
                if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }
                foundPrimary = true;
                if (predicate(st)) { return true; }
            }

            if (foundPrimary && preferNonBreachSeal) { return false; }

            var seals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < seals.Count; i++)
            {
                var st = seals[i];
                if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }
                if (predicate(st)) { return true; }
            }
            return false;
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
                foreach (var contained in inv.AllItems)
                {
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
                return ColorOffSlate;
            }
            if (state.IsEmpDisrupted)
            {
                alpha = 0.70f;
                return ColorViolet;
            }
            if (state.IsCollapsed)
            {
                alpha = 0.70f;
                return ColorCrimson;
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
                    color = ColorOffSlate;
                    return GetLoc("shield.ui.status.off", "OFF (STANDBY)");
                case ShieldStatusKind.Interference:
                    color = ColorAmber;
                    return GetLoc("shield.ui.status.interference", "INTERFERENCE");
                case ShieldStatusKind.NoBattery:
                    color = ColorAmber;
                    return GetLoc("shield.ui.status.nobattery", "NO BATTERY");
                case ShieldStatusKind.Online:
                    color = state.FocusMode ? ColorFocusCyan : state.ShieldDef.ShieldColor;
                    return state.FocusMode
                        ? GetLoc("shield.ui.mode.focus", "FOCUS 110°")
                        : GetLoc("shield.ui.status.online", "ONLINE");
                case ShieldStatusKind.Recharging:
                    color = ColorNominalCyan;
                    return GetLoc("shield.ui.status.recharging", "RECHARGING");
                case ShieldStatusKind.Overcharged:
                    color = ColorBrightCore;
                    return GetLoc("shield.ui.status.overcharged", "OVERCHARGED");
                case ShieldStatusKind.LowVoltage:
                    color = ColorAmber;
                    return GetLoc("shield.ui.status.lowvoltage", "LOW VOLTAGE (BROWNOUT)");
                case ShieldStatusKind.Collapsed:
                    color = ColorCrimson;
                    string lblCollapsed = GetLoc("shield.ui.status.collapsed", "COLLAPSED");
                    return (showTimers && state.LockoutTimer > 0.05f)
                        ? $"{lblCollapsed} ({state.LockoutTimer.ToString("F1", CultureInfo.InvariantCulture)}s)"
                        : lblCollapsed;
                case ShieldStatusKind.EmpDisrupted:
                    color = ColorViolet;
                    string lblEmp = GetLoc("shield.ui.status.empdisrupted", "EMP DISRUPTED");
                    return (showTimers && state.EmpLockoutTimer > 0.05f)
                        ? $"{lblEmp} ({state.EmpLockoutTimer.ToString("F1", CultureInfo.InvariantCulture)}s)"
                        : lblEmp;
                case ShieldStatusKind.ArmedStandby:
                    color = ColorEmerald;
                    return GetLoc("shield.ui.status.armed", "ARMED STANDBY");
                case ShieldStatusKind.Sealing:
                    color = ColorEmerald;
                    string lblSeal = GetLoc("shield.ui.status.sealing", "SEALING BREACHES");
                    return state.ActiveSealedBreachCount > 0 ? $"{lblSeal} ({state.ActiveSealedBreachCount})" : lblSeal;
                default:
                    color = ColorOffSlate;
                    return GetLoc("shield.ui.status.off", "OFF (STANDBY)");
            }
        }

        private static string FormatShortPersonalStatus(ShieldRuntimeState state, ShieldStatusKind status, out Color color)
        {
            switch (status)
            {
                case ShieldStatusKind.Off:
                    color = ColorOffSlate;
                    return GetLoc("shield.ui.status.off", "OFF");
                case ShieldStatusKind.Interference:
                    color = ColorAmber;
                    return GetLoc("shield.ui.status.interference", "INTERFERENCE");
                case ShieldStatusKind.NoBattery:
                    color = ColorAmber;
                    return GetLoc("shield.ui.status.nobattery", "NO BATTERY");
                case ShieldStatusKind.EmpDisrupted:
                    color = ColorViolet;
                    return GetLoc("shield.ui.status.empdisrupted", "EMP");
                case ShieldStatusKind.Collapsed:
                    color = ColorCrimson;
                    return GetLoc("shield.ui.status.collapsed", "COLLAPSED");
                case ShieldStatusKind.LowVoltage:
                    color = ColorAmber;
                    return GetLoc("shield.ui.status.lowvoltage", "LOW PWR");
                case ShieldStatusKind.Recharging:
                    color = ColorNominalCyan;
                    return GetLoc("shield.ui.status.recharging", "RECHARGING");
                default:
                    color = state.ShieldDef.ShieldColor;
                    return GetLoc("shield.ui.status.online", "ONLINE");
            }
        }

        private static Color GetIntegrityBarColor(ShieldRuntimeState state, ShieldStatusKind status)
        {
            if (status == ShieldStatusKind.Off) { return ColorOffSlate; }
            if (status == ShieldStatusKind.Interference || status == ShieldStatusKind.NoBattery) { return ColorAmber; }
            if (status == ShieldStatusKind.EmpDisrupted) { return ColorViolet; }
            if (status == ShieldStatusKind.Collapsed) { return ColorCrimson; }

            float pct = state.NormalizedCharge;
            if (pct < 0.15f) { return state.ShieldDef.CollapseColor; }
            if (pct < 0.40f) { return state.ShieldDef.LowColor; }
            return state.ShieldDef.ShieldColor;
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

        private static string GetLoc(string tag, string fallback)
        {
            try
            {
                if (TextManager.ContainsTag(tag))
                {
                    var loc = TextManager.Get(tag);
                    if (loc != null && !string.IsNullOrWhiteSpace(loc.Value))
                    {
                        return loc.Value;
                    }
                }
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

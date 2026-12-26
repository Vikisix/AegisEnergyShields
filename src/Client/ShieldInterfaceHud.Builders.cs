using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldInterfaceHud
    {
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

            bool isSub = archetype == PanelArchetype.SubConsole;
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
                Item = item,
                Archetype = archetype,
                RootFrame = rootFrame,
                CachedGuiFrameSize = ci.GuiFrame.Rect.Size,
                CachedLocVersion = _locVersion,
                CachedShowNumericReadouts = ShieldDefinitions.Settings.ShowNumericReadouts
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
            PruneDeadWeakRefs(_trackedRoots, rootFrame);
            PruneDeadWeakRefs(_trackedHosts, ci);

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

            // Compact personal HUD strips: preserve sleek 58..138 px micro-bar height cleanly without clipping
            int pw = Math.Max(140, frameSize.X - Math.Min(margin.X, 14));
            int ph = Math.Max(36, frameSize.Y - Math.Min(margin.Y, 14));
            innerSize = new Point(pw, ph);
            innerOffset = new Point(
                Math.Clamp(offset.X, -8, 8),
                Math.Clamp(offset.Y, -6, 8));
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

            // Subtle Vanilla CRT ScanLines glass overlay (non-blocking, matching Barotrauma Sonar / StatusMonitor)
            _ = new GUIFrame(
                new RectTransform(Vector2.One, viewport.RectTransform, Anchor.Center),
                style: "ScanLines",
                color: new Color(255, 255, 255, 38))
            {
                CanBeFocused = false,
                IgnoreLayoutGroups = true
            };

            // Compact cardinal quick-aim bar anchored top-center inside the tactical viewport (Focus-capable cores only)
            var quickAimBar = new GUIFrame(
                new RectTransform(
                    new Vector2(0.92f, 0.075f),
                    viewport.RectTransform,
                    Anchor.TopCenter,
                    minSize: new Point(160, 22),
                    maxSize: new Point(440, 30))
                {
                    RelativeOffset = new Vector2(0f, 0.018f)
                },
                style: null)
            {
                CanBeFocused = false,
                Visible = false
            };
            panel.QuickAimBar = quickAimBar;

            var quickAimRow = new GUILayoutGroup(
                new RectTransform(Vector2.One, quickAimBar.RectTransform, Anchor.Center),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            panel.AutoScaledTextBlocks.Clear();
            panel.TileCaptionBlocks.Clear();
            var tileCaptions = panel.TileCaptionBlocks;
            var autoScaleBlocks = panel.AutoScaledTextBlocks;

            panel.AimSternButton = BuildCardinalQuickAimButton(
                panel, quickAimRow, "shield.ui.aim.stern", "Stern", CardinalAimDirection.Stern, autoScaleBlocks);
            panel.AimDorsalButton = BuildCardinalQuickAimButton(
                panel, quickAimRow, "shield.ui.aim.dorsal", "Dorsal", CardinalAimDirection.Dorsal, autoScaleBlocks);
            panel.AimVentralButton = BuildCardinalQuickAimButton(
                panel, quickAimRow, "shield.ui.aim.ventral", "Ventral", CardinalAimDirection.Ventral, autoScaleBlocks);
            panel.AimBowButton = BuildCardinalQuickAimButton(
                panel, quickAimRow, "shield.ui.aim.bow", "Bow", CardinalAimDirection.Bow, autoScaleBlocks);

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

            // Row 0: Item Title Header + 2px HorizontalLine (0.052 + 0.004)
            BuildDeviceTitleHeader(deckLayout, panel.Item.Name, 0.052f, autoScaleBlocks);

            // Row 1: Compact Per-Unit Target Selector (0.068)
            BuildTargetSelectorRow(panel, deckLayout, 0.068f, autoScaleBlocks);

            // Row 2: Power Button + Indicator Light + Power Label | Status Tile (0.124)
            BuildPowerAndStatusRow(panel, deckLayout, 0.124f, tileCaptions, autoScaleBlocks);

            // Row 3: 2-Column Telemetry Strip (0.108)
            string rightTelemetryTitle = GetLoc("shield.ui.mode", "Mode");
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

            // Row 6: Focus Mode (30°) / Fixed Barrier + Overcharge switch pair (0.122)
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
            panel.CacheFocusSwitchTooltip = initialLeftSwitchLabel;

            // Row 7: Bearing & Mode / Special Telemetry pair (0.108)
            BuildConsoleBearingAndModeRow(panel, deckLayout, 0.108f, tileCaptions, autoScaleBlocks);

            // Row 8: Recharge Rate slider (0.106)
            BuildLabeledSliderRow(
                panel,
                deckLayout,
                heightFrac: 0.106f,
                labelWidthFrac: 0.68f,
                labelText: GetLoc("rechargerate", "Recharge rate"),
                initialValueText: "100%",
                accentColor: UiBlue,
                minVal: 0.10f,
                maxVal: 1.00f,
                initialVal: 1.00f,
                stepValue: 0.05f,
                normalizedStep: null,
                snapMultiple: 0f,
                changeEpsilon: 0.005f,
                controlOp: ShieldControlOp.SetRechargeRate,
                useConsoleTargetId: true,
                toolTip: null,
                autoScaleBlocks,
                out panel.RechargeSlider,
                out panel.RechargeSliderTrackFill,
                out panel.RechargePctText,
                onVisualUpdate: (p, val) => UpdateSliderTrackVisual(p, val));

            splitLayout.ForceLayoutRecalculation();
            ClampSliderThumbSize(panel.RechargeSlider);
            FinalizeAutoScaledTextBlocks(autoScaleBlocks, tileCaptions, out panel.TileCaptionBaseScale);
        }

        // ---- Standard Barotrauma Sanctuary Dome Projector Machine Panel ----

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

            // Subtle Vanilla CRT ScanLines glass overlay on the Dome radius viewport
            _ = new GUIFrame(
                new RectTransform(Vector2.One, viewport.RectTransform, Anchor.Center),
                style: "ScanLines",
                color: new Color(255, 255, 255, 34))
            {
                CanBeFocused = false,
                IgnoreLayoutGroups = true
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

            panel.AutoScaledTextBlocks.Clear();
            panel.TileCaptionBlocks.Clear();
            var tileCaptions = panel.TileCaptionBlocks;
            var autoScaleBlocks = panel.AutoScaledTextBlocks;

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
                out _,
                leftBoxStyle: "InnerFrameDark",
                rightBoxStyle: "DigitalFrameDark");

            // Row 3: Unobstructed Integrity progress block (0.155)
            BuildStandardProgressBlock(
                deckLayout,
                0.155f,
                GetLoc("shield.ui.integrity", "Integrity"),
                autoScaleBlocks,
                out panel.IntegrityBar,
                out panel.IntegrityValueText,
                hoverableBar: true);

            // Row 4: Dome Radius lever (0.195)
            ShieldDefinitions.TryGet(panel.Item, out var domeDef);
            ShieldDefinitions.ResolveDomeRadiusBounds(domeDef, out float minR, out float maxR, out float defR);
            panel.LocalDomeRadiusPx = defR;
            string defMeters = FormatMetersFromPx(defR);
            string radiusTip = GetLoc("shield.tooltip.domeradius", "Adjusts dome radius (1.0–2.8 m). Larger domes draw more battery or grid power.");

            BuildLabeledSliderRow(
                panel,
                deckLayout,
                heightFrac: 0.195f,
                labelWidthFrac: 0.52f,
                labelText: GetLoc("shield.ui.domeradius", "Dome Radius"),
                initialValueText: $"{GetLocWithVar("shield.ui.radiusmeters", "[meters]", defMeters, $"{defMeters} m")} (1.00×)",
                accentColor: UiGreen,
                minVal: minR,
                maxVal: maxR,
                initialVal: defR,
                stepValue: null,
                normalizedStep: 10f / Math.Max(10f, maxR - minR),
                snapMultiple: 10f,
                changeEpsilon: 0.5f,
                controlOp: ShieldControlOp.SetDomeRadius,
                useConsoleTargetId: false,
                toolTip: radiusTip,
                autoScaleBlocks,
                out panel.DomeRadiusSlider,
                out panel.DomeRadiusTrackFill,
                out panel.DomeRadiusText,
                onVisualUpdate: (p, val) =>
                {
                    p.LocalDomeRadiusPx = val;
                    UpdateDomeRadiusTrackVisual(p, val, minR, maxR);
                });

            // Row 5: Clean coverage summary readout (0.135)
            BuildInfoStatusRow(
                panel,
                deckLayout,
                0.135f,
                GetLocWithVars("shield.ui.domecoverage", "[meters]", defMeters, "[scale]", "1.00", $"Coverage: {defMeters} m (1.00× power)"),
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
                "Cycle between connected submarine shield units");

            var row = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, heightFrac), parent.RectTransform, minSize: new Point(0, 22)),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                Stretch = true,
                AbsoluteSpacing = 4,
                CanBeFocused = false
            };

            var prevBtn = BuildSelectorStepButton(row, "<", targetTip, autoScaleBlocks, () => CycleConsoleTarget(panel, -1));

            var labelBox = new GUIFrame(
                new RectTransform(new Vector2(0.76f, 1.0f), row.RectTransform),
                style: "InnerFrameDark")
            {
                CanBeFocused = true,
                ToolTip = targetTip
            };

            string initialTarget = GetLoc("shield.ui.target.none", "No Shields Linked");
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

            var nextBtn = BuildSelectorStepButton(row, ">", targetTip, autoScaleBlocks, () => CycleConsoleTarget(panel, +1));

            panel.TargetPrevButton = prevBtn;
            panel.TargetNextButton = nextBtn;
            panel.TargetLabelFrame = labelBox;
            panel.TargetLabelText = labelText;
            panel.CacheTargetLabel = initialTarget;
        }

        private static GUIButton BuildSelectorStepButton(
            GUILayoutGroup row,
            string label,
            string toolTip,
            List<GUITextBlock> autoScaleBlocks,
            Action onClick)
        {
            var btn = new GUIButton(
                new RectTransform(new Vector2(1.05f, 0.96f), row.RectTransform, scaleBasis: ScaleBasis.Smallest),
                label,
                Alignment.Center,
                style: "GUIButtonSmallFreeScale")
            {
                ClickSound = GUISoundType.Select,
                ToolTip = toolTip
            };
            if (btn.TextBlock != null)
            {
                btn.TextBlock.Font = GUIStyle.Font;
                btn.TextBlock.Padding = Vector4.Zero;
                btn.TextBlock.AutoScaleHorizontal = true;
                btn.TextBlock.AutoScaleVertical = true;
                autoScaleBlocks.Add(btn.TextBlock);
            }
            btn.OnClicked = (_, _) =>
            {
                onClick();
                return true;
            };
            return btn;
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

            // Right: Clean InnerFrameDark Status Tile via shared BuildTelemetryTile
            _ = BuildTelemetryTile(
                row,
                0.52f,
                GetLoc("shield.ui.status", "Status"),
                tileCaptions,
                autoScaleBlocks,
                out panel.StatusValueText,
                out _,
                initialValueText: string.Empty,
                initialValueColor: UiTextNormal);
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
            bool hoverableLeftTile = false,
            string leftBoxStyle = "DigitalFrameDark",
            string rightBoxStyle = "DigitalFrameDark")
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

            leftCaption = BuildTelemetryTile(row, 0.50f, leftTitle, tileCaptions, autoScaleBlocks, out panel.GridValueText, out GUIFrame leftBox, hoverable: hoverableLeftTile, boxStyle: leftBoxStyle);
            if (hoverableLeftTile)
            {
                panel.PowerLoadTileFrame = leftBox;
            }
            rightCaption = BuildTelemetryTile(row, 0.50f, rightTitle, tileCaptions, autoScaleBlocks, out panel.CapValueText, out _, hoverable: false, boxStyle: rightBoxStyle);
        }

        private static GUITextBlock BuildTelemetryTile(
            GUILayoutGroup parent,
            float widthFrac,
            string title,
            List<GUITextBlock> tileCaptions,
            List<GUITextBlock> autoScaleBlocks,
            out GUITextBlock valueBlock,
            out GUIFrame box,
            bool hoverable = false,
            string initialValueText = "",
            Color? initialValueColor = null,
            string boxStyle = "InnerFrameDark")
        {
            box = new GUIFrame(
                new RectTransform(new Vector2(widthFrac, 1.0f), parent.RectTransform),
                style: boxStyle)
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
                initialValueText,
                textColor: initialValueColor ?? UiTextBright,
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

            _ = BuildTelemetryTile(
                row,
                0.50f,
                GetLoc("shield.ui.bearing", "Bearing"),
                tileCaptions,
                autoScaleBlocks,
                out panel.AimValueText,
                out _,
                initialValueText: "000°",
                initialValueColor: UiTextNormal,
                boxStyle: "DigitalFrameDark");
            if (panel.AimValueText != null && GUIStyle.MonospacedFont != null)
            {
                panel.AimValueText.Font = GUIStyle.MonospacedFont;
            }

            string initialModeTitle = GetLoc("shield.ui.mode", "Mode");
            panel.ModeCaptionText = BuildTelemetryTile(
                row,
                0.50f,
                initialModeTitle,
                tileCaptions,
                autoScaleBlocks,
                out panel.ExtraBadgeText,
                out _,
                initialValueText: GetLoc("shield.ui.mode.360", "360° Shield"),
                initialValueColor: UiMutedWarm);
            panel.CacheModeCaption = initialModeTitle;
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
                int maxW = Math.Max(16, (int)MathF.Round(h * 1.15f));
                slider.Bar.RectTransform.MaxSize = new Point(maxW, int.MaxValue);
            }
        }

        /// <summary>
        /// Unified labeled slider builder shared by both Console Recharge Rate and Sanctuary Dome Radius controls.
        /// Updates <c>LastSentSliderVal</c> only when <see cref="ShieldClientNet.SendOrApplyControl"/> accepts the
        /// packet (or on drag end), avoiding lost steady-state drag values under multiplayer 15 Hz throttling.
        /// </summary>
        private static void BuildLabeledSliderRow(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            float heightFrac,
            float labelWidthFrac,
            string labelText,
            string initialValueText,
            Color accentColor,
            float minVal,
            float maxVal,
            float initialVal,
            float? stepValue,
            float? normalizedStep,
            float snapMultiple,
            float changeEpsilon,
            ShieldControlOp controlOp,
            bool useConsoleTargetId,
            string? toolTip,
            List<GUITextBlock> autoScaleBlocks,
            out GUIScrollBar sliderOut,
            out GUIFrame trackFillOut,
            out GUITextBlock valueTextOut,
            Action<DiegeticPanel, float> onVisualUpdate)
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
                new RectTransform(new Vector2(labelWidthFrac, 1.0f), headerRow.RectTransform),
                labelText,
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

            valueTextOut = new GUITextBlock(
                new RectTransform(new Vector2(1.0f - labelWidthFrac, 1.0f), headerRow.RectTransform),
                initialValueText,
                textColor: accentColor,
                font: GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };
            autoScaleBlocks.Add(valueTextOut);

            var sliderHost = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.58f), col.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };

            trackFillOut = new GUIFrame(
                new RectTransform(new Vector2(0.90f, 0.36f), sliderHost.RectTransform, Anchor.CenterLeft)
                {
                    RelativeOffset = new Vector2(0.05f, 0f)
                },
                style: null,
                color: accentColor * 0.55f)
            {
                CanBeFocused = false
            };

            var slider = new GUIScrollBar(
                new RectTransform(Vector2.One, sliderHost.RectTransform, Anchor.Center),
                barSize: 0.14f,
                style: "DeviceSliderSeeThrough",
                isHorizontal: true)
            {
                Range = new Vector2(minVal, maxVal),
                BarScrollValue = initialVal
            };
            if (stepValue.HasValue) { slider.StepValue = stepValue.Value; }
            if (normalizedStep.HasValue) { slider.Step = normalizedStep.Value; }
            if (!string.IsNullOrEmpty(toolTip)) { slider.ToolTip = toolTip; }

            bool HandleSliderEvent(GUIScrollBar sb, bool isDragEnd)
            {
                if (panel.SuppressCallbacks) { return false; }
                if (useConsoleTargetId && panel.Archetype == PanelArchetype.SubConsole && panel.SelectedTargetItemId == 0) { return false; }

                float raw = sb.BarScrollValue;
                float val = snapMultiple > 0f
                    ? Math.Clamp(MathF.Round(raw / snapMultiple) * snapMultiple, minVal, maxVal)
                    : Math.Clamp(raw, minVal, maxVal);

                panel.SliderLockUntil = Timing.TotalTime + SliderPostDragGuardSec;
                onVisualUpdate(panel, val);

                if (!isDragEnd && !float.IsNaN(panel.LastSentSliderVal) && Math.Abs(panel.LastSentSliderVal - val) < changeEpsilon)
                {
                    return true;
                }

                ushort targetId = useConsoleTargetId ? panel.SelectedTargetItemId : (ushort)0;
                bool sent = ShieldClientNet.SendOrApplyControl(
                    panel.Item,
                    controlOp,
                    val,
                    isContinuousDrag: true,
                    isDragEnd: isDragEnd,
                    targetItemId: targetId);
                if (isDragEnd || sent)
                {
                    panel.LastSentSliderVal = val;
                }
                return true;
            }

            slider.OnMoved = (sb, _) => HandleSliderEvent(sb, isDragEnd: false);
            slider.OnReleased = (sb, _) => HandleSliderEvent(sb, isDragEnd: true);
            sliderOut = slider;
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
                AbsoluteSpacing = 2,
                CanBeFocused = false
            };

            panel.AutoScaledTextBlocks.Clear();
            panel.TileCaptionBlocks.Clear();
            var autoScaleBlocks = panel.AutoScaledTextBlocks;

            switch (panel.Archetype)
            {
                case PanelArchetype.PersonalDirectional:
                case PanelArchetype.PersonalHelios:
                    BuildPersonalTopBarRow(panel, col, 0.56f, autoScaleBlocks);
                    BuildPersonalFooterPillRow(panel, col, 0.40f, autoScaleBlocks);
                    break;

                case PanelArchetype.PersonalVanguard:
                    BuildPersonalTopBarRow(panel, col, 0.36f, autoScaleBlocks);
                    BuildCompactProgressBarRow(col, 0.22f, autoScaleBlocks, out panel.SecondaryBar, out panel.SecondaryValueText);
                    BuildVanguardDischargeRow(panel, col, 0.38f, autoScaleBlocks);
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
                new RectTransform(new Vector2(0.72f, 0.88f), row.RectTransform),
                barSize: 1.0f,
                color: UiBlue,
                style: "GUIProgressBar",
                showFrame: true)
            {
                CanBeFocused = true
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
                style: "GUIProgressBar",
                showFrame: true)
            {
                CanBeFocused = true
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
                new RectTransform(new Vector2(0.96f, 0.82f), frame.RectTransform, Anchor.Center),
                string.Empty,
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(3f, 0f, 3f, 0f),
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

        private enum CardinalAimDirection : byte
        {
            Bow = 0,
            Dorsal = 1,
            Stern = 2,
            Ventral = 3
        }

        private static GUIButton BuildCardinalQuickAimButton(
            DiegeticPanel panel,
            GUILayoutGroup parent,
            string locKey,
            string fallback,
            CardinalAimDirection direction,
            List<GUITextBlock> autoScaleBlocks)
        {
            var btn = new GUIButton(
                new RectTransform(new Vector2(0.25f, 1.0f), parent.RectTransform),
                GetLoc(locKey, fallback),
                textAlignment: Alignment.Center,
                style: "DeviceButton")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true
            };
            if (btn.TextBlock != null)
            {
                btn.TextBlock.Font = GUIStyle.SmallFont;
                btn.TextBlock.Padding = new Vector4(3f, 0f, 3f, 0f);
                btn.TextBlock.AutoScaleHorizontal = true;
                btn.TextBlock.AutoScaleVertical = true;
                autoScaleBlocks.Add(btn.TextBlock);
            }
            btn.OnClicked = (_, _) =>
            {
                ApplyCardinalQuickAim(panel, direction);
                return true;
            };
            return btn;
        }

        private static void ApplyCardinalQuickAim(DiegeticPanel panel, CardinalAimDirection direction)
        {
            if (panel.Item == null || panel.Item.Removed || panel.SelectedTargetItemId == 0) { return; }
            bool flippedX = panel.Item.Submarine?.FlippedX ?? false;
            float bearingDeg = direction switch
            {
                CardinalAimDirection.Bow => flippedX ? 180f : 0f,
                CardinalAimDirection.Stern => flippedX ? 0f : 180f,
                CardinalAimDirection.Dorsal => 90f,
                CardinalAimDirection.Ventral => 270f,
                _ => 0f
            };
            ApplyConsoleBearing(panel, bearingDeg, isContinuousDrag: false, isDragEnd: true);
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
    }
}

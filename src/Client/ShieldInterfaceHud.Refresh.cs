using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldInterfaceHud
    {
        // ---- Live Panel State Refresh & Lazy MiniMap Builder ----

        private void RefreshPanelState(DiegeticPanel panel, bool allowMiniMapBuild)
        {
            if (allowMiniMapBuild && panel.Archetype == PanelArchetype.SubConsole)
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
                    panel.HasCachedDockedBorders = false;
                    panel.CachedDockedBorders = Rectangle.Empty;
                    panel.MiniMapBuildAttempted = false;
                }
                return;
            }

            Point hostSize = panel.MiniMapHost.Rect.Size;
            if (hostSize.X < 24 || hostSize.Y < 24) { return; }

            int dockedCount = sub.DockedTo is ICollection<Submarine> dockedCol ? dockedCol.Count : -1;
            double now = Timing.TotalTime;
            bool mustCheckBorders =
                !ReferenceEquals(panel.CachedSub, sub) ||
                !panel.HasCachedDockedBorders ||
                panel.CachedMiniMapHostSize != hostSize ||
                panel.CachedDockedCount != dockedCount ||
                now >= panel.NextDockedBordersCheckTime;

            if (!mustCheckBorders && (panel.MiniMapFrame != null || panel.MiniMapBuildAttempted))
            {
                return;
            }

            panel.NextDockedBordersCheckTime = now + 0.35;
            panel.CachedDockedCount = dockedCount;

            Rectangle dockedBorders;
            try
            {
                dockedBorders = sub.GetDockedBorders(allowDifferentTeam: false);
            }
            catch
            {
                dockedBorders = Rectangle.Empty;
            }

            bool contextChanged =
                !ReferenceEquals(panel.CachedSub, sub) ||
                !panel.HasCachedDockedBorders ||
                panel.CachedDockedBorders != dockedBorders ||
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
                panel.CachedDockedBorders = dockedBorders;
                panel.HasCachedDockedBorders = true;
                panel.CachedMiniMapHostSize = hostSize;
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.MiniMapBuild", "ShieldInterfaceHud MiniMap build skipped", ex);
                panel.CachedSub = sub;
                panel.CachedDockedBorders = dockedBorders;
                panel.HasCachedDockedBorders = true;
                panel.CachedMiniMapHostSize = hostSize;
            }
        }

        private static void CollectValidConsoleTargets(Item consoleItem, List<ShieldRuntimeState> results)
        {
            results.Clear();
            Submarine? sub = consoleItem?.Submarine;
            if (sub == null || sub.Removed) { return; }

            try
            {
                SubmarineShieldManager.GetConsoleTargetShields(consoleItem!, ConsoleTargetScratch);
                for (int i = 0; i < ConsoleTargetScratch.Count; i++)
                {
                    var st = ConsoleTargetScratch[i];
                    if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                    if (!SubmarineShieldManager.IsConsoleManagedShield(st.ShieldDef)) { continue; }
                    if (ClientShieldDrawUtils.IsDetachedAttachable(st.Item)) { continue; }
                    results.Add(st);
                }
            }
            finally
            {
                ConsoleTargetScratch.Clear();
            }
        }

        private static ShieldRuntimeState? ResolveSelectedConsoleTarget(
            DiegeticPanel panel,
            List<ShieldRuntimeState> validTargets,
            out int selectedIndex)
        {
            ushort selectedId = panel.SelectedTargetItemId;
            var resolved = SubmarineShieldManager.ResolveConsoleSelectedUnit(
                validTargets,
                ref selectedId,
                out selectedIndex,
                out bool changed);
            if (changed)
            {
                panel.SelectedTargetItemId = selectedId;
                ResetConsoleSelectionInteractionState(panel);
            }
            return resolved;
        }

        private static void ResetConsoleSelectionInteractionState(DiegeticPanel panel)
        {
            panel.IsDraggingAim = false;
            panel.SelectedUnitIsFixedBarrier = false;
            panel.FixedBarrierBearingDeg = 0f;
            panel.SelectedUnitIsTurretAddon = false;
            panel.TurretAddonBearingDeg = 0f;
            panel.AimLockUntil = 0.0;
            panel.SliderLockUntil = 0.0;
            panel.PowerLockUntil = 0.0;
            panel.FocusLockUntil = 0.0;
            panel.OverchargeLockUntil = 0.0;
            panel.LastSentAimDeg = float.NaN;
            panel.LastSentSliderVal = float.NaN;
            InvalidateConsoleRefreshCaches(panel);
        }

        private static void InvalidateConsoleRefreshCaches(DiegeticPanel panel)
        {
            panel.CacheTargetSelectorKey = long.MinValue;
            panel.CacheStatusKey = long.MinValue;
            panel.CacheHpInt = int.MinValue;
            panel.CacheMaxHpInt = int.MinValue;
            panel.CachePctInt = int.MinValue;
            panel.CacheGridInt = int.MinValue;
            panel.CacheCapInt = int.MinValue;
            panel.CacheRightMetricKey = int.MinValue;
            panel.CacheModeBadgeKey = int.MinValue;
            panel.CacheAimDeg = int.MinValue;
            panel.CacheSliderInt = int.MinValue;
            panel.CacheUpgradeLevelKey = int.MinValue;
            panel.CacheUpgradeTipMaxHpInt = int.MinValue;
            panel.CacheUpgradeTipRechTenths = int.MinValue;
            panel.CacheDiagramCaptionMode = -1;
            panel.CacheDiagramCaptionDeg = int.MinValue;
        }

        private static void InvalidateAllPanelCaches(DiegeticPanel panel)
        {
            InvalidateConsoleRefreshCaches(panel);
            panel.CacheDomeCoverageKey = int.MinValue;
            panel.CachePhasePct = int.MinValue;
            panel.CacheCellPct = int.MinValue;
            panel.CacheSchematicRadInt = int.MinValue;
            panel.CacheSchematicScaleHundredths = int.MinValue;
            panel.CacheTargetUnitName = string.Empty;
            panel.CacheIntegrityTooltip = string.Empty;
            if (panel.AimSternButton != null) { panel.AimSternButton.Text = GetLoc("shield.ui.aim.stern", "Stern"); }
            if (panel.AimDorsalButton != null) { panel.AimDorsalButton.Text = GetLoc("shield.ui.aim.dorsal", "Dorsal"); }
            if (panel.AimVentralButton != null) { panel.AimVentralButton.Text = GetLoc("shield.ui.aim.ventral", "Ventral"); }
            if (panel.AimBowButton != null) { panel.AimBowButton.Text = GetLoc("shield.ui.aim.bow", "Bow"); }
        }

        private static void CycleConsoleTarget(DiegeticPanel panel, int delta)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            ushort nextId;
            bool hasTargets;
            try
            {
                CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
                hasTargets = ValidTargetScratch.Count > 0;
                nextId = hasTargets
                    ? SubmarineShieldManager.ComputeNextConsoleTargetId(ValidTargetScratch, panel.SelectedTargetItemId, delta)
                    : (ushort)0;
            }
            finally
            {
                ClearScratchLists();
            }

            if (!hasTargets)
            {
                panel.SelectedTargetItemId = 0;
                ResetConsoleSelectionInteractionState(panel);
                RefreshConsolePanel(panel);
                return;
            }

            if (nextId == panel.SelectedTargetItemId)
            {
                return;
            }

            panel.SelectedTargetItemId = nextId;
            ResetConsoleSelectionInteractionState(panel);
            RefreshConsolePanel(panel);
        }

        private static string FormatConsoleUnitDisplayName(ShieldRuntimeState state)
        {
            string baseName = state.Item?.Name ?? state.ShieldDef.Identifier;
            if (!state.IsTurretAddon) { return baseName; }
            string suffix = GetLoc("shield.ui.turretaddon.suffix", "Bastion Shield");
            return $"{baseName} · {suffix}";
        }

        internal static string FormatTargetSelectorLabel(
            List<ShieldRuntimeState> validTargets,
            ShieldRuntimeState? selected,
            int selectedIndex,
            out Color labelColor)
        {
            int count = validTargets.Count;
            if (count == 0 || selected == null || selectedIndex < 0)
            {
                labelColor = UiMutedWarm;
                return GetLoc("shield.ui.target.none", "No Shields Linked");
            }

            string unitName = FormatConsoleUnitDisplayName(selected);
            CountSameNamedTargets(validTargets, selectedIndex, unitName, out int sameNameTotal, out int sameNameOrdinal);

            labelColor = selected.ShieldDef.Category switch
            {
                ShieldCategory.SubmarinePhaseEmp => UiViolet,
                _ => UiBlue
            };

            return sameNameTotal > 1
                ? $"{selectedIndex + 1}/{count} · {unitName} #{sameNameOrdinal}"
                : $"{selectedIndex + 1}/{count} · {unitName}";
        }

        private static void CountSameNamedTargets(
            List<ShieldRuntimeState> validTargets,
            int selectedIndex,
            string unitName,
            out int sameNameTotal,
            out int sameNameOrdinal)
        {
            sameNameTotal = 0;
            sameNameOrdinal = 0;
            for (int i = 0; i < validTargets.Count; i++)
            {
                string otherName = FormatConsoleUnitDisplayName(validTargets[i]);
                if (string.Equals(otherName, unitName, StringComparison.OrdinalIgnoreCase))
                {
                    sameNameTotal++;
                    if (i <= selectedIndex) { sameNameOrdinal++; }
                }
            }
        }

        private static void RefreshConsolePanel(DiegeticPanel panel)
        {
            double now = Timing.TotalTime;
            try
            {
                CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
                ShieldRuntimeState? selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out int selectedIndex);

                bool canCycle = ValidTargetScratch.Count > 1;
                if (panel.TargetPrevButton != null) { panel.TargetPrevButton.Enabled = canCycle; }
                if (panel.TargetNextButton != null) { panel.TargetNextButton.Enabled = canCycle; }

                int count = ValidTargetScratch.Count;
                string unitName = selected != null ? FormatConsoleUnitDisplayName(selected) : string.Empty;
                int sameTotal = 0;
                int sameOrd = 0;
                if (selected != null && selectedIndex >= 0)
                {
                    CountSameNamedTargets(ValidTargetScratch, selectedIndex, unitName, out sameTotal, out sameOrd);
                }

                long selectorKey = ((long)(selected?.Item.ID ?? 0) << 36)
                    | ((long)(selectedIndex + 1) << 24)
                    | ((long)(count & 0xFF) << 16)
                    | ((long)(sameTotal & 0xFF) << 8)
                    | (long)(sameOrd & 0xFF);
                if (selectorKey != panel.CacheTargetSelectorKey || !string.Equals(unitName, panel.CacheTargetUnitName, StringComparison.Ordinal))
                {
                    panel.CacheTargetSelectorKey = selectorKey;
                    panel.CacheTargetUnitName = unitName;
                    string targetLabel = FormatTargetSelectorLabel(ValidTargetScratch, selected, selectedIndex, out Color targetCol);
                    SetTextIfChanged(panel.TargetLabelText, ref panel.CacheTargetLabel, targetLabel, targetCol);
                }

                if (selected != null)
                {
                    RefreshConsoleSelectedUnit(panel, selected, now);
                }
                else
                {
                    RefreshConsoleNoTargets(panel, now);
                }
            }
            finally
            {
                ClearScratchLists();
            }
        }

        private static void RefreshConsoleNoTargets(DiegeticPanel panel, double now)
        {
            panel.SelectedUnitIsFixedBarrier = false;
            panel.FixedBarrierBearingDeg = 0f;
            panel.SelectedUnitIsTurretAddon = false;
            panel.TurretAddonBearingDeg = 0f;
            panel.IsDraggingAim = false;

            SetDynamicCaptionIfChanged(
                panel.RightTelemetryCaptionText,
                ref panel.CacheRightTelemetryCaption,
                GetLoc("shield.ui.mode", "Mode"),
                panel.TileCaptionBaseScale);

            string focusTitle = GetLoc("shield.ui.focusmode", "Focus Mode (30°)");
            SetDynamicCaptionIfChanged(
                panel.LeftSwitchCaptionText,
                ref panel.CacheLeftSwitchCaption,
                focusTitle,
                panel.TileCaptionBaseScale);
            SetToolTipIfChanged(panel.FocusSwitch, ref panel.CacheFocusSwitchTooltip, focusTitle);

            SetDynamicCaptionIfChanged(
                panel.ModeCaptionText,
                ref panel.CacheModeCaption,
                GetLoc("shield.ui.mode", "Mode"),
                panel.TileCaptionBaseScale);

            if (panel.PowerButton != null)
            {
                panel.PowerButton.Enabled = false;
                panel.PowerButton.Selected = false;
            }
            SetLedState(panel.PowerLed, false);

            panel.CacheStatusKey = long.MinValue;
            SetTextIfChanged(
                panel.StatusValueText,
                ref panel.CacheStatus,
                GetLoc("shield.ui.nosubshields", "No shields connected"),
                UiMutedWarm);

            panel.CacheGridInt = int.MinValue + 1;
            panel.CacheRightMetricKey = int.MinValue;
            panel.CacheModeBadgeKey = int.MinValue;
            SetNumericTextIfChanged(panel.GridValueText, ref panel.CacheGrid, "--", UiMutedWarm);
            SetNumericTextIfChanged(panel.CapValueText, ref panel.CacheCap, "--", UiMutedWarm);

            if (panel.IntegrityBar != null)
            {
                panel.IntegrityBar.BarSize = 0f;
                panel.IntegrityBar.Color = UiMutedWarm;
            }
            panel.CacheHpInt = -1;
            panel.CacheMaxHpInt = -1;
            panel.CachePctInt = 0;
            SetNumericTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, "--", UiMutedWarm);

            if (panel.SecondaryBar != null)
            {
                panel.SecondaryBar.BarSize = 0f;
                panel.SecondaryBar.Color = UiMutedWarm;
            }
            panel.CacheCapInt = -2;
            SetNumericTextIfChanged(panel.SecondaryValueText, ref panel.CacheSecondary, "--", UiMutedWarm);

            if (panel.QuickAimBar != null)
            {
                panel.QuickAimBar.Visible = false;
            }

            if (panel.FocusSwitch != null)
            {
                panel.FocusSwitch.Enabled = false;
                panel.FocusSwitch.Selected = false;
            }
            SetLedState(panel.FocusLed, false);

            if (panel.OverchargeSwitch != null)
            {
                panel.OverchargeSwitch.Enabled = false;
                panel.OverchargeSwitch.Selected = false;
            }
            SetLedState(panel.OverchargeLed, false);

            panel.CacheAimDeg = int.MinValue;
            SetNumericTextIfChanged(panel.AimValueText, ref panel.CacheAim, "--", UiMutedWarm);
            SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, "--", UiMutedWarm);

            if (panel.RechargeSlider != null) { panel.RechargeSlider.Enabled = false; }
            float displayRate = SyncRechargeSliderVisual(panel, 1.0f, now, dimmed: true);
            UpdateConsoleUpgradeTooltips(
                panel,
                unitState: null,
                effectiveMaxHpInt: -1,
                displayRechargeRate: displayRate);
        }

        internal static float ResolveRemainingLockoutSec(ShieldRuntimeState state, ShieldStatusKind status)
        {
            if (state == null) { return 0f; }
            ushort itemId = state.Item?.ID ?? 0;

            if (status == ShieldStatusKind.Collapsed)
            {
                float rem = itemId != 0 ? ShieldClientNet.GetClientLockoutRemaining(itemId) : 0f;
                if (rem <= 0.05f && AegisShieldsMod.IsAuthoritative)
                {
                    rem = state.LockoutTimer;
                }
                return rem > 0.05f ? rem : 0f;
            }

            if (status == ShieldStatusKind.EmpDisrupted)
            {
                float rem = itemId != 0 ? ShieldClientNet.GetClientEmpLockoutRemaining(itemId) : 0f;
                if (rem <= 0.05f && AegisShieldsMod.IsAuthoritative)
                {
                    rem = state.EmpLockoutTimer;
                }
                return rem > 0.05f ? rem : 0f;
            }

            return 0f;
        }

        internal static long ComputeStatusLineCacheKey(ShieldRuntimeState state, ShieldStatusKind status)
        {
            float remSec = ResolveRemainingLockoutSec(state, status);
            int timerTenths = remSec > 0.05f ? (int)MathF.Ceiling(remSec * 10f) : 0;

            int sealCount = status == ShieldStatusKind.Sealing ? state.ActiveSealedBreachCount : 0;
            int maxBreaches = status == ShieldStatusKind.Sealing
                ? (state.ShieldDef.MaxSealedBreaches > 0 ? state.ShieldDef.MaxSealedBreaches : ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches)
                : 0;
            return ((long)status << 40)
                | ((long)(state.FocusMode ? 1 : 0) << 39)
                | ((long)(ShieldDefinitions.Settings.ColorblindSafeMode ? 1 : 0) << 38)
                | ((long)(ShieldDefinitions.Settings.ShowNumericReadouts ? 1 : 0) << 37)
                | ((long)(timerTenths & 0xFFFF) << 20)
                | ((long)(sealCount & 0x3FF) << 10)
                | (long)(maxBreaches & 0x3FF);
        }

        private static void UpdateCachedStatusLine(DiegeticPanel panel, ShieldRuntimeState state, ShieldStatusKind status)
        {
            long statusKey = ComputeStatusLineCacheKey(state, status);
            if (statusKey != panel.CacheStatusKey)
            {
                panel.CacheStatusKey = statusKey;
                string statusLine = FormatStatusLine(state, status, out Color statusCol);
                SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, statusLine, statusCol);
            }
        }

        private static float ResolveLiveTurretBearingDeg(ShieldRuntimeState unit, float fallbackDeg)
        {
            Turret? weaponTurret = unit.Item?.GetComponent<Turret>();
            if (weaponTurret != null)
            {
                return ShieldMath.NormalizeAngleDeg(-MathHelper.ToDegrees(weaponTurret.BarrelRotation));
            }
            return ShieldMath.NormalizeAngleDeg(float.IsFinite(unit.FacingAngleDeg) ? unit.FacingAngleDeg : fallbackDeg);
        }

        private static void RefreshConsoleSelectedUnit(DiegeticPanel panel, ShieldRuntimeState unit, double now)
        {
            var cat = unit.ShieldDef.Category;
            bool isTurretAddon = unit.IsTurretAddon;
            bool isFixedBarrier = cat == ShieldCategory.SubmarineDirectional && !isTurretAddon;
            bool isHeavyCore = cat == ShieldCategory.SubmarinePhaseEmp;
            bool isBaseCore = cat == ShieldCategory.Submarine360;

            float unitMountCenterDeg = 90f;
            float unitEffectiveArcDeg = unit.ShieldDef.ArcWidthDegrees;
            if (isFixedBarrier || isTurretAddon)
            {
                SubmarineShieldManager.GetTurretMountLimits(
                    unit,
                    out unitMountCenterDeg,
                    out _,
                    out unitEffectiveArcDeg,
                    out _);
            }

            panel.SelectedUnitIsFixedBarrier = isFixedBarrier;
            panel.SelectedUnitIsTurretAddon = isTurretAddon;
            if (panel.QuickAimBar != null)
            {
                panel.QuickAimBar.Visible = unit.ShieldDef.SupportsFocusMode;
            }
            var status = unit.GetStatusKind();

            // Unit Power
            if (panel.PowerButton != null) { panel.PowerButton.Enabled = true; }
            if (now >= panel.PowerLockUntil)
            {
                SetLedState(panel.PowerLed, unit.IsEnabled);
                if (panel.PowerButton != null) { panel.PowerButton.Selected = unit.IsEnabled; }
            }

            // Unit Status (integer-key guarded)
            UpdateCachedStatusLine(panel, unit, status);

            // Left Telemetry: Unit Power Load (or Low Voltage %)
            float kw = ResolveDisplayPowerKw(unit.Item, unit);
            int voltPct = ResolveDisplayVoltagePct(unit.Item, unit);
            int gridKey = status == ShieldStatusKind.LowVoltage ? -(voltPct + 1) : (int)Math.Round(kw);
            Color gridCol = status == ShieldStatusKind.LowVoltage ? UiOrange : (unit.IsEnabled ? UiTextNormal : UiMutedWarm);
            if (gridKey != panel.CacheGridInt)
            {
                panel.CacheGridInt = gridKey;
                string kwUnit = GetLoc("kilowatt", "kW");
                string gridLine = status == ShieldStatusKind.LowVoltage
                    ? GetLocWithVar("shield.ui.voltage", "[pct]", voltPct.ToString(CultureInfo.InvariantCulture), $"Voltage: {voltPct}%")
                    : $"{((int)Math.Round(kw)).ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
                SetNumericTextIfChanged(panel.GridValueText, ref panel.CacheGrid, gridLine, gridCol);
            }
            else if (panel.GridValueText != null && panel.GridValueText.TextColor != gridCol)
            {
                panel.GridValueText.TextColor = gridCol;
            }

            // Right Telemetry: Archetype-specific key metric (cached against integer keys for 0 steady-state GC)
            if (isHeavyCore)
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.emp", "EMP Res"),
                    panel.TileCaptionBaseScale);

                float effEmp = ShieldDefinitions.GetEffectiveEmpMultiplier(unit.ShieldDef);
                int resistPct = (int)Math.Round(Math.Clamp((1f - effEmp) * 100f, 0f, 100f));
                int metricKey = (1 << 24) | resistPct;
                if (metricKey != panel.CacheRightMetricKey)
                {
                    panel.CacheRightMetricKey = metricKey;
                    SetNumericTextIfChanged(panel.CapValueText, ref panel.CacheCap, $"{resistPct}%", UiViolet);
                }
            }
            else if (isBaseCore)
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.crush", "Crush Buffer"),
                    panel.TileCaptionBaseScale);

                int crushKey = ComputeCrushBufferCacheKey(unit, tag: 2);
                if (crushKey != panel.CacheRightMetricKey)
                {
                    panel.CacheRightMetricKey = crushKey;
                    string crushVal = FormatUnitCrushBufferValue(unit, out Color crushCol);
                    if (unit.FocusMode)
                    {
                        if (panel.CapValueText != null && GUIStyle.Font != null && !ReferenceEquals(panel.CapValueText.Font, GUIStyle.Font))
                        {
                            panel.CapValueText.Font = GUIStyle.Font;
                        }
                        SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, crushVal, crushCol);
                    }
                    else
                    {
                        SetNumericTextIfChanged(panel.CapValueText, ref panel.CacheCap, crushVal, crushCol);
                    }
                }
            }
            else if (isTurretAddon)
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int metricKey = (4 << 24) | (unit.IsEnabled ? 1 : 0);
                if (metricKey != panel.CacheRightMetricKey)
                {
                    panel.CacheRightMetricKey = metricKey;
                    if (panel.CapValueText != null && GUIStyle.Font != null && !ReferenceEquals(panel.CapValueText.Font, GUIStyle.Font))
                    {
                        panel.CapValueText.Font = GUIStyle.Font;
                    }
                    string turretShieldLabel = GetLoc("shield.ui.turretshield", "Turret Shield");
                    SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, turretShieldLabel, unit.IsEnabled ? UiBlue : UiMutedWarm);
                }
            }
            else
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int metricKey = (3 << 24) | (unit.IsEnabled ? 1 : 0);
                if (metricKey != panel.CacheRightMetricKey)
                {
                    panel.CacheRightMetricKey = metricKey;
                    if (panel.CapValueText != null && GUIStyle.Font != null && !ReferenceEquals(panel.CapValueText.Font, GUIStyle.Font))
                    {
                        panel.CapValueText.Font = GUIStyle.Font;
                    }
                    string fixedBarrierLabel = GetLoc("shield.ui.fixedbarrier", "Fixed Barrier");
                    SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, fixedBarrierLabel, unit.IsEnabled ? UiBlue : UiMutedWarm);
                }
            }

            // Unit Integrity Bar (default: engineering % readout + exact HP/MaxHP in tooltip; numeric mode shows full HP)
            bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;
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
                string hpLine = showNumeric
                    ? $"{hpInt.ToString("N0", CultureInfo.InvariantCulture)} / {maxHpInt.ToString("N0", CultureInfo.InvariantCulture)} ({pctInt}%)"
                    : $"{pctInt}%";
                SetNumericTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, hpLine, UiTextNormal);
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
                if (capInt >= 0)
                {
                    SetNumericTextIfChanged(panel.SecondaryValueText, ref panel.CacheSecondary, $"{capInt}%", capBarCol);
                }
                else
                {
                    if (panel.SecondaryValueText != null && GUIStyle.Font != null && !ReferenceEquals(panel.SecondaryValueText.Font, GUIStyle.Font))
                    {
                        panel.SecondaryValueText.Font = GUIStyle.Font;
                    }
                    SetTextIfChanged(panel.SecondaryValueText, ref panel.CacheSecondary, GetLoc("shield.ui.directgrid", "Direct Grid"), capBarCol);
                }
            }
            else if (panel.SecondaryValueText != null && panel.SecondaryValueText.TextColor != capBarCol)
            {
                panel.SecondaryValueText.TextColor = capBarCol;
            }

            // Switches: Left adapts between Focus Mode (30°) on Cores, Turret Aimed on Weapon Turrets, and latched Fixed Barrier on EVA Retrofits
            string leftCaption = isFixedBarrier
                ? GetLoc("shield.ui.fixedbarrier", "Fixed Barrier")
                : (isTurretAddon
                    ? GetLoc("shield.ui.aimedturret", "Turret Aimed")
                    : GetLoc("shield.ui.focusmode", "Focus Mode (30°)"));
            SetDynamicCaptionIfChanged(
                panel.LeftSwitchCaptionText,
                ref panel.CacheLeftSwitchCaption,
                leftCaption,
                panel.TileCaptionBaseScale);

            if (panel.FocusSwitch != null)
            {
                SetToolTipIfChanged(panel.FocusSwitch, ref panel.CacheFocusSwitchTooltip, leftCaption);
                if (isFixedBarrier)
                {
                    panel.FocusSwitch.Enabled = false;
                    panel.FocusSwitch.Selected = true;
                    SetLedState(panel.FocusLed, true);
                }
                else if (isTurretAddon)
                {
                    panel.FocusSwitch.Enabled = false;
                    panel.FocusSwitch.Selected = false;
                    SetLedState(panel.FocusLed, false);
                }
                else if (now >= panel.FocusLockUntil)
                {
                    bool focusOn = unit.FocusMode && unit.ShieldDef.SupportsFocusMode;
                    panel.FocusSwitch.Enabled = unit.ShieldDef.SupportsFocusMode;
                    panel.FocusSwitch.Selected = focusOn;
                    SetLedState(panel.FocusLed, focusOn);
                }
            }

            if (panel.OverchargeSwitch != null && now >= panel.OverchargeLockUntil)
            {
                bool ocOn = unit.OverchargeMode && unit.ShieldDef.SupportsOvercharge;
                panel.OverchargeSwitch.Enabled = unit.ShieldDef.SupportsOvercharge;
                panel.OverchargeSwitch.Selected = ocOn;
                SetLedState(panel.OverchargeLed, ocOn);
            }

            // Bottom-Left Tile: Bearing (DigitalFrameDark recessed numeric readout)
            if (isFixedBarrier)
            {
                float fixedDeg = ShieldMath.NormalizeAngleDeg(unitMountCenterDeg);
                panel.FixedBarrierBearingDeg = fixedDeg;
                panel.LocalAimAngleDeg = fixedDeg;
                int deg = ((int)Math.Round(fixedDeg)) % 360;
                Color fixedCol = unit.IsEnabled ? UiTextNormal : UiMutedWarm;
                if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
                {
                    panel.CacheAimDeg = deg;
                    SetNumericTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", fixedCol);
                }
                else if (panel.AimValueText != null && panel.AimValueText.TextColor != fixedCol)
                {
                    panel.AimValueText.TextColor = fixedCol;
                }
            }
            else if (isTurretAddon)
            {
                float turretDeg = ResolveLiveTurretBearingDeg(unit, unitMountCenterDeg);
                panel.TurretAddonBearingDeg = turretDeg;
                panel.LocalAimAngleDeg = turretDeg;
                int deg = ((int)Math.Round(turretDeg)) % 360;
                Color turretCol = unit.IsEnabled ? UiTextNormal : UiMutedWarm;
                if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
                {
                    panel.CacheAimDeg = deg;
                    SetNumericTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", turretCol);
                }
                else if (panel.AimValueText != null && panel.AimValueText.TextColor != turretCol)
                {
                    panel.AimValueText.TextColor = turretCol;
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
                if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
                {
                    panel.CacheAimDeg = deg;
                    SetNumericTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", UiTextNormal);
                }
                else if (panel.AimValueText != null && panel.AimValueText.TextColor != UiTextNormal)
                {
                    panel.AimValueText.TextColor = UiTextNormal;
                }
            }

            // Bottom-Right Tile: Mode / Special Telemetry (cached against integer keys for 0 steady-state GC)
            if (isHeavyCore)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.crush", "Crush Buffer"),
                    panel.TileCaptionBaseScale);

                int crushKey = ComputeCrushBufferCacheKey(unit, tag: 1);
                if (crushKey != panel.CacheModeBadgeKey)
                {
                    panel.CacheModeBadgeKey = crushKey;
                    string crushVal = FormatUnitCrushBufferValue(unit, out Color crushCol);
                    if (unit.FocusMode)
                    {
                        if (panel.ExtraBadgeText != null && GUIStyle.Font != null && !ReferenceEquals(panel.ExtraBadgeText.Font, GUIStyle.Font))
                        {
                            panel.ExtraBadgeText.Font = GUIStyle.Font;
                        }
                        SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, crushVal, crushCol);
                    }
                    else
                    {
                        SetNumericTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, crushVal, crushCol);
                    }
                }
            }
            else if (isTurretAddon)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int arcDeg = (int)Math.Round(Math.Clamp(unitEffectiveArcDeg, 1f, 360f));
                int modeKey = (4 << 24) | ((unit.IsEnabled ? 1 : 0) << 16) | arcDeg;
                if (modeKey != panel.CacheModeBadgeKey)
                {
                    panel.CacheModeBadgeKey = modeKey;
                    if (panel.ExtraBadgeText != null && GUIStyle.Font != null && !ReferenceEquals(panel.ExtraBadgeText.Font, GUIStyle.Font))
                    {
                        panel.ExtraBadgeText.Font = GUIStyle.Font;
                    }
                    string degStr = arcDeg.ToString(CultureInfo.InvariantCulture);
                    string badge = GetLocWithVar("shield.ui.aimeddeg", "[deg]", degStr, $"{degStr}° Aimed");
                    SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, badge, unit.IsEnabled ? UiBlue : UiMutedWarm);
                }
            }
            else if (isFixedBarrier)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int arcDeg = (int)Math.Round(Math.Clamp(unitEffectiveArcDeg, 1f, 360f));
                int modeKey = (2 << 24) | ((unit.OverchargeMode ? 1 : 0) << 16) | arcDeg;
                if (modeKey != panel.CacheModeBadgeKey)
                {
                    panel.CacheModeBadgeKey = modeKey;
                    if (panel.ExtraBadgeText != null && GUIStyle.Font != null && !ReferenceEquals(panel.ExtraBadgeText.Font, GUIStyle.Font))
                    {
                        panel.ExtraBadgeText.Font = GUIStyle.Font;
                    }
                    string degStr = arcDeg.ToString(CultureInfo.InvariantCulture);
                    string badge = unit.OverchargeMode
                        ? GetLoc("shield.ui.overcharge", "Overcharge")
                        : GetLocWithVar("shield.ui.fixeddeg", "[deg]", degStr, $"{degStr}° Fixed");
                    SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, badge, unit.OverchargeMode ? UiTextBright : UiBlue);
                }
            }
            else
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int modeKey = (3 << 24) | ((unit.OverchargeMode ? 1 : 0) << 1) | (unit.FocusMode ? 1 : 0);
                if (modeKey != panel.CacheModeBadgeKey)
                {
                    panel.CacheModeBadgeKey = modeKey;
                    if (panel.ExtraBadgeText != null && GUIStyle.Font != null && !ReferenceEquals(panel.ExtraBadgeText.Font, GUIStyle.Font))
                    {
                        panel.ExtraBadgeText.Font = GUIStyle.Font;
                    }
                    string modeBadge = unit.OverchargeMode
                        ? GetLoc("shield.ui.overcharge", "Overcharge")
                        : (unit.FocusMode ? GetLoc("shield.ui.focusmode", "Focus Mode (30°)") : GetLoc("shield.ui.mode.360", "360° Shield"));
                    SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, modeBadge, unit.OverchargeMode ? UiTextBright : (unit.FocusMode ? UiBlue : UiMutedWarm));
                }
            }

            // Recharge Slider
            if (panel.RechargeSlider != null) { panel.RechargeSlider.Enabled = true; }
            float displayRate = SyncRechargeSliderVisual(panel, unit.RechargeRatePct, now, dimmed: false);
            UpdateConsoleUpgradeTooltips(
                panel,
                unitState: unit,
                effectiveMaxHpInt: maxHpInt,
                displayRechargeRate: displayRate);
        }

        private static int ComputeCrushBufferCacheKey(ShieldRuntimeState unit, int tag)
        {
            bool crushReady = ShieldMath.CanBufferCrushDepth(unit.ShieldDef, unit.IsEnabled, unit.IsOperational, unit.FocusMode);
            int crushMeters = (int)Math.Round(
                unit.ShieldDef.GetEffectiveCrushDepthBufferMeters(ShieldDefinitions.Settings.CrushDepthBufferMeters));
            return (tag << 24)
                | ((unit.FocusMode ? 1 : 0) << 22)
                | ((crushReady ? 1 : 0) << 21)
                | (crushMeters & 0x1FFFFF);
        }

        private static void ReadConsoleUpgradeLevels(
            Item? unitItem,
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

            if (unitItem == null || unitItem.Removed) { return; }

            capLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdCapacity);
            effLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdEfficiency);
            recLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdRecharge);
            rebLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdReboot);
            hardLvl = SubmarineShieldManager.GetUpgradeLevel(unitItem, ShieldDefinitions.UpgradeIdHardening);
        }

        private enum UpgradeBonusKind : byte
        {
            Capacity = 0,
            Efficiency = 1,
            Recharge = 2,
            Reboot = 3,
            Hardening = 4
        }

        private static string FormatSingleUpgradeBonus(UpgradeBonusKind kind, int level)
        {
            string lvlStr = level.ToString(CultureInfo.InvariantCulture);
            switch (kind)
            {
                case UpgradeBonusKind.Capacity:
                {
                    int capPct = (int)Math.Round(ShieldDefinitions.GlobalRules.UpgradeCapacityBonusPerLevel * level * 100f);
                    string pctStr = capPct.ToString(CultureInfo.InvariantCulture);
                    return GetLocWithVars(
                        "shield.ui.upgrade.capacity",
                        "[level]", lvlStr,
                        "[pct]", pctStr,
                        $"Capacity Lv.{lvlStr} (+{pctStr}% HP)");
                }
                case UpgradeBonusKind.Efficiency:
                {
                    float effMult = Math.Max(0.70f, 1f - ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel * level);
                    int effRedPct = (int)Math.Round((1f - effMult) * 100f);
                    string pctStr = effRedPct.ToString(CultureInfo.InvariantCulture);
                    return GetLocWithVars(
                        "shield.ui.upgrade.efficiency",
                        "[level]", lvlStr,
                        "[pct]", pctStr,
                        $"Efficiency Lv.{lvlStr} (-{pctStr}% kW)");
                }
                case UpgradeBonusKind.Recharge:
                {
                    float recMult = ShieldMath.ComputeRechargeRateMultiplier(level, ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel);
                    int recPct = (int)Math.Round((recMult - 1f) * 100f);
                    string pctStr = recPct.ToString(CultureInfo.InvariantCulture);
                    return GetLocWithVars(
                        "shield.ui.upgrade.recharge",
                        "[level]", lvlStr,
                        "[pct]", pctStr,
                        $"Shield Recharge Lv.{lvlStr} (+{pctStr}%)");
                }
                case UpgradeBonusKind.Reboot:
                {
                    int rebRedPct = (int)Math.Round((1f - ShieldMath.ComputeRebootTimeMultiplier(level)) * 100f);
                    string pctStr = rebRedPct.ToString(CultureInfo.InvariantCulture);
                    return GetLocWithVars(
                        "shield.ui.upgrade.reboot",
                        "[level]", lvlStr,
                        "[pct]", pctStr,
                        $"Reboot Lv.{lvlStr} (-{pctStr}% Delay)");
                }
                case UpgradeBonusKind.Hardening:
                {
                    int empRedPct = (int)Math.Round((1f - ShieldMath.ComputeHardeningDamageMultiplier(level)) * 100f);
                    int wearRedPct = (int)Math.Round((1f - ShieldMath.ComputeHardeningWearMultiplier(level)) * 100f);
                    string empStr = empRedPct.ToString(CultureInfo.InvariantCulture);
                    string wearStr = wearRedPct.ToString(CultureInfo.InvariantCulture);
                    return GetLocWithThreeVars(
                        "shield.ui.upgrade.hardening",
                        "[level]", lvlStr,
                        "[emp]", empStr,
                        "[wear]", wearStr,
                        $"Hardening Lv.{lvlStr} (-{empStr}% EMP, -{wearStr}% Wear)");
                }
                default:
                    return string.Empty;
            }
        }

        internal static string FormatUpgradeSummary(
            int capLvl,
            int effLvl,
            int recLvl,
            int rebLvl,
            int hardLvl)
        {
            string prefix = GetLoc("shield.ui.upgrades.header", "Upgrades");

            if (capLvl <= 0 && effLvl <= 0 && recLvl <= 0 && rebLvl <= 0 && hardLvl <= 0)
            {
                return $"{prefix}: {GetLoc("shield.ui.upgrades.none", "No Outpost upgrades installed")}";
            }

            var sb = new StringBuilder(128);
            sb.Append(prefix).Append(": ");
            bool first = true;

            if (capLvl > 0) { AppendPart(sb, ref first, FormatSingleUpgradeBonus(UpgradeBonusKind.Capacity, capLvl)); }
            if (effLvl > 0) { AppendPart(sb, ref first, FormatSingleUpgradeBonus(UpgradeBonusKind.Efficiency, effLvl)); }
            if (recLvl > 0) { AppendPart(sb, ref first, FormatSingleUpgradeBonus(UpgradeBonusKind.Recharge, recLvl)); }
            if (rebLvl > 0) { AppendPart(sb, ref first, FormatSingleUpgradeBonus(UpgradeBonusKind.Reboot, rebLvl)); }
            if (hardLvl > 0) { AppendPart(sb, ref first, FormatSingleUpgradeBonus(UpgradeBonusKind.Hardening, hardLvl)); }

            return sb.ToString();

            static void AppendPart(StringBuilder builder, ref bool isFirst, string part)
            {
                if (!isFirst) { builder.Append(" · "); }
                builder.Append(part);
                isFirst = false;
            }
        }

        private static float ComputeEffectiveRechargeHpPerSec(
            ShieldRuntimeState? unitState,
            float displayRechargeRate)
        {
            if (unitState?.ShieldDef == null) { return 0f; }

            float bonusPerLevel = ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel;
            float clampedSlider = Math.Clamp(displayRechargeRate, 0.10f, 1.0f);
            int recLvl = unitState.Item != null && !unitState.Item.Removed
                ? SubmarineShieldManager.GetUpgradeLevel(unitState.Item, ShieldDefinitions.UpgradeIdRecharge)
                : 0;
            return unitState.ShieldDef.RechargeRate
                * ShieldMath.ComputeRechargeRateMultiplier(recLvl, bonusPerLevel)
                * clampedSlider;
        }

        private static void UpdateConsoleUpgradeTooltips(
            DiegeticPanel panel,
            ShieldRuntimeState? unitState,
            int effectiveMaxHpInt,
            float displayRechargeRate)
        {
            Item? unitItem = unitState?.Item;
            ReadConsoleUpgradeLevels(unitItem, out int capLvl, out int effLvl, out int recLvl, out int rebLvl, out int hardLvl);

            float effRechHpPerSec = ComputeEffectiveRechargeHpPerSec(unitState, displayRechargeRate);
            int effRechTenths = (int)Math.Round(Math.Max(0f, effRechHpPerSec) * 10f);

            bool hasUnit = unitItem != null;
            bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;
            int curHpInt = unitState != null ? (int)Math.Round(unitState.CurrentHp) : -1;
            int curPctInt = unitState != null ? (int)Math.Round(unitState.NormalizedCharge * 100f) : 0;
            int combinedHpKey = unitState != null ? unchecked(((curHpInt + 1) * 397) ^ effectiveMaxHpInt) : -1;

            int levelKey = ((showNumeric ? 1 : 0) << 21)
                | ((hasUnit ? 1 : 0) << 20)
                | (Math.Clamp(capLvl, 0, 15) << 16)
                | (Math.Clamp(effLvl, 0, 15) << 12)
                | (Math.Clamp(recLvl, 0, 15) << 8)
                | (Math.Clamp(rebLvl, 0, 15) << 4)
                | Math.Clamp(hardLvl, 0, 15);

            if (levelKey == panel.CacheUpgradeLevelKey &&
                combinedHpKey == panel.CacheUpgradeTipMaxHpInt &&
                effRechTenths == panel.CacheUpgradeTipRechTenths)
            {
                return;
            }
            panel.CacheUpgradeLevelKey = levelKey;
            panel.CacheUpgradeTipMaxHpInt = combinedHpKey;
            panel.CacheUpgradeTipRechTenths = effRechTenths;

            string noneStr = GetLoc("shield.ui.upgrades.none", "No Outpost upgrades installed");

            // 1) Target Selector: selector hint + full 5-upgrade summary for the selected unit
            string baseTargetHint = GetLoc("shield.ui.target.tooltip", "Cycle between connected submarine shield units");
            string targetTooltip = hasUnit
                ? $"{baseTargetHint}\n{FormatUpgradeSummary(capLvl, effLvl, recLvl, rebLvl, hardLvl)}"
                : baseTargetHint;
            if (SetToolTipIfChanged(panel.TargetLabelFrame, ref panel.CacheTargetTooltip, targetTooltip) &&
                panel.TargetLabelText != null)
            {
                panel.TargetLabelText.ToolTip = targetTooltip;
            }

            // 2) Integrity Bar: exact Current / Max HP (%) + Capacity upgrade bonus
            string integrityLbl = GetLoc("shield.ui.integrity", "Integrity");
            string capPart = capLvl > 0 ? FormatSingleUpgradeBonus(UpgradeBonusKind.Capacity, capLvl) : noneStr;
            string integrityTip = effectiveMaxHpInt > 0 && curHpInt >= 0
                ? $"{integrityLbl}: {curHpInt.ToString("N0", CultureInfo.InvariantCulture)} / {effectiveMaxHpInt.ToString("N0", CultureInfo.InvariantCulture)} ({curPctInt}%) · {capPart}"
                : $"{integrityLbl}: -- · {capPart}";
            SetToolTipIfChanged(panel.IntegrityBar, ref panel.CacheIntegrityTooltip, integrityTip);

            // 3) Power Load Tile: Efficiency (-X% kW)
            string powerLbl = GetLoc("shield.ui.powerload", "Power Load");
            string powerTip = effLvl > 0
                ? $"{powerLbl}: {FormatSingleUpgradeBonus(UpgradeBonusKind.Efficiency, effLvl)}"
                : $"{powerLbl}: {noneStr}";
            SetToolTipIfChanged(panel.PowerLoadTileFrame, ref panel.CachePowerLoadTooltip, powerTip);

            // 4) Recharge Rate Slider (track + thumb): %/s by default (HP/s when ShowNumericReadouts is enabled) + upgrades
            string rechargeLbl = GetLoc("rechargerate", "Recharge rate");
            string ratePrefix;
            if (effRechTenths > 0)
            {
                if (showNumeric || effectiveMaxHpInt <= 0)
                {
                    string rateStr = (effRechTenths / 10f).ToString("F1", CultureInfo.InvariantCulture);
                    ratePrefix = GetLocWithVar("shield.ui.hppersec", "[rate]", rateStr, $"{rateStr} HP/s");
                }
                else
                {
                    float pctPerSec = (effRechHpPerSec / effectiveMaxHpInt) * 100f;
                    string pctRateStr = pctPerSec.ToString("F1", CultureInfo.InvariantCulture);
                    ratePrefix = GetLocWithVar("shield.ui.pctpersec", "[rate]", pctRateStr, $"{pctRateStr}%/s");
                }
            }
            else
            {
                ratePrefix = "--";
            }
            string rechargeTip;
            if (recLvl > 0 || rebLvl > 0)
            {
                var rsb = new StringBuilder(112);
                rsb.Append(rechargeLbl).Append(": ").Append(ratePrefix).Append(" · ");
                if (recLvl > 0) { rsb.Append(FormatSingleUpgradeBonus(UpgradeBonusKind.Recharge, recLvl)); }
                if (rebLvl > 0)
                {
                    if (recLvl > 0) { rsb.Append(" · "); }
                    rsb.Append(FormatSingleUpgradeBonus(UpgradeBonusKind.Reboot, rebLvl));
                }
                rechargeTip = rsb.ToString();
            }
            else
            {
                rechargeTip = $"{rechargeLbl}: {ratePrefix} · {noneStr}";
            }
            if (SetToolTipIfChanged(panel.RechargeSlider, ref panel.CacheRechargeTooltip, rechargeTip) &&
                panel.RechargeSlider?.Bar != null)
            {
                panel.RechargeSlider.Bar.ToolTip = rechargeTip;
            }
        }

        internal static string FormatUnitCrushBufferValue(ShieldRuntimeState unit, out Color color)
        {
            bool crushReady = ShieldMath.CanBufferCrushDepth(unit.ShieldDef, unit.IsEnabled, unit.IsOperational, unit.FocusMode);
            int crushMeters = (int)Math.Round(
                unit.ShieldDef.GetEffectiveCrushDepthBufferMeters(ShieldDefinitions.Settings.CrushDepthBufferMeters));
            if (unit.FocusMode)
            {
                color = UiOrange;
                return GetLoc("shield.ui.only360", "360° Only");
            }
            color = crushReady ? UiGreen : UiMutedWarm;
            string metersStr = crushMeters.ToString(CultureInfo.InvariantCulture);
            return GetLocWithVar("shield.ui.crushmeters", "[meters]", metersStr, $"+{metersStr} m");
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

            UpdateCachedStatusLine(panel, state, status);

            // Real electrical grid check (never use Powered.Voltage on unwired 0 kW items!)
            var powered = FindPrimaryPowered(panel.Item);
            bool hasGridWire = powered?.powerIn?.Grid != null;
            bool gridPowered = hasGridWire && powered!.powerIn!.Grid!.Voltage >= Math.Max(0.1f, powered.MinVoltage);
            float cellPct = GetContainedBatteryPct(panel.Item);

            ShieldDefinitions.ResolveDomeRadiusBounds(state.ShieldDef, out float minR, out float maxR, out _);
            bool userDragging = panel.DomeRadiusSlider != null &&
                                (ReferenceEquals(GUIScrollBar.DraggingBar, panel.DomeRadiusSlider) || now < panel.SliderLockUntil);
            float liveRadius = Math.Clamp(userDragging ? panel.LocalDomeRadiusPx : state.DomeRadiusPx, minR, maxR);
            if (!userDragging)
            {
                panel.LocalDomeRadiusPx = liveRadius;
            }
            float pwrScale = ShieldMath.ComputeDomeRadiusPowerScale(liveRadius);

            // Power Source (integer-key guarded)
            int kwInt = gridPowered && state.IsEnabled ? (int)Math.Round(ResolveDisplayPowerKw(panel.Item, state)) : 0;
            int cellInt = cellPct > 0.1f ? (int)Math.Round(cellPct) : -1;
            int sourceKey = gridPowered
                ? ((1 << 24) | ((state.IsEnabled ? 1 : 0) << 23) | (kwInt & 0x7FFFFF))
                : (cellInt >= 0 ? ((2 << 24) | cellInt) : (3 << 24));
            if (sourceKey != panel.CacheGridInt)
            {
                panel.CacheGridInt = sourceKey;
                string sourceText;
                Color sourceCol;
                if (gridPowered)
                {
                    string kwUnit = GetLoc("kilowatt", "kW");
                    sourceText = $"{GetLoc("shield.ui.directgrid", "Direct Grid")}: {kwInt.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
                    sourceCol = state.IsEnabled ? UiGreen : UiMutedWarm;
                }
                else if (cellInt >= 0)
                {
                    sourceText = $"{GetLoc("shield.ui.cell", "Battery")}: {cellInt}%";
                    sourceCol = cellPct < 20f ? UiOrange : UiTextBright;
                }
                else
                {
                    sourceText = GetLoc("shield.ui.nobattery", "No Battery");
                    sourceCol = UiOrange;
                }
                SetTextIfChanged(panel.GridValueText, ref panel.CacheGrid, sourceText, sourceCol);
            }

            // Power Draw multiplier (integer-key guarded, DigitalFrameDark numeric readout)
            int scaleHundredths = (int)Math.Round(pwrScale * 100f);
            Color scaleCol = pwrScale > 1.35f ? UiOrange : UiTextNormal;
            if (scaleHundredths != panel.CacheCapInt)
            {
                panel.CacheCapInt = scaleHundredths;
                string scaleStr = (scaleHundredths / 100f).ToString("F2", CultureInfo.InvariantCulture);
                SetNumericTextIfChanged(panel.CapValueText, ref panel.CacheCap, $"{scaleStr}×", scaleCol);
            }
            else if (panel.CapValueText != null && panel.CapValueText.TextColor != scaleCol)
            {
                panel.CapValueText.TextColor = scaleCol;
            }

            // Integrity Bar + integer-key guarded text (% by default, exact HP/MaxHP in hover tooltip & numeric mode)
            bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;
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
                string fullHp = $"{hpInt.ToString("N0", CultureInfo.InvariantCulture)} / {maxHpInt.ToString("N0", CultureInfo.InvariantCulture)} ({pctInt}%)";
                string hpLine = showNumeric ? fullHp : $"{pctInt}%";
                SetNumericTextIfChanged(panel.IntegrityValueText, ref panel.CacheIntegrity, hpLine, UiTextNormal);
                string integrityLbl = GetLoc("shield.ui.integrity", "Integrity");
                SetToolTipIfChanged(panel.IntegrityBar, ref panel.CacheIntegrityTooltip, $"{integrityLbl}: {fullHp}");
            }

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

            // Coverage summary readout in meters (100 px = 1.0 m, integer-key guarded)
            int radIntVal = (int)Math.Round(liveRadius);
            int covKey = ((radIntVal & 0xFFF) << 12) | (scaleHundredths & 0xFFF);
            Color covCol = state.IsOperational ? UiGreen : UiMutedWarm;
            if (covKey != panel.CacheDomeCoverageKey)
            {
                panel.CacheDomeCoverageKey = covKey;
                string metersStr = FormatMetersFromPx(radIntVal);
                string scaleStr = (scaleHundredths / 100f).ToString("F2", CultureInfo.InvariantCulture);
                string coverageLine = GetLocWithVars(
                    "shield.ui.domecoverage",
                    "[meters]", metersStr,
                    "[scale]", scaleStr,
                    $"Coverage: {metersStr} m ({scaleStr}× power)");
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, coverageLine, covCol);
            }
            else if (panel.ExtraBadgeText != null && panel.ExtraBadgeText.TextColor != covCol)
            {
                panel.ExtraBadgeText.TextColor = covCol;
            }
        }

        // ---- Control Toggle & Slider Sync Helpers ----

        private static void HandleLeftConsoleSwitchClick(DiegeticPanel panel)
        {
            if (panel.SelectedUnitIsFixedBarrier || panel.SelectedUnitIsTurretAddon) { return; }
            ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil);
        }

        private static void ToggleConsoleOrShieldFlag(DiegeticPanel panel, ShieldControlOp op, ref double lockUntil)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            ushort targetId = 0;
            bool currentVal;
            double now = Timing.TotalTime;
            bool optimisticVal = false;
            bool useOptimistic = now < lockUntil && TryGetOptimisticButtonState(panel, op, out optimisticVal);

            try
            {
                if (panel.Archetype == PanelArchetype.SubConsole)
                {
                    CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
                    var selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out _);
                    if (selected == null || panel.SelectedTargetItemId == 0)
                    {
                        return;
                    }
                    targetId = panel.SelectedTargetItemId;
                    currentVal = useOptimistic
                        ? optimisticVal
                        : ReadToggleStateFromRuntime(selected, op, checkCapabilities: true);
                }
                else
                {
                    var state = ShieldStateStore.GetOrCreate(panel.Item);
                    currentVal = useOptimistic
                        ? optimisticVal
                        : (state != null && ReadToggleStateFromRuntime(state, op, checkCapabilities: false));
                }
            }
            finally
            {
                ClearScratchLists();
            }

            bool nextVal = !currentVal;
            lockUntil = now + SwitchPostClickGuardSec;

            ApplyOptimisticToggleVisual(panel, op, nextVal);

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

        private static bool ReadToggleStateFromRuntime(ShieldRuntimeState state, ShieldControlOp op, bool checkCapabilities)
        {
            return op switch
            {
                ShieldControlOp.SetEnabled => state.IsEnabled,
                ShieldControlOp.SetFocusMode => (!checkCapabilities || state.ShieldDef.SupportsFocusMode) && state.FocusMode,
                ShieldControlOp.SetOvercharge => (!checkCapabilities || state.ShieldDef.SupportsOvercharge) && state.OverchargeMode,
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
            }
        }

        private static float SyncRechargeSliderVisual(DiegeticPanel panel, float authRate, double now, bool dimmed = false)
        {
            float clamped = Math.Clamp(authRate, 0.10f, 1.00f);
            var slider = panel.RechargeSlider;
            if (slider == null)
            {
                return clamped;
            }

            bool userDragging = !dimmed && (ReferenceEquals(GUIScrollBar.DraggingBar, slider) || now < panel.SliderLockUntil);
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
            return displayRate;
        }

        private static void UpdateSliderTrackVisual(DiegeticPanel panel, float rate, bool dimmed = false)
        {
            int pct = dimmed ? -1 : (int)Math.Round(Math.Clamp(rate, 0.10f, 1.00f) * 100f);
            Color pctCol = dimmed ? UiMutedWarm : UiTextNormal;
            if (pct != panel.CacheSliderInt)
            {
                panel.CacheSliderInt = pct;
                string txt = dimmed ? "--" : $"{pct}%";
                SetNumericTextIfChanged(panel.RechargePctText, ref panel.CacheSlider, txt, pctCol);
            }
            else if (panel.RechargePctText != null && panel.RechargePctText.TextColor != pctCol)
            {
                panel.RechargePctText.TextColor = pctCol;
            }

            if (panel.RechargeSliderTrackFill != null)
            {
                float fillNorm = dimmed ? 0.04f : Math.Clamp((rate - 0.10f) / 0.90f, 0.04f, 1.0f);
                SetRelativeSizeIfChanged(panel.RechargeSliderTrackFill.RectTransform, new Vector2(0.90f * fillNorm, 0.36f));
                Color trackCol = dimmed ? UiMutedWarm * 0.25f : UiBlue * 0.55f;
                if (panel.RechargeSliderTrackFill.Color != trackCol)
                {
                    panel.RechargeSliderTrackFill.Color = trackCol;
                }
            }
        }

        private static void UpdateDomeRadiusTrackVisual(DiegeticPanel panel, float radiusPx, float minR, float maxR)
        {
            int radInt = (int)Math.Round(radiusPx);
            if (radInt != panel.CacheSliderInt)
            {
                panel.CacheSliderInt = radInt;
                float pwrScale = ShieldMath.ComputeDomeRadiusPowerScale(radiusPx);
                string metersStr = FormatMetersFromPx(radInt);
                string radMeters = GetLocWithVar("shield.ui.radiusmeters", "[meters]", metersStr, $"{metersStr} m");
                string radTxt = $"{radMeters} ({pwrScale.ToString("F2", CultureInfo.InvariantCulture)}×)";
                SetNumericTextIfChanged(panel.DomeRadiusText, ref panel.CacheSlider, radTxt, pwrScale > 1.35f ? UiOrange : UiTextNormal);
            }

            if (panel.DomeRadiusTrackFill != null)
            {
                float fillNorm = Math.Clamp((radiusPx - minR) / Math.Max(1f, maxR - minR), 0.04f, 1.0f);
                SetRelativeSizeIfChanged(panel.DomeRadiusTrackFill.RectTransform, new Vector2(0.90f * fillNorm, 0.36f));
            }
        }

        // ---- Unified Status Metadata & Telemetry Utility Helpers ----

        private static void ResolveBaseStatusMetadata(
            ShieldStatusKind status,
            out string locKey,
            out string fallback,
            out Color color)
        {
            switch (status)
            {
                case ShieldStatusKind.Off:
                    locKey = "shield.ui.status.off"; fallback = "Off"; color = UiMutedWarm; return;
                case ShieldStatusKind.Interference:
                    locKey = "shield.ui.status.interference"; fallback = "Interference"; color = UiOrange; return;
                case ShieldStatusKind.NoBattery:
                    locKey = "shield.ui.status.nobattery"; fallback = "No Battery"; color = UiOrange; return;
                case ShieldStatusKind.Online:
                    locKey = "shield.ui.status.online"; fallback = "Online"; color = UiGreen; return;
                case ShieldStatusKind.Recharging:
                    locKey = "shield.ui.status.recharging"; fallback = "Recharging"; color = UiBlue; return;
                case ShieldStatusKind.Overcharged:
                    locKey = "shield.ui.status.overcharged"; fallback = "Overcharged"; color = UiTextBright; return;
                case ShieldStatusKind.LowVoltage:
                    locKey = "shield.ui.status.lowvoltage"; fallback = "Low Voltage"; color = UiOrange; return;
                case ShieldStatusKind.Collapsed:
                    locKey = "shield.ui.status.collapsed"; fallback = "Collapsed"; color = UiRed; return;
                case ShieldStatusKind.EmpDisrupted:
                    locKey = "shield.ui.status.empdisrupted"; fallback = "EMP Disrupted"; color = UiViolet; return;
                case ShieldStatusKind.ArmedStandby:
                    locKey = "shield.ui.status.armed"; fallback = "Standby"; color = UiGreen; return;
                case ShieldStatusKind.Sealing:
                    locKey = "shield.ui.status.sealing"; fallback = "Sealing"; color = UiGreen; return;
                default:
                    locKey = "shield.ui.status.off"; fallback = "Off"; color = UiMutedWarm; return;
            }
        }

        internal static string FormatStatusLine(ShieldRuntimeState state, ShieldStatusKind status, out Color color)
        {
            if (status == ShieldStatusKind.Online && state.FocusMode)
            {
                color = UiBlue;
                return GetLoc("shield.ui.focusmode", "Focus Mode (30°)");
            }

            ResolveBaseStatusMetadata(status, out string locKey, out string fallback, out color);
            string label = GetLoc(locKey, fallback);
            float lockoutRem = ResolveRemainingLockoutSec(state, status);

            if ((status == ShieldStatusKind.Collapsed || status == ShieldStatusKind.EmpDisrupted) && lockoutRem > 0.05f)
            {
                return $"{label} ({lockoutRem.ToString("F1", CultureInfo.InvariantCulture)}s)";
            }
            if (status == ShieldStatusKind.Sealing && state.ActiveSealedBreachCount > 0)
            {
                int maxBreaches = state.ShieldDef.MaxSealedBreaches > 0
                    ? state.ShieldDef.MaxSealedBreaches
                    : ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches;
                return maxBreaches > 0
                    ? $"{label} ({state.ActiveSealedBreachCount}/{maxBreaches})"
                    : $"{label} ({state.ActiveSealedBreachCount})";
            }
            return label;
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
            if (!float.IsFinite(v) || v < 0f) { v = 0f; }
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

        private static void SetLedState(GUITickBox? led, bool lit)
        {
            if (led != null && led.Selected != lit)
            {
                led.SetSelected(lit, callOnSelected: false);
            }
        }

        internal static float GetItemBaseWearablePressureProtection(Item? item)
        {
            if (item == null || item.Removed) { return 0f; }
            var wearable = item.GetComponent<Wearable>();
            if (wearable == null || !float.IsFinite(wearable.PressureProtection) || wearable.PressureProtection <= 0f)
            {
                return 0f;
            }
            return wearable.PressureProtection;
        }

        internal static float GetContainedBatteryPct(Item item)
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
                    if (contained == null || contained.Removed || !PersonalShieldManager.IsBatteryCell(contained)) { continue; }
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
    }
}

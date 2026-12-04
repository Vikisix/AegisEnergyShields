using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-side management UI enhancement for all Aegis Energy Shield devices and consoles:
    /// <list type="bullet">
    ///   <item><description>Injects a non-overlapping live telemetry header (status line, color-coded <see cref="GUIProgressBar"/>, grid kW &amp; voltage, recharge rate, capacitor %, and directional bearing / console fleet summary) into <see cref="CustomInterface.GuiFrame"/> via Harmony Postfix on <see cref="CustomInterface.CreateGUI"/>.</description></item>
    ///   <item><description>Refreshes telemetry live and synchronizes visual <see cref="GUITickBox.Selected"/> checkmarks against authoritative <see cref="ShieldRuntimeState"/> (Bug 1C fix) across ALL 13 Aegis items (submarine shields, bridge console, and personal shields) without emitting duplicate click/network events.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldInterfaceHud
    {
        public static ShieldInterfaceHud? Instance { get; private set; }

        private static readonly Color ColorNominalCyan = new Color(126, 242, 255, 255);
        private static readonly Color ColorEmerald = new Color(79, 224, 176, 255);
        private static readonly Color ColorViolet = new Color(255, 165, 255, 255);
        private static readonly Color ColorAmber = new Color(255, 158, 61, 255);
        private static readonly Color ColorCrimson = new Color(255, 59, 78, 255);
        private static readonly Color ColorOffSlate = new Color(154, 168, 182, 255);
        private static readonly Color ColorBrightCore = new Color(232, 253, 255, 255);
        private static readonly Color ColorHeaderBg = new Color(12, 20, 28, 215);
        private static readonly Color ColorSubtleText = new Color(205, 224, 236, 255);

        private sealed class TelemetryHeader
        {
            public GUIFrame? HeaderFrame;
            public GUILayoutGroup? HeaderLayout;
            public GUITextBlock? StatusText;
            public GUIProgressBar? IntegrityBar;
            public GUITextBlock? IntegrityText;
            public GUITextBlock? PowerCapText;
            public GUITextBlock? ExtraText;

            public bool IsConsole;
            public bool HasExtraLine;
            public string LastStatus = string.Empty;
            public string LastIntegrity = string.Empty;
            public string LastPowerCap = string.Empty;
            public string LastExtra = string.Empty;
        }

        private readonly ConditionalWeakTable<CustomInterface, TelemetryHeader> _headers =
            new ConditionalWeakTable<CustomInterface, TelemetryHeader>();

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

            bool isConsole = IsShieldConsole(item);
            bool isSubShield = !isConsole && ShieldDefinitions.TryGet(item, out var def) && def.IsSubmarine;
            if (!isConsole && !isSubShield) { return; }

            try
            {
                inst.BuildTelemetryHeader(__instance, item, isConsole);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldInterfaceHud.CreateGUI error on {item.Prefab?.Identifier}: {ex.Message}");
            }
        }

        private void BuildTelemetryHeader(CustomInterface ci, Item item, bool isConsole)
        {
            // Cleanly detach any prior header if CreateGUI re-ran (e.g., on resolution change)
            if (_headers.TryGetValue(ci, out var oldHeader))
            {
                if (oldHeader.HeaderFrame?.RectTransform != null)
                {
                    oldHeader.HeaderFrame.RectTransform.Parent = null;
                }
                _headers.Remove(ci);
            }

            Point innerSize = ci.GuiFrame.Rect.Size - GUIStyle.ItemFrameMargin;
            if (innerSize.X < 100 || innerSize.Y < 90) { return; }

            bool hasExtraLine = isConsole;
            if (!isConsole && ShieldDefinitions.TryGet(item, out var def))
            {
                hasExtraLine = def.Category == ShieldCategory.SubmarineDirectional ||
                               def.Category == ShieldCategory.SubmarinePhaseEmp;
            }

            float headerFraction = hasExtraLine ? 0.36f : 0.38f;
            int minH = hasExtraLine ? 82 : 68;
            int maxH = hasExtraLine ? 110 : 94;
            int headerHeight = Math.Clamp((int)(innerSize.Y * headerFraction), minH, maxH);
            const int gapPx = 6;
            int controlsHeight = Math.Max(52, innerSize.Y - headerHeight - gapPx);

            // Recompute header height if panel was tightly constrained so header + gap + controls always fit inside innerSize
            if (headerHeight + gapPx + controlsHeight > innerSize.Y)
            {
                headerHeight = Math.Max(54, innerSize.Y - controlsHeight - gapPx);
            }

            Point frameOffset = GUIStyle.ItemFrameOffset;
            int headerOffsetY = -(innerSize.Y - headerHeight) / 2;
            int controlsOffsetY = (innerSize.Y - controlsHeight) / 2;

            // Place compact dark telemetry panel flush at the top of the inner frame
            var headerRect = new RectTransform(new Point(innerSize.X, headerHeight), ci.GuiFrame.RectTransform, Anchor.Center)
            {
                AbsoluteOffset = frameOffset + new Point(0, headerOffsetY)
            };
            var headerFrame = new GUIFrame(headerRect, style: "InnerFrame", color: ColorHeaderBg);

            var layoutRect = new RectTransform(new Vector2(0.95f, 0.90f), headerFrame.RectTransform, Anchor.Center);
            var layout = new GUILayoutGroup(layoutRect, isHorizontal: false, childAnchor: Anchor.TopCenter)
            {
                Stretch = true,
                AbsoluteSpacing = 2
            };

            float rowStatus = hasExtraLine ? 0.24f : 0.30f;
            float rowBar = hasExtraLine ? 0.28f : 0.36f;
            float rowGrid = hasExtraLine ? 0.24f : 0.32f;
            float rowExtra = 0.22f;

            var statusText = new GUITextBlock(
                new RectTransform(new Vector2(1f, rowStatus), layout.RectTransform),
                string.Empty,
                textColor: ColorNominalCyan,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                Shadow = true
            };

            var integrityBar = new GUIProgressBar(
                new RectTransform(new Vector2(1f, rowBar), layout.RectTransform),
                barSize: 1.0f,
                color: ColorNominalCyan,
                style: "GUIProgressBar",
                showFrame: true);

            var integrityText = new GUITextBlock(
                new RectTransform(new Vector2(0.96f, 1f), integrityBar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: Color.White,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true,
                Shadow = true
            };

            var powerCapText = new GUITextBlock(
                new RectTransform(new Vector2(1f, rowGrid), layout.RectTransform),
                string.Empty,
                textColor: ColorSubtleText,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.Center)
            {
                AutoScaleHorizontal = true
            };

            GUITextBlock? extraText = null;
            if (hasExtraLine)
            {
                extraText = new GUITextBlock(
                    new RectTransform(new Vector2(1f, rowExtra), layout.RectTransform),
                    string.Empty,
                    textColor: ColorNominalCyan,
                    font: GUIStyle.SmallFont,
                    textAlignment: Alignment.Center)
                {
                    AutoScaleHorizontal = true
                };
            }

            layout.Recalculate();

            // Resize & shift CustomInterface's own uiElementContainer neatly into the lower half (ZERO overlap!)
            var ctrlRt = ci.uiElementContainer.RectTransform;
            ctrlRt.NonScaledSize = new Point(innerSize.X, controlsHeight);
            ctrlRt.AbsoluteOffset = frameOffset + new Point(0, controlsOffsetY);
            ci.uiElementContainer.Recalculate();

            var header = new TelemetryHeader
            {
                HeaderFrame = headerFrame,
                HeaderLayout = layout,
                StatusText = statusText,
                IntegrityBar = integrityBar,
                IntegrityText = integrityText,
                PowerCapText = powerCapText,
                ExtraText = extraText,
                IsConsole = isConsole,
                HasExtraLine = hasExtraLine
            };

            _headers.Add(ci, header);

            // Populate initial telemetry text immediately so frame 1 is never blank
            UpdateHeaderTelemetry(header, item);
        }

        // ---- Harmony Postfix: CustomInterface.UpdateHUDComponentSpecific ----

        private static void UpdateHudPostfix(CustomInterface __instance)
        {
            var inst = Instance;
            if (inst == null || __instance == null) { return; }

            Item? item = __instance.Item;
            if (item == null || item.Removed) { return; }

            bool isConsole = IsShieldConsole(item);
            ShieldRuntimeState? state = isConsole ? null : ShieldStateStore.GetOrCreate(item);
            if (!isConsole && state == null) { return; }

            try
            {
                // 1. Refresh live telemetry header (submarine shields & bridge console)
                if (inst._headers.TryGetValue(__instance, out var header))
                {
                    if (header.HeaderFrame != null && __instance.GuiFrame != null)
                    {
                        header.HeaderFrame.Visible = __instance.GuiFrame.Visible;
                    }
                    UpdateHeaderTelemetry(header, item, state);
                }

                // 2. Bug 1C Fix: Sync visual GUITickBox.Selected with authoritative state across ALL 13 items
                SyncTickBoxVisuals(__instance, item, state, isConsole);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldInterfaceHud.UpdateHUD error on {item.Prefab?.Identifier}: {ex.Message}");
            }
        }

        // ---- Live Telemetry Formatting & Updates ----

        private static void UpdateHeaderTelemetry(TelemetryHeader header, Item item, ShieldRuntimeState? preloadedState = null)
        {
            if (header.IsConsole)
            {
                UpdateConsoleTelemetry(header, item);
                return;
            }

            var state = preloadedState ?? ShieldStateStore.GetOrCreate(item);
            if (state == null) { return; }

            var status = state.GetStatusKind();
            string statusLine = FormatStatusLine(state, status, out Color statusColor);
            SetTextIfChanged(header.StatusText, ref header.LastStatus, statusLine, statusColor);

            float pct = state.NormalizedCharge;
            int hpInt = (int)Math.Round(state.CurrentHp);
            int maxHpInt = (int)Math.Round(state.MaxHp);
            int pctInt = (int)Math.Round(pct * 100f);

            if (header.IntegrityBar != null)
            {
                header.IntegrityBar.BarSize = pct;
                header.IntegrityBar.Color = GetIntegrityBarColor(state, status);
            }

            string lblIntegrity = GetLoc("shield.ui.integrity", "INTEGRITY");
            string integrityLine = $"{lblIntegrity}: {hpInt} / {maxHpInt} ({pctInt}%)";
            SetTextIfChanged(header.IntegrityText, ref header.LastIntegrity, integrityLine, Color.White);

            // Grid draw kW, live voltage %, recharge rate %, and linked/inline capacitor charge %
            float kw = ResolveDisplayPowerKw(item, state);
            int voltagePct = ResolveDisplayVoltagePct(item, state);
            string lblGrid = GetLoc("shield.ui.grid", "GRID DRAW");
            string lblCap = GetLoc("shield.ui.capacitor", "CAPACITOR");
            string lblDirect = GetLoc("shield.ui.directgrid", "DIRECT GRID");

            string capPart = state.LinkedCapacitorChargePct >= 0f
                ? $"{lblCap}: {(int)Math.Round(state.LinkedCapacitorChargePct)}%"
                : lblDirect;

            string powerLine;
            if (state.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal)
            {
                powerLine = $"{lblGrid}: {kw.ToString("N0", CultureInfo.InvariantCulture)} kW ({voltagePct}% V) | {capPart}";
            }
            else
            {
                string lblRate = GetLoc("shield.ui.rate", "RECHARGE");
                int ratePct = (int)Math.Round(Math.Clamp(state.RechargeRatePct, 0.1f, 1.0f) * 100f);
                powerLine = $"{lblGrid}: {kw.ToString("N0", CultureInfo.InvariantCulture)} kW ({voltagePct}% V) | {lblRate}: {ratePct}% | {capPart}";
            }

            Color powerColor = status == ShieldStatusKind.LowVoltage ? ColorAmber : ColorSubtleText;
            SetTextIfChanged(header.PowerCapText, ref header.LastPowerCap, powerLine, powerColor);

            // Optional 4th line for Directional Emitters & Phase-Null Core
            if (header.ExtraText != null)
            {
                if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    string lblFacing = GetLoc("shield.ui.facing", "FACING");
                    int deg = (int)Math.Round(ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg)) % 360;
                    string modeTag = state.FixedMode ? "FIXED" : "STEER";
                    string facingLine = $"{lblFacing}: {deg:D3}° [{modeTag}]";
                    SetTextIfChanged(header.ExtraText, ref header.LastExtra, facingLine, ColorNominalCyan);
                }
                else if (state.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp)
                {
                    string modeLine = state.PhaseMode ? "MODE: ACOUSTIC PHASE STEALTH" : "MODE: EMP-HARDENED STANDARD";
                    Color modeCol = state.PhaseMode ? ColorViolet : ColorNominalCyan;
                    SetTextIfChanged(header.ExtraText, ref header.LastExtra, modeLine, modeCol);
                }
            }
        }

        private static void UpdateConsoleTelemetry(TelemetryHeader header, Item consoleItem)
        {
            Submarine? sub = consoleItem.Submarine;
            int totalCount = 0;
            int onlineCount = 0;
            int directionalCount = 0;
            bool anyOvercharge = false;
            bool anyPhase = false;
            float totalHp = 0f;
            float totalMaxHp = 0f;
            float totalKw = 0f;
            float capSum = 0f;
            int capCount = 0;

            if (sub != null && !sub.Removed)
            {
                AccumulateSubShieldList(ShieldStateStore.ActiveSubShields, sub,
                    ref totalCount, ref onlineCount, ref directionalCount, ref anyOvercharge, ref anyPhase,
                    ref totalHp, ref totalMaxHp, ref totalKw, ref capSum, ref capCount);
                AccumulateSubShieldList(ShieldStateStore.ActiveBreachSeals, sub,
                    ref totalCount, ref onlineCount, ref directionalCount, ref anyOvercharge, ref anyPhase,
                    ref totalHp, ref totalMaxHp, ref totalKw, ref capSum, ref capCount);
            }

            string lblSummary = GetLoc("shield.ui.console.summary", "SUBMARINE SHIELD GRID");
            string lblOnline = GetLoc("shield.ui.status.online", "ONLINE");
            string lblOff = GetLoc("shield.ui.status.off", "OFF (STANDBY)");

            string statusLine;
            Color statusCol;
            if (totalCount == 0)
            {
                statusLine = $"{lblSummary} — NO SHIELDS";
                statusCol = ColorOffSlate;
            }
            else if (onlineCount > 0)
            {
                statusLine = $"{lblSummary} — {onlineCount}/{totalCount} {lblOnline}";
                statusCol = anyOvercharge ? ColorBrightCore : ColorNominalCyan;
            }
            else
            {
                statusLine = $"{lblSummary} — {lblOff}";
                statusCol = ColorOffSlate;
            }
            SetTextIfChanged(header.StatusText, ref header.LastStatus, statusLine, statusCol);

            float avgPct = totalMaxHp > 1f ? Math.Clamp(totalHp / totalMaxHp, 0f, 1f) : 0f;
            if (header.IntegrityBar != null)
            {
                header.IntegrityBar.BarSize = avgPct;
                header.IntegrityBar.Color = totalCount == 0 || onlineCount == 0
                    ? ColorOffSlate
                    : (avgPct < 0.15f ? ColorCrimson : (avgPct < 0.40f ? ColorAmber : ColorNominalCyan));
            }

            string lblIntegrity = GetLoc("shield.ui.integrity", "INTEGRITY");
            string integrityLine = totalCount > 0
                ? $"{lblIntegrity}: {(int)Math.Round(totalHp)} / {(int)Math.Round(totalMaxHp)} ({(int)Math.Round(avgPct * 100f)}%)"
                : $"{lblIntegrity}: --";
            SetTextIfChanged(header.IntegrityText, ref header.LastIntegrity, integrityLine, Color.White);

            string lblGrid = GetLoc("shield.ui.grid", "GRID DRAW");
            string lblCap = GetLoc("shield.ui.capacitor", "CAPACITOR");
            string lblDirect = GetLoc("shield.ui.directgrid", "DIRECT GRID");
            string capPart = capCount > 0
                ? $"{lblCap}: {(int)Math.Round(capSum / capCount)}%"
                : lblDirect;

            string powerLine = $"{lblGrid}: {totalKw.ToString("N0", CultureInfo.InvariantCulture)} kW | {capPart}";
            SetTextIfChanged(header.PowerCapText, ref header.LastPowerCap, powerLine, ColorSubtleText);

            if (header.ExtraText != null)
            {
                string modeSummary = anyOvercharge
                    ? "OVERCHARGE"
                    : (anyPhase ? "PHASE STEALTH" : "STANDARD");
                string extraLine = $"MODE: {modeSummary} | ARCS: {directionalCount}";
                Color extraCol = anyOvercharge ? ColorBrightCore : (anyPhase ? ColorViolet : ColorNominalCyan);
                SetTextIfChanged(header.ExtraText, ref header.LastExtra, extraLine, extraCol);
            }
        }

        private static void AccumulateSubShieldList(
            System.Collections.Generic.IReadOnlyList<ShieldRuntimeState> list,
            Submarine sub,
            ref int totalCount,
            ref int onlineCount,
            ref int directionalCount,
            ref bool anyOvercharge,
            ref bool anyPhase,
            ref float totalHp,
            ref float totalMaxHp,
            ref float totalKw,
            ref float capSum,
            ref int capCount)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item == null || st.Item.Removed || st.Item.Submarine != sub) { continue; }

                totalCount++;
                if (st.IsOperational) { onlineCount++; }
                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { directionalCount++; }
                if (st.IsEnabled && st.OverchargeMode) { anyOvercharge = true; }
                if (st.IsEnabled && st.PhaseMode) { anyPhase = true; }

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

        // ---- Bug 1C Fix: Visual GUITickBox.Selected Synchronization Across All 13 Items ----

        private static void SyncTickBoxVisuals(CustomInterface ci, Item item, ShieldRuntimeState? state, bool isConsole)
        {
            if (ci.uiElements == null || ci.customInterfaceElementList == null) { return; }

            // On MP clients, avoid snapping a checkbox back while the player's local click is in-flight to the server
            bool isMpClient = GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient;
            if (isMpClient && ci.correctionTimer > 0f) { return; }

            int count = Math.Min(ci.uiElements.Count, ci.customInterfaceElementList.Count);
            if (count == 0) { return; }

            bool prevSuppress = ci.suppressNetworkEvents;
            ci.suppressNetworkEvents = true;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (ci.uiElements[i] is not GUITickBox tickBox) { continue; }
                    var elem = ci.customInterfaceElementList[i];
                    if (elem == null) { continue; }

                    if (TryResolveDesiredTickState(item, state, isConsole, elem, i, out bool desired))
                    {
                        if (tickBox.Selected != desired)
                        {
                            tickBox.SetSelected(desired, callOnSelected: false);
                        }
                        elem.State = desired;
                    }
                }
            }
            finally
            {
                ci.suppressNetworkEvents = prevSuppress;
            }
        }

        private static bool TryResolveDesiredTickState(
            Item item,
            ShieldRuntimeState? state,
            bool isConsole,
            CustomInterface.CustomInterfaceElement elem,
            int elementIndex,
            out bool desired)
        {
            desired = false;
            string key = $"{elem.Label} {elem.Signal}".ToLowerInvariant();

            if (isConsole)
            {
                Submarine? sub = item.Submarine;
                if (sub == null || sub.Removed) { return false; }

                if (key.Contains("masterenable") || elementIndex == 0)
                {
                    desired = HasAnySubShieldMatching(sub, s => s.IsEnabled, preferNonBreachSeal: true);
                    return true;
                }
                if (key.Contains("overcharge"))
                {
                    desired = HasAnySubShieldMatching(sub, s => s.ShieldDef.SupportsOvercharge && s.OverchargeMode, preferNonBreachSeal: false);
                    return true;
                }
                if (key.Contains("phasestealth") || key.Contains("phase"))
                {
                    desired = HasAnySubShieldMatching(sub, s => s.ShieldDef.SupportsPhaseMode && s.PhaseMode, preferNonBreachSeal: false);
                    return true;
                }
                return false;
            }

            if (state == null) { return false; }

            if (key.Contains("silent"))
            {
                desired = state.SilentMode;
                return true;
            }
            if (key.Contains("overcharge"))
            {
                desired = state.OverchargeMode;
                return true;
            }
            if (key.Contains("fixed"))
            {
                desired = state.FixedMode;
                return true;
            }
            if (key.Contains("phasemode") || (key.Contains("phase") && !key.Contains("discharge")))
            {
                desired = state.PhaseMode;
                return true;
            }
            if (key.Contains("toggleactive") || key.Contains("toggle") || key.Contains("active") || elementIndex == 0)
            {
                desired = state.IsEnabled;
                return true;
            }

            return false;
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

        // ---- Formatting, Power Sampling & Localization Helpers ----

        private static string FormatStatusLine(ShieldRuntimeState state, ShieldStatusKind status, out Color color)
        {
            bool showTimers = AegisShieldsMod.IsAuthoritative;
            switch (status)
            {
                case ShieldStatusKind.Off:
                    color = ColorOffSlate;
                    return GetLoc("shield.ui.status.off", "OFF (STANDBY)");

                case ShieldStatusKind.Online:
                    color = state.ShieldDef.ShieldColor;
                    return GetLoc("shield.ui.status.online", "ONLINE");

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
                    return state.ActiveSealedBreachCount > 0
                        ? $"{lblSeal} ({state.ActiveSealedBreachCount})"
                        : lblSeal;

                default:
                    color = ColorOffSlate;
                    return GetLoc("shield.ui.status.off", "OFF (STANDBY)");
            }
        }

        private static Color GetIntegrityBarColor(ShieldRuntimeState state, ShieldStatusKind status)
        {
            if (status == ShieldStatusKind.Off) { return ColorOffSlate; }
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

        private static bool IsShieldConsole(Item item)
        {
            string? id = item.Prefab?.Identifier.Value;
            return !string.IsNullOrEmpty(id) &&
                   id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase);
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

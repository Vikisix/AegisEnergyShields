using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AegisEnergyShields.Patches;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Portrait-docked compact "1 + 1" personal shield vital strip anchored right-aligned above
    /// <see cref="HUDLayoutSettings.HealthBarArea"/>. Replaces the legacy top-left <c>CustomInterface</c>
    /// strips, shifts vanilla affliction icons cleanly above itself via a stateless
    /// <see cref="CharacterHealth.UpdateStatusHUD"/> postfix, suppresses only local
    /// <c>energyshield_active</c> while rendered, and supports <c>DockedCompact</c>,
    /// <c>AutoHideNominal</c>, and <c>Hidden</c> display modes.
    /// </summary>
    public sealed class PersonalShieldDockedHud
    {
        public static PersonalShieldDockedHud? Instance { get; private set; }

        internal const double AutoHideRevealDurationSec = 3.0;
        private static readonly Identifier IdAfflictionActive = new Identifier(ShieldDefinitions.AfflictionShieldActive);

        internal readonly struct DockedHudLayout
        {
            public readonly Rectangle ContainerRect;
            public readonly Rectangle TopRowRect;
            public readonly Rectangle BottomRowRect;
            public readonly Rectangle VanguardSubRowRect;
            public readonly int AfflictionShiftY;
            public readonly int GapAboveHealthBar;

            public DockedHudLayout(
                Rectangle containerRect,
                Rectangle topRowRect,
                Rectangle bottomRowRect,
                Rectangle vanguardSubRowRect,
                int afflictionShiftY,
                int gapAboveHealthBar)
            {
                ContainerRect = containerRect;
                TopRowRect = topRowRect;
                BottomRowRect = bottomRowRect;
                VanguardSubRowRect = vanguardSubRowRect;
                AfflictionShiftY = afflictionShiftY;
                GapAboveHealthBar = gapAboveHealthBar;
            }

            public bool IsEmpty => ContainerRect.Width <= 0 || ContainerRect.Height <= 0;
        }

        private readonly struct ResolvedLoadout
        {
            public readonly ShieldRuntimeState? DirectionalState;
            public readonly ShieldRuntimeState? SuppressedDirectional;
            public readonly ShieldRuntimeState? Omni360State;
            public readonly ShieldRuntimeState? SuppressedOmni360;
            public readonly bool HasVanguardSubRow;

            public ResolvedLoadout(
                ShieldRuntimeState? directionalState,
                ShieldRuntimeState? suppressedDirectional,
                ShieldRuntimeState? omni360State,
                ShieldRuntimeState? suppressedOmni360)
            {
                DirectionalState = directionalState;
                SuppressedDirectional = suppressedDirectional;
                Omni360State = omni360State;
                SuppressedOmni360 = suppressedOmni360;
                HasVanguardSubRow = omni360State?.ShieldDef != null && omni360State.ShieldDef.PhaseDischargeRadiusPx > 0f;
            }

            public bool HasAny => DirectionalState != null || Omni360State != null;
        }

        private sealed class RowWidgets
        {
            public GUIFrame RowFrame = null!;
            public GUIButton IconButton = null!;
            public GUICustomComponent IconDrawComp = null!;
            public GUIProgressBar IntegrityBar = null!;
            public GUITextBlock IntegrityValueText = null!;
            public GUIFrame InterferencePip = null!;
            public GUIFrame BadgeFrame = null!;
            public GUITextBlock BadgeText = null!;

            public Item? CurrentItem;
            public Color RingColor = Color.White;
            public Color IconTint = Color.White;
            public bool RingFlash;
            public double ToggleLockUntil;
            public bool OptimisticEnabled;

            public Rectangle CachedRowRect;
            public bool CachedShowPip;
            public bool CachedShowBadge;
            public int CachedBadgeW = int.MinValue;
            public int CachedLocVersion = -1;
            public string CacheBarText = string.Empty;
            public string CacheBadgeText = string.Empty;
            public string CacheTooltip = string.Empty;
            public string CachePipTooltip = string.Empty;
            public long CacheBadgeKey = long.MinValue;
            public long CacheTipKey = long.MinValue;
            public long CachePipKey = long.MinValue;
        }

        private sealed class PhaseSubRowWidgets
        {
            public GUIFrame RowFrame = null!;
            public GUIProgressBar PhaseBar = null!;
            public GUITextBlock PhaseValueText = null!;
            public GUIButton DischargeButton = null!;

            public Item? CurrentItem;
            public Rectangle CachedRowRect;
            public bool CachedShowDischarge;
            public int CachedLocVersion = -1;
            public string CachePhaseText = string.Empty;
            public string CacheTooltip = string.Empty;
            public string CacheDischargeLabel = string.Empty;
            public long CacheTipKey = long.MinValue;
            public int CachePhasePct = int.MinValue;
        }

        private static readonly List<ShieldRuntimeState> OmniScratch = new List<ShieldRuntimeState>(4);
        private static readonly List<ShieldRuntimeState> DirScratch = new List<ShieldRuntimeState>(4);
        private static readonly StringBuilder TipBuilder = new StringBuilder(160);

        private GUIFrame? _rootFrame;
        private RowWidgets? _dirRow;
        private RowWidgets? _omniRow;
        private PhaseSubRowWidgets? _phaseRow;
        private Rectangle _cachedRootRect;

        private bool _initialized;
        private bool _isDockedStripVisible;
        private int _currentRenderedStripHeight;
        private int _currentAfflictionShiftY;
        private double _lastRevealTime = -999.0;
        private long _lastEquipSignature = long.MinValue;
        private float _lastObservedMinCharge = 1f;
        private double _lastEvalTime = -999.0;
        private ushort _lastEvaluatedCharacterId;
        private double _lastObservedInteractionTime = -999.0;
        private PersonalShieldHudMode _lastEvaluatedHudMode = PersonalShieldHudMode.DockedCompact;
        private ResolvedLoadout _lastLoadout;
        private DockedHudLayout _lastLayout;

        public bool IsDockedStripCurrentlyVisible => _isDockedStripVisible;
        public int CurrentRenderedStripHeight => _currentRenderedStripHeight;
        public int CurrentAfflictionShiftY => _currentAfflictionShiftY;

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
            InvalidateCaches();
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;
            DisposeWidgets();
            ResetTrackingState();
            ClearScratchLists();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        internal static void ClearScratchLists()
        {
            OmniScratch.Clear();
            DirScratch.Clear();
            TipBuilder.Clear();
        }

        internal static void RegisterPatches(Harmony harmony)
        {
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CharacterHUD), nameof(CharacterHUD.AddToGUIUpdateList), new[] { typeof(Character) }),
                typeof(PersonalShieldDockedHud),
                "PersonalShieldDockedHud: Failed to locate CharacterHUD.AddToGUIUpdateList(Character).",
                postfix: nameof(CharacterHudAddToGuiUpdateListPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CharacterHealth), nameof(CharacterHealth.UpdateStatusHUD), new[] { typeof(float) }),
                typeof(PersonalShieldDockedHud),
                "PersonalShieldDockedHud: Failed to locate CharacterHealth.UpdateStatusHUD(float).",
                postfix: nameof(CharacterHealthUpdateStatusHudPostfix));
        }

        private void HandleRoundEnded()
        {
            DisposeWidgets();
            ResetTrackingState();
            ClearScratchLists();
        }

        private void ResetTrackingState()
        {
            _isDockedStripVisible = false;
            _currentRenderedStripHeight = 0;
            _currentAfflictionShiftY = 0;
            _lastRevealTime = -999.0;
            _lastEquipSignature = long.MinValue;
            _lastObservedMinCharge = 1f;
            _lastEvalTime = -999.0;
            _lastEvaluatedCharacterId = 0;
            _lastObservedInteractionTime = -999.0;
            _lastEvaluatedHudMode = PersonalShieldHudMode.DockedCompact;
            _lastLoadout = default;
            _lastLayout = default;
            _cachedRootRect = Rectangle.Empty;
        }

        private void InvalidateCaches()
        {
            InvalidateRowCache(_dirRow);
            InvalidateRowCache(_omniRow);
            if (_phaseRow != null)
            {
                _phaseRow.CachedLocVersion = -1;
                _phaseRow.CacheTipKey = long.MinValue;
                _phaseRow.CachePhasePct = int.MinValue;
                _phaseRow.CacheDischargeLabel = string.Empty;
            }
        }

        private static void InvalidateRowCache(RowWidgets? row)
        {
            if (row == null) { return; }
            row.CachedLocVersion = -1;
            row.CacheBadgeKey = long.MinValue;
            row.CacheTipKey = long.MinValue;
            row.CachePipKey = long.MinValue;
        }

        private void DisposeWidgets()
        {
            ClearRowRefs(_dirRow);
            ClearRowRefs(_omniRow);
            if (_phaseRow != null)
            {
                _phaseRow.CurrentItem = null;
                if (_phaseRow.DischargeButton != null)
                {
                    try { _phaseRow.DischargeButton.OnClicked = null; } catch { }
                }
            }

            if (_rootFrame != null)
            {
                ShieldInterfaceHud.ClearComponentTreeCallbacks(_rootFrame);
                try
                {
                    _rootFrame.ClearChildren();
                    if (_rootFrame.RectTransform != null)
                    {
                        _rootFrame.RectTransform.Parent = null;
                    }
                }
                catch { }
            }

            _rootFrame = null;
            _dirRow = null;
            _omniRow = null;
            _phaseRow = null;
            _cachedRootRect = Rectangle.Empty;
        }

        private static void ClearRowRefs(RowWidgets? row)
        {
            if (row == null) { return; }
            row.CurrentItem = null;
            try
            {
                if (row.IconButton != null) { row.IconButton.OnClicked = null; }
                if (row.IconDrawComp != null)
                {
                    row.IconDrawComp.OnDraw = null;
                    row.IconDrawComp.OnUpdate = null;
                }
            }
            catch { }
        }

        // ---- Harmony Postfixes ----

        private static void CharacterHudAddToGuiUpdateListPostfix(Character character)
        {
            var inst = Instance;
            if (inst == null || character == null || character.Removed) { return; }
            if (!ReferenceEquals(character, Character.Controlled)) { return; }

            try
            {
                inst.UpdateAndRegisterDockedHud(character);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientError(
                    "PersonalShieldDockedHud.AddToGUIUpdateList",
                    "PersonalShieldDockedHud AddToGUIUpdateList error",
                    ex);
            }
        }

        private static void CharacterHealthUpdateStatusHudPostfix(CharacterHealth __instance)
        {
            var inst = Instance;
            if (inst == null || __instance == null) { return; }
            Character? ch = __instance.Character;
            if (ch == null || ch.Removed || !ReferenceEquals(ch, Character.Controlled)) { return; }

            try
            {
                // Keep frame visibility & height strictly synchronized even when UpdateStatusHUD runs before AddToGUIUpdateList
                inst.EvaluateFrameState(ch, Timing.TotalTime);

                bool stripVisible = inst._isDockedStripVisible && inst._currentAfflictionShiftY > 0;
                ApplyAfflictionContainerAdjustments(__instance, stripVisible, inst._currentAfflictionShiftY);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(
                    "PersonalShieldDockedHud.UpdateStatusHUD",
                    "PersonalShieldDockedHud UpdateStatusHUD adjustment error",
                    ex);
            }
        }

        private static void ApplyAfflictionContainerAdjustments(
            CharacterHealth health,
            bool stripVisible,
            int afflictionShiftY)
        {
            GUIComponent? container = health.afflictionIconContainer;
            GUIComponent? hiddenContainer = health.hiddenAfflictionIconContainer;

            // 1. Suppress ONLY energyshield_active from the local player's floating affliction bar while the docked strip is rendered;
            //    restore it immediately whenever Hidden mode or AutoHideNominal hides the strip.
            bool layoutDirty = false;
            layoutDirty |= SyncActiveShieldAfflictionVisibility(container, hideActiveAffliction: stripVisible);
            layoutDirty |= SyncActiveShieldAfflictionVisibility(hiddenContainer, hideActiveAffliction: stripVisible);

            if (layoutDirty)
            {
                if (container is GUILayoutGroup visibleGroup)
                {
                    visibleGroup.NeedsToRecalculate = true;
                    visibleGroup.Recalculate();
                }
                if (hiddenContainer is GUILayoutGroup hiddenGroup)
                {
                    hiddenGroup.NeedsToRecalculate = true;
                    hiddenGroup.Recalculate();
                }
            }

            // 2. Stateless upward shift above the docked shield strip (vanilla overwrites ScreenSpaceOffset every frame in UpdateStatusHUD)
            if (!stripVisible || afflictionShiftY <= 0) { return; }

            if (container?.RectTransform != null && container.Visible)
            {
                container.RectTransform.ScreenSpaceOffset = ComputeAfflictionOffset(
                    container.RectTransform.ScreenSpaceOffset,
                    isDockedStripVisible: true,
                    afflictionShiftY);
            }
            if (hiddenContainer?.RectTransform != null)
            {
                hiddenContainer.RectTransform.ScreenSpaceOffset = ComputeAfflictionOffset(
                    hiddenContainer.RectTransform.ScreenSpaceOffset,
                    isDockedStripVisible: true,
                    afflictionShiftY);
            }
        }

        private static bool SyncActiveShieldAfflictionVisibility(GUIComponent? container, bool hideActiveAffliction)
        {
            if (container?.Children == null) { return false; }

            bool changed = false;
            foreach (GUIComponent child in container.Children)
            {
                if (child == null) { continue; }
                if (!IsActiveShieldAfflictionUserData(child.UserData)) { continue; }

                bool targetVisible = !hideActiveAffliction;
                bool targetIgnoreLayout = hideActiveAffliction;
                if (child.Visible != targetVisible || child.IgnoreLayoutGroups != targetIgnoreLayout)
                {
                    child.Visible = targetVisible;
                    child.IgnoreLayoutGroups = targetIgnoreLayout;
                    changed = true;
                }
            }
            return changed;
        }

        private static bool IsActiveShieldAfflictionUserData(object? userData)
        {
            if (userData is Affliction aff)
            {
                return aff.Identifier == IdAfflictionActive ||
                       (aff.Prefab != null && aff.Prefab.Identifier == IdAfflictionActive);
            }
            if (userData is AfflictionPrefab prefab)
            {
                return prefab.Identifier == IdAfflictionActive;
            }
            return false;
        }

        // ---- Pure Static Testable Layout, Offset & AutoHideNominal Helpers ----

        /// <summary>
        /// Computes the exact pixel rects for the portrait-docked compact personal shield strip
        /// right-aligned above <paramref name="healthBarArea"/> with width strictly capped to
        /// <c>&lt;= healthBarArea.Width</c> so it never extends over sub-inventory popups.
        /// </summary>
        internal static DockedHudLayout ComputeDockedHudLayout(
            Rectangle healthBarArea,
            int screenW,
            int screenH,
            float guiScale,
            bool hasDirectionalRow,
            bool has360Row,
            bool hasVanguardSubRow)
        {
            if (!hasDirectionalRow && !has360Row)
            {
                return default;
            }

            screenW = Math.Max(640, screenW);
            screenH = Math.Max(480, screenH);
            float s = float.IsFinite(guiScale) ? Math.Clamp(guiScale, 0.5f, 2.5f) : 1.0f;

            bool showSubRow = has360Row && hasVanguardSubRow;

            int padX = Math.Max(4, (int)MathF.Round(5f * s));
            int padY = Math.Max(3, (int)MathF.Round(4f * s));
            int rowH = Math.Max(18, (int)MathF.Round(22f * s));
            int subRowH = Math.Max(13, (int)MathF.Round(15f * s));
            int rowGap = Math.Max(2, (int)MathF.Round(3f * s));
            int gapAboveHealthBar = Math.Max(3, (int)MathF.Round(4f * s));

            int maxAvailW = Math.Max(120, screenW - 16);
            int width;
            int anchorRight;
            int anchorTop;
            if (healthBarArea.Width > 40 && healthBarArea.Height > 8)
            {
                width = Math.Min(healthBarArea.Width, maxAvailW);
                anchorRight = healthBarArea.Right;
                anchorTop = healthBarArea.Top;
            }
            else
            {
                int fallbackPad = Math.Max(8, (int)MathF.Round(11f * s));
                width = Math.Clamp((int)MathF.Round(180f * s), 140, maxAvailW);
                anchorRight = screenW - fallbackPad * 2;
                anchorTop = screenH - fallbackPad * 2 - (int)MathF.Round(148f * s);
            }

            int innerHeight = 0;
            int sectionCount = 0;
            if (hasDirectionalRow)
            {
                innerHeight += rowH;
                sectionCount++;
            }
            if (has360Row)
            {
                if (sectionCount > 0) { innerHeight += rowGap; }
                innerHeight += rowH;
                sectionCount++;
            }
            if (showSubRow)
            {
                if (sectionCount > 0) { innerHeight += Math.Max(2, rowGap - 1); }
                innerHeight += subRowH;
            }

            int totalH = padY * 2 + innerHeight;
            int x = Math.Clamp(anchorRight - width, 8, Math.Max(8, screenW - width - 8));
            int y = Math.Clamp(anchorTop - gapAboveHealthBar - totalH, 8, Math.Max(8, screenH - totalH - 8));
            var containerRect = new Rectangle(x, y, width, totalH);

            int innerW = Math.Max(40, width - padX * 2);
            int cursorY = padY;
            Rectangle topRowRect = Rectangle.Empty;
            Rectangle bottomRowRect = Rectangle.Empty;
            Rectangle vanguardSubRowRect = Rectangle.Empty;

            if (hasDirectionalRow)
            {
                topRowRect = new Rectangle(padX, cursorY, innerW, rowH);
                cursorY += rowH + rowGap;
            }
            if (has360Row)
            {
                bottomRowRect = new Rectangle(padX, cursorY, innerW, rowH);
                cursorY += rowH + Math.Max(2, rowGap - 1);
            }
            if (showSubRow)
            {
                vanguardSubRowRect = new Rectangle(padX, cursorY, innerW, subRowH);
            }

            // Shifting affliction containers up by totalH + gapAboveHealthBar preserves Barotrauma's exact
            // vanilla HealthBarAfflictionArea padding above ContainerRect.Top with zero overlap.
            int afflictionShiftY = totalH + gapAboveHealthBar;

            return new DockedHudLayout(
                containerRect,
                topRowRect,
                bottomRowRect,
                vanguardSubRowRect,
                afflictionShiftY,
                gapAboveHealthBar);
        }

        /// <summary>
        /// Stateless upward offset applied to <c>CharacterHealth.afflictionIconContainer</c> and
        /// <c>hiddenAfflictionIconContainer</c> in <c>UpdateStatusHUD</c>.
        /// </summary>
        internal static Point ComputeAfflictionOffset(Point baseOffset, bool isDockedStripVisible, int afflictionShiftY)
        {
            if (!isDockedStripVisible || afflictionShiftY <= 0)
            {
                return baseOffset;
            }
            return new Point(baseOffset.X, baseOffset.Y - afflictionShiftY);
        }

        /// <summary>
        /// Pure visibility predicate for <see cref="PersonalShieldHudMode.AutoHideNominal"/>.
        /// Keeps the docked strip visible during combat, interaction, low charge/battery, faults,
        /// interference, Vanguard discharge readiness, crush-depth confirmation, or underwater pressure seals,
        /// and hides it cleanly when 100% nominal and idle.
        /// </summary>
        internal static bool ShouldShowInAutoHideNominal(
            double now,
            double lastRevealEventTime,
            double revealDurationSec,
            float minNormalizedCharge,
            float minBatteryPct,
            bool anyNoBattery,
            bool anyOff,
            bool anyLockedOutOrEmp,
            bool anyInterference,
            bool anyVanguardReady,
            bool anyCrushConfirmPending,
            bool anyUnderwaterActivePressureSeal)
        {
            if (anyOff ||
                anyNoBattery ||
                anyLockedOutOrEmp ||
                anyInterference ||
                anyVanguardReady ||
                anyCrushConfirmPending ||
                anyUnderwaterActivePressureSeal)
            {
                return true;
            }

            if (float.IsFinite(minNormalizedCharge) && minNormalizedCharge < 0.99f)
            {
                return true;
            }

            if (float.IsFinite(minBatteryPct) && minBatteryPct >= 0f && minBatteryPct < 25f)
            {
                return true;
            }

            if (double.IsFinite(now) && double.IsFinite(lastRevealEventTime) &&
                revealDurationSec > 0.0 &&
                now >= lastRevealEventTime &&
                (now - lastRevealEventTime) < revealDurationSec)
            {
                return true;
            }

            return false;
        }

        // ---- Equipped Loadout Resolution & Frame State Evaluation ----

        private static bool IsHudBlockedGlobally(Character character)
        {
            if (character == null || character.Removed || character.IsDead || !character.IsHuman || character.Inventory == null)
            {
                return true;
            }
            if (GUI.DisableHUD || CharacterHUD.HideHUD) { return true; }
            if (Screen.Selected == GameMain.SubEditorScreen) { return true; }
            if (CharacterHealth.OpenHealthWindow != null) { return true; }
            if (character.SelectedCharacter != null) { return true; }
            if (character.ShouldLockHud()) { return true; }
            return false;
        }

        private static ResolvedLoadout ResolveEquippedPersonalLoadout(Character character)
        {
            OmniScratch.Clear();
            DirScratch.Clear();

            var inv = character.Inventory;
            if (inv == null) { return default; }

            CollectSlotShield(character, inv, InvSlotType.OuterClothes, ShieldCategory.Personal360, OmniScratch);
            CollectSlotShield(character, inv, InvSlotType.Bag, ShieldCategory.Personal360, OmniScratch);

            CollectSlotShield(character, inv, InvSlotType.LeftHand, ShieldCategory.PersonalDirectional, DirScratch);
            CollectSlotShield(character, inv, InvSlotType.RightHand, ShieldCategory.PersonalDirectional, DirScratch);
            CollectSlotShield(character, inv, InvSlotType.LeftHandProsthetic, ShieldCategory.PersonalDirectional, DirScratch);
            CollectSlotShield(character, inv, InvSlotType.RightHandProsthetic, ShieldCategory.PersonalDirectional, DirScratch);

            ShieldRuntimeState? primary360 = SelectPrimary360(OmniScratch, out ShieldRuntimeState? suppressed360);
            ShieldRuntimeState? primaryDir = SelectPrimaryDirectional(DirScratch, out ShieldRuntimeState? suppressedDir);

            OmniScratch.Clear();
            DirScratch.Clear();

            return new ResolvedLoadout(primaryDir, suppressedDir, primary360, suppressed360);
        }

        private static void CollectSlotShield(
            Character character,
            CharacterInventory inv,
            InvSlotType slot,
            ShieldCategory expectedCategory,
            List<ShieldRuntimeState> results)
        {
            Item? item = inv.GetItemInLimbSlot(slot);
            if (item == null || item.Removed) { return; }
            if (!ShieldDefinitions.TryGet(item, out var def) || def == null || def.Category != expectedCategory)
            {
                return;
            }
            if (!PersonalShieldManager.IsItemInValidActiveEquipSlot(character, item, def))
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return; }

            for (int i = 0; i < results.Count; i++)
            {
                if (ReferenceEquals(results[i], state)) { return; }
            }
            results.Add(state);
        }

        private static ShieldRuntimeState? SelectPrimary360(
            List<ShieldRuntimeState> candidates,
            out ShieldRuntimeState? suppressed)
        {
            suppressed = null;
            if (candidates.Count == 0) { return null; }
            if (candidates.Count == 1) { return candidates[0]; }

            ShieldRuntimeState? best = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                if (best == null)
                {
                    best = cand;
                    continue;
                }

                bool candActive = cand.IsEnabled && !cand.IsInterferenceDisabled;
                bool bestActive = best.IsEnabled && !best.IsInterferenceDisabled;
                if (candActive != bestActive)
                {
                    if (candActive) { best = cand; }
                    continue;
                }

                if (cand.ShieldDef.InterferencePriority > best.ShieldDef.InterferencePriority)
                {
                    best = cand;
                }
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                var other = candidates[i];
                if (ReferenceEquals(other, best)) { continue; }
                if (other.IsInterferenceDisabled)
                {
                    suppressed = other;
                    break;
                }
            }

            return best;
        }

        private static ShieldRuntimeState? SelectPrimaryDirectional(
            List<ShieldRuntimeState> candidates,
            out ShieldRuntimeState? suppressed)
        {
            suppressed = null;
            if (candidates.Count == 0) { return null; }
            if (candidates.Count == 1) { return candidates[0]; }

            ShieldRuntimeState? best = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                var cand = candidates[i];
                if (best == null)
                {
                    best = cand;
                    continue;
                }

                bool candActive = cand.IsEnabled && !cand.IsInterferenceDisabled;
                bool bestActive = best.IsEnabled && !best.IsInterferenceDisabled;
                if (candActive != bestActive)
                {
                    if (candActive) { best = cand; }
                    continue;
                }

                if (PersonalShieldManager.IsStrongerDirectionalCandidate(cand, best))
                {
                    best = cand;
                }
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                var other = candidates[i];
                if (ReferenceEquals(other, best)) { continue; }
                if (other.IsInterferenceDisabled)
                {
                    suppressed = other;
                    break;
                }
            }

            return best;
        }

        private void EvaluateFrameState(Character character, double now)
        {
            ushort charId = character.ID;
            double interactionTime = PersonalShieldInputController.LastUserShieldInteractionTime;
            PersonalShieldHudMode hudMode = ShieldDefinitions.GetPersonalShieldHudMode();

            if (Math.Abs(now - _lastEvalTime) < 1e-6 &&
                _lastEvalTime > -900.0 &&
                charId == _lastEvaluatedCharacterId &&
                hudMode == _lastEvaluatedHudMode &&
                Math.Abs(interactionTime - _lastObservedInteractionTime) < 1e-6)
            {
                return;
            }

            if (charId != _lastEvaluatedCharacterId)
            {
                _lastEquipSignature = long.MinValue;
                _lastObservedMinCharge = 1f;
            }
            _lastEvalTime = now;
            _lastEvaluatedCharacterId = charId;
            _lastObservedInteractionTime = interactionTime;
            _lastEvaluatedHudMode = hudMode;

            if (hudMode == PersonalShieldHudMode.Hidden || IsHudBlockedGlobally(character))
            {
                _isDockedStripVisible = false;
                _currentRenderedStripHeight = 0;
                _currentAfflictionShiftY = 0;
                _lastLoadout = default;
                _lastLayout = default;
                return;
            }

            ResolvedLoadout loadout = ResolveEquippedPersonalLoadout(character);
            _lastLoadout = loadout;
            if (!loadout.HasAny)
            {
                _lastEquipSignature = 0L;
                _lastObservedMinCharge = 1f;
                _isDockedStripVisible = false;
                _currentRenderedStripHeight = 0;
                _currentAfflictionShiftY = 0;
                _lastLayout = default;
                return;
            }

            long equipSig = ((long)(loadout.Omni360State?.Item?.ID ?? 0) << 48)
                | ((long)(loadout.SuppressedOmni360?.Item?.ID ?? 0) << 32)
                | ((long)(loadout.DirectionalState?.Item?.ID ?? 0) << 16)
                | (long)(loadout.SuppressedDirectional?.Item?.ID ?? 0);
            if (_lastEquipSignature != long.MinValue && equipSig != _lastEquipSignature)
            {
                _lastRevealTime = now;
            }
            _lastEquipSignature = equipSig;

            // Track live charge drop & hit timestamps for AutoHideNominal
            float minCharge = 1f;
            float minBatPct = 100f;
            bool anyBatFound = false;
            bool anyNoBattery = false;
            bool anyOff = false;
            bool anyLockedOutOrEmp = false;
            bool anyInterference = loadout.SuppressedOmni360 != null || loadout.SuppressedDirectional != null;
            bool anyVanguardReady = false;
            bool anyCrushConfirmPending = false;
            bool anyUnderwaterActivePressureSeal = false;
            double latestHitTime = -999.0;

            InspectStateForVisibility(loadout.DirectionalState, character, now,
                ref minCharge, ref minBatPct, ref anyBatFound, ref anyNoBattery,
                ref anyOff, ref anyLockedOutOrEmp, ref anyInterference,
                ref anyVanguardReady, ref anyCrushConfirmPending, ref anyUnderwaterActivePressureSeal, ref latestHitTime);
            InspectStateForVisibility(loadout.Omni360State, character, now,
                ref minCharge, ref minBatPct, ref anyBatFound, ref anyNoBattery,
                ref anyOff, ref anyLockedOutOrEmp, ref anyInterference,
                ref anyVanguardReady, ref anyCrushConfirmPending, ref anyUnderwaterActivePressureSeal, ref latestHitTime);

            if (minCharge < _lastObservedMinCharge - 0.005f)
            {
                _lastRevealTime = now;
            }
            _lastObservedMinCharge = minCharge;

            if (hudMode == PersonalShieldHudMode.AutoHideNominal)
            {
                double effectiveReveal = Math.Max(
                    Math.Max(_lastRevealTime, latestHitTime),
                    PersonalShieldInputController.LastUserShieldInteractionTime);
                float effectiveMinBat = anyBatFound ? minBatPct : -1f;

                bool showAuto = ShouldShowInAutoHideNominal(
                    now,
                    effectiveReveal,
                    AutoHideRevealDurationSec,
                    minCharge,
                    effectiveMinBat,
                    anyNoBattery,
                    anyOff,
                    anyLockedOutOrEmp,
                    anyInterference,
                    anyVanguardReady,
                    anyCrushConfirmPending,
                    anyUnderwaterActivePressureSeal);

                if (!showAuto)
                {
                    _isDockedStripVisible = false;
                    _currentRenderedStripHeight = 0;
                    _currentAfflictionShiftY = 0;
                    _lastLayout = default;
                    return;
                }
            }

            DockedHudLayout layout = ComputeDockedHudLayout(
                HUDLayoutSettings.HealthBarArea,
                GameMain.GraphicsWidth,
                GameMain.GraphicsHeight,
                GUI.Scale,
                hasDirectionalRow: loadout.DirectionalState != null,
                has360Row: loadout.Omni360State != null,
                hasVanguardSubRow: loadout.HasVanguardSubRow);

            _lastLayout = layout;
            _isDockedStripVisible = !layout.IsEmpty;
            _currentRenderedStripHeight = layout.IsEmpty ? 0 : layout.ContainerRect.Height;
            _currentAfflictionShiftY = layout.IsEmpty ? 0 : layout.AfflictionShiftY;
        }

        private static void InspectStateForVisibility(
            ShieldRuntimeState? state,
            Character character,
            double now,
            ref float minCharge,
            ref float minBatPct,
            ref bool anyBatFound,
            ref bool anyNoBattery,
            ref bool anyOff,
            ref bool anyLockedOutOrEmp,
            ref bool anyInterference,
            ref bool anyVanguardReady,
            ref bool anyCrushConfirmPending,
            ref bool anyUnderwaterActivePressureSeal,
            ref double latestHitTime)
        {
            if (state?.Item == null || state.Item.Removed) { return; }

            var status = state.GetStatusKind();
            if (state.NormalizedCharge < minCharge) { minCharge = state.NormalizedCharge; }
            if (state.LastHitTime > latestHitTime) { latestHitTime = state.LastHitTime; }

            float batPct = ShieldInterfaceHud.GetContainedBatteryPct(state.Item);
            if (batPct >= 0f)
            {
                anyBatFound = true;
                if (batPct < minBatPct) { minBatPct = batPct; }
            }
            if (status == ShieldStatusKind.NoBattery || batPct < 0f) { anyNoBattery = true; }
            if (!state.IsEnabled || status == ShieldStatusKind.Off) { anyOff = true; }
            if (status == ShieldStatusKind.Collapsed || status == ShieldStatusKind.EmpDisrupted) { anyLockedOutOrEmp = true; }
            if (status == ShieldStatusKind.Interference) { anyInterference = true; }
            if (state.ShieldDef.PhaseDischargeRadiusPx > 0f && state.PhaseCharge >= 35f &&
                state.IsEnabled && state.HasPower && !state.IsEmpDisrupted && !state.IsInterferenceDisabled)
            {
                anyVanguardReady = true;
            }
            if (PersonalShieldInputController.IsCrushDepthConfirmPending(state.Item.ID, now))
            {
                anyCrushConfirmPending = true;
            }
            if (character.InWater && state.IsOperational && state.ShieldDef.EmergencyPressureProtectionMeters > 0f)
            {
                anyUnderwaterActivePressureSeal = true;
            }
        }

        // ---- Widget Construction & Frame Refresh ----

        private void EnsureWidgetsBuilt()
        {
            if (_rootFrame != null) { return; }

            var rootRt = new RectTransform(new Point(180, 30))
            {
                Anchor = Anchor.TopLeft,
                Pivot = Pivot.TopLeft
            };
            _rootFrame = new GUIFrame(rootRt, style: "InnerFrameDark", color: new Color(216, 224, 232, 245))
            {
                CanBeFocused = true
            };

            _dirRow = BuildRowWidgets(_rootFrame);
            _omniRow = BuildRowWidgets(_rootFrame);
            _phaseRow = BuildPhaseSubRowWidgets(_rootFrame);
        }

        private RowWidgets BuildRowWidgets(GUIFrame parent)
        {
            var row = new RowWidgets();

            row.RowFrame = new GUIFrame(
                new RectTransform(new Point(160, 22), parent.RectTransform, Anchor.TopLeft),
                style: null)
            {
                CanBeFocused = false,
                Visible = false
            };

            row.IconButton = new GUIButton(
                new RectTransform(new Point(22, 22), row.RowFrame.RectTransform, Anchor.TopLeft),
                string.Empty,
                style: "GUIButtonSmallFreeScale")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true
            };
            row.IconButton.OnClicked = (_, _) => HandleRowToggleClicked(row);

            row.IconDrawComp = new GUICustomComponent(
                new RectTransform(Vector2.One, row.IconButton.RectTransform, Anchor.Center),
                onDraw: (sb, comp) => DrawRowIconAndPowerRing(row, sb, comp))
            {
                CanBeFocused = false
            };

            row.IntegrityBar = new GUIProgressBar(
                new RectTransform(new Point(100, 18), row.RowFrame.RectTransform, Anchor.TopLeft),
                barSize: 1.0f,
                color: ShieldInterfaceHud.UiBlue,
                style: "GUIProgressBar",
                showFrame: true)
            {
                CanBeFocused = true
            };

            row.IntegrityValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), row.IntegrityBar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ShieldInterfaceHud.UiTextBright,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                Shadow = true,
                CanBeFocused = false
            };

            row.InterferencePip = new GUIFrame(
                new RectTransform(new Point(10, 10), row.RowFrame.RectTransform, Anchor.TopLeft),
                style: null,
                color: ShieldInterfaceHud.UiOrange)
            {
                CanBeFocused = true,
                Visible = false
            };
            _ = new GUITextBlock(
                new RectTransform(Vector2.One, row.InterferencePip.RectTransform, Anchor.Center),
                "!",
                textColor: Color.Black,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            row.BadgeFrame = new GUIFrame(
                new RectTransform(new Point(46, 18), row.RowFrame.RectTransform, Anchor.TopLeft),
                style: "InnerFrameDark")
            {
                CanBeFocused = true,
                Visible = false
            };

            row.BadgeText = new GUITextBlock(
                new RectTransform(new Vector2(0.92f, 0.88f), row.BadgeFrame.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ShieldInterfaceHud.UiTextNormal,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            return row;
        }

        private PhaseSubRowWidgets BuildPhaseSubRowWidgets(GUIFrame parent)
        {
            var sub = new PhaseSubRowWidgets();

            sub.RowFrame = new GUIFrame(
                new RectTransform(new Point(160, 15), parent.RectTransform, Anchor.TopLeft),
                style: null)
            {
                CanBeFocused = false,
                Visible = false
            };

            sub.PhaseBar = new GUIProgressBar(
                new RectTransform(new Point(100, 13), sub.RowFrame.RectTransform, Anchor.TopLeft),
                barSize: 0f,
                color: ShieldInterfaceHud.UiViolet,
                style: "GUIProgressBar",
                showFrame: true)
            {
                CanBeFocused = true
            };

            sub.PhaseValueText = new GUITextBlock(
                new RectTransform(new Vector2(0.94f, 0.90f), sub.PhaseBar.RectTransform, Anchor.Center),
                string.Empty,
                textColor: ShieldInterfaceHud.UiTextBright,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.Center)
            {
                Padding = new Vector4(2f, 0f, 2f, 0f),
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                Shadow = true,
                CanBeFocused = false
            };

            sub.DischargeButton = new GUIButton(
                new RectTransform(new Point(64, 15), sub.RowFrame.RectTransform, Anchor.TopLeft),
                ShieldInterfaceHud.GetLoc("shield.ui.discharge", "Discharge"),
                textAlignment: Alignment.Center,
                style: "DeviceButton")
            {
                ClickSound = GUISoundType.UISwitch,
                CanBeFocused = true,
                Visible = false
            };
            if (sub.DischargeButton.TextBlock != null)
            {
                sub.DischargeButton.TextBlock.Font = GUIStyle.SmallFont ?? GUIStyle.Font;
                sub.DischargeButton.TextBlock.Padding = new Vector4(3f, 0f, 3f, 0f);
                sub.DischargeButton.TextBlock.AutoScaleHorizontal = true;
                sub.DischargeButton.TextBlock.AutoScaleVertical = true;
            }
            sub.DischargeButton.OnClicked = (_, _) => HandleVanguardDischargeClicked(sub);

            return sub;
        }

        private void UpdateAndRegisterDockedHud(Character character)
        {
            double now = Timing.TotalTime;
            EvaluateFrameState(character, now);

            if (!_isDockedStripVisible || _lastLayout.IsEmpty || !_lastLoadout.HasAny)
            {
                if (_rootFrame != null)
                {
                    _rootFrame.Visible = false;
                }
                return;
            }

            ShieldInterfaceHud.EnsureLocCacheLanguageCurrent();
            EnsureWidgetsBuilt();
            if (_rootFrame == null || _dirRow == null || _omniRow == null || _phaseRow == null) { return; }

            _rootFrame.Visible = true;
            ApplyRectIfChanged(_rootFrame.RectTransform, _lastLayout.ContainerRect, ref _cachedRootRect);

            bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;

            if (_lastLoadout.DirectionalState != null && _lastLayout.TopRowRect.Width > 0)
            {
                _dirRow.RowFrame.Visible = true;
                RefreshRow(
                    _dirRow,
                    _lastLayout.TopRowRect,
                    _lastLoadout.DirectionalState,
                    _lastLoadout.SuppressedDirectional,
                    character,
                    now,
                    showNumeric,
                    isDirectionalRow: true);
            }
            else
            {
                _dirRow.RowFrame.Visible = false;
                _dirRow.CurrentItem = null;
            }

            if (_lastLoadout.Omni360State != null && _lastLayout.BottomRowRect.Width > 0)
            {
                _omniRow.RowFrame.Visible = true;
                RefreshRow(
                    _omniRow,
                    _lastLayout.BottomRowRect,
                    _lastLoadout.Omni360State,
                    _lastLoadout.SuppressedOmni360,
                    character,
                    now,
                    showNumeric,
                    isDirectionalRow: false);
            }
            else
            {
                _omniRow.RowFrame.Visible = false;
                _omniRow.CurrentItem = null;
            }

            if (_lastLoadout.HasVanguardSubRow && _lastLoadout.Omni360State != null && _lastLayout.VanguardSubRowRect.Width > 0)
            {
                _phaseRow.RowFrame.Visible = true;
                RefreshPhaseSubRow(
                    _phaseRow,
                    _lastLayout.VanguardSubRowRect,
                    _lastLoadout.Omni360State,
                    now,
                    showNumeric);
            }
            else
            {
                _phaseRow.RowFrame.Visible = false;
                _phaseRow.CurrentItem = null;
            }

            _rootFrame.AddToGUIUpdateList(ignoreChildren: false, order: 0);
        }

        private void RefreshRow(
            RowWidgets row,
            Rectangle rowRect,
            ShieldRuntimeState state,
            ShieldRuntimeState? suppressedCompanion,
            Character character,
            double now,
            bool showNumeric,
            bool isDirectionalRow)
        {
            Item item = state.Item;
            if (!ReferenceEquals(row.CurrentItem, item))
            {
                row.CurrentItem = item;
                row.ToggleLockUntil = 0.0;
                InvalidateRowCache(row);
            }

            var status = state.GetStatusKind();
            bool displayEnabled = now < row.ToggleLockUntil ? row.OptimisticEnabled : state.IsEnabled;
            bool confirmPending = PersonalShieldInputController.IsCrushDepthConfirmPending(item.ID, now);

            float batPct = ShieldInterfaceHud.GetContainedBatteryPct(item);
            int batInt = batPct >= 0f ? (int)Math.Round(batPct) : -1;
            bool lowBattery = batInt >= 0 && batInt < 15;

            float lockoutRem = ShieldInterfaceHud.ResolveRemainingLockoutSec(state, status);
            int lockoutTenths = lockoutRem > 0.05f ? Math.Clamp((int)MathF.Ceiling(lockoutRem * 10f), 0, 511) : 0;

            float baseWearableDepth = ShieldInterfaceHud.GetItemBaseWearablePressureProtection(item);
            bool hasSuitDepthSeal = state.ShieldDef.EmergencyPressureProtectionMeters > 0f && baseWearableDepth > 0f;

            // Bar & power-ring palette
            Color barColor = ResolvePersonalBarColor(state, status, displayEnabled);
            row.IntegrityBar.BarSize = state.NormalizedCharge;
            row.IntegrityBar.Color = barColor;

            row.IconButton.Selected = displayEnabled;
            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * 10.0));
            if (confirmPending)
            {
                row.RingColor = Color.Lerp(ShieldInterfaceHud.UiOrange, ShieldInterfaceHud.UiRed, pulse);
                row.RingFlash = true;
            }
            else if (!displayEnabled)
            {
                row.RingColor = ShieldInterfaceHud.UiMutedWarm * 0.42f;
                row.RingFlash = false;
            }
            else
            {
                row.RingColor = barColor;
                row.RingFlash = status == ShieldStatusKind.Collapsed || status == ShieldStatusKind.EmpDisrupted;
            }

            Color baseIconColor = item.GetInventoryIconColor();
            if (baseIconColor.A == 0) { baseIconColor = Color.White; }
            row.IconTint = displayEnabled ? baseIconColor : baseIconColor * 0.45f;

            // Optional numeric HP overlay inside bar
            int hpInt = (int)Math.Round(state.CurrentHp);
            int maxHpInt = (int)Math.Round(state.MaxHp);
            int pctInt = (int)Math.Round(state.NormalizedCharge * 100f);
            string nextBarText = showNumeric ? $"{hpInt}/{maxHpInt}" : string.Empty;
            if (!string.Equals(row.CacheBarText, nextBarText, StringComparison.Ordinal))
            {
                row.CacheBarText = nextBarText;
                row.IntegrityValueText.Text = nextBarText;
            }

            // Compact fault / action-only right pill (strictly hidden when nominal online!)
            bool isAnchored = isDirectionalRow &&
                              state.ShieldDef.ImmobilizeWhileProjecting &&
                              state.IsOperational &&
                              (!state.ShieldDef.AutoActivateOnAim || ShieldControlDispatcher.IsCharacterAiming(character));
            bool showAimTag = isDirectionalRow &&
                              state.ShieldDef.AutoActivateOnAim &&
                              displayEnabled &&
                              status == ShieldStatusKind.Online &&
                              !isAnchored &&
                              !lowBattery &&
                              !confirmPending;

            int locVer = ShieldInterfaceHud.CurrentLocVersion;
            long badgeKey = ((long)locVer << 44)
                | ((long)(confirmPending ? 1 : 0) << 43)
                | ((long)(displayEnabled ? 1 : 0) << 42)
                | ((long)(hasSuitDepthSeal ? 1 : 0) << 41)
                | ((long)(state.IsOperational ? 1 : 0) << 40)
                | ((long)(lowBattery ? 1 : 0) << 39)
                | ((long)(isAnchored ? 1 : 0) << 38)
                | ((long)(showAimTag ? 1 : 0) << 37)
                | ((long)((int)status & 0x1F) << 32)
                | ((long)(lockoutTenths & 0xFFFF) << 16)
                | (long)(ShieldDefinitions.Settings.ColorblindSafeMode ? 1 : 0);

            bool showBadge;
            if (badgeKey != row.CacheBadgeKey || row.CachedLocVersion != locVer)
            {
                row.CacheBadgeKey = badgeKey;
                row.CachedLocVersion = locVer;
                ResolveCompactBadge(
                    state,
                    status,
                    displayEnabled,
                    confirmPending,
                    lowBattery,
                    lockoutTenths,
                    hasSuitDepthSeal,
                    baseWearableDepth,
                    isAnchored,
                    showAimTag,
                    out string badgeText,
                    out Color badgeColor,
                    out showBadge);

                row.CacheBadgeText = badgeText;
                row.BadgeFrame.Visible = showBadge;
                if (showBadge)
                {
                    row.BadgeText.Text = badgeText;
                    row.BadgeText.TextColor = badgeColor;
                }
            }
            else
            {
                showBadge = row.BadgeFrame.Visible;
                if (showBadge && (confirmPending || (hasSuitDepthSeal && !state.IsOperational)))
                {
                    row.BadgeText.TextColor = Color.Lerp(ShieldInterfaceHud.UiOrange, ShieldInterfaceHud.UiRed, pulse);
                }
            }

            // Interference companion pip
            bool showPip = suppressedCompanion?.Item != null && !suppressedCompanion.Item.Removed;
            row.InterferencePip.Visible = showPip;
            if (showPip)
            {
                row.InterferencePip.Color = ShieldInterfaceHud.UiOrange;
                ushort supId = suppressedCompanion!.Item.ID;
                long pipKey = ((long)locVer << 16) | supId;
                if (pipKey != row.CachePipKey)
                {
                    row.CachePipKey = pipKey;
                    string supName = suppressedCompanion.Item.Name ?? suppressedCompanion.ShieldDef.Identifier;
                    string pipTip = FormatLocParam(
                        ShieldInterfaceHud.GetLoc("shield.ui.interference.pip", "Interference: {item} disabled"),
                        "{item}",
                        "[item]",
                        supName);
                    row.CachePipTooltip = pipTip;
                    row.InterferencePip.ToolTip = pipTip;
                }
            }

            // Measure dynamic badge pixel width & apply row child layout only when dimensions/visibility change
            int badgeW = 0;
            if (showBadge)
            {
                var font = GUIStyle.SmallFont ?? GUIStyle.Font;
                int measured = font != null
                    ? (int)MathF.Ceiling(font.MeasureString(row.CacheBadgeText).X) + Math.Max(8, GUI.IntScale(10f))
                    : Math.Max(38, GUI.IntScale(44f));
                int maxBadgeW = Math.Max(34, (int)MathF.Round(rowRect.Width * 0.42f));
                badgeW = Math.Clamp(measured, Math.Max(28, GUI.IntScale(32f)), maxBadgeW);
            }

            LayoutRowChildren(row, rowRect, showPip, showBadge, badgeW);

            // Rich hover tooltip on IconButton, IntegrityBar & BadgeFrame (0 steady-state allocs via key cache)
            string keyLabel = isDirectionalRow && PersonalShieldManager.IsProstheticShieldDef(state.ShieldDef)
                ? PersonalShieldInputController.GetProstheticArmKeyLabel(item, character)
                : ReferenceEquals(PersonalShieldInputPolicy.ResolvePrimaryToggleTarget(character), item)
                    ? ShieldDefinitions.GetPersonalShieldToggleKeyDisplay()
                    : string.Empty;

            long tipKey = ((long)locVer << 48)
                | ((long)(hpInt & 0xFFF) << 36)
                | ((long)(maxHpInt & 0xFFF) << 24)
                | ((long)((batInt + 2) & 0xFF) << 16)
                | ((long)(confirmPending ? 1 : 0) << 15)
                | ((long)(state.IsOperational ? 1 : 0) << 14)
                | ((long)(suppressedCompanion?.Item?.ID ?? 0) & 0x3FFF);
            int keyHash = string.IsNullOrEmpty(keyLabel) ? 0 : StringComparer.Ordinal.GetHashCode(keyLabel);
            long combinedTipKey = tipKey ^ ((long)keyHash << 1);

            if (combinedTipKey != row.CacheTipKey)
            {
                row.CacheTipKey = combinedTipKey;
                string tip = BuildRowTooltip(
                    item,
                    state,
                    suppressedCompanion,
                    hpInt,
                    maxHpInt,
                    pctInt,
                    batInt,
                    hasSuitDepthSeal,
                    baseWearableDepth,
                    confirmPending,
                    keyLabel,
                    isDirectionalRow);
                row.CacheTooltip = tip;
                row.IconButton.ToolTip = tip;
                row.IntegrityBar.ToolTip = tip;
                row.BadgeFrame.ToolTip = tip;
            }
        }

        private static void LayoutRowChildren(
            RowWidgets row,
            Rectangle rowRect,
            bool showPip,
            bool showBadge,
            int badgeW)
        {
            if (row.CachedRowRect == rowRect &&
                row.CachedShowPip == showPip &&
                row.CachedShowBadge == showBadge &&
                row.CachedBadgeW == badgeW)
            {
                return;
            }

            row.CachedRowRect = rowRect;
            row.CachedShowPip = showPip;
            row.CachedShowBadge = showBadge;
            row.CachedBadgeW = badgeW;

            SetChildRect(row.RowFrame.RectTransform, rowRect);

            int h = rowRect.Height;
            int w = rowRect.Width;
            int gap = Math.Max(3, GUI.IntScale(3.5f));
            int iconSz = h;

            SetChildRect(row.IconButton.RectTransform, new Rectangle(0, 0, iconSz, iconSz));

            int rightCursor = w;
            if (showBadge && badgeW > 0)
            {
                int badgeH = Math.Max(14, h - 2);
                int badgeY = (h - badgeH) / 2;
                rightCursor -= badgeW;
                SetChildRect(row.BadgeFrame.RectTransform, new Rectangle(rightCursor, badgeY, badgeW, badgeH));
                rightCursor -= gap;
            }

            if (showPip)
            {
                int pipSz = Math.Clamp((int)MathF.Round(h * 0.56f), 10, 16);
                int pipY = (h - pipSz) / 2;
                rightCursor -= pipSz;
                SetChildRect(row.InterferencePip.RectTransform, new Rectangle(rightCursor, pipY, pipSz, pipSz));
                rightCursor -= gap;
            }

            int barX = iconSz + gap;
            int barW = Math.Max(20, rightCursor - barX);
            int barH = Math.Max(10, (int)MathF.Round(h * 0.72f));
            int barY = (h - barH) / 2;
            SetChildRect(row.IntegrityBar.RectTransform, new Rectangle(barX, barY, barW, barH));

            row.RowFrame.RectTransform.RecalculateAll(resize: true, scale: false, withChildren: true);
        }

        private void RefreshPhaseSubRow(
            PhaseSubRowWidgets sub,
            Rectangle rowRect,
            ShieldRuntimeState vanguardState,
            double now,
            bool showNumeric)
        {
            Item item = vanguardState.Item;
            if (!ReferenceEquals(sub.CurrentItem, item))
            {
                sub.CurrentItem = item;
                sub.CacheTipKey = long.MinValue;
                sub.CachePhasePct = int.MinValue;
            }

            float maxPhase = Math.Max(1f, vanguardState.ShieldDef.PhaseDischargeThreshold);
            float phaseNorm = Math.Clamp(vanguardState.PhaseCharge / maxPhase, 0f, 1f);
            bool canDischarge = vanguardState.IsEnabled &&
                                vanguardState.HasPower &&
                                !vanguardState.IsEmpDisrupted &&
                                !vanguardState.IsInterferenceDisabled &&
                                vanguardState.PhaseCharge >= 35f;

            sub.PhaseBar.BarSize = phaseNorm;
            if (canDischarge)
            {
                float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * 5.8));
                sub.PhaseBar.Color = Color.Lerp(ShieldInterfaceHud.UiViolet, ShieldInterfaceHud.UiTextBright, 0.14f + 0.30f * pulse);
                sub.DischargeButton.Color = Color.Lerp(ShieldInterfaceHud.UiViolet, ShieldInterfaceHud.UiTextBright, 0.18f + 0.28f * pulse);
            }
            else
            {
                sub.PhaseBar.Color = vanguardState.PhaseCharge >= 35f ? ShieldInterfaceHud.UiViolet : ShieldInterfaceHud.UiVioletDim;
            }

            sub.DischargeButton.Visible = canDischarge;
            sub.DischargeButton.Enabled = canDischarge;
            sub.DischargeButton.Selected = canDischarge;

            int locVer = ShieldInterfaceHud.CurrentLocVersion;
            if (sub.CachedLocVersion != locVer)
            {
                sub.CachedLocVersion = locVer;
                string btnLbl = ShieldInterfaceHud.GetLoc("shield.ui.discharge", "Discharge");
                if (!string.Equals(sub.CacheDischargeLabel, btnLbl, StringComparison.Ordinal))
                {
                    sub.CacheDischargeLabel = btnLbl;
                    sub.DischargeButton.Text = btnLbl;
                }
            }

            int phasePctInt = (int)Math.Round(phaseNorm * 100f);
            int phaseDisplayKey = (phasePctInt << 1) | (showNumeric ? 1 : 0);
            if (phaseDisplayKey != sub.CachePhasePct)
            {
                sub.CachePhasePct = phaseDisplayKey;
                string barText = showNumeric ? $"{phasePctInt}%" : string.Empty;
                if (!string.Equals(sub.CachePhaseText, barText, StringComparison.Ordinal))
                {
                    sub.CachePhaseText = barText;
                    sub.PhaseValueText.Text = barText;
                }
            }

            if (sub.CachedRowRect != rowRect || sub.CachedShowDischarge != canDischarge)
            {
                sub.CachedRowRect = rowRect;
                sub.CachedShowDischarge = canDischarge;
                SetChildRect(sub.RowFrame.RectTransform, rowRect);

                int w = rowRect.Width;
                int h = rowRect.Height;
                int gap = Math.Max(3, GUI.IntScale(3.5f));
                int barH = Math.Max(7, (int)MathF.Round(h * 0.68f));
                int barY = (h - barH) / 2;

                if (canDischarge)
                {
                    int btnW = Math.Clamp((int)MathF.Round(w * 0.42f), Math.Max(54, GUI.IntScale(58f)), Math.Max(70, w - 34));
                    int barW = Math.Max(20, w - btnW - gap);
                    SetChildRect(sub.PhaseBar.RectTransform, new Rectangle(0, barY, barW, barH));
                    SetChildRect(sub.DischargeButton.RectTransform, new Rectangle(barW + gap, 0, btnW, h));
                }
                else
                {
                    SetChildRect(sub.PhaseBar.RectTransform, new Rectangle(0, barY, w, barH));
                }

                sub.RowFrame.RectTransform.RecalculateAll(resize: true, scale: false, withChildren: true);
            }

            string disKey = ShieldDefinitions.GetVanguardDischargeKeyDisplay();
            int disKeyHash = string.IsNullOrEmpty(disKey) ? 0 : StringComparer.Ordinal.GetHashCode(disKey);
            long tipKey = ((long)locVer << 32) | ((long)(phasePctInt & 0xFF) << 16) | ((long)(canDischarge ? 1 : 0) << 15) ^ ((long)disKeyHash << 1);
            if (tipKey != sub.CacheTipKey)
            {
                sub.CacheTipKey = tipKey;
                string itemName = item.Name ?? vanguardState.ShieldDef.Identifier;
                string phaseLbl = ShieldInterfaceHud.GetLoc("shield.ui.phasecharge", "Phase Charge");
                string hint = !string.IsNullOrEmpty(disKey)
                    ? FormatLocParam(
                        ShieldInterfaceHud.GetLoc("shield.ui.discharge.clickorkey", "Click or [{key}] to discharge"),
                        "{key}", string.Empty, disKey)
                    : ShieldInterfaceHud.GetLoc("shield.ui.discharge", "Discharge");
                string rebindHint = ShieldInterfaceHud.GetLoc("shield.ui.rebindhint", "Rebind in Settings → Mod Settings");
                string tip = $"{itemName} · {phaseLbl}: {phasePctInt}%\n{hint}\n{rebindHint}";
                sub.CacheTooltip = tip;
                sub.PhaseBar.ToolTip = tip;
                sub.DischargeButton.ToolTip = tip;
            }
        }

        private static Color ResolvePersonalBarColor(ShieldRuntimeState state, ShieldStatusKind status, bool displayEnabled)
        {
            if (!displayEnabled || status == ShieldStatusKind.Off) { return ShieldInterfaceHud.UiMutedWarm * 0.55f; }
            if (status == ShieldStatusKind.Interference || status == ShieldStatusKind.NoBattery || status == ShieldStatusKind.LowVoltage)
            {
                return ShieldInterfaceHud.UiOrange;
            }
            if (status == ShieldStatusKind.EmpDisrupted) { return ShieldInterfaceHud.UiViolet; }
            if (status == ShieldStatusKind.Collapsed) { return ShieldInterfaceHud.UiRed; }

            float pct = state.NormalizedCharge;
            if (pct < 0.15f) { return ShieldInterfaceHud.UiRed; }
            if (pct < 0.40f) { return ShieldInterfaceHud.UiOrange; }

            bool isPhaseTint = state.ShieldDef.PhaseDischargeRadiusPx > 0f ||
                               state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisAbyssDivingSuit, StringComparison.OrdinalIgnoreCase);
            return isPhaseTint ? ShieldInterfaceHud.UiViolet : ShieldInterfaceHud.UiBlue;
        }

        private static void ResolveCompactBadge(
            ShieldRuntimeState state,
            ShieldStatusKind status,
            bool displayEnabled,
            bool confirmPending,
            bool lowBattery,
            int lockoutTenths,
            bool hasSuitDepthSeal,
            float baseWearableDepth,
            bool isAnchored,
            bool showAimTag,
            out string text,
            out Color color,
            out bool visible)
        {
            if (confirmPending)
            {
                text = ShieldInterfaceHud.GetLoc("shield.ui.confirmoff.short", "Confirm OFF");
                color = ShieldInterfaceHud.UiOrange;
                visible = true;
                return;
            }

            if (status == ShieldStatusKind.EmpDisrupted)
            {
                text = lockoutTenths > 0
                    ? $"EMP {(lockoutTenths / 10f).ToString("F1", CultureInfo.InvariantCulture)}s"
                    : "EMP";
                color = ShieldInterfaceHud.UiViolet;
                visible = true;
                return;
            }

            if (status == ShieldStatusKind.Collapsed)
            {
                text = lockoutTenths > 0
                    ? $"{(lockoutTenths / 10f).ToString("F1", CultureInfo.InvariantCulture)}s"
                    : ShieldInterfaceHud.GetLoc("shield.ui.status.collapsed", "Collapsed");
                color = ShieldInterfaceHud.UiRed;
                visible = true;
                return;
            }

            if (status == ShieldStatusKind.NoBattery)
            {
                text = ShieldInterfaceHud.GetLoc("shield.ui.nobattery", "No Battery");
                color = ShieldInterfaceHud.UiOrange;
                visible = true;
                return;
            }

            if (status == ShieldStatusKind.Interference)
            {
                text = ShieldInterfaceHud.GetLoc("shield.ui.status.interference", "Interference");
                color = ShieldInterfaceHud.UiOrange;
                visible = true;
                return;
            }

            if (!displayEnabled || status == ShieldStatusKind.Off)
            {
                if (hasSuitDepthSeal)
                {
                    int hullDepth = (int)Math.Round(baseWearableDepth);
                    text = $"{hullDepth}m!";
                    color = ShieldInterfaceHud.UiOrange;
                }
                else
                {
                    text = ShieldInterfaceHud.GetLoc("shield.ui.status.off", "Off").ToUpperInvariant();
                    color = ShieldInterfaceHud.UiMutedWarm;
                }
                visible = true;
                return;
            }

            if (hasSuitDepthSeal)
            {
                if (state.IsOperational)
                {
                    int sealDepth = (int)Math.Round(state.ShieldDef.EmergencyPressureProtectionMeters);
                    text = $"{sealDepth}m";
                    color = lowBattery ? ShieldInterfaceHud.UiOrange : ShieldInterfaceHud.UiBlue;
                }
                else
                {
                    int hullDepth = (int)Math.Round(baseWearableDepth);
                    text = $"{hullDepth}m!";
                    color = ShieldInterfaceHud.UiOrange;
                }
                visible = true;
                return;
            }

            if (lowBattery)
            {
                text = ShieldInterfaceHud.GetLoc("shield.ui.lowbattery", "Low Battery");
                color = ShieldInterfaceHud.UiOrange;
                visible = true;
                return;
            }

            if (isAnchored)
            {
                text = ShieldInterfaceHud.GetLoc("shield.ui.status.anchored", "Anchored");
                color = ShieldInterfaceHud.UiOrange;
                visible = true;
                return;
            }

            if (showAimTag)
            {
                text = ParseInputTokens(ShieldInterfaceHud.GetLoc("shield.ui.aimtag", "[[aim]]"));
                color = ShieldInterfaceHud.UiMutedWarm;
                visible = !string.IsNullOrWhiteSpace(text);
                return;
            }

            // Nominal online/recharging: omit "Online" badge completely so the pure bar breathes!
            text = string.Empty;
            color = ShieldInterfaceHud.UiTextNormal;
            visible = false;
        }

        private static string BuildRowTooltip(
            Item item,
            ShieldRuntimeState state,
            ShieldRuntimeState? suppressedCompanion,
            int hpInt,
            int maxHpInt,
            int pctInt,
            int batInt,
            bool hasSuitDepthSeal,
            float baseWearableDepth,
            bool confirmPending,
            string keyLabel,
            bool isDirectionalRow)
        {
            TipBuilder.Clear();
            string itemName = item.Name ?? state.ShieldDef.Identifier;
            string batLbl = ShieldInterfaceHud.GetLoc("shield.ui.cell", "Battery");
            string batStr = batInt >= 0 ? $"{batLbl} {batInt}%" : $"{batLbl} --";

            TipBuilder.Append(itemName)
                .Append(" · ")
                .Append(hpInt.ToString(CultureInfo.InvariantCulture))
                .Append(" / ")
                .Append(maxHpInt.ToString(CultureInfo.InvariantCulture))
                .Append(" (")
                .Append(pctInt.ToString(CultureInfo.InvariantCulture))
                .Append("%) · ")
                .Append(batStr);

            if (hasSuitDepthSeal)
            {
                int depthInt = state.IsOperational
                    ? (int)Math.Round(state.ShieldDef.EmergencyPressureProtectionMeters)
                    : (int)Math.Round(baseWearableDepth);
                string depthFmt = state.IsOperational
                    ? ShieldInterfaceHud.GetLoc("shield.ui.pressure.seal", "{0}m Seal")
                    : ShieldInterfaceHud.GetLoc("shield.ui.pressure.hull", "{0}m Hull!");
                TipBuilder.Append('\n').AppendFormat(CultureInfo.InvariantCulture, depthFmt, depthInt);
            }
            else if (isDirectionalRow && state.ShieldDef.AutoActivateOnAim)
            {
                string aimHintRaw = state.ShieldDef.ImmobilizeWhileProjecting
                    ? ShieldInterfaceHud.GetLoc("shield.ui.holdrmb.anchor", "Hold [[aim]]: Anchor Shield")
                    : ShieldInterfaceHud.GetLoc("shield.ui.holdrmb", "Hold [[aim]] to aim");
                TipBuilder.Append('\n').Append(ParseInputTokens(aimHintRaw));
            }

            if (suppressedCompanion?.Item != null && !suppressedCompanion.Item.Removed)
            {
                string supName = suppressedCompanion.Item.Name ?? suppressedCompanion.ShieldDef.Identifier;
                string interfLine = FormatLocParam(
                    ShieldInterfaceHud.GetLoc("shield.ui.interference.pip", "Interference: {item} disabled"),
                    "{item}", "[item]", supName);
                TipBuilder.Append('\n').Append(interfLine);
            }

            if (confirmPending && !string.IsNullOrEmpty(keyLabel))
            {
                string confirmLine = FormatLocParam(
                    ShieldInterfaceHud.GetLoc("shield.ui.confirmoff.depth", "Depth! Tap [{key}] again"),
                    "{key}", "[key]", keyLabel);
                TipBuilder.Append('\n').Append(confirmLine);
            }

            string toggleHint = !string.IsNullOrEmpty(keyLabel)
                ? FormatLocParam(
                    ShieldInterfaceHud.GetLoc("shield.ui.clickorkey", "Click or [{key}] to toggle"),
                    "{key}", string.Empty, keyLabel)
                : ShieldInterfaceHud.GetLoc("shield.ui.clickonly", "Click to toggle");
            TipBuilder.Append('\n').Append(toggleHint);

            if (!PersonalShieldManager.IsProstheticShieldDef(state.ShieldDef))
            {
                TipBuilder.Append('\n').Append(
                    ShieldInterfaceHud.GetLoc("shield.ui.rebindhint", "Rebind in Settings → Mod Settings"));
            }

            return TipBuilder.ToString();
        }

        private void DrawRowIconAndPowerRing(RowWidgets row, SpriteBatch sb, GUICustomComponent comp)
        {
            if (sb == null || comp == null) { return; }
            Rectangle dst = comp.Rect;
            if (dst.Width <= 2 || dst.Height <= 2) { return; }

            int ringThick = Math.Max(1, Math.Min(2, GUI.IntScale(1.5f)));
            if (row.RingFlash && GUI.WhiteTexture != null)
            {
                sb.Draw(GUI.WhiteTexture, dst, row.RingColor * 0.22f);
            }
            ClientShieldDrawUtils.DrawRectBorder(sb, dst, row.RingColor, ringThick);

            Item? item = row.CurrentItem;
            if (item == null || item.Removed) { return; }

            Sprite? icon = item.Prefab?.InventoryIcon ?? item.Sprite;
            if (icon == null) { return; }

            Vector2 sz = icon.size;
            if (sz.X <= 0.5f || sz.Y <= 0.5f) { return; }

            int inset = ringThick + 1;
            float fitW = Math.Max(4f, dst.Width - inset * 2f);
            float fitH = Math.Max(4f, dst.Height - inset * 2f);
            float scale = Math.Min(fitW / sz.X, fitH / sz.Y);
            if (!float.IsFinite(scale) || scale <= 0f) { return; }

            Vector2 center = new Vector2(dst.X + dst.Width * 0.5f, dst.Y + dst.Height * 0.5f);
            icon.Draw(sb, center, row.IconTint, sz * 0.5f, 0f, scale);
        }

        private bool HandleRowToggleClicked(RowWidgets row)
        {
            Item? item = row.CurrentItem;
            if (item == null || item.Removed) { return false; }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return false; }

            double now = Timing.TotalTime;
            bool curEnabled = now < row.ToggleLockUntil ? row.OptimisticEnabled : state.IsEnabled;
            bool nextEnabled = !curEnabled;

            row.OptimisticEnabled = nextEnabled;
            row.ToggleLockUntil = now + ShieldInterfaceHud.SwitchPostClickGuardSec;
            row.IconButton.Selected = nextEnabled;
            _lastRevealTime = now;

            PersonalShieldInputController.NotifyHudClickInteraction(item.ID);
            ShieldClientNet.SendOrApplyControl(
                item,
                ShieldControlOp.SetEnabled,
                nextEnabled ? 1f : 0f,
                isContinuousDrag: false,
                isDragEnd: false);
            return true;
        }

        private bool HandleVanguardDischargeClicked(PhaseSubRowWidgets sub)
        {
            Item? item = sub.CurrentItem;
            if (item == null || item.Removed) { return false; }

            _lastRevealTime = Timing.TotalTime;
            PersonalShieldInputController.NotifyHudClickInteraction(item.ID);
            ShieldClientNet.SendOrApplyControl(
                item,
                ShieldControlOp.TriggerPhaseDischarge,
                1f,
                isContinuousDrag: false,
                isDragEnd: false);
            return true;
        }

        // ---- Small Formatting & Rect Utilities ----

        private static void ApplyRectIfChanged(RectTransform rt, Rectangle rect, ref Rectangle cache)
        {
            if (cache == rect) { return; }
            cache = rect;
            rt.Anchor = Anchor.TopLeft;
            rt.Pivot = Pivot.TopLeft;
            rt.RelativeOffset = Vector2.Zero;
            rt.ScreenSpaceOffset = Point.Zero;
            Point sz = new Point(rect.Width, rect.Height);
            rt.MinSize = sz;
            rt.MaxSize = sz;
            rt.NonScaledSize = sz;
            rt.AbsoluteOffset = new Point(rect.X, rect.Y);
            rt.RecalculateAll(resize: true, scale: false, withChildren: true);
        }

        private static void SetChildRect(RectTransform rt, Rectangle rect)
        {
            rt.Anchor = Anchor.TopLeft;
            rt.Pivot = Pivot.TopLeft;
            rt.RelativeOffset = Vector2.Zero;
            Point sz = new Point(Math.Max(1, rect.Width), Math.Max(1, rect.Height));
            rt.MinSize = sz;
            rt.MaxSize = sz;
            rt.NonScaledSize = sz;
            rt.AbsoluteOffset = new Point(rect.X, rect.Y);
        }

        private static string FormatLocParam(string template, string curlyToken, string bracketToken, string value)
        {
            if (string.IsNullOrEmpty(template)) { return value; }
            string res = template.Replace(curlyToken, value, StringComparison.Ordinal);
            if (!string.IsNullOrEmpty(bracketToken))
            {
                res = res.Replace(bracketToken, value, StringComparison.Ordinal);
            }
            return res;
        }

        private static string ParseInputTokens(string raw)
        {
            if (string.IsNullOrEmpty(raw)) { return string.Empty; }
            try
            {
                string? parsed = TextManager.ParseInputTypes(raw, useColorHighlight: false)?.Value;
                if (!string.IsNullOrWhiteSpace(parsed)) { return parsed; }
            }
            catch { }
            return raw;
        }
    }
}

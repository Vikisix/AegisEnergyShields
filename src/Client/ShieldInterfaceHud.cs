using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Standard Barotrauma-native machine and equipment HUD layer for Aegis Energy Shields
    /// (<c>subshield_console</c>, Periscope Gunner HUD for Bastion Shield Turrets, <c>sanctuary_dome_projector</c>, and personal wearables).
    /// <list type="bullet">
    ///   <item><description>Submarine 360° Hull Cores and Fixed EVA Retrofits are managed centrally via the <c>subshield_console</c> (which supports <c>All Grid</c> fleet control and per-unit target cycling with dynamic Focus Mode, Overcharge, Crush Buffer, and EMP Resistance telemetry, plus faint read-only passive overlays for active Bastion Turrets and Breach-Seal Projectors).</description></item>
    ///   <item><description>Bastion Shield Turrets render a zero-allocation bottom-center Gunner HUD via a Harmony Postfix on <c>Controller.DrawHUD</c> while viewed through a wired Periscope.</description></item>
    ///   <item><description>Uses <c>InnerFrameDark</c> tiles with safe bezel inset, <c>SmallFont</c> uppercase captions normalized together via <see cref="GUITextBlock.AutoScaleAndNormalize(IEnumerable{GUITextBlock}, bool, bool, float?)"/>, <c>AutoScaleHorizontal</c> + <c>AutoScaleVertical</c> value/header text, a centered fixed-aspect <c>ScaleBasis.BothHeight</c> toggle group, and single top-down <see cref="GUIComponent.ForceLayoutRecalculation"/>.</description></item>
    ///   <item><description>Builds interactive submarine hull diagrams lazily via <see cref="MiniMap.CreateMiniMap(Submarine, GUIComponent, MiniMapSettings)"/> with scissored conformal rounded-box shield overlays, selected-unit highlighting, and click/drag 360° Focus Mode bearing aiming.</description></item>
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
            public bool HiddenForBagStow;

            // Console per-unit target selector (0 = All Grid)
            public ushort SelectedTargetItemId;
            public GUIButton? TargetPrevButton;
            public GUIButton? TargetNextButton;
            public GUIFrame? TargetLabelFrame;
            public GUITextBlock? TargetLabelText;
            public GUIFrame? PowerLoadTileFrame;
            public bool SelectedUnitIsFixedBarrier;
            public float FixedBarrierBearingDeg;
            public float TileCaptionBaseScale = 1.0f;

            // Dynamic console tile captions (relabelled cleanly when cycling All Grid / Core / Fixed Retrofit)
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
            public int CacheFleetRetrofits = int.MinValue;
            public int CacheUpgradeLevelKey = int.MinValue;
            public int CacheUpgradeTipMaxHpInt = int.MinValue;
            public int CacheUpgradeTipRechTenths = int.MinValue;
        }

        private static readonly List<ShieldRuntimeState> ConsoleTargetScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<ShieldRuntimeState> ValidTargetScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<ShieldRuntimeState> PassiveBreachSealScratch = new List<ShieldRuntimeState>(4);
        private static readonly Dictionary<string, string> LocCache = new Dictionary<string, string>(64, StringComparer.Ordinal);

        // Zero-allocation steady-state string caches for the Periscope Shield Gunner HUD (reset in Stop/OnLoadCompleted/RoundEnd)
        private static ushort _periscopeCacheItemId;
        private static int _periscopeCacheNameAvailW = int.MinValue;
        private static string _periscopeCacheRawName = string.Empty;
        private static string _periscopeCacheNameText = string.Empty;
        private static byte _periscopeCacheNameFontTier = 1; // 0 = SubHeadingFont, 1 = Font, 2 = SmallFont
        private static int _periscopeCacheHpInt = int.MinValue;
        private static int _periscopeCacheMaxHpInt = int.MinValue;
        private static int _periscopeCachePctInt = int.MinValue;
        private static string _periscopeCacheHpText = string.Empty;
        private static int _periscopeCacheCapInt = int.MinValue;
        private static string _periscopeCacheCapText = string.Empty;
        private static int _periscopeCacheKwInt = int.MinValue;
        private static string _periscopeCacheKwText = string.Empty;
        private static int _periscopeCacheDeg = int.MinValue;
        private static bool _periscopeCacheAtStop;
        private static string _periscopeCacheBearingText = string.Empty;
        private static ShieldStatusKind _periscopeCacheStatus = (ShieldStatusKind)(-1);
        private static int _periscopeCacheLockoutTenths = int.MinValue;
        private static string _periscopeCacheStatusText = string.Empty;
        private static Color _periscopeCacheStatusColor = Color.White;
        private static double _periscopeLastErrorLogTime = -999.0;

        // Zero-allocation steady-state string caches for the EVA Retrofit Placement HUD (reset in Stop/OnLoadCompleted/RoundEnd)
        private static ushort _retrofitHudCacheItemId;
        private static bool _retrofitHudCacheAiming;
        private static ExteriorMountPatches.ExteriorMountBlockReason _retrofitHudCacheReason = (ExteriorMountPatches.ExteriorMountBlockReason)(-1);
        private static int _retrofitHudCacheArcDeg = int.MinValue;
        private static int _retrofitHudCacheRadiusPx = int.MinValue;
        private static LocalizedString? _retrofitHudCacheLocalizedText;
        private static string _retrofitHudCacheResolvedText = string.Empty;
        private static Color _retrofitHudCacheAccentColor = Color.White;
        private static double _retrofitHudLastErrorLogTime = -999.0;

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
            ResetPeriscopeHudCache();
            ResetRetrofitHudCache();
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
            PassiveBreachSealScratch.Clear();
            LocCache.Clear();
            ResetPeriscopeHudCache();
            ResetRetrofitHudCache();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private static void ResetPeriscopeHudCache()
        {
            _periscopeCacheItemId = 0;
            _periscopeCacheNameAvailW = int.MinValue;
            _periscopeCacheRawName = string.Empty;
            _periscopeCacheNameText = string.Empty;
            _periscopeCacheNameFontTier = 1;
            _periscopeCacheHpInt = int.MinValue;
            _periscopeCacheMaxHpInt = int.MinValue;
            _periscopeCachePctInt = int.MinValue;
            _periscopeCacheHpText = string.Empty;
            _periscopeCacheCapInt = int.MinValue;
            _periscopeCacheCapText = string.Empty;
            _periscopeCacheKwInt = int.MinValue;
            _periscopeCacheKwText = string.Empty;
            _periscopeCacheDeg = int.MinValue;
            _periscopeCacheAtStop = false;
            _periscopeCacheBearingText = string.Empty;
            _periscopeCacheStatus = (ShieldStatusKind)(-1);
            _periscopeCacheLockoutTenths = int.MinValue;
            _periscopeCacheStatusText = string.Empty;
            _periscopeCacheStatusColor = Color.White;
            _periscopeLastErrorLogTime = -999.0;
        }

        private static void ResetRetrofitHudCache()
        {
            _retrofitHudCacheItemId = 0;
            _retrofitHudCacheAiming = false;
            _retrofitHudCacheReason = (ExteriorMountPatches.ExteriorMountBlockReason)(-1);
            _retrofitHudCacheArcDeg = int.MinValue;
            _retrofitHudCacheRadiusPx = int.MinValue;
            _retrofitHudCacheLocalizedText = null;
            _retrofitHudCacheResolvedText = string.Empty;
            _retrofitHudCacheAccentColor = Color.White;
            _retrofitHudLastErrorLogTime = -999.0;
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
                panel.SelectedUnitIsFixedBarrier = false;
                panel.FixedBarrierBearingDeg = 0f;
                panel.CacheUpgradeLevelKey = int.MinValue;
                panel.CacheUpgradeTipMaxHpInt = int.MinValue;
                panel.CacheUpgradeTipRechTenths = int.MinValue;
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
            PassiveBreachSealScratch.Clear();
            ResetPeriscopeHudCache();
            ResetRetrofitHudCache();
        }

        // ---- Harmony Patch Registration ----

        internal static void RegisterPatches(Harmony harmony)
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
                AegisShieldsMod.LogPatchLookupMiss("ShieldInterfaceHud: Failed to locate CustomInterface.CreateGUI().");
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
                AegisShieldsMod.LogPatchLookupMiss("ShieldInterfaceHud: Failed to locate CustomInterface.UpdateHUDComponentSpecific(Character, float, Camera).");
            }

            var controllerDrawHud = AccessTools.Method(
                typeof(Controller),
                nameof(Controller.DrawHUD),
                new[] { typeof(SpriteBatch), typeof(Character) });
            if (controllerDrawHud != null)
            {
                harmony.Patch(
                    controllerDrawHud,
                    postfix: new HarmonyMethod(typeof(ShieldInterfaceHud), nameof(ControllerDrawHudPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ShieldInterfaceHud: Failed to locate Controller.DrawHUD(SpriteBatch, Character).");
            }

            var holdableDrawHud = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.DrawHUD),
                new[] { typeof(SpriteBatch), typeof(Character) });
            if (holdableDrawHud != null)
            {
                harmony.Patch(
                    holdableDrawHud,
                    postfix: new HarmonyMethod(typeof(ShieldInterfaceHud), nameof(HoldableDrawHudPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ShieldInterfaceHud: Failed to locate Holdable.DrawHUD(SpriteBatch, Character).");
            }
        }

        // ---- Harmony Postfix: Holdable.DrawHUD (EVA Exterior Retrofit Placement Prompt HUD) ----

        private static void HoldableDrawHudPostfix(Holdable __instance, SpriteBatch spriteBatch, Character character)
        {
            if (Instance == null || __instance == null || spriteBatch == null) { return; }
            if (character == null || character.Removed || character.IsDead || !ReferenceEquals(character, Character.Controlled)) { return; }
            if (Screen.Selected == GameMain.SubEditorScreen) { return; }

            Item? item = __instance.Item;
            if (item == null || item.Removed || !__instance.Attachable || __instance.Attached) { return; }
            if (!item.HasTag(ExteriorMountPatches.ExteriorMountableTag)) { return; }
            if (!character.HasEquippedItem(item)) { return; }

            try
            {
                DrawRetrofitPlacementHud(spriteBatch, __instance, item, character);
            }
            catch (Exception ex)
            {
                double now = Timing.TotalTime;
                if (now - _retrofitHudLastErrorLogTime > 5.0)
                {
                    _retrofitHudLastErrorLogTime = now;
                    AegisShieldsMod.LogWarning($"ShieldInterfaceHud Retrofit Placement HUD draw error: {ex.Message}");
                }
            }
        }

        private static void DrawRetrofitPlacementHud(
            SpriteBatch sb,
            Holdable holdable,
            Item item,
            Character character)
        {
            var smallFont = GUIStyle.SmallFont ?? GUIStyle.Font;
            if (smallFont == null || GUI.WhiteTexture == null) { return; }

            bool isAiming = character.IsKeyDown(InputType.Aim);
            int arcDeg = 110;
            int radiusPx = 300;
            if (ShieldDefinitions.TryGet(item, out ShieldDefinition? def) && def != null)
            {
                if (def.ArcWidthDegrees > 1f) { arcDeg = (int)MathF.Round(def.ArcWidthDegrees); }
                if (def.RadiusPx > 1f) { radiusPx = (int)MathF.Round(def.RadiusPx); }
            }

            ExteriorMountPatches.ExteriorMountBlockReason reason = ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget;
            if (isAiming)
            {
                Vector2 attachWorldPos = holdable.GetAttachPosition(character, useWorldCoordinates: true);
                if (attachWorldPos == Vector2.Zero || !float.IsFinite(attachWorldPos.X) || !float.IsFinite(attachWorldPos.Y))
                {
                    attachWorldPos = character.CursorWorldPosition;
                }
                ExteriorMountPatches.ExteriorMountPlacement placement =
                    ExteriorMountPatches.EvaluateExteriorMountPlacement(item, character, attachWorldPos);
                reason = placement.Reason;
            }

            bool cacheDirty =
                item.ID != _retrofitHudCacheItemId ||
                isAiming != _retrofitHudCacheAiming ||
                (isAiming && (reason != _retrofitHudCacheReason || arcDeg != _retrofitHudCacheArcDeg || radiusPx != _retrofitHudCacheRadiusPx)) ||
                _retrofitHudCacheLocalizedText == null;

            if (cacheDirty)
            {
                _retrofitHudCacheItemId = item.ID;
                _retrofitHudCacheAiming = isAiming;
                _retrofitHudCacheReason = reason;
                _retrofitHudCacheArcDeg = arcDeg;
                _retrofitHudCacheRadiusPx = radiusPx;

                string rawTemplate;
                if (!isAiming)
                {
                    _retrofitHudCacheAccentColor = UiBlue;
                    rawTemplate = GetLoc(
                        "aegis.retrofit.hud.idle",
                        "EVA Hull Mount: Exit submarine on EVA, hold [[aim]] near outer hull + [[shoot]] to bolt (Wrench to detach)");
                }
                else
                {
                    switch (reason)
                    {
                        case ExteriorMountPatches.ExteriorMountBlockReason.Ready:
                            _retrofitHudCacheAccentColor = new Color(79, 232, 168, 255);
                            rawTemplate = GetLoc(
                                    "aegis.retrofit.hud.ready",
                                    "READY — [[shoot]] Mount to Outer Hull ([arc]° / [radius] px)")
                                .Replace("[arc]", arcDeg.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                                .Replace("[radius]", radiusPx.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                            break;
                        case ExteriorMountPatches.ExteriorMountBlockReason.InsideSubmarine:
                            _retrofitHudCacheAccentColor = UiOrange;
                            rawTemplate = GetLoc(
                                "aegis.retrofit.hud.inside",
                                "Exit submarine on EVA first (exterior hull only)");
                            break;
                        case ExteriorMountPatches.ExteriorMountBlockReason.HostileTeam:
                            _retrofitHudCacheAccentColor = UiRed;
                            rawTemplate = GetLoc(
                                "aegis.retrofit.hud.hostile",
                                "Cannot mount on hostile hull");
                            break;
                        default:
                            _retrofitHudCacheAccentColor = UiOrange;
                            rawTemplate = GetLoc(
                                "aegis.retrofit.hud.outofrange",
                                "Swim closer to a solid outer hull wall (within 140 px)");
                            break;
                    }
                }

                try
                {
                    _retrofitHudCacheLocalizedText = TextManager.ParseInputTypes(rawTemplate, useColorHighlight: false);
                    _retrofitHudCacheResolvedText = _retrofitHudCacheLocalizedText?.Value ?? rawTemplate;
                }
                catch
                {
                    _retrofitHudCacheLocalizedText = null;
                    _retrofitHudCacheResolvedText = rawTemplate;
                }
            }
            else if (_retrofitHudCacheLocalizedText != null)
            {
                _retrofitHudCacheResolvedText = _retrofitHudCacheLocalizedText.Value;
            }

            string promptText = _retrofitHudCacheResolvedText;
            if (string.IsNullOrEmpty(promptText)) { return; }

            Color accentCol = _retrofitHudCacheAccentColor;
            int padX = Math.Max(12, GUI.IntScale(14f));
            int padY = Math.Max(7, GUI.IntScale(8f));
            int indicatorW = Math.Max(4, GUI.IntScale(4f));
            int indicatorGap = Math.Max(8, GUI.IntScale(9f));
            int maxScreenW = Math.Max(260, GameMain.GraphicsWidth - 32);

            int maxTextW = Math.Max(140, maxScreenW - padX * 2 - indicatorW - indicatorGap);
            string displayText = smallFont.MeasureString(promptText).X <= maxTextW
                ? promptText
                : TruncateToFitFont(smallFont, promptText, maxTextW);

            Vector2 textSz = smallFont.MeasureString(displayText);
            int pillW = Math.Min(maxScreenW, (int)MathF.Ceiling(textSz.X) + padX * 2 + indicatorW + indicatorGap);
            int pillH = (int)MathF.Ceiling(textSz.Y) + padY * 2 + 2;

            // Anchor bottom-center cleanly above the equipment/inventory hotbar
            int bottomMargin = Math.Max(118, GUI.IntScale(128f));
            int pillX = (GameMain.GraphicsWidth - pillW) / 2;
            int pillY = Math.Max(12, GameMain.GraphicsHeight - pillH - bottomMargin);
            var pillRect = new Rectangle(pillX, pillY, pillW, pillH);

            DrawHudFilledRect(sb, pillRect, new Color(10, 16, 22, 222));
            DrawHudBorder(sb, pillRect, accentCol * (isAiming ? 0.85f : 0.65f), 1);
            DrawHudFilledRect(sb, new Rectangle(pillRect.X + 1, pillRect.Y + 1, pillRect.Width - 2, 2), accentCol * (isAiming ? 0.90f : 0.68f));

            // Left status accent pip
            int pipH = Math.Max(8, pillRect.Height - padY * 2);
            DrawHudFilledRect(
                sb,
                new Rectangle(pillRect.X + padX, pillRect.Y + (pillRect.Height - pipH) / 2 + 1, indicatorW, pipH),
                accentCol);

            Color textCol = !isAiming
                ? UiTextBright
                : (reason == ExteriorMountPatches.ExteriorMountBlockReason.Ready ? accentCol : Color.Lerp(UiTextBright, accentCol, 0.45f));

            Vector2 textPos = new Vector2(
                pillRect.X + padX + indicatorW + indicatorGap,
                pillRect.Y + (pillRect.Height - textSz.Y) * 0.5f + 1f);
            GUI.DrawString(sb, textPos + Vector2.One, displayText, Color.Black * 0.85f, font: smallFont);
            GUI.DrawString(sb, textPos, displayText, textCol, font: smallFont);
        }

        // ---- Harmony Postfix: Controller.DrawHUD (Periscope Bastion Turret Gunner HUD) ----

        private static void ControllerDrawHudPostfix(Controller __instance, SpriteBatch spriteBatch, Character character)
        {
            if (Instance == null || __instance == null || spriteBatch == null) { return; }
            if (character == null || character.Removed || !ReferenceEquals(character, Character.Controlled)) { return; }

            Item? emitterItem = __instance.focusTarget;
            if (emitterItem == null || emitterItem.Removed || !ReferenceEquals(character.ViewTarget, emitterItem)) { return; }
            if (!ShieldDefinitions.TryGet(emitterItem, out var def) || def == null) { return; }
            if (def.Category != ShieldCategory.SubmarineDirectional || !def.SupportsSteering) { return; }

            var state = ShieldStateStore.GetOrCreate(emitterItem);
            if (state == null) { return; }

            try
            {
                DrawPeriscopeTurretHud(spriteBatch, character, emitterItem, state);
            }
            catch (Exception ex)
            {
                double now = Timing.TotalTime;
                if (now - _periscopeLastErrorLogTime > 5.0)
                {
                    _periscopeLastErrorLogTime = now;
                    AegisShieldsMod.LogWarning($"ShieldInterfaceHud Periscope HUD draw error: {ex.Message}");
                }
            }
        }

        private static void DrawPeriscopeTurretHud(
            SpriteBatch sb,
            Character character,
            Item emitterItem,
            ShieldRuntimeState state)
        {
            var bodyFont = GUIStyle.Font ?? GUIStyle.SmallFont;
            var smallFont = GUIStyle.SmallFont ?? bodyFont;
            var titleFont = GUIStyle.SubHeadingFont ?? bodyFont;
            if (bodyFont == null || smallFont == null || titleFont == null || GUI.WhiteTexture == null) { return; }

            var status = state.GetStatusKind();
            bool showTimers = AegisShieldsMod.IsAuthoritative;
            int lockoutTenths = 0;
            if (showTimers)
            {
                if (status == ShieldStatusKind.Collapsed && state.LockoutTimer > 0.05f)
                {
                    lockoutTenths = (int)MathF.Ceiling(state.LockoutTimer * 10f);
                }
                else if (status == ShieldStatusKind.EmpDisrupted && state.EmpLockoutTimer > 0.05f)
                {
                    lockoutTenths = (int)MathF.Ceiling(state.EmpLockoutTimer * 10f);
                }
            }

            if (emitterItem.ID != _periscopeCacheItemId)
            {
                ResetPeriscopeHudCache();
                _periscopeCacheItemId = emitterItem.ID;
            }

            if (status != _periscopeCacheStatus || lockoutTenths != _periscopeCacheLockoutTenths)
            {
                _periscopeCacheStatus = status;
                _periscopeCacheLockoutTenths = lockoutTenths;
                _periscopeCacheStatusText = FormatPeriscopeStatusBadge(status, lockoutTenths, showTimers, out _periscopeCacheStatusColor);
            }

            // Compute live bearing & physical traversal stop-clamp feedback against turret mount limits
            SubmarineShieldManager.GetTurretMountLimits(
                state,
                out float mountCenterDeg,
                out float mountSweepDeg,
                out float effectiveArcDeg,
                out _);

            bool cursorClamped = false;
            Vector2 toCursor = character.CursorWorldPosition - emitterItem.WorldPosition;
            if (toCursor.LengthSquared() > 16f)
            {
                float rawCursorDeg = ShieldMath.VectorToAngleDeg(toCursor);
                ShieldMath.ClampTurretBearing(rawCursorDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out cursorClamped);
            }

            float displayBearingDeg = ShieldMath.ClampTurretBearing(
                state.FacingAngleDeg,
                mountCenterDeg,
                mountSweepDeg,
                effectiveArcDeg,
                out _);
            int bearingDeg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(displayBearingDeg))) % 360;

            if (bearingDeg != _periscopeCacheDeg || cursorClamped != _periscopeCacheAtStop)
            {
                _periscopeCacheDeg = bearingDeg;
                _periscopeCacheAtStop = cursorClamped;
                _periscopeCacheBearingText = cursorClamped
                    ? $"{bearingDeg:D3}° {GetLoc("shield.periscope.stop", "STOP")}"
                    : $"{bearingDeg:D3}°";
            }

            // Cached Integrity, Capacitor Loader, and Live Power Load strings
            float pct = state.NormalizedCharge;
            int hpInt = (int)Math.Round(state.CurrentHp);
            int maxHpInt = (int)Math.Round(state.MaxHp);
            int pctInt = (int)Math.Round(pct * 100f);
            if (hpInt != _periscopeCacheHpInt || maxHpInt != _periscopeCacheMaxHpInt || pctInt != _periscopeCachePctInt)
            {
                _periscopeCacheHpInt = hpInt;
                _periscopeCacheMaxHpInt = maxHpInt;
                _periscopeCachePctInt = pctInt;
                _periscopeCacheHpText = $"{hpInt.ToString("N0", CultureInfo.InvariantCulture)} / {maxHpInt.ToString("N0", CultureInfo.InvariantCulture)} ({pctInt}%)";
            }

            float capPct = state.LinkedCapacitorChargePct;
            int capInt = capPct >= 0f ? (int)Math.Round(Math.Clamp(capPct, 0f, 100f)) : -1;
            if (capInt != _periscopeCacheCapInt)
            {
                _periscopeCacheCapInt = capInt;
                _periscopeCacheCapText = capInt >= 0
                    ? $"{GetLoc("shield.periscope.capacitor", "Capacitor")}: {capInt}%"
                    : GetLoc("shield.periscope.directgrid", "Direct Grid");
            }

            float kw = ResolveDisplayPowerKw(emitterItem, state);
            int kwInt = (int)Math.Round(kw);
            if (kwInt != _periscopeCacheKwInt)
            {
                _periscopeCacheKwInt = kwInt;
                string kwUnit = GetLoc("kilowatt", "kW");
                _periscopeCacheKwText = $"{kwInt.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
            }

            string hintText = GetLoc("shield.periscope.hint", "LMB: Toggle Shield · Hold: Overcharge");

            // Dynamic resolution-safe panel sizing anchored bottom-center (~24% viewport width, 280..420 px at 1x scale)
            int padX = Math.Max(10, GUI.IntScale(12f));
            int padY = Math.Max(8, GUI.IntScale(8f));
            int rowGap = Math.Max(4, GUI.IntScale(5f));
            int badgePadX = Math.Max(6, GUI.IntScale(6f));
            int badgePadY = Math.Max(2, GUI.IntScale(2f));

            Vector2 hintSz = smallFont.MeasureString(hintText);
            int minHintW = (int)MathF.Ceiling(hintSz.X) + padX * 2 + 8;
            int maxScreenW = Math.Max(280, GameMain.GraphicsWidth - 32);
            int minPanelW = Math.Min(Math.Max(280, minHintW), maxScreenW);
            int maxPanelW = Math.Min(Math.Max(420, minHintW), maxScreenW);
            int panelW = Math.Clamp((int)(GameMain.GraphicsWidth * 0.24f), minPanelW, Math.Max(minPanelW, maxPanelW));
            int innerW = panelW - padX * 2;

            float smallLineH = MathF.Ceiling(smallFont.MeasureString("Ag").Y);
            float titleLineH = MathF.Ceiling(titleFont.MeasureString("Ag").Y);
            int badgeH = (int)MathF.Ceiling(smallLineH) + badgePadY * 2;
            int row1H = Math.Max((int)MathF.Ceiling(titleLineH), badgeH);
            int barH = Math.Max((int)MathF.Ceiling(smallLineH) + 6, Math.Max(18, GUI.IntScale(20f)));
            int row3H = (int)MathF.Ceiling(smallLineH) + 2;
            int row4H = (int)MathF.Ceiling(smallLineH);

            int panelH = padY * 2 + row1H + barH + row3H + row4H + rowGap * 3 + 2;
            int bottomMargin = Math.Max(18, GUI.IntScale(20f));
            int panelX = (GameMain.GraphicsWidth - panelW) / 2;
            int panelY = Math.Max(8, GameMain.GraphicsHeight - panelH - bottomMargin);
            var panelRect = new Rectangle(panelX, panelY, panelW, panelH);

            // Panel backdrop, border & top state accent stripe
            Color statusCol = _periscopeCacheStatusColor;
            Color borderCol = status switch
            {
                ShieldStatusKind.Overcharged => new Color(115, 228, 255, 210),
                ShieldStatusKind.Collapsed => UiRed * 0.85f,
                ShieldStatusKind.EmpDisrupted => UiViolet * 0.85f,
                ShieldStatusKind.LowVoltage => UiOrange * 0.85f,
                _ => new Color(95, 145, 165, 185)
            };

            DrawHudFilledRect(sb, panelRect, new Color(10, 16, 22, 215));
            DrawHudBorder(sb, panelRect, borderCol, 1);
            DrawHudFilledRect(sb, new Rectangle(panelRect.X + 1, panelRect.Y + 1, panelRect.Width - 2, 2), statusCol * 0.85f);

            int innerLeft = panelRect.X + padX;
            int innerRight = panelRect.Right - padX;
            int y = panelRect.Y + padY + 2;

            // Row 1: Emitter Name (left) + Color-Coded Status Badge Pill (right)
            Vector2 badgeTextSz = smallFont.MeasureString(_periscopeCacheStatusText);
            int badgeW = (int)MathF.Ceiling(badgeTextSz.X) + badgePadX * 2;
            var badgeRect = new Rectangle(innerRight - badgeW, y + (row1H - badgeH) / 2, badgeW, badgeH);
            DrawHudFilledRect(sb, badgeRect, statusCol * 0.16f);
            DrawHudBorder(sb, badgeRect, statusCol * 0.65f, 1);
            GUI.DrawString(
                sb,
                new Vector2(badgeRect.X + badgePadX, badgeRect.Y + (badgeRect.Height - badgeTextSz.Y) * 0.5f),
                _periscopeCacheStatusText,
                statusCol,
                font: smallFont);

            int availNameW = Math.Max(40, innerW - badgeW - 10);
            string rawName = emitterItem.Name ?? state.ShieldDef.Identifier;
            if (!string.Equals(rawName, _periscopeCacheRawName, StringComparison.Ordinal) ||
                availNameW != _periscopeCacheNameAvailW)
            {
                _periscopeCacheRawName = rawName;
                _periscopeCacheNameAvailW = availNameW;
                if (titleFont.MeasureString(rawName).X <= availNameW)
                {
                    _periscopeCacheNameFontTier = 0;
                    _periscopeCacheNameText = rawName;
                }
                else if (bodyFont.MeasureString(rawName).X <= availNameW)
                {
                    _periscopeCacheNameFontTier = 1;
                    _periscopeCacheNameText = rawName;
                }
                else
                {
                    _periscopeCacheNameFontTier = 2;
                    _periscopeCacheNameText = TruncateToFitFont(smallFont, rawName, availNameW);
                }
            }

            GUIFont resolvedNameFont = _periscopeCacheNameFontTier switch
            {
                0 => titleFont,
                1 => bodyFont,
                _ => smallFont
            };
            Vector2 nameSz = resolvedNameFont.MeasureString(_periscopeCacheNameText);
            GUI.DrawString(
                sb,
                new Vector2(innerLeft, y + (row1H - nameSz.Y) * 0.5f),
                _periscopeCacheNameText,
                UiTextBright,
                font: resolvedNameFont);

            y += row1H + rowGap;

            // Row 2: Shield Integrity Progress Bar + centered CurrentHp / MaxHp (pct%)
            var barRect = new Rectangle(innerLeft, y, innerW, barH);
            DrawHudFilledRect(sb, barRect, new Color(8, 13, 18, 230));
            DrawHudBorder(sb, barRect, new Color(85, 118, 136, 165), 1);

            Color barColor = status == ShieldStatusKind.Overcharged
                ? new Color(110, 232, 255, 255)
                : GetIntegrityBarColor(state, status);
            int fillW = (int)MathF.Round((barRect.Width - 2) * pct);
            if (fillW > 0)
            {
                DrawHudFilledRect(sb, new Rectangle(barRect.X + 1, barRect.Y + 1, fillW, barRect.Height - 2), barColor * 0.80f);
                DrawHudFilledRect(sb, new Rectangle(barRect.X + 1, barRect.Y + 1, fillW, Math.Min(2, barRect.Height - 2)), Color.White * 0.18f);
            }

            Vector2 hpSz = smallFont.MeasureString(_periscopeCacheHpText);
            var hpPos = new Vector2(
                barRect.X + (barRect.Width - hpSz.X) * 0.5f,
                barRect.Y + (barRect.Height - hpSz.Y) * 0.5f);
            GUI.DrawString(sb, hpPos + Vector2.One, _periscopeCacheHpText, Color.Black * 0.85f, font: smallFont);
            GUI.DrawString(sb, hpPos, _periscopeCacheHpText, UiTextBright, font: smallFont);

            y += barH + rowGap;

            // Row 3: Telemetry Strip — Capacitor Loader (left) | Live kW (center) | Bearing + STOP (right)
            Color capCol = capInt < 0 ? UiMutedWarm : (capInt < 20 ? UiOrange : UiGreen);
            Vector2 capSz = smallFont.MeasureString(_periscopeCacheCapText);
            float row3TextY = y + (row3H - capSz.Y) * 0.5f;
            GUI.DrawString(sb, new Vector2(innerLeft, row3TextY), _periscopeCacheCapText, capCol, font: smallFont);

            Color bearingCol = cursorClamped ? UiOrange : (state.IsEnabled ? UiBlue : UiMutedWarm);
            Vector2 bearingSz = smallFont.MeasureString(_periscopeCacheBearingText);
            float rightStart = innerRight - bearingSz.X;
            GUI.DrawString(sb, new Vector2(rightStart, row3TextY), _periscopeCacheBearingText, bearingCol, font: smallFont);

            float leftEnd = innerLeft + capSz.X;
            Vector2 kwSz = smallFont.MeasureString(_periscopeCacheKwText);
            float gapW = rightStart - leftEnd;
            if (gapW >= kwSz.X + 8f)
            {
                float kwX = panelRect.Center.X - kwSz.X * 0.5f;
                if (kwX < leftEnd + 4f || kwX + kwSz.X > rightStart - 4f)
                {
                    kwX = leftEnd + (gapW - kwSz.X) * 0.5f;
                }
                Color kwCol = kw > 1f ? UiTextBright : UiMutedWarm;
                GUI.DrawString(sb, new Vector2(kwX, row3TextY), _periscopeCacheKwText, kwCol, font: smallFont);
            }

            y += row3H + rowGap;

            // Row 4: Dim Control Hint
            GUI.DrawString(
                sb,
                new Vector2(panelRect.Center.X - hintSz.X * 0.5f, y),
                hintText,
                UiMutedWarm * 0.88f,
                font: smallFont);
        }

        private static string FormatPeriscopeStatusBadge(
            ShieldStatusKind status,
            int lockoutTenths,
            bool showTimers,
            out Color color)
        {
            switch (status)
            {
                case ShieldStatusKind.Online:
                    color = UiGreen;
                    return GetLoc("shield.ui.status.online", "Online").ToUpperInvariant();
                case ShieldStatusKind.Recharging:
                    color = UiBlue;
                    return GetLoc("shield.ui.status.recharging", "Recharging").ToUpperInvariant();
                case ShieldStatusKind.Overcharged:
                    color = new Color(115, 236, 255, 255);
                    return GetLoc("shield.ui.status.overcharged", "Overcharged").ToUpperInvariant();
                case ShieldStatusKind.LowVoltage:
                    color = UiOrange;
                    return GetLoc("shield.ui.status.lowvoltage", "Low Voltage").ToUpperInvariant();
                case ShieldStatusKind.Collapsed:
                {
                    color = UiRed;
                    string lbl = GetLoc("shield.ui.status.collapsed", "Collapsed").ToUpperInvariant();
                    return (showTimers && lockoutTenths > 0)
                        ? $"{lbl} {(lockoutTenths / 10f).ToString("F1", CultureInfo.InvariantCulture)}s"
                        : lbl;
                }
                case ShieldStatusKind.EmpDisrupted:
                {
                    color = UiViolet;
                    string lbl = GetLoc("shield.ui.status.empdisrupted", "EMP Disrupted").ToUpperInvariant();
                    return (showTimers && lockoutTenths > 0)
                        ? $"{lbl} {(lockoutTenths / 10f).ToString("F1", CultureInfo.InvariantCulture)}s"
                        : lbl;
                }
                default:
                    color = UiMutedWarm;
                    return GetLoc("shield.ui.status.off", "Off").ToUpperInvariant();
            }
        }

        private static string TruncateToFitFont(GUIFont font, string text, float maxWidth)
        {
            if (string.IsNullOrEmpty(text) || font.MeasureString(text).X <= maxWidth)
            {
                return text;
            }

            const string ellipsis = "…";
            int lo = 1;
            int hi = text.Length - 1;
            int best = 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                string candidate = text.Substring(0, mid).TrimEnd() + ellipsis;
                if (font.MeasureString(candidate).X <= maxWidth)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return text.Substring(0, best).TrimEnd() + ellipsis;
        }

        private static void DrawHudFilledRect(SpriteBatch sb, Rectangle rect, Color color)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || rect.Width <= 0 || rect.Height <= 0) { return; }
            sb.Draw(tex, rect, color);
        }

        private static void DrawHudBorder(SpriteBatch sb, Rectangle rect, Color color, int thickness = 1)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || rect.Width <= 0 || rect.Height <= 0 || thickness <= 0) { return; }
            int t = Math.Min(thickness, Math.Min(rect.Width, rect.Height));
            sb.Draw(tex, new Rectangle(rect.X, rect.Y, rect.Width, t), color);
            sb.Draw(tex, new Rectangle(rect.X, rect.Bottom - t, rect.Width, t), color);
            sb.Draw(tex, new Rectangle(rect.X, rect.Y + t, t, Math.Max(0, rect.Height - t * 2)), color);
            sb.Draw(tex, new Rectangle(rect.Right - t, rect.Y + t, t, Math.Max(0, rect.Height - t * 2)), color);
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
                    return def.PhaseDischargeRadiusPx > 0f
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

                    // Offset Right prosthetic strip beside Left prosthetic strip when both arms are installed
                    if (panel.Archetype == PanelArchetype.PersonalDirectional &&
                        __instance.GuiFrame.RectTransform != null &&
                        panel.Item.Prefab != null &&
                        panel.Item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdAegisProsthetic, StringComparison.OrdinalIgnoreCase))
                    {
                        UpdateProstheticHudOffset(panel.Item, __instance.GuiFrame);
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
                if (!SubmarineShieldManager.IsConsoleManagedShield(st.ShieldDef)) { continue; }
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
            panel.CacheFleetRetrofits = int.MinValue;
            panel.CacheUpgradeLevelKey = int.MinValue;
            panel.CacheUpgradeTipMaxHpInt = int.MinValue;
            panel.CacheUpgradeTipRechTenths = int.MinValue;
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
            panel.SelectedUnitIsFixedBarrier = false;
            panel.FixedBarrierBearingDeg = 0f;
            panel.AimLockUntil = 0.0;
            panel.SliderLockUntil = 0.0;
            panel.PowerLockUntil = 0.0;
            panel.FocusLockUntil = 0.0;
            panel.OverchargeLockUntil = 0.0;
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
            int enabledCount = 0;
            int coreCount = 0;
            int retrofitCount = 0;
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
                if (st.IsEnabled) { enabledCount++; }

                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { retrofitCount++; }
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
                    if (!foundAimAngle && st.FocusMode)
                    {
                        firstAimAngle = st.FacingAngleDeg;
                        foundAimAngle = true;
                    }
                }
                if (st.ShieldDef.SupportsOvercharge)
                {
                    hasOverchargeCapable = true;
                    if (st.OverchargeMode) { anyOvercharge = true; }
                }

                rateSum += Math.Clamp(st.RechargeRatePct, 0.1f, 1.0f);
                rateCount++;

                totalHp += st.CurrentHp;
                totalMaxHp += st.MaxHp;
                totalKw += ResolveDisplayPowerKw(st.Item, st);

                if (st.LinkedCapacitorChargePct >= 0f)
                {
                    capSum += st.LinkedCapacitorChargePct;
                    capCount++;
                }
            }

            bool masterOn = enabledCount > 0;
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

            if (coreCount != panel.CacheFleetCores || retrofitCount != panel.CacheFleetRetrofits)
            {
                panel.CacheFleetCores = coreCount;
                panel.CacheFleetRetrofits = retrofitCount;
                string fleetStr = totalCount > 0
                    ? GetLocWithVars(
                        "shield.ui.fleetsummary",
                        "[cores]", coreCount.ToString(CultureInfo.InvariantCulture),
                        "[retrofits]", retrofitCount.ToString(CultureInfo.InvariantCulture),
                        $"{coreCount}C · {retrofitCount}R")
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
            float displayRate = SyncRechargeSliderVisual(panel, avgRate, now, out bool sliderDragging, dimmed: rateCount == 0);
            UpdateConsoleUpgradeTooltips(
                panel,
                unitState: null,
                allTargets: validTargets,
                effectiveMaxHpInt: maxHpInt,
                displayRechargeRate: displayRate,
                isSliderDragging: sliderDragging);
        }

        private static void RefreshConsoleSelectedUnit(DiegeticPanel panel, ShieldRuntimeState unit, double now)
        {
            var cat = unit.ShieldDef.Category;
            bool isFixedBarrier = cat == ShieldCategory.SubmarineDirectional;
            bool isHeavyCore = cat == ShieldCategory.SubmarinePhaseEmp;
            bool isBaseCore = cat == ShieldCategory.Submarine360;

            float unitMountCenterDeg = 90f;
            float unitEffectiveArcDeg = unit.ShieldDef.ArcWidthDegrees;
            if (isFixedBarrier)
            {
                SubmarineShieldManager.GetTurretMountLimits(
                    unit,
                    out unitMountCenterDeg,
                    out _,
                    out unitEffectiveArcDeg,
                    out _);
            }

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

            // Right Telemetry: Archetype-specific key metric (Heavy Core / Base Core / Fixed EVA Retrofit)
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
            else
            {
                SetDynamicCaptionIfChanged(
                    panel.RightTelemetryCaptionText,
                    ref panel.CacheRightTelemetryCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                string fixedBarrierLabel = GetLoc("shield.ui.fixedbarrier", "Fixed Barrier");
                SetTextIfChanged(panel.CapValueText, ref panel.CacheCap, fixedBarrierLabel, unit.IsEnabled ? UiBlue : UiMutedWarm);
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

            // Switches: Left adapts between Focus Mode (30°) on Cores and latched Fixed Barrier on EVA Retrofits
            string leftCaption = isFixedBarrier
                ? GetLoc("shield.ui.fixedbarrier", "Fixed Barrier")
                : GetLoc("shield.ui.focusmode", "Focus Mode (30°)");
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

            // Bottom-Left Tile: Bearing
            if (isFixedBarrier)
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
                if (deg != panel.CacheAimDeg || panel.CacheAim == "--")
                {
                    panel.CacheAimDeg = deg;
                    SetTextIfChanged(panel.AimValueText, ref panel.CacheAim, $"{deg:D3}°", UiBlue);
                }
                else if (panel.AimValueText != null && panel.AimValueText.TextColor != UiBlue)
                {
                    panel.AimValueText.TextColor = UiBlue;
                }
            }

            // Bottom-Right Tile: Mode / Special Telemetry (Crush Buffer on Heavy Core, Mode/Arc on others)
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
            else if (isFixedBarrier)
            {
                SetDynamicCaptionIfChanged(
                    panel.ModeCaptionText,
                    ref panel.CacheModeCaption,
                    GetLoc("shield.ui.mode", "Mode"),
                    panel.TileCaptionBaseScale);

                int arcDeg = (int)Math.Round(Math.Clamp(unitEffectiveArcDeg, 1f, 360f));
                string badge = unit.OverchargeMode
                    ? GetLoc("shield.ui.overcharge", "Overcharge")
                    : $"{arcDeg}° Fixed";
                SetTextIfChanged(panel.ExtraBadgeText, ref panel.CacheExtra, badge, unit.OverchargeMode ? UiTextBright : UiBlue);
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
            if (panel.RechargeSlider != null) { panel.RechargeSlider.Enabled = true; }
            float displayRate = SyncRechargeSliderVisual(panel, unit.RechargeRatePct, now, out bool sliderDragging, dimmed: false);
            UpdateConsoleUpgradeTooltips(
                panel,
                unitState: unit,
                allTargets: null,
                effectiveMaxHpInt: maxHpInt,
                displayRechargeRate: displayRate,
                isSliderDragging: sliderDragging);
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
                float recMult = ShieldMath.ComputeRechargeRateMultiplier(recLvl, ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel);
                int recPct = (int)Math.Round((recMult - 1f) * 100f);
                AppendPart(sb, ref first, $"Shield Recharge Lv.{recLvl} (+{recPct}%)");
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

        private static float ComputeEffectiveRechargeHpPerSec(
            ShieldRuntimeState? unitState,
            IReadOnlyList<ShieldRuntimeState>? allTargets,
            float displayRechargeRate,
            bool isSliderDragging)
        {
            float bonusPerLevel = ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel;
            float clampedSlider = Math.Clamp(displayRechargeRate, 0.10f, 1.0f);

            if (unitState?.ShieldDef != null)
            {
                int recLvl = unitState.Item != null && !unitState.Item.Removed
                    ? SubmarineShieldManager.GetUpgradeLevel(unitState.Item, ShieldDefinitions.UpgradeIdRecharge)
                    : 0;
                return unitState.ShieldDef.RechargeRate
                    * ShieldMath.ComputeRechargeRateMultiplier(recLvl, bonusPerLevel)
                    * clampedSlider;
            }

            if (allTargets == null || allTargets.Count == 0) { return 0f; }

            float totalHpPerSec = 0f;
            for (int i = 0; i < allTargets.Count; i++)
            {
                var st = allTargets[i];
                if (st?.Item == null || st.Item.Removed || st.ShieldDef == null) { continue; }
                int recLvl = SubmarineShieldManager.GetUpgradeLevel(st.Item, ShieldDefinitions.UpgradeIdRecharge);
                float unitSlider = isSliderDragging ? clampedSlider : Math.Clamp(st.RechargeRatePct, 0.10f, 1.0f);
                totalHpPerSec += st.ShieldDef.RechargeRate
                    * ShieldMath.ComputeRechargeRateMultiplier(recLvl, bonusPerLevel)
                    * unitSlider;
            }
            return totalHpPerSec;
        }

        private static void UpdateConsoleUpgradeTooltips(
            DiegeticPanel panel,
            ShieldRuntimeState? unitState,
            IReadOnlyList<ShieldRuntimeState>? allTargets,
            int effectiveMaxHpInt,
            float displayRechargeRate,
            bool isSliderDragging)
        {
            Item? unitItem = unitState?.Item;
            ReadConsoleUpgradeLevels(unitItem, allTargets, out int capLvl, out int effLvl, out int recLvl, out int rebLvl, out int hardLvl);

            float effRechHpPerSec = ComputeEffectiveRechargeHpPerSec(unitState, allTargets, displayRechargeRate, isSliderDragging);
            int effRechTenths = (int)Math.Round(Math.Max(0f, effRechHpPerSec) * 10f);

            bool isGrid = unitItem == null;
            int levelKey = ((isGrid ? 1 : 0) << 20)
                | (Math.Clamp(capLvl, 0, 15) << 16)
                | (Math.Clamp(effLvl, 0, 15) << 12)
                | (Math.Clamp(recLvl, 0, 15) << 8)
                | (Math.Clamp(rebLvl, 0, 15) << 4)
                | Math.Clamp(hardLvl, 0, 15);

            if (levelKey == panel.CacheUpgradeLevelKey &&
                effectiveMaxHpInt == panel.CacheUpgradeTipMaxHpInt &&
                effRechTenths == panel.CacheUpgradeTipRechTenths)
            {
                return;
            }
            panel.CacheUpgradeLevelKey = levelKey;
            panel.CacheUpgradeTipMaxHpInt = effectiveMaxHpInt;
            panel.CacheUpgradeTipRechTenths = effRechTenths;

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

            // 4) Recharge Rate Slider (track + thumb): Live HP/s + Shield Recharge (+X%) & Reboot (-X% Delay)
            string rechargeLbl = GetLoc("rechargerate", "Recharge rate");
            string ratePrefix = effRechTenths > 0
                ? $"{(effRechTenths / 10f).ToString("F1", CultureInfo.InvariantCulture)} HP/s"
                : "--";
            string rechargeTip;
            if (recLvl > 0 || rebLvl > 0)
            {
                var rsb = new StringBuilder(112);
                rsb.Append(rechargeLbl).Append(": ").Append(ratePrefix).Append(" · ");
                if (recLvl > 0)
                {
                    float recMult = ShieldMath.ComputeRechargeRateMultiplier(recLvl, ShieldDefinitions.GlobalRules.UpgradeRechargeBonusPerLevel);
                    int recPct = (int)Math.Round((recMult - 1f) * 100f);
                    rsb.Append($"Shield Recharge Lv.{recLvl} (+{recPct}%)");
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
                rechargeTip = $"{rechargeLbl}: {ratePrefix} · {noneStr}";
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
                    Character? controlled = Character.Controlled;
                    bool aiming = controlled != null
                        ? ShieldControlDispatcher.IsCharacterAiming(controlled)
                        : state.IsAimProjecting;
                    bool isAnchored = state.ShieldDef.ImmobilizeWhileProjecting &&
                                      state.IsOperational &&
                                      (!state.ShieldDef.AutoActivateOnAim || aiming);
                    string dirStatus = statusShort;
                    Color dirCol = statusCol;
                    if (isAnchored)
                    {
                        dirStatus = GetLoc("shield.ui.status.anchored", "Anchored");
                        dirCol = UiOrange;
                    }
                    else if (state.ShieldDef.AutoActivateOnAim &&
                             status == ShieldStatusKind.Online &&
                             !aiming)
                    {
                        dirStatus = state.ShieldDef.ImmobilizeWhileProjecting
                            ? GetLoc("shield.ui.holdrmb.anchor", "Hold RMB: Anchor Shield")
                            : GetLoc("shield.ui.holdrmb", "Hold RMB to aim");
                        dirCol = UiTextNormal;
                    }
                    int combinedKey = ((int)status << 13) | ((isAnchored ? 1 : 0) << 12) | ((aiming ? 1 : 0) << 11) | (cellInt + 2);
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
                    float baseWearableDepth = GetItemBaseWearablePressureProtection(panel.Item);
                    if (state.ShieldDef.EmergencyPressureProtectionMeters > 0f && baseWearableDepth > 0f)
                    {
                        bool sealActive = state.IsOperational;
                        int depthInt = sealActive
                            ? (int)Math.Round(state.ShieldDef.EmergencyPressureProtectionMeters)
                            : (int)Math.Round(baseWearableDepth);
                        Color depthCol = sealActive
                            ? (cellInt >= 0 && cellInt < 15 ? UiOrange : UiBlue)
                            : UiOrange;
                        int packedCell = sealActive ? (cellInt + 2) : 0;
                        int combinedKey = (((int)status & 0x0F) << 22)
                            | ((sealActive ? 1 : 0) << 21)
                            | ((depthInt & 0x3FFF) << 7)
                            | (packedCell & 0x7F);
                        if (combinedKey != panel.CacheCellPct)
                        {
                            panel.CacheCellPct = combinedKey;
                            if (sealActive)
                            {
                                string sealStr = string.Format(
                                    CultureInfo.InvariantCulture,
                                    GetLoc("shield.ui.pressure.seal", "{0}m Seal"),
                                    depthInt);
                                string lblBattery = GetLoc("shield.ui.cell", "Battery");
                                string cellStr = cellInt >= 0 ? $"{lblBattery} {cellInt}%" : $"{lblBattery} --";
                                SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, $"{sealStr} | {cellStr}", depthCol);
                            }
                            else
                            {
                                string hullStr = string.Format(
                                    CultureInfo.InvariantCulture,
                                    GetLoc("shield.ui.pressure.hull", "{0}m Hull!"),
                                    depthInt);
                                SetTextIfChanged(panel.StatusValueText, ref panel.CacheStatus, $"{statusShort} | {hullStr}", depthCol);
                            }
                        }
                        else if (panel.StatusValueText != null && panel.StatusValueText.TextColor != depthCol)
                        {
                            panel.StatusValueText.TextColor = depthCol;
                        }
                    }
                    else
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

        // ---- Interactive Click / Drag Bearing Aiming on Submarine Diagram (0..360° Focus Mode) ----

        private static bool CanAimDiagram(DiegeticPanel panel)
        {
            if (panel.Archetype != PanelArchetype.SubConsole) { return false; }
            if (panel.SelectedTargetItemId == 0) { return true; }

            CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
            var selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out _);
            if (selected == null) { return true; }

            return selected.ShieldDef.SupportsFocusMode;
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

            Vector2 aimOrigin = panel.DiagramCenterUi != Vector2.Zero
                ? panel.DiagramCenterUi
                : comp.Rect.Center.ToVector2();

            Vector2 mousePos = PlayerInput.MousePosition;

            if (!panel.IsDraggingAim)
            {
                if (PlayerInput.PrimaryMouseButtonDown() &&
                    GUI.MouseOn == comp &&
                    comp.Rect.Contains(mousePos))
                {
                    panel.IsDraggingAim = true;
                    panel.LastSentAimDeg = float.NaN;
                    ApplyDiagramAimFromMouse(panel, aimOrigin, mousePos, isDragEnd: false);
                }
            }
            else
            {
                if (PlayerInput.PrimaryMouseButtonHeld())
                {
                    ApplyDiagramAimFromMouse(panel, aimOrigin, mousePos, isDragEnd: false);
                }
                else
                {
                    ApplyDiagramAimFromMouse(panel, aimOrigin, mousePos, isDragEnd: true);
                    panel.IsDraggingAim = false;
                }
            }
        }

        private static void ApplyDiagramAimFromMouse(
            DiegeticPanel panel,
            Vector2 aimOrigin,
            Vector2 mousePos,
            bool isDragEnd)
        {
            Vector2 delta = mousePos - aimOrigin;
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
                isDragEnd: isDragEnd,
                targetItemId: panel.SelectedTargetItemId);
        }

        // ---- Live Scissored MiniMap Tactical Overlay Drawing ----

        private readonly struct UiCoreEnvelope
        {
            public readonly Vector2 CenterUi;
            public readonly float UiRx;
            public readonly float UiRy;
            public readonly bool HasRoundedEnv;
            public readonly ShieldMath.SubmarineEnvelope WorldEnv;
            public readonly float EnvScaleX;
            public readonly float EnvScaleY;

            public UiCoreEnvelope(
                Vector2 centerUi,
                float uiRx,
                float uiRy,
                bool hasRoundedEnv,
                ShieldMath.SubmarineEnvelope worldEnv,
                float envScaleX,
                float envScaleY)
            {
                CenterUi = centerUi;
                UiRx = uiRx;
                UiRy = uiRy;
                HasRoundedEnv = hasRoundedEnv;
                WorldEnv = worldEnv;
                EnvScaleX = envScaleX;
                EnvScaleY = envScaleY;
            }
        }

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
            float uiScaleX = parentUiRect.Width / Math.Max(1f, worldBorders.Width);
            float uiScaleY = parentUiRect.Height / Math.Max(1f, worldBorders.Height);

            Vector2 envCenterUi;
            float uiRx;
            float uiRy;
            float envScaleX = uiScaleX;
            float envScaleY = uiScaleY;
            bool hasRoundedEnv = ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out ShieldMath.SubmarineEnvelope worldEnv);
            if (hasRoundedEnv)
            {
                RectangleF envWorldRect = new RectangleF(
                    worldEnv.Center.X - worldEnv.HalfW,
                    worldEnv.Center.Y + worldEnv.HalfH,
                    worldEnv.HalfW * 2f,
                    worldEnv.HalfH * 2f);
                RectangleF envUiRect = MiniMap.ScaleRectToUI(envWorldRect, parentUiRect, worldBorders);
                envCenterUi = parentUiRect.Location + envUiRect.Center;
                uiRx = Math.Max(18f, envUiRect.Width * 0.5f);
                uiRy = Math.Max(14f, envUiRect.Height * 0.5f);
                if (worldEnv.HalfW > 1f) { envScaleX = uiRx / worldEnv.HalfW; }
                if (worldEnv.HalfH > 1f) { envScaleY = uiRy / worldEnv.HalfH; }
            }
            else
            {
                envCenterUi = parentUiRect.Center;
                uiRx = Math.Max(18f, parentUiRect.Width * 0.52f);
                uiRy = Math.Max(14f, parentUiRect.Height * 0.52f);
            }

            var coreEnv = new UiCoreEnvelope(envCenterUi, uiRx, uiRy, hasRoundedEnv, worldEnv, envScaleX, envScaleY);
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

                DrawDiagramGridCrosshair(sb, clipRect, envCenterUi);
                DrawConsoleFleetOverlay(panel, sb, sub, parentUiRect, worldBorders, in coreEnv, uiScaleX, uiScaleY, now, clipRect);
                DrawDiagramCaptions(panel, sb, clipRect);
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
            in UiCoreEnvelope coreEnv,
            float uiScaleX,
            float uiScaleY,
            double now,
            Rectangle clipRect)
        {
            Vector2 envCenterUi = coreEnv.CenterUi;

            CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
            int drawnCount = ValidTargetScratch.Count;

            float uiAvgScale = (uiScaleX + uiScaleY) * 0.5f;
            float maxClipR = Math.Max(clipRect.Width, clipRect.Height) * 1.5f;
            ushort selectedId = panel.SelectedTargetItemId;
            ShieldRuntimeState? selectedState = null;
            bool isAimPreviewActive = panel.IsDraggingAim || now < panel.AimLockUntil;
            float? dragAngle = isAimPreviewActive
                ? panel.LocalAimAngleDeg
                : (float?)null;

            // Pass 1: Draw Console-managed 360° Hull Cores and Fixed EVA Retrofits
            // (dim non-selected units when focusing a single target)
            for (int i = 0; i < drawnCount; i++)
            {
                var st = ValidTargetScratch[i];
                bool isSelected = selectedId != 0 && st.Item.ID == selectedId;
                if (isSelected) { selectedState = st; }
                float alphaScale = (selectedId == 0 || isSelected) ? 1.0f : 0.28f;
                float? unitAngleOverride = (selectedId == 0 || isSelected) ? dragAngle : null;

                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    if (st.Item == null || st.Item.Removed) { continue; }
                    Vector2 pinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                    SubmarineShieldManager.GetTurretMountLimits(
                        st,
                        out float mountCenterDeg,
                        out _,
                        out float effectiveArcDeg,
                        out float localRadiusPx);

                    float localRxUi = Math.Clamp(localRadiusPx * uiScaleX, 14f, maxClipR);
                    float localRyUi = Math.Clamp(localRadiusPx * uiScaleY, 14f, maxClipR);

                    DrawDirectionalOverlayOnDiagram(
                        sb,
                        st,
                        pinUi,
                        localRxUi,
                        localRyUi,
                        ShieldMath.NormalizeAngleDeg(mountCenterDeg),
                        effectiveArcDeg,
                        now,
                        alphaScale,
                        highlightPin: isSelected);
                    DrawRecentHitTick(sb, st, pinUi, localRxUi, localRyUi, now, alphaScale);
                }
                else
                {
                    DrawCoreOverlayOnDiagram(sb, st, in coreEnv, now, unitAngleOverride, alphaScale);
                    if (isSelected && st.Item != null && !st.Item.Removed)
                    {
                        Vector2 corePin = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                        DrawSelectedUnitReticle(sb, corePin, now);
                    }
                    DrawCoreRecentHitTick(sb, st, in coreEnv, now, alphaScale);
                }
            }

            // Pass 2 (Option M1): Faint read-only passive overlays for active non-console shields on this submarine
            // (Periscope-operated Bastion Turret Emitters and locally switched Hardlight Breach-Seal Projectors)
            float passiveTurretAlpha = selectedId == 0 ? 0.40f : 0.24f;
            var allSubShields = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < allSubShields.Count; i++)
            {
                var st = allSubShields[i];
                if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (SubmarineShieldManager.IsConsoleManagedShield(st.ShieldDef)) { continue; }
                if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional || !st.ShieldDef.SupportsSteering) { continue; }
                if (!st.IsEnabled || IsDetachedAttachable(st.Item)) { continue; }

                Vector2 pinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                SubmarineShieldManager.GetTurretMountLimits(
                    st,
                    out _,
                    out _,
                    out float effectiveArcDeg,
                    out float localRadiusPx);

                float localRxUi = Math.Clamp(localRadiusPx * uiScaleX, 14f, maxClipR);
                float localRyUi = Math.Clamp(localRadiusPx * uiScaleY, 14f, maxClipR);

                DrawDirectionalOverlayOnDiagram(
                    sb,
                    st,
                    pinUi,
                    localRxUi,
                    localRyUi,
                    ShieldMath.NormalizeAngleDeg(st.FacingAngleDeg),
                    effectiveArcDeg,
                    now,
                    alphaScale: passiveTurretAlpha,
                    highlightPin: false);
                DrawRecentHitTick(sb, st, pinUi, localRxUi, localRyUi, now, alphaScale: passiveTurretAlpha);
            }

            PassiveBreachSealScratch.Clear();
            float passiveSealAlpha = selectedId == 0 ? 0.45f : 0.26f;
            var allBreachSeals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < allBreachSeals.Count; i++)
            {
                var st = allBreachSeals[i];
                if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (!st.IsEnabled || IsDetachedAttachable(st.Item)) { continue; }

                PassiveBreachSealScratch.Add(st);
                DrawBreachSealCoverageRingOnDiagram(
                    sb,
                    st,
                    parentUiRect,
                    worldBorders,
                    uiAvgScale,
                    alphaScale: passiveSealAlpha,
                    highlightPin: false);
            }

            if (PassiveBreachSealScratch.Count > 0)
            {
                DrawConsoleBreachGapMarkers(
                    sb,
                    sub,
                    PassiveBreachSealScratch,
                    parentUiRect,
                    worldBorders,
                    now,
                    alphaScale: selectedId == 0 ? 0.65f : 0.40f);
                PassiveBreachSealScratch.Clear();
            }

            if (drawnCount == 0)
            {
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nosubshields", "No shields connected"), UiMutedWarm);
                return;
            }

            // Show live dashed aim vector around hull center when dragging OR when a focused Core is selected
            if (isAimPreviewActive && (selectedState == null || selectedState.ShieldDef.SupportsFocusMode))
            {
                SampleCoreContourUi(in coreEnv, panel.LocalAimAngleDeg, out Vector2 aimSurfUi, out _);
                float aimR = Vector2.Distance(envCenterUi, aimSurfUi) + 12f;
                DrawDashedAimVector(sb, envCenterUi, panel.LocalAimAngleDeg, aimR, UiBlue * 0.90f);
            }
            else if (selectedState != null && selectedState.ShieldDef.SupportsFocusMode && selectedState.FocusMode)
            {
                float aimDeg = selectedState.FacingAngleDeg;
                SampleCoreContourUi(in coreEnv, aimDeg, out Vector2 aimSurfUi, out _);
                float aimR = Vector2.Distance(envCenterUi, aimSurfUi) + 10f;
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
            in UiCoreEnvelope coreEnv,
            double now,
            float? overrideAngleDeg,
            float alphaScale = 1.0f)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float baseAlpha);
            float alpha = baseAlpha * alphaScale;
            bool isFocused = state.FocusMode && state.ShieldDef.SupportsFocusMode;

            if (!state.IsEnabled)
            {
                DrawUiCoreContourOutline(sb, in coreEnv, 0f, UiMutedWarm * (0.25f * alphaScale), 1.2f, dashed: true);
                return;
            }

            if (isFocused)
            {
                // Faint 360° reference rounded-box shell showing flanks are exposed
                DrawUiCoreContourOutline(sb, in coreEnv, 0f, col * (alpha * 0.22f), 1.0f, dashed: true);

                float facingDeg = ShieldMath.NormalizeAngleDeg(overrideAngleDeg ?? state.FacingAngleDeg);
                float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);

                const float outerOffsetPx = 2.5f;
                const float innerDepthPx = 10.0f;

                DrawUiCoreArcBand(sb, in coreEnv, innerDepthPx, outerOffsetPx, facingDeg, arcDeg, 28, col * (alpha * 0.26f), 0.02f);
                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(2.5f, arcDeg * state.NormalizedCharge);
                    DrawUiCoreArcBand(sb, in coreEnv, innerDepthPx, outerOffsetPx, facingDeg, fillDeg, 28, col * (alpha * 0.86f), 0.015f);
                }

                DrawUiCoreArcOutline(sb, in coreEnv, outerOffsetPx, facingDeg, arcDeg, 28, UiTextBright * (alpha * 0.90f), 2.4f);
                DrawUiCoreSectorEndTicks(sb, in coreEnv, innerDepthPx + 2f, outerOffsetPx, outerOffsetPx + 4f, facingDeg, arcDeg, col * alpha);
            }
            else
            {
                if (!state.IsOperational)
                {
                    float blink = (0.22f + 0.30f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0))) * alphaScale;
                    DrawUiCoreContourOutline(sb, in coreEnv, 0f, col * blink, 2.0f, dashed: true);
                    return;
                }

                DrawUiCoreContourOutline(sb, in coreEnv, 2f, col * (alpha * 0.26f), 6.0f, dashed: false);
                DrawUiCoreContourOutline(sb, in coreEnv, 0f, col * (alpha * 0.88f), 2.2f, dashed: false);
            }
        }

        private static void DrawDirectionalOverlayOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 pinUi,
            float localRxUi,
            float localRyUi,
            float facingDeg,
            float effectiveArcDeg,
            double now,
            float alphaScale = 1.0f,
            bool highlightPin = false)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float baseAlpha);
            float alpha = baseAlpha * alphaScale;

            float outerRx = localRxUi;
            float outerRy = localRyUi;
            float bandDepth = Math.Clamp(Math.Min(outerRx, outerRy) * 0.22f, 5.5f, 11f);
            float innerRx = Math.Max(6f, outerRx - bandDepth);
            float innerRy = Math.Max(6f, outerRy - bandDepth);

            float normFacingDeg = ShieldMath.NormalizeAngleDeg(facingDeg);
            float arcDeg = Math.Clamp(effectiveArcDeg, 5f, 359f);

            if (!state.IsEnabled)
            {
                DrawUiEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, normFacingDeg, arcDeg, 24, UiMutedWarm * (0.18f * alphaScale), 0.025f);
                if (highlightPin)
                {
                    DrawUiEllipticalArcOutline(sb, pinUi, outerRx, outerRy, normFacingDeg, arcDeg, 24, UiTextBright * 0.50f, 1.5f);
                }
            }
            else
            {
                DrawUiEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, normFacingDeg, arcDeg, 24, col * (alpha * 0.25f), 0.022f);

                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(4f, arcDeg * state.NormalizedCharge);
                    DrawUiEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, normFacingDeg, fillDeg, 24, col * (alpha * 0.85f), 0.016f);
                }

                DrawUiEllipticalArcOutline(sb, pinUi, outerRx, outerRy, normFacingDeg, arcDeg, 24, (highlightPin ? UiTextBright : col) * (alpha * 0.92f), highlightPin ? 2.2f : 1.8f);
                DrawUiEllipticalSectorEndTicks(sb, pinUi, innerRx - 1.5f, innerRy - 1.5f, outerRx + 3.5f, outerRy + 3.5f, normFacingDeg, arcDeg, col * alpha);
            }

            // Emitter mount pin and optional selection reticle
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
            double now,
            float alphaScale = 1.0f)
        {
            var gaps = Gap.GapList;
            if (gaps == null) { return; }

            float pulse = 0.55f + 0.45f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
            float markerAlpha = pulse * alphaScale;

            var sealedGaps = SubmarineShieldManager.Instance?.SealedGaps;
            for (int i = 0; i < gaps.Count; i++)
            {
                var gap = gaps[i];
                if (gap == null || gap.Removed || gap.Submarine != sub) { continue; }
                if (gap.IsRoomToRoom || gap.ConnectedDoor != null || gap.IsHidden || gap.Open <= 0.05f) { continue; }

                // Single source of truth: only tint breaches green if actively assigned in SubmarineShieldManager.SealedGaps
                // (respects same-room scoping, radius, and per-projector breach caps; overflow/other-room breaches stay red).
                bool sealedByAny = sealedGaps != null && sealedGaps.ContainsKey(gap);

                Vector2 gapUi = parentUiRect.Location + MiniMap.ScaleRectToUI(gap, parentUiRect, worldBorders).Center;
                Color gapCol = sealedByAny ? UiGreen : UiRed;
                DrawGlowDot(sb, gapUi, 6.5f + pulse * 3f, gapCol * markerAlpha);
                float markerR = 6f + pulse * 4f;
                DrawUiEllipseOutline(sb, gapUi, markerR, markerR, 16, gapCol * (0.85f * markerAlpha), 1.6f, dashed: false);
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

        private static void DrawCoreRecentHitTick(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in UiCoreEnvelope coreEnv,
            double now,
            float alphaScale = 1.0f)
        {
            double age = now - state.LastHitTime;
            if (age < 0.0 || age > HitTickFadeDurationSec) { return; }

            float fade = 1f - (float)(age / HitTickFadeDurationSec);
            float alpha = fade * fade * alphaScale;
            float angleDeg = ShieldMath.NormalizeAngleDeg(state.LastImpactAngleDeg);
            SampleCoreContourUi(in coreEnv, angleDeg, out Vector2 surfUi, out Vector2 normUi);

            Vector2 pInner = surfUi - normUi * 6f;
            Vector2 pOuter = surfUi + normUi * 12f;
            GUI.DrawLine(sb, pInner, pOuter, UiRed * alpha, width: 3.0f);
            DrawGlowDot(sb, surfUi + normUi * 3f, 7f * (0.6f + 0.4f * fade), UiRed * alpha);
        }

        private static void DrawDiagramCaptions(DiegeticPanel panel, SpriteBatch sb, Rectangle clipRect)
        {
            var font = GUIStyle.SmallFont;
            if (font == null) { return; }

            int inset = Math.Max(10, GUI.IntScale(10f));

            if (CanAimDiagram(panel))
            {
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(panel.LocalAimAngleDeg))) % 360;
                string aimTxt = $"{GetLoc("shield.ui.bearing", "Bearing")}: {deg:D3}°";
                Vector2 aimSz = font.MeasureString(aimTxt);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - aimSz.Y - inset),
                    aimTxt,
                    UiTextNormal,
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

        private static void SampleCoreContourUi(
            in UiCoreEnvelope coreEnv,
            float worldBearingDeg,
            out Vector2 surfaceUi,
            out Vector2 outwardNormalUi)
        {
            if (coreEnv.HasRoundedEnv)
            {
                ShieldMath.SampleRoundedBoxAtBearing(in coreEnv.WorldEnv, worldBearingDeg, out Vector2 worldPt, out Vector2 worldNorm);
                surfaceUi = new Vector2(
                    coreEnv.CenterUi.X + (worldPt.X - coreEnv.WorldEnv.Center.X) * coreEnv.EnvScaleX,
                    coreEnv.CenterUi.Y - (worldPt.Y - coreEnv.WorldEnv.Center.Y) * coreEnv.EnvScaleY);
                Vector2 uiNorm = new Vector2(
                    worldNorm.X / Math.Max(1e-4f, coreEnv.EnvScaleX),
                    -worldNorm.Y / Math.Max(1e-4f, coreEnv.EnvScaleY));
                float nLen = uiNorm.Length();
                if (nLen > 1e-5f)
                {
                    outwardNormalUi = uiNorm / nLen;
                    return;
                }
            }

            surfaceUi = SampleUiEllipsePoint(coreEnv.CenterUi, coreEnv.UiRx, coreEnv.UiRy, worldBearingDeg);
            Vector2 rel = surfaceUi - coreEnv.CenterUi;
            float len = rel.Length();
            if (len > 1e-4f)
            {
                outwardNormalUi = rel / len;
            }
            else
            {
                float radDraw = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
                outwardNormalUi = new Vector2(MathF.Cos(radDraw), MathF.Sin(radDraw));
            }
        }

        private static void DrawUiCoreContourOutline(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float offsetPx,
            Color color,
            float thickness,
            bool dashed)
        {
            if (!coreEnv.HasRoundedEnv)
            {
                DrawUiEllipseOutline(
                    sb,
                    coreEnv.CenterUi,
                    Math.Max(6f, coreEnv.UiRx + offsetPx),
                    Math.Max(6f, coreEnv.UiRy + offsetPx),
                    44,
                    color,
                    thickness,
                    dashed);
                return;
            }

            float innerW = Math.Max(0f, coreEnv.WorldEnv.InnerHalfW * coreEnv.EnvScaleX);
            float innerH = Math.Max(0f, coreEnv.WorldEnv.InnerHalfH * coreEnv.EnvScaleY);
            float cornerRx = Math.Max(1.5f, coreEnv.WorldEnv.CornerR * coreEnv.EnvScaleX + offsetPx);
            float cornerRy = Math.Max(1.5f, coreEnv.WorldEnv.CornerR * coreEnv.EnvScaleY + offsetPx);
            Vector2 c = coreEnv.CenterUi;

            int dashIdx = 0;

            // Walk CW in screen space (+Y down): Top deck -> TR corner -> Right bow -> BR corner -> Bottom keel -> BL corner -> Left stern -> TL corner
            Vector2 topLeft = new Vector2(c.X - innerW, c.Y - (innerH + cornerRy));
            Vector2 topRight = new Vector2(c.X + innerW, c.Y - (innerH + cornerRy));
            Vector2 rightTop = new Vector2(c.X + (innerW + cornerRx), c.Y - innerH);
            Vector2 rightBot = new Vector2(c.X + (innerW + cornerRx), c.Y + innerH);
            Vector2 botRight = new Vector2(c.X + innerW, c.Y + (innerH + cornerRy));
            Vector2 botLeft = new Vector2(c.X - innerW, c.Y + (innerH + cornerRy));
            Vector2 leftBot = new Vector2(c.X - (innerW + cornerRx), c.Y + innerH);
            Vector2 leftTop = new Vector2(c.X - (innerW + cornerRx), c.Y - innerH);

            DrawPerimeterStraight(sb, topLeft, topRight, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X + innerW, c.Y - innerH), cornerRx, cornerRy, -MathHelper.PiOver2, 0f, color, thickness, dashed, ref dashIdx);
            DrawPerimeterStraight(sb, rightTop, rightBot, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X + innerW, c.Y + innerH), cornerRx, cornerRy, 0f, MathHelper.PiOver2, color, thickness, dashed, ref dashIdx);
            DrawPerimeterStraight(sb, botRight, botLeft, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X - innerW, c.Y + innerH), cornerRx, cornerRy, MathHelper.PiOver2, MathHelper.Pi, color, thickness, dashed, ref dashIdx);
            DrawPerimeterStraight(sb, leftBot, leftTop, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X - innerW, c.Y - innerH), cornerRx, cornerRy, MathHelper.Pi, MathHelper.Pi + MathHelper.PiOver2, color, thickness, dashed, ref dashIdx);

            static void DrawPerimeterStraight(
                SpriteBatch spriteBatch,
                Vector2 a,
                Vector2 b,
                Color col,
                float width,
                bool isDashed,
                ref int dashCounter)
            {
                float len = Vector2.Distance(a, b);
                if (len < 0.5f) { return; }
                if (!isDashed)
                {
                    GUI.DrawLine(spriteBatch, a, b, col, width: width);
                    return;
                }

                int steps = Math.Clamp((int)MathF.Round(len / 5.5f), 2, 32);
                Vector2 prev = a;
                for (int i = 1; i <= steps; i++)
                {
                    Vector2 next = Vector2.Lerp(a, b, (float)i / steps);
                    if ((dashCounter++ & 1) == 0)
                    {
                        GUI.DrawLine(spriteBatch, prev, next, col, width: width);
                    }
                    prev = next;
                }
            }

            static void DrawPerimeterCornerArc(
                SpriteBatch spriteBatch,
                Vector2 cornerCenter,
                float rx,
                float ry,
                float startRad,
                float endRad,
                Color col,
                float width,
                bool isDashed,
                ref int dashCounter)
            {
                const int cornerSegs = 8;
                float step = (endRad - startRad) / cornerSegs;
                Vector2 prev = new Vector2(
                    cornerCenter.X + MathF.Cos(startRad) * rx,
                    cornerCenter.Y + MathF.Sin(startRad) * ry);
                for (int i = 1; i <= cornerSegs; i++)
                {
                    float a = startRad + i * step;
                    Vector2 next = new Vector2(
                        cornerCenter.X + MathF.Cos(a) * rx,
                        cornerCenter.Y + MathF.Sin(a) * ry);
                    if (!isDashed || (dashCounter++ & 1) == 0)
                    {
                        GUI.DrawLine(spriteBatch, prev, next, col, width: width);
                    }
                    prev = next;
                }
            }
        }

        private static void DrawUiCoreArcBand(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float innerDepthPx,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float depth)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, MaxDiagramArcSegments);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;

            SampleCoreBandEdge(in coreEnv, startDeg, innerDepthPx, outerOffsetPx, out Vector2 in0, out Vector2 out0);
            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                SampleCoreBandEdge(in coreEnv, nextDeg, innerDepthPx, outerOffsetPx, out Vector2 in1, out Vector2 out1);

                int q = i * 4;
                DiagramArcVerts[q + 0] = new VertexPositionColorTexture(new Vector3(out0.X, out0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                DiagramArcVerts[q + 1] = new VertexPositionColorTexture(new Vector3(out1.X, out1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                DiagramArcVerts[q + 2] = new VertexPositionColorTexture(new Vector3(in0.X, in0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                DiagramArcVerts[q + 3] = new VertexPositionColorTexture(new Vector3(in1.X, in1.Y, 0f), color, new Vector2(0.5f, 0.5f));

                out0 = out1;
                in0 = in1;
            }

            sb.Draw(tex, DiagramArcVerts, depth, segs);

            static void SampleCoreBandEdge(
                in UiCoreEnvelope env,
                float deg,
                float inDepth,
                float outOff,
                out Vector2 innerPt,
                out Vector2 outerPt)
            {
                SampleCoreContourUi(in env, deg, out Vector2 surf, out Vector2 norm);
                float distToCenter = Vector2.Distance(surf, env.CenterUi);
                float clampedIn = Math.Min(inDepth, Math.Max(3f, distToCenter - 4f));
                innerPt = surf - norm * clampedIn;
                outerPt = surf + norm * outOff;
            }
        }

        private static void DrawUiCoreArcOutline(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;

            SampleCoreContourUi(in coreEnv, startDeg, out Vector2 s0, out Vector2 n0);
            Vector2 prev = s0 + n0 * outerOffsetPx;
            for (int i = 1; i <= segs; i++)
            {
                SampleCoreContourUi(in coreEnv, startDeg + i * stepDeg, out Vector2 s1, out Vector2 n1);
                Vector2 next = s1 + n1 * outerOffsetPx;
                GUI.DrawLine(sb, prev, next, color, width: thickness);
                prev = next;
            }
        }

        private static void DrawUiCoreSectorEndTicks(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float innerDepthPx,
            float midStartOffsetPx,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            Color color)
        {
            float leftDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float rightDeg = facingDegWorld - arcWidthDeg * 0.5f;

            SampleCoreContourUi(in coreEnv, leftDeg, out Vector2 leftSurf, out Vector2 leftNorm);
            float leftIn = Math.Min(innerDepthPx, Math.Max(3f, Vector2.Distance(leftSurf, coreEnv.CenterUi) - 4f));
            GUI.DrawLine(sb, leftSurf - leftNorm * leftIn, leftSurf + leftNorm * outerOffsetPx, color, width: 1.6f);

            SampleCoreContourUi(in coreEnv, rightDeg, out Vector2 rightSurf, out Vector2 rightNorm);
            float rightIn = Math.Min(innerDepthPx, Math.Max(3f, Vector2.Distance(rightSurf, coreEnv.CenterUi) - 4f));
            GUI.DrawLine(sb, rightSurf - rightNorm * rightIn, rightSurf + rightNorm * outerOffsetPx, color, width: 1.6f);

            SampleCoreContourUi(in coreEnv, facingDegWorld, out Vector2 midSurf, out Vector2 midNorm);
            GUI.DrawLine(sb, midSurf + midNorm * midStartOffsetPx, midSurf + midNorm * (outerOffsetPx + 3f), color, width: 2.0f);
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

        private static void UpdateProstheticHudOffset(Item item, GUIFrame guiFrame)
        {
            bool shiftBesideLeft = false;
            if (item.ParentInventory is CharacterInventory charInv &&
                ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.RightHandProsthetic), item))
            {
                var leftItem = charInv.GetItemInLimbSlot(InvSlotType.LeftHandProsthetic);
                if (leftItem != null && !leftItem.Removed && !ReferenceEquals(leftItem, item) &&
                    ShieldDefinitions.TryGet(leftItem, out var leftDef) &&
                    leftDef.Category == ShieldCategory.PersonalDirectional)
                {
                    shiftBesideLeft = true;
                }
            }

            Vector2 targetOffset;
            if (shiftBesideLeft)
            {
                float screenW = Math.Max(640f, GameMain.GraphicsWidth);
                float stripW = guiFrame.Rect.Width > 0 ? guiFrame.Rect.Width : 220f;
                float rightX = Math.Max(0.154f, 0.006f + (stripW + 10f) / screenW);
                targetOffset = new Vector2(rightX, -0.44f);
            }
            else
            {
                targetOffset = new Vector2(0.006f, -0.44f);
            }

            if (Vector2.DistanceSquared(guiFrame.RectTransform.RelativeOffset, targetOffset) > 1e-5f)
            {
                guiFrame.RectTransform.RelativeOffset = targetOffset;
            }
        }

        // ---- Control Toggle & Slider Sync Helpers ----

        private static void HandleLeftConsoleSwitchClick(DiegeticPanel panel)
        {
            if (panel.SelectedUnitIsFixedBarrier) { return; }
            ToggleConsoleOrShieldFlag(panel, ShieldControlOp.SetFocusMode, ref panel.FocusLockUntil);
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
                            _ => false
                        };
                    }
                }

                switch (op)
                {
                    case ShieldControlOp.SetEnabled:
                        for (int i = 0; i < ValidTargetScratch.Count; i++)
                        {
                            if (ValidTargetScratch[i].IsEnabled) { return true; }
                        }
                        return false;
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

        private static float SyncRechargeSliderVisual(DiegeticPanel panel, float authRate, double now, out bool userDragging, bool dimmed = false)
        {
            float clamped = Math.Clamp(authRate, 0.10f, 1.00f);
            var slider = panel.RechargeSlider;
            if (slider == null)
            {
                userDragging = false;
                return clamped;
            }

            userDragging = !dimmed && (ReferenceEquals(GUIScrollBar.DraggingBar, slider) || now < panel.SliderLockUntil);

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

        private static bool IsDetachedAttachable(Item item)
        {
            var holdable = item.GetComponent<Holdable>();
            return holdable != null && holdable.Attachable && !holdable.Attached;
        }

        private static float GetItemBaseWearablePressureProtection(Item? item)
        {
            if (item == null || item.Removed) { return 0f; }
            var wearable = item.GetComponent<Wearable>();
            if (wearable == null || !float.IsFinite(wearable.PressureProtection) || wearable.PressureProtection <= 0f)
            {
                return 0f;
            }
            return wearable.PressureProtection;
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

        internal static string FormatStatusLine(ShieldRuntimeState state, ShieldStatusKind status, out Color color)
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
                    int maxBreaches = state.ShieldDef.MaxSealedBreaches > 0
                        ? state.ShieldDef.MaxSealedBreaches
                        : ShieldDefinitions.GlobalRules.BreachSealMaxSealedBreaches;
                    if (state.ActiveSealedBreachCount > 0)
                    {
                        return maxBreaches > 0
                            ? $"{lblSeal} ({state.ActiveSealedBreachCount}/{maxBreaches})"
                            : $"{lblSeal} ({state.ActiveSealedBreachCount})";
                    }
                    return lblSeal;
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

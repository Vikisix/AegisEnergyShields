using System;
using System.Globalization;
using AegisEnergyShields.Patches;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldInterfaceHud
    {
        // Zero-allocation steady-state string caches for the Periscope Shield Gunner HUD
        private static ushort _periscopeCacheItemId;
        private static int _periscopeCacheNameAvailW = int.MinValue;
        private static string _periscopeCacheRawName = string.Empty;
        private static string _periscopeCacheNameText = string.Empty;
        private static int _periscopeCacheHpInt = int.MinValue;
        private static int _periscopeCacheMaxHpInt = int.MinValue;
        private static int _periscopeCachePctInt = int.MinValue;
        private static string _periscopeCacheHpText = string.Empty;
        private static int _periscopeCacheHpAvailW = int.MinValue;
        private static string _periscopeCacheHpDisplayText = string.Empty;
        private static Vector2 _periscopeCacheHpDisplaySize;
        private static int _periscopeCacheCapInt = int.MinValue;
        private static string _periscopeCacheCapText = string.Empty;
        private static int _periscopeCacheCapAvailW = int.MinValue;
        private static string _periscopeCacheCapDisplayText = string.Empty;
        private static Vector2 _periscopeCacheCapDisplaySize;
        private static int _periscopeCacheKwInt = int.MinValue;
        private static string _periscopeCacheKwText = string.Empty;
        private static int _periscopeCacheDeg = int.MinValue;
        private static bool _periscopeCacheAtStop;
        private static string _periscopeCacheBearingText = string.Empty;
        private static ShieldStatusKind _periscopeCacheStatus = (ShieldStatusKind)(-1);
        private static int _periscopeCacheLockoutTenths = int.MinValue;
        private static string _periscopeCacheStatusText = string.Empty;
        private static Color _periscopeCacheStatusColor = Color.White;
        private static int _periscopeCacheHintAvailW = int.MinValue;
        private static string _periscopeCacheHintRaw = string.Empty;
        private static string _periscopeCacheHintDisplay = string.Empty;
        private static Vector2 _periscopeCacheHintDisplaySize;
        private static double _periscopeMountTime;
        private static double _periscopeLastDrawTime;
        private const double PeriscopeHintFadeStartSec = 3.2;
        private const double PeriscopeHintFadeEndSec = 4.2;

        // Zero-allocation steady-state string caches for the EVA Retrofit Placement HUD
        private static ushort _retrofitHudCacheItemId;
        private static bool _retrofitHudCacheAiming;
        private static ExteriorMountPatches.ExteriorMountBlockReason _retrofitHudCacheReason = (ExteriorMountPatches.ExteriorMountBlockReason)(-1);
        private static int _retrofitHudCacheArcDeg = int.MinValue;
        private static int _retrofitHudCacheRadiusPx = int.MinValue;
        private static LocalizedString? _retrofitHudCacheLocalizedText;
        private static string _retrofitHudCacheResolvedText = string.Empty;
        private static Color _retrofitHudCacheAccentColor = Color.White;
        private static int _retrofitHudCacheMaxTextW = int.MinValue;
        private static string _retrofitHudCacheDisplaySource = string.Empty;
        private static string _retrofitHudCacheDisplayText = string.Empty;
        private static Vector2 _retrofitHudCacheDisplaySize;

        private static void ResetPeriscopeHudCache()
        {
            _periscopeCacheItemId = 0;
            _periscopeCacheNameAvailW = int.MinValue;
            _periscopeCacheRawName = string.Empty;
            _periscopeCacheNameText = string.Empty;
            _periscopeCacheHpInt = int.MinValue;
            _periscopeCacheMaxHpInt = int.MinValue;
            _periscopeCachePctInt = int.MinValue;
            _periscopeCacheHpText = string.Empty;
            _periscopeCacheHpAvailW = int.MinValue;
            _periscopeCacheHpDisplayText = string.Empty;
            _periscopeCacheHpDisplaySize = Vector2.Zero;
            _periscopeCacheCapInt = int.MinValue;
            _periscopeCacheCapText = string.Empty;
            _periscopeCacheCapAvailW = int.MinValue;
            _periscopeCacheCapDisplayText = string.Empty;
            _periscopeCacheCapDisplaySize = Vector2.Zero;
            _periscopeCacheKwInt = int.MinValue;
            _periscopeCacheKwText = string.Empty;
            _periscopeCacheDeg = int.MinValue;
            _periscopeCacheAtStop = false;
            _periscopeCacheBearingText = string.Empty;
            _periscopeCacheStatus = (ShieldStatusKind)(-1);
            _periscopeCacheLockoutTenths = int.MinValue;
            _periscopeCacheStatusText = string.Empty;
            _periscopeCacheStatusColor = Color.White;
            _periscopeCacheHintAvailW = int.MinValue;
            _periscopeCacheHintRaw = string.Empty;
            _periscopeCacheHintDisplay = string.Empty;
            _periscopeCacheHintDisplaySize = Vector2.Zero;
            _periscopeMountTime = 0.0;
            _periscopeLastDrawTime = 0.0;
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
            _retrofitHudCacheMaxTextW = int.MinValue;
            _retrofitHudCacheDisplaySource = string.Empty;
            _retrofitHudCacheDisplayText = string.Empty;
            _retrofitHudCacheDisplaySize = Vector2.Zero;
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

            // Enforce RightHand-first single retrofit HUD draw when holding two unattached retrofit kits
            if (!ShieldWorldRenderer.TryGetLocalHeldExteriorRetrofit(requireAiming: false, out _, out Item? primaryRetrofit, out _) ||
                !ReferenceEquals(primaryRetrofit, item))
            {
                return;
            }

            try
            {
                DrawRetrofitPlacementHud(spriteBatch, __instance, item, character);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.RetrofitHud", "ShieldInterfaceHud Retrofit Placement HUD draw error", ex);
            }
        }

        private static void DrawRetrofitPlacementHud(
            SpriteBatch sb,
            Holdable holdable,
            Item item,
            Character character)
        {
            EnsureLocCacheLanguageCurrent();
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
                            _retrofitHudCacheAccentColor = UiMarineTeal;
                            rawTemplate = GetLoc(
                                    "aegis.retrofit.hud.ready",
                                    "READY — [[shoot]] Mount to Outer Hull ([arc]° / [meters] m)")
                                .Replace("[arc]", arcDeg.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                                .Replace("[meters]", FormatMetersFromPx(radiusPx), StringComparison.Ordinal);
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
                        case ExteriorMountPatches.ExteriorMountBlockReason.LimitReached:
                            _retrofitHudCacheAccentColor = UiRed;
                            rawTemplate = GetLoc(
                                "aegis.retrofit.hud.limitreached",
                                "Retrofit limit reached (max 2 hull retrofits per submarine)");
                            break;
                        case ExteriorMountPatches.ExteriorMountBlockReason.BlockedByOverlap:
                            _retrofitHudCacheAccentColor = UiOrange;
                            rawTemplate = GetLoc(
                                "aegis.retrofit.hud.blockedbyoverlap",
                                "Blocked — move clear of turrets, hatches, or other retrofit pods");
                            break;
                        default:
                            _retrofitHudCacheAccentColor = UiOrange;
                            rawTemplate = GetLoc(
                                "aegis.retrofit.hud.outofrange",
                                "Swim closer to a solid outer hull wall (within 1.4 m)");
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
                _retrofitHudCacheMaxTextW = int.MinValue;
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
            if (maxTextW != _retrofitHudCacheMaxTextW || !string.Equals(promptText, _retrofitHudCacheDisplaySource, StringComparison.Ordinal))
            {
                _retrofitHudCacheMaxTextW = maxTextW;
                _retrofitHudCacheDisplaySource = promptText;
                _retrofitHudCacheDisplayText = smallFont.MeasureString(promptText).X <= maxTextW
                    ? promptText
                    : TruncateToFitFont(smallFont, promptText, maxTextW);
                _retrofitHudCacheDisplaySize = smallFont.MeasureString(_retrofitHudCacheDisplayText);
            }

            string displayText = _retrofitHudCacheDisplayText;
            Vector2 textSz = _retrofitHudCacheDisplaySize;
            int pillW = Math.Min(maxScreenW, (int)MathF.Ceiling(textSz.X) + padX * 2 + indicatorW + indicatorGap);
            int pillH = (int)MathF.Ceiling(textSz.Y) + padY * 2 + 2;

            // Anchor bottom-center cleanly above the equipment/inventory hotbar using native Vanilla GUIToolTip chrome
            int bottomMargin = Math.Max(118, GUI.IntScale(128f));
            int pillX = (GameMain.GraphicsWidth - pillW) / 2;
            int pillY = Math.Max(12, GameMain.GraphicsHeight - pillH - bottomMargin);
            var pillRect = new Rectangle(pillX, pillY, pillW, pillH);

            DrawNativeStyledFrame(sb, ref Instance!._retrofitPromptFrame, pillRect, "GUIToolTip", Color.White);

            // Subtle left status accent pip
            int pipH = Math.Max(8, pillRect.Height - padY * 2);
            DrawHudFilledRect(
                sb,
                new Rectangle(pillRect.X + padX, pillRect.Y + (pillRect.Height - pipH) / 2, indicatorW, pipH),
                accentCol);

            Color textCol = !isAiming
                ? UiTextNormal
                : (reason == ExteriorMountPatches.ExteriorMountBlockReason.Ready ? accentCol : Color.Lerp(UiTextNormal, accentCol, 0.50f));

            Vector2 textPos = new Vector2(
                pillRect.X + padX + indicatorW + indicatorGap,
                pillRect.Y + (pillRect.Height - textSz.Y) * 0.5f);
            GUI.DrawString(sb, textPos + Vector2.One, displayText, Color.Black * 0.85f, font: smallFont);
            GUI.DrawString(sb, textPos, displayText, textCol, font: smallFont);
        }

        private static void DrawNativeStyledFrame(
            SpriteBatch sb,
            ref GUIFrame? cachedFrame,
            Rectangle rect,
            string styleName,
            Color tint)
        {
            if (rect.Width <= 0 || rect.Height <= 0) { return; }

            if (cachedFrame == null)
            {
                try
                {
                    var rt = new RectTransform(new Point(rect.Width, rect.Height))
                    {
                        AbsoluteOffset = new Point(rect.X, rect.Y)
                    };
                    cachedFrame = new GUIFrame(rt, style: styleName, color: tint)
                    {
                        CanBeFocused = false
                    };
                }
                catch
                {
                    cachedFrame = null;
                }
            }

            if (cachedFrame != null)
            {
                var rt = cachedFrame.RectTransform;
                if (rt.NonScaledSize.X != rect.Width || rt.NonScaledSize.Y != rect.Height ||
                    rt.AbsoluteOffset.X != rect.X || rt.AbsoluteOffset.Y != rect.Y)
                {
                    rt.NonScaledSize = new Point(rect.Width, rect.Height);
                    rt.AbsoluteOffset = new Point(rect.X, rect.Y);
                }
                cachedFrame.Color = tint;
                cachedFrame.DrawManually(sb, alsoChildren: false, recursive: false);
                return;
            }

            DrawHudFilledRect(sb, rect, new Color(10, 16, 22, 222));
            ClientShieldDrawUtils.DrawRectBorder(sb, rect, new Color(85, 118, 136, 165), 1);
        }

        private static void DrawNativeProgressBar(
            SpriteBatch sb,
            ref GUIProgressBar? cachedBar,
            Rectangle rect,
            float barSize,
            Color color)
        {
            if (rect.Width <= 0 || rect.Height <= 0) { return; }

            if (cachedBar == null)
            {
                try
                {
                    var rt = new RectTransform(new Point(rect.Width, rect.Height))
                    {
                        AbsoluteOffset = new Point(rect.X, rect.Y)
                    };
                    cachedBar = new GUIProgressBar(rt, barSize: Math.Clamp(barSize, 0f, 1f), color: color, style: "GUIProgressBar", showFrame: true)
                    {
                        CanBeFocused = false
                    };
                }
                catch
                {
                    cachedBar = null;
                }
            }

            if (cachedBar != null)
            {
                var rt = cachedBar.RectTransform;
                if (rt.NonScaledSize.X != rect.Width || rt.NonScaledSize.Y != rect.Height ||
                    rt.AbsoluteOffset.X != rect.X || rt.AbsoluteOffset.Y != rect.Y)
                {
                    rt.NonScaledSize = new Point(rect.Width, rect.Height);
                    rt.AbsoluteOffset = new Point(rect.X, rect.Y);
                }
                cachedBar.BarSize = Math.Clamp(barSize, 0f, 1f);
                cachedBar.Color = color;
                cachedBar.DrawManually(sb, alsoChildren: false, recursive: false);
                return;
            }

            DrawHudFilledRect(sb, rect, new Color(8, 13, 18, 230));
            int fillW = (int)MathF.Round((rect.Width - 2) * Math.Clamp(barSize, 0f, 1f));
            if (fillW > 0)
            {
                DrawHudFilledRect(sb, new Rectangle(rect.X + 1, rect.Y + 1, fillW, rect.Height - 2), color * 0.85f);
            }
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
                ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.PeriscopeHud", "ShieldInterfaceHud Periscope HUD draw error", ex);
            }
        }

        private static void DrawPeriscopeTurretHud(
            SpriteBatch sb,
            Character character,
            Item emitterItem,
            ShieldRuntimeState state)
        {
            EnsureLocCacheLanguageCurrent();
            var bodyFont = GUIStyle.Font ?? GUIStyle.SmallFont;
            var smallFont = GUIStyle.SmallFont ?? bodyFont;
            var titleFont = GUIStyle.SubHeadingFont ?? bodyFont;
            if (bodyFont == null || smallFont == null || titleFont == null || GUI.WhiteTexture == null) { return; }

            double now = Timing.TotalTime;
            var status = state.GetStatusKind();
            float lockoutRem = ResolveRemainingLockoutSec(state, status);
            int lockoutTenths = lockoutRem > 0.05f ? (int)MathF.Ceiling(lockoutRem * 10f) : 0;
            bool showTimers = lockoutTenths > 0;
            bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;

            if (emitterItem.ID != _periscopeCacheItemId || (now - _periscopeLastDrawTime) > 0.5)
            {
                ResetPeriscopeHudCache();
                _periscopeCacheItemId = emitterItem.ID;
                _periscopeMountTime = now;
            }
            _periscopeLastDrawTime = now;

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
            Vector2 cursorWorld = character.CursorWorldPosition;
            if (float.IsFinite(cursorWorld.X) && float.IsFinite(cursorWorld.Y))
            {
                Vector2 toCursor = cursorWorld - emitterItem.WorldPosition;
                if (toCursor.LengthSquared() > 16f)
                {
                    float rawCursorDeg = ShieldMath.VectorToAngleDeg(toCursor);
                    ShieldMath.ClampTurretBearing(rawCursorDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg, out cursorClamped);
                }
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
                _periscopeCacheHpAvailW = int.MinValue;
            }

            float capPct = state.LinkedCapacitorChargePct;
            bool hasCapacitor = capPct >= 0f;
            float capNorm = hasCapacitor ? Math.Clamp(capPct / 100f, 0f, 1f) : 0f;
            int capInt = hasCapacitor ? (int)Math.Round(Math.Clamp(capPct, 0f, 100f)) : -1;
            bool lowCapWarn = capInt >= 0 && capInt < 15;
            if (capInt != _periscopeCacheCapInt)
            {
                _periscopeCacheCapInt = capInt;
                _periscopeCacheCapText = capInt >= 0
                    ? (lowCapWarn
                        ? $"{GetLoc("shield.periscope.lowcap", "LOW CAP")} {capInt}%"
                        : $"{GetLoc("shield.periscope.capacitor", "Capacitor")}: {capInt}%")
                    : GetLoc("shield.periscope.directgrid", "Direct Grid");
                _periscopeCacheCapAvailW = int.MinValue;
            }

            float kw = ResolveDisplayPowerKw(emitterItem, state);
            int kwInt = (int)Math.Round(kw);
            if (kwInt != _periscopeCacheKwInt)
            {
                _periscopeCacheKwInt = kwInt;
                string kwUnit = GetLoc("kilowatt", "kW");
                _periscopeCacheKwText = $"{kwInt.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
            }

            // Annunciator badge shown ONLY on noteworthy/fault states (quietly silent when nominal Online/Recharging)
            bool showStatusBadge =
                status == ShieldStatusKind.Overcharged ||
                status == ShieldStatusKind.Collapsed ||
                status == ShieldStatusKind.EmpDisrupted ||
                status == ShieldStatusKind.LowVoltage ||
                status == ShieldStatusKind.Off ||
                lowCapWarn;

            string badgeText = showStatusBadge
                ? (lowCapWarn && (status == ShieldStatusKind.Online || status == ShieldStatusKind.Recharging)
                    ? GetLoc("shield.periscope.lowcap", "LOW CAP")
                    : _periscopeCacheStatusText)
                : string.Empty;
            Color badgeCol = lowCapWarn && (status == ShieldStatusKind.Online || status == ShieldStatusKind.Recharging)
                ? UiOrange
                : _periscopeCacheStatusColor;

            // Control hint fades cleanly after 4.2s on periscope mount (zero permanent tutorial text clutter)
            double mountAge = Math.Max(0.0, now - _periscopeMountTime);
            float hintAlpha = mountAge < PeriscopeHintFadeStartSec
                ? 0.85f
                : (mountAge < PeriscopeHintFadeEndSec
                    ? 0.85f * (float)(1.0 - (mountAge - PeriscopeHintFadeStartSec) / (PeriscopeHintFadeEndSec - PeriscopeHintFadeStartSec))
                    : 0f);
            string hintText = hintAlpha > 0.02f ? GetLoc("shield.periscope.hint", "LMB: Toggle Shield · Hold: Overcharge") : string.Empty;

            // Sleek Vanilla Turret.DrawHUD-inspired bottom-center instrument strip backed by native InnerFrameDark chrome
            int padX = Math.Max(10, GUI.IntScale(11f));
            int padY = Math.Max(7, GUI.IntScale(7f));
            int rowGap = Math.Max(4, GUI.IntScale(4f));
            int badgePadX = Math.Max(5, GUI.IntScale(5f));
            int badgePadY = Math.Max(1, GUI.IntScale(2f));

            int maxScreenW = Math.Max(240, GameMain.GraphicsWidth - 32);
            int minPanelW = Math.Min(260, maxScreenW);
            int maxPanelW = Math.Min(360, maxScreenW);
            int panelW = Math.Clamp((int)(GameMain.GraphicsWidth * 0.20f), minPanelW, Math.Max(minPanelW, maxPanelW));
            int innerW = panelW - padX * 2;

            float smallLineH = MathF.Ceiling(smallFont.MeasureString("Ag").Y);
            int badgeH = (int)MathF.Ceiling(smallLineH) + badgePadY * 2;
            int row1H = Math.Max((int)MathF.Ceiling(smallLineH), badgeH);
            int barH = Math.Max(14, GUI.IntScale(showNumeric ? 19f : 15f));
            int capBarH = hasCapacitor ? Math.Max(7, GUI.IntScale(8f)) : 0;
            int numRowH = showNumeric ? ((int)MathF.Ceiling(smallLineH) + 2) : 0;

            int panelH = padY * 2 + row1H + rowGap + barH
                + (hasCapacitor ? (Math.Max(2, rowGap - 1) + capBarH) : 0)
                + (showNumeric ? (rowGap + numRowH) : 0);

            int bottomMargin = Math.Max(18, GUI.IntScale(20f));
            int panelX = (GameMain.GraphicsWidth - panelW) / 2;
            int panelY = Math.Max(8, GameMain.GraphicsHeight - panelH - bottomMargin);
            var panelRect = new Rectangle(panelX, panelY, panelW, panelH);

            // Native Vanilla InnerFrameDark 9-slice bezel
            DrawNativeStyledFrame(sb, ref Instance!._periscopeFrame, panelRect, "InnerFrameDark", Color.White);

            int innerLeft = panelRect.X + padX;
            int innerRight = panelRect.Right - padX;
            int y = panelRect.Y + padY;

            // Row 1: Compact Emitter Name (left) + optional Fault/Mode Annunciator Badge + Bearing (right)
            GUIFont bearingFont = IsAsciiTelemetry(_periscopeCacheBearingText)
                ? (GUIStyle.MonospacedFont ?? smallFont)
                : smallFont;
            // Keep bearing compact relative to smallFont line height
            if (bearingFont.Size > smallFont.Size + 2) { bearingFont = smallFont; }
            Color bearingCol = cursorClamped ? UiOrange : (state.IsEnabled ? UiTextNormal : UiMutedWarm);
            Vector2 bearingSz = bearingFont.MeasureString(_periscopeCacheBearingText);
            float rightCursor = innerRight - bearingSz.X;
            GUI.DrawString(
                sb,
                new Vector2(rightCursor, y + (row1H - bearingSz.Y) * 0.5f),
                _periscopeCacheBearingText,
                bearingCol,
                font: bearingFont);

            if (showStatusBadge && !string.IsNullOrEmpty(badgeText))
            {
                Vector2 badgeTextSz = smallFont.MeasureString(badgeText);
                int badgeW = (int)MathF.Ceiling(badgeTextSz.X) + badgePadX * 2;
                rightCursor -= badgeW + 6f;
                var badgeRect = new Rectangle((int)rightCursor, y + (row1H - badgeH) / 2, badgeW, badgeH);
                DrawHudFilledRect(sb, badgeRect, badgeCol * 0.16f);
                ClientShieldDrawUtils.DrawRectBorder(sb, badgeRect, badgeCol * 0.65f, 1);
                GUI.DrawString(
                    sb,
                    new Vector2(badgeRect.X + badgePadX, badgeRect.Y + (badgeRect.Height - badgeTextSz.Y) * 0.5f),
                    badgeText,
                    badgeCol,
                    font: smallFont);
            }

            int availNameW = Math.Max(40, (int)(rightCursor - innerLeft - 8f));
            string rawName = emitterItem.Name ?? state.ShieldDef.Identifier;
            if (!string.Equals(rawName, _periscopeCacheRawName, StringComparison.Ordinal) ||
                availNameW != _periscopeCacheNameAvailW)
            {
                _periscopeCacheRawName = rawName;
                _periscopeCacheNameAvailW = availNameW;
                _periscopeCacheNameText = TruncateToFitFont(smallFont, rawName, availNameW);
            }
            Vector2 nameSz = smallFont.MeasureString(_periscopeCacheNameText);
            GUI.DrawString(
                sb,
                new Vector2(innerLeft, y + (row1H - nameSz.Y) * 0.5f),
                _periscopeCacheNameText,
                UiTextNormal,
                font: smallFont);

            y += row1H + rowGap;

            // Row 2: Sleek Native Vanilla GUIProgressBar — Shield Integrity (pure bar by default; numeric overlay only if ShowNumericReadouts)
            var barRect = new Rectangle(innerLeft, y, innerW, barH);
            Color barColor = status == ShieldStatusKind.Overcharged
                ? UiOverchargeIce
                : GetIntegrityBarColor(state, status);
            DrawNativeProgressBar(sb, ref Instance._periscopeIntegrityBar, barRect, pct, barColor);

            float lowCapPulse = lowCapWarn
                ? (0.40f + 0.60f * (0.5f + 0.5f * MathF.Sin((float)(now * 14.0))))
                : 0f;

            if (showNumeric)
            {
                int availHpW = Math.Max(40, barRect.Width - 10);
                if (availHpW != _periscopeCacheHpAvailW)
                {
                    _periscopeCacheHpAvailW = availHpW;
                    _periscopeCacheHpDisplayText = TruncateToFitFont(smallFont, _periscopeCacheHpText, availHpW);
                    _periscopeCacheHpDisplaySize = smallFont.MeasureString(_periscopeCacheHpDisplayText);
                }

                Vector2 hpSz = _periscopeCacheHpDisplaySize;
                var hpPos = new Vector2(
                    barRect.X + (barRect.Width - hpSz.X) * 0.5f,
                    barRect.Y + (barRect.Height - hpSz.Y) * 0.5f);
                GUI.DrawString(sb, hpPos + Vector2.One, _periscopeCacheHpDisplayText, Color.Black * 0.85f, font: smallFont);
                GUI.DrawString(sb, hpPos, _periscopeCacheHpDisplayText, UiTextBright, font: smallFont);
            }

            y += barH;

            // Row 3 (when capacitor linked): Thin Secondary Native Vanilla GUIProgressBar for Capacitor Charge (<15% amber flicker)
            if (hasCapacitor)
            {
                y += Math.Max(2, rowGap - 1);
                var capRect = new Rectangle(innerLeft, y, innerW, capBarH);
                Color capBarCol = lowCapWarn
                    ? Color.Lerp(UiOrange, UiRed, lowCapPulse)
                    : (capInt < 20 ? UiOrange : UiGreen);
                DrawNativeProgressBar(sb, ref Instance._periscopeCapacitorBar, capRect, capNorm, capBarCol);
                y += capBarH;
            }

            // Optional Numeric Telemetry Row (strictly when ShowNumericReadouts == true)
            if (showNumeric)
            {
                y += rowGap;
                Color capCol = capInt < 0
                    ? UiMutedWarm
                    : (lowCapWarn
                        ? Color.Lerp(UiOrange, UiRed, lowCapPulse)
                        : (capInt < 20 ? UiOrange : UiGreen));
                Vector2 kwSz = smallFont.MeasureString(_periscopeCacheKwText);
                int availCapW = Math.Max(40, (int)MathF.Floor(innerW - kwSz.X - 10f));
                if (availCapW != _periscopeCacheCapAvailW)
                {
                    _periscopeCacheCapAvailW = availCapW;
                    _periscopeCacheCapDisplayText = TruncateToFitFont(smallFont, _periscopeCacheCapText, availCapW);
                    _periscopeCacheCapDisplaySize = smallFont.MeasureString(_periscopeCacheCapDisplayText);
                }

                float row3TextY = y + (numRowH - _periscopeCacheCapDisplaySize.Y) * 0.5f;
                GUI.DrawString(sb, new Vector2(innerLeft, row3TextY), _periscopeCacheCapDisplayText, capCol, font: smallFont);
                Color kwCol = kw > 1f ? UiTextNormal : UiMutedWarm;
                GUI.DrawString(sb, new Vector2(innerRight - kwSz.X, row3TextY), _periscopeCacheKwText, kwCol, font: smallFont);
            }

            // Transient Control Hint fading gently above the strip for the first ~4s after mounting the periscope
            if (hintAlpha > 0.02f && !string.IsNullOrEmpty(hintText))
            {
                if (innerW != _periscopeCacheHintAvailW || !string.Equals(hintText, _periscopeCacheHintRaw, StringComparison.Ordinal))
                {
                    _periscopeCacheHintAvailW = innerW;
                    _periscopeCacheHintRaw = hintText;
                    _periscopeCacheHintDisplay = TruncateToFitFont(smallFont, hintText, Math.Max(innerW, 240));
                    _periscopeCacheHintDisplaySize = smallFont.MeasureString(_periscopeCacheHintDisplay);
                }
                Vector2 hintPos = new Vector2(
                    panelRect.Center.X - _periscopeCacheHintDisplaySize.X * 0.5f,
                    Math.Max(4f, panelRect.Y - _periscopeCacheHintDisplaySize.Y - 6f));
                GUI.DrawString(sb, hintPos + Vector2.One, _periscopeCacheHintDisplay, Color.Black * (0.75f * hintAlpha), font: smallFont);
                GUI.DrawString(sb, hintPos, _periscopeCacheHintDisplay, UiMutedWarm * hintAlpha, font: smallFont);
            }
        }

        internal static string FormatPeriscopeStatusBadge(
            ShieldStatusKind status,
            int lockoutTenths,
            bool showTimers,
            out Color color)
        {
            ResolveBaseStatusMetadata(status, out string locKey, out string fallback, out color);
            if (status == ShieldStatusKind.Overcharged)
            {
                color = UiOverchargeIce;
            }
            else if (status != ShieldStatusKind.Online &&
                     status != ShieldStatusKind.Recharging &&
                     status != ShieldStatusKind.LowVoltage &&
                     status != ShieldStatusKind.Collapsed &&
                     status != ShieldStatusKind.EmpDisrupted)
            {
                locKey = "shield.ui.status.off";
                fallback = "Off";
                color = UiMutedWarm;
            }

            string lbl = GetLoc(locKey, fallback).ToUpperInvariant();
            if (showTimers && lockoutTenths > 0 &&
                (status == ShieldStatusKind.Collapsed || status == ShieldStatusKind.EmpDisrupted))
            {
                return $"{lbl} {(lockoutTenths / 10f).ToString("F1", CultureInfo.InvariantCulture)}s";
            }
            return lbl;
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
    }
}

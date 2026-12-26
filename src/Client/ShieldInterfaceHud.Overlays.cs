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
        private static byte _periscopeCacheNameFontTier = 1; // 0 = SubHeadingFont, 1 = Font, 2 = SmallFont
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
            _periscopeCacheNameFontTier = 1;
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

            // Anchor bottom-center cleanly above the equipment/inventory hotbar
            int bottomMargin = Math.Max(118, GUI.IntScale(128f));
            int pillX = (GameMain.GraphicsWidth - pillW) / 2;
            int pillY = Math.Max(12, GameMain.GraphicsHeight - pillH - bottomMargin);
            var pillRect = new Rectangle(pillX, pillY, pillW, pillH);

            DrawHudFilledRect(sb, pillRect, new Color(10, 16, 22, 222));
            ClientShieldDrawUtils.DrawRectBorder(sb, pillRect, accentCol * (isAiming ? 0.85f : 0.65f), 1);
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

            var status = state.GetStatusKind();
            float lockoutRem = ResolveRemainingLockoutSec(state, status);
            int lockoutTenths = lockoutRem > 0.05f ? (int)MathF.Ceiling(lockoutRem * 10f) : 0;
            bool showTimers = lockoutTenths > 0;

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
            int capInt = capPct >= 0f ? (int)Math.Round(Math.Clamp(capPct, 0f, 100f)) : -1;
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

            string hintText = GetLoc("shield.periscope.hint", "LMB: Toggle Shield · Hold: Overcharge");

            // Dynamic resolution-safe panel sizing anchored bottom-center (~24% viewport width, 280..420 px at 1x scale)
            int padX = Math.Max(10, GUI.IntScale(12f));
            int padY = Math.Max(8, GUI.IntScale(8f));
            int rowGap = Math.Max(4, GUI.IntScale(5f));
            int badgePadX = Math.Max(6, GUI.IntScale(6f));
            int badgePadY = Math.Max(2, GUI.IntScale(2f));

            Vector2 rawHintSz = smallFont.MeasureString(hintText);
            int minHintW = (int)MathF.Ceiling(rawHintSz.X) + padX * 2 + 8;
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
                ShieldStatusKind.Overcharged => UiOverchargeIce * 0.84f,
                ShieldStatusKind.Collapsed => UiRed * 0.85f,
                ShieldStatusKind.EmpDisrupted => UiViolet * 0.85f,
                ShieldStatusKind.LowVoltage => UiOrange * 0.85f,
                _ => new Color(95, 145, 165, 185)
            };

            DrawHudFilledRect(sb, panelRect, new Color(10, 16, 22, 215));
            ClientShieldDrawUtils.DrawRectBorder(sb, panelRect, borderCol, 1);
            DrawHudFilledRect(sb, new Rectangle(panelRect.X + 1, panelRect.Y + 1, panelRect.Width - 2, 2), statusCol * 0.85f);

            int innerLeft = panelRect.X + padX;
            int innerRight = panelRect.Right - padX;
            int y = panelRect.Y + padY + 2;

            // Row 1: Emitter Name (left) + Color-Coded Status Badge Pill (right)
            Vector2 badgeTextSz = smallFont.MeasureString(_periscopeCacheStatusText);
            int badgeW = (int)MathF.Ceiling(badgeTextSz.X) + badgePadX * 2;
            var badgeRect = new Rectangle(innerRight - badgeW, y + (row1H - badgeH) / 2, badgeW, badgeH);
            DrawHudFilledRect(sb, badgeRect, statusCol * 0.16f);
            ClientShieldDrawUtils.DrawRectBorder(sb, badgeRect, statusCol * 0.65f, 1);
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
            ClientShieldDrawUtils.DrawRectBorder(sb, barRect, new Color(85, 118, 136, 165), 1);

            Color barColor = status == ShieldStatusKind.Overcharged
                ? UiOverchargeIce
                : GetIntegrityBarColor(state, status);
            int fillW = (int)MathF.Round((barRect.Width - 2) * pct);
            if (fillW > 0)
            {
                DrawHudFilledRect(sb, new Rectangle(barRect.X + 1, barRect.Y + 1, fillW, barRect.Height - 2), barColor * 0.80f);
                DrawHudFilledRect(sb, new Rectangle(barRect.X + 1, barRect.Y + 1, fillW, Math.Min(2, barRect.Height - 2)), Color.White * 0.18f);
            }

            // Subtle capacitor-starved (<15%) amber/red flicker hairline along the integrity bar bottom edge
            float lowCapPulse = lowCapWarn
                ? (0.40f + 0.60f * (0.5f + 0.5f * MathF.Sin((float)(Timing.TotalTime * 14.0))))
                : 0f;
            if (lowCapWarn)
            {
                Color warnStripe = Color.Lerp(UiOrange, UiRed, lowCapPulse);
                DrawHudFilledRect(sb, new Rectangle(barRect.X + 1, barRect.Bottom - 3, barRect.Width - 2, 2), warnStripe * (0.55f + 0.40f * lowCapPulse));
            }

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

            y += barH + rowGap;

            // Row 3: Telemetry Strip — Capacitor Loader (left, width-clamped) | Live kW (center) | Bearing + STOP (right)
            Color bearingCol = cursorClamped ? UiOrange : (state.IsEnabled ? UiBlue : UiMutedWarm);
            Vector2 bearingSz = smallFont.MeasureString(_periscopeCacheBearingText);
            float rightStart = innerRight - bearingSz.X;

            int availCapW = Math.Max(40, (int)MathF.Floor(innerW - bearingSz.X - 8f));
            if (availCapW != _periscopeCacheCapAvailW)
            {
                _periscopeCacheCapAvailW = availCapW;
                _periscopeCacheCapDisplayText = TruncateToFitFont(smallFont, _periscopeCacheCapText, availCapW);
                _periscopeCacheCapDisplaySize = smallFont.MeasureString(_periscopeCacheCapDisplayText);
            }

            Color capCol = capInt < 0
                ? UiMutedWarm
                : (lowCapWarn
                    ? Color.Lerp(UiOrange, UiRed, lowCapPulse)
                    : (capInt < 20 ? UiOrange : UiGreen));
            float row3TextY = y + (row3H - _periscopeCacheCapDisplaySize.Y) * 0.5f;
            GUI.DrawString(sb, new Vector2(innerLeft, row3TextY), _periscopeCacheCapDisplayText, capCol, font: smallFont);
            GUI.DrawString(sb, new Vector2(rightStart, row3TextY), _periscopeCacheBearingText, bearingCol, font: smallFont);

            float leftEnd = innerLeft + _periscopeCacheCapDisplaySize.X;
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

            // Row 4: Dim Control Hint (cached truncation so long translations never overflow panelRect)
            if (innerW != _periscopeCacheHintAvailW || !string.Equals(hintText, _periscopeCacheHintRaw, StringComparison.Ordinal))
            {
                _periscopeCacheHintAvailW = innerW;
                _periscopeCacheHintRaw = hintText;
                _periscopeCacheHintDisplay = TruncateToFitFont(smallFont, hintText, innerW);
                _periscopeCacheHintDisplaySize = smallFont.MeasureString(_periscopeCacheHintDisplay);
            }
            GUI.DrawString(
                sb,
                new Vector2(panelRect.Center.X - _periscopeCacheHintDisplaySize.X * 0.5f, y),
                _periscopeCacheHintDisplay,
                UiMutedWarm * 0.88f,
                font: smallFont);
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

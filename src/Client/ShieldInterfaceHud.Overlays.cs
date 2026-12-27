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

        // Zero-allocation steady-state string caches for the docked Periscope Weapon-Turret Shield Pod
        private static ushort _turretPodCacheItemId;
        private static long _turretPodCacheHeaderKey = long.MinValue;
        private static string _turretPodCacheHeaderText = string.Empty;
        private static int _turretPodCacheBtnKey = int.MinValue;
        private static string _turretPodCacheBtnText = string.Empty;
        private static long _turretPodCacheTipKey = long.MinValue;
        private static string _turretPodCacheTipText = string.Empty;
        private static double _turretPodMountTime;
        private static double _turretPodLastDrawTime;
        private static int _turretPodHintAvailW = int.MinValue;
        private static string _turretPodHintRaw = string.Empty;
        private static string _turretPodHintDisplay = string.Empty;
        private static Vector2 _turretPodHintDisplaySize;
        private static Rectangle _turretPodLastRect;

        // Zero-allocation steady-state string caches for Turret Shield Module Install & Wrench Detach HUDs
        private static ushort _turretPromptCacheItemId;
        private static ushort _turretPromptCacheTargetId;
        private static int _turretPromptCacheMode; // 1 = install, 2 = detach
        private static int _turretPromptCacheReason = int.MinValue;
        private static int _turretPromptCachePct = int.MinValue;
        private static bool _turretPromptCacheAiming;
        private static LocalizedString? _turretPromptCacheLocalized;
        private static string _turretPromptCacheResolved = string.Empty;
        private static Color _turretPromptCacheAccent = Color.White;
        private static int _turretPromptCacheMaxW = int.MinValue;
        private static string _turretPromptCacheDisplaySrc = string.Empty;
        private static string _turretPromptCacheDisplay = string.Empty;
        private static Vector2 _turretPromptCacheDisplaySize;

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

        private static void ResetTurretPodHudCache()
        {
            _turretPodCacheItemId = 0;
            _turretPodCacheHeaderKey = long.MinValue;
            _turretPodCacheHeaderText = string.Empty;
            _turretPodCacheBtnKey = int.MinValue;
            _turretPodCacheBtnText = string.Empty;
            _turretPodCacheTipKey = long.MinValue;
            _turretPodCacheTipText = string.Empty;
            _turretPodMountTime = 0.0;
            _turretPodLastDrawTime = 0.0;
            _turretPodHintAvailW = int.MinValue;
            _turretPodHintRaw = string.Empty;
            _turretPodHintDisplay = string.Empty;
            _turretPodHintDisplaySize = Vector2.Zero;
            _turretPodLastRect = Rectangle.Empty;

            _turretPromptCacheItemId = 0;
            _turretPromptCacheTargetId = 0;
            _turretPromptCacheMode = 0;
            _turretPromptCacheReason = int.MinValue;
            _turretPromptCachePct = int.MinValue;
            _turretPromptCacheAiming = false;
            _turretPromptCacheLocalized = null;
            _turretPromptCacheResolved = string.Empty;
            _turretPromptCacheAccent = Color.White;
            _turretPromptCacheMaxW = int.MinValue;
            _turretPromptCacheDisplaySrc = string.Empty;
            _turretPromptCacheDisplay = string.Empty;
            _turretPromptCacheDisplaySize = Vector2.Zero;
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

        // ---- Harmony Postfix: Holdable.DrawHUD (EVA Retrofit + Turret Shield Module + Wrench Detach Prompt HUD) ----

        private static void HoldableDrawHudPostfix(Holdable __instance, SpriteBatch spriteBatch, Character character)
        {
            if (Instance == null || __instance == null || spriteBatch == null) { return; }
            if (character == null || character.Removed || character.IsDead || !ReferenceEquals(character, Character.Controlled)) { return; }
            if (Screen.Selected == GameMain.SubEditorScreen) { return; }

            Item? item = __instance.Item;
            if (item == null || item.Removed || !character.HasEquippedItem(item)) { return; }

            // 1. Existing EVA Exterior Hull Retrofit Kit prompt
            if (__instance.Attachable && !__instance.Attached && item.HasTag(ExteriorMountPatches.ExteriorMountableTag))
            {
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
                return;
            }

            // 2. Physical Turret-Mounted Bastion Shield Module install prompt
            if (ShieldDefinitions.IsTurretShieldModuleIdentifier(item.Prefab?.Identifier.Value, out TurretAddonTier modTier))
            {
                if (!IsPrimaryHeldMatchingItem(character, item, static it => ShieldDefinitions.IsTurretShieldModuleIdentifier(it.Prefab?.Identifier.Value, out _)))
                {
                    return;
                }

                try
                {
                    DrawTurretAddonInstallHud(spriteBatch, item, modTier, character);
                }
                catch (Exception ex)
                {
                    ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.TurretInstallHud", "ShieldInterfaceHud Turret Module Install HUD draw error", ex);
                }
                return;
            }

            // 3. Wrench detach prompt when near/targeting an equipped weapon turret, its loader, or its periscope
            if (ExteriorMountPatches.IsValidTurretDetachWrench(item))
            {
                if (!IsPrimaryHeldMatchingItem(character, item, ExteriorMountPatches.IsValidTurretDetachWrench))
                {
                    return;
                }

                try
                {
                    DrawTurretAddonDetachHud(spriteBatch, item, character);
                }
                catch (Exception ex)
                {
                    ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.TurretDetachHud", "ShieldInterfaceHud Wrench Detach HUD draw error", ex);
                }
            }
        }

        private static bool IsPrimaryHeldMatchingItem(Character character, Item item, Func<Item, bool> predicate)
        {
            var inv = character.Inventory;
            if (inv == null) { return false; }

            Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
            if (right != null && !right.Removed && predicate(right))
            {
                return ReferenceEquals(right, item);
            }

            Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
            if (left != null && !left.Removed && predicate(left))
            {
                return ReferenceEquals(left, item);
            }

            return false;
        }

        private static void DrawTurretAddonInstallHud(
            SpriteBatch sb,
            Item moduleItem,
            TurretAddonTier moduleTier,
            Character character)
        {
            EnsureLocCacheLanguageCurrent();
            var smallFont = GUIStyle.SmallFont ?? GUIStyle.Font;
            if (smallFont == null || GUI.WhiteTexture == null) { return; }

            bool isAiming = character.IsKeyDown(InputType.Aim);
            var candidate = ExteriorMountPatches.EvaluateTurretAddonInstall(moduleItem, character, character.CursorWorldPosition);
            ushort targetId = candidate.TargetTurret?.ID ?? 0;
            int reasonInt = (int)candidate.Reason;

            bool dirty =
                _turretPromptCacheMode != 1 ||
                _turretPromptCacheItemId != moduleItem.ID ||
                _turretPromptCacheTargetId != targetId ||
                _turretPromptCacheReason != reasonInt ||
                _turretPromptCacheAiming != isAiming ||
                _turretPromptCacheLocalized == null;

            if (dirty)
            {
                _turretPromptCacheMode = 1;
                _turretPromptCacheItemId = moduleItem.ID;
                _turretPromptCacheTargetId = targetId;
                _turretPromptCacheReason = reasonInt;
                _turretPromptCacheAiming = isAiming;

                string turretName = candidate.TargetTurret?.Name
                    ?? candidate.InteractAnchor?.Name
                    ?? GetLoc("shield.turretaddon.turretfallback", "turret");
                string reqSize = moduleTier == TurretAddonTier.Large
                    ? GetLoc("shield.turretaddon.tier.large", "Heavy")
                    : GetLoc("shield.turretaddon.tier.small", "Small");

                string rawTemplate;
                switch (candidate.Reason)
                {
                    case ExteriorMountPatches.TurretAddonInstallReason.Ready:
                        _turretPromptCacheAccent = UiMarineTeal;
                        rawTemplate = GetLoc(
                                "shield.turretaddon.install.ready",
                                "READY — Hold [[aim]] + [[shoot]] to install Bastion Shield on [turret]")
                            .Replace("[turret]", turretName, StringComparison.Ordinal);
                        break;
                    case ExteriorMountPatches.TurretAddonInstallReason.WrongTurretSize:
                        _turretPromptCacheAccent = UiOrange;
                        rawTemplate = GetLoc(
                                "shield.turretaddon.install.wrongsize",
                                "Wrong turret size — requires a [size] weapon turret")
                            .Replace("[size]", reqSize, StringComparison.Ordinal);
                        break;
                    case ExteriorMountPatches.TurretAddonInstallReason.AlreadyInstalled:
                        _turretPromptCacheAccent = UiOrange;
                        rawTemplate = GetLoc(
                            "shield.turretaddon.install.alreadyinstalled",
                            "Bastion Shield already installed on this turret");
                        break;
                    case ExteriorMountPatches.TurretAddonInstallReason.EmptyHardpoint:
                        _turretPromptCacheAccent = UiOrange;
                        rawTemplate = GetLoc(
                            "shield.turretaddon.install.emptyhardpoint",
                            "Install a weapon on this hardpoint before attaching a Bastion Shield");
                        break;
                    case ExteriorMountPatches.TurretAddonInstallReason.HostileTeam:
                        _turretPromptCacheAccent = UiRed;
                        rawTemplate = GetLoc(
                            "shield.turretaddon.install.hostile",
                            "Cannot install on a hostile submarine turret");
                        break;
                    case ExteriorMountPatches.TurretAddonInstallReason.BrokenTarget:
                        _turretPromptCacheAccent = UiOrange;
                        rawTemplate = GetLoc(
                            "shield.turretaddon.install.broken",
                            "Repair turret before installing Bastion Shield");
                        break;
                    default:
                        _turretPromptCacheAccent = isAiming ? UiOrange : UiBlue;
                        rawTemplate = GetLoc(
                            "shield.turretaddon.install.notarget",
                            "Bastion Turret Shield: Approach a turret (EVA) or its periscope/loader, then hold [[aim]] + [[shoot]] to install");
                        break;
                }

                try
                {
                    _turretPromptCacheLocalized = TextManager.ParseInputTypes(rawTemplate, useColorHighlight: false);
                    _turretPromptCacheResolved = _turretPromptCacheLocalized?.Value ?? rawTemplate;
                }
                catch
                {
                    _turretPromptCacheLocalized = null;
                    _turretPromptCacheResolved = rawTemplate;
                }
                _turretPromptCacheMaxW = int.MinValue;
            }
            else if (_turretPromptCacheLocalized != null)
            {
                _turretPromptCacheResolved = _turretPromptCacheLocalized.Value;
            }

            if (string.IsNullOrEmpty(_turretPromptCacheResolved)) { return; }

            Color textCol = candidate.IsReady
                ? _turretPromptCacheAccent
                : (isAiming ? Color.Lerp(UiTextNormal, _turretPromptCacheAccent, 0.50f) : UiTextNormal);
            DrawCachedTurretPromptPill(sb, smallFont, _turretPromptCacheResolved, _turretPromptCacheAccent, textCol, progress01: 0f);
        }

        private static void DrawTurretAddonDetachHud(
            SpriteBatch sb,
            Item wrenchItem,
            Character character)
        {
            EnsureLocCacheLanguageCurrent();
            var smallFont = GUIStyle.SmallFont ?? GUIStyle.Font;
            if (smallFont == null || GUI.WhiteTexture == null) { return; }

            var candidate = ExteriorMountPatches.EvaluateTurretAddonDetach(wrenchItem, character, character.CursorWorldPosition);
            if (candidate.TargetTurret == null ||
                candidate.Reason == ExteriorMountPatches.TurretAddonDetachReason.NoEquippedTurretInRange ||
                candidate.Reason == ExteriorMountPatches.TurretAddonDetachReason.InvalidTool)
            {
                return;
            }

            bool isAiming = character.IsKeyDown(InputType.Aim);
            float progress = Math.Clamp(ExteriorMountPatches.GetWrenchDetachProgress(character), 0f, 1f);

            // Suppress non-actionable block warnings unless the player is actively aiming with the wrench
            if (!candidate.IsReady && !isAiming && progress <= 0.01f)
            {
                return;
            }

            ushort targetId = candidate.TargetTurret.ID;
            int reasonInt = (int)candidate.Reason;
            int pctInt = progress > 0.01f ? (int)MathF.Round(progress * 100f) : -1;

            bool dirty =
                _turretPromptCacheMode != 2 ||
                _turretPromptCacheItemId != wrenchItem.ID ||
                _turretPromptCacheTargetId != targetId ||
                _turretPromptCacheReason != reasonInt ||
                _turretPromptCachePct != pctInt ||
                _turretPromptCacheAiming != isAiming ||
                _turretPromptCacheLocalized == null;

            if (dirty)
            {
                _turretPromptCacheMode = 2;
                _turretPromptCacheItemId = wrenchItem.ID;
                _turretPromptCacheTargetId = targetId;
                _turretPromptCacheReason = reasonInt;
                _turretPromptCachePct = pctInt;
                _turretPromptCacheAiming = isAiming;

                string turretName = candidate.TargetTurret.Name ?? GetLoc("shield.turretaddon.turretfallback", "turret");
                string rawTemplate;
                if (pctInt >= 0)
                {
                    _turretPromptCacheAccent = UiBlue;
                    rawTemplate = GetLoc(
                            "shield.turretaddon.detach.progress",
                            "Detaching Bastion Shield from [turret]… [pct]%")
                        .Replace("[turret]", turretName, StringComparison.Ordinal)
                        .Replace("[pct]", pctInt.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
                }
                else if (candidate.IsReady)
                {
                    _turretPromptCacheAccent = UiOrange;
                    rawTemplate = GetLoc(
                            "shield.turretaddon.detach.ready",
                            "Hold [[aim]] + [[shoot]] to detach Bastion Shield from [turret]")
                        .Replace("[turret]", turretName, StringComparison.Ordinal);
                }
                else if (candidate.Reason == ExteriorMountPatches.TurretAddonDetachReason.HostileTeam)
                {
                    _turretPromptCacheAccent = UiRed;
                    rawTemplate = GetLoc(
                        "shield.turretaddon.install.hostile",
                        "Cannot modify a hostile submarine turret");
                }
                else
                {
                    _turretPromptCacheAccent = UiOrange;
                    rawTemplate = GetLoc(
                        "shield.turretaddon.detach.locked",
                        "Cannot detach Bastion Shield while rewiring is locked");
                }

                try
                {
                    _turretPromptCacheLocalized = TextManager.ParseInputTypes(rawTemplate, useColorHighlight: false);
                    _turretPromptCacheResolved = _turretPromptCacheLocalized?.Value ?? rawTemplate;
                }
                catch
                {
                    _turretPromptCacheLocalized = null;
                    _turretPromptCacheResolved = rawTemplate;
                }
                _turretPromptCacheMaxW = int.MinValue;
            }
            else if (_turretPromptCacheLocalized != null)
            {
                _turretPromptCacheResolved = _turretPromptCacheLocalized.Value;
            }

            if (string.IsNullOrEmpty(_turretPromptCacheResolved)) { return; }

            Color textCol = pctInt >= 0 ? UiTextBright : Color.Lerp(UiTextNormal, _turretPromptCacheAccent, 0.40f);
            DrawCachedTurretPromptPill(sb, smallFont, _turretPromptCacheResolved, _turretPromptCacheAccent, textCol, progress);
        }

        private static void DrawCachedTurretPromptPill(
            SpriteBatch sb,
            GUIFont smallFont,
            string promptText,
            Color accentCol,
            Color textCol,
            float progress01)
        {
            int padX = Math.Max(12, GUI.IntScale(14f));
            int padY = Math.Max(7, GUI.IntScale(8f));
            int indicatorW = Math.Max(4, GUI.IntScale(4f));
            int indicatorGap = Math.Max(8, GUI.IntScale(9f));
            int maxScreenW = Math.Max(260, GameMain.GraphicsWidth - 32);

            int maxTextW = Math.Max(140, maxScreenW - padX * 2 - indicatorW - indicatorGap);
            if (maxTextW != _turretPromptCacheMaxW || !string.Equals(promptText, _turretPromptCacheDisplaySrc, StringComparison.Ordinal))
            {
                _turretPromptCacheMaxW = maxTextW;
                _turretPromptCacheDisplaySrc = promptText;
                _turretPromptCacheDisplay = smallFont.MeasureString(promptText).X <= maxTextW
                    ? promptText
                    : TruncateToFitFont(smallFont, promptText, maxTextW);
                _turretPromptCacheDisplaySize = smallFont.MeasureString(_turretPromptCacheDisplay);
            }

            string displayText = _turretPromptCacheDisplay;
            Vector2 textSz = _turretPromptCacheDisplaySize;
            int barExtraH = progress01 > 0.01f ? Math.Max(6, GUI.IntScale(7f)) : 0;
            int pillW = Math.Min(maxScreenW, (int)MathF.Ceiling(textSz.X) + padX * 2 + indicatorW + indicatorGap);
            int pillH = (int)MathF.Ceiling(textSz.Y) + padY * 2 + 2 + barExtraH;

            int bottomMargin = Math.Max(118, GUI.IntScale(128f));
            int pillX = (GameMain.GraphicsWidth - pillW) / 2;
            int pillY = Math.Max(12, GameMain.GraphicsHeight - pillH - bottomMargin);
            var pillRect = new Rectangle(pillX, pillY, pillW, pillH);

            DrawNativeStyledFrame(sb, ref Instance!._retrofitPromptFrame, pillRect, "GUIToolTip", Color.White);

            int pipH = Math.Max(8, pillRect.Height - padY * 2);
            DrawHudFilledRect(
                sb,
                new Rectangle(pillRect.X + padX, pillRect.Y + (pillRect.Height - pipH) / 2, indicatorW, pipH),
                accentCol);

            Vector2 textPos = new Vector2(
                pillRect.X + padX + indicatorW + indicatorGap,
                pillRect.Y + padY);
            GUI.DrawString(sb, textPos + Vector2.One, displayText, Color.Black * 0.85f, font: smallFont);
            GUI.DrawString(sb, textPos, displayText, textCol, font: smallFont);

            if (progress01 > 0.01f)
            {
                int trackX = pillRect.X + padX + indicatorW + indicatorGap;
                int trackW = Math.Max(40, pillRect.Right - padX - trackX);
                int trackH = Math.Max(3, GUI.IntScale(4f));
                int trackY = pillRect.Bottom - padY - trackH + 2;
                DrawHudFilledRect(sb, new Rectangle(trackX, trackY, trackW, trackH), Color.Black * 0.65f);
                int fillW = (int)MathF.Round(trackW * Math.Clamp(progress01, 0f, 1f));
                if (fillW > 0)
                {
                    DrawHudFilledRect(sb, new Rectangle(trackX, trackY, fillW, trackH), accentCol);
                }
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

        // ---- Harmony Postfix: Controller.AddToGUIUpdateList (Interactive Docked Periscope Weapon-Turret Shield Pod) ----

        private static void ControllerAddToGuiUpdateListPostfix(Controller __instance, int order)
        {
            var inst = Instance;
            if (inst == null || __instance == null || GUI.DisableHUD) { return; }
            if (Screen.Selected != GameMain.GameScreen) { return; }

            Character? character = Character.Controlled;
            if (character == null || character.Removed || character.IsDead) { return; }

            Item? turretItem = __instance.focusTarget;
            if (turretItem == null || turretItem.Removed || !ReferenceEquals(character.ViewTarget, turretItem)) { return; }

            Turret? turret = turretItem.GetComponent<Turret>();
            if (turret == null || !ShieldStateStore.IsTurretShieldAddon(turretItem)) { return; }

            var state = ShieldStateStore.GetOrCreate(turretItem);
            if (state == null || !state.IsTurretAddon) { return; }

            try
            {
                inst.UpdateAndRegisterTurretShieldPod(__instance.Item, turretItem, turret, state, order);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.TurretPodGui", "ShieldInterfaceHud Turret Shield Pod GUI error", ex);
            }
        }

        private void EnsureTurretShieldPodWidgets()
        {
            if (_turretPodFrame != null) { return; }

            int initW = Math.Max(184, GUI.IntScale(210f));
            int initH = Math.Max(46, GUI.IntScale(50f));

            var podFrame = new GUIFrame(new RectTransform(new Point(initW, initH)), style: "InnerFrameDark")
            {
                CanBeFocused = true
            };

            var toggleBtn = new GUIButton(
                new RectTransform(new Vector2(0.42f, 0.80f), podFrame.RectTransform, Anchor.CenterLeft)
                {
                    AbsoluteOffset = new Point(Math.Max(5, GUI.IntScale(6f)), 0)
                },
                string.Empty,
                style: "GUIButtonSmallFreeScale")
            {
                ClickSound = GUISoundType.UISwitch
            };
            toggleBtn.OnClicked = (_, _) => HandleTurretPodToggleClicked();

            int ledSz = Math.Max(11, GUI.IntScale(12f));
            var toggleLed = CreateIndicatorLed(
                new RectTransform(new Point(ledSz, ledSz), toggleBtn.RectTransform, Anchor.CenterLeft)
                {
                    AbsoluteOffset = new Point(Math.Max(4, GUI.IntScale(5f)), 0)
                },
                "IndicatorLightPower");

            int iconSz = Math.Max(15, GUI.IntScale(17f));
            var iconComp = new GUICustomComponent(
                new RectTransform(new Point(iconSz, iconSz), toggleBtn.RectTransform, Anchor.CenterLeft)
                {
                    AbsoluteOffset = new Point(Math.Max(17, GUI.IntScale(19f)), 0)
                },
                onDraw: DrawTurretPodShieldIcon)
            {
                CanBeFocused = false
            };

            var toggleLabel = new GUITextBlock(
                new RectTransform(new Vector2(0.46f, 0.90f), toggleBtn.RectTransform, Anchor.CenterRight)
                {
                    AbsoluteOffset = new Point(Math.Max(4, GUI.IntScale(5f)), 0)
                },
                "OFF",
                textColor: UiMutedWarm,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.CenterRight)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            var rightCol = new GUIFrame(
                new RectTransform(new Vector2(0.50f, 0.80f), podFrame.RectTransform, Anchor.CenterRight)
                {
                    AbsoluteOffset = new Point(Math.Max(5, GUI.IntScale(6f)), 0)
                },
                style: null)
            {
                CanBeFocused = false
            };

            var statusLabel = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.48f), rightCol.RectTransform, Anchor.TopCenter),
                "SHIELD",
                textColor: UiTextNormal,
                font: GUIStyle.SmallFont ?? GUIStyle.Font,
                textAlignment: Alignment.CenterLeft)
            {
                Padding = Vector4.Zero,
                AutoScaleHorizontal = true,
                AutoScaleVertical = true,
                CanBeFocused = false
            };

            var integrityBar = new GUIProgressBar(
                new RectTransform(new Vector2(1.0f, 0.46f), rightCol.RectTransform, Anchor.BottomCenter),
                barSize: 1.0f,
                color: UiBlue,
                style: "GUIProgressBar",
                showFrame: true)
            {
                CanBeFocused = true
            };

            _turretPodFrame = podFrame;
            _turretToggleButton = toggleBtn;
            _turretToggleLed = toggleLed;
            _turretIconDrawComp = iconComp;
            _turretToggleLabel = toggleLabel;
            _turretStatusLabel = statusLabel;
            _turretIntegrityBar = integrityBar;
        }

        private void DrawTurretPodShieldIcon(SpriteBatch sb, GUICustomComponent comp)
        {
            Texture2D? atlas = ShieldWorldRenderer.Instance?.UiAtlasTexture;
            if (atlas == null || atlas.IsDisposed || comp == null) { return; }
            Rectangle dst = comp.Rect;
            if (dst.Width <= 0 || dst.Height <= 0) { return; }

            sb.Draw(
                atlas,
                dst,
                ShieldWorldRenderer.RectDirectionalShieldIcon,
                _turretIconTint);
        }

        private bool HandleTurretPodToggleClicked()
        {
            Item? periscope = _activePeriscopeItem;
            Item? turret = _activeTurretItem;
            if (periscope == null || periscope.Removed || turret == null || turret.Removed) { return false; }

            return TryTogglePeriscopeTurretShieldFromHotkey(periscope, turret, out _);
        }

        internal bool TryTogglePeriscopeTurretShieldFromHotkey(Item periscope, Item turret, out bool nextEnabled)
        {
            nextEnabled = false;
            if (periscope == null || periscope.Removed || turret == null || turret.Removed) { return false; }

            var state = ShieldStateStore.GetOrCreate(turret);
            if (state == null || !state.IsTurretAddon) { return false; }

            double now = Timing.TotalTime;
            bool sameActive = ReferenceEquals(_activeTurretItem, turret);
            bool curEnabled = (sameActive && now < _turretToggleLockUntil)
                ? _turretToggleOptimisticEnabled
                : state.IsEnabled;
            nextEnabled = !curEnabled;

            _activePeriscopeItem = periscope;
            _activeTurretItem = turret;
            _turretToggleOptimisticEnabled = nextEnabled;
            _turretToggleLockUntil = now + SwitchPostClickGuardSec;

            if (_turretToggleButton != null) { _turretToggleButton.Selected = nextEnabled; }
            SetLedState(_turretToggleLed, nextEnabled);

            return ShieldClientNet.SendPeriscopeTurretShieldToggle(periscope, turret, nextEnabled);
        }

        private static string FormatTurretAddonControlHint()
        {
            string keyLabel = ShieldDefinitions.GetTurretShieldToggleKeyDisplay();
            if (!string.IsNullOrEmpty(keyLabel))
            {
                string tpl = GetLoc("shield.periscope.hint.addon", "[{key}] / Click: Toggle Shield");
                return tpl.Replace("{key}", keyLabel, StringComparison.Ordinal);
            }
            return GetLoc("shield.periscope.hint.addon.clickonly", "Click: Toggle Shield");
        }

        private static Rectangle ComputeDockedTurretShieldPodRect(Turret turret, bool showNumeric)
        {
            int screenW = Math.Max(640, GameMain.GraphicsWidth);
            int screenH = Math.Max(480, GameMain.GraphicsHeight);
            int gapX = Math.Max(7, GUI.IntScale(8f));
            int podW = Math.Clamp(GUI.IntScale(showNumeric ? 222f : 204f), 180, 260);
            int podH = Math.Max(44, GUI.IntScale(showNumeric ? 52f : 48f));

            Rectangle anchorRect;
            if (turret.powerIndicator != null && turret.powerIndicator.Rect.Width > 20 && turret.powerIndicator.Rect.Height > 8)
            {
                anchorRect = turret.powerIndicator.Rect;
            }
            else
            {
                int fallbackW = Math.Max(100, (int)(screenW * 0.18f));
                int fallbackH = Math.Max(20, (int)(screenH * 0.03f));
                int fallbackBottom = screenH - Math.Max(8, (int)(screenH * 0.01f));
                anchorRect = new Rectangle((screenW - fallbackW) / 2, fallbackBottom - fallbackH, fallbackW, fallbackH);
            }

            int x = anchorRect.Right + gapX;
            if (x + podW > screenW - 8)
            {
                // Fallback to left of powerIndicator if somehow cramped on ultra-narrow windows
                int altX = anchorRect.Left - gapX - podW;
                x = altX >= 8 ? altX : Math.Max(8, screenW - podW - 8);
            }
            int y = Math.Clamp(anchorRect.Bottom - podH, 8, Math.Max(8, screenH - podH - 8));
            return new Rectangle(x, y, podW, podH);
        }

        private void UpdateAndRegisterTurretShieldPod(
            Item? periscopeItem,
            Item turretItem,
            Turret turret,
            ShieldRuntimeState state,
            int order)
        {
            EnsureLocCacheLanguageCurrent();
            EnsureTurretShieldPodWidgets();
            if (_turretPodFrame == null) { return; }

            _activePeriscopeItem = periscopeItem;
            _activeTurretItem = turretItem;

            double now = Timing.TotalTime;
            bool showNumeric = ShieldDefinitions.Settings.ShowNumericReadouts;

            if (turretItem.ID != _turretPodCacheItemId || (now - _turretPodLastDrawTime) > 0.5)
            {
                ResetTurretPodHudCache();
                _turretToggleLockUntil = 0.0;
                _turretToggleOptimisticEnabled = false;
                _turretPodCacheItemId = turretItem.ID;
                _turretPodMountTime = now;
            }
            _turretPodLastDrawTime = now;

            Rectangle podRect = ComputeDockedTurretShieldPodRect(turret, showNumeric);
            _turretPodLastRect = podRect;

            var rt = _turretPodFrame.RectTransform;
            if (rt.NonScaledSize.X != podRect.Width || rt.NonScaledSize.Y != podRect.Height ||
                rt.AbsoluteOffset.X != podRect.X || rt.AbsoluteOffset.Y != podRect.Y)
            {
                rt.NonScaledSize = new Point(podRect.Width, podRect.Height);
                rt.AbsoluteOffset = new Point(podRect.X, podRect.Y);
                rt.RecalculateAll(resize: true, scale: false, withChildren: true);
            }

            bool displayEnabled = now < _turretToggleLockUntil
                ? _turretToggleOptimisticEnabled
                : state.IsEnabled;

            if (_turretToggleButton != null)
            {
                _turretToggleButton.Selected = displayEnabled;
            }
            SetLedState(_turretToggleLed, displayEnabled);

            var status = state.GetStatusKind();
            float lockoutRem = ResolveRemainingLockoutSec(state, status);
            int lockoutTenths = lockoutRem > 0.05f ? (int)MathF.Ceiling(lockoutRem * 10f) : 0;

            Color stateColor = GetIntegrityBarColor(state, status);
            _turretIconTint = displayEnabled ? stateColor : UiMutedWarm * 0.72f;

            // Button short ON/OFF label (integer-key cached)
            int btnKey = (displayEnabled ? 1 : 0) | (_locVersion << 2);
            if (btnKey != _turretPodCacheBtnKey)
            {
                _turretPodCacheBtnKey = btnKey;
                _turretPodCacheBtnText = displayEnabled
                    ? GetLoc("shield.ui.on", "ON")
                    : GetLoc("shield.ui.off", "OFF");
                if (_turretToggleLabel != null)
                {
                    _turretToggleLabel.Text = _turretPodCacheBtnText;
                    _turretToggleLabel.TextColor = displayEnabled ? UiTextBright : UiMutedWarm;
                }
            }
            else if (_turretToggleLabel != null)
            {
                Color targetBtnCol = displayEnabled ? UiTextBright : UiMutedWarm;
                if (_turretToggleLabel.TextColor != targetBtnCol)
                {
                    _turretToggleLabel.TextColor = targetBtnCol;
                }
            }

            // Right header: quiet "SHIELD" (or "+400 kW" when ShowNumericReadouts) normally; fault badge ONLY on fault
            bool isFault =
                status == ShieldStatusKind.Collapsed ||
                status == ShieldStatusKind.EmpDisrupted ||
                status == ShieldStatusKind.LowVoltage;
            float kw = ResolveDisplayPowerKw(turretItem, state);
            int kwInt = (int)Math.Round(kw);
            long headerKey = ((long)_locVersion << 40)
                | ((long)(showNumeric ? 1 : 0) << 39)
                | ((long)(isFault ? 1 : 0) << 38)
                | ((long)(displayEnabled ? 1 : 0) << 37)
                | ((long)((int)status & 0x1F) << 32)
                | ((long)(lockoutTenths & 0xFFFF) << 16)
                | (long)(kwInt & 0xFFFF);

            if (headerKey != _turretPodCacheHeaderKey)
            {
                _turretPodCacheHeaderKey = headerKey;
                Color headerCol;
                if (isFault)
                {
                    _turretPodCacheHeaderText = FormatPeriscopeStatusBadge(status, lockoutTenths, showTimers: lockoutTenths > 0, out headerCol);
                }
                else if (showNumeric && displayEnabled && kwInt > 0)
                {
                    string kwUnit = GetLoc("kilowatt", "kW");
                    _turretPodCacheHeaderText = $"+{kwInt.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}";
                    headerCol = UiTextNormal;
                }
                else
                {
                    _turretPodCacheHeaderText = GetLoc("shield.turretaddon.hud.label", "SHIELD");
                    headerCol = displayEnabled ? UiTextNormal : UiMutedWarm;
                }

                if (_turretStatusLabel != null)
                {
                    _turretStatusLabel.Text = _turretPodCacheHeaderText;
                    _turretStatusLabel.TextColor = headerCol;
                }
            }

            // Native Integrity Progress Bar
            float pct = state.NormalizedCharge;
            if (_turretIntegrityBar != null)
            {
                _turretIntegrityBar.BarSize = pct;
                _turretIntegrityBar.Color = stateColor;
            }

            // Rich hover tooltip (exact HP/MaxHP, live +kW load, crafted quality tier, dynamic hotkey / click & rebind hint) — integer-key cached
            int hpInt = (int)Math.Round(state.CurrentHp);
            int maxHpInt = (int)Math.Round(state.MaxHp);
            int pctInt = (int)Math.Round(pct * 100f);
            int turretQuality = Math.Clamp(state.TurretAddonQuality, 0, 3);
            string turretKeyDisplay = ShieldDefinitions.GetTurretShieldToggleKeyDisplay();
            int keyHash = string.IsNullOrEmpty(turretKeyDisplay) ? 0 : StringComparer.Ordinal.GetHashCode(turretKeyDisplay);
            long tipKey = (((long)_locVersion << 46)
                | ((long)(turretQuality & 0x3) << 44)
                | ((long)(hpInt & 0x7FFF) << 29)
                | ((long)(maxHpInt & 0x7FFF) << 14)
                | ((long)(kwInt & 0x1FFF) << 1)
                | (long)(displayEnabled ? 1 : 0)) ^ ((long)keyHash << 1);

            if (tipKey != _turretPodCacheTipKey)
            {
                _turretPodCacheTipKey = tipKey;
                string kwUnit = GetLoc("kilowatt", "kW");
                string title = GetLoc("shield.ui.turretaddon.suffix", "Bastion Shield");
                string hint = FormatTurretAddonControlHint();
                string rebindHint = GetLoc("shield.ui.rebindhint", "Rebind in Settings → Mod Settings");
                string powerPart = displayEnabled && kwInt > 0
                    ? $" · +{kwInt.ToString("N0", CultureInfo.InvariantCulture)} {kwUnit}"
                    : string.Empty;
                string qualityPart = turretQuality > 0
                    ? $"\n{FormatSubmarineQualitySummary(turretQuality)}"
                    : string.Empty;
                _turretPodCacheTipText = $"{title}: {hpInt.ToString("N0", CultureInfo.InvariantCulture)} / {maxHpInt.ToString("N0", CultureInfo.InvariantCulture)} ({pctInt}%){powerPart}{qualityPart}\n{hint}\n{rebindHint}";

                _turretPodFrame.ToolTip = _turretPodCacheTipText;
                if (_turretToggleButton != null) { _turretToggleButton.ToolTip = _turretPodCacheTipText; }
                if (_turretIntegrityBar != null) { _turretIntegrityBar.ToolTip = _turretPodCacheTipText; }
            }

            // Register with Barotrauma's native GUI pipeline so GUI.Draw renders it ONCE,
            // hover unhides the cursor + hides crosshair, tooltips render natively, and click blocks InputType.Shoot!
            _turretPodFrame.AddToGUIUpdateList(ignoreChildren: false, order: order);
        }

        private static void DrawPeriscopeTurretAddonHint(SpriteBatch sb, Item turretItem)
        {
            EnsureLocCacheLanguageCurrent();
            var smallFont = GUIStyle.SmallFont ?? GUIStyle.Font;
            if (smallFont == null || _turretPodLastRect.Width <= 0) { return; }

            double now = Timing.TotalTime;
            if (turretItem.ID != _turretPodCacheItemId)
            {
                _turretPodCacheItemId = turretItem.ID;
                _turretPodMountTime = now;
            }
            _turretPodLastDrawTime = now;

            double mountAge = Math.Max(0.0, now - _turretPodMountTime);
            float hintAlpha = mountAge < PeriscopeHintFadeStartSec
                ? 0.85f
                : (mountAge < PeriscopeHintFadeEndSec
                    ? 0.85f * (float)(1.0 - (mountAge - PeriscopeHintFadeStartSec) / (PeriscopeHintFadeEndSec - PeriscopeHintFadeStartSec))
                    : 0f);
            if (hintAlpha <= 0.02f) { return; }

            string hintText = FormatTurretAddonControlHint();
            if (string.IsNullOrEmpty(hintText)) { return; }

            int maxHintW = Math.Max(_turretPodLastRect.Width + 40, 220);
            if (maxHintW != _turretPodHintAvailW || !string.Equals(hintText, _turretPodHintRaw, StringComparison.Ordinal))
            {
                _turretPodHintAvailW = maxHintW;
                _turretPodHintRaw = hintText;
                _turretPodHintDisplay = TruncateToFitFont(smallFont, hintText, maxHintW);
                _turretPodHintDisplaySize = smallFont.MeasureString(_turretPodHintDisplay);
            }

            float hintX = Math.Clamp(
                _turretPodLastRect.Center.X - _turretPodHintDisplaySize.X * 0.5f,
                8f,
                Math.Max(8f, GameMain.GraphicsWidth - _turretPodHintDisplaySize.X - 8f));
            float hintY = Math.Max(4f, _turretPodLastRect.Y - _turretPodHintDisplaySize.Y - 5f);
            Vector2 hintPos = new Vector2(hintX, hintY);

            GUI.DrawString(sb, hintPos + Vector2.One, _turretPodHintDisplay, Color.Black * (0.75f * hintAlpha), font: smallFont);
            GUI.DrawString(sb, hintPos, _turretPodHintDisplay, UiMutedWarm * hintAlpha, font: smallFont);
        }

        // ---- Harmony Postfix: Controller.DrawHUD (Periscope Bastion Turret Gunner HUD) ----

        private static void ControllerDrawHudPostfix(Controller __instance, SpriteBatch spriteBatch, Character character)
        {
            if (Instance == null || __instance == null || spriteBatch == null) { return; }
            if (character == null || character.Removed || !ReferenceEquals(character, Character.Controlled)) { return; }

            Item? emitterItem = __instance.focusTarget;
            if (emitterItem == null || emitterItem.Removed || !ReferenceEquals(character.ViewTarget, emitterItem)) { return; }

            // Equipped weapon turret: docked interactive Shield Pod is drawn natively via Controller.AddToGUIUpdateList;
            // only render the transient 4.2s fading control hint here (never draw legacy centered standalone HUD!).
            if (emitterItem.GetComponent<Turret>() != null && ShieldStateStore.IsTurretShieldAddon(emitterItem))
            {
                try
                {
                    DrawPeriscopeTurretAddonHint(spriteBatch, emitterItem);
                }
                catch (Exception ex)
                {
                    ClientShieldDrawUtils.LogThrottledClientWarning("ShieldInterfaceHud.TurretAddonHint", "ShieldInterfaceHud Periscope addon hint draw error", ex);
                }
                return;
            }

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

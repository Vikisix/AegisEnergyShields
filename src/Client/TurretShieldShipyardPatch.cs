using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using AegisEnergyShields.Patches;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-only Harmony patch on Barotrauma's Outpost Shipyard Customize tab
    /// (<see cref="UpgradeStore.CreateSwappableItemSlideDown"/> &amp; <see cref="UpgradeStore.SetSwapItemName"/>)
    /// that injects a native per-turret Bastion Shield retrofit Install/Remove card for any compatible
    /// small or heavy submarine weapon turret (and disabled guidance card for empty turret hardpoints).
    /// Zero vanilla XML overrides; cleans up all button delegates on <see cref="Stop"/> for ALC unload safety.
    /// </summary>
    internal static class TurretShieldShipyardPatch
    {
        private static readonly Identifier TagLargeTurretHardpoint = new Identifier("largeturrethardpoint");
        private static readonly Identifier TagLargeTurret = new Identifier("largeturret");
        private static readonly List<WeakReference<GUIButton>> TrackedButtons = new List<WeakReference<GUIButton>>(16);
        private static bool _registered;

        internal static MethodInfo? FindCreateSwappableItemSlideDownMethod() =>
            AccessTools.Method(typeof(UpgradeStore), "CreateSwappableItemSlideDown", new[] { typeof(GUIListBox), typeof(Item) });

        internal static MethodInfo? FindSetSwapItemNameMethod() =>
            AccessTools.Method(typeof(UpgradeStore), "SetSwapItemName", new[] { typeof(Item), typeof(GUITextBlock) });

        internal static void Register(Harmony harmony)
        {
            if (_registered) { return; }
            _registered = true;

            HarmonyTargetResolver.TryPatch(
                harmony,
                FindCreateSwappableItemSlideDownMethod(),
                typeof(TurretShieldShipyardPatch),
                "TurretShieldShipyardPatch: failed to locate UpgradeStore.CreateSwappableItemSlideDown(GUIListBox, Item).",
                postfix: nameof(CreateSwappableItemSlideDownPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony,
                FindSetSwapItemNameMethod(),
                typeof(TurretShieldShipyardPatch),
                "TurretShieldShipyardPatch: failed to locate UpgradeStore.SetSwapItemName(Item, GUITextBlock).",
                postfix: nameof(SetSwapItemNamePostfix));
        }

        internal static void Stop()
        {
            _registered = false;
            for (int i = 0; i < TrackedButtons.Count; i++)
            {
                if (TrackedButtons[i].TryGetTarget(out GUIButton? btn) && btn != null)
                {
                    try { btn.OnClicked = null; } catch { }
                }
            }
            TrackedButtons.Clear();
        }

        /// <summary>
        /// Requests a deferred refresh of the currently open Outpost Shipyard <see cref="UpgradeStore"/>
        /// after a turret Bastion Shield addon is installed or removed (SP immediate or MP sync arrival).
        /// </summary>
        internal static void NotifyTurretAddonChanged(UpgradeStore? explicitStore = null)
        {
            try
            {
                UpgradeStore? store = explicitStore ?? GameMain.GameSession?.Campaign?.CampaignUI?.UpgradeStore;
                store?.RequestRefresh(refreshUpgrades: false);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(
                    "TurretShieldShipyardPatch.Refresh",
                    "TurretShieldShipyardPatch failed to refresh UpgradeStore",
                    ex);
            }
        }

        private static void SetSwapItemNamePostfix(Item item, GUITextBlock itemNameLabel)
        {
            if (item == null || item.Removed || itemNameLabel == null) { return; }

            try
            {
                TurretAddonTier installedTier = ShieldStateStore.GetTurretAddonTier(item);
                if (installedTier == TurretAddonTier.None) { return; }
                if (item.PendingItemSwap != null && item.PendingItemSwap.Tags.Contains(Tags.Hardpoint)) { return; }

                string badge = GetLoc("shield.turretaddon.shipyard.badge", "[Shield]");
                string current = itemNameLabel.Text?.SanitizedValue ?? string.Empty;
                if (string.IsNullOrEmpty(badge) || current.Contains(badge, StringComparison.Ordinal))
                {
                    return;
                }

                string combined = string.IsNullOrEmpty(current) ? badge : $"{current} {badge}";
                try
                {
                    Color badgeCol = ShieldDefinitions.Settings.ColorblindSafeMode
                        ? new Color(86, 196, 240, 255)
                        : (Color)GUIStyle.Blue;
                    itemNameLabel.Text = RichString.Rich(
                        string.IsNullOrEmpty(current)
                            ? $"‖color:{badgeCol.ToStringHex()}‖{badge}‖color:end‖"
                            : $"{current} ‖color:{badgeCol.ToStringHex()}‖{badge}‖color:end‖");
                }
                catch
                {
                    itemNameLabel.Text = combined;
                }
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(
                    "TurretShieldShipyardPatch.SetSwapItemName",
                    "TurretShieldShipyardPatch.SetSwapItemName error",
                    ex);
            }
        }

        private static void CreateSwappableItemSlideDownPostfix(UpgradeStore __instance, GUIListBox parent, Item item)
        {
            if (__instance == null || parent?.Content == null || item == null || item.Removed) { return; }
            if (__instance.Campaign == null) { return; }

            // Vanilla CreateSwappableItemSlideDown early-returns without populating parent.Content
            // for secondary linked items in multi-linked swap groups; mirror that exact skip.
            if (parent.Content.CountChildren == 0) { return; }

            try
            {
                TurretAddonTier installedTier = ShieldStateStore.GetTurretAddonTier(item);
                if (installedTier != TurretAddonTier.None)
                {
                    InjectRemoveCard(__instance, parent, item, installedTier);
                }
                else
                {
                    InjectInstallCard(__instance, parent, item);
                }
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(
                    "TurretShieldShipyardPatch.SlideDown",
                    $"TurretShieldShipyardPatch slide-down injection failed on {item.Prefab?.Identifier}",
                    ex);
            }
        }

        private static void InjectInstallCard(UpgradeStore store, GUIListBox parent, Item item)
        {
            var quote = SubmarineShieldManager.EvaluateShipyardTurretAddonInstall(item, Character.Controlled);
            if (quote.Reason == SubmarineShieldManager.ShipyardTurretAddonBlockReason.InvalidTurret ||
                quote.Reason == SubmarineShieldManager.ShipyardTurretAddonBlockReason.NotInCampaign ||
                quote.Reason == SubmarineShieldManager.ShipyardTurretAddonBlockReason.NotDockedAtOutpost)
            {
                return;
            }

            TurretAddonTier tier = quote.Tier != TurretAddonTier.None
                ? quote.Tier
                : InferHardpointDisplayTier(item);

            ResolveModulePresentation(
                tier,
                out _,
                out Sprite? sprite,
                out ContentPackage? pkg,
                out ShieldDefinition? def);

            string tierLabel = FormatTierLabel(tier);
            string baseTitle = GetLoc("shield.turretaddon.shipyard.install", "Install Bastion Shield");
            string title = $"{baseTitle} ({tierLabel})";

            int displayPrice = quote.Price > 0
                ? quote.Price
                : (tier == TurretAddonTier.Large
                    ? ShieldDefinitions.TurretAddonLargeBasePrice
                    : ShieldDefinitions.TurretAddonSmallBasePrice);

            string specLine = FormatAddonSpecBody(def, tier);
            bool isMpClient = GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient;
            bool suppressClientWalletBlock = isMpClient &&
                quote.Reason == SubmarineShieldManager.ShipyardTurretAddonBlockReason.InsufficientFunds &&
                store.PlayerBalance >= displayPrice;
            string? blockTip = suppressClientWalletBlock ? null : FormatInstallBlockTooltip(quote.Reason, displayPrice);
            string body = string.IsNullOrEmpty(blockTip)
                ? specLine
                : $"{specLine}\n{blockTip}";

            AddHorizontalDivider(parent);

            Sprite? resolvedSprite = sprite ?? item.Prefab?.UpgradePreviewSprite ?? item.Prefab?.InventoryIcon ?? item.Prefab?.Sprite;
            UpgradeStore.UpgradeFrame card = UpgradeStore.CreateUpgradeEntry(
                new RectTransform(new Vector2(1f, 0.35f), parent.Content.RectTransform),
                resolvedSprite!,
                pkg,
                title,
                body,
                displayPrice,
                userData: null,
                addBuyButton: true,
                addProgressBar: false,
                buttonStyle: "StoreAddToCrateButton",
                upgradePrefab: null,
                currentLevel: 0);

            if (card.BuyButton.TryUnwrap(out var buyFrame) && buyFrame.BuyButton is { } buyBtn)
            {
                bool hasPermission = UpgradeStore.HasPermission;
                bool canExecute = (quote.CanExecute || suppressClientWalletBlock)
                    && hasPermission
                    && store.PlayerBalance >= displayPrice;
                buyBtn.Enabled = canExecute;

                if (!canExecute)
                {
                    if (!hasPermission)
                    {
                        buyBtn.ToolTip = GetLoc("shield.turretaddon.shipyard.nopermission", "No permission to modify submarine equipment");
                    }
                    else if (!string.IsNullOrEmpty(blockTip))
                    {
                        buyBtn.ToolTip = blockTip;
                    }
                    else if (store.PlayerBalance < displayPrice)
                    {
                        buyBtn.ToolTip = GetLoc("shield.turretaddon.shipyard.nofunds", "Insufficient marks");
                    }
                }
                else
                {
                    buyBtn.ToolTip = $"{title} ({displayPrice.ToString("N0", CultureInfo.InvariantCulture)} mk)";
                }

                Item capturedItem = item;
                TurretAddonTier capturedTier = tier;
                UpgradeStore capturedStore = store;
                buyBtn.OnClicked += (clickedBtn, _) =>
                {
                    if (capturedItem == null || capturedItem.Removed) { return false; }
                    bool ok = ShieldClientNet.SendShipyardTurretAddonInstall(capturedItem, capturedTier);
                    if (ok)
                    {
                        if (AegisShieldsMod.IsAuthoritative)
                        {
                            NotifyTurretAddonChanged(capturedStore);
                        }
                        else
                        {
                            clickedBtn.Enabled = false;
                        }
                    }
                    return ok;
                };
                TrackButton(buyBtn);
            }

            parent.RecalculateChildren();
            parent.UpdateScrollBarSize();
        }

        private static void InjectRemoveCard(UpgradeStore store, GUIListBox parent, Item item, TurretAddonTier installedTier)
        {
            var quote = SubmarineShieldManager.EvaluateShipyardTurretAddonRemove(item, Character.Controlled);
            if (quote.Reason == SubmarineShieldManager.ShipyardTurretAddonBlockReason.NotInCampaign ||
                quote.Reason == SubmarineShieldManager.ShipyardTurretAddonBlockReason.NotDockedAtOutpost)
            {
                return;
            }

            ResolveModulePresentation(
                installedTier,
                out _,
                out Sprite? sprite,
                out ContentPackage? pkg,
                out ShieldDefinition? def);

            int quality = Math.Clamp(ShieldStateStore.GetTurretAddonQuality(item), 0, 3);
            int capLvl = SubmarineShieldManager.GetUpgradeLevel(item, ShieldDefinitions.UpgradeIdCapacity);

            string tierLabel = FormatTierLabel(installedTier);
            string baseTitle = GetLoc("shield.turretaddon.shipyard.remove", "Remove Bastion Shield");
            string title = quality > 0
                ? $"{baseTitle} ({tierLabel} · {ShieldInterfaceHud.FormatQualityTierName(quality)})"
                : $"{baseTitle} ({tierLabel})";

            int refund = quote.RefundAmount > 0
                ? quote.RefundAmount
                : (int)MathF.Round((installedTier == TurretAddonTier.Large
                    ? ShieldDefinitions.TurretAddonLargeBasePrice
                    : ShieldDefinitions.TurretAddonSmallBasePrice) * ShieldDefinitions.TurretAddonShipyardRefundFraction);

            string refundStr = refund.ToString("N0", CultureInfo.InvariantCulture);
            string refundLine = GetLocWithVar("shield.turretaddon.shipyard.refund", "[refund]", refundStr, $"Refund: +{refundStr} mk");
            string specLine = FormatAddonSpecBody(def, installedTier, capLvl, quality);
            string body = quality > 0
                ? $"{specLine}\n{ShieldInterfaceHud.FormatSubmarineQualitySummary(quality)}\n{refundLine}"
                : $"{specLine}\n{refundLine}";

            AddHorizontalDivider(parent);

            Sprite? resolvedSprite = sprite ?? item.Prefab?.UpgradePreviewSprite ?? item.Prefab?.InventoryIcon ?? item.Prefab?.Sprite;
            UpgradeStore.UpgradeFrame card = UpgradeStore.CreateUpgradeEntry(
                new RectTransform(new Vector2(1f, 0.35f), parent.Content.RectTransform),
                resolvedSprite!,
                pkg,
                title,
                body,
                price: 0,
                userData: null,
                addBuyButton: true,
                addProgressBar: false,
                buttonStyle: "WeaponUninstallButton",
                upgradePrefab: null,
                currentLevel: 0);

            if (card.BuyButton.TryUnwrap(out var removeFrame) && removeFrame.BuyButton is { } removeBtn)
            {
                bool canExecute = quote.CanExecute && UpgradeStore.HasPermission;
                removeBtn.Enabled = canExecute;
                removeBtn.ToolTip = canExecute
                    ? $"{title} (+{refundStr} mk)"
                    : GetLoc("shield.turretaddon.shipyard.nopermission", "No permission to modify submarine equipment");

                Item capturedItem = item;
                UpgradeStore capturedStore = store;
                removeBtn.OnClicked += (clickedBtn, _) =>
                {
                    if (capturedItem == null || capturedItem.Removed) { return false; }
                    bool ok = ShieldClientNet.SendShipyardTurretAddonRemove(capturedItem);
                    if (ok)
                    {
                        if (AegisShieldsMod.IsAuthoritative)
                        {
                            NotifyTurretAddonChanged(capturedStore);
                        }
                        else
                        {
                            clickedBtn.Enabled = false;
                        }
                    }
                    return ok;
                };
                TrackButton(removeBtn);
            }

            parent.RecalculateChildren();
            parent.UpdateScrollBarSize();
        }

        private static void AddHorizontalDivider(GUIListBox parent)
        {
            var dividerHost = new GUIFrame(
                new RectTransform(new Vector2(1f, 0.1f), parent.Content.RectTransform),
                style: null)
            {
                CanBeFocused = false
            };
            _ = new GUIFrame(
                new RectTransform(new Vector2(0.8f, 0.5f), dividerHost.RectTransform, Anchor.Center),
                style: "HorizontalLine")
            {
                CanBeFocused = false
            };
        }

        private static void ResolveModulePresentation(
            TurretAddonTier tier,
            out ItemPrefab? modulePrefab,
            out Sprite? sprite,
            out ContentPackage? pkg,
            out ShieldDefinition? def)
        {
            string moduleId = ShieldDefinitions.GetTurretModuleItemId(tier);
            modulePrefab = !string.IsNullOrEmpty(moduleId)
                ? ItemPrefab.Find(null, new Identifier(moduleId))
                : null;
            sprite = modulePrefab?.UpgradePreviewSprite ?? modulePrefab?.InventoryIcon ?? modulePrefab?.Sprite;
            pkg = modulePrefab?.ContentPackage ?? AegisShieldsMod.OwnPackage;
            ShieldDefinitions.TryGetTurretAddonDefinition(tier, out def);
        }

        private static TurretAddonTier InferHardpointDisplayTier(Item item)
        {
            ItemPrefab? effectivePrefab = item.PendingItemSwap ?? item.Prefab;
            string id = effectivePrefab?.Identifier.Value ?? string.Empty;
            if (id.Contains("large", StringComparison.OrdinalIgnoreCase) ||
                item.HasTag(TagLargeTurretHardpoint) ||
                item.HasTag(TagLargeTurret))
            {
                return TurretAddonTier.Large;
            }
            return TurretAddonTier.Small;
        }

        private static string FormatTierLabel(TurretAddonTier tier) =>
            tier == TurretAddonTier.Large
                ? GetLoc("shield.turretaddon.tier.large", "Heavy")
                : GetLoc("shield.turretaddon.tier.small", "Small");

        private static string FormatAddonSpecBody(
            ShieldDefinition? def,
            TurretAddonTier tier,
            int capacityUpgradeLevel = 0,
            int itemQuality = 0)
        {
            int hp = def != null
                ? (int)MathF.Round(ShieldDefinitions.GetEffectiveMaxHp(
                    def,
                    hasFulguriumCell: false,
                    capacityUpgradeLevel: capacityUpgradeLevel,
                    itemQuality: itemQuality))
                : (tier == TurretAddonTier.Large ? 1050 : 550);
            int arc = def != null ? (int)MathF.Round(def.ArcWidthDegrees) : (tier == TurretAddonTier.Large ? 90 : 75);
            int sustainKw = def != null ? (int)MathF.Round(def.IdlePowerConsumptionKw) : (tier == TurretAddonTier.Large ? 700 : 400);
            int peakKw = def != null
                ? (int)MathF.Round(def.IdlePowerConsumptionKw + def.MaxRechargePowerKw)
                : (tier == TurretAddonTier.Large ? 1250 : 850);

            return $"{hp.ToString("N0", CultureInfo.InvariantCulture)} HP · {arc}° aimed arc · +{sustainKw} kW (+{peakKw} kW peak)";
        }

        private static string? FormatInstallBlockTooltip(SubmarineShieldManager.ShipyardTurretAddonBlockReason reason, int price)
        {
            return reason switch
            {
                SubmarineShieldManager.ShipyardTurretAddonBlockReason.EmptyHardpoint =>
                    GetLoc("shield.turretaddon.shipyard.emptyhardpoint", "Install a weapon on this hardpoint first"),
                SubmarineShieldManager.ShipyardTurretAddonBlockReason.TechOrBiomeLocked =>
                    GetLoc("shield.turretaddon.shipyard.locked", "Requires Europan Ridge / unlocked Bastion Turret Shield schematic"),
                SubmarineShieldManager.ShipyardTurretAddonBlockReason.NoPermission =>
                    GetLoc("shield.turretaddon.shipyard.nopermission", "No permission to modify submarine equipment"),
                SubmarineShieldManager.ShipyardTurretAddonBlockReason.InsufficientFunds =>
                    GetLoc("shield.turretaddon.shipyard.nofunds", $"Insufficient marks ({price.ToString("N0", CultureInfo.InvariantCulture)} mk required)"),
                SubmarineShieldManager.ShipyardTurretAddonBlockReason.AlreadyInstalled =>
                    GetLoc("shield.turretaddon.install.alreadyinstalled", "Bastion Shield already installed"),
                _ => null
            };
        }

        private static void TrackButton(GUIButton btn)
        {
            for (int i = TrackedButtons.Count - 1; i >= 0; i--)
            {
                if (!TrackedButtons[i].TryGetTarget(out GUIButton? existing) || existing == null)
                {
                    TrackedButtons.RemoveAt(i);
                }
            }
            TrackedButtons.Add(new WeakReference<GUIButton>(btn));
        }

        private static string GetLoc(string tag, string fallback)
        {
            try
            {
                string val = TextManager.Get(tag).Fallback(fallback).Value;
                if (!string.IsNullOrWhiteSpace(val)) { return val; }
            }
            catch { }
            return fallback;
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
    }
}

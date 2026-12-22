using System;
using System.Collections.Generic;
using System.Reflection;
using AegisEnergyShields.Patches;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-only QoL Harmony postfix on <see cref="ItemPrefab.GetTooltip(Character)"/> so outpost merchant
    /// shops (<c>Store.SetOwnedText</c>) display vanilla's localized <c>unlockedrecipe.true</c> (green) /
    /// <c>unlockedrecipe.false</c> (yellow) status line on consumable blueprint items before players buy them.
    /// Stateless and zero-allocation-cached for clean collectible ALC unload.
    /// </summary>
    internal static class BlueprintShopTooltipPatch
    {
        internal static MethodInfo? FindItemPrefabGetTooltipMethod() =>
            AccessTools.Method(typeof(ItemPrefab), nameof(ItemPrefab.GetTooltip), new[] { typeof(Character) });

        internal static void Register(Harmony harmony)
        {
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindItemPrefabGetTooltipMethod(),
                typeof(BlueprintShopTooltipPatch),
                "BlueprintShopTooltipPatch: failed to locate ItemPrefab.GetTooltip(Character).",
                postfix: nameof(ItemPrefabGetTooltipPostfix));
        }

        /// <summary>
        /// Pure helper returning true when every non-empty recipe identifier in <paramref name="recipeIds"/>
        /// is already known by <paramref name="character"/> (or the local client's team / Team1 in
        /// <paramref name="session"/> when no live character is controlled).
        /// </summary>
        internal static bool AreAllRecipesUnlocked(
            IReadOnlyList<Identifier>? recipeIds,
            GameSession? session,
            Character? character)
        {
            if (recipeIds == null || recipeIds.Count == 0 || session == null)
            {
                return false;
            }

            Character? effectiveChar = character ?? Character.Controlled;
            if (effectiveChar != null && effectiveChar.Removed)
            {
                effectiveChar = null;
            }

            CharacterTeamType fallbackTeam = CharacterTeamType.Team1;
            if (effectiveChar == null)
            {
                CharacterTeamType? clientTeam = GameMain.Client?.MyClient?.TeamID;
                if (clientTeam.HasValue && clientTeam.Value != CharacterTeamType.None)
                {
                    fallbackTeam = clientTeam.Value;
                }
            }

            bool sawAnyValidId = false;

            for (int i = 0; i < recipeIds.Count; i++)
            {
                Identifier id = recipeIds[i];
                if (id.IsEmpty) { continue; }
                sawAnyValidId = true;

                bool unlocked = false;
                if (effectiveChar != null)
                {
                    unlocked = effectiveChar.HasRecipeForItem(id);
                }
                else
                {
                    foreach (var entry in session.UnlockedRecipes)
                    {
                        if (entry.Item1 == fallbackTeam && entry.Item2 == id)
                        {
                            unlocked = true;
                            break;
                        }
                    }
                }

                if (!unlocked)
                {
                    return false;
                }
            }

            return sawAnyValidId;
        }

        /// <summary>
        /// Pure formatter appending the Barotrauma RichString color tag for learned/unlearned blueprint status.
        /// </summary>
        internal static string FormatBlueprintStatusSuffix(string? statusText, string? colorHex)
        {
            if (string.IsNullOrEmpty(statusText) || string.IsNullOrEmpty(colorHex))
            {
                return string.Empty;
            }
            return $"\n‖color:{colorHex}‖{statusText}‖color:end‖";
        }

        /// <summary>
        /// Pure idempotent tooltip combiner preventing duplicate learned/unlearned lines and avoiding
        /// a stray leading newline when <paramref name="existingTooltip"/> is empty.
        /// </summary>
        internal static string CombineTooltipWithBlueprintStatus(
            string existingTooltip,
            string? learnedText,
            string? unlearnedText,
            bool allUnlocked,
            string? colorHex)
        {
            string existing = existingTooltip ?? string.Empty;
            if ((!string.IsNullOrEmpty(learnedText) && existing.Contains(learnedText, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(unlearnedText) && existing.Contains(unlearnedText, StringComparison.Ordinal)))
            {
                return existing;
            }

            string? chosenText = allUnlocked ? learnedText : unlearnedText;
            string suffix = FormatBlueprintStatusSuffix(chosenText, colorHex);
            if (string.IsNullOrEmpty(suffix))
            {
                return existing;
            }

            return existing.Length == 0
                ? suffix.TrimStart('\n')
                : existing + suffix;
        }

        private static void ItemPrefabGetTooltipPostfix(ItemPrefab __instance, Character character, ref LocalizedString __result)
        {
            if (__instance == null) { return; }

            Identifier[]? recipeIds = __instance.UnlockedRecipeInToolTip;
            if (recipeIds == null || recipeIds.Length == 0) { return; }

            GameSession? session = GameMain.GameSession;
            if (session == null) { return; }

            try
            {
                string learnedText = TextManager.Get("unlockedrecipe.true").Value;
                string unlearnedText = TextManager.Get("unlockedrecipe.false").Value;
                string existing = __result?.Value ?? string.Empty;

                bool allUnlocked = AreAllRecipesUnlocked(recipeIds, session, character);
                Color statusColor = allUnlocked ? (Color)GUIStyle.Green : (Color)GUIStyle.Yellow;
                string combined = CombineTooltipWithBlueprintStatus(
                    existing,
                    learnedText,
                    unlearnedText,
                    allUnlocked,
                    statusColor.ToStringHex());

                if (!ReferenceEquals(combined, existing) && !string.Equals(combined, existing, StringComparison.Ordinal))
                {
                    __result = (LocalizedString)combined;
                }
            }
            catch
            {
                // Keep store tooltip rendering resilient under all UI states.
            }
        }
    }
}

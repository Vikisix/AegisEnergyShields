using System;
using System.Collections.Generic;
using System.Reflection;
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
            MethodInfo? target = FindItemPrefabGetTooltipMethod();
            if (target != null)
            {
                harmony.Patch(
                    target,
                    postfix: new HarmonyMethod(typeof(BlueprintShopTooltipPatch), nameof(ItemPrefabGetTooltipPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("BlueprintShopTooltipPatch: failed to locate ItemPrefab.GetTooltip(Character).");
            }
        }

        /// <summary>
        /// Pure helper returning true when every non-empty recipe identifier in <paramref name="recipeIds"/>
        /// is already known by <paramref name="character"/> (or Team1 in <paramref name="session"/> when no
        /// character is controlled).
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
                        if (entry.Item1 == CharacterTeamType.Team1 && entry.Item2 == id)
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
        /// Pure idempotent tooltip combiner preventing duplicate learned/unlearned lines.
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
            return string.IsNullOrEmpty(suffix) ? existing : existing + suffix;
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

                if ((!string.IsNullOrEmpty(learnedText) && existing.Contains(learnedText, StringComparison.Ordinal)) ||
                    (!string.IsNullOrEmpty(unlearnedText) && existing.Contains(unlearnedText, StringComparison.Ordinal)))
                {
                    return;
                }

                bool allUnlocked = AreAllRecipesUnlocked(recipeIds, session, character);
                string statusText = allUnlocked ? learnedText : unlearnedText;
                if (string.IsNullOrEmpty(statusText)) { return; }

                Color statusColor = allUnlocked ? (Color)GUIStyle.Green : (Color)GUIStyle.Yellow;
                string suffix = FormatBlueprintStatusSuffix(statusText, statusColor.ToStringHex());
                if (!string.IsNullOrEmpty(suffix))
                {
                    __result = (__result ?? (LocalizedString)string.Empty) + (LocalizedString)suffix;
                }
            }
            catch
            {
                // Keep store tooltip rendering resilient under all UI states.
            }
        }
    }
}

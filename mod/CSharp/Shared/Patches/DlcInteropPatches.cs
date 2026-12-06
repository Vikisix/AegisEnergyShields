using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Optional Home &amp; Harbor DLC C# interop module (<see cref="IAegisSharedModule"/>) with
    /// <b>ZERO</b> static references to <c>HomeAndHarbor</c> assemblies (100% reflection +
    /// <see cref="AccessTools.TypeByName"/>), guarded by <see cref="ShieldDefinitions.IsHomeAndHarborActive"/>:
    /// <list type="number">
    ///   <item>Appends <c>aegis_personal_shielding</c>, <c>aegis_hull_containment</c>, and <c>aegis_phase_shielding</c>
    ///         into <c>HomeAndHarbor.TechnologyTreePrefab</c>'s <c>Tiers</c> (<c>ImmutableArray&lt;TechnologyTier&gt;</c>)
    ///         without overriding <c>TechnologyTree.xml</c>.</item>
    ///   <item>Patches <c>HomeAndHarbor.ItemCatalog..ctor</c> to register our 6 <c>blueprint_*</c> devices into
    ///         <c>devicecatalog</c> (<c>categories</c>, <c>catalogItems</c>, <c>catalogPrefabs</c>) for seamless
    ///         in-campaign submarine &amp; outpost placement.</item>
    /// </list>
    /// </summary>
    public sealed class DlcInteropPatches : IAegisSharedModule
    {
        private sealed class CatalogEntrySpec
        {
            public readonly string CategoryId;
            public readonly string ItemId;
            public readonly string BlueprintId;
            public readonly int Cost;
            public readonly string RequiredResearch;
            public readonly int MaxPerSubmarine;
            public readonly int MaxPerOutpost;
            public readonly int MaxPerModule;
            public readonly bool AttachesToFloor;
            public readonly (string Item, int Amount)[] Resources;

            public CatalogEntrySpec(
                string categoryId,
                string itemId,
                string blueprintId,
                int cost,
                string requiredResearch,
                int maxPerSub,
                int maxPerOutpost,
                int maxPerModule,
                bool attachesToFloor,
                params (string Item, int Amount)[] resources)
            {
                CategoryId = categoryId;
                ItemId = itemId;
                BlueprintId = blueprintId;
                Cost = cost;
                RequiredResearch = requiredResearch;
                MaxPerSubmarine = maxPerSub;
                MaxPerOutpost = maxPerOutpost;
                MaxPerModule = maxPerModule;
                AttachesToFloor = attachesToFloor;
                Resources = resources;
            }
        }

        private static readonly (string TierId, int RowIndex, string TechId)[] TechTreeInjections =
        {
            ("advanced", 2, "aegis_personal_shielding"),
            ("alien", 2, "aegis_hull_containment"),
            ("alien", 3, "aegis_phase_shielding")
        };

        private static readonly CatalogEntrySpec[] DeviceCatalogEntries =
        {
            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubCore360,
                "blueprint_subshield_core_360",
                4800,
                "aegis_hull_containment",
                maxPerSub: 2,
                maxPerOutpost: 4,
                maxPerModule: 2,
                attachesToFloor: true,
                ("titaniumaluminiumalloy", 4),
                ("physicorium", 3),
                ("fulgurium", 3),
                ("fpgacircuit", 3)),

            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubBreachSeal,
                "blueprint_subshield_breachseal",
                1600,
                "aegis_hull_containment",
                maxPerSub: 6,
                maxPerOutpost: 10,
                maxPerModule: 4,
                attachesToFloor: false,
                ("titaniumaluminiumalloy", 2),
                ("physicorium", 2),
                ("fpgacircuit", 2)),

            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubPhaseEmp,
                "blueprint_subshield_phase_emp",
                6800,
                "aegis_phase_shielding",
                maxPerSub: 2,
                maxPerOutpost: 4,
                maxPerModule: 2,
                attachesToFloor: true,
                ("dementonite", 4),
                ("physicorium", 3),
                ("fulgurium", 4),
                ("fpgacircuit", 4)),

            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubCapacitor,
                "blueprint_subshield_capacitor",
                1400,
                "aegis_hull_containment",
                maxPerSub: 10,
                maxPerOutpost: 20,
                maxPerModule: 10,
                attachesToFloor: true,
                ("titaniumaluminiumalloy", 2),
                ("fulgurium", 2),
                ("copper", 4)),

            new CatalogEntrySpec(
                "security",
                ShieldDefinitions.IdSubConsole,
                "blueprint_subshield_console",
                1100,
                "aegis_hull_containment",
                maxPerSub: 4,
                maxPerOutpost: 8,
                maxPerModule: 4,
                attachesToFloor: false,
                ("fpgacircuit", 3),
                ("titaniumaluminiumalloy", 2),
                ("plastic", 2)),

            new CatalogEntrySpec(
                "security",
                ShieldDefinitions.IdSanctuaryDome,
                "blueprint_sanctuary_dome_projector",
                1200,
                "aegis_personal_shielding",
                maxPerSub: 6,
                maxPerOutpost: 12,
                maxPerModule: 4,
                attachesToFloor: true,
                ("titaniumaluminiumalloy", 2),
                ("physicorium", 1),
                ("fpgacircuit", 2))
        };

        private bool _catalogPatched;
        private bool _techTreeInjected;

        // Rollback snapshot for clean Home & Harbor TechnologyTree restoration in Stop()
        private object? _injectedTreePrefab;
        private FieldInfo? _injectedTiersField;
        private object? _originalTiersValue;
        private readonly List<(object TierObj, PropertyInfo RowsProp, object? OriginalRows)> _mutatedTierRows =
            new List<(object TierObj, PropertyInfo RowsProp, object? OriginalRows)>();

        public void Initialize(Harmony harmony)
        {
            if (!ShieldDefinitions.IsHomeAndHarborActive())
            {
                return;
            }

            TryPatchItemCatalog(harmony);
        }

        public void OnLoadCompleted()
        {
            if (!ShieldDefinitions.IsHomeAndHarborActive())
            {
                return;
            }

            if (!_catalogPatched && AegisShieldsMod.HarmonyInstance != null)
            {
                TryPatchItemCatalog(AegisShieldsMod.HarmonyInstance);
            }

            if (!_techTreeInjected)
            {
                InjectTechnologyTreeNodes();
            }
        }

        public void Stop()
        {
            RestoreTechnologyTreeNodes();
            _catalogPatched = false;
            _techTreeInjected = false;
        }

        private void RestoreTechnologyTreeNodes()
        {
            try
            {
                for (int i = _mutatedTierRows.Count - 1; i >= 0; i--)
                {
                    var (tierObj, rowsProp, origRows) = _mutatedTierRows[i];
                    rowsProp.SetValue(tierObj, origRows);
                }

                if (_injectedTreePrefab != null && _injectedTiersField != null && _originalTiersValue != null)
                {
                    _injectedTiersField.SetValue(_injectedTreePrefab, _originalTiersValue);
                    AegisShieldsMod.LogInfo("DlcInteropPatches: restored original Home & Harbor TechnologyTree on unload.");
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"DlcInteropPatches.RestoreTechnologyTreeNodes failed: {ex.Message}");
            }
            finally
            {
                _mutatedTierRows.Clear();
                _injectedTreePrefab = null;
                _injectedTiersField = null;
                _originalTiersValue = null;
            }
        }

        // ---- 1. HomeAndHarbor.TechnologyTreePrefab Reflection Injection ----

        private void InjectTechnologyTreeNodes()
        {
            try
            {
                Type? treeType = AccessTools.TypeByName("HomeAndHarbor.TechnologyTreePrefab");
                Type? tierType = AccessTools.TypeByName("HomeAndHarbor.TechnologyTier");
                Type? tierRowType = AccessTools.TypeByName("HomeAndHarbor.TierRow");

                if (treeType == null || tierType == null || tierRowType == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: HomeAndHarbor TechnologyTree types not found; skipping tech tree injection.");
                    return;
                }

                FieldInfo? prefabsField = AccessTools.Field(treeType, "Prefabs");
                object? prefabsObj = prefabsField?.GetValue(null);
                if (prefabsObj == null) { return; }

                // Locate "technologytree" singleton prefab inside PrefabCollection<TechnologyTreePrefab>
                object? treePrefab = null;
                MethodInfo? getItemMethod = AccessTools.Method(prefabsObj.GetType(), "get_Item", new[] { typeof(Identifier) });
                if (getItemMethod != null)
                {
                    try
                    {
                        treePrefab = getItemMethod.Invoke(prefabsObj, new object[] { new Identifier("technologytree") });
                    }
                    catch
                    {
                        treePrefab = null;
                    }
                }

                if (treePrefab == null && prefabsObj is IEnumerable enumerablePrefabs)
                {
                    foreach (object? candidate in enumerablePrefabs)
                    {
                        if (candidate != null)
                        {
                            treePrefab = candidate;
                            break;
                        }
                    }
                }

                if (treePrefab == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: 'technologytree' prefab not found.");
                    return;
                }

                FieldInfo? tiersField = AccessTools.Field(treeType, "Tiers");
                object? tiersVal = tiersField?.GetValue(treePrefab);
                if (tiersField == null || tiersVal is not IEnumerable tiersEnum)
                {
                    return;
                }

                PropertyInfo? tierIdProp = AccessTools.Property(tierType, "Identifier");
                PropertyInfo? tierColorProp = AccessTools.Property(tierType, "Color");
                PropertyInfo? tierUnlockProp = AccessTools.Property(tierType, "UnlockText");
                PropertyInfo? tierRowsProp = AccessTools.Property(tierType, "Rows");
                ConstructorInfo? tierCtor = tierType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .FirstOrDefault(c => c.GetParameters().Length == 4);

                PropertyInfo? rowIndexProp = AccessTools.Property(tierRowType, "Index");
                PropertyInfo? rowPrefabsProp = AccessTools.Property(tierRowType, "Prefabs");
                ConstructorInfo? rowCtor = AccessTools.Constructor(tierRowType, new[] { typeof(int), typeof(ImmutableHashSet<Identifier>) });

                if (tierIdProp == null || tierRowsProp == null || rowIndexProp == null || rowPrefabsProp == null || rowCtor == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: TechnologyTier/TierRow members did not match expected schema.");
                    return;
                }

                _mutatedTierRows.Clear();
                var updatedTiers = CreateTypedList(tierType);
                int injectedCount = 0;

                foreach (object? tierObj in tiersEnum)
                {
                    if (tierObj == null) { continue; }
                    string tierId = tierIdProp.GetValue(tierObj)?.ToString() ?? string.Empty;

                    var matchingNodes = TechTreeInjections
                        .Where(x => x.TierId.Equals(tierId, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                    if (matchingNodes.Count == 0)
                    {
                        updatedTiers.Add(tierObj);
                        continue;
                    }

                    object? rowsVal = tierRowsProp.GetValue(tierObj);
                    var rowList = CreateTypedList(tierRowType);
                    var rowsByIndex = new Dictionary<int, (int ListIdx, ImmutableHashSet<Identifier> Prefabs)>();

                    if (rowsVal is IEnumerable rowsEnum)
                    {
                        foreach (object? rowObj in rowsEnum)
                        {
                            if (rowObj == null) { continue; }
                            int rIdx = (int)(rowIndexProp.GetValue(rowObj) ?? 0);
                            var set = rowPrefabsProp.GetValue(rowObj) as ImmutableHashSet<Identifier> ?? ImmutableHashSet<Identifier>.Empty;
                            rowsByIndex[rIdx] = (rowList.Count, set);
                            rowList.Add(rowObj);
                        }
                    }

                    bool tierModified = false;
                    foreach (var (_, targetRow, techIdStr) in matchingNodes)
                    {
                        Identifier techId = new Identifier(techIdStr);
                        if (rowsByIndex.TryGetValue(targetRow, out var existingRow))
                        {
                            if (!existingRow.Prefabs.Contains(techId))
                            {
                                var newSet = existingRow.Prefabs.Add(techId);
                                object newRow = rowCtor.Invoke(new object[] { targetRow, newSet });
                                rowList[existingRow.ListIdx] = newRow;
                                rowsByIndex[targetRow] = (existingRow.ListIdx, newSet);
                                tierModified = true;
                                injectedCount++;
                            }
                        }
                        else
                        {
                            var newSet = ImmutableHashSet.Create(techId);
                            object newRow = rowCtor.Invoke(new object[] { targetRow, newSet });
                            rowsByIndex[targetRow] = (rowList.Count, newSet);
                            rowList.Add(newRow);
                            tierModified = true;
                            injectedCount++;
                        }
                    }

                    if (tierModified)
                    {
                        object newRowsImmutable = CreateImmutableArray(tierRowType, rowList);
                        if (tierCtor != null && tierColorProp != null && tierUnlockProp != null)
                        {
                            object newTier = tierCtor.Invoke(new object?[]
                            {
                                tierIdProp.GetValue(tierObj),
                                tierColorProp.GetValue(tierObj),
                                tierUnlockProp.GetValue(tierObj),
                                newRowsImmutable
                            });
                            updatedTiers.Add(newTier);
                        }
                        else
                        {
                            _mutatedTierRows.Add((tierObj, tierRowsProp, rowsVal));
                            tierRowsProp.SetValue(tierObj, newRowsImmutable);
                            updatedTiers.Add(tierObj);
                        }
                    }
                    else
                    {
                        updatedTiers.Add(tierObj);
                    }
                }

                if (injectedCount > 0)
                {
                    _injectedTreePrefab = treePrefab;
                    _injectedTiersField = tiersField;
                    _originalTiersValue = tiersVal;

                    object newTiersImmutable = CreateImmutableArray(tierType, updatedTiers);
                    tiersField.SetValue(treePrefab, newTiersImmutable);
                    AegisShieldsMod.LogInfo($"DlcInteropPatches: injected {injectedCount} Aegis research node(s) into Home & Harbor TechnologyTree.");
                }

                _techTreeInjected = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"DlcInteropPatches.InjectTechnologyTreeNodes failed: {ex.Message}");
            }
        }

        // ---- 2. HomeAndHarbor.ItemCatalog Harmony Postfix (devicecatalog blueprints) ----

        private void TryPatchItemCatalog(Harmony harmony)
        {
            try
            {
                Type? catalogType = AccessTools.TypeByName("HomeAndHarbor.ItemCatalog");
                if (catalogType == null) { return; }

                ConstructorInfo? ctor = AccessTools.Constructor(catalogType, new[] { typeof(Item), typeof(ContentXElement) });
                if (ctor == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: could not locate HomeAndHarbor.ItemCatalog(Item, ContentXElement) constructor.");
                    return;
                }

                harmony.Patch(
                    ctor,
                    postfix: new HarmonyMethod(typeof(DlcInteropPatches), nameof(ItemCatalogCtorPostfix)));
                _catalogPatched = true;
                AegisShieldsMod.LogInfo("DlcInteropPatches: hooked HomeAndHarbor.ItemCatalog for Aegis devicecatalog blueprints.");
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"DlcInteropPatches.TryPatchItemCatalog failed: {ex.Message}");
            }
        }

        private static void ItemCatalogCtorPostfix(object __instance, Item item)
        {
            if (__instance == null || item?.Prefab == null) { return; }
            if (!item.Prefab.Identifier.Value.Equals("devicecatalog", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                Type catalogType = __instance.GetType();
                FieldInfo? categoriesField = AccessTools.Field(catalogType, "categories");
                FieldInfo? catalogItemsField = AccessTools.Field(catalogType, "catalogItems");
                FieldInfo? catalogPrefabsField = AccessTools.Field(catalogType, "catalogPrefabs");

                if (categoriesField?.GetValue(__instance) is not IList categories ||
                    catalogItemsField?.GetValue(__instance) is not IList catalogItems ||
                    catalogPrefabsField?.GetValue(__instance) is not HashSet<ItemPrefab> catalogPrefabs)
                {
                    return;
                }

                Type? categoryType = catalogType.GetNestedType("CatalogCategory", BindingFlags.Public | BindingFlags.NonPublic);
                Type? catalogItemType = catalogType.GetNestedType("CatalogItem", BindingFlags.Public | BindingFlags.NonPublic);
                if (categoryType == null || catalogItemType == null) { return; }

                FieldInfo? catIdField = AccessTools.Field(categoryType, "Identifier");
                FieldInfo? catItemsField = AccessTools.Field(categoryType, "CatalogItems");
                ConstructorInfo? itemCtor = AccessTools.Constructor(
                    catalogItemType,
                    new[] { catalogType, categoryType, typeof(ContentXElement) });

                if (catIdField == null || catItemsField == null || itemCtor == null) { return; }

                var categoryMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < categories.Count; i++)
                {
                    object? cat = categories[i];
                    if (cat == null) { continue; }
                    string cid = catIdField.GetValue(cat)?.ToString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(cid))
                    {
                        categoryMap[cid] = cat;
                    }
                }

                ContentPackage? pkg = AegisShieldsMod.OwnPackage ?? ShieldDefinitions.FindOwnContentPackage();
                var addedByCategory = new Dictionary<object, IList>();

                for (int i = 0; i < DeviceCatalogEntries.Length; i++)
                {
                    var spec = DeviceCatalogEntries[i];
                    if (!ItemPrefab.Prefabs.TryGet(new Identifier(spec.ItemId), out ItemPrefab? targetPrefab) || targetPrefab == null)
                    {
                        continue;
                    }

                    // Idempotency guard: skip if already present in devicecatalog
                    if (catalogPrefabs.Contains(targetPrefab)) { continue; }

                    if (!categoryMap.TryGetValue(spec.CategoryId, out object? targetCat))
                    {
                        // Fallback to first available category if a mod renamed standard categories
                        if (categories.Count == 0 || categories[0] == null) { continue; }
                        targetCat = categories[0]!;
                    }

                    XElement xmlEl = BuildCatalogItemXml(spec);
                    var contentEl = new ContentXElement(pkg, xmlEl);
                    object? createdCatalogItem = itemCtor.Invoke(new[] { __instance, targetCat, contentEl });
                    if (createdCatalogItem == null) { continue; }

                    catalogItems.Add(createdCatalogItem);
                    catalogPrefabs.Add(targetPrefab);

                    if (!addedByCategory.TryGetValue(targetCat, out IList? list))
                    {
                        list = CreateTypedList(catalogItemType);
                        if (catItemsField.GetValue(targetCat) is IEnumerable existingCatItems)
                        {
                            foreach (object? existing in existingCatItems)
                            {
                                if (existing != null) { list.Add(existing); }
                            }
                        }
                        addedByCategory[targetCat] = list;
                    }
                    list.Add(createdCatalogItem);
                }

                // Commit rebuilt ImmutableArray<CatalogItem> on each modified CatalogCategory
                foreach (var kvp in addedByCategory)
                {
                    object immutableItems = CreateImmutableArray(catalogItemType, kvp.Value);
                    catItemsField.SetValue(kvp.Key, immutableItems);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"DlcInteropPatches.ItemCatalogCtorPostfix failed: {ex.Message}");
            }
        }

        private static XElement BuildCatalogItemXml(CatalogEntrySpec spec)
        {
            var el = new XElement("CatalogItem",
                new XAttribute("identifier", spec.ItemId),
                new XAttribute("overrideblueprintitem", spec.BlueprintId),
                new XAttribute("cost", spec.Cost),
                new XAttribute("maxpersubmarine", spec.MaxPerSubmarine),
                new XAttribute("maxperoutpost", spec.MaxPerOutpost),
                new XAttribute("maxpermodule", spec.MaxPerModule));

            if (spec.AttachesToFloor)
            {
                el.SetAttributeValue("attachestofloor", "true");
            }

            if (!string.IsNullOrEmpty(spec.RequiredResearch))
            {
                el.Add(new XElement("RequiredResearch", new XAttribute("identifier", spec.RequiredResearch)));
            }

            for (int i = 0; i < spec.Resources.Length; i++)
            {
                var (resItem, amt) = spec.Resources[i];
                el.Add(new XElement("ResourceCost",
                    new XAttribute("item", resItem),
                    new XAttribute("amount", amt)));
            }

            return el;
        }

        // ---- Reflection Generic Helpers (System.Collections.Immutable) ----

        private static IList CreateTypedList(Type elementType)
        {
            Type listType = typeof(List<>).MakeGenericType(elementType);
            return (IList)Activator.CreateInstance(listType)!;
        }

        private static object CreateImmutableArray(Type elementType, IEnumerable items)
        {
            MethodInfo createRange = typeof(ImmutableArray)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == nameof(ImmutableArray.CreateRange) &&
                            m.IsGenericMethodDefinition &&
                            m.GetParameters().Length == 1);

            return createRange.MakeGenericMethod(elementType).Invoke(null, new object[] { items })!;
        }
    }
}

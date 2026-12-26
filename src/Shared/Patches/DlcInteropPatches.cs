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
    ///   <item>Injects our 6 <c>blueprint_*</c> <c>&lt;CatalogItem&gt;</c> entries directly into
    ///         <c>devicecatalog</c>'s <c>&lt;ItemCatalog&gt;</c> XML configuration in <see cref="OnLoadCompleted"/>
    ///         (and removes them in <see cref="Stop"/>), so both <c>ItemCatalog.CreateGUI()</c> and
    ///         <c>ItemCatalogBlueprint.InheritCatalogProperties()</c> see all Aegis blueprints cleanly.</item>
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
            ("advanced", 1, "aegis_hull_containment"),
            ("alien", 2, "aegis_phase_shielding")
        };

        private static readonly HashSet<Identifier> AegisTechIds = new HashSet<Identifier>
        {
            new Identifier("aegis_personal_shielding"),
            new Identifier("aegis_hull_containment"),
            new Identifier("aegis_phase_shielding")
        };

        private static readonly CatalogEntrySpec[] DeviceCatalogEntries =
        {
            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubCore360,
                "blueprint_subshield_core_360",
                1500,
                "aegis_hull_containment",
                maxPerSub: 1,
                maxPerOutpost: 1,
                maxPerModule: 1,
                attachesToFloor: true,
                ("titaniumaluminiumalloy", 6),
                ("fulguriumbatterycell", 3),
                ("ballisticfiber", 3),
                ("fpgacircuit", 3)),

            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubBreachSeal,
                "blueprint_subshield_breachseal",
                700,
                "aegis_hull_containment",
                maxPerSub: 6,
                maxPerOutpost: 10,
                maxPerModule: 4,
                attachesToFloor: false,
                ("titaniumaluminiumalloy", 3),
                ("fulguriumbatterycell", 1),
                ("fpgacircuit", 3)),

            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubPhaseEmp,
                "blueprint_subshield_phase_emp",
                2500,
                "aegis_phase_shielding",
                maxPerSub: 1,
                maxPerOutpost: 1,
                maxPerModule: 1,
                attachesToFloor: true,
                ("dementonite", 4),
                ("physicorium", 3),
                ("fulgurium", 4),
                ("fpgacircuit", 4)),

            new CatalogEntrySpec(
                "electricity",
                ShieldDefinitions.IdSubCapacitor,
                "blueprint_subshield_capacitor",
                500,
                "aegis_hull_containment",
                maxPerSub: 10,
                maxPerOutpost: 20,
                maxPerModule: 10,
                attachesToFloor: true,
                ("titaniumaluminiumalloy", 4),
                ("fulguriumbatterycell", 2),
                ("fpgacircuit", 3)),

            new CatalogEntrySpec(
                "security",
                ShieldDefinitions.IdSubConsole,
                "blueprint_subshield_console",
                400,
                "aegis_hull_containment",
                maxPerSub: 4,
                maxPerOutpost: 8,
                maxPerModule: 4,
                attachesToFloor: false,
                ("fpgacircuit", 4),
                ("steel", 5),
                ("plastic", 4)),

            new CatalogEntrySpec(
                "security",
                ShieldDefinitions.IdSanctuaryDome,
                "blueprint_sanctuary_dome_projector",
                500,
                "aegis_personal_shielding",
                maxPerSub: 6,
                maxPerOutpost: 12,
                maxPerModule: 4,
                attachesToFloor: true,
                ("titaniumaluminiumalloy", 2),
                ("fulguriumbatterycell", 1),
                ("fpgacircuit", 2))
        };

        private bool _catalogInjected;
        private bool _techTreeInjected;

        // Rollback tracking for clean Home & Harbor XML / surgical TechnologyTree removal on Stop() & content reloads
        private readonly List<XElement> _injectedCatalogElements = new List<XElement>();
        private ItemPrefab? _injectedCatalogPrefab;
        private XElement? _injectedCatalogRootElement;
        private object? _injectedTreePrefab;
        private FieldInfo? _injectedTiersField;
        private readonly HashSet<(string TierId, int RowIndex)> _createdTierRows =
            new HashSet<(string TierId, int RowIndex)>();

        public void Initialize(Harmony harmony)
        {
            // Both TechnologyTree and devicecatalog XML injections wait for OnLoadCompleted()
            // so all base game, DLC, and mod prefabs are registered first.
        }

        public void OnLoadCompleted()
        {
            if (!ShieldDefinitions.IsHomeAndHarborActive())
            {
                if (_catalogInjected || _injectedCatalogElements.Count > 0 || _injectedCatalogPrefab != null)
                {
                    RestoreDeviceCatalogXml();
                    _catalogInjected = false;
                }
                if (_techTreeInjected || _injectedTreePrefab != null || _createdTierRows.Count > 0)
                {
                    RestoreTechnologyTreeNodes();
                    _techTreeInjected = false;
                }
                return;
            }

            // Detect content-package reloads that recreated devicecatalog or TechnologyTreePrefab instances
            if (_catalogInjected)
            {
                ItemPrefab.Prefabs.TryGet(new Identifier("devicecatalog"), out ItemPrefab? liveCatalog);
                XElement? liveRoot = liveCatalog?.ConfigElement?.Element;
                if (!ReferenceEquals(liveCatalog, _injectedCatalogPrefab) ||
                    !ReferenceEquals(liveRoot, _injectedCatalogRootElement))
                {
                    RestoreDeviceCatalogXml();
                    _catalogInjected = false;
                }
            }

            if (!_catalogInjected)
            {
                InjectDeviceCatalogXml();
            }

            if (_techTreeInjected)
            {
                object? liveTree = TryLocateLiveTechnologyTreePrefab(out _);
                if (!ReferenceEquals(liveTree, _injectedTreePrefab))
                {
                    RestoreTechnologyTreeNodes();
                    _techTreeInjected = false;
                }
            }

            if (!_techTreeInjected)
            {
                InjectTechnologyTreeNodes();
            }
        }

        public void Stop()
        {
            RestoreDeviceCatalogXml();
            RestoreTechnologyTreeNodes();
            _catalogInjected = false;
            _techTreeInjected = false;
        }

        private void RestoreDeviceCatalogXml()
        {
            try
            {
                int removed = 0;
                for (int i = _injectedCatalogElements.Count - 1; i >= 0; i--)
                {
                    XElement el = _injectedCatalogElements[i];
                    if (el.Parent != null)
                    {
                        el.Remove();
                        removed++;
                    }
                }

                if (removed > 0)
                {
                    AegisShieldsMod.LogInfo($"DlcInteropPatches: removed {removed} injected Aegis <CatalogItem> XML entry(s) from devicecatalog on unload.");
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"DlcInteropPatches.RestoreDeviceCatalogXml failed: {ex.Message}");
            }
            finally
            {
                _injectedCatalogElements.Clear();
                _injectedCatalogPrefab = null;
                _injectedCatalogRootElement = null;
            }
        }

        private void RestoreTechnologyTreeNodes()
        {
            try
            {
                object? treePrefab = _injectedTreePrefab ?? TryLocateLiveTechnologyTreePrefab(out _);
                FieldInfo? tiersField = _injectedTiersField;
                if (treePrefab == null) { return; }

                Type treeType = treePrefab.GetType();
                tiersField ??= AccessTools.Field(treeType, "Tiers");
                if (tiersField == null) { return; }

                Type? tierType = AccessTools.TypeByName("HomeAndHarbor.TechnologyTier");
                Type? tierRowType = AccessTools.TypeByName("HomeAndHarbor.TierRow");
                if (tierType == null || tierRowType == null) { return; }

                int removed = SurgicallyRemoveAegisTechNodes(treePrefab, tiersField, tierType, tierRowType, _createdTierRows);
                if (removed > 0)
                {
                    AegisShieldsMod.LogInfo($"DlcInteropPatches: surgically removed {removed} Aegis tech node(s) from Home & Harbor TechnologyTree on unload (preserving other mods).");
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"DlcInteropPatches.RestoreTechnologyTreeNodes failed: {ex.Message}");
            }
            finally
            {
                _createdTierRows.Clear();
                _injectedTreePrefab = null;
                _injectedTiersField = null;
            }
        }

        /// <summary>
        /// Surgically removes ONLY Aegis's 3 <see cref="AegisTechIds"/> from the current <c>Tiers</c>
        /// collection on <paramref name="treePrefab"/>, preserving any technologies injected by other
        /// mods after Aegis initialized. Drops a row only if Aegis created it and removing Aegis's IDs
        /// leaves the row completely empty.
        /// </summary>
        internal static int SurgicallyRemoveAegisTechNodes(
            object treePrefab,
            FieldInfo tiersField,
            Type tierType,
            Type tierRowType,
            HashSet<(string TierId, int RowIndex)>? createdTierRows)
        {
            object? currentTiersVal = tiersField.GetValue(treePrefab);
            if (currentTiersVal is not IEnumerable currentTiersEnum) { return 0; }

            PropertyInfo? tierIdProp = AccessTools.Property(tierType, "Identifier");
            PropertyInfo? tierColorProp = AccessTools.Property(tierType, "Color");
            PropertyInfo? tierUnlockProp = AccessTools.Property(tierType, "UnlockText");
            PropertyInfo? tierRowsProp = AccessTools.Property(tierType, "Rows");
            PropertyInfo? rowIndexProp = AccessTools.Property(tierRowType, "Index");
            PropertyInfo? rowPrefabsProp = AccessTools.Property(tierRowType, "Prefabs");
            ConstructorInfo? rowCtor = AccessTools.Constructor(tierRowType, new[] { typeof(int), typeof(ImmutableHashSet<Identifier>) });

            if (tierIdProp == null || tierRowsProp == null || rowIndexProp == null || rowPrefabsProp == null || rowCtor == null)
            {
                return 0;
            }

            ConstructorInfo? tierCtor = (tierColorProp != null && tierUnlockProp != null)
                ? tierType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .FirstOrDefault(c =>
                    {
                        ParameterInfo[] ps = c.GetParameters();
                        return ps.Length == 4 &&
                               ps[0].ParameterType.IsAssignableFrom(tierIdProp.PropertyType) &&
                               ps[1].ParameterType.IsAssignableFrom(tierColorProp.PropertyType) &&
                               ps[2].ParameterType.IsAssignableFrom(tierUnlockProp.PropertyType) &&
                               ps[3].ParameterType.IsAssignableFrom(tierRowsProp.PropertyType);
                    })
                : null;

            if (tierCtor == null && !tierRowsProp.CanWrite) { return 0; }

            var updatedTiers = CreateTypedList(tierType);
            int removedNodes = 0;
            bool anyTierChanged = false;

            foreach (object? tierObj in currentTiersEnum)
            {
                if (tierObj == null) { continue; }
                string tierId = tierIdProp.GetValue(tierObj)?.ToString() ?? string.Empty;
                string tierIdLower = tierId.ToLowerInvariant();
                object? rowsVal = tierRowsProp.GetValue(tierObj);
                if (rowsVal is not IEnumerable rowsEnum)
                {
                    updatedTiers.Add(tierObj);
                    continue;
                }

                var updatedRows = CreateTypedList(tierRowType);
                bool tierModified = false;

                foreach (object? rowObj in rowsEnum)
                {
                    if (rowObj == null) { continue; }
                    int rowIdx = (int)(rowIndexProp.GetValue(rowObj) ?? 0);
                    var existingSet = rowPrefabsProp.GetValue(rowObj) as ImmutableHashSet<Identifier> ?? ImmutableHashSet<Identifier>.Empty;

                    ImmutableHashSet<Identifier> trimmed = existingSet;
                    foreach (Identifier aegisId in AegisTechIds)
                    {
                        if (trimmed.Contains(aegisId))
                        {
                            trimmed = trimmed.Remove(aegisId);
                            removedNodes++;
                        }
                    }

                    if (!ReferenceEquals(trimmed, existingSet))
                    {
                        tierModified = true;
                        bool weCreatedRow = createdTierRows != null && createdTierRows.Contains((tierIdLower, rowIdx));
                        if (trimmed.Count == 0 && weCreatedRow)
                        {
                            // Drop empty row only when Aegis originally created it and no other mod added nodes
                            continue;
                        }
                        object rebuiltRow = rowCtor.Invoke(new object[] { rowIdx, trimmed });
                        updatedRows.Add(rebuiltRow);
                    }
                    else
                    {
                        updatedRows.Add(rowObj);
                    }
                }

                if (tierModified)
                {
                    anyTierChanged = true;
                    object newRowsImmutable = CreateImmutableArray(tierRowType, updatedRows);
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
                    else if (tierRowsProp.CanWrite)
                    {
                        tierRowsProp.SetValue(tierObj, newRowsImmutable);
                        updatedTiers.Add(tierObj);
                    }
                    else
                    {
                        updatedTiers.Add(tierObj);
                    }
                }
                else
                {
                    updatedTiers.Add(tierObj);
                }
            }

            if (anyTierChanged)
            {
                object newTiersImmutable = CreateImmutableArray(tierType, updatedTiers);
                tiersField.SetValue(treePrefab, newTiersImmutable);
            }

            return removedNodes;
        }

        // ---- 1. HomeAndHarbor.TechnologyTreePrefab Reflection Injection ----

        private static object? TryLocateLiveTechnologyTreePrefab(out Type? treeType)
        {
            treeType = AccessTools.TypeByName("HomeAndHarbor.TechnologyTreePrefab");
            if (treeType == null) { return null; }

            FieldInfo? prefabsField = AccessTools.Field(treeType, "Prefabs");
            object? prefabsObj = prefabsField?.GetValue(null);
            if (prefabsObj == null) { return null; }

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

            return treePrefab;
        }

        private void InjectTechnologyTreeNodes()
        {
            try
            {
                object? treePrefab = TryLocateLiveTechnologyTreePrefab(out Type? treeType);
                Type? tierType = AccessTools.TypeByName("HomeAndHarbor.TechnologyTier");
                Type? tierRowType = AccessTools.TypeByName("HomeAndHarbor.TierRow");

                if (treeType == null || tierType == null || tierRowType == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: HomeAndHarbor TechnologyTree types not found; skipping tech tree injection.");
                    return;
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
                    AegisShieldsMod.LogWarning("DlcInteropPatches: TechnologyTreePrefab.Tiers field not found or not enumerable; skipping tech tree injection.");
                    return;
                }

                PropertyInfo? tierIdProp = AccessTools.Property(tierType, "Identifier");
                PropertyInfo? tierColorProp = AccessTools.Property(tierType, "Color");
                PropertyInfo? tierUnlockProp = AccessTools.Property(tierType, "UnlockText");
                PropertyInfo? tierRowsProp = AccessTools.Property(tierType, "Rows");

                ConstructorInfo? tierCtor = (tierIdProp != null && tierColorProp != null && tierUnlockProp != null && tierRowsProp != null)
                    ? tierType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                        .FirstOrDefault(c =>
                        {
                            ParameterInfo[] ps = c.GetParameters();
                            return ps.Length == 4 &&
                                   ps[0].ParameterType.IsAssignableFrom(tierIdProp.PropertyType) &&
                                   ps[1].ParameterType.IsAssignableFrom(tierColorProp.PropertyType) &&
                                   ps[2].ParameterType.IsAssignableFrom(tierUnlockProp.PropertyType) &&
                                   ps[3].ParameterType.IsAssignableFrom(tierRowsProp.PropertyType);
                        })
                    : null;

                PropertyInfo? rowIndexProp = AccessTools.Property(tierRowType, "Index");
                PropertyInfo? rowPrefabsProp = AccessTools.Property(tierRowType, "Prefabs");
                ConstructorInfo? rowCtor = AccessTools.Constructor(tierRowType, new[] { typeof(int), typeof(ImmutableHashSet<Identifier>) });

                if (tierIdProp == null || tierRowsProp == null || rowIndexProp == null || rowPrefabsProp == null || rowCtor == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: TechnologyTier/TierRow members did not match expected schema.");
                    return;
                }

                if (tierCtor == null && !tierRowsProp.CanWrite)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: TechnologyTier has neither a matching 4-arg ctor nor writable Rows property; skipping tech tree injection.");
                    return;
                }

                _createdTierRows.Clear();
                var updatedTiers = CreateTypedList(tierType);
                int injectedCount = 0;

                foreach (object? tierObj in tiersEnum)
                {
                    if (tierObj == null) { continue; }
                    string tierId = tierIdProp.GetValue(tierObj)?.ToString() ?? string.Empty;
                    string tierIdLower = tierId.ToLowerInvariant();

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
                            _createdTierRows.Add((tierIdLower, targetRow));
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
                        else if (tierRowsProp.CanWrite)
                        {
                            tierRowsProp.SetValue(tierObj, newRowsImmutable);
                            updatedTiers.Add(tierObj);
                        }
                        else
                        {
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

                    object newTiersImmutable = CreateImmutableArray(tierType, updatedTiers);
                    tiersField.SetValue(treePrefab, newTiersImmutable);
                    AegisShieldsMod.LogInfo($"DlcInteropPatches: injected {injectedCount} Aegis research node(s) into Home & Harbor TechnologyTree.");
                }
                else
                {
                    _injectedTreePrefab = treePrefab;
                    _injectedTiersField = tiersField;
                    AegisShieldsMod.LogWarning("DlcInteropPatches: injected 0 Aegis research nodes into Home & Harbor TechnologyTree (tiers missing or already present).");
                }

                _techTreeInjected = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"DlcInteropPatches.InjectTechnologyTreeNodes failed: {ex.Message}");
            }
        }

        // ---- 2. devicecatalog ConfigElement XML Injection (blueprints + catalog GUI) ----

        private void InjectDeviceCatalogXml()
        {
            try
            {
                if (!ItemPrefab.Prefabs.TryGet(new Identifier("devicecatalog"), out ItemPrefab? catalogPrefab) || catalogPrefab == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: 'devicecatalog' ItemPrefab not found; skipping blueprint catalog injection.");
                    return;
                }

                XElement? rootEl = catalogPrefab.ConfigElement?.Element;
                XElement? catalogEl = rootEl?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("ItemCatalog", StringComparison.OrdinalIgnoreCase));
                if (catalogEl == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: 'devicecatalog' ConfigElement has no <ItemCatalog> child; skipping blueprint catalog injection.");
                    return;
                }

                var categoryMap = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
                XElement? firstCategory = null;
                var existingItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (XElement catEl in catalogEl.Elements())
                {
                    if (!catEl.Name.LocalName.Equals("Category", StringComparison.OrdinalIgnoreCase)) { continue; }
                    firstCategory ??= catEl;
                    string cid = GetAttributeValueIgnoreCase(catEl, "identifier");
                    if (!string.IsNullOrEmpty(cid))
                    {
                        categoryMap[cid] = catEl;
                    }

                    foreach (XElement itemEl in catEl.Elements())
                    {
                        if (!itemEl.Name.LocalName.Equals("CatalogItem", StringComparison.OrdinalIgnoreCase)) { continue; }
                        string existingId = GetAttributeValueIgnoreCase(itemEl, "identifier");
                        if (!string.IsNullOrEmpty(existingId))
                        {
                            existingItemIds.Add(existingId);
                        }
                    }
                }

                if (firstCategory == null)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: 'devicecatalog' <ItemCatalog> has no <Category> elements; skipping blueprint catalog injection.");
                    return;
                }

                int injectedCount = 0;
                int alreadyPresentCount = 0;

                for (int i = 0; i < DeviceCatalogEntries.Length; i++)
                {
                    var spec = DeviceCatalogEntries[i];
                    if (!ItemPrefab.Prefabs.TryGet(new Identifier(spec.ItemId), out ItemPrefab? targetPrefab) || targetPrefab == null)
                    {
                        AegisShieldsMod.LogWarning($"DlcInteropPatches: target item prefab '{spec.ItemId}' not found; skipping devicecatalog entry.");
                        continue;
                    }

                    if (existingItemIds.Contains(spec.ItemId))
                    {
                        alreadyPresentCount++;
                        continue;
                    }

                    if (!categoryMap.TryGetValue(spec.CategoryId, out XElement? targetCatEl))
                    {
                        targetCatEl = firstCategory;
                    }

                    XElement xmlEl = BuildCatalogItemXml(spec);
                    targetCatEl.Add(xmlEl);
                    _injectedCatalogElements.Add(xmlEl);
                    existingItemIds.Add(spec.ItemId);
                    injectedCount++;
                }

                if (injectedCount > 0)
                {
                    AegisShieldsMod.LogInfo($"DlcInteropPatches: injected {injectedCount} Aegis blueprint(s) into Home & Harbor 'devicecatalog' XML.");
                }
                else if (alreadyPresentCount == 0)
                {
                    AegisShieldsMod.LogWarning("DlcInteropPatches: injected 0 Aegis blueprints into 'devicecatalog' XML.");
                }

                _injectedCatalogPrefab = catalogPrefab;
                _injectedCatalogRootElement = rootEl;
                _catalogInjected = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"DlcInteropPatches.InjectDeviceCatalogXml failed: {ex.Message}");
            }
        }

        private static string GetAttributeValueIgnoreCase(XElement element, string attrName)
        {
            XAttribute? exact = element.Attribute(attrName);
            if (exact != null) { return exact.Value; }
            foreach (XAttribute attr in element.Attributes())
            {
                if (attr.Name.LocalName.Equals(attrName, StringComparison.OrdinalIgnoreCase))
                {
                    return attr.Value;
                }
            }
            return string.Empty;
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

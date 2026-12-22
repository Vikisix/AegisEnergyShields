using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using Barotrauma.Networking;

namespace AegisEnergyShields
{
    public static partial class SelfTests
    {
        internal const BindingFlags TestInstFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal const BindingFlags TestStaticNonPubFlags =
            BindingFlags.Static | BindingFlags.NonPublic;

        internal const BindingFlags TestStaticAnyFlags =
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        // ---- Scoped Live-Session Isolation Helpers (safe for mid-round in-game aegis_selftest) ----

        internal static ShieldDefinitions.IsolatedTestScope PreserveDefinitionsScope() =>
            ShieldDefinitions.BeginIsolatedTestScope();

        internal static ShieldStateStore.IsolatedTestScope PreserveStateStoreScope() =>
            ShieldStateStore.BeginIsolatedTestScope();

        internal static ShieldEventHub.IsolatedTestScope PreserveEventHubScope() =>
            ShieldEventHub.BeginIsolatedTestScope();

        internal static ShieldControlDispatcher.IsolatedTestScope PreserveControlDispatcherScope() =>
            ShieldControlDispatcher.BeginIsolatedTestScope();

        internal readonly struct FullIsolatedTestScope : IDisposable
        {
            private readonly ShieldStateStore.IsolatedTestScope _stateScope;
            private readonly ShieldEventHub.IsolatedTestScope _hubScope;
            private readonly ShieldControlDispatcher.IsolatedTestScope _ctrlScope;

            public FullIsolatedTestScope(bool resetStateStore = false)
            {
                _stateScope = ShieldStateStore.BeginIsolatedTestScope();
                _hubScope = ShieldEventHub.BeginIsolatedTestScope();
                _ctrlScope = ShieldControlDispatcher.BeginIsolatedTestScope();
                if (resetStateStore)
                {
                    ShieldStateStore.ResetAll();
                }
            }

            public void Dispose()
            {
                _ctrlScope.Dispose();
                _hubScope.Dispose();
                _stateScope.Dispose();
            }
        }

        internal static FullIsolatedTestScope BeginIsolatedCombatAndHubScope(bool resetStateStore = true) =>
            new FullIsolatedTestScope(resetStateStore);

        internal static void PurgeNetCacheIfHeadless()
        {
            // Never evict live multiplayer serializer cache entries during an active in-game session
            if (AegisShieldsMod.Instance == null)
            {
                AegisNetPacketCache.PurgePluginTypesFromNetCache();
            }
        }

        internal static T NetRoundTrip<T>(T value) where T : struct, INetSerializableStruct
        {
            var writeMsg = new WriteOnlyMessage();
            value.Write(writeMsg);
            var readMsg = new ReadOnlyMessage(writeMsg.Buffer, isCompressed: false, 0, writeMsg.LengthBytes, sender: null);
            return INetSerializableStruct.Read<T>(readMsg);
        }

        // ---- Shared Mock Entity & State Builders ----

        internal static ShieldDefinition RequireDef(string id)
        {
            Assert(ShieldDefinitions.TryGet(id, out var def), $"Missing ShieldDefinition for '{id}'");
            return def;
        }

        internal static Submarine CreateTestSubmarine(
            CharacterTeamType team = CharacterTeamType.Team1,
            bool isRuin = false)
        {
            var sub = (Submarine)RuntimeHelpers.GetUninitializedObject(typeof(Submarine));
            typeof(Submarine).GetField("<TeamID>k__BackingField", TestInstFlags)?.SetValue(sub, team);
            if (isRuin)
            {
                var info = (SubmarineInfo)RuntimeHelpers.GetUninitializedObject(typeof(SubmarineInfo));
                typeof(SubmarineInfo).GetField("<Type>k__BackingField", TestInstFlags)?.SetValue(info, SubmarineType.Ruin);
                typeof(Submarine).GetField("<Info>k__BackingField", TestInstFlags)?.SetValue(sub, info);
            }
            return sub;
        }

        internal static Character CreateTestCharacter(
            CharacterTeamType team,
            bool isDead = false,
            bool hostileFriendlyNpc = false,
            Submarine? sub = null)
        {
            var ch = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            typeof(Character).GetField("teamID", TestInstFlags)?.SetValue(ch, team);
            typeof(Character).GetField("isDead", TestInstFlags)?.SetValue(ch, isDead);
            if (hostileFriendlyNpc)
            {
                // Barotrauma.Character.IsFriendlyNPCTurnedHostile computes:
                //   originalTeamID == FriendlyNPC && (teamID == None || teamID == Team2)
                typeof(Character).GetField("originalTeamID", TestInstFlags)?.SetValue(ch, (CharacterTeamType?)CharacterTeamType.FriendlyNPC);
                if (team == CharacterTeamType.FriendlyNPC || team == CharacterTeamType.Team1)
                {
                    typeof(Character).GetField("teamID", TestInstFlags)?.SetValue(ch, CharacterTeamType.Team2);
                }
            }
            if (sub != null)
            {
                typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(ch, sub);
            }
            return ch;
        }

        internal static Item CreateTestItem(ushort id, string prefabId, Submarine? sub = null)
        {
            var prefab = (ItemPrefab)RuntimeHelpers.GetUninitializedObject(typeof(ItemPrefab));
            typeof(Prefab).GetField("Identifier", TestInstFlags)?.SetValue(prefab, new Identifier(prefabId));

            var item = (Item)RuntimeHelpers.GetUninitializedObject(typeof(Item));
            typeof(Entity).GetField("ID", TestInstFlags)?.SetValue(item, id);
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(item, sub);
            typeof(MapEntity).GetField("Prefab", TestInstFlags)?.SetValue(item, prefab);
            typeof(MapEntity).GetField("linkedTo", TestInstFlags)?.SetValue(item, new List<MapEntity>());
            typeof(Item).GetField("components", TestInstFlags)?.SetValue(item, new List<ItemComponent>());
            typeof(Item).GetField("componentsByType", TestInstFlags)?.SetValue(item, new Dictionary<Type, List<ItemComponent>>());
            typeof(Item).GetField("condition", TestInstFlags)?.SetValue(item, 100f);
            typeof(Item).GetField("<MaxCondition>k__BackingField", TestInstFlags)?.SetValue(item, 100f);
            return item;
        }

        internal static void RegisterMockComponent(Item item, ItemComponent comp)
        {
            typeof(ItemComponent).GetField("item", TestInstFlags)?.SetValue(comp, item);
            var compList = typeof(Item).GetField("components", TestInstFlags)?.GetValue(item) as List<ItemComponent>;
            compList?.Add(comp);
            var byType = typeof(Item).GetField("componentsByType", TestInstFlags)?.GetValue(item) as Dictionary<Type, List<ItemComponent>>;
            if (byType != null)
            {
                Type compType = comp.GetType();
                if (!byType.TryGetValue(compType, out var typedList))
                {
                    typedList = new List<ItemComponent>();
                    byType[compType] = typedList;
                }
                typedList.Add(comp);
            }
        }

        internal static void AttachMockHoldable(Item item, bool attachable, bool attached, bool reattachable = false)
        {
            var holdable = (Holdable)RuntimeHelpers.GetUninitializedObject(typeof(Holdable));
            typeof(Holdable).GetField("attachable", TestInstFlags)?.SetValue(holdable, attachable);
            typeof(Holdable).GetField("attached", TestInstFlags)?.SetValue(holdable, attached);
            if (reattachable)
            {
                typeof(Holdable).GetField("reattachable", TestInstFlags)?.SetValue(holdable, true);
            }
            RegisterMockComponent(item, holdable);
        }

        internal static Controller AttachMockController(Item item, bool canBePicked, bool state)
        {
            var controller = (Controller)RuntimeHelpers.GetUninitializedObject(typeof(Controller));
            typeof(ItemComponent).GetField("canBePicked", TestInstFlags)?.SetValue(controller, canBePicked);
            typeof(Controller).GetField("state", TestInstFlags)?.SetValue(controller, state);
            RegisterMockComponent(item, controller);
            return controller;
        }

        internal static Item CreateTestWearableItem(ushort id, string prefabId, float wearablePressureProtection)
        {
            var item = CreateTestItem(id, prefabId);
            if (wearablePressureProtection > 0f)
            {
                var wearable = (Wearable)RuntimeHelpers.GetUninitializedObject(typeof(Wearable));
                typeof(Wearable).GetField("PressureProtection", TestInstFlags)?.SetValue(wearable, wearablePressureProtection);
                RegisterMockComponent(item, wearable);
            }
            return item;
        }

        internal static Item CreateTestTaggedItem(ushort id, string prefabId, params string[] prefabTags)
        {
            var item = CreateTestItem(id, prefabId);
            typeof(Item).GetField("tags", TestInstFlags)?.SetValue(item, new HashSet<Identifier>());
            var tagBuilder = ImmutableHashSet.CreateBuilder<Identifier>();
            for (int i = 0; i < prefabTags.Length; i++)
            {
                tagBuilder.Add(new Identifier(prefabTags[i]));
            }
            typeof(ItemPrefab).GetField("tags", TestInstFlags)?.SetValue(item.Prefab, tagBuilder.ToImmutable());
            return item;
        }

        internal static ShieldRuntimeState CreateTestShieldState(
            string prefabId,
            ushort id = 0,
            Submarine? sub = null,
            bool? isEnabled = null,
            bool? hasPower = null,
            float? currentHp = null)
        {
            var def = RequireDef(prefabId);
            Item item = id > 0 ? CreateTestItem(id, prefabId, sub) : null!;
            var st = new ShieldRuntimeState(item, def);
            if (isEnabled.HasValue) { st.IsEnabled = isEnabled.Value; }
            if (hasPower.HasValue) { st.HasPower = hasPower.Value; }
            if (currentHp.HasValue) { st.CurrentHp = currentHp.Value; }
            return st;
        }
    }
}

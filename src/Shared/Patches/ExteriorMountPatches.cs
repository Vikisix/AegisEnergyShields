using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Harmony patches enabling EVA divers physically outside submarine/outpost hulls to bolt items tagged
    /// <c>aegis_exterior_mountable</c> (<c>subshield_retrofit_small</c>, <c>subshield_retrofit_large</c>)
    /// directly onto solid exterior submarine/outpost hulls (bypassing vanilla's <c>allowattachitems="false"</c>
    /// restriction on solid outer hull structures), snapping them flush to the hull edge, assigning
    /// <see cref="Item.Submarine"/> &amp; <see cref="Holdable.AttachTargetStructure"/>, and auto-aiming
    /// <see cref="ShieldRuntimeState.FacingAngleDeg"/> along the hull's outward normal.
    /// </summary>
    public static class ExteriorMountPatches
    {
        public static readonly Identifier ExteriorMountableTag = new Identifier("aegis_exterior_mountable");
        private static readonly Identifier LargeShieldEmitterTag = new Identifier("largeshieldemitter");
        public const float MaxExteriorAttachDistancePx = 140f;
        public const float MountEmbedPx = 4.0f;
        public const float DefaultSmallPodHalfHeightPx = 24.0f;
        public const float DefaultLargePodHalfHeightPx = 28.0f;
        public const int MaxAttachedCoresPerSub = 1;
        public const int MaxAttachedRetrofitsPerSub = 2;

        public enum ExteriorMountBlockReason
        {
            Ready = 0,
            InsideSubmarine = 1,
            NoOuterHullInRange = 2,
            HostileTeam = 3,
            InvalidTarget = 4,
            LimitReached = 5,
            BlockedByOverlap = 6
        }

        public readonly struct ExteriorMountPlacement
        {
            public ExteriorMountBlockReason Reason { get; init; }
            public bool IsReady => Reason == ExteriorMountBlockReason.Ready;
            public Structure? Wall { get; init; }
            public Vector2 HullFaceWorldPos { get; init; }
            public Vector2 SnapWorldPos { get; init; }
            public Vector2 OutwardNormal { get; init; }
            public float FacingDeg { get; init; }
            public float WallRotDeg { get; init; }
        }

        private struct FreshAttachContext
        {
            public bool Active;
            public Item? Item;
            public CharacterTeamType? AttacherTeam;
            public Vector2? AttacherWorldPos;
            public bool IsNetworkSync;
        }

        private struct AttachPreState
        {
            public bool WasAlreadyAttached;
            public Submarine? PrevSubmarine;
            public bool HasFreshAttachContext;
            public bool IsNetworkSync;
            public CharacterTeamType? AttacherTeam;
            public Vector2? AttacherWorldPos;
            public bool RejectedInPrefix;
        }

        [ThreadStatic]
        private static FreshAttachContext _freshAttachContext;

        // Lightweight per-frame 1-entry placement cache shared by ShieldWorldRenderer & ShieldInterfaceHud
        private static double _placementCacheTime = double.NaN;
        private static Item? _placementCacheItem;
        private static Character? _placementCacheUser;
        private static Vector2 _placementCacheAttachPos;
        private static Vector2 _placementCacheUserPos;
        private static ExteriorMountPlacement _placementCacheResult;

        internal static void ClearRuntimeCaches()
        {
            _placementCacheTime = double.NaN;
            _placementCacheItem = null;
            _placementCacheUser = null;
            _placementCacheAttachPos = Vector2.Zero;
            _placementCacheUserPos = Vector2.Zero;
            _placementCacheResult = default;
            _freshAttachContext = default;
        }

        internal static MethodInfo? FindCanBeAttachedDirectMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Holdable),
                nameof(Holdable.CanBeAttached),
                new[] { typeof(Character), typeof(bool) },
                preferredExactLength: 2);

        internal static MethodInfo? FindCanBeAttachedOverlapMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Holdable),
                nameof(Holdable.CanBeAttached),
                new[] { typeof(Character), typeof(IEnumerable<Item>).MakeByRefType() },
                preferredExactLength: 3);

        internal static MethodInfo? FindHoldableUseMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Holdable),
                nameof(Holdable.Use),
                new[] { typeof(float), typeof(Character) },
                preferredExactLength: 2);

#if CLIENT
        internal static MethodInfo? FindClientEventReadMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Holdable),
                nameof(Holdable.ClientEventRead),
                new[] { typeof(IReadMessage), typeof(float) },
                preferredExactLength: 2);
#elif SERVER
        internal static MethodInfo? FindServerEventReadMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Holdable),
                nameof(Holdable.ServerEventRead),
                new[] { typeof(IReadMessage), typeof(Client) },
                preferredExactLength: 2);
#endif

        public static void Register(Harmony harmony)
        {
            var patchType = typeof(ExteriorMountPatches);

            // 1a. Holdable.CanBeAttached(Character, bool, ...)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindCanBeAttachedDirectMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.CanBeAttached(Character, bool, ...).",
                postfix: nameof(CanBeAttachedPostfix));

            // 1b. Holdable.CanBeAttached(Character, ref IEnumerable<Item>, ...)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindCanBeAttachedOverlapMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.CanBeAttached(Character, ref IEnumerable<Item>, ...).",
                postfix: nameof(CanBeAttachedPostfix));

            // 2. Holdable.CanBeDeattached() Postfix — allows wrenching bolted exterior retrofit kits off solid outer hulls
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Holdable), nameof(Holdable.CanBeDeattached), Type.EmptyTypes),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.CanBeDeattached().",
                postfix: nameof(CanBeDeattachedPostfix));

            // 3. Holdable.AttachToWall() Prefix + Postfix — uses fresh-attach thread context, snaps flush onto outer hull
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Holdable), nameof(Holdable.AttachToWall), Type.EmptyTypes),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.AttachToWall().",
                prefix: nameof(AttachToWallPrefix),
                postfix: nameof(AttachToWallPostfix));

            // 4. Holdable.Use(float, Character) Prefix + Finalizer — captures live attacher team & physical EVA position
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindHoldableUseMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.Use(float, Character).",
                prefix: nameof(HoldableUsePrefix),
                finalizer: nameof(HoldableUseFinalizer));

            // 5. Network sync attach hooks — prevent false isReload=true when Drop() clears Picker
#if CLIENT
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindClientEventReadMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.ClientEventRead(IReadMessage, float).",
                prefix: nameof(ClientEventReadPrefix),
                finalizer: nameof(ClientEventReadFinalizer));
#elif SERVER
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindServerEventReadMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.ServerEventRead(IReadMessage, Client).",
                prefix: nameof(ServerEventReadPrefix),
                finalizer: nameof(ServerEventReadFinalizer));
#endif
        }

        /// <summary>
        /// Pure team-compatibility check for exterior hull mounting. Allows same-team submarines, friendly outposts
        /// (<see cref="CharacterTeamType.FriendlyNPC"/>), and neutral test/beacon/wreck structures
        /// (<see cref="CharacterTeamType.None"/>), while rejecting opposing team submarines (e.g. Team2 vs Team1).
        /// </summary>
        public static bool IsCompatibleMountTeam(CharacterTeamType wallTeam, CharacterTeamType? requiredTeam)
        {
            if (!requiredTeam.HasValue)
            {
                return true;
            }
            if (wallTeam == requiredTeam.Value)
            {
                return true;
            }
            return wallTeam == CharacterTeamType.FriendlyNPC || wallTeam == CharacterTeamType.None;
        }

        /// <summary>
        /// Pure classification distinguishing genuine map/save reload (<c>RefreshAttachedState -> AttachToWall</c>)
        /// from a live player attach (<c>Holdable.Use</c>, <c>Holdable.ServerEventRead</c>, or <c>Holdable.ClientEventRead</c>)
        /// where callers invoke <c>Drop()</c> (clearing <c>Picker</c>) before <c>AttachToWall()</c>.
        /// </summary>
        public static bool ClassifyIsReload(bool hasFreshAttachContext, bool isNetworkSync, bool hasPrevSubmarine)
        {
            if (hasFreshAttachContext || isNetworkSync)
            {
                return false;
            }
            return hasPrevSubmarine;
        }

        /// <summary>
        /// Pure block-reason resolver for exterior hull mounting feedback &amp; placement validation.
        /// </summary>
        public static ExteriorMountBlockReason ResolveExteriorMountBlockReason(
            bool isPhysicallyInsideHull,
            bool hasCompatibleWallInRange,
            bool hasHostileWallOnly)
        {
            return ResolveExteriorMountBlockReason(
                isPhysicallyInsideHull,
                hasCompatibleWallInRange,
                hasHostileWallOnly,
                limitReached: false,
                blockedByOverlap: false);
        }

        /// <summary>
        /// Pure block-reason resolver including shared per-submarine cap and fixture-overlap rejection states.
        /// </summary>
        public static ExteriorMountBlockReason ResolveExteriorMountBlockReason(
            bool isPhysicallyInsideHull,
            bool hasCompatibleWallInRange,
            bool hasHostileWallOnly,
            bool limitReached,
            bool blockedByOverlap)
        {
            if (isPhysicallyInsideHull)
            {
                return ExteriorMountBlockReason.InsideSubmarine;
            }
            if (hasCompatibleWallInRange)
            {
                if (limitReached)
                {
                    return ExteriorMountBlockReason.LimitReached;
                }
                if (blockedByOverlap)
                {
                    return ExteriorMountBlockReason.BlockedByOverlap;
                }
                return ExteriorMountBlockReason.Ready;
            }
            if (hasHostileWallOnly)
            {
                return ExteriorMountBlockReason.HostileTeam;
            }
            return ExteriorMountBlockReason.NoOuterHullInRange;
        }

        /// <summary>
        /// Returns the outward center offset from the solid hull body face to the mounted retrofit emitter's center,
        /// seating the pod's feet <see cref="MountEmbedPx"/> pixels into the solid outer armor so no air gap appears.
        /// </summary>
        public static float ComputeMountCenterOffsetPx(float podHalfHeightPx)
        {
            float halfH = (float.IsFinite(podHalfHeightPx) && podHalfHeightPx > 0f)
                ? podHalfHeightPx
                : DefaultSmallPodHalfHeightPx;
            return Math.Max(8f, halfH - MountEmbedPx);
        }

        /// <summary>
        /// Resolves the mounted retrofit pod's half-height perpendicular to the hull face in world pixels
        /// (24 px for Small, 28 px for Large).
        /// </summary>
        public static float GetPodHalfHeightPx(Item? item)
        {
            if (item == null)
            {
                return DefaultSmallPodHalfHeightPx;
            }
            if (item.Rect.Height > 8)
            {
                return item.Rect.Height * 0.5f;
            }
            if (item.Prefab != null && item.Prefab.Identifier == ShieldDefinitions.IdSubRetrofitLarge)
            {
                return DefaultLargePodHalfHeightPx;
            }
            try
            {
                if (item.HasTag(LargeShieldEmitterTag))
                {
                    return DefaultLargePodHalfHeightPx;
                }
            }
            catch { }
            return DefaultSmallPodHalfHeightPx;
        }

        /// <summary>
        /// Pure solid-body surface snap calculation for an exterior hull wall.
        /// Uses the structure's actual physics body center (<paramref name="wallWorldPos"/> + <paramref name="bodyOffsetScaled"/>)
        /// and solid body dimensions (<paramref name="bodyWidth"/> x <paramref name="bodyHeight"/>) rather than padded sprite
        /// <c>WorldRect</c> bounds so retrofit pods seat flush on horizontal, vertical, flipped, and sloped shells alike.
        /// </summary>
        public static void ComputeOuterHullSnapGeometry(
            Vector2 queryWorldPos,
            Vector2 wallWorldPos,
            Vector2 bodyOffsetScaled,
            Vector2 wallDirUnit,
            Vector2 outwardUnit,
            float bodyWidth,
            float bodyHeight,
            bool isHorizontal,
            float podHalfHeightPx,
            out Vector2 hullFaceWorldPos,
            out Vector2 snapWorldPos)
        {
            Vector2 wallBodyCenter = wallWorldPos + bodyOffsetScaled;
            Vector2 dir = wallDirUnit.LengthSquared() > 1e-4f
                ? Vector2.Normalize(wallDirUnit)
                : (isHorizontal ? Vector2.UnitX : Vector2.UnitY);
            Vector2 outward = outwardUnit.LengthSquared() > 1e-4f
                ? Vector2.Normalize(outwardUnit)
                : new Vector2(-dir.Y, dir.X);

            float bodyLen = isHorizontal ? bodyWidth : bodyHeight;
            float bodyThick = isHorizontal ? bodyHeight : bodyWidth;
            float halfLen = Math.Max(16f, bodyLen * 0.5f);
            float bodyHalfThick = Math.Max(4f, bodyThick * 0.5f);

            float along = Math.Clamp(Vector2.Dot(queryWorldPos - wallBodyCenter, dir), -halfLen, halfLen);
            Vector2 baseOnWall = wallBodyCenter + dir * along;
            hullFaceWorldPos = baseOnWall + outward * bodyHalfThick;
            snapWorldPos = hullFaceWorldPos + outward * ComputeMountCenterOffsetPx(podHalfHeightPx);
        }

        internal static bool IsPhysicallyInsideAnyHull(Vector2 worldPos)
        {
            return Hull.FindHull(worldPos, null, useWorldCoordinates: true, inclusive: false) != null;
        }

        /// <summary>
        /// Single-source-of-truth placement evaluator shared by <see cref="CanBeAttachedPostfix"/>,
        /// client HUD status prompts, and world-space flush-snap / arc previews.
        /// </summary>
        public static ExteriorMountPlacement EvaluateExteriorMountPlacement(
            Item? item,
            Character? user,
            Vector2 attachWorldPos)
        {
            if (item == null || item.Removed || user == null || user.Removed || !item.HasTag(ExteriorMountableTag))
            {
                return new ExteriorMountPlacement { Reason = ExteriorMountBlockReason.InvalidTarget };
            }

            double now = Timing.TotalTime;
            Vector2 userPos = user.WorldPosition;
            if (now > 0.0 &&
                now == _placementCacheTime &&
                ReferenceEquals(_placementCacheItem, item) &&
                ReferenceEquals(_placementCacheUser, user) &&
                Vector2.DistanceSquared(_placementCacheAttachPos, attachWorldPos) <= 0.25f &&
                Vector2.DistanceSquared(_placementCacheUserPos, userPos) <= 0.25f)
            {
                return _placementCacheResult;
            }

            ExteriorMountPlacement result = EvaluateExteriorMountPlacementUncached(item, user, attachWorldPos, userPos);

            if (now > 0.0)
            {
                _placementCacheTime = now;
                _placementCacheItem = item;
                _placementCacheUser = user;
                _placementCacheAttachPos = attachWorldPos;
                _placementCacheUserPos = userPos;
                _placementCacheResult = result;
            }

            return result;
        }

        private static ExteriorMountPlacement EvaluateExteriorMountPlacementUncached(
            Item item,
            Character user,
            Vector2 attachWorldPos,
            Vector2 userPos)
        {
            var holdable = item.GetComponent<Holdable>();
            if (holdable == null || !holdable.Attachable || !holdable.Reattachable)
            {
                return new ExteriorMountPlacement { Reason = ExteriorMountBlockReason.InvalidTarget };
            }

            if (IsPhysicallyInsideAnyHull(userPos))
            {
                return new ExteriorMountPlacement { Reason = ExteriorMountBlockReason.InsideSubmarine };
            }

            Vector2 probePos = attachWorldPos == Vector2.Zero ? userPos : attachWorldPos;
            float podHalfH = GetPodHalfHeightPx(item);

            // Single-pass scan over Structure.WallList resolves both compatible nearest hull AND hostile-only presence
            if (TryFindNearestOuterHullStructureCore(
                probePos,
                user.TeamID,
                MaxExteriorAttachDistancePx,
                podHalfH,
                out Structure? targetWall,
                out Vector2 hullFaceWorldPos,
                out Vector2 snapWorldPos,
                out Vector2 outwardNormal,
                out bool foundHostileOuterWall) &&
                targetWall != null)
            {
                float facingDeg = ShieldMath.VectorToAngleDeg(outwardNormal);
                float wallRotDeg = ShieldMath.DeltaAngleDeg(90f, facingDeg);
                var candidate = new ExteriorMountPlacement
                {
                    Reason = ExteriorMountBlockReason.Ready,
                    Wall = targetWall,
                    HullFaceWorldPos = hullFaceWorldPos,
                    SnapWorldPos = snapWorldPos,
                    OutwardNormal = outwardNormal,
                    FacingDeg = facingDeg,
                    WallRotDeg = wallRotDeg
                };
                ExteriorMountBlockReason blockReason = CheckExteriorMountOverlapOrLimit(holdable, item, in candidate);
                if (blockReason != ExteriorMountBlockReason.Ready)
                {
                    return new ExteriorMountPlacement
                    {
                        Reason = blockReason,
                        Wall = targetWall,
                        HullFaceWorldPos = hullFaceWorldPos,
                        SnapWorldPos = snapWorldPos,
                        OutwardNormal = outwardNormal,
                        FacingDeg = facingDeg,
                        WallRotDeg = wallRotDeg
                    };
                }
                return candidate;
            }

            return new ExteriorMountPlacement
            {
                Reason = ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false,
                    hasCompatibleWallInRange: false,
                    hasHostileWallOnly: foundHostileOuterWall)
            };
        }

        /// <summary>
        /// Resolves the shared per-submarine attachment cap group for Aegis attachable submarine shields:
        /// <c>subshield_core_360</c> + <c>subshield_phase_emp</c> share group <c>"shieldcore"</c> (cap 1);
        /// <c>subshield_retrofit_small</c> + <c>subshield_retrofit_large</c> share group <c>"shieldretrofit"</c> (cap 2).
        /// </summary>
        public static bool TryGetSharedMountLimitGroup(string? itemIdentifier, out string groupKey, out int sharedCap)
        {
            if (string.IsNullOrWhiteSpace(itemIdentifier))
            {
                groupKey = string.Empty;
                sharedCap = 0;
                return false;
            }
            if (itemIdentifier.Equals(ShieldDefinitions.IdSubCore360, StringComparison.OrdinalIgnoreCase) ||
                itemIdentifier.Equals(ShieldDefinitions.IdSubPhaseEmp, StringComparison.OrdinalIgnoreCase))
            {
                groupKey = ShieldDefinitions.SwapIdShieldCore;
                sharedCap = MaxAttachedCoresPerSub;
                return true;
            }
            if (itemIdentifier.Equals(ShieldDefinitions.IdSubRetrofitSmall, StringComparison.OrdinalIgnoreCase) ||
                itemIdentifier.Equals(ShieldDefinitions.IdSubRetrofitLarge, StringComparison.OrdinalIgnoreCase))
            {
                groupKey = ShieldDefinitions.SwapIdShieldRetrofit;
                sharedCap = MaxAttachedRetrofitsPerSub;
                return true;
            }

            groupKey = string.Empty;
            sharedCap = 0;
            return false;
        }

        /// <summary>
        /// Pure predicate evaluating whether attaching an item would exceed its shared per-submarine group cap
        /// (or stricter prefab <c>MaxAttachedPerSub</c>).
        /// </summary>
        public static bool IsSharedMountLimitReached(string? itemIdentifier, int currentlyAttachedInGroup, int itemMaxPerSub = 0)
        {
            int effectiveCap = itemMaxPerSub > 0 ? itemMaxPerSub : int.MaxValue;
            if (TryGetSharedMountLimitGroup(itemIdentifier, out _, out int sharedCap) && sharedCap > 0)
            {
                effectiveCap = Math.Min(effectiveCap, sharedCap);
            }
            if (effectiveCap == int.MaxValue) { return false; }
            return currentlyAttachedInGroup >= effectiveCap;
        }

        internal static int CountAttachedInSharedMountGroup(Submarine? targetSub, string groupKey, Item? excludeItem = null)
        {
            if (targetSub == null || targetSub.Removed || string.IsNullOrEmpty(groupKey)) { return 0; }
            var items = Item.ItemList;
            if (items == null || items.Count == 0) { return 0; }

            int count = 0;
            for (int i = 0; i < items.Count; i++)
            {
                Item other = items[i];
                if (other == null || other.Removed || ReferenceEquals(other, excludeItem) || other.ParentInventory != null)
                {
                    continue;
                }
                if (!ReferenceEquals(other.Submarine, targetSub)) { continue; }
                string? otherId = other.Prefab?.Identifier.Value;
                if (!TryGetSharedMountLimitGroup(otherId, out string otherGroup, out _) ||
                    !otherGroup.Equals(groupKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var otherHoldable = other.GetComponent<Holdable>();
                if (otherHoldable == null || !otherHoldable.Attachable || otherHoldable.Attached)
                {
                    count++;
                }
            }
            return count;
        }

        private static bool HasBlockingExteriorMountOverlapOrLimit(
            Holdable holdable,
            Item item,
            in ExteriorMountPlacement placement)
        {
            return CheckExteriorMountOverlapOrLimit(holdable, item, in placement) != ExteriorMountBlockReason.Ready;
        }

        internal static ExteriorMountBlockReason CheckExteriorMountOverlapOrLimit(
            Holdable holdable,
            Item item,
            in ExteriorMountPlacement placement)
        {
            var items = Item.ItemList;
            if (items == null || items.Count == 0) { return ExteriorMountBlockReason.Ready; }

            Submarine? targetSub = placement.Wall?.Submarine;
            int maxPerSub = holdable.MaxAttachedPerSub;
            int attachedSamePrefabCount = 0;
            int attachedSharedGroupCount = 0;
            Identifier ownPrefabId = item.Prefab?.Identifier ?? Identifier.Empty;
            bool hasSharedGroup = TryGetSharedMountLimitGroup(ownPrefabId.Value, out string sharedGroupKey, out int sharedCap);
            int effectiveSharedCap = hasSharedGroup
                ? (maxPerSub > 0 ? Math.Min(maxPerSub, sharedCap) : sharedCap)
                : 0;

            Vector2 snapPos = placement.SnapWorldPos;
            Vector2 hullFacePos = placement.HullFaceWorldPos;
            float thisHalfH = GetPodHalfHeightPx(item);
            float thisSpan = Math.Max(40f, Math.Max(item.Rect.Width, item.Rect.Height) * 0.5f);
            float fixturePadSq = Math.Max(14f, thisHalfH * 0.6f);
            fixturePadSq *= fixturePadSq;
            const float facePadSq = 8f * 8f;
            bool blockedByOverlap = false;

            for (int i = 0; i < items.Count; i++)
            {
                Item other = items[i];
                if (other == null || other.Removed || ReferenceEquals(other, item) || other.ParentInventory != null)
                {
                    continue;
                }

                // Honor shared per-submarine retrofit/core group cap (e.g., max 2 retrofits total across Small + Large)
                if (hasSharedGroup &&
                    targetSub != null &&
                    ReferenceEquals(other.Submarine, targetSub) &&
                    other.Prefab != null &&
                    TryGetSharedMountLimitGroup(other.Prefab.Identifier.Value, out string otherGroup, out _) &&
                    otherGroup.Equals(sharedGroupKey, StringComparison.OrdinalIgnoreCase))
                {
                    var otherHoldable = other.GetComponent<Holdable>();
                    if (otherHoldable == null || !otherHoldable.Attachable || otherHoldable.Attached)
                    {
                        attachedSharedGroupCount++;
                        if (attachedSharedGroupCount >= effectiveSharedCap)
                        {
                            return ExteriorMountBlockReason.LimitReached;
                        }
                    }
                }

                // Honor vanilla Holdable.MaxAttachedPerSub when configured (> 0)
                if (maxPerSub > 0 &&
                    targetSub != null &&
                    ReferenceEquals(other.Submarine, targetSub) &&
                    !ownPrefabId.IsEmpty &&
                    other.Prefab != null &&
                    other.Prefab.Identifier == ownPrefabId)
                {
                    var otherHoldable = other.GetComponent<Holdable>();
                    if (otherHoldable != null && otherHoldable.Attached)
                    {
                        attachedSamePrefabCount++;
                        if (attachedSamePrefabCount >= maxPerSub)
                        {
                            return ExteriorMountBlockReason.LimitReached;
                        }
                    }
                }

                if (blockedByOverlap || Vector2.DistanceSquared(other.WorldPosition, snapPos) > 220f * 220f)
                {
                    continue;
                }

                // Reject stacking directly over another attached exterior-mountable pod
                if (other.HasTag(ExteriorMountableTag))
                {
                    var otherHoldable = other.GetComponent<Holdable>();
                    if (otherHoldable != null && otherHoldable.Attached)
                    {
                        float otherSpan = Math.Max(40f, Math.Max(other.Rect.Width, other.Rect.Height) * 0.5f);
                        float minDist = (thisSpan + otherSpan) * 0.75f;
                        if (Vector2.DistanceSquared(other.WorldPosition, snapPos) < minDist * minDist)
                        {
                            blockedByOverlap = true;
                        }
                    }
                    continue;
                }

                // Reject bolting over exterior turrets or hatches/doors
                if (other.GetComponent<Turret>() != null || other.GetComponent<Door>() != null)
                {
                    Rectangle or = other.WorldRect;
                    float minX = or.X;
                    float maxX = or.X + or.Width;
                    float maxY = or.Y;
                    float minY = or.Y - or.Height;

                    float cx = Math.Clamp(snapPos.X, minX, maxX);
                    float cy = Math.Clamp(snapPos.Y, minY, maxY);
                    if (Vector2.DistanceSquared(snapPos, new Vector2(cx, cy)) < fixturePadSq)
                    {
                        blockedByOverlap = true;
                        continue;
                    }

                    float fx = Math.Clamp(hullFacePos.X, minX, maxX);
                    float fy = Math.Clamp(hullFacePos.Y, minY, maxY);
                    if (Vector2.DistanceSquared(hullFacePos, new Vector2(fx, fy)) < facePadSq)
                    {
                        blockedByOverlap = true;
                    }
                }
            }

            return blockedByOverlap
                ? ExteriorMountBlockReason.BlockedByOverlap
                : ExteriorMountBlockReason.Ready;
        }

        private static void PushFreshAttachContext(
            Item? item,
            CharacterTeamType? attacherTeam,
            Vector2? attacherWorldPos,
            bool isNetworkSync,
            out FreshAttachContext prev)
        {
            prev = _freshAttachContext;
            _freshAttachContext = new FreshAttachContext
            {
                Active = true,
                Item = item,
                AttacherTeam = attacherTeam,
                AttacherWorldPos = attacherWorldPos,
                IsNetworkSync = isNetworkSync
            };
        }

        private static bool ShouldTrackAttachContext(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            if (item.HasTag(ExteriorMountableTag)) { return true; }
            return TryGetSharedMountLimitGroup(item.Prefab?.Identifier.Value, out _, out _);
        }

        private static void HoldableUsePrefix(Holdable __instance, Character character, out FreshAttachContext __state)
        {
            var item = __instance?.Item;
            if (__instance != null && ShouldTrackAttachContext(item) && character != null && !character.Removed)
            {
                PushFreshAttachContext(item, character.TeamID, character.WorldPosition, isNetworkSync: false, out __state);
                return;
            }
            __state = _freshAttachContext;
        }

        private static Exception? HoldableUseFinalizer(FreshAttachContext __state, Exception? __exception)
        {
            _freshAttachContext = __state;
            return __exception;
        }

#if CLIENT
        private static void ClientEventReadPrefix(Holdable __instance, out FreshAttachContext __state)
        {
            var item = __instance?.Item;
            if (__instance != null && ShouldTrackAttachContext(item))
            {
                PushFreshAttachContext(item, attacherTeam: null, attacherWorldPos: null, isNetworkSync: true, out __state);
                return;
            }
            __state = _freshAttachContext;
        }

        private static Exception? ClientEventReadFinalizer(FreshAttachContext __state, Exception? __exception)
        {
            _freshAttachContext = __state;
            return __exception;
        }
#elif SERVER
        private static void ServerEventReadPrefix(Holdable __instance, Client c, out FreshAttachContext __state)
        {
            var item = __instance?.Item;
            if (__instance != null && ShouldTrackAttachContext(item))
            {
                Character? ch = c?.Character;
                CharacterTeamType? team = (ch != null && !ch.Removed) ? ch.TeamID : null;
                Vector2? pos = (ch != null && !ch.Removed) ? ch.WorldPosition : null;
                PushFreshAttachContext(item, team, pos, isNetworkSync: true, out __state);
                return;
            }
            __state = _freshAttachContext;
        }

        private static Exception? ServerEventReadFinalizer(FreshAttachContext __state, Exception? __exception)
        {
            _freshAttachContext = __state;
            return __exception;
        }
#endif

        private static void CanBeAttachedPostfix(Holdable __instance, Character user, ref bool __result)
        {
            try
            {
                if (__instance?.Item == null || !__instance.Attachable || user == null) { return; }

#if CLIENT
                // Keep Submarine Editor free placement completely untouched
                if (Screen.Selected == GameMain.SubEditorScreen) { return; }
#endif

                // Enforce shared per-submarine cap on interior attachable shield cores (Base 360° + Heavy EMP share cap = 1)
                if (!__instance.Item.HasTag(ExteriorMountableTag))
                {
                    if (!__result) { return; }
                    string? itemId = __instance.Item.Prefab?.Identifier.Value;
                    if (TryGetSharedMountLimitGroup(itemId, out string groupKey, out _))
                    {
                        Submarine? targetSub = user.Submarine ?? __instance.Item.Submarine;
                        if (targetSub != null)
                        {
                            int existingCount = CountAttachedInSharedMountGroup(targetSub, groupKey, excludeItem: __instance.Item);
                            if (IsSharedMountLimitReached(itemId, existingCount, __instance.MaxAttachedPerSub))
                            {
                                __result = false;
                            }
                        }
                    }
                    return;
                }

                if (!__instance.Reattachable) { return; }

                Vector2 attachPos = __instance.GetAttachPosition(user, useWorldCoordinates: true);
                if (attachPos == Vector2.Zero)
                {
                    attachPos = user.WorldPosition;
                }

                ExteriorMountPlacement placement = EvaluateExteriorMountPlacement(__instance.Item, user, attachPos);
                __result = placement.IsReady;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.CanBeAttachedPostfix error: {ex.Message}");
            }
        }

        private static void CanBeDeattachedPostfix(Holdable __instance, ref bool __result)
        {
            try
            {
                if (__result) { return; }
                var item = __instance?.Item;
                if (__instance == null || item == null || item.Removed) { return; }
                if (!__instance.Attachable || !__instance.Attached || __instance.TemporarilyDisableDetaching) { return; }
                if (!item.HasTag(ExteriorMountableTag)) { return; }
                if (item.CurrentHull != null) { return; }

                // Respect ConnectionPanel lock & AllowRewiring server setting (matching vanilla Holdable.CanBeDeattached)
                var panel = item.GetComponent<ConnectionPanel>();
                if (panel != null && !panel.AlwaysAllowRewiring)
                {
                    if (panel.Locked || panel.TemporarilyLocked) { return; }
                    var settings = GameMain.NetworkMember?.ServerSettings;
                    if (settings != null && !settings.AllowRewiring) { return; }
                }

                if (item.Submarine != null &&
                    (__instance.AttachTargetStructure != null ||
                     TryFindNearestOuterHullStructure(item.WorldPosition, item.Submarine.TeamID, MaxExteriorAttachDistancePx, out _, out _, out _)))
                {
                    __result = true;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.CanBeDeattachedPostfix error: {ex.Message}");
            }
        }

        private static bool AttachToWallPrefix(Holdable __instance, ref Item __result, out AttachPreState __state)
        {
            __state = default;
            try
            {
                var item = __instance?.Item;
                if (__instance == null || item == null || item.Removed) { return true; }

                bool isExterior = item.HasTag(ExteriorMountableTag);
                string? itemId = item.Prefab?.Identifier.Value;
                bool hasSharedGroup = TryGetSharedMountLimitGroup(itemId, out string groupKey, out _);
                if (!isExterior && !hasSharedGroup) { return true; }

                __state.WasAlreadyAttached = __instance.Attached || (item.Submarine != null && __instance.AttachTargetStructure != null);
                __state.PrevSubmarine = item.Submarine;

                FreshAttachContext ctx = _freshAttachContext;
                if (ctx.Active && ReferenceEquals(ctx.Item, item))
                {
                    __state.HasFreshAttachContext = true;
                    __state.IsNetworkSync = ctx.IsNetworkSync;
                    __state.AttacherTeam = ctx.AttacherTeam;
                    __state.AttacherWorldPos = ctx.AttacherWorldPos;
                }
                else if (__instance.Picker != null && !__instance.Picker.Removed)
                {
                    __state.HasFreshAttachContext = true;
                    __state.AttacherTeam = __instance.Picker.TeamID;
                    __state.AttacherWorldPos = __instance.Picker.WorldPosition;
                }

                bool isReload = __state.WasAlreadyAttached ||
                                ClassifyIsReload(__state.HasFreshAttachContext, __state.IsNetworkSync, __state.PrevSubmarine != null);

                // Server-authoritative validation before vanilla AttachToWall mutates Attached/item.body
                // (DedicatedServer Holdable.ServerEventRead bypasses CanBeAttached completely!)
                if (!isReload && AegisShieldsMod.IsAuthoritative)
                {
#if CLIENT
                    if (Screen.Selected == GameMain.SubEditorScreen) { return true; }
#endif
                    if (!isExterior)
                    {
                        Submarine? targetSub = item.Submarine ?? Hull.FindHull(item.WorldPosition, null, useWorldCoordinates: true, inclusive: true)?.Submarine;
                        if (targetSub != null)
                        {
                            int existingCount = CountAttachedInSharedMountGroup(targetSub, groupKey, excludeItem: item);
                            if (IsSharedMountLimitReached(itemId, existingCount, __instance.MaxAttachedPerSub))
                            {
                                __state.RejectedInPrefix = true;
                                __result = item;
                                return false;
                            }
                        }
                        return true;
                    }

                    // Fresh exterior mount validation: reject inside-hull, out-of-range/hostile wall, shared cap, and fixture overlap
                    if (__state.AttacherWorldPos.HasValue && IsPhysicallyInsideAnyHull(__state.AttacherWorldPos.Value))
                    {
                        __state.RejectedInPrefix = true;
                        __result = item;
                        return false;
                    }

                    CharacterTeamType? requiredTeam = __state.AttacherTeam ?? item.Submarine?.TeamID;
                    float podHalfH = GetPodHalfHeightPx(item);
                    if (!TryFindNearestOuterHullStructure(
                        item.WorldPosition,
                        requiredTeam,
                        MaxExteriorAttachDistancePx,
                        podHalfH,
                        out Structure? targetWall,
                        out Vector2 hullFacePos,
                        out Vector2 snapPos,
                        out Vector2 outwardNormal) ||
                        targetWall?.Submarine == null)
                    {
                        __state.RejectedInPrefix = true;
                        __result = item;
                        return false;
                    }

                    var candidate = new ExteriorMountPlacement
                    {
                        Reason = ExteriorMountBlockReason.Ready,
                        Wall = targetWall,
                        HullFaceWorldPos = hullFacePos,
                        SnapWorldPos = snapPos,
                        OutwardNormal = outwardNormal
                    };
                    if (CheckExteriorMountOverlapOrLimit(__instance, item, in candidate) != ExteriorMountBlockReason.Ready)
                    {
                        __state.RejectedInPrefix = true;
                        __result = item;
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.AttachToWallPrefix error: {ex.Message}");
            }
            return true;
        }

        private static void AttachToWallPostfix(Holdable __instance, Item __result, AttachPreState __state)
        {
            try
            {
                if (__state.RejectedInPrefix) { return; }
                var targetItem = __result ?? __instance?.Item;
                if (__instance == null || targetItem == null || targetItem.Removed) { return; }
                if (!targetItem.HasTag(ExteriorMountableTag)) { return; }

                // On map/submarine load (RefreshAttachedState -> AttachToWall), the kit is already positioned on its
                // submarine with saved Rotation and aegis_angle: bind AttachTargetStructure without overwriting saved aim/position.
                bool isReload = __state.WasAlreadyAttached ||
                                ClassifyIsReload(__state.HasFreshAttachContext, __state.IsNetworkSync, __state.PrevSubmarine != null);

                if (isReload)
                {
                    if (targetItem.CurrentHull != null) { return; }
                }
                else if (__state.AttacherWorldPos.HasValue)
                {
                    // Fresh EVA attach: verify the attacher's physical position outside any hull rather than bailing on
                    // targetItem.CurrentHull (cursor may have clipped slightly past the outer wall face before snapping).
                    if (IsPhysicallyInsideAnyHull(__state.AttacherWorldPos.Value))
                    {
                        RollbackFailedExteriorAttach(__instance, targetItem);
                        return;
                    }
                }
                else if (!__state.IsNetworkSync && targetItem.CurrentHull != null)
                {
                    RollbackFailedExteriorAttach(__instance, targetItem);
                    return;
                }

                if (!TrySnapAndBindExteriorMount(__instance, targetItem, __state.AttacherTeam, isReload) && !isReload)
                {
                    // Never strand a retrofit kit frozen in mid-ocean with Attached=true and item.body=null
                    RollbackFailedExteriorAttach(__instance, targetItem);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.AttachToWallPostfix error: {ex.Message}");
            }
        }

        private static void RollbackFailedExteriorAttach(Holdable holdable, Item item)
        {
            if (holdable == null || item == null || item.Removed || !holdable.Attached) { return; }
            try
            {
                if (item.body == null && holdable.originalBody != null)
                {
                    item.body = holdable.originalBody;
                }
                holdable.DeattachFromWall();
                if (item.body != null)
                {
                    item.body.Enabled = true;
                }
                holdable.IsActive = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.RollbackFailedExteriorAttach error: {ex.Message}");
            }
        }

        private static bool TrySnapAndBindExteriorMount(Holdable holdable, Item item, CharacterTeamType? attacherTeam, bool isReload)
        {
            CharacterTeamType? requiredTeam = attacherTeam ?? item.Submarine?.TeamID;
            Vector2 probePos = item.WorldPosition;
            float podHalfH = GetPodHalfHeightPx(item);

            if (!TryFindNearestOuterHullStructure(
                probePos,
                requiredTeam,
                MaxExteriorAttachDistancePx,
                podHalfH,
                out Structure? targetStructure,
                out _,
                out Vector2 snapWorldPos,
                out Vector2 outwardNormal))
            {
                return false;
            }

            if (targetStructure?.Submarine == null) { return false; }

            var targetSub = targetStructure.Submarine;
            item.Submarine = targetSub;
            holdable.AttachTargetStructure = targetStructure;

            // On map/save reload, preserve saved position, Rotation, FacingAngleDeg, and FixedMode
            if (isReload)
            {
                Vector2 existingLocalSim = ConvertUnits.ToSimUnits(item.Position);
                if (holdable.originalBody != null)
                {
                    holdable.originalBody.Submarine = targetSub;
                    holdable.originalBody.SetTransformIgnoreContacts(existingLocalSim, item.RotationRad, setPrevTransform: true);
                }
                return true;
            }

            // Fresh exterior mount: always clear any clipped interior CurrentHull before snapping onto the outer wall face
            item.CurrentHull = null;

            // Convert world-space snap point into submarine-local SimUnits so the mounted kit moves with the sub
            Vector2 subLocalDisplayPos = snapWorldPos - targetSub.Position;
            Vector2 subLocalSimPos = ConvertUnits.ToSimUnits(subLocalDisplayPos);
            float outwardAngleDeg = ShieldMath.VectorToAngleDeg(outwardNormal);

            // Align mounted housing flush along the hull tangent (works for horizontal, vertical, and sloped walls:
            // upright housing = 0° at dorsal 90° normal, +90° CW at bow 0° normal, 180° at ventral 270°, -90° at stern 180°).
            float mountRotationDeg = ShieldMath.DeltaAngleDeg(90f, outwardAngleDeg);
            float mountRotationRad = MathHelper.ToRadians(mountRotationDeg);

            try
            {
                item.SetTransform(subLocalSimPos, mountRotationRad, findNewHull: false, setPrevTransform: true, forceSubmarine: targetSub);
                item.CurrentHull = null;
                // Holdable.AttachToWall sets item.body = null before returning, so Item.SetTransform ignores rotation
                // and Holdable.ServerEventWrite sends originalBody.SimPosition! Update both explicitly.
                item.Rotation = mountRotationDeg;
                if (holdable.originalBody != null)
                {
                    holdable.originalBody.Submarine = targetSub;
                    holdable.originalBody.SetTransformIgnoreContacts(subLocalSimPos, mountRotationRad, setPrevTransform: true);
                }
                if (item.body != null)
                {
                    item.body.Submarine = targetSub;
                    item.body.LinearVelocity = Vector2.Zero;
                    item.body.AngularVelocity = 0f;
                }

                // Item.set_Rotation returns early outside SubEditorScreen without updating LightComponents — refresh explicitly
                foreach (var light in item.GetComponents<LightComponent>())
                {
                    light.SetLightSourceTransform();
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.SetTransform fallback: {ex.Message}");
            }

            // Initialize fixed exterior hull barrier orientation along the outward hull normal on fresh attach
            var state = ShieldStateStore.GetOrCreate(item);
            if (state != null)
            {
                bool fixedOnly = !state.ShieldDef.SupportsSteering;
                float sweep = fixedOnly
                    ? Math.Clamp(state.ShieldDef.ArcWidthDegrees, 10f, 360f)
                    : (state.ShieldDef.DefaultSweepDegrees > 1f
                        ? Math.Clamp(state.ShieldDef.DefaultSweepDegrees, 10f, 360f)
                        : 160f);
                state.MountCenterDeg = outwardAngleDeg;
                state.MountSweepDeg = sweep;
                state.HasExplicitMountLimits = true;

                // Record attacher faction when bolted onto a neutral/Beacon Station structure (TeamID == None)
                if (targetSub.TeamID == CharacterTeamType.None &&
                    attacherTeam.HasValue &&
                    attacherTeam.Value != CharacterTeamType.None)
                {
                    state.OwnerTeam = attacherTeam.Value;
                    state.HasExplicitOwnerTeam = true;
                }

                // Never clobber already-synced aim/enabled state on mid-round MP client Holdable.ClientEventRead
                if (AegisShieldsMod.IsAuthoritative || state.LastSyncTime <= 0.0)
                {
                    state.FacingAngleDeg = outwardAngleDeg;
                    state.FixedMode = state.ShieldDef.SupportsFixedMode;
                    if (state.ShieldDef.DefaultEnabled)
                    {
                        state.IsEnabled = true;
                    }
                }
                if (AegisShieldsMod.IsAuthoritative)
                {
                    state.MarkDirty();
                }
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
            return true;
        }

        /// <summary>
        /// Scans <see cref="Structure.WallList"/> for the closest solid exterior hull structure belonging to
        /// a mount-compatible team (when <paramref name="requiredTeam"/> is provided) within
        /// <paramref name="maxDistancePx"/>, computing both the flush outer-edge snap position and outward unit normal.
        /// </summary>
        public static bool TryFindNearestOuterHullStructure(
            Vector2 worldPos,
            CharacterTeamType? requiredTeam,
            float maxDistancePx,
            out Structure? bestStructure,
            out Vector2 bestSnapWorldPos,
            out Vector2 bestOutwardNormal)
        {
            return TryFindNearestOuterHullStructureCore(
                worldPos,
                requiredTeam,
                maxDistancePx,
                DefaultSmallPodHalfHeightPx,
                out bestStructure,
                out _,
                out bestSnapWorldPos,
                out bestOutwardNormal,
                out _);
        }

        /// <summary>
        /// Scans <see cref="Structure.WallList"/> for the closest solid exterior hull structure belonging to
        /// a mount-compatible team (when <paramref name="requiredTeam"/> is provided) within
        /// <paramref name="maxDistancePx"/>, using each structure's solid physics body geometry
        /// (<see cref="Structure.BodyOffset"/>, <see cref="Structure.BodyWidth"/>, <see cref="Structure.BodyHeight"/>)
        /// to return both the exact outer hull face point and the flush-seated emitter snap center.
        /// </summary>
        public static bool TryFindNearestOuterHullStructure(
            Vector2 worldPos,
            CharacterTeamType? requiredTeam,
            float maxDistancePx,
            float podHalfHeightPx,
            out Structure? bestStructure,
            out Vector2 bestHullFaceWorldPos,
            out Vector2 bestSnapWorldPos,
            out Vector2 bestOutwardNormal)
        {
            return TryFindNearestOuterHullStructureCore(
                worldPos,
                requiredTeam,
                maxDistancePx,
                podHalfHeightPx,
                out bestStructure,
                out bestHullFaceWorldPos,
                out bestSnapWorldPos,
                out bestOutwardNormal,
                out _);
        }

        private static bool TryFindNearestOuterHullStructureCore(
            Vector2 worldPos,
            CharacterTeamType? requiredTeam,
            float maxDistancePx,
            float podHalfHeightPx,
            out Structure? bestStructure,
            out Vector2 bestHullFaceWorldPos,
            out Vector2 bestSnapWorldPos,
            out Vector2 bestOutwardNormal,
            out bool foundHostileOuterWall)
        {
            bestStructure = null;
            bestHullFaceWorldPos = worldPos;
            bestSnapWorldPos = worldPos;
            bestOutwardNormal = Vector2.UnitY;
            foundHostileOuterWall = false;

            var walls = Structure.WallList;
            if (walls == null || walls.Count == 0) { return false; }

            float maxDistSq = maxDistancePx * maxDistancePx;
            float bestDistSq = maxDistSq;
            float coarseMaxDistSq = (maxDistancePx + 48f) * (maxDistancePx + 48f);

            for (int i = 0; i < walls.Count; i++)
            {
                var wall = walls[i];
                if (wall == null || wall.Removed || !wall.HasBody || wall.Submarine == null || wall.Submarine.Removed)
                {
                    continue;
                }

                bool teamCompatible = IsCompatibleMountTeam(wall.Submarine.TeamID, requiredTeam);
                if (!teamCompatible && (bestStructure != null || foundHostileOuterWall))
                {
                    continue;
                }

                Rectangle wr = wall.WorldRect;
                // In Barotrauma world coordinates (Y up), WorldRect has Left=X, Right=X+Width, Top=Y, Bottom=Y-Height
                float minX = wr.X;
                float maxX = wr.X + wr.Width;
                float maxY = wr.Y;
                float minY = wr.Y - wr.Height;

                // Quick padded AABB rejection before solid-body face projection (48 px accommodates BodyOffset shifts)
                float clampedX = Math.Clamp(worldPos.X, minX, maxX);
                float clampedY = Math.Clamp(worldPos.Y, minY, maxY);
                float dx = worldPos.X - clampedX;
                float dy = worldPos.Y - clampedY;
                float coarseDistSq = dx * dx + dy * dy;
                if (coarseDistSq > coarseMaxDistSq) { continue; }

                int secIdx = wall.FindSectionIndex(worldPos, world: true, clamp: true);
                if (!SubmarineDamagePatches.IsOuterWallSection(wall, secIdx))
                {
                    continue;
                }

                if (!ShieldMath.TryGetSubmarineCenter(wall.Submarine, out Vector2 subCenter))
                {
                    subCenter = wall.Submarine.WorldPosition;
                }

                // Match Structure.CreateRectBody: solid physics body sits at WorldPosition + BodyOffset * Scale
                Vector2 bodyShift = wall.BodyOffset * wall.Scale;
                Vector2 wallBodyCenter = wall.WorldPosition + bodyShift;
                float bodyW = wall.BodyWidth > 0f ? wall.BodyWidth : wr.Width;
                float bodyH = wall.BodyHeight > 0f ? wall.BodyHeight : wr.Height;

                // Compute wall tangent & perpendicular normal respecting BodyRotation / DirectionUnit on sloped walls
                Vector2 rawDir = wall.DirectionUnit;
                Vector2 dir = rawDir.LengthSquared() > 0.01f
                    ? Vector2.Normalize(rawDir)
                    : (wall.IsHorizontal ? Vector2.UnitX : Vector2.UnitY);
                Vector2 normal = new Vector2(-dir.Y, dir.X);

                float sign = Vector2.Dot(worldPos - wallBodyCenter, normal) >= 0f ? 1f : -1f;
                Vector2 outward = normal * sign;

                ComputeOuterHullSnapGeometry(
                    worldPos,
                    wall.WorldPosition,
                    bodyShift,
                    dir,
                    outward,
                    bodyW,
                    bodyH,
                    wall.IsHorizontal,
                    podHalfHeightPx,
                    out Vector2 hullFacePt,
                    out Vector2 snapPt);

                // Verify outward normal points into open water rather than into an interior hull
                if (Hull.FindHull(hullFacePt + outward * 24f, null, useWorldCoordinates: true, inclusive: false) != null)
                {
                    outward = -outward;
                    ComputeOuterHullSnapGeometry(
                        worldPos,
                        wall.WorldPosition,
                        bodyShift,
                        dir,
                        outward,
                        bodyW,
                        bodyH,
                        wall.IsHorizontal,
                        podHalfHeightPx,
                        out hullFacePt,
                        out snapPt);
                }

                // Fallback outward check using submarine center if probes were ambiguous
                if (Vector2.Dot(outward, snapPt - subCenter) < -0.5f &&
                    Hull.FindHull(snapPt + outward * 16f, null, useWorldCoordinates: true, inclusive: false) != null)
                {
                    outward = -outward;
                    ComputeOuterHullSnapGeometry(
                        worldPos,
                        wall.WorldPosition,
                        bodyShift,
                        dir,
                        outward,
                        bodyW,
                        bodyH,
                        wall.IsHorizontal,
                        podHalfHeightPx,
                        out hullFacePt,
                        out snapPt);
                }

                float faceDistSq = Vector2.DistanceSquared(worldPos, hullFacePt);
                if (!teamCompatible)
                {
                    if (faceDistSq <= maxDistSq)
                    {
                        foundHostileOuterWall = true;
                    }
                    continue;
                }

                if (faceDistSq > bestDistSq) { continue; }

                bestDistSq = faceDistSq;
                bestStructure = wall;
                bestHullFaceWorldPos = hullFacePt;
                bestSnapWorldPos = snapPt;
                bestOutwardNormal = outward;
            }

            return bestStructure != null;
        }
    }
}

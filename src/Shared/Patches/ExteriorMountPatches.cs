using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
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
        public const float MaxTurretAddonEvaReachPx = 155f;
        public const float MaxTurretAddonInteriorCursorPadPx = 75f;
        public const float WrenchDetachHoldDurationSec = 1.5f;
        private const double TurretAddonActionDebounceSec = 0.35;
        private const double FeedbackMessageCooldownSec = 1.6;
        private static readonly Identifier TagWrench = new Identifier("wrench");
        private static readonly Identifier TagWrenchItem = new Identifier("wrenchitem");
        private static readonly Identifier TagDeattachTool = new Identifier("deattachtool");
        private static readonly Identifier TagMultitool = new Identifier("multitool");
        private static readonly Identifier TagTurretAmmoSource = new Identifier("turretammosource");

        public enum TurretAddonInstallReason
        {
            Ready = 0,
            InvalidModule = 1,
            NoTurretTargetInRange = 2,
            EmptyHardpoint = 3,
            WrongTurretSize = 4,
            AlreadyInstalled = 5,
            HostileTeam = 6,
            BrokenTarget = 7
        }

        public enum TurretAddonDetachReason
        {
            Ready = 0,
            InvalidTool = 1,
            NoEquippedTurretInRange = 2,
            HostileTeam = 3,
            RewiringLocked = 4
        }

        public readonly struct TurretAddonInstallCandidate
        {
            public TurretAddonInstallReason Reason { get; init; }
            public bool IsReady => Reason == TurretAddonInstallReason.Ready;
            public TurretAddonTier ModuleTier { get; init; }
            public TurretAddonTier TargetTurretTier { get; init; }
            public Item? InteractAnchor { get; init; }
            public Item? TargetTurret { get; init; }
            public bool IsInteriorInstall => InteractAnchor != null && TargetTurret != null && !ReferenceEquals(InteractAnchor, TargetTurret);
        }

        public readonly struct TurretAddonDetachCandidate
        {
            public TurretAddonDetachReason Reason { get; init; }
            public bool IsReady => Reason == TurretAddonDetachReason.Ready;
            public TurretAddonTier InstalledTier { get; init; }
            public Item? InteractAnchor { get; init; }
            public Item? TargetTurret { get; init; }
            public bool IsInteriorDetach => InteractAnchor != null && TargetTurret != null && !ReferenceEquals(InteractAnchor, TargetTurret);
        }

        private struct WrenchDetachHoldState
        {
            public ushort TargetTurretId;
            public float HeldSec;
            public double LastTickTime;
        }

        private static readonly Dictionary<ushort, double> _lastTurretAddonActionByChar = new Dictionary<ushort, double>();
        private static readonly Dictionary<ushort, WrenchDetachHoldState> _wrenchDetachHoldByChar = new Dictionary<ushort, WrenchDetachHoldState>();
#if CLIENT
        private static double _lastFeedbackMsgTime = -999.0;
#endif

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
            _lastTurretAddonActionByChar.Clear();
            _wrenchDetachHoldByChar.Clear();
#if CLIENT
            _lastFeedbackMsgTime = -999.0;
#endif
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

        internal static MethodInfo? FindMeleeWeaponUseMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(MeleeWeapon),
                nameof(MeleeWeapon.Use),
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

            // 4. Holdable.Use(float, Character) Prefix + Finalizer — captures live attacher team & physical EVA position,
            //    and handles per-turret Bastion Shield Module installation & Wrench detachment
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindHoldableUseMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate Holdable.Use(float, Character).",
                prefix: nameof(HoldableUsePrefix),
                finalizer: nameof(HoldableUseFinalizer));

            // 4b. MeleeWeapon.Use(float, Character) Prefix — suppresses wrench swing while actively unbolting a turret shield
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindMeleeWeaponUseMethod(),
                patchType,
                "ExteriorMountPatches: failed to locate MeleeWeapon.Use(float, Character).",
                prefix: nameof(MeleeWeaponUsePrefix));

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

        private static bool HoldableUsePrefix(
            Holdable __instance,
            float deltaTime,
            Character character,
            ref bool __result,
            out FreshAttachContext __state)
        {
            __state = _freshAttachContext;
            var item = __instance?.Item;
            if (__instance == null || item == null || item.Removed)
            {
                return true;
            }

            // 1. Turret-Mounted Bastion Shield Retrofit Module installation (RMB + LMB on Periscope / Loader / EVA Turret)
            if (ShieldDefinitions.IsTurretShieldModuleIdentifier(item.Prefab?.Identifier.Value, out _))
            {
                if (character == null || character.Removed || character.IsDead || character.IsBot || !character.IsKeyDown(InputType.Aim))
                {
                    __result = false;
                    return false;
                }

                if (TryHandleModuleUseAttempt(item, character))
                {
                    __result = true;
                }
                else
                {
                    __result = false;
                }
                return false;
            }

            // 2. Wrench continuous hold (1.5 s RMB + LMB) to detach an installed Bastion Turret Shield Add-on
            if (IsValidTurretDetachWrench(item) &&
                character != null && !character.Removed && !character.IsDead && !character.IsBot &&
                character.IsKeyDown(InputType.Aim))
            {
                if (TryStepWrenchDetachHold(item, character, deltaTime, out bool completed))
                {
                    __result = completed;
                    return false;
                }
            }

            if (ShouldTrackAttachContext(item) && character != null && !character.Removed)
            {
                PushFreshAttachContext(item, character.TeamID, character.WorldPosition, isNetworkSync: false, out __state);
                return true;
            }
            return true;
        }

        private static bool MeleeWeaponUsePrefix(MeleeWeapon __instance, Character character, ref bool __result)
        {
            try
            {
                if (__instance?.Item == null || character == null || character.Removed || character.IsBot)
                {
                    return true;
                }
                if (!character.IsKeyDown(InputType.Aim) || !IsValidTurretDetachWrench(__instance.Item))
                {
                    return true;
                }

                // Suppress wrench melee swing only when actively holding to detach an equipped turret shield
                if (GetWrenchDetachProgress(character) > 0.001f)
                {
                    __result = false;
                    return false;
                }

                var cand = EvaluateTurretAddonDetach(__instance.Item, character, character.CursorWorldPosition);
                if (cand.IsReady && IsCursorTightlyOverAnchor(cand.InteractAnchor, character.CursorWorldPosition))
                {
                    __result = false;
                    return false;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ExteriorMountPatches.MeleeWeaponUsePrefix error: {ex.Message}");
            }
            return true;
        }

        // ---- Turret-Mounted Bastion Shield Add-on Installation & Wrench Detachment ----

        /// <summary>Returns <c>true</c> if <paramref name="toolItem"/> is a valid wrench/deattachtool (excluding multitool).</summary>
        public static bool IsValidTurretDetachWrench(Item? toolItem)
        {
            if (toolItem == null || toolItem.Removed || toolItem.Prefab == null) { return false; }
            string id = toolItem.Prefab.Identifier.Value ?? string.Empty;
            if (id.Equals("multitool", StringComparison.OrdinalIgnoreCase) || toolItem.HasTag(TagMultitool))
            {
                return false;
            }
            return id.Equals("wrench", StringComparison.OrdinalIgnoreCase) ||
                   toolItem.HasTag(TagWrench) ||
                   toolItem.HasTag(TagWrenchItem) ||
                   toolItem.HasTag(TagDeattachTool);
        }

        internal static Item? FindHeldTurretDetachWrench(Character? character)
        {
            if (character == null || character.Removed) { return null; }
            foreach (var held in character.HeldItems)
            {
                if (IsValidTurretDetachWrench(held))
                {
                    return held;
                }
            }
            return null;
        }

        /// <summary>
        /// Side-effect-free Periscope -&gt; Turret resolver. Never calls <see cref="Controller.GetFocusTarget"/>
        /// (which emits a live <c>position_out</c> signal and would rotate idle turrets when hovering nearby!).
        /// Inspects <c>Controller.focusTarget</c>, direct <c>linkedTo</c>, direct <c>position_out</c> recipients,
        /// and recursive <see cref="ConnectionPanel"/> wiring (supporting Periscope -&gt; Relay -&gt; Turret setups
        /// as well as broken turrets).
        /// </summary>
        public static Item? ResolvePeriscopeTargetTurretSideEffectFree(Item? periscopeItem)
        {
            if (periscopeItem == null || periscopeItem.Removed) { return null; }
            var ctrl = periscopeItem.GetComponent<Controller>();
            if (ctrl == null) { return null; }

            if (ctrl.focusTarget != null && !ctrl.focusTarget.Removed && ctrl.focusTarget.GetComponent<Turret>() != null)
            {
                return ctrl.focusTarget;
            }

            if (periscopeItem.linkedTo != null)
            {
                for (int i = 0; i < periscopeItem.linkedTo.Count; i++)
                {
                    if (periscopeItem.linkedTo[i] is Item linked && !linked.Removed && linked.GetComponent<Turret>() != null)
                    {
                        return linked;
                    }
                }
            }

            var connections = periscopeItem.Connections;
            if (connections != null)
            {
                Connection? posOut = null;
                for (int i = 0; i < connections.Count; i++)
                {
                    var c = connections[i];
                    if (c != null && string.Equals(c.Name, "position_out", StringComparison.OrdinalIgnoreCase))
                    {
                        posOut = c;
                        break;
                    }
                }

                if (posOut != null)
                {
                    var recipients = posOut.Recipients;
                    if (recipients != null)
                    {
                        for (int i = 0; i < recipients.Count; i++)
                        {
                            Item? rItem = recipients[i]?.Item;
                            if (rItem != null && !rItem.Removed && rItem.GetComponent<Turret>() != null)
                            {
                                return rItem;
                            }
                        }
                    }

                    try
                    {
                        foreach (var panel in periscopeItem.GetConnectedComponentsRecursive<ConnectionPanel>(posOut, ignoreInactiveRelays: false, allowTraversingBackwards: false))
                        {
                            if (panel?.Item != null && !panel.Item.Removed && panel.Item.GetComponent<Turret>() != null)
                            {
                                return panel.Item;
                            }
                        }
                    }
                    catch { }
                }
            }

            return null;
        }

        /// <summary>
        /// Resolves the submarine weapon turret associated with an interactable anchor:
        /// returns the turret directly (EVA), the focus/wired/linked turret of a Periscope (<see cref="Controller"/>),
        /// or the linked turret of a weapon Ammo Loader (<c>turretammosource</c>).
        /// </summary>
        public static bool TryResolveTurretFromInteractable(Item? anchor, out Item? turret)
        {
            turret = null;
            if (anchor == null || anchor.Removed || anchor.ParentInventory != null) { return false; }

            if (anchor.GetComponent<Turret>() != null)
            {
                turret = anchor;
                return true;
            }

            if (anchor.GetComponent<Controller>() != null)
            {
                turret = ResolvePeriscopeTargetTurretSideEffectFree(anchor);
                return turret != null;
            }

            if (anchor.linkedTo != null && (anchor.HasTag(TagTurretAmmoSource) || anchor.GetComponent<ItemContainer>() != null))
            {
                for (int i = 0; i < anchor.linkedTo.Count; i++)
                {
                    if (anchor.linkedTo[i] is Item linked && !linked.Removed && linked.GetComponent<Turret>() != null)
                    {
                        turret = linked;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Pure testable decision resolver for Bastion Turret Shield Module installation eligibility.</summary>
        public static TurretAddonInstallReason ResolveTurretAddonInstallReason(
            TurretAddonTier moduleTier,
            bool hasTargetTurret,
            bool isEmptyHardpoint,
            bool isCompatibleTeam,
            bool isBroken,
            TurretAddonTier targetTurretTier,
            TurretAddonTier existingInstalledTier)
        {
            if (moduleTier == TurretAddonTier.None)
            {
                return TurretAddonInstallReason.InvalidModule;
            }
            if (!hasTargetTurret)
            {
                return TurretAddonInstallReason.NoTurretTargetInRange;
            }
            if (!isCompatibleTeam)
            {
                return TurretAddonInstallReason.HostileTeam;
            }
            if (isEmptyHardpoint)
            {
                return TurretAddonInstallReason.EmptyHardpoint;
            }
            if (targetTurretTier == TurretAddonTier.None)
            {
                return TurretAddonInstallReason.NoTurretTargetInRange;
            }
            if (existingInstalledTier != TurretAddonTier.None)
            {
                return TurretAddonInstallReason.AlreadyInstalled;
            }
            if (isBroken)
            {
                return TurretAddonInstallReason.BrokenTarget;
            }
            if (targetTurretTier != moduleTier)
            {
                return TurretAddonInstallReason.WrongTurretSize;
            }
            return TurretAddonInstallReason.Ready;
        }

        private static bool IsAnchorWithinCharacterReach(Item anchor, Character user, bool isDirectTurret)
        {
            if (anchor == null || anchor.Removed || user == null || user.Removed) { return false; }

            if (!isDirectTurret)
            {
                if (user.CanInteractWith(anchor)) { return true; }
                // Fallback proximity check for headless tests or periscopes/loaders in the same hull
                if (ReferenceEquals(user.Submarine, anchor.Submarine) &&
                    Vector2.DistanceSquared(user.WorldPosition, anchor.WorldPosition) <= 135f * 135f)
                {
                    return true;
                }
                return false;
            }

            // Direct exterior EVA turret reach: user must be outside hull (or within direct hull reach in tests)
            float maxDist = MaxTurretAddonEvaReachPx + Math.Max(anchor.Rect.Width, anchor.Rect.Height) * 0.5f;
            if (Vector2.DistanceSquared(user.WorldPosition, anchor.WorldPosition) > maxDist * maxDist)
            {
                return false;
            }
            if (user.CurrentHull != null && anchor.CurrentHull == null)
            {
                // Inside sub: require interacting through Periscope or Ammo Loader rather than clipping through hull walls
                return false;
            }
            return true;
        }

        private static bool IsCursorTightlyOverAnchor(Item? anchor, Vector2 cursorWorldPos)
        {
            if (anchor == null || anchor.Removed) { return false; }
            Rectangle wr = anchor.WorldRect;
            float pad = MaxTurretAddonInteriorCursorPadPx;
            float minX = wr.X - pad;
            float maxX = wr.X + wr.Width + pad;
            float maxY = wr.Y + pad;
            float minY = wr.Y - wr.Height - pad;
            if (cursorWorldPos.X >= minX && cursorWorldPos.X <= maxX &&
                cursorWorldPos.Y >= minY && cursorWorldPos.Y <= maxY)
            {
                return true;
            }
            return Vector2.DistanceSquared(anchor.WorldPosition, cursorWorldPos) <= pad * pad;
        }

        /// <summary>
        /// Evaluates whether <paramref name="user"/> holding <paramref name="moduleItem"/>
        /// (<c>bastion_turret_module_small</c> or <c>bastion_turret_module_large</c>) can install it onto a
        /// reachable weapon turret (via its interior Periscope/Ammo Loader or directly in EVA).
        /// Shared by authoritative install hooks, client HUD prompts, and tests.
        /// </summary>
        public static TurretAddonInstallCandidate EvaluateTurretAddonInstall(
            Item? moduleItem,
            Character? user,
            Vector2 cursorWorldPos)
        {
            if (moduleItem == null || moduleItem.Removed || user == null || user.Removed ||
                !ShieldDefinitions.IsTurretShieldModuleIdentifier(moduleItem.Prefab?.Identifier.Value, out TurretAddonTier moduleTier))
            {
                return new TurretAddonInstallCandidate
                {
                    Reason = TurretAddonInstallReason.InvalidModule,
                    ModuleTier = TurretAddonTier.None
                };
            }

            Vector2 probePos = (cursorWorldPos == Vector2.Zero || !float.IsFinite(cursorWorldPos.X) || !float.IsFinite(cursorWorldPos.Y))
                ? user.WorldPosition
                : cursorWorldPos;

            var items = Item.ItemList;
            if (items == null || items.Count == 0)
            {
                return new TurretAddonInstallCandidate
                {
                    Reason = TurretAddonInstallReason.NoTurretTargetInRange,
                    ModuleTier = moduleTier
                };
            }

            TurretAddonInstallCandidate best = new TurretAddonInstallCandidate
            {
                Reason = TurretAddonInstallReason.NoTurretTargetInRange,
                ModuleTier = moduleTier
            };
            float bestScore = float.MaxValue;

            for (int i = 0; i < items.Count; i++)
            {
                Item anchor = items[i];
                if (anchor == null || anchor.Removed || anchor.ParentInventory != null) { continue; }
                if (!TryResolveTurretFromInteractable(anchor, out Item? turret) || turret == null) { continue; }

                bool isDirectTurret = ReferenceEquals(anchor, turret);
                if (!IsAnchorWithinCharacterReach(anchor, user, isDirectTurret)) { continue; }

                bool isEmptyHardpoint = ShieldDefinitions.IsEmptyTurretHardpoint(turret);
                bool classified = ShieldDefinitions.TryClassifyWeaponTurret(turret, out TurretAddonTier targetTier);
                if (!classified && !isEmptyHardpoint) { continue; }

                CharacterTeamType subTeam = turret.Submarine != null ? turret.Submarine.TeamID : CharacterTeamType.None;
                bool compatibleTeam = turret.Submarine == null || IsCompatibleMountTeam(subTeam, user.TeamID);
                bool isBroken = turret.Condition <= 0.1f;
                TurretAddonTier installedTier = ShieldStateStore.GetTurretAddonTier(turret);

                TurretAddonInstallReason reason = ResolveTurretAddonInstallReason(
                    moduleTier,
                    hasTargetTurret: true,
                    isEmptyHardpoint: isEmptyHardpoint,
                    isCompatibleTeam: compatibleTeam,
                    isBroken: isBroken,
                    targetTurretTier: targetTier,
                    existingInstalledTier: installedTier);

                float distSq = Vector2.DistanceSquared(anchor.WorldPosition, probePos);
                // Prefer Ready candidates over blocked ones, and closer anchors to the player's cursor
                float priorityBias = reason == TurretAddonInstallReason.Ready ? 0f : 1_000_000f;
                float score = priorityBias + distSq;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = new TurretAddonInstallCandidate
                    {
                        Reason = reason,
                        ModuleTier = moduleTier,
                        TargetTurretTier = targetTier,
                        InteractAnchor = anchor,
                        TargetTurret = turret
                    };
                }
            }

            return best;
        }

        /// <summary>
        /// Evaluates whether <paramref name="user"/> holding a valid wrench can detach an installed
        /// Bastion Turret Shield Add-on from a reachable turret (directly in EVA or via its Periscope/Loader).
        /// </summary>
        public static TurretAddonDetachCandidate EvaluateTurretAddonDetach(
            Item? toolItem,
            Character? user,
            Vector2 cursorWorldPos)
        {
            if (toolItem == null || toolItem.Removed || user == null || user.Removed || !IsValidTurretDetachWrench(toolItem))
            {
                return new TurretAddonDetachCandidate { Reason = TurretAddonDetachReason.InvalidTool };
            }

            Vector2 probePos = (cursorWorldPos == Vector2.Zero || !float.IsFinite(cursorWorldPos.X) || !float.IsFinite(cursorWorldPos.Y))
                ? user.WorldPosition
                : cursorWorldPos;

            var items = Item.ItemList;
            if (items == null || items.Count == 0)
            {
                return new TurretAddonDetachCandidate { Reason = TurretAddonDetachReason.NoEquippedTurretInRange };
            }

            bool rewiringBlockedByServer = false;
            if (AegisShieldsMod.Instance != null)
            {
                rewiringBlockedByServer = IsServerRewiringDisabled();
            }

            TurretAddonDetachCandidate best = new TurretAddonDetachCandidate
            {
                Reason = TurretAddonDetachReason.NoEquippedTurretInRange
            };
            float bestScore = float.MaxValue;

            for (int i = 0; i < items.Count; i++)
            {
                Item anchor = items[i];
                if (anchor == null || anchor.Removed || anchor.ParentInventory != null) { continue; }
                if (!TryResolveTurretFromInteractable(anchor, out Item? turret) || turret == null) { continue; }

                TurretAddonTier installed = ShieldStateStore.GetTurretAddonTier(turret);
                if (installed == TurretAddonTier.None) { continue; }

                bool isDirectTurret = ReferenceEquals(anchor, turret);
                if (!IsAnchorWithinCharacterReach(anchor, user, isDirectTurret)) { continue; }

                CharacterTeamType subTeam = turret.Submarine != null ? turret.Submarine.TeamID : CharacterTeamType.None;
                bool compatibleTeam = turret.Submarine == null || IsCompatibleMountTeam(subTeam, user.TeamID);

                bool panelLocked = rewiringBlockedByServer;
                if (!panelLocked)
                {
                    var panel = turret.GetComponent<ConnectionPanel>() ?? anchor.GetComponent<ConnectionPanel>();
                    if (panel != null && !panel.AlwaysAllowRewiring && (panel.Locked || panel.TemporarilyLocked))
                    {
                        panelLocked = true;
                    }
                }

                TurretAddonDetachReason reason = !compatibleTeam
                    ? TurretAddonDetachReason.HostileTeam
                    : (panelLocked ? TurretAddonDetachReason.RewiringLocked : TurretAddonDetachReason.Ready);

                float distSq = Vector2.DistanceSquared(anchor.WorldPosition, probePos);
                float priorityBias = reason == TurretAddonDetachReason.Ready ? 0f : 1_000_000f;
                float score = priorityBias + distSq;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = new TurretAddonDetachCandidate
                    {
                        Reason = reason,
                        InstalledTier = installed,
                        InteractAnchor = anchor,
                        TargetTurret = turret
                    };
                }
            }

            return best;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsServerRewiringDisabled()
        {
            try
            {
                var settings = GameMain.NetworkMember?.ServerSettings;
                return settings != null && !settings.AllowRewiring;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Returns normalized wrench-detachment hold progress (<c>0..1</c>) for <paramref name="user"/>
        /// so client HUD overlays can display a live Barotrauma progress bar while unbolting a turret shield.
        /// </summary>
        public static float GetWrenchDetachProgress(Character? user)
        {
            if (user == null || user.Removed) { return 0f; }
            if (!_wrenchDetachHoldByChar.TryGetValue(user.ID, out var hold)) { return 0f; }
            double now = Timing.TotalTime;
            if (now > 0.0 && (now < hold.LastTickTime || (now - hold.LastTickTime) > 0.25))
            {
                _wrenchDetachHoldByChar.Remove(user.ID);
                return 0f;
            }
            return Math.Clamp(hold.HeldSec / WrenchDetachHoldDurationSec, 0f, 1f);
        }

        /// <summary>
        /// Authoritatively installs a held Bastion Turret Shield Module onto the evaluated compatible turret,
        /// consuming the physical module item and registering the turret's runtime shield (OFF by default).
        /// </summary>
        public static bool TryInstallTurretAddonFromModule(
            Item? moduleItem,
            Character? user,
            Vector2 cursorWorldPos,
            out TurretAddonInstallCandidate result)
        {
            result = EvaluateTurretAddonInstall(moduleItem, user, cursorWorldPos);
            if (!AegisShieldsMod.IsAuthoritative || !result.IsReady ||
                moduleItem == null || moduleItem.Removed ||
                result.TargetTurret == null || result.TargetTurret.Removed)
            {
                return false;
            }

            int moduleQuality = Math.Clamp(moduleItem.Quality, 0, 3);
            var state = ShieldStateStore.SetTurretAddonTier(
                result.TargetTurret,
                result.ModuleTier,
                resetHpToFull: true,
                quality: moduleQuality);
            if (state == null)
            {
                return false;
            }
            state.IsEnabled = false;
            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);

            SubmarineShieldManager.Instance?.NotifyTurretAddonChanged(result.TargetTurret);

            ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(
                result.TargetTurret.ID,
                "BreachSealClamp",
                result.InteractAnchor?.WorldPosition ?? result.TargetTurret.WorldPosition,
                volumeScale: 0.85f,
                isSubmarine: true));

            RemoveConsumedModuleItem(moduleItem);
            return true;
        }

        /// <summary>
        /// Authoritatively detaches an installed Bastion Turret Shield Add-on from the evaluated turret using a wrench,
        /// turning the shield OFF first, clearing its addon tier (syncing detach to MP clients), and returning the
        /// corresponding physical module item to <paramref name="user"/>'s inventory or world position.
        /// </summary>
        public static bool TryDetachTurretAddonWithWrench(
            Item? toolItem,
            Character? user,
            Vector2 cursorWorldPos,
            out TurretAddonDetachCandidate result)
        {
            result = EvaluateTurretAddonDetach(toolItem, user, cursorWorldPos);
            if (!AegisShieldsMod.IsAuthoritative || !result.IsReady ||
                result.TargetTurret == null || result.TargetTurret.Removed)
            {
                return false;
            }

            TurretAddonTier detachedTier = result.InstalledTier;
            Item targetTurret = result.TargetTurret;
            int detachedQuality = ShieldStateStore.GetTurretAddonQuality(targetTurret);
            Vector2 cuePos = result.InteractAnchor?.WorldPosition ?? targetTurret.WorldPosition;

            if (ShieldStateStore.TryGet(targetTurret, out var prevState) && prevState != null)
            {
                if (detachedQuality <= 0 && prevState.TurretAddonQuality > 0)
                {
                    detachedQuality = Math.Clamp(prevState.TurretAddonQuality, 0, 3);
                }
                prevState.IsEnabled = false;
                prevState.LivePowerDemandKw = 0f;
            }

            ShieldStateStore.SetTurretAddonTier(targetTurret, TurretAddonTier.None);
            SubmarineShieldManager.Instance?.NotifyTurretAddonChanged(targetTurret);

            ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(
                targetTurret.ID,
                "BucklerRetract",
                cuePos,
                volumeScale: 0.85f,
                isSubmarine: true));

            SpawnDetachedTurretModuleForCharacter(detachedTier, user, cuePos, detachedQuality);
            return true;
        }

        private static bool TryHandleModuleUseAttempt(Item moduleItem, Character character)
        {
            double now = Timing.TotalTime;
            if (_lastTurretAddonActionByChar.TryGetValue(character.ID, out double lastTime) &&
                now >= lastTime && (now - lastTime) < TurretAddonActionDebounceSec)
            {
                return false;
            }

            if (AegisShieldsMod.IsAuthoritative)
            {
                bool installed = TryInstallTurretAddonFromModule(moduleItem, character, character.CursorWorldPosition, out var cand);
                if (installed)
                {
                    _lastTurretAddonActionByChar[character.ID] = now;
                    EmitClientLocalFeedback(
                        character,
                        "shield.turretaddon.installed",
                        "Bastion turret shield installed.",
                        Color.LightGreen,
                        turretName: cand.TargetTurret?.Name);
                    return true;
                }

                EmitInstallFailureFeedback(character, cand.Reason, cand.ModuleTier);
                return false;
            }

            // Multiplayer client: show local feedback if invalid (server executes Holdable.Use authoritatively via synced Aim+Use)
            var preview = EvaluateTurretAddonInstall(moduleItem, character, character.CursorWorldPosition);
            if (!preview.IsReady)
            {
                EmitInstallFailureFeedback(character, preview.Reason, preview.ModuleTier);
            }
            return false;
        }

        private static bool TryStepWrenchDetachHold(Item wrenchItem, Character character, float deltaTime, out bool completed)
        {
            completed = false;
            var cand = EvaluateTurretAddonDetach(wrenchItem, character, character.CursorWorldPosition);
            if (!cand.IsReady || cand.TargetTurret == null || !IsCursorTightlyOverAnchor(cand.InteractAnchor, character.CursorWorldPosition))
            {
                _wrenchDetachHoldByChar.Remove(character.ID);
                return false;
            }

            double now = Timing.TotalTime;
            _wrenchDetachHoldByChar.TryGetValue(character.ID, out var hold);
            bool continuous = hold.TargetTurretId == cand.TargetTurret.ID &&
                              (now <= 0.0 || (now >= hold.LastTickTime && (now - hold.LastTickTime) <= 0.25));
            float stepDt = float.IsFinite(deltaTime) && deltaTime > 0f ? Math.Min(deltaTime, 0.1f) : (1f / 60f);
            hold.TargetTurretId = cand.TargetTurret.ID;
            hold.HeldSec = continuous ? hold.HeldSec + stepDt : stepDt;
            hold.LastTickTime = now;

            if (hold.HeldSec >= WrenchDetachHoldDurationSec)
            {
                _wrenchDetachHoldByChar.Remove(character.ID);
                if (AegisShieldsMod.IsAuthoritative)
                {
                    completed = TryDetachTurretAddonWithWrench(wrenchItem, character, character.CursorWorldPosition, out var detached);
                    if (completed)
                    {
                        _lastTurretAddonActionByChar[character.ID] = now;
                        EmitClientLocalFeedback(
                            character,
                            "shield.turretaddon.detached",
                            "Bastion turret shield detached.",
                            Color.Cyan,
                            turretName: detached.TargetTurret?.Name);
                    }
                }
                return true;
            }

            _wrenchDetachHoldByChar[character.ID] = hold;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RemoveConsumedModuleItem(Item moduleItem)
        {
            if (moduleItem == null || moduleItem.Removed) { return; }
            try
            {
                if (AegisShieldsMod.Instance != null && Entity.Spawner != null)
                {
                    Entity.Spawner.AddItemToRemoveQueue(moduleItem);
                    return;
                }
            }
            catch { }

            try
            {
                moduleItem.Remove();
            }
            catch { }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void SpawnDetachedTurretModuleForCharacter(
            TurretAddonTier tier,
            Character? user,
            Vector2 fallbackWorldPos,
            int quality = 0)
        {
            string moduleId = ShieldDefinitions.GetTurretModuleItemId(tier);
            if (string.IsNullOrEmpty(moduleId)) { return; }
            if (AegisShieldsMod.Instance == null) { return; }

            int clampedQuality = Math.Clamp(quality, 0, 3);
            try
            {
                if (!ItemPrefab.Prefabs.TryGet(new Identifier(moduleId), out ItemPrefab? prefab) || prefab == null)
                {
                    return;
                }
                if (Entity.Spawner == null) { return; }

                if (user != null && !user.Removed && user.Inventory != null)
                {
                    Entity.Spawner.AddItemToSpawnQueue(prefab, user.Inventory, quality: clampedQuality, spawnIfInventoryFull: true);
                }
                else
                {
                    Entity.Spawner.AddItemToSpawnQueue(prefab, fallbackWorldPos, quality: clampedQuality);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"SpawnDetachedTurretModuleForCharacter failed: {ex.Message}");
            }
        }

        private static void EmitInstallFailureFeedback(Character character, TurretAddonInstallReason reason, TurretAddonTier moduleTier)
        {
            switch (reason)
            {
                case TurretAddonInstallReason.WrongTurretSize:
                    EmitClientLocalFeedback(
                        character,
                        "shield.turretaddon.install.wrongsize",
                        "Wrong turret size — requires a [size] weapon turret.",
                        Color.Orange,
                        moduleTier: moduleTier);
                    break;
                case TurretAddonInstallReason.AlreadyInstalled:
                    EmitClientLocalFeedback(character, "shield.turretaddon.install.alreadyinstalled", "Turret already has a Bastion shield emitter installed.", Color.Orange);
                    break;
                case TurretAddonInstallReason.EmptyHardpoint:
                    EmitClientLocalFeedback(character, "shield.turretaddon.install.emptyhardpoint", "Install a weapon on this hardpoint first.", Color.Orange);
                    break;
                case TurretAddonInstallReason.HostileTeam:
                    EmitClientLocalFeedback(character, "shield.turretaddon.install.hostile", "Cannot install shield module on a hostile submarine.", Color.Red);
                    break;
                case TurretAddonInstallReason.BrokenTarget:
                    EmitClientLocalFeedback(character, "shield.turretaddon.install.broken", "Repair the turret before installing a Bastion shield module.", Color.Orange);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EmitClientLocalFeedback(
            Character character,
            string textTag,
            string fallback,
            Color color,
            TurretAddonTier moduleTier = TurretAddonTier.None,
            string? turretName = null)
        {
#if CLIENT
            if (AegisShieldsMod.Instance == null) { return; }
            try
            {
                if (Character.Controlled == null || !ReferenceEquals(Character.Controlled, character)) { return; }
                double now = Timing.TotalTime;
                if (now >= _lastFeedbackMsgTime && (now - _lastFeedbackMsgTime) < FeedbackMessageCooldownSec)
                {
                    return;
                }
                _lastFeedbackMsgTime = now;
                string text = TextManager.Get(textTag).Fallback(fallback).Value;
                if (moduleTier != TurretAddonTier.None && text.IndexOf("[size]", StringComparison.Ordinal) >= 0)
                {
                    string sizeText = moduleTier == TurretAddonTier.Large
                        ? TextManager.Get("shield.turretaddon.tier.large").Fallback("Heavy").Value
                        : TextManager.Get("shield.turretaddon.tier.small").Fallback("Small").Value;
                    text = text.Replace("[size]", sizeText, StringComparison.Ordinal);
                }
                if (text.IndexOf("[turret]", StringComparison.Ordinal) >= 0)
                {
                    string safeTurret = !string.IsNullOrWhiteSpace(turretName)
                        ? turretName
                        : TextManager.Get("shield.turretaddon.turretfallback").Fallback("turret").Value;
                    text = text.Replace("[turret]", safeTurret, StringComparison.Ordinal);
                }
                GUI.AddMessage(text, color);
            }
            catch { }
#else
            _ = character;
            _ = textTag;
            _ = fallback;
            _ = color;
            _ = moduleTier;
            _ = turretName;
#endif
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

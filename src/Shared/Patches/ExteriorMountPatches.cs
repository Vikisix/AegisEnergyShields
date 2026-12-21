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

        public enum ExteriorMountBlockReason
        {
            Ready = 0,
            InsideSubmarine = 1,
            NoOuterHullInRange = 2,
            HostileTeam = 3,
            InvalidTarget = 4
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
        }

        [ThreadStatic]
        private static FreshAttachContext _freshAttachContext;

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
            // 1a. Holdable.CanBeAttached(Character, bool, ...)
            var canAttach1 = FindCanBeAttachedDirectMethod();
            if (canAttach1 != null)
            {
                harmony.Patch(
                    canAttach1,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(CanBeAttachedPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.CanBeAttached(Character, bool, ...).");
            }

            // 1b. Holdable.CanBeAttached(Character, ref IEnumerable<Item>, ...)
            var canAttach2 = FindCanBeAttachedOverlapMethod();
            if (canAttach2 != null)
            {
                harmony.Patch(
                    canAttach2,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(CanBeAttachedPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.CanBeAttached(Character, ref IEnumerable<Item>, ...).");
            }

            // 2. Holdable.CanBeDeattached() Postfix — allows wrenching bolted exterior retrofit kits off solid outer hulls
            var canDetach = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.CanBeDeattached),
                Type.EmptyTypes);
            if (canDetach != null)
            {
                harmony.Patch(
                    canDetach,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(CanBeDeattachedPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.CanBeDeattached().");
            }

            // 3. Holdable.AttachToWall() Prefix + Postfix — uses fresh-attach thread context (captured before callers run Drop()),
            //    skips clobbering saved aim/mode on OnMapLoaded/re-attach, snaps flush onto outer hull & updates originalBody/lights,
            //    and assigns Item.Rotation so wall alignment renders accurately in SP & MP.
            var attachToWall = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.AttachToWall),
                Type.EmptyTypes);
            if (attachToWall != null)
            {
                harmony.Patch(
                    attachToWall,
                    prefix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(AttachToWallPrefix)),
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(AttachToWallPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.AttachToWall().");
            }

            // 4. Holdable.Use(float, Character) Prefix + Finalizer — captures live attacher team & physical EVA position
            //    BEFORE Holdable.Use calls item.Drop(character) (which clears Picker prior to AttachToWall()).
            var holdableUse = FindHoldableUseMethod();
            if (holdableUse != null)
            {
                harmony.Patch(
                    holdableUse,
                    prefix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(HoldableUsePrefix)),
                    finalizer: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(HoldableUseFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.Use(float, Character).");
            }

            // 5. Network sync attach hooks — prevent false isReload=true when Drop() clears Picker and forceSubmarine sets Item.Submarine
#if CLIENT
            var clientEventRead = FindClientEventReadMethod();
            if (clientEventRead != null)
            {
                harmony.Patch(
                    clientEventRead,
                    prefix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(ClientEventReadPrefix)),
                    finalizer: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(ClientEventReadFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.ClientEventRead(IReadMessage, float).");
            }
#elif SERVER
            var serverEventRead = FindServerEventReadMethod();
            if (serverEventRead != null)
            {
                harmony.Patch(
                    serverEventRead,
                    prefix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(ServerEventReadPrefix)),
                    finalizer: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(ServerEventReadFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ExteriorMountPatches: failed to locate Holdable.ServerEventRead(IReadMessage, Client).");
            }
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
            if (isPhysicallyInsideHull)
            {
                return ExteriorMountBlockReason.InsideSubmarine;
            }
            if (hasCompatibleWallInRange)
            {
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

            var holdable = item.GetComponent<Holdable>();
            if (holdable == null || !holdable.Attachable || !holdable.Reattachable)
            {
                return new ExteriorMountPlacement { Reason = ExteriorMountBlockReason.InvalidTarget };
            }

            bool isPhysicallyInside = IsPhysicallyInsideAnyHull(user.WorldPosition);
            if (isPhysicallyInside)
            {
                return new ExteriorMountPlacement { Reason = ExteriorMountBlockReason.InsideSubmarine };
            }

            Vector2 probePos = attachWorldPos == Vector2.Zero ? user.WorldPosition : attachWorldPos;
            float podHalfH = GetPodHalfHeightPx(item);
            if (TryFindNearestOuterHullStructure(
                probePos,
                user.TeamID,
                MaxExteriorAttachDistancePx,
                podHalfH,
                out Structure? targetWall,
                out Vector2 hullFaceWorldPos,
                out Vector2 snapWorldPos,
                out Vector2 outwardNormal) &&
                targetWall != null)
            {
                float facingDeg = ShieldMath.VectorToAngleDeg(outwardNormal);
                float wallRotDeg = ShieldMath.DeltaAngleDeg(90f, facingDeg);
                return new ExteriorMountPlacement
                {
                    Reason = ExteriorMountBlockReason.Ready,
                    Wall = targetWall,
                    HullFaceWorldPos = hullFaceWorldPos,
                    SnapWorldPos = snapWorldPos,
                    OutwardNormal = outwardNormal,
                    FacingDeg = facingDeg,
                    WallRotDeg = wallRotDeg
                };
            }

            // Probe without team filter to distinguish HostileTeam vs NoOuterHullInRange
            bool hasAnyOuterWall = TryFindNearestOuterHullStructure(
                probePos,
                requiredTeam: null,
                MaxExteriorAttachDistancePx,
                podHalfH,
                out _,
                out _,
                out _,
                out _);

            return new ExteriorMountPlacement
            {
                Reason = ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false,
                    hasCompatibleWallInRange: false,
                    hasHostileWallOnly: hasAnyOuterWall)
            };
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

        private static void HoldableUsePrefix(Holdable __instance, Character character, out FreshAttachContext __state)
        {
            var item = __instance?.Item;
            if (__instance != null && item != null && item.HasTag(ExteriorMountableTag) && character != null && !character.Removed)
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
            if (__instance != null && item != null && item.HasTag(ExteriorMountableTag))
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
            if (__instance != null && item != null && item.HasTag(ExteriorMountableTag))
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
            if (__instance?.Item == null || !__instance.Attachable || !__instance.Reattachable || user == null) { return; }
            if (!__instance.Item.HasTag(ExteriorMountableTag)) { return; }

#if CLIENT
            // Keep Submarine Editor free placement completely untouched
            if (Screen.Selected == GameMain.SubEditorScreen) { return; }
#endif

            Vector2 attachPos = __instance.GetAttachPosition(user, useWorldCoordinates: true);
            if (attachPos == Vector2.Zero)
            {
                attachPos = user.WorldPosition;
            }

            ExteriorMountPlacement placement = EvaluateExteriorMountPlacement(__instance.Item, user, attachPos);
            __result = placement.IsReady;
        }

        private static void CanBeDeattachedPostfix(Holdable __instance, ref bool __result)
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

        private static void AttachToWallPrefix(Holdable __instance, out AttachPreState __state)
        {
            __state = default;
            var item = __instance?.Item;
            if (__instance == null || item == null || !item.HasTag(ExteriorMountableTag)) { return; }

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
        }

        private static void AttachToWallPostfix(Holdable __instance, Item __result, AttachPreState __state)
        {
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
                if (IsPhysicallyInsideAnyHull(__state.AttacherWorldPos.Value)) { return; }
            }
            else if (!__state.IsNetworkSync && targetItem.CurrentHull != null)
            {
                return;
            }

            TrySnapAndBindExteriorMount(__instance, targetItem, __state.AttacherTeam, isReload);
        }

        private static void TrySnapAndBindExteriorMount(Holdable holdable, Item item, CharacterTeamType? attacherTeam, bool isReload)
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
                return;
            }

            if (targetStructure?.Submarine == null) { return; }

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
                return;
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
                state.FacingAngleDeg = outwardAngleDeg;
                state.FixedMode = state.ShieldDef.SupportsFixedMode;
                if (state.ShieldDef.DefaultEnabled)
                {
                    state.IsEnabled = true;
                }
                if (AegisShieldsMod.IsAuthoritative)
                {
                    state.MarkDirty();
                }
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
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
            return TryFindNearestOuterHullStructure(
                worldPos,
                requiredTeam,
                maxDistancePx,
                DefaultSmallPodHalfHeightPx,
                out bestStructure,
                out _,
                out bestSnapWorldPos,
                out bestOutwardNormal);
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
            bestStructure = null;
            bestHullFaceWorldPos = worldPos;
            bestSnapWorldPos = worldPos;
            bestOutwardNormal = Vector2.UnitY;

            var walls = Structure.WallList;
            if (walls == null || walls.Count == 0) { return false; }

            float bestDistSq = maxDistancePx * maxDistancePx;
            float coarseMaxDistSq = (maxDistancePx + 48f) * (maxDistancePx + 48f);

            for (int i = 0; i < walls.Count; i++)
            {
                var wall = walls[i];
                if (wall == null || wall.Removed || !wall.HasBody || wall.Submarine == null || wall.Submarine.Removed)
                {
                    continue;
                }

                if (!IsCompatibleMountTeam(wall.Submarine.TeamID, requiredTeam))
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

                Vector2 subCenter = wall.Submarine.WorldPosition;
                if (ShieldMath.TryGetSubmarineEnvelope(wall.Submarine, 0f, out Vector2 envCenter, out _, out _))
                {
                    subCenter = envCenter;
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

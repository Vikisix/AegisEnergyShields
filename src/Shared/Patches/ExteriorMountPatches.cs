using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma.Items.Components;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Harmony patches enabling EVA divers (<c>user.CurrentHull == null</c>) to bolt items tagged
    /// <c>aegis_exterior_mountable</c> (<c>subshield_retrofit_small</c>, <c>subshield_retrofit_large</c>)
    /// directly onto solid exterior submarine/outpost hulls (bypassing vanilla's <c>allowattachitems="false"</c>
    /// restriction on solid outer hull structures), snapping them flush to the hull edge, assigning
    /// <see cref="Item.Submarine"/> &amp; <see cref="Holdable.AttachTargetStructure"/>, and auto-aiming
    /// <see cref="ShieldRuntimeState.FacingAngleDeg"/> along the hull's outward normal.
    /// </summary>
    public static class ExteriorMountPatches
    {
        public static readonly Identifier ExteriorMountableTag = new Identifier("aegis_exterior_mountable");
        public const float MaxExteriorAttachDistancePx = 140f;

        private struct AttachPreState
        {
            public bool WasAlreadyAttached;
            public Submarine? PrevSubmarine;
            public CharacterTeamType? PickerTeam;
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

            // 3. Holdable.AttachToWall() Prefix + Postfix — captures Picker before Drop() clears it,
            //    skips clobbering saved aim/mode on OnMapLoaded/re-attach, snaps originalBody for MP sync,
            //    and assigns Item.Rotation so wall alignment renders accurately.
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
        }

        private static void CanBeAttachedPostfix(Holdable __instance, Character user, ref bool __result)
        {
            if (__result) { return; }
            if (__instance?.Item == null || !__instance.Attachable || user == null) { return; }
            if (!__instance.Item.HasTag(ExteriorMountableTag)) { return; }

            // Only override for EVA divers outside any submarine hull
            if (user.CurrentHull != null) { return; }

            Vector2 attachPos = __instance.GetAttachPosition(user, useWorldCoordinates: true);
            if (attachPos == Vector2.Zero)
            {
                attachPos = user.WorldPosition;
            }

            if (TryFindNearestOuterHullStructure(attachPos, user.TeamID, MaxExteriorAttachDistancePx, out _, out _, out _))
            {
                __result = true;
            }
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
            if (__instance.Picker != null && !__instance.Picker.Removed)
            {
                __state.PickerTeam = __instance.Picker.TeamID;
            }
        }

        private static void AttachToWallPostfix(Holdable __instance, Item __result, AttachPreState __state)
        {
            var targetItem = __result ?? __instance?.Item;
            if (__instance == null || targetItem == null || targetItem.Removed) { return; }
            if (!targetItem.HasTag(ExteriorMountableTag)) { return; }
            if (targetItem.CurrentHull != null) { return; }

            // On map load / submarine load (RefreshAttachedState -> AttachToWall), the kit is already positioned
            // on its submarine with saved Rotation and aegis_angle/aegis_fixed: bind AttachTargetStructure without
            // overwriting saved aim, mode, or position.
            bool isReload = __state.WasAlreadyAttached || (__state.PickerTeam == null && __state.PrevSubmarine != null);
            TrySnapAndBindExteriorMount(__instance, targetItem, __state.PickerTeam, isReload);
        }

        private static void TrySnapAndBindExteriorMount(Holdable holdable, Item item, CharacterTeamType? pickerTeam, bool isReload)
        {
            CharacterTeamType? requiredTeam = pickerTeam ?? item.Submarine?.TeamID;
            Vector2 probePos = item.WorldPosition;

            if (!TryFindNearestOuterHullStructure(
                probePos,
                requiredTeam,
                MaxExteriorAttachDistancePx,
                out Structure? targetStructure,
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
                holdable.originalBody?.SetTransformIgnoreContacts(existingLocalSim, item.RotationRad, setPrevTransform: true);
                return;
            }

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
                // Holdable.AttachToWall sets item.body = null before returning, so Item.SetTransform ignores rotation
                // and Holdable.ServerEventWrite sends originalBody.SimPosition! Update both explicitly.
                item.Rotation = mountRotationDeg;
                holdable.originalBody?.SetTransformIgnoreContacts(subLocalSimPos, mountRotationRad, setPrevTransform: true);
                if (item.body != null)
                {
                    item.body.LinearVelocity = Vector2.Zero;
                    item.body.AngularVelocity = 0f;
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
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
        }

        /// <summary>
        /// Scans <see cref="Structure.WallList"/> for the closest solid exterior hull structure belonging to
        /// <paramref name="requiredTeam"/> (when provided) within <paramref name="maxDistancePx"/>, computing
        /// both the flush outer-edge snap position and outward unit normal.
        /// </summary>
        public static bool TryFindNearestOuterHullStructure(
            Vector2 worldPos,
            CharacterTeamType? requiredTeam,
            float maxDistancePx,
            out Structure? bestStructure,
            out Vector2 bestSnapWorldPos,
            out Vector2 bestOutwardNormal)
        {
            bestStructure = null;
            bestSnapWorldPos = worldPos;
            bestOutwardNormal = Vector2.UnitY;

            var walls = Structure.WallList;
            if (walls == null || walls.Count == 0) { return false; }

            float bestDistSq = maxDistancePx * maxDistancePx;

            for (int i = 0; i < walls.Count; i++)
            {
                var wall = walls[i];
                if (wall == null || wall.Removed || !wall.HasBody || wall.Submarine == null || wall.Submarine.Removed)
                {
                    continue;
                }

                if (requiredTeam.HasValue && wall.Submarine.TeamID != requiredTeam.Value)
                {
                    continue;
                }

                Rectangle wr = wall.WorldRect;
                // In Barotrauma world coordinates (Y up), WorldRect has Left=X, Right=X+Width, Top=Y, Bottom=Y-Height
                float minX = wr.X;
                float maxX = wr.X + wr.Width;
                float maxY = wr.Y;
                float minY = wr.Y - wr.Height;

                // Quick AABB distance rejection before section-level inspection
                float clampedX = Math.Clamp(worldPos.X, minX, maxX);
                float clampedY = Math.Clamp(worldPos.Y, minY, maxY);
                float dx = worldPos.X - clampedX;
                float dy = worldPos.Y - clampedY;
                float distSq = dx * dx + dy * dy;
                if (distSq > bestDistSq) { continue; }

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

                // Compute wall tangent & perpendicular normal respecting BodyRotation / DirectionUnit on sloped walls
                Vector2 dir = wall.DirectionUnit;
                Vector2 normal = dir.LengthSquared() > 0.01f
                    ? new Vector2(-dir.Y, dir.X)
                    : (wall.IsHorizontal ? Vector2.UnitY : Vector2.UnitX);
                Vector2 sectionCenter = wall.SectionPosition(secIdx, world: true);
                float halfThick = (wall.IsHorizontal ? wr.Height : wr.Width) * 0.5f;

                float sign = Vector2.Dot(worldPos - sectionCenter, normal) >= 0f ? 1f : -1f;
                Vector2 outward = normal * sign;

                // Project onto the rotated wall centerline, then offset flush onto the outer face
                float along = Vector2.Dot(worldPos - sectionCenter, dir);
                float maxHalfLen = Math.Max(16f, (wall.IsHorizontal ? wr.Width : wr.Height) * 0.5f);
                Vector2 baseOnWall = sectionCenter + dir * Math.Clamp(along, -maxHalfLen, maxHalfLen);

                // Verify sign points outward into open water rather than into an interior hull
                Vector2 testOut = baseOnWall + outward * (halfThick + 24f);
                if (Hull.FindHull(testOut, null, useWorldCoordinates: true, inclusive: false) != null)
                {
                    outward = -outward;
                }

                Vector2 snapPt = baseOnWall + outward * (halfThick + 14f);

                // Fallback outward check using submarine center if probes were ambiguous
                if (Vector2.Dot(outward, snapPt - subCenter) < -0.5f &&
                    Hull.FindHull(snapPt + outward * 16f, null, useWorldCoordinates: true, inclusive: false) != null)
                {
                    outward = -outward;
                    snapPt = baseOnWall + outward * (halfThick + 14f);
                }

                bestDistSq = distSq;
                bestStructure = wall;
                bestSnapWorldPos = snapPt;
                bestOutwardNormal = outward;
            }

            return bestStructure != null;
        }
    }
}

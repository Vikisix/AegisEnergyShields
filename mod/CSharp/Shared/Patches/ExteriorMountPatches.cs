using System;
using System.Collections.Generic;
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

        public static void Register(Harmony harmony)
        {
            // 1a. Holdable.CanBeAttached(Character, bool)
            var canAttach1 = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.CanBeAttached),
                new[] { typeof(Character), typeof(bool) });
            if (canAttach1 != null)
            {
                harmony.Patch(
                    canAttach1,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(CanBeAttachedPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ExteriorMountPatches: failed to locate Holdable.CanBeAttached(Character, bool).");
            }

            // 1b. Holdable.CanBeAttached(Character, ref IEnumerable<Item>, bool)
            var canAttach2 = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.CanBeAttached),
                new[] { typeof(Character), typeof(IEnumerable<Item>).MakeByRefType(), typeof(bool) });
            if (canAttach2 != null)
            {
                harmony.Patch(
                    canAttach2,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(CanBeAttachedPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ExteriorMountPatches: failed to locate Holdable.CanBeAttached(Character, ref IEnumerable<Item>, bool).");
            }

            // 2. Holdable.CheckAttachTargets(Item)
            var checkTargets = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.CheckAttachTargets),
                new[] { typeof(Item) });
            if (checkTargets != null)
            {
                harmony.Patch(
                    checkTargets,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(CheckAttachTargetsPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ExteriorMountPatches: failed to locate Holdable.CheckAttachTargets(Item).");
            }

            // 3. Holdable.AttachToWall() Postfix — ensures immediate snap, submarine assignment & outward normal aim
            var attachToWall = AccessTools.Method(
                typeof(Holdable),
                nameof(Holdable.AttachToWall),
                Type.EmptyTypes);
            if (attachToWall != null)
            {
                harmony.Patch(
                    attachToWall,
                    postfix: new HarmonyMethod(typeof(ExteriorMountPatches), nameof(AttachToWallPostfix)));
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

        private static void CheckAttachTargetsPostfix(Holdable __instance, Item itemToAttach)
        {
            var targetItem = itemToAttach ?? __instance?.Item;
            if (__instance == null || targetItem == null || targetItem.Removed) { return; }
            if (!targetItem.HasTag(ExteriorMountableTag)) { return; }
            if (targetItem.CurrentHull != null) { return; }

            TrySnapAndBindExteriorMount(__instance, targetItem, __instance.Picker);
        }

        private static void AttachToWallPostfix(Holdable __instance, Item __result)
        {
            var targetItem = __result ?? __instance?.Item;
            if (__instance == null || targetItem == null || targetItem.Removed) { return; }
            if (!targetItem.HasTag(ExteriorMountableTag)) { return; }
            if (targetItem.CurrentHull != null) { return; }

            TrySnapAndBindExteriorMount(__instance, targetItem, __instance.Picker);
        }

        private static void TrySnapAndBindExteriorMount(Holdable holdable, Item item, Character? picker)
        {
            CharacterTeamType? requiredTeam = picker != null ? picker.TeamID : item.Submarine?.TeamID;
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

            // Convert world-space snap point into submarine-local SimUnits so the mounted kit moves with the sub
            Vector2 subLocalDisplayPos = snapWorldPos - targetSub.Position;
            Vector2 subLocalSimPos = ConvertUnits.ToSimUnits(subLocalDisplayPos);
            float outwardAngleDeg = ShieldMath.VectorToAngleDeg(outwardNormal);

            // Align mounted housing flush along hull tangent
            float mountRotationRad = 0f;
            if (!targetStructure.IsHorizontal)
            {
                mountRotationRad = outwardNormal.X >= 0f ? (float)(Math.PI * 0.5) : (float)(-Math.PI * 0.5);
            }
            else if (outwardNormal.Y < 0f)
            {
                mountRotationRad = (float)Math.PI;
            }

            try
            {
                item.SetTransform(subLocalSimPos, mountRotationRad, findNewHull: false, setPrevTransform: true, forceSubmarine: targetSub);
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

            // Initialize/update directional emitter facing angle along the outward hull normal
            var state = ShieldStateStore.GetOrCreate(item);
            if (state != null)
            {
                state.FacingAngleDeg = outwardAngleDeg;
                state.FixedMode = true; // Default EVA hull kits to fixed outward sector until wired to periscope/console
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

                // Determine outward normal from submarine envelope center toward snap point
                Vector2 snapPt = new Vector2(clampedX, clampedY);
                Vector2 subCenter = wall.Submarine.WorldPosition;
                if (ShieldMath.TryGetSubmarineEnvelope(wall.Submarine, 0f, out Vector2 envCenter, out _, out _))
                {
                    subCenter = envCenter;
                }

                Vector2 outward;
                if (wall.IsHorizontal)
                {
                    float signY = (worldPos.Y >= (minY + maxY) * 0.5f) ? 1f : -1f;
                    // Verify sign points outward from hull rather than inward
                    Vector2 testOut = new Vector2(clampedX, (signY > 0f ? maxY : minY) + signY * 24f);
                    if (Hull.FindHull(testOut, null, useWorldCoordinates: true, inclusive: false) != null)
                    {
                        signY = -signY;
                    }
                    outward = new Vector2(0f, signY);
                    snapPt = new Vector2(clampedX, (signY > 0f ? maxY : minY) + signY * 14f);
                }
                else
                {
                    float signX = (worldPos.X >= (minX + maxX) * 0.5f) ? 1f : -1f;
                    Vector2 testOut = new Vector2((signX > 0f ? maxX : minX) + signX * 24f, clampedY);
                    if (Hull.FindHull(testOut, null, useWorldCoordinates: true, inclusive: false) != null)
                    {
                        signX = -signX;
                    }
                    outward = new Vector2(signX, 0f);
                    snapPt = new Vector2((signX > 0f ? maxX : minX) + signX * 14f, clampedY);
                }

                // Fallback outward check using submarine center if both probes were ambiguous
                if (Vector2.Dot(outward, snapPt - subCenter) < -0.5f &&
                    Hull.FindHull(snapPt + outward * 16f, null, useWorldCoordinates: true, inclusive: false) != null)
                {
                    outward = -outward;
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

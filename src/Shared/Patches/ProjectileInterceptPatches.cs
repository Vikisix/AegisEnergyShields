using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Server-authoritative Harmony patches implementing outer-envelope interception
    /// for both physical projectiles (<see cref="Projectile.Update"/>) and hitscan lasers/beams
    /// (<see cref="Projectile.DoHitscan"/> — Pulse Laser, EMP Pulse Laser, Sarissa Cutting Laser),
    /// Sanctuary Deployable Dome interception with one-way outward friendly-fire passthrough,
    /// and handheld Aegis-IV straight hardlight barrier / Heavy Bulwark arc mid-flight interception.
    /// </summary>
    public static class ProjectileInterceptPatches
    {
        private enum InterceptKind : byte
        {
            None = 0,
            SubCore = 1,
            SubTurret = 2,
            Dome = 3,
            PersonalBarrier = 4
        }

        private struct InterceptCandidate
        {
            public InterceptKind Kind;
            public Submarine? Sub;
            public ShieldRuntimeState? Shield;
            public Character? Bearer;
            public Vector2 HitPos;
            public float T;
            public float HitAngleDeg;
            public bool OriginInside;
        }

        private sealed class ProjectileTrack
        {
            public Vector2 LaunchWorldPos;
            public Vector2 PrevWorldPos;
            public Vector2 LastLookaheadEndPos;
            public bool HasPrev;
            public bool HasLookahead;
            public bool Intercepted;
            public bool DomeEngaged;
            public Character? EngagedPersonalBearer;
            public bool DamageScaled;
            public bool HasOriginalAttackMultiplier;
            public float OriginalAttackMultiplier;
        }

        private struct HitscanScaleState
        {
            public bool Scaled;
            public bool HasOriginalAttackMultiplier;
            public float OriginalMultiplier;
        }

        private sealed class PendingExplosionOverflowEntry
        {
            public float Ratio;
            public double ExpireTime;
        }

        private static readonly ConditionalWeakTable<Projectile, ProjectileTrack> TrackTable =
            new ConditionalWeakTable<Projectile, ProjectileTrack>();

        private static readonly ConditionalWeakTable<Item, PendingExplosionOverflowEntry> PendingExplosionOverflow =
            new ConditionalWeakTable<Item, PendingExplosionOverflowEntry>();

        internal static void ClearRuntimeCaches()
        {
            TrackTable.Clear();
            PendingExplosionOverflow.Clear();
            PersonalDamagePatches.ClearRuntimeCaches();
            ExteriorMountPatches.ClearRuntimeCaches();
#if CLIENT
            AegisEnergyShields.Client.ShieldClientNet.Instance?.OnWorldUnload();
#endif
        }

        internal static bool TryGetPendingExplosionOverflow(Entity? damageSource, out float overflowRatio)
        {
            overflowRatio = 1.0f;
            if (damageSource is not Item item) { return false; }
            if (!PendingExplosionOverflow.TryGetValue(item, out var entry)) { return false; }
            if (Timing.TotalTime > entry.ExpireTime)
            {
                PendingExplosionOverflow.Remove(item);
                return false;
            }
            overflowRatio = Math.Clamp(entry.Ratio, 0f, 1f);
            return overflowRatio < 0.999f;
        }

        private static void RecordPendingExplosionOverflow(Item? item, float overflowRatio)
        {
            if (item == null || !float.IsFinite(overflowRatio) || overflowRatio >= 0.999f) { return; }
            if (PendingExplosionOverflow.TryGetValue(item, out var existing))
            {
                existing.Ratio = Math.Clamp(existing.Ratio * overflowRatio, 0f, 1f);
                existing.ExpireTime = Timing.TotalTime + 5.0;
            }
            else
            {
                PendingExplosionOverflow.Add(item, new PendingExplosionOverflowEntry
                {
                    Ratio = Math.Clamp(overflowRatio, 0f, 1f),
                    ExpireTime = Timing.TotalTime + 5.0
                });
            }
        }

        internal static MethodInfo? FindProjectileLaunchMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Projectile),
                nameof(Projectile.Launch),
                new[] { typeof(Character), typeof(Vector2), typeof(float), typeof(float), typeof(float) },
                preferredExactLength: 5);

        internal static MethodInfo? FindProjectileUseMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Projectile),
                nameof(Projectile.Use),
                new[] { typeof(Character), typeof(float) },
                preferredExactLength: 2);

        public static void Register(Harmony harmony)
        {
            var patchType = typeof(ProjectileInterceptPatches);

            HarmonyTargetResolver.TryPatch(
                harmony, FindProjectileLaunchMethod(), patchType,
                "ProjectileInterceptPatches: failed to locate Projectile.Launch overload.",
                prefix: nameof(ProjectileLaunchPrefix));

            HarmonyTargetResolver.TryPatch(
                harmony, FindProjectileUseMethod(), patchType,
                "ProjectileInterceptPatches: failed to locate Projectile.Use(Character, float, ...).",
                prefix: nameof(ProjectileUsePrefix));

            HarmonyTargetResolver.TryPatch(
                harmony, AccessTools.Method(typeof(Projectile), "DoLaunch", new[] { typeof(Vector2) }), patchType,
                "ProjectileInterceptPatches: failed to locate Projectile.DoLaunch(Vector2).",
                postfix: nameof(ProjectileDoLaunchPostfix));

            HarmonyTargetResolver.TryPatch(
                harmony, AccessTools.Method(typeof(Projectile), nameof(Projectile.Update), new[] { typeof(float), typeof(Camera) }), patchType,
                "ProjectileInterceptPatches: failed to locate Projectile.Update(float, Camera).",
                prefix: nameof(ProjectileUpdatePrefix));

            HarmonyTargetResolver.TryPatch(
                harmony, AccessTools.Method(typeof(Projectile), "DoHitscan", new[] { typeof(Vector2) }), patchType,
                "ProjectileInterceptPatches: failed to locate Projectile.DoHitscan(Vector2).",
                prefix: nameof(ProjectileDoHitscanPrefix),
                finalizer: nameof(ProjectileDoHitscanFinalizer));
        }

        // ---- 1. Projectile Launch / Use / DoLaunch Hooks ----

        private static void ProjectileLaunchPrefix(Projectile __instance)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }
                if (__instance.Item != null) { PendingExplosionOverflow.Remove(__instance.Item); }

                // Launch() immediately assigns Attack.DamageMultiplier = damageMultiplier for the new shot,
                // so clear DamageScaled and per-flight engagement guards here rather than clobbering afterwards.
                if (TrackTable.TryGetValue(__instance, out var existingTrack))
                {
                    existingTrack.DamageScaled = false;
                    existingTrack.HasOriginalAttackMultiplier = false;
                    existingTrack.HasLookahead = false;
                    existingTrack.DomeEngaged = false;
                    existingTrack.EngagedPersonalBearer = null;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Projectile.Launch prefix error: {ex.Message}");
            }
        }

        private static void ProjectileUsePrefix(Projectile __instance)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }
                if (__instance.Item != null) { PendingExplosionOverflow.Remove(__instance.Item); }

                // Recoverable projectiles re-fired directly via Use() (without Launch()) need prior overflow scaling
                // and dome/personal-barrier engagement flags reset cleanly.
                if (TrackTable.TryGetValue(__instance, out var existingTrack))
                {
                    if (existingTrack.DamageScaled)
                    {
                        RestoreOriginalDamageMultipliers(__instance, existingTrack);
                    }
                    existingTrack.DomeEngaged = false;
                    existingTrack.EngagedPersonalBearer = null;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Projectile.Use prefix error: {ex.Message}");
            }
        }

        private static bool HasAnyActivePersonalBarrier()
        {
            var personal = ShieldStateStore.ActivePersonalShields;
            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (st?.Item != null && !st.Item.Removed && st.IsOperational &&
                    (st.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase) ||
                     (st.ShieldDef.ProtectAlliesInArc && st.ShieldDef.Category == ShieldCategory.PersonalDirectional)))
                {
                    return true;
                }
            }
            return false;
        }

        private static void ProjectileDoLaunchPostfix(Projectile __instance)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || __instance.Item.Removed) { return; }

                if (ShieldStateStore.ActiveSubShields.Count == 0 &&
                    ShieldStateStore.ActiveDomes.Count == 0 &&
                    ShieldStateStore.ActivePersonalShields.Count == 0)
                {
                    if (TrackTable.TryGetValue(__instance, out var existing))
                    {
                        existing.HasPrev = false;
                        existing.HasLookahead = false;
                        existing.Intercepted = false;
                        existing.DomeEngaged = false;
                        existing.EngagedPersonalBearer = null;
                    }
                    return;
                }

                var track = TrackTable.GetOrCreateValue(__instance);
                Vector2 worldPos = __instance.Item.WorldPosition;
                track.LaunchWorldPos = worldPos;
                track.PrevWorldPos = worldPos;
                track.LastLookaheadEndPos = worldPos;
                track.HasPrev = true;
                track.HasLookahead = false;
                track.Intercepted = false;
                track.DomeEngaged = false;
                track.EngagedPersonalBearer = null;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Projectile.DoLaunch postfix error: {ex.Message}");
            }
        }

        // ---- 2. Physical Projectile Unified Earliest-t Swept Interception ----

        private static bool ProjectileUpdatePrefix(Projectile __instance, float deltaTime)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance == null || __instance.Hitscan) { return true; }

                // Farseer steps before Projectile.Update: OnProjectileCollision disables ProjectileActive and queues impactQueue.
                bool hasQueuedImpact = __instance.impactQueue != null && __instance.impactQueue.Count > 0;
                if (!__instance.ProjectileActive && !hasQueuedImpact) { return true; }

                var item = __instance.Item;
                if (item == null || item.Removed) { return true; }

                if (TrackTable.TryGetValue(__instance, out var existingTrack) && existingTrack.Intercepted)
                {
                    __instance.impactQueue?.Clear();
                    return false;
                }

                bool hasPersonalBarrier = HasAnyActivePersonalBarrier();
                bool hasSubShields = ShieldStateStore.ActiveSubShields.Count > 0;
                bool hasDomes = ShieldStateStore.ActiveDomes.Count > 0;
                if (!hasSubShields && !hasDomes && !hasPersonalBarrier) { return true; }

                var track = existingTrack ?? TrackTable.GetOrCreateValue(__instance);
                Vector2 currWorldPos = item.WorldPosition;
                Vector2 dispVel = item.body != null ? ConvertUnits.ToDisplayUnits(item.body.LinearVelocity) : Vector2.Zero;
                bool hasValidVel = float.IsFinite(dispVel.X) && float.IsFinite(dispVel.Y) && dispVel.LengthSquared() > 1f;

                Vector2 p0;
                Vector2 p1 = currWorldPos;

                if (!track.HasPrev)
                {
                    track.HasPrev = true;
                    track.HasLookahead = false;
                    if (hasQueuedImpact && hasValidVel && deltaTime > 0f)
                    {
                        p0 = currWorldPos - dispVel * deltaTime;
                        track.LaunchWorldPos = p0;
                        track.PrevWorldPos = currWorldPos;
                    }
                    else if (hasValidVel && deltaTime > 0f)
                    {
                        track.LaunchWorldPos = currWorldPos;
                        p0 = currWorldPos;
                        p1 = currWorldPos + dispVel * deltaTime;
                        track.PrevWorldPos = currWorldPos;
                        track.LastLookaheadEndPos = p1;
                        track.HasLookahead = true;
                    }
                    else
                    {
                        track.LaunchWorldPos = currWorldPos;
                        track.PrevWorldPos = currWorldPos;
                        return true;
                    }
                }
                else if (track.HasLookahead)
                {
                    // Avoid double-evaluating shields already tested during Frame-1 lookahead,
                    // EXCEPT when Farseer queued an impact on a moving sub/turret — re-sweep [PrevWorldPos, currWorldPos]!
                    Vector2 lookDir = track.LastLookaheadEndPos - track.PrevWorldPos;
                    if (Vector2.Dot(currWorldPos - track.LastLookaheadEndPos, lookDir) < 0f)
                    {
                        float lookLenSq = lookDir.LengthSquared();
                        if (lookLenSq > 1f && Vector2.DistanceSquared(currWorldPos, track.PrevWorldPos) <= lookLenSq * 1.1f)
                        {
                            if (!hasQueuedImpact)
                            {
                                return true;
                            }
                            p0 = track.PrevWorldPos;
                            track.HasLookahead = false;
                            track.PrevWorldPos = currWorldPos;
                        }
                        else
                        {
                            p0 = Vector2.Dot(currWorldPos - track.PrevWorldPos, lookDir) < 0f
                                ? track.PrevWorldPos
                                : track.LastLookaheadEndPos;
                            track.HasLookahead = false;
                            track.PrevWorldPos = currWorldPos;
                        }
                    }
                    else
                    {
                        p0 = Vector2.Dot(currWorldPos - track.PrevWorldPos, lookDir) < 0f
                            ? track.PrevWorldPos
                            : track.LastLookaheadEndPos;
                        track.HasLookahead = false;
                        track.PrevWorldPos = currWorldPos;
                    }
                }
                else
                {
                    p0 = track.PrevWorldPos;
                    track.PrevWorldPos = currWorldPos;

                    if (Vector2.DistanceSquared(p1, p0) < 0.25f && hasValidVel && deltaTime > 0f)
                    {
                        if (hasQueuedImpact)
                        {
                            p0 = currWorldPos - dispVel * deltaTime;
                        }
                        else
                        {
                            p1 = currWorldPos + dispVel * deltaTime;
                            track.LastLookaheadEndPos = p1;
                            track.HasLookahead = true;
                        }
                    }
                }

                Vector2 vel = p1 - p0;
                if (!float.IsFinite(vel.X) || !float.IsFinite(vel.Y) || vel.LengthSquared() < 0.01f) { return true; }

                Character? attacker = __instance.User ?? __instance.Attacker;
                Submarine? launchSub = __instance.LaunchSub ?? __instance.Launcher?.Submarine;
                bool launchedFromTurret = __instance.Launcher != null && __instance.Launcher.GetComponent<Turret>() != null;
                Submarine? projectileHullSub = item.CurrentHull != null ? item.Submarine : null;
                var subMgr = SubmarineShieldManager.Instance;
                var pMgr = PersonalShieldManager.Instance;

                bool threatExtracted = false;
                float rawDamage = 0f;
                bool isEmp = false;
                bool isEnergy = false;

                ShieldRuntimeState? skipShield0 = null, skipShield1 = null, skipShield2 = null;
                Submarine? skipSub0 = null, skipSub1 = null, skipSub2 = null;
                Character? skipBearer0 = track.EngagedPersonalBearer, skipBearer1 = null, skipBearer2 = null;
                bool domeEngaged = track.DomeEngaged;
                float minT = 0f;

                for (int layer = 0; layer < 4; layer++)
                {
                    if (!TryFindEarliestIntercept(
                        track.LaunchWorldPos, p0, p1, vel, minT,
                        attacker, launchSub, launchedFromTurret, projectileHullSub,
                        hasSubShields && subMgr != null, hasDomes && pMgr != null && !domeEngaged, hasPersonalBarrier && pMgr != null,
                        skipShield0, skipShield1, skipShield2,
                        skipSub0, skipSub1, skipSub2,
                        skipBearer0, skipBearer1, skipBearer2,
                        out InterceptCandidate cand))
                    {
                        break;
                    }

                    if (!threatExtracted)
                    {
                        ExtractProjectileThreat(__instance, out rawDamage, out isEmp, out isEnergy);
                        threatExtracted = true;
                        if (!float.IsFinite(rawDamage) || rawDamage <= 0.01f) { return true; }
                    }

                    RecordCandidateSkip(
                        in cand,
                        ref skipShield0, ref skipShield1, ref skipShield2,
                        ref skipSub0, ref skipSub1, ref skipSub2,
                        ref skipBearer0, ref skipBearer1, ref skipBearer2,
                        ref domeEngaged);
                    if (cand.Kind == InterceptKind.Dome)
                    {
                        track.DomeEngaged = true;
                    }
                    else if (cand.Kind == InterceptKind.PersonalBarrier && cand.Bearer != null && track.EngagedPersonalBearer == null)
                    {
                        track.EngagedPersonalBearer = cand.Bearer;
                    }
                    minT = Math.Max(minT, cand.T - 1e-4f);

                    if (!ApplyAuthoritativeIntercept(in cand, subMgr, pMgr, rawDamage, isEmp, isEnergy, attacker, launchSub, out float overflow))
                    {
                        continue;
                    }

                    if (overflow <= 0.001f)
                    {
                        TerminateProjectileAt(__instance, track, cand.HitPos);
                        return false;
                    }

                    if (overflow < 0.999f)
                    {
                        ScaleProjectileRemainingDamage(__instance, track, overflow);
                        rawDamage *= overflow;
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Projectile.Update prefix error: {ex.Message}");
            }

            return true;
        }

        // ---- 3. Hitscan Outer-Envelope, Turret, Dome & Personal Barrier Interception ----

        private static bool ProjectileDoHitscanPrefix(
            Projectile __instance,
            Vector2 dir,
            out HitscanScaleState __state)
        {
            __state = default;
            try
            {
                if (__instance?.Item == null || __instance.Item.Removed || dir.LengthSquared() < 1e-6f) { return true; }

                bool hasPersonalBarrier = HasAnyActivePersonalBarrier();
                bool hasSubShields = ShieldStateStore.ActiveSubShields.Count > 0;
                bool hasDomes = ShieldStateStore.ActiveDomes.Count > 0;
                if (!hasSubShields && !hasDomes && !hasPersonalBarrier) { return true; }

                bool isAuthoritative = AegisShieldsMod.IsAuthoritative;
#if !CLIENT
                if (!isAuthoritative) { return true; }
#endif

                Vector2 unitDir = Vector2.Normalize(dir);
                Vector2 startWorldPos = __instance.Item.WorldPosition;
                float maxRange = Math.Clamp(__instance.HitScanMaxRange > 10f ? __instance.HitScanMaxRange : 15000f, 10f, 50000f);
                Vector2 endWorldPos = startWorldPos + unitDir * maxRange;

                Character? attacker = __instance.User ?? __instance.Attacker;
                Submarine? launchSub = __instance.LaunchSub ?? __instance.Launcher?.Submarine ?? __instance.Item.Submarine;
                bool launchedFromTurret = __instance.Launcher != null && __instance.Launcher.GetComponent<Turret>() != null;
                Hull? startHull = Hull.FindHull(startWorldPos, null, useWorldCoordinates: true, inclusive: false);
                Submarine? projectileHullSub = startHull?.Submarine;
                var subMgr = SubmarineShieldManager.Instance;
                var pMgr = PersonalShieldManager.Instance;

                bool threatExtracted = false;
                float rawDamage = 0f;
                bool isEmp = false;
                bool isEnergy = false;

                ShieldRuntimeState? skipShield0 = null, skipShield1 = null, skipShield2 = null;
                Submarine? skipSub0 = null, skipSub1 = null, skipSub2 = null;
                Character? skipBearer0 = null, skipBearer1 = null, skipBearer2 = null;
                bool domeEngaged = false;
                float minT = 0f;
                float cumulativeOverflow = 1.0f;
                bool anyEngaged = false;

                for (int layer = 0; layer < 4; layer++)
                {
                    if (!TryFindEarliestIntercept(
                        startWorldPos, startWorldPos, endWorldPos, unitDir, minT,
                        attacker, launchSub, launchedFromTurret, projectileHullSub,
                        hasSubShields, hasDomes && !domeEngaged, hasPersonalBarrier,
                        skipShield0, skipShield1, skipShield2,
                        skipSub0, skipSub1, skipSub2,
                        skipBearer0, skipBearer1, skipBearer2,
                        out InterceptCandidate cand))
                    {
                        break;
                    }

                    // Solid terrain/wall/closed-door/character before this shield also blocks everything behind it
                    if (IsRayOccludedBeforeShield(__instance, startWorldPos, cand.HitPos, cand.Sub, cand.OriginInside))
                    {
                        break;
                    }

                    if (!threatExtracted)
                    {
                        ExtractProjectileThreat(__instance, out rawDamage, out isEmp, out isEnergy);
                        threatExtracted = true;
                        if (!float.IsFinite(rawDamage) || rawDamage <= 0.01f) { return true; }
                    }

                    RecordCandidateSkip(
                        in cand,
                        ref skipShield0, ref skipShield1, ref skipShield2,
                        ref skipSub0, ref skipSub1, ref skipSub2,
                        ref skipBearer0, ref skipBearer1, ref skipBearer2,
                        ref domeEngaged);
                    minT = Math.Max(minT, cand.T - 1e-6f);

#if CLIENT
                    // Remote MP clients: read-only geometric clip factoring EMP/energy multipliers so breaking beams are not hidden
                    if (!isAuthoritative)
                    {
                        float predictedOverflow = PredictClientLayerOverflow(in cand, rawDamage * cumulativeOverflow, isEmp, isEnergy);
                        cumulativeOverflow = Math.Clamp(cumulativeOverflow * predictedOverflow, 0f, 1f);
                        if (cumulativeOverflow <= 0.001f)
                        {
                            try
                            {
                                __instance.LaunchProjSpecific(startWorldPos, cand.HitPos);
                                if (__instance.HitScanCount <= 1 || __instance.currentHitScanIndex >= __instance.HitScanCount - 1)
                                {
                                    __instance.HideItem();
                                }
                            }
                            catch { }
                            return false;
                        }
                        continue;
                    }
#endif

                    if (!ApplyAuthoritativeIntercept(in cand, subMgr, pMgr, rawDamage * cumulativeOverflow, isEmp, isEnergy, attacker, launchSub, out float layerOverflow))
                    {
                        continue;
                    }

                    anyEngaged = true;
                    cumulativeOverflow = Math.Clamp(cumulativeOverflow * layerOverflow, 0f, 1f);

                    if (cumulativeOverflow <= 0.001f)
                    {
#if CLIENT
                        try { __instance.LaunchProjSpecific(startWorldPos, cand.HitPos); }
                        catch { }
#endif
                        // Remove single-use hitscan bolt cleanly (preserve remaining rays when HitScanCount > 1)
                        if (__instance.HitScanCount <= 1 || __instance.currentHitScanIndex >= __instance.HitScanCount - 1)
                        {
                            __instance.DisableProjectileCollisions();
                            if (Entity.Spawner != null) { Entity.Spawner.AddItemToRemoveQueue(__instance.Item); }
                            else { __instance.Item.Remove(); }
                        }
                        return false;
                    }
                }

                // Shield(s) collapsed mid-beam: scale direct Attack multiplier and record PendingExplosionOverflow
                // (never mutate OnImpact Explosion.Attack.DamageMultiplier, which would square baseDmg in ExplosionExplodePrefix).
                if (isAuthoritative && anyEngaged && cumulativeOverflow < 0.999f)
                {
                    __state.Scaled = true;
                    if (__instance.Attack != null)
                    {
                        __state.HasOriginalAttackMultiplier = true;
                        __state.OriginalMultiplier = __instance.Attack.DamageMultiplier;
                        __instance.Attack.DamageMultiplier *= cumulativeOverflow;
                    }
                    RecordPendingExplosionOverflow(__instance.Item, cumulativeOverflow);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Projectile.DoHitscan prefix error: {ex.Message}");
            }

            return true;
        }

        private static Exception? ProjectileDoHitscanFinalizer(
            Projectile __instance,
            HitscanScaleState __state,
            Exception? __exception)
        {
            if (__state.Scaled)
            {
                if (__state.HasOriginalAttackMultiplier && __instance?.Attack != null)
                {
                    __instance.Attack.DamageMultiplier = __state.OriginalMultiplier;
                }
                if (__instance?.Item != null)
                {
                    // Prevent multi-ray hitscan (HitScanCount > 1) from leaking ray 0's overflow into subsequent rays
                    PendingExplosionOverflow.Remove(__instance.Item);
                }
            }
            return __exception;
        }

        // ---- Unified Single-Pass Candidate Resolution (Physical Segment & Hitscan Ray) ----

        private static bool IsSkippedShield(ShieldRuntimeState st, ShieldRuntimeState? s0, ShieldRuntimeState? s1, ShieldRuntimeState? s2) =>
            ReferenceEquals(st, s0) || ReferenceEquals(st, s1) || ReferenceEquals(st, s2);

        private static bool IsSkippedSub(Submarine sub, Submarine? s0, Submarine? s1, Submarine? s2) =>
            ReferenceEquals(sub, s0) || ReferenceEquals(sub, s1) || ReferenceEquals(sub, s2);

        private static bool IsSkippedBearer(Character? bearer, Character? b0, Character? b1, Character? b2) =>
            bearer != null && (ReferenceEquals(bearer, b0) || ReferenceEquals(bearer, b1) || ReferenceEquals(bearer, b2));

        private static void RecordCandidateSkip(
            in InterceptCandidate cand,
            ref ShieldRuntimeState? s0, ref ShieldRuntimeState? s1, ref ShieldRuntimeState? s2,
            ref Submarine? sub0, ref Submarine? sub1, ref Submarine? sub2,
            ref Character? bearer0, ref Character? bearer1, ref Character? bearer2,
            ref bool domeEngaged)
        {
            if (cand.Kind == InterceptKind.SubCore && cand.Sub != null)
            {
                if (sub0 == null) { sub0 = cand.Sub; }
                else if (sub1 == null) { sub1 = cand.Sub; }
                else if (sub2 == null) { sub2 = cand.Sub; }
            }
            else if (cand.Shield != null)
            {
                if (s0 == null) { s0 = cand.Shield; }
                else if (s1 == null) { s1 = cand.Shield; }
                else if (s2 == null) { s2 = cand.Shield; }
            }

            if (cand.Kind == InterceptKind.Dome)
            {
                // Non-stacking rule: at most one Sanctuary Dome can absorb a given projectile/ray
                domeEngaged = true;
            }
            else if (cand.Kind == InterceptKind.PersonalBarrier && cand.Bearer != null)
            {
                // Directional mutual exclusion: once a bearer's strongest directional shield engages a projectile/ray,
                // never cascade into a second directional shield held by that same bearer.
                if (bearer0 == null) { bearer0 = cand.Bearer; }
                else if (!ReferenceEquals(bearer0, cand.Bearer) && bearer1 == null) { bearer1 = cand.Bearer; }
                else if (!ReferenceEquals(bearer0, cand.Bearer) && !ReferenceEquals(bearer1, cand.Bearer) && bearer2 == null) { bearer2 = cand.Bearer; }
            }
        }

        private static bool TryFindEarliestIntercept(
            Vector2 launchWorldPos,
            Vector2 p0,
            Vector2 p1,
            Vector2 dirOrVel,
            float minT,
            Character? attacker,
            Submarine? launchSub,
            bool launchedFromTurret,
            Submarine? projectileHullSub,
            bool testSub,
            bool testDomes,
            bool testPersonal,
            ShieldRuntimeState? skipShield0, ShieldRuntimeState? skipShield1, ShieldRuntimeState? skipShield2,
            Submarine? skipSub0, Submarine? skipSub1, Submarine? skipSub2,
            Character? skipBearer0, Character? skipBearer1, Character? skipBearer2,
            out InterceptCandidate best)
        {
            best = default;
            float bestT = float.MaxValue;

            // 1. Submarine shields: turret-local directional umbrellas + whole-sub 360/Phase-EMP Core envelopes
            if (testSub)
            {
                var subShields = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional) { continue; }
                    var ownerSub = st.Item.Submarine;
                    if (ownerSub == null || ownerSub.Removed || IsSkippedShield(st, skipShield0, skipShield1, skipShield2)) { continue; }

                    SubmarineShieldManager.GetTurretMountLimits(
                        st, out float mountCenterDeg, out float mountSweepDeg, out float effectiveArcDeg, out float localRadiusPx);
                    ShieldMath.ResolveTurretArc(
                        st.FacingAngleDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg,
                        out float resolvedFacingDeg, out float resolvedArcDeg);
                    Vector2 turretPos = SubmarineShieldManager.GetTurretShieldOriginWorldPos(st.Item);

                    if (!ShieldMath.TryIntersectSegmentTurretArc(
                        p0, p1, turretPos, localRadiusPx, resolvedFacingDeg, resolvedArcDeg,
                        out Vector2 candidateHit, out float t, out float hitAngleDeg))
                    {
                        continue;
                    }
                    if (t < minT || t >= bestT) { continue; }
                    if (IsFriendlyOutwardToTurret(launchWorldPos, candidateHit, dirOrVel, turretPos, localRadiusPx, ownerSub, st, attacker, launchSub, launchedFromTurret))
                    {
                        continue;
                    }

                    bestT = t;
                    best = new InterceptCandidate { Kind = InterceptKind.SubTurret, Shield = st, HitPos = candidateHit, T = t, HitAngleDeg = hitAngleDeg };
                }

                var subs = Submarine.Loaded;
                if (subs != null && subs.Count > 0)
                {
                    float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                    for (int i = 0; i < subs.Count; i++)
                    {
                        var sub = subs[i];
                        if (sub == null || sub.Removed || IsSkippedSub(sub, skipSub0, skipSub1, skipSub2)) { continue; }
                        if (!HasOperationalCoreShield(sub)) { continue; }
                        if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out ShieldMath.SubmarineEnvelope env)) { continue; }

                        if (!ShieldMath.TryIntersectSegmentRoundedBox(p0, p1, in env, out Vector2 candidateHit, out float t, out _))
                        {
                            continue;
                        }
                        if (t < minT || t >= bestT) { continue; }

                        CharacterTeamType effectiveSubTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub);
                        bool isFriendly = IsFriendlyAttackerToTeam(effectiveSubTeam, sub, attacker, launchSub);
                        bool originInside = ShieldMath.IsPointInsideRoundedBox(launchWorldPos, in env);
                        if (isFriendly &&
                            ((launchedFromTurret && ReferenceEquals(launchSub, sub)) ||
                             ShieldMath.IsOutwardFriendlyShot(launchWorldPos, candidateHit, dirOrVel, in env, originInside, true)))
                        {
                            continue;
                        }
                        if (!AnyOperationalCoreShieldCoversPoint(sub, candidateHit)) { continue; }

                        bestT = t;
                        best = new InterceptCandidate { Kind = InterceptKind.SubCore, Sub = sub, HitPos = candidateHit, T = t, OriginInside = originInside };
                    }
                }
            }

            // 2. Sanctuary Deployable Domes (non-stacking: prefer strongest overlapping covering dome)
            if (testDomes)
            {
                var domes = ShieldStateStore.ActiveDomes;
                InterceptCandidate domeBest = default;
                float domeBestRadius = 0f;
                Vector2 domeBestCenter = Vector2.Zero;

                for (int i = 0; i < domes.Count; i++)
                {
                    var dome = domes[i];
                    if (dome?.Item == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }
                    if (IsSkippedShield(dome, skipShield0, skipShield1, skipShield2)) { continue; }

                    // Same-submarine wall containment: interior Sanctuary Domes only intercept projectiles inside the same sub
                    Submarine? domeHullSub = dome.Item.CurrentHull != null ? dome.Item.Submarine : null;
                    if (!ReferenceEquals(domeHullSub, projectileHullSub) && (domeHullSub != null || projectileHullSub != null))
                    {
                        continue;
                    }

                    float radius = SubmarineDamagePatches.GetEffectiveDomeRadius(dome);
                    Vector2 center = dome.Item.WorldPosition;

                    if (!ShieldMath.TryIntersectSegmentCircle(p0, p1, center, radius, out Vector2 candidateHit, out float t))
                    {
                        continue;
                    }
                    if (t < minT || t >= bestT) { continue; }

                    CharacterTeamType domeTeam = PersonalShieldManager.ResolveDomeOwnerTeam(dome);
                    bool isFriendly = IsFriendlyAttackerToTeam(domeTeam, shieldSub: null, attacker, launchSub);
                    bool originInside = ShieldMath.IsPointInsideCircle(launchWorldPos, center, radius);

                    if (dome.ShieldDef.OneWayFriendlyFire &&
                        ShieldMath.IsOutwardFriendlyShot(launchWorldPos, candidateHit, dirOrVel, center, radius, radius, originInside, isFriendly))
                    {
                        continue;
                    }

                    bool takeCandidate;
                    if (domeBest.Shield == null)
                    {
                        takeCandidate = true;
                    }
                    else
                    {
                        float overlapDist = radius + domeBestRadius;
                        bool overlapsBest = ReferenceEquals(dome.Item.Submarine, domeBest.Shield.Item?.Submarine) &&
                                            Vector2.DistanceSquared(center, domeBestCenter) < overlapDist * overlapDist;
                        takeCandidate = overlapsBest
                            ? PersonalShieldManager.IsStrongerShieldCandidate(dome, domeBest.Shield)
                            : t < domeBest.T;
                    }

                    if (takeCandidate)
                    {
                        domeBestRadius = radius;
                        domeBestCenter = center;
                        domeBest = new InterceptCandidate
                        {
                            Kind = InterceptKind.Dome,
                            Shield = dome,
                            HitPos = candidateHit,
                            T = t,
                            HitAngleDeg = ShieldMath.VectorToAngleDeg(candidateHit - center),
                            OriginInside = originInside
                        };
                    }
                }

                if (domeBest.Shield != null && domeBest.T < bestT)
                {
                    bestT = domeBest.T;
                    best = domeBest;
                }
            }

            // 3. Actively raised Aegis-IV straight barriers & Heavy Bulwark prosthetic arcs
            if (testPersonal)
            {
                var personal = ShieldStateStore.ActivePersonalShields;
                for (int i = 0; i < personal.Count; i++)
                {
                    var st = personal[i];
                    if (st == null || IsSkippedShield(st, skipShield0, skipShield1, skipShield2)) { continue; }

                    if (PersonalShieldManager.TryResolveActiveStraightBarrier(
                            st, attacker, dirOrVel,
                            out Character? straightBearer, out Vector2 faceCenter, out Vector2 forward, out Vector2 edgeAxis, out float barrierHalfH))
                    {
                        if (IsSkippedBearer(straightBearer, skipBearer0, skipBearer1, skipBearer2)) { continue; }
                        float halfSpan = barrierHalfH + 6f;
                        if (ShieldMath.TryIntersectSegments(p0, p1, faceCenter - edgeAxis * halfSpan, faceCenter + edgeAxis * halfSpan, out Vector2 candidateHit, out float t) &&
                            t >= minT && t < bestT)
                        {
                            bestT = t;
                            best = new InterceptCandidate
                            {
                                Kind = InterceptKind.PersonalBarrier,
                                Shield = st,
                                Bearer = straightBearer,
                                HitPos = candidateHit,
                                T = t,
                                HitAngleDeg = ShieldMath.VectorToAngleDeg(forward)
                            };
                        }
                        continue;
                    }

                    if (PersonalShieldManager.TryResolveActiveProstheticBulwark(
                            st, attacker,
                            out Character? bearer, out _, out Vector2 arcCenter, out Vector2 aimDir,
                            out float facingDeg, out float radiusPx, out float arcWidthDeg) &&
                        bearer != null)
                    {
                        if (IsSkippedBearer(bearer, skipBearer0, skipBearer1, skipBearer2)) { continue; }
                        if (!ShieldMath.TryIntersectSegmentTurretArc(
                                p0, p1, arcCenter, radiusPx, facingDeg, arcWidthDeg,
                                out Vector2 candidateHit, out float t, out float hitAngleDeg))
                        {
                            continue;
                        }
                        if (t < minT || t >= bestT) { continue; }

                        bool isFriendly = PersonalShieldManager.IsFriendlyToBearer(bearer, attacker, launchSub);
                        if (st.ShieldDef.OneWayFriendlyFire &&
                            ShieldMath.IsOutwardFriendlyBulwarkShot(launchWorldPos, candidateHit, dirOrVel, arcCenter, aimDir, radiusPx, isFriendly))
                        {
                            continue;
                        }

                        bestT = t;
                        best = new InterceptCandidate { Kind = InterceptKind.PersonalBarrier, Shield = st, Bearer = bearer, HitPos = candidateHit, T = t, HitAngleDeg = hitAngleDeg };
                    }
                }
            }

            return best.Kind != InterceptKind.None;
        }

        private static bool ApplyAuthoritativeIntercept(
            in InterceptCandidate cand,
            SubmarineShieldManager? subMgr,
            PersonalShieldManager? pMgr,
            float damage,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            Submarine? launchSub,
            out float overflow)
        {
            overflow = 1.0f;
            switch (cand.Kind)
            {
                case InterceptKind.SubCore:
                    if (cand.Sub != null && subMgr != null)
                    {
                        CharacterTeamType coreTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(cand.Sub);
                        bool isFriendlyCore = IsFriendlyAttackerToTeam(coreTeam, cand.Sub, attacker, launchSub);
                        return SubmarineDamagePatches.TryInterceptSubmarineCoreShields(
                            subMgr, cand.Sub, cand.HitPos, damage, isEmp, isEnergy, out overflow,
                            isFriendlyAttacker: isFriendlyCore);
                    }
                    return false;

                case InterceptKind.SubTurret:
                    if (cand.Shield != null && subMgr != null)
                    {
                        var ownerSub = cand.Shield.Item?.Submarine;
                        CharacterTeamType turretTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(ownerSub, cand.Shield);
                        bool isFriendlyTurret = IsFriendlyAttackerToTeam(turretTeam, ownerSub, attacker, launchSub);
                        var res = subMgr.ApplySubmarineShieldDamage(
                            cand.Shield, damage, isEmp, isEnergy, cand.HitPos, cand.HitAngleDeg,
                            isFriendlyAttacker: isFriendlyTurret);
                        overflow = res.OverflowRatio;
                        return res.Absorbed > 0f || res.Broke;
                    }
                    return false;

                case InterceptKind.Dome:
                case InterceptKind.PersonalBarrier:
                    if (cand.Shield != null && pMgr != null)
                    {
                        var res = pMgr.ApplyDamageToShieldState(cand.Shield, damage, isEmp, isEnergy, cand.HitPos, cand.HitAngleDeg, 1.0f);
                        overflow = res.OverflowRatio;
                        return res.Absorbed > 0f || res.Broke;
                    }
                    return false;

                default:
                    return false;
            }
        }

#if CLIENT
        private static float PredictClientLayerOverflow(
            in InterceptCandidate cand,
            float damage,
            bool isEmp,
            bool isEnergy)
        {
            if (cand.Kind == InterceptKind.SubCore && cand.Sub != null)
            {
                float remaining = 1.0f;
                var list = ShieldStateStore.ActiveSubShields;
                for (int pass = 0; pass < 2 && remaining > 0.001f; pass++)
                {
                    bool wantPhase = pass == 0;
                    for (int i = 0; i < list.Count && remaining > 0.001f; i++)
                    {
                        var st = list[i];
                        if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                        if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { continue; }
                        if ((st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp) != wantPhase) { continue; }
                        if (!ReferenceEquals(st.Item.Submarine, cand.Sub)) { continue; }
                        if (!SubmarineShieldManager.DoesShieldCoverPoint(st, cand.Sub, cand.HitPos, out _)) { continue; }

                        remaining *= PredictSingleShieldAbsorption(st, damage * remaining, isEmp, isEnergy).OverflowRatio;
                    }
                }
                return Math.Clamp(remaining, 0f, 1f);
            }

            return cand.Shield != null
                ? PredictSingleShieldAbsorption(cand.Shield, damage, isEmp, isEnergy).OverflowRatio
                : 1.0f;
        }

        private static AbsorptionResult PredictSingleShieldAbsorption(
            ShieldRuntimeState st,
            float damage,
            bool isEmp,
            bool isEnergy)
        {
            var def = st.ShieldDef;
            float scaleMult = 1.0f;
            bool applyUnderwater = false;

            if (def.IsSubmarine)
            {
                scaleMult *= ShieldMath.ComputeFocusDamageMultiplier(def, st.FocusMode);
                if (st.OverchargeMode && def.SupportsOvercharge)
                {
                    scaleMult /= (1f + ShieldDefinitions.GlobalRules.OverchargeAbsorptionBonus);
                }
            }
            else
            {
                applyUnderwater = st.IsUnderwater && !def.UnderwaterSealed;
            }

            return ShieldMath.ComputeAbsorption(
                st.CurrentHp,
                damage,
                isEmp,
                isEnergy,
                ShieldDefinitions.GetEffectiveEmpMultiplier(def),
                def.EnergyMultiplier,
                applyUnderwater,
                frontBoostMult: Math.Max(0.1f, scaleMult));
        }
#endif

        // ---- Shared Helpers ----

        private static bool IsFriendlyAttackerToTeam(
            CharacterTeamType shieldTeam,
            Submarine? shieldSub,
            Character? attacker,
            Submarine? launchSub)
        {
            if (attacker != null)
            {
                if (attacker.IsFriendlyNPCTurnedHostile) { return false; }
                if (ShieldManagerHelpers.IsCharacterFriendlyToTeam(attacker, shieldTeam)) { return true; }
            }
            if (shieldSub != null && ReferenceEquals(launchSub, shieldSub)) { return true; }
            return launchSub != null && ShieldManagerHelpers.IsTeamFriendlyToTeam(launchSub.TeamID, shieldTeam);
        }

        private static bool IsFriendlyOutwardToTurret(
            Vector2 launchWorldPos,
            Vector2 hitPos,
            Vector2 vel,
            Vector2 turretPos,
            float turretRadiusPx,
            Submarine sub,
            ShieldRuntimeState turretState,
            Character? attacker,
            Submarine? launchSub,
            bool launchedFromTurret)
        {
            CharacterTeamType effectiveSubTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub, turretState);
            if (!IsFriendlyAttackerToTeam(effectiveSubTeam, sub, attacker, launchSub)) { return false; }
            if (launchedFromTurret && ReferenceEquals(launchSub, sub)) { return true; }
            if (ShieldMath.IsPointInsideCircle(launchWorldPos, turretPos, turretRadiusPx)) { return true; }

            if (ShieldMath.TryGetSubmarineRoundedBox(sub, ShieldDefinitions.Settings.OuterEnvelopePaddingPx, out ShieldMath.SubmarineEnvelope env))
            {
                bool insideSubEnv = ShieldMath.IsPointInsideRoundedBox(launchWorldPos, in env);
                if ((insideSubEnv || ReferenceEquals(launchSub, sub)) &&
                    ShieldMath.IsOutwardFriendlyShot(launchWorldPos, hitPos, vel, in env, insideSubEnv, true))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasOperationalCoreShield(Submarine sub)
        {
            var list = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item != null && !st.Item.Removed && st.IsOperational &&
                    st.ShieldDef.Category != ShieldCategory.SubmarineDirectional &&
                    ReferenceEquals(st.Item.Submarine, sub))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool AnyOperationalCoreShieldCoversPoint(Submarine sub, Vector2 hitWorldPos)
        {
            var list = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { continue; }
                if (ReferenceEquals(st.Item.Submarine, sub) &&
                    SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitWorldPos, out _))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsRayOccludedBeforeShield(
            Projectile proj,
            Vector2 startWorldPos,
            Vector2 shieldHitPos,
            Submarine? targetSub,
            bool originInsideEnvelope)
        {
            try
            {
                float rayLenPx = Vector2.Distance(startWorldPos, shieldHitPos);
                Vector2 worldDeltaSim = ConvertUnits.ToSimUnits(shieldHitPos - startWorldPos);
                Vector2 worldStartSim = ConvertUnits.ToSimUnits(startWorldPos);
                Vector2 worldEndSim = worldStartSim + worldDeltaSim;

                if (proj.Item.Submarine != null)
                {
                    Vector2 localStart = proj.Item.SimPosition;
                    if (HasBlockingHit(proj, proj.DoRayCast(localStart, localStart + worldDeltaSim, proj.Item.Submarine), targetSub, originInsideEnvelope, rayLenPx))
                    {
                        return true;
                    }
                }

                if (HasBlockingHit(proj, proj.DoRayCast(worldStartSim, worldEndSim, null), targetSub, originInsideEnvelope, rayLenPx))
                {
                    return true;
                }

                var subs = Submarine.Loaded;
                if (subs != null)
                {
                    for (int s = 0; s < subs.Count; s++)
                    {
                        var otherSub = subs[s];
                        if (otherSub == null || otherSub.Removed || ReferenceEquals(otherSub, proj.Item.Submarine)) { continue; }
                        if (!originInsideEnvelope && targetSub != null && ReferenceEquals(otherSub, targetSub)) { continue; }

                        if (HasBlockingHit(proj, proj.DoRayCast(worldStartSim - otherSub.SimPosition, worldEndSim - otherSub.SimPosition, otherSub), targetSub, originInsideEnvelope, rayLenPx))
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // Fail open (allow shield intercept) if raycast encounters an edge-case fixture
            }
            return false;
        }

        private static bool HasBlockingHit(
            Projectile proj,
            List<Projectile.HitscanResult>? hits,
            Submarine? targetSub,
            bool originInsideEnvelope,
            float rayLenPx)
        {
            if (hits == null || hits.Count == 0) { return false; }

            Character? shooter = proj.User ?? proj.Attacker;
            bool checkCharacters = originInsideEnvelope || proj.MaxTargetsToHit <= 1;

            for (int i = 0; i < hits.Count; i++)
            {
                var h = hits[i];
                if (rayLenPx > 16f)
                {
                    float distPx = h.Fraction * rayLenPx;
                    if (distPx <= 8f || (rayLenPx - distPx) <= 8f) { continue; }
                }
                else if (h.Fraction <= 0.01f || h.Fraction >= 0.985f)
                {
                    continue;
                }

                object? bodyUd = h.Fixture?.Body?.UserData;
                object? fixUd = h.Fixture?.UserData;
                if (bodyUd == null && fixUd == null) { continue; }

                if (ReferenceEquals(bodyUd, proj.Launcher) || ReferenceEquals(bodyUd, proj.Item)) { continue; }
                if (!originInsideEnvelope && targetSub != null && ReferenceEquals(h.Submarine, targetSub)) { continue; }

                if (bodyUd is Voronoi2.VoronoiCell) { return true; }

                // Solid non-platform structures
                Structure? hitStruct = bodyUd as Structure ?? fixUd as Structure;
                if (hitStruct != null && hitStruct.HasBody && !hitStruct.IsPlatform &&
                    (originInsideEnvelope || targetSub == null || !ReferenceEquals(hitStruct.Submarine, targetSub)))
                {
                    return true;
                }

                // Closed doors occlude hitscan beams before shields behind them
                if (bodyUd is Item doorItem &&
                    !ReferenceEquals(doorItem, proj.Item) &&
                    !ReferenceEquals(doorItem, proj.Launcher) &&
                    doorItem.GetComponent<Door>() is { IsOpen: false } &&
                    (originInsideEnvelope || targetSub == null || !ReferenceEquals(doorItem.Submarine, targetSub)))
                {
                    return true;
                }

                // Intervening submarine exterior body in world-space raycast
                if (bodyUd is Submarine hitSub &&
                    (originInsideEnvelope || targetSub == null || !ReferenceEquals(hitSub, targetSub)))
                {
                    return true;
                }

                // Non-shooter characters standing in front of a shield occlude non-piercing beams (and interior shots)
                if (checkCharacters)
                {
                    if (bodyUd is Limb limb && limb.character != null && !limb.character.Removed && !ReferenceEquals(limb.character, shooter))
                    {
                        return true;
                    }
                    if (bodyUd is Character ch && !ch.Removed && !ReferenceEquals(ch, shooter))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static void TerminateProjectileAt(Projectile proj, ProjectileTrack track, Vector2 hitWorldPos)
        {
            track.Intercepted = true;
            proj.impactQueue?.Clear();
            var item = proj.Item;
            if (item == null || item.Removed) { return; }

            try
            {
                Vector2 localHitPos = item.Submarine != null ? (hitWorldPos - item.Submarine.Position) : hitWorldPos;
                item.SetTransform(ConvertUnits.ToSimUnits(localHitPos), item.body?.Rotation ?? 0f, findNewHull: false, setPrevTransform: true, forceSubmarine: null);
                if (item.body != null)
                {
                    item.body.LinearVelocity = Vector2.Zero;
                    item.body.AngularVelocity = 0f;
                }
                proj.DisableProjectileCollisions();

                if (Entity.Spawner != null) { Entity.Spawner.AddItemToRemoveQueue(item); }
                else { item.Remove(); }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"TerminateProjectileAt fallback: {ex.Message}");
            }
        }

        private static void CaptureOriginalDamageMultipliers(Projectile proj, ProjectileTrack track)
        {
            if (track.DamageScaled) { return; }
            track.DamageScaled = true;
            track.HasOriginalAttackMultiplier = proj.Attack != null;
            if (proj.Attack != null) { track.OriginalAttackMultiplier = proj.Attack.DamageMultiplier; }
        }

        private static void RestoreOriginalDamageMultipliers(Projectile proj, ProjectileTrack track)
        {
            if (!track.DamageScaled) { return; }
            if (track.HasOriginalAttackMultiplier && proj.Attack != null)
            {
                proj.Attack.DamageMultiplier = track.OriginalAttackMultiplier;
            }
            track.DamageScaled = false;
            track.HasOriginalAttackMultiplier = false;
        }

        private static void ScaleProjectileRemainingDamage(Projectile proj, ProjectileTrack track, float overflowRatio)
        {
            CaptureOriginalDamageMultipliers(proj, track);
            if (proj.Attack != null) { proj.Attack.DamageMultiplier *= overflowRatio; }

            // Do NOT mutate se.explosions[e].Attack.DamageMultiplier: Explosion.Explode resets it to 1f internally
            // after ExplosionExplodePrefix runs, so mutating it would square ProjectileOverflowScale in ExplosionExplodePrefix.
            RecordPendingExplosionOverflow(proj.Item, overflowRatio);
        }

        private static void ExtractProjectileThreat(Projectile proj, out float rawDamage, out bool isEmp, out bool isEnergy)
        {
            rawDamage = 0f;
            isEmp = false;
            isEnergy = false;

            if (proj.Item != null && ShieldDefinitions.IsEnergyWeaponItem(proj.Item))
            {
                isEnergy = true;
                string id = proj.Item.Prefab?.Identifier.Value ?? string.Empty;
                if (id.IndexOf("emp", StringComparison.OrdinalIgnoreCase) >= 0) { isEmp = true; }
            }
            if (proj.Launcher != null && ShieldDefinitions.IsEnergyWeaponItem(proj.Launcher)) { isEnergy = true; }

            if (proj.Attack != null)
            {
                rawDamage = Math.Max(proj.Attack.StructureDamage, Math.Max(proj.Attack.ItemDamage, proj.Attack.GetTotalCharacterDamage()));
                SubmarineDamagePatches.ClassifyAttack(proj.Attack, out bool atkEmp, out bool atkEnergy);
                isEmp |= atkEmp;
                isEnergy |= atkEnergy;
            }

            foreach (var se in proj.GetStatusEffectsOfType(ActionType.OnImpact))
            {
                if (se?.explosions == null) { continue; }
                for (int e = 0; e < se.explosions.Count; e++)
                {
                    var exp = se.explosions[e];
                    if (exp == null) { continue; }
                    if (exp.EmpStrength > 0.01f)
                    {
                        isEmp = true;
                        isEnergy = true;
                        rawDamage = Math.Max(rawDamage, exp.EmpStrength * 100f);
                    }
                    if (exp.Attack != null)
                    {
                        float expDmg = Math.Max(exp.Attack.StructureDamage, Math.Max(exp.Attack.ItemDamage, exp.Attack.GetTotalCharacterDamage()));
                        rawDamage = Math.Max(rawDamage, expDmg);
                    }
                }
            }

            if (rawDamage <= 0.01f && (isEmp || isEnergy)) { rawDamage = 25f; }
        }
    }
}

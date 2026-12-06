using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Server-authoritative Harmony patches implementing true ~140 px outer-envelope interception
    /// for both physical projectiles (<see cref="Projectile.Update"/>) and hitscan lasers/beams
    /// (<see cref="Projectile.DoHitscan"/> — Pulse Laser, EMP Pulse Laser, Sarissa Cutting Laser),
    /// plus Sanctuary Deployable Dome interception with one-way outward friendly-fire passthrough.
    /// </summary>
    public static class ProjectileInterceptPatches
    {
        private sealed class ProjectileTrack
        {
            public Vector2 LaunchWorldPos;
            public Vector2 PrevWorldPos;
            public bool HasPrev;
            public bool Intercepted;
            public bool DamageScaled;
            public bool HasOriginalAttackMultiplier;
            public float OriginalAttackMultiplier;
            public List<(Attack Attack, float OriginalMultiplier)>? OriginalExplosionMultipliers;
        }

        private sealed class HitscanScaleState
        {
            public bool Scaled;
            public float OriginalMultiplier;
        }

        private static readonly ConditionalWeakTable<Projectile, ProjectileTrack> TrackTable =
            new ConditionalWeakTable<Projectile, ProjectileTrack>();

        internal static void ClearRuntimeCaches()
        {
            TrackTable.Clear();
        }

        public static void Register(Harmony harmony)
        {
            // 1. Projectile.Launch Postfix: record launchWorldPos & prevWorldPos
            var launchMethod = AccessTools.Method(
                typeof(Projectile),
                nameof(Projectile.Launch),
                new[] { typeof(Character), typeof(Vector2), typeof(float), typeof(float), typeof(float) });
            if (launchMethod != null)
            {
                harmony.Patch(
                    launchMethod,
                    postfix: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileLaunchPostfix)));
            }
            else
            {
                AegisShieldsMod.LogError("ProjectileInterceptPatches: failed to locate Projectile.Launch overload.");
            }

            // 2. Projectile.Update Prefix: swept-segment outer-envelope intercept for physical projectiles
            var updateMethod = AccessTools.Method(
                typeof(Projectile),
                nameof(Projectile.Update),
                new[] { typeof(float), typeof(Camera) });
            if (updateMethod != null)
            {
                harmony.Patch(
                    updateMethod,
                    prefix: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileUpdatePrefix)));
            }
            else
            {
                AegisShieldsMod.LogError("ProjectileInterceptPatches: failed to locate Projectile.Update(float, Camera).");
            }

            // 3. Projectile.DoHitscan Prefix (private method — patch by string name!)
            var hitscanMethod = AccessTools.Method(
                typeof(Projectile),
                "DoHitscan",
                new[] { typeof(Vector2) });
            if (hitscanMethod != null)
            {
                harmony.Patch(
                    hitscanMethod,
                    prefix: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileDoHitscanPrefix)),
                    finalizer: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileDoHitscanFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogError("ProjectileInterceptPatches: failed to locate Projectile.DoHitscan(Vector2).");
            }
        }

        // ---- 1. Projectile.Launch Postfix ----

        private static void ProjectileLaunchPostfix(Projectile __instance)
        {
            if (__instance?.Item == null || __instance.Item.Removed) { return; }

            // Restore any partial-penetration DamageMultiplier scaling before re-firing recoverable projectiles (harpoons/spears)
            if (TrackTable.TryGetValue(__instance, out var existingTrack))
            {
                RestoreOriginalDamageMultipliers(__instance, existingTrack);
            }

            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.ActiveDomes.Count == 0)
            {
                if (existingTrack != null)
                {
                    existingTrack.HasPrev = false;
                    existingTrack.Intercepted = false;
                }
                return;
            }

            var track = existingTrack ?? TrackTable.GetOrCreateValue(__instance);
            Vector2 worldPos = __instance.Item.WorldPosition;
            track.LaunchWorldPos = worldPos;
            track.PrevWorldPos = worldPos;
            track.HasPrev = true;
            track.Intercepted = false;
        }

        // ---- 2. Physical Projectile Swept Outer-Envelope Interception ----

        private static bool ProjectileUpdatePrefix(Projectile __instance, float deltaTime)
        {
            if (!AegisShieldsMod.IsAuthoritative) { return true; }
            if (__instance == null || !__instance.ProjectileActive || __instance.Hitscan) { return true; }

            var item = __instance.Item;
            if (item == null || item.Removed) { return true; }

            if (TrackTable.TryGetValue(__instance, out var existingTrack) && existingTrack.Intercepted)
            {
                return false;
            }

            // Fast early-out BEFORE allocating TrackTable entries or GetStatusEffectsOfType iterators
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.ActiveDomes.Count == 0)
            {
                return true;
            }

            var track = existingTrack ?? TrackTable.GetOrCreateValue(__instance);

            Vector2 currWorldPos = item.WorldPosition;
            if (!track.HasPrev)
            {
                track.LaunchWorldPos = currWorldPos;
                track.PrevWorldPos = currWorldPos;
                track.HasPrev = true;
                return true;
            }

            Vector2 p0 = track.PrevWorldPos;
            Vector2 p1 = currWorldPos;
            Vector2 vel = p1 - p0;

            // On first active frame (p0 == p1), project one-step velocity lookahead so high-speed rounds cannot tunnel
            if (vel.LengthSquared() < 0.25f && item.body != null && deltaTime > 0f)
            {
                Vector2 dispVel = ConvertUnits.ToDisplayUnits(item.body.LinearVelocity);
                if (dispVel.LengthSquared() > 1f)
                {
                    p1 = currWorldPos + dispVel * deltaTime;
                    vel = p1 - p0;
                }
            }

            track.PrevWorldPos = currWorldPos;

            if (vel.LengthSquared() < 0.01f) { return true; }

            ExtractProjectileThreat(__instance, out float rawDamage, out bool isEmp, out bool isEnergy);
            if (rawDamage <= 0.01f) { return true; }

            Character? attacker = __instance.User ?? __instance.Attacker;
            Submarine? launchSub = __instance.LaunchSub ?? __instance.Launcher?.Submarine;

            // 2a. Check nearby shielded Submarines & Outposts (~140 px padded outer envelope)
            var subMgr = SubmarineShieldManager.Instance;
            if (subMgr != null && TryFindEarliestSubmarineIntercept(
                subMgr,
                track.LaunchWorldPos,
                p0,
                p1,
                vel,
                attacker,
                launchSub,
                out Submarine? hitSub,
                out Vector2 subHitPos))
            {
                if (hitSub != null && subMgr.TryInterceptSubmarineAttack(
                    hitSub,
                    subHitPos,
                    track.LaunchWorldPos,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    isCrushDepth: false,
                    attacker,
                    out _,
                    out float overflow))
                {
                    if (overflow <= 0.001f)
                    {
                        TerminateProjectileAt(__instance, track, subHitPos);
                        return false;
                    }

                    if (overflow < 0.999f)
                    {
                        ScaleProjectileRemainingDamage(__instance, track, overflow);
                        // Continue checking in case a dome sits behind the collapsed sub shield
                        rawDamage *= overflow;
                    }
                }
            }

            // 2b. Check Sanctuary Deployable Domes (180 px radius, one-way outward friendly fire)
            var pMgr = PersonalShieldManager.Instance;
            if (pMgr != null && pMgr.TryInterceptDomeAttack(
                track.LaunchWorldPos,
                p0,
                p1,
                vel,
                rawDamage,
                isEmp,
                isEnergy,
                attacker,
                launchSub,
                out _,
                out Vector2 domeHitPos,
                out float domeOverflow))
            {
                if (domeOverflow <= 0.001f)
                {
                    TerminateProjectileAt(__instance, track, domeHitPos);
                    return false;
                }

                if (domeOverflow < 0.999f)
                {
                    ScaleProjectileRemainingDamage(__instance, track, domeOverflow);
                }
            }

            return true;
        }

        // ---- 3. Hitscan Outer-Envelope & Dome Interception (Pulse Laser / EMP Pulse Laser / Sarissa) ----

        private static bool ProjectileDoHitscanPrefix(
            Projectile __instance,
            Vector2 dir,
            out HitscanScaleState? __state)
        {
            __state = null;
            if (!AegisShieldsMod.IsAuthoritative) { return true; }
            if (__instance?.Item == null || __instance.Item.Removed) { return true; }
            if (dir.LengthSquared() < 1e-6f) { return true; }
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.ActiveDomes.Count == 0) { return true; }

            ExtractProjectileThreat(__instance, out float rawDamage, out bool isEmp, out bool isEnergy);
            if (rawDamage <= 0.01f) { return true; }

            Vector2 unitDir = Vector2.Normalize(dir);
            Vector2 startWorldPos = __instance.Item.WorldPosition;
            float maxRange = __instance.HitScanMaxRange > 10f ? __instance.HitScanMaxRange : 15000f;
            Vector2 endWorldPos = startWorldPos + unitDir * maxRange;

            Character? attacker = __instance.User ?? __instance.Attacker;
            Submarine? launchSub = __instance.LaunchSub ?? __instance.Launcher?.Submarine;

            // Find closest valid submarine shield envelope OR Sanctuary Dome hit along the hitscan ray
            float bestT = float.MaxValue;
            Submarine? bestSub = null;
            ShieldRuntimeState? bestDome = null;
            Vector2 bestHitPos = endWorldPos;

            var subMgr = SubmarineShieldManager.Instance;
            if (subMgr != null)
            {
                var subs = Submarine.Loaded;
                float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                if (subs != null)
                {
                    for (int i = 0; i < subs.Count; i++)
                    {
                        var sub = subs[i];
                        if (sub == null || sub.Removed || !subMgr.HasOperationalShield(sub)) { continue; }
                        if (!ShieldMath.TryGetSubmarineEnvelope(sub, padding, out Vector2 center, out float rx, out float ry)) { continue; }

                        if (!ShieldMath.TryIntersectRayEllipse(startWorldPos, unitDir, maxRange, center, rx, ry, out Vector2 hitPos, out float t))
                        {
                            continue;
                        }
                        if (t >= bestT) { continue; }

                        if (IsFriendlyOutwardToSub(startWorldPos, hitPos, unitDir, center, rx, ry, sub, attacker, launchSub))
                        {
                            continue;
                        }

                        if (!AnyOperationalShieldCoversPoint(subMgr, sub, hitPos))
                        {
                            continue;
                        }

                        bestT = t;
                        bestSub = sub;
                        bestDome = null;
                        bestHitPos = hitPos;
                    }
                }
            }

            // Also test Sanctuary Deployable Domes along the ray
            var domes = ShieldStateStore.ActiveDomes;
            if (domes.Count > 0)
            {
                for (int i = 0; i < domes.Count; i++)
                {
                    var dome = domes[i];
                    if (dome?.Item == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                    float radius = dome.DomeRadiusPx > 1f
                        ? dome.DomeRadiusPx
                        : (dome.ShieldDef.RadiusPx > 1f ? dome.ShieldDef.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx);
                    Vector2 center = dome.Item.WorldPosition;

                    if (!ShieldMath.TryIntersectRayCircle(startWorldPos, unitDir, maxRange, center, radius, out Vector2 hitPos, out float t))
                    {
                        continue;
                    }
                    if (t >= bestT) { continue; }

                    CharacterTeamType domeTeam = dome.Item.Submarine?.TeamID ?? CharacterTeamType.Team1;
                    bool isFriendly = (attacker != null && (attacker.TeamID == domeTeam || attacker.TeamID == CharacterTeamType.FriendlyNPC)) ||
                                      (launchSub != null && launchSub.TeamID == domeTeam);
                    bool originInside = ShieldMath.IsPointInsideCircle(startWorldPos, center, radius);

                    if (dome.ShieldDef.OneWayFriendlyFire &&
                        ShieldMath.IsOutwardFriendlyShot(startWorldPos, hitPos, unitDir, center, originInside, isFriendly))
                    {
                        continue;
                    }

                    bestT = t;
                    bestSub = null;
                    bestDome = dome;
                    bestHitPos = hitPos;
                }
            }

            if (bestSub == null && bestDome == null)
            {
                return true;
            }

            // Verify no solid terrain/wall occludes the ray BEFORE reaching the shield boundary
            if (IsRayOccludedBeforeShield(__instance, startWorldPos, bestHitPos, bestSub))
            {
                return true;
            }

            // Apply shield absorption
            float overflow = 1.0f;
            bool engaged = false;

            if (bestSub != null && subMgr != null)
            {
                engaged = subMgr.TryInterceptSubmarineAttack(
                    bestSub,
                    bestHitPos,
                    startWorldPos,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    isCrushDepth: false,
                    attacker,
                    out _,
                    out overflow);
            }
            else if (bestDome != null && PersonalShieldManager.Instance != null)
            {
                float angle = ShieldMath.VectorToAngleDeg(bestHitPos - bestDome.Item.WorldPosition);
                var res = PersonalShieldManager.Instance.ApplyDamageToShieldState(
                    bestDome,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    bestHitPos,
                    angle,
                    1.0f);
                engaged = res.Absorbed > 0f || res.Broke;
                overflow = res.OverflowRatio;
            }

            if (!engaged)
            {
                return true;
            }

            if (overflow <= 0.001f)
            {
                // Visually terminate the hitscan beam right on the outer shield boundary (Client-only method!)
#if CLIENT
                try
                {
                    Vector2 simStart = __instance.Item.SimPosition;
                    Vector2 simEnd = simStart + ConvertUnits.ToSimUnits(bestHitPos - startWorldPos);
                    __instance.LaunchProjSpecific(simStart, simEnd);
                }
                catch
                {
                    // Guard against visual-only exceptions
                }
#endif
                // Remove single-use hitscan bolt item cleanly
                __instance.DisableProjectileCollisions();
                if (Entity.Spawner != null)
                {
                    Entity.Spawner.AddItemToRemoveQueue(__instance.Item);
                }
                return false;
            }

            // Shield collapsed mid-beam: scale remaining beam damage by overflowRatio and let DoHitscan proceed
            if (overflow < 0.999f && __instance.Attack != null)
            {
                __state = new HitscanScaleState
                {
                    Scaled = true,
                    OriginalMultiplier = __instance.Attack.DamageMultiplier
                };
                __instance.Attack.DamageMultiplier *= overflow;
            }

            return true;
        }

        private static Exception? ProjectileDoHitscanFinalizer(
            Projectile __instance,
            HitscanScaleState? __state,
            Exception? __exception)
        {
            if (__state != null && __state.Scaled && __instance?.Attack != null)
            {
                __instance.Attack.DamageMultiplier = __state.OriginalMultiplier;
            }
            return __exception;
        }

        // ---- Helpers ----

        private static bool TryFindEarliestSubmarineIntercept(
            SubmarineShieldManager subMgr,
            Vector2 launchWorldPos,
            Vector2 p0,
            Vector2 p1,
            Vector2 vel,
            Character? attacker,
            Submarine? launchSub,
            out Submarine? hitSub,
            out Vector2 hitWorldPos)
        {
            hitSub = null;
            hitWorldPos = p1;

            var subs = Submarine.Loaded;
            if (subs == null || subs.Count == 0) { return false; }

            float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            float bestT = float.MaxValue;

            for (int i = 0; i < subs.Count; i++)
            {
                var sub = subs[i];
                if (sub == null || sub.Removed || !subMgr.HasOperationalShield(sub)) { continue; }
                if (!ShieldMath.TryGetSubmarineEnvelope(sub, padding, out Vector2 center, out float rx, out float ry)) { continue; }

                if (!ShieldMath.TryIntersectSegmentEllipse(p0, p1, center, rx, ry, out Vector2 candidateHit, out float t))
                {
                    continue;
                }
                if (t >= bestT) { continue; }

                if (IsFriendlyOutwardToSub(launchWorldPos, candidateHit, vel, center, rx, ry, sub, attacker, launchSub))
                {
                    continue;
                }

                if (!AnyOperationalShieldCoversPoint(subMgr, sub, candidateHit))
                {
                    continue;
                }

                bestT = t;
                hitSub = sub;
                hitWorldPos = candidateHit;
            }

            return hitSub != null;
        }

        private static bool IsFriendlyOutwardToSub(
            Vector2 launchWorldPos,
            Vector2 hitPos,
            Vector2 vel,
            Vector2 envCenter,
            float rx,
            float ry,
            Submarine sub,
            Character? attacker,
            Submarine? launchSub)
        {
            bool isFriendly =
                ReferenceEquals(launchSub, sub) ||
                (attacker != null && (attacker.TeamID == sub.TeamID || attacker.TeamID == CharacterTeamType.FriendlyNPC));

            if (!isFriendly) { return false; }

            bool originInside = ShieldMath.IsPointInsideEllipse(launchWorldPos, envCenter, rx, ry);
            return ShieldMath.IsOutwardFriendlyShot(launchWorldPos, hitPos, vel, envCenter, originInside, true);
        }

        private static bool AnyOperationalShieldCoversPoint(SubmarineShieldManager subMgr, Submarine sub, Vector2 hitWorldPos)
        {
            var list = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitWorldPos, out _))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsRayOccludedBeforeShield(Projectile proj, Vector2 startWorldPos, Vector2 shieldHitPos, Submarine? targetSub)
        {
            try
            {
                Vector2 simStart = proj.Item.SimPosition;
                Vector2 simEnd = simStart + ConvertUnits.ToSimUnits(shieldHitPos - startWorldPos);
                var hits = proj.DoRayCast(simStart, simEnd, proj.Item.Submarine);
                if (hits == null || hits.Count == 0) { return false; }

                for (int i = 0; i < hits.Count; i++)
                {
                    var h = hits[i];
                    if (h.Fraction <= 0.01f || h.Fraction >= 0.98f) { continue; }
                    object? ud = h.Fixture?.Body?.UserData;
                    if (ud == null) { continue; }

                    // Ignore hits on the launcher item itself or the target submarine we are already intercepting
                    if (ReferenceEquals(ud, proj.Launcher) || ReferenceEquals(ud, proj.Item)) { continue; }
                    if (targetSub != null && ReferenceEquals(h.Submarine, targetSub)) { continue; }

                    // Solid world geometry (Level / VoronoiCell / unrelated Structure) blocks the ray before the shield
                    if (ud is Structure s && s.HasBody && (targetSub == null || !ReferenceEquals(s.Submarine, targetSub)))
                    {
                        return true;
                    }
                    if (ud is Voronoi2.VoronoiCell)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Fail open (allow shield intercept) if raycast encounters an edge-case fixture
            }
            return false;
        }

        private static void TerminateProjectileAt(Projectile proj, ProjectileTrack track, Vector2 hitWorldPos)
        {
            track.Intercepted = true;
            var item = proj.Item;
            if (item == null || item.Removed) { return; }

            try
            {
                Vector2 simPos = ConvertUnits.ToSimUnits(hitWorldPos);
                float rot = item.body?.Rotation ?? 0f;
                item.SetTransform(simPos, rot, findNewHull: false, setPrevTransform: true, forceSubmarine: null);
                if (item.body != null)
                {
                    item.body.LinearVelocity = Vector2.Zero;
                    item.body.AngularVelocity = 0f;
                }
                proj.DisableProjectileCollisions();

                if (Entity.Spawner != null)
                {
                    Entity.Spawner.AddItemToRemoveQueue(item);
                }
                else
                {
                    item.Remove();
                }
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

            if (proj.Attack != null)
            {
                track.HasOriginalAttackMultiplier = true;
                track.OriginalAttackMultiplier = proj.Attack.DamageMultiplier;
            }
            else
            {
                track.HasOriginalAttackMultiplier = false;
            }

            track.OriginalExplosionMultipliers?.Clear();
            foreach (var se in proj.GetStatusEffectsOfType(ActionType.OnImpact))
            {
                if (se?.explosions == null) { continue; }
                for (int e = 0; e < se.explosions.Count; e++)
                {
                    var expAtk = se.explosions[e]?.Attack;
                    if (expAtk == null) { continue; }

                    track.OriginalExplosionMultipliers ??= new List<(Attack Attack, float OriginalMultiplier)>(2);
                    bool alreadyTracked = false;
                    for (int k = 0; k < track.OriginalExplosionMultipliers.Count; k++)
                    {
                        if (ReferenceEquals(track.OriginalExplosionMultipliers[k].Attack, expAtk))
                        {
                            alreadyTracked = true;
                            break;
                        }
                    }
                    if (!alreadyTracked)
                    {
                        track.OriginalExplosionMultipliers.Add((expAtk, expAtk.DamageMultiplier));
                    }
                }
            }
        }

        private static void RestoreOriginalDamageMultipliers(Projectile proj, ProjectileTrack track)
        {
            if (!track.DamageScaled) { return; }

            if (track.HasOriginalAttackMultiplier && proj.Attack != null)
            {
                proj.Attack.DamageMultiplier = track.OriginalAttackMultiplier;
            }

            if (track.OriginalExplosionMultipliers != null)
            {
                for (int i = 0; i < track.OriginalExplosionMultipliers.Count; i++)
                {
                    var (atk, origMult) = track.OriginalExplosionMultipliers[i];
                    if (atk != null)
                    {
                        atk.DamageMultiplier = origMult;
                    }
                }
                track.OriginalExplosionMultipliers.Clear();
            }

            track.DamageScaled = false;
            track.HasOriginalAttackMultiplier = false;
        }

        private static void ScaleProjectileRemainingDamage(Projectile proj, ProjectileTrack track, float overflowRatio)
        {
            CaptureOriginalDamageMultipliers(proj, track);

            if (proj.Attack != null)
            {
                proj.Attack.DamageMultiplier *= overflowRatio;
            }

            if (track.OriginalExplosionMultipliers != null)
            {
                for (int i = 0; i < track.OriginalExplosionMultipliers.Count; i++)
                {
                    var atk = track.OriginalExplosionMultipliers[i].Attack;
                    if (atk != null)
                    {
                        atk.DamageMultiplier *= overflowRatio;
                    }
                }
            }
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
            if (proj.Launcher != null && ShieldDefinitions.IsEnergyWeaponItem(proj.Launcher))
            {
                isEnergy = true;
            }

            if (proj.Attack != null)
            {
                float mult = proj.Attack.DamageMultiplier;
                float charDmg = proj.Attack.GetTotalCharacterDamage();
                rawDamage = Math.Max(proj.Attack.StructureDamage, Math.Max(proj.Attack.ItemDamage, charDmg)) * mult;

                if (proj.Attack.Afflictions != null)
                {
                    foreach (var kvp in proj.Attack.Afflictions)
                    {
                        var aff = kvp.Key;
                        if (aff?.Prefab == null) { continue; }
                        string aid = aff.Prefab.Identifier.Value;
                        string atype = aff.Prefab.AfflictionType.Value;
                        if (ShieldDefinitions.IsEmpAffliction(aid, atype))
                        {
                            isEmp = true;
                            isEnergy = true;
                        }
                        else if (ShieldDefinitions.IsEnergyAffliction(aid, atype))
                        {
                            isEnergy = true;
                        }
                    }
                }
            }

            // Inspect OnImpact StatusEffects for explosive warheads & EMP payloads (e.g., pulselaserbolt_emp, torpedoes, railguns)
            foreach (var se in proj.GetStatusEffectsOfType(ActionType.OnImpact))
            {
                if (se == null) { continue; }
                if (se.explosions != null)
                {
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
                            float expDmg = Math.Max(exp.Attack.StructureDamage, Math.Max(exp.Attack.ItemDamage, exp.Attack.GetTotalCharacterDamage())) *
                                           exp.Attack.DamageMultiplier;
                            rawDamage = Math.Max(rawDamage, expDmg);
                        }
                    }
                }
            }

            // Guarantee non-zero damage floor for active hostile bolts that carry only afflictions/stun
            if (rawDamage <= 0.01f && (isEmp || isEnergy))
            {
                rawDamage = 25f;
            }
        }
    }
}

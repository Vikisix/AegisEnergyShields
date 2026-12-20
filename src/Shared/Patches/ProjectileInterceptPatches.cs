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
    /// and handheld Aegis-IV straight hardlight barrier mid-flight interception.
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
            public List<(Attack Attack, float OriginalMultiplier)>? OriginalExplosionMultipliers;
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
            if (item == null || overflowRatio >= 0.999f) { return; }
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
            // 1a. Projectile.Launch Prefix: clear prior scaled flag so Launch()'s freshly assigned DamageMultiplier is preserved
            var launchMethod = FindProjectileLaunchMethod();
            if (launchMethod != null)
            {
                harmony.Patch(
                    launchMethod,
                    prefix: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileLaunchPrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ProjectileInterceptPatches: failed to locate Projectile.Launch overload.");
            }

            // 1b. Projectile.Use(Character, float, ...) Prefix: restore overflow scaling for re-fired recoverable projectiles launched via Use()
            var useMethod = FindProjectileUseMethod();
            if (useMethod != null)
            {
                harmony.Patch(
                    useMethod,
                    prefix: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileUsePrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ProjectileInterceptPatches: failed to locate Projectile.Use(Character, float, ...).");
            }

            // 1c. Projectile.DoLaunch(Vector2) Postfix: covers handheld Launch, turret Launch->Use, and thrown projectiles
            var doLaunchMethod = AccessTools.Method(
                typeof(Projectile),
                "DoLaunch",
                new[] { typeof(Vector2) });
            if (doLaunchMethod != null)
            {
                harmony.Patch(
                    doLaunchMethod,
                    postfix: new HarmonyMethod(typeof(ProjectileInterceptPatches), nameof(ProjectileDoLaunchPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("ProjectileInterceptPatches: failed to locate Projectile.DoLaunch(Vector2).");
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
                AegisShieldsMod.LogPatchLookupMiss("ProjectileInterceptPatches: failed to locate Projectile.Update(float, Camera).");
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
                AegisShieldsMod.LogPatchLookupMiss("ProjectileInterceptPatches: failed to locate Projectile.DoHitscan(Vector2).");
            }
        }

        // ---- 1. Projectile Launch / Use / DoLaunch Hooks ----

        private static void ProjectileLaunchPrefix(Projectile __instance)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }
            if (__instance.Item != null) { PendingExplosionOverflow.Remove(__instance.Item); }

            // Launch() immediately assigns Attack.DamageMultiplier = damageMultiplier for the new shot,
            // so clear DamageScaled here rather than clobbering it afterwards.
            if (TrackTable.TryGetValue(__instance, out var existingTrack))
            {
                existingTrack.DamageScaled = false;
                existingTrack.HasOriginalAttackMultiplier = false;
                existingTrack.OriginalExplosionMultipliers?.Clear();
            }
        }

        private static void ProjectileUsePrefix(Projectile __instance)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }
            if (__instance.Item != null) { PendingExplosionOverflow.Remove(__instance.Item); }

            // Recoverable projectiles re-fired directly via Use() (without Launch()) need their prior overflow scaling restored
            if (TrackTable.TryGetValue(__instance, out var existingTrack) && existingTrack.DamageScaled)
            {
                RestoreOriginalDamageMultipliers(__instance, existingTrack);
            }
        }

        private static bool HasAnyActivePersonalBarrier()
        {
            var personal = ShieldStateStore.ActivePersonalShields;
            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (st?.Item != null &&
                    !st.Item.Removed &&
                    st.IsOperational &&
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
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || __instance.Item.Removed) { return; }

            if (ShieldStateStore.ActiveSubShields.Count == 0 &&
                ShieldStateStore.ActiveDomes.Count == 0 &&
                ShieldStateStore.ActivePersonalShields.Count == 0)
            {
                if (TrackTable.TryGetValue(__instance, out var existing))
                {
                    existing.HasPrev = false;
                    existing.Intercepted = false;
                }
                return;
            }

            var track = TrackTable.GetOrCreateValue(__instance);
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
            if (__instance == null || __instance.Hitscan) { return true; }

            // Farseer physics steps before Projectile.Update: OnProjectileCollision disables ProjectileActive
            // and queues the hit into impactQueue. Keep checking when impactQueue is non-empty so fast rounds
            // crossing a shield and hitting a target in the same tick are still intercepted.
            if (!__instance.ProjectileActive && (__instance.impactQueue == null || __instance.impactQueue.Count == 0))
            {
                return true;
            }

            var item = __instance.Item;
            if (item == null || item.Removed) { return true; }

            if (TrackTable.TryGetValue(__instance, out var existingTrack) && existingTrack.Intercepted)
            {
                __instance.impactQueue?.Clear();
                return false;
            }

            // Fast early-out BEFORE allocating TrackTable entries or GetStatusEffectsOfType iterators
            bool hasPersonalBarrier = HasAnyActivePersonalBarrier();
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.ActiveDomes.Count == 0 && !hasPersonalBarrier)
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

            Character? attacker = __instance.User ?? __instance.Attacker;
            Submarine? launchSub = __instance.LaunchSub ?? __instance.Launcher?.Submarine;

            bool threatExtracted = false;
            float rawDamage = 0f;
            bool isEmp = false;
            bool isEnergy = false;

            // 2a. Multi-layer earliest-hit submarine interception:
            //     tests turret-anchored SubmarineDirectional umbrellas (circle+arc) AND whole-sub Submarine360/PhaseEmp
            //     envelopes, intercepting whichever surface the projectile crosses first!
            var subMgr = SubmarineShieldManager.Instance;
            if (subMgr != null && ShieldStateStore.ActiveSubShields.Count > 0)
            {
                List<ShieldRuntimeState>? hitTurrets = null;
                List<Submarine>? hitCoreSubs = null;
                float minT = 0f;

                for (int layer = 0; layer < 4; layer++)
                {
                    if (!TryFindEarliestSubmarineLayerIntercept(
                        track.LaunchWorldPos,
                        p0,
                        p1,
                        vel,
                        minT,
                        attacker,
                        launchSub,
                        hitTurrets,
                        hitCoreSubs,
                        out ShieldRuntimeState? hitTurret,
                        out float hitTurretAngle,
                        out Submarine? hitCoreSub,
                        out Vector2 subHitPos,
                        out float hitT))
                    {
                        break;
                    }

                    if (!threatExtracted)
                    {
                        ExtractProjectileThreat(__instance, out rawDamage, out isEmp, out isEnergy);
                        threatExtracted = true;
                        if (rawDamage <= 0.01f) { return true; }
                    }

                    float overflow = 1.0f;
                    bool engaged = false;

                    if (hitTurret != null)
                    {
                        hitTurrets ??= new List<ShieldRuntimeState>(2);
                        hitTurrets.Add(hitTurret);

                        var res = subMgr.ApplySubmarineShieldDamage(
                            hitTurret,
                            rawDamage,
                            isEmp,
                            isEnergy,
                            subHitPos,
                            hitTurretAngle);
                        engaged = res.Absorbed > 0f || res.Broke;
                        overflow = res.OverflowRatio;
                    }
                    else if (hitCoreSub != null)
                    {
                        hitCoreSubs ??= new List<Submarine>(2);
                        hitCoreSubs.Add(hitCoreSub);

                        engaged = TryInterceptSubmarineCoreEnvelope(
                            subMgr,
                            hitCoreSub,
                            subHitPos,
                            rawDamage,
                            isEmp,
                            isEnergy,
                            out overflow);
                    }

                    minT = Math.Max(minT, hitT - 1e-4f);
                    if (!engaged)
                    {
                        continue;
                    }

                    if (overflow <= 0.001f)
                    {
                        TerminateProjectileAt(__instance, track, subHitPos);
                        return false;
                    }

                    if (overflow < 0.999f)
                    {
                        ScaleProjectileRemainingDamage(__instance, track, overflow);
                        // Continue checking in case a 360 Core, overlapping turret, or Sanctuary Dome sits behind
                        rawDamage *= overflow;
                    }
                }
            }

            // 2b. Check Sanctuary Deployable Domes (adjustable 100-280 px radius, one-way outward friendly fire)
            var pMgr = PersonalShieldManager.Instance;
            if (pMgr != null && ShieldStateStore.ActiveDomes.Count > 0 && HasCandidateDomeIntersection(p0, p1))
            {
                if (!threatExtracted)
                {
                    ExtractProjectileThreat(__instance, out rawDamage, out isEmp, out isEnergy);
                    threatExtracted = true;
                    if (rawDamage <= 0.01f) { return true; }
                }

                if (pMgr.TryInterceptDomeAttack(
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
                        rawDamage *= domeOverflow;
                    }
                }
            }

            // 2c. Check actively raised handheld Aegis-IV straight barriers & Heavy Bulwark prosthetic arcs
            if (pMgr != null && hasPersonalBarrier &&
                HasCandidatePersonalBarrierIntersection(track.LaunchWorldPos, p0, p1, vel, attacker, launchSub))
            {
                if (!threatExtracted)
                {
                    ExtractProjectileThreat(__instance, out rawDamage, out isEmp, out isEnergy);
                    if (rawDamage <= 0.01f) { return true; }
                }

                if (pMgr.TryInterceptPersonalBarrierAttack(
                    p0,
                    p1,
                    vel,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    attacker,
                    out _,
                    out Vector2 barrierHitPos,
                    out float barrierOverflow,
                    track.LaunchWorldPos,
                    launchSub))
                {
                    if (barrierOverflow <= 0.001f)
                    {
                        TerminateProjectileAt(__instance, track, barrierHitPos);
                        return false;
                    }

                    if (barrierOverflow < 0.999f)
                    {
                        ScaleProjectileRemainingDamage(__instance, track, barrierOverflow);
                    }
                }
            }

            return true;
        }

        private static bool HasCandidatePersonalBarrierIntersection(
            Vector2 launchPos,
            Vector2 p0,
            Vector2 p1,
            Vector2 vel,
            Character? attacker,
            Submarine? launchSub)
        {
            var personal = ShieldStateStore.ActivePersonalShields;
            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (PersonalShieldManager.TryResolveActiveStraightBarrier(
                        st,
                        attacker,
                        vel,
                        out _,
                        out Vector2 faceCenter,
                        out _,
                        out Vector2 edgeAxis,
                        out float barrierHalfH))
                {
                    float halfSpan = barrierHalfH + 6f;
                    Vector2 segA = faceCenter - edgeAxis * halfSpan;
                    Vector2 segB = faceCenter + edgeAxis * halfSpan;
                    if (ShieldMath.TryIntersectSegments(p0, p1, segA, segB, out _, out _))
                    {
                        return true;
                    }
                    continue;
                }

                if (PersonalShieldManager.TryResolveActiveProstheticBulwark(
                        st,
                        attacker,
                        out Character? bearer,
                        out _,
                        out Vector2 arcCenter,
                        out Vector2 aimDir,
                        out float facingDeg,
                        out float radiusPx,
                        out float arcWidthDeg) &&
                    bearer != null)
                {
                    if (!ShieldMath.TryIntersectSegmentTurretArc(
                            p0,
                            p1,
                            arcCenter,
                            radiusPx,
                            facingDeg,
                            arcWidthDeg,
                            out Vector2 candidateHit,
                            out _,
                            out _))
                    {
                        continue;
                    }

                    bool isFriendly = PersonalShieldManager.IsFriendlyToBearer(bearer, attacker, launchSub);
                    if (st.ShieldDef.OneWayFriendlyFire &&
                        ShieldMath.IsOutwardFriendlyBulwarkShot(
                            launchPos,
                            candidateHit,
                            vel,
                            arcCenter,
                            aimDir,
                            radiusPx,
                            isFriendly))
                    {
                        continue;
                    }

                    return true;
                }
            }
            return false;
        }

        private static bool HasCandidateDomeIntersection(Vector2 p0, Vector2 p1)
        {
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }
                float radius = dome.DomeRadiusPx > 1f
                    ? dome.DomeRadiusPx
                    : (dome.ShieldDef.RadiusPx > 1f ? dome.ShieldDef.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx);
                if (ShieldMath.TryIntersectSegmentCircle(p0, p1, dome.Item.WorldPosition, radius, out _, out _))
                {
                    return true;
                }
            }
            return false;
        }

        // ---- 3. Hitscan Outer-Envelope & Dome Interception (Pulse Laser / EMP Pulse Laser / Sarissa) ----

        private static bool ProjectileDoHitscanPrefix(
            Projectile __instance,
            Vector2 dir,
            out HitscanScaleState? __state)
        {
            __state = null;
            if (__instance?.Item == null || __instance.Item.Removed) { return true; }
            if (dir.LengthSquared() < 1e-6f) { return true; }
            bool hasPersonalBarrier = HasAnyActivePersonalBarrier();
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.ActiveDomes.Count == 0 && !hasPersonalBarrier) { return true; }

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

            // Find closest valid submarine Core envelope, turret-local directional umbrella,
            // Sanctuary Dome, or raised Aegis-IV straight barrier along the hitscan ray.
            float bestT = float.MaxValue;
            Submarine? bestSub = null;
            ShieldRuntimeState? bestSubTurret = null;
            float bestSubTurretAngle = 0f;
            ShieldRuntimeState? bestDome = null;
            ShieldRuntimeState? bestPersonalBarrier = null;
            float bestPersonalHitAngleDeg = 0f;
            Vector2 bestHitPos = endWorldPos;
            bool bestOriginInside = false;

            var subMgr = SubmarineShieldManager.Instance;
            if (ShieldStateStore.ActiveSubShields.Count > 0)
            {
                // 3a. Whole-submarine 360 / Phase-EMP Core adaptive rounded-box envelopes
                var subs = Submarine.Loaded;
                float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                if (subs != null)
                {
                    for (int i = 0; i < subs.Count; i++)
                    {
                        var sub = subs[i];
                        if (sub == null || sub.Removed || !HasOperationalCoreShield(sub)) { continue; }
                        if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out ShieldMath.SubmarineEnvelope env)) { continue; }

                        if (!ShieldMath.TryIntersectRayRoundedBox(startWorldPos, unitDir, maxRange, in env, out Vector2 hitPos, out float t, out _))
                        {
                            continue;
                        }
                        if (t >= bestT) { continue; }

                        bool originInside = ShieldMath.IsPointInsideRoundedBox(startWorldPos, in env);
                        if (IsFriendlyOutwardToSub(startWorldPos, hitPos, unitDir, in env, sub, attacker, launchSub))
                        {
                            continue;
                        }

                        if (!AnyOperationalCoreShieldCoversPoint(sub, hitPos))
                        {
                            continue;
                        }

                        bestT = t;
                        bestSub = sub;
                        bestSubTurret = null;
                        bestDome = null;
                        bestPersonalBarrier = null;
                        bestHitPos = hitPos;
                        bestOriginInside = originInside;
                    }
                }

                // 3b. Turret-anchored local directional umbrellas (SubmarineDirectional emitters & retrofits)
                var subShields = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional) { continue; }
                    var ownerSub = st.Item.Submarine;
                    if (ownerSub == null || ownerSub.Removed) { continue; }

                    SubmarineShieldManager.GetTurretMountLimits(
                        st,
                        out _,
                        out _,
                        out float effectiveArcDeg,
                        out float localRadiusPx);
                    Vector2 turretPos = st.Item.WorldPosition;

                    if (!ShieldMath.TryIntersectRayTurretArc(
                        startWorldPos,
                        unitDir,
                        maxRange,
                        turretPos,
                        localRadiusPx,
                        st.FacingAngleDeg,
                        effectiveArcDeg,
                        out Vector2 hitPos,
                        out float distPx,
                        out float hitAngleDeg))
                    {
                        continue;
                    }

                    if (distPx >= bestT) { continue; }

                    if (IsFriendlyOutwardToTurret(
                        startWorldPos,
                        hitPos,
                        unitDir,
                        turretPos,
                        localRadiusPx,
                        ownerSub,
                        attacker,
                        launchSub))
                    {
                        continue;
                    }

                    bestT = distPx;
                    bestSub = null;
                    bestSubTurret = st;
                    bestSubTurretAngle = hitAngleDeg;
                    bestDome = null;
                    bestPersonalBarrier = null;
                    bestHitPos = hitPos;
                    bestOriginInside = false;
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

                    CharacterTeamType domeTeam = PersonalShieldManager.ResolveDomeOwnerTeam(dome);
                    bool isFriendly = (attacker != null && (attacker.TeamID == domeTeam || (domeTeam == CharacterTeamType.Team1 && attacker.TeamID == CharacterTeamType.FriendlyNPC))) ||
                                      (launchSub != null && launchSub.TeamID == domeTeam);
                    bool originInside = ShieldMath.IsPointInsideCircle(startWorldPos, center, radius);

                    if (dome.ShieldDef.OneWayFriendlyFire &&
                        ShieldMath.IsOutwardFriendlyShot(startWorldPos, hitPos, unitDir, center, radius, radius, originInside, isFriendly))
                    {
                        continue;
                    }

                    bestT = t;
                    bestSub = null;
                    bestSubTurret = null;
                    bestDome = dome;
                    bestPersonalBarrier = null;
                    bestHitPos = hitPos;
                    bestOriginInside = originInside;
                }
            }

            // Also test actively raised handheld Aegis-IV straight barriers & Heavy Bulwark prosthetic arcs along the hitscan ray
            if (hasPersonalBarrier)
            {
                var personal = ShieldStateStore.ActivePersonalShields;
                for (int i = 0; i < personal.Count; i++)
                {
                    var st = personal[i];
                    if (PersonalShieldManager.TryResolveActiveStraightBarrier(
                            st,
                            attacker,
                            unitDir,
                            out _,
                            out Vector2 faceCenter,
                            out Vector2 forward,
                            out Vector2 edgeAxis,
                            out float barrierHalfH))
                    {
                        float halfSpan = barrierHalfH + 6f;
                        Vector2 segA = faceCenter - edgeAxis * halfSpan;
                        Vector2 segB = faceCenter + edgeAxis * halfSpan;
                        if (ShieldMath.TryIntersectSegments(startWorldPos, endWorldPos, segA, segB, out Vector2 hitPos, out float tNorm))
                        {
                            // Convert normalized segment parameter [0, 1] into pixel distance [0, maxRange] to match bestT units
                            float tDist = tNorm * maxRange;
                            if (tDist < bestT)
                            {
                                bestT = tDist;
                                bestSub = null;
                                bestSubTurret = null;
                                bestDome = null;
                                bestPersonalBarrier = st;
                                bestPersonalHitAngleDeg = ShieldMath.VectorToAngleDeg(forward);
                                bestHitPos = hitPos;
                                bestOriginInside = false;
                            }
                        }
                        continue;
                    }

                    if (PersonalShieldManager.TryResolveActiveProstheticBulwark(
                            st,
                            attacker,
                            out Character? bearer,
                            out _,
                            out Vector2 arcCenter,
                            out Vector2 aimDir,
                            out float facingDeg,
                            out float radiusPx,
                            out float arcWidthDeg) &&
                        bearer != null)
                    {
                        if (!ShieldMath.TryIntersectRayTurretArc(
                                startWorldPos,
                                unitDir,
                                maxRange,
                                arcCenter,
                                radiusPx,
                                facingDeg,
                                arcWidthDeg,
                                out Vector2 hitPos,
                                out float distPx,
                                out float hitAngleDeg))
                        {
                            continue;
                        }

                        if (distPx >= bestT) { continue; }

                        bool isFriendly = PersonalShieldManager.IsFriendlyToBearer(bearer, attacker, launchSub);
                        if (st.ShieldDef.OneWayFriendlyFire &&
                            ShieldMath.IsOutwardFriendlyBulwarkShot(
                                startWorldPos,
                                hitPos,
                                unitDir,
                                arcCenter,
                                aimDir,
                                radiusPx,
                                isFriendly))
                        {
                            continue;
                        }

                        bestT = distPx;
                        bestSub = null;
                        bestSubTurret = null;
                        bestDome = null;
                        bestPersonalBarrier = st;
                        bestPersonalHitAngleDeg = hitAngleDeg;
                        bestHitPos = hitPos;
                        bestOriginInside = false;
                    }
                }
            }

            if (bestSub == null && bestSubTurret == null && bestDome == null && bestPersonalBarrier == null)
            {
                return true;
            }

            // Verify no solid terrain/wall/character occludes the ray BEFORE reaching the shield boundary
            if (IsRayOccludedBeforeShield(__instance, startWorldPos, bestHitPos, bestSub, bestOriginInside))
            {
                return true;
            }

            ExtractProjectileThreat(__instance, out float rawDamage, out bool isEmp, out bool isEnergy);
            if (rawDamage <= 0.01f) { return true; }

#if CLIENT
            // Remote MP clients: read-only geometric clip so laser beams visually stop at operational synced shields
            // without mutating authoritative HP or removing server-owned entities.
            if (!isAuthoritative)
            {
                float syncedHp = 0f;
                if (bestSub != null)
                {
                    var list = ShieldStateStore.ActiveSubShields;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var st = list[i];
                        if (st?.Item != null && !st.Item.Removed && st.IsOperational &&
                            st.ShieldDef.Category != ShieldCategory.SubmarineDirectional &&
                            ReferenceEquals(st.Item.Submarine, bestSub) &&
                            SubmarineShieldManager.DoesShieldCoverPoint(st, bestSub, bestHitPos, out _))
                        {
                            syncedHp += st.CurrentHp;
                        }
                    }
                }
                else if (bestSubTurret != null)
                {
                    syncedHp = bestSubTurret.CurrentHp;
                }
                else if (bestDome != null)
                {
                    syncedHp = bestDome.CurrentHp;
                }
                else if (bestPersonalBarrier != null)
                {
                    syncedHp = bestPersonalBarrier.CurrentHp;
                }

                if (syncedHp >= rawDamage * 0.5f)
                {
                    try
                    {
                        __instance.LaunchProjSpecific(startWorldPos, bestHitPos);
                        if (__instance.HitScanCount <= 1 || __instance.currentHitScanIndex >= __instance.HitScanCount - 1)
                        {
                            __instance.HideItem();
                        }
                    }
                    catch { }
                    return false;
                }
                return true;
            }
#endif

            // Apply authoritative shield absorption
            float overflow = 1.0f;
            bool engaged = false;

            if (bestSub != null && subMgr != null)
            {
                engaged = TryInterceptSubmarineCoreEnvelope(
                    subMgr,
                    bestSub,
                    bestHitPos,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    out overflow);
            }
            else if (bestSubTurret != null && subMgr != null)
            {
                var res = subMgr.ApplySubmarineShieldDamage(
                    bestSubTurret,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    bestHitPos,
                    bestSubTurretAngle);
                engaged = res.Absorbed > 0f || res.Broke;
                overflow = res.OverflowRatio;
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
            else if (bestPersonalBarrier != null && PersonalShieldManager.Instance != null)
            {
                var res = PersonalShieldManager.Instance.ApplyDamageToShieldState(
                    bestPersonalBarrier,
                    rawDamage,
                    isEmp,
                    isEnergy,
                    bestHitPos,
                    bestPersonalHitAngleDeg,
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
                // Visually terminate the hitscan beam right on the outer shield boundary (world display units!)
#if CLIENT
                try
                {
                    __instance.LaunchProjSpecific(startWorldPos, bestHitPos);
                }
                catch
                {
                    // Guard against visual-only exceptions
                }
#endif
                // Remove single-use hitscan bolt item cleanly (preserve remaining rays when HitScanCount > 1)
                bool isLastRay = __instance.HitScanCount <= 1 || __instance.currentHitScanIndex >= __instance.HitScanCount - 1;
                if (isLastRay)
                {
                    __instance.DisableProjectileCollisions();
                    if (Entity.Spawner != null)
                    {
                        Entity.Spawner.AddItemToRemoveQueue(__instance.Item);
                    }
                    else
                    {
                        __instance.Item.Remove();
                    }
                }
                return false;
            }

            // Shield collapsed mid-beam: scale Attack AND OnImpact Explosion DamageMultipliers by overflowRatio
            if (overflow < 0.999f)
            {
                var scaleState = new HitscanScaleState { Scaled = true };
                if (__instance.Attack != null)
                {
                    scaleState.OriginalMultiplier = __instance.Attack.DamageMultiplier;
                    __instance.Attack.DamageMultiplier *= overflow;
                }

                foreach (var se in __instance.GetStatusEffectsOfType(ActionType.OnImpact))
                {
                    if (se?.explosions == null) { continue; }
                    for (int e = 0; e < se.explosions.Count; e++)
                    {
                        var expAtk = se.explosions[e]?.Attack;
                        if (expAtk == null) { continue; }
                        scaleState.OriginalExplosionMultipliers ??= new List<(Attack, float)>(2);
                        bool dup = false;
                        for (int k = 0; k < scaleState.OriginalExplosionMultipliers.Count; k++)
                        {
                            if (ReferenceEquals(scaleState.OriginalExplosionMultipliers[k].Attack, expAtk))
                            {
                                dup = true;
                                break;
                            }
                        }
                        if (!dup)
                        {
                            scaleState.OriginalExplosionMultipliers.Add((expAtk, expAtk.DamageMultiplier));
                            expAtk.DamageMultiplier *= overflow;
                        }
                    }
                }

                RecordPendingExplosionOverflow(__instance.Item, overflow);
                __state = scaleState;
            }

            return true;
        }

        private static Exception? ProjectileDoHitscanFinalizer(
            Projectile __instance,
            HitscanScaleState? __state,
            Exception? __exception)
        {
            if (__state != null && __state.Scaled)
            {
                if (__instance?.Attack != null)
                {
                    __instance.Attack.DamageMultiplier = __state.OriginalMultiplier;
                }
                if (__state.OriginalExplosionMultipliers != null)
                {
                    for (int i = 0; i < __state.OriginalExplosionMultipliers.Count; i++)
                    {
                        var (atk, orig) = __state.OriginalExplosionMultipliers[i];
                        if (atk != null) { atk.DamageMultiplier = orig; }
                    }
                }
            }
            return __exception;
        }

        // ---- Helpers ----

        private static bool TryFindEarliestSubmarineLayerIntercept(
            Vector2 launchWorldPos,
            Vector2 p0,
            Vector2 p1,
            Vector2 vel,
            float minT,
            Character? attacker,
            Submarine? launchSub,
            List<ShieldRuntimeState>? skipTurrets,
            List<Submarine>? skipCoreSubs,
            out ShieldRuntimeState? hitTurret,
            out float hitTurretAngle,
            out Submarine? hitCoreSub,
            out Vector2 hitWorldPos,
            out float hitT)
        {
            hitTurret = null;
            hitTurretAngle = 0f;
            hitCoreSub = null;
            hitWorldPos = p1;
            hitT = float.MaxValue;

            float bestT = float.MaxValue;

            // 1. Test turret-anchored SubmarineDirectional umbrellas (finite local circle + arc)
            var subShields = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subShields.Count; i++)
            {
                var st = subShields[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional) { continue; }
                var ownerSub = st.Item.Submarine;
                if (ownerSub == null || ownerSub.Removed) { continue; }
                if (skipTurrets != null && skipTurrets.Contains(st)) { continue; }

                SubmarineShieldManager.GetTurretMountLimits(
                    st,
                    out _,
                    out _,
                    out float effectiveArcDeg,
                    out float localRadiusPx);
                Vector2 turretPos = st.Item.WorldPosition;

                if (!ShieldMath.TryIntersectSegmentTurretArc(
                    p0,
                    p1,
                    turretPos,
                    localRadiusPx,
                    st.FacingAngleDeg,
                    effectiveArcDeg,
                    out Vector2 candidateHit,
                    out float t,
                    out float hitAngleDeg))
                {
                    continue;
                }

                if (t < minT || t >= bestT) { continue; }

                if (IsFriendlyOutwardToTurret(
                    launchWorldPos,
                    candidateHit,
                    vel,
                    turretPos,
                    localRadiusPx,
                    ownerSub,
                    attacker,
                    launchSub))
                {
                    continue;
                }

                bestT = t;
                hitTurret = st;
                hitTurretAngle = hitAngleDeg;
                hitCoreSub = null;
                hitWorldPos = candidateHit;
            }

            // 2. Test whole-submarine Submarine360 / SubmarinePhaseEmp adaptive rounded-box envelopes (never directional turrets!)
            var subs = Submarine.Loaded;
            if (subs != null && subs.Count > 0)
            {
                float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                for (int i = 0; i < subs.Count; i++)
                {
                    var sub = subs[i];
                    if (sub == null || sub.Removed) { continue; }
                    if (skipCoreSubs != null && skipCoreSubs.Contains(sub)) { continue; }
                    if (!HasOperationalCoreShield(sub)) { continue; }
                    if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out ShieldMath.SubmarineEnvelope env)) { continue; }

                    if (!ShieldMath.TryIntersectSegmentRoundedBox(p0, p1, in env, out Vector2 candidateHit, out float t, out _))
                    {
                        continue;
                    }
                    if (t < minT || t >= bestT) { continue; }

                    if (IsFriendlyOutwardToSub(launchWorldPos, candidateHit, vel, in env, sub, attacker, launchSub))
                    {
                        continue;
                    }

                    if (!AnyOperationalCoreShieldCoversPoint(sub, candidateHit))
                    {
                        continue;
                    }

                    bestT = t;
                    hitTurret = null;
                    hitTurretAngle = 0f;
                    hitCoreSub = sub;
                    hitWorldPos = candidateHit;
                }
            }

            hitT = bestT;
            return hitTurret != null || hitCoreSub != null;
        }

        private static bool TryInterceptSubmarineCoreEnvelope(
            SubmarineShieldManager subMgr,
            Submarine sub,
            Vector2 hitWorldPos,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            out float overflowRatio)
        {
            overflowRatio = 1.0f;
            if (sub == null || sub.Removed || rawDamage <= 0f) { return false; }

            var list = ShieldStateStore.ActiveSubShields;
            List<(ShieldRuntimeState State, float Angle, int Priority)>? candidates = null;

            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (!SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitWorldPos, out float angle)) { continue; }

                int priority = (isEmp || isEnergy) && st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp
                    ? 0
                    : (st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp ? 1 : 2);
                candidates ??= new List<(ShieldRuntimeState, float, int)>(2);
                candidates.Add((st, angle, priority));
            }

            if (candidates == null || candidates.Count == 0)
            {
                return false;
            }

            if (candidates.Count > 1)
            {
                candidates.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            }

            float remainingRatio = 1.0f;
            bool anyAbsorbed = false;
            for (int i = 0; i < candidates.Count && remainingRatio > 0.0001f; i++)
            {
                var (st, angle, _) = candidates[i];
                var res = subMgr.ApplySubmarineShieldDamage(st, rawDamage * remainingRatio, isEmp, isEnergy, hitWorldPos, angle);
                if (res.Absorbed > 0f || res.Broke)
                {
                    anyAbsorbed = true;
                    remainingRatio *= res.OverflowRatio;
                }
            }

            overflowRatio = anyAbsorbed ? Math.Clamp(remainingRatio, 0f, 1f) : 1.0f;
            return anyAbsorbed;
        }

        private static bool IsFriendlyOutwardToTurret(
            Vector2 launchWorldPos,
            Vector2 hitPos,
            Vector2 vel,
            Vector2 turretPos,
            float turretRadiusPx,
            Submarine sub,
            Character? attacker,
            Submarine? launchSub)
        {
            bool isFriendly =
                ReferenceEquals(launchSub, sub) ||
                (attacker != null &&
                 (attacker.TeamID == sub.TeamID ||
                  (sub.TeamID == CharacterTeamType.Team1 && attacker.TeamID == CharacterTeamType.FriendlyNPC)));

            if (!isFriendly) { return false; }

            // Friendly shots originating inside this turret's local umbrella pass outward freely
            if (ShieldMath.IsPointInsideCircle(launchWorldPos, turretPos, turretRadiusPx))
            {
                return true;
            }

            // Friendly turret/crew shots launched from the same submarine heading outward away from the sub hull pass freely
            float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            if (ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out ShieldMath.SubmarineEnvelope env))
            {
                bool insideSubEnv = ShieldMath.IsPointInsideRoundedBox(launchWorldPos, in env);
                if (insideSubEnv || ReferenceEquals(launchSub, sub))
                {
                    if (ShieldMath.IsOutwardFriendlyShot(launchWorldPos, hitPos, vel, in env, insideSubEnv, true))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsFriendlyOutwardToSub(
            Vector2 launchWorldPos,
            Vector2 hitPos,
            Vector2 vel,
            in ShieldMath.SubmarineEnvelope env,
            Submarine sub,
            Character? attacker,
            Submarine? launchSub)
        {
            bool isFriendly =
                ReferenceEquals(launchSub, sub) ||
                (attacker != null &&
                 (attacker.TeamID == sub.TeamID ||
                  (sub.TeamID == CharacterTeamType.Team1 && attacker.TeamID == CharacterTeamType.FriendlyNPC)));

            if (!isFriendly) { return false; }

            bool originInside = ShieldMath.IsPointInsideRoundedBox(launchWorldPos, in env);
            return ShieldMath.IsOutwardFriendlyShot(launchWorldPos, hitPos, vel, in env, originInside, true);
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
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitWorldPos, out _))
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
                Vector2 worldDeltaSim = ConvertUnits.ToSimUnits(shieldHitPos - startWorldPos);
                Vector2 worldStartSim = ConvertUnits.ToSimUnits(startWorldPos);
                Vector2 worldEndSim = worldStartSim + worldDeltaSim;

                // 1. Local submarine space (if fired inside a sub)
                if (proj.Item.Submarine != null)
                {
                    Vector2 localStart = proj.Item.SimPosition;
                    Vector2 localEnd = localStart + worldDeltaSim;
                    if (HasBlockingHit(proj, proj.DoRayCast(localStart, localEnd, proj.Item.Submarine), targetSub, originInsideEnvelope))
                    {
                        return true;
                    }
                }

                // 2. World space (terrain VoronoiCells, exterior submarine hulls, monsters in open water)
                if (HasBlockingHit(proj, proj.DoRayCast(worldStartSim, worldEndSim, null), targetSub, originInsideEnvelope))
                {
                    return true;
                }

                // 3. Other loaded submarines (intervening subs/wrecks/outposts)
                var subs = Submarine.Loaded;
                if (subs != null)
                {
                    for (int s = 0; s < subs.Count; s++)
                    {
                        var otherSub = subs[s];
                        if (otherSub == null || otherSub.Removed || ReferenceEquals(otherSub, proj.Item.Submarine)) { continue; }
                        if (!originInsideEnvelope && targetSub != null && ReferenceEquals(otherSub, targetSub)) { continue; }

                        Vector2 subStart = worldStartSim - otherSub.SimPosition;
                        Vector2 subEnd = worldEndSim - otherSub.SimPosition;
                        if (HasBlockingHit(proj, proj.DoRayCast(subStart, subEnd, otherSub), targetSub, originInsideEnvelope))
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
            bool originInsideEnvelope)
        {
            if (hits == null || hits.Count == 0) { return false; }

            Character? shooter = proj.User ?? proj.Attacker;
            for (int i = 0; i < hits.Count; i++)
            {
                var h = hits[i];
                if (h.Fraction <= 0.01f || h.Fraction >= 0.985f) { continue; }

                object? bodyUd = h.Fixture?.Body?.UserData;
                object? fixUd = h.Fixture?.UserData;
                if (bodyUd == null && fixUd == null) { continue; }

                if (ReferenceEquals(bodyUd, proj.Launcher) || ReferenceEquals(bodyUd, proj.Item)) { continue; }
                if (!originInsideEnvelope && targetSub != null && ReferenceEquals(h.Submarine, targetSub)) { continue; }

                // Solid level terrain always occludes
                if (bodyUd is Voronoi2.VoronoiCell) { return true; }

                // Solid structures (both sub-space Body.UserData and world-space Fixture.UserData on Submarine bodies)
                Structure? hitStruct = bodyUd as Structure ?? fixUd as Structure;
                if (hitStruct != null && hitStruct.HasBody)
                {
                    if (originInsideEnvelope || targetSub == null || !ReferenceEquals(hitStruct.Submarine, targetSub))
                    {
                        return true;
                    }
                }

                // Intervening submarine exterior body in world-space raycast
                if (bodyUd is Submarine hitSub)
                {
                    if (originInsideEnvelope || targetSub == null || !ReferenceEquals(hitSub, targetSub))
                    {
                        return true;
                    }
                }

                // When firing from inside an envelope/dome toward a target also inside, don't let the far exit wall steal the hit
                if (originInsideEnvelope)
                {
                    if (bodyUd is Limb limb && limb.character != null && !ReferenceEquals(limb.character, shooter))
                    {
                        return true;
                    }
                    if (bodyUd is Character ch && !ReferenceEquals(ch, shooter))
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
                Vector2 simPos = ConvertUnits.ToSimUnits(localHitPos);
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
            if (proj.Launcher != null && ShieldDefinitions.IsEnergyWeaponItem(proj.Launcher))
            {
                isEnergy = true;
            }

            if (proj.Attack != null)
            {
                // StructureDamage, ItemDamage, and GetTotalCharacterDamage() already apply Attack.DamageMultiplier
                float charDmg = proj.Attack.GetTotalCharacterDamage();
                rawDamage = Math.Max(proj.Attack.StructureDamage, Math.Max(proj.Attack.ItemDamage, charDmg));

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
                            // StructureDamage, ItemDamage, and GetTotalCharacterDamage() already include exp.Attack.DamageMultiplier
                            float expDmg = Math.Max(exp.Attack.StructureDamage, Math.Max(exp.Attack.ItemDamage, exp.Attack.GetTotalCharacterDamage()));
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

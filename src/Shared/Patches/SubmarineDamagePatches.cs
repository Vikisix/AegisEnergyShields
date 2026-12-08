using System;
using System.Collections.Generic;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Server-authoritative Harmony patches intercepting submarine &amp; outpost damage across:
    /// <list type="bullet">
    ///   <item><see cref="Structure.AddDamage(int, float, Character, bool, bool)"/> (Overload 1)</item>
    ///   <item><see cref="Structure.AddDamage(Character, Vector2, Attack, Vector2, float, bool)"/> (Overload 2)</item>
    ///   <item><see cref="Item.AddDamage(Character, Vector2, Attack, Vector2, float, bool)"/> (exterior devices)</item>
    ///   <item><see cref="Explosion.Explode(Vector2, Entity, Character)"/> + <see cref="Explosion.DamageCharacters"/> +
    ///         <see cref="Item.Condition"/> / <see cref="PowerContainer.Charge"/> scoped guards</item>
    /// </list>
    /// Includes melee monster repulsion impulse (boosted by Overcharge) and strict interior/repair passthrough guards.
    /// </summary>
    public static class SubmarineDamagePatches
    {
        private sealed class AttackScaleState
        {
            public bool Scaled;
            public float OriginalMultiplier;
        }

        private sealed class ExplosionScopeState
        {
            public ExplosionContextScope? Scope;
            public List<Submarine>? AddedIgnoredSubs;
        }

        private sealed class DamageCharsState
        {
            public List<Character>? AddedIgnoredChars;
            public List<Character>? ScaledChars;
        }

        public static void Register(Harmony harmony)
        {
            // 1a. Structure.AddDamage Overload 1: (int, float, Character, bool, bool)
            var structDmg1 = AccessTools.Method(
                typeof(Structure),
                nameof(Structure.AddDamage),
                new[] { typeof(int), typeof(float), typeof(Character), typeof(bool), typeof(bool) });
            if (structDmg1 != null)
            {
                harmony.Patch(
                    structDmg1,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(StructureAddDamageIndexPrefix)));
            }
            else
            {
                AegisShieldsMod.LogError("SubmarineDamagePatches: failed to locate Structure.AddDamage(int, float, Character, bool, bool).");
            }

            // 1b. Structure.AddDamage Overload 2: (Character, Vector2, Attack, Vector2, float, bool) -> AttackResult
            var structDmg2 = AccessTools.Method(
                typeof(Structure),
                nameof(Structure.AddDamage),
                new[] { typeof(Character), typeof(Vector2), typeof(Attack), typeof(Vector2), typeof(float), typeof(bool) });
            if (structDmg2 != null)
            {
                harmony.Patch(
                    structDmg2,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(StructureAddDamageAttackPrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(AttackMultiplierFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogError("SubmarineDamagePatches: failed to locate Structure.AddDamage(Character, Vector2, Attack, Vector2, float, bool).");
            }

            // 2. Item.AddDamage: (Character, Vector2, Attack, Vector2, float, bool) -> AttackResult
            var itemDmg = AccessTools.Method(
                typeof(Item),
                nameof(Item.AddDamage),
                new[] { typeof(Character), typeof(Vector2), typeof(Attack), typeof(Vector2), typeof(float), typeof(bool) });
            if (itemDmg != null)
            {
                harmony.Patch(
                    itemDmg,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ItemAddDamagePrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(AttackMultiplierFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogError("SubmarineDamagePatches: failed to locate Item.AddDamage(Character, Vector2, Attack, Vector2, float, bool).");
            }

            // 3. Explosion.Explode (NEVER blanket return false; push/pop scoped context via Finalizer)
            var explodeMethod = AccessTools.Method(
                typeof(Explosion),
                nameof(Explosion.Explode),
                new[] { typeof(Vector2), typeof(Entity), typeof(Character) });
            if (explodeMethod != null)
            {
                harmony.Patch(
                    explodeMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionExplodePrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionExplodeFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogError("SubmarineDamagePatches: failed to locate Explosion.Explode(Vector2, Entity, Character).");
            }

            // 4. Explosion.DamageCharacters (protect interior crew & Sanctuary Dome occupants during absorbed blasts)
            var dmgCharsMethod = AccessTools.Method(
                typeof(Explosion),
                nameof(Explosion.DamageCharacters),
                new[] { typeof(Vector2), typeof(Attack), typeof(float), typeof(Entity), typeof(Character), typeof(float) });
            if (dmgCharsMethod != null)
            {
                harmony.Patch(
                    dmgCharsMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionDamageCharactersPrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionDamageCharactersFinalizer)));
            }

            // 5. Item.set_Condition & PowerContainer.set_Charge scoped guards during absorbed Explosion.Explode
            var setCondMethod = AccessTools.PropertySetter(typeof(Item), nameof(Item.Condition));
            if (setCondMethod != null)
            {
                harmony.Patch(
                    setCondMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ItemSetConditionPrefix)));
            }

            var setChargeMethod = AccessTools.PropertySetter(typeof(PowerContainer), nameof(PowerContainer.Charge));
            if (setChargeMethod != null)
            {
                harmony.Patch(
                    setChargeMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(PowerContainerSetChargePrefix)));
            }

            // 6. SubmarineBody.UpdateDepthDamage(float) Prefix: cleanly suppresses crush-depth damage
            //    (on both outer AND interior walls), pressure sounds, and camera shake while buffered,
            //    without misclassifying hull collisions or ice spires as crush depth.
            var depthDamageMethod = AccessTools.Method(
                typeof(SubmarineBody),
                "UpdateDepthDamage",
                new[] { typeof(float) });
            if (depthDamageMethod != null)
            {
                harmony.Patch(
                    depthDamageMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(SubmarineBodyUpdateDepthDamagePrefix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("SubmarineDamagePatches: could not locate SubmarineBody.UpdateDepthDamage(float).");
            }
        }

        private static bool SubmarineBodyUpdateDepthDamagePrefix(SubmarineBody __instance)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Submarine == null) { return true; }
            var mgr = SubmarineShieldManager.Instance;
            if (mgr != null && mgr.IsSubmarineCrushBuffered(__instance.Submarine))
            {
                // Emergency Crush-Depth Buffer is continuously draining shield HP/power in TickCrushDepthBuffers
                return false;
            }
            return true;
        }

        // ---- 1a. Structure.AddDamage Overload 1 (Section Index + Float Damage) ----

        private static bool StructureAddDamageIndexPrefix(
            Structure __instance,
            int sectionIndex,
            ref float damage,
            Character attacker)
        {
            if (!AegisShieldsMod.IsAuthoritative) { return true; }
            if (__instance == null || __instance.Submarine == null || damage <= 0f) { return true; } // Never block welding repairs (damage <= 0)
            var sub = __instance.Submarine;
            if (sub.GodMode || !__instance.HasBody || __instance.IsPlatform || __instance.Indestructible) { return true; }
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.CurrentExplosionScope == null) { return true; }

            var mgr = SubmarineShieldManager.Instance;
            if (mgr == null) { return true; }

            // Check active explosion scope BEFORE IsOuterWallSection so partial overflows also attenuate
            // interior blast walls and missed directional arcs are not re-drained per wall section.
            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null)
            {
                if (expScope.IsSubmarineFullyShielded(sub))
                {
                    return false;
                }
                float expOverflow = expScope.GetSubmarineOverflowRatio(sub);
                if (expOverflow < 0.999f)
                {
                    damage *= expOverflow;
                    return damage > 0.001f;
                }
                if (expScope.EvaluatedSubmarines.Contains(sub))
                {
                    // ExplosionExplodePrefix already evaluated this blast against this submarine's shields
                    return true;
                }
            }

            if (!IsOuterWallSection(__instance, sectionIndex)) { return true; }

            // Internal attackers (boarders / traitors inside the sub) bypass submarine exterior shields
            if (IsInternalAttacker(attacker, sub)) { return true; }

            if (!mgr.HasOperationalShield(sub)) { return true; }

            Vector2 sectionPos = __instance.SectionPosition(sectionIndex, world: true);
            Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : sectionPos;

            if (mgr.TryInterceptSubmarineAttack(
                sub,
                sectionPos,
                attackOrigin,
                damage,
                isEmp: false,
                isEnergy: false,
                isCrushDepth: false,
                attacker,
                out var shield,
                out float overflow))
            {
                if (attacker != null && shield != null)
                {
                    ApplyMeleeRepulsion(attacker, sub, sectionPos, shield);
                }

                if (overflow <= 0.001f)
                {
                    return false;
                }

                damage *= overflow;
            }

            return true;
        }

        // ---- 1b. Structure.AddDamage Overload 2 (Attack -> AttackResult) ----

        private static bool StructureAddDamageAttackPrefix(
            Structure __instance,
            Character attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection,
            float deltaTime,
            ref AttackResult __result,
            out AttackScaleState? __state)
        {
            __state = null;
            if (!AegisShieldsMod.IsAuthoritative) { return true; }
            if (__instance == null || __instance.Submarine == null || attack == null) { return true; }
            var sub = __instance.Submarine;
            if (sub.GodMode || !__instance.HasBody || __instance.IsPlatform || __instance.Indestructible) { return true; }
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.CurrentExplosionScope == null) { return true; }

            // GetStructureDamage already applies Attack.DamageMultiplier and honors Attack.Duration
            float rawDamage = attack.GetStructureDamage(deltaTime);
            if (rawDamage <= 0f) { return true; } // Never block repair tools

            var mgr = SubmarineShieldManager.Instance;
            if (mgr == null) { return true; }

            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null)
            {
                if (expScope.IsSubmarineFullyShielded(sub))
                {
                    __result = new AttackResult(0f);
                    return false;
                }
                float expOverflow = expScope.GetSubmarineOverflowRatio(sub);
                if (expOverflow < 0.999f)
                {
                    __state = new AttackScaleState { Scaled = true, OriginalMultiplier = attack.DamageMultiplier };
                    attack.DamageMultiplier *= expOverflow;
                    return true;
                }
                if (expScope.EvaluatedSubmarines.Contains(sub))
                {
                    return true;
                }
            }

            int secIdx = __instance.FindSectionIndex(worldPosition, world: true, clamp: true);
            if (!IsOuterWallSection(__instance, secIdx)) { return true; }
            if (IsInternalAttacker(attacker, sub)) { return true; }

            if (!mgr.HasOperationalShield(sub)) { return true; }

            ClassifyAttack(attack, out bool isEmp, out bool isEnergy);
            Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : worldPosition;

            if (mgr.TryInterceptSubmarineAttack(
                sub,
                worldPosition,
                attackOrigin,
                rawDamage,
                isEmp,
                isEnergy,
                isCrushDepth: false,
                attacker,
                out var shield,
                out float overflow))
            {
                if (attacker != null && shield != null)
                {
                    ApplyMeleeRepulsion(attacker, sub, worldPosition, shield);
                }

                if (overflow <= 0.001f)
                {
                    __result = new AttackResult(0f);
                    return false;
                }

                __state = new AttackScaleState { Scaled = true, OriginalMultiplier = attack.DamageMultiplier };
                attack.DamageMultiplier *= overflow;
            }

            return true;
        }

        // ---- 2. Item.AddDamage (Protect Exterior Devices / Turrets / Hatches / Exterior Emitters) ----

        private static bool ItemAddDamagePrefix(
            Item __instance,
            Character attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection,
            float deltaTime,
            ref AttackResult __result,
            out AttackScaleState? __state)
        {
            __state = null;
            if (!AegisShieldsMod.IsAuthoritative) { return true; }
            if (__instance == null || __instance.Submarine == null || attack == null) { return true; }
            if (__instance.Indestructible || __instance.InvulnerableToDamage) { return true; }
            if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.CurrentExplosionScope == null) { return true; }

            // Only shield exterior hull-mounted devices (CurrentHull == null)
            if (__instance.CurrentHull != null) { return true; }

            // GetItemDamage already applies Attack.DamageMultiplier, Attack.Duration, and Prefab.ItemDamageMultiplier
            float rawDamage = attack.GetItemDamage(deltaTime, __instance.Prefab.ItemDamageMultiplier);
            if (rawDamage <= 0f) { return true; }

            var mgr = SubmarineShieldManager.Instance;
            if (mgr == null) { return true; }

            var sub = __instance.Submarine;
            if (IsInternalAttacker(attacker, sub)) { return true; }

            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null)
            {
                if (expScope.IsSubmarineFullyShielded(sub))
                {
                    __result = new AttackResult(0f);
                    return false;
                }
                float expOverflow = expScope.GetSubmarineOverflowRatio(sub);
                if (expOverflow < 0.999f)
                {
                    __state = new AttackScaleState { Scaled = true, OriginalMultiplier = attack.DamageMultiplier };
                    attack.DamageMultiplier *= expOverflow;
                    return true;
                }
                if (expScope.EvaluatedSubmarines.Contains(sub))
                {
                    return true;
                }
            }

            if (!mgr.HasOperationalShield(sub)) { return true; }

            ClassifyAttack(attack, out bool isEmp, out bool isEnergy);
            Vector2 hitPos = worldPosition == Vector2.Zero ? __instance.WorldPosition : worldPosition;
            Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : hitPos;

            if (mgr.TryInterceptSubmarineAttack(
                sub,
                hitPos,
                attackOrigin,
                rawDamage,
                isEmp,
                isEnergy,
                isCrushDepth: false,
                attacker,
                out var shield,
                out float overflow))
            {
                if (attacker != null && shield != null)
                {
                    ApplyMeleeRepulsion(attacker, sub, hitPos, shield);
                }

                if (overflow <= 0.001f)
                {
                    __result = new AttackResult(0f);
                    return false;
                }

                __state = new AttackScaleState { Scaled = true, OriginalMultiplier = attack.DamageMultiplier };
                attack.DamageMultiplier *= overflow;
            }

            return true;
        }

        private static Exception? AttackMultiplierFinalizer(Attack attack, AttackScaleState? __state, Exception? __exception)
        {
            if (__state != null && __state.Scaled && attack != null)
            {
                attack.DamageMultiplier = __state.OriginalMultiplier;
            }
            return __exception;
        }

        // ---- 3. Scoped Explosion.Explode + DamageCharacters + Item/PowerContainer Guards ----

        private static void ExplosionExplodePrefix(
            Explosion __instance,
            Vector2 worldPosition,
            Entity damageSource,
            Character attacker,
            out ExplosionScopeState? __state)
        {
            __state = null;
            if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }

            // Push scope whenever ANY submarine shield, Sanctuary Dome, or personal shield exists
            if (ShieldStateStore.ActiveSubShields.Count == 0 &&
                ShieldStateStore.ActiveDomes.Count == 0 &&
                ShieldStateStore.ActivePersonalShields.Count == 0 &&
                ShieldStateStore.ActiveBreachSeals.Count == 0)
            {
                return;
            }

            float range = __instance.Attack != null ? Math.Max(__instance.Attack.DamageRange, __instance.Attack.Range) : 250f;
            if (range <= 1f) { range = 250f; }

            var scope = ShieldStateStore.BeginExplosionScope(worldPosition, range, __instance.EmpStrength, damageSource, attacker);
            var scopeState = new ExplosionScopeState { Scope = scope };
            __state = scopeState;

            // Carry forward any partial projectile overflow (Explosion.Explode resets Attack.DamageMultiplier = 1f internally)
            if (ProjectileInterceptPatches.TryGetPendingExplosionOverflow(damageSource, out float projOverflow))
            {
                scope.ProjectileOverflowScale = projOverflow;
            }

            bool isEmp = __instance.EmpStrength > 0.01f;
            bool isEnergy = isEmp;
            float baseDmg = 0f;

            if (__instance.Attack != null)
            {
                ClassifyAttack(__instance.Attack, out bool atkEmp, out bool atkEnergy);
                isEmp |= atkEmp;
                isEnergy |= atkEnergy;
                // StructureDamage, ItemDamage, and GetTotalCharacterDamage already include Attack.DamageMultiplier
                float charDmg = __instance.Attack.GetTotalCharacterDamage();
                baseDmg = Math.Max(__instance.Attack.StructureDamage, Math.Max(__instance.Attack.ItemDamage, charDmg));
            }

            if (isEmp)
            {
                baseDmg = Math.Max(baseDmg, __instance.EmpStrength * 110f);
            }

            baseDmg *= scope.ProjectileOverflowScale;
            if (baseDmg <= 0.01f) { return; }

            // 3a. Evaluate external blasts against shielded Submarines & Outposts
            Hull? originHull = Hull.FindHull(worldPosition, null, useWorldCoordinates: true, inclusive: false);
            var mgr = SubmarineShieldManager.Instance;
            var subs = Submarine.Loaded;

            if (mgr != null && subs != null)
            {
                float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                for (int i = 0; i < subs.Count; i++)
                {
                    var sub = subs[i];
                    if (sub == null || sub.Removed || !mgr.HasOperationalShield(sub)) { continue; }

                    // Internal explosion inside this submarine's own hull bypasses exterior sub shield
                    // (mark evaluated so Structure.AddDamage doesn't re-intercept internal reactor/grenade blasts on outer walls)
                    if (originHull != null && ReferenceEquals(originHull.Submarine, sub))
                    {
                        scope.EvaluatedSubmarines.Add(sub);
                        continue;
                    }

                    if (!ShieldMath.TryGetSubmarineEnvelope(sub, padding, out Vector2 center, out float rx, out float ry))
                    {
                        continue;
                    }

                    // Approximate closest point on outer shield ellipse to explosion worldPosition
                    Vector2 delta = worldPosition - center;
                    float distToCenter = delta.Length();
                    float maxR = Math.Max(rx, ry);
                    if (distToCenter > maxR + range) { continue; }

                    Vector2 boundaryPoint;
                    float distToBoundary;
                    if (ShieldMath.IsPointInsideEllipse(worldPosition, center, rx, ry))
                    {
                        boundaryPoint = worldPosition;
                        distToBoundary = 0f;
                    }
                    else if (ShieldMath.TryIntersectSegmentEllipse(worldPosition, center, center, rx, ry, out Vector2 hitPt, out _))
                    {
                        boundaryPoint = hitPt;
                        distToBoundary = Vector2.Distance(worldPosition, hitPt);
                    }
                    else
                    {
                        continue;
                    }

                    if (distToBoundary > range) { continue; }

                    scope.EvaluatedSubmarines.Add(sub);

                    float falloff = Math.Clamp(1f - (distToBoundary / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);
                    float effectiveBlast = baseDmg * falloff;

                    if (mgr.TryInterceptSubmarineAttack(
                        sub,
                        boundaryPoint,
                        worldPosition,
                        effectiveBlast,
                        isEmp,
                        isEnergy,
                        isCrushDepth: false,
                        attacker,
                        out _,
                        out float overflow))
                    {
                        float combinedOverflow = overflow * scope.ProjectileOverflowScale;
                        if (combinedOverflow <= 0.001f)
                        {
                            scope.AbsorbedSubmarines.Add(sub);
                            if (__instance.IgnoredSubmarines != null && __instance.IgnoredSubmarines.Add(sub))
                            {
                                scopeState.AddedIgnoredSubs ??= new List<Submarine>();
                                scopeState.AddedIgnoredSubs.Add(sub);
                            }
                        }
                        else if (combinedOverflow < 0.999f)
                        {
                            scope.SubOverflowRatios[sub] = combinedOverflow;
                        }
                    }
                }

                // Route unshielded EMP blasts to nearby Breach-Seal projectors
                if (isEmp)
                {
                    mgr.ApplyEmpToBreachSealsInRange(worldPosition, range, scope);
                }
            }

            // 3b. Evaluate explosions originating outside a Sanctuary Dome overlapping the dome perimeter
            var pMgr = PersonalShieldManager.Instance;
            var domes = ShieldStateStore.ActiveDomes;
            if (pMgr != null && domes.Count > 0)
            {
                for (int i = 0; i < domes.Count; i++)
                {
                    var dome = domes[i];
                    if (dome == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                    // If explosion was already 100% absorbed by the dome's own submarine shield, skip double-draining the dome!
                    if (dome.Item.Submarine != null && dome.Item.CurrentHull != null && scope.IsSubmarineFullyShielded(dome.Item.Submarine))
                    {
                        continue;
                    }

                    float radius = GetEffectiveDomeRadius(dome);
                    Vector2 domeCenter = dome.Item.WorldPosition;
                    float dist = Vector2.Distance(worldPosition, domeCenter);

                    // Only intercept explosions originating OUTSIDE the dome whose blast reaches into the dome
                    if (dist <= radius || dist > radius + range) { continue; }

                    Vector2 dirToCenter = domeCenter - worldPosition;
                    if (dirToCenter.LengthSquared() > 1f) { dirToCenter.Normalize(); }
                    Vector2 boundaryPt = domeCenter - dirToCenter * radius;
                    float distToEdge = Math.Max(0f, dist - radius);
                    float falloff = Math.Clamp(1f - (distToEdge / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);

                    float impactAngle = ShieldMath.VectorToAngleDeg(boundaryPt - domeCenter);
                    var res = pMgr.ApplyDamageToShieldState(dome, baseDmg * falloff, isEmp, isEnergy, boundaryPt, impactAngle, 1.0f);
                    if (res.OverflowRatio <= 0.001f)
                    {
                        scope.AbsorbedDomeIds.Add(dome.Item.ID);
                    }
                }
            }
        }

        private static Exception? ExplosionExplodeFinalizer(Explosion __instance, ExplosionScopeState? __state, Exception? __exception)
        {
            if (__state != null)
            {
                // Flush deferred personal EMP lockouts after all limbs of the explosion have been processed
                __state.Scope?.FlushPendingEmpLockouts();

                // Restore any submarines temporarily added to a shared StatusEffect Explosion's IgnoredSubmarines set
                if (__instance?.IgnoredSubmarines != null && __state.AddedIgnoredSubs != null)
                {
                    for (int i = 0; i < __state.AddedIgnoredSubs.Count; i++)
                    {
                        __instance.IgnoredSubmarines.Remove(__state.AddedIgnoredSubs[i]);
                    }
                }
                ShieldStateStore.EndExplosionScope(__state.Scope);
            }
            return __exception;
        }

        private static void ExplosionDamageCharactersPrefix(
            Explosion __instance,
            Vector2 worldPosition,
            out DamageCharsState? __state)
        {
            __state = null;
            if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }

            var scope = ShieldStateStore.CurrentExplosionScope;
            if (scope == null ||
                (scope.AbsorbedSubmarines.Count == 0 &&
                 scope.AbsorbedDomeIds.Count == 0 &&
                 scope.SubOverflowRatios.Count == 0 &&
                 scope.ProjectileOverflowScale >= 0.999f))
            {
                return;
            }

            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            List<Character>? added = null;
            List<Character>? scaled = null;

            for (int i = 0; i < chars.Count; i++)
            {
                var ch = chars[i];
                if (ch == null || ch.Removed || ch.IsDead) { continue; }

                bool protectedBySub = ch.CurrentHull != null && ch.Submarine != null && scope.IsSubmarineFullyShielded(ch.Submarine);
                bool protectedByDome = !protectedBySub && IsPointInsideAbsorbedDome(ch.WorldPosition, scope);

                if (protectedBySub || protectedByDome)
                {
                    if (__instance.IgnoredCharacters != null && __instance.IgnoredCharacters.Add(ch))
                    {
                        added ??= new List<Character>();
                        added.Add(ch);
                    }
                    continue;
                }

                // Propagate partial submarine or projectile overflow ratio to DamageLimb for this character
                float ratio = (ch.CurrentHull != null && ch.Submarine != null)
                    ? scope.GetSubmarineOverflowRatio(ch.Submarine)
                    : scope.ProjectileOverflowScale;
                if (ratio < 0.999f)
                {
                    ShieldStateStore.SetCharacterOverflow(ch, ratio, skipBecauseAbsorbed: false);
                    scaled ??= new List<Character>();
                    scaled.Add(ch);
                }
            }

            if (added != null || scaled != null)
            {
                __state = new DamageCharsState { AddedIgnoredChars = added, ScaledChars = scaled };
            }
        }

        private static Exception? ExplosionDamageCharactersFinalizer(Explosion __instance, DamageCharsState? __state, Exception? __exception)
        {
            if (__state != null)
            {
                if (__instance?.IgnoredCharacters != null && __state.AddedIgnoredChars != null)
                {
                    for (int i = 0; i < __state.AddedIgnoredChars.Count; i++)
                    {
                        __instance.IgnoredCharacters.Remove(__state.AddedIgnoredChars[i]);
                    }
                }
                if (__state.ScaledChars != null)
                {
                    for (int i = 0; i < __state.ScaledChars.Count; i++)
                    {
                        ShieldStateStore.ClearCharacterOverflow(__state.ScaledChars[i]);
                    }
                }
            }
            return __exception;
        }

        private static bool ItemSetConditionPrefix(Item __instance, ref float value)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return true; }

            var scope = ShieldStateStore.CurrentExplosionScope;
            if (scope == null) { return true; }
            if (value >= __instance.Condition) { return true; } // Never block healing/repair

            // Protect BOTH interior and exterior items belonging to a shielded submarine (turrets, emitters, retrofits, hatches)
            if (__instance.Submarine != null)
            {
                if (scope.IsSubmarineFullyShielded(__instance.Submarine))
                {
                    return false;
                }
                float overflow = scope.GetSubmarineOverflowRatio(__instance.Submarine);
                if (overflow < 0.999f)
                {
                    float loss = __instance.Condition - value;
                    value = __instance.Condition - loss * overflow;
                    return true;
                }
            }
            else if (scope.ProjectileOverflowScale < 0.999f)
            {
                float loss = __instance.Condition - value;
                value = __instance.Condition - loss * scope.ProjectileOverflowScale;
                return true;
            }

            // Protect items inside an absorbed Sanctuary Dome
            if (scope.AbsorbedDomeIds.Count > 0 && IsPointInsideAbsorbedDome(__instance.WorldPosition, scope))
            {
                return false;
            }

            return true;
        }

        private static bool PowerContainerSetChargePrefix(PowerContainer __instance, ref float value)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null) { return true; }

            var scope = ShieldStateStore.CurrentExplosionScope;
            if (scope == null) { return true; }
            if (value >= __instance.Charge) { return true; }

            var item = __instance.Item;
            if (item.Submarine != null)
            {
                if (scope.IsSubmarineFullyShielded(item.Submarine))
                {
                    return false;
                }
                float overflow = scope.GetSubmarineOverflowRatio(item.Submarine);
                if (overflow < 0.999f)
                {
                    float drain = __instance.Charge - value;
                    value = __instance.Charge - drain * overflow;
                    return true;
                }
            }

            if (scope.AbsorbedDomeIds.Count > 0 && IsPointInsideAbsorbedDome(item.WorldPosition, scope))
            {
                return false;
            }

            return true;
        }

        // ---- Shared Geometry & Classification Helpers ----

        /// <summary>
        /// Determines whether a <see cref="Structure"/> section faces exterior water rather than separating two interior rooms.
        /// Uses <see cref="Structure.DirectionUnit"/> perpendicular normal so sloped bow/stern walls probe accurately.
        /// </summary>
        public static bool IsOuterWallSection(Structure structure, int sectionIndex)
        {
            if (structure == null || !structure.HasBody) { return false; }

            int count = structure.SectionCount;
            if (count <= 0) { return false; }
            int clamped = Math.Clamp(sectionIndex, 0, count - 1);

            WallSection sec = structure.GetSection(clamped);
            if (sec.gap != null)
            {
                return !sec.gap.IsRoomToRoom;
            }

            // Probe perpendicular to the wall section (respecting BodyRotation / DirectionUnit on sloped walls)
            Vector2 center = structure.SectionPosition(clamped, world: true);
            Rectangle wr = sec.WorldRect;
            float thickness = structure.IsHorizontal ? wr.Height : wr.Width;
            float offset = Math.Max(20f, thickness * 0.5f + 22f);

            Vector2 dir = structure.DirectionUnit;
            Vector2 normal = dir.LengthSquared() > 0.01f
                ? new Vector2(-dir.Y, dir.X)
                : (structure.IsHorizontal ? Vector2.UnitY : Vector2.UnitX);

            Vector2 probeA = center + normal * offset;
            Vector2 probeB = center - normal * offset;

            Hull? hullA = Hull.FindHull(probeA, null, useWorldCoordinates: true, inclusive: false);
            Hull? hullB = Hull.FindHull(probeB, null, useWorldCoordinates: true, inclusive: false);

            // Outer wall if at least one side faces open water (null hull); interior bulkhead if both sides are inside hulls
            return hullA == null || hullB == null;
        }

        private static bool IsInternalAttacker(Character? attacker, Submarine sub)
        {
            if (attacker == null || sub == null) { return false; }
            return attacker.CurrentHull != null && ReferenceEquals(attacker.Submarine, sub);
        }

        private static float GetEffectiveDomeRadius(ShieldRuntimeState dome)
        {
            if (dome.DomeRadiusPx > 1f) { return dome.DomeRadiusPx; }
            return dome.ShieldDef.RadiusPx > 1f
                ? dome.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx;
        }

        private static bool IsPointInsideAbsorbedDome(Vector2 worldPos, ExplosionContextScope scope)
        {
            if (scope.AbsorbedDomeIds.Count == 0) { return false; }
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || !scope.AbsorbedDomeIds.Contains(dome.Item.ID)) { continue; }
                float r = GetEffectiveDomeRadius(dome);
                if (ShieldMath.IsPointInsideCircle(worldPos, dome.Item.WorldPosition, r))
                {
                    return true;
                }
            }
            return false;
        }

        private static void ApplyMeleeRepulsion(Character attacker, Submarine sub, Vector2 hitWorldPos, ShieldRuntimeState shield)
        {
            if (attacker == null || attacker.Removed || attacker.IsDead) { return; }
            // Never knock back friendly crew swimming outside their own submarine (audit #14 edge case #2)
            if (attacker.TeamID == sub.TeamID || attacker.TeamID == CharacterTeamType.FriendlyNPC) { return; }
            // Only apply melee repulsion to attackers outside the hull within close melee/ram range
            if (attacker.CurrentHull != null) { return; }
            if (Vector2.DistanceSquared(attacker.WorldPosition, hitWorldPos) > 420f * 420f) { return; }

            var collider = attacker.AnimController?.Collider;
            if (collider == null) { return; }

            Vector2 origin = sub.WorldPosition;
            if (ShieldMath.TryGetSubmarineEnvelope(sub, 0f, out Vector2 envCenter, out _, out _))
            {
                origin = envCenter;
            }

            Vector2 outward = attacker.WorldPosition - origin;
            if (outward.LengthSquared() < 1f)
            {
                outward = hitWorldPos - origin;
            }
            if (outward.LengthSquared() < 1f)
            {
                outward = Vector2.UnitY;
            }
            else
            {
                outward.Normalize();
            }

            float boost = (shield.OverchargeMode && shield.ShieldDef.SupportsOvercharge)
                ? (1f + ShieldDefinitions.GlobalRules.OverchargeKnockbackBonus)
                : 1.0f;
            boost *= ShieldMath.ComputeFocusKnockbackMultiplier(shield.ShieldDef, shield.FocusMode);

            collider.ApplyLinearImpulse(outward * (28f * boost), maxVelocity: 14f * boost);
        }

        private static void ClassifyAttack(Attack attack, out bool isEmp, out bool isEnergy)
        {
            isEmp = false;
            isEnergy = false;
            if (attack == null) { return; }

            if (attack.SourceItem != null && ShieldDefinitions.IsEnergyWeaponItem(attack.SourceItem))
            {
                isEnergy = true;
                string srcId = attack.SourceItem.Prefab?.Identifier.Value ?? string.Empty;
                if (srcId.IndexOf("emp", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    isEmp = true;
                }
            }

            if (attack.Afflictions != null)
            {
                foreach (var kvp in attack.Afflictions)
                {
                    var aff = kvp.Key;
                    if (aff?.Prefab == null) { continue; }
                    string id = aff.Prefab.Identifier.Value;
                    string type = aff.Prefab.AfflictionType.Value;
                    if (ShieldDefinitions.IsEmpAffliction(id, type))
                    {
                        isEmp = true;
                        isEnergy = true;
                    }
                    else if (ShieldDefinitions.IsEnergyAffliction(id, type))
                    {
                        isEnergy = true;
                    }
                }
            }
        }
    }
}

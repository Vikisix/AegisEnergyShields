using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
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

        private struct TurretBlastRecord
        {
            public Submarine Submarine;
            public Vector2 TurretPos;
            public float RadiusPx;
            public float FacingDeg;
            public float EffectiveArcDeg;
            public float MountCenterDeg;
            public float OverflowRatio;
        }

        private static readonly ConditionalWeakTable<ExplosionContextScope, List<TurretBlastRecord>> TurretBlastTable =
            new ConditionalWeakTable<ExplosionContextScope, List<TurretBlastRecord>>();

        private struct BulwarkBlastRecord
        {
            public Character Bearer;
            public Submarine? Submarine;
            public Vector2 ArcCenter;
            public Vector2 AimDir;
            public Vector2 BearerPos;
            public float FacingDeg;
            public float RadiusPx;
            public float ArcWidthDeg;
            public float OverflowRatio;
        }

        private static readonly ConditionalWeakTable<ExplosionContextScope, List<BulwarkBlastRecord>> BulwarkBlastTable =
            new ConditionalWeakTable<ExplosionContextScope, List<BulwarkBlastRecord>>();

        internal static MethodInfo? FindStructureAddDamageIndexMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Structure),
                nameof(Structure.AddDamage),
                new[] { typeof(int), typeof(float), typeof(Character) },
                preferredExactLength: 5);

        internal static MethodInfo? FindStructureAddDamageAttackMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Structure),
                nameof(Structure.AddDamage),
                new[] { typeof(Character), typeof(Vector2), typeof(Attack), typeof(Vector2), typeof(float) },
                preferredExactLength: 6);

        internal static MethodInfo? FindItemAddDamageMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Item),
                nameof(Item.AddDamage),
                new[] { typeof(Character), typeof(Vector2), typeof(Attack), typeof(Vector2), typeof(float) },
                preferredExactLength: 6);

        internal static MethodInfo? FindExplosionExplodeMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Explosion),
                nameof(Explosion.Explode),
                new[] { typeof(Vector2), typeof(Entity), typeof(Character) },
                preferredExactLength: 3);

        internal static MethodInfo? FindExplosionDamageCharactersMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Explosion),
                nameof(Explosion.DamageCharacters),
                new[] { typeof(Vector2), typeof(Attack), typeof(float), typeof(Entity), typeof(Character), typeof(float) },
                preferredExactLength: 6);

        public static void Register(Harmony harmony)
        {
            // 1a. Structure.AddDamage Overload 1: (int, float, Character, ...)
            var structDmg1 = FindStructureAddDamageIndexMethod();
            if (structDmg1 != null)
            {
                harmony.Patch(
                    structDmg1,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(StructureAddDamageIndexPrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate Structure.AddDamage(int, float, Character, ...).");
            }

            // 1b. Structure.AddDamage Overload 2: (Character, Vector2, Attack, Vector2, float, ...) -> AttackResult
            var structDmg2 = FindStructureAddDamageAttackMethod();
            if (structDmg2 != null)
            {
                harmony.Patch(
                    structDmg2,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(StructureAddDamageAttackPrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(AttackMultiplierFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate Structure.AddDamage(Character, Vector2, Attack, Vector2, float, ...).");
            }

            // 2. Item.AddDamage: (Character, Vector2, Attack, Vector2, float, ...) -> AttackResult
            var itemDmg = FindItemAddDamageMethod();
            if (itemDmg != null)
            {
                harmony.Patch(
                    itemDmg,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ItemAddDamagePrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(AttackMultiplierFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate Item.AddDamage(Character, Vector2, Attack, Vector2, float, ...).");
            }

            // 3. Explosion.Explode (NEVER blanket return false; push/pop scoped context via Finalizer)
            var explodeMethod = FindExplosionExplodeMethod();
            if (explodeMethod != null)
            {
                harmony.Patch(
                    explodeMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionExplodePrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionExplodeFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate Explosion.Explode(Vector2, Entity, Character, ...).");
            }

            // 4. Explosion.DamageCharacters (protect interior crew & Sanctuary Dome occupants during absorbed blasts)
            var dmgCharsMethod = FindExplosionDamageCharactersMethod();
            if (dmgCharsMethod != null)
            {
                harmony.Patch(
                    dmgCharsMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionDamageCharactersPrefix)),
                    finalizer: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ExplosionDamageCharactersFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate Explosion.DamageCharacters(Vector2, Attack, float, Entity, Character, float, ...).");
            }

            // 5. Item.set_Condition & PowerContainer.set_Charge scoped guards during absorbed Explosion.Explode
            var setCondMethod = AccessTools.PropertySetter(typeof(Item), nameof(Item.Condition));
            if (setCondMethod != null)
            {
                harmony.Patch(
                    setCondMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(ItemSetConditionPrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate Item.set_Condition.");
            }

            var setChargeMethod = AccessTools.PropertySetter(typeof(PowerContainer), nameof(PowerContainer.Charge));
            if (setChargeMethod != null)
            {
                harmony.Patch(
                    setChargeMethod,
                    prefix: new HarmonyMethod(typeof(SubmarineDamagePatches), nameof(PowerContainerSetChargePrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: failed to locate PowerContainer.set_Charge.");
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
                AegisShieldsMod.LogPatchLookupMiss("SubmarineDamagePatches: could not locate SubmarineBody.UpdateDepthDamage(float).");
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
                if (TryGetTurretBlastOverflowForPoint(expScope, sub, __instance.SectionPosition(sectionIndex, world: true), out float turretOverflow))
                {
                    expOverflow = Math.Min(expOverflow, turretOverflow);
                }
                if (expOverflow <= 0.001f)
                {
                    return false;
                }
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
            Vector2 attackOrigin = attacker != null
                ? attacker.WorldPosition
                : (expScope != null ? expScope.WorldPosition : sectionPos);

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
                if (TryGetTurretBlastOverflowForPoint(expScope, sub, worldPosition, out float turretOverflow))
                {
                    expOverflow = Math.Min(expOverflow, turretOverflow);
                }
                if (expOverflow <= 0.001f)
                {
                    __result = new AttackResult(0f);
                    return false;
                }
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
            Vector2 attackOrigin = attacker != null
                ? attacker.WorldPosition
                : (expScope != null ? expScope.WorldPosition : worldPosition);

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

            Vector2 hitPos = worldPosition == Vector2.Zero ? __instance.WorldPosition : worldPosition;

            var expScope = ShieldStateStore.CurrentExplosionScope;
            if (expScope != null)
            {
                if (expScope.IsSubmarineFullyShielded(sub))
                {
                    __result = new AttackResult(0f);
                    return false;
                }
                float expOverflow = expScope.GetSubmarineOverflowRatio(sub);
                if (TryGetTurretBlastOverflowForPoint(expScope, sub, hitPos, out float turretOverflow))
                {
                    expOverflow = Math.Min(expOverflow, turretOverflow);
                }
                if (expOverflow <= 0.001f)
                {
                    __result = new AttackResult(0f);
                    return false;
                }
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
            Vector2 attackOrigin = attacker != null
                ? attacker.WorldPosition
                : (expScope != null ? expScope.WorldPosition : hitPos);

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

                    // 3a-i. Evaluate turret-local SubmarineDirectional shields (finite local radius + arc!)
                    bool turretEngaged = false;
                    bool anyTurretFullyContainsBlast = false;
                    float turretRemainingRatio = 1.0f;
                    List<TurretBlastRecord>? subTurretRecords = null;

                    var subShields = ShieldStateStore.ActiveSubShields;
                    for (int s = 0; s < subShields.Count && turretRemainingRatio > 0.0001f; s++)
                    {
                        var st = subShields[s];
                        if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                        if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional) { continue; }
                        if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }

                        SubmarineShieldManager.GetTurretMountLimits(
                            st,
                            out float mountCenterDeg,
                            out _,
                            out float effectiveArcDeg,
                            out float localRadiusPx);

                        Vector2 turretPos = st.Item.WorldPosition;
                        Vector2 deltaFromTurret = worldPosition - turretPos;
                        float distToTurret = deltaFromTurret.Length();
                        if (distToTurret > localRadiusPx + range) { continue; }

                        float angleToBlast = distToTurret > 1f
                            ? ShieldMath.VectorToAngleDeg(deltaFromTurret)
                            : st.FacingAngleDeg;
                        if (distToTurret > 1f && !ShieldMath.IsAngleInArc(angleToBlast, st.FacingAngleDeg, effectiveArcDeg))
                        {
                            continue;
                        }

                        Vector2 dirFromTurret = distToTurret > 1f
                            ? deltaFromTurret / distToTurret
                            : ShieldMath.AngleDegToVector(st.FacingAngleDeg);
                        Vector2 turretBoundaryPt = distToTurret <= localRadiusPx
                            ? worldPosition
                            : (turretPos + dirFromTurret * localRadiusPx);
                        float distToUmbrella = Math.Max(0f, distToTurret - localRadiusPx);
                        float turretFalloff = Math.Clamp(1f - (distToUmbrella / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);

                        var res = mgr.ApplySubmarineShieldDamage(
                            st,
                            baseDmg * turretFalloff * turretRemainingRatio,
                            isEmp,
                            isEnergy,
                            turretBoundaryPt,
                            angleToBlast);

                        if (res.Absorbed > 0f || res.Broke)
                        {
                            turretEngaged = true;
                            turretRemainingRatio *= res.OverflowRatio;
                            if (distToTurret + range <= localRadiusPx)
                            {
                                anyTurretFullyContainsBlast = true;
                            }

                            subTurretRecords ??= new List<TurretBlastRecord>(2);
                            subTurretRecords.Add(new TurretBlastRecord
                            {
                                Submarine = sub,
                                TurretPos = turretPos,
                                RadiusPx = localRadiusPx,
                                FacingDeg = st.FacingAngleDeg,
                                EffectiveArcDeg = effectiveArcDeg,
                                MountCenterDeg = mountCenterDeg,
                                OverflowRatio = 1.0f
                            });
                        }
                    }

                    float turretCombinedOverflow = Math.Clamp(turretRemainingRatio * scope.ProjectileOverflowScale, 0f, 1f);
                    if (subTurretRecords != null && subTurretRecords.Count > 0)
                    {
                        var scopeTurrets = TurretBlastTable.GetOrCreateValue(scope);
                        for (int r = 0; r < subTurretRecords.Count; r++)
                        {
                            var rec = subTurretRecords[r];
                            rec.OverflowRatio = turretCombinedOverflow;
                            scopeTurrets.Add(rec);
                        }
                    }

                    // If turret(s) absorbed 100% of the blast AND the entire blast sphere lies strictly inside the
                    // absorbing turret's local umbrella (distToTurret + range <= localRadiusPx), no Core drain is needed
                    // and IgnoredSubmarines is mathematically safe (no hull section outside the umbrella is within blast range).
                    if (turretEngaged && turretCombinedOverflow <= 0.001f && anyTurretFullyContainsBlast)
                    {
                        scope.EvaluatedSubmarines.Add(sub);
                        scope.AbsorbedSubmarines.Add(sub);
                        if (__instance.IgnoredSubmarines != null && __instance.IgnoredSubmarines.Add(sub))
                        {
                            scopeState.AddedIgnoredSubs ??= new List<Submarine>();
                            scopeState.AddedIgnoredSubs.Add(sub);
                        }
                        continue;
                    }

                    // 3a-ii. Evaluate whole-submarine Submarine360 / SubmarinePhaseEmp cores against adaptive rounded-box envelope
                    bool evaluatedCore = false;
                    if (ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out ShieldMath.SubmarineEnvelope env))
                    {
                        float sdf = ShieldMath.EvaluateRoundedBoxSdf(worldPosition, in env, out Vector2 closestSurfacePt, out _);
                        float distToBoundary = Math.Max(0f, sdf);
                        Vector2 boundaryPoint = sdf <= 0f ? worldPosition : closestSurfacePt;

                        if (distToBoundary <= range)
                        {
                            scope.EvaluatedSubmarines.Add(sub);

                            // Avoid double-draining a 360 Core when turret(s) already absorbed 100% right at boundaryPoint
                            bool boundaryCoveredByFullTurret = turretEngaged &&
                                                               turretCombinedOverflow <= 0.001f &&
                                                               TryGetTurretBlastOverflowForPoint(scope, sub, boundaryPoint, out float bpOverflow) &&
                                                               bpOverflow <= 0.001f;

                            if (!boundaryCoveredByFullTurret)
                            {
                                float coreDamageScale = turretEngaged ? turretRemainingRatio : 1.0f;
                                if (coreDamageScale > 0.001f)
                                {
                                    float falloff = Math.Clamp(1f - (distToBoundary / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);
                                    float effectiveBlast = baseDmg * falloff * coreDamageScale;

                                    if (TryInterceptExplosionCoreShields(
                                        mgr,
                                        sub,
                                        boundaryPoint,
                                        worldPosition,
                                        effectiveBlast,
                                        isEmp,
                                        isEnergy,
                                        out float coreOverflow))
                                    {
                                        evaluatedCore = true;
                                        float combinedOverflow = Math.Clamp(coreOverflow * coreDamageScale * scope.ProjectileOverflowScale, 0f, 1f);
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
                            }
                        }
                    }

                    if (turretEngaged && !evaluatedCore)
                    {
                        // Turret-only blast that may extend past localRadiusPx: mark sub evaluated so Structure/Item
                        // prefixes do not re-drain the turret per wall section, while TurretBlastTable shields ONLY
                        // structures/items/crew inside the turret's local umbrella!
                        scope.EvaluatedSubmarines.Add(sub);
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

            // 3c. Evaluate external explosions against actively raised Heavy Bulwark prosthetic arcs
            //     so the arc absorbs the blast ONCE for both the bearer and sheltered allies behind it.
            var personal = ShieldStateStore.ActivePersonalShields;
            if (pMgr != null && personal.Count > 0)
            {
                for (int i = 0; i < personal.Count; i++)
                {
                    var st = personal[i];
                    if (!PersonalShieldManager.TryResolveActiveProstheticBulwark(
                            st,
                            attacker: null,
                            out Character? bearer,
                            out _,
                            out Vector2 arcCenter,
                            out Vector2 aimDir,
                            out float facingDeg,
                            out float radiusPx,
                            out float arcWidthDeg) ||
                        bearer == null)
                    {
                        continue;
                    }

                    if (attacker != null && !ReferenceEquals(attacker, bearer) &&
                        PersonalShieldManager.IsDisallowedFriendlyFireForPair(bearer, attacker))
                    {
                        continue;
                    }

                    // Skip double-draining if already 100% shielded by submarine hull shield or Sanctuary Dome
                    if (bearer.Submarine != null && bearer.CurrentHull != null && scope.IsSubmarineFullyShielded(bearer.Submarine))
                    {
                        continue;
                    }
                    if (IsPointInsideAbsorbedDome(bearer.WorldPosition, scope))
                    {
                        continue;
                    }
                    // Interior blasts inside a different submarine cannot hit this bearer through separate hulls
                    if (originHull != null && !ReferenceEquals(originHull.Submarine, bearer.Submarine))
                    {
                        continue;
                    }

                    Vector2 deltaFromArc = worldPosition - arcCenter;
                    float dist = deltaFromArc.Length();
                    if (dist <= radiusPx || dist > radiusPx + range)
                    {
                        continue;
                    }

                    float angleToBlast = ShieldMath.VectorToAngleDeg(deltaFromArc);
                    if (!ShieldMath.IsAngleInArc(angleToBlast, facingDeg, arcWidthDeg))
                    {
                        continue;
                    }

                    Vector2 dirFromArc = deltaFromArc / dist;
                    Vector2 boundaryPt = arcCenter + dirFromArc * radiusPx;
                    float distToEdge = Math.Max(0f, dist - radiusPx);
                    float falloff = Math.Clamp(1f - (distToEdge / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);
                    float subRatio = (bearer.Submarine != null && bearer.CurrentHull != null)
                        ? scope.GetSubmarineOverflowRatio(bearer.Submarine)
                        : 1.0f;

                    st.FacingAngleDeg = facingDeg;
                    var res = pMgr.ApplyDamageToShieldState(
                        st,
                        baseDmg * falloff * subRatio,
                        isEmp,
                        isEnergy,
                        boundaryPt,
                        angleToBlast,
                        1.0f);

                    if (res.Absorbed > 0f || res.Broke)
                    {
                        scope.EvaluatedPersonalBulwarkIds.Add(st.Item.ID);
                        var list = BulwarkBlastTable.GetOrCreateValue(scope);
                        list.Add(new BulwarkBlastRecord
                        {
                            Bearer = bearer,
                            Submarine = bearer.Submarine,
                            ArcCenter = arcCenter,
                            AimDir = aimDir,
                            BearerPos = bearer.WorldPosition,
                            FacingDeg = facingDeg,
                            RadiusPx = radiusPx,
                            ArcWidthDeg = arcWidthDeg,
                            OverflowRatio = res.OverflowRatio
                        });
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
                if (__state.Scope != null)
                {
                    TurretBlastTable.Remove(__state.Scope);
                    BulwarkBlastTable.Remove(__state.Scope);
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
            bool hasTurretBlasts = scope != null && HasRecordedTurretBlasts(scope);
            bool hasBulwarkBlasts = scope != null && HasRecordedBulwarkBlasts(scope);
            if (scope == null ||
                (scope.AbsorbedSubmarines.Count == 0 &&
                 scope.AbsorbedDomeIds.Count == 0 &&
                 scope.SubOverflowRatios.Count == 0 &&
                 !hasTurretBlasts &&
                 !hasBulwarkBlasts &&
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
                float turretOverflow = 1.0f;
                bool coveredByTurret = !protectedBySub &&
                                       hasTurretBlasts &&
                                       ch.CurrentHull != null &&
                                       ch.Submarine != null &&
                                       TryGetTurretBlastOverflowForPoint(scope, ch.Submarine, ch.WorldPosition, out turretOverflow);
                bool protectedByTurret = coveredByTurret && turretOverflow <= 0.001f;
                bool protectedByDome = !protectedBySub && !protectedByTurret && IsPointInsideAbsorbedDome(ch.WorldPosition, scope);
                float bulwarkOverflow = 1.0f;
                bool coveredByBulwark = !protectedBySub && !protectedByTurret && !protectedByDome &&
                                        hasBulwarkBlasts &&
                                        TryGetBulwarkBlastOverflowForCharacter(scope, worldPosition, ch, out bulwarkOverflow);
                bool protectedByBulwark = coveredByBulwark && bulwarkOverflow <= 0.001f;

                if (protectedBySub || protectedByTurret || protectedByDome || protectedByBulwark)
                {
                    if (__instance.IgnoredCharacters != null && __instance.IgnoredCharacters.Add(ch))
                    {
                        added ??= new List<Character>();
                        added.Add(ch);
                    }
                    continue;
                }

                // Propagate partial submarine, turret-local, bulwark, or projectile overflow ratio to DamageLimb for this character
                bool inSubWithPartialOverflow = ch.CurrentHull != null && ch.Submarine != null &&
                                                scope.GetSubmarineOverflowRatio(ch.Submarine) < 0.999f;
                float ratio = (ch.CurrentHull != null && ch.Submarine != null)
                    ? scope.GetSubmarineOverflowRatio(ch.Submarine)
                    : scope.ProjectileOverflowScale;
                if (coveredByTurret)
                {
                    ratio = Math.Min(ratio, turretOverflow);
                }
                if (coveredByBulwark)
                {
                    ratio = inSubWithPartialOverflow
                        ? Math.Min(ratio, bulwarkOverflow)
                        : (ratio * bulwarkOverflow);
                }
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

            // Protect BOTH interior and exterior items belonging to a shielded submarine (or inside an absorbing turret umbrella)
            if (__instance.Submarine != null)
            {
                if (scope.IsSubmarineFullyShielded(__instance.Submarine))
                {
                    return false;
                }
                float overflow = scope.GetSubmarineOverflowRatio(__instance.Submarine);
                if (TryGetTurretBlastOverflowForPoint(scope, __instance.Submarine, __instance.WorldPosition, out float turretOverflow))
                {
                    overflow = Math.Min(overflow, turretOverflow);
                }
                if (overflow <= 0.001f)
                {
                    return false;
                }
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
                if (TryGetTurretBlastOverflowForPoint(scope, item.Submarine, item.WorldPosition, out float turretOverflow))
                {
                    overflow = Math.Min(overflow, turretOverflow);
                }
                if (overflow <= 0.001f)
                {
                    return false;
                }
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

        private static bool HasRecordedTurretBlasts(ExplosionContextScope scope)
        {
            return TurretBlastTable.TryGetValue(scope, out var list) && list != null && list.Count > 0;
        }

        private static bool TryGetTurretBlastOverflowForPoint(
            ExplosionContextScope scope,
            Submarine sub,
            Vector2 worldPos,
            out float bestOverflow)
        {
            bestOverflow = 1.0f;
            if (!TurretBlastTable.TryGetValue(scope, out var list) || list == null || list.Count == 0)
            {
                return false;
            }

            bool matched = false;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (!ReferenceEquals(rec.Submarine, sub)) { continue; }
                if (ShieldMath.TryTestTurretLocalCoverage(
                    rec.TurretPos,
                    rec.RadiusPx,
                    rec.FacingDeg,
                    rec.EffectiveArcDeg,
                    rec.MountCenterDeg,
                    worldPos,
                    scope.WorldPosition,
                    out _))
                {
                    matched = true;
                    if (rec.OverflowRatio < bestOverflow)
                    {
                        bestOverflow = rec.OverflowRatio;
                    }
                }
            }
            return matched;
        }

        private static bool TryInterceptExplosionCoreShields(
            SubmarineShieldManager mgr,
            Submarine sub,
            Vector2 boundaryPoint,
            Vector2 explosionWorldPos,
            float effectiveBlast,
            bool isEmp,
            bool isEnergy,
            out float overflowRatio)
        {
            overflowRatio = 1.0f;
            if (sub == null || sub.Removed || effectiveBlast <= 0f) { return false; }

            var list = ShieldStateStore.ActiveSubShields;
            List<(ShieldRuntimeState State, float Angle, int Priority)>? candidates = null;

            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (!SubmarineShieldManager.DoesShieldCoverPoint(st, sub, boundaryPoint, out float angle, explosionWorldPos)) { continue; }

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
                var res = mgr.ApplySubmarineShieldDamage(st, effectiveBlast * remainingRatio, isEmp, isEnergy, boundaryPoint, angle);
                if (res.Absorbed > 0f || res.Broke)
                {
                    anyAbsorbed = true;
                    remainingRatio *= res.OverflowRatio;
                }
            }

            overflowRatio = anyAbsorbed ? Math.Clamp(remainingRatio, 0f, 1f) : 1.0f;
            return anyAbsorbed;
        }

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

        private static bool HasRecordedBulwarkBlasts(ExplosionContextScope scope)
        {
            return BulwarkBlastTable.TryGetValue(scope, out var list) && list != null && list.Count > 0;
        }

        private static bool TryGetBulwarkBlastOverflowForCharacter(
            ExplosionContextScope scope,
            Vector2 blastWorldPos,
            Character target,
            out float overflowRatio)
        {
            overflowRatio = 1.0f;
            if (!BulwarkBlastTable.TryGetValue(scope, out var list) || list == null || list.Count == 0)
            {
                return false;
            }

            bool covered = false;
            float minOverflow = 1.0f;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (rec.Bearer == null || rec.Bearer.Removed) { continue; }

                bool isBearer = ReferenceEquals(target, rec.Bearer);
                if (!isBearer &&
                    (!ReferenceEquals(target.Submarine, rec.Submarine) ||
                     !PersonalShieldManager.IsFriendlyToBearer(rec.Bearer, target)))
                {
                    continue;
                }

                if (ShieldMath.TryTestBulwarkArcBlock(
                        rec.ArcCenter,
                        rec.RadiusPx,
                        rec.AimDir,
                        rec.FacingDeg,
                        rec.ArcWidthDeg,
                        rec.BearerPos,
                        isBearer,
                        blastWorldPos,
                        target.WorldPosition,
                        target.WorldPosition,
                        out _,
                        out _))
                {
                    covered = true;
                    if (rec.OverflowRatio < minOverflow)
                    {
                        minOverflow = rec.OverflowRatio;
                    }
                }
            }

            overflowRatio = covered ? Math.Clamp(minOverflow, 0f, 1f) : 1.0f;
            return covered;
        }

        private static void ApplyMeleeRepulsion(Character attacker, Submarine sub, Vector2 hitWorldPos, ShieldRuntimeState shield)
        {
            if (attacker == null || shield == null || !shield.IsOperational) { return; }
            if (!SubmarineShieldManager.IsHostileToTeam(attacker, sub.TeamID)) { return; }
            // Only apply melee repulsion to attackers outside the hull within close melee/ram range
            if (attacker.CurrentHull != null) { return; }
            if (Vector2.DistanceSquared(attacker.WorldPosition, hitWorldPos) > 420f * 420f) { return; }

            var collider = attacker.AnimController?.Collider;
            var mainBody = attacker.AnimController?.MainLimb?.body;
            var refBody = (collider != null && !collider.Removed) ? collider : mainBody;
            if (refBody == null || refBody.Removed) { return; }

            Vector2 outward;
            if (shield.ShieldDef.Category == ShieldCategory.SubmarineDirectional &&
                shield.Item != null &&
                !shield.Item.Removed)
            {
                outward = attacker.WorldPosition - shield.Item.WorldPosition;
                if (outward.LengthSquared() < 1f) { outward = hitWorldPos - shield.Item.WorldPosition; }
                outward = outward.LengthSquared() >= 1f ? Vector2.Normalize(outward) : Vector2.UnitY;
            }
            else if (ShieldMath.TryGetSubmarineRoundedBox(sub, ShieldDefinitions.Settings.OuterEnvelopePaddingPx, out ShieldMath.SubmarineEnvelope env))
            {
                ShieldMath.EvaluateRoundedBoxSdf(attacker.WorldPosition, in env, out _, out outward);
                if (outward.LengthSquared() < 1e-4f) { outward = Vector2.UnitY; }
            }
            else
            {
                outward = attacker.WorldPosition - sub.WorldPosition;
                if (outward.LengthSquared() < 1f) { outward = hitWorldPos - sub.WorldPosition; }
                outward = outward.LengthSquared() >= 1f ? Vector2.Normalize(outward) : Vector2.UnitY;
            }

            float boost = (shield.OverchargeMode && shield.ShieldDef.SupportsOvercharge)
                ? (1f + ShieldDefinitions.GlobalRules.OverchargeKnockbackBonus)
                : 1.0f;
            boost *= ShieldMath.ComputeFocusKnockbackMultiplier(shield.ShieldDef, shield.FocusMode);

            Vector2 refVelSim = sub.Velocity;
            Vector2 relVelSim = refBody.LinearVelocity - refVelSim;
            float mass = Math.Max(10f, attacker.Mass);

            Vector2 deltaV = ShieldMath.ComputeRimBounceDeltaV(
                relVelSim,
                outward,
                mass,
                boost,
                maxOutwardSpeedCap: 10.5f * boost,
                out _);

            if (deltaV.LengthSquared() > 1e-4f)
            {
                SubmarineShieldManager.ApplyUniformRagdollImpulse(attacker, deltaV, refVelSim, maxSpeedPad: 5f);
            }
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

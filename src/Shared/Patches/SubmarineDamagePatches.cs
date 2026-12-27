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
        private struct ActiveStructureAttackContext
        {
            public Structure? Target;
            public bool HandledByOverload2;
            public bool IsEmp;
            public bool IsEnergy;
            public bool Repulsed;
        }

        private struct DepthDamageScopeState
        {
            public bool Active;
            public bool Previous;
        }

        [ThreadStatic]
        private static ActiveStructureAttackContext _activeStructureAttack;

        [ThreadStatic]
        private static bool _inUpdateDepthDamage;

        private static readonly List<(ShieldRuntimeState State, float Angle, int Priority)> _coreCandidatesScratch =
            new List<(ShieldRuntimeState, float, int)>(4);
        private static bool _coreScratchInUse;
        private static readonly Comparison<(ShieldRuntimeState State, float Angle, int Priority)> CoreCandidateComparison =
            (a, b) =>
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                return cmp != 0 ? cmp : (a.State.Item?.ID ?? 0).CompareTo(b.State.Item?.ID ?? 0);
            };

        private struct AttackScaleState
        {
            public bool Scaled;
            public float OriginalMultiplier;
            public bool GuardedStructure;
            public ActiveStructureAttackContext PreviousStructureAttack;
        }

        private struct ExplosionScopeState
        {
            public ExplosionContextScope? Scope;
            public List<Submarine>? AddedIgnoredSubs;
        }

        private struct DamageCharsState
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

        internal static void ClearRuntimeCaches()
        {
            TurretBlastTable.Clear();
            BulwarkBlastTable.Clear();
            _activeStructureAttack = default;
            _inUpdateDepthDamage = false;
            _coreCandidatesScratch.Clear();
            _coreScratchInUse = false;
        }

        internal static MethodInfo? FindItemApplyStatusEffectsMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Item), nameof(Item.ApplyStatusEffects),
                new[] { typeof(ActionType), typeof(float), typeof(Character), typeof(Limb) }, preferredExactLength: 7);

        internal static MethodInfo? FindStructureAddDamageIndexMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Structure), nameof(Structure.AddDamage),
                new[] { typeof(int), typeof(float), typeof(Character) }, preferredExactLength: 5);

        internal static MethodInfo? FindStructureAddDamageAttackMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Structure), nameof(Structure.AddDamage),
                new[] { typeof(Character), typeof(Vector2), typeof(Attack), typeof(Vector2), typeof(float) }, preferredExactLength: 6);

        internal static MethodInfo? FindItemAddDamageMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Item), nameof(Item.AddDamage),
                new[] { typeof(Character), typeof(Vector2), typeof(Attack), typeof(Vector2), typeof(float) }, preferredExactLength: 6);

        internal static MethodInfo? FindExplosionExplodeMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Explosion), nameof(Explosion.Explode),
                new[] { typeof(Vector2), typeof(Entity), typeof(Character) }, preferredExactLength: 3);

        internal static MethodInfo? FindExplosionDamageCharactersMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Explosion), nameof(Explosion.DamageCharacters),
                new[] { typeof(Vector2), typeof(Attack), typeof(float), typeof(Entity), typeof(Character), typeof(float) }, preferredExactLength: 6);

        public static void Register(Harmony harmony)
        {
            var t = typeof(SubmarineDamagePatches);

            HarmonyTargetResolver.TryPatch(harmony, FindStructureAddDamageIndexMethod(), t,
                "SubmarineDamagePatches: failed to locate Structure.AddDamage(int, float, Character, ...).",
                prefix: nameof(StructureAddDamageIndexPrefix));

            HarmonyTargetResolver.TryPatch(harmony, FindStructureAddDamageAttackMethod(), t,
                "SubmarineDamagePatches: failed to locate Structure.AddDamage(Character, Vector2, Attack, Vector2, float, ...).",
                prefix: nameof(StructureAddDamageAttackPrefix), finalizer: nameof(AttackMultiplierFinalizer));

            HarmonyTargetResolver.TryPatch(harmony, FindItemAddDamageMethod(), t,
                "SubmarineDamagePatches: failed to locate Item.AddDamage(Character, Vector2, Attack, Vector2, float, ...).",
                prefix: nameof(ItemAddDamagePrefix), finalizer: nameof(AttackMultiplierFinalizer));

            HarmonyTargetResolver.TryPatch(harmony, FindExplosionExplodeMethod(), t,
                "SubmarineDamagePatches: failed to locate Explosion.Explode(Vector2, Entity, Character, ...).",
                prefix: nameof(ExplosionExplodePrefix), finalizer: nameof(ExplosionExplodeFinalizer));

            HarmonyTargetResolver.TryPatch(harmony, FindExplosionDamageCharactersMethod(), t,
                "SubmarineDamagePatches: failed to locate Explosion.DamageCharacters(Vector2, Attack, float, Entity, Character, float, ...).",
                prefix: nameof(ExplosionDamageCharactersPrefix), finalizer: nameof(ExplosionDamageCharactersFinalizer));

            HarmonyTargetResolver.TryPatch(harmony, AccessTools.PropertySetter(typeof(Item), nameof(Item.Condition)), t,
                "SubmarineDamagePatches: failed to locate Item.set_Condition.",
                prefix: nameof(ItemSetConditionPrefix));

            HarmonyTargetResolver.TryPatch(harmony, AccessTools.PropertySetter(typeof(PowerContainer), nameof(PowerContainer.Charge)), t,
                "SubmarineDamagePatches: failed to locate PowerContainer.set_Charge.",
                prefix: nameof(PowerContainerSetChargePrefix));

            HarmonyTargetResolver.TryPatch(harmony, FindItemApplyStatusEffectsMethod(), t,
                "SubmarineDamagePatches: failed to locate Item.ApplyStatusEffects(ActionType, float, Character, Limb, ...).",
                prefix: nameof(ItemApplyStatusEffectsPrefix));

            HarmonyTargetResolver.TryPatch(harmony, AccessTools.Method(typeof(SubmarineBody), "UpdateDepthDamage", new[] { typeof(float) }), t,
                "SubmarineDamagePatches: could not locate SubmarineBody.UpdateDepthDamage(float).",
                prefix: nameof(SubmarineBodyUpdateDepthDamagePrefix),
                finalizer: nameof(SubmarineBodyUpdateDepthDamageFinalizer));
        }

        [HarmonyPriority(Priority.High)]
        private static bool SubmarineBodyUpdateDepthDamagePrefix(SubmarineBody __instance, out DepthDamageScopeState __state)
        {
            __state = default;
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Submarine == null) { return true; }
                var mgr = SubmarineShieldManager.Instance;
                if (mgr != null && mgr.IsSubmarineCrushBuffered(__instance.Submarine))
                {
                    return false;
                }

                // Mark thread-local depth-damage scope so StructureAddDamageIndexPrefix NEVER intercepts
                // unbuffered crush-depth wall ticks (past +300/+500 m cap, in Focus Mode, or on Bastion turrets).
                __state = new DepthDamageScopeState { Active = true, Previous = _inUpdateDepthDamage };
                _inUpdateDepthDamage = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"SubmarineBody.UpdateDepthDamage prefix error: {ex.Message}");
            }
            return true;
        }

        private static Exception? SubmarineBodyUpdateDepthDamageFinalizer(DepthDamageScopeState __state, Exception? __exception)
        {
            if (__state.Active)
            {
                _inUpdateDepthDamage = __state.Previous;
            }
            return __exception;
        }

        // ---- 1a. Structure.AddDamage Overload 1 (Section Index + Float Damage) ----

        [HarmonyPriority(Priority.High)]
        private static bool StructureAddDamageIndexPrefix(
            Structure __instance,
            int sectionIndex,
            ref float damage,
            Character attacker)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative) { return true; }
                if (_inUpdateDepthDamage) { return true; }
                if (__instance?.Submarine == null || !float.IsFinite(damage) || damage <= 0f) { return true; } // Never block welding repairs

                bool inOverload2 = ReferenceEquals(__instance, _activeStructureAttack.Target);
                if (inOverload2 && _activeStructureAttack.HandledByOverload2) { return true; }

                var sub = __instance.Submarine;
                if (sub.GodMode || !__instance.HasBody || __instance.IsPlatform || __instance.Indestructible) { return true; }
                if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.CurrentExplosionScope == null) { return true; }

                var mgr = SubmarineShieldManager.Instance;
                if (mgr == null) { return true; }

                Vector2 sectionPos = __instance.SectionPosition(sectionIndex, world: true);
                var expScope = ShieldStateStore.CurrentExplosionScope;
                if (expScope != null)
                {
                    if (TryResolveSubExplosionOverflow(expScope, sub, sectionPos, out float expOverflow, out bool evaluated))
                    {
                        if (expOverflow <= 0.001f) { return false; }
                        damage *= expOverflow;
                        return damage > 0.001f;
                    }
                    if (evaluated) { return true; }
                }

                if (!IsOuterWallSection(__instance, sectionIndex) || IsInternalAttacker(attacker, sub) || !mgr.HasOperationalShield(sub))
                {
                    return true;
                }

                bool isEmp = inOverload2 && _activeStructureAttack.IsEmp;
                bool isEnergy = inOverload2 && _activeStructureAttack.IsEnergy;
                Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : (expScope != null ? expScope.WorldPosition : sectionPos);
                if (mgr.TryInterceptSubmarineAttack(sub, sectionPos, attackOrigin, damage, isEmp, isEnergy, isCrushDepth: false, attacker, out var shield, out float overflow))
                {
                    if (attacker != null && shield != null && (!inOverload2 || !_activeStructureAttack.Repulsed))
                    {
                        ApplyMeleeRepulsion(attacker, sub, sectionPos, shield);
                        if (inOverload2) { _activeStructureAttack.Repulsed = true; }
                    }
                    if (overflow <= 0.001f) { return false; }
                    damage *= overflow;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Structure.AddDamage(index) prefix error: {ex.Message}");
            }

            return true;
        }

        // ---- 1b. Structure.AddDamage Overload 2 (Attack -> AttackResult) ----

        [HarmonyPriority(Priority.High)]
        private static bool StructureAddDamageAttackPrefix(
            Structure __instance,
            Character attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection,
            float deltaTime,
            ref AttackResult __result,
            out AttackScaleState __state)
        {
            __state = default;
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Submarine == null || attack == null) { return true; }
                var sub = __instance.Submarine;
                if (sub.GodMode || !__instance.HasBody || __instance.IsPlatform || __instance.Indestructible) { return true; }
                if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.CurrentExplosionScope == null) { return true; }

                float rawDamage = attack.GetStructureDamage(deltaTime);
                if (!float.IsFinite(rawDamage) || rawDamage <= 0f) { return true; } // Never block repair tools

                var mgr = SubmarineShieldManager.Instance;
                if (mgr == null) { return true; }

                var expScope = ShieldStateStore.CurrentExplosionScope;
                if (expScope != null)
                {
                    if (TryResolveSubExplosionOverflow(expScope, sub, worldPosition, out float expOverflow, out bool evaluated))
                    {
                        if (expOverflow <= 0.001f)
                        {
                            __result = new AttackResult(new List<Affliction>(), null);
                            return false;
                        }
                        __state = new AttackScaleState
                        {
                            Scaled = true,
                            OriginalMultiplier = attack.DamageMultiplier,
                            GuardedStructure = true,
                            PreviousStructureAttack = _activeStructureAttack
                        };
                        _activeStructureAttack = new ActiveStructureAttackContext
                        {
                            Target = __instance,
                            HandledByOverload2 = true
                        };
                        attack.DamageMultiplier *= expOverflow;
                        return true;
                    }
                    if (evaluated) { return true; }
                }

                if (IsInternalAttacker(attacker, sub) || !mgr.HasOperationalShield(sub))
                {
                    return true;
                }

                ClassifyAttack(attack, out bool isEmp, out bool isEnergy);
                int secIdx = __instance.FindSectionIndex(worldPosition, world: true, clamp: true);
                if (!IsOuterWallSection(__instance, secIdx))
                {
                    // Push context so any splashed outer sections within DamageRange preserve EMP/Energy & single-repulsion
                    __state = new AttackScaleState
                    {
                        GuardedStructure = true,
                        PreviousStructureAttack = _activeStructureAttack
                    };
                    _activeStructureAttack = new ActiveStructureAttackContext
                    {
                        Target = __instance,
                        HandledByOverload2 = false,
                        IsEmp = isEmp,
                        IsEnergy = isEnergy,
                        Repulsed = false
                    };
                    return true;
                }

                Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : (expScope != null ? expScope.WorldPosition : worldPosition);

                if (mgr.TryInterceptSubmarineAttack(sub, worldPosition, attackOrigin, rawDamage, isEmp, isEnergy, isCrushDepth: false, attacker, out var shield, out float overflow))
                {
                    if (attacker != null && shield != null) { ApplyMeleeRepulsion(attacker, sub, worldPosition, shield); }
                    if (overflow <= 0.001f)
                    {
                        __result = new AttackResult(new List<Affliction>(), null);
                        return false;
                    }
                    __state = new AttackScaleState
                    {
                        Scaled = true,
                        OriginalMultiplier = attack.DamageMultiplier,
                        GuardedStructure = true,
                        PreviousStructureAttack = _activeStructureAttack
                    };
                    _activeStructureAttack = new ActiveStructureAttackContext
                    {
                        Target = __instance,
                        HandledByOverload2 = true,
                        IsEmp = isEmp,
                        IsEnergy = isEnergy,
                        Repulsed = true
                    };
                    attack.DamageMultiplier *= overflow;
                }
                else
                {
                    // Uncovered worldPosition may still splash onto covered adjacent sections in DamageRange:
                    // preserve isEmp/isEnergy classification and cap repulsion to once per attack.
                    __state = new AttackScaleState
                    {
                        GuardedStructure = true,
                        PreviousStructureAttack = _activeStructureAttack
                    };
                    _activeStructureAttack = new ActiveStructureAttackContext
                    {
                        Target = __instance,
                        HandledByOverload2 = false,
                        IsEmp = isEmp,
                        IsEnergy = isEnergy,
                        Repulsed = false
                    };
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Structure.AddDamage(Attack) prefix error: {ex.Message}");
            }

            return true;
        }

        // ---- 2. Item.AddDamage (Protect Exterior Devices / Turrets / Hatches / Exterior Emitters) ----

        [HarmonyPriority(Priority.High)]
        private static bool ItemAddDamagePrefix(
            Item __instance,
            Character attacker,
            Vector2 worldPosition,
            Attack attack,
            Vector2 impulseDirection,
            float deltaTime,
            ref AttackResult __result,
            out AttackScaleState __state)
        {
            __state = default;
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Submarine == null || attack == null) { return true; }
                if (__instance.Indestructible || __instance.InvulnerableToDamage) { return true; }
                bool isExteriorDoor = __instance.GetComponent<Door>() is { LinkedGap: { IsRoomToRoom: false } };
                if (__instance.CurrentHull != null && !isExteriorDoor) { return true; }
                if (ShieldStateStore.ActiveSubShields.Count == 0 && ShieldStateStore.CurrentExplosionScope == null) { return true; }

                float rawDamage = attack.GetItemDamage(deltaTime, __instance.Prefab.ItemDamageMultiplier);
                if (!float.IsFinite(rawDamage) || rawDamage <= 0f) { return true; }

                var mgr = SubmarineShieldManager.Instance;
                var sub = __instance.Submarine;
                if (mgr == null || IsInternalAttacker(attacker, sub)) { return true; }

                Vector2 hitPos = worldPosition == Vector2.Zero ? __instance.WorldPosition : worldPosition;
                var expScope = ShieldStateStore.CurrentExplosionScope;
                if (expScope != null)
                {
                    if (TryResolveSubExplosionOverflow(expScope, sub, hitPos, out float expOverflow, out bool evaluated))
                    {
                        if (expOverflow <= 0.001f)
                        {
                            __result = new AttackResult(new List<Affliction>(), null);
                            return false;
                        }
                        __state = new AttackScaleState { Scaled = true, OriginalMultiplier = attack.DamageMultiplier };
                        attack.DamageMultiplier *= expOverflow;
                        return true;
                    }
                    if (evaluated) { return true; }
                }

                if (!mgr.HasOperationalShield(sub)) { return true; }

                ClassifyAttack(attack, out bool isEmp, out bool isEnergy);
                Vector2 attackOrigin = attacker != null ? attacker.WorldPosition : (expScope != null ? expScope.WorldPosition : hitPos);

                if (mgr.TryInterceptSubmarineAttack(sub, hitPos, attackOrigin, rawDamage, isEmp, isEnergy, isCrushDepth: false, attacker, out var shield, out float overflow))
                {
                    if (attacker != null && shield != null) { ApplyMeleeRepulsion(attacker, sub, hitPos, shield); }
                    if (overflow <= 0.001f)
                    {
                        __result = new AttackResult(new List<Affliction>(), null);
                        return false;
                    }
                    __state = new AttackScaleState { Scaled = true, OriginalMultiplier = attack.DamageMultiplier };
                    attack.DamageMultiplier *= overflow;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Item.AddDamage prefix error: {ex.Message}");
            }

            return true;
        }

        private static Exception? AttackMultiplierFinalizer(Attack attack, AttackScaleState __state, Exception? __exception)
        {
            if (__state.GuardedStructure) { _activeStructureAttack = __state.PreviousStructureAttack; }
            if (__state.Scaled && attack != null) { attack.DamageMultiplier = __state.OriginalMultiplier; }
            return __exception;
        }

        // ---- 3. Scoped Explosion.Explode + DamageCharacters + Item/PowerContainer Guards ----

        [HarmonyPriority(Priority.High)]
        private static void ExplosionExplodePrefix(
            Explosion __instance,
            Vector2 worldPosition,
            Entity damageSource,
            Character attacker,
            out ExplosionScopeState __state)
        {
            __state = default;
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }

                if (ShieldStateStore.ActiveSubShields.Count == 0 &&
                    ShieldStateStore.ActiveDomes.Count == 0 &&
                    ShieldStateStore.ActivePersonalShields.Count == 0 &&
                    ShieldStateStore.ActiveBreachSeals.Count == 0)
                {
                    return;
                }

                float range = __instance.Attack != null ? Math.Max(__instance.Attack.DamageRange, __instance.Attack.Range) : 250f;
                if (!float.IsFinite(range) || range <= 1f) { range = 250f; }

                var scope = ShieldStateStore.BeginExplosionScope(worldPosition, range, __instance.EmpStrength, damageSource, attacker);
                __state = new ExplosionScopeState { Scope = scope };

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
                    baseDmg = Math.Max(__instance.Attack.StructureDamage, Math.Max(__instance.Attack.ItemDamage, __instance.Attack.GetTotalCharacterDamage()));
                    // Normalize out any stale Attack.DamageMultiplier drift because Explosion.Explode resets it to 1f internally
                    float atkMult = __instance.Attack.DamageMultiplier;
                    if (float.IsFinite(atkMult) && atkMult > 0.001f && MathF.Abs(atkMult - 1f) > 0.001f)
                    {
                        baseDmg /= atkMult;
                    }
                }

                if (isEmp) { baseDmg = Math.Max(baseDmg, __instance.EmpStrength * 100f); }
                baseDmg *= scope.ProjectileOverflowScale;
                if (!float.IsFinite(baseDmg) || baseDmg <= 0.01f) { return; }

                // Suppress ItemSetConditionPrefix / PowerContainerSetChargePrefix during Aegis's own shield pre-evaluation
                using (InternalConditionMutationScope.Enter())
                {
                    Hull? originHull = Hull.FindHull(worldPosition, null, useWorldCoordinates: true, inclusive: false);
                    var mgr = SubmarineShieldManager.Instance;
                    var pMgr = PersonalShieldManager.Instance;

                    if (mgr != null && Submarine.Loaded != null)
                    {
                        EvaluateExplosionSubmarines(__instance, mgr, scope, worldPosition, range, baseDmg, isEmp, isEnergy, attacker, originHull, ref __state);
                    }

                    if (pMgr != null && ShieldStateStore.ActiveDomes.Count > 0)
                    {
                        EvaluateExplosionDomes(pMgr, scope, worldPosition, range, baseDmg, isEmp, isEnergy, originHull);
                    }

                    // Route unshielded EMP blasts to nearby Breach-Seal projectors after both Turrets and Domes are evaluated
                    if (isEmp && mgr != null)
                    {
                        scope.IsPointEmpShielded = point => IsPointFullyEmpShielded(scope, point);
                        mgr.ApplyEmpToBreachSealsInRange(worldPosition, range, scope);
                    }

                    if (pMgr != null && ShieldStateStore.ActivePersonalShields.Count > 0)
                    {
                        EvaluateExplosionBulwarks(pMgr, scope, worldPosition, range, baseDmg, isEmp, isEnergy, attacker, originHull);
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Explosion.Explode prefix error: {ex.Message}");
            }
        }

        private static void EvaluateExplosionSubmarines(
            Explosion explosion,
            SubmarineShieldManager mgr,
            ExplosionContextScope scope,
            Vector2 worldPosition,
            float range,
            float baseDmg,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            Hull? originHull,
            ref ExplosionScopeState scopeState)
        {
            var subs = Submarine.Loaded;
            if (subs == null) { return; }
            float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            var subShields = ShieldStateStore.ActiveSubShields;

            for (int i = 0; i < subs.Count; i++)
            {
                var sub = subs[i];
                if (sub == null || sub.Removed || !mgr.HasOperationalShield(sub)) { continue; }

                // Internal explosion inside this submarine's own hull bypasses exterior sub shield
                if (originHull != null && ReferenceEquals(originHull.Submarine, sub))
                {
                    scope.EvaluatedSubmarines.Add(sub);
                    continue;
                }

                // Friendly exterior attackers still receive hull/electronics protection (ApplySubmarineShieldDamage
                // enforces !isFriendlyAttacker so crew can never farm Heavy Core capacitor charge from friendly EMP).
                CharacterTeamType effectiveSubTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub);
                bool isFriendlyAttacker = attacker != null && ShieldManagerHelpers.IsCharacterFriendlyToTeam(attacker, effectiveSubTeam);

                // Compute adaptive rounded-box envelope up front so EMP/Energy blasts prioritize PhaseEmp Heavy Core
                // BEFORE conventional Bastion turrets (matching TryInterceptSubmarineAttack priority = 0).
                bool hasRoundedBox = ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out ShieldMath.SubmarineEnvelope env);
                float coreDistToBoundary = float.MaxValue;
                Vector2 coreBoundaryPoint = worldPosition;
                if (hasRoundedBox)
                {
                    float sdf = ShieldMath.EvaluateRoundedBoxSdf(worldPosition, in env, out Vector2 closestSurfacePt, out _);
                    coreDistToBoundary = Math.Max(0f, sdf);
                    coreBoundaryPoint = sdf <= 0f ? worldPosition : closestSurfacePt;
                }

                float phaseEmpPriorRatio = 1.0f;
                bool phaseEmpEngaged = false;
                if ((isEmp || isEnergy) && hasRoundedBox && coreDistToBoundary <= range)
                {
                    float empFalloff = Math.Clamp(1f - (coreDistToBoundary / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);
                    if (TryInterceptSubmarineCoreShields(mgr, sub, coreBoundaryPoint, baseDmg * empFalloff, isEmp, isEnergy, out float phaseOverflow, worldPosition, isFriendlyAttacker, phaseEmpOnly: true))
                    {
                        phaseEmpEngaged = true;
                        phaseEmpPriorRatio = Math.Clamp(phaseOverflow, 0f, 1f);
                        float phaseCombined = Math.Clamp(phaseEmpPriorRatio * scope.ProjectileOverflowScale, 0f, 1f);
                        if (phaseCombined <= 0.001f)
                        {
                            scope.EvaluatedSubmarines.Add(sub);
                            scope.AbsorbedSubmarines.Add(sub);
                            if (explosion.IgnoredSubmarines != null && explosion.IgnoredSubmarines.Add(sub))
                            {
                                scopeState.AddedIgnoredSubs ??= new List<Submarine>();
                                scopeState.AddedIgnoredSubs.Add(sub);
                            }
                            continue;
                        }
                    }
                }

                // 3a-i. Turret-local SubmarineDirectional shields (finite local radius + arc)
                bool turretEngaged = false;
                bool anyTurretFullyContainsBlast = false;
                float turretRemainingRatio = phaseEmpPriorRatio;
                float minFullTurretSpillDist = float.MaxValue;
                List<TurretBlastRecord>? subTurretRecords = null;

                for (int s = 0; s < subShields.Count && turretRemainingRatio > 0.0001f; s++)
                {
                    var st = subShields[s];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional || !ReferenceEquals(st.Item.Submarine, sub)) { continue; }

                    SubmarineShieldManager.GetTurretMountLimits(
                        st, out float mountCenterDeg, out float mountSweepDeg, out float effectiveArcDeg, out float localRadiusPx);
                    ShieldMath.ResolveTurretArc(
                        st.FacingAngleDeg, mountCenterDeg, mountSweepDeg, effectiveArcDeg,
                        out float resolvedFacingDeg, out float resolvedArcDeg);
                    Vector2 turretPos = SubmarineShieldManager.GetTurretShieldOriginWorldPos(st.Item);
                    Vector2 deltaFromTurret = worldPosition - turretPos;
                    float distToTurret = deltaFromTurret.Length();
                    if (distToTurret > localRadiusPx + range) { continue; }

                    float angleToBlast = distToTurret > 1f ? ShieldMath.VectorToAngleDeg(deltaFromTurret) : resolvedFacingDeg;
                    if (distToTurret > 1f && !ShieldMath.IsAngleInArc(angleToBlast, resolvedFacingDeg, resolvedArcDeg)) { continue; }

                    Vector2 dirFromTurret = distToTurret > 1f ? deltaFromTurret / distToTurret : ShieldMath.AngleDegToVector(resolvedFacingDeg);
                    Vector2 turretBoundaryPt = distToTurret <= localRadiusPx ? worldPosition : (turretPos + dirFromTurret * localRadiusPx);
                    float turretFalloff = Math.Clamp(1f - (Math.Max(0f, distToTurret - localRadiusPx) / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);

                    var res = mgr.ApplySubmarineShieldDamage(st, baseDmg * turretFalloff * turretRemainingRatio, isEmp, isEnergy, turretBoundaryPt, angleToBlast, isFriendlyAttacker: isFriendlyAttacker);
                    if (res.Absorbed > 0f || res.Broke)
                    {
                        turretEngaged = true;
                        turretRemainingRatio *= res.OverflowRatio;
                        // Never grant full-submarine blast immunity on a narrow 90°-105° turret cone (blast spills outside cone!)
                        if (resolvedArcDeg >= 359.5f && distToTurret + range <= localRadiusPx) { anyTurretFullyContainsBlast = true; }
                        minFullTurretSpillDist = Math.Min(minFullTurretSpillDist, Math.Max(0f, localRadiusPx - distToTurret));

                        subTurretRecords ??= new List<TurretBlastRecord>(2);
                        subTurretRecords.Add(new TurretBlastRecord
                        {
                            Submarine = sub,
                            TurretPos = turretPos,
                            RadiusPx = localRadiusPx,
                            FacingDeg = resolvedFacingDeg,
                            EffectiveArcDeg = resolvedArcDeg,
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

                if (turretEngaged && turretCombinedOverflow <= 0.001f && anyTurretFullyContainsBlast)
                {
                    scope.EvaluatedSubmarines.Add(sub);
                    scope.AbsorbedSubmarines.Add(sub);
                    if (explosion.IgnoredSubmarines != null && explosion.IgnoredSubmarines.Add(sub))
                    {
                        scopeState.AddedIgnoredSubs ??= new List<Submarine>();
                        scopeState.AddedIgnoredSubs.Add(sub);
                    }
                    continue;
                }

                // 3a-ii. Whole-submarine Submarine360 / remaining SubmarinePhaseEmp cores against adaptive rounded-box envelope
                bool evaluatedCore = phaseEmpEngaged;
                if (hasRoundedBox && coreDistToBoundary <= range)
                {
                    // When a turret absorbed 100% locally but the blast extends outside its local umbrella,
                    // still evaluate operational 360°/Phase-EMP Core shields for uncovered blast exposure!
                    bool uncoveredTurretSpill = turretEngaged && turretCombinedOverflow <= 0.001f && !anyTurretFullyContainsBlast;
                    float coreDamageScale = uncoveredTurretSpill ? phaseEmpPriorRatio : (turretEngaged ? turretRemainingRatio : phaseEmpPriorRatio);

                    if (coreDamageScale > 0.001f)
                    {
                        float effectiveDist = (uncoveredTurretSpill && minFullTurretSpillDist < float.MaxValue)
                            ? Math.Max(coreDistToBoundary, minFullTurretSpillDist)
                            : coreDistToBoundary;
                        float falloff = Math.Clamp(1f - (effectiveDist / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);

                        if (TryInterceptSubmarineCoreShields(mgr, sub, coreBoundaryPoint, baseDmg * falloff * coreDamageScale, isEmp, isEnergy, out float coreOverflow, worldPosition, isFriendlyAttacker, skipPhaseEmp: phaseEmpEngaged))
                        {
                            evaluatedCore = true;
                            float combinedOverflow = Math.Clamp(coreOverflow * coreDamageScale * scope.ProjectileOverflowScale, 0f, 1f);
                            if (combinedOverflow <= 0.001f)
                            {
                                scope.AbsorbedSubmarines.Add(sub);
                                if (explosion.IgnoredSubmarines != null && explosion.IgnoredSubmarines.Add(sub))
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
                        else if (phaseEmpEngaged)
                        {
                            float combinedOverflow = Math.Clamp(phaseEmpPriorRatio * scope.ProjectileOverflowScale, 0f, 1f);
                            if (combinedOverflow < 0.999f)
                            {
                                scope.SubOverflowRatios[sub] = combinedOverflow;
                            }
                        }
                    }

                    scope.EvaluatedSubmarines.Add(sub);
                }

                if ((turretEngaged || phaseEmpEngaged) && !evaluatedCore) { scope.EvaluatedSubmarines.Add(sub); }
            }
        }

        private static void EvaluateExplosionDomes(
            PersonalShieldManager pMgr,
            ExplosionContextScope scope,
            Vector2 worldPosition,
            float range,
            float baseDmg,
            bool isEmp,
            bool isEnergy,
            Hull? originHull)
        {
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome == null || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                // Enforce same-submarine wall containment for interior Sanctuary Domes
                if (originHull != null && !ReferenceEquals(originHull.Submarine, dome.Item.Submarine)) { continue; }

                Vector2 domeCenter = dome.Item.WorldPosition;
                float domeSubOnlyScale = 1.0f;
                if (dome.Item.Submarine != null && dome.Item.CurrentHull != null &&
                    TryResolveSubExplosionOverflow(scope, dome.Item.Submarine, domeCenter, out float domeSubOv, out _))
                {
                    if (domeSubOv <= 0.001f) { continue; }
                    domeSubOnlyScale = scope.ProjectileOverflowScale > 0.001f
                        ? Math.Clamp(domeSubOv / scope.ProjectileOverflowScale, 0f, 1f)
                        : 1.0f;
                }

                float radius = GetEffectiveDomeRadius(dome);
                float dist = Vector2.Distance(worldPosition, domeCenter);
                if (dist <= radius || dist > radius + range) { continue; }

                Vector2 dirToCenter = domeCenter - worldPosition;
                if (dirToCenter.LengthSquared() > 1f) { dirToCenter.Normalize(); }
                Vector2 boundaryPt = domeCenter - dirToCenter * radius;
                float falloff = Math.Clamp(1f - (Math.Max(0f, dist - radius) / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);

                var res = pMgr.ApplyDamageToShieldState(dome, baseDmg * falloff * domeSubOnlyScale, isEmp, isEnergy, boundaryPt, ShieldMath.VectorToAngleDeg(boundaryPt - domeCenter), 1.0f);
                if (res.OverflowRatio <= 0.001f)
                {
                    scope.AbsorbedDomeIds.Add(dome.Item.ID);
                }
                else if (res.OverflowRatio < 0.999f)
                {
                    scope.DomeOverflowRatios[dome.Item.ID] = Math.Clamp(res.OverflowRatio, 0f, 1f);
                }
            }
        }

        private static void EvaluateExplosionBulwarks(
            PersonalShieldManager pMgr,
            ExplosionContextScope scope,
            Vector2 worldPosition,
            float range,
            float baseDmg,
            bool isEmp,
            bool isEnergy,
            Character? attacker,
            Hull? originHull)
        {
            var personal = ShieldStateStore.ActivePersonalShields;
            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (!PersonalShieldManager.TryResolveActiveProstheticBulwark(
                        st, attacker: null,
                        out Character? bearer, out _, out Vector2 arcCenter, out Vector2 aimDir,
                        out float facingDeg, out float radiusPx, out float arcWidthDeg) ||
                    bearer == null)
                {
                    continue;
                }

                if (attacker != null && !ReferenceEquals(attacker, bearer) &&
                    PersonalShieldManager.IsDisallowedFriendlyFireForPair(bearer, attacker))
                {
                    continue;
                }
                if (originHull != null && !ReferenceEquals(originHull.Submarine, bearer.Submarine)) { continue; }

                float bearerPriorScale = 1.0f;
                if (bearer.Submarine != null && bearer.CurrentHull != null &&
                    TryResolveSubExplosionOverflow(scope, bearer.Submarine, bearer.WorldPosition, out float subOv, out _))
                {
                    if (subOv <= 0.001f) { continue; }
                    bearerPriorScale *= scope.ProjectileOverflowScale > 0.001f
                        ? Math.Clamp(subOv / scope.ProjectileOverflowScale, 0f, 1f)
                        : 1.0f;
                }
                if (TryGetDomeBlastOverflowForPoint(bearer.WorldPosition, scope, bearer.CurrentHull != null ? bearer.Submarine : null, out float domeOv))
                {
                    if (domeOv <= 0.001f) { continue; }
                    bearerPriorScale *= domeOv;
                }

                Vector2 deltaFromArc = worldPosition - arcCenter;
                float dist = deltaFromArc.Length();
                if (dist <= radiusPx || dist > radiusPx + range) { continue; }

                float angleToBlast = ShieldMath.VectorToAngleDeg(deltaFromArc);
                if (!ShieldMath.IsAngleInArc(angleToBlast, facingDeg, arcWidthDeg)) { continue; }

                Vector2 boundaryPt = arcCenter + (deltaFromArc / dist) * radiusPx;
                float falloff = Math.Clamp(1f - (Math.Max(0f, dist - radiusPx) / Math.Max(1f, range)) * 0.75f, 0.25f, 1.0f);

                st.FacingAngleDeg = facingDeg;
                var res = pMgr.ApplyDamageToShieldState(st, baseDmg * falloff * bearerPriorScale, isEmp, isEnergy, boundaryPt, angleToBlast, 1.0f);
                if (res.Absorbed > 0f || res.Broke)
                {
                    scope.EvaluatedPersonalBulwarkIds.Add(st.Item.ID);
                    BulwarkBlastTable.GetOrCreateValue(scope).Add(new BulwarkBlastRecord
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

        private static Exception? ExplosionExplodeFinalizer(Explosion __instance, ExplosionScopeState __state, Exception? __exception)
        {
            if (__state.Scope != null)
            {
                __state.Scope.FlushPendingEmpLockouts();

                if (__instance?.IgnoredSubmarines != null && __state.AddedIgnoredSubs != null)
                {
                    for (int i = 0; i < __state.AddedIgnoredSubs.Count; i++)
                    {
                        __instance.IgnoredSubmarines.Remove(__state.AddedIgnoredSubs[i]);
                    }
                }

                TurretBlastTable.Remove(__state.Scope);
                BulwarkBlastTable.Remove(__state.Scope);
                ShieldStateStore.EndExplosionScope(__state.Scope);
            }
            return __exception;
        }

        [HarmonyPriority(Priority.High)]
        private static void ExplosionDamageCharactersPrefix(
            Explosion __instance,
            Vector2 worldPosition,
            out DamageCharsState __state)
        {
            __state = default;
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance == null) { return; }

                var scope = ShieldStateStore.CurrentExplosionScope;
                bool hasTurretBlasts = scope != null && TurretBlastTable.TryGetValue(scope, out var tList) && tList != null && tList.Count > 0;
                bool hasBulwarkBlasts = scope != null && BulwarkBlastTable.TryGetValue(scope, out var bList) && bList != null && bList.Count > 0;
                if (scope == null ||
                    (scope.AbsorbedSubmarines.Count == 0 &&
                     scope.AbsorbedDomeIds.Count == 0 &&
                     scope.DomeOverflowRatios.Count == 0 &&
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
                float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;

                for (int i = 0; i < chars.Count; i++)
                {
                    var ch = chars[i];
                    if (ch == null || ch.Removed || ch.IsDead) { continue; }

                    bool inSubHull = ch.CurrentHull != null && ch.Submarine != null;
                    float ratio = inSubHull ? scope.GetSubmarineOverflowRatio(ch.Submarine) : scope.ProjectileOverflowScale;

                    if (ratio > 0.001f && inSubHull && hasTurretBlasts &&
                        TryGetTurretBlastOverflowForPoint(scope, ch.Submarine!, ch.WorldPosition, out float turretOv) &&
                        turretOv < ratio)
                    {
                        ratio = turretOv;
                    }

                    // Protect friendly EVA crew physically working inside an active 360° envelope or Bastion umbrella
                    if (ratio > 0.001f && !inSubHull)
                    {
                        if (TryGetEvaSubShieldBlastOverflow(scope, worldPosition, ch, padding, out float evaSubOv) &&
                            evaSubOv < ratio)
                        {
                            ratio = evaSubOv;
                        }
                        if (ratio > 0.001f && hasTurretBlasts &&
                            TryGetEvaTurretBlastOverflow(scope, ch, out float evaTurretOv) &&
                            evaTurretOv < ratio)
                        {
                            ratio = evaTurretOv;
                        }
                    }

                    if (ratio > 0.001f && TryGetDomeBlastOverflowForPoint(ch.WorldPosition, scope, inSubHull ? ch.Submarine : null, out float domeOv))
                    {
                        ratio *= domeOv;
                    }

                    if (ratio > 0.001f && hasBulwarkBlasts &&
                        TryGetBulwarkBlastOverflowForCharacter(scope, worldPosition, ch, out float bulwarkOv))
                    {
                        ratio *= bulwarkOv;
                    }

                    ratio = Math.Clamp(ratio, 0f, 1f);

                    if (ratio <= 0.001f)
                    {
                        if (__instance.IgnoredCharacters != null && __instance.IgnoredCharacters.Add(ch))
                        {
                            added ??= new List<Character>();
                            added.Add(ch);
                        }
                        continue;
                    }

                    // Single multiplicative combiner: PersonalShieldManager.TryInterceptLimbDamage reads this entry
                    // without re-multiplying expScope.GetSubmarineOverflowRatio.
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
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Explosion.DamageCharacters prefix error: {ex.Message}");
            }
        }

        private static bool TryGetEvaSubShieldBlastOverflow(
            ExplosionContextScope scope,
            Vector2 blastWorldPos,
            Character ch,
            float padding,
            out float bestOverflow)
        {
            bestOverflow = 1.0f;
            bool matched = false;

            foreach (var sub in scope.AbsorbedSubmarines)
            {
                if (sub == null || sub.Removed) { continue; }
                CharacterTeamType subTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub);
                if (!ShieldManagerHelpers.IsCharacterFriendlyToTeam(ch, subTeam)) { continue; }
                if (ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out var env) &&
                    ShieldMath.IsPointInsideRoundedBox(ch.WorldPosition, in env) &&
                    !ShieldMath.IsPointInsideRoundedBox(blastWorldPos, in env))
                {
                    bestOverflow = 0f;
                    return true;
                }
            }

            foreach (var kvp in scope.SubOverflowRatios)
            {
                var sub = kvp.Key;
                if (sub == null || sub.Removed || kvp.Value >= bestOverflow) { continue; }
                CharacterTeamType subTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub);
                if (!ShieldManagerHelpers.IsCharacterFriendlyToTeam(ch, subTeam)) { continue; }
                if (ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out var env) &&
                    ShieldMath.IsPointInsideRoundedBox(ch.WorldPosition, in env) &&
                    !ShieldMath.IsPointInsideRoundedBox(blastWorldPos, in env))
                {
                    matched = true;
                    bestOverflow = Math.Clamp(kvp.Value, 0f, 1f);
                }
            }

            return matched;
        }

        private static bool TryGetEvaTurretBlastOverflow(
            ExplosionContextScope scope,
            Character ch,
            out float bestOverflow)
        {
            bestOverflow = 1.0f;
            if (!TurretBlastTable.TryGetValue(scope, out var list) || list == null || list.Count == 0) { return false; }

            bool matched = false;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (rec.Submarine == null || rec.Submarine.Removed || rec.OverflowRatio >= bestOverflow) { continue; }
                CharacterTeamType subTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(rec.Submarine);
                if (!ShieldManagerHelpers.IsCharacterFriendlyToTeam(ch, subTeam)) { continue; }
                if (ShieldMath.TryTestTurretLocalCoverage(rec.TurretPos, rec.RadiusPx, rec.FacingDeg, rec.EffectiveArcDeg, rec.MountCenterDeg, ch.WorldPosition, scope.WorldPosition, out _))
                {
                    matched = true;
                    bestOverflow = Math.Clamp(rec.OverflowRatio, 0f, 1f);
                }
            }
            return matched;
        }

        private static Exception? ExplosionDamageCharactersFinalizer(Explosion __instance, DamageCharsState __state, Exception? __exception)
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
            return __exception;
        }

        [HarmonyPriority(Priority.High)]
        private static bool ItemSetConditionPrefix(Item __instance, ref float value)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance == null || InternalConditionMutationScope.IsSuppressed) { return true; }

                var scope = ShieldStateStore.CurrentExplosionScope;
                if (scope == null || ReferenceEquals(__instance, scope.DamageSource) || value >= __instance.Condition) { return true; }

                if (TryResolveItemExplosionOverflow(scope, __instance, out float overflow))
                {
                    if (overflow <= 0.001f) { return false; }
                    value = __instance.Condition - (__instance.Condition - value) * overflow;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Item.set_Condition prefix error: {ex.Message}");
            }
            return true;
        }

        [HarmonyPriority(Priority.High)]
        private static bool PowerContainerSetChargePrefix(PowerContainer __instance, ref float value)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || InternalConditionMutationScope.IsSuppressed) { return true; }

                var scope = ShieldStateStore.CurrentExplosionScope;
                if (scope == null || ReferenceEquals(__instance.Item, scope.DamageSource) || value >= __instance.Charge) { return true; }

                if (TryResolveItemExplosionOverflow(scope, __instance.Item, out float overflow))
                {
                    if (overflow <= 0.001f) { return false; }
                    value = __instance.Charge - (__instance.Charge - value) * overflow;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"PowerContainer.set_Charge prefix error: {ex.Message}");
            }
            return true;
        }

        [HarmonyPriority(Priority.High)]
        private static bool ItemApplyStatusEffectsPrefix(Item __instance, ActionType type)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || type != ActionType.OnFire || __instance == null) { return true; }

                var scope = ShieldStateStore.CurrentExplosionScope;
                if (scope == null || ReferenceEquals(__instance, scope.DamageSource)) { return true; }

                // Prevent Explosion.Explode applyFireEffects from igniting volatile interior tanks (oxygen, welding fuel,
                // Nitroglycerin, Volatile Compound N) inside a 100%-shielded submarine or Sanctuary Dome.
                if (TryResolveItemExplosionOverflow(scope, __instance, out float overflow) && overflow <= 0.001f)
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Item.ApplyStatusEffects prefix error: {ex.Message}");
            }
            return true;
        }

        // ---- Shared Geometry & Classification Helpers ----

        private static bool TryResolveSubExplosionOverflow(
            ExplosionContextScope scope,
            Submarine sub,
            Vector2 worldPos,
            out float overflow,
            out bool evaluated)
        {
            evaluated = scope.EvaluatedSubmarines.Contains(sub);
            if (scope.IsSubmarineFullyShielded(sub))
            {
                overflow = 0f;
                return true;
            }

            overflow = scope.GetSubmarineOverflowRatio(sub);
            if (TryGetTurretBlastOverflowForPoint(scope, sub, worldPos, out float turretOverflow) && turretOverflow < overflow)
            {
                overflow = turretOverflow;
            }
            return overflow < 0.999f;
        }

        private static bool TryResolveItemExplosionOverflow(ExplosionContextScope scope, Item item, out float overflow)
        {
            overflow = item.Submarine != null
                ? (TryResolveSubExplosionOverflow(scope, item.Submarine, item.WorldPosition, out float subOv, out _) ? subOv : 1.0f)
                : scope.ProjectileOverflowScale;

            Submarine? itemHullSub = item.CurrentHull != null ? item.Submarine : null;
            if (overflow > 0.001f && TryGetDomeBlastOverflowForPoint(item.WorldPosition, scope, itemHullSub, out float domeOv))
            {
                overflow *= domeOv;
            }

            overflow = Math.Clamp(overflow, 0f, 1f);
            return overflow < 0.999f;
        }

        private static bool IsPointFullyEmpShielded(ExplosionContextScope scope, Vector2 point)
        {
            Hull? pointHull = Hull.FindHull(point, null, useWorldCoordinates: true, inclusive: false);
            if (TryGetDomeBlastOverflowForPoint(point, scope, pointHull?.Submarine, out float domeOv) && domeOv <= 0.001f) { return true; }

            if (TurretBlastTable.TryGetValue(scope, out var list) && list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var rec = list[i];
                    if (rec.OverflowRatio <= 0.001f &&
                        ShieldMath.TryTestTurretLocalCoverage(rec.TurretPos, rec.RadiusPx, rec.FacingDeg, rec.EffectiveArcDeg, rec.MountCenterDeg, point, scope.WorldPosition, out _))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool TryGetTurretBlastOverflowForPoint(
            ExplosionContextScope scope,
            Submarine sub,
            Vector2 worldPos,
            out float bestOverflow)
        {
            bestOverflow = 1.0f;
            if (!TurretBlastTable.TryGetValue(scope, out var list) || list == null || list.Count == 0) { return false; }

            bool matched = false;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (!ReferenceEquals(rec.Submarine, sub)) { continue; }
                if (ShieldMath.TryTestTurretLocalCoverage(rec.TurretPos, rec.RadiusPx, rec.FacingDeg, rec.EffectiveArcDeg, rec.MountCenterDeg, worldPos, scope.WorldPosition, out _))
                {
                    matched = true;
                    if (rec.OverflowRatio < bestOverflow) { bestOverflow = rec.OverflowRatio; }
                }
            }
            return matched;
        }

        internal static bool TryInterceptSubmarineCoreShields(
            SubmarineShieldManager mgr,
            Submarine sub,
            Vector2 hitWorldPos,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            out float overflowRatio,
            Vector2? attackOrigin = null,
            bool isFriendlyAttacker = false,
            bool phaseEmpOnly = false,
            bool skipPhaseEmp = false)
        {
            overflowRatio = 1.0f;
            if (sub == null || sub.Removed || !float.IsFinite(rawDamage) || rawDamage <= 0f) { return false; }

            var list = ShieldStateStore.ActiveSubShields;
            bool useScratch = !_coreScratchInUse;
            List<(ShieldRuntimeState State, float Angle, int Priority)> candidates;
            if (useScratch)
            {
                _coreScratchInUse = true;
                candidates = _coreCandidatesScratch;
                candidates.Clear();
            }
            else
            {
                candidates = new List<(ShieldRuntimeState, float, int)>(2);
            }

            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var st = list[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional || !ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                    if (phaseEmpOnly && st.ShieldDef.Category != ShieldCategory.SubmarinePhaseEmp) { continue; }
                    if (skipPhaseEmp && st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp) { continue; }
                    if (!SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitWorldPos, out float angle, attackOrigin)) { continue; }

                    int priority = (isEmp || isEnergy) && st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp
                        ? 0
                        : (st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp ? 1 : 2);
                    candidates.Add((st, angle, priority));
                }

                if (candidates.Count == 0) { return false; }
                if (candidates.Count > 1)
                {
                    candidates.Sort(CoreCandidateComparison);
                }

                float remainingRatio = 1.0f;
                bool anyAbsorbed = false;
                for (int i = 0; i < candidates.Count && remainingRatio > 0.0001f; i++)
                {
                    var (st, angle, _) = candidates[i];
                    var res = mgr.ApplySubmarineShieldDamage(st, rawDamage * remainingRatio, isEmp, isEnergy, hitWorldPos, angle, isFriendlyAttacker: isFriendlyAttacker);
                    if (res.Absorbed > 0f || res.Broke)
                    {
                        anyAbsorbed = true;
                        remainingRatio *= res.OverflowRatio;
                    }
                }

                overflowRatio = anyAbsorbed ? Math.Clamp(remainingRatio, 0f, 1f) : 1.0f;
                return anyAbsorbed;
            }
            finally
            {
                if (useScratch)
                {
                    candidates.Clear();
                    _coreScratchInUse = false;
                }
            }
        }

        /// <summary>
        /// Determines whether a <see cref="Structure"/> section faces exterior water rather than separating two interior rooms.
        /// Uses <see cref="Structure.DirectionUnit"/> perpendicular normal and solid body dimensions so sloped bow/stern walls probe accurately.
        /// </summary>
        public static bool IsOuterWallSection(Structure structure, int sectionIndex)
        {
            if (structure == null || !structure.HasBody) { return false; }

            int count = structure.SectionCount;
            if (count <= 0) { return false; }
            int clamped = Math.Clamp(sectionIndex, 0, count - 1);

            WallSection sec = structure.GetSection(clamped);
            if (sec.gap != null) { return !sec.gap.IsRoomToRoom; }

            Vector2 center = structure.SectionPosition(clamped, world: true);
            Rectangle wr = sec.WorldRect;
            float thickness = structure.IsHorizontal
                ? (structure.BodyHeight > 0f ? structure.BodyHeight : wr.Height)
                : (structure.BodyWidth > 0f ? structure.BodyWidth : wr.Width);
            float offset = Math.Max(20f, thickness * 0.5f + 22f);

            Vector2 dir = structure.DirectionUnit;
            Vector2 normal = dir.LengthSquared() > 0.01f
                ? new Vector2(-dir.Y, dir.X)
                : (structure.IsHorizontal ? Vector2.UnitY : Vector2.UnitX);

            Hull? hullA = Hull.FindHull(center + normal * offset, null, useWorldCoordinates: true, inclusive: false);
            Hull? hullB = Hull.FindHull(center - normal * offset, null, useWorldCoordinates: true, inclusive: false);
            return hullA == null || hullB == null;
        }

        private static bool IsInternalAttacker(Character? attacker, Submarine sub) =>
            attacker != null && sub != null && attacker.CurrentHull != null && ReferenceEquals(attacker.Submarine, sub);

        internal static float GetEffectiveDomeRadius(ShieldRuntimeState dome) =>
            dome.DomeRadiusPx > 1f
                ? dome.DomeRadiusPx
                : (dome.ShieldDef.RadiusPx > 1f ? dome.ShieldDef.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx);

        private static bool TryGetDomeBlastOverflowForPoint(
            Vector2 worldPos,
            ExplosionContextScope scope,
            Submarine? targetHullSub,
            out float domeOverflow)
        {
            domeOverflow = 1.0f;
            if (scope.AbsorbedDomeIds.Count == 0 && scope.DomeOverflowRatios.Count == 0) { return false; }

            bool matched = false;
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null) { continue; }

                // Enforce same-submarine wall containment (interior dome only shields points inside the same sub)
                Submarine? domeHullSub = dome.Item.CurrentHull != null ? dome.Item.Submarine : null;
                if (!ReferenceEquals(domeHullSub, targetHullSub)) { continue; }

                ushort id = dome.Item.ID;
                bool absorbed = scope.AbsorbedDomeIds.Contains(id);
                float partialRatio = 1.0f;
                if (!absorbed && !scope.DomeOverflowRatios.TryGetValue(id, out partialRatio)) { continue; }
                if (!ShieldMath.IsPointInsideCircle(worldPos, dome.Item.WorldPosition, GetEffectiveDomeRadius(dome))) { continue; }

                if (absorbed)
                {
                    domeOverflow = 0f;
                    return true;
                }
                matched = true;
                domeOverflow = Math.Min(domeOverflow, Math.Clamp(partialRatio, 0f, 1f));
            }
            return matched;
        }

        private static bool TryGetBulwarkBlastOverflowForCharacter(
            ExplosionContextScope scope,
            Vector2 blastWorldPos,
            Character target,
            out float overflowRatio)
        {
            overflowRatio = 1.0f;
            if (!BulwarkBlastTable.TryGetValue(scope, out var list) || list == null || list.Count == 0) { return false; }

            bool covered = false;
            float minOverflow = 1.0f;
            for (int i = 0; i < list.Count; i++)
            {
                var rec = list[i];
                if (rec.Bearer == null || rec.Bearer.Removed) { continue; }

                bool isBearer = ReferenceEquals(target, rec.Bearer);
                if (!isBearer && (!ReferenceEquals(target.Submarine, rec.Submarine) || !PersonalShieldManager.IsFriendlyToBearer(rec.Bearer, target)))
                {
                    continue;
                }

                if (ShieldMath.TryTestBulwarkArcBlock(
                        rec.ArcCenter, rec.RadiusPx, rec.AimDir, rec.FacingDeg, rec.ArcWidthDeg, rec.BearerPos,
                        isBearer, blastWorldPos, target.WorldPosition, target.WorldPosition, out _, out _))
                {
                    covered = true;
                    if (rec.OverflowRatio < minOverflow) { minOverflow = rec.OverflowRatio; }
                }
            }

            overflowRatio = covered ? Math.Clamp(minOverflow, 0f, 1f) : 1.0f;
            return covered;
        }

        private static void ApplyMeleeRepulsion(Character attacker, Submarine sub, Vector2 hitWorldPos, ShieldRuntimeState shield)
        {
            if (attacker == null || shield == null || !shield.IsOperational) { return; }
            CharacterTeamType effectiveSubTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub, shield);
            if (!SubmarineShieldManager.IsHostileToTeam(attacker, effectiveSubTeam) || attacker.CurrentHull != null) { return; }
            if (Vector2.DistanceSquared(attacker.WorldPosition, hitWorldPos) > 420f * 420f) { return; }

            var collider = attacker.AnimController?.Collider;
            var mainBody = attacker.AnimController?.MainLimb?.body;
            var refBody = (collider != null && !collider.Removed) ? collider : mainBody;
            if (refBody == null || refBody.Removed) { return; }

            Vector2 outward;
            if (shield.ShieldDef.Category == ShieldCategory.SubmarineDirectional && shield.Item != null && !shield.Item.Removed)
            {
                Vector2 turretOrigin = SubmarineShieldManager.GetTurretShieldOriginWorldPos(shield.Item);
                outward = attacker.WorldPosition - turretOrigin;
                if (outward.LengthSquared() < 1f) { outward = hitWorldPos - turretOrigin; }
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
            Vector2 deltaV = ShieldMath.ComputeRimBounceDeltaV(refBody.LinearVelocity - refVelSim, outward, Math.Max(10f, attacker.Mass), boost, maxOutwardSpeedCap: 10.5f * boost, out _);
            if (deltaV.LengthSquared() > 1e-4f)
            {
                SubmarineShieldManager.ApplyUniformRagdollImpulse(attacker, deltaV, refVelSim, maxSpeedPad: 5f);
            }
        }

        internal static void ClassifyAttack(Attack? attack, out bool isEmp, out bool isEnergy)
        {
            isEmp = false;
            isEnergy = false;
            if (attack == null) { return; }

            if (attack.SourceItem != null && ShieldDefinitions.IsEnergyWeaponItem(attack.SourceItem))
            {
                isEnergy = true;
                string srcId = attack.SourceItem.Prefab?.Identifier.Value ?? string.Empty;
                if (srcId.IndexOf("emp", StringComparison.OrdinalIgnoreCase) >= 0) { isEmp = true; }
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

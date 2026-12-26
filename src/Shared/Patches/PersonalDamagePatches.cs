using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Server-authoritative Harmony patches intercepting personal shield combat damage
    /// (<see cref="Character.ApplyAttack"/>, <see cref="Character.DamageLimb"/>),
    /// <see cref="CustomInterface"/> toggles/buttons, and Aegis-IV <see cref="MeleeWeapon"/> bash charge spending.
    /// </summary>
    public static class PersonalDamagePatches
    {
        private static readonly Identifier TagMedical = new Identifier("medical");
        private static readonly Identifier TagSyringe = new Identifier("syringe");

        [ThreadStatic]
        private static Character? _applyAttackTarget;

        [ThreadStatic]
        private static MeleeWeapon? _activeBashUpdateWeapon;

        [ThreadStatic]
        private static int _bypassPersonalShieldDepth;

        [ThreadStatic]
        internal static bool LastLimbDamageFullyAbsorbed;

        private static readonly ConditionalWeakTable<MeleeWeapon, HashSet<Character>> BashSwingHitTargets =
            new ConditionalWeakTable<MeleeWeapon, HashSet<Character>>();

        private struct AttackScaleState
        {
            public bool Entered;
            public Character? PreviousTarget;
            public bool Scaled;
            public float OriginalMultiplier;
            public float OriginalStun;
            public List<(Affliction Affliction, float OriginalStrength)>? RestoredAfflictions;
        }

        internal static void ClearRuntimeCaches()
        {
            BashSwingHitTargets.Clear();
            _applyAttackTarget = null;
            _activeBashUpdateWeapon = null;
            _bypassPersonalShieldDepth = 0;
            LastLimbDamageFullyAbsorbed = false;
        }

        internal static MethodInfo? FindApplyAttackMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Character),
                nameof(Character.ApplyAttack),
                new[]
                {
                    typeof(Character),
                    typeof(Vector2),
                    typeof(Attack),
                    typeof(float),
                    typeof(Vector2),
                    typeof(bool),
                    typeof(Limb)
                },
                preferredExactLength: 8);

        internal static MethodInfo? FindDamageLimbMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Character),
                nameof(Character.DamageLimb),
                new[]
                {
                    typeof(Vector2),
                    typeof(Limb),
                    typeof(IEnumerable<Affliction>),
                    typeof(float),
                    typeof(bool),
                    typeof(Vector2),
                    typeof(Character),
                    typeof(float),
                    typeof(bool)
                });

        internal static MethodInfo? FindAnimUpdateAfterPhysicsMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(AnimController),
                nameof(AnimController.UpdateAnimationsAfterPhysicsStep),
                Type.EmptyTypes);

        internal static MethodInfo? FindApplyMovementLimitsMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Character),
                nameof(Character.ApplyMovementLimits),
                new[] { typeof(Vector2), typeof(float) },
                preferredExactLength: 2);

        internal static MethodInfo? FindPropulsionUseMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Propulsion),
                nameof(Propulsion.Use),
                new[] { typeof(float), typeof(Character) },
                preferredExactLength: 2);

        internal static MethodInfo? FindCanBePutInSlotMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(CharacterInventory),
                nameof(CharacterInventory.CanBePutInSlot),
                new[] { typeof(Item), typeof(int), typeof(bool), typeof(bool) },
                preferredExactLength: 4);

        internal static MethodInfo? FindRangedWeaponUseMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(RangedWeapon),
                nameof(RangedWeapon.Use),
                new[] { typeof(float), typeof(Character) },
                preferredExactLength: 2);

        internal static MethodInfo? FindRangedWeaponFindProjectileMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(RangedWeapon),
                nameof(RangedWeapon.FindProjectile),
                new[] { typeof(bool) },
                preferredExactLength: 1);

        internal static MethodInfo? FindMeleeWeaponUseMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(MeleeWeapon),
                nameof(MeleeWeapon.Use),
                new[] { typeof(float), typeof(Character) },
                preferredExactLength: 2);

        internal static MethodInfo? FindStatusEffectApplyMethod() =>
            HarmonyTargetResolver.FindMethodByPrefix(
                typeof(StatusEffect),
                nameof(StatusEffect.Apply),
                new[]
                {
                    typeof(float),
                    typeof(Entity),
                    typeof(IReadOnlyList<ISerializableEntity>),
                    typeof(Vector2?)
                },
                preferredExactLength: 4);

        public static void Register(Harmony harmony)
        {
            var patchType = typeof(PersonalDamagePatches);

            // 1. Character.ApplyAttack (version-resilient prefix match across 8+ params)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindApplyAttackMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate Character.ApplyAttack overload.",
                prefix: nameof(ApplyAttackPrefix),
                finalizer: nameof(ApplyAttackFinalizer));

            // 2. Character.DamageLimb (version-resilient prefix match: supports 13-param 1.15.38.1 & 14-param 1.15.40.0+)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindDamageLimbMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate Character.DamageLimb overload.",
                prefix: nameof(DamageLimbPrefix));

            // 3. MeleeWeapon.HandleImpact (Aegis-IV Kinetic Repulse Bash charge spend & Energy Blade impact)
            // Note: CustomInterface.TickBoxToggled, CustomInterface.ButtonClicked, and ConnectionPanel.ReceiveSignal
            // are patched once in SubmarineShieldManager and forwarded to HandleCustomInterfaceTickBox/Button/HandleConnectionSignal.
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(MeleeWeapon), "HandleImpact", new[] { typeof(Fixture) }),
                patchType,
                "PersonalDamagePatches: Could not locate MeleeWeapon.HandleImpact(Fixture).",
                postfix: nameof(MeleeWeaponHandleImpactPostfix));

            // 4. MeleeWeapon.Update (Aegis-IV cursor-aimed vertical/horizontal Holdable pose on RMB + Energy Blade swept arc anti-tunneling)
            HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(MeleeWeapon), nameof(MeleeWeapon.Update), new[] { typeof(float), typeof(Camera) }),
                patchType,
                "PersonalDamagePatches: Could not locate MeleeWeapon.Update(float, Camera).",
                prefix: nameof(MeleeWeaponUpdatePrefix),
                postfix: nameof(MeleeWeaponUpdatePostfix));

            // 5. AnimController.UpdateAnimationsAfterPhysicsStep (raise free Aegis-Link prosthetic arm toward cursor on RMB)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindAnimUpdateAfterPhysicsMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate AnimController.UpdateAnimationsAfterPhysicsStep().",
                postfix: nameof(AnimControllerUpdateAfterPhysicsPostfix));

            // 6. Character.ApplyMovementLimits (directional shield aim move-speed scaling: 0.85x Buckler, 0.60x Bulwark, 0x optional anchor lock)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindApplyMovementLimitsMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate Character.ApplyMovementLimits(Vector2, float).",
                postfix: nameof(ApplyMovementLimitsPostfix));

            // 7. Propulsion.Use (block underwater scooter propulsion bypass when optional ImmobilizeWhileProjecting anchor lock is active)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindPropulsionUseMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate Propulsion.Use(float, Character).",
                prefix: nameof(PropulsionUsePrefix));

            // 8. CharacterInventory.CanBePutInSlot (prevent installing two prosthetic shield arms simultaneously)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindCanBePutInSlotMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate CharacterInventory.CanBePutInSlot(Item, int, bool, bool).",
                postfix: nameof(CharacterInventoryCanBePutInSlotPostfix));

            // 9. RangedWeapon.Use (Anti-Alien Arc Disruptor Prosthetic authoritative hitscan arc + chain-arc)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindRangedWeaponUseMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate RangedWeapon.Use(float, Character).",
                postfix: nameof(RangedWeaponUsePostfix));

            // 10. RangedWeapon.FindProjectile (prevent reactor fuel rods inside aegis_arc_emitter from firing nucleargunbolt)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindRangedWeaponFindProjectileMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate RangedWeapon.FindProjectile(bool).",
                prefix: nameof(RangedWeaponFindProjectilePrefix));

            // 11. MeleeWeapon.Use (defensive guard preventing aegis_directional_shield bash unless aiming & not dual-wielding ranged)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindMeleeWeaponUseMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate MeleeWeapon.Use(float, Character).",
                prefix: nameof(MeleeWeaponUsePrefix));

            // 12. StatusEffect.Apply (bypass personal shield interception for medical treatments, OnWearing buffs, and self-affliction ticks)
            HarmonyTargetResolver.TryPatch(
                harmony,
                FindStatusEffectApplyMethod(),
                patchType,
                "PersonalDamagePatches: Could not locate StatusEffect.Apply(float, Entity, IReadOnlyList<ISerializableEntity>, Vector2?).",
                prefix: nameof(StatusEffectApplyPrefix),
                finalizer: nameof(StatusEffectApplyFinalizer));
        }

        /// <summary>
        /// Pure testable classifier deciding whether a <see cref="StatusEffect"/> invocation should bypass
        /// personal energy shield interception (medical treatments, health-interface chems, <c>OnWearing</c> effects,
        /// and affliction-internal self-targeted character ticks such as Deusizine burn, Hyperzine, Ethanol, or wound infection).
        /// Never bypasses world/LevelObject hazards (<c>entity == null</c>) or multi-target attacks against other characters.
        /// </summary>
        internal static bool ShouldBypassPersonalShieldForStatusEffect(
            StatusEffect? statusEffect,
            Entity? entity,
            IReadOnlyList<ISerializableEntity>? targets)
        {
            if (statusEffect == null) { return false; }

            if (statusEffect.HasTag(TagMedical) || statusEffect.Type == ActionType.OnWearing)
            {
                return true;
            }

            if (entity is Item srcItem)
            {
                if (srcItem.UseInHealthInterface || srcItem.HasTag(TagMedical))
                {
                    return true;
                }
                if (srcItem.HasTag(TagSyringe) && statusEffect.Type == ActionType.OnUse)
                {
                    return true;
                }
                return false;
            }

            if (entity is Character srcChar && targets != null && targets.Count > 0)
            {
                return AreAllCharacterTargetsSameAs(targets, srcChar);
            }

            return false;
        }

        private static bool AreAllCharacterTargetsSameAs(IReadOnlyList<ISerializableEntity> targets, Character expected)
        {
            bool sawCharacterOrLimb = false;
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                if (t is Character ch)
                {
                    sawCharacterOrLimb = true;
                    if (!ReferenceEquals(ch, expected)) { return false; }
                }
                else if (t is Limb limb)
                {
                    sawCharacterOrLimb = true;
                    if (!ReferenceEquals(limb.character, expected)) { return false; }
                }
            }
            return sawCharacterOrLimb;
        }

        private static void StatusEffectApplyPrefix(
            StatusEffect __instance,
            Entity entity,
            IReadOnlyList<ISerializableEntity> targets,
            out bool __state)
        {
            if (ShouldBypassPersonalShieldForStatusEffect(__instance, entity, targets))
            {
                _bypassPersonalShieldDepth++;
                __state = true;
            }
            else
            {
                __state = false;
            }
        }

        private static Exception? StatusEffectApplyFinalizer(bool __state, Exception? __exception)
        {
            if (__state && _bypassPersonalShieldDepth > 0)
            {
                _bypassPersonalShieldDepth--;
            }
            return __exception;
        }

        private static bool MeleeWeaponUsePrefix(MeleeWeapon __instance, Character character, ref bool __result)
        {
            var item = __instance?.Item;
            if (item?.Prefab == null ||
                !item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (character == null ||
                !ShieldControlDispatcher.IsCharacterAiming(character) ||
                __instance!.UsageDisabledByRangedWeapon(character) ||
                __instance.reloadTimer > 0f)
            {
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPriority(Priority.High)]
        private static bool ApplyAttackPrefix(
            Character __instance,
            Character attacker,
            Vector2 worldPosition,
            Attack attack,
            float deltaTime,
            Vector2 impulseDirection,
            Limb targetLimb,
            ref AttackResult __result,
            out AttackScaleState __state)
        {
            __state = default;
            var mgr = PersonalShieldManager.Instance;
            if (mgr == null || __instance == null || attack == null) { return true; }

            if (!AegisShieldsMod.IsAuthoritative)
            {
#if CLIENT
                if (mgr.PredictClientAttackBlocked(__instance, attacker, worldPosition, attack, impulseDirection))
                {
                    __result = new AttackResult(new List<Affliction>(), targetLimb, null, 0f);
                    return false;
                }
#endif
                return true;
            }

            __state.Entered = true;
            __state.PreviousTarget = _applyAttackTarget;
            _applyAttackTarget = __instance;
            try
            {
                bool fullyAbsorbed = mgr.TryInterceptCharacterAttack(
                    __instance,
                    attacker,
                    worldPosition,
                    attack,
                    impulseDirection,
                    targetLimb,
                    out float overflowRatio,
                    out float postRemoteRatio);

                if (fullyAbsorbed)
                {
                    // Mandatory: set non-null Afflictions list on AttackResult when returning false
                    __result = new AttackResult(new List<Affliction>(), targetLimb, null, 0f);
                    return false;
                }

                if (overflowRatio < 0.999f)
                {
                    __state.Scaled = true;
                    __state.OriginalMultiplier = attack.DamageMultiplier;
                    __state.OriginalStun = attack.Stun;
                    attack.DamageMultiplier *= overflowRatio;
                    attack.Stun *= overflowRatio;

                    // Preserve probabilistic bypassed survival afflictions (e.g. huskinfection) at their post-remote
                    // strength when personal shields partially absorb an attack so scaling DamageMultiplier for
                    // physical overflow never silently weakens bypassed afflictions.
                    if (overflowRatio > 0.001f &&
                        postRemoteRatio > overflowRatio + 0.001f &&
                        attack.Afflictions != null)
                    {
                        float compensateScale = Math.Min(postRemoteRatio / overflowRatio, 20f);
                        foreach (var aff in attack.Afflictions.Keys)
                        {
                            if (aff?.Prefab == null || aff.Strength <= 0f) { continue; }
                            if (!float.IsFinite(aff.Probability) || aff.Probability >= 0.999f) { continue; }
                            if (!aff.AffectedByAttackMultipliers) { continue; }

                            string aid = aff.Prefab.Identifier.Value;
                            string atype = aff.Prefab.AfflictionType.Value;
                            if (!ShieldDefinitions.IsBypassedAffliction(aid, atype, aff.Prefab.IsBuff)) { continue; }

                            float origStrength = aff.Strength;
                            __state.RestoredAfflictions ??= new List<(Affliction, float)>(2);
                            __state.RestoredAfflictions.Add((aff, origStrength));
                            aff.Strength = origStrength * compensateScale;
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Character.ApplyAttack shield patch error: {ex.Message}");
                return true;
            }
        }

        private static Exception? ApplyAttackFinalizer(Attack attack, AttackScaleState __state, Exception? __exception)
        {
            if (__state.Entered)
            {
                _applyAttackTarget = __state.PreviousTarget;
            }

            if (__state.RestoredAfflictions != null)
            {
                for (int i = 0; i < __state.RestoredAfflictions.Count; i++)
                {
                    var (aff, origStrength) = __state.RestoredAfflictions[i];
                    if (aff != null)
                    {
                        aff.Strength = origStrength;
                    }
                }
            }

            if (__state.Scaled && attack != null)
            {
                attack.DamageMultiplier = __state.OriginalMultiplier;
                attack.Stun = __state.OriginalStun;
            }

            return __exception;
        }

        [HarmonyPriority(Priority.High)]
        private static bool DamageLimbPrefix(
            Character __instance,
            Vector2 worldPosition,
            Limb hitLimb,
            ref IEnumerable<Affliction> afflictions,
            ref float stun,
            ref bool playSound,
            ref Vector2 attackImpulse,
            Character attacker,
            ref float damageMultiplier,
            ref AttackResult __result)
        {
            var mgr = PersonalShieldManager.Instance;
            if (mgr == null || __instance == null || afflictions == null) { return true; }

            if (!AegisShieldsMod.IsAuthoritative)
            {
#if CLIENT
                if (mgr.PredictClientLimbBlocked(__instance, worldPosition, afflictions, stun, attacker, damageMultiplier))
                {
                    __result = new AttackResult(new List<Affliction>(), hitLimb, null, 0f);
                    return false;
                }
#endif
                return true;
            }

            LastLimbDamageFullyAbsorbed = false;

            // Bypass medical treatments, OnWearing buffs, and self-affliction ticks (unless inside an explosion scope)
            if (_bypassPersonalShieldDepth > 0 && ShieldStateStore.CurrentExplosionScope == null)
            {
                return true;
            }

            // Avoid double-absorbing hits that already passed through ApplyAttack for this specific target character
            // (nested DamageLimb on a DIFFERENT Character B during Character A's ApplyAttack still hits B's shields!)
            if (ReferenceEquals(__instance, _applyAttackTarget)) { return true; }

            try
            {
                bool fullyAbsorbed = mgr.TryInterceptLimbDamage(
                    __instance,
                    worldPosition,
                    hitLimb,
                    ref afflictions,
                    ref stun,
                    ref playSound,
                    ref attackImpulse,
                    attacker,
                    ref damageMultiplier);

                if (fullyAbsorbed)
                {
                    LastLimbDamageFullyAbsorbed = true;
                    // Mandatory: populate AttackResult with non-null empty Afflictions list when skipping
                    __result = new AttackResult(new List<Affliction>(), hitLimb, null, 0f);
                    return false;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Character.DamageLimb shield patch error: {ex.Message}");
            }

            return true;
        }

        internal static void HandleCustomInterfaceTickBox(
            CustomInterface ci,
            CustomInterface.CustomInterfaceElement tickBoxElement,
            bool state)
        {
            if (!AegisShieldsMod.IsAuthoritative || ci?.Item == null || tickBoxElement == null) { return; }
            int idx = ci.customInterfaceElementList?.IndexOf(tickBoxElement) ?? -1;
            PersonalShieldManager.Instance?.HandleCustomInterfaceToggle(
                ci.Item,
                tickBoxElement,
                state,
                idx,
                SubmarineShieldManager.CurrentCustomInterfaceServerActor);
        }

        internal static void HandleCustomInterfaceButton(
            CustomInterface ci,
            CustomInterface.CustomInterfaceElement btnElement,
            Character? user)
        {
            if (!AegisShieldsMod.IsAuthoritative || ci?.Item == null || btnElement == null) { return; }
            int idx = ci.customInterfaceElementList?.IndexOf(btnElement) ?? -1;
            PersonalShieldManager.Instance?.HandleCustomInterfaceButton(
                ci.Item,
                btnElement,
                user ?? SubmarineShieldManager.CurrentCustomInterfaceServerActor,
                idx);
        }

        /// <summary>
        /// Replaces <see cref="MeleeWeapon.Update"/>'s overhead +90° melee windup pose for <c>aegis_directional_shield</c>
        /// with vanilla <see cref="Holdable.Update"/> cursor-tracking aim (vertical upright straight ahead, rotating cleanly
        /// horizontal overhead/underfoot, and remaining aimable when dual-wielding a RightHand ranged weapon while still
        /// suppressing accidental LMB shield bashes during gunfire).
        /// </summary>
        private static bool MeleeWeaponUpdatePrefix(MeleeWeapon __instance, float deltaTime)
        {
            var item = __instance?.Item;
            if (item?.Prefab == null ||
                !item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // During an active LMB kinetic repulse bash thrust, mark active bash update so HandleImpactPostfix
            // knows the swing started with hitting==true (even if vanilla HandleImpact clears hitting internally)
            // and let vanilla MeleeWeapon.Update drive impactQueue + EndHit().
            if (__instance!.hitting)
            {
                _activeBashUpdateWeapon = __instance;
                return true;
            }

            // Not swinging: clear active bash guard, per-swing dedup set, and any stale queued impacts so passive contact never triggers bash.
            if (ReferenceEquals(_activeBashUpdateWeapon, __instance))
            {
                _activeBashUpdateWeapon = null;
            }
            BashSwingHitTargets.Remove(__instance);
            __instance.impactQueue?.Clear();

            if (item.body == null || !item.body.Enabled)
            {
                return false;
            }

            var picker = __instance.picker;
            if (picker == null || picker.Removed || picker.Inventory == null ||
                (!ReferenceEquals(picker.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand), item) &&
                 !ReferenceEquals(picker.Inventory.GetItemInLimbSlot(InvSlotType.RightHand), item)))
            {
                __instance.IsActive = false;
                return false;
            }

            if (__instance.reloadTimer > 0f)
            {
                __instance.reloadTimer = Math.Max(0f, __instance.reloadTimer - deltaTime);
            }

            __instance.ApplyStatusEffects(ActionType.OnActive, deltaTime, picker);

            var anim = picker.AnimController;
            if (anim == null)
            {
                return false;
            }

            if (item.body.Dir != anim.Dir)
            {
                item.FlipX(relativeToSub: false);
            }

            item.Submarine = picker.Submarine;

            __instance.equipRotationTimer += deltaTime;
            float equipRotOffset = __instance.GetEquipRotationOffset();

            if (__instance.scaledHandlePos != null && __instance.scaledHandlePos.Length >= 2 &&
                __instance.handlePos != null && __instance.handlePos.Length >= 2)
            {
                __instance.scaledHandlePos[0] = __instance.handlePos[0] * item.Scale;
                __instance.scaledHandlePos[1] = __instance.handlePos[1] * item.Scale;
            }

            __instance.UpdateSwingPos(deltaTime, out Vector2 swingPos);

            // Allow RMB cursor-tracking even while dual-wielding a 1H ranged weapon in RightHand
            // (bypassing UsageDisabledByRangedWeapon for aiming, while still gating hitPos so LMB fires the gun cleanly).
            bool isAiming = picker.IsKeyDown(InputType.Aim) &&
                            picker.CanAim &&
                            __instance.aimPos != Vector2.Zero;

            var handlePos = __instance.scaledHandlePos ?? __instance.handlePos;
            if (isAiming)
            {
                anim.HoldItem(
                    deltaTime,
                    item,
                    handlePos,
                    __instance.aimPos + swingPos,
                    aim: true,
                    holdAngle: __instance.holdAngle,
                    itemAngleRelativeToHoldAngle: __instance.aimAngle + equipRotOffset,
                    aimMelee: false);

                // MeleeWeapon.Use gates on RequireAimToUse && hitPos >= 0.785398f (it does NOT check UsageDisabledByRangedWeapon).
                // Allow solo LMB bash only when no ranged weapon is equipped and reload cooldown is ready.
                bool bashAllowed = !__instance.UsageDisabledByRangedWeapon(picker) && __instance.reloadTimer <= 0f;
                __instance.hitPos = bashAllowed ? 0.785399f : 0f;
            }
            else
            {
                __instance.hitPos = 0f;
                anim.HoldItem(
                    deltaTime,
                    item,
                    handlePos,
                    __instance.holdPos + swingPos,
                    aim: false,
                    holdAngle: __instance.holdAngle,
                    itemAngleRelativeToHoldAngle: equipRotOffset,
                    aimMelee: false);
            }

            return false;
        }

        private static void MeleeWeaponUpdatePostfix(MeleeWeapon __instance)
        {
            if (ReferenceEquals(_activeBashUpdateWeapon, __instance))
            {
                _activeBashUpdateWeapon = null;
            }
            if (__instance != null && !__instance.hitting)
            {
                BashSwingHitTargets.Remove(__instance);
            }

            var item = __instance?.Item;
            if (!ProstheticWeaponManager.IsBladeWeapon(item))
            {
                return;
            }

            var picker = __instance!.picker;
            if (picker != null && !picker.Removed && item!.body is { Enabled: true })
            {
                item.Submarine = picker.Submarine;
            }

            if (AegisShieldsMod.IsAuthoritative)
            {
                try
                {
                    ProstheticWeaponManager.Instance?.UpdateBladeSwingSweep(__instance);
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogError($"MeleeWeapon.Update blade sweep patch error: {ex.Message}");
                }
            }
        }

        private static void MeleeWeaponHandleImpactPostfix(MeleeWeapon __instance, Fixture targetFixture)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || targetFixture == null) { return; }

            if (ProstheticWeaponManager.IsBladeWeapon(__instance.Item))
            {
                try
                {
                    ProstheticWeaponManager.Instance?.HandleBladeImpact(__instance, targetFixture);
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogError($"MeleeWeapon.HandleImpact blade patch error: {ex.Message}");
                }
                return;
            }

            if (!__instance.Item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Gate bash charge spend strictly on active swing (HandleImpact clears hitting internally on contact,
            // so accept either live hitting or active hitting Update captured by MeleeWeaponUpdatePrefix).
            if (!__instance.hitting && !ReferenceEquals(_activeBashUpdateWeapon, __instance))
            {
                return;
            }

            // Handle both normal ragdoll Limbs and SimplePhysicsEnabled Characters
            Character? hitChar = null;
            Limb? hitLimb = null;
            Vector2 hitWorldPos = __instance.Item.WorldPosition;

            if (targetFixture.Body?.UserData is Limb limb && limb.character != null)
            {
                hitLimb = limb;
                hitChar = limb.character;
                hitWorldPos = limb.WorldPosition;
            }
            else if (targetFixture.Body?.UserData is Character ch)
            {
                hitChar = ch;
                hitLimb = ch.AnimController?.MainLimb;
                hitWorldPos = ch.WorldPosition;
            }

            if (hitChar == null || hitChar.Removed || hitChar.IsDead || ReferenceEquals(hitChar, __instance.User))
            {
                return;
            }

            if (PersonalShieldManager.IsDisallowedFriendlyFireForPair(hitChar, __instance.User))
            {
                return;
            }

            // Deduplicate multi-limb fixture collisions within the same bash swing so charge/stun/shove fire at most once per target.
            var hitSet = BashSwingHitTargets.GetOrCreateValue(__instance);
            if (!hitSet.Add(hitChar))
            {
                return;
            }

            PersonalShieldManager.Instance?.TrySpendBashCharge(__instance.User, __instance.Item, hitChar, hitLimb, hitWorldPos);
        }

        private static void AnimControllerUpdateAfterPhysicsPostfix(AnimController __instance)
        {
            if (__instance is not HumanoidAnimController anim) { return; }
            if (anim.SimplePhysicsEnabled || anim.IsUsingItem || anim.Anim == AnimController.Animation.CPR) { return; }

            var c = anim.Character;
            if (c == null || c.Removed || c.IsDead || !c.IsHuman ||
                c.IsIncapacitated || c.IsRagdolled || c.Stun > 0f ||
                c.LockHands || c.SelectedBy != null ||
                c.IsClimbing || c.SelectedCharacter != null || c.PickingItem != null ||
                c.Inventory == null)
            {
                return;
            }

            if (c.SelectedItem?.GetComponent<Controller>()?.ControlCharacterPose == true ||
                c.SelectedSecondaryItem?.GetComponent<Controller>()?.ControlCharacterPose == true)
            {
                return;
            }

            TryRaiseProstheticArm(anim, c, InvSlotType.LeftHandProsthetic, InvSlotType.LeftHand, LimbType.LeftHand, anim.leftShoulder);
            TryRaiseProstheticArm(anim, c, InvSlotType.RightHandProsthetic, InvSlotType.RightHand, LimbType.RightHand, anim.rightShoulder);
        }

        private static void TryRaiseProstheticArm(
            HumanoidAnimController anim,
            Character c,
            InvSlotType prostheticSlot,
            InvSlotType matchingHandSlot,
            LimbType handLimbType,
            LimbJoint? shoulder)
        {
            if (shoulder == null || shoulder.IsSevered) { return; }

            var inv = c.Inventory;
            if (inv == null) { return; }

            // Never override a hand currently holding a 1H or 2H item/weapon
            if (inv.GetItemInLimbSlot(matchingHandSlot) != null) { return; }

            var item = inv.GetItemInLimbSlot(prostheticSlot);
            if (item == null || item.Removed) { return; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return; }
            if (st.ShieldDef.Category != ShieldCategory.PersonalDirectional ||
                !st.IsOperational ||
                !PersonalShieldManager.IsValidActiveEquipSlot(st.ShieldDef, prostheticSlot))
            {
                return;
            }

            bool isAiming =
#if CLIENT
                ReferenceEquals(c, Character.Controlled)
                    ? ShieldControlDispatcher.IsCharacterAiming(c)
                    : (ShieldControlDispatcher.IsCharacterAiming(c) || st.IsAimProjecting);
#else
                ShieldControlDispatcher.IsCharacterAiming(c);
#endif
            if (!isAiming) { return; }

            var hand = anim.GetLimb(handLimbType, excludeSevered: true);
            if (hand == null || hand.Removed || hand.IsSevered || hand.Disabled) { return; }

            Vector2 shoulderSim = shoulder.WorldAnchorA;
            Vector2 cursorSim = ConvertUnits.ToSimUnits(c.SmoothedCursorPosition);
            Vector2 delta = cursorSim - shoulderSim;
            float lenSq = delta.LengthSquared();
            Vector2 dir = lenSq > 1e-4f
                ? (delta / MathF.Sqrt(lenSq))
                : new Vector2(anim.Dir < 0f ? -1f : 1f, 0f);

            float reach = Math.Max(0.25f, anim.ArmLength * 0.80f);
            Vector2 targetSim = shoulderSim + dir * reach;
            if (!float.IsFinite(targetSim.X) || !float.IsFinite(targetSim.Y)) { return; }

            var animParams = anim.CurrentAnimationParams;
            float armTorque = animParams != null ? animParams.ArmIKStrength : 10f;
            float handTorque = animParams != null ? animParams.HandIKStrength : 10f;

            hand.Disabled = true;
            anim.HandIK(hand, targetSim, armTorque, handTorque, 15f);
        }

        private static void ApplyMovementLimitsPostfix(Character __instance, ref Vector2 __result)
        {
            if (__instance == null) { return; }
            float mult = PersonalShieldManager.GetCharacterShieldMoveSpeedMultiplier(__instance);
            if (mult <= 0f)
            {
                __result = Vector2.Zero;
            }
            else if (mult < 0.999f)
            {
                __result *= mult;
            }
        }

        private static bool PropulsionUsePrefix(Character character, ref bool __result)
        {
            if (character != null && PersonalShieldManager.ShouldImmobilizeCharacter(character))
            {
                __result = false;
                return false;
            }
            return true;
        }

        private static void CharacterInventoryCanBePutInSlotPostfix(
            CharacterInventory __instance,
            Item item,
            int i,
            ref bool __result)
        {
            if (!__result) { return; }
            if (PersonalShieldManager.ShouldRejectDualProstheticEquip(__instance, item, i))
            {
                __result = false;
            }
        }

        private static bool RangedWeaponFindProjectilePrefix(RangedWeapon __instance, ref Projectile? __result)
        {
            if (ProstheticWeaponManager.IsArcEmitter(__instance?.Item))
            {
                __result = null;
                return false;
            }
            return true;
        }

        private static void RangedWeaponUsePostfix(RangedWeapon __instance, Character character, bool __result)
        {
            if (!__result || !AegisShieldsMod.IsAuthoritative || __instance?.Item == null) { return; }
            if (!ProstheticWeaponManager.IsArcEmitter(__instance.Item)) { return; }

            try
            {
                ProstheticWeaponManager.Instance?.HandleArcDisruptorUse(__instance, character);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"RangedWeapon.Use arc disruptor patch error: {ex.Message}");
            }
        }

        internal static void HandleConnectionSignal(
            ConnectionPanel panel,
            Signal signal,
            Connection connection)
        {
            if (!AegisShieldsMod.IsAuthoritative || panel?.Item == null || connection == null) { return; }
            if (panel.Item.Prefab != null &&
                panel.Item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdSanctuaryDome, StringComparison.OrdinalIgnoreCase))
            {
                PersonalShieldManager.Instance?.HandleDomeSignal(panel.Item, signal, connection);
            }
        }
    }
}

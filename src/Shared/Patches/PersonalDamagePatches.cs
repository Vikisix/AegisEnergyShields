using System;
using System.Collections.Generic;
using System.Reflection;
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
        [ThreadStatic]
        private static int _applyAttackDepth;

        private struct AttackScaleState
        {
            public bool Entered;
            public bool Scaled;
            public float OriginalMultiplier;
            public float OriginalStun;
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

        public static void Register(Harmony harmony)
        {
            // 1. Character.ApplyAttack (version-resilient prefix match across 8+ params)
            var applyAttackMethod = FindApplyAttackMethod();
            if (applyAttackMethod != null)
            {
                harmony.Patch(
                    applyAttackMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(ApplyAttackPrefix)),
                    finalizer: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(ApplyAttackFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate Character.ApplyAttack overload.");
            }

            // 2. Character.DamageLimb (version-resilient prefix match: supports 13-param 1.15.38.1 & 14-param 1.15.40.0+)
            var damageLimbMethod = FindDamageLimbMethod();
            if (damageLimbMethod != null)
            {
                harmony.Patch(
                    damageLimbMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(DamageLimbPrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate Character.DamageLimb overload.");
            }

            // 3. MeleeWeapon.HandleImpact (Aegis-IV Kinetic Repulse Bash charge spend)
            // Note: CustomInterface.TickBoxToggled, CustomInterface.ButtonClicked, and ConnectionPanel.ReceiveSignal
            // are patched once in SubmarineShieldManager and forwarded to HandleCustomInterfaceTickBox/Button/HandleConnectionSignal.
            var meleeImpactMethod = AccessTools.Method(
                typeof(MeleeWeapon),
                "HandleImpact",
                new[] { typeof(Fixture) });

            if (meleeImpactMethod != null)
            {
                harmony.Patch(
                    meleeImpactMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(MeleeWeaponHandleImpactPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate MeleeWeapon.HandleImpact(Fixture).");
            }

            // 4. MeleeWeapon.Update (Aegis-IV cursor-aimed vertical/horizontal Holdable pose on RMB + Energy Blade swept arc anti-tunneling)
            var meleeUpdateMethod = AccessTools.Method(
                typeof(MeleeWeapon),
                nameof(MeleeWeapon.Update),
                new[] { typeof(float), typeof(Camera) });

            if (meleeUpdateMethod != null)
            {
                harmony.Patch(
                    meleeUpdateMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(MeleeWeaponUpdatePrefix)),
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(MeleeWeaponUpdatePostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate MeleeWeapon.Update(float, Camera).");
            }

            // 5. AnimController.UpdateAnimationsAfterPhysicsStep (raise free Aegis-Link prosthetic arm toward cursor on RMB)
            var animAfterPhysicsMethod = FindAnimUpdateAfterPhysicsMethod();
            if (animAfterPhysicsMethod != null)
            {
                harmony.Patch(
                    animAfterPhysicsMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(AnimControllerUpdateAfterPhysicsPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate AnimController.UpdateAnimationsAfterPhysicsStep().");
            }

            // 6. Character.ApplyMovementLimits (Heavy Bulwark anchor lock: zero voluntary walking/climbing/swimming while projecting)
            var applyMovementLimitsMethod = FindApplyMovementLimitsMethod();
            if (applyMovementLimitsMethod != null)
            {
                harmony.Patch(
                    applyMovementLimitsMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(ApplyMovementLimitsPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate Character.ApplyMovementLimits(Vector2, float).");
            }

            // 7. Propulsion.Use (block underwater scooter propulsion bypass while anchored by Heavy Bulwark)
            var propulsionUseMethod = FindPropulsionUseMethod();
            if (propulsionUseMethod != null)
            {
                harmony.Patch(
                    propulsionUseMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(PropulsionUsePrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate Propulsion.Use(float, Character).");
            }

            // 8. CharacterInventory.CanBePutInSlot (prevent installing two prosthetic shield arms simultaneously)
            var canBePutInSlotMethod = FindCanBePutInSlotMethod();
            if (canBePutInSlotMethod != null)
            {
                harmony.Patch(
                    canBePutInSlotMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(CharacterInventoryCanBePutInSlotPostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate CharacterInventory.CanBePutInSlot(Item, int, bool, bool).");
            }

            // 9. RangedWeapon.Use (Anti-Alien Arc Disruptor Prosthetic authoritative hitscan arc + chain-arc)
            var rangedUseMethod = FindRangedWeaponUseMethod();
            if (rangedUseMethod != null)
            {
                harmony.Patch(
                    rangedUseMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(RangedWeaponUsePostfix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate RangedWeapon.Use(float, Character).");
            }

            // 10. RangedWeapon.FindProjectile (prevent reactor fuel rods inside aegis_arc_emitter from firing nucleargunbolt)
            var rangedFindProjectileMethod = FindRangedWeaponFindProjectileMethod();
            if (rangedFindProjectileMethod != null)
            {
                harmony.Patch(
                    rangedFindProjectileMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(RangedWeaponFindProjectilePrefix)));
            }
            else
            {
                AegisShieldsMod.LogPatchLookupMiss("PersonalDamagePatches: Could not locate RangedWeapon.FindProjectile(bool).");
            }
        }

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

            _applyAttackDepth++;
            __state.Entered = true;
            try
            {
                bool fullyAbsorbed = mgr.TryInterceptCharacterAttack(
                    __instance,
                    attacker,
                    worldPosition,
                    attack,
                    impulseDirection,
                    targetLimb,
                    out float overflowRatio);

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
            if (__state.Entered && _applyAttackDepth > 0)
            {
                _applyAttackDepth--;
            }

            if (__state.Scaled && attack != null)
            {
                attack.DamageMultiplier = __state.OriginalMultiplier;
                attack.Stun = __state.OriginalStun;
            }

            return __exception;
        }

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

            // Avoid double-absorbing hits that already passed through ApplyAttack on this thread
            if (_applyAttackDepth > 0) { return true; }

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
            PersonalShieldManager.Instance?.HandleCustomInterfaceToggle(ci.Item, tickBoxElement, state, idx);
        }

        internal static void HandleCustomInterfaceButton(
            CustomInterface ci,
            CustomInterface.CustomInterfaceElement btnElement,
            Character? user)
        {
            if (!AegisShieldsMod.IsAuthoritative || ci?.Item == null || btnElement == null) { return; }
            int idx = ci.customInterfaceElementList?.IndexOf(btnElement) ?? -1;
            PersonalShieldManager.Instance?.HandleCustomInterfaceButton(ci.Item, btnElement, user, idx);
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

            // During an active LMB kinetic repulse bash thrust, let vanilla MeleeWeapon.Update drive hitting + EndHit()
            if (__instance!.hitting)
            {
                return true;
            }

            if (item.body == null || !item.body.Enabled)
            {
                __instance.impactQueue?.Clear();
                return false;
            }

            var picker = __instance.picker;
            if (picker == null || picker.Removed || picker.Inventory == null ||
                (!ReferenceEquals(picker.Inventory.GetItemInLimbSlot(InvSlotType.LeftHand), item) &&
                 !ReferenceEquals(picker.Inventory.GetItemInLimbSlot(InvSlotType.RightHand), item)))
            {
                __instance.impactQueue?.Clear();
                __instance.IsActive = false;
                return false;
            }

            if (__instance.impactQueue != null)
            {
                while (__instance.impactQueue.Count > 0)
                {
                    __instance.HandleImpact(__instance.impactQueue.Dequeue());
                }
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
            if (__instance != null && PersonalShieldManager.ShouldImmobilizeCharacter(__instance))
            {
                __result = Vector2.Zero;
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

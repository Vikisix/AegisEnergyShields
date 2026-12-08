using System;
using System.Collections.Generic;
using Barotrauma.Items.Components;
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

        public static void Register(Harmony harmony)
        {
            // 1. Character.ApplyAttack
            var applyAttackMethod = AccessTools.Method(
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
                    typeof(Limb),
                    typeof(float)
                });

            if (applyAttackMethod != null)
            {
                harmony.Patch(
                    applyAttackMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(ApplyAttackPrefix)),
                    finalizer: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(ApplyAttackFinalizer)));
            }
            else
            {
                AegisShieldsMod.LogError("Could not locate Character.ApplyAttack overload for PersonalDamagePatches!");
            }

            // 2. Character.DamageLimb
            var damageLimbMethod = AccessTools.Method(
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
                    typeof(bool),
                    typeof(float),
                    typeof(bool),
                    typeof(bool),
                    typeof(bool)
                });

            if (damageLimbMethod != null)
            {
                harmony.Patch(
                    damageLimbMethod,
                    prefix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(DamageLimbPrefix)));
            }
            else
            {
                AegisShieldsMod.LogError("Could not locate Character.DamageLimb overload for PersonalDamagePatches!");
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

        private static void MeleeWeaponHandleImpactPostfix(MeleeWeapon __instance, Fixture targetFixture)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || targetFixture == null) { return; }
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

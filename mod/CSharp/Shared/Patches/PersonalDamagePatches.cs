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

        private sealed class AttackScaleState
        {
            public bool Entered;
            public bool Scaled;
            public float OriginalMultiplier;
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

            // 3. CustomInterface.TickBoxToggled & ButtonClicked
            var tickBoxMethod = AccessTools.Method(
                typeof(CustomInterface),
                nameof(CustomInterface.TickBoxToggled),
                new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(bool) });

            if (tickBoxMethod != null)
            {
                harmony.Patch(
                    tickBoxMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(CustomInterfaceTickBoxPostfix)));
            }

            var buttonMethod = AccessTools.Method(
                typeof(CustomInterface),
                nameof(CustomInterface.ButtonClicked),
                new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(Character) });

            if (buttonMethod != null)
            {
                harmony.Patch(
                    buttonMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(CustomInterfaceButtonPostfix)));
            }

            // 4. MeleeWeapon.HandleImpact (Aegis-IV Kinetic Repulse Bash charge spend)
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

            // 5. ConnectionPanel.ReceiveSignal (Sanctuary Dome toggle / set_state pins)
            var receiveSignalMethod = AccessTools.Method(
                typeof(ConnectionPanel),
                nameof(ConnectionPanel.ReceiveSignal),
                new[] { typeof(Signal), typeof(Connection) });

            if (receiveSignalMethod != null)
            {
                harmony.Patch(
                    receiveSignalMethod,
                    postfix: new HarmonyMethod(typeof(PersonalDamagePatches), nameof(ConnectionPanelReceiveSignalPostfix)));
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
            out AttackScaleState? __state)
        {
            __state = null;
            if (!AegisShieldsMod.IsAuthoritative) { return true; }

            var mgr = PersonalShieldManager.Instance;
            if (mgr == null || __instance == null || attack == null) { return true; }

            _applyAttackDepth++;
            __state = new AttackScaleState { Entered = true };
            try
            {
                bool fullyAbsorbed = mgr.TryInterceptCharacterAttack(
                    __instance,
                    attacker,
                    worldPosition,
                    attack,
                    deltaTime,
                    impulseDirection,
                    targetLimb,
                    out float overflowRatio);

                if (fullyAbsorbed)
                {
                    // Mandatory: set non-null Afflictions list on AttackResult when returning false (audit #14)
                    __result = new AttackResult(new List<Affliction>(), targetLimb, null, 0f);
                    return false;
                }

                if (overflowRatio < 0.999f)
                {
                    __state.Scaled = true;
                    __state.OriginalMultiplier = attack.DamageMultiplier;
                    attack.DamageMultiplier *= overflowRatio;
                }

                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Character.ApplyAttack shield patch error: {ex.Message}");
                return true;
            }
        }

        private static Exception? ApplyAttackFinalizer(Attack attack, AttackScaleState? __state, Exception? __exception)
        {
            if (__state != null && __state.Entered && _applyAttackDepth > 0)
            {
                _applyAttackDepth--;
            }

            if (__state != null && __state.Scaled && attack != null)
            {
                attack.DamageMultiplier = __state.OriginalMultiplier;
            }

            return __exception;
        }

        private static bool DamageLimbPrefix(
            Character __instance,
            Vector2 worldPosition,
            Limb hitLimb,
            IEnumerable<Affliction> afflictions,
            ref float stun,
            Character attacker,
            ref float damageMultiplier,
            ref AttackResult __result)
        {
            if (!AegisShieldsMod.IsAuthoritative) { return true; }

            // Avoid double-absorbing hits that already passed through ApplyAttack on this thread
            if (_applyAttackDepth > 0) { return true; }

            var mgr = PersonalShieldManager.Instance;
            if (mgr == null || __instance == null || afflictions == null) { return true; }

            try
            {
                bool fullyAbsorbed = mgr.TryInterceptLimbDamage(
                    __instance,
                    worldPosition,
                    hitLimb,
                    afflictions,
                    ref stun,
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

        private static void CustomInterfaceTickBoxPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement tickBoxElement,
            bool state)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || tickBoxElement == null) { return; }
            int idx = __instance.customInterfaceElementList?.IndexOf(tickBoxElement) ?? -1;
            PersonalShieldManager.Instance?.HandleCustomInterfaceToggle(__instance.Item, tickBoxElement, state, idx);
        }

        private static void CustomInterfaceButtonPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement btnElement,
            Character user)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || btnElement == null) { return; }
            int idx = __instance.customInterfaceElementList?.IndexOf(btnElement) ?? -1;
            PersonalShieldManager.Instance?.HandleCustomInterfaceButton(__instance.Item, btnElement, user, idx);
        }

        private static void MeleeWeaponHandleImpactPostfix(MeleeWeapon __instance, Fixture targetFixture)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || targetFixture == null) { return; }
            if (!__instance.Item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Spend 15% Aegis-IV shield charge on kinetic bash impact only while the barrier is actively raised
            if (!ShieldStateStore.TryGet(__instance.Item, out var shieldState) ||
                !PersonalShieldManager.CanAbsorbPersonalHit(shieldState))
            {
                return;
            }

            if (targetFixture.Body?.UserData is Limb hitLimb && hitLimb.character != null && !ReferenceEquals(hitLimb.character, __instance.User))
            {
                PersonalShieldManager.Instance?.TrySpendBashCharge(__instance.User, __instance.Item, hitLimb.WorldPosition);
            }
        }

        private static void ConnectionPanelReceiveSignalPostfix(
            ConnectionPanel __instance,
            Signal signal,
            Connection connection)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || connection == null) { return; }
            if (__instance.Item.Prefab.Identifier.Value.Equals(ShieldDefinitions.IdSanctuaryDome, StringComparison.OrdinalIgnoreCase))
            {
                PersonalShieldManager.Instance?.HandleDomeSignal(__instance.Item, signal, connection);
            }
        }
    }
}

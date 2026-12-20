using System;
using System.Collections.Generic;
using Barotrauma.Items.Components;
using FarseerPhysics;
using FarseerPhysics.Dynamics;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Authoritative shared module managing the two Aegis cybernetic weapon prosthetics:
    /// <list type="bullet">
    ///   <item><description>Hardlight Energy Blade Arm (<c>aegis_blade_arm</c> + child <c>aegis_energy_blade</c>): powered plasma edge with battery drain, Fulgurium bonus, shield-disruption EMP bonus, alien-device cutting, and unpowered weak fallback.</description></item>
    ///   <item><description>Anti-Alien Arc/EMP Disruptor Arm (<c>aegis_arc_arm</c> + child <c>aegis_arc_emitter</c>): battery-powered 650 px multi-sub hitscan arc raycast with anti-alien/machine overload, ruin device neutralization, hostile shield interception, and team-safe 2-hop chain-arc.</description></item>
    /// </list>
    /// Automatically discovered and managed by <see cref="AegisShieldsMod"/> via <see cref="IAegisSharedModule"/>.
    /// </summary>
    public sealed class ProstheticWeaponManager : IAegisSharedModule
    {
        public static ProstheticWeaponManager? Instance { get; private set; }

        // Prefab / Tag / Affliction Identifiers
        private static readonly Identifier IdBladeArm = new Identifier(ShieldDefinitions.IdAegisBladeArm);
        private static readonly Identifier IdEnergyBlade = new Identifier(ShieldDefinitions.IdAegisEnergyBlade);
        private static readonly Identifier IdArcArm = new Identifier(ShieldDefinitions.IdAegisArcArm);
        private static readonly Identifier IdArcEmitter = new Identifier(ShieldDefinitions.IdAegisArcEmitter);

        private static readonly Identifier TagMobileBattery = new Identifier("mobilebattery");
        private static readonly Identifier IdFulguriumBattery = new Identifier("fulguriumbatterycell");
        private static readonly Identifier TagAlien = new Identifier("alien");
        private static readonly Identifier TagAlienArtifact = new Identifier("alienartifact");
        private static readonly Identifier TagSmallAlienArtifact = new Identifier("smallalienartifact");

        private static readonly Identifier AffIdBurn = new Identifier("burn");
        private static readonly Identifier AffIdLacerations = new Identifier("lacerations");
        private static readonly Identifier AffIdElectricShock = new Identifier("electricshock");
        private static readonly Identifier AffIdInternalDamage = new Identifier("internaldamage");
        private static readonly Identifier AffIdEmp = new Identifier("emp");

        // Energy Blade balance constants
        public const float BladeBatteryCostStd = 2.5f;
        public const float BladeBatteryCostFulgurium = 1.8f;
        public const float BladeBaseBurn = 24f;
        public const float BladeBaseLacerations = 12f;
        public const float BladeEmpStd = 16f;
        public const float BladeEmpFulgurium = 22f;
        public const float BladePenetrationStd = 0.35f;
        public const float BladePenetrationFulgurium = 0.50f;
        public const float BladeItemBonusStd = 28f;
        public const float BladeItemBonusFulgurium = 35f;
        public const float BladeFulguriumDamageMult = 1.25f;

        // Arc Disruptor balance constants
        public const float ArcBatteryCostStd = 5.5f;
        public const float ArcBatteryCostFulgurium = 4.0f;
        public const float ArcMaxRangePx = 650f;
        public const float ArcChainRangePx = 220f;
        public const int ArcMaxChainHops = 2;
        public const float ArcChainHop1Falloff = 0.65f;
        public const float ArcChainHop2Falloff = 0.45f;

        public const float ArcBaseShock = 14f;
        public const float ArcBaseBurn = 14f;
        public const float ArcBaseStun = 0.6f;
        public const float ArcBaseEmp = 15f;
        public const float ArcFulguriumDamageMult = 1.25f;

        public const float ArcOverloadMultStd = 2.35f;
        public const float ArcOverloadMultFulgurium = 2.50f;
        public const float ArcOverloadInternalStd = 22f;
        public const float ArcOverloadInternalFulgurium = 28f;
        public const float ArcOverloadEmpStd = 45f;
        public const float ArcOverloadEmpFulgurium = 55f;

        public const float ArcDeviceDamagePrimary = 65f;
        public const float ArcDeviceDamageChain = 45f;
        public const float ArcShieldHitRawStd = 44f;
        public const float ArcShieldHitRawFulgurium = 56f;

        // Canonical VFX palette
        public static readonly Color BladeColorStd = new Color(110, 245, 255, 255);
        public static readonly Color BladeColorFulgurium = new Color(255, 232, 140, 255);
        public static readonly Color ArcColorStd = new Color(138, 196, 255, 255);
        public static readonly Color ArcColorOverload = new Color(196, 128, 255, 255);
        public static readonly Color ArcColorFulgurium = new Color(255, 224, 120, 255);

        private static readonly Category ArcRayCollisionCategories =
            Category.Cat1 | Category.Cat2 | Category.Cat6 | Category.Cat7 | Category.Cat8 | Category.Cat10;

        /// <summary>Pure computed stats for a single Energy Blade melee strike.</summary>
        public readonly struct BladeStrikeParams
        {
            public bool IsPowered { get; }
            public float BatteryCost { get; }
            public float BurnDamage { get; }
            public float LacerationDamage { get; }
            public float EmpDamage { get; }
            public float Penetration { get; }
            public float ItemDamageBonus { get; }

            public BladeStrikeParams(
                bool isPowered,
                float batteryCost,
                float burnDamage,
                float lacerationDamage,
                float empDamage,
                float penetration,
                float itemDamageBonus)
            {
                IsPowered = isPowered;
                BatteryCost = batteryCost;
                BurnDamage = burnDamage;
                LacerationDamage = lacerationDamage;
                EmpDamage = empDamage;
                Penetration = penetration;
                ItemDamageBonus = itemDamageBonus;
            }
        }

        /// <summary>Pure computed stats for a single Arc Disruptor hit (primary or chain hop).</summary>
        public readonly struct ArcDamageParams
        {
            public float BatteryCost { get; }
            public float OverloadMultiplier { get; }
            public float ElectricShock { get; }
            public float Burn { get; }
            public float InternalDamage { get; }
            public float Stun { get; }
            public float Emp { get; }
            public float DeviceDamage { get; }

            public ArcDamageParams(
                float batteryCost,
                float overloadMultiplier,
                float electricShock,
                float burn,
                float internalDamage,
                float stun,
                float emp,
                float deviceDamage)
            {
                BatteryCost = batteryCost;
                OverloadMultiplier = overloadMultiplier;
                ElectricShock = electricShock;
                Burn = burn;
                InternalDamage = internalDamage;
                Stun = stun;
                Emp = emp;
                DeviceDamage = deviceDamage;
            }
        }

        /// <summary>Candidate target record fed into the deterministic chain-arc selector.</summary>
        public readonly struct ArcChainCandidate
        {
            public uint EntityKey { get; }
            public Vector2 WorldPos { get; }
            public int Priority { get; } // 0 = Alien/Machine char, 1 = Hostile Alien Device, 2 = Other hostile char

            public ArcChainCandidate(uint entityKey, Vector2 worldPos, int priority)
            {
                EntityKey = entityKey;
                WorldPos = worldPos;
                Priority = priority;
            }
        }

        /// <summary>Selected chain-arc hop output with exact falloff multiplier.</summary>
        public readonly struct ArcChainSelection
        {
            public uint EntityKey { get; }
            public Vector2 WorldPos { get; }
            public int Priority { get; }
            public float FalloffMultiplier { get; }

            public ArcChainSelection(uint entityKey, Vector2 worldPos, int priority, float falloffMultiplier)
            {
                EntityKey = entityKey;
                WorldPos = worldPos;
                Priority = priority;
                FalloffMultiplier = falloffMultiplier;
            }
        }

        private struct RayHitRecord
        {
            public Fixture Fixture;
            public Vector2 WorldPos;
            public float Fraction;
        }

        private readonly List<Affliction> _scratchAfflictions = new List<Affliction>(6);
        private readonly List<RayHitRecord> _scratchRayHits = new List<RayHitRecord>(32);
        private readonly HashSet<Body> _scratchIgnoredBodies = new HashSet<Body>();
        private readonly List<ArcChainCandidate> _scratchCandidates = new List<ArcChainCandidate>(32);
        private readonly List<ArcChainSelection> _scratchSelectedHops = new List<ArcChainSelection>(ArcMaxChainHops);
        private readonly Dictionary<uint, Character> _scratchCharLookup = new Dictionary<uint, Character>(32);
        private readonly Dictionary<uint, Item> _scratchItemLookup = new Dictionary<uint, Item>(32);

        public void Initialize(Harmony harmony)
        {
            Instance = this;
            ShieldEventHub.OnRoundStarted += ClearScratchBuffers;
            ShieldEventHub.OnRoundEnded += ClearScratchBuffers;
        }

        public void OnLoadCompleted()
        {
        }

        public void Stop()
        {
            ShieldEventHub.OnRoundStarted -= ClearScratchBuffers;
            ShieldEventHub.OnRoundEnded -= ClearScratchBuffers;
            ClearScratchBuffers();
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void ClearScratchBuffers()
        {
            _scratchAfflictions.Clear();
            _scratchRayHits.Clear();
            _scratchIgnoredBodies.Clear();
            _scratchCandidates.Clear();
            _scratchSelectedHops.Clear();
            _scratchCharLookup.Clear();
            _scratchItemLookup.Clear();
        }

        // ---- Locked Public Static Helpers (consumed by ShieldWorldRenderer & tests) ----

        public static bool IsBladeWeapon(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdEnergyBlade;
        }

        public static bool IsArcEmitter(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdArcEmitter;
        }

        public static bool IsBladeArm(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdBladeArm;
        }

        public static bool IsArcArm(Item? item)
        {
            return item?.Prefab != null && item.Prefab.Identifier == IdArcArm;
        }

        public static bool TryGetWeaponBatteryState(
            Item? weaponItem,
            out bool hasPower,
            out bool isFulgurium,
            out float conditionRatio)
        {
            hasPower = false;
            isFulgurium = false;
            conditionRatio = 0f;

            if (weaponItem == null || weaponItem.Removed)
            {
                return false;
            }

            var ownInv = weaponItem.OwnInventory;
            if (ownInv == null)
            {
                return true;
            }

            float totalCond = 0f;
            float totalMax = 0f;
            int cap = ownInv.Capacity;
            for (int i = 0; i < cap; i++)
            {
                Item? contained = ownInv.GetItemAt(i);
                if (!IsBatteryCell(contained) || contained!.Condition <= 0f) { continue; }

                totalCond += contained.Condition;
                totalMax += Math.Max(1f, contained.MaxCondition);
                if (contained.Prefab != null && contained.Prefab.Identifier == IdFulguriumBattery)
                {
                    isFulgurium = true;
                }
            }

            hasPower = totalCond > 0f;
            conditionRatio = totalMax > 0f ? Math.Clamp(totalCond / totalMax, 0f, 1f) : 0f;
            return true;
        }

        public static bool TryGetParentArmBatteryState(
            Item? armItem,
            out bool isDeployed,
            out bool hasPower,
            out bool isFulgurium)
        {
            isDeployed = false;
            hasPower = false;
            isFulgurium = false;

            if (armItem == null || armItem.Removed)
            {
                return false;
            }

            bool isBlade = IsBladeArm(armItem);
            bool isArc = !isBlade && IsArcArm(armItem);
            if (!isBlade && !isArc)
            {
                return false;
            }

            var swappable = armItem.GetComponent<SwappableProsthetic>();
            if (swappable != null && swappable.Mode > 0)
            {
                isDeployed = true;
            }

            Item? childWeapon = null;

            // Mode 0 (retracted): child weapon sits inside armItem.OwnInventory
            var ownInv = armItem.OwnInventory;
            if (ownInv != null)
            {
                int cap = ownInv.Capacity;
                for (int i = 0; i < cap; i++)
                {
                    Item? cand = ownInv.GetItemAt(i);
                    if (cand != null && !cand.Removed && ((isBlade && IsBladeWeapon(cand)) || (isArc && IsArcEmitter(cand))))
                    {
                        childWeapon = cand;
                        break;
                    }
                }
            }

            // Mode 1 (deployed): child weapon sits in wearer's matching hand slot
            if (childWeapon == null && armItem.ParentInventory is CharacterInventory charInv)
            {
                Item? handItem = null;
                if (charInv.IsInLimbSlot(armItem, InvSlotType.LeftHandProsthetic))
                {
                    handItem = charInv.GetItemInLimbSlot(InvSlotType.LeftHand);
                }
                else if (charInv.IsInLimbSlot(armItem, InvSlotType.RightHandProsthetic))
                {
                    handItem = charInv.GetItemInLimbSlot(InvSlotType.RightHand);
                }

                if (handItem != null && !handItem.Removed && ((isBlade && IsBladeWeapon(handItem)) || (isArc && IsArcEmitter(handItem))))
                {
                    childWeapon = handItem;
                    isDeployed = true;
                }
            }

            if (childWeapon != null)
            {
                TryGetWeaponBatteryState(childWeapon, out hasPower, out isFulgurium, out _);
            }

            return true;
        }

        // ---- Pure Testable Math & Predicate Helpers ----

        public static BladeStrikeParams ComputeBladeStrikeParams(
            bool hasPower,
            bool isFulgurium,
            float meleeSkillMult = 1.0f,
            float qualityMult = 1.0f)
        {
            if (!hasPower)
            {
                return new BladeStrikeParams(false, 0f, 0f, 0f, 0f, 0f, 0f);
            }

            float safeMelee = float.IsFinite(meleeSkillMult) ? Math.Clamp(meleeSkillMult, 0.25f, 4.0f) : 1.0f;
            float safeQual = float.IsFinite(qualityMult) ? Math.Clamp(qualityMult, 0.5f, 3.0f) : 1.0f;
            float fulgMult = isFulgurium ? BladeFulguriumDamageMult : 1.0f;
            float totalScale = safeMelee * safeQual * fulgMult;

            return new BladeStrikeParams(
                isPowered: true,
                batteryCost: isFulgurium ? BladeBatteryCostFulgurium : BladeBatteryCostStd,
                burnDamage: BladeBaseBurn * totalScale,
                lacerationDamage: BladeBaseLacerations * totalScale,
                empDamage: isFulgurium ? BladeEmpFulgurium : BladeEmpStd,
                penetration: isFulgurium ? BladePenetrationFulgurium : BladePenetrationStd,
                itemDamageBonus: (isFulgurium ? BladeItemBonusFulgurium : BladeItemBonusStd) * safeQual);
        }

        public static bool IsAlienOrMachineTarget(bool isMachine, float empVulnerability, string? group)
        {
            if (isMachine) { return true; }
            if (float.IsFinite(empVulnerability) && empVulnerability > 0f) { return true; }
            return !string.IsNullOrEmpty(group) &&
                   group.Equals("ancientalien", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAlienOrMachineTarget(Character? character)
        {
            if (character == null || character.Removed) { return false; }
            return IsAlienOrMachineTarget(
                character.IsMachine,
                character.EmpVulnerability,
                character.Group.Value);
        }

        public static ArcDamageParams ComputeArcDamageParams(
            bool isAlienOrMachine,
            bool isFulgurium,
            float hopMultiplier = 1.0f,
            float rangedScaleMult = 1.0f,
            bool isPrimary = true)
        {
            float safeHop = float.IsFinite(hopMultiplier) ? Math.Clamp(hopMultiplier, 0f, 1.0f) : 1.0f;
            float safeRanged = float.IsFinite(rangedScaleMult) ? Math.Clamp(rangedScaleMult, 0.25f, 4.0f) : 1.0f;
            float fulgMult = isFulgurium ? ArcFulguriumDamageMult : 1.0f;
            float batteryCost = isFulgurium ? ArcBatteryCostFulgurium : ArcBatteryCostStd;
            float deviceBase = isPrimary ? ArcDeviceDamagePrimary : ArcDeviceDamageChain;

            if (isAlienOrMachine)
            {
                float overloadMult = isFulgurium ? ArcOverloadMultFulgurium : ArcOverloadMultStd;
                float scale = safeRanged * safeHop;
                return new ArcDamageParams(
                    batteryCost: batteryCost,
                    overloadMultiplier: overloadMult,
                    electricShock: ArcBaseShock * overloadMult * scale,
                    burn: ArcBaseBurn * overloadMult * scale,
                    internalDamage: (isFulgurium ? ArcOverloadInternalFulgurium : ArcOverloadInternalStd) * scale,
                    stun: ArcBaseStun * safeHop,
                    emp: (isFulgurium ? ArcOverloadEmpFulgurium : ArcOverloadEmpStd) * safeHop,
                    deviceDamage: deviceBase * fulgMult);
            }

            float normScale = fulgMult * safeRanged * safeHop;
            return new ArcDamageParams(
                batteryCost: batteryCost,
                overloadMultiplier: 1.0f,
                electricShock: ArcBaseShock * normScale,
                burn: ArcBaseBurn * normScale,
                internalDamage: 0f,
                stun: ArcBaseStun * safeHop,
                emp: ArcBaseEmp * fulgMult * safeHop,
                deviceDamage: deviceBase * fulgMult);
        }

        public static bool IsFriendlyTeamPair(CharacterTeamType userTeam, CharacterTeamType targetTeam)
        {
            if (userTeam == CharacterTeamType.None || targetTeam == CharacterTeamType.None)
            {
                return false;
            }
            if (userTeam == targetTeam)
            {
                return true;
            }
            return (userTeam == CharacterTeamType.Team1 && targetTeam == CharacterTeamType.FriendlyNPC) ||
                   (userTeam == CharacterTeamType.FriendlyNPC && targetTeam == CharacterTeamType.Team1);
        }

        public static bool IsFriendlyToUser(Character? user, Character? target)
        {
            if (user == null || target == null) { return false; }
            if (ReferenceEquals(user, target)) { return true; }
            return IsFriendlyTeamPair(user.TeamID, target.TeamID);
        }

        public static bool IsFriendlySub(Submarine? sub, Character? user)
        {
            if (sub == null || user == null) { return false; }
            if (sub.Info != null && sub.Info.IsRuin) { return false; }
            return IsFriendlyTeamPair(user.TeamID, sub.TeamID);
        }

        public static bool IsHostileAlienDeviceMeta(
            bool hasAlienTag,
            bool isArtifact,
            bool isInInventory,
            bool isIndestructible,
            float condition,
            bool subIsRuin,
            bool subIsFriendly)
        {
            if (isInInventory || isIndestructible || !float.IsFinite(condition) || condition <= 0f)
            {
                return false;
            }
            if (!hasAlienTag || isArtifact)
            {
                return false;
            }
            return subIsRuin || !subIsFriendly;
        }

        public static bool IsHostileAlienDevice(Item? item, Character? user)
        {
            if (item == null || item.Removed) { return false; }
            bool hasAlienTag = item.HasTag(TagAlien);
            if (!hasAlienTag) { return false; }
            bool isArtifact = item.HasTag(TagAlienArtifact) || item.HasTag(TagSmallAlienArtifact);
            bool subIsRuin = item.Submarine?.Info?.IsRuin ?? false;
            bool subIsFriendly = IsFriendlySub(item.Submarine, user);

            return IsHostileAlienDeviceMeta(
                hasAlienTag: true,
                isArtifact: isArtifact,
                isInInventory: item.ParentInventory != null,
                isIndestructible: item.Indestructible,
                condition: item.Condition,
                subIsRuin: subIsRuin,
                subIsFriendly: subIsFriendly);
        }

        /// <summary>
        /// Pure deterministic chain-arc hop selector (up to <paramref name="maxHops"/> jumps).
        /// For each hop from the current anchor point, selects the highest-priority (lowest <see cref="ArcChainCandidate.Priority"/>),
        /// nearest unvisited candidate within <paramref name="maxHopRangePx"/>.
        /// </summary>
        public static void SelectArcChainHops(
            Vector2 primaryAnchorWorld,
            uint primaryEntityKey,
            IReadOnlyList<ArcChainCandidate> candidates,
            int maxHops,
            float maxHopRangePx,
            List<ArcChainSelection> results)
        {
            results.Clear();
            if (candidates == null || candidates.Count == 0 || maxHops <= 0 || maxHopRangePx <= 1f)
            {
                return;
            }

            int clampedMaxHops = Math.Min(maxHops, ArcMaxChainHops);
            float maxDistSq = maxHopRangePx * maxHopRangePx;

            uint visited0 = primaryEntityKey;
            uint visited1 = 0u;
            Vector2 currentAnchor = primaryAnchorWorld;

            for (int hop = 0; hop < clampedMaxHops; hop++)
            {
                int bestIdx = -1;
                int bestPriority = int.MaxValue;
                float bestDistSq = float.MaxValue;

                for (int i = 0; i < candidates.Count; i++)
                {
                    var cand = candidates[i];
                    if (cand.EntityKey == visited0 || (hop > 0 && cand.EntityKey == visited1))
                    {
                        continue;
                    }

                    float distSq = Vector2.DistanceSquared(currentAnchor, cand.WorldPos);
                    if (distSq > maxDistSq || !float.IsFinite(distSq))
                    {
                        continue;
                    }

                    if (cand.Priority < bestPriority ||
                        (cand.Priority == bestPriority && distSq < bestDistSq))
                    {
                        bestPriority = cand.Priority;
                        bestDistSq = distSq;
                        bestIdx = i;
                    }
                }

                if (bestIdx < 0)
                {
                    break;
                }

                var chosen = candidates[bestIdx];
                float falloff = hop == 0 ? ArcChainHop1Falloff : ArcChainHop2Falloff;
                results.Add(new ArcChainSelection(chosen.EntityKey, chosen.WorldPos, chosen.Priority, falloff));

                if (hop == 0) { visited1 = chosen.EntityKey; }
                currentAnchor = chosen.WorldPos;
            }
        }

        // ---- 1. Hardlight Energy Blade Authoritative Combat Pipeline ----

        public void HandleBladeImpact(MeleeWeapon melee, Fixture targetFixture)
        {
            if (!AegisShieldsMod.IsAuthoritative || melee?.Item == null || melee.Item.Removed || targetFixture?.Body == null)
            {
                return;
            }

            Item bladeItem = melee.Item;
            if (!IsBladeWeapon(bladeItem)) { return; }

            Character? user = melee.User;

            // Unpowered fallback: base XML <Attack> already ran inside MeleeWeapon.HandleImpact; skip plasma bonus & VFX
            if (!TryGetWeaponBatteryState(bladeItem, out bool hasPower, out bool isFulgurium, out _) || !hasPower)
            {
                return;
            }

            // Classify hit entity (Limb, SimplePhysics Character, Item, or Structure)
            Character? hitChar = null;
            Limb? hitLimb = null;
            Item? hitItem = null;
            Structure? hitStructure = null;
            Vector2 hitWorldPos = bladeItem.WorldPosition;

            object? ud = targetFixture.Body.UserData;
            if (ud is Limb limb && limb.character != null)
            {
                hitLimb = limb;
                hitChar = limb.character;
                hitWorldPos = limb.WorldPosition;
            }
            else if (ud is Character ch)
            {
                hitChar = ch;
                hitLimb = ch.AnimController?.MainLimb;
                hitWorldPos = ch.WorldPosition;
            }
            else
            {
                hitItem = (ud as Item) ?? TriggerComponent.GetTriggerComponentItem(targetFixture);
                if (hitItem != null)
                {
                    hitWorldPos = hitItem.WorldPosition;
                }
                else if (ud is Structure structure)
                {
                    hitStructure = structure;
                    hitWorldPos = bladeItem.WorldPosition;
                }
            }

            // Ignore self-hits, dead targets, non-damageable props, or indestructible/removed structures BEFORE spending charge
            if (hitChar != null && (hitChar.Removed || hitChar.IsDead || ReferenceEquals(hitChar, user) || hitLimb == null || hitLimb.Removed))
            {
                return;
            }
            if (hitChar == null && hitItem == null && hitStructure == null)
            {
                return;
            }

            bool hitItemIsHostileAlien = false;
            if (hitItem != null)
            {
                if (hitItem.Removed || hitItem.Condition <= 0f || hitItem.Indestructible)
                {
                    return;
                }
                hitItemIsHostileAlien = IsHostileAlienDevice(hitItem, user);
                bool hitItemDamageable = hitItemIsHostileAlien || (hitItem.Prefab != null && hitItem.Prefab.DamagedByMeleeWeapons);
                if (!hitItemDamageable)
                {
                    return;
                }
            }

            int hitStructureSectionIdx = -1;
            if (hitStructure != null)
            {
                if (hitStructure.Removed || hitStructure.Indestructible)
                {
                    return;
                }
                hitStructureSectionIdx = hitStructure.FindSectionIndex(bladeItem.WorldPosition, world: true);
                if (hitStructureSectionIdx < 0)
                {
                    return;
                }
            }

            float meleeSkillMult = 1f + (user?.GetStatValue(StatTypes.MeleeAttackMultiplier) ?? 0f);
            float qualityMult = 1f + bladeItem.GetQualityModifier(Quality.StatType.StrikingPowerMultiplier);
            BladeStrikeParams strike = ComputeBladeStrikeParams(hasPower: true, isFulgurium, meleeSkillMult, qualityMult);

            // Spend battery charge cleanly (snapping residual <= 0.01 to 0 for native MP OnItemBroken sync)
            ConsumeContainedBatteryCondition(bladeItem, strike.BatteryCost);

            bool disruptedShield = false;

            if (hitChar != null && hitLimb != null)
            {
                // Detect if target currently has an operational personal shield (for overload/disrupt VFX flag)
                disruptedShield = PersonalShieldManager.GetActiveDirectionalShieldReadOnly(hitChar) != null ||
                                  PersonalShieldManager.GetActive360ShieldReadOnly(hitChar) != null;

                _scratchAfflictions.Clear();
                TryAddAffliction(_scratchAfflictions, AffIdBurn, strike.BurnDamage, user);
                TryAddAffliction(_scratchAfflictions, AffIdLacerations, strike.LacerationDamage, user);
                TryAddAffliction(_scratchAfflictions, AffIdEmp, strike.EmpDamage, user);

                if (_scratchAfflictions.Count > 0)
                {
                    Vector2 dir = hitWorldPos - (user != null ? user.WorldPosition : bladeItem.WorldPosition);
                    Vector2 impulse = dir.LengthSquared() > 1f ? Vector2.Normalize(dir) * 4f : Vector2.Zero;

                    // Flows cleanly through PersonalDamagePatches.DamageLimbPrefix because _applyAttackDepth == 0
                    hitChar.DamageLimb(
                        worldPosition: hitWorldPos,
                        hitLimb: hitLimb,
                        afflictions: _scratchAfflictions,
                        stun: 0f,
                        playSound: false,
                        attackImpulse: impulse,
                        attacker: user,
                        damageMultiplier: 1.0f,
                        allowStacking: true,
                        penetration: strike.Penetration);
                }
            }
            else if (hitItem != null)
            {
                float itemDmg = hitItemIsHostileAlien
                    ? strike.ItemDamageBonus
                    : strike.ItemDamageBonus * 0.5f;
                hitItem.Condition = Math.Max(0f, hitItem.Condition - itemDmg);
                disruptedShield = hitItemIsHostileAlien;
            }
            else if (hitStructure != null && hitStructureSectionIdx >= 0)
            {
                // Light hardlight scorch on destructible hulls/ruin walls
                hitStructure.AddDamage(hitStructureSectionIdx, isFulgurium ? 8f : 6f, user);
            }

            // Compute blade orientation & emit CyberWeaponVfxEventArgs (FlagBladeSlash)
            Vector2 startWorld = user != null ? user.WorldPosition : bladeItem.WorldPosition;
            float swingAngle = bladeItem.body != null
                ? (bladeItem.body.Dir >= 0f ? bladeItem.body.Rotation : bladeItem.body.Rotation - MathF.PI)
                : 0f;
            float bladeLenPx = 76f;

            byte flags = AegisCyberArcPacket.FlagBladeSlash;
            if (disruptedShield) { flags |= AegisCyberArcPacket.FlagOverloadOrDisrupt; }
            if (isFulgurium) { flags |= AegisCyberArcPacket.FlagFulgurium; }

            Color vfxColor = isFulgurium ? BladeColorFulgurium : BladeColorStd;

            ShieldEventHub.RaiseCyberWeaponVfx(new CyberWeaponVfxEventArgs(
                itemId: bladeItem.ID,
                flags: flags,
                startWorld: startWorld,
                endWorld: hitWorldPos,
                chainCount: 0,
                chain1World: new Vector2(swingAngle, bladeLenPx),
                chain2World: Vector2.Zero,
                arcColor: vfxColor));
        }

        // ---- 2. Anti-Alien Arc/EMP Disruptor Authoritative Combat Pipeline ----

        public void HandleArcDisruptorUse(RangedWeapon weapon, Character? user)
        {
            if (!AegisShieldsMod.IsAuthoritative || weapon?.Item == null || weapon.Item.Removed)
            {
                return;
            }

            Item emitterItem = weapon.Item;
            if (!IsArcEmitter(emitterItem)) { return; }

            if (!TryGetWeaponBatteryState(emitterItem, out bool hasPower, out bool isFulgurium, out _) || !hasPower)
            {
                return;
            }

            float batteryCost = isFulgurium ? ArcBatteryCostFulgurium : ArcBatteryCostStd;
            ConsumeContainedBatteryCondition(emitterItem, batteryCost);

            // Resolve barrel start & firing vector in world coordinates
            Vector2 barrelOffsetDisplay = ConvertUnits.ToDisplayUnits(weapon.TransformedBarrelPos);
            Vector2 startWorld = emitterItem.WorldPosition + barrelOffsetDisplay;

            float aimAngleRad;
            if (emitterItem.body != null)
            {
                aimAngleRad = emitterItem.body.Dir >= 0f
                    ? emitterItem.body.Rotation
                    : emitterItem.body.Rotation - MathF.PI;
            }
            else if (user != null)
            {
                Vector2 delta = user.CursorWorldPosition - startWorld;
                aimAngleRad = delta.LengthSquared() > 1f
                    ? MathF.Atan2(delta.Y, delta.X)
                    : (user.AnimController != null && user.AnimController.Dir < 0f ? MathF.PI : 0f);
            }
            else
            {
                aimAngleRad = 0f;
            }

            Vector2 unitDir = new Vector2(MathF.Cos(aimAngleRad), MathF.Sin(aimAngleRad));
            Vector2 maxEndWorld = startWorld + unitDir * ArcMaxRangePx;

            // Light recoil impulse on weapon body (vanilla RangedWeapon only recoils when a Projectile spawns)
            if (emitterItem.body != null)
            {
                emitterItem.body.ApplyLinearImpulse(-unitDir * Math.Max(0.5f, emitterItem.body.Mass) * 18f, 32f);
            }

            // Collect bodies to ignore (shooter's own limbs & held shield pushers)
            _scratchIgnoredBodies.Clear();
            if (user?.AnimController != null)
            {
                foreach (Body b in user.AnimController.GetAllPhysicsBodies())
                {
                    if (b != null) { _scratchIgnoredBodies.Add(b); }
                }
                if (user.HeldItems != null)
                {
                    foreach (Item held in user.HeldItems)
                    {
                        var pusher = held?.GetComponent<Holdable>()?.Pusher?.FarseerBody;
                        if (pusher != null) { _scratchIgnoredBodies.Add(pusher); }
                    }
                }
            }

            // 1. Multi-submarine physical hitscan raycast (origin sub, open water, other loaded subs)
            PerformMultiSubArcRaycast(emitterItem, user, startWorld, maxEndWorld, out RayHitRecord primaryRayHit, out bool hasPhysicalHit);

            Vector2 endWorld = hasPhysicalHit ? primaryRayHit.WorldPos : maxEndWorld;
            float physicalDistPx = hasPhysicalHit
                ? Vector2.Distance(startWorld, primaryRayHit.WorldPos)
                : ArcMaxRangePx;

            // 2. Hostile shield interception along [startWorld, endWorld] (with outward friendly passthrough!)
            float rangedScaleMult = (1f + emitterItem.GetQualityModifier(Quality.StatType.FirepowerMultiplier) +
                                     (user?.GetStatValue(StatTypes.RangedAttackMultiplier) ?? 0f)) *
                                    Math.Max(0.1f, weapon.WeaponDamageModifier);

            bool hitShieldBlocked = TryInterceptHostileShieldAlongRay(
                startWorld,
                unitDir,
                physicalDistPx,
                user,
                emitterItem.Submarine,
                isFulgurium,
                out Vector2 shieldHitPos,
                out bool shieldAbsorbedFully);

            bool anyOverload = false;
            Vector2 chain1World = Vector2.Zero;
            Vector2 chain2World = Vector2.Zero;
            byte chainCount = 0;

            if (hitShieldBlocked)
            {
                anyOverload = true;
                if (shieldAbsorbedFully)
                {
                    endWorld = shieldHitPos;
                    EmitArcVfx(emitterItem, startWorld, endWorld, 0, Vector2.Zero, Vector2.Zero, anyOverload, isFulgurium);
                    return;
                }
            }

            // 3. Apply primary hit damage & resolve chain-arc anchor
            uint primaryEntityKey = 0u;
            bool allowChainArc = false;

            if (hasPhysicalHit && primaryRayHit.Fixture?.Body != null)
            {
                object? ud = primaryRayHit.Fixture.Body.UserData;
                Character? hitChar = null;
                Limb? hitLimb = null;
                Item? hitItem = null;

                if (ud is Limb limb && limb.character != null)
                {
                    hitLimb = limb;
                    hitChar = limb.character;
                }
                else if (ud is Character ch)
                {
                    hitChar = ch;
                    hitLimb = ch.AnimController?.MainLimb;
                }
                else
                {
                    hitItem = (ud as Item) ?? TriggerComponent.GetTriggerComponentItem(primaryRayHit.Fixture);
                }

                if (hitChar != null && !hitChar.Removed && !hitChar.IsDead && !ReferenceEquals(hitChar, user))
                {
                    bool isAlienOrMachine = IsAlienOrMachineTarget(hitChar);
                    if (isAlienOrMachine) { anyOverload = true; }

                    ArcDamageParams dmg = ComputeArcDamageParams(
                        isAlienOrMachine: isAlienOrMachine,
                        isFulgurium: isFulgurium,
                        hopMultiplier: 1.0f,
                        rangedScaleMult: rangedScaleMult,
                        isPrimary: true);

                    ApplyArcCharacterDamage(hitChar, hitLimb, endWorld, unitDir, user, dmg, isAlienOrMachine);

                    primaryEntityKey = EncodeCharacterKey(hitChar.ID);
                    allowChainArc = !IsFriendlyToUser(user, hitChar);
                }
                else if (hitItem != null && IsHostileAlienDevice(hitItem, user))
                {
                    anyOverload = true;
                    ArcDamageParams dmg = ComputeArcDamageParams(
                        isAlienOrMachine: true,
                        isFulgurium: isFulgurium,
                        hopMultiplier: 1.0f,
                        rangedScaleMult: rangedScaleMult,
                        isPrimary: true);

                    ApplyArcAlienDeviceDamage(hitItem, dmg.DeviceDamage);

                    primaryEntityKey = EncodeItemKey(hitItem.ID);
                    allowChainArc = true;
                }
            }

            // 4. Team-safe 2-hop chain-arc (220 px radius, 0.65x / 0.45x falloff)
            if (allowChainArc)
            {
                ExecuteTeamSafeChainArc(
                    primaryAnchorWorld: endWorld,
                    primaryEntityKey: primaryEntityKey,
                    user: user,
                    isFulgurium: isFulgurium,
                    rangedScaleMult: rangedScaleMult,
                    ref anyOverload,
                    out chainCount,
                    out chain1World,
                    out chain2World);
            }

            EmitArcVfx(emitterItem, startWorld, endWorld, chainCount, chain1World, chain2World, anyOverload, isFulgurium);
        }

        private void PerformMultiSubArcRaycast(
            Item emitterItem,
            Character? user,
            Vector2 startWorld,
            Vector2 endWorld,
            out RayHitRecord bestHit,
            out bool foundHit)
        {
            bestHit = default;
            foundHit = false;
            _scratchRayHits.Clear();

            if (GameMain.World == null) { return; }

            Vector2 startSimWorld = ConvertUnits.ToSimUnits(startWorld);
            Vector2 endSimWorld = ConvertUnits.ToSimUnits(endWorld);
            Submarine? originSub = emitterItem.Submarine;

            // 1. Origin submarine local space
            if (originSub != null && !originSub.Removed)
            {
                CastArcRayInSpace(
                    emitterItem,
                    user,
                    startSimWorld - originSub.SimPosition,
                    endSimWorld - originSub.SimPosition,
                    originSub);
            }

            // 2. Open world space (exterior hulls, open-water creatures, level Voronoi walls)
            CastArcRayInSpace(emitterItem, user, startSimWorld, endSimWorld, null);

            // 3. Other loaded submarines / ruins whose bounds could intersect the ray
            var loadedSubs = Submarine.Loaded;
            if (loadedSubs != null)
            {
                for (int i = 0; i < loadedSubs.Count; i++)
                {
                    Submarine? otherSub = loadedSubs[i];
                    if (otherSub == null || otherSub.Removed || ReferenceEquals(otherSub, originSub))
                    {
                        continue;
                    }

                    CastArcRayInSpace(
                        emitterItem,
                        user,
                        startSimWorld - otherSub.SimPosition,
                        endSimWorld - otherSub.SimPosition,
                        otherSub);
                }
            }

            if (_scratchRayHits.Count == 0) { return; }

            float minFraction = float.MaxValue;
            int bestIdx = -1;
            for (int i = 0; i < _scratchRayHits.Count; i++)
            {
                if (_scratchRayHits[i].Fraction < minFraction)
                {
                    minFraction = _scratchRayHits[i].Fraction;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                bestHit = _scratchRayHits[bestIdx];
                foundHit = true;
            }
        }

        private void CastArcRayInSpace(
            Item emitterItem,
            Character? user,
            Vector2 rayStartSim,
            Vector2 rayEndSim,
            Submarine? sub)
        {
            if (Vector2.DistanceSquared(rayStartSim, rayEndSim) < 1e-6f) { return; }

            GameMain.World.RayCast((Fixture fixture, Vector2 point, Vector2 normal, float fraction) =>
            {
                if (fixture?.Body == null || fixture.IsSensor) { return -1f; }
                if (_scratchIgnoredBodies.Contains(fixture.Body)) { return -1f; }

                object? ud = fixture.Body.UserData;
                if (ud is LevelObject levelObj && (levelObj.Prefab == null || !levelObj.Prefab.TakeLevelWallDamage)) { return -1f; }
                if (ud is VineTile || ud is Gap || ud is Hull || fixture.UserData is Hull || ud as string == "ruinroom")
                {
                    return -1f;
                }
                if (ud is Holdable { CanPush: false }) { return -1f; }

                if (fixture.CollidesWith == Category.None && fixture.CollisionCategories != Category.Cat10)
                {
                    return -1f;
                }

                // Submarine coordinate space filtering (prevents ghost hits across sub/world boundaries)
                if (sub != null)
                {
                    if (ud is Voronoi2.VoronoiCell) { return -1f; }
                    if (ud is Entity ent && ent.Submarine != sub) { return -1f; }
                    if (ud is Limb { character: var limbChar } && limbChar?.Submarine != sub) { return -1f; }
                    if (fixture.Body == Level.Loaded?.TopBarrier || fixture.Body == Level.Loaded?.BottomBarrier)
                    {
                        return -1f;
                    }
                }
                else
                {
                    if (ud is Entity ent && ent.Submarine != null) { return -1f; }
                    if (ud is Limb { character: var limbChar } && limbChar?.Submarine != null) { return -1f; }
                }

                Item? hitItem = (ud as Item) ?? TriggerComponent.GetTriggerComponentItem(fixture);
                if (hitItem != null)
                {
                    if (ReferenceEquals(hitItem, emitterItem) || hitItem.Removed || hitItem.Condition <= 0f)
                    {
                        return -1f;
                    }
                    bool damageable = (hitItem.Prefab != null && hitItem.Prefab.DamagedByProjectiles) ||
                                      hitItem.GetComponent<Door>() != null ||
                                      IsHostileAlienDevice(hitItem, user);
                    if (!damageable)
                    {
                        return -1f;
                    }
                }

                if (ud is Limb { character: var ch } && (ch == null || ch.Removed || ch.IsDead || ReferenceEquals(ch, user)))
                {
                    return -1f;
                }
                if (ud is Character directCh && (directCh.Removed || directCh.IsDead || ReferenceEquals(directCh, user)))
                {
                    return -1f;
                }

                Vector2 worldPos = ConvertUnits.ToDisplayUnits(sub != null ? (point + sub.SimPosition) : point);
                if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Y)) { return -1f; }

                _scratchRayHits.Add(new RayHitRecord
                {
                    Fixture = fixture,
                    WorldPos = worldPos,
                    Fraction = Math.Clamp(fraction, 0f, 1f)
                });

                return 1f;
            }, rayStartSim, rayEndSim, ArcRayCollisionCategories);
        }

        private static bool TryInterceptHostileShieldAlongRay(
            Vector2 startWorld,
            Vector2 unitDir,
            float maxDistPx,
            Character? attacker,
            Submarine? launchSub,
            bool isFulgurium,
            out Vector2 bestHitPos,
            out bool absorbedFully)
        {
            bestHitPos = startWorld + unitDir * maxDistPx;
            absorbedFully = false;

            if (ShieldStateStore.ActiveSubShields.Count == 0 &&
                ShieldStateStore.ActiveDomes.Count == 0 &&
                ShieldStateStore.ActivePersonalShields.Count == 0)
            {
                return false;
            }

            float bestT = maxDistPx;
            Submarine? bestCoreSub = null;
            ShieldRuntimeState? bestSubTurret = null;
            float bestSubTurretAngle = 0f;
            ShieldRuntimeState? bestDome = null;
            ShieldRuntimeState? bestPersonalBarrier = null;
            float bestPersonalAngleDeg = 0f;

            // 1. Submarine Core 360 / Phase-EMP envelopes & Turret umbrellas
            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count > 0)
            {
                float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                var loadedSubs = Submarine.Loaded;
                if (loadedSubs != null)
                {
                    for (int i = 0; i < loadedSubs.Count; i++)
                    {
                        var sub = loadedSubs[i];
                        if (sub == null || sub.Removed || IsFriendlySub(sub, attacker)) { continue; }
                        if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out ShieldMath.SubmarineEnvelope env)) { continue; }
                        if (!ShieldMath.TryIntersectRayRoundedBox(startWorld, unitDir, bestT, in env, out Vector2 hitPos, out float distPx, out _))
                        {
                            continue;
                        }
                        if (distPx >= bestT) { continue; }

                        bool anyCoreCovers = false;
                        for (int j = 0; j < subShields.Count; j++)
                        {
                            var st = subShields[j];
                            if (st?.Item != null && !st.Item.Removed && st.IsOperational &&
                                st.ShieldDef.Category != ShieldCategory.SubmarineDirectional &&
                                ReferenceEquals(st.Item.Submarine, sub) &&
                                SubmarineShieldManager.DoesShieldCoverPoint(st, sub, hitPos, out _))
                            {
                                anyCoreCovers = true;
                                break;
                            }
                        }
                        if (!anyCoreCovers) { continue; }

                        bestT = distPx;
                        bestHitPos = hitPos;
                        bestCoreSub = sub;
                        bestSubTurret = null;
                        bestDome = null;
                        bestPersonalBarrier = null;
                    }
                }

                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional) { continue; }
                    var ownerSub = st.Item.Submarine;
                    if (ownerSub == null || ownerSub.Removed || IsFriendlySub(ownerSub, attacker)) { continue; }

                    SubmarineShieldManager.GetTurretMountLimits(st, out _, out _, out float effectiveArcDeg, out float localRadiusPx);
                    if (!ShieldMath.TryIntersectRayTurretArc(
                        startWorld, unitDir, bestT, st.Item.WorldPosition, localRadiusPx,
                        st.FacingAngleDeg, effectiveArcDeg, out Vector2 hitPos, out float distPx, out float hitAngleDeg))
                    {
                        continue;
                    }
                    if (distPx >= bestT) { continue; }

                    bestT = distPx;
                    bestHitPos = hitPos;
                    bestCoreSub = null;
                    bestSubTurret = st;
                    bestSubTurretAngle = hitAngleDeg;
                    bestDome = null;
                    bestPersonalBarrier = null;
                }
            }

            // 2. Sanctuary Deployable Domes (one-way outward friendly passthrough)
            var domes = ShieldStateStore.ActiveDomes;
            for (int i = 0; i < domes.Count; i++)
            {
                var dome = domes[i];
                if (dome?.Item == null || dome.Item.Removed || !dome.IsOperational || dome.Item.ParentInventory != null) { continue; }

                float radius = dome.DomeRadiusPx > 1f
                    ? dome.DomeRadiusPx
                    : (dome.ShieldDef.RadiusPx > 1f ? dome.ShieldDef.RadiusPx : ShieldDefinitions.GlobalRules.SanctuaryDomeRadiusPx);
                Vector2 center = dome.Item.WorldPosition;

                if (!ShieldMath.TryIntersectRayCircle(startWorld, unitDir, bestT, center, radius, out Vector2 hitPos, out float tNorm))
                {
                    continue;
                }
                float distPx = tNorm * bestT;
                if (distPx >= bestT) { continue; }

                CharacterTeamType domeTeam = PersonalShieldManager.ResolveDomeOwnerTeam(dome);
                bool isFriendly = (attacker != null && IsFriendlyTeamPair(attacker.TeamID, domeTeam)) ||
                                  (launchSub != null && IsFriendlyTeamPair(launchSub.TeamID, domeTeam));
                bool originInside = ShieldMath.IsPointInsideCircle(startWorld, center, radius);
                if (dome.ShieldDef.OneWayFriendlyFire &&
                    ShieldMath.IsOutwardFriendlyShot(startWorld, hitPos, unitDir, center, radius, radius, originInside, isFriendly))
                {
                    continue;
                }
                if (isFriendly) { continue; }

                bestT = distPx;
                bestHitPos = hitPos;
                bestCoreSub = null;
                bestSubTurret = null;
                bestDome = dome;
                bestPersonalBarrier = null;
            }

            // 3. Actively raised Personal Directional Barriers & Heavy Bulwark Prosthetic Arcs
            var personal = ShieldStateStore.ActivePersonalShields;
            Vector2 endWorld = startWorld + unitDir * bestT;
            for (int i = 0; i < personal.Count; i++)
            {
                var st = personal[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }

                if (PersonalShieldManager.TryResolveActiveStraightBarrier(
                        st, attacker, unitDir, out Character? bearer,
                        out Vector2 faceCenter, out Vector2 forward, out Vector2 edgeAxis, out float halfH) &&
                    bearer != null && !IsFriendlyToUser(attacker, bearer))
                {
                    float halfSpan = halfH + 6f;
                    if (ShieldMath.TryIntersectSegments(
                            startWorld, endWorld,
                            faceCenter - edgeAxis * halfSpan,
                            faceCenter + edgeAxis * halfSpan,
                            out Vector2 hitPos, out float tNorm))
                    {
                        float distPx = tNorm * bestT;
                        if (distPx < bestT)
                        {
                            bestT = distPx;
                            endWorld = startWorld + unitDir * bestT;
                            bestHitPos = hitPos;
                            bestCoreSub = null;
                            bestSubTurret = null;
                            bestDome = null;
                            bestPersonalBarrier = st;
                            bestPersonalAngleDeg = ShieldMath.VectorToAngleDeg(forward);
                        }
                    }
                    continue;
                }

                if (PersonalShieldManager.TryResolveActiveProstheticBulwark(
                        st, attacker, out Character? bulwarkBearer, out _,
                        out Vector2 arcCenter, out Vector2 aimDir, out float facingDeg, out float radiusPx, out float arcWidthDeg) &&
                    bulwarkBearer != null)
                {
                    if (!ShieldMath.TryIntersectRayTurretArc(
                            startWorld, unitDir, bestT, arcCenter, radiusPx,
                            facingDeg, arcWidthDeg, out Vector2 hitPos, out float distPx, out float hitAngleDeg))
                    {
                        continue;
                    }
                    if (distPx >= bestT) { continue; }

                    bool isFriendly = PersonalShieldManager.IsFriendlyToBearer(bulwarkBearer, attacker, launchSub);
                    if (isFriendly) { continue; }

                    bestT = distPx;
                    endWorld = startWorld + unitDir * bestT;
                    bestHitPos = hitPos;
                    bestCoreSub = null;
                    bestSubTurret = null;
                    bestDome = null;
                    bestPersonalBarrier = st;
                    bestPersonalAngleDeg = hitAngleDeg;
                }
            }

            if (bestCoreSub == null && bestSubTurret == null && bestDome == null && bestPersonalBarrier == null)
            {
                return false;
            }

            float shieldRawDmg = isFulgurium ? ArcShieldHitRawFulgurium : ArcShieldHitRawStd;
            float overflow = 1.0f;

            if (bestCoreSub != null && SubmarineShieldManager.Instance != null)
            {
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional) { continue; }
                    if (!ReferenceEquals(st.Item.Submarine, bestCoreSub)) { continue; }
                    if (!SubmarineShieldManager.DoesShieldCoverPoint(st, bestCoreSub, bestHitPos, out float ang)) { continue; }

                    var res = SubmarineShieldManager.Instance.ApplySubmarineShieldDamage(
                        st, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, ang);
                    overflow = res.OverflowRatio;
                    break;
                }
            }
            else if (bestSubTurret != null && SubmarineShieldManager.Instance != null)
            {
                var res = SubmarineShieldManager.Instance.ApplySubmarineShieldDamage(
                    bestSubTurret, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, bestSubTurretAngle);
                overflow = res.OverflowRatio;
            }
            else if (bestDome != null && PersonalShieldManager.Instance != null)
            {
                float ang = ShieldMath.VectorToAngleDeg(bestHitPos - bestDome.Item.WorldPosition);
                var res = PersonalShieldManager.Instance.ApplyDamageToShieldState(
                    bestDome, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, ang, 1.0f);
                overflow = res.OverflowRatio;
            }
            else if (bestPersonalBarrier != null && PersonalShieldManager.Instance != null)
            {
                var res = PersonalShieldManager.Instance.ApplyDamageToShieldState(
                    bestPersonalBarrier, shieldRawDmg, isEmp: true, isEnergy: true, bestHitPos, bestPersonalAngleDeg, 1.0f);
                overflow = res.OverflowRatio;
            }

            absorbedFully = overflow <= 0.001f;
            return true;
        }

        private void ExecuteTeamSafeChainArc(
            Vector2 primaryAnchorWorld,
            uint primaryEntityKey,
            Character? user,
            bool isFulgurium,
            float rangedScaleMult,
            ref bool anyOverload,
            out byte chainCount,
            out Vector2 chain1World,
            out Vector2 chain2World)
        {
            chainCount = 0;
            chain1World = Vector2.Zero;
            chain2World = Vector2.Zero;

            _scratchCandidates.Clear();
            _scratchSelectedHops.Clear();
            _scratchCharLookup.Clear();
            _scratchItemLookup.Clear();

            // Pre-cull radius = ArcMaxChainHops * ArcChainRangePx (440 px) around primary hit
            float maxSearchDist = ArcChainRangePx * ArcMaxChainHops + 32f;
            float maxSearchSq = maxSearchDist * maxSearchDist;

            // 1. Gather hostile characters (strictly skipping user, same team, Team1 <-> FriendlyNPC, dead/removed)
            var chars = Character.CharacterList;
            if (chars != null)
            {
                for (int i = 0; i < chars.Count; i++)
                {
                    var ch = chars[i];
                    if (ch == null || ch.Removed || ch.IsDead) { continue; }
                    if (IsFriendlyToUser(user, ch)) { continue; }

                    Vector2 pos = ch.WorldPosition;
                    if (Vector2.DistanceSquared(primaryAnchorWorld, pos) > maxSearchSq) { continue; }

                    uint key = EncodeCharacterKey(ch.ID);
                    if (key == primaryEntityKey) { continue; }

                    int priority = IsAlienOrMachineTarget(ch) ? 0 : 2;
                    _scratchCandidates.Add(new ArcChainCandidate(key, pos, priority));
                    _scratchCharLookup[key] = ch;
                }
            }

            // 2. Gather hostile alien ruin devices (strictly sparing friendly sub electronics & lootable artifacts)
            var items = Item.ItemList;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null || !IsHostileAlienDevice(it, user)) { continue; }

                    Vector2 pos = it.WorldPosition;
                    if (Vector2.DistanceSquared(primaryAnchorWorld, pos) > maxSearchSq) { continue; }

                    uint key = EncodeItemKey(it.ID);
                    if (key == primaryEntityKey) { continue; }

                    _scratchCandidates.Add(new ArcChainCandidate(key, pos, priority: 1));
                    _scratchItemLookup[key] = it;
                }
            }

            if (_scratchCandidates.Count == 0) { return; }

            SelectArcChainHops(
                primaryAnchorWorld,
                primaryEntityKey,
                _scratchCandidates,
                ArcMaxChainHops,
                ArcChainRangePx,
                _scratchSelectedHops);

            Vector2 prevPos = primaryAnchorWorld;
            for (int i = 0; i < _scratchSelectedHops.Count; i++)
            {
                var hop = _scratchSelectedHops[i];
                Vector2 hopDir = hop.WorldPos - prevPos;
                Vector2 unitHopDir = hopDir.LengthSquared() > 1f ? Vector2.Normalize(hopDir) : Vector2.UnitX;

                if (_scratchCharLookup.TryGetValue(hop.EntityKey, out Character? targetChar) &&
                    targetChar != null && !targetChar.Removed && !targetChar.IsDead)
                {
                    bool isAlienOrMachine = IsAlienOrMachineTarget(targetChar);
                    if (isAlienOrMachine) { anyOverload = true; }

                    ArcDamageParams dmg = ComputeArcDamageParams(
                        isAlienOrMachine: isAlienOrMachine,
                        isFulgurium: isFulgurium,
                        hopMultiplier: hop.FalloffMultiplier,
                        rangedScaleMult: rangedScaleMult,
                        isPrimary: false);

                    ApplyArcCharacterDamage(
                        targetChar,
                        targetChar.AnimController?.MainLimb,
                        hop.WorldPos,
                        unitHopDir,
                        user,
                        dmg,
                        isAlienOrMachine);
                }
                else if (_scratchItemLookup.TryGetValue(hop.EntityKey, out Item? targetItem) &&
                         targetItem != null && !targetItem.Removed && targetItem.Condition > 0f)
                {
                    anyOverload = true;
                    ArcDamageParams dmg = ComputeArcDamageParams(
                        isAlienOrMachine: true,
                        isFulgurium: isFulgurium,
                        hopMultiplier: hop.FalloffMultiplier,
                        rangedScaleMult: rangedScaleMult,
                        isPrimary: false);

                    ApplyArcAlienDeviceDamage(targetItem, dmg.DeviceDamage);
                }

                if (i == 0) { chain1World = hop.WorldPos; }
                else if (i == 1) { chain2World = hop.WorldPos; }
                chainCount++;
                prevPos = hop.WorldPos;
            }
        }

        private void ApplyArcCharacterDamage(
            Character target,
            Limb? targetLimb,
            Vector2 hitWorldPos,
            Vector2 unitDir,
            Character? attacker,
            ArcDamageParams dmg,
            bool isAlienOrMachine)
        {
            Limb? limb = (targetLimb != null && !targetLimb.Removed)
                ? targetLimb
                : target.AnimController?.MainLimb;
            if (limb == null || limb.Removed) { return; }

            _scratchAfflictions.Clear();
            TryAddAffliction(_scratchAfflictions, AffIdElectricShock, dmg.ElectricShock, attacker);
            TryAddAffliction(_scratchAfflictions, AffIdBurn, dmg.Burn, attacker);
            if (dmg.InternalDamage > 0.01f)
            {
                TryAddAffliction(_scratchAfflictions, AffIdInternalDamage, dmg.InternalDamage, attacker);
            }
            if (dmg.Emp > 0.01f)
            {
                TryAddAffliction(_scratchAfflictions, AffIdEmp, dmg.Emp, attacker);
            }

            if (_scratchAfflictions.Count == 0) { return; }

            float penetration = isAlienOrMachine ? 0.50f : 0.20f;
            target.DamageLimb(
                worldPosition: hitWorldPos,
                hitLimb: limb,
                afflictions: _scratchAfflictions,
                stun: dmg.Stun,
                playSound: false,
                attackImpulse: unitDir * 3.5f,
                attacker: attacker,
                damageMultiplier: 1.0f,
                allowStacking: true,
                penetration: penetration);
        }

        private static void ApplyArcAlienDeviceDamage(Item alienDevice, float damage)
        {
            if (alienDevice == null || alienDevice.Removed || alienDevice.Indestructible || damage <= 0f)
            {
                return;
            }

            alienDevice.Condition = Math.Max(0f, alienDevice.Condition - damage);

            // Instantly drain stored energy on alien generators (e.g. aliengenerator_new PowerContainer)
            var powerContainer = alienDevice.GetComponent<PowerContainer>();
            if (powerContainer != null && powerContainer.Charge > 0f)
            {
                powerContainer.Charge = 0f;
            }
        }

        private static void EmitArcVfx(
            Item emitterItem,
            Vector2 startWorld,
            Vector2 endWorld,
            byte chainCount,
            Vector2 chain1World,
            Vector2 chain2World,
            bool isOverload,
            bool isFulgurium)
        {
            byte flags = 0;
            if (isOverload) { flags |= AegisCyberArcPacket.FlagOverloadOrDisrupt; }
            if (isFulgurium) { flags |= AegisCyberArcPacket.FlagFulgurium; }

            Color color = isFulgurium
                ? ArcColorFulgurium
                : (isOverload ? ArcColorOverload : ArcColorStd);

            ShieldEventHub.RaiseCyberWeaponVfx(new CyberWeaponVfxEventArgs(
                itemId: emitterItem.ID,
                flags: flags,
                startWorld: startWorld,
                endWorld: endWorld,
                chainCount: chainCount,
                chain1World: chain1World,
                chain2World: chain2World,
                arcColor: color));
        }

        // ---- Shared Internal Utility Helpers ----

        private static uint EncodeCharacterKey(ushort charId) => 0x10000000u | charId;
        private static uint EncodeItemKey(ushort itemId) => 0x20000000u | itemId;

        private static bool IsBatteryCell(Item? item)
        {
            if (item == null || item.Removed) { return false; }
            return item.HasTag(TagMobileBattery) ||
                   (item.Prefab?.Identifier.Value.IndexOf("battery", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static float ConsumeContainedBatteryCondition(Item weaponItem, float amount)
        {
            var ownInv = weaponItem?.OwnInventory;
            if (ownInv == null) { return 0f; }

            float remaining = Math.Max(0f, amount);
            float totalLeft = 0f;
            int cap = ownInv.Capacity;
            for (int i = 0; i < cap; i++)
            {
                Item? contained = ownInv.GetItemAt(i);
                if (!IsBatteryCell(contained) || contained!.Condition <= 0f) { continue; }

                if (remaining > 0f)
                {
                    float current = contained.Condition;
                    float take = Math.Min(current, remaining);
                    contained.Condition = PersonalShieldManager.ComputePostDrainBatteryCondition(current, take);
                    remaining = Math.Max(0f, remaining - take);
                }

                if (contained.Condition > 0f)
                {
                    totalLeft += contained.Condition;
                }
            }
            return totalLeft;
        }

        private static void TryAddAffliction(List<Affliction> list, Identifier id, float strength, Character? source)
        {
            if (!float.IsFinite(strength) || strength <= 0.001f) { return; }
            if (AfflictionPrefab.Prefabs.TryGet(id, out AfflictionPrefab? prefab) && prefab != null)
            {
                list.Add(prefab.Instantiate(strength, source));
            }
        }
    }
}

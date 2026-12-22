using System;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // ---- Cybernetic Prosthetic Weapon Animation, Unified Behind-Hand/Additive/Dark-Core Rendering & VFX ----

        private readonly struct BladeRenderPass
        {
            public readonly bool IsBehindHand;
            public readonly bool DarkCoreOnly;
            public readonly float? DepthHalo, DepthBody, DepthEdge, DepthCore, DepthCoreInner, DepthFlare;
            public readonly float TrailOuterDepth, TrailDarkCoreDepth;

            public static readonly BladeRenderPass AdditiveForeground = new(false, false, null, null, null, null, null, null, 0.044f, 0.043f);
            public static readonly BladeRenderPass DarkCoreForeground = new(false, true, null, null, null, null, null, null, 0.044f, 0.043f);

            public static BladeRenderPass CreateBehindHand(float heldDepth, float minDepthExclusive)
            {
                const int n = 6;
                float dHalo = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 0, n, minDepthExclusive);
                float dCore = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 3, n, minDepthExclusive);
                return new(
                    true, false,
                    dHalo,
                    ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 1, n, minDepthExclusive),
                    ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 2, n, minDepthExclusive),
                    dCore,
                    ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 4, n, minDepthExclusive),
                    ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 5, n, minDepthExclusive),
                    dHalo, dCore);
            }

            private BladeRenderPass(
                bool isBehindHand, bool darkCoreOnly,
                float? dHalo, float? dBody, float? dEdge, float? dCore, float? dCoreInner, float? dFlare,
                float trailOuterDepth, float trailDarkCoreDepth)
            {
                IsBehindHand = isBehindHand; DarkCoreOnly = darkCoreOnly;
                DepthHalo = dHalo; DepthBody = dBody; DepthEdge = dEdge;
                DepthCore = dCore; DepthCoreInner = dCoreInner; DepthFlare = dFlare;
                TrailOuterDepth = trailOuterDepth; TrailDarkCoreDepth = trailDarkCoreDepth;
            }
        }

        /// <summary>
        /// Computes blade tip speed in character-relative space so standing still on a fast-cruising
        /// submarine yields 0 px/s (preventing false idle motion ribbons and ember bursts).
        /// </summary>
        internal static float ComputeRelativeBladeTipSpeedPxPerSec(
            Vector2 currTipWorld,
            Vector2 currCharPos,
            Vector2 prevTipRel,
            float dt)
        {
            if (!float.IsFinite(dt) || dt <= 1e-4f ||
                !float.IsFinite(currTipWorld.X) || !float.IsFinite(currTipWorld.Y) ||
                !float.IsFinite(currCharPos.X) || !float.IsFinite(currCharPos.Y) ||
                !float.IsFinite(prevTipRel.X) || !float.IsFinite(prevTipRel.Y))
            {
                return 0f;
            }

            Vector2 currTipRel = currTipWorld - currCharPos;
            float rawSpeed = Vector2.Distance(currTipRel, prevTipRel) / dt;
            return (float.IsFinite(rawSpeed) && rawSpeed <= 4000f) ? rawSpeed : 0f;
        }

        private void TickBladeAnimations(float dt)
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            double now = Timing.TotalTime;
            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                if (right != null && !right.Removed && !right.IsHidden && ProstheticWeaponManager.IsBladeWeapon(right))
                {
                    TickSingleBladeAnimation(c, right, isRightHand: true, dt, now);
                }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                if (left != null && !left.Removed && !left.IsHidden && !ReferenceEquals(left, right) &&
                    ProstheticWeaponManager.IsBladeWeapon(left))
                {
                    TickSingleBladeAnimation(c, left, isRightHand: false, dt, now);
                }
            }
        }

        private void TickSingleBladeAnimation(Character character, Item item, bool isRightHand, float dt, double now)
        {
            ushort id = item.ID;
            bool hadState = _bladeAnimStates.TryGetValue(id, out BladeAnimState st);
            bool isFreshDeploy = !hadState || (now - st.LastSeenTime) > 0.35;

            bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;

            ComputeEnergyBladeGeometry(
                character, item, isRightHand,
                out Vector2 fwdDraw, out Vector2 perpDraw,
                out Vector2 emitterPosDraw, out Vector2 bladeStartDraw,
                out Vector2 bladeTipDraw, out _);

            Vector2 hiltWorld = new Vector2(bladeStartDraw.X, -bladeStartDraw.Y);
            Vector2 tipWorld = new Vector2(bladeTipDraw.X, -bladeTipDraw.Y);
            Vector2 emitterWorld = new Vector2(emitterPosDraw.X, -emitterPosDraw.Y);
            Vector2 fwdWorld = new Vector2(fwdDraw.X, -fwdDraw.Y);
            Vector2 perpWorld = new Vector2(perpDraw.X, -perpDraw.Y);

            // Track character-relative tip speed so submarine cruising velocity never triggers fake swings
            Vector2 charPos = character.DrawPosition;
            Vector2 currTipRel = tipWorld - charPos;
            int curSubId = (character.Submarine != null && !character.Submarine.Removed) ? character.Submarine.ID : -1;
            if (!isFreshDeploy && st.HasPrevTip && dt > 1e-4f)
            {
                float rawDist = Vector2.Distance(currTipRel, st.PrevTipRel);
                float rawSpeed = ComputeRelativeBladeTipSpeedPxPerSec(tipWorld, charPos, st.PrevTipRel, dt);
                if (!float.IsFinite(rawDist) || (rawDist / dt) > 4000f || curSubId != st.TrailSubId)
                {
                    st.TrailCount = 0;
                }
                st.TipSpeedPxPerSec = MathHelper.Lerp(st.TipSpeedPxPerSec, rawSpeed, Math.Clamp(dt * 18f, 0f, 1f));
            }
            else
            {
                st.TipSpeedPxPerSec = 0f;
                st.TrailCount = 0;
            }
            st.PrevTipRel = currTipRel;
            st.HasPrevTip = true;
            st.TrailSubId = curSubId;

            // Age existing swing trail samples and prune expired tail samples
            if (st.TrailCount > 0)
            {
                for (int k = 0; k < st.TrailCount; k++)
                {
                    BladeTrailSample sample = st.Trail[k];
                    sample.Age += dt;
                    st.Trail[k] = sample;
                }
                while (st.TrailCount > 0 && st.Trail[st.TrailCount - 1].Age >= BladeTrailMaxAgeSec)
                {
                    st.TrailCount--;
                }
            }

            // Detect deploy / power-on / rod hot-swap ignition vs fuel-exhaustion sputter-collapse
            if (hasPower)
            {
                bool rodSwapped = st.WasPowered &&
                                  st.LastRodKind != ProstheticWeaponManager.FuelRodKind.None &&
                                  st.LastRodKind != profile.Kind;
                bool justIgnited = isFreshDeploy || !st.WasPowered || rodSwapped;

                if (justIgnited)
                {
                    st.IgnitionProgress = rodSwapped ? 0.12f : 0.02f;
                    st.CrackleSfxCooldown = 0.65f + (1f - Math.Clamp(profile.Instability, 0f, 1f)) * 1.4f;
                    st.EmberSpawnAccum = 0f;

                    float ignitePitch = Math.Clamp(0.95f + profile.Instability * 0.22f, 0.85f, 1.35f);
                    ShieldClientNet.Instance?.PlayShieldSound("EnergyBladeIgnite", emitterWorld, volumeScale: 1.0f, freqOverride: ignitePitch);

                    bool allowIgniteBurst = ShieldMath.ShouldSpawnIdleBladeEmbers(
                        isRightHand,
                        ShieldControlDispatcher.IsCharacterAiming(character),
                        isSwinging: false);
                    if (allowIgniteBurst)
                    {
                        int burstCount = 3 + (int)MathF.Round(profile.Instability * 4f);
                        for (int b = 0; b < burstCount; b++)
                        {
                            SpawnBladeEmber(emitterWorld, fwdWorld, perpWorld, in profile, isCollarVent: false, isSwingBurst: true);
                        }
                    }
                }

                st.IgnitionProgress = Math.Min(1f, st.IgnitionProgress + dt / BladeIgniteDurationSec);
                st.WasPowered = true;
                st.LastRodKind = profile.Kind;
                st.LastProfile = profile;
            }
            else
            {
                if (st.IgnitionProgress > 0f)
                {
                    st.IgnitionProgress = Math.Max(0f, st.IgnitionProgress - dt / BladeCollapseDurationSec);
                }
                st.WasPowered = false;
                st.LastRodKind = ProstheticWeaponManager.FuelRodKind.None;
            }

            ProstheticWeaponManager.FuelRodProfile activeProfile = hasPower ? profile : st.LastProfile;
            var melee = item.GetComponent<MeleeWeapon>();
            bool isSwinging = (melee != null && (melee.Hitting || melee.hitPos > 0.05f)) || st.TipSpeedPxPerSec > 220f;
            bool isAiming = ShieldControlDispatcher.IsCharacterAiming(character);
            var agitation = ProstheticWeaponManager.ComputeBladeAgitation(
                in activeProfile,
                hasPower ? condRatio : 0f,
                isAiming,
                isSwinging);

            float targetAgit = agitation.EffectiveInstability;
            float smoothRate = targetAgit >= st.AgitationSmoothed ? 16.0f : 4.5f;
            st.AgitationSmoothed = MathHelper.Lerp(st.AgitationSmoothed, targetAgit, Math.Clamp(dt * smoothRate, 0f, 1f));

            // Record live submarine-relative swing ribbon samples while swinging
            if (st.IgnitionProgress > 0.20f && (isSwinging || st.TipSpeedPxPerSec > 180f))
            {
                st.TrailSampleAccum += dt;
                if (st.TrailCount == 0 || st.TrailSampleAccum >= BladeTrailSampleIntervalSec)
                {
                    st.TrailSampleAccum = 0f;
                    float extFrac = EaseOutCubic(st.IgnitionProgress);
                    Vector2 extTipWorld = Vector2.Lerp(hiltWorld, tipWorld, extFrac);
                    Vector2 subOrigin = (character.Submarine != null && !character.Submarine.Removed)
                        ? character.Submarine.DrawPosition
                        : Vector2.Zero;

                    int maxIdx = Math.Min(st.TrailCount, BladeTrailSampleCount - 1);
                    for (int k = maxIdx; k > 0; k--)
                    {
                        st.Trail[k] = st.Trail[k - 1];
                    }
                    st.Trail[0] = new BladeTrailSample
                    {
                        HiltRel = hiltWorld - subOrigin,
                        TipRel = extTipWorld - subOrigin,
                        Age = 0f
                    };
                    if (st.TrailCount < BladeTrailSampleCount)
                    {
                        st.TrailCount++;
                    }
                }
            }

            // Instability-driven world-space spark/ember shedding + swing tip fling bursts
            if (hasPower && st.IgnitionProgress > 0.35f && agitation.SparkRatePerSec > 0f &&
                ShieldMath.ShouldSpawnIdleBladeEmbers(isRightHand, isAiming, isSwinging))
            {
                float rate = agitation.SparkRatePerSec * (isSwinging ? 1.55f : 1.0f);
                st.EmberSpawnAccum += rate * dt;
                int spawned = 0;
                float extFrac = EaseOutCubic(st.IgnitionProgress);
                Vector2 extTipWorld = Vector2.Lerp(hiltWorld, tipWorld, extFrac);

                while (st.EmberSpawnAccum >= 1f && spawned < 4)
                {
                    st.EmberSpawnAccum -= 1f;
                    spawned++;

                    uint rSeed = unchecked(++_cyberVfxSeedCounter * 747796405u + id * 2246822519u);
                    float u01 = 0.5f + 0.5f * HashSignedUnit(rSeed);
                    bool collarVent = agitation.CollarVentIntensity > 0.30f && u01 < 0.28f;
                    Vector2 spawnPos = collarVent
                        ? emitterWorld
                        : (isSwinging && u01 > 0.55f
                            ? extTipWorld
                            : Vector2.Lerp(hiltWorld, extTipWorld, 0.12f + 0.84f * u01));
                    SpawnBladeEmber(spawnPos, fwdWorld, perpWorld, in profile, collarVent, isSwinging);
                }

                if (st.EmberSpawnAccum > 4f)
                {
                    st.EmberSpawnAccum = 4f;
                }
            }

            // Subtle periodic one-shot electric crackle SFX (only for unstable rods / dying fuel: eff >= 0.45)
            if (hasPower && st.IgnitionProgress > 0.70f && agitation.EffectiveInstability >= 0.45f)
            {
                st.CrackleSfxCooldown -= dt;
                if (st.CrackleSfxCooldown <= 0f)
                {
                    float normUnstable = Math.Clamp((agitation.EffectiveInstability - 0.45f) / 1.05f, 0f, 1f);
                    float baseInterval = MathHelper.Lerp(3.5f, 0.9f, normUnstable);
                    float jitterMult = 0.75f + 0.50f * (0.5f + 0.5f * HashSignedUnit(unchecked(++_cyberVfxSeedCounter * 2654435761u)));
                    st.CrackleSfxCooldown = Math.Max(0.55f, baseInterval * jitterMult);

                    float volScale = Math.Clamp(0.65f + normUnstable * 0.45f, 0.55f, 1.15f);
                    float pitch = Math.Clamp(0.92f + agitation.EffectiveInstability * 0.16f, 0.88f, 1.28f);
                    ShieldClientNet.Instance?.PlayShieldSound("EnergyBladeCrackle", Vector2.Lerp(hiltWorld, tipWorld, 0.5f), volScale, freqOverride: pitch);
                }
            }

            st.LastSeenTime = now;
            _bladeAnimStates[id] = st;
        }

        private void SpawnBladeEmber(
            Vector2 spawnWorld,
            Vector2 fwdWorld,
            Vector2 perpWorld,
            in ProstheticWeaponManager.FuelRodProfile profile,
            bool isCollarVent,
            bool isSwingBurst)
        {
            if (!float.IsFinite(spawnWorld.X) || !float.IsFinite(spawnWorld.Y)) { return; }

            if (_bladeEmbers.Count >= MaxBladeEmbers)
            {
                _bladeEmbers.RemoveAt(0);
            }

            uint s0 = unchecked(++_cyberVfxSeedCounter * 747796405u + 2891336453u);
            float n1 = HashSignedUnit(s0);
            float n2 = HashSignedUnit(unchecked(s0 ^ 0xA511E9B3u));
            float n3 = 0.5f + 0.5f * HashSignedUnit(unchecked(s0 ^ 0x63D83595u));

            Vector2 vel;
            bool isStreak;
            float duration;
            float size;
            if (isCollarVent)
            {
                float side = n1 >= 0f ? 1f : -1f;
                Vector2 ventDir = Vector2.Normalize(-fwdWorld * 0.79f + perpWorld * (side * 0.62f));
                vel = ventDir * (75f + n3 * 70f) + perpWorld * (n2 * 18f);
                isStreak = true;
                duration = 0.18f + n3 * 0.14f;
                size = 2.4f + n3 * 1.4f;
            }
            else if (isSwingBurst)
            {
                vel = fwdWorld * (40f + n3 * 95f) + perpWorld * (n1 * (65f + profile.Instability * 55f));
                isStreak = profile.Instability >= 0.45f || n3 > 0.40f;
                duration = 0.20f + n3 * 0.18f;
                size = 2.4f + n3 * 1.8f;
            }
            else
            {
                float speedScale = 24f + profile.Instability * 68f;
                vel = fwdWorld * (n2 * speedScale * 0.45f) + perpWorld * (n1 * speedScale) + new Vector2(0f, 12f + n3 * 18f);
                isStreak = profile.Instability >= 0.68f && n3 > 0.35f;
                duration = 0.24f + n3 * (profile.Instability >= 0.70f ? 0.22f : 0.30f);
                size = 2.0f + n3 * (1.2f + profile.Instability * 1.4f);
            }

            Color emberCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
            Color emberCore = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.65f) : profile.CoreColor;

            _bladeEmbers.Add(new ActiveBladeEmber
            {
                WorldPos = spawnWorld + perpWorld * (n1 * 2.5f),
                VelocityWorld = vel,
                Color = emberCol,
                CoreColor = emberCore,
                Size = size,
                Age = 0f,
                Duration = duration,
                IsDarkCore = profile.IsDarkCore,
                IsStreak = isStreak
            });
        }

        private static float EaseOutCubic(float t)
        {
            float inv = 1f - Math.Clamp(t, 0f, 1f);
            return 1f - inv * inv * inv;
        }

        // ---- Behind-Arm (LeftHand) Entry Point (Inside Item.Draw BackToFront Pass) ----

        private void TryDrawBehindHandProstheticWeapon(
            SpriteBatch sb,
            Item item,
            bool editing,
            Color? overrideColor,
            float? highlightBlurDistance)
        {
            if (item.ParentInventory is not CharacterInventory charInv ||
                charInv.Owner is not Character owner ||
                owner.Removed || owner.IsDead || !owner.Enabled || !owner.IsHuman ||
                owner.InvisibleTimer > 0f)
            {
                return;
            }

            bool isBlade = ProstheticWeaponManager.IsBladeWeapon(item);
            bool isArc = !isBlade && ProstheticWeaponManager.IsArcEmitter(item);
            if (!isBlade && !isArc) { return; }

            bool isRightHand = ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.RightHand), item);
            bool isLeftHand = !isRightHand && ReferenceEquals(charInv.GetItemInLimbSlot(InvSlotType.LeftHand), item);
            if (!isLeftHand) { return; }

            bool hasCustomEffect = sb.GetCurrentEffect() != null;
            if (!ShieldMath.ShouldDrawBehindHandInItemDrawPostfix(
                    back: true,
                    editing: editing,
                    hasOverrideColor: overrideColor.HasValue,
                    hasHighlightBlur: highlightBlurDistance.HasValue,
                    hasCustomEffect: hasCustomEffect,
                    isRightHand: false))
            {
                return;
            }

            EnsureTexturesLoaded();

            float leftArmDepth = ShieldMath.DefaultHumanLeftArmDepth;
            float minForegroundDepth = ShieldMath.DefaultHumanLeftFootDepth;
            int leftArmWearableCount = 0;
            float depthOffset = 0f;

            if (owner.AnimController is { SimplePhysicsEnabled: false } anim)
            {
                depthOffset = anim.GetDepthOffset();
                var leftArm = anim.GetLimb(LimbType.LeftArm, excludeSevered: true);
                if (leftArm?.ActiveSprite != null)
                {
                    leftArmDepth = leftArm.ActiveSprite.Depth;
                    foreach (var w in leftArm.ActiveWearingItems)
                    {
                        if (w?.Sprite != null)
                        {
                            leftArmWearableCount++;
                        }
                    }
                }

                float deepestFront = 0f;
                var leftFoot = anim.GetLimb(LimbType.LeftFoot, excludeSevered: true);
                if (leftFoot?.ActiveSprite != null) { deepestFront = Math.Max(deepestFront, leftFoot.ActiveSprite.Depth); }
                var leftLeg = anim.GetLimb(LimbType.LeftLeg, excludeSevered: true);
                if (leftLeg?.ActiveSprite != null) { deepestFront = Math.Max(deepestFront, leftLeg.ActiveSprite.Depth); }
                var rightFoot = anim.GetLimb(LimbType.RightFoot, excludeSevered: true);
                if (rightFoot?.ActiveSprite != null) { deepestFront = Math.Max(deepestFront, rightFoot.ActiveSprite.Depth); }
                if (deepestFront > 0f && deepestFront < leftArmDepth)
                {
                    minForegroundDepth = deepestFront;
                }
            }

            float heldDepth = ShieldMath.ComputeBehindHandHeldDepth(leftArmDepth, leftArmWearableCount, depthOffset, minForegroundDepth);
            float minDepthExclusive = Math.Clamp(minForegroundDepth + depthOffset, 0f, heldDepth);
            double now = Timing.TotalTime;

            if (isBlade)
            {
                var pass = BladeRenderPass.CreateBehindHand(heldDepth, minDepthExclusive);
                Camera? cam = GameMain.GameScreen?.Cam;
                bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;
                if (hasPower)
                {
                    DrawEnergyBlade(sb, cam, owner, item, isRightHand: false, in profile, condRatio, isCollapsing: false, in pass, now);
                }
                else if (_bladeAnimStates.TryGetValue(item.ID, out var collapseState) &&
                         collapseState.IgnitionProgress > 0.01f &&
                         collapseState.LastProfile.IsPowered)
                {
                    DrawEnergyBlade(sb, cam, owner, item, isRightHand: false, in collapseState.LastProfile, 0f, isCollapsing: true, in pass, now);
                }
                return;
            }

            if (ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool arcPower, out var arcProfile, out float arcCondRatio) && arcPower)
            {
                const int layerCount = 3;
                float dOuter = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 0, layerCount, minDepthExclusive);
                float dInner = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 1, layerCount, minDepthExclusive);
                float dFlare = ShieldMath.ComputeBehindHandSubLayerDepth(heldDepth, 2, layerCount, minDepthExclusive);
                DrawArcEmitter(sb, owner, item, isRightHand: false, in arcProfile, arcCondRatio, isBehindHand: true, darkCoreOnly: false, dOuter, dInner, dFlare, now);
            }
        }

        private static bool HasAnyDeployedProstheticWeapon()
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return false; }

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                if (right != null && !right.Removed &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: true) &&
                    (ProstheticWeaponManager.IsBladeWeapon(right) || ProstheticWeaponManager.IsArcEmitter(right)))
                {
                    return true;
                }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                if (left != null && !left.Removed && !ReferenceEquals(left, right) &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: false) &&
                    (ProstheticWeaponManager.IsBladeWeapon(left) || ProstheticWeaponManager.IsArcEmitter(left)))
                {
                    return true;
                }
            }

            return false;
        }

        private bool DrawDeployedProstheticWeaponInHand(
            SpriteBatch sb,
            Camera cam,
            Character character,
            Item item,
            bool isRightHand,
            double now)
        {
            if (ProstheticWeaponManager.IsBladeWeapon(item))
            {
                bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;
                if (hasPower)
                {
                    DrawEnergyBlade(sb, cam, character, item, isRightHand, in profile, condRatio, isCollapsing: false, in BladeRenderPass.AdditiveForeground, now);
                    return profile.IsDarkCore;
                }

                // Render brief 0.14s sputter-collapse tail if fuel just ran dry
                if (_bladeAnimStates.TryGetValue(item.ID, out var collapseState) &&
                    collapseState.IgnitionProgress > 0.01f &&
                    collapseState.LastProfile.IsPowered)
                {
                    DrawEnergyBlade(sb, cam, character, item, isRightHand, in collapseState.LastProfile, 0f, isCollapsing: true, in BladeRenderPass.AdditiveForeground, now);
                    return collapseState.LastProfile.IsDarkCore;
                }
                return false;
            }

            if (ProstheticWeaponManager.IsArcEmitter(item))
            {
                if (ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool hasPower, out var profile, out float condRatio) && hasPower)
                {
                    DrawArcEmitter(sb, character, item, isRightHand, in profile, condRatio, isBehindHand: false, darkCoreOnly: false, null, null, null, now);
                    return profile.IsDarkCore;
                }
            }

            return false;
        }

        // ---- Shared Weapon Basis & Animated Blade Geometry ----

        private static void ResolveHeldWeaponDrawBasis(
            Character character,
            Item item,
            bool isRightHand,
            out Vector2 anchorDraw,
            out Vector2 fwdDraw,
            out Vector2 perpDraw)
        {
            if (item.body != null && item.body.Enabled)
            {
                anchorDraw = WorldToDraw(item.body.DrawPosition);
                ShieldMath.ComputeStraightBarrierBasis(item.body.DrawRotation, item.body.Dir, out Vector2 worldFwd, out Vector2 worldEdge);
                fwdDraw = new Vector2(worldFwd.X, -worldFwd.Y);
                perpDraw = new Vector2(worldEdge.X, -worldEdge.Y);
                return;
            }

            Vector2 fallbackWorld = character.DrawPosition;
            if (character.AnimController is { SimplePhysicsEnabled: false } anim)
            {
                var hand = anim.GetLimb(isRightHand ? LimbType.RightHand : LimbType.LeftHand, excludeSevered: true);
                if (hand != null && !hand.Removed && !hand.IsSevered && hand.body != null &&
                    float.IsFinite(hand.DrawPosition.X) && float.IsFinite(hand.DrawPosition.Y))
                {
                    fallbackWorld = hand.DrawPosition;
                }
            }

            Vector2 dirWorld = character.CursorWorldPosition - fallbackWorld;
            if (!float.IsFinite(dirWorld.X) || !float.IsFinite(dirWorld.Y) || dirWorld.LengthSquared() < 4f)
            {
                dirWorld = new Vector2(character.AnimController != null && character.AnimController.Dir < 0f ? -1f : 1f, 0f);
            }
            else
            {
                dirWorld.Normalize();
            }

            anchorDraw = WorldToDraw(fallbackWorld);
            fwdDraw = new Vector2(dirWorld.X, -dirWorld.Y);
            perpDraw = new Vector2(-fwdDraw.Y, fwdDraw.X);
        }

        private static void ComputeEnergyBladeGeometry(
            Character character,
            Item item,
            bool isRightHand,
            out Vector2 fwdDraw,
            out Vector2 perpDraw,
            out Vector2 emitterPos,
            out Vector2 bladeStart,
            out Vector2 bladeTip,
            out float halfThick)
        {
            ResolveHeldWeaponDrawBasis(character, item, isRightHand, out Vector2 anchorDraw, out fwdDraw, out perpDraw);

            float scale = float.IsFinite(item.Scale) ? Math.Max(0.1f, item.Scale) : 0.5f;
            float spriteW = item.Sprite != null && item.Sprite.size.X > 1f ? item.Sprite.size.X : 112f;
            float spriteH = item.Sprite != null && item.Sprite.size.Y > 1f ? item.Sprite.size.Y : 28f;
            float originX = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.X)) ? Math.Clamp(item.Sprite.Origin.X, 0f, spriteW) : spriteW * 0.5f;
            float originY = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.Y)) ? Math.Clamp(item.Sprite.Origin.Y, 0f, spriteH) : spriteH * 0.5f;

            float centerOffY = (originY - spriteH * 0.5f) * scale;
            Vector2 spineBase = anchorDraw + perpDraw * centerOffY;

            // Bare mechanical wrist hilt occupies x = 0..~37% of blade_weapon_extended;
            // plasma blade projects cleanly from collar (34%) to the 1:1 physics tip (+31..32 px).
            float emitterX = (spriteW * 0.34f - originX) * scale;
            float bladeStartX = (spriteW * 0.32f - originX) * scale;
            float bladeTipX = (spriteW * 1.07f - originX) * scale;
            float bladeLen = Math.Max(18f, bladeTipX - bladeStartX);
            halfThick = Math.Clamp(spriteH * scale * 0.30f, 3.0f, 6.8f);

            emitterPos = spineBase + fwdDraw * emitterX;
            bladeStart = spineBase + fwdDraw * bladeStartX;
            bladeTip = bladeStart + fwdDraw * bladeLen;
        }

        private static void ComputeArcEmitterGeometry(
            Character character,
            Item item,
            bool isRightHand,
            double now,
            out Vector2 muzzlePos,
            out Vector2 prongTop,
            out Vector2 sparkMid,
            out Vector2 prongBot)
        {
            ResolveHeldWeaponDrawBasis(character, item, isRightHand, out Vector2 anchorDraw, out Vector2 fwdDraw, out Vector2 perpDraw);

            float scale = float.IsFinite(item.Scale) ? Math.Max(0.1f, item.Scale) : 0.5f;
            float spriteW = item.Sprite != null && item.Sprite.size.X > 1f ? item.Sprite.size.X : 120f;
            float spriteH = item.Sprite != null && item.Sprite.size.Y > 1f ? item.Sprite.size.Y : 36f;
            float originX = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.X)) ? Math.Clamp(item.Sprite.Origin.X, 0f, spriteW) : spriteW * 0.5f;
            float originY = (item.Sprite != null && float.IsFinite(item.Sprite.Origin.Y)) ? Math.Clamp(item.Sprite.Origin.Y, 0f, spriteH) : spriteH * 0.5f;

            float centerOffY = (originY - spriteH * 0.5f) * scale;
            Vector2 spineBase = anchorDraw + perpDraw * centerOffY;

            float muzzleX = (spriteW * 0.94f - originX) * scale;
            float prongHalfSep = Math.Clamp(spriteH * scale * 0.28f, 3.2f, 7.5f);
            muzzlePos = spineBase + fwdDraw * muzzleX;
            prongTop = muzzlePos + perpDraw * prongHalfSep;
            prongBot = muzzlePos - perpDraw * prongHalfSep;

            uint crackleStep = (uint)(now * 22.0);
            float jitter = HashSignedUnit((uint)item.ID ^ (crackleStep * 2654435761u)) * 3.0f;
            sparkMid = muzzlePos + fwdDraw * (2.5f + MathF.Abs(jitter) * 0.6f) + perpDraw * (jitter * 0.5f);
        }

        private static float GetBladeProfileTaper(int vertIndex)
        {
            return vertIndex switch
            {
                0 => 0.56f,
                1 => 1.00f,
                2 => 0.96f,
                3 => 0.86f,
                4 => 0.72f,
                5 => 0.54f,
                6 => 0.32f,
                _ => 0.00f
            };
        }

        private void ResolveBladeAnimAndAgitation(
            Character character,
            Item item,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            bool isCollapsing,
            out BladeAnimState animState,
            out bool hasAnimState,
            out ProstheticWeaponManager.BladeAgitationState agitation,
            out float ignitionProgress,
            out bool isAiming,
            out bool isSwinging)
        {
            hasAnimState = _bladeAnimStates.TryGetValue(item.ID, out animState);
            ignitionProgress = hasAnimState ? Math.Clamp(animState.IgnitionProgress, 0f, 1f) : 1f;

            var melee = item.GetComponent<MeleeWeapon>();
            isSwinging = (melee != null && (melee.Hitting || melee.hitPos > 0.05f)) ||
                         (hasAnimState && animState.TipSpeedPxPerSec > 220f);
            isAiming = ShieldControlDispatcher.IsCharacterAiming(character);
            agitation = ProstheticWeaponManager.ComputeBladeAgitation(
                in profile,
                isCollapsing ? 0f : conditionRatio,
                isAiming,
                isSwinging);
        }

        internal static float ComputeBladeSputterScale(
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float ignitionProgress,
            bool isCollapsing,
            ushort itemId,
            double now)
        {
            float baseScale = 0.88f + 0.12f * (0.5f + 0.5f * MathF.Sin((float)(now * (agitation.WaveSpeedHz * 2.1f) + itemId * 0.37f)));
            float sputter = isCollapsing ? Math.Max(0.85f, agitation.SputterFactor) : agitation.SputterFactor;
            if (sputter > 0.02f)
            {
                uint dropStep = (uint)(now * (18.0 + agitation.EffectiveInstability * 14.0));
                float r = 0.5f + 0.5f * HashSignedUnit(unchecked(((uint)itemId * 2246822519u) ^ (dropStep * 2654435761u)));
                if (r < sputter * 0.32f)
                {
                    baseScale *= MathHelper.Lerp(1f, 0.32f, sputter);
                }
            }
            return Math.Clamp(baseScale * Math.Clamp(ignitionProgress * 1.4f, 0.15f, 1f), 0.10f, 1.15f);
        }

        private static void ComputeAnimatedBladePolyline(
            Vector2 bladeStart,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            float bladeLen,
            float ignitionProgress,
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float smoothedInstability,
            ushort itemId,
            double now,
            Span<Vector2> spinePts,
            Span<float> widthMod,
            Span<float> waveBright)
        {
            float eff = Math.Max(agitation.EffectiveInstability, smoothedInstability);
            float extFrac = EaseOutCubic(Math.Clamp(ignitionProgress, 0f, 1f));
            float crackleHz = 14f + Math.Clamp(eff, 0f, 1.5f) * 12f;
            uint animStep = (uint)(now * crackleHz);
            uint stepSalt = unchecked(((uint)itemId * 747796405u) ^ (animStep * 2654435761u));

            // High-instability plasma blades visibly surge in tip length
            float tipSurge = eff > 0.35f
                ? HashSignedUnit(unchecked(stepSalt ^ 0x9E3779B9u)) * MathF.Min(4.8f, (eff - 0.35f) * 4.2f)
                : 0f;
            float curLen = Math.Max(4f, bladeLen * extFrac + tipSurge * extFrac);

            float waveSpeed = agitation.WaveSpeedHz;
            float jitterAmp = agitation.JitterAmpPx * extFrac;

            for (int k = 0; k < BladePolylineVertCount; k++)
            {
                float frac = (float)k / BladePolylineSegments;
                float env = MathF.Sin(frac * MathHelper.Pi);

                // Dual-harmonic plasma pulse rolling from emitter collar -> tip
                float wave1 = 0.5f + 0.5f * MathF.Sin(frac * 9.5f - (float)(now * waveSpeed * MathHelper.TwoPi * 0.55));
                float wave2 = 0.5f + 0.5f * MathF.Sin(frac * 17.0f - (float)(now * waveSpeed * MathHelper.TwoPi * 0.92) + itemId * 0.7f);
                float combinedWave = wave1 * 0.70f + wave2 * 0.30f;

                Vector2 pt = bladeStart + fwdDraw * (curLen * frac);
                if (k > 0 && k < BladePolylineSegments)
                {
                    float smoothSnake = MathF.Sin(frac * 8.5f - (float)(now * waveSpeed * 3.8)) * jitterAmp * 0.24f * env;
                    float kinkLat = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 2246822519u))) * jitterAmp * 0.62f * env;
                    float kinkLon = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 3266489917u) ^ 0x517CC1B7u)) * jitterAmp * 0.14f * env;
                    pt += perpDraw * (smoothSnake + kinkLat) + fwdDraw * kinkLon;
                }
                else if (k == BladePolylineSegments)
                {
                    float tipWobble = HashSignedUnit(unchecked(stepSalt ^ 0x517CC1B7u)) * jitterAmp * 0.26f;
                    pt += perpDraw * tipWobble;
                }

                spinePts[k] = pt;
                widthMod[k] = Math.Clamp(1.0f + (combinedWave - 0.35f) * (0.20f + MathF.Min(0.45f, eff * 0.32f)), 0.72f, 1.55f);
                waveBright[k] = combinedWave;
            }
        }

        // ---- Unified Energy Blade & Arc Emitter Renderers (Behind-Hand + Additive + Dark-Core) ----

        private void DrawEnergyBlade(
            SpriteBatch sb,
            Camera? cam,
            Character character,
            Item item,
            bool isRightHand,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            bool isCollapsing,
            in BladeRenderPass pass,
            double now)
        {
            ComputeEnergyBladeGeometry(
                character, item, isRightHand,
                out Vector2 fwdDraw, out Vector2 perpDraw,
                out Vector2 emitterPos, out Vector2 bladeStart,
                out Vector2 bladeTip, out float halfThick);

            float bladeLen = Math.Max(18f, Vector2.Distance(bladeStart, bladeTip));
            ResolveBladeAnimAndAgitation(
                character, item, in profile, conditionRatio, isCollapsing,
                out BladeAnimState animState, out bool hasAnimState,
                out var agitation, out float ignitionProgress,
                out bool isAiming, out bool isSwinging);

            if (ignitionProgress <= 0.01f) { return; }

            float smoothedEff = hasAnimState ? animState.AgitationSmoothed : agitation.EffectiveInstability;
            float eff = Math.Max(agitation.EffectiveInstability, smoothedEff);
            float powerScale = ComputeBladeSputterScale(in agitation, ignitionProgress, isCollapsing, item.ID, now);

            Span<Vector2> spinePts = stackalloc Vector2[BladePolylineVertCount];
            Span<float> widthMod = stackalloc float[BladePolylineVertCount];
            Span<float> waveBright = stackalloc float[BladePolylineVertCount];
            ComputeAnimatedBladePolyline(
                bladeStart, fwdDraw, perpDraw, bladeLen, ignitionProgress,
                in agitation, smoothedEff, item.ID, now,
                spinePts, widthMod, waveBright);

            Vector2 liveTip = spinePts[BladePolylineSegments];
            bool isVolatile = profile.Kind == ProstheticWeaponManager.FuelRodKind.VolatileFulgurium;
            bool behind = pass.IsBehindHand;

            // 1. Live swing motion ribbon trail (always CW-wound for CullCounterClockwise + CullNone compatibility)
            if (hasAnimState && animState.TrailCount >= 1)
            {
                DrawBladeMotionTrail(
                    sb, character, in animState, bladeStart, liveTip, in profile, powerScale,
                    outerDepth: pass.TrailOuterDepth,
                    darkCoreDepth: pass.TrailDarkCoreDepth,
                    drawOuter: !pass.DarkCoreOnly,
                    drawDarkCore: profile.IsDarkCore && (behind || pass.DarkCoreOnly),
                    lineDepth: pass.DepthHalo,
                    isBehindHand: behind);
            }

            if (pass.DarkCoreOnly)
            {
                if (profile.IsDarkCore)
                {
                    DrawBladeDarkCoreSegments(sb, spinePts, widthMod, halfThick, in profile, powerScale, isBehindHand: false, outerCoreDepth: null, innerCoreDepth: null);
                }
                return;
            }

            if (profile.IsDarkCore)
            {
                Color smokyHaloCol = Color.Lerp(profile.EdgeColor, new Color(148, 164, 182, 255), 0.35f);
                Color rimCol = profile.EdgeColor;
                Color glintCol = Color.Lerp(profile.EdgeColor, Color.White, 0.58f);

                for (int k = 0; k < BladePolylineSegments; k++)
                {
                    float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                    float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                    float bWave = (waveBright[k] + waveBright[k + 1]) * 0.5f;
                    float segHalf = Math.Max(0.8f, halfThick * taperMid * wScale);

                    Color haloCol = WithAdditiveAlpha(smokyHaloCol, ((behind ? 0.38f : 0.34f) + 0.14f * bWave) * powerScale);
                    DrawLineOptDepth(sb, spinePts[k], spinePts[k + 1], haloCol, segHalf * 2.45f, pass.DepthHalo);

                    float off0 = halfThick * GetBladeProfileTaper(k) * widthMod[k] * 1.02f;
                    float off1 = halfThick * GetBladeProfileTaper(k + 1) * widthMod[k + 1] * 1.02f;
                    Vector2 up0 = spinePts[k] + perpDraw * off0;
                    Vector2 up1 = spinePts[k + 1] + perpDraw * off1;
                    Vector2 lo0 = spinePts[k] - perpDraw * off0;
                    Vector2 lo1 = spinePts[k + 1] - perpDraw * off1;

                    float edgeThick = MathHelper.Lerp(behind ? 1.95f : 1.90f, behind ? 1.20f : 1.15f, (float)k / BladePolylineSegments);
                    Color edgeOuter = WithAdditiveAlpha(rimCol, ((behind ? 0.90f : 0.86f) + (behind ? 0.08f : 0.12f) * bWave) * powerScale);
                    Color edgeInner = WithAdditiveAlpha(glintCol, ((behind ? 0.72f : 0.60f) + (behind ? 0.22f : 0.24f) * bWave) * powerScale);
                    DrawLineOptDepth(sb, up0, up1, edgeOuter, edgeThick, pass.DepthBody);
                    DrawLineOptDepth(sb, lo0, lo1, edgeOuter, edgeThick, pass.DepthBody);
                    DrawLineOptDepth(sb, up0, up1, edgeInner, edgeThick * 0.50f, pass.DepthEdge);
                    DrawLineOptDepth(sb, lo0, lo1, edgeInner, edgeThick * 0.50f, pass.DepthEdge);
                }

                if (behind)
                {
                    DrawBladeDarkCoreSegments(sb, spinePts, widthMod, halfThick, in profile, powerScale, isBehindHand: true, pass.DepthCore, pass.DepthCoreInner);
                }

                if (agitation.TendrilChance > 0.05f && ignitionProgress > 0.45f)
                {
                    DrawBladeEdgeTendrils(sb, spinePts, widthMod, fwdDraw, perpDraw, halfThick, rimCol, glintCol, in agitation, eff, powerScale, item.ID, now, pass.DepthBody, pass.DepthEdge, behind);
                }
                if (agitation.CollarVentIntensity > 0.05f)
                {
                    DrawBladeCollarVents(sb, emitterPos, fwdDraw, perpDraw, rimCol, glintCol, agitation.CollarVentIntensity, powerScale, item.ID, now, pass.DepthBody, pass.DepthEdge, behind);
                }
                DrawBladeEndFlares(sb, emitterPos, liveTip, rimCol, glintCol, ignitionProgress, isCollapsing, isVolatile, eff, powerScale, waveBright[BladePolylineSegments], item.ID, now, pass.DepthFlare, behind);
                return;
            }

            Color outerCol = profile.PrimaryColor;
            Color edgeTint = profile.EdgeColor;
            Color coreCol = profile.CoreColor;

            // 2. Multi-segment animated plasma body, beveled edges, and rolling hot spine
            for (int k = 0; k < BladePolylineSegments; k++)
            {
                float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                float bWave = (waveBright[k] + waveBright[k + 1]) * 0.5f;
                float segHalf = Math.Max(0.8f, halfThick * taperMid * wScale);

                float haloBase = isVolatile ? (behind ? 0.36f : 0.34f) : (behind ? 0.30f : 0.28f);
                Color haloCol = WithAdditiveAlpha(outerCol, (haloBase + 0.12f * bWave) * powerScale);
                DrawLineOptDepth(sb, spinePts[k], spinePts[k + 1], haloCol, segHalf * 2.25f, pass.DepthHalo);

                Color bodyTint = Color.Lerp(outerCol, edgeTint, (behind ? 0.40f : 0.38f) + 0.35f * bWave);
                Color bodyCol = WithAdditiveAlpha(bodyTint, ((behind ? 0.78f : 0.56f) + (behind ? 0.14f : 0.20f) * bWave) * powerScale);
                DrawLineOptDepth(sb, spinePts[k], spinePts[k + 1], bodyCol, segHalf * (behind ? 1.16f : 1.12f), pass.DepthBody);

                float off0 = halfThick * GetBladeProfileTaper(k) * widthMod[k] * 0.90f;
                float off1 = halfThick * GetBladeProfileTaper(k + 1) * widthMod[k + 1] * 0.90f;
                Vector2 up0 = spinePts[k] + perpDraw * off0;
                Vector2 up1 = spinePts[k + 1] + perpDraw * off1;
                Vector2 lo0 = spinePts[k] - perpDraw * off0;
                Vector2 lo1 = spinePts[k + 1] - perpDraw * off1;
                Color edgeCol = WithAdditiveAlpha(edgeTint, ((behind ? 0.76f : 0.50f) + (behind ? 0.18f : 0.26f) * bWave) * powerScale);
                float bevelThick = MathHelper.Lerp(behind ? 1.35f : 1.30f, behind ? 0.90f : 0.85f, (float)k / BladePolylineSegments);
                DrawLineOptDepth(sb, up0, up1, edgeCol, bevelThick, pass.DepthEdge);
                DrawLineOptDepth(sb, lo0, lo1, edgeCol, bevelThick, pass.DepthEdge);

                Color spineCol = WithAdditiveAlpha(coreCol, ((behind ? 0.90f : 0.82f) + (behind ? 0.08f : 0.16f) * bWave) * powerScale);
                float spineThick = Math.Max(behind ? 0.90f : 0.85f, segHalf * ((behind ? 0.48f : 0.42f) + 0.18f * bWave));
                DrawLineOptDepth(sb, spinePts[k], spinePts[k + 1], spineCol, spineThick, pass.DepthCore);

                if (behind)
                {
                    Color hotCol = WithAdditiveAlpha(Color.White, (0.70f + 0.22f * bWave) * powerScale);
                    DrawLineOptDepth(sb, spinePts[k], spinePts[k + 1], hotCol, Math.Max(0.65f, spineThick * 0.45f), pass.DepthCoreInner);
                }
            }

            if (agitation.TendrilChance > 0.05f && ignitionProgress > 0.45f)
            {
                DrawBladeEdgeTendrils(sb, spinePts, widthMod, fwdDraw, perpDraw, halfThick, outerCol, coreCol, in agitation, eff, powerScale, item.ID, now, pass.DepthEdge, pass.DepthCore, behind);
            }
            if (agitation.CollarVentIntensity > 0.05f)
            {
                DrawBladeCollarVents(sb, emitterPos, fwdDraw, perpDraw, outerCol, coreCol, agitation.CollarVentIntensity, powerScale, item.ID, now, pass.DepthEdge, pass.DepthCore, behind);
            }
            DrawBladeEndFlares(sb, emitterPos, liveTip, outerCol, coreCol, ignitionProgress, isCollapsing, isVolatile, eff, powerScale, waveBright[BladePolylineSegments], item.ID, now, pass.DepthFlare, behind);

            // Subtle emitter collar heat-distortion shimmer on overcharged Volatile Fulgurium swings/aim (aligned across both hands)
            if (cam != null && isVolatile && eff >= 1.10f && ignitionProgress > 0.65f && (isAiming || isSwinging))
            {
                Vector2 emitterWorld = new Vector2(emitterPos.X, -emitterPos.Y);
                float shimmerPulse = 0.6f + 0.4f * MathF.Sin((float)(now * 26.0 + item.ID));
                SubmitPositionalDistortion(cam, emitterWorld, 0.014f * shimmerPulse * Math.Min(1.4f, eff), 44f);
            }
        }

        private static void DrawBladeDarkCoreSegments(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<float> widthMod,
            float halfThick,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float powerScale,
            bool isBehindHand,
            float? outerCoreDepth,
            float? innerCoreDepth)
        {
            Color charcoalBase = profile.PrimaryColor;
            Color obsidianBase = profile.CoreColor;
            float minHalf = isBehindHand ? 0.8f : 0.6f;
            float outerAlpha = (isBehindHand ? 0.92f : 0.90f) * powerScale;
            float innerAlpha = (isBehindHand ? 0.98f : 0.97f) * powerScale;

            for (int k = 0; k < BladePolylineSegments; k++)
            {
                float taperMid = (GetBladeProfileTaper(k) + GetBladeProfileTaper(k + 1)) * 0.5f;
                float wScale = (widthMod[k] + widthMod[k + 1]) * 0.5f;
                float segHalf = Math.Max(minHalf, halfThick * taperMid * wScale);

                Vector2 p0 = k == 0 ? Vector2.Lerp(spinePts[0], spinePts[1], 0.14f) : spinePts[k];
                Vector2 p1 = k == BladePolylineSegments - 1 ? Vector2.Lerp(spinePts[k], spinePts[k + 1], 0.86f) : spinePts[k + 1];

                DrawLineOptDepth(sb, p0, p1, WithAdditiveAlpha(charcoalBase, outerAlpha), segHalf * 1.24f, outerCoreDepth);
                DrawLineOptDepth(sb, p0, p1, WithAdditiveAlpha(obsidianBase, innerAlpha), segHalf * 0.82f, innerCoreDepth);
            }
        }

        private void DrawBladeEndFlares(
            SpriteBatch sb,
            Vector2 emitterPos,
            Vector2 liveTip,
            Color outerCol,
            Color coreCol,
            float ignitionProgress,
            bool isCollapsing,
            bool isVolatile,
            float eff,
            float powerScale,
            float tipWaveBright,
            ushort itemId,
            double now,
            float? flareDepth,
            bool isBehindHand)
        {
            if (_uiAtlasTexture is not { IsDisposed: false } atlasTex) { return; }

            float dEmitter = flareDepth ?? 0.041f;
            float dTip = flareDepth ?? 0.040f;
            float dFlash = flareDepth ?? 0.038f;
            float dRing = flareDepth ?? 0.039f;

            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * (7.5 + eff * 6.0) + itemId * 0.37));
            float emitterScale = (0.16f + 0.03f * pulse + eff * 0.035f) * (isVolatile ? 1.15f : 1.0f);
            Color emitterGlow = WithAdditiveAlpha(Color.Lerp(outerCol, Color.White, isBehindHand ? 0.45f : 0.40f), Math.Clamp((isBehindHand ? 0.82f : 0.84f) * powerScale, 0f, 1f));
            sb.Draw(atlasTex, emitterPos, RectGlowFlare, emitterGlow, (float)(now * 1.4), AtlasFxOrigin, emitterScale, SpriteEffects.None, dEmitter);

            float tipScale = (0.095f + 0.025f * tipWaveBright + eff * 0.025f) * (isVolatile ? 1.18f : 1.0f);
            Color tipGlow = WithAdditiveAlpha(coreCol, Math.Clamp(((isBehindHand ? 0.70f : 0.68f) + (isBehindHand ? 0.22f : 0.24f) * tipWaveBright) * powerScale, 0f, 1f));
            sb.Draw(atlasTex, liveTip, RectGlowFlare, tipGlow, -(float)(now * 1.8), AtlasFxOrigin, tipScale, SpriteEffects.None, dTip);

            if (!isCollapsing && ignitionProgress > 0.02f && ignitionProgress < 0.94f)
            {
                float flashAlpha = (1f - ignitionProgress) * (isBehindHand ? 0.88f : 0.92f);
                float flashScale = 0.26f + (1f - ignitionProgress) * 0.22f;
                sb.Draw(atlasTex, liveTip, RectGlowFlare, WithAdditiveAlpha(coreCol, flashAlpha), ignitionProgress * 2.4f, AtlasFxOrigin, flashScale, SpriteEffects.None, dFlash);

                float ringRadius = MathHelper.Lerp(8f, 34f, ignitionProgress);
                sb.Draw(atlasTex, emitterPos, RectHitRipple, WithAdditiveAlpha(outerCol, flashAlpha * (isBehindHand ? 0.70f : 0.72f)), ignitionProgress * 1.8f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, dRing);
            }
        }

        private static void DrawBladeEdgeTendrils(
            SpriteBatch sb,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<float> widthMod,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            float halfThick,
            Color outerCol,
            Color coreCol,
            in ProstheticWeaponManager.BladeAgitationState agitation,
            float eff,
            float powerScale,
            ushort itemId,
            double now,
            float? outerDepth,
            float? coreDepth,
            bool isBehindHand)
        {
            int maxTendrils = eff >= 0.90f ? 3 : (eff >= 0.52f ? 2 : 1);
            uint tendrilStep = (uint)(now * (18.0 + eff * 14.0));
            Span<Vector2> pts = stackalloc Vector2[4];

            Color oCol = WithAdditiveAlpha(outerCol, (isBehindHand ? 0.78f : 0.72f) * powerScale);
            Color cCol = WithAdditiveAlpha(coreCol, (isBehindHand ? 0.94f : 0.92f) * powerScale);
            float coreThick = isBehindHand ? 0.80f : 0.78f;

            for (int tIdx = 0; tIdx < maxTendrils; tIdx++)
            {
                uint seed = unchecked(((uint)itemId * 747796405u) ^ (tendrilStep * 2654435761u) ^ ((uint)(tIdx + 1) * 2246822519u));
                float gate = 0.5f + 0.5f * HashSignedUnit(seed);
                if (gate > agitation.TendrilChance) { continue; }

                int segA = 1 + (int)((seed >> 8) % (BladePolylineSegments - 2));
                int segB = Math.Min(BladePolylineSegments, segA + 1 + (int)((seed >> 12) & 1u));
                float side = ((seed & 1u) == 0u) ? 1f : -1f;
                float reach = (4.5f + eff * 7.5f) * (0.65f + 0.35f * (0.5f + 0.5f * HashSignedUnit(unchecked(seed ^ 0x517CC1B7u))));

                float offA = halfThick * GetBladeProfileTaper(segA) * widthMod[segA] * 0.92f;
                float offB = halfThick * GetBladeProfileTaper(segB) * widthMod[segB] * 0.92f;
                Vector2 p0 = spinePts[segA] + perpDraw * (side * offA);
                Vector2 p3 = ((seed & 2u) == 0u)
                    ? (spinePts[segB] + perpDraw * (side * offB))
                    : (Vector2.Lerp(spinePts[segA], spinePts[segB], 0.85f) + perpDraw * (side * (offA + reach * 1.15f)) + fwdDraw * 4f);

                float j1 = HashSignedUnit(unchecked(seed ^ 0xA511E9B3u));
                float j2 = HashSignedUnit(unchecked(seed ^ 0x63D83595u));
                pts[0] = p0;
                pts[1] = Vector2.Lerp(p0, p3, 0.35f) + perpDraw * (side * (reach * (0.65f + 0.35f * MathF.Abs(j1)))) + fwdDraw * (j2 * 3.5f);
                pts[2] = Vector2.Lerp(p0, p3, 0.70f) + perpDraw * (side * (reach * (0.50f + 0.45f * MathF.Abs(j2)))) - fwdDraw * (j1 * 3.0f);
                pts[3] = p3;

                for (int k = 0; k < 3; k++)
                {
                    DrawLineOptDepth(sb, pts[k], pts[k + 1], oCol, 1.75f, outerDepth);
                    DrawLineOptDepth(sb, pts[k], pts[k + 1], cCol, coreThick, coreDepth);
                }
            }
        }

        private static void DrawBladeCollarVents(
            SpriteBatch sb,
            Vector2 emitterPos,
            Vector2 fwdDraw,
            Vector2 perpDraw,
            Color outerCol,
            Color coreCol,
            float ventIntensity,
            float powerScale,
            ushort itemId,
            double now,
            float? outerDepth,
            float? coreDepth,
            bool isBehindHand)
        {
            // Twin angled rearward plasma exhaust plumes (±38° from -fwdDraw) at the emitter collar
            const float cos38 = 0.78801f;
            const float sin38 = 0.61566f;
            uint ventStep = (uint)(now * 28.0);

            Color halo = WithAdditiveAlpha(outerCol, (isBehindHand ? 0.54f : 0.48f) * ventIntensity * powerScale);
            Color core = WithAdditiveAlpha(coreCol, (isBehindHand ? 0.90f : 0.86f) * ventIntensity * powerScale);
            float rootHaloThick = 3.8f * (0.7f + 0.3f * ventIntensity);

            for (int side = -1; side <= 1; side += 2)
            {
                uint seed = unchecked(((uint)itemId * 2246822519u) ^ (ventStep * 2654435761u) ^ (side > 0 ? 0x13579BDFu : 0x2468ACE0u));
                float flicker = 0.68f + 0.32f * (0.5f + 0.5f * HashSignedUnit(seed));
                float jetLen = (6.5f + 13.5f * ventIntensity) * flicker;

                Vector2 ventDir = -fwdDraw * cos38 + perpDraw * (side * sin38);
                Vector2 root = emitterPos + perpDraw * (side * 2.2f);
                Vector2 mid = root + ventDir * (jetLen * 0.55f);
                Vector2 tip = root + ventDir * jetLen;

                DrawLineOptDepth(sb, root, mid, halo, rootHaloThick, outerDepth);
                DrawLineOptDepth(sb, mid, tip, halo, 1.8f, outerDepth);
                DrawLineOptDepth(sb, root, mid, core, 1.55f, coreDepth);
                DrawLineOptDepth(sb, mid, tip, core, 0.75f, coreDepth);
            }
        }

        private void DrawBladeMotionTrail(
            SpriteBatch sb,
            Character character,
            in BladeAnimState animState,
            Vector2 liveHiltDraw,
            Vector2 liveTipDraw,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float powerScale,
            float outerDepth,
            float darkCoreDepth,
            bool drawOuter,
            bool drawDarkCore,
            float? lineDepth,
            bool isBehindHand)
        {
            if (GUI.WhiteTexture == null) { return; }

            int curSubId = (character.Submarine != null && !character.Submarine.Removed) ? character.Submarine.ID : -1;
            if (curSubId != animState.TrailSubId) { return; }
            Vector2 subOrigin = curSubId >= 0 ? character.Submarine!.DrawPosition : Vector2.Zero;

            Span<Vector2> hilts = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<Vector2> tips = stackalloc Vector2[BladeTrailSampleCount + 1];
            Span<float> ages = stackalloc float[BladeTrailSampleCount + 1];
            hilts[0] = liveHiltDraw;
            tips[0] = liveTipDraw;
            ages[0] = 0f;
            int count = 1;

            for (int k = 0; k < animState.TrailCount; k++)
            {
                BladeTrailSample s = animState.Trail[k];
                Vector2 hDraw = WorldToDraw(s.HiltRel + subOrigin);
                Vector2 tDraw = WorldToDraw(s.TipRel + subOrigin);
                if (Vector2.DistanceSquared(tDraw, tips[count - 1]) < 2.25f) { continue; }
                hilts[count] = hDraw;
                tips[count] = tDraw;
                ages[count] = s.Age;
                count++;
            }

            if (count < 2) { return; }

            int quadCount = Math.Min(count - 1, MaxMeshQuads);

            if (drawOuter)
            {
                Color ribbonCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
                Color tipEdgeCol = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.55f) : profile.EdgeColor;
                float tipAlphaBase = profile.IsDarkCore ? 0.52f : (isBehindHand ? 0.46f : 0.44f);
                float hiltAlphaBase = isBehindHand ? 0.12f : 0.10f;
                float leadAlphaBase = isBehindHand ? 0.80f : 0.78f;

                for (int k = 0; k < quadCount; k++)
                {
                    float t0 = Math.Clamp(ages[k] / BladeTrailMaxAgeSec, 0f, 1f);
                    float t1 = Math.Clamp(ages[k + 1] / BladeTrailMaxAgeSec, 0f, 1f);
                    float fade0 = (1f - t0) * (1f - t0) * powerScale;
                    float fade1 = (1f - t1) * (1f - t1) * powerScale;

                    EmitCwTrailQuad(
                        k,
                        tips[k], tips[k + 1], hilts[k], hilts[k + 1],
                        WithAdditiveAlpha(ribbonCol, tipAlphaBase * fade0),
                        WithAdditiveAlpha(ribbonCol, tipAlphaBase * fade1),
                        WithAdditiveAlpha(ribbonCol, hiltAlphaBase * fade0),
                        WithAdditiveAlpha(ribbonCol, hiltAlphaBase * fade1));

                    DrawLineOptDepth(sb, tips[k], tips[k + 1], WithAdditiveAlpha(tipEdgeCol, leadAlphaBase * fade0), MathHelper.Lerp(2.3f, 0.7f, t0), lineDepth);
                }

                sb.Draw(GUI.WhiteTexture, _meshVerts, outerDepth, quadCount);
            }

            if (drawDarkCore)
            {
                for (int k = 0; k < quadCount; k++)
                {
                    float t0 = Math.Clamp(ages[k] / BladeTrailMaxAgeSec, 0f, 1f);
                    float t1 = Math.Clamp(ages[k + 1] / BladeTrailMaxAgeSec, 0f, 1f);
                    float fade0 = (1f - t0) * (1f - t0) * powerScale;
                    float fade1 = (1f - t1) * (1f - t1) * powerScale;

                    EmitCwTrailQuad(
                        k,
                        Vector2.Lerp(hilts[k], tips[k], 0.94f),
                        Vector2.Lerp(hilts[k + 1], tips[k + 1], 0.94f),
                        Vector2.Lerp(hilts[k], tips[k], 0.12f),
                        Vector2.Lerp(hilts[k + 1], tips[k + 1], 0.12f),
                        WithAdditiveAlpha(profile.CoreColor, 0.84f * fade0),
                        WithAdditiveAlpha(profile.CoreColor, 0.84f * fade1),
                        WithAdditiveAlpha(profile.PrimaryColor, 0.34f * fade0),
                        WithAdditiveAlpha(profile.PrimaryColor, 0.34f * fade1));
                }

                sb.Draw(GUI.WhiteTexture, _meshVerts, darkCoreDepth, quadCount);
            }
        }

        private void EmitCwTrailQuad(
            int quadIdx,
            Vector2 v0,
            Vector2 v1,
            Vector2 v2,
            Vector2 v3,
            Color c0,
            Color c1,
            Color c2,
            Color c3)
        {
            // Enforce CW 2D winding so CullCounterClockwise batches (BackToFront & restored NonPremultiplied)
            // never backface-cull clockwise or counter-clockwise swings.
            float cross = (v1.X - v0.X) * (v2.Y - v0.Y) - (v1.Y - v0.Y) * (v2.X - v0.X);
            if (cross < 0f)
            {
                (v0, v1) = (v1, v0);
                (v2, v3) = (v3, v2);
                (c0, c1) = (c1, c0);
                (c2, c3) = (c3, c2);
            }

            int q = quadIdx * 4;
            _meshVerts[q + 0] = MakeVert(v0, c0, 0.5f, 0.5f);
            _meshVerts[q + 1] = MakeVert(v1, c1, 0.5f, 0.5f);
            _meshVerts[q + 2] = MakeVert(v2, c2, 0.5f, 0.5f);
            _meshVerts[q + 3] = MakeVert(v3, c3, 0.5f, 0.5f);
        }

        private void DrawArcEmitter(
            SpriteBatch sb,
            Character character,
            Item item,
            bool isRightHand,
            in ProstheticWeaponManager.FuelRodProfile profile,
            float conditionRatio,
            bool isBehindHand,
            bool darkCoreOnly,
            float? dOuter,
            float? dInner,
            float? dFlare,
            double now)
        {
            ComputeArcEmitterGeometry(character, item, isRightHand, now, out Vector2 muzzlePos, out Vector2 prongTop, out Vector2 sparkMid, out Vector2 prongBot);

            float pulse = 0.5f + 0.5f * MathF.Sin((float)(now * 9.0 + item.ID * 0.53));
            float powerScale = conditionRatio < 0.15f
                ? (0.45f + 0.55f * (0.5f + 0.5f * MathF.Sin((float)(now * 26.0))))
                : (darkCoreOnly ? 1.0f : (0.80f + 0.20f * pulse));

            if (!darkCoreOnly)
            {
                Color outerCol = profile.IsDarkCore ? profile.EdgeColor : profile.PrimaryColor;
                Color coreCol = profile.IsDarkCore ? Color.Lerp(profile.EdgeColor, Color.White, 0.65f) : profile.CoreColor;

                float outerAlpha = profile.IsDarkCore
                    ? (isBehindHand ? 0.90f : 0.88f)
                    : (isBehindHand ? 0.78f : 0.62f);
                float outerThick = profile.IsDarkCore ? 2.2f : (isBehindHand ? 1.8f : 1.7f);
                DrawLineOptDepth(sb, prongTop, sparkMid, WithAdditiveAlpha(outerCol, outerAlpha * powerScale), outerThick, dOuter);
                DrawLineOptDepth(sb, sparkMid, prongBot, WithAdditiveAlpha(outerCol, outerAlpha * powerScale), outerThick, dOuter);

                if (!profile.IsDarkCore)
                {
                    float coreAlpha = isBehindHand ? 0.92f : 0.86f;
                    float coreThick = isBehindHand ? 0.90f : 0.85f;
                    DrawLineOptDepth(sb, prongTop, sparkMid, WithAdditiveAlpha(coreCol, coreAlpha * powerScale), coreThick, dInner);
                    DrawLineOptDepth(sb, sparkMid, prongBot, WithAdditiveAlpha(coreCol, coreAlpha * powerScale), coreThick, dInner);
                }
                else if (!isBehindHand)
                {
                    DrawLineOptDepth(sb, prongTop, sparkMid, WithAdditiveAlpha(coreCol, 0.86f * powerScale), 0.85f, dInner);
                    DrawLineOptDepth(sb, sparkMid, prongBot, WithAdditiveAlpha(coreCol, 0.86f * powerScale), 0.85f, dInner);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float glowScale = (0.14f + 0.03f * pulse) * (profile.IsFulgurium ? 1.14f : 1.0f);
                    float flareAlpha = (profile.IsDarkCore ? 0.78f : (isBehindHand ? 0.72f : 0.70f)) * powerScale;
                    sb.Draw(atlasTex, muzzlePos, RectGlowFlare, WithAdditiveAlpha(outerCol, flareAlpha), 0f, AtlasFxOrigin, glowScale, SpriteEffects.None, dFlare ?? 0.041f);
                }
            }

            if (profile.IsDarkCore && (isBehindHand || darkCoreOnly))
            {
                Color obsidianCol = WithAdditiveAlpha(profile.CoreColor, (isBehindHand ? 0.96f : 0.94f) * powerScale);
                DrawLineOptDepth(sb, prongTop, sparkMid, obsidianCol, 1.25f, dInner);
                DrawLineOptDepth(sb, sparkMid, prongBot, obsidianCol, 1.25f, dInner);
                DrawLineOptDepth(sb, muzzlePos - new Vector2(1.5f, 0f), muzzlePos + new Vector2(1.5f, 0f), WithAdditiveAlpha(profile.PrimaryColor, (isBehindHand ? 0.90f : 0.88f) * powerScale), 3.0f, dInner);
            }
        }

        private bool DrawBladeEmbers(SpriteBatch sb, Camera cam)
        {
            if (_bladeEmbers.Count == 0) { return false; }

            bool hasDarkCore = false;
            Rectangle worldView = cam.WorldView;
            Texture2D? atlasTex = _uiAtlasTexture is { IsDisposed: false } t ? t : null;

            for (int i = 0; i < _bladeEmbers.Count; i++)
            {
                var e = _bladeEmbers[i];
                if (e.IsDarkCore) { hasDarkCore = true; }
                if (!IsBoundsNearWorldView(e.WorldPos, 32f, 32f, worldView)) { continue; }

                float norm = Math.Clamp(e.Age / Math.Max(0.01f, e.Duration), 0f, 1f);
                float alpha = (1f - norm) * (1f - norm * 0.45f);
                if (alpha <= 0.01f) { continue; }

                Vector2 posDraw = WorldToDraw(e.WorldPos);
                if (e.IsStreak)
                {
                    Vector2 velDraw = new Vector2(e.VelocityWorld.X, -e.VelocityWorld.Y);
                    float speed = velDraw.Length();
                    Vector2 dir = speed > 1e-3f ? (velDraw / speed) : Vector2.UnitY;
                    float streakLen = Math.Clamp(speed * 0.045f, 3.5f, 14f) * (1f - norm * 0.4f);
                    Vector2 tail = posDraw - dir * streakLen;
                    ShapeExtensions.DrawLine(sb, tail, posDraw, WithAdditiveAlpha(e.Color, alpha * 0.85f), e.Size * 0.72f);
                    ShapeExtensions.DrawLine(sb, Vector2.Lerp(tail, posDraw, 0.45f), posDraw, WithAdditiveAlpha(e.CoreColor, alpha * 0.96f), Math.Max(0.75f, e.Size * 0.36f));
                }
                else if (atlasTex != null)
                {
                    float flareScale = (e.Size * (1f - norm * 0.35f)) / 42f;
                    sb.Draw(atlasTex, posDraw, RectGlowFlare, WithAdditiveAlpha(e.Color, alpha * 0.90f), norm * 1.5f, AtlasFxOrigin, flareScale, SpriteEffects.None, 0.036f);
                    sb.Draw(atlasTex, posDraw, RectGlowFlare, WithAdditiveAlpha(e.CoreColor, alpha * 0.85f), 0f, AtlasFxOrigin, flareScale * 0.52f, SpriteEffects.None, 0.035f);
                }
                else
                {
                    float r = e.Size * (1f - norm * 0.35f);
                    ShapeExtensions.DrawLine(sb, posDraw - new Vector2(r, 0f), posDraw + new Vector2(r, 0f), WithAdditiveAlpha(e.CoreColor, alpha), r);
                }
            }

            return hasDarkCore;
        }

        private void DrawBladeDarkCoreEmbers(SpriteBatch sb, Rectangle worldView)
        {
            if (_bladeEmbers.Count == 0) { return; }

            Color obsidianCol = new Color(11, 14, 18, 255);
            for (int i = 0; i < _bladeEmbers.Count; i++)
            {
                var e = _bladeEmbers[i];
                if (!e.IsDarkCore) { continue; }
                if (!IsBoundsNearWorldView(e.WorldPos, 32f, 32f, worldView)) { continue; }

                float norm = Math.Clamp(e.Age / Math.Max(0.01f, e.Duration), 0f, 1f);
                float alpha = (1f - norm) * 0.92f;
                if (alpha <= 0.02f) { continue; }

                Vector2 posDraw = WorldToDraw(e.WorldPos);
                float r = Math.Max(0.9f, e.Size * 0.42f * (1f - norm * 0.35f));
                ShapeExtensions.DrawLine(sb, posDraw - new Vector2(r, 0f), posDraw + new Vector2(r, 0f), WithAdditiveAlpha(obsidianCol, alpha), r * 2.0f);
            }
        }

        private bool DrawCyberWeaponVfx(SpriteBatch sb, Camera cam)
        {
            if (_bladeSlashes.Count == 0 && _cyberArcBolts.Count == 0) { return false; }

            bool hasDarkCore = false;
            Rectangle worldView = cam.WorldView;
            for (int i = 0; i < _bladeSlashes.Count; i++)
            {
                var slash = _bladeSlashes[i];
                if (slash.IsDarkCore) { hasDarkCore = true; }
                DrawBladeSlashCrescent(sb, cam, in slash, worldView, darkCorePass: false);
            }

            for (int i = 0; i < _cyberArcBolts.Count; i++)
            {
                var bolt = _cyberArcBolts[i];
                if (bolt.IsDarkCore) { hasDarkCore = true; }
                DrawCyberArcBolt(sb, cam, in bolt, worldView, darkCorePass: false);
            }

            return hasDarkCore;
        }

        private void DrawDarkCoreOverlays(SpriteBatch sb, Camera cam, double now)
        {
            Rectangle worldView = cam.WorldView;

            // 1. Deployed Thorium dark-core blades & arc emitters collected during the single CharacterList pass
            for (int i = 0; i < _darkCoreHandsScratch.Count; i++)
            {
                var entry = _darkCoreHandsScratch[i];
                DrawDeployedDarkCoreWeaponInHand(sb, entry.Character, entry.Item, entry.IsRightHand, now);
            }

            // 2. Thorium obsidian-black slash crescents
            for (int i = 0; i < _bladeSlashes.Count; i++)
            {
                var slash = _bladeSlashes[i];
                if (slash.IsDarkCore)
                {
                    DrawBladeSlashCrescent(sb, cam: null, in slash, worldView, darkCorePass: true);
                }
            }

            // 3. Thorium obsidian-black arc disruptor lightning bolt cores
            for (int i = 0; i < _cyberArcBolts.Count; i++)
            {
                var bolt = _cyberArcBolts[i];
                if (bolt.IsDarkCore)
                {
                    DrawCyberArcBolt(sb, cam: null, in bolt, worldView, darkCorePass: true);
                }
            }

            // 4. Thorium obsidian-black ember flecks inside additive silver sparks
            DrawBladeDarkCoreEmbers(sb, worldView);
        }

        private void DrawDeployedDarkCoreWeaponInHand(
            SpriteBatch sb,
            Character character,
            Item item,
            bool isRightHand,
            double now)
        {
            if (ProstheticWeaponManager.IsBladeWeapon(item))
            {
                bool hasPower = ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool powered, out var profile, out float condRatio) && powered;
                if (hasPower)
                {
                    if (profile.IsDarkCore)
                    {
                        DrawEnergyBlade(sb, cam: null, character, item, isRightHand, in profile, condRatio, isCollapsing: false, in BladeRenderPass.DarkCoreForeground, now);
                    }
                    return;
                }

                if (_bladeAnimStates.TryGetValue(item.ID, out var collapseState) &&
                    collapseState.IgnitionProgress > 0.01f &&
                    collapseState.LastProfile.IsPowered &&
                    collapseState.LastProfile.IsDarkCore)
                {
                    DrawEnergyBlade(sb, cam: null, character, item, isRightHand, in collapseState.LastProfile, 0f, isCollapsing: true, in BladeRenderPass.DarkCoreForeground, now);
                }
                return;
            }

            if (ProstheticWeaponManager.IsArcEmitter(item) &&
                ProstheticWeaponManager.TryGetWeaponFuelState(item, out bool arcPower, out var arcProfile, out float arcCondRatio) &&
                arcPower && arcProfile.IsDarkCore)
            {
                DrawArcEmitter(sb, character, item, isRightHand, in arcProfile, arcCondRatio, isBehindHand: false, darkCoreOnly: true, null, null, null, now);
            }
        }

        // ---- Unified Blade Slash Crescent & Cyber Arc Lightning Bolt Renderers ----

        private void DrawBladeSlashCrescent(
            SpriteBatch sb,
            Camera? cam,
            in ActiveBladeSlash slash,
            Rectangle worldView,
            bool darkCorePass)
        {
            Vector2 boundsCenter = (slash.StartWorld + slash.EndWorld) * 0.5f;
            float boundsHalf = Vector2.Distance(slash.StartWorld, slash.EndWorld) * 0.5f + 128f;
            if (!IsBoundsNearWorldView(boundsCenter, boundsHalf, boundsHalf, worldView)) { return; }

            float t = Math.Clamp(slash.Age / Math.Max(0.01f, slash.Duration), 0f, 1f);
            float alpha = (1f - t) * (1f - t * 0.40f);
            if (alpha <= 0.01f) { return; }

            Vector2 delta = slash.EndWorld - slash.StartWorld;
            float rawDist = delta.Length();
            Vector2 unitDir = rawDist >= 4f ? (delta / rawDist) : Vector2.UnitX;
            float arcRadius = Math.Clamp(rawDist, 36f, 88f);
            Vector2 arcCenterWorld = slash.EndWorld - unitDir * arcRadius;
            Vector2 arcCenterDraw = WorldToDraw(arcCenterWorld);

            float impactDeg = ShieldMath.VectorToAngleDeg(unitDir);
            float sweepDeg = slash.IsDisrupt ? 116f : 92f;
            float expand = t * 14f;
            float outerR = arcRadius + expand;

            const int segs = 14;
            float startDeg = impactDeg - sweepDeg * 0.5f;
            float stepDeg = sweepDeg / segs;

            float startDrawRad = -startDeg * ShieldMath.DegToRad;
            Vector2 prevDir = new Vector2(MathF.Cos(startDrawRad), MathF.Sin(startDrawRad));

            if (darkCorePass)
            {
                Color charcoalCol = new Color(20, 24, 30, 255);
                Color obsidianCol = new Color(11, 14, 18, 255);
                float sheathThick = MathHelper.Lerp(slash.IsDisrupt ? 4.8f : 3.6f, 1.0f, t);
                float coreThick = MathHelper.Lerp(slash.IsDisrupt ? 3.0f : 2.2f, 0.65f, t);

                for (int k = 1; k <= segs; k++)
                {
                    float curDrawRad = -(startDeg + k * stepDeg) * ShieldMath.DegToRad;
                    Vector2 curDir = new Vector2(MathF.Cos(curDrawRad), MathF.Sin(curDrawRad));
                    float taper = ComputeArcEndpointFade((k - 0.5f) / segs, 0.32f);
                    if (taper > 0.01f)
                    {
                        Vector2 p0 = arcCenterDraw + prevDir * outerR;
                        Vector2 p1 = arcCenterDraw + curDir * outerR;
                        ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(charcoalCol, alpha * 0.88f * taper), sheathThick);
                        ShapeExtensions.DrawLine(sb, p0, p1, WithAdditiveAlpha(obsidianCol, alpha * 0.96f * taper), coreThick);
                    }
                    prevDir = curDir;
                }
                return;
            }

            float innerR = Math.Max(14f, arcRadius - 6f + expand * 0.7f);
            float coreR = outerR + (slash.IsDarkCore ? 2.4f : 1.5f);

            Color trailCol = slash.IsDarkCore ? new Color(204, 216, 230, 255) : slash.Color;
            Color coreCol = slash.IsDarkCore
                ? new Color(242, 248, 255, 255)
                : Color.Lerp(trailCol, Color.White, slash.IsFulgurium ? 0.65f : 0.78f);
            float outerThick = MathHelper.Lerp(slash.IsDisrupt ? 5.6f : 4.2f, 1.1f, t) * (slash.IsDarkCore ? 1.45f : 1.0f);
            float innerThick = MathHelper.Lerp(2.4f, 0.7f, t) * (slash.IsDarkCore ? 1.15f : 1.0f);
            float coreThickGlow = MathHelper.Lerp(slash.IsDisrupt ? 2.4f : 1.9f, 0.6f, t) * (slash.IsDarkCore ? 1.15f : 1.0f);

            for (int k = 1; k <= segs; k++)
            {
                float curDrawRad = -(startDeg + k * stepDeg) * ShieldMath.DegToRad;
                Vector2 curDir = new Vector2(MathF.Cos(curDrawRad), MathF.Sin(curDrawRad));
                float taper = ComputeArcEndpointFade((k - 0.5f) / segs, 0.32f);
                if (taper > 0.01f)
                {
                    ShapeExtensions.DrawLine(sb, arcCenterDraw + prevDir * innerR, arcCenterDraw + curDir * innerR, WithAdditiveAlpha(trailCol, alpha * (slash.IsDarkCore ? 0.55f : 0.36f) * taper), innerThick);
                    ShapeExtensions.DrawLine(sb, arcCenterDraw + prevDir * outerR, arcCenterDraw + curDir * outerR, WithAdditiveAlpha(trailCol, alpha * (slash.IsDarkCore ? 0.80f : 0.76f) * taper), outerThick);
                    ShapeExtensions.DrawLine(sb, arcCenterDraw + prevDir * coreR, arcCenterDraw + curDir * coreR, WithAdditiveAlpha(coreCol, alpha * 0.96f * taper), coreThickGlow);
                }
                prevDir = curDir;
            }

            Vector2 impactDraw = WorldToDraw(slash.EndWorld);
            Vector2 tangentDraw = new Vector2(unitDir.Y, unitDir.X);
            Vector2 fwdDraw = new Vector2(unitDir.X, -unitDir.Y);

            int sparkPairs = slash.IsDisrupt ? 3 : 2;
            float sparkReach = MathHelper.Lerp(10f, slash.IsDisrupt ? 44f : 28f, t);
            for (int s = 1; s <= sparkPairs; s++)
            {
                float sign = (s % 2 == 0) ? 1f : -1f;
                Vector2 dir = Vector2.Normalize(tangentDraw * (sign * (0.75f + 0.15f * s)) + fwdDraw * (0.28f * s));
                ShapeExtensions.DrawLine(sb, impactDraw + dir * (sparkReach * 0.30f), impactDraw + dir * sparkReach, WithAdditiveAlpha(coreCol, alpha * 0.88f), slash.IsDisrupt ? 1.8f : 1.4f);
            }

            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float flareScale = (slash.IsDisrupt ? 0.54f : 0.34f) * (0.70f + 0.55f * (1f - t));
                sb.Draw(atlasTex, impactDraw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.96f), -t * 1.8f, AtlasFxOrigin, flareScale, SpriteEffects.None, 0.028f);

                if (slash.IsDisrupt)
                {
                    float ringRadius = MathHelper.Lerp(14f, 62f, t);
                    sb.Draw(atlasTex, impactDraw, RectHitRipple, WithAdditiveAlpha(trailCol, alpha * 0.88f), t * 2.2f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, 0.030f);
                }
            }

            if (cam != null && slash.IsDisrupt && t < 0.65f)
            {
                SubmitPositionalDistortion(cam, slash.EndWorld, (1f - t / 0.65f) * 0.038f, 84f);
            }
        }

        private void DrawCyberArcBolt(
            SpriteBatch sb,
            Camera? cam,
            in ActiveCyberArcBolt bolt,
            Rectangle worldView,
            bool darkCorePass)
        {
            if (!IsArcBoltNearWorldView(in bolt, worldView)) { return; }

            float t = Math.Clamp(bolt.Age / Math.Max(0.01f, bolt.Duration), 0f, 1f);
            float alpha = (1f - t) * (1f - t * 0.35f);
            if (alpha <= 0.01f) { return; }

            uint animStep = (uint)(bolt.Age / 0.036f);
            Color outerCol = bolt.IsDarkCore ? new Color(196, 212, 228, 255) : bolt.Color;
            Color coreCol = bolt.IsDarkCore ? new Color(242, 248, 255, 255) : Color.Lerp(outerCol, Color.White, 0.82f);

            float primaryOuterThick = MathHelper.Lerp(bolt.IsOverload ? 3.8f : 3.0f, 1.3f, t) * (bolt.IsDarkCore ? 1.38f : 1.0f);
            float primaryCoreThick = MathHelper.Lerp(bolt.IsOverload ? 1.8f : 1.4f, 0.65f, t);
            float primaryJitter = bolt.IsOverload ? 20f : 15f;

            DrawJaggedLightningSegment(
                sb, bolt.StartWorld, bolt.EndWorld,
                outerCol, coreCol, alpha,
                darkCorePass ? primaryCoreThick * 1.75f : primaryOuterThick,
                darkCorePass ? primaryCoreThick * 1.15f : primaryCoreThick,
                primaryJitter, bolt.Seed, animStep, minSegs: 6, maxSegs: 10,
                isDarkCoreOuterPass: !darkCorePass && bolt.IsDarkCore,
                isDarkCoreInnerPass: darkCorePass);

            if (bolt.IsOverload)
            {
                Color overloadTint = bolt.IsDarkCore ? new Color(224, 234, 245, 255) : Color.Lerp(outerCol, Color.White, 0.25f);
                DrawJaggedLightningSegment(
                    sb, bolt.StartWorld, bolt.EndWorld,
                    overloadTint, coreCol, alpha * (darkCorePass ? 0.75f : 0.58f),
                    darkCorePass ? primaryCoreThick * 1.05f : primaryOuterThick * 0.58f,
                    darkCorePass ? primaryCoreThick * 0.65f : primaryCoreThick * 0.55f,
                    primaryJitter * 1.25f, bolt.Seed ^ 0xA511E9B3u, animStep + 1u, minSegs: 6, maxSegs: 9,
                    isDarkCoreOuterPass: !darkCorePass && bolt.IsDarkCore,
                    isDarkCoreInnerPass: darkCorePass);
            }

            if (bolt.ChainCount >= 1)
            {
                DrawJaggedLightningSegment(
                    sb, bolt.EndWorld, bolt.Chain1World,
                    outerCol, coreCol, alpha * (darkCorePass ? 0.90f : 0.88f),
                    darkCorePass ? primaryCoreThick * 1.42f : primaryOuterThick * 0.82f,
                    darkCorePass ? primaryCoreThick * 0.92f : primaryCoreThick * 0.82f,
                    14f, bolt.Seed ^ 0x63D83595u, animStep, minSegs: 6, maxSegs: 8,
                    isDarkCoreOuterPass: !darkCorePass && bolt.IsDarkCore,
                    isDarkCoreInnerPass: darkCorePass);
            }

            if (bolt.ChainCount >= 2)
            {
                DrawJaggedLightningSegment(
                    sb, bolt.Chain1World, bolt.Chain2World,
                    outerCol, coreCol, alpha * (darkCorePass ? 0.78f : 0.74f),
                    darkCorePass ? primaryCoreThick * 1.18f : primaryOuterThick * 0.68f,
                    darkCorePass ? primaryCoreThick * 0.76f : primaryCoreThick * 0.68f,
                    12f, bolt.Seed ^ 0x9E3779B9u, animStep, minSegs: 6, maxSegs: 8,
                    isDarkCoreOuterPass: !darkCorePass && bolt.IsDarkCore,
                    isDarkCoreInnerPass: darkCorePass);
            }

            if (darkCorePass) { return; }

            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                Vector2 muzzleDraw = WorldToDraw(bolt.StartWorld);
                Vector2 endDraw = WorldToDraw(bolt.EndWorld);

                float muzzleScale = (0.26f + (bolt.IsFulgurium ? 0.06f : 0f)) * (1f - t * 0.45f);
                sb.Draw(atlasTex, muzzleDraw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.90f), t * 1.5f, AtlasFxOrigin, muzzleScale, SpriteEffects.None, 0.029f);

                float impactScale = (bolt.IsOverload ? 0.62f : 0.40f) * (0.75f + 0.50f * (1f - t));
                sb.Draw(atlasTex, endDraw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.98f), -t * 2.2f, AtlasFxOrigin, impactScale, SpriteEffects.None, 0.026f);

                if (bolt.IsOverload && t < 0.78f)
                {
                    float overloadT = t / 0.78f;
                    float ringRadius = MathHelper.Lerp(18f, 88f, overloadT);
                    Color ringCol = bolt.IsDarkCore ? new Color(210, 222, 236, 255) : outerCol;
                    sb.Draw(atlasTex, endDraw, RectHitRipple, WithAdditiveAlpha(ringCol, (1f - overloadT) * 0.90f), overloadT * 2.4f, AtlasFxOrigin, (ringRadius * 2f) / 128f, SpriteEffects.None, 0.028f);
                }

                if (bolt.ChainCount >= 1)
                {
                    Vector2 c1Draw = WorldToDraw(bolt.Chain1World);
                    float c1Scale = (bolt.IsOverload ? 0.42f : 0.30f) * (0.75f + 0.45f * (1f - t));
                    sb.Draw(atlasTex, c1Draw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.90f), t * 2.0f, AtlasFxOrigin, c1Scale, SpriteEffects.None, 0.027f);
                }

                if (bolt.ChainCount >= 2)
                {
                    Vector2 c2Draw = WorldToDraw(bolt.Chain2World);
                    float c2Scale = (bolt.IsOverload ? 0.34f : 0.24f) * (0.75f + 0.45f * (1f - t));
                    sb.Draw(atlasTex, c2Draw, RectGlowFlare, WithAdditiveAlpha(coreCol, alpha * 0.82f), -t * 2.0f, AtlasFxOrigin, c2Scale, SpriteEffects.None, 0.027f);
                }
            }

            if (cam != null && bolt.IsOverload && t < 0.72f)
            {
                SubmitPositionalDistortion(cam, bolt.EndWorld, (1f - t / 0.72f) * 0.045f, 112f);
            }
        }

        private static bool IsArcBoltNearWorldView(in ActiveCyberArcBolt bolt, Rectangle worldView)
        {
            float minX = MathF.Min(bolt.StartWorld.X, bolt.EndWorld.X);
            float maxX = MathF.Max(bolt.StartWorld.X, bolt.EndWorld.X);
            float minY = MathF.Min(bolt.StartWorld.Y, bolt.EndWorld.Y);
            float maxY = MathF.Max(bolt.StartWorld.Y, bolt.EndWorld.Y);
            if (bolt.ChainCount >= 1)
            {
                minX = MathF.Min(minX, bolt.Chain1World.X);
                maxX = MathF.Max(maxX, bolt.Chain1World.X);
                minY = MathF.Min(minY, bolt.Chain1World.Y);
                maxY = MathF.Max(maxY, bolt.Chain1World.Y);
            }
            if (bolt.ChainCount >= 2)
            {
                minX = MathF.Min(minX, bolt.Chain2World.X);
                maxX = MathF.Max(maxX, bolt.Chain2World.X);
                minY = MathF.Min(minY, bolt.Chain2World.Y);
                maxY = MathF.Max(maxY, bolt.Chain2World.Y);
            }

            Vector2 boundsCenter = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
            float halfW = (maxX - minX) * 0.5f + 64f;
            float halfH = (maxY - minY) * 0.5f + 64f;
            return IsBoundsNearWorldView(boundsCenter, halfW, halfH, worldView);
        }

        private static int ComputeJaggedLightningPoints(
            Vector2 startWorld,
            Vector2 endWorld,
            float maxJitterPx,
            uint seed,
            uint animStep,
            int minSegs,
            int maxSegs,
            Span<Vector2> pts)
        {
            Vector2 a = WorldToDraw(startWorld);
            Vector2 b = WorldToDraw(endWorld);
            Vector2 diff = b - a;
            float len = diff.Length();
            if (len < 2f) { return 0; }

            int segs = Math.Clamp((int)MathF.Round(len / 52f), Math.Max(2, minSegs), Math.Min(pts.Length - 1, maxSegs));
            Vector2 dir = diff / len;
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            float jitterAmp = MathF.Min(maxJitterPx, len * 0.14f);
            float segLen = len / segs;

            pts[0] = a;
            pts[segs] = b;

            uint stepSalt = unchecked(seed ^ (animStep * 2654435761u));
            for (int k = 1; k < segs; k++)
            {
                float frac = (float)k / segs;
                float env = MathF.Sin(frac * MathHelper.Pi);
                float latNoise = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 2246822519u)));
                float lonNoise = HashSignedUnit(unchecked(stepSalt ^ ((uint)k * 3266489917u) ^ 0x517CC1B7u));
                Vector2 basePt = a + diff * frac;
                pts[k] = basePt + perp * (latNoise * jitterAmp * env) + dir * (lonNoise * segLen * 0.16f);
            }

            return segs;
        }

        private static void DrawJaggedLightningSegment(
            SpriteBatch sb,
            Vector2 startWorld,
            Vector2 endWorld,
            Color outerColor,
            Color coreColor,
            float alpha,
            float outerThickness,
            float coreThickness,
            float maxJitterPx,
            uint seed,
            uint animStep,
            int minSegs,
            int maxSegs,
            bool isDarkCoreOuterPass,
            bool isDarkCoreInnerPass)
        {
            Span<Vector2> pts = stackalloc Vector2[11];
            int segs = ComputeJaggedLightningPoints(startWorld, endWorld, maxJitterPx, seed, animStep, minSegs, maxSegs, pts);
            if (segs <= 0) { return; }

            if (isDarkCoreInnerPass)
            {
                Color charcoalCol = WithAdditiveAlpha(new Color(20, 24, 30, 255), alpha * 0.92f);
                Color obsidianCol = WithAdditiveAlpha(new Color(11, 14, 18, 255), alpha * 0.97f);
                for (int k = 0; k < segs; k++)
                {
                    ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], charcoalCol, outerThickness);
                    ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], obsidianCol, coreThickness);
                }
                return;
            }

            Color haloCol = WithAdditiveAlpha(outerColor, alpha * (isDarkCoreOuterPass ? 0.50f : 0.34f));
            Color bodyCol = WithAdditiveAlpha(outerColor, alpha * (isDarkCoreOuterPass ? 0.94f : 0.86f));
            Color innerCol = WithAdditiveAlpha(coreColor, alpha * 0.98f);
            float haloThick = outerThickness * (isDarkCoreOuterPass ? 2.25f : 2.1f);

            for (int k = 0; k < segs; k++)
            {
                ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], haloCol, haloThick);
                ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], bodyCol, outerThickness);
                if (!isDarkCoreOuterPass)
                {
                    ShapeExtensions.DrawLine(sb, pts[k], pts[k + 1], innerCol, coreThickness);
                }
            }
        }

        private static float HashSignedUnit(uint seed)
        {
            unchecked
            {
                seed ^= seed >> 16;
                seed *= 0x7FEB352Du;
                seed ^= seed >> 15;
                seed *= 0x846CA68Bu;
                seed ^= seed >> 16;
                return ((seed & 0xFFFFu) / 32767.5f) - 1f;
            }
        }
    }
}

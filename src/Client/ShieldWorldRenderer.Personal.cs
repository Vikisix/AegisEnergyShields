using System;
using Barotrauma.Particles;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // Visual-only hardware anchors for aegis_directional_shield (PersonalShields.png 0,0,64,296 @ scale 0.5)
        // Gameplay interception geometry in ShieldMath.cs remains 100% invariant.
        private const float BucklerPhysicalHalfHPx = 37f;
        private const float BucklerCapAnchorHalfHPx = 36f;
        private const float BucklerCapFrontPx = 11.5f;
        private const float BucklerCoreSlotHalfHPx = 24f;
        private const float BucklerCoreSlotFrontPx = 7.5f;
        private const float BucklerBowApexForwardPx = 26f;
        private const float BucklerBowTipForwardPx = 13f;

        private readonly struct BucklerPalette
        {
            public readonly Color UnderVeilRgb;
            public readonly Color OuterHazeRgb;
            public readonly Color BodyPlasmaRgb;
            public readonly Color CrestHotRgb;
            public readonly float AlphaMult;
            public readonly float HitBoost;
            public readonly float TremorAmpPx;
            public readonly float SputterScale;

            public BucklerPalette(
                Color underVeilRgb,
                Color outerHazeRgb,
                Color bodyPlasmaRgb,
                Color crestHotRgb,
                float alphaMult,
                float hitBoost,
                float tremorAmpPx,
                float sputterScale)
            {
                UnderVeilRgb = underVeilRgb;
                OuterHazeRgb = outerHazeRgb;
                BodyPlasmaRgb = bodyPlasmaRgb;
                CrestHotRgb = crestHotRgb;
                AlphaMult = alphaMult;
                HitBoost = hitBoost;
                TremorAmpPx = tremorAmpPx;
                SputterScale = sputterScale;
            }
        }

        // ---- Personal Shields (Directional Frontal Arc & 360 Contour) + Single-Pass Prosthetic Weapons ----

        private void TickBucklerAnimations(float dt)
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            double now = Timing.TotalTime;
            var pm = GameMain.ParticleManager;
            Camera? cam = GameMain.GameScreen?.Cam;
            Rectangle worldView = cam?.WorldView ?? default;
            bool hasView = cam != null;

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                TickSingleBucklerSlot(c, left, InvSlotType.LeftHand, dt, now, pm, hasView, worldView);
                if (right != null && !ReferenceEquals(right, left))
                {
                    TickSingleBucklerSlot(c, right, InvSlotType.RightHand, dt, now, pm, hasView, worldView);
                }
            }
        }

        private void TickSingleBucklerSlot(
            Character character,
            Item? item,
            InvSlotType slot,
            float dt,
            double now,
            ParticleManager? pm,
            bool hasView,
            Rectangle worldView)
        {
            if (item == null || item.Removed) { return; }
            if (!ShieldStateStore.TryGet(item, out var state) || state == null) { return; }
            if (state.ShieldDef.Category != ShieldCategory.PersonalDirectional ||
                !state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase) ||
                !PersonalShieldManager.IsValidActiveEquipSlot(state.ShieldDef, slot))
            {
                return;
            }

            ushort id = item.ID;
            bool hadAnim = _bucklerAnimStates.TryGetValue(id, out BucklerAnimState anim);
            if (!hadAnim)
            {
                anim.LastHitTimeSeen = state.LastHitTime;
            }

            bool operational = state.IsOperational && !state.IsCollapsed && !state.IsEmpDisrupted;
            bool isProjecting = operational && IsDirectionalShieldAimProjecting(character, state);
            bool inView = !hasView || IsBoundsNearWorldView(character.DrawPosition, 280f, 280f, worldView);

            ResolveBucklerWorldBasis(character, state, out Vector2 shieldWorld, out Vector2 worldFwd, out Vector2 worldEdge, out float scaleRatio);

            // Detect fresh impact deflection (works identically in SP and MP via state.LastHitTime)
            if (state.LastHitTime > anim.LastHitTimeSeen + 1e-4)
            {
                anim.LastHitTimeSeen = state.LastHitTime;
                if (pm != null && inView && state.LastHitWorldPos != Vector2.Zero && (anim.DeployProgress > 0.05f || isProjecting))
                {
                    BucklerPalette pal = ApplyBaroHardlightPalette(state, id, now);
                    SpawnBucklerImpactParticles(pm, character, state.LastHitWorldPos, worldFwd, worldEdge, in pal);
                }
            }

            float prevProgress = anim.DeployProgress;
            if (isProjecting)
            {
                if (!anim.WasProjecting)
                {
                    // Instant 0-latency light wakeup on RMB press + emitter cap deploy spark burst
                    _lightSyncAccum = 0.10f;
                    if (pm != null && inView)
                    {
                        BucklerPalette pal = ApplyBaroHardlightPalette(state, id, now);
                        SpawnBucklerDeployParticles(pm, character, shieldWorld, worldFwd, worldEdge, scaleRatio, in pal);
                    }
                }
                anim.DeployProgress = Math.Min(1f, anim.DeployProgress + dt / BucklerDeployDurationSec);
                anim.WasProjecting = true;

                // Throttled sustained aim particles (~2.5 Hz cap) + underwater bubbles when submerged
                if (pm != null && inView && anim.DeployProgress > 0.50f)
                {
                    BucklerPalette pal = ApplyBaroHardlightPalette(state, id, now);
                    anim.IdleParticleAccum += dt * 2.5f;
                    if (anim.IdleParticleAccum >= 1f)
                    {
                        anim.IdleParticleAccum -= MathF.Floor(anim.IdleParticleAccum);
                        SpawnBucklerIdleMote(pm, character, shieldWorld, worldFwd, worldEdge, scaleRatio, in pal);
                    }

                    if (character.InWater)
                    {
                        anim.BubbleAccum += dt * 3.5f;
                        if (anim.BubbleAccum >= 1f)
                        {
                            anim.BubbleAccum -= MathF.Floor(anim.BubbleAccum);
                            SpawnBucklerUnderwaterBubble(pm, character, shieldWorld, worldFwd, worldEdge, scaleRatio, state);
                        }
                    }
                    else
                    {
                        anim.BubbleAccum = 0f;
                    }
                }
            }
            else
            {
                if (!operational)
                {
                    // On collapse/EMP/battery-out, clear immediately so a dead shield never lingers
                    anim.DeployProgress = 0f;
                }
                else if (anim.DeployProgress > 0f)
                {
                    anim.DeployProgress = Math.Max(0f, anim.DeployProgress - dt / BucklerRetractDurationSec);
                }

                if (anim.WasProjecting || (prevProgress > 0f && anim.DeployProgress <= 0f))
                {
                    _lightSyncAccum = 0.10f;
                }
                anim.WasProjecting = false;
                anim.IdleParticleAccum = 0f;
                anim.BubbleAccum = 0f;
            }

            anim.LastSeenTime = now;
            _bucklerAnimStates[id] = anim;
        }

        private void SpawnBaroParticle(
            ParticleManager pm,
            Identifier prefabId,
            Vector2 worldPos,
            Vector2 velocity,
            Color tint,
            float sizeScale,
            Hull? hullGuess,
            float rotation = 0f)
        {
            if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Y)) { return; }
            ParticlePrefab? prefab = ParticleManager.FindPrefab(prefabId);
            if (prefab == null) { return; }

            Particle? p = pm.CreateParticle(prefab, worldPos, velocity, rotation: rotation, hullGuess: hullGuess);
            if (p != null)
            {
                p.ColorMultiplier = tint.ToVector4();
                if (MathF.Abs(sizeScale - 1f) > 1e-3f)
                {
                    p.Size *= sizeScale;
                }
            }
        }

        private void SpawnBucklerDeployParticles(
            ParticleManager pm,
            Character character,
            Vector2 shieldWorld,
            Vector2 worldFwd,
            Vector2 worldEdge,
            float scaleRatio,
            in BucklerPalette pal)
        {
            Hull? hull = character.CurrentHull;
            float capFwd = BucklerCapFrontPx * scaleRatio;
            float capHalfH = BucklerCapAnchorHalfHPx * scaleRatio;
            Vector2 topCap = shieldWorld + worldFwd * capFwd + worldEdge * capHalfH;
            Vector2 botCap = shieldWorld + worldFwd * capFwd - worldEdge * capHalfH;

            Color sparkCol = new Color(pal.BodyPlasmaRgb.R, pal.BodyPlasmaRgb.G, pal.BodyPlasmaRgb.B, (byte)220);
            for (int k = 0; k < 3; k++)
            {
                uint s = unchecked(++_cyberVfxSeedCounter * 747796405u + 2891336453u);
                float side = (k & 1) == 0 ? 1f : -1f;
                Vector2 origin = side > 0f ? topCap : botCap;
                float n1 = HashSignedUnit(s);
                float n2 = 0.5f + 0.5f * HashSignedUnit(unchecked(s ^ 0xA511E9B3u));
                Vector2 vel = (worldFwd * (0.85f + 0.25f * n2) + worldEdge * (side * 0.45f + n1 * 0.35f)) * (45f + n2 * 55f);
                SpawnBaroParticle(pm, ParticleIdPlasmaSpark, origin, vel, sparkCol, 0.46f + 0.14f * n2, hull);
            }

            uint shockSeed = unchecked(++_cyberVfxSeedCounter * 2654435761u);
            Vector2 shockPos = HashSignedUnit(shockSeed) >= 0f ? topCap : botCap;
            SpawnBaroParticle(pm, ParticleIdElectricShock, shockPos, Vector2.Zero, pal.CrestHotRgb, 0.10f, hull, rotation: HashSignedUnit(shockSeed ^ 0x9E3779B9u) * MathHelper.Pi);
        }

        private void SpawnBucklerIdleMote(
            ParticleManager pm,
            Character character,
            Vector2 shieldWorld,
            Vector2 worldFwd,
            Vector2 worldEdge,
            float scaleRatio,
            in BucklerPalette pal)
        {
            uint s = unchecked(++_cyberVfxSeedCounter * 747796405u + 2891336453u);
            float n1 = HashSignedUnit(s);
            float n2 = 0.5f + 0.5f * HashSignedUnit(unchecked(s ^ 0x63D83595u));
            float side = n1 >= 0f ? 1f : -1f;

            Vector2 origin = shieldWorld + worldFwd * (BucklerCapFrontPx * scaleRatio + 2f) + worldEdge * (side * BucklerCapAnchorHalfHPx * scaleRatio);
            Vector2 vel = worldFwd * (12f + n2 * 18f) + worldEdge * (side * (10f + n2 * 16f)) + new Vector2(0f, 8f);
            Color moteCol = new Color(pal.BodyPlasmaRgb.R, pal.BodyPlasmaRgb.G, pal.BodyPlasmaRgb.B, (byte)175);
            SpawnBaroParticle(pm, ParticleIdArtifactSpark, origin, vel, moteCol, 0.34f + 0.12f * n2, character.CurrentHull);
        }

        private void SpawnBucklerUnderwaterBubble(
            ParticleManager pm,
            Character character,
            Vector2 shieldWorld,
            Vector2 worldFwd,
            Vector2 worldEdge,
            float scaleRatio,
            ShieldRuntimeState state)
        {
            uint s = unchecked(++_cyberVfxSeedCounter * 747796405u + 1442695041u);
            float n1 = HashSignedUnit(s);
            float n2 = 0.5f + 0.5f * HashSignedUnit(unchecked(s ^ 0xA511E9B3u));
            float scale = state.Item != null ? Math.Max(0.1f, state.Item.Scale) : 0.5f;
            float fullHalfH = ShieldMath.AegisStraightBarrierSpriteHeightPx * scale * 0.5f - 4f + ShieldMath.AegisStraightBarrierWingExtPx;
            float along = n1 * fullHalfH * 0.78f;
            float bowFwd = EvaluateBucklerBowForward(MathF.Abs(along), fullHalfH, scaleRatio);

            Vector2 spawnPos = shieldWorld + worldFwd * bowFwd + worldEdge * along;
            Vector2 vel = new Vector2(HashSignedUnit(unchecked(s ^ 0x517CC1B7u)) * 10f, 18f + n2 * 22f) + worldFwd * 6f;
            Color bubbleCol = new Color(165, 228, 240, 175);
            SpawnBaroParticle(pm, ParticleIdFlareBubbles, spawnPos, vel, bubbleCol, 0.32f + 0.12f * n2, character.CurrentHull);
        }

        private void SpawnBucklerImpactParticles(
            ParticleManager pm,
            Character character,
            Vector2 hitWorldPos,
            Vector2 worldFwd,
            Vector2 worldEdge,
            in BucklerPalette pal)
        {
            Hull? hull = character.CurrentHull;
            Color sparkCol = Color.Lerp(pal.BodyPlasmaRgb, pal.CrestHotRgb, 0.45f);
            for (int k = 0; k < 5; k++)
            {
                uint s = unchecked(++_cyberVfxSeedCounter * 747796405u + 2246822519u);
                float spread = HashSignedUnit(s);
                float speedFrac = 0.5f + 0.5f * HashSignedUnit(unchecked(s ^ 0xA511E9B3u));
                Vector2 dir = worldFwd * (0.72f + 0.35f * speedFrac) + worldEdge * (spread * 0.95f);
                float dLen = dir.Length();
                if (dLen > 1e-4f) { dir /= dLen; }
                Vector2 vel = dir * (95f + speedFrac * 125f);
                SpawnBaroParticle(pm, ParticleIdPlasmaSpark, hitWorldPos, vel, sparkCol, 0.52f + 0.24f * speedFrac, hull);
            }

            uint shockSeed = unchecked(++_cyberVfxSeedCounter * 2654435761u);
            SpawnBaroParticle(pm, ParticleIdElectricShock, hitWorldPos, Vector2.Zero, pal.CrestHotRgb, 0.16f, hull, rotation: HashSignedUnit(shockSeed) * MathHelper.Pi);
        }

        private void DrawBucklerUnderVeils(SpriteBatch sb, Camera cam, double now)
        {
            if (GUI.WhiteTexture == null) { return; }
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return; }

            Rectangle worldView = cam.WorldView;
            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }
                if (!IsBoundsNearWorldView(c.DrawPosition, 260f, 260f, worldView)) { continue; }

                Item? left = inv.GetItemInLimbSlot(InvSlotType.LeftHand);
                Item? right = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                CollectBucklerUnderlaySlot(c, left, InvSlotType.LeftHand);
                if (right != null && !ReferenceEquals(right, left))
                {
                    CollectBucklerUnderlaySlot(c, right, InvSlotType.RightHand);
                }
            }

            for (int i = 0; i < _bucklerUnderlayScratch.Count; i++)
            {
                var entry = _bucklerUnderlayScratch[i];
                DrawSingleBucklerUnderVeil(sb, entry.Character, entry.State, entry.DeployProgress, now);
            }
        }

        private void CollectBucklerUnderlaySlot(Character character, Item? item, InvSlotType slot)
        {
            if (item == null || item.Removed) { return; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return; }
            if (st.ShieldDef.Category != ShieldCategory.PersonalDirectional ||
                !st.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase) ||
                !st.IsOperational ||
                !PersonalShieldManager.IsValidActiveEquipSlot(st.ShieldDef, slot))
            {
                return;
            }

            float deployProgress = ResolveBucklerDeployProgress(character, st);
            if (deployProgress <= 0.01f) { return; }

            _bucklerUnderlayScratch.Add(new BucklerUnderlayDrawRef(character, st, deployProgress));
        }

        private float ResolveBucklerDeployProgress(Character character, ShieldRuntimeState state)
        {
            Item? item = state.Item;
            if (item != null && _bucklerAnimStates.TryGetValue(item.ID, out BucklerAnimState anim))
            {
                if (anim.DeployProgress > 0.01f) { return anim.DeployProgress; }
                return IsDirectionalShieldAimProjecting(character, state) ? 0.15f : 0f;
            }
            return IsDirectionalShieldAimProjecting(character, state) ? 1f : 0f;
        }

        private bool DrawPersonalShieldsAndProstheticWeapons(SpriteBatch sb, Camera cam, double now)
        {
            var chars = Character.CharacterList;
            if (chars == null || chars.Count == 0) { return false; }

            Rectangle worldView = cam.WorldView;
            bool allowDouble360 = ShieldDefinitions.Settings.AllowDouble360Stacking;
            bool hasDarkCore = false;

            for (int i = 0; i < chars.Count; i++)
            {
                Character? c = chars[i];
                if (c == null || c.Removed || c.IsDead || !c.Enabled || !c.IsHuman || c.InvisibleTimer > 0f) { continue; }
                var inv = c.Inventory;
                if (inv == null) { continue; }

                if (!IsBoundsNearWorldView(c.DrawPosition, 260f, 260f, worldView)) { continue; }

                // Check OuterClothes & Bag 360° personal shields (read-only TryGet)
                ShieldRuntimeState? outer360 = TryGetRenderable360Slot(inv.GetItemInLimbSlot(InvSlotType.OuterClothes));
                ShieldRuntimeState? bag360 = TryGetRenderable360Slot(inv.GetItemInLimbSlot(InvSlotType.Bag));
                if (bag360 != null && ReferenceEquals(bag360, outer360))
                {
                    bag360 = null;
                }

                bool drawOuter360 = outer360 != null;
                bool drawBag360 = bag360 != null && (outer360 == null || allowDouble360);
                if (drawOuter360 || drawBag360)
                {
                    ShieldMath.OrientedBodyEnvelope bodyEnv = ResolvePersonal360Envelope(c, now);
                    bool dualStacked = drawOuter360 && drawBag360;

                    if (drawBag360)
                    {
                        DrawPersonal360Shield(
                            sb, c, bag360!, bodyEnv, now,
                            majorOffsetPx: 0f,
                            minorOffsetPx: 0f,
                            idleAlphaScale: dualStacked ? 0.78f : 1.0f);
                    }
                    if (drawOuter360)
                    {
                        DrawPersonal360Shield(
                            sb, c, outer360!, bodyEnv, now,
                            majorOffsetPx: dualStacked ? 9f : 0f,
                            minorOffsetPx: dualStacked ? 8f : 0f,
                            idleAlphaScale: 1.0f);
                    }
                }

                // Check Directional buckler / prosthetic arm shield(s) across all directional slots
                Item? rightHand = inv.GetItemInLimbSlot(InvSlotType.RightHand);
                Item? leftHand = inv.GetItemInLimbSlot(InvSlotType.LeftHand);

                ShieldRuntimeState? drawn0 = null, drawn1 = null, drawn2 = null;
                for (int s = 0; s < DirectionalRenderSlots.Length; s++)
                {
                    InvSlotType slot = DirectionalRenderSlots[s];
                    Item? slotItem = slot switch
                    {
                        InvSlotType.RightHand => rightHand,
                        InvSlotType.LeftHand => leftHand,
                        _ => inv.GetItemInLimbSlot(slot)
                    };
                    if (!TryGetRenderableDirectionalSlot(c, slotItem, slot, out var dirShield))
                    {
                        continue;
                    }
                    if (ReferenceEquals(dirShield, drawn0) || ReferenceEquals(dirShield, drawn1) || ReferenceEquals(dirShield, drawn2))
                    {
                        continue;
                    }
                    if (drawn0 == null) { drawn0 = dirShield; }
                    else if (drawn1 == null) { drawn1 = dirShield; }
                    else if (drawn2 == null) { drawn2 = dirShield; }

                    DrawPersonalDirectionalShield(sb, cam, c, dirShield, slot, now);
                }

                // Deployed foreground prosthetic weapons (single pass over CharacterList, tracking dark-core items for the overlay pass)
                if (rightHand != null && !rightHand.Removed && !rightHand.IsHidden &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: true))
                {
                    if (DrawDeployedProstheticWeaponInHand(sb, cam, c, rightHand, isRightHand: true, now))
                    {
                        hasDarkCore = true;
                        _darkCoreHandsScratch.Add(new DarkCoreHandDrawRef(c, rightHand, isRightHand: true));
                    }
                }

                if (leftHand != null && !leftHand.Removed && !leftHand.IsHidden && !ReferenceEquals(leftHand, rightHand) &&
                    !ShieldMath.ShouldRouteHeldProstheticToBackPass(isRightHand: false))
                {
                    if (DrawDeployedProstheticWeaponInHand(sb, cam, c, leftHand, isRightHand: false, now))
                    {
                        hasDarkCore = true;
                        _darkCoreHandsScratch.Add(new DarkCoreHandDrawRef(c, leftHand, isRightHand: false));
                    }
                }
            }

            return hasDarkCore;
        }

        private static ShieldRuntimeState? TryGetRenderable360Slot(Item? item)
        {
            if (item == null || item.Removed) { return null; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return null; }
            if (st.ShieldDef.Category != ShieldCategory.Personal360 || !st.IsOperational) { return null; }
            return st;
        }

        private static bool IsDirectionalShieldAimProjecting(Character character, ShieldRuntimeState state)
        {
            if (character == null || character.Removed || character.IsDead) { return false; }
            if (!state.ShieldDef.AutoActivateOnAim) { return true; }

            // Local controlled character & authoritative SP read live InputType.Aim for 0-latency feedback;
            // remote MP characters respect server-synced aegis_state bit 9 (IsAimProjecting) without clobbering.
            if (ReferenceEquals(character, Character.Controlled) || AegisShieldsMod.IsAuthoritative)
            {
                return ShieldControlDispatcher.IsCharacterAiming(character);
            }
            return state.IsAimProjecting || ShieldControlDispatcher.IsCharacterAiming(character);
        }

        private bool TryGetRenderableDirectionalSlot(Character character, Item? item, InvSlotType slot, out ShieldRuntimeState state)
        {
            state = null!;
            if (item == null || item.Removed) { return false; }
            if (!ShieldStateStore.TryGet(item, out var st) || st == null) { return false; }
            if (st.ShieldDef.Category != ShieldCategory.PersonalDirectional ||
                !st.IsOperational ||
                !PersonalShieldManager.IsValidActiveEquipSlot(st.ShieldDef, slot))
            {
                return false;
            }
            if (!IsDirectionalShieldAimProjecting(character, st))
            {
                bool isRetractingBuckler =
                    st.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisDirectional, StringComparison.OrdinalIgnoreCase) &&
                    _bucklerAnimStates.TryGetValue(item.ID, out BucklerAnimState bAnim) &&
                    bAnim.DeployProgress > 0.01f;
                if (!isRetractingBuckler)
                {
                    return false;
                }
            }
            state = st;
            return true;
        }

        private void DrawPersonalDirectionalShield(SpriteBatch sb, Camera cam, Character character, ShieldRuntimeState state, InvSlotType equippedSlot, double now)
        {
            bool isProsthetic = state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisProsthetic, StringComparison.OrdinalIgnoreCase);
            if (isProsthetic)
            {
                DrawPersonalProstheticArc(sb, character, state, equippedSlot, now);
            }
            else
            {
                DrawPersonalStraightBarrier(sb, cam, character, state, now);
            }
        }

        private static void ResolveBucklerWorldBasis(
            Character character,
            ShieldRuntimeState state,
            out Vector2 shieldWorld,
            out Vector2 worldFwd,
            out Vector2 worldEdge,
            out float scaleRatio)
        {
            Item? item = state.Item;
            float scale = item != null ? Math.Max(0.1f, item.Scale) : 0.5f;
            scaleRatio = scale / 0.5f;

            if (item?.body != null && item.body.Enabled)
            {
                shieldWorld = item.body.DrawPosition;
                ShieldMath.ComputeStraightBarrierBasis(item.body.DrawRotation, item.body.Dir, out worldFwd, out worldEdge);
            }
            else
            {
                float facingDeg = ResolveCharacterFacingDeg(character, state);
                float aimRad = facingDeg * ShieldMath.DegToRad;
                worldFwd = new Vector2(MathF.Cos(aimRad), MathF.Sin(aimRad));
                worldEdge = new Vector2(-worldFwd.Y, worldFwd.X);
                shieldWorld = character.DrawPosition + worldFwd * 52f;
            }
        }

        /// <summary>
        /// Smooth C-infinity convex bow curve matching exact hardware clearance and full-span sweep:
        /// center apex +26 px -&gt; hardware shoulders (+37 px) ~+19.1 px -&gt; wing tips (+94 px) +13 px.
        /// </summary>
        private static float EvaluateBucklerBowForward(float absS, float fullBarrierHalfH, float scaleRatio)
        {
            float u = fullBarrierHalfH > 1e-3f ? Math.Clamp(absS / fullBarrierHalfH, 0f, 1f) : 0f;
            const float k = 5.2f;
            const float invEnd = 1f / (1f + k);
            const float invNorm = 1f / (1f - invEnd);
            float g = (1f / (1f + k * u * u) - invEnd) * invNorm;
            float apex = BucklerBowApexForwardPx * scaleRatio;
            float tip = BucklerBowTipForwardPx * scaleRatio;
            return tip + (apex - tip) * g;
        }

        private static float ComputeBucklerLongitudinalEnvelope(float absS, float physHalfH, float activeHalfH)
        {
            float corePlateau = Math.Min(physHalfH * 1.14f, activeHalfH * 0.75f);
            if (absS <= corePlateau)
            {
                return 1f;
            }
            float wingSpan = Math.Max(1f, activeHalfH - corePlateau);
            float t = Math.Clamp((absS - corePlateau) / wingSpan, 0f, 1f);
            float sm = SmoothStep(1f, 0f, t);
            return sm * MathF.Pow(Math.Max(1e-4f, sm), 0.15f);
        }

        private static float ComputeBucklerImpactLobe(float s, float hitS, float hitBoost, float halfSpanPx = 32f)
        {
            if (hitBoost <= 0.001f || halfSpanPx <= 1f) { return 0f; }
            float dist = MathF.Abs(s - hitS);
            if (dist >= halfSpanPx) { return 0f; }
            float c = MathF.Cos((dist / halfSpanPx) * MathHelper.PiOver2);
            return c * c * hitBoost;
        }

        private static BucklerPalette ApplyBaroHardlightPalette(ShieldRuntimeState state, ushort itemId, double now)
        {
            float pct = state.NormalizedCharge;
            Color nomUnder = new Color(12, 34, 48, 255);
            Color nomOuter = new Color(62, 168, 198, 255);
            Color nomBody = new Color(104, 212, 224, 255);
            Color nomCrest = new Color(208, 246, 252, 255);

            Color under;
            Color outer;
            Color body;
            Color crest;
            float alphaMult = 1.0f;
            float tremorAmp = 0f;
            float sputter = 1.0f;

            if (pct < 0.15f)
            {
                under = new Color(48, 12, 16, 255);
                outer = new Color(196, 42, 52, 255);
                body = new Color(224, 58, 68, 255);
                crest = new Color(255, 198, 198, 255);
                tremorAmp = 1.35f;

                // Unstable critical sputter + erratic partial dropouts (still legible for combat)
                uint dropStep = (uint)(now * 16.0);
                float r = 0.5f + 0.5f * HashSignedUnit(unchecked(((uint)itemId * 2246822519u) ^ (dropStep * 2654435761u)));
                sputter = r < 0.22f ? 0.36f : (0.72f + 0.28f * (0.5f + 0.5f * MathF.Sin((float)(now * 24.0))));
                alphaMult = sputter;
            }
            else if (pct < 0.40f)
            {
                float t = (pct - 0.15f) / 0.25f;
                float blend = t * 0.55f;
                under = Color.Lerp(new Color(42, 22, 10, 255), nomUnder, blend);
                outer = Color.Lerp(new Color(215, 118, 36, 255), nomOuter, blend);
                body = Color.Lerp(new Color(235, 142, 52, 255), nomBody, blend);
                crest = Color.Lerp(new Color(255, 224, 178, 255), nomCrest, blend);
                tremorAmp = MathHelper.Lerp(0.85f, 0.25f, t);
            }
            else
            {
                under = nomUnder;
                outer = nomOuter;
                body = nomBody;
                crest = nomCrest;
            }

            if (state.OverchargeMode)
            {
                outer = Color.Lerp(outer, nomCrest, 0.18f);
                body = Color.Lerp(body, nomCrest, 0.24f);
                alphaMult *= 1.12f;
            }

            double hitAge = now - state.LastHitTime;
            float hitBoost = hitAge < 0.50 ? (float)Math.Clamp(1.0 - hitAge / 0.50, 0.0, 1.0) : 0f;
            if (hitBoost > 0f)
            {
                body = Color.Lerp(body, nomCrest, hitBoost * 0.30f);
            }

            return new BucklerPalette(under, outer, body, crest, alphaMult, hitBoost, tremorAmp, sputter);
        }

        private static void BuildBucklerBowSamples(
            Vector2 shieldDrawPos,
            Vector2 forwardDraw,
            Vector2 edgeAxisDraw,
            float physHalfH,
            float fullBarrierHalfH,
            float scaleRatio,
            float deployProgress,
            float hitS,
            bool hasHit,
            in BucklerPalette pal,
            ushort itemId,
            double now,
            Span<Vector2> spinePts,
            Span<Vector2> normals,
            Span<float> sCoords,
            Span<float> envWeights,
            Span<float> hitLobes,
            Span<float> shimmer)
        {
            float unfurl = EaseOutCubic(Math.Clamp(deployProgress, 0f, 1f));
            float activeHalfH = MathHelper.Lerp(physHalfH * 0.65f, fullBarrierHalfH, unfurl);
            float bowPush = MathHelper.Lerp(0.45f, 1.0f, unfurl);
            float bezelFloor = 14.5f * scaleRatio;

            uint tremorStep = (uint)(now * 18.0);
            uint tremorSalt = unchecked(((uint)itemId * 747796405u) ^ (tremorStep * 2654435761u));

            for (int i = 0; i < BucklerBowVertCount; i++)
            {
                float frac = (float)i / BucklerBowSegments; // 0 (bottom) -> 1 (top)
                float s = MathHelper.Lerp(-activeHalfH, activeHalfH, frac);
                float absS = MathF.Abs(s);

                float fullBow = EvaluateBucklerBowForward(absS, fullBarrierHalfH, scaleRatio);
                float fwdDist = MathHelper.Lerp(bezelFloor, fullBow, bowPush);

                // Subtle organic wave breathing + low-HP tremor
                float env = ComputeBucklerLongitudinalEnvelope(absS, physHalfH, activeHalfH);
                float wave1 = MathF.Sin(s * 0.085f - (float)(now * 4.2));
                float wave2 = MathF.Sin(s * 0.165f + (float)(now * 6.8) + itemId * 0.5f);
                float combinedWave = 0.5f + 0.5f * (wave1 * 0.65f + wave2 * 0.35f);

                float tremor = pal.TremorAmpPx > 0.01f
                    ? HashSignedUnit(unchecked(tremorSalt ^ ((uint)i * 2246822519u))) * pal.TremorAmpPx * env
                    : 0f;

                float lobe = hasHit ? ComputeBucklerImpactLobe(s, hitS, pal.HitBoost, 32f * scaleRatio) : 0f;
                float impactFlex = lobe * 1.4f * scaleRatio;

                sCoords[i] = s;
                spinePts[i] = shieldDrawPos + forwardDraw * (fwdDist + tremor + impactFlex) + edgeAxisDraw * s;
                envWeights[i] = env;
                hitLobes[i] = lobe;
                shimmer[i] = 0.84f + 0.16f * combinedWave;
            }

            // Compute smooth outward unit normals perpendicular to the curved bow (always facing forwardDraw hemisphere)
            for (int i = 0; i < BucklerBowVertCount; i++)
            {
                Vector2 tangent = i == 0
                    ? (spinePts[1] - spinePts[0])
                    : (i == BucklerBowSegments
                        ? (spinePts[i] - spinePts[i - 1])
                        : (spinePts[i + 1] - spinePts[i - 1]));

                float tLen = tangent.Length();
                if (tLen > 1e-4f)
                {
                    Vector2 n = new Vector2(-tangent.Y / tLen, tangent.X / tLen);
                    if (Vector2.Dot(n, forwardDraw) < 0f) { n = -n; }
                    normals[i] = n;
                }
                else
                {
                    normals[i] = forwardDraw;
                }
            }
        }

        private void DrawSingleBucklerUnderVeil(
            SpriteBatch sb,
            Character character,
            ShieldRuntimeState state,
            float deployProgress,
            double now)
        {
            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex == null) { return; }

            ResolveBucklerWorldBasis(character, state, out Vector2 shieldWorld, out Vector2 worldFwd, out Vector2 worldEdge, out float scaleRatio);
            Vector2 shieldDrawPos = WorldToDraw(shieldWorld);
            Vector2 forwardDraw = new Vector2(worldFwd.X, -worldFwd.Y);
            Vector2 edgeAxisDraw = new Vector2(worldEdge.X, -worldEdge.Y);

            float scale = state.Item != null ? Math.Max(0.1f, state.Item.Scale) : 0.5f;
            float physHalfH = BucklerPhysicalHalfHPx * scaleRatio;
            float fullBarrierHalfH = (ShieldMath.AegisStraightBarrierSpriteHeightPx * scale * 0.5f - 4f) + ShieldMath.AegisStraightBarrierWingExtPx;
            ushort itemId = state.Item?.ID ?? 0;

            BucklerPalette pal = ApplyBaroHardlightPalette(state, itemId, now);
            float deployAlpha = SmoothStep(0f, 0.25f, deployProgress);

            bool hasHit = pal.HitBoost > 0.01f && state.LastHitWorldPos != Vector2.Zero;
            float hitS = 0f;
            if (hasHit)
            {
                Vector2 hitRel = WorldToDraw(state.LastHitWorldPos) - shieldDrawPos;
                hitS = Math.Clamp(Vector2.Dot(hitRel, edgeAxisDraw), -fullBarrierHalfH, fullBarrierHalfH);
            }

            Span<Vector2> spinePts = stackalloc Vector2[BucklerBowVertCount];
            Span<Vector2> normals = stackalloc Vector2[BucklerBowVertCount];
            Span<float> sCoords = stackalloc float[BucklerBowVertCount];
            Span<float> envWeights = stackalloc float[BucklerBowVertCount];
            Span<float> hitLobes = stackalloc float[BucklerBowVertCount];
            Span<float> shimmer = stackalloc float[BucklerBowVertCount];

            BuildBucklerBowSamples(
                shieldDrawPos, forwardDraw, edgeAxisDraw,
                physHalfH, fullBarrierHalfH, scaleRatio,
                deployProgress, hitS, hasHit, in pal, itemId, now,
                spinePts, normals, sCoords, envWeights, hitLobes, shimmer);

            // Smoked marine-slate contrast backing strictly beneath the additive glow (CW-winding guarded for CullCounterClockwise)
            float veilPeak = Math.Clamp((0.25f + pal.HitBoost * 0.06f) * deployAlpha * Math.Min(1.05f, pal.AlphaMult), 0f, 0.34f);
            DrawCurvedRibbonTwoBand(
                sb,
                whiteTex,
                spinePts,
                normals,
                sCoords,
                envWeights,
                hitLobes,
                innerOffset: -8.5f * scaleRatio,
                outerOffset: 5.5f * scaleRatio,
                baseTint: pal.UnderVeilRgb,
                flashTint: pal.UnderVeilRgb,
                peakAlpha: veilPeak,
                lobeAlphaBoost: 0.04f * deployAlpha,
                flashLerpScale: 0f,
                useLocalUv: false,
                invTile: 0f,
                uScroll: 0f,
                vScroll: 0f,
                ensureCwWinding: true,
                layerDepth: 0.060f);
        }

        private void DrawPersonalStraightBarrier(SpriteBatch sb, Camera cam, Character character, ShieldRuntimeState state, double now)
        {
            float deployProgress = ResolveBucklerDeployProgress(character, state);
            if (deployProgress <= 0.01f) { return; }

            ResolveBucklerWorldBasis(character, state, out Vector2 shieldWorld, out Vector2 worldFwd, out Vector2 worldEdge, out float scaleRatio);
            Vector2 shieldDrawPos = WorldToDraw(shieldWorld);
            Vector2 forwardDraw = new Vector2(worldFwd.X, -worldFwd.Y);
            Vector2 edgeAxisDraw = new Vector2(worldEdge.X, -worldEdge.Y);

            float scale = state.Item != null ? Math.Max(0.1f, state.Item.Scale) : 0.5f;
            float physHalfH = BucklerPhysicalHalfHPx * scaleRatio;
            float fullBarrierHalfH = (ShieldMath.AegisStraightBarrierSpriteHeightPx * scale * 0.5f - 4f) + ShieldMath.AegisStraightBarrierWingExtPx;
            ushort itemId = state.Item?.ID ?? 0;

            BucklerPalette pal = ApplyBaroHardlightPalette(state, itemId, now);
            float deployAlpha = SmoothStep(0f, 0.25f, deployProgress);
            float breath = 0.90f + 0.10f * (0.5f + 0.5f * MathF.Sin((float)(now * 2.4)));

            bool hasHit = pal.HitBoost > 0.01f && state.LastHitWorldPos != Vector2.Zero;
            float hitS = 0f;
            if (hasHit)
            {
                Vector2 hitRel = WorldToDraw(state.LastHitWorldPos) - shieldDrawPos;
                hitS = Math.Clamp(Vector2.Dot(hitRel, edgeAxisDraw), -fullBarrierHalfH, fullBarrierHalfH);

                // Subtle localized heat-refraction shimmer on fresh deflection impacts
                if (pal.HitBoost > 0.55f)
                {
                    float distStr = ((pal.HitBoost - 0.55f) / 0.45f) * 0.022f;
                    SubmitPositionalDistortion(cam, state.LastHitWorldPos, distStr, 44f * scaleRatio);
                }
            }

            Span<Vector2> spinePts = stackalloc Vector2[BucklerBowVertCount];
            Span<Vector2> normals = stackalloc Vector2[BucklerBowVertCount];
            Span<float> sCoords = stackalloc float[BucklerBowVertCount];
            Span<float> envWeights = stackalloc float[BucklerBowVertCount];
            Span<float> hitLobes = stackalloc float[BucklerBowVertCount];
            Span<float> shimmer = stackalloc float[BucklerBowVertCount];

            BuildBucklerBowSamples(
                shieldDrawPos, forwardDraw, edgeAxisDraw,
                physHalfH, fullBarrierHalfH, scaleRatio,
                deployProgress, hitS, hasHit, in pal, itemId, now,
                spinePts, normals, sCoords, envWeights, hitLobes, shimmer);

            // Pass 1a: Soft atmospheric marine-teal outer halo along the curved bow
            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex != null)
            {
                float hazePeak = Math.Clamp((0.15f * breath + pal.HitBoost * 0.16f) * pal.AlphaMult * deployAlpha, 0.02f, 0.52f);
                DrawCurvedRibbonTwoBand(
                    sb,
                    whiteTex,
                    spinePts,
                    normals,
                    sCoords,
                    envWeights,
                    hitLobes,
                    innerOffset: -9.5f * scaleRatio,
                    outerOffset: 14.0f * scaleRatio,
                    baseTint: pal.OuterHazeRgb,
                    flashTint: pal.CrestHotRgb,
                    peakAlpha: hazePeak,
                    lobeAlphaBoost: 0.24f * pal.AlphaMult * deployAlpha,
                    flashLerpScale: 0.40f,
                    useLocalUv: false,
                    invTile: 0f,
                    uScroll: 0f,
                    vScroll: 0f,
                    ensureCwWinding: false,
                    layerDepth: 0.056f);
            }

            // Pass 1b: Painterly marbled plasma + weathered micro-etch hardlight field ribbon (graceful fallback to hex_grid)
            Texture2D? fieldTex = (_hardlightFieldTexture is { IsDisposed: false } hf)
                ? hf
                : (_hexGridTexture is { IsDisposed: false } hg ? hg : null);
            if (fieldTex != null)
            {
                float fieldPeak = Math.Clamp((0.40f * breath + pal.HitBoost * 0.24f) * pal.AlphaMult * deployAlpha, 0.05f, 0.82f);
                DrawCurvedRibbonTwoBand(
                    sb,
                    fieldTex,
                    spinePts,
                    normals,
                    sCoords,
                    envWeights,
                    hitLobes,
                    innerOffset: -8.5f * scaleRatio,
                    outerOffset: 12.0f * scaleRatio,
                    baseTint: pal.BodyPlasmaRgb,
                    flashTint: pal.CrestHotRgb,
                    peakAlpha: fieldPeak,
                    lobeAlphaBoost: 0.36f * pal.AlphaMult * deployAlpha,
                    flashLerpScale: 0.55f,
                    useLocalUv: true,
                    invTile: 1f / 112f,
                    uScroll: (float)(now * 0.12),
                    vScroll: (float)(now * 0.03),
                    ensureCwWinding: false,
                    layerDepth: 0.052f);
            }

            // Pass 2: Tapered harmonic leading deflection crest + tight incandescent inner core (ZERO raw DrawLine!)
            if (whiteTex != null)
            {
                Span<float> outerCrestHalfW = stackalloc float[BucklerBowVertCount];
                Span<float> innerCoreHalfW = stackalloc float[BucklerBowVertCount];
                float activeHalfH = MathF.Max(1f, MathF.Abs(sCoords[BucklerBowSegments]));

                for (int i = 0; i < BucklerBowVertCount; i++)
                {
                    float absS = MathF.Abs(sCoords[i]);
                    float u = Math.Clamp(absS / activeHalfH, 0f, 1f);
                    // Smooth taper: 2.4 px center -> ~1.6 px hardware shoulders -> 0.0 px wing tips
                    float widthCurve = MathF.Pow(Math.Max(0f, 1f - u * u), 0.72f);
                    float hw = (2.4f * widthCurve + hitLobes[i] * 1.15f) * scaleRatio * (0.90f + 0.10f * shimmer[i]);
                    outerCrestHalfW[i] = hw;
                    innerCoreHalfW[i] = hw * 0.42f;
                }

                float crestAlpha = Math.Clamp((0.50f * breath + pal.HitBoost * 0.26f) * pal.AlphaMult * deployAlpha, 0.08f, 0.90f);
                DrawCurvedTaperedCrestRibbon(
                    sb,
                    whiteTex,
                    spinePts,
                    normals,
                    outerCrestHalfW,
                    envWeights,
                    hitLobes,
                    shimmer,
                    baseTint: pal.BodyPlasmaRgb,
                    flashTint: pal.CrestHotRgb,
                    baseAlpha: crestAlpha,
                    lobeAlphaBoost: 0.36f * pal.AlphaMult * deployAlpha,
                    flashLerpScale: 0.65f,
                    layerDepth: 0.048f);

                float hotAlpha = Math.Clamp((0.36f * breath + pal.HitBoost * 0.30f) * pal.AlphaMult * deployAlpha, 0.05f, 0.88f);
                DrawCurvedTaperedCrestRibbon(
                    sb,
                    whiteTex,
                    spinePts,
                    normals,
                    innerCoreHalfW,
                    envWeights,
                    hitLobes,
                    shimmer,
                    baseTint: pal.CrestHotRgb,
                    flashTint: Color.White,
                    baseAlpha: hotAlpha,
                    lobeAlphaBoost: 0.42f * pal.AlphaMult * deployAlpha,
                    flashLerpScale: 0.75f,
                    layerDepth: 0.046f);
            }

            // Pass 3: Hardware emitter focusing cones, central slot fan, real hardware cap flares & micro-arcs
            DrawBucklerEmitterAnchors(
                sb,
                shieldDrawPos,
                forwardDraw,
                edgeAxisDraw,
                spinePts,
                sCoords,
                physHalfH,
                fullBarrierHalfH,
                scaleRatio,
                deployProgress,
                deployAlpha,
                breath,
                hitS,
                hasHit,
                in pal,
                itemId,
                now);
        }

        private void DrawBucklerEmitterAnchors(
            SpriteBatch sb,
            Vector2 shieldDrawPos,
            Vector2 forwardDraw,
            Vector2 edgeAxisDraw,
            ReadOnlySpan<Vector2> spinePts,
            ReadOnlySpan<float> sCoords,
            float physHalfH,
            float fullBarrierHalfH,
            float scaleRatio,
            float deployProgress,
            float deployAlpha,
            float breath,
            float hitS,
            bool hasHit,
            in BucklerPalette pal,
            ushort itemId,
            double now)
        {
            float capFront = BucklerCapFrontPx * scaleRatio;
            float capHalfH = BucklerCapAnchorHalfHPx * scaleRatio;
            float coreFront = BucklerCoreSlotFrontPx * scaleRatio;
            float coreHalfH = BucklerCoreSlotHalfHPx * scaleRatio;

            Vector2 topCap = shieldDrawPos + forwardDraw * capFront + edgeAxisDraw * capHalfH;
            Vector2 botCap = shieldDrawPos + forwardDraw * capFront - edgeAxisDraw * capHalfH;
            Vector2 coreCenter = shieldDrawPos + forwardDraw * coreFront;

            float unfurl = EaseOutCubic(Math.Clamp(deployProgress, 0f, 1f));
            float bowPush = MathHelper.Lerp(0.45f, 1.0f, unfurl);
            float bezelFloor = 14.5f * scaleRatio;

            float shoulderS = Math.Min(42f * scaleRatio, MathF.Abs(sCoords[BucklerBowSegments]) * 0.85f);
            float shoulderFwd = MathHelper.Lerp(bezelFloor, EvaluateBucklerBowForward(shoulderS, fullBarrierHalfH, scaleRatio), bowPush) - 2.0f * scaleRatio;
            Vector2 topShoulderInner = shieldDrawPos + forwardDraw * shoulderFwd + edgeAxisDraw * shoulderS;
            Vector2 botShoulderInner = shieldDrawPos + forwardDraw * shoulderFwd - edgeAxisDraw * shoulderS;

            float centerInnerFwd = MathHelper.Lerp(bezelFloor, EvaluateBucklerBowForward(0f, fullBarrierHalfH, scaleRatio), bowPush) - 3.5f * scaleRatio;
            Vector2 centerBowInner = shieldDrawPos + forwardDraw * centerInnerFwd;

            Texture2D? whiteTex = GUI.WhiteTexture;
            if (whiteTex != null)
            {
                // 3a. Soft translucent projection fan emerging from the buckler's glowing central cyan slot
                float fanAlpha = Math.Clamp((0.15f * breath + pal.HitBoost * 0.14f) * pal.AlphaMult * deployAlpha, 0.02f, 0.36f);
                DrawFeatheredEmitterCone(
                    sb,
                    whiteTex,
                    coreCenter,
                    centerBowInner,
                    startHalfW: coreHalfH * 0.92f,
                    endHalfW: physHalfH * 0.96f,
                    startTint: pal.OuterHazeRgb,
                    endTint: pal.BodyPlasmaRgb,
                    startAlpha: fanAlpha,
                    endAlpha: fanAlpha * 0.32f,
                    layerDepth: 0.054f);

                // 3b. Top & bottom chamfered focusing cones + core anchor filaments from real hardware emitter caps
                float coneAlpha = Math.Clamp((0.26f * breath + pal.HitBoost * 0.22f) * pal.AlphaMult * deployAlpha, 0.04f, 0.56f);
                DrawFeatheredEmitterCone(
                    sb,
                    whiteTex,
                    topCap,
                    topShoulderInner,
                    startHalfW: 2.2f * scaleRatio,
                    endHalfW: 7.0f * scaleRatio,
                    startTint: pal.BodyPlasmaRgb,
                    endTint: pal.OuterHazeRgb,
                    startAlpha: coneAlpha,
                    endAlpha: coneAlpha * 0.25f,
                    layerDepth: 0.049f);
                DrawFeatheredEmitterCone(
                    sb,
                    whiteTex,
                    botCap,
                    botShoulderInner,
                    startHalfW: 2.2f * scaleRatio,
                    endHalfW: 7.0f * scaleRatio,
                    startTint: pal.BodyPlasmaRgb,
                    endTint: pal.OuterHazeRgb,
                    startAlpha: coneAlpha,
                    endAlpha: coneAlpha * 0.25f,
                    layerDepth: 0.049f);

                // Tight luminous emitter filament cores inside each focusing cone
                float filAlpha = Math.Clamp((0.40f * breath + pal.HitBoost * 0.28f) * pal.AlphaMult * deployAlpha, 0.06f, 0.78f);
                DrawFeatheredEmitterCone(
                    sb,
                    whiteTex,
                    topCap,
                    topShoulderInner,
                    startHalfW: 0.95f * scaleRatio,
                    endHalfW: 1.65f * scaleRatio,
                    startTint: pal.CrestHotRgb,
                    endTint: pal.BodyPlasmaRgb,
                    startAlpha: filAlpha,
                    endAlpha: filAlpha * 0.35f,
                    layerDepth: 0.045f);
                DrawFeatheredEmitterCone(
                    sb,
                    whiteTex,
                    botCap,
                    botShoulderInner,
                    startHalfW: 0.95f * scaleRatio,
                    endHalfW: 1.65f * scaleRatio,
                    startTint: pal.CrestHotRgb,
                    endTint: pal.BodyPlasmaRgb,
                    startAlpha: filAlpha,
                    endAlpha: filAlpha * 0.35f,
                    layerDepth: 0.045f);

                // 3c. Deterministic 3-segment micro-arcs flickering between physical emitter lips & inner bow spine
                float arcHz = (pal.HitBoost > 0.05f || pal.TremorAmpPx > 0.2f) ? 20f : 13f;
                uint arcStep = (uint)(now * arcHz);
                float arcDuty = pal.HitBoost > 0.05f ? 0.85f : (pal.TremorAmpPx > 0.2f ? 0.62f : 0.26f);
                if (pal.SputterScale < 0.5f) { arcDuty *= 0.35f; }

                for (int side = -1; side <= 1; side += 2)
                {
                    uint seed = unchecked(((uint)itemId * 747796405u) ^ (arcStep * 2654435761u) ^ (side > 0 ? 0x9E3779B9u : 0x517CC1B7u));
                    float gate = 0.5f + 0.5f * HashSignedUnit(seed);
                    if (gate > arcDuty) { continue; }

                    Vector2 aStart = side > 0 ? topCap : botCap;
                    Vector2 aEnd = side > 0 ? topShoulderInner : botShoulderInner;
                    Vector2 aDir = aEnd - aStart;
                    float aLen = aDir.Length();
                    if (aLen < 1.5f) { continue; }
                    Vector2 aPerp = new Vector2(-aDir.Y / aLen, aDir.X / aLen);

                    float j1 = HashSignedUnit(unchecked(seed ^ 0xA511E9B3u)) * (2.6f * scaleRatio);
                    float j2 = HashSignedUnit(unchecked(seed ^ 0x63D83595u)) * (2.6f * scaleRatio);
                    Vector2 m1 = Vector2.Lerp(aStart, aEnd, 0.34f) + aPerp * j1;
                    Vector2 m2 = Vector2.Lerp(aStart, aEnd, 0.68f) + aPerp * j2;

                    float arcAlpha = Math.Clamp((0.56f + pal.HitBoost * 0.30f) * pal.AlphaMult * deployAlpha, 0.10f, 0.90f);
                    Color arcOuterCol = WithAdditiveAlpha(pal.BodyPlasmaRgb, arcAlpha * 0.65f);
                    Color arcCoreCol = WithAdditiveAlpha(pal.CrestHotRgb, arcAlpha);

                    DrawDepthLine(sb, aStart, m1, arcOuterCol, 2.2f * scaleRatio, 0.044f);
                    DrawDepthLine(sb, m1, m2, arcOuterCol, 2.0f * scaleRatio, 0.044f);
                    DrawDepthLine(sb, m2, aEnd, arcOuterCol, 1.8f * scaleRatio, 0.044f);

                    DrawDepthLine(sb, aStart, m1, arcCoreCol, 0.95f * scaleRatio, 0.043f);
                    DrawDepthLine(sb, m1, m2, arcCoreCol, 0.85f * scaleRatio, 0.043f);
                    DrawDepthLine(sb, m2, aEnd, arcCoreCol, 0.75f * scaleRatio, 0.043f);
                }
            }

            // 3d. Tight emitter-cap blooms anchored right on the REAL physical top/bottom hardware vents + hit glint on curved bow
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float capPulse = 0.5f + 0.5f * MathF.Sin((float)(now * 5.5 + itemId * 0.4));
                float capScale = (0.125f + 0.018f * capPulse + pal.HitBoost * 0.055f) * scaleRatio;
                Color capOuter = WithAdditiveAlpha(pal.BodyPlasmaRgb, Math.Clamp((0.46f + pal.HitBoost * 0.25f) * pal.AlphaMult * deployAlpha, 0.06f, 0.82f));
                Color capCore = WithAdditiveAlpha(pal.CrestHotRgb, Math.Clamp((0.52f + pal.HitBoost * 0.28f) * pal.AlphaMult * deployAlpha, 0.06f, 0.88f));

                sb.Draw(atlasTex, topCap, RectGlowFlare, capOuter, 0f, AtlasFxOrigin, capScale, SpriteEffects.None, 0.042f);
                sb.Draw(atlasTex, botCap, RectGlowFlare, capOuter, 0f, AtlasFxOrigin, capScale, SpriteEffects.None, 0.042f);
                sb.Draw(atlasTex, topCap, RectGlowFlare, capCore, 0f, AtlasFxOrigin, capScale * 0.48f, SpriteEffects.None, 0.041f);
                sb.Draw(atlasTex, botCap, RectGlowFlare, capCore, 0f, AtlasFxOrigin, capScale * 0.48f, SpriteEffects.None, 0.041f);

                if (hasHit)
                {
                    // Place deflection glint cleanly on the curved bow surface at hitS
                    float activeHalfH = MathF.Max(1f, MathF.Abs(sCoords[BucklerBowSegments]));
                    float clampedHitS = Math.Clamp(hitS, -activeHalfH, activeHalfH);
                    float uHit = (clampedHitS + activeHalfH) / (2f * activeHalfH);
                    float idxF = Math.Clamp(uHit * BucklerBowSegments, 0f, BucklerBowSegments);
                    int i0 = Math.Min((int)idxF, BucklerBowSegments - 1);
                    float frac = idxF - i0;
                    Vector2 glintPos = Vector2.Lerp(spinePts[i0], spinePts[i0 + 1], frac);

                    Color flashCol = WithAdditiveAlpha(Color.Lerp(pal.CrestHotRgb, Color.White, 0.45f), Math.Clamp(pal.HitBoost * 0.90f * deployAlpha, 0f, 0.96f));
                    sb.Draw(atlasTex, glintPos, RectGlowFlare, flashCol, -(float)(now * 2.2), AtlasFxOrigin, (0.24f + pal.HitBoost * 0.14f) * scaleRatio, SpriteEffects.None, 0.038f);
                }
            }
        }

        private void DrawPersonalProstheticArc(SpriteBatch sb, Character character, ShieldRuntimeState state, InvSlotType equippedSlot, double now)
        {
            bool isRight = equippedSlot == InvSlotType.RightHandProsthetic;
            LimbType forearmType = isRight ? LimbType.RightForearm : LimbType.LeftForearm;
            LimbType handType = isRight ? LimbType.RightHand : LimbType.LeftHand;

            Vector2 charWorld = character.DrawPosition;
            Vector2 baseEmitterWorld = charWorld;
            if (character.AnimController is { SimplePhysicsEnabled: false } anim)
            {
                var forearm = anim.GetLimb(forearmType, excludeSevered: true);
                var hand = anim.GetLimb(handType, excludeSevered: true);

                bool hasForearm = forearm != null && !forearm.Removed && !forearm.IsSevered && forearm.body != null;
                bool hasHand = hand != null && !hand.Removed && !hand.IsSevered && hand.body != null;

                Vector2 candidate = baseEmitterWorld;
                if (hasForearm && hasHand)
                {
                    candidate = Vector2.Lerp(forearm!.DrawPosition, hand!.DrawPosition, 0.35f);
                }
                else if (hasForearm)
                {
                    candidate = forearm!.DrawPosition;
                }
                else if (hasHand)
                {
                    candidate = hand!.DrawPosition;
                }

                if (float.IsFinite(candidate.X) && float.IsFinite(candidate.Y) &&
                    Vector2.DistanceSquared(candidate, charWorld) <= 220f * 220f)
                {
                    baseEmitterWorld = candidate;
                }
            }

            float facingDeg;
            if (ReferenceEquals(character, Character.Controlled) || AegisShieldsMod.IsAuthoritative)
            {
                Vector2 cursorWorld = character.CursorWorldPosition;
                Vector2 cursorDelta = cursorWorld - charWorld;
                facingDeg = float.IsFinite(cursorWorld.X) && float.IsFinite(cursorWorld.Y) && cursorDelta.LengthSquared() > 4f
                    ? ShieldMath.VectorToAngleDeg(cursorDelta)
                    : ResolveCharacterFacingDeg(character, state);
            }
            else
            {
                facingDeg = ResolveCharacterFacingDeg(character, state);
            }

            Vector2 aimDir = ShieldMath.AngleDegToVector(facingDeg);
            Vector2 emitterWorld = baseEmitterWorld + aimDir * ProstheticEmitterForwardOffsetPx;
            Vector2 arcCenterWorld = ShieldMath.ComputeProstheticArcCenter(charWorld, aimDir);
            Vector2 emitterDraw = WorldToDraw(emitterWorld);
            Vector2 arcCenterDraw = WorldToDraw(arcCenterWorld);
            float arcDeg = Math.Clamp(state.ShieldDef.ArcWidthDegrees, 30f, 359f);

            float outerR = state.ShieldDef.RadiusPx > 1f ? state.ShieldDef.RadiusPx : ProstheticDefaultRadiusPx;
            float bandWidth = Math.Clamp(outerR * (1f - ProstheticArcInnerRatio), 18f, 38f);
            float innerR = Math.Max(16f, outerR - bandWidth);
            float outerFeather = Math.Clamp(outerR * ProstheticArcFeatherRatio, 8f, 18f);

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.60f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.4));

            float impactAngleDeg = state.LastImpactAngleDeg;
            bool hasLocalizedHit = hitBoost > 0.01f && state.LastHitWorldPos != Vector2.Zero;
            if (hasLocalizedHit)
            {
                Vector2 hitDelta = state.LastHitWorldPos - arcCenterWorld;
                if (hitDelta.LengthSquared() >= 1e-4f)
                {
                    float rawHitDeg = ShieldMath.VectorToAngleDeg(hitDelta);
                    float halfArc = arcDeg * 0.5f;
                    impactAngleDeg = ShieldMath.NormalizeAngleDeg(
                        facingDeg + Math.Clamp(ShieldMath.DeltaAngleDeg(rawHitDeg, facingDeg), -halfArc, halfArc));
                }
            }

            float crestBaseAlpha = Math.Clamp((0.42f * breath + hitBoost * 0.34f) * alphaMult, 0.12f, 0.96f);

            // 1, 2 & 4. 3-stop mist + hex lattice + angular-tapered crest
            DrawThreeStopCircularArc(
                sb, arcCenterDraw, innerR, outerR,
                outerFeather: outerFeather,
                hexOuterFeatherScale: 0.80f,
                facingDegWorld: facingDeg,
                arcWidthDeg: arcDeg,
                segments: 28,
                endpointFeatherFrac: 0.16f,
                tint, flashTint,
                mistBasePeak: Math.Clamp((0.14f * breath + hitBoost * 0.22f) * alphaMult, 0.04f, 0.72f),
                mistLobeBoost: 0.28f * alphaMult,
                hexBasePeak: Math.Clamp((0.20f * breath + hitBoost * 0.26f) * alphaMult, 0.05f, 0.84f),
                hexLobeBoost: 0.34f * alphaMult,
                crestBaseAlpha: crestBaseAlpha,
                crestLobeBoost: 0.36f * alphaMult,
                impactAngleDeg: impactAngleDeg,
                hitBoost: hitBoost,
                uvScroll: (float)(now * 0.10),
                invTile: 1f / 128f,
                mistInnerDepth: 0.054f,
                mistOuterDepth: 0.052f,
                hexInnerDepth: 0.049f,
                hexOuterDepth: 0.047f,
                crestThickness: 2.3f);

            // 3. Three additive projector fan filaments linking the forearm emitter plate to the inner bulwark arc
            float filamentTargetR = innerR + bandWidth * 0.35f;
            if (Vector2.DistanceSquared(emitterDraw, arcCenterDraw) < filamentTargetR * filamentTargetR)
            {
                float centerBeamAlpha = Math.Clamp((0.18f * breath + hitBoost * 0.24f) * alphaMult, 0.04f, 0.48f);
                float sideBeamAlpha = Math.Clamp((0.12f * breath + hitBoost * 0.18f) * alphaMult, 0.03f, 0.36f);
                float shoulderOffsetDeg = arcDeg * 0.32f;

                Vector2 apexInnerDraw = arcCenterDraw + new Vector2(aimDir.X, -aimDir.Y) * filamentTargetR;
                float leftShoulderRad = -(facingDeg - shoulderOffsetDeg) * ShieldMath.DegToRad;
                float rightShoulderRad = -(facingDeg + shoulderOffsetDeg) * ShieldMath.DegToRad;
                Vector2 leftShoulderDraw = arcCenterDraw + new Vector2(MathF.Cos(leftShoulderRad), MathF.Sin(leftShoulderRad)) * filamentTargetR;
                Vector2 rightShoulderDraw = arcCenterDraw + new Vector2(MathF.Cos(rightShoulderRad), MathF.Sin(rightShoulderRad)) * filamentTargetR;

                ShapeExtensions.DrawLine(sb, emitterDraw, apexInnerDraw, WithAdditiveAlpha(tint, centerBeamAlpha), 1.5f);
                ShapeExtensions.DrawLine(sb, emitterDraw, leftShoulderDraw, WithAdditiveAlpha(tint, sideBeamAlpha), 1.15f);
                ShapeExtensions.DrawLine(sb, emitterDraw, rightShoulderDraw, WithAdditiveAlpha(tint, sideBeamAlpha), 1.15f);
            }

            // 5. Forearm emitter-node flare + bulwark apex & localized impact glint
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float nodeScale = 0.16f + 0.02f * (float)Math.Sin(now * 6.0) + hitBoost * 0.06f;
                Color nodeCol = WithAdditiveAlpha(Color.Lerp(tint, Color.White, 0.25f), Math.Clamp(crestBaseAlpha * 0.85f, 0.14f, 0.88f));
                sb.Draw(atlasTex, emitterDraw, RectGlowFlare, nodeCol, 0f, AtlasFxOrigin, nodeScale, SpriteEffects.None, 0.042f);

                Vector2 apexDraw = arcCenterDraw + new Vector2(aimDir.X, -aimDir.Y) * outerR;
                Color apexCol = (!hasLocalizedHit && hitBoost > 0.01f)
                    ? WithAdditiveAlpha(flashTint, Math.Clamp(crestBaseAlpha * 0.65f + hitBoost * 0.35f, 0.20f, 0.98f))
                    : WithAdditiveAlpha(tint, Math.Clamp(crestBaseAlpha * 0.56f, 0.10f, 0.62f));
                float apexScale = (!hasLocalizedHit && hitBoost > 0.01f) ? (0.24f + hitBoost * 0.10f) : 0.20f;
                sb.Draw(atlasTex, apexDraw, RectGlowFlare, apexCol, 0f, AtlasFxOrigin, apexScale, SpriteEffects.None, 0.040f);

                if (hasLocalizedHit)
                {
                    Vector2 hitGlintWorld = arcCenterWorld + ShieldMath.AngleDegToVector(impactAngleDeg) * outerR;
                    Color hitCol = WithAdditiveAlpha(flashTint, Math.Clamp(hitBoost * 0.94f, 0.20f, 0.98f));
                    sb.Draw(atlasTex, WorldToDraw(hitGlintWorld), RectGlowFlare, hitCol, 0f, AtlasFxOrigin, 0.28f + hitBoost * 0.14f, SpriteEffects.None, 0.038f);
                }
            }
        }

        private ShieldMath.OrientedBodyEnvelope ResolvePersonal360Envelope(Character character, double now)
        {
            Vector2 torsoPos = character.DrawPosition;
            ShieldMath.OrientedBodyEnvelope raw;

            var anim = character.AnimController;
            var limbs = anim?.Limbs;
            if (anim == null || anim.SimplePhysicsEnabled || limbs == null || limbs.Length == 0)
            {
                raw = ShieldMath.CreateDefaultPersonal360Envelope(torsoPos);
            }
            else
            {
                Span<ShieldMath.BodyLimbSample> samples = stackalloc ShieldMath.BodyLimbSample[24];
                int sampleCount = 0;

                bool hasHead = false;
                Vector2 headPos = Vector2.Zero;
                bool hasTorso = false;
                Vector2 torsoLimbPos = torsoPos;
                bool hasWaist = false;
                Vector2 waistPos = Vector2.Zero;
                Vector2 feetSum = Vector2.Zero;
                int feetCount = 0;
                Vector2 legsSum = Vector2.Zero;
                int legsCount = 0;
                Vector2 thighsSum = Vector2.Zero;
                int thighsCount = 0;

                for (int i = 0; i < limbs.Length && sampleCount < samples.Length; i++)
                {
                    Limb? limb = limbs[i];
                    if (limb == null || limb.Removed || limb.IsSevered || limb.body == null) { continue; }

                    Vector2 pos = limb.DrawPosition;
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) { continue; }
                    // Guard against glitched/stretched physics limbs exploding the aura radius
                    if (Vector2.DistanceSquared(pos, torsoPos) > 260f * 260f) { continue; }

                    switch (limb.type)
                    {
                        case LimbType.Head:
                            hasHead = true;
                            headPos = pos;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 32f, 18f, 24f);
                            break;
                        case LimbType.Torso:
                            hasTorso = true;
                            torsoLimbPos = pos;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 22f, 22f, 28f);
                            break;
                        case LimbType.Waist:
                            hasWaist = true;
                            waistPos = pos;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 22f, 22f, 28f);
                            break;
                        case LimbType.LeftThigh:
                        case LimbType.RightThigh:
                            thighsSum += pos;
                            thighsCount++;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 18f, 18f, 22f);
                            break;
                        case LimbType.LeftLeg:
                        case LimbType.RightLeg:
                            legsSum += pos;
                            legsCount++;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 18f, 18f, 22f);
                            break;
                        case LimbType.LeftFoot:
                        case LimbType.RightFoot:
                            feetSum += pos;
                            feetCount++;
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 16f, 18f, 22f);
                            break;
                        case LimbType.LeftArm:
                        case LimbType.RightArm:
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 16f, 16f, 22f);
                            break;
                        case LimbType.LeftForearm:
                        case LimbType.RightForearm:
                        case LimbType.LeftHand:
                        case LimbType.RightHand:
                            samples[sampleCount++] = new ShieldMath.BodyLimbSample(pos, 14f, 14f, 16f, clampLateralReach: true);
                            break;
                    }
                }

                Vector2 spineTop = hasHead ? headPos : (hasTorso ? torsoLimbPos : torsoPos);
                bool hasBottom = false;
                Vector2 spineBottom = torsoPos;
                if (feetCount > 0)
                {
                    spineBottom = feetSum / feetCount;
                    hasBottom = true;
                }
                else if (legsCount > 0)
                {
                    spineBottom = legsSum / legsCount;
                    hasBottom = true;
                }
                else if (thighsCount > 0)
                {
                    spineBottom = thighsSum / thighsCount;
                    hasBottom = true;
                }
                else if (hasWaist)
                {
                    spineBottom = waistPos;
                    hasBottom = true;
                }

                bool hasValidSpine = hasBottom && Vector2.DistanceSquared(spineBottom, spineTop) > 16f;
                raw = sampleCount > 0
                    ? ShieldMath.FitOrientedBodyEnvelope(samples.Slice(0, sampleCount), torsoPos, spineBottom, spineTop, hasValidSpine)
                    : ShieldMath.CreateDefaultPersonal360Envelope(torsoPos);
            }

            Vector2 rawRelCenter = raw.CenterWorld - torsoPos;
            float rawAxisAngleRad = MathF.Atan2(raw.AxisUpWorld.Y, raw.AxisUpWorld.X);
            ushort charId = character.ID;

            if (_personalAuraCache.TryGetValue(charId, out SmoothedPersonalAura prev) &&
                now - prev.LastUpdateTime <= 0.5)
            {
                float dt = (float)Math.Clamp(now - prev.LastUpdateTime, 0.0, 0.15);
                if (dt > 1e-5f)
                {
                    float kPos = 1f - MathF.Exp(-dt / 0.08f);
                    float kAng = 1f - MathF.Exp(-dt / 0.09f);
                    float kExpand = 1f - MathF.Exp(-dt / 0.06f);
                    float kShrink = 1f - MathF.Exp(-dt / 0.20f);

                    prev.RelCenterWorld = Vector2.Lerp(prev.RelCenterWorld, rawRelCenter, kPos);
                    float angDiff = MathHelper.WrapAngle(rawAxisAngleRad - prev.AxisAngleRad);
                    prev.AxisAngleRad = MathHelper.WrapAngle(prev.AxisAngleRad + angDiff * kAng);

                    prev.MajorRadiusPx += (raw.MajorRadiusPx - prev.MajorRadiusPx) * (raw.MajorRadiusPx >= prev.MajorRadiusPx ? kExpand : kShrink);
                    prev.MinorRadiusPx += (raw.MinorRadiusPx - prev.MinorRadiusPx) * (raw.MinorRadiusPx >= prev.MinorRadiusPx ? kExpand : kShrink);
                    prev.LastUpdateTime = now;
                    _personalAuraCache[charId] = prev;
                }

                return new ShieldMath.OrientedBodyEnvelope(
                    torsoPos + prev.RelCenterWorld,
                    new Vector2(MathF.Cos(prev.AxisAngleRad), MathF.Sin(prev.AxisAngleRad)),
                    prev.MajorRadiusPx,
                    prev.MinorRadiusPx);
            }

            _personalAuraCache[charId] = new SmoothedPersonalAura
            {
                RelCenterWorld = rawRelCenter,
                AxisAngleRad = rawAxisAngleRad,
                MajorRadiusPx = raw.MajorRadiusPx,
                MinorRadiusPx = raw.MinorRadiusPx,
                LastUpdateTime = now
            };
            return raw;
        }

        private void DrawPersonal360Shield(
            SpriteBatch sb,
            Character character,
            ShieldRuntimeState state,
            ShieldMath.OrientedBodyEnvelope bodyEnv,
            double now,
            float majorOffsetPx = 0f,
            float minorOffsetPx = 0f,
            float idleAlphaScale = 1.0f)
        {
            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            if (alphaMult <= 0.02f) { return; }

            Color flashTint = Color.Lerp(tint, new Color(232, 253, 255, 255), 0.62f);
            float breath = 0.88f + 0.12f * (0.5f + 0.5f * (float)Math.Sin(now * 2.2));
            float pct = state.NormalizedCharge;
            float dmgBoost = pct < 0.995f ? Math.Clamp((1f - pct) * 0.35f, 0f, 0.35f) : 0f;
            float idleScale = Math.Clamp(idleAlphaScale + dmgBoost, 0.55f, 1.35f);
            float impactAngleDeg = state.LastImpactAngleDeg;

            Vector2 centerDraw = WorldToDraw(bodyEnv.CenterWorld);
            Vector2 axisMajorDraw = new Vector2(bodyEnv.AxisUpWorld.X, -bodyEnv.AxisUpWorld.Y);
            float axisLenSq = axisMajorDraw.LengthSquared();
            if (axisLenSq > 1e-6f)
            {
                axisMajorDraw /= MathF.Sqrt(axisLenSq);
            }
            else
            {
                axisMajorDraw = new Vector2(0f, -1f);
            }
            // Right-handed CW perpendicular in draw space (+X right, +Y down) for front-facing quad winding at all tilts
            Vector2 axisMinorDraw = new Vector2(-axisMajorDraw.Y, axisMajorDraw.X);

            float majorR = Math.Max(48f, bodyEnv.MajorRadiusPx + majorOffsetPx);
            float minorR = Math.Max(34f, bodyEnv.MinorRadiusPx + minorOffsetPx);
            float innerMajor = Math.Max(18f, majorR - 18f);
            float innerMinor = Math.Max(14f, minorR - 14f);
            const float outerFeatherMajor = 10f;
            const float outerFeatherMinor = 9f;
            const int bodySegments = 36;
            const float impactLobeHalfSpan = 42f;

            float mistBasePeak = Math.Clamp((0.10f * breath * idleScale + hitBoost * 0.28f) * alphaMult, 0.02f, 0.62f);
            float mistLobeBoost = 0.30f * alphaMult;
            float hexBasePeak = Math.Clamp((0.15f * breath * idleScale + hitBoost * 0.34f) * alphaMult, 0.03f, 0.76f);
            float hexLobeBoost = 0.36f * alphaMult;
            float crestBaseAlpha = Math.Clamp((0.28f * breath * idleScale + hitBoost * 0.44f) * alphaMult, 0.07f, 0.94f);
            float crestLobeBoost = 0.42f * alphaMult;

            // 1. Soft 3-stop additive full-body energy mist (0.0 -> peak -> 0.0 outer dissolve)
            if (GUI.WhiteTexture != null)
            {
                DrawOrientedEllipticalFadingBand(
                    sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                    innerMajor, innerMinor, majorR, minorR,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: mistBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: mistLobeBoost,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll: 0f, invTile: 0f, layerDepth: 0.058f);

                DrawOrientedEllipticalFadingBand(
                    sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR, minorR, majorR + outerFeatherMajor, minorR + outerFeatherMinor,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: mistBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: mistLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll: 0f, invTile: 0f, layerDepth: 0.056f);
            }

            // 2. Scrolled 3-stop hex lattice following the full-body oriented contour
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                float uvScroll = (float)(now * 0.085);
                DrawOrientedEllipticalFadingBand(
                    sb, hexTex, centerDraw, axisMajorDraw, axisMinorDraw,
                    innerMajor, innerMinor, majorR, minorR,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: 0f, outerBaseAlpha: hexBasePeak,
                    innerLobeBoost: 0f, outerLobeBoost: hexLobeBoost,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll, invTile: 1f / 96f, layerDepth: 0.054f);

                DrawOrientedEllipticalFadingBand(
                    sb, hexTex, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR, minorR, majorR + outerFeatherMajor * 0.85f, minorR + outerFeatherMinor * 0.85f,
                    bodySegments, tint, flashTint,
                    innerBaseAlpha: hexBasePeak, outerBaseAlpha: 0f,
                    innerLobeBoost: hexLobeBoost, outerLobeBoost: 0f,
                    impactAngleDeg, hitBoost, impactLobeHalfSpan,
                    uvScroll, invTile: 1f / 96f, layerDepth: 0.052f);
            }

            // 3. Delicate shimmer crest with ±42° localized impact glow lobe
            DrawOrientedEllipticalCrestLine(
                sb, centerDraw, axisMajorDraw, axisMinorDraw,
                majorR, minorR, bodySegments,
                tint, flashTint, crestBaseAlpha, crestLobeBoost,
                impactAngleDeg, hitBoost, impactLobeHalfSpan,
                thickness: 1.6f);

            // 4. Conformal full-body frontal efficiency arc (Vanguard Phase Harness 0.70x, Abyssal Shield Diving Suit 0.75x)
            if (state.ShieldDef.FrontEfficiencyMultiplier < 0.999f)
            {
                float frontFacing = (character.AnimController != null && character.AnimController.Dir < 0f) ? 180f : 0f;
                float frontArcDeg = Math.Clamp(state.ShieldDef.FrontArcDegrees, 60f, 240f);
                const int frontSegs = 24;
                const float frontFeather = 0.18f;

                if (GUI.WhiteTexture != null)
                {
                    float frontBandAlpha = Math.Clamp((0.18f * breath + hitBoost * 0.24f) * alphaMult, 0.04f, 0.60f);
                    DrawOrientedEllipticalArcStrip(
                        sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                        Math.Max(14f, majorR - 5f), Math.Max(10f, minorR - 4f),
                        majorR + 2.5f, minorR + 2.5f,
                        frontFacing, frontArcDeg, frontSegs, frontFeather,
                        tint, innerAlpha: 0f, outerAlpha: frontBandAlpha,
                        uvScroll: 0f, invTile: 0f, layerDepth: 0.050f);

                    DrawOrientedEllipticalArcStrip(
                        sb, GUI.WhiteTexture, centerDraw, axisMajorDraw, axisMinorDraw,
                        majorR + 2.5f, minorR + 2.5f,
                        majorR + 8f, minorR + 7.5f,
                        frontFacing, frontArcDeg, frontSegs, frontFeather,
                        tint, innerAlpha: frontBandAlpha, outerAlpha: 0f,
                        uvScroll: 0f, invTile: 0f, layerDepth: 0.049f);
                }

                DrawOrientedEllipticalArcCrest(
                    sb, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR + 2.5f, minorR + 2.5f,
                    frontFacing, frontArcDeg, frontSegs, frontFeather,
                    Color.Lerp(tint, flashTint, 0.30f),
                    peakAlpha: Math.Clamp(crestBaseAlpha * 0.72f, 0.10f, 0.78f),
                    thickness: 1.8f);
            }

            // 5. Full-body phase-ready pulse (shields with active Phase Discharge capability, e.g. Vanguard Phase Harness)
            if (state.ShieldDef.PhaseDischargeRadiusPx > 0f && state.PhaseCharge >= 35f)
            {
                float readyPulse = 0.45f + 0.55f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
                float pulseOff = 4f + 4f * readyPulse;
                DrawOrientedEllipticalCrestLine(
                    sb, centerDraw, axisMajorDraw, axisMinorDraw,
                    majorR + pulseOff, minorR + pulseOff, 32,
                    new Color(255, 165, 255, 255), Color.White,
                    baseAlpha: 0.44f * readyPulse * alphaMult,
                    lobeBoost: 0f, impactAngleDeg: 0f, hitBoost: 0f,
                    impactHalfSpanDeg: impactLobeHalfSpan,
                    thickness: 1.8f);
            }
        }

        // ---- Impact Ripples, Spark Flares, Shatter Bursts & Vanguard Discharge Rings ----

        private void DrawRipplesAndDischarges(SpriteBatch sb, Camera cam, double now)
        {
            Rectangle worldView = cam.WorldView;

            for (int i = 0; i < _ripples.Count; i++)
            {
                var r = _ripples[i];
                if (!IsBoundsNearWorldView(r.WorldPos, r.EndRadius + 32f, r.EndRadius + 32f, worldView)) { continue; }

                float t = Math.Clamp(r.Age / Math.Max(0.01f, r.Duration), 0f, 1f);
                float easeOut = 1f - (1f - t) * (1f - t);
                float radius = MathHelper.Lerp(r.StartRadius, r.EndRadius, easeOut);
                float alpha = (1f - t) * (1f - t * 0.5f);
                Vector2 posDraw = WorldToDraw(r.WorldPos);

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    float rippleScale = (radius * 2f) / 128f;
                    sb.Draw(
                        atlasTex,
                        posDraw,
                        RectHitRipple,
                        r.Color * (alpha * 0.92f),
                        t * 1.4f,
                        AtlasFxOrigin,
                        rippleScale,
                        SpriteEffects.None,
                        0.03f);

                    // Fast central spark flash
                    if (t < 0.45f)
                    {
                        float flashAlpha = 1f - t / 0.45f;
                        float flareScale = ((radius * 1.15f) / 128f) * (0.8f + 0.4f * r.Intensity);
                        sb.Draw(
                            atlasTex,
                            posDraw,
                            RectGlowFlare,
                            Color.Lerp(r.Color, Color.White, 0.65f) * flashAlpha,
                            -t * 2.0f,
                            AtlasFxOrigin,
                            flareScale,
                            SpriteEffects.None,
                            0.025f);
                    }
                }
                else
                {
                    DrawEllipseOutline(sb, posDraw, radius, radius, 28, r.Color * alpha, 2.5f);
                }

                // Per-frame decaying positional screen distortion pulse (GameScreen consumes & clears after DrawMap)
                if (r.Kind == RippleKind.BreakBurst && t < 0.80f)
                {
                    SubmitPositionalDistortion(cam, r.WorldPos, (1f - t / 0.80f) * 0.075f * r.Intensity, radius);
                }
                else if (r.Kind == RippleKind.Hit && t < 0.45f && r.Intensity >= 0.45f)
                {
                    SubmitPositionalDistortion(cam, r.WorldPos, (1f - t / 0.45f) * 0.035f * r.Intensity, radius * 0.85f);
                }

                // Directional spark streaks / shatter shards
                if (r.Kind == RippleKind.BreakBurst)
                {
                    float innerBurstR = radius * 0.72f;
                    DrawEllipseOutline(sb, posDraw, innerBurstR, innerBurstR, 32, r.Color * (alpha * 0.7f), 3.0f);
                    for (int k = 0; k < 10; k++)
                    {
                        float ang = k * (MathHelper.TwoPi / 10f) + t * 0.8f;
                        Vector2 dir = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
                        Vector2 p0 = posDraw + dir * (radius * 0.45f);
                        Vector2 p1 = posDraw + dir * (radius * 1.05f);
                        ShapeExtensions.DrawLine(sb, p0, p1, Color.Lerp(r.Color, Color.White, 0.4f) * alpha, 2.2f);
                    }
                }
                else if (t < 0.35f)
                {
                    float sparkAlpha = 1f - t / 0.35f;
                    float baseAng = -r.ImpactAngleDeg * ShieldMath.DegToRad;
                    for (int s = -2; s <= 2; s++)
                    {
                        float ang = baseAng + s * 0.38f;
                        Vector2 dir = new Vector2((float)Math.Cos(ang), (float)Math.Sin(ang));
                        Vector2 p0 = posDraw + dir * (radius * 0.25f);
                        Vector2 p1 = posDraw + dir * (radius * 0.92f);
                        ShapeExtensions.DrawLine(sb, p0, p1, Color.White * (sparkAlpha * 0.75f), 1.8f);
                    }
                }
            }

            for (int i = 0; i < _dischargeRings.Count; i++)
            {
                var d = _dischargeRings[i];
                if (!IsBoundsNearWorldView(d.WorldPos, d.MaxRadius + 32f, d.MaxRadius + 32f, worldView)) { continue; }

                float t = Math.Clamp(d.Age / Math.Max(0.01f, d.Duration), 0f, 1f);
                float easeOut = 1f - (1f - t) * (1f - t) * (1f - t);
                float outerR = Math.Max(14f, d.MaxRadius * easeOut);
                float innerR = Math.Max(4f, outerR - MathHelper.Lerp(32f, 10f, t));
                float alpha = (1f - t) * Math.Clamp(d.Intensity, 0.5f, 1.2f);
                Vector2 posDraw = WorldToDraw(d.WorldPos);

                GUI.DrawDonutSection(sb, posDraw, new Barotrauma.Range<float>(innerR, outerR), MathHelper.TwoPi, d.Color * (alpha * 0.55f), 0.03f, 0f);
                DrawEllipseOutline(sb, posDraw, outerR, outerR, 40, Color.Lerp(d.Color, Color.White, 0.5f) * alpha, 3.0f);

                if (t < 0.85f)
                {
                    SubmitPositionalDistortion(cam, d.WorldPos, (1f - t / 0.85f) * 0.085f * d.Intensity, outerR);
                }

                if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
                {
                    sb.Draw(
                        atlasTex,
                        posDraw,
                        RectHitRipple,
                        d.Color * (alpha * 0.85f),
                        t * 2.5f,
                        AtlasFxOrigin,
                        (outerR * 2f) / 128f,
                        SpriteEffects.None,
                        0.025f);
                }
            }
        }
    }
}

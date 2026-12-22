using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldWorldRenderer
    {
        // ---- Personal Shields (Directional Frontal Arc & 360 Contour) + Single-Pass Prosthetic Weapons ----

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

                    DrawPersonalDirectionalShield(sb, c, dirShield, slot, now);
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

        private static bool TryGetRenderableDirectionalSlot(Character character, Item? item, InvSlotType slot, out ShieldRuntimeState state)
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
                return false;
            }
            state = st;
            return true;
        }

        private void DrawPersonalDirectionalShield(SpriteBatch sb, Character character, ShieldRuntimeState state, InvSlotType equippedSlot, double now)
        {
            bool isProsthetic = state.ShieldDef.Identifier.Equals(ShieldDefinitions.IdAegisProsthetic, StringComparison.OrdinalIgnoreCase);
            if (isProsthetic)
            {
                DrawPersonalProstheticArc(sb, character, state, equippedSlot, now);
            }
            else
            {
                DrawPersonalStraightBarrier(sb, character, state, now);
            }
        }

        private void DrawPersonalStraightBarrier(SpriteBatch sb, Character character, ShieldRuntimeState state, double now)
        {
            Item? item = state.Item;
            float scale = item != null ? Math.Max(0.1f, item.Scale) : 0.5f;
            float shieldHalfH = ShieldMath.AegisStraightBarrierSpriteHeightPx * scale * 0.5f - 4f;
            float barrierHalfH = shieldHalfH + ShieldMath.AegisStraightBarrierWingExtPx;
            float frontFaceOffset = ShieldMath.AegisStraightBarrierSpriteWidthPx * scale * 0.5f * 0.62f + 4f;

            Vector2 shieldDrawPos;
            Vector2 worldFwd;
            Vector2 worldEdge;
            if (item?.body != null && item.body.Enabled)
            {
                shieldDrawPos = WorldToDraw(item.body.DrawPosition);
                ShieldMath.ComputeStraightBarrierBasis(item.body.DrawRotation, item.body.Dir, out worldFwd, out worldEdge);
            }
            else
            {
                float facingDeg = ResolveCharacterFacingDeg(character, state);
                float aimRad = facingDeg * ShieldMath.DegToRad;
                worldFwd = new Vector2(MathF.Cos(aimRad), MathF.Sin(aimRad));
                worldEdge = new Vector2(-worldFwd.Y, worldFwd.X);
                shieldDrawPos = WorldToDraw(character.DrawPosition + worldFwd * 52f);
            }

            Vector2 forwardDraw = new Vector2(worldFwd.X, -worldFwd.Y);
            Vector2 edgeAxisDraw = new Vector2(worldEdge.X, -worldEdge.Y);
            Vector2 faceCenter = shieldDrawPos + forwardDraw * frontFaceOffset;

            Color tint = GetShieldDisplayColor(state, now, out float alphaMult, out float hitBoost);
            float breath = 0.90f + 0.10f * (0.5f + 0.5f * (float)Math.Sin(now * 2.6));
            float mistPeak = Math.Clamp((0.16f * breath + hitBoost * 0.36f) * alphaMult, 0.05f, 0.72f);
            float hexPeak = Math.Clamp((0.24f * breath + hitBoost * 0.46f) * alphaMult, 0.08f, 0.85f);
            float crestAlpha = Math.Clamp((0.55f * breath + hitBoost * 0.43f) * alphaMult, 0.18f, 0.98f);

            // 1. Soft 3-stop fading planar mist across the shield face + straight top/bottom wings
            if (GUI.WhiteTexture != null)
            {
                DrawStraightBarrierQuadStrip(
                    sb, GUI.WhiteTexture, faceCenter, forwardDraw, edgeAxisDraw,
                    shieldHalfH, barrierHalfH,
                    backOffset: -6f, frontOffset: 16f,
                    tint, mistPeak, useLocalUv: false, uvScroll: 0f, layerDepth: 0.054f);
            }

            // 2. Shield-local tiled hex lattice (zero shearing as player rotates aim in 360°)
            if (_hexGridTexture is { IsDisposed: false } hexTex)
            {
                DrawStraightBarrierQuadStrip(
                    sb, hexTex, faceCenter, forwardDraw, edgeAxisDraw,
                    shieldHalfH, barrierHalfH,
                    backOffset: -5f, frontOffset: 13f,
                    tint, hexPeak, useLocalUv: true, uvScroll: (float)(now * 0.32), layerDepth: 0.050f);
            }

            // 3. Straight tapered leading crest line along faceCenter (solid between physical edges, smoothstep fade on wings)
            Vector2 botProng = faceCenter - edgeAxisDraw * shieldHalfH;
            Vector2 topProng = faceCenter + edgeAxisDraw * shieldHalfH;
            ShapeExtensions.DrawLine(sb, botProng, topProng, WithAdditiveAlpha(tint, crestAlpha * 0.92f), 2.2f);

            const int wingSteps = 4;
            float wingLen = barrierHalfH - shieldHalfH;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 prevPt = faceCenter + edgeAxisDraw * (side * shieldHalfH);
                for (int k = 1; k <= wingSteps; k++)
                {
                    float frac = (float)k / wingSteps;
                    float midFrac = (k - 0.5f) / wingSteps;
                    float segFade = SmoothStep(0f, 1f, 1f - midFrac);
                    Vector2 curPt = faceCenter + edgeAxisDraw * (side * (shieldHalfH + wingLen * frac));
                    ShapeExtensions.DrawLine(sb, prevPt, curPt, WithAdditiveAlpha(tint, crestAlpha * segFade), 2.2f);
                    prevPt = curPt;
                }
            }

            // 4. Emitter-prong flares right at the physical top & bottom edges of the handheld shield + hit glint
            if (_uiAtlasTexture is { IsDisposed: false } atlasTex)
            {
                float prongScale = 0.17f + 0.025f * (float)Math.Sin(now * 6.0) + hitBoost * 0.09f;
                Color prongCol = WithAdditiveAlpha(tint, crestAlpha * 0.65f);
                sb.Draw(atlasTex, topProng, RectGlowFlare, prongCol, 0f, AtlasFxOrigin, prongScale, SpriteEffects.None, 0.042f);
                sb.Draw(atlasTex, botProng, RectGlowFlare, prongCol, 0f, AtlasFxOrigin, prongScale, SpriteEffects.None, 0.042f);

                if (hitBoost > 0.01f && state.LastHitWorldPos != Vector2.Zero)
                {
                    Vector2 hitRel = WorldToDraw(state.LastHitWorldPos) - faceCenter;
                    float projAlongEdge = Math.Clamp(Vector2.Dot(hitRel, edgeAxisDraw), -barrierHalfH, barrierHalfH);
                    Vector2 glintPos = faceCenter + edgeAxisDraw * projAlongEdge;
                    Color flashCol = WithAdditiveAlpha(Color.Lerp(tint, Color.White, 0.55f), hitBoost * 0.90f);
                    sb.Draw(atlasTex, glintPos, RectGlowFlare, flashCol, 0f, AtlasFxOrigin, 0.28f + hitBoost * 0.14f, SpriteEffects.None, 0.038f);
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

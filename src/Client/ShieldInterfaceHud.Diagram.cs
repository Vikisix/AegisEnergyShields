using System;
using System.Globalization;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AegisEnergyShields.Client
{
    public sealed partial class ShieldInterfaceHud
    {
        // ---- Interactive Click / Drag Bearing Aiming on Submarine Diagram (0..360° Focus Mode) ----

        private static bool CanAimDiagram(DiegeticPanel panel)
        {
            if (panel.Archetype != PanelArchetype.SubConsole) { return false; }

            try
            {
                CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
                var selected = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out _);
                return selected != null && selected.ShieldDef.SupportsFocusMode;
            }
            finally
            {
                ClearScratchLists();
            }
        }

        private static void UpdateDiagramInteraction(DiegeticPanel panel, GUICustomComponent comp)
        {
            double now = Timing.TotalTime;
            if (panel.IsDraggingAim && panel.LastDiagramUpdateTime > 0.0 && (now - panel.LastDiagramUpdateTime) > 0.25)
            {
                // Auto-cancel stale drag if the HUD was closed/suspended while mouse button was held
                panel.IsDraggingAim = false;
            }
            panel.LastDiagramUpdateTime = now;

            if ((GameMain.Instance?.Paused ?? false) || GUI.PauseMenuOpen ||
                panel.Item == null || panel.Item.Removed || !panel.RootFrame.Visible)
            {
                panel.IsDraggingAim = false;
                return;
            }

            bool canAim = CanAimDiagram(panel);
            if (comp.CanBeFocused != canAim)
            {
                comp.CanBeFocused = canAim;
            }
            if (!canAim)
            {
                panel.IsDraggingAim = false;
                return;
            }

            Vector2 aimOrigin = panel.DiagramCenterUi != Vector2.Zero
                ? panel.DiagramCenterUi
                : comp.Rect.Center.ToVector2();

            Vector2 mousePos = PlayerInput.MousePosition;

            if (!panel.IsDraggingAim)
            {
                if (GUI.MouseOn == comp && comp.Rect.Contains(mousePos))
                {
                    if (PlayerInput.PrimaryMouseButtonDown())
                    {
                        panel.IsDraggingAim = true;
                        panel.LastSentAimDeg = float.NaN;
                        ApplyDiagramAimFromMouse(panel, aimOrigin, mousePos, isDragEnd: false);
                    }
                    else
                    {
                        int scroll = PlayerInput.ScrollWheelSpeed;
                        if (scroll != 0)
                        {
                            float stepDeg = Math.Sign(scroll) * 5f;
                            float nextDeg = ShieldMath.NormalizeAngleDeg(panel.LocalAimAngleDeg + stepDeg);
                            ApplyConsoleBearing(panel, nextDeg, isContinuousDrag: false, isDragEnd: true);
                        }
                    }
                }
            }
            else
            {
                if (PlayerInput.PrimaryMouseButtonHeld())
                {
                    ApplyDiagramAimFromMouse(panel, aimOrigin, mousePos, isDragEnd: false);
                }
                else
                {
                    ApplyDiagramAimFromMouse(panel, aimOrigin, mousePos, isDragEnd: true);
                    panel.IsDraggingAim = false;
                }
            }
        }

        private static void ApplyConsoleBearing(
            DiegeticPanel panel,
            float bearingDeg,
            bool isContinuousDrag,
            bool isDragEnd)
        {
            panel.LocalAimAngleDeg = ShieldMath.NormalizeAngleDeg(bearingDeg);
            panel.AimLockUntil = Timing.TotalTime + 0.45;

            if (isContinuousDrag && !isDragEnd && !float.IsNaN(panel.LastSentAimDeg) &&
                Math.Abs(ShieldMath.DeltaAngleDeg(panel.LocalAimAngleDeg, panel.LastSentAimDeg)) < 0.5f)
            {
                return;
            }

            if (panel.Archetype == PanelArchetype.SubConsole && panel.SelectedTargetItemId == 0)
            {
                return;
            }

            bool sent = ShieldClientNet.SendOrApplyControl(
                panel.Item,
                ShieldControlOp.SetFacingAngle,
                panel.LocalAimAngleDeg,
                isContinuousDrag: isContinuousDrag,
                isDragEnd: isDragEnd,
                targetItemId: panel.SelectedTargetItemId);
            if (!isContinuousDrag || isDragEnd || sent)
            {
                panel.LastSentAimDeg = panel.LocalAimAngleDeg;
            }
        }

        private static void ApplyDiagramAimFromMouse(
            DiegeticPanel panel,
            Vector2 aimOrigin,
            Vector2 mousePos,
            bool isDragEnd)
        {
            Vector2 delta = mousePos - aimOrigin;
            float nextDeg = panel.LocalAimAngleDeg;
            if (delta.LengthSquared() >= 16f)
            {
                nextDeg = ShieldMath.ScreenDeltaToWorldBearingDeg(delta);
            }
            ApplyConsoleBearing(panel, nextDeg, isContinuousDrag: true, isDragEnd: isDragEnd);
        }

        // ---- Shared Scissored SpriteBatch Wrapper (Zero-Alloc Generic State Callback) ----

        private delegate void ScissorDrawCallback<TState>(SpriteBatch sb, Rectangle clipRect, in TState state);

        private static void DrawWithScissor<TState>(
            SpriteBatch sb,
            Rectangle clipRect,
            in TState state,
            string logKey,
            string logContext,
            ScissorDrawCallback<TState> draw)
        {
            Rectangle viewportBounds = sb.GraphicsDevice.Viewport.Bounds;
            Rectangle prevScissor = sb.GraphicsDevice.ScissorRectangle;
            Rectangle effectiveScissor = (prevScissor.Width > 0 && prevScissor.Height > 0)
                ? Rectangle.Intersect(prevScissor, clipRect)
                : clipRect;
            effectiveScissor = Rectangle.Intersect(effectiveScissor, viewportBounds);
            if (effectiveScissor.Width <= 0 || effectiveScissor.Height <= 0) { return; }

            bool endedOuter = false;
            bool startedInner = false;
            try
            {
                sb.End();
                endedOuter = true;

                sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                startedInner = true;
                sb.GraphicsDevice.ScissorRectangle = effectiveScissor;

                draw(sb, clipRect, in state);
            }
            catch (Exception ex)
            {
                ClientShieldDrawUtils.LogThrottledClientWarning(logKey, logContext, ex);
            }
            finally
            {
                if (startedInner)
                {
                    try { sb.End(); } catch { }
                }
                if (endedOuter)
                {
                    try
                    {
                        sb.GraphicsDevice.ScissorRectangle = prevScissor;
                        sb.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
                    }
                    catch (Exception ex)
                    {
                        ClientShieldDrawUtils.LogThrottledClientError(
                            "ShieldInterfaceHud.RestoreScissorBatch",
                            "ShieldInterfaceHud failed to restore GUI SpriteBatch",
                            ex);
                    }
                }
            }
        }

        // ---- Live Scissored MiniMap Tactical Overlay Drawing ----

        private readonly struct UiCoreEnvelope
        {
            public readonly Vector2 CenterUi;
            public readonly float UiRx;
            public readonly float UiRy;
            public readonly bool HasRoundedEnv;
            public readonly ShieldMath.SubmarineEnvelope WorldEnv;
            public readonly float EnvScaleX;
            public readonly float EnvScaleY;

            public UiCoreEnvelope(
                Vector2 centerUi,
                float uiRx,
                float uiRy,
                bool hasRoundedEnv,
                ShieldMath.SubmarineEnvelope worldEnv,
                float envScaleX,
                float envScaleY)
            {
                CenterUi = centerUi;
                UiRx = uiRx;
                UiRy = uiRy;
                HasRoundedEnv = hasRoundedEnv;
                WorldEnv = worldEnv;
                EnvScaleX = envScaleX;
                EnvScaleY = envScaleY;
            }
        }

        private readonly struct SubDiagramDrawContext
        {
            public readonly DiegeticPanel Panel;
            public readonly Submarine Sub;
            public readonly RectangleF ParentUiRect;
            public readonly RectangleF WorldBorders;
            public readonly UiCoreEnvelope CoreEnv;
            public readonly float UiScaleX;
            public readonly float UiScaleY;

            public SubDiagramDrawContext(
                DiegeticPanel panel,
                Submarine sub,
                RectangleF parentUiRect,
                RectangleF worldBorders,
                in UiCoreEnvelope coreEnv,
                float uiScaleX,
                float uiScaleY)
            {
                Panel = panel;
                Sub = sub;
                ParentUiRect = parentUiRect;
                WorldBorders = worldBorders;
                CoreEnv = coreEnv;
                UiScaleX = uiScaleX;
                UiScaleY = uiScaleY;
            }
        }

        private readonly struct DomeSchematicDrawContext
        {
            public readonly DiegeticPanel Panel;
            public readonly ShieldRuntimeState State;

            public DomeSchematicDrawContext(DiegeticPanel panel, ShieldRuntimeState state)
            {
                Panel = panel;
                State = state;
            }
        }

        private static void DrawSubmarineDiagramOverlay(DiegeticPanel panel, SpriteBatch sb, GUICustomComponent comp)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            Rectangle clipRect = comp.Rect;
            if (clipRect.Width < 12 || clipRect.Height < 12) { return; }

            Submarine? sub = panel.Item.Submarine;
            if (sub == null || sub.Removed)
            {
                panel.DiagramCenterUi = clipRect.Center.ToVector2();
                DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nosubshields", "No shields connected"), UiMutedWarm);
                return;
            }

            // Match vanilla MiniMap.CreateMiniMap / MiniMap.DrawHUDFront coordinate space
            // Reuse panel.CachedDockedBorders from Refresh to avoid per-frame Submarine.GetDockedBorders heap allocations.
            Rectangle dockedBorders = panel.HasCachedDockedBorders && ReferenceEquals(panel.CachedSub, sub)
                ? panel.CachedDockedBorders
                : sub.GetDockedBorders(allowDifferentTeam: false);
            dockedBorders.Location += sub.WorldPosition.ToPoint();
            RectangleF worldBorders = dockedBorders;
            RectangleF parentUiRect = panel.MiniMapFrame != null && panel.MiniMapFrame.Rect.Width > 8 && panel.MiniMapFrame.Rect.Height > 8
                ? (RectangleF)panel.MiniMapFrame.Rect
                : (RectangleF)(panel.MiniMapHost?.Rect ?? clipRect);

            float padPx = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
            float uiScaleX = parentUiRect.Width / Math.Max(1f, worldBorders.Width);
            float uiScaleY = parentUiRect.Height / Math.Max(1f, worldBorders.Height);

            Vector2 envCenterUi;
            float uiRx;
            float uiRy;
            float envScaleX = uiScaleX;
            float envScaleY = uiScaleY;
            bool hasRoundedEnv = ShieldMath.TryGetSubmarineRoundedBox(sub, padPx, out ShieldMath.SubmarineEnvelope worldEnv);
            if (hasRoundedEnv)
            {
                RectangleF envWorldRect = new RectangleF(
                    worldEnv.Center.X - worldEnv.HalfW,
                    worldEnv.Center.Y + worldEnv.HalfH,
                    worldEnv.HalfW * 2f,
                    worldEnv.HalfH * 2f);
                RectangleF envUiRect = MiniMap.ScaleRectToUI(envWorldRect, parentUiRect, worldBorders);
                envCenterUi = parentUiRect.Location + envUiRect.Center;
                uiRx = Math.Max(18f, envUiRect.Width * 0.5f);
                uiRy = Math.Max(14f, envUiRect.Height * 0.5f);
                if (worldEnv.HalfW > 1f) { envScaleX = uiRx / worldEnv.HalfW; }
                if (worldEnv.HalfH > 1f) { envScaleY = uiRy / worldEnv.HalfH; }
            }
            else
            {
                envCenterUi = parentUiRect.Center;
                uiRx = Math.Max(18f, parentUiRect.Width * 0.52f);
                uiRy = Math.Max(14f, parentUiRect.Height * 0.52f);
            }

            var coreEnv = new UiCoreEnvelope(envCenterUi, uiRx, uiRy, hasRoundedEnv, worldEnv, envScaleX, envScaleY);
            panel.DiagramCenterUi = envCenterUi;

            var ctx = new SubDiagramDrawContext(panel, sub, parentUiRect, worldBorders, in coreEnv, uiScaleX, uiScaleY);
            DrawWithScissor(
                sb,
                clipRect,
                in ctx,
                "ShieldInterfaceHud.DiagramDraw",
                "ShieldInterfaceHud diagram draw error",
                DrawSubmarineDiagramBody);
        }

        private static void DrawSubmarineDiagramBody(SpriteBatch sb, Rectangle clipRect, in SubDiagramDrawContext ctx)
        {
            double now = Timing.TotalTime;
            DrawDiagramGridCrosshair(sb, clipRect, ctx.CoreEnv.CenterUi);
            ShieldRuntimeState? selectedState = DrawConsoleFleetOverlay(
                ctx.Panel, sb, ctx.Sub, ctx.ParentUiRect, ctx.WorldBorders, in ctx.CoreEnv, ctx.UiScaleX, ctx.UiScaleY, now, clipRect);
            DrawDiagramCaptions(ctx.Panel, sb, clipRect, selectedState);
        }

        private static void DrawSanctuaryDomeSchematic(DiegeticPanel panel, SpriteBatch sb, GUICustomComponent comp)
        {
            if (panel.Item == null || panel.Item.Removed) { return; }

            Rectangle clipRect = comp.Rect;
            if (clipRect.Width < 20 || clipRect.Height < 20) { return; }

            var state = ShieldStateStore.GetOrCreate(panel.Item);
            if (state == null) { return; }

            var ctx = new DomeSchematicDrawContext(panel, state);
            DrawWithScissor(
                sb,
                clipRect,
                in ctx,
                "ShieldInterfaceHud.DomeSchematicDraw",
                "ShieldInterfaceHud dome schematic draw error",
                DrawSanctuaryDomeSchematicBody);
        }

        private static void DrawSanctuaryDomeSchematicBody(SpriteBatch sb, Rectangle clipRect, in DomeSchematicDrawContext ctx)
        {
            DiegeticPanel panel = ctx.Panel;
            ShieldRuntimeState state = ctx.State;
            double now = Timing.TotalTime;

            ShieldDefinitions.ResolveDomeRadiusBounds(state.ShieldDef, out float minR, out float maxR, out _);
            bool userDragging = panel.DomeRadiusSlider != null &&
                                (ReferenceEquals(GUIScrollBar.DraggingBar, panel.DomeRadiusSlider) || now < panel.SliderLockUntil);
            float curR = Math.Clamp(userDragging ? panel.LocalDomeRadiusPx : state.DomeRadiusPx, minR, maxR);
            float pwrScale = ShieldMath.ComputeDomeRadiusPowerScale(curR);

            var font = GUIStyle.SmallFont;
            float captionReserve = font != null ? font.MeasureString("Ag").Y + 14f : 26f;

            Vector2 center = new Vector2(clipRect.Center.X, clipRect.Top + (clipRect.Height - captionReserve) * 0.5f);
            float maxPreviewR = Math.Max(18f, Math.Min(clipRect.Width - 24f, clipRect.Height - captionReserve - 20f) * 0.46f);
            float minPreviewR = maxPreviewR * (minR / maxR);
            float curPreviewR = maxPreviewR * (curR / maxR);

            DrawDiagramGridCrosshair(sb, clipRect, center);
            DrawUiEllipseOutline(sb, center, maxPreviewR, maxPreviewR, 44, UiMutedWarm * 0.35f, 1.2f, dashed: true);
            DrawUiEllipseOutline(sb, center, minPreviewR, minPreviewR, 32, UiMutedWarm * 0.22f, 1.0f, dashed: true);

            var status = state.GetStatusKind();
            Color domeCol = status switch
            {
                ShieldStatusKind.Off => UiMutedWarm,
                ShieldStatusKind.NoBattery => UiOrange,
                ShieldStatusKind.LowVoltage => UiOrange,
                ShieldStatusKind.Collapsed => UiRed,
                ShieldStatusKind.EmpDisrupted => UiViolet,
                _ => UiGreen
            };
            float ringAlpha = state.IsOperational ? 0.92f : (state.IsEnabled ? 0.55f : 0.35f);

            ClientShieldDrawUtils.DrawEllipticalArcBand(sb, center, Math.Max(4f, curPreviewR - 9f), Math.Max(4f, curPreviewR - 9f), curPreviewR, curPreviewR, 90f, 360f, 40, domeCol * (ringAlpha * 0.22f), 0.025f);
            DrawUiEllipseOutline(sb, center, curPreviewR + 1.5f, curPreviewR + 1.5f, 44, domeCol * (ringAlpha * 0.28f), 5.0f, dashed: false);
            DrawUiEllipseOutline(sb, center, curPreviewR, curPreviewR, 44, domeCol * ringAlpha, 2.2f, dashed: !state.IsEnabled);

            if (state.IsOperational)
            {
                float pulseT = (float)((now * 0.55) % 1.0);
                float pulseR = curPreviewR * (0.24f + 0.76f * pulseT);
                DrawUiEllipseOutline(sb, center, pulseR, pulseR, 36, domeCol * ((1f - pulseT) * 0.55f), 1.6f, dashed: false);
            }

            DrawGlowDot(sb, center, 7.5f, domeCol * (state.IsEnabled ? 0.95f : 0.45f));

            if (font != null)
            {
                int inset = Math.Max(10, GUI.IntScale(10f));
                int radInt = (int)Math.Round(curR);
                if (radInt != panel.CacheSchematicRadInt)
                {
                    panel.CacheSchematicRadInt = radInt;
                    string metersStr = FormatMetersFromPx(radInt);
                    string radMeters = GetLocWithVar("shield.ui.radiusmeters", "[meters]", metersStr, $"{metersStr} m");
                    panel.CacheSchematicRadText = $"{GetLoc("shield.ui.radius", "Radius")}: {radMeters}";
                }
                Vector2 radSz = font.MeasureString(panel.CacheSchematicRadText);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - radSz.Y - inset),
                    panel.CacheSchematicRadText,
                    UiTextNormal,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);

                int scaleHundredths = (int)Math.Round(pwrScale * 100f);
                if (scaleHundredths != panel.CacheSchematicScaleHundredths)
                {
                    panel.CacheSchematicScaleHundredths = scaleHundredths;
                    panel.CacheSchematicPwrText = $"{GetLoc("shield.ui.domepower", "Power Draw")}: {(scaleHundredths / 100f).ToString("F2", CultureInfo.InvariantCulture)}×";
                }
                Vector2 pwrSz = font.MeasureString(panel.CacheSchematicPwrText);
                if (clipRect.Width > radSz.X + pwrSz.X + inset * 2 + 12f)
                {
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Right - pwrSz.X - inset, clipRect.Bottom - pwrSz.Y - inset),
                        panel.CacheSchematicPwrText,
                        pwrScale > 1.35f ? UiOrange : UiTextNormal,
                        backgroundColor: Color.Black * 0.75f,
                        backgroundPadding: 4,
                        font: font);
                }
            }
        }

        private static void DrawDiagramGridCrosshair(SpriteBatch sb, Rectangle clipRect, Vector2 center)
        {
            Color gridCol = new Color(90, 145, 165, 34);
            GUI.DrawLine(sb, new Vector2(clipRect.Left + 4, center.Y), new Vector2(clipRect.Right - 4, center.Y), gridCol, width: 1f);
            GUI.DrawLine(sb, new Vector2(center.X, clipRect.Top + 4), new Vector2(center.X, clipRect.Bottom - 4), gridCol, width: 1f);
        }

        private static ShieldRuntimeState? DrawConsoleFleetOverlay(
            DiegeticPanel panel,
            SpriteBatch sb,
            Submarine sub,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            in UiCoreEnvelope coreEnv,
            float uiScaleX,
            float uiScaleY,
            double now,
            Rectangle clipRect)
        {
            Vector2 envCenterUi = coreEnv.CenterUi;
            ShieldRuntimeState? selectedState = null;

            try
            {
                CollectValidConsoleTargets(panel.Item, ValidTargetScratch);
                int drawnCount = ValidTargetScratch.Count;

                float uiAvgScale = (uiScaleX + uiScaleY) * 0.5f;
                float maxClipR = Math.Max(clipRect.Width, clipRect.Height) * 1.5f;
                selectedState = ResolveSelectedConsoleTarget(panel, ValidTargetScratch, out _);
                ushort selectedId = selectedState?.Item.ID ?? 0;
                bool isAimPreviewActive = panel.IsDraggingAim || now < panel.AimLockUntil;
                float? dragAngle = isAimPreviewActive
                    ? panel.LocalAimAngleDeg
                    : (float?)null;

                // Pass 1: Draw Console-managed 360° Hull Cores and Fixed EVA Retrofits
                // Offset each additional 360° core inward by -4 px so stacked Base + Heavy cores remain distinct
                int core360StackIndex = 0;
                for (int i = 0; i < drawnCount; i++)
                {
                    var st = ValidTargetScratch[i];
                    bool isSelected = selectedId != 0 && st.Item.ID == selectedId;
                    float alphaScale = isSelected ? 1.0f : 0.28f;
                    float? unitAngleOverride = isSelected ? dragAngle : null;

                    if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                    {
                        if (st.Item == null || st.Item.Removed) { continue; }
                        Vector2 pinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                        SubmarineShieldManager.GetTurretMountLimits(
                            st,
                            out float mountCenterDeg,
                            out _,
                            out float effectiveArcDeg,
                            out float localRadiusPx);

                        float localRxUi = Math.Clamp(localRadiusPx * uiScaleX, 14f, maxClipR);
                        float localRyUi = Math.Clamp(localRadiusPx * uiScaleY, 14f, maxClipR);
                        float dirFacingDeg = st.IsTurretAddon
                            ? ResolveLiveTurretBearingDeg(st, mountCenterDeg)
                            : ShieldMath.NormalizeAngleDeg(mountCenterDeg);

                        DrawDirectionalOverlayOnDiagram(
                            sb,
                            st,
                            pinUi,
                            localRxUi,
                            localRyUi,
                            dirFacingDeg,
                            effectiveArcDeg,
                            now,
                            alphaScale,
                            highlightPin: isSelected);
                        DrawRecentHitTick(sb, st, pinUi, localRxUi, localRyUi, now, alphaScale);
                    }
                    else
                    {
                        bool isFocused = st.FocusMode && st.ShieldDef.SupportsFocusMode;
                        float stackOffsetPx = isFocused ? 0f : (core360StackIndex++ * -4.0f);
                        DrawCoreOverlayOnDiagram(sb, st, in coreEnv, now, unitAngleOverride, alphaScale, stackOffsetPx);
                        if (isSelected && st.Item != null && !st.Item.Removed)
                        {
                            Vector2 corePin = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                            DrawSelectedUnitReticle(sb, corePin, now);
                        }
                        DrawCoreRecentHitTick(sb, st, in coreEnv, now, alphaScale);
                    }
                }

                // Pass 2: Faint read-only passive overlays for active non-console shields on this submarine
                const float passiveTurretAlpha = 0.34f;
                var allSubShields = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < allSubShields.Count; i++)
                {
                    var st = allSubShields[i];
                    if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                    if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                    if (SubmarineShieldManager.IsConsoleManagedShield(st.ShieldDef)) { continue; }
                    if (st.ShieldDef.Category != ShieldCategory.SubmarineDirectional || !st.ShieldDef.SupportsSteering) { continue; }
                    if (!st.IsEnabled || ClientShieldDrawUtils.IsDetachedAttachable(st.Item)) { continue; }

                    Vector2 pinUi = parentUiRect.Location + MiniMap.ScaleRectToUI(st.Item, parentUiRect, worldBorders).Center;
                    SubmarineShieldManager.GetTurretMountLimits(
                        st,
                        out _,
                        out _,
                        out float effectiveArcDeg,
                        out float localRadiusPx);

                    float localRxUi = Math.Clamp(localRadiusPx * uiScaleX, 14f, maxClipR);
                    float localRyUi = Math.Clamp(localRadiusPx * uiScaleY, 14f, maxClipR);

                    DrawDirectionalOverlayOnDiagram(
                        sb,
                        st,
                        pinUi,
                        localRxUi,
                        localRyUi,
                        ShieldMath.NormalizeAngleDeg(st.FacingAngleDeg),
                        effectiveArcDeg,
                        now,
                        alphaScale: passiveTurretAlpha,
                        highlightPin: false);
                    DrawRecentHitTick(sb, st, pinUi, localRxUi, localRyUi, now, alphaScale: passiveTurretAlpha);
                }

                bool hasAnyBreachSeal = false;
                const float passiveSealAlpha = 0.38f;
                var allBreachSeals = ShieldStateStore.ActiveBreachSeals;
                for (int i = 0; i < allBreachSeals.Count; i++)
                {
                    var st = allBreachSeals[i];
                    if (st?.Item == null || st.Item.Removed || st.Item.ParentInventory != null) { continue; }
                    if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                    if (!st.IsEnabled || ClientShieldDrawUtils.IsDetachedAttachable(st.Item)) { continue; }

                    hasAnyBreachSeal = true;
                    DrawBreachSealCoverageRingOnDiagram(
                        sb,
                        st,
                        parentUiRect,
                        worldBorders,
                        uiAvgScale,
                        alphaScale: passiveSealAlpha,
                        highlightPin: false);
                }

                if (hasAnyBreachSeal)
                {
                    DrawConsoleBreachGapMarkers(
                        sb,
                        sub,
                        parentUiRect,
                        worldBorders,
                        now,
                        alphaScale: 0.55f);
                }

                if (drawnCount == 0)
                {
                    DrawCenteredDiagramNote(sb, clipRect, GetLoc("shield.ui.nosubshields", "No shields connected"), UiMutedWarm);
                    return selectedState;
                }

                // Show live dashed aim vector (+ faint dashed Focus pre-aim wedge when Focus Mode is OFF)
                if (isAimPreviewActive && selectedState != null && selectedState.ShieldDef.SupportsFocusMode)
                {
                    SampleCoreContourUi(in coreEnv, panel.LocalAimAngleDeg, out Vector2 aimSurfUi, out _);
                    float aimR = Vector2.Distance(envCenterUi, aimSurfUi) + 12f;
                    DrawDashedAimVector(sb, envCenterUi, panel.LocalAimAngleDeg, aimR, UiBlue * 0.90f);

                    if (!selectedState.FocusMode)
                    {
                        float preArcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(selectedState.ShieldDef, true), 15f, 359f);
                        DrawUiCoreArcBand(sb, in coreEnv, 8f, 2f, panel.LocalAimAngleDeg, preArcDeg, 20, UiBlue * 0.16f, 0.024f);
                        DrawUiCoreArcOutline(sb, in coreEnv, 2f, panel.LocalAimAngleDeg, preArcDeg, 20, UiBlue * 0.45f, 1.4f, dashed: true);
                        DrawUiCoreSectorEndTicks(sb, in coreEnv, 10f, 2f, 5f, panel.LocalAimAngleDeg, preArcDeg, UiBlue * 0.48f);
                    }
                }
                else if (selectedState != null && selectedState.ShieldDef.SupportsFocusMode && selectedState.FocusMode)
                {
                    float aimDeg = selectedState.FacingAngleDeg;
                    SampleCoreContourUi(in coreEnv, aimDeg, out Vector2 aimSurfUi, out _);
                    float aimR = Vector2.Distance(envCenterUi, aimSurfUi) + 10f;
                    DrawDashedAimVector(sb, envCenterUi, aimDeg, aimR, UiBlue * 0.55f);
                }
                else if (selectedState != null && selectedState.ShieldDef.SupportsFocusMode && !selectedState.FocusMode && selectedState.IsEnabled)
                {
                    // Subtle resting pre-aim preview wedge showing where Focus Mode will snap when toggled ON
                    float aimDeg = ShieldMath.NormalizeAngleDeg(selectedState.FacingAngleDeg);
                    float preArcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(selectedState.ShieldDef, true), 15f, 359f);
                    DrawUiCoreArcOutline(sb, in coreEnv, 3.5f, aimDeg, preArcDeg, 18, UiBlue * 0.28f, 1.2f, dashed: true);
                }

                return selectedState;
            }
            finally
            {
                ClearScratchLists();
            }
        }

        private static void DrawSelectedUnitReticle(SpriteBatch sb, Vector2 pinUi, double now)
        {
            float pulse = 0.65f + 0.35f * (0.5f + 0.5f * (float)Math.Sin(now * 6.0));
            float r = 9.5f + pulse * 2.5f;
            DrawUiEllipseOutline(sb, pinUi, r, r, 20, UiTextBright * (0.75f + 0.25f * pulse), 1.8f, dashed: false);
        }

        private static void DrawCoreOverlayOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in UiCoreEnvelope coreEnv,
            double now,
            float? overrideAngleDeg,
            float alphaScale = 1.0f,
            float stackOffsetPx = 0f)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float baseAlpha);
            float alpha = baseAlpha * alphaScale;
            bool isFocused = state.FocusMode && state.ShieldDef.SupportsFocusMode;

            if (!state.IsEnabled)
            {
                DrawUiCoreContourOutline(sb, in coreEnv, stackOffsetPx, UiMutedWarm * (0.25f * alphaScale), 1.2f, dashed: true);
                return;
            }

            if (isFocused)
            {
                DrawUiCoreContourOutline(sb, in coreEnv, 0f, col * (alpha * 0.22f), 1.0f, dashed: true);

                float facingDeg = ShieldMath.NormalizeAngleDeg(overrideAngleDeg ?? state.FacingAngleDeg);
                float arcDeg = Math.Clamp(ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, true), 15f, 359f);

                const float outerOffsetPx = 2.5f;
                const float innerDepthPx = 10.0f;

                DrawUiCoreArcBand(sb, in coreEnv, innerDepthPx, outerOffsetPx, facingDeg, arcDeg, 28, col * (alpha * 0.26f), 0.02f);
                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(2.5f, arcDeg * state.NormalizedCharge);
                    DrawUiCoreArcBand(sb, in coreEnv, innerDepthPx, outerOffsetPx, facingDeg, fillDeg, 28, col * (alpha * 0.86f), 0.015f);
                }

                DrawUiCoreArcOutline(sb, in coreEnv, outerOffsetPx, facingDeg, arcDeg, 28, UiTextBright * (alpha * 0.90f), 2.4f);
                DrawUiCoreSectorEndTicks(sb, in coreEnv, innerDepthPx + 2f, outerOffsetPx, outerOffsetPx + 4f, facingDeg, arcDeg, col * alpha);
            }
            else
            {
                if (!state.IsOperational)
                {
                    float blink = (0.22f + 0.30f * (0.5f + 0.5f * (float)Math.Sin(now * 14.0))) * alphaScale;
                    DrawUiCoreContourOutline(sb, in coreEnv, stackOffsetPx, col * blink, 2.0f, dashed: true);
                    return;
                }

                DrawUiCoreContourOutline(sb, in coreEnv, stackOffsetPx + 2f, col * (alpha * 0.26f), 6.0f, dashed: false);
                bool cbDashedCritical = IsColorblindSafe && state.NormalizedCharge < 0.40f;
                DrawUiCoreContourOutline(sb, in coreEnv, stackOffsetPx, col * (alpha * 0.88f), 2.2f, dashed: cbDashedCritical);
            }
        }

        private static void DrawDirectionalOverlayOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 pinUi,
            float localRxUi,
            float localRyUi,
            float facingDeg,
            float effectiveArcDeg,
            double now,
            float alphaScale = 1.0f,
            bool highlightPin = false)
        {
            Color col = ResolveDiagramShieldColor(state, now, out float baseAlpha);
            float alpha = baseAlpha * alphaScale;

            float outerRx = localRxUi;
            float outerRy = localRyUi;
            float bandDepth = Math.Clamp(Math.Min(outerRx, outerRy) * 0.22f, 5.5f, 11f);
            float innerRx = Math.Max(6f, outerRx - bandDepth);
            float innerRy = Math.Max(6f, outerRy - bandDepth);

            float normFacingDeg = ShieldMath.NormalizeAngleDeg(facingDeg);
            float arcDeg = Math.Clamp(effectiveArcDeg, 5f, 359f);

            if (!state.IsEnabled)
            {
                ClientShieldDrawUtils.DrawEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, normFacingDeg, arcDeg, 24, UiMutedWarm * (0.18f * alphaScale), 0.025f);
                if (highlightPin)
                {
                    ClientShieldDrawUtils.DrawEllipticalArcOutline(sb, pinUi, outerRx, outerRy, normFacingDeg, arcDeg, 24, UiTextBright * 0.50f, 1.5f, dashed: false, useGuiLine: true);
                }
            }
            else
            {
                ClientShieldDrawUtils.DrawEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, normFacingDeg, arcDeg, 24, col * (alpha * 0.25f), 0.022f);

                if (state.IsOperational && state.NormalizedCharge > 0.01f)
                {
                    float fillDeg = Math.Max(4f, arcDeg * state.NormalizedCharge);
                    ClientShieldDrawUtils.DrawEllipticalArcBand(sb, pinUi, innerRx, innerRy, outerRx, outerRy, normFacingDeg, fillDeg, 24, col * (alpha * 0.85f), 0.016f);
                }

                ClientShieldDrawUtils.DrawEllipticalArcOutline(sb, pinUi, outerRx, outerRy, normFacingDeg, arcDeg, 24, (highlightPin ? UiTextBright : col) * (alpha * 0.92f), highlightPin ? 2.2f : 1.8f, dashed: false, useGuiLine: true);
                ClientShieldDrawUtils.DrawEllipticalSectorTicks(sb, pinUi, innerRx - 1.5f, innerRy - 1.5f, outerRx + 3.5f, outerRy + 3.5f, normFacingDeg, arcDeg, col * alpha, endThickness: 1.6f, midThickness: 2.0f, useGuiLine: true);
            }

            DrawGlowDot(sb, pinUi, highlightPin ? 7.5f : 6.5f, col * ((state.IsEnabled ? 0.90f : 0.40f) * alphaScale));
            if (highlightPin)
            {
                DrawSelectedUnitReticle(sb, pinUi, now);
            }
        }

        private static void DrawBreachSealCoverageRingOnDiagram(
            SpriteBatch sb,
            ShieldRuntimeState state,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            float uiAvgScale,
            float alphaScale = 1.0f,
            bool highlightPin = false)
        {
            if (state.Item == null || state.Item.Removed) { return; }

            Vector2 emitterUi = parentUiRect.Location + MiniMap.ScaleRectToUI(state.Item, parentUiRect, worldBorders).Center;
            float radiusWorld = state.ShieldDef.RadiusPx > 1f
                ? state.ShieldDef.RadiusPx
                : ShieldDefinitions.GlobalRules.BreachSealRadiusPx;
            float radiusUi = Math.Clamp(radiusWorld * uiAvgScale, 12f, 160f);

            Color sealCol = state.IsOperational ? UiGreen : (state.IsEnabled ? UiOrange : UiMutedWarm);
            float ringAlpha = (state.IsOperational ? 0.72f : 0.30f) * alphaScale;

            DrawGlowDot(sb, emitterUi, highlightPin ? 8f : 7f, sealCol * ((state.IsEnabled ? 0.95f : 0.40f) * alphaScale));
            if (highlightPin)
            {
                DrawSelectedUnitReticle(sb, emitterUi, Timing.TotalTime);
            }
            DrawUiEllipseOutline(sb, emitterUi, radiusUi, radiusUi, 36, sealCol * ringAlpha, highlightPin ? 2.2f : 1.8f, dashed: false);
            float innerRingR = Math.Max(4f, radiusUi - 3f);
            DrawUiEllipseOutline(sb, emitterUi, innerRingR, innerRingR, 36, sealCol * (ringAlpha * 0.28f), 4.0f, dashed: false);
        }

        private static void DrawConsoleBreachGapMarkers(
            SpriteBatch sb,
            Submarine sub,
            RectangleF parentUiRect,
            RectangleF worldBorders,
            double now,
            float alphaScale = 1.0f)
        {
            var gaps = Gap.GapList;
            if (gaps == null) { return; }

            float pulse = 0.55f + 0.45f * (0.5f + 0.5f * (float)Math.Sin(now * 8.0));
            float markerAlpha = pulse * alphaScale;

            var sealedGaps = SubmarineShieldManager.Instance?.SealedGaps;
            for (int i = 0; i < gaps.Count; i++)
            {
                var gap = gaps[i];
                if (gap == null || gap.Removed || gap.Submarine != sub) { continue; }
                if (gap.IsRoomToRoom || gap.ConnectedDoor != null || gap.IsHidden || gap.Open <= 0.05f) { continue; }

                bool sealedByAny = sealedGaps != null && sealedGaps.ContainsKey(gap);

                Vector2 gapUi = parentUiRect.Location + MiniMap.ScaleRectToUI(gap, parentUiRect, worldBorders).Center;
                Color gapCol = sealedByAny ? UiGreen : UiRed;
                DrawGlowDot(sb, gapUi, 6.5f + pulse * 3f, gapCol * markerAlpha);
                float markerR = 6f + pulse * 4f;
                DrawUiEllipseOutline(sb, gapUi, markerR, markerR, 16, gapCol * (0.85f * markerAlpha), 1.6f, dashed: !sealedByAny && IsColorblindSafe);
                if (!sealedByAny && IsColorblindSafe)
                {
                    float xArm = markerR * 0.65f;
                    GUI.DrawLine(sb, gapUi + new Vector2(-xArm, -xArm), gapUi + new Vector2(xArm, xArm), gapCol * (0.95f * markerAlpha), width: 1.8f);
                    GUI.DrawLine(sb, gapUi + new Vector2(-xArm, xArm), gapUi + new Vector2(xArm, -xArm), gapCol * (0.95f * markerAlpha), width: 1.8f);
                }
            }
        }

        private static void DrawRecentHitTick(
            SpriteBatch sb,
            ShieldRuntimeState state,
            Vector2 centerUi,
            float uiRx,
            float uiRy,
            double now,
            float alphaScale = 1.0f)
        {
            if (!TryResolveLastHitAngleAndAge(state, now, out float angleDeg, out float ageSec)) { return; }

            float fade = 1f - Math.Clamp(ageSec / (float)HitTickFadeDurationSec, 0f, 1f);
            float pulse = 0.65f + 0.35f * (0.5f + 0.5f * MathF.Sin((float)(now * 16.0)));
            float alpha = fade * fade * pulse * alphaScale;
            float radDraw = -angleDeg * ShieldMath.DegToRad;
            Vector2 dir = new Vector2((float)Math.Cos(radDraw), (float)Math.Sin(radDraw));
            float r = ShieldMath.ComputeEllipseRadiusAtAngle(uiRx, uiRy, angleDeg);
            Vector2 surfUi = centerUi + dir * r;

            DrawDirectionalImpactChevron(sb, surfUi, dir, UiRed, alpha, fade);
        }

        private static void DrawCoreRecentHitTick(
            SpriteBatch sb,
            ShieldRuntimeState state,
            in UiCoreEnvelope coreEnv,
            double now,
            float alphaScale = 1.0f)
        {
            if (!TryResolveLastHitAngleAndAge(state, now, out float angleDeg, out float ageSec)) { return; }

            float fade = 1f - Math.Clamp(ageSec / (float)HitTickFadeDurationSec, 0f, 1f);
            float pulse = 0.65f + 0.35f * (0.5f + 0.5f * MathF.Sin((float)(now * 16.0)));
            float alpha = fade * fade * pulse * alphaScale;
            SampleCoreContourUi(in coreEnv, angleDeg, out Vector2 surfUi, out Vector2 normUi);

            DrawDirectionalImpactChevron(sb, surfUi, normUi, UiRed, alpha, fade);
        }

        private static bool TryResolveLastHitAngleAndAge(
            ShieldRuntimeState state,
            double now,
            out float angleDeg,
            out float ageSec)
        {
            if (state.Item != null &&
                SubmarineShieldManager.TryGetLastSubmarineImpact(state.Item, out float worldAngleRad, out float mgrAge))
            {
                angleDeg = ShieldMath.NormalizeAngleDeg(worldAngleRad * ShieldMath.RadToDeg);
                ageSec = mgrAge;
                return ageSec >= 0f && ageSec <= (float)HitTickFadeDurationSec;
            }

            double age = now - state.LastHitTime;
            if (state.LastHitTime > 0.0 && age >= 0.0 && age <= HitTickFadeDurationSec)
            {
                angleDeg = ShieldMath.NormalizeAngleDeg(state.LastImpactAngleDeg);
                ageSec = (float)age;
                return true;
            }

            angleDeg = 0f;
            ageSec = 0f;
            return false;
        }

        /// <summary>
        /// Draws a crisp flashing inward-pointing directional impact chevron along the struck hull contour
        /// so the Console operator can immediately snap Focus Mode toward incoming threats.
        /// </summary>
        private static void DrawDirectionalImpactChevron(
            SpriteBatch sb,
            Vector2 surfUi,
            Vector2 outNormUi,
            Color baseCol,
            float alpha,
            float fade)
        {
            if (alpha <= 0.01f) { return; }

            Vector2 tangent = new Vector2(-outNormUi.Y, outNormUi.X);
            Color col = baseCol * Math.Clamp(alpha, 0f, 1f);
            Color hotCol = Color.Lerp(baseCol, UiTextBright, 0.45f) * Math.Clamp(alpha, 0f, 1f);

            // Radial strike tick piercing the shield contour + glow dot
            GUI.DrawLine(sb, surfUi - outNormUi * 5f, surfUi + outNormUi * 10f, col, width: 2.6f);
            DrawGlowDot(sb, surfUi + outNormUi * 2f, 6.5f * (0.65f + 0.35f * fade), col);

            // Inward-pointing tactical chevron outside the contour (pointing toward the impacted sector)
            float slide = (1f - fade) * 3.5f;
            Vector2 tip = surfUi + outNormUi * (7f + slide);
            Vector2 leftWing = tip + outNormUi * 8.5f - tangent * 7.5f;
            Vector2 rightWing = tip + outNormUi * 8.5f + tangent * 7.5f;
            GUI.DrawLine(sb, leftWing, tip, hotCol, width: 2.4f);
            GUI.DrawLine(sb, rightWing, tip, hotCol, width: 2.4f);

            // Secondary fainter outer chevron echo for immediate threat-direction readability
            Vector2 tip2 = tip + outNormUi * 6.5f;
            Vector2 leftWing2 = tip2 + outNormUi * 6.5f - tangent * 6.0f;
            Vector2 rightWing2 = tip2 + outNormUi * 6.5f + tangent * 6.0f;
            GUI.DrawLine(sb, leftWing2, tip2, col * 0.60f, width: 1.8f);
            GUI.DrawLine(sb, rightWing2, tip2, col * 0.60f, width: 1.8f);
        }

        private static void DrawDiagramCaptions(
            DiegeticPanel panel,
            SpriteBatch sb,
            Rectangle clipRect,
            ShieldRuntimeState? selectedState)
        {
            var font = GUIStyle.SmallFont;
            if (font == null) { return; }

            int inset = Math.Max(10, GUI.IntScale(10f));
            bool canAim = panel.Archetype == PanelArchetype.SubConsole &&
                          selectedState != null &&
                          selectedState.ShieldDef.SupportsFocusMode;

            if (canAim)
            {
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(panel.LocalAimAngleDeg))) % 360;
                if (panel.CacheDiagramCaptionMode != 0 || panel.CacheDiagramCaptionDeg != deg)
                {
                    panel.CacheDiagramCaptionMode = 0;
                    panel.CacheDiagramCaptionDeg = deg;
                    panel.CacheDiagramCaptionText = $"{GetLoc("shield.ui.bearing", "Bearing")}: {deg:D3}°";
                }
                Vector2 aimSz = font.MeasureString(panel.CacheDiagramCaptionText);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - aimSz.Y - inset),
                    panel.CacheDiagramCaptionText,
                    UiTextNormal,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);

                bool isPreAiming = !selectedState!.FocusMode && (panel.IsDraggingAim || Timing.TotalTime < panel.AimLockUntil);
                string hint = isPreAiming
                    ? GetLoc("shield.ui.aim.preaim", "Pre-aiming Focus bearing (enable Focus Mode to project)")
                    : GetLoc("shield.ui.clickdragaim", "Click or drag diagram to aim");
                Color hintCol = isPreAiming
                    ? UiOrange
                    : UiMutedWarm;
                Vector2 hintSz = font.MeasureString(hint);
                if (clipRect.Width > aimSz.X + hintSz.X + inset * 2 + 12f)
                {
                    GUI.DrawString(
                        sb,
                        new Vector2(clipRect.Right - hintSz.X - inset, clipRect.Bottom - hintSz.Y - inset),
                        hint,
                        hintCol,
                        backgroundColor: Color.Black * 0.75f,
                        backgroundPadding: 4,
                        font: font);
                }
            }
            else if (panel.SelectedUnitIsTurretAddon)
            {
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(panel.TurretAddonBearingDeg))) % 360;
                if (panel.CacheDiagramCaptionMode != 2 || panel.CacheDiagramCaptionDeg != deg)
                {
                    panel.CacheDiagramCaptionMode = 2;
                    panel.CacheDiagramCaptionDeg = deg;
                    panel.CacheDiagramCaptionText = $"{GetLoc("shield.ui.turretshield", "Turret Shield")} · {deg:D3}°";
                }
                Vector2 turretSz = font.MeasureString(panel.CacheDiagramCaptionText);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - turretSz.Y - inset),
                    panel.CacheDiagramCaptionText,
                    UiBlue,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);
            }
            else if (panel.SelectedUnitIsFixedBarrier)
            {
                int deg = ((int)Math.Round(ShieldMath.NormalizeAngleDeg(panel.FixedBarrierBearingDeg))) % 360;
                if (panel.CacheDiagramCaptionMode != 1 || panel.CacheDiagramCaptionDeg != deg)
                {
                    panel.CacheDiagramCaptionMode = 1;
                    panel.CacheDiagramCaptionDeg = deg;
                    panel.CacheDiagramCaptionText = $"{GetLoc("shield.ui.fixedbarrier", "Fixed Barrier")} · {deg:D3}°";
                }
                Vector2 fixedSz = font.MeasureString(panel.CacheDiagramCaptionText);
                GUI.DrawString(
                    sb,
                    new Vector2(clipRect.Left + inset, clipRect.Bottom - fixedSz.Y - inset),
                    panel.CacheDiagramCaptionText,
                    UiBlue,
                    backgroundColor: Color.Black * 0.75f,
                    backgroundPadding: 4,
                    font: font);
            }
        }

        private static void DrawCenteredDiagramNote(SpriteBatch sb, Rectangle rect, string text, Color color)
        {
            var font = GUIStyle.Font ?? GUIStyle.SmallFont;
            if (font == null || string.IsNullOrEmpty(text)) { return; }
            Vector2 sz = font.MeasureString(text);
            Vector2 pos = rect.Center.ToVector2() - sz * 0.5f;
            GUI.DrawString(sb, pos, text, color, backgroundColor: Color.Black * 0.75f, backgroundPadding: 4, font: font);
        }

        private static void DrawDashedAimVector(SpriteBatch sb, Vector2 origin, float worldAngleDeg, float length, Color color)
        {
            float radDraw = -ShieldMath.NormalizeAngleDeg(worldAngleDeg) * ShieldMath.DegToRad;
            Vector2 dir = new Vector2((float)Math.Cos(radDraw), (float)Math.Sin(radDraw));

            const float dashLen = 7f;
            const float gapLen = 5f;
            float dist = 6f;
            while (dist < length)
            {
                float end = Math.Min(length, dist + dashLen);
                GUI.DrawLine(sb, origin + dir * dist, origin + dir * end, color, width: 1.6f);
                dist += dashLen + gapLen;
            }

            Vector2 tip = origin + dir * length;
            Vector2 perp = new Vector2(-dir.Y, dir.X);
            GUI.DrawLine(sb, tip, tip - dir * 6f + perp * 4f, color, width: 1.8f);
            GUI.DrawLine(sb, tip, tip - dir * 6f - perp * 4f, color, width: 1.8f);
        }

        private static void SampleCoreContourUi(
            in UiCoreEnvelope coreEnv,
            float worldBearingDeg,
            out Vector2 surfaceUi,
            out Vector2 outwardNormalUi)
        {
            if (coreEnv.HasRoundedEnv)
            {
                ShieldMath.SampleRoundedBoxAtBearing(in coreEnv.WorldEnv, worldBearingDeg, out Vector2 worldPt, out Vector2 worldNorm);
                surfaceUi = new Vector2(
                    coreEnv.CenterUi.X + (worldPt.X - coreEnv.WorldEnv.Center.X) * coreEnv.EnvScaleX,
                    coreEnv.CenterUi.Y - (worldPt.Y - coreEnv.WorldEnv.Center.Y) * coreEnv.EnvScaleY);
                Vector2 uiNorm = new Vector2(
                    worldNorm.X / Math.Max(1e-4f, coreEnv.EnvScaleX),
                    -worldNorm.Y / Math.Max(1e-4f, coreEnv.EnvScaleY));
                float nLen = uiNorm.Length();
                if (nLen > 1e-5f)
                {
                    outwardNormalUi = uiNorm / nLen;
                    return;
                }
            }

            surfaceUi = ClientShieldDrawUtils.SampleUiEllipsePoint(coreEnv.CenterUi, coreEnv.UiRx, coreEnv.UiRy, worldBearingDeg);
            Vector2 rel = surfaceUi - coreEnv.CenterUi;
            float len = rel.Length();
            if (len > 1e-4f)
            {
                outwardNormalUi = rel / len;
            }
            else
            {
                float radDraw = -ShieldMath.NormalizeAngleDeg(worldBearingDeg) * ShieldMath.DegToRad;
                outwardNormalUi = new Vector2(MathF.Cos(radDraw), MathF.Sin(radDraw));
            }
        }

        private static void DrawUiCoreContourOutline(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float offsetPx,
            Color color,
            float thickness,
            bool dashed)
        {
            if (!coreEnv.HasRoundedEnv)
            {
                DrawUiEllipseOutline(
                    sb,
                    coreEnv.CenterUi,
                    Math.Max(6f, coreEnv.UiRx + offsetPx),
                    Math.Max(6f, coreEnv.UiRy + offsetPx),
                    44,
                    color,
                    thickness,
                    dashed);
                return;
            }

            float innerW = Math.Max(0f, coreEnv.WorldEnv.InnerHalfW * coreEnv.EnvScaleX);
            float innerH = Math.Max(0f, coreEnv.WorldEnv.InnerHalfH * coreEnv.EnvScaleY);
            float cornerRx = Math.Max(1.5f, coreEnv.WorldEnv.CornerR * coreEnv.EnvScaleX + offsetPx);
            float cornerRy = Math.Max(1.5f, coreEnv.WorldEnv.CornerR * coreEnv.EnvScaleY + offsetPx);
            Vector2 c = coreEnv.CenterUi;

            int dashIdx = 0;

            Vector2 topLeft = new Vector2(c.X - innerW, c.Y - (innerH + cornerRy));
            Vector2 topRight = new Vector2(c.X + innerW, c.Y - (innerH + cornerRy));
            Vector2 rightTop = new Vector2(c.X + (innerW + cornerRx), c.Y - innerH);
            Vector2 rightBot = new Vector2(c.X + (innerW + cornerRx), c.Y + innerH);
            Vector2 botRight = new Vector2(c.X + innerW, c.Y + (innerH + cornerRy));
            Vector2 botLeft = new Vector2(c.X - innerW, c.Y + (innerH + cornerRy));
            Vector2 leftBot = new Vector2(c.X - (innerW + cornerRx), c.Y + innerH);
            Vector2 leftTop = new Vector2(c.X - (innerW + cornerRx), c.Y - innerH);

            DrawPerimeterStraight(sb, topLeft, topRight, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X + innerW, c.Y - innerH), cornerRx, cornerRy, -MathHelper.PiOver2, 0f, color, thickness, dashed, ref dashIdx);
            DrawPerimeterStraight(sb, rightTop, rightBot, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X + innerW, c.Y + innerH), cornerRx, cornerRy, 0f, MathHelper.PiOver2, color, thickness, dashed, ref dashIdx);
            DrawPerimeterStraight(sb, botRight, botLeft, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X - innerW, c.Y + innerH), cornerRx, cornerRy, MathHelper.PiOver2, MathHelper.Pi, color, thickness, dashed, ref dashIdx);
            DrawPerimeterStraight(sb, leftBot, leftTop, color, thickness, dashed, ref dashIdx);
            DrawPerimeterCornerArc(sb, new Vector2(c.X - innerW, c.Y - innerH), cornerRx, cornerRy, MathHelper.Pi, MathHelper.Pi + MathHelper.PiOver2, color, thickness, dashed, ref dashIdx);

            static void DrawPerimeterStraight(
                SpriteBatch spriteBatch,
                Vector2 a,
                Vector2 b,
                Color col,
                float width,
                bool isDashed,
                ref int dashCounter)
            {
                float len = Vector2.Distance(a, b);
                if (len < 0.5f) { return; }
                if (!isDashed)
                {
                    GUI.DrawLine(spriteBatch, a, b, col, width: width);
                    return;
                }

                int steps = Math.Clamp((int)MathF.Round(len / 5.5f), 2, 32);
                Vector2 prev = a;
                for (int i = 1; i <= steps; i++)
                {
                    Vector2 next = Vector2.Lerp(a, b, (float)i / steps);
                    if ((dashCounter++ & 1) == 0)
                    {
                        GUI.DrawLine(spriteBatch, prev, next, col, width: width);
                    }
                    prev = next;
                }
            }

            static void DrawPerimeterCornerArc(
                SpriteBatch spriteBatch,
                Vector2 cornerCenter,
                float rx,
                float ry,
                float startRad,
                float endRad,
                Color col,
                float width,
                bool isDashed,
                ref int dashCounter)
            {
                const int cornerSegs = 8;
                float step = (endRad - startRad) / cornerSegs;
                Vector2 prev = new Vector2(
                    cornerCenter.X + MathF.Cos(startRad) * rx,
                    cornerCenter.Y + MathF.Sin(startRad) * ry);
                for (int i = 1; i <= cornerSegs; i++)
                {
                    float a = startRad + i * step;
                    Vector2 next = new Vector2(
                        cornerCenter.X + MathF.Cos(a) * rx,
                        cornerCenter.Y + MathF.Sin(a) * ry);
                    if (!isDashed || (dashCounter++ & 1) == 0)
                    {
                        GUI.DrawLine(spriteBatch, prev, next, col, width: width);
                    }
                    prev = next;
                }
            }
        }

        private static void DrawUiCoreArcBand(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float innerDepthPx,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float depth)
        {
            Texture2D? tex = GUI.WhiteTexture;
            if (tex == null || arcWidthDeg <= 0.1f) { return; }

            int segs = Math.Clamp(segments, 4, MaxDiagramArcSegments);
            // Sweep world bearing DECREASING so draw-space (+Y down) angle increases CW (front-facing under CullCounterClockwiseFace)
            float startDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float stepDeg = -arcWidthDeg / segs;
            var verts = ClientShieldDrawUtils.SharedArcVerts;

            SampleCoreBandEdge(in coreEnv, startDeg, innerDepthPx, outerOffsetPx, out Vector2 in0, out Vector2 out0);
            for (int i = 0; i < segs; i++)
            {
                float nextDeg = startDeg + (i + 1) * stepDeg;
                SampleCoreBandEdge(in coreEnv, nextDeg, innerDepthPx, outerOffsetPx, out Vector2 in1, out Vector2 out1);

                int q = i * 4;
                verts[q + 0] = new VertexPositionColorTexture(new Vector3(out0.X, out0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                verts[q + 1] = new VertexPositionColorTexture(new Vector3(out1.X, out1.Y, 0f), color, new Vector2(0.5f, 0.5f));
                verts[q + 2] = new VertexPositionColorTexture(new Vector3(in0.X, in0.Y, 0f), color, new Vector2(0.5f, 0.5f));
                verts[q + 3] = new VertexPositionColorTexture(new Vector3(in1.X, in1.Y, 0f), color, new Vector2(0.5f, 0.5f));

                out0 = out1;
                in0 = in1;
            }

            sb.Draw(tex, verts, depth, segs);

            static void SampleCoreBandEdge(
                in UiCoreEnvelope env,
                float deg,
                float inDepth,
                float outOff,
                out Vector2 innerPt,
                out Vector2 outerPt)
            {
                SampleCoreContourUi(in env, deg, out Vector2 surf, out Vector2 norm);
                float distToCenter = Vector2.Distance(surf, env.CenterUi);
                float clampedIn = Math.Min(inDepth, Math.Max(3f, distToCenter - 4f));
                innerPt = surf - norm * clampedIn;
                outerPt = surf + norm * outOff;
            }
        }

        private static void DrawUiCoreArcOutline(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            int segments,
            Color color,
            float thickness,
            bool dashed = false)
        {
            int segs = Math.Max(4, segments);
            float startDeg = facingDegWorld - arcWidthDeg * 0.5f;
            float stepDeg = arcWidthDeg / segs;

            SampleCoreContourUi(in coreEnv, startDeg, out Vector2 s0, out Vector2 n0);
            Vector2 prev = s0 + n0 * outerOffsetPx;
            for (int i = 1; i <= segs; i++)
            {
                SampleCoreContourUi(in coreEnv, startDeg + i * stepDeg, out Vector2 s1, out Vector2 n1);
                Vector2 next = s1 + n1 * outerOffsetPx;
                if (!dashed || (i & 1) == 1)
                {
                    GUI.DrawLine(sb, prev, next, color, width: thickness);
                }
                prev = next;
            }
        }

        private static void DrawUiCoreSectorEndTicks(
            SpriteBatch sb,
            in UiCoreEnvelope coreEnv,
            float innerDepthPx,
            float midStartOffsetPx,
            float outerOffsetPx,
            float facingDegWorld,
            float arcWidthDeg,
            Color color)
        {
            float leftDeg = facingDegWorld + arcWidthDeg * 0.5f;
            float rightDeg = facingDegWorld - arcWidthDeg * 0.5f;

            SampleCoreContourUi(in coreEnv, leftDeg, out Vector2 leftSurf, out Vector2 leftNorm);
            float leftIn = Math.Min(innerDepthPx, Math.Max(3f, Vector2.Distance(leftSurf, coreEnv.CenterUi) - 4f));
            GUI.DrawLine(sb, leftSurf - leftNorm * leftIn, leftSurf + leftNorm * outerOffsetPx, color, width: 1.6f);

            SampleCoreContourUi(in coreEnv, rightDeg, out Vector2 rightSurf, out Vector2 rightNorm);
            float rightIn = Math.Min(innerDepthPx, Math.Max(3f, Vector2.Distance(rightSurf, coreEnv.CenterUi) - 4f));
            GUI.DrawLine(sb, rightSurf - rightNorm * rightIn, rightSurf + rightNorm * outerOffsetPx, color, width: 1.6f);

            SampleCoreContourUi(in coreEnv, facingDegWorld, out Vector2 midSurf, out Vector2 midNorm);
            GUI.DrawLine(sb, midSurf + midNorm * midStartOffsetPx, midSurf + midNorm * (outerOffsetPx + 3f), color, width: 2.0f);
        }

        private static void DrawUiEllipseOutline(
            SpriteBatch sb,
            Vector2 center,
            float rx,
            float ry,
            int segments,
            Color color,
            float thickness,
            bool dashed)
        {
            float step = MathHelper.TwoPi / segments;
            Vector2 prev = new Vector2(center.X + rx, center.Y);
            for (int i = 1; i <= segments; i++)
            {
                float a = i * step;
                Vector2 next = new Vector2(center.X + (float)Math.Cos(a) * rx, center.Y + (float)Math.Sin(a) * ry);
                if (!dashed || (i & 1) == 0)
                {
                    GUI.DrawLine(sb, prev, next, color, width: thickness);
                }
                prev = next;
            }
        }

        private static void DrawGlowDot(SpriteBatch sb, Vector2 pos, float radius, Color color)
        {
            var uiSprite = GUIStyle.UIGlowSolidCircular?.Value;
            if (uiSprite?.Sprite != null)
            {
                float diameter = radius * 2.2f;
                float scale = diameter / Math.Max(1f, uiSprite.Sprite.size.X);
                uiSprite.Sprite.Draw(sb, pos, color, uiSprite.Sprite.Origin, 0f, scale);
            }
            else
            {
                DrawUiEllipseOutline(sb, pos, radius, radius, 12, color, 2.0f, dashed: false);
            }
        }

        private static Color ResolveDiagramShieldColor(ShieldRuntimeState state, double now, out float alpha)
        {
            if (!state.IsEnabled || state.IsInterferenceDisabled)
            {
                alpha = 0.25f;
                return UiMutedWarm;
            }
            if (state.IsEmpDisrupted)
            {
                alpha = 0.70f;
                return UiViolet;
            }
            if (state.IsCollapsed)
            {
                alpha = 0.70f;
                return UiRed;
            }

            Color col = ShieldWorldRenderer.GetShieldDisplayColor(state, now, out float aMult, out float hitBoost);
            alpha = Math.Clamp((0.82f + hitBoost * 0.18f) * aMult, 0.30f, 1.0f);
            return col;
        }
    }
}

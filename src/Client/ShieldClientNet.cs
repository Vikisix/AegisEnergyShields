using System;
using System.Collections.Generic;
using System.IO;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-side networking, singleplayer VFX bridge, positional distortion, and directional audio
    /// player for Aegis Energy Shields.
    /// <list type="bullet">
    ///   <item><description>Multiplayer Client (<c>GameMain.NetworkMember?.IsClient == true</c>): receives typed <see cref="AegisNetHeader"/> packets via native <see cref="IGameNetwork"/>.</description></item>
    ///   <item><description>Singleplayer (<c>GameMain.NetworkMember == null</c>): subscribes directly to <see cref="ShieldEventHub"/> VFX events for identical instant visuals and audio with zero duplicate triggering.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldClientNet
    {
        public static ShieldClientNet? Instance { get; private set; }

        private const double ContinuousControlIntervalSec = 0.066; // ~15 Hz continuous drag cap
        private const double PendingStateTtlSec = 5.0;
        private const int MaxPendingUnmatchedStates = 256;
        private const byte ProtocolVersion = 2;

        private static bool IsMultiplayerClient => GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient;

        private readonly Dictionary<string, Sound?> _soundCache = new Dictionary<string, Sound?>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _lastSoundPlayTime = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ulong, double> _lastContinuousCtrlSend = new Dictionary<ulong, double>();
        private readonly Dictionary<ushort, (AegisShieldStateRecord Record, double ExpireTime)> _pendingUnmatchedStates =
            new Dictionary<ushort, (AegisShieldStateRecord, double)>();
        private readonly List<ushort> _expiredPendingKeys = new List<ushort>();
        private readonly Random _rng = new Random();

        private bool _initialized;
        private bool _receiversRegistered;
        private bool _requestedInitialSync;
        private double _lastClientScanTime = -999.0;
        private string? _cachedDlcDir;
        private bool _dlcDirResolved;

        public void Initialize()
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            ShieldEventHub.OnClientTick += HandleClientTick;
            ShieldEventHub.OnShieldHitVfx += HandleLocalHitVfx;
            ShieldEventHub.OnShieldBreakVfx += HandleLocalBreakVfx;
            ShieldEventHub.OnShieldDischargeVfx += HandleLocalDischargeVfx;
            ShieldEventHub.OnCyberWeaponVfx += HandleLocalCyberWeaponVfx;
            ShieldEventHub.OnRoundStarted += HandleRoundStarted;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;

#if CLIENT
            RegisterNetworkReceivers();
#endif
        }

        public void OnLoadCompleted()
        {
            _dlcDirResolved = false;
            _cachedDlcDir = null;
            // Clear cached sound lookups (including any early negative null entries) after content reloads
            _soundCache.Clear();
#if CLIENT
            RegisterNetworkReceivers();
#endif
        }

        internal void OnWorldUnload()
        {
            _requestedInitialSync = false;
            _lastClientScanTime = -999.0;
            _pendingUnmatchedStates.Clear();
            _expiredPendingKeys.Clear();
            _lastContinuousCtrlSend.Clear();
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;
            _receiversRegistered = false;

            ShieldEventHub.OnClientTick -= HandleClientTick;
            ShieldEventHub.OnShieldHitVfx -= HandleLocalHitVfx;
            ShieldEventHub.OnShieldBreakVfx -= HandleLocalBreakVfx;
            ShieldEventHub.OnShieldDischargeVfx -= HandleLocalDischargeVfx;
            ShieldEventHub.OnCyberWeaponVfx -= HandleLocalCyberWeaponVfx;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            // Do NOT Dispose Sound instances here: Barotrauma's SoundManager owns and shares cached Sounds.
            _soundCache.Clear();
            _lastSoundPlayTime.Clear();
            OnWorldUnload();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundStarted()
        {
            _lastSoundPlayTime.Clear();
            OnWorldUnload();
        }

        private void HandleRoundEnded()
        {
            _lastSoundPlayTime.Clear();
            OnWorldUnload();
        }

        /// <summary>
        /// Dispatches a diegetic machine UI control command.
        /// In Singleplayer (<see cref="AegisShieldsMod.IsAuthoritative"/>), invokes
        /// <see cref="ShieldControlDispatcher.ApplyControl"/> directly with zero network round-trip.
        /// In Multiplayer Client, sends a compact <see cref="AegisControlPacket"/> via native
        /// <see cref="IGameNetwork"/> (continuous drags throttled to 15 Hz; discrete toggles &amp; drag releases sent immediately).
        /// </summary>
        public static bool SendOrApplyControl(
            Item? item,
            ShieldControlOp op,
            float value,
            bool isContinuousDrag = false,
            bool isDragEnd = false,
            ushort targetItemId = 0)
        {
            if (item == null || item.Removed) { return false; }

            float clamped = ShieldControlDispatcher.ClampControlValue(op, value);

            if (AegisShieldsMod.IsAuthoritative)
            {
                return ShieldControlDispatcher.ApplyControl(item, op, clamped, Character.Controlled, targetItemId);
            }

#if CLIENT
            var inst = Instance;
            if (inst != null)
            {
                return inst.SendControlToServer(item, op, clamped, isContinuousDrag, isDragEnd, targetItemId);
            }
#endif
            return false;
        }

#if CLIENT
        private bool SendControlToServer(
            Item item,
            ShieldControlOp op,
            float clampedValue,
            bool isContinuousDrag,
            bool isDragEnd,
            ushort targetItemId)
        {
            if (!IsMultiplayerClient || GameMain.Client?.ClientPeer == null) { return false; }

            double now = Timing.TotalTime;
            ulong throttleKey = ((ulong)item.ID << 24) | ((ulong)targetItemId << 8) | (ulong)op;
            bool throttleContinuous = isContinuousDrag && !isDragEnd;

            if (throttleContinuous &&
                _lastContinuousCtrlSend.TryGetValue(throttleKey, out double lastSent) &&
                now - lastSent < ContinuousControlIntervalSec)
            {
                return false;
            }

            try
            {
                var net = AegisServices.GameNetwork;
                if (net == null) { return false; }

                net.Send(AegisNetHeader.Control, new AegisControlPacket
                {
                    ItemId = item.ID,
                    OpCode = (byte)op,
                    Value = clampedValue,
                    TargetItemId = targetItemId
                });

                _lastContinuousCtrlSend[throttleKey] = now;
                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet Control send error: {ex.Message}");
                return false;
            }
        }
#endif

#if CLIENT
        private void RegisterNetworkReceivers()
        {
            if (_receiversRegistered) { return; }
            try
            {
                var net = AegisServices.GameNetwork;
                if (net == null) { return; }

                net.RegisterHandler<AegisNetHeader, AegisStateBatchPacket>(AegisNetHeader.StateBatch, OnReceiveStatePacket);
                net.RegisterHandler<AegisNetHeader, AegisHitPacket>(AegisNetHeader.Hit, OnReceiveHitPacket);
                net.RegisterHandler<AegisNetHeader, AegisBreakPacket>(AegisNetHeader.Break, OnReceiveBreakPacket);
                net.RegisterHandler<AegisNetHeader, AegisDischargePacket>(AegisNetHeader.Discharge, OnReceiveDischargePacket);
                net.RegisterHandler<AegisNetHeader, AegisCyberArcPacket>(AegisNetHeader.CyberArc, OnReceiveCyberArcPacket);
                _receiversRegistered = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet failed to register receivers: {ex.Message}");
            }
        }
#endif

        private void HandleClientTick(float deltaTime)
        {
            if (!IsMultiplayerClient)
            {
                if (_requestedInitialSync || _pendingUnmatchedStates.Count > 0)
                {
                    _requestedInitialSync = false;
                    _pendingUnmatchedStates.Clear();
                }
                return;
            }

#if CLIENT
            if (!_receiversRegistered)
            {
                RegisterNetworkReceivers();
            }

            var gc = GameMain.Client;
            if (gc == null || gc.ClientPeer == null || !gc.GameStarted)
            {
                _requestedInitialSync = false;
                _pendingUnmatchedStates.Clear();
                return;
            }

            // Once the native multiplayer client peer has finished round/mid-round entity streaming, request a full snapshot
            if (!_requestedInitialSync && !gc.MidRoundSyncing)
            {
                try
                {
                    var net = AegisServices.GameNetwork;
                    if (net != null)
                    {
                        net.Send(AegisNetHeader.RequestSync, new AegisRequestSyncPacket { Version = ProtocolVersion });
                        _requestedInitialSync = true;
                    }
                }
                catch
                {
                    // Retry on next tick
                }
            }

            // Mirror shield-boosted depth seals (Vanguard 4,000 m, Combat Suit 6,000 m, Abyssal Suit 7,000 m)
            // locally on MP clients because Character.PressureProtection is not networked and expires 0.1 s after last set.
            ApplyClientPressureProtection();
#endif

            // Ensure newly streamed/spawned shield items on remote clients are registered in ShieldStateStore
            // (poll faster while pending StateBatch records await EntitySpawner arrival).
            double now = Timing.TotalTime;
            double scanInterval = _pendingUnmatchedStates.Count > 0 ? 0.25 : 2.0;
            if (now - _lastClientScanTime >= scanInterval)
            {
                _lastClientScanTime = now;
                ScanClientShieldItems(now);
            }
        }

        private static void ApplyClientPressureProtection()
        {
            // First clear any stale boost from suits that were unequipped, swapped, or moved out of OuterClothes
            var personalStates = ShieldStateStore.ActivePersonalShields;
            for (int i = 0; i < personalStates.Count; i++)
            {
                var st = personalStates[i];
                if (st == null || !st.AppliedPressureBoost) { continue; }

                Character? prevOwner = st.OwnerCharacter;
                bool stillWornInOuter =
                    prevOwner != null && !prevOwner.Removed && !prevOwner.IsDead &&
                    prevOwner.IsHuman && prevOwner.Inventory != null &&
                    st.Item != null && !st.Item.Removed &&
                    ReferenceEquals(prevOwner.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes), st.Item);

                if (!stillWornInOuter)
                {
                    ClearUnequippedClientPressureBoost(prevOwner, st);
                }
            }

            var chars = Character.CharacterList;
            if (chars == null) { return; }

            for (int i = 0; i < chars.Count; i++)
            {
                var ch = chars[i];
                if (ch == null || ch.Removed || ch.IsDead || !ch.IsHuman || ch.Inventory == null) { continue; }

                Item? outer = ch.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
                if (outer == null || outer.Removed) { continue; }
                if (!ShieldStateStore.TryGet(outer, out var st) || st == null) { continue; }

                if (st.ShieldDef.EmergencyPressureProtectionMeters > 0f || st.AppliedPressureBoost)
                {
                    st.OwnerCharacter = ch;
                    PersonalShieldManager.SyncPressureProtectionForState(ch, st);
                }
            }
        }

        private static void ClearUnequippedClientPressureBoost(Character? prevOwner, ShieldRuntimeState state)
        {
            if (prevOwner != null && !prevOwner.Removed && !prevOwner.IsDead)
            {
                float currentBaseDepth = ShieldManagerHelpers.GetEquippedWearableBasePressureProtection(prevOwner);
                if (prevOwner.pressureProtection > currentBaseDepth)
                {
                    prevOwner.pressureProtection = currentBaseDepth;
                }
            }
            state.AppliedPressureBoost = false;
        }

        private void ScanClientShieldItems(double now)
        {
            var items = Item.ItemList;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null || item.Removed) { continue; }
                    if (ShieldDefinitions.TryGet(item, out _))
                    {
                        var st = ShieldStateStore.GetOrCreate(item);
                        if (st != null)
                        {
                            st.OwnerCharacter = item.ParentInventory?.Owner is Character owner && !owner.Removed ? owner : null;
                            if (_pendingUnmatchedStates.Remove(item.ID, out var pending) && now <= pending.ExpireTime)
                            {
                                ApplyStateRecord(st, in pending.Record, now);
                            }
                        }
                    }
                }
            }

            // Expire stale pending records whose items never spawned within TTL
            if (_pendingUnmatchedStates.Count > 0)
            {
                _expiredPendingKeys.Clear();
                foreach (var kv in _pendingUnmatchedStates)
                {
                    if (now > kv.Value.ExpireTime)
                    {
                        _expiredPendingKeys.Add(kv.Key);
                    }
                }
                for (int i = 0; i < _expiredPendingKeys.Count; i++)
                {
                    _pendingUnmatchedStates.Remove(_expiredPendingKeys[i]);
                }
            }
        }

        private void ApplyStateRecord(ShieldRuntimeState state, in AegisShieldStateRecord rec, double now)
        {
            bool hadPriorSync = state.LastSyncTime > 0.0;
            float prevHp = state.CurrentHp;
            float prevMax = state.MaxHp;
            bool prevEnabled = state.IsEnabled;

            bool isDome = state.ShieldDef.Category == ShieldCategory.DeployableDome;
            float facingDeg = isDome ? state.FacingAngleDeg : (rec.AngleQuant / 255f) * 360f;
            float phaseCharge = (rec.PhaseQuant / 255f) * Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
            float livePowerKw = ShieldRuntimeState.DequantizePowerKw(rec.PowerKwQuant);
            float linkedCapPct = AegisShieldStateRecord.DecodeCapacitorPct(rec.CapPctQuant);
            float rechargeRatePct = ShieldRuntimeState.DequantizeRechargePct(rec.RechargePctQuant);

            state.ApplySyncedState(rec.Hp, rec.MaxHp, rec.Flags, facingDeg, phaseCharge, livePowerKw, linkedCapPct, rechargeRatePct);
            if (AegisShieldStateRecord.TryDecodeMountLimits(
                rec.MountCenterQuant,
                rec.MountSweepQuant,
                out float syncedMountCenter,
                out float syncedMountSweep))
            {
                state.MountCenterDeg = syncedMountCenter;
                state.MountSweepDeg = syncedMountSweep;
                state.HasExplicitMountLimits = true;
            }
            if (isDome)
            {
                ShieldDefinitions.ResolveDomeRadiusBounds(state.ShieldDef, out float minR, out float maxR, out _);
                state.DomeRadiusPx = ShieldRuntimeState.DequantizeDomeRadius(rec.AngleQuant, minR, maxR);
            }
            state.LastSyncTime = now;

            Character? prevOwner = state.OwnerCharacter;
            Character? newOwner = state.Item?.ParentInventory?.Owner is Character owner && !owner.Removed ? owner : null;
            if (state.AppliedPressureBoost && prevOwner != null && !ReferenceEquals(prevOwner, newOwner))
            {
                ClearUnequippedClientPressureBoost(prevOwner, state);
            }
            state.OwnerCharacter = newOwner;

            // Suppress transition audio on initial snapshot (hadPriorSync == false) to avoid join-time sound spam
            if (hadPriorSync)
            {
                if (prevEnabled != state.IsEnabled && state.Item != null)
                {
                    PlayShieldSound("ActivateToggle", state.Item.WorldPosition, 0.7f);
                }
                else if (prevMax > 1f && prevHp < prevMax * 0.96f && state.CurrentHp >= state.MaxHp * 0.995f && state.Item != null)
                {
                    if (IsLocalPlayerRelevant(state))
                    {
                        PlayShieldSound("RechargeFull", state.Item.WorldPosition, 0.65f);
                    }
                }
            }
        }

        // ---- Network Packet Handlers (MP Client) ----

#if CLIENT
        private void OnReceiveStatePacket(AegisStateBatchPacket packet)
        {
            if (!_initialized || !IsMultiplayerClient) { return; }

            try
            {
                var entries = packet.Entries;
                if (entries == null || entries.Length == 0) { return; }

                int safeCount = Math.Min(entries.Length, AegisStateBatchPacket.MaxEntries);
                double now = Timing.TotalTime;

                for (int i = 0; i < safeCount; i++)
                {
                    AegisShieldStateRecord rec = entries[i];
                    if (!float.IsFinite(rec.Hp) || !float.IsFinite(rec.MaxHp) || rec.MaxHp <= 0f) { continue; }

                    var state = ShieldStateStore.FindByItemId(rec.ItemId);
                    if (state == null &&
                        Entity.FindEntityByID(rec.ItemId) is Item liveItem &&
                        !liveItem.Removed &&
                        ShieldDefinitions.TryGet(liveItem, out _))
                    {
                        state = ShieldStateStore.GetOrCreate(liveItem);
                    }

                    if (state == null)
                    {
                        // Buffer unmatched records briefly (~5s) so newly fabricated/swapped items receive state upon spawn
                        if (_pendingUnmatchedStates.Count < MaxPendingUnmatchedStates || _pendingUnmatchedStates.ContainsKey(rec.ItemId))
                        {
                            _pendingUnmatchedStates[rec.ItemId] = (rec, now + PendingStateTtlSec);
                        }
                        continue;
                    }

                    _pendingUnmatchedStates.Remove(rec.ItemId);
                    ApplyStateRecord(state, in rec, now);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet StateBatch handle error: {ex.Message}");
            }
        }

        private void OnReceiveHitPacket(AegisHitPacket packet)
        {
            if (!_initialized || !IsMultiplayerClient) { return; }

            try
            {
                ushort itemId = packet.ItemId;
                short relX = packet.RelX;
                short relY = packet.RelY;
                byte intensityQuant = packet.IntensityQuant;
                byte hitFlags = packet.HitFlags;

                bool isEmp = (hitFlags & (1 << 0)) != 0;
                bool broke = (hitFlags & (1 << 1)) != 0;
                bool isSubmarine = (hitFlags & (1 << 2)) != 0;
                bool isDome = (hitFlags & (1 << 3)) != 0;
                int sector = (hitFlags >> 4) & 0x0F;

                var state = ShieldStateStore.FindByItemId(itemId);
                Item? item = state?.Item ?? Entity.FindEntityByID(itemId) as Item;
                if (item == null || item.Removed) { return; }

                Vector2 anchor = AegisNetPackets.ComputeHitAnchor(item, isSubmarine);
                Vector2 hitWorldPos = anchor + new Vector2(relX, relY);

                // Compute localized glow-lobe bearing relative to the shield's true geometric center:
                // turret/retrofit umbrellas measure bearing from the emitter item itself; 360° cores from envelope center.
                Vector2 angleOrigin = anchor;
                if (state != null)
                {
                    if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional &&
                        state.Item != null && !state.Item.Removed)
                    {
                        angleOrigin = state.Item.WorldPosition;
                    }
                    else if (isSubmarine && item.Submarine != null &&
                             ShieldMath.TryGetSubmarineRoundedBox(item.Submarine, ShieldDefinitions.Settings.OuterEnvelopePaddingPx, out var env))
                    {
                        angleOrigin = env.Center;
                    }
                }

                Vector2 angleDelta = hitWorldPos - angleOrigin;
                float impactAngleDeg = angleDelta.LengthSquared() > 1e-4f
                    ? ShieldMath.VectorToAngleDeg(angleDelta)
                    : sector * 22.5f;

                float intensity = Math.Clamp(intensityQuant / 127.5f, 0.2f, 2.0f);
                Color color = state != null ? state.ShieldDef.ShieldColor : new Color(126, 242, 255, 255);

                if (state != null)
                {
                    state.LastHitTime = Timing.TotalTime;
                    state.LastHitWorldPos = hitWorldPos;
                    state.LastImpactAngleDeg = impactAngleDeg;
                }

                DispatchHitVfx(new ShieldHitEventArgs
                {
                    ItemId = itemId,
                    HitWorldPos = hitWorldPos,
                    DamageAbsorbed = intensity * 50f,
                    Intensity = intensity,
                    IsEmp = isEmp,
                    Broke = broke,
                    IsSubmarine = isSubmarine,
                    IsDome = isDome,
                    ImpactAngleDeg = impactAngleDeg,
                    ShieldColor = color
                });
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet Hit handle error: {ex.Message}");
            }
        }

        private void OnReceiveBreakPacket(AegisBreakPacket packet)
        {
            if (!_initialized || !IsMultiplayerClient) { return; }

            try
            {
                if (!float.IsFinite(packet.WorldX) || !float.IsFinite(packet.WorldY)) { return; }

                byte flags = packet.BreakFlags;
                bool isEmp = (flags & (1 << 0)) != 0;
                bool isSubmarine = (flags & (1 << 1)) != 0;
                bool isDome = (flags & (1 << 2)) != 0;

                DispatchBreakVfx(new ShieldBreakEventArgs
                {
                    ItemId = packet.ItemId,
                    WorldPos = new Vector2(packet.WorldX, packet.WorldY),
                    IsEmp = isEmp,
                    IsSubmarine = isSubmarine,
                    IsDome = isDome,
                    ShieldColor = packet.ShieldColor
                });
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet Break handle error: {ex.Message}");
            }
        }

        private void OnReceiveDischargePacket(AegisDischargePacket packet)
        {
            if (!_initialized || !IsMultiplayerClient) { return; }

            try
            {
                if (!float.IsFinite(packet.WorldX) || !float.IsFinite(packet.WorldY) || !float.IsFinite(packet.RadiusPx)) { return; }

                DispatchDischargeVfx(new ShieldDischargeEventArgs
                {
                    ItemId = packet.ItemId,
                    WorldPos = new Vector2(packet.WorldX, packet.WorldY),
                    RadiusPx = Math.Clamp(packet.RadiusPx, 32f, 600f),
                    Intensity = Math.Clamp(packet.IntensityQuant / 127.5f, 0.25f, 2.0f),
                    ShieldColor = packet.ShieldColor
                });
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet Discharge handle error: {ex.Message}");
            }
        }

        private void OnReceiveCyberArcPacket(AegisCyberArcPacket packet)
        {
            if (!_initialized || !IsMultiplayerClient) { return; }

            try
            {
                if (!float.IsFinite(packet.StartX) || !float.IsFinite(packet.StartY) ||
                    !float.IsFinite(packet.EndX) || !float.IsFinite(packet.EndY))
                {
                    return;
                }

                byte chainCount = (byte)Math.Clamp((int)packet.ChainCount, 0, 2);
                Vector2 chain1 = Vector2.Zero;
                Vector2 chain2 = Vector2.Zero;
                if (chainCount >= 1)
                {
                    if (float.IsFinite(packet.Chain1X) && float.IsFinite(packet.Chain1Y))
                    {
                        chain1 = new Vector2(packet.Chain1X, packet.Chain1Y);
                    }
                    else
                    {
                        chainCount = 0;
                    }
                }
                if (chainCount >= 2)
                {
                    if (float.IsFinite(packet.Chain2X) && float.IsFinite(packet.Chain2Y))
                    {
                        chain2 = new Vector2(packet.Chain2X, packet.Chain2Y);
                    }
                    else
                    {
                        chainCount = 1;
                    }
                }

                var args = new CyberWeaponVfxEventArgs(
                    packet.ItemId,
                    packet.Flags,
                    new Vector2(packet.StartX, packet.StartY),
                    new Vector2(packet.EndX, packet.EndY),
                    chainCount,
                    chain1,
                    chain2,
                    packet.ArcColor);

                DispatchCyberWeaponVfx(in args);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet CyberArc handle error: {ex.Message}");
            }
        }
#endif

        // ---- Singleplayer Direct ShieldEventHub Handlers ----

        private void HandleLocalHitVfx(ShieldHitEventArgs args)
        {
            // In MP, hits arrive from Server via aegis_hit; only consume local event in Singleplayer
            if (IsMultiplayerClient) { return; }
            DispatchHitVfx(args);
        }

        private void HandleLocalBreakVfx(ShieldBreakEventArgs args)
        {
            if (IsMultiplayerClient) { return; }
            DispatchBreakVfx(args);
        }

        private void HandleLocalDischargeVfx(ShieldDischargeEventArgs args)
        {
            if (IsMultiplayerClient) { return; }
            DispatchDischargeVfx(args);
        }

        private void HandleLocalCyberWeaponVfx(CyberWeaponVfxEventArgs args)
        {
            if (IsMultiplayerClient) { return; }
            DispatchCyberWeaponVfx(in args);
        }

        // ---- Unified Local VFX + Distortion + Audio Dispatch ----

        private void DispatchHitVfx(ShieldHitEventArgs args)
        {
            var renderer = ShieldWorldRenderer.Instance;
            renderer?.SpawnHitRipple(
                args.HitWorldPos,
                args.ShieldColor,
                args.Intensity,
                args.IsSubmarine,
                args.IsDome,
                args.IsEmp,
                args.ImpactAngleDeg);

            string soundEvent = args.IsEmp
                ? "EmpDisrupt"
                : ((args.IsSubmarine && args.Intensity >= 0.45f) ? "HitHeavy" : "HitLight");
            float volScale = Math.Clamp(0.65f + args.Intensity * 0.3f, 0.5f, 1.15f);
            PlayShieldSound(soundEvent, args.HitWorldPos, volScale);
        }

        private void DispatchBreakVfx(ShieldBreakEventArgs args)
        {
            var renderer = ShieldWorldRenderer.Instance;
            renderer?.SpawnBreakBurst(
                args.WorldPos,
                args.ShieldColor,
                args.IsSubmarine,
                args.IsDome,
                args.IsEmp);

            // Crimson screen-edge flash if the local player's personal shield broke (or softer alert if inside a collapsing sub/dome)
            CheckAndTriggerLocalBreakFlash(args, renderer);

            PlayShieldSound(args.IsEmp ? "EmpDisrupt" : "Collapse", args.WorldPos, 1.0f);
            if (args.IsEmp)
            {
                PlayShieldSound("Collapse", args.WorldPos, 0.85f, freqOverride: 0.88f);
            }
        }

        private void DispatchDischargeVfx(ShieldDischargeEventArgs args)
        {
            var renderer = ShieldWorldRenderer.Instance;
            renderer?.SpawnDischargeRing(
                args.WorldPos,
                args.RadiusPx,
                args.ShieldColor,
                args.Intensity);

            PlayShieldSound("KineticDischarge", args.WorldPos, Math.Clamp(0.8f + args.Intensity * 0.25f, 0.7f, 1.1f));
        }

        private void DispatchCyberWeaponVfx(in CyberWeaponVfxEventArgs args)
        {
            if (!float.IsFinite(args.StartWorld.X) || !float.IsFinite(args.StartWorld.Y) ||
                !float.IsFinite(args.EndWorld.X) || !float.IsFinite(args.EndWorld.Y))
            {
                return;
            }

            bool isBladeSlash = (args.Flags & AegisCyberArcPacket.FlagBladeSlash) != 0;
            bool isOverloadOrDisrupt = (args.Flags & AegisCyberArcPacket.FlagOverloadOrDisrupt) != 0;
            bool isFulgurium = (args.Flags & AegisCyberArcPacket.FlagFulgurium) != 0;
            bool isDarkCore = (args.Flags & AegisCyberArcPacket.FlagDarkCore) != 0;

            var renderer = ShieldWorldRenderer.Instance;
            if (isBladeSlash)
            {
                renderer?.EnqueueBladeSlash(
                    args.StartWorld,
                    args.EndWorld,
                    args.ArcColor,
                    isOverloadOrDisrupt,
                    isFulgurium,
                    isDarkCore);

                Vector2 soundPos = args.EndWorld != Vector2.Zero ? args.EndWorld : args.StartWorld;
                PlayShieldSound("EnergyBladeSlash", soundPos, isOverloadOrDisrupt ? 1.05f : 0.92f);
            }
            else
            {
                renderer?.EnqueueCyberArcBolt(
                    args.StartWorld,
                    args.EndWorld,
                    args.ChainCount,
                    args.Chain1World,
                    args.Chain2World,
                    args.ArcColor,
                    isOverloadOrDisrupt,
                    isFulgurium,
                    isDarkCore);

                PlayShieldSound("ArcDisruptorFire", args.StartWorld, isOverloadOrDisrupt ? 1.08f : 0.95f);
            }
        }

        private static void CheckAndTriggerLocalBreakFlash(ShieldBreakEventArgs args, ShieldWorldRenderer? renderer)
        {
            if (renderer == null) { return; }
            Character? controlled = Character.Controlled;
            if (controlled == null || controlled.Removed || controlled.IsDead) { return; }

            var state = ShieldStateStore.FindByItemId(args.ItemId);
            if (state?.Item != null)
            {
                // Local player's own equipped personal shield shattered -> strong crimson screen-edge flash
                if (!args.IsSubmarine && !args.IsDome &&
                    (ReferenceEquals(state.OwnerCharacter, controlled) || ReferenceEquals(state.Item.ParentInventory?.Owner, controlled)))
                {
                    renderer.TriggerScreenBreakFlash(1.0f, args.IsEmp);
                    return;
                }

                // Local player aboard the submarine whose hull shield just collapsed -> subtle peripheral warning pulse
                if (args.IsSubmarine && controlled.Submarine != null && ReferenceEquals(state.Item.Submarine, controlled.Submarine))
                {
                    renderer.TriggerScreenBreakFlash(0.45f, args.IsEmp);
                    return;
                }
            }

            // Local player standing inside a collapsing Sanctuary Dome (honoring adjustable DomeRadiusPx)
            if (args.IsDome)
            {
                float domeRadius = state != null && state.DomeRadiusPx > 1f ? state.DomeRadiusPx : 220f;
                if (Vector2.DistanceSquared(controlled.WorldPosition, args.WorldPos) <= domeRadius * domeRadius)
                {
                    renderer.TriggerScreenBreakFlash(0.55f, args.IsEmp);
                }
            }
        }

        // ---- Audio Playback Helper (Vanilla + Optional Home & Harbor DLC Fallback) ----

        public void PlayShieldSound(string eventName, Vector2 worldPos, float volumeScale = 1.0f, float? freqOverride = null)
        {
            try
            {
                if (GameMain.SoundManager == null || string.IsNullOrEmpty(eventName)) { return; }
                if (!ShieldDefinitions.TryGetSound(eventName, out var soundDef)) { return; }

                // Gentle per-event cooldown prevents audio clipping under rapid automatic fire
                double now = Timing.TotalTime;
                double minInterval = eventName.StartsWith("Hit", StringComparison.OrdinalIgnoreCase) ? 0.045 : 0.08;
                if (_lastSoundPlayTime.TryGetValue(eventName, out double lastPlay) && now - lastPlay < minInterval)
                {
                    return;
                }
                _lastSoundPlayTime[eventName] = now;

                bool dlcActive = ShieldDefinitions.IsHomeAndHarborActive();
                string[] primaryPaths = soundDef.GetActivePaths(dlcActive);
                Sound? sound = PickAndLoadSound(primaryPaths);

                // Graceful fallback to guaranteed vanilla paths if DLC audio path was unavailable
                if (sound == null && dlcActive && soundDef.VanillaPaths.Length > 0 && !ReferenceEquals(primaryPaths, soundDef.VanillaPaths))
                {
                    sound = PickAndLoadSound(soundDef.VanillaPaths);
                }

                if (sound == null || sound.Disposed) { return; }

                float gain = Math.Clamp(soundDef.Gain * volumeScale, 0.05f, 1.5f);
                float range = Math.Max(200f, soundDef.Range);
                float freqMult = freqOverride ?? (0.94f + (float)_rng.NextDouble() * 0.12f);

                SoundPlayer.PlaySound(sound, worldPos, gain, range, freqMult);
            }
            catch
            {
                // Audio must never interrupt gameplay or rendering
            }
        }

        private Sound? PickAndLoadSound(string[] paths)
        {
            if (paths == null || paths.Length == 0) { return null; }

            int startIdx = paths.Length == 1 ? 0 : _rng.Next(paths.Length);
            for (int offset = 0; offset < paths.Length; offset++)
            {
                string raw = paths[(startIdx + offset) % paths.Length];
                if (string.IsNullOrWhiteSpace(raw)) { continue; }

                Sound? loaded = TryLoadSoundCached(raw);
                if (loaded != null && !loaded.Disposed)
                {
                    return loaded;
                }
            }
            return null;
        }

        private Sound? TryLoadSoundCached(string rawPath)
        {
            if (_soundCache.TryGetValue(rawPath, out Sound? cached))
            {
                if (cached == null || !cached.Disposed)
                {
                    return cached;
                }
            }

            string? resolved = ResolveSoundFilePath(rawPath);
            if (string.IsNullOrEmpty(resolved))
            {
                _soundCache[rawPath] = null;
                return null;
            }

            try
            {
                Sound? s = GameMain.SoundManager?.LoadSound(resolved, stream: false);
                _soundCache[rawPath] = s;
                return s;
            }
            catch
            {
                _soundCache[rawPath] = null;
                return null;
            }
        }

        private string? ResolveSoundFilePath(string rawPath)
        {
            string trimmed = rawPath.Trim();
            if (string.IsNullOrEmpty(trimmed)) { return null; }

            const string dlcToken = "%ModDir:homeandharbor%";
            if (trimmed.StartsWith(dlcToken, StringComparison.OrdinalIgnoreCase))
            {
                string? dlcDir = ResolveHomeAndHarborDir();
                if (!string.IsNullOrEmpty(dlcDir))
                {
                    string rel = trimmed.Substring(dlcToken.Length).TrimStart('/', '\\');
                    string combined = Path.Combine(dlcDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(combined))
                    {
                        return combined;
                    }
                }
                // Try Barotrauma ContentPath resolver as secondary path
                try
                {
                    string full = ContentPath.FromRaw(AegisShieldsMod.OwnPackage, trimmed).FullPath;
                    if (!string.IsNullOrEmpty(full) && File.Exists(full))
                    {
                        return full;
                    }
                }
                catch { }
                return null;
            }

            const string ownToken = "%ModDir%";
            if (trimmed.StartsWith(ownToken, StringComparison.OrdinalIgnoreCase))
            {
                string? ownDir = AegisShieldsMod.OwnPackage?.Dir ?? ShieldDefinitions.FindOwnContentPackage()?.Dir;
                if (!string.IsNullOrEmpty(ownDir))
                {
                    string rel = trimmed.Substring(ownToken.Length).TrimStart('/', '\\');
                    string combined = Path.Combine(ownDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(combined))
                    {
                        return combined;
                    }
                }
                return null;
            }

            // Standard vanilla relative Content/... path
            if (File.Exists(trimmed))
            {
                return trimmed;
            }

            try
            {
                string full = ContentPath.FromRaw(trimmed).FullPath;
                if (!string.IsNullOrEmpty(full) && File.Exists(full))
                {
                    return full;
                }
            }
            catch { }

            // SoundManager.LoadSound also resolves vanilla relative paths internally
            return trimmed;
        }

        private string? ResolveHomeAndHarborDir()
        {
            if (_dlcDirResolved) { return _cachedDlcDir; }
            _dlcDirResolved = true;

            try
            {
                var packages = ContentPackageManager.EnabledPackages.All;
                if (packages != null)
                {
                    foreach (var p in packages)
                    {
                        if (p == null) { continue; }
                        if (ShieldDefinitions.IsHomeAndHarborPackage(p))
                        {
                            _cachedDlcDir = p.Dir;
                            break;
                        }
                    }
                }
            }
            catch { }

            return _cachedDlcDir;
        }

        private static bool IsLocalPlayerRelevant(ShieldRuntimeState state)
        {
            Character? controlled = Character.Controlled;
            if (controlled == null || controlled.Removed) { return false; }
            if (ReferenceEquals(state.OwnerCharacter, controlled) || ReferenceEquals(state.Item?.ParentInventory?.Owner, controlled))
            {
                return true;
            }
            return state.ShieldDef.IsSubmarine && controlled.Submarine != null && ReferenceEquals(state.Item?.Submarine, controlled.Submarine);
        }
    }
}

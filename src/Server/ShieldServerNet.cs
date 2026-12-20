using System;
using System.Collections.Generic;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;
using NetClient = Barotrauma.Networking.Client;

namespace AegisEnergyShields.Server
{
    /// <summary>
    /// Authoritative multiplayer networking module for Aegis Energy Shields using native
    /// Barotrauma <see cref="IGameNetwork"/> (<see cref="AegisNetHeader"/> typed packets).
    /// <list type="bullet">
    ///   <item><description><see cref="AegisNetHeader.StateBatch"/>: Immediate discrete flag/mode/recharge/dome-radius flushes + throttled ~8 Hz continuous HP/angle/power telemetry batches, plus full snapshots on client connect / sync request.</description></item>
    ///   <item><description><see cref="AegisNetHeader.Control"/>: Client-to-server diegetic control command with alive/reach/ownership validation and 30 pkt/s per-client rate limiting.</description></item>
    ///   <item><description><see cref="AegisNetHeader.Hit"/>: Compact hit-flash packet capped at 15/sec per submarine.</description></item>
    ///   <item><description><see cref="AegisNetHeader.Break"/>: Shatter/collapse &amp; EMP-disruption packet.</description></item>
    ///   <item><description><see cref="AegisNetHeader.Discharge"/>: Vanguard Phase Discharge / Kinetic Bash wave packet.</description></item>
    ///   <item><description><see cref="AegisNetHeader.RequestSync"/>: Client-to-server snapshot request with 2.0 s per-client cooldown.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldServerNet
    {
        private const float DeltaSyncIntervalSec = 0.125f; // 8 Hz continuous telemetry cap
        private const float NewClientSyncDelaySec = 0.75f;
        private const int MaxShieldsPerPacket = 64;
        private const int MaxHitsPerSecPerBucket = 15;
        private const int MaxCyberVfxPerSecPerItem = 20;
        private const int MaxControlPacketsPerSecPerClient = 30;
        private const double SyncRequestCooldownSec = 2.0;

        private struct BroadcastSnapshot
        {
            public float Hp;
            public float MaxHp;
            public ushort Flags;
            public byte AngleQuant;
            public byte PhaseQuant;
            public ushort PowerKwQuant;
            public byte CapPctQuant; // 255 = no capacitor, 0..100 = percent
            public byte RechargePctQuant;
            public byte MountCenterQuant;
            public byte MountSweepQuant;
        }

        private readonly Dictionary<ushort, BroadcastSnapshot> _lastSent = new Dictionary<ushort, BroadcastSnapshot>();
        private readonly HashSet<ushort> _dirtyItemIds = new HashSet<ushort>();
        private readonly List<(ushort ItemId, BroadcastSnapshot Snap)> _scratchDirtyList = new List<(ushort, BroadcastSnapshot)>(32);
        private readonly List<(ushort ItemId, BroadcastSnapshot Snap)> _scratchFlushList = new List<(ushort, BroadcastSnapshot)>(32);
        private readonly Dictionary<int, Queue<double>> _hitTimestampsByBucket = new Dictionary<int, Queue<double>>();
        private readonly Dictionary<ushort, Queue<double>> _cyberVfxTimestampsByItem = new Dictionary<ushort, Queue<double>>();
        private readonly Dictionary<byte, Queue<double>> _ctrlTimestampsByClient = new Dictionary<byte, Queue<double>>();
        private readonly Dictionary<byte, double> _lastSyncRequestByClient = new Dictionary<byte, double>();
        private readonly Dictionary<byte, double> _pendingClientFullSync = new Dictionary<byte, double>();
        private readonly HashSet<byte> _syncedClientSessions = new HashSet<byte>();
        private readonly HashSet<byte> _activeSessionScratch = new HashSet<byte>();
        private readonly List<byte> _expiredPendingScratch = new List<byte>();

        private float _deltaAccum;
        private bool _initialized;
        private bool _receiversRegistered;

        public void Initialize(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;

            ShieldEventHub.OnServerTick += HandleServerTick;
            ShieldEventHub.OnShieldHitVfx += HandleShieldHit;
            ShieldEventHub.OnShieldBreakVfx += HandleShieldBreak;
            ShieldEventHub.OnShieldDischargeVfx += HandleShieldDischarge;
            ShieldEventHub.OnCyberWeaponVfx += HandleCyberWeaponVfx;
            ShieldEventHub.OnShieldStateChanged += HandleShieldStateChanged;
            ShieldEventHub.OnRoundStarted += HandleRoundStarted;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;

#if SERVER
            RegisterNetworkReceivers();
#endif
        }

        public void OnLoadCompleted()
        {
#if SERVER
            RegisterNetworkReceivers();
#endif
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;
            _receiversRegistered = false;

            ShieldEventHub.OnServerTick -= HandleServerTick;
            ShieldEventHub.OnShieldHitVfx -= HandleShieldHit;
            ShieldEventHub.OnShieldBreakVfx -= HandleShieldBreak;
            ShieldEventHub.OnShieldDischargeVfx -= HandleShieldDischarge;
            ShieldEventHub.OnCyberWeaponVfx -= HandleCyberWeaponVfx;
            ShieldEventHub.OnShieldStateChanged -= HandleShieldStateChanged;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            ResetTracking();
        }

#if SERVER
        private void RegisterNetworkReceivers()
        {
            if (_receiversRegistered) { return; }
            try
            {
                var net = AegisServices.GameNetwork;
                if (net == null) { return; }

                net.RegisterHandler<AegisNetHeader, AegisRequestSyncPacket>(AegisNetHeader.RequestSync, HandleClientRequestSync);
                net.RegisterHandler<AegisNetHeader, AegisControlPacket>(AegisNetHeader.Control, HandleClientControl);
                _receiversRegistered = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldServerNet failed to register receivers: {ex.Message}");
            }
        }

        private void HandleClientRequestSync(AegisRequestSyncPacket packet, NetClient sender)
        {
            if (!_initialized || sender?.Connection == null) { return; }

            double now = Timing.TotalTime;
            if (_lastSyncRequestByClient.TryGetValue(sender.SessionId, out double lastReq) &&
                now - lastReq < SyncRequestCooldownSec)
            {
                return;
            }
            _lastSyncRequestByClient[sender.SessionId] = now;

            SendFullSnapshotToClient(sender);
            if (sender.InGame)
            {
                _syncedClientSessions.Add(sender.SessionId);
                _pendingClientFullSync.Remove(sender.SessionId);
            }
        }

        private void HandleClientControl(AegisControlPacket packet, NetClient sender)
        {
            if (!_initialized || sender?.Connection == null || !sender.InGame) { return; }

            Character? actor = sender.Character;
            if (actor == null || actor.Removed || actor.IsDead) { return; }

            try
            {
                ushort itemId = packet.ItemId;
                byte rawOp = packet.OpCode;
                float rawValue = packet.Value;
                ushort targetItemId = packet.TargetItemId;

                if (rawOp > (byte)ShieldControlOp.SetDomeRadius) { return; }
                if (!float.IsFinite(rawValue)) { return; }

                if (!TryConsumeControlRateSlot(sender.SessionId, Timing.TotalTime))
                {
                    return;
                }

                if (Entity.FindEntityByID(itemId) is not Item item || item.Removed)
                {
                    return;
                }

                if (!ShieldControlDispatcher.CanCharacterControlItem(actor, item))
                {
                    return;
                }

                var op = (ShieldControlOp)rawOp;
                bool handled = ShieldControlDispatcher.ApplyControl(item, op, rawValue, actor, targetItemId);
                if (!handled) { return; }

                // Mark affected shields dirty so delta broadcast catches console fleet or per-unit commands immediately
                string? prefabId = item.Prefab?.Identifier.Value;
                if (!string.IsNullOrEmpty(prefabId) &&
                    prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
                {
                    if (targetItemId != 0)
                    {
                        var targetState = ShieldStateStore.FindByItemId(targetItemId);
                        targetState?.MarkDirty();
                        _dirtyItemIds.Add(targetItemId);
                    }
                    else if (item.Submarine != null)
                    {
                        MarkSubmarineShieldsDirty(item.Submarine);
                    }
                }
                else
                {
                    _dirtyItemIds.Add(item.ID);
                }

                // Bump delta timer for discrete toggles/triggers so clients see LED/mode updates immediately
                if (op != ShieldControlOp.SetFacingAngle &&
                    op != ShieldControlOp.SetRechargeRate &&
                    op != ShieldControlOp.SetDomeRadius)
                {
                    _deltaAccum = DeltaSyncIntervalSec;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldServerNet Control handle error: {ex.Message}");
            }
        }

        private void MarkSubmarineShieldsDirty(Submarine sub)
        {
            var subs = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subs.Count; i++)
            {
                var st = subs[i];
                if (st?.Item != null && !st.Item.Removed && st.Item.Submarine == sub)
                {
                    st.MarkDirty();
                    _dirtyItemIds.Add(st.Item.ID);
                }
            }

            var seals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < seals.Count; i++)
            {
                var st = seals[i];
                if (st?.Item != null && !st.Item.Removed && st.Item.Submarine == sub)
                {
                    st.MarkDirty();
                    _dirtyItemIds.Add(st.Item.ID);
                }
            }
        }
#endif

        private void HandleRoundStarted()
        {
            ResetTracking();
            // Schedule full reliable sync to all currently connected in-game clients
#if SERVER
            var server = GameMain.Server;
            if (server?.ConnectedClients == null) { return; }
            double dueTime = Timing.TotalTime + NewClientSyncDelaySec;
            for (int i = 0; i < server.ConnectedClients.Count; i++)
            {
                var client = server.ConnectedClients[i];
                if (client != null && client.Connection != null)
                {
                    _pendingClientFullSync[client.SessionId] = dueTime;
                }
            }
#endif
        }

        private void HandleRoundEnded()
        {
            ResetTracking();
        }

        private void ResetTracking()
        {
            _lastSent.Clear();
            _dirtyItemIds.Clear();
            _scratchDirtyList.Clear();
            _scratchFlushList.Clear();
            _hitTimestampsByBucket.Clear();
            _cyberVfxTimestampsByItem.Clear();
            _ctrlTimestampsByClient.Clear();
            _lastSyncRequestByClient.Clear();
            _pendingClientFullSync.Clear();
            _syncedClientSessions.Clear();
            _activeSessionScratch.Clear();
            _expiredPendingScratch.Clear();
            _deltaAccum = 0f;
        }

        private void HandleShieldStateChanged(ShieldRuntimeState state)
        {
            if (state?.Item == null || state.Item.Removed) { return; }
            _dirtyItemIds.Add(state.Item.ID);
        }

        private void HandleServerTick(float deltaTime)
        {
#if SERVER
            var server = GameMain.Server;
            var net = AegisServices.GameNetwork;
            if (server == null || server.ServerPeer == null || net == null) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            double now = Timing.TotalTime;
            CheckNewAndPendingClients(clients, now);

            _deltaAccum += deltaTime;
            bool flushContinuous = _deltaAccum >= DeltaSyncIntervalSec;
            if (flushContinuous)
            {
                _deltaAccum = 0f;
            }

            // Native IGameNetwork sends reliably: flush discrete state changes immediately while
            // throttling continuous HP/angle/power telemetry to ~8 Hz.
            if (flushContinuous || _dirtyItemIds.Count > 0)
            {
                BroadcastDirtyStates(net, clients, flushContinuous);
            }
#endif
        }

#if SERVER
        private void CheckNewAndPendingClients(IReadOnlyList<NetClient> clients, double now)
        {
            _activeSessionScratch.Clear();
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c == null || c.Connection == null) { continue; }
                _activeSessionScratch.Add(c.SessionId);

                if (c.InGame && !_syncedClientSessions.Contains(c.SessionId) && !_pendingClientFullSync.ContainsKey(c.SessionId))
                {
                    _pendingClientFullSync[c.SessionId] = now + NewClientSyncDelaySec;
                }
            }

            // Prune disconnected clients from tracking sets unconditionally (handles 1-out/1-in session swaps too)
            if (_syncedClientSessions.Count > 0)
            {
                _expiredPendingScratch.Clear();
                foreach (byte sid in _syncedClientSessions)
                {
                    if (!_activeSessionScratch.Contains(sid))
                    {
                        _expiredPendingScratch.Add(sid);
                    }
                }
                for (int i = 0; i < _expiredPendingScratch.Count; i++)
                {
                    _syncedClientSessions.Remove(_expiredPendingScratch[i]);
                }
            }
            if (_ctrlTimestampsByClient.Count > 0)
            {
                _expiredPendingScratch.Clear();
                foreach (byte sid in _ctrlTimestampsByClient.Keys)
                {
                    if (!_activeSessionScratch.Contains(sid))
                    {
                        _expiredPendingScratch.Add(sid);
                    }
                }
                for (int i = 0; i < _expiredPendingScratch.Count; i++)
                {
                    _ctrlTimestampsByClient.Remove(_expiredPendingScratch[i]);
                }
            }
            if (_lastSyncRequestByClient.Count > 0)
            {
                _expiredPendingScratch.Clear();
                foreach (byte sid in _lastSyncRequestByClient.Keys)
                {
                    if (!_activeSessionScratch.Contains(sid))
                    {
                        _expiredPendingScratch.Add(sid);
                    }
                }
                for (int i = 0; i < _expiredPendingScratch.Count; i++)
                {
                    _lastSyncRequestByClient.Remove(_expiredPendingScratch[i]);
                }
            }

            if (_pendingClientFullSync.Count == 0) { return; }

            _expiredPendingScratch.Clear();
            foreach (var kv in _pendingClientFullSync)
            {
                if (!_activeSessionScratch.Contains(kv.Key) || now >= kv.Value)
                {
                    _expiredPendingScratch.Add(kv.Key);
                }
            }

            for (int i = 0; i < _expiredPendingScratch.Count; i++)
            {
                byte sid = _expiredPendingScratch[i];
                _pendingClientFullSync.Remove(sid);
                if (!_activeSessionScratch.Contains(sid)) { continue; }

                NetClient? target = FindClientBySessionId(clients, sid);
                if (target != null && target.InGame && target.Connection != null)
                {
                    SendFullSnapshotToClient(target);
                    _syncedClientSessions.Add(sid);
                }
            }
        }

        private static NetClient? FindClientBySessionId(IReadOnlyList<NetClient> clients, byte sessionId)
        {
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c != null && c.SessionId == sessionId) { return c; }
            }
            return null;
        }

        private void BroadcastDirtyStates(IGameNetwork net, IReadOnlyList<NetClient> clients, bool flushContinuous)
        {
            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count == 0) { return; }

            _scratchFlushList.Clear();

            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item == null || st.Item.Removed) { continue; }

                ushort id = st.Item.ID;
                var snap = BuildSnapshot(st);
                bool markedDirty = st.DirtyFlag || _dirtyItemIds.Contains(id);

                if (!_lastSent.TryGetValue(id, out var prev))
                {
                    // Newly tracked shield: flush immediately so clients see initial flags/state
                    _scratchFlushList.Add((id, snap));
                    _lastSent[id] = snap;
                    st.DirtyFlag = false;
                }
                else
                {
                    bool isDiscrete = ShieldStateStore.RequiresReliableStateSync(
                        prev.Flags,
                        snap.Flags,
                        prev.RechargePctQuant,
                        snap.RechargePctQuant,
                        prev.AngleQuant,
                        snap.AngleQuant,
                        st.ShieldDef.Category) ||
                        prev.MountCenterQuant != snap.MountCenterQuant ||
                        prev.MountSweepQuant != snap.MountSweepQuant;

                    if (isDiscrete)
                    {
                        _scratchFlushList.Add((id, snap));
                        _lastSent[id] = snap;
                        st.DirtyFlag = false;
                    }
                    else if (flushContinuous &&
                             (HasMaterialChange(prev, snap) || (markedDirty && HasAnyChange(prev, snap))))
                    {
                        _scratchFlushList.Add((id, snap));
                        _lastSent[id] = snap;
                        st.DirtyFlag = false;
                    }
                    else if (flushContinuous)
                    {
                        st.DirtyFlag = false;
                    }
                }
            }

            if (flushContinuous)
            {
                _dirtyItemIds.Clear();
            }
            else if (_scratchFlushList.Count > 0)
            {
                for (int i = 0; i < _scratchFlushList.Count; i++)
                {
                    _dirtyItemIds.Remove(_scratchFlushList[i].ItemId);
                }
            }

            if (_scratchFlushList.Count > 0)
            {
                SendStateChunks(net, clients, null, _scratchFlushList);
            }
        }

        private void SendFullSnapshotToClient(NetClient client)
        {
            var net = AegisServices.GameNetwork;
            if (net == null || GameMain.Server?.ServerPeer == null || client?.Connection == null) { return; }

            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count == 0) { return; }

            _scratchDirtyList.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item == null || st.Item.Removed) { continue; }
                _scratchDirtyList.Add((st.Item.ID, BuildSnapshot(st)));
            }

            if (_scratchDirtyList.Count == 0) { return; }

            SendStateChunks(net, null, client, _scratchDirtyList);
        }

        private static void SendStateChunks(
            IGameNetwork net,
            IReadOnlyList<NetClient>? broadcastClients,
            NetClient? singleTarget,
            List<(ushort ItemId, BroadcastSnapshot Snap)> list)
        {
            int offset = 0;
            while (offset < list.Count)
            {
                int batchCount = Math.Min(MaxShieldsPerPacket, list.Count - offset);
                var entries = new AegisShieldStateRecord[batchCount];

                for (int i = 0; i < batchCount; i++)
                {
                    var (itemId, snap) = list[offset + i];
                    entries[i] = new AegisShieldStateRecord
                    {
                        ItemId = itemId,
                        Hp = snap.Hp,
                        MaxHp = snap.MaxHp,
                        Flags = snap.Flags,
                        AngleQuant = snap.AngleQuant,
                        PhaseQuant = snap.PhaseQuant,
                        PowerKwQuant = snap.PowerKwQuant,
                        CapPctQuant = snap.CapPctQuant,
                        RechargePctQuant = snap.RechargePctQuant,
                        MountCenterQuant = snap.MountCenterQuant,
                        MountSweepQuant = snap.MountSweepQuant
                    };
                }

                var packet = new AegisStateBatchPacket { Entries = entries };

                if (singleTarget != null)
                {
                    if (singleTarget.Connection != null)
                    {
                        net.SendToClient(singleTarget, AegisNetHeader.StateBatch, packet);
                    }
                }
                else if (broadcastClients != null)
                {
                    SendToInGameClients(net, broadcastClients, AegisNetHeader.StateBatch, packet);
                }

                offset += batchCount;
            }
        }
#endif

        private void HandleShieldHit(ShieldHitEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = AegisServices.GameNetwork;
            if (server == null || server.ServerPeer == null || net == null) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            var state = ShieldStateStore.FindByItemId(args.ItemId);
            Item? item = state?.Item ?? Entity.FindEntityByID(args.ItemId) as Item;
            if (item == null || item.Removed) { return; }

            // Cap hit-flash packets at 15/sec per submarine (or per shield item for off-sub personal/dome hits)
            int bucketKey = (args.IsSubmarine && item.Submarine != null)
                ? (int)item.Submarine.ID
                : (0x100000 | item.ID);
            if (!TryConsumeHitRateSlot(bucketKey, Timing.TotalTime))
            {
                return;
            }

            Vector2 anchor = ComputeHitAnchor(item, args.IsSubmarine);
            short relX = (short)Math.Clamp((int)Math.Round(args.HitWorldPos.X - anchor.X), short.MinValue, short.MaxValue);
            short relY = (short)Math.Clamp((int)Math.Round(args.HitWorldPos.Y - anchor.Y), short.MinValue, short.MaxValue);
            byte intensityQuant = (byte)Math.Clamp((int)Math.Round(Math.Clamp(args.Intensity, 0f, 2f) * 127.5f), 0, 255);

            int sector = (int)Math.Floor(ShieldMath.NormalizeAngleDeg(args.ImpactAngleDeg) / 22.5f) & 0x0F;
            byte hitFlags = (byte)(sector << 4);
            if (args.IsEmp) { hitFlags |= 1 << 0; }
            if (args.Broke) { hitFlags |= 1 << 1; }
            if (args.IsSubmarine) { hitFlags |= 1 << 2; }
            if (args.IsDome) { hitFlags |= 1 << 3; }

            var packet = new AegisHitPacket
            {
                ItemId = args.ItemId,
                RelX = relX,
                RelY = relY,
                IntensityQuant = intensityQuant,
                HitFlags = hitFlags
            };

            SendToInGameClients(net, clients, AegisNetHeader.Hit, packet);
#endif
        }

        private void HandleShieldBreak(ShieldBreakEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = AegisServices.GameNetwork;
            if (server == null || server.ServerPeer == null || net == null) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            byte breakFlags = 0;
            if (args.IsEmp) { breakFlags |= 1 << 0; }
            if (args.IsSubmarine) { breakFlags |= 1 << 1; }
            if (args.IsDome) { breakFlags |= 1 << 2; }

            var packet = new AegisBreakPacket
            {
                ItemId = args.ItemId,
                WorldX = args.WorldPos.X,
                WorldY = args.WorldPos.Y,
                BreakFlags = breakFlags,
                ShieldColor = args.ShieldColor
            };

            SendToInGameClients(net, clients, AegisNetHeader.Break, packet);
#endif
        }

        private void HandleShieldDischarge(ShieldDischargeEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = AegisServices.GameNetwork;
            if (server == null || server.ServerPeer == null || net == null) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            byte intensityQuant = (byte)Math.Clamp((int)Math.Round(Math.Clamp(args.Intensity, 0f, 2f) * 127.5f), 0, 255);

            var packet = new AegisDischargePacket
            {
                ItemId = args.ItemId,
                WorldX = args.WorldPos.X,
                WorldY = args.WorldPos.Y,
                RadiusPx = args.RadiusPx,
                IntensityQuant = intensityQuant,
                ShieldColor = args.ShieldColor
            };

            SendToInGameClients(net, clients, AegisNetHeader.Discharge, packet);
#endif
        }

        private void HandleCyberWeaponVfx(CyberWeaponVfxEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = AegisServices.GameNetwork;
            if (server == null || server.ServerPeer == null || net == null) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            if (!TryConsumeCyberVfxRateSlot(args.ItemId, Timing.TotalTime))
            {
                return;
            }

            byte safeChainCount = (byte)Math.Min((int)args.ChainCount, ProstheticWeaponManager.ArcMaxChainHops);
            var packet = new AegisCyberArcPacket
            {
                ItemId = args.ItemId,
                Flags = args.Flags,
                StartX = float.IsFinite(args.StartWorld.X) ? args.StartWorld.X : 0f,
                StartY = float.IsFinite(args.StartWorld.Y) ? args.StartWorld.Y : 0f,
                EndX = float.IsFinite(args.EndWorld.X) ? args.EndWorld.X : 0f,
                EndY = float.IsFinite(args.EndWorld.Y) ? args.EndWorld.Y : 0f,
                ChainCount = safeChainCount,
                Chain1X = float.IsFinite(args.Chain1World.X) ? args.Chain1World.X : 0f,
                Chain1Y = float.IsFinite(args.Chain1World.Y) ? args.Chain1World.Y : 0f,
                Chain2X = float.IsFinite(args.Chain2World.X) ? args.Chain2World.X : 0f,
                Chain2Y = float.IsFinite(args.Chain2World.Y) ? args.Chain2World.Y : 0f,
                ArcColor = args.ArcColor
            };

            SendToInGameClients(net, clients, AegisNetHeader.CyberArc, packet);
#endif
        }

        private bool TryConsumeCyberVfxRateSlot(ushort itemId, double now)
        {
            if (!_cyberVfxTimestampsByItem.TryGetValue(itemId, out var queue))
            {
                queue = new Queue<double>(MaxCyberVfxPerSecPerItem + 1);
                _cyberVfxTimestampsByItem[itemId] = queue;
            }

            while (queue.Count > 0 && now - queue.Peek() >= 1.0)
            {
                queue.Dequeue();
            }

            if (queue.Count >= MaxCyberVfxPerSecPerItem)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }

        private bool TryConsumeHitRateSlot(int bucketKey, double now)
        {
            if (!_hitTimestampsByBucket.TryGetValue(bucketKey, out var queue))
            {
                queue = new Queue<double>(MaxHitsPerSecPerBucket + 1);
                _hitTimestampsByBucket[bucketKey] = queue;
            }

            while (queue.Count > 0 && now - queue.Peek() >= 1.0)
            {
                queue.Dequeue();
            }

            if (queue.Count >= MaxHitsPerSecPerBucket)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }

        private bool TryConsumeControlRateSlot(byte sessionId, double now)
        {
            if (!_ctrlTimestampsByClient.TryGetValue(sessionId, out var queue))
            {
                queue = new Queue<double>(MaxControlPacketsPerSecPerClient + 1);
                _ctrlTimestampsByClient[sessionId] = queue;
            }

            while (queue.Count > 0 && now - queue.Peek() >= 1.0)
            {
                queue.Dequeue();
            }

            if (queue.Count >= MaxControlPacketsPerSecPerClient)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }

#if SERVER
        private static void SendToInGameClients<TData>(
            IGameNetwork net,
            IReadOnlyList<NetClient> clients,
            AegisNetHeader header,
            TData packet) where TData : struct, INetSerializableStruct
        {
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c != null && c.InGame && c.Connection != null)
                {
                    net.SendToClient(c, header, packet);
                }
            }
        }
#endif

        private static byte QuantizeCapPctWire(float pct)
        {
            if (!float.IsFinite(pct) || pct < 0f) { return 255; }
            return (byte)Math.Clamp((int)Math.Round(pct), 0, 100);
        }

        private static BroadcastSnapshot BuildSnapshot(ShieldRuntimeState state)
        {
            float maxPhase = Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
            byte angleQuant = state.ShieldDef.Category == ShieldCategory.DeployableDome
                ? ShieldRuntimeState.QuantizeDomeRadius(state.DomeRadiusPx, state.ShieldDef.MinRadiusPx, state.ShieldDef.MaxRadiusPx)
                : (byte)Math.Clamp((int)Math.Round(ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg) / 360f * 255f), 0, 255);
            byte phaseQuant = (byte)Math.Clamp((int)Math.Round(Math.Clamp(state.PhaseCharge, 0f, maxPhase) / maxPhase * 255f), 0, 255);

            byte mountCenterQuant = 0;
            byte mountSweepQuant = 0;
            if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
            {
                SubmarineShieldManager.GetTurretMountLimits(
                    state,
                    out float mountCenterDeg,
                    out float mountSweepDeg,
                    out _,
                    out _);
                mountCenterQuant = AegisShieldStateRecord.EncodeMountCenter(mountCenterDeg, state.HasExplicitMountLimits);
                mountSweepQuant = AegisShieldStateRecord.EncodeMountSweep(mountSweepDeg, state.HasExplicitMountLimits);
            }

            return new BroadcastSnapshot
            {
                Hp = state.CurrentHp,
                MaxHp = state.MaxHp,
                Flags = state.PackStateFlags(),
                AngleQuant = angleQuant,
                PhaseQuant = phaseQuant,
                PowerKwQuant = ShieldRuntimeState.QuantizePowerKw(state.LivePowerDemandKw),
                CapPctQuant = QuantizeCapPctWire(state.LinkedCapacitorChargePct),
                RechargePctQuant = ShieldRuntimeState.QuantizeRechargePct(state.RechargeRatePct),
                MountCenterQuant = mountCenterQuant,
                MountSweepQuant = mountSweepQuant
            };
        }

        private static bool HasMaterialChange(BroadcastSnapshot prev, BroadcastSnapshot cur)
        {
            bool prevNone = prev.CapPctQuant == 255;
            bool curNone = cur.CapPctQuant == 255;
            bool capChanged = (prevNone != curNone) ||
                              (!prevNone && Math.Abs((int)prev.CapPctQuant - (int)cur.CapPctQuant) >= 2);

            return Math.Abs(prev.Hp - cur.Hp) >= 0.5f ||
                   Math.Abs(prev.MaxHp - cur.MaxHp) >= 0.5f ||
                   prev.Flags != cur.Flags ||
                   prev.AngleQuant != cur.AngleQuant ||
                   prev.PhaseQuant != cur.PhaseQuant ||
                   Math.Abs((int)prev.PowerKwQuant - (int)cur.PowerKwQuant) >= 25 ||
                   capChanged ||
                   prev.RechargePctQuant != cur.RechargePctQuant ||
                   prev.MountCenterQuant != cur.MountCenterQuant ||
                   prev.MountSweepQuant != cur.MountSweepQuant;
        }

        private static bool HasAnyChange(BroadcastSnapshot prev, BroadcastSnapshot cur)
        {
            return Math.Abs(prev.Hp - cur.Hp) >= 0.05f ||
                   Math.Abs(prev.MaxHp - cur.MaxHp) >= 0.05f ||
                   prev.Flags != cur.Flags ||
                   prev.AngleQuant != cur.AngleQuant ||
                   prev.PhaseQuant != cur.PhaseQuant ||
                   prev.PowerKwQuant != cur.PowerKwQuant ||
                   prev.CapPctQuant != cur.CapPctQuant ||
                   prev.RechargePctQuant != cur.RechargePctQuant ||
                   prev.MountCenterQuant != cur.MountCenterQuant ||
                   prev.MountSweepQuant != cur.MountSweepQuant;
        }

        private static Vector2 ComputeHitAnchor(Item item, bool isSubmarine)
        {
            if (isSubmarine && item.Submarine != null)
            {
                return item.Submarine.WorldPosition;
            }
            if (item.ParentInventory?.Owner is Entity owner && !owner.Removed)
            {
                return owner.WorldPosition;
            }
            return item.WorldPosition;
        }
    }
}

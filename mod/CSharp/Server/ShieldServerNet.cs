using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;
using NetClient = Barotrauma.Networking.Client;

namespace AegisEnergyShields.Server
{
    /// <summary>
    /// Authoritative multiplayer networking module for Aegis Energy Shields.
    /// <list type="bullet">
    ///   <item><description><c>aegis_state</c>: Throttled 8 Hz delta sync (18 bytes/shield with 16-bit flags &amp; recharge rate) for dirty shields, plus reliable full snapshots on client connect / sync request.</description></item>
    ///   <item><description><c>aegis_ctrl</c>: Compact 7-byte client-to-server diegetic control command (<c>ushort itemId</c>, <c>byte op</c>, <c>float value</c>) with reach/ownership validation and 30 pkt/s per-client rate limiting.</description></item>
    ///   <item><description><c>aegis_hit</c>: Compact 8-byte unreliable hit-flash packet capped at 15/sec per submarine.</description></item>
    ///   <item><description><c>aegis_break</c>: Reliable shatter/collapse &amp; EMP-disruption packet.</description></item>
    ///   <item><description><c>aegis_discharge</c>: Reliable Vanguard Phase Discharge / Kinetic Bash wave packet.</description></item>
    ///   <item><description><c>aegis_req_sync</c>: Client-to-server reliable snapshot request.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldServerNet
    {
        public const string PacketState = "aegis_state";
        public const string PacketControl = "aegis_ctrl";
        public const string PacketHit = "aegis_hit";
        public const string PacketBreak = "aegis_break";
        public const string PacketDischarge = "aegis_discharge";
        public const string PacketRequestSync = "aegis_req_sync";

        private const float DeltaSyncIntervalSec = 0.125f; // 8 Hz (within 5-10 Hz budget)
        private const float NewClientSyncDelaySec = 0.75f;
        private const int MaxShieldsPerPacket = 64;
        private const int MaxHitsPerSecPerBucket = 15;
        private const int MaxControlPacketsPerSecPerClient = 30;
        private const double SyncRequestCooldownSec = 2.0;
        private const int ControlPayloadBits = 7 * 8;

        private struct BroadcastSnapshot
        {
            public float Hp;
            public float MaxHp;
            public ushort Flags;
            public byte AngleQuant;
            public byte PhaseQuant;
            public ushort PowerKwQuant;
            public sbyte CapPctQuant;
            public byte RechargePctQuant;
        }

        private readonly Dictionary<ushort, BroadcastSnapshot> _lastSent = new Dictionary<ushort, BroadcastSnapshot>();
        private readonly HashSet<ushort> _dirtyItemIds = new HashSet<ushort>();
        private readonly List<ShieldRuntimeState> _scratchDirtyList = new List<ShieldRuntimeState>(32);
        private readonly List<ShieldRuntimeState> _scratchReliableList = new List<ShieldRuntimeState>(16);
        private readonly List<ShieldRuntimeState> _scratchUnreliableList = new List<ShieldRuntimeState>(32);
        private readonly Dictionary<int, Queue<double>> _hitTimestampsByBucket = new Dictionary<int, Queue<double>>();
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

#if SERVER
            UnregisterNetworkReceivers();
#endif
            _receiversRegistered = false;

            ShieldEventHub.OnServerTick -= HandleServerTick;
            ShieldEventHub.OnShieldHitVfx -= HandleShieldHit;
            ShieldEventHub.OnShieldBreakVfx -= HandleShieldBreak;
            ShieldEventHub.OnShieldDischargeVfx -= HandleShieldDischarge;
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
                var net = LuaCsSetup.Instance?.NetworkingService;
                if (net == null) { return; }

                // Server Receive ALWAYS uses the 2-arg delegate (IReadMessage, Client)
                net.Receive(PacketRequestSync, HandleClientRequestSync);
                net.Receive(PacketControl, HandleClientControl);
                _receiversRegistered = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldServerNet failed to register receiver: {ex.Message}");
            }
        }

        private void UnregisterNetworkReceivers()
        {
            if (!_receiversRegistered) { return; }
            try
            {
                object? net = LuaCsSetup.Instance?.NetworkingService;
                if (net == null) { return; }

                Type netType = net.GetType();
                FieldInfo? field = netType.GetField("netReceives", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                Type? netIdType = netType.GetNestedType("NetId", BindingFlags.Public | BindingFlags.NonPublic);
                if (field?.GetValue(net) is not IDictionary receives || netIdType == null)
                {
                    return;
                }

                RemoveOwnReceiver(receives, netIdType, PacketRequestSync);
                RemoveOwnReceiver(receives, netIdType, PacketControl);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldServerNet failed to unregister receivers: {ex.Message}");
            }
        }

        private void RemoveOwnReceiver(IDictionary receives, Type netIdType, string packetId)
        {
            object? key = Activator.CreateInstance(netIdType, packetId);
            if (key == null || !receives.Contains(key)) { return; }
            if (receives[key] is Delegate existing && !ReferenceEquals(existing.Target, this))
            {
                return;
            }
            receives.Remove(key);
        }

        private void HandleClientRequestSync(IReadMessage message, NetClient sender)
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
            _syncedClientSessions.Add(sender.SessionId);
            _pendingClientFullSync.Remove(sender.SessionId);
        }

        private void HandleClientControl(IReadMessage message, NetClient sender)
        {
            if (!_initialized || message == null || sender?.Connection == null || !sender.InGame) { return; }

            Character? actor = sender.Character;
            if (actor == null || actor.Removed || actor.IsDead) { return; }

            try
            {
                if (message.BitPosition + ControlPayloadBits > message.LengthBits) { return; }

                // Exact 7-byte control payload: ushort itemId (2) + byte op (1) + float value (4)
                ushort itemId = message.ReadUInt16();
                byte rawOp = message.ReadByte();
                float rawValue = message.ReadSingle();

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
                bool handled = ShieldControlDispatcher.ApplyControl(item, op, rawValue, actor);
                if (!handled) { return; }

                // Mark affected shields dirty so delta broadcast catches console fleet commands immediately
                string? prefabId = item.Prefab?.Identifier.Value;
                if (!string.IsNullOrEmpty(prefabId) &&
                    prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase) &&
                    item.Submarine != null)
                {
                    MarkSubmarineShieldsDirty(item.Submarine);
                }
                else
                {
                    _dirtyItemIds.Add(item.ID);
                }

                // Bump delta timer for discrete toggles/triggers so clients see LED/mode updates on next tick
                if (op != ShieldControlOp.SetFacingAngle &&
                    op != ShieldControlOp.SetRechargeRate &&
                    op != ShieldControlOp.SetDomeRadius)
                {
                    _deltaAccum = DeltaSyncIntervalSec;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldServerNet aegis_ctrl parse error: {ex.Message}");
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
            _scratchReliableList.Clear();
            _scratchUnreliableList.Clear();
            _hitTimestampsByBucket.Clear();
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
            var net = LuaCsSetup.Instance?.NetworkingService;
            if (server == null || net == null || !net.IsActive) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            double now = Timing.TotalTime;
            CheckNewAndPendingClients(clients, now);

            _deltaAccum += deltaTime;
            if (_deltaAccum < DeltaSyncIntervalSec) { return; }
            _deltaAccum = 0f;

            BroadcastDirtyStates(net, clients);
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

            // Prune disconnected clients from tracking sets (handles 1-out/1-in session swaps too)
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

        private void BroadcastDirtyStates(INetworkingService net, IReadOnlyList<NetClient> clients)
        {
            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count == 0) { return; }

            _scratchReliableList.Clear();
            _scratchUnreliableList.Clear();

            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item == null || st.Item.Removed) { continue; }

                ushort id = st.Item.ID;
                var snap = BuildSnapshot(st);
                bool markedDirty = st.DirtyFlag || _dirtyItemIds.Contains(id);

                if (!_lastSent.TryGetValue(id, out var prev))
                {
                    _scratchReliableList.Add(st);
                    _lastSent[id] = snap;
                }
                else if (HasMaterialChange(prev, snap) ||
                         (markedDirty && HasAnyChange(prev, snap)))
                {
                    bool needsReliable = ShieldStateStore.RequiresReliableStateSync(
                        prev.Flags,
                        snap.Flags,
                        prev.RechargePctQuant,
                        snap.RechargePctQuant,
                        prev.AngleQuant,
                        snap.AngleQuant,
                        st.ShieldDef.Category);
                    if (needsReliable)
                    {
                        _scratchReliableList.Add(st);
                    }
                    else
                    {
                        _scratchUnreliableList.Add(st);
                    }
                    _lastSent[id] = snap;
                }

                st.DirtyFlag = false;
            }

            _dirtyItemIds.Clear();

            if (_scratchReliableList.Count > 0)
            {
                SendStateChunks(net, clients, null, _scratchReliableList, DeliveryMethod.Reliable);
            }
            if (_scratchUnreliableList.Count > 0)
            {
                SendStateChunks(net, clients, null, _scratchUnreliableList, DeliveryMethod.Unreliable);
            }
        }

        private void SendFullSnapshotToClient(NetClient client)
        {
            var net = LuaCsSetup.Instance?.NetworkingService;
            if (net == null || !net.IsActive || client?.Connection == null) { return; }

            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count == 0) { return; }

            _scratchDirtyList.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item == null || st.Item.Removed) { continue; }
                _scratchDirtyList.Add(st);
            }

            if (_scratchDirtyList.Count == 0) { return; }

            SendStateChunks(net, null, client.Connection, _scratchDirtyList, DeliveryMethod.Reliable);
        }

        private static void SendStateChunks(
            INetworkingService net,
            IReadOnlyList<NetClient>? broadcastClients,
            NetworkConnection? singleTarget,
            List<ShieldRuntimeState> list,
            DeliveryMethod method)
        {
            int offset = 0;
            while (offset < list.Count)
            {
                int batchCount = Math.Min(MaxShieldsPerPacket, list.Count - offset);
                IWriteMessage msg = net.Start(PacketState);
                msg.WriteByte((byte)batchCount);

                for (int i = 0; i < batchCount; i++)
                {
                    var st = list[offset + i];
                    var snap = BuildSnapshot(st);
                    // Exact 18-byte per-shield record:
                    // UInt16(2) + Single(4) + Single(4) + UInt16(2) + Byte(1) + Byte(1) + UInt16(2) + Byte(1) + Byte(1)
                    msg.WriteUInt16(st.Item.ID);
                    msg.WriteSingle(snap.Hp);
                    msg.WriteSingle(snap.MaxHp);
                    msg.WriteUInt16(snap.Flags);
                    msg.WriteByte(snap.AngleQuant);
                    msg.WriteByte(snap.PhaseQuant);
                    msg.WriteUInt16(snap.PowerKwQuant);
                    msg.WriteByte(unchecked((byte)snap.CapPctQuant));
                    msg.WriteByte(snap.RechargePctQuant);
                }

                if (singleTarget != null)
                {
                    net.SendToClient(msg, singleTarget, method);
                }
                else if (broadcastClients != null)
                {
                    SendToInGameClients(net, broadcastClients, msg, method);
                }

                offset += batchCount;
            }
        }
#endif

        private void HandleShieldHit(ShieldHitEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = LuaCsSetup.Instance?.NetworkingService;
            if (server == null || net == null || !net.IsActive) { return; }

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

            // Exact 8-byte hit-flash payload: ushort(2) + short(2) + short(2) + byte(1) + byte(1)
            IWriteMessage msg = net.Start(PacketHit);
            msg.WriteUInt16(args.ItemId);
            msg.WriteInt16(relX);
            msg.WriteInt16(relY);
            msg.WriteByte(intensityQuant);
            msg.WriteByte(hitFlags);

            SendToInGameClients(net, clients, msg, DeliveryMethod.Unreliable);
#endif
        }

        private void HandleShieldBreak(ShieldBreakEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = LuaCsSetup.Instance?.NetworkingService;
            if (server == null || net == null || !net.IsActive) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            byte breakFlags = 0;
            if (args.IsEmp) { breakFlags |= 1 << 0; }
            if (args.IsSubmarine) { breakFlags |= 1 << 1; }
            if (args.IsDome) { breakFlags |= 1 << 2; }

            IWriteMessage msg = net.Start(PacketBreak);
            msg.WriteUInt16(args.ItemId);
            msg.WriteSingle(args.WorldPos.X);
            msg.WriteSingle(args.WorldPos.Y);
            msg.WriteByte(breakFlags);
            msg.WriteColorR8G8B8(args.ShieldColor);

            SendToInGameClients(net, clients, msg, DeliveryMethod.Reliable);
#endif
        }

        private void HandleShieldDischarge(ShieldDischargeEventArgs args)
        {
#if SERVER
            var server = GameMain.Server;
            var net = LuaCsSetup.Instance?.NetworkingService;
            if (server == null || net == null || !net.IsActive) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0) { return; }

            byte intensityQuant = (byte)Math.Clamp((int)Math.Round(Math.Clamp(args.Intensity, 0f, 2f) * 127.5f), 0, 255);

            IWriteMessage msg = net.Start(PacketDischarge);
            msg.WriteUInt16(args.ItemId);
            msg.WriteSingle(args.WorldPos.X);
            msg.WriteSingle(args.WorldPos.Y);
            msg.WriteSingle(args.RadiusPx);
            msg.WriteByte(intensityQuant);
            msg.WriteColorR8G8B8(args.ShieldColor);

            SendToInGameClients(net, clients, msg, DeliveryMethod.Reliable);
#endif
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
        private static void SendToInGameClients(
            INetworkingService net,
            IReadOnlyList<NetClient> clients,
            IWriteMessage msg,
            DeliveryMethod method)
        {
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c != null && c.InGame && c.Connection != null)
                {
                    net.SendToClient(msg, c.Connection, method);
                }
            }
        }
#endif

        private static BroadcastSnapshot BuildSnapshot(ShieldRuntimeState state)
        {
            float maxPhase = Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
            byte angleQuant = state.ShieldDef.Category == ShieldCategory.DeployableDome
                ? ShieldRuntimeState.QuantizeDomeRadius(state.DomeRadiusPx, state.ShieldDef.MinRadiusPx, state.ShieldDef.MaxRadiusPx)
                : (byte)Math.Clamp((int)Math.Round(ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg) / 360f * 255f), 0, 255);
            byte phaseQuant = (byte)Math.Clamp((int)Math.Round(Math.Clamp(state.PhaseCharge, 0f, maxPhase) / maxPhase * 255f), 0, 255);

            return new BroadcastSnapshot
            {
                Hp = state.CurrentHp,
                MaxHp = state.MaxHp,
                Flags = state.PackStateFlags(),
                AngleQuant = angleQuant,
                PhaseQuant = phaseQuant,
                PowerKwQuant = ShieldRuntimeState.QuantizePowerKw(state.LivePowerDemandKw),
                CapPctQuant = ShieldRuntimeState.QuantizeCapacitorPct(state.LinkedCapacitorChargePct),
                RechargePctQuant = ShieldRuntimeState.QuantizeRechargePct(state.RechargeRatePct)
            };
        }

        private static bool HasMaterialChange(BroadcastSnapshot prev, BroadcastSnapshot cur)
        {
            return Math.Abs(prev.Hp - cur.Hp) >= 0.5f ||
                   Math.Abs(prev.MaxHp - cur.MaxHp) >= 0.5f ||
                   prev.Flags != cur.Flags ||
                   prev.AngleQuant != cur.AngleQuant ||
                   prev.PhaseQuant != cur.PhaseQuant ||
                   Math.Abs((int)prev.PowerKwQuant - (int)cur.PowerKwQuant) >= 25 ||
                   Math.Abs((int)prev.CapPctQuant - (int)cur.CapPctQuant) >= 2 ||
                   (prev.CapPctQuant < 0) != (cur.CapPctQuant < 0) ||
                   prev.RechargePctQuant != cur.RechargePctQuant;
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
                   prev.RechargePctQuant != cur.RechargePctQuant;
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

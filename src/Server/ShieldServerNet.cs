using System;
using System.Collections.Generic;
using Barotrauma.Networking;
using Barotrauma.Plugins;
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
        private const float DiscreteFlushMinIntervalSec = 0.05f; // 20 Hz max discrete flush coalesce cap (0 ms latency when idle)
        private const float NewClientSyncDelaySec = 0.75f;
        private const int MaxHitsPerSecPerBucket = 15;
        private const int MaxCyberVfxPerSecPerItem = 20;
        private const int MaxControlPacketsPerSecPerClient = 30;
        private const double SyncRequestCooldownSec = 2.0;
        private const double EntityPruneIntervalSec = 10.0;

        // Generous spatial broadcast cull radii (beyond max camera zoom & audio range) for transient VFX packets
        private const float SubHitVfxCullDistancePx = 5500f;
        private const float PersonalHitVfxCullDistancePx = 3200f;
        private const float SubBreakVfxCullDistancePx = 6500f;
        private const float PersonalBreakVfxCullDistancePx = 3600f;
        private const float MinDischargeVfxCullDistancePx = 3200f;
        private const float CyberArcVfxCullDistancePx = 3200f;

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
            public ushort LockoutTenths;
            public ushort EmpLockoutTenths;
        }

        private readonly Dictionary<ushort, BroadcastSnapshot> _lastSent = new Dictionary<ushort, BroadcastSnapshot>();
        private readonly HashSet<ushort> _dirtyItemIds = new HashSet<ushort>();
        private readonly HashSet<ushort> _detachedTurretIds = new HashSet<ushort>();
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
        private readonly List<ushort> _staleItemIdScratch = new List<ushort>();
        private readonly List<int> _staleIntBucketScratch = new List<int>();
        private readonly AegisShieldStateRecord[]?[] _chunkBufferCache = new AegisShieldStateRecord[AegisStateBatchPacket.MaxEntries + 1][];

        private float _deltaAccum;
        private float _discreteFlushAccum = DiscreteFlushMinIntervalSec;
        private double _lastEntityPruneTime;
        private bool _hasDiscreteDirty;
        private bool _initialized;
        private bool _receiversRegistered;

        public void Initialize()
        {
            if (_initialized) { return; }
            _initialized = true;

            ShieldEventHub.OnServerTick += HandleServerTick;
            ShieldEventHub.OnShieldHitVfx += HandleShieldHit;
            ShieldEventHub.OnShieldBreakVfx += HandleShieldBreak;
            ShieldEventHub.OnShieldDischargeVfx += HandleShieldDischarge;
            ShieldEventHub.OnCyberWeaponVfx += HandleCyberWeaponVfx;
            ShieldEventHub.OnShieldStateChanged += HandleShieldStateChanged;
            ShieldEventHub.OnTurretAddonDetached += HandleTurretAddonDetached;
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
            ShieldEventHub.OnTurretAddonDetached -= HandleTurretAddonDetached;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            ResetTracking();
            Array.Clear(_chunkBufferCache, 0, _chunkBufferCache.Length);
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
            if (!_initialized || sender?.Connection == null || !sender.InGame) { return; }

            double now = Timing.TotalTime;
            // Defer initial snapshots while Barotrauma is still streaming mid-round entities to this client;
            // do not consume cooldown or mark synced until mid-round sync finishes.
            if (sender.NeedsMidRoundSync)
            {
                _syncedClientSessions.Remove(sender.SessionId);
                _pendingClientFullSync[sender.SessionId] = now + 0.1;
                return;
            }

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

        private void HandleClientControl(AegisControlPacket packet, NetClient sender)
        {
            if (!_initialized || sender?.Connection == null || !sender.InGame) { return; }

            Character? actor = sender.Character;
            if (actor == null || actor.Removed || actor.IsDead) { return; }

            try
            {
                ushort itemId = packet.ItemId;
                var op = (ShieldControlOp)packet.OpCode;
                float rawValue = packet.Value;
                ushort targetItemId = packet.TargetItemId;

                if (!ShieldControlDispatcher.IsValidControlOp(op)) { return; }
                if (!float.IsFinite(rawValue)) { return; }

                if (!TryConsumeRateSlot(_ctrlTimestampsByClient, sender.SessionId, MaxControlPacketsPerSecPerClient, Timing.TotalTime))
                {
                    return;
                }

                if (Entity.FindEntityByID(itemId) is not Item item || item.Removed)
                {
                    return;
                }

                if (!ShieldControlDispatcher.CanCharacterControlRequest(actor, item, op, targetItemId, sender))
                {
                    return;
                }

                bool handled = (op == ShieldControlOp.TurretAddonShipyardInstall ||
                                op == ShieldControlOp.TurretAddonShipyardRemove)
                    ? ShieldControlDispatcher.ApplyShipyardTurretAddonControl(item, op, rawValue, actor, sender)
                    : ShieldControlDispatcher.ApplyControl(item, op, rawValue, actor, targetItemId);
                if (!handled) { return; }

                // Mark affected shield dirty so delta broadcast catches per-unit console, periscope, shipyard & direct commands immediately
                string? prefabId = item.Prefab?.Identifier.Value;
                bool usesTargetId =
                    (!string.IsNullOrEmpty(prefabId) &&
                     prefabId.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase)) ||
                    (op == ShieldControlOp.SetEnabled && targetItemId != 0 && item.GetComponent<Barotrauma.Items.Components.Controller>() != null) ||
                    op == ShieldControlOp.TurretAddonDetach;

                if (usesTargetId)
                {
                    if (targetItemId != 0)
                    {
                        var targetState = ShieldStateStore.FindByItemId(targetItemId);
                        targetState?.MarkDirty();
                        _dirtyItemIds.Add(targetItemId);
                    }
                }
                else
                {
                    var itemState = ShieldStateStore.FindByItemId(item.ID);
                    itemState?.MarkDirty();
                    _dirtyItemIds.Add(item.ID);
                }

                // Discrete toggles/mode/recharge/radius flush immediately via _hasDiscreteDirty without breaking the 8 Hz continuous cap;
                // only TriggerPhaseDischarge needs an immediate continuous flush for its PhaseCharge reset.
                if (op != ShieldControlOp.SetFacingAngle)
                {
                    _hasDiscreteDirty = true;
                }
                if (op == ShieldControlOp.TriggerPhaseDischarge)
                {
                    _deltaAccum = DeltaSyncIntervalSec;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldServerNet Control handle error: {ex.Message}");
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

        private void ClearClientSessionMaps()
        {
            if (_syncedClientSessions.Count > 0) { _syncedClientSessions.Clear(); }
            if (_pendingClientFullSync.Count > 0) { _pendingClientFullSync.Clear(); }
            if (_ctrlTimestampsByClient.Count > 0) { _ctrlTimestampsByClient.Clear(); }
            if (_lastSyncRequestByClient.Count > 0) { _lastSyncRequestByClient.Clear(); }
        }

        private void ResetTracking()
        {
            _lastSent.Clear();
            _dirtyItemIds.Clear();
            _detachedTurretIds.Clear();
            _scratchDirtyList.Clear();
            _scratchFlushList.Clear();
            _hitTimestampsByBucket.Clear();
            _cyberVfxTimestampsByItem.Clear();
            ClearClientSessionMaps();
            _activeSessionScratch.Clear();
            _expiredPendingScratch.Clear();
            _staleItemIdScratch.Clear();
            _staleIntBucketScratch.Clear();
            _deltaAccum = 0f;
            _discreteFlushAccum = DiscreteFlushMinIntervalSec;
            _lastEntityPruneTime = 0.0;
            _hasDiscreteDirty = false;
        }

        private void HandleTurretAddonDetached(ushort itemId)
        {
            if (itemId == 0) { return; }
            _detachedTurretIds.Add(itemId);
            _lastSent.Remove(itemId);
            _dirtyItemIds.Remove(itemId);
            _hasDiscreteDirty = true;
        }

        private void HandleShieldStateChanged(ShieldRuntimeState state)
        {
            if (state?.Item == null || state.Item.Removed) { return; }
            ushort id = state.Item.ID;
            _detachedTurretIds.Remove(id);
            _dirtyItemIds.Add(id);

            if (!_hasDiscreteDirty)
            {
                if (!_lastSent.TryGetValue(id, out var prev))
                {
                    _hasDiscreteDirty = true;
                }
                else
                {
                    var cur = BuildSnapshot(state);
                    if (IsDiscreteChange(prev, cur, state.ShieldDef.Category))
                    {
                        _hasDiscreteDirty = true;
                    }
                }
            }
        }

        private void HandleServerTick(float deltaTime)
        {
#if SERVER
            var server = GameMain.Server;
            var net = AegisServices.GameNetwork;
            if (server == null || server.ServerPeer == null || net == null) { return; }

            var clients = server.ConnectedClients;
            if (clients == null || clients.Count == 0)
            {
                // Always clear session maps when empty so recycled SessionIds get automatic snapshots and fresh rate limits
                ClearClientSessionMaps();
                return;
            }

            double now = Timing.TotalTime;
            CheckNewAndPendingClients(clients, now);
            PruneStaleEntityTrackingIfDue(now);

            _deltaAccum += deltaTime;
            _discreteFlushAccum = Math.Min(_discreteFlushAccum + deltaTime, DiscreteFlushMinIntervalSec);
            bool flushContinuous = _deltaAccum >= DeltaSyncIntervalSec;
            bool flushDiscrete = _hasDiscreteDirty && _discreteFlushAccum >= DiscreteFlushMinIntervalSec;
            if (flushContinuous)
            {
                _deltaAccum = 0f;
            }

            // Flush discrete state changes with 0 ms idle latency & 20 Hz burst coalescing,
            // while strictly capping continuous HP/angle/power scans to ~8 Hz.
            if (flushContinuous || flushDiscrete)
            {
                _hasDiscreteDirty = false;
                _discreteFlushAccum = 0f;
                BroadcastDirtyStates(net, clients, flushContinuous);
            }
#endif
        }

#if SERVER
        private static bool TryGetBroadcastContext(
            out IGameNetwork net,
            out IReadOnlyList<NetClient> clients)
        {
            var server = GameMain.Server;
            var gnet = AegisServices.GameNetwork;
            if (server != null && server.ServerPeer != null && gnet != null &&
                server.ConnectedClients != null && server.ConnectedClients.Count > 0)
            {
                net = gnet;
                clients = server.ConnectedClients;
                return true;
            }

            net = null!;
            clients = null!;
            return false;
        }

        private void CheckNewAndPendingClients(IReadOnlyList<NetClient> clients, double now)
        {
            _activeSessionScratch.Clear();
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c == null || c.Connection == null) { continue; }
                _activeSessionScratch.Add(c.SessionId);

                if (c.NeedsMidRoundSync)
                {
                    // Mid-round sync still streaming entities: ensure this client gets a fresh full snapshot once finished
                    _syncedClientSessions.Remove(c.SessionId);
                    continue;
                }

                if (c.InGame && !_syncedClientSessions.Contains(c.SessionId) && !_pendingClientFullSync.ContainsKey(c.SessionId))
                {
                    _pendingClientFullSync[c.SessionId] = now + NewClientSyncDelaySec;
                }
            }

            // Prune disconnected clients from all session tracking maps unconditionally (handles 1-out/1-in session swaps)
            PruneInactiveSessions(_syncedClientSessions);
            PruneInactiveSessions(_ctrlTimestampsByClient);
            PruneInactiveSessions(_lastSyncRequestByClient);

            if (_pendingClientFullSync.Count == 0) { return; }

            _expiredPendingScratch.Clear();
            foreach (var kv in _pendingClientFullSync)
            {
                if (!_activeSessionScratch.Contains(kv.Key))
                {
                    _expiredPendingScratch.Add(kv.Key);
                    continue;
                }

                if (now >= kv.Value)
                {
                    NetClient? candidate = FindClientBySessionId(clients, kv.Key);
                    if (candidate == null || !candidate.NeedsMidRoundSync)
                    {
                        _expiredPendingScratch.Add(kv.Key);
                    }
                }
            }

            for (int i = 0; i < _expiredPendingScratch.Count; i++)
            {
                byte sid = _expiredPendingScratch[i];
                _pendingClientFullSync.Remove(sid);
                if (!_activeSessionScratch.Contains(sid)) { continue; }

                NetClient? target = FindClientBySessionId(clients, sid);
                if (target != null && target.InGame && !target.NeedsMidRoundSync && target.Connection != null)
                {
                    SendFullSnapshotToClient(target);
                    _syncedClientSessions.Add(sid);
                }
            }
        }

        private void PruneInactiveSessions(HashSet<byte> sessions)
        {
            if (sessions.Count == 0) { return; }
            _expiredPendingScratch.Clear();
            foreach (byte sid in sessions)
            {
                if (!_activeSessionScratch.Contains(sid))
                {
                    _expiredPendingScratch.Add(sid);
                }
            }
            for (int i = 0; i < _expiredPendingScratch.Count; i++)
            {
                sessions.Remove(_expiredPendingScratch[i]);
            }
        }

        private void PruneInactiveSessions<TValue>(Dictionary<byte, TValue> map)
        {
            if (map.Count == 0) { return; }
            _expiredPendingScratch.Clear();
            foreach (byte sid in map.Keys)
            {
                if (!_activeSessionScratch.Contains(sid))
                {
                    _expiredPendingScratch.Add(sid);
                }
            }
            for (int i = 0; i < _expiredPendingScratch.Count; i++)
            {
                map.Remove(_expiredPendingScratch[i]);
            }
        }

        private void PruneStaleEntityTrackingIfDue(double now)
        {
            if (now >= _lastEntityPruneTime && (now - _lastEntityPruneTime) < EntityPruneIntervalSec)
            {
                return;
            }
            _lastEntityPruneTime = now;

            if (_lastSent.Count > 0)
            {
                _staleItemIdScratch.Clear();
                foreach (ushort id in _lastSent.Keys)
                {
                    if (ShieldStateStore.FindByItemId(id) == null)
                    {
                        _staleItemIdScratch.Add(id);
                    }
                }
                for (int i = 0; i < _staleItemIdScratch.Count; i++)
                {
                    ushort id = _staleItemIdScratch[i];
                    _lastSent.Remove(id);
                    _dirtyItemIds.Remove(id);
                }
            }

            PruneStaleRateBuckets(_hitTimestampsByBucket, _staleIntBucketScratch, now);
            PruneStaleRateBuckets(_cyberVfxTimestampsByItem, _staleItemIdScratch, now);
        }

        private static void PruneStaleRateBuckets<TKey>(
            Dictionary<TKey, Queue<double>> map,
            List<TKey> staleScratch,
            double now) where TKey : notnull
        {
            if (map.Count == 0) { return; }
            staleScratch.Clear();
            foreach (var kv in map)
            {
                var q = kv.Value;
                while (q.Count > 0 && now - q.Peek() >= 1.0)
                {
                    q.Dequeue();
                }
                if (q.Count == 0)
                {
                    staleScratch.Add(kv.Key);
                }
            }
            for (int i = 0; i < staleScratch.Count; i++)
            {
                map.Remove(staleScratch[i]);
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
            if (all.Count == 0 && _detachedTurretIds.Count == 0) { return; }

            _scratchFlushList.Clear();

            // Flush explicit 1-shot TurretAddonTier.None clear records for detached/removed turret shields
            if (_detachedTurretIds.Count > 0)
            {
                foreach (ushort detachedId in _detachedTurretIds)
                {
                    if (ShieldStateStore.FindByItemId(detachedId) != null) { continue; }
                    _scratchFlushList.Add((detachedId, new BroadcastSnapshot
                    {
                        Hp = 0f,
                        MaxHp = 1f,
                        Flags = 0,
                        AngleQuant = 0,
                        PhaseQuant = 0,
                        PowerKwQuant = 0,
                        CapPctQuant = AegisShieldStateRecord.NoCapacitorByte,
                        RechargePctQuant = 100,
                        MountCenterQuant = 0,
                        MountSweepQuant = 0,
                        LockoutTenths = 0,
                        EmpLockoutTenths = 0
                    }));
                }
                _detachedTurretIds.Clear();
            }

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
                else if (IsDiscreteChange(prev, snap, st.ShieldDef.Category))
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

        private void SendStateChunks(
            IGameNetwork net,
            IReadOnlyList<NetClient>? broadcastClients,
            NetClient? singleTarget,
            List<(ushort ItemId, BroadcastSnapshot Snap)> list)
        {
            int offset = 0;
            while (offset < list.Count)
            {
                int batchCount = Math.Min(AegisStateBatchPacket.MaxEntries, list.Count - offset);
                var entries = _chunkBufferCache[batchCount] ??= new AegisShieldStateRecord[batchCount];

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
                        MountSweepQuant = snap.MountSweepQuant,
                        LockoutTenths = snap.LockoutTenths,
                        EmpLockoutTenths = snap.EmpLockoutTenths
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
            if (!TryGetBroadcastContext(out var net, out var clients)) { return; }
            if (!float.IsFinite(args.HitWorldPos.X) || !float.IsFinite(args.HitWorldPos.Y)) { return; }

            var state = ShieldStateStore.FindByItemId(args.ItemId);
            Item? item = state?.Item ?? Entity.FindEntityByID(args.ItemId) as Item;
            if (item == null || item.Removed) { return; }

            // Cap hit-flash packets at 15/sec per submarine (or per shield item for off-sub personal/dome hits)
            int bucketKey = (args.IsSubmarine && item.Submarine != null)
                ? (int)item.Submarine.ID
                : (0x100000 | item.ID);
            if (!TryConsumeRateSlot(_hitTimestampsByBucket, bucketKey, MaxHitsPerSecPerBucket, Timing.TotalTime))
            {
                return;
            }

            Vector2 anchor = AegisNetPackets.ComputeHitAnchor(item, args.IsSubmarine);
            if (!float.IsFinite(anchor.X) || !float.IsFinite(anchor.Y)) { return; }

            short relX = (short)Math.Clamp((int)Math.Round(args.HitWorldPos.X - anchor.X), short.MinValue, short.MaxValue);
            short relY = (short)Math.Clamp((int)Math.Round(args.HitWorldPos.Y - anchor.Y), short.MinValue, short.MaxValue);
            float safeIntensity = float.IsFinite(args.Intensity) ? Math.Clamp(args.Intensity, 0f, 2f) : 1f;
            byte intensityQuant = (byte)Math.Clamp((int)Math.Round(safeIntensity * 127.5f), 0, 255);
            float safeAngle = float.IsFinite(args.ImpactAngleDeg) ? args.ImpactAngleDeg : 0f;

            int sector = (int)Math.Floor(ShieldMath.NormalizeAngleDeg(safeAngle) / 22.5f) & 0x0F;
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

            float cullDist = args.IsSubmarine ? SubHitVfxCullDistancePx : PersonalHitVfxCullDistancePx;
            SendToNearbyInGameClients(net, clients, AegisNetHeader.Hit, packet, args.HitWorldPos, cullDist, args.IsSubmarine ? item.Submarine : null);
#endif
        }

        private void HandleShieldBreak(ShieldBreakEventArgs args)
        {
#if SERVER
            if (!TryGetBroadcastContext(out var net, out var clients)) { return; }
            if (!float.IsFinite(args.WorldPos.X) || !float.IsFinite(args.WorldPos.Y)) { return; }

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

            Submarine? sub = args.IsSubmarine ? (ShieldStateStore.FindByItemId(args.ItemId)?.Item?.Submarine) : null;
            float cullDist = args.IsSubmarine ? SubBreakVfxCullDistancePx : PersonalBreakVfxCullDistancePx;
            SendToNearbyInGameClients(net, clients, AegisNetHeader.Break, packet, args.WorldPos, cullDist, sub);
#endif
        }

        private void HandleShieldDischarge(ShieldDischargeEventArgs args)
        {
#if SERVER
            if (!TryGetBroadcastContext(out var net, out var clients)) { return; }
            if (!float.IsFinite(args.WorldPos.X) || !float.IsFinite(args.WorldPos.Y) || !float.IsFinite(args.RadiusPx)) { return; }

            float safeIntensity = float.IsFinite(args.Intensity) ? Math.Clamp(args.Intensity, 0f, 2f) : 1f;
            byte intensityQuant = (byte)Math.Clamp((int)Math.Round(safeIntensity * 127.5f), 0, 255);

            var packet = new AegisDischargePacket
            {
                ItemId = args.ItemId,
                WorldX = args.WorldPos.X,
                WorldY = args.WorldPos.Y,
                RadiusPx = args.RadiusPx,
                IntensityQuant = intensityQuant,
                ShieldColor = args.ShieldColor
            };

            float cullDist = Math.Max(MinDischargeVfxCullDistancePx, args.RadiusPx + 2800f);
            SendToNearbyInGameClients(net, clients, AegisNetHeader.Discharge, packet, args.WorldPos, cullDist, eventSubmarine: null);
#endif
        }

        private void HandleCyberWeaponVfx(CyberWeaponVfxEventArgs args)
        {
#if SERVER
            if (!TryGetBroadcastContext(out var net, out var clients)) { return; }

            if (!TryConsumeRateSlot(_cyberVfxTimestampsByItem, args.ItemId, MaxCyberVfxPerSecPerItem, Timing.TotalTime))
            {
                return;
            }

            byte safeChainCount = (byte)Math.Min((int)args.ChainCount, ProstheticWeaponManager.ArcMaxChainHops);
            float startX = float.IsFinite(args.StartWorld.X) ? args.StartWorld.X : 0f;
            float startY = float.IsFinite(args.StartWorld.Y) ? args.StartWorld.Y : 0f;
            float endX = float.IsFinite(args.EndWorld.X) ? args.EndWorld.X : 0f;
            float endY = float.IsFinite(args.EndWorld.Y) ? args.EndWorld.Y : 0f;

            var packet = new AegisCyberArcPacket
            {
                ItemId = args.ItemId,
                Flags = args.Flags,
                StartX = startX,
                StartY = startY,
                EndX = endX,
                EndY = endY,
                ChainCount = safeChainCount,
                Chain1X = float.IsFinite(args.Chain1World.X) ? args.Chain1World.X : 0f,
                Chain1Y = float.IsFinite(args.Chain1World.Y) ? args.Chain1World.Y : 0f,
                Chain2X = float.IsFinite(args.Chain2World.X) ? args.Chain2World.X : 0f,
                Chain2Y = float.IsFinite(args.Chain2World.Y) ? args.Chain2World.Y : 0f,
                ArcColor = args.ArcColor
            };

            Vector2 cullOrigin = new Vector2((startX + endX) * 0.5f, (startY + endY) * 0.5f);
            SendToNearbyInGameClients(net, clients, AegisNetHeader.CyberArc, packet, cullOrigin, CyberArcVfxCullDistancePx, eventSubmarine: null);
#endif
        }

        private static bool TryConsumeRateSlot<TKey>(
            Dictionary<TKey, Queue<double>> buckets,
            TKey key,
            int maxPerSecond,
            double now) where TKey : notnull
        {
            if (!buckets.TryGetValue(key, out var queue))
            {
                queue = new Queue<double>(maxPerSecond + 1);
                buckets[key] = queue;
            }

            while (queue.Count > 0 && now - queue.Peek() >= 1.0)
            {
                queue.Dequeue();
            }

            if (queue.Count >= maxPerSecond)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }

        internal static bool ShouldReceiveSpatialVfx(
            Vector2 eventWorldPos,
            Vector2? clientWorldPos,
            bool sameSubmarine,
            float maxDistancePx)
        {
            if (sameSubmarine) { return true; }
            if (!clientWorldPos.HasValue) { return true; }
            if (!float.IsFinite(eventWorldPos.X) || !float.IsFinite(eventWorldPos.Y) ||
                !float.IsFinite(clientWorldPos.Value.X) || !float.IsFinite(clientWorldPos.Value.Y))
            {
                return true;
            }
            float maxDist = float.IsFinite(maxDistancePx) && maxDistancePx > 0f ? maxDistancePx : 3200f;
            return Vector2.DistanceSquared(eventWorldPos, clientWorldPos.Value) <= maxDist * maxDist;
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
                if (c != null && c.InGame && !c.NeedsMidRoundSync && c.Connection != null)
                {
                    net.SendToClient(c, header, packet);
                }
            }
        }

        private static void SendToNearbyInGameClients<TData>(
            IGameNetwork net,
            IReadOnlyList<NetClient> clients,
            AegisNetHeader header,
            TData packet,
            Vector2 eventWorldPos,
            float maxDistancePx,
            Submarine? eventSubmarine) where TData : struct, INetSerializableStruct
        {
            for (int i = 0; i < clients.Count; i++)
            {
                var c = clients[i];
                if (c == null || !c.InGame || c.NeedsMidRoundSync || c.Connection == null) { continue; }

                Character? ch = c.Character;
                bool hasLiveChar = ch != null && !ch.Removed;
                bool sameSub = eventSubmarine != null && hasLiveChar && ReferenceEquals(ch!.Submarine, eventSubmarine);
                Vector2? clientPos = hasLiveChar
                    ? ch!.WorldPosition
                    : c.SpectatePos;

                if (ShouldReceiveSpatialVfx(eventWorldPos, clientPos, sameSub, maxDistancePx))
                {
                    net.SendToClient(c, header, packet);
                }
            }
        }
#endif

        private static bool IsDiscreteChange(in BroadcastSnapshot prev, in BroadcastSnapshot cur, ShieldCategory category)
        {
            return ShieldStateStore.RequiresReliableStateSync(
                prev.Flags,
                cur.Flags,
                prev.RechargePctQuant,
                cur.RechargePctQuant,
                prev.AngleQuant,
                cur.AngleQuant,
                category) ||
                prev.MountCenterQuant != cur.MountCenterQuant ||
                prev.MountSweepQuant != cur.MountSweepQuant ||
                cur.LockoutTenths > prev.LockoutTenths + 2 ||
                cur.EmpLockoutTenths > prev.EmpLockoutTenths + 2;
        }

        private static BroadcastSnapshot BuildSnapshot(ShieldRuntimeState state)
        {
            float maxPhase = Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
            byte angleQuant;
            if (state.ShieldDef.Category == ShieldCategory.DeployableDome)
            {
                ShieldDefinitions.ResolveDomeRadiusBounds(state.ShieldDef, out float minR, out float maxR, out _);
                angleQuant = ShieldRuntimeState.QuantizeDomeRadius(state.DomeRadiusPx, minR, maxR);
            }
            else
            {
                angleQuant = (byte)Math.Clamp((int)Math.Round(ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg) / 360f * 255f), 0, 255);
            }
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
                CapPctQuant = AegisShieldStateRecord.EncodeCapacitorPct(state.LinkedCapacitorChargePct),
                RechargePctQuant = ShieldRuntimeState.QuantizeRechargePct(state.RechargeRatePct),
                MountCenterQuant = mountCenterQuant,
                MountSweepQuant = mountSweepQuant,
                LockoutTenths = AegisShieldStateRecord.EncodeLockoutTenths(state.LockoutTimer),
                EmpLockoutTenths = AegisShieldStateRecord.EncodeLockoutTenths(state.EmpLockoutTimer)
            };
        }

        private static bool HasMaterialChange(BroadcastSnapshot prev, BroadcastSnapshot cur)
        {
            bool prevNone = prev.CapPctQuant == AegisShieldStateRecord.NoCapacitorByte;
            bool curNone = cur.CapPctQuant == AegisShieldStateRecord.NoCapacitorByte;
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
                   prev.MountSweepQuant != cur.MountSweepQuant ||
                   Math.Abs((int)prev.LockoutTenths - (int)cur.LockoutTenths) >= 5 ||
                   Math.Abs((int)prev.EmpLockoutTenths - (int)cur.EmpLockoutTenths) >= 5;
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
                   prev.MountSweepQuant != cur.MountSweepQuant ||
                   prev.LockoutTenths != cur.LockoutTenths ||
                   prev.EmpLockoutTenths != cur.EmpLockoutTenths;
        }
    }
}

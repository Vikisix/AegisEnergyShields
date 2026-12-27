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

        // Per-item cooldown & global one-shot polyphony cap
        private const double PolyphonyWindowSec = 0.15;
        private const int MaxSimultaneousOneShots = 12;
        private const int MaxCooldownCacheEntries = 512;

        // Spatial looping ambient audio tuning (subtle by default, gated by EnableAmbientHum & ShieldAudioVolume)
        private const float AmbientUpdateIntervalSec = 0.10f;
        private const int MaxAmbientLoopChannels = 8;
        private const float SubHumSubtleScale = 0.36f;
        private const float DomeHumSubtleScale = 0.40f;
        private const float Personal360HumSubtleScale = 0.22f;
        private const float LowAlarmSubtleScale = 0.34f;
        private const float LowAlarmEnterThreshold = 0.25f;
        private const float LowAlarmExitThreshold = 0.28f;

        private readonly struct SoundCooldownKey : IEquatable<SoundCooldownKey>
        {
            public readonly ushort ItemId;
            public readonly string EventName;

            public SoundCooldownKey(ushort itemId, string eventName)
            {
                ItemId = itemId;
                EventName = eventName ?? string.Empty;
            }

            public bool Equals(SoundCooldownKey other) =>
                ItemId == other.ItemId &&
                string.Equals(EventName, other.EventName, StringComparison.OrdinalIgnoreCase);

            public override bool Equals(object? obj) => obj is SoundCooldownKey other && Equals(other);

            public override int GetHashCode() =>
                HashCode.Combine(ItemId, StringComparer.OrdinalIgnoreCase.GetHashCode(EventName));
        }

        private struct ObservedAudioState
        {
            public bool IsEnabled;
            public float Hp;
            public float MaxHp;
            public bool IsAimProjecting;
            public int SealedBreaches;
            public bool BreachSealBurstActive;
        }

        private struct AmbientLoopCandidate
        {
            public SoundCooldownKey Key;
            public Vector2 WorldPos;
            public float VolumeScale;
            public float FreqMult;
            public float DistSq;
        }

        private static bool IsMultiplayerClient => GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient;

        private readonly Dictionary<string, Sound?> _soundCache = new Dictionary<string, Sound?>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<SoundCooldownKey, double> _lastSoundPlayTime = new Dictionary<SoundCooldownKey, double>();
        private readonly Queue<double> _recentOneShotTimes = new Queue<double>(MaxSimultaneousOneShots + 4);
        private readonly Dictionary<ushort, ObservedAudioState> _observedAudio = new Dictionary<ushort, ObservedAudioState>();
        private readonly Dictionary<SoundCooldownKey, SoundChannel> _activeLoops = new Dictionary<SoundCooldownKey, SoundChannel>();
        private readonly HashSet<ushort> _lowAlarmLatchedItems = new HashSet<ushort>();
        private readonly List<AmbientLoopCandidate> _ambientCandidatesScratch = new List<AmbientLoopCandidate>(16);
        private readonly HashSet<SoundCooldownKey> _ambientDesiredKeysScratch = new HashSet<SoundCooldownKey>();
        private readonly List<SoundCooldownKey> _ambientStaleKeysScratch = new List<SoundCooldownKey>();
        private readonly List<ushort> _staleObservedKeysScratch = new List<ushort>();
        private readonly HashSet<ushort> _liveObservedIdsScratch = new HashSet<ushort>();

        private readonly Dictionary<ushort, (float Lockout, float EmpLockout)> _clientLockouts =
            new Dictionary<ushort, (float, float)>();
        private readonly List<ushort> _lockoutTickKeysScratch = new List<ushort>();
        private readonly Dictionary<ushort, CharacterTeamType> _clientDomeOwnerTeams =
            new Dictionary<ushort, CharacterTeamType>();

        private readonly Dictionary<ulong, double> _lastContinuousCtrlSend = new Dictionary<ulong, double>();
        private readonly Dictionary<ushort, (AegisShieldStateRecord Record, double ExpireTime)> _pendingUnmatchedStates =
            new Dictionary<ushort, (AegisShieldStateRecord, double)>();
        private readonly List<ushort> _expiredPendingKeys = new List<ushort>();
        private readonly Random _rng = new Random();

        private bool _initialized;
        private bool _receiversRegistered;
        private bool _midRoundSyncHookRegistered;
        private bool _requestedInitialSync;
        private bool _wasMidRoundSyncing;
        private double _lastClientScanTime = -999.0;
        private float _ambientUpdateAccum;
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
            ShieldEventHub.OnShieldAudioCue += HandleLocalAudioCue;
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
            StopAllLoopingChannels(immediate: true);
            _soundCache.Clear();
#if CLIENT
            RegisterNetworkReceivers();
#endif
        }

        internal void OnWorldUnload()
        {
            StopAllLoopingChannels(immediate: true);
            _requestedInitialSync = false;
            _wasMidRoundSyncing = false;
            _lastClientScanTime = -999.0;
            _ambientUpdateAccum = 0f;
            _pendingUnmatchedStates.Clear();
            _expiredPendingKeys.Clear();
            _lastContinuousCtrlSend.Clear();
            _clientLockouts.Clear();
            _lockoutTickKeysScratch.Clear();
            _clientDomeOwnerTeams.Clear();
            _observedAudio.Clear();
            _lowAlarmLatchedItems.Clear();
            _ambientCandidatesScratch.Clear();
            _ambientDesiredKeysScratch.Clear();
            _ambientStaleKeysScratch.Clear();
            _staleObservedKeysScratch.Clear();
            _liveObservedIdsScratch.Clear();
            _recentOneShotTimes.Clear();
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;
            _receiversRegistered = false;

#if CLIENT
            if (_midRoundSyncHookRegistered)
            {
                _midRoundSyncHookRegistered = false;
                try
                {
                    AegisServices.SimpleHooks?.DeregisterHook<PluginMidRoundSyncReceiveCompletedDelegate>(HandleMidRoundSyncCompleted);
                }
                catch { }
            }
#endif

            ShieldEventHub.OnClientTick -= HandleClientTick;
            ShieldEventHub.OnShieldHitVfx -= HandleLocalHitVfx;
            ShieldEventHub.OnShieldBreakVfx -= HandleLocalBreakVfx;
            ShieldEventHub.OnShieldDischargeVfx -= HandleLocalDischargeVfx;
            ShieldEventHub.OnCyberWeaponVfx -= HandleLocalCyberWeaponVfx;
            ShieldEventHub.OnShieldAudioCue -= HandleLocalAudioCue;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            // Do NOT Dispose Sound instances here: Barotrauma's SoundManager owns and shares cached Sounds.
            // Looping SoundChannels ARE owned by this manager and MUST be disposed cleanly.
            OnWorldUnload();
            _soundCache.Clear();
            _lastSoundPlayTime.Clear();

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

        // ---- Cross-Lane Client Lockout, Dome Ownership & Audio Helpers ----

        /// <summary>
        /// Returns remaining collapse lockout seconds for <paramref name="itemId"/> on both
        /// Singleplayer/Host (live authoritative timer) and MP Client (smoothly ticked synced timer).
        /// </summary>
        public static float GetClientLockoutRemaining(ushort itemId)
        {
            if (itemId == 0) { return 0f; }

            if (AegisShieldsMod.IsAuthoritative)
            {
                var authState = ShieldStateStore.FindByItemId(itemId);
                return authState != null && float.IsFinite(authState.LockoutTimer)
                    ? Math.Max(0f, authState.LockoutTimer)
                    : 0f;
            }

            var inst = Instance;
            if (inst != null && inst._clientLockouts.TryGetValue(itemId, out var entry))
            {
                return float.IsFinite(entry.Lockout) ? Math.Max(0f, entry.Lockout) : 0f;
            }

            var state = ShieldStateStore.FindByItemId(itemId);
            return state != null && float.IsFinite(state.LockoutTimer) ? Math.Max(0f, state.LockoutTimer) : 0f;
        }

        /// <summary>
        /// Returns remaining EMP disruption lockout seconds for <paramref name="itemId"/> on both
        /// Singleplayer/Host (live authoritative timer) and MP Client (smoothly ticked synced timer).
        /// </summary>
        public static float GetClientEmpLockoutRemaining(ushort itemId)
        {
            if (itemId == 0) { return 0f; }

            if (AegisShieldsMod.IsAuthoritative)
            {
                var authState = ShieldStateStore.FindByItemId(itemId);
                return authState != null && float.IsFinite(authState.EmpLockoutTimer)
                    ? Math.Max(0f, authState.EmpLockoutTimer)
                    : 0f;
            }

            var inst = Instance;
            if (inst != null && inst._clientLockouts.TryGetValue(itemId, out var entry))
            {
                return float.IsFinite(entry.EmpLockout) ? Math.Max(0f, entry.EmpLockout) : 0f;
            }

            var state = ShieldStateStore.FindByItemId(itemId);
            return state != null && float.IsFinite(state.EmpLockoutTimer) ? Math.Max(0f, state.EmpLockoutTimer) : 0f;
        }

        /// <summary>
        /// Returns the authoritative/synced <see cref="CharacterTeamType"/> for a DeployableDome item.
        /// </summary>
        public static CharacterTeamType GetClientDomeOwnerTeam(ushort itemId)
        {
            if (itemId == 0) { return CharacterTeamType.None; }

            var state = ShieldStateStore.FindByItemId(itemId);
            if (state != null)
            {
                return PersonalShieldManager.ResolveDomeOwnerTeam(state);
            }

            var inst = Instance;
            if (inst != null && inst._clientDomeOwnerTeams.TryGetValue(itemId, out var cachedTeam))
            {
                return cachedTeam;
            }

            return CharacterTeamType.None;
        }

        /// <summary>Plays a named Aegis shield sound event keyed by <paramref name="itemId"/> cooldown.</summary>
        public static void PlayShieldEventSound(ushort itemId, string eventName, Vector2 worldPos, float volumeScale = 1f)
        {
            Instance?.PlayShieldSound(eventName, worldPos, volumeScale, freqOverride: null, itemId: itemId);
        }

        /// <summary>Plays a named Aegis shield sound event with an explicit pitch multiplier override.</summary>
        public static void PlayShieldEventSound(ushort itemId, string eventName, Vector2 worldPos, float volumeScale, float? freqOverride)
        {
            Instance?.PlayShieldSound(eventName, worldPos, volumeScale, freqOverride: freqOverride, itemId: itemId);
        }

        /// <summary>Plays the subtle Buckler / Bulwark RMB deploy or retract sound cue.</summary>
        public static void PlayBucklerAimCue(ushort itemId, Vector2 worldPos, bool deployed)
        {
            Instance?.PlayShieldSound(deployed ? "BucklerDeploy" : "BucklerRetract", worldPos, 1.0f, freqOverride: null, itemId: itemId);
        }

        /// <summary>Plays the Hardlight Breach-Seal clamp engagement cue.</summary>
        public static void PlayBreachSealClampCue(ushort itemId, Vector2 worldPos)
        {
            Instance?.PlayShieldSound("BreachSealClamp", worldPos, 1.0f, freqOverride: null, itemId: itemId);
        }

        /// <summary>
        /// Convenience helper for toggling a weapon turret's Bastion Shield from its linked Periscope.
        /// </summary>
        public static bool SendPeriscopeTurretShieldToggle(Item? periscope, Item? turret, bool desiredEnabled)
        {
            if (periscope == null || periscope.Removed || turret == null || turret.Removed) { return false; }
            return SendOrApplyControl(
                periscope,
                ShieldControlOp.SetEnabled,
                desiredEnabled ? 1f : 0f,
                isContinuousDrag: false,
                isDragEnd: false,
                targetItemId: turret.ID);
        }

        /// <summary>
        /// Convenience helper for installing a Bastion Shield addon on a weapon turret in the Outpost Shipyard Customize tab.
        /// </summary>
        public static bool SendShipyardTurretAddonInstall(Item? turret, TurretAddonTier tier)
        {
            if (turret == null || turret.Removed || tier == TurretAddonTier.None) { return false; }
            return SendOrApplyControl(
                turret,
                ShieldControlOp.TurretAddonShipyardInstall,
                (float)tier,
                isContinuousDrag: false,
                isDragEnd: false,
                targetItemId: turret.ID);
        }

        /// <summary>
        /// Convenience helper for removing a Bastion Shield addon from a weapon turret in the Outpost Shipyard Customize tab.
        /// </summary>
        public static bool SendShipyardTurretAddonRemove(Item? turret)
        {
            if (turret == null || turret.Removed) { return false; }
            return SendOrApplyControl(
                turret,
                ShieldControlOp.TurretAddonShipyardRemove,
                0f,
                isContinuousDrag: false,
                isDragEnd: false,
                targetItemId: turret.ID);
        }

        /// <summary>
        /// Convenience helper for detaching a Bastion Shield addon via wrench (EVA or interior periscope/loader).
        /// </summary>
        public static bool SendTurretAddonDetach(Item? interactAnchor, Item? turret)
        {
            if (interactAnchor == null || interactAnchor.Removed || turret == null || turret.Removed) { return false; }
            return SendOrApplyControl(
                interactAnchor,
                ShieldControlOp.TurretAddonDetach,
                0f,
                isContinuousDrag: false,
                isDragEnd: false,
                targetItemId: turret.ID);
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
            if (!_midRoundSyncHookRegistered)
            {
                try
                {
                    var hooks = AegisServices.SimpleHooks;
                    if (hooks != null)
                    {
                        hooks.RegisterHook<PluginMidRoundSyncReceiveCompletedDelegate>(HandleMidRoundSyncCompleted);
                        _midRoundSyncHookRegistered = true;
                    }
                }
                catch (Exception ex)
                {
                    AegisShieldsMod.LogWarning($"ShieldClientNet failed to register MidRoundSync hook: {ex.Message}");
                }
            }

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

        private void HandleMidRoundSyncCompleted()
        {
            if (!_initialized || !IsMultiplayerClient) { return; }

            // Mid-round entity streaming just completed: reset sync flag and request a fresh full snapshot
            // so late-joiners immediately receive every shield's state, retrofit limits, dome OwnerTeam, and lockouts.
            _requestedInitialSync = false;
            _wasMidRoundSyncing = false;
            TrySendInitialSyncRequest();
        }

        private void TrySendInitialSyncRequest()
        {
            try
            {
                var gc = GameMain.Client;
                var net = AegisServices.GameNetwork;
                if (gc == null || gc.ClientPeer == null || !gc.GameStarted || gc.MidRoundSyncing || net == null)
                {
                    return;
                }

                net.Send(AegisNetHeader.RequestSync, new AegisRequestSyncPacket { Version = ProtocolVersion });
                _requestedInitialSync = true;
            }
            catch
            {
                // Retry on next tick
            }
        }
#endif

        private void HandleClientTick(float deltaTime)
        {
            if (IsMultiplayerClient)
            {
                TickClientLockouts(deltaTime);

#if CLIENT
                if (!_receiversRegistered || !_midRoundSyncHookRegistered)
                {
                    RegisterNetworkReceivers();
                }

                var gc = GameMain.Client;
                if (gc == null || gc.ClientPeer == null || !gc.GameStarted)
                {
                    _requestedInitialSync = false;
                    _wasMidRoundSyncing = false;
                    _pendingUnmatchedStates.Clear();
                    StopAllLoopingChannels(immediate: true);
                    return;
                }

                bool midRoundSyncing = gc.MidRoundSyncing;
                if (midRoundSyncing)
                {
                    _wasMidRoundSyncing = true;
                    _requestedInitialSync = false;
                }
                else if (_wasMidRoundSyncing)
                {
                    // Fallback edge detector in case SimpleHooks delegate did not fire
                    _wasMidRoundSyncing = false;
                    _requestedInitialSync = false;
                }

                // Request a full snapshot once native round/mid-round entity streaming is complete
                if (!_requestedInitialSync && !midRoundSyncing)
                {
                    TrySendInitialSyncRequest();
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
            else
            {
                if (_requestedInitialSync || _pendingUnmatchedStates.Count > 0 || _clientLockouts.Count > 0)
                {
                    _requestedInitialSync = false;
                    _wasMidRoundSyncing = false;
                    _pendingUnmatchedStates.Clear();
                    _clientLockouts.Clear();
                }
            }

            // Unified audio transitions & spatial ambient hums run identically in Singleplayer, Listen-Server Host, and MP Client
            ObserveClientAudioTransitions();
            UpdateAmbientLoopChannels(deltaTime);
        }

        internal void TickClientLockouts(float deltaTime)
        {
            if (!float.IsFinite(deltaTime) || deltaTime <= 0f || _clientLockouts.Count == 0) { return; }

            _lockoutTickKeysScratch.Clear();
            foreach (ushort key in _clientLockouts.Keys)
            {
                _lockoutTickKeysScratch.Add(key);
            }

            for (int i = 0; i < _lockoutTickKeysScratch.Count; i++)
            {
                ushort itemId = _lockoutTickKeysScratch[i];
                var (lockout, empLockout) = _clientLockouts[itemId];
                float nextLockout = lockout > 0f ? Math.Max(0f, lockout - deltaTime) : 0f;
                float nextEmp = empLockout > 0f ? Math.Max(0f, empLockout - deltaTime) : 0f;

                var state = ShieldStateStore.FindByItemId(itemId);
                if (state != null)
                {
                    // Keep state.LockoutTimer / EmpLockoutTimer >= 0.01f while server flag is still active
                    // so HUD status badges do not flicker back to Online before server confirms recovery.
                    if (state.LockoutTimer > 0f)
                    {
                        state.LockoutTimer = Math.Max(0.01f, nextLockout);
                    }
                    if (state.EmpLockoutTimer > 0f)
                    {
                        state.EmpLockoutTimer = Math.Max(0.01f, nextEmp);
                    }
                }

                if (nextLockout <= 0f && nextEmp <= 0f)
                {
                    _clientLockouts.Remove(itemId);
                }
                else
                {
                    _clientLockouts[itemId] = (nextLockout, nextEmp);
                }
            }
        }

        private void SetClientLockout(ushort itemId, float lockoutSec, float empLockoutSec)
        {
            if (itemId == 0) { return; }
            float safeLock = float.IsFinite(lockoutSec) ? Math.Max(0f, lockoutSec) : 0f;
            float safeEmp = float.IsFinite(empLockoutSec) ? Math.Max(0f, empLockoutSec) : 0f;
            if (safeLock <= 0f && safeEmp <= 0f)
            {
                _clientLockouts.Remove(itemId);
            }
            else
            {
                _clientLockouts[itemId] = (safeLock, safeEmp);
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
            bool anyTurretAddonChanged = false;
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (item == null || item.Removed) { continue; }

                    // Resolve deferred MP state batches for weapon turrets that streamed in after the packet arrived
                    if (_pendingUnmatchedStates.TryGetValue(item.ID, out var pendingTurret) &&
                        item.GetComponent<Turret>() != null)
                    {
                        _pendingUnmatchedStates.Remove(item.ID);
                        if (now <= pendingTurret.ExpireTime)
                        {
                            TurretAddonTier syncedTier = AegisShieldStateRecord.DecodeTurretAddon(pendingTurret.Record.Flags);
                            TurretAddonTier prevTier = ShieldStateStore.GetTurretAddonTier(item);
                            if (syncedTier == TurretAddonTier.None)
                            {
                                if (prevTier != TurretAddonTier.None)
                                {
                                    ShieldStateStore.SetTurretAddonTier(item, TurretAddonTier.None);
                                    _clientLockouts.Remove(item.ID);
                                    anyTurretAddonChanged = true;
                                }
                                continue;
                            }

                            var addonState = ShieldStateStore.SetTurretAddonTier(item, syncedTier, resetHpToFull: false);
                            if (prevTier != syncedTier)
                            {
                                anyTurretAddonChanged = true;
                            }
                            if (addonState != null &&
                                float.IsFinite(pendingTurret.Record.Hp) &&
                                float.IsFinite(pendingTurret.Record.MaxHp) &&
                                pendingTurret.Record.MaxHp > 0f)
                            {
                                ApplyStateRecord(addonState, in pendingTurret.Record, now);
                            }
                        }
                        continue;
                    }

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

            if (anyTurretAddonChanged)
            {
                TurretShieldShipyardPatch.NotifyTurretAddonChanged();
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

        internal void ApplyStateRecord(ShieldRuntimeState state, in AegisShieldStateRecord rec, double now)
        {
            bool isDome = state.ShieldDef.Category == ShieldCategory.DeployableDome;
            float facingDeg = isDome ? state.FacingAngleDeg : (rec.AngleQuant / 255f) * 360f;
            float phaseCharge = (rec.PhaseQuant / 255f) * Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
            float livePowerKw = ShieldRuntimeState.DequantizePowerKw(rec.PowerKwQuant);
            float linkedCapPct = AegisShieldStateRecord.DecodeCapacitorPct(rec.CapPctQuant);
            float rechargeRatePct = ShieldRuntimeState.DequantizeRechargePct(rec.RechargePctQuant);

            state.ApplySyncedState(rec.Hp, rec.MaxHp, rec.Flags, facingDeg, phaseCharge, livePowerKw, linkedCapPct, rechargeRatePct);

            // Apply exact server-synced collapse & EMP lockout countdown timers (smoothly ticked client-side between batches)
            bool empFlag = (rec.Flags & (1 << 6)) != 0;
            bool collapsedFlag = (rec.Flags & (1 << 7)) != 0;
            float syncedLockout = collapsedFlag
                ? (rec.LockoutTenths > 0 ? AegisShieldStateRecord.DecodeLockoutTenths(rec.LockoutTenths) : Math.Max(state.LockoutTimer, 0.1f))
                : 0f;
            float syncedEmpLockout = empFlag
                ? (rec.EmpLockoutTenths > 0 ? AegisShieldStateRecord.DecodeLockoutTenths(rec.EmpLockoutTenths) : Math.Max(state.EmpLockoutTimer, 0.1f))
                : 0f;
            state.ApplySyncedLockoutTimers(syncedLockout, syncedEmpLockout);
            SetClientLockout(rec.ItemId, syncedLockout, syncedEmpLockout);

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
                _clientDomeOwnerTeams[rec.ItemId] = PersonalShieldManager.ResolveDomeOwnerTeam(state);
            }
            state.LastSyncTime = now;

            Character? prevOwner = state.OwnerCharacter;
            Character? newOwner = state.Item?.ParentInventory?.Owner is Character owner && !owner.Removed ? owner : null;
            if (state.AppliedPressureBoost && prevOwner != null && !ReferenceEquals(prevOwner, newOwner))
            {
                ClearUnequippedClientPressureBoost(prevOwner, state);
            }
            state.OwnerCharacter = newOwner;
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
                bool anyTurretAddonChanged = false;

                for (int i = 0; i < safeCount; i++)
                {
                    AegisShieldStateRecord rec = entries[i];
                    TurretAddonTier syncedTier = AegisShieldStateRecord.DecodeTurretAddon(rec.Flags);

                    var state = ShieldStateStore.FindByItemId(rec.ItemId);
                    Item? liveItem = state?.Item;
                    if (liveItem == null || liveItem.Removed)
                    {
                        liveItem = Entity.FindEntityByID(rec.ItemId) as Item;
                    }

                    // Turret-mounted Bastion Shield addon sync (equip / tier change / explicit detach clear record)
                    if (liveItem != null && !liveItem.Removed && liveItem.GetComponent<Turret>() != null)
                    {
                        TurretAddonTier prevTier = ShieldStateStore.GetTurretAddonTier(liveItem);
                        if (syncedTier == TurretAddonTier.None)
                        {
                            _pendingUnmatchedStates.Remove(rec.ItemId);
                            if (prevTier != TurretAddonTier.None)
                            {
                                ShieldStateStore.SetTurretAddonTier(liveItem, TurretAddonTier.None);
                                _clientLockouts.Remove(rec.ItemId);
                                anyTurretAddonChanged = true;
                            }
                            continue;
                        }

                        if (prevTier != syncedTier || state == null)
                        {
                            state = ShieldStateStore.SetTurretAddonTier(liveItem, syncedTier, resetHpToFull: false);
                            if (prevTier != syncedTier)
                            {
                                anyTurretAddonChanged = true;
                            }
                        }
                    }

                    if (!float.IsFinite(rec.Hp) || !float.IsFinite(rec.MaxHp) || rec.MaxHp <= 0f)
                    {
                        // Still allow a pending detach/attach record for a not-yet-streamed turret item to be buffered only if valid HP or attach
                        continue;
                    }

                    if (state == null &&
                        liveItem != null &&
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

                if (anyTurretAddonChanged)
                {
                    TurretShieldShipyardPatch.NotifyTurretAddonChanged();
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

        private void HandleLocalAudioCue(ShieldAudioCueEventArgs args)
        {
            // Consumes authoritative SP/Host cues from Shared managers and client-predicted cues
            // (e.g. BucklerDeploy/BucklerRetract from ShieldWorldRenderer). Per-(itemId, eventName)
            // cooldown automatically deduplicates any same-tick overlap with ObserveClientAudioTransitions.
            PlayShieldSound(args.EventName, args.WorldPos, args.VolumeScale, args.FreqOverride, args.ItemId);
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
            PlayShieldSound(soundEvent, args.HitWorldPos, volScale, freqOverride: null, itemId: args.ItemId);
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

            PlayShieldSound(args.IsEmp ? "EmpDisrupt" : "Collapse", args.WorldPos, 1.0f, freqOverride: null, itemId: args.ItemId);
            if (args.IsEmp)
            {
                PlayShieldSound("Collapse", args.WorldPos, 0.85f, freqOverride: 0.88f, itemId: args.ItemId);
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

            PlayShieldSound("KineticDischarge", args.WorldPos, Math.Clamp(0.8f + args.Intensity * 0.25f, 0.7f, 1.1f), freqOverride: null, itemId: args.ItemId);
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
                PlayShieldSound("EnergyBladeSlash", soundPos, isOverloadOrDisrupt ? 1.05f : 0.92f, freqOverride: null, itemId: args.ItemId);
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

                PlayShieldSound("ArcDisruptorFire", args.StartWorld, isOverloadOrDisrupt ? 1.08f : 0.95f, freqOverride: null, itemId: args.ItemId);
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

        // ---- Unified SP & MP Audio Transitions + Spatial Looping Ambient Channels ----

        private static float GetClientAudioVolume()
        {
            var settings = ShieldDefinitions.Settings;
            if (settings == null || !float.IsFinite(settings.ShieldAudioVolume)) { return 1.0f; }
            return Math.Clamp(settings.ShieldAudioVolume, 0f, 1.5f);
        }

        private static bool GetClientEnableAmbientHum()
        {
            var settings = ShieldDefinitions.Settings;
            return settings == null || settings.EnableAmbientHum;
        }

        private void ObserveClientAudioTransitions()
        {
            var all = ShieldStateStore.AllTrackedStates;
            if (all.Count == 0)
            {
                if (_observedAudio.Count > 0) { _observedAudio.Clear(); }
                return;
            }

            bool isMpClient = IsMultiplayerClient;
            _liveObservedIdsScratch.Clear();

            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item == null || st.Item.Removed || st.ShieldDef == null) { continue; }

                // On MP clients wait until at least one authoritative state batch has arrived for this item
                if (isMpClient && st.LastSyncTime <= 0.0) { continue; }

                ushort id = st.Item.ID;
                _liveObservedIdsScratch.Add(id);

                bool breachBurst = st.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal &&
                    (st.ActiveSealedBreachCount > 0 ||
                     st.LivePowerDemandKw >= st.ShieldDef.IdlePowerConsumptionKw + 250f);

                var current = new ObservedAudioState
                {
                    IsEnabled = st.IsEnabled,
                    Hp = st.CurrentHp,
                    MaxHp = st.MaxHp,
                    IsAimProjecting = st.IsAimProjecting,
                    SealedBreaches = st.ActiveSealedBreachCount,
                    BreachSealBurstActive = breachBurst
                };

                if (!_observedAudio.TryGetValue(id, out var prev))
                {
                    // Initial observation: seed silently to avoid round-start / late-join sound spam
                    _observedAudio[id] = current;
                    continue;
                }

                _observedAudio[id] = current;
                Vector2 pos = ResolveAudioPosition(st);

                if (prev.IsEnabled != current.IsEnabled)
                {
                    PlayShieldSound("ActivateToggle", pos, 0.7f, freqOverride: null, itemId: id);
                }
                else if (prev.MaxHp > 1f &&
                         prev.Hp < prev.MaxHp * 0.96f &&
                         current.Hp >= current.MaxHp * 0.995f &&
                         IsLocalPlayerRelevant(st))
                {
                    PlayShieldSound("RechargeFull", pos, 0.65f, freqOverride: null, itemId: id);
                }

                if (st.ShieldDef.Category == ShieldCategory.PersonalDirectional &&
                    prev.IsAimProjecting != current.IsAimProjecting)
                {
                    PlayShieldSound(
                        current.IsAimProjecting ? "BucklerDeploy" : "BucklerRetract",
                        pos,
                        1.0f,
                        freqOverride: null,
                        itemId: id);
                }

                if (st.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal &&
                    (current.SealedBreaches > prev.SealedBreaches ||
                     (!prev.BreachSealBurstActive && current.BreachSealBurstActive)))
                {
                    PlayShieldSound("BreachSealClamp", pos, 1.0f, freqOverride: null, itemId: id);
                }
            }

            if (_observedAudio.Count > _liveObservedIdsScratch.Count)
            {
                _staleObservedKeysScratch.Clear();
                foreach (ushort key in _observedAudio.Keys)
                {
                    if (!_liveObservedIdsScratch.Contains(key))
                    {
                        _staleObservedKeysScratch.Add(key);
                    }
                }
                for (int i = 0; i < _staleObservedKeysScratch.Count; i++)
                {
                    ushort staleId = _staleObservedKeysScratch[i];
                    _observedAudio.Remove(staleId);
                    _lowAlarmLatchedItems.Remove(staleId);
                }
            }
        }

        private static Vector2 ResolveAudioPosition(ShieldRuntimeState state)
        {
            if (state.OwnerCharacter != null && !state.OwnerCharacter.Removed)
            {
                return state.OwnerCharacter.WorldPosition;
            }
            if (state.Item?.ParentInventory?.Owner is Entity owner && !owner.Removed)
            {
                return owner.WorldPosition;
            }
            return state.Item != null ? state.Item.WorldPosition : Vector2.Zero;
        }

        private void UpdateAmbientLoopChannels(float deltaTime)
        {
            if (!float.IsFinite(deltaTime) || deltaTime <= 0f) { return; }

            _ambientUpdateAccum += deltaTime;
            if (_ambientUpdateAccum < AmbientUpdateIntervalSec) { return; }
            _ambientUpdateAccum = 0f;

            try
            {
                float audioVol = GetClientAudioVolume();
                if (GameMain.SoundManager == null ||
                    GameMain.GameSession == null ||
                    !GetClientEnableAmbientHum() ||
                    audioVol <= 0.001f)
                {
                    if (_activeLoops.Count > 0)
                    {
                        StopAllLoopingChannels(immediate: false);
                    }
                    return;
                }

                Vector3 listener3 = GameMain.SoundManager.ListenerPosition;
                Vector2 listenerPos = new Vector2(listener3.X, listener3.Y);
                Character? controlled = Character.Controlled;

                _ambientCandidatesScratch.Clear();
                var all = ShieldStateStore.AllTrackedStates;

                for (int i = 0; i < all.Count; i++)
                {
                    var st = all[i];
                    if (st?.Item == null || st.Item.Removed || st.ShieldDef == null) { continue; }

                    ushort id = st.Item.ID;
                    if (!st.IsOperational)
                    {
                        _lowAlarmLatchedItems.Remove(id);
                        continue;
                    }

                    Vector2 pos = ResolveAudioPosition(st);
                    if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y)) { continue; }

                    float distSq = Vector2.DistanceSquared(listenerPos, pos);
                    var cat = st.ShieldDef.Category;

                    if (cat == ShieldCategory.Submarine360 ||
                        cat == ShieldCategory.SubmarinePhaseEmp ||
                        cat == ShieldCategory.SubmarineDirectional)
                    {
                        TryAddAmbientCandidate(id, "SubActiveHum", pos, distSq,
                            SubHumSubtleScale * (st.OverchargeMode ? 1.18f : (st.FocusMode ? 0.92f : 1.0f)),
                            st.OverchargeMode ? 1.08f : 1.0f);

                        // Subtle LowShieldAlarm with hysteresis when operational submarine shield drops below 25% HP
                        float normHp = st.NormalizedCharge;
                        bool alarmActive = _lowAlarmLatchedItems.Contains(id)
                            ? (normHp > 0f && normHp < LowAlarmExitThreshold)
                            : (normHp > 0f && normHp < LowAlarmEnterThreshold);
                        if (alarmActive)
                        {
                            _lowAlarmLatchedItems.Add(id);
                            bool onSameSub = controlled != null && !controlled.Removed &&
                                controlled.Submarine != null && ReferenceEquals(st.Item.Submarine, controlled.Submarine);
                            if (onSameSub || distSq <= 1200f * 1200f)
                            {
                                TryAddAmbientCandidate(id, "LowShieldAlarm", pos, distSq, LowAlarmSubtleScale, 1.0f);
                            }
                        }
                        else
                        {
                            _lowAlarmLatchedItems.Remove(id);
                        }
                    }
                    else if (cat == ShieldCategory.SubmarineBreachSeal)
                    {
                        bool sealing = st.ActiveSealedBreachCount > 0 ||
                            st.LivePowerDemandKw >= st.ShieldDef.IdlePowerConsumptionKw + 250f;
                        if (sealing)
                        {
                            TryAddAmbientCandidate(id, "SubActiveHum", pos, distSq, SubHumSubtleScale * 0.85f, 1.12f);
                        }
                    }
                    else if (cat == ShieldCategory.DeployableDome && st.Item.ParentInventory == null)
                    {
                        TryAddAmbientCandidate(id, "PersonalDomeHum", pos, distSq, DomeHumSubtleScale, 1.0f);
                    }
                    else if (cat == ShieldCategory.Personal360 &&
                             st.OwnerCharacter != null && !st.OwnerCharacter.Removed && !st.OwnerCharacter.IsDead)
                    {
                        TryAddAmbientCandidate(id, "PersonalDomeHum", pos, distSq, Personal360HumSubtleScale, 1.05f);
                    }
                }

                // Cap simultaneous ambient loops to closest emitters
                if (_ambientCandidatesScratch.Count > MaxAmbientLoopChannels)
                {
                    _ambientCandidatesScratch.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
                    _ambientCandidatesScratch.RemoveRange(
                        MaxAmbientLoopChannels,
                        _ambientCandidatesScratch.Count - MaxAmbientLoopChannels);
                }

                _ambientDesiredKeysScratch.Clear();
                for (int i = 0; i < _ambientCandidatesScratch.Count; i++)
                {
                    var cand = _ambientCandidatesScratch[i];
                    _ambientDesiredKeysScratch.Add(cand.Key);
                    EnsureOrUpdateLoopChannel(in cand, audioVol);
                }

                if (_activeLoops.Count > 0)
                {
                    _ambientStaleKeysScratch.Clear();
                    foreach (var key in _activeLoops.Keys)
                    {
                        if (!_ambientDesiredKeysScratch.Contains(key))
                        {
                            _ambientStaleKeysScratch.Add(key);
                        }
                    }
                    for (int i = 0; i < _ambientStaleKeysScratch.Count; i++)
                    {
                        var staleKey = _ambientStaleKeysScratch[i];
                        if (_activeLoops.Remove(staleKey, out var ch))
                        {
                            FadeOrDisposeChannel(ch, immediate: false);
                        }
                    }
                }
            }
            catch
            {
                // Ambient audio must never interrupt gameplay or rendering
            }
        }

        private void TryAddAmbientCandidate(
            ushort itemId,
            string eventName,
            Vector2 worldPos,
            float distSq,
            float volumeScale,
            float freqMult)
        {
            if (!ShieldDefinitions.TryGetSound(eventName, out var def)) { return; }
            float maxRange = Math.Max(200f, def.Range) * 1.15f;
            if (distSq > maxRange * maxRange) { return; }

            _ambientCandidatesScratch.Add(new AmbientLoopCandidate
            {
                Key = new SoundCooldownKey(itemId, eventName),
                WorldPos = worldPos,
                VolumeScale = volumeScale,
                FreqMult = freqMult,
                DistSq = distSq
            });
        }

        private void EnsureOrUpdateLoopChannel(in AmbientLoopCandidate cand, float audioVol)
        {
            if (!ShieldDefinitions.TryGetSound(cand.Key.EventName, out var soundDef)) { return; }

            float gain = Math.Clamp(soundDef.Gain * cand.VolumeScale * audioVol, 0.01f, 1.0f);
            float range = Math.Max(200f, soundDef.Range);

            if (_activeLoops.TryGetValue(cand.Key, out var existing))
            {
                if (existing != null && existing.IsPlaying && !existing.FadingOutAndDisposing)
                {
                    existing.Position = new Vector3(cand.WorldPos.X, cand.WorldPos.Y, 0f);
                    existing.Gain = gain;
                    existing.Far = range;
                    existing.Near = range * 0.4f;
                    existing.FrequencyMultiplier = cand.FreqMult;
                    return;
                }

                _activeLoops.Remove(cand.Key);
                FadeOrDisposeChannel(existing, immediate: true);
            }

            Sound? sound = LoadSoundForDefinition(soundDef);
            if (sound == null || sound.Disposed) { return; }

            SoundChannel? ch = SoundPlayer.PlaySound(sound, cand.WorldPos, gain, range, cand.FreqMult);
            if (ch != null)
            {
                ch.Looping = true;
                _activeLoops[cand.Key] = ch;
            }
        }

        private void StopAllLoopingChannels(bool immediate)
        {
            if (_activeLoops.Count == 0) { return; }
            foreach (var ch in _activeLoops.Values)
            {
                FadeOrDisposeChannel(ch, immediate);
            }
            _activeLoops.Clear();
        }

        private static void FadeOrDisposeChannel(SoundChannel? ch, bool immediate)
        {
            if (ch == null) { return; }
            try
            {
                if (immediate)
                {
                    ch.Dispose();
                }
                else if (!ch.FadingOutAndDisposing)
                {
                    ch.FadeOutAndDispose();
                }
            }
            catch
            {
                // Ignore OpenAL teardown errors on shutdown/unload
            }
        }

        private Sound? LoadSoundForDefinition(ShieldSoundDefinition soundDef)
        {
            bool dlcActive = ShieldDefinitions.IsHomeAndHarborActive();
            string[] primaryPaths = soundDef.GetActivePaths(dlcActive);
            Sound? sound = PickAndLoadSound(primaryPaths);

            // Graceful fallback to guaranteed vanilla paths if DLC audio path was unavailable
            if (sound == null && dlcActive && soundDef.VanillaPaths.Length > 0 && !ReferenceEquals(primaryPaths, soundDef.VanillaPaths))
            {
                sound = PickAndLoadSound(soundDef.VanillaPaths);
            }
            return sound;
        }

        // ---- Audio Playback Helper (Vanilla + Optional Home & Harbor DLC Fallback) ----

        public void PlayShieldSound(
            string eventName,
            Vector2 worldPos,
            float volumeScale = 1.0f,
            float? freqOverride = null,
            ushort itemId = 0)
        {
            try
            {
                if (GameMain.SoundManager == null || string.IsNullOrEmpty(eventName)) { return; }

                float masterVol = GetClientAudioVolume();
                if (masterVol <= 0.001f) { return; }

                if (!ShieldDefinitions.TryGetSound(eventName, out var soundDef)) { return; }

                // Per-(itemId, eventName) cooldown prevents rapid-fire clipping on one emitter without muting distinct emitters
                double now = Timing.TotalTime;
                double minInterval = eventName.StartsWith("Hit", StringComparison.OrdinalIgnoreCase)
                    ? 0.045
                    : (string.Equals(eventName, "RechargeFull", StringComparison.OrdinalIgnoreCase) ? 0.25 : 0.08);

                var cooldownKey = new SoundCooldownKey(itemId, eventName);
                if (_lastSoundPlayTime.TryGetValue(cooldownKey, out double lastPlay) &&
                    now >= lastPlay &&
                    now - lastPlay < minInterval)
                {
                    return;
                }

                // Global one-shot polyphony cap (high-priority Collapse / EmpDisrupt / KineticDischarge bypass cap)
                while (_recentOneShotTimes.Count > 0 && now - _recentOneShotTimes.Peek() >= PolyphonyWindowSec)
                {
                    _recentOneShotTimes.Dequeue();
                }
                bool isCriticalCue =
                    string.Equals(eventName, "Collapse", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(eventName, "EmpDisrupt", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(eventName, "KineticDischarge", StringComparison.OrdinalIgnoreCase);
                if (!isCriticalCue && _recentOneShotTimes.Count >= MaxSimultaneousOneShots)
                {
                    return;
                }

                if (_lastSoundPlayTime.Count >= MaxCooldownCacheEntries && !_lastSoundPlayTime.ContainsKey(cooldownKey))
                {
                    _lastSoundPlayTime.Clear();
                }
                _lastSoundPlayTime[cooldownKey] = now;
                _recentOneShotTimes.Enqueue(now);

                Sound? sound = LoadSoundForDefinition(soundDef);
                if (sound == null || sound.Disposed) { return; }

                float gain = Math.Clamp(soundDef.Gain * volumeScale * masterVol, 0.02f, 1.5f);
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

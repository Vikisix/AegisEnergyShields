using System;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Payload emitted when any personal, deployable dome, or submarine energy shield absorbs an impact.
    /// Consumed by Client rendering/audio (singleplayer) and Server networking (multiplayer broadcast).
    /// </summary>
    public struct ShieldHitEventArgs
    {
        public ushort ItemId;
        public Vector2 HitWorldPos;
        public float DamageAbsorbed;
        public float Intensity;
        public bool IsEmp;
        public bool Broke;
        public bool IsSubmarine;
        public bool IsDome;
        public float ImpactAngleDeg;
        public Color ShieldColor;
    }

    /// <summary>
    /// Payload emitted when a shield collapses (HP reaches 0) or suffers EMP disruption collapse.
    /// </summary>
    public struct ShieldBreakEventArgs
    {
        public ushort ItemId;
        public Vector2 WorldPos;
        public bool IsEmp;
        public bool IsSubmarine;
        public bool IsDome;
        public Color ShieldColor;
    }

    /// <summary>
    /// Payload emitted when the Vanguard Phase Harness triggers a Kinetic/EMP Discharge wave
    /// or a directional shield performs a Kinetic Repulse Bash.
    /// </summary>
    public struct ShieldDischargeEventArgs
    {
        public ushort ItemId;
        public Vector2 WorldPos;
        public float RadiusPx;
        public float Intensity;
        public Color ShieldColor;
    }

    /// <summary>
    /// Payload emitted when a cybernetic weapon prosthetic triggers authoritative VFX
    /// (Hardlight Energy Blade powered slash or Anti-Alien Arc Disruptor primary + chain-arc bolts).
    /// </summary>
    public readonly struct CyberWeaponVfxEventArgs
    {
        public ushort ItemId { get; }
        public byte Flags { get; }
        public Vector2 StartWorld { get; }
        public Vector2 EndWorld { get; }
        public byte ChainCount { get; }
        public Vector2 Chain1World { get; }
        public Vector2 Chain2World { get; }
        public Color ArcColor { get; }

        public CyberWeaponVfxEventArgs(
            ushort itemId,
            byte flags,
            Vector2 startWorld,
            Vector2 endWorld,
            byte chainCount,
            Vector2 chain1World,
            Vector2 chain2World,
            Color arcColor)
        {
            ItemId = itemId;
            Flags = flags;
            StartWorld = startWorld;
            EndWorld = endWorld;
            ChainCount = chainCount;
            Chain1World = chain1World;
            Chain2World = chain2World;
            ArcColor = arcColor;
        }
    }

    /// <summary>
    /// Payload emitted for discrete gameplay audio cues (toggle on/off, full recharge chime,
    /// Buckler/Bulwark aim deploy &amp; retract, breach-seal clamp) from authoritative Shared managers.
    /// </summary>
    public readonly struct ShieldAudioCueEventArgs
    {
        public ushort ItemId { get; }
        public string EventName { get; }
        public Vector2 WorldPos { get; }
        public float VolumeScale { get; }
        public float? FreqOverride { get; }
        public bool IsSubmarine { get; }

        public ShieldAudioCueEventArgs(
            ushort itemId,
            string eventName,
            Vector2 worldPos,
            float volumeScale = 1.0f,
            float? freqOverride = null,
            bool isSubmarine = false)
        {
            ItemId = itemId;
            EventName = eventName ?? string.Empty;
            WorldPos = worldPos;
            VolumeScale = volumeScale;
            FreqOverride = freqOverride;
            IsSubmarine = isSubmarine;
        }
    }

    /// <summary>
    /// Shared event bus linking core shield managers, Client rendering/HUD, and Server networking
    /// inside <c>AegisEnergyShieldsClient.dll</c> and <c>AegisEnergyShieldsServer.dll</c>.
    /// All events are raised safely and cleared on <c>Stop()</c>.
    /// </summary>
    public static class ShieldEventHub
    {
        private static readonly object EventLock = new object();
        private const double ErrorLogCooldownSec = 5.0;

        private static Action<float>? _onServerTick;
        private static volatile Action<float>[] _onServerTickCache = Array.Empty<Action<float>>();
        private static double _onServerTickErrTime = -999.0;
        private static int _onServerTickErrSuppressed;

        private static Action<float>? _onClientTick;
        private static volatile Action<float>[] _onClientTickCache = Array.Empty<Action<float>>();
        private static double _onClientTickErrTime = -999.0;
        private static int _onClientTickErrSuppressed;

        private static Action<ShieldHitEventArgs>? _onShieldHitVfx;
        private static volatile Action<ShieldHitEventArgs>[] _onShieldHitVfxCache = Array.Empty<Action<ShieldHitEventArgs>>();
        private static double _onShieldHitVfxErrTime = -999.0;
        private static int _onShieldHitVfxErrSuppressed;

        private static Action<ShieldBreakEventArgs>? _onShieldBreakVfx;
        private static volatile Action<ShieldBreakEventArgs>[] _onShieldBreakVfxCache = Array.Empty<Action<ShieldBreakEventArgs>>();
        private static double _onShieldBreakVfxErrTime = -999.0;
        private static int _onShieldBreakVfxErrSuppressed;

        private static Action<ShieldDischargeEventArgs>? _onShieldDischargeVfx;
        private static volatile Action<ShieldDischargeEventArgs>[] _onShieldDischargeVfxCache = Array.Empty<Action<ShieldDischargeEventArgs>>();
        private static double _onShieldDischargeVfxErrTime = -999.0;
        private static int _onShieldDischargeVfxErrSuppressed;

        private static Action<CyberWeaponVfxEventArgs>? _onCyberWeaponVfx;
        private static volatile Action<CyberWeaponVfxEventArgs>[] _onCyberWeaponVfxCache = Array.Empty<Action<CyberWeaponVfxEventArgs>>();
        private static double _onCyberWeaponVfxErrTime = -999.0;
        private static int _onCyberWeaponVfxErrSuppressed;

        private static Action<ShieldAudioCueEventArgs>? _onShieldAudioCue;
        private static volatile Action<ShieldAudioCueEventArgs>[] _onShieldAudioCueCache = Array.Empty<Action<ShieldAudioCueEventArgs>>();
        private static double _onShieldAudioCueErrTime = -999.0;
        private static int _onShieldAudioCueErrSuppressed;

        private static Action<ShieldRuntimeState>? _onShieldStateChanged;
        private static volatile Action<ShieldRuntimeState>[] _onShieldStateChangedCache = Array.Empty<Action<ShieldRuntimeState>>();
        private static double _onShieldStateChangedErrTime = -999.0;
        private static int _onShieldStateChangedErrSuppressed;

        private static Action<ushort>? _onTurretAddonDetached;
        private static volatile Action<ushort>[] _onTurretAddonDetachedCache = Array.Empty<Action<ushort>>();
        private static double _onTurretAddonDetachedErrTime = -999.0;
        private static int _onTurretAddonDetachedErrSuppressed;

        private static Action? _onRoundStarted;
        private static volatile Action[] _onRoundStartedCache = Array.Empty<Action>();
        private static double _onRoundStartedErrTime = -999.0;
        private static int _onRoundStartedErrSuppressed;

        private static Action? _onRoundEnded;
        private static volatile Action[] _onRoundEndedCache = Array.Empty<Action>();
        private static double _onRoundEndedErrTime = -999.0;
        private static int _onRoundEndedErrSuppressed;

        /// <summary>Fired each GameSession tick when running authoritatively (Singleplayer or Server).</summary>
        public static event Action<float>? OnServerTick
        {
            add { if (value != null) { lock (EventLock) { _onServerTickCache = CombineAndSnapshot(ref _onServerTick, value); } } }
            remove { if (value != null) { lock (EventLock) { _onServerTickCache = RemoveAndSnapshot(ref _onServerTick, value); } } }
        }

        /// <summary>Fired each GameSession tick on clients (including Singleplayer) for local decay/animation timers.</summary>
        public static event Action<float>? OnClientTick
        {
            add { if (value != null) { lock (EventLock) { _onClientTickCache = CombineAndSnapshot(ref _onClientTick, value); } } }
            remove { if (value != null) { lock (EventLock) { _onClientTickCache = RemoveAndSnapshot(ref _onClientTick, value); } } }
        }

        /// <summary>Fired when a shield absorbs damage (authoritative side; client also raises when receiving net VFX).</summary>
        public static event Action<ShieldHitEventArgs>? OnShieldHitVfx
        {
            add { if (value != null) { lock (EventLock) { _onShieldHitVfxCache = CombineAndSnapshot(ref _onShieldHitVfx, value); } } }
            remove { if (value != null) { lock (EventLock) { _onShieldHitVfxCache = RemoveAndSnapshot(ref _onShieldHitVfx, value); } } }
        }

        /// <summary>Fired when a shield collapses or is EMP-shattered.</summary>
        public static event Action<ShieldBreakEventArgs>? OnShieldBreakVfx
        {
            add { if (value != null) { lock (EventLock) { _onShieldBreakVfxCache = CombineAndSnapshot(ref _onShieldBreakVfx, value); } } }
            remove { if (value != null) { lock (EventLock) { _onShieldBreakVfxCache = RemoveAndSnapshot(ref _onShieldBreakVfx, value); } } }
        }

        /// <summary>Fired on Vanguard Phase Discharge or directional Kinetic Bash bursts.</summary>
        public static event Action<ShieldDischargeEventArgs>? OnShieldDischargeVfx
        {
            add { if (value != null) { lock (EventLock) { _onShieldDischargeVfxCache = CombineAndSnapshot(ref _onShieldDischargeVfx, value); } } }
            remove { if (value != null) { lock (EventLock) { _onShieldDischargeVfxCache = RemoveAndSnapshot(ref _onShieldDischargeVfx, value); } } }
        }

        /// <summary>Fired when the Hardlight Energy Blade slashes or the Arc Disruptor fires.</summary>
        public static event Action<CyberWeaponVfxEventArgs>? OnCyberWeaponVfx
        {
            add { if (value != null) { lock (EventLock) { _onCyberWeaponVfxCache = CombineAndSnapshot(ref _onCyberWeaponVfx, value); } } }
            remove { if (value != null) { lock (EventLock) { _onCyberWeaponVfxCache = RemoveAndSnapshot(ref _onCyberWeaponVfx, value); } } }
        }

        /// <summary>Fired for discrete shield audio cues (toggle, full recharge, Buckler deploy/retract, breach-seal clamp).</summary>
        public static event Action<ShieldAudioCueEventArgs>? OnShieldAudioCue
        {
            add { if (value != null) { lock (EventLock) { _onShieldAudioCueCache = CombineAndSnapshot(ref _onShieldAudioCue, value); } } }
            remove { if (value != null) { lock (EventLock) { _onShieldAudioCueCache = RemoveAndSnapshot(ref _onShieldAudioCue, value); } } }
        }

        /// <summary>Fired when a tracked shield's networked runtime state changes materially.</summary>
        public static event Action<ShieldRuntimeState>? OnShieldStateChanged
        {
            add { if (value != null) { lock (EventLock) { _onShieldStateChangedCache = CombineAndSnapshot(ref _onShieldStateChanged, value); } } }
            remove { if (value != null) { lock (EventLock) { _onShieldStateChangedCache = RemoveAndSnapshot(ref _onShieldStateChanged, value); } } }
        }

        /// <summary>Fired when a Bastion Turret Shield Add-on is detached or removed from an existing weapon turret.</summary>
        public static event Action<ushort>? OnTurretAddonDetached
        {
            add { if (value != null) { lock (EventLock) { _onTurretAddonDetachedCache = CombineAndSnapshot(ref _onTurretAddonDetached, value); } } }
            remove { if (value != null) { lock (EventLock) { _onTurretAddonDetachedCache = RemoveAndSnapshot(ref _onTurretAddonDetached, value); } } }
        }

        /// <summary>Fired after a round starts.</summary>
        public static event Action? OnRoundStarted
        {
            add { if (value != null) { lock (EventLock) { _onRoundStartedCache = CombineAndSnapshot(ref _onRoundStarted, value); } } }
            remove { if (value != null) { lock (EventLock) { _onRoundStartedCache = RemoveAndSnapshot(ref _onRoundStarted, value); } } }
        }

        /// <summary>Fired when a round ends.</summary>
        public static event Action? OnRoundEnded
        {
            add { if (value != null) { lock (EventLock) { _onRoundEndedCache = CombineAndSnapshot(ref _onRoundEnded, value); } } }
            remove { if (value != null) { lock (EventLock) { _onRoundEndedCache = RemoveAndSnapshot(ref _onRoundEnded, value); } } }
        }

        internal static T[] CombineAndSnapshot<T>(ref T? multicast, T handler) where T : Delegate
        {
            multicast = (T?)Delegate.Combine(multicast, handler);
            return BuildSnapshot(multicast);
        }

        internal static T[] RemoveAndSnapshot<T>(ref T? multicast, T handler) where T : Delegate
        {
            multicast = (T?)Delegate.Remove(multicast, handler);
            return BuildSnapshot(multicast);
        }

        internal static T[] BuildSnapshot<T>(T? multicast) where T : Delegate
        {
            if (multicast == null) { return Array.Empty<T>(); }
            Delegate[] raw = multicast.GetInvocationList();
            var arr = new T[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                arr[i] = (T)raw[i];
            }
            return arr;
        }

        internal static void LogThrottledHandlerError(
            string context,
            Exception ex,
            ref double lastErrorTime,
            ref int suppressedCount)
        {
            double now = Timing.TotalTime;
            bool isFirst = lastErrorTime < 0.0;
            bool allowLog = isFirst || now < lastErrorTime || (now - lastErrorTime) >= ErrorLogCooldownSec;
            if (!allowLog)
            {
                suppressedCount++;
                return;
            }

            int skipped = suppressedCount;
            suppressedCount = 0;
            lastErrorTime = now;

            string suffix = skipped > 0 ? $" (+{skipped} suppressed)" : string.Empty;
            if (isFirst)
            {
                AegisShieldsMod.LogError($"{context} handler error{suffix}: {ex}");
            }
            else
            {
                AegisShieldsMod.LogError($"{context} handler error{suffix}: {ex.Message}");
            }
        }

        private static void Dispatch<T>(
            Action<T>[] handlers,
            T arg,
            string eventName,
            ref double lastErrTime,
            ref int suppressedCount)
        {
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](arg); }
                catch (Exception ex) { LogThrottledHandlerError(eventName, ex, ref lastErrTime, ref suppressedCount); }
            }
        }

        private static void Dispatch(
            Action[] handlers,
            string eventName,
            ref double lastErrTime,
            ref int suppressedCount)
        {
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](); }
                catch (Exception ex) { LogThrottledHandlerError(eventName, ex, ref lastErrTime, ref suppressedCount); }
            }
        }

        public static void RaiseServerTick(float deltaTime) =>
            Dispatch(_onServerTickCache, deltaTime, nameof(OnServerTick), ref _onServerTickErrTime, ref _onServerTickErrSuppressed);

        public static void RaiseClientTick(float deltaTime) =>
            Dispatch(_onClientTickCache, deltaTime, nameof(OnClientTick), ref _onClientTickErrTime, ref _onClientTickErrSuppressed);

        public static void RaiseShieldHitVfx(ShieldHitEventArgs args) =>
            Dispatch(_onShieldHitVfxCache, args, nameof(OnShieldHitVfx), ref _onShieldHitVfxErrTime, ref _onShieldHitVfxErrSuppressed);

        public static void RaiseShieldBreakVfx(ShieldBreakEventArgs args) =>
            Dispatch(_onShieldBreakVfxCache, args, nameof(OnShieldBreakVfx), ref _onShieldBreakVfxErrTime, ref _onShieldBreakVfxErrSuppressed);

        public static void RaiseShieldDischargeVfx(ShieldDischargeEventArgs args) =>
            Dispatch(_onShieldDischargeVfxCache, args, nameof(OnShieldDischargeVfx), ref _onShieldDischargeVfxErrTime, ref _onShieldDischargeVfxErrSuppressed);

        public static void RaiseCyberWeaponVfx(in CyberWeaponVfxEventArgs args) =>
            Dispatch(_onCyberWeaponVfxCache, args, nameof(OnCyberWeaponVfx), ref _onCyberWeaponVfxErrTime, ref _onCyberWeaponVfxErrSuppressed);

        public static void RaiseShieldAudioCue(in ShieldAudioCueEventArgs args) =>
            Dispatch(_onShieldAudioCueCache, args, nameof(OnShieldAudioCue), ref _onShieldAudioCueErrTime, ref _onShieldAudioCueErrSuppressed);

        public static void RaiseShieldStateChanged(ShieldRuntimeState state) =>
            Dispatch(_onShieldStateChangedCache, state, nameof(OnShieldStateChanged), ref _onShieldStateChangedErrTime, ref _onShieldStateChangedErrSuppressed);

        public static void RaiseTurretAddonDetached(ushort itemId)
        {
            if (itemId == 0) { return; }
            Dispatch(_onTurretAddonDetachedCache, itemId, nameof(OnTurretAddonDetached), ref _onTurretAddonDetachedErrTime, ref _onTurretAddonDetachedErrSuppressed);
        }

        public static void RaiseRoundStarted() =>
            Dispatch(_onRoundStartedCache, nameof(OnRoundStarted), ref _onRoundStartedErrTime, ref _onRoundStartedErrSuppressed);

        public static void RaiseRoundEnded() =>
            Dispatch(_onRoundEndedCache, nameof(OnRoundEnded), ref _onRoundEndedErrTime, ref _onRoundEndedErrSuppressed);

        /// <summary>
        /// Isolates all <see cref="ShieldEventHub"/> subscribers for the duration of a test scope
        /// so in-game <c>aegis_selftest</c> runs never leak synthetic ticks or VFX to live subscribers.
        /// </summary>
        internal readonly struct IsolatedTestScope : IDisposable
        {
            private readonly bool _active;
            private readonly Action<float>? _serverTick;
            private readonly Action<float>[] _serverTickCache;
            private readonly Action<float>? _clientTick;
            private readonly Action<float>[] _clientTickCache;
            private readonly Action<ShieldHitEventArgs>? _hitVfx;
            private readonly Action<ShieldHitEventArgs>[] _hitVfxCache;
            private readonly Action<ShieldBreakEventArgs>? _breakVfx;
            private readonly Action<ShieldBreakEventArgs>[] _breakVfxCache;
            private readonly Action<ShieldDischargeEventArgs>? _dischargeVfx;
            private readonly Action<ShieldDischargeEventArgs>[] _dischargeVfxCache;
            private readonly Action<CyberWeaponVfxEventArgs>? _cyberVfx;
            private readonly Action<CyberWeaponVfxEventArgs>[] _cyberVfxCache;
            private readonly Action<ShieldAudioCueEventArgs>? _audioCue;
            private readonly Action<ShieldAudioCueEventArgs>[] _audioCueCache;
            private readonly Action<ShieldRuntimeState>? _stateChanged;
            private readonly Action<ShieldRuntimeState>[] _stateChangedCache;
            private readonly Action<ushort>? _turretAddonDetached;
            private readonly Action<ushort>[] _turretAddonDetachedCache;
            private readonly Action? _roundStarted;
            private readonly Action[] _roundStartedCache;
            private readonly Action? _roundEnded;
            private readonly Action[] _roundEndedCache;

            internal IsolatedTestScope(bool active)
            {
                _active = active;
                lock (EventLock)
                {
                    _serverTick = _onServerTick;
                    _serverTickCache = _onServerTickCache;
                    _clientTick = _onClientTick;
                    _clientTickCache = _onClientTickCache;
                    _hitVfx = _onShieldHitVfx;
                    _hitVfxCache = _onShieldHitVfxCache;
                    _breakVfx = _onShieldBreakVfx;
                    _breakVfxCache = _onShieldBreakVfxCache;
                    _dischargeVfx = _onShieldDischargeVfx;
                    _dischargeVfxCache = _onShieldDischargeVfxCache;
                    _cyberVfx = _onCyberWeaponVfx;
                    _cyberVfxCache = _onCyberWeaponVfxCache;
                    _audioCue = _onShieldAudioCue;
                    _audioCueCache = _onShieldAudioCueCache;
                    _stateChanged = _onShieldStateChanged;
                    _stateChangedCache = _onShieldStateChangedCache;
                    _turretAddonDetached = _onTurretAddonDetached;
                    _turretAddonDetachedCache = _onTurretAddonDetachedCache;
                    _roundStarted = _onRoundStarted;
                    _roundStartedCache = _onRoundStartedCache;
                    _roundEnded = _onRoundEnded;
                    _roundEndedCache = _onRoundEndedCache;

                    ClearAllSubscribersLocked();
                }
            }

            public void Dispose()
            {
                if (!_active) { return; }
                lock (EventLock)
                {
                    _onServerTick = _serverTick;
                    _onServerTickCache = _serverTickCache;
                    _onClientTick = _clientTick;
                    _onClientTickCache = _clientTickCache;
                    _onShieldHitVfx = _hitVfx;
                    _onShieldHitVfxCache = _hitVfxCache;
                    _onShieldBreakVfx = _breakVfx;
                    _onShieldBreakVfxCache = _breakVfxCache;
                    _onShieldDischargeVfx = _dischargeVfx;
                    _onShieldDischargeVfxCache = _dischargeVfxCache;
                    _onCyberWeaponVfx = _cyberVfx;
                    _onCyberWeaponVfxCache = _cyberVfxCache;
                    _onShieldAudioCue = _audioCue;
                    _onShieldAudioCueCache = _audioCueCache;
                    _onShieldStateChanged = _stateChanged;
                    _onShieldStateChangedCache = _stateChangedCache;
                    _onTurretAddonDetached = _turretAddonDetached;
                    _onTurretAddonDetachedCache = _turretAddonDetachedCache;
                    _onRoundStarted = _roundStarted;
                    _onRoundStartedCache = _roundStartedCache;
                    _onRoundEnded = _roundEnded;
                    _onRoundEndedCache = _roundEndedCache;
                    ResetErrorThrottlesLocked();
                }
            }
        }

        internal static IsolatedTestScope BeginIsolatedTestScope() => new IsolatedTestScope(true);

        public static void ClearAllSubscribers()
        {
            lock (EventLock)
            {
                ClearAllSubscribersLocked();
            }
        }

        private static void ClearAllSubscribersLocked()
        {
            _onServerTick = null;
            _onServerTickCache = Array.Empty<Action<float>>();
            _onClientTick = null;
            _onClientTickCache = Array.Empty<Action<float>>();
            _onShieldHitVfx = null;
            _onShieldHitVfxCache = Array.Empty<Action<ShieldHitEventArgs>>();
            _onShieldBreakVfx = null;
            _onShieldBreakVfxCache = Array.Empty<Action<ShieldBreakEventArgs>>();
            _onShieldDischargeVfx = null;
            _onShieldDischargeVfxCache = Array.Empty<Action<ShieldDischargeEventArgs>>();
            _onCyberWeaponVfx = null;
            _onCyberWeaponVfxCache = Array.Empty<Action<CyberWeaponVfxEventArgs>>();
            _onShieldAudioCue = null;
            _onShieldAudioCueCache = Array.Empty<Action<ShieldAudioCueEventArgs>>();
            _onShieldStateChanged = null;
            _onShieldStateChangedCache = Array.Empty<Action<ShieldRuntimeState>>();
            _onTurretAddonDetached = null;
            _onTurretAddonDetachedCache = Array.Empty<Action<ushort>>();
            _onRoundStarted = null;
            _onRoundStartedCache = Array.Empty<Action>();
            _onRoundEnded = null;
            _onRoundEndedCache = Array.Empty<Action>();
            ResetErrorThrottlesLocked();
        }

        private static void ResetErrorThrottlesLocked()
        {
            _onServerTickErrTime = -999.0;
            _onServerTickErrSuppressed = 0;
            _onClientTickErrTime = -999.0;
            _onClientTickErrSuppressed = 0;
            _onShieldHitVfxErrTime = -999.0;
            _onShieldHitVfxErrSuppressed = 0;
            _onShieldBreakVfxErrTime = -999.0;
            _onShieldBreakVfxErrSuppressed = 0;
            _onShieldDischargeVfxErrTime = -999.0;
            _onShieldDischargeVfxErrSuppressed = 0;
            _onCyberWeaponVfxErrTime = -999.0;
            _onCyberWeaponVfxErrSuppressed = 0;
            _onShieldAudioCueErrTime = -999.0;
            _onShieldAudioCueErrSuppressed = 0;
            _onShieldStateChangedErrTime = -999.0;
            _onShieldStateChangedErrSuppressed = 0;
            _onTurretAddonDetachedErrTime = -999.0;
            _onTurretAddonDetachedErrSuppressed = 0;
            _onRoundStartedErrTime = -999.0;
            _onRoundStartedErrSuppressed = 0;
            _onRoundEndedErrTime = -999.0;
            _onRoundEndedErrSuppressed = 0;
        }
    }
}

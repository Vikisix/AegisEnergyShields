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
    /// Shared event bus linking core shield managers, Client rendering/HUD, and Server networking
    /// inside <c>AegisEnergyShieldsClient.dll</c> and <c>AegisEnergyShieldsServer.dll</c>.
    /// All events are raised safely and cleared on <c>Stop()</c>.
    /// </summary>
    public static class ShieldEventHub
    {
        private static readonly object EventLock = new object();

        private static Action<float>? _onServerTick;
        private static Action<float>[] _onServerTickCache = Array.Empty<Action<float>>();

        private static Action<float>? _onClientTick;
        private static Action<float>[] _onClientTickCache = Array.Empty<Action<float>>();

        private static Action<ShieldHitEventArgs>? _onShieldHitVfx;
        private static Action<ShieldHitEventArgs>[] _onShieldHitVfxCache = Array.Empty<Action<ShieldHitEventArgs>>();

        private static Action<ShieldBreakEventArgs>? _onShieldBreakVfx;
        private static Action<ShieldBreakEventArgs>[] _onShieldBreakVfxCache = Array.Empty<Action<ShieldBreakEventArgs>>();

        private static Action<ShieldDischargeEventArgs>? _onShieldDischargeVfx;
        private static Action<ShieldDischargeEventArgs>[] _onShieldDischargeVfxCache = Array.Empty<Action<ShieldDischargeEventArgs>>();

        private static Action<CyberWeaponVfxEventArgs>? _onCyberWeaponVfx;
        private static Action<CyberWeaponVfxEventArgs>[] _onCyberWeaponVfxCache = Array.Empty<Action<CyberWeaponVfxEventArgs>>();

        private static Action<ShieldRuntimeState>? _onShieldStateChanged;
        private static Action<ShieldRuntimeState>[] _onShieldStateChangedCache = Array.Empty<Action<ShieldRuntimeState>>();

        private static Action? _onRoundStarted;
        private static Action[] _onRoundStartedCache = Array.Empty<Action>();

        private static Action? _onRoundEnded;
        private static Action[] _onRoundEndedCache = Array.Empty<Action>();

        /// <summary>Fired each GameSession tick when running authoritatively (Singleplayer or Server).</summary>
        public static event Action<float>? OnServerTick
        {
            add { Subscribe(ref _onServerTick, ref _onServerTickCache, value); }
            remove { Unsubscribe(ref _onServerTick, ref _onServerTickCache, value); }
        }

        /// <summary>Fired each GameSession tick on clients (including Singleplayer) for local decay/animation timers.</summary>
        public static event Action<float>? OnClientTick
        {
            add { Subscribe(ref _onClientTick, ref _onClientTickCache, value); }
            remove { Unsubscribe(ref _onClientTick, ref _onClientTickCache, value); }
        }

        /// <summary>Fired when a shield absorbs damage (authoritative side; client also raises when receiving net VFX).</summary>
        public static event Action<ShieldHitEventArgs>? OnShieldHitVfx
        {
            add { Subscribe(ref _onShieldHitVfx, ref _onShieldHitVfxCache, value); }
            remove { Unsubscribe(ref _onShieldHitVfx, ref _onShieldHitVfxCache, value); }
        }

        /// <summary>Fired when a shield collapses or is EMP-shattered.</summary>
        public static event Action<ShieldBreakEventArgs>? OnShieldBreakVfx
        {
            add { Subscribe(ref _onShieldBreakVfx, ref _onShieldBreakVfxCache, value); }
            remove { Unsubscribe(ref _onShieldBreakVfx, ref _onShieldBreakVfxCache, value); }
        }

        /// <summary>Fired on Vanguard Phase Discharge or directional Kinetic Bash bursts.</summary>
        public static event Action<ShieldDischargeEventArgs>? OnShieldDischargeVfx
        {
            add { Subscribe(ref _onShieldDischargeVfx, ref _onShieldDischargeVfxCache, value); }
            remove { Unsubscribe(ref _onShieldDischargeVfx, ref _onShieldDischargeVfxCache, value); }
        }

        /// <summary>Fired when the Hardlight Energy Blade slashes or the Arc Disruptor fires.</summary>
        public static event Action<CyberWeaponVfxEventArgs>? OnCyberWeaponVfx
        {
            add { Subscribe(ref _onCyberWeaponVfx, ref _onCyberWeaponVfxCache, value); }
            remove { Unsubscribe(ref _onCyberWeaponVfx, ref _onCyberWeaponVfxCache, value); }
        }

        /// <summary>Fired when a tracked shield's networked runtime state changes materially.</summary>
        public static event Action<ShieldRuntimeState>? OnShieldStateChanged
        {
            add { Subscribe(ref _onShieldStateChanged, ref _onShieldStateChangedCache, value); }
            remove { Unsubscribe(ref _onShieldStateChanged, ref _onShieldStateChangedCache, value); }
        }

        /// <summary>Fired after a round starts.</summary>
        public static event Action? OnRoundStarted
        {
            add { Subscribe(ref _onRoundStarted, ref _onRoundStartedCache, value); }
            remove { Unsubscribe(ref _onRoundStarted, ref _onRoundStartedCache, value); }
        }

        /// <summary>Fired when a round ends.</summary>
        public static event Action? OnRoundEnded
        {
            add { Subscribe(ref _onRoundEnded, ref _onRoundEndedCache, value); }
            remove { Unsubscribe(ref _onRoundEnded, ref _onRoundEndedCache, value); }
        }

        private static void Subscribe<T>(ref T? multicast, ref T[] cache, T? handler) where T : Delegate
        {
            if (handler == null) { return; }
            lock (EventLock)
            {
                multicast = (T?)Delegate.Combine(multicast, handler);
                cache = BuildSnapshot(multicast);
            }
        }

        private static void Unsubscribe<T>(ref T? multicast, ref T[] cache, T? handler) where T : Delegate
        {
            if (handler == null) { return; }
            lock (EventLock)
            {
                multicast = (T?)Delegate.Remove(multicast, handler);
                cache = BuildSnapshot(multicast);
            }
        }

        private static T[] BuildSnapshot<T>(T? multicast) where T : Delegate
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

        public static void RaiseServerTick(float deltaTime)
        {
            var handlers = _onServerTickCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](deltaTime); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnServerTick handler error: {ex.Message}"); }
            }
        }

        public static void RaiseClientTick(float deltaTime)
        {
            var handlers = _onClientTickCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](deltaTime); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnClientTick handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldHitVfx(ShieldHitEventArgs args)
        {
            var handlers = _onShieldHitVfxCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldHitVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldBreakVfx(ShieldBreakEventArgs args)
        {
            var handlers = _onShieldBreakVfxCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldBreakVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldDischargeVfx(ShieldDischargeEventArgs args)
        {
            var handlers = _onShieldDischargeVfxCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldDischargeVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseCyberWeaponVfx(in CyberWeaponVfxEventArgs args)
        {
            var handlers = _onCyberWeaponVfxCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnCyberWeaponVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldStateChanged(ShieldRuntimeState state)
        {
            var handlers = _onShieldStateChangedCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](state); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldStateChanged handler error: {ex.Message}"); }
            }
        }

        public static void RaiseRoundStarted()
        {
            var handlers = _onRoundStartedCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnRoundStarted handler error: {ex.Message}"); }
            }
        }

        public static void RaiseRoundEnded()
        {
            var handlers = _onRoundEndedCache;
            for (int i = 0; i < handlers.Length; i++)
            {
                try { handlers[i](); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnRoundEnded handler error: {ex.Message}"); }
            }
        }

        public static void ClearAllSubscribers()
        {
            lock (EventLock)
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
                _onShieldStateChanged = null;
                _onShieldStateChangedCache = Array.Empty<Action<ShieldRuntimeState>>();
                _onRoundStarted = null;
                _onRoundStartedCache = Array.Empty<Action>();
                _onRoundEnded = null;
                _onRoundEndedCache = Array.Empty<Action>();
            }
        }
    }
}

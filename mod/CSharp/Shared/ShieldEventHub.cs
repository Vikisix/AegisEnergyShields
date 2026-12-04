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
    /// Cross-assembly event bus linking <c>AegisShieldsShared</c>, <c>AegisShieldsClient</c>,
    /// and <c>AegisShieldsServer</c>. All events are raised safely and cleared on <c>Stop()</c>.
    /// </summary>
    public static class ShieldEventHub
    {
        /// <summary>Fired each GameSession tick when running authoritatively (Singleplayer or Server).</summary>
        public static event Action<float>? OnServerTick;

        /// <summary>Fired each GameSession tick on clients (including Singleplayer) for local decay/animation timers.</summary>
        public static event Action<float>? OnClientTick;

        /// <summary>Fired when a shield absorbs damage (authoritative side; client also raises when receiving net VFX).</summary>
        public static event Action<ShieldHitEventArgs>? OnShieldHitVfx;

        /// <summary>Fired when a shield collapses or is EMP-shattered.</summary>
        public static event Action<ShieldBreakEventArgs>? OnShieldBreakVfx;

        /// <summary>Fired on Vanguard Phase Discharge or directional Kinetic Bash bursts.</summary>
        public static event Action<ShieldDischargeEventArgs>? OnShieldDischargeVfx;

        /// <summary>Fired when a tracked shield's networked runtime state changes materially.</summary>
        public static event Action<ShieldRuntimeState>? OnShieldStateChanged;

        /// <summary>Fired after a round starts.</summary>
        public static event Action? OnRoundStarted;

        /// <summary>Fired when a round ends.</summary>
        public static event Action? OnRoundEnded;

        public static void RaiseServerTick(float deltaTime)
        {
            var handlers = OnServerTick;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<float>)d)(deltaTime); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnServerTick handler error: {ex.Message}"); }
            }
        }

        public static void RaiseClientTick(float deltaTime)
        {
            var handlers = OnClientTick;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<float>)d)(deltaTime); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnClientTick handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldHitVfx(ShieldHitEventArgs args)
        {
            var handlers = OnShieldHitVfx;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<ShieldHitEventArgs>)d)(args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldHitVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldBreakVfx(ShieldBreakEventArgs args)
        {
            var handlers = OnShieldBreakVfx;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<ShieldBreakEventArgs>)d)(args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldBreakVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldDischargeVfx(ShieldDischargeEventArgs args)
        {
            var handlers = OnShieldDischargeVfx;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<ShieldDischargeEventArgs>)d)(args); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldDischargeVfx handler error: {ex.Message}"); }
            }
        }

        public static void RaiseShieldStateChanged(ShieldRuntimeState state)
        {
            var handlers = OnShieldStateChanged;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action<ShieldRuntimeState>)d)(state); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnShieldStateChanged handler error: {ex.Message}"); }
            }
        }

        public static void RaiseRoundStarted()
        {
            var handlers = OnRoundStarted;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action)d)(); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnRoundStarted handler error: {ex.Message}"); }
            }
        }

        public static void RaiseRoundEnded()
        {
            var handlers = OnRoundEnded;
            if (handlers == null) { return; }
            foreach (Delegate d in handlers.GetInvocationList())
            {
                try { ((Action)d)(); }
                catch (Exception ex) { AegisShieldsMod.LogError($"OnRoundEnded handler error: {ex.Message}"); }
            }
        }

        public static void ClearAllSubscribers()
        {
            OnServerTick = null;
            OnClientTick = null;
            OnShieldHitVfx = null;
            OnShieldBreakVfx = null;
            OnShieldDischargeVfx = null;
            OnShieldStateChanged = null;
            OnRoundStarted = null;
            OnRoundEnded = null;
        }
    }
}

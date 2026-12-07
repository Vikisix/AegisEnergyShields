using System;
using HarmonyLib;

namespace AegisEnergyShields.Server
{
    /// <summary>
    /// Server-side bootstrapper invoked by the unified native <see cref="AegisShieldsMod"/>
    /// (<c>IBarotraumaPlugin</c>) inside <c>AegisEnergyShieldsServer.dll</c>.
    /// Manages authoritative multiplayer shield state synchronization, rate-limited hit-flash
    /// packets, break/discharge broadcasts, and full snapshots for connecting clients.
    /// </summary>
    internal static class AegisServerMod
    {
        public static Harmony? HarmonyInstance { get; private set; }
        public static ShieldServerNet? Net { get; private set; }

        private static bool _initialized;

        internal static void Init(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            HarmonyInstance = harmony;

            ShieldDefinitions.EnsureLoaded();

            Net = new ShieldServerNet();
            Net.Initialize(harmony);

            AegisShieldsMod.LogInfo("Server systems initialized (AegisEnergyShieldsServer).");
        }

        internal static void OnContentLoaded()
        {
            if (!_initialized) { return; }
            Net?.OnLoadCompleted();
        }

        internal static void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

            try
            {
                Net?.Stop();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldServerNet.Stop() failed: {ex.Message}");
            }
            Net = null;

            // Harmony instance is owned and unpatched centrally by AegisShieldsMod / IHarmonyProvider.
            HarmonyInstance = null;

            AegisShieldsMod.LogInfo("Server systems stopped cleanly.");
        }
    }
}

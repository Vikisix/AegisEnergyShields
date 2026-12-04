using System;
using Barotrauma.LuaCs;
using HarmonyLib;

namespace AegisEnergyShields.Server
{
    /// <summary>
    /// Server-side LuaCsForBarotrauma v1.0.121 entry point (<c>AegisShieldsServer</c> assembly).
    /// Manages authoritative multiplayer shield state delta broadcasting, rate-limited hit-flash
    /// packets, reliable break/discharge broadcasts, and full snapshots for connecting clients.
    /// Not loaded in Singleplayer (where <c>AegisShieldsShared</c> + <c>AegisShieldsClient</c> run directly).
    /// </summary>
    public class AegisServerMod : IAssemblyPlugin
    {
        public const string HarmonyId = "aegis.energy.shields.server";

        public static AegisServerMod? Instance { get; private set; }
        public static Harmony? HarmonyInstance { get; private set; }
        public static ShieldServerNet? Net { get; private set; }

        private bool _stopped;

        public void PreInitPatching()
        {
            Instance = this;
            _stopped = false;
            HarmonyInstance = new Harmony(HarmonyId);
        }

        public void Initialize()
        {
            Instance = this;
            _stopped = false;
            if (HarmonyInstance == null)
            {
                HarmonyInstance = new Harmony(HarmonyId);
            }

            ShieldDefinitions.EnsureLoaded();

            Net = new ShieldServerNet();
            Net.Initialize(HarmonyInstance);

            AegisShieldsMod.LogInfo("Server assembly initialized (AegisShieldsServer).");
        }

        public void OnLoadCompleted()
        {
            Net?.OnLoadCompleted();
        }

        public void Dispose()
        {
            Stop();
        }

        public void Stop()
        {
            if (_stopped) { return; }
            _stopped = true;
            try
            {
                Net?.Stop();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"ShieldServerNet.Stop() failed: {ex.Message}");
            }
            Net = null;

            try
            {
                HarmonyInstance?.UnpatchSelf();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Server Harmony.UnpatchSelf() failed: {ex.Message}");
            }
            HarmonyInstance = null;
            Instance = null;

            AegisShieldsMod.LogInfo("Server assembly stopped and unpatched cleanly.");
        }
    }
}

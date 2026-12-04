using System;
using Barotrauma.LuaCs;
using HarmonyLib;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-side LuaCsForBarotrauma v1.0.121 entry point (<c>AegisShieldsClient</c> assembly).
    /// Runs in both Singleplayer (<c>GameMain.NetworkMember == null</c>) and Multiplayer Client
    /// (<c>GameMain.NetworkMember.IsClient == true</c>).
    /// Consumes <see cref="ShieldEventHub.OnClientTick"/> driven by <see cref="AegisShieldsMod"/>
    /// (zero extra <c>GameSession.Update</c> patches, zero double-ticking, zero duplicate VFX).
    /// </summary>
    public class AegisClientMod : IAssemblyPlugin
    {
        public const string HarmonyId = "aegis.energy.shields.client";

        public static AegisClientMod? Instance { get; private set; }
        public static Harmony? HarmonyInstance { get; private set; }
        public static ShieldClientNet? Net { get; private set; }
        public static ShieldWorldRenderer? Renderer { get; private set; }
        public static ShieldSonarOverlay? SonarOverlay { get; private set; }
        public static ShieldInterfaceHud? InterfaceHud { get; private set; }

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

            Renderer = new ShieldWorldRenderer();
            Renderer.Initialize(HarmonyInstance);

            SonarOverlay = new ShieldSonarOverlay();
            SonarOverlay.Initialize(HarmonyInstance);

            InterfaceHud = new ShieldInterfaceHud();
            InterfaceHud.Initialize(HarmonyInstance);

            Net = new ShieldClientNet();
            Net.Initialize();

            string mode = GameMain.NetworkMember == null ? "Singleplayer" : "Multiplayer Client";
            AegisShieldsMod.LogInfo($"Client assembly initialized (AegisShieldsClient, {mode}).");
        }

        public void OnLoadCompleted()
        {
            Renderer?.OnLoadCompleted();
            SonarOverlay?.OnLoadCompleted();
            InterfaceHud?.OnLoadCompleted();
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
            try { Net?.Stop(); }
            catch (Exception ex) { AegisShieldsMod.LogError($"ShieldClientNet.Stop() failed: {ex.Message}"); }
            Net = null;

            try { InterfaceHud?.Stop(); }
            catch (Exception ex) { AegisShieldsMod.LogError($"ShieldInterfaceHud.Stop() failed: {ex.Message}"); }
            InterfaceHud = null;

            try { SonarOverlay?.Stop(); }
            catch (Exception ex) { AegisShieldsMod.LogError($"ShieldSonarOverlay.Stop() failed: {ex.Message}"); }
            SonarOverlay = null;

            try { Renderer?.Stop(); }
            catch (Exception ex) { AegisShieldsMod.LogError($"ShieldWorldRenderer.Stop() failed: {ex.Message}"); }
            Renderer = null;

            try
            {
                HarmonyInstance?.UnpatchSelf();
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogError($"Client Harmony.UnpatchSelf() failed: {ex.Message}");
            }
            HarmonyInstance = null;
            Instance = null;

            AegisShieldsMod.LogInfo("Client assembly stopped and unpatched cleanly.");
        }
    }
}

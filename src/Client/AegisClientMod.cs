using System;
using HarmonyLib;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-side bootstrapper invoked by the unified native <see cref="AegisShieldsMod"/>
    /// (<c>IBarotraumaPlugin</c>) inside <c>AegisEnergyShieldsClient.dll</c>.
    /// Runs in both Singleplayer (<c>GameMain.NetworkMember == null</c>) and Multiplayer Client
    /// (<c>GameMain.NetworkMember.IsClient == true</c>).
    /// Shares the plugin's single <see cref="Barotrauma.Plugins.IHarmonyProvider"/> instance
    /// and consumes <see cref="ShieldEventHub.OnClientTick"/> (zero double-ticking, zero duplicate VFX).
    /// </summary>
    internal static class AegisClientMod
    {
        public static Harmony? HarmonyInstance { get; private set; }
        public static ShieldClientNet? Net { get; private set; }
        public static ShieldWorldRenderer? Renderer { get; private set; }
        public static ShieldSonarOverlay? SonarOverlay { get; private set; }
        public static ShieldInterfaceHud? InterfaceHud { get; private set; }

        private static bool _initialized;

        internal static void Init(Harmony harmony)
        {
            if (_initialized) { return; }
            _initialized = true;
            HarmonyInstance = harmony;

            ShieldDefinitions.EnsureLoaded();

            Renderer = new ShieldWorldRenderer();
            Renderer.Initialize(harmony);

            SonarOverlay = new ShieldSonarOverlay();
            SonarOverlay.Initialize(harmony);

            InterfaceHud = new ShieldInterfaceHud();
            InterfaceHud.Initialize(harmony);

            BlueprintShopTooltipPatch.Register(harmony);

            Net = new ShieldClientNet();
            Net.Initialize();

            AegisShieldsMod.LogInfo("Client systems initialized (AegisEnergyShieldsClient).");
        }

        internal static void OnContentLoaded()
        {
            if (!_initialized) { return; }
            Renderer?.OnLoadCompleted();
            SonarOverlay?.OnLoadCompleted();
            InterfaceHud?.OnLoadCompleted();
            Net?.OnLoadCompleted();
        }

        internal static void Stop()
        {
            ShieldInterfaceHud.ClearScratchLists();
            ClientShieldDrawUtils.ResetLogThrottle();

            if (!_initialized) { return; }
            _initialized = false;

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

            // Harmony instance is owned and unpatched centrally by AegisShieldsMod / IHarmonyProvider.
            HarmonyInstance = null;

            AegisShieldsMod.LogInfo("Client systems stopped cleanly.");
        }
    }
}

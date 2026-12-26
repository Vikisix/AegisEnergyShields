using System;
using System.Runtime.CompilerServices;
using Barotrauma.Plugins;

namespace AegisEnergyShields
{
    /// <summary>
    /// Centralized accessor for Barotrauma v1.15+ native <see cref="PluginServiceProvider"/> services.
    /// Must ONLY be initialized inside <see cref="IBarotraumaPlugin.Init"/> (never in constructors or
    /// static initializers, as <see cref="PluginServiceProvider.GetService{TService}"/> resolves the
    /// calling assembly against <c>PluginLoader.loadedPlugins</c>).
    /// </summary>
    internal static class AegisServices
    {
        public static IHarmonyProvider? HarmonyProvider { get; private set; }
        public static IGameNetwork? GameNetwork { get; private set; }
        public static ISettingsService? Settings { get; private set; }
        public static IDebugConsole? DebugConsole { get; private set; }
        public static IContentPackageRetrievalService? ContentPackages { get; private set; }
        public static ISimpleHookService? SimpleHooks { get; private set; }

        public static bool IsInitialized { get; private set; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Init()
        {
            if (IsInitialized) { return; }

            HarmonyProvider = TryGetService<IHarmonyProvider>();
            GameNetwork = TryGetService<IGameNetwork>();
            Settings = TryGetService<ISettingsService>();
            DebugConsole = TryGetService<IDebugConsole>();
            ContentPackages = TryGetService<IContentPackageRetrievalService>();
            SimpleHooks = TryGetService<ISimpleHookService>();
            IsInitialized = true;
        }

        public static void Reset()
        {
            // Barotrauma v1.15.34.1+ ImplGameNetwork omits PluginLoader.AddTransientService registration,
            // so we explicitly dispose GameNetwork here to release RegisteredNetworkHooks & opcodes
            // cleanly for PluginUnloadVerifier on mod disable/reload.
            try
            {
                (GameNetwork as IDisposable)?.Dispose();
            }
            catch
            {
                // Ignore teardown errors during shutdown/unload
            }

            try
            {
                (SimpleHooks as IDisposable)?.Dispose();
            }
            catch
            {
                // Ignore teardown errors during shutdown/unload
            }

            HarmonyProvider = null;
            GameNetwork = null;
            Settings = null;
            DebugConsole = null;
            ContentPackages = null;
            SimpleHooks = null;
            IsInitialized = false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static TService? TryGetService<TService>() where TService : class, IPluginService
        {
            try
            {
                return PluginServiceProvider.GetService<TService>();
            }
            catch
            {
                // Expected when invoked in headless unit-test hosts outside Barotrauma's PluginLoader
                return null;
            }
        }
    }
}

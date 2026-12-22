using HarmonyLib;

namespace AegisEnergyShields
{
    /// <summary>
    /// Modular extension interface discovered automatically by <see cref="AegisShieldsMod"/>
    /// inside the Shared assembly so personal shields, submarine shields, and DLC interop
    /// modules initialize and unload cleanly without modifying the entry point.
    /// </summary>
    public interface IAegisSharedModule
    {
        /// <summary>
        /// Called during <see cref="AegisShieldsMod.Init"/> with the mod's dedicated Harmony instance.
        /// Register Harmony patches and subscribe to <see cref="ShieldEventHub"/> events here.
        /// </summary>
        void Initialize(Harmony harmony);

        /// <summary>
        /// Called during <see cref="AegisShieldsMod.OnContentLoaded"/> after all packages and assemblies finish loading.
        /// </summary>
        void OnLoadCompleted();

        /// <summary>
        /// Called during <c>Submarine.Unload()</c> after campaign saves complete so modules can release
        /// per-round entity caches and scratch buffers without waiting for full plugin <see cref="Stop"/>.
        /// </summary>
        void OnWorldUnload() { }

        /// <summary>
        /// Called during <see cref="AegisShieldsMod.Stop"/> before Harmony unpatching.
        /// Unsubscribe events and release static references here.
        /// </summary>
        void Stop();
    }
}

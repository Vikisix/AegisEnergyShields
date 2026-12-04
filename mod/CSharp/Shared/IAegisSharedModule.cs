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
        /// Called during <see cref="AegisShieldsMod.Initialize"/> with the mod's dedicated Harmony instance.
        /// Register Harmony patches and subscribe to <see cref="ShieldEventHub"/> events here.
        /// </summary>
        void Initialize(Harmony harmony);

        /// <summary>
        /// Called during <see cref="AegisShieldsMod.OnLoadCompleted"/> after all packages and assemblies finish loading.
        /// </summary>
        void OnLoadCompleted();

        /// <summary>
        /// Called during <see cref="AegisShieldsMod.Stop"/> before Harmony unpatching.
        /// Unsubscribe events and release static references here.
        /// </summary>
        void Stop();
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma.Plugins;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Root native Barotrauma v1.15+ <see cref="IBarotraumaPlugin"/> entry point for Aegis Energy Shields v2.0.
    /// Compiles into both <c>AegisEnergyShieldsClient.dll</c> (Client + Singleplayer) and
    /// <c>AegisEnergyShieldsServer.dll</c> (Dedicated Server), manages plugin services via
    /// <see cref="AegisServices"/>, discovers all <see cref="IAegisSharedModule"/> implementations,
    /// registers native <see cref="AegisNetHeader"/> packets, native <see cref="ISettingsService"/> settings,
    /// and the <c>aegis_selftest</c> console command.
    /// </summary>
    public sealed class AegisShieldsMod : IBarotraumaPlugin
    {
        public const string HarmonyId = "aegis.energy.shields";

        public static AegisShieldsMod? Instance { get; private set; }
        public static Harmony? HarmonyInstance { get; private set; }
        public static ContentPackage? OwnPackage { get; private set; }

        /// <summary>
        /// True when executing authoritatively (Singleplayer, Listen Server host, or Dedicated Server).
        /// Remote multiplayer clients return false and wait for authoritative state sync.
        /// </summary>
        public static bool IsAuthoritative
        {
            get
            {
                // In headless CoreCLR tests where GameMain has not booted, default to authoritative.
                if (Instance == null) { return true; }
                return GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient;
            }
        }

        // Convenience forwarding events mirroring ShieldEventHub so Client/Server subsystems
        // can subscribe via either AegisShieldsMod.* or ShieldEventHub.*
        public static event Action<float>? OnServerTick
        {
            add => ShieldEventHub.OnServerTick += value;
            remove => ShieldEventHub.OnServerTick -= value;
        }

        public static event Action<ShieldHitEventArgs>? OnShieldHitVfx
        {
            add => ShieldEventHub.OnShieldHitVfx += value;
            remove => ShieldEventHub.OnShieldHitVfx -= value;
        }

        public static event Action<ShieldBreakEventArgs>? OnShieldBreakVfx
        {
            add => ShieldEventHub.OnShieldBreakVfx += value;
            remove => ShieldEventHub.OnShieldBreakVfx -= value;
        }

        public static event Action<ShieldRuntimeState>? OnShieldStateChanged
        {
            add => ShieldEventHub.OnShieldStateChanged += value;
            remove => ShieldEventHub.OnShieldStateChanged -= value;
        }

        private readonly List<IAegisSharedModule> _modules = new List<IAegisSharedModule>();
        private double _lastPruneTime;
        private bool _postFinalizeSettingsRefreshed;
        private bool _commandRegistered;
        private bool _stopped;

        [ThreadStatic]
        private static List<string>? _activePatchMissCollector;

        public IReadOnlyList<IAegisSharedModule> LoadedModules => _modules;

        /// <summary>
        /// Parameterless constructor required by Barotrauma's <c>PluginLoader</c>.
        /// Must stay side-effect free: <see cref="PluginServiceProvider"/> services are acquired in <see cref="Init"/>.
        /// </summary>
        public AegisShieldsMod()
        {
        }

        public void Init()
        {
            _stopped = false;
            _postFinalizeSettingsRefreshed = false;
            Instance = this;

            AegisServices.Init();
            ResolveOwnPackage();

            ShieldDefinitions.RegisterNativeSettings(AegisServices.Settings);
            RegisterDebugCommands();

            try
            {
                AegisServices.GameNetwork?.RegisterNetworkHeaders<AegisNetHeader>();
            }
            catch (Exception ex)
            {
                LogWarning($"RegisterNetworkHeaders<AegisNetHeader> failed: {ex.Message}");
            }

            HarmonyInstance = AegisServices.HarmonyProvider?.GetHarmony() ?? new Harmony(HarmonyId);

            ShieldDefinitions.Load(OwnPackage);

            RegisterLifecyclePatches(HarmonyInstance);
            ShieldStateStore.RegisterPersistencePatches(HarmonyInstance);
            DiscoverAndInitializeModules(HarmonyInstance);

#if CLIENT
            Client.AegisClientMod.Init(HarmonyInstance);
#elif SERVER
            Server.AegisServerMod.Init(HarmonyInstance);
#endif

            LogInfo($"Initialized v2.0.0 native plugin ({_modules.Count} shared module(s), Home & Harbor DLC active: {ShieldDefinitions.IsHomeAndHarborActive()}).");
        }

        public void OnContentLoaded()
        {
            if (_stopped) { return; }

            if (OwnPackage == null)
            {
                ResolveOwnPackage();
            }

            ShieldDefinitions.InvalidateDlcCache();
            ShieldDefinitions.Load(OwnPackage);
            ShieldDefinitions.RefreshSettings(OwnPackage);

            for (int i = 0; i < _modules.Count; i++)
            {
                try
                {
                    _modules[i].OnLoadCompleted();
                }
                catch (Exception ex)
                {
                    LogError($"Module {_modules[i].GetType().Name}.OnLoadCompleted() failed: {ex}");
                }
            }

#if CLIENT
            Client.AegisClientMod.OnContentLoaded();
#elif SERVER
            Server.AegisServerMod.OnContentLoaded();
#endif
        }

        public void Dispose()
        {
            Stop();
        }

        public void Stop()
        {
            if (_stopped) { return; }
            _stopped = true;

#if CLIENT
            try
            {
                Client.AegisClientMod.Stop();
            }
            catch (Exception ex)
            {
                LogError($"AegisClientMod.Stop() failed: {ex}");
            }
#elif SERVER
            try
            {
                Server.AegisServerMod.Stop();
            }
            catch (Exception ex)
            {
                LogError($"AegisServerMod.Stop() failed: {ex}");
            }
#endif

            UnregisterDebugCommands();

            for (int i = _modules.Count - 1; i >= 0; i--)
            {
                try
                {
                    _modules[i].Stop();
                }
                catch (Exception ex)
                {
                    LogError($"Module {_modules[i].GetType().Name}.Stop() failed: {ex}");
                }
            }
            _modules.Clear();

            try
            {
                HarmonyInstance?.UnpatchSelf();
            }
            catch (Exception ex)
            {
                LogError($"Harmony UnpatchSelf failed: {ex}");
            }
            HarmonyInstance = null;

            Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
            SubmarineShieldManager.ClearRuntimeCaches();
            ShieldStateStore.ResetAll();
            ShieldDefinitions.Reset();
            ShieldEventHub.ClearAllSubscribers();
            ShieldControlDispatcher.ClearSubscribers();
            AegisNetPacketCache.PurgePluginTypesFromNetCache();

            OwnPackage = null;
            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }

            LogInfo("Stopped and unpatched cleanly.");
            AegisServices.Reset();
        }

        private void ResolveOwnPackage()
        {
            OwnPackage = AegisServices.ContentPackages?.ContentPackage
                ?? AegisServices.Settings?.ContentPackage
                ?? ShieldDefinitions.FindOwnContentPackage();
        }

        private void DiscoverAndInitializeModules(Harmony harmony)
        {
            _modules.Clear();

            Assembly sharedAsm = typeof(AegisShieldsMod).Assembly;
            Type moduleInterface = typeof(IAegisSharedModule);

            IEnumerable<Type> moduleTypes;
            try
            {
                moduleTypes = sharedAsm
                    .GetTypes()
                    .Where(t => !t.IsAbstract && !t.IsInterface && moduleInterface.IsAssignableFrom(t))
                    .OrderBy(t => t.FullName, StringComparer.Ordinal);
            }
            catch (ReflectionTypeLoadException rtle)
            {
                moduleTypes = rtle.Types
                    .Where(t => t != null && !t.IsAbstract && !t.IsInterface && moduleInterface.IsAssignableFrom(t))
                    .Cast<Type>()
                    .OrderBy(t => t.FullName, StringComparer.Ordinal);
            }

            foreach (Type type in moduleTypes)
            {
                try
                {
                    if (Activator.CreateInstance(type) is IAegisSharedModule module)
                    {
                        module.Initialize(harmony);
                        _modules.Add(module);
                    }
                }
                catch (Exception ex)
                {
                    LogError($"Failed to initialize shared module {type.FullName}: {ex}");
                }
            }
        }

        internal static MethodInfo? FindStartRoundMethod() =>
            Patches.HarmonyTargetResolver.FindMethodByPrefix(
                typeof(GameSession),
                nameof(GameSession.StartRound),
                new[] { typeof(LevelData), typeof(bool) },
                preferredExactLength: 2);

        internal static void RegisterLifecyclePatches(Harmony harmony)
        {
            var updateMethod = AccessTools.Method(typeof(GameSession), nameof(GameSession.Update), new[] { typeof(float) });
            if (updateMethod != null)
            {
                harmony.Patch(
                    updateMethod,
                    postfix: new HarmonyMethod(typeof(AegisShieldsMod), nameof(GameSessionUpdatePostfix)));
            }
            else
            {
                LogPatchLookupMiss("AegisShieldsMod: Failed to locate GameSession.Update(float).");
            }

            // Patch only StartRound(LevelData, bool, ...) because StartRound(string, ...) delegates to it
            var startRoundMethod = FindStartRoundMethod();
            if (startRoundMethod != null)
            {
                harmony.Patch(
                    startRoundMethod,
                    postfix: new HarmonyMethod(typeof(AegisShieldsMod), nameof(GameSessionStartRoundPostfix)));
            }
            else
            {
                LogPatchLookupMiss("AegisShieldsMod: Failed to locate GameSession.StartRound(LevelData, bool, ...).");
            }

            int endRoundPatched = 0;
            var endRoundMethods = Patches.HarmonyTargetResolver.FindAllDeclaredMethods(
                typeof(GameSession),
                nameof(GameSession.EndRound),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            for (int i = 0; i < endRoundMethods.Count; i++)
            {
                harmony.Patch(
                    endRoundMethods[i],
                    postfix: new HarmonyMethod(typeof(AegisShieldsMod), nameof(GameSessionEndRoundPostfix)));
                endRoundPatched++;
            }
            if (endRoundPatched == 0)
            {
                LogPatchLookupMiss("AegisShieldsMod: Failed to locate any GameSession.EndRound overload.");
            }

            // Reset shield state only when Submarine.Unload runs (after campaign DoLevelTransition saves!)
            var unloadSubMethod = AccessTools.Method(typeof(Submarine), nameof(Submarine.Unload), Type.EmptyTypes);
            if (unloadSubMethod != null)
            {
                harmony.Patch(
                    unloadSubMethod,
                    postfix: new HarmonyMethod(typeof(AegisShieldsMod), nameof(SubmarineUnloadPostfix)));
            }
            else
            {
                LogPatchLookupMiss("AegisShieldsMod: Failed to locate Submarine.Unload() for post-save state reset.");
            }
        }

        /// <summary>
        /// Headless verification entry point invoked by <c>AegisCoreClrRunner</c> Gate 3b to execute every
        /// production Harmony patch registration against the live game assembly and immediately unpatch cleanly,
        /// with zero non-Harmony game-service or lifecycle side effects.
        /// </summary>
        internal static string[] RunHarmonyPatchGateProbe(
            string harmonyId,
            out int patchedMethodCount,
            out int unpatchedRemainingCount)
        {
            string id = string.IsNullOrWhiteSpace(harmonyId)
                ? "aegis.energy.shields.coreclr_gate"
                : harmonyId;
            var misses = new List<string>();
            var prevCollector = _activePatchMissCollector;
            _activePatchMissCollector = misses;
            Harmony? harmony = null;
            patchedMethodCount = 0;
            unpatchedRemainingCount = 0;

            try
            {
                harmony = new Harmony(id);

                RegisterLifecyclePatches(harmony);
                ShieldStateStore.RegisterPersistencePatches(harmony);
                Patches.PersonalDamagePatches.Register(harmony);
                SubmarineShieldManager.RegisterManagerPatches(harmony);
                Patches.SubmarineDamagePatches.Register(harmony);
                Patches.ProjectileInterceptPatches.Register(harmony);
                Patches.ExteriorMountPatches.Register(harmony);
#if CLIENT
                Client.ShieldWorldRenderer.RegisterPatches(harmony);
                Client.ShieldSonarOverlay.RegisterPatches(harmony);
                Client.ShieldInterfaceHud.RegisterPatches(harmony);
                Client.BlueprintShopTooltipPatch.Register(harmony);
#endif

                patchedMethodCount = harmony.GetPatchedMethods().Count();
            }
            finally
            {
                try
                {
                    if (harmony != null)
                    {
                        harmony.UnpatchSelf();
                        unpatchedRemainingCount = harmony.GetPatchedMethods().Count();
                    }
                }
                finally
                {
                    _activePatchMissCollector = prevCollector;
                }
            }

            return misses.ToArray();
        }

        /// <summary>
        /// Logs a missing Harmony target lookup as a warning (NEVER <see cref="LogError"/> /
        /// <c>DebugConsole.ThrowError</c>, which trips Barotrauma's <c>ContentPackage.LoadContentEnumerable</c>
        /// <c>ErrorCatcher</c> and forces an immediate plugin unload during startup) and records it into the
        /// active CoreCLR gate collector when running under <see cref="RunHarmonyPatchGateProbe"/>.
        /// </summary>
        internal static void LogPatchLookupMiss(string message)
        {
            _activePatchMissCollector?.Add(message);
            LogWarning(message);
        }

        private static void GameSessionUpdatePostfix(float deltaTime)
        {
            if (deltaTime <= 0f || deltaTime > 1.0f) { return; }

            var inst = Instance;
            if (inst != null)
            {
                // PluginInfoFile.FinalizeLoad() calls SettingsService.Load() after OnContentLoaded(),
                // so refresh immediately on first tick and periodically to pick up live UI edits.
                if (!inst._postFinalizeSettingsRefreshed)
                {
                    inst._postFinalizeSettingsRefreshed = true;
                    ShieldDefinitions.RefreshSettings(OwnPackage);
                }

                double now = Timing.TotalTime;
                if (now - inst._lastPruneTime >= 2.0)
                {
                    inst._lastPruneTime = now;
                    ShieldStateStore.PruneRemoved();
                    ShieldDefinitions.RefreshSettings(OwnPackage);
                }
            }

            if (IsAuthoritative)
            {
                ShieldEventHub.RaiseServerTick(deltaTime);
            }

#if CLIENT
            ShieldEventHub.RaiseClientTick(deltaTime);
#endif
        }

        private static void GameSessionStartRoundPostfix()
        {
            ShieldStateStore.PruneRemoved();
            ShieldDefinitions.RefreshSettings(OwnPackage);
            ShieldEventHub.RaiseRoundStarted();
        }

        private static void GameSessionEndRoundPostfix()
        {
            // NOTE: Campaign DoLevelTransition calls GameSession.EndRound() BEFORE creating
            // new SubmarineInfo(Submarine) and calling SaveUtil.SaveGame(). Keep ShieldStateStore
            // and SubmarineShieldManager's console angles intact until Submarine.Unload() so
            // Item.Save() writes all aegis_* persistence attributes cleanly.
            ShieldEventHub.RaiseRoundEnded();
            Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
            ShieldStateStore.ClearTransientCombatScopes();
        }

        private static void SubmarineUnloadPostfix()
        {
            Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
            SubmarineShieldManager.ClearRuntimeCaches();
            ShieldStateStore.ResetAll();
        }

        private static void ExecuteSelfTestCommand(string[] args)
        {
            SelfTests.RunAndPrint();
        }

        private void RegisterDebugCommands()
        {
            try
            {
                UnregisterDebugCommands();
                var console = AegisServices.DebugConsole;
                if (console == null) { return; }

                // Named getValidArgs argument keeps Client (5-param) and Server (6-param) signatures identical.
                console.RegisterCommand(
                    "aegis_selftest",
                    "aegis_selftest: Runs Aegis Energy Shields unit & geometry self-tests.",
                    CommandFlags.DoNotRelayToServer,
                    ExecuteSelfTestCommand,
                    getValidArgs: null);
                _commandRegistered = true;
            }
            catch (Exception ex)
            {
                LogWarning($"Could not register aegis_selftest command: {ex.Message}");
            }
        }

        private void UnregisterDebugCommands()
        {
            if (!_commandRegistered) { return; }
            _commandRegistered = false;
            try
            {
                AegisServices.DebugConsole?.DeregisterCommand("aegis_selftest");
            }
            catch
            {
                // Ignore during shutdown
            }
        }

        public static void LogInfo(string message)
        {
            string line = $"[AegisEnergyShields] {message}";
            try
            {
                var console = AegisServices.DebugConsole;
                if (console != null)
                {
                    console.NewMessage(line, Color.Cyan);
                    return;
                }
                DebugConsole.NewMessage(line, Color.Cyan);
            }
            catch { }
        }

        public static void LogWarning(string message)
        {
            string line = $"[AegisEnergyShields] WARN: {message}";
            try
            {
                var console = AegisServices.DebugConsole;
                if (console != null)
                {
                    console.AddWarning(line);
                    return;
                }
                DebugConsole.AddWarning(line);
            }
            catch { }
        }

        public static void LogError(string message)
        {
            string line = $"[AegisEnergyShields] ERROR: {message}";
            try
            {
                var console = AegisServices.DebugConsole;
                if (console != null)
                {
                    console.ThrowError(line);
                    return;
                }
                DebugConsole.ThrowError(line);
            }
            catch { }
        }
    }
}

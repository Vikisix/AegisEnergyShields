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

        private readonly List<IAegisSharedModule> _modules = new List<IAegisSharedModule>();
        private double _lastPruneTime;
        private bool _postFinalizeSettingsRefreshed;
        private bool _commandRegistered;
        private bool _initialized;
        private bool _stopped;

        private const double HookErrorLogCooldownSec = 5.0;
        private static double _lastUpdateHookErrTime = -999.0;
        private static double _lastStartRoundHookErrTime = -999.0;
        private static double _lastEndRoundHookErrTime = -999.0;
        private static double _lastUnloadHookErrTime = -999.0;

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
            if (_initialized && !_stopped) { return; }
            _initialized = true;
            _stopped = false;
            _lastPruneTime = 0.0;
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
            // Never allow a secondary/uninitialized instance to tear down the active singleton.
            if (Instance != null && !ReferenceEquals(Instance, this))
            {
                _stopped = true;
                return;
            }
            _stopped = true;
            _initialized = false;
            _lastPruneTime = 0.0;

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
            Patches.SubmarineDamagePatches.ClearRuntimeCaches();
            Patches.PersonalDamagePatches.ClearRuntimeCaches();
            Patches.ExteriorMountPatches.ClearRuntimeCaches();
            SubmarineShieldManager.ClearRuntimeCaches();
            PersonalShieldManager.ClearRuntimeCaches();
            ProstheticWeaponManager.ClearRuntimeCaches();
            ShieldStateStore.ResetAll();
            ShieldDefinitions.Reset();
            ShieldEventHub.ClearAllSubscribers();
            ShieldControlDispatcher.ClearSubscribers();
            AegisNetPacketCache.PurgePluginTypesFromNetCache();

            _lastUpdateHookErrTime = -999.0;
            _lastStartRoundHookErrTime = -999.0;
            _lastEndRoundHookErrTime = -999.0;
            _lastUnloadHookErrTime = -999.0;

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
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(GameSession), nameof(GameSession.Update), new[] { typeof(float) }),
                typeof(AegisShieldsMod),
                "AegisShieldsMod: Failed to locate GameSession.Update(float).",
                postfix: nameof(GameSessionUpdatePostfix));

            // Patch only StartRound(LevelData, bool, ...) because StartRound(string, ...) delegates to it
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                FindStartRoundMethod(),
                typeof(AegisShieldsMod),
                "AegisShieldsMod: Failed to locate GameSession.StartRound(LevelData, bool, ...).",
                postfix: nameof(GameSessionStartRoundPostfix));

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
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Submarine), nameof(Submarine.Unload), Type.EmptyTypes),
                typeof(AegisShieldsMod),
                "AegisShieldsMod: Failed to locate Submarine.Unload() for post-save state reset.",
                postfix: nameof(SubmarineUnloadPostfix));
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
                Client.TurretShieldShipyardPatch.Register(harmony);
                Client.PersonalShieldInputController.RegisterSettingsMenuPatches(harmony);
#endif

                patchedMethodCount = harmony.GetPatchedMethods().Count();
            }
            finally
            {
                try
                {
#if CLIENT
                    Client.TurretShieldShipyardPatch.Stop();
#endif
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

        private static void LogThrottledLifecycleError(string hookName, Exception ex, ref double lastErrTime)
        {
            double now = Timing.TotalTime;
            if (lastErrTime >= 0.0 && now >= lastErrTime && (now - lastErrTime) < HookErrorLogCooldownSec)
            {
                return;
            }
            lastErrTime = now;
            LogError($"{hookName} error: {ex.Message}");
        }

        private static void GameSessionUpdatePostfix(float deltaTime)
        {
            try
            {
                if (!float.IsFinite(deltaTime) || deltaTime <= 0f || deltaTime > 1.0f) { return; }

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
            catch (Exception ex)
            {
                LogThrottledLifecycleError(nameof(GameSessionUpdatePostfix), ex, ref _lastUpdateHookErrTime);
            }
        }

        private static void GameSessionStartRoundPostfix()
        {
            try
            {
                ShieldStateStore.PruneRemoved();
                ShieldDefinitions.RefreshSettings(OwnPackage);
                ShieldEventHub.RaiseRoundStarted();
            }
            catch (Exception ex)
            {
                LogThrottledLifecycleError(nameof(GameSessionStartRoundPostfix), ex, ref _lastStartRoundHookErrTime);
            }
        }

        private static void GameSessionEndRoundPostfix()
        {
            try
            {
                // NOTE: Campaign DoLevelTransition calls GameSession.EndRound() BEFORE creating
                // new SubmarineInfo(Submarine) and calling SaveUtil.SaveGame(). Keep ShieldStateStore
                // and SubmarineShieldManager's console angles intact until Submarine.Unload() so
                // Item.Save() writes all aegis_* persistence attributes cleanly.
                ShieldEventHub.RaiseRoundEnded();
                Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
                ShieldStateStore.ClearTransientCombatScopes();
            }
            catch (Exception ex)
            {
                LogThrottledLifecycleError(nameof(GameSessionEndRoundPostfix), ex, ref _lastEndRoundHookErrTime);
            }
        }

        private static void SubmarineUnloadPostfix()
        {
            try
            {
                Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
                Patches.SubmarineDamagePatches.ClearRuntimeCaches();
                SubmarineShieldManager.ClearRuntimeCaches();
                PersonalShieldManager.ClearRuntimeCaches();
                ProstheticWeaponManager.ClearRuntimeCaches();
#if CLIENT
                Client.AegisClientMod.Net?.OnWorldUnload();
#endif
                var inst = Instance;
                if (inst != null)
                {
                    for (int i = 0; i < inst._modules.Count; i++)
                    {
                        try
                        {
                            inst._modules[i].OnWorldUnload();
                        }
                        catch (Exception ex)
                        {
                            LogError($"Module {inst._modules[i].GetType().Name}.OnWorldUnload() failed: {ex}");
                        }
                    }
                }
                ShieldStateStore.ResetAll();
            }
            catch (Exception ex)
            {
                LogThrottledLifecycleError(nameof(SubmarineUnloadPostfix), ex, ref _lastUnloadHookErrTime);
            }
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

        private enum ConsoleLogKind { Info, Warning, Error }

        public static void LogInfo(string message) =>
            WriteConsole($"[AegisEnergyShields] {message}", ConsoleLogKind.Info);

        public static void LogWarning(string message) =>
            WriteConsole($"[AegisEnergyShields] WARN: {message}", ConsoleLogKind.Warning);

        public static void LogError(string message) =>
            WriteConsole($"[AegisEnergyShields] ERROR: {message}", ConsoleLogKind.Error);

        private static void WriteConsole(string line, ConsoleLogKind kind)
        {
            try
            {
                var console = AegisServices.DebugConsole;
                switch (kind)
                {
                    case ConsoleLogKind.Info:
                        if (console != null) { console.NewMessage(line, Color.Cyan); }
                        else { DebugConsole.NewMessage(line, Color.Cyan); }
                        break;
                    case ConsoleLogKind.Warning:
                        if (console != null) { console.AddWarning(line); }
                        else { DebugConsole.AddWarning(line); }
                        break;
                    case ConsoleLogKind.Error:
                        if (console != null) { console.ThrowError(line); }
                        else { DebugConsole.ThrowError(line); }
                        break;
                }
            }
            catch { }
        }
    }
}

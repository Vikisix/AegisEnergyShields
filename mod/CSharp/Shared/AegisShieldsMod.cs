using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Barotrauma.LuaCs;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Root LuaCsForBarotrauma v1.0.121 C# entry point for Aegis Energy Shields.
    /// Automatically discovers and manages all <see cref="IAegisSharedModule"/> implementations
    /// inside <c>AegisShieldsShared</c>, exposes cross-assembly lifecycle events for Client/Server
    /// assemblies, and registers the <c>aegis_selftest</c> console command.
    /// </summary>
    public class AegisShieldsMod : IAssemblyPlugin
    {
        public const string HarmonyId = "aegis.energy.shields";

        public static AegisShieldsMod? Instance { get; private set; }
        public static Harmony? HarmonyInstance { get; private set; }
        public static ContentPackage? OwnPackage { get; private set; }

        /// <summary>
        /// True when executing authoritatively (Singleplayer, Listen Server host, or Dedicated Server).
        /// Remote multiplayer clients return false and wait for authoritative state sync.
        /// </summary>
        public static bool IsAuthoritative => GameMain.NetworkMember == null || !GameMain.NetworkMember.IsClient;

        // Convenience forwarding events mirroring ShieldEventHub so Client/Server assemblies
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
        private DebugConsole.Command? _selfTestCommand;
        private double _lastPruneTime;
        private bool _stopped;

        public IReadOnlyList<IAegisSharedModule> LoadedModules => _modules;

        public void PreInitPatching()
        {
            _stopped = false;
            Instance = this;
            ResolveOwnPackage();
            HarmonyInstance = new Harmony(HarmonyId);
        }

        public void Initialize()
        {
            _stopped = false;
            Instance = this;
            if (OwnPackage == null)
            {
                ResolveOwnPackage();
            }
            if (HarmonyInstance == null)
            {
                HarmonyInstance = new Harmony(HarmonyId);
            }

            ShieldDefinitions.Load(OwnPackage);

            RegisterLifecyclePatches(HarmonyInstance);
            ShieldStateStore.RegisterPersistencePatches(HarmonyInstance);

            DiscoverAndInitializeModules(HarmonyInstance);
            RegisterDebugCommands();

            LogInfo($"Initialized ({_modules.Count} shared module(s), Home & Harbor DLC active: {ShieldDefinitions.IsHomeAndHarborActive()}).");
        }

        public void OnLoadCompleted()
        {
            ShieldDefinitions.InvalidateDlcCache();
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
        }

        public void Dispose()
        {
            Stop();
        }

        public void Stop()
        {
            if (_stopped) { return; }
            _stopped = true;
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
            OwnPackage = null;
            Instance = null;

            LogInfo("Stopped and unpatched cleanly.");
        }

        private void ResolveOwnPackage()
        {
            OwnPackage = ShieldDefinitions.FindOwnContentPackage();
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

        private void RegisterLifecyclePatches(Harmony harmony)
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
                LogError("Failed to patch GameSession.Update(float)!");
            }

            // Patch all StartRound overloads so state refreshes on every round start
            foreach (var m in typeof(GameSession).GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.Name == nameof(GameSession.StartRound))
                {
                    harmony.Patch(
                        m,
                        postfix: new HarmonyMethod(typeof(AegisShieldsMod), nameof(GameSessionStartRoundPostfix)));
                }
                else if (m.Name == nameof(GameSession.EndRound))
                {
                    harmony.Patch(
                        m,
                        postfix: new HarmonyMethod(typeof(AegisShieldsMod), nameof(GameSessionEndRoundPostfix)));
                }
            }
        }

        private static void GameSessionUpdatePostfix(float deltaTime)
        {
            if (deltaTime <= 0f || deltaTime > 1.0f) { return; }

            var inst = Instance;
            if (inst != null)
            {
                double now = Timing.TotalTime;
                if (now - inst._lastPruneTime >= 2.0)
                {
                    inst._lastPruneTime = now;
                    ShieldStateStore.PruneRemoved();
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
            ShieldEventHub.RaiseRoundEnded();
            Patches.ProjectileInterceptPatches.ClearRuntimeCaches();
            SubmarineShieldManager.ClearRuntimeCaches();
            ShieldStateStore.ResetAll();
        }

        private void RegisterDebugCommands()
        {
            try
            {
                UnregisterDebugCommands();
                _selfTestCommand = new DebugConsole.Command(
                    "aegis_selftest",
                    "aegis_selftest: Runs Aegis Energy Shields unit & geometry self-tests.",
                    args => SelfTests.RunAndPrint());
                DebugConsole.Commands.Add(_selfTestCommand);
            }
            catch (Exception ex)
            {
                LogWarning($"Could not register aegis_selftest command: {ex.Message}");
            }
        }

        private void UnregisterDebugCommands()
        {
            try
            {
                if (_selfTestCommand != null)
                {
                    DebugConsole.Commands.Remove(_selfTestCommand);
                    _selfTestCommand = null;
                }
                DebugConsole.Commands.RemoveAll(c => c.Names.Any(n => n.Value.Equals("aegis_selftest", StringComparison.OrdinalIgnoreCase)));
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
                var logger = LuaCsSetup.Instance?.Logger;
                if (logger != null)
                {
                    logger.LogMessage(line, Color.Cyan, Color.Cyan);
                    return;
                }
            }
            catch { }
            DebugConsole.NewMessage(line, Color.Cyan);
        }

        public static void LogWarning(string message)
        {
            string line = $"[AegisEnergyShields] WARN: {message}";
            try
            {
                var logger = LuaCsSetup.Instance?.Logger;
                if (logger != null)
                {
                    logger.LogWarning(line);
                    return;
                }
            }
            catch { }
            DebugConsole.NewMessage(line, Color.Orange);
        }

        public static void LogError(string message)
        {
            string line = $"[AegisEnergyShields] ERROR: {message}";
            try
            {
                var logger = LuaCsSetup.Instance?.Logger;
                if (logger != null)
                {
                    logger.LogError(line);
                    return;
                }
            }
            catch { }
            DebugConsole.NewMessage(line, Color.Red);
        }
    }
}

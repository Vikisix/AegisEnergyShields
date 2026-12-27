using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using FarseerPhysics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using NetClient = Barotrauma.Networking.Client;

namespace AegisEnergyShields
{
    /// <summary>
    /// Authoritative submarine &amp; outpost energy shield manager implementing <see cref="IAegisSharedModule"/>.
    /// Coordinates all 7 submarine/outpost shield prefabs (<c>subshield_core_360</c>, <c>subshield_emitter_small/large</c>,
    /// <c>subshield_retrofit_small/large</c>, <c>subshield_breachseal</c>, <c>subshield_phase_emp</c>),
    /// plus <c>subshield_console</c> per-unit controls, <c>subshield_capacitor</c>/<c>subshield_capacitor_loader</c>
    /// buffering, dynamic reactor grid draw, two-tier Emergency Crush-Depth Pressure Buffering (+300 m Base / +500 m Heavy),
    /// Hardlight Breach-Sealing, Heavy Core EMP absorption, Shipyard upgrades, and ConnectionPanel/CustomInterface wiring.
    /// </summary>
    public sealed class SubmarineShieldManager : IAegisSharedModule
    {
        public static SubmarineShieldManager? Instance { get; private set; }

        public enum ShipyardTurretAddonBlockReason
        {
            Ready = 0,
            NotInCampaign = 1,
            NotDockedAtOutpost = 2,
            NoPermission = 3,
            InvalidTurret = 4,
            EmptyHardpoint = 5,
            AlreadyInstalled = 6,
            NotInstalled = 7,
            TechOrBiomeLocked = 8,
            InsufficientFunds = 9
        }

        public readonly struct ShipyardTurretAddonQuote
        {
            public ShipyardTurretAddonBlockReason Reason { get; init; }
            public bool CanExecute => Reason == ShipyardTurretAddonBlockReason.Ready;
            public TurretAddonTier Tier { get; init; }
            public int Price { get; init; }
            public int RefundAmount { get; init; }
        }

        private readonly struct PendingTurretModuleReturn
        {
            public Submarine Submarine { get; init; }
            public Vector2 LocalPos { get; init; }
            public TurretAddonTier Tier { get; init; }
            public int Quality { get; init; }
        }

        public sealed class ConsoleRuntimeState
        {
            public bool MasterEnable;
            public bool FocusMode;
            public bool OverchargeAll;
            public float FacingAngleDeg;
            public float RechargeRatePct = 0.60f;
            public bool UiInitialized;

            /// <summary>Backwards-compatible alias for <see cref="FacingAngleDeg"/>.</summary>
            public float TargetAngleDeg
            {
                get => FacingAngleDeg;
                set => FacingAngleDeg = ShieldMath.NormalizeAngleDeg(value);
            }
        }

        private sealed class CapacitorBinding
        {
            public PowerContainer? InlineCap;
            public PowerContainer? LinkedCap;

            public PowerContainer? BestDisplayCap
            {
                get
                {
                    if (InlineCap != null && InlineCap.Item != null && !InlineCap.Item.Removed)
                    {
                        return InlineCap;
                    }
                    if (LinkedCap != null && LinkedCap.Item != null && !LinkedCap.Item.Removed)
                    {
                        return LinkedCap;
                    }
                    return null;
                }
            }
        }

        private sealed class CachedPoweredEntry
        {
            public readonly Powered? Primary;

            public CachedPoweredEntry(Powered? primary)
            {
                Primary = primary;
            }
        }

        private sealed class CachedHullCorridor
        {
            public Submarine? Sub;
            public Vector2 OriginSubLocal;
            public float RawCenterDeg;
            public float RawSweepDeg;
            public float LocalRadiusPx;
            public bool FlippedX;
            public int HullCount;
            public float SafeCenterDeg;
            public float SafeSweepDeg;
        }

        private static readonly ConditionalWeakTable<Item, ConsoleRuntimeState> _consoleStates =
            new ConditionalWeakTable<Item, ConsoleRuntimeState>();
        private static readonly ConditionalWeakTable<Item, CachedPoweredEntry> _primaryPoweredCache =
            new ConditionalWeakTable<Item, CachedPoweredEntry>();
        private static readonly ConditionalWeakTable<Item, CachedHullCorridor> _hullCorridorCache =
            new ConditionalWeakTable<Item, CachedHullCorridor>();

        // Reusable hot-path scratch buffers (with re-entrancy guards) to avoid per-hit / per-tick List allocations
        private static readonly List<ShieldRuntimeState> _activeShieldScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<(ShieldRuntimeState State, float Angle, int Priority)> _candidateScratch =
            new List<(ShieldRuntimeState, float, int)>(8);
        private static bool _interceptScratchInUse;
        private static readonly Comparison<(ShieldRuntimeState State, float Angle, int Priority)> CandidatePriorityComparison =
            (a, b) =>
            {
                int cmp = a.Priority.CompareTo(b.Priority);
                return cmp != 0 ? cmp : (a.State.Item?.ID ?? 0).CompareTo(b.State.Item?.ID ?? 0);
            };
        private static readonly Comparison<ShieldRuntimeState> ConsoleTargetComparison = CompareConsoleTargets;

        private static readonly Identifier UpgradeIdentCapacity = new Identifier(ShieldDefinitions.UpgradeIdCapacity);
        private static readonly Identifier UpgradeIdentRecharge = new Identifier(ShieldDefinitions.UpgradeIdRecharge);
        private static readonly Identifier UpgradeIdentEfficiency = new Identifier(ShieldDefinitions.UpgradeIdEfficiency);
        private static readonly Identifier UpgradeIdentReboot = new Identifier(ShieldDefinitions.UpgradeIdReboot);
        private static readonly Identifier UpgradeIdentHardening = new Identifier(ShieldDefinitions.UpgradeIdHardening);
        private static readonly Identifier UpgradeIdentCapacitorOverhaul = new Identifier(ShieldDefinitions.UpgradeIdCapacitorOverhaul);
        private static readonly Identifier UpgradeCatShieldGenerators = new Identifier("shieldgenerators");
        private static readonly Identifier TagShieldGenerator = new Identifier("shieldgenerator");
        private static readonly Identifier TagShieldEmitter = new Identifier("shieldemitter");

        private const float LinkedCapacitorMinCharge = 0.01f;
        private const float TurretSmallAddonMinDifficulty = 15f;
        private const float TurretLargeAddonMinDifficulty = 35f;

        private static readonly List<PendingTurretModuleReturn> _pendingTurretModuleReturns =
            new List<PendingTurretModuleReturn>(4);
        private static readonly HashSet<PowerContainer> _turretFeedSeenCapsScratch =
            new HashSet<PowerContainer>();

        private static readonly List<ShieldRuntimeState> _syncConsoleTargetsScratch = new List<ShieldRuntimeState>(8);
        private static bool _syncConsoleScratchInUse;
        private static readonly List<ShieldRuntimeState> _handleConsoleTargetsScratch = new List<ShieldRuntimeState>(8);
        private static bool _handleConsoleScratchInUse;
        private static readonly List<Item> _staleItemScratch = new List<Item>(8);
        private static readonly List<Submarine> _interferenceSubsScratch = new List<Submarine>(4);
        private static readonly List<ShieldRuntimeState> _subCoreStackScratch = new List<ShieldRuntimeState>(4);
        private static readonly List<ShieldRuntimeState> _crushCoveringCoresScratch = new List<ShieldRuntimeState>(4);
        private static readonly Dictionary<Submarine, double> _subCrushCollapseLockoutUntil = new Dictionary<Submarine, double>();

        private readonly Dictionary<Item, float> _livePowerDemandKw = new Dictionary<Item, float>();
        private readonly Dictionary<Item, CapacitorBinding> _capacitorCache = new Dictionary<Item, CapacitorBinding>();
        private readonly Dictionary<Item, float> _lastSyncedTelemetryKw = new Dictionary<Item, float>();
        private readonly Dictionary<Item, float> _lastSyncedTelemetryCapPct = new Dictionary<Item, float>();
        private readonly Dictionary<Item, int> _lastSyncedBreachCount = new Dictionary<Item, int>();
        private readonly Dictionary<Item, double> _hitPulseUntil = new Dictionary<Item, double>();
        private readonly Dictionary<Item, double> _lastToggleSignalTime = new Dictionary<Item, double>();
        private readonly Dictionary<Item, double> _coreEnableStartTime = new Dictionary<Item, double>();
        private readonly Dictionary<ushort, (float AngleDeg, double HitTime)> _lastSubImpact =
            new Dictionary<ushort, (float, double)>();
        private readonly Dictionary<Item, PeriscopeTriggerState> _periscopeTriggerStates = new Dictionary<Item, PeriscopeTriggerState>();
        private readonly HashSet<Item> _turretBrownoutLatched = new HashSet<Item>();

        [ThreadStatic]
        private static Gap? _activeSealedGapInRoomToOut;

        [ThreadStatic]
        private static Character? _activeCustomInterfaceServerActor;

        /// <summary>Real <c>Client.Character</c> currently executing <c>CustomInterface.ServerEventRead</c> on the server.</summary>
        internal static Character? CurrentCustomInterfaceServerActor => _activeCustomInterfaceServerActor;

        internal const float LastImpactRetentionSec = 3.5f;
        internal const double CoreSoftStartDurationSec = 1.5;
        private const double ToggleDebounceWindowSec = 0.12;
        private const float BreachSealLethalPressureScale = 0.40f; // 60% slower lethal-pressure buildup in sealed rooms
        private readonly Dictionary<Gap, ShieldRuntimeState> _sealedGaps = new Dictionary<Gap, ShieldRuntimeState>();
        private readonly Dictionary<Gap, float> _sealedGapReduction = new Dictionary<Gap, float>();
        private readonly List<Gap> _breachGapRefsScratch = new List<Gap>(16);
        private readonly List<ShieldMath.BreachGapCandidate> _breachGapCandidatesScratch = new List<ShieldMath.BreachGapCandidate>(16);
        private readonly List<ShieldRuntimeState> _breachSealRefsScratch = new List<ShieldRuntimeState>(8);
        private readonly List<ShieldMath.BreachSealCandidate> _breachSealCandidatesScratch = new List<ShieldMath.BreachSealCandidate>(8);
        private readonly List<int> _breachAllowedHullKeysScratch = new List<int>(32);
        private readonly List<Hull> _breachHullScratch = new List<Hull>(8);
        private readonly Dictionary<Hull, int> _breachHullKeyMap = new Dictionary<Hull, int>(16);
        private readonly Dictionary<Submarine, int> _breachSubKeyMap = new Dictionary<Submarine, int>(4);
        private readonly List<(int GapIndex, int SealIndex)> _breachAssignmentsScratch = new List<(int, int)>(16);
        private readonly HashSet<Submarine> _crushBufferedSubs = new HashSet<Submarine>();
        private readonly List<Item> _trackedConsoles = new List<Item>();

        // Strict 20 Hz enemy-only kinetic rim repulsion cooldowns & VFX throttles (ALC-clean value-type maps)
        private readonly RimRepulsionTracker _rimTracker = new RimRepulsionTracker(
            stepIntervalSec: 0.05f,
            maxStepDtSec: 0.15f,
            contactCooldownSec: 0.40,
            vfxCooldownSec: 0.20,
            pruneIntervalSec: 5.0,
            contactStaleAgeSec: 2.0,
            vfxStaleAgeSec: 5.0);

        private double _lastScanTime = -10.0;
        private double _lastSignalEmitTime = -10.0;
        private ISimpleHookService? _simpleHookService;
        private PluginOnItemReplacedDelegate? _itemReplacedHook;
#if CLIENT
        private double _lastClientBreachScanTime = -10.0;
#endif

        /// <summary>
        /// Active hardlight-sealed hull gaps mapped to their controlling <c>subshield_breachseal</c> state.
        /// Used by <see cref="GapGetWaterFlowPostfix"/> (authoritative and MP client prediction) and breach repulsion.
        /// </summary>
        public IReadOnlyDictionary<Gap, ShieldRuntimeState> SealedGaps => _sealedGaps;

        public void Initialize(Harmony harmony)
        {
            Instance = this;

            ShieldEventHub.OnServerTick += TickServer;
#if CLIENT
            ShieldEventHub.OnClientTick += TickClient;
#endif
            ShieldEventHub.OnRoundStarted += HandleRoundStarted;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;
            ShieldEventHub.OnShieldHitVfx += HandleShieldHitVfxForImpactHistory;
            ShieldControlDispatcher.OnSubmarineControlRequested += HandleSubmarineControlRequest;

            RegisterManagerPatches(harmony);
            RegisterItemReplacedHook();
            Patches.SubmarineDamagePatches.Register(harmony);
            Patches.ProjectileInterceptPatches.Register(harmony);
            Patches.ExteriorMountPatches.Register(harmony);
        }

        public void OnLoadCompleted()
        {
            ScanSubmarineItems();
        }

        public void OnWorldUnload()
        {
            ClearInstanceCaches();
            ClearStaticCaches();
        }

        public void Stop()
        {
            ShieldEventHub.OnServerTick -= TickServer;
#if CLIENT
            ShieldEventHub.OnClientTick -= TickClient;
#endif
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;
            ShieldEventHub.OnShieldHitVfx -= HandleShieldHitVfxForImpactHistory;
            ShieldControlDispatcher.OnSubmarineControlRequested -= HandleSubmarineControlRequest;

            UnregisterItemReplacedHook();

            ClearInstanceCaches();
            ClearStaticCaches();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        internal static void ClearRuntimeCaches()
        {
            Instance?.ClearInstanceCaches();
            ClearStaticCaches();
        }

        private void HandleShieldHitVfxForImpactHistory(ShieldHitEventArgs args)
        {
            if (args.IsSubmarine && args.ItemId != 0 && float.IsFinite(args.ImpactAngleDeg))
            {
                _lastSubImpact[args.ItemId] = (ShieldMath.NormalizeAngleDeg(args.ImpactAngleDeg), Timing.TotalTime);
            }
        }

        /// <summary>
        /// Returns the world-space angle (radians, Barotrauma CCW) and age (seconds) of the most recent
        /// blocked impact on <paramref name="shieldItem"/> within the last <see cref="LastImpactRetentionSec"/> (3.5 s).
        /// Works identically on Singleplayer, Listen Server, and Multiplayer clients for the Console hit chevron.
        /// </summary>
        internal static bool TryGetLastSubmarineImpact(Item? shieldItem, out float worldAngleRad, out float ageSeconds)
        {
            worldAngleRad = 0f;
            ageSeconds = 0f;
            if (shieldItem == null || shieldItem.Removed) { return false; }

            double now = Timing.TotalTime;
            var mgr = Instance;
            if (mgr != null && mgr._lastSubImpact.TryGetValue(shieldItem.ID, out var rec))
            {
                double age = now - rec.HitTime;
                if (age >= 0.0 && age <= LastImpactRetentionSec)
                {
                    worldAngleRad = ShieldMath.NormalizeAngleDeg(rec.AngleDeg) * ShieldMath.DegToRad;
                    ageSeconds = (float)age;
                    return true;
                }
            }

            if (ShieldStateStore.TryGet(shieldItem, out var st) && st != null && st.LastHitTime > 0.0)
            {
                double age = now - st.LastHitTime;
                if (age >= 0.0 && age <= LastImpactRetentionSec)
                {
                    worldAngleRad = ShieldMath.NormalizeAngleDeg(st.LastImpactAngleDeg) * ShieldMath.DegToRad;
                    ageSeconds = (float)age;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryGetConsoleFacingAngle(Item consoleItem, out float angleDeg)
        {
            angleDeg = 0f;
            if (consoleItem == null || consoleItem.Removed) { return false; }

            if (_consoleStates.TryGetValue(consoleItem, out var cs) && cs != null && float.IsFinite(cs.FacingAngleDeg))
            {
                angleDeg = ShieldMath.NormalizeAngleDeg(cs.FacingAngleDeg);
                return true;
            }
            return false;
        }

        internal static void RestoreConsoleFacingAngle(Item consoleItem, float angleDeg)
        {
            if (consoleItem == null || consoleItem.Removed || !float.IsFinite(angleDeg)) { return; }

            var cs = _consoleStates.GetOrCreateValue(consoleItem);
            cs.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(angleDeg);
        }

        private void ClearInstanceCaches()
        {
            _livePowerDemandKw.Clear();
            _capacitorCache.Clear();
            _lastSyncedTelemetryKw.Clear();
            _lastSyncedTelemetryCapPct.Clear();
            _lastSyncedBreachCount.Clear();
            _hitPulseUntil.Clear();
            _lastToggleSignalTime.Clear();
            _coreEnableStartTime.Clear();
            _lastSubImpact.Clear();
            _periscopeTriggerStates.Clear();
            _turretBrownoutLatched.Clear();
            _activeSealedGapInRoomToOut = null;
            _activeCustomInterfaceServerActor = null;
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();
            _breachGapRefsScratch.Clear();
            _breachGapCandidatesScratch.Clear();
            _breachSealRefsScratch.Clear();
            _breachSealCandidatesScratch.Clear();
            _breachAllowedHullKeysScratch.Clear();
            _breachHullScratch.Clear();
            _breachHullKeyMap.Clear();
            _breachSubKeyMap.Clear();
            _breachAssignmentsScratch.Clear();
            _crushBufferedSubs.Clear();
            _trackedConsoles.Clear();
            _rimTracker.Clear();
#if CLIENT
            _lastClientBreachScanTime = -10.0;
#endif
        }

        private static void ClearStaticCaches()
        {
            _consoleStates.Clear();
            _primaryPoweredCache.Clear();
            _hullCorridorCache.Clear();
            _activeShieldScratch.Clear();
            _candidateScratch.Clear();
            _interceptScratchInUse = false;
            _syncConsoleTargetsScratch.Clear();
            _syncConsoleScratchInUse = false;
            _handleConsoleTargetsScratch.Clear();
            _handleConsoleScratchInUse = false;
            _staleItemScratch.Clear();
            _interferenceSubsScratch.Clear();
            _subCoreStackScratch.Clear();
            _crushCoveringCoresScratch.Clear();
            _subCrushCollapseLockoutUntil.Clear();
            _pendingTurretModuleReturns.Clear();
            _turretFeedSeenCapsScratch.Clear();
            ShieldMath.ClearSubmarineEnvelopeCache();
        }

        internal static void ClearTurretAddonItemCaches(Item? item)
        {
            if (item == null) { return; }
            _hullCorridorCache.Remove(item);
            var mgr = Instance;
            if (mgr == null) { return; }
            mgr._livePowerDemandKw.Remove(item);
            mgr._capacitorCache.Remove(item);
            mgr._lastSyncedTelemetryKw.Remove(item);
            mgr._lastSyncedTelemetryCapPct.Remove(item);
            mgr._hitPulseUntil.Remove(item);
            mgr._turretBrownoutLatched.Remove(item);
        }

        internal void NotifyTurretAddonChanged(Item? turret)
        {
            if (turret == null || turret.Removed) { return; }
            if (ShieldStateStore.IsTurretShieldAddon(turret))
            {
                if (!_capacitorCache.TryGetValue(turret, out var binding))
                {
                    binding = new CapacitorBinding();
                    _capacitorCache[turret] = binding;
                }
                ResolveCapacitorBinding(turret, binding);
            }
            else
            {
                ClearTurretAddonItemCaches(turret);
            }
            SyncConsolesOnSubmarine(turret.Submarine);
        }

        internal static void EnqueuePendingTurretModuleReturn(Submarine? sub, Vector2 localPos, TurretAddonTier tier, int quality = 0)
        {
            if (sub == null || sub.Removed || tier == TurretAddonTier.None) { return; }
            _pendingTurretModuleReturns.Add(new PendingTurretModuleReturn
            {
                Submarine = sub,
                LocalPos = localPos,
                Tier = tier,
                Quality = Math.Clamp(quality, 0, 3)
            });
        }

        internal static (int Count, TurretAddonTier LastTier, int LastQuality) PeekPendingTurretModuleReturnsForTesting()
        {
            if (_pendingTurretModuleReturns.Count == 0)
            {
                return (0, TurretAddonTier.None, 0);
            }
            var last = _pendingTurretModuleReturns[_pendingTurretModuleReturns.Count - 1];
            return (_pendingTurretModuleReturns.Count, last.Tier, last.Quality);
        }

        internal static void ClearPendingTurretModuleReturnsForTesting()
        {
            _pendingTurretModuleReturns.Clear();
        }

        private void HandleRoundStarted()
        {
            // Preserve _consoleStates restored during Item.Load before RoundStarted; clear only transient caches
            ClearInstanceCaches();
            _subCrushCollapseLockoutUntil.Clear();
            _lastScanTime = -10.0;
            _lastSignalEmitTime = -10.0;
            ScanSubmarineItems();
        }

        private void HandleRoundEnded()
        {
            // Preserve _consoleStates until Submarine.Unload() so campaign DoLevelTransition saves console angles
            ClearInstanceCaches();
            _subCrushCollapseLockoutUntil.Clear();
        }

        // ---- Harmony Registration for Wiring, Power & Breach-Seal ----

        internal static MethodInfo? FindGapWaterFlowMethod() =>
            Patches.HarmonyTargetResolver.FindMethodByPrefix(
                typeof(Gap),
                nameof(Gap.GetWaterFlowFromOutside),
                new[] { typeof(Hull), typeof(float) },
                preferredExactLength: 3);

        internal static void RegisterManagerPatches(Harmony harmony)
        {
            Type self = typeof(SubmarineShieldManager);

            // 1. Dynamic live kW consumption on submarine electrical grid
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Powered), nameof(Powered.GetCurrentPowerConsumption), new[] { typeof(Connection) }),
                self,
                "SubmarineShieldManager: could not locate Powered.GetCurrentPowerConsumption(Connection).",
                postfix: nameof(PoweredGetConsumptionPostfix));

            // 1b. Turret overrides GetCurrentPowerConsumption(Connection conn = null) to return 0f directly,
            //     so turret-mounted Bastion shields must patch Turret's override explicitly (never mutating Turret.IsActive!).
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Turret), nameof(Turret.GetCurrentPowerConsumption), new[] { typeof(Connection) }),
                self,
                "SubmarineShieldManager: could not locate Turret.GetCurrentPowerConsumption(Connection).",
                postfix: nameof(TurretGetConsumptionPostfix));

            // 2. ConnectionPanel signal inputs for submarine shields & console
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(ConnectionPanel), nameof(ConnectionPanel.ReceiveSignal), new[] { typeof(Signal), typeof(Connection) }),
                self,
                "SubmarineShieldManager: could not locate ConnectionPanel.ReceiveSignal(Signal, Connection).",
                postfix: nameof(ConnectionPanelReceiveSignalPostfix));

            // 3. CustomInterface signal suppression (Bug 1B) + toggles & buttons for personal shields
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.ReceiveSignal), new[] { typeof(Signal), typeof(Connection) }),
                self,
                "SubmarineShieldManager: could not locate CustomInterface.ReceiveSignal(Signal, Connection).",
                prefix: nameof(CustomInterfaceReceiveSignalPrefix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.TickBoxToggled), new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(bool) }),
                self,
                "SubmarineShieldManager: could not locate CustomInterface.TickBoxToggled(CustomInterfaceElement, bool).",
                postfix: nameof(CustomInterfaceTickBoxPostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(CustomInterface), nameof(CustomInterface.ButtonClicked), new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(Character) }),
                self,
                "SubmarineShieldManager: could not locate CustomInterface.ButtonClicked(CustomInterfaceElement, Character).",
                postfix: nameof(CustomInterfaceButtonPostfix));

            // 4. Hardlight Breach-Seal water ingress reduction (75% default, same-room & capped) + 60% lethal-pressure relief
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                FindGapWaterFlowMethod(),
                self,
                "SubmarineShieldManager: could not locate Gap.GetWaterFlowFromOutside(Hull, float, ...).",
                postfix: nameof(GapGetWaterFlowPostfix));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Gap), "UpdateRoomToOut", new[] { typeof(float), typeof(Hull) }),
                self,
                "SubmarineShieldManager: could not locate Gap.UpdateRoomToOut(float, Hull).",
                prefix: nameof(GapUpdateRoomToOutPrefix),
                finalizer: nameof(GapUpdateRoomToOutFinalizer));

            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.PropertySetter(typeof(Hull), nameof(Hull.LethalPressure)),
                self,
                "SubmarineShieldManager: could not locate Hull.set_LethalPressure.",
                prefix: nameof(HullSetLethalPressurePrefix));

#if SERVER
            // 4b. Capture real Client.Character during CustomInterface.ServerEventRead for authoritative TickBox/Button guards
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                Patches.HarmonyTargetResolver.FindMethodByPrefix(
                    typeof(CustomInterface),
                    nameof(CustomInterface.ServerEventRead),
                    new[] { typeof(IReadMessage), typeof(Client) },
                    preferredExactLength: 2),
                self,
                "SubmarineShieldManager: could not locate CustomInterface.ServerEventRead(IReadMessage, Client).",
                prefix: nameof(CustomInterfaceServerEventReadPrefix),
                finalizer: nameof(CustomInterfaceServerEventReadFinalizer));
#endif

            // 5. Local 1-click Breach-Seal <Controller> switch guard (mounted-only) & authoritative state sync
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Controller), nameof(Controller.Pick), new[] { typeof(Character) }),
                self,
                "SubmarineShieldManager: could not locate Controller.Pick(Character).",
                prefix: nameof(ControllerPickPrefix),
                postfix: nameof(ControllerPickPostfix));

            // 6. Mirror saved/preset shield FacingAngleDeg when a submarine is horizontally flipped (PvP/pirate/shuttles)
            Patches.HarmonyTargetResolver.TryPatch(
                harmony,
                AccessTools.Method(typeof(Submarine), nameof(Submarine.FlipX), new[] { typeof(List<Submarine>) }),
                self,
                "SubmarineShieldManager: could not locate Submarine.FlipX(List<Submarine>).",
                postfix: nameof(SubmarineFlipXPostfix));
        }

        private static void SubmarineFlipXPostfix(Submarine __instance)
        {
            try
            {
                if (__instance == null || __instance.Removed) { return; }

                ShieldMath.InvalidateSubmarineEnvelopeCache(__instance);

                var list = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < list.Count; i++)
                {
                    var st = list[i];
                    if (st?.Item != null && !st.Item.Removed && ReferenceEquals(st.Item.Submarine, __instance))
                    {
                        if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                        {
                            _hullCorridorCache.Remove(st.Item);
                            if (st.HasExplicitMountLimits)
                            {
                                // Mount limits were set pre-flip: mirror MountCenterDeg and FacingAngleDeg horizontally.
                                st.MountCenterDeg = ShieldMath.MirrorAngleHorizontalDeg(st.MountCenterDeg);
                                if (!st.ShieldDef.SupportsSteering)
                                {
                                    float fixedArc = Math.Clamp(st.ShieldDef.ArcWidthDegrees, 10f, 360f);
                                    st.MountSweepDeg = fixedArc;
                                    st.FacingAngleDeg = st.MountCenterDeg;
                                }
                                else
                                {
                                    st.FacingAngleDeg = ShieldMath.ClampTurretBearing(
                                        ShieldMath.MirrorAngleHorizontalDeg(st.FacingAngleDeg),
                                        st.MountCenterDeg,
                                        st.MountSweepDeg,
                                        st.ShieldDef.ArcWidthDegrees,
                                        out _);
                                }
                            }
                            else
                            {
                                // Uninitialized emitter: FlipX already flipped hull geometry & item position, so mirror
                                // FacingAngleDeg first and let GetTurretMountLimits derive post-flip outward mount limits
                                // without re-mirroring MountCenterDeg inward.
                                st.FacingAngleDeg = ShieldMath.MirrorAngleHorizontalDeg(st.FacingAngleDeg);
                                GetTurretMountLimits(st, out _, out _, out _, out _);
                            }
                        }
                        else
                        {
                            st.FacingAngleDeg = ShieldMath.MirrorAngleHorizontalDeg(st.FacingAngleDeg);
                        }
                        st.MarkDirty();
                    }
                }

                foreach (var kvp in (IEnumerable<KeyValuePair<Item, ConsoleRuntimeState>>)_consoleStates)
                {
                    Item? consoleItem = kvp.Key;
                    ConsoleRuntimeState? cs = kvp.Value;
                    if (consoleItem != null && !consoleItem.Removed && cs != null &&
                        ReferenceEquals(consoleItem.Submarine, __instance))
                    {
                        cs.FacingAngleDeg = ShieldMath.MirrorAngleHorizontalDeg(cs.FacingAngleDeg);
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Submarine.FlipX postfix error: {ex.Message}");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RegisterItemReplacedHook()
        {
            if (_itemReplacedHook != null) { return; }
            try
            {
                _simpleHookService = PluginServiceProvider.GetService<ISimpleHookService>();
                if (_simpleHookService != null)
                {
                    _itemReplacedHook = HandleItemReplaced;
                    _simpleHookService.RegisterHook(_itemReplacedHook);
                }
            }
            catch
            {
                // Expected in headless unit-test hosts where PluginLoader is not active
                _simpleHookService = null;
                _itemReplacedHook = null;
            }
        }

        private void UnregisterItemReplacedHook()
        {
            if (_simpleHookService != null && _itemReplacedHook != null)
            {
                try
                {
                    _simpleHookService.DeregisterHook(_itemReplacedHook);
                }
                catch
                {
                    // Ignore teardown errors during plugin unload
                }
            }
            _itemReplacedHook = null;
            _simpleHookService = null;
        }

        /// <summary>
        /// Transfers mount limits, wall attachment, <c>AllowSwapping</c>, and operational settings across live
        /// Shipyard / perk <c>Item.Replace</c> swaps:
        /// captures <c>oldTurret.RotationLimits</c> when swapping a vanilla turret/hardpoint into a Bastion emitter,
        /// carries mount limits &amp; settings across emitter/retrofit/core swaps, re-attaches wall-mounted
        /// <see cref="Holdable"/> cores/retrofits (since <c>Holdable..ctor</c> calls <c>DeattachFromWall</c>),
        /// and restores <c>newTurret.RotationLimits</c> when uninstalling an emitter back into a vanilla weapon.
        /// </summary>
        internal static void HandleItemReplaced(Item? oldItem, Item? newItem)
        {
            if (oldItem == null || newItem == null) { return; }

            _hullCorridorCache.Remove(oldItem);
            _hullCorridorCache.Remove(newItem);

            try
            {
                // Case 0: Turret-mounted Bastion Shield Add-on swap preservation (e.g., coilgun -> pulselaser)
                TurretAddonTier oldAddonTier = ShieldStateStore.GetTurretAddonTier(oldItem);
                if (oldAddonTier != TurretAddonTier.None)
                {
                    int oldAddonQuality = ShieldStateStore.GetTurretAddonQuality(oldItem);
                    bool wasEnabled = false;
                    float savedRecharge = 1.0f;
                    if (ShieldStateStore.TryGet(oldItem, out var oldAddonState) && oldAddonState != null)
                    {
                        wasEnabled = oldAddonState.IsEnabled;
                        savedRecharge = oldAddonState.RechargeRatePct;
                        if (oldAddonQuality <= 0 && oldAddonState.TurretAddonQuality > 0)
                        {
                            oldAddonQuality = Math.Clamp(oldAddonState.TurretAddonQuality, 0, 3);
                        }
                    }

                    ShieldStateStore.SetTurretAddonTier(oldItem, TurretAddonTier.None);

                    if (ShieldDefinitions.TryClassifyWeaponTurret(newItem, out TurretAddonTier newTurretTier) &&
                        newTurretTier == oldAddonTier)
                    {
                        var transferred = ShieldStateStore.SetTurretAddonTier(
                            newItem,
                            oldAddonTier,
                            resetHpToFull: true,
                            quality: oldAddonQuality);
                        if (transferred != null)
                        {
                            transferred.IsEnabled = wasEnabled;
                            transferred.RechargeRatePct = savedRecharge;
                            transferred.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(transferred);
                        }
                        Instance?.NotifyTurretAddonChanged(newItem);
                    }
                    else if (newItem.Submarine != null)
                    {
                        // Swapped back to an empty hardpoint or incompatible tier: return the physical module item with its crafted quality
                        EnqueuePendingTurretModuleReturn(newItem.Submarine, newItem.Position, oldAddonTier, oldAddonQuality);
                    }
                    return;
                }

                // Case 1: Any item -> submarine shield (turret -> emitter, emitter <-> emitter, core <-> core, retrofit <-> retrofit)
                if (ShieldDefinitions.TryGet(newItem, out var newDef) && newDef.IsSubmarine)
                {
                    // Preserve wall attachment on attachable cores & retrofits (Holdable..ctor calls DeattachFromWall during Item.Replace)
                    var oldHoldable = oldItem.GetComponent<Holdable>();
                    var newHoldable = newItem.GetComponent<Holdable>();
                    if (oldHoldable != null && oldHoldable.Attachable && oldHoldable.Attached &&
                        newHoldable != null && newHoldable.Attachable && !newHoldable.Attached)
                    {
                        newHoldable.AttachToWall();
                    }

                    newItem.AllowSwapping = oldItem.AllowSwapping;

                    if (newDef.Category == ShieldCategory.SubmarineDirectional)
                    {
                        var oldTurret = oldItem.GetComponent<Turret>();
                        if (oldTurret != null)
                        {
                            Vector2 limits = oldTurret.RotationLimits;
                            ShieldMath.ConvertTurretRotationLimitsToWorld(
                                limits.X,
                                limits.Y,
                                out float mountCenterDeg,
                                out float mountSweepDeg);

                            var state = ShieldStateStore.GetOrCreate(newItem);
                            if (state != null)
                            {
                                state.MountCenterDeg = mountCenterDeg;
                                state.MountSweepDeg = mountSweepDeg;
                                state.HasExplicitMountLimits = true;
                                state.FacingAngleDeg = mountCenterDeg;
                                state.MarkDirty();
                                ShieldEventHub.RaiseShieldStateChanged(state);
                            }
                        }
                        else if (ShieldStateStore.TryGet(oldItem, out var oldEmitterState) &&
                                 oldEmitterState != null)
                        {
                            var newState = ShieldStateStore.GetOrCreate(newItem);
                            if (newState != null)
                            {
                                newState.IsEnabled = oldEmitterState.IsEnabled;
                                newState.FocusMode = oldEmitterState.FocusMode && newDef.SupportsFocusMode;
                                newState.FixedMode = oldEmitterState.FixedMode && newDef.SupportsFixedMode;
                                newState.RechargeRatePct = oldEmitterState.RechargeRatePct;

                                if (oldEmitterState.HasExplicitMountLimits)
                                {
                                    newState.MountCenterDeg = oldEmitterState.MountCenterDeg;
                                    newState.HasExplicitMountLimits = true;
                                    if (!newDef.SupportsSteering)
                                    {
                                        newState.MountSweepDeg = Math.Clamp(newDef.ArcWidthDegrees, 10f, 360f);
                                        newState.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(newState.MountCenterDeg);
                                    }
                                    else
                                    {
                                        newState.MountSweepDeg = oldEmitterState.MountSweepDeg;
                                        newState.FacingAngleDeg = ShieldMath.ClampTurretBearing(
                                            oldEmitterState.FacingAngleDeg,
                                            newState.MountCenterDeg,
                                            newState.MountSweepDeg,
                                            newDef.ArcWidthDegrees,
                                            out _);
                                    }
                                }
                                else
                                {
                                    newState.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(oldEmitterState.FacingAngleDeg);
                                }

                                newState.MarkDirty();
                                ShieldEventHub.RaiseShieldStateChanged(newState);
                            }
                        }
                        return;
                    }

                    // Non-directional submarine shield swap (e.g., subshield_core_360 <-> subshield_phase_emp):
                    // preserve operational settings while keeping the new unit's full upgraded HP capacity.
                    if (ShieldStateStore.TryGet(oldItem, out var oldCoreState) && oldCoreState != null)
                    {
                        var newState = ShieldStateStore.GetOrCreate(newItem);
                        if (newState != null)
                        {
                            newState.IsEnabled = oldCoreState.IsEnabled;
                            newState.FocusMode = oldCoreState.FocusMode && newDef.SupportsFocusMode;
                            newState.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(oldCoreState.FacingAngleDeg);
                            newState.RechargeRatePct = oldCoreState.RechargeRatePct;
                            newState.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(newState);
                        }
                    }
                    return;
                }

                // Case 2: Directional shield emitter -> vanilla turret / hardpoint (uninstall preserves original cutout!)
                if (ShieldDefinitions.TryGet(oldItem, out var oldDef) &&
                    oldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    var newTurret = newItem.GetComponent<Turret>();
                    if (newTurret != null && ShieldStateStore.TryGet(oldItem, out var oldState) && oldState != null)
                    {
                        float center = oldState.MountCenterDeg;
                        float sweep = oldState.MountSweepDeg;
                        if (!oldState.HasExplicitMountLimits)
                        {
                            GetTurretMountLimits(oldState, out center, out sweep, out _, out _);
                        }
                        ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out float minCw, out float maxCw);
                        newTurret.RotationLimits = new Vector2(minCw, maxCw);
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"HandleItemReplaced transfer error: {ex.Message}");
            }
        }

        /// <summary>Returns the finite local projection radius (px) for a turret-mounted or retrofit directional shield.</summary>
        public static float GetTurretLocalRadiusPx(ShieldDefinition? def)
        {
            if (def == null) { return 360f; }
            if (float.IsFinite(def.RadiusPx) && def.RadiusPx > 1f) { return def.RadiusPx; }
            if (def.Identifier.Equals(ShieldDefinitions.IdTurretShieldAddonSmall, StringComparison.OrdinalIgnoreCase)) { return 320f; }
            if (def.Identifier.Equals(ShieldDefinitions.IdTurretShieldAddonLarge, StringComparison.OrdinalIgnoreCase)) { return 440f; }
            if (def.Identifier.Equals(ShieldDefinitions.IdSubEmitterLarge, StringComparison.OrdinalIgnoreCase)) { return 500f; }
            if (def.Identifier.Equals(ShieldDefinitions.IdSubRetrofitSmall, StringComparison.OrdinalIgnoreCase)) { return 300f; }
            if (def.Identifier.Equals(ShieldDefinitions.IdSubRetrofitLarge, StringComparison.OrdinalIgnoreCase)) { return 440f; }
            return 360f;
        }

        /// <summary>
        /// Returns the unified world-space (+X right, +Y up) origin of a directional turret or retrofit shield.
        /// For weapon turrets carrying an initialized <see cref="Turret"/> component, returns the exact barrel trunnion
        /// world position (<see cref="Turret.GetTransformedBarrelWorldPosition"/>, the world-space mirror of client
        /// <c>Turret.GetDrawPos()</c>) so rendered arcs and gameplay hitboxes share one pixel-accurate center on both
        /// Client and DedicatedServer. Falls back cleanly to <c>item.WorldPosition</c> for non-turret emitters,
        /// fixed retrofits, or uninitialized test mocks.
        /// </summary>
        public static Vector2 GetTurretShieldOriginWorldPos(Item? item, Turret? turret = null)
        {
            if (item == null || item.Removed) { return Vector2.Zero; }

            Turret? t = turret ?? item.GetComponent<Turret>();
            if (t != null &&
                t.Item != null &&
                item.Rect.Width > 0 &&
                item.Rect.Height > 0 &&
                (t.BarrelPos != Vector2.Zero || t.TransformedBarrelPos != Vector2.Zero))
            {
                try
                {
                    Vector2 worldPivot = t.GetTransformedBarrelWorldPosition();
                    if (float.IsFinite(worldPivot.X) && float.IsFinite(worldPivot.Y))
                    {
                        return worldPivot;
                    }
                }
                catch
                {
                    // Safe fallback when Turret internals are uninitialized in headless unit tests
                }
            }

            return item.WorldPosition;
        }

        internal static void InvalidateHullCorridorCache(Item? item)
        {
            if (item != null)
            {
                _hullCorridorCache.Remove(item);
            }
        }

        private static void ResolveHullSafeCorridor(
            ShieldRuntimeState state,
            float rawCenterDeg,
            float rawSweepDeg,
            float localRadiusPx,
            Turret? hostTurret,
            out float safeCenterDeg,
            out float safeSweepDeg)
        {
            safeCenterDeg = ShieldMath.NormalizeAngleDeg(rawCenterDeg);
            safeSweepDeg = float.IsFinite(rawSweepDeg) ? Math.Clamp(rawSweepDeg, 10f, 360f) : 180f;

            Item? item = state.Item;
            Submarine? sub = item?.Submarine;
            var allHulls = Hull.HullList;
            if (item == null || item.Removed || sub == null || sub.Removed || allHulls == null || allHulls.Count == 0)
            {
                return;
            }

            Vector2 originWorld = GetTurretShieldOriginWorldPos(item, hostTurret);
            Vector2 originSubLocal = originWorld - sub.Position;
            if (!float.IsFinite(originSubLocal.X) || !float.IsFinite(originSubLocal.Y))
            {
                return;
            }

            bool flippedX = sub.FlippedX;
            int hullListCount = allHulls.Count;
            if (_hullCorridorCache.TryGetValue(item, out var cached) &&
                ReferenceEquals(cached.Sub, sub) &&
                cached.FlippedX == flippedX &&
                cached.HullCount == hullListCount &&
                MathF.Abs(cached.RawCenterDeg - safeCenterDeg) <= 0.05f &&
                MathF.Abs(cached.RawSweepDeg - safeSweepDeg) <= 0.05f &&
                MathF.Abs(cached.LocalRadiusPx - localRadiusPx) <= 0.5f &&
                Vector2.DistanceSquared(cached.OriginSubLocal, originSubLocal) <= 1.0f)
            {
                safeCenterDeg = cached.SafeCenterDeg;
                safeSweepDeg = cached.SafeSweepDeg;
                return;
            }

            int subHullCount = 0;
            for (int i = 0; i < hullListCount; i++)
            {
                var h = allHulls[i];
                if (h != null && !h.Removed && ReferenceEquals(h.Submarine, sub) && h.Rect.Width > 0 && h.Rect.Height > 0)
                {
                    subHullCount++;
                }
            }

            if (subHullCount > 0)
            {
                Span<Rectangle> subHulls = subHullCount <= 64
                    ? stackalloc Rectangle[subHullCount]
                    : new Rectangle[subHullCount];
                int idx = 0;
                for (int i = 0; i < hullListCount && idx < subHullCount; i++)
                {
                    var h = allHulls[i];
                    if (h != null && !h.Removed && ReferenceEquals(h.Submarine, sub) && h.Rect.Width > 0 && h.Rect.Height > 0)
                    {
                        subHulls[idx++] = h.Rect;
                    }
                }

                bool isLarge = state.IsTurretAddon
                    ? state.TurretAddon == TurretAddonTier.Large
                    : (localRadiusPx >= 420f || (state.ShieldDef != null && state.ShieldDef.MaxHp >= 1500f));
                float bandWidth = isLarge ? 48f : 34f;
                float outerFeather = isLarge ? 24f : 18f;
                float innerRadiusPx = Math.Max(24f, localRadiusPx - bandWidth);
                float outerRadiusPx = localRadiusPx + outerFeather;

                ShieldMath.ComputeHullSafeAngularCorridor(
                    originSubLocal,
                    innerRadiusPx,
                    outerRadiusPx,
                    safeCenterDeg,
                    safeSweepDeg,
                    subHulls.Slice(0, idx),
                    out float narrowedCenterDeg,
                    out float narrowedSweepDeg);

                safeCenterDeg = narrowedCenterDeg;
                safeSweepDeg = narrowedSweepDeg;
            }

            var entry = _hullCorridorCache.GetOrCreateValue(item);
            entry.Sub = sub;
            entry.OriginSubLocal = originSubLocal;
            entry.RawCenterDeg = ShieldMath.NormalizeAngleDeg(rawCenterDeg);
            entry.RawSweepDeg = float.IsFinite(rawSweepDeg) ? Math.Clamp(rawSweepDeg, 10f, 360f) : 180f;
            entry.LocalRadiusPx = localRadiusPx;
            entry.FlippedX = flippedX;
            entry.HullCount = hullListCount;
            entry.SafeCenterDeg = safeCenterDeg;
            entry.SafeSweepDeg = safeSweepDeg;
        }

        /// <summary>
        /// Synchronizes a turret-mounted Bastion shield's mount limits and live facing bearing from
        /// the host weapon's <see cref="Turret.RotationLimits"/> and <see cref="Turret.BarrelRotation"/>,
        /// edge-clamping the resolved arc strictly inside the exterior hull-safe corridor via
        /// <see cref="ShieldMath.ResolveTurretArc"/> so neither gameplay hitboxes nor visuals enter the hull.
        /// Works identically on Singleplayer, Server, and Multiplayer clients (including post-<c>Submarine.FlipX</c>).
        /// </summary>
        public static void SyncTurretAddonGeometry(ShieldRuntimeState? state, Turret? turret)
        {
            if (state == null || turret == null) { return; }

            Vector2 limits = turret.RotationLimits;
            if (float.IsFinite(limits.X) && float.IsFinite(limits.Y) &&
                MathF.Abs(limits.Y - limits.X) >= 1.0f)
            {
                ShieldMath.ConvertTurretRotationLimitsToWorld(
                    limits.X,
                    limits.Y,
                    out float mountCenterDeg,
                    out float mountSweepDeg);
                state.MountCenterDeg = mountCenterDeg;
                state.MountSweepDeg = mountSweepDeg;
                state.HasExplicitMountLimits = true;
            }

            if (float.IsFinite(turret.BarrelRotation))
            {
                float barrelWorldDeg = ShieldMath.NormalizeAngleDeg(-MathHelper.ToDegrees(turret.BarrelRotation));
                float localRadiusPx = GetTurretLocalRadiusPx(state.ShieldDef);
                ResolveHullSafeCorridor(
                    state,
                    state.MountCenterDeg,
                    state.MountSweepDeg,
                    localRadiusPx,
                    turret,
                    out float safeCenterDeg,
                    out float safeSweepDeg);
                float desiredArcDeg = state.ShieldDef != null ? state.ShieldDef.ArcWidthDegrees : 75f;
                ShieldMath.ResolveTurretArc(
                    barrelWorldDeg,
                    safeCenterDeg,
                    safeSweepDeg,
                    desiredArcDeg,
                    out float resolvedCenterDeg,
                    out _);
                state.FacingAngleDeg = resolvedCenterDeg;
            }
        }

        /// <summary>
        /// Resolves (and lazily caches) the physical mount center, legal exterior hull-safe sweep width,
        /// effective arc width, and turret-local shield radius for <paramref name="state"/>.
        /// For pre-placed turrets or legacy saves lacking explicit limits, derives outward orientation from the
        /// nearest outer hull structure normal (falling back to retrofit wall rotation or submarine radial vector).
        /// </summary>
        public static void GetTurretMountLimits(
            ShieldRuntimeState? state,
            out float mountCenterDeg,
            out float mountSweepDeg,
            out float effectiveArcDeg,
            out float localRadiusPx)
        {
            if (state == null || state.ShieldDef == null)
            {
                mountCenterDeg = 90f;
                mountSweepDeg = 180f;
                effectiveArcDeg = 90f;
                localRadiusPx = 360f;
                return;
            }

            var def = state.ShieldDef;
            localRadiusPx = GetTurretLocalRadiusPx(def);

            Turret? hostTurret = null;
            if (state.IsTurretAddon && state.Item != null && !state.Item.Removed)
            {
                hostTurret = state.Item.GetComponent<Turret>();
                if (hostTurret != null)
                {
                    SyncTurretAddonGeometry(state, hostTurret);
                }
            }

            if (def.Category != ShieldCategory.SubmarineDirectional)
            {
                mountCenterDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg);
                mountSweepDeg = 360f;
                effectiveArcDeg = ShieldMath.ComputeEffectiveArcWidthDeg(def, state.FocusMode);
                return;
            }

            bool fixedOnly = !def.SupportsSteering;
            float fixedArcDeg = Math.Clamp(def.ArcWidthDegrees, 5f, 360f);

            if (!state.HasExplicitMountLimits)
            {
                float defaultSweep = fixedOnly
                    ? fixedArcDeg
                    : (def.DefaultSweepDegrees > 1f
                        ? Math.Clamp(def.DefaultSweepDegrees, 10f, 360f)
                        : 180f);
                var item = state.Item;
                bool isRetrofit = !string.IsNullOrEmpty(def.Mount) &&
                    def.Mount.Equals("ExteriorRetrofit", StringComparison.OrdinalIgnoreCase);
                bool isUnmountedRetrofit = isRetrofit &&
                    (item == null || item.ParentInventory != null ||
                     (item.GetComponent<Holdable>() is { Attached: false }));

                if (item == null || item.Removed || isUnmountedRetrofit)
                {
                    mountCenterDeg = ShieldMath.NormalizeAngleDeg(state.MountCenterDeg);
                    mountSweepDeg = defaultSweep;
                    effectiveArcDeg = fixedOnly
                        ? fixedArcDeg
                        : ShieldMath.ComputeEffectiveTurretArc(def.ArcWidthDegrees, mountSweepDeg);
                    return;
                }

                float derivedCenter = DeriveMountCenterDeg(item, isRetrofit);
                state.MountCenterDeg = derivedCenter;
                state.MountSweepDeg = defaultSweep;
                state.HasExplicitMountLimits = true;

                if (fixedOnly)
                {
                    if (Math.Abs(ShieldMath.DeltaAngleDeg(state.FacingAngleDeg, derivedCenter)) > 0.05f)
                    {
                        state.FacingAngleDeg = derivedCenter;
                        if (AegisShieldsMod.IsAuthoritative)
                        {
                            state.MarkDirty();
                        }
                    }
                }
                else
                {
                    float clampedFacing = ShieldMath.ClampTurretBearing(
                        state.FacingAngleDeg,
                        state.MountCenterDeg,
                        state.MountSweepDeg,
                        def.ArcWidthDegrees,
                        out bool wasClamped);
                    if (wasClamped)
                    {
                        state.FacingAngleDeg = clampedFacing;
                        if (AegisShieldsMod.IsAuthoritative)
                        {
                            state.MarkDirty();
                        }
                    }
                }
            }

            float rawCenterDeg = ShieldMath.NormalizeAngleDeg(state.MountCenterDeg);
            if (fixedOnly)
            {
                if (Math.Abs(ShieldMath.DeltaAngleDeg(state.FacingAngleDeg, rawCenterDeg)) > 0.05f ||
                    Math.Abs(state.MountSweepDeg - fixedArcDeg) > 0.05f)
                {
                    state.FacingAngleDeg = rawCenterDeg;
                    state.MountSweepDeg = fixedArcDeg;
                    if (AegisShieldsMod.IsAuthoritative)
                    {
                        state.MarkDirty();
                    }
                }

                ResolveHullSafeCorridor(
                    state,
                    rawCenterDeg,
                    fixedArcDeg,
                    localRadiusPx,
                    hostTurret,
                    out mountCenterDeg,
                    out mountSweepDeg);
                effectiveArcDeg = ShieldMath.ComputeEffectiveTurretArc(fixedArcDeg, mountSweepDeg);
                return;
            }

            float rawSweepDeg = Math.Clamp(state.MountSweepDeg, 10f, 360f);
            ResolveHullSafeCorridor(
                state,
                rawCenterDeg,
                rawSweepDeg,
                localRadiusPx,
                hostTurret,
                out mountCenterDeg,
                out mountSweepDeg);
            effectiveArcDeg = ShieldMath.ComputeEffectiveTurretArc(def.ArcWidthDegrees, mountSweepDeg);
        }

        private static float DeriveMountCenterDeg(Item item, bool isRetrofit)
        {
            try
            {
                if (Patches.ExteriorMountPatches.TryFindNearestOuterHullStructure(
                    item.WorldPosition,
                    item.Submarine?.TeamID,
                    220f,
                    out _,
                    out _,
                    out Vector2 outwardNormal) &&
                    outwardNormal.LengthSquared() > 0.01f)
                {
                    return ShieldMath.VectorToAngleDeg(outwardNormal);
                }
            }
            catch
            {
                // Safe fallback when Structure.WallList is unavailable (e.g. headless tests)
            }

            if (isRetrofit)
            {
                return ShieldMath.NormalizeAngleDeg(90f - item.Rotation);
            }

            if (item.Submarine != null &&
                ShieldMath.TryGetSubmarineCenter(item.Submarine, out Vector2 envCenter))
            {
                Vector2 radial = item.WorldPosition - envCenter;
                if (radial.LengthSquared() > 4f)
                {
                    return ShieldMath.VectorToAngleDeg(radial);
                }
            }

            return item.FlippedY ? 270f : ShieldMath.NormalizeAngleDeg(90f - item.Rotation);
        }

        internal static float ClampFacingForShield(ShieldRuntimeState? state, float desiredDeg)
        {
            float norm = ShieldMath.NormalizeAngleDeg(desiredDeg);
            if (state?.ShieldDef != null && state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
            {
                GetTurretMountLimits(state, out float mountCenter, out float mountSweep, out _, out _);
                return ShieldMath.ClampTurretBearing(norm, mountCenter, mountSweep, state.ShieldDef.ArcWidthDegrees, out _);
            }
            return norm;
        }

#if CLIENT
        private void TickClient(float dt)
        {
            if (AegisShieldsMod.IsAuthoritative || dt <= 0f) { return; }

            // Lightweight client-side breach scan (10 Hz) so Gap.GetWaterFlowFromOutside prediction,
            // world lattices, Console MiniMap markers, and Breach-Seal status match server deterministically.
            double now = Timing.TotalTime;
            if (now - _lastClientBreachScanTime >= 0.10)
            {
                _lastClientBreachScanTime = now;
                ScanSealedBreachGaps();
            }

            // Mirror Powered.IsActive on MP clients so isolated inline-capacitor shields don't display
            // "Insufficient Power" while active.
            var subs = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subs.Count; i++)
            {
                SyncClientPoweredActive(subs[i]);
            }
            var seals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < seals.Count; i++)
            {
                SyncClientPoweredActive(seals[i]);
            }
        }

        private static void SyncClientPoweredActive(ShieldRuntimeState? st)
        {
            if (st?.Item == null || st.Item.Removed) { return; }
            if (st.IsTurretAddon)
            {
                // Keep client turret shield bearing synced at 60 FPS with host Turret.BarrelRotation;
                // NEVER touch Turret.IsActive!
                var hostTurret = st.Item.GetComponent<Turret>();
                if (hostTurret != null)
                {
                    SyncTurretAddonGeometry(st, hostTurret);
                }
                return;
            }
            bool mounted = st.Item.Submarine != null && ShieldManagerHelpers.IsItemMounted(st.Item);
            SyncAttachableAllowSwapping(st.Item, mounted);
            SyncBreachSealController(st.Item, mounted, st.IsEnabled, syncNetworkEvent: false);
            var powered = GetPrimaryPowered(st.Item);
            if (powered == null) { return; }
            bool shouldBeActive = st.IsEnabled && !st.IsInterferenceDisabled && mounted && st.Item.Condition > 0.1f;
            if (powered.IsActive != shouldBeActive)
            {
                powered.IsActive = shouldBeActive;
            }
        }
#endif

        // ---- Server Tick ----

        private void TickServer(float dt)
        {
            if (!AegisShieldsMod.IsAuthoritative || dt <= 0f) { return; }

            if (_pendingTurretModuleReturns.Count > 0)
            {
                FlushPendingTurretModuleReturns();
            }

            double now = Timing.TotalTime;
            if (now - _lastScanTime >= 0.5)
            {
                _lastScanTime = now;
                ScanSubmarineItems();
            }

            bool emitSignals = now - _lastSignalEmitTime >= 0.2;
            if (emitSignals)
            {
                _lastSignalEmitTime = now;
            }

            // Pre-scan open breaches so Breach-Seal units have exact ActiveSealedBreachCount during TickSubShield
            ScanSealedBreachGaps();

            // Enforce Submarine 360° Field Interference (max 1 active 360° Core per sub/outpost unless AllowDouble360Stacking)
            UpdateSubmarineCoreInterference();

            var subShields = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subShields.Count; i++)
            {
                var st = subShields[i];
                if (st?.Item == null || st.Item.Removed) { continue; }
                TickSubShield(st, dt, now, emitSignals);
            }

            var breachSeals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < breachSeals.Count; i++)
            {
                var st = breachSeals[i];
                if (st?.Item == null || st.Item.Removed) { continue; }
                TickSubShield(st, dt, now, emitSignals);
            }

            ApplyBreachSealPressureAndRepulsion(dt);
            TickSubmarineRimRepulsion(dt, now);
            TickCrushDepthBuffers(dt, now);

            if (emitSignals)
            {
                TickConsoles();
            }
        }

        private void ScanSubmarineItems()
        {
            var items = Item.ItemList;
            if (items == null) { return; }

            _trackedConsoles.Clear();

            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || item.Removed) { continue; }

                string? id = item.Prefab?.Identifier.Value;
                if (string.IsNullOrEmpty(id)) { continue; }

                if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
                {
                    _trackedConsoles.Add(item);
                    EnsureInitialConsoleUi(item);
                    continue;
                }

                if (ShieldDefinitions.TryGet(item, out var def) && def.IsSubmarine)
                {
                    bool isTurretAddon = ShieldStateStore.IsTurretShieldAddon(item);
                    bool mounted = item.Submarine != null && ShieldManagerHelpers.IsItemMounted(item);
                    if (!isTurretAddon)
                    {
                        SyncAttachableAllowSwapping(item, mounted);
                    }
                    var state = ShieldStateStore.GetOrCreate(item);
                    if (state != null)
                    {
                        if (!isTurretAddon)
                        {
                            SyncBreachSealController(item, mounted, state.IsEnabled, syncNetworkEvent: false);
                        }
                        if (def.Category == ShieldCategory.SubmarineDirectional && (!state.HasExplicitMountLimits || isTurretAddon))
                        {
                            GetTurretMountLimits(state, out _, out _, out _, out _);
                        }
                        if (!_capacitorCache.TryGetValue(item, out var binding))
                        {
                            binding = new CapacitorBinding();
                            _capacitorCache[item] = binding;
                        }
                        ResolveCapacitorBinding(item, binding);
                    }
                }
            }

            // Prune stale power-demand, capacitor, pulse, trigger & telemetry caches directly against removed items
            PruneRemovedItemKeys(_capacitorCache);
            PruneRemovedItemKeys(_livePowerDemandKw);
            PruneRemovedItemKeys(_lastSyncedTelemetryKw);
            PruneRemovedItemKeys(_lastSyncedTelemetryCapPct);
            PruneRemovedItemKeys(_lastSyncedBreachCount);
            PruneRemovedItemKeys(_hitPulseUntil);
            PruneRemovedItemKeys(_lastToggleSignalTime);
            PruneRemovedItemKeys(_coreEnableStartTime);
            PruneRemovedItemKeys(_periscopeTriggerStates);
            if (_turretBrownoutLatched.Count > 0)
            {
                _staleItemScratch.Clear();
                foreach (var latchedItem in _turretBrownoutLatched)
                {
                    if (latchedItem == null || latchedItem.Removed || !ShieldStateStore.IsTurretShieldAddon(latchedItem))
                    {
                        _staleItemScratch.Add(latchedItem!);
                    }
                }
                for (int i = 0; i < _staleItemScratch.Count; i++)
                {
                    _turretBrownoutLatched.Remove(_staleItemScratch[i]);
                }
                _staleItemScratch.Clear();
            }
        }

        private static void PruneRemovedItemKeys<TValue>(Dictionary<Item, TValue> dict)
        {
            if (dict.Count == 0) { return; }
            _staleItemScratch.Clear();
            foreach (var kvp in dict)
            {
                if (kvp.Key == null || kvp.Key.Removed)
                {
                    _staleItemScratch.Add(kvp.Key!);
                }
            }
            for (int i = 0; i < _staleItemScratch.Count; i++)
            {
                dict.Remove(_staleItemScratch[i]);
            }
            _staleItemScratch.Clear();
        }

        /// <summary>
        /// Interference priority for full-360° submarine cores:
        /// Heavy EMP-Hardened Core (<see cref="ShieldCategory.SubmarinePhaseEmp"/>) = 2 &gt;
        /// Base 360° Core (<see cref="ShieldCategory.Submarine360"/>) = 1; all other categories = 0 (exempt).
        /// </summary>
        public static int GetSubmarineCoreInterferencePriority(ShieldDefinition? def)
        {
            if (def == null) { return 0; }
            if (def.Category == ShieldCategory.SubmarinePhaseEmp) { return 2; }
            if (def.Category == ShieldCategory.Submarine360) { return 1; }
            return 0;
        }

        /// <summary>
        /// Pure testable helper implementing Submarine 360° Field Interference:
        /// enforces max 1 active 360° Core per submarine/outpost when <paramref name="allowDouble360"/> is false
        /// (Heavy Core priority 2 &gt; Base Core priority 1; equal-priority ties broken deterministically by lowest Item.ID).
        /// </summary>
        public static void EvaluateSubmarineCoreStacking(
            IReadOnlyList<ShieldRuntimeState> coresOnSub,
            bool allowDouble360,
            out ShieldRuntimeState? disabledCore)
        {
            disabledCore = null;
            if (coresOnSub == null || coresOnSub.Count == 0) { return; }

            if (allowDouble360 || coresOnSub.Count == 1)
            {
                for (int i = 0; i < coresOnSub.Count; i++)
                {
                    if (coresOnSub[i] != null)
                    {
                        coresOnSub[i].IsInterferenceDisabled = false;
                    }
                }
                return;
            }

            ShieldRuntimeState? winner = null;
            int winnerPriority = -1;
            ushort winnerId = ushort.MaxValue;

            for (int i = 0; i < coresOnSub.Count; i++)
            {
                var st = coresOnSub[i];
                if (st == null || !st.IsEnabled) { continue; }
                int prio = GetSubmarineCoreInterferencePriority(st.ShieldDef);
                if (prio <= 0) { continue; }

                ushort id = st.Item?.ID ?? ushort.MaxValue;
                if (winner == null || prio > winnerPriority || (prio == winnerPriority && id < winnerId))
                {
                    winner = st;
                    winnerPriority = prio;
                    winnerId = id;
                }
            }

            for (int i = 0; i < coresOnSub.Count; i++)
            {
                var st = coresOnSub[i];
                if (st == null) { continue; }
                if (winner != null && !ReferenceEquals(st, winner) && st.IsEnabled &&
                    GetSubmarineCoreInterferencePriority(st.ShieldDef) > 0)
                {
                    st.IsInterferenceDisabled = true;
                    disabledCore = st;
                }
                else
                {
                    st.IsInterferenceDisabled = false;
                }
            }
        }

        private void UpdateSubmarineCoreInterference()
        {
            var subShields = ShieldStateStore.ActiveSubShields;
            if (subShields.Count == 0) { return; }

            _interferenceSubsScratch.Clear();
            for (int i = 0; i < subShields.Count; i++)
            {
                var st = subShields[i];
                var item = st?.Item;
                if (st == null || item == null || item.Removed) { continue; }

                if (GetSubmarineCoreInterferencePriority(st.ShieldDef) <= 0)
                {
                    if (st.IsInterferenceDisabled)
                    {
                        st.IsInterferenceDisabled = false;
                        st.MarkDirty();
                    }
                    continue;
                }

                Submarine? sub = item.Submarine;
                bool eligible = sub != null && !sub.Removed && ShieldManagerHelpers.IsItemMounted(item) && item.Condition > 0.1f;
                if (!eligible)
                {
                    if (st.IsInterferenceDisabled)
                    {
                        st.IsInterferenceDisabled = false;
                        st.MarkDirty();
                    }
                    continue;
                }

                bool seen = false;
                for (int s = 0; s < _interferenceSubsScratch.Count; s++)
                {
                    if (ReferenceEquals(_interferenceSubsScratch[s], sub))
                    {
                        seen = true;
                        break;
                    }
                }
                if (!seen)
                {
                    _interferenceSubsScratch.Add(sub!);
                }
            }

            bool allowDouble360 = ShieldDefinitions.Settings.AllowDouble360Stacking;
            for (int s = 0; s < _interferenceSubsScratch.Count; s++)
            {
                Submarine sub = _interferenceSubsScratch[s];
                _subCoreStackScratch.Clear();

                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    var item = st?.Item;
                    if (st == null || item == null || item.Removed || !ReferenceEquals(item.Submarine, sub)) { continue; }
                    if (GetSubmarineCoreInterferencePriority(st.ShieldDef) <= 0) { continue; }
                    if (!ShieldManagerHelpers.IsItemMounted(item) || item.Condition <= 0.1f) { continue; }
                    _subCoreStackScratch.Add(st);
                }

                if (_subCoreStackScratch.Count == 0) { continue; }

                // Snapshot previous flags in a 32-bit mask to detect transitions cleanly without allocations
                uint prevMask = 0;
                for (int i = 0; i < _subCoreStackScratch.Count && i < 32; i++)
                {
                    if (_subCoreStackScratch[i].IsInterferenceDisabled)
                    {
                        prevMask |= 1u << i;
                    }
                }

                EvaluateSubmarineCoreStacking(_subCoreStackScratch, allowDouble360, out _);

                for (int i = 0; i < _subCoreStackScratch.Count; i++)
                {
                    var st = _subCoreStackScratch[i];
                    bool prevDisabled = i < 32 && (prevMask & (1u << i)) != 0;
                    if (prevDisabled != st.IsInterferenceDisabled)
                    {
                        if (st.IsInterferenceDisabled && st.ShieldDef.BufferCrushDepth)
                        {
                            RefreshCrushBufferStatus(sub);
                        }
                        st.MarkDirty();
                        ShieldEventHub.RaiseShieldStateChanged(st);
                    }
                }
            }

            _subCoreStackScratch.Clear();
            _interferenceSubsScratch.Clear();
        }

        private void TickSubShield(ShieldRuntimeState state, float dt, double now, bool emitSignals)
        {
            var item = state.Item;
            var def = state.ShieldDef;
            var rules = ShieldDefinitions.GlobalRules;
            var settings = ShieldDefinitions.Settings;

            // Enforce Focus & Fixed-Mode capability invariants defensively
            if (!def.SupportsFocusMode && state.FocusMode)
            {
                state.FocusMode = false;
                state.MarkDirty();
            }
            if (def.Category == ShieldCategory.SubmarineDirectional && !def.SupportsFixedMode && state.FixedMode)
            {
                state.FixedMode = false;
                state.MarkDirty();
            }

            bool isTurretAddon = state.IsTurretAddon;
            Turret? hostTurret = isTurretAddon ? item.GetComponent<Turret>() : null;
            if (isTurretAddon && hostTurret != null)
            {
                SyncTurretAddonGeometry(state, hostTurret);
            }

            // Check mount validity: if holdable & attachable, must be attached (never active while carried/in crate)
            bool mounted = item.Submarine != null && ShieldManagerHelpers.IsItemMounted(item);
            if (!isTurretAddon)
            {
                SyncAttachableAllowSwapping(item, mounted);
                SyncBreachSealController(item, mounted, state.IsEnabled, syncNetworkEvent: false);
            }

            // Read Shipyard upgrade levels (MapEntity.GetUpgrade(Identifier), plus unified shieldgenerators for turret add-ons)
            int capLevel = GetUpgradeLevel(item, UpgradeIdentCapacity);
            int rechargeLevel = GetUpgradeLevel(item, UpgradeIdentRecharge);
            int effLevel = GetUpgradeLevel(item, UpgradeIdentEfficiency);
            int hardeningLevel = GetUpgradeLevel(item, UpgradeIdentHardening);

            // Crafted Quality (+5%/+10%/+15%) stacks multiplicatively with Outpost Shipyard upgrades.
            int effectiveQuality = ShieldDefinitions.GetEffectiveQuality(state);
            float effectiveMaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, hasFulguriumCell: false, capacityUpgradeLevel: capLevel, itemQuality: effectiveQuality);

            if (Math.Abs(state.MaxHp - effectiveMaxHp) > 0.5f)
            {
                float ratio = state.MaxHp > 1f ? Math.Clamp(state.CurrentHp / state.MaxHp, 0f, 1f) : 1f;
                state.MaxHp = effectiveMaxHp;
                state.CurrentHp = Math.Clamp(effectiveMaxHp * ratio, 0f, effectiveMaxHp);
                state.MarkDirty();
            }

            state.IsUnderwater = item.CurrentHull == null || item.InWater;

            // Sync primary Powered.IsActive so turned-OFF or interference-disabled shields draw 0 kW and show no InsufficientPower warning (Bug 2C).
            // NEVER mutate Turret.IsActive on turret-mounted Bastion shields (Turret.IsActive drives barrel rotation & reload!).
            bool broken = item.Condition <= 0.1f;
            var powered = isTurretAddon ? null : GetPrimaryPowered(item);
            if (powered != null)
            {
                powered.IsActive = state.IsEnabled && !state.IsInterferenceDisabled && mounted && !broken;
            }

            // Step Hybrid T3 periscope trigger_in state machine (quick tap while ON -> OFF; hold >= 0.45 s -> Overcharge)
            if (_periscopeTriggerStates.TryGetValue(item, out var trigState))
            {
                bool isEnabled = state.IsEnabled;
                bool overcharge = state.OverchargeMode;
                bool trigChanged = StepPeriscopeTriggerTick(
                    ref trigState,
                    now,
                    def.SupportsOvercharge,
                    ref isEnabled,
                    ref overcharge);

                if (!trigState.TriggerHeld)
                {
                    _periscopeTriggerStates.Remove(item);
                }
                else
                {
                    _periscopeTriggerStates[item] = trigState;
                }

                if (trigChanged)
                {
                    bool prevEnabled = state.IsEnabled;
                    state.IsEnabled = isEnabled;
                    state.OverchargeMode = overcharge;
                    if (!state.IsEnabled && def.BufferCrushDepth)
                    {
                        RefreshCrushBufferStatus(item.Submarine);
                    }
                    if (prevEnabled != state.IsEnabled)
                    {
                        EmitAuthoritativeToggleCue(item);
                    }
                    state.MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(state);
                    SyncConsolesOnSubmarine(item.Submarine);
                }
            }

            // Read cached direct inline & linked capacitors (ignore broken or output-disabled capacitors)
            CapacitorBinding capBinding = GetCachedCapacitorBinding(item);
            PowerContainer? inlineCap = IsUsableCapacitor(capBinding.InlineCap) ? capBinding.InlineCap : null;
            PowerContainer? linkedCap = IsUsableCapacitor(capBinding.LinkedCap) ? capBinding.LinkedCap : null;
            // Immediate multi-capacitor bank failover when the active linked capacitor runs dry mid-scan window
            if (linkedCap != null && linkedCap.Charge <= LinkedCapacitorMinCharge)
            {
                ResolveCapacitorBinding(item, capBinding);
                inlineCap = IsUsableCapacitor(capBinding.InlineCap) ? capBinding.InlineCap : null;
                linkedCap = IsUsableCapacitor(capBinding.LinkedCap) ? capBinding.LinkedCap : null;
            }
            PowerContainer? displayCap = inlineCap ?? linkedCap;

            float capPct = -1f;
            bool hasTurretConnectedCap = false;
            float turretCapEfficiency = 1.0f;
            bool gridPowered;

            if (isTurretAddon && hostTurret != null)
            {
                InspectTurretPowerFeed(
                    hostTurret,
                    out float totalCapCharge,
                    out float totalCapCapacity,
                    out turretCapEfficiency,
                    out hasTurretConnectedCap);

                if (hasTurretConnectedCap && totalCapCapacity > 0.001f)
                {
                    capPct = Math.Clamp((totalCapCharge / totalCapCapacity) * 100f, 0f, 100f);
                }
                else if (displayCap != null && displayCap.Capacity > 0.001f)
                {
                    capPct = Math.Clamp((displayCap.Charge / displayCap.Capacity) * 100f, 0f, 100f);
                }

                state.LinkedCapacitorChargePct = capPct;
                state.LastVoltage = hostTurret.Voltage;

                if (hasTurretConnectedCap)
                {
                    bool hasGrid = hostTurret.powerIn?.Grid != null;
                    float reengageMin = Math.Min(0.40f, totalCapCapacity * 0.03f);
                    if (_turretBrownoutLatched.Contains(item))
                    {
                        if (hasGrid && totalCapCharge >= reengageMin)
                        {
                            _turretBrownoutLatched.Remove(item);
                            gridPowered = true;
                        }
                        else
                        {
                            gridPowered = false;
                        }
                    }
                    else if (!hasGrid || totalCapCharge <= LinkedCapacitorMinCharge)
                    {
                        if (state.IsEnabled)
                        {
                            _turretBrownoutLatched.Add(item);
                        }
                        gridPowered = false;
                    }
                    else
                    {
                        gridPowered = true;
                    }
                }
                else
                {
                    // Turret wired directly to a Reactor/Junction Box grid (no Supercapacitor):
                    // unconditional load assertion below energizes isolated capacitors/relays cleanly.
                    bool hasGrid = hostTurret.powerIn?.Grid != null;
                    gridPowered = hasGrid && hostTurret.Voltage >= 0.4f;
                }
            }
            else
            {
                if (displayCap != null && displayCap.Capacity > 0.001f)
                {
                    capPct = Math.Clamp((displayCap.Charge / displayCap.Capacity) * 100f, 0f, 100f);
                }
                state.LinkedCapacitorChargePct = capPct;
                state.LastVoltage = powered != null ? powered.Voltage : 0f;
                bool prevZeroLoad = !_livePowerDemandKw.TryGetValue(item, out float prevLoadKw) || prevLoadKw <= 0.1f;
                bool inlineCapColdStart = state.IsEnabled &&
                                          prevZeroLoad &&
                                          inlineCap != null &&
                                          inlineCap.Charge > LinkedCapacitorMinCharge &&
                                          powered?.powerIn?.Grid != null;
                gridPowered = powered == null ||
                              powered.Voltage >= Math.Max(0.1f, powered.MinVoltage) ||
                              powered.HasPower ||
                              inlineCapColdStart;
            }

            bool hasLinkedBackup = !isTurretAddon && linkedCap != null && linkedCap.Charge > LinkedCapacitorMinCharge;
            bool hasPower = mounted && !broken && state.IsEnabled && !state.IsInterferenceDisabled && (gridPowered || hasLinkedBackup);
            state.HasPower = hasPower;

            if (!mounted || broken || !state.IsEnabled || state.IsInterferenceDisabled)
            {
                _livePowerDemandKw[item] = 0f;
                _coreEnableStartTime.Remove(item);
                _turretBrownoutLatched.Remove(item);
                state.GridBrownoutTimer = 0f;
                state.LivePowerDemandKw = 0f;
                state.ActiveSealedBreachCount = 0;

                if (state.OverchargeMode)
                {
                    state.OverchargeMode = false;
                    state.MarkDirty();
                }

                // Slowly decay timers even while offline so reboot doesn't freeze forever
                if (state.LockoutTimer > 0f) { state.LockoutTimer = Math.Max(0f, state.LockoutTimer - dt * 0.5f); }
                if (state.EmpLockoutTimer > 0f) { state.EmpLockoutTimer = Math.Max(0f, state.EmpLockoutTimer - dt * 0.5f); }

                CheckTelemetryDirtyAndNotify(state, hpOrTimerChanged: false);
                if (emitSignals && !isTurretAddon) { EmitShieldOutputs(state, now, displayCap); }
                return;
            }

            // 1.5 s Soft-Start power ramp on 360° Shield Cores (20% -> 100% kW) prevents instant junction-box spikes
            float softStartMult = 1.0f;
            bool isCore360 = def.Category == ShieldCategory.Submarine360 || def.Category == ShieldCategory.SubmarinePhaseEmp;
            if (isCore360)
            {
                if (!_coreEnableStartTime.TryGetValue(item, out double enableStart))
                {
                    enableStart = now;
                    _coreEnableStartTime[item] = enableStart;
                }
                softStartMult = ShieldMath.ComputeCoreSoftStartMultiplier(now - enableStart, CoreSoftStartDurationSec);
            }

            // Compute recharge readiness & unified ShieldMath power demand (single source of truth)
            float rechargeSlider = Math.Clamp(state.RechargeRatePct, 0.10f, 1.0f);
            float rechargeRate = def.RechargeRate
                * ShieldMath.ComputeRechargeRateMultiplier(rechargeLevel, rules.UpgradeRechargeBonusPerLevel)
                * ShieldMath.SubmarineQualityMultiplier(effectiveQuality)
                * rechargeSlider;

            bool wantsRecharge = hasPower &&
                state.CurrentHp < state.MaxHp - 0.05f &&
                state.RechargeDelayTimer <= dt &&
                state.LockoutTimer <= dt &&
                state.EmpLockoutTimer <= dt;
            bool empDisruptedThisTick = state.EmpLockoutTimer > dt;

            float sustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                def,
                isEnabled: state.IsEnabled,
                isOperational: state.IsOperational,
                isRecharging: false,
                isCollapsed: state.IsCollapsed,
                isEmpDisrupted: empDisruptedThisTick,
                overchargeMode: state.OverchargeMode,
                rechargeRatePct: rechargeSlider,
                sealedBreachCount: state.ActiveSealedBreachCount,
                globalPowerScale: settings.SubShieldPowerScale,
                efficiencyUpgradeLevel: effLevel,
                focusMode: state.FocusMode) * softStartMult;

            float totalDemandKw = (wantsRecharge
                ? ShieldMath.ComputeSubmarinePowerDemandKw(
                    def,
                    isEnabled: state.IsEnabled,
                    isOperational: state.IsOperational,
                    isRecharging: true,
                    isCollapsed: state.IsCollapsed,
                    isEmpDisrupted: empDisruptedThisTick,
                    overchargeMode: state.OverchargeMode,
                    rechargeRatePct: rechargeSlider,
                    sealedBreachCount: state.ActiveSealedBreachCount,
                    globalPowerScale: settings.SubShieldPowerScale,
                    efficiencyUpgradeLevel: effLevel,
                    focusMode: state.FocusMode) * softStartMult
                : sustainKw);

            // Linked-capacitor brownout hysteresis latch: prevents 30 Hz reactor-grid voltage oscillation & JB fires
            // when dropping gridKw=0 immediately raises grid voltage back above MinVoltage on the next tick.
            // Note: Barotrauma's Auto-Reactor matches grid.Power == grid.Load in steady state, so healthy grid
            // recovery is detected via sustained Voltage >= 0.90f and non-underpowered grid (Power >= Load * 0.95f),
            // followed by a 360° core soft-start ramp so the Auto-Reactor tracks the returning load smoothly.
            bool latchedThisTick = false;
            if (!gridPowered && hasLinkedBackup)
            {
                state.GridBrownoutTimer = Math.Max(state.GridBrownoutTimer, 1.5f);
                latchedThisTick = true;
            }
            else if (!hasLinkedBackup)
            {
                state.GridBrownoutTimer = 0f;
            }
            else if (state.GridBrownoutTimer > 0f)
            {
                latchedThisTick = true;
                var grid = powered?.powerIn?.Grid;
                float voltage = powered != null ? powered.Voltage : 1.0f;
                bool hasSustainedHeadroom = gridPowered &&
                    voltage >= 0.90f &&
                    (grid == null || grid.Load <= 0.01f || grid.Power >= grid.Load * 0.95f);
                if (hasSustainedHeadroom)
                {
                    state.GridBrownoutTimer = Math.Max(0f, state.GridBrownoutTimer - dt);
                    if (state.GridBrownoutTimer <= 0f && isCore360)
                    {
                        // Re-enter the main reactor grid smoothly via soft-start starting next tick (20% -> 100%)
                        _coreEnableStartTime[item] = now;
                    }
                }
                else
                {
                    state.GridBrownoutTimer = Math.Max(state.GridBrownoutTimer, 0.5f);
                }
            }

            bool useLinkedBrownoutFallback = hasLinkedBackup && (!gridPowered || latchedThisTick);
            float gridKw = totalDemandKw;
            float availableEnergyHp = 0f;

            if (!useLinkedBrownoutFallback && gridPowered)
            {
                // If a directly linked (non-inline) capacitor has charge, offload combat recharge spikes above sustainKw (Bug 2D)
                if (linkedCap != null && linkedCap.Charge > LinkedCapacitorMinCharge && totalDemandKw > sustainKw + 0.1f)
                {
                    ShieldMath.ComputeCapacitorPeakAssist(
                        totalDemandKw,
                        sustainKw,
                        linkedCap.Charge,
                        dt,
                        out gridKw,
                        out float capDrainKwMin);
                    if (capDrainKwMin > 0f)
                    {
                        using (InternalConditionMutationScope.Enter())
                        {
                            linkedCap.Charge = Math.Max(0f, linkedCap.Charge - capDrainKwMin);
                        }
                    }
                }

                if (wantsRecharge)
                {
                    float voltageScale = powered != null
                        ? Math.Clamp(powered.Voltage, 0.25f, 1.0f)
                        : (hostTurret != null && !hasTurretConnectedCap
                            ? Math.Clamp(hostTurret.Voltage > 0.01f ? hostTurret.Voltage : 1f, 0.25f, 1.0f)
                            : 1f);
                    availableEnergyHp = rechargeRate * dt * voltageScale;
                }
            }
            else if (useLinkedBrownoutFallback && linkedCap != null)
            {
                // Total grid brownout fallback (with hysteresis latch): sustain shield & recharge from directly linked
                // capacitor and drop grid load to 0 so the browning-out reactor grid can recover cleanly without oscillating.
                float neededKwMin = totalDemandKw * (dt / 60f);
                if (linkedCap.Charge >= neededKwMin)
                {
                    using (InternalConditionMutationScope.Enter())
                    {
                        linkedCap.Charge = Math.Max(0f, linkedCap.Charge - neededKwMin);
                    }
                    gridKw = 0f;
                    if (wantsRecharge)
                    {
                        availableEnergyHp = rechargeRate * dt;
                    }
                }
                else
                {
                    using (InternalConditionMutationScope.Enter())
                    {
                        linkedCap.Charge = 0f;
                    }
                    state.GridBrownoutTimer = 0f;
                    state.HasPower = false;
                    hasPower = false;
                    availableEnergyHp = 0f;
                }
            }

            // Re-sample display capacitor percentage after any linked capacitor discharge this tick
            // (preserve upgrade-aware multi-capacitor aggregation already computed for turret-mounted shields).
            if (!(isTurretAddon && hasTurretConnectedCap) && displayCap != null)
            {
                float capMax = displayCap.GetCapacity();
                if (capMax > 0.001f)
                {
                    state.LinkedCapacitorChargePct = Math.Clamp((displayCap.Charge / capMax) * 100f, 0f, 100f);
                }
            }

            // Apply active thermal wear (Base Aegis-360 0.10%/s, Heavy Aegis-720 0.18%/s while ON + Overcharge 2.5%/s; 0 while OFF).
            // Scaled by Phase-Insulated Dampeners (aegis_shield_hardening) station upgrade (-10%/lvl, floor 0.70x).
            // Exterior directional emitters route wear onto their interior linked/inline capacitor loader so bots never attempt EVA repairs.
            float wearMult = ShieldMath.ComputeHardeningWearMultiplier(hardeningLevel);
            float thermalWearPct = ShieldMath.ComputeActiveThermalWear(
                def.ActiveWearPerSec * wearMult,
                state.IsEnabled,
                state.IsOperational,
                state.OverchargeMode && def.SupportsOvercharge,
                rules.OverchargeConditionDecayPerSec,
                dt);
            if (thermalWearPct > 0f)
            {
                ApplyShieldConditionWear(item, def, thermalWearPct * 0.01f);
            }

            var step = ShieldMath.StepRechargeState(
                state.CurrentHp,
                state.MaxHp,
                state.RechargeDelayTimer,
                state.LockoutTimer,
                state.EmpLockoutTimer,
                rechargeRate,
                availableEnergyHp,
                dt);

            bool hpOrTimerChanged = step.JustRechargedFull ||
                                    Math.Abs(step.NewHp - state.CurrentHp) > 0.25f ||
                                    (state.LockoutTimer > 0f && step.NewLockoutTimer <= 0f) ||
                                    (state.EmpLockoutTimer > 0f && step.NewEmpLockoutTimer <= 0f);

            state.CurrentHp = step.NewHp;
            state.RechargeDelayTimer = step.NewDelayTimer;
            state.LockoutTimer = step.NewLockoutTimer;
            state.EmpLockoutTimer = step.NewEmpLockoutTimer;

            if (step.JustRechargedFull)
            {
                ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(
                    item.ID,
                    "RechargeFull",
                    item.WorldPosition,
                    volumeScale: 0.65f,
                    isSubmarine: true));
            }

            // Store dynamic grid demand for primary Powered / Turret GetCurrentPowerConsumption and UI telemetry.
            // Unconditionally assert non-zero load for non-turret shields and direct-grid turret add-ons while enabled
            // so isolated inline capacitors and relays (which output 0 kW at 0 load) energize cleanly without deadlocking
            // at 0% Voltage. Only suppress load on !hasPower for supercapacitor-fed turret add-ons (brownout latch).
            // For turret-mounted Bastion shields wired to a 10%-efficiency vanilla Supercapacitor, scale the cap-side
            // grid load by cap efficiency (e.g. 400 kW reactor-equiv -> 40 kW cap-side -> 400 kW reactor recharge),
            // while reporting honest reactor-equivalent kW in state.LivePowerDemandKw.
            _livePowerDemandKw[item] = ComputeAssertedGridLoadKw(
                gridKw,
                hasPower,
                isTurretAddon,
                hasTurretConnectedCap,
                turretCapEfficiency);
            state.LivePowerDemandKw = hasPower ? Math.Max(0f, totalDemandKw) : 0f;

            CheckTelemetryDirtyAndNotify(state, hpOrTimerChanged);

            if (emitSignals && !isTurretAddon)
            {
                EmitShieldOutputs(state, now, displayCap);
            }
        }

        /// <summary>
        /// Pure grid-load assertion helper shared by <see cref="TickSubShield"/> and SelfTests:
        /// only gates asserted load to <c>0</c> on <c>!hasPower</c> when a supercapacitor-fed turret add-on is
        /// brownout-latched waiting to recharge. All non-turret shields (360° cores, fixed retrofits, breach-seals,
        /// inline-capacitor/relay topologies) and direct-grid turret add-ons assert <c>max(0, gridKw)</c> unconditionally
        /// so isolated capacitors and relays energize cleanly instead of deadlocking at 0% voltage.
        /// (Linked-capacitor brownout fallback already sets <paramref name="gridKw"/> to <c>0</c> upstream.)
        /// </summary>
        public static float ComputeAssertedGridLoadKw(
            float gridKw,
            bool hasPower,
            bool isTurretAddon,
            bool hasTurretConnectedCap,
            float turretCapEfficiency)
        {
            bool suppressGridLoadOnLoss = isTurretAddon && hasTurretConnectedCap && !hasPower;
            float clampedGridKw = suppressGridLoadOnLoss
                ? 0f
                : (float.IsFinite(gridKw) ? Math.Max(0f, gridKw) : 0f);
            return isTurretAddon
                ? ComputeTurretGridPowerDrawKw(clampedGridKw, turretCapEfficiency, hasTurretConnectedCap)
                : clampedGridKw;
        }

        /// <summary>
        /// Pure supercapacitor-efficiency power normalization for turret-mounted Bastion shields:
        /// vanilla <c>supercapacitor</c> has <c>efficiency = 0.1</c> (10%), so drawing <c>P * eff</c> kW from
        /// <c>supercapacitor.power_out</c> pulls <c>P</c> kW of reactor-side power through <c>supercapacitor.power_in</c>.
        /// When wired directly to a Junction Box or high-efficiency Battery (<c>eff &gt; 0.25</c>), draws full
        /// <paramref name="reactorEquivKw"/> to prevent power-bypass exploits.
        /// </summary>
        public static float ComputeTurretGridPowerDrawKw(
            float reactorEquivKw,
            float connectedCapEfficiency,
            bool hasConnectedCapacitor)
        {
            if (!float.IsFinite(reactorEquivKw) || reactorEquivKw <= 0f) { return 0f; }
            if (hasConnectedCapacitor &&
                float.IsFinite(connectedCapEfficiency) &&
                connectedCapEfficiency > 0.01f &&
                connectedCapEfficiency <= 0.25f)
            {
                return reactorEquivKw * connectedCapEfficiency;
            }
            return reactorEquivKw;
        }

        private static void InspectTurretPowerFeed(
            Turret turret,
            out float totalCharge,
            out float totalCapacity,
            out float effectiveEfficiency,
            out bool hasConnectedCapacitor)
        {
            totalCharge = 0f;
            totalCapacity = 0f;
            effectiveEfficiency = 1.0f;
            hasConnectedCapacitor = false;

            List<Connection>? gridConns = turret?.powerIn?.Grid?.Connections ?? turret?.powerIn?.Recipients;
            if (gridConns == null || gridConns.Count == 0) { return; }

            float maxCapEfficiency = 0f;
            bool hasNonCapacitorPowerSource = false;
            _turretFeedSeenCapsScratch.Clear();

            for (int i = 0; i < gridConns.Count; i++)
            {
                var conn = gridConns[i];
                if (conn?.Item == null || conn.Item.Removed || !conn.IsPower) { continue; }
                if (ReferenceEquals(conn.Item, turret!.Item)) { continue; }

                if (conn.IsOutput)
                {
                    var pc = conn.Item.GetComponent<PowerContainer>();
                    if (pc != null)
                    {
                        if (IsUsableCapacitor(pc) && _turretFeedSeenCapsScratch.Add(pc))
                        {
                            hasConnectedCapacitor = true;
                            totalCharge += Math.Max(0f, pc.Charge);
                            totalCapacity += Math.Max(0f, pc.GetCapacity());
                            float eff = float.IsFinite(pc.Efficiency) && pc.Efficiency > 0.001f ? pc.Efficiency : 1.0f;
                            if (eff > maxCapEfficiency)
                            {
                                maxCapEfficiency = eff;
                            }
                        }
                        continue;
                    }

                    // Any Reactor (vanilla Reactor or DLC ReactorBase), Relay, or other non-PowerContainer power output
                    // merged onto this grid disables the 10%-efficiency supercapacitor discount to prevent mixed-grid exploits.
                    if (conn.Item.GetComponent<ReactorBase>() != null ||
                        conn.Item.GetComponent<RelayComponent>() != null ||
                        conn.Item.GetComponent<PowerTransfer>() == null)
                    {
                        hasNonCapacitorPowerSource = true;
                    }
                }
            }

            _turretFeedSeenCapsScratch.Clear();

            if (hasNonCapacitorPowerSource)
            {
                effectiveEfficiency = 1.0f;
                hasConnectedCapacitor = false;
            }
            else if (hasConnectedCapacitor && maxCapEfficiency > 0.001f)
            {
                effectiveEfficiency = maxCapEfficiency;
            }
            else
            {
                effectiveEfficiency = 1.0f;
            }
        }

        // ---- Emergency Crush-Depth Pressure Buffer ----

        /// <summary>
        /// Pure calculation of per-tick crush-depth HP drain on a full-360° shield core buffering
        /// <paramref name="excessMeters"/> below submarine crush depth.
        /// </summary>
        public static float ComputeCrushDepthDrainHp(
            ShieldDefinition? def,
            float excessMeters,
            float settingBufferMeters,
            float dt)
        {
            if (def == null || !def.BufferCrushDepth || !float.IsFinite(excessMeters) || excessMeters <= 0f || !float.IsFinite(dt) || dt <= 0f)
            {
                return 0f;
            }
            float effectiveMeters = def.GetEffectiveCrushDepthBufferMeters(settingBufferMeters);
            if (effectiveMeters <= 1f) { return 0f; }
            float fraction = Math.Clamp(excessMeters / effectiveMeters, 0f, 1f);
            float drainPerSec = MathHelper.Lerp(0.25f, 1.0f, fraction) * Math.Max(20f, def.CrushDrainPerSecAtMaxDepth);
            return drainPerSec * dt;
        }

        /// <summary>
        /// Pure calculation of the additional electrical load (kW) added during crush-depth buffering,
        /// properly scaled by <see cref="ShieldModSettings.SubShieldPowerScale"/> and the
        /// <c>aegis_shield_efficiency</c> station upgrade (floored at 0.70x).
        /// </summary>
        public static float ComputeCrushDepthPowerSpikeKw(
            ShieldDefinition? def,
            float excessMeters,
            float settingBufferMeters,
            float globalPowerScale,
            int efficiencyUpgradeLevel)
        {
            if (def == null || !def.BufferCrushDepth || !float.IsFinite(excessMeters) || excessMeters <= 0f)
            {
                return 0f;
            }
            float effectiveMeters = def.GetEffectiveCrushDepthBufferMeters(settingBufferMeters);
            if (effectiveMeters <= 1f) { return 0f; }
            float fraction = Math.Clamp(excessMeters / effectiveMeters, 0f, 1f);
            float safePowerScale = float.IsFinite(globalPowerScale) ? Math.Max(0.1f, globalPowerScale) : 1.0f;
            float effStep = float.IsFinite(ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel)
                ? Math.Max(0f, ShieldDefinitions.GlobalRules.UpgradeEfficiencyReductionPerLevel)
                : 0f;
            float effMult = Math.Max(0.70f, 1.0f - effStep * Math.Max(0, efficiencyUpgradeLevel));
            float maxRechKw = float.IsFinite(def.MaxRechargePowerKw) ? Math.Max(0f, def.MaxRechargePowerKw) : 0f;
            float spikeKw = maxRechKw * (0.4f + 0.6f * fraction) * safePowerScale * effMult;
            return float.IsFinite(spikeKw) ? Math.Max(0f, spikeKw) : 0f;
        }

        /// <summary>
        /// Pure testable crush-depth step draining ALL operational covering cores simultaneously so multi-core
        /// configurations (including <c>AllowDouble360Stacking=true</c>) cannot relay crush-depth protection.
        /// Returns true if any core collapsed during the step, outputting the maximum collapse lockout duration.
        /// </summary>
        public static bool StepSimultaneousCrushDepthDrain(
            IReadOnlyList<ShieldRuntimeState> coveringCores,
            float excessMeters,
            float settingBufferMeters,
            float dt,
            out float maxCollapseLockoutSec)
        {
            maxCollapseLockoutSec = 0f;
            if (coveringCores == null || coveringCores.Count == 0 || !float.IsFinite(excessMeters) || excessMeters <= 0f || !float.IsFinite(dt) || dt <= 0f)
            {
                return false;
            }

            bool anyCollapsed = false;
            for (int i = 0; i < coveringCores.Count; i++)
            {
                var core = coveringCores[i];
                if (core?.ShieldDef == null) { continue; }
                float drain = ComputeCrushDepthDrainHp(core.ShieldDef, excessMeters, settingBufferMeters, dt);
                if (drain <= 0f) { continue; }

                int rebootLevel = core.Item != null ? GetUpgradeLevel(core.Item, UpgradeIdentReboot) : 0;
                float rebootMult = ShieldMath.ComputeRebootTimeMultiplier(rebootLevel);

                core.CurrentHp = Math.Max(0f, core.CurrentHp - drain);
                core.RechargeDelayTimer = Math.Max(core.RechargeDelayTimer, 1.5f * rebootMult);
                if (core.CurrentHp <= 0.01f)
                {
                    float lockoutSec = core.ShieldDef.CollapseLockout * rebootMult;
                    core.CurrentHp = 0f;
                    core.LockoutTimer = Math.Max(core.LockoutTimer, lockoutSec);
                    anyCollapsed = true;
                    if (lockoutSec > maxCollapseLockoutSec)
                    {
                        maxCollapseLockoutSec = lockoutSec;
                    }
                }
            }
            return anyCollapsed;
        }

        internal static void RecordSubmarineCrushCollapseLockout(Submarine? sub, double now, float lockoutSec)
        {
            if (sub == null || sub.Removed || !float.IsFinite(lockoutSec) || lockoutSec <= 0f) { return; }
            double until = now + lockoutSec;
            if (!_subCrushCollapseLockoutUntil.TryGetValue(sub, out double existing) || until > existing)
            {
                _subCrushCollapseLockoutUntil[sub] = until;
            }
        }

        public static bool IsSubmarineInCrushCollapseLockout(Submarine? sub, double now)
        {
            if (sub == null || sub.Removed) { return false; }
            if (!_subCrushCollapseLockoutUntil.TryGetValue(sub, out double until)) { return false; }
            if (now < until) { return true; }
            _subCrushCollapseLockoutUntil.Remove(sub);
            return false;
        }

        private void TickCrushDepthBuffers(float dt, double now)
        {
            _crushBufferedSubs.Clear();
            if (Level.Loaded == null || GameMain.GameSession?.GameMode is TestGameMode) { return; }
            if (GameMain.GameSession != null && GameMain.GameSession.RoundDuration <= 60f) { return; }

            var subs = Submarine.Loaded;
            if (subs == null) { return; }

            float settingBufferMeters = Math.Max(0f, ShieldDefinitions.Settings.CrushDepthBufferMeters);
            if (settingBufferMeters <= 1f) { return; }

            float globalPowerScale = ShieldDefinitions.Settings.SubShieldPowerScale;
            var subShields = ShieldStateStore.ActiveSubShields;
            for (int s = 0; s < subs.Count; s++)
            {
                var sub = subs[s];
                if (sub == null || sub.Removed || !sub.AtDamageDepth) { continue; }

                // Per-sub crush-collapse lockout prevents swapping or enabling a 2nd core to relay crush protection
                if (IsSubmarineInCrushCollapseLockout(sub, now)) { continue; }

                float depth = sub.RealWorldDepth;
                float crushDepth = sub.RealWorldCrushDepth;
                if (depth <= crushDepth || crushDepth <= 10f) { continue; }

                float excessMeters = depth - crushDepth;

                // Collect ALL operational full-360 BufferCrushDepth cores covering excessMeters (Focus Mode disables crush buffering!)
                _crushCoveringCoresScratch.Clear();
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed) { continue; }
                    if (!ShieldMath.CanBufferCrushDepth(st.ShieldDef, st.IsEnabled, st.IsOperational, st.FocusMode)) { continue; }
                    if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }

                    float effectiveMeters = st.ShieldDef.GetEffectiveCrushDepthBufferMeters(settingBufferMeters);
                    if (effectiveMeters <= 1f || excessMeters > effectiveMeters) { continue; }

                    _crushCoveringCoresScratch.Add(st);
                }

                if (_crushCoveringCoresScratch.Count == 0) { continue; }

                _crushBufferedSubs.Add(sub);
                // Protect friendly docked shuttles/drones from imploding on the main sub's docking port during buffered abyss dives
                CharacterTeamType effectiveSubTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub);
                if (sub.DockedTo != null)
                {
                    foreach (var docked in sub.DockedTo)
                    {
                        if (docked != null && !docked.Removed &&
                            ShieldManagerHelpers.IsTeamFriendlyToTeam(docked.TeamID, effectiveSubTeam) &&
                            !IsSubmarineInCrushCollapseLockout(docked, now))
                        {
                            _crushBufferedSubs.Add(docked);
                        }
                    }
                }

                // Drain ALL operational covering cores simultaneously (blocks 2-core crush relay even under AllowDouble360Stacking)
                bool anyCollapsed = StepSimultaneousCrushDepthDrain(
                    _crushCoveringCoresScratch,
                    excessMeters,
                    settingBufferMeters,
                    dt,
                    out float maxCollapseLockoutSec);

                for (int c = 0; c < _crushCoveringCoresScratch.Count; c++)
                {
                    var bufferCore = _crushCoveringCoresScratch[c];
                    float effectiveMeters = bufferCore.ShieldDef.GetEffectiveCrushDepthBufferMeters(settingBufferMeters);
                    float fraction = Math.Clamp(excessMeters / Math.Max(1f, effectiveMeters), 0f, 1f);

                    int crushEffLevel = GetUpgradeLevel(bufferCore.Item, UpgradeIdentEfficiency);
                    float crushWearMult = ShieldMath.ComputeHardeningWearMultiplier(
                        GetUpgradeLevel(bufferCore.Item, UpgradeIdentHardening));

                    float spikeAddKw = ComputeCrushDepthPowerSpikeKw(
                        bufferCore.ShieldDef,
                        excessMeters,
                        settingBufferMeters,
                        globalPowerScale,
                        crushEffLevel);
                    if (spikeAddKw > 0.001f)
                    {
                        if (_livePowerDemandKw.TryGetValue(bufferCore.Item, out float curKw) && curKw > 0.001f)
                        {
                            float spikedKw = curKw + spikeAddKw;
                            _livePowerDemandKw[bufferCore.Item] = spikedKw;
                            bufferCore.LivePowerDemandKw = Math.Max(bufferCore.LivePowerDemandKw, spikedKw);
                        }
                        else
                        {
                            // Linked-capacitor brownout backup must also pay the crush-depth power spike (no free crush buffering!)
                            var cap = GetCachedCapacitorBinding(bufferCore.Item).LinkedCap;
                            if (IsUsableCapacitor(cap) && cap!.Charge > LinkedCapacitorMinCharge)
                            {
                                float spikeKwMin = spikeAddKw * (dt / 60f);
                                using (InternalConditionMutationScope.Enter())
                                {
                                    cap.Charge = Math.Max(0f, cap.Charge - spikeKwMin);
                                }
                                if (cap.Capacity > 0.001f)
                                {
                                    bufferCore.LinkedCapacitorChargePct = Math.Clamp((cap.Charge / cap.Capacity) * 100f, 0f, 100f);
                                }
                            }
                            bufferCore.LivePowerDemandKw += spikeAddKw;
                        }
                    }

                    // Mild wear on shield core under crush-depth strain (scaled by hardening upgrade & MaxCondition)
                    float crushWearPct = (0.35f + 0.65f * fraction) * crushWearMult * dt;
                    using (InternalConditionMutationScope.Enter())
                    {
                        bufferCore.Item.Condition = Math.Max(
                            0f,
                            bufferCore.Item.Condition - bufferCore.Item.MaxCondition * (crushWearPct * 0.01f));
                    }

                    if (bufferCore.CurrentHp <= 0.01f)
                    {
                        TriggerBackEmfSurge(bufferCore);
                        TrySendSignal(bufferCore.Item, "1", "overload_out");
                        ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                        {
                            ItemId = bufferCore.Item.ID,
                            WorldPos = sub.WorldPosition,
                            IsEmp = false,
                            IsSubmarine = true,
                            IsDome = false,
                            ShieldColor = bufferCore.ShieldDef.CollapseColor
                        });
                        bufferCore.MarkDirty();
                        ShieldEventHub.RaiseShieldStateChanged(bufferCore);
                    }
                    else
                    {
                        bufferCore.MarkDirty();
                    }
                }

                if (anyCollapsed)
                {
                    RecordSubmarineCrushCollapseLockout(sub, now, maxCollapseLockoutSec);
                    _crushBufferedSubs.Remove(sub);
                    if (sub.DockedTo != null)
                    {
                        foreach (var docked in sub.DockedTo)
                        {
                            if (docked != null) { _crushBufferedSubs.Remove(docked); }
                        }
                    }
                }
            }

            _crushCoveringCoresScratch.Clear();
        }

        public bool IsSubmarineCrushBuffered(Submarine? sub)
        {
            return sub != null && _crushBufferedSubs.Contains(sub) && !IsSubmarineInCrushCollapseLockout(sub, Timing.TotalTime);
        }

        private void RefreshCrushBufferStatus(Submarine? sub)
        {
            if (sub == null || !_crushBufferedSubs.Contains(sub)) { return; }
            if (IsSubmarineInCrushCollapseLockout(sub, Timing.TotalTime))
            {
                _crushBufferedSubs.Remove(sub);
                return;
            }

            float settingBufferMeters = Math.Max(0f, ShieldDefinitions.Settings.CrushDepthBufferMeters);
            float excessMeters = Math.Max(0f, sub.RealWorldDepth - sub.RealWorldCrushDepth);

            var subShields = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subShields.Count; i++)
            {
                var st = subShields[i];
                if (st?.Item == null || st.Item.Removed) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (!ShieldMath.CanBufferCrushDepth(st.ShieldDef, st.IsEnabled, st.IsOperational, st.FocusMode)) { continue; }

                float effectiveMeters = st.ShieldDef.GetEffectiveCrushDepthBufferMeters(settingBufferMeters);
                if (effectiveMeters > 1f && excessMeters <= effectiveMeters)
                {
                    return;
                }
            }

            _crushBufferedSubs.Remove(sub);
        }

        // ---- Hardlight Breach-Seal Projector ----

        /// <summary>
        /// Resolves the interior <see cref="Hull"/> flooded by an exterior breach <see cref="Gap"/>.
        /// Prefers <see cref="Gap.FlowTargetHull"/> with fallback to the single linked <see cref="Hull"/> in <c>linkedTo</c>.
        /// </summary>
        internal static Hull? ResolveGapTargetHull(Gap? gap)
        {
            if (gap == null || gap.Removed) { return null; }
            if (gap.FlowTargetHull != null && !gap.FlowTargetHull.Removed)
            {
                return gap.FlowTargetHull;
            }
            if (gap.linkedTo != null)
            {
                for (int i = 0; i < gap.linkedTo.Count; i++)
                {
                    if (gap.linkedTo[i] is Hull h && !h.Removed)
                    {
                        return h;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Collects all <see cref="Hull"/> rectangles belonging to the same logical room as <paramref name="item"/>:
        /// <c>item.CurrentHull</c> (or <see cref="Hull.FindHull"/> fallback), all recursively linked multi-hull rectangles
        /// (<see cref="Hull.GetLinkedHulls"/>), and 1-hop adjacent hulls connected by an open <b>doorless</b> room-to-room
        /// gap (<c>IsRoomToRoom &amp;&amp; ConnectedDoor == null &amp;&amp; Open &gt; 0.05</c>). Never crosses solid bulkheads,
        /// decks, or any doorway/hatch (<c>ConnectedDoor != null</c>).
        /// </summary>
        internal static void CollectEligibleBreachSealHulls(Item? item, List<Hull> results)
        {
            results.Clear();
            if (item == null || item.Removed || item.Submarine == null) { return; }

            Hull? rootHull = item.CurrentHull;
            if (rootHull == null)
            {
                try
                {
                    rootHull = Hull.FindHull(item.WorldPosition, null, useWorldCoordinates: true, inclusive: true);
                }
                catch
                {
                    rootHull = null;
                }
            }

            if (rootHull == null || rootHull.Removed || !ReferenceEquals(rootHull.Submarine, item.Submarine))
            {
                return;
            }

            results.Add(rootHull);

            try
            {
                rootHull.GetLinkedHulls(results, includeHiddenHulls: true);
            }
            catch
            {
                // Defensive fallback for uninitialized/headless Hull mocks
            }

            int linkedBaseCount = results.Count;
            for (int h = 0; h < linkedBaseCount; h++)
            {
                Hull? hull = results[h];
                var connGaps = hull?.ConnectedGaps;
                if (connGaps == null) { continue; }

                for (int g = 0; g < connGaps.Count; g++)
                {
                    Gap? connGap = connGaps[g];
                    if (connGap == null || connGap.Removed || !connGap.IsRoomToRoom || connGap.ConnectedDoor != null || connGap.Open <= 0.05f)
                    {
                        continue;
                    }

                    Hull? other = connGap.GetOtherLinkedHull(hull!);
                    if (other != null &&
                        !other.Removed &&
                        ReferenceEquals(other.Submarine, item.Submarine) &&
                        !results.Contains(other))
                    {
                        results.Add(other);
                    }
                }
            }
        }

        private int GetOrAssignSubKey(Submarine sub)
        {
            if (!_breachSubKeyMap.TryGetValue(sub, out int key))
            {
                key = _breachSubKeyMap.Count + 1;
                _breachSubKeyMap[sub] = key;
            }
            return key;
        }

        private int GetOrAssignHullKey(Hull? hull)
        {
            if (hull == null || hull.Removed) { return 0; }
            if (!_breachHullKeyMap.TryGetValue(hull, out int key))
            {
                key = _breachHullKeyMap.Count + 1;
                _breachHullKeyMap[hull] = key;
            }
            return key;
        }

        private void ScanSealedBreachGaps()
        {
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();

            var seals = ShieldStateStore.ActiveBreachSeals;
            Span<int> prevSealCounts = seals.Count <= 64 ? stackalloc int[seals.Count] : new int[seals.Count];
            for (int i = 0; i < seals.Count; i++)
            {
                if (seals[i] != null)
                {
                    prevSealCounts[i] = seals[i].ActiveSealedBreachCount;
                    seals[i].ActiveSealedBreachCount = 0;
                }
            }

            if (seals.Count == 0) { return; }

            var gaps = Gap.GapList;
            if (gaps == null || gaps.Count == 0) { return; }

            var rules = ShieldDefinitions.GlobalRules;

            _breachGapRefsScratch.Clear();
            _breachGapCandidatesScratch.Clear();
            _breachSealRefsScratch.Clear();
            _breachSealCandidatesScratch.Clear();
            _breachAllowedHullKeysScratch.Clear();
            _breachHullScratch.Clear();
            _breachHullKeyMap.Clear();
            _breachSubKeyMap.Clear();
            _breachAssignmentsScratch.Clear();

            // 1. Collect operational mounted Breach-Seal projectors in submarine-local coordinates
            for (int i = 0; i < seals.Count; i++)
            {
                var st = seals[i];
                var item = st?.Item;
                if (st == null || item == null || item.Removed || item.Submarine == null || item.Condition <= 0.1f || !st.IsOperational) { continue; }
                if (!ShieldManagerHelpers.IsItemMounted(item)) { continue; }

                int subKey = GetOrAssignSubKey(item.Submarine);
                float radius = st.ShieldDef.RadiusPx > 10f ? st.ShieldDef.RadiusPx : rules.BreachSealRadiusPx;
                int maxCap = st.ShieldDef.MaxSealedBreaches > 0
                    ? st.ShieldDef.MaxSealedBreaches
                    : Math.Max(1, rules.BreachSealMaxSealedBreaches);
                bool sameRoomOnly = st.ShieldDef.SameRoomOnly;

                int allowedStart = _breachAllowedHullKeysScratch.Count;
                if (sameRoomOnly)
                {
                    CollectEligibleBreachSealHulls(item, _breachHullScratch);
                    for (int h = 0; h < _breachHullScratch.Count; h++)
                    {
                        int hullKey = GetOrAssignHullKey(_breachHullScratch[h]);
                        if (hullKey > 0)
                        {
                            _breachAllowedHullKeysScratch.Add(hullKey);
                        }
                    }
                }
                int allowedCount = _breachAllowedHullKeysScratch.Count - allowedStart;

                int sealIdx = _breachSealRefsScratch.Count;
                _breachSealRefsScratch.Add(st);
                _breachSealCandidatesScratch.Add(new ShieldMath.BreachSealCandidate(
                    sealIdx,
                    item.ID,
                    subKey,
                    item.Position,
                    radius,
                    maxCap,
                    sameRoomOnly,
                    allowedStart,
                    allowedCount));
            }

            if (_breachSealCandidatesScratch.Count == 0) { return; }

            // 2. Collect open exterior hull breaches in submarine-local coordinates
            for (int g = 0; g < gaps.Count; g++)
            {
                var gap = gaps[g];
                if (gap == null || gap.Removed || gap.IsRoomToRoom || gap.ConnectedDoor != null || gap.Open <= 0.05f || gap.Submarine == null)
                {
                    continue;
                }
                if (!_breachSubKeyMap.TryGetValue(gap.Submarine, out int subKey))
                {
                    continue;
                }

                int targetHullKey = GetOrAssignHullKey(ResolveGapTargetHull(gap));
                int gapIdx = _breachGapRefsScratch.Count;
                _breachGapRefsScratch.Add(gap);
                _breachGapCandidatesScratch.Add(new ShieldMath.BreachGapCandidate(
                    gapIdx,
                    subKey,
                    targetHullKey,
                    gap.Position,
                    gap.Rect,
                    gap.Size,
                    gap.Open));
            }

            if (_breachGapCandidatesScratch.Count == 0) { return; }

            // 3. Deterministic severity-first + room-scoped + capped assignment with multi-projector spillover
            int sealCount = _breachSealCandidatesScratch.Count;
            Span<int> assignedCounts = sealCount <= 64 ? stackalloc int[sealCount] : new int[sealCount];
            ShieldMath.AssignBreachSealGaps(
                _breachGapCandidatesScratch,
                CollectionsMarshal.AsSpan(_breachSealCandidatesScratch),
                CollectionsMarshal.AsSpan(_breachAllowedHullKeysScratch),
                assignedCounts,
                _breachAssignmentsScratch);

            for (int a = 0; a < _breachAssignmentsScratch.Count; a++)
            {
                var (gapIdx, sealIdx) = _breachAssignmentsScratch[a];
                Gap gap = _breachGapRefsScratch[gapIdx];
                ShieldRuntimeState bestSeal = _breachSealRefsScratch[sealIdx];

                float reduction = bestSeal.ShieldDef.FloodReduction > 0.01f
                    ? bestSeal.ShieldDef.FloodReduction
                    : rules.BreachSealFloodReduction;
                _sealedGaps[gap] = bestSeal;
                _sealedGapReduction[gap] = Math.Clamp(reduction, 0f, 0.95f);
                bestSeal.ActiveSealedBreachCount++;
            }

            if (AegisShieldsMod.IsAuthoritative)
            {
                for (int i = 0; i < seals.Count; i++)
                {
                    var seal = seals[i];
                    if (seal?.Item != null && !seal.Item.Removed &&
                        prevSealCounts[i] == 0 && seal.ActiveSealedBreachCount > 0)
                    {
                        ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(
                            seal.Item.ID,
                            "BreachSealClamp",
                            seal.Item.WorldPosition,
                            volumeScale: 0.80f,
                            isSubmarine: true));
                    }
                }
            }
        }

        internal void ApplyEmpToBreachSealsInRange(Vector2 worldPosition, float range, ExplosionContextScope? scope)
        {
            var seals = ShieldStateStore.ActiveBreachSeals;
            if (seals.Count == 0 || range <= 0f) { return; }
            float rangeSq = range * range;
            var activeScope = scope ?? ShieldStateStore.CurrentExplosionScope;

            for (int i = 0; i < seals.Count; i++)
            {
                var seal = seals[i];
                if (seal?.Item == null || seal.Item.Removed || !seal.IsOperational) { continue; }
                if (seal.Item.Submarine != null && activeScope != null && activeScope.IsSubmarineFullyShielded(seal.Item.Submarine)) { continue; }
                if (activeScope?.IsPointEmpShielded?.Invoke(seal.Item.WorldPosition) == true) { continue; }
                if (Vector2.DistanceSquared(seal.Item.WorldPosition, worldPosition) > rangeSq) { continue; }

                float sealRebootMult = ShieldMath.ComputeRebootTimeMultiplier(
                    GetUpgradeLevel(seal.Item, UpgradeIdentReboot));
                seal.EmpLockoutTimer = Math.Max(seal.EmpLockoutTimer, seal.ShieldDef.EmpLockoutDuration * sealRebootMult);
                seal.MarkDirty();
                TrySendSignal(seal.Item, "1", "overload_out");
                ShieldEventHub.RaiseShieldStateChanged(seal);
            }
        }

        private void ApplyBreachSealPressureAndRepulsion(float dt)
        {
            double now = Timing.TotalTime;
            var seals = ShieldStateStore.ActiveBreachSeals;
            bool anySealCollapsed = false;
            for (int i = 0; i < seals.Count; i++)
            {
                var seal = seals[i];
                if (seal?.Item == null || seal.Item.Removed || seal.ActiveSealedBreachCount <= 0 || !seal.IsOperational)
                {
                    continue;
                }

                var def = seal.ShieldDef;
                var item = seal.Item;
                int gapCount = seal.ActiveSealedBreachCount;

                // Keep hit_detected_out pulsed while actively sealing under pressure
                _hitPulseUntil[item] = now + 0.45;

                // Depth pressure accelerates wear & gentle shield pool drain while sealing active breaches
                float depthFactor = 1.0f;
                if (item.Submarine != null && item.Submarine.RealWorldCrushDepth > 100f)
                {
                    depthFactor = Math.Clamp(0.75f + (item.Submarine.RealWorldDepth / item.Submarine.RealWorldCrushDepth) * 1.25f, 0.75f, 2.5f);
                }

                float sealWearMult = ShieldMath.ComputeHardeningWearMultiplier(
                    GetUpgradeLevel(item, UpgradeIdentHardening));
                float sealRebootMult = ShieldMath.ComputeRebootTimeMultiplier(
                    GetUpgradeLevel(item, UpgradeIdentReboot));
                float condWearPct = (def.ConditionWearPerSecActive > 0f ? def.ConditionWearPerSecActive : 1.6f) * sealWearMult * depthFactor * dt;
                using (InternalConditionMutationScope.Enter())
                {
                    item.Condition = Math.Max(0f, item.Condition - item.MaxCondition * (condWearPct * 0.01f));
                }

                float hpDrain = (10f + 8f * gapCount) * depthFactor * dt;
                seal.CurrentHp = Math.Max(0f, seal.CurrentHp - hpDrain);
                seal.RechargeDelayTimer = Math.Max(seal.RechargeDelayTimer, 2.0f * sealRebootMult);

                if (seal.CurrentHp <= 0.01f)
                {
                    seal.CurrentHp = 0f;
                    seal.LockoutTimer = Math.Max(seal.LockoutTimer, def.CollapseLockout * sealRebootMult);
                    seal.ActiveSealedBreachCount = 0;
                    anySealCollapsed = true;
                    TrySendSignal(item, "1", "overload_out");
                    ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                    {
                        ItemId = item.ID,
                        WorldPos = item.WorldPosition,
                        IsEmp = false,
                        IsSubmarine = true,
                        IsDome = false,
                        ShieldColor = def.CollapseColor
                    });
                    seal.MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(seal);
                }
                else
                {
                    seal.MarkDirty();
                }
            }

            if (anySealCollapsed)
            {
                ScanSealedBreachGaps();
            }

            // Repel hostile monsters, pirates, and husked humans attempting to pass through hardlight-sealed exterior breaches
            var chars = Character.CharacterList;
            if (chars != null && _sealedGaps.Count > 0)
            {
                float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;
                foreach (var kvp in _sealedGaps)
                {
                    var gap = kvp.Key;
                    var seal = kvp.Value;
                    if (gap.Submarine == null || seal?.Item == null || seal.Item.Removed || !seal.IsOperational) { continue; }

                    CharacterTeamType subTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(gap.Submarine, seal);
                    Vector2 subVel = gap.Submarine.Velocity;
                    Vector2 gapPos = gap.WorldPosition;
                    Vector2 outwardNormal = ComputeBreachGapOutwardNormal(gap, padding);

                    for (int c = 0; c < chars.Count; c++)
                    {
                        var ch = chars[c];
                        // Strictly external enemies only — never push monsters already inside a submarine room into walls!
                        if (ch == null || ch.CurrentHull != null || !ShieldManagerHelpers.IsCharacterHostileToTeam(ch, subTeam)) { continue; }

                        float distSq = Vector2.DistanceSquared(ch.WorldPosition, gapPos);
                        if (distSq > 95f * 95f) { continue; }

                        var collider = ch.AnimController?.Collider;
                        if (collider == null || collider.Removed || !collider.Enabled) { continue; }

                        Vector2 relVel = collider.LinearVelocity - subVel;
                        float outwardSpeed = Vector2.Dot(relVel, outwardNormal);
                        float inwardSpeed = Math.Max(0f, -outwardSpeed);

                        // Apply throttled anti-cheese contact drain so swarming monsters at a sealed breach stress the projector
                        if (_rimTracker.TryConsumeContactCooldown(seal.Item.ID, ch.ID, now))
                        {
                            float contactDrain = ShieldMath.ComputeRimContactDrain(Math.Max(1f, ch.Mass), inwardSpeed) * 0.5f;
                            seal.CurrentHp = Math.Max(0f, seal.CurrentHp - contactDrain);
                            seal.RechargeDelayTimer = Math.Max(seal.RechargeDelayTimer, 2.0f);
                            seal.MarkDirty();
                            if (seal.CurrentHp <= 0.01f)
                            {
                                seal.CurrentHp = 0f;
                                float sealRebootMult = ShieldMath.ComputeRebootTimeMultiplier(GetUpgradeLevel(seal.Item, UpgradeIdentReboot));
                                seal.LockoutTimer = Math.Max(seal.LockoutTimer, seal.ShieldDef.CollapseLockout * sealRebootMult);
                                seal.ActiveSealedBreachCount = 0;
                                anySealCollapsed = true;
                                TrySendSignal(seal.Item, "1", "overload_out");
                                ShieldEventHub.RaiseShieldStateChanged(seal);
                                break;
                            }
                        }

                        float pushSpeed = inwardSpeed * Math.Clamp(3.0f * dt, 0.05f, 0.5f);
                        if (outwardSpeed < 4.5f)
                        {
                            pushSpeed += Math.Clamp(12f * dt, 0.1f, 2.0f);
                        }
                        if (pushSpeed > 1e-3f)
                        {
                            ApplyUniformRagdollImpulse(ch, outwardNormal * pushSpeed, subVel, maxSpeedPad: 4f);
                        }
                    }
                }

                if (anySealCollapsed)
                {
                    ScanSealedBreachGaps();
                }
            }
        }

        private static Vector2 ComputeBreachGapOutwardNormal(Gap gap, float padding)
        {
            Vector2 gapPos = gap.WorldPosition;
            Hull? targetHull = ResolveGapTargetHull(gap);
            if (targetHull != null)
            {
                Vector2 hullCenter = targetHull.WorldPosition;
                Vector2 axis = gap.IsHorizontal ? Vector2.UnitX : Vector2.UnitY;
                float sign = Vector2.Dot(gapPos - hullCenter, axis) >= 0f ? 1f : -1f;
                return axis * sign;
            }

            if (gap.Submarine != null && ShieldMath.TryGetSubmarineRoundedBox(gap.Submarine, padding, out var env))
            {
                ShieldMath.EvaluateRoundedBoxSdf(gapPos, in env, out _, out Vector2 envNormal);
                if (envNormal.LengthSquared() > 1e-4f) { return envNormal; }
            }

            Vector2 subCenter = gap.Submarine != null && ShieldMath.TryGetSubmarineCenter(gap.Submarine, out Vector2 c)
                ? c
                : (gap.Submarine?.WorldPosition ?? Vector2.Zero);
            Vector2 radial = gapPos - subCenter;
            return radial.LengthSquared() >= 1f ? Vector2.Normalize(radial) : Vector2.UnitY;
        }

        // ---- Strict Enemy-Only Kinetic Rim Repulsion & Uniform Ragdoll Physics ----

        /// <summary>
        /// Returns true when <paramref name="character"/> is a living, conscious, hostile target relative to
        /// <paramref name="shieldTeam"/> (friendly crew, bots, and non-hostile allied NPCs return false;
        /// monsters and hostile pirates/separatists return true).
        /// </summary>
        public static bool IsHostileToTeam(Character? character, CharacterTeamType shieldTeam)
        {
            return ShieldManagerHelpers.IsCharacterHostileToTeam(character, shieldTeam);
        }

        /// <summary>
        /// Applies an identical velocity change <paramref name="deltaVSim"/> (sim m/s) across the creature's
        /// main <c>Collider</c> and every intact limb body (<c>deltaV * body.Mass</c>) with a velocity cap
        /// relative to <paramref name="referenceVelSim"/> (e.g. submarine velocity), preventing joint stretching
        /// and rubber-banding even on multi-segment bosses (117-limb Endworms).
        /// </summary>
        public static void ApplyUniformRagdollImpulse(
            Character? character,
            Vector2 deltaVSim,
            Vector2 referenceVelSim,
            float maxSpeedPad = 5f)
        {
            if (character == null || character.Removed || character.IsDead) { return; }
            if (!float.IsFinite(deltaVSim.X) || !float.IsFinite(deltaVSim.Y)) { return; }
            float dvLenSq = deltaVSim.LengthSquared();
            if (dvLenSq < 1e-6f) { return; }

            var anim = character.AnimController;
            if (anim == null) { return; }

            float refSpeed = (float.IsFinite(referenceVelSim.X) && float.IsFinite(referenceVelSim.Y))
                ? referenceVelSim.Length()
                : 0f;
            float maxAbsVel = Math.Max(14f, refSpeed + MathF.Sqrt(dvLenSq) + Math.Max(0f, maxSpeedPad));

            var collider = anim.Collider;
            if (collider != null && !collider.Removed && collider.Enabled && collider.Mass > 0.001f)
            {
                collider.ApplyLinearImpulse(deltaVSim * collider.Mass, maxAbsVel);
            }

            var limbs = anim.Limbs;
            if (limbs != null)
            {
                for (int i = 0; i < limbs.Length; i++)
                {
                    var limb = limbs[i];
                    if (limb == null || limb.Removed || limb.IsSevered) { continue; }
                    var body = limb.body;
                    if (body == null || body.Removed || !body.Enabled || body.Mass <= 0.001f) { continue; }
                    if (ReferenceEquals(body, collider)) { continue; }
                    body.ApplyLinearImpulse(deltaVSim * body.Mass, maxAbsVel);
                }
            }
        }

        private void TickSubmarineRimRepulsion(float dt, double now)
        {
            if (!_rimTracker.TryAdvanceStep(dt, now, out float stepDt)) { return; }

            var chars = Character.CharacterList;
            var shields = ShieldStateStore.ActiveSubShields;
            if (chars == null || chars.Count == 0 || shields.Count == 0) { return; }

            float padding = ShieldDefinitions.Settings.OuterEnvelopePaddingPx;

            for (int s = 0; s < shields.Count; s++)
            {
                var st = shields[s];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                var sub = st.Item.Submarine;
                if (sub == null || sub.Removed) { continue; }

                CharacterTeamType subTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub, st);
                Vector2 subVel = sub.Velocity;
                float boost = ((st.OverchargeMode && st.ShieldDef.SupportsOvercharge)
                    ? (1f + ShieldDefinitions.GlobalRules.OverchargeKnockbackBonus)
                    : 1.0f) * ShieldMath.ComputeFocusKnockbackMultiplier(st.ShieldDef, st.FocusMode);

                if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                {
                    GetTurretMountLimits(
                        st,
                        out float mountCenterDeg,
                        out float mountSweepDeg,
                        out float effectiveArc,
                        out float radius);
                    ShieldMath.ResolveTurretArc(
                        st.FacingAngleDeg,
                        mountCenterDeg,
                        mountSweepDeg,
                        effectiveArc,
                        out float resolvedFacingDeg,
                        out float resolvedArcDeg);
                    Vector2 turretPos = GetTurretShieldOriginWorldPos(st.Item);
                    float bandInner = Math.Min(90f, radius * 0.25f);
                    float minDistSq = Math.Max(10f, radius - bandInner);
                    minDistSq *= minDistSq;
                    float maxAabb = radius + 170f;

                    for (int cIdx = 0; cIdx < chars.Count; cIdx++)
                    {
                        var c = chars[cIdx];
                        if (c == null || c.CurrentHull != null || !ShieldManagerHelpers.IsCharacterHostileToTeam(c, subTeam)) { continue; }

                        Vector2 cPos = c.WorldPosition;
                        float dx = cPos.X - turretPos.X;
                        float dy = cPos.Y - turretPos.Y;
                        if (Math.Abs(dx) > maxAabb || Math.Abs(dy) > maxAabb) { continue; }

                        var collider = c.AnimController?.Collider;
                        if (collider == null || collider.Removed || !collider.Enabled) { continue; }

                        float rChar = Math.Clamp(ConvertUnits.ToDisplayUnits(collider.Radius), 18f, 140f);
                        float maxDist = radius + rChar + 16f;
                        float distSq = dx * dx + dy * dy;
                        if (distSq < minDistSq || distSq > maxDist * maxDist) { continue; }

                        float dist = MathF.Sqrt(distSq);
                        Vector2 outNormal = dist > 1e-4f ? new Vector2(dx / dist, dy / dist) : Vector2.UnitY;
                        float bearing = ShieldMath.VectorToAngleDeg(outNormal);
                        if (!ShieldMath.IsAngleInArc(bearing, resolvedFacingDeg, resolvedArcDeg)) { continue; }

                        Vector2 contactPoint = turretPos + outNormal * radius;
                        ProcessSubmarineRimContact(st, c, collider, subVel, contactPoint, outNormal, bearing, boost, stepDt, now);
                        if (!st.IsOperational) { break; }
                    }
                    continue;
                }

                // Submarine360 & SubmarinePhaseEmp cores on exact Adaptive Rounded Box contour
                if (!ShieldMath.TryGetSubmarineRoundedBox(sub, padding, out var env)) { continue; }
                float maxAabbX = env.HalfW + 170f;
                float maxAabbY = env.HalfH + 170f;
                float innerSdfFloor = -Math.Min(120f, env.CornerR);
                bool focused = st.FocusMode && st.ShieldDef.SupportsFocusMode;
                float focusArc = focused ? ShieldMath.ComputeEffectiveArcWidthDeg(st.ShieldDef, true) : 360f;

                for (int cIdx = 0; cIdx < chars.Count; cIdx++)
                {
                    var c = chars[cIdx];
                    if (c == null || c.CurrentHull != null || !ShieldManagerHelpers.IsCharacterHostileToTeam(c, subTeam)) { continue; }

                    Vector2 cPos = c.WorldPosition;
                    if (Math.Abs(cPos.X - env.Center.X) > maxAabbX || Math.Abs(cPos.Y - env.Center.Y) > maxAabbY) { continue; }

                    var collider = c.AnimController?.Collider;
                    if (collider == null || collider.Removed || !collider.Enabled) { continue; }

                    float rChar = Math.Clamp(ConvertUnits.ToDisplayUnits(collider.Radius), 18f, 140f);
                    float sdf = ShieldMath.EvaluateRoundedBoxSdf(cPos, in env, out Vector2 contactPoint, out Vector2 outNormal);
                    if (sdf > rChar + 16f || sdf < innerSdfFloor) { continue; }

                    float bearing = ShieldMath.VectorToAngleDeg(contactPoint - env.Center);
                    if (focused && !ShieldMath.IsAngleInArc(bearing, st.FacingAngleDeg, focusArc)) { continue; }

                    ProcessSubmarineRimContact(st, c, collider, subVel, contactPoint, outNormal, bearing, boost, stepDt, now);
                    if (!st.IsOperational) { break; }
                }
            }
        }

        private void ProcessSubmarineRimContact(
            ShieldRuntimeState st,
            Character enemy,
            PhysicsBody collider,
            Vector2 subVel,
            Vector2 contactPoint,
            Vector2 outNormal,
            float impactAngleDeg,
            float boost,
            float stepDt,
            double now)
        {
            float mass = Math.Max(1f, enemy.Mass);
            Vector2 relVel = collider.LinearVelocity - subVel;
            Vector2 bounceDeltaV = ShieldMath.ComputeRimBounceDeltaV(
                relVel,
                outNormal,
                mass,
                boost,
                maxOutwardSpeedCap: 13.5f,
                out float inwardRelSpeed);

            if (_rimTracker.TryConsumeContactCooldown(st.Item.ID, enemy.ID, now))
            {
                // Strict anti-cheese: ALWAYS drain contact HP & reset Recharge Delay (even on slow rim grind)
                float contactDrain = ShieldMath.ComputeRimContactDrain(mass, inwardRelSpeed);
                bool allowVfx = _rimTracker.CanEmitVfx(st.Item.ID, now);
                float rimIntensity = mass < 80f
                    ? Math.Clamp(0.34f + Math.Min(inwardRelSpeed, 6f) * 0.015f, 0.34f, 0.43f)
                    : Math.Clamp(0.55f + MathF.Log10(Math.Max(80f, mass) / 80f) * 0.22f + Math.Min(inwardRelSpeed, 8f) * 0.015f, 0.55f, 0.95f);

                var res = ApplySubmarineShieldDamage(
                    st,
                    contactDrain,
                    isEmp: false,
                    isEnergy: false,
                    contactPoint,
                    impactAngleDeg,
                    emitHitVfx: allowVfx,
                    vfxIntensityOverride: rimIntensity,
                    bypassFocusAndOvercharge: true);

                if (allowVfx && (res.Absorbed > 0f || res.Broke))
                {
                    _rimTracker.MarkVfxEmitted(st.Item.ID, now);
                }

                // Subtle Abyssal grind tactile feedback (Charybdis / Endworm / Latcher, Mass >= 400):
                // pulse overload warning & mild bridge hull tremor so Captain/Engineer feel boss pressure on the field.
                if (mass >= 400f && (res.Absorbed > 0f || res.Broke))
                {
                    TrySendSignal(st.Item, "1", "overload_out");
#if CLIENT
                    try
                    {
                        var controlled = Character.Controlled;
                        if (controlled != null && !controlled.Removed &&
                            st.Item?.Submarine != null && ReferenceEquals(controlled.Submarine, st.Item.Submarine) &&
                            Screen.Selected?.Cam != null)
                        {
                            float shakeAdd = Math.Clamp(1.8f + (mass - 400f) * 0.002f, 1.8f, 4.5f);
                            Screen.Selected.Cam.Shake = Math.Max(Screen.Selected.Cam.Shake, shakeAdd);
                        }
                    }
                    catch { }
#endif
                }

                // If contact shattered the shield, skip the bounce impulse so the monster breaks straight through!
                if (res.Broke || !st.IsOperational)
                {
                    return;
                }

                ApplyUniformRagdollImpulse(enemy, bounceDeltaV, subVel);
            }
            else if (bounceDeltaV.LengthSquared() > 1e-4f)
            {
                // Continuous anti-creep drag between 0.40 s bounce/drain ticks while shield remains operational
                float dragScale = RimRepulsionTracker.ComputeAntiCreepScale(stepDt);
                ApplyUniformRagdollImpulse(enemy, bounceDeltaV * dragScale, subVel);
            }
        }

        // ---- Submarine Shield Lookup & Interception API ----

        /// <summary>Populates <paramref name="results"/> with all operational non-breach-seal shields on <paramref name="sub"/>.</summary>
        public void GetActiveSubmarineShields(Submarine? sub, List<ShieldRuntimeState> results)
        {
            results.Clear();
            if (sub == null || sub.Removed) { return; }

            var list = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                if (ReferenceEquals(st.Item.Submarine, sub))
                {
                    results.Add(st);
                }
            }
        }

        public List<ShieldRuntimeState> GetActiveSubmarineShields(Submarine? sub)
        {
            var results = new List<ShieldRuntimeState>();
            GetActiveSubmarineShields(sub, results);
            return results;
        }

        public bool HasOperationalShield(Submarine? sub)
        {
            if (sub == null || sub.Removed) { return false; }
            var list = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < list.Count; i++)
            {
                var st = list[i];
                if (st?.Item != null && !st.Item.Removed && st.IsOperational && ReferenceEquals(st.Item.Submarine, sub))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Evaluates whether a turret-anchored directional shield or ship-wide 360° core covers an impact at
        /// <paramref name="worldPoint"/> (convenience overload using <see cref="ShieldRuntimeState.Item"/>'s submarine).
        /// </summary>
        public static bool DoesShieldCoverPoint(
            ShieldRuntimeState state,
            Vector2 worldPoint,
            Vector2? attackOrigin = null)
        {
            if (state?.Item == null) { return false; }
            return DoesShieldCoverPoint(state, state.Item.Submarine, worldPoint, out _, attackOrigin);
        }

        /// <summary>
        /// Evaluates whether a directional or 360-deg shield covers an impact at <paramref name="hitWorldPos"/>.
        /// Directional emitters evaluate turret-anchored local range &amp; arc via <see cref="ShieldMath.TryTestTurretLocalCoverage"/>;
        /// 360° / Focus cores evaluate against the whole-submarine hull envelope.
        /// </summary>
        public static bool DoesShieldCoverPoint(
            ShieldRuntimeState state,
            Submarine? sub,
            Vector2 hitWorldPos,
            out float impactAngleDeg,
            Vector2? attackOrigin = null)
        {
            if (state == null || state.ShieldDef == null)
            {
                impactAngleDeg = 0f;
                return false;
            }

            if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional &&
                state.Item != null && !state.Item.Removed)
            {
                GetTurretMountLimits(
                    state,
                    out float mountCenterDeg,
                    out float mountSweepDeg,
                    out float effectiveArcDeg,
                    out float localRadiusPx);
                ShieldMath.ResolveTurretArc(
                    state.FacingAngleDeg,
                    mountCenterDeg,
                    mountSweepDeg,
                    effectiveArcDeg,
                    out float resolvedFacingDeg,
                    out float resolvedArcDeg);

                Vector2 turretPos = GetTurretShieldOriginWorldPos(state.Item);
                Vector2 angleRef = attackOrigin.HasValue && Vector2.DistanceSquared(attackOrigin.Value, turretPos) >= 1f
                    ? attackOrigin.Value - turretPos
                    : hitWorldPos - (turretPos - ShieldMath.AngleDegToVector(mountCenterDeg) * 60f);
                impactAngleDeg = angleRef.LengthSquared() >= 1f
                    ? ShieldMath.VectorToAngleDeg(angleRef)
                    : mountCenterDeg;

                return ShieldMath.TryTestTurretLocalCoverage(
                    turretPos,
                    localRadiusPx,
                    resolvedFacingDeg,
                    resolvedArcDeg,
                    mountCenterDeg,
                    hitWorldPos,
                    attackOrigin,
                    out _);
            }

            Vector2 origin;
            if (sub == null || !ShieldMath.TryGetSubmarineCenter(sub, out origin))
            {
                origin = sub != null ? sub.WorldPosition : (state.Item?.WorldPosition ?? Vector2.Zero);
            }

            Vector2 delta = hitWorldPos - origin;
            if (delta.LengthSquared() < 1f && state.Item != null)
            {
                delta = hitWorldPos - state.Item.WorldPosition;
            }
            impactAngleDeg = ShieldMath.VectorToAngleDeg(delta);

            float effectiveArcWidthDeg = ShieldMath.ComputeEffectiveArcWidthDeg(state.ShieldDef, state.FocusMode);
            if (effectiveArcWidthDeg >= 359.5f)
            {
                return true;
            }

            return ShieldMath.IsAngleInArc(impactAngleDeg, state.FacingAngleDeg, effectiveArcWidthDeg);
        }

        /// <summary>
        /// Routes an incoming external submarine/outpost attack across covering shields in priority order:
        /// 1) Directional Arc Emitters covering the impact angle (highest kW efficiency),
        /// 2) Phase-Null EMP/Energy Barrier (prioritized for EMP/energy hits),
        /// 3) Aegis-360 Full-Hull Containment Core.
        /// Returns true if at least one shield engaged (check <paramref name="overflowRatio"/> == 0 for full block).
        /// </summary>
        public bool TryInterceptSubmarineAttack(
            Submarine sub,
            Vector2 hitWorldPos,
            Vector2 attackOriginWorldPos,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            bool isCrushDepth,
            Character? attacker,
            out ShieldRuntimeState? primaryShield,
            out float overflowRatio)
        {
            primaryShield = null;
            overflowRatio = 1.0f;

            if (sub == null || sub.Removed || rawDamage <= 0f)
            {
                return false;
            }

            CharacterTeamType effectiveSubTeam = ShieldManagerHelpers.ResolveEffectiveSubmarineShieldTeam(sub);
            bool isFriendlyAttacker = attacker != null && ShieldManagerHelpers.IsCharacterFriendlyToTeam(attacker, effectiveSubTeam);

            bool useScratch = !_interceptScratchInUse;
            List<ShieldRuntimeState> active;
            List<(ShieldRuntimeState State, float Angle, int Priority)> candidates;
            if (useScratch)
            {
                _interceptScratchInUse = true;
                active = _activeShieldScratch;
                candidates = _candidateScratch;
                active.Clear();
                candidates.Clear();
            }
            else
            {
                active = new List<ShieldRuntimeState>(4);
                candidates = new List<(ShieldRuntimeState State, float Angle, int Priority)>(4);
            }

            try
            {
                GetActiveSubmarineShields(sub, active);
                if (active.Count == 0)
                {
                    return false;
                }

                // Build prioritized candidates that cover this impact angle (and crush-depth capability if applicable)
                for (int i = 0; i < active.Count; i++)
                {
                    var st = active[i];
                    if (isCrushDepth && !ShieldMath.CanBufferCrushDepth(st.ShieldDef, st.IsEnabled, st.IsOperational, st.FocusMode))
                    {
                        continue;
                    }

                    Vector2? effectiveOrigin = Vector2.DistanceSquared(attackOriginWorldPos, hitWorldPos) > 1f
                        ? attackOriginWorldPos
                        : (Vector2?)null;
                    if (!DoesShieldCoverPoint(st, sub, hitWorldPos, out float angle, effectiveOrigin))
                    {
                        continue;
                    }

                    int priority;
                    if ((isEmp || isEnergy) && st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp)
                    {
                        // Phase-Null intercepts EMP/energy threats first to protect conventional emitters
                        priority = 0;
                    }
                    else if (st.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
                    {
                        priority = 1;
                    }
                    else if (st.ShieldDef.Category == ShieldCategory.SubmarinePhaseEmp)
                    {
                        priority = 2;
                    }
                    else
                    {
                        priority = 3; // Submarine360 hull bubble catches everything else
                    }

                    candidates.Add((st, angle, priority));
                }

                if (candidates.Count == 0)
                {
                    return false;
                }

                if (candidates.Count > 1)
                {
                    candidates.Sort(CandidatePriorityComparison);
                }

                float remainingRatio = 1.0f;
                bool anyAbsorbed = false;

                for (int i = 0; i < candidates.Count && remainingRatio > 0.0001f; i++)
                {
                    var (st, angle, _) = candidates[i];
                    float sliceDamage = rawDamage * remainingRatio;

                    var res = ApplySubmarineShieldDamage(st, sliceDamage, isEmp, isEnergy, hitWorldPos, angle, isFriendlyAttacker: isFriendlyAttacker);
                    if (res.Absorbed > 0f || res.Broke)
                    {
                        anyAbsorbed = true;
                        primaryShield ??= st;
                        remainingRatio *= res.OverflowRatio;
                    }
                }

                overflowRatio = anyAbsorbed ? Math.Clamp(remainingRatio, 0f, 1f) : 1.0f;
                return anyAbsorbed;
            }
            finally
            {
                if (useScratch)
                {
                    active.Clear();
                    candidates.Clear();
                    _interceptScratchInUse = false;
                }
            }
        }

        /// <summary>Convenience alias for damage absorption callers.</summary>
        public bool TryAbsorbSubmarineDamage(
            Submarine sub,
            Vector2 hitWorldPos,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            out ShieldRuntimeState? primaryShield,
            out float overflowRatio)
        {
            return TryInterceptSubmarineAttack(
                sub,
                hitWorldPos,
                hitWorldPos,
                rawDamage,
                isEmp,
                isEnergy,
                isCrushDepth: false,
                attacker: null,
                out primaryShield,
                out overflowRatio);
        }

        /// <summary>
        /// Pure predicate suppressing friendly-attacker exterior EMP hits (e.g., crew tossing EMP grenades outside
        /// their own hull) from interacting with submarine shields or harvesting free capacitor charge.
        /// </summary>
        public static bool ShouldIgnoreFriendlyExteriorEmp(bool isEmp, bool isFriendlyAttacker) =>
            isEmp && isFriendlyAttacker;

        /// <summary>
        /// Pure calculation of linked/inline capacitor charge harvested (kW-min) from a hostile EMP impact
        /// on an EMP-hardened core (<c>subshield_phase_emp</c>). Never restores direct shield HP.
        /// </summary>
        public static float ComputeEmpCapacitorHarvestKwMin(float rawEmpDamage, float empChargeConversionRatio)
        {
            if (!float.IsFinite(rawEmpDamage) || rawEmpDamage <= 0f ||
                !float.IsFinite(empChargeConversionRatio) || empChargeConversionRatio <= 0f)
            {
                return 0f;
            }
            return (rawEmpDamage * empChargeConversionRatio) / 40f;
        }

        /// <summary>
        /// Applies damage to a single submarine shield, honoring Overcharge absorption bonus (+35%),
        /// Focus Mode scaling (0.50x), combined DR floors (0.25x kinetic / 0.15x energy/EMP),
        /// rim-contact Focus/Overcharge exemption, Phase-Null hostile EMP capacitor harvesting (zero direct HP heal),
        /// MaxCondition-scaled wear, back-EMF collapse surges, wiring pulse outputs, and VFX events.
        /// </summary>
        public AbsorptionResult ApplySubmarineShieldDamage(
            ShieldRuntimeState state,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Vector2 hitWorldPos,
            float impactAngleDeg,
            bool emitHitVfx = true,
            float? vfxIntensityOverride = null,
            bool bypassFocusAndOvercharge = false,
            bool isFriendlyAttacker = false)
        {
            var def = state.ShieldDef;
            var rules = ShieldDefinitions.GlobalRules;

            int hardeningLevel = GetUpgradeLevel(state.Item, UpgradeIdentHardening);
            float hardeningDamageMult = ShieldMath.ComputeHardeningDamageMultiplier(hardeningLevel);
            int rebootLevel = GetUpgradeLevel(state.Item, UpgradeIdentReboot);
            float rebootMult = ShieldMath.ComputeRebootTimeMultiplier(rebootLevel);

            float scaleMult = 1.0f;
            float empMult = ShieldDefinitions.GetEffectiveEmpMultiplier(def) * hardeningDamageMult;
            float energyMult = def.EnergyMultiplier * hardeningDamageMult;

            if (!bypassFocusAndOvercharge)
            {
                // Focus Directional Mode concentrates 360-deg cores into a reinforced 30-deg sector (0.50x drain)
                float focusMult = ShieldMath.ComputeFocusDamageMultiplier(def, state.FocusMode);
                if (focusMult != 1.0f)
                {
                    scaleMult *= focusMult;
                }

                // Overcharge reduces effective shield drain (+35% absorption efficiency)
                if (state.OverchargeMode && def.SupportsOvercharge)
                {
                    scaleMult /= (1f + rules.OverchargeAbsorptionBonus);
                }
            }

            // Enforce combined submarine DR floors (0.25x kinetic, 0.15x energy/EMP) before absorption.
            // Submarine shields operate underwater by design; pass isUnderwater=false so submarine HP values
            // match ShieldDefinitions.xml directly without stacking personal-suit underwater penalties.
            float combinedMult = ShieldMath.ComputeSubmarineCombinedDamageMultiplier(
                scaleMult,
                isEmp,
                isEnergy,
                empMult,
                energyMult);
            var res = ShieldMath.ComputeAbsorption(
                state.CurrentHp,
                rawDamage,
                isEmp: false,
                isEnergy: false,
                empMult: 1.0f,
                energyMult: 1.0f,
                isUnderwater: false,
                frontBoostMult: combinedMult,
                underwaterEmpMult: rules.UnderwaterEmpMultiplier,
                underwaterEnergyMult: rules.UnderwaterEnergyMultiplier);

            if (res.Absorbed <= 0f && !res.Broke)
            {
                return res;
            }

            state.CurrentHp = res.RemainingHp;
            state.LastImpactAngleDeg = ShieldMath.NormalizeAngleDeg(impactAngleDeg);
            state.LastHitTime = Timing.TotalTime;
            state.LastHitWorldPos = hitWorldPos;
            _hitPulseUntil[state.Item] = state.LastHitTime + 0.45;
            if (state.Item.ID != 0)
            {
                _lastSubImpact[state.Item.ID] = (state.LastImpactAngleDeg, state.LastHitTime);
            }

            // Phase-Null hostile EMP-to-capacitor harvesting: converts a fraction of hostile EMP impulse
            // exclusively into linked/inline capacitor charge (never heals CurrentHp; friendly EMP yields 0).
            if (isEmp && !isFriendlyAttacker && def.EmpChargeConversionRatio > 0.01f && !res.Broke)
            {
                float capGain = ComputeEmpCapacitorHarvestKwMin(rawDamage, def.EmpChargeConversionRatio);
                var cap = GetCachedCapacitorBinding(state.Item).BestDisplayCap;
                if (cap != null && capGain > 0f)
                {
                    using (InternalConditionMutationScope.Enter())
                    {
                        cap.Charge = Math.Min(cap.Capacity, cap.Charge + capGain);
                    }
                }
            }

            // Recharge delay & lockouts (scaled by Rapid Recovery Coils station upgrade)
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, def.RechargeDelay * rebootMult);
            if (res.Broke)
            {
                state.LockoutTimer = Math.Max(state.LockoutTimer, def.CollapseLockout * rebootMult);
                TriggerBackEmfSurge(state);
            }
            // Standard shields (EmpMultiplier >= 1.0) trip immediately on EMP; EMP-hardened cores
            // (EmpMultiplier < 1.0, e.g. Heavy Core) stay online to absorb EMP and only take their
            // short EMP lockout (3.0 s) if an EMP hit actually collapses them.
            bool triggerEmpLockout = isEmp && (def.EmpMultiplier >= 1.0f || res.Broke);
            if (triggerEmpLockout)
            {
                state.EmpLockoutTimer = Math.Max(state.EmpLockoutTimer, def.EmpLockoutDuration * rebootMult);
            }

            // Condition deterioration proportional to absorbed damage, scaled by MaxCondition / 100.
            // Exterior directional emitters route wear onto their interior linked/inline capacitor loader so bots never attempt EVA repairs.
            if (def.ConditionWearPer100Dmg > 0f && state.Item != null && !state.Item.Removed)
            {
                float wearFraction = (res.Absorbed / 100f) * def.ConditionWearPer100Dmg * 0.01f;
                ApplyShieldConditionWear(state.Item, def, wearFraction);
            }

            state.MarkDirty();

            // Immediate impact wiring signals (`hit_detected_out` & `impact_angle_out`)
            if (state.Item != null && !state.Item.Removed)
            {
                state.Item.SendSignal("1", "hit_detected_out");
                state.Item.SendSignal(ShieldManagerHelpers.FormatAngleIntString(state.LastImpactAngleDeg), "impact_angle_out");
                if (res.Broke || triggerEmpLockout)
                {
                    state.Item.SendSignal("1", "overload_out");
                }
            }

            if (emitHitVfx)
            {
                float intensity = vfxIntensityOverride.HasValue && float.IsFinite(vfxIntensityOverride.Value)
                    ? Math.Clamp(vfxIntensityOverride.Value, 0.20f, 2.0f)
                    : (state.MaxHp > 1f ? Math.Clamp(res.Absorbed / (state.MaxHp * 0.20f), 0.35f, 1.6f) : 1f);
                ShieldEventHub.RaiseShieldHitVfx(new ShieldHitEventArgs
                {
                    ItemId = state.Item?.ID ?? 0,
                    HitWorldPos = hitWorldPos,
                    DamageAbsorbed = res.Absorbed,
                    Intensity = intensity,
                    IsEmp = isEmp,
                    Broke = res.Broke,
                    IsSubmarine = true,
                    IsDome = false,
                    ImpactAngleDeg = state.LastImpactAngleDeg,
                    ShieldColor = def.ShieldColor
                });
            }

            if (res.Broke)
            {
                ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                {
                    ItemId = state.Item?.ID ?? 0,
                    WorldPos = hitWorldPos,
                    IsEmp = isEmp,
                    IsSubmarine = true,
                    IsDome = false,
                    ShieldColor = def.CollapseColor
                });
            }

            ShieldEventHub.RaiseShieldStateChanged(state);
            return res;
        }

        private void TriggerBackEmfSurge(ShieldRuntimeState state)
        {
            var item = state.Item;
            if (item == null || item.Removed) { return; }

            try
            {
                using (InternalConditionMutationScope.Enter())
                {
                    // Apply mild back-EMF surge wear (-5% condition) ONLY to directly wired upstream junction boxes
                    var powered = GetPrimaryPowered(item);
                    var recipients = powered?.powerIn?.Recipients;
                    if (recipients != null)
                    {
                        for (int i = 0; i < recipients.Count; i++)
                        {
                            var conn = recipients[i];
                            if (conn?.Item == null || conn.Item.Removed || ReferenceEquals(conn.Item, item)) { continue; }
                            var pt = conn.Item.GetComponent<PowerTransfer>();
                            if (pt != null && conn.Item.Condition > 10f)
                            {
                                conn.Item.Condition = Math.Max(10f, conn.Item.Condition - conn.Item.MaxCondition * 0.05f);
                            }
                        }
                    }

                    // Slightly dip connected shield capacitor charge on collapse
                    var cap = GetCachedCapacitorBinding(item).BestDisplayCap;
                    if (cap != null && cap.Charge > 0.1f)
                    {
                        cap.Charge = Math.Max(0f, cap.Charge - cap.Capacity * 0.10f);
                    }
                }
            }
            catch
            {
                // Defensive against custom wiring setups
            }
        }

        // ---- Signal Wiring & CustomInterface Handlers ----

        private void EmitShieldOutputs(ShieldRuntimeState state, double now, PowerContainer? cap)
        {
            var item = state.Item;
            if (item == null || item.Removed) { return; }

            int hpPct = (int)Math.Round(state.NormalizedCharge * 100f);
            item.SendSignal(ShieldManagerHelpers.FormatPctIntString(hpPct), "shield_hp_out");
            bool stateOutActive = state.ShieldDef.Category == ShieldCategory.SubmarineBreachSeal
                ? (state.IsOperational && state.ActiveSealedBreachCount > 0)
                : state.IsOperational;
            item.SendSignal(stateOutActive ? "1" : "0", "state_out");

            if (state.ShieldDef.SupportsFocusMode)
            {
                item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
            }

            bool hitActive = _hitPulseUntil.TryGetValue(item, out double until) && now <= until;
            item.SendSignal(hitActive ? "1" : "0", "hit_detected_out");

            if (state.ShieldDef.Category != ShieldCategory.SubmarineBreachSeal)
            {
                string capStr = cap != null
                    ? ShieldManagerHelpers.FormatPctIntString(cap.ChargePercentage)
                    : ShieldManagerHelpers.FormatPctIntString(hpPct);
                item.SendSignal(capStr, "capacitor_charge_out");
                item.SendSignal(ShieldManagerHelpers.FormatAngleIntString(state.LastImpactAngleDeg), "impact_angle_out");
            }

            bool overloaded = state.IsCollapsed || state.IsEmpDisrupted;
            item.SendSignal(overloaded ? "1" : "0", "overload_out");

            item.SendSignal(ShieldManagerHelpers.FormatPctIntString(item.ConditionPercentage), "condition_out");
            TrySendSignal(item, ShieldManagerHelpers.FormatKwIntString(state.LivePowerDemandKw), "power_load_out");
        }

        private void ApplyShieldConditionWear(Item item, ShieldDefinition def, float wearFraction)
        {
            if (item == null || item.Removed || !float.IsFinite(wearFraction) || wearFraction <= 0f) { return; }

            Item? wearTarget = item;
            if (def.Category == ShieldCategory.SubmarineDirectional)
            {
                // Route exterior turret / retrofit wear onto linked/inline interior capacitor loader
                // so AI bots never venture outside on suicidal EVA repairs (matching vanilla turrets).
                var cap = GetCachedCapacitorBinding(item).BestDisplayCap;
                wearTarget = (cap?.Item != null && !cap.Item.Removed) ? cap.Item : null;
            }

            if (wearTarget == null || wearTarget.Removed || wearTarget.MaxCondition <= 0f) { return; }
            using (InternalConditionMutationScope.Enter())
            {
                wearTarget.Condition = Math.Max(0f, wearTarget.Condition - wearTarget.MaxCondition * wearFraction);
            }
        }

        private static void EmitAuthoritativeToggleCue(Item? item)
        {
            if (item == null || item.Removed) { return; }
            ShieldEventHub.RaiseShieldAudioCue(new ShieldAudioCueEventArgs(
                item.ID,
                "ActivateToggle",
                item.WorldPosition,
                volumeScale: 0.70f,
                isSubmarine: true));
        }

        private void TickConsoles()
        {
            for (int i = 0; i < _trackedConsoles.Count; i++)
            {
                var console = _trackedConsoles[i];
                if (console == null || console.Removed) { continue; }
                var cs = _consoleStates.GetOrCreateValue(console);
                SyncConsoleStateFromTargets(console, cs);

                var powered = GetPrimaryPowered(console);
                bool hasPower = console.Condition > 0.1f && (powered == null || powered.Voltage >= powered.MinVoltage || powered.HasPower);
                if (!hasPower) { continue; }

                console.SendSignal(ShieldManagerHelpers.FormatPctIntString(console.ConditionPercentage), "condition_out");
            }
        }

        private void HandleSubShieldSignal(Item item, Signal signal, Connection connection)
        {
            if (item == null || connection == null) { return; }

            string id = item.Prefab?.Identifier.Value ?? string.Empty;
            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!ShieldDefinitions.TryGet(id, out var def) || !def.IsSubmarine)
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return; }

            string pin = connection.Name ?? string.Empty;
            string val = (signal.value ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(val)) { return; }

            bool dirty = false;

            if (pin.Equals("toggle", StringComparison.OrdinalIgnoreCase))
            {
                if (ShieldManagerHelpers.IsTruthySignal(val))
                {
                    // Rising-edge debounce matching vanilla LightComponent.IgnoreContinuousToggle:
                    // prevents 60 Hz strobe & Reliable MP packet flood when wired to a Lever/Switch/Water Detector.
                    double now = Timing.TotalTime;
                    bool isContinuousHold = _lastToggleSignalTime.TryGetValue(item, out double lastToggle) &&
                                            now >= lastToggle &&
                                            (now - lastToggle) <= ToggleDebounceWindowSec;
                    _lastToggleSignalTime[item] = now;
                    if (!isContinuousHold)
                    {
                        state.IsEnabled = !state.IsEnabled;
                        if (!state.IsEnabled)
                        {
                            if (state.OverchargeMode) { state.OverchargeMode = false; }
                            if (def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                        }
                        EmitAuthoritativeToggleCue(item);
                        SyncBreachSealController(item, item.Submarine != null && ShieldManagerHelpers.IsItemMounted(item), state.IsEnabled, syncNetworkEvent: true);
                        dirty = true;
                    }
                }
                else
                {
                    _lastToggleSignalTime.Remove(item);
                }
            }
            else if (pin.Equals("set_state", StringComparison.OrdinalIgnoreCase))
            {
                bool next = ShieldManagerHelpers.IsTruthySignal(val);
                if (state.IsEnabled != next)
                {
                    state.IsEnabled = next;
                    if (!state.IsEnabled)
                    {
                        if (state.OverchargeMode) { state.OverchargeMode = false; }
                        if (def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                    }
                    EmitAuthoritativeToggleCue(item);
                    SyncBreachSealController(item, item.Submarine != null && ShieldManagerHelpers.IsItemMounted(item), state.IsEnabled, syncNetworkEvent: true);
                    dirty = true;
                }
            }
            else if (pin.Equals("focus_mode_in", StringComparison.OrdinalIgnoreCase))
            {
                if (def.SupportsFocusMode)
                {
                    bool next = ShieldManagerHelpers.IsTruthySignal(val);
                    bool prevFocus = state.FocusMode;
                    ShieldControlDispatcher.ApplyFocusMode(state, next);
                    if (state.FocusMode != prevFocus)
                    {
                        if (state.FocusMode && def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                        TrySendSignal(item, state.FocusMode ? "1" : "0", "focus_mode_out");
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("position_in", StringComparison.OrdinalIgnoreCase))
            {
                // Periscope aiming pin: Barotrauma's Controller.SecondaryUse negates Y before VectorToAngle
                // (emitting CW degrees: 90° = ventral/down, 270° = dorsal/up), so negate to convert to world CCW bearing.
                if (def.SupportsSteering && !state.FixedMode &&
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float angleDeg) &&
                    float.IsFinite(angleDeg))
                {
                    float norm = ClampFacingForShield(state, ConvertPeriscopeAngleToWorldDeg(angleDeg));
                    if (Math.Abs(ShieldMath.DeltaAngleDeg(norm, state.FacingAngleDeg)) > 0.25f)
                    {
                        state.FacingAngleDeg = norm;
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("trigger_in", StringComparison.OrdinalIgnoreCase))
            {
                // Hybrid T3 Periscope ("Gun Control") state machine:
                // - Click when OFF -> turns shield ON immediately (0 ms latency).
                // - Quick tap (< 0.45 s) when ON -> toggles shield OFF on release.
                // - Hold (>= 0.45 s) when ON -> engages Overcharge Surge until released, keeping shield ON.
                _periscopeTriggerStates.TryGetValue(item, out var trigState);
                bool isEnabled = state.IsEnabled;
                bool overcharge = state.OverchargeMode;
                bool trigChanged = StepPeriscopeTriggerSignal(
                    ref trigState,
                    ShieldManagerHelpers.IsTruthySignal(val),
                    Timing.TotalTime,
                    def.SupportsOvercharge,
                    ref isEnabled,
                    ref overcharge);

                if (trigState.TriggerHeld)
                {
                    _periscopeTriggerStates[item] = trigState;
                }
                else
                {
                    _periscopeTriggerStates.Remove(item);
                }

                if (trigChanged)
                {
                    bool prevEnabled = state.IsEnabled;
                    state.IsEnabled = isEnabled;
                    state.OverchargeMode = overcharge;
                    if (!state.IsEnabled && def.BufferCrushDepth)
                    {
                        RefreshCrushBufferStatus(item.Submarine);
                    }
                    if (prevEnabled != state.IsEnabled)
                    {
                        EmitAuthoritativeToggleCue(item);
                    }
                    dirty = true;
                }
            }
            else if (pin.Equals("set_angle", StringComparison.OrdinalIgnoreCase))
            {
                // Explicit angle input (0-360°): works on directional emitters (even in Fixed Mode) AND Focus-capable cores!
                if ((def.SupportsSteering || def.SupportsFocusMode) &&
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float angleDeg) &&
                    float.IsFinite(angleDeg))
                {
                    float norm = ClampFacingForShield(state, angleDeg);
                    if (Math.Abs(ShieldMath.DeltaAngleDeg(norm, state.FacingAngleDeg)) > 0.25f)
                    {
                        state.FacingAngleDeg = norm;
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("set_recharge_rate", StringComparison.OrdinalIgnoreCase))
            {
                if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float pct) &&
                    float.IsFinite(pct))
                {
                    float normPct = pct > 1.0f ? pct * 0.01f : pct;
                    normPct = Math.Clamp(normPct, 0.10f, 1.0f);
                    if (Math.Abs(normPct - state.RechargeRatePct) > 0.01f)
                    {
                        state.RechargeRatePct = normPct;
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("overcharge_in", StringComparison.OrdinalIgnoreCase))
            {
                if (def.SupportsOvercharge)
                {
                    bool next = ShieldManagerHelpers.IsTruthySignal(val) && state.IsEnabled;
                    if (state.OverchargeMode != next)
                    {
                        state.OverchargeMode = next;
                        dirty = true;
                    }
                }
            }

            if (dirty)
            {
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
                SyncConsolesOnSubmarine(item.Submarine);
            }
        }

        /// <summary>
        /// Authoritative control handler subscribed to <see cref="ShieldControlDispatcher.OnSubmarineControlRequested"/>.
        /// Processes Barotrauma-native diegetic UI interactions (Singleplayer direct and Multiplayer <see cref="AegisControlPacket"/>)
        /// strictly through <c>subshield_console</c> scoped to a single linked/same-sub shield unit (<paramref name="targetItemId"/> &gt; 0).
        /// Bulk grid-wide console commands (<paramref name="targetItemId"/> == 0) are rejected so operators activate shields individually
        /// one unit at a time while preserving multi-shield stacking. Submarine shield generators/emitters/breach-seals are
        /// hardware-only and reject direct UI control here (circuit wiring remains active via <see cref="HandleSubShieldSignal"/>).
        /// </summary>
        internal bool HandleSubmarineControlRequest(Item item, ShieldControlOp op, float value, Character? actor, ushort targetItemId)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || item.Removed) { return false; }

            string id = item.Prefab?.Identifier.Value ?? string.Empty;
            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return HandleConsoleControl(item, op, value, targetItemId);
            }

            // Periscope HUD button toggle for turret-mounted Bastion shield
            if (op == ShieldControlOp.SetEnabled &&
                targetItemId != 0 &&
                item.GetComponent<Controller>() != null &&
                Entity.FindEntityByID(targetItemId) is Item targetTurret &&
                !targetTurret.Removed &&
                ShieldStateStore.IsTurretShieldAddon(targetTurret))
            {
                var targetState = ShieldStateStore.GetOrCreate(targetTurret);
                if (targetState == null) { return false; }

                bool nextEnabled = value >= 0.5f;
                bool changed = targetState.IsEnabled != nextEnabled;
                targetState.IsEnabled = nextEnabled;
                if (!nextEnabled)
                {
                    targetState.OverchargeMode = false;
                }
                if (changed)
                {
                    EmitAuthoritativeToggleCue(targetTurret);
                }
                targetState.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(targetState);
                SyncConsolesOnSubmarine(targetTurret.Submarine);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Converts a Barotrauma periscope <c>position_out</c> angle (clockwise: 0° right, 90° down, 270° up)
        /// into Aegis world CCW bearing degrees (0° right/bow, 90° up/dorsal, 270° down/ventral).
        /// </summary>
        public static float ConvertPeriscopeAngleToWorldDeg(float periscopeDeg)
        {
            return ShieldMath.NormalizeAngleDeg(-periscopeDeg);
        }

        internal bool HandleConsoleControl(Item console, ShieldControlOp op, float value, ushort targetItemId = 0)
        {
            // Individual per-unit activation only: bulk All-Grid broadcast (targetItemId == 0) is strictly rejected.
            if (targetItemId == 0) { return false; }
            if (console == null || console.Removed || console.Condition <= 0.1f || !IsMountedForConsoleDiscovery(console)) { return false; }

            var powered = GetPrimaryPowered(console);
            if (powered != null && powered.Voltage < powered.MinVoltage && !powered.HasPower)
            {
                return false;
            }

            var cs = _consoleStates.GetOrCreateValue(console);
            bool useScratch = !_handleConsoleScratchInUse;
            List<ShieldRuntimeState> targets;
            if (useScratch)
            {
                _handleConsoleScratchInUse = true;
                targets = _handleConsoleTargetsScratch;
            }
            else
            {
                targets = new List<ShieldRuntimeState>(4);
            }

            try
            {
                GetConsoleTargetShields(console, targets);

                // Per-unit scoped control: strictly validate targetItemId is within this console's target grid,
                // leave all other shields untouched (preserving multi-shield stacking), and avoid firing console
                // broadcast wire outputs (which would clobber other wired shields).
                ShieldRuntimeState? target = null;
                for (int i = 0; i < targets.Count; i++)
                {
                    var candidate = targets[i];
                    if (candidate?.Item != null && !candidate.Item.Removed && candidate.Item.ID == targetItemId)
                    {
                        target = candidate;
                        break;
                    }
                }

                if (target == null || target.ShieldDef == null || !IsConsoleManageableShield(target))
                {
                    return false;
                }

                bool applied = ApplySingleTargetConsoleOp(target, op, value);
                if (!applied)
                {
                    return false;
                }

                target.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(target);
                SyncConsoleStateFromTargets(console, cs);
                SyncConsolesOnSubmarine(target.Item?.Submarine);
                return true;
            }
            finally
            {
                if (useScratch)
                {
                    targets.Clear();
                    _handleConsoleScratchInUse = false;
                }
            }
        }

        private bool ApplySingleTargetConsoleOp(ShieldRuntimeState target, ShieldControlOp op, float value)
        {
            if (!float.IsFinite(value)) { return false; }

            var def = target.ShieldDef;
            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                {
                    bool enabled = value >= 0.5f;
                    bool changed = target.IsEnabled != enabled;
                    target.IsEnabled = enabled;
                    if (!enabled)
                    {
                        if (target.OverchargeMode) { target.OverchargeMode = false; }
                        if (def.BufferCrushDepth) { RefreshCrushBufferStatus(target.Item?.Submarine); }
                    }
                    if (changed)
                    {
                        EmitAuthoritativeToggleCue(target.Item);
                    }
                    return true;
                }

                case ShieldControlOp.SetFocusMode:
                {
                    if (!def.SupportsFocusMode) { return false; }
                    ShieldControlDispatcher.ApplyFocusMode(target, value >= 0.5f);
                    if (target.FocusMode && def.BufferCrushDepth) { RefreshCrushBufferStatus(target.Item?.Submarine); }
                    TrySendSignal(target.Item, target.FocusMode ? "1" : "0", "focus_mode_out");
                    return true;
                }

                case ShieldControlOp.SetOvercharge:
                {
                    if (!def.SupportsOvercharge) { return false; }
                    bool enableOvercharge = value >= 0.5f;
                    if (enableOvercharge && !target.IsEnabled) { return false; }
                    target.OverchargeMode = enableOvercharge;
                    return true;
                }

                case ShieldControlOp.SetFixedMode:
                {
                    if (!def.SupportsFixedMode) { return false; }
                    target.FixedMode = value >= 0.5f;
                    return true;
                }

                case ShieldControlOp.SetFacingAngle:
                {
                    if (ShieldDefinitions.IsTurretAddonDefinition(def)) { return false; }
                    if (!def.SupportsSteering && !def.SupportsFocusMode) { return false; }
                    if (def.Category == ShieldCategory.SubmarineDirectional && target.FixedMode) { return false; }
                    target.FacingAngleDeg = ClampFacingForShield(target, value);
                    return true;
                }

                case ShieldControlOp.SetRechargeRate:
                {
                    target.RechargeRatePct = Math.Clamp(value, 0.10f, 1.0f);
                    return true;
                }

                default:
                    return false;
            }
        }

        private static void TrySendSignal(Item? item, string value, string connectionName)
        {
            if (item == null || item.Removed || item.Connections == null) { return; }
            item.SendSignal(value, connectionName);
        }

        private static int GetConsoleTargetSortOrder(ShieldCategory category)
        {
            switch (category)
            {
                case ShieldCategory.Submarine360: return 0;
                case ShieldCategory.SubmarinePhaseEmp: return 1;
                case ShieldCategory.SubmarineDirectional: return 2;
                case ShieldCategory.SubmarineBreachSeal: return 3;
                default: return 4;
            }
        }

        private static int CompareConsoleTargets(ShieldRuntimeState? a, ShieldRuntimeState? b)
        {
            if (ReferenceEquals(a, b)) { return 0; }
            if (a == null) { return 1; }
            if (b == null) { return -1; }

            int rankA = GetConsoleTargetSortOrder(a.ShieldDef?.Category ?? ShieldCategory.SubmarineBreachSeal);
            int rankB = GetConsoleTargetSortOrder(b.ShieldDef?.Category ?? ShieldCategory.SubmarineBreachSeal);
            int cmp = rankA.CompareTo(rankB);
            if (cmp != 0) { return cmp; }

            ushort idA = a.Item?.ID ?? 0;
            ushort idB = b.Item?.ID ?? 0;
            return idA.CompareTo(idB);
        }

        public const int HeavyCoreSwapMinSubTier = 3;
        public const float HeavyCoreSwapMinDifficulty = 50f;
        public const int LargeRetrofitSwapMinSubTier = 2;
        public const float LargeRetrofitSwapMinDifficulty = 35f;

        /// <summary>
        /// Pure mounted-gating predicate for attachable swappable shields (<c>subshield_core_360</c>,
        /// <c>subshield_phase_emp</c>, <c>subshield_retrofit_small</c>, <c>subshield_retrofit_large</c>):
        /// returns true only when the prefab is swappable, attachable, and actively bolted onto a submarine,
        /// keeping unmounted spares in crates/shelves hidden from Outpost Customize while making mounted units
        /// on any vanilla submarine swappable automatically.
        /// </summary>
        internal static bool ComputeAttachableAllowSwapping(bool hasSwappablePrefab, bool isAttachable, bool isMounted)
        {
            return hasSwappablePrefab && isAttachable && isMounted;
        }

        /// <summary>
        /// Campaign progression gate for in-place Shipyard swaps on attachable lower-tier shields:
        /// blocks early-campaign upgrades from <c>subshield_core_360</c> -&gt; <c>subshield_phase_emp</c>
        /// (requires unlocked Heavy Core recipe OR Tier 3 sub at Biome 4 difficulty &gt;= 50) and
        /// <c>subshield_retrofit_small</c> -&gt; <c>subshield_retrofit_large</c>
        /// (requires unlocked Large Retrofit recipe OR Tier 2+ sub at Biome 3 difficulty &gt;= 35).
        /// Always permits swaps in non-Campaign modes (Sandbox / Sub Editor), when a <c>PendingItemSwap</c>
        /// is already queued, or for downgrades/re-swaps from higher-tier units.
        /// </summary>
        internal static bool ComputeAttachableAllowSwapping(
            bool hasSwappablePrefab,
            bool isAttachable,
            bool isMounted,
            string? itemIdentifier,
            bool isCampaign,
            int subTier,
            float campaignDifficulty,
            bool hasTargetUpgradeRecipe,
            bool hasPendingSwap = false)
        {
            if (!ComputeAttachableAllowSwapping(hasSwappablePrefab, isAttachable, isMounted))
            {
                return false;
            }
            if (!isCampaign || hasPendingSwap || string.IsNullOrWhiteSpace(itemIdentifier))
            {
                return true;
            }

            float safeDiff = float.IsFinite(campaignDifficulty) ? campaignDifficulty : 0f;
            if (itemIdentifier.Equals(ShieldDefinitions.IdSubCore360, StringComparison.OrdinalIgnoreCase))
            {
                return hasTargetUpgradeRecipe ||
                       (subTier >= HeavyCoreSwapMinSubTier && safeDiff >= HeavyCoreSwapMinDifficulty);
            }
            if (itemIdentifier.Equals(ShieldDefinitions.IdSubRetrofitSmall, StringComparison.OrdinalIgnoreCase))
            {
                return hasTargetUpgradeRecipe ||
                       (subTier >= LargeRetrofitSwapMinSubTier && safeDiff >= LargeRetrofitSwapMinDifficulty);
            }

            return true;
        }

        internal static string? GetSwapTargetUpgradeIdentifier(string? itemIdentifier)
        {
            if (string.IsNullOrWhiteSpace(itemIdentifier)) { return null; }
            if (itemIdentifier.Equals(ShieldDefinitions.IdSubCore360, StringComparison.OrdinalIgnoreCase))
            {
                return ShieldDefinitions.IdSubPhaseEmp;
            }
            if (itemIdentifier.Equals(ShieldDefinitions.IdSubRetrofitSmall, StringComparison.OrdinalIgnoreCase))
            {
                return ShieldDefinitions.IdSubRetrofitLarge;
            }
            return null;
        }

        private static float ResolveCampaignDifficulty(CampaignMode campaign)
        {
            float diff = 0f;
            if (Level.Loaded != null)
            {
                if (float.IsFinite(Level.Loaded.Difficulty)) { diff = Math.Max(diff, Level.Loaded.Difficulty); }
                if (Level.Loaded.LevelData != null && float.IsFinite(Level.Loaded.LevelData.Difficulty))
                {
                    diff = Math.Max(diff, Level.Loaded.LevelData.Difficulty);
                }
            }

            Location? loc = campaign.CurrentLocation ?? campaign.Map?.CurrentLocation;
            if (loc != null)
            {
                if (loc.LevelData != null && float.IsFinite(loc.LevelData.Difficulty))
                {
                    diff = Math.Max(diff, loc.LevelData.Difficulty);
                }
                if (loc.Biome != null && float.IsFinite(loc.Biome.MinDifficulty))
                {
                    diff = Math.Max(diff, loc.Biome.MinDifficulty);
                }
            }
            return diff;
        }

        private static bool IsRecipeUnlockedForTeam(GameSession session, CharacterTeamType team, string itemIdentifier)
        {
            if (session?.UnlockedRecipes == null || string.IsNullOrWhiteSpace(itemIdentifier)) { return false; }
            CharacterTeamType effectiveTeam = team == CharacterTeamType.None ? CharacterTeamType.Team1 : team;
            Identifier targetId = new Identifier(itemIdentifier);
            foreach (var entry in session.UnlockedRecipes)
            {
                if (entry.Item1 == effectiveTeam && entry.Item2 == targetId)
                {
                    return true;
                }
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TryReadLiveCampaignSwapContext(
            Item item,
            string? itemId,
            out bool isCampaign,
            out int subTier,
            out float campaignDifficulty,
            out bool hasTargetRecipe)
        {
            isCampaign = false;
            subTier = 0;
            campaignDifficulty = 0f;
            hasTargetRecipe = false;

            try
            {
                var session = GameMain.GameSession;
                if (session?.GameMode is CampaignMode campaign)
                {
                    isCampaign = true;
                    subTier = item.Submarine?.Info?.Tier ?? 0;
                    campaignDifficulty = ResolveCampaignDifficulty(campaign);
                    string? targetUpgradeId = GetSwapTargetUpgradeIdentifier(itemId);
                    if (!string.IsNullOrEmpty(targetUpgradeId))
                    {
                        hasTargetRecipe = IsRecipeUnlockedForTeam(
                            session,
                            item.Submarine?.TeamID ?? CharacterTeamType.Team1,
                            targetUpgradeId);
                    }
                }
            }
            catch
            {
                isCampaign = false;
            }
        }

        internal static void SyncAttachableAllowSwapping(Item? item, bool mounted)
        {
            if (item == null || item.Removed) { return; }
            if (item.Prefab?.SwappableItem == null) { return; }
            var holdable = item.GetComponent<Holdable>();
            if (holdable == null || !holdable.Attachable) { return; }

            string? itemId = item.Prefab?.Identifier.Value;
            bool hasPendingSwap = item.PendingItemSwap != null;
            bool isCampaign = false;
            int subTier = 0;
            float campaignDifficulty = 0f;
            bool hasTargetRecipe = false;

            // Avoid touching GameMain.GameSession in headless CoreCLR SelfTests / ALC UnloadGate
            // where GameMain has not booted (a thrown GameMain..cctor TypeInitializationException
            // caches our collectible ALC stack frame on GameMain's MethodTable).
            if (AegisShieldsMod.Instance != null)
            {
                TryReadLiveCampaignSwapContext(
                    item,
                    itemId,
                    out isCampaign,
                    out subTier,
                    out campaignDifficulty,
                    out hasTargetRecipe);
            }

            bool desired = ComputeAttachableAllowSwapping(
                hasSwappablePrefab: true,
                isAttachable: holdable.Attachable,
                isMounted: mounted,
                itemIdentifier: itemId,
                isCampaign: isCampaign,
                subTier: subTier,
                campaignDifficulty: campaignDifficulty,
                hasTargetUpgradeRecipe: hasTargetRecipe,
                hasPendingSwap: hasPendingSwap);
            if (item.AllowSwapping != desired)
            {
                item.AllowSwapping = desired;
            }
        }

        /// <summary>
        /// Pure state machine for Hybrid T3 Periscope ("Gun Control") <c>trigger_in</c> handling:
        /// debounces Barotrauma's continuous 60 Hz <c>"1"</c> stream while LMB is held vs. fresh rising-edge presses
        /// and release timeouts (periscope emits no <c>"0"</c> on release).
        /// </summary>
        internal struct PeriscopeTriggerState
        {
            public bool TriggerHeld;
            public bool TriggerStartedFromOff;
            public bool TriggerHoldOverchargeActive;
            public double PressStartTime;
            public double LastSignalTime;
        }

        internal const double TriggerSignalTimeoutSec = 0.24;
        internal const double TriggerOverchargeHoldSec = 0.45;

        internal static bool StepPeriscopeTriggerSignal(
            ref PeriscopeTriggerState ts,
            bool signalTruthy,
            double now,
            bool supportsOvercharge,
            ref bool isEnabled,
            ref bool overchargeMode)
        {
            if (signalTruthy)
            {
                bool isRisingEdge = !ts.TriggerHeld || (now - ts.LastSignalTime) > TriggerSignalTimeoutSec;
                if (isRisingEdge)
                {
                    ts.TriggerHeld = true;
                    ts.PressStartTime = now;
                    ts.LastSignalTime = now;
                    ts.TriggerHoldOverchargeActive = false;

                    if (!isEnabled)
                    {
                        isEnabled = true;
                        ts.TriggerStartedFromOff = true;
                        return true;
                    }

                    ts.TriggerStartedFromOff = false;
                    return false;
                }

                // Continuation tick while LMB remains held
                ts.LastSignalTime = now;
                if (!ts.TriggerStartedFromOff &&
                    !ts.TriggerHoldOverchargeActive &&
                    isEnabled &&
                    supportsOvercharge &&
                    (now - ts.PressStartTime) >= TriggerOverchargeHoldSec)
                {
                    ts.TriggerHoldOverchargeActive = true;
                    if (!overchargeMode)
                    {
                        overchargeMode = true;
                        return true;
                    }
                }
                return false;
            }

            // Explicit "0" / "false" release signal (e.g. lever or switch wired to trigger_in)
            if (!ts.TriggerHeld) { return false; }
            return CompletePeriscopeTriggerRelease(ref ts, ref isEnabled, ref overchargeMode);
        }

        internal static bool StepPeriscopeTriggerTick(
            ref PeriscopeTriggerState ts,
            double now,
            bool supportsOvercharge,
            ref bool isEnabled,
            ref bool overchargeMode)
        {
            if (!ts.TriggerHeld) { return false; }

            if ((now - ts.LastSignalTime) > TriggerSignalTimeoutSec)
            {
                return CompletePeriscopeTriggerRelease(ref ts, ref isEnabled, ref overchargeMode);
            }

            if (!ts.TriggerStartedFromOff &&
                !ts.TriggerHoldOverchargeActive &&
                isEnabled &&
                supportsOvercharge &&
                (now - ts.PressStartTime) >= TriggerOverchargeHoldSec)
            {
                ts.TriggerHoldOverchargeActive = true;
                if (!overchargeMode)
                {
                    overchargeMode = true;
                    return true;
                }
            }
            return false;
        }

        private static bool CompletePeriscopeTriggerRelease(
            ref PeriscopeTriggerState ts,
            ref bool isEnabled,
            ref bool overchargeMode)
        {
            bool changed = false;
            if (ts.TriggerHoldOverchargeActive)
            {
                ts.TriggerHoldOverchargeActive = false;
                if (overchargeMode)
                {
                    overchargeMode = false;
                    changed = true;
                }
            }
            else if (!ts.TriggerStartedFromOff && isEnabled)
            {
                isEnabled = false;
                if (overchargeMode) { overchargeMode = false; }
                changed = true;
            }

            ts.TriggerHeld = false;
            ts.TriggerStartedFromOff = false;
            return changed;
        }

        /// <summary>
        /// Returns true ONLY for submarine shield definitions managed by the Bridge <c>subshield_console</c>:
        /// 360° Hull Cores (<c>subshield_core_360</c>, <c>subshield_phase_emp</c>) and Fixed EVA Retrofit Barriers
        /// (<c>subshield_retrofit_small/large</c>). Excludes ALL turret shields (both weapon turret Bastion Shield
        /// Add-ons and legacy standalone Bastion Shield Turrets, which are activated strictly from their turret
        /// periscope) and locally toggled Breach-Seal Projectors.
        /// </summary>
        public static bool IsConsoleManagedShield(ShieldDefinition? def)
        {
            if (def == null || !def.IsSubmarine) { return false; }
            switch (def.Category)
            {
                case ShieldCategory.Submarine360:
                case ShieldCategory.SubmarinePhaseEmp:
                    return true;
                case ShieldCategory.SubmarineDirectional:
                    return !def.SupportsSteering && !ShieldDefinitions.IsTurretAddonDefinition(def);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Returns true ONLY for runtime submarine shield instances manageable from the Bridge <c>subshield_console</c>
        /// (360° Hull Cores, Phase-EMP Heavy Cores, and fixed hull-bolted EVA Retrofit Barriers).
        /// Strictly excludes ALL turret shields — weapon turret Bastion Shield Add-ons (<see cref="ShieldRuntimeState.IsTurretAddon"/>),
        /// any shield item carrying a <see cref="Turret"/> component, and steerable legacy turret emitters — so turret
        /// shields are activated exclusively from the turret periscope.
        /// </summary>
        public static bool IsConsoleManageableShield(ShieldRuntimeState? state)
        {
            if (state?.ShieldDef == null || state.IsTurretAddon) { return false; }
            if (state.Item != null && !state.Item.Removed && state.Item.GetComponent<Turret>() != null)
            {
                return false;
            }
            return IsConsoleManagedShield(state.ShieldDef);
        }

        /// <summary>
        /// Pure mounted-gating predicate for <c>subshield_breachseal</c>'s local 1-click <c>&lt;Controller&gt;</c> switch:
        /// prevents loose unmounted projectors on shelves/floors from intercepting <c>[E]</c> pickup.
        /// </summary>
        internal static bool ComputeBreachSealControllerPickable(bool isBreachSeal, bool isMounted)
        {
            return isBreachSeal && isMounted;
        }

        internal static void SyncBreachSealController(Item? item, bool mounted, bool enabled, bool syncNetworkEvent = false)
        {
            if (item == null || item.Removed) { return; }
            string? id = item.Prefab?.Identifier.Value;
            if (string.IsNullOrEmpty(id) ||
                !id.Equals(ShieldDefinitions.IdSubBreachSeal, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var controller = item.GetComponent<Controller>();
            if (controller == null) { return; }

            bool desiredPickable = ComputeBreachSealControllerPickable(true, mounted);
            if (controller.CanBePicked != desiredPickable)
            {
                controller.CanBePicked = desiredPickable;
            }

            if (controller.State != enabled)
            {
                controller.State = enabled;
#if SERVER
                if (syncNetworkEvent && GameMain.NetworkMember is { IsServer: true })
                {
                    item.CreateServerEvent(controller);
                }
#else
                _ = syncNetworkEvent;
#endif
            }
        }

        /// <summary>
        /// Returns true if <paramref name="item"/> is installed in the world (not inside an inventory/crate
        /// and not an unattached <see cref="Holdable"/> retrofit/breach-seal spare sitting on a shelf).
        /// </summary>
        internal static bool IsMountedForConsoleDiscovery(Item? item)
        {
            return ShieldManagerHelpers.IsItemMounted(item);
        }

        public static void GetConsoleTargetShields(Item console, List<ShieldRuntimeState> results)
        {
            results.Clear();
            if (console == null || console.Removed) { return; }

            // Prefer explicitly linked console-managed shield units (360° Cores + Fixed EVA Retrofits only)
            if (console.linkedTo != null)
            {
                for (int i = 0; i < console.linkedTo.Count; i++)
                {
                    if (console.linkedTo[i] is Item linkedItem && !linkedItem.Removed &&
                        IsMountedForConsoleDiscovery(linkedItem) &&
                        ShieldDefinitions.TryGet(linkedItem, out var def) && IsConsoleManagedShield(def))
                    {
                        var st = ShieldStateStore.GetOrCreate(linkedItem);
                        if (st != null && IsConsoleManageableShield(st) && !results.Contains(st)) { results.Add(st); }
                    }
                }
            }

            if (results.Count == 0 && console.Submarine != null)
            {
                // Fallback: control all installed console-managed shields on the same submarine/outpost
                // (360° Cores + Fixed EVA Retrofits; excludes ALL turret shields, local Breach-Seals & unmounted spares)
                var sub = console.Submarine;
                var all = ShieldStateStore.AllTrackedStates;
                for (int i = 0; i < all.Count; i++)
                {
                    var st = all[i];
                    if (st?.Item != null && !st.Item.Removed &&
                        IsConsoleManageableShield(st) &&
                        ReferenceEquals(st.Item.Submarine, sub) &&
                        IsMountedForConsoleDiscovery(st.Item))
                    {
                        results.Add(st);
                    }
                }
            }

            if (results.Count > 1)
            {
                results.Sort(ConsoleTargetComparison);
            }
        }

        public static List<ShieldRuntimeState> GetConsoleTargetShields(Item console)
        {
            var result = new List<ShieldRuntimeState>();
            GetConsoleTargetShields(console, result);
            return result;
        }

        /// <summary>
        /// Resolves the currently selected individual console shield from <paramref name="validTargets"/>
        /// (never returning a bulk slot). Keeps <paramref name="currentSelectedId"/> when still present;
        /// otherwise auto-selects the first currently enabled (<see cref="ShieldRuntimeState.IsEnabled"/>)
        /// unit, falling back to <c>validTargets[0]</c>, or returns <c>null</c> (<c>0</c>) strictly when empty.
        /// </summary>
        internal static ShieldRuntimeState? ResolveConsoleSelectedUnit(
            IReadOnlyList<ShieldRuntimeState>? validTargets,
            ref ushort currentSelectedId,
            out int selectedIndex,
            out bool selectionChanged)
        {
            selectedIndex = -1;
            selectionChanged = false;

            if (validTargets == null || validTargets.Count == 0)
            {
                if (currentSelectedId != 0)
                {
                    currentSelectedId = 0;
                    selectionChanged = true;
                }
                return null;
            }

            if (currentSelectedId != 0)
            {
                for (int i = 0; i < validTargets.Count; i++)
                {
                    var candidate = validTargets[i];
                    if (candidate?.Item != null && candidate.Item.ID == currentSelectedId)
                    {
                        selectedIndex = i;
                        return candidate;
                    }
                }
            }

            int fallbackIdx = 0;
            for (int i = 0; i < validTargets.Count; i++)
            {
                var candidate = validTargets[i];
                if (candidate?.Item != null && candidate.IsEnabled)
                {
                    fallbackIdx = i;
                    break;
                }
            }

            var chosen = validTargets[fallbackIdx];
            ushort nextId = chosen?.Item?.ID ?? 0;
            if (nextId != currentSelectedId)
            {
                currentSelectedId = nextId;
                selectionChanged = true;
            }
            selectedIndex = fallbackIdx;
            return chosen;
        }

        /// <summary>
        /// Cycles the Bridge Console target selector strictly across individual units (<c>0..count-1</c>)
        /// with no bulk slot. Returns <c>0</c> strictly when <paramref name="validTargets"/> is empty.
        /// </summary>
        internal static ushort ComputeNextConsoleTargetId(
            IReadOnlyList<ShieldRuntimeState>? validTargets,
            ushort currentSelectedId,
            int delta)
        {
            if (validTargets == null || validTargets.Count == 0) { return 0; }
            int count = validTargets.Count;

            int curIdx = -1;
            if (currentSelectedId != 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (validTargets[i]?.Item != null && validTargets[i].Item.ID == currentSelectedId)
                    {
                        curIdx = i;
                        break;
                    }
                }
            }

            if (curIdx < 0)
            {
                ushort resolved = currentSelectedId;
                ResolveConsoleSelectedUnit(validTargets, ref resolved, out curIdx, out _);
                if (curIdx < 0) { curIdx = 0; }
            }

            if (count == 1)
            {
                return validTargets[0]?.Item?.ID ?? 0;
            }

            int nextIdx = ((curIdx + delta) % count + count) % count;
            return validTargets[nextIdx]?.Item?.ID ?? 0;
        }

        private static void SyncConsoleStateFromTargets(Item console, ConsoleRuntimeState cs)
        {
            bool useScratch = !_syncConsoleScratchInUse;
            List<ShieldRuntimeState> targets;
            if (useScratch)
            {
                _syncConsoleScratchInUse = true;
                targets = _syncConsoleTargetsScratch;
            }
            else
            {
                targets = new List<ShieldRuntimeState>(4);
            }

            try
            {
                GetConsoleTargetShields(console, targets);
                if (targets.Count == 0) { return; }

                bool anyCombat = false;
                bool anyCombatEnabled = false;
                bool anyAnyEnabled = false;
                bool anyFocusCapable = false;
                bool anyFocus = false;
                bool anyOverchargeCapable = false;
                bool anyOvercharge = false;
                int aimableCount = 0;
                float singleAimAngle = cs.FacingAngleDeg;
                bool hasPreferredAngle = false;
                float preferredAngle = cs.FacingAngleDeg;
                float sumRecharge = 0f;
                int rechargeCount = 0;

                for (int i = 0; i < targets.Count; i++)
                {
                    var t = targets[i];
                    if (t == null || t.ShieldDef == null) { continue; }
                    anyAnyEnabled |= t.IsEnabled;

                    if (t.ShieldDef.Category != ShieldCategory.SubmarineBreachSeal)
                    {
                        anyCombat = true;
                        anyCombatEnabled |= t.IsEnabled;
                        sumRecharge += t.RechargeRatePct;
                        rechargeCount++;
                    }

                    if (t.ShieldDef.SupportsFocusMode)
                    {
                        anyFocusCapable = true;
                        anyFocus |= t.FocusMode;
                    }
                    if (t.ShieldDef.SupportsOvercharge)
                    {
                        anyOverchargeCapable = true;
                        anyOvercharge |= t.OverchargeMode;
                    }
                    if ((t.ShieldDef.SupportsSteering && !ShieldDefinitions.IsTurretAddonDefinition(t.ShieldDef)) ||
                        t.ShieldDef.SupportsFocusMode)
                    {
                        aimableCount++;
                        singleAimAngle = t.FacingAngleDeg;
                        if (!hasPreferredAngle && t.IsEnabled && (t.FocusMode || t.ShieldDef.SupportsSteering))
                        {
                            hasPreferredAngle = true;
                            preferredAngle = t.FacingAngleDeg;
                        }
                    }
                }

                cs.MasterEnable = anyCombat ? anyCombatEnabled : anyAnyEnabled;
                if (anyFocusCapable) { cs.FocusMode = anyFocus; }
                if (anyOverchargeCapable) { cs.OverchargeAll = anyOvercharge; }
                if (aimableCount == 1)
                {
                    cs.FacingAngleDeg = singleAimAngle;
                }
                else if (aimableCount > 1 && !AegisShieldsMod.IsAuthoritative)
                {
                    cs.FacingAngleDeg = hasPreferredAngle ? preferredAngle : singleAimAngle;
                }
                if (rechargeCount > 0) { cs.RechargeRatePct = Math.Clamp(sumRecharge / rechargeCount, 0.10f, 1.0f); }
            }
            finally
            {
                if (useScratch)
                {
                    targets.Clear();
                    _syncConsoleScratchInUse = false;
                }
            }
        }

        private void SyncConsolesOnSubmarine(Submarine? sub)
        {
            if (sub == null) { return; }
            for (int i = 0; i < _trackedConsoles.Count; i++)
            {
                var console = _trackedConsoles[i];
                if (console == null || console.Removed || !ReferenceEquals(console.Submarine, sub)) { continue; }
                var cs = _consoleStates.GetOrCreateValue(console);
                SyncConsoleStateFromTargets(console, cs);
            }
        }

        private void EnsureInitialConsoleUi(Item console)
        {
            var cs = _consoleStates.GetOrCreateValue(console);
            if (cs.UiInitialized) { return; }
            cs.UiInitialized = true;
            SyncConsoleStateFromTargets(console, cs);
        }

        // ---- Utility Helpers ----

        internal static int GetUpgradeLevel(Item? item, Identifier upgradeId)
        {
            if (item == null || item.Removed || upgradeId.IsEmpty) { return 0; }
            int directLevel = 0;
            try
            {
                var upg = item.GetUpgrade(upgradeId);
                directLevel = upg != null ? Math.Max(0, upg.Level) : 0;
            }
            catch
            {
                directLevel = 0;
            }

            if (directLevel > 0 || !ShieldStateStore.IsTurretShieldAddon(item))
            {
                return directLevel;
            }

            // Unified shieldgenerators Shipyard upgrade scaling for turret-mounted Bastion shields:
            // read submarine-level Campaign UpgradeManager progress and/or highest mounted shield core/emitter on the sub.
            int best = 0;
            if (AegisShieldsMod.Instance != null)
            {
                best = Math.Max(best, TryReadCampaignShieldGeneratorUpgradeLevel(item.Submarine, upgradeId));
            }

            Submarine? sub = item.Submarine;
            if (sub != null && !sub.Removed)
            {
                var all = ShieldStateStore.ActiveSubShields;
                for (int i = 0; i < all.Count; i++)
                {
                    Item? other = all[i]?.Item;
                    if (other == null || other.Removed || ReferenceEquals(other, item) || !ReferenceEquals(other.Submarine, sub))
                    {
                        continue;
                    }
                    try
                    {
                        if (!other.HasTag(TagShieldGenerator) && !other.HasTag(TagShieldEmitter))
                        {
                            continue;
                        }
                        var otherUpg = other.GetUpgrade(upgradeId);
                        if (otherUpg != null && otherUpg.Level > best)
                        {
                            best = otherUpg.Level;
                        }
                    }
                    catch { }
                }
            }
            return best;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int TryReadCampaignShieldGeneratorUpgradeLevel(Submarine? sub, Identifier upgradeId)
        {
            try
            {
                var campaign = GameMain.GameSession?.Campaign;
                var upgMgr = campaign?.UpgradeManager;
                if (upgMgr == null) { return 0; }
                var prefab = UpgradePrefab.Find(upgradeId);
                var category = UpgradeCategory.Find(UpgradeCatShieldGenerators);
                if (prefab == null || category == null) { return 0; }

                SubmarineInfo? info = sub?.Info ?? Submarine.MainSub?.Info;
                return info != null
                    ? Math.Max(0, upgMgr.GetRealUpgradeLevelForSub(prefab, category, info))
                    : Math.Max(0, upgMgr.GetRealUpgradeLevel(prefab, category));
            }
            catch
            {
                return 0;
            }
        }

        public static int GetUpgradeLevel(Item? item, string upgradeId)
        {
            if (item == null || item.Removed || string.IsNullOrEmpty(upgradeId)) { return 0; }

            if (string.Equals(upgradeId, ShieldDefinitions.UpgradeIdCapacity, StringComparison.OrdinalIgnoreCase))
            {
                return GetUpgradeLevel(item, UpgradeIdentCapacity);
            }
            if (string.Equals(upgradeId, ShieldDefinitions.UpgradeIdRecharge, StringComparison.OrdinalIgnoreCase))
            {
                return GetUpgradeLevel(item, UpgradeIdentRecharge);
            }
            if (string.Equals(upgradeId, ShieldDefinitions.UpgradeIdEfficiency, StringComparison.OrdinalIgnoreCase))
            {
                return GetUpgradeLevel(item, UpgradeIdentEfficiency);
            }
            if (string.Equals(upgradeId, ShieldDefinitions.UpgradeIdReboot, StringComparison.OrdinalIgnoreCase))
            {
                return GetUpgradeLevel(item, UpgradeIdentReboot);
            }
            if (string.Equals(upgradeId, ShieldDefinitions.UpgradeIdHardening, StringComparison.OrdinalIgnoreCase))
            {
                return GetUpgradeLevel(item, UpgradeIdentHardening);
            }
            if (string.Equals(upgradeId, ShieldDefinitions.UpgradeIdCapacitorOverhaul, StringComparison.OrdinalIgnoreCase))
            {
                return GetUpgradeLevel(item, UpgradeIdentCapacitorOverhaul);
            }

            return GetUpgradeLevel(item, new Identifier(upgradeId));
        }

        public static bool TryGetConsoleState(Item? console, out ConsoleRuntimeState? state)
        {
            state = null;
            if (Instance == null || console == null || console.Removed) { return false; }

            var cs = _consoleStates.GetOrCreateValue(console);
            if (!AegisShieldsMod.IsAuthoritative)
            {
                // On Multiplayer clients, derive live console toggles/bearing/recharge directly from synced fleet shields
                SyncConsoleStateFromTargets(console, cs);
            }
            state = cs;
            return true;
        }

        public static bool TryGetConsoleState(
            Item? console,
            out bool masterEnable,
            out bool focusMode,
            out bool overchargeAll,
            out float facingAngleDeg,
            out float rechargeRatePct)
        {
            masterEnable = false;
            focusMode = false;
            overchargeAll = false;
            facingAngleDeg = 0f;
            rechargeRatePct = 0.60f;

            if (!TryGetConsoleState(console, out var cs) || cs == null) { return false; }

            masterEnable = cs.MasterEnable;
            focusMode = cs.FocusMode;
            overchargeAll = cs.OverchargeAll;
            facingAngleDeg = cs.FacingAngleDeg;
            rechargeRatePct = cs.RechargeRatePct;
            return true;
        }

        public static bool TryGetConsoleState(
            Item? console,
            out bool masterEnable,
            out bool overchargeAll,
            out float targetAngleDeg)
        {
            bool ok = TryGetConsoleState(
                console,
                out masterEnable,
                out _,
                out overchargeAll,
                out targetAngleDeg,
                out _);
            return ok;
        }

        private void CheckTelemetryDirtyAndNotify(ShieldRuntimeState state, bool hpOrTimerChanged)
        {
            var item = state.Item;
            if (item == null) { return; }

            bool kwChanged = !_lastSyncedTelemetryKw.TryGetValue(item, out float prevKw) ||
                             Math.Abs(state.LivePowerDemandKw - prevKw) >= 25f ||
                             ((prevKw <= 0.1f) != (state.LivePowerDemandKw <= 0.1f));

            bool capChanged = !_lastSyncedTelemetryCapPct.TryGetValue(item, out float prevCap) ||
                              Math.Abs(state.LinkedCapacitorChargePct - prevCap) >= 2f ||
                              ((prevCap < 0f) != (state.LinkedCapacitorChargePct < 0f));

            bool breachChanged = !_lastSyncedBreachCount.TryGetValue(item, out int prevBreach) ||
                                 prevBreach != state.ActiveSealedBreachCount;

            if (hpOrTimerChanged || kwChanged || capChanged || breachChanged)
            {
                _lastSyncedTelemetryKw[item] = state.LivePowerDemandKw;
                _lastSyncedTelemetryCapPct[item] = state.LinkedCapacitorChargePct;
                _lastSyncedBreachCount[item] = state.ActiveSealedBreachCount;
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
            }
        }

        public static Powered? GetPrimaryPowered(Item? item)
        {
            if (item == null || item.Removed) { return null; }

            if (_primaryPoweredCache.TryGetValue(item, out var cached))
            {
                return cached.Primary;
            }

            Powered? found = null;
            foreach (var p in item.GetComponents<Powered>())
            {
                if (p != null && ShieldDefinitions.IsPrimaryPoweredComponent(p.GetType()))
                {
                    found = p;
                    break;
                }
            }

            _primaryPoweredCache.AddOrUpdate(item, new CachedPoweredEntry(found));
            return found;
        }

        private static bool IsUsableCapacitor(PowerContainer? pc)
        {
            return pc != null && pc.Item != null && !pc.Item.Removed && pc.Item.Condition > 0.1f && !pc.OutputDisabled;
        }

        private CapacitorBinding GetCachedCapacitorBinding(Item item)
        {
            if (!_capacitorCache.TryGetValue(item, out var binding))
            {
                binding = new CapacitorBinding();
                ResolveCapacitorBinding(item, binding);
                _capacitorCache[item] = binding;
            }
            return binding;
        }

        /// <summary>
        /// Direct-only capacitor lookup: inspects ONLY direct wire recipients on <c>power_in</c>
        /// (inline upstream capacitor) and explicit <c>item.linkedTo</c> entries (linked loader/capacitor bank),
        /// reusing <paramref name="binding"/> in place and ignoring broken or output-disabled capacitors.
        /// </summary>
        private static void ResolveCapacitorBinding(Item item, CapacitorBinding binding)
        {
            binding.InlineCap = null;
            binding.LinkedCap = null;
            if (item == null || item.Removed) { return; }

            // 1. Inline upstream capacitor wired directly from capacitor power_out -> shield/turret power_in
            Powered? primaryPowered = GetPrimaryPowered(item) ?? (ShieldStateStore.IsTurretShieldAddon(item) ? item.GetComponent<Turret>() : null);
            var recipients = primaryPowered?.powerIn?.Recipients;
            if (recipients != null)
            {
                float bestInlineScore = -1f;
                for (int i = 0; i < recipients.Count; i++)
                {
                    var conn = recipients[i];
                    if (conn?.Item == null || conn.Item.Removed || ReferenceEquals(conn.Item, item)) { continue; }
                    var pc = conn.Item.GetComponent<PowerContainer>();
                    if (!IsUsableCapacitor(pc)) { continue; }

                    // Require an output or bidirectional "power" pin (never bind power_in -> power_in miswiring)
                    bool isPowerOut = conn.Name != null && conn.Name.Equals("power_out", StringComparison.OrdinalIgnoreCase);
                    bool isPowerBidirectional = conn.Name != null && conn.Name.Equals("power", StringComparison.OrdinalIgnoreCase);
                    if (!isPowerOut && !conn.IsOutput && !isPowerBidirectional) { continue; }
                    float score = (isPowerOut ? 100000f : 0f) + pc!.Charge;
                    if (score > bestInlineScore)
                    {
                        bestInlineScore = score;
                        binding.InlineCap = pc;
                    }
                }
            }

            // 2. Explicitly linked capacitors/loaders (e.g., subshield_capacitor_loader or linked subshield_capacitor)
            if (item.linkedTo != null)
            {
                float bestLinkedCharge = -1f;
                for (int i = 0; i < item.linkedTo.Count; i++)
                {
                    if (item.linkedTo[i] is Item linked && !linked.Removed)
                    {
                        var pc = linked.GetComponent<PowerContainer>();
                        if (!IsUsableCapacitor(pc) || ReferenceEquals(pc, binding.InlineCap)) { continue; }
                        if (pc!.Charge > bestLinkedCharge)
                        {
                            bestLinkedCharge = pc.Charge;
                            binding.LinkedCap = pc;
                        }
                    }
                }
            }
        }

        // ---- Harmony Callbacks ----

        private static void PoweredGetConsumptionPostfix(Powered __instance, Connection connection, ref float __result)
        {
            try
            {
                var mgr = Instance;
                if (mgr == null || __instance?.Item == null) { return; }

                // Bug 2C guard: strictly apply live shield load ONLY on the primary Powered component's power_in,
                // never on LightComponent or PowerContainer subclasses!
                if (!ShieldDefinitions.IsPrimaryPoweredComponent(__instance.GetType()) ||
                    !ReferenceEquals(connection, __instance.powerIn))
                {
                    return;
                }

                if (mgr._livePowerDemandKw.TryGetValue(__instance.Item, out float dynamicKw))
                {
                    __result = dynamicKw;
                    return;
                }

                // Support wired Sanctuary Dome Projectors AND MP client submarine shields (where TickServer doesn't run)
                if (ShieldStateStore.TryGet(__instance.Item, out var state) && state?.ShieldDef != null)
                {
                    if (state.ShieldDef.Category == ShieldCategory.DeployableDome)
                    {
                        __result = (state.IsEnabled && __instance.Item.ParentInventory == null && __instance.Item.Condition > 0.1f && __instance.powerIn?.Grid != null)
                            ? Math.Max(0f, state.LivePowerDemandKw)
                            : 0f;
                    }
                    else if (!AegisShieldsMod.IsAuthoritative && state.ShieldDef.IsSubmarine)
                    {
                        __result = (state.IsEnabled && !state.IsInterferenceDisabled && ShieldManagerHelpers.IsItemMounted(__instance.Item) && __instance.Item.Condition > 0.1f)
                            ? Math.Max(0f, state.LivePowerDemandKw)
                            : 0f;
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Powered.GetCurrentPowerConsumption postfix error: {ex.Message}");
            }
        }

        private static void TurretGetConsumptionPostfix(Turret __instance, Connection conn, ref float __result)
        {
            try
            {
                var mgr = Instance;
                if (mgr == null || __instance?.Item == null || !ReferenceEquals(conn, __instance.powerIn))
                {
                    return;
                }
                if (!ShieldStateStore.IsTurretShieldAddon(__instance.Item))
                {
                    return;
                }

                if (mgr._livePowerDemandKw.TryGetValue(__instance.Item, out float dynamicCapSideKw))
                {
                    __result += Math.Max(0f, dynamicCapSideKw);
                    return;
                }

                // Multiplayer client prediction (where TickServer does not populate _livePowerDemandKw)
                if (!AegisShieldsMod.IsAuthoritative &&
                    ShieldStateStore.TryGet(__instance.Item, out var state) &&
                    state != null &&
                    state.IsTurretAddon &&
                    state.IsEnabled &&
                    state.HasPower &&
                    !state.IsInterferenceDisabled &&
                    __instance.Item.Condition > 0.1f &&
                    state.LivePowerDemandKw > 0.01f)
                {
                    InspectTurretPowerFeed(__instance, out _, out _, out float capEff, out bool hasCap);
                    __result += ComputeTurretGridPowerDrawKw(state.LivePowerDemandKw, capEff, hasCap);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Turret.GetCurrentPowerConsumption postfix error: {ex.Message}");
            }
        }

        // ---- Shipyard Customize-Tab Per-Turret Bastion Shield Add-on API ----

        /// <summary>
        /// Pure testable campaign progression unlock check for Shipyard Customize-tab turret shield installation:
        /// Small unlocks with recipe OR Home &amp; Harbor hull containment tech OR Biome 2+ (difficulty &gt;= 15);
        /// Heavy unlocks with recipe OR Biome 3+ (difficulty &gt;= 35).
        /// </summary>
        public static bool IsShipyardTurretAddonUnlocked(
            TurretAddonTier tier,
            float campaignDifficulty,
            bool hasModuleRecipeUnlocked)
        {
            if (tier == TurretAddonTier.None) { return false; }
            if (hasModuleRecipeUnlocked) { return true; }
            float safeDiff = float.IsFinite(campaignDifficulty) ? campaignDifficulty : 0f;
            return tier == TurretAddonTier.Large
                ? safeDiff >= TurretLargeAddonMinDifficulty
                : safeDiff >= TurretSmallAddonMinDifficulty;
        }

        /// <summary>Computes the 75% Shipyard removal refund for an installed turret shield add-on.</summary>
        public static int ComputeShipyardTurretAddonRefund(int installPrice)
        {
            if (installPrice <= 0) { return 0; }
            return Math.Max(0, (int)MathF.Round(installPrice * ShieldDefinitions.TurretAddonShipyardRefundFraction));
        }

        private static int ResolveShipyardTurretAddonPrice(TurretAddonTier tier, Location? location, CampaignMode? campaign = null)
        {
            int basePrice = tier == TurretAddonTier.Large
                ? ShieldDefinitions.TurretAddonLargeBasePrice
                : ShieldDefinitions.TurretAddonSmallBasePrice;

            try
            {
                string moduleId = ShieldDefinitions.GetTurretModuleItemId(tier);
                if (!string.IsNullOrEmpty(moduleId) &&
                    ItemPrefab.Prefabs.TryGet(new Identifier(moduleId), out ItemPrefab? modulePrefab) &&
                    modulePrefab != null)
                {
                    int prefabBase = modulePrefab.DefaultPrice?.Price ?? 0;
                    if (prefabBase > 0)
                    {
                        basePrice = prefabBase;
                    }
                }
            }
            catch { }

            int adjusted = basePrice;
            try
            {
                if (location != null)
                {
                    adjusted = location.GetAdjustedMechanicalCost(basePrice);
                }
                if (campaign?.Settings != null)
                {
                    float mult = campaign.Settings.ShipyardPriceMultiplier;
                    if (float.IsFinite(mult) && mult > 0f)
                    {
                        adjusted = (int)MathF.Round(adjusted * mult);
                    }
                }
            }
            catch { }

            return Math.Max(1, adjusted);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryGetDockedCampaignContext(
            Item turret,
            NetClient? client,
            out CampaignMode? campaign,
            out bool isDockedAtOutpost,
            out bool hasPermission,
            out float difficulty,
            out bool hasRecipe,
            out int balance,
            out Location? currentLocation,
            TurretAddonTier targetTier)
        {
            campaign = null;
            isDockedAtOutpost = false;
            hasPermission = false;
            difficulty = 0f;
            hasRecipe = false;
            balance = 0;
            currentLocation = null;

            try
            {
                var session = GameMain.GameSession;
                campaign = session?.Campaign;
                if (campaign == null) { return false; }

                isDockedAtOutpost = Level.IsLoadedFriendlyOutpost ||
                                    (Level.Loaded != null && Level.Loaded.Type == LevelData.LevelType.Outpost);
                hasPermission = campaign.UpgradeManager?.HasPermissionToManageUpgrades(client) ?? true;
                difficulty = ResolveCampaignDifficulty(campaign);
                currentLocation = campaign.CurrentLocation ?? campaign.Map?.CurrentLocation;

                string moduleId = ShieldDefinitions.GetTurretModuleItemId(targetTier);
                if (session != null && !string.IsNullOrEmpty(moduleId))
                {
                    hasRecipe = IsRecipeUnlockedForTeam(
                        session,
                        turret.Submarine?.TeamID ?? CharacterTeamType.Team1,
                        moduleId);
                }

                var wallet = campaign.GetWallet(client);
                balance = wallet?.Balance ?? campaign.Bank.Balance;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Evaluates whether a Bastion Turret Shield Add-on can be purchased &amp; installed onto
        /// <paramref name="turret"/> via the Outpost Shipyard Customize tab, returning the exact block reason and price.
        /// </summary>
        public static ShipyardTurretAddonQuote EvaluateShipyardTurretAddonInstall(
            Item? turret,
            Character? actor,
            NetClient? client = null)
        {
            if (turret == null || turret.Removed)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.InvalidTurret };
            }
            if (ShieldDefinitions.IsEmptyTurretHardpoint(turret))
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.EmptyHardpoint };
            }
            if (!ShieldDefinitions.TryClassifyWeaponTurret(turret, out TurretAddonTier tier))
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.InvalidTurret };
            }
            if (ShieldStateStore.IsTurretShieldAddon(turret))
            {
                return new ShipyardTurretAddonQuote
                {
                    Reason = ShipyardTurretAddonBlockReason.AlreadyInstalled,
                    Tier = ShieldStateStore.GetTurretAddonTier(turret)
                };
            }
            if (AegisShieldsMod.Instance == null)
            {
                return new ShipyardTurretAddonQuote
                {
                    Reason = ShipyardTurretAddonBlockReason.NotInCampaign,
                    Tier = tier
                };
            }

            if (!TryGetDockedCampaignContext(
                    turret,
                    client,
                    out CampaignMode? campaign,
                    out bool isDocked,
                    out bool hasPerm,
                    out float diff,
                    out bool hasRecipe,
                    out int balance,
                    out Location? loc,
                    tier) ||
                campaign == null)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NotInCampaign, Tier = tier };
            }

            int price = ResolveShipyardTurretAddonPrice(tier, loc, campaign);
            if (!isDocked)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NotDockedAtOutpost, Tier = tier, Price = price };
            }
            if (Submarine.MainSub != null && !Submarine.MainSub.IsEntityFoundOnThisSub(turret, includingConnectedSubs: true))
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.InvalidTurret, Tier = tier, Price = price };
            }
            if (!hasPerm)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NoPermission, Tier = tier, Price = price };
            }
            if (!IsShipyardTurretAddonUnlocked(tier, diff, hasRecipe))
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.TechOrBiomeLocked, Tier = tier, Price = price };
            }
            if (balance < price)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.InsufficientFunds, Tier = tier, Price = price };
            }

            _ = actor;
            return new ShipyardTurretAddonQuote
            {
                Reason = ShipyardTurretAddonBlockReason.Ready,
                Tier = tier,
                Price = price,
                RefundAmount = ComputeShipyardTurretAddonRefund(price)
            };
        }

        /// <summary>
        /// Evaluates whether an installed Bastion Turret Shield Add-on can be uninstalled from <paramref name="turret"/>
        /// via the Outpost Shipyard Customize tab, returning the exact block reason and 75% refund amount.
        /// </summary>
        public static ShipyardTurretAddonQuote EvaluateShipyardTurretAddonRemove(
            Item? turret,
            Character? actor,
            NetClient? client = null)
        {
            if (turret == null || turret.Removed)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.InvalidTurret };
            }
            TurretAddonTier installedTier = ShieldStateStore.GetTurretAddonTier(turret);
            if (installedTier == TurretAddonTier.None)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NotInstalled };
            }
            if (AegisShieldsMod.Instance == null)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NotInCampaign, Tier = installedTier };
            }

            if (!TryGetDockedCampaignContext(
                    turret,
                    client,
                    out CampaignMode? campaign,
                    out bool isDocked,
                    out bool hasPerm,
                    out _,
                    out _,
                    out _,
                    out Location? loc,
                    installedTier) ||
                campaign == null)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NotInCampaign, Tier = installedTier };
            }

            int price = ResolveShipyardTurretAddonPrice(installedTier, loc, campaign);
            int refund = ComputeShipyardTurretAddonRefund(price);
            if (!isDocked)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NotDockedAtOutpost, Tier = installedTier, Price = price, RefundAmount = refund };
            }
            if (Submarine.MainSub != null && !Submarine.MainSub.IsEntityFoundOnThisSub(turret, includingConnectedSubs: true))
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.InvalidTurret, Tier = installedTier, Price = price, RefundAmount = refund };
            }
            if (!hasPerm)
            {
                return new ShipyardTurretAddonQuote { Reason = ShipyardTurretAddonBlockReason.NoPermission, Tier = installedTier, Price = price, RefundAmount = refund };
            }

            _ = actor;
            return new ShipyardTurretAddonQuote
            {
                Reason = ShipyardTurretAddonBlockReason.Ready,
                Tier = installedTier,
                Price = price,
                RefundAmount = refund
            };
        }

        /// <summary>
        /// Server/SP-authoritative Shipyard Customize-tab per-turret Bastion Shield installation.
        /// Deducts currency via <c>CampaignMode.TryPurchase</c>, installs the add-on immediately, and broadcasts sync.
        /// </summary>
        public static bool TryExecuteShipyardTurretAddonInstall(
            Item? turret,
            Character? actor,
            NetClient? client,
            out ShipyardTurretAddonQuote quote)
        {
            quote = EvaluateShipyardTurretAddonInstall(turret, actor, client);
            if (!AegisShieldsMod.IsAuthoritative || !quote.CanExecute || turret == null || turret.Removed)
            {
                return false;
            }

            if (!TryPurchaseFromCampaign(client, quote.Price))
            {
                quote = new ShipyardTurretAddonQuote
                {
                    Reason = ShipyardTurretAddonBlockReason.InsufficientFunds,
                    Tier = quote.Tier,
                    Price = quote.Price
                };
                return false;
            }

            var state = ShieldStateStore.SetTurretAddonTier(turret, quote.Tier, resetHpToFull: true);
            if (state == null) { return false; }
            state.IsEnabled = false;
            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
            Instance?.NotifyTurretAddonChanged(turret);
            return true;
        }

        /// <summary>
        /// Server/SP-authoritative Shipyard Customize-tab per-turret Bastion Shield removal.
        /// Uninstalls the add-on immediately, broadcasts the detach clear record, and refunds 75% to the campaign/client wallet.
        /// </summary>
        public static bool TryExecuteShipyardTurretAddonRemove(
            Item? turret,
            Character? actor,
            NetClient? client,
            out ShipyardTurretAddonQuote quote)
        {
            quote = EvaluateShipyardTurretAddonRemove(turret, actor, client);
            if (!AegisShieldsMod.IsAuthoritative || !quote.CanExecute || turret == null || turret.Removed)
            {
                return false;
            }

            if (ShieldStateStore.TryGet(turret, out var prevState) && prevState != null)
            {
                prevState.IsEnabled = false;
                prevState.LivePowerDemandKw = 0f;
            }

            ShieldStateStore.SetTurretAddonTier(turret, TurretAddonTier.None);
            Instance?.NotifyTurretAddonChanged(turret);
            TryRefundToCampaign(client, quote.RefundAmount);
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryPurchaseFromCampaign(NetClient? client, int price)
        {
            try
            {
                var campaign = GameMain.GameSession?.Campaign;
                if (campaign == null) { return false; }
                return campaign.TryPurchase(client!, price);
            }
            catch
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TryRefundToCampaign(NetClient? client, int refund)
        {
            if (refund <= 0) { return; }
            try
            {
                var campaign = GameMain.GameSession?.Campaign;
                if (campaign == null) { return; }
                var wallet = campaign.GetWallet(client);
                if (wallet != null)
                {
                    wallet.Give(refund);
                }
                else
                {
                    campaign.Bank.Give(refund);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"TryRefundToCampaign failed: {ex.Message}");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FlushPendingTurretModuleReturns()
        {
            if (_pendingTurretModuleReturns.Count == 0) { return; }
            if (AegisShieldsMod.Instance == null)
            {
                _pendingTurretModuleReturns.Clear();
                return;
            }

            try
            {
                if (Entity.Spawner == null) { return; }

                for (int i = _pendingTurretModuleReturns.Count - 1; i >= 0; i--)
                {
                    var req = _pendingTurretModuleReturns[i];
                    _pendingTurretModuleReturns.RemoveAt(i);
                    if (req.Submarine == null || req.Submarine.Removed) { continue; }

                    string moduleId = ShieldDefinitions.GetTurretModuleItemId(req.Tier);
                    if (string.IsNullOrEmpty(moduleId) ||
                        !ItemPrefab.Prefabs.TryGet(new Identifier(moduleId), out ItemPrefab? prefab) ||
                        prefab == null)
                    {
                        continue;
                    }

                    // Prefer spawning inside the nearest interior hull on the submarine so the refunded module
                    // doesn't sink into the ocean outside an uninstalled hardpoint!
                    Vector2 spawnLocal = req.LocalPos;
                    Vector2 worldRef = req.Submarine.Position + req.LocalPos;
                    Hull? nearestHull = null;
                    float bestDistSq = float.MaxValue;
                    var hulls = Hull.HullList;
                    if (hulls != null)
                    {
                        for (int h = 0; h < hulls.Count; h++)
                        {
                            var hull = hulls[h];
                            if (hull == null || hull.Removed || !ReferenceEquals(hull.Submarine, req.Submarine)) { continue; }
                            float dSq = Vector2.DistanceSquared(hull.WorldPosition, worldRef);
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                nearestHull = hull;
                            }
                        }
                    }
                    if (nearestHull != null)
                    {
                        spawnLocal = nearestHull.Position;
                    }

                    Entity.Spawner.AddItemToSpawnQueue(prefab, spawnLocal, req.Submarine, quality: Math.Clamp(req.Quality, 0, 3));
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"FlushPendingTurretModuleReturns failed: {ex.Message}");
            }
        }

        private static bool CustomInterfaceReceiveSignalPrefix(CustomInterface __instance)
        {
            try
            {
                if (__instance?.Item == null) { return true; }

                // Bug 1B guard: prevent CustomInterface.ReceiveSignal from setting IsEnabled=false and locking out
                // the management UI when wired toggle/set_state signals arrive on submarine shields, console, or Sanctuary Dome.
                string? id = __instance.Item.Prefab?.Identifier.Value;
                if (ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(id)) { return false; }
                return !string.Equals(id, ShieldDefinitions.IdSanctuaryDome, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return true;
            }
        }

        private static void ConnectionPanelReceiveSignalPostfix(ConnectionPanel __instance, Signal signal, Connection connection)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || connection == null) { return; }
                Instance?.HandleSubShieldSignal(__instance.Item, signal, connection);
                Patches.PersonalDamagePatches.HandleConnectionSignal(__instance, signal, connection);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ConnectionPanel.ReceiveSignal postfix error: {ex.Message}");
            }
        }

#if SERVER
        private static void CustomInterfaceServerEventReadPrefix(Client c, out Character? __state)
        {
            __state = _activeCustomInterfaceServerActor;
            _activeCustomInterfaceServerActor = (c?.Character != null && !c.Character.Removed) ? c.Character : null;
        }

        private static Exception? CustomInterfaceServerEventReadFinalizer(Character? __state, Exception? __exception)
        {
            _activeCustomInterfaceServerActor = __state;
            return __exception;
        }
#endif

        private static void CustomInterfaceTickBoxPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement tickBoxElement,
            bool state)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || tickBoxElement == null) { return; }
                Patches.PersonalDamagePatches.HandleCustomInterfaceTickBox(__instance, tickBoxElement, state);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"CustomInterface.TickBoxToggled postfix error: {ex.Message}");
            }
        }

        private static void CustomInterfaceButtonPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement btnElement,
            Character user)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || btnElement == null) { return; }
                Character? effectiveUser = user ?? _activeCustomInterfaceServerActor;
                Patches.PersonalDamagePatches.HandleCustomInterfaceButton(__instance, btnElement, effectiveUser);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"CustomInterface.ButtonClicked postfix error: {ex.Message}");
            }
        }

        private static bool ControllerPickPrefix(Controller __instance, ref bool __result)
        {
            try
            {
                var item = __instance?.Item;
                if (item == null || item.Removed) { return true; }

                string? id = item.Prefab?.Identifier.Value;
                if (string.IsNullOrEmpty(id) ||
                    !id.Equals(ShieldDefinitions.IdSubBreachSeal, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // Detached/loose Breach-Seal projectors must NOT intercept [E] — let Holdable pick them up cleanly!
                if (!IsMountedForConsoleDiscovery(item))
                {
                    __result = false;
                    return false;
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Controller.Pick prefix error: {ex.Message}");
            }
            return true;
        }

        private static void ControllerPickPostfix(Controller __instance, bool __result)
        {
            try
            {
                if (!AegisShieldsMod.IsAuthoritative || !__result) { return; }
                var item = __instance?.Item;
                if (item == null || item.Removed) { return; }

                string? id = item.Prefab?.Identifier.Value;
                if (string.IsNullOrEmpty(id) ||
                    !id.Equals(ShieldDefinitions.IdSubBreachSeal, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                var state = ShieldStateStore.GetOrCreate(item);
                if (state == null) { return; }

                bool next = __instance!.State;
                if (state.IsEnabled != next)
                {
                    state.IsEnabled = next;
                    if (!next && state.OverchargeMode) { state.OverchargeMode = false; }
                    EmitAuthoritativeToggleCue(item);
                    state.MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(state);
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Controller.Pick postfix error: {ex.Message}");
            }
        }

        private static void GapGetWaterFlowPostfix(Gap __instance, ref float __result)
        {
            try
            {
                var mgr = Instance;
                if (mgr == null || __instance == null || __result <= 0f) { return; }
                if (mgr._sealedGapReduction.TryGetValue(__instance, out float reduction))
                {
                    __result *= Math.Clamp(1f - reduction, 0.05f, 1f);
                }
            }
            catch { }
        }

        private static void GapUpdateRoomToOutPrefix(Gap __instance, out Gap? __state)
        {
            __state = _activeSealedGapInRoomToOut;
            var mgr = Instance;
            if (mgr != null && __instance != null && mgr._sealedGaps.ContainsKey(__instance))
            {
                _activeSealedGapInRoomToOut = __instance;
            }
        }

        private static Exception? GapUpdateRoomToOutFinalizer(Gap? __state, Exception? __exception)
        {
            _activeSealedGapInRoomToOut = __state;
            return __exception;
        }

        private static void HullSetLethalPressurePrefix(Hull __instance, ref float value)
        {
            if (_activeSealedGapInRoomToOut == null || __instance == null) { return; }
            float prev = __instance.LethalPressure;
            if (float.IsFinite(value) && value > prev)
            {
                // Slow lethal-pressure buildup by 60% while a Breach-Seal projector is actively sealing this room
                value = prev + (value - prev) * BreachSealLethalPressureScale;
            }
        }
    }
}

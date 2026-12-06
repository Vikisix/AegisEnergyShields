using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using Barotrauma.Items.Components;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Authoritative submarine &amp; outpost energy shield manager implementing <see cref="IAegisSharedModule"/>.
    /// Coordinates all 7 submarine/outpost shield prefabs (<c>subshield_core_360</c>, <c>subshield_emitter_small/large</c>,
    /// <c>subshield_retrofit_small/large</c>, <c>subshield_breachseal</c>, <c>subshield_phase_emp</c>),
    /// plus <c>subshield_console</c> master controls, <c>subshield_capacitor</c>/<c>subshield_capacitor_loader</c>
    /// buffering, dynamic reactor grid draw, Emergency Crush-Depth Pressure Buffering, Hardlight Breach-Sealing,
    /// Phase-Null EMP absorption &amp; Acoustic Stealth, Shipyard upgrades, and ConnectionPanel/CustomInterface wiring.
    /// </summary>
    public sealed class SubmarineShieldManager : IAegisSharedModule
    {
        public static SubmarineShieldManager? Instance { get; private set; }

        public sealed class ConsoleRuntimeState
        {
            public bool MasterEnable;
            public bool FocusMode;
            public bool OverchargeAll;
            public bool PhaseStealth;
            public float FacingAngleDeg;
            public float RechargeRatePct = 0.60f;
            public bool UiInitialized;

            /// <summary>Backwards-compatible alias for <see cref="FacingAngleDeg"/>.</summary>
            public float TargetAngleDeg
            {
                get => FacingAngleDeg;
                set => FacingAngleDeg = ShieldMath.NormalizeAngleDeg(value);
            }

            // Internal edge-tracking so TickConsoles emits changes cleanly without overriding direct core edits or circuits
            internal bool SignalsInitialized;
            internal bool LastEmittedMasterEnable;
            internal bool LastEmittedFocusMode;
            internal bool LastEmittedOverchargeAll;
            internal bool LastEmittedPhaseStealth;
            internal int LastEmittedAngleDeg;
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

        private static readonly ConditionalWeakTable<Item, ConsoleRuntimeState> _consoleStates =
            new ConditionalWeakTable<Item, ConsoleRuntimeState>();
        private static readonly ConditionalWeakTable<Item, CachedPoweredEntry> _primaryPoweredCache =
            new ConditionalWeakTable<Item, CachedPoweredEntry>();

        // Reusable hot-path scratch buffers (with re-entrancy guards) to avoid per-hit / per-tick List allocations
        private static readonly List<ShieldRuntimeState> _activeShieldScratch = new List<ShieldRuntimeState>(8);
        private static readonly List<(ShieldRuntimeState State, float Angle, int Priority)> _candidateScratch =
            new List<(ShieldRuntimeState, float, int)>(8);
        private static bool _interceptScratchInUse;
        private static readonly Comparison<(ShieldRuntimeState State, float Angle, int Priority)> CandidatePriorityComparison =
            (a, b) => a.Priority.CompareTo(b.Priority);

        private static readonly List<ShieldRuntimeState> _syncConsoleTargetsScratch = new List<ShieldRuntimeState>(8);
        private static bool _syncConsoleScratchInUse;
        private static readonly List<ShieldRuntimeState> _handleConsoleTargetsScratch = new List<ShieldRuntimeState>(8);
        private static bool _handleConsoleScratchInUse;
        private static readonly List<Item> _staleItemScratch = new List<Item>(8);

        private readonly Dictionary<Item, float> _livePowerDemandKw = new Dictionary<Item, float>();
        private readonly Dictionary<Item, CapacitorBinding> _capacitorCache = new Dictionary<Item, CapacitorBinding>();
        private readonly Dictionary<Item, float> _lastSyncedTelemetryKw = new Dictionary<Item, float>();
        private readonly Dictionary<Item, float> _lastSyncedTelemetryCapPct = new Dictionary<Item, float>();
        private readonly Dictionary<Item, int> _lastSyncedBreachCount = new Dictionary<Item, int>();
        private readonly Dictionary<Item, double> _hitPulseUntil = new Dictionary<Item, double>();
        private readonly Dictionary<Gap, ShieldRuntimeState> _sealedGaps = new Dictionary<Gap, ShieldRuntimeState>();
        private readonly Dictionary<Gap, float> _sealedGapReduction = new Dictionary<Gap, float>();
        private readonly HashSet<Submarine> _crushBufferedSubs = new HashSet<Submarine>();
        private readonly HashSet<Submarine> _phaseStealthSubs = new HashSet<Submarine>();
        private readonly List<Item> _trackedConsoles = new List<Item>();

        private double _lastScanTime = -10.0;
        private double _lastSignalEmitTime = -10.0;

        /// <summary>
        /// Active hardlight-sealed hull gaps mapped to their controlling <c>subshield_breachseal</c> state.
        /// Read by Client rendering to draw glowing hardlight containment lattices over sealed breaches.
        /// </summary>
        public IReadOnlyDictionary<Gap, ShieldRuntimeState> SealedGaps => _sealedGaps;

        public void Initialize(Harmony harmony)
        {
            Instance = this;

            ShieldEventHub.OnServerTick += TickServer;
            ShieldEventHub.OnRoundStarted += HandleRoundStarted;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;
            ShieldControlDispatcher.OnSubmarineControlRequested += HandleSubmarineControlRequest;

            RegisterManagerPatches(harmony);
            Patches.SubmarineDamagePatches.Register(harmony);
            Patches.ProjectileInterceptPatches.Register(harmony);
            Patches.ExteriorMountPatches.Register(harmony);
        }

        public void OnLoadCompleted()
        {
            ScanSubmarineItems();
        }

        public void Stop()
        {
            ShieldEventHub.OnServerTick -= TickServer;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;
            ShieldControlDispatcher.OnSubmarineControlRequested -= HandleSubmarineControlRequest;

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
            float norm = ShieldMath.NormalizeAngleDeg(angleDeg);
            cs.FacingAngleDeg = norm;
            cs.LastEmittedAngleDeg = (int)Math.Round(norm);
        }

        private void ClearInstanceCaches()
        {
            _livePowerDemandKw.Clear();
            _capacitorCache.Clear();
            _lastSyncedTelemetryKw.Clear();
            _lastSyncedTelemetryCapPct.Clear();
            _lastSyncedBreachCount.Clear();
            _hitPulseUntil.Clear();
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();
            _crushBufferedSubs.Clear();
            _phaseStealthSubs.Clear();
            _trackedConsoles.Clear();
        }

        private static void ClearStaticCaches()
        {
            _consoleStates.Clear();
            _primaryPoweredCache.Clear();
            _activeShieldScratch.Clear();
            _candidateScratch.Clear();
            _interceptScratchInUse = false;
            _syncConsoleTargetsScratch.Clear();
            _syncConsoleScratchInUse = false;
            _handleConsoleTargetsScratch.Clear();
            _handleConsoleScratchInUse = false;
            _staleItemScratch.Clear();
        }

        private void HandleRoundStarted()
        {
            // Preserve _consoleStates restored during Item.Load before RoundStarted; clear only transient caches
            ClearInstanceCaches();
            _lastScanTime = -10.0;
            _lastSignalEmitTime = -10.0;
            ScanSubmarineItems();
        }

        private void HandleRoundEnded()
        {
            ClearInstanceCaches();
            ClearStaticCaches();
        }

        // ---- Harmony Registration for Wiring, Power, Breach-Seal & Phase Stealth ----

        private static void RegisterManagerPatches(Harmony harmony)
        {
            // 1. Dynamic live kW consumption on submarine electrical grid
            var getPowerMethod = AccessTools.Method(
                typeof(Powered),
                nameof(Powered.GetCurrentPowerConsumption),
                new[] { typeof(Connection) });
            if (getPowerMethod != null)
            {
                harmony.Patch(
                    getPowerMethod,
                    postfix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(PoweredGetConsumptionPostfix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("SubmarineShieldManager: could not locate Powered.GetCurrentPowerConsumption(Connection).");
            }

            // 2. ConnectionPanel signal inputs for submarine shields & console
            var receiveSignalMethod = AccessTools.Method(
                typeof(ConnectionPanel),
                nameof(ConnectionPanel.ReceiveSignal),
                new[] { typeof(Signal), typeof(Connection) });
            if (receiveSignalMethod != null)
            {
                harmony.Patch(
                    receiveSignalMethod,
                    postfix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(ConnectionPanelReceiveSignalPostfix)));
            }

            // 3. CustomInterface signal suppression (Bug 1B) + toggles & buttons for submarine shields & console
            var ciReceiveSignal = AccessTools.Method(
                typeof(CustomInterface),
                nameof(CustomInterface.ReceiveSignal),
                new[] { typeof(Signal), typeof(Connection) });
            if (ciReceiveSignal != null)
            {
                harmony.Patch(
                    ciReceiveSignal,
                    prefix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(CustomInterfaceReceiveSignalPrefix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("SubmarineShieldManager: could not locate CustomInterface.ReceiveSignal(Signal, Connection).");
            }

            var tickBoxMethod = AccessTools.Method(
                typeof(CustomInterface),
                nameof(CustomInterface.TickBoxToggled),
                new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(bool) });
            if (tickBoxMethod != null)
            {
                harmony.Patch(
                    tickBoxMethod,
                    postfix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(CustomInterfaceTickBoxPostfix)));
            }

            var buttonMethod = AccessTools.Method(
                typeof(CustomInterface),
                nameof(CustomInterface.ButtonClicked),
                new[] { typeof(CustomInterface.CustomInterfaceElement), typeof(Character) });
            if (buttonMethod != null)
            {
                harmony.Patch(
                    buttonMethod,
                    postfix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(CustomInterfaceButtonPostfix)));
            }

            // 4. Hardlight Breach-Seal water ingress reduction (85%)
            var gapFlowMethod = AccessTools.Method(
                typeof(Gap),
                nameof(Gap.GetWaterFlowFromOutside),
                new[] { typeof(Hull), typeof(float), typeof(bool) });
            if (gapFlowMethod != null)
            {
                harmony.Patch(
                    gapFlowMethod,
                    postfix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(GapGetWaterFlowPostfix)));
            }
            else
            {
                AegisShieldsMod.LogWarning("SubmarineShieldManager: could not locate Gap.GetWaterFlowFromOutside(Hull, float, bool).");
            }

            // 5. Phase-Null Acoustic Stealth sonar/AI noise suppression (~40%)
            var aiTargetUpdate = AccessTools.Method(
                typeof(AITarget),
                nameof(AITarget.Update),
                new[] { typeof(float) });
            if (aiTargetUpdate != null)
            {
                harmony.Patch(
                    aiTargetUpdate,
                    postfix: new HarmonyMethod(typeof(SubmarineShieldManager), nameof(AITargetUpdatePostfix)));
            }
        }

        // ---- Server Tick ----

        private void TickServer(float dt)
        {
            if (!AegisShieldsMod.IsAuthoritative || dt <= 0f) { return; }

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

            _phaseStealthSubs.Clear();

            // Pre-scan open breaches so Breach-Seal units have exact ActiveSealedBreachCount during TickSubShield
            ScanSealedBreachGaps();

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
            _capacitorCache.Clear();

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

                if (ShieldDefinitions.TryGet(id, out var def) && def.IsSubmarine)
                {
                    var state = ShieldStateStore.GetOrCreate(item);
                    if (state != null)
                    {
                        EnsureInitialShieldUi(state);
                        _capacitorCache[item] = ResolveCapacitorBinding(item);
                    }
                }
            }

            // Prune stale power-demand & telemetry caches for removed items
            if (_livePowerDemandKw.Count > 0)
            {
                _staleItemScratch.Clear();
                foreach (var kvp in _livePowerDemandKw)
                {
                    if (kvp.Key == null || kvp.Key.Removed)
                    {
                        _staleItemScratch.Add(kvp.Key!);
                    }
                }
                for (int i = 0; i < _staleItemScratch.Count; i++)
                {
                    Item rm = _staleItemScratch[i];
                    _livePowerDemandKw.Remove(rm);
                    _lastSyncedTelemetryKw.Remove(rm);
                    _lastSyncedTelemetryCapPct.Remove(rm);
                    _lastSyncedBreachCount.Remove(rm);
                    _hitPulseUntil.Remove(rm);
                }
                _staleItemScratch.Clear();
            }
        }

        private void TickSubShield(ShieldRuntimeState state, float dt, double now, bool emitSignals)
        {
            var item = state.Item;
            var def = state.ShieldDef;
            var rules = ShieldDefinitions.GlobalRules;
            var settings = ShieldDefinitions.Settings;

            // Enforce Focus/Phase capability & mutual exclusion invariants defensively
            if (!def.SupportsFocusMode && state.FocusMode)
            {
                state.FocusMode = false;
                state.MarkDirty();
            }
            if (state.FocusMode && state.PhaseMode)
            {
                state.PhaseMode = false;
                state.MarkDirty();
            }

            // Check mount validity: if holdable & attachable, must be attached (never active while carried/in crate)
            bool mounted = item.ParentInventory == null && item.Submarine != null;
            var holdable = item.GetComponent<Holdable>();
            if (holdable != null && holdable.Attachable && !holdable.Attached)
            {
                mounted = false;
            }

            // Read Shipyard upgrade levels (MapEntity.GetUpgrade(Identifier))
            int capLevel = GetUpgradeLevel(item, ShieldDefinitions.UpgradeCapacity);
            int rechargeLevel = GetUpgradeLevel(item, ShieldDefinitions.UpgradeRecharge);
            int effLevel = GetUpgradeLevel(item, ShieldDefinitions.UpgradeEfficiency);

            float effectiveMaxHp = ShieldDefinitions.GetEffectiveMaxHp(def, false, capLevel);
            if (def.Category == ShieldCategory.SubmarinePhaseEmp && state.PhaseMode)
            {
                effectiveMaxHp = Math.Max(10f, effectiveMaxHp * Math.Clamp(def.PhaseStealthKineticHpScale, 0.1f, 1.0f));
            }

            if (Math.Abs(state.MaxHp - effectiveMaxHp) > 0.5f)
            {
                float ratio = state.MaxHp > 1f ? Math.Clamp(state.CurrentHp / state.MaxHp, 0f, 1f) : 1f;
                state.MaxHp = effectiveMaxHp;
                state.CurrentHp = Math.Clamp(effectiveMaxHp * ratio, 0f, effectiveMaxHp);
                state.MarkDirty();
            }

            state.IsUnderwater = item.CurrentHull == null || item.InWater;

            // Sync primary Powered.IsActive so turned-OFF shields draw 0 kW and show no InsufficientPower warning (Bug 2C)
            bool broken = item.Condition <= 0.1f;
            var powered = GetPrimaryPowered(item);
            if (powered != null)
            {
                powered.IsActive = state.IsEnabled && mounted && !broken;
            }

            // Read cached direct inline & linked capacitors (Bug 2D — zero per-frame GetConnectedComponents allocs)
            CapacitorBinding capBinding = GetCachedCapacitorBinding(item);
            PowerContainer? inlineCap = (capBinding.InlineCap != null && capBinding.InlineCap.Item != null && !capBinding.InlineCap.Item.Removed)
                ? capBinding.InlineCap
                : null;
            PowerContainer? linkedCap = (capBinding.LinkedCap != null && capBinding.LinkedCap.Item != null && !capBinding.LinkedCap.Item.Removed)
                ? capBinding.LinkedCap
                : null;
            PowerContainer? displayCap = inlineCap ?? linkedCap;

            float capPct = -1f;
            if (displayCap != null && displayCap.Capacity > 0.001f)
            {
                capPct = Math.Clamp((displayCap.Charge / displayCap.Capacity) * 100f, 0f, 100f);
            }
            state.LinkedCapacitorChargePct = capPct;
            state.LastVoltage = powered != null ? powered.Voltage : 0f;

            bool gridPowered = powered == null || powered.Voltage >= Math.Max(0.1f, powered.MinVoltage) || powered.HasPower;
            bool hasLinkedBackup = linkedCap != null && linkedCap.Charge > 0.05f;
            bool hasPower = mounted && !broken && state.IsEnabled && (gridPowered || hasLinkedBackup);
            state.HasPower = hasPower;

            if (!mounted || broken || !state.IsEnabled)
            {
                _livePowerDemandKw[item] = 0f;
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
                if (emitSignals) { EmitShieldOutputs(state, now, displayCap); }
                return;
            }

            // Compute recharge readiness & unified ShieldMath power demand (single source of truth)
            float rechargeSlider = Math.Clamp(state.RechargeRatePct, 0.10f, 1.0f);
            float rechargeRate = def.RechargeRate * (1f + rules.UpgradeRechargeBonusPerLevel * rechargeLevel) * rechargeSlider;

            bool wantsRecharge = hasPower &&
                state.CurrentHp < state.MaxHp - 0.05f &&
                state.RechargeDelayTimer <= dt &&
                state.LockoutTimer <= dt &&
                state.EmpLockoutTimer <= dt;

            float sustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                def,
                isEnabled: state.IsEnabled,
                isOperational: state.IsOperational,
                isRecharging: false,
                isCollapsed: state.IsCollapsed,
                isEmpDisrupted: state.IsEmpDisrupted,
                overchargeMode: state.OverchargeMode,
                phaseMode: state.PhaseMode,
                rechargeRatePct: rechargeSlider,
                sealedBreachCount: state.ActiveSealedBreachCount,
                globalPowerScale: settings.SubShieldPowerScale,
                efficiencyUpgradeLevel: effLevel,
                focusMode: state.FocusMode);

            float totalDemandKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                def,
                isEnabled: state.IsEnabled,
                isOperational: state.IsOperational,
                isRecharging: wantsRecharge,
                isCollapsed: state.IsCollapsed,
                isEmpDisrupted: state.IsEmpDisrupted,
                overchargeMode: state.OverchargeMode,
                phaseMode: state.PhaseMode,
                rechargeRatePct: rechargeSlider,
                sealedBreachCount: state.ActiveSealedBreachCount,
                globalPowerScale: settings.SubShieldPowerScale,
                efficiencyUpgradeLevel: effLevel,
                focusMode: state.FocusMode);

            float gridKw = totalDemandKw;
            float availableEnergyHp = 0f;

            if (gridPowered)
            {
                // If a directly linked (non-inline) capacitor has charge, offload combat recharge spikes above sustainKw (Bug 2D)
                if (linkedCap != null && linkedCap.Charge > 0.01f && totalDemandKw > sustainKw + 0.1f)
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
                        linkedCap.Charge = Math.Max(0f, linkedCap.Charge - capDrainKwMin);
                    }
                }

                if (wantsRecharge)
                {
                    float voltageScale = powered != null
                        ? Math.Clamp(powered.Voltage / Math.Max(0.1f, powered.MinVoltage), 0.25f, 1.25f)
                        : 1f;
                    availableEnergyHp = rechargeRate * dt * voltageScale;
                }
            }
            else if (linkedCap != null && linkedCap.Charge > 0.01f)
            {
                // Total grid brownout fallback: sustain shield & recharge from directly linked capacitor
                float neededKwMin = totalDemandKw * (dt / 60f);
                if (linkedCap.Charge >= neededKwMin)
                {
                    linkedCap.Charge = Math.Max(0f, linkedCap.Charge - neededKwMin);
                    if (wantsRecharge)
                    {
                        availableEnergyHp = rechargeRate * dt;
                    }
                }
                else
                {
                    linkedCap.Charge = 0f;
                    state.HasPower = false;
                    hasPower = false;
                    availableEnergyHp = 0f;
                }
            }

            // Re-sample display capacitor percentage after any linked capacitor discharge this tick
            if (displayCap != null && displayCap.Capacity > 0.001f)
            {
                state.LinkedCapacitorChargePct = Math.Clamp((displayCap.Charge / displayCap.Capacity) * 100f, 0f, 100f);
            }

            // Apply active thermal wear (Aegis-360 0.18%/s while ON + Overcharge 2.5%/s; 0 while OFF)
            float thermalWearPct = ShieldMath.ComputeActiveThermalWear(
                def.ActiveWearPerSec,
                state.IsEnabled,
                state.IsOperational,
                state.OverchargeMode && def.SupportsOvercharge,
                rules.OverchargeConditionDecayPerSec,
                dt);
            if (thermalWearPct > 0f)
            {
                item.Condition = Math.Max(0f, item.Condition - item.MaxCondition * (thermalWearPct * 0.01f));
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

            bool hpOrTimerChanged = Math.Abs(step.NewHp - state.CurrentHp) > 0.25f ||
                                    (state.LockoutTimer > 0f && step.NewLockoutTimer <= 0f) ||
                                    (state.EmpLockoutTimer > 0f && step.NewEmpLockoutTimer <= 0f);

            state.CurrentHp = step.NewHp;
            state.RechargeDelayTimer = step.NewDelayTimer;
            state.LockoutTimer = step.NewLockoutTimer;
            state.EmpLockoutTimer = step.NewEmpLockoutTimer;

            // Phase-Null acoustic stealth registration
            if (def.Category == ShieldCategory.SubmarinePhaseEmp && state.PhaseMode && state.IsOperational && item.Submarine != null)
            {
                _phaseStealthSubs.Add(item.Submarine);
            }

            // Store dynamic grid demand for primary Powered.GetCurrentPowerConsumption and UI telemetry
            // For inline capacitors (JB -> Cap -> Shield), gridKw == totalDemandKw so native PowerGrid drains the capacitor!
            float clampedGridKw = Math.Max(0f, gridKw);
            _livePowerDemandKw[item] = clampedGridKw;
            state.LivePowerDemandKw = Math.Max(0f, totalDemandKw);

            CheckTelemetryDirtyAndNotify(state, hpOrTimerChanged);

            if (emitSignals)
            {
                EmitShieldOutputs(state, now, displayCap);
            }
        }

        // ---- Emergency Crush-Depth Pressure Buffer ----

        private void TickCrushDepthBuffers(float dt, double now)
        {
            _crushBufferedSubs.Clear();
            var subs = Submarine.Loaded;
            if (subs == null) { return; }

            float maxBufferMeters = Math.Max(0f, ShieldDefinitions.Settings.CrushDepthBufferMeters);
            if (maxBufferMeters <= 1f) { return; }

            var subShields = ShieldStateStore.ActiveSubShields;
            for (int s = 0; s < subs.Count; s++)
            {
                var sub = subs[s];
                if (sub == null || sub.Removed) { continue; }

                float depth = sub.RealWorldDepth;
                float crushDepth = sub.RealWorldCrushDepth;
                if (depth <= crushDepth || crushDepth <= 10f) { continue; }

                float excessMeters = depth - crushDepth;
                if (excessMeters > maxBufferMeters) { continue; }

                // Locate operational full-360 BufferCrushDepth core on this submarine (Focus Mode disables crush buffering!)
                ShieldRuntimeState? bufferCore = null;
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed) { continue; }
                    if (!ShieldMath.CanBufferCrushDepth(st.ShieldDef, st.IsEnabled, st.IsOperational, st.FocusMode)) { continue; }
                    if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                    bufferCore = st;
                    break;
                }

                if (bufferCore == null) { continue; }

                _crushBufferedSubs.Add(sub);

                float fraction = Math.Clamp(excessMeters / maxBufferMeters, 0f, 1f);
                float drainPerSec = MathHelper.Lerp(0.25f, 1.0f, fraction) *
                                    Math.Max(20f, bufferCore.ShieldDef.CrushDrainPerSecAtMaxDepth);
                float drain = drainPerSec * dt;

                // Continuous crush-pressure strain drains shield HP & spikes grid demand
                bufferCore.CurrentHp = Math.Max(0f, bufferCore.CurrentHp - drain);
                bufferCore.RechargeDelayTimer = Math.Max(bufferCore.RechargeDelayTimer, 1.5f);
                if (_livePowerDemandKw.TryGetValue(bufferCore.Item, out float curKw))
                {
                    float spikedKw = curKw + bufferCore.ShieldDef.MaxRechargePowerKw * (0.4f + 0.6f * fraction);
                    _livePowerDemandKw[bufferCore.Item] = spikedKw;
                    bufferCore.LivePowerDemandKw = Math.Max(bufferCore.LivePowerDemandKw, spikedKw);
                }

                // Mild wear on shield core under crush-depth strain
                bufferCore.Item.Condition = Math.Max(0f, bufferCore.Item.Condition - (0.35f + 0.65f * fraction) * dt);

                if (bufferCore.CurrentHp <= 0.01f)
                {
                    bufferCore.CurrentHp = 0f;
                    bufferCore.LockoutTimer = Math.Max(bufferCore.LockoutTimer, bufferCore.ShieldDef.CollapseLockout);
                    TriggerBackEmfSurge(bufferCore);
                    ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                    {
                        ItemId = bufferCore.Item.ID,
                        WorldPos = sub.WorldPosition,
                        IsEmp = false,
                        IsSubmarine = true,
                        IsDome = false,
                        ShieldColor = bufferCore.ShieldDef.CollapseColor
                    });
                }

                bufferCore.MarkDirty();
            }
        }

        public bool IsSubmarineCrushBuffered(Submarine? sub)
        {
            return sub != null && _crushBufferedSubs.Contains(sub);
        }

        private void RefreshCrushBufferStatus(Submarine? sub)
        {
            if (sub == null || !_crushBufferedSubs.Contains(sub)) { return; }

            var subShields = ShieldStateStore.ActiveSubShields;
            for (int i = 0; i < subShields.Count; i++)
            {
                var st = subShields[i];
                if (st?.Item == null || st.Item.Removed) { continue; }
                if (!ReferenceEquals(st.Item.Submarine, sub)) { continue; }
                if (ShieldMath.CanBufferCrushDepth(st.ShieldDef, st.IsEnabled, st.IsOperational, st.FocusMode))
                {
                    return;
                }
            }

            _crushBufferedSubs.Remove(sub);
        }

        // ---- Hardlight Breach-Seal Projector ----

        private void ScanSealedBreachGaps()
        {
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();

            var seals = ShieldStateStore.ActiveBreachSeals;
            for (int i = 0; i < seals.Count; i++)
            {
                if (seals[i] != null)
                {
                    seals[i].ActiveSealedBreachCount = 0;
                }
            }

            if (seals.Count == 0) { return; }

            var gaps = Gap.GapList;
            if (gaps == null || gaps.Count == 0) { return; }

            var rules = ShieldDefinitions.GlobalRules;

            for (int g = 0; g < gaps.Count; g++)
            {
                var gap = gaps[g];
                if (gap == null || gap.Removed || gap.IsRoomToRoom || gap.Open <= 0.05f || gap.Submarine == null)
                {
                    continue;
                }

                ShieldRuntimeState? bestSeal = null;
                float bestDistSq = float.MaxValue;

                for (int i = 0; i < seals.Count; i++)
                {
                    var st = seals[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (!ReferenceEquals(st.Item.Submarine, gap.Submarine)) { continue; }

                    float radius = st.ShieldDef.RadiusPx > 10f ? st.ShieldDef.RadiusPx : rules.BreachSealRadiusPx;
                    float distSq = Vector2.DistanceSquared(st.Item.WorldPosition, gap.WorldPosition);
                    if (distSq <= radius * radius && distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestSeal = st;
                    }
                }

                if (bestSeal != null)
                {
                    float reduction = bestSeal.ShieldDef.FloodReduction > 0.01f
                        ? bestSeal.ShieldDef.FloodReduction
                        : rules.BreachSealFloodReduction;
                    _sealedGaps[gap] = bestSeal;
                    _sealedGapReduction[gap] = Math.Clamp(reduction, 0f, 0.95f);
                    bestSeal.ActiveSealedBreachCount++;
                }
            }
        }

        private void ApplyBreachSealPressureAndRepulsion(float dt)
        {
            var seals = ShieldStateStore.ActiveBreachSeals;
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

                // Depth pressure accelerates wear & gentle shield pool drain while sealing active breaches
                float depthFactor = 1.0f;
                if (item.Submarine != null && item.Submarine.RealWorldCrushDepth > 100f)
                {
                    depthFactor = Math.Clamp(0.75f + (item.Submarine.RealWorldDepth / item.Submarine.RealWorldCrushDepth) * 1.25f, 0.75f, 2.5f);
                }

                float condWear = (def.ConditionWearPerSecActive > 0f ? def.ConditionWearPerSecActive : 1.6f) * depthFactor * dt;
                item.Condition = Math.Max(0f, item.Condition - condWear);

                float hpDrain = (10f + 8f * gapCount) * depthFactor * dt;
                seal.CurrentHp = Math.Max(0f, seal.CurrentHp - hpDrain);
                seal.RechargeDelayTimer = Math.Max(seal.RechargeDelayTimer, 2.0f);

                if (seal.CurrentHp <= 0.01f)
                {
                    seal.CurrentHp = 0f;
                    seal.LockoutTimer = Math.Max(seal.LockoutTimer, def.CollapseLockout);
                    ShieldEventHub.RaiseShieldBreakVfx(new ShieldBreakEventArgs
                    {
                        ItemId = item.ID,
                        WorldPos = item.WorldPosition,
                        IsEmp = false,
                        IsSubmarine = true,
                        IsDome = false,
                        ShieldColor = def.CollapseColor
                    });
                }

                seal.MarkDirty();
            }

            // Repel hostile monsters attempting to pass through hardlight-sealed exterior breaches
            var chars = Character.CharacterList;
            if (chars != null && _sealedGaps.Count > 0)
            {
                foreach (var kvp in _sealedGaps)
                {
                    var gap = kvp.Key;
                    if (gap.Submarine == null) { continue; }
                    CharacterTeamType subTeam = gap.Submarine.TeamID;
                    Vector2 gapPos = gap.WorldPosition;

                    for (int c = 0; c < chars.Count; c++)
                    {
                        var ch = chars[c];
                        if (ch == null || ch.Removed || ch.IsDead || ch.IsHuman || ch.TeamID == subTeam) { continue; }

                        float distSq = Vector2.DistanceSquared(ch.WorldPosition, gapPos);
                        if (distSq > 95f * 95f) { continue; }

                        var collider = ch.AnimController?.Collider;
                        if (collider == null) { continue; }

                        Vector2 outward = ch.WorldPosition - gap.Submarine.WorldPosition;
                        if (outward.LengthSquared() < 1f) { outward = Vector2.UnitY; }
                        else { outward.Normalize(); }

                        collider.ApplyLinearImpulse(outward * 18f * dt * 8f, 8f);
                        collider.LinearVelocity *= Math.Clamp(1f - 3.0f * dt, 0.25f, 1f);
                    }
                }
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
        /// Evaluates whether a directional or 360-deg shield covers an impact at <paramref name="hitWorldPos"/>.
        /// Directional emitters evaluate angle relative to the emitter (or sub center if centered), matching
        /// <see cref="ShieldMath.IsAngleInArc"/>.
        /// </summary>
        public static bool DoesShieldCoverPoint(
            ShieldRuntimeState state,
            Submarine sub,
            Vector2 hitWorldPos,
            out float impactAngleDeg)
        {
            Vector2 origin;
            if (state.ShieldDef.Category == ShieldCategory.SubmarineDirectional)
            {
                // Use submarine envelope center for sub-wide directional sectors while respecting emitter side
                if (!ShieldMath.TryGetSubmarineEnvelope(sub, 0f, out origin, out _, out _))
                {
                    origin = state.Item.WorldPosition;
                }
            }
            else
            {
                if (!ShieldMath.TryGetSubmarineEnvelope(sub, 0f, out origin, out _, out _))
                {
                    origin = sub.WorldPosition;
                }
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

                    if (!DoesShieldCoverPoint(st, sub, hitWorldPos, out float angle))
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

                    var res = ApplySubmarineShieldDamage(st, sliceDamage, isEmp, isEnergy, hitWorldPos, angle);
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
        /// Applies damage to a single submarine shield, honoring Overcharge absorption bonus (+35%),
        /// Phase-Null EMP/Energy resistance (&lt;1.0x) + EMP-to-charge conversion, condition wear,
        /// back-EMF collapse surges, wiring pulse outputs, and VFX events.
        /// </summary>
        public AbsorptionResult ApplySubmarineShieldDamage(
            ShieldRuntimeState state,
            float rawDamage,
            bool isEmp,
            bool isEnergy,
            Vector2 hitWorldPos,
            float impactAngleDeg)
        {
            var def = state.ShieldDef;
            var rules = ShieldDefinitions.GlobalRules;

            // Compute absorption scale factor:
            // Note: ShieldMath.ComputeAbsorption clamps empMult/energyMult >= 1.0f, so for Phase-Null's
            // < 1.0x EMP/energy resistances (0.25x / 0.30x), fold resistance into frontBoostMult (min 0.1f).
            float scaleMult = 1.0f;
            float empMult = ShieldDefinitions.GetEffectiveEmpMultiplier(def);
            float energyMult = def.EnergyMultiplier;

            if (isEmp && empMult < 1.0f)
            {
                scaleMult *= Math.Clamp(empMult, 0.1f, 1.0f);
                empMult = 1.0f;
            }
            if (!isEmp && isEnergy && energyMult < 1.0f)
            {
                scaleMult *= Math.Clamp(energyMult, 0.1f, 1.0f);
                energyMult = 1.0f;
            }

            // Focus Directional Mode concentrates 360-deg cores into a reinforced 110-deg sector (0.55x / 0.60x drain)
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

            // Submarine shields operate underwater by design; pass isUnderwater=false so submarine HP values
            // match ShieldDefinitions.xml directly without stacking personal-suit underwater penalties.
            var res = ShieldMath.ComputeAbsorption(
                state.CurrentHp,
                rawDamage,
                isEmp,
                isEnergy,
                empMult,
                energyMult,
                isUnderwater: false,
                frontBoostMult: Math.Max(0.1f, scaleMult));

            if (res.Absorbed <= 0f && !res.Broke)
            {
                return res;
            }

            state.CurrentHp = res.RemainingHp;
            state.LastImpactAngleDeg = ShieldMath.NormalizeAngleDeg(impactAngleDeg);
            state.LastHitTime = Timing.TotalTime;
            state.LastHitWorldPos = hitWorldPos;
            _hitPulseUntil[state.Item] = state.LastHitTime + 0.45;

            // Phase-Null EMP-to-charge conversion (absorbs EMP pulses into shield & capacitor energy!)
            if (isEmp && def.EmpChargeConversionRatio > 0.01f && !res.Broke)
            {
                float gainedHp = Math.Min(state.MaxHp - state.CurrentHp, rawDamage * def.EmpChargeConversionRatio);
                if (gainedHp > 0f)
                {
                    state.CurrentHp = Math.Min(state.MaxHp, state.CurrentHp + gainedHp);
                }
                var cap = GetCachedCapacitorBinding(state.Item).BestDisplayCap;
                if (cap != null)
                {
                    cap.Charge = Math.Min(cap.Capacity, cap.Charge + (rawDamage * def.EmpChargeConversionRatio) / 40f);
                }
            }

            // Recharge delay & lockouts
            state.RechargeDelayTimer = Math.Max(state.RechargeDelayTimer, def.RechargeDelay);
            if (res.Broke)
            {
                state.LockoutTimer = Math.Max(state.LockoutTimer, def.CollapseLockout);
                TriggerBackEmfSurge(state);
            }
            if (isEmp && def.EmpMultiplier >= 1.0f)
            {
                state.EmpLockoutTimer = Math.Max(state.EmpLockoutTimer, def.EmpLockoutDuration);
            }

            // Condition deterioration proportional to absorbed damage
            if (def.ConditionWearPer100Dmg > 0f && state.Item != null && !state.Item.Removed)
            {
                float condLoss = (res.Absorbed / 100f) * def.ConditionWearPer100Dmg;
                state.Item.Condition = Math.Max(0f, state.Item.Condition - condLoss);
            }

            state.MarkDirty();

            // Immediate impact wiring signals (`hit_detected_out` & `impact_angle_out`)
            if (state.Item != null && !state.Item.Removed)
            {
                state.Item.SendSignal("1", "hit_detected_out");
                state.Item.SendSignal(((int)Math.Round(state.LastImpactAngleDeg)).ToString(CultureInfo.InvariantCulture), "impact_angle_out");
                if (res.Broke || (isEmp && def.EmpMultiplier >= 1.0f))
                {
                    state.Item.SendSignal("1", "overload_out");
                }
            }

            float intensity = state.MaxHp > 1f ? Math.Clamp(res.Absorbed / (state.MaxHp * 0.20f), 0.35f, 1.6f) : 1f;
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
                        if (pt != null)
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
            item.SendSignal(hpPct.ToString(CultureInfo.InvariantCulture), "shield_hp_out");
            item.SendSignal(state.IsOperational ? "1" : "0", "state_out");

            if (state.ShieldDef.SupportsFocusMode)
            {
                item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
            }

            bool hitActive = _hitPulseUntil.TryGetValue(item, out double until) && now <= until;
            item.SendSignal(hitActive ? "1" : "0", "hit_detected_out");

            if (state.ShieldDef.Category != ShieldCategory.SubmarineBreachSeal)
            {
                int capPct = cap != null ? (int)Math.Round(cap.ChargePercentage) : hpPct;
                item.SendSignal(capPct.ToString(CultureInfo.InvariantCulture), "capacitor_charge_out");
                item.SendSignal(((int)Math.Round(state.LastImpactAngleDeg)).ToString(CultureInfo.InvariantCulture), "impact_angle_out");
            }

            bool overloaded = state.IsCollapsed || state.IsEmpDisrupted;
            item.SendSignal(overloaded ? "1" : "0", "overload_out");

            int condPct = (int)Math.Round(item.ConditionPercentage);
            item.SendSignal(condPct.ToString(CultureInfo.InvariantCulture), "condition_out");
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

                console.SendSignal(((int)Math.Round(console.ConditionPercentage)).ToString(CultureInfo.InvariantCulture), "condition_out");

                int roundedAngle = (int)Math.Round(ShieldMath.NormalizeAngleDeg(cs.FacingAngleDeg));
                if (!cs.SignalsInitialized)
                {
                    InitializeConsoleSignalTracking(cs);
                    continue;
                }

                // Edge-emit console control outputs on change so pre-wired assemblies (Aegis-360 Shield Bay)
                // stay in sync with bridge lights/relays without fighting direct generator edits or reactive circuits.
                if (cs.MasterEnable != cs.LastEmittedMasterEnable)
                {
                    cs.LastEmittedMasterEnable = cs.MasterEnable;
                    console.SendSignal(cs.MasterEnable ? "1" : "0", "set_state_out");
                }
                if (cs.FocusMode != cs.LastEmittedFocusMode)
                {
                    cs.LastEmittedFocusMode = cs.FocusMode;
                    console.SendSignal(cs.FocusMode ? "1" : "0", "focus_mode_out");
                }
                if (cs.OverchargeAll != cs.LastEmittedOverchargeAll)
                {
                    cs.LastEmittedOverchargeAll = cs.OverchargeAll;
                    console.SendSignal(cs.OverchargeAll ? "1" : "0", "overcharge_out");
                }
                if (cs.PhaseStealth != cs.LastEmittedPhaseStealth)
                {
                    cs.LastEmittedPhaseStealth = cs.PhaseStealth;
                    console.SendSignal(cs.PhaseStealth ? "1" : "0", "phase_mode_out");
                }
                if (roundedAngle != cs.LastEmittedAngleDeg)
                {
                    cs.LastEmittedAngleDeg = roundedAngle;
                    console.SendSignal(roundedAngle.ToString(CultureInfo.InvariantCulture), "angle_out");
                }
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
                if (IsTruthySignal(val))
                {
                    state.IsEnabled = !state.IsEnabled;
                    if (!state.IsEnabled)
                    {
                        if (state.OverchargeMode) { state.OverchargeMode = false; }
                        if (def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                    }
                    SyncShieldCustomInterfaceStates(state);
                    dirty = true;
                }
            }
            else if (pin.Equals("set_state", StringComparison.OrdinalIgnoreCase))
            {
                bool next = IsTruthySignal(val);
                if (state.IsEnabled != next)
                {
                    state.IsEnabled = next;
                    if (!state.IsEnabled)
                    {
                        if (state.OverchargeMode) { state.OverchargeMode = false; }
                        if (def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                    }
                    SyncShieldCustomInterfaceStates(state);
                    dirty = true;
                }
            }
            else if (pin.Equals("focus_mode_in", StringComparison.OrdinalIgnoreCase))
            {
                if (def.SupportsFocusMode)
                {
                    bool next = IsTruthySignal(val);
                    bool prevFocus = state.FocusMode;
                    bool prevPhase = state.PhaseMode;
                    ShieldControlDispatcher.ApplyPhaseFocusExclusivity(state, settingFocus: true, enabledValue: next);
                    if (state.FocusMode != prevFocus || state.PhaseMode != prevPhase)
                    {
                        if (state.FocusMode && def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                        item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
                        SyncShieldCustomInterfaceStates(state);
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("position_in", StringComparison.OrdinalIgnoreCase))
            {
                // Periscope aiming pin — steers directional arc when not locked in Fixed Mode
                if (def.SupportsSteering && !state.FixedMode &&
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float angleDeg))
                {
                    float norm = ShieldMath.NormalizeAngleDeg(angleDeg);
                    if (Math.Abs(ShieldMath.DeltaAngleDeg(norm, state.FacingAngleDeg)) > 0.25f)
                    {
                        state.FacingAngleDeg = norm;
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("trigger_in", StringComparison.OrdinalIgnoreCase))
            {
                // Periscope fire trigger — toggles Overcharge burst on directional emitters
                if (def.SupportsOvercharge && IsTruthySignal(val))
                {
                    state.OverchargeMode = !state.OverchargeMode;
                    SyncShieldCustomInterfaceStates(state);
                    dirty = true;
                }
            }
            else if (pin.Equals("set_angle", StringComparison.OrdinalIgnoreCase))
            {
                // Explicit angle input (0-360°): works on directional emitters (even in Fixed Mode) AND Focus-capable cores!
                if ((def.SupportsSteering || def.SupportsFocusMode) &&
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float angleDeg))
                {
                    float norm = ShieldMath.NormalizeAngleDeg(angleDeg);
                    if (Math.Abs(ShieldMath.DeltaAngleDeg(norm, state.FacingAngleDeg)) > 0.25f)
                    {
                        state.FacingAngleDeg = norm;
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("set_recharge_rate", StringComparison.OrdinalIgnoreCase))
            {
                if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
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
                    bool next = IsTruthySignal(val);
                    if (state.OverchargeMode != next)
                    {
                        state.OverchargeMode = next;
                        SyncShieldCustomInterfaceStates(state);
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("phase_mode_in", StringComparison.OrdinalIgnoreCase))
            {
                if (def.SupportsPhaseMode)
                {
                    bool next = IsTruthySignal(val);
                    bool prevFocus = state.FocusMode;
                    bool prevPhase = state.PhaseMode;
                    ShieldControlDispatcher.ApplyPhaseFocusExclusivity(state, settingFocus: false, enabledValue: next);
                    if (state.FocusMode != prevFocus || state.PhaseMode != prevPhase)
                    {
                        if (def.SupportsFocusMode && state.FocusMode != prevFocus)
                        {
                            item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
                        }
                        SyncShieldCustomInterfaceStates(state);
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
        /// Processes Barotrauma-native diegetic UI interactions (Singleplayer direct and Multiplayer <c>"aegis_ctrl"</c> packets)
        /// for all 7 submarine/outpost shields and <c>subshield_console</c>.
        /// </summary>
        private bool HandleSubmarineControlRequest(Item item, ShieldControlOp op, float value, Character? actor)
        {
            if (!AegisShieldsMod.IsAuthoritative || item == null || item.Removed) { return false; }

            string id = item.Prefab?.Identifier.Value ?? string.Empty;
            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                return HandleConsoleControl(item, op, value);
            }

            if (!ShieldDefinitions.TryGet(id, out var def) || !def.IsSubmarine)
            {
                return false;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return false; }

            switch (op)
            {
                case ShieldControlOp.SetEnabled:
                    state.IsEnabled = value >= 0.5f;
                    if (!state.IsEnabled)
                    {
                        if (state.OverchargeMode) { state.OverchargeMode = false; }
                        if (def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                    }
                    SyncShieldCustomInterfaceStates(state);
                    SyncConsolesOnSubmarine(item.Submarine);
                    return true;

                case ShieldControlOp.SetFocusMode:
                    if (!def.SupportsFocusMode) { return false; }
                    ShieldControlDispatcher.ApplyPhaseFocusExclusivity(state, settingFocus: true, enabledValue: value >= 0.5f);
                    if (state.FocusMode && def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                    item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
                    SyncShieldCustomInterfaceStates(state);
                    SyncConsolesOnSubmarine(item.Submarine);
                    return true;

                case ShieldControlOp.SetOvercharge:
                    if (!def.SupportsOvercharge) { return false; }
                    state.OverchargeMode = value >= 0.5f;
                    SyncShieldCustomInterfaceStates(state);
                    SyncConsolesOnSubmarine(item.Submarine);
                    return true;

                case ShieldControlOp.SetPhaseMode:
                    if (!def.SupportsPhaseMode) { return false; }
                    bool prevFocus = state.FocusMode;
                    ShieldControlDispatcher.ApplyPhaseFocusExclusivity(state, settingFocus: false, enabledValue: value >= 0.5f);
                    if (def.SupportsFocusMode && state.FocusMode != prevFocus)
                    {
                        item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
                    }
                    SyncShieldCustomInterfaceStates(state);
                    SyncConsolesOnSubmarine(item.Submarine);
                    return true;

                case ShieldControlOp.SetFixedMode:
                    if (!def.SupportsFixedMode) { return false; }
                    state.FixedMode = value >= 0.5f;
                    SyncShieldCustomInterfaceStates(state);
                    return true;

                case ShieldControlOp.SetFacingAngle:
                    if (!def.SupportsSteering && !def.SupportsFocusMode) { return false; }
                    state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(value);
                    SyncConsolesOnSubmarine(item.Submarine);
                    return true;

                case ShieldControlOp.SetRechargeRate:
                    state.RechargeRatePct = Math.Clamp(value, 0.10f, 1.0f);
                    SyncConsolesOnSubmarine(item.Submarine);
                    return true;

                default:
                    return false;
            }
        }

        private bool HandleConsoleControl(Item console, ShieldControlOp op, float value)
        {
            if (console == null || console.Removed || console.Condition <= 0.1f) { return false; }

            var cs = _consoleStates.GetOrCreateValue(console);
            if (!cs.SignalsInitialized)
            {
                SyncConsoleStateFromTargets(console, cs);
                InitializeConsoleSignalTracking(cs);
            }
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

                switch (op)
                {
                    case ShieldControlOp.SetEnabled:
                    {
                        bool enabled = value >= 0.5f;
                        bool prevOvercharge = cs.OverchargeAll;
                        cs.MasterEnable = enabled;
                        cs.LastEmittedMasterEnable = enabled;
                        if (!enabled)
                        {
                            cs.OverchargeAll = false;
                            cs.LastEmittedOverchargeAll = false;
                        }

                        for (int i = 0; i < targets.Count; i++)
                        {
                            var t = targets[i];
                            t.IsEnabled = enabled;
                            if (!enabled)
                            {
                                if (t.OverchargeMode) { t.OverchargeMode = false; }
                                if (t.ShieldDef.BufferCrushDepth) { RefreshCrushBufferStatus(t.Item?.Submarine); }
                            }
                            SyncShieldCustomInterfaceStates(t);
                            t.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(t);
                        }

                        console.SendSignal(enabled ? "1" : "0", "set_state_out");
                        if (!enabled && prevOvercharge)
                        {
                            console.SendSignal("0", "overcharge_out");
                        }
                        SyncConsoleCustomInterfaceStates(console, cs);
                        return true;
                    }

                    case ShieldControlOp.SetFocusMode:
                    {
                        bool focus = value >= 0.5f;
                        bool clearedPhase = false;
                        cs.FocusMode = focus;
                        cs.LastEmittedFocusMode = focus;
                        cs.SignalsInitialized = true;

                        for (int i = 0; i < targets.Count; i++)
                        {
                            var t = targets[i];
                            if (!t.ShieldDef.SupportsFocusMode) { continue; }
                            bool prevPhase = t.PhaseMode;
                            ShieldControlDispatcher.ApplyPhaseFocusExclusivity(t, settingFocus: true, enabledValue: focus);
                            if (prevPhase && !t.PhaseMode) { clearedPhase = true; }
                            if (t.FocusMode && t.ShieldDef.BufferCrushDepth) { RefreshCrushBufferStatus(t.Item?.Submarine); }
                            t.Item?.SendSignal(t.FocusMode ? "1" : "0", "focus_mode_out");
                            SyncShieldCustomInterfaceStates(t);
                            t.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(t);
                        }

                        if (focus && (clearedPhase || cs.PhaseStealth))
                        {
                            cs.PhaseStealth = false;
                            cs.LastEmittedPhaseStealth = false;
                            console.SendSignal("0", "phase_mode_out");
                        }

                        console.SendSignal(cs.FocusMode ? "1" : "0", "focus_mode_out");
                        SyncConsoleCustomInterfaceStates(console, cs);
                        return true;
                    }

                    case ShieldControlOp.SetOvercharge:
                    {
                        bool overcharge = value >= 0.5f;
                        cs.OverchargeAll = overcharge;
                        cs.LastEmittedOverchargeAll = overcharge;
                        cs.SignalsInitialized = true;

                        for (int i = 0; i < targets.Count; i++)
                        {
                            var t = targets[i];
                            if (!t.ShieldDef.SupportsOvercharge) { continue; }
                            t.OverchargeMode = overcharge;
                            SyncShieldCustomInterfaceStates(t);
                            t.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(t);
                        }

                        console.SendSignal(overcharge ? "1" : "0", "overcharge_out");
                        SyncConsoleCustomInterfaceStates(console, cs);
                        return true;
                    }

                    case ShieldControlOp.SetPhaseMode:
                    {
                        bool phase = value >= 0.5f;
                        bool anyStillFocused = false;
                        cs.PhaseStealth = phase;
                        cs.LastEmittedPhaseStealth = phase;
                        cs.SignalsInitialized = true;

                        for (int i = 0; i < targets.Count; i++)
                        {
                            var t = targets[i];
                            if (t.ShieldDef.SupportsPhaseMode)
                            {
                                bool prevFocus = t.FocusMode;
                                ShieldControlDispatcher.ApplyPhaseFocusExclusivity(t, settingFocus: false, enabledValue: phase);
                                if (t.ShieldDef.SupportsFocusMode && t.FocusMode != prevFocus)
                                {
                                    t.Item?.SendSignal(t.FocusMode ? "1" : "0", "focus_mode_out");
                                }
                                SyncShieldCustomInterfaceStates(t);
                                t.MarkDirty();
                                ShieldEventHub.RaiseShieldStateChanged(t);
                            }
                            if (t.ShieldDef.SupportsFocusMode && t.FocusMode)
                            {
                                anyStillFocused = true;
                            }
                        }

                        if (phase && !anyStillFocused && cs.FocusMode)
                        {
                            cs.FocusMode = false;
                            cs.LastEmittedFocusMode = false;
                            console.SendSignal("0", "focus_mode_out");
                        }

                        console.SendSignal(cs.PhaseStealth ? "1" : "0", "phase_mode_out");
                        SyncConsoleCustomInterfaceStates(console, cs);
                        return true;
                    }

                    case ShieldControlOp.SetFacingAngle:
                    {
                        float angle = ShieldMath.NormalizeAngleDeg(value);
                        int rounded = (int)Math.Round(angle);
                        cs.FacingAngleDeg = angle;
                        cs.LastEmittedAngleDeg = rounded;
                        cs.SignalsInitialized = true;

                        for (int i = 0; i < targets.Count; i++)
                        {
                            var t = targets[i];
                            if (!t.ShieldDef.SupportsSteering && !t.ShieldDef.SupportsFocusMode) { continue; }
                            t.FacingAngleDeg = angle;
                            t.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(t);
                        }

                        console.SendSignal(rounded.ToString(CultureInfo.InvariantCulture), "angle_out");
                        return true;
                    }

                    case ShieldControlOp.SetRechargeRate:
                    {
                        float rate = Math.Clamp(value, 0.10f, 1.0f);
                        cs.RechargeRatePct = rate;

                        for (int i = 0; i < targets.Count; i++)
                        {
                            var t = targets[i];
                            t.RechargeRatePct = rate;
                            t.MarkDirty();
                            ShieldEventHub.RaiseShieldStateChanged(t);
                        }

                        return true;
                    }

                    default:
                        return false;
                }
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

        private void HandleCustomInterfaceToggle(Item item, CustomInterface.CustomInterfaceElement element, bool newState, int elementIndex)
        {
            if (item == null || element == null) { return; }

            string id = item.Prefab?.Identifier.Value ?? string.Empty;
            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();

            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                HandleConsoleToggle(item, key, newState, elementIndex);
                return;
            }

            if (!ShieldDefinitions.TryGet(id, out var def) || !def.IsSubmarine)
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return; }

            if (key.Contains("fixed"))
            {
                state.FixedMode = def.SupportsFixedMode && newState;
            }
            else if (key.Contains("focus"))
            {
                ShieldControlDispatcher.ApplyPhaseFocusExclusivity(state, settingFocus: true, enabledValue: newState);
                if (state.FocusMode && def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
                if (def.SupportsFocusMode) { item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out"); }
            }
            else if (key.Contains("overcharge"))
            {
                state.OverchargeMode = def.SupportsOvercharge && newState;
            }
            else if (key.Contains("phase"))
            {
                bool prevFocus = state.FocusMode;
                ShieldControlDispatcher.ApplyPhaseFocusExclusivity(state, settingFocus: false, enabledValue: newState);
                if (def.SupportsFocusMode && state.FocusMode != prevFocus)
                {
                    item.SendSignal(state.FocusMode ? "1" : "0", "focus_mode_out");
                }
            }
            else if (key.Contains("toggle") || key.Contains("active") || key.Contains("enable") || elementIndex == 0)
            {
                state.IsEnabled = newState;
                if (!state.IsEnabled && def.BufferCrushDepth) { RefreshCrushBufferStatus(item.Submarine); }
            }

            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
            SyncConsolesOnSubmarine(item.Submarine);
        }

        private void HandleCustomInterfaceButton(Item item, CustomInterface.CustomInterfaceElement element, Character? user, int elementIndex)
        {
            if (item == null || element == null) { return; }

            string id = item.Prefab?.Identifier.Value ?? string.Empty;
            string key = $"{element.Signal} {element.Label}".ToLowerInvariant();

            if (id.Equals(ShieldDefinitions.IdSubConsole, StringComparison.OrdinalIgnoreCase))
            {
                HandleConsoleButton(item, key, elementIndex);
                return;
            }

            if (!ShieldDefinitions.TryGet(id, out var def) || !def.IsSubmarine)
            {
                return;
            }

            var state = ShieldStateStore.GetOrCreate(item);
            if (state == null) { return; }

            if (key.Contains("angleminus") || key.Contains("-15"))
            {
                if (def.SupportsSteering || def.SupportsFocusMode)
                {
                    state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg - 15f);
                }
            }
            else if (key.Contains("angleplus") || key.Contains("+15"))
            {
                if (def.SupportsSteering || def.SupportsFocusMode)
                {
                    state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg + 15f);
                }
            }
            else if (key.Contains("rechargeminus") || key.Contains("-10"))
            {
                state.RechargeRatePct = Math.Clamp(state.RechargeRatePct - 0.10f, 0.10f, 1.0f);
            }
            else if (key.Contains("rechargeplus") || key.Contains("+10"))
            {
                state.RechargeRatePct = Math.Clamp(state.RechargeRatePct + 0.10f, 0.10f, 1.0f);
            }

            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
            SyncConsolesOnSubmarine(item.Submarine);
        }

        private void HandleConsoleToggle(Item console, string key, bool newState, int elementIndex)
        {
            if (key.Contains("focus"))
            {
                HandleConsoleControl(console, ShieldControlOp.SetFocusMode, newState ? 1f : 0f);
            }
            else if (key.Contains("overcharge") || elementIndex == 1)
            {
                HandleConsoleControl(console, ShieldControlOp.SetOvercharge, newState ? 1f : 0f);
            }
            else if (key.Contains("phase") || key.Contains("stealth") || elementIndex == 2)
            {
                HandleConsoleControl(console, ShieldControlOp.SetPhaseMode, newState ? 1f : 0f);
            }
            else
            {
                HandleConsoleControl(console, ShieldControlOp.SetEnabled, newState ? 1f : 0f);
            }
        }

        private void HandleConsoleButton(Item console, string key, int elementIndex)
        {
            var cs = _consoleStates.GetOrCreateValue(console);
            float delta = (key.Contains("minus") || key.Contains("-15") || elementIndex == 3) ? -15f : 15f;
            float nextAngle = ShieldMath.NormalizeAngleDeg(cs.FacingAngleDeg + delta);
            HandleConsoleControl(console, ShieldControlOp.SetFacingAngle, nextAngle);
        }

        public static void GetConsoleTargetShields(Item console, List<ShieldRuntimeState> results)
        {
            results.Clear();
            if (console == null || console.Removed) { return; }

            // Prefer explicitly linked shield generators/emitters
            if (console.linkedTo != null)
            {
                for (int i = 0; i < console.linkedTo.Count; i++)
                {
                    if (console.linkedTo[i] is Item linkedItem && !linkedItem.Removed &&
                        ShieldDefinitions.TryGet(linkedItem, out var def) && def.IsSubmarine)
                    {
                        var st = ShieldStateStore.GetOrCreate(linkedItem);
                        if (st != null) { results.Add(st); }
                    }
                }
            }

            if (results.Count > 0 || console.Submarine == null) { return; }

            // Fallback: control all submarine shields on the same submarine/outpost
            var sub = console.Submarine;
            var all = ShieldStateStore.AllTrackedStates;
            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item != null && !st.Item.Removed && st.ShieldDef.IsSubmarine && ReferenceEquals(st.Item.Submarine, sub))
                {
                    results.Add(st);
                }
            }
        }

        public static List<ShieldRuntimeState> GetConsoleTargetShields(Item console)
        {
            var result = new List<ShieldRuntimeState>();
            GetConsoleTargetShields(console, result);
            return result;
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
                bool anyPhaseCapable = false;
                bool anyPhase = false;
                int aimableCount = 0;
                float singleAimAngle = cs.FacingAngleDeg;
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
                    if (t.ShieldDef.SupportsPhaseMode)
                    {
                        anyPhaseCapable = true;
                        anyPhase |= t.PhaseMode;
                    }
                    if (t.ShieldDef.SupportsSteering || t.ShieldDef.SupportsFocusMode)
                    {
                        aimableCount++;
                        singleAimAngle = t.FacingAngleDeg;
                    }
                }

                cs.MasterEnable = anyCombat ? anyCombatEnabled : anyAnyEnabled;
                if (anyFocusCapable) { cs.FocusMode = anyFocus; }
                if (anyOverchargeCapable) { cs.OverchargeAll = anyOvercharge; }
                if (anyPhaseCapable) { cs.PhaseStealth = anyPhase; }
                if (aimableCount == 1) { cs.FacingAngleDeg = singleAimAngle; }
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
                SyncConsoleCustomInterfaceStates(console, cs);
            }
        }

        private static void InitializeConsoleSignalTracking(ConsoleRuntimeState cs)
        {
            cs.LastEmittedMasterEnable = cs.MasterEnable;
            cs.LastEmittedFocusMode = cs.FocusMode;
            cs.LastEmittedOverchargeAll = cs.OverchargeAll;
            cs.LastEmittedPhaseStealth = cs.PhaseStealth;
            cs.LastEmittedAngleDeg = (int)Math.Round(ShieldMath.NormalizeAngleDeg(cs.FacingAngleDeg));
            cs.SignalsInitialized = true;
        }

        private static void SyncShieldCustomInterfaceStates(ShieldRuntimeState state)
        {
            var ci = state.Item?.GetComponent<CustomInterface>();
            if (ci?.customInterfaceElementList == null) { return; }

            for (int i = 0; i < ci.customInterfaceElementList.Count; i++)
            {
                var elem = ci.customInterfaceElementList[i];
                if (elem == null) { continue; }
                string key = $"{elem.Signal} {elem.Label}".ToLowerInvariant();
                if (key.Contains("fixed")) { elem.State = state.FixedMode; }
                else if (key.Contains("focus")) { elem.State = state.FocusMode; }
                else if (key.Contains("overcharge")) { elem.State = state.OverchargeMode; }
                else if (key.Contains("phase")) { elem.State = state.PhaseMode; }
                else if (i == 0 || key.Contains("toggle") || key.Contains("active")) { elem.State = state.IsEnabled; }
            }
        }

        private static void SyncConsoleCustomInterfaceStates(Item console, ConsoleRuntimeState cs)
        {
            var ci = console.GetComponent<CustomInterface>();
            if (ci?.customInterfaceElementList == null) { return; }

            for (int i = 0; i < ci.customInterfaceElementList.Count; i++)
            {
                var elem = ci.customInterfaceElementList[i];
                if (elem == null) { continue; }
                string key = $"{elem.Signal} {elem.Label}".ToLowerInvariant();
                if (key.Contains("focus")) { elem.State = cs.FocusMode; }
                else if (key.Contains("overcharge")) { elem.State = cs.OverchargeAll; }
                else if (key.Contains("phase") || key.Contains("stealth")) { elem.State = cs.PhaseStealth; }
                else if (i == 0 || key.Contains("master") || key.Contains("enable")) { elem.State = cs.MasterEnable; }
            }
        }

        private static void EnsureInitialShieldUi(ShieldRuntimeState state)
        {
            if (state.UiInitialized || state.Item == null) { return; }
            state.UiInitialized = true;
            SyncShieldCustomInterfaceStates(state);
        }

        private void EnsureInitialConsoleUi(Item console)
        {
            var cs = _consoleStates.GetOrCreateValue(console);
            if (cs.UiInitialized) { return; }
            cs.UiInitialized = true;
            SyncConsoleStateFromTargets(console, cs);
            SyncConsoleCustomInterfaceStates(console, cs);
        }

        // ---- Utility Helpers ----

        public static int GetUpgradeLevel(Item? item, string upgradeId)
        {
            if (item == null || item.Removed || string.IsNullOrEmpty(upgradeId)) { return 0; }
            try
            {
                var upg = item.GetUpgrade(new Identifier(upgradeId));
                return upg != null ? Math.Max(0, upg.Level) : 0;
            }
            catch
            {
                return 0;
            }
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
            out bool phaseStealth,
            out float facingAngleDeg,
            out float rechargeRatePct)
        {
            masterEnable = false;
            focusMode = false;
            overchargeAll = false;
            phaseStealth = false;
            facingAngleDeg = 0f;
            rechargeRatePct = 0.60f;

            if (!TryGetConsoleState(console, out var cs) || cs == null) { return false; }

            masterEnable = cs.MasterEnable;
            focusMode = cs.FocusMode;
            overchargeAll = cs.OverchargeAll;
            phaseStealth = cs.PhaseStealth;
            facingAngleDeg = cs.FacingAngleDeg;
            rechargeRatePct = cs.RechargeRatePct;
            return true;
        }

        public static bool TryGetConsoleState(
            Item? console,
            out bool masterEnable,
            out bool overchargeAll,
            out bool phaseStealth,
            out float targetAngleDeg)
        {
            bool ok = TryGetConsoleState(
                console,
                out masterEnable,
                out _,
                out overchargeAll,
                out phaseStealth,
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

        private CapacitorBinding GetCachedCapacitorBinding(Item item)
        {
            if (!_capacitorCache.TryGetValue(item, out var binding))
            {
                binding = ResolveCapacitorBinding(item);
                _capacitorCache[item] = binding;
            }
            return binding;
        }

        /// <summary>
        /// Direct-only capacitor lookup (Bug 2D fix): inspects ONLY direct wire recipients on <c>power_in</c>
        /// (inline upstream capacitor) and explicit <c>item.linkedTo</c> entries (linked loader/capacitor bank).
        /// Never traverses recursively through Junction Boxes to unrelated ship batteries.
        /// </summary>
        private static CapacitorBinding ResolveCapacitorBinding(Item item)
        {
            var binding = new CapacitorBinding();
            if (item == null || item.Removed) { return binding; }

            // 1. Inline upstream capacitor wired directly from capacitor power_out -> shield power_in
            var primaryPowered = GetPrimaryPowered(item);
            var recipients = primaryPowered?.powerIn?.Recipients;
            if (recipients != null)
            {
                float bestInlineScore = -1f;
                for (int i = 0; i < recipients.Count; i++)
                {
                    var conn = recipients[i];
                    if (conn?.Item == null || conn.Item.Removed || ReferenceEquals(conn.Item, item)) { continue; }
                    var pc = conn.Item.GetComponent<PowerContainer>();
                    if (pc == null) { continue; }

                    // Prefer power_out pins and higher charge
                    bool isPowerOut = conn.Name != null && conn.Name.Equals("power_out", StringComparison.OrdinalIgnoreCase);
                    float score = (isPowerOut ? 100000f : 0f) + pc.Charge;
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
                        if (pc == null || ReferenceEquals(pc, binding.InlineCap)) { continue; }
                        if (pc.Charge > bestLinkedCharge)
                        {
                            bestLinkedCharge = pc.Charge;
                            binding.LinkedCap = pc;
                        }
                    }
                }
            }

            return binding;
        }

        private static bool IsTruthySignal(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) { return false; }
            if (val.Equals("0", StringComparison.Ordinal) || val.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float num))
            {
                return Math.Abs(num) > 0.001f;
            }
            return true;
        }

        // ---- Harmony Callbacks ----

        private static void PoweredGetConsumptionPostfix(Powered __instance, Connection connection, ref float __result)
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

            // Bug #4: Support wired Sanctuary Dome Projectors so radius-scaled kW draw hits the grid accurately
            if (ShieldStateStore.TryGet(__instance.Item, out var state) &&
                state?.ShieldDef != null &&
                state.ShieldDef.Category == ShieldCategory.DeployableDome)
            {
                __result = (state.IsEnabled && __instance.Item.ParentInventory == null && __instance.powerIn?.Grid != null)
                    ? Math.Max(0f, state.LivePowerDemandKw)
                    : 0f;
            }
        }

        private static bool CustomInterfaceReceiveSignalPrefix(CustomInterface __instance)
        {
            if (__instance?.Item == null) { return true; }

            // Bug 1B guard: prevent CustomInterface.ReceiveSignal from setting IsEnabled=false and locking out
            // the management UI when wired toggle/set_state signals arrive on submarine shields, console, or Sanctuary Dome.
            string? id = __instance.Item.Prefab?.Identifier.Value;
            if (ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(id)) { return false; }
            return !string.Equals(id, ShieldDefinitions.IdSanctuaryDome, StringComparison.OrdinalIgnoreCase);
        }

        private static void ConnectionPanelReceiveSignalPostfix(ConnectionPanel __instance, Signal signal, Connection connection)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || connection == null) { return; }
            Instance?.HandleSubShieldSignal(__instance.Item, signal, connection);
            Patches.PersonalDamagePatches.HandleConnectionSignal(__instance, signal, connection);
        }

        private static void CustomInterfaceTickBoxPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement tickBoxElement,
            bool state)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || tickBoxElement == null) { return; }
            int idx = __instance.customInterfaceElementList?.IndexOf(tickBoxElement) ?? -1;
            Instance?.HandleCustomInterfaceToggle(__instance.Item, tickBoxElement, state, idx);
            Patches.PersonalDamagePatches.HandleCustomInterfaceTickBox(__instance, tickBoxElement, state);
        }

        private static void CustomInterfaceButtonPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement btnElement,
            Character user)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || btnElement == null) { return; }
            int idx = __instance.customInterfaceElementList?.IndexOf(btnElement) ?? -1;
            Instance?.HandleCustomInterfaceButton(__instance.Item, btnElement, user, idx);
            Patches.PersonalDamagePatches.HandleCustomInterfaceButton(__instance, btnElement, user);
        }

        private static void GapGetWaterFlowPostfix(Gap __instance, ref float __result)
        {
            var mgr = Instance;
            if (mgr == null || __instance == null || __result <= 0f) { return; }
            if (mgr._sealedGapReduction.TryGetValue(__instance, out float reduction))
            {
                __result *= Math.Clamp(1f - reduction, 0.05f, 1f);
            }
        }

        private static void AITargetUpdatePostfix(AITarget __instance)
        {
            var mgr = Instance;
            if (mgr == null || __instance?.Entity == null || mgr._phaseStealthSubs.Count == 0) { return; }

            Submarine? sub = __instance.Entity.Submarine;
            if (sub == null || !mgr._phaseStealthSubs.Contains(sub)) { return; }

            // Reduce submarine sonar/acoustic AI signature while Phase-Null Acoustic Stealth is active (~40% reduction)
            float factor = 0.60f;
            if (ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var def) && def.PhaseStealthNoiseReduction > 0.01f)
            {
                factor = Math.Clamp(1f - def.PhaseStealthNoiseReduction, 0.25f, 1f);
            }

            if (__instance.SoundRange > 1f)
            {
                __instance.SoundRange *= factor;
            }
            __instance.SoundRangeOnSonarMultiplier = Math.Min(__instance.SoundRangeOnSonarMultiplier, factor);
        }
    }
}

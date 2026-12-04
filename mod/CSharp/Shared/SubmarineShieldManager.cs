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

        private sealed class ConsoleRuntimeState
        {
            public bool MasterEnable = true;
            public bool OverchargeAll;
            public bool PhaseStealth;
            public float TargetAngleDeg;
            public bool UiInitialized;
        }

        private readonly ConditionalWeakTable<Item, ConsoleRuntimeState> _consoleStates =
            new ConditionalWeakTable<Item, ConsoleRuntimeState>();

        private readonly Dictionary<Item, float> _livePowerDemandKw = new Dictionary<Item, float>();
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

            _livePowerDemandKw.Clear();
            _hitPulseUntil.Clear();
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();
            _crushBufferedSubs.Clear();
            _phaseStealthSubs.Clear();
            _trackedConsoles.Clear();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundStarted()
        {
            _livePowerDemandKw.Clear();
            _hitPulseUntil.Clear();
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();
            _crushBufferedSubs.Clear();
            _phaseStealthSubs.Clear();
            _trackedConsoles.Clear();
            _lastScanTime = -10.0;
            _lastSignalEmitTime = -10.0;
            ScanSubmarineItems();
        }

        private void HandleRoundEnded()
        {
            _livePowerDemandKw.Clear();
            _hitPulseUntil.Clear();
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();
            _crushBufferedSubs.Clear();
            _phaseStealthSubs.Clear();
            _trackedConsoles.Clear();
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

            // 3. CustomInterface toggles & buttons for submarine shields & console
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

            TickBreachSeals(dt, now);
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

                if (ShieldDefinitions.TryGet(id, out var def) && def.IsSubmarine)
                {
                    var state = ShieldStateStore.GetOrCreate(item);
                    if (state != null)
                    {
                        EnsureInitialShieldUi(state);
                    }
                }
            }

            // Prune stale power-demand keys for removed items
            if (_livePowerDemandKw.Count > 0)
            {
                List<Item>? stale = null;
                foreach (var kvp in _livePowerDemandKw)
                {
                    if (kvp.Key == null || kvp.Key.Removed)
                    {
                        stale ??= new List<Item>();
                        stale.Add(kvp.Key!);
                    }
                }
                if (stale != null)
                {
                    for (int i = 0; i < stale.Count; i++)
                    {
                        _livePowerDemandKw.Remove(stale[i]);
                        _hitPulseUntil.Remove(stale[i]);
                    }
                }
            }
        }

        private void TickSubShield(ShieldRuntimeState state, float dt, double now, bool emitSignals)
        {
            var item = state.Item;
            var def = state.ShieldDef;
            var rules = ShieldDefinitions.GlobalRules;
            var settings = ShieldDefinitions.Settings;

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

            // Condition & operational checks
            bool broken = item.Condition <= 0.1f;
            float effMult = Math.Max(0.4f, 1f - rules.UpgradeEfficiencyReductionPerLevel * effLevel) * settings.SubShieldPowerScale;

            var powered = item.GetComponent<Powered>();
            bool gridPowered = powered == null || powered.Voltage >= Math.Max(0.1f, powered.MinVoltage) || powered.HasPower;
            PowerContainer? bufferCap = FindBestLinkedCapacitor(item, minCharge: 0.05f);
            bool hasPower = mounted && !broken && state.IsEnabled && (gridPowered || bufferCap != null);
            state.HasPower = hasPower;

            if (!mounted || broken || !state.IsEnabled)
            {
                _livePowerDemandKw[item] = 0f;
                if (state.OverchargeMode)
                {
                    state.OverchargeMode = false;
                    state.MarkDirty();
                }

                // Slowly decay timers even while offline so reboot doesn't freeze forever
                if (state.LockoutTimer > 0f) { state.LockoutTimer = Math.Max(0f, state.LockoutTimer - dt * 0.5f); }
                if (state.EmpLockoutTimer > 0f) { state.EmpLockoutTimer = Math.Max(0f, state.EmpLockoutTimer - dt * 0.5f); }
                if (emitSignals) { EmitShieldOutputs(state, now, bufferCap); }
                return;
            }

            // Compute desired base power demand (kW)
            float idleKw = (def.Category == ShieldCategory.SubmarinePhaseEmp && state.PhaseMode && def.PhaseStealthIdlePowerKw > 0f)
                ? def.PhaseStealthIdlePowerKw
                : def.IdlePowerConsumptionKw;

            float demandKw = idleKw;
            if (state.OverchargeMode && def.SupportsOvercharge && state.IsOperational)
            {
                demandKw *= 1.25f;
                // Overcharge thermal wear (-2.5%/s of MaxCondition)
                float wear = item.MaxCondition * (rules.OverchargeConditionDecayPerSec * 0.01f) * dt;
                item.Condition = Math.Max(0f, item.Condition - wear);
            }

            // If grid is brownout, sustain from linked/wired capacitor bank
            if (!gridPowered && bufferCap != null)
            {
                // PowerContainer capacity is in kW-minutes (Barotrauma: 1 unit ~= 60 kW-s, Supercapacitor capacity=20-40)
                float capDrain = Math.Max(0.05f, (demandKw / 3600f) * dt * 8f);
                if (bufferCap.Charge >= capDrain)
                {
                    bufferCap.Charge = Math.Max(0f, bufferCap.Charge - capDrain);
                }
                else
                {
                    state.HasPower = false;
                    hasPower = false;
                }
            }

            // Step timers & recharge
            float rechargeSlider = Math.Clamp(state.RechargeRatePct, 0.10f, 1.0f);
            float rechargeRate = def.RechargeRate * (1f + rules.UpgradeRechargeBonusPerLevel * rechargeLevel) * rechargeSlider;

            bool wantsRecharge = hasPower &&
                state.CurrentHp < state.MaxHp - 0.05f &&
                state.RechargeDelayTimer <= dt &&
                state.LockoutTimer <= dt &&
                state.EmpLockoutTimer <= dt;

            float availableEnergyHp = 0f;
            if (wantsRecharge)
            {
                float rechargeKw = def.MaxRechargePowerKw * rechargeSlider;
                if (gridPowered)
                {
                    demandKw += rechargeKw;
                    float voltageScale = powered != null ? Math.Clamp(powered.Voltage / Math.Max(0.1f, powered.MinVoltage), 0.25f, 1.25f) : 1f;
                    availableEnergyHp = rechargeRate * dt * voltageScale;
                }
                else if (bufferCap != null && bufferCap.Charge > 0.05f)
                {
                    float maxHpFromCap = bufferCap.Charge * 45f;
                    availableEnergyHp = Math.Min(rechargeRate * dt, maxHpFromCap);
                    float capUsed = availableEnergyHp / 45f;
                    bufferCap.Charge = Math.Max(0f, bufferCap.Charge - capUsed);
                }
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

            bool changed = Math.Abs(step.NewHp - state.CurrentHp) > 0.25f ||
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

            // Store dynamic grid demand for Powered.GetCurrentPowerConsumption
            _livePowerDemandKw[item] = Math.Max(0f, demandKw * effMult);

            if (changed)
            {
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
            }

            if (emitSignals)
            {
                EmitShieldOutputs(state, now, bufferCap);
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

                // Locate operational BufferCrushDepth core on this submarine
                ShieldRuntimeState? bufferCore = null;
                for (int i = 0; i < subShields.Count; i++)
                {
                    var st = subShields[i];
                    if (st?.Item == null || st.Item.Removed || !st.IsOperational) { continue; }
                    if (!st.ShieldDef.BufferCrushDepth) { continue; }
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
                    _livePowerDemandKw[bufferCore.Item] = curKw + bufferCore.ShieldDef.MaxRechargePowerKw * (0.4f + 0.6f * fraction);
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

        // ---- Hardlight Breach-Seal Projector ----

        private void TickBreachSeals(float dt, double now)
        {
            _sealedGaps.Clear();
            _sealedGapReduction.Clear();

            var seals = ShieldStateStore.ActiveBreachSeals;
            if (seals.Count == 0) { return; }

            var gaps = Gap.GapList;
            if (gaps == null || gaps.Count == 0) { return; }

            var rules = ShieldDefinitions.GlobalRules;
            var settings = ShieldDefinitions.Settings;

            // Count active gaps per breach-seal unit
            Dictionary<ShieldRuntimeState, int>? activeCountBySeal = null;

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

                    activeCountBySeal ??= new Dictionary<ShieldRuntimeState, int>();
                    activeCountBySeal.TryGetValue(bestSeal, out int count);
                    activeCountBySeal[bestSeal] = count + 1;
                }
            }

            if (activeCountBySeal == null) { return; }

            // Apply burst power draw, pressure wear, and hostile crawler blocking on active breach-sealers
            foreach (var kvp in activeCountBySeal)
            {
                var seal = kvp.Key;
                int gapCount = kvp.Value;
                var def = seal.ShieldDef;
                var item = seal.Item;

                int effLevel = GetUpgradeLevel(item, ShieldDefinitions.UpgradeEfficiency);
                float effMult = Math.Max(0.4f, 1f - rules.UpgradeEfficiencyReductionPerLevel * effLevel) * settings.SubShieldPowerScale;

                float loadFactor = Math.Clamp(gapCount / 3f, 0f, 1f);
                float burstKw = MathHelper.Lerp(
                    def.ActiveBurstPowerMinKw > 0f ? def.ActiveBurstPowerMinKw : 900f,
                    def.ActiveBurstPowerMaxKw > 0f ? def.ActiveBurstPowerMaxKw : 2200f,
                    loadFactor);
                _livePowerDemandKw[item] = burstKw * effMult;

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
                    var seal = kvp.Value;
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

            if (state.ShieldDef.ArcWidthDegrees >= 359.5f)
            {
                return true;
            }

            return ShieldMath.IsAngleInArc(impactAngleDeg, state.FacingAngleDeg, state.ShieldDef.ArcWidthDegrees);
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

            var active = new List<ShieldRuntimeState>();
            GetActiveSubmarineShields(sub, active);
            if (active.Count == 0)
            {
                return false;
            }

            // Build prioritized candidates that cover this impact angle (and crush-depth capability if applicable)
            var candidates = new List<(ShieldRuntimeState State, float Angle, int Priority)>();
            for (int i = 0; i < active.Count; i++)
            {
                var st = active[i];
                if (isCrushDepth && !st.ShieldDef.BufferCrushDepth)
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

            candidates.Sort((a, b) => a.Priority.CompareTo(b.Priority));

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
                var cap = FindBestLinkedCapacitor(state.Item, minCharge: 0f);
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
                // Apply mild back-EMF surge wear (-5% condition) to directly connected junction boxes
                var transfers = item.GetConnectedComponents<PowerTransfer>(true);
                if (transfers != null)
                {
                    foreach (var pt in transfers)
                    {
                        if (pt?.Item == null || pt.Item.Removed) { continue; }
                        pt.Item.Condition = Math.Max(10f, pt.Item.Condition - pt.Item.MaxCondition * 0.05f);
                    }
                }

                // Slightly dip linked buffer capacitor charge on collapse
                var cap = FindBestLinkedCapacitor(item, minCharge: 0.1f);
                if (cap != null)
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

                var powered = console.GetComponent<Powered>();
                bool hasPower = console.Condition > 0.1f && (powered == null || powered.Voltage >= powered.MinVoltage || powered.HasPower);
                if (!hasPower) { continue; }

                console.SendSignal(cs.MasterEnable ? "1" : "0", "set_state_out");
                console.SendSignal(cs.OverchargeAll ? "1" : "0", "overcharge_out");
                console.SendSignal(cs.PhaseStealth ? "1" : "0", "phase_mode_out");
                console.SendSignal(((int)Math.Round(cs.TargetAngleDeg)).ToString(CultureInfo.InvariantCulture), "angle_out");
                console.SendSignal(((int)Math.Round(console.ConditionPercentage)).ToString(CultureInfo.InvariantCulture), "condition_out");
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
                    dirty = true;
                }
            }
            else if (pin.Equals("set_state", StringComparison.OrdinalIgnoreCase))
            {
                bool next = IsTruthySignal(val);
                if (state.IsEnabled != next)
                {
                    state.IsEnabled = next;
                    dirty = true;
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
                    dirty = true;
                }
            }
            else if (pin.Equals("set_angle", StringComparison.OrdinalIgnoreCase))
            {
                // Explicit angle input (0-360°): works even in Fixed Mode (supports circuit-box auto-tracking!)
                if (def.SupportsSteering &&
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
                        dirty = true;
                    }
                }
            }
            else if (pin.Equals("phase_mode_in", StringComparison.OrdinalIgnoreCase))
            {
                if (def.SupportsPhaseMode)
                {
                    bool next = IsTruthySignal(val);
                    if (state.PhaseMode != next)
                    {
                        state.PhaseMode = next;
                        dirty = true;
                    }
                }
            }

            if (dirty)
            {
                state.MarkDirty();
                ShieldEventHub.RaiseShieldStateChanged(state);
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
                state.FixedMode = newState;
            }
            else if (key.Contains("overcharge"))
            {
                state.OverchargeMode = def.SupportsOvercharge && newState;
            }
            else if (key.Contains("phase"))
            {
                state.PhaseMode = def.SupportsPhaseMode && newState;
            }
            else if (key.Contains("toggle") || key.Contains("active") || key.Contains("enable") || elementIndex == 0)
            {
                state.IsEnabled = newState;
            }

            state.MarkDirty();
            ShieldEventHub.RaiseShieldStateChanged(state);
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
                if (def.SupportsSteering)
                {
                    state.FacingAngleDeg = ShieldMath.NormalizeAngleDeg(state.FacingAngleDeg - 15f);
                }
            }
            else if (key.Contains("angleplus") || key.Contains("+15"))
            {
                if (def.SupportsSteering)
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
        }

        private void HandleConsoleToggle(Item console, string key, bool newState, int elementIndex)
        {
            var cs = _consoleStates.GetOrCreateValue(console);
            var targets = GetConsoleTargetShields(console);

            if (key.Contains("overcharge") || elementIndex == 1)
            {
                cs.OverchargeAll = newState;
                console.SendSignal(newState ? "1" : "0", "overcharge_out");
                for (int i = 0; i < targets.Count; i++)
                {
                    if (targets[i].ShieldDef.SupportsOvercharge)
                    {
                        targets[i].OverchargeMode = newState;
                        targets[i].MarkDirty();
                        ShieldEventHub.RaiseShieldStateChanged(targets[i]);
                    }
                }
            }
            else if (key.Contains("phase") || key.Contains("stealth") || elementIndex == 2)
            {
                cs.PhaseStealth = newState;
                console.SendSignal(newState ? "1" : "0", "phase_mode_out");
                for (int i = 0; i < targets.Count; i++)
                {
                    if (targets[i].ShieldDef.SupportsPhaseMode)
                    {
                        targets[i].PhaseMode = newState;
                        targets[i].MarkDirty();
                        ShieldEventHub.RaiseShieldStateChanged(targets[i]);
                    }
                }
            }
            else
            {
                cs.MasterEnable = newState;
                console.SendSignal(newState ? "1" : "0", "set_state_out");
                for (int i = 0; i < targets.Count; i++)
                {
                    targets[i].IsEnabled = newState;
                    targets[i].MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(targets[i]);
                }
            }
        }

        private void HandleConsoleButton(Item console, string key, int elementIndex)
        {
            var cs = _consoleStates.GetOrCreateValue(console);
            float delta = (key.Contains("minus") || key.Contains("-15") || elementIndex == 3) ? -15f : 15f;
            cs.TargetAngleDeg = ShieldMath.NormalizeAngleDeg(cs.TargetAngleDeg + delta);
            console.SendSignal(((int)Math.Round(cs.TargetAngleDeg)).ToString(CultureInfo.InvariantCulture), "angle_out");

            var targets = GetConsoleTargetShields(console);
            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i].ShieldDef.SupportsSteering)
                {
                    targets[i].FacingAngleDeg = ShieldMath.NormalizeAngleDeg(targets[i].FacingAngleDeg + delta);
                    targets[i].MarkDirty();
                    ShieldEventHub.RaiseShieldStateChanged(targets[i]);
                }
            }
        }

        private static List<ShieldRuntimeState> GetConsoleTargetShields(Item console)
        {
            var result = new List<ShieldRuntimeState>();
            if (console == null || console.Removed) { return result; }

            // Prefer explicitly linked shield generators/emitters
            if (console.linkedTo != null)
            {
                for (int i = 0; i < console.linkedTo.Count; i++)
                {
                    if (console.linkedTo[i] is Item linkedItem && !linkedItem.Removed &&
                        ShieldDefinitions.TryGet(linkedItem, out var def) && def.IsSubmarine)
                    {
                        var st = ShieldStateStore.GetOrCreate(linkedItem);
                        if (st != null) { result.Add(st); }
                    }
                }
            }

            if (result.Count > 0 || console.Submarine == null) { return result; }

            // Fallback: control all submarine shields on the same submarine/outpost
            var sub = console.Submarine;
            var all = ShieldStateStore.AllTrackedStates;
            for (int i = 0; i < all.Count; i++)
            {
                var st = all[i];
                if (st?.Item != null && !st.Item.Removed && st.ShieldDef.IsSubmarine && ReferenceEquals(st.Item.Submarine, sub))
                {
                    result.Add(st);
                }
            }
            return result;
        }

        private static void EnsureInitialShieldUi(ShieldRuntimeState state)
        {
            if (state.UiInitialized || state.Item == null) { return; }
            state.UiInitialized = true;

            var ci = state.Item.GetComponent<CustomInterface>();
            if (ci?.customInterfaceElementList == null) { return; }

            for (int i = 0; i < ci.customInterfaceElementList.Count; i++)
            {
                var elem = ci.customInterfaceElementList[i];
                if (elem == null) { continue; }
                string key = $"{elem.Signal} {elem.Label}".ToLowerInvariant();
                if (key.Contains("fixed")) { elem.State = state.FixedMode; }
                else if (key.Contains("overcharge")) { elem.State = state.OverchargeMode; }
                else if (key.Contains("phase")) { elem.State = state.PhaseMode; }
                else if (i == 0 || key.Contains("toggle") || key.Contains("active")) { elem.State = state.IsEnabled; }
            }
        }

        private void EnsureInitialConsoleUi(Item console)
        {
            var cs = _consoleStates.GetOrCreateValue(console);
            if (cs.UiInitialized) { return; }
            cs.UiInitialized = true;

            var ci = console.GetComponent<CustomInterface>();
            if (ci?.customInterfaceElementList == null) { return; }

            for (int i = 0; i < ci.customInterfaceElementList.Count; i++)
            {
                var elem = ci.customInterfaceElementList[i];
                if (elem == null) { continue; }
                string key = $"{elem.Signal} {elem.Label}".ToLowerInvariant();
                if (key.Contains("overcharge")) { elem.State = cs.OverchargeAll; }
                else if (key.Contains("phase") || key.Contains("stealth")) { elem.State = cs.PhaseStealth; }
                else if (i == 0 || key.Contains("master") || key.Contains("enable")) { elem.State = cs.MasterEnable; }
            }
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

        private static PowerContainer? FindBestLinkedCapacitor(Item item, float minCharge)
        {
            PowerContainer? best = null;
            float bestCharge = minCharge;

            // 1. Explicitly linked capacitors/loaders (e.g., subshield_capacitor_loader or subshield_capacitor)
            if (item.linkedTo != null)
            {
                for (int i = 0; i < item.linkedTo.Count; i++)
                {
                    if (item.linkedTo[i] is Item linked && !linked.Removed)
                    {
                        var pc = linked.GetComponent<PowerContainer>();
                        if (pc != null && pc.Charge >= bestCharge)
                        {
                            bestCharge = pc.Charge;
                            best = pc;
                        }
                    }
                }
            }

            if (best != null) { return best; }

            // 2. Directly wired PowerContainers on power_in
            try
            {
                var connected = item.GetConnectedComponents<PowerContainer>(true);
                if (connected != null)
                {
                    foreach (var pc in connected)
                    {
                        if (pc != null && pc.Item != null && !pc.Item.Removed && pc.Charge >= bestCharge)
                        {
                            bestCharge = pc.Charge;
                            best = pc;
                        }
                    }
                }
            }
            catch
            {
                // Ignore wiring graph lookup exceptions
            }

            return best;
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
            if (connection != null && !connection.IsPower) { return; }
            if (mgr._livePowerDemandKw.TryGetValue(__instance.Item, out float dynamicKw))
            {
                __result = dynamicKw;
            }
        }

        private static void ConnectionPanelReceiveSignalPostfix(ConnectionPanel __instance, Signal signal, Connection connection)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || connection == null) { return; }
            Instance?.HandleSubShieldSignal(__instance.Item, signal, connection);
        }

        private static void CustomInterfaceTickBoxPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement tickBoxElement,
            bool state)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || tickBoxElement == null) { return; }
            int idx = __instance.customInterfaceElementList?.IndexOf(tickBoxElement) ?? -1;
            Instance?.HandleCustomInterfaceToggle(__instance.Item, tickBoxElement, state, idx);
        }

        private static void CustomInterfaceButtonPostfix(
            CustomInterface __instance,
            CustomInterface.CustomInterfaceElement btnElement,
            Character user)
        {
            if (!AegisShieldsMod.IsAuthoritative || __instance?.Item == null || btnElement == null) { return; }
            int idx = __instance.customInterfaceElementList?.IndexOf(btnElement) ?? -1;
            Instance?.HandleCustomInterfaceButton(__instance.Item, btnElement, user, idx);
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

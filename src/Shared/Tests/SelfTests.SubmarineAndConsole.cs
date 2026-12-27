using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    public static partial class SelfTests
    {
        private static void TestBug1BCustomInterfaceSignalSuppression()
        {
            string[] shouldSuppress =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubBreachSeal,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubConsole
            };
            foreach (string id in shouldSuppress)
            {
                Assert(ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(id),
                    $"Expected CustomInterface signal suppression=true for '{id}'");
            }

            string[] shouldNotSuppress =
            {
                "junctionbox",
                "reactor1",
                "door",
                "",
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit
            };
            foreach (string id in shouldNotSuppress)
            {
                Assert(!ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(id),
                    $"Expected CustomInterface signal suppression=false for '{id}'");
            }
            Assert(!ShieldDefinitions.ShouldSuppressCustomInterfaceSignal(null), "null identifier must return false");
        }

        private static void TestBug1CStatusAndTelemetry()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "subshield_core_360 exists");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "subshield_breachseal exists");

            // Off (default for core)
            var st = new ShieldRuntimeState(null!, coreDef);
            Assert(st.GetStatusKind() == ShieldStatusKind.Off, "Default core status must be Off");

            // Online
            st.IsEnabled = true;
            st.HasPower = true;
            st.CurrentHp = st.MaxHp;
            st.OverchargeMode = false;
            st.RechargeDelayTimer = 0f;
            st.LockoutTimer = 0f;
            st.EmpLockoutTimer = 0f;
            Assert(st.GetStatusKind() == ShieldStatusKind.Online, "Powered full-HP core status must be Online");

            // Recharging
            st.CurrentHp = st.MaxHp * 0.5f;
            Assert(st.GetStatusKind() == ShieldStatusKind.Recharging, "Damaged recharging core must be Recharging");

            // Overcharged
            st.OverchargeMode = true;
            Assert(st.GetStatusKind() == ShieldStatusKind.Overcharged, "Overcharged core must be Overcharged");

            // LowVoltage
            st.OverchargeMode = false;
            st.HasPower = false;
            Assert(st.GetStatusKind() == ShieldStatusKind.LowVoltage, "Unpowered enabled core must be LowVoltage");

            // Collapsed
            st.HasPower = true;
            st.LockoutTimer = 8.0f;
            Assert(st.GetStatusKind() == ShieldStatusKind.Collapsed, "Locked-out core must be Collapsed");

            // EmpDisrupted (highest operational fault priority)
            st.EmpLockoutTimer = 5.0f;
            Assert(st.GetStatusKind() == ShieldStatusKind.EmpDisrupted, "EMP-locked core must be EmpDisrupted");

            // Breach-seal starts OFF by default (local 1-click switch), then ArmedStandby & Sealing once engaged
            var breach = new ShieldRuntimeState(null!, breachDef);
            breach.HasPower = true;
            breach.CurrentHp = breach.MaxHp;
            breach.ActiveSealedBreachCount = 0;
            Assert(breach.GetStatusKind() == ShieldStatusKind.Off, "Default breach seal status must be Off");
            breach.IsEnabled = true;
            Assert(breach.GetStatusKind() == ShieldStatusKind.ArmedStandby, "Enabled idle breach seal must be ArmedStandby");
            breach.ActiveSealedBreachCount = 2;
            Assert(breach.GetStatusKind() == ShieldStatusKind.Sealing, "Active breach seal must be Sealing");

            // Lossless telemetry quantization round-trip
            float[] kwCases = { 0f, 60f, 450f, 1100f, 2200f, 4800f, 6000f };
            foreach (float kw in kwCases)
            {
                ushort q = ShieldRuntimeState.QuantizePowerKw(kw);
                AssertNear(ShieldRuntimeState.DequantizePowerKw(q), kw, 0.01f, $"PowerKw round-trip ({kw})");
            }

            float[] capCases = { -1f, 0f, 25f, 84f, 100f };
            foreach (float pct in capCases)
            {
                sbyte q = ShieldRuntimeState.QuantizeCapacitorPct(pct);
                AssertNear(ShieldRuntimeState.DequantizeCapacitorPct(q), pct, 0.01f, $"CapPct round-trip ({pct})");
            }

            // 7-arg ApplySyncedState applies quantized telemetry cleanly
            st.ApplySyncedState(900f, 1200f, st.PackStateFlags(), 90f, 0f, 2200f, 84f);
            AssertNear(st.LivePowerDemandKw, 2200f, 0.01f, "Synced LivePowerDemandKw");
            AssertNear(st.LinkedCapacitorChargePct, 84f, 0.01f, "Synced LinkedCapacitorChargePct");
        }

        private static void TestBug2A2BCapacitorMath()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastionSmall), "Missing subshield_emitter_small");

            // Base Core (1,200 kW sustain) on 1,800 kW*min Shield Capacitor Bank => 90s sustain
            float baseSustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                baseCore, isEnabled: true, isOperational: true, isRecharging: false, isCollapsed: false,
                isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0,
                globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            AssertNear(baseSustainKw, 1200f, 0.5f, "Base Core sustain kW");
            AssertNear(ShieldMath.ComputeCapacitorSustainSeconds(1800f, baseSustainKw), 90f, 0.05f, "1800 kW-min @ Base Core sustain");

            // Heavy Core (2,400 kW sustain) on 1,800 kW*min Shield Capacitor Bank => 45s sustain
            float heavySustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                heavyCore, isEnabled: true, isOperational: true, isRecharging: false, isCollapsed: false,
                isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0,
                globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            AssertNear(heavySustainKw, 2400f, 0.5f, "Heavy Core sustain kW");
            AssertNear(ShieldMath.ComputeCapacitorSustainSeconds(1800f, heavySustainKw), 45f, 0.05f, "1800 kW-min @ Heavy Core sustain");

            // Bastion Small (450 kW sustain) on 900 kW*min loader bank => 120s sustain
            float bastionSustainKw = ShieldMath.ComputeSubmarinePowerDemandKw(
                bastionSmall, isEnabled: true, isOperational: true, isRecharging: false, isCollapsed: false,
                isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0,
                globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            AssertNear(bastionSustainKw, 450f, 0.5f, "Bastion Small sustain kW");
            AssertNear(ShieldMath.ComputeCapacitorSustainSeconds(900f, bastionSustainKw), 120f, 0.05f, "900 kW-min loader @ Bastion Small sustain");
        }

        private static void TestBug2CPrimaryPoweredGuard()
        {
            Assert(ShieldDefinitions.IsPrimaryPoweredComponent(typeof(Powered)), "Base Powered must return true");
            Assert(!ShieldDefinitions.IsPrimaryPoweredComponent(typeof(LightComponent)), "LightComponent must return false (no 2x load)");
            Assert(!ShieldDefinitions.IsPrimaryPoweredComponent(typeof(PowerContainer)), "PowerContainer must return false");
            Assert(!ShieldDefinitions.IsPrimaryPoweredComponent(null), "null type must return false");
        }

        private static void TestBug2DPeakAssistAndDefaults()
        {
            string[] defaultOffSubs =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubBreachSeal
            };
            foreach (string id in defaultOffSubs)
            {
                Assert(ShieldDefinitions.TryGet(id, out var d), $"Missing def {id}");
                Assert(!d.DefaultEnabled, $"{id} must default to DefaultEnabled=false");
                var runtime = new ShieldRuntimeState(null!, d);
                Assert(!runtime.IsEnabled, $"{id} runtime state must initialize OFF");
            }

            string[] defaultOnSubs =
            {
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge
            };
            foreach (string id in defaultOnSubs)
            {
                Assert(ShieldDefinitions.TryGet(id, out var d), $"Missing def {id}");
                Assert(d.DefaultEnabled, $"{id} must default to DefaultEnabled=true (auto-active once installed & powered)");
                Assert(new ShieldRuntimeState(null!, d).IsEnabled, $"{id} runtime state must initialize ON");
            }

            // Peak assist: 4,800 kW total vs 2,200 kW sustain => 2,600 kW spike offloaded onto 450 kW*min cap
            ShieldMath.ComputeCapacitorPeakAssist(4800f, 2200f, 450f, 1.0f, out float gridKw, out float capDrain);
            AssertNear(gridKw, 2200f, 0.5f, "Full peak assist leaves sustain load on grid");
            AssertNear(capDrain, 2600f / 60f, 0.05f, "Full peak assist capacitor drain kW-min");

            // Partial cap: only 20 kW*min left => clamps drain at 20 kW*min (= 1,200 kW for 1s), grid gets 3,600 kW
            ShieldMath.ComputeCapacitorPeakAssist(4800f, 2200f, 20f, 1.0f, out float partialGridKw, out float partialDrain);
            AssertNear(partialDrain, 20f, 0.01f, "Capacitor drain must never exceed available charge");
            AssertNear(partialGridKw, 3600f, 0.5f, "Remaining unassisted spike falls back to grid");

            // No spike (total == sustain): zero capacitor drain
            ShieldMath.ComputeCapacitorPeakAssist(2200f, 2200f, 450f, 1.0f, out float idleGridKw, out float idleDrain);
            AssertNear(idleGridKw, 2200f, 0.01f, "Idle grid kW unchanged");
            AssertNear(idleDrain, 0f, 0.001f, "Idle does not drain linked peak-assist capacitor");
        }

        private static void TestPowerBalanceAndThermalWear()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breach), "Missing subshield_breachseal");

            float ocWear = ShieldDefinitions.GlobalRules.OverchargeConditionDecayPerSec;

            // Base Core (Aegis-360) OFF -> 0 kW + 0 wear
            float offKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, isEnabled: false, isOperational: false, isRecharging: false, isCollapsed: false, isEmpDisrupted: false, overchargeMode: false, rechargeRatePct: 1f, sealedBreachCount: 0, globalPowerScale: 1f, efficiencyUpgradeLevel: 0);
            float offWear = ShieldMath.ComputeActiveThermalWear(baseCore.ActiveWearPerSec, isEnabled: false, isOperational: false, overchargeMode: false, ocWear, 1f);
            AssertNear(offKw, 0f, 0.01f, "Base Core OFF draw");
            AssertNear(offWear, 0f, 0.001f, "Base Core OFF wear");

            // Base Core ON full HP -> 1,200 kW + 0.10%/s wear
            float onKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float onWear = ShieldMath.ComputeActiveThermalWear(baseCore.ActiveWearPerSec, true, true, false, ocWear, 1f);
            AssertNear(onKw, 1200f, 0.5f, "Base Core ON sustain draw");
            AssertNear(onWear, 0.10f, 0.001f, "Base Core ON thermal wear");

            // Base Core 100% recharge -> 2,800 kW (1200 + 1600)
            float rechKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, true, false, false, false, 1f, 0, 1f, 0);
            AssertNear(rechKw, 2800f, 0.5f, "Base Core 100% recharge draw");

            // Base Core 100% recharge + Overcharge -> 3,500 kW + (0.10 + 2.50 = 2.60%/s) wear
            float ocKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, true, false, false, true, 1f, 0, 1f, 0);
            float ocWearTotal = ShieldMath.ComputeActiveThermalWear(baseCore.ActiveWearPerSec, true, true, true, ocWear, 1f);
            AssertNear(ocKw, 3500f, 0.5f, "Base Core Overcharge peak draw");
            AssertNear(ocWearTotal, 2.60f, 0.01f, "Base Core Overcharge thermal wear");

            // Heavy Core (Aegis-720) ON sustain -> 2,400 kW + 0.18%/s wear; recharge -> 5,200 kW; Overcharge -> 6,500 kW + 2.68%/s wear
            float heavyOnKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float heavyWear = ShieldMath.ComputeActiveThermalWear(heavyCore.ActiveWearPerSec, true, true, false, ocWear, 1f);
            float heavyRechKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, true, false, false, false, 1f, 0, 1f, 0);
            float heavyOcKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, true, false, false, true, 1f, 0, 1f, 0);
            float heavyOcWear = ShieldMath.ComputeActiveThermalWear(heavyCore.ActiveWearPerSec, true, true, true, ocWear, 1f);
            AssertNear(heavyOnKw, 2400f, 0.5f, "Heavy Core ON sustain draw");
            AssertNear(heavyWear, 0.18f, 0.001f, "Heavy Core ON thermal wear");
            AssertNear(heavyRechKw, 5200f, 0.5f, "Heavy Core 100% recharge draw");
            AssertNear(heavyOcKw, 6500f, 0.5f, "Heavy Core Overcharge peak draw");
            AssertNear(heavyOcWear, 2.68f, 0.01f, "Heavy Core Overcharge thermal wear");

            // Bastion Small ON sustain -> 450 kW + 0 idle wear
            float bastionKw = ShieldMath.ComputeSubmarinePowerDemandKw(bastion, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float bastionWear = ShieldMath.ComputeActiveThermalWear(bastion.ActiveWearPerSec, true, true, false, ocWear, 1f);
            AssertNear(bastionKw, 450f, 0.5f, "Bastion Small sustain draw");
            AssertNear(bastionWear, 0f, 0.001f, "Bastion Small zero idle wear");

            // Breach-Seal armed standby (60 kW) vs sealing 1/2 (1,000 kW) & 2/2 cap (2,000 kW, clamped above cap)
            float breachIdle = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 0, 1f, 0);
            float breachOne = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 1, 1f, 0);
            float breachTwo = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 2, 1f, 0);
            float breachOverCap = ShieldMath.ComputeSubmarinePowerDemandKw(breach, true, true, false, false, false, false, 1f, 3, 1f, 0);
            AssertNear(breachIdle, 60f, 0.5f, "Breach-Seal armed draw");
            AssertNear(breachOne, 1000f, 0.5f, "Breach-Seal 1/2-breach draw");
            AssertNear(breachTwo, 2000f, 0.5f, "Breach-Seal 2/2-cap draw");
            AssertNear(breachOverCap, 2000f, 0.5f, "Breach-Seal over-cap clamped draw");
        }

        private static void TestFocusModeCoverageDrainAndKnockback()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");

            // Base Core (Aegis-360) Focus Mode: 30 deg arc (+/-15 deg), 0.35x drain (~2,571.4 eff. HP), 1.50x knockback
            Assert(baseCore.SupportsFocusMode, "subshield_core_360 must support Focus Mode");
            AssertNear(ShieldMath.ComputeEffectiveArcWidthDeg(baseCore, focusMode: false), 360f, 0.01f, "Base Core 360 arc");
            float focusArc = ShieldMath.ComputeEffectiveArcWidthDeg(baseCore, focusMode: true);
            AssertNear(focusArc, 30f, 0.01f, "Base Core Focus 30 arc");

            // Aimed bow (0 deg): +/-15 deg protected, flanks outside +/-15 deg exposed
            Assert(ShieldMath.IsAngleInArc(0f, 0f, focusArc), "Bow 0 deg covered");
            Assert(ShieldMath.IsAngleInArc(12f, 0f, focusArc), "12 deg covered");
            Assert(ShieldMath.IsAngleInArc(348f, 0f, focusArc), "348 deg covered");
            Assert(!ShieldMath.IsAngleInArc(20f, 0f, focusArc), "20 deg outside +/-15 deg Focus arc");
            Assert(!ShieldMath.IsAngleInArc(340f, 0f, focusArc), "340 deg outside +/-15 deg Focus arc");
            Assert(!ShieldMath.IsAngleInArc(90f, 0f, focusArc), "Dorsal flank 90 deg exposed");
            Assert(!ShieldMath.IsAngleInArc(180f, 0f, focusArc), "Stern flank 180 deg exposed");
            Assert(!ShieldMath.IsAngleInArc(270f, 0f, focusArc), "Ventral flank 270 deg exposed");

            float coreDrainMult = ShieldMath.ComputeFocusDamageMultiplier(baseCore, focusMode: true);
            AssertNear(coreDrainMult, 0.50f, 0.001f, "Base Core Focus damage mult 0.50x");
            // 900 HP / 0.50 = 1800 eff. HP => taking 1680 raw damage drains 840 HP and leaves 60 HP!
            var coreAbs = ShieldMath.ComputeAbsorption(baseCore.MaxHp, 1680f, false, false, 3.5f, 1.5f, false, frontBoostMult: coreDrainMult);
            AssertNear(coreAbs.Absorbed, 840f, 0.5f, "Base Core Focus absorbs 1680 raw as 840 shield HP");
            AssertNear(coreAbs.RemainingHp, 60f, 0.5f, "Base Core Focus remaining HP");
            Assert(!coreAbs.Broke, "Base Core Focus must survive 1680 raw damage (1800 eff HP)");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(baseCore, focusMode: true), 1.50f, 0.001f, "Base Core Focus +50% knockback");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(baseCore, focusMode: false), 1.00f, 0.001f, "Base Core 360 1.0x knockback");

            // Heavy Core (Aegis-720) Focus Mode: 30 deg arc (+/-15 deg), 0.50x drain (3,600 eff. HP), 1.50x knockback
            Assert(heavyCore.SupportsFocusMode, "subshield_phase_emp must support Focus Mode");
            AssertNear(ShieldMath.ComputeEffectiveArcWidthDeg(heavyCore, true), 30f, 0.01f, "Heavy Core Focus 30 arc");
            float heavyDrainMult = ShieldMath.ComputeFocusDamageMultiplier(heavyCore, true);
            AssertNear(heavyDrainMult, 0.50f, 0.001f, "Heavy Core Focus damage mult 0.50x");
            var heavyAbs = ShieldMath.ComputeAbsorption(heavyCore.MaxHp, 3360f, false, false, 0.45f, 0.50f, false, frontBoostMult: heavyDrainMult);
            AssertNear(heavyAbs.Absorbed, 1680f, 0.5f, "Heavy Core Focus absorbs 3360 raw as 1680 shield HP");
            AssertNear(heavyAbs.RemainingHp, 120f, 0.5f, "Heavy Core Focus remaining HP");
            Assert(!heavyAbs.Broke, "Heavy Core Focus must survive 3360 raw damage (3600 eff HP)");
            AssertNear(ShieldMath.ComputeFocusKnockbackMultiplier(heavyCore, true), 1.50f, 0.001f, "Heavy Core Focus +50% knockback");

            // Dedicated Bastion Small directional keeps its 90 deg local umbrella arc (360 px, 180 deg sweep) and does not toggle Focus Mode
            Assert(!bastion.SupportsFocusMode, "Bastion Small SupportsFocusMode must be false");
            AssertNear(bastion.ArcWidthDegrees, 90f, 0.01f, "Bastion Small keeps 90 deg directional arc");
            AssertNear(bastion.RadiusPx, 360f, 0.01f, "Bastion Small local umbrella radius 360 px");
            AssertNear(bastion.DefaultSweepDegrees, 180f, 0.01f, "Bastion Small default sweep 180 deg");
            AssertNear(ShieldMath.ComputeFocusDamageMultiplier(bastion, true), 1.0f, 0.001f, "Bastion unaffected by focus flag");
        }

        private static void TestFocusModePowerAndCrushDepth()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var bastion), "Missing subshield_emitter_small");

            // Base Core: 1,200 kW (360) -> 780 kW (Focus 0.65x)
            float core360Kw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: false);
            float coreFocusKw = ShieldMath.ComputeSubmarinePowerDemandKw(baseCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: true);
            AssertNear(core360Kw, 1200f, 0.5f, "Base Core 360 sustain 1200 kW");
            AssertNear(coreFocusKw, 780f, 0.5f, "Base Core Focus sustain 780 kW");

            // Heavy Core: 2,400 kW (360) -> 1,560 kW (Focus 0.65x)
            float heavy360Kw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: false);
            float heavyFocusKw = ShieldMath.ComputeSubmarinePowerDemandKw(heavyCore, true, true, false, false, false, false, 1f, 0, 1f, 0, focusMode: true);
            AssertNear(heavy360Kw, 2400f, 0.5f, "Heavy Core 360 sustain 2400 kW");
            AssertNear(heavyFocusKw, 1560f, 0.5f, "Heavy Core Focus sustain 1560 kW");

            // Scaled Crush-Depth Buffer: Base = 0.60x (+300 m at 500 m setting), Heavy = 1.00x (+500 m), Bastion = 0 m
            AssertNear(baseCore.GetEffectiveCrushDepthBufferMeters(500f), 300f, 0.01f, "Base Core +300 m crush buffer");
            AssertNear(heavyCore.GetEffectiveCrushDepthBufferMeters(500f), 500f, 0.01f, "Heavy Core +500 m crush buffer");
            AssertNear(baseCore.GetEffectiveCrushDepthBufferMeters(1000f), 600f, 0.01f, "Base Core scales linearly with setting");
            AssertNear(bastion.GetEffectiveCrushDepthBufferMeters(500f), 0f, 0.01f, "Directional emitter has 0 m crush buffer");

            // Both 360° cores buffer crush depth ONLY in 360 mode, never in Focus Mode or when OFF
            Assert(ShieldMath.CanBufferCrushDepth(baseCore, isEnabled: true, isOperational: true, focusMode: false), "Base Core 360 mode buffers crush depth");
            Assert(!ShieldMath.CanBufferCrushDepth(baseCore, isEnabled: true, isOperational: true, focusMode: true), "Base Core Focus disables crush depth buffer");
            Assert(!ShieldMath.CanBufferCrushDepth(baseCore, isEnabled: false, isOperational: true, focusMode: false), "OFF Base Core cannot buffer crush depth");
            Assert(ShieldMath.CanBufferCrushDepth(heavyCore, isEnabled: true, isOperational: true, focusMode: false), "Heavy Core 360 mode buffers crush depth");
            Assert(!ShieldMath.CanBufferCrushDepth(heavyCore, isEnabled: true, isOperational: true, focusMode: true), "Heavy Core Focus disables crush depth buffer");
            Assert(!ShieldMath.CanBufferCrushDepth(bastion, isEnabled: true, isOperational: true, focusMode: false), "Directional emitter does not buffer crush depth");
        }

        private static void TestTwoTierCoresBaseVsHeavyAndVanguard()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var baseCore), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var heavyCore), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdVanguardHarness, out var vanguard), "Missing vanguard_phase_harness");

            // Two-tier progression: Heavy Core has 2x HP, 2x sustain kW, 2x regen, stronger crush buffer, and EMP hardening
            AssertNear(baseCore.MaxHp, 900f, 0.5f, "Base Core MaxHp = 900");
            AssertNear(baseCore.RechargeRate, 20f, 0.5f, "Base Core RechargeRate = 20");
            AssertNear(baseCore.IdlePowerConsumptionKw, 1200f, 0.5f, "Base Core IdlePower = 1200 kW");
            AssertNear(baseCore.MaxRechargePowerKw, 1600f, 0.5f, "Base Core MaxRechargePower = 1600 kW");
            AssertNear(baseCore.CrushDrainPerSecAtMaxDepth, 75f, 0.5f, "Base Core CrushDrain = 75 HP/s");

            AssertNear(heavyCore.MaxHp, 1800f, 0.5f, "Heavy Core MaxHp = 1800");
            AssertNear(heavyCore.RechargeRate, 40f, 0.5f, "Heavy Core RechargeRate = 40");
            AssertNear(heavyCore.IdlePowerConsumptionKw, 2400f, 0.5f, "Heavy Core IdlePower = 2400 kW");
            AssertNear(heavyCore.MaxRechargePowerKw, 2800f, 0.5f, "Heavy Core MaxRechargePower = 2800 kW");
            AssertNear(heavyCore.CrushDrainPerSecAtMaxDepth, 90f, 0.5f, "Heavy Core CrushDrain = 90 HP/s");
            AssertNear(heavyCore.EmpMultiplier, 0.45f, 0.001f, "Heavy Core EMP mult 0.45x");
            AssertNear(heavyCore.EmpChargeConversionRatio, 0.15f, 0.001f, "Heavy Core EMP capacitor harvest 15%");
            AssertNear(heavyCore.EnergyMultiplier, 0.50f, 0.001f, "Heavy Core Energy mult 0.50x");

            // Focus Mode toggles cleanly via ApplyFocusMode with reserved stealth/silent bits 1 & 3 always 0
            var st = new ShieldRuntimeState(null!, heavyCore) { IsEnabled = true, HasPower = true };
            ShieldControlDispatcher.ApplyFocusMode(st, true);
            Assert(st.FocusMode, "ApplyFocusMode(true) enables FocusMode on Heavy Core");
            ushort flags = st.PackStateFlags();
            Assert((flags & (1 << 1)) == 0 && (flags & (1 << 3)) == 0, "Reserved Flags bits 1 and 3 must always pack as 0");
            ShieldControlDispatcher.ApplyFocusMode(st, false);
            Assert(!st.FocusMode, "ApplyFocusMode(false) clears FocusMode");

            // Removed opcodes 3 and 5 safely sanitize to 0
            AssertNear(ShieldControlDispatcher.ClampControlValue((ShieldControlOp)3, 1f), 0f, 0.001f, "Reserved opcode 3 ignored");
            AssertNear(ShieldControlDispatcher.ClampControlValue((ShieldControlOp)5, 1f), 0f, 0.001f, "Reserved opcode 5 ignored");

            // Vanguard Phase Discharge remains 100% intact after stealth removal
            AssertNear(vanguard.PhaseDischargeRadiusPx, 220f, 0.5f, "Vanguard PhaseDischargeRadiusPx intact");
            AssertNear(vanguard.PhaseDischargeThreshold, 100f, 0.5f, "Vanguard PhaseDischargeThreshold intact");
            AssertNear(vanguard.PhaseChargePerAbsorbedHp, 0.5f, 0.01f, "Vanguard PhaseChargePerAbsorbedHp intact");
            Assert((byte)ShieldControlOp.TriggerPhaseDischarge == 8, "TriggerPhaseDischarge opcode stays 8");
        }

        private static void TestControlProtocolFlagsAndQuantization()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core), "Missing subshield_core_360");

            var st = new ShieldRuntimeState(null!, core)
            {
                IsEnabled = true,
                OverchargeMode = true,
                FocusMode = true,
                RechargeRatePct = 0.65f
            };

            ushort packed = st.PackStateFlags();
            Assert((packed & (1 << 0)) != 0, "Bit 0 IsEnabled set");
            Assert((packed & (1 << 4)) != 0, "Bit 4 OverchargeMode set");
            Assert((packed & (1 << 8)) != 0, "Bit 8 FocusMode set");

            var rx = new ShieldRuntimeState(null!, core);
            rx.ApplySyncedState(900f, 1200f, packed, 45f, 0f, 1760f, 84f, ShieldRuntimeState.DequantizeRechargePct(ShieldRuntimeState.QuantizeRechargePct(0.65f)));
            Assert(rx.IsEnabled && rx.OverchargeMode && rx.FocusMode, "8-arg ApplySyncedState restores bit-8 FocusMode");
            AssertNear(rx.RechargeRatePct, 0.65f, 0.011f, "RechargeRatePct round-trip");

            // Recharge quantization clamping [10..100]
            Assert(ShieldRuntimeState.QuantizeRechargePct(0.02f) == 10, "Low recharge clamps to 10");
            Assert(ShieldRuntimeState.QuantizeRechargePct(2.5f) == 100, "High recharge clamps to 100");
            AssertNear(ShieldRuntimeState.DequantizeRechargePct(10), 0.10f, 0.001f, "Dequantize 10 -> 0.10");
            AssertNear(ShieldRuntimeState.DequantizeRechargePct(100), 1.00f, 0.001f, "Dequantize 100 -> 1.00");

            // ClampControlValue sanitization
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetEnabled, float.NaN), 0f, 0.001f, "NaN toggle -> 0");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetFacingAngle, float.NaN), 0f, 0.001f, "NaN angle -> 0");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetFacingAngle, 375f), 15f, 0.001f, "Wrap 375 -> 15");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetFacingAngle, -30f), 330f, 0.001f, "Wrap -30 -> 330");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetRechargeRate, 0.02f), 0.10f, 0.001f, "Clamp recharge 0.02 -> 0.10");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetRechargeRate, 5.0f), 1.00f, 0.001f, "Clamp recharge 5.0 -> 1.00");
            AssertNear(ShieldControlDispatcher.ClampControlValue(ShieldControlOp.SetRechargeRate, float.NaN), 0.10f, 0.001f, "Clamp recharge NaN -> 0.10");
        }

        private static void TestAuditPeriscopeAngleConversion()
        {
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(0f), 0f, 1e-3f, "Periscope 0 -> World 0");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(90f), 270f, 1e-3f, "Periscope 90 (down) -> World 270");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(180f), 180f, 1e-3f, "Periscope 180 -> World 180");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(270f), 90f, 1e-3f, "Periscope 270 (up) -> World 90");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(-90f), 90f, 1e-3f, "Periscope -90 (up) -> World 90");
            AssertNear(SubmarineShieldManager.ConvertPeriscopeAngleToWorldDeg(45f), 315f, 1e-3f, "Periscope 45 -> World 315");
        }

        private static void TestConsoleOnlyDirectGeneratorControlRejected()
        {
            string[] hardwareOnlyIds =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge,
                ShieldDefinitions.IdSubBreachSeal
            };

            string[] directlyControllableIds =
            {
                ShieldDefinitions.IdSubConsole,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit
            };

            for (int i = 0; i < hardwareOnlyIds.Length; i++)
            {
                Assert(!ShieldControlDispatcher.IsItemDirectlyControllable(hardwareOnlyIds[i]),
                    $"Hardware-only submarine shield '{hardwareOnlyIds[i]}' must reject direct UI/packet control");
            }

            for (int i = 0; i < directlyControllableIds.Length; i++)
            {
                Assert(ShieldControlDispatcher.IsItemDirectlyControllable(directlyControllableIds[i]),
                    $"Console / personal / dome item '{directlyControllableIds[i]}' must remain directly controllable");
            }

            Assert(!ShieldControlDispatcher.IsItemDirectlyControllable(null), "Null prefabId must return false");
            Assert(!ShieldControlDispatcher.IsItemDirectlyControllable("reactor1"), "Non-shield item must return false");

            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var isolatedMgr = new SubmarineShieldManager();
            ShieldControlDispatcher.OnSubmarineControlRequested += isolatedMgr.HandleSubmarineControlRequest;

            var sub = CreateTestSubmarine();
            for (int i = 0; i < hardwareOnlyIds.Length; i++)
            {
                string id = hardwareOnlyIds[i];
                Assert(ShieldDefinitions.TryGet(id, out var def), $"Missing definition for '{id}'");
                var genItem = CreateTestItem((ushort)(100 + i), id, sub);
                var st = new ShieldRuntimeState(genItem, def) { IsEnabled = false };
                ShieldStateStore.RegisterStateForTesting(genItem, st);

                bool applied = ShieldControlDispatcher.ApplyControl(genItem, ShieldControlOp.SetEnabled, 1f);
                Assert(!applied, $"ApplyControl must reject direct SetEnabled on hardware-only '{id}'");
                Assert(!st.IsEnabled, $"State of hardware-only '{id}' must remain unchanged after rejected ApplyControl");

                bool handledDirect = isolatedMgr.HandleSubmarineControlRequest(genItem, ShieldControlOp.SetEnabled, 1f, null, 0);
                Assert(!handledDirect, $"HandleSubmarineControlRequest must reject non-console '{id}'");
            }
        }

        private static void TestConsoleDeterministicOrderAndSetFixedMode()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core360Def), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var phaseDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterDef), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retrofitDef), "Missing subshield_retrofit_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing subshield_breachseal");

            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();

            var sub = CreateTestSubmarine();
            var console = CreateTestItem(5, ShieldDefinitions.IdSubConsole, sub);

            // Register in scrambled order (BreachSeal, Retrofit, Emitter, PhaseCore, Core360)
            var breachItem = CreateTestItem(50, ShieldDefinitions.IdSubBreachSeal, sub);
            var retrofitItem = CreateTestItem(40, ShieldDefinitions.IdSubRetrofitLarge, sub);
            var emitterItem = CreateTestItem(20, ShieldDefinitions.IdSubEmitterSmall, sub);
            var phaseItem = CreateTestItem(30, ShieldDefinitions.IdSubPhaseEmp, sub);
            var coreItem = CreateTestItem(10, ShieldDefinitions.IdSubCore360, sub);

            var breachState = new ShieldRuntimeState(breachItem, breachDef);
            var retrofitState = new ShieldRuntimeState(retrofitItem, retrofitDef) { FixedMode = false };
            var emitterState = new ShieldRuntimeState(emitterItem, emitterDef) { FixedMode = false };
            var phaseState = new ShieldRuntimeState(phaseItem, phaseDef) { FixedMode = false };
            var coreState = new ShieldRuntimeState(coreItem, core360Def) { FixedMode = false };

            ShieldStateStore.RegisterStateForTesting(breachItem, breachState);
            ShieldStateStore.RegisterStateForTesting(retrofitItem, retrofitState);
            ShieldStateStore.RegisterStateForTesting(emitterItem, emitterState);
            ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);
            ShieldStateStore.RegisterStateForTesting(coreItem, coreState);

            var ordered = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(ordered.Count == 3, $"Expected 3 console-managed targets (Cores + Retrofits only), got {ordered.Count}");
            Assert(ordered[0].Item.ID == 10, "Order[0] must be Aegis-360 Core (ID 10)");
            Assert(ordered[1].Item.ID == 30, "Order[1] must be Aegis-720 Heavy Core (ID 30)");
            Assert(ordered[2].Item.ID == 40, "Order[2] must be Fixed EVA Retrofit (ID 40)");

            // Bulk targetItemId=0 is strictly rejected (no All-Grid mode), and per-unit SetFixedMode returns false on Cores/Fixed Retrofits
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, targetItemId: 0),
                "Console bulk SetFixedMode(targetItemId=0) must be rejected");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, coreItem.ID),
                "Per-unit SetFixedMode on Core360 must return false");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, phaseItem.ID),
                "Per-unit SetFixedMode on Heavy Core must return false");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, retrofitItem.ID),
                "Per-unit SetFixedMode on Fixed Retrofit must return false");
            Assert(!emitterState.FixedMode && !retrofitState.FixedMode && !coreState.FixedMode && !phaseState.FixedMode && !breachState.FixedMode,
                "No shield should enter FixedMode via Console SetFixedMode");
        }

        private static void TestConsolePerUnitTargetScopingAndOutOfGridRejection()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core360Def), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var phaseDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterDef), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retrofitDef), "Missing subshield_retrofit_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing subshield_breachseal");

            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            ShieldControlDispatcher.OnSubmarineControlRequested += mgr.HandleSubmarineControlRequest;

            var subA = CreateTestSubmarine();
            var subB = CreateTestSubmarine();

            var consoleA = CreateTestItem(1, ShieldDefinitions.IdSubConsole, subA);
            var coreItem = CreateTestItem(11, ShieldDefinitions.IdSubCore360, subA);
            var phaseItem = CreateTestItem(12, ShieldDefinitions.IdSubPhaseEmp, subA);
            var emitterItem = CreateTestItem(13, ShieldDefinitions.IdSubEmitterSmall, subA);
            var retrofitItem = CreateTestItem(14, ShieldDefinitions.IdSubRetrofitLarge, subA);
            var breachItem = CreateTestItem(15, ShieldDefinitions.IdSubBreachSeal, subA);
            var foreignCoreItem = CreateTestItem(99, ShieldDefinitions.IdSubCore360, subB);

            var coreState = new ShieldRuntimeState(coreItem, core360Def) { IsEnabled = false, FacingAngleDeg = 0f, RechargeRatePct = 0.60f };
            var phaseState = new ShieldRuntimeState(phaseItem, phaseDef) { IsEnabled = false, FacingAngleDeg = 0f, FocusMode = false, RechargeRatePct = 0.60f };
            var emitterState = new ShieldRuntimeState(emitterItem, emitterDef) { IsEnabled = false, FixedMode = false, FacingAngleDeg = 90f };
            var retrofitState = new ShieldRuntimeState(retrofitItem, retrofitDef) { IsEnabled = false, FixedMode = false, FacingAngleDeg = 180f };
            var breachState = new ShieldRuntimeState(breachItem, breachDef) { IsEnabled = true };
            var foreignState = new ShieldRuntimeState(foreignCoreItem, core360Def) { IsEnabled = false };

            ShieldStateStore.RegisterStateForTesting(coreItem, coreState);
            ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);
            ShieldStateStore.RegisterStateForTesting(emitterItem, emitterState);
            ShieldStateStore.RegisterStateForTesting(retrofitItem, retrofitState);
            ShieldStateStore.RegisterStateForTesting(breachItem, breachState);
            ShieldStateStore.RegisterStateForTesting(foreignCoreItem, foreignState);

            bool RunConsoleOp(ShieldControlOp op, float val, ushort targetId)
            {
                if (AegisShieldsMod.IsAuthoritative)
                {
                    return ShieldControlDispatcher.ApplyControl(consoleA, op, val, actor: null, targetItemId: targetId);
                }
                return mgr.HandleConsoleControl(consoleA, op, val, targetId);
            }

            // 1. Periscope turrets & local Breach-Seals are strictly rejected by Bridge Console per-unit targeting
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, emitterItem.ID),
                "Console must reject per-unit SetEnabled on Periscope-operated Bastion turret");
            Assert(!emitterState.IsEnabled, "Rejected Bastion turret must remain disabled");
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, breachItem.ID),
                "Console must reject per-unit SetEnabled on locally toggled Breach-Seal");
            Assert(breachState.IsEnabled, "Rejected Breach-Seal must remain unchanged");

            // 2. Per-unit SetEnabled affects ONLY retrofitItem
            Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, retrofitItem.ID), "Per-unit SetEnabled on fixed retrofit must succeed");
            Assert(retrofitState.IsEnabled, "Targeted fixed retrofit must be enabled");
            Assert(!coreState.IsEnabled && !phaseState.IsEnabled && !emitterState.IsEnabled && breachState.IsEnabled,
                "Non-targeted shields must remain unchanged by per-unit SetEnabled");

            // 3. Per-unit SetFixedMode is cleanly rejected on cores, fixed retrofits, and excluded turrets
            Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, coreItem.ID), "SetFixedMode on 360 core must return false");
            Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, retrofitItem.ID), "SetFixedMode on fixed retrofit must return false");
            Assert(!RunConsoleOp(ShieldControlOp.SetFixedMode, 1f, emitterItem.ID), "SetFixedMode on excluded turret must return false");

            // 4. Per-unit SetFacingAngle affects ONLY coreItem
            Assert(RunConsoleOp(ShieldControlOp.SetFacingAngle, 215f, coreItem.ID), "Per-unit SetFacingAngle on core must succeed");
            AssertNear(coreState.FacingAngleDeg, 215f, 0.01f, "Targeted core angle updated to 215");
            AssertNear(emitterState.FacingAngleDeg, 90f, 0.01f, "Excluded emitter angle unchanged");
            AssertNear(phaseState.FacingAngleDeg, 0f, 0.01f, "Untargeted phase core angle unchanged");

            // 5. Per-unit SetFocusMode affects ONLY phaseItem
            Assert(RunConsoleOp(ShieldControlOp.SetFocusMode, 1f, phaseItem.ID), "Per-unit SetFocusMode on phase core must succeed");
            Assert(phaseState.FocusMode && !coreState.FocusMode, "Only targeted phase core should have FocusMode=true");

            // 6. Per-unit SetRechargeRate affects ONLY coreItem
            Assert(RunConsoleOp(ShieldControlOp.SetRechargeRate, 0.35f, coreItem.ID), "Per-unit SetRechargeRate on core must succeed");
            AssertNear(coreState.RechargeRatePct, 0.35f, 0.001f, "Targeted core recharge rate updated");
            AssertNear(phaseState.RechargeRatePct, 0.60f, 0.001f, "Untargeted phase core recharge rate unchanged");

            // 7. Out-of-grid TargetItemId rejection (foreign submarine shield & unknown ID)
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, foreignCoreItem.ID),
                "Console must reject TargetItemId belonging to another submarine");
            Assert(!foreignState.IsEnabled, "Foreign submarine shield must remain disabled");
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, 65000),
                "Console must reject unknown TargetItemId");

            // 8. Explicit linkedTo scoping rejects unlinked console-managed units AND ignores linked turrets/breach-seals
            consoleA.linkedTo.Add(coreItem);
            consoleA.linkedTo.Add(emitterItem);
            consoleA.linkedTo.Add(breachItem);
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, retrofitItem.ID),
                "Explicitly linked console must reject unlinked retrofit on the same submarine");
            Assert(retrofitState.IsEnabled, "Unlinked retrofit must remain unchanged when rejected");
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 1f, emitterItem.ID),
                "Explicitly linked Bastion turret must still be excluded from Console control");
            Assert(!RunConsoleOp(ShieldControlOp.SetEnabled, 0f, breachItem.ID),
                "Explicitly linked Breach-Seal must still be excluded from Console control");
            Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, coreItem.ID),
                "Explicitly linked console must allow controlling linked core");
            Assert(coreState.IsEnabled, "Linked core must now be enabled");
        }

        private static void TestConsoleNoAllGridIndividualManualActivationPreservesStacking()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var core360Def), "Missing subshield_core_360");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubPhaseEmp, out var phaseDef), "Missing subshield_phase_emp");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retrofitDef), "Missing subshield_retrofit_small");

            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();
            ShieldControlDispatcher.OnSubmarineControlRequested += mgr.HandleSubmarineControlRequest;

            var sub = CreateTestSubmarine();

            var console = CreateTestItem(600, ShieldDefinitions.IdSubConsole, sub);
            var coreItem = CreateTestItem(601, ShieldDefinitions.IdSubCore360, sub);
            var phaseItem = CreateTestItem(602, ShieldDefinitions.IdSubPhaseEmp, sub);
            var retrofitItem = CreateTestItem(603, ShieldDefinitions.IdSubRetrofitSmall, sub);
            AttachMockHoldable(retrofitItem, attachable: true, attached: true);

            var coreState = new ShieldRuntimeState(coreItem, core360Def)
            {
                IsEnabled = false,
                OverchargeMode = false,
                FocusMode = false,
                FixedMode = false,
                FacingAngleDeg = 15f,
                RechargeRatePct = 0.60f
            };
            var phaseState = new ShieldRuntimeState(phaseItem, phaseDef)
            {
                IsEnabled = false,
                OverchargeMode = false,
                FocusMode = false,
                FixedMode = false,
                FacingAngleDeg = 45f,
                RechargeRatePct = 0.60f
            };
            var retrofitState = new ShieldRuntimeState(retrofitItem, retrofitDef)
            {
                IsEnabled = false,
                OverchargeMode = false,
                FocusMode = false,
                FixedMode = false,
                MountCenterDeg = 90f,
                FacingAngleDeg = 90f,
                HasExplicitMountLimits = true,
                RechargeRatePct = 0.60f
            };

            ShieldStateStore.RegisterStateForTesting(coreItem, coreState);
            ShieldStateStore.RegisterStateForTesting(phaseItem, phaseState);
            ShieldStateStore.RegisterStateForTesting(retrofitItem, retrofitState);

            bool RunConsoleOp(ShieldControlOp op, float val, ushort targetId)
            {
                if (AegisShieldsMod.IsAuthoritative)
                {
                    return ShieldControlDispatcher.ApplyControl(console, op, val, actor: null, targetItemId: targetId);
                }
                return mgr.HandleConsoleControl(console, op, val, targetId);
            }

            // 1. Bulk targetItemId == 0 must be strictly rejected across EVERY ShieldControlOp with zero mutations
            ShieldControlOp[] allConsoleOps =
            {
                ShieldControlOp.SetEnabled,
                ShieldControlOp.SetFocusMode,
                ShieldControlOp.SetOvercharge,
                ShieldControlOp.SetFixedMode,
                ShieldControlOp.SetFacingAngle,
                ShieldControlOp.SetRechargeRate
            };
            float[] testValues = { 1f, 1f, 1f, 1f, 225f, 0.25f };

            for (int i = 0; i < allConsoleOps.Length; i++)
            {
                Assert(!RunConsoleOp(allConsoleOps[i], testValues[i], 0),
                    $"Console must reject bulk targetItemId=0 for {allConsoleOps[i]}");
            }

            Assert(!coreState.IsEnabled && !phaseState.IsEnabled && !retrofitState.IsEnabled,
                "Rejected targetItemId=0 SetEnabled must not enable any shield");
            Assert(!coreState.OverchargeMode && !phaseState.OverchargeMode && !retrofitState.OverchargeMode,
                "Rejected targetItemId=0 SetOvercharge must not overcharge any shield");
            Assert(!coreState.FocusMode && !phaseState.FocusMode && !retrofitState.FocusMode,
                "Rejected targetItemId=0 SetFocusMode must not focus any shield");
            Assert(!coreState.FixedMode && !phaseState.FixedMode && !retrofitState.FixedMode,
                "Rejected targetItemId=0 SetFixedMode must not mutate FixedMode");
            AssertNear(coreState.FacingAngleDeg, 15f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not mutate core angle");
            AssertNear(phaseState.FacingAngleDeg, 45f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not mutate heavy core angle");
            AssertNear(retrofitState.FacingAngleDeg, 90f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not mutate retrofit angle");
            AssertNear(coreState.RechargeRatePct, 0.60f, 0.001f, "Rejected targetItemId=0 SetRechargeRate must not mutate core recharge");
            AssertNear(phaseState.RechargeRatePct, 0.60f, 0.001f, "Rejected targetItemId=0 SetRechargeRate must not mutate heavy core recharge");
            AssertNear(retrofitState.RechargeRatePct, 0.60f, 0.001f, "Rejected targetItemId=0 SetRechargeRate must not mutate retrofit recharge");

            // 2. Individual manual activation preserves multi-shield stacking (activating B keeps A active!)
            Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, coreItem.ID), "Manual enable of Base Core must succeed");
            Assert(coreState.IsEnabled && !phaseState.IsEnabled && !retrofitState.IsEnabled,
                "Only Base Core should be enabled after first individual activation");

            Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, phaseItem.ID), "Manual enable of Heavy Core must succeed");
            Assert(coreState.IsEnabled && phaseState.IsEnabled && !retrofitState.IsEnabled,
                "Activating Heavy Core manually must leave Base Core ON (multi-shield stacking preserved)");

            Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 1f, retrofitItem.ID), "Manual enable of Retrofit must succeed");
            Assert(coreState.IsEnabled && phaseState.IsEnabled && retrofitState.IsEnabled,
                "All three manually activated console shields must remain ON simultaneously");

            Assert(RunConsoleOp(ShieldControlOp.SetEnabled, 0f, phaseItem.ID), "Manual disable of Heavy Core must succeed");
            Assert(coreState.IsEnabled && !phaseState.IsEnabled && retrofitState.IsEnabled,
                "Disabling one shield must leave the other stacked shields ON");

            // 3. Target selection & cycling strictly visits 1..N (zero All-Grid slot 0) and auto-selects active or first unit
            var ordered = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(ordered.Count == 3 && ordered[0].Item.ID == 601 && ordered[1].Item.ID == 602 && ordered[2].Item.ID == 603,
                "Deterministic target order must be [Base Core, Heavy Core, Retrofit]");

            // All OFF + unselected (0) -> auto-selects index 0 (first unit)
            coreState.IsEnabled = false;
            phaseState.IsEnabled = false;
            retrofitState.IsEnabled = false;
            ushort selId = 0;
            var picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(ordered, ref selId, out int selIdx, out bool changed);
            Assert(picked != null && selId == 601 && selIdx == 0 && changed,
                "Unselected console with all shields OFF must auto-select first unit (601), never 0");

            // Active unit present + unselected (0) -> auto-selects first enabled unit (602)
            phaseState.IsEnabled = true;
            selId = 0;
            picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(ordered, ref selId, out selIdx, out changed);
            Assert(picked != null && selId == 602 && selIdx == 1 && changed,
                "Unselected console must auto-select currently enabled unit (602)");

            // Forward cycle strictly visits 602 -> 603 -> 601 -> 602 (never 0!)
            ushort n1 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, 602, +1);
            ushort n2 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, n1, +1);
            ushort n3 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, n2, +1);
            Assert(n1 == 603 && n2 == 601 && n3 == 602,
                $"Forward console cycle must wrap strictly over individual units (got {n1}, {n2}, {n3})");

            // Backward cycle strictly visits 602 -> 601 -> 603 -> 602 (never 0!)
            ushort p1 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, 602, -1);
            ushort p2 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, p1, -1);
            ushort p3 = SubmarineShieldManager.ComputeNextConsoleTargetId(ordered, p2, -1);
            Assert(p1 == 601 && p2 == 603 && p3 == 602,
                $"Backward console cycle must wrap strictly over individual units (got {p1}, {p2}, {p3})");

            // Detaching/removing currently selected unit (602) auto-selects active remaining unit (603)
            retrofitState.IsEnabled = true;
            var afterDetach = new List<ShieldRuntimeState> { coreState, retrofitState };
            selId = 602;
            picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(afterDetach, ref selId, out selIdx, out changed);
            Assert(picked != null && selId == 603 && selIdx == 1 && changed,
                "Detaching selected unit must auto-select active remaining unit (603), never 0");

            // Single target stays fixed on that unit; empty list returns null / 0
            var singleList = new List<ShieldRuntimeState> { coreState };
            Assert(SubmarineShieldManager.ComputeNextConsoleTargetId(singleList, 601, +1) == 601 &&
                   SubmarineShieldManager.ComputeNextConsoleTargetId(singleList, 601, -1) == 601,
                "Single-target cycle must remain on that unit");

            var emptyList = new List<ShieldRuntimeState>();
            selId = 603;
            picked = SubmarineShieldManager.ResolveConsoleSelectedUnit(emptyList, ref selId, out selIdx, out changed);
            Assert(picked == null && selId == 0 && selIdx == -1 && changed,
                "Empty target list must cleanly reset selection to 0 / null");
            Assert(SubmarineShieldManager.ComputeNextConsoleTargetId(emptyList, 0, +1) == 0,
                "Cycling empty target list must return 0");
        }

        private static void TestTurretRotationLimitsCwToWorldRoundTrip()
        {
            // 1. Vanilla coilgun dorsal default (180, 360) -> center 90 deg (up), sweep 180 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(180f, 360f, out float center, out float sweep);
            AssertNear(center, 90f, 0.01f, "Coilgun dorsal mount center = 90");
            AssertNear(sweep, 180f, 0.01f, "Coilgun dorsal sweep = 180");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out float minCw, out float maxCw);
            AssertNear(minCw, 180f, 0.01f, "Coilgun inverse minCW = 180");
            AssertNear(maxCw, 360f, 0.01f, "Coilgun inverse maxCW = 360");

            // 2. Dugong ventral coilgun (-0.56, 180.95) -> center 269.805 deg (down), sweep 181.51 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(-0.56f, 180.95f, out center, out sweep);
            AssertNear(center, 269.805f, 0.01f, "Dugong ventral center = 269.805");
            AssertNear(sweep, 181.51f, 0.01f, "Dugong ventral sweep = 181.51");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out minCw, out maxCw);
            ShieldMath.ConvertTurretRotationLimitsToWorld(minCw, maxCw, out float rtCenter, out float rtSweep);
            AssertNear(rtCenter, center, 0.01f, "Dugong ventral round-trip center");
            AssertNear(rtSweep, sweep, 0.01f, "Dugong ventral round-trip sweep");

            // 3. Orca recessed bow-dorsal coilgun (-90.07, 12.18) -> center 38.945 deg, sweep 102.25 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(-90.07f, 12.18f, out center, out sweep);
            AssertNear(center, 38.945f, 0.01f, "Orca bow-dorsal center = 38.945");
            AssertNear(sweep, 102.25f, 0.01f, "Orca bow-dorsal sweep = 102.25");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out minCw, out maxCw);
            ShieldMath.ConvertTurretRotationLimitsToWorld(minCw, maxCw, out rtCenter, out rtSweep);
            AssertNear(rtCenter, center, 0.01f, "Orca bow-dorsal round-trip center");
            AssertNear(rtSweep, sweep, 0.01f, "Orca bow-dorsal round-trip sweep");

            // 4. Winterhalter angled stern-ventral coilgun (47.06, 193.81) -> center 239.565 deg, sweep 146.75 deg
            ShieldMath.ConvertTurretRotationLimitsToWorld(47.06f, 193.81f, out center, out sweep);
            AssertNear(center, 239.565f, 0.01f, "Winterhalter stern-ventral center = 239.565");
            AssertNear(sweep, 146.75f, 0.01f, "Winterhalter stern-ventral sweep = 146.75");
            ShieldMath.ConvertWorldMountToTurretRotationLimits(center, sweep, out minCw, out maxCw);
            AssertNear(minCw, 47.06f, 0.01f, "Winterhalter inverse minCW = 47.06");
            AssertNear(maxCw, 193.81f, 0.01f, "Winterhalter inverse maxCW = 193.81");

            // 5. Defensive NaN and inverted-limit sanitization
            ShieldMath.ConvertTurretRotationLimitsToWorld(float.NaN, 180f, out center, out sweep);
            AssertNear(center, 90f, 0.01f, "NaN rotation limits fallback center 90");
            AssertNear(sweep, 180f, 0.01f, "NaN rotation limits fallback sweep 180");
            ShieldMath.ConvertTurretRotationLimitsToWorld(360f, 180f, out center, out sweep);
            AssertNear(center, 90f, 0.01f, "Inverted limits swap cleanly to center 90");
            AssertNear(sweep, 180f, 0.01f, "Inverted limits swap cleanly to sweep 180");
        }

        private static void TestTurretClampBearingEdgeClampAndFlipX()
        {
            // Verify all 4 directional definitions carry exact approved radii, arcs, and default sweeps
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSanctuaryDome, out var domeDef), "Missing sanctuary_dome_projector");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emSmall), "Missing subshield_emitter_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterLarge, out var emLarge), "Missing subshield_emitter_large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmall), "Missing subshield_retrofit_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retLarge), "Missing subshield_retrofit_large");

            AssertNear(emSmall.RadiusPx, 360f, 0.01f, "Emitter Small radius 360");
            AssertNear(emSmall.ArcWidthDegrees, 90f, 0.01f, "Emitter Small arc 90");
            AssertNear(emSmall.DefaultSweepDegrees, 180f, 0.01f, "Emitter Small sweep 180");
            Assert(emSmall.SupportsSteering && !emSmall.SupportsFixedMode, "Emitter Small is periscope-steerable without Console Fixed Lock");
            AssertNear(emLarge.RadiusPx, 500f, 0.01f, "Emitter Large radius 500");
            AssertNear(emLarge.ArcWidthDegrees, 105f, 0.01f, "Emitter Large arc 105");
            AssertNear(emLarge.DefaultSweepDegrees, 180f, 0.01f, "Emitter Large sweep 180");
            Assert(emLarge.SupportsSteering && !emLarge.SupportsFixedMode, "Emitter Large is periscope-steerable without Console Fixed Lock");
            AssertNear(retSmall.RadiusPx, 300f, 0.01f, "Retrofit Small radius 300");
            AssertNear(retSmall.ArcWidthDegrees, 90f, 0.01f, "Retrofit Small fixed arc 90");
            AssertNear(retSmall.DefaultSweepDegrees, 90f, 0.01f, "Retrofit Small fixed sweep 90");
            Assert(!retSmall.SupportsSteering && !retSmall.SupportsFixedMode, "Retrofit Small must be fixed-only");
            AssertNear(retLarge.RadiusPx, 440f, 0.01f, "Retrofit Large radius 440");
            AssertNear(retLarge.ArcWidthDegrees, 100f, 0.01f, "Retrofit Large fixed arc 100");
            AssertNear(retLarge.DefaultSweepDegrees, 100f, 0.01f, "Retrofit Large fixed sweep 100");
            Assert(!retLarge.SupportsSteering && !retLarge.SupportsFixedMode, "Retrofit Large must be fixed-only");

            // Monotonic umbrella hierarchy: SanctuaryMax (280) < SmallRetrofit (300) < SmallTurret (360) < HeavyRetrofit (440) < HeavyTurret (500)
            Assert(domeDef.MaxRadiusPx < retSmall.RadiusPx &&
                   retSmall.RadiusPx < emSmall.RadiusPx &&
                   emSmall.RadiusPx < retLarge.RadiusPx &&
                   retLarge.RadiusPx < emLarge.RadiusPx,
                "Directional shield radii must follow monotonic hierarchy: SanctuaryMax < SmallRetrofit < SmallTurret < HeavyRetrofit < HeavyTurret");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(null), 360f, 0.01f, "Null fallback turret radius 360");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubEmitterSmall }), 360f, 0.01f, "Small Turret fallback radius 360");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubEmitterLarge }), 500f, 0.01f, "Heavy Turret fallback radius 500");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubRetrofitSmall }), 300f, 0.01f, "Small Retrofit fallback radius 300");
            AssertNear(SubmarineShieldManager.GetTurretLocalRadiusPx(new ShieldDefinition { Identifier = ShieldDefinitions.IdSubRetrofitLarge }), 440f, 0.01f, "Heavy Retrofit fallback radius 440");

            // 1. Dorsal 180 deg sweep with 90 deg arc -> halfTravel = +/-45 deg -> legal bearing [45, 135]
            float bIn = ShieldMath.ClampTurretBearing(115f, 90f, 180f, 90f, out bool clamped);
            AssertNear(bIn, 115f, 0.01f, "In-sweep dorsal bearing unchanged");
            Assert(!clamped, "In-sweep dorsal bearing not clamped");

            float bBowStop = ShieldMath.ClampTurretBearing(10f, 90f, 180f, 90f, out clamped);
            AssertNear(bBowStop, 45f, 0.01f, "Bow over-travel clamps to 45 deg edge-stop");
            Assert(clamped, "Bow over-travel flagged clamped");

            float bSternStop = ShieldMath.ClampTurretBearing(175f, 90f, 180f, 90f, out clamped);
            AssertNear(bSternStop, 135f, 0.01f, "Stern over-travel clamps to 135 deg edge-stop");
            Assert(clamped, "Stern over-travel flagged clamped");

            float bThroughHull = ShieldMath.ClampTurretBearing(270f, 90f, 180f, 90f, out clamped);
            Assert(clamped && (Math.Abs(bThroughHull - 45f) < 0.05f || Math.Abs(bThroughHull - 135f) < 0.05f),
                "Through-hull opposite bearing clamps strictly to dorsal stop");

            // 2. Bow wraparound turret (mountCenter=0, sweep=180, arc=90 -> legal [315..360) U [0..45])
            float bWrapOk = ShieldMath.ClampTurretBearing(345f, 0f, 180f, 90f, out clamped);
            AssertNear(bWrapOk, 345f, 0.01f, "Bow wraparound 345 deg inside legal travel");
            Assert(!clamped, "Bow wraparound 345 deg not clamped");

            float bWrapLow = ShieldMath.ClampTurretBearing(290f, 0f, 180f, 90f, out clamped);
            AssertNear(bWrapLow, 315f, 0.01f, "Bow wraparound 290 deg clamps to 315 deg stop");
            Assert(clamped, "Bow wraparound 290 deg flagged clamped");

            // 3. Recessed Orca mount (sweep 102.25 deg) with Heavy Emitter (arc 105 deg > sweep)
            float effArc = ShieldMath.ComputeEffectiveTurretArc(105f, 102.25f);
            AssertNear(effArc, 102.25f, 0.01f, "Effective turret arc clamps to recessed mount sweep");
            float bRecessed = ShieldMath.ClampTurretBearing(75f, 38.945f, 102.25f, 105f, out clamped);
            AssertNear(bRecessed, 38.945f, 0.01f, "Recessed mount with arc >= sweep locks bearing at mountCenter");
            Assert(clamped, "Recessed off-center bearing flagged clamped");

            // 4. MirrorAngleHorizontalDeg (Submarine.FlipX)
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(0f), 180f, 0.01f, "FlipX 0 -> 180");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(180f), 0f, 0.01f, "FlipX 180 -> 0");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(90f), 90f, 0.01f, "FlipX 90 -> 90");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(270f), 270f, 0.01f, "FlipX 270 -> 270");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(39f), 141f, 0.01f, "FlipX 39 -> 141");
            AssertNear(ShieldMath.MirrorAngleHorizontalDeg(240f), 300f, 0.01f, "FlipX 240 -> 300");
        }

        private static void TestTurretLocalCoverageMeleeAndOutOfRange()
        {
            Vector2 turretPos = new Vector2(100f, 460f);
            const float radiusPx = 480f;
            const float facingDeg = 90f;
            const float effectiveArcDeg = 90f;
            const float mountCenterDeg = 90f;

            // 1. In-range frontal hit above dorsal turret
            bool hitFront = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: new Vector2(120f, 760f),
                attackOrigin: new Vector2(120f, 920f),
                out float dist);
            Assert(hitFront, "In-range frontal dorsal hit must be covered");
            Assert(dist <= radiusPx, "Frontal hit distance within radius");

            // 2. Direct monster bite on outer hull wall directly UNDER the dorsal turret dish (with attacker above)
            Vector2 wallUnderDish = new Vector2(100f, 430f); // 30 px below dish (angle 270 deg from turret!)
            bool biteWithAttacker = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: wallUnderDish,
                attackOrigin: new Vector2(100f, 540f),
                out _);
            Assert(biteWithAttacker, "Monster bite directly under dorsal turret dish must be covered via attackOrigin");

            // 3. Direct hull damage under dorsal turret dish when attackOrigin == null (inward -mountNormal*60 offset)
            bool biteNullOrigin = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: wallUnderDish,
                attackOrigin: null,
                out _);
            Assert(biteNullOrigin, "Null-origin hull damage directly under dorsal turret dish must be covered");

            // 4. Far bow hull section outside turret 480 px local radius must NOT be covered
            bool farMiss = ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: new Vector2(820f, 430f), // 720 px away
                attackOrigin: new Vector2(820f, 560f),
                out float farDist);
            Assert(!farMiss && farDist > radiusPx, "Far bow hull outside 480 px turret umbrella must NOT be covered");

            // 5. Opposite-side ventral hull bite below dorsal turret must NOT be covered (both with & without attacker)
            Vector2 ventralWall = new Vector2(100f, 160f); // 300 px below turret (within 480 px radius, wrong side!)
            Assert(!ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: ventralWall,
                attackOrigin: new Vector2(100f, 40f),
                out _), "Ventral attacker under dorsal turret must NOT be covered");
            Assert(!ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: ventralWall,
                attackOrigin: null,
                out _), "Null-origin ventral hull under dorsal turret must NOT be covered");

            // 6. Surface hit point right on the 480 px boundary passes float tolerance cleanly
            Assert(ShieldMath.TryTestTurretLocalCoverage(
                turretPos, radiusPx, facingDeg, effectiveArcDeg, mountCenterDeg,
                protectedPoint: turretPos + new Vector2(0f, radiusPx + 0.1f),
                attackOrigin: turretPos + new Vector2(0f, radiusPx + 200f),
                out _), "Boundary surface hit passes tolerance cleanly");
        }

        private static void TestTurretSegmentAndRayInwardHitAndOutwardPassthrough()
        {
            Vector2 turretPos = new Vector2(0f, 0f);
            const float radiusPx = 480f;
            const float facingDeg = 90f;
            const float effectiveArcDeg = 90f; // [45..135]

            // 1. Inward swept projectile entering the dorsal arc from outside
            bool segHit = ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(0f, 680f),
                new Vector2(0f, 280f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out Vector2 hitPt, out float tSeg, out float hitAngle);
            Assert(segHit, "Inward dorsal segment must intercept turret umbrella");
            AssertNear(hitPt.X, 0f, 0.5f, "Inward hit X = 0");
            AssertNear(hitPt.Y, 480f, 0.5f, "Inward hit Y = 480");
            AssertNear(tSeg, 0.5f, 0.01f, "Inward hit t = 0.5");
            AssertNear(hitAngle, 90f, 0.5f, "Inward hit angle = 90");

            // 2. Outward friendly shot starting inside the turret circle must pass through cleanly
            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(0f, 120f),
                new Vector2(0f, 700f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Friendly outward shot starting inside circle must pass through");

            // 3. Shot entering from outside outside-arc flank (0 deg bow) misses 90+/-45 dorsal arc
            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(700f, 0f),
                new Vector2(200f, 0f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Out-of-arc bow shot must miss dorsal turret arc");

            // 4. Far-away shot passing completely outside 480 px range misses
            Assert(!ShieldMath.TryIntersectSegmentTurretArc(
                new Vector2(800f, 680f),
                new Vector2(800f, 280f),
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Far-end shot outside 480 px radius must miss");

            // 5. Hitscan ray inward hit agrees with segment hit & respects maxRangePx
            bool rayHit = ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 680f),
                new Vector2(0f, -1f),
                maxRangePx: 500f,
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out Vector2 rayPt, out float rayDist, out float rayAngle);
            Assert(rayHit, "Inward dorsal hitscan ray must intercept turret umbrella");
            AssertNear(rayPt.Y, 480f, 0.5f, "Ray hit Y = 480");
            AssertNear(rayDist, 200f, 0.5f, "Ray distance = 200 px");
            AssertNear(rayAngle, 90f, 0.5f, "Ray angle = 90 deg");

            // 6. Outward friendly hitscan ray from inside umbrella passes through
            Assert(!ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 100f),
                new Vector2(0f, 1f),
                maxRangePx: 1000f,
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Outward hitscan ray from inside turret umbrella must pass through");

            // 7. Short ray stopping before the 480 px umbrella misses
            Assert(!ShieldMath.TryIntersectRayTurretArc(
                new Vector2(0f, 800f),
                new Vector2(0f, -1f),
                maxRangePx: 200f,
                turretPos, radiusPx, facingDeg, effectiveArcDeg,
                out _, out _, out _), "Ray stopping before umbrella surface must miss");
        }

        private static void TestTurretMountQuantizationPersistenceAndConsoleClamp()
        {
            // 1. AegisShieldStateRecord mount quantization exact cardinals + vanilla recessed cutouts + 0 unset
            Assert(!AegisShieldStateRecord.TryDecodeMountLimits(0, 0, out _, out _), "0/0 mount bytes decode as unset");
            Assert(!AegisShieldStateRecord.TryDecodeMountLimits(64, 0, out _, out _), "Partial 0 sweep decodes as unset");
            Assert(AegisShieldStateRecord.EncodeMountCenter(90f, hasExplicitLimits: false) == 0, "Non-explicit center encodes 0");
            Assert(AegisShieldStateRecord.EncodeMountSweep(180f, hasExplicitLimits: false) == 0, "Non-explicit sweep encodes 0");

            float[] cardinalCenters = { 0f, 90f, 180f, 270f };
            float[] standardSweeps = { 10f, 160f, 180f, 360f };
            for (int i = 0; i < cardinalCenters.Length; i++)
            {
                byte qc = AegisShieldStateRecord.EncodeMountCenter(cardinalCenters[i], true);
                byte qs = AegisShieldStateRecord.EncodeMountSweep(standardSweeps[i], true);
                Assert(AegisShieldStateRecord.TryDecodeMountLimits(qc, qs, out float dc, out float ds), "Cardinal mount decode");
                AssertNear(dc, cardinalCenters[i], 0.01f, $"Exact cardinal center {cardinalCenters[i]}");
                AssertNear(ds, standardSweeps[i], 0.01f, $"Exact standard sweep {standardSweeps[i]}");
            }

            // Recessed Orca & Winterhalter round-trip within <= 0.8 deg quantization resolution
            byte orcaC = AegisShieldStateRecord.EncodeMountCenter(38.945f, true);
            byte orcaS = AegisShieldStateRecord.EncodeMountSweep(102.25f, true);
            Assert(AegisShieldStateRecord.TryDecodeMountLimits(orcaC, orcaS, out float orcaDc, out float orcaDs), "Orca mount decode");
            Assert(Math.Abs(ShieldMath.DeltaAngleDeg(orcaDc, 38.945f)) <= 0.8f, "Orca center quantization <= 0.8 deg");
            Assert(Math.Abs(orcaDs - 102.25f) <= 0.8f, "Orca sweep quantization <= 0.8 deg");

            // 2. XML save/load round-trip of aegis_mount_center & aegis_mount_sweep with bearing clamp on load
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emitterDef), "Missing subshield_emitter_small");
            var savedState = new ShieldRuntimeState(null!, emitterDef)
            {
                MountCenterDeg = 270f,
                MountSweepDeg = 180f,
                HasExplicitMountLimits = true,
                FacingAngleDeg = 240f,
                IsEnabled = true
            };
            var xel = new XElement("Item");
            ShieldStateStore.SaveStateToXml(savedState, xel);
            Assert(xel.Attribute("aegis_mount_center") != null && xel.Attribute("aegis_mount_sweep") != null,
                "SaveStateToXml writes aegis_mount_center and aegis_mount_sweep for directional emitters");

            var loadedState = new ShieldRuntimeState(null!, emitterDef);
            ShieldStateStore.LoadStateFromXml(loadedState, xel);
            Assert(loadedState.HasExplicitMountLimits, "LoadStateFromXml restores HasExplicitMountLimits");
            AssertNear(loadedState.MountCenterDeg, 270f, 0.1f, "Loaded MountCenterDeg = 270");
            AssertNear(loadedState.MountSweepDeg, 180f, 0.1f, "Loaded MountSweepDeg = 180");
            AssertNear(loadedState.FacingAngleDeg, 240f, 0.1f, "Loaded FacingAngleDeg = 240");

            // Out-of-sweep saved angle clamps cleanly on load
            xel.SetAttributeValue("aegis_angle", "90.0");
            var clampedLoad = new ShieldRuntimeState(null!, emitterDef);
            ShieldStateStore.LoadStateFromXml(clampedLoad, xel);
            Assert(Math.Abs(ShieldMath.DeltaAngleDeg(clampedLoad.FacingAngleDeg, 270f)) <= 45.1f,
                "Out-of-sweep aegis_angle clamps cleanly into ventral legal stops on load");

            // 3. SubmarineShieldManager.ClampFacingForShield enforces mount stops cleanly
            float clampedDorsal = SubmarineShieldManager.ClampFacingForShield(savedState, 190f);
            AssertNear(clampedDorsal, 225f, 0.01f, "Ventral 270+/-45 emitter clamps 190 deg to 225 deg stop");
        }

        private static void TestRetrofitFixedBarrierAutoEnableSnapAndConsoleFilter()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmallDef), "Missing subshield_retrofit_small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitLarge, out var retLargeDef), "Missing subshield_retrofit_large");

            // 1. Legacy save XML with rotated aegis_angle, 160 deg sweep, and aegis_fixed=true snaps cleanly to MountCenterDeg
            var legacyXml = new XElement("Item",
                new XAttribute("aegis_angle", "125.0"),
                new XAttribute("aegis_mount_center", "90.0"),
                new XAttribute("aegis_mount_sweep", "160.0"),
                new XAttribute("aegis_fixed", "true"),
                new XAttribute("aegis_enabled", "true"));
            var loadedRet = new ShieldRuntimeState(null!, retSmallDef);
            ShieldStateStore.LoadStateFromXml(loadedRet, legacyXml);
            Assert(loadedRet.HasExplicitMountLimits, "Loaded retrofit retains explicit mount limits");
            AssertNear(loadedRet.MountCenterDeg, 90f, 0.01f, "Loaded retrofit MountCenterDeg = 90");
            AssertNear(loadedRet.FacingAngleDeg, 90f, 0.01f, "Legacy rotated retrofit aegis_angle snaps to MountCenterDeg");
            AssertNear(loadedRet.MountSweepDeg, 90f, 0.01f, "Loaded retrofit MountSweepDeg snaps to fixed arc 90");
            Assert(!loadedRet.FixedMode, "Fixed-only retrofit clears legacy aegis_fixed flag on load");

            // 2. GetTurretMountLimits enforces fixed sweep == arcWidth and snaps stale facing angles back to MountCenterDeg
            var heavyRetState = new ShieldRuntimeState(null!, retLargeDef)
            {
                MountCenterDeg = 270f,
                MountSweepDeg = 160f,
                FacingAngleDeg = 215f,
                HasExplicitMountLimits = true
            };
            SubmarineShieldManager.GetTurretMountLimits(
                heavyRetState,
                out float mc,
                out float ms,
                out float effArc,
                out float radiusPx);
            AssertNear(mc, 270f, 0.01f, "Heavy retrofit mountCenter = 270");
            AssertNear(ms, 100f, 0.01f, "Heavy retrofit mountSweep locks to 100");
            AssertNear(effArc, 100f, 0.01f, "Heavy retrofit effectiveArc = 100");
            AssertNear(radiusPx, 440f, 0.01f, "Heavy retrofit radius = 440");
            AssertNear(heavyRetState.FacingAngleDeg, 270f, 0.01f, "GetTurretMountLimits snaps stale retrofit facing to mountCenter");

            // 3. Console discovery excludes unmounted spares (shelf/inventory), includes installed barriers,
            //    and rejects SetFacingAngle & SetFixedMode while allowing Power/Overcharge/Recharge control
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);
            var mgr = new SubmarineShieldManager();

            var sub = CreateTestSubmarine();
            var console = CreateTestItem(500, ShieldDefinitions.IdSubConsole, sub);

            var mountedRetrofit = CreateTestItem(501, ShieldDefinitions.IdSubRetrofitSmall, sub);
            AttachMockHoldable(mountedRetrofit, attachable: true, attached: true);

            var shelfSpareRetrofit = CreateTestItem(502, ShieldDefinitions.IdSubRetrofitLarge, sub);
            AttachMockHoldable(shelfSpareRetrofit, attachable: true, attached: false);

            var stowedRetrofit = CreateTestItem(503, ShieldDefinitions.IdSubRetrofitSmall, sub);
            AttachMockHoldable(stowedRetrofit, attachable: true, attached: true);
            var fakeInv = (Inventory)RuntimeHelpers.GetUninitializedObject(typeof(ItemInventory));
            typeof(Item).GetField("parentInventory", TestInstFlags)?.SetValue(stowedRetrofit, fakeInv);

            var mountedState = new ShieldRuntimeState(mountedRetrofit, retSmallDef)
            {
                MountCenterDeg = 90f,
                FacingAngleDeg = 90f,
                HasExplicitMountLimits = true
            };
            var shelfState = new ShieldRuntimeState(shelfSpareRetrofit, retLargeDef);
            var stowedState = new ShieldRuntimeState(stowedRetrofit, retSmallDef);

            Assert(mountedState.IsEnabled, "Mounted retrofit initializes auto-enabled (DefaultEnabled=true)");
            Assert(SubmarineShieldManager.IsMountedForConsoleDiscovery(mountedRetrofit), "Attached exterior retrofit must be discovered by console");
            Assert(!SubmarineShieldManager.IsMountedForConsoleDiscovery(shelfSpareRetrofit), "Unattached shelf spare must be excluded from console");
            Assert(!SubmarineShieldManager.IsMountedForConsoleDiscovery(stowedRetrofit), "Inventory-stowed retrofit must be excluded from console");

            ShieldStateStore.RegisterStateForTesting(mountedRetrofit, mountedState);
            ShieldStateStore.RegisterStateForTesting(shelfSpareRetrofit, shelfState);
            ShieldStateStore.RegisterStateForTesting(stowedRetrofit, stowedState);

            var discovered = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(discovered.Count == 1 && discovered[0].Item.ID == 501,
                $"Console auto-discovery must include only the mounted retrofit (count={discovered.Count})");

            // Per-unit SetFacingAngle & SetFixedMode rejected; Power, Overcharge, Recharge succeed
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFacingAngle, 180f, mountedRetrofit.ID),
                "Per-unit SetFacingAngle must be rejected on fixed retrofit");
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFixedMode, 1f, mountedRetrofit.ID),
                "Per-unit SetFixedMode must be rejected on fixed retrofit");
            AssertNear(mountedState.FacingAngleDeg, 90f, 0.01f, "Fixed retrofit facing stays locked at 90");

            // Bulk targetItemId=0 SetFacingAngle must be strictly rejected and leave fixed retrofit untouched
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetFacingAngle, 210f, targetItemId: 0),
                "Console bulk targetItemId=0 SetFacingAngle must be rejected");
            AssertNear(mountedState.FacingAngleDeg, 90f, 0.01f, "Rejected targetItemId=0 SetFacingAngle must not rotate fixed retrofit");

            // Power toggle, Overcharge, and Recharge Rate work cleanly on fixed retrofit
            Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 0f, mountedRetrofit.ID) && !mountedState.IsEnabled,
                "Console can toggle fixed retrofit OFF");
            Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 1f, mountedRetrofit.ID) && mountedState.IsEnabled,
                "Console can toggle fixed retrofit back ON");
            Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetOvercharge, 1f, mountedRetrofit.ID) && mountedState.OverchargeMode,
                "Console can toggle Overcharge on fixed retrofit");
            Assert(mgr.HandleConsoleControl(console, ShieldControlOp.SetRechargeRate, 0.55f, mountedRetrofit.ID) &&
                   Math.Abs(mountedState.RechargeRatePct - 0.55f) < 0.001f,
                "Console can tune Recharge Rate on fixed retrofit");
        }

        private static void TestSwappableAttachableAllowSwappingMountedGating()
        {
            // 1. Pure truth-table check on ComputeAttachableAllowSwapping
            Assert(SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, true),
                "Mounted attachable swappable shield must allow swapping");
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(true, true, false),
                "Unmounted attachable swappable spare must NOT allow swapping");
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(true, false, true),
                "Non-attachable swappable item must return false from attachable helper");
            Assert(!SubmarineShieldManager.ComputeAttachableAllowSwapping(false, true, true),
                "Non-swappable attachable item must NOT allow swapping");

            // 2. Runtime SyncAttachableAllowSwapping gating on mock Items
            var swappableField = typeof(ItemPrefab).GetField("<SwappableItem>k__BackingField", TestInstFlags);
            Assert(swappableField != null, "ItemPrefab.<SwappableItem>k__BackingField must exist for swappable test");

            var sub = CreateTestSubmarine();

            // Mounted swappable core (starts AllowSwapping=false as on vanilla Player subs -> flips to true when mounted, false when detached)
            var coreItem = CreateTestItem(601, ShieldDefinitions.IdSubCore360, sub);
            var mockSwap = (SwappableItem)RuntimeHelpers.GetUninitializedObject(typeof(SwappableItem));
            swappableField!.SetValue(coreItem.Prefab, mockSwap);
            AttachMockHoldable(coreItem, attachable: true, attached: true);
            coreItem.AllowSwapping = false;

            SubmarineShieldManager.SyncAttachableAllowSwapping(coreItem, mounted: true);
            Assert(coreItem.AllowSwapping, "Mounted swappable core must flip AllowSwapping to true on vanilla subs");

            SubmarineShieldManager.SyncAttachableAllowSwapping(coreItem, mounted: false);
            Assert(!coreItem.AllowSwapping, "Detached/stowed swappable core spare must flip AllowSwapping back to false");

            // Non-attachable turret hardpoint emitter must NOT have its AllowSwapping modified by SyncAttachableAllowSwapping
            var turretEmitter = CreateTestItem(602, ShieldDefinitions.IdSubEmitterSmall, sub);
            swappableField.SetValue(turretEmitter.Prefab, mockSwap);
            turretEmitter.AllowSwapping = true;
            SubmarineShieldManager.SyncAttachableAllowSwapping(turretEmitter, mounted: false);
            Assert(turretEmitter.AllowSwapping, "Non-attachable turret emitter AllowSwapping must remain untouched");

            // Non-swappable attachable device (breach seal) must remain AllowSwapping=false even when mounted
            var breachSeal = CreateTestItem(603, ShieldDefinitions.IdSubBreachSeal, sub);
            AttachMockHoldable(breachSeal, attachable: true, attached: true);
            breachSeal.AllowSwapping = false;
            SubmarineShieldManager.SyncAttachableAllowSwapping(breachSeal, mounted: true);
            Assert(!breachSeal.AllowSwapping, "Non-swappable breach seal must stay AllowSwapping=false");
        }

        private static void TestConsoleScopeCoresAndRetrofitsOnlyExcludesTurretsAndBreachSeal()
        {
            string[] consoleManaged =
            {
                ShieldDefinitions.IdSubCore360,
                ShieldDefinitions.IdSubPhaseEmp,
                ShieldDefinitions.IdSubRetrofitSmall,
                ShieldDefinitions.IdSubRetrofitLarge
            };
            for (int i = 0; i < consoleManaged.Length; i++)
            {
                Assert(ShieldDefinitions.TryGet(consoleManaged[i], out var def), $"Missing def '{consoleManaged[i]}'");
                Assert(SubmarineShieldManager.IsConsoleManagedShield(def),
                    $"'{consoleManaged[i]}' MUST be managed by Bridge subshield_console");
            }

            string[] consoleExcluded =
            {
                ShieldDefinitions.IdSubEmitterSmall,
                ShieldDefinitions.IdSubEmitterLarge,
                ShieldDefinitions.IdTurretShieldAddonSmall,
                ShieldDefinitions.IdTurretShieldAddonLarge,
                ShieldDefinitions.IdSubBreachSeal,
                ShieldDefinitions.IdAegisDirectional,
                ShieldDefinitions.IdHelios360,
                ShieldDefinitions.IdSanctuaryDome,
                ShieldDefinitions.IdVanguardHarness,
                ShieldDefinitions.IdAegisProsthetic,
                ShieldDefinitions.IdAegisCombatDivingSuit,
                ShieldDefinitions.IdAegisAbyssDivingSuit
            };
            for (int i = 0; i < consoleExcluded.Length; i++)
            {
                Assert(ShieldDefinitions.TryGet(consoleExcluded[i], out var def), $"Missing def '{consoleExcluded[i]}'");
                Assert(!SubmarineShieldManager.IsConsoleManagedShield(def),
                    $"'{consoleExcluded[i]}' MUST NOT be managed by Bridge subshield_console");
            }
            Assert(!SubmarineShieldManager.IsConsoleManagedShield(null), "null ShieldDefinition must return false");
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(null), "null ShieldRuntimeState must return false");

            // Confirm GetConsoleTargetShields filters BOTH explicit linkedTo AND same-sub discovery
            using var scope = BeginIsolatedCombatAndHubScope(resetStateStore: true);

            var sub = CreateTestSubmarine();
            var console = CreateTestItem(700, ShieldDefinitions.IdSubConsole, sub);

            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubCore360, out var coreDef), "Missing core");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterSmall, out var emSmallDef), "Missing emitter small");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubEmitterLarge, out var emLargeDef), "Missing emitter large");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef), "Missing breach seal");
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubRetrofitSmall, out var retSmallDef), "Missing retrofit small");

            var core = CreateTestItem(701, ShieldDefinitions.IdSubCore360, sub);
            var emSmall = CreateTestItem(702, ShieldDefinitions.IdSubEmitterSmall, sub);
            var emLarge = CreateTestItem(703, ShieldDefinitions.IdSubEmitterLarge, sub);
            var breach = CreateTestItem(704, ShieldDefinitions.IdSubBreachSeal, sub);
            var retSmall = CreateTestItem(705, ShieldDefinitions.IdSubRetrofitSmall, sub);
            var turretAddon = CreateTestTaggedItem(706, "coilgun", "turret", "smallturret");
            typeof(Entity).GetField("<Submarine>k__BackingField", TestInstFlags)?.SetValue(turretAddon, sub);
            AttachMockTurret(turretAddon, new Vector2(180f, 360f));

            var coreState = new ShieldRuntimeState(core, coreDef);
            var emSmallState = new ShieldRuntimeState(emSmall, emSmallDef);
            var emLargeState = new ShieldRuntimeState(emLarge, emLargeDef);
            var breachState = new ShieldRuntimeState(breach, breachDef);
            var retSmallState = new ShieldRuntimeState(retSmall, retSmallDef);

            ShieldStateStore.RegisterStateForTesting(core, coreState);
            ShieldStateStore.RegisterStateForTesting(emSmall, emSmallState);
            ShieldStateStore.RegisterStateForTesting(emLarge, emLargeState);
            ShieldStateStore.RegisterStateForTesting(breach, breachState);
            ShieldStateStore.RegisterStateForTesting(retSmall, retSmallState);
            var turretAddonState = ShieldStateStore.SetTurretAddonTier(turretAddon, TurretAddonTier.Small, resetHpToFull: true)!;

            Assert(SubmarineShieldManager.IsConsoleManageableShield(coreState), "360 Core is console-manageable");
            Assert(SubmarineShieldManager.IsConsoleManageableShield(retSmallState), "Fixed Retrofit is console-manageable");
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(emSmallState), "Legacy standalone turret emitter is NOT console-manageable");
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(emLargeState), "Legacy heavy turret emitter is NOT console-manageable");
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(turretAddonState), "Weapon turret Bastion add-on is NOT console-manageable");
            Assert(!SubmarineShieldManager.IsConsoleManageableShield(breachState), "Breach-Seal is NOT console-manageable");

            var autoTargets = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(autoTargets.Count == 2 && autoTargets[0].Item.ID == 701 && autoTargets[1].Item.ID == 705,
                $"Auto-discovery must yield only Core + Retrofit, excluding all turret shields (count={autoTargets.Count})");

            // Even if a sub explicitly links turret add-ons, legacy turrets, or breach-seals to console, they stay excluded
            console.linkedTo.Add(emSmall);
            console.linkedTo.Add(emLarge);
            console.linkedTo.Add(turretAddon);
            console.linkedTo.Add(breach);
            var filteredLinks = SubmarineShieldManager.GetConsoleTargetShields(console);
            Assert(filteredLinks.Count == 2 && filteredLinks[0].Item.ID == 701 && filteredLinks[1].Item.ID == 705,
                "Explicit console links to turret shields/breach-seals must be ignored cleanly");

            // Console control requests targeting turret add-ons must be strictly rejected
            var mgr = new SubmarineShieldManager();
            Assert(!mgr.HandleConsoleControl(console, ShieldControlOp.SetEnabled, 1f, turretAddon.ID) && !turretAddonState.IsEnabled,
                "Bridge console must reject SetEnabled on turret add-on (periscope-only activation)");
            Assert(!mgr.HandleSubmarineControlRequest(console, ShieldControlOp.SetEnabled, 1f, null, turretAddon.ID) && !turretAddonState.IsEnabled,
                "HandleSubmarineControlRequest from subshield_console must reject turret add-on toggle");
        }

        private static void TestPeriscopeHybridT3TapToggleHoldOverchargeAndButtonPulse()
        {
            var ts = default(SubmarineShieldManager.PeriscopeTriggerState);
            bool isEnabled = false;
            bool overcharge = false;

            // 1. Click LMB when OFF -> turns shield ON immediately (0 ms latency); holding past 0.45 s from OFF never surges
            bool changed = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 10.00, true, ref isEnabled, ref overcharge);
            Assert(changed && isEnabled && !overcharge, "Rising edge while OFF must enable shield immediately without overcharge");
            Assert(ts.TriggerHeld && ts.TriggerStartedFromOff, "State must record TriggerHeld & TriggerStartedFromOff");

            for (int i = 1; i <= 12; i++)
            {
                double t = 10.00 + i * 0.05; // up to 10.60 s (0.60 s held)
                bool cont = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!cont && isEnabled && !overcharge, "Holding from OFF must keep shield ON without triggering overcharge");
            }

            // Brief lag gap (0.15 s <= 0.24 s timeout) must NOT prematurely release TriggerHeld
            bool midLagHold = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 10.75, true, ref isEnabled, ref overcharge);
            Assert(!midLagHold && isEnabled && !overcharge && ts.TriggerHeld,
                "Short 0.15s lag spike (< 0.24s TriggerSignalTimeoutSec) must keep TriggerHeld active");

            // Release (> 0.24 s without signal) -> stays ON cleanly
            bool relFromOff = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 10.86, true, ref isEnabled, ref overcharge);
            Assert(!relFromOff && isEnabled && !overcharge && !ts.TriggerHeld,
                "Releasing press that started from OFF must keep shield ON and clear TriggerHeld");

            // 2. Quick tap (< 0.45 s) when ON -> toggles shield OFF cleanly on release
            bool tapStart = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 12.00, true, ref isEnabled, ref overcharge);
            Assert(!tapStart && isEnabled && !overcharge && ts.TriggerHeld && !ts.TriggerStartedFromOff,
                "Rising edge while ON must arm tap/hold without dropping shield prematurely");
            for (int i = 1; i <= 4; i++)
            {
                double t = 12.00 + i * 0.05; // continuous hold through 12.20 s (0.20 s < 0.45 s)
                bool tapMid = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!tapMid && isEnabled && !overcharge, "Short hold (< 0.45 s) stays ON without overcharge");
            }
            bool tapRelease = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 12.46, true, ref isEnabled, ref overcharge);
            Assert(tapRelease && !isEnabled && !overcharge && !ts.TriggerHeld,
                "Releasing quick tap (< 0.45 s) while ON must toggle shield OFF");

            // 3. Hold (>= 0.45 s) when ON -> engages Overcharge Surge until release, keeping shield ON!
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 14.00, true, ref isEnabled, ref overcharge);
            SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 14.26, true, ref isEnabled, ref overcharge);
            Assert(isEnabled && !overcharge && !ts.TriggerHeld, "Re-enabled for hold-overcharge test");

            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 15.00, true, ref isEnabled, ref overcharge);
            for (int i = 1; i <= 8; i++)
            {
                double t = 15.00 + i * 0.05; // continuous hold through 15.40 s
                bool contPre = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!contPre && isEnabled && !overcharge, "Pre-threshold continuous hold must not engage Overcharge early");
            }
            bool preThreshold = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 15.44, true, ref isEnabled, ref overcharge);
            Assert(!preThreshold && isEnabled && !overcharge, "At 0.44 s (< 0.45 s), Overcharge must not engage yet");

            bool hitThreshold = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 15.46, true, ref isEnabled, ref overcharge);
            Assert(hitThreshold && isEnabled && overcharge && ts.TriggerHoldOverchargeActive,
                "Holding >= 0.45 s while ON must engage Overcharge Surge");

            // Tick release (> 0.24 s) after holding Overcharge -> disengages Overcharge while keeping shield ON
            bool releaseOc = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 15.72, true, ref isEnabled, ref overcharge);
            Assert(releaseOc && isEnabled && !overcharge && !ts.TriggerHeld && !ts.TriggerHoldOverchargeActive,
                "Releasing after Overcharge Surge must drop Overcharge and keep turret shield ON");

            // 4. StepPeriscopeTriggerTick also engages Overcharge between signal frames & explicit "0" ends immediately
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 18.00, true, ref isEnabled, ref overcharge);
            for (int i = 1; i <= 8; i++)
            {
                double t = 18.00 + i * 0.05; // continuous hold through 18.40 s
                bool contTick = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, true, ref isEnabled, ref overcharge);
                Assert(!contTick && isEnabled && !overcharge, "Continuous hold up to 0.40 s stays below Overcharge threshold");
            }
            bool tickOc = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 18.48, true, ref isEnabled, ref overcharge);
            Assert(tickOc && isEnabled && overcharge, "Tick crossing 0.45 s while signal still fresh engages Overcharge");
            bool explicitZero = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, false, 18.50, true, ref isEnabled, ref overcharge);
            Assert(explicitZero && isEnabled && !overcharge && !ts.TriggerHeld,
                "Explicit '0' signal drops Overcharge immediately while keeping shield ON");

            // Explicit '0' on quick tap while ON turns shield OFF immediately
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 20.00, true, ref isEnabled, ref overcharge);
            bool explicitTapOff = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, false, 20.08, true, ref isEnabled, ref overcharge);
            Assert(explicitTapOff && !isEnabled && !overcharge && !ts.TriggerHeld,
                "Explicit '0' after short press while ON turns shield OFF immediately");

            // 5. Vanilla single-frame button pulse toggles cleanly ON -> OFF (timeout > 0.24 s)
            bool btnOn = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 22.00, true, ref isEnabled, ref overcharge);
            Assert(btnOn && isEnabled, "Single button pulse while OFF turns shield ON");
            SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 22.26, true, ref isEnabled, ref overcharge);
            Assert(isEnabled && !ts.TriggerHeld, "Single button pulse release timeout preserves ON");

            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 24.00, true, ref isEnabled, ref overcharge);
            bool btnOff = SubmarineShieldManager.StepPeriscopeTriggerTick(ref ts, 24.26, true, ref isEnabled, ref overcharge);
            Assert(btnOff && !isEnabled && !ts.TriggerHeld, "Second single button pulse turns shield OFF");

            // 6. supportsOvercharge=false never enables Overcharge even when held >= 0.45 s
            isEnabled = true;
            SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, 26.00, false, ref isEnabled, ref overcharge);
            for (int i = 1; i <= 12; i++)
            {
                double t = 26.00 + i * 0.05; // continuous hold through 26.60 s (0.60 s held)
                bool noOc = SubmarineShieldManager.StepPeriscopeTriggerSignal(ref ts, true, t, false, ref isEnabled, ref overcharge);
                Assert(!noOc && !overcharge, "supportsOvercharge=false must never engage Overcharge");
            }
        }

        private static void TestBreachSealLocalSwitchMountedGatingAndControllerSync()
        {
            // 1. Pure mounted-gating predicate for subshield_breachseal <Controller>
            Assert(SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: true, isMounted: true),
                "Mounted subshield_breachseal must allow 1-click local Controller pick");
            Assert(!SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: true, isMounted: false),
                "Detached/loose subshield_breachseal must disable Controller pick so [E] picks up the item");
            Assert(!SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: false, isMounted: true),
                "Non-breach-seal item must return false");
            Assert(!SubmarineShieldManager.ComputeBreachSealControllerPickable(isBreachSeal: false, isMounted: false),
                "Non-breach-seal unmounted item must return false");

            // 2. SyncBreachSealController mirrors mounted CanBePicked & enabled State on subshield_breachseal only
            var sub = CreateTestSubmarine();
            var breachItem = CreateTestItem(801, ShieldDefinitions.IdSubBreachSeal, sub);
            AttachMockHoldable(breachItem, attachable: true, attached: true);
            var breachCtrl = AttachMockController(breachItem, canBePicked: false, state: false);

            SubmarineShieldManager.SyncBreachSealController(breachItem, mounted: true, enabled: false, syncNetworkEvent: false);
            Assert(breachCtrl.CanBePicked && !breachCtrl.State,
                "Mounted OFF breach seal must set CanBePicked=true and State=false");

            SubmarineShieldManager.SyncBreachSealController(breachItem, mounted: true, enabled: true, syncNetworkEvent: false);
            Assert(breachCtrl.CanBePicked && breachCtrl.State,
                "Mounted ON breach seal must sync State=true (e.g. Water Detector / set_state circuit sync)");

            SubmarineShieldManager.SyncBreachSealController(breachItem, mounted: false, enabled: false, syncNetworkEvent: false);
            Assert(!breachCtrl.CanBePicked && !breachCtrl.State,
                "Detached breach seal must set CanBePicked=false so loose item pickup works cleanly");

            // 3. Non-breach-seal item with a Controller is never mutated by SyncBreachSealController
            var otherItem = CreateTestItem(802, ShieldDefinitions.IdSubCore360, sub);
            var otherCtrl = AttachMockController(otherItem, canBePicked: true, state: true);
            SubmarineShieldManager.SyncBreachSealController(otherItem, mounted: false, enabled: false, syncNetworkEvent: false);
            Assert(otherCtrl.CanBePicked && otherCtrl.State,
                "SyncBreachSealController must leave non-breach-seal items completely untouched");
        }

        private static void TestBreachSealCappingRoomScopingSpilloverAndTrafficLightVisuals()
        {
            Assert(ShieldDefinitions.TryGet(ShieldDefinitions.IdSubBreachSeal, out var breachDef),
                "Missing subshield_breachseal definition");

            // 1. Approved balance defaults & GlobalRules
            var rules = ShieldDefinitions.GlobalRules;
            AssertNear(rules.BreachSealRadiusPx, 300f, 0.01f, "GlobalRules.BreachSealRadiusPx = 300");
            AssertNear(rules.BreachSealFloodReduction, 0.75f, 0.001f, "GlobalRules.BreachSealFloodReduction = 0.75");
            Assert(rules.BreachSealMaxSealedBreaches == 2, "GlobalRules.BreachSealMaxSealedBreaches = 2");
            Assert(rules.BreachSealSameRoomOnly, "GlobalRules.BreachSealSameRoomOnly = true");

            AssertNear(breachDef.RadiusPx, 300f, 0.01f, "subshield_breachseal RadiusPx = 300");
            AssertNear(breachDef.FloodReduction, 0.75f, 0.001f, "subshield_breachseal FloodReduction = 0.75");
            Assert(breachDef.MaxSealedBreaches == 2, "subshield_breachseal MaxSealedBreaches = 2");
            Assert(breachDef.SameRoomOnly, "subshield_breachseal SameRoomOnly = true");

            // 2. Severity-first priority (Size * Open^2), cap=2 enforcement, same-room scoping & radius cutoff
            int[] allowedHullsRoomA = { 10, 11 }; // Hull 10 + linked/doorless Hull 11; Hull 20 is adjacent walled room
            var singleSeal = new[]
            {
                new ShieldMath.BreachSealCandidate(
                    sealIndex: 0,
                    itemId: 500,
                    submarineKey: 1,
                    subLocalPos: new Vector2(0f, 0f),
                    radiusPx: 300f,
                    maxSealedBreaches: 2,
                    sameRoomOnly: true,
                    allowedHullsStart: 0,
                    allowedHullsCount: 2)
            };

            var gapsSingle = new List<ShieldMath.BreachGapCandidate>
            {
                // Gap 0: pinhole leak in same room (Size=96, Open=0.35 -> sev=11.76) — nearest, should lose to worse leaks!
                new ShieldMath.BreachGapCandidate(0, 1, 10, new Vector2(40f, 0f), new Rectangle(40, 0, 96, 16), 96f, 0.35f),
                // Gap 1: major blowout in same room (Size=96, Open=1.0 -> sev=96.0) — MUST be sealed #1
                new ShieldMath.BreachGapCandidate(1, 1, 10, new Vector2(180f, 0f), new Rectangle(180, 0, 96, 16), 96f, 1.0f),
                // Gap 2: medium blowout in linked hull 11 (Size=96, Open=0.75 -> sev=54.0) — MUST be sealed #2
                new ShieldMath.BreachGapCandidate(2, 1, 11, new Vector2(220f, 0f), new Rectangle(220, 0, 96, 16), 96f, 0.75f),
                // Gap 3: huge blowout in adjacent closed room Hull 20 (only 80 px away!) — MUST be rejected by sameRoomOnly
                new ShieldMath.BreachGapCandidate(3, 1, 20, new Vector2(80f, 0f), new Rectangle(80, 0, 96, 16), 120f, 1.0f),
                // Gap 4: huge blowout in same room but outside 300 px radius (310 px) — MUST be rejected by radius
                new ShieldMath.BreachGapCandidate(4, 1, 10, new Vector2(310f, 0f), new Rectangle(310, 0, 96, 16), 120f, 1.0f),
            };

            Span<int> countsSingle = stackalloc int[1];
            var assignments = new List<(int GapIndex, int SealIndex)>(8);
            ShieldMath.AssignBreachSealGaps(gapsSingle, singleSeal, allowedHullsRoomA, countsSingle, assignments);

            Assert(countsSingle[0] == 2 && assignments.Count == 2,
                $"Single seal must cap at 2 breaches, got count={countsSingle[0]}, assignments={assignments.Count}");
            Assert(assignments[0].GapIndex == 1 && assignments[1].GapIndex == 2,
                $"Severity-first must seal worst eligible breaches (1 then 2), got ({assignments[0].GapIndex}, {assignments[1].GapIndex})");

            // 3. Deterministic sub-local Rect tie-breaking when severities are identical (scrambled input order -> identical result)
            var tieOrderA = new List<ShieldMath.BreachGapCandidate>
            {
                new ShieldMath.BreachGapCandidate(0, 1, 10, new Vector2(200f, 0f), new Rectangle(200, 100, 96, 16), 96f, 0.75f),
                new ShieldMath.BreachGapCandidate(1, 1, 10, new Vector2(50f, 0f),  new Rectangle(50, 100, 96, 16),  96f, 0.75f),
                new ShieldMath.BreachGapCandidate(2, 1, 10, new Vector2(120f, 0f), new Rectangle(120, 100, 96, 16), 96f, 0.75f),
            };
            var tieOrderB = new List<ShieldMath.BreachGapCandidate>
            {
                new ShieldMath.BreachGapCandidate(9, 1, 10, new Vector2(120f, 0f), new Rectangle(120, 100, 96, 16), 96f, 0.75f),
                new ShieldMath.BreachGapCandidate(8, 1, 10, new Vector2(200f, 0f), new Rectangle(200, 100, 96, 16), 96f, 0.75f),
                new ShieldMath.BreachGapCandidate(7, 1, 10, new Vector2(50f, 0f),  new Rectangle(50, 100, 96, 16),  96f, 0.75f),
            };
            var tieAssignA = new List<(int GapIndex, int SealIndex)>(4);
            var tieAssignB = new List<(int GapIndex, int SealIndex)>(4);
            ShieldMath.AssignBreachSealGaps(tieOrderA, singleSeal, allowedHullsRoomA, countsSingle, tieAssignA);
            ShieldMath.AssignBreachSealGaps(tieOrderB, singleSeal, allowedHullsRoomA, countsSingle, tieAssignB);
            Assert(tieAssignA.Count == 2 && tieAssignB.Count == 2, "Tie-break must seal exactly 2");
            Assert(tieAssignA[0].GapIndex == 1 && tieAssignA[1].GapIndex == 2, "OrderA picks Rect.X=50 then 120");
            Assert(tieAssignB[0].GapIndex == 7 && tieAssignB[1].GapIndex == 9, "OrderB picks identical Rect.X=50 then 120 regardless of GapIndex/order");

            // 4. Multi-projector spillover (2 overlapping seals in same room with 5 gaps -> 2 + 2 = 4 sealed, smallest left unsealed)
            int[] allowedTwoSeals = { 10, 10 };
            var twoSeals = new[]
            {
                new ShieldMath.BreachSealCandidate(0, itemId: 601, submarineKey: 1, new Vector2(0f, 0f),   300f, 2, true, 0, 1),
                new ShieldMath.BreachSealCandidate(1, itemId: 602, submarineKey: 1, new Vector2(120f, 0f), 300f, 2, true, 1, 1),
            };
            var fiveGaps = new List<ShieldMath.BreachGapCandidate>
            {
                // All 5 closer to Seal 0 (x=0..40), so Seal 0 takes top 2 and gaps #3 & #4 MUST spill over to Seal 1!
                new ShieldMath.BreachGapCandidate(0, 1, 10, new Vector2(10f, 0f), new Rectangle(10, 0, 96, 16), 96f, 1.00f),
                new ShieldMath.BreachGapCandidate(1, 1, 10, new Vector2(20f, 0f), new Rectangle(20, 0, 96, 16), 96f, 0.90f),
                new ShieldMath.BreachGapCandidate(2, 1, 10, new Vector2(30f, 0f), new Rectangle(30, 0, 96, 16), 96f, 0.80f),
                new ShieldMath.BreachGapCandidate(3, 1, 10, new Vector2(40f, 0f), new Rectangle(40, 0, 96, 16), 96f, 0.70f),
                new ShieldMath.BreachGapCandidate(4, 1, 10, new Vector2(50f, 0f), new Rectangle(50, 0, 96, 16), 96f, 0.30f),
            };
            Span<int> countsTwo = stackalloc int[2];
            ShieldMath.AssignBreachSealGaps(fiveGaps, twoSeals, allowedTwoSeals, countsTwo, assignments);
            Assert(countsTwo[0] == 2 && countsTwo[1] == 2 && assignments.Count == 4,
                $"Two overlapping seals must split 2+2=4 via spillover, got ({countsTwo[0]}, {countsTwo[1]}), total={assignments.Count}");
            Assert(assignments[0] == (0, 0) && assignments[1] == (1, 0) && assignments[2] == (2, 1) && assignments[3] == (3, 1),
                "Seal 0 must take top 2 breaches (0,1), Seal 1 must absorb spillover (2,3), and smallest (4) stays unsealed");

            // 5. Option A Traffic-Light visual state-color resolver (all 9 states)
            var vDetached = ShieldMath.ResolveBreachSealLightVisual(false, false, false, false, false, 1f, 0, 2);
            Assert(vDetached.Kind == ShieldMath.BreachSealVisualKind.DetachedOff && !vDetached.LightOn && !vDetached.DrawBezelRing,
                "Detached Breach-Seal must be unlit smoked glass (LightOn=false, no ring)");

            var vOff = ShieldMath.ResolveBreachSealLightVisual(true, false, true, false, false, 1f, 0, 2);
            Assert(vOff.Kind == ShieldMath.BreachSealVisualKind.MountedOff && vOff.LightOn &&
                   vOff.LightColor == new Color(215, 42, 54, 195) && vOff.RangePx == 55f && vOff.PulseFrequency == 0f && !vOff.DrawBezelRing,
                "Mounted OFF Breach-Seal must show steady dim Crimson Red pilot light (#D72A36, range 55, no pulse/ring)");

            var vStandby = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 1f, 0, 2);
            Assert(vStandby.Kind == ShieldMath.BreachSealVisualKind.ArmedStandby && vStandby.LightOn &&
                   vStandby.LightColor == new Color(40, 255, 145, 250) && vStandby.RangePx == 175f &&
                   vStandby.DrawBezelRing && !vStandby.BezelRingPulse,
                "ON Armed Standby must show vivid Emerald Green (#28FF91, range 175) + steady bezel ring");

            var vSealing = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 0.85f, 1, 2);
            Assert(vSealing.Kind == ShieldMath.BreachSealVisualKind.Sealing && vSealing.LightOn &&
                   vSealing.LightColor == new Color(96, 255, 232, 255) && vSealing.RangePx == 220f &&
                   vSealing.PulseFrequency >= 3.0f && vSealing.DrawBezelRing && vSealing.BezelRingPulse,
                "ON Sealing (1/2) must show blazing Electric Cyan-Emerald (#60FFE8, range 220) + pulsing bezel ring");

            var vSealingCap = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 0.85f, 2, 2);
            Assert(vSealingCap.Kind == ShieldMath.BreachSealVisualKind.SealingAtCap && vSealingCap.LightOn &&
                   vSealingCap.RangePx > vSealing.RangePx && vSealingCap.PulseFrequency > vSealing.PulseFrequency &&
                   vSealingCap.BezelRingAlpha > vSealing.BezelRingAlpha,
                "ON Sealing at Cap (2/2) must be brighter/faster than 1/2 sealing");

            var vLowV = ShieldMath.ResolveBreachSealLightVisual(true, true, false, false, false, 1f, 0, 2);
            Assert(vLowV.Kind == ShieldMath.BreachSealVisualKind.LowVoltage && vLowV.LightOn &&
                   vLowV.LightColor == new Color(255, 158, 44, 240) && vLowV.RangePx == 145f && vLowV.DrawBezelRing,
                "ON Low Voltage must show pulsing Warning Amber (#FF9E2C, range 145)");

            var vLowHp = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, false, 0.25f, 1, 2);
            Assert(vLowHp.Kind == ShieldMath.BreachSealVisualKind.LowHp && vLowHp.LightOn &&
                   vLowHp.LightColor == new Color(255, 158, 44, 240) && vLowHp.RangePx == 145f && vLowHp.DrawBezelRing,
                "ON Low HP (<40%) must show pulsing Warning Amber (#FF9E2C, range 145)");

            var vCollapsed = ShieldMath.ResolveBreachSealLightVisual(true, true, true, true, false, 0f, 0, 2);
            Assert(vCollapsed.Kind == ShieldMath.BreachSealVisualKind.Collapsed && vCollapsed.LightOn &&
                   vCollapsed.LightColor == new Color(255, 46, 67, 255) && vCollapsed.PulseFrequency >= 6.0f &&
                   vCollapsed.RangePx > vOff.RangePx,
                "ON Collapsed must fast-strobe Crimson Red (#FF2E43, >=6 Hz, wider range than dim OFF)");

            var vEmp = ShieldMath.ResolveBreachSealLightVisual(true, true, true, false, true, 0.5f, 0, 2);
            Assert(vEmp.Kind == ShieldMath.BreachSealVisualKind.EmpDisrupted && vEmp.LightOn &&
                   vEmp.LightColor == new Color(200, 100, 255, 255) && vEmp.PulseFrequency >= 5.5f,
                "ON EMP Disrupted must fast-strobe Electric Violet (#C864FF, >=5.5 Hz)");

#if CLIENT
            // 6. Client HUD status formatting shows Sealing (N/M)
            var hudState = new ShieldRuntimeState(null!, breachDef)
            {
                IsEnabled = true,
                HasPower = true,
                CurrentHp = breachDef.MaxHp,
                ActiveSealedBreachCount = 1
            };
            string statusOne = Client.ShieldInterfaceHud.FormatStatusLine(hudState, ShieldStatusKind.Sealing, out _);
            Assert(statusOne.Contains("(1/2)", StringComparison.Ordinal), $"Expected Sealing (1/2), got '{statusOne}'");
            hudState.ActiveSealedBreachCount = 2;
            string statusTwo = Client.ShieldInterfaceHud.FormatStatusLine(hudState, ShieldStatusKind.Sealing, out _);
            Assert(statusTwo.Contains("(2/2)", StringComparison.Ordinal), $"Expected Sealing (2/2), got '{statusTwo}'");
#endif
        }

        private static void TestExteriorMountAttachFlowTeamFilterReloadAndBlockReasons()
        {
            // 1. IsCompatibleMountTeam: same team, FriendlyNPC (outposts), and None (wrecks/beacons/test structures) allowed;
            //    opposing teams (Team2 vs Team1) rejected; null requiredTeam allows any wall.
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team1, CharacterTeamType.Team1),
                "Team1 player must be allowed to mount on Team1 submarine");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team1),
                "Team1 player must be allowed to mount on FriendlyNPC outpost hull");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.None, CharacterTeamType.Team1),
                "Team1 player must be allowed to mount on neutral/None test/beacon/wreck hull");
            Assert(!Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team2, CharacterTeamType.Team1),
                "Team1 player must be blocked from mounting on hostile Team2 submarine");
            Assert(!Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team1, CharacterTeamType.Team2),
                "Team2 player must be blocked from mounting on opposing Team1 submarine");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team2, CharacterTeamType.Team2),
                "Team2 player must be allowed to mount on Team2 submarine");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.FriendlyNPC, CharacterTeamType.Team2),
                "Team2 player must be allowed to mount on FriendlyNPC outpost hull");
            Assert(Patches.ExteriorMountPatches.IsCompatibleMountTeam(CharacterTeamType.Team2, null),
                "Null requiredTeam must match any submarine wall");

            // 2. ClassifyIsReload: SP fresh (open water & airlock-edge where PrevSubmarine != null), MP Server, and MP Client
            //    (where Drop() cleared Picker AND forceSubmarine set PrevSubmarine != null) MUST all classify as fresh attach (false).
            //    Only calls with no fresh-attach/network context AND PrevSubmarine != null classify as save/map reload (true).
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: false, hasPrevSubmarine: false),
                "SP open-water fresh attach must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: false, hasPrevSubmarine: true),
                "SP airlock-edge fresh attach (PrevSubmarine != null) must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: true, hasPrevSubmarine: false),
                "MP server fresh attach must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: true, isNetworkSync: true, hasPrevSubmarine: true),
                "MP client fresh attach (forceSubmarine set PrevSubmarine != null, Picker == null) must NOT classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: false, isNetworkSync: true, hasPrevSubmarine: true),
                "Network sync attach must NOT classify as reload even without local Holdable.Use context");
            Assert(Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: false, isNetworkSync: false, hasPrevSubmarine: true),
                "Genuine map/save reload (RefreshAttachedState -> AttachToWall with PrevSubmarine != null) MUST classify as reload");
            Assert(!Patches.ExteriorMountPatches.ClassifyIsReload(hasFreshAttachContext: false, isNetworkSync: false, hasPrevSubmarine: false),
                "Detached world item without PrevSubmarine must NOT classify as reload");

            // 3. ResolveExteriorMountBlockReason: indoor, airlock-hysteresis EVA ready, hostile-only hull, and out-of-range
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: true, hasCompatibleWallInRange: true, hasHostileWallOnly: false)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InsideSubmarine,
                "Player physically inside hull must always return InsideSubmarine even if an outer wall is nearby");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: true, hasCompatibleWallInRange: false, hasHostileWallOnly: true)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InsideSubmarine,
                "InsideSubmarine must take priority over HostileTeam");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false, hasCompatibleWallInRange: true, hasHostileWallOnly: false)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.Ready,
                "Physical EVA diver near compatible outer hull (including open-airlock gap hysteresis) must return Ready");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false, hasCompatibleWallInRange: false, hasHostileWallOnly: true)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.HostileTeam,
                "Physical EVA diver near only a hostile team hull must return HostileTeam");
            Assert(
                Patches.ExteriorMountPatches.ResolveExteriorMountBlockReason(
                    isPhysicallyInsideHull: false, hasCompatibleWallInRange: false, hasHostileWallOnly: false)
                == Patches.ExteriorMountPatches.ExteriorMountBlockReason.NoOuterHullInRange,
                "Physical EVA diver in open water with no outer hull within range must return NoOuterHullInRange");
        }

        private static void TestExteriorMountEvaluatePlacementNullInvalidAndTagGuards()
        {
            // Null item / null user / untagged item / non-reattachable item must fail closed with InvalidTarget
            var pNullBoth = Patches.ExteriorMountPatches.EvaluateExteriorMountPlacement(null, null, Vector2.Zero);
            Assert(!pNullBoth.IsReady && pNullBoth.Reason == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget,
                "Null item & null user must yield InvalidTarget");

            var sub = CreateTestSubmarine();
            var nonExteriorItem = CreateTestItem(901, ShieldDefinitions.IdSubCore360, sub);
            typeof(Item).GetField("tags", TestInstFlags)?.SetValue(nonExteriorItem, new HashSet<Identifier>());
            typeof(ItemPrefab).GetField("tags", TestInstFlags)?.SetValue(nonExteriorItem.Prefab, ImmutableHashSet<Identifier>.Empty);
            AttachMockHoldable(nonExteriorItem, attachable: true, attached: false);
            var dummyUser = (Character)RuntimeHelpers.GetUninitializedObject(typeof(Character));
            var pUntagged = Patches.ExteriorMountPatches.EvaluateExteriorMountPlacement(nonExteriorItem, dummyUser, new Vector2(100f, 100f));
            Assert(!pUntagged.IsReady && pUntagged.Reason == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget,
                "Item without aegis_exterior_mountable tag must yield InvalidTarget");

            var taggedNonReattachable = CreateTestItem(902, ShieldDefinitions.IdSubRetrofitSmall, sub);
            typeof(Item).GetField("tags", TestInstFlags)?.SetValue(
                taggedNonReattachable,
                new HashSet<Identifier> { Patches.ExteriorMountPatches.ExteriorMountableTag });
            typeof(ItemPrefab).GetField("tags", TestInstFlags)?.SetValue(taggedNonReattachable.Prefab, ImmutableHashSet<Identifier>.Empty);
            AttachMockHoldable(taggedNonReattachable, attachable: true, attached: false);
            var pNoReattach = Patches.ExteriorMountPatches.EvaluateExteriorMountPlacement(taggedNonReattachable, dummyUser, new Vector2(100f, 100f));
            Assert(!pNoReattach.IsReady && pNoReattach.Reason == Patches.ExteriorMountPatches.ExteriorMountBlockReason.InvalidTarget,
                "Exterior-tagged Holdable with Reattachable=false must yield InvalidTarget");

            // ExteriorMountPlacement.IsReady must be true iff Reason == Ready
            var readyStruct = new Patches.ExteriorMountPatches.ExteriorMountPlacement
            {
                Reason = Patches.ExteriorMountPatches.ExteriorMountBlockReason.Ready,
                FacingDeg = 90f,
                WallRotDeg = 0f,
                OutwardNormal = Vector2.UnitY
            };
            Assert(readyStruct.IsReady, "Placement with Reason=Ready must report IsReady=true");
            var blockedStruct = new Patches.ExteriorMountPatches.ExteriorMountPlacement
            {
                Reason = Patches.ExteriorMountPatches.ExteriorMountBlockReason.NoOuterHullInRange
            };
            Assert(!blockedStruct.IsReady, "Placement with Reason=NoOuterHullInRange must report IsReady=false");
        }

        private static void TestExteriorMountBodySurfaceSnapFlushOffsetsAndClamping()
        {
            const float SmallHalfH = Patches.ExteriorMountPatches.DefaultSmallPodHalfHeightPx; // 24 px
            const float LargeHalfH = Patches.ExteriorMountPatches.DefaultLargePodHalfHeightPx; // 28 px

            // 1. ComputeMountCenterOffsetPx & GetPodHalfHeightPx defaults/floors
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(SmallHalfH), 20f, 0.01f, "Small pod center offset must be 24 - 4 = 20 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(LargeHalfH), 24f, 0.01f, "Large pod center offset must be 28 - 4 = 24 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(float.NaN), 20f, 0.01f, "NaN pod half-height must fall back to Small offset 20 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(0f), 20f, 0.01f, "Zero pod half-height must fall back to Small offset 20 px");
            AssertNear(Patches.ExteriorMountPatches.ComputeMountCenterOffsetPx(10f), 8f, 0.01f, "Tiny pod center offset must clamp at 8 px floor");
            AssertNear(Patches.ExteriorMountPatches.GetPodHalfHeightPx(null), SmallHalfH, 0.01f, "Null item half-height must default to Small 24 px");

            var sub = CreateTestSubmarine();
            var smallMock = CreateTestItem(903, ShieldDefinitions.IdSubRetrofitSmall, sub);
            var largeMock = CreateTestItem(904, ShieldDefinitions.IdSubRetrofitLarge, sub);
            AssertNear(Patches.ExteriorMountPatches.GetPodHalfHeightPx(smallMock), SmallHalfH, 0.01f, "Small retrofit prefab half-height must resolve to 24 px");
            AssertNear(Patches.ExteriorMountPatches.GetPodHalfHeightPx(largeMock), LargeHalfH, 0.01f, "Large retrofit prefab half-height must resolve to 28 px");

            // 2. Dorsal shella0deg (rect Y=272..368, bodyheight=72, bodyoffset=(0,-12) -> solid body top Y=344)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-436f, 400f), new Vector2(142f, 320f), new Vector2(0f, -12f),
                Vector2.UnitX, Vector2.UnitY, 2308f, 72f, isHorizontal: true, SmallHalfH,
                out Vector2 face, out Vector2 snap);
            AssertNear(face.X, -436f, 0.01f, "Dorsal Small hullFace X");
            AssertNear(face.Y, 344f, 0.01f, "Dorsal Small hullFace Y must hit solid body top 344 (not WorldRect 368)");
            AssertNear(snap.Y, 364f, 0.01f, "Dorsal Small snap Y must seat flush at 364 (feet 340 embedded 4 px)");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-436f, 400f), new Vector2(142f, 320f), new Vector2(0f, -12f),
                Vector2.UnitX, Vector2.UnitY, 2308f, 72f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(face.Y, 344f, 0.01f, "Dorsal Large hullFace Y");
            AssertNear(snap.Y, 368f, 0.01f, "Dorsal Large snap Y must seat flush at 368 (feet 340 embedded 4 px)");

            // 3. Ventral shella0deg FlippedY=true (bodyoffset=(0,+12) -> solid body bottom Y=-336)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(100f, -400f), new Vector2(0f, -312f), new Vector2(0f, 12f),
                Vector2.UnitX, -Vector2.UnitY, 2592f, 72f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.Y, -336f, 0.01f, "Ventral FlippedY Small hullFace Y");
            AssertNear(snap.Y, -356f, 0.01f, "Ventral FlippedY Small snap Y");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(100f, -400f), new Vector2(0f, -312f), new Vector2(0f, 12f),
                Vector2.UnitX, -Vector2.UnitY, 2592f, 72f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(snap.Y, -360f, 0.01f, "Ventral FlippedY Large snap Y");

            // 4. Stern shella90deg (bodywidth=72, bodyoffset=(+12,0) -> solid body left X=-1268)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-1320f, 40f), new Vector2(-1244f, 0f), new Vector2(12f, 0f),
                Vector2.UnitY, -Vector2.UnitX, 72f, 600f, isHorizontal: false, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, -1268f, 0.01f, "Stern Small hullFace X");
            AssertNear(snap.X, -1288f, 0.01f, "Stern Small snap X");
            AssertNear(snap.Y, 40f, 0.01f, "Stern Small snap Y");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-1320f, 40f), new Vector2(-1244f, 0f), new Vector2(12f, 0f),
                Vector2.UnitY, -Vector2.UnitX, 72f, 600f, isHorizontal: false, LargeHalfH,
                out face, out snap);
            AssertNear(snap.X, -1292f, 0.01f, "Stern Large snap X");

            // 5. Bow shella90deg FlippedX=true (bodyoffset=(-12,0) -> solid body right X=+1268)
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(1320f, -25f), new Vector2(1244f, 0f), new Vector2(-12f, 0f),
                Vector2.UnitY, Vector2.UnitX, 72f, 600f, isHorizontal: false, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, 1268f, 0.01f, "Bow FlippedX Small hullFace X");
            AssertNear(snap.X, 1288f, 0.01f, "Bow FlippedX Small snap X");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(1320f, -25f), new Vector2(1244f, 0f), new Vector2(-12f, 0f),
                Vector2.UnitY, Vector2.UnitX, 72f, 600f, isHorizontal: false, LargeHalfH,
                out face, out snap);
            AssertNear(snap.X, 1292f, 0.01f, "Bow FlippedX Large snap X");

            // 6. Sloped 45° shella45deg (bodyW=180, bodyH=45, bodyoffset=(-5,-10)) — must use 22.5 body half-thickness, NOT WorldRect 108!
            float invSqrt2 = 1f / MathF.Sqrt(2f);
            Vector2 dir45 = new Vector2(invSqrt2, invSqrt2);
            Vector2 out45 = new Vector2(-invSqrt2, invSqrt2);
            Vector2 center45 = new Vector2(500f, 200f) + new Vector2(-5f, -10f);
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                center45 + out45 * 60f, new Vector2(500f, 200f), new Vector2(-5f, -10f),
                dir45, out45, 180f, 45f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(Vector2.Dot(face - center45, out45), 22.5f, 0.01f, "Sloped 45° hullFace normal distance must equal BodyHeight/2 = 22.5 px");
            AssertNear(Vector2.Dot(snap - center45, out45), 42.5f, 0.01f, "Sloped 45° Small snap normal distance must equal 22.5 + 20 = 42.5 px");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                center45 + out45 * 60f, new Vector2(500f, 200f), new Vector2(-5f, -10f),
                dir45, out45, 180f, 45f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(Vector2.Dot(snap - center45, out45), 46.5f, 0.01f, "Sloped 45° Large snap normal distance must equal 22.5 + 24 = 46.5 px");

            // 7. Zero-padding shells (sshella02 bodyH=80 & icewall bodyH=96) and wall-end clamping along dir
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(20f, 180f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 400f, 80f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.Y, 140f, 0.01f, "Zero-padding sshella02 hullFace Y");
            AssertNear(snap.Y, 160f, 0.01f, "Zero-padding sshella02 Small snap Y");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-30f, 200f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 300f, 96f, isHorizontal: true, LargeHalfH,
                out face, out snap);
            AssertNear(face.Y, 148f, 0.01f, "Zero-padding icewall hullFace Y");
            AssertNear(snap.Y, 172f, 0.01f, "Zero-padding icewall Large snap Y");

            // Clamping past +halfLen and -halfLen along dir
            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(500f, 180f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 400f, 80f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, 200f, 0.01f, "Query past +halfLen must clamp hullFace X to +200");
            AssertNear(snap.X, 200f, 0.01f, "Query past +halfLen must clamp snap X to +200");

            Patches.ExteriorMountPatches.ComputeOuterHullSnapGeometry(
                new Vector2(-500f, 180f), new Vector2(0f, 100f), Vector2.Zero,
                Vector2.UnitX, Vector2.UnitY, 400f, 80f, isHorizontal: true, SmallHalfH,
                out face, out snap);
            AssertNear(face.X, -200f, 0.01f, "Query past -halfLen must clamp hullFace X to -200");
            AssertNear(snap.X, -200f, 0.01f, "Query past -halfLen must clamp snap X to -200");
        }
    }
}

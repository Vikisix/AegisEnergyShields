using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    public enum ShieldCategory
    {
        PersonalDirectional,
        Personal360,
        DeployableDome,
        Submarine360,
        SubmarineDirectional,
        SubmarineBreachSeal,
        SubmarinePhaseEmp
    }

    /// <summary>Global gameplay multipliers loaded from <c>&lt;GlobalRules&gt;</c> in <c>Content/ShieldDefinitions.xml</c>.</summary>
    public sealed class ShieldGlobalRules
    {
        public float FulguriumHpMultiplier { get; set; } = 1.20f;
        public float FulguriumRechargeMultiplier { get; set; } = 1.15f;
        public float UnderwaterDelayBonusSeconds { get; set; } = 0.5f;
        public float UnderwaterDrainMultiplier { get; set; } = 1.25f;
        public float UnderwaterEmpMultiplier { get; set; } = 1.25f;
        public float EnergyDamageMultiplier { get; set; } = 1.5f;
        public float DefaultEmpDamageMultiplier { get; set; } = 3.5f;
        public float OverchargeAbsorptionBonus { get; set; } = 0.35f;
        public float OverchargeKnockbackBonus { get; set; } = 0.35f;
        public float OverchargeConditionDecayPerSec { get; set; } = 2.5f;
        public float SanctuaryDomeRadiusPx { get; set; } = 180f;
        public float BreachSealRadiusPx { get; set; } = 300f;
        public float BreachSealFloodReduction { get; set; } = 0.75f;
        public int BreachSealMaxSealedBreaches { get; set; } = 2;
        public bool BreachSealSameRoomOnly { get; set; } = true;
        public float UpgradeCapacityBonusPerLevel { get; set; } = 0.15f;
        public float UpgradeRechargeBonusPerLevel { get; set; } = 0.35f;
        public float UpgradeEfficiencyReductionPerLevel { get; set; } = 0.10f;
    }

    /// <summary>Audio event definition parsed from <c>&lt;Sounds&gt;</c> in <c>Content/ShieldDefinitions.xml</c>.</summary>
    public sealed class ShieldSoundDefinition
    {
        public string EventName { get; set; } = string.Empty;
        public string[] VanillaPaths { get; set; } = Array.Empty<string>();
        public string[] DlcPaths { get; set; } = Array.Empty<string>();
        public float Gain { get; set; } = 0.8f;
        public float Range { get; set; } = 800f;
        public bool Loop { get; set; }

        public string[] GetActivePaths(bool dlcActive)
        {
            if (dlcActive && DlcPaths.Length > 0)
            {
                return DlcPaths;
            }
            return VanillaPaths;
        }
    }

    /// <summary>
    /// Static data-driven definition for a personal, deployable, or submarine/outpost energy shield.
    /// Loaded from <c>Content/ShieldDefinitions.xml</c> with complete 1:1 built-in fallback defaults.
    /// </summary>
    public sealed class ShieldDefinition
    {
        public string Identifier { get; set; } = string.Empty;
        public ShieldCategory Category { get; set; } = ShieldCategory.Personal360;
        public string Slot { get; set; } = string.Empty;
        public string Mount { get; set; } = string.Empty;

        public float MaxHp { get; set; } = 150f;
        public float EnergyEffectiveHp { get; set; } = 0f;
        public float ArcWidthDegrees { get; set; } = 360f;
        public float DefaultSweepDegrees { get; set; } = 180f;
        public float RadiusPx { get; set; } = 0f;
        public float MinRadiusPx { get; set; } = 100f;
        public float MaxRadiusPx { get; set; } = 280f;
        public bool OneWayFriendlyFire { get; set; } = true;

        public float RechargeDelay { get; set; } = 6.0f;
        public float CollapseLockout { get; set; } = 10.0f;
        public float EmpLockoutDuration { get; set; } = 8.0f;
        public float RechargeRate { get; set; } = 18.0f;

        // Personal / Dome battery + wired power
        public float IdleBatteryDrainPerSec { get; set; } = 0.5f;
        public float RechargeBatteryCostPerHp { get; set; } = 0.25f;
        public float ImpactBatteryCostPerHp { get; set; } = 0f;
        public float IdlePowerConsumptionKw { get; set; } = 0f;
        public float MaxRechargePowerKw { get; set; } = 0f;
        public float ActiveBurstPowerMinKw { get; set; } = 0f;
        public float ActiveBurstPowerMaxKw { get; set; } = 0f;
        public float EfficiencyMultiplier { get; set; } = 1.0f;

        // Damage multipliers & resistances
        public float EmpMultiplier { get; set; } = 3.5f;
        public float EnergyMultiplier { get; set; } = 1.5f;
        public float EmpChargeConversionRatio { get; set; } = 0f;
        public float FrontEfficiencyMultiplier { get; set; } = 1.0f;
        public float FrontArcDegrees { get; set; } = 180f;

        // Fulgurium bonuses
        public float FulguriumHpBonus { get; set; } = 1.20f;
        public float FulguriumRechargeBonus { get; set; } = 1.15f;

        // Depth / pressure / breach-seal
        public bool BufferCrushDepth { get; set; }
        public float CrushDepthBufferMeters { get; set; } = 0f;
        public float CrushDepthBufferScale { get; set; } = 1.0f;
        public float CrushDrainPerSecAtMaxDepth { get; set; } = 0f;
        public float EmergencyPressureProtectionMeters { get; set; } = 0f;
        public bool UnderwaterSealed { get; set; }
        public float FloodReduction { get; set; } = 0f;
        public int MaxSealedBreaches { get; set; } = 0;
        public bool SameRoomOnly { get; set; } = false;

        // Personal special mechanics
        public float BashChargeCostFraction { get; set; } = 0f;
        public float PhaseDischargeRadiusPx { get; set; } = 0f;
        public float PhaseDischargeThreshold { get; set; } = 100f;
        public float PhaseChargePerAbsorbedHp { get; set; } = 0.5f;
        public float PhaseDischargeStun { get; set; } = 3.5f;
        public float PhaseDischargeImpulse { get; set; } = 140f;
        public float CreatureSlowFactor { get; set; } = 0.55f;
        public float CreaturePushForce { get; set; } = 18.0f;
        public bool AutoActivateOnAim { get; set; }
        public bool ImmobilizeWhileProjecting { get; set; }
        public bool ProtectAlliesInArc { get; set; }
        public int InterferencePriority { get; set; }

        // Submarine capabilities & deterioration
        public bool DefaultEnabled { get; set; } = true;
        public float ActiveWearPerSec { get; set; } = 0f;
        public bool SupportsSteering { get; set; }
        public bool SupportsFixedMode { get; set; }
        public bool SupportsOvercharge { get; set; }
        public bool SupportsFocusMode { get; set; }
        public float FocusArcWidthDeg { get; set; } = 30f;
        public float FocusDamageMultiplier { get; set; } = 1.0f;
        public float FocusPowerMultiplier { get; set; } = 1.0f;
        public float FocusKnockbackBonus { get; set; } = 0f;
        public float ConditionWearPer100Dmg { get; set; } = 0f;
        public float ConditionWearPerSecActive { get; set; } = 0f;

        /// <summary>
        /// Computes this shield's effective Crush-Depth Buffer in meters by scaling the configured
        /// <paramref name="settingMeters"/> by <see cref="CrushDepthBufferScale"/> (e.g. 0.60x on
        /// Base Core = +300 m, 1.00x on Heavy Core = +500 m at the default 500 m setting).
        /// Returns 0 when <see cref="BufferCrushDepth"/> is false.
        /// </summary>
        public float GetEffectiveCrushDepthBufferMeters(float settingMeters)
        {
            if (!BufferCrushDepth) { return 0f; }
            float baseMeters = float.IsFinite(settingMeters) ? Math.Max(0f, settingMeters) : 0f;
            float scale = float.IsFinite(CrushDepthBufferScale) ? Math.Clamp(CrushDepthBufferScale, 0f, 2f) : 1.0f;
            return baseMeters * scale;
        }

        // Palette
        public string ShieldColorHex { get; set; } = "#7EF2FF";
        public Color ShieldColor { get; set; } = new Color(126, 242, 255, 255);
        public Color LowColor { get; set; } = new Color(255, 158, 61, 255);
        public Color CollapseColor { get; set; } = new Color(255, 59, 78, 255);

        public bool IsPersonal =>
            Category == ShieldCategory.PersonalDirectional ||
            Category == ShieldCategory.Personal360 ||
            Category == ShieldCategory.DeployableDome;

        public bool IsSubmarine =>
            Category == ShieldCategory.Submarine360 ||
            Category == ShieldCategory.SubmarineDirectional ||
            Category == ShieldCategory.SubmarineBreachSeal ||
            Category == ShieldCategory.SubmarinePhaseEmp;
    }

    /// <summary>
    /// Snapshot of server-authoritative &amp; client mod settings registered with native Barotrauma
    /// <see cref="ISettingsService"/>.
    /// </summary>
    public sealed class ShieldModSettings
    {
        public float PersonalShieldHpScale { get; set; } = 1.0f;
        public float SubShieldHpScale { get; set; } = 1.0f;
        public float SubShieldPowerScale { get; set; } = 1.0f;
        public float EmpDamageMultiplier { get; set; } = 3.5f;
        public float OuterEnvelopePaddingPx { get; set; } = 50f;
        public float CrushDepthBufferMeters { get; set; } = 500f;
        public bool AllowDouble360Stacking { get; set; } = false;
        public bool ShowSonarOverlay { get; set; } = true;
    }

    /// <summary>
    /// Registry of all Aegis Energy Shield definitions, global rules, audio events, native Barotrauma
    /// <see cref="ISettingsService"/> configuration, Home &amp; Harbor DLC detection (reflection-safe),
    /// and damage/affliction classification helpers.
    /// </summary>
    public static class ShieldDefinitions
    {
        public const string ModDisplayName = "Aegis Energy Shields";
        public const string HomeAndHarborName = "Home & Harbor Expansion";
        public const ulong HomeAndHarborAppId = 3714450UL;

        // Native ISettingsService identifiers
        public const string SettingPersonalShieldHpScale = "PersonalShieldHpScale";
        public const string SettingSubShieldHpScale = "SubShieldHpScale";
        public const string SettingSubShieldPowerScale = "SubShieldPowerScale";
        public const string SettingEmpDamageMultiplier = "EmpDamageMultiplier";
        public const string SettingOuterEnvelopePaddingPx = "OuterEnvelopePaddingPx";
        public const string SettingCrushDepthBufferMeters = "CrushDepthBufferMeters";
        public const string SettingAllowDouble360Stacking = "AllowDouble360Stacking";
        public const string SettingShowSonarOverlay = "ShowSonarOverlay";

        // Canonical Personal Shield identifiers
        public const string IdAegisDirectional = "aegis_directional_shield";
        public const string IdHelios360 = "helios_personal_shield";
        public const string IdSanctuaryDome = "sanctuary_dome_projector";
        public const string IdVanguardHarness = "vanguard_phase_harness";
        public const string IdAegisProsthetic = "aegis_prosthetic_arm";
        public const string IdAegisCombatDivingSuit = "aegis_combat_divingsuit";
        public const string IdAegisAbyssDivingSuit = "aegis_abyss_divingsuit";

        // Cybernetic Weapon Prosthetic identifiers (intentionally outside ShieldDefinitions.Definitions)
        public const string IdAegisBladeArm = "aegis_blade_arm";
        public const string IdAegisEnergyBlade = "aegis_energy_blade";
        public const string IdAegisArcArm = "aegis_arc_arm";
        public const string IdAegisArcEmitter = "aegis_arc_emitter";

        // Canonical Submarine / Outpost Shield identifiers
        public const string IdSubCore360 = "subshield_core_360";
        public const string IdSubEmitterSmall = "subshield_emitter_small";
        public const string IdSubEmitterLarge = "subshield_emitter_large";
        public const string IdSubRetrofitSmall = "subshield_retrofit_small";
        public const string IdSubRetrofitLarge = "subshield_retrofit_large";
        public const string IdSubBreachSeal = "subshield_breachseal";
        public const string IdSubPhaseEmp = "subshield_phase_emp";
        public const string IdSubCapacitor = "subshield_capacitor";
        public const string IdSubCapacitorLoader = "subshield_capacitor_loader";
        public const string IdSubConsole = "subshield_console";

        // Affliction identifiers
        public const string AfflictionShieldActive = "energyshield_active";
        public const string AfflictionShieldEmpDisrupted = "energyshield_emp_disrupted";
        public const string AfflictionAnchored = "energyshield_anchored";

        // Upgrade & Shipyard Swap identifiers
        public const string UpgradeIdCapacity = "aegis_shield_capacity";
        public const string UpgradeIdRecharge = "aegis_shield_recharge";
        public const string UpgradeIdEfficiency = "aegis_shield_efficiency";
        public const string UpgradeIdReboot = "aegis_shield_reboot";
        public const string UpgradeIdHardening = "aegis_shield_hardening";
        public const string UpgradeIdCapacitorOverhaul = "aegis_capacitor_overhaul";

        // Backwards-compatible aliases for original 3 upgrade constants
        public const string UpgradeCapacity = UpgradeIdCapacity;
        public const string UpgradeRecharge = UpgradeIdRecharge;
        public const string UpgradeEfficiency = UpgradeIdEfficiency;

        // Outpost Shipyard SwappableItem swapidentifier values
        public const string SwapIdShieldCore = "shieldcore";
        public const string SwapIdShieldRetrofit = "shieldretrofit";

        private static readonly Dictionary<string, ShieldDefinition> Definitions =
            new Dictionary<string, ShieldDefinition>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, ShieldSoundDefinition> SoundDefs =
            new Dictionary<string, ShieldSoundDefinition>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> BypassedAfflictionIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "oxygenlow",
                "pressure",
                "radiationsickness",
                "jovianradiation",
                "hawkingradiation",
                "radiation",
                "poison",
                "morbusinepoisoning",
                "cyanidepoisoning",
                "sufforinpoisoning",
                "deliriuminepoisoning",
                "huskinfection",
                "bloodloss",
                "organdamage",
                "nausea",
                "psychosis",
                "drunk",
                "opiateaddiction",
                "opiatewithdrawal",
                "opiateoverdose",
                "chemaddiction",
                "chemwithdrawal",
                "paralysis",
                "hallucinating",
                "energyshield_active",
                "energyshield_emp_disrupted",
                "energyshield_anchored"
            };

        private static readonly HashSet<string> BypassedAfflictionTypes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "poison",
                "alieninfection",
                "paralysis",
                "psychosis",
                "hallucinating",
                "nausea",
                "drunk",
                "addiction",
                "withdrawal",
                "talentbuff",
                "buff",
                "haste",
                "strengthbuff",
                "resistance",
                "geneticmaterialbuff"
            };

        private static readonly HashSet<string> EmpAfflictionIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "emp"
            };

        private static readonly HashSet<string> EnergyAfflictionIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "burn",
                "electricshock",
                "electricalburn"
            };

        private static readonly HashSet<string> EnergyWeaponTagSet =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "energyweapon",
                "pulselaser",
                "laser",
                "stunbaton",
                "electrical"
            };

        private static bool _loaded;
        private static bool? _cachedDlcActive;

        // Cached references to native Barotrauma ISettingsService settings (cleared on Reset)
        private static ISettingsService? _settingsService;
        private static FloatSetting? _settingPersonalHpScale;
        private static FloatSetting? _settingSubHpScale;
        private static FloatSetting? _settingSubPowerScale;
        private static FloatSetting? _settingEmpMultiplier;
        private static IntSetting? _settingOuterPaddingPx;
        private static IntSetting? _settingCrushDepthBuffer;
        private static BooleanSetting? _settingAllowDouble360;
        private static BooleanSetting? _settingShowSonarOverlay;

        private static readonly ShieldModSettings DefaultSettingsSnapshot = new ShieldModSettings();

        public static ShieldGlobalRules GlobalRules { get; private set; } = new ShieldGlobalRules();
        public static ShieldModSettings Settings { get; private set; } = new ShieldModSettings();

        public static IReadOnlyDictionary<string, ShieldDefinition> AllDefinitions
        {
            get
            {
                EnsureLoaded();
                return Definitions;
            }
        }

        public static IReadOnlyDictionary<string, ShieldDefinition> All => AllDefinitions;

        public static IReadOnlyDictionary<string, ShieldSoundDefinition> Sounds
        {
            get
            {
                EnsureLoaded();
                return SoundDefs;
            }
        }

        public static void EnsureLoaded()
        {
            if (!_loaded)
            {
                Load();
            }
        }

        public static void Load(ContentPackage? modPackage = null)
        {
            Definitions.Clear();
            SoundDefs.Clear();
            GlobalRules = new ShieldGlobalRules();
            _cachedDlcActive = null;

            RegisterBuiltInDefaults();
            RegisterBuiltInSounds();

            string? modDir = ResolveModDirectory(modPackage);
            if (!string.IsNullOrEmpty(modDir))
            {
                string xmlPath = Path.Combine(modDir, "Content", "ShieldDefinitions.xml");
                if (File.Exists(xmlPath))
                {
                    TryMergeFromXml(xmlPath);
                }
            }

            RefreshSettings(modPackage);
            _loaded = true;
        }

        /// <summary>
        /// Constructs the 8 native Barotrauma <see cref="ISetting"/> instances for Aegis Energy Shields
        /// with explicit UI visibility (<c>ShowInUI = true</c>), slider mode on floats (<c>UseSlider = true</c>),
        /// localized labels/tooltips, and dedicated-server admin edit permissions (<c>ManageSettings</c>).
        /// </summary>
        public static IReadOnlyList<ISetting> CreateNativeSettings()
        {
            var personalHp = new FloatSetting(
                new Identifier(SettingPersonalShieldHpScale),
                1.0f,
                GetLocalizedOrFallback("aegis.setting.personalshieldhpscale.name", "Personal Shield HP Scale"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.personalshieldhpscale.tooltip", "Multiplier applied to all personal energy shield and Sanctuary Dome HP pools."),
                Range = new Vector2(0.25f, 3.0f),
                StepValue = 0.05f,
                UseSlider = true,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal,
                LabelFunc = FormatMultiplier
            };

            var subHp = new FloatSetting(
                new Identifier(SettingSubShieldHpScale),
                1.0f,
                GetLocalizedOrFallback("aegis.setting.subshieldhpscale.name", "Submarine Shield HP Scale"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.subshieldhpscale.tooltip", "Multiplier applied to all submarine and outpost hull shield HP pools."),
                Range = new Vector2(0.25f, 3.0f),
                StepValue = 0.05f,
                UseSlider = true,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal,
                LabelFunc = FormatMultiplier
            };

            var subPower = new FloatSetting(
                new Identifier(SettingSubShieldPowerScale),
                1.0f,
                GetLocalizedOrFallback("aegis.setting.subshieldpowerscale.name", "Submarine Shield Power Scale"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.subshieldpowerscale.tooltip", "Multiplier applied to submarine shield idle and recharge electrical kW draw."),
                Range = new Vector2(0.25f, 3.0f),
                StepValue = 0.05f,
                UseSlider = true,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal,
                LabelFunc = FormatMultiplier
            };

            var empMult = new FloatSetting(
                new Identifier(SettingEmpDamageMultiplier),
                3.5f,
                GetLocalizedOrFallback("aegis.setting.empdamagemultiplier.name", "EMP Damage Multiplier"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.empdamagemultiplier.tooltip", "Global multiplier applied to EMP damage dealt to standard energy shields."),
                Range = new Vector2(1.0f, 8.0f),
                StepValue = 0.25f,
                UseSlider = true,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal,
                LabelFunc = FormatMultiplier
            };

            var outerPadding = new IntSetting(
                new Identifier(SettingOuterEnvelopePaddingPx),
                50,
                GetLocalizedOrFallback("aegis.setting.outerenvelopepaddingpx.name", "Outer Envelope Padding (px)"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.outerenvelopepaddingpx.tooltip", "Distance in pixels that the conformal submarine shield envelope extends beyond the outer hull."),
                Range = new Point(20, 200),
                StepValue = 10,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal
            };

            var crushBuffer = new IntSetting(
                new Identifier(SettingCrushDepthBufferMeters),
                500,
                GetLocalizedOrFallback("aegis.setting.crushdepthbuffermeters.name", "Crush Depth Buffer (m)"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.crushdepthbuffermeters.tooltip", "Base emergency depth buffer in meters in 360 mode (0.60x on Base Core, 1.00x on Heavy Core)."),
                Range = new Point(0, 1500),
                StepValue = 50,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal
            };

            var allowDouble360 = new BooleanSetting(
                new Identifier(SettingAllowDouble360Stacking),
                false,
                GetLocalizedOrFallback("aegis.setting.allowdouble360stacking.name", "Allow Double-360 Shield Stacking"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.allowdouble360stacking.tooltip", "If enabled, wearing both a Helios-360 Belt and a Vanguard Phase Harness will allow both 360-degree personal shields to operate simultaneously."),
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal
            };

            var showSonar = new BooleanSetting(
                new Identifier(SettingShowSonarOverlay),
                true,
                GetLocalizedOrFallback("aegis.setting.showsonaroverlay.name", "Show Shield Sonar Overlay"))
            {
                ToolTip = GetLocalizedOrFallback("aegis.setting.showsonaroverlay.tooltip", "Draws live submarine shield arcs and charge health on navigation sonar monitors."),
                ShowInUI = true,
                SyncMode = SettingSyncMode.ClientPermissiveDesync
            };

            return new ISetting[]
            {
                personalHp,
                subHp,
                subPower,
                empMult,
                outerPadding,
                crushBuffer,
                allowDouble360,
                showSonar
            };
        }

        /// <summary>
        /// Registers all 8 Aegis Energy Shields settings with Barotrauma's native <see cref="ISettingsService"/>.
        /// Must be called from <see cref="IBarotraumaPlugin.Init"/> so <c>PluginInfoFile.FinalizeLoad()</c>
        /// populates persisted values automatically.
        /// </summary>
        public static void RegisterNativeSettings(ISettingsService? settingsService)
        {
            _settingsService = settingsService;
            IReadOnlyList<ISetting> created = CreateNativeSettings();

            _settingPersonalHpScale = created[0] as FloatSetting;
            _settingSubHpScale = created[1] as FloatSetting;
            _settingSubPowerScale = created[2] as FloatSetting;
            _settingEmpMultiplier = created[3] as FloatSetting;
            _settingOuterPaddingPx = created[4] as IntSetting;
            _settingCrushDepthBuffer = created[5] as IntSetting;
            _settingAllowDouble360 = created[6] as BooleanSetting;
            _settingShowSonarOverlay = created[7] as BooleanSetting;

            if (settingsService != null)
            {
                for (int i = 0; i < created.Count; i++)
                {
                    try
                    {
                        settingsService.RegisterSetting(created[i]);
                    }
                    catch (Exception ex)
                    {
                        AegisShieldsMod.LogWarning($"Could not register native setting '{created[i].Identifier}': {ex.Message}");
                    }
                }
            }

            RefreshSettings();
        }

        public static void RefreshSettings(ContentPackage? modPackage = null)
        {
            var defaults = DefaultSettingsSnapshot;

            float personalHp = ReadNativeFloat(_settingPersonalHpScale, SettingPersonalShieldHpScale, defaults.PersonalShieldHpScale);
            float subHp = ReadNativeFloat(_settingSubHpScale, SettingSubShieldHpScale, defaults.SubShieldHpScale);
            float subPower = ReadNativeFloat(_settingSubPowerScale, SettingSubShieldPowerScale, defaults.SubShieldPowerScale);
            float empMult = ReadNativeFloat(_settingEmpMultiplier, SettingEmpDamageMultiplier, defaults.EmpDamageMultiplier);
            int outerPadding = ReadNativeInt(_settingOuterPaddingPx, SettingOuterEnvelopePaddingPx, (int)defaults.OuterEnvelopePaddingPx);
            int crushBuffer = ReadNativeInt(_settingCrushDepthBuffer, SettingCrushDepthBufferMeters, (int)defaults.CrushDepthBufferMeters);
            bool allowDouble360 = ReadNativeBool(_settingAllowDouble360, SettingAllowDouble360Stacking, defaults.AllowDouble360Stacking);
            bool showSonar = ReadNativeBool(_settingShowSonarOverlay, SettingShowSonarOverlay, defaults.ShowSonarOverlay);

            var target = Settings ?? (Settings = new ShieldModSettings());
            target.PersonalShieldHpScale = SanitizeFloat(personalHp, 1.0f, 0.25f, 3.0f);
            target.SubShieldHpScale = SanitizeFloat(subHp, 1.0f, 0.25f, 3.0f);
            target.SubShieldPowerScale = SanitizeFloat(subPower, 1.0f, 0.25f, 3.0f);
            target.EmpDamageMultiplier = SanitizeFloat(empMult, 3.5f, 1.0f, 8.0f);
            target.OuterEnvelopePaddingPx = Math.Clamp(outerPadding, 20, 200);
            target.CrushDepthBufferMeters = Math.Clamp(crushBuffer, 0, 1500);
            target.AllowDouble360Stacking = allowDouble360;
            target.ShowSonarOverlay = showSonar;
        }

        internal static ShieldModSettings BuildSanitizedSettings(
            float personalHpScale,
            float subHpScale,
            float subPowerScale,
            float empMultiplier,
            int outerPaddingPx,
            int crushDepthBufferMeters,
            bool allowDouble360,
            bool showSonarOverlay)
        {
            return new ShieldModSettings
            {
                PersonalShieldHpScale = SanitizeFloat(personalHpScale, 1.0f, 0.25f, 3.0f),
                SubShieldHpScale = SanitizeFloat(subHpScale, 1.0f, 0.25f, 3.0f),
                SubShieldPowerScale = SanitizeFloat(subPowerScale, 1.0f, 0.25f, 3.0f),
                EmpDamageMultiplier = SanitizeFloat(empMultiplier, 3.5f, 1.0f, 8.0f),
                OuterEnvelopePaddingPx = Math.Clamp(outerPaddingPx, 20, 200),
                CrushDepthBufferMeters = Math.Clamp(crushDepthBufferMeters, 0, 1500),
                AllowDouble360Stacking = allowDouble360,
                ShowSonarOverlay = showSonarOverlay
            };
        }

        public static bool TryGet(string? identifier, out ShieldDefinition def)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(identifier))
            {
                def = null!;
                return false;
            }
            return Definitions.TryGetValue(identifier, out def!);
        }

        public static bool TryGet(Item? item, out ShieldDefinition def)
        {
            if (item == null || item.Prefab == null)
            {
                def = null!;
                return false;
            }
            return TryGet(item.Prefab.Identifier.Value, out def);
        }

        public static bool TryGetSound(string eventName, out ShieldSoundDefinition sound)
        {
            EnsureLoaded();
            if (string.IsNullOrEmpty(eventName))
            {
                sound = null!;
                return false;
            }
            return SoundDefs.TryGetValue(eventName, out sound!);
        }

        /// <summary>
        /// Checks whether a <see cref="ContentPackage"/> is the Home &amp; Harbor Expansion DLC
        /// without referencing platform-specific <c>Facepunch.Steamworks.*</c> assemblies.
        /// </summary>
        public static bool IsHomeAndHarborPackage(ContentPackage? package)
        {
            if (package == null) { return false; }
            if (package.NameMatches(HomeAndHarborName)) { return true; }
            if (package.Dir != null &&
                package.Dir.IndexOf("HomeAndHarbor", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            try
            {
                object? appId = package.GetType().GetProperty("SteamDlcAppId")?.GetValue(package);
                string appIdText = appId?.ToString() ?? string.Empty;
                if (appIdText.Contains("3714450", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Checks whether Home &amp; Harbor Expansion is active using <see cref="ContentPackageManager.EnabledPackages"/>
        /// and <see cref="IContentPackageRetrievalService"/> with ZERO static references to HomeAndHarbor
        /// or platform-specific Steamworks assemblies.
        /// </summary>
        public static bool IsHomeAndHarborActive()
        {
            if (_cachedDlcActive.HasValue)
            {
                return _cachedDlcActive.Value;
            }

            try
            {
                if (AegisServices.ContentPackages != null &&
                    AegisServices.ContentPackages.IsDependencyPresent(new Identifier("homeandharbor")))
                {
                    _cachedDlcActive = true;
                    return true;
                }
            }
            catch { }

            try
            {
                var packages = ContentPackageManager.EnabledPackages.All;
                if (packages != null)
                {
                    foreach (var p in packages)
                    {
                        if (IsHomeAndHarborPackage(p))
                        {
                            _cachedDlcActive = true;
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // Safe fallback during early load
            }

            _cachedDlcActive = false;
            return false;
        }

        public static void InvalidateDlcCache()
        {
            _cachedDlcActive = null;
        }

        internal static void Reset()
        {
            Definitions.Clear();
            SoundDefs.Clear();
            GlobalRules = new ShieldGlobalRules();
            Settings = new ShieldModSettings();
            _cachedDlcActive = null;
            _loaded = false;

            _settingsService = null;
            _settingPersonalHpScale = null;
            _settingSubHpScale = null;
            _settingSubPowerScale = null;
            _settingEmpMultiplier = null;
            _settingOuterPaddingPx = null;
            _settingCrushDepthBuffer = null;
            _settingAllowDouble360 = null;
            _settingShowSonarOverlay = null;
        }

        public static bool IsBypassedAffliction(string? identifier, string? afflictionType = null, bool isBuff = false)
        {
            if (isBuff) { return true; }
            if (!string.IsNullOrEmpty(identifier) && BypassedAfflictionIds.Contains(identifier))
            {
                return true;
            }
            if (!string.IsNullOrEmpty(afflictionType) && BypassedAfflictionTypes.Contains(afflictionType))
            {
                return true;
            }
            return false;
        }

        public static bool IsEmpAffliction(string? identifier, string? afflictionType = null)
        {
            if (!string.IsNullOrEmpty(identifier) && EmpAfflictionIds.Contains(identifier)) { return true; }
            if (!string.IsNullOrEmpty(afflictionType) && string.Equals(afflictionType, "emp", StringComparison.OrdinalIgnoreCase)) { return true; }
            return false;
        }

        public static bool IsEnergyAffliction(string? identifier, string? afflictionType = null)
        {
            if (!string.IsNullOrEmpty(identifier) && EnergyAfflictionIds.Contains(identifier)) { return true; }
            if (!string.IsNullOrEmpty(afflictionType) && string.Equals(afflictionType, "burn", StringComparison.OrdinalIgnoreCase)) { return true; }
            return false;
        }

        public static bool IsEnergyWeaponItem(Item? item)
        {
            if (item == null) { return false; }
            string id = item.Prefab?.Identifier.Value ?? string.Empty;
            if (id.IndexOf("laser", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.IndexOf("thales", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.IndexOf("stunbaton", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.IndexOf("emp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.IndexOf("plasma", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            foreach (string tag in EnergyWeaponTagSet)
            {
                if (item.HasTag(new Identifier(tag))) { return true; }
            }
            return false;
        }

        /// <summary>
        /// Bug 2C guard: returns true strictly for base <see cref="Barotrauma.Items.Components.Powered"/>
        /// and false for subclasses such as <c>LightComponent</c> or <c>PowerContainer</c> so Harmony
        /// power-consumption hooks never double-charge the electrical grid.
        /// </summary>
        public static bool IsPrimaryPoweredComponent(Type? componentType)
        {
            return componentType == typeof(Barotrauma.Items.Components.Powered);
        }

        /// <summary>
        /// Bug 1B guard: returns true for all submarine/outpost shield generators, emitters, and
        /// the bridge shield console so vanilla <c>CustomInterface.ReceiveSignal</c> does not lock out
        /// their management UI when <c>set_state</c>/<c>toggle</c> signals are wired.
        /// Returns false for unrelated items and personal shields.
        /// </summary>
        public static bool ShouldSuppressCustomInterfaceSignal(string? itemIdentifier)
        {
            if (string.IsNullOrWhiteSpace(itemIdentifier)) { return false; }
            if (itemIdentifier.Equals(IdSubConsole, StringComparison.OrdinalIgnoreCase)) { return true; }
            return TryGet(itemIdentifier, out var def) && def.IsSubmarine;
        }

        public static float GetEffectiveMaxHp(
            ShieldDefinition def,
            bool hasFulguriumCell = false,
            int capacityUpgradeLevel = 0,
            int itemQuality = 0)
        {
            float baseScale = def.IsPersonal ? Settings.PersonalShieldHpScale : Settings.SubShieldHpScale;
            float hp = def.MaxHp * baseScale;
            if (hasFulguriumCell && GlobalRules.FulguriumHpMultiplier > 1.0f)
            {
                hp *= GlobalRules.FulguriumHpMultiplier;
            }
            if (capacityUpgradeLevel > 0)
            {
                hp *= 1f + (GlobalRules.UpgradeCapacityBonusPerLevel * capacityUpgradeLevel);
            }
            if (itemQuality > 0)
            {
                hp *= ShieldMath.QualityMultiplier(itemQuality);
            }
            return Math.Max(10f, hp);
        }

        public static float GetEffectiveEmpMultiplier(ShieldDefinition def)
        {
            // Preserve EMP-hardened shields (e.g. Phase-Null EmpMultiplier < 1.0) proportionally to settings
            float ratio = GlobalRules.DefaultEmpDamageMultiplier > 0.01f
                ? Settings.EmpDamageMultiplier / GlobalRules.DefaultEmpDamageMultiplier
                : 1.0f;
            return Math.Max(0.1f, def.EmpMultiplier * ratio);
        }

        public static Color ParseHexColor(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) { return fallback; }
            string s = hex.Trim().TrimStart('#');
            try
            {
                if (s.Length == 6)
                {
                    byte r = byte.Parse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    byte g = byte.Parse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    byte b = byte.Parse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    return new Color(r, g, b, (byte)255);
                }
                if (s.Length == 8)
                {
                    byte r = byte.Parse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    byte g = byte.Parse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    byte b = byte.Parse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    byte a = byte.Parse(s.Substring(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    return new Color(r, g, b, a);
                }
            }
            catch { }
            return fallback;
        }

        public static ContentPackage? FindOwnContentPackage()
        {
            if (AegisShieldsMod.OwnPackage != null)
            {
                return AegisShieldsMod.OwnPackage;
            }

            try
            {
                var fromService = AegisServices.ContentPackages?.ContentPackage ?? AegisServices.Settings?.ContentPackage;
                if (fromService != null)
                {
                    return fromService;
                }
            }
            catch { }

            try
            {
                var packages = ContentPackageManager.EnabledPackages.All;
                if (packages != null)
                {
                    foreach (var p in packages)
                    {
                        if (p == null) { continue; }
                        if (p.NameMatches(ModDisplayName) ||
                            (p.Dir != null && p.Dir.IndexOf("AegisEnergyShields", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            return p;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private static string? ResolveModDirectory(ContentPackage? modPackage)
        {
            var pkg = modPackage ?? FindOwnContentPackage();
            if (pkg != null && !string.IsNullOrEmpty(pkg.Dir))
            {
                return pkg.Dir;
            }
            return null;
        }

        private static bool AllowServerAdminOrLocal(ISetting _, Barotrauma.Networking.Client? client)
        {
            return client == null || client.HasPermission(ClientPermissions.ManageSettings);
        }

        private static string FormatMultiplier(float value)
        {
            return float.IsFinite(value) ? $"{value:0.00}x" : "1.00x";
        }

        private static LocalizedString GetLocalizedOrFallback(string tag, string englishFallback)
        {
            try
            {
                LocalizedString localized = TextManager.Get(tag);
                if (localized != null)
                {
                    return localized;
                }
            }
            catch
            {
                // Headless runner fallback when TextManager tables are not initialized
            }
            return new RawLString(englishFallback);
        }

        private static float SanitizeFloat(float value, float fallback, float min, float max)
        {
            return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        }

        private static float ReadNativeFloat(FloatSetting? cached, string identifier, float fallback)
        {
            try
            {
                FloatSetting? setting = cached ?? _settingsService?.RetrieveSetting<FloatSetting>(new Identifier(identifier));
                if (setting != null)
                {
                    return setting.Value;
                }
            }
            catch { }
            return fallback;
        }

        private static int ReadNativeInt(IntSetting? cached, string identifier, int fallback)
        {
            try
            {
                IntSetting? setting = cached ?? _settingsService?.RetrieveSetting<IntSetting>(new Identifier(identifier));
                if (setting != null)
                {
                    return setting.Value;
                }
            }
            catch { }
            return fallback;
        }

        private static bool ReadNativeBool(BooleanSetting? cached, string identifier, bool fallback)
        {
            try
            {
                BooleanSetting? setting = cached ?? _settingsService?.RetrieveSetting<BooleanSetting>(new Identifier(identifier));
                if (setting != null)
                {
                    return setting.Value;
                }
            }
            catch { }
            return fallback;
        }

        private static void RegisterBuiltInDefaults()
        {
            // ---- PERSONAL SHIELDS (7) ----
            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisDirectional,
                Category = ShieldCategory.PersonalDirectional,
                Slot = "LeftHand",
                MaxHp = 120f,
                ArcWidthDegrees = 140f,
                RechargeDelay = 4.0f,
                CollapseLockout = 7.0f,
                EmpLockoutDuration = 6.0f,
                RechargeRate = 20f,
                IdleBatteryDrainPerSec = 1.00f,
                RechargeBatteryCostPerHp = 0.25f,
                ImpactBatteryCostPerHp = 0.05f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                BashChargeCostFraction = 0.15f,
                AutoActivateOnAim = true,
                InterferencePriority = 0,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdHelios360,
                Category = ShieldCategory.Personal360,
                Slot = "Bag",
                MaxHp = 150f,
                ArcWidthDegrees = 360f,
                RechargeDelay = 6.0f,
                CollapseLockout = 10.0f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 18f,
                IdleBatteryDrainPerSec = 1.00f,
                RechargeBatteryCostPerHp = 0.25f,
                ImpactBatteryCostPerHp = 0.05f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                InterferencePriority = 1,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSanctuaryDome,
                Category = ShieldCategory.DeployableDome,
                Slot = "Deployable",
                DefaultEnabled = false,
                MaxHp = 450f,
                ArcWidthDegrees = 360f,
                RadiusPx = 180f,
                MinRadiusPx = 100f,
                MaxRadiusPx = 280f,
                OneWayFriendlyFire = true,
                RechargeDelay = 8.0f,
                CollapseLockout = 12.0f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 30f,
                IdleBatteryDrainPerSec = 1.40f,
                RechargeBatteryCostPerHp = 0.20f,
                ImpactBatteryCostPerHp = 0.04f,
                IdlePowerConsumptionKw = 60f,
                MaxRechargePowerKw = 180f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                CreatureSlowFactor = 0.55f,
                CreaturePushForce = 18.0f,
                InterferencePriority = 0,
                ShieldColorHex = "#4FE0B0",
                ShieldColor = new Color(79, 224, 176, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdVanguardHarness,
                Category = ShieldCategory.Personal360,
                Slot = "OuterClothes",
                MaxHp = 260f,
                ArcWidthDegrees = 360f,
                FrontArcDegrees = 180f,
                FrontEfficiencyMultiplier = 0.70f,
                RechargeDelay = 5.5f,
                CollapseLockout = 10.0f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 24f,
                IdleBatteryDrainPerSec = 1.40f,
                RechargeBatteryCostPerHp = 0.25f,
                ImpactBatteryCostPerHp = 0.05f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                EmergencyPressureProtectionMeters = 4000f,
                PhaseDischargeThreshold = 100f,
                PhaseChargePerAbsorbedHp = 0.5f,
                PhaseDischargeRadiusPx = 220f,
                PhaseDischargeStun = 3.5f,
                PhaseDischargeImpulse = 140f,
                InterferencePriority = 2,
                ShieldColorHex = "#FFA5FF",
                ShieldColor = new Color(255, 165, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisProsthetic,
                Category = ShieldCategory.PersonalDirectional,
                Slot = "LeftHandProsthetic,RightHandProsthetic",
                MaxHp = 260f,
                ArcWidthDegrees = 170f,
                RadiusPx = 145f,
                OneWayFriendlyFire = true,
                ImmobilizeWhileProjecting = true,
                ProtectAlliesInArc = true,
                RechargeDelay = 5.0f,
                CollapseLockout = 8.5f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 22f,
                IdleBatteryDrainPerSec = 1.10f,
                RechargeBatteryCostPerHp = 0.20f,
                ImpactBatteryCostPerHp = 0.04f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                AutoActivateOnAim = true,
                InterferencePriority = 0,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisCombatDivingSuit,
                Category = ShieldCategory.Personal360,
                Slot = "OuterClothes",
                MaxHp = 170f,
                ArcWidthDegrees = 360f,
                RechargeDelay = 5.0f,
                CollapseLockout = 9.0f,
                EmpLockoutDuration = 7.5f,
                RechargeRate = 20.0f,
                IdleBatteryDrainPerSec = 0.95f,
                RechargeBatteryCostPerHp = 0.22f,
                ImpactBatteryCostPerHp = 0.04f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                EmergencyPressureProtectionMeters = 6000f,
                UnderwaterSealed = true,
                InterferencePriority = 2,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255),
                LowColor = new Color(255, 158, 61, 255),
                CollapseColor = new Color(255, 59, 78, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisAbyssDivingSuit,
                Category = ShieldCategory.Personal360,
                Slot = "OuterClothes",
                MaxHp = 280f,
                ArcWidthDegrees = 360f,
                FrontArcDegrees = 180f,
                FrontEfficiencyMultiplier = 0.75f,
                RechargeDelay = 4.5f,
                CollapseLockout = 8.5f,
                EmpLockoutDuration = 6.0f,
                RechargeRate = 26.0f,
                IdleBatteryDrainPerSec = 1.25f,
                RechargeBatteryCostPerHp = 0.20f,
                ImpactBatteryCostPerHp = 0.04f,
                EmpMultiplier = 2.0f,
                EnergyMultiplier = 1.5f,
                EmergencyPressureProtectionMeters = 10000f,
                UnderwaterSealed = true,
                InterferencePriority = 2,
                ShieldColorHex = "#FFA5FF",
                ShieldColor = new Color(255, 165, 255, 255),
                LowColor = new Color(255, 158, 61, 255),
                CollapseColor = new Color(255, 59, 78, 255)
            });

            // ---- SUBMARINE / OUTPOST SHIELDS (7) ----
            // Base 360° Shield Core (Tier 2: lower power draw, balanced hull protection)
            AddDef(new ShieldDefinition
            {
                Identifier = IdSubCore360,
                Category = ShieldCategory.Submarine360,
                Mount = "Interior",
                DefaultEnabled = false,
                ActiveWearPerSec = 0.10f,
                MaxHp = 900f,
                ArcWidthDegrees = 360f,
                RechargeDelay = 5.0f,
                CollapseLockout = 12.0f,
                EmpLockoutDuration = 10.0f,
                RechargeRate = 20f,
                IdlePowerConsumptionKw = 1200f,
                MaxRechargePowerKw = 1600f,
                EfficiencyMultiplier = 1.0f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                BufferCrushDepth = true,
                CrushDepthBufferMeters = 300f,
                CrushDepthBufferScale = 0.60f,
                CrushDrainPerSecAtMaxDepth = 75f,
                SupportsOvercharge = true,
                SupportsFocusMode = true,
                FocusArcWidthDeg = 30f,
                FocusDamageMultiplier = 0.35f,
                FocusPowerMultiplier = 0.65f,
                FocusKnockbackBonus = 0.50f,
                ConditionWearPer100Dmg = 0.6f,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubEmitterSmall,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "HardpointSmall",
                DefaultEnabled = false,
                ActiveWearPerSec = 0.0f,
                MaxHp = 1000f,
                RadiusPx = 360f,
                ArcWidthDegrees = 90f,
                DefaultSweepDegrees = 180f,
                RechargeDelay = 3.5f,
                CollapseLockout = 8.0f,
                EmpLockoutDuration = 7.0f,
                RechargeRate = 30f,
                IdlePowerConsumptionKw = 450f,
                MaxRechargePowerKw = 1100f,
                EfficiencyMultiplier = 2.5f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = true,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.5f,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubEmitterLarge,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "HardpointLarge",
                DefaultEnabled = false,
                ActiveWearPerSec = 0.0f,
                MaxHp = 2000f,
                RadiusPx = 500f,
                ArcWidthDegrees = 105f,
                DefaultSweepDegrees = 180f,
                RechargeDelay = 4.0f,
                CollapseLockout = 9.0f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 55f,
                IdlePowerConsumptionKw = 750f,
                MaxRechargePowerKw = 1800f,
                EfficiencyMultiplier = 2.5f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = true,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.45f,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubRetrofitSmall,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "ExteriorRetrofit",
                DefaultEnabled = true,
                ActiveWearPerSec = 0.0f,
                MaxHp = 850f,
                RadiusPx = 300f,
                ArcWidthDegrees = 110f,
                DefaultSweepDegrees = 110f,
                RechargeDelay = 4.0f,
                CollapseLockout = 8.5f,
                EmpLockoutDuration = 7.5f,
                RechargeRate = 25f,
                IdlePowerConsumptionKw = 500f,
                MaxRechargePowerKw = 1200f,
                EfficiencyMultiplier = 2.2f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = false,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.65f,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubRetrofitLarge,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "ExteriorRetrofit",
                DefaultEnabled = true,
                ActiveWearPerSec = 0.0f,
                MaxHp = 1700f,
                RadiusPx = 440f,
                ArcWidthDegrees = 120f,
                DefaultSweepDegrees = 120f,
                RechargeDelay = 4.5f,
                CollapseLockout = 9.5f,
                EmpLockoutDuration = 8.5f,
                RechargeRate = 45f,
                IdlePowerConsumptionKw = 850f,
                MaxRechargePowerKw = 1950f,
                EfficiencyMultiplier = 2.2f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = false,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.55f,
                ShieldColorHex = "#7EF2FF",
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubBreachSeal,
                Category = ShieldCategory.SubmarineBreachSeal,
                Mount = "Interior",
                DefaultEnabled = false,
                ActiveWearPerSec = 0.0f,
                MaxHp = 600f,
                ArcWidthDegrees = 360f,
                RadiusPx = 300f,
                FloodReduction = 0.75f,
                MaxSealedBreaches = 2,
                SameRoomOnly = true,
                RechargeDelay = 4.0f,
                CollapseLockout = 8.0f,
                EmpLockoutDuration = 7.0f,
                RechargeRate = 25f,
                IdlePowerConsumptionKw = 60f,
                ActiveBurstPowerMinKw = 1200f,
                ActiveBurstPowerMaxKw = 2600f,
                MaxRechargePowerKw = 2600f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                ConditionWearPerSecActive = 1.6f,
                ShieldColorHex = "#4FE0B0",
                ShieldColor = new Color(79, 224, 176, 255)
            });

            // Heavy EMP-Hardened 360° Shield Core (Tier 3: higher power draw, 2x HP, EMP absorption & +500m crush buffer)
            AddDef(new ShieldDefinition
            {
                Identifier = IdSubPhaseEmp,
                Category = ShieldCategory.SubmarinePhaseEmp,
                Mount = "Interior",
                DefaultEnabled = false,
                ActiveWearPerSec = 0.18f,
                MaxHp = 1800f,
                EnergyEffectiveHp = 6000f,
                ArcWidthDegrees = 360f,
                RechargeDelay = 4.5f,
                CollapseLockout = 10.0f,
                EmpLockoutDuration = 3.0f,
                RechargeRate = 40f,
                IdlePowerConsumptionKw = 2400f,
                MaxRechargePowerKw = 2800f,
                EmpMultiplier = 0.25f,
                EmpChargeConversionRatio = 0.35f,
                EnergyMultiplier = 0.30f,
                BufferCrushDepth = true,
                CrushDepthBufferMeters = 500f,
                CrushDepthBufferScale = 1.00f,
                CrushDrainPerSecAtMaxDepth = 90f,
                SupportsOvercharge = true,
                SupportsFocusMode = true,
                FocusArcWidthDeg = 30f,
                FocusDamageMultiplier = 0.35f,
                FocusPowerMultiplier = 0.65f,
                FocusKnockbackBonus = 0.50f,
                ConditionWearPer100Dmg = 0.5f,
                ShieldColorHex = "#FFA5FF",
                ShieldColor = new Color(255, 165, 255, 255)
            });
        }

        private static void RegisterBuiltInSounds()
        {
            AddSound("SubActiveHum", "Content/Items/Alien/ALIEN_gravitySphereLoop.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorContainmentLoop.ogg", 0.5f, 900f, true);
            AddSound("PersonalDomeHum", "Content/Items/Alien/ALIEN_artifactHolderLoop.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorLoop.ogg", 0.35f, 350f, true);
            AddSound("ActivateToggle", "Content/Items/Alien/AlienDoorOpen1.ogg;Content/Items/Button/Switch1.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_cuttingLaserChargeUp1.ogg", 0.7f, 500f, false);
            AddSound("HitLight", "Content/Items/Alien/DAMAGE_guardianPodImpact1.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact2.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact3.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact4.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact5.ogg", "", 0.85f, 800f, false);
            AddSound("HitHeavy", "Content/Items/Alien/AlienCoil1.ogg;Content/Items/Alien/AlienCoil2.ogg;Content/Items/Alien/AlienCoil3.ogg;Content/Sounds/Damage/HitArmor1.ogg;Content/Sounds/Damage/HitArmor2.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire1.ogg;%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire2.ogg", 1.0f, 2500f, false);
            AddSound("Collapse", "Content/Sounds/Damage/ArmorBreak1.ogg;Content/Sounds/Damage/ArmorBreak2.ogg;Content/Items/Electricity/MACHINERY_zap_EMP_1.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorBlackHoleEvaporated.ogg", 1.0f, 1800f, false);
            AddSound("EmpDisrupt", "Content/Items/Weapons/Emp.ogg;Content/Items/Electricity/MACHINERY_zap1.ogg;Content/Items/Electricity/MACHINERY_zap2.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorStabilizerDamagedLoop.ogg", 0.9f, 1200f, false);
            AddSound("KineticDischarge", "Content/Items/Weapons/WEAPONS_electricalDischarge1.ogg;Content/Items/Weapons/StunBaton1.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_chaosBazookaShot.ogg", 0.9f, 1000f, false);
            AddSound("RechargeFull", "Content/Items/Alien/AlienButton.ogg;Content/Items/Reactor/ReactorTemperatureBoostUp.ogg", "%ModDir:homeandharbor%/Content/Items/Prosthetics/OTHER_prostheticToolSwitch.ogg", 0.6f, 450f, false);
            AddSound("LowShieldAlarm", "Content/Items/AlarmBuzzerLoop.ogg;Content/Items/Reactor/ReactorOverheatAlarm.ogg", "", 0.4f, 1200f, true);
            AddSound("EnergyBladeSlash", "Content/Items/Weapons/StunBaton1.ogg;Content/Items/Weapons/StunBaton2.ogg;Content/Items/Weapons/StunBaton3.ogg;Content/Items/Weapons/StunBaton4.ogg", "", 0.85f, 700f, false);
            AddSound("EnergyBladeIgnite", "Content/Items/Weapons/WEAPONS_chargeUp.ogg;Content/Items/Tools/FlareIgnite.ogg", "", 0.42f, 450f, false);
            AddSound("EnergyBladeCrackle", "Content/Items/Electricity/Zap1.ogg;Content/Items/Electricity/Zap2.ogg;Content/Items/Electricity/Zap3.ogg;Content/Items/Electricity/Zap4.ogg;Content/Items/Electricity/Zap5.ogg", "", 0.26f, 350f, false);
            AddSound("ArcDisruptorFire", "Content/Items/Weapons/WEAPONS_electricalDischarge1.ogg;Content/Items/Weapons/WEAPONS_electricalDischarge2.ogg;Content/Items/Weapons/TaserShot1.ogg;Content/Items/Weapons/TaserShot2.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire1.ogg;%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire2.ogg", 0.95f, 1400f, false);
        }

        private static void AddSound(string eventName, string vanillaCsv, string dlcCsv, float gain, float range, bool loop)
        {
            SoundDefs[eventName] = new ShieldSoundDefinition
            {
                EventName = eventName,
                VanillaPaths = SplitSemicolon(vanillaCsv),
                DlcPaths = SplitSemicolon(dlcCsv),
                Gain = gain,
                Range = range,
                Loop = loop
            };
        }

        private static string[] SplitSemicolon(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return Array.Empty<string>(); }
            return raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToArray();
        }

        private static void AddDef(ShieldDefinition def)
        {
            Definitions[def.Identifier] = def;
        }

        private static void TryMergeFromXml(string xmlPath)
        {
            try
            {
                XDocument doc = XDocument.Load(xmlPath);
                if (doc.Root == null) { return; }

                // 1. Parse <GlobalRules>
                XElement? rulesEl = doc.Root.Elements()
                    .FirstOrDefault(e => e.Name.LocalName.Equals("GlobalRules", StringComparison.OrdinalIgnoreCase));
                if (rulesEl != null)
                {
                    GlobalRules.FulguriumHpMultiplier = GetFloatAttr(rulesEl, GlobalRules.FulguriumHpMultiplier, "FulguriumHpMultiplier");
                    GlobalRules.FulguriumRechargeMultiplier = GetFloatAttr(rulesEl, GlobalRules.FulguriumRechargeMultiplier, "FulguriumRechargeMultiplier");
                    GlobalRules.UnderwaterDelayBonusSeconds = GetFloatAttr(rulesEl, GlobalRules.UnderwaterDelayBonusSeconds, "UnderwaterDelayBonusSeconds");
                    GlobalRules.UnderwaterDrainMultiplier = GetFloatAttr(rulesEl, GlobalRules.UnderwaterDrainMultiplier, "UnderwaterDrainMultiplier");
                    GlobalRules.UnderwaterEmpMultiplier = GetFloatAttr(rulesEl, GlobalRules.UnderwaterEmpMultiplier, "UnderwaterEmpMultiplier");
                    GlobalRules.EnergyDamageMultiplier = GetFloatAttr(rulesEl, GlobalRules.EnergyDamageMultiplier, "EnergyDamageMultiplier");
                    GlobalRules.DefaultEmpDamageMultiplier = GetFloatAttr(rulesEl, GlobalRules.DefaultEmpDamageMultiplier, "DefaultEmpDamageMultiplier");
                    GlobalRules.OverchargeAbsorptionBonus = GetFloatAttr(rulesEl, GlobalRules.OverchargeAbsorptionBonus, "OverchargeAbsorptionBonus");
                    GlobalRules.OverchargeKnockbackBonus = GetFloatAttr(rulesEl, GlobalRules.OverchargeKnockbackBonus, "OverchargeKnockbackBonus");
                    GlobalRules.OverchargeConditionDecayPerSec = GetFloatAttr(rulesEl, GlobalRules.OverchargeConditionDecayPerSec, "OverchargeConditionDecayPerSec");
                    GlobalRules.SanctuaryDomeRadiusPx = GetFloatAttr(rulesEl, GlobalRules.SanctuaryDomeRadiusPx, "SanctuaryDomeRadiusPx");
                    GlobalRules.BreachSealRadiusPx = GetFloatAttr(rulesEl, GlobalRules.BreachSealRadiusPx, "BreachSealRadiusPx");
                    GlobalRules.BreachSealFloodReduction = GetFloatAttr(rulesEl, GlobalRules.BreachSealFloodReduction, "BreachSealFloodReduction");
                    GlobalRules.BreachSealMaxSealedBreaches = Math.Max(1, (int)Math.Round(GetFloatAttr(rulesEl, GlobalRules.BreachSealMaxSealedBreaches, "BreachSealMaxSealedBreaches")));
                    GlobalRules.BreachSealSameRoomOnly = GetBoolAttr(rulesEl, GlobalRules.BreachSealSameRoomOnly, "BreachSealSameRoomOnly");
                    GlobalRules.UpgradeCapacityBonusPerLevel = GetFloatAttr(rulesEl, GlobalRules.UpgradeCapacityBonusPerLevel, "UpgradeCapacityBonusPerLevel");
                    GlobalRules.UpgradeRechargeBonusPerLevel = GetFloatAttr(rulesEl, GlobalRules.UpgradeRechargeBonusPerLevel, "UpgradeRechargeBonusPerLevel");
                    GlobalRules.UpgradeEfficiencyReductionPerLevel = GetFloatAttr(rulesEl, GlobalRules.UpgradeEfficiencyReductionPerLevel, "UpgradeEfficiencyReductionPerLevel");

                    MergeCsvIntoSet(GetAttr(rulesEl, "BypassedAfflictions"), BypassedAfflictionIds);
                    MergeCsvIntoSet(GetAttr(rulesEl, "EnergyAfflictions"), EnergyAfflictionIds);
                    MergeCsvIntoSet(GetAttr(rulesEl, "EnergyWeaponTags"), EnergyWeaponTagSet);
                }

                // 2. Parse <PersonalShields> & <SubmarineShields> <Shield> entries
                foreach (XElement el in doc.Root.Descendants())
                {
                    if (!el.Name.LocalName.Equals("Shield", StringComparison.OrdinalIgnoreCase)) { continue; }
                    string? id = GetAttr(el, "identifier", "id");
                    if (string.IsNullOrWhiteSpace(id)) { continue; }

                    bool inSubSection = el.Parent != null &&
                        el.Parent.Name.LocalName.Equals("SubmarineShields", StringComparison.OrdinalIgnoreCase);

                    if (!Definitions.TryGetValue(id, out var def))
                    {
                        def = new ShieldDefinition { Identifier = id };
                        Definitions[id] = def;
                    }

                    string? arch = GetAttr(el, "archetype", "category");
                    if (!string.IsNullOrWhiteSpace(arch))
                    {
                        def.Category = ParseCategory(arch, inSubSection, def.Category);
                    }

                    def.Slot = GetAttr(el, "slot") ?? def.Slot;
                    def.Mount = GetAttr(el, "mount") ?? def.Mount;

                    def.MaxHp = GetFloatAttr(el, def.MaxHp, "maxHp", "maxIntegrity");
                    def.EnergyEffectiveHp = GetFloatAttr(el, def.EnergyEffectiveHp, "energyEffectiveHp");
                    def.ArcWidthDegrees = GetFloatAttr(el, def.ArcWidthDegrees, "arcWidthDeg", "arcWidthDegrees");
                    def.DefaultSweepDegrees = GetFloatAttr(el, def.DefaultSweepDegrees, "defaultSweepDeg", "defaultSweepDegrees");
                    def.RadiusPx = GetFloatAttr(el, def.RadiusPx, "radiusPx", "sealRadiusPx");
                    def.MinRadiusPx = GetFloatAttr(el, def.MinRadiusPx, "minRadiusPx");
                    def.MaxRadiusPx = GetFloatAttr(el, def.MaxRadiusPx, "maxRadiusPx");
                    def.OneWayFriendlyFire = GetBoolAttr(el, def.OneWayFriendlyFire, "oneWayFriendlyFire");

                    def.RechargeDelay = GetFloatAttr(el, def.RechargeDelay, "rechargeDelay");
                    def.CollapseLockout = GetFloatAttr(el, def.CollapseLockout, "collapseLockout");
                    def.EmpLockoutDuration = GetFloatAttr(el, def.EmpLockoutDuration, "empLockout", "empLockoutDuration");
                    def.RechargeRate = GetFloatAttr(el, def.RechargeRate, "rechargeRate");

                    def.IdleBatteryDrainPerSec = GetFloatAttr(el, def.IdleBatteryDrainPerSec, "idleBatteryDrainPerSec");
                    def.RechargeBatteryCostPerHp = GetFloatAttr(el, def.RechargeBatteryCostPerHp, "rechargeBatteryCostPerHp");
                    def.ImpactBatteryCostPerHp = GetFloatAttr(el, def.ImpactBatteryCostPerHp, "impactBatteryCostPerHp");
                    def.IdlePowerConsumptionKw = GetFloatAttr(el, def.IdlePowerConsumptionKw, "idlePowerKw", "wiredIdlePowerKw", "idlePowerConsumptionKw");
                    def.MaxRechargePowerKw = GetFloatAttr(el, def.MaxRechargePowerKw, "maxRechargePowerKw", "wiredRechargePowerKw");
                    def.ActiveBurstPowerMinKw = GetFloatAttr(el, def.ActiveBurstPowerMinKw, "activeBurstPowerMinKw");
                    def.ActiveBurstPowerMaxKw = GetFloatAttr(el, def.ActiveBurstPowerMaxKw, "activeBurstPowerMaxKw");
                    def.EfficiencyMultiplier = GetFloatAttr(el, def.EfficiencyMultiplier, "efficiencyMultiplier");

                    def.EmpMultiplier = GetFloatAttr(el, def.EmpMultiplier, "empMultiplier");
                    def.EnergyMultiplier = GetFloatAttr(el, def.EnergyMultiplier, "energyMultiplier");
                    def.EmpChargeConversionRatio = GetFloatAttr(el, def.EmpChargeConversionRatio, "empChargeConversionRatio");
                    def.FrontArcDegrees = GetFloatAttr(el, def.FrontArcDegrees, "frontBoostArcDeg", "frontArcDegrees");
                    def.FrontEfficiencyMultiplier = GetFloatAttr(el, def.FrontEfficiencyMultiplier, "frontDrainMultiplier", "frontEfficiencyMultiplier");

                    def.BufferCrushDepth = GetBoolAttr(el, def.BufferCrushDepth, "bufferCrushDepth");
                    def.CrushDepthBufferMeters = GetFloatAttr(el, def.CrushDepthBufferMeters, "crushDepthBufferMeters");
                    def.CrushDepthBufferScale = GetFloatAttr(el, def.CrushDepthBufferScale, "crushDepthBufferScale");
                    def.CrushDrainPerSecAtMaxDepth = GetFloatAttr(el, def.CrushDrainPerSecAtMaxDepth, "crushDrainPerSecAtMaxDepth", "crushDepthDrainPerSec");
                    def.EmergencyPressureProtectionMeters = GetFloatAttr(el, def.EmergencyPressureProtectionMeters, "emergencyPressureDepthMeters");
                    def.UnderwaterSealed = GetBoolAttr(el, def.UnderwaterSealed, "underwaterSealed");
                    def.FloodReduction = GetFloatAttr(el, def.FloodReduction, "floodReduction");
                    def.MaxSealedBreaches = Math.Max(0, (int)Math.Round(GetFloatAttr(el, def.MaxSealedBreaches, "maxSealedBreaches")));
                    def.SameRoomOnly = GetBoolAttr(el, def.SameRoomOnly, "sameRoomOnly");

                    float bashPct = GetFloatAttr(el, def.BashChargeCostFraction * 100f, "bashChargeCostPct");
                    def.BashChargeCostFraction = Math.Clamp(bashPct * 0.01f, 0f, 1f);
                    def.PhaseDischargeThreshold = GetFloatAttr(el, def.PhaseDischargeThreshold, "phaseChargeMax");
                    def.PhaseChargePerAbsorbedHp = GetFloatAttr(el, def.PhaseChargePerAbsorbedHp, "phaseChargePerAbsorbedHp");
                    def.PhaseDischargeRadiusPx = GetFloatAttr(el, def.PhaseDischargeRadiusPx, "phaseDischargeRadiusPx");
                    def.PhaseDischargeStun = GetFloatAttr(el, def.PhaseDischargeStun, "phaseDischargeStun");
                    def.PhaseDischargeImpulse = GetFloatAttr(el, def.PhaseDischargeImpulse, "phaseDischargeImpulse");
                    def.CreatureSlowFactor = GetFloatAttr(el, def.CreatureSlowFactor, "creatureSlowFactor");
                    def.CreaturePushForce = GetFloatAttr(el, def.CreaturePushForce, "creaturePushForce");
                    def.AutoActivateOnAim = GetBoolAttr(el, def.AutoActivateOnAim, "autoActivateOnAim");
                    def.ImmobilizeWhileProjecting = GetBoolAttr(el, def.ImmobilizeWhileProjecting, "immobilizeWhileProjecting", "immobilizeWhileActive");
                    def.ProtectAlliesInArc = GetBoolAttr(el, def.ProtectAlliesInArc, "protectAlliesInArc");
                    def.InterferencePriority = (int)Math.Round(GetFloatAttr(el, def.InterferencePriority, "interferencePriority"));

                    def.DefaultEnabled = GetBoolAttr(el, def.DefaultEnabled, "defaultEnabled");
                    def.ActiveWearPerSec = GetFloatAttr(el, def.ActiveWearPerSec, "activeWearPerSec");
                    def.SupportsSteering = GetBoolAttr(el, def.SupportsSteering, "supportsSteering");
                    def.SupportsFixedMode = GetBoolAttr(el, def.SupportsFixedMode, "supportsFixedMode");
                    def.SupportsOvercharge = GetBoolAttr(el, def.SupportsOvercharge, "supportsOvercharge");
                    def.SupportsFocusMode = GetBoolAttr(el, def.SupportsFocusMode, "supportsFocusMode");
                    def.FocusArcWidthDeg = GetFloatAttr(el, def.FocusArcWidthDeg, "focusArcWidthDeg", "focusArcWidthDegrees");
                    def.FocusDamageMultiplier = GetFloatAttr(el, def.FocusDamageMultiplier, "focusDamageMultiplier");
                    def.FocusPowerMultiplier = GetFloatAttr(el, def.FocusPowerMultiplier, "focusPowerMultiplier");
                    def.FocusKnockbackBonus = GetFloatAttr(el, def.FocusKnockbackBonus, "focusKnockbackBonus");
                    def.ConditionWearPer100Dmg = GetFloatAttr(el, def.ConditionWearPer100Dmg, "conditionWearPer100Dmg");
                    def.ConditionWearPerSecActive = GetFloatAttr(el, def.ConditionWearPerSecActive, "conditionWearPerSecActive");

                    string? colorHex = GetAttr(el, "color", "shieldColor");
                    if (!string.IsNullOrWhiteSpace(colorHex))
                    {
                        def.ShieldColorHex = colorHex;
                        def.ShieldColor = ParseHexColor(colorHex, def.ShieldColor);
                    }
                    def.LowColor = ParseHexColor(GetAttr(el, "lowColor"), def.LowColor);
                    def.CollapseColor = ParseHexColor(GetAttr(el, "collapseColor"), def.CollapseColor);
                }

                // 3. Parse <Sounds>
                foreach (XElement soundEl in doc.Root.Descendants())
                {
                    if (!soundEl.Name.LocalName.Equals("Sound", StringComparison.OrdinalIgnoreCase)) { continue; }
                    string? ev = GetAttr(soundEl, "event");
                    if (string.IsNullOrWhiteSpace(ev)) { continue; }
                    AddSound(
                        ev,
                        GetAttr(soundEl, "vanilla") ?? string.Empty,
                        GetAttr(soundEl, "dlc") ?? string.Empty,
                        GetFloatAttr(soundEl, 0.8f, "gain"),
                        GetFloatAttr(soundEl, 800f, "range"),
                        GetBoolAttr(soundEl, false, "loop"));
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Failed parsing ShieldDefinitions.xml (using built-in defaults): {ex.Message}");
            }
        }

        private static ShieldCategory ParseCategory(string arch, bool inSubSection, ShieldCategory fallback)
        {
            if (Enum.TryParse<ShieldCategory>(arch, true, out var exact))
            {
                return exact;
            }
            string lower = arch.Trim().ToLowerInvariant();
            if (inSubSection)
            {
                if (lower == "full360") { return ShieldCategory.Submarine360; }
                if (lower == "directionalarc" || lower == "directional") { return ShieldCategory.SubmarineDirectional; }
                if (lower == "breachseal") { return ShieldCategory.SubmarineBreachSeal; }
                if (lower == "phaseemp") { return ShieldCategory.SubmarinePhaseEmp; }
            }
            else
            {
                if (lower == "directional") { return ShieldCategory.PersonalDirectional; }
                if (lower == "full360") { return ShieldCategory.Personal360; }
                if (lower == "dome" || lower == "deployabledome") { return ShieldCategory.DeployableDome; }
            }
            return fallback;
        }

        private static void MergeCsvIntoSet(string? csv, HashSet<string> target)
        {
            if (string.IsNullOrWhiteSpace(csv)) { return; }
            foreach (string part in csv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) { target.Add(trimmed); }
            }
        }

        private static string? GetAttr(XElement? el, params string[] names)
        {
            if (el == null) { return null; }
            foreach (XAttribute attr in el.Attributes())
            {
                string ln = attr.Name.LocalName;
                for (int i = 0; i < names.Length; i++)
                {
                    if (ln.Equals(names[i], StringComparison.OrdinalIgnoreCase))
                    {
                        return attr.Value;
                    }
                }
            }
            return null;
        }

        private static float GetFloatAttr(XElement el, float fallback, params string[] names)
        {
            string? raw = GetAttr(el, names);
            if (!string.IsNullOrWhiteSpace(raw) &&
                float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
                float.IsFinite(parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static bool GetBoolAttr(XElement el, bool fallback, params string[] names)
        {
            string? raw = GetAttr(el, names);
            if (!string.IsNullOrWhiteSpace(raw) && bool.TryParse(raw, out bool parsed))
            {
                return parsed;
            }
            return fallback;
        }
    }
}

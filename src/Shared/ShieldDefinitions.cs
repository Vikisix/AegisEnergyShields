using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Barotrauma.Items.Components;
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

    /// <summary>
    /// Tier of an Aegis Bastion Shield Emitter add-on bolted onto an existing submarine weapon turret.
    /// Encoded into reserved bits 14..15 of <see cref="AegisShieldStateRecord.Flags"/>.
    /// </summary>
    public enum TurretAddonTier : byte
    {
        None = 0,
        Small = 1,
        Large = 2
    }

    /// <summary>Global gameplay multipliers loaded from <c>&lt;GlobalRules&gt;</c> in <c>Content/ShieldDefinitions.xml</c>.</summary>
    public sealed class ShieldGlobalRules
    {
        public float FulguriumHpMultiplier { get; set; } = 1.20f;
        public float FulguriumRechargeMultiplier { get; set; } = 1.15f;
        public float UnderwaterDelayBonusSeconds { get; set; } = 0.5f;
        public float UnderwaterDrainMultiplier { get; set; } = 1.25f;
        public float UnderwaterEmpMultiplier { get; set; } = 1.25f;
        public float DefaultEmpDamageMultiplier { get; set; } = 3.5f;
        public float OverchargeAbsorptionBonus { get; set; } = 0.35f;
        public float OverchargeKnockbackBonus { get; set; } = 0.35f;
        public float OverchargeConditionDecayPerSec { get; set; } = 2.5f;
        public float SanctuaryDomeRadiusPx { get; set; } = 180f;
        public float BreachSealRadiusPx { get; set; } = 300f;
        public float BreachSealFloodReduction { get; set; } = 0.75f;
        public int BreachSealMaxSealedBreaches { get; set; } = 2;
        public bool BreachSealSameRoomOnly { get; set; } = true;
        public float UpgradeCapacityBonusPerLevel { get; set; } = 0.12f;
        public float UpgradeRechargeBonusPerLevel { get; set; } = 0.15f;
        public float UpgradeEfficiencyReductionPerLevel { get; set; } = 0.06f;
        public float UpgradeHardeningReductionPerLevel { get; set; } = 0.08f;
        public float UnderwaterEnergyMultiplier { get; set; } = 1.15f;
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

        // Damage multipliers & resistances
        public float EmpMultiplier { get; set; } = 3.5f;
        public float EnergyMultiplier { get; set; } = 1.5f;
        public float EmpChargeConversionRatio { get; set; } = 0f;
        public float FrontEfficiencyMultiplier { get; set; } = 1.0f;
        public float FrontArcDegrees { get; set; } = 180f;

        // Depth / pressure / breach-seal
        public bool BufferCrushDepth { get; set; }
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
        public float AimMoveSpeedMultiplier { get; set; } = 1.0f;
        public float ProjectionRampUpSec { get; set; } = 0f;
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

        // Client-local visual, audio & accessibility settings (ClientPermissiveDesync)
        public float ShieldVfxOpacity { get; set; } = 1.0f;
        public float ScreenBreakFlashIntensity { get; set; } = 1.0f;
        public float ShieldAudioVolume { get; set; } = 1.0f;
        public bool EnableAmbientHum { get; set; } = true;
        public bool ColorblindSafeMode { get; set; } = false;
        public bool ShowNumericReadouts { get; set; } = false;
        public bool ShowOverheadShieldBars { get; set; } = false;

        // Client-local NoSync personal/turret HUD & keybind preferences
        public PersonalShieldHudMode PersonalShieldHudMode { get; set; } = PersonalShieldHudMode.DockedCompact;
        public string PersonalShieldToggleKey { get; set; } = "F";
        public string TurretShieldToggleKey { get; set; } = "F";
        public string VanguardDischargeKey { get; set; } = "K";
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
        public const string SettingShieldVfxOpacity = "ShieldVfxOpacity";
        public const string SettingScreenBreakFlashIntensity = "ScreenBreakFlashIntensity";
        public const string SettingShieldAudioVolume = "ShieldAudioVolume";
        public const string SettingEnableAmbientHum = "EnableAmbientHum";
        public const string SettingColorblindSafeMode = "ColorblindSafeMode";
        public const string SettingShowNumericReadouts = "ShowNumericReadouts";
        public const string SettingShowOverheadShieldBars = "ShowOverheadShieldBars";
        public const string SettingPersonalShieldHudMode = "PersonalShieldHudMode";
        public const string SettingPersonalShieldToggleKey = "PersonalShieldToggleKey";
        public const string SettingTurretShieldToggleKey = "TurretShieldToggleKey";
        public const string SettingVanguardDischargeKey = "VanguardDischargeKey";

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
        public const string IdSubConsole = "subshield_console";

        // Turret-Mounted Bastion Shield Retrofit Module items & runtime ShieldDefinitions
        public const string IdTurretShieldModuleSmall = "bastion_turret_module_small";
        public const string IdTurretShieldModuleLarge = "bastion_turret_module_large";
        public const string IdTurretShieldAddonSmall = "aegis_turret_addon_small";
        public const string IdTurretShieldAddonLarge = "aegis_turret_addon_large";
        public const string MountTurretAddonSmall = "TurretAddonSmall";
        public const string MountTurretAddonLarge = "TurretAddonLarge";
        public const int TurretAddonSmallBasePrice = 3200;
        public const int TurretAddonLargeBasePrice = 5500;
        public const float TurretAddonShipyardRefundFraction = 0.75f;

        private static readonly Identifier TagTurret = new Identifier("turret");
        private static readonly Identifier TagSmallTurret = new Identifier("smallturret");
        private static readonly Identifier TagLargeTurret = new Identifier("largeturret");
        private static readonly Identifier TagHardpoint = new Identifier("hardpoint");
        private static readonly Identifier TagAlien = new Identifier("alien");
        private static readonly Identifier TagSearchlight = new Identifier("searchlight");
        private static readonly Identifier TagEngine = new Identifier("engine");
        private static readonly Identifier TagDepthChargeLauncher = new Identifier("depthchargelauncher");
        private static readonly Identifier TagBoardingLauncher = new Identifier("boardinglauncher");
        private static readonly Identifier TagShieldEmitter = new Identifier("shieldemitter");
        private static readonly Identifier TagAegisSubShield = new Identifier("aegis_sub_shield");
        private static readonly Identifier SwapIdBasicTurret = new Identifier("basicturret");
        private static readonly Identifier SwapIdLargeTurret = new Identifier("largeturret");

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

        private static readonly string HomeAndHarborAppIdString =
            HomeAndHarborAppId.ToString(CultureInfo.InvariantCulture);

        private static readonly string[] DefaultBypassedAfflictionIds =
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
            "drunkweakness",
            "drunknodebuffs",
            "drunknodebuff",
            "opiateaddiction",
            "opiatewithdrawal",
            "opiateoverdose",
            "chemaddiction",
            "chemwithdrawal",
            "paralysis",
            "hallucinating",
            "hallucinatingshortduration",
            "hallucinating_mindsunraveled",
            "infection",
            "watchersgaze",
            "invertcontrols",
            "doomofjove",
            "reaperstax",
            "amputation",
            "amputationtrauma",
            "electricshockwearoff",
            "acidreaction",
            "spaceherpes",
            "blind",
            "blind_hard",
            "energyshield_active",
            "energyshield_emp_disrupted",
            "energyshield_anchored"
        };

        private static readonly string[] DefaultEnergyAfflictionIds =
        {
            "burn",
            "electricshock",
            "electricalburn"
        };

        private static readonly string[] DefaultEnergyWeaponTags =
        {
            "energyweapon",
            "pulselaser",
            "laser",
            "stunbaton",
            "electrical"
        };

        private static Dictionary<string, ShieldDefinition> Definitions =
            new Dictionary<string, ShieldDefinition>(StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, ShieldSoundDefinition> SoundDefs =
            new Dictionary<string, ShieldSoundDefinition>(StringComparer.OrdinalIgnoreCase);

        private static HashSet<string> BypassedAfflictionIds =
            new HashSet<string>(DefaultBypassedAfflictionIds, StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> BypassedAfflictionTypes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "poison",
                "alieninfection",
                "infection",
                "paralysis",
                "psychosis",
                "hallucinating",
                "gaze",
                "invertcontrols",
                "doomofjove",
                "respawnpenalty",
                "spaceherpes",
                "nausea",
                "drunk",
                "addiction",
                "withdrawal",
                "debuff",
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

        private static HashSet<string> EnergyAfflictionIds =
            new HashSet<string>(DefaultEnergyAfflictionIds, StringComparer.OrdinalIgnoreCase);

        private static HashSet<string> EnergyWeaponTagSet =
            new HashSet<string>(DefaultEnergyWeaponTags, StringComparer.OrdinalIgnoreCase);

        private static HashSet<Identifier> EnergyWeaponTagIdentifiers = BuildTagIdentifierSet(EnergyWeaponTagSet);

        private static bool _loaded;
        private static bool? _cachedDlcActive;
        private static string? _lastMergedXmlPath;

        internal static string? LastMergedXmlPath => _lastMergedXmlPath;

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
        private static FloatSetting? _settingShieldVfxOpacity;
        private static FloatSetting? _settingScreenBreakFlashIntensity;
        private static FloatSetting? _settingShieldAudioVolume;
        private static BooleanSetting? _settingEnableAmbientHum;
        private static BooleanSetting? _settingColorblindSafeMode;
        private static BooleanSetting? _settingShowNumericReadouts;
        private static BooleanSetting? _settingShowOverheadShieldBars;
        private static AegisCycleStringSetting? _settingPersonalShieldHudMode;
        private static AegisKeyBindSetting? _settingPersonalShieldToggleKey;
        private static AegisKeyBindSetting? _settingTurretShieldToggleKey;
        private static AegisKeyBindSetting? _settingVanguardDischargeKey;

        public static AegisCycleStringSetting? PersonalShieldHudModeSetting => _settingPersonalShieldHudMode;
        public static AegisKeyBindSetting? PersonalShieldToggleKeySetting => _settingPersonalShieldToggleKey;
        public static AegisKeyBindSetting? TurretShieldToggleKeySetting => _settingTurretShieldToggleKey;
        public static AegisKeyBindSetting? VanguardDischargeKeySetting => _settingVanguardDischargeKey;

        public static PersonalShieldHudMode GetPersonalShieldHudMode()
        {
            if (_settingPersonalShieldHudMode != null)
            {
                return _settingPersonalShieldHudMode.CurrentMode;
            }
            return Settings != null ? Settings.PersonalShieldHudMode : PersonalShieldHudMode.DockedCompact;
        }

        public static string GetPersonalShieldToggleKeyDisplay()
        {
            if (_settingPersonalShieldToggleKey != null)
            {
                return _settingPersonalShieldToggleKey.GetDisplayLabel();
            }
            return AegisKeyBindSetting.FormatDisplayLabel(Settings != null ? Settings.PersonalShieldToggleKey : "F");
        }

        public static string GetTurretShieldToggleKeyDisplay()
        {
            if (_settingTurretShieldToggleKey != null)
            {
                return _settingTurretShieldToggleKey.GetDisplayLabel();
            }
            return AegisKeyBindSetting.FormatDisplayLabel(Settings != null ? Settings.TurretShieldToggleKey : "F");
        }

        public static string GetVanguardDischargeKeyDisplay()
        {
            if (_settingVanguardDischargeKey != null)
            {
                return _settingVanguardDischargeKey.GetDisplayLabel();
            }
            return AegisKeyBindSetting.FormatDisplayLabel(Settings != null ? Settings.VanguardDischargeKey : "K");
        }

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
            ResetClassificationSetsToDefaults();

            RegisterBuiltInDefaults();
            RegisterBuiltInSounds();

            string? modDir = ResolveModDirectory(modPackage);
            string? xmlPath = !string.IsNullOrEmpty(modDir)
                ? Path.Combine(modDir, "Content", "ShieldDefinitions.xml")
                : null;

            if (!string.IsNullOrEmpty(xmlPath) && File.Exists(xmlPath))
            {
                TryMergeFromXml(xmlPath);
            }
            else if (modPackage == null &&
                     !string.IsNullOrEmpty(_lastMergedXmlPath) &&
                     File.Exists(_lastMergedXmlPath))
            {
                TryMergeFromXml(_lastMergedXmlPath);
            }

            RefreshSettings(modPackage);
            _loaded = true;
        }

        private static HashSet<Identifier> BuildTagIdentifierSet(HashSet<string> tags)
        {
            var set = new HashSet<Identifier>();
            foreach (string tag in tags)
            {
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    set.Add(new Identifier(tag));
                }
            }
            return set;
        }

        private static void ResetClassificationSetsToDefaults()
        {
            BypassedAfflictionIds.Clear();
            for (int i = 0; i < DefaultBypassedAfflictionIds.Length; i++)
            {
                BypassedAfflictionIds.Add(DefaultBypassedAfflictionIds[i]);
            }

            EnergyAfflictionIds.Clear();
            for (int i = 0; i < DefaultEnergyAfflictionIds.Length; i++)
            {
                EnergyAfflictionIds.Add(DefaultEnergyAfflictionIds[i]);
            }

            EnergyWeaponTagSet.Clear();
            for (int i = 0; i < DefaultEnergyWeaponTags.Length; i++)
            {
                EnergyWeaponTagSet.Add(DefaultEnergyWeaponTags[i]);
            }

            RebuildEnergyWeaponTagIdentifiers();
        }

        private static void RebuildEnergyWeaponTagIdentifiers()
        {
            EnergyWeaponTagIdentifiers.Clear();
            foreach (string tag in EnergyWeaponTagSet)
            {
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    EnergyWeaponTagIdentifiers.Add(new Identifier(tag));
                }
            }
        }

        /// <summary>
        /// Isolates all <see cref="ShieldDefinitions"/> dictionaries, global rules, settings, classification sets,
        /// native setting bindings, and <see cref="LastMergedXmlPath"/> for the duration of a test scope.
        /// Starts the scope with a fresh copy loaded from the active XML path (if any) and restores the exact
        /// pre-test live state on dispose.
        /// </summary>
        internal readonly struct IsolatedTestScope : IDisposable
        {
            private readonly bool _active;
            private readonly Dictionary<string, ShieldDefinition> _defs;
            private readonly Dictionary<string, ShieldSoundDefinition> _sounds;
            private readonly ShieldGlobalRules _rules;
            private readonly ShieldModSettings _settings;
            private readonly HashSet<string> _bypassedIds;
            private readonly HashSet<string> _energyIds;
            private readonly HashSet<string> _energyWeaponTags;
            private readonly HashSet<Identifier> _energyWeaponTagIds;
            private readonly bool _wasLoaded;
            private readonly bool? _dlcActive;
            private readonly string? _xmlPath;
            private readonly ISettingsService? _svc;
            private readonly FloatSetting? _sPersonalHp;
            private readonly FloatSetting? _sSubHp;
            private readonly FloatSetting? _sSubPower;
            private readonly FloatSetting? _sEmpMult;
            private readonly IntSetting? _sOuterPad;
            private readonly IntSetting? _sCrushBuf;
            private readonly BooleanSetting? _sDouble360;
            private readonly BooleanSetting? _sShowSonar;
            private readonly FloatSetting? _sVfxOpacity;
            private readonly FloatSetting? _sBreakFlash;
            private readonly FloatSetting? _sAudioVolume;
            private readonly BooleanSetting? _sAmbientHum;
            private readonly BooleanSetting? _sColorblindSafe;
            private readonly BooleanSetting? _sNumericReadouts;
            private readonly BooleanSetting? _sOverheadBars;
            private readonly AegisCycleStringSetting? _sPersonalHudMode;
            private readonly AegisKeyBindSetting? _sPersonalToggleKey;
            private readonly AegisKeyBindSetting? _sTurretToggleKey;
            private readonly AegisKeyBindSetting? _sVanguardDischargeKey;

            internal IsolatedTestScope(bool active)
            {
                _active = active;
                _defs = Definitions;
                _sounds = SoundDefs;
                _rules = GlobalRules;
                _settings = Settings;
                _bypassedIds = BypassedAfflictionIds;
                _energyIds = EnergyAfflictionIds;
                _energyWeaponTags = EnergyWeaponTagSet;
                _energyWeaponTagIds = EnergyWeaponTagIdentifiers;
                _wasLoaded = _loaded;
                _dlcActive = _cachedDlcActive;
                _xmlPath = _lastMergedXmlPath;
                _svc = _settingsService;
                _sPersonalHp = _settingPersonalHpScale;
                _sSubHp = _settingSubHpScale;
                _sSubPower = _settingSubPowerScale;
                _sEmpMult = _settingEmpMultiplier;
                _sOuterPad = _settingOuterPaddingPx;
                _sCrushBuf = _settingCrushDepthBuffer;
                _sDouble360 = _settingAllowDouble360;
                _sShowSonar = _settingShowSonarOverlay;
                _sVfxOpacity = _settingShieldVfxOpacity;
                _sBreakFlash = _settingScreenBreakFlashIntensity;
                _sAudioVolume = _settingShieldAudioVolume;
                _sAmbientHum = _settingEnableAmbientHum;
                _sColorblindSafe = _settingColorblindSafeMode;
                _sNumericReadouts = _settingShowNumericReadouts;
                _sOverheadBars = _settingShowOverheadShieldBars;
                _sPersonalHudMode = _settingPersonalShieldHudMode;
                _sPersonalToggleKey = _settingPersonalShieldToggleKey;
                _sTurretToggleKey = _settingTurretShieldToggleKey;
                _sVanguardDischargeKey = _settingVanguardDischargeKey;

                Definitions = new Dictionary<string, ShieldDefinition>(StringComparer.OrdinalIgnoreCase);
                SoundDefs = new Dictionary<string, ShieldSoundDefinition>(StringComparer.OrdinalIgnoreCase);
                GlobalRules = new ShieldGlobalRules();
                Settings = new ShieldModSettings();
                BypassedAfflictionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                EnergyAfflictionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                EnergyWeaponTagSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                EnergyWeaponTagIdentifiers = new HashSet<Identifier>();
                _loaded = false;
                _cachedDlcActive = null;

                // Seed the isolated copy cleanly (re-merging _lastMergedXmlPath if previously merged)
                Load();
            }

            public void Dispose()
            {
                if (!_active) { return; }
                Definitions = _defs;
                SoundDefs = _sounds;
                GlobalRules = _rules;
                Settings = _settings;
                BypassedAfflictionIds = _bypassedIds;
                EnergyAfflictionIds = _energyIds;
                EnergyWeaponTagSet = _energyWeaponTags;
                EnergyWeaponTagIdentifiers = _energyWeaponTagIds;
                _loaded = _wasLoaded;
                _cachedDlcActive = _dlcActive;
                _lastMergedXmlPath = _xmlPath;
                _settingsService = _svc;
                _settingPersonalHpScale = _sPersonalHp;
                _settingSubHpScale = _sSubHp;
                _settingSubPowerScale = _sSubPower;
                _settingEmpMultiplier = _sEmpMult;
                _settingOuterPaddingPx = _sOuterPad;
                _settingCrushDepthBuffer = _sCrushBuf;
                _settingAllowDouble360 = _sDouble360;
                _settingShowSonarOverlay = _sShowSonar;
                _settingShieldVfxOpacity = _sVfxOpacity;
                _settingScreenBreakFlashIntensity = _sBreakFlash;
                _settingShieldAudioVolume = _sAudioVolume;
                _settingEnableAmbientHum = _sAmbientHum;
                _settingColorblindSafeMode = _sColorblindSafe;
                _settingShowNumericReadouts = _sNumericReadouts;
                _settingShowOverheadShieldBars = _sOverheadBars;
                _settingPersonalShieldHudMode = _sPersonalHudMode;
                _settingPersonalShieldToggleKey = _sPersonalToggleKey;
                _settingTurretShieldToggleKey = _sTurretToggleKey;
                _settingVanguardDischargeKey = _sVanguardDischargeKey;
            }
        }

        internal static IsolatedTestScope BeginIsolatedTestScope() => new IsolatedTestScope(true);

        /// <summary>
        /// Constructs the 19 native Barotrauma <see cref="ISetting"/> instances for Aegis Energy Shields
        /// (7 server-authoritative gameplay settings + 8 client-local UI/audio/accessibility settings +
        /// 4 client-local <see cref="SettingSyncMode.NoSync"/> HUD mode &amp; keybind settings)
        /// with explicit UI visibility (<c>ShowInUI = true</c>), slider mode on floats (<c>UseSlider = true</c>),
        /// localized labels/tooltips, and dedicated-server admin edit permissions (<c>ManageSettings</c>).
        /// </summary>
        public static IReadOnlyList<ISetting> CreateNativeSettings()
        {
            var personalToggle = new AegisKeyBindSetting(
                new Identifier(SettingPersonalShieldToggleKey),
                "F",
                GetLocalizedOrFallback("aegis.setting.personalshieldtogglekey.name", "Toggle Personal Shield Key"),
                GetLocalizedOrFallback("aegis.setting.personalshieldtogglekey.tooltip", "Keyboard or Mouse3/Mouse4/Mouse5 binding to toggle your active 360° personal shield (or held Buckler) without moving aim off targets. Right-click to unbind."));
            var turretToggle = new AegisKeyBindSetting(
                new Identifier(SettingTurretShieldToggleKey),
                "F",
                GetLocalizedOrFallback("aegis.setting.turretshieldtogglekey.name", "Toggle Turret Shield Key"),
                GetLocalizedOrFallback("aegis.setting.turretshieldtogglekey.tooltip", "Keyboard or Mouse3/Mouse4/Mouse5 binding to toggle a Bastion turret shield while operating its Periscope (can share the personal shield key since contexts never overlap). Right-click to unbind."));
            personalToggle.MutuallyExclusiveIdentifiers.Add(SettingTurretShieldToggleKey);
            turretToggle.MutuallyExclusiveIdentifiers.Add(SettingPersonalShieldToggleKey);

            var vanguardDischarge = new AegisKeyBindSetting(
                new Identifier(SettingVanguardDischargeKey),
                "K",
                GetLocalizedOrFallback("aegis.setting.vanguarddischargekey.name", "Vanguard Phase Discharge Key"),
                GetLocalizedOrFallback("aegis.setting.vanguarddischargekey.tooltip", "Keyboard or Mouse3/Mouse4/Mouse5 binding to trigger the Vanguard Phase-Capacitor Harness radial stun discharge when Phase Charge is at least 35%. Right-click to unbind."));

            return new ISetting[]
            {
                CreateFloatSetting(
                    SettingPersonalShieldHpScale, 1.0f, 0.25f, 3.0f, 0.05f,
                    "aegis.setting.personalshieldhpscale.name", "Personal Shield HP Scale",
                    "aegis.setting.personalshieldhpscale.tooltip", "Multiplier applied to all personal energy shield and Sanctuary Dome HP pools."),
                CreateFloatSetting(
                    SettingSubShieldHpScale, 1.0f, 0.25f, 3.0f, 0.05f,
                    "aegis.setting.subshieldhpscale.name", "Submarine Shield HP Scale",
                    "aegis.setting.subshieldhpscale.tooltip", "Multiplier applied to all submarine and outpost hull shield HP pools."),
                CreateFloatSetting(
                    SettingSubShieldPowerScale, 1.0f, 0.25f, 3.0f, 0.05f,
                    "aegis.setting.subshieldpowerscale.name", "Submarine Shield Power Scale",
                    "aegis.setting.subshieldpowerscale.tooltip", "Multiplier applied to submarine shield idle and recharge electrical kW draw."),
                CreateFloatSetting(
                    SettingEmpDamageMultiplier, 3.5f, 1.0f, 8.0f, 0.25f,
                    "aegis.setting.empdamagemultiplier.name", "EMP Damage Multiplier",
                    "aegis.setting.empdamagemultiplier.tooltip", "Global multiplier applied to EMP damage dealt to standard energy shields."),
                CreateIntSetting(
                    SettingOuterEnvelopePaddingPx, 50, 20, 200, 10,
                    "aegis.setting.outerenvelopepaddingpx.name", "Outer Envelope Padding (px)",
                    "aegis.setting.outerenvelopepaddingpx.tooltip", "Distance in pixels that the conformal submarine shield envelope extends beyond the outer hull."),
                CreateIntSetting(
                    SettingCrushDepthBufferMeters, 500, 0, 1500, 50,
                    "aegis.setting.crushdepthbuffermeters.name", "Crush Depth Buffer (m)",
                    "aegis.setting.crushdepthbuffermeters.tooltip", "Base emergency depth buffer in meters in 360 mode (0.60x on Base Core, 1.00x on Heavy Core)."),
                CreateBoolSetting(
                    SettingAllowDouble360Stacking, false, SettingSyncMode.ServerAuthority, requireAdmin: true,
                    "aegis.setting.allowdouble360stacking.name", "Allow Double-360 Shield Stacking",
                    "aegis.setting.allowdouble360stacking.tooltip", "If enabled, wearing both a Helios-360 Belt and a Vanguard Phase Harness will allow both 360-degree personal shields to operate simultaneously."),
                CreateBoolSetting(
                    SettingShowSonarOverlay, true, SettingSyncMode.ClientPermissiveDesync, requireAdmin: false,
                    "aegis.setting.showsonaroverlay.name", "Show Shield Sonar Overlay",
                    "aegis.setting.showsonaroverlay.tooltip", "Draws live submarine shield arcs and charge health on navigation sonar monitors."),
                CreateFloatSetting(
                    SettingShieldVfxOpacity, 1.0f, 0.3f, 1.5f, 0.05f,
                    "aegis.setting.shieldvfxopacity.name", "Shield VFX Opacity",
                    "aegis.setting.shieldvfxopacity.tooltip", "Scales the visibility and brightness of personal, dome, and submarine shield visual overlays.",
                    SettingSyncMode.ClientPermissiveDesync, requireAdmin: false, FormatPercent),
                CreateFloatSetting(
                    SettingScreenBreakFlashIntensity, 1.0f, 0.0f, 1.0f, 0.05f,
                    "aegis.setting.screenbreakflashintensity.name", "Screen Break Flash Intensity",
                    "aegis.setting.screenbreakflashintensity.tooltip", "Controls the intensity of peripheral crimson/violet screen flashes when your shield collapses (0% disables flashes).",
                    SettingSyncMode.ClientPermissiveDesync, requireAdmin: false, FormatPercent),
                CreateFloatSetting(
                    SettingShieldAudioVolume, 1.0f, 0.0f, 1.5f, 0.05f,
                    "aegis.setting.shieldaudiovolume.name", "Shield Audio Volume",
                    "aegis.setting.shieldaudiovolume.tooltip", "Master volume multiplier for all Aegis shield impacts, toggles, alarms, and ambient hums.",
                    SettingSyncMode.ClientPermissiveDesync, requireAdmin: false, FormatPercent),
                CreateBoolSetting(
                    SettingEnableAmbientHum, true, SettingSyncMode.ClientPermissiveDesync, requireAdmin: false,
                    "aegis.setting.enableambienthum.name", "Enable Ambient Shield Hum",
                    "aegis.setting.enableambienthum.tooltip", "Plays subtle spatial looping hums near active submarine cores and Sanctuary Domes, plus low-shield warnings."),
                CreateBoolSetting(
                    SettingColorblindSafeMode, false, SettingSyncMode.ClientPermissiveDesync, requireAdmin: false,
                    "aegis.setting.colorblindsafemode.name", "Colorblind-Safe Shield Palette",
                    "aegis.setting.colorblindsafemode.tooltip", "Switches shield health states, EMP warnings, and HUD/sonar indicators to an Okabe-Ito deuteranopia/protanopia-safe palette."),
                CreateBoolSetting(
                    SettingShowNumericReadouts, false, SettingSyncMode.ClientPermissiveDesync, requireAdmin: false,
                    "aegis.setting.shownumericreadouts.name", "Show Numeric Shield HP Readouts",
                    "aegis.setting.shownumericreadouts.tooltip", "Displays raw HP numbers on personal shield strips, periscope bars, and consoles instead of Barotrauma-style visual bars (exact values always appear in hover tooltips)."),
                CreateBoolSetting(
                    SettingShowOverheadShieldBars, false, SettingSyncMode.ClientPermissiveDesync, requireAdmin: false,
                    "aegis.setting.showoverheadshieldbars.name", "Show Overhead Personal Shield Bars",
                    "aegis.setting.showoverheadshieldbars.tooltip", "Displays floating world-space shield progress bars above the controlled character in addition to the diegetic hardlight aura and personal HUD strip."),
                new AegisCycleStringSetting(
                    new Identifier(SettingPersonalShieldHudMode),
                    PersonalShieldHudModeUtil.ValueDockedCompact,
                    GetLocalizedOrFallback("aegis.setting.personalshieldhudmode.name", "Personal Shield HUD Mode"),
                    GetLocalizedOrFallback("aegis.setting.personalshieldhudmode.tooltip", "Controls how the personal shield HUD bar displays above your health bar: Docked Compact, Auto-Hide When Nominal, or Hidden (Hotkeys Only).")),
                personalToggle,
                turretToggle,
                vanguardDischarge
            };
        }

        private static FloatSetting CreateFloatSetting(
            string id, float defaultValue, float min, float max, float step,
            string nameTag, string nameFallback, string tipTag, string tipFallback,
            SettingSyncMode syncMode = SettingSyncMode.ServerAuthority,
            bool requireAdmin = true,
            Func<float, string>? labelFunc = null)
        {
            var setting = new FloatSetting(new Identifier(id), defaultValue, GetLocalizedOrFallback(nameTag, nameFallback))
            {
                ToolTip = GetLocalizedOrFallback(tipTag, tipFallback),
                Range = new Vector2(min, max),
                StepValue = step,
                UseSlider = true,
                ShowInUI = true,
                SyncMode = syncMode,
                LabelFunc = labelFunc ?? FormatMultiplier
            };
            if (requireAdmin)
            {
                setting.IsAllowedToSet = AllowServerAdminOrLocal;
            }
            return setting;
        }

        private static IntSetting CreateIntSetting(
            string id, int defaultValue, int min, int max, int step,
            string nameTag, string nameFallback, string tipTag, string tipFallback) =>
            new IntSetting(new Identifier(id), defaultValue, GetLocalizedOrFallback(nameTag, nameFallback))
            {
                ToolTip = GetLocalizedOrFallback(tipTag, tipFallback),
                Range = new Point(min, max),
                StepValue = step,
                ShowInUI = true,
                SyncMode = SettingSyncMode.ServerAuthority,
                IsAllowedToSet = AllowServerAdminOrLocal
            };

        private static BooleanSetting CreateBoolSetting(
            string id, bool defaultValue, SettingSyncMode syncMode, bool requireAdmin,
            string nameTag, string nameFallback, string tipTag, string tipFallback)
        {
            var setting = new BooleanSetting(new Identifier(id), defaultValue, GetLocalizedOrFallback(nameTag, nameFallback))
            {
                ToolTip = GetLocalizedOrFallback(tipTag, tipFallback),
                ShowInUI = true,
                SyncMode = syncMode
            };
            if (requireAdmin)
            {
                setting.IsAllowedToSet = AllowServerAdminOrLocal;
            }
            return setting;
        }

        /// <summary>
        /// Registers all 19 Aegis Energy Shields settings with Barotrauma's native <see cref="ISettingsService"/>.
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
            _settingShieldVfxOpacity = created[8] as FloatSetting;
            _settingScreenBreakFlashIntensity = created[9] as FloatSetting;
            _settingShieldAudioVolume = created[10] as FloatSetting;
            _settingEnableAmbientHum = created[11] as BooleanSetting;
            _settingColorblindSafeMode = created[12] as BooleanSetting;
            _settingShowNumericReadouts = created[13] as BooleanSetting;
            _settingShowOverheadShieldBars = created[14] as BooleanSetting;
            _settingPersonalShieldHudMode = created[15] as AegisCycleStringSetting;
            _settingPersonalShieldToggleKey = created[16] as AegisKeyBindSetting;
            _settingTurretShieldToggleKey = created[17] as AegisKeyBindSetting;
            _settingVanguardDischargeKey = created[18] as AegisKeyBindSetting;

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

            float personalHp = ReadNativeSetting(_settingPersonalHpScale, SettingPersonalShieldHpScale, defaults.PersonalShieldHpScale, static s => s.Value);
            float subHp = ReadNativeSetting(_settingSubHpScale, SettingSubShieldHpScale, defaults.SubShieldHpScale, static s => s.Value);
            float subPower = ReadNativeSetting(_settingSubPowerScale, SettingSubShieldPowerScale, defaults.SubShieldPowerScale, static s => s.Value);
            float empMult = ReadNativeSetting(_settingEmpMultiplier, SettingEmpDamageMultiplier, defaults.EmpDamageMultiplier, static s => s.Value);
            int outerPadding = ReadNativeSetting(_settingOuterPaddingPx, SettingOuterEnvelopePaddingPx, (int)defaults.OuterEnvelopePaddingPx, static s => s.Value);
            int crushBuffer = ReadNativeSetting(_settingCrushDepthBuffer, SettingCrushDepthBufferMeters, (int)defaults.CrushDepthBufferMeters, static s => s.Value);
            bool allowDouble360 = ReadNativeSetting(_settingAllowDouble360, SettingAllowDouble360Stacking, defaults.AllowDouble360Stacking, static s => s.Value);
            bool showSonar = ReadNativeSetting(_settingShowSonarOverlay, SettingShowSonarOverlay, defaults.ShowSonarOverlay, static s => s.Value);
            float vfxOpacity = ReadNativeSetting(_settingShieldVfxOpacity, SettingShieldVfxOpacity, defaults.ShieldVfxOpacity, static s => s.Value);
            float breakFlash = ReadNativeSetting(_settingScreenBreakFlashIntensity, SettingScreenBreakFlashIntensity, defaults.ScreenBreakFlashIntensity, static s => s.Value);
            float audioVolume = ReadNativeSetting(_settingShieldAudioVolume, SettingShieldAudioVolume, defaults.ShieldAudioVolume, static s => s.Value);
            bool enableAmbientHum = ReadNativeSetting(_settingEnableAmbientHum, SettingEnableAmbientHum, defaults.EnableAmbientHum, static s => s.Value);
            bool colorblindSafe = ReadNativeSetting(_settingColorblindSafeMode, SettingColorblindSafeMode, defaults.ColorblindSafeMode, static s => s.Value);
            bool showNumericReadouts = ReadNativeSetting(_settingShowNumericReadouts, SettingShowNumericReadouts, defaults.ShowNumericReadouts, static s => s.Value);
            bool showOverheadBars = ReadNativeSetting(_settingShowOverheadShieldBars, SettingShowOverheadShieldBars, defaults.ShowOverheadShieldBars, static s => s.Value);
            string hudModeRaw = ReadNativeSetting(_settingPersonalShieldHudMode, SettingPersonalShieldHudMode, PersonalShieldHudModeUtil.ValueDockedCompact, static s => s.Value);
            string toggleKeyRaw = ReadNativeSetting(_settingPersonalShieldToggleKey, SettingPersonalShieldToggleKey, defaults.PersonalShieldToggleKey, static s => s.Value);
            string turretToggleKeyRaw = ReadNativeSetting(_settingTurretShieldToggleKey, SettingTurretShieldToggleKey, defaults.TurretShieldToggleKey, static s => s.Value);
            string dischargeKeyRaw = ReadNativeSetting(_settingVanguardDischargeKey, SettingVanguardDischargeKey, defaults.VanguardDischargeKey, static s => s.Value);

            var target = Settings ?? (Settings = new ShieldModSettings());
            target.PersonalShieldHpScale = SanitizeFloat(personalHp, 1.0f, 0.25f, 3.0f);
            target.SubShieldHpScale = SanitizeFloat(subHp, 1.0f, 0.25f, 3.0f);
            target.SubShieldPowerScale = SanitizeFloat(subPower, 1.0f, 0.25f, 3.0f);
            target.EmpDamageMultiplier = SanitizeFloat(empMult, 3.5f, 1.0f, 8.0f);
            target.OuterEnvelopePaddingPx = Math.Clamp(outerPadding, 20, 200);
            target.CrushDepthBufferMeters = Math.Clamp(crushBuffer, 0, 1500);
            target.AllowDouble360Stacking = allowDouble360;
            target.ShowSonarOverlay = showSonar;
            target.ShieldVfxOpacity = SanitizeFloat(vfxOpacity, 1.0f, 0.3f, 1.5f);
            target.ScreenBreakFlashIntensity = SanitizeFloat(breakFlash, 1.0f, 0.0f, 1.0f);
            target.ShieldAudioVolume = SanitizeFloat(audioVolume, 1.0f, 0.0f, 1.5f);
            target.EnableAmbientHum = enableAmbientHum;
            target.ColorblindSafeMode = colorblindSafe;
            target.ShowNumericReadouts = showNumericReadouts;
            target.ShowOverheadShieldBars = showOverheadBars;
            target.PersonalShieldHudMode = PersonalShieldHudModeUtil.Parse(hudModeRaw);
            target.PersonalShieldToggleKey = AegisKeyBindSetting.NormalizeValue(toggleKeyRaw);
            target.TurretShieldToggleKey = AegisKeyBindSetting.NormalizeValue(turretToggleKeyRaw);
            target.VanguardDischargeKey = AegisKeyBindSetting.NormalizeValue(dischargeKeyRaw);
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
            return BuildSanitizedSettings(
                personalHpScale,
                subHpScale,
                subPowerScale,
                empMultiplier,
                outerPaddingPx,
                crushDepthBufferMeters,
                allowDouble360,
                showSonarOverlay,
                shieldVfxOpacity: 1.0f,
                screenBreakFlashIntensity: 1.0f,
                shieldAudioVolume: 1.0f,
                enableAmbientHum: true,
                colorblindSafeMode: false,
                showNumericReadouts: false,
                showOverheadShieldBars: false);
        }

        internal static ShieldModSettings BuildSanitizedSettings(
            float personalHpScale,
            float subHpScale,
            float subPowerScale,
            float empMultiplier,
            int outerPaddingPx,
            int crushDepthBufferMeters,
            bool allowDouble360,
            bool showSonarOverlay,
            float shieldVfxOpacity,
            float screenBreakFlashIntensity,
            float shieldAudioVolume,
            bool enableAmbientHum,
            bool colorblindSafeMode)
        {
            return BuildSanitizedSettings(
                personalHpScale,
                subHpScale,
                subPowerScale,
                empMultiplier,
                outerPaddingPx,
                crushDepthBufferMeters,
                allowDouble360,
                showSonarOverlay,
                shieldVfxOpacity,
                screenBreakFlashIntensity,
                shieldAudioVolume,
                enableAmbientHum,
                colorblindSafeMode,
                showNumericReadouts: false,
                showOverheadShieldBars: false);
        }

        internal static ShieldModSettings BuildSanitizedSettings(
            float personalHpScale,
            float subHpScale,
            float subPowerScale,
            float empMultiplier,
            int outerPaddingPx,
            int crushDepthBufferMeters,
            bool allowDouble360,
            bool showSonarOverlay,
            float shieldVfxOpacity,
            float screenBreakFlashIntensity,
            float shieldAudioVolume,
            bool enableAmbientHum,
            bool colorblindSafeMode,
            bool showNumericReadouts,
            bool showOverheadShieldBars)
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
                ShowSonarOverlay = showSonarOverlay,
                ShieldVfxOpacity = SanitizeFloat(shieldVfxOpacity, 1.0f, 0.3f, 1.5f),
                ScreenBreakFlashIntensity = SanitizeFloat(screenBreakFlashIntensity, 1.0f, 0.0f, 1.0f),
                ShieldAudioVolume = SanitizeFloat(shieldAudioVolume, 1.0f, 0.0f, 1.5f),
                EnableAmbientHum = enableAmbientHum,
                ColorblindSafeMode = colorblindSafeMode,
                ShowNumericReadouts = showNumericReadouts,
                ShowOverheadShieldBars = showOverheadShieldBars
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
            if (TryGet(item.Prefab.Identifier.Value, out def))
            {
                return true;
            }
            TurretAddonTier addonTier = ShieldStateStore.GetTurretAddonTier(item);
            if (addonTier != TurretAddonTier.None)
            {
                return TryGetTurretAddonDefinition(addonTier, out def);
            }
            return false;
        }

        /// <summary>
        /// Returns <c>true</c> if <paramref name="identifier"/> is one of the physical Holdable
        /// Bastion Turret Shield Retrofit Modules (<c>bastion_turret_module_small</c> or
        /// <c>bastion_turret_module_large</c>), outputting its corresponding <see cref="TurretAddonTier"/>.
        /// </summary>
        public static bool IsTurretShieldModuleIdentifier(string? identifier, out TurretAddonTier tier)
        {
            if (string.IsNullOrWhiteSpace(identifier))
            {
                tier = TurretAddonTier.None;
                return false;
            }
            if (identifier.Equals(IdTurretShieldModuleSmall, StringComparison.OrdinalIgnoreCase))
            {
                tier = TurretAddonTier.Small;
                return true;
            }
            if (identifier.Equals(IdTurretShieldModuleLarge, StringComparison.OrdinalIgnoreCase))
            {
                tier = TurretAddonTier.Large;
                return true;
            }
            tier = TurretAddonTier.None;
            return false;
        }

        /// <summary>Returns <c>true</c> when <paramref name="def"/> is a turret-mounted Bastion Shield Add-on definition.</summary>
        public static bool IsTurretAddonDefinition(ShieldDefinition? def)
        {
            if (def == null) { return false; }
            if (!string.IsNullOrEmpty(def.Mount) &&
                (def.Mount.Equals(MountTurretAddonSmall, StringComparison.OrdinalIgnoreCase) ||
                 def.Mount.Equals(MountTurretAddonLarge, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return !string.IsNullOrEmpty(def.Identifier) &&
                   (def.Identifier.Equals(IdTurretShieldAddonSmall, StringComparison.OrdinalIgnoreCase) ||
                    def.Identifier.Equals(IdTurretShieldAddonLarge, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Maps a <see cref="TurretAddonTier"/> to its runtime <see cref="ShieldDefinition"/> identifier.</summary>
        public static string GetTurretAddonDefinitionId(TurretAddonTier tier) => tier switch
        {
            TurretAddonTier.Small => IdTurretShieldAddonSmall,
            TurretAddonTier.Large => IdTurretShieldAddonLarge,
            _ => string.Empty
        };

        /// <summary>Maps a <see cref="TurretAddonTier"/> to its physical Holdable retrofit module item identifier.</summary>
        public static string GetTurretModuleItemId(TurretAddonTier tier) => tier switch
        {
            TurretAddonTier.Small => IdTurretShieldModuleSmall,
            TurretAddonTier.Large => IdTurretShieldModuleLarge,
            _ => string.Empty
        };

        /// <summary>Resolves the runtime <see cref="ShieldDefinition"/> for a turret-mounted Bastion shield tier.</summary>
        public static bool TryGetTurretAddonDefinition(TurretAddonTier tier, out ShieldDefinition def)
        {
            string id = GetTurretAddonDefinitionId(tier);
            if (string.IsNullOrEmpty(id))
            {
                def = null!;
                return false;
            }
            return TryGet(id, out def);
        }

        /// <summary>
        /// Pure testable weapon-turret classifier supporting all vanilla turrets, Home &amp; Harbor DLC turrets,
        /// and third-party modded turrets while excluding empty hardpoints, alien turrets, searchlights,
        /// plasma thrusters, depth charge tubes, wrecked turrets, and fixed zero-sweep launchers.
        /// </summary>
        public static bool TryClassifyWeaponTurret(
            bool hasTurretComponent,
            string? prefabIdentifier,
            string? swapIdentifier,
            bool hasTurretTag,
            bool hasSmallTag,
            bool hasLargeTag,
            bool hasExcludedTag,
            bool hasZeroSweep,
            bool canFire,
            out TurretAddonTier tier)
        {
            tier = TurretAddonTier.None;
            if (!hasTurretComponent || hasExcludedTag || hasZeroSweep || !canFire)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(prefabIdentifier) &&
                (prefabIdentifier.EndsWith("wrecked", StringComparison.OrdinalIgnoreCase) ||
                 prefabIdentifier.IndexOf("hardpoint", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 prefabIdentifier.Equals("searchlight", StringComparison.OrdinalIgnoreCase) ||
                 prefabIdentifier.Equals("plasmathruster", StringComparison.OrdinalIgnoreCase) ||
                 prefabIdentifier.Equals("depthchargetube", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            bool isLargeSwap = !string.IsNullOrWhiteSpace(swapIdentifier) &&
                               swapIdentifier.Equals("largeturret", StringComparison.OrdinalIgnoreCase);
            bool isBasicSwap = !string.IsNullOrWhiteSpace(swapIdentifier) &&
                               swapIdentifier.Equals("basicturret", StringComparison.OrdinalIgnoreCase);

            if (hasLargeTag || isLargeSwap)
            {
                tier = TurretAddonTier.Large;
                return true;
            }
            if (hasSmallTag || isBasicSwap || hasTurretTag)
            {
                tier = TurretAddonTier.Small;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Classifies an existing Barotrauma submarine weapon turret (<c>coilgun</c>, <c>chaingun</c>,
        /// <c>pulselaser</c>, <c>cuttinglaserturret</c>, <c>swarmlauncher</c>, <c>railgun</c>, <c>flakcannon</c>,
        /// <c>doublecoilgun</c>, <c>thalescannon</c>, <c>torpedolauncher</c>, and modded weapon turrets) as
        /// <see cref="TurretAddonTier.Small"/> or <see cref="TurretAddonTier.Large"/>, rejecting empty hardpoints,
        /// alien turrets, searchlights, engines, depth charge tubes, wrecked turrets, and fixed zero-sweep launchers.
        /// </summary>
        public static bool TryClassifyWeaponTurret(Item? item, out TurretAddonTier tier)
        {
            tier = TurretAddonTier.None;
            if (item == null || item.Removed || item.Prefab == null) { return false; }

            var turret = item.GetComponent<Turret>();
            if (turret == null) { return false; }

            bool hasExcludedTag =
                item.HasTag(TagHardpoint) ||
                item.HasTag(TagAlien) ||
                item.HasTag(TagSearchlight) ||
                item.HasTag(TagEngine) ||
                item.HasTag(TagDepthChargeLauncher) ||
                item.HasTag(TagBoardingLauncher) ||
                item.HasTag(TagShieldEmitter) ||
                item.HasTag(TagAegisSubShield);

            bool hasSmallTag = item.HasTag(TagSmallTurret);
            bool hasLargeTag = item.HasTag(TagLargeTurret);
            bool hasTurretTag = item.HasTag(TagTurret);

            string? prefabId = item.Prefab.Identifier.Value;
            string? swapId = item.Prefab.SwappableItem?.SwapIdentifier.Value;

            // Fixed tubes (e.g. depthchargetube with RotationLimits=(90,90)) have zero sweep;
            // allow (0,0) only when RotationLimits was not initialized in a lightweight synthetic test fixture.
            Vector2 limits = turret.RotationLimits;
            bool hasZeroSweep =
                float.IsFinite(limits.X) &&
                float.IsFinite(limits.Y) &&
                MathF.Abs(limits.Y - limits.X) < 1.0f &&
                (MathF.Abs(limits.X) > 0.01f || MathF.Abs(limits.Y) > 0.01f);

            bool canFire = turret.ProjectileCount > 0 || turret.LaunchWithoutProjectile;

            return TryClassifyWeaponTurret(
                hasTurretComponent: true,
                prefabIdentifier: prefabId,
                swapIdentifier: swapId,
                hasTurretTag: hasTurretTag,
                hasSmallTag: hasSmallTag,
                hasLargeTag: hasLargeTag,
                hasExcludedTag: hasExcludedTag,
                hasZeroSweep: hasZeroSweep,
                canFire: canFire,
                out tier);
        }

        internal static bool IsEmptyTurretHardpoint(Item? item)
        {
            if (item == null || item.Removed || item.Prefab == null) { return false; }
            if (item.HasTag(TagHardpoint)) { return true; }
            string? id = item.Prefab.Identifier.Value;
            return !string.IsNullOrEmpty(id) &&
                   id.IndexOf("hardpoint", StringComparison.OrdinalIgnoreCase) >= 0;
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
                if (appIdText.Contains(HomeAndHarborAppIdString, StringComparison.Ordinal))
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
            _lastMergedXmlPath = null;
            ResetClassificationSetsToDefaults();

            _settingsService = null;
            _settingPersonalHpScale = null;
            _settingSubHpScale = null;
            _settingSubPowerScale = null;
            _settingEmpMultiplier = null;
            _settingOuterPaddingPx = null;
            _settingCrushDepthBuffer = null;
            _settingAllowDouble360 = null;
            _settingShowSonarOverlay = null;
            _settingShieldVfxOpacity = null;
            _settingScreenBreakFlashIntensity = null;
            _settingShieldAudioVolume = null;
            _settingEnableAmbientHum = null;
            _settingColorblindSafeMode = null;
            _settingShowNumericReadouts = null;
            _settingShowOverheadShieldBars = null;
            AegisKeyBindSetting.DisposeAllUi();
            _settingPersonalShieldHudMode = null;
            _settingPersonalShieldToggleKey = null;
            _settingTurretShieldToggleKey = null;
            _settingVanguardDischargeKey = null;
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
                id.IndexOf("plasma", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ContainsEmpToken(id))
            {
                return true;
            }
            foreach (Identifier tagId in EnergyWeaponTagIdentifiers)
            {
                if (item.HasTag(tagId)) { return true; }
            }
            return false;
        }

        private static bool ContainsEmpToken(string id)
        {
            if (id.Length < 3) { return false; }
            if (id.StartsWith("empty", StringComparison.OrdinalIgnoreCase)) { return false; }
            return id.Equals("emp", StringComparison.OrdinalIgnoreCase) ||
                   id.StartsWith("emp_", StringComparison.OrdinalIgnoreCase) ||
                   id.StartsWith("empgrenade", StringComparison.OrdinalIgnoreCase) ||
                   id.EndsWith("_emp", StringComparison.OrdinalIgnoreCase) ||
                   id.IndexOf("_emp_", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Resolves finite, ordered Sanctuary Dome radius bounds (<c>minR &lt;= defaultR &lt;= maxR</c>)
        /// from <paramref name="def"/> (falling back to the registered <c>sanctuary_dome_projector</c> definition).
        /// Guarantees <c>maxR &gt;= minR</c> so callers never throw <see cref="ArgumentException"/> in <c>Math.Clamp</c>.
        /// </summary>
        public static void ResolveDomeRadiusBounds(
            ShieldDefinition? def,
            out float minR,
            out float maxR,
            out float defaultR)
        {
            ShieldDefinition? domeDef = def;
            if (domeDef == null)
            {
                TryGet(IdSanctuaryDome, out domeDef);
            }

            minR = domeDef != null && float.IsFinite(domeDef.MinRadiusPx) && domeDef.MinRadiusPx > 1f
                ? domeDef.MinRadiusPx
                : 100f;
            float rawMax = domeDef != null && float.IsFinite(domeDef.MaxRadiusPx) && domeDef.MaxRadiusPx > 1f
                ? domeDef.MaxRadiusPx
                : 280f;
            maxR = Math.Max(minR, rawMax);

            float rawDefault = domeDef != null && float.IsFinite(domeDef.RadiusPx) && domeDef.RadiusPx > 1f
                ? domeDef.RadiusPx
                : (float.IsFinite(GlobalRules.SanctuaryDomeRadiusPx) && GlobalRules.SanctuaryDomeRadiusPx > 1f
                    ? GlobalRules.SanctuaryDomeRadiusPx
                    : 180f);
            defaultR = Math.Clamp(rawDefault, minR, maxR);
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
            ShieldDefinition? def,
            bool hasFulguriumCell = false,
            int capacityUpgradeLevel = 0,
            int itemQuality = 0)
        {
            if (def == null) { return 10f; }
            float baseHp = float.IsFinite(def.MaxHp) ? Math.Max(0f, def.MaxHp) : 10f;
            float rawScale = def.IsPersonal ? Settings.PersonalShieldHpScale : Settings.SubShieldHpScale;
            float baseScale = float.IsFinite(rawScale) ? Math.Max(0.1f, rawScale) : 1.0f;
            float hp = baseHp * baseScale;
            if (hasFulguriumCell && float.IsFinite(GlobalRules.FulguriumHpMultiplier) && GlobalRules.FulguriumHpMultiplier > 1.0f)
            {
                hp *= GlobalRules.FulguriumHpMultiplier;
            }
            if (capacityUpgradeLevel > 0)
            {
                float capBonus = float.IsFinite(GlobalRules.UpgradeCapacityBonusPerLevel)
                    ? Math.Max(0f, GlobalRules.UpgradeCapacityBonusPerLevel)
                    : 0f;
                hp *= 1f + (capBonus * capacityUpgradeLevel);
            }
            // Personal shields & deployables scale HP by +8%/+16%/+24%; submarine shields & turret add-ons
            // scale modestly by +5%/+10%/+15%, stacking multiplicatively with Outpost Shipyard capacity upgrades.
            if (itemQuality > 0)
            {
                hp *= def.IsSubmarine
                    ? ShieldMath.SubmarineQualityMultiplier(itemQuality)
                    : ShieldMath.QualityMultiplier(itemQuality);
            }
            return float.IsFinite(hp) ? Math.Max(10f, hp) : 10f;
        }

        /// <summary>
        /// Resolves the effective crafted Quality tier [0..3] for a tracked runtime shield state:
        /// returns <see cref="ShieldRuntimeState.TurretAddonQuality"/> for turret-mounted Bastion add-ons,
        /// otherwise clamps the underlying <see cref="Item.Quality"/> into [0..3].
        /// </summary>
        public static int GetEffectiveQuality(ShieldRuntimeState? state)
        {
            if (state == null) { return 0; }
            return state.IsTurretAddon
                ? Math.Clamp(state.TurretAddonQuality, 0, 3)
                : Math.Clamp(state.Item?.Quality ?? 0, 0, 3);
        }

        public static float GetEffectiveEmpMultiplier(ShieldDefinition? def)
        {
            if (def == null) { return 1.0f; }
            float baseEmp = float.IsFinite(def.EmpMultiplier) ? Math.Max(0.05f, def.EmpMultiplier) : 1.0f;
            float defaultEmp = float.IsFinite(GlobalRules.DefaultEmpDamageMultiplier) ? GlobalRules.DefaultEmpDamageMultiplier : 3.5f;
            float settingEmp = float.IsFinite(Settings.EmpDamageMultiplier) ? Math.Max(0.1f, Settings.EmpDamageMultiplier) : defaultEmp;
            // Preserve EMP-hardened shields (e.g. Phase-Null EmpMultiplier < 1.0) proportionally to settings
            float ratio = defaultEmp > 0.01f ? (settingEmp / defaultEmp) : 1.0f;
            float result = baseEmp * ratio;
            return float.IsFinite(result) ? Math.Max(0.1f, result) : 1.0f;
        }

        public static Color ParseHexColor(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) { return fallback; }
            ReadOnlySpan<char> s = hex.AsSpan().Trim();
            if (s.Length > 0 && s[0] == '#') { s = s.Slice(1); }
            if ((s.Length == 6 || s.Length == 8) &&
                byte.TryParse(s.Slice(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
                byte.TryParse(s.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
                byte.TryParse(s.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
            {
                if (s.Length == 6) { return new Color(r, g, b, (byte)255); }
                if (byte.TryParse(s.Slice(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a))
                {
                    return new Color(r, g, b, a);
                }
            }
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

        private static string FormatPercent(float value)
        {
            return float.IsFinite(value) ? $"{MathF.Round(value * 100f):0}%" : "100%";
        }

        private static LocalizedString GetLocalizedOrFallback(string tag, string englishFallback)
        {
            try
            {
                LocalizedString localized = TextManager.Get(tag).Fallback(englishFallback);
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

        private static TValue ReadNativeSetting<TSetting, TValue>(
            TSetting? cached,
            string identifier,
            TValue fallback,
            Func<TSetting, TValue> getValue) where TSetting : class, ISetting
        {
            try
            {
                TSetting? setting = cached ?? _settingsService?.RetrieveSetting<TSetting>(new Identifier(identifier));
                if (setting != null)
                {
                    return getValue(setting);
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
                IdleBatteryDrainPerSec = 0.40f,
                RechargeBatteryCostPerHp = 0.25f,
                ImpactBatteryCostPerHp = 0.05f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                BashChargeCostFraction = 0.15f,
                AutoActivateOnAim = true,
                AimMoveSpeedMultiplier = 0.85f,
                InterferencePriority = 0,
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
                IdleBatteryDrainPerSec = 0.25f,
                RechargeBatteryCostPerHp = 0.25f,
                ImpactBatteryCostPerHp = 0.05f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                InterferencePriority = 1,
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
                IdleBatteryDrainPerSec = 0.40f,
                RechargeBatteryCostPerHp = 0.20f,
                ImpactBatteryCostPerHp = 0.04f,
                IdlePowerConsumptionKw = 180f,
                MaxRechargePowerKw = 450f,
                ActiveWearPerSec = 0.05f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                CreatureSlowFactor = 0.55f,
                CreaturePushForce = 18.0f,
                InterferencePriority = 0,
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
                IdleBatteryDrainPerSec = 0.35f,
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
                ShieldColor = new Color(255, 165, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisProsthetic,
                Category = ShieldCategory.PersonalDirectional,
                Slot = "LeftHandProsthetic,RightHandProsthetic",
                MaxHp = 180f,
                ArcWidthDegrees = 140f,
                RadiusPx = 125f,
                OneWayFriendlyFire = true,
                ImmobilizeWhileProjecting = false,
                AimMoveSpeedMultiplier = 0.60f,
                ProjectionRampUpSec = 0.35f,
                ProtectAlliesInArc = true,
                RechargeDelay = 5.0f,
                CollapseLockout = 8.5f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 16f,
                IdleBatteryDrainPerSec = 0.40f,
                RechargeBatteryCostPerHp = 0.20f,
                ImpactBatteryCostPerHp = 0.04f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                AutoActivateOnAim = true,
                InterferencePriority = 0,
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisCombatDivingSuit,
                Category = ShieldCategory.Personal360,
                Slot = "OuterClothes",
                MaxHp = 140f,
                ArcWidthDegrees = 360f,
                RechargeDelay = 5.0f,
                CollapseLockout = 9.0f,
                EmpLockoutDuration = 7.5f,
                RechargeRate = 16.0f,
                IdleBatteryDrainPerSec = 0.28f,
                RechargeBatteryCostPerHp = 0.22f,
                ImpactBatteryCostPerHp = 0.04f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                EmergencyPressureProtectionMeters = 6000f,
                UnderwaterSealed = true,
                InterferencePriority = 2,
                ShieldColor = new Color(126, 242, 255, 255),
                LowColor = new Color(255, 158, 61, 255),
                CollapseColor = new Color(255, 59, 78, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdAegisAbyssDivingSuit,
                Category = ShieldCategory.Personal360,
                Slot = "OuterClothes",
                MaxHp = 220f,
                ArcWidthDegrees = 360f,
                FrontArcDegrees = 180f,
                FrontEfficiencyMultiplier = 0.75f,
                RechargeDelay = 5.5f,
                CollapseLockout = 10.0f,
                EmpLockoutDuration = 6.0f,
                RechargeRate = 20.0f,
                IdleBatteryDrainPerSec = 0.32f,
                RechargeBatteryCostPerHp = 0.20f,
                ImpactBatteryCostPerHp = 0.04f,
                EmpMultiplier = 2.75f,
                EnergyMultiplier = 1.5f,
                EmergencyPressureProtectionMeters = 7000f,
                UnderwaterSealed = true,
                InterferencePriority = 2,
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
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                BufferCrushDepth = true,
                CrushDepthBufferScale = 0.60f,
                CrushDrainPerSecAtMaxDepth = 75f,
                SupportsOvercharge = true,
                SupportsFocusMode = true,
                FocusArcWidthDeg = 30f,
                FocusDamageMultiplier = 0.50f,
                FocusPowerMultiplier = 0.65f,
                FocusKnockbackBonus = 0.50f,
                ConditionWearPer100Dmg = 0.6f,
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
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = true,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.5f,
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubEmitterLarge,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "HardpointLarge",
                DefaultEnabled = false,
                ActiveWearPerSec = 0.04f,
                MaxHp = 1600f,
                RadiusPx = 500f,
                ArcWidthDegrees = 105f,
                DefaultSweepDegrees = 180f,
                RechargeDelay = 4.0f,
                CollapseLockout = 9.0f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 40f,
                IdlePowerConsumptionKw = 750f,
                MaxRechargePowerKw = 1800f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = true,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.45f,
                ShieldColor = new Color(126, 242, 255, 255)
            });

            // Turret-Mounted Bastion Shield Emitter Add-on — Small (bolted onto existing small/single weapon turrets)
            AddDef(new ShieldDefinition
            {
                Identifier = IdTurretShieldAddonSmall,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = MountTurretAddonSmall,
                DefaultEnabled = false,
                ActiveWearPerSec = 0.05f,
                MaxHp = 550f,
                RadiusPx = 320f,
                ArcWidthDegrees = 75f,
                DefaultSweepDegrees = 180f,
                RechargeDelay = 4.0f,
                CollapseLockout = 9.0f,
                EmpLockoutDuration = 8.0f,
                RechargeRate = 22f,
                IdlePowerConsumptionKw = 400f,
                MaxRechargePowerKw = 450f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = true,
                SupportsFixedMode = false,
                SupportsOvercharge = false,
                SupportsFocusMode = false,
                ConditionWearPer100Dmg = 0.50f,
                ShieldColor = new Color(126, 242, 255, 255)
            });

            // Turret-Mounted Bastion Shield Emitter Add-on — Heavy (bolted onto existing heavy/large weapon turrets)
            AddDef(new ShieldDefinition
            {
                Identifier = IdTurretShieldAddonLarge,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = MountTurretAddonLarge,
                DefaultEnabled = false,
                ActiveWearPerSec = 0.08f,
                MaxHp = 1050f,
                RadiusPx = 440f,
                ArcWidthDegrees = 90f,
                DefaultSweepDegrees = 180f,
                RechargeDelay = 4.5f,
                CollapseLockout = 10.0f,
                EmpLockoutDuration = 9.0f,
                RechargeRate = 32f,
                IdlePowerConsumptionKw = 700f,
                MaxRechargePowerKw = 550f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = true,
                SupportsFixedMode = false,
                SupportsOvercharge = false,
                SupportsFocusMode = false,
                ConditionWearPer100Dmg = 0.45f,
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubRetrofitSmall,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "ExteriorRetrofit",
                DefaultEnabled = true,
                ActiveWearPerSec = 0.05f,
                MaxHp = 650f,
                RadiusPx = 300f,
                ArcWidthDegrees = 90f,
                DefaultSweepDegrees = 90f,
                RechargeDelay = 4.0f,
                CollapseLockout = 8.5f,
                EmpLockoutDuration = 7.5f,
                RechargeRate = 18f,
                IdlePowerConsumptionKw = 550f,
                MaxRechargePowerKw = 1200f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = false,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.65f,
                ShieldColor = new Color(126, 242, 255, 255)
            });

            AddDef(new ShieldDefinition
            {
                Identifier = IdSubRetrofitLarge,
                Category = ShieldCategory.SubmarineDirectional,
                Mount = "ExteriorRetrofit",
                DefaultEnabled = true,
                ActiveWearPerSec = 0.05f,
                MaxHp = 1250f,
                RadiusPx = 440f,
                ArcWidthDegrees = 100f,
                DefaultSweepDegrees = 100f,
                RechargeDelay = 4.5f,
                CollapseLockout = 9.5f,
                EmpLockoutDuration = 8.5f,
                RechargeRate = 32f,
                IdlePowerConsumptionKw = 950f,
                MaxRechargePowerKw = 1950f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                SupportsSteering = false,
                SupportsFixedMode = false,
                SupportsOvercharge = true,
                ConditionWearPer100Dmg = 0.55f,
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
                ActiveBurstPowerMinKw = 1000f,
                ActiveBurstPowerMaxKw = 2000f,
                MaxRechargePowerKw = 2000f,
                EmpMultiplier = 3.5f,
                EnergyMultiplier = 1.5f,
                ConditionWearPerSecActive = 1.6f,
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
                ArcWidthDegrees = 360f,
                RechargeDelay = 4.5f,
                CollapseLockout = 10.0f,
                EmpLockoutDuration = 3.0f,
                RechargeRate = 40f,
                IdlePowerConsumptionKw = 2400f,
                MaxRechargePowerKw = 2800f,
                EmpMultiplier = 0.45f,
                EmpChargeConversionRatio = 0.15f,
                EnergyMultiplier = 0.50f,
                BufferCrushDepth = true,
                CrushDepthBufferScale = 1.00f,
                CrushDrainPerSecAtMaxDepth = 90f,
                SupportsOvercharge = true,
                SupportsFocusMode = true,
                FocusArcWidthDeg = 30f,
                FocusDamageMultiplier = 0.50f,
                FocusPowerMultiplier = 0.65f,
                FocusKnockbackBonus = 0.50f,
                ConditionWearPer100Dmg = 0.5f,
                ShieldColor = new Color(255, 165, 255, 255)
            });
        }

        private static void RegisterBuiltInSounds()
        {
            AddSound("SubActiveHum", "Content/Items/Alien/ALIEN_gravitySphereLoop.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorContainmentLoop.ogg", 0.5f, 900f, true);
            AddSound("PersonalDomeHum", "Content/Items/Alien/ALIEN_artifactHolderLoop.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorLoop.ogg", 0.35f, 350f, true);
            AddSound("ActivateToggle", "Content/Items/Alien/AlienDoorOpen1.ogg;Content/Items/Button/Switch1.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_cuttingLaserChargeUp1.ogg", 0.7f, 500f, false);
            AddSound("HitLight", "Content/Items/Alien/DAMAGE_guardianPodImpact1.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact2.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact3.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact4.ogg;Content/Items/Alien/DAMAGE_guardianPodImpact5.ogg", "", 0.85f, 800f, false);
            AddSound("HitHeavy", "Content/Items/Alien/AlienCoil1.ogg;Content/Items/Alien/AlienCoil2.ogg;Content/Items/Alien/AlienCoil3.ogg;Content/Sounds/Damage/HitArmor1.ogg;Content/Sounds/Damage/HitArmor2.ogg;Content/Sounds/Damage/HitArmor3.ogg;Content/Sounds/Damage/HitArmor4.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire1.ogg;%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire2.ogg;%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire3.ogg", 1.0f, 2500f, false);
            AddSound("Collapse", "Content/Sounds/Damage/ArmorBreak1.ogg;Content/Sounds/Damage/ArmorBreak2.ogg;Content/Sounds/Damage/ArmorBreak3.ogg;Content/Sounds/Damage/ArmorBreak4.ogg;Content/Items/Electricity/MACHINERY_zap_EMP_1.ogg;Content/Items/Electricity/MACHINERY_zap_EMP_2.ogg;Content/Items/Electricity/MACHINERY_zap_EMP_3.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorBlackHoleEvaporated.ogg", 1.0f, 1800f, false);
            AddSound("EmpDisrupt", "Content/Items/Weapons/Emp.ogg;Content/Items/Electricity/MACHINERY_zap1.ogg;Content/Items/Electricity/MACHINERY_zap2.ogg;Content/Items/Electricity/MACHINERY_zap3.ogg", "%ModDir:homeandharbor%/Content/Items/Sounds/MACHINERY_singularityReactorStabilizerDamagedLoop.ogg", 0.9f, 1200f, false);
            AddSound("KineticDischarge", "Content/Items/Weapons/WEAPONS_electricalDischarge1.ogg;Content/Items/Weapons/WEAPONS_electricalDischarge2.ogg;Content/Items/Weapons/StunBaton1.ogg;Content/Items/Weapons/StunBaton2.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_chaosBazookaShot.ogg", 0.9f, 1000f, false);
            AddSound("RechargeFull", "Content/Items/Alien/AlienButton.ogg;Content/Items/Reactor/ReactorTemperatureBoostUp.ogg", "%ModDir:homeandharbor%/Content/Items/Prosthetics/OTHER_prostheticToolSwitch.ogg", 0.6f, 450f, false);
            AddSound("LowShieldAlarm", "Content/Items/AlarmBuzzerLoop.ogg;Content/Items/Reactor/ReactorOverheatAlarm.ogg", "", 0.4f, 1200f, true);
            AddSound("EnergyBladeSlash", "Content/Items/Weapons/StunBaton1.ogg;Content/Items/Weapons/StunBaton2.ogg;Content/Items/Weapons/StunBaton3.ogg;Content/Items/Weapons/StunBaton4.ogg;Content/Items/Weapons/WEAPONS_electricalDischarge1.ogg", "", 0.85f, 750f, false);
            AddSound("EnergyBladeIgnite", "Content/Items/Weapons/WEAPONS_chargeUp.ogg;Content/Items/Tools/FlareIgnite.ogg", "", 0.42f, 450f, false);
            AddSound("EnergyBladeCrackle", "Content/Items/Electricity/Zap1.ogg;Content/Items/Electricity/Zap2.ogg;Content/Items/Electricity/Zap3.ogg;Content/Items/Electricity/Zap4.ogg;Content/Items/Electricity/Zap5.ogg", "", 0.26f, 350f, false);
            AddSound("ArcDisruptorFire", "Content/Items/Weapons/WEAPONS_electricalDischarge1.ogg;Content/Items/Weapons/WEAPONS_electricalDischarge2.ogg;Content/Items/Weapons/Emp.ogg", "%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire1.ogg;%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire2.ogg;%ModDir:homeandharbor%/Content/Items/Weapons/Sounds/WEAPON_arcCannonFire3.ogg", 0.95f, 1400f, false);
            AddSound("BucklerDeploy", "Content/Items/Weapons/WEAPONS_chargeUp.ogg;Content/Items/Alien/AlienDoorOpen1.ogg", "", 0.48f, 400f, false);
            AddSound("BucklerRetract", "Content/Items/Button/Switch1.ogg;Content/Items/Alien/AlienButton.ogg", "", 0.40f, 350f, false);
            AddSound("BreachSealClamp", "Content/Items/Alien/AlienDoorOpen1.ogg;Content/Items/Electricity/Zap1.ogg", "", 0.62f, 700f, false);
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
            return raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        private static void AddDef(ShieldDefinition def)
        {
            Definitions[def.Identifier] = def;
        }

        internal static bool TryMergeFromXml(string xmlPath)
        {
            if (string.IsNullOrWhiteSpace(xmlPath) || !File.Exists(xmlPath))
            {
                return false;
            }

            try
            {
                XDocument doc = XDocument.Load(xmlPath);
                if (doc.Root == null) { return false; }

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
                    GlobalRules.UpgradeHardeningReductionPerLevel = GetFloatAttr(rulesEl, GlobalRules.UpgradeHardeningReductionPerLevel, "UpgradeHardeningReductionPerLevel");
                    GlobalRules.UnderwaterEnergyMultiplier = GetFloatAttr(rulesEl, GlobalRules.UnderwaterEnergyMultiplier, "UnderwaterEnergyMultiplier");

                    MergeCsvIntoSet(GetAttr(rulesEl, "BypassedAfflictions"), BypassedAfflictionIds);
                    MergeCsvIntoSet(GetAttr(rulesEl, "EnergyAfflictions"), EnergyAfflictionIds);
                    MergeCsvIntoSet(GetAttr(rulesEl, "EnergyWeaponTags"), EnergyWeaponTagSet);
                    RebuildEnergyWeaponTagIdentifiers();
                }

                // 2. Parse <PersonalShields> & <SubmarineShields> <Shield> entries
                int shieldsParsed = 0;
                foreach (XElement el in doc.Root.Descendants())
                {
                    if (!el.Name.LocalName.Equals("Shield", StringComparison.OrdinalIgnoreCase)) { continue; }
                    string? id = GetAttr(el, "identifier", "id");
                    if (string.IsNullOrWhiteSpace(id)) { continue; }
                    shieldsParsed++;

                    bool inSubSection = el.Parent != null &&
                        el.Parent.Name.LocalName.Equals("SubmarineShields", StringComparison.OrdinalIgnoreCase);

                    bool isNewDef = !Definitions.TryGetValue(id, out var def);
                    if (isNewDef || def == null)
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

                    def.EmpMultiplier = GetFloatAttr(el, def.EmpMultiplier, "empMultiplier");
                    def.EnergyMultiplier = GetFloatAttr(el, def.EnergyMultiplier, "energyMultiplier");
                    def.EmpChargeConversionRatio = GetFloatAttr(el, def.EmpChargeConversionRatio, "empChargeConversionRatio");
                    def.FrontArcDegrees = GetFloatAttr(el, def.FrontArcDegrees, "frontBoostArcDeg", "frontArcDegrees");
                    def.FrontEfficiencyMultiplier = GetFloatAttr(el, def.FrontEfficiencyMultiplier, "frontDrainMultiplier", "frontEfficiencyMultiplier");

                    def.BufferCrushDepth = GetBoolAttr(el, def.BufferCrushDepth, "bufferCrushDepth");
                    def.CrushDepthBufferScale = GetFloatAttr(el, def.CrushDepthBufferScale, "crushDepthBufferScale");
                    def.CrushDrainPerSecAtMaxDepth = GetFloatAttr(el, def.CrushDrainPerSecAtMaxDepth, "crushDrainPerSecAtMaxDepth", "crushDepthDrainPerSec");
                    def.EmergencyPressureProtectionMeters = GetFloatAttr(el, def.EmergencyPressureProtectionMeters, "emergencyPressureDepthMeters");
                    def.UnderwaterSealed = GetBoolAttr(el, def.UnderwaterSealed, "underwaterSealed");
                    def.FloodReduction = GetFloatAttr(el, def.FloodReduction, "floodReduction");
                    def.MaxSealedBreaches = Math.Max(0, (int)Math.Round(GetFloatAttr(el, def.MaxSealedBreaches, "maxSealedBreaches")));
                    string? sameRoomRaw = GetAttr(el, "sameRoomOnly");
                    if (sameRoomRaw != null)
                    {
                        def.SameRoomOnly = GetBoolAttr(el, def.SameRoomOnly, "sameRoomOnly");
                    }
                    else if (isNewDef && def.Category == ShieldCategory.SubmarineBreachSeal)
                    {
                        def.SameRoomOnly = GlobalRules.BreachSealSameRoomOnly;
                    }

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
                    def.AimMoveSpeedMultiplier = Math.Clamp(
                        GetFloatAttr(el, def.AimMoveSpeedMultiplier, "aimMoveSpeedMultiplier", "moveSpeedMultiplierWhileProjecting"),
                        0f, 1.0f);
                    def.ProjectionRampUpSec = Math.Clamp(
                        GetFloatAttr(el, def.ProjectionRampUpSec, "projectionRampUpSec"),
                        0f, 10.0f);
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
                        def.ShieldColor = ParseHexColor(colorHex, def.ShieldColor);
                    }
                    def.LowColor = ParseHexColor(GetAttr(el, "lowColor"), def.LowColor);
                    def.CollapseColor = ParseHexColor(GetAttr(el, "collapseColor"), def.CollapseColor);
                }

                // 3. Parse <Sounds> (preserving existing sound fields on omitted attributes)
                foreach (XElement soundEl in doc.Root.Descendants())
                {
                    if (!soundEl.Name.LocalName.Equals("Sound", StringComparison.OrdinalIgnoreCase)) { continue; }
                    string? ev = GetAttr(soundEl, "event");
                    if (string.IsNullOrWhiteSpace(ev)) { continue; }

                    if (!SoundDefs.TryGetValue(ev, out var soundDef))
                    {
                        soundDef = new ShieldSoundDefinition { EventName = ev };
                        SoundDefs[ev] = soundDef;
                    }

                    string? vanillaRaw = GetAttr(soundEl, "vanilla");
                    if (vanillaRaw != null) { soundDef.VanillaPaths = SplitSemicolon(vanillaRaw); }
                    string? dlcRaw = GetAttr(soundEl, "dlc");
                    if (dlcRaw != null) { soundDef.DlcPaths = SplitSemicolon(dlcRaw); }
                    soundDef.Gain = GetFloatAttr(soundEl, soundDef.Gain, "gain");
                    soundDef.Range = GetFloatAttr(soundEl, soundDef.Range, "range");
                    soundDef.Loop = GetBoolAttr(soundEl, soundDef.Loop, "loop");
                }

                if (shieldsParsed <= 0)
                {
                    return false;
                }

                _lastMergedXmlPath = xmlPath;
                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"Failed parsing ShieldDefinitions.xml (using built-in defaults): {ex.Message}");
                return false;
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
            foreach (string part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                target.Add(part);
            }
        }

        private static string? GetAttr(XElement? el, string name)
        {
            if (el == null) { return null; }
            XAttribute? exact = el.Attribute(name);
            if (exact != null) { return exact.Value; }
            foreach (XAttribute attr in el.Attributes())
            {
                if (attr.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return attr.Value;
                }
            }
            return null;
        }

        private static string? GetAttr(XElement? el, string primary, string alias1)
            => GetAttr(el, primary) ?? GetAttr(el, alias1);

        private static string? GetAttr(XElement? el, string primary, string alias1, string alias2)
            => GetAttr(el, primary) ?? GetAttr(el, alias1) ?? GetAttr(el, alias2);

        private static float ParseFloatOrFallback(string? raw, float fallback)
        {
            if (!string.IsNullOrWhiteSpace(raw) &&
                float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
                float.IsFinite(parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static float GetFloatAttr(XElement el, float fallback, string name)
            => ParseFloatOrFallback(GetAttr(el, name), fallback);

        private static float GetFloatAttr(XElement el, float fallback, string primary, string alias1)
            => ParseFloatOrFallback(GetAttr(el, primary, alias1), fallback);

        private static float GetFloatAttr(XElement el, float fallback, string primary, string alias1, string alias2)
            => ParseFloatOrFallback(GetAttr(el, primary, alias1, alias2), fallback);

        private static bool ParseBoolOrFallback(string? raw, bool fallback)
        {
            if (!string.IsNullOrWhiteSpace(raw) && bool.TryParse(raw, out bool parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static bool GetBoolAttr(XElement el, bool fallback, string name)
            => ParseBoolOrFallback(GetAttr(el, name), fallback);

        private static bool GetBoolAttr(XElement el, bool fallback, string primary, string alias1)
            => ParseBoolOrFallback(GetAttr(el, primary, alias1), fallback);
    }
}

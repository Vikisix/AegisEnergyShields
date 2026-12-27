using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields
{
    /// <summary>
    /// Native <see cref="Barotrauma.Plugins.IGameNetwork"/> packet opcodes for Aegis Energy Shields v2.0.
    /// Registered via <c>AegisServices.GameNetwork.RegisterNetworkHeaders&lt;AegisNetHeader&gt;()</c>.
    /// </summary>
    public enum AegisNetHeader : byte
    {
        StateBatch = 0,
        Hit = 1,
        Break = 2,
        Discharge = 3,
        Control = 4,
        RequestSync = 5,
        CyberArc = 6
    }

    /// <summary>
    /// Per-shield wire telemetry record serialized inside <see cref="AegisStateBatchPacket"/>.
    /// Uses <see cref="byte"/> for <see cref="CapPctQuant"/> (<c>255</c> = no capacitor, <c>0..100</c> = percent)
    /// because Barotrauma's <see cref="INetSerializableStruct"/> serializer does not support <see cref="sbyte"/>.
    /// </summary>
    public struct AegisShieldStateRecord : INetSerializableStruct
    {
        public const byte NoCapacitorByte = 255;

        /// <summary>Bits 12..13 of <see cref="Flags"/> carry the 2-bit <see cref="CharacterTeamType"/> for DeployableDome sync (0=unset, 1=Team1, 2=Team2, 3=FriendlyNPC).</summary>
        public const ushort FlagOwnerTeamShift = ShieldRuntimeState.FlagOwnerTeamShift;
        public const ushort FlagOwnerTeamMask = ShieldRuntimeState.FlagOwnerTeamMask;

        /// <summary>Bits 14..15 of <see cref="Flags"/> carry the 2-bit <see cref="TurretAddonTier"/> for turret-mounted Bastion shield retrofits (0=None, 1=Small, 2=Large).</summary>
        public const int FlagTurretAddonShift = ShieldRuntimeState.FlagTurretAddonShift;
        public const ushort FlagTurretAddonMask = ShieldRuntimeState.FlagTurretAddonMask;

        /// <summary>Bits 1 (LSB) and 3 (MSB) of <see cref="Flags"/> carry the 2-bit crafted <see cref="ShieldRuntimeState.TurretAddonQuality"/> (0..3).</summary>
        public const int FlagTurretAddonQualityLoBit = ShieldRuntimeState.FlagTurretAddonQualityLoBit;
        public const int FlagTurretAddonQualityHiBit = ShieldRuntimeState.FlagTurretAddonQualityHiBit;
        public const ushort FlagTurretAddonQualityMask = ShieldRuntimeState.FlagTurretAddonQualityMask;

        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public float Hp;

        [NetworkSerialize]
        public float MaxHp;

        [NetworkSerialize]
        public ushort Flags;

        [NetworkSerialize]
        public byte AngleQuant;

        [NetworkSerialize]
        public byte PhaseQuant;

        [NetworkSerialize]
        public ushort PowerKwQuant;

        [NetworkSerialize]
        public byte CapPctQuant;

        [NetworkSerialize]
        public byte RechargePctQuant;

        /// <summary>Quantized turret mount outward center bearing (0 = unset/fallback, 1..252 = [0, 360) deg exact at 30°/90° steps).</summary>
        [NetworkSerialize]
        public byte MountCenterQuant;

        /// <summary>Quantized turret mount total sweep width (0 = unset/fallback, 7..252 = [10, 360] deg exact at 10°/160°/180°/360°).</summary>
        [NetworkSerialize]
        public byte MountSweepQuant;

        /// <summary>Remaining collapse lockout timer in tenths of a second (0 = none, max 6553.5 s).</summary>
        [NetworkSerialize]
        public ushort LockoutTenths;

        /// <summary>Remaining EMP disruption lockout timer in tenths of a second (0 = none, max 6553.5 s).</summary>
        [NetworkSerialize]
        public ushort EmpLockoutTenths;

        private const int MountAngleSteps = 252; // 252 / 360 = 0.7 exact for all multiples of 10° (0, 90, 160, 180, 270, 360)

        public static ushort PackOwnerTeamFlags(
            ushort baseFlags,
            CharacterTeamType ownerTeam,
            bool hasExplicitOwnerTeam = true)
        {
            ushort cleared = (ushort)(baseFlags & ~FlagOwnerTeamMask);
            return (ushort)(cleared | ShieldRuntimeState.EncodeOwnerTeamBits(ownerTeam, hasExplicitOwnerTeam));
        }

        public static CharacterTeamType DecodeOwnerTeam(ushort flags, out bool hasExplicitOwnerTeam)
        {
            hasExplicitOwnerTeam = ShieldRuntimeState.TryDecodeOwnerTeamBits(flags, out CharacterTeamType team);
            return team;
        }

        public static CharacterTeamType DecodeOwnerTeam(ushort flags) => DecodeOwnerTeam(flags, out _);

        public static ushort PackTurretAddonFlags(ushort baseFlags, TurretAddonTier tier)
        {
            ushort cleared = (ushort)(baseFlags & ~FlagTurretAddonMask);
            return (ushort)(cleared | ShieldRuntimeState.EncodeTurretAddonBits(tier));
        }

        public static TurretAddonTier DecodeTurretAddon(ushort flags) =>
            ShieldRuntimeState.DecodeTurretAddonBits(flags);

        public static ushort PackTurretAddonQualityFlags(ushort baseFlags, int quality)
        {
            ushort cleared = (ushort)(baseFlags & ~FlagTurretAddonQualityMask);
            return (ushort)(cleared | ShieldRuntimeState.EncodeTurretAddonQualityBits(quality));
        }

        public static int DecodeTurretAddonQuality(ushort flags) =>
            ShieldRuntimeState.DecodeTurretAddonQualityBits(flags);

        public static ushort EncodeLockoutTenths(float seconds)
        {
            if (!float.IsFinite(seconds) || seconds <= 0f) { return 0; }
            double tenths = Math.Ceiling(seconds * 10.0 - 1e-4);
            if (!double.IsFinite(tenths) || tenths <= 0.0) { return 1; }
            return tenths >= ushort.MaxValue ? ushort.MaxValue : (ushort)Math.Max(1, (int)tenths);
        }

        public static float DecodeLockoutTenths(ushort tenths)
        {
            return tenths * 0.1f;
        }

        public static byte EncodeCapacitorPct(float pct)
        {
            if (!float.IsFinite(pct) || pct < 0f) { return NoCapacitorByte; }
            return (byte)Math.Clamp((int)Math.Round(pct), 0, 100);
        }

        public static float DecodeCapacitorPct(byte quant)
        {
            if (quant == NoCapacitorByte) { return -1f; }
            return Math.Clamp((float)quant, 0f, 100f);
        }

        public static byte EncodeMountCenter(float mountCenterDeg, bool hasExplicitLimits)
        {
            if (!hasExplicitLimits || !float.IsFinite(mountCenterDeg)) { return 0; }
            float norm = ShieldMath.NormalizeAngleDeg(mountCenterDeg);
            int step = ((int)MathF.Round((norm / 360f) * MountAngleSteps)) % MountAngleSteps;
            return (byte)(step + 1);
        }

        public static byte EncodeMountSweep(float mountSweepDeg, bool hasExplicitLimits)
        {
            if (!hasExplicitLimits || !float.IsFinite(mountSweepDeg)) { return 0; }
            float clamped = Math.Clamp(mountSweepDeg, 10f, 360f);
            int step = (int)MathF.Round((clamped / 360f) * MountAngleSteps);
            return (byte)Math.Clamp(step, 1, MountAngleSteps);
        }

        public static bool TryDecodeMountLimits(
            byte centerQuant,
            byte sweepQuant,
            out float mountCenterDeg,
            out float mountSweepDeg)
        {
            if (centerQuant == 0 || centerQuant > MountAngleSteps ||
                sweepQuant == 0 || sweepQuant > MountAngleSteps)
            {
                mountCenterDeg = 90f;
                mountSweepDeg = 180f;
                return false;
            }

            mountCenterDeg = ShieldMath.NormalizeAngleDeg(((centerQuant - 1) / (float)MountAngleSteps) * 360f);
            mountSweepDeg = Math.Clamp((sweepQuant / (float)MountAngleSteps) * 360f, 10f, 360f);
            return true;
        }
    }

    /// <summary>
    /// Authoritative Server -&gt; Client batched shield state synchronization packet (max 64 entries).
    /// <see cref="Entries"/> must never be <c>null</c> when written (<c>NetSerializableProperties.WriteArray</c> throws on null).
    /// </summary>
    public struct AegisStateBatchPacket : INetSerializableStruct
    {
        public const int MaxEntries = 64;

        [NetworkSerialize(ArrayMaxSize = MaxEntries)]
        public AegisShieldStateRecord[] Entries;

        public static AegisStateBatchPacket CreateSafe(AegisShieldStateRecord[]? entries)
        {
            if (entries == null || entries.Length == 0)
            {
                return new AegisStateBatchPacket { Entries = Array.Empty<AegisShieldStateRecord>() };
            }

            if (entries.Length <= MaxEntries)
            {
                return new AegisStateBatchPacket { Entries = entries };
            }

            var trimmed = new AegisShieldStateRecord[MaxEntries];
            Array.Copy(entries, trimmed, MaxEntries);
            return new AegisStateBatchPacket { Entries = trimmed };
        }
    }

    /// <summary>
    /// Server -&gt; Client compact shield impact VFX/audio packet (rate-limited to 15/sec per submarine).
    /// </summary>
    public struct AegisHitPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public short RelX;

        [NetworkSerialize]
        public short RelY;

        [NetworkSerialize]
        public byte IntensityQuant;

        [NetworkSerialize]
        public byte HitFlags;
    }

    /// <summary>
    /// Server -&gt; Client shield shatter / collapse / EMP-disruption packet.
    /// </summary>
    public struct AegisBreakPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public float WorldX;

        [NetworkSerialize]
        public float WorldY;

        [NetworkSerialize]
        public byte BreakFlags;

        [NetworkSerialize]
        public Color ShieldColor;
    }

    /// <summary>
    /// Server -&gt; Client Vanguard Phase Discharge / Kinetic Bash radial wave packet.
    /// </summary>
    public struct AegisDischargePacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public float WorldX;

        [NetworkSerialize]
        public float WorldY;

        [NetworkSerialize]
        public float RadiusPx;

        [NetworkSerialize]
        public byte IntensityQuant;

        [NetworkSerialize]
        public Color ShieldColor;
    }

    /// <summary>
    /// Client -&gt; Server diegetic machine UI control command packet.
    /// For <c>subshield_console</c>, <see cref="TargetItemId"/> must be a non-zero mounted shield item ID
    /// scoping the command strictly to that unit (<c>0</c> is rejected for console control and used only for direct personal/dome items).
    /// </summary>
    public struct AegisControlPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public byte OpCode;

        [NetworkSerialize]
        public float Value;

        [NetworkSerialize]
        public ushort TargetItemId;
    }

    /// <summary>
    /// Client -&gt; Server initial full-snapshot synchronization request packet.
    /// </summary>
    public struct AegisRequestSyncPacket : INetSerializableStruct
    {
        [NetworkSerialize]
        public byte Version;
    }

    /// <summary>
    /// Server -&gt; Client compact cybernetic prosthetic weapon VFX packet covering both
    /// Hardlight Energy Blade powered slashes (<see cref="FlagBladeSlash"/>) and
    /// Anti-Alien Arc Disruptor jagged primary + up to 2 chain-arc lightning bolts,
    /// including Thorium dark-core rendering (<see cref="FlagDarkCore"/>).
    /// Uses fixed-size primitive fields only (zero heap arrays, zero <c>sbyte</c>) for minimal
    /// wire overhead and guaranteed <see cref="INetSerializableStruct"/> compatibility.
    /// </summary>
    public struct AegisCyberArcPacket : INetSerializableStruct
    {
        public const byte FlagBladeSlash = 1 << 0;
        public const byte FlagOverloadOrDisrupt = 1 << 1;
        public const byte FlagFulgurium = 1 << 2;
        public const byte FlagDarkCore = 1 << 3;

        [NetworkSerialize]
        public ushort ItemId;

        [NetworkSerialize]
        public byte Flags;

        [NetworkSerialize]
        public float StartX;

        [NetworkSerialize]
        public float StartY;

        [NetworkSerialize]
        public float EndX;

        [NetworkSerialize]
        public float EndY;

        [NetworkSerialize]
        public byte ChainCount;

        [NetworkSerialize]
        public float Chain1X;

        [NetworkSerialize]
        public float Chain1Y;

        [NetworkSerialize]
        public float Chain2X;

        [NetworkSerialize]
        public float Chain2Y;

        [NetworkSerialize]
        public Color ArcColor;
    }

    /// <summary>
    /// Shared packet geometry and encoding utilities used by both <c>ShieldServerNet</c> and <c>ShieldClientNet</c>.
    /// </summary>
    public static class AegisNetPackets
    {
        public static Vector2 ComputeHitAnchor(Item? item, bool isSubmarine)
        {
            if (item == null) { return Vector2.Zero; }
            if (isSubmarine && item.Submarine != null)
            {
                return item.Submarine.WorldPosition;
            }
            if (item.ParentInventory?.Owner is Entity owner && !owner.Removed)
            {
                return owner.WorldPosition;
            }
            return item.WorldPosition;
        }
    }

    /// <summary>
    /// Unload hygiene helper: Barotrauma's <c>NetSerializableProperties.TryFindBehavior</c> caches
    /// custom <see cref="INetSerializableStruct"/> and array <see cref="Type"/> keys in a static
    /// <c>TypeBehaviors</c> dictionary that <c>NetSerializableProperties.PurgeCache()</c> does not clear.
    /// Surgically evicting ONLY keys belonging to this plugin's assembly guarantees zero ALC root leaks
    /// under <c>PluginUnloadVerifier</c> without disturbing vanilla or other plugins' entries.
    /// </summary>
    internal static class AegisNetPacketCache
    {
        private static readonly BindingFlags StaticAny = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        internal static void PurgePluginTypesFromNetCache()
        {
            try
            {
                Assembly ownAsm = typeof(AegisNetHeader).Assembly;
                Type nspType = typeof(NetSerializableProperties);

                RemoveOwnTypesFromDictionary(nspType.GetField("CachedVariables", StaticAny)?.GetValue(null) as IDictionary, ownAsm);
                RemoveOwnTypesFromDictionary(nspType.GetField("TypeBehaviors", StaticAny)?.GetValue(null) as IDictionary, ownAsm);
            }
            catch
            {
                // Best-effort unload hygiene; never fail shutdown or tests
            }
        }

        private static void RemoveOwnTypesFromDictionary(IDictionary? dict, Assembly ownAsm)
        {
            if (dict == null || dict.Count == 0) { return; }

            List<object>? toRemove = null;
            foreach (object key in dict.Keys)
            {
                if (key is Type t && ReferencesAssembly(t, ownAsm))
                {
                    toRemove ??= new List<object>();
                    toRemove.Add(key);
                }
            }

            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    dict.Remove(toRemove[i]);
                }
            }
        }

        private static bool ReferencesAssembly(Type type, Assembly target)
        {
            if (type.Assembly == target) { return true; }
            if (type.HasElementType)
            {
                Type? elem = type.GetElementType();
                if (elem != null && ReferencesAssembly(elem, target)) { return true; }
            }
            if (type.IsGenericType)
            {
                Type[] args = type.GetGenericArguments();
                for (int i = 0; i < args.Length; i++)
                {
                    if (ReferencesAssembly(args[i], target)) { return true; }
                }
            }
            return false;
        }
    }
}

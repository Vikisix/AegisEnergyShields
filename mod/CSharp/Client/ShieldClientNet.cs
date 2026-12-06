using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using Barotrauma.Sounds;
using Microsoft.Xna.Framework;

namespace AegisEnergyShields.Client
{
    /// <summary>
    /// Client-side networking, singleplayer VFX bridge, positional distortion, and directional audio
    /// player for Aegis Energy Shields.
    /// <list type="bullet">
    ///   <item><description>Multiplayer Client (<c>GameMain.NetworkMember?.IsClient == true</c>): receives <c>aegis_state</c>, 8-byte <c>aegis_hit</c>, <c>aegis_break</c>, and <c>aegis_discharge</c> packets via <see cref="LuaCsSetup.Instance"/> <c>NetworkingService</c>.</description></item>
    ///   <item><description>Singleplayer (<c>GameMain.NetworkMember == null</c>): subscribes directly to <see cref="ShieldEventHub"/> VFX events for identical instant visuals and audio with zero duplicate triggering.</description></item>
    /// </list>
    /// </summary>
    public sealed class ShieldClientNet
    {
        public static ShieldClientNet? Instance { get; private set; }

        public const string PacketState = "aegis_state";
        public const string PacketControl = "aegis_ctrl";
        public const string PacketHit = "aegis_hit";
        public const string PacketBreak = "aegis_break";
        public const string PacketDischarge = "aegis_discharge";
        public const string PacketRequestSync = "aegis_req_sync";

        private const double ContinuousControlIntervalSec = 0.066; // ~15 Hz continuous drag cap
        private const int MaxShieldsPerStatePacket = 64;
        private const int StateRecordBits = 18 * 8;
        private const int HitPayloadBits = 8 * 8;
        private const int BreakPayloadBits = 14 * 8;
        private const int DischargePayloadBits = 18 * 8;

        private static bool IsMultiplayerClient => GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient;

        private readonly Dictionary<string, Sound?> _soundCache = new Dictionary<string, Sound?>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _lastSoundPlayTime = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<uint, double> _lastContinuousCtrlSend = new Dictionary<uint, double>();
        private readonly Random _rng = new Random();

        private bool _initialized;
        private bool _receiversRegistered;
        private bool _requestedInitialSync;
        private double _lastClientScanTime = -999.0;
        private string? _cachedDlcDir;
        private bool _dlcDirResolved;

        public void Initialize()
        {
            if (_initialized) { return; }
            _initialized = true;
            Instance = this;

            ShieldEventHub.OnClientTick += HandleClientTick;
            ShieldEventHub.OnShieldHitVfx += HandleLocalHitVfx;
            ShieldEventHub.OnShieldBreakVfx += HandleLocalBreakVfx;
            ShieldEventHub.OnShieldDischargeVfx += HandleLocalDischargeVfx;
            ShieldEventHub.OnRoundStarted += HandleRoundStarted;
            ShieldEventHub.OnRoundEnded += HandleRoundEnded;

#if CLIENT
            RegisterNetworkReceivers();
#endif
        }

        public void OnLoadCompleted()
        {
            _dlcDirResolved = false;
            _cachedDlcDir = null;
#if CLIENT
            RegisterNetworkReceivers();
#endif
        }

        public void Stop()
        {
            if (!_initialized) { return; }
            _initialized = false;

#if CLIENT
            UnregisterNetworkReceivers();
#endif
            _receiversRegistered = false;

            ShieldEventHub.OnClientTick -= HandleClientTick;
            ShieldEventHub.OnShieldHitVfx -= HandleLocalHitVfx;
            ShieldEventHub.OnShieldBreakVfx -= HandleLocalBreakVfx;
            ShieldEventHub.OnShieldDischargeVfx -= HandleLocalDischargeVfx;
            ShieldEventHub.OnRoundStarted -= HandleRoundStarted;
            ShieldEventHub.OnRoundEnded -= HandleRoundEnded;

            // Do NOT Dispose Sound instances here: Barotrauma's SoundManager owns and shares cached Sounds.
            _soundCache.Clear();
            _lastSoundPlayTime.Clear();
            _lastContinuousCtrlSend.Clear();
            _requestedInitialSync = false;

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void HandleRoundStarted()
        {
            _requestedInitialSync = false;
            _lastClientScanTime = -999.0;
            _lastSoundPlayTime.Clear();
            _lastContinuousCtrlSend.Clear();
        }

        private void HandleRoundEnded()
        {
            _requestedInitialSync = false;
            _lastClientScanTime = -999.0;
            _lastSoundPlayTime.Clear();
            _lastContinuousCtrlSend.Clear();
        }

        /// <summary>
        /// Dispatches a diegetic machine UI control command.
        /// In Singleplayer (<see cref="AegisShieldsMod.IsAuthoritative"/>), invokes
        /// <see cref="ShieldControlDispatcher.ApplyControl"/> directly with zero network round-trip.
        /// In Multiplayer Client, sends a compact 7-byte <c>"aegis_ctrl"</c> packet (continuous drags throttled to
        /// 15 Hz via <see cref="DeliveryMethod.Unreliable"/>; discrete toggles &amp; drag releases sent immediately via
        /// <see cref="DeliveryMethod.Reliable"/>).
        /// </summary>
        public static bool SendOrApplyControl(
            Item? item,
            ShieldControlOp op,
            float value,
            bool isContinuousDrag = false,
            bool isDragEnd = false)
        {
            if (item == null || item.Removed) { return false; }

            float clamped = ShieldControlDispatcher.ClampControlValue(op, value);

            if (AegisShieldsMod.IsAuthoritative)
            {
                return ShieldControlDispatcher.ApplyControl(item, op, clamped, Character.Controlled);
            }

#if CLIENT
            var inst = Instance;
            if (inst != null)
            {
                return inst.SendControlToServer(item, op, clamped, isContinuousDrag, isDragEnd);
            }
#endif
            return false;
        }

#if CLIENT
        private bool SendControlToServer(
            Item item,
            ShieldControlOp op,
            float clampedValue,
            bool isContinuousDrag,
            bool isDragEnd)
        {
            if (!IsMultiplayerClient) { return false; }

            double now = Timing.TotalTime;
            uint throttleKey = ((uint)item.ID << 8) | (uint)op;
            bool throttleContinuous = isContinuousDrag && !isDragEnd;

            if (throttleContinuous &&
                _lastContinuousCtrlSend.TryGetValue(throttleKey, out double lastSent) &&
                now - lastSent < ContinuousControlIntervalSec)
            {
                return false;
            }

            try
            {
                var net = LuaCsSetup.Instance?.NetworkingService;
                if (net == null || !net.IsActive) { return false; }

                // Exact 7-byte payload: ushort itemId (2) + byte op (1) + float value (4)
                IWriteMessage msg = net.Start(PacketControl);
                msg.WriteUInt16(item.ID);
                msg.WriteByte((byte)op);
                msg.WriteSingle(clampedValue);

                DeliveryMethod method = throttleContinuous
                    ? DeliveryMethod.Unreliable
                    : DeliveryMethod.Reliable;
                net.SendToServer(msg, method);

                _lastContinuousCtrlSend[throttleKey] = now;
                return true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet aegis_ctrl send error: {ex.Message}");
                return false;
            }
        }
#endif

#if CLIENT
        private void RegisterNetworkReceivers()
        {
            if (_receiversRegistered) { return; }
            try
            {
                var net = LuaCsSetup.Instance?.NetworkingService;
                if (net == null) { return; }

                // Client Receive ALWAYS uses the 1-arg delegate (IReadMessage)
                net.Receive(PacketState, OnReceiveStatePacket);
                net.Receive(PacketHit, OnReceiveHitPacket);
                net.Receive(PacketBreak, OnReceiveBreakPacket);
                net.Receive(PacketDischarge, OnReceiveDischargePacket);
                _receiversRegistered = true;
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet failed to register receivers: {ex.Message}");
            }
        }

        private void UnregisterNetworkReceivers()
        {
            if (!_receiversRegistered) { return; }
            try
            {
                object? net = LuaCsSetup.Instance?.NetworkingService;
                if (net == null) { return; }

                Type netType = net.GetType();
                FieldInfo? field = netType.GetField("netReceives", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                Type? netIdType = netType.GetNestedType("NetId", BindingFlags.Public | BindingFlags.NonPublic);
                if (field?.GetValue(net) is not IDictionary receives || netIdType == null)
                {
                    return;
                }

                RemoveOwnReceiver(receives, netIdType, PacketState);
                RemoveOwnReceiver(receives, netIdType, PacketHit);
                RemoveOwnReceiver(receives, netIdType, PacketBreak);
                RemoveOwnReceiver(receives, netIdType, PacketDischarge);
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet failed to unregister receivers: {ex.Message}");
            }
        }

        private void RemoveOwnReceiver(IDictionary receives, Type netIdType, string packetId)
        {
            object? key = Activator.CreateInstance(netIdType, packetId);
            if (key == null || !receives.Contains(key)) { return; }
            if (receives[key] is Delegate existing && !ReferenceEquals(existing.Target, this))
            {
                return;
            }
            receives.Remove(key);
        }
#endif

        private void HandleClientTick(float deltaTime)
        {
            if (!IsMultiplayerClient) { return; }

#if CLIENT
            if (!_receiversRegistered)
            {
                RegisterNetworkReceivers();
            }

            // Once LuaCs NetworkingService finishes ID sync in multiplayer, request a full reliable state snapshot
            if (!_requestedInitialSync)
            {
                try
                {
                    var net = LuaCsSetup.Instance?.NetworkingService;
                    if (net != null && net.IsActive && net.IsSynchronized)
                    {
                        IWriteMessage req = net.Start(PacketRequestSync);
                        net.SendToServer(req, DeliveryMethod.Reliable);
                        _requestedInitialSync = true;
                    }
                }
                catch
                {
                    // Retry on next tick
                }
            }
#endif

            // Ensure newly streamed/spawned shield items on remote clients are registered in ShieldStateStore
            double now = Timing.TotalTime;
            if (now - _lastClientScanTime >= 2.0)
            {
                _lastClientScanTime = now;
                ScanClientShieldItems();
            }
        }

        private static void ScanClientShieldItems()
        {
            var items = Item.ItemList;
            if (items == null) { return; }
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null || item.Removed) { continue; }
                if (ShieldDefinitions.TryGet(item, out _))
                {
                    var st = ShieldStateStore.GetOrCreate(item);
                    if (st != null && item.ParentInventory?.Owner is Character owner && !owner.Removed)
                    {
                        st.OwnerCharacter = owner;
                    }
                }
            }
        }

        // ---- Network Packet Handlers (MP Client) ----

#if CLIENT
        private void OnReceiveStatePacket(IReadMessage msg)
        {
            if (!_initialized || !IsMultiplayerClient || msg == null) { return; }

            try
            {
                if (msg.BitPosition + 8 > msg.LengthBits) { return; }
                byte count = msg.ReadByte();
                int safeCount = Math.Min((int)count, MaxShieldsPerStatePacket);
                double now = Timing.TotalTime;

                for (int i = 0; i < safeCount; i++)
                {
                    if (msg.BitPosition + StateRecordBits > msg.LengthBits) { break; }

                    // Exact 18-byte per-shield record matching ShieldServerNet.SendStateChunks
                    ushort itemId = msg.ReadUInt16();
                    float hp = msg.ReadSingle();
                    float maxHp = msg.ReadSingle();
                    ushort flags = msg.ReadUInt16();
                    byte angleQuant = msg.ReadByte();
                    byte phaseQuant = msg.ReadByte();
                    ushort powerKwQuant = msg.ReadUInt16();
                    sbyte capPctQuant = unchecked((sbyte)msg.ReadByte());
                    byte rechargePctQuant = msg.ReadByte();

                    if (!float.IsFinite(hp) || !float.IsFinite(maxHp) || maxHp <= 0f) { continue; }

                    var state = ShieldStateStore.FindByItemId(itemId);
                    if (state == null) { continue; }

                    float prevHp = state.CurrentHp;
                    float prevMax = state.MaxHp;
                    bool prevEnabled = state.IsEnabled;

                    bool isDome = state.ShieldDef.Category == ShieldCategory.DeployableDome;
                    float facingDeg = isDome ? state.FacingAngleDeg : (angleQuant / 255f) * 360f;
                    float phaseCharge = (phaseQuant / 255f) * Math.Max(1f, state.ShieldDef.PhaseDischargeThreshold);
                    float livePowerKw = ShieldRuntimeState.DequantizePowerKw(powerKwQuant);
                    float linkedCapPct = ShieldRuntimeState.DequantizeCapacitorPct(capPctQuant);
                    float rechargeRatePct = ShieldRuntimeState.DequantizeRechargePct(rechargePctQuant);

                    state.ApplySyncedState(hp, maxHp, flags, facingDeg, phaseCharge, livePowerKw, linkedCapPct, rechargeRatePct);
                    if (isDome)
                    {
                        state.DomeRadiusPx = ShieldRuntimeState.DequantizeDomeRadius(
                            angleQuant,
                            state.ShieldDef.MinRadiusPx,
                            state.ShieldDef.MaxRadiusPx);
                    }
                    state.LastSyncTime = now;

                    if (state.Item?.ParentInventory?.Owner is Character owner && !owner.Removed)
                    {
                        state.OwnerCharacter = owner;
                    }

                    // Play subtle toggle or full-recharge feedback on meaningful state transitions
                    if (prevEnabled != state.IsEnabled && state.Item != null)
                    {
                        PlayShieldSound("ActivateToggle", state.Item.WorldPosition, 0.7f);
                    }
                    else if (prevMax > 1f && prevHp < prevMax * 0.96f && state.CurrentHp >= state.MaxHp * 0.995f && state.Item != null)
                    {
                        if (IsLocalPlayerRelevant(state))
                        {
                            PlayShieldSound("RechargeFull", state.Item.WorldPosition, 0.65f);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet aegis_state parse error: {ex.Message}");
            }
        }

        private void OnReceiveHitPacket(IReadMessage msg)
        {
            if (!_initialized || !IsMultiplayerClient || msg == null) { return; }

            try
            {
                if (msg.BitPosition + HitPayloadBits > msg.LengthBits) { return; }

                // Exact 8-byte hit-flash payload: ushort(2) + short(2) + short(2) + byte(1) + byte(1)
                ushort itemId = msg.ReadUInt16();
                short relX = msg.ReadInt16();
                short relY = msg.ReadInt16();
                byte intensityQuant = msg.ReadByte();
                byte hitFlags = msg.ReadByte();

                bool isEmp = (hitFlags & (1 << 0)) != 0;
                bool broke = (hitFlags & (1 << 1)) != 0;
                bool isSubmarine = (hitFlags & (1 << 2)) != 0;
                bool isDome = (hitFlags & (1 << 3)) != 0;
                int sector = (hitFlags >> 4) & 0x0F;

                var state = ShieldStateStore.FindByItemId(itemId);
                Item? item = state?.Item ?? Entity.FindEntityByID(itemId) as Item;
                if (item == null || item.Removed) { return; }

                Vector2 anchor = ComputeHitAnchor(item, isSubmarine);
                Vector2 hitWorldPos = anchor + new Vector2(relX, relY);

                float impactAngleDeg = (relX != 0 || relY != 0)
                    ? ShieldMath.VectorToAngleDeg(new Vector2(relX, relY))
                    : sector * 22.5f;

                float intensity = Math.Clamp(intensityQuant / 127.5f, 0.2f, 2.0f);
                Color color = state != null ? state.ShieldDef.ShieldColor : new Color(126, 242, 255, 255);

                if (state != null)
                {
                    state.LastHitTime = Timing.TotalTime;
                    state.LastHitWorldPos = hitWorldPos;
                    state.LastImpactAngleDeg = impactAngleDeg;
                }

                DispatchHitVfx(new ShieldHitEventArgs
                {
                    ItemId = itemId,
                    HitWorldPos = hitWorldPos,
                    DamageAbsorbed = intensity * 50f,
                    Intensity = intensity,
                    IsEmp = isEmp,
                    Broke = broke,
                    IsSubmarine = isSubmarine,
                    IsDome = isDome,
                    ImpactAngleDeg = impactAngleDeg,
                    ShieldColor = color
                });
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet aegis_hit parse error: {ex.Message}");
            }
        }

        private void OnReceiveBreakPacket(IReadMessage msg)
        {
            if (!_initialized || !IsMultiplayerClient || msg == null) { return; }

            try
            {
                if (msg.BitPosition + BreakPayloadBits > msg.LengthBits) { return; }

                ushort itemId = msg.ReadUInt16();
                float wx = msg.ReadSingle();
                float wy = msg.ReadSingle();
                byte flags = msg.ReadByte();
                Color color = msg.ReadColorR8G8B8();

                if (!float.IsFinite(wx) || !float.IsFinite(wy)) { return; }

                bool isEmp = (flags & (1 << 0)) != 0;
                bool isSubmarine = (flags & (1 << 1)) != 0;
                bool isDome = (flags & (1 << 2)) != 0;

                DispatchBreakVfx(new ShieldBreakEventArgs
                {
                    ItemId = itemId,
                    WorldPos = new Vector2(wx, wy),
                    IsEmp = isEmp,
                    IsSubmarine = isSubmarine,
                    IsDome = isDome,
                    ShieldColor = color
                });
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet aegis_break parse error: {ex.Message}");
            }
        }

        private void OnReceiveDischargePacket(IReadMessage msg)
        {
            if (!_initialized || !IsMultiplayerClient || msg == null) { return; }

            try
            {
                if (msg.BitPosition + DischargePayloadBits > msg.LengthBits) { return; }

                ushort itemId = msg.ReadUInt16();
                float wx = msg.ReadSingle();
                float wy = msg.ReadSingle();
                float radiusPx = msg.ReadSingle();
                byte intensityQuant = msg.ReadByte();
                Color color = msg.ReadColorR8G8B8();

                if (!float.IsFinite(wx) || !float.IsFinite(wy) || !float.IsFinite(radiusPx)) { return; }

                DispatchDischargeVfx(new ShieldDischargeEventArgs
                {
                    ItemId = itemId,
                    WorldPos = new Vector2(wx, wy),
                    RadiusPx = Math.Clamp(radiusPx, 32f, 600f),
                    Intensity = Math.Clamp(intensityQuant / 127.5f, 0.25f, 2.0f),
                    ShieldColor = color
                });
            }
            catch (Exception ex)
            {
                AegisShieldsMod.LogWarning($"ShieldClientNet aegis_discharge parse error: {ex.Message}");
            }
        }
#endif

        // ---- Singleplayer Direct ShieldEventHub Handlers ----

        private void HandleLocalHitVfx(ShieldHitEventArgs args)
        {
            // In MP, hits arrive from Server via aegis_hit; only consume local event in Singleplayer
            if (IsMultiplayerClient) { return; }
            DispatchHitVfx(args);
        }

        private void HandleLocalBreakVfx(ShieldBreakEventArgs args)
        {
            if (IsMultiplayerClient) { return; }
            DispatchBreakVfx(args);
        }

        private void HandleLocalDischargeVfx(ShieldDischargeEventArgs args)
        {
            if (IsMultiplayerClient) { return; }
            DispatchDischargeVfx(args);
        }

        // ---- Unified Local VFX + Distortion + Audio Dispatch ----

        private void DispatchHitVfx(ShieldHitEventArgs args)
        {
            var renderer = ShieldWorldRenderer.Instance;
            renderer?.SpawnHitRipple(
                args.HitWorldPos,
                args.ShieldColor,
                args.Intensity,
                args.IsSubmarine,
                args.IsDome,
                args.IsEmp,
                args.ImpactAngleDeg);

            float distortionStrength = (args.IsSubmarine ? 0.65f : (args.IsDome ? 0.45f : 0.30f)) * Math.Clamp(args.Intensity, 0.3f, 1.5f);
            float distortionRadius = args.IsSubmarine ? 190f : (args.IsDome ? 120f : 80f);
            TryAddPositionalDistortion(args.HitWorldPos, distortionStrength, distortionRadius);

            string soundEvent = args.IsEmp
                ? "EmpDisrupt"
                : (args.IsSubmarine ? "HitHeavy" : "HitLight");
            float volScale = Math.Clamp(0.65f + args.Intensity * 0.3f, 0.5f, 1.15f);
            PlayShieldSound(soundEvent, args.HitWorldPos, volScale);
        }

        private void DispatchBreakVfx(ShieldBreakEventArgs args)
        {
            var renderer = ShieldWorldRenderer.Instance;
            renderer?.SpawnBreakBurst(
                args.WorldPos,
                args.ShieldColor,
                args.IsSubmarine,
                args.IsDome,
                args.IsEmp);

            float distortionStrength = args.IsSubmarine ? 1.45f : (args.IsDome ? 1.0f : 0.75f);
            float distortionRadius = args.IsSubmarine ? 380f : (args.IsDome ? 240f : 150f);
            TryAddPositionalDistortion(args.WorldPos, distortionStrength, distortionRadius);

            // Crimson screen-edge flash if the local player's personal shield broke (or softer alert if inside a collapsing sub/dome)
            CheckAndTriggerLocalBreakFlash(args, renderer);

            PlayShieldSound(args.IsEmp ? "EmpDisrupt" : "Collapse", args.WorldPos, 1.0f);
            if (args.IsEmp)
            {
                PlayShieldSound("Collapse", args.WorldPos, 0.85f, freqOverride: 0.88f);
            }
        }

        private void DispatchDischargeVfx(ShieldDischargeEventArgs args)
        {
            var renderer = ShieldWorldRenderer.Instance;
            renderer?.SpawnDischargeRing(
                args.WorldPos,
                args.RadiusPx,
                args.ShieldColor,
                args.Intensity);

            TryAddPositionalDistortion(args.WorldPos, 1.15f * Math.Clamp(args.Intensity, 0.5f, 1.5f), Math.Max(120f, args.RadiusPx));
            PlayShieldSound("KineticDischarge", args.WorldPos, Math.Clamp(0.8f + args.Intensity * 0.25f, 0.7f, 1.1f));
        }

        private static void CheckAndTriggerLocalBreakFlash(ShieldBreakEventArgs args, ShieldWorldRenderer? renderer)
        {
            if (renderer == null) { return; }
            Character? controlled = Character.Controlled;
            if (controlled == null || controlled.Removed || controlled.IsDead) { return; }

            var state = ShieldStateStore.FindByItemId(args.ItemId);
            if (state?.Item != null)
            {
                // Local player's own equipped personal shield shattered -> strong crimson screen-edge flash
                if (!args.IsSubmarine && !args.IsDome &&
                    (ReferenceEquals(state.OwnerCharacter, controlled) || ReferenceEquals(state.Item.ParentInventory?.Owner, controlled)))
                {
                    renderer.TriggerScreenBreakFlash(1.0f, args.IsEmp);
                    return;
                }

                // Local player aboard the submarine whose hull shield just collapsed -> subtle peripheral warning pulse
                if (args.IsSubmarine && controlled.Submarine != null && ReferenceEquals(state.Item.Submarine, controlled.Submarine))
                {
                    renderer.TriggerScreenBreakFlash(0.45f, args.IsEmp);
                    return;
                }
            }

            // Local player standing inside a collapsing Sanctuary Dome
            if (args.IsDome && Vector2.DistanceSquared(controlled.WorldPosition, args.WorldPos) <= 220f * 220f)
            {
                renderer.TriggerScreenBreakFlash(0.55f, args.IsEmp);
            }
        }

        private static void TryAddPositionalDistortion(Vector2 worldPos, float strength, float radius)
        {
            try
            {
                if (Screen.Selected != GameMain.GameScreen) { return; }
                GameMain.GameScreen?.AddPositionalDistortion(worldPos, strength, radius);
            }
            catch
            {
                // Non-critical visual distortion
            }
        }

        // ---- Audio Playback Helper (Vanilla + Optional Home & Harbor DLC Fallback) ----

        public void PlayShieldSound(string eventName, Vector2 worldPos, float volumeScale = 1.0f, float? freqOverride = null)
        {
            try
            {
                if (GameMain.SoundManager == null || string.IsNullOrEmpty(eventName)) { return; }
                if (!ShieldDefinitions.TryGetSound(eventName, out var soundDef)) { return; }

                // Gentle per-event cooldown prevents audio clipping under rapid automatic fire
                double now = Timing.TotalTime;
                double minInterval = eventName.StartsWith("Hit", StringComparison.OrdinalIgnoreCase) ? 0.045 : 0.08;
                if (_lastSoundPlayTime.TryGetValue(eventName, out double lastPlay) && now - lastPlay < minInterval)
                {
                    return;
                }
                _lastSoundPlayTime[eventName] = now;

                bool dlcActive = ShieldDefinitions.IsHomeAndHarborActive();
                string[] primaryPaths = soundDef.GetActivePaths(dlcActive);
                Sound? sound = PickAndLoadSound(primaryPaths);

                // Graceful fallback to guaranteed vanilla paths if DLC audio path was unavailable
                if (sound == null && dlcActive && soundDef.VanillaPaths.Length > 0 && !ReferenceEquals(primaryPaths, soundDef.VanillaPaths))
                {
                    sound = PickAndLoadSound(soundDef.VanillaPaths);
                }

                if (sound == null || sound.Disposed) { return; }

                float gain = Math.Clamp(soundDef.Gain * volumeScale, 0.05f, 1.5f);
                float range = Math.Max(200f, soundDef.Range);
                float freqMult = freqOverride ?? (0.94f + (float)_rng.NextDouble() * 0.12f);

                SoundPlayer.PlaySound(sound, worldPos, gain, range, freqMult);
            }
            catch
            {
                // Audio must never interrupt gameplay or rendering
            }
        }

        private Sound? PickAndLoadSound(string[] paths)
        {
            if (paths == null || paths.Length == 0) { return null; }

            int startIdx = paths.Length == 1 ? 0 : _rng.Next(paths.Length);
            for (int offset = 0; offset < paths.Length; offset++)
            {
                string raw = paths[(startIdx + offset) % paths.Length];
                if (string.IsNullOrWhiteSpace(raw)) { continue; }

                Sound? loaded = TryLoadSoundCached(raw);
                if (loaded != null && !loaded.Disposed)
                {
                    return loaded;
                }
            }
            return null;
        }

        private Sound? TryLoadSoundCached(string rawPath)
        {
            if (_soundCache.TryGetValue(rawPath, out Sound? cached))
            {
                if (cached == null || !cached.Disposed)
                {
                    return cached;
                }
            }

            string? resolved = ResolveSoundFilePath(rawPath);
            if (string.IsNullOrEmpty(resolved))
            {
                _soundCache[rawPath] = null;
                return null;
            }

            try
            {
                Sound? s = GameMain.SoundManager?.LoadSound(resolved, stream: false);
                _soundCache[rawPath] = s;
                return s;
            }
            catch
            {
                _soundCache[rawPath] = null;
                return null;
            }
        }

        private string? ResolveSoundFilePath(string rawPath)
        {
            string trimmed = rawPath.Trim();
            if (string.IsNullOrEmpty(trimmed)) { return null; }

            const string dlcToken = "%ModDir:homeandharbor%";
            if (trimmed.StartsWith(dlcToken, StringComparison.OrdinalIgnoreCase))
            {
                string? dlcDir = ResolveHomeAndHarborDir();
                if (!string.IsNullOrEmpty(dlcDir))
                {
                    string rel = trimmed.Substring(dlcToken.Length).TrimStart('/', '\\');
                    string combined = Path.Combine(dlcDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(combined))
                    {
                        return combined;
                    }
                }
                // Try Barotrauma ContentPath resolver as secondary path
                try
                {
                    string full = ContentPath.FromRaw(AegisShieldsMod.OwnPackage, trimmed).FullPath;
                    if (!string.IsNullOrEmpty(full) && File.Exists(full))
                    {
                        return full;
                    }
                }
                catch { }
                return null;
            }

            const string ownToken = "%ModDir%";
            if (trimmed.StartsWith(ownToken, StringComparison.OrdinalIgnoreCase))
            {
                string? ownDir = AegisShieldsMod.OwnPackage?.Dir ?? ShieldDefinitions.FindOwnContentPackage()?.Dir;
                if (!string.IsNullOrEmpty(ownDir))
                {
                    string rel = trimmed.Substring(ownToken.Length).TrimStart('/', '\\');
                    string combined = Path.Combine(ownDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(combined))
                    {
                        return combined;
                    }
                }
                return null;
            }

            // Standard vanilla relative Content/... path
            if (File.Exists(trimmed))
            {
                return trimmed;
            }

            try
            {
                string full = ContentPath.FromRaw(trimmed).FullPath;
                if (!string.IsNullOrEmpty(full) && File.Exists(full))
                {
                    return full;
                }
            }
            catch { }

            // SoundManager.LoadSound also resolves vanilla relative paths internally
            return trimmed;
        }

        private string? ResolveHomeAndHarborDir()
        {
            if (_dlcDirResolved) { return _cachedDlcDir; }
            _dlcDirResolved = true;

            try
            {
                var packages = ContentPackageManager.EnabledPackages.All;
                if (packages != null)
                {
                    foreach (var p in packages)
                    {
                        if (p == null) { continue; }
                        if (p.NameMatches(ShieldDefinitions.HomeAndHarborName) ||
                            (p.SteamDlcAppId.ToString() ?? string.Empty).Contains("3714450", StringComparison.Ordinal))
                        {
                            _cachedDlcDir = p.Dir;
                            break;
                        }
                    }
                }
            }
            catch { }

            return _cachedDlcDir;
        }

        private static bool IsLocalPlayerRelevant(ShieldRuntimeState state)
        {
            Character? controlled = Character.Controlled;
            if (controlled == null || controlled.Removed) { return false; }
            if (ReferenceEquals(state.OwnerCharacter, controlled) || ReferenceEquals(state.Item?.ParentInventory?.Owner, controlled))
            {
                return true;
            }
            return state.ShieldDef.IsSubmarine && controlled.Submarine != null && ReferenceEquals(state.Item?.Submarine, controlled.Submarine);
        }

        private static Vector2 ComputeHitAnchor(Item item, bool isSubmarine)
        {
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
}

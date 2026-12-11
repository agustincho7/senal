using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Senal
{
    public enum Phase : byte { Lobby, Night, Won, Lost }

    [Flags]
    public enum FuseFlags
    {
        None = 0,
        Cameras = 1,
        Doors = 2,
        Lights = 4,
        Sirens = 8,
        Radio = 16,
    }

    public struct PieceState : INetworkSerializable, IEquatable<PieceState>
    {
        public const byte OnGround = 0, Carried = 1, Delivered = 2;
        public Vector3 position;
        public ulong carrier;
        public byte state;
        /// <summary>Hasta qué momento de la noche (NightTime) la pieza se ve en el campo. La marca el Operador.</summary>
        public float revealUntil;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref position);
            s.SerializeValue(ref carrier);
            s.SerializeValue(ref state);
            s.SerializeValue(ref revealUntil);
        }

        public bool Equals(PieceState o) => position == o.position && carrier == o.carrier && state == o.state && revealUntil == o.revealUntil;
    }

    /// <summary>
    /// Estado compartido de la noche. Lo spawnea el host al iniciar.
    /// Todo lo que cambia el mundo pasa por acá con un RPC validado en el host.
    /// </summary>
    public class GameState : NetworkBehaviour
    {
        public static GameState Instance { get; private set; }

        public NetworkVariable<Phase> CurrentPhase = new NetworkVariable<Phase>(Phase.Lobby);
        public NetworkVariable<ulong> OperatorId = new NetworkVariable<ulong>(ulong.MaxValue);
        public NetworkVariable<float> Power = new NetworkVariable<float>(70f);
        public NetworkVariable<int> DoorsClosed = new NetworkVariable<int>(0);
        public NetworkVariable<int> BlownFuses = new NetworkVariable<int>(0);
        public NetworkVariable<bool> LightsOn = new NetworkVariable<bool>(false);
        public NetworkVariable<int> ActiveSiren = new NetworkVariable<int>(-1);
        public NetworkVariable<int> Delivered = new NetworkVariable<int>(0);
        public NetworkVariable<int> PiecesTotal = new NetworkVariable<int>(4);
        public NetworkVariable<float> RadioDelay = new NetworkVariable<float>(1f);
        public NetworkVariable<float> NightTime = new NetworkVariable<float>(0f);
        public NetworkVariable<bool> GeneratorRunning = new NetworkVariable<bool>(false);
        public NetworkList<PieceState> Pieces;
        /// <summary>Si los de campo dependen del Operador esta noche (hay Operador y está activado en la config).</summary>
        public NetworkVariable<bool> NeedsOperator = new NetworkVariable<bool>(false);
        /// <summary>Quién está esperando en la antena que el Operador ingrese el código (o MaxValue).</summary>
        public NetworkVariable<ulong> PendingCarrier = new NetworkVariable<ulong>(ulong.MaxValue);
        public NetworkVariable<float> PendingUntil = new NetworkVariable<float>(0f);

        /// <summary>Radar del Operador: ruidos (0) y barridos que ubican a la criatura (1). Sólo en la compu del Operador.</summary>
        public static readonly List<(Vector3 pos, byte kind, float time)> RadarPings = new List<(Vector3, byte, float)>();
        float m_RadarCooldownUntil, m_RadarNoiseThrottle;

        /// <summary>Código que ve el que está en la antena (sólo en su computadora; -1 si no hay).</summary>
        public static int LocalCode = -1;

        /// <summary>Mensajes cortos para la pantalla (texto, hora local).</summary>
        public static readonly List<(string text, float time)> Announcements = new List<(string, float)>();

        // ---- sólo host ----
        readonly float[] m_DoorCooldown = new float[3];
        float m_FuseTimer, m_SirenTimer, m_SirenNoiseTimer, m_PieceSyncTimer;
        ulong m_CrankingClient = ulong.MaxValue;
        int m_PendingCode = -1;
        float m_MarkCooldownUntil;
        float m_PowerDelta;
        NetworkObject m_Creature;
        readonly Dictionary<ulong, Vector3> m_LastPos = new Dictionary<ulong, Vector3>();
        readonly Dictionary<ulong, float> m_SprintNoiseTimer = new Dictionary<ulong, float>();
        System.Random m_Rng = new System.Random();

        static SenalConfig Cfg => SenalConfig.Get;

        void Awake()
        {
            Pieces = new NetworkList<PieceState>();
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            CurrentPhase.OnValueChanged += OnPhaseChanged;
            if (IsServer)
            {
                SenalEvents.Noise += OnServerNoise;
                NetworkManager.OnClientDisconnectCallback += OnClientDisconnected;
                RadioDelay.Value = Cfg.radioDelaySeconds;
            }
        }

        public override void OnNetworkDespawn()
        {
            CurrentPhase.OnValueChanged -= OnPhaseChanged;
            if (IsServer) SenalEvents.Noise -= OnServerNoise;
            if (IsServer && NetworkManager != null) NetworkManager.OnClientDisconnectCallback -= OnClientDisconnected;
            if (Instance == this) Instance = null;
        }

        void OnPhaseChanged(Phase oldP, Phase newP) => SenalEvents.RaisePhase(newP);

        // ================= consultas (cualquiera) =================
        public bool IsNight => CurrentPhase.Value == Phase.Night;
        public bool FuseOk(FuseFlags f) => (BlownFuses.Value & (int)f) == 0;
        public bool HasPower => Power.Value > 0.01f;
        public bool CamerasOnline => HasPower && FuseOk(FuseFlags.Cameras);
        public bool OperatorRadioOnline => HasPower && FuseOk(FuseFlags.Radio);
        public bool IsDoorClosed(int i) => (DoorsClosed.Value & (1 << i)) != 0;
        public bool IsOperator(ulong clientId) => OperatorId.Value == clientId;
        public bool HasPending => PendingCarrier.Value != ulong.MaxValue;

        /// <summary>Una pieza en el piso se ve sólo mientras está marcada por el Operador.</summary>
        public bool IsRevealed(int i)
        {
            if (i < 0 || i >= Pieces.Count) return false;
            return !NeedsOperator.Value || Pieces[i].revealUntil > NightTime.Value;
        }

        public float RevealLeft(int i) => i >= 0 && i < Pieces.Count ? Mathf.Max(0f, Pieces[i].revealUntil - NightTime.Value) : 0f;

        public static string FuseName(FuseFlags f)
        {
            switch (f)
            {
                case FuseFlags.Cameras: return "CÁMARAS";
                case FuseFlags.Doors: return "PUERTAS";
                case FuseFlags.Lights: return "LUCES";
                case FuseFlags.Sirens: return "SIRENAS";
                case FuseFlags.Radio: return "RADIO";
                default: return "?";
            }
        }

        public static readonly FuseFlags[] AllFuses = { FuseFlags.Cameras, FuseFlags.Doors, FuseFlags.Lights, FuseFlags.Sirens, FuseFlags.Radio };

        // ================= lugares =================
        public static Vector3 LobbySpot(int i)
        {
            float a = i * Mathf.PI * 2f / 6f;
            return ZoneLayout.BunkerOrigin + new Vector3(Mathf.Cos(a) * 2.5f, 0.1f, Mathf.Sin(a) * 2f - 1f);
        }

        public static Vector3 OperatorSpot => ZoneLayout.BunkerOrigin + new Vector3(0f, 0.1f, 2.6f);

        public static Vector3 ExplorerSpot(int i)
        {
            var s = ZoneLayout.CellCenter(ZoneLayout.Find('S'));
            return s + new Vector3((i % 3 - 1) * 1.2f, 0.1f, (i / 3) * 1.2f);
        }

        // ================= RPCs del lobby =================
        [Rpc(SendTo.Server)]
        public void ClaimOperatorRpc(bool claim, RpcParams p = default)
        {
            if (CurrentPhase.Value != Phase.Lobby) return;
            ulong id = p.Receive.SenderClientId;
            if (claim) OperatorId.Value = id;
            else if (OperatorId.Value == id) OperatorId.Value = ulong.MaxValue;
        }

        [Rpc(SendTo.Server)]
        public void StartNightRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId) return;
            StartNight();
        }

        [Rpc(SendTo.Server)]
        public void BackToLobbyRpc(RpcParams p = default)
        {
            if (p.Receive.SenderClientId != NetworkManager.ServerClientId) return;
            ReturnToLobby();
        }

        // ================= RPCs del Operador =================
        bool SenderIsOperator(RpcParams p) => IsNight && p.Receive.SenderClientId == OperatorId.Value;

        [Rpc(SendTo.Server)]
        public void ToggleDoorRpc(int door, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || door < 0 || door > 2) return;
            if (!FuseOk(FuseFlags.Doors)) { Announce("Las puertas no responden: fusible quemado.", true); return; }
            if (Power.Value < Cfg.doorCost) { Announce("No hay energía para mover la puerta.", true); return; }
            if (Time.time < m_DoorCooldown[door]) return;
            m_DoorCooldown[door] = Time.time + Cfg.doorCooldown;
            Power.Value -= Cfg.doorCost;
            DoorsClosed.Value ^= 1 << door;
            var pos = ZoneLayout.CellCenter(ZoneLayout.Doors[door]);
            NoiseSystem.Emit(pos, Cfg.doorSlamNoise, NoiseKind.Door);
            PlayBangRpc(pos + Vector3.up, 0.8f);
        }

        [Rpc(SendTo.Server)]
        public void SirenRpc(int siren, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || siren < 0 || siren > 1) return;
            if (!FuseOk(FuseFlags.Sirens)) { Announce("Las sirenas no responden: fusible quemado.", true); return; }
            if (ActiveSiren.Value >= 0) return;
            if (Power.Value < Cfg.sirenCost) { Announce("No hay energía para la sirena.", true); return; }
            Power.Value -= Cfg.sirenCost;
            ActiveSiren.Value = siren;
            m_SirenTimer = Cfg.sirenDuration;
            m_SirenNoiseTimer = 0f;
        }

        [Rpc(SendTo.Server)]
        public void SetLightsRpc(bool on, RpcParams p = default)
        {
            if (!SenderIsOperator(p)) return;
            if (on && (!FuseOk(FuseFlags.Lights) || !HasPower)) { Announce("Las luces no prenden.", true); return; }
            LightsOn.Value = on;
        }

        [Rpc(SendTo.Server)]
        public void CrankRpc(bool on, RpcParams p = default)
        {
            ulong id = p.Receive.SenderClientId;
            if (on && IsNight && id == OperatorId.Value) m_CrankingClient = id;
            else if (!on && m_CrankingClient == id) m_CrankingClient = ulong.MaxValue;
        }

        /// <summary>Baliza: la pieza se ve en el campo un rato. Gasta energía y hace un ruido leve.</summary>
        [Rpc(SendTo.Server)]
        public void MarkPieceRpc(int piece, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || piece < 0 || piece >= Pieces.Count) return;
            var ps = Pieces[piece];
            if (ps.state != PieceState.OnGround) return;
            if (!HasPower || Power.Value < Cfg.markCost) { Announce("No hay energía para la baliza.", true); return; }
            if (Time.time < m_MarkCooldownUntil) return;
            m_MarkCooldownUntil = Time.time + Cfg.markCooldown;
            Power.Value -= Cfg.markCost;
            ps.revealUntil = NightTime.Value + Cfg.markDuration;
            Pieces[piece] = ps;
            NoiseSystem.Emit(ps.position, Cfg.markNoise, NoiseKind.Bang);
            PlayBeaconRpc(ps.position + Vector3.up);
        }

        /// <summary>El Operador ingresa el código que le dictan por radio desde la antena.</summary>
        [Rpc(SendTo.Server)]
        public void ConfirmCodeRpc(int code, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || !HasPending || m_PendingCode < 0) return;
            if (!HasPower) { Announce("Sin energía la antena no recibe el código.", true); return; }
            var antenna = ZoneLayout.CellCenter(ZoneLayout.Find('A')) + Vector3.up * 2f;
            if (code == m_PendingCode)
            {
                var player = SenalPlayer.Find(PendingCarrier.Value);
                ClearPending();
                if (player != null) CompleteDelivery(player);
                return;
            }
            Power.Value = Mathf.Max(0f, Power.Value - Cfg.wrongCodePowerCost);
            NoiseSystem.Emit(antenna, Cfg.wrongCodeNoise, NoiseKind.Bang);
            PlayBangRpc(antenna, 1f);
            Announce("Código equivocado: la antena chilló. Hay un código nuevo.", false);
            m_PendingCode = m_Rng.Next(100, 1000);
            ShowCodeRpc(PendingCarrier.Value, m_PendingCode);
        }

        /// <summary>Barrido de radar: ubica a la criatura con error. Gasta energía.</summary>
        [Rpc(SendTo.Server)]
        public void RadarSweepRpc(RpcParams p = default)
        {
            if (!SenderIsOperator(p) || Time.time < m_RadarCooldownUntil) return;
            if (!CamerasOnline) { Announce("El radar no anda: sin energía o fusible de CÁMARAS.", true); return; }
            if (Power.Value < Cfg.radarSweepCost) { Announce("No hay energía para el radar.", true); return; }
            m_RadarCooldownUntil = Time.time + Cfg.radarSweepCooldown;
            Power.Value -= Cfg.radarSweepCost;
            var c = CreatureAI.Instance;
            if (c == null) return;
            var at = c.transform.position;
            // Si "desapareció", el radar marca un lugar cualquiera: un eco falso.
            if (c.Cloaked.Value) at = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(ZoneLayout.Find('M'), 10, m_Rng));
            float a = (float)m_Rng.NextDouble() * Mathf.PI * 2f, r = (float)m_Rng.NextDouble() * Cfg.radarSweepError;
            RadarPingRpc(at + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r), 1);
        }

        /// <summary>(Host) Los ruidos fuertes de la zona aparecen en el radar, sin decir qué fueron.</summary>
        void OnServerNoise(NoiseEvent n)
        {
            if (!IsNight || n.loudness < Cfg.radarThreshold || !ZoneLayout.InZone(n.position) || !CamerasOnline) return;
            if (Time.time < m_RadarNoiseThrottle) return;
            m_RadarNoiseThrottle = Time.time + 0.4f;
            RadarPingRpc(n.position, 0);
        }

        [Rpc(SendTo.ClientsAndHost)]
        public void RadarPingRpc(Vector3 pos, byte kind)
        {
            if (SenalPlayer.Local == null || !SenalPlayer.Local.IsOperatorRole) return;
            RadarPings.Add((pos, kind, Time.time));
            if (RadarPings.Count > 30) RadarPings.RemoveAt(0);
        }

        public float RadarCooldownLeft => Mathf.Max(0f, m_RadarCooldownUntil - Time.time);

        [Rpc(SendTo.Server)]
        public void ResetFuseRpc(int fuse, RpcParams p = default)
        {
            if (!SenderIsOperator(p)) return;
            BlownFuses.Value &= ~fuse;
        }

        // ================= RPCs de los de campo =================
        [Rpc(SendTo.Server)]
        public void PickupRpc(int piece, RpcParams p = default)
        {
            if (!IsNight || piece < 0 || piece >= Pieces.Count) return;
            var player = SenalPlayer.Find(p.Receive.SenderClientId);
            if (player == null || !player.Alive.Value || player.IsOperatorRole || player.CarriedPiece.Value >= 0) return;
            var ps = Pieces[piece];
            if (ps.state != PieceState.OnGround || !IsRevealed(piece)) return;
            if (Vector3.Distance(player.transform.position, ps.position) > Cfg.interactDistance + 1.5f) return;
            ps.state = PieceState.Carried;
            ps.carrier = player.OwnerClientId;
            Pieces[piece] = ps;
            player.CarriedPiece.Value = piece;
        }

        [Rpc(SendTo.Server)]
        public void DeliverRpc(RpcParams p = default)
        {
            if (!IsNight) return;
            var player = SenalPlayer.Find(p.Receive.SenderClientId);
            if (player == null || !player.Alive.Value || player.CarriedPiece.Value < 0) return;
            var antenna = ZoneLayout.CellCenter(ZoneLayout.Find('A'));
            if (Vector3.Distance(player.transform.position, antenna) > Cfg.interactDistance + 3f) return;
            if (NeedsOperator.Value)
            {
                if (HasPending) return; // ya hay alguien esperando el código
                PendingCarrier.Value = player.OwnerClientId;
                PendingUntil.Value = NightTime.Value + Cfg.codeTimeout;
                m_PendingCode = m_Rng.Next(100, 1000);
                ShowCodeRpc(player.OwnerClientId, m_PendingCode);
                Announce($"{player.DisplayName} está en la antena: dictale el código al Operador por radio.", false);
                return;
            }
            CompleteDelivery(player);
        }

        void CompleteDelivery(SenalPlayer player)
        {
            int i = player.CarriedPiece.Value;
            if (i < 0) return;
            var ps = Pieces[i];
            ps.state = PieceState.Delivered;
            Pieces[i] = ps;
            player.CarriedPiece.Value = -1;
            Delivered.Value++;
            SenalEvents.RaiseDelivered(Delivered.Value);
            Announce($"{player.DisplayName} conectó una pieza a la antena ({Delivered.Value}/{PiecesTotal.Value}).", false);
        }

        /// <summary>Tecla G: grito de prueba, para probar la criatura sin micrófono.</summary>
        [Rpc(SendTo.Server)]
        public void ScreamTestRpc(RpcParams p = default)
        {
            var player = SenalPlayer.Find(p.Receive.SenderClientId);
            if (player == null || !player.Alive.Value) return;
            NoiseSystem.Emit(player.transform.position, Cfg.screamTestNoise, NoiseKind.Test, player.OwnerClientId);
        }

        // ================= RPCs a todos =================
        [Rpc(SendTo.ClientsAndHost)]
        public void AnnounceRpc(string text, bool operatorOnly)
        {
            if (operatorOnly && (SenalPlayer.Local == null || !SenalPlayer.Local.IsOperatorRole)) return;
            Announcements.Add((text, Time.time));
            if (Announcements.Count > 6) Announcements.RemoveAt(0);
        }

        [Rpc(SendTo.ClientsAndHost)]
        public void PlayBangRpc(Vector3 pos, float volume)
        {
            WorldBuilder.PlayOneShot3D(Procedural.BangClip, pos, volume);
        }

        [Rpc(SendTo.ClientsAndHost)]
        public void PlayBeaconRpc(Vector3 pos)
        {
            WorldBuilder.PlayOneShot3D(Procedural.BeepClip, pos, 1f);
        }

        /// <summary>El código sólo lo guarda la computadora del que está en la antena.</summary>
        [Rpc(SendTo.ClientsAndHost)]
        public void ShowCodeRpc(ulong carrier, int code)
        {
            LocalCode = NetworkManager.LocalClientId == carrier ? code : -1;
        }

        void ClearPending()
        {
            if (!HasPending && m_PendingCode < 0) return;
            ShowCodeRpc(PendingCarrier.Value, -1);
            PendingCarrier.Value = ulong.MaxValue;
            m_PendingCode = -1;
        }

        void Announce(string text, bool operatorOnly) => AnnounceRpc(text, operatorOnly);

        // ================= flujo de la noche (host) =================
        public void StartNight()
        {
            if (!IsServer || CurrentPhase.Value != Phase.Lobby) return;
            var cfg = Cfg;
            m_Rng = new System.Random();
            Power.Value = cfg.startPower;
            BlownFuses.Value = 0;
            LightsOn.Value = false;
            ActiveSiren.Value = -1;
            Delivered.Value = 0;
            RadioDelay.Value = cfg.radioDelaySeconds;
            NightTime.Value = 0f;
            m_FuseTimer = cfg.firstFuseDelay;
            m_CrankingClient = ulong.MaxValue;
            NoiseSystem.Clear();

            // Si el Operador elegido se fue, no hay Operador (sirve para probar solo).
            if (!NetworkManager.ConnectedClients.ContainsKey(OperatorId.Value)) OperatorId.Value = ulong.MaxValue;
            bool needsOp = cfg.fieldNeedsOperator && OperatorId.Value != ulong.MaxValue;
            NeedsOperator.Value = needsOp;
            ClearPending();
            m_MarkCooldownUntil = 0f;
            DoorsClosed.Value = needsOp && cfg.doorsStartClosed ? 7 : 0;

            // Sorteo de piezas: algunas detrás de puertas, para que haga falta el Operador.
            var all = ZoneLayout.FindAll('p');
            var open = ZoneLayout.ReachableWithDoorsClosed();
            var gated = all.FindAll(c => !open.Contains(c));
            var free = all.FindAll(c => open.Contains(c));
            Pieces.Clear();
            int count = Mathf.Min(cfg.pieceCount, all.Count);
            PiecesTotal.Value = count;
            int behind = needsOp ? Mathf.Min(cfg.minPiecesBehindDoors, gated.Count, count) : 0;
            for (int i = 0; i < count; i++)
            {
                var pool = i < behind ? gated : (free.Count + gated.Count > 0 ? (m_Rng.Next(free.Count + gated.Count) < free.Count ? free : gated) : free);
                if (pool.Count == 0) pool = pool == free ? gated : free;
                int k = m_Rng.Next(pool.Count);
                Pieces.Add(new PieceState { position = ZoneLayout.CellCenter(pool[k]) + Vector3.up * 0.4f, carrier = ulong.MaxValue, state = PieceState.OnGround, revealUntil = 0f });
                pool.RemoveAt(k);
            }

            int e = 0;
            foreach (var pl in SenalPlayer.All)
            {
                pl.Alive.Value = true;
                pl.CarriedPiece.Value = -1;
                if (pl.IsOperatorRole) pl.TeleportOwnerRpc(OperatorSpot, 0f);
                else pl.TeleportOwnerRpc(ExplorerSpot(e++), 0f);
            }

            var net = SenalNet.Instance;
            if (net != null && net.creaturePrefab != null)
            {
                var pos = ZoneLayout.CellCenter(ZoneLayout.Find('M'));
                var go = Instantiate(net.creaturePrefab, pos, Quaternion.identity);
                m_Creature = go.GetComponent<NetworkObject>();
                m_Creature.Spawn(true);
            }

            CurrentPhase.Value = Phase.Night;
            Announce(needsOp
                ? "Empieza la noche. Las piezas no se ven hasta que el Operador las marca. Las puertas las abre él."
                : "Empieza la noche. Encuentren las piezas y conéctenlas a la antena.", false);
            foreach (var h in HookRegistry.ServerHooks) h.OnNightStarted();
        }

        void EndNight(bool won)
        {
            ClearPending();
            CurrentPhase.Value = won ? Phase.Won : Phase.Lost;
            LightsOn.Value = false;
            ActiveSiren.Value = -1;
            if (m_Creature != null && m_Creature.IsSpawned) m_Creature.Despawn(true);
            m_Creature = null;
            foreach (var h in HookRegistry.ServerHooks) h.OnNightEnded(won);
        }

        public void ReturnToLobby()
        {
            if (!IsServer) return;
            if (m_Creature != null && m_Creature.IsSpawned) m_Creature.Despawn(true);
            m_Creature = null;
            ClearPending();
            Pieces.Clear();
            DoorsClosed.Value = 0;
            int i = 0;
            foreach (var pl in SenalPlayer.All)
            {
                pl.Alive.Value = true;
                pl.CarriedPiece.Value = -1;
                pl.TeleportOwnerRpc(LobbySpot(i++), 180f);
            }
            CurrentPhase.Value = Phase.Lobby;
        }

        public void Kill(SenalPlayer player, string cause)
        {
            if (!IsServer || !player.Alive.Value) return;
            player.Alive.Value = false;
            DropCarried(player.OwnerClientId, player.transform.position);
            player.CarriedPiece.Value = -1;
            Announce($"{player.DisplayName} {cause}", false);
            SenalEvents.RaiseKilled(player.OwnerClientId);
        }

        void DropCarried(ulong clientId, Vector3 at)
        {
            for (int i = 0; i < Pieces.Count; i++)
            {
                var ps = Pieces[i];
                if (ps.state == PieceState.Carried && ps.carrier == clientId)
                {
                    ps.state = PieceState.OnGround;
                    ps.carrier = ulong.MaxValue;
                    ps.position = new Vector3(at.x, 0.4f, at.z);
                    ps.revealUntil = NightTime.Value; // vuelve a quedar oculta: hay que marcarla otra vez
                    Pieces[i] = ps;
                }
            }
        }

        void OnClientDisconnected(ulong id)
        {
            if (OperatorId.Value == id) OperatorId.Value = ulong.MaxValue;
            if (m_CrankingClient == id) m_CrankingClient = ulong.MaxValue;
            var p = SenalPlayer.Find(id);
            DropCarried(id, p != null ? p.transform.position : ZoneLayout.CellCenter(ZoneLayout.Find('S')));
        }

        void Update()
        {
            if (!IsServer || !IsSpawned || CurrentPhase.Value != Phase.Night) return;
            var cfg = Cfg;
            float dt = Time.deltaTime;
            NightTime.Value += dt;

            // Energía
            // Se acumula el cambio y se manda cuando suma algo: antes se comparaba sólo el cambio
            // de un cuadro, y con muchos FPS nunca pasaba el umbral (el generador no cargaba).
            float drain = cfg.drainBasePerSecond + (LightsOn.Value ? cfg.drainLightsPerSecond : 0f);
            bool cranking = m_CrankingClient != ulong.MaxValue && m_CrankingClient == OperatorId.Value;
            if (GeneratorRunning.Value != cranking) GeneratorRunning.Value = cranking;
            m_PowerDelta += ((cranking ? cfg.generatorChargePerSecond : 0f) - drain) * dt;
            float power = Mathf.Clamp(Power.Value + m_PowerDelta, 0f, cfg.maxPower);
            if (Mathf.Abs(m_PowerDelta) > 0.1f || power <= 0f)
            {
                Power.Value = power;
                m_PowerDelta = 0f;
            }
            if (Power.Value <= 0f && LightsOn.Value)
            {
                LightsOn.Value = false;
                Announce("Se cortó la energía. Girá el generador.", true);
            }

            // Fusibles que saltan solos
            m_FuseTimer -= dt;
            if (m_FuseTimer <= 0f)
            {
                m_FuseTimer = Mathf.Lerp(cfg.fuseMinInterval, cfg.fuseMaxInterval, (float)m_Rng.NextDouble());
                var ok = new List<FuseFlags>();
                foreach (var f in AllFuses) if (FuseOk(f)) ok.Add(f);
                if (ok.Count > 0)
                {
                    var f = ok[m_Rng.Next(ok.Count)];
                    BlownFuses.Value |= (int)f;
                    if (f == FuseFlags.Lights) LightsOn.Value = false;
                    Announce($"¡Saltó el fusible de {FuseName(f)}! Andá a la caja de fusibles.", true);
                    PlayBangRpc(ZoneLayout.BunkerOrigin + new Vector3(-6.5f, 1.5f, 0f), 0.6f);
                }
            }

            // Sirena
            if (ActiveSiren.Value >= 0)
            {
                m_SirenTimer -= dt;
                m_SirenNoiseTimer -= dt;
                if (m_SirenNoiseTimer <= 0f)
                {
                    m_SirenNoiseTimer = 0.5f;
                    NoiseSystem.Emit(ZoneLayout.CellCenter(ZoneLayout.Sirens[ActiveSiren.Value]), cfg.sirenNoise, NoiseKind.Siren);
                }
                if (m_SirenTimer <= 0f || !FuseOk(FuseFlags.Sirens)) ActiveSiren.Value = -1;
            }

            // Pasos corriendo y piezas que siguen a quien las lleva
            m_PieceSyncTimer -= dt;
            bool syncPieces = m_PieceSyncTimer <= 0f;
            if (syncPieces) m_PieceSyncTimer = 0.25f;
            int explorers = 0, alive = 0;
            foreach (var pl in SenalPlayer.All)
            {
                ulong id = pl.OwnerClientId;
                var pos = pl.transform.position;
                if (!pl.IsOperatorRole)
                {
                    explorers++;
                    if (pl.Alive.Value) alive++;
                }
                if (m_LastPos.TryGetValue(id, out var last) && pl.Alive.Value && !pl.IsOperatorRole)
                {
                    var d = pos - last; d.y = 0f;
                    float speed = d.magnitude / Mathf.Max(dt, 0.0001f);
                    m_SprintNoiseTimer.TryGetValue(id, out var t);
                    t -= dt;
                    if (speed > (cfg.walkSpeed + cfg.sprintSpeed) * 0.5f && speed < 20f && t <= 0f)
                    {
                        NoiseSystem.Emit(pos, cfg.sprintNoise, NoiseKind.Sprint, id);
                        t = 0.35f;
                    }
                    m_SprintNoiseTimer[id] = t;
                }
                m_LastPos[id] = pos;

                if (syncPieces && pl.CarriedPiece.Value >= 0 && pl.CarriedPiece.Value < Pieces.Count)
                {
                    var ps = Pieces[pl.CarriedPiece.Value];
                    ps.position = pos;
                    Pieces[pl.CarriedPiece.Value] = ps;
                }
            }

            // Antena esperando código: se cancela si el que espera se aleja, muere o se acaba el tiempo.
            if (HasPending)
            {
                var pl = SenalPlayer.Find(PendingCarrier.Value);
                var antenna = ZoneLayout.CellCenter(ZoneLayout.Find('A'));
                if (pl == null || !pl.Alive.Value || pl.CarriedPiece.Value < 0 ||
                    Vector3.Distance(pl.transform.position, antenna) > cfg.interactDistance + 5f)
                    ClearPending();
                else if (NightTime.Value > PendingUntil.Value)
                {
                    ClearPending();
                    Announce("La antena se cansó de esperar el código. Volvé a intentar.", false);
                }
            }

            foreach (var h in HookRegistry.ServerHooks) h.OnNightTick(NightTime.Value);

            if (Delivered.Value >= PiecesTotal.Value && PiecesTotal.Value > 0)
            {
                Announce("¡La antena transmite! Sobrevivieron la noche.", false);
                EndNight(true);
            }
            else if (explorers > 0 && alive == 0)
            {
                Announce("No queda nadie afuera. La señal se perdió.", false);
                EndNight(false);
            }
        }
    }
}

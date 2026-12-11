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
        // ---- campaña ----
        /// <summary>Noche de la campaña que se juega ahora o la próxima (0 = la primera).</summary>
        public NetworkVariable<int> CampaignNight = new NetworkVariable<int>(0);
        /// <summary>Mapa armado (lo siguen todas las computadoras; cambia en el lobby, nunca en plena noche).</summary>
        public NetworkVariable<int> MapIndex = new NetworkVariable<int>(0);
        /// <summary>Cómo terminó la última noche: -1 nada, -2 perdieron, 100 campaña completa, si no la noche ganada.</summary>
        public NetworkVariable<int> Outcome = new NetworkVariable<int>(-1);
        /// <summary>Máquinas ruidosas prendidas (bit por máquina, en el orden de ZoneLayout.FindAll('K')).</summary>
        public NetworkVariable<int> MachinesOn = new NetworkVariable<int>(0);
        public Campaign.NightDef Night => Campaign.Get(CampaignNight.Value);
        /// <summary>Compuerta del búnker cerrada: -1 ninguna, 0 izquierda, 1 derecha. Cerrada corta radio y cámaras.</summary>
        public NetworkVariable<int> HatchClosed = new NetworkVariable<int>(-1);
        /// <summary>Modo silencio del búnker: todo apagado (luces, radio, cámaras).</summary>
        public NetworkVariable<bool> BunkerSilent = new NetworkVariable<bool>(false);
        /// <summary>Algo está rascando una compuerta (aviso en la consola, sin decir cuál).</summary>
        public NetworkVariable<bool> RaidAlert = new NetworkVariable<bool>(false);
        /// <summary>Quién está esperando en la antena que el Operador ingrese el código (o MaxValue).</summary>
        public NetworkVariable<ulong> PendingCarrier = new NetworkVariable<ulong>(ulong.MaxValue);
        public NetworkVariable<float> PendingUntil = new NetworkVariable<float>(0f);

        // ---- Dron ----
        public const byte DroneDocked = 0, DroneFlying = 1, DroneDown = 2;
        public NetworkVariable<byte> DroneState = new NetworkVariable<byte>(DroneDocked);
        public NetworkVariable<Vector3> DronePos = new NetworkVariable<Vector3>(Vector3.zero);
        public NetworkVariable<float> DroneYaw = new NetworkVariable<float>(0f);
        public NetworkVariable<float> DroneBattery = new NetworkVariable<float>(1f);
        public NetworkVariable<float> DroneReadyAt = new NetworkVariable<float>(0f);
        public bool DroneFlyingNow => DroneState.Value == DroneFlying;
        sbyte m_DroneFwd, m_DroneTurn;
        float m_DroneNoiseTimer;

        // ---- troleo y fantasmas (host) ----
        readonly Dictionary<ulong, float> m_ShoveReady = new Dictionary<ulong, float>();
        readonly Dictionary<ulong, float> m_SnatchReady = new Dictionary<ulong, float>();
        readonly Dictionary<ulong, float> m_GhostReady = new Dictionary<ulong, float>();

        /// <summary>Último susto de un fantasma (para linternas y reflectores que parpadean). Local en cada compu.</summary>
        public static Vector3 GhostFlickerPos;
        public static float GhostFlickerUntil = -1f;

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
        public bool CamerasOnline => HasPower && FuseOk(FuseFlags.Cameras) && !BunkerSealed;
        public bool OperatorRadioOnline => HasPower && FuseOk(FuseFlags.Radio) && !BunkerSealed;
        /// <summary>Con una compuerta cerrada o en silencio, el búnker queda incomunicado.</summary>
        public bool BunkerSealed => IsNight && (HatchClosed.Value >= 0 || BunkerSilent.Value);
        /// <summary>El Operador murió (o se fue) y nadie tomó la consola.</summary>
        public bool ConsoleEmpty => IsNight && NeedsOperator.Value && OperatorId.Value == ulong.MaxValue;
        public static string HatchName(int i) => i == 0 ? "izquierda" : "derecha";
        /// <summary>Compuertas del búnker (posición local respecto a BunkerOrigin), vistas desde la consola.</summary>
        public static Vector3 HatchLocal(int i) => new Vector3(i == 0 ? -4.5f : 4.5f, 0f, -5f);
        public static Vector3 HatchPos(int i) => ZoneLayout.BunkerOrigin + HatchLocal(i);

        // ---- ruido del Operador (lo que atrae a la criatura al búnker) ----
        /// <summary>(Host) Ruido acumulado del Operador; baja solo con el tiempo.</summary>
        public float OperatorNoise { get; private set; }
        /// <summary>(Host) Última vez que el búnker hizo ruido (rompe el silencio).</summary>
        public float LastBunkerNoise { get; private set; } = -999f;
        public void AddOperatorNoise(float v)
        {
            if (!IsServer || !IsNight) return;
            OperatorNoise += v;
            LastBunkerNoise = Time.time;
        }
        public void ResetOperatorNoise() => OperatorNoise = 0f;

        /// <summary>(Host) Lo usa el Operador-bot: sus acciones pasan como si las hiciera el Operador.</summary>
        internal static bool BotOperatorCall;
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
        bool SenderIsOperator(RpcParams p) => IsNight && (p.Receive.SenderClientId == OperatorId.Value || (BotOperatorCall && IsServer));

        float m_HatchCooldown;

        /// <summary>Cerrar una compuerta (-1 abre). Sólo una a la vez: cerrar una abre la otra.</summary>
        [Rpc(SendTo.Server)]
        public void SetHatchRpc(int side, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || side < -1 || side > 1 || side == HatchClosed.Value) return;
            if (Time.time < m_HatchCooldown) return;
            m_HatchCooldown = Time.time + 0.8f;
            int was = HatchClosed.Value;
            HatchClosed.Value = side;
            AddOperatorNoise(0.3f);
            CreatureLog.Event(side >= 0 ? $"OPERADOR cerró la compuerta {HatchName(side)}" : $"OPERADOR abrió la compuerta {HatchName(was)}");
            PlaySlamRpc(HatchPos(side >= 0 ? side : was) + Vector3.up);
        }

        /// <summary>Modo silencio: apaga todo en el búnker. Al prenderlo hace un clic, nada más.</summary>
        [Rpc(SendTo.Server)]
        public void SetSilentRpc(bool on, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || BunkerSilent.Value == on) return;
            BunkerSilent.Value = on;
            if (!on) AddOperatorNoise(0.1f);
            CreatureLog.Event(on ? "OPERADOR apagó todo (silencio)" : "OPERADOR volvió a prender todo");
        }

        /// <summary>Un jugador de campo vuelve por la escotilla del punto de salida y toma la consola vacía.</summary>
        [Rpc(SendTo.Server)]
        public void TakeConsoleRpc(RpcParams p = default) => TakeConsole(SenalPlayer.Find(p.Receive.SenderClientId));

        public void TakeConsole(SenalPlayer me)
        {
            if (me == null || !ConsoleEmpty || !me.Alive.Value || me.HiddenIn.Value >= 0) return;
            var s = ZoneLayout.CellCenter(ZoneLayout.Find('S'));
            if (Vector3.Distance(Flat(me.transform.position), Flat(s)) > Cfg.interactDistance + 2.5f) return;
            int othersAlive = 0;
            foreach (var pl in SenalPlayer.All) if (pl != me && pl.Alive.Value && !pl.IsOperatorRole) othersAlive++;
            if (othersAlive == 0) { AnnounceTo(me, "Sos el último afuera: si bajás, nadie junta las piezas."); return; }
            DropCarried(me.Id, me.transform.position);
            me.CarriedPiece.Value = -1;
            if (PendingCarrier.Value == me.Id) ClearPending();
            OperatorId.Value = me.Id;
            HatchClosed.Value = -1;
            BunkerSilent.Value = false;
            me.TeleportOwnerRpc(OperatorSpot, 0f);
            CreatureLog.Event($"CONSOLA {me.DisplayName} bajó al búnker y es el nuevo Operador");
            Announce($"{me.DisplayName} bajó al búnker: es el nuevo Operador.", false);
        }

        [Rpc(SendTo.Server)]
        public void ToggleDoorRpc(int door, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || door < 0 || door > 2) return;
            if (DroneFlyingNow) { Announce("Mientras pilotás el dron no podés usar las puertas.", true); return; }
            if (!FuseOk(FuseFlags.Doors)) { Announce("Las puertas no responden: fusible quemado.", true); return; }
            if (Power.Value < Cfg.doorCost) { Announce("No hay energía para mover la puerta.", true); return; }
            if (Time.time < m_DoorCooldown[door]) return;
            m_DoorCooldown[door] = Time.time + Cfg.doorCooldown;
            Power.Value -= Cfg.doorCost;
            DoorsClosed.Value ^= 1 << door;
            AddOperatorNoise(0.25f);
            CreatureLog.Event($"OPERADOR {(IsDoorClosed(door) ? "cerró" : "abrió")} {ZoneLayout.DoorNames[door]}");
            var pos = ZoneLayout.CellCenter(ZoneLayout.Doors[door]);
            bool closing = IsDoorClosed(door);
            NoiseSystem.Emit(pos, Cfg.doorSlamNoise + (closing ? Cfg.doorSlamExtraNoise : 0f), NoiseKind.Door);
            if (closing) PlaySlamRpc(pos + Vector3.up);
            else PlayBangRpc(pos + Vector3.up, 0.8f);
        }

        [Rpc(SendTo.Server)]
        public void SirenRpc(int siren, RpcParams p = default)
        {
            if (!SenderIsOperator(p) || siren < 0 || siren > 1) return;
            if (DroneFlyingNow) { Announce("Mientras pilotás el dron no podés usar las sirenas.", true); return; }
            if (!FuseOk(FuseFlags.Sirens)) { Announce("Las sirenas no responden: fusible quemado.", true); return; }
            if (ActiveSiren.Value >= 0) return;
            if (Power.Value < Cfg.sirenCost) { Announce("No hay energía para la sirena.", true); return; }
            Power.Value -= Cfg.sirenCost;
            ActiveSiren.Value = siren;
            AddOperatorNoise(1.2f);
            CreatureLog.Event($"OPERADOR sirena {ZoneLayout.SirenNames[siren]}");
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
            CreatureLog.Event($"OPERADOR baliza en la pieza {piece + 1}");
            Pieces[piece] = ps;
            AddOperatorNoise(0.2f);
            NoiseSystem.Emit(ps.position, Cfg.markNoise, NoiseKind.Bang);
            PlayBeaconRpc(ps.position + Vector3.up);
        }

        /// <summary>(Banco de pruebas) El código que está esperando la antena, para el Operador simulado.</summary>
        public int BenchPendingCode => HasPending ? m_PendingCode : -1;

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

        // ================= Armarios =================
        public SenalPlayer LockerOccupant(int i)
        {
            foreach (var p in SenalPlayer.All) if (p.Alive.Value && p.HiddenIn.Value == i) return p;
            return null;
        }

        [Rpc(SendTo.Server)]
        public void EnterLockerRpc(int i, RpcParams p = default) => EnterLocker(FieldPlayer(p), i);

        public void EnterLocker(SenalPlayer me, int i)
        {
            if (me == null || !IsNight || !me.Alive.Value || me.IsOperatorRole) return;
            if (me == null || i < 0 || i >= ZoneLayout.Lockers.Count || me.HiddenIn.Value >= 0) return;
            if (Vector3.Distance(Flat(me.transform.position), ZoneLayout.LockerFront(i)) > 2.6f) return;
            if (LockerOccupant(i) != null) { AnnounceTo(me, "Ese escondite está ocupado."); return; }
            me.HiddenIn.Value = i;
            CreatureLog.Event($"ESCONDITE {me.DisplayName} se metió en {ZoneLayout.HideName(i)}");
            me.TeleportOwnerRpc(ZoneLayout.LockerPos(i), ZoneLayout.LockerYaw(i));
            PlayLockerRpc(i);
            NoiseSystem.Emit(ZoneLayout.LockerFront(i), HideNoise(i), NoiseKind.Door, me.Id);
            var c = CreatureAI.Instance;
            if (c != null) c.OnPlayerHid(me, i);
        }

        [Rpc(SendTo.Server)]
        public void ExitLockerRpc(RpcParams p = default) => ExitLocker(SenalPlayer.Find(p.Receive.SenderClientId));

        public void ExitLocker(SenalPlayer me)
        {
            if (me == null || me.HiddenIn.Value < 0) return;
            if (me.Crawling.Value) return; // gateando no se puede salir
            int i = me.HiddenIn.Value;
            me.HiddenIn.Value = -1;
            CreatureLog.Event($"ESCONDITE {me.DisplayName} salió de {ZoneLayout.HideName(i)}");
            me.TeleportOwnerRpc(ZoneLayout.LockerFront(i), ZoneLayout.LockerYaw(i));
            PlayLockerRpc(i);
            NoiseSystem.Emit(ZoneLayout.LockerFront(i), HideNoise(i), NoiseKind.Door, me.Id);
        }

        /// <summary>Ruido de meterse/salir: el armario rechina, la mesa casi no suena, la rejilla un poco.</summary>
        static float HideNoise(int i)
        {
            switch (ZoneLayout.LockerKind(i))
            {
                case ZoneLayout.HideKind.Table: return 0.12f;
                case ZoneLayout.HideKind.Vent: return 0.2f;
                default: return 0.25f;
            }
        }

        // ---- conductos ----
        readonly Dictionary<SenalPlayer, float> m_CrawlEnd = new Dictionary<SenalPlayer, float>();

        [Rpc(SendTo.Server)]
        public void CrawlVentRpc(RpcParams p = default) => CrawlVent(SenalPlayer.Find(p.Receive.SenderClientId));

        /// <summary>Gatear por el conducto hasta la otra punta. Mientras gatea no lo encuentran en ninguna de las dos.</summary>
        public void CrawlVent(SenalPlayer me)
        {
            if (me == null || !IsNight || !me.Alive.Value || me.HiddenIn.Value < 0 || me.Crawling.Value) return;
            int from = me.HiddenIn.Value, to = ZoneLayout.VentPartner(from);
            if (to < 0) return;
            if (LockerOccupant(to) != null) { AnnounceTo(me, "Hay alguien en la otra punta del conducto."); return; }
            me.HiddenIn.Value = to;
            me.Crawling.Value = true;
            m_CrawlEnd[me] = Time.time + Cfg.ventCrawlSeconds;
            me.TeleportOwnerRpc(ZoneLayout.LockerPos(to), ZoneLayout.LockerYaw(to));
            CreatureLog.Event($"CONDUCTO {me.DisplayName} gatea de {ZoneLayout.HideName(from)} a {ZoneLayout.HideName(to)}");
            // Se oye un raspar metálico en las dos puntas: pista ambigua para la criatura.
            NoiseSystem.Emit(ZoneLayout.LockerFront(from), Cfg.ventCrawlNoise, NoiseKind.Door, me.Id);
            NoiseSystem.Emit(ZoneLayout.LockerFront(to), Cfg.ventCrawlNoise * 0.7f, NoiseKind.Door, me.Id);
        }

        void UpdateCrawling()
        {
            if (m_CrawlEnd.Count == 0) return;
            List<SenalPlayer> done = null;
            foreach (var kv in m_CrawlEnd)
                if (kv.Key == null || Time.time >= kv.Value || !kv.Key.Alive.Value || kv.Key.HiddenIn.Value < 0) (done ??= new List<SenalPlayer>()).Add(kv.Key);
            if (done == null) return;
            foreach (var p in done) { if (p != null) p.Crawling.Value = false; m_CrawlEnd.Remove(p); }
        }

        /// <summary>Se le acabó el aire adentro del armario.</summary>
        [Rpc(SendTo.Server)]
        public void GaspRpc(RpcParams p = default) => Gasp(SenalPlayer.Find(p.Receive.SenderClientId));

        public void Gasp(SenalPlayer me)
        {
            if (me == null || !me.Alive.Value || me.HiddenIn.Value < 0) return;
            CreatureLog.Event($"JADEO {me.DisplayName} se quedó sin aire en el armario {me.HiddenIn.Value + 1}");
            NoiseSystem.Emit(ZoneLayout.LockerFront(me.HiddenIn.Value), Cfg.gaspNoise, NoiseKind.Voice, me.Id);
            PlayGaspRpc(me.transform.position + Vector3.up * 1.5f);
        }

        [Rpc(SendTo.ClientsAndHost)]
        public void PlayLockerRpc(int i)
        {
            WorldBuilder.Instance?.SwingLocker(i);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void PlayGaspRpc(Vector3 pos)
        {
            WorldBuilder.PlayOneShot3D(Procedural.GaspClip, pos, 1f);
        }

        void AnnounceTo(SenalPlayer p, string text)
        {
            if (!p.IsBot) AnnounceLocalRpc(text, RpcTarget.Single(p.OwnerClientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        void AnnounceLocalRpc(string text, RpcParams p = default)
        {
            Announcements.Add((text, Time.time));
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ================= Dron =================
        [Rpc(SendTo.Server)]
        public void DroneLaunchRpc(bool launch, RpcParams p = default)
        {
            if (!SenderIsOperator(p)) return;
            if (!launch)
            {
                if (DroneFlyingNow) DroneState.Value = DroneDocked;
                return;
            }
            if (DroneState.Value == DroneFlying) return;
            if (NightTime.Value < DroneReadyAt.Value) { Announce("El dron todavía no está listo.", true); return; }
            if (DroneBattery.Value < 0.2f) { Announce("El dron tiene poca batería: esperá que cargue.", true); return; }
            var s = ZoneLayout.CellCenter(ZoneLayout.Find('S'));
            DronePos.Value = s + Vector3.up * Cfg.droneHeight;
            // Sale mirando hacia el lado más despejado.
            var sc = ZoneLayout.Find('S');
            int best = 0, bestLen = -1;
            var dirs = new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) };
            for (int d = 0; d < 4; d++)
            {
                int len = 0;
                while (len < 30 && ZoneLayout.Walkable(sc.x + dirs[d].x * (len + 1), sc.y + dirs[d].y * (len + 1), DoorsClosed.Value)) len++;
                if (len > bestLen) { bestLen = len; best = d; }
            }
            var w = ZoneLayout.CellCenter(sc + dirs[best]) - ZoneLayout.CellCenter(sc);
            DroneYaw.Value = Mathf.Atan2(w.x, w.z) * Mathf.Rad2Deg;
            m_DroneFwd = 0; m_DroneTurn = 0;
            DroneState.Value = DroneFlying;
        }

        [Rpc(SendTo.Server)]
        public void DroneInputRpc(sbyte forward, sbyte turn, RpcParams p = default)
        {
            if (!SenderIsOperator(p)) return;
            m_DroneFwd = (sbyte)Mathf.Clamp(forward, -1, 1);
            m_DroneTurn = (sbyte)Mathf.Clamp(turn, -1, 1);
        }

        void DroneDestroyed(string why)
        {
            DroneState.Value = DroneDown;
            DroneReadyAt.Value = NightTime.Value + Cfg.droneRebuildSeconds;
            PlayBangRpc(DronePos.Value, 1f);
            Announce(why, true);
        }

        void UpdateDrone(SenalConfig cfg, float dt)
        {
            if (DroneState.Value == DroneDown && NightTime.Value >= DroneReadyAt.Value)
            {
                DroneState.Value = DroneDocked;
                DroneBattery.Value = 0.5f;
                Announce("Hay un dron nuevo listo en la consola.", true);
            }
            if (DroneState.Value == DroneDocked)
            {
                if (DroneBattery.Value < 1f) DroneBattery.Value = Mathf.Min(1f, DroneBattery.Value + cfg.droneRechargePerSecond / cfg.droneBatterySeconds * dt);
                return;
            }
            if (DroneState.Value != DroneFlying) return;

            DroneBattery.Value = Mathf.Max(0f, DroneBattery.Value - dt / cfg.droneBatterySeconds);
            if (DroneBattery.Value <= 0f) { DroneDestroyed("El dron se quedó sin batería y se cayó."); return; }

            float yaw = DroneYaw.Value + m_DroneTurn * cfg.droneTurnSpeed * dt;
            DroneYaw.Value = yaw;
            if (m_DroneFwd != 0)
            {
                var dir = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * m_DroneFwd;
                var next = DronePos.Value + dir * cfg.droneSpeed * dt;
                // Choca con paredes, puertas cerradas y contenedores (mira un poco adelante).
                var probe = ZoneLayout.WorldToCell(next + dir * 0.5f);
                if (ZoneLayout.InZone(next) && ZoneLayout.Walkable(probe.x, probe.y, DoorsClosed.Value)) DronePos.Value = next;
            }

            m_DroneNoiseTimer -= dt;
            if (m_DroneNoiseTimer <= 0f)
            {
                m_DroneNoiseTimer = 0.5f;
                NoiseSystem.Emit(DronePos.Value, cfg.droneNoise, NoiseKind.Bang);
            }
            var c = CreatureAI.Instance;
            if (c != null)
            {
                var a = c.transform.position; a.y = 0f;
                var b = DronePos.Value; b.y = 0f;
                if (Vector3.Distance(a, b) < cfg.droneCatchDistance) DroneDestroyed("¡La criatura bajó el dron!");
            }
        }

        // ================= troleo de los de campo =================
        static bool Ready(Dictionary<ulong, float> map, ulong id, float cooldown)
        {
            if (map.TryGetValue(id, out var t) && Time.time < t) return false;
            map[id] = Time.time + cooldown;
            return true;
        }

        SenalPlayer FieldPlayer(RpcParams p)
        {
            var pl = SenalPlayer.Find(p.Receive.SenderClientId);
            return pl != null && IsNight && pl.Alive.Value && !pl.IsOperatorRole ? pl : null;
        }

        [Rpc(SendTo.Server)]
        public void ShoveRpc(ulong target, RpcParams p = default)
        {
            var me = FieldPlayer(p);
            var other = SenalPlayer.Find(target);
            if (me == null || other == null || other == me || !other.Alive.Value || other.IsOperatorRole) return;
            if (Vector3.Distance(me.transform.position, other.transform.position) > Cfg.shoveRange + 1f) return;
            if (!Ready(m_ShoveReady, me.Id, Cfg.shoveCooldown)) return;
            var dir = other.transform.position - me.transform.position; dir.y = 0f;
            other.ShoveOwnerRpc(dir.normalized * Cfg.shoveForce);
            NoiseSystem.Emit(other.transform.position, Cfg.shoveNoise, NoiseKind.Bang, other.Id);
            PlayBangRpc(other.transform.position + Vector3.up, 0.35f);
        }

        [Rpc(SendTo.Server)]
        public void SnatchFlashlightRpc(ulong target, RpcParams p = default)
        {
            var me = FieldPlayer(p);
            var other = SenalPlayer.Find(target);
            if (me == null || other == null || other == me || !other.Alive.Value) return;
            if (Vector3.Distance(me.transform.position, other.transform.position) > Cfg.flashlightSnatchRange + 1f) return;
            if (!Ready(m_SnatchReady, me.Id, Cfg.flashlightSnatchCooldown)) return;
            other.FlashlightOffOwnerRpc();
        }

        [Rpc(SendTo.Server)]
        public void ThrowFirecrackerRpc(Vector3 origin, Vector3 dir, RpcParams p = default)
        {
            var me = FieldPlayer(p);
            if (me == null || me.Firecrackers.Value <= 0) return;
            if (Vector3.Distance(origin, me.transform.position) > 3f) origin = me.transform.position + Vector3.up * 1.6f;
            dir = dir.sqrMagnitude > 0.01f ? dir.normalized : me.transform.forward;
            me.Firecrackers.Value--;
            CreatureLog.Event($"PETARDO de {me.DisplayName}");
            float dist = Cfg.throwDistance;
            var land = origin + dir * dist;
            if (Physics.Raycast(origin, dir, out var hit, dist, ~0, QueryTriggerInteraction.Ignore)) land = hit.point - dir * 0.4f;
            land.y = 0.05f;
            FirecrackerRpc(land, Cfg.firecrackerFuse);
            StartCoroutine(FirecrackerBoom(land, Cfg.firecrackerFuse));
        }

        System.Collections.IEnumerator FirecrackerBoom(Vector3 at, float fuse)
        {
            yield return new WaitForSeconds(fuse);
            if (IsNight) NoiseSystem.Emit(at, Cfg.firecrackerNoise, NoiseKind.Bang);
        }

        // ================= fantasmas =================
        SenalPlayer Ghost(RpcParams p)
        {
            var pl = SenalPlayer.Find(p.Receive.SenderClientId);
            return pl != null && IsNight && !pl.Alive.Value && !pl.IsOperatorRole && Ready(m_GhostReady, pl.Id, Cfg.ghostCooldown) ? pl : null;
        }

        /// <summary>E de fantasma: las linternas y reflectores cerca parpadean.</summary>
        [Rpc(SendTo.Server)]
        public void GhostFlickerRpc(RpcParams p = default)
        {
            var g = Ghost(p);
            if (g != null) GhostFlickerClientRpc(g.transform.position, Cfg.ghostFlickerSeconds);
        }

        /// <summary>G de fantasma: un golpe que la criatura oye.</summary>
        [Rpc(SendTo.Server)]
        public void GhostKnockRpc(RpcParams p = default)
        {
            var g = Ghost(p);
            if (g == null) return;
            var at = g.transform.position; at.y = Mathf.Clamp(at.y, 0.5f, 3f);
            NoiseSystem.Emit(at, Cfg.ghostKnockNoise, NoiseKind.Bang);
            PlayBangRpc(at, 0.9f);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void GhostFlickerClientRpc(Vector3 pos, float seconds)
        {
            GhostFlickerPos = pos;
            GhostFlickerUntil = Time.time + seconds;
        }

        [Rpc(SendTo.ClientsAndHost)]
        void FirecrackerRpc(Vector3 at, float fuse)
        {
            WorldBuilder.SpawnFirecracker(at, fuse);
        }

        [Rpc(SendTo.ClientsAndHost)]
        public void PlayRaidSoundRpc(byte kind, Vector3 pos, float volume)
        {
            var clip = kind == 0 ? Procedural.FootstepClip : kind == 1 ? Procedural.ScratchClip : kind == 2 ? Procedural.BangClip : Procedural.SlamClip;
            WorldBuilder.PlayOneShot3D(clip, pos, volume);
        }

        [Rpc(SendTo.ClientsAndHost)]
        void PlaySlamRpc(Vector3 pos)
        {
            WorldBuilder.PlayOneShot3D(Procedural.SlamClip, pos, 1f);
        }

        [Rpc(SendTo.Server)]
        public void ResetFuseRpc(int fuse, RpcParams p = default)
        {
            if (!SenderIsOperator(p)) return;
            BlownFuses.Value &= ~fuse;
        }

        // ================= RPCs de los de campo =================
        [Rpc(SendTo.Server)]
        public void PickupRpc(int piece, RpcParams p = default) => Pickup(SenalPlayer.Find(p.Receive.SenderClientId), piece);

        public void Pickup(SenalPlayer player, int piece)
        {
            if (!IsNight || piece < 0 || piece >= Pieces.Count) return;
            if (player == null || !player.Alive.Value || player.IsOperatorRole || player.CarriedPiece.Value >= 0) return;
            var ps = Pieces[piece];
            if (ps.state != PieceState.OnGround || !IsRevealed(piece)) return;
            if (Vector3.Distance(player.transform.position, ps.position) > Cfg.interactDistance + 1.5f) return;
            ps.state = PieceState.Carried;
            ps.carrier = player.Id;
            Pieces[piece] = ps;
            player.CarriedPiece.Value = piece;
        }

        [Rpc(SendTo.Server)]
        public void DeliverRpc(RpcParams p = default) => Deliver(SenalPlayer.Find(p.Receive.SenderClientId));

        public void Deliver(SenalPlayer player)
        {
            if (!IsNight) return;
            if (player == null || !player.Alive.Value || player.CarriedPiece.Value < 0) return;
            var antenna = ZoneLayout.CellCenter(ZoneLayout.Find('A'));
            if (Vector3.Distance(player.transform.position, antenna) > Cfg.interactDistance + 3f) return;
            if (NeedsOperator.Value)
            {
                if (HasPending) return; // ya hay alguien esperando el código
                PendingCarrier.Value = player.Id;
                PendingUntil.Value = NightTime.Value + Cfg.codeTimeout;
                m_PendingCode = m_Rng.Next(100, 1000);
                ShowCodeRpc(player.Id, m_PendingCode);
                if (player.IsBot) Announce($"{player.DisplayName} por radio: \"Estoy en la antena, el código es {m_PendingCode}\"", true);
                else Announce($"{player.DisplayName} está en la antena: dictale el código al Operador por radio.", false);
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
            CreatureLog.Event($"PIEZA entregada por {player.DisplayName} ({Delivered.Value}/{PiecesTotal.Value})");
            SenalEvents.RaiseDelivered(Delivered.Value);
            Announce($"{player.DisplayName} conectó una pieza a la antena ({Delivered.Value}/{PiecesTotal.Value}).", false);
        }

        /// <summary>Tecla G: grito de prueba, para probar la criatura sin micrófono.</summary>
        [Rpc(SendTo.Server)]
        public void ScreamTestRpc(RpcParams p = default)
        {
            var player = SenalPlayer.Find(p.Receive.SenderClientId);
            if (player == null || !player.Alive.Value) return;
            NoiseSystem.Emit(player.transform.position, Cfg.screamTestNoise, NoiseKind.Test, player.Id);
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
            m_Rng = SenalRandom.Make();
            var night = Night;
            UseMap(night.Map);
            Outcome.Value = -1;
            m_Machines = ZoneLayout.FindAll('K');
            int machines = 0;
            if (night.Machines) for (int i = 0; i < m_Machines.Count; i++) if (m_Rng.NextDouble() < 0.5) machines |= 1 << i;
            MachinesOn.Value = machines;
            m_MachineTimers.Clear();
            for (int i = 0; i < m_Machines.Count; i++) m_MachineTimers.Add(R(cfg.machineMinSeconds, cfg.machineMaxSeconds));
            m_EventTimer = R(cfg.eventMinSeconds, cfg.eventMaxSeconds);
            m_NextTip = 0;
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
            HatchClosed.Value = -1;
            BunkerSilent.Value = false;
            RaidAlert.Value = false;
            OperatorNoise = 0f;
            LastBunkerNoise = -999f;

            // Sorteo de piezas: algunas detrás de puertas, para que haga falta el Operador.
            var all = ZoneLayout.FindAll('p');
            var open = ZoneLayout.ReachableWithDoorsClosed();
            var gated = all.FindAll(c => !open.Contains(c));
            var free = all.FindAll(c => open.Contains(c));
            Pieces.Clear();
            int count = Mathf.Min(night.Pieces, all.Count);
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

            CreatureLog.BeginNight();
            DroneState.Value = DroneDocked;
            DroneBattery.Value = 1f;
            DroneReadyAt.Value = 0f;
            m_ShoveReady.Clear(); m_SnatchReady.Clear(); m_GhostReady.Clear();

            int e = 0;
            foreach (var pl in SenalPlayer.All)
            {
                pl.Alive.Value = true;
                pl.CarriedPiece.Value = -1;
                pl.Firecrackers.Value = cfg.firecrackersPerPlayer;
                pl.HiddenIn.Value = -1;
                if (pl.IsOperatorRole) pl.TeleportOwnerRpc(OperatorSpot, 0f);
                else pl.TeleportOwnerRpc(ExplorerSpot(e++), 0f);
            }

            var net = SenalNet.Instance;
            if (net != null && net.creaturePrefab != null)
            {
                // Entra por un lugar distinto cada vez.
                // (nunca pegada a la salida, donde arrancan los de campo).
                var exit = ZoneLayout.Find('S');
                var entries = ZoneLayout.FindAll('M');
                var far = entries.FindAll(c => Vector2Int.Distance(c, exit) >= ZoneLayout.ScaledCells(10));
                if (far.Count == 0) far = entries;
                var pos = ZoneLayout.CellCenter(far[m_Rng.Next(far.Count)]);
                var go = Instantiate(net.creaturePrefab, pos, Quaternion.identity);
                m_Creature = go.GetComponent<NetworkObject>();
                m_Creature.Spawn(true);
            }

            CurrentPhase.Value = Phase.Night;
            Announce(night.Intro, false);
            Announce(needsOp
                ? "Las piezas no se ven hasta que el Operador las marca. Las puertas las abre él."
                : "Encuentren las piezas y conéctenlas a la antena.", false);
            foreach (var h in HookRegistry.ServerHooks) h.OnNightStarted();
        }

        /// <summary>(Banco de pruebas) Termina la noche por tiempo.</summary>
        public void BenchEndNight(string label) { if (IsNight) EndNight(false, label); }

        void EndNight(bool won, string label = null)
        {
            CreatureLog.EndNight(label ?? (won ? "GANARON" : "PERDIERON"));
            ClearPending();
            DroneState.Value = DroneDocked;
            CurrentPhase.Value = won ? Phase.Won : Phase.Lost;
            LightsOn.Value = false;
            ActiveSiren.Value = -1;
            if (m_Creature != null && m_Creature.IsSpawned) m_Creature.Despawn(true);
            m_Creature = null;
            MachinesOn.Value = 0;
            if (won)
            {
                int done = CampaignNight.Value;
                if (done + 1 < Campaign.Count) { CampaignNight.Value = done + 1; Outcome.Value = done; }
                else { CampaignNight.Value = 0; Outcome.Value = 100; CreatureDirector.ResetCampaign(); }
            }
            else
            {
                CampaignNight.Value = 0;
                Outcome.Value = -2;
                CreatureDirector.ResetCampaign();
            }
            CreatureLog.Event($"CAMPAÑA {(won ? "ganaron" : "perdieron")}: la próxima es la noche {CampaignNight.Value + 1} ({Night.Name})");
            foreach (var h in HookRegistry.ServerHooks) h.OnNightEnded(won);
        }

        /// <summary>(Banco de pruebas) Gana la noche en el acto.</summary>
        public void BenchWinNight() { if (IsNight) EndNight(true, "GANARON (banco)"); }

        /// <summary>(Banco de pruebas) Empieza la campaña de cero en la noche dada.</summary>
        public void BenchResetCampaign(int night)
        {
            CreatureDirector.ResetCampaign();
            CampaignNight.Value = Mathf.Clamp(night, 0, Campaign.Count - 1);
            Outcome.Value = -1;
            UseMap(Night.Map);
        }

        void UseMap(int map)
        {
            ZoneLayout.Use(map);
            MapIndex.Value = map;
            WorldBuilder.Instance?.SyncMap();
        }

        // ---- eventos de la noche: azar para que nunca sean 10 minutos iguales ----
        List<Vector2Int> m_Machines = new List<Vector2Int>();
        readonly List<float> m_MachineTimers = new List<float>();
        float m_EventTimer;
        int m_NextTip;
        float R(float a, float b) => a + (float)m_Rng.NextDouble() * (b - a);

        /// <summary>(Host) Cuánto le llega a la criatura un ruido en ese lugar (1 = todo; menos si hay una máquina andando cerca).</summary>
        public float MachineMask(Vector3 pos)
        {
            int on = MachinesOn.Value;
            if (on == 0) return 1f;
            for (int i = 0; i < m_Machines.Count; i++)
                if ((on & (1 << i)) != 0 && Vector3.Distance(Flat(pos), Flat(ZoneLayout.CellCenter(m_Machines[i]))) < Cfg.machineMaskRadius)
                    return Cfg.machineMaskFactor;
            return 1f;
        }

        void UpdateNightEvents(float dt)
        {
            var cfg = Cfg;
            var night = Night;
            // Consejos de la radio (en la noche 1 son el tutorial).
            if (night.Tips != null && m_NextTip < night.Tips.Length && NightTime.Value >= night.Tips[m_NextTip].at)
                Announce(night.Tips[m_NextTip++].text, false);

            // Máquinas: se prenden y apagan solas. Al arrancar dan un golpe que se oye lejos.
            if (night.Machines && cfg.nightEventsEnabled)
                for (int i = 0; i < m_Machines.Count && i < m_MachineTimers.Count; i++)
                {
                    m_MachineTimers[i] -= dt;
                    if (m_MachineTimers[i] > 0f) continue;
                    m_MachineTimers[i] = R(cfg.machineMinSeconds, cfg.machineMaxSeconds);
                    MachinesOn.Value ^= 1 << i;
                    if ((MachinesOn.Value & (1 << i)) != 0)
                    {
                        var mp = ZoneLayout.CellCenter(m_Machines[i]);
                        NoiseSystem.Emit(mp, 0.6f, NoiseKind.Bang);
                        PlayBangRpc(mp + Vector3.up, 0.7f);
                    }
                }

            if (!cfg.nightEventsEnabled) return;
            // Algo se cae lejos de todos: la criatura va a ver (y los de campo se asustan).
            float inten = CreatureDirector.Current != null ? CreatureDirector.Current.Intensity : 1f;
            m_EventTimer -= dt * inten;
            if (m_EventTimer <= 0f)
            {
                m_EventTimer = R(cfg.eventMinSeconds, cfg.eventMaxSeconds);
                var spot = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(new Vector2Int(ZoneLayout.Width / 2, ZoneLayout.Height / 2), ZoneLayout.Width / 2, m_Rng));
                bool nearSomeone = false;
                foreach (var p in SenalPlayer.All) if (p.Alive.Value && !p.IsOperatorRole && Vector3.Distance(Flat(p.transform.position), Flat(spot)) < 12f) nearSomeone = true;
                if (!nearSomeone)
                {
                    NoiseSystem.Emit(spot, 0.75f, NoiseKind.Bang);
                    PlaySlamRpc(spot + Vector3.up * 2f);
                    CreatureLog.Event($"EVENTO algo se cayó en {ZoneLayout.WorldToCell(spot)}");
                }
            }
        }

        public void ReturnToLobby()
        {
            if (!IsServer) return;
            if (m_Creature != null && m_Creature.IsSpawned) m_Creature.Despawn(true);
            m_Creature = null;
            ClearPending();
            Pieces.Clear();
            DoorsClosed.Value = 0;
            UseMap(Night.Map); // en el lobby se arma el lugar de la próxima noche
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
            if (player.BenchImmortal) { CreatureLog.Event($"(inmortal) {player.DisplayName} habría muerto: {cause}"); return; }
            bool wasOperator = player.IsOperatorRole;
            player.Alive.Value = false;
            CreatureDirector.Current?.RecordDeath();
            CreatureLog.Event($"MUERTE {player.DisplayName} {cause}");
            if (wasOperator)
            {
                // La consola queda vacía: cualquiera de campo puede volver a tomarla.
                OperatorId.Value = ulong.MaxValue;
                HatchClosed.Value = -1;
                BunkerSilent.Value = false;
                RaidAlert.Value = false;
                // Su fantasma sale a la zona por la escotilla: desde ahí puede seguir susurrando por radio.
                player.TeleportOwnerRpc(ZoneLayout.CellCenter(ZoneLayout.Find('S')) + Vector3.up * 1.5f, 0f);
                Announce("La consola quedó vacía: alguien tiene que volver al búnker por la escotilla de la salida.", false);
            }
            player.HiddenIn.Value = -1;
            DropCarried(player.Id, player.transform.position);
            player.CarriedPiece.Value = -1;
            Announce($"{player.DisplayName} {cause}", false);
            SenalEvents.RaiseKilled(player.Id);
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
                ulong id = pl.Id;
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

            UpdateDrone(cfg, dt);
            UpdateCrawling();
            UpdateNightEvents(dt);
            OperatorNoise *= Mathf.Exp(-dt / 60f);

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

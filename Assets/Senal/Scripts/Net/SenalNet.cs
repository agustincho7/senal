using System;
using Netcode.Transports;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Arranque de red. Dos modos:
    ///  - Local: UnityTransport por IP (127.0.0.1 o LAN). Sirve para probar sin Steam,
    ///    con varias ventanas o con Multiplayer Play Mode.
    ///  - Steam: lobby de Steam + SteamNetworkingSockets (P2P por el relay de Valve, sin abrir puertos).
    /// </summary>
    public class SenalNet : MonoBehaviour
    {
        public enum Mode { None, Local, Steam }

        public static SenalNet Instance { get; private set; }
        public static string LocalPlayerName = "Jugador";

        [Tooltip("Prefab con NetworkObject + GameState (lo asigna Señal > Preparar proyecto).")]
        public GameObject gameStatePrefab;
        [Tooltip("Prefab con NetworkObject + NetworkTransform + CreatureAI.")]
        public GameObject creaturePrefab;

        public Mode CurrentMode { get; private set; }
        public string Status { get; set; } = "";
        public bool IsConnected => m_Nm != null && (m_Nm.IsClient || m_Nm.IsServer);
        public bool IsHost => m_Nm != null && m_Nm.IsHost;
        public NetworkManager Manager => m_Nm;

        NetworkManager m_Nm;
        UnityTransport m_Utp;
        SteamNetworkingSocketsTransport m_SteamTransport;
        SteamLobby m_Steam;

        void Awake()
        {
            Instance = this;
            Application.runInBackground = true; // imprescindible para probar varias ventanas
            m_Nm = FindAnyObjectByType<NetworkManager>();
            if (m_Nm == null)
            {
                Debug.LogError("[Señal] No hay NetworkManager en la escena. Corré 'Señal > Preparar proyecto'.");
                return;
            }
            m_Utp = m_Nm.GetComponent<UnityTransport>();
            m_SteamTransport = m_Nm.GetComponent<SteamNetworkingSocketsTransport>();
            m_Steam = GetComponent<SteamLobby>();
            if (m_Steam == null) m_Steam = gameObject.AddComponent<SteamLobby>();

            LocalPlayerName = PlayerPrefs.GetString("senal_nombre", Environment.UserName);

            m_Nm.NetworkConfig.ConnectionApproval = true;
            m_Nm.ConnectionApprovalCallback = Approve;
            m_Nm.OnServerStarted += OnServerStarted;
            m_Nm.OnClientDisconnectCallback += OnClientDisconnect;
            m_Nm.OnClientConnectedCallback += OnClientConnected;
            m_Nm.OnClientStopped += OnClientStopped;

            CheckPrefabs();
        }

        void Start()
        {
            // Atajos por línea de comandos para probar rápido con builds:
            //   Senal.exe -senal-host          crea partida local
            //   Senal.exe -senal-join 1.2.3.4  se une por IP
            //   +connect_lobby <id>            lo pone Steam al aceptar una invitación con el juego cerrado
            // Steam se inicia al abrir el juego (si está abierto): así figura "jugando a Spacewar"
            // y las invitaciones del chat de Steam llegan aunque todavía no hayas creado un lobby.
            if (m_Steam.Init()) Debug.Log($"[Señal] Steam iniciado como {LocalPlayerName}.");
            else Debug.Log($"[Señal] Steam no disponible: {m_Steam.Error} (el modo local funciona igual).");

            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-senal-host") StartLocalHost();
                else if (args[i] == "-senal-join" && i + 1 < args.Length) StartLocalClient(args[i + 1]);
                else if (args[i] == "+connect_lobby") m_Steam.Init();
            }
        }

        void CheckPrefabs()
        {
            foreach (var go in new[] { gameStatePrefab, creaturePrefab, m_Nm.NetworkConfig.PlayerPrefab })
            {
                if (go == null) { Debug.LogError("[Señal] Falta un prefab en SenalNet o NetworkManager. Corré 'Señal > Preparar proyecto'."); continue; }
                var no = go.GetComponent<NetworkObject>();
                if (no == null || no.PrefabIdHash == 0)
                    Debug.LogError($"[Señal] El prefab {go.name} no tiene id de red. Corré 'Señal > Preparar proyecto' otra vez.");
            }
        }

        // ================= modo local =================
        public const ushort DefaultPort = 7777;

        public bool StartLocalHost(ushort port = DefaultPort)
        {
            if (IsConnected) return false;
            m_Nm.NetworkConfig.NetworkTransport = m_Utp;
            m_Utp.SetConnectionData("127.0.0.1", port, "0.0.0.0");
            CurrentMode = Mode.Local;
            bool ok = m_Nm.StartHost();
            Status = ok ? $"Host local en el puerto {port}." : "No se pudo crear la partida (¿puerto ocupado?).";
            if (ok) VoiceNet.Init(m_Nm);
            return ok;
        }

        public bool StartLocalClient(string ip, ushort port = DefaultPort)
        {
            if (IsConnected) return false;
            m_Nm.NetworkConfig.NetworkTransport = m_Utp;
            m_Utp.SetConnectionData(ip.Trim(), port);
            CurrentMode = Mode.Local;
            bool ok = m_Nm.StartClient();
            Status = ok ? $"Conectando a {ip}:{port}..." : "No se pudo iniciar el cliente.";
            if (ok) VoiceNet.Init(m_Nm);
            return ok;
        }

        // ================= modo Steam =================
        public void StartSteamHost()
        {
            if (IsConnected) return;
            if (!m_Steam.Init()) { Status = m_Steam.Error; return; }
            Status = "Creando lobby de Steam...";
            m_Steam.CreateLobby(() =>
            {
                m_Nm.NetworkConfig.NetworkTransport = m_SteamTransport;
                CurrentMode = Mode.Steam;
                bool ok = m_Nm.StartHost();
                Status = ok ? "Lobby creado. Invitá a tus amigos con el botón o desde Steam." : "No se pudo iniciar el host de Steam.";
                if (ok) VoiceNet.Init(m_Nm);
                else m_Steam.Leave();
            });
        }

        public void JoinSteamHost(ulong hostSteamId)
        {
            if (IsConnected) return;
            m_SteamTransport.ConnectToSteamID = hostSteamId;
            m_Nm.NetworkConfig.NetworkTransport = m_SteamTransport;
            CurrentMode = Mode.Steam;
            bool ok = m_Nm.StartClient();
            Status = ok ? "Conectando con el host por Steam..." : "No se pudo iniciar el cliente de Steam.";
            if (ok) VoiceNet.Init(m_Nm);
        }

        public void Disconnect()
        {
            if (m_Nm != null && (m_Nm.IsClient || m_Nm.IsServer)) m_Nm.Shutdown();
            if (m_Steam != null) m_Steam.Leave();
            Cleanup();
            Status = "Desconectado.";
        }

        void Cleanup()
        {
            VoiceNet.Shutdown();
            CurrentMode = Mode.None;
            SenalPlayer.UiBlocksInput = false;
            OperatorConsole.Close();
            GameState.Announcements.Clear();
            var cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetParent(null);
                cam.transform.SetPositionAndRotation(ZoneLayout.BunkerOrigin + new Vector3(0f, 2.2f, -3.5f), Quaternion.Euler(15f, 0f, 0f));
            }
        }

        // ================= callbacks =================
        void Approve(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            bool lobby = GameState.Instance == null || GameState.Instance.CurrentPhase.Value == Phase.Lobby;
            bool full = m_Nm.ConnectedClientsIds.Count >= 6;
            response.Approved = lobby && !full;
            response.CreatePlayerObject = true;
            response.Position = GameState.LobbySpot(m_Nm.ConnectedClientsIds.Count);
            response.Rotation = Quaternion.Euler(0f, 180f, 0f);
            response.Pending = false;
            if (!lobby) response.Reason = "La noche ya empezó. Esperá a que vuelvan al lobby.";
            else if (full) response.Reason = "La partida está llena (máximo 6).";
        }

        void OnClientConnected(ulong clientId)
        {
            Debug.Log($"[Señal] Cliente {clientId} conectado ({(m_Nm.IsServer ? "visto desde el host" : "yo")}).");
        }

        void OnServerStarted()
        {
            Debug.Log($"[Señal] Host iniciado ({CurrentMode}).");
            if (gameStatePrefab == null) { Debug.LogError("[Señal] Falta gameStatePrefab."); return; }
            var go = Instantiate(gameStatePrefab);
            go.GetComponent<NetworkObject>().Spawn();
        }

        void OnClientDisconnect(ulong clientId)
        {
            if (m_Nm.IsServer) return;
            if (clientId == m_Nm.LocalClientId || clientId == NetworkManager.ServerClientId)
            {
                var reason = m_Nm.DisconnectReason;
                Status = string.IsNullOrEmpty(reason) ? "Se cortó la conexión con el host." : reason;
            }
        }

        void OnClientStopped(bool wasHost)
        {
            if (m_Steam != null) m_Steam.Leave();
            Cleanup();
        }

        void OnDestroy()
        {
            if (m_Nm != null)
            {
                m_Nm.OnServerStarted -= OnServerStarted;
                m_Nm.OnClientDisconnectCallback -= OnClientDisconnect;
                m_Nm.OnClientConnectedCallback -= OnClientConnected;
                m_Nm.OnClientStopped -= OnClientStopped;
            }
        }
    }
}

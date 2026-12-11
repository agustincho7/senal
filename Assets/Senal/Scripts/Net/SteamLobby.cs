using System;
using System.Collections.Generic;
using Steamworks;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Lobby e invitaciones de Steam (Steamworks.NET). Con el App ID 480 (Spacewar)
    /// para pruebas: necesita Steam abierto y steam_appid.txt con "480".
    /// </summary>
    public class SteamLobby : MonoBehaviour
    {
        public static SteamLobby Instance { get; private set; }

        public bool Initialized { get; private set; }
        public string Error { get; private set; } = "";
        public CSteamID CurrentLobby { get; private set; } = CSteamID.Nil;
        public bool InLobby => CurrentLobby != CSteamID.Nil;

        Callback<GameLobbyJoinRequested_t> m_JoinRequested;
        Callback<LobbyEnter_t> m_LobbyEnter;
        CallResult<LobbyCreated_t> m_LobbyCreated;
        Action m_OnCreated;
        bool m_CreatingAsHost;

        void Awake()
        {
            Instance = this;
        }

        /// <summary>Inicia Steam la primera vez que se usa. En modo local nunca se llama.</summary>
        public bool Init()
        {
            if (Initialized) return true;
            try
            {
                Initialized = SteamAPI.Init();
            }
            catch (DllNotFoundException e)
            {
                Error = "Falta la DLL de Steam: " + e.Message;
                return false;
            }
            if (!Initialized)
            {
                Error = "No se pudo iniciar Steam. ¿Está Steam abierto y existe steam_appid.txt con 480 al lado del juego (o en la raíz del proyecto, en el editor)?";
                return false;
            }
            Error = "";
            m_JoinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            m_LobbyEnter = Callback<LobbyEnter_t>.Create(OnLobbyEnter);
            m_LobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            SteamNetworkingUtils.InitRelayNetworkAccess();
            SenalNet.LocalPlayerName = SteamFriends.GetPersonaName();
            CheckCommandLine();
            return true;
        }

        void Update()
        {
            if (Initialized) SteamAPI.RunCallbacks();
        }

        void OnApplicationQuit()
        {
            if (!Initialized) return;
            Leave();
            SteamAPI.Shutdown();
            Initialized = false;
        }

        public void CreateLobby(Action onCreated)
        {
            if (!Init()) return;
            m_OnCreated = onCreated;
            m_CreatingAsHost = true;
            var call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 6);
            m_LobbyCreated.Set(call);
        }

        void OnLobbyCreated(LobbyCreated_t r, bool ioFailure)
        {
            if (ioFailure || r.m_eResult != EResult.k_EResultOK)
            {
                Error = "No se pudo crear el lobby: " + r.m_eResult;
                m_CreatingAsHost = false;
                return;
            }
            CurrentLobby = new CSteamID(r.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyData(CurrentLobby, "senal_host", SteamUser.GetSteamID().m_SteamID.ToString());
            SteamMatchmaking.SetLobbyData(CurrentLobby, "senal_ver", "proto1");
            m_OnCreated?.Invoke();
            m_OnCreated = null;
        }

        public void Join(CSteamID lobby)
        {
            if (!Init()) return;
            m_CreatingAsHost = false;
            SteamMatchmaking.JoinLobby(lobby);
        }

        void OnJoinRequested(GameLobbyJoinRequested_t r)
        {
            // Aceptaste una invitación desde el overlay de Steam.
            if (SenalNet.Instance != null && SenalNet.Instance.IsConnected) SenalNet.Instance.Disconnect();
            Join(r.m_steamIDLobby);
        }

        void OnLobbyEnter(LobbyEnter_t r)
        {
            var lobby = new CSteamID(r.m_ulSteamIDLobby);
            if (r.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                Error = "No se pudo entrar al lobby (" + r.m_EChatRoomEnterResponse + ").";
                return;
            }
            CurrentLobby = lobby;
            if (m_CreatingAsHost) return; // el host entra a su propio lobby: nada que hacer

            string host = SteamMatchmaking.GetLobbyData(lobby, "senal_host");
            if (ulong.TryParse(host, out var hostId) && hostId != 0)
            {
                SenalNet.Instance.JoinSteamHost(hostId);
            }
            else
            {
                Error = "Ese lobby no es de Señal.";
                Leave();
            }
        }

        public void Invite()
        {
            if (Initialized && InLobby) SteamFriends.ActivateGameOverlayInviteDialog(CurrentLobby);
        }

        public void Leave()
        {
            if (Initialized && InLobby) SteamMatchmaking.LeaveLobby(CurrentLobby);
            CurrentLobby = CSteamID.Nil;
            m_CreatingAsHost = false;
        }

        /// <summary>Amigos que están jugando a este App ID dentro de un lobby.</summary>
        public List<(string name, CSteamID lobby)> FriendsInLobbies()
        {
            var list = new List<(string, CSteamID)>();
            if (!Initialized) return list;
            var myApp = SteamUtils.GetAppID();
            int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < n; i++)
            {
                var id = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (SteamFriends.GetFriendGamePlayed(id, out var info) && info.m_gameID.AppID() == myApp && info.m_steamIDLobby.IsValid())
                    list.Add((SteamFriends.GetFriendPersonaName(id), info.m_steamIDLobby));
            }
            return list;
        }

        /// <summary>Si Steam abrió el juego con "+connect_lobby ID" (invitación con el juego cerrado).</summary>
        void CheckCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out var id))
                {
                    Join(new CSteamID(id));
                    return;
                }
            }
        }
    }
}

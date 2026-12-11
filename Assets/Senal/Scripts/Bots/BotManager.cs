using Unity.Netcode;
using UnityEngine;

namespace Senal
{
    /// <summary>Suma y saca bots de campo (sólo el host). Son jugadores de verdad para el juego: los ve la criatura, el Director y el mapa.</summary>
    public static class BotManager
    {
        internal static bool SpawningBot;
        static int s_Made;

        public static int Count
        {
            get { int n = 0; foreach (var p in SenalPlayer.All) if (p.IsBot) n++; return n; }
        }

        public static void Add()
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || Count >= SenalConfig.Get.maxBots) return;
            var prefab = nm.NetworkConfig.PlayerPrefab;
            if (prefab == null) return;
            var go = Object.Instantiate(prefab, GameState.LobbySpot(SenalPlayer.All.Count), Quaternion.Euler(0f, 180f, 0f));
            var pl = go.GetComponent<SenalPlayer>();
            pl.IsBotVar.Value = true;
            go.AddComponent<BotBrain>();
            SpawningBot = true;
            try { go.GetComponent<NetworkObject>().Spawn(true); }
            finally { SpawningBot = false; }
            s_Made++;
            pl.PlayerName.Value = new Unity.Collections.FixedString32Bytes("Bot " + s_Made);
            Debug.Log($"[Señal] Bot agregado: {pl.DisplayName}");
        }

        public static void Remove()
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;
            for (int i = SenalPlayer.All.Count - 1; i >= 0; i--)
            {
                var p = SenalPlayer.All[i];
                if (!p.IsBot) continue;
                p.GetComponent<NetworkObject>().Despawn(true);
                return;
            }
        }
    }
}

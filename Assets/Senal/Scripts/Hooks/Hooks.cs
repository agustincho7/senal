using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Senal
{
    // =====================================================================
    //  Puntos de enganche para el gancho principal (todavía sin decidir).
    //  Nada de esto está implementado como mecánica: son las puertas de
    //  entrada. Ver docs/GANCHOS.md con un esqueleto para cada candidato.
    // =====================================================================

    /// <summary>Algo que se dibuja en el mapa del Operador.</summary>
    public struct MapBlip
    {
        public Vector3 worldPosition;
        public string label;
        public Color color;
        public bool isPlayer;
    }

    /// <summary>Fuente de puntos para el mapa. La de verdad es TruthfulPlayerTracker.</summary>
    public interface IMapSource
    {
        void CollectBlips(List<MapBlip> blips);
    }

    /// <summary>
    /// Filtro que corre después de juntar los puntos y el plano.
    /// Gancho C ("mapa que miente"): mover puntos, borrar o inventar paredes.
    /// </summary>
    public interface IMapFilter
    {
        /// <summary>Recibe la letra real de la celda (ver ZoneLayout) y devuelve la que se dibuja.</summary>
        char FilterCell(int x, int y, char real);
        void FilterBlips(List<MapBlip> blips);
    }

    /// <summary>
    /// Modificador de las cámaras de seguridad.
    /// Gancho B ("copias en cámaras"): mostrar un doble de un jugador en la capa
    /// Procedural.LayerOnlySecurityCams, que la cámara del jugador no renderiza.
    /// </summary>
    public interface ICameraFeedModifier
    {
        /// <summary>Se llama antes de que la cámara indicada renderice (sólo en el cliente del Operador).</summary>
        void BeforeFeedRender(int cameraIndex, Camera cam);
        /// <summary>Estática extra (0 a 1) que suma este modificador a la cámara.</summary>
        float ExtraStatic(int cameraIndex);
    }

    public static class HookRegistry
    {
        public static readonly List<IMapSource> MapSources = new List<IMapSource>();
        public static readonly List<IMapFilter> MapFilters = new List<IMapFilter>();
        public static readonly List<ICameraFeedModifier> CameraModifiers = new List<ICameraFeedModifier>();
        public static readonly List<SenalHook> ServerHooks = new List<SenalHook>();
    }

    /// <summary>
    /// Base para un gancho con estado de red. Poné el componente en el prefab
    /// GameState (o en cualquier NetworkObject) y recibe los eventos de la noche en el host.
    /// </summary>
    public abstract class SenalHook : NetworkBehaviour
    {
        public override void OnNetworkSpawn()
        {
            if (IsServer) HookRegistry.ServerHooks.Add(this);
        }

        public override void OnNetworkDespawn()
        {
            HookRegistry.ServerHooks.Remove(this);
        }

        /// <summary>(Host) Empieza la noche.</summary>
        public virtual void OnNightStarted() { }
        /// <summary>(Host) Cada frame durante la noche.</summary>
        public virtual void OnNightTick(float nightSeconds) { }
        /// <summary>(Host) Terminó la noche (ganaron o perdieron).</summary>
        public virtual void OnNightEnded(bool won) { }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    public enum NoiseKind : byte { Voice, RadioSpeaker, Sprint, Door, Siren, Bang, Test }

    /// <summary>Un sonido que la criatura puede escuchar. Sólo existe en el host.</summary>
    public struct NoiseEvent
    {
        public Vector3 position;
        /// <summary>0 a 1 para voces y pasos; la sirena pasa de 1.</summary>
        public float loudness;
        /// <summary>Jugador que "suena" (para perseguirlo), o NoiseSystem.NoSource.</summary>
        public ulong sourceClientId;
        public NoiseKind kind;
        public float time;
    }

    /// <summary>
    /// Bolsa de ruidos del host. Todo lo que hace ruido llama a Emit;
    /// la criatura los consume cada frame con Drain.
    /// </summary>
    public static class NoiseSystem
    {
        public const ulong NoSource = ulong.MaxValue;
        static readonly List<NoiseEvent> s_Pending = new List<NoiseEvent>();
        static readonly List<NoiseEvent> s_Recent = new List<NoiseEvent>();

        /// <summary>Últimos ruidos (2 s) para el overlay de depuración (F3).</summary>
        public static IReadOnlyList<NoiseEvent> Recent => s_Recent;

        public static void Emit(Vector3 pos, float loudness, NoiseKind kind, ulong source = NoSource)
        {
            if (loudness <= 0f) return;
            var ev = new NoiseEvent { position = pos, loudness = loudness, kind = kind, sourceClientId = source, time = Time.time };
            s_Pending.Add(ev);
            s_Recent.Add(ev);
            SenalEvents.RaiseNoise(ev);
        }

        public static void Drain(List<NoiseEvent> into)
        {
            into.AddRange(s_Pending);
            s_Pending.Clear();
            s_Recent.RemoveAll(e => Time.time - e.time > 2f);
        }

        public static void Clear() { s_Pending.Clear(); s_Recent.Clear(); }
    }

    /// <summary>
    /// Bus de eventos para enganchar mecánicas nuevas sin tocar el núcleo.
    /// Ver docs/GANCHOS.md.
    /// </summary>
    public static class SenalEvents
    {
        /// <summary>(Host) Se emitió un ruido.</summary>
        public static event Action<NoiseEvent> Noise;
        /// <summary>(Host) Llegó un paquete de voz decodificado: hablante, ¿por radio?, muestras PCM 16 kHz.</summary>
        public static event Action<ulong, bool, float[]> ServerVoiceFrame;
        /// <summary>(Cada cliente) Se va a reproducir voz: hablante, ¿por radio?, muestras. Se pueden modificar.</summary>
        public static event Action<ulong, bool, float[]> ClientVoiceFrame;
        /// <summary>(Todos) Cambió la fase de la partida.</summary>
        public static event Action<Phase> PhaseChanged;
        /// <summary>(Host) Murió un jugador.</summary>
        public static event Action<ulong> PlayerKilled;
        /// <summary>(Host) Se entregó una pieza en la antena.</summary>
        public static event Action<int> PieceDelivered;

        internal static void RaiseNoise(NoiseEvent e) => Noise?.Invoke(e);
        internal static void RaiseServerVoice(ulong speaker, bool radio, float[] pcm) => ServerVoiceFrame?.Invoke(speaker, radio, pcm);
        internal static void RaiseClientVoice(ulong speaker, bool radio, float[] pcm) => ClientVoiceFrame?.Invoke(speaker, radio, pcm);
        internal static void RaisePhase(Phase p) => PhaseChanged?.Invoke(p);
        internal static void RaiseKilled(ulong id) => PlayerKilled?.Invoke(id);
        internal static void RaiseDelivered(int count) => PieceDelivered?.Invoke(count);
    }

    /// <summary>
    /// Limpia las listas estáticas al darle Play, por si el proyecto tiene
    /// desactivada la recarga de dominio (Enter Play Mode Options).
    /// </summary>
    static class StaticReset
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            NoiseSystem.Clear();
            SenalPlayer.All.Clear();
            GameState.Announcements.Clear();
            SecurityCameras.Cams.Clear();
            SecurityCameras.ClearLights();
            HookRegistry.MapFilters.Clear();
            HookRegistry.CameraModifiers.Clear();
            HookRegistry.ServerHooks.Clear();
            HookRegistry.MapSources.Clear();
            HookRegistry.MapSources.Add(new DefaultMapSource());
        }
    }
}

using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Voz propia sobre los mensajes con nombre de Netcode. Funciona igual en modo
    /// local y por Steam, porque viaja por el mismo transporte que el juego.
    ///
    /// Camino: micrófono -> 16 kHz -> ADPCM -> host. El host decodifica (para saber
    /// el volumen y dárselo a la criatura), aplica las reglas y reenvía a los demás.
    ///
    ///  - Proximidad: micrófono abierto con detección de voz (tecla M para silenciar).
    ///  - Radio: mantener V. La escuchan todos los que tienen radio, con retraso.
    ///  - Cuando alguien habla por radio, las radios de los demás suenan y la criatura las oye.
    /// </summary>
    public static class VoiceNet
    {
        const string UpMessage = "senal_voz_sube";
        const string DownMessage = "senal_voz_baja";
        public const int FrameSamples = 640; // 40 ms a 16 kHz
        const byte FlagRadio = 1;

        static NetworkManager s_Nm;
        static MicCapture s_Mic;
        static VoiceRunner s_Runner;
        static readonly List<float> s_Captured = new List<float>();
        static readonly float[] s_Frame = new float[FrameSamples];
        static readonly byte[] s_Encoded = new byte[ImaAdpcm.EncodedSize(FrameSamples)];
        static ImaAdpcm.State s_EncState;
        static float s_Hangover;
        static ushort s_Seq;

        public static bool MicMuted;
        /// <summary>Lo prende la UI cuando hay un menú abierto (para no transmitir con V mientras se escribe).</summary>
        public static bool PushToTalkBlocked;
        public static float MicLevel { get; private set; }
        public static bool SendingProximity { get; private set; }
        public static bool SendingRadio { get; private set; }
        public static string MicDevice => s_Mic != null ? s_Mic.Device : "";
        public static string MicError => s_Mic != null ? s_Mic.Error : "";

        public static void Init(NetworkManager nm)
        {
            Shutdown();
            s_Nm = nm;
            var cmm = nm.CustomMessagingManager;
            if (nm.IsServer) cmm.RegisterNamedMessageHandler(UpMessage, OnServerReceive);
            else cmm.RegisterNamedMessageHandler(DownMessage, OnClientReceive);

            s_Mic = new MicCapture();
            s_Mic.Start(PlayerPrefs.GetString("senal_mic", ""));
            s_Runner = new GameObject("VoiceNet").AddComponent<VoiceRunner>();
            Object.DontDestroyOnLoad(s_Runner.gameObject);
            s_EncState = default;
        }

        public static void Shutdown()
        {
            if (s_Nm != null && s_Nm.CustomMessagingManager != null)
            {
                s_Nm.CustomMessagingManager.UnregisterNamedMessageHandler(UpMessage);
                s_Nm.CustomMessagingManager.UnregisterNamedMessageHandler(DownMessage);
            }
            s_Nm = null;
            s_Mic?.Stop();
            s_Mic = null;
            if (s_Runner != null) Object.Destroy(s_Runner.gameObject);
            s_Runner = null;
            s_Captured.Clear();
        }

        public static void SetMicDevice(string device)
        {
            PlayerPrefs.SetString("senal_mic", device);
            s_Mic?.Start(device);
        }

        /// <summary>¿Este jugador puede hablar por radio ahora?</summary>
        public static bool CanUseRadio(SenalPlayer p)
        {
            var gs = GameState.Instance;
            if (gs == null || !gs.IsNight) return true;
            if (!p.Alive.Value) return false;
            if (p.IsOperatorRole) return gs.OperatorRadioOnline;
            return true;
        }

        // ================= captura (cada cliente) =================
        internal static void Tick()
        {
            if (s_Nm == null || s_Mic == null) return;
            var local = SenalPlayer.Local;
            if (local == null || !local.IsSpawned) { s_Captured.Clear(); return; }

            s_Mic.Read(s_Captured);
            bool ptt = !PushToTalkBlocked && Inp.Held(KeyCode.V);
            if (Inp.Down(KeyCode.M) && !PushToTalkBlocked) MicMuted = !MicMuted;

            SendingProximity = false;
            SendingRadio = false;
            while (s_Captured.Count >= FrameSamples)
            {
                s_Captured.CopyTo(0, s_Frame, 0, FrameSamples);
                s_Captured.RemoveRange(0, FrameSamples);
                ProcessFrame(local, ptt);
            }
            if (s_Captured.Count > FrameSamples * 10) s_Captured.Clear();
        }

        static void ProcessFrame(SenalPlayer local, bool ptt)
        {
            float rms = Rms(s_Frame, FrameSamples);
            MicLevel = Mathf.Lerp(MicLevel, rms, 0.5f);

            bool radio = ptt && CanUseRadio(local);
            if (rms > SenalConfig.Get.voiceActivationThreshold) s_Hangover = 0.35f;
            else s_Hangover -= FrameSamples / (float)MicCapture.Rate;
            bool proximity = !MicMuted && s_Hangover > 0f;
            if (!radio && !proximity) return;

            SendingRadio |= radio;
            SendingProximity |= proximity;
            int bytes = ImaAdpcm.Encode(s_Frame, FrameSamples, ref s_EncState, s_Encoded);
            byte flags = radio ? FlagRadio : (byte)0;
            s_Seq++;

            if (s_Nm.IsServer)
            {
                // El host procesa su propia voz directamente.
                ServerHandle(s_Nm.LocalClientId, flags, s_Encoded, bytes, FrameSamples);
            }
            else
            {
                using var w = new FastBufferWriter(bytes + 8, Allocator.Temp);
                w.WriteValueSafe(flags);
                w.WriteValueSafe(s_Seq);
                w.WriteValueSafe((ushort)FrameSamples);
                w.WriteValueSafe((ushort)bytes);
                w.WriteBytesSafe(s_Encoded, bytes);
                s_Nm.CustomMessagingManager.SendNamedMessage(UpMessage, NetworkManager.ServerClientId, w, NetworkDelivery.UnreliableSequenced);
            }
        }

        static float Rms(float[] pcm, int n)
        {
            double sum = 0;
            for (int i = 0; i < n; i++) sum += pcm[i] * pcm[i];
            return (float)System.Math.Sqrt(sum / Mathf.Max(1, n));
        }

        // ================= host =================
        static void OnServerReceive(ulong sender, FastBufferReader r)
        {
            r.ReadValueSafe(out byte flags);
            r.ReadValueSafe(out ushort seq);
            r.ReadValueSafe(out ushort samples);
            r.ReadValueSafe(out ushort bytes);
            if (samples == 0 || samples > 4096 || bytes != ImaAdpcm.EncodedSize(samples)) return;
            var data = new byte[bytes];
            r.ReadBytesSafe(ref data, bytes);
            ServerHandle(sender, flags, data, bytes, samples);
        }

        static void ServerHandle(ulong sender, byte flags, byte[] data, int bytes, int samples)
        {
            var speaker = SenalPlayer.Find(sender);
            if (speaker == null) return;
            var pcm = new float[samples];
            ImaAdpcm.Decode(data, samples, pcm);

            bool radio = (flags & FlagRadio) != 0 && CanUseRadio(speaker);
            if (!radio) flags = (byte)(flags & ~FlagRadio);

            // La criatura escucha el volumen real.
            var gs = GameState.Instance;
            if (gs != null && gs.IsNight)
            {
                var cfg = SenalConfig.Get;
                float loud = Mathf.Clamp01(Rms(pcm, samples) * cfg.micLoudnessGain);
                if (speaker.Alive.Value && !speaker.IsOperatorRole)
                    NoiseSystem.Emit(speaker.transform.position, loud, NoiseKind.Voice, sender);
                if (radio)
                {
                    foreach (var p in SenalPlayer.All)
                    {
                        if (p == speaker || !p.Alive.Value || p.IsOperatorRole) continue;
                        NoiseSystem.Emit(p.transform.position, loud * cfg.radioSpeakerNoiseFactor, NoiseKind.RadioSpeaker, p.OwnerClientId);
                    }
                }
            }

            SenalEvents.RaiseServerVoice(sender, radio, pcm);
            Forward(sender, flags, data, bytes, samples, null);
            if (sender != s_Nm.LocalClientId) ClientPlay(sender, radio, pcm);
        }

        static readonly List<ulong> s_Targets = new List<ulong>();

        static void Forward(ulong speaker, byte flags, byte[] data, int bytes, int samples, IReadOnlyList<ulong> only)
        {
            s_Targets.Clear();
            foreach (var id in s_Nm.ConnectedClientsIds)
            {
                if (id == speaker || id == NetworkManager.ServerClientId) continue;
                if (only != null && !Contains(only, id)) continue;
                s_Targets.Add(id);
            }
            if (s_Targets.Count == 0) return;
            using var w = new FastBufferWriter(bytes + 16, Allocator.Temp);
            w.WriteValueSafe(speaker);
            w.WriteValueSafe(flags);
            w.WriteValueSafe((ushort)samples);
            w.WriteValueSafe((ushort)bytes);
            w.WriteBytesSafe(data, bytes);
            s_Nm.CustomMessagingManager.SendNamedMessage(DownMessage, s_Targets, w, NetworkDelivery.UnreliableSequenced);
        }

        static bool Contains(IReadOnlyList<ulong> list, ulong id)
        {
            for (int i = 0; i < list.Count; i++) if (list[i] == id) return true;
            return false;
        }

        /// <summary>
        /// GANCHO "voz falsa": el host manda audio como si lo dijera <paramref name="asSpeaker"/>.
        /// Usa exactamente el mismo camino que la voz real (mismo retraso, filtro, clic y luz),
        /// así que del otro lado no se distingue. Sin <paramref name="targets"/> va a todos menos a ese jugador.
        /// </summary>
        public static void ServerInjectVoice(ulong asSpeaker, bool radio, float[] pcm16k, IReadOnlyList<ulong> targets = null)
        {
            if (s_Nm == null || !s_Nm.IsServer) return;
            var st = new ImaAdpcm.State();
            var frame = new float[FrameSamples];
            var enc = new byte[ImaAdpcm.EncodedSize(FrameSamples)];
            for (int off = 0; off < pcm16k.Length; off += FrameSamples)
            {
                int n = Mathf.Min(FrameSamples, pcm16k.Length - off);
                System.Array.Clear(frame, 0, frame.Length);
                System.Array.Copy(pcm16k, off, frame, 0, n);
                int bytes = ImaAdpcm.Encode(frame, FrameSamples, ref st, enc);
                Forward(asSpeaker, radio ? FlagRadio : (byte)0, enc, bytes, FrameSamples, targets);
                bool hostListens = asSpeaker != s_Nm.LocalClientId && (targets == null || Contains(targets, s_Nm.LocalClientId));
                if (hostListens)
                {
                    var copy = (float[])frame.Clone();
                    ClientPlay(asSpeaker, radio, copy);
                }
            }
        }

        // ================= clientes =================
        static void OnClientReceive(ulong sender, FastBufferReader r)
        {
            r.ReadValueSafe(out ulong speaker);
            r.ReadValueSafe(out byte flags);
            r.ReadValueSafe(out ushort samples);
            r.ReadValueSafe(out ushort bytes);
            if (samples == 0 || samples > 4096 || bytes != ImaAdpcm.EncodedSize(samples)) return;
            var data = new byte[bytes];
            r.ReadBytesSafe(ref data, bytes);
            var pcm = new float[samples];
            ImaAdpcm.Decode(data, samples, pcm);
            ClientPlay(speaker, (flags & FlagRadio) != 0, pcm);
        }

        static void ClientPlay(ulong speakerId, bool radio, float[] pcm)
        {
            var local = SenalPlayer.Local;
            var speaker = SenalPlayer.Find(speakerId);
            if (local == null || speaker == null || speaker == local) return;
            var gs = GameState.Instance;
            bool night = gs != null && gs.IsNight;
            bool speakerDead = night && !speaker.Alive.Value;
            bool localDead = night && !local.Alive.Value;

            // Los muertos no se escuchan entre los vivos. (Gancho "ecos": cambiar esta regla.)
            if (speakerDead && !localDead) return;

            SenalEvents.RaiseClientVoice(speakerId, radio, pcm);
            var pb = VoicePlayback.GetOrCreate(speaker);
            pb.Receive(true, radio, pcm);
        }
    }

    /// <summary>Corre VoiceNet.Tick cada frame.</summary>
    public class VoiceRunner : MonoBehaviour
    {
        void Update() => VoiceNet.Tick();
    }
}

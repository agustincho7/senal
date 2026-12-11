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
        const byte FlagSpeaker = 2;   // el Operador habla por un altavoz (índice en los bits 4 a 6)
        const byte FlagJam = 4;       // dos radios a la vez: chillido
        const byte FlagGhost = 8;     // susurro de un fantasma por la radio

        /// <summary>Altavoz elegido en la consola (-1 ninguno). Se habla manteniendo B.</summary>
        public static int SelectedSpeaker = -1;
        public static bool SendingSpeaker { get; private set; }
        static readonly Dictionary<ulong, float> s_LastRadio = new Dictionary<ulong, float>();
        static float s_JamNoiseTimer;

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
            if (!p.Alive.Value) return !p.IsOperatorRole; // los fantasmas susurran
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
            SendingSpeaker = false;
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

            bool speakerTalk = !PushToTalkBlocked && local.IsOperatorRole && SelectedSpeaker >= 0 && Inp.Held(KeyCode.B) && CanUseRadio(local);
            bool radio = ptt && !speakerTalk && CanUseRadio(local);
            if (rms > SenalConfig.Get.voiceActivationThreshold) s_Hangover = 0.35f;
            else s_Hangover -= FrameSamples / (float)MicCapture.Rate;
            bool proximity = !MicMuted && s_Hangover > 0f;
            if (!radio && !proximity && !speakerTalk) return;

            SendingRadio |= radio;
            SendingProximity |= proximity;
            SendingSpeaker |= speakerTalk;
            int bytes = ImaAdpcm.Encode(s_Frame, FrameSamples, ref s_EncState, s_Encoded);
            byte flags = radio ? FlagRadio : (byte)0;
            if (speakerTalk) flags = (byte)(FlagSpeaker | (SelectedSpeaker << 4));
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

            // Sólo el host decide estos bits.
            flags = (byte)(flags & ~(FlagJam | FlagGhost));
            bool radio = (flags & FlagRadio) != 0 && CanUseRadio(speaker);
            if (!radio) flags = (byte)(flags & ~FlagRadio);
            bool night = GameState.Instance != null && GameState.Instance.IsNight;
            bool ghost = radio && night && !speaker.Alive.Value;
            if (ghost) flags |= FlagGhost;
            int spk = (flags & FlagSpeaker) != 0 ? (flags >> 4) & 7 : -1;
            if (spk >= 0 && (!speaker.IsOperatorRole || !CanUseRadio(speaker) || spk >= ZoneLayout.Speakers.Length)) { spk = -1; flags = (byte)(flags & 0x0F & ~FlagSpeaker); }

            // Dos radios a la vez se pisan.
            if (radio && !ghost && SenalConfig.Get.radioJamEnabled)
            {
                float now = Time.time;
                foreach (var kv in s_LastRadio)
                    if (kv.Key != sender && now - kv.Value < 0.15f) { flags |= FlagJam; break; }
                s_LastRadio[sender] = now;
            }

            // La criatura escucha el volumen real.
            var gs = GameState.Instance;
            if (gs != null && gs.IsNight)
            {
                var cfg = SenalConfig.Get;
                float loud = Mathf.Clamp01(Rms(pcm, samples) * cfg.micLoudnessGain);
                if (speaker.Alive.Value && !speaker.IsOperatorRole)
                    NoiseSystem.Emit(speaker.transform.position, loud, NoiseKind.Voice, sender);
                if (spk >= 0)
                    NoiseSystem.Emit(ZoneLayout.CellCenter(ZoneLayout.Speakers[spk]), loud * cfg.speakerNoiseFactor, NoiseKind.RadioSpeaker);
                // El Operador que habla fuerte (radio o altavoz) hace ruido en el búnker.
                if (speaker.IsOperatorRole && speaker.Alive.Value && (radio || spk >= 0) && loud > 0.05f)
                    gs.AddOperatorNoise(loud * (spk >= 0 ? 0.25f : 0.1f) * samples / (float)MicCapture.Rate);
                if ((flags & FlagJam) != 0 && Time.time > s_JamNoiseTimer)
                {
                    s_JamNoiseTimer = Time.time + 0.5f;
                    foreach (var p in SenalPlayer.All)
                        if (p.Alive.Value && !p.IsOperatorRole) NoiseSystem.Emit(p.transform.position, cfg.radioJamNoise, NoiseKind.RadioSpeaker, p.Id);
                }
                if (radio && !ghost)
                {
                    foreach (var p in SenalPlayer.All)
                    {
                        if (p == speaker || !p.Alive.Value || p.IsOperatorRole) continue;
                        NoiseSystem.Emit(p.transform.position, loud * cfg.radioSpeakerNoiseFactor, NoiseKind.RadioSpeaker, p.Id);
                    }
                }
            }

            SenalEvents.RaiseServerVoice(sender, radio, pcm);
            Forward(sender, flags, data, bytes, samples, null);
            if (sender != s_Nm.LocalClientId) ClientPlay(sender, flags, pcm);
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
                    ClientPlay(asSpeaker, radio ? FlagRadio : (byte)0, copy);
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
            ClientPlay(speaker, flags, pcm);
        }

        static void ClientPlay(ulong speakerId, byte flags, float[] pcm)
        {
            bool radio = (flags & FlagRadio) != 0;
            bool ghostWhisper = (flags & FlagGhost) != 0;
            var local = SenalPlayer.Local;
            var speaker = SenalPlayer.Find(speakerId);
            if (local == null || speaker == null || speaker == local) return;
            var gs = GameState.Instance;
            bool night = gs != null && gs.IsNight;
            bool speakerDead = night && !speaker.Alive.Value;
            bool localDead = night && !local.Alive.Value;

            var pb = VoicePlayback.GetOrCreate(speaker);

            // Altavoz del Operador: la voz sale en ese lugar de la zona.
            if ((flags & FlagSpeaker) != 0)
            {
                int spk = (flags >> 4) & 7;
                if (spk < ZoneLayout.Speakers.Length) pb.ReceiveSpeaker(ZoneLayout.CellCenter(ZoneLayout.Speakers[spk]) + Vector3.up * 3f, pcm);
                return;
            }

            // Búnker cerrado o en silencio: al Operador no le llega la radio.
            if (radio && night && local.IsOperatorRole && local.Alive.Value && gs.BunkerSealed) return;

            // Los muertos no se escuchan entre los vivos, salvo susurros por radio llenos de estática.
            if (speakerDead && !localDead)
            {
                if (!ghostWhisper) return;
                var rng = new System.Random(pcm.Length ^ (int)Time.frameCount);
                for (int i = 0; i < pcm.Length; i++) pcm[i] = pcm[i] * 0.45f + ((float)rng.NextDouble() * 2f - 1f) * 0.12f;
                pb.Receive(false, true, pcm);
                return;
            }

            if ((flags & FlagJam) != 0)
            {
                // Se pisaron: chillido encima de la voz.
                float t0 = Time.time;
                for (int i = 0; i < pcm.Length; i++) pcm[i] = pcm[i] * 0.3f + Procedural.Screech(i, t0 + i / 16000f);
            }

            SenalEvents.RaiseClientVoice(speakerId, radio, pcm);
            pb.Receive(true, radio, pcm);
        }
    }

    /// <summary>Corre VoiceNet.Tick cada frame.</summary>
    public class VoiceRunner : MonoBehaviour
    {
        void Update() => VoiceNet.Tick();
    }
}

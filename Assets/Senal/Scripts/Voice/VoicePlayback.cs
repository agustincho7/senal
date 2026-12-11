using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Salidas de voz de un jugador remoto: una en 3D (proximidad) y otra en 2D (radio)
    /// con retraso, filtro de banda, distorsión y estática cerca de la criatura.
    /// </summary>
    public class VoicePlayback : MonoBehaviour
    {
        public ulong SpeakerId { get; private set; }
        public VoiceStream Proximity { get; private set; }
        public VoiceStream Radio { get; private set; }
        public bool RadioActive => Time.time - Radio.LastPushTime < 0.25f;
        public bool ProximityActive => Time.time - Proximity.LastPushTime < 0.25f;

        readonly Queue<(float releaseTime, float[] pcm)> m_RadioQueue = new Queue<(float, float[])>();
        AudioSource m_Click;
        float m_LastRadioRelease = -10f;

        float m_LastInterference;
        int m_Drop;
        static AudioClip s_Click;
        static AudioClip ClickClip => s_Click != null ? s_Click : (s_Click = Procedural.Click());

        public static VoicePlayback GetOrCreate(SenalPlayer p)
        {
            var pb = p.GetComponent<VoicePlayback>();
            if (pb == null)
            {
                pb = p.gameObject.AddComponent<VoicePlayback>();
                pb.SpeakerId = p.OwnerClientId;
            }
            return pb;
        }

        void Awake()
        {
            var cfg = SenalConfig.Get;

            var prox = new GameObject("VozProximidad");
            prox.transform.SetParent(transform, false);
            prox.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            var ps = prox.AddComponent<AudioSource>();
            ps.spatialBlend = 1f;
            ps.rolloffMode = AudioRolloffMode.Linear;
            ps.minDistance = 1.5f;
            ps.maxDistance = cfg.proximityVoiceRange;
            Proximity = prox.AddComponent<VoiceStream>();

            var radio = new GameObject("VozRadio");
            radio.transform.SetParent(transform, false);
            var rs = radio.AddComponent<AudioSource>();
            rs.spatialBlend = 0f;
            rs.volume = 0.9f;
            Radio = radio.AddComponent<VoiceStream>();
            // El orden importa: los filtros procesan lo que deja VoiceStream.
            radio.AddComponent<AudioHighPassFilter>().cutoffFrequency = 350f;
            radio.AddComponent<AudioLowPassFilter>().cutoffFrequency = 3200f;
            radio.AddComponent<AudioDistortionFilter>().distortionLevel = 0.55f;

            // Altavoz de la zona: no cuelga del jugador, se mueve adonde hable el Operador.
            var spk = new GameObject("VozAltavoz");
            m_SpeakerObj = spk.transform;
            var ss = spk.AddComponent<AudioSource>();
            ss.spatialBlend = 1f;
            ss.rolloffMode = AudioRolloffMode.Linear;
            ss.minDistance = 3f;
            ss.maxDistance = 30f;
            Speaker = spk.AddComponent<VoiceStream>();
            spk.AddComponent<AudioHighPassFilter>().cutoffFrequency = 500f;
            spk.AddComponent<AudioLowPassFilter>().cutoffFrequency = 2800f;
            spk.AddComponent<AudioDistortionFilter>().distortionLevel = 0.7f;

            // El clic va en otro objeto para que no pase por VoiceStream (que lo multiplicaría por la voz).
            var click = new GameObject("ClicRadio");
            click.transform.SetParent(transform, false);
            m_Click = Procedural.Source(click, ClickClip, false, 0f, 10f, 0.6f);
        }

        public VoiceStream Speaker { get; private set; }
        Transform m_SpeakerObj;

        public void ReceiveSpeaker(Vector3 pos, float[] pcm)
        {
            m_SpeakerObj.position = pos;
            Speaker.Push(pcm, pcm.Length);
        }

        void OnDestroy()
        {
            if (m_SpeakerObj != null) Destroy(m_SpeakerObj.gameObject);
        }

        public void Receive(bool proximity, bool radio, float[] pcm)
        {
            if (proximity) Proximity.Push(pcm, pcm.Length);
            if (radio)
            {
                float delay = GameState.Instance != null ? GameState.Instance.RadioDelay.Value : SenalConfig.Get.radioDelaySeconds;
                m_RadioQueue.Enqueue((Time.time + delay, pcm));
            }
        }

        void Update()
        {
            while (m_RadioQueue.Count > 0 && m_RadioQueue.Peek().releaseTime <= Time.time)
            {
                var item = m_RadioQueue.Dequeue();
                if (Time.time - m_LastRadioRelease > 0.4f) m_Click.Play();
                m_LastRadioRelease = Time.time;
                // Cortes: un pedacito se pierde (más si la criatura está cerca). Mantiene el ritmo con silencio.
                float drop = SenalConfig.Get.radioDropoutChance + m_LastInterference * 0.35f;
                if (m_Drop > 0 || Random.value < drop)
                {
                    m_Drop = m_Drop > 0 ? m_Drop - 1 : Random.Range(1, 4);
                    System.Array.Clear(item.pcm, 0, item.pcm.Length);
                }
                Radio.Push(item.pcm, item.pcm.Length);
            }
            float g = SenalAudio.VoiceGain;
            Proximity.Gain = g;
            if (Speaker != null) Speaker.Gain = g * 1.3f;
            Radio.Gain = g;
            m_LastInterference = Interference();
            Radio.StaticLevel = m_LastInterference;
        }

        /// <summary>Estática según qué tan cerca está la criatura de quien habla o de quien escucha.</summary>
        float Interference()
        {
            float level = 0.04f;
            var c = CreatureAI.Instance;
            if (c == null) return level;
            float range = SenalConfig.Get.radioInterferenceRange;
            float d = Vector3.Distance(c.transform.position, transform.position);
            var local = SenalPlayer.Local;
            if (local != null) d = Mathf.Min(d, Vector3.Distance(c.transform.position, local.transform.position));
            return level + Mathf.Clamp01(1f - d / range) * 0.9f;
        }
    }
}

using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Reproduce voz en vivo desde un buffer circular. Truco: el AudioSource toca un
    /// clip de "unos" en loop y acá multiplicamos por la voz, así se conserva el 3D,
    /// la atenuación por distancia y los filtros que estén después en el GameObject.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public class VoiceStream : MonoBehaviour
    {
        const int Capacity = MicCapture.Rate * 4;
        const int StartBuffer = MicCapture.Rate / 10;   // 100 ms antes de empezar a sonar
        const int MaxBuffer = MicCapture.Rate / 2;      // si se acumula más de 0,5 s, se salta

        readonly float[] m_Ring = new float[Capacity];
        readonly object m_Lock = new object();
        int m_Read, m_Count;
        bool m_Buffering = true;
        double m_Frac;
        float m_Step;
        System.Random m_Rng = new System.Random();

        /// <summary>Estática de la radio (0 a 1). Se suma sólo mientras hay voz.</summary>
        public volatile float StaticLevel;
        public volatile float Gain = 1f;
        /// <summary>Hora (Time.time) del último audio recibido; para los indicadores.</summary>
        public float LastPushTime { get; private set; } = -10f;

        public AudioSource Source { get; private set; }

        void Awake()
        {
            int outRate = AudioSettings.outputSampleRate;
            m_Step = MicCapture.Rate / (float)outRate;
            Source = GetComponent<AudioSource>();
            var ones = new float[outRate];
            for (int i = 0; i < ones.Length; i++) ones[i] = 1f;
            var clip = AudioClip.Create("unos", ones.Length, 1, outRate, false);
            clip.SetData(ones, 0);
            Source.clip = clip;
            Source.loop = true;
            Source.playOnAwake = false;
            Source.dopplerLevel = 0f;
            Source.Play();
        }

        public void Push(float[] pcm, int count)
        {
            lock (m_Lock)
            {
                for (int i = 0; i < count; i++)
                {
                    int w = (m_Read + m_Count) % Capacity;
                    m_Ring[w] = pcm[i];
                    if (m_Count < Capacity) m_Count++;
                    else m_Read = (m_Read + 1) % Capacity;
                }
                if (m_Count > MaxBuffer)
                {
                    int skip = m_Count - StartBuffer;
                    m_Read = (m_Read + skip) % Capacity;
                    m_Count -= skip;
                }
            }
            LastPushTime = Time.time;
        }

        public void Clear()
        {
            lock (m_Lock) { m_Read = 0; m_Count = 0; m_Buffering = true; }
        }

        void OnAudioFilterRead(float[] data, int channels)
        {
            lock (m_Lock)
            {
                int frames = data.Length / channels;
                float stat = StaticLevel, gain = Gain;
                for (int f = 0; f < frames; f++)
                {
                    float s = 0f;
                    if (m_Buffering && m_Count >= StartBuffer) m_Buffering = false;
                    if (!m_Buffering)
                    {
                        if (m_Count >= 2)
                        {
                            float a = m_Ring[m_Read], b = m_Ring[(m_Read + 1) % Capacity];
                            s = a + (b - a) * (float)m_Frac;
                            m_Frac += m_Step;
                            while (m_Frac >= 1.0 && m_Count > 1)
                            {
                                m_Frac -= 1.0;
                                m_Read = (m_Read + 1) % Capacity;
                                m_Count--;
                            }
                            if (stat > 0f) s += ((float)m_Rng.NextDouble() * 2f - 1f) * stat * 0.5f;
                        }
                        else m_Buffering = true;
                    }
                    s *= gain;
                    for (int c = 0; c < channels; c++) data[f * channels + c] *= s;
                }
            }
        }
    }
}

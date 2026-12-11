using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Volumen general, de efectos y de voces, y sensibilidad del micrófono.
    /// Se guardan en PlayerPrefs (cada computadora los suyos).
    /// Sin mixer: los efectos bajan con el volumen del AudioListener y las voces se compensan
    /// en su VoiceStream (que puede amplificar), así cada perilla anda por separado.
    /// </summary>
    public static class SenalAudio
    {
        public static float Master { get; private set; } = 1f;
        public static float Effects { get; private set; } = 1f;
        public static float Voices { get; private set; } = 1f;

        static bool s_Loaded;

        public static void Load()
        {
            if (s_Loaded) return;
            s_Loaded = true;
            Master = PlayerPrefs.GetFloat("senal_vol_general", 1f);
            Effects = PlayerPrefs.GetFloat("senal_vol_efectos", 1f);
            Voices = PlayerPrefs.GetFloat("senal_vol_voces", 1f);
            float th = PlayerPrefs.GetFloat("senal_mic_umbral", -1f);
            if (th > 0f) SenalConfig.Get.voiceActivationThreshold = th;
            Apply();
        }

        public static void Set(float master, float effects, float voices)
        {
            if (Mathf.Approximately(master, Master) && Mathf.Approximately(effects, Effects) && Mathf.Approximately(voices, Voices)) return;
            Master = master; Effects = effects; Voices = voices;
            PlayerPrefs.SetFloat("senal_vol_general", master);
            PlayerPrefs.SetFloat("senal_vol_efectos", effects);
            PlayerPrefs.SetFloat("senal_vol_voces", voices);
            Apply();
        }

        public static void SetMicThreshold(float th)
        {
            if (Mathf.Approximately(th, SenalConfig.Get.voiceActivationThreshold)) return;
            SenalConfig.Get.voiceActivationThreshold = th;
            PlayerPrefs.SetFloat("senal_mic_umbral", th);
        }

        static void Apply() => AudioListener.volume = Master * Effects;

        /// <summary>Ganancia para las voces: compensa que el listener ya tiene aplicado "Efectos".</summary>
        public static float VoiceGain => Effects < 0.02f ? Voices * 50f : Voices / Effects;
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>Lee el micrófono con la API de Unity y lo pasa a 16 kHz mono.</summary>
    public class MicCapture
    {
        public const int Rate = 16000;

        public string Device { get; private set; }
        public string Error { get; private set; } = "";
        public bool Running => m_Clip != null;

        AudioClip m_Clip;
        int m_DeviceRate, m_LastPos;
        readonly List<float> m_Src = new List<float>();
        double m_Phase;

        public bool Start(string device)
        {
            Stop();
            if (Microphone.devices.Length == 0) { Error = "No se encontró ningún micrófono."; return false; }
            if (string.IsNullOrEmpty(device) || System.Array.IndexOf(Microphone.devices, device) < 0) device = Microphone.devices[0];
            Device = device;
            Microphone.GetDeviceCaps(device, out int min, out int max);
            m_DeviceRate = (min == 0 && max == 0) ? Rate : Mathf.Clamp(Rate, min, max);
            m_Clip = Microphone.Start(device, true, 1, m_DeviceRate);
            if (m_Clip == null) { Error = "No se pudo abrir el micrófono " + device; return false; }
            m_DeviceRate = m_Clip.frequency;
            m_LastPos = 0;
            m_Src.Clear();
            m_Phase = 0;
            Error = "";
            return true;
        }

        public void Stop()
        {
            if (m_Clip != null && Device != null) Microphone.End(Device);
            m_Clip = null;
        }

        /// <summary>Agrega a <paramref name="output16k"/> lo grabado desde la última llamada.</summary>
        public void Read(List<float> output16k)
        {
            if (m_Clip == null) return;
            int pos = Microphone.GetPosition(Device);
            int len = m_Clip.samples;
            int count = (pos - m_LastPos + len) % len;
            if (count <= 0) return;

            int ch = m_Clip.channels;
            if (m_LastPos + count <= len) Append(m_LastPos, count, ch);
            else
            {
                int first = len - m_LastPos;
                Append(m_LastPos, first, ch);
                Append(0, count - first, ch);
            }
            m_LastPos = pos;

            // Remuestreo lineal a 16 kHz
            double ratio = m_DeviceRate / (double)Rate;
            while (m_Phase + 1 < m_Src.Count)
            {
                int i = (int)m_Phase;
                float f = (float)(m_Phase - i);
                output16k.Add(Mathf.Lerp(m_Src[i], m_Src[i + 1], f));
                m_Phase += ratio;
            }
            int consumed = (int)m_Phase;
            if (consumed > 0)
            {
                m_Src.RemoveRange(0, Mathf.Min(consumed, m_Src.Count));
                m_Phase -= consumed;
            }
        }

        void Append(int offset, int frames, int channels)
        {
            if (frames <= 0) return;
            var tmp = new float[frames * channels];
            m_Clip.GetData(tmp, offset);
            for (int i = 0; i < frames; i++) m_Src.Add(tmp[i * channels]);
        }
    }
}

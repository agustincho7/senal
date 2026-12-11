using UnityEngine;

namespace Senal
{
    /// <summary>
    /// El dron del Operador, visto en todas las computadoras: cuerpo, hélices, luz que titila
    /// y zumbido. La posición la decide el host (GameState.DronePos). Lleva la cámara 4 de la consola.
    /// </summary>
    public class DroneView : MonoBehaviour
    {
        public const int CameraIndex = 3;
        Transform m_Root;
        Transform[] m_Rotors;
        Light m_Blink;
        AudioSource m_Hum;

        void Start()
        {
            m_Root = new GameObject("Dron").transform;
            var dark = new Color(0.15f, 0.15f, 0.17f);
            Procedural.Box("Cuerpo", m_Root, Vector3.zero, new Vector3(0.45f, 0.12f, 0.45f), dark, false);
            m_Rotors = new Transform[4];
            for (int i = 0; i < 4; i++)
            {
                float x = (i % 2 == 0 ? -1 : 1) * 0.32f, z = (i < 2 ? -1 : 1) * 0.32f;
                Procedural.Box("Brazo", m_Root, new Vector3(x * 0.5f, 0f, z * 0.5f), new Vector3(0.05f, 0.04f, 0.05f) + new Vector3(Mathf.Abs(x), 0f, Mathf.Abs(z)) * 0.9f, dark, false);
                m_Rotors[i] = Procedural.Box("Helice", m_Root, new Vector3(x, 0.08f, z), new Vector3(0.36f, 0.01f, 0.04f), Color.gray, false).transform;
            }
            m_Blink = new GameObject("Luz").AddComponent<Light>();
            m_Blink.transform.SetParent(m_Root, false);
            m_Blink.transform.localPosition = new Vector3(0f, -0.15f, 0f);
            m_Blink.type = LightType.Point;
            m_Blink.color = new Color(0.2f, 1f, 0.3f);
            m_Blink.range = 4f;
            m_Hum = Procedural.Source(m_Root.gameObject, DroneHum(), true, 1f, 18f, 0.55f);

            var mount = new GameObject("MontajeCamara").transform;
            mount.SetParent(m_Root, false);
            mount.localPosition = new Vector3(0f, -0.1f, 0.2f);
            mount.localRotation = Quaternion.Euler(18f, 0f, 0f);
            SecurityCameras.CreateCamera(CameraIndex, mount);
            m_Root.gameObject.SetActive(false);
        }

        static AudioClip s_Hum;
        static AudioClip DroneHum()
        {
            if (s_Hum != null) return s_Hum;
            const int rate = 44100;
            int n = rate;
            var data = new float[n];
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)rate;
                data[i] = (Mathf.Sin(t * 210f * Mathf.PI * 2f) * 0.35f + Mathf.Sin(t * 420f * Mathf.PI * 2f) * 0.2f) * (0.8f + 0.2f * Mathf.Sin(t * 30f * Mathf.PI * 2f));
            }
            s_Hum = AudioClip.Create("dron", n, 1, rate, false);
            s_Hum.SetData(data, 0);
            return s_Hum;
        }

        void Update()
        {
            var gs = GameState.Instance;
            bool flying = gs != null && gs.IsNight && gs.DroneFlyingNow;
            if (m_Root.gameObject.activeSelf != flying)
            {
                m_Root.gameObject.SetActive(flying);
                if (flying)
                {
                    m_Root.position = gs.DronePos.Value;
                    m_Hum.Play();
                }
            }
            if (!flying) return;
            m_Root.position = Vector3.Lerp(m_Root.position, gs.DronePos.Value + Vector3.up * Mathf.Sin(Time.time * 2f) * 0.05f, Time.deltaTime * 12f);
            m_Root.rotation = Quaternion.Slerp(m_Root.rotation, Quaternion.Euler(0f, gs.DroneYaw.Value, 0f), Time.deltaTime * 12f);
            foreach (var r in m_Rotors) r.Rotate(0f, 2000f * Time.deltaTime, 0f, Space.Self);
            m_Blink.enabled = Mathf.Repeat(Time.time, 1f) < 0.15f;
            m_Blink.color = gs.DroneBattery.Value < 0.25f ? Color.red : new Color(0.2f, 1f, 0.3f);
        }
    }
}

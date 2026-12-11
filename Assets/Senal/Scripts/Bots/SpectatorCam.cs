using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Cámara libre del host (F4) para mirar a la criatura y a los bots sin jugar.
    /// WASD + mouse, Espacio/Ctrl subir/bajar, Shift rápido. 1: ir a la criatura, 2-4: ir a cada bot.
    /// </summary>
    public class SpectatorCam : MonoBehaviour
    {
        public static bool Active { get; private set; }
        static SpectatorCam s_Instance;
        float m_Yaw, m_Pitch;

        public static void Ensure()
        {
            if (s_Instance != null) return;
            s_Instance = new GameObject("CamaraLibre").AddComponent<SpectatorCam>();
            DontDestroyOnLoad(s_Instance.gameObject);
        }

        void Update()
        {
            var net = SenalNet.Instance;
            bool host = net != null && net.IsHost && SenalPlayer.Local != null;
            if (host && !OperatorConsole.IsOpen && Inp.Down(KeyCode.F4)) Toggle(!Active);
            if (Active && !host) Toggle(false);
            if (!Active) return;
            var cam = Camera.main;
            if (cam == null) return;
            float dt = Time.unscaledDeltaTime;
            if (!SenalUI.MenuOpen)
            {
                var md = Inp.MouseDelta * SenalConfig.Get.mouseSensitivity;
                m_Yaw += md.x;
                m_Pitch = Mathf.Clamp(m_Pitch - md.y, -89f, 89f);
                cam.transform.rotation = Quaternion.Euler(m_Pitch, m_Yaw, 0f);
                Vector3 wish = Vector3.zero;
                if (Inp.Held(KeyCode.W)) wish += Vector3.forward;
                if (Inp.Held(KeyCode.S)) wish += Vector3.back;
                if (Inp.Held(KeyCode.A)) wish += Vector3.left;
                if (Inp.Held(KeyCode.D)) wish += Vector3.right;
                var move = cam.transform.TransformDirection(wish);
                if (Inp.Held(KeyCode.Space)) move += Vector3.up;
                if (Inp.Held(KeyCode.LeftControl)) move += Vector3.down;
                cam.transform.position += move * (Inp.Held(KeyCode.LeftShift) ? 30f : 10f) * dt;

                if (Inp.Down(KeyCode.Alpha1) && CreatureAI.Instance != null) LookAtFrom(cam, CreatureAI.Instance.transform.position);
                int bot = Inp.Down(KeyCode.Alpha2) ? 0 : Inp.Down(KeyCode.Alpha3) ? 1 : Inp.Down(KeyCode.Alpha4) ? 2 : -1;
                if (bot >= 0)
                {
                    int k = 0;
                    foreach (var p in SenalPlayer.All)
                        if (p.IsBot && k++ == bot) { LookAtFrom(cam, p.transform.position); break; }
                }
            }
        }

        void LookAtFrom(Camera cam, Vector3 target)
        {
            var back = -cam.transform.forward; back.y = 0f;
            if (back.sqrMagnitude < 0.01f) back = Vector3.back;
            cam.transform.position = target + back.normalized * 7f + Vector3.up * 6f;
            cam.transform.LookAt(target + Vector3.up);
            var e = cam.transform.eulerAngles;
            m_Yaw = e.y; m_Pitch = e.x > 180f ? e.x - 360f : e.x;
        }

        static void Toggle(bool on)
        {
            var cam = Camera.main;
            var local = SenalPlayer.Local;
            if (cam == null) return;
            Active = on;
            if (on)
            {
                cam.transform.SetParent(null, true);
                var e = cam.transform.eulerAngles;
                s_Instance.m_Yaw = e.y; s_Instance.m_Pitch = e.x > 180f ? e.x - 360f : e.x;
                cam.cullingMask |= 1 << Procedural.LayerOnlySecurityCams;
            }
            else if (local != null)
            {
                cam.transform.SetParent(local.Head, false);
                cam.transform.localPosition = Vector3.zero;
                cam.transform.localRotation = Quaternion.identity;
                cam.cullingMask &= ~(1 << Procedural.LayerOnlySecurityCams);
            }
        }

        /// <summary>Etiquetas sobre la criatura y los jugadores (las dibuja SenalUI).</summary>
        public static void DrawLabels()
        {
            var cam = Camera.main;
            if (!Active || cam == null) return;
            float sx = Ui.Width / Screen.width, sy = Ui.VirtualHeight / Screen.height;
            var c = CreatureAI.Instance;
            if (c != null) Label(cam, c.transform.position + Vector3.up * 3.6f, $"<b>CRIATURA</b>\n{c.CurrentState.Value}\n{c.SearchInfo}", new Color(1f, 0.4f, 0.4f), sx, sy);
            foreach (var p in SenalPlayer.All)
            {
                if (p.IsOperatorRole) continue;
                var bb = p.GetComponent<BotBrain>();
                string what = !p.Alive.Value ? "muerto" : bb != null ? bb.Describe() : (p.HiddenIn.Value >= 0 ? "escondido" : "");
                if (p.CarriedPiece.Value >= 0) what += " · lleva pieza";
                Label(cam, p.transform.position + Vector3.up * 2.3f, $"<b>{p.DisplayName}</b>\n{what}", Color.white, sx, sy);
            }
            Ui.Shadowed(new Rect(16, Ui.VirtualHeight - 40, 900, 26), "CÁMARA LIBRE (F4 volver) · WASD + mouse · Espacio/Ctrl subir/bajar · Shift rápido · 1 criatura · 2-4 bots · F3 cerebro de la criatura", Ui.Tiny);
        }

        static void Label(Camera cam, Vector3 world, string text, Color col, float sx, float sy)
        {
            var sp = cam.WorldToScreenPoint(world);
            if (sp.z <= 0f) return;
            var r = new Rect(sp.x * sx - 120, (Screen.height - sp.y) * sy - 40, 240, 60);
            var prev = GUI.color; GUI.color = col;
            Ui.Shadowed(r, text, Ui.TinyCentered);
            GUI.color = prev;
        }
    }
}

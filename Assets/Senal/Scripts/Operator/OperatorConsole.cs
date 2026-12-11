using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Pantalla de la consola del Operador: cámara elegida, mapa con puertas y sirenas,
    /// energía, luces y estado de fusibles. Se abre con E frente a la consola.
    /// La radio (V) sigue funcionando con la consola abierta.
    /// </summary>
    public class OperatorConsole : MonoBehaviour
    {
        public static bool IsOpen { get; private set; }
        public static int LastToggleFrame { get; private set; } = -1;

        Texture2D m_Noise;
        Color32[] m_NoisePixels;
        float m_NoiseTimer;
        readonly System.Random m_Rng = new System.Random();

        public static void Open()
        {
            if (IsOpen || Time.frameCount == LastToggleFrame) return;
            IsOpen = true;
            LastToggleFrame = Time.frameCount;
        }

        public static void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            LastToggleFrame = Time.frameCount;
        }

        void Awake()
        {
            m_Noise = new Texture2D(160, 90, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            m_NoisePixels = new Color32[160 * 90];
        }

        void Update()
        {
            SecurityCameras.Tick();
            var gs = GameState.Instance;
            var local = SenalPlayer.Local;
            if (IsOpen && (gs == null || !gs.IsNight || local == null || !local.IsOperatorRole)) Close();
            if (!IsOpen) return;

            if (Time.frameCount != LastToggleFrame && (Inp.Down(KeyCode.E) || Inp.Down(KeyCode.Escape))) { Close(); return; }
            if (Inp.Down(KeyCode.Alpha1)) SecurityCameras.Selected = 0;
            if (Inp.Down(KeyCode.Alpha2)) SecurityCameras.Selected = 1;
            if (Inp.Down(KeyCode.Alpha3)) SecurityCameras.Selected = 2;

            m_NoiseTimer -= Time.deltaTime;
            if (m_NoiseTimer <= 0f)
            {
                m_NoiseTimer = 0.05f;
                for (int i = 0; i < m_NoisePixels.Length; i++)
                {
                    byte v = (byte)m_Rng.Next(256);
                    m_NoisePixels[i] = new Color32(v, v, v, 255);
                }
                m_Noise.SetPixels32(m_NoisePixels);
                m_Noise.Apply(false);
            }
        }

        void OnGUI()
        {
            if (!IsOpen) return;
            var gs = GameState.Instance;
            if (gs == null) return;
            Ui.Begin();
            float W = Ui.Width;
            Ui.Fill(new Rect(0, 0, W, Ui.VirtualHeight), new Color(0.02f, 0.03f, 0.02f, 0.97f));
            GUI.Label(new Rect(20, 12, 600, 40), "CONSOLA DEL OPERADOR", Ui.Title);
            GUI.Label(new Rect(W - 420, 20, 400, 30), "E o Esc: levantarte  ·  V: hablar por radio  ·  1/2/3: cámaras", Ui.Tiny);

            // ---- Cámara ----
            var feed = new Rect(20, 60, 740, 416);
            int sel = SecurityCameras.Selected;
            float stat = SecurityCameras.StaticLevel(sel);
            var prev = GUI.color;
            GUI.color = new Color(0.75f, 1f, 0.75f);
            GUI.DrawTexture(feed, SecurityCameras.FeedTexture, ScaleMode.StretchToFill, false);
            GUI.color = new Color(1f, 1f, 1f, stat);
            GUI.DrawTexture(feed, m_Noise, ScaleMode.StretchToFill, true);
            GUI.color = prev;
            string camLabel = SecurityCameras.Name(sel);
            if (!gs.HasPower) camLabel += "  ·  SIN ENERGÍA";
            else if (!gs.FuseOk(FuseFlags.Cameras)) camLabel += "  ·  SIN SEÑAL (fusible)";
            else if (stat > 0.5f) camLabel += "  ·  INTERFERENCIA";
            Ui.Shadowed(new Rect(feed.x + 10, feed.y + 6, 500, 30), camLabel, Ui.Label);
            if (Mathf.Repeat(Time.time, 1f) < 0.5f) Ui.Fill(new Rect(feed.xMax - 26, feed.y + 12, 12, 12), Color.red);

            for (int i = 0; i < SecurityCameras.Cams.Count; i++)
            {
                var prevBg = GUI.backgroundColor;
                GUI.backgroundColor = i == sel ? Color.green : Color.gray;
                if (GUI.Button(new Rect(feed.x + i * 125, feed.yMax + 8, 115, 32), SecurityCameras.Name(i))) SecurityCameras.Selected = i;
                GUI.backgroundColor = prevBg;
            }

            // ---- Mapa ----
            var map = new Rect(780, 60, Mathf.Max(300f, W - 800), 470);
            MapView.Draw(map, true);
            GUI.Label(new Rect(map.x, map.yMax + 4, map.width, 40), "Click en A/B/C: abrir o cerrar puerta.  Click en S: sirena (atrae a la criatura).  Amarillo: piezas.", Ui.Tiny);

            // ---- Energía y sistemas ----
            float y = 530;
            var cfg = SenalConfig.Get;
            GUI.Label(new Rect(20, y, 200, 24), $"Energía: {gs.Power.Value:0}%", Ui.Label);
            Ui.Bar(new Rect(160, y + 2, 300, 20), gs.Power.Value / cfg.maxPower, gs.Power.Value > 15 ? Color.green : Color.red);
            if (gs.GeneratorRunning.Value) GUI.Label(new Rect(470, y, 200, 24), "Generador girando", Ui.Label);
            y += 32;

            bool lights = gs.LightsOn.Value;
            if (GUI.Button(new Rect(20, y, 220, 30), lights ? "Apagar reflectores" : $"Prender reflectores (-{cfg.drainLightsPerSecond:0.#}/s)")) gs.SetLightsRpc(!lights);
            for (int i = 0; i < 2; i++)
            {
                string label = gs.ActiveSiren.Value == i ? "SONANDO" : $"{ZoneLayout.SirenNames[i]} (-{cfg.sirenCost:0})";
                if (GUI.Button(new Rect(250 + i * 200, y, 190, 30), label)) gs.SirenRpc(i);
            }
            y += 38;
            for (int i = 0; i < 3; i++)
            {
                string label = (gs.IsDoorClosed(i) ? "Abrir " : "Cerrar ") + ZoneLayout.DoorNames[i];
                if (GUI.Button(new Rect(20 + i * 250, y, 240, 30), label)) gs.ToggleDoorRpc(i);
            }
            y += 40;

            // Fusibles
            float x = 20;
            GUI.Label(new Rect(x, y, 90, 24), "Fusibles:", Ui.Label);
            x += 90;
            foreach (var f in GameState.AllFuses)
            {
                bool ok = gs.FuseOk(f);
                Ui.Fill(new Rect(x, y + 4, 14, 14), ok ? Color.green : Color.red);
                GUI.Label(new Rect(x + 18, y, 110, 24), GameState.FuseName(f), Ui.Label);
                x += 120;
            }
            if (gs.BlownFuses.Value != 0) GUI.Label(new Rect(x, y, 400, 24), "<color=#ff6060>Rearmalos en la caja de la pared oeste</color>", Ui.Label);

            // Radio
            y += 32;
            string radio = !gs.OperatorRadioOnline ? "<color=#ff6060>RADIO MUERTA (sin energía o fusible)</color>"
                : VoiceNet.SendingRadio ? "<color=#ff4040>● TRANSMITIENDO</color>" : "Radio: mantené V para hablar";
            GUI.Label(new Rect(20, y, 500, 24), radio, Ui.Label);
            float rx = 520;
            foreach (var p in SenalPlayer.All)
            {
                if (p.IsOperatorRole) continue;
                var pb = p.GetComponent<VoicePlayback>();
                bool talking = pb != null && pb.RadioActive;
                string state = !p.Alive.Value ? "sin señal" : talking ? "<color=#ff4040>● hablando</color>" : "";
                GUI.Label(new Rect(rx, y, 200, 24), $"{p.DisplayName} {state}", Ui.Label);
                rx += 200;
            }
        }
    }
}

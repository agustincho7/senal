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

        string m_CodeInput = "";
        sbyte m_LastFwd, m_LastTurn;
        float m_DroneSendTimer;
        bool m_TypingCode;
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
            // Compuertas y silencio: andan con o sin la consola abierta.
            if (gs != null && gs.IsNight && local != null && local.IsOperatorRole && local.Alive.Value && !SenalUI.MenuOpen && !m_TypingCode && !SpectatorCam.Active)
            {
                if (Inp.Down(KeyCode.Z)) gs.SetHatchRpc(gs.HatchClosed.Value == 0 ? -1 : 0);
                if (Inp.Down(KeyCode.C)) gs.SetHatchRpc(gs.HatchClosed.Value == 1 ? -1 : 1);
                if (Inp.Down(KeyCode.X)) gs.SetSilentRpc(!gs.BunkerSilent.Value);
            }
            if (!IsOpen) return;

            if (Time.frameCount != LastToggleFrame && (Inp.Down(KeyCode.E) || Inp.Down(KeyCode.Escape))) { Close(); return; }
            if (!m_TypingCode)
            {
                if (Inp.Down(KeyCode.Alpha1)) SecurityCameras.Selected = 0;
                if (Inp.Down(KeyCode.Alpha2)) SecurityCameras.Selected = 1;
                if (Inp.Down(KeyCode.Alpha3)) SecurityCameras.Selected = 2;
                if (Inp.Down(KeyCode.Alpha4)) SecurityCameras.Selected = DroneView.CameraIndex;
                if (Inp.Down(KeyCode.R)) gs.RadarSweepRpc();
            }

            // Pilotear el dron: W/S avanza, A/D gira (con la cámara del dron elegida).
            sbyte fwd = 0, turn = 0;
            if (gs.DroneFlyingNow && SecurityCameras.Selected == DroneView.CameraIndex && !m_TypingCode)
            {
                fwd = (sbyte)((Inp.Held(KeyCode.W) ? 1 : 0) - (Inp.Held(KeyCode.S) ? 1 : 0));
                turn = (sbyte)((Inp.Held(KeyCode.D) ? 1 : 0) - (Inp.Held(KeyCode.A) ? 1 : 0));
            }
            m_DroneSendTimer -= Time.deltaTime;
            if (fwd != m_LastFwd || turn != m_LastTurn || (m_DroneSendTimer <= 0f && (fwd != 0 || turn != 0)))
            {
                gs.DroneInputRpc(fwd, turn);
                m_LastFwd = fwd; m_LastTurn = turn;
                m_DroneSendTimer = 0.5f;
            }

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

        /// <summary>Aviso de ataque y estado de compuertas/silencio. No dice de qué lado rasca: hay que escuchar.</summary>
        static void DrawBunkerStatus(GameState gs, Rect r)
        {
            string st = gs.BunkerSilent.Value ? "SILENCIO: todo apagado, sin radio ni cámaras (X para prender)"
                      : gs.HatchClosed.Value >= 0 ? $"Compuerta {GameState.HatchName(gs.HatchClosed.Value).ToUpper()} cerrada: sin radio ni cámaras"
                      : "";
            if (gs.RaidAlert.Value)
            {
                if (Mathf.Repeat(Time.time, 0.8f) < 0.5f) Ui.Fill(r, new Color(0.5f, 0f, 0f, 0.6f));
                Ui.Shadowed(new Rect(r.x, r.y + 2, r.width, 26), "¡ALGO RASCA UNA COMPUERTA! Escuchá de qué lado: Z izquierda · C derecha · X silencio", Ui.Prompt);
                if (st.Length > 0) Ui.Shadowed(new Rect(r.x, r.y + 28, r.width, 22), st, Ui.TinyCentered);
            }
            else if (st.Length > 0) Ui.Shadowed(new Rect(r.x, r.y + 2, r.width, 22), st, Ui.TinyCentered);
        }

        void OnGUI()
        {
            var gs = GameState.Instance;
            if (gs == null) return;
            var local = SenalPlayer.Local;
            if (!IsOpen)
            {
                // Afuera de la consola, el Operador igual ve el estado del búnker.
                if (local == null || !local.IsOperatorRole || !gs.IsNight || !local.Alive.Value) return;
                Ui.Begin();
                DrawBunkerStatus(gs, new Rect(Ui.Width / 2 - 380, 70, 760, 60));
                return;
            }
            Ui.Begin();
            float W = Ui.Width;
            Ui.Fill(new Rect(0, 0, W, Ui.VirtualHeight), new Color(0.02f, 0.03f, 0.02f, 0.97f));
            GUI.Label(new Rect(20, 12, 600, 40), "CONSOLA DEL OPERADOR", Ui.Title);
            GUI.Label(new Rect(W - 520, 8, 500, 30), "E/Esc: levantarte · V: radio · B: altavoz · 1-4: cámaras y dron · R: radar", Ui.Tiny);
            GUI.Label(new Rect(W - 520, 28, 500, 30), "Z / C: compuerta izquierda / derecha · X: apagar todo (silencio)", Ui.Tiny);
            DrawBunkerStatus(gs, new Rect(360, 10, Mathf.Max(300f, W - 900), 46));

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
            if (gs.BunkerSealed)
            {
                Ui.Fill(feed, Color.black);
                camLabel = gs.BunkerSilent.Value ? "APAGADO (silencio)" : $"SIN SEÑAL · compuerta {GameState.HatchName(gs.HatchClosed.Value)} cerrada";
            }
            Ui.Shadowed(new Rect(feed.x + 10, feed.y + 6, 500, 30), camLabel, Ui.Label);
            if (Mathf.Repeat(Time.time, 1f) < 0.5f) Ui.Fill(new Rect(feed.xMax - 26, feed.y + 12, 12, 12), Color.red);

            for (int i = 0; i < SecurityCameras.Cams.Count; i++)
            {
                var prevBg = GUI.backgroundColor;
                GUI.backgroundColor = i == sel ? Color.green : Color.gray;
                if (GUI.Button(new Rect(feed.x + i * 105, feed.yMax + 8, 98, 32), SecurityCameras.Name(i))) SecurityCameras.Selected = i;
                GUI.backgroundColor = prevBg;
            }
            DrawDroneControls(gs, new Rect(feed.x + 430, feed.yMax + 8, feed.width - 430, 32));
            if (sel == DroneView.CameraIndex && gs.DroneFlyingNow)
                Ui.Shadowed(new Rect(feed.x + 10, feed.yMax - 30, 600, 24), "W/S avanzar · A/D girar · el zumbido atrae a la criatura · sin puertas ni sirenas mientras volás", Ui.Tiny);

            // ---- Mapa ----
            var map = new Rect(780, 60, Mathf.Max(300f, W - 800), 420);
            MapView.Draw(map, true);
            GUI.Label(new Rect(map.x, map.yMax + 4, map.width, 40), "Click en A/B/C: abrir o cerrar puerta.  Click en S: sirena (atrae a la criatura).  Amarillo: piezas.", Ui.Tiny);
            if (gs.NeedsOperator.Value) DrawFieldSupport(gs, new Rect(map.x, map.yMax + 34, map.width, 160));
            DrawSpeakerControls(new Rect(map.x, 680, map.width, 30));

            // ---- Energía y sistemas ----
            // (balizas y código de la antena: DrawFieldSupport)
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
                GUI.enabled = !gs.DroneFlyingNow;
                if (GUI.Button(new Rect(250 + i * 200, y, 190, 30), label)) gs.SirenRpc(i);
                GUI.enabled = true;
            }
            float cd = gs.RadarCooldownLeft;
            string radarLabel = cd > 0f ? $"Radar ({cd:0}s)" : $"Barrido de radar (-{cfg.radarSweepCost:0})";
            if (GUI.Button(new Rect(650, y, 110, 30), radarLabel, Ui.SmallButton)) gs.RadarSweepRpc();
            y += 38;
            for (int i = 0; i < 3; i++)
            {
                string label = (gs.IsDoorClosed(i) ? "Abrir " : "Cerrar ") + ZoneLayout.DoorNames[i];
                GUI.enabled = !gs.DroneFlyingNow;
                if (GUI.Button(new Rect(20 + i * 250, y, 240, 30), label)) gs.ToggleDoorRpc(i);
                GUI.enabled = true;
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

        /// <summary>Balizas para mostrar piezas y teclado del código de la antena.</summary>
        void DrawFieldSupport(GameState gs, Rect r)
        {
            var cfg = SenalConfig.Get;
            float x = r.x, y = r.y;
            GUI.Label(new Rect(x, y, 200, 24), "Balizas:", Ui.Label);
            x += 70;
            for (int i = 0; i < gs.Pieces.Count; i++)
            {
                var ps = gs.Pieces[i];
                string label;
                if (ps.state == PieceState.Delivered) label = $"P{i + 1} conectada";
                else if (ps.state == PieceState.Carried) label = $"P{i + 1} la llevan";
                else if (gs.RevealLeft(i) > 0f) label = $"P{i + 1} marcada {gs.RevealLeft(i):0}s";
                else label = $"Marcar P{i + 1} (-{cfg.markCost:0})";
                GUI.enabled = ps.state == PieceState.OnGround;
                if (GUI.Button(new Rect(x, y, 120, 28), label, Ui.SmallButton)) gs.MarkPieceRpc(i);
                GUI.enabled = true;
                x += 124;
                if (x + 120 > r.xMax) { x = r.x + 70; y += 32; }
            }
            y += 38;

            m_TypingCode = gs.HasPending && GUI.GetNameOfFocusedControl() == "codigo";
            if (!gs.HasPending)
            {
                m_CodeInput = "";
                GUI.Label(new Rect(r.x, y, r.width, 24), "Antena: nadie esperando. La baliza también hace un ruido que oye la criatura.", Ui.Tiny);
                return;
            }
            var carrier = SenalPlayer.Find(gs.PendingCarrier.Value);
            float left = Mathf.Max(0f, gs.PendingUntil.Value - gs.NightTime.Value);
            Ui.Fill(new Rect(r.x - 4, y - 4, r.width + 8, 70), new Color(0.3f, 0.2f, 0f, 0.6f));
            GUI.Label(new Rect(r.x, y, r.width, 24), $"<color=#ffd040>ANTENA: {(carrier != null ? carrier.DisplayName : "?")} espera el código ({left:0} s). Pedíselo por radio.</color>", Ui.Label);
            y += 28;
            GUI.SetNextControlName("codigo");
            m_CodeInput = GUI.TextField(new Rect(r.x, y, 90, 30), m_CodeInput, 3);
            m_CodeInput = new string(System.Array.FindAll(m_CodeInput.ToCharArray(), char.IsDigit));
            bool enter = Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return && GUI.GetNameOfFocusedControl() == "codigo";
            if ((GUI.Button(new Rect(r.x + 100, y, 120, 30), "Confirmar") || enter) && m_CodeInput.Length == 3)
            {
                gs.ConfirmCodeRpc(int.Parse(m_CodeInput));
                m_CodeInput = "";
            }
            GUI.Label(new Rect(r.x + 230, y + 4, r.width - 230, 24), $"Si le errás: chillido en la antena y -{cfg.wrongCodePowerCost:0} de energía.", Ui.Tiny);
        }

        void DrawDroneControls(GameState gs, Rect r)
        {
            string info;
            if (gs.DroneState.Value == GameState.DroneDown)
                info = $"Dron caído · nuevo en {Mathf.Max(0f, gs.DroneReadyAt.Value - gs.NightTime.Value):0} s";
            else
            {
                bool flying = gs.DroneFlyingNow;
                if (GUI.Button(new Rect(r.x, r.y, 110, r.height), flying ? "Aterrizar" : "Despegar dron"))
                {
                    gs.DroneLaunchRpc(!flying);
                    if (!flying) SecurityCameras.Selected = DroneView.CameraIndex;
                }
                info = $"Batería {gs.DroneBattery.Value * 100f:0}%{(flying ? "" : " (cargando)")}";
            }
            GUI.Label(new Rect(r.x + 118, r.y + 6, r.width - 118, 24), info, Ui.Label);
        }

        void DrawSpeakerControls(Rect r)
        {
            int n = ZoneLayout.SpeakerNames.Length;
            int s = VoiceNet.SelectedSpeaker;
            GUI.Label(new Rect(r.x, r.y + 4, 70, 24), "Altavoz:", Ui.Label);
            if (GUI.Button(new Rect(r.x + 72, r.y, 28, r.height), "<")) VoiceNet.SelectedSpeaker = s <= -1 ? n - 1 : s - 1;
            string name = s < 0 ? "apagado" : ZoneLayout.SpeakerNames[s];
            string state = VoiceNet.SendingSpeaker ? "<color=#ff4040>● hablando</color>" : s >= 0 ? "(mantené B)" : "";
            GUI.Label(new Rect(r.x + 106, r.y + 4, 260, 24), $"{name} {state}", Ui.Label);
            if (GUI.Button(new Rect(r.x + 370, r.y, 28, r.height), ">")) VoiceNet.SelectedSpeaker = s + 1 >= n ? -1 : s + 1;
            GUI.Label(new Rect(r.x + 404, r.y + 6, r.width - 404, 24), "Se oye en la zona y atrae a la criatura.", Ui.Tiny);
        }
    }
}

using Steamworks;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Toda la interfaz con IMGUI (sin assets): menú principal, menú de pausa / lobby,
    /// HUD de la noche, carteles de fin y depuración (F3 en el host).
    /// </summary>
    public class SenalUI : MonoBehaviour
    {
        public static bool MenuOpen { get; private set; }

        string m_Ip = "127.0.0.1";
        string m_LobbyId = "";
        bool m_Debug;
        float m_FriendsRefresh;
        System.Collections.Generic.List<(string name, CSteamID lobby)> m_Friends = new System.Collections.Generic.List<(string, CSteamID)>();

        void Start() => SenalAudio.Load();

        void Update()
        {
            var net = SenalNet.Instance;
            bool connected = net != null && net.IsConnected && SenalPlayer.Local != null;

            if (connected && !OperatorConsole.IsOpen && Time.frameCount != OperatorConsole.LastToggleFrame &&
                (Inp.Down(KeyCode.Escape) || Inp.Down(KeyCode.Tab)))
                MenuOpen = !MenuOpen;
            if (!connected) MenuOpen = false;
            SpectatorCam.Ensure();
            if (Inp.Down(KeyCode.F3)) m_Debug = !m_Debug;

            bool wantCursor = !connected || MenuOpen || OperatorConsole.IsOpen;
            SenalPlayer.UiBlocksInput = wantCursor;
            VoiceNet.PushToTalkBlocked = !connected || MenuOpen;
            Cursor.lockState = wantCursor ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = wantCursor;

            if (!connected && Time.time > m_FriendsRefresh && SteamLobby.Instance != null && SteamLobby.Instance.Initialized)
            {
                m_FriendsRefresh = Time.time + 2f;
                m_Friends = SteamLobby.Instance.FriendsInLobbies();
            }
        }

        void OnGUI()
        {
            Ui.Begin();
            var net = SenalNet.Instance;
            if (net == null) return;
            bool connected = net.IsConnected && SenalPlayer.Local != null;
            if (!connected)
            {
                if (net.IsConnected) GUI.Label(new Rect(0, 300, Ui.Width, 40), "Conectando...", Ui.Center);
                else DrawMainMenu(net);
                return;
            }
            if (OperatorConsole.IsOpen) return;

            if (SpectatorCam.Active) SpectatorCam.DrawLabels();
            else DrawHud();
            if (MenuOpen) DrawPauseMenu(net);
            if (m_Debug && net.IsHost) DrawDebug();
        }

        // ================= menú principal =================
        void DrawMainMenu(SenalNet net)
        {
            float W = Ui.Width;
            Ui.Fill(new Rect(0, 0, W, Ui.VirtualHeight), new Color(0f, 0f, 0f, 0.85f));
            GUILayout.BeginArea(new Rect(W / 2 - 330, 40, 660, 660));
            GUILayout.Label("SEÑAL", Ui.Big);
            GUILayout.Label("Prototipo gris · coop de horror y comedia", Ui.Center);
            GUILayout.Space(16);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Tu nombre:", Ui.Label, GUILayout.Width(110));
            var name = GUILayout.TextField(SenalNet.LocalPlayerName, 24);
            if (name != SenalNet.LocalPlayerName) { SenalNet.LocalPlayerName = name; PlayerPrefs.SetString("senal_nombre", name); }
            GUILayout.EndHorizontal();
            GUILayout.Space(12);

            GUILayout.Label("<b>Local (sin Steam)</b> · misma PC o red local", Ui.Label);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Crear partida local", GUILayout.Height(34))) net.StartLocalHost();
            GUILayout.Label("IP:", Ui.Label, GUILayout.Width(30));
            m_Ip = GUILayout.TextField(m_Ip, GUILayout.Width(150), GUILayout.Height(30));
            if (GUILayout.Button("Unirse", GUILayout.Height(34), GUILayout.Width(110))) net.StartLocalClient(m_Ip);
            GUILayout.EndHorizontal();
            GUILayout.Space(14);

            GUILayout.Label("<b>Steam</b> (App ID 480 de prueba)", Ui.Label);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Crear lobby de Steam", GUILayout.Height(34))) net.StartSteamHost();
            if (GUILayout.Button("Buscar amigos jugando", GUILayout.Height(34)))
            {
                if (SteamLobby.Instance.Init()) { m_Friends = SteamLobby.Instance.FriendsInLobbies(); m_FriendsRefresh = Time.time + 2f; }
            }
            GUILayout.EndHorizontal();
            foreach (var f in m_Friends)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("· " + f.name, Ui.Label);
                if (GUILayout.Button("Unirse", GUILayout.Width(110))) SteamLobby.Instance.Join(f.lobby);
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("ID de lobby:", Ui.Label, GUILayout.Width(110));
            m_LobbyId = GUILayout.TextField(m_LobbyId, GUILayout.Width(250));
            if (GUILayout.Button("Unirse por ID", GUILayout.Width(140)) && ulong.TryParse(m_LobbyId.Trim(), out var id))
                SteamLobby.Instance.Join(new CSteamID(id));
            GUILayout.EndHorizontal();
            GUILayout.Label("También podés aceptar la invitación desde el chat de Steam (Shift+Tab en el juego compilado).", Ui.Tiny);

            GUILayout.Space(12);
            DrawMicSettings();
            GUILayout.Space(8);
            if (!string.IsNullOrEmpty(net.Status)) GUILayout.Label(net.Status, Ui.Label);
            if (SteamLobby.Instance != null && !string.IsNullOrEmpty(SteamLobby.Instance.Error))
                GUILayout.Label("<color=#ff8080>" + SteamLobby.Instance.Error + "</color>", Ui.Label);
            GUILayout.EndArea();
        }

        static float Slider(string label, float value, float min, float max, string shown)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {shown}", Ui.Label, GUILayout.Width(260));
            value = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndHorizontal();
            return value;
        }

        static void DrawAudioSettings()
        {
            float m = Slider("Volumen general", SenalAudio.Master, 0f, 1f, $"{SenalAudio.Master * 100f:0}%");
            float e = Slider("Efectos (criatura, sirenas...)", SenalAudio.Effects, 0f, 1f, $"{SenalAudio.Effects * 100f:0}%");
            float v = Slider("Voces y radio", SenalAudio.Voices, 0f, 1.5f, $"{SenalAudio.Voices * 100f:0}%");
            SenalAudio.Set(m, e, v);
            // Umbral: más alto = hay que hablar más fuerte para que el micrófono abierto transmita.
            float th = SenalConfig.Get.voiceActivationThreshold;
            float sens = Slider("Sensibilidad del micrófono", 1f - Mathf.InverseLerp(0.003f, 0.08f, th), 0f, 1f, $"{(1f - Mathf.InverseLerp(0.003f, 0.08f, th)) * 100f:0}%");
            SenalAudio.SetMicThreshold(Mathf.Lerp(0.003f, 0.08f, 1f - sens));
        }

        static void DrawMicSettings()
        {
            GUILayout.BeginHorizontal();
            var devices = Microphone.devices;
            string current = VoiceNet.MicDevice;
            if (string.IsNullOrEmpty(current)) current = PlayerPrefs.GetString("senal_mic", devices.Length > 0 ? devices[0] : "(ninguno)");
            GUILayout.Label("Micrófono: " + current, Ui.Label);
            if (devices.Length > 1 && GUILayout.Button("Cambiar", GUILayout.Width(100)))
            {
                int i = (System.Array.IndexOf(devices, current) + 1) % devices.Length;
                PlayerPrefs.SetString("senal_mic", devices[i]);
                VoiceNet.SetMicDevice(devices[i]);
            }
            GUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(VoiceNet.MicError)) GUILayout.Label("<color=#ff8080>" + VoiceNet.MicError + "</color>", Ui.Tiny);
        }

        // ================= menú de pausa / lobby =================
        void DrawPauseMenu(SenalNet net)
        {
            var gs = GameState.Instance;
            var local = SenalPlayer.Local;
            float W = Ui.Width;
            Ui.Fill(new Rect(W / 2 - 320, 60, 640, 600), new Color(0f, 0f, 0f, 0.88f));
            GUILayout.BeginArea(new Rect(W / 2 - 300, 75, 600, 580));
            GUILayout.Label(gs != null && gs.CurrentPhase.Value == Phase.Lobby ? "BÚNKER · LOBBY" : "MENÚ", Ui.Title);

            GUILayout.Label("<b>Jugadores</b>", Ui.Label);
            foreach (var p in SenalPlayer.All)
            {
                string role = p.IsOperatorRole ? "OPERADOR" : "campo";
                string state = gs != null && gs.IsNight && !p.Alive.Value ? " (muerto)" : "";
                string host = p.IsBot ? " [bot]" : p.OwnerClientId == Unity.Netcode.NetworkManager.ServerClientId ? " [host]" : "";
                GUILayout.Label($"· {p.DisplayName}{host} — {role}{state}", Ui.Label);
            }

            if (gs != null && gs.CurrentPhase.Value == Phase.Lobby)
            {
                GUILayout.Space(6);
                if (local.IsOperatorRole) { if (GUILayout.Button("Prefiero salir afuera (campo)", GUILayout.Height(32))) gs.ClaimOperatorRpc(false); }
                else if (GUILayout.Button("Quiero ser el Operador", GUILayout.Height(32))) gs.ClaimOperatorRpc(true);

                if (net.IsHost)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"Bots de campo: {BotManager.Count} (para probar solo)", Ui.Label, GUILayout.Width(330));
                    if (GUILayout.Button("−", GUILayout.Width(40), GUILayout.Height(28))) BotManager.Remove();
                    if (GUILayout.Button("+", GUILayout.Width(40), GUILayout.Height(28))) BotManager.Add();
                    GUILayout.EndHorizontal();
                    GUILayout.Label("Host: F4 cámara libre para mirar a la criatura y a los bots · F3 su cerebro", Ui.Tiny);
                    if (GUILayout.Button($"EMPEZAR LA NOCHE {gs.CampaignNight.Value + 1}: {gs.Night.Name.ToUpper()}", GUILayout.Height(40))) { gs.StartNightRpc(); MenuOpen = false; }
                }
                else GUILayout.Label("Esperando a que el host empiece la noche.", Ui.Label);
            }
            if (gs != null && (gs.CurrentPhase.Value == Phase.Won || gs.CurrentPhase.Value == Phase.Lost) && net.IsHost)
            {
                if (GUILayout.Button("Volver al búnker (lobby)", GUILayout.Height(36))) { gs.BackToLobbyRpc(); MenuOpen = false; }
            }

            if (net.CurrentMode == SenalNet.Mode.Steam && SteamLobby.Instance.InLobby)
            {
                GUILayout.Space(6);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Invitar amigos (Steam)", GUILayout.Height(30))) SteamLobby.Instance.Invite();
                if (GUILayout.Button("Copiar ID del lobby", GUILayout.Height(30))) GUIUtility.systemCopyBuffer = SteamLobby.Instance.CurrentLobby.m_SteamID.ToString();
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Sensibilidad del mouse: {SenalConfig.Get.mouseSensitivity:0.0}", Ui.Label, GUILayout.Width(260));
            SenalConfig.Get.mouseSensitivity = GUILayout.HorizontalSlider(SenalConfig.Get.mouseSensitivity, 0.3f, 6f);
            GUILayout.EndHorizontal();
            DrawAudioSettings();
            DrawMicSettings();
            VoiceNet.MicMuted = GUILayout.Toggle(VoiceNet.MicMuted, " Micrófono abierto silenciado (M)");

            GUILayout.Space(8);
            GUILayout.Label("<b>Controles</b>  WASD moverse · Shift correr (hace ruido) · E usar · F linterna · V radio · M silenciar micrófono · G grito de prueba · Q empujar · X apagar linterna ajena · T petardo · Tab/Esc menú · F3 depuración (host)", Ui.Tiny);
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Volver al juego", GUILayout.Height(34))) MenuOpen = false;
            if (GUILayout.Button("Desconectar", GUILayout.Height(34))) { MenuOpen = false; net.Disconnect(); }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        // ================= HUD =================
        void DrawHud()
        {
            var gs = GameState.Instance;
            var local = SenalPlayer.Local;
            float W = Ui.Width, H = Ui.VirtualHeight;
            if (gs == null || local == null) return;
            var phase = gs.CurrentPhase.Value;

            if (local.Alive.Value && local.HiddenIn.Value >= 0) DrawLockerView(local, W, H);

            // Mira
            if (!MenuOpen) Ui.Fill(new Rect(W / 2 - 2, H / 2 - 2, 4, 4), new Color(1f, 1f, 1f, 0.6f));

            // Rol
            string role = local.IsOperatorRole ? "OPERADOR" : "CAMPO";
            if (phase == Phase.Night && !local.Alive.Value) role = "FANTASMA";
            Ui.Shadowed(new Rect(16, 10, 400, 30), role, Ui.Label);

            if (phase == Phase.Lobby)
            {
                string op = "nadie";
                foreach (var p in SenalPlayer.All) if (p.IsOperatorRole) op = p.DisplayName;
                Ui.Shadowed(new Rect(16, 34, 700, 60), $"Estás en el búnker. Operador: <b>{op}</b>.  Apretá <b>Tab</b> para elegir rol{(SenalNet.Instance.IsHost ? " y empezar la noche" : "")}.", Ui.Label);
                Ui.Shadowed(new Rect(16, 62, 700, 30), $"Próxima: <b>Noche {gs.CampaignNight.Value + 1} de {Campaign.Count} · {gs.Night.Name}</b>", Ui.Label);
                // La última transmisión sigue en pantalla en el lobby hasta que empiece la noche.
                DrawOutcome(gs, W, H, false);
            }

            // Aviso de interacción
            if (local.Focus != null && !MenuOpen)
            {
                string prompt = local.Focus.Prompt(local);
                if (!string.IsNullOrEmpty(prompt)) Ui.Shadowed(new Rect(W / 2 - 300, H / 2 + 30, 600, 30), prompt, Ui.Prompt);
            }

            // Anuncios
            float y = 60;
            foreach (var a in GameState.Announcements)
            {
                float age = Time.time - a.time;
                if (age > 9f) continue;
                Ui.Shadowed(new Rect(W / 2 - 400, y, 800, 28), a.text, Ui.Prompt);
                y += 28;
            }

            if (phase == Phase.Night)
            {
                if (!local.Alive.Value)
                    Ui.Shadowed(new Rect(W / 2 - 400, H - 140, 800, 30), "Sos un fantasma: WASD, espacio, ctrl para volar. E: hacer parpadear luces · G: golpe (la criatura lo oye) · V: susurrar por radio", Ui.Prompt);
                else if (GameState.LocalCode >= 0)
                {
                    float left = Mathf.Max(0f, gs.PendingUntil.Value - gs.NightTime.Value);
                    Ui.Shadowed(new Rect(0, H / 2 - 150, W, 60), $"CÓDIGO  {GameState.LocalCode}", Ui.Big);
                    Ui.Shadowed(new Rect(W / 2 - 400, H / 2 - 90, 800, 30), $"Dictáselo al Operador por radio (mantené V). Quedan {left:0} s.", Ui.Prompt);
                }
                else if (local.CarriedPiece.Value >= 0)
                    Ui.Shadowed(new Rect(W / 2 - 300, H - 140, 600, 30), "Llevás una pieza: buscá la antena.", Ui.Prompt);
                if (local.Alive.Value && !local.IsOperatorRole)
                    Ui.Shadowed(new Rect(W - 420, H - 44, 410, 24), $"Q empujar · X apagar linterna ajena · T petardo ({local.Firecrackers.Value})", Ui.Tiny);
                Ui.Shadowed(new Rect(W - 420, 10, 410, 24), $"Noche {gs.CampaignNight.Value + 1} · {gs.Night.Name} · {Mathf.FloorToInt(gs.NightTime.Value / 60f)}:{Mathf.FloorToInt(gs.NightTime.Value % 60f):00}", Ui.Tiny);
                if (local.IsOperatorRole)
                    Ui.Shadowed(new Rect(16, 34, 700, 30), $"Energía {gs.Power.Value:0}%  ·  Antena {gs.Delivered.Value}/{gs.PiecesTotal.Value}  ·  E en la consola para ver cámaras y mapa", Ui.Label);
            }
            if (phase == Phase.Won || phase == Phase.Lost)
            {
                Ui.Shadowed(new Rect(0, H / 2 - 160, W, 60), phase == Phase.Won ? "¡LA ANTENA TRANSMITE!" : "SE PERDIÓ LA SEÑAL", Ui.Big);
                Ui.Shadowed(new Rect(0, H / 2 - 100, W, 30), SenalNet.Instance.IsHost ? "Tab: menú para volver al búnker" : "Esperando al host...", Ui.Center);
                DrawOutcome(gs, W, H, true);
            }

            // Micrófono y radio
            float by = H - 70;
            string mic = VoiceNet.MicMuted ? "Micrófono abierto: SILENCIADO (M)" : (VoiceNet.SendingProximity ? "Micrófono abierto: <color=#80ff80>hablando</color>" : "Micrófono abierto (M)");
            Ui.Shadowed(new Rect(16, by, 400, 24), mic, Ui.Label);
            Ui.Bar(new Rect(16, by + 26, 200, 10), VoiceNet.MicLevel * 8f, VoiceNet.MicLevel > SenalConfig.Get.voiceActivationThreshold ? Color.green : Color.gray);
            bool radioOk = VoiceNet.CanUseRadio(local);
            string radio = !radioOk ? "Radio: sin señal" : VoiceNet.SendingRadio ? "<color=#ff5050>● RADIO TRANSMITIENDO</color>" : "Radio: mantené V";
            Ui.Shadowed(new Rect(240, by + 14, 400, 24), radio, Ui.Label);

            // Quién habla por radio (lo que suena del otro lado ya tiene retraso)
            float rx = W - 260, ry = H - 40;
            foreach (var p in SenalPlayer.All)
            {
                var pb = p.GetComponent<VoicePlayback>();
                if (pb == null || !pb.RadioActive) continue;
                Ui.Shadowed(new Rect(rx, ry, 250, 24), $"<color=#ff8080>[radio] {p.DisplayName}</color>", Ui.Label);
                ry -= 24;
            }

            // Nombres de otros jugadores cercanos (ayuda a probar; con niebla casi no se ven)
            var cam = Camera.main;
            if (cam != null)
            {
                foreach (var p in SenalPlayer.All)
                {
                    if (p == local) continue;
                    if (phase == Phase.Night && !p.Alive.Value && local.Alive.Value) continue;
                    float d = Vector3.Distance(cam.transform.position, p.transform.position);
                    if (d > 7f) continue;
                    var gp = Ui.WorldToGui(cam, p.transform.position + Vector3.up * 2.1f, out bool front);
                    if (!front) continue;
                    var pb = p.GetComponent<VoicePlayback>();
                    string speaking = pb != null && pb.ProximityActive ? " (habla)" : "";
                    Ui.Shadowed(new Rect(gp.x - 100, gp.y - 12, 200, 24), p.DisplayName + speaking, Ui.Center);
                }
            }
        }

        // ================= adentro del armario =================
        /// <summary>Transmisión entre noches: un pedazo de la historia si ganaron, o el reinicio si perdieron.</summary>
        static void DrawOutcome(GameState gs, float W, float H, bool big)
        {
            int o = gs.Outcome.Value;
            if (o == -1) return;
            string text = o == -2 ? Campaign.LostText : o == 100 ? Campaign.Ending : Campaign.Get(o).Story;
            if (o >= 0 && o < 100) text += $"\n\nPróxima: Noche {gs.CampaignNight.Value + 1} · {gs.Night.Name}. La criatura se acuerda de ustedes.";
            var r = big ? new Rect(W / 2 - 420, H / 2 - 50, 840, 200) : new Rect(16, H - 330, 640, 180);
            Ui.Fill(r, new Color(0f, 0.04f, 0f, 0.75f));
            var style = new GUIStyle(Ui.Label) { wordWrap = true, richText = true };
            style.normal.textColor = new Color(0.6f, 1f, 0.6f);
            GUI.Label(new Rect(r.x + 14, r.y + 10, r.width - 28, r.height - 20), text, style);
        }

        static void DrawLockerView(SenalPlayer local, float W, float H)
        {
            var kind = ZoneLayout.LockerKind(local.HiddenIn.Value);
            var black = new Color(0f, 0f, 0f, 0.97f);
            if (local.Crawling.Value)
            {
                Ui.Fill(new Rect(0, 0, W, H), Color.black);
                Ui.Shadowed(new Rect(W / 2 - 300, H / 2 - 13, 600, 26), "Gateando por el conducto...", Ui.Prompt);
                return;
            }
            if (kind == ZoneLayout.HideKind.Table)
            {
                // Bajo la mesa: la tapa arriba y la lona a los costados.
                Ui.Fill(new Rect(0, 0, W, H * 0.42f), black);
                Ui.Fill(new Rect(0, H * 0.42f, W * 0.12f, H), new Color(0f, 0f, 0f, 0.85f));
                Ui.Fill(new Rect(W * 0.88f, H * 0.42f, W * 0.12f, H), new Color(0f, 0f, 0f, 0.85f));
                DrawBreath(local, W, H, "Bajo la mesa", "Mantené Espacio para no respirar · E salir · se ve más que en un armario");
                return;
            }
            if (kind == ZoneLayout.HideKind.Vent)
            {
                // Adentro del conducto: sólo la rejilla.
                Ui.Fill(new Rect(0, 0, W, H * 0.45f), black);
                Ui.Fill(new Rect(0, H * 0.75f, W, H * 0.25f), black);
                Ui.Fill(new Rect(0, H * 0.45f, W * 0.3f, H * 0.3f), black);
                Ui.Fill(new Rect(W * 0.7f, H * 0.45f, W * 0.3f, H * 0.3f), black);
                for (int k = 0; k < 5; k++) Ui.Fill(new Rect(W * 0.3f, H * 0.45f + k * H * 0.06f, W * 0.4f, H * 0.012f), black);
                DrawBreath(local, W, H, "En el conducto", "Espacio no respirar · Q gatear al otro cuarto · E salir");
                return;
            }
            // Armario: todo negro salvo las rendijas de la puerta a la altura de los ojos.
            float bandTop = H * 0.36f, slit = H * 0.035f, gap = H * 0.03f;
            int slits = 4;
            float left = W * 0.22f, right = W * 0.78f;
            Ui.Fill(new Rect(0, 0, W, bandTop), black);
            float y = bandTop;
            for (int i = 0; i < slits; i++)
            {
                Ui.Fill(new Rect(0, y, left, slit), black);
                Ui.Fill(new Rect(right, y, W - right, slit), black);
                y += slit;
                Ui.Fill(new Rect(0, y, W, gap), black);
                y += gap;
            }
            Ui.Fill(new Rect(0, y, W, H - y), black);

            DrawBreath(local, W, H, "Escondido", "Mantené Espacio para no respirar cuando esté cerca · E salir · la criatura puede revisar el armario");
        }

        static void DrawBreath(SenalPlayer local, float W, float H, string idle, string help)
        {
            // Aire
            float breath = local.Breath;
            var barCol = local.HoldingBreath.Value ? new Color(0.4f, 0.7f, 1f) : breath < 0.35f ? new Color(1f, 0.3f, 0.2f) : new Color(0.8f, 0.8f, 0.8f);
            Ui.Fill(new Rect(W / 2 - 150, H - 120, 300, 12), new Color(0.15f, 0.15f, 0.15f, 0.9f));
            Ui.Fill(new Rect(W / 2 - 150, H - 120, 300 * breath, 12), barCol);
            string state = local.HoldingBreath.Value ? "Aguantando la respiración..." : breath < 0.35f ? "Recuperando el aire" : idle;
            Ui.Shadowed(new Rect(W / 2 - 300, H - 150, 600, 26), state, Ui.Prompt);
            Ui.Shadowed(new Rect(W / 2 - 300, H - 100, 600, 24), help, Ui.TinyCentered);
        }

        // ================= depuración (host) =================
        void DrawDebug()
        {
            var gs = GameState.Instance;
            var c = CreatureAI.Instance;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("<b>DEPURACIÓN (F3)</b>");
            if (gs != null) sb.AppendLine($"fase {gs.CurrentPhase.Value} · energía {gs.Power.Value:0} · puertas {System.Convert.ToString(gs.DoorsClosed.Value, 2)} · fusibles {System.Convert.ToString(gs.BlownFuses.Value, 2)}");
            if (c != null)
            {
                var cell = ZoneLayout.WorldToCell(c.transform.position);
                sb.AppendLine($"criatura: {c.CurrentState.Value} en celda {cell} · {c.DebugText}");
                var d = c.Director;
                if (d != null)
                {
                    string left = d.Relaxing ? $" ({d.PhaseEndsAt - Time.time:0}s)" : "";
                    sb.AppendLine($"<b>Director</b>: {(d.Relaxing ? "RESPIRO" : "cazando")}{left} · nadie cerca hace {d.BoredFor:0}s");
                    sb.AppendLine($"  última: {d.LastHint}");
                    if (c.SearchInfo.Length > 0) sb.AppendLine($"  búsqueda: {c.SearchInfo} (quedan {c.SearchLeft})");
                    sb.AppendLine($"  se salvaron: armarios {d.Hides} · señuelos {d.Decoys} · escapes {d.Escapes} ({d.DarkEscapes} a oscuras)");
                    sb.AppendLine(d.LearnLog.Count == 0 ? "  todavía no aprendió nada" : "  <b>aprendido:</b>");
                    foreach (var l in d.LearnLog) sb.AppendLine("   · " + l);
                    foreach (var kv in d.Menace)
                    {
                        var p = SenalPlayer.Find(kv.Key);
                        int bars = Mathf.RoundToInt(kv.Value / SenalConfig.Get.menaceMax * 20f);
                        sb.AppendLine($"  {(p != null ? p.DisplayName : kv.Key.ToString()),-14} {new string('|', bars)}{new string('.', 20 - bars)} {kv.Value:0}");
                    }
                }
            }
            if (CreatureLog.CurrentFile.Length > 0) sb.AppendLine("bitácora: " + System.IO.Path.GetFileName(CreatureLog.CurrentFile));
            sb.AppendLine("ruidos recientes:");
            foreach (var n in NoiseSystem.Recent)
            {
                var src = n.sourceClientId != NoiseSystem.NoSource ? SenalPlayer.Find(n.sourceClientId) : null;
                sb.AppendLine($"  {n.kind} vol {n.loudness:0.00} {(src != null ? src.DisplayName : "")}");
            }
            Ui.Fill(new Rect(Ui.Width - 470, 50, 460, 520), new Color(0f, 0f, 0f, 0.7f));
            GUI.Label(new Rect(Ui.Width - 460, 55, 440, 510), sb.ToString(), Ui.Tiny);
        }
    }
}

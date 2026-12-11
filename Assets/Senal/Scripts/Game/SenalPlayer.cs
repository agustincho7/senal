using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Jugador en primera persona. El movimiento lo manda el dueño (OwnerNetworkTransform);
    /// todo lo que cambia el mundo se pide al host por RPC en GameState.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class SenalPlayer : NetworkBehaviour
    {
        public static readonly List<SenalPlayer> All = new List<SenalPlayer>();
        public static SenalPlayer Local { get; private set; }
        /// <summary>Lo prenden el menú y la consola para que el mouse no mueva la cámara.</summary>
        public static bool UiBlocksInput;

        public static SenalPlayer Find(ulong clientId)
        {
            for (int i = 0; i < All.Count; i++) if (All[i].Id == clientId) return All[i];
            return null;
        }

        public NetworkVariable<FixedString32Bytes> PlayerName = new NetworkVariable<FixedString32Bytes>(default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        public NetworkVariable<bool> Alive = new NetworkVariable<bool>(true);
        public NetworkVariable<int> CarriedPiece = new NetworkVariable<int>(-1);
        public NetworkVariable<bool> FlashlightOn = new NetworkVariable<bool>(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        /// <summary>Bot de campo controlado por el host (para probar solo). Se fija antes de aparecer.</summary>
        public NetworkVariable<bool> IsBotVar = new NetworkVariable<bool>(false);
        public bool IsBot => IsBotVar.Value || m_BotLocal;
        /// <summary>(Host, banco de pruebas) La criatura no lo puede matar.</summary>
        public bool BenchImmortal;
        bool m_BotLocal;
        /// <summary>Identidad del jugador: el id de cliente, o uno propio para los bots (que son del host).</summary>
        public ulong Id => IsBot ? 1000UL + NetworkObjectId : OwnerClientId;
        /// <summary>Es el jugador humano de esta computadora.</summary>
        bool IsHuman => IsOwner && !IsBot;
        /// <summary>Velocidad del empujón (la usan el dueño humano y el bot).</summary>
        public Vector3 ShoveVelocity { get => m_ShoveVelocity; set => m_ShoveVelocity = value; }

        /// <summary>Armario donde está escondido (-1 ninguno). Lo decide el host.</summary>
        public NetworkVariable<int> HiddenIn = new NetworkVariable<int>(-1);
        /// <summary>Gateando por un conducto (unos segundos): no se puede salir ni lo encuentran.</summary>
        public NetworkVariable<bool> Crawling = new NetworkVariable<bool>(false);
        public NetworkVariable<bool> HoldingBreath = new NetworkVariable<bool>(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        /// <summary>(Dueño) Aire que queda, de 0 a 1.</summary>
        public float Breath { get; private set; } = 1f;
        bool m_OutOfBreath;
        float m_HideYawBase;
        int m_LastHidden = -1;
        public NetworkVariable<int> Firecrackers = new NetworkVariable<int>(0);
        public NetworkVariable<float> LookPitch = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        public string DisplayName
        {
            get
            {
                var n = PlayerName.Value.ToString();
                return string.IsNullOrWhiteSpace(n) ? $"Jugador {Id}" : n;
            }
        }

        public bool IsOperatorRole => GameState.Instance != null && GameState.Instance.OperatorId.Value == Id;
        public Transform Head => m_Head;
        public Interactable Focus { get; private set; }

        CharacterController m_Cc;
        Transform m_Head;
        Light m_Flashlight;

        /// <summary>Cerca de la criatura la linterna parpadea (más cuanto más cerca).</summary>
        bool FlickerOff()
        {
            if (IsOperatorRole) return false;
            // Susto de un fantasma cerca
            if (Time.time < GameState.GhostFlickerUntil && Vector3.Distance(GameState.GhostFlickerPos, transform.position) < Cfg.ghostFlickerRange)
                return Mathf.PerlinNoise(Time.time * 14f, Id * 1.7f) < 0.5f;
            var c = CreatureAI.Instance;
            if (c == null) return false;
            float d = Vector3.Distance(c.transform.position, transform.position);
            float k = 1f - d / Cfg.flashlightFlickerRange;
            if (k <= 0f) return false;
            // Ruido determinista por tiempo: apagones cortos e irregulares.
            float n = Mathf.PerlinNoise(Time.time * 9f, Id * 3.1f);
            return n < k * 0.55f;
        }
        GameObject m_Body, m_CarryVisual;
        float m_Pitch, m_VerticalVelocity, m_PitchSendTimer;
        bool m_Cranking, m_NeedsLobbyTeleport;

        static SenalConfig Cfg => SenalConfig.Get;

        void Awake()
        {
            m_Cc = GetComponent<CharacterController>();
            m_Cc.height = 1.8f;
            m_Cc.radius = 0.35f;
            m_Cc.center = new Vector3(0f, 0.9f, 0f);

            m_Body = new GameObject("Cuerpo");
            m_Body.transform.SetParent(transform, false);
            Procedural.Prim(PrimitiveType.Capsule, "Capsula", m_Body.transform, new Vector3(0f, 0.9f, 0f), new Vector3(0.7f, 0.9f, 0.7f), Color.gray, false);
            Procedural.Box("Nariz", m_Body.transform, new Vector3(0f, 1.55f, 0.35f), new Vector3(0.2f, 0.12f, 0.25f), Color.black, false);

            m_Head = new GameObject("Cabeza").transform;
            m_Head.SetParent(transform, false);
            m_Head.localPosition = new Vector3(0f, 1.6f, 0f);

            var fl = new GameObject("Linterna");
            fl.transform.SetParent(m_Head, false);
            fl.transform.localPosition = new Vector3(0.25f, -0.15f, 0.2f);
            m_Flashlight = fl.AddComponent<Light>();
            m_Flashlight.type = LightType.Spot;
            m_Flashlight.range = Cfg.flashlightRange;
            m_Flashlight.spotAngle = Cfg.flashlightAngle;
            m_Flashlight.intensity = 2.2f;
            m_Flashlight.color = new Color(1f, 0.95f, 0.8f);
            m_Flashlight.shadows = LightShadows.Soft;

            m_CarryVisual = Procedural.Box("PiezaEnMano", m_Head, new Vector3(0.3f, -0.45f, 0.6f), new Vector3(0.35f, 0.35f, 0.35f), new Color(1f, 0.8f, 0.1f), false, 1.5f);
            m_CarryVisual.SetActive(false);
        }

        public override void OnNetworkSpawn()
        {
            if (BotManager.SpawningBot && IsServer) m_BotLocal = true;
            All.Add(this);
            foreach (var r in m_Body.GetComponentsInChildren<Renderer>())
                if (r.name == "Capsula") r.sharedMaterial = Procedural.Mat(Procedural.PlayerColor(Id));

            if (IsHuman)
            {
                Local = this;
                PlayerName.Value = new FixedString32Bytes(Truncate(SenalNet.LocalPlayerName, 28));
                var cam = Camera.main;
                if (cam != null)
                {
                    cam.transform.SetParent(m_Head, false);
                    cam.transform.localPosition = Vector3.zero;
                    cam.transform.localRotation = Quaternion.identity;
                    cam.nearClipPlane = 0.05f;
                    cam.cullingMask &= ~(1 << Procedural.LayerOnlySecurityCams);
                }
                foreach (var r in m_Body.GetComponentsInChildren<Renderer>()) r.enabled = false;
                // La aprobación de conexión ya pone al jugador en el búnker; si por algo
                // apareció en otro lado, lo movemos en el primer Update.
                m_NeedsLobbyTeleport = Vector3.Distance(transform.position, ZoneLayout.BunkerOrigin) > 20f;
            }
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            if (Local == this)
            {
                var cam = Camera.main;
                if (cam != null && cam.transform.IsChildOf(transform)) cam.transform.SetParent(null, true);
                Local = null;
            }
        }

        static string Truncate(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n));

        Vector3 m_ShoveVelocity;

        [Rpc(SendTo.Owner)]
        public void ShoveOwnerRpc(Vector3 velocity)
        {
            m_ShoveVelocity = velocity;
        }

        [Rpc(SendTo.Owner)]
        public void FlashlightOffOwnerRpc()
        {
            if (IsBot) { FlashlightOn.Value = false; return; }
            FlashlightOn.Value = false;
            GameState.Announcements.Add(("¡Alguien te apagó la linterna! (F para prenderla)", Time.time));
        }

        /// <summary>El compañero vivo más cercano adelante, a menos de "range".</summary>
        SenalPlayer TeammateInFront(float range)
        {
            SenalPlayer best = null;
            float bestD = range;
            foreach (var p in All)
            {
                if (p == this || !p.Alive.Value || p.IsOperatorRole) continue;
                var to = p.transform.position - transform.position; to.y = 0f;
                float d = to.magnitude;
                if (d > bestD || d < 0.01f) continue;
                if (Vector3.Dot(to / d, transform.forward) < 0.3f) continue;
                best = p; bestD = d;
            }
            return best;
        }

        [Rpc(SendTo.Owner)]
        public void TeleportOwnerRpc(Vector3 position, float yaw)
        {
            DoTeleport(position, yaw);
        }

        void DoTeleport(Vector3 position, float yaw)
        {
            m_Cc.enabled = false;
            var rot = Quaternion.Euler(0f, yaw, 0f);
            transform.SetPositionAndRotation(position, rot);
            m_VerticalVelocity = 0f;
            var nt = GetComponent<NetworkTransform>();
            if (nt != null && IsSpawned) nt.Teleport(position, rot, transform.localScale);
            m_Cc.enabled = true;
        }

        void Update()
        {
            if (!IsSpawned) return;
            bool alive = Alive.Value;
            bool localAlive = Local == null || Local.Alive.Value;

            // Los muertos no se ven (salvo para otros muertos, como fantasmas).
            if (!IsHuman) m_Body.SetActive((alive && HiddenIn.Value < 0) || !localAlive);
            m_Flashlight.enabled = FlashlightOn.Value && alive && HiddenIn.Value < 0 && !FlickerOff();
            m_CarryVisual.SetActive(alive && CarriedPiece.Value >= 0);
            if (!IsHuman) m_Head.localRotation = Quaternion.Euler(LookPitch.Value, 0f, 0f);

            if (IsHuman) OwnerUpdate(alive);
            else if (IsBot && IsServer && !alive)
            {
                // Bot fantasma: queda quieto donde murió.
                if (m_Cc.enabled) m_Cc.enabled = false;
            }
        }

        void OwnerUpdate(bool alive)
        {
            float dt = Time.deltaTime;
            if (m_NeedsLobbyTeleport)
            {
                m_NeedsLobbyTeleport = false;
                DoTeleport(GameState.LobbySpot(All.IndexOf(this)), 180f);
            }
            bool input = !UiBlocksInput && !SpectatorCam.Active;

            bool hidden = alive && HiddenIn.Value >= 0;
            var hideKind = hidden ? ZoneLayout.LockerKind(HiddenIn.Value) : ZoneLayout.HideKind.Locker;
            if (hidden && m_LastHidden != HiddenIn.Value) m_HideYawBase = ZoneLayout.LockerYaw(HiddenIn.Value);
            m_LastHidden = hidden ? HiddenIn.Value : -1;
            // Bajo una mesa o en un conducto se mira desde el piso.
            float eye = !hidden ? 1.6f : hideKind == ZoneLayout.HideKind.Table ? 0.45f : hideKind == ZoneLayout.HideKind.Vent ? 0.35f : 1.6f;
            if (Mathf.Abs(m_Head.localPosition.y - eye) > 0.01f) m_Head.localPosition = new Vector3(0f, eye, 0f);
            if (input)
            {
                var md = Inp.MouseDelta * Cfg.mouseSensitivity;
                if (hidden)
                {
                    // Por la rendija se mira poco para los costados; bajo la mesa, un poco más.
                    float lim = hideKind == ZoneLayout.HideKind.Table ? 60f : hideKind == ZoneLayout.HideKind.Vent ? 25f : 35f;
                    float yaw = Mathf.DeltaAngle(m_HideYawBase, transform.eulerAngles.y + md.x);
                    transform.rotation = Quaternion.Euler(0f, m_HideYawBase + Mathf.Clamp(yaw, -lim, lim), 0f);
                    m_Pitch = Mathf.Clamp(m_Pitch - md.y, -20f, hideKind == ZoneLayout.HideKind.Table ? 8f : 20f);
                }
                else
                {
                    transform.Rotate(0f, md.x, 0f, Space.Self);
                    m_Pitch = Mathf.Clamp(m_Pitch - md.y, -85f, 85f);
                }
                m_Head.localRotation = Quaternion.Euler(m_Pitch, 0f, 0f);
            }

            m_PitchSendTimer -= dt;
            if (m_PitchSendTimer <= 0f && Mathf.Abs(LookPitch.Value - m_Pitch) > 1f)
            {
                LookPitch.Value = m_Pitch;
                m_PitchSendTimer = 0.1f;
            }

            Vector3 wish = Vector3.zero;
            if (input)
            {
                if (Inp.Held(KeyCode.W)) wish += Vector3.forward;
                if (Inp.Held(KeyCode.S)) wish += Vector3.back;
                if (Inp.Held(KeyCode.A)) wish += Vector3.left;
                if (Inp.Held(KeyCode.D)) wish += Vector3.right;
            }
            wish = Vector3.ClampMagnitude(wish, 1f);

            if (!alive)
            {
                // Fantasma: vuela atravesando paredes.
                if (m_Cc.enabled) m_Cc.enabled = false;
                var fly = m_Head.TransformDirection(wish) * 7f;
                if (input && Inp.Held(KeyCode.Space)) fly += Vector3.up * 5f;
                if (input && Inp.Held(KeyCode.LeftControl)) fly += Vector3.down * 5f;
                transform.position += fly * dt;
                SetCranking(false);
                Focus = null;
                var g = GameState.Instance;
                if (input && g != null && g.IsNight)
                {
                    if (Inp.Down(KeyCode.E)) g.GhostFlickerRpc();
                    if (Inp.Down(KeyCode.G)) g.GhostKnockRpc();
                }
                return;
            }
            if (hidden)
            {
                if (m_Cc.enabled) m_Cc.enabled = false;
                SetCranking(false);
                Focus = null;
                var gh = GameState.Instance;
                // Contener la respiración: dura poco y si se acaba, jadeás.
                bool hold = input && Inp.Held(KeyCode.Space) && !m_OutOfBreath;
                if (hold)
                {
                    Breath -= dt / Cfg.breathHoldSeconds;
                    if (Breath <= 0f)
                    {
                        Breath = 0f;
                        m_OutOfBreath = true;
                        hold = false;
                        gh?.GaspRpc();
                    }
                }
                else
                {
                    Breath = Mathf.Min(1f, Breath + Cfg.breathRecoverPerSecond * dt);
                    if (m_OutOfBreath && Breath > 0.35f) m_OutOfBreath = false;
                }
                if (HoldingBreath.Value != hold) HoldingBreath.Value = hold;
                if (input && !Crawling.Value && Inp.Down(KeyCode.E) && gh != null) gh.ExitLockerRpc();
                if (input && !Crawling.Value && hideKind == ZoneLayout.HideKind.Vent && Inp.Down(KeyCode.Q) && gh != null) gh.CrawlVentRpc();
                return;
            }
            if (HoldingBreath.Value) HoldingBreath.Value = false;
            Breath = Mathf.Min(1f, Breath + Cfg.breathRecoverPerSecond * dt);
            if (!m_Cc.enabled) m_Cc.enabled = true;

            bool sprint = input && Inp.Held(KeyCode.LeftShift);
            var move = transform.TransformDirection(wish) * (sprint ? Cfg.sprintSpeed : Cfg.walkSpeed);
            if (m_Cc.isGrounded) m_VerticalVelocity = -1f;
            else m_VerticalVelocity -= 20f * dt;
            move.y = m_VerticalVelocity;
            // Empujón: un impulso que se apaga rápido.
            move += m_ShoveVelocity;
            m_ShoveVelocity = Vector3.MoveTowards(m_ShoveVelocity, Vector3.zero, 25f * dt);
            m_Cc.Move(move * dt);

            // Interacción
            Focus = input ? FindFocus() : null;
            var gs = GameState.Instance;
            if (input && Focus != null && Inp.Down(KeyCode.E) && gs != null)
            {
                switch (Focus.kind)
                {
                    case InteractKind.Console:
                        if (IsOperatorRole) OperatorConsole.Open();
                        break;
                    case InteractKind.Fuse:
                        if (IsOperatorRole) gs.ResetFuseRpc(Focus.index);
                        break;
                    case InteractKind.Piece:
                        gs.PickupRpc(Focus.index);
                        break;
                    case InteractKind.Antenna:
                        gs.DeliverRpc();
                        break;
                    case InteractKind.Locker:
                        if (!IsOperatorRole) gs.EnterLockerRpc(Focus.index);
                        break;
                    case InteractKind.Hatch:
                        if (Focus.index == 2) { if (!IsOperatorRole) gs.TakeConsoleRpc(); }
                        else if (IsOperatorRole) gs.SetHatchRpc(gs.HatchClosed.Value == Focus.index ? -1 : Focus.index);
                        break;
                }
            }
            bool crankNow = input && Focus != null && Focus.kind == InteractKind.Generator && Inp.Held(KeyCode.E) && IsOperatorRole;
            SetCranking(crankNow);

            if (input && Inp.Down(KeyCode.F)) FlashlightOn.Value = !FlashlightOn.Value;
            if (input && Inp.Down(KeyCode.G) && gs != null) gs.ScreamTestRpc();

            // Troleo: Q empuja, X apaga la linterna ajena, T tira un petardo.
            if (input && gs != null && gs.IsNight && !IsOperatorRole)
            {
                if (Inp.Down(KeyCode.Q)) { var t = TeammateInFront(Cfg.shoveRange); if (t != null) gs.ShoveRpc(t.Id); }
                if (Inp.Down(KeyCode.X)) { var t = TeammateInFront(Cfg.flashlightSnatchRange); if (t != null) gs.SnatchFlashlightRpc(t.Id); }
                if (Inp.Down(KeyCode.T) && Firecrackers.Value > 0) gs.ThrowFirecrackerRpc(m_Head.position, m_Head.forward);
            }
        }

        void SetCranking(bool on)
        {
            if (on == m_Cranking) return;
            m_Cranking = on;
            if (GameState.Instance != null) GameState.Instance.CrankRpc(on);
        }

        Interactable FindFocus()
        {
            var ray = new Ray(m_Head.position, m_Head.forward);
            var hits = Physics.RaycastAll(ray, Cfg.interactDistance, ~0, QueryTriggerInteraction.Collide);
            System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            Interactable best = null;
            foreach (var h in hits)
            {
                if (h.collider.transform.IsChildOf(transform)) continue;
                var it = h.collider.GetComponentInParent<Interactable>();
                if (it != null && it.isActiveAndEnabled) { best = it; break; }
                if (!h.collider.isTrigger) break; // una pared tapa lo que está detrás
            }
            return best;
        }
    }
}

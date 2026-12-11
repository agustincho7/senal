using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// "El Oyente": no ve. Va hacia el sonido más fuerte que escucha, incluido el
    /// volumen real del micrófono. La lógica corre sólo en el host; los clientes
    /// ven la posición por NetworkTransform y el estado por una NetworkVariable.
    /// </summary>
    public class CreatureAI : NetworkBehaviour
    {
        public enum State : byte { Wander, Investigate, Chase, Pound }

        public static CreatureAI Instance { get; private set; }
        public NetworkVariable<State> CurrentState = new NetworkVariable<State>(State.Wander);

        // ---- host ----
        readonly List<NoiseEvent> m_Noises = new List<NoiseEvent>();
        readonly List<Vector2Int> m_Path = new List<Vector2Int>();
        int m_PathIndex;
        Vector3 m_Goal;
        Vector2Int m_PathGoalCell = new Vector2Int(-99, -99);
        int m_PathDoorMask = -1;
        float m_RepathTimer, m_LingerTimer, m_PoundTimer, m_LastHeardTime, m_KillCooldown;
        ulong m_ChaseTarget = NoiseSystem.NoSource;
        bool m_HasGoal;
        readonly System.Random m_Rng = new System.Random();

        /// <summary>Texto para el overlay de depuración (F3, sólo host).</summary>
        public string DebugText { get; private set; } = "";

        // ---- visual ----
        Transform m_Visual;
        Renderer[] m_Eyes;
        Light m_EyeLight;
        Transform m_ArmL, m_ArmR;
        AudioSource m_Growl, m_Steps;
        Vector3 m_LastVisualPos;
        float m_StepDist;
        float m_GraceUntil;

        static SenalConfig Cfg => SenalConfig.Get;

        void Awake()
        {
            m_Visual = new GameObject("Visual").transform;
            m_Visual.SetParent(transform, false);
            // Silueta alta y flaca, encorvada hacia adelante, casi negra: se recorta contra la niebla.
            var dark = new Color(0.02f, 0.02f, 0.025f);
            var body = new GameObject("Torso").transform;
            body.SetParent(m_Visual, false);
            body.localRotation = Quaternion.Euler(14f, 0f, 0f);
            Procedural.Prim(PrimitiveType.Capsule, "Cuerpo", body, new Vector3(0f, 1.7f, 0f), new Vector3(0.55f, 1.25f, 0.45f), dark, false);
            Procedural.Box("PiernaI", m_Visual, new Vector3(-0.18f, 0.55f, 0f), new Vector3(0.12f, 1.1f, 0.12f), dark, false);
            Procedural.Box("PiernaD", m_Visual, new Vector3(0.18f, 0.55f, 0f), new Vector3(0.12f, 1.1f, 0.12f), dark, false);
            Procedural.Prim(PrimitiveType.Sphere, "Cabeza", body, new Vector3(0f, 3.1f, 0.25f), new Vector3(0.42f, 0.6f, 0.5f), dark, false);
            // Brazos larguísimos que casi tocan el piso
            m_ArmL = Procedural.Box("BrazoI", body, new Vector3(-0.42f, 1.55f, 0.2f), new Vector3(0.09f, 2.3f, 0.09f), dark, false).transform;
            m_ArmR = Procedural.Box("BrazoD", body, new Vector3(0.42f, 1.55f, 0.2f), new Vector3(0.09f, 2.3f, 0.09f), dark, false).transform;
            var e1 = Procedural.Prim(PrimitiveType.Sphere, "OjoI", body, new Vector3(-0.1f, 3.15f, 0.47f), Vector3.one * 0.07f, Color.white, false, 4f);
            var e2 = Procedural.Prim(PrimitiveType.Sphere, "OjoD", body, new Vector3(0.1f, 3.15f, 0.47f), Vector3.one * 0.07f, Color.white, false, 4f);
            m_Eyes = new[] { e1.GetComponent<Renderer>(), e2.GetComponent<Renderer>() };
            // Los ojos alumbran un poco: es lo primero que ves en la niebla.
            m_EyeLight = new GameObject("LuzOjos").AddComponent<Light>();
            m_EyeLight.transform.SetParent(body, false);
            m_EyeLight.transform.localPosition = new Vector3(0f, 3.15f, 0.7f);
            m_EyeLight.type = LightType.Point;
            m_EyeLight.range = 4f;
            m_EyeLight.intensity = 0.6f;
            m_Growl = Procedural.Source(gameObject, Procedural.Growl(), true, 1f, 22f, 0.8f);
            m_Steps = Procedural.Source(gameObject, Procedural.FootstepClip, false, 1f, 20f, 1f);
        }

        public override void OnNetworkSpawn()
        {
            Instance = this;
            m_Growl.Play();
            m_LastVisualPos = transform.position;
            if (IsServer)
            {
                m_GraceUntil = Time.time + Cfg.creatureGraceSeconds;
                PickWander();
            }
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
        }

        void Update()
        {
            if (!IsSpawned) return;
            UpdateVisual();
            if (!IsServer) return;
            var gs = GameState.Instance;
            if (gs == null || !gs.IsNight) return;
            Think(gs, Time.deltaTime);
        }

        void UpdateVisual()
        {
            var st = CurrentState.Value;
            float t = Time.time;
            m_Visual.localPosition = new Vector3(0f, Mathf.Abs(Mathf.Sin(t * (st == State.Chase ? 9f : 4f))) * 0.12f, 0f);
            var eyeColor = st == State.Chase ? new Color(1f, 0.15f, 0.1f) : new Color(1f, 0.95f, 0.8f);
            float glow = st == State.Chase ? 6f : st == State.Investigate ? 3f : 1.5f;
            foreach (var r in m_Eyes) Procedural.SetEmission(r, eyeColor, glow * (0.8f + 0.2f * Mathf.Sin(t * 13f)));
            m_EyeLight.color = eyeColor;
            m_EyeLight.intensity = st == State.Chase ? 1.4f : 0.5f;
            m_Growl.pitch = st == State.Chase ? 1.3f : st == State.Pound ? 1.1f : 0.8f;
            m_Growl.volume = st == State.Wander ? 0.5f : 1f;

            // Brazos que se balancean y pasos que se oyen de cerca.
            var moved = transform.position - m_LastVisualPos; moved.y = 0f;
            m_LastVisualPos = transform.position;
            float sway = Mathf.Sin(t * (st == State.Chase ? 10f : 3f)) * (st == State.Chase ? 35f : 12f);
            m_ArmL.localRotation = Quaternion.Euler(sway, 0f, 0f);
            m_ArmR.localRotation = Quaternion.Euler(-sway, 0f, 0f);
            m_StepDist += moved.magnitude;
            if (m_StepDist > (st == State.Chase ? 1.6f : 1.1f))
            {
                m_StepDist = 0f;
                m_Steps.pitch = 0.8f + Random.value * 0.25f;
                m_Steps.volume = st == State.Chase ? 1f : 0.7f;
                m_Steps.Play();
            }
        }

        // ================= cerebro (host) =================
        void Think(GameState gs, float dt)
        {
            var cfg = Cfg;
            m_KillCooldown -= dt;

            // 1) Escuchar
            m_Noises.Clear();
            NoiseSystem.Drain(m_Noises);
            if (Time.time < m_GraceUntil) m_Noises.Clear(); // período de gracia: todavía no oye
            float bestPerceived = 0f;
            NoiseEvent best = default;
            foreach (var n in m_Noises)
            {
                float d = Vector3.Distance(Flat(n.position), Flat(transform.position));
                float perceived = n.loudness * Mathf.Clamp01(1f - d / (cfg.hearingRange * Mathf.Max(1f, n.loudness)));
                if (perceived > bestPerceived) { bestPerceived = perceived; best = n; }
            }

            if (bestPerceived >= cfg.hearingThreshold)
            {
                float d = Vector3.Distance(Flat(best.position), Flat(transform.position));
                var src = best.sourceClientId != NoiseSystem.NoSource ? SenalPlayer.Find(best.sourceClientId) : null;
                bool validVictim = src != null && src.Alive.Value && !src.IsOperatorRole;

                // No ubica bien los sonidos: cuanto más lejos, más le erra.
                var guess = Blur(best.position, d);
                if (CurrentState.Value == State.Chase && best.kind != NoiseKind.Siren)
                {
                    if (best.sourceClientId == m_ChaseTarget) { m_LastHeardTime = Time.time; m_LastHeardPos = Blur(best.position, d * 0.3f); }
                    else if (validVictim && d < cfg.chaseStartDistance * 0.5f) StartChase(best.sourceClientId, guess);
                }
                else if (validVictim && d <= cfg.chaseStartDistance && best.kind != NoiseKind.Siren)
                {
                    StartChase(best.sourceClientId, guess);
                }
                else
                {
                    SetInvestigate(guess);
                }
                DebugText = $"oyó {best.kind} vol {best.loudness:0.00} percibido {bestPerceived:0.00} a {d:0}m";
            }

            // 2) Decidir a dónde ir
            float speed = cfg.creatureWanderSpeed;
            switch (CurrentState.Value)
            {
                case State.Chase:
                    {
                        var p = SenalPlayer.Find(m_ChaseTarget);
                        if (p == null || !p.Alive.Value || p.IsOperatorRole) { PickWander(); break; }
                        float d = Vector3.Distance(Flat(p.transform.position), Flat(transform.position));
                        if (Time.time - m_LastHeardTime > cfg.chaseMemorySeconds && d > 3f)
                        {
                            // Lo perdió: va al último lugar donde lo escuchó y se queda olfateando.
                            SetInvestigate(m_LastHeardPos);
                            m_LingerTimer = 4f;
                            break;
                        }
                        // No ve: sólo sabe dónde lo oyó por última vez. Muy de cerca, lo siente.
                        m_Goal = d < 4f ? p.transform.position : m_LastHeardPos;
                        m_HasGoal = true;
                        speed = cfg.creatureChaseSpeed;
                        break;
                    }
                case State.Investigate:
                    speed = cfg.creatureInvestigateSpeed;
                    if (Vector3.Distance(Flat(m_Goal), Flat(transform.position)) < 1.5f)
                    {
                        m_LingerTimer -= dt;
                        speed = 0f;
                        if (m_LingerTimer <= 0f) PickWander();
                    }
                    break;
                case State.Pound:
                    // Move() se queda golpeando mientras la puerta siga cerrada.
                    speed = cfg.creatureInvestigateSpeed;
                    break;
                default:
                    if (!m_HasGoal || Vector3.Distance(Flat(m_Goal), Flat(transform.position)) < 1f) PickWander();
                    break;
            }

            // 3) Moverse por la grilla
            if (m_HasGoal) Move(gs, speed, dt);

            // 4) Atrapar
            if (m_KillCooldown <= 0f)
            {
                foreach (var p in SenalPlayer.All)
                {
                    if (!p.Alive.Value || p.IsOperatorRole) continue;
                    if (Vector3.Distance(Flat(p.transform.position), Flat(transform.position)) < cfg.killDistance)
                    {
                        gs.Kill(p, "fue atrapado por la criatura.");
                        m_KillCooldown = 2.5f;
                        SetInvestigate(transform.position);
                        m_LingerTimer = 2.5f;
                        break;
                    }
                }
            }
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        Vector3 m_LastHeardPos;

        Vector3 Blur(Vector3 pos, float distance)
        {
            float err = Mathf.Min(distance * Cfg.hearingImprecision, 9f);
            float a = (float)m_Rng.NextDouble() * Mathf.PI * 2f;
            float r = (float)m_Rng.NextDouble() * err;
            var p = pos + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            // Que no apunte adentro de una pared
            var c = ZoneLayout.WorldToCell(p);
            return ZoneLayout.Walkable(c.x, c.y, 0) ? p : pos;
        }

        void StartChase(ulong client, Vector3 heardAt)
        {
            m_ChaseTarget = client;
            m_LastHeardPos = heardAt;
            m_LastHeardTime = Time.time;
            CurrentState.Value = State.Chase;
            m_HasGoal = true;
        }

        void SetInvestigate(Vector3 pos)
        {
            m_Goal = pos;
            m_HasGoal = true;
            m_LingerTimer = 3f;
            m_ChaseTarget = NoiseSystem.NoSource;
            CurrentState.Value = State.Investigate;
        }

        void PickWander()
        {
            var here = ZoneLayout.WorldToCell(transform.position);
            var cell = ZoneLayout.RandomWalkableNear(here, 6, m_Rng);
            m_Goal = ZoneLayout.CellCenter(cell);
            m_HasGoal = true;
            m_ChaseTarget = NoiseSystem.NoSource;
            CurrentState.Value = State.Wander;
        }

        void Move(GameState gs, float speed, float dt)
        {
            int doors = gs.DoorsClosed.Value;
            var here = ZoneLayout.WorldToCell(transform.position);
            var goalCell = ZoneLayout.WorldToCell(m_Goal);

            m_RepathTimer -= dt;
            if (goalCell != m_PathGoalCell || doors != m_PathDoorMask || m_RepathTimer <= 0f)
            {
                m_RepathTimer = 0.6f;
                m_PathGoalCell = goalCell;
                m_PathDoorMask = doors;
                // Si las puertas cierran el paso, igual camina hasta la puerta y la golpea.
                if (!ZoneLayout.FindPath(here, goalCell, doors, m_Path))
                    ZoneLayout.FindPath(here, goalCell, 0, m_Path);
                m_PathIndex = m_Path.Count > 1 ? 1 : 0;
            }

            if (speed <= 0f) return;

            Vector3 target;
            if (m_Path.Count == 0 || m_PathIndex >= m_Path.Count || here == goalCell)
            {
                target = m_Goal;
            }
            else
            {
                var next = m_Path[m_PathIndex];
                if (!ZoneLayout.Walkable(next.x, next.y, doors))
                {
                    // Puerta cerrada adelante: golpear.
                    if (CurrentState.Value != State.Pound) CurrentState.Value = State.Pound;
                    m_PoundTimer -= dt;
                    if (m_PoundTimer <= 0f)
                    {
                        m_PoundTimer = 1.4f;
                        var door = ZoneLayout.CellCenter(next) + Vector3.up;
                        gs.PlayBangRpc(door, 1f);
                    }
                    return;
                }
                target = ZoneLayout.CellCenter(next);
                if (Vector3.Distance(Flat(target), Flat(transform.position)) < 0.4f) m_PathIndex++;
            }

            if (CurrentState.Value == State.Pound) CurrentState.Value = m_ChaseTarget != NoiseSystem.NoSource ? State.Chase : State.Investigate;

            var dir = Flat(target) - Flat(transform.position);
            if (dir.sqrMagnitude < 0.0001f) return;
            var step = Vector3.ClampMagnitude(dir, speed * dt);
            transform.position = new Vector3(transform.position.x + step.x, 0f, transform.position.z + step.z);
            var look = Quaternion.LookRotation(dir.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, look, 360f * dt);
        }
    }
}

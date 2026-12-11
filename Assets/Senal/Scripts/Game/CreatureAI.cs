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
        public enum State : byte { Wander, Investigate, Chase, Pound, Ambush, Feint, Search, Retreat, CheckLocker, BunkerRaid }

        // ---- búsqueda sistemática y armarios (host) ----
        struct Step { public Vector3 pos; public int locker; }
        readonly List<Step> m_Queue = new List<Step>();
        int m_CheckLocker = -1;
        float m_CheckTimer, m_BreathCheckTimer, m_FavoriteReadyAt, m_DecoyReadyAt;
        bool m_ResumeSearch, m_CheckUrgent, m_ForceAmbush;
        Vector3 m_PrevHeardPos;
        float m_LastSpeed;
        State m_LoggedState;
        string m_LoggedText = "";
        public int SearchLeft => m_Queue.Count;

        // ---- para el banco de pruebas de la IA (host) ----
        public Vector3 Goal => m_Goal;
        /// <summary>Último lugar donde estimó que fuiste al perderte el rastro.</summary>
        public Vector3 LastPredicted { get; private set; }
        public ulong ChaseTarget => m_ChaseTarget;
        public int CheckingLocker => CurrentState.Value == State.CheckLocker ? m_CheckLocker : -1;
        public void BenchPlace(Vector3 pos)
        {
            transform.position = new Vector3(pos.x, 0f, pos.z);
            m_Path.Clear();
            m_PathGoalCell = new Vector2Int(-99, -99);
            PickWander();
        }
        public void BenchChase(SenalPlayer p) => StartChase(p.Id, p.transform.position, false);
        public void BenchEndGrace() => m_GraceUntil = 0f;
        /// <summary>(Banco) "Te perdí por acá": elige escondites candidatos cerca de ese punto.</summary>
        public void BenchLostNear(Vector3 pos) => StartHideSearch(pos, -1, false);
        public int LastHideCandidates { get; private set; }
        public string DebugMove => $"celda {ZoneLayout.WorldToCell(transform.position)} meta {ZoneLayout.WorldToCell(m_Goal)} camino {m_Path.Count}/{m_PathIndex} estado {CurrentState.Value} vel {m_LastSpeed:0.0}";
        public string SearchInfo { get; private set; } = "";
        bool Knows(CreatureDirector.Skill s) => Director != null && Director.Knows(s);

        void SetHeard(Vector3 pos)
        {
            if (Vector3.Distance(Flat(pos), Flat(m_LastHeardPos)) > 0.5f) m_PrevHeardPos = m_LastHeardPos;
            m_LastHeardPos = pos;
            m_LastHeardTime = Time.time;
        }

        /// <summary>(Host) Un jugador se metió en un armario. Si la criatura lo vio, va a revisarlo.</summary>
        public void OnPlayerHid(SenalPlayer p, int locker)
        {
            Director?.RecordHide(locker);
            if (Time.time < m_GraceUntil || CurrentState.Value == State.Retreat) return;
            var me = Flat(transform.position);
            var front = ZoneLayout.LockerFront(locker);
            float d = Vector3.Distance(me, front);
            var gs = GameState.Instance;
            if (d > Cfg.seeEnterLockerRange || gs == null || !LineOfSight(me, front, gs.DoorsClosed.Value)) return;
            var to = (front - me).normalized;
            bool looking = Vector3.Angle(transform.forward, to) < Cfg.creatureSightAngle * 0.5f;
            // Lo VIO meterse (lo tenía a la vista de verdad): va derecho a ese escondite.
            bool saw = looking && (d < SightRange(p) * 1.2f || (p.FlashlightOn.Value && d < Cfg.creatureFlashlightSightRange));
            if (saw)
            {
                CheckLocker(locker, false, true);
                DebugText = $"vio a {p.DisplayName} meterse en {ZoneLayout.HideName(locker)}";
            }
            else if (IsChasing(p.Id) || d < Cfg.creatureSightRange * 2f)
            {
                // Sólo lo oyó o lo perdió de vista justo ahí: sabe más o menos dónde, no en cuál.
                StartHideSearch(front, locker, true);
                DebugText = $"perdió a {p.DisplayName} cerca de unos escondites";
            }
        }

        /// <summary>
        /// Elige qué escondites revisar cerca de un punto, al azar pero con criterio: los más cercanos,
        /// los del tipo que más usan, el favorito si lo aprendió y (si oyó algo) el de donde vino el ruido.
        /// Nunca mira quién está adentro: puede errarle.
        /// </summary>
        List<int> PickHidingCandidates(Vector3 center, float radius, int max, int heard, float heardBias)
        {
            var idx = new List<int>(); var w = new List<float>();
            int fav = Director != null && Knows(CreatureDirector.Skill.FavoriteLocker) ? Director.FavoriteLocker : -1;
            for (int i = 0; i < ZoneLayout.Lockers.Count; i++)
            {
                float d = Vector3.Distance(ZoneLayout.LockerFront(i), Flat(center));
                if (d > radius) continue;
                float wt = 1f / (1f + d / 8f);
                if (Director != null) wt *= 1f + Director.KindShare(ZoneLayout.LockerKind(i));
                if (i == fav) wt *= 2f;
                if (i == heard) wt *= heardBias;
                idx.Add(i); w.Add(wt);
            }
            var pick = new List<int>();
            while (pick.Count < max && idx.Count > 0)
            {
                float sum = 0f; foreach (var x in w) sum += x;
                float r = (float)m_Rng.NextDouble() * sum;
                int k = 0;
                for (; k < w.Count - 1; k++) { r -= w[k]; if (r <= 0f) break; }
                pick.Add(idx[k]); idx.RemoveAt(k); w.RemoveAt(k);
            }
            return pick;
        }

        /// <summary>Sabe que alguien se escondió por acá: revisa algunos escondites (no todos) y una vuelta.</summary>
        void StartHideSearch(Vector3 center, int heard, bool urgent)
        {
            var cfg = Cfg;
            int n = cfg.searchHidingChecks + (Knows(CreatureDirector.Skill.LockerSearch) ? 1 : 0);
            var cands = PickHidingCandidates(center, ZoneLayout.Scaled(cfg.hideSearchRadius), n, heard, cfg.heardHideBias);
            m_Queue.Clear();
            foreach (var l in cands) m_Queue.Add(new Step { pos = ZoneLayout.LockerFront(l), locker = l });
            m_Queue.Add(new Step { pos = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(center), 2, m_Rng)), locker = -1 });
            m_ChaseTarget = NoiseSystem.NoSource;
            if (cands.Count > 0) { var first = m_Queue[0]; m_Queue.RemoveAt(0); CheckLocker(first.locker, true, urgent); }
            else NextSearchPoint();
            SearchInfo = $"duda entre {cands.Count} escondites";
            LastHideCandidates = cands.Count;
            CreatureLog.Event($"CRIATURA duda entre escondites: {string.Join(", ", cands.ConvertAll(ZoneLayout.HideName))}");
        }

        float SightRange(SenalPlayer p) => Cfg.creatureSightRange * (Knows(CreatureDirector.Skill.DarkSight) && !p.FlashlightOn.Value ? Cfg.darkSightMultiplier : 1f);

        public void CheckLocker(int i, bool resumeSearch, bool urgent)
        {
            m_CheckLocker = i;
            m_CheckTimer = -1f;
            m_ResumeSearch = resumeSearch;
            m_CheckUrgent = urgent;
            m_ChaseTarget = NoiseSystem.NoSource;
            m_Goal = ZoneLayout.LockerFront(i);
            m_HasGoal = true;
            CurrentState.Value = State.CheckLocker;
            SearchInfo = $"revisando {ZoneLayout.HideName(i)}";
        }

        /// <summary>Busca de forma ordenada: puntos repartidos en la zona (y armarios si ya aprendió), del más cercano al más lejano.</summary>
        void BuildSearch(Vector3 center, float radius, int points, bool lockers, Vector3? first)
        {
            m_Queue.Clear();
            if (first.HasValue) m_Queue.Add(new Step { pos = first.Value, locker = -1 });
            var cand = new List<Vector3>();
            int r = Mathf.Max(1, Mathf.RoundToInt(radius / ZoneLayout.CellSize));
            var cc = ZoneLayout.WorldToCell(center);
            for (int i = 0; i < points * 4; i++) cand.Add(ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(cc, r, m_Rng)));
            // Puntos lo más separados posible entre sí: revisa la zona entera, no el mismo rincón.
            var chosen = new List<Vector3> { ZoneLayout.CellCenter(ZoneLayout.Walkable(cc.x, cc.y, 0) ? cc : ZoneLayout.RandomWalkableNear(cc, r, m_Rng)) };
            while (chosen.Count < points && cand.Count > 0)
            {
                int bi = 0; float bd = -1f;
                for (int i = 0; i < cand.Count; i++)
                {
                    float md = float.MaxValue;
                    foreach (var c in chosen) md = Mathf.Min(md, Vector3.Distance(c, cand[i]));
                    if (md > bd) { bd = md; bi = i; }
                }
                chosen.Add(cand[bi]);
                cand.RemoveAt(bi);
            }
            var rest = new List<Step>();
            foreach (var c in chosen) rest.Add(new Step { pos = c, locker = -1 });
            if (lockers)
                foreach (var i in PickHidingCandidates(center, radius + 4f, Cfg.searchHidingChecks, -1, 1f))
                    rest.Add(new Step { pos = ZoneLayout.LockerFront(i), locker = i });
            // Orden: siempre el más cercano al anterior.
            var at = first ?? Flat(transform.position);
            while (rest.Count > 0)
            {
                int bi = 0; float bd = float.MaxValue;
                for (int i = 0; i < rest.Count; i++) { float d = Vector3.Distance(at, rest[i].pos); if (d < bd) { bd = d; bi = i; } }
                m_Queue.Add(rest[bi]);
                at = rest[bi].pos;
                rest.RemoveAt(bi);
            }
        }

        /// <summary>Perdió el rastro: estima hacia dónde ibas y revisa esa zona.</summary>
        void StartSmartSearch(SenalPlayer target)
        {
            var cfg = Cfg;
            var dir = Flat(m_LastHeardPos) - Flat(m_PrevHeardPos);
            var predicted = Flat(m_LastHeardPos);
            if (dir.sqrMagnitude > 0.25f)
            {
                dir.Normalize();
                for (float t = 1f; t <= cfg.searchPredictDistance; t += 1f)
                {
                    var p = Flat(m_LastHeardPos) + dir * t;
                    var c = ZoneLayout.WorldToCell(p);
                    if (!ZoneLayout.Walkable(c.x, c.y, 0)) break;
                    predicted = p;
                }
            }
            LastPredicted = predicted;
            bool dark = target != null && !target.FlashlightOn.Value;
            Director?.RecordEscape(m_LastHeardPos, dark);

            // Ya aprendió que se esconden: espera afuera del armario en vez de irse.
            if (Knows(CreatureDirector.Skill.WaitOutside) && m_Rng.NextDouble() < 0.6)
            {
                // Apuesta a un escondite cercano (no sabe si acertó) y espera afuera.
                var guessL = PickHidingCandidates(m_LastHeardPos, ZoneLayout.Scaled(Cfg.hideSearchRadius), 1, -1, 1f);
                int l = guessL.Count > 0 ? guessL[0] : -1;
                var front = l >= 0 ? ZoneLayout.LockerFront(l) : Vector3.zero;
                if (l >= 0)
                {
                    var away = Flat(transform.position) - front;
                    var spot = front + (away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward) * 4f;
                    var sc = ZoneLayout.WorldToCell(spot);
                    if (!ZoneLayout.Walkable(sc.x, sc.y, 0)) spot = front;
                    SetInvestigate(spot);
                    m_ForceAmbush = true;
                    SearchInfo = $"apuesta a {ZoneLayout.HideName(l)} y espera afuera";
                    DebugText = "perdió el rastro: espera afuera";
                    return;
                }
            }

            BuildSearch(predicted, cfg.searchRadius, cfg.searchPoints, Knows(CreatureDirector.Skill.LockerSearch), Flat(m_LastHeardPos));
            m_ChaseTarget = NoiseSystem.NoSource;
            CurrentState.Value = State.Search;
            NextSearchPoint();
            SearchInfo = $"rastro perdido: revisa {m_Queue.Count + 1} puntos hacia {ZoneLayout.WorldToCell(predicted)}";
            DebugText = "perdió el rastro";
        }

        /// <summary>(Host) El Director que le pasa pistas y maneja el ritmo.</summary>
        public CreatureDirector Director { get; private set; }
        float m_RetreatUntil, m_SightTimer;
        bool m_SearchAfterInvestigate;

        public bool IsChasing(ulong client) => (CurrentState.Value == State.Chase || CurrentState.Value == State.Feint) && m_ChaseTarget == client;
        /// <summary>Anda sin rumbo: acepta una pista del Director.</summary>
        public bool WantsHint => CurrentState.Value == State.Wander;

        public void DirectorHint(Vector3 center, float radius)
        {
            StartSearch(center, radius, Cfg.searchPoints);
            DebugText = "recibió una pista del Director";
        }

        public void DirectorRetreat(Vector3 far, float seconds)
        {
            m_RetreatUntil = Time.time + seconds;
            m_RetreatStart = Time.time;
            m_RetreatGoal = far;
            m_ReengagedAt = -1f;
            m_ChaseTarget = NoiseSystem.NoSource;
            m_Goal = far;
            m_HasGoal = true;
            CurrentState.Value = State.Retreat;
            DebugText = "el Director la aleja";
        }

        void StartSearch(Vector3 center, float radius, int points)
        {
            BuildSearch(center, radius, points, Knows(CreatureDirector.Skill.LockerSearch), null);
            m_ChaseTarget = NoiseSystem.NoSource;
            CurrentState.Value = State.Search;
            SearchInfo = $"pista: revisa {m_Queue.Count} puntos";
            NextSearchPoint();
        }

        void NextSearchPoint()
        {
            if (m_Queue.Count == 0) { PickWander(); return; }
            var step = m_Queue[0];
            m_Queue.RemoveAt(0);
            if (step.locker >= 0) { CheckLocker(step.locker, true, false); return; }
            CurrentState.Value = State.Search;
            m_Goal = step.pos;
            m_HasGoal = true;
            m_LingerTimer = 1f + (float)m_Rng.NextDouble() * 1.5f;
        }

        /// <summary>Ve sólo de cerca, o más lejos si le apuntás con la linterna. No ve a través de paredes ni contenedores.</summary>
        SenalPlayer Spot(GameState gs)
        {
            var cfg = Cfg;
            var me = Flat(transform.position);
            SenalPlayer best = null;
            float bestD = float.MaxValue;
            foreach (var p in SenalPlayer.All)
            {
                if (!p.Alive.Value || p.IsOperatorRole || p.HiddenIn.Value >= 0) continue;
                var to = Flat(p.transform.position) - me;
                float d = to.magnitude;
                bool inRange = d < SightRange(p);
                if (!inRange && p.FlashlightOn.Value && d < cfg.creatureFlashlightSightRange && d > 0.01f)
                    inRange = Vector3.Angle(transform.forward, to / d) < cfg.creatureSightAngle * 0.5f;
                if (!inRange || d >= bestD || !LineOfSight(me, Flat(p.transform.position), gs.DoorsClosed.Value)) continue;
                best = p; bestD = d;
            }
            return best;
        }

        internal static bool LineOfSight(Vector3 a, Vector3 b, int doors)
        {
            float len = Vector3.Distance(a, b);
            for (float t = 0.5f; t < len; t += 0.5f)
            {
                var c = ZoneLayout.WorldToCell(Vector3.Lerp(a, b, t / len));
                if (!ZoneLayout.Walkable(c.x, c.y, doors)) return false;
            }
            return true;
        }

        public static CreatureAI Instance { get; private set; }
        public NetworkVariable<State> CurrentState = new NetworkVariable<State>(State.Wander);
        /// <summary>Desapareció del radar y de las cámaras.</summary>
        public NetworkVariable<bool> Cloaked = new NetworkVariable<bool>(false);

        // ---- sorpresas (host) ----
        float m_TrickReadyAt, m_AmbushUntil, m_FeintTimer, m_BurstUntil, m_CloakUntil;
        int m_FeintPhase, m_LastSirenSeen = -1;
        float m_SirenUses;
        bool m_IgnoreThisSiren, m_Arrived;
        Vector3 m_OtherNoisePos;
        float m_OtherNoiseTime = -99f;
        bool TrickReady => Time.time >= m_TrickReadyAt;
        void UsedTrick() => m_TrickReadyAt = Time.time + Cfg.trickCooldown;
        bool Roll(float chance) => m_Rng.NextDouble() < chance;

        // ---- host ----
        readonly List<NoiseEvent> m_Noises = new List<NoiseEvent>();
        readonly List<Vector2Int> m_Path = new List<Vector2Int>();
        int m_PathIndex;
        Vector3 m_Goal;
        Vector2Int m_PathGoalCell = new Vector2Int(-99, -99);
        int m_PathDoorMask = -1;
        float m_RepathTimer, m_LingerTimer, m_PoundTimer, m_LastHeardTime, m_KillCooldown, m_PoundFor, m_AvoidDoorsUntil;
        float m_RetreatStart, m_ReengagedAt = -1f;
        Vector3 m_RetreatGoal;
        ulong m_ChaseTarget = NoiseSystem.NoSource;
        bool m_HasGoal;
        System.Random m_Rng = SenalRandom.Make();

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
                var gsn = GameState.Instance;
                Director = CreatureDirector.ForNight(m_Rng, gsn != null ? gsn.CampaignNight.Value : 0);
                m_GraceUntil = Time.time + Cfg.creatureGraceSeconds;
                m_NextRaidAt = m_GraceUntil + Cfg.raidMinNightSeconds;
                PickWander();
            }
        }

        public override void OnNetworkDespawn()
        {
            if (Instance == this) Instance = null;
            Director?.Dispose();
            Director = null;
        }

        void Update()
        {
            if (!IsSpawned) return;
            UpdateVisual();
            if (!IsServer) return;
            var gs = GameState.Instance;
            if (gs == null || !gs.IsNight) return;
            Think(gs, Time.deltaTime);
            if (CurrentState.Value != m_LoggedState || (DebugText != m_LoggedText && !DebugText.StartsWith("oyó ")))
            {
                CreatureLog.Event($"CRIATURA {m_LoggedState} -> {CurrentState.Value}: {DebugText}{(SearchInfo.Length > 0 ? " (" + SearchInfo + ")" : "")}");
                m_LoggedState = CurrentState.Value;
                m_LoggedText = DebugText;
            }
            CreatureLog.Tick(this);
        }

        void UpdateVisual()
        {
            var st = CurrentState.Value;
            float t = Time.time;
            m_Visual.localPosition = new Vector3(0f, Mathf.Abs(Mathf.Sin(t * (st == State.Chase ? 9f : 4f))) * 0.12f, 0f);
            bool hunting = st == State.Chase || (st == State.Feint);
            var eyeColor = hunting ? new Color(1f, 0.15f, 0.1f) : new Color(1f, 0.95f, 0.8f);
            float glow = hunting ? 6f : st == State.Investigate || st == State.Search || st == State.CheckLocker ? 3f : st == State.Ambush ? 0.15f : 1.5f;
            foreach (var r in m_Eyes) Procedural.SetEmission(r, eyeColor, glow * (0.8f + 0.2f * Mathf.Sin(t * 13f)));
            m_EyeLight.color = eyeColor;
            m_EyeLight.intensity = hunting ? 1.4f : st == State.Ambush ? 0f : 0.5f;
            m_Growl.pitch = hunting ? 1.3f : st == State.Pound ? 1.1f : 0.8f;
            // En la emboscada no respira: el silencio es la pista.
            m_Growl.volume = Mathf.MoveTowards(m_Growl.volume, st == State.Ambush ? 0f : st == State.Wander ? 0.5f : 1f, Time.deltaTime * 2f);

            int layer = Cloaked.Value ? Procedural.LayerHiddenFromCams : 0;
            if (m_Visual.gameObject.layer != layer)
                foreach (var tr in m_Visual.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = layer;

            // Brazos que se balancean y pasos que se oyen de cerca.
            var moved = transform.position - m_LastVisualPos; moved.y = 0f;
            m_LastVisualPos = transform.position;
            float sway = st == State.Ambush ? 0f : Mathf.Sin(t * (hunting ? 10f : 3f)) * (hunting ? 35f : 12f);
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
            bool grace = Time.time < m_GraceUntil;
            Director?.Tick(this, grace, dt);
            if (RaidThink(gs, dt, grace)) return;
            // Si en pleno respiro se dio vuelta porque la tocaron, lo corre un momento y vuelve a irse.
            if (m_ReengagedAt > 0f && Time.time - m_ReengagedAt > cfg.relaxChaseMaxSeconds)
            {
                m_ReengagedAt = -1f;
                if (Director != null && Director.Relaxing && CurrentState.Value == State.Chase)
                {
                    float left = Mathf.Max(5f, m_RetreatUntil - Time.time);
                    DirectorRetreat(m_RetreatGoal, left);
                    DebugText = "vuelve a alejarse (es su respiro)";
                }
            }
            bool retreating = CurrentState.Value == State.Retreat;

            // Vista corta: si te ve, te persigue; si ya te perseguía, sabe exactamente dónde estás.
            m_SightTimer -= dt;
            if (!grace && !retreating && m_SightTimer <= 0f)
            {
                m_SightTimer = 0.2f;
                var seen = Spot(gs);
                if (seen != null)
                {
                    var st0 = CurrentState.Value;
                    if (st0 == State.Chase && seen.Id == m_ChaseTarget) SetHeard(seen.transform.position);
                    else if (st0 != State.Chase && st0 != State.Feint)
                    {
                        StartChase(seen.Id, seen.transform.position, false);
                        DebugText = $"vio a {seen.DisplayName}";
                    }
                }
            }

            // Sirena: cada vez que la usan se acostumbra un poco más.
            // (y si dejan de usarla un buen rato, se le va olvidando)
            m_SirenUses = Mathf.Max(0f, m_SirenUses - dt / Mathf.Max(1f, cfg.sirenForgetSeconds));
            if (gs.ActiveSiren.Value >= 0 && m_LastSirenSeen < 0)
            {
                m_SirenUses += 1f;
                m_IgnoreThisSiren = Roll(Mathf.Min(cfg.sirenMaxIgnoreChance, (m_SirenUses - 1) * cfg.sirenHabituation))
                    || (Knows(CreatureDirector.Skill.IgnoreDecoys) && Roll(cfg.learnedDecoyIgnoreChance));
            }
            m_LastSirenSeen = gs.ActiveSiren.Value;

            // Desaparece del radar y las cámaras un rato.
            if (Cloaked.Value && Time.time > m_CloakUntil) Cloaked.Value = false;
            else if (!Cloaked.Value && Time.time > m_GraceUntil && TrickReady && Roll(cfg.cloakChancePerMinute / 60f * dt))
            {
                Cloaked.Value = true;
                m_CloakUntil = Time.time + cfg.cloakSeconds;
                UsedTrick();
            }

            // Respiración adentro de un armario: si está cerca y no la aguantás, te oye.
            m_BreathCheckTimer -= dt;
            if (!grace && !retreating && m_BreathCheckTimer <= 0f)
            {
                m_BreathCheckTimer = 0.5f;
                foreach (var p in SenalPlayer.All)
                {
                    int l = p.HiddenIn.Value;
                    if (!p.Alive.Value || l < 0 || p.HoldingBreath.Value) continue;
                    if (CurrentState.Value == State.CheckLocker && m_CheckLocker == l) continue;
                    if (p.Crawling.Value) continue;
                    float hear = cfg.lockerHearRange * (ZoneLayout.LockerKind(l) == ZoneLayout.HideKind.Table ? 1.3f : 1f);
                    if (Vector3.Distance(ZoneLayout.LockerFront(l), Flat(transform.position)) < hear)
                    {
                        CheckLocker(l, m_Queue.Count > 0, true);
                        DebugText = $"oyó respirar en {ZoneLayout.HideName(l)}";
                        break;
                    }
                }
            }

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
                // Una máquina andando cerca tapa voces y pasos.
                if (n.kind != NoiseKind.Siren && n.kind != NoiseKind.Bang) perceived *= gs.MachineMask(n.position);
                if (perceived > bestPerceived) { bestPerceived = perceived; best = n; }
            }

            if (bestPerceived >= cfg.hearingThreshold)
            {
                float d = Vector3.Distance(Flat(best.position), Flat(transform.position));
                var src = best.sourceClientId != NoiseSystem.NoSource ? SenalPlayer.Find(best.sourceClientId) : null;
                bool validVictim = src != null && src.Alive.Value && !src.IsOperatorRole;

                // No ubica bien los sonidos: cuanto más lejos, más le erra.
                var guess = Blur(best.position, d);
                var st = CurrentState.Value;
                if (best.sourceClientId != m_ChaseTarget) { m_OtherNoisePos = guess; m_OtherNoiseTime = Time.time; }
                bool decoy = best.kind == NoiseKind.Siren || (best.kind == NoiseKind.Bang && best.sourceClientId == NoiseSystem.NoSource);
                var prevSt = CurrentState.Value;
                if (validVictim && src.HiddenIn.Value >= 0 && !retreating)
                {
                    // Ruido adentro de un armario: va a revisarlo.
                    int l = src.HiddenIn.Value;
                    bool alreadyOnIt = (prevSt == State.CheckLocker && m_CheckLocker == l) || m_Queue.Exists(s => s.locker == l);
                    if (!alreadyOnIt)
                    {
                        // Un jadeo bien cerca se ubica; cualquier otro ruido sólo dice "por acá".
                        if (best.kind == NoiseKind.Voice && d < cfg.lockerHearRange * 2f) { CheckLocker(l, m_Queue.Count > 0, true); DebugText = $"oyó jadear en {ZoneLayout.HideName(l)}"; }
                        else if (d < 12f && !src.Crawling.Value) { StartHideSearch(guess, l, true); DebugText = "oyó algo entre los escondites"; }
                        else if (prevSt != State.Chase) SetInvestigate(guess);
                    }
                }
                else if (decoy && best.kind == NoiseKind.Bang && Knows(CreatureDirector.Skill.IgnoreDecoys) && Time.time > m_DecoyReadyAt && Roll(cfg.learnedDecoyIgnoreChance))
                {
                    // Ya aprendió: un golpe sin nadie cerca es un señuelo.
                    m_DecoyReadyAt = Time.time + 6f;
                }
                else if (prevSt == State.CheckLocker && m_CheckUrgent)
                {
                    // Va decidida a un armario: no se distrae.
                }
                else if (retreating)
                {
                    // En el respiro sólo reacciona si alguien le hace ruido encima.
                    // (los primeros segundos ni eso: se está yendo y no se da vuelta por cualquier paso)
                    if (validVictim && d < cfg.relaxReengageDistance && Time.time > m_RetreatStart + 3f && best.kind != NoiseKind.Siren)
                    {
                        StartChase(best.sourceClientId, best.position, false);
                        m_ReengagedAt = Time.time;
                    }
                }
                else if (best.kind == NoiseKind.Siren && m_IgnoreThisSiren)
                {
                    // Ya se acostumbró a la sirena: sigue en lo suyo.
                }
                else if (st == State.Feint)
                {
                    // En pleno amago no se distrae.
                }
                else if (st == State.Ambush)
                {
                    // Quieta: sólo salta si alguien hace ruido cerca.
                    if (validVictim && d <= cfg.ambushPounceDistance && best.kind != NoiseKind.Siren)
                    {
                        StartChase(best.sourceClientId, best.position, false);
                        m_BurstUntil = Time.time + 1.8f;
                    }
                }
                else if (st == State.Chase && best.kind != NoiseKind.Siren)
                {
                    if (best.sourceClientId == m_ChaseTarget) SetHeard(Blur(best.position, d * 0.3f));
                    else if (validVictim && d < cfg.chaseStartDistance * 0.5f) StartChase(best.sourceClientId, guess, false);
                }
                else if (validVictim && d <= cfg.chaseStartDistance && best.kind != NoiseKind.Siren)
                {
                    StartChase(best.sourceClientId, guess, true);
                }
                else
                {
                    if (decoy && (prevSt == State.Chase || prevSt == State.Search || prevSt == State.CheckLocker)) Director?.RecordDecoy();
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
                        if (Time.time - m_LastHeardTime > cfg.chaseMemorySeconds && (d > 3f || p.HiddenIn.Value >= 0))
                        {
                            // Lo perdió: va al último lugar donde lo escuchó y se queda olfateando.
                            StartSmartSearch(p);
                            break;
                        }
                        // El Director no quiere que sufra siempre el mismo: si este ya se llevó mucha presión, lo suelta.
                        float over = Director != null ? Mathf.Max(0f, Director.PressureShare(p.Id) - cfg.pressureRebalanceShare * 0.7f) : 0f;
                        if (over > 0f && d > 6f && Roll(over * cfg.pressureAbandonPerSecond * dt))
                        {
                            PickWander();
                            Director.RequestRebalance();
                            DebugText = $"el Director le hace soltar a {p.DisplayName} (ya sufrió mucho)";
                            break;
                        }
                        // A veces se aburre y se va: hacia otro ruido o a cualquier lado.
                        if (TrickReady && d > 5f && Roll(cfg.abandonChasePerSecond * dt))
                        {
                            UsedTrick();
                            if (Time.time - m_OtherNoiseTime < 10f) SetInvestigate(m_OtherNoisePos);
                            else { PickWander(); m_Goal = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(transform.position), 10, m_Rng)); }
                            DebugText = "abandonó la persecución";
                            break;
                        }
                        // No ve: sólo sabe dónde lo oyó por última vez. Muy de cerca, lo siente.
                        m_Goal = d < 4f && p.HiddenIn.Value < 0 ? p.transform.position : m_LastHeardPos;
                        if (d < 4f && p.HiddenIn.Value < 0) SetHeard(p.transform.position);
                        m_HasGoal = true;
                        speed = cfg.creatureChaseSpeed * (Time.time < m_BurstUntil ? 1.35f : 1f);
                        break;
                    }
                case State.Feint:
                    {
                        // Fase 0: corre fuerte hacia vos. Fase 1: frena en seco. Después se va.
                        m_FeintTimer -= dt;
                        var p = SenalPlayer.Find(m_ChaseTarget);
                        if (m_FeintPhase == 0)
                        {
                            if (p != null) m_Goal = p.transform.position;
                            speed = cfg.creatureChaseSpeed * 1.3f;
                            if (m_FeintTimer <= 0f || (p != null && Vector3.Distance(Flat(p.transform.position), Flat(transform.position)) < 4.5f))
                            {
                                m_FeintPhase = 1;
                                m_FeintTimer = 1.2f + (float)m_Rng.NextDouble() * 1.5f;
                            }
                        }
                        else
                        {
                            speed = 0f;
                            if (m_FeintTimer <= 0f)
                            {
                                PickWander();
                                m_Goal = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(transform.position), ZoneLayout.ScaledCells(8), m_Rng));
                            }
                        }
                        break;
                    }
                case State.Ambush:
                    speed = 0f;
                    if (Time.time > m_AmbushUntil) PickWander();
                    break;
                case State.Investigate:
                    speed = cfg.creatureInvestigateSpeed;
                    if (Vector3.Distance(Flat(m_Goal), Flat(transform.position)) < 1.5f)
                    {
                        if (!m_Arrived && m_ForceAmbush)
                        {
                            m_Arrived = true;
                            m_ForceAmbush = false;
                            m_AmbushUntil = Time.time + cfg.waitOutsideSeconds;
                            CurrentState.Value = State.Ambush;
                            break;
                        }
                        if (!m_Arrived)
                        {
                            m_Arrived = true;
                            // Emboscada: en vez de olfatear y seguir, se queda quieta y callada en la niebla.
                            if (TrickReady && Roll(cfg.ambushChance))
                            {
                                UsedTrick();
                                m_AmbushUntil = Time.time + Mathf.Lerp(cfg.ambushMinSeconds, cfg.ambushMaxSeconds, (float)m_Rng.NextDouble());
                                CurrentState.Value = State.Ambush;
                                DebugText = "emboscada";
                                break;
                            }
                        }
                        m_LingerTimer -= dt;
                        speed = 0f;
                        if (m_LingerTimer <= 0f)
                        {
                            if (m_SearchAfterInvestigate) StartSearch(m_Goal, 9f, 2);
                            else PickWander();
                        }
                    }
                    break;
                case State.Search:
                    speed = cfg.creatureInvestigateSpeed * 0.85f;
                    if (Vector3.Distance(Flat(m_Goal), Flat(transform.position)) < 1.5f)
                    {
                        speed = 0f;
                        m_LingerTimer -= dt;
                        if (m_LingerTimer <= 0f) NextSearchPoint();
                    }
                    break;
                case State.CheckLocker:
                    {
                        speed = m_CheckUrgent ? cfg.creatureChaseSpeed : cfg.creatureInvestigateSpeed;
                        var front = ZoneLayout.LockerFront(m_CheckLocker);
                        if (Vector3.Distance(front, Flat(transform.position)) < 1.3f)
                        {
                            speed = 0f;
                            var look = ZoneLayout.LockerPos(m_CheckLocker) - transform.position; look.y = 0f;
                            if (look.sqrMagnitude > 0.01f) transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(look), 300f * dt);
                            if (m_CheckTimer < 0f)
                            {
                                var hk = ZoneLayout.LockerKind(m_CheckLocker);
                                m_CheckTimer = cfg.lockerCheckSeconds * (hk == ZoneLayout.HideKind.Table ? 0.7f : 1f);
                                gs.PlayLockerRpc(m_CheckLocker);
                            }
                            m_CheckTimer -= dt;
                            if (m_CheckTimer <= 0f)
                            {
                                var occ = gs.LockerOccupant(m_CheckLocker);
                                if (occ != null && occ.Crawling.Value) occ = null; // se le escapó gateando
                                if (occ != null)
                                {
                                    gs.Kill(occ, $"fue sacado de {ZoneLayout.HideName(m_CheckLocker)} por la criatura.");
                                    m_KillCooldown = 2.5f;
                                    m_Queue.Clear();
                                    SetInvestigate(transform.position);
                                    m_LingerTimer = 3f;
                                    DebugText = "sacó a alguien del armario";
                                }
                                else if (m_ResumeSearch && m_Queue.Count > 0) NextSearchPoint();
                                else PickWander();
                            }
                        }
                        break;
                    }
                case State.Retreat:
                    speed = cfg.creatureInvestigateSpeed;
                    if (Time.time > m_RetreatUntil) PickWander();
                    else if (Vector3.Distance(Flat(m_Goal), Flat(transform.position)) < 1.5f)
                    {
                        // Llegó lejos: da vueltas despacio por ahí hasta que termine el respiro.
                        m_Goal = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(m_Goal), 3, m_Rng));
                        speed = cfg.creatureWanderSpeed;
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
            m_LastSpeed = speed;
            if (m_HasGoal) Move(gs, speed, dt);

            // 4) Atrapar
            if (m_KillCooldown <= 0f)
            {
                foreach (var p in SenalPlayer.All)
                {
                    if (!p.Alive.Value || p.IsOperatorRole || p.HiddenIn.Value >= 0) continue;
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

        void StartChase(ulong client, Vector3 heardAt, bool mayFeint)
        {
            m_ChaseTarget = client;
            m_PrevHeardPos = heardAt;
            m_LastHeardPos = heardAt;
            m_LastHeardTime = Time.time;
            if (mayFeint && TrickReady && Roll(Cfg.feintChance))
            {
                UsedTrick();
                m_FeintPhase = 0;
                m_FeintTimer = 2.2f;
                m_Goal = heardAt;
                m_HasGoal = true;
                CurrentState.Value = State.Feint;
                DebugText = "amago";
                return;
            }
            CurrentState.Value = State.Chase;
            m_HasGoal = true;
            m_Queue.Clear();
            SearchInfo = "";
        }

        // ================= ataque al búnker (host) =================
        enum Raid { None, GoingToBunker, Approach, Scratch, Inside }
        Raid m_Raid;
        int m_RaidSide;
        float m_NextRaidAt, m_RaidCheck, m_RaidStarted, m_RaidTimer, m_RaidStep, m_RaidHold, m_RaidQuiet, m_RaidSwitchAt;
        /// <summary>(Banco) Cuántos ataques empezó, cuántos frenaron, cuántos mataron y cuántos atrajo el campo.</summary>
        public int Raids, RaidsRepelled, RaidKills, RaidLures;
        public bool RaidActive => m_Raid != Raid.None;
        public bool RaidAtHatch => m_Raid == Raid.Scratch;
        /// <summary>(Banco) De qué lado está rascando, para el Operador simulado (que "escucha" con error).</summary>
        public int RaidSide => m_Raid == Raid.Scratch || m_Raid == Raid.Approach ? m_RaidSide : -1;
        public void BenchRaidNow() { m_NextRaidAt = 0f; StartRaid("banco de pruebas"); }

        static Vector3 SCell => ZoneLayout.CellCenter(ZoneLayout.Find('S'));

        void Warp(Vector3 pos)
        {
            pos.y = 0f;
            transform.position = pos;
            var nt = GetComponent<Unity.Netcode.Components.NetworkTransform>();
            if (nt != null && IsSpawned) nt.Teleport(pos, transform.rotation, transform.localScale);
            m_Path.Clear();
            m_PathGoalCell = new Vector2Int(-99, -99);
        }

        /// <summary>Devuelve true si el ataque al búnker se ocupa de este cuadro (el resto de la IA no corre).</summary>
        bool RaidThink(GameState gs, float dt, bool grace)
        {
            var cfg = Cfg;
            if (m_Raid == Raid.None)
            {
                m_RaidCheck -= dt;
                if (m_RaidCheck > 0f) return false;
                m_RaidCheck = 1f;
                if (!cfg.bunkerRaidsEnabled || grace || !gs.NeedsOperator.Value || Time.time < m_NextRaidAt) return false;
                if (!Campaign.Get(gs.CampaignNight.Value).Raids) return false;
                var op = SenalPlayer.Find(gs.OperatorId.Value);
                if (op == null || !op.Alive.Value || Vector3.Distance(op.transform.position, ZoneLayout.BunkerOrigin) > 15f) return false;
                var st = CurrentState.Value;
                if (st == State.Chase || st == State.CheckLocker || st == State.Pound) return false;
                bool noisy = gs.OperatorNoise >= cfg.raidOperatorNoiseThreshold;
                bool calm = Director == null || Director.BoredFor >= cfg.raidCalmSeconds;
                float inten = Director != null ? Director.Intensity : 1f;
                if (noisy || (calm && Roll(cfg.raidCalmChancePerSecond * inten))) StartRaid(noisy ? "el Operador hizo mucho ruido" : "el campo está tranquilo");
                return false;
            }
            if (m_Raid == Raid.GoingToBunker)
            {
                // Camina hasta la salida del búnker; si algo la distrae en el camino, se olvida.
                bool still = CurrentState.Value == State.Investigate && Vector3.Distance(Flat(m_Goal), Flat(SCell)) < 1f;
                if (!still)
                {
                    m_Raid = Raid.None;
                    m_NextRaidAt = Time.time + 40f;
                    CreatureLog.Event("BUNKER la criatura se distrajo camino al búnker");
                    return false;
                }
                if (Vector3.Distance(Flat(transform.position), Flat(SCell)) < 2.5f || Time.time - m_RaidStarted > 50f) BeginRaid(gs);
                return false;
            }

            var opr = SenalPlayer.Find(gs.OperatorId.Value);
            if (opr == null || !opr.Alive.Value) { EndRaid(gs, "no quedó nadie en el búnker", null); return true; }

            // Un ruido fuerte en el campo la hace volver.
            m_Noises.Clear();
            NoiseSystem.Drain(m_Noises);
            foreach (var n in m_Noises)
            {
                if (!ZoneLayout.InZone(n.position) || n.kind == NoiseKind.Siren || n.kind == NoiseKind.RadioSpeaker || n.kind == NoiseKind.Test) continue;
                var src = n.sourceClientId != NoiseSystem.NoSource ? SenalPlayer.Find(n.sourceClientId) : null;
                bool field = src != null ? src.Alive.Value && !src.IsOperatorRole && n.loudness >= cfg.raidLureLoudness
                                         : n.kind == NoiseKind.Bang && n.loudness >= Mathf.Max(cfg.raidLureLoudness, 0.8f);
                if (!field) continue;
                RaidLures++;
                EndRaid(gs, "un ruido en el campo la hizo volver", n.position);
                return true;
            }

            var hatch = GameState.HatchPos(m_RaidSide);
            switch (m_Raid)
            {
                case Raid.Approach:
                    {
                        m_RaidTimer -= dt;
                        m_RaidStep -= dt;
                        float k = 1f - Mathf.Clamp01(m_RaidTimer / cfg.raidApproachSeconds);
                        var far = hatch + new Vector3(m_RaidSide == 0 ? -7f : 7f, 0f, -12f);
                        var near = hatch + new Vector3(0f, 0f, -1.3f);
                        if (m_RaidStep <= 0f)
                        {
                            m_RaidStep = 0.6f;
                            gs.PlayRaidSoundRpc(0, Vector3.Lerp(far, near, k) + Vector3.up * 0.3f, 0.6f + 0.4f * k);
                        }
                        if (m_RaidTimer <= 0f)
                        {
                            m_Raid = Raid.Scratch;
                            m_RaidTimer = cfg.raidScratchSeconds;
                            m_RaidHold = 0f; m_RaidQuiet = 0f; m_RaidStep = 0f;
                            m_RaidSwitchAt = Roll(cfg.raidSwitchChance) ? Time.time + 4f + (float)m_Rng.NextDouble() * 3f : -1f;
                            gs.RaidAlert.Value = true;
                            DebugText = $"rasca la compuerta {GameState.HatchName(m_RaidSide)}";
                        }
                        break;
                    }
                case Raid.Scratch:
                    {
                        m_RaidTimer -= dt;
                        m_RaidStep -= dt;
                        if (m_RaidStep <= 0f)
                        {
                            m_RaidStep = 0.75f;
                            bool hit = Roll(0.2f);
                            gs.PlayRaidSoundRpc(hit ? (byte)2 : (byte)1, hatch + new Vector3(0f, 1f, -0.4f), hit ? 0.9f : 1f);
                        }
                        m_RaidHold = gs.HatchClosed.Value == m_RaidSide ? m_RaidHold + dt : 0f;
                        bool quiet = gs.BunkerSilent.Value && Time.time - gs.LastBunkerNoise > 1f;
                        m_RaidQuiet = quiet ? m_RaidQuiet + dt : 0f;
                        if (m_RaidHold >= cfg.raidHatchHoldSeconds) { Repelled(gs, $"la compuerta {GameState.HatchName(m_RaidSide)} aguantó"); return true; }
                        if (m_RaidQuiet >= cfg.raidSilenceSeconds) { Repelled(gs, "silencio total: perdió el interés"); return true; }
                        if (m_RaidSwitchAt > 0f && Time.time >= m_RaidSwitchAt)
                        {
                            // Se cambia de compuerta: unos pasos cruzando por afuera.
                            m_RaidSwitchAt = -1f;
                            m_RaidSide = 1 - m_RaidSide;
                            m_RaidHold = 0f;
                            m_RaidTimer = Mathf.Max(m_RaidTimer, 7f);
                            gs.PlayRaidSoundRpc(0, ZoneLayout.BunkerOrigin + new Vector3(0f, 0.3f, -6.5f), 0.9f);
                            gs.PlayRaidSoundRpc(0, GameState.HatchPos(m_RaidSide) + new Vector3(0f, 0.3f, -1.3f), 1f);
                            DebugText = $"se pasó a la compuerta {GameState.HatchName(m_RaidSide)}";
                            CreatureLog.Event($"BUNKER se pasó a la compuerta {GameState.HatchName(m_RaidSide)}");
                        }
                        if (m_RaidTimer <= 0f)
                        {
                            if (gs.HatchClosed.Value == m_RaidSide) { Repelled(gs, "la compuerta aguantó hasta el final"); return true; }
                            m_Raid = Raid.Inside;
                            m_RaidTimer = 1.8f;
                            gs.RaidAlert.Value = false;
                            Warp(hatch + new Vector3(0f, 0f, 0.8f));
                            gs.PlayRaidSoundRpc(3, hatch + Vector3.up, 1f);
                            DebugText = "entró al búnker";
                            CreatureLog.Event($"BUNKER entró por la compuerta {GameState.HatchName(m_RaidSide)}");
                        }
                        break;
                    }
                case Raid.Inside:
                    {
                        m_RaidTimer -= dt;
                        var to = Flat(opr.transform.position) - Flat(transform.position);
                        if (to.sqrMagnitude > 0.01f) transform.rotation = Quaternion.LookRotation(to);
                        transform.position += Vector3.ClampMagnitude(to, cfg.creatureChaseSpeed * dt);
                        if (to.magnitude < 1.4f || m_RaidTimer <= 0f)
                        {
                            gs.Kill(opr, "fue arrastrado lejos de la consola por la criatura.");
                            RaidKills++;
                            EndRaid(gs, "mató al Operador", null);
                        }
                        break;
                    }
            }
            m_LastSpeed = 0f;
            return true;
        }

        void StartRaid(string why)
        {
            Raids++;
            m_Raid = Raid.GoingToBunker;
            m_RaidStarted = Time.time;
            m_Queue.Clear();
            SetInvestigate(SCell);
            DebugText = "va al búnker";
            SearchInfo = why;
            CreatureLog.Event($"BUNKER la criatura va al búnker: {why}");
        }

        void BeginRaid(GameState gs)
        {
            m_Raid = Raid.Approach;
            m_RaidSide = m_Rng.Next(2);
            m_RaidTimer = Cfg.raidApproachSeconds;
            m_RaidStep = 0f;
            gs.ResetOperatorNoise();
            m_ChaseTarget = NoiseSystem.NoSource;
            Warp(GameState.HatchPos(m_RaidSide) + new Vector3(m_RaidSide == 0 ? -7f : 7f, 0f, -12f));
            CurrentState.Value = State.BunkerRaid;
            DebugText = $"se acerca al búnker por la {GameState.HatchName(m_RaidSide)}";
            CreatureLog.Event($"BUNKER se acerca por la compuerta {GameState.HatchName(m_RaidSide)}");
        }

        void Repelled(GameState gs, string why)
        {
            RaidsRepelled++;
            gs.PlayRaidSoundRpc(2, GameState.HatchPos(m_RaidSide) + new Vector3(0f, 1f, -0.4f), 1f);
            EndRaid(gs, why, null);
        }

        void EndRaid(GameState gs, string why, Vector3? lure)
        {
            m_Raid = Raid.None;
            m_NextRaidAt = Time.time + Cfg.raidCooldownSeconds;
            gs.RaidAlert.Value = false;
            gs.ResetOperatorNoise();
            CreatureLog.Event($"BUNKER fin del ataque: {why}");
            Warp(SCell);
            if (lure.HasValue) { SetInvestigate(lure.Value); SetHeard(lure.Value); }
            else PickWander();
            DebugText = why;
        }

        void SetInvestigate(Vector3 pos)
        {
            m_Goal = pos;
            m_HasGoal = true;
            m_LingerTimer = 3f;
            m_Arrived = false;
            m_SearchAfterInvestigate = false;
            m_ForceAmbush = false;
            m_ChaseTarget = NoiseSystem.NoSource;
            CurrentState.Value = State.Investigate;
        }

        readonly List<Vector2Int> m_TmpPath = new List<Vector2Int>();

        /// <summary>Deja de golpear una puerta cerrada y se va a algún lugar al que sí puede llegar.</summary>
        void WanderAvoidingDoors(GameState gs, Vector2Int here, int doors, bool gaveUp)
        {
            m_PoundFor = 0f;
            if (gaveUp)
            {
                m_AvoidDoorsUntil = Time.time + Cfg.poundAvoidSeconds;
                DebugText = "se cansó de golpear la puerta";
                CreatureLog.Event("CRIATURA se cansó de golpear la puerta y busca otro camino");
            }
            m_ChaseTarget = NoiseSystem.NoSource;
            m_Queue.Clear();
            SearchInfo = "";
            var goal = here;
            for (int k = 0; k < 16; k++)
            {
                var c = ZoneLayout.RandomWalkableNear(here, ZoneLayout.ScaledCells(10), m_Rng);
                if (c != here && ZoneLayout.FindPath(here, c, doors, m_TmpPath)) { goal = c; break; }
            }
            m_Goal = ZoneLayout.CellCenter(goal);
            m_HasGoal = true;
            m_PathGoalCell = new Vector2Int(-99, -99);
            CurrentState.Value = State.Wander;
        }

        void PickWander()
        {
            var cfg = Cfg;
            m_Queue.Clear();
            SearchInfo = "";
            // Aprendido: vuelve a revisar el armario favorito.
            int fav = Director != null ? Director.FavoriteLocker : -1;
            if (fav >= 0 && Knows(CreatureDirector.Skill.FavoriteLocker) && Time.time > m_FavoriteReadyAt && Roll(cfg.favoriteLockerVisitChance))
            {
                m_FavoriteReadyAt = Time.time + 30f;
                CheckLocker(fav, false, false);
                SearchInfo = $"vuelve al armario favorito ({fav + 1})";
                return;
            }
            var here = ZoneLayout.WorldToCell(transform.position);
            var cell = ZoneLayout.RandomWalkableNear(here, 6, m_Rng);
            m_Goal = ZoneLayout.CellCenter(cell);
            // Aprendido: patrulla por donde se le escaparon.
            if (Director != null && Director.EscapeSpots.Count > 0 && Knows(CreatureDirector.Skill.PatrolEscapes) && Roll(cfg.patrolEscapeChance))
            {
                m_Goal = Director.EscapeSpots[m_Rng.Next(Director.EscapeSpots.Count)];
                SearchInfo = "patrulla una ruta de escape";
            }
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
                    // Buscando o alejándose no golpea puertas: elige otro punto.
                    if (CurrentState.Value == State.Search) { if (m_Queue.Count > 0) NextSearchPoint(); else WanderAvoidingDoors(gs, here, doors, false); return; }
                    if (CurrentState.Value == State.Retreat)
                    {
                        // Su lugar de respiro quedó detrás de una puerta: se va a otro lado lejos, sin golpear.
                        for (int k = 0; k < 16; k++)
                        {
                            var c = ZoneLayout.RandomWalkableNear(here, ZoneLayout.ScaledCells(12), m_Rng);
                            if (c != here && ZoneLayout.FindPath(here, c, doors, m_TmpPath)) { m_Goal = ZoneLayout.CellCenter(c); m_RetreatGoal = m_Goal; break; }
                        }
                        m_PathGoalCell = new Vector2Int(-99, -99);
                        return;
                    }
                    if (CurrentState.Value == State.CheckLocker) { PickWander(); return; }
                    // Hace poco se cansó de esta puerta: busca otro camino en vez de volver a golpear.
                    if (Time.time < m_AvoidDoorsUntil) { WanderAvoidingDoors(gs, here, doors, false); return; }
                    // Golpeó un buen rato y no abrió nadie: se cansa y se va (como el Alien, no se queda para siempre).
                    m_PoundFor += dt;
                    if (m_PoundFor > Cfg.poundGiveUpSeconds) { WanderAvoidingDoors(gs, here, doors, true); return; }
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

            m_PoundFor = 0f;
            if (CurrentState.Value == State.Pound) CurrentState.Value = m_ChaseTarget != NoiseSystem.NoSource ? State.Chase : State.Investigate;
            // (Feint y Ambush no pasan por Pound: Feint pisa puertas igual que Chase.)

            var dir = Flat(target) - Flat(transform.position);
            if (dir.sqrMagnitude < 0.0001f) return;
            var step = Vector3.ClampMagnitude(dir, speed * dt);
            transform.position = new Vector3(transform.position.x + step.x, 0f, transform.position.z + step.z);
            var look = Quaternion.LookRotation(dir.normalized, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, look, 360f * dt);
        }
    }
}

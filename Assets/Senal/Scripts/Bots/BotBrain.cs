using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Cerebro de un bot de campo (corre en el host). Básico a propósito: deambula, busca piezas
    /// marcadas, las lleva a la antena, habla de vez en cuando, huye o se mete en un armario
    /// (a veces el mismo de siempre, para que la criatura aprenda el patrón).
    /// </summary>
    [RequireComponent(typeof(SenalPlayer))]
    public class BotBrain : MonoBehaviour
    {
        public enum Mode { Explore, GetPiece, Deliver, WaitCode, Flee, GoHide, Hidden, TakeConsole, Operator }
        public Mode Current { get; private set; } = Mode.Explore;

        SenalPlayer m_P;
        CharacterController m_Cc;
        readonly System.Random m_Rng = SenalRandom.Make();
        readonly List<Vector2Int> m_Path = new List<Vector2Int>();
        int m_StuckCount;
        int m_PathIdx, m_PathDoors = -1, m_TargetPiece = -1, m_TargetLocker = -1, m_FavLocker = -1;
        Vector2Int m_PathGoal = new Vector2Int(-99, -99);
        Vector3 m_Goal, m_StuckPos;
        bool m_HasGoal, m_Sprint, m_OutOfBreath, m_WillHold, m_CreatureWasNear, m_TriedCrawl;
        OperatorBrain m_Op;
        float m_ConsoleEmptySince = -1f;
        float m_Repath, m_NextNoise, m_ModeUntil, m_HideUntil, m_Breath = 1f, m_StuckTimer, m_VertVel, m_SprintUntil, m_NextFlash, m_RetryDeliver;

        static SenalConfig Cfg => SenalConfig.Get;
        bool Roll(float p) => m_Rng.NextDouble() < p;
        float Rand(float a, float b) => a + (float)m_Rng.NextDouble() * (b - a);
        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ---- percepción "humana" ----
        // Un bot no sabe dónde están las piezas: las tiene que ver (con línea de vista y a la distancia que
        // alumbra la linterna) o que se las marque el Operador. Recuerda por dónde pasó para no
        // re-explorar lo mismo, y de vez en cuando se frena a mirar alrededor como haría una persona.
        readonly HashSet<int> m_KnownPieces = new HashSet<int>();
        readonly HashSet<Vector2Int> m_Visited = new HashSet<Vector2Int>();
        float m_LookAroundUntil, m_NextSeeCheck;
        public int KnownPieces => m_KnownPieces.Count;

        void ResetKnowledge() { m_KnownPieces.Clear(); m_Visited.Clear(); m_LookAroundUntil = 0f; }

        bool KnowsPiece(GameState gs, int i)
        {
            var ps = gs.Pieces[i];
            if (ps.state != PieceState.OnGround) return false;
            if (gs.NeedsOperator.Value)
                return gs.IsRevealed(i); // en el campo sólo se ven si el Operador las marca (y él avisa por radio)
            return m_KnownPieces.Contains(i);
        }

        void LookForPieces(GameState gs)
        {
            if (Time.time < m_NextSeeCheck) return;
            m_NextSeeCheck = Time.time + 0.4f;
            var here = ZoneLayout.WorldToCell(transform.position);
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) m_Visited.Add(new Vector2Int(here.x + dx, here.y + dy));
            if (gs.NeedsOperator.Value) return;
            float range = m_P.FlashlightOn.Value ? Cfg.botSeePieceRange : Cfg.botSeePieceRange * 0.45f;
            for (int i = 0; i < gs.Pieces.Count; i++)
            {
                var ps = gs.Pieces[i];
                if (ps.state != PieceState.OnGround || m_KnownPieces.Contains(i)) continue;
                if (Vector3.Distance(Flat(transform.position), Flat(ps.position)) > range) continue;
                if (CreatureAI.LineOfSight(Flat(transform.position), Flat(ps.position), gs.DoorsClosed.Value)) m_KnownPieces.Add(i);
            }
        }

        /// <summary>Elige a dónde explorar: una zona cercana que todavía no recorrió.</summary>
        Vector3 ExploreGoal()
        {
            var here = ZoneLayout.WorldToCell(transform.position);
            int r = ZoneLayout.ScaledCells(8);
            Vector2Int best = here; float bestScore = float.MinValue;
            for (int k = 0; k < 14; k++)
            {
                var c = ZoneLayout.RandomWalkableNear(here, r, m_Rng);
                float d = Vector2Int.Distance(c, here);
                if (d < 2f) continue;
                int unseen = 0;
                for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) if (!m_Visited.Contains(new Vector2Int(c.x + dx, c.y + dy))) unseen++;
                float score = unseen * 2f - d * 0.25f + Rand(0f, 2f);
                if (score > bestScore) { bestScore = score; best = c; }
            }
            return ZoneLayout.CellCenter(best);
        }

        // ---- banco de pruebas ----
        /// <summary>Títere: no decide nada, sólo va adonde le ordenan (sin hacer ruido salvo al correr).</summary>
        public bool Puppet;
        /// <summary>No agarra piezas (para que la partida no termine sola).</summary>
        public bool IgnorePieces;
        /// <summary>Si es >= 0, reemplaza botHideChance.</summary>
        public float HideChanceOverride = -1f;
        public int Unsticks { get; private set; }
        public void Order(Vector3 goal, bool sprint) { Current = Mode.Explore; m_Goal = Flat(goal); m_HasGoal = true; m_Sprint = sprint; }
        public void Halt() { m_HasGoal = false; }
        public bool HasArrived(float r) => Arrived(r);

        public string DebugInfo => $"celda {ZoneLayout.WorldToCell(transform.position)} meta {ZoneLayout.WorldToCell(m_Goal)} ({(m_HasGoal ? "sí" : "no")}) camino {m_Path.Count}/{m_PathIdx} cc {m_Cc.enabled} y {transform.position.y:0.0}";

        public string Describe()
        {
            switch (Current)
            {
                case Mode.GetPiece: return $"va a la pieza {m_TargetPiece + 1}";
                case Mode.Deliver: return "lleva la pieza a la antena";
                case Mode.WaitCode: return "espera el código en la antena";
                case Mode.Flee: return "¡huye!";
                case Mode.GoHide: return $"corre a {ZoneLayout.HideName(m_TargetLocker)}";
                case Mode.TakeConsole: return "vuelve al búnker a tomar la consola";
                case Mode.Operator: return "maneja la consola";
                case Mode.Hidden: return m_P.HoldingBreath.Value ? "escondido, sin respirar" : "escondido";
                default: return "explora";
            }
        }

        void Awake()
        {
            m_P = GetComponent<SenalPlayer>();
            m_Cc = GetComponent<CharacterController>();
            m_NextNoise = Time.time + Rand(Cfg.botNoiseMinSeconds, Cfg.botNoiseMaxSeconds);
        }

        void Update()
        {
            if (!m_P.IsSpawned || !m_P.IsServer) return;
            var gs = GameState.Instance;
            if (gs == null || !gs.IsNight || !m_P.Alive.Value) { Current = Mode.Explore; m_HasGoal = false; if (gs != null && !gs.IsNight) ResetKnowledge(); return; }
            float dt = Time.deltaTime;
            var c = CreatureAI.Instance;
            float dc = c != null ? Vector3.Distance(Flat(c.transform.position), Flat(transform.position)) : 999f;

            if (m_P.IsOperatorRole)
            {
                // Bot en la consola: se queda quieto en el búnker y opera.
                Current = Mode.Operator;
                m_HasGoal = false;
                m_Op ??= new OperatorBrain(m_Rng);
                m_Op.Tick(gs);
                return;
            }
            if (Puppet)
            {
                if (m_P.HiddenIn.Value >= 0) { if (m_Cc.enabled) m_Cc.enabled = false; return; }
                if (!m_Cc.enabled) m_Cc.enabled = true;
                if (m_HasGoal) { if (Arrived(0.8f)) m_HasGoal = false; else Move(gs, dt); }
                return;
            }
            if (m_P.HiddenIn.Value >= 0) { HiddenUpdate(gs, c, dc, dt); return; }
            // Consola vacía: si nadie la toma, el bot más cercano a la salida vuelve al búnker.
            if (gs.ConsoleEmpty)
            {
                if (m_ConsoleEmptySince < 0f) m_ConsoleEmptySince = Time.time;
                if (Current != Mode.TakeConsole && Current != Mode.Flee && Current != Mode.GoHide && Time.time - m_ConsoleEmptySince > Cfg.botTakeConsoleSeconds && IsClosestToExit())
                    SetMode(Mode.TakeConsole);
            }
            else { m_ConsoleEmptySince = -1f; if (Current == Mode.TakeConsole) SetMode(Mode.Explore); }
            if (Current == Mode.Hidden) SetMode(Mode.Explore);
            if (!m_Cc.enabled) m_Cc.enabled = true;

            // Peligro: me persigue o la tengo encima.
            bool chased = c != null && c.IsChasing(m_P.Id);
            if ((chased || dc < 5f) && Current != Mode.Flee && Current != Mode.GoHide) DecideEscape(gs, c);

            switch (Current)
            {
                case Mode.Flee:
                    m_Sprint = true;
                    if (!m_HasGoal || Arrived(1.5f)) PickFleeGoal(c);
                    if (Time.time > m_ModeUntil && !chased && dc > 14f) SetMode(Mode.Explore);
                    break;
                case Mode.GoHide:
                    m_Sprint = true;
                    if (gs.LockerOccupant(m_TargetLocker) != null) { SetMode(Mode.Flee); m_ModeUntil = Time.time + 6f; break; }
                    m_Goal = ZoneLayout.LockerFront(m_TargetLocker); m_HasGoal = true;
                    if (Arrived(1.6f))
                    {
                        if (m_FavLocker < 0) m_FavLocker = m_TargetLocker;
                        m_HideUntil = Time.time + Rand(10f, 25f);
                        m_Breath = 1f; m_OutOfBreath = false; m_CreatureWasNear = false; m_TriedCrawl = false;
                        gs.EnterLocker(m_P, m_TargetLocker);
                        m_HasGoal = false;
                    }
                    break;
                case Mode.TakeConsole:
                    m_Goal = ZoneLayout.CellCenter(ZoneLayout.Find('S')); m_HasGoal = true;
                    if (Arrived(1.8f)) { gs.TakeConsole(m_P); if (!m_P.IsOperatorRole) { SetMode(Mode.Explore); m_ConsoleEmptySince = Time.time + 20f; } }
                    break;
                case Mode.WaitCode:
                    m_HasGoal = false;
                    if (m_P.CarriedPiece.Value < 0) SetMode(Mode.Explore);
                    else if (!gs.HasPending && Time.time > m_RetryDeliver) { gs.Deliver(m_P); m_RetryDeliver = Time.time + 5f; }
                    break;
                default:
                    LookForPieces(gs);
                    ThinkTask(gs);
                    break;
            }

            // Ruido: habla, grita o corre de vez en cuando.
            if (Time.time > m_NextNoise)
            {
                m_NextNoise = Time.time + Rand(Cfg.botNoiseMinSeconds, Cfg.botNoiseMaxSeconds);
                if (Roll(0.6f)) NoiseSystem.Emit(transform.position, Rand(0.25f, 0.75f), NoiseKind.Voice, m_P.Id);
                else m_SprintUntil = Time.time + Rand(2f, 5f);
            }
            if (Time.time > m_NextFlash)
            {
                m_NextFlash = Time.time + Rand(15f, 40f);
                m_P.FlashlightOn.Value = !Roll(0.25f);
            }
            if (Current != Mode.Flee && Current != Mode.GoHide) m_Sprint = Time.time < m_SprintUntil;

            if (Time.time < m_LookAroundUntil && Current == Mode.Explore) return; // se frenó a mirar
            if (m_HasGoal) Move(gs, dt);
        }

        void SetMode(Mode m) { Current = m; m_HasGoal = false; }

        bool IsClosestToExit()
        {
            var s = ZoneLayout.CellCenter(ZoneLayout.Find('S'));
            float mine = Vector3.Distance(Flat(transform.position), Flat(s));
            foreach (var p in SenalPlayer.All)
            {
                if (p == m_P || !p.IsBot || !p.Alive.Value || p.IsOperatorRole || p.HiddenIn.Value >= 0) continue;
                if (Vector3.Distance(Flat(p.transform.position), Flat(s)) < mine) return false;
            }
            return true;
        }

        void DecideEscape(GameState gs, CreatureAI c)
        {
            // ¿Armario? El de siempre si está cerca y le toca repetir; si no, el más cercano.
            int pick = -1;
            if (m_FavLocker >= 0 && Vector3.Distance(ZoneLayout.LockerFront(m_FavLocker), Flat(transform.position)) < 16f && Roll(Cfg.botRepeatLockerChance))
                pick = m_FavLocker;
            if (pick < 0) pick = ZoneLayout.NearestLocker(transform.position, 11f);
            if (pick >= 0 && gs.LockerOccupant(pick) == null && Roll(HideChanceOverride >= 0f ? HideChanceOverride : Cfg.botHideChance))
            {
                m_TargetLocker = pick;
                SetMode(Mode.GoHide);
                return;
            }
            SetMode(Mode.Flee);
            m_ModeUntil = Time.time + 8f;
            PickFleeGoal(c);
        }

        void PickFleeGoal(CreatureAI c)
        {
            var here = ZoneLayout.WorldToCell(transform.position);
            var cpos = c != null ? Flat(c.transform.position) : Flat(transform.position);
            Vector3 best = Flat(transform.position); float bs = float.MinValue;
            for (int i = 0; i < 14; i++)
            {
                var p = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(here, 6, m_Rng));
                float s = Vector3.Distance(p, cpos) - Vector3.Distance(p, Flat(transform.position)) * 0.3f;
                if (s > bs) { bs = s; best = p; }
            }
            m_Goal = best; m_HasGoal = true;
        }

        void ThinkTask(GameState gs)
        {
            if (IgnorePieces) { ExploreOnly(); return; }
            // Llevo pieza: a la antena.
            if (m_P.CarriedPiece.Value >= 0)
            {
                var ant = ZoneLayout.CellCenter(ZoneLayout.Find('A'));
                if (Current != Mode.Deliver) { SetMode(Mode.Deliver); }
                m_Goal = ant; m_HasGoal = true;
                if (Vector3.Distance(Flat(transform.position), ant) < Cfg.interactDistance + 1.5f)
                {
                    gs.Deliver(m_P);
                    m_RetryDeliver = Time.time + 5f;
                    if (gs.NeedsOperator.Value) SetMode(Mode.WaitCode);
                }
                return;
            }
            // Una pieza a la vista (marcada por el Operador): voy.
            if (Current == Mode.GetPiece && m_TargetPiece >= 0 && m_TargetPiece < gs.Pieces.Count)
            {
                var ps = gs.Pieces[m_TargetPiece];
                if (!KnowsPiece(gs, m_TargetPiece)) SetMode(Mode.Explore);
                else if (!m_HasGoal) { m_Goal = Flat(ps.position); m_HasGoal = true; }
                if (Current == Mode.GetPiece && KnowsPiece(gs, m_TargetPiece) && Vector3.Distance(Flat(transform.position), Flat(ps.position)) < Cfg.interactDistance) gs.Pickup(m_P, m_TargetPiece);
                return;
            }
            int bestP = -1; float bd = float.MaxValue;
            for (int i = 0; i < gs.Pieces.Count; i++)
            {
                var ps = gs.Pieces[i];
                if (!KnowsPiece(gs, i)) continue;
                float d = Vector3.Distance(Flat(transform.position), Flat(ps.position));
                if (d < bd) { bd = d; bestP = i; }
            }
            if (bestP >= 0)
            {
                m_TargetPiece = bestP;
                SetMode(Mode.GetPiece);
                m_Goal = Flat(gs.Pieces[bestP].position); m_HasGoal = true;
                return;
            }
            if (Current != Mode.Explore) SetMode(Mode.Explore);
            if (!m_HasGoal || Arrived(1.5f))
            {
                // Como una persona: a veces se frena a mirar antes de seguir.
                if (m_HasGoal && Roll(Cfg.botLookAroundChance)) m_LookAroundUntil = Time.time + Rand(1f, 3.5f);
                m_Goal = ExploreGoal();
                m_HasGoal = true;
            }
        }

        void ExploreOnly()
        {
            if (Current != Mode.Explore) SetMode(Mode.Explore);
            if (!m_HasGoal || Arrived(1.5f))
            {
                m_Goal = ExploreGoal();
                m_HasGoal = true;
            }
        }

        void HiddenUpdate(GameState gs, CreatureAI c, float dc, float dt)
        {
            Current = Mode.Hidden;
            m_HasGoal = false;
            if (m_Cc.enabled) m_Cc.enabled = false;
            // Aguantar la respiración cuando la criatura se acerca (a veces le sale mal).
            bool near = dc < 7f;
            if (near && !m_CreatureWasNear) m_WillHold = Roll(Cfg.botBreathSkill);
            // En un conducto, a veces gatea al otro cuarto cuando la criatura se acerca.
            int spot = m_P.HiddenIn.Value;
            if (near && !m_TriedCrawl && !m_P.Crawling.Value && ZoneLayout.LockerKind(spot) == ZoneLayout.HideKind.Vent)
            {
                m_TriedCrawl = true;
                if (Roll(0.5f)) { gs.CrawlVent(m_P); return; }
            }
            if (m_P.Crawling.Value) return;
            m_CreatureWasNear = near;
            bool hold = near && m_WillHold && !m_OutOfBreath;
            if (hold)
            {
                m_Breath -= dt / Cfg.breathHoldSeconds;
                if (m_Breath <= 0f) { m_Breath = 0f; m_OutOfBreath = true; hold = false; gs.Gasp(m_P); }
            }
            else
            {
                m_Breath = Mathf.Min(1f, m_Breath + Cfg.breathRecoverPerSecond * dt);
                if (m_OutOfBreath && m_Breath > 0.35f) m_OutOfBreath = false;
            }
            if (m_P.HoldingBreath.Value != hold) m_P.HoldingBreath.Value = hold;
            if (Time.time > m_HideUntil && dc > 15f)
            {
                if (m_P.HoldingBreath.Value) m_P.HoldingBreath.Value = false;
                gs.ExitLocker(m_P);
                SetMode(Mode.Explore);
            }
        }

        bool Arrived(float r) => Vector3.Distance(Flat(transform.position), Flat(m_Goal)) < r;

        void Move(GameState gs, float dt)
        {
            int doors = gs.DoorsClosed.Value;
            var here = ZoneLayout.WorldToCell(transform.position);
            var goalCell = ZoneLayout.WorldToCell(m_Goal);
            m_Repath -= dt;
            if (goalCell != m_PathGoal || doors != m_PathDoors || m_Repath <= 0f)
            {
                m_Repath = 1f;
                m_PathGoal = goalCell;
                m_PathDoors = doors;
                if (!ZoneLayout.FindPath(here, goalCell, doors, m_Path))
                {
                    // No se llega (puerta cerrada): otro objetivo.
                    m_Path.Clear();
                    if (Current == Mode.Explore || Current == Mode.Flee) m_HasGoal = false;
                    else if (Current == Mode.GetPiece || Current == Mode.Deliver) { m_Goal = ZoneLayout.CellCenter(ZoneLayout.RandomWalkableNear(here, 5, m_Rng)); }
                    return;
                }
                m_PathIdx = m_Path.Count > 1 ? 1 : 0;
            }
            Vector3 target = m_Goal;
            if (m_PathIdx < m_Path.Count && here != goalCell)
            {
                target = ZoneLayout.CellCenter(m_Path[m_PathIdx]);
                if (Vector3.Distance(Flat(target), Flat(transform.position)) < 0.6f) m_PathIdx++;
            }
            var dir = Flat(target) - Flat(transform.position);
            float speed = m_Sprint ? Cfg.sprintSpeed : Cfg.walkSpeed;
            Vector3 move = dir.sqrMagnitude > 0.01f ? dir.normalized * speed : Vector3.zero;
            if (dir.sqrMagnitude > 0.01f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(dir.normalized), 540f * dt);
            if (m_Cc.isGrounded) m_VertVel = -1f; else m_VertVel -= 20f * dt;
            move.y = m_VertVel;
            move += m_P.ShoveVelocity;
            m_P.ShoveVelocity = Vector3.MoveTowards(m_P.ShoveVelocity, Vector3.zero, 25f * dt);
            m_Cc.Move(move * dt);

            // Trabado: otro objetivo.
            m_StuckTimer += dt;
            if (m_StuckTimer > 2f)
            {
                if (Vector3.Distance(m_StuckPos, transform.position) < 0.5f && Current != Mode.WaitCode)
                {
                    m_StuckCount++;
                    // Trabado dos veces seguidas: lo destrabamos al centro de la celda siguiente.
                    if (m_StuckCount >= 2)
                    {
                        var to = m_PathIdx < m_Path.Count ? m_Path[m_PathIdx] : ZoneLayout.RandomWalkableNear(here, 1, m_Rng);
                        m_Cc.enabled = false;
                        transform.position = ZoneLayout.CellCenter(to) + Vector3.up * 0.1f;
                        m_Cc.enabled = true;
                        m_StuckCount = 0;
                        Unsticks++;
                    }
                    else m_HasGoal = false;
                    if (Current == Mode.GoHide && m_StuckCount == 0) SetMode(Mode.Flee);
                }
                else m_StuckCount = 0;
                m_StuckPos = transform.position;
                m_StuckTimer = 0f;
            }
        }
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// El "Director" (como en Alien: Isolation): sabe dónde está cada jugador, pero no persigue.
    /// Le pasa pistas imprecisas a la criatura (una zona, nunca la posición exacta) y maneja el ritmo
    /// con un medidor de amenaza por jugador: después de un pico la aleja y da un respiro; si hace rato
    /// que nadie la tiene cerca, la acerca. Corre sólo en el host, desde CreatureAI.
    /// </summary>
    public class CreatureDirector
    {
        public enum Mood { Hunt, Relax }

        // ---- aprendizaje: cómo se salvan los jugadores y qué contramedidas desbloquea ----
        public enum Skill { LockerSearch, FavoriteLocker, IgnoreDecoys, PatrolEscapes, WaitOutside, DarkSight }
        public static readonly string[] SkillNames =
        {
            "revisa armarios al buscar", "vuelve al armario más usado", "ignora señuelos repetidos",
            "patrulla las rutas de escape", "espera afuera del armario", "ve mejor en la oscuridad"
        };
        public readonly HashSet<Skill> Learned = new HashSet<Skill>();
        public readonly List<string> LearnLog = new List<string>();
        public readonly Dictionary<int, int> LockerUses = new Dictionary<int, int>();
        public readonly List<Vector3> EscapeSpots = new List<Vector3>();
        public int Hides { get; private set; }
        public int HintCount { get; private set; }
        public int RelaxCount { get; private set; }
        public readonly Dictionary<ulong, int> HintsPerPlayer = new Dictionary<ulong, int>();
        /// <summary>Distancia entre el centro de la última pista y el jugador elegido.</summary>
        public float LastHintError { get; private set; }
        /// <summary>Presión reciente por jugador (amenaza acumulada que se va olvidando en ~1 minuto).</summary>
        public readonly Dictionary<ulong, float> RecentPressure = new Dictionary<ulong, float>();
        public int Rebalances { get; private set; }
        float m_NextRebalance;
        public int Decoys { get; private set; }
        public int Escapes { get; private set; }
        public int DarkEscapes { get; private set; }
        float m_LastDecoy = -99f;

        public bool Knows(Skill s) => Cfg.learningEnabled && Learned.Contains(s);

        // ---- campaña: la misma criatura (y lo que aprendió) sigue de una noche a la otra ----
        /// <summary>(Host) El Director de la campaña en curso. Se borra cuando pierden.</summary>
        public static CreatureDirector Current { get; private set; }
        int m_Night = -1, m_Map = -1;
        public int NightsPlayed { get; private set; }

        /// <summary>Devuelve el Director de la campaña (o uno nuevo) preparado para esta noche.</summary>
        public static CreatureDirector ForNight(System.Random rng, int night)
        {
            if (Current == null) Current = new CreatureDirector(rng);
            else Current.Resume(rng);
            Current.BeginNight(night);
            return Current;
        }

        /// <summary>Perdieron (o se empieza de cero): la criatura se olvida de todo.</summary>
        public static void ResetCampaign()
        {
            Current?.Dispose();
            Current = null;
        }

        void Resume(System.Random rng)
        {
            m_Rng = rng;
            SenalEvents.Noise -= OnNoise;
            SenalEvents.Noise += OnNoise;
        }

        void BeginNight(int night)
        {
            m_Night = night;
            NightsPlayed++;
            // Lo que depende del mapa (qué armario, por dónde escapan) no sirve en otro lugar.
            if (m_Map != ZoneLayout.Current)
            {
                if (m_Map >= 0) { LockerUses.Clear(); EscapeSpots.Clear(); }
                m_Map = ZoneLayout.Current;
            }
            Reset();
            Intensity = 1f;
            m_NextIntensity = 0f;
            m_Deaths.Clear();
            // Lo que ya tenía visto de antes y recién ahora puede usar, lo aprende al toque.
            if (Hides >= Cfg.learnHidesForLockerSearch) Learn(Skill.LockerSearch);
            if (Hides >= Cfg.learnHidesForWaitOutside) Learn(Skill.WaitOutside);
            if (Decoys >= Cfg.learnDecoysToIgnore) Learn(Skill.IgnoreDecoys);
            if (Escapes >= Cfg.learnEscapesForPatrol && EscapeSpots.Count > 0) Learn(Skill.PatrolEscapes);
            if (DarkEscapes >= Cfg.learnDarkEscapes) Learn(Skill.DarkSight);
            CreatureLog.Event($"DIRECTOR noche {night + 1} de la campaña · ya sabe: {(Learned.Count > 0 ? string.Join(", ", LearnLog) : "nada")}");
        }

        // ---- dificultad que se adapta al grupo ----
        /// <summary>
        /// 1 = normal. Sube si el grupo va más rápido de lo esperado (piezas entregadas contra el tiempo)
        /// y baja si viene sufriendo (muertes recientes, poca gente viva). Cambia cada cuánto da pistas,
        /// cuánto duran los respiros y qué tan seguido ataca el búnker. Pasada la hora ideal, aprieta.
        /// </summary>
        public float Intensity { get; private set; } = 1f;
        float m_NextIntensity;
        readonly List<float> m_Deaths = new List<float>();
        public void RecordDeath() => m_Deaths.Add(Time.time);

        void UpdateIntensity()
        {
            if (Time.time < m_NextIntensity) return;
            m_NextIntensity = Time.time + 5f;
            var gs = GameState.Instance;
            if (gs == null) return;
            var night = Campaign.Get(gs.CampaignNight.Value);
            float target = night.TargetMinutes * 60f;
            float t = gs.NightTime.Value;
            float expected = Mathf.Clamp01(t / target);
            float actual = gs.PiecesTotal.Value > 0 ? gs.Delivered.Value / (float)gs.PiecesTotal.Value : 0f;
            int field = 0, alive = 0;
            foreach (var p in SenalPlayer.All) { if (p.IsOperatorRole) continue; field++; if (p.Alive.Value) alive++; }
            float deadFrac = field > 0 ? 1f - alive / (float)field : 0f;
            m_Deaths.RemoveAll(d => Time.time - d > 90f);
            // Ir adelantado aprieta; ir lento no afloja (no es sufrir). Las muertes sí aflojan.
            float goal = 1f + Mathf.Max(0f, actual - expected) * 1.5f - deadFrac * 0.6f - m_Deaths.Count * 0.25f;
            if (t > target * 1.2f) goal += 0.4f; // se hace tarde: la criatura se pone nerviosa
            goal = Mathf.Clamp(goal, Cfg.directorMinIntensity, Cfg.directorMaxIntensity);
            float prev = Intensity;
            Intensity = Mathf.MoveTowards(Intensity, goal, 0.05f);
            if (Mathf.Abs(Intensity - prev) > 0.001f && Mathf.Abs(Mathf.Round(Intensity * 10f) - Mathf.Round(prev * 10f)) > 0f)
                CreatureLog.Event($"DIRECTOR intensidad {Intensity:0.00} (piezas {actual:P0} vs esperado {expected:P0}, muertos {deadFrac:P0})");
        }

        public int FavoriteLocker
        {
            get
            {
                int best = -1, uses = 0;
                foreach (var kv in LockerUses) if (kv.Value > uses) { uses = kv.Value; best = kv.Key; }
                return uses >= Cfg.learnFavoriteLockerUses ? best : -1;
            }
        }

        /// <summary>Cuántas veces se escondieron en cada tipo de escondite (armario, mesa, conducto).</summary>
        readonly int[] m_KindUses = new int[3];
        /// <summary>Qué parte de los escondites usados fueron de este tipo (0 a 1): sesga dónde busca.</summary>
        public float KindShare(ZoneLayout.HideKind k)
        {
            int total = m_KindUses[0] + m_KindUses[1] + m_KindUses[2];
            return total < 2 ? 0f : m_KindUses[(int)k] / (float)total;
        }

        public void RecordHide(int locker)
        {
            Hides++;
            if (locker >= 0 && locker < ZoneLayout.Lockers.Count) m_KindUses[(int)ZoneLayout.LockerKind(locker)]++;
            LockerUses.TryGetValue(locker, out int u);
            LockerUses[locker] = u + 1;
            if (Hides >= Cfg.learnHidesForLockerSearch) Learn(Skill.LockerSearch);
            if (u + 1 >= Cfg.learnFavoriteLockerUses) Learn(Skill.FavoriteLocker);
            if (Hides >= Cfg.learnHidesForWaitOutside) Learn(Skill.WaitOutside);
        }

        public void RecordDecoy()
        {
            if (Time.time - m_LastDecoy < 8f) return;
            m_LastDecoy = Time.time;
            Decoys++;
            CreatureLog.Event($"SEÑUELO la distrajeron ({Decoys} en total)");
            if (Decoys >= Cfg.learnDecoysToIgnore) Learn(Skill.IgnoreDecoys);
        }

        public void RecordEscape(Vector3 at, bool dark)
        {
            Escapes++;
            CreatureLog.Event($"ESCAPE perdió el rastro en {ZoneLayout.WorldToCell(at)}{(dark ? " (linterna apagada)" : "")}");
            EscapeSpots.Add(at);
            if (EscapeSpots.Count > 8) EscapeSpots.RemoveAt(0);
            if (dark) DarkEscapes++;
            if (Escapes >= Cfg.learnEscapesForPatrol) Learn(Skill.PatrolEscapes);
            if (DarkEscapes >= Cfg.learnDarkEscapes) Learn(Skill.DarkSight);
        }

        void Learn(Skill s)
        {
            if (Learned.Contains(s) || !Campaign.SkillUnlocked(s, m_Night)) return;
            Learned.Add(s);
            string line = $"min {(GameState.Instance != null ? GameState.Instance.NightTime.Value : Time.time) / 60f:0.0}: aprendió que {SkillNames[(int)s]}";
            LearnLog.Add(line);
            Debug.Log("[Señal] Criatura " + line);
            CreatureLog.Event("APRENDIZAJE " + line);
        }

        public Mood Phase { get; private set; } = Mood.Hunt;
        public float PhaseEndsAt { get; private set; }
        public readonly Dictionary<ulong, float> Menace = new Dictionary<ulong, float>();
        public string LastHint { get; private set; } = "ninguna";
        public Vector3 LastHintCenter { get; private set; }
        public float LastHintRadius { get; private set; }
        public float BoredFor => Time.time - m_LastPresence;

        readonly Dictionary<ulong, float> m_LastNoise = new Dictionary<ulong, float>();
        System.Random m_Rng;
        float m_NextHint, m_LastPresence;
        ulong m_LastTarget = NoiseSystem.NoSource;
        int m_TargetStreak;

        static SenalConfig Cfg => SenalConfig.Get;

        public CreatureDirector(System.Random rng)
        {
            m_Rng = rng;
            SenalEvents.Noise += OnNoise;
            Reset();
        }

        public void Dispose() => SenalEvents.Noise -= OnNoise;

        public void Reset()
        {
            Phase = Mood.Hunt;
            Menace.Clear();
            m_LastNoise.Clear();
            m_LastPresence = Time.time;
            m_NextHint = Time.time + Cfg.hintIntervalSeconds;
            LastHint = "ninguna";
        }

        void OnNoise(NoiseEvent n)
        {
            if (n.sourceClientId != NoiseSystem.NoSource && n.loudness > 0.15f) m_LastNoise[n.sourceClientId] = Time.time;
        }

        /// <summary>¿La criatura está en un respiro? (oye menos y no persigue lejos).</summary>
        public bool Relaxing => Phase == Mood.Relax;

        public void Tick(CreatureAI c, bool grace, float dt)
        {
            var cfg = Cfg;
            var cpos = Flat(c.transform.position);
            bool anyNear = false;
            float maxMenace = 0f;

            foreach (var p in SenalPlayer.All)
            {
                if (!p.Alive.Value || p.IsOperatorRole) { Menace.Remove(p.Id); continue; }
                float d = Vector3.Distance(Flat(p.transform.position), cpos);
                if (d < cfg.presenceRange) anyNear = true;
                Menace.TryGetValue(p.Id, out float m);
                float gain = 0f;
                if (c.IsChasing(p.Id)) gain += cfg.menaceChasePerSecond;
                gain += cfg.menaceProximityPerSecond * Mathf.Clamp01(1f - d / cfg.menaceProximityRange);
                m = gain > 0f ? m + gain * dt : m - cfg.menaceDecayPerSecond * dt;
                m = Mathf.Clamp(m, 0f, cfg.menaceMax);
                Menace[p.Id] = m;
                maxMenace = Mathf.Max(maxMenace, m);
                RecentPressure.TryGetValue(p.Id, out float rp);
                RecentPressure[p.Id] = rp * Mathf.Exp(-dt / 60f) + m * dt;
            }
            if (anyNear) m_LastPresence = Time.time;
            if (grace || !cfg.directorEnabled) return;
            UpdateIntensity();

            if (Phase == Mood.Relax)
            {
                // El respiro termina por tiempo; la tensión ya bajó sola mientras tanto.
                if (Time.time >= PhaseEndsAt)
                {
                    Phase = Mood.Hunt;
                    m_LastPresence = Time.time;
                    m_NextHint = Time.time + cfg.hintIntervalSeconds * 0.5f;
                    LastHint = "fin del respiro"; CreatureLog.Event("DIRECTOR fin del respiro: vuelve a cazar");
                }
                return;
            }

            // Pico de tensión: alguien llenó el medidor. La alejamos.
            if (maxMenace >= cfg.menaceMax)
            {
                Phase = Mood.Relax;
                RelaxCount++;
                float secs = Mathf.Lerp(cfg.relaxMinSeconds, cfg.relaxMaxSeconds, (float)m_Rng.NextDouble()) / Intensity;
                PhaseEndsAt = Time.time + secs;
                var far = FarPoint(cpos);
                c.DirectorRetreat(far, secs);
                LastHint = $"respiro {secs:0}s, se va lejos"; CreatureLog.Event($"DIRECTOR pico de tensión ({maxMenace:0}): respiro de {secs:0}s, la manda a {ZoneLayout.WorldToCell(far)}");
                // Que el medidor no vuelva a disparar apenas termine.
                foreach (var kv in Menace) if (kv.Value >= cfg.menaceMax) m_LastTarget = kv.Key; // que la próxima pista sea para otro
                var keys = new List<ulong>(Menace.Keys);
                foreach (var k in keys) Menace[k] = Mathf.Min(Menace[k], cfg.menaceMax * 0.6f);
                return;
            }

            // Reparto de presión: si uno se está llevando casi toda la presión y la criatura no está
            // persiguiendo, la manda hacia el que menos sufrió.
            if (Time.time >= m_NextRebalance && TryRebalance(c)) return;

            // Pistas: sólo si anda sin rumbo, y más seguido si hace mucho que nadie la ve.
            bool bored = BoredFor > cfg.boredSeconds * ZoneLayout.MapScale;
            if (Time.time < m_NextHint) return;
            // Aburrida (nadie cerca hace rato): corta la búsqueda que esté haciendo y la acerca.
            if (!c.WantsHint && !(bored && c.CurrentState.Value == CreatureAI.State.Search)) return;
            m_NextHint = Time.time + cfg.hintIntervalSeconds * (bored ? 0.5f : 1f) * (0.75f + 0.5f * (float)m_Rng.NextDouble()) / Intensity;

            var target = PickTarget();
            if (target == null) return;
            // Cuanto más aburrida, más precisa la pista.
            float k01 = Mathf.Clamp01(BoredFor / (cfg.boredSeconds * ZoneLayout.MapScale * 2f));
            float radius = Mathf.Lerp(ZoneLayout.Scaled(cfg.hintRadiusMax), cfg.hintRadiusMin, k01);
            float a = (float)m_Rng.NextDouble() * Mathf.PI * 2f;
            float r = radius * (0.4f + 0.6f * (float)m_Rng.NextDouble());
            var center = target.transform.position + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            var cell = ZoneLayout.WorldToCell(center);
            if (!ZoneLayout.Walkable(cell.x, cell.y, 0)) cell = ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(target.transform.position), Mathf.CeilToInt(radius / ZoneLayout.CellSize), m_Rng);
            center = ZoneLayout.CellCenter(cell);
            if (target.Id == m_LastTarget) m_TargetStreak++; else m_TargetStreak = 0;
            m_LastTarget = target.Id;
            LastHintCenter = center;
            LastHintRadius = radius;
            LastHint = $"pista: zona de {target.DisplayName} (radio {radius:0} m{(bored ? ", aburrida" : "")})";
            CreatureLog.Event($"DIRECTOR {LastHint} -> centro {ZoneLayout.WorldToCell(center)}, {target.DisplayName} está en {ZoneLayout.WorldToCell(target.transform.position)}");
            HintCount++;
            HintsPerPlayer.TryGetValue(target.Id, out int hc);
            HintsPerPlayer[target.Id] = hc + 1;
            LastHintError = Vector3.Distance(Flat(center), Flat(target.transform.position));
            c.DirectorHint(center, radius);
        }

        /// <summary>Parte de la presión reciente que se lleva este jugador (0 a 1).</summary>
        public float PressureShare(ulong id)
        {
            float sum = 0f; int alive = 0;
            foreach (var p in SenalPlayer.All)
            {
                if (!p.Alive.Value || p.IsOperatorRole) continue;
                alive++;
                RecentPressure.TryGetValue(p.Id, out float rp); sum += rp;
            }
            if (alive < 2 || sum < Cfg.menaceMax * 5f) return 0f;
            RecentPressure.TryGetValue(id, out float mine);
            return mine / sum;
        }

        public void RequestRebalance() => m_NextRebalance = 0f;

        bool TryRebalance(CreatureAI c)
        {
            var cfg = Cfg;
            var st = c.CurrentState.Value;
            if (st != CreatureAI.State.Wander && st != CreatureAI.State.Search && st != CreatureAI.State.Investigate) return false;
            float sum = 0f, max = 0f;
            SenalPlayer least = null; float leastP = float.MaxValue; int alive = 0;
            foreach (var p in SenalPlayer.All)
            {
                if (!p.Alive.Value || p.IsOperatorRole || !ZoneLayout.InZone(p.transform.position)) continue;
                alive++;
                RecentPressure.TryGetValue(p.Id, out float rp);
                sum += rp; max = Mathf.Max(max, rp);
                if (rp < leastP) { leastP = rp; least = p; }
            }
            if (alive < 2 || sum < cfg.menaceMax * 5f || max / sum < cfg.pressureRebalanceShare || least == null) return false;
            m_NextRebalance = Time.time + cfg.hintIntervalSeconds;
            Rebalances++;
            float radius = ZoneLayout.Scaled(cfg.hintRadiusMax) * 0.75f;
            var cell = ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(least.transform.position), Mathf.CeilToInt(radius / ZoneLayout.CellSize), m_Rng);
            var center = ZoneLayout.CellCenter(cell);
            m_LastTarget = least.Id;
            LastHint = $"reparte la presión: zona de {least.DisplayName}";
            HintCount++;
            HintsPerPlayer.TryGetValue(least.Id, out int hc);
            HintsPerPlayer[least.Id] = hc + 1;
            LastHintError = Vector3.Distance(Flat(center), Flat(least.transform.position));
            CreatureLog.Event($"DIRECTOR {LastHint} ({least.DisplayName} lleva {leastP / sum:P0} de la presión) -> centro {ZoneLayout.WorldToCell(center)}");
            c.DirectorHint(center, radius);
            return true;
        }

        SenalPlayer PickTarget()
        {
            var cfg = Cfg;
            SenalPlayer best = null;
            float bestScore = float.MinValue;
            foreach (var p in SenalPlayer.All)
            {
                if (!p.Alive.Value || p.IsOperatorRole || !ZoneLayout.InZone(p.transform.position)) continue;
                float score = (float)m_Rng.NextDouble() * 0.8f;
                if (m_LastNoise.TryGetValue(p.Id, out float t))
                    score += cfg.hintPreferNoise * Mathf.Clamp01(1f - (Time.time - t) / 20f);
                float nearest = 30f;
                foreach (var o in SenalPlayer.All)
                {
                    if (o == p || !o.Alive.Value || o.IsOperatorRole) continue;
                    nearest = Mathf.Min(nearest, Vector3.Distance(o.transform.position, p.transform.position));
                }
                score += cfg.hintPreferAlone * Mathf.Clamp01(nearest / 20f);
                Menace.TryGetValue(p.Id, out float m);
                score -= cfg.hintAvoidMenace * m / cfg.menaceMax;
                if (p.Id == m_LastTarget) score -= cfg.hintRepeatPenalty * (1 + m_TargetStreak);
                if (score > bestScore) { bestScore = score; best = p; }
            }
            return best;
        }

        /// <summary>Un lugar caminable lejos de todos los de campo.</summary>
        Vector3 FarPoint(Vector3 from)
        {
            Vector3 best = from;
            float bestD = -1f;
            for (int i = 0; i < 40; i++)
            {
                var cell = ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(from), ZoneLayout.ScaledCells(40), m_Rng);
                var pos = ZoneLayout.CellCenter(cell);
                float minD = 999f;
                foreach (var p in SenalPlayer.All)
                    if (p.Alive.Value && !p.IsOperatorRole) minD = Mathf.Min(minD, Vector3.Distance(Flat(p.transform.position), pos));
                if (minD > bestD) { bestD = minD; best = pos; }
                if (minD >= ZoneLayout.Scaled(Cfg.relaxMinDistance) && i > 10) break;
            }
            return best;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }
}

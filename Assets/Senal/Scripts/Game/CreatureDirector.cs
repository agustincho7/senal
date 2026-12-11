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

        public Mood Phase { get; private set; } = Mood.Hunt;
        public float PhaseEndsAt { get; private set; }
        public readonly Dictionary<ulong, float> Menace = new Dictionary<ulong, float>();
        public string LastHint { get; private set; } = "ninguna";
        public Vector3 LastHintCenter { get; private set; }
        public float LastHintRadius { get; private set; }
        public float BoredFor => Time.time - m_LastPresence;

        readonly Dictionary<ulong, float> m_LastNoise = new Dictionary<ulong, float>();
        readonly System.Random m_Rng;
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
                if (!p.Alive.Value || p.IsOperatorRole) { Menace.Remove(p.OwnerClientId); continue; }
                float d = Vector3.Distance(Flat(p.transform.position), cpos);
                if (d < cfg.presenceRange) anyNear = true;
                Menace.TryGetValue(p.OwnerClientId, out float m);
                float gain = 0f;
                if (c.IsChasing(p.OwnerClientId)) gain += cfg.menaceChasePerSecond;
                gain += cfg.menaceProximityPerSecond * Mathf.Clamp01(1f - d / cfg.menaceProximityRange);
                m = gain > 0f ? m + gain * dt : m - cfg.menaceDecayPerSecond * dt;
                m = Mathf.Clamp(m, 0f, cfg.menaceMax);
                Menace[p.OwnerClientId] = m;
                maxMenace = Mathf.Max(maxMenace, m);
            }
            if (anyNear) m_LastPresence = Time.time;
            if (grace || !cfg.directorEnabled) return;

            if (Phase == Mood.Relax)
            {
                // El respiro termina por tiempo; la tensión ya bajó sola mientras tanto.
                if (Time.time >= PhaseEndsAt)
                {
                    Phase = Mood.Hunt;
                    m_LastPresence = Time.time;
                    m_NextHint = Time.time + cfg.hintIntervalSeconds * 0.5f;
                    LastHint = "fin del respiro";
                }
                return;
            }

            // Pico de tensión: alguien llenó el medidor. La alejamos.
            if (maxMenace >= cfg.menaceMax)
            {
                Phase = Mood.Relax;
                float secs = Mathf.Lerp(cfg.relaxMinSeconds, cfg.relaxMaxSeconds, (float)m_Rng.NextDouble());
                PhaseEndsAt = Time.time + secs;
                var far = FarPoint(cpos);
                c.DirectorRetreat(far, secs);
                LastHint = $"respiro {secs:0}s, se va lejos";
                // Que el medidor no vuelva a disparar apenas termine.
                var keys = new List<ulong>(Menace.Keys);
                foreach (var k in keys) Menace[k] = Mathf.Min(Menace[k], cfg.menaceMax * 0.6f);
                return;
            }

            // Pistas: sólo si anda sin rumbo, y más seguido si hace mucho que nadie la ve.
            bool bored = BoredFor > cfg.boredSeconds;
            if (Time.time < m_NextHint && !bored) return;
            if (!c.WantsHint) return;
            m_NextHint = Time.time + cfg.hintIntervalSeconds * (0.75f + 0.5f * (float)m_Rng.NextDouble());

            var target = PickTarget();
            if (target == null) return;
            // Cuanto más aburrida, más precisa la pista.
            float k01 = Mathf.Clamp01(BoredFor / (cfg.boredSeconds * 2f));
            float radius = Mathf.Lerp(cfg.hintRadiusMax, cfg.hintRadiusMin, k01);
            float a = (float)m_Rng.NextDouble() * Mathf.PI * 2f;
            float r = radius * (0.4f + 0.6f * (float)m_Rng.NextDouble());
            var center = target.transform.position + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
            var cell = ZoneLayout.WorldToCell(center);
            if (!ZoneLayout.Walkable(cell.x, cell.y, 0)) cell = ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(target.transform.position), Mathf.CeilToInt(radius / ZoneLayout.CellSize), m_Rng);
            center = ZoneLayout.CellCenter(cell);
            if (target.OwnerClientId == m_LastTarget) m_TargetStreak++; else m_TargetStreak = 0;
            m_LastTarget = target.OwnerClientId;
            LastHintCenter = center;
            LastHintRadius = radius;
            LastHint = $"pista: zona de {target.DisplayName} (radio {radius:0} m{(bored ? ", aburrida" : "")})";
            c.DirectorHint(center, radius);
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
                if (m_LastNoise.TryGetValue(p.OwnerClientId, out float t))
                    score += cfg.hintPreferNoise * Mathf.Clamp01(1f - (Time.time - t) / 20f);
                float nearest = 30f;
                foreach (var o in SenalPlayer.All)
                {
                    if (o == p || !o.Alive.Value || o.IsOperatorRole) continue;
                    nearest = Mathf.Min(nearest, Vector3.Distance(o.transform.position, p.transform.position));
                }
                score += cfg.hintPreferAlone * Mathf.Clamp01(nearest / 20f);
                Menace.TryGetValue(p.OwnerClientId, out float m);
                score -= cfg.hintAvoidMenace * m / cfg.menaceMax;
                if (p.OwnerClientId == m_LastTarget) score -= cfg.hintRepeatPenalty * (1 + m_TargetStreak);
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
                var cell = ZoneLayout.RandomWalkableNear(ZoneLayout.WorldToCell(from), 40, m_Rng);
                var pos = ZoneLayout.CellCenter(cell);
                float minD = 999f;
                foreach (var p in SenalPlayer.All)
                    if (p.Alive.Value && !p.IsOperatorRole) minD = Mathf.Min(minD, Vector3.Distance(Flat(p.transform.position), pos));
                if (minD > bestD) { bestD = minD; best = pos; }
                if (minD >= Cfg.relaxMinDistance && i > 10) break;
            }
            return best;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }
}

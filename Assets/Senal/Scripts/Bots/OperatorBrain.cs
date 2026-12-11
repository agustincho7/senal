using System.Linq;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Operador automático (corre en el host). Lo usan los bots que toman la consola y el banco de pruebas.
    /// Imita a una persona en el búnker: cada tanto marca la pieza que tiene más cerca algún compañero
    /// (no siempre la mejor), abre puertas que frenan a alguien, a veces cierra una en la cara de la
    /// criatura, tarda en escribir el código que le dictan y a veces se equivoca. Cuando algo rasca
    /// una compuerta, "escucha" de qué lado viene con error y cierra esa (o apaga todo).
    /// </summary>
    public class OperatorBrain
    {
        readonly System.Random m_Rng;
        float m_NextMark, m_CodeAt = -1f, m_NextDoor, m_RaidReactAt = -1f;
        int m_Code = -1, m_RaidSideSeen = -1;
        bool m_RaidHandled;

        public int Marks, DoorMoves, WrongCodes, RaidGuesses, RaidRightGuesses, RaidSilences;
        /// <summary>Probabilidad de escuchar bien de qué lado rasca.</summary>
        public float HearingSkill = 0.75f;

        static SenalConfig Cfg => SenalConfig.Get;
        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
        static float Dist(Vector3 a, Vector3 b) => Vector3.Distance(Flat(a), Flat(b));
        float R(float a, float b) => a + (float)m_Rng.NextDouble() * (b - a);

        public OperatorBrain(System.Random rng)
        {
            m_Rng = rng;
            m_NextMark = Time.time + R(8f, 18f);
        }

        public void Tick(GameState gs)
        {
            if (gs == null || !gs.IsNight || !gs.NeedsOperator.Value) return;
            GameState.BotOperatorCall = true;
            try { Think(gs); }
            finally { GameState.BotOperatorCall = false; }
        }

        void Think(GameState gs)
        {
            var cr = CreatureAI.Instance;
            DefendBunker(gs, cr);
            if (gs.BunkerSealed) return; // incomunicado: no ve ni habla

            if (Time.time >= m_NextMark)
            {
                m_NextMark = Time.time + R(Cfg.benchOperatorMarkMin, Cfg.benchOperatorMarkMax);
                var field = SenalPlayer.All.Where(p => p.Alive.Value && !p.IsOperatorRole).ToList();
                var cand = Enumerable.Range(0, gs.Pieces.Count)
                    .Where(i => gs.Pieces[i].state == PieceState.OnGround && !gs.IsRevealed(i)).ToList();
                if (field.Count > 0 && cand.Count > 0)
                {
                    int pick = m_Rng.NextDouble() < 0.65
                        ? cand.OrderBy(i => field.Min(p => Dist(p.transform.position, gs.Pieces[i].position))).First()
                        : cand[m_Rng.Next(cand.Count)];
                    gs.MarkPieceRpc(pick);
                    Marks++;
                }
            }
            if (Time.time >= m_NextDoor)
            {
                m_NextDoor = Time.time + 1f;
                var field = SenalPlayer.All.Where(p => p.Alive.Value && !p.IsOperatorRole && p.HiddenIn.Value < 0).ToList();
                var doors = ZoneLayout.Doors;
                for (int d = 0; d < doors.Length; d++)
                {
                    var dp = ZoneLayout.CellCenter(doors[d]);
                    float dCr = cr != null ? Dist(cr.transform.position, dp) : 999f;
                    if (gs.IsDoorClosed(d))
                    {
                        if (dCr > 12f && field.Any(p => Dist(p.transform.position, dp) < 7f) && m_Rng.NextDouble() < 0.4)
                        { gs.ToggleDoorRpc(d); DoorMoves++; }
                    }
                    else if (cr != null && cr.CurrentState.Value == CreatureAI.State.Chase)
                    {
                        var t = SenalPlayer.Find(cr.ChaseTarget);
                        if (t == null) continue;
                        float ct = Dist(cr.transform.position, t.transform.position);
                        if (dCr < 7f && dCr < ct && Dist(t.transform.position, dp) < ct && Dist(t.transform.position, dp) > 2f && m_Rng.NextDouble() < 0.3)
                        { gs.ToggleDoorRpc(d); DoorMoves++; }
                    }
                }
            }
            int pending = gs.BenchPendingCode;
            if (pending >= 0 && pending != m_Code) { m_Code = pending; m_CodeAt = Time.time + R(4f, 10f); }
            if (pending >= 0 && m_CodeAt > 0f && Time.time >= m_CodeAt)
            {
                bool typo = m_Rng.NextDouble() < 0.1;
                gs.ConfirmCodeRpc(typo ? pending + 1 : pending);
                if (typo) { WrongCodes++; m_Code = -1; }
                m_CodeAt = -1f;
            }
        }

        void DefendBunker(GameState gs, CreatureAI cr)
        {
            int side = cr != null && cr.RaidAtHatch ? cr.RaidSide : -1;
            if (side < 0)
            {
                // Pasó el peligro: vuelve a abrir y prender todo.
                m_RaidHandled = false; m_RaidSideSeen = -1; m_RaidReactAt = -1f;
                if (gs.HatchClosed.Value >= 0 && (cr == null || !cr.RaidActive)) gs.SetHatchRpc(-1);
                if (gs.BunkerSilent.Value && (cr == null || !cr.RaidActive)) gs.SetSilentRpc(false);
                return;
            }
            if (side != m_RaidSideSeen)
            {
                // Empezó a rascar (o se cambió de lado): tarda un poco en darse cuenta.
                m_RaidSideSeen = side;
                m_RaidHandled = false;
                m_RaidReactAt = Time.time + R(1.5f, 4f);
            }
            if (m_RaidHandled || Time.time < m_RaidReactAt) return;
            m_RaidHandled = true;
            if (gs.BunkerSilent.Value) return; // ya está en silencio: se queda quieto
            if (m_Rng.NextDouble() < 0.15) { gs.SetSilentRpc(true); RaidSilences++; return; }
            bool right = m_Rng.NextDouble() < HearingSkill;
            int guess = right ? side : 1 - side;
            RaidGuesses++;
            if (right) RaidRightGuesses++;
            gs.SetHatchRpc(guess);
            // Si se equivocó, a veces se da cuenta (los rasguños siguen igual de fuerte) y corrige.
            if (!right && m_Rng.NextDouble() < 0.5) { m_RaidHandled = false; m_RaidReactAt = Time.time + R(3f, 6f); m_RaidSideSeen = side; HearingSkill = Mathf.Min(0.95f, HearingSkill + 0.1f); }
        }
    }
}

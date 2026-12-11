using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Banco de pruebas de la IA, como en un estudio: corre partidas sólo con bots, aceleradas,
    /// con semillas, más escenarios guiados con APROBADO/FALLA. Deja un reporte en Builds\Logs.
    ///
    ///   Senal.exe -batchmode -nographics -senal-host -senal-aitest
    ///       [-scenario todos|partida|armario|sirena|escape|busqueda|respiro|presion]
    ///       [-seed 1] [-runs 3] [-bots 3] [-minutes 5] [-speed 8]
    /// </summary>
    public class AiTestBench : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-senal-aitest") < 0) return;
            new GameObject("BancoDePruebasIA").AddComponent<AiTestBench>();
        }

        static string Arg(string name, string def)
        {
            var a = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(a, name);
            return i >= 0 && i + 1 < a.Length ? a[i + 1] : def;
        }

        readonly StringBuilder m_Report = new StringBuilder();
        readonly List<(string name, bool? pass, string detail)> m_Results = new List<(string, bool?, string)>();
        GameState Gs => GameState.Instance;
        CreatureAI Cr => CreatureAI.Instance;
        static SenalConfig Cfg => SenalConfig.Get;
        int m_Seed;

        void Line(string s)
        {
            m_Report.AppendLine(s);
            Debug.Log("[IA] " + s);
        }

        void Result(string name, bool? pass, string detail)
        {
            m_Results.Add((name, pass, detail));
            Line($"==> {(pass == null ? "NO APLICA" : pass.Value ? "APROBADO" : "FALLA")}  {name}: {detail}");
        }

        IEnumerator Start()
        {
            float t = Time.realtimeSinceStartup + 15f;
            while ((Gs == null || SenalPlayer.Local == null) && Time.realtimeSinceStartup < t) yield return null;
            if (Gs == null) { Debug.LogError("[IA] No apareció el GameState."); Application.Quit(1); yield break; }

            string scenario = Arg("-scenario", "todos").ToLowerInvariant();
            m_Seed = int.Parse(Arg("-seed", "1"));
            int runs = int.Parse(Arg("-runs", "3"));
            int bots = Mathf.Clamp(int.Parse(Arg("-bots", "3")), 1, 3);
            float minutes = float.Parse(Arg("-minutes", "5"), System.Globalization.CultureInfo.InvariantCulture);
            float speed = float.Parse(Arg("-speed", "8"), System.Globalization.CultureInfo.InvariantCulture);
            Time.timeScale = speed;
            Cfg.maxBots = Mathf.Max(Cfg.maxBots, 3);
            string overrides = ApplyOverrides(Arg("-cfg", ""));

            Line($"BANCO DE PRUEBAS DE LA IA · {System.DateTime.Now:yyyy-MM-dd HH:mm} · escenario {scenario} · semilla {m_Seed} · velocidad x{speed}");
            if (overrides.Length > 0) Line("Variante de configuración: " + overrides);
            Line(new string('=', 90));
            Gs.ClaimOperatorRpc(true);
            Campaign.AllSkills = true; // los escenarios prueban cada conducta sin importar la noche
            yield return null;

            var wanted = new HashSet<string>(scenario.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            var skip = new HashSet<string>(Arg("-skip", "").ToLowerInvariant().Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
            bool all = wanted.Contains("todos");
            foreach (var sc in Scenarios)
                if ((all || wanted.Contains(sc.key)) && !skip.Contains(sc.key))
                    yield return Scenario(sc.title, sc.run(this));
            if ((all || wanted.Contains("partida")) && !skip.Contains("partida"))
            {
                var list = new List<RunMetrics>();
                for (int r = 0; r < runs; r++)
                {
                    var m = new RunMetrics();
                    yield return FreeRun(m_Seed + r, bots, minutes, m);
                    list.Add(m);
                }
                Aggregate(list);
            }

            Line(new string('=', 90));
            int pass = m_Results.Count(r => r.pass == true), fail = m_Results.Count(r => r.pass == false);
            Line($"RESUMEN: {pass} aprobados, {fail} fallas, {m_Results.Count - pass - fail} no aplican");
            foreach (var r in m_Results) Line($"  {(r.pass == null ? "N/A " : r.pass.Value ? "OK  " : "FALLA")} {r.name}");
            try
            {
                Directory.CreateDirectory(CreatureLog.Folder);
                var file = Path.Combine(CreatureLog.Folder, $"pruebas_ia_{System.DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt");
                File.WriteAllText(file, m_Report.ToString(), new UTF8Encoding(false));
                Debug.Log("[IA] Reporte: " + file);
            }
            catch (System.Exception e) { Debug.LogWarning("[IA] No se pudo guardar el reporte: " + e.Message); }
            WriteSummary(Arg("-summary", ""));
            Time.timeScale = 1f;
            Debug.Log("[IA] Fin.");
            Application.Quit(fail > 0 ? 2 : 0);
        }

        // ================= registro de escenarios =================
        // Para agregar uno: escribí un IEnumerator que termine llamando a Result(...) y sumalo acá.
        // Para sacarlo (por ejemplo si se quitan las sirenas): borrá su línea, o corré con -skip sirena.
        static readonly (string key, string title, System.Func<AiTestBench, IEnumerator> run)[] Scenarios =
        {
            ("armario",  "Armario repetido: lo revisa",                 b => b.ScLocker()),
            ("sirena",   "Abuso de sirena: deja de responder",          b => b.ScSiren()),
            ("escape",   "Escape por la misma ruta: la patrulla",       b => b.ScEscapeRoute()),
            ("busqueda", "Pierde el rastro: busca en la zona correcta", b => b.ScSearch()),
            ("respiro",  "Respiro después de una persecución",          b => b.ScRelax()),
            ("presion",  "Reparte la presión entre jugadores",          b => b.ScPressure()),
            ("escondite","Escondite sin ser visto: la criatura duda",   b => b.ScHideDoubt()),
            ("bunker",   "Ataque al búnker: se defiende y se releva",   b => b.ScBunker()),
            ("campana",  "Campaña: recuerda entre noches, reinicia al perder", b => b.ScCampaign()),
        };

        /// <summary>-cfg "creatureWanderSpeed=2.2,hearingThreshold=0.05": cambia campos de SenalConfig para esta corrida.</summary>
        static string ApplyOverrides(string spec)
        {
            var applied = new List<string>();
            foreach (var part in spec.Split(new[] { ',', ';' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length != 2) continue;
                var f = typeof(SenalConfig).GetField(kv[0].Trim());
                if (f == null) { Debug.LogWarning("[IA] Parámetro desconocido: " + kv[0]); continue; }
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                object v = f.FieldType == typeof(float) ? float.Parse(kv[1], inv)
                         : f.FieldType == typeof(int) ? int.Parse(kv[1], inv)
                         : f.FieldType == typeof(bool) ? (object)bool.Parse(kv[1]) : null;
                if (v == null) { Debug.LogWarning("[IA] Tipo no soportado: " + kv[0]); continue; }
                f.SetValue(Cfg, v);
                applied.Add($"{f.Name}={kv[1]}");
            }
            return string.Join(", ", applied);
        }

        // Métricas en formato clave=valor para que el script compare corridas.
        readonly Dictionary<string, float> m_Metrics = new Dictionary<string, float>();

        void WriteSummary(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var sb = new StringBuilder();
            sb.AppendLine("seed=" + m_Seed);
            foreach (var r in m_Results) sb.AppendLine($"result.{r.name}={(r.pass == null ? "na" : r.pass.Value ? "pass" : "fail")}");
            foreach (var kv in m_Metrics) sb.AppendLine($"metric.{kv.Key}={kv.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
            try { File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false)); }
            catch (System.Exception e) { Debug.LogWarning("[IA] No se pudo escribir el resumen: " + e.Message); }
        }

        IEnumerator Scenario(string title, IEnumerator body)
        {
            Line("");
            Line("### " + title);
            yield return body;
        }

        // ================= preparación =================
        IEnumerator NewNight(int seed, int bots, float grace, bool needsOperator = false, int night = 0)
        {
            if (Gs.IsNight) Gs.BenchEndNight("FIN DEL ESCENARIO");
            yield return null;
            if (Gs.CurrentPhase.Value != Phase.Lobby) Gs.ReturnToLobby();
            yield return null;
            Gs.BenchResetCampaign(night);
            Cfg.nightEventsEnabled = false; // escenarios repetibles; las partidas libres los vuelven a prender
            yield return null;
            Gs.ClaimOperatorRpc(true); // si el Operador murió en un escenario anterior, lo retoma el host
            yield return null;
            while (BotManager.Count < bots) { BotManager.Add(); yield return null; }
            while (BotManager.Count > bots) { BotManager.Remove(); yield return null; }
            SenalRandom.Seed(seed);
            Cfg.fieldNeedsOperator = needsOperator;
            Cfg.creatureGraceSeconds = grace;
            Cfg.firstFuseDelay = 99999f;
            foreach (var b in Bots())
            {
                b.BenchImmortal = false;
                var bb = b.GetComponent<BotBrain>();
                bb.Puppet = false; bb.IgnorePieces = false; bb.HideChanceOverride = -1f; bb.Halt();
            }
            Gs.StartNightRpc();
            float t = Time.time + 5f;
            while ((!Gs.IsNight || Cr == null) && Time.time < t) yield return null;
            yield return new WaitForSeconds(0.5f);
        }

        static List<SenalPlayer> Bots() => SenalPlayer.All.Where(p => p.IsBot).ToList();
        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
        static float Dist(Vector3 a, Vector3 b) => Vector3.Distance(Flat(a), Flat(b));

        void Park(SenalPlayer p) => p.TeleportOwnerRpc(ZoneLayout.BunkerOrigin + new Vector3(4f, 0.1f, 4f), 0f);
        void Put(SenalPlayer p, Vector3 pos) => p.TeleportOwnerRpc(Flat(pos) + Vector3.up * 0.1f, 0f);

        void KeepPower()
        {
            Gs.Power.Value = 100f;
            Gs.BlownFuses.Value = 0;
        }

        static List<Vector3> WalkableCells()
        {
            var l = new List<Vector3>();
            for (int y = 0; y < ZoneLayout.Height; y++)
                for (int x = 0; x < ZoneLayout.Width; x++)
                    if (ZoneLayout.Walkable(x, y, 0) && ZoneLayout.InZone(ZoneLayout.CellCenter(x, y))) l.Add(ZoneLayout.CellCenter(x, y));
            return l;
        }

        /// <summary>Distancias "de geografía" (lejos/cerca en el mapa) escaladas al tamaño del mapa.
        /// Las de percepción (lo que la criatura ve u oye) quedan en metros fijos.</summary>
        static float S(float meters) => ZoneLayout.Scaled(meters);

        static Vector3 CellAtDistance(Vector3 from, float min, float max, System.Random rng)
        {
            var c = WalkableCells().Where(p => { float d = Dist(p, from); return d >= min && d <= max; }).ToList();
            return c.Count > 0 ? c[rng.Next(c.Count)] : from;
        }

        static int PathLen(Vector3 a, Vector3 b)
        {
            var path = new List<Vector2Int>();
            return ZoneLayout.FindPath(ZoneLayout.WorldToCell(a), ZoneLayout.WorldToCell(b), 0, path) ? path.Count : 999;
        }

        // ================= escenarios =================
        IEnumerator ScLocker()
        {
            yield return NewNight(m_Seed, 1, 0f);
            var rng = new System.Random(m_Seed);
            var bot = Bots()[0];
            bot.GetComponent<BotBrain>().Puppet = true;
            var mStart = ZoneLayout.CellCenter(ZoneLayout.Find('M'));
            int L = Enumerable.Range(0, ZoneLayout.Lockers.Count).OrderByDescending(i => Dist(ZoneLayout.LockerFront(i), mStart)).First();
            var front = ZoneLayout.LockerFront(L);
            Line($"Armario elegido: {L + 1}. El bot se esconde 3 veces sin que la criatura lo vea.");
            for (int k = 0; k < 3; k++)
            {
                Cr.BenchPlace(CellAtDistance(front, S(35f), S(70f), rng));
                Put(bot, front);
                yield return new WaitForSeconds(0.3f);
                Gs.EnterLocker(bot, L);
                yield return new WaitForSeconds(3f);
                Gs.ExitLocker(bot);
                yield return new WaitForSeconds(1f);
            }
            var d = Cr.Director;
            Line($"Aprendido hasta acá: {string.Join(" | ", d.LearnLog)}");
            Put(bot, front);
            yield return new WaitForSeconds(0.3f);
            Gs.EnterLocker(bot, L);
            bot.HoldingBreath.Value = true; // aguanta siempre: no la puede oír
            Cr.BenchPlace(CellAtDistance(front, S(35f), S(70f), rng));
            float t0 = Time.time, found = -1f;
            string how = "";
            while (Time.time - t0 < 180f && found < 0f)
            {
                if (Cr != null && Cr.CheckingLocker == L) { found = Time.time - t0; how = Cr.SearchInfo; }
                yield return null;
            }
            bool learned = d.Knows(CreatureDirector.Skill.LockerSearch) && d.Knows(CreatureDirector.Skill.FavoriteLocker);
            Result("Armario repetido", learned && found >= 0f,
                found >= 0f ? $"fue a revisar el armario {L + 1} a los {found:0} s ({how}); aprendió {d.Learned.Count} contramedidas"
                            : $"no revisó el armario en 180 s; aprendió: {string.Join(", ", d.Learned)}");
        }

        IEnumerator ScSiren()
        {
            yield return NewNight(m_Seed + 10, 1, 0f);
            var rng = new System.Random(m_Seed + 10);
            var bot = Bots()[0];
            bot.GetComponent<BotBrain>().Puppet = true;
            Park(bot);
            var siren = ZoneLayout.CellCenter(ZoneLayout.Sirens[0]);
            var resp = new List<bool>();
            for (int k = 0; k < 10; k++)
            {
                while (Gs.ActiveSiren.Value >= 0) yield return null;
                yield return new WaitForSeconds(1f);
                KeepPower();
                Cr.BenchPlace(CellAtDistance(siren, 16f, 22f, rng));
                yield return new WaitForSeconds(1f);
                Gs.SirenRpc(0);
                float t0 = Time.time; bool r = false;
                while (Time.time - t0 < 5f)
                {
                    var st = Cr.CurrentState.Value;
                    if ((st == CreatureAI.State.Investigate || st == CreatureAI.State.Search || st == CreatureAI.State.Ambush) && Dist(Cr.Goal, siren) < 14f) r = true;
                    yield return null;
                }
                resp.Add(r);
            }
            int first = resp.Take(3).Count(x => x), last = resp.Skip(6).Count(x => x);
            Line("Respuestas a la sirena (1 = fue): " + string.Join(" ", resp.Select(x => x ? "1" : "0")));
            float firstRate = first / 3f, lastRate = last / 4f;
            Result("Abuso de sirena", firstRate >= 0.66f && lastRate <= firstRate - 0.3f,
                $"primeras 3: fue {first} veces · últimas 4: fue {last} veces");
        }

        IEnumerator ScEscapeRoute()
        {
            yield return NewNight(m_Seed + 20, 1, 0f);
            var rng = new System.Random(m_Seed + 20);
            var bot = Bots()[0];
            bot.GetComponent<BotBrain>().Puppet = true;
            bot.BenchImmortal = true; // si la atrapa, termina la noche y el escenario no puede seguir
            var mStart = ZoneLayout.CellCenter(ZoneLayout.Find('M'));
            var E = CellAtDistance(mStart, S(25f), S(60f), rng);
            Line($"Ruta de escape: celda {ZoneLayout.WorldToCell(E)}. Se le escapan 3 veces ahí.");
            int escapes0 = Cr.Director.Escapes;
            for (int k = 0; k < 7 && Cr.Director.Escapes - escapes0 < 3; k++)
            {
                while (Cr.Director.Relaxing) yield return null; // en el respiro no persigue
                Put(bot, E);
                Cr.BenchPlace(CellAtDistance(E, 6f, 9f, rng));
                yield return new WaitForSeconds(0.3f);
                Cr.BenchChase(bot);
                yield return new WaitForSeconds(0.6f);
                Park(bot); // desaparece: la criatura llega y no encuentra nada
                float t0 = Time.time;
                while (Time.time - t0 < 12f && Cr.CurrentState.Value == CreatureAI.State.Chase) yield return null;
                yield return new WaitForSeconds(2f);
            }
            var d = Cr.Director;
            int esc = d.Escapes - escapes0;
            // Medición: ¿pasa más tiempo cerca de E que lo esperable al azar?
            var cells = WalkableCells();
            float baseline = cells.Count(c => Dist(c, E) < 10f) / (float)cells.Count;
            Cr.BenchPlace(CellAtDistance(E, S(30f), S(80f), rng));
            int near = 0, samples = 0, patrols = 0; string lastInfo = "";
            float tm = Time.time;
            while (Time.time - tm < 200f)
            {
                yield return new WaitForSeconds(1f);
                samples++;
                if (Dist(Cr.transform.position, E) < 10f) near++;
                if (Cr.SearchInfo != lastInfo) { if (Cr.SearchInfo.StartsWith("patrulla")) patrols++; lastInfo = Cr.SearchInfo; }
            }
            float frac = near / (float)Mathf.Max(1, samples);
            float ratio = frac / Mathf.Max(0.01f, baseline);
            Result("Escape por la misma ruta", esc >= 3 && d.Knows(CreatureDirector.Skill.PatrolEscapes) && (ratio >= 1.5f || patrols >= 2),
                $"escapes registrados {esc} · patrullas a rutas de escape {patrols} · tiempo cerca de la ruta {frac:P0} (al azar sería {baseline:P0}, x{ratio:0.0})");
        }

        IEnumerator ScSearch()
        {
            // El bot huye corriendo (hace ruido) hasta un punto M1, después camina en silencio
            // hasta un escondite B cerca. La criatura pierde el rastro en M1 y tiene que deducir la zona.
            int applicable = 0, ok = 0;
            var det = new List<string>();
            var errs = new List<float>();
            for (int attempt = 0; attempt < 5; attempt++)
            {
                yield return NewNight(m_Seed + 30 + attempt, 1, 0f);
                var rng = new System.Random(m_Seed + 30 + attempt);
                var bot = Bots()[0];
                var bb = bot.GetComponent<BotBrain>();
                bb.Puppet = true;
                bot.BenchImmortal = true;
                var cells = WalkableCells();
                Vector3 A = default, M1 = default, B = default, C = default; bool found = false;
                for (int tries = 0; tries < 400 && !found; tries++)
                {
                    A = cells[rng.Next(cells.Count)];
                    var m1s = cells.Where(c => { float dd = Dist(c, A); return dd >= 15f && dd <= 24f && PathLen(A, c) <= 9; }).ToList();
                    if (m1s.Count == 0) continue;
                    M1 = m1s[rng.Next(m1s.Count)];
                    var bs = cells.Where(c => { float dd = Dist(c, M1); return dd >= 6f && dd <= 12f && Dist(c, A) > Dist(M1, A) && PathLen(M1, c) <= 5; }).ToList();
                    if (bs.Count == 0) continue;
                    B = bs[rng.Next(bs.Count)];
                    var behind = cells.Where(c => { float dd = Dist(c, A); return dd >= 9f && dd <= 12f && Dist(c, M1) > Dist(A, M1) + 3f; }).ToList();
                    if (behind.Count == 0) continue;
                    C = behind[rng.Next(behind.Count)];
                    found = true;
                }
                if (!found) continue;
                Put(bot, A);
                Cr.BenchPlace(C);
                yield return new WaitForSeconds(0.3f);
                var predBefore = Cr.LastPredicted;
                Cr.BenchChase(bot);
                bb.Order(M1, true);
                float t0 = Time.time; bool caught = false;
                while (Time.time - t0 < 15f && !bb.HasArrived(1.2f))
                {
                    if (Dist(Cr.transform.position, bot.transform.position) < 2.5f) caught = true;
                    yield return null;
                }
                // Dobla una esquina y se mete en un escondite: desaparece de la vista de golpe
                // (como un jugador que corta camino por una puerta). En silencio y sin linterna.
                bot.FlashlightOn.Value = false;
                bb.Halt();
                Put(bot, B);
                yield return new WaitForSeconds(0.2f);
                bb.Halt();
                bot.FlashlightOn.Value = false;
                float tl = Time.time; bool lost = false;
                while (Time.time - tl < 15f && !lost && !caught)
                {
                    if (Dist(Cr.transform.position, bot.transform.position) < 2.5f) caught = true;
                    else if (Cr.CurrentState.Value != CreatureAI.State.Chase) lost = true;
                    yield return null;
                }
                float gap = Dist(Cr.transform.position, bot.transform.position);
                if (caught || !lost || gap < 7f)
                {
                    det.Add($"intento {attempt + 1}: {(caught ? "lo alcanzó antes de perderlo" : !lost ? "nunca le perdió el rastro" : $"lo perdió estando a {gap:0} m")} (no aplica)");
                    continue;
                }
                applicable++;
                bool predicted = Cr.LastPredicted != predBefore;
                float predErr = Dist(Cr.LastPredicted, B);
                if (predicted) errs.Add(predErr);
                float minD = 999f, ts = Time.time;
                while (Time.time - ts < 60f)
                {
                    minD = Mathf.Min(minD, Dist(Cr.transform.position, bot.transform.position));
                    if (minD < 5f) break;
                    yield return null;
                }
                bool success = minD < 5f;
                if (success) ok++;
                det.Add($"intento {attempt + 1}: lo perdió a {gap:0} m · {(predicted ? $"estimó la zona a {predErr:0} m del escondite" : "no hizo estimación")} · {(success ? $"lo encontró en {Time.time - ts:0} s" : $"no lo encontró en 60 s (lo más cerca: {minD:0} m)")}");
            }
            foreach (var l in det) Line("  " + l);
            Result("Búsqueda tras perder el rastro", applicable == 0 ? (bool?)null : ok * 2 >= applicable,
                $"lo encontró en {ok} de {applicable} búsquedas{(errs.Count > 0 ? $" · error de estimación promedio {errs.Average():0} m" : "")}");
        }

        IEnumerator ScRelax()
        {
            yield return NewNight(m_Seed + 40, 1, 0f);
            var rng = new System.Random(m_Seed + 40);
            var bot = Bots()[0];
            var bb = bot.GetComponent<BotBrain>();
            bb.HideChanceOverride = 0f; bb.IgnorePieces = true;
            bot.BenchImmortal = true;
            Cr.BenchPlace(CellAtDistance(bot.transform.position, 6f, 9f, rng));
            yield return new WaitForSeconds(0.3f);
            Cr.BenchChase(bot);
            var d = Cr.Director;
            int r0 = d.RelaxCount;
            float t0 = Time.time, relaxAt = -1f;
            while (Time.time - t0 < 60f && relaxAt < 0f) { if (d.RelaxCount > r0) relaxAt = Time.time - t0; yield return null; }
            if (relaxAt < 0f) { Result("Respiro después de persecución", false, "en 60 s de persecución el Director no dio respiro"); yield break; }
            yield return new WaitForSeconds(2f);
            bool retreat = Cr.CurrentState.Value == CreatureAI.State.Retreat;
            float away = 0f, tw = Time.time;
            while (Time.time - tw < 18f) { away = Mathf.Max(away, Dist(Cr.transform.position, bot.transform.position)); yield return null; }
            // ¿Termina la calma y vuelve?
            float tc = Time.time, back = -1f;
            while (Time.time - tc < 120f && back < 0f)
            {
                if (!d.Relaxing && Dist(Cr.transform.position, bot.transform.position) < 12f) back = Time.time - tc;
                yield return null;
            }
            Result("Respiro después de persecución", retreat && away >= 15f,
                $"respiro a los {relaxAt:0} s de persecución · se alejó ({(retreat ? "sí" : "no")}) hasta {away:0} m · {(back >= 0f ? $"volvió a acercarse {back + 20f:0} s después del pico" : "no volvió a acercarse en 2 min")}");
        }

        IEnumerator ScPressure()
        {
            yield return NewNight(m_Seed + 50, 3, 5f);
            foreach (var b in Bots())
            {
                b.BenchImmortal = true;
                b.GetComponent<BotBrain>().IgnorePieces = true;
            }
            var m = new RunMetrics();
            yield return Measure(m, 300f);
            var shares = m.PressureShares();
            string txt = string.Join(" · ", shares.Select(kv => $"{kv.Key} {kv.Value:P0} (perseguido {m.ChaseByPlayer.GetValueOrDefault(kv.Key):0} s, pistas {m.HintsByPlayer.GetValueOrDefault(kv.Key)})"));
            bool pass = shares.Count >= 2 && shares.Values.Max() <= 0.6f && shares.Values.Count(v => v >= 0.15f) >= 2;
            Result("Reparto de presión", pass, txt.Length > 0 ? txt : "la criatura no presionó a nadie");
        }

        IEnumerator ScHideDoubt()
        {
            yield return NewNight(m_Seed + 60, 1, 0f);
            var rng = new System.Random(m_Seed + 60);
            var bot = Bots()[0];
            bot.BenchImmortal = true;
            bot.GetComponent<BotBrain>().Puppet = true;
            float rad = ZoneLayout.Scaled(Cfg.hideSearchRadius);
            var spots = Enumerable.Range(0, ZoneLayout.Lockers.Count)
                .Where(i => Enumerable.Range(0, ZoneLayout.Lockers.Count).Count(j => j != i && Dist(ZoneLayout.LockerFront(i), ZoneLayout.LockerFront(j)) < rad) >= 2).ToList();
            int trials = 10, found = 0, candSum = 0;
            var kinds = new List<string>();
            for (int k = 0; k < trials && spots.Count > 0; k++)
            {
                int L = spots[rng.Next(spots.Count)];
                var front = ZoneLayout.LockerFront(L);
                Put(bot, front);
                yield return new WaitForSeconds(0.3f);
                Cr.BenchPlace(CellAtDistance(front, S(25f), S(40f), rng)); // lejos: no lo ve entrar
                yield return null;
                Gs.EnterLocker(bot, L);
                bot.HoldingBreath.Value = true;
                Cr.BenchPlace(CellAtDistance(front, S(4f), S(8f), rng));
                yield return null;
                var guess = front + new Vector3((float)rng.NextDouble() * 4f - 2f, 0f, (float)rng.NextDouble() * 4f - 2f);
                Cr.BenchLostNear(guess);
                candSum += Cr.LastHideCandidates;
                float t0 = Time.time; bool hit = false;
                while (Time.time - t0 < 30f && !hit)
                {
                    if (Cr.CheckingLocker == L) hit = true;
                    yield return null;
                }
                if (hit) found++;
                kinds.Add($"{ZoneLayout.HideName(L)}:{(hit ? "lo encontró" : "no")}");
                bot.HoldingBreath.Value = false;
                Gs.ExitLocker(bot);
                yield return new WaitForSeconds(0.5f);
            }
            float rate = found / (float)Mathf.Max(1, trials);
            float avg = candSum / (float)Mathf.Max(1, trials);
            m_Metrics["escondite_encontrado_pct"] = rate;
            Line("  " + string.Join(" · ", kinds));
            Result("Escondite sin ser visto", spots.Count == 0 ? (bool?)null : rate >= 0.15f && rate <= 0.85f && avg >= 1.8f,
                $"de {trials} veces lo encontró {found} ({rate:P0}); revisó {avg:0.0} escondites en promedio de los que había cerca (ni siempre ni nunca = hay incertidumbre)");
        }

        IEnumerator ScBunker()
        {
            float calm = Cfg.raidCalmChancePerSecond, noise = Cfg.raidOperatorNoiseThreshold;
            Cfg.raidCalmChancePerSecond = 0f; Cfg.raidOperatorNoiseThreshold = 9999f; // sólo los ataques que manda el escenario
            yield return NewNight(m_Seed + 70, 2, 0f, needsOperator: true);
            var bots = Bots();
            foreach (var b in bots) { b.BenchImmortal = true; var bb = b.GetComponent<BotBrain>(); bb.Puppet = true; bb.Halt(); }
            var host = SenalPlayer.Local;
            var sCell = ZoneLayout.CellCenter(ZoneLayout.Find('S'));
            string log = "";
            bool repelled = false, lured = false, killed = false, retaken = false;
            if (host == null || !host.IsOperatorRole) { Result("Ataque al búnker", null, "el host no quedó de Operador"); goto done; }

            for (int k = 0; k < 3; k++)
            {
                KeepPower();
                Gs.SetHatchRpc(-1); Gs.SetSilentRpc(false);
                Cr.BenchPlace(sCell + new Vector3(2f, 0f, 0f));
                yield return null;
                int rep0 = Cr.RaidsRepelled, lure0 = Cr.RaidLures, kill0 = Cr.RaidKills;
                Cr.BenchRaidNow();
                float t0 = Time.time;
                while (Time.time - t0 < 20f && !Cr.RaidAtHatch) yield return null;
                if (!Cr.RaidAtHatch) { log += $" ataque {k + 1}: nunca llegó a la compuerta ·"; continue; }
                if (k == 0) Gs.SetHatchRpc(Cr.RaidSide);                     // escucha bien y cierra esa
                else if (k == 1) NoiseSystem.Emit(bots[0].transform.position, 0.9f, NoiseKind.Voice, bots[0].Id); // el campo la llama
                t0 = Time.time;
                while (Time.time - t0 < 40f && Cr.RaidActive)
                {
                    if (k == 0 && Cr.RaidSide >= 0 && Gs.HatchClosed.Value != Cr.RaidSide) Gs.SetHatchRpc(Cr.RaidSide); // si se cambió de lado
                    yield return null;
                }
                if (k == 0) { repelled = Cr.RaidsRepelled > rep0; log += $" compuerta correcta: {(repelled ? "se fue" : "no se fue")} ·"; }
                if (k == 1) { lured = Cr.RaidLures > lure0; log += $" ruido del campo: {(lured ? "volvió al campo" : "no le hizo caso")} ·"; }
                if (k == 2) { killed = Cr.RaidKills > kill0 && !host.Alive.Value; log += $" sin defenderse: {(killed ? "mató al Operador" : "no lo mató")} ·"; }
                yield return new WaitForSeconds(1f);
            }
            if (killed)
            {
                foreach (var b in bots) b.GetComponent<BotBrain>().Puppet = false;
                float t0 = Time.time;
                while (Time.time - t0 < 90f && !bots.Any(b => b.IsOperatorRole)) yield return null;
                var op = bots.FirstOrDefault(b => b.IsOperatorRole);
                retaken = op != null;
                log += retaken ? $" {op.DisplayName} volvió y tomó la consola a los {Time.time - t0:0} s" : " nadie tomó la consola en 90 s";
            }
            Result("Ataque al búnker", repelled && lured && killed && retaken, log.Trim(' ', '·'));
        done:
            Cfg.raidCalmChancePerSecond = calm; Cfg.raidOperatorNoiseThreshold = noise;
        }

        IEnumerator ScCampaign()
        {
            Campaign.AllSkills = false;
            yield return NewNight(m_Seed + 80, 1, 0f, needsOperator: true, night: 0);
            foreach (var b in Bots()) { b.BenchImmortal = true; b.GetComponent<BotBrain>().Puppet = true; Park(b); }
            var log = new List<string>();
            bool ok = true;
            void Check(bool c, string what) { log.Add((c ? "" : "FALLA: ") + what); ok &= c; }
            var d = Cr.Director;
            Check(Gs.MapIndex.Value == 0 && ZoneLayout.Current == 0, $"noche 1 en {ZoneLayout.MapNames[ZoneLayout.Current]}");
            for (int k = 0; k < 3; k++) d.RecordHide(0);
            for (int k = 0; k < 3; k++) { d.RecordDecoy(); yield return new WaitForSeconds(9f); }
            Check(d.Knows(CreatureDirector.Skill.IgnoreDecoys), "en la noche 1 aprende a ignorar señuelos");
            Check(!d.Knows(CreatureDirector.Skill.LockerSearch), "en la noche 1 todavía no revisa escondites aunque se escondan");
            Gs.BenchWinNight();
            yield return null;
            Check(Gs.CampaignNight.Value == 1 && Gs.Outcome.Value == 0, "al ganar pasa a la noche 2 con su transmisión");
            Gs.ReturnToLobby();
            yield return null; yield return null;
            Check(ZoneLayout.Current == 1 && ZoneLayout.FindAll('K').Count > 0, $"en el lobby ya está armada la {ZoneLayout.MapNames[ZoneLayout.Current]}");
            Gs.ClaimOperatorRpc(true);
            yield return null;
            Gs.StartNightRpc();
            float t = Time.time + 5f;
            while ((!Gs.IsNight || Cr == null) && Time.time < t) yield return null;
            Check(Cr != null && Cr.Director == d, "la criatura de la noche 2 es la misma (recuerda)");
            Check(Cr != null && Cr.Director.Knows(CreatureDirector.Skill.IgnoreDecoys), "sigue ignorando señuelos");
            Check(Cr != null && Cr.Director.Knows(CreatureDirector.Skill.LockerSearch), "ya revisa escondites: los vio esconderse la noche anterior");
            Gs.BenchEndNight("PERDIERON (banco)");
            yield return null;
            Check(Gs.CampaignNight.Value == 0 && Gs.Outcome.Value == -2 && CreatureDirector.Current == null, "al perder vuelve a la noche 1 y se olvida de todo");
            Campaign.AllSkills = true;
            Result("Campaña", ok, string.Join(" · ", log));
        }

        // ================= partidas libres =================
        IEnumerator FreeRun(int seed, int bots, float minutes, RunMetrics m)
        {
            int night = Mathf.Abs(seed) % Campaign.Count; // se alternan las noches de la campaña
            yield return NewNight(seed, bots, 40f, needsOperator: true, night: night);
            Cfg.nightEventsEnabled = true;
            Line("");
            Line($"### Partida libre · semilla {seed} · noche {night + 1} ({Campaign.Get(night).Name}) · {bots} bots · hasta {minutes:0} min");
            yield return Measure(m, minutes * 60f);
            m.Report(Line);
        }

        IEnumerator Measure(RunMetrics m, float seconds, bool simulateOperator = true)
        {
            simulateOperator &= Gs.NeedsOperator.Value;
            var opRng = SenalRandom.Make();
            m_Op = new OperatorBrain(opRng);
            int raids0 = Cr != null ? Cr.Raids : 0, rep0 = Cr != null ? Cr.RaidsRepelled : 0, kill0 = Cr != null ? Cr.RaidKills : 0, lure0 = Cr != null ? Cr.RaidLures : 0;
            float t0 = Time.time;
            var alive = new Dictionary<SenalPlayer, bool>();
            foreach (var p in SenalPlayer.All) if (!p.IsOperatorRole) alive[p] = true;
            Vector3 lastPos = Cr != null ? Cr.transform.position : Vector3.zero;
            float lastMoveT = Time.time, chaseStart = -1f;
            bool stuckFlag = false;
            var d = Cr != null ? Cr.Director : null;
            int hints0 = d != null ? d.HintCount : 0, relax0 = d != null ? d.RelaxCount : 0;
            int unst0 = Bots().Sum(b => b.GetComponent<BotBrain>().Unsticks);
            while (Time.time - t0 < seconds && Gs.IsNight && Cr != null)
            {
                float dt = Time.deltaTime, now = Time.time - t0;
                KeepPowerSoft();
                if (simulateOperator) OperatorTick(m);
                if (Cr != null) { m.Raids = Cr.Raids - raids0; m.RaidsRepelled = Cr.RaidsRepelled - rep0; m.RaidKills = Cr.RaidKills - kill0; m.RaidLures = Cr.RaidLures - lure0; }
                var st = Cr.CurrentState.Value;
                bool chasing = st == CreatureAI.State.Chase;
                if (chasing && chaseStart < 0f) { chaseStart = now; if (m.FirstContact < 0f) m.FirstContact = now; }
                if (!chasing && chaseStart >= 0f) { m.Chases.Add(now - chaseStart); chaseStart = -1f; }
                if (chasing)
                {
                    var tp = SenalPlayer.Find(Cr.ChaseTarget);
                    if (tp != null) m.ChaseByPlayer[tp.DisplayName] = m.ChaseByPlayer.GetValueOrDefault(tp.DisplayName) + dt;
                }
                foreach (var p in SenalPlayer.All)
                {
                    if (p.IsOperatorRole) continue;
                    if (d != null && d.Menace.TryGetValue(p.Id, out float mv)) m.MenaceByPlayer[p.DisplayName] = m.MenaceByPlayer.GetValueOrDefault(p.DisplayName) + mv * dt;
                    if (alive.TryGetValue(p, out bool was) && was && !p.Alive.Value) { m.Captures.Add($"{p.DisplayName} a los {now:0} s"); alive[p] = false; }
                }
                if (Dist(Cr.transform.position, lastPos) > 1f) { lastPos = Cr.transform.position; lastMoveT = Time.time; stuckFlag = false; }
                else if (Time.time - lastMoveT > 25f && !stuckFlag) { stuckFlag = true; m.Stuck.Add($"quieta 25 s en {ZoneLayout.WorldToCell(lastPos)} ({st}) a los {now:0} s"); }
                yield return null;
            }
            if (chaseStart >= 0f) m.Chases.Add(Time.time - t0 - chaseStart);
            m.Duration = Time.time - t0;
            m.Result = Gs.IsNight ? "seguía en curso" : Gs.CurrentPhase.Value == Phase.Won ? "ganaron" : "perdieron";
            if (d != null)
            {
                m.Relaxes = d.RelaxCount - relax0;
                m.Hints = d.HintCount - hints0;
                foreach (var kv in d.HintsPerPlayer) { var p = SenalPlayer.Find(kv.Key); if (p != null) m.HintsByPlayer[p.DisplayName] = kv.Value; }
                m.Learned.AddRange(d.LearnLog);
                m.Hides = d.Hides; m.Escapes = d.Escapes; m.Decoys = d.Decoys;
            }
            m.BotUnsticks = Bots().Sum(b => b.GetComponent<BotBrain>().Unsticks) - unst0;
        }

        // ---- Operador simulado ----
        // Imita a una persona en el búnker: cada tanto revisa cámaras y marca la pieza que tiene más cerca
        // algún compañero (no siempre la mejor), y cuando le dictan el código tarda unos segundos en
        // escribirlo y a veces se equivoca.
        OperatorBrain m_Op;

        void OperatorTick(RunMetrics m)
        {
            // El host simula al Operador mientras siga siéndolo (si muere, otro toma la consola).
            var host = SenalPlayer.Local;
            if (host == null || !host.IsOperatorRole || !host.Alive.Value) return;
            m_Op.Tick(Gs);
            m.Marks = m_Op.Marks; m.DoorMoves = m_Op.DoorMoves; m.WrongCodes = m_Op.WrongCodes;
        }

        float m_PowerTimer;
        void KeepPowerSoft()
        {
            m_PowerTimer -= Time.deltaTime;
            if (m_PowerTimer > 0f) return;
            m_PowerTimer = 5f;
            if (Gs.Power.Value < 40f) Gs.Power.Value = 60f;
        }

        void Aggregate(List<RunMetrics> runs)
        {
            if (runs.Count == 0) return;
            Line("");
            Line($"### Promedio de {runs.Count} partidas libres");
            var contacts = runs.Where(r => r.FirstContact >= 0f).Select(r => r.FirstContact).ToList();
            // Una partida que terminó antes de que la criatura pudiera arrancar (gracia + 1 min) no cuenta para el contacto.
            var longRuns = runs.Where(r => r.FirstContact >= 0f || r.Duration >= 100f).ToList();
            var chases = runs.SelectMany(r => r.Chases).ToList();
            Line($"  primer contacto: {(contacts.Count > 0 ? $"{contacts.Average():0} s promedio ({contacts.Count}/{runs.Count} partidas)" : "nunca")}");
            Line($"  persecuciones: {chases.Count} en total · duración promedio {(chases.Count > 0 ? chases.Average() : 0):0.0} s · máxima {(chases.Count > 0 ? chases.Max() : 0):0.0} s");
            Line($"  respiros por partida: {runs.Average(r => r.Relaxes):0.0} · capturas por partida: {runs.Average(r => r.Captures.Count):0.0} · pistas por partida: {runs.Average(r => r.Hints):0.0}");
            Line($"  criatura trabada: {runs.Sum(r => r.Stuck.Count)} veces · bots destrabados: {runs.Sum(r => r.BotUnsticks)}");
            m_Metrics["primer_contacto_s"] = contacts.Count > 0 ? (float)contacts.Average() : -1f;
            m_Metrics["partidas_con_contacto"] = longRuns.Count > 0 ? contacts.Count / (float)longRuns.Count : -1f;
            m_Metrics["persecucion_prom_s"] = chases.Count > 0 ? (float)chases.Average() : 0f;
            m_Metrics["persecucion_max_s"] = chases.Count > 0 ? chases.Max() : 0f;
            m_Metrics["persecuciones_por_partida"] = chases.Count / (float)runs.Count;
            m_Metrics["respiros_por_partida"] = (float)runs.Average(r => r.Relaxes);
            m_Metrics["capturas_por_partida"] = (float)runs.Average(r => r.Captures.Count);
            m_Metrics["pistas_por_partida"] = (float)runs.Average(r => r.Hints);
            m_Metrics["presion_max_jugador"] = (float)runs.Average(r => { var s = r.PressureShares(); return s.Count > 0 ? s.Values.Max() : 1f; });
            m_Metrics["criatura_trabada"] = runs.Sum(r => r.Stuck.Count);
            m_Metrics["duracion_prom_s"] = (float)runs.Average(r => r.Duration);
            m_Metrics["escala_mapa"] = ZoneLayout.MapScale;
            m_Metrics["ganadas_pct"] = runs.Count(r => r.Result == "ganaron") / (float)runs.Count;
            m_Metrics["ataques_bunker_por_partida"] = (float)runs.Average(r => r.Raids);
            m_Metrics["operador_muerto_pct"] = runs.Count(r => r.RaidKills > 0) / (float)runs.Count;
            Line($"  ataques al búnker por partida: {runs.Average(r => r.Raids):0.0} · Operador muerto en {runs.Count(r => r.RaidKills > 0)} de {runs.Count} partidas");
            int shortRuns = runs.Count - longRuns.Count;
            Result("Partidas libres: hay contacto", longRuns.Count == 0 ? (bool?)null : contacts.Count == longRuns.Count,
                $"{contacts.Count} de {longRuns.Count} partidas tuvieron persecución{(shortRuns > 0 ? $" ({shortRuns} terminaron antes de que la criatura arrancara: no cuentan)" : "")}");
            Result("Partidas libres: ritmo (persecuciones no eternas)", chases.Count == 0 ? (bool?)null : chases.Max() <= 45f, $"persecución más larga {(chases.Count > 0 ? chases.Max() : 0):0} s");
            Result("Partidas libres: la criatura no se traba", runs.Sum(r => r.Stuck.Count) == 0, runs.Sum(r => r.Stuck.Count) == 0 ? "nunca quedó quieta 25 s" : string.Join("; ", runs.SelectMany(r => r.Stuck)));
        }

        class RunMetrics
        {
            public float FirstContact = -1f, Duration;
            public readonly List<float> Chases = new List<float>();
            public readonly List<string> Captures = new List<string>();
            public readonly List<string> Stuck = new List<string>();
            public readonly List<string> Learned = new List<string>();
            public readonly Dictionary<string, float> ChaseByPlayer = new Dictionary<string, float>();
            public readonly Dictionary<string, float> MenaceByPlayer = new Dictionary<string, float>();
            public readonly Dictionary<string, int> HintsByPlayer = new Dictionary<string, int>();
            public int Relaxes, Hints, Hides, Escapes, Decoys, BotUnsticks, Marks, WrongCodes, DoorMoves, Raids, RaidsRepelled, RaidKills, RaidLures;
            public string Result = "";

            public Dictionary<string, float> PressureShares()
            {
                float total = MenaceByPlayer.Values.Sum();
                var r = new Dictionary<string, float>();
                if (total <= 0f) return r;
                foreach (var kv in MenaceByPlayer) r[kv.Key] = kv.Value / total;
                return r;
            }

            public void Report(System.Action<string> line)
            {
                line($"  resultado: {Result} · duró {Duration:0} s · el Operador simulado marcó {Marks} piezas, movió puertas {DoorMoves} veces y se equivocó {WrongCodes} veces con el código");
                line($"  primer contacto: {(FirstContact >= 0f ? $"{FirstContact:0} s" : "nunca")} · persecuciones {Chases.Count} (promedio {(Chases.Count > 0 ? Chases.Average() : 0):0.0} s, máx {(Chases.Count > 0 ? Chases.Max() : 0):0.0} s)");
                line($"  ciclos tensión/calma (respiros): {Relaxes} · pistas del Director: {Hints}");
                line($"  ataques al búnker: {Raids} · frenados {RaidsRepelled} · atraída al campo {RaidLures} · Operador muerto {RaidKills}");
                line($"  capturas: {(Captures.Count > 0 ? string.Join(", ", Captures) : "ninguna")}");
                line($"  presión: {string.Join(" · ", PressureShares().Select(kv => $"{kv.Key} {kv.Value:P0}"))}");
                line($"  se salvaron con: armarios {Hides} · escapes {Escapes} · señuelos {Decoys}");
                line($"  aprendió: {(Learned.Count > 0 ? string.Join(" | ", Learned) : "nada")}");
                line($"  trabas: criatura {Stuck.Count}{(Stuck.Count > 0 ? " (" + string.Join("; ", Stuck) + ")" : "")} · bots destrabados {BotUnsticks}");
            }
        }
    }
}

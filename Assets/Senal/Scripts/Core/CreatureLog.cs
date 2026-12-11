using System.IO;
using System.Text;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Bitácora de la noche (sólo en el host): qué piensa la criatura, qué hace el Director y qué
    /// pasa con los jugadores. Un archivo de texto por noche en Builds\Logs (o junto al juego).
    /// </summary>
    public static class CreatureLog
    {
        static StreamWriter s_W;
        static float s_NextSnapshot;
        public static string CurrentFile { get; private set; } = "";

        public static string Folder
        {
            get
            {
                // En un build: carpeta del exe. Si está adentro de "Builds", los logs van a Builds\Logs
                // (así no se borran al reemplazar el build).
                var exeDir = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                var parent = Directory.GetParent(exeDir);
                if (parent != null && parent.Name.Equals("Builds", System.StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(parent.FullName, "Logs");
                return Path.Combine(exeDir, "Logs");
            }
        }

        static float T => GameState.Instance != null ? GameState.Instance.NightTime.Value : Time.time;
        static string Stamp => $"[{(int)(T / 60f):00}:{T % 60f:00.0}]";

        public static void BeginNight()
        {
            EndNight(null);
            try
            {
                Directory.CreateDirectory(Folder);
                CurrentFile = Path.Combine(Folder, $"noche_{System.DateTime.Now:yyyy-MM-dd_HH-mm-ss}.txt");
                s_W = new StreamWriter(CurrentFile, false, new UTF8Encoding(false)) { AutoFlush = true };
                s_W.WriteLine($"SEÑAL · bitácora de la criatura · {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                var sb = new StringBuilder("Jugadores: ");
                foreach (var p in SenalPlayer.All) sb.Append($"{p.DisplayName}{(p.IsBot ? " (bot)" : "")}{(p.IsOperatorRole ? " [OPERADOR]" : "")}; ");
                s_W.WriteLine(sb.ToString());
                var c = SenalConfig.Get;
                s_W.WriteLine($"Config: gracia {c.creatureGraceSeconds}s · oído {c.hearingRange}m · vista {c.creatureSightRange}/{c.creatureFlashlightSightRange}m · amenaza máx {c.menaceMax} (+{c.menaceChasePerSecond}/s persecución, -{c.menaceDecayPerSecond}/s) · respiro {c.relaxMinSeconds}-{c.relaxMaxSeconds}s · pista cada {c.hintIntervalSeconds}s");
                s_W.WriteLine("Formato: [mm:ss] EVENTO  ·  líneas \"·\" = foto cada 2 s");
                s_W.WriteLine(new string('-', 100));
                Debug.Log("[Señal] Bitácora: " + CurrentFile);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Señal] No se pudo crear la bitácora: " + e.Message);
                s_W = null;
            }
            s_NextSnapshot = 0f;
        }

        public static void EndNight(string result)
        {
            if (s_W == null) return;
            if (result != null)
            {
                Event("FIN DE LA NOCHE: " + result);
                var d = CreatureAI.Instance != null ? CreatureAI.Instance.Director : null;
                if (d != null)
                {
                    s_W.WriteLine($"Resumen: armarios usados {d.Hides} · señuelos {d.Decoys} · escapes {d.Escapes} ({d.DarkEscapes} a oscuras)");
                    foreach (var l in d.LearnLog) s_W.WriteLine("  aprendido: " + l);
                }
            }
            s_W.Dispose();
            s_W = null;
        }

        public static void Event(string text)
        {
            if (s_W == null) return;
            s_W.WriteLine($"{Stamp} {text}");
        }

        /// <summary>Foto del estado cada 2 segundos (la llama la criatura).</summary>
        public static void Tick(CreatureAI c)
        {
            if (s_W == null || Time.time < s_NextSnapshot) return;
            s_NextSnapshot = Time.time + 2f;
            var sb = new StringBuilder();
            sb.Append($"{Stamp} · {c.CurrentState.Value,-11} {c.DebugMove}");
            if (c.SearchInfo.Length > 0) sb.Append($" | {c.SearchInfo}");
            var d = c.Director;
            if (d != null)
            {
                sb.Append($" | Director {(d.Relaxing ? "RESPIRO" : "caza")}, nadie cerca {d.BoredFor:0}s | amenaza");
                foreach (var kv in d.Menace)
                {
                    var p = SenalPlayer.Find(kv.Key);
                    sb.Append($" {(p != null ? p.DisplayName : kv.Key.ToString())}={kv.Value:0}");
                }
            }
            sb.Append(" | jugadores");
            foreach (var p in SenalPlayer.All)
            {
                if (p.IsOperatorRole) continue;
                var cell = ZoneLayout.WorldToCell(p.transform.position);
                float dist = Vector3.Distance(new Vector3(p.transform.position.x, 0f, p.transform.position.z), new Vector3(c.transform.position.x, 0f, c.transform.position.z));
                string st = !p.Alive.Value ? "muerto" : p.HiddenIn.Value >= 0 ? $"{ZoneLayout.HideName(p.HiddenIn.Value).Replace(" ", "")}{(p.Crawling.Value ? " gateando" : p.HoldingBreath.Value ? " sin respirar" : "")}" : $"{cell.x},{cell.y}{(p.FlashlightOn.Value ? "" : " sin linterna")}";
                var bb = p.GetComponent<BotBrain>();
                sb.Append($" {p.DisplayName}[{st} a {dist:0}m{(bb != null && p.Alive.Value ? ", " + bb.Describe() : "")}]");
            }
            s_W.WriteLine(sb.ToString());
        }
    }
}

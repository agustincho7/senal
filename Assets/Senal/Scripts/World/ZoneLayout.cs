using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// La zona es un mapa de texto. Editalo acá y cambia la geometría, el mapa
    /// del Operador y el camino de la criatura al mismo tiempo.
    ///
    ///   #  pared              .  piso
    ///   a b c  puertas (índice 0, 1, 2)
    ///   p  lugar posible de pieza (se sortean entre todos)
    ///   A  antena (donde se entregan las piezas)
    ///   S  salida del búnker (aparecen los de campo)
    ///   M  donde arranca la criatura
    ///   1 2 3  cámaras de seguridad
    ///   R T  sirenas (índice 0 y 1)
    ///   L  reflector (se prende con "Luces")
    ///   o  contenedor (obstáculo para esconderse: no se pasa, tapa la vista)
    ///   H  armario contra la pared (escondite: se entra con E, la criatura los revisa)
    ///   U  mesa o catre contra la pared (escondite bajo: se ve más, se oye más)
    ///   K  máquina ruidosa (obstáculo; cuando anda tapa voces y pasos cerca)
    ///   V W X Y Z  rejilla de conducto: cada letra aparece dos veces y une esas dos rejillas.
    ///              Adentro se puede gatear (Q) hasta la otra punta y salir en otro cuarto.
    /// </summary>
    public static class ZoneLayout
    {
        public const float CellSize = 3f;
        public const float WallHeight = 4f;

        // Fila 0 = norte.
        // Noche 1 · "Pueblo en la niebla"
        static readonly string[] Town =
        {
            "########################",
            "#p...H#..M..p#....#...p#",
            "#.##..#.###..#.##.#.##.#",
            "#.#.1....H#U..X#X....#U#",
            "#.#.###...#.p###.H#..#.#",
            "#....U#...#...H#..#.p.M#",
            "###a#################c##",
            "#p.H#...o.R.........o.##",
            "#...#..####...####.....#",
            "#.###..#..#.M.#.V#V###.#",
            "#U....H#pU#U.Y#Y.#...#.#",
            "#.###.Z#Z.#...#Hp#.#.#.#",
            "#...#..##.##.##.##.#...#",
            "#.p.#...o...o..3..o.H#.#",
            "#...####..A...o..o...#p#",
            "#..L...#.....######..#.#",
            "#.####.#.##..#...H#....#",
            "#..UW#W......#.p..b..T.#",
            "#.p.H#.2##.#.#U...#....#",
            "#.##.#...#.#.######.##.#",
            "#..#.###.#.#.......L..H#",
            "#..#.....#..H###.o..o..#",
            "#p....L..#....S...o...p#",
            "########################",
        };

        // Noche 2 · "Fábrica": naves con máquinas (K) que hacen ruido y tapan voces y pasos.
        static readonly string[] Factory =
        {
            "########################",
            "#p..U#.M...K....K..#..p#",
            "#....a..............c..#",
            "#H...#..K....K......#.H#",
            "#V...#.....R........#.W#",
            "######..#######..####.##",
            "#p..H#..#.p..U#..#....V#",
            "#....#..#.....#..#....U#",
            "#U...b.........1.......#",
            "#W...#..#H....#..#..L..#",
            "#....#..###.###..#..p..#",
            "######.........M.###.###",
            "#p.......#####.......X.#",
            "#H....K..#.Y.#..K....#.#",
            "#........#...#.......#U#",
            "#.L..A...#U..#.....M...#",
            "#.......2.........3....#",
            "##.###.####.####.###.###",
            "#..#X..#.......#..Y#...#",
            "#..#...#..K....#...#..H#",
            "#.p#..U#...T...#..U#.p.#",
            "#..#H..#.......#...#...#",
            "#...........S..........#",
            "########################",
        };

        static readonly string[][] Maps = { Town, Factory };
        public static readonly string[] MapNames = { "Pueblo en la niebla", "Fábrica" };
        static string[] Map = Town;
        /// <summary>Mapa que se está usando (índice en Maps).</summary>
        public static int Current { get; private set; }
        public static int MapCount => Maps.Length;

        /// <summary>Cambia de mapa. Todo lo que se calculaba del mapa anterior se vuelve a calcular.</summary>
        public static void Use(int index)
        {
            index = Mathf.Clamp(index, 0, Maps.Length - 1);
            if (index == Current && Map == Maps[index]) return;
            Current = index;
            Map = Maps[index];
            s_MapScale = -1f;
            s_Lockers = null;
        }

        public static int Width => Map[0].Length;

        /// <summary>Celdas transitables del mapa de pruebas actual (24x24). Es la referencia de "escala 1".</summary>
        public const int ReferenceOpenCells = 329;
        static float s_MapScale = -1f;
        /// <summary>
        /// Qué tan grande es el mapa comparado con el de pruebas (1 = igual; 2 = el doble de ancho).
        /// Se usa para todo lo que depende de la geografía (a dónde se retira la criatura, qué tan vaga es
        /// una pista, cuánto exploran los bots). Lo que depende de los sentidos (vista, oído) no se escala.
        /// </summary>
        public static float MapScale
        {
            get
            {
                if (s_MapScale > 0f) return s_MapScale;
                int open = 0;
                for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++) if (Cell(x, y) != '#') open++;
                s_MapScale = Mathf.Max(0.5f, Mathf.Sqrt(open / (float)ReferenceOpenCells));
                return s_MapScale;
            }
        }
        /// <summary>Distancia en metros escalada al tamaño del mapa.</summary>
        public static float Scaled(float meters) => meters * MapScale;
        public static int ScaledCells(int cells) => Mathf.Max(1, Mathf.RoundToInt(cells * MapScale));
        public static int Height => Map.Length;
        public static Vector3 Origin => Vector3.zero;

        /// <summary>El búnker está lejos de la zona para que no se escuche la voz por proximidad.</summary>
        public static readonly Vector3 BunkerOrigin = new Vector3(220f, 0f, 30f);

        public static char Cell(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return '#';
            char c = Map[y][x];
            return c == 'o' && !SenalConfig.Get.containersEnabled ? '.' : c;
        }

        public static bool IsWall(int x, int y) => Cell(x, y) == '#';

        /// <summary>Celdas a las que se llega desde la salida (S) con todas las puertas cerradas.</summary>
        public static HashSet<Vector2Int> ReachableWithDoorsClosed()
        {
            var start = Find('S');
            var seen = new HashSet<Vector2Int> { start };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(start);
            var dirs = new[] { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                foreach (var d in dirs)
                {
                    var n = c + d;
                    if (seen.Contains(n) || !Walkable(n.x, n.y, 7)) continue;
                    seen.Add(n);
                    queue.Enqueue(n);
                }
            }
            return seen;
        }

        public static int DoorIndex(char c) => c >= 'a' && c <= 'c' ? c - 'a' : -1;

        public static Vector3 CellCenter(int x, int y)
            => Origin + new Vector3(x * CellSize + CellSize * 0.5f, 0f, (Height - 1 - y) * CellSize + CellSize * 0.5f);

        public static Vector3 CellCenter(Vector2Int c) => CellCenter(c.x, c.y);

        public static Vector2Int WorldToCell(Vector3 p)
        {
            var local = p - Origin;
            int x = Mathf.FloorToInt(local.x / CellSize);
            int y = Height - 1 - Mathf.FloorToInt(local.z / CellSize);
            return new Vector2Int(x, y);
        }

        public static bool InZone(Vector3 p)
        {
            var c = WorldToCell(p);
            return c.x >= 0 && c.y >= 0 && c.x < Width && c.y < Height;
        }

        public static List<Vector2Int> FindAll(char c)
        {
            var list = new List<Vector2Int>();
            if (c == 'o' && !SenalConfig.Get.containersEnabled) return list;
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if (Map[y][x] == c) list.Add(new Vector2Int(x, y));
            return list;
        }

        public static Vector2Int Find(char c)
        {
            var l = FindAll(c);
            return l.Count > 0 ? l[0] : new Vector2Int(1, 1);
        }

        public static Vector2Int[] Doors => new[] { Find('a'), Find('b'), Find('c') };
        public static Vector2Int[] Sirens => new[] { Find('R'), Find('T') };
        public static Vector2Int[] Cameras => new[] { Find('1'), Find('2'), Find('3') };
        /// <summary>Altavoces del Operador: en cada cámara y cada sirena.</summary>
        public static Vector2Int[] Speakers => new[] { Find('1'), Find('2'), Find('3'), Find('R'), Find('T') };
        public static readonly string[] SpeakerNames = { "Altavoz cam 1", "Altavoz cam 2", "Altavoz cam 3", "Altavoz centro", "Altavoz este" };
        // ---------- escondites (armarios, mesas y conductos) ----------
        // Por historia el código los llama "Lockers"; cada uno tiene su tipo.
        public enum HideKind { Locker, Table, Vent }
        public const string HideChars = "HUVWXYZ";
        static List<Vector2Int> s_Lockers;
        public static List<Vector2Int> Lockers
        {
            get
            {
                if (s_Lockers != null) return s_Lockers;
                s_Lockers = new List<Vector2Int>();
                for (int y = 0; y < Height; y++)
                    for (int x = 0; x < Width; x++)
                        if (HideChars.IndexOf(Map[y][x]) >= 0) s_Lockers.Add(new Vector2Int(x, y));
                return s_Lockers;
            }
        }
        public static HideKind LockerKind(int i)
        {
            char c = Map[Lockers[i].y][Lockers[i].x];
            return c == 'H' ? HideKind.Locker : c == 'U' ? HideKind.Table : HideKind.Vent;
        }
        /// <summary>La otra punta de un conducto (o -1 si no es un conducto).</summary>
        public static int VentPartner(int i)
        {
            if (LockerKind(i) != HideKind.Vent) return -1;
            char c = Map[Lockers[i].y][Lockers[i].x];
            for (int j = 0; j < Lockers.Count; j++)
                if (j != i && Map[Lockers[j].y][Lockers[j].x] == c) return j;
            return -1;
        }
        public static string HideName(int i)
        {
            switch (LockerKind(i))
            {
                case HideKind.Table: return $"mesa {i + 1}";
                case HideKind.Vent: return $"conducto {i + 1}";
                default: return $"armario {i + 1}";
            }
        }

        /// <summary>Hacia dónde está la pared en la que se apoya el escondite.</summary>
        public static Vector3 LockerWallDir(int i)
        {
            var c = Lockers[i];
            var dirs = new[] { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, -1), new Vector2Int(0, 1) };
            foreach (var d in dirs)
                if (IsWall(c.x + d.x, c.y + d.y) && Walkable(c.x - d.x, c.y - d.y, 0))
                    return (CellCenter(c + d) - CellCenter(c)).normalized;
            // En un pasillo angosto: cualquier pared sirve.
            foreach (var d in dirs)
                if (IsWall(c.x + d.x, c.y + d.y))
                    return (CellCenter(c + d) - CellCenter(c)).normalized;
            return Vector3.forward;
        }
        /// <summary>Centro del armario (adentro).</summary>
        public static Vector3 LockerPos(int i) => CellCenter(Lockers[i]) + LockerWallDir(i) * (CellSize * 0.5f - 0.5f);
        /// <summary>Lugar parado frente a la puerta.</summary>
        public static Vector3 LockerFront(int i) => LockerPos(i) - LockerWallDir(i) * 1.4f;
        /// <summary>Yaw de quien está adentro mirando hacia afuera.</summary>
        public static float LockerYaw(int i) { var d = -LockerWallDir(i); return Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg; }
        public static int NearestLocker(Vector3 pos, float maxDist)
        {
            int best = -1; float bd = maxDist;
            for (int i = 0; i < Lockers.Count; i++)
            {
                float d = Vector3.Distance(new Vector3(pos.x, 0f, pos.z), LockerFront(i));
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        public static readonly string[] SirenNames = { "Sirena centro", "Sirena este" };
        public static readonly string[] DoorNames = { "Puerta A (noroeste)", "Puerta B (sudeste)", "Puerta C (noreste)" };

        public static bool Walkable(int x, int y, int doorsClosedMask)
        {
            char c = Cell(x, y);
            if (c == '#' || c == 'o' || c == 'K') return false;
            int d = DoorIndex(c);
            if (d >= 0 && (doorsClosedMask & (1 << d)) != 0) return false;
            return true;
        }

        // ---------- A* en la grilla (lo usa la criatura en el host) ----------
        static readonly Vector2Int[] Dirs =
        {
            new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1),
            new Vector2Int(1, 1), new Vector2Int(1, -1), new Vector2Int(-1, 1), new Vector2Int(-1, -1)
        };

        public static bool FindPath(Vector2Int start, Vector2Int goal, int doorsClosedMask, List<Vector2Int> path)
        {
            path.Clear();
            if (!Walkable(goal.x, goal.y, doorsClosedMask)) return false;
            int w = Width, h = Height;
            var g = new float[w * h];
            var came = new int[w * h];
            var closed = new bool[w * h];
            for (int i = 0; i < g.Length; i++) { g[i] = float.MaxValue; came[i] = -1; }
            var open = new List<int>();
            int s = start.y * w + start.x, t = goal.y * w + goal.x;
            if (start.x < 0 || start.y < 0 || start.x >= w || start.y >= h) return false;
            g[s] = 0; open.Add(s);
            while (open.Count > 0)
            {
                int bi = 0; float bf = float.MaxValue;
                for (int i = 0; i < open.Count; i++)
                {
                    int n = open[i];
                    float f = g[n] + Vector2.Distance(new Vector2(n % w, n / w), goal);
                    if (f < bf) { bf = f; bi = i; }
                }
                int cur = open[bi]; open.RemoveAt(bi);
                if (cur == t) break;
                closed[cur] = true;
                int cx = cur % w, cy = cur / w;
                foreach (var d in Dirs)
                {
                    int nx = cx + d.x, ny = cy + d.y;
                    if (!Walkable(nx, ny, doorsClosedMask)) continue;
                    if (d.x != 0 && d.y != 0 && (!Walkable(cx + d.x, cy, doorsClosedMask) || !Walkable(cx, cy + d.y, doorsClosedMask))) continue;
                    int ni = ny * w + nx;
                    if (closed[ni]) continue;
                    float ng = g[cur] + ((d.x != 0 && d.y != 0) ? 1.414f : 1f);
                    if (ng < g[ni])
                    {
                        g[ni] = ng; came[ni] = cur;
                        if (!open.Contains(ni)) open.Add(ni);
                    }
                }
            }
            if (came[t] == -1 && s != t) return false;
            for (int c = t; c != -1; c = came[c]) path.Add(new Vector2Int(c % w, c / w));
            path.Reverse();
            return true;
        }

        public static Vector2Int RandomWalkableNear(Vector2Int center, int radius, System.Random rng)
        {
            for (int i = 0; i < 40; i++)
            {
                int x = center.x + rng.Next(-radius, radius + 1);
                int y = center.y + rng.Next(-radius, radius + 1);
                if (Walkable(x, y, 0)) return new Vector2Int(x, y);
            }
            return center;
        }
    }
}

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
    /// </summary>
    public static class ZoneLayout
    {
        public const float CellSize = 3f;
        public const float WallHeight = 4f;

        // Fila 0 = norte.
        static readonly string[] Map =
        {
            "########################",
            "#p....#.....p#....#...p#",
            "#.##..#.###..#.##.#.##.#",
            "#.#.1.....#....#.....#.#",
            "#.#.###...#.p###..#..#.#",
            "#.....#...#....#..#.p..#",
            "###a#################c##",
            "#p..#...o.R.........o.##",
            "#...#..####...####.....#",
            "#.###..#..#.M.#..#.###.#",
            "#......#p.#...#..#...#.#",
            "#.###..#..#...#.p#.#.#.#",
            "#...#..##.##.##.##.#...#",
            "#.p.#...o...o..3..o..#.#",
            "#...####..A...o..o...#p#",
            "#..L...#.....######..#.#",
            "#.####.#.##..#....#....#",
            "#....#.......#.p..b..T.#",
            "#.p..#.2##.#.#....#....#",
            "#.##.#...#.#.######.##.#",
            "#..#.###.#.#.......L...#",
            "#..#.....#...###.o..o..#",
            "#p....L..#....S...o...p#",
            "########################",
        };

        public static int Width => Map[0].Length;
        public static int Height => Map.Length;
        public static Vector3 Origin => Vector3.zero;

        /// <summary>El búnker está lejos de la zona para que no se escuche la voz por proximidad.</summary>
        public static readonly Vector3 BunkerOrigin = new Vector3(220f, 0f, 30f);

        public static char Cell(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return '#';
            return Map[y][x];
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
        public static readonly string[] SirenNames = { "Sirena centro", "Sirena este" };
        public static readonly string[] DoorNames = { "Puerta A (noroeste)", "Puerta B (sudeste)", "Puerta C (noreste)" };

        public static bool Walkable(int x, int y, int doorsClosedMask)
        {
            char c = Cell(x, y);
            if (c == '#' || c == 'o') return false;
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

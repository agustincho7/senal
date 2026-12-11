using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Mapa de la consola. Dibuja la grilla de ZoneLayout, las puertas y sirenas
    /// (se pueden clickear) y los puntos que dan las IMapSource, pasando por los IMapFilter.
    /// </summary>
    public static class MapView
    {
        static readonly List<MapBlip> s_Blips = new List<MapBlip>();

        public static void Draw(Rect area, bool interactive)
        {
            var gs = GameState.Instance;
            int w = ZoneLayout.Width, h = ZoneLayout.Height;
            float px = Mathf.Floor(Mathf.Min(area.width / w, area.height / h));
            var origin = new Vector2(area.x + (area.width - px * w) / 2f, area.y + (area.height - px * h) / 2f);

            Ui.Fill(new Rect(origin.x - 4, origin.y - 4, px * w + 8, px * h + 8), new Color(0f, 0f, 0f, 0.9f));
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    char c = ZoneLayout.Cell(x, y);
                    foreach (var f in HookRegistry.MapFilters) c = f.FilterCell(x, y, c);
                    var r = new Rect(origin.x + x * px, origin.y + y * px, px, px);
                    if (c == '#') Ui.Fill(r, new Color(0.3f, 0.36f, 0.3f));
                    else if (c == 'o') Ui.Fill(r, new Color(0.22f, 0.2f, 0.12f));
                    else if (c == 'K')
                    {
                        var gsm = GameState.Instance;
                        int mi = ZoneLayout.FindAll('K').IndexOf(new Vector2Int(x, y));
                        bool on = gsm != null && mi >= 0 && (gsm.MachinesOn.Value & (1 << mi)) != 0;
                        Ui.Fill(r, on ? new Color(0.55f, 0.35f, 0.08f) : new Color(0.25f, 0.22f, 0.15f));
                    }
                    else if (ZoneLayout.HideChars.IndexOf(c) >= 0)
                    {
                        // Escondites: armario (cuadrado), mesa (franja), conducto (rejilla chica).
                        Ui.Fill(r, new Color(0.12f, 0.12f, 0.12f));
                        var col = new Color(0.4f, 0.5f, 0.45f);
                        if (c == 'H') Ui.Fill(new Rect(r.x + r.width * 0.3f, r.y + r.height * 0.3f, r.width * 0.4f, r.height * 0.4f), col);
                        else if (c == 'U') Ui.Fill(new Rect(r.x + r.width * 0.15f, r.y + r.height * 0.4f, r.width * 0.7f, r.height * 0.2f), col);
                        else Ui.Fill(new Rect(r.x + r.width * 0.35f, r.y + r.height * 0.35f, r.width * 0.3f, r.height * 0.3f), new Color(0.55f, 0.5f, 0.3f));
                    }
                    else Ui.Fill(r, new Color(0.05f, 0.08f, 0.05f));
                }
            }

            // Antena y cámaras
            DrawIcon(origin, px, ZoneLayout.Find('A'), new Color(0.2f, 0.9f, 1f), "ANT");
            var cams = ZoneLayout.Cameras;
            for (int i = 0; i < cams.Length; i++)
                DrawIcon(origin, px, cams[i], i == SecurityCameras.Selected ? Color.white : Color.gray, (i + 1).ToString());

            // Puertas (click = abrir/cerrar)
            var doors = ZoneLayout.Doors;
            for (int i = 0; i < doors.Length; i++)
            {
                bool closed = gs != null && gs.IsDoorClosed(i);
                var r = CellRect(origin, px, doors[i]);
                var prev = GUI.backgroundColor;
                GUI.backgroundColor = closed ? Color.red : Color.green;
                if (interactive)
                {
                    if (GUI.Button(r, ((char)('A' + i)).ToString(), Ui.SmallButton) && gs != null) gs.ToggleDoorRpc(i);
                }
                else Ui.Fill(r, closed ? Color.red : Color.green);
                GUI.backgroundColor = prev;
            }

            // Sirenas (click = activar)
            var sirens = ZoneLayout.Sirens;
            for (int i = 0; i < sirens.Length; i++)
            {
                bool on = gs != null && gs.ActiveSiren.Value == i;
                var r = CellRect(origin, px, sirens[i]);
                var prev = GUI.backgroundColor;
                GUI.backgroundColor = on ? Color.red : new Color(1f, 0.4f, 0.8f);
                if (interactive)
                {
                    if (GUI.Button(r, "S", Ui.SmallButton) && gs != null) gs.SirenRpc(i);
                }
                else Ui.Fill(r, GUI.backgroundColor);
                GUI.backgroundColor = prev;
            }

            // Radar: anillos que se agrandan y se apagan. Blanco = ruido, rojo = barrido (criatura).
            float life = SenalConfig.Get.radarPingSeconds;
            GameState.RadarPings.RemoveAll(rp => Time.time - rp.time > life * (rp.kind == 1 ? 2f : 1f));
            foreach (var rp in GameState.RadarPings)
            {
                float age = (Time.time - rp.time) / (life * (rp.kind == 1 ? 2f : 1f));
                var p = WorldToMap(origin, px, rp.pos);
                float size = px * (rp.kind == 1 ? 1.5f + age * 3f : 0.6f + age * 2.5f);
                var col = rp.kind == 1 ? new Color(1f, 0.15f, 0.1f, 1f - age) : new Color(1f, 1f, 1f, 0.8f * (1f - age));
                DrawRing(new Rect(p.x - size / 2f, p.y - size / 2f, size, size), col);
                if (rp.kind == 1) GUI.Label(new Rect(p.x + size / 2f, p.y - 8f, 80f, 18f), "<color=#ff5040>¿?</color>", Ui.Tiny);
            }

            // Puntos: piezas, jugadores, lo que agreguen los ganchos.
            s_Blips.Clear();
            foreach (var s in HookRegistry.MapSources) s.CollectBlips(s_Blips);
            foreach (var f in HookRegistry.MapFilters) f.FilterBlips(s_Blips);
            foreach (var b in s_Blips)
            {
                var p = WorldToMap(origin, px, b.worldPosition);
                float size = b.isPlayer ? px * 0.8f : px * 0.5f;
                var r = new Rect(p.x - size / 2f, p.y - size / 2f, size, size);
                Ui.Fill(r, b.color);
                if (!string.IsNullOrEmpty(b.label))
                    GUI.Label(new Rect(p.x + size / 2f + 1f, p.y - 9f, 120f, 20f), b.label, Ui.Tiny);
            }
        }

        static void DrawRing(Rect r, Color c)
        {
            float t = Mathf.Max(1f, r.width * 0.08f);
            Ui.Fill(new Rect(r.x, r.y, r.width, t), c);
            Ui.Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
            Ui.Fill(new Rect(r.x, r.y, t, r.height), c);
            Ui.Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        static Rect CellRect(Vector2 origin, float px, Vector2Int c) => new Rect(origin.x + c.x * px, origin.y + c.y * px, px, px);

        static void DrawIcon(Vector2 origin, float px, Vector2Int c, Color color, string text)
        {
            var r = CellRect(origin, px, c);
            Ui.Fill(new Rect(r.x + 2, r.y + 2, r.width - 4, r.height - 4), color);
            GUI.Label(new Rect(r.x - 10, r.y + px, px + 20, 16), text, Ui.TinyCentered);
        }

        public static Vector2 WorldToMap(Vector2 origin, float px, Vector3 world)
        {
            var local = world - ZoneLayout.Origin;
            float x = local.x / ZoneLayout.CellSize;
            float y = ZoneLayout.Height - local.z / ZoneLayout.CellSize;
            return new Vector2(origin.x + x * px, origin.y + y * px);
        }
    }

    /// <summary>La verdad: dónde están los de campo y las piezas. Un "mapa que miente" la filtra o la reemplaza.</summary>
    public class DefaultMapSource : IMapSource
    {
        public void CollectBlips(List<MapBlip> blips)
        {
            var gs = GameState.Instance;
            if (gs == null || !gs.IsNight) return;
            for (int i = 0; i < gs.Pieces.Count; i++)
            {
                var p = gs.Pieces[i];
                if (p.state == PieceState.OnGround)
                {
                    float left = gs.NeedsOperator.Value ? gs.RevealLeft(i) : 0f;
                    blips.Add(new MapBlip
                    {
                        worldPosition = p.position,
                        color = left > 0f ? new Color(1f, 1f, 0.5f) : new Color(1f, 0.75f, 0.1f),
                        label = gs.NeedsOperator.Value ? (left > 0f ? $"P{i + 1} ({left:0}s)" : $"P{i + 1}") : ""
                    });
                }
            }
            var cfg = SenalConfig.Get;
            bool drone = gs.DroneFlyingNow;
            if (drone)
                blips.Add(new MapBlip { worldPosition = gs.DronePos.Value, color = new Color(0.3f, 1f, 1f), label = $"DRON {gs.DroneBattery.Value * 100f:0}%" });
            var cams = ZoneLayout.Cameras;
            foreach (var pl in SenalPlayer.All)
            {
                if (pl.IsOperatorRole || !ZoneLayout.InZone(pl.transform.position)) continue;
                if (cfg.mapHidesPlayers && !Seen(gs, pl.transform.position, drone, cams, cfg)) continue;
                blips.Add(new MapBlip
                {
                    worldPosition = pl.transform.position,
                    color = pl.Alive.Value ? Procedural.PlayerColor(pl.Id) : new Color(0.4f, 0.4f, 0.4f),
                    label = pl.Alive.Value ? (pl.CarriedPiece.Value >= 0 ? pl.DisplayName + " +pieza" : pl.DisplayName) : pl.DisplayName + " (sin señal)",
                    isPlayer = true
                });
            }
        }

        /// <summary>El Operador sólo ve a un jugador en el mapa si lo tiene cerca del dron o de una cámara que anda.</summary>
        static bool Seen(GameState gs, Vector3 pos, bool drone, Vector2Int[] cams, SenalConfig cfg)
        {
            pos.y = 0f;
            if (drone)
            {
                var d = gs.DronePos.Value; d.y = 0f;
                if (Vector3.Distance(d, pos) < cfg.droneRevealRange) return true;
            }
            if (gs.CamerasOnline)
                foreach (var c in cams)
                    if (Vector3.Distance(ZoneLayout.CellCenter(c), pos) < cfg.cameraRevealRange) return true;
            return false;
        }
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Arma la zona y el búnker con primitivas al iniciar (igual en todas las
    /// computadoras) y refleja el estado de GameState: puertas, piezas, luces,
    /// sirenas, generador, fusibles, niebla según el rol.
    /// </summary>
    public class WorldBuilder : MonoBehaviour
    {
        public static WorldBuilder Instance { get; private set; }

        // Vistas
        readonly Transform[] m_Doors = new Transform[3];
        readonly List<GameObject> m_PieceViews = new List<GameObject>();
        readonly List<Light> m_Floodlights = new List<Light>();
        readonly List<Renderer> m_FloodHeads = new List<Renderer>();
        readonly Light[] m_SirenLights = new Light[2];
        readonly AudioSource[] m_SirenAudio = new AudioSource[2];
        readonly List<GameObject> m_AntennaParts = new List<GameObject>();
        readonly Dictionary<int, Renderer> m_FuseSwitches = new Dictionary<int, Renderer>();
        Light m_AntennaLight;
        Light[] m_BunkerLights;
        readonly Transform[] m_Hatches = new Transform[2];
        Material m_MonitorMat;
        AudioSource m_GeneratorHum;
        Transform m_Crank;
        Renderer m_RadioLamp, m_PowerLamp;
        Light m_Moon;
        Camera m_MainCam;

        // Colores por mapa: pueblo (gris verdoso) y fábrica (ladrillo y cemento).
        static readonly Color[] WallColors = { new Color(0.32f, 0.33f, 0.34f), new Color(0.36f, 0.24f, 0.2f) };
        static readonly Color[] FloorColors = { new Color(0.16f, 0.18f, 0.15f), new Color(0.2f, 0.2f, 0.21f) };
        static Color WallColor => WallColors[Mathf.Clamp(ZoneLayout.Current, 0, WallColors.Length - 1)];
        static Color FloorColor => FloorColors[Mathf.Clamp(ZoneLayout.Current, 0, FloorColors.Length - 1)];

        Transform m_ZoneRoot;
        int m_BuiltMap = -1;
        readonly List<(Renderer lamp, AudioSource hum, Transform fan)> m_Machines = new List<(Renderer, AudioSource, Transform)>();

        /// <summary>Si cambió el mapa (otra noche de la campaña), desarma la zona y la vuelve a armar.</summary>
        public void SyncMap()
        {
            var gs = GameState.Instance;
            int want = gs != null && gs.IsSpawned ? gs.MapIndex.Value : ZoneLayout.Current;
            ZoneLayout.Use(want);
            if (want == m_BuiltMap) return;
            if (m_ZoneRoot != null) { m_ZoneRoot.gameObject.SetActive(false); Destroy(m_ZoneRoot.gameObject); }
            m_PieceViews.Clear(); m_Floodlights.Clear(); m_FloodHeads.Clear(); m_AntennaParts.Clear(); m_Machines.Clear();
            m_HiddenDoor = -1;
            BuildZone();
            Debug.Log($"[Señal] Zona armada: {ZoneLayout.MapNames[ZoneLayout.Current]}");
        }

        void Awake()
        {
            Instance = this;
            gameObject.AddComponent<DroneView>();
            SyncMap();
            BuildBunker();
            SetupAtmosphere();
        }

        // ================= construcción =================
        void BuildZone()
        {
            var root = new GameObject("Zona").transform;
            m_ZoneRoot = root;
            m_BuiltMap = ZoneLayout.Current;
            float cs = ZoneLayout.CellSize;
            int w = ZoneLayout.Width, h = ZoneLayout.Height;
            var size = new Vector3(w * cs, 0.2f, h * cs);
            Procedural.Box("Piso", root, ZoneLayout.Origin + new Vector3(size.x / 2f, -0.1f, size.z / 2f), size, FloorColor);

            // Paredes: juntamos tramos horizontales para tener menos objetos.
            for (int y = 0; y < h; y++)
            {
                int x = 0;
                while (x < w)
                {
                    if (!ZoneLayout.IsWall(x, y)) { x++; continue; }
                    int start = x;
                    while (x < w && ZoneLayout.IsWall(x, y)) x++;
                    int len = x - start;
                    var a = ZoneLayout.CellCenter(start, y);
                    var wallCenter = a + new Vector3((len - 1) * cs / 2f, ZoneLayout.WallHeight / 2f, 0f);
                    Procedural.Box("Pared", root, wallCenter, new Vector3(len * cs, ZoneLayout.WallHeight, cs), WallColor);
                }
            }

            // Contenedores: obstáculos para cortar la vista y esconderse.
            var crateColors = new[] { new Color(0.35f, 0.16f, 0.12f), new Color(0.15f, 0.25f, 0.3f), new Color(0.3f, 0.3f, 0.15f) };
            int ci = 0;
            foreach (var cell in ZoneLayout.FindAll('o'))
            {
                var c = ZoneLayout.CellCenter(cell);
                float hgt = 2.4f + (ci % 2) * 0.5f;
                var box = Procedural.Box("Contenedor", root, c + Vector3.up * hgt / 2f, new Vector3(cs * 0.95f, hgt, cs * 0.95f), crateColors[ci % crateColors.Length]);
                box.transform.rotation = Quaternion.Euler(0f, (ci * 37) % 9 - 4f, 0f);
                ci++;
            }

            // Máquinas de la fábrica: bloque, luz que avisa si anda y zumbido fuerte.
            foreach (var cell in ZoneLayout.FindAll('K'))
            {
                var c = ZoneLayout.CellCenter(cell);
                Procedural.Box("Maquina", root, c + Vector3.up * 1.3f, new Vector3(cs * 0.9f, 2.6f, cs * 0.9f), new Color(0.3f, 0.32f, 0.28f));
                Procedural.Box("Tolva", root, c + new Vector3(0f, 3f, 0f), new Vector3(1.4f, 0.8f, 1.4f), new Color(0.25f, 0.25f, 0.22f), false);
                var fan = Procedural.Box("Volante", root, c + new Vector3(cs * 0.47f, 1.6f, 0f), new Vector3(0.1f, 1.4f, 0.25f), new Color(0.5f, 0.45f, 0.2f), false).transform;
                var lamp = Procedural.Prim(PrimitiveType.Sphere, "Luz", root, c + new Vector3(0f, 3.5f, 0f), Vector3.one * 0.3f, Color.red, false, 0.2f).GetComponent<Renderer>();
                var hum = Procedural.Source(fan.gameObject, Procedural.MachineClip, true, 1f, 22f, 0.9f);
                m_Machines.Add((lamp, hum, fan));
            }

            // Escotilla en el punto de salida: por acá se vuelve al búnker si la consola quedó vacía.
            var sc = ZoneLayout.CellCenter(ZoneLayout.Find('S'));
            var zh = Procedural.Box("EscotillaZona", root, new Vector3(sc.x, 0.03f, sc.z), new Vector3(1.4f, 0.06f, 1.4f), new Color(0.25f, 0.3f, 0.2f));
            Interactable.Add(zh, InteractKind.Hatch, 2);

            // Armarios: escondites contra la pared, con puerta de rejilla.
            m_LockerDoors.Clear();
            m_LockerDoorRenderers.Clear();
            for (int i = 0; i < ZoneLayout.Lockers.Count; i++)
            {
                var kind = ZoneLayout.LockerKind(i);
                if (kind == ZoneLayout.HideKind.Table) { BuildTable(root, i); continue; }
                if (kind == ZoneLayout.HideKind.Vent) { BuildVent(root, i); continue; }
                var lr = new GameObject("Armario" + (i + 1)).transform;
                lr.SetParent(root, false);
                lr.position = ZoneLayout.LockerPos(i);
                lr.rotation = Quaternion.Euler(0f, ZoneLayout.LockerYaw(i), 0f);
                var metal = new Color(0.28f, 0.32f, 0.3f);
                // Paredes laterales, fondo y techo (sin frente: la puerta va aparte)
                Procedural.Box("Fondo", lr, new Vector3(0f, 1.1f, -0.42f), new Vector3(1.1f, 2.2f, 0.06f), metal);
                Procedural.Box("LadoI", lr, new Vector3(-0.53f, 1.1f, 0f), new Vector3(0.05f, 2.2f, 0.9f), metal);
                Procedural.Box("LadoD", lr, new Vector3(0.53f, 1.1f, 0f), new Vector3(0.05f, 2.2f, 0.9f), metal);
                Procedural.Box("Techo", lr, new Vector3(0f, 2.22f, 0f), new Vector3(1.1f, 0.05f, 0.9f), metal);
                var hinge = new GameObject("Bisagra").transform;
                hinge.SetParent(lr, false);
                hinge.localPosition = new Vector3(-0.52f, 0f, 0.45f);
                var door = Procedural.Box("Puerta", hinge, new Vector3(0.52f, 1.1f, 0f), new Vector3(1.04f, 2.2f, 0.04f), metal * 1.15f);
                Interactable.Add(door, InteractKind.Locker, i);
                // Rejilla: rayas oscuras a la altura de los ojos
                for (int k = 0; k < 4; k++)
                    Procedural.Box("Rendija", hinge, new Vector3(0.52f, 1.45f + k * 0.08f, 0.025f), new Vector3(0.7f, 0.025f, 0.01f), Color.black, false);
                m_LockerDoors.Add(hinge);
                m_LockerDoorRenderers.Add(hinge.GetComponentsInChildren<Renderer>());
            }

            // Puertas
            var doors = ZoneLayout.Doors;
            for (int i = 0; i < 3; i++)
            {
                var c = ZoneLayout.CellCenter(doors[i]);
                var d = Procedural.Box("Puerta" + (char)('A' + i), root, c + Vector3.up * 1.8f, new Vector3(cs * 0.98f, 3.6f, cs * 0.98f), new Color(0.55f, 0.32f, 0.12f));
                m_Doors[i] = d.transform;
                // Marco que se ve aunque la puerta esté abierta
                Procedural.Box("Marco", root, c + new Vector3(0f, 3.85f, 0f), new Vector3(cs, 0.3f, cs), new Color(0.9f, 0.6f, 0.1f), false, 0.6f);
            }

            // Antena
            var ant = ZoneLayout.CellCenter(ZoneLayout.Find('A'));
            var antRoot = new GameObject("Antena").transform;
            antRoot.SetParent(root, false);
            antRoot.position = ant;
            var baseBox = Procedural.Box("Base", antRoot, new Vector3(0f, 0.5f, 0f), new Vector3(1.6f, 1f, 1.6f), new Color(0.4f, 0.4f, 0.45f));
            Interactable.Add(baseBox, InteractKind.Antenna);
            Procedural.Box("Torre", antRoot, new Vector3(0f, 5.5f, 0f), new Vector3(0.3f, 9f, 0.3f), new Color(0.5f, 0.5f, 0.55f));
            for (int i = 0; i < 3; i++)
                Procedural.Box("Travesaño", antRoot, new Vector3(0f, 4f + i * 2.5f, 0f), new Vector3(2f - i * 0.5f, 0.12f, 0.12f), new Color(0.5f, 0.5f, 0.55f), false);
            var tip = Procedural.Prim(PrimitiveType.Sphere, "Punta", antRoot, new Vector3(0f, 10.1f, 0f), Vector3.one * 0.35f, Color.red, false, 2f);
            m_AntennaLight = tip.AddComponent<Light>();
            m_AntennaLight.type = LightType.Point;
            m_AntennaLight.color = Color.red;
            m_AntennaLight.range = 10f;
            m_AntennaLight.intensity = 1.5f;
            for (int i = 0; i < 6; i++)
            {
                var part = Procedural.Box("Parte", antRoot, new Vector3(-0.5f + (i % 3) * 0.5f, 1.2f, -0.3f + (i / 3) * 0.6f), Vector3.one * 0.35f, new Color(1f, 0.8f, 0.1f), false, 1.5f);
                part.SetActive(false);
                m_AntennaParts.Add(part);
            }

            // Piezas (una vista por pieza posible)
            for (int i = 0; i < 6; i++)
            {
                var p = Procedural.Box("Pieza" + i, root, Vector3.zero, Vector3.one * 0.45f, new Color(1f, 0.8f, 0.1f), true, 1.2f);
                var col = p.GetComponent<BoxCollider>();
                col.isTrigger = true;
                col.size = Vector3.one * 2.5f;
                var l = new GameObject("Brillo").AddComponent<Light>();
                l.transform.SetParent(p.transform, false);
                l.type = LightType.Point;
                l.color = new Color(1f, 0.8f, 0.2f);
                l.range = 3f;
                l.intensity = 0.8f;
                Interactable.Add(p, InteractKind.Piece, i);
                p.SetActive(false);
                m_PieceViews.Add(p);
            }

            // Reflectores
            foreach (var cell in ZoneLayout.FindAll('L'))
            {
                var c = ZoneLayout.CellCenter(cell);
                Procedural.Box("Poste", root, c + Vector3.up * 3f, new Vector3(0.2f, 6f, 0.2f), Color.gray);
                var head = Procedural.Box("Reflector", root, c + Vector3.up * 6.1f, new Vector3(0.8f, 0.4f, 0.8f), Color.white, false);
                m_FloodHeads.Add(head.GetComponent<Renderer>());
                var l = new GameObject("Luz").AddComponent<Light>();
                l.transform.SetParent(head.transform, false);
                l.transform.localPosition = Vector3.down * 0.6f;
                l.type = LightType.Point;
                l.range = 24f;
                l.intensity = 2.5f;
                l.color = new Color(0.85f, 0.9f, 1f);
                l.enabled = false;
                m_Floodlights.Add(l);
            }

            // Sirenas
            var sirens = ZoneLayout.Sirens;
            for (int i = 0; i < 2; i++)
            {
                var c = ZoneLayout.CellCenter(sirens[i]);
                Procedural.Box("PosteSirena", root, c + Vector3.up * 2.5f, new Vector3(0.25f, 5f, 0.25f), Color.gray);
                var horn = Procedural.Prim(PrimitiveType.Cylinder, "Sirena", root, c + Vector3.up * 5.2f, new Vector3(0.7f, 0.3f, 0.7f), new Color(0.6f, 0.1f, 0.1f), false);
                var l = new GameObject("LuzSirena").AddComponent<Light>();
                l.transform.SetParent(horn.transform, false);
                l.type = LightType.Spot;
                l.spotAngle = 70f;
                l.range = 25f;
                l.intensity = 4f;
                l.color = Color.red;
                l.transform.localRotation = Quaternion.Euler(30f, 0f, 0f);
                l.enabled = false;
                m_SirenLights[i] = l;
                m_SirenAudio[i] = Procedural.Source(horn, Procedural.Siren(), true, 1f, 90f, 1f);
            }

            // Cámaras de seguridad
            var cams = ZoneLayout.Cameras;
            var center = ZoneLayout.CellCenter(ZoneLayout.Width / 2, ZoneLayout.Height / 2);
            for (int i = 0; i < cams.Length; i++)
            {
                var c = ZoneLayout.CellCenter(cams[i]);
                Procedural.Box("PosteCamara", root, c + Vector3.up * 2f, new Vector3(0.15f, 4f, 0.15f), Color.gray);
                var body = Procedural.Box("Camara" + (i + 1), root, c + Vector3.up * 4.1f, new Vector3(0.3f, 0.3f, 0.6f), new Color(0.15f, 0.15f, 0.15f), false);
                var look = center - c;
                look.y = 0f;
                // Cada cámara mira hacia el centro de la zona; cambiá esto para apuntarlas a mano.
                body.transform.rotation = Quaternion.LookRotation(look.normalized + Vector3.down * 0.35f);
                Procedural.Prim(PrimitiveType.Sphere, "Led", body.transform, new Vector3(0f, 0.2f, 0.3f), Vector3.one * 0.2f, Color.red, false, 3f);
                SecurityCameras.CreateCamera(i, body.transform);
            }
        }

        /// <summary>Mesa/catre contra la pared, con una lona que cuelga: se esconde uno abajo.</summary>
        void BuildTable(Transform root, int i)
        {
            var t = new GameObject("Mesa" + (i + 1)).transform;
            t.SetParent(root, false);
            // Un poco más afuera que un armario: la mesa ocupa más de frente.
            t.position = ZoneLayout.LockerPos(i) - ZoneLayout.LockerWallDir(i) * 0.1f;
            t.rotation = Quaternion.Euler(0f, ZoneLayout.LockerYaw(i), 0f);
            var wood = new Color(0.33f, 0.24f, 0.16f);
            var top = Procedural.Box("Tapa", t, new Vector3(0f, 0.85f, 0f), new Vector3(1.9f, 0.08f, 1.1f), wood);
            Interactable.Add(top, InteractKind.Locker, i);
            for (int k = 0; k < 4; k++)
                Procedural.Box("Pata", t, new Vector3(k % 2 == 0 ? -0.88f : 0.88f, 0.42f, k < 2 ? -0.48f : 0.48f), new Vector3(0.07f, 0.84f, 0.07f), wood * 0.8f, false);
            // Lona que tapa a medias el frente
            var hinge = new GameObject("Lona").transform;
            hinge.SetParent(t, false);
            hinge.localPosition = new Vector3(-0.9f, 0f, 0.55f);
            Procedural.Box("Tela", hinge, new Vector3(0.6f, 0.55f, 0f), new Vector3(1.1f, 0.55f, 0.02f), new Color(0.22f, 0.26f, 0.2f), false);
            m_LockerDoors.Add(hinge);
            m_LockerDoorRenderers.Add(hinge.GetComponentsInChildren<Renderer>());
        }

        /// <summary>Rejilla de conducto a ras del piso: se entra gateando y sale en otro cuarto.</summary>
        void BuildVent(Transform root, int i)
        {
            var v = new GameObject("Conducto" + (i + 1)).transform;
            v.SetParent(root, false);
            v.position = ZoneLayout.CellCenter(ZoneLayout.Lockers[i]) + ZoneLayout.LockerWallDir(i) * (ZoneLayout.CellSize * 0.5f - 0.12f);
            v.rotation = Quaternion.Euler(0f, ZoneLayout.LockerYaw(i), 0f);
            var steel = new Color(0.36f, 0.38f, 0.4f);
            Procedural.Box("Marco", v, new Vector3(0f, 0.42f, -0.04f), new Vector3(1.1f, 0.84f, 0.06f), new Color(0.05f, 0.05f, 0.05f), false);
            var hinge = new GameObject("Rejilla").transform;
            hinge.SetParent(v, false);
            hinge.localPosition = new Vector3(-0.5f, 0f, 0.02f);
            var grate = Procedural.Box("Tapa", hinge, new Vector3(0.5f, 0.42f, 0f), new Vector3(1f, 0.76f, 0.03f), steel);
            Interactable.Add(grate, InteractKind.Locker, i);
            for (int k = 0; k < 5; k++)
                Procedural.Box("Ranura", hinge, new Vector3(0.5f, 0.15f + k * 0.13f, 0.02f), new Vector3(0.85f, 0.03f, 0.01f), Color.black, false);
            m_LockerDoors.Add(hinge);
            m_LockerDoorRenderers.Add(hinge.GetComponentsInChildren<Renderer>());
        }

        void BuildBunker()
        {
            var root = new GameObject("Bunker").transform;
            root.position = ZoneLayout.BunkerOrigin;
            var concrete = new Color(0.42f, 0.42f, 0.4f);
            Procedural.Box("Piso", root, new Vector3(0f, -0.1f, 0f), new Vector3(14f, 0.2f, 10f), new Color(0.25f, 0.25f, 0.24f));
            Procedural.Box("Techo", root, new Vector3(0f, 3.3f, 0f), new Vector3(14f, 0.2f, 10f), concrete);
            Procedural.Box("ParedN", root, new Vector3(0f, 1.6f, 5.1f), new Vector3(14f, 3.2f, 0.2f), concrete);
            Procedural.Box("ParedS", root, new Vector3(0f, 1.6f, -5.1f), new Vector3(14f, 3.2f, 0.2f), concrete);
            Procedural.Box("ParedE", root, new Vector3(7.1f, 1.6f, 0f), new Vector3(0.2f, 3.2f, 10f), concrete);
            Procedural.Box("ParedO", root, new Vector3(-7.1f, 1.6f, 0f), new Vector3(0.2f, 3.2f, 10f), concrete);
            // Puerta de salida (decorativa: los de campo "salen" al empezar la noche)
            Procedural.Box("Escotilla", root, new Vector3(0f, 1.1f, -4.95f), new Vector3(1.6f, 2.2f, 0.15f), new Color(0.3f, 0.35f, 0.3f), false);

            // Dos compuertas por donde puede entrar la criatura (izquierda y derecha mirando a la consola).
            for (int i = 0; i < 2; i++)
            {
                var hl = GameState.HatchLocal(i);
                Procedural.Box("Hueco" + i, root, new Vector3(hl.x, 1.05f, -4.98f), new Vector3(1.5f, 2.1f, 0.05f), new Color(0.02f, 0.02f, 0.02f), false);
                Procedural.Box("Marco" + i + "a", root, new Vector3(hl.x - 0.85f, 1.1f, -4.95f), new Vector3(0.2f, 2.3f, 0.2f), new Color(0.35f, 0.3f, 0.2f), false);
                Procedural.Box("Marco" + i + "b", root, new Vector3(hl.x + 0.85f, 1.1f, -4.95f), new Vector3(0.2f, 2.3f, 0.2f), new Color(0.35f, 0.3f, 0.2f), false);
                var door = Procedural.Box("Compuerta" + i, root, new Vector3(hl.x, 2.9f, -4.82f), new Vector3(1.5f, 2.1f, 0.12f), new Color(0.45f, 0.4f, 0.15f));
                Interactable.Add(door, InteractKind.Hatch, i);
                m_Hatches[i] = door.transform;
                Label(root, i == 0 ? "COMPUERTA IZQ. (Z)" : "COMPUERTA DER. (C)", new Vector3(hl.x, 2.55f, -4.7f), 0.14f, Quaternion.Euler(0f, 180f, 0f));
            }


            // Consola
            var desk = Procedural.Box("Consola", root, new Vector3(0f, 0.5f, 4.2f), new Vector3(3.4f, 1f, 1.2f), new Color(0.2f, 0.22f, 0.25f));
            Interactable.Add(desk, InteractKind.Console);
            var monitor = Procedural.Box("Monitor", root, new Vector3(0f, 1.7f, 4.6f), new Vector3(2.4f, 1.35f, 0.08f), Color.black, false);
            var mr = monitor.GetComponent<Renderer>();
            mr.material = Procedural.UniqueMat(Color.white, 0f);
            mr.material.mainTexture = SecurityCameras.FeedTexture;
            mr.material.EnableKeyword("_EMISSION");
            mr.material.SetTexture("_EmissionMap", SecurityCameras.FeedTexture);
            mr.material.SetColor("_EmissionColor", Color.white * 0.8f);
            m_MonitorMat = mr.material;
            var radioLamp = Procedural.Prim(PrimitiveType.Sphere, "LuzRadio", root, new Vector3(1.4f, 1.1f, 4.0f), Vector3.one * 0.18f, Color.red, false, 0.2f);
            m_RadioLamp = radioLamp.GetComponent<Renderer>();
            var powerLamp = Procedural.Prim(PrimitiveType.Sphere, "LuzEnergia", root, new Vector3(-1.4f, 1.1f, 4.0f), Vector3.one * 0.18f, Color.green, false, 1f);
            m_PowerLamp = powerLamp.GetComponent<Renderer>();
            Label(root, "CONSOLA", new Vector3(0f, 2.6f, 4.9f), 0.25f);

            // Generador
            var gen = Procedural.Prim(PrimitiveType.Cylinder, "Generador", root, new Vector3(5.6f, 0.7f, 0f), new Vector3(1.3f, 0.7f, 1.3f), new Color(0.35f, 0.45f, 0.3f));
            Interactable.Add(gen, InteractKind.Generator);
            m_Crank = Procedural.Box("Manivela", root, new Vector3(4.8f, 1.2f, 0f), new Vector3(0.1f, 0.8f, 0.1f), Color.gray, false).transform;
            m_GeneratorHum = Procedural.Source(gen, Procedural.Hum(), true, 1f, 12f, 0.6f);
            Label(root, "GENERADOR", new Vector3(5.6f, 2.1f, 0f), 0.2f, Quaternion.Euler(0f, 90f, 0f));

            // Caja de fusibles
            Procedural.Box("CajaFusibles", root, new Vector3(-6.85f, 1.5f, 0f), new Vector3(0.2f, 1.4f, 2.8f), new Color(0.3f, 0.3f, 0.32f));
            var fuses = GameState.AllFuses;
            for (int i = 0; i < fuses.Length; i++)
            {
                float z = -1.1f + i * 0.55f;
                var sw = Procedural.Box("Fusible" + fuses[i], root, new Vector3(-6.7f, 1.5f, z), new Vector3(0.15f, 0.35f, 0.3f), Color.green, true, 1f);
                Interactable.Add(sw, InteractKind.Fuse, (int)fuses[i]);
                m_FuseSwitches[(int)fuses[i]] = sw.GetComponent<Renderer>();
                Label(root, GameState.FuseName(fuses[i]).Substring(0, 3), new Vector3(-6.6f, 1.85f, z), 0.12f, Quaternion.Euler(0f, -90f, 0f));
            }
            Label(root, "FUSIBLES", new Vector3(-6.6f, 2.4f, 0f), 0.2f, Quaternion.Euler(0f, -90f, 0f));

            // Luces del búnker
            m_BunkerLights = new Light[2];
            for (int i = 0; i < 2; i++)
            {
                var l = new GameObject("LuzBunker" + i).AddComponent<Light>();
                l.transform.SetParent(root, false);
                l.transform.localPosition = new Vector3(i == 0 ? -3f : 3f, 3f, 0.5f);
                l.type = LightType.Point;
                l.range = 10f;
                l.intensity = 1.3f;
                l.color = new Color(1f, 0.85f, 0.6f);
                m_BunkerLights[i] = l;
            }
        }

        static void Label(Transform parent, string text, Vector3 localPos, float size, Quaternion? rot = null)
        {
            var go = new GameObject("Texto " + text);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = rot ?? Quaternion.identity;
            var tm = go.AddComponent<TextMesh>();
            tm.text = text;
            // Con fontSize 48 cada letra mide unas 5 veces characterSize: lo compensamos
            // para que "size" sea más o menos la altura de la letra en metros.
            tm.characterSize = size * 0.2f;
            tm.fontSize = 48;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.color = new Color(0.9f, 0.9f, 0.8f);
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null)
            {
                tm.font = font;
                go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            }
        }

        void SetupAtmosphere()
        {
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = SenalConfig.Get.fogColor;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.skybox = null;
            foreach (var l in FindObjectsByType<Light>())
                if (l.type == LightType.Directional) { m_Moon = l; break; }
            if (m_Moon == null)
            {
                m_Moon = new GameObject("Luna").AddComponent<Light>();
                m_Moon.type = LightType.Directional;
            }
            m_Moon.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            m_Moon.intensity = 0.06f;
            m_Moon.color = new Color(0.6f, 0.7f, 1f);
            m_Moon.shadows = LightShadows.None;
        }

        // ================= reflejar el estado =================
        void Update()
        {
            var gs = GameState.Instance;
            if (gs != null && gs.IsSpawned && gs.MapIndex.Value != m_BuiltMap) SyncMap();
            UpdateLockerDoors();
            var cfg = SenalConfig.Get;
            var local = SenalPlayer.Local;
            bool night = gs != null && gs.IsNight;

            // Niebla y ambiente según el rol (cada computadora decide la suya).
            bool seesClear = !night || local == null || local.IsOperatorRole || !local.Alive.Value;
            RenderSettings.fogDensity = seesClear ? cfg.fogDensityOperator : cfg.fogDensityExplorer;
            RenderSettings.ambientLight = seesClear ? new Color(0.1f, 0.1f, 0.11f) : new Color(0.02f, 0.02f, 0.025f);
            if (m_MainCam == null) m_MainCam = Camera.main;
            if (m_MainCam != null)
            {
                m_MainCam.clearFlags = CameraClearFlags.SolidColor;
                m_MainCam.backgroundColor = cfg.fogColor;
            }

            // Puertas
            for (int i = 0; i < 3; i++)
            {
                bool closed = gs != null && gs.IsDoorClosed(i);
                var p = m_Doors[i].localPosition;
                p.y = Mathf.MoveTowards(p.y, closed ? 1.8f : -1.85f, Time.deltaTime * 8f);
                m_Doors[i].localPosition = p;
            }

            // Piezas
            for (int i = 0; i < m_PieceViews.Count; i++)
            {
                bool show = night && gs.Pieces != null && i < gs.Pieces.Count && gs.Pieces[i].state == PieceState.OnGround && gs.IsRevealed(i);
                if (m_PieceViews[i].activeSelf != show) m_PieceViews[i].SetActive(show);
                if (show)
                {
                    m_PieceViews[i].transform.position = gs.Pieces[i].position + Vector3.up * (0.1f * Mathf.Sin(Time.time * 2f + i));
                    m_PieceViews[i].transform.Rotate(0f, 40f * Time.deltaTime, 0f);
                }
            }
            int delivered = gs != null ? gs.Delivered.Value : 0;
            for (int i = 0; i < m_AntennaParts.Count; i++) m_AntennaParts[i].SetActive(night && i < delivered);
            m_AntennaLight.enabled = Mathf.Repeat(Time.time, 1.5f) < 0.3f;

            // Reflectores
            bool lights = gs != null && gs.LightsOn.Value && gs.FuseOk(FuseFlags.Lights) && gs.HasPower;
            bool ghost = Time.time < GameState.GhostFlickerUntil;
            foreach (var l in m_Floodlights)
            {
                bool on = lights;
                // Un fantasma cerca: el reflector se prende y apaga solo.
                if (ghost && Vector3.Distance(l.transform.position, GameState.GhostFlickerPos) < cfg.ghostFlickerRange + 6f)
                    on = Mathf.PerlinNoise(Time.time * 12f, l.transform.position.x * 0.37f + l.transform.position.z * 0.11f) > 0.5f;
                l.enabled = on;
            }

            // Sirenas
            for (int i = 0; i < 2; i++)
            {
                bool on = gs != null && gs.ActiveSiren.Value == i;
                m_SirenLights[i].enabled = on;
                if (on) m_SirenLights[i].transform.parent.Rotate(0f, 360f * Time.deltaTime, 0f, Space.World);
                if (on && !m_SirenAudio[i].isPlaying) m_SirenAudio[i].Play();
                if (!on && m_SirenAudio[i].isPlaying) m_SirenAudio[i].Stop();
            }

            // Máquinas
            int mon = gs != null && night ? gs.MachinesOn.Value : 0;
            for (int i = 0; i < m_Machines.Count; i++)
            {
                bool on = (mon & (1 << i)) != 0;
                var m = m_Machines[i];
                if (on && !m.hum.isPlaying) m.hum.Play();
                if (!on && m.hum.isPlaying) m.hum.Stop();
                if (on) m.fan.Rotate(Vector3.right, 500f * Time.deltaTime, Space.Self);
                Procedural.SetEmission(m.lamp, on ? new Color(1f, 0.6f, 0.1f) : new Color(0.3f, 0f, 0f), on ? 3f : 0.2f);
            }

            // Generador
            bool gen = gs != null && gs.GeneratorRunning.Value;
            if (gen && !m_GeneratorHum.isPlaying) m_GeneratorHum.Play();
            if (!gen && m_GeneratorHum.isPlaying) m_GeneratorHum.Stop();
            if (gen) m_Crank.RotateAround(m_Crank.parent.TransformPoint(new Vector3(4.8f, 1.2f, 0f)), Vector3.right, 400f * Time.deltaTime);

            // Fusibles
            foreach (var kv in m_FuseSwitches)
            {
                bool ok = gs == null || gs.FuseOk((FuseFlags)kv.Key);
                var col = ok ? Color.green : (Mathf.Repeat(Time.time, 0.6f) < 0.3f ? Color.red : new Color(0.3f, 0f, 0f));
                if (kv.Value.sharedMaterial.color != col) Procedural.SetEmission(kv.Value, col, 1.2f);
            }

            // Luces del búnker: titilan con poca energía, rojas sin energía.
            float power = gs != null && night ? gs.Power.Value : 100f;
            bool silent = gs != null && night && gs.BunkerSilent.Value;
            bool sealedB = gs != null && gs.BunkerSealed;
            for (int i = 0; i < 2; i++)
            {
                if (m_Hatches[i] == null) continue;
                bool closed = gs != null && night && gs.HatchClosed.Value == i;
                var lp = m_Hatches[i].localPosition;
                lp.y = Mathf.MoveTowards(lp.y, closed ? 1.05f : 2.9f, Time.deltaTime * 8f);
                m_Hatches[i].localPosition = lp;
            }
            if (m_MonitorMat != null) m_MonitorMat.SetColor("_EmissionColor", sealedB ? Color.black : Color.white * 0.8f);
            foreach (var l in m_BunkerLights)
            {
                if (silent) { l.color = new Color(0.3f, 0.35f, 0.6f); l.intensity = 0.08f; }
                else if (power <= 0.01f) { l.color = new Color(0.8f, 0.1f, 0.1f); l.intensity = 0.5f; }
                else
                {
                    l.color = new Color(1f, 0.85f, 0.6f);
                    l.intensity = power < 15f && Random.value < 0.08f ? 0.2f : 1.3f;
                }
            }
            Procedural.SetEmission(m_PowerLamp, power > 15f ? Color.green : power > 0f ? Color.yellow : Color.red, 1.2f);

            // Luz de radio en la consola: prendida cuando entra o sale una transmisión.
            bool radioActive = VoiceNet.SendingRadio;
            foreach (var p in SenalPlayer.All)
            {
                var pb = p.GetComponent<VoicePlayback>();
                if (pb != null && pb.RadioActive) { radioActive = true; break; }
            }
            Procedural.SetEmission(m_RadioLamp, Color.red, radioActive ? 4f : 0.15f);
        }

        readonly List<Transform> m_LockerDoors = new List<Transform>();
        readonly List<Renderer[]> m_LockerDoorRenderers = new List<Renderer[]>();
        int m_HiddenDoor = -1;

        /// <summary>Desde adentro se mira por la rendija: la puerta propia no se dibuja (la tapa el overlay).</summary>
        void UpdateLockerDoors()
        {
            var local = SenalPlayer.Local;
            int hid = local != null && local.Alive.Value ? local.HiddenIn.Value : -1;
            if (hid == m_HiddenDoor) return;
            if (m_HiddenDoor >= 0 && m_HiddenDoor < m_LockerDoorRenderers.Count) foreach (var r in m_LockerDoorRenderers[m_HiddenDoor]) r.enabled = true;
            if (hid >= 0 && hid < m_LockerDoorRenderers.Count) foreach (var r in m_LockerDoorRenderers[hid]) r.enabled = false;
            m_HiddenDoor = hid;
        }

        /// <summary>La puerta del armario se abre y se vuelve a cerrar con un chirrido.</summary>
        public void SwingLocker(int i)
        {
            if (i < 0 || i >= m_LockerDoors.Count) return;
            StartCoroutine(SwingRoutine(m_LockerDoors[i]));
            PlayOneShot3D(Procedural.SlamClip, m_LockerDoors[i].position + Vector3.up, 0.35f);
        }

        System.Collections.IEnumerator SwingRoutine(Transform hinge)
        {
            for (float t = 0f; t < 1f; t += Time.deltaTime / 0.9f)
            {
                hinge.localRotation = Quaternion.Euler(0f, -Mathf.Sin(t * Mathf.PI) * 75f, 0f);
                yield return null;
            }
            hinge.localRotation = Quaternion.identity;
        }

        // ================= utilidades =================
        /// <summary>Petardo: cae, chisporrotea y explota (el ruido para la criatura lo pone el host).</summary>
        public static void SpawnFirecracker(Vector3 at, float fuse)
        {
            var go = Procedural.Prim(PrimitiveType.Cylinder, "Petardo", null, at + Vector3.up * 0.1f, new Vector3(0.12f, 0.12f, 0.12f), new Color(0.9f, 0.1f, 0.1f), false, 0.5f);
            var spark = new GameObject("Chispa").AddComponent<Light>();
            spark.transform.SetParent(go.transform, false);
            spark.transform.localPosition = Vector3.up * 2f;
            spark.type = LightType.Point;
            spark.color = new Color(1f, 0.7f, 0.2f);
            spark.range = 3f;
            spark.intensity = 1f;
            Instance.StartCoroutine(Instance.FirecrackerFx(go, spark, fuse));
        }

        System.Collections.IEnumerator FirecrackerFx(GameObject go, Light spark, float fuse)
        {
            var hiss = Procedural.Source(go, Procedural.HissClip, true, 1f, 15f, 0.6f);
            hiss.Play();
            float t = 0f;
            while (t < fuse)
            {
                t += Time.deltaTime;
                spark.intensity = 0.5f + Random.value * 1.5f;
                yield return null;
            }
            PlayOneShot3D(Procedural.BangClip, go.transform.position + Vector3.up, 1f);
            PlayOneShot3D(Procedural.SlamClip, go.transform.position + Vector3.up, 0.8f);
            spark.range = 14f;
            spark.intensity = 8f;
            Destroy(go.GetComponent<Renderer>());
            hiss.Stop();
            yield return new WaitForSeconds(0.12f);
            Destroy(go);
        }

        public static void PlayOneShot3D(AudioClip clip, Vector3 pos, float volume)
        {
            var go = new GameObject("Sonido");
            go.transform.position = pos;
            var s = Procedural.Source(go, clip, false, 1f, 35f, volume);
            s.Play();
            Destroy(go, clip.length + 0.1f);
        }
    }
}

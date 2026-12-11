using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Fábrica de cubos grises, materiales y sonidos generados por código.
    /// No hay assets de arte: todo sale de acá.
    /// </summary>
    public static class Procedural
    {
        static Material s_Base;
        static readonly Dictionary<int, Material> s_Cache = new Dictionary<int, Material>();

        /// <summary>Capa para objetos que sólo ven las cámaras de seguridad (gancho "copias en cámaras").</summary>
        public const int LayerOnlySecurityCams = 30;

        /// <summary>Capa que las cámaras de seguridad no ven (la criatura cuando "desaparece").</summary>
        public const int LayerHiddenFromCams = 29;

        static Material Base
        {
            get
            {
                if (s_Base == null)
                {
                    // Material guardado en Resources: así el shader entra en el build.
                    // (El material por defecto de las primitivas no alcanza: en el build
                    // el shader Standard se descarta y todo sale magenta.)
                    var asset = Resources.Load<Material>("SenalBase");
                    if (asset != null) s_Base = new Material(asset);
                    else
                    {
                        var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        s_Base = new Material(tmp.GetComponent<Renderer>().sharedMaterial);
                        Object.Destroy(tmp);
                    }
                }
                return s_Base;
            }
        }

        public static Material Mat(Color c, float emission = 0f)
        {
            int key = c.GetHashCode() ^ (emission.GetHashCode() * 31);
            if (s_Cache.TryGetValue(key, out var m) && m != null) return m;
            m = new Material(Base) { color = c };
            if (emission > 0f)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", c * emission);
            }
            s_Cache[key] = m;
            return m;
        }

        /// <summary>Material propio (no compartido) para cosas que cambian de color.</summary>
        public static Material UniqueMat(Color c, float emission = 0f)
        {
            var m = new Material(Base) { color = c };
            if (emission > 0f)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", c * emission);
            }
            return m;
        }

        public static GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 localPos, Vector3 scale, Color color, bool collider = true, float emission = 0f)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = Mat(color, emission);
            if (!collider) Object.Destroy(go.GetComponent<Collider>());
            return go;
        }

        public static GameObject Box(string name, Transform parent, Vector3 localPos, Vector3 scale, Color color, bool collider = true, float emission = 0f)
            => Prim(PrimitiveType.Cube, name, parent, localPos, scale, color, collider, emission);

        public static void SetEmission(Renderer r, Color c, float intensity)
        {
            var m = r.material; // instancia propia
            m.color = c;
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * intensity);
        }

        public static Color PlayerColor(ulong clientId)
        {
            Color[] palette =
            {
                new Color(0.95f, 0.55f, 0.15f), new Color(0.2f, 0.7f, 0.95f), new Color(0.55f, 0.9f, 0.3f),
                new Color(0.9f, 0.3f, 0.75f), new Color(0.95f, 0.9f, 0.25f), new Color(0.6f, 0.45f, 0.95f)
            };
            return palette[(int)(clientId % (ulong)palette.Length)];
        }

        // ---------- Sonidos ----------
        const int Rate = 44100;

        static AudioClip Make(string name, float seconds, System.Func<int, float, float> f)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            for (int i = 0; i < n; i++) data[i] = f(i, i / (float)Rate);
            var clip = AudioClip.Create(name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>Ruido marrón grave en loop: el "respirar" de la criatura.</summary>
        public static AudioClip Growl()
        {
            var rng = new System.Random(7);
            float b = 0f;
            return Make("gruñido", 3f, (i, t) =>
            {
                b = Mathf.Clamp(b + ((float)rng.NextDouble() * 2f - 1f) * 0.06f, -1f, 1f);
                float env = 0.6f + 0.4f * Mathf.Sin(t * Mathf.PI * 2f / 3f * 2f);
                return b * 0.8f * env;
            });
        }

        /// <summary>Sirena que sube y baja.</summary>
        public static AudioClip Siren()
        {
            float phase = 0f;
            return Make("sirena", 2f, (i, t) =>
            {
                float freq = 600f + 400f * Mathf.Sin(t * Mathf.PI);
                phase += freq / Rate;
                return Mathf.Sign(Mathf.Sin(phase * Mathf.PI * 2f)) * 0.35f;
            });
        }

        static AudioClip s_Bang;
        /// <summary>Golpe ya generado (se reusa).</summary>
        public static AudioClip BangClip => s_Bang != null ? s_Bang : (s_Bang = Bang());

        /// <summary>Golpe seco (puerta, la criatura golpeando).</summary>
        public static AudioClip Bang()
        {
            var rng = new System.Random(3);
            return Make("golpe", 0.5f, (i, t) =>
            {
                float env = Mathf.Exp(-t * 12f);
                return (((float)rng.NextDouble() * 2f - 1f) * 0.6f + Mathf.Sin(t * 70f * Mathf.PI * 2f) * 0.8f) * env;
            });
        }

        static AudioClip s_Step;
        /// <summary>Paso pesado y seco de la criatura.</summary>
        public static AudioClip FootstepClip => s_Step != null ? s_Step : (s_Step = Make("paso", 0.35f, (i, t) =>
        {
            float env = Mathf.Exp(-t * 18f);
            float thump = Mathf.Sin(t * 48f * Mathf.PI * 2f) * 0.9f;
            float scrape = (Mathf.PerlinNoise(t * 900f, 0.3f) * 2f - 1f) * 0.35f * Mathf.Exp(-t * 9f);
            return (thump * env + scrape) * 0.9f;
        }));

        static AudioClip s_Machine;
        /// <summary>Máquina de fábrica: golpeteo grave y zumbido (en loop).</summary>
        public static AudioClip MachineClip => s_Machine != null ? s_Machine : (s_Machine = MakeMachine());
        static AudioClip MakeMachine()
        {
            var rng = new System.Random(31);
            return Make("maquina", 1.2f, (i, t) =>
            {
                float hum = Mathf.Sin(t * 60f * Mathf.PI * 2f) * 0.35f + Mathf.Sin(t * 120f * Mathf.PI * 2f) * 0.15f;
                float beat = Mathf.Repeat(t, 0.3f);
                float thump = Mathf.Sin(beat * 90f * Mathf.PI * 2f) * Mathf.Exp(-beat * 25f) * 0.6f;
                float hiss = ((float)rng.NextDouble() * 2f - 1f) * 0.08f;
                return hum + thump + hiss;
            });
        }

        static AudioClip s_Scratch;
        /// <summary>Uñas rascando metal: raspones cortos e irregulares.</summary>
        public static AudioClip ScratchClip => s_Scratch != null ? s_Scratch : (s_Scratch = MakeScratch());
        static AudioClip MakeScratch()
        {
            var rng = new System.Random(21);
            float lp = 0f;
            return Make("rasguño", 0.7f, (i, t) =>
            {
                float n = (float)rng.NextDouble() * 2f - 1f;
                lp += (n - lp) * 0.6f;
                float stroke = Mathf.Repeat(t, 0.23f) / 0.23f;
                float env = Mathf.Sin(stroke * Mathf.PI) * (0.6f + 0.4f * Mathf.Sin(t * 9f));
                float squeal = Mathf.Sin(t * (1300f + 400f * stroke) * Mathf.PI * 2f) * 0.18f;
                return (lp * 0.8f + squeal) * env;
            });
        }

        static AudioClip s_Gasp;
        /// <summary>Jadeo: aire soltado de golpe.</summary>
        public static AudioClip GaspClip => s_Gasp != null ? s_Gasp : (s_Gasp = MakeGasp());
        static AudioClip MakeGasp()
        {
            var rng = new System.Random(9);
            float lp = 0f;
            return Make("jadeo", 0.9f, (i, t) =>
            {
                float n = (float)rng.NextDouble() * 2f - 1f;
                lp += (n - lp) * 0.25f;
                float env = Mathf.Sin(Mathf.Clamp01(t / 0.9f) * Mathf.PI) * (t < 0.3f ? 1.3f : 0.8f);
                return lp * env * 1.6f;
            });
        }

        static AudioClip s_Slam, s_Hiss;
        /// <summary>Portazo metálico largo (también lo usa el petardo).</summary>
        public static AudioClip SlamClip => s_Slam != null ? s_Slam : (s_Slam = Slam());
        static AudioClip Slam()
        {
            var rng = new System.Random(5);
            return Make("portazo", 1.2f, (i, t) =>
            {
                float hit = ((float)rng.NextDouble() * 2f - 1f) * Mathf.Exp(-t * 20f);
                float ring = (Mathf.Sin(t * 180f * Mathf.PI * 2f) * 0.5f + Mathf.Sin(t * 247f * Mathf.PI * 2f) * 0.35f + Mathf.Sin(t * 55f * Mathf.PI * 2f) * 0.6f) * Mathf.Exp(-t * 3.5f);
                return Mathf.Clamp(hit * 0.9f + ring * 0.8f, -1f, 1f);
            });
        }

        /// <summary>Chisporroteo de mecha.</summary>
        public static AudioClip HissClip => s_Hiss != null ? s_Hiss : (s_Hiss = Make("mecha", 1f, (i, t) =>
        {
            float n = Mathf.PerlinNoise(t * 3000f, 0.7f) * 2f - 1f;
            return n * 0.4f * (0.6f + 0.4f * Mathf.Sin(t * 37f));
        }));

        /// <summary>Chillido de radios que se pisan.</summary>
        public static float Screech(int i, float t) => Mathf.Sign(Mathf.Sin(t * (2400f + 600f * Mathf.Sin(t * 23f)) * Mathf.PI * 2f)) * 0.35f;

        static AudioClip s_Beep;
        /// <summary>Pitido de la baliza (tres bips agudos).</summary>
        public static AudioClip BeepClip => s_Beep != null ? s_Beep : (s_Beep = Make("baliza", 0.9f, (i, t) =>
        {
            float local = Mathf.Repeat(t, 0.3f);
            float env = local < 0.15f ? 1f - local / 0.15f : 0f;
            return Mathf.Sin(t * 1800f * Mathf.PI * 2f) * 0.45f * env;
        }));

        /// <summary>Clic de la radio al empezar o terminar de transmitir.</summary>
        public static AudioClip Click()
        {
            var rng = new System.Random(11);
            return Make("clic", 0.08f, (i, t) => ((float)rng.NextDouble() * 2f - 1f) * Mathf.Exp(-t * 60f) * 0.5f);
        }

        /// <summary>Zumbido del generador cuando lo giran.</summary>
        public static AudioClip Hum()
        {
            return Make("zumbido", 1f, (i, t) => (Mathf.Sin(t * 55f * Mathf.PI * 2f) * 0.5f + Mathf.Sin(t * 110f * Mathf.PI * 2f) * 0.25f) * 0.5f);
        }

        public static AudioSource Source(GameObject go, AudioClip clip, bool loop, float spatial, float maxDistance = 30f, float volume = 1f)
        {
            var s = go.AddComponent<AudioSource>();
            s.clip = clip;
            s.loop = loop;
            s.spatialBlend = spatial;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = 1f;
            s.maxDistance = maxDistance;
            s.volume = volume;
            s.playOnAwake = false;
            s.dopplerLevel = 0f;
            return s;
        }
    }
}

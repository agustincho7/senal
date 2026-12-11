namespace Senal
{
    /// <summary>
    /// La campaña: noches seguidas con el mismo grupo. Si ganan una noche pasan a la siguiente y la
    /// criatura se acuerda de lo que aprendió; si pierden (todos atrapados), todo vuelve a la noche 1
    /// y la criatura arranca de cero. Cada noche suma un lugar y una regla nueva.
    /// Tiempos de referencia: una noche de 8 a 12 minutos, la campaña completa de 50 a 60.
    /// </summary>
    public static class Campaign
    {
        public class NightDef
        {
            public string Name;
            public int Map;
            public int Pieces;
            /// <summary>Si la criatura puede atacar el búnker esta noche.</summary>
            public bool Raids;
            /// <summary>Máquinas ruidosas que se prenden y apagan solas.</summary>
            public bool Machines;
            /// <summary>Conductas que la criatura tiene habilitadas para aprender a partir de esta noche.</summary>
            public CreatureDirector.Skill[] Unlocks;
            /// <summary>Minutos ideales que dura la noche (el Director aprieta o afloja para acercarse).</summary>
            public float TargetMinutes;
            /// <summary>Lo que dice la radio al empezar.</summary>
            public string Intro;
            /// <summary>Consejos que da la radio durante la noche (segundo, texto). La noche 1 es el tutorial disimulado.</summary>
            public (float at, string text)[] Tips;
            /// <summary>Transmisión que se escucha al ganar la noche: un pedazo de la historia de la señal.</summary>
            public string Story;
        }

        public static readonly NightDef[] Nights =
        {
            new NightDef
            {
                Name = "Pueblo en la niebla", Map = 0, Pieces = 3, Raids = false, Machines = false, TargetMinutes = 9f,
                Unlocks = new[] { CreatureDirector.Skill.IgnoreDecoys, CreatureDirector.Skill.PatrolEscapes },
                Intro = "Noche 1 · Pueblo en la niebla. Hay que levantar la antena: encuentren las piezas.",
                Tips = new[]
                {
                    (20f, "Radio: \"...no ve. Oye. Caminen, no corran, y hablen bajito.\""),
                    (75f, "Radio: \"Si la sienten cerca, escóndanse: armario, debajo de una mesa o en un conducto.\""),
                    (130f, "Radio: \"Adentro aguanten la respiración (Espacio) cuando pase al lado.\""),
                    (200f, "Radio: \"Un petardo (T) o una sirena la mandan para otro lado... pero aprende.\""),
                },
                Story = "TRANSMISIÓN RECUPERADA · 03:12\n\"...si alguien escucha esto: la estación no dejó de emitir cuando se fue la luz. " +
                        "Siguió. Una sola frecuencia, siempre la misma. Los perros fueron los primeros en irse del pueblo...\"",
            },
            new NightDef
            {
                Name = "Fábrica", Map = 1, Pieces = 4, Raids = true, Machines = true, TargetMinutes = 10f,
                Unlocks = new[] { CreatureDirector.Skill.LockerSearch, CreatureDirector.Skill.FavoriteLocker },
                Intro = "Noche 2 · Fábrica. Las máquinas tapan las voces y los pasos... y lo que viene de afuera también.",
                Tips = new[]
                {
                    (30f, "Radio: \"Cerca de una máquina prendida no los oye. Úsenlas, pero se apagan solas.\""),
                    (110f, "Radio: \"Operador: si oís rascar una compuerta, escuchá de qué lado viene y cerrá esa.\""),
                },
                Story = "TRANSMISIÓN RECUPERADA · 04:47\n\"...la fábrica armaba los repetidores para la estación. Los últimos salieron mal: " +
                        "devolvían algo que nadie había mandado. Lo escuchamos una noche entera. Al otro día, la mitad del turno no volvió...\"",
            },
        };

        public static int Count => Nights.Length;
        public static NightDef Get(int i) => Nights[UnityEngine.Mathf.Clamp(i, 0, Nights.Length - 1)];

        /// <summary>Transmisión al completar toda la campaña.</summary>
        public const string Ending = "TRANSMISIÓN COMPLETA\n\"...la antena levantó la señal entera. No era un pedido de ayuda: era un llamado. " +
                                     "Y algo, del otro lado de la niebla, lo contestó.\"\n(Fin del prototipo: la campaña vuelve a empezar.)";
        public const string LostText = "Se perdió la señal. La criatura se olvidó de todo, y ustedes vuelven a la noche 1.";

        /// <summary>(Banco de pruebas y prueba rápida) La criatura puede aprender todo, sin importar la noche.</summary>
        public static bool AllSkills;

        /// <summary>¿Esta conducta está habilitada en la noche dada? (las de noches anteriores también).</summary>
        public static bool SkillUnlocked(CreatureDirector.Skill s, int night)
        {
            if (AllSkills || night >= Nights.Length) return true;
            for (int i = 0; i <= night && i < Nights.Length; i++)
                foreach (var u in Nights[i].Unlocks) if (u == s) return true;
            return false;
        }
    }
}

namespace Senal
{
    /// <summary>Azar con semilla (para que el banco de pruebas pueda repetir partidas). Sin semilla, es al azar.</summary>
    public static class SenalRandom
    {
        static System.Random s_Master = new System.Random();
        public static int? CurrentSeed { get; private set; }
        public static void Seed(int seed) { s_Master = new System.Random(seed); CurrentSeed = seed; UnityEngine.Random.InitState(seed); }
        public static System.Random Make() => new System.Random(s_Master.Next());
    }
}

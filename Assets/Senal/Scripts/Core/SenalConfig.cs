using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Todos los números para balancear en un solo lugar.
    /// El asset vive en Assets/Senal/Resources/SenalConfig.asset (lo crea "Señal > Preparar proyecto").
    /// Los valores de servidor (criatura, energía, fusibles) los decide el host; el resto es local.
    /// </summary>
    [CreateAssetMenu(menuName = "Señal/Config", fileName = "SenalConfig")]
    public class SenalConfig : ScriptableObject
    {
        [Header("Jugador")]
        public float walkSpeed = 3.2f;
        public float sprintSpeed = 5.8f;
        public float mouseSensitivity = 2.0f;
        public float interactDistance = 2.8f;

        [Header("Niebla y luz")]
        [Tooltip("Densidad de niebla para los de campo. 0.1 = se ve unos 15 m.")]
        public float fogDensityExplorer = 0.10f;
        [Tooltip("Densidad para el Operador (búnker y cámaras).")]
        public float fogDensityOperator = 0.03f;
        public Color fogColor = new Color(0.07f, 0.08f, 0.09f);
        public float flashlightRange = 16f;
        public float flashlightAngle = 55f;

        [Header("Voz y radio")]
        [Tooltip("Retraso de la radio en segundos (el doc dice 1 a 2 s).")]
        public float radioDelaySeconds = 1.0f;
        [Tooltip("Distancia máxima a la que se escucha la voz por proximidad.")]
        public float proximityVoiceRange = 22f;
        [Tooltip("Volumen mínimo (RMS) para que el micrófono abierto transmita.")]
        public float voiceActivationThreshold = 0.015f;
        [Tooltip("A cuántos metros de la criatura la radio empieza a tener estática.")]
        public float radioInterferenceRange = 14f;

        [Header("Criatura (lo usa el host)")]
        public float creatureWanderSpeed = 1.8f;
        public float creatureInvestigateSpeed = 3.4f;
        public float creatureChaseSpeed = 5.0f;
        [Tooltip("Hasta dónde llega un sonido de volumen 1.")]
        public float hearingRange = 40f;
        [Tooltip("Volumen percibido mínimo para que la criatura reaccione.")]
        public float hearingThreshold = 0.07f;
        [Tooltip("Si escucha a un jugador más cerca que esto, lo persigue.")]
        public float chaseStartDistance = 14f;
        [Tooltip("Segundos que sigue persiguiendo sin volver a escuchar al jugador.")]
        public float chaseMemorySeconds = 3.5f;
        public float killDistance = 1.3f;
        [Tooltip("Multiplica el volumen del micrófono antes de dárselo a la criatura.")]
        public float micLoudnessGain = 4f;
        [Tooltip("Cuando alguien habla por radio, las radios de los demás suenan con este factor y la criatura las escucha.")]
        public float radioSpeakerNoiseFactor = 0.5f;
        public float sprintNoise = 0.3f;
        public float doorSlamNoise = 0.6f;
        public float sirenNoise = 4f;
        public float sirenDuration = 6f;
        public float screamTestNoise = 1f;

        [Header("Operador (lo usa el host)")]
        public float maxPower = 100f;
        public float startPower = 70f;
        public float generatorChargePerSecond = 7f;
        public float drainBasePerSecond = 0.3f;
        public float drainLightsPerSecond = 1.4f;
        public float doorCost = 4f;
        public float sirenCost = 15f;
        public float doorCooldown = 2.5f;
        public float firstFuseDelay = 60f;
        public float fuseMinInterval = 45f;
        public float fuseMaxInterval = 100f;

        [Header("Objetivo")]
        [Range(1, 6)] public int pieceCount = 4;

        static SenalConfig s_Instance;
        public static SenalConfig Get
        {
            get
            {
                if (s_Instance == null)
                {
                    s_Instance = Resources.Load<SenalConfig>("SenalConfig");
                    if (s_Instance == null) s_Instance = CreateInstance<SenalConfig>();
                }
                return s_Instance;
            }
        }
    }
}

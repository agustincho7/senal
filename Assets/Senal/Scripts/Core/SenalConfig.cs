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
        public float radioDelaySeconds = 1.5f;
        [Tooltip("Distancia máxima a la que se escucha la voz por proximidad.")]
        public float proximityVoiceRange = 22f;
        [Tooltip("Volumen mínimo (RMS) para que el micrófono abierto transmita.")]
        public float voiceActivationThreshold = 0.015f;
        [Tooltip("A cuántos metros de la criatura la radio empieza a tener estática.")]
        public float radioInterferenceRange = 14f;
        [Tooltip("Probabilidad de que se corte un pedacito de la radio (0 a 1). Cerca de la criatura se corta más.")]
        public float radioDropoutChance = 0.08f;

        [Header("Criatura (lo usa el host)")]
        [Tooltip("Segundos al empezar la noche en que la criatura no oye nada y deambula.")]
        public float creatureGraceSeconds = 40f;
        public float creatureWanderSpeed = 1.8f;
        public float creatureInvestigateSpeed = 3.0f;
        [Tooltip("Correr (sprintSpeed) es más rápido: si te guían bien, te escapás.")]
        public float creatureChaseSpeed = 4.6f;
        [Tooltip("Qué tan mal ubica un sonido: error en metros por cada metro de distancia.")]
        public float hearingImprecision = 0.25f;
        [Tooltip("Hasta dónde llega un sonido de volumen 1.")]
        public float hearingRange = 32f;
        [Tooltip("Volumen percibido mínimo para que la criatura reaccione.")]
        public float hearingThreshold = 0.07f;
        [Tooltip("Si escucha a un jugador más cerca que esto, lo persigue.")]
        public float chaseStartDistance = 14f;
        [Tooltip("Segundos que sigue persiguiendo sin volver a escuchar al jugador.")]
        public float chaseMemorySeconds = 3.5f;
        public float killDistance = 1.3f;

        [Header("Criatura impredecible (lo usa el host)")]
        [Tooltip("Segundos mínimos entre una sorpresa y otra.")]
        public float trickCooldown = 20f;
        [Tooltip("Al llegar a investigar un ruido: chance de quedarse quieta y callada (emboscada).")]
        [Range(0, 1)] public float ambushChance = 0.35f;
        public float ambushMinSeconds = 6f;
        public float ambushMaxSeconds = 14f;
        [Tooltip("Durante la emboscada, si oye a alguien más cerca que esto, salta encima.")]
        public float ambushPounceDistance = 9f;
        [Tooltip("Al empezar a perseguir: chance de amagar (corre fuerte, frena y se va).")]
        [Range(0, 1)] public float feintChance = 0.25f;
        [Tooltip("Chance por segundo de abandonar la persecución e ir hacia otro ruido o a otra parte.")]
        [Range(0, 1)] public float abandonChasePerSecond = 0.04f;
        [Tooltip("Cada vez que usan la sirena, sube esta chance de que la ignore.")]
        [Range(0, 1)] public float sirenHabituation = 0.2f;
        [Range(0, 1)] public float sirenMaxIgnoreChance = 0.85f;
        [Tooltip("Cada cuántos segundos sin sirena se olvida de un uso (deja de estar acostumbrada).")]
        public float sirenForgetSeconds = 90f;
        [Tooltip("Chance por minuto de desaparecer del radar y las cámaras un rato (el radar da una marca falsa).")]
        [Range(0, 1)] public float cloakChancePerMinute = 0.5f;
        public float cloakSeconds = 15f;
        [Tooltip("A cuántos metros la linterna empieza a parpadear por la criatura.")]
        public float flashlightFlickerRange = 12f;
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
        [Tooltip("Segundos que un ruido queda marcado en el radar del Operador.")]
        public float radarPingSeconds = 4f;
        [Tooltip("Volumen mínimo para que un ruido aparezca en el radar.")]
        public float radarThreshold = 0.15f;
        [Tooltip("Barrido de radar: muestra más o menos dónde está la criatura.")]
        public float radarSweepCost = 4f;
        public float radarSweepCooldown = 5f;
        [Tooltip("Error en metros de la posición que da el barrido.")]
        public float radarSweepError = 6f;
        public float firstFuseDelay = 60f;
        public float fuseMinInterval = 45f;
        public float fuseMaxInterval = 100f;

        [Header("Objetivo")]
        [Range(1, 6)] public int pieceCount = 4;

        [Header("Director de la criatura, estilo Alien (lo usa el host)")]
        [Tooltip("El Director sabe dónde está cada uno, no persigue: le pasa pistas vagas a la criatura y maneja olas de tensión y calma.")]
        public bool directorEnabled = true;
        [Tooltip("Medidor de amenaza de cada jugador (0 a este valor). Si alguien lo llena, el Director aleja a la criatura.")]
        public float menaceMax = 100f;
        public float menaceChasePerSecond = 6f;
        [Tooltip("Cuánto sube por segundo con la criatura pegada (baja con la distancia hasta menaceProximityRange).")]
        public float menaceProximityPerSecond = 6f;
        public float menaceProximityRange = 12f;
        public float menaceDecayPerSecond = 3f;
        [Tooltip("Respiro: segundos que la criatura se aleja después de un pico de tensión.")]
        public float relaxMinSeconds = 25f;
        [Tooltip("Intensidad mínima y máxima del Director adaptativo (1 = normal).")]
        public float directorMinIntensity = 0.6f;
        public float directorMaxIntensity = 1.5f;
        public float relaxMaxSeconds = 40f;
        [Tooltip("Durante el respiro se va al menos a esta distancia de todos.")]
        public float relaxMinDistance = 28f;
        [Tooltip("Cada cuánto el Director le pasa una pista si la criatura anda sin rumbo.")]
        public float hintIntervalSeconds = 20f;
        [Tooltip("Si nadie la tuvo cerca en este tiempo, la pista es más precisa.")]
        public float boredSeconds = 35f;
        public float presenceRange = 16f;
        [Tooltip("Radio de la zona de la pista: grande al principio, más chica si hace rato que nadie la ve.")]
        public float hintRadiusMax = 14f;
        public float hintRadiusMin = 5f;
        [Tooltip("Preferencias al elegir a quién mandarla: al que hace ruido, al que está solo, evitar al que ya sufrió y no repetir.")]
        public float hintPreferNoise = 1.5f;
        public float hintPreferAlone = 1f;
        public float hintAvoidMenace = 1.2f;
        public float hintRepeatPenalty = 0.8f;
        [Tooltip("Si un jugador se lleva más de esta parte de la presión reciente, el Director manda la criatura hacia el que menos sufrió.")]
        public float pressureRebalanceShare = 0.5f;
        [Tooltip("Qué tan rápido suelta una persecución contra alguien que ya se llevó demasiada presión.")]
        public float pressureAbandonPerSecond = 1.2f;
        [Tooltip("La criatura ve de cerca: a esta distancia siempre, y más lejos si tenés la linterna prendida y la mirás de frente.")]
        public float creatureSightRange = 4.5f;
        public float creatureFlashlightSightRange = 11f;
        public float creatureSightAngle = 110f;
        [Tooltip("Puntos que revisa al buscar en una zona.")]
        public int searchPoints = 4;

        [Header("Mapa")]
        [Tooltip("Contenedores en las zonas abiertas (las 'o' del mapa). Apagados mientras se prueba.")]
        public bool containersEnabled = false;

        [Header("Bots de campo (para probar solo; los maneja el host)")]
        public int maxBots = 3;
        [Tooltip("Cada cuánto un bot habla o hace ruido (segundos, al azar entre los dos).")]
        public float botNoiseMinSeconds = 12f;
        public float botNoiseMaxSeconds = 35f;
        [Tooltip("Probabilidad de que un bot perseguido se meta en un armario cercano en vez de correr.")]
        public float botHideChance = 0.55f;
        [Tooltip("Probabilidad de que vuelva a su armario de siempre (para que la criatura aprenda el patrón).")]
        public float botRepeatLockerChance = 0.6f;
        [Tooltip("Qué tan bien aguanta la respiración (0 nunca, 1 siempre que la criatura está cerca).")]
        public float botBreathSkill = 0.7f;
        [Tooltip("Cuántos escondites revisa como mucho cuando sabe que alguien se escondió por la zona (+1 si aprendió).")]
        public int searchHidingChecks = 1;
        [Tooltip("Radio (m) alrededor de donde lo perdió en el que considera escondites candidatos.")]
        public float hideSearchRadius = 8f;
        [Tooltip("Cuánto más probable es revisar el escondite de donde oyó el ruido (1 = no lo distingue).")]
        public float heardHideBias = 1.8f;
        [Tooltip("Segundos que se tarda en gatear de una punta a la otra de un conducto.")]
        public float ventCrawlSeconds = 3f;
        [Tooltip("Ruido metálico al gatear por el conducto (se oye en las dos puntas).")]
        public float ventCrawlNoise = 0.3f;
        [Tooltip("En el respiro sólo se da vuelta si alguien hace ruido a menos de esta distancia (metros).")]
        public float relaxReengageDistance = 2.5f;
        [Tooltip("Si en el respiro se dio vuelta, cuánto persigue antes de volver a alejarse.")]
        public float relaxChaseMaxSeconds = 5f;
        [Tooltip("Cuántos segundos golpea una puerta cerrada antes de cansarse e irse por otro lado.")]
        public float poundGiveUpSeconds = 8f;
        [Tooltip("Después de cansarse, cuánto tiempo evita volver a golpear puertas.")]
        public float poundAvoidSeconds = 20f;
        [Tooltip("(Banco de pruebas) Cada cuántos segundos el Operador simulado marca una pieza.")]
        public float benchOperatorMarkMin = 15f;
        public float benchOperatorMarkMax = 35f;
        [Tooltip("Hasta dónde ve un bot una pieza con la linterna prendida (sin linterna, menos de la mitad).")]
        public float botSeePieceRange = 9f;
        [Tooltip("Probabilidad de que un bot se frene a mirar alrededor al llegar a cada punto.")]
        [Range(0, 1)] public float botLookAroundChance = 0.4f;
        public float botPanicDistance = 9f;

        [Header("Armarios (escondites)")]
        [Tooltip("Segundos que se aguanta la respiración (Espacio adentro del armario).")]
        public float breathHoldSeconds = 6f;
        public float breathRecoverPerSecond = 0.25f;
        [Tooltip("Si se te acaba el aire, jadeás: ruido que la criatura oye.")]
        public float gaspNoise = 0.8f;
        [Tooltip("A esta distancia la criatura oye respirar a quien está en un armario (salvo que aguante la respiración).")]
        public float lockerHearRange = 4f;
        [Tooltip("Si la criatura te ve entrar desde esta distancia, va directo a revisar ese armario.")]
        public float seeEnterLockerRange = 14f;
        public float lockerCheckSeconds = 1.4f;

        [Header("Aprendizaje de la criatura (el Director desbloquea contramedidas)")]
        public bool learningEnabled = true;
        [Tooltip("Veces que se esconden en armarios para que empiece a revisar los cercanos al buscar.")]
        public int learnHidesForLockerSearch = 2;
        [Tooltip("Usos del mismo armario para que vuelva a revisarlo por su cuenta.")]
        public int learnFavoriteLockerUses = 3;
        public float favoriteLockerVisitChance = 0.25f;
        [Tooltip("Veces que la distraen con sirenas o petardos para que empiece a ignorarlos.")]
        public int learnDecoysToIgnore = 3;
        public float learnedDecoyIgnoreChance = 0.55f;
        [Tooltip("Veces que le escapan para que patrulle las rutas de escape.")]
        public int learnEscapesForPatrol = 3;
        public float patrolEscapeChance = 0.4f;
        [Tooltip("Escondidas para que aprenda a esperar afuera del armario.")]
        public int learnHidesForWaitOutside = 4;
        public float waitOutsideSeconds = 12f;
        [Tooltip("Escapes con la linterna apagada para que aprenda a ver mejor en la oscuridad.")]
        public int learnDarkEscapes = 2;
        public float darkSightMultiplier = 1.6f;

        [Header("Búsqueda inteligente")]
        [Tooltip("Al perder el rastro, estima a dónde fuiste siguiendo tu dirección esta distancia.")]
        public float searchPredictDistance = 9f;
        public float searchRadius = 9f;

        [Header("Troleo entre los de campo (lo usa el host)")]
        public float shoveRange = 2.2f;
        public float shoveForce = 9f;
        public float shoveCooldown = 6f;
        public float shoveNoise = 0.3f;
        public int firecrackersPerPlayer = 2;
        public float throwDistance = 14f;
        public float firecrackerFuse = 1.6f;
        [Tooltip("El petardo hace mucho ruido: la criatura va para allá.")]
        public float firecrackerNoise = 2.5f;
        public float flashlightSnatchRange = 2.5f;
        public float flashlightSnatchCooldown = 10f;
        [Tooltip("Si dos hablan por radio a la vez, se tapan con un chillido. Apagado: aturdía (pedido de Agustin).")]
        public bool radioJamEnabled = false;
        [Tooltip("Ruido que hace ese chillido en las radios de los de campo (sólo si radioJamEnabled).")]
        public float radioJamNoise = 0.5f;

        [Header("Operador: altavoces y portazo (lo usa el host)")]
        [Tooltip("Hablar por un altavoz de la zona hace ruido allá (multiplica el volumen de la voz).")]
        public float speakerNoiseFactor = 1.2f;
        public float doorSlamExtraNoise = 0.5f;

        [Header("Fantasmas (lo usa el host)")]
        public float ghostCooldown = 8f;
        [Tooltip("Radio en la que el fantasma hace parpadear linternas y reflectores.")]
        public float ghostFlickerRange = 10f;
        public float ghostFlickerSeconds = 4f;
        [Tooltip("Golpe del fantasma (G): la criatura lo oye.")]
        public float ghostKnockNoise = 0.45f;

        [Header("Dron del Operador (lo usa el host)")]
        [Tooltip("Si es falso, el mapa muestra a los jugadores como antes.")]
        public bool mapHidesPlayers = true;
        [Tooltip("El mapa muestra a un jugador si está a esta distancia del dron o de una cámara que funcione.")]
        public float droneRevealRange = 14f;
        public float cameraRevealRange = 12f;
        public float droneSpeed = 4f;
        public float droneTurnSpeed = 100f;
        public float droneHeight = 2.6f;
        [Tooltip("Batería en segundos de vuelo.")]
        public float droneBatterySeconds = 70f;
        public float droneRechargePerSecond = 3f;
        [Tooltip("El zumbido del dron: la criatura lo oye.")]
        public float droneNoise = 0.25f;
        public float droneCatchDistance = 2.5f;
        [Tooltip("Segundos para tener otro dron si se cae o lo agarra la criatura.")]
        public float droneRebuildSeconds = 45f;

        [Header("Dependencia del Operador (lo usa el host)")]
        [Tooltip("Si hay Operador, los de campo no pueden ganar sin él. Sin Operador (prueba en solitario) todo queda abierto.")]
        public bool fieldNeedsOperator = true;

        [Header("Eventos de la noche")]
        [Tooltip("Eventos al azar y máquinas (el banco los apaga en los escenarios para que sean repetibles).")]
        public bool nightEventsEnabled = true;
        [Tooltip("Segundos entre eventos al azar (algo que se cae lejos de todos).")]
        public float eventMinSeconds = 70f;
        public float eventMaxSeconds = 140f;
        [Tooltip("Segundos que una máquina de la fábrica queda prendida o apagada.")]
        public float machineMinSeconds = 35f;
        public float machineMaxSeconds = 80f;
        [Tooltip("Radio (m) alrededor de una máquina prendida en el que se tapan voces y pasos.")]
        public float machineMaskRadius = 7f;
        [Tooltip("Cuánto le llega a la criatura un ruido tapado por una máquina (0 a 1).")]
        public float machineMaskFactor = 0.3f;

        [Header("Ataque al búnker")]
        [Tooltip("Si la criatura puede ir a atacar el búnker del Operador.")]
        public bool bunkerRaidsEnabled = true;
        [Tooltip("Segundos de noche (después de la gracia) antes del primer ataque posible.")]
        public float raidMinNightSeconds = 90f;
        [Tooltip("Segundos mínimos entre ataques al búnker.")]
        public float raidCooldownSeconds = 150f;
        [Tooltip("Probabilidad por segundo de ir al búnker cuando el campo está tranquilo.")]
        public float raidCalmChancePerSecond = 0.012f;
        [Tooltip("Segundos sin nadie cerca de la criatura para considerar el campo tranquilo.")]
        public float raidCalmSeconds = 35f;
        [Tooltip("Ruido acumulado del Operador (sirenas, puertas, altavoz, balizas, radio) que la hace ir al búnker.")]
        public float raidOperatorNoiseThreshold = 3f;
        [Tooltip("Segundos de pasos acercándose antes de llegar a una compuerta.")]
        public float raidApproachSeconds = 7f;
        [Tooltip("Segundos que rasca la compuerta antes de entrar.")]
        public float raidScratchSeconds = 15f;
        [Tooltip("Segundos seguidos con ESA compuerta cerrada para que se vaya.")]
        public float raidHatchHoldSeconds = 5f;
        [Tooltip("Segundos seguidos en modo silencio (y sin ruido del Operador) para que pierda el interés.")]
        public float raidSilenceSeconds = 9f;
        [Tooltip("Probabilidad de que a mitad del rasguño se cambie a la otra compuerta.")]
        public float raidSwitchChance = 0.3f;
        [Tooltip("Volumen mínimo de un ruido en el campo para atraerla de vuelta durante el ataque.")]
        public float raidLureLoudness = 0.6f;
        [Tooltip("Segundos sin Operador en la consola para que un bot vaya a tomarla.")]
        public float botTakeConsoleSeconds = 10f;
        [Tooltip("Energía que gasta marcar una pieza con la baliza.")]
        public float markCost = 6f;
        [Tooltip("Segundos que una pieza queda visible después de marcarla.")]
        public float markDuration = 25f;
        public float markCooldown = 4f;
        [Tooltip("La baliza también hace un ruido leve que la criatura escucha.")]
        public float markNoise = 0.35f;
        [Tooltip("Segundos que espera la antena a que el Operador ingrese el código.")]
        public float codeTimeout = 40f;
        [Tooltip("Código equivocado: golpe de estática en la antena que la criatura escucha.")]
        public float wrongCodeNoise = 1.2f;
        public float wrongCodePowerCost = 5f;
        [Tooltip("Las puertas arrancan cerradas: sólo el Operador abre la zona norte y el depósito sudeste.")]
        public bool doorsStartClosed = true;
        [Tooltip("Cuántas piezas se sortean, como mínimo, detrás de una puerta.")]
        [Range(0, 6)] public int minPiecesBehindDoors = 2;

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

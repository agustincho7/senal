# Dónde enganchar el gancho principal

El gancho todavía no está decidido. No hay ninguno implementado, pero el núcleo ya
tiene las puertas de entrada para los tres candidatos del doc de diseño. Esta página
dice dónde va cada uno y deja un esqueleto para arrancar.

Todo lo que tiene que ver con reglas corre en el **host** (el amigo que crea la partida).
Los clientes sólo muestran.

## Piezas disponibles

| Pieza | Archivo | Para qué sirve |
|---|---|---|
| `SenalHook` | `Scripts/Hooks/Hooks.cs` | Componente de red con `OnNightStarted`, `OnNightTick`, `OnNightEnded` (en el host). Se agrega al prefab `GameState`. |
| `SenalEvents` | `Scripts/Core/SenalEvents.cs` | Eventos: ruido emitido, voz recibida en el host (`ServerVoiceFrame`), voz por reproducirse en cada cliente (`ClientVoiceFrame`), muerte, pieza entregada, cambio de fase. |
| `VoiceNet.ServerInjectVoice` | `Scripts/Voice/VoiceNet.cs` | El host manda audio como si lo dijera un jugador, por el mismo camino que la voz real (mismo retraso, filtro, clic y luz de radio). |
| `ICameraFeedModifier` | `Scripts/Hooks/Hooks.cs` | Se llama antes de renderizar la cámara elegida y puede sumar estática. |
| Capa 30 (`Procedural.LayerOnlySecurityCams`) | `Scripts/Core/Procedural.cs` | Lo que esté en esta capa lo ven las cámaras de seguridad pero no la vista de los jugadores. |
| `IMapSource` / `IMapFilter` | `Scripts/Hooks/Hooks.cs` | Fuentes de puntos del mapa del Operador y filtros que pueden mover puntos o cambiar paredes. |
| `NoiseSystem.Emit` | `Scripts/Core/SenalEvents.cs` | Cualquier cosa puede hacer ruido para la criatura. |

## A. Voz falsa

La voz ya pasa decodificada por el host, así que grabar frases es escuchar un evento.

```csharp
using System.Collections.Generic;
using Senal;

public class VozFalsaHook : SenalHook
{
    readonly List<float[]> m_Frases = new List<float[]>();
    readonly List<float> m_Actual = new List<float>();
    float m_Silencio, m_Cooldown = 90f;

    public override void OnNightStarted() => SenalEvents.ServerVoiceFrame += Grabar;
    public override void OnNightEnded(bool gano) { SenalEvents.ServerVoiceFrame -= Grabar; m_Frases.Clear(); }

    void Grabar(ulong hablante, bool porRadio, float[] pcm)
    {
        var gs = GameState.Instance;
        if (!porRadio || !gs.IsOperator(hablante)) return; // sólo frases del Operador por radio
        m_Actual.AddRange(pcm);
        // TODO: cortar en frases cuando hay 0,4 s de silencio (pcm llega en bloques de 40 ms a 16 kHz)
    }

    public override void OnNightTick(float segundos)
    {
        m_Cooldown -= UnityEngine.Time.deltaTime;
        if (segundos < 300f || m_Cooldown > 0f || m_Frases.Count == 0) return;
        m_Cooldown = 90f;
        var frase = m_Frases[UnityEngine.Random.Range(0, m_Frases.Count)];
        var operador = GameState.Instance.OperatorId.Value;
        // Sin destinatarios = todos menos el Operador, que no escucha la imitación.
        VoiceNet.ServerInjectVoice(operador, true, frase);
    }
}
```

Agregalo al prefab `Assets/Senal/Prefabs/GameState.prefab` y listo.

## B. Copias en las cámaras

El Operador ve en una cámara a dos jugadores iguales. La copia tiene que existir sólo en
la computadora del Operador y sólo en la capa 30, que la vista de los jugadores no muestra.

1. Un `SenalHook` en el host decide cuándo y a quién copiar, y lo publica con una
   `NetworkVariable` (por ejemplo, el id del jugador y una posición).
2. Un `ICameraFeedModifier` en el cliente del Operador crea una cápsula con el color de
   ese jugador (`Procedural.PlayerColor`) en la capa 30 y la mueve en `BeforeFeedRender`.
   `ExtraStatic` puede subir la estática un poco cuando aparece, para disimular.
3. Registralo con `HookRegistry.CameraModifiers.Add(...)` en `OnNetworkSpawn`.

## C. Mapa que miente

El mapa de la consola se dibuja desde `ZoneLayout` pero pasa por los filtros:

```csharp
public class MapaMentirosoFilter : Senal.IMapFilter
{
    public char FilterCell(int x, int y, char real)
    {
        // Ejemplo: una pared que en el mapa no está.
        if (x == 11 && y == 8) return '.';
        return real;
    }

    public void FilterBlips(System.Collections.Generic.List<Senal.MapBlip> blips)
    {
        // Ejemplo: correr un poco a los jugadores en el mapa.
    }
}
```

Registralo con `HookRegistry.MapFilters.Add(new MapaMentirosoFilter())` en el cliente del
Operador. Para que el mundo real cambie (paredes nuevas que sólo ve el equipo), hay que
sumar un estado de red en un `SenalHook` y que `WorldBuilder` lo refleje.

## Mecánicas chicas que ya están o casi

- **D. Sacrificio con costo:** la sirena ya atrae a la criatura a donde esté la sirena.
  Para elegir cualquier lugar, cambiá `SirenRpc` en `GameState` para que reciba una celda.
- **E. Radio con lenguaje limitado:** `VoicePlayback.Interference()` ya calcula la
  estática; se puede cortar la voz cuando pasa cierto nivel y dejar sólo pitidos.
- **F. Micrófono real atrae a la criatura:** ya está (ver `VoiceNet.ServerHandle`).
- **Ecos (los muertos):** la regla "los muertos no se escuchan" está en
  `VoiceNet.ClientPlay`. Para que susurren por la radio, dejá pasar su voz por radio con
  más estática.

# Señal · prototipo gris

Coop de horror y comedia para amigos. Un **Operador** queda en un búnker con cámaras,
radio y una consola de puertas, sirenas y luces, con energía limitada y fusibles que saltan.
Los demás (de 1 a 5, ideal 3) salen a una zona con niebla casi a ciegas, guiados por radio,
a buscar piezas para reparar la antena. Una criatura que no ve escucha el **volumen real
del micrófono**.

Todo está hecho con cubos y cápsulas, sin arte. La prioridad es poder jugarlo entre 4 y
ver si da risa.

> **Importante:** este proyecto se escribió sin abrir Unity. El código del juego compila
> contra las librerías de Unity y Steamworks.NET, pero nunca se ejecutó. Al final está la
> lista de lo que **no está verificado**. Lo más probable es que haya que corregir
> algún detalle la primera vez que lo abran.

---

## 1. Requisitos

- **Unity 6000.7** (probado con `6000.7.0f1`). Unity 6000.7 sube solo Netcode for GameObjects a la **3.2.1** (y trae Netcode for Entities como dependencia); el proyecto compila y conecta con esa versión.
- **Git instalado** y en el PATH (Unity baja Steamworks.NET desde GitHub).
- Para jugar por Steam: **Steam abierto**, una cuenta por persona.
- Un micrófono (sin micrófono también se puede probar: la tecla **G** hace un "grito" de prueba).

## 2. Abrir el proyecto

1. Cloná el repo: `git clone https://github.com/agustincho7/senal.git`
2. En Unity Hub: **Add → Add project from disk** y elegí la carpeta `senal`.
   Si el Hub pregunta la versión, elegí tu Unity 6.
3. La primera vez tarda: baja Netcode for GameObjects y Steamworks.NET.
4. Cuando termina de compilar, un script arma solo los prefabs, la escena y los ajustes
   (vas a ver `[Señal] Listo` en la consola). Si no pasa, usá el menú
   **Señal → Preparar proyecto (prefabs, escena y ajustes)**.
5. Abrí `Assets/Senal/Scenes/Senal.unity` (o **Señal → Abrir escena**) y dale **Play**.

Si aparece un error de Input (`InvalidOperationException ... Input System`), andá a
**Edit → Project Settings → Player → Active Input Handling** y poné **Both**.

## 3. Probar en una sola PC, sin Steam

### Opción A: Multiplayer Play Mode (lo más rápido)

1. **Window → Package Manager → + → Add package by name** y escribí
   `com.unity.multiplayer.playmode`.
2. **Window → Multiplayer → Multiplayer Play Mode**, activá 3 jugadores virtuales.
3. Play. En la ventana principal: **Crear partida local**. En cada clon: IP `127.0.0.1` y **Unirse**.
4. Todos los clones usan el mismo micrófono: apretá **M** en los clones para silenciarlos.

### Opción B: varias ventanas compiladas

1. **File → Build Profiles → Build** (Windows, Mac o Linux).
2. Abrí el ejecutable varias veces. Atajos por línea de comandos:
   - `Senal.exe -senal-host` crea la partida.
   - `Senal.exe -senal-join 127.0.0.1` se une.

### En red local (LAN)

El host aprieta **Crear partida local** y los demás ponen la IP del host. Hay que dejar
pasar el puerto **UDP 7777** en el firewall del host.

## 4. Probar entre 4 por Steam (App ID de prueba 480)

El App ID 480 es "Spacewar", el juego de prueba de Valve. Sirve para lobbies, invitaciones
y P2P sin tener una página propia en Steam. En Steam van a aparecer "jugando a Spacewar".

1. Uno compila el juego (**File → Build Profiles → Build**). El archivo `steam_appid.txt`
   (con `480`) se copia solo al lado del ejecutable.
2. Comprime la carpeta y la pasa a los demás (Drive, Discord, lo que sea).
3. Todos con **Steam abierto**.
4. El host: **Crear lobby de Steam**. Después **Tab → Invitar amigos (Steam)**, o
   **Shift+Tab** para el overlay de Steam.
5. Los demás aceptan la invitación desde el chat de Steam. Alternativas:
   **Buscar amigos jugando → Unirse**, o el host aprieta **Copiar ID del lobby** y los
   demás lo pegan en **Unirse por ID**.

En el editor también anda si Steam está abierto (hay un `steam_appid.txt` en la raíz del
proyecto), pero el overlay de Steam en general no aparece dentro del editor.

La conexión va por el relay de Valve (SteamNetworkingSockets): no hay que abrir puertos.

## 5. Cómo se juega

**En el búnker (lobby).** Todos arrancan juntos ahí. Apretá **Tab** para el menú:
elegí quién es **Operador** y el host aprieta **EMPEZAR LA NOCHE**.

**Objetivo.** Hay 4 piezas (amarillas) tiradas en la zona. Los de campo las tienen que
encontrar y conectar en la **antena** (torre con luz roja). El Operador sabe dónde están
las piezas; los de campo no. Si conectan todas, ganan. Si atrapan a todos, pierden.

**Sin el Operador no se gana.** Si alguien es Operador (se puede apagar en `SenalConfig`):
- Las piezas **no se ven** en la niebla hasta que el Operador las marca con una **baliza**
  desde la consola. Dura unos segundos, gasta energía y pita: la criatura también lo oye.
- La **antena** no acepta la pieza sola: al que la lleva le aparece un **código de 3 cifras**
  y se lo tiene que dictar al Operador por radio, que lo escribe en la consola.
  Si le erra, la antena chilla (atrae a la criatura) y sale un código nuevo.
- Las **puertas arrancan cerradas**: la zona norte y el depósito del sudeste sólo se abren
  desde la consola, y siempre hay piezas ahí.
- Sin Operador (prueba en solitario) todo queda abierto como antes.

**Operador.** No sale del búnker.
- **Consola** (E frente al escritorio): 3 cámaras, mapa con piezas y jugadores,
  puertas (A, B, C), 2 sirenas, reflectores.
- **Energía:** todo gasta. Sin energía no hay cámaras, ni luces, ni radio.
  Se recarga **manteniendo E en el generador** (y mientras girás, no estás en la consola).
- **Fusibles:** saltan solos cada tanto (cámaras, puertas, luces, sirenas o radio).
  Hay que ir a la caja de la pared oeste y rearmarlo.
- Las **sirenas** atraen a la criatura. Sirven para salvar a alguien... o para entregarlo.

**Los de campo.** Niebla cerrada, linterna, sin mapa.
- Correr (**Shift**) hace ruido.
- Hablar hace ruido: la criatura escucha el volumen real de tu micrófono.
- Cuando alguien habla por radio, **las radios de los demás suenan** y la criatura también las escucha.
- La radio tiene **1 segundo de retraso** y se llena de estática cerca de la criatura.
- Si te atrapa, quedás como fantasma: mirás todo pero los vivos no te escuchan.

**Controles**

| Tecla | Acción |
|---|---|
| WASD, mouse | Moverse y mirar |
| Shift | Correr (hace ruido) |
| E | Usar (consola, generador, fusibles, piezas, antena) |
| V (mantener) | Hablar por radio |
| M | Silenciar el micrófono abierto (proximidad) |
| F | Linterna |
| G | Grito de prueba (para probar la criatura sin micrófono) |
| Tab o Esc | Menú (rol, empezar, invitar, desconectar) |
| 1, 2, 3 | Cámaras (en la consola) |
| F3 | Depuración en el host: estado de la criatura y ruidos |

## 6. Qué mirar en la prueba (¿da risa?)

- ¿El retraso de la radio genera malentendidos graciosos? (Se cambia en `SenalConfig`.)
- ¿El Operador se divierte o se aburre? ¿Usa la sirena para trolear?
- ¿La gente se calla de verdad cuando la criatura está cerca?
- ¿Las radios que suenan al hablar el Operador generan el "¡CALLATE!"?
- ¿Las fallas (fusibles, energía) frustran o divierten?

Todos los números (velocidad de la criatura, oído, energía, fusibles, niebla, retraso de
radio) están en **`Assets/Senal/Resources/SenalConfig.asset`**. Se editan en el Inspector.
El host manda en las reglas; la niebla y el mouse son de cada uno.

## 7. Cómo está armado

```
Assets/Senal/Scripts/
  Core/      Config, input, eventos y ruidos, fábrica de cubos y sonidos
  Net/       Arranque local/Steam, lobby de Steam, NetworkTransform del dueño
  Game/      GameState (reglas en el host), jugador, criatura
  World/     Mapa de texto de la zona, constructor del mundo, objetos usables
  Operator/  Consola, cámaras de seguridad, mapa
  Voice/     Micrófono, códec, envío y reproducción de voz
  Hooks/     Puntos de enganche para el gancho principal
  UI/        Menús y HUD (IMGUI, sin assets)
Assets/Senal/Editor/SenalSetup.cs   arma prefabs, escena y ajustes
Assets/ThirdParty/                   transporte de Steam (MIT)
docs/GANCHOS.md                      dónde enchufar la voz falsa, las copias o el mapa que miente
```

**Mapa.** La zona es un dibujo de texto en `World/ZoneLayout.cs`. Cambiar una letra
cambia la geometría, el mapa del Operador y el camino de la criatura.

**Autoridad.** El host es la autoridad: reglas, energía, fusibles, piezas y criatura
corren ahí. Cada jugador mueve su personaje y pide todo lo demás por RPC.

**Voz.** Es propia, sobre los mensajes de Netcode: micrófono a 16 kHz, comprimido con
ADPCM (8 KB/s por persona hablando), host, demás jugadores. Va por el mismo transporte
que el juego, así que funciona igual en local y por Steam. El host decodifica cada
paquete: así sabe el volumen para la criatura y puede inyectar voz falsa sin tocar nada más.

### Por qué Netcode for GameObjects y no FishNet

El doc proponía FishNet. Elegí **Netcode for GameObjects 2.13 (NGO)** con el transporte
**SteamNetworkingSockets** sobre **Steamworks.NET** por:

1. **Se instala solo.** NGO viene del registro de Unity y Steamworks.NET por URL de Git.
   Todo queda declarado en `Packages/manifest.json`, sin bajar `.unitypackage` a mano.
   FishNet y su transporte de Steam se importan por separado.
2. **Multiplayer Play Mode** (4 jugadores en un editor) está hecho para NGO.
3. **No necesitamos lo que FishNet hace mejor**: predicción y compensación de lag para
   juegos competitivos. Esto es coop de 4 con host.
4. El transporte de Steam está en el repo oficial de contribuciones de Unity. Lo copié a
   `Assets/ThirdParty` (licencia MIT) para fijarlo y poder tocarlo.

Quedó fijada la **rama 2.x** a propósito: NGO 3.x pide Unity 6000.7 y suma Netcode for
Entities como dependencia obligatoria, que no hace falta acá.

Para la voz no usé la API de voz de Steam, como decía el doc, porque no funcionaría en
modo local. Si después conviene, se cambia el códec en `Voice/` sin tocar el resto.

## 8. Lo que NO está verificado

**Verificado el 11/12/2026 con Unity 6000.7.0f1 en Windows:** los paquetes se resuelven
(Steamworks.NET 2025.165.0 baja bien), todo compila sin errores, `SenalSetup` arma
prefabs, escena y ajustes, el build de Windows sale bien, y un host local más un cliente
(`-senal-host` y `-senal-join 127.0.0.1`) se conectan sin excepciones. Lo que sigue en esta
lista (jugabilidad, voz, Steam) todavía hay que probarlo a mano.

1. **Nunca se abrió en Unity.** Los scripts del juego compilan contra Unity
   (referencias de 2021.3), contra el código real de Steamworks.NET y contra una copia
   de las firmas de NGO 2.x sacadas de su código fuente. No pasó por el post-procesador
   de Netcode (RPCs y NetworkVariables) ni por el compilador de Unity 6.
2. **El script del editor** (`SenalSetup.cs`) no se compiló ni se corrió. Si un prefab
   queda sin id de red, el juego lo avisa en la consola: corré **Señal → Preparar proyecto**
   otra vez.
3. **Versiones de paquetes:** NGO `2.13.3` y Steamworks.NET `2025.165.0` existen según sus
   repos, pero no se resolvieron en un Unity real.
4. **Voz:** latencia, eco y volumen sin probar. Usa un truco conocido de
   `OnAudioFilterRead` para que el audio salga en 3D. En Mac, el sistema pide permiso del micrófono.
5. **Steam:** lobby, invitaciones y P2P sin probar. El transporte es de la comunidad.
6. **Escena:** niebla, luces, colores y hacia dónde apuntan las cámaras, todo a ojo.
   Usa el pipeline de render integrado (Built-in). Los materiales salen del material por
   defecto de las primitivas, así que también debería andar con URP, aunque se va a ver distinto.
7. **Balance:** criatura, energía y fusibles sin probar. Es lo primero a tocar en `SenalConfig`.
8. **Colisiones:** si una puerta se cierra con alguien adentro, puede quedar trabado.

## Licencias

- `Assets/ThirdParty/SteamNetworkingSocketsTransport`: MIT, de
  [multiplayer-community-contributions](https://github.com/Unity-Technologies/multiplayer-community-contributions).
  Único cambio: se sacó el `#if STEAMWORKSNET`.
- Steamworks.NET (MIT) se baja como paquete, no está en el repo.

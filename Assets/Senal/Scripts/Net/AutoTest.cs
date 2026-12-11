using System.Collections;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Prueba automática de las reglas del Operador. Sólo corre con:
    ///   Senal.exe -senal-host -senal-autotest
    /// El host se pone de Operador, empieza la noche, marca una pieza y escribe el resultado en el log.
    /// </summary>
    public class AutoTest : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-senal-autotest") < 0) return;
            new GameObject("AutoTest").AddComponent<AutoTest>();
        }

        IEnumerator Start()
        {
            float t = Time.time + 10f;
            while (GameState.Instance == null && Time.time < t) yield return null;
            var gs = GameState.Instance;
            if (gs == null) { Debug.LogError("[Prueba] No apareció el GameState."); yield break; }
            gs.ClaimOperatorRpc(true);
            Campaign.AllSkills = true; // la prueba rápida revisa todas las conductas de la criatura
            yield return new WaitForSeconds(0.5f);
            BotManager.Add();
            BotManager.Add();
            yield return new WaitForSeconds(0.3f);
            Check($"Se sumaron 2 bots ({BotManager.Count})", BotManager.Count == 2);
            Check("Los bots no son el jugador local", SenalPlayer.Local != null && !SenalPlayer.Local.IsBot);
            gs.StartNightRpc();
            yield return new WaitForSeconds(0.5f);
            Check("Noche empezada", gs.IsNight);
            Check("Depende del Operador", gs.NeedsOperator.Value);
            Check("Puertas cerradas", gs.DoorsClosed.Value == 7);
            var open = ZoneLayout.ReachableWithDoorsClosed();
            int behind = 0;
            for (int i = 0; i < gs.Pieces.Count; i++)
                if (!open.Contains(ZoneLayout.WorldToCell(gs.Pieces[i].position))) behind++;
            Check($"Piezas detrás de puertas: {behind} de {gs.Pieces.Count}", behind >= Mathf.Min(SenalConfig.Get.minPiecesBehindDoors, gs.Pieces.Count));
            Check("Piezas ocultas al empezar", !gs.IsRevealed(0));
            float power = gs.Power.Value;
            gs.MarkPieceRpc(0);
            yield return new WaitForSeconds(0.5f);
            Check("Pieza 1 visible tras marcarla", gs.IsRevealed(0));
            Check($"La baliza gastó energía ({power:0} -> {gs.Power.Value:0})", gs.Power.Value < power);
            gs.ToggleDoorRpc(0);
            yield return new WaitForSeconds(0.5f);
            Check("El Operador abrió la puerta A", !gs.IsDoorClosed(0));
            power = gs.Power.Value;
            gs.CrankRpc(true);
            yield return new WaitForSeconds(3f);
            gs.CrankRpc(false);
            yield return new WaitForSeconds(0.3f);
            Check($"El generador carga ({power:0.0} -> {gs.Power.Value:0.0} en 3 s, a {1f / Time.smoothDeltaTime:0} FPS)", gs.Power.Value > power + 10f);
            power = gs.Power.Value;
            yield return new WaitForSeconds(5f);
            Check($"La energía baja sola ({power:0.0} -> {gs.Power.Value:0.0} en 5 s)", gs.Power.Value < power);
            Check("La criatura no persigue durante el período de gracia", CreatureAI.Instance != null && CreatureAI.Instance.CurrentState.Value != CreatureAI.State.Chase);
            int before = GameState.RadarPings.Count;
            power = gs.Power.Value;
            gs.RadarSweepRpc();
            yield return new WaitForSeconds(0.5f);
            Check($"Barrido de radar ({GameState.RadarPings.Count - before} marca, energía {power:0.0} -> {gs.Power.Value:0.0})", GameState.RadarPings.Count > before && gs.Power.Value < power);

            var cr = CreatureAI.Instance;
            Check("La criatura tiene Director", cr != null && cr.Director != null);
            if (cr != null)
            {
                var cpos = cr.transform.position;
                cr.DirectorHint(ZoneLayout.CellCenter(ZoneLayout.Find('R')), 8f);
                yield return new WaitForSeconds(1.5f);
                Check($"Con una pista busca en la zona ({cr.CurrentState.Value}, se movió {Vector3.Distance(cpos, cr.transform.position):0.0} m)", cr.CurrentState.Value == CreatureAI.State.Search && Vector3.Distance(cpos, cr.transform.position) > 1f);
                cr.DirectorRetreat(ZoneLayout.CellCenter(ZoneLayout.Find('M')), 3f);
                yield return new WaitForSeconds(0.3f);
                Check("El Director puede alejarla (respiro)", cr.CurrentState.Value == CreatureAI.State.Retreat);
                yield return new WaitForSeconds(3.5f);
                Check($"Termina el respiro y vuelve a deambular ({cr.CurrentState.Value})", cr.CurrentState.Value != CreatureAI.State.Retreat);
                Check($"Hay armarios en la zona ({ZoneLayout.Lockers.Count})", ZoneLayout.Lockers.Count >= 6);
                cr.CheckLocker(0, false, true);
                yield return new WaitForSeconds(0.3f);
                Check("La criatura puede ir a revisar un armario", cr.CurrentState.Value == CreatureAI.State.CheckLocker);
                for (int k = 0; k < 4; k++) cr.Director.RecordHide(1);
                for (int k = 0; k < 3; k++) { cr.Director.RecordEscape(Vector3.zero, true); }
                Check($"Aprende de cómo se salvan ({cr.Director.Learned.Count} contramedidas: {string.Join(", ", cr.Director.LearnLog)})", cr.Director.Knows(CreatureDirector.Skill.LockerSearch) && cr.Director.Knows(CreatureDirector.Skill.WaitOutside) && cr.Director.Knows(CreatureDirector.Skill.DarkSight));
                cr.DirectorHint(ZoneLayout.LockerFront(1), 6f);
                yield return new WaitForSeconds(0.2f);
                Check($"Al buscar ya incluye armarios ({cr.SearchInfo}, {cr.SearchLeft} pasos)", cr.SearchLeft >= 1);
            }

            // Dron
            var map = new System.Collections.Generic.List<MapBlip>();
            new DefaultMapSource().CollectBlips(map);
            int shown = map.FindAll(b => b.isPlayer).Count;
            Check($"El mapa oculta a los jugadores lejos del dron y las cámaras ({shown} de {BotManager.Count} visibles)", shown < BotManager.Count || !SenalConfig.Get.mapHidesPlayers);
            gs.DroneLaunchRpc(true);
            yield return new WaitForSeconds(0.5f);
            Check("El dron despega", gs.DroneFlyingNow);
            var dpos = gs.DronePos.Value;
            gs.DroneInputRpc(1, 0);
            yield return new WaitForSeconds(1.5f);
            gs.DroneInputRpc(0, 0);
            Check($"El dron avanza ({Vector3.Distance(dpos, gs.DronePos.Value):0.0} m) y gasta batería ({gs.DroneBattery.Value * 100f:0}%)", Vector3.Distance(dpos, gs.DronePos.Value) > 1f && gs.DroneBattery.Value < 1f);
            int doors = gs.DoorsClosed.Value;
            gs.ToggleDoorRpc(1);
            yield return new WaitForSeconds(0.3f);
            Check("Con el dron volando no se usan puertas", gs.DoorsClosed.Value == doors);
            gs.DroneLaunchRpc(false);
            yield return new WaitForSeconds(0.3f);
            Check("El dron aterriza", !gs.DroneFlyingNow);
            // Bots y criatura sueltos un rato (sólo con -senal-autotest-largo)
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-senal-autotest-largo") >= 0)
            {
                var start = new System.Collections.Generic.Dictionary<SenalPlayer, Vector3>();
                foreach (var b in SenalPlayer.All) if (b.IsBot) start[b] = b.transform.position;
                for (int k = 0; k < 6 && gs.IsNight; k++)
                {
                    yield return new WaitForSeconds(10f);
                    var sb = new System.Text.StringBuilder($"[Prueba] t={gs.NightTime.Value:0}s criatura {CreatureAI.Instance?.CurrentState.Value} {CreatureAI.Instance?.DebugText} {CreatureAI.Instance?.DebugMove} | ");
                    foreach (var b in SenalPlayer.All) if (b.IsBot) sb.Append($"{b.DisplayName}: {(b.Alive.Value ? b.GetComponent<BotBrain>().Describe() + " " + b.GetComponent<BotBrain>().DebugInfo : "muerto")}; ");
                    Debug.Log(sb.ToString());
                }
                float moved = 0f;
                foreach (var kv in start) if (kv.Key != null) moved = Mathf.Max(moved, Vector3.Distance(kv.Value, kv.Key.transform.position));
                Check($"Los bots se mueven solos ({moved:0} m)", moved > 5f);
                var dir = CreatureAI.Instance?.Director;
                if (dir != null) Debug.Log($"[Prueba] Director: armarios {dir.Hides}, escapes {dir.Escapes}, aprendido: {string.Join(" | ", dir.LearnLog)}");
            }
            Debug.Log("[Prueba] Fin.");
        }

        static void Check(string what, bool ok) => Debug.Log($"[Prueba] {(ok ? "OK " : "FALLA")} {what}");
    }
}

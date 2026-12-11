using UnityEngine;

namespace Senal
{
    public enum InteractKind { Console, Generator, Fuse, Piece, Antenna, Locker }

    /// <summary>Cosa que se puede usar con E. El jugador la detecta con un rayo desde la cabeza.</summary>
    public class Interactable : MonoBehaviour
    {
        public InteractKind kind;
        /// <summary>Pieza: índice. Fusible: bit de FuseFlags.</summary>
        public int index;

        public string Prompt(SenalPlayer p)
        {
            var gs = GameState.Instance;
            switch (kind)
            {
                case InteractKind.Console:
                    return p.IsOperatorRole ? "[E] Usar la consola" : "La consola es del Operador";
                case InteractKind.Generator:
                    return p.IsOperatorRole ? "[Mantené E] Girar el generador" : "Generador";
                case InteractKind.Fuse:
                    {
                        string name = GameState.FuseName((FuseFlags)index);
                        bool ok = gs == null || gs.FuseOk((FuseFlags)index);
                        if (!p.IsOperatorRole) return $"Fusible {name}";
                        return ok ? $"Fusible {name}: OK" : $"[E] Rearmar fusible {name}";
                    }
                case InteractKind.Piece:
                    if (p.IsOperatorRole) return "";
                    return p.CarriedPiece.Value >= 0 ? "Ya llevás una pieza" : "[E] Agarrar la pieza";
                case InteractKind.Locker:
                    if (p.IsOperatorRole) return "";
                    return gs != null && gs.IsNight ? "[E] Esconderte en el armario" : "Armario";
                case InteractKind.Antenna:
                    if (gs == null) return "Antena";
                    string count = $"({gs.Delivered.Value}/{gs.PiecesTotal.Value})";
                    if (gs.HasPending)
                    {
                        if (gs.PendingCarrier.Value != p.OwnerClientId) return $"Antena {count}: alguien está esperando el código";
                        return GameState.LocalCode >= 0 ? $"Código: {GameState.LocalCode}. Dictáselo al Operador por radio (V)" : "Esperando el código...";
                    }
                    return p.CarriedPiece.Value >= 0 ? $"[E] Conectar la pieza a la antena {count}" : $"Antena {count}";
            }
            return "";
        }

        public static Interactable Add(GameObject go, InteractKind kind, int index = 0)
        {
            var it = go.AddComponent<Interactable>();
            it.kind = kind;
            it.index = index;
            return it;
        }
    }
}

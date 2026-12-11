using UnityEngine;
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
using UnityEngine.InputSystem;
#endif

namespace Senal
{
    /// <summary>
    /// Envoltorio mínimo de teclado y mouse. Funciona con el Input Manager viejo
    /// y con el Input System nuevo, según lo que tenga activado el proyecto.
    /// </summary>
    public static class Inp
    {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
        static Key Map(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.W: return Key.W;
                case KeyCode.A: return Key.A;
                case KeyCode.S: return Key.S;
                case KeyCode.D: return Key.D;
                case KeyCode.E: return Key.E;
                case KeyCode.F: return Key.F;
                case KeyCode.G: return Key.G;
                case KeyCode.M: return Key.M;
                case KeyCode.V: return Key.V;
                case KeyCode.Q: return Key.Q;
                case KeyCode.R: return Key.R;
                case KeyCode.T: return Key.T;
                case KeyCode.X: return Key.X;
                case KeyCode.B: return Key.B;
                case KeyCode.Z: return Key.Z;
                case KeyCode.C: return Key.C;
                case KeyCode.Alpha4: return Key.Digit4;
                case KeyCode.Space: return Key.Space;
                case KeyCode.LeftShift: return Key.LeftShift;
                case KeyCode.LeftControl: return Key.LeftCtrl;
                case KeyCode.Escape: return Key.Escape;
                case KeyCode.Tab: return Key.Tab;
                case KeyCode.Alpha1: return Key.Digit1;
                case KeyCode.Alpha2: return Key.Digit2;
                case KeyCode.Alpha3: return Key.Digit3;
                case KeyCode.F3: return Key.F3;
                case KeyCode.F4: return Key.F4;
                default: return Key.None;
            }
        }

        public static bool Held(KeyCode k)
        {
            var kb = Keyboard.current; var key = Map(k);
            return kb != null && key != Key.None && kb[key].isPressed;
        }

        public static bool Down(KeyCode k)
        {
            var kb = Keyboard.current; var key = Map(k);
            return kb != null && key != Key.None && kb[key].wasPressedThisFrame;
        }

        public static bool Up(KeyCode k)
        {
            var kb = Keyboard.current; var key = Map(k);
            return kb != null && key != Key.None && kb[key].wasReleasedThisFrame;
        }

        public static Vector2 MouseDelta
        {
            get
            {
                var m = Mouse.current;
                return m == null ? Vector2.zero : m.delta.ReadValue() * 0.05f;
            }
        }
#else
        public static bool Held(KeyCode k) => Input.GetKey(k);
        public static bool Down(KeyCode k) => Input.GetKeyDown(k);
        public static bool Up(KeyCode k) => Input.GetKeyUp(k);
        public static Vector2 MouseDelta => new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y"));
#endif
    }
}

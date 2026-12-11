using UnityEngine;

namespace Senal
{
    /// <summary>Ayudas de IMGUI: todo se dibuja en un lienzo virtual de 720 px de alto.</summary>
    public static class Ui
    {
        public const float VirtualHeight = 720f;
        public static float Scale => Screen.height / VirtualHeight;
        public static float Width => Screen.width / Scale;

        static GUIStyle s_Small, s_Tiny, s_TinyC, s_Big, s_Title, s_Label, s_Center, s_Prompt;
        static Texture2D s_White;

        public static void Begin()
        {
            float s = Scale;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(s, s, 1f));
        }

        public static Vector2 WorldToGui(Camera cam, Vector3 world, out bool inFront)
        {
            var sp = cam.WorldToScreenPoint(world);
            inFront = sp.z > 0f;
            return new Vector2(sp.x, Screen.height - sp.y) / Scale;
        }

        public static void Fill(Rect r, Color c)
        {
            if (s_White == null) s_White = Texture2D.whiteTexture;
            var prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, s_White);
            GUI.color = prev;
        }

        public static void Bar(Rect r, float value01, Color fg)
        {
            Fill(r, new Color(0f, 0f, 0f, 0.7f));
            Fill(new Rect(r.x + 2, r.y + 2, (r.width - 4) * Mathf.Clamp01(value01), r.height - 4), fg);
        }

        static GUIStyle Make(GUIStyle baseStyle, int size, TextAnchor anchor = TextAnchor.UpperLeft, FontStyle fs = FontStyle.Normal)
        {
            var s = new GUIStyle(baseStyle) { fontSize = size, alignment = anchor, fontStyle = fs, wordWrap = true, richText = true };
            s.normal.textColor = Color.white;
            return s;
        }

        public static GUIStyle SmallButton => s_Small ??= new GUIStyle(GUI.skin.button) { fontSize = 11, padding = new RectOffset(0, 0, 0, 0) };
        public static GUIStyle Tiny => s_Tiny ??= Make(GUI.skin.label, 11);
        public static GUIStyle TinyCentered => s_TinyC ??= Make(GUI.skin.label, 10, TextAnchor.UpperCenter);
        public static GUIStyle Label => s_Label ??= Make(GUI.skin.label, 15);
        public static GUIStyle Center => s_Center ??= Make(GUI.skin.label, 16, TextAnchor.MiddleCenter);
        public static GUIStyle Prompt => s_Prompt ??= Make(GUI.skin.label, 18, TextAnchor.MiddleCenter, FontStyle.Bold);
        public static GUIStyle Big => s_Big ??= Make(GUI.skin.label, 42, TextAnchor.MiddleCenter, FontStyle.Bold);
        public static GUIStyle Title => s_Title ??= Make(GUI.skin.label, 30, TextAnchor.UpperLeft, FontStyle.Bold);

        public static void Shadowed(Rect r, string text, GUIStyle style)
        {
            var prev = style.normal.textColor;
            style.normal.textColor = Color.black;
            GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), text, style);
            style.normal.textColor = prev;
            GUI.Label(r, text, style);
        }
    }
}

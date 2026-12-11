using System.Collections.Generic;
using UnityEngine;

namespace Senal
{
    /// <summary>
    /// Cámaras de seguridad de la zona. Sólo renderizan en la computadora del Operador,
    /// una a la vez, a una RenderTexture que se ve en la consola y en el monitor del búnker.
    /// </summary>
    public static class SecurityCameras
    {
        public static readonly List<Camera> Cams = new List<Camera>();
        static readonly List<Light> s_IrLights = new List<Light>();
        static RenderTexture s_Rt;
        public static int Selected;

        public static RenderTexture FeedTexture
        {
            get
            {
                if (s_Rt == null)
                {
                    s_Rt = new RenderTexture(640, 360, 16) { name = "FeedCamaras" };
                    s_Rt.Create();
                }
                return s_Rt;
            }
        }

        public static void CreateCamera(int index, Transform mount)
        {
            var go = new GameObject("CamaraSeguridad" + (index + 1));
            go.transform.SetParent(mount, false);
            go.transform.localPosition = new Vector3(0f, 0f, 0.35f);
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.targetTexture = FeedTexture;
            cam.fieldOfView = 80f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 90f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.cullingMask = ~(1 << Procedural.LayerHiddenFromCams); // incluye Procedural.LayerOnlySecurityCams
            // Luz "infrarroja": sólo existe en la computadora del Operador, así no ayuda a los de campo.
            var ir = go.AddComponent<Light>();
            ir.type = LightType.Spot;
            ir.spotAngle = 85f;
            ir.range = 35f;
            ir.intensity = 2.5f;
            ir.color = new Color(0.75f, 1f, 0.75f);
            ir.enabled = false;
            while (Cams.Count <= index) { Cams.Add(null); s_IrLights.Add(null); }
            Cams[index] = cam;
            s_IrLights[index] = ir;
        }

        internal static void ClearLights() => s_IrLights.Clear();

        public static string Name(int i) => i == DroneView.CameraIndex ? "DRON" : "CAM " + (i + 1);

        static bool DroneUp => GameState.Instance != null && GameState.Instance.DroneFlyingNow;

        /// <summary>Estática de 0 a 1: sin energía, fusible, criatura cerca o un gancho.</summary>
        public static float StaticLevel(int i)
        {
            var gs = GameState.Instance;
            if (gs == null || !gs.CamerasOnline) return 1f;
            if (i == DroneView.CameraIndex && !gs.DroneFlyingNow) return 1f;
            float level = 0.06f;
            var c = CreatureAI.Instance;
            if (c != null && i < Cams.Count && Cams[i] != null)
            {
                float d = Vector3.Distance(c.transform.position, Cams[i].transform.position);
                level += Mathf.Clamp01(1f - d / 16f) * 0.85f;
            }
            foreach (var m in HookRegistry.CameraModifiers) level += m.ExtraStatic(i);
            return Mathf.Clamp01(level);
        }

        /// <summary>Lo llama OperatorConsole cada frame.</summary>
        public static void Tick()
        {
            var gs = GameState.Instance;
            var local = SenalPlayer.Local;
            bool active = gs != null && gs.IsNight && local != null && local.IsOperatorRole;
            bool online = active && gs.CamerasOnline;
            for (int i = 0; i < Cams.Count; i++)
            {
                if (Cams[i] == null) continue;
                Cams[i].enabled = online && i == Selected && (i != DroneView.CameraIndex || DroneUp);
                s_IrLights[i].enabled = active;
            }
            if (online && Selected < Cams.Count && Cams[Selected] != null)
                foreach (var m in HookRegistry.CameraModifiers) m.BeforeFeedRender(Selected, Cams[Selected]);
            if (!online && s_Rt != null)
            {
                var prev = RenderTexture.active;
                RenderTexture.active = s_Rt;
                GL.Clear(true, true, Color.black);
                RenderTexture.active = prev;
            }
        }
    }
}

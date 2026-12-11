using System.IO;
using Unity.Netcode;
using Unity.Netcode.Components;
using Unity.Netcode.Transports.UTP;
using Netcode.Transports;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Senal.EditorTools
{
    /// <summary>
    /// Arma por código todo lo que en Unity normalmente se hace a mano:
    /// prefabs de red, lista de prefabs, config, escena con NetworkManager y ajustes del proyecto.
    /// Se corre solo la primera vez que se abre el proyecto, o desde el menú "Señal".
    /// </summary>
    [InitializeOnLoad]
    public static class SenalSetup
    {
        const string Root = "Assets/Senal";
        const string PrefabDir = Root + "/Prefabs";
        const string ResourcesDir = Root + "/Resources";
        const string SceneDir = Root + "/Scenes";
        public const string ScenePath = SceneDir + "/Senal.unity";

        static SenalSetup()
        {
            EditorApplication.delayCall += () =>
            {
                if (!File.Exists(ScenePath) && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    Debug.Log("[Señal] Primera vez: armando prefabs y escena...");
                    Setup();
                }
            };
        }

        [MenuItem("Señal/Preparar proyecto (prefabs, escena y ajustes)")]
        public static void Setup()
        {
            EnsureFolder(Root, "Prefabs");
            EnsureFolder(Root, "Resources");
            EnsureFolder(Root, "Scenes");

            // Config editable
            if (AssetDatabase.LoadAssetAtPath<SenalConfig>(ResourcesDir + "/SenalConfig.asset") == null)
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<SenalConfig>(), ResourcesDir + "/SenalConfig.asset");

            EnsureMaterials();

            var player = SavePrefab(BuildPlayer(), PrefabDir + "/Jugador.prefab");
            var creature = SavePrefab(BuildCreature(), PrefabDir + "/Criatura.prefab");
            var gameState = SavePrefab(BuildGameState(), PrefabDir + "/GameState.prefab");

            var listPath = PrefabDir + "/PrefabsDeRed.asset";
            var list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(listPath);
            if (list == null)
            {
                list = ScriptableObject.CreateInstance<NetworkPrefabsList>();
                AssetDatabase.CreateAsset(list, listPath);
            }
            if (!list.Contains(creature)) list.Add(new NetworkPrefab { Prefab = creature });
            if (!list.Contains(gameState)) list.Add(new NetworkPrefab { Prefab = gameState });
            EditorUtility.SetDirty(list);
            AssetDatabase.SaveAssets();

            BuildScene(player, creature, gameState, list);
            ConfigurePlayerSettings();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[Señal] Listo. Abrí Assets/Senal/Scenes/Senal.unity y dale Play.");
        }

        [MenuItem("Señal/Abrir escena")]
        public static void OpenScene()
        {
            if (!File.Exists(ScenePath)) Setup();
            EditorSceneManager.OpenScene(ScenePath);
        }

        /// <summary>
        /// Materiales en Resources para que el shader (y su variante con emisión) entren en el build.
        /// Sin esto, en el .exe todo se ve magenta.
        /// </summary>
        static void EnsureMaterials()
        {
            var shader = GraphicsSettings.currentRenderPipeline != null
                ? GraphicsSettings.currentRenderPipeline.defaultMaterial.shader
                : Shader.Find("Standard");
            SaveMat(ResourcesDir + "/SenalBase.mat", shader, false);
            SaveMat(ResourcesDir + "/SenalEmisivo.mat", shader, true);

            // La niebla se prende por código, así que la escena no la tiene: hay que pedir
            // que no se descarten sus variantes del shader.
            var gs = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
            gs.FindProperty("m_FogStripping").intValue = 1;
            gs.FindProperty("m_FogKeepLinear").boolValue = true;
            gs.FindProperty("m_FogKeepExp").boolValue = true;
            gs.FindProperty("m_FogKeepExp2").boolValue = true;
            gs.ApplyModifiedProperties();
        }

        static void SaveMat(string path, Shader shader, bool emissive)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(shader); AssetDatabase.CreateAsset(m, path); }
            m.shader = shader;
            m.color = Color.gray;
            if (emissive)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", Color.white);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeIndirectEmission;
            }
            EditorUtility.SetDirty(m);
        }

        static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder(parent + "/" + name)) AssetDatabase.CreateFolder(parent, name);
        }

        static GameObject SavePrefab(GameObject go, string path)
        {
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            // Reimportar para que NetworkObject genere su id (GlobalObjectIdHash) en OnValidate.
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var no = prefab.GetComponent<NetworkObject>();
            if (no != null && no.PrefabIdHash == 0)
            {
                // Abrimos y guardamos de nuevo por si el primer guardado no lo generó.
                var contents = PrefabUtility.LoadPrefabContents(path);
                PrefabUtility.SaveAsPrefabAsset(contents, path);
                PrefabUtility.UnloadPrefabContents(contents);
                prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab.GetComponent<NetworkObject>().PrefabIdHash == 0)
                    Debug.LogWarning($"[Señal] {path} quedó sin id de red. Abrilo, tocá cualquier cosa y guardalo.");
            }
            return prefab;
        }

        static GameObject BuildPlayer()
        {
            var go = new GameObject("Jugador");
            go.AddComponent<NetworkObject>();
            var cc = go.AddComponent<CharacterController>();
            cc.height = 1.8f;
            cc.radius = 0.35f;
            cc.center = new Vector3(0f, 0.9f, 0f);
            var nt = go.AddComponent<OwnerNetworkTransform>();
            nt.SyncRotAngleX = false;
            nt.SyncRotAngleZ = false;
            nt.SyncScaleX = false;
            nt.SyncScaleY = false;
            nt.SyncScaleZ = false;
            go.AddComponent<SenalPlayer>();
            return go;
        }

        static GameObject BuildCreature()
        {
            var go = new GameObject("Criatura");
            go.AddComponent<NetworkObject>();
            var nt = go.AddComponent<NetworkTransform>();
            nt.SyncRotAngleX = false;
            nt.SyncRotAngleZ = false;
            nt.SyncScaleX = false;
            nt.SyncScaleY = false;
            nt.SyncScaleZ = false;
            go.AddComponent<CreatureAI>();
            return go;
        }

        static GameObject BuildGameState()
        {
            var go = new GameObject("GameState");
            go.AddComponent<NetworkObject>();
            go.AddComponent<GameState>();
            // Acá se agregan los componentes SenalHook del gancho que elijan (ver docs/GANCHOS.md).
            return go;
        }

        static void BuildScene(GameObject player, GameObject creature, GameObject gameState, NetworkPrefabsList list)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            camGo.AddComponent<AudioListener>();
            camGo.transform.SetPositionAndRotation(ZoneLayout.BunkerOrigin + new Vector3(0f, 2.2f, -3.5f), Quaternion.Euler(15f, 0f, 0f));

            var light = new GameObject("Luna").AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 0.06f;

            var nmGo = new GameObject("NetworkManager");
            var nm = nmGo.AddComponent<NetworkManager>();
            var utp = nmGo.AddComponent<UnityTransport>();
            nmGo.AddComponent<SteamNetworkingSocketsTransport>();
            if (nm.NetworkConfig == null) nm.NetworkConfig = new NetworkConfig();
            nm.NetworkConfig.NetworkTransport = utp;
            nm.NetworkConfig.PlayerPrefab = player;
            nm.NetworkConfig.ConnectionApproval = true;
            // NGO agrega solo su DefaultNetworkPrefabs, que repite los mismos prefabs: dejamos solo nuestra lista.
            nm.NetworkConfig.Prefabs.NetworkPrefabsLists.Clear();
            nm.NetworkConfig.Prefabs.NetworkPrefabsLists.Add(list);

            var game = new GameObject("Juego");
            var net = game.AddComponent<SenalNet>();
            net.gameStatePrefab = gameState;
            net.creaturePrefab = creature;
            game.AddComponent<SteamLobby>();
            game.AddComponent<WorldBuilder>();
            game.AddComponent<OperatorConsole>();
            game.AddComponent<SenalUI>();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        static void ConfigurePlayerSettings()
        {
            PlayerSettings.productName = "Senal (prototipo)";
            PlayerSettings.companyName = "Senal";
            PlayerSettings.runInBackground = true;           // varias ventanas a la vez
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.forceSingleInstance = false;
        }
    }

    /// <summary>Copia steam_appid.txt (480) al lado del ejecutable al compilar.</summary>
    public class SteamAppIdPostBuild : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report)
        {
            var src = Path.Combine(Directory.GetCurrentDirectory(), "steam_appid.txt");
            if (!File.Exists(src)) return;
            var outDir = Path.GetDirectoryName(report.summary.outputPath);
            if (string.IsNullOrEmpty(outDir)) return;
            File.Copy(src, Path.Combine(outDir, "steam_appid.txt"), true);
            Debug.Log("[Señal] steam_appid.txt copiado a " + outDir);
        }
    }
}

using UnityEditor;
using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>
    /// Optional test assets. They are deliberately separate prefab assets so that the
    /// visual gallery can be tested without importing third-party models.
    /// </summary>
    internal static class LevelForgeSamplePrefabFactory
    {
        private const string Folder = "Assets/LevelForgeSamples";

        [MenuItem("Tools/LevelForge/Create Sample Prefabs")]
        public static void CreateSamples()
        {
            if (!EditorUtility.DisplayDialog("Prefabs de muestra de LevelForge",
                "¿Crear cuatro prefabs en Assets/LevelForgeSamples?\n" +
                "No se sobrescribirán archivos existentes.\n\n" +
                "Dimensiones de referencia: celda 2 y pared 2,5.",
                "Crear", "Cancelar")) return;

            if (!AssetDatabase.IsValidFolder(Folder))
                AssetDatabase.CreateFolder("Assets", "LevelForgeSamples");

            int created = 0;
            created += SaveSample(LevelForgePieceType.Floor, "LF_Sample_Floor");
            created += SaveSample(LevelForgePieceType.Wall, "LF_Sample_Wall");
            created += SaveSample(LevelForgePieceType.Door, "LF_Sample_DoorFrame");
            created += SaveSample(LevelForgePieceType.Prop, "LF_Sample_Prop");
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("Prefabs de muestra de LevelForge",
                $"Se crearon {created} prefabs en {Folder}.\n" +
                "Pulsa BUSCAR ASSETS en CONSTRUIR para actualizar la galería.", "Aceptar");
        }

        private static int SaveSample(LevelForgePieceType type, string name)
        {
            string path = $"{Folder}/{name}.prefab";
            if (AssetDatabase.LoadMainAssetAtPath(path)) return 0;
            GameObject root = new GameObject(name);
            try
            {
                Material material = LevelForgeMaterials.Get(type);
                if (type == LevelForgePieceType.Door)
                {
                    AddCube(root.transform, "LeftPost", new Vector3(-0.85f, 1.25f, 0f),
                        new Vector3(0.30f, 2.5f, 0.24f), material);
                    AddCube(root.transform, "RightPost", new Vector3(0.85f, 1.25f, 0f),
                        new Vector3(0.30f, 2.5f, 0.24f), material);
                    AddCube(root.transform, "TopLintel", new Vector3(0f, 2.30f, 0f),
                        new Vector3(1.4f, 0.4f, 0.24f), material);
                }
                else if (type == LevelForgePieceType.Prop)
                {
                    GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    sphere.name = "Sphere";
                    sphere.transform.SetParent(root.transform, false);
                    sphere.transform.localPosition = new Vector3(0f, 0.44f, 0f);
                    sphere.transform.localScale = Vector3.one * 0.88f;
                    Renderer r = sphere.GetComponent<Renderer>();
                    if (r && material) r.sharedMaterial = material;
                }
                else if (type == LevelForgePieceType.Floor)
                {
                    AddCube(root.transform, "Floor", new Vector3(0f, -0.06f, 0f),
                        new Vector3(1.96f, 0.12f, 1.96f), material);
                }
                else
                {
                    AddCube(root.transform, "Wall", new Vector3(0f, 1.25f, 0f),
                        new Vector3(2f, 2.5f, 0.24f), material);
                }
                PrefabUtility.SaveAsPrefabAsset(root, path);
                return 1;
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static void AddCube(Transform parent, string name, Vector3 position,
            Vector3 size, Material material)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.SetParent(parent, false);
            cube.transform.localPosition = position;
            cube.transform.localScale = size;
            Renderer renderer = cube.GetComponent<Renderer>();
            if (renderer && material) renderer.sharedMaterial = material;
        }
    }
}

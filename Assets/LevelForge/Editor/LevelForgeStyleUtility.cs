using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LevelForgeDemo
{
    // Scene-instance material overrides. No prefab asset or existing source material is modified.
    internal static class LevelForgeStyleUtility
    {
        private const string Folder = "Assets/LevelForgeGeneratedMaterials";

        internal static Color[] PresetColors(LevelForgeThemePreset preset)
        {
            switch (preset)
            {
                case LevelForgeThemePreset.Medieval:
                    return new[] { Hex("7B7667"), Hex("74705C"), Hex("8A5230"), Hex("668257") };
                case LevelForgeThemePreset.Industrial:
                    return new[] { Hex("555D63"), Hex("89939A"), Hex("D59B37"), Hex("D35C40") };
                case LevelForgeThemePreset.SciFi:
                    return new[] { Hex("284E5F"), Hex("405878"), Hex("21BCD0"), Hex("52DBAF") };
                default:
                    return new[] { Hex("47757D"), Hex("858FA6"), Hex("DB8733"), Hex("4AC29E") };
            }
        }

        private static Color Hex(string rgb)
        {
            ColorUtility.TryParseHtmlString("#" + rgb, out Color color);
            return color;
        }

        internal static void Apply(LevelForgeRoom room, LevelForgeThemePreset preset, Color[] colors,
            bool includePrefabInstances)
        {
            if (!room || colors == null || colors.Length != 4) return;
            LevelForgeRoomAppearance appearance = room.GetComponent<LevelForgeRoomAppearance>();
            if (!appearance) appearance = Undo.AddComponent<LevelForgeRoomAppearance>(room.gameObject);
            Undo.RecordObject(appearance, "LevelForge - Set room appearance");
            appearance.preset = preset;
            appearance.floorColor = colors[0];
            appearance.wallColor = colors[1];
            appearance.doorColor = colors[2];
            appearance.propColor = colors[3];
            appearance.includePrefabInstances = includePrefabInstances;
            foreach (LevelForgePiece piece in room.GetComponentsInChildren<LevelForgePiece>(true))
                ApplyPiece(room, piece);
            ApplyUnifiedFloor(room);
            EditorUtility.SetDirty(appearance);
            EditorSceneManager.MarkSceneDirty(room.gameObject.scene);
        }

        internal static void ApplyPiece(LevelForgeRoom room, LevelForgePiece piece)
        {
            if (!room || !piece) return;
            LevelForgeRoomAppearance appearance = room.GetComponent<LevelForgeRoomAppearance>();
            if (!appearance) return;
            bool isPrefab = PrefabUtility.IsPartOfPrefabInstance(piece.gameObject);
            if (isPrefab && !appearance.includePrefabInstances) return;
            Color color;
            switch (piece.pieceType)
            {
                case LevelForgePieceType.Floor: color = appearance.floorColor; break;
                case LevelForgePieceType.Wall: color = appearance.wallColor; break;
                case LevelForgePieceType.Door: color = appearance.doorColor; break;
                default: color = appearance.propColor; break;
            }
            Material material = GetMaterial(piece.pieceType, color);
            foreach (Renderer renderer in piece.GetComponentsInChildren<Renderer>(true))
            {
                Undo.RecordObject(renderer, "LevelForge - Apply piece style");
                Material[] originals = renderer.sharedMaterials;
                if (originals.Length == 0) continue;
                for (int i = 0; i < originals.Length; i++) originals[i] = material;
                renderer.sharedMaterials = originals;
                if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                EditorUtility.SetDirty(renderer);
            }
        }

        internal static void ApplyUnifiedFloor(LevelForgeRoom room)
        {
            if (!room) return;
            LevelForgeRoomAppearance appearance = room.GetComponent<LevelForgeRoomAppearance>();
            if (!appearance) return;
            LevelForgeUnifiedFloor floor = room.GetComponentInChildren<LevelForgeUnifiedFloor>(true);
            if (!floor) return;
            Renderer renderer = floor.GetComponent<Renderer>();
            if (!renderer) return;
            Undo.RecordObject(renderer, "LevelForge - Color unified floor");
            renderer.sharedMaterial = GetMaterial(LevelForgePieceType.Floor, appearance.floorColor);
            EditorUtility.SetDirty(renderer);
        }

        internal static void Reset(LevelForgeRoom room)
        {
            if (!room) return;
            foreach (LevelForgePiece piece in room.GetComponentsInChildren<LevelForgePiece>(true))
            {
                if (!piece) continue;
                foreach (Renderer renderer in piece.GetComponentsInChildren<Renderer>(true))
                {
                    Undo.RecordObject(renderer, "LevelForge - Reset piece materials");
                    Renderer source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
                    if (source)
                        renderer.sharedMaterials = source.sharedMaterials;
                    else
                    {
                        Material material = LevelForgeMaterials.Get(piece.pieceType);
                        Material[] original = renderer.sharedMaterials;
                        for (int i = 0; i < original.Length; i++) original[i] = material;
                        renderer.sharedMaterials = original;
                    }
                    if (PrefabUtility.IsPartOfPrefabInstance(renderer))
                        PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                    EditorUtility.SetDirty(renderer);
                }
            }
            LevelForgeUnifiedFloor slab = room.GetComponentInChildren<LevelForgeUnifiedFloor>(true);
            if (slab)
            {
                Renderer renderer = slab.GetComponent<Renderer>();
                if (renderer)
                {
                    Undo.RecordObject(renderer, "LevelForge - Reset unified floor material");
                    renderer.sharedMaterial = LevelForgeMaterials.Get(LevelForgePieceType.Floor);
                }
            }
            LevelForgeRoomAppearance appearance = room.GetComponent<LevelForgeRoomAppearance>();
            if (appearance) Undo.DestroyObjectImmediate(appearance);
            EditorSceneManager.MarkSceneDirty(room.gameObject.scene);
        }

        private static Material GetMaterial(LevelForgePieceType type, Color color)
        {
            string fileName = "LF_" + type + "_" + ColorUtility.ToHtmlStringRGBA(color) + ".mat";
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "LevelForgeGeneratedMaterials");
            string path = Folder + "/" + fileName;
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing) return existing;
            // Prefer URP Lit when this project uses URP, otherwise use built-in Standard.
            bool urp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null;
            Shader shader = Shader.Find(urp ? "Universal Render Pipeline/Lit" : "Standard");
            if (!shader) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (!shader) shader = Shader.Find("Standard");
            if (!shader) shader = Shader.Find("Unlit/Color");
            if (!shader) throw new System.InvalidOperationException("No hay un shader compatible para los materiales LevelForge.");
            Material material = new Material(shader) { name = fileName.Substring(0, fileName.Length - 4) };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            AssetDatabase.CreateAsset(material, path);
            return material;
        }
    }
}

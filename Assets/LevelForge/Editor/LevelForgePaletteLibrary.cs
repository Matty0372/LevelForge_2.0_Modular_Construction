using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LevelForgeDemo
{
    // Editor-only palette data. No mesh, prefab or scene assets are changed by saving a palette.
    [Serializable]
    public sealed class LevelForgeSavedPalette
    {
        public string name;
        public Color floor;
        public Color wall;
        public Color door;
        public Color prop;
    }

    // Saved inside the project, so the designer may version/share their named palettes.
    // The asset is created lazily, only when the user presses SAVE PALETTE.
    public sealed class LevelForgePaletteLibrary : ScriptableObject
    {
        public const string AssetPath = "Assets/LevelForge/Editor/Palettes/LevelForgeSavedPalettes.asset";
        public const int MaxPalettes = 32;
        [SerializeField] private List<LevelForgeSavedPalette> palettes = new List<LevelForgeSavedPalette>();

        public static LevelForgePaletteLibrary Load()
        {
            return AssetDatabase.LoadAssetAtPath<LevelForgePaletteLibrary>(AssetPath);
        }

        public static LevelForgePaletteLibrary LoadOrCreate()
        {
            LevelForgePaletteLibrary library = Load();
            if (library != null) return library;

            if (AssetDatabase.LoadMainAssetAtPath(AssetPath) != null)
                throw new InvalidOperationException("La ruta de la biblioteca de paletas está ocupada por otro asset.");

            const string folder = "Assets/LevelForge/Editor/Palettes";
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets/LevelForge/Editor", "Palettes");

            library = CreateInstance<LevelForgePaletteLibrary>();
            AssetDatabase.CreateAsset(library, AssetPath);
            AssetDatabase.SaveAssets();
            return library;
        }

        public List<string> Names()
        {
            List<string> names = new List<string>();
            if (palettes == null) return names;
            foreach (LevelForgeSavedPalette palette in palettes)
                if (palette != null && !string.IsNullOrWhiteSpace(palette.name))
                    names.Add(palette.name);
            return names;
        }

        public LevelForgeSavedPalette Find(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || palettes == null) return null;
            foreach (LevelForgeSavedPalette palette in palettes)
                if (palette != null && string.Equals(palette.name, name, StringComparison.OrdinalIgnoreCase))
                    return palette;
            return null;
        }

        public bool SaveNamedPalette(string rawName, Color floor, Color wall, Color door, Color prop)
        {
            string name = (rawName ?? "").Trim();
            if (name.Length < 1 || name.Length > 48)
                throw new ArgumentException("El nombre de la paleta debe tener entre 1 y 48 caracteres.");

            if (palettes == null) palettes = new List<LevelForgeSavedPalette>();
            LevelForgeSavedPalette existing = Find(name);
            if (existing == null && palettes.Count >= MaxPalettes)
                throw new InvalidOperationException("La biblioteca está llena (máximo 32 paletas).");

            Undo.RecordObject(this, "LevelForge - Guardar paleta");
            if (existing == null)
            {
                existing = new LevelForgeSavedPalette();
                palettes.Add(existing);
            }
            existing.name = name;
            existing.floor = floor;
            existing.wall = wall;
            existing.door = door;
            existing.prop = prop;
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssets();
            return true;
        }

        public bool RemoveNamedPalette(string name)
        {
            LevelForgeSavedPalette palette = Find(name);
            if (palette == null) return false;
            Undo.RecordObject(this, "LevelForge - Eliminar paleta");
            palettes.Remove(palette);
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssets();
            return true;
        }
    }
}

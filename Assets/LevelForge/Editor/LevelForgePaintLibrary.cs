using UnityEditor;
using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>Bundled, categorized PAINT presets. No runtime dependency or asset mutation.</summary>
    internal static class LevelForgePaintLibrary
    {
        internal readonly struct Entry
        {
            internal readonly LevelForgePieceType Type;
            internal readonly string Label;
            internal readonly string Path;
            internal Entry(LevelForgePieceType type, string label, string path)
            { Type = type; Label = label; Path = path; }
        }

        internal static readonly Entry[] Entries =
        {
            new Entry(LevelForgePieceType.Floor, "Piso modular", "Assets/LevelForgeSamples/LF_Sample_Floor.prefab"),
            new Entry(LevelForgePieceType.Wall, "Pared recta", "Assets/LevelForgeSamples/LF_Sample_Wall.prefab"),
            new Entry(LevelForgePieceType.Door, "Marco de puerta", "Assets/LevelForgeSamples/LF_Sample_DoorFrame.prefab"),
            new Entry(LevelForgePieceType.Prop, "Objeto esférico", "Assets/LevelForgeSamples/LF_Sample_Prop.prefab"),
            new Entry(LevelForgePieceType.Wall, "Esquinero L", "Assets/LevelForgeSamples/Modular/LF_Modular_CornerL.prefab"),
            new Entry(LevelForgePieceType.Wall, "Unión T", "Assets/LevelForgeSamples/Modular/LF_Modular_JunctionT.prefab"),
            new Entry(LevelForgePieceType.Wall, "Cruce X", "Assets/LevelForgeSamples/Modular/LF_Modular_CrossX.prefab"),
            new Entry(LevelForgePieceType.Wall, "Media pared (longitud)", "Assets/LevelForgeSamples/Modular/LF_Modular_HalfLength.prefab"),
            new Entry(LevelForgePieceType.Wall, "Muro bajo", "Assets/LevelForgeSamples/Modular/LF_Modular_LowWall.prefab"),
            new Entry(LevelForgePieceType.Wall, "Ventana abierta", "Assets/LevelForgeSamples/Modular/LF_Modular_Window.prefab"),
            new Entry(LevelForgePieceType.Wall, "Columna", "Assets/LevelForgeSamples/Modular/LF_Modular_Column.prefab"),
            new Entry(LevelForgePieceType.Door, "Marco ancho", "Assets/LevelForgeSamples/Modular/LF_Modular_WideFrame.prefab"),
            new Entry(LevelForgePieceType.Floor, "Baldosa con marco", "Assets/LevelForgeSamples/Modular/LF_Modular_TrimTile.prefab"),
            new Entry(LevelForgePieceType.Prop, "Caja", "Assets/LevelForgeSamples/Modular/LF_Modular_Crate.prefab"),
            new Entry(LevelForgePieceType.Prop, "Mesa", "Assets/LevelForgeSamples/Modular/LF_Modular_Table.prefab"),
            new Entry(LevelForgePieceType.Prop, "Banco", "Assets/LevelForgeSamples/Modular/LF_Modular_Bench.prefab"),
            new Entry(LevelForgePieceType.Prop, "Barrera", "Assets/LevelForgeSamples/Modular/LF_Modular_Barrier.prefab"),
            new Entry(LevelForgePieceType.Prop, "Plataforma baja", "Assets/LevelForgeSamples/Modular/LF_Modular_Platform.prefab"),
            new Entry(LevelForgePieceType.Prop, "Estantería", "Assets/LevelForgeSamples/Modular/LF_Modular_Shelf.prefab"),
            new Entry(LevelForgePieceType.Wall, "Esquina extendida", "Assets/LevelForgeSamples/Modular/LF_Modular_CornerExtended.prefab"),
            new Entry(LevelForgePieceType.Wall, "Esquina lateral 1/4", "Assets/LevelForgeSamples/Modular/LF_Modular_CornerQuarterSide.prefab"),
            new Entry(LevelForgePieceType.Wall, "Esquina central 1/4", "Assets/LevelForgeSamples/Modular/LF_Modular_CornerQuarterCenter.prefab"),
            new Entry(LevelForgePieceType.Wall, "Marco abierto U", "Assets/LevelForgeSamples/Modular/LF_Modular_FrameU.prefab"),
            new Entry(LevelForgePieceType.Wall, "Marco cerrado O", "Assets/LevelForgeSamples/Modular/LF_Modular_FrameO.prefab"),
            new Entry(LevelForgePieceType.Wall, "Pared lateral", "Assets/LevelForgeSamples/Modular/LF_Modular_SideWall.prefab"),
            new Entry(LevelForgePieceType.Wall, "Ventana lateral", "Assets/LevelForgeSamples/Modular/LF_Modular_SideWindow.prefab"),
            new Entry(LevelForgePieceType.Wall, "Muros paralelos", "Assets/LevelForgeSamples/Modular/LF_Modular_ParallelWalls.prefab"),
            new Entry(LevelForgePieceType.Wall, "Muros paralelos 1/2", "Assets/LevelForgeSamples/Modular/LF_Modular_HalfParallel.prefab"),
            new Entry(LevelForgePieceType.Wall, "Media pared lateral 1/2", "Assets/LevelForgeSamples/Modular/LF_Modular_HalfSideWall.prefab"),
            new Entry(LevelForgePieceType.Wall, "Marco abierto 1/2", "Assets/LevelForgeSamples/Modular/LF_Modular_HalfOpenFrame.prefab"),
            new Entry(LevelForgePieceType.Wall, "Medias paredes opuestas", "Assets/LevelForgeSamples/Modular/LF_Modular_HalfOpposed.prefab"),
            new Entry(LevelForgePieceType.Wall, "Muro Z", "Assets/LevelForgeSamples/Modular/LF_Modular_ZigZag.prefab"),
            new Entry(LevelForgePieceType.Wall, "Muro Z invertido", "Assets/LevelForgeSamples/Modular/LF_Modular_ZigZagMirror.prefab"),
            new Entry(LevelForgePieceType.Floor, "Techo plano", "Assets/LevelForgeSamples/Modular/LF_Modular_RoofFlat.prefab"),
            new Entry(LevelForgePieceType.Wall, "Techo inclinado", "Assets/LevelForgeSamples/Modular/LF_Modular_RoofSlope.prefab"),
        };

        internal static bool IsBundled(GameObject prefab, LevelForgePieceType type)
        {
            if (!prefab) return false;
            string path = AssetDatabase.GetAssetPath(prefab);
            foreach (Entry entry in Entries)
                if (entry.Type == type && entry.Path == path) return true;
            return false;
        }
    }
}

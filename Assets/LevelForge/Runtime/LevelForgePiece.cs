using UnityEngine;

namespace LevelForgeDemo
{
    public enum LevelForgePieceType
    {
        Floor,
        Wall,
        Door,
        Prop
    }

    /// <summary>Identifies a generated piece and its logical grid cell.</summary>
    [DisallowMultipleComponent]
    public sealed class LevelForgePiece : MonoBehaviour
    {
        public LevelForgePieceType pieceType;
        public Vector2Int gridCell;
        [Min(0)] public int gridLayer; // 0 = legacy 2.5D; upper levels use room.wallHeight steps.

        [Header("Diagnóstico de recuperación JSON")]
        public bool usedMissingPrefabFallback;
        public string missingPrefabGuid;
        [Tooltip("GUID del prefab original, conservado al desvincular la copia para eliminar colliders.")]
        public string sourcePrefabGuid;
    }
}

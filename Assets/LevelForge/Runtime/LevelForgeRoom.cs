using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>Persistent configuration of a generated modular room.</summary>
    public enum LevelForgeEntranceSide { Front, Back, Left, Right }

    // Default values keep ALL existing v0.5 scenes compatible (tiled floors, physical colliders).
    public enum LevelForgeFloorMode { ModularTiles = 0, UnifiedSlab = 1 }
    public enum LevelForgeColliderPolicy { All = 0, None = 1, FloorsOnly = 2, FloorsAndStructures = 3 }
    // Only affects categories EXCLUDED by the collider policy. Old rooms default to Disable.
    public enum LevelForgeExcludedColliderMode { DisableComponents = 0, RemoveComponents = 1 }

    [DisallowMultipleComponent]
    public sealed class LevelForgeRoom : MonoBehaviour
    {
        [Min(3)] public int width = 7;
        [Min(3)] public int depth = 6;
        [Min(0.25f)] public float cellSize = 2f;
        [Min(0.5f)] public float wallHeight = 2.5f;

        [Header("Geometría y colisiones")]
        public LevelForgeFloorMode floorMode = LevelForgeFloorMode.ModularTiles;
        public LevelForgeColliderPolicy colliderPolicy = LevelForgeColliderPolicy.All;
        public LevelForgeExcludedColliderMode excludedColliderMode = LevelForgeExcludedColliderMode.DisableComponents;

        [Header("Datos de generación")]
        public bool hasEntrance = true;
        public bool useRealDoorway = true;

        [Header("Posición de entrada")]
        public LevelForgeEntranceSide entranceSide = LevelForgeEntranceSide.Front;
        [Tooltip("-1 centra la entrada en la pared. Los demás índices empiezan en 0.")]
        public int entranceIndex = -1;
    }
}

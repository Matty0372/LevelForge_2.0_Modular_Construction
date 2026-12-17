using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>Marks a single generated slab as a virtual floor for an entire LevelForge room.
    /// It is NOT a grid-cell LevelForgePiece. PAINT can still edit walls, doors and props.
    /// Floor painting/erasing is intentionally disabled in this alpha mode.</summary>
    [DisallowMultipleComponent]
    public sealed class LevelForgeUnifiedFloor : MonoBehaviour { }
}

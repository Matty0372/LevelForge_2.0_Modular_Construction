using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>Read-only provenance/stats for a LevelForge-generated optimized prefab.</summary>
    [DisallowMultipleComponent]
    public sealed class LevelForgeFusedModule : MonoBehaviour
    {
        [Header("Datos de origen (informativos)")]
        public string sourceRoom;
        public int sourcePieces;
        public int beforeRenderers;
        public int afterRenderers;
        public int beforeColliders;
        public int afterColliders;
        public string colliderStrategy;
        public string visualStrategy;
    }
}

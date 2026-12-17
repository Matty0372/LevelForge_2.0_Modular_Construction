using UnityEditor;
using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>Non-mutating estimate of room complexity. Prefab meshes may include non-triangle
    /// submeshes or renderer types whose triangle count cannot be inferred in advance.</summary>
    internal sealed class LevelForgeBuildEstimate
    {
        internal long RootPieces;
        internal long SceneGameObjects;
        internal long Triangles;
        internal long EligibleColliderComponents;
        internal bool IncompleteTriangleEstimate;
    }

    internal static class LevelForgeBuildEstimator
    {
        internal static LevelForgeBuildEstimate Calculate(int width, int depth,
            LevelForgeFloorMode floorMode, LevelForgeColliderPolicy physicsMode,
            bool entrance, bool doorwayFrame, GameObject floorPrefab,
            GameObject wallPrefab, GameObject doorPrefab)
        {
            LevelForgeBuildEstimate estimate = new LevelForgeBuildEstimate();
            long floorCount = floorMode == LevelForgeFloorMode.UnifiedSlab ? 1L : (long)width * depth;
            long perimeter = 2L * (width + depth);
            long doorCount = entrance ? 1L : 0L;
            long walls = perimeter - doorCount;
            Add(estimate, floorCount, floorMode == LevelForgeFloorMode.UnifiedSlab ? null : floorPrefab,
                false, physicsMode != LevelForgeColliderPolicy.None);
            Add(estimate, walls, wallPrefab, false,
                physicsMode == LevelForgeColliderPolicy.All || physicsMode == LevelForgeColliderPolicy.FloorsAndStructures);
            Add(estimate, doorCount, doorPrefab, doorwayFrame,
                physicsMode == LevelForgeColliderPolicy.All || physicsMode == LevelForgeColliderPolicy.FloorsAndStructures);
            return estimate;
        }

        private static void Add(LevelForgeBuildEstimate dest, long count, GameObject prefab,
            bool builtInDoorFrame, bool physicsAllowed)
        {
            if (count <= 0) return;
            dest.RootPieces += count;
            if (!prefab || !PrefabUtility.IsPartOfPrefabAsset(prefab))
            {
                int children = builtInDoorFrame ? 4 : 1; // frame root plus 3 primitive posts
                int triangles = builtInDoorFrame ? 36 : 12; // cube: 12 triangles
                int colliders = builtInDoorFrame ? 3 : 1;
                dest.SceneGameObjects += count * children;
                dest.Triangles += count * triangles;
                if (physicsAllowed) dest.EligibleColliderComponents += count * colliders;
                return;
            }
            dest.SceneGameObjects += count * prefab.GetComponentsInChildren<Transform>(true).Length;
            if (physicsAllowed)
                dest.EligibleColliderComponents += count * prefab.GetComponentsInChildren<Collider>(true).Length;
            long prefabTris = 0;
            int geometricRenderers = 0;
            foreach (MeshFilter mf in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!mf || !mf.sharedMesh)
                {
                    dest.IncompleteTriangleEstimate = true;
                    continue;
                }
                geometricRenderers++;
                prefabTris += CountMeshTriangles(mf.sharedMesh, dest);
            }
            foreach (SkinnedMeshRenderer smr in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!smr || !smr.sharedMesh)
                {
                    dest.IncompleteTriangleEstimate = true;
                    continue;
                }
                geometricRenderers++;
                prefabTris += CountMeshTriangles(smr.sharedMesh, dest);
            }
            if (prefab.GetComponentsInChildren<Renderer>(true).Length > geometricRenderers)
                dest.IncompleteTriangleEstimate = true;
            dest.Triangles += count * prefabTris;
        }

        private static long CountMeshTriangles(Mesh mesh, LevelForgeBuildEstimate dest)
        {
            long count = 0;
            try
            {
                for (int i = 0; i < mesh.subMeshCount; i++)
                {
                    if (mesh.GetTopology(i) == MeshTopology.Triangles)
                        count += mesh.GetIndexCount(i) / 3;
                    else
                        dest.IncompleteTriangleEstimate = true;
                }
            }
            catch (System.Exception)
            {
                dest.IncompleteTriangleEstimate = true;
            }
            return count;
        }
    }
}

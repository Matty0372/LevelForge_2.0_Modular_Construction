using UnityEditor;
using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>
    /// Read-only size diagnostics for prefab assets. No prefab is instantiated,
    /// resized or modified. Mesh bounds are approximate, not collision bounds.
    /// </summary>
    internal static class LevelForgePrefabFitDiagnostics
    {
        internal static string Describe(GameObject prefab, LevelForgePieceType type,
            float cellSize, float wallHeight)
        {
            if (!prefab)
                return $"{LevelForgeUi.Name(type)}: sin prefab; se usa la primitiva nativa.";
            if (!PrefabUtility.IsPartOfPrefabAsset(prefab))
                return $"{LevelForgeUi.Name(type)}: '{prefab.name}' no es un prefab válido.";
            if (float.IsNaN(cellSize) || float.IsInfinity(cellSize) ||
                float.IsNaN(wallHeight) || float.IsInfinity(wallHeight) ||
                cellSize <= 0f || wallHeight <= 0f)
                return $"{LevelForgeUi.Name(type)}: dimensiones de habitación no válidas.";

            if (!TryMeasure(prefab, out Bounds visualBounds))
                return $"{LevelForgeUi.Name(type)}: '{prefab.name}' no tiene malla medible. " +
                    "Revisa dimensiones y pivote manualmente.";

            Vector3 size = visualBounds.size;
            string report = $"{LevelForgeUi.Name(type)}: {prefab.name} · aprox. " +
                $"{size.x:0.##} × {size.y:0.##} × {size.z:0.##} (X/Y/Z).";

            if (LevelForgeWindow.IsSamplePrefab(prefab, type))
                return report + " Muestra: escala automática.";

            // A deliberate narrow platform or an open-frame doorway is not necessarily a bug.
            // This is an advisory only, and never blocks BUILD, PAINT or JSON export.
            bool mismatch = false;
            switch (type)
            {
                case LevelForgePieceType.Floor:
                    mismatch = OutsideTolerance(size.x, cellSize, 0.20f) ||
                               OutsideTolerance(size.z, cellSize, 0.20f);
                    break;
                case LevelForgePieceType.Wall:
                    mismatch = OutsideTolerance(size.x, cellSize, 0.20f) ||
                               OutsideTolerance(size.y, wallHeight, 0.20f);
                    break;
                case LevelForgePieceType.Door:
                    mismatch = OutsideTolerance(size.x, cellSize, 0.35f) ||
                               OutsideTolerance(size.y, wallHeight, 0.35f);
                    break;
                case LevelForgePieceType.Prop:
                    return report + " Los objetos no necesitan cubrir la celda.";
            }
            return report + (mismatch
                ? $" AVISO: difiere de celda {cellSize:0.##} / altura {wallHeight:0.##}. " +
                  "Los huecos o solapamientos pueden ser intencionales. Se conserva la escala original."
                : " Dimensiones compatibles en principio; revisa pivote y aspecto en Scene View.");
        }

        private static bool OutsideTolerance(float measured, float expected, float tolerance)
        {
            return measured < expected * (1f - tolerance) ||
                   measured > expected * (1f + tolerance);
        }

        private static bool TryMeasure(GameObject root, out Bounds bounds)
        {
            bounds = default;
            bool found = false;
            // Matrix converts mesh-local corners to the authored prefab root's space.
            // Explicit root scale is kept because the placed instance preserves it.
            Matrix4x4 toRoot = Matrix4x4.Scale(root.transform.localScale) *
                root.transform.worldToLocalMatrix;

            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!filter || !filter.sharedMesh) continue;
                AddBounds(filter.sharedMesh.bounds,
                    toRoot * filter.transform.localToWorldMatrix, ref bounds, ref found);
            }
            foreach (SkinnedMeshRenderer skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!skin || !skin.sharedMesh) continue;
                AddBounds(skin.sharedMesh.bounds,
                    toRoot * skin.transform.localToWorldMatrix, ref bounds, ref found);
            }
            return found;
        }

        private static void AddBounds(Bounds meshBounds, Matrix4x4 localToRoot,
            ref Bounds total, ref bool initialized)
        {
            Vector3 min = meshBounds.min;
            Vector3 max = meshBounds.max;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0 ? min.x : max.x,
                    (i & 2) == 0 ? min.y : max.y,
                    (i & 4) == 0 ? min.z : max.z);
                Vector3 transformed = localToRoot.MultiplyPoint3x4(corner);
                if (!initialized)
                {
                    total = new Bounds(transformed, Vector3.zero);
                    initialized = true;
                }
                else total.Encapsulate(transformed);
            }
        }
    }
}

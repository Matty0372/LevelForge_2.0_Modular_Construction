using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace LevelForgeDemo
{
    // Portable JSON snapshot. All positions are local to the LevelForge room.
    [Serializable]
    public sealed class LevelForgeBlueprintData
    {
        public int formatVersion = 1;
        public int width;
        public int depth;
        public float cellSize;
        public float wallHeight;
        public bool hasEntrance;
        public bool useRealDoorway;
        // Optional v0.5 fields: v1 Blueprints without these fields remain importable.
        public int entranceConfigVersion;
        // Optional v0.6 fields. Config v0 = legacy tiled floor + all colliders.
        public int generationConfigVersion;
        public LevelForgeFloorMode floorMode;
        public LevelForgeColliderPolicy colliderPolicy;
        // generationConfigVersion >= 2; older blueprints keep disabled-collider compatibility.
        public LevelForgeExcludedColliderMode excludedColliderMode;
        public bool hasUnifiedFloorGeometry;
        public Vector3 unifiedFloorPosition;
        public Quaternion unifiedFloorRotation;
        public Vector3 unifiedFloorScale;
        public LevelForgeEntranceSide entranceSide;
        public int entranceIndex;
        public bool hasAppearance;
        public LevelForgeThemePreset themePreset;
        public Color floorColor;
        public Color wallColor;
        public Color doorColor;
        public Color propColor;
        public bool includePrefabInstances;
        public List<LevelForgeBlueprintPiece> pieces = new List<LevelForgeBlueprintPiece>();
    }

    [Serializable]
    public sealed class LevelForgeBlueprintPiece
    {
        public LevelForgePieceType pieceType;
        public int x;
        public int z;
        public int layer; // Optional; older v1 JSON defaults to ground level.
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Vector3 localScale;
        // Unity GUIDs survive asset moves, but require assets to remain in this project.
        public string prefabGuid;
        public bool isOpenDoorFrame;
    }

    public static class LevelForgeBlueprintStorage
    {
        public static void Save(LevelForgeRoom room, string assetPath)
        {
            if (!room) throw new ArgumentNullException(nameof(room));
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal) ||
                !assetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Guarda el plano como JSON dentro de Assets.");

            LevelForgeBlueprintData data = new LevelForgeBlueprintData
            {
                width = room.width,
                depth = room.depth,
                cellSize = room.cellSize,
                wallHeight = room.wallHeight,
                hasEntrance = room.hasEntrance,
                useRealDoorway = room.useRealDoorway,
                entranceConfigVersion = 1,
                generationConfigVersion = 2,
                floorMode = room.floorMode,
                colliderPolicy = room.colliderPolicy,
                excludedColliderMode = room.excludedColliderMode,
                hasUnifiedFloorGeometry = room.GetComponentInChildren<LevelForgeUnifiedFloor>(true) != null,
                entranceSide = room.entranceSide,
                entranceIndex = room.entranceIndex
            };
            LevelForgeUnifiedFloor slab = room.GetComponentInChildren<LevelForgeUnifiedFloor>(true);
            if (slab)
            {
                data.unifiedFloorPosition = room.transform.InverseTransformPoint(slab.transform.position);
                data.unifiedFloorRotation = Quaternion.Inverse(room.transform.rotation) * slab.transform.rotation;
                // Root/"Floors" group is expected to have a unit scale in this alpha.
                Transform group = slab.transform.parent;
                data.unifiedFloorScale = group && group != room.transform
                    ? Vector3.Scale(group.localScale, slab.transform.localScale)
                    : slab.transform.localScale;
            }
            LevelForgeRoomAppearance appearance = room.GetComponent<LevelForgeRoomAppearance>();
            if (appearance)
            {
                data.hasAppearance = true;
                data.themePreset = appearance.preset;
                data.floorColor = appearance.floorColor;
                data.wallColor = appearance.wallColor;
                data.doorColor = appearance.doorColor;
                data.propColor = appearance.propColor;
                data.includePrefabInstances = appearance.includePrefabInstances;
            }

            foreach (LevelForgePiece piece in room.GetComponentsInChildren<LevelForgePiece>(true))
            {
                if (!piece) continue;
                GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(piece.gameObject);
                string guid = string.Empty;
                if (source)
                {
                    string sourcePath = AssetDatabase.GetAssetPath(source);
                    if (!string.IsNullOrEmpty(sourcePath))
                        guid = AssetDatabase.AssetPathToGUID(sourcePath);
                }

                // Keep unresolved GUIDs so a later import can recover the original asset.
                if (string.IsNullOrEmpty(guid) && !string.IsNullOrEmpty(piece.sourcePrefabGuid))
                    guid = piece.sourcePrefabGuid;

                if (string.IsNullOrEmpty(guid) && piece.usedMissingPrefabFallback &&
                    !string.IsNullOrEmpty(piece.missingPrefabGuid))
                    guid = piece.missingPrefabGuid;

                // Serialize in ROOM space, not immediate parent-group space.
                // This preserves positions and yaw after a user moves or rotates a group.
                // Scale is composed through the direct group, which is the hierarchy contract.
                Transform parent = piece.transform.parent;
                Vector3 relativeScale = parent && parent != room.transform
                    ? Vector3.Scale(parent.localScale, piece.transform.localScale)
                    : piece.transform.localScale;
                data.pieces.Add(new LevelForgeBlueprintPiece
                {
                    pieceType = piece.pieceType,
                    x = piece.gridCell.x,
                    z = piece.gridCell.y,
                    layer = piece.gridLayer,
                    localPosition = room.transform.InverseTransformPoint(piece.transform.position),
                    localRotation = Quaternion.Inverse(room.transform.rotation) * piece.transform.rotation,
                    localScale = relativeScale,
                    prefabGuid = guid,
                    isOpenDoorFrame = piece.pieceType == LevelForgePieceType.Door &&
                        piece.transform.Find("LeftPost") != null &&
                        piece.transform.Find("RightPost") != null
                });
            }

            if (data.pieces.Count > LevelForgeGenerationLimits.MaxBlueprintPieces)
                throw new InvalidOperationException("Demasiadas piezas para exportar con seguridad (máx. " +
                    LevelForgeGenerationLimits.MaxBlueprintPieces + "). Simplifica o fusiona piezas primero.");
            string path = Path.GetFullPath(assetPath);
            File.WriteAllText(path, JsonUtility.ToJson(data, true), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(assetPath);
            AssetDatabase.Refresh();
        }

        public static LevelForgeBlueprintData Load(string fullPath)
        {
            if (!File.Exists(fullPath)) throw new FileNotFoundException("No se encontró el plano.", fullPath);
            // Bound the file size before allocating or deserializing untrusted JSON.
            const long maxBlueprintBytes = 16L * 1024L * 1024L;
            if (new FileInfo(fullPath).Length > maxBlueprintBytes)
                throw new InvalidDataException("El JSON supera el límite de seguridad de 16 MB.");
            string json = File.ReadAllText(fullPath, Encoding.UTF8);
            LevelForgeBlueprintData data = JsonUtility.FromJson<LevelForgeBlueprintData>(json);
            if (data == null || data.formatVersion != 1 || data.pieces == null)
                throw new InvalidDataException("Formato de plano no válido. Se esperaba la versión 1.");
            if (data.width < 3 || data.width > LevelForgeGenerationLimits.MaxDimension ||
                data.depth < 3 || data.depth > LevelForgeGenerationLimits.MaxDimension ||
                !FiniteInRange(data.cellSize, 0.1f, LevelForgeGenerationLimits.MaxCellSize) ||
                !FiniteInRange(data.wallHeight, 0.1f, 50f))
                throw new InvalidDataException("Dimensiones de habitación, celda o pared no válidas.");
            if (data.generationConfigVersion > 0)
            {
                if (data.generationConfigVersion > 2)
                    throw new InvalidDataException("El plano usa una versión de configuración más reciente.");
                if (data.generationConfigVersion >= 2 &&
                    !Enum.IsDefined(typeof(LevelForgeExcludedColliderMode), data.excludedColliderMode))
                    throw new InvalidDataException("Modo de exclusión de colliders desconocido.");
                if (!Enum.IsDefined(typeof(LevelForgeFloorMode), data.floorMode) ||
                    !Enum.IsDefined(typeof(LevelForgeColliderPolicy), data.colliderPolicy))
                    throw new InvalidDataException("Política de piso o colliders desconocida.");
                if (data.hasUnifiedFloorGeometry && data.floorMode != LevelForgeFloorMode.UnifiedSlab)
                    throw new InvalidDataException("La geometría de losa no coincide con el tipo de piso.");
                if (data.hasUnifiedFloorGeometry &&
                    (!FiniteVector(data.unifiedFloorPosition, -100000f, 100000f) ||
                     !FiniteVector(data.unifiedFloorScale, 0.0001f, 100000f) ||
                     !ValidQuaternion(data.unifiedFloorRotation)))
                    throw new InvalidDataException("Transform de losa unificada no válido.");
            }
            if (data.entranceConfigVersion > 0)
            {
                if (!Enum.IsDefined(typeof(LevelForgeEntranceSide), data.entranceSide))
                    throw new InvalidDataException("Lado de entrada desconocido.");
                int edgeLength = (data.entranceSide == LevelForgeEntranceSide.Front ||
                    data.entranceSide == LevelForgeEntranceSide.Back) ? data.width : data.depth;
                if (data.entranceIndex < -1 || data.entranceIndex >= edgeLength)
                    throw new InvalidDataException("El índice de entrada excede la longitud de la pared.");
            }
            if (data.hasAppearance)
            {
                if (!Enum.IsDefined(typeof(LevelForgeThemePreset), data.themePreset))
                    throw new InvalidDataException("Tema de habitación no válido.");
                if (!ValidColor(data.floorColor) || !ValidColor(data.wallColor) ||
                    !ValidColor(data.doorColor) || !ValidColor(data.propColor))
                    throw new InvalidDataException("Colores de tema no válidos.");
            }
            if (data.pieces.Count > LevelForgeGenerationLimits.MaxBlueprintPieces)
                throw new InvalidDataException("El plano tiene demasiadas piezas (máx. " +
                    LevelForgeGenerationLimits.MaxBlueprintPieces + ").");
            foreach (LevelForgeBlueprintPiece part in data.pieces)
            {
                if (part == null || part.x < 0 || part.z < 0 ||
                    part.x >= data.width || part.z >= data.depth)
                    throw new InvalidDataException("El plano contiene una pieza fuera de su cuadrícula.");
                if (part.layer < 0 || part.layer > LevelForgeGenerationLimits.MaxPaintLayer)
                    throw new InvalidDataException("Capa de construcción fuera de rango.");
                if (!Enum.IsDefined(typeof(LevelForgePieceType), part.pieceType))
                    throw new InvalidDataException("Categoría de pieza desconocida.");
                if (!FiniteVector(part.localPosition, -100000f, 100000f))
                    throw new InvalidDataException("Posiciones no finitas o excesivas.");
                if (!FiniteVector(part.localScale, 0.0001f, 1000f))
                    throw new InvalidDataException("Escalas de piezas no válidas.");
                if (!ValidQuaternion(part.localRotation))
                    throw new InvalidDataException("Cuaternión de rotación no válido.");
            }
            return data;
        }

        private static bool ValidQuaternion(Quaternion q)
        {
            if (!Finite(q.x) || !Finite(q.y) || !Finite(q.z) || !Finite(q.w)) return false;
            float sq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            return sq >= 0.25f && sq <= 4f;
        }

        private static bool Finite(float f)
        {
            return !float.IsNaN(f) && !float.IsInfinity(f);
        }

        private static bool FiniteInRange(float f, float min, float max)
        {
            return Finite(f) && f >= min && f <= max;
        }

        private static bool FiniteVector(Vector3 v, float min, float max)
        {
            return FiniteInRange(v.x, min, max) && FiniteInRange(v.y, min, max) &&
                   FiniteInRange(v.z, min, max);
        }

        private static bool ValidColor(Color c)
        {
            // Accept HDR color values but reject corrupted/non-finite values.
            return FiniteInRange(c.r, -100f, 100f) && FiniteInRange(c.g, -100f, 100f) &&
                   FiniteInRange(c.b, -100f, 100f) && FiniteInRange(c.a, -100f, 100f);
        }
    }
}

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace LevelForgeDemo
{
    /// <summary>
    /// Isolated v19 prototype: makes a new mesh-baked prefab from LevelForge pieces.
    /// Source rooms/prefabs are NEVER modified, removed or disabled.
    /// </summary>
    public sealed class LevelForgeModuleFusionWindow : EditorWindow
    {
        private enum PartScope { FloorsOnly, AllLevelForgePieces }
        private enum CollisionStrategy { KeepSeparateColliders, OneStaticMeshCollider, NoColliders }
        private enum VisualStrategy { CombineExistingMeshes, RebuildCleanFloor }

        [SerializeField] private PartScope partScope = PartScope.FloorsOnly;
        [SerializeField] private VisualStrategy visualStrategy = VisualStrategy.CombineExistingMeshes;
        [SerializeField] private bool repeatTextureByCell = false;
        [SerializeField] private CollisionStrategy collisionStrategy = CollisionStrategy.KeepSeparateColliders;
        [SerializeField] private string moduleName = "LF_Module_Floor";
        [SerializeField] private bool placePreview = true;
        private Vector2 scroll;

        private const int MaxPieces = 1500;
        private const int MaxVertices = 240000;
        private const int MaxSubmeshInputs = 4800;

        private sealed class SourceData
        {
            internal LevelForgeRoom room;
            internal readonly List<LevelForgePiece> pieces = new List<LevelForgePiece>();
            internal readonly List<MeshFilter> filters = new List<MeshFilter>();
            internal readonly List<Collider> colliders = new List<Collider>();
            internal readonly Dictionary<Material, List<CombineInstance>> byMaterial =
                new Dictionary<Material, List<CombineInstance>>();
            internal int originalRenderers;
            internal int vertices;
            internal int submeshes;
            internal string error;
            internal Vector3 pivot;
            internal int countMaterials => byMaterial.Count;
        }

        [MenuItem("Tools/LevelForge/Module Fusion (Beta)")]
        public static void Open()
        {
            GetWindow<LevelForgeModuleFusionWindow>("Fusión de módulos").Show();
        }

        private void OnSelectionChange() { Repaint(); }
        private void OnHierarchyChange() { Repaint(); }

        // Presentation only: keep the existing IMGUI controls and fusion pipeline.
        private GUIStyle fusionHeaderStyle;
        private GUIStyle fusionPanelStyle;
        private GUIStyle fusionBrandStyle;
        private GUIStyle fusionSubtitleStyle;
        private GUIStyle fusionSectionStyle;
        private GUIStyle fusionBodyStyle;
        private GUIStyle fusionSuccessStyle;
        private GUIStyle fusionFooterStyle;
        private GUIStyle fusionActionStyle;
        private bool fusionDarkSkin;

        private void EnsureFusionStyles()
        {
            bool dark = EditorGUIUtility.isProSkin;
            if (fusionHeaderStyle != null && fusionDarkSkin == dark) return;
            fusionDarkSkin = dark;

            fusionHeaderStyle = new GUIStyle
            {
                padding = new RectOffset(16, 16, 15, 12),
                margin = new RectOffset(0, 0, 0, 10)
            };
            fusionPanelStyle = new GUIStyle
            {
                padding = new RectOffset(10, 10, 9, 10),
                margin = new RectOffset(0, 0, 0, 8)
            };
            fusionBrandStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 22, wordWrap = true, fixedHeight = 0f };
            fusionBrandStyle.normal.textColor = new Color32(238, 247, 248, 255);
            fusionSubtitleStyle = new GUIStyle(EditorStyles.label) { fontSize = 11, wordWrap = true, fixedHeight = 0f };
            fusionSubtitleStyle.normal.textColor = new Color32(154, 194, 203, 255);
            fusionSectionStyle = new GUIStyle(EditorStyles.boldLabel) { wordWrap = true, fixedHeight = 0f };
            fusionSectionStyle.normal.textColor = dark
                ? new Color32(206, 232, 232, 255) : new Color32(27, 72, 76, 255);
            fusionBodyStyle = new GUIStyle(EditorStyles.wordWrappedLabel) { fontSize = 11 };
            fusionBodyStyle.normal.textColor = dark
                ? new Color32(180, 195, 208, 255) : new Color32(49, 65, 77, 255);
            fusionSuccessStyle = new GUIStyle(fusionBodyStyle) { fontStyle = FontStyle.Bold };
            fusionSuccessStyle.normal.textColor = dark
                ? new Color32(112, 211, 174, 255) : new Color32(25, 105, 75, 255);
            fusionFooterStyle = new GUIStyle(fusionBodyStyle)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 10
            };
            fusionActionStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, wordWrap = true };
        }

        private void BeginFusionPanel(GUIStyle style, Color background, bool header = false)
        {
            Rect rect = EditorGUILayout.BeginVertical(style);
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(rect, background);
            if (header)
            {
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 2f, rect.width, 2f),
                    new Color32(43, 166, 161, 255));
            }
            else
            {
                Color border = fusionDarkSkin ? new Color32(55, 65, 81, 255) : new Color32(174, 187, 193, 255);
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1f), border);
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), border);
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1f, rect.height), border);
                EditorGUI.DrawRect(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), border);
            }
        }

        private void BeginFusionSection(string title)
        {
            BeginFusionPanel(fusionPanelStyle, fusionDarkSkin
                ? new Color32(37, 43, 54, 255) : new Color32(224, 232, 235, 255));
            GUILayout.Label(title, fusionSectionStyle);
            EditorGUILayout.Space(5);
        }

        private void OnGUI()
        {
            EnsureFusionStyles();
            SourceData pendingCreate = null;
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Clamp(position.width * 0.36f, 100f, 190f);
            try
            {
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(0, 0, position.width, position.height), fusionDarkSkin
                        ? new Color32(28, 33, 42, 255) : new Color32(211, 222, 226, 255));

                scroll = EditorGUILayout.BeginScrollView(scroll);
                try
                {
                    BeginFusionPanel(fusionHeaderStyle, new Color32(37, 53, 68, 255), true);
                    GUILayout.Label("LEVELFORGE", fusionBrandStyle);
                    GUILayout.Label("FUSIÓN DE MÓDULOS · " + LevelForgeUi.Version + " · Prototipo v19", fusionSubtitleStyle);
                    GUILayout.Label("OPTIMIZACIÓN NO DESTRUCTIVA", fusionSubtitleStyle);
                    EditorGUILayout.EndVertical();

                    GUILayout.Label("Crea un prefab independiente a partir de piezas de una sola habitación. " +
                        "Los originales se conservan.", fusionBodyStyle);
                    EditorGUILayout.Space(8);

                    BeginFusionSection("01 — CONFIGURACIÓN DEL MÓDULO");
                    partScope = (PartScope)LevelForgeUi.Popup("Piezas", partScope);
                    visualStrategy = (VisualStrategy)LevelForgeUi.Popup("Geometría visual", visualStrategy);
                    if (visualStrategy == VisualStrategy.RebuildCleanFloor)
                    {
                        repeatTextureByCell = EditorGUILayout.ToggleLeft("Repetir textura por celda (UV)", repeatTextureByCell);
                        EditorGUILayout.HelpBox("Reconstruye una losa sin juntas. Requiere pisos regulares, un material " +
                            "y un rectángulo completo. El módulo no conserva huecos ni detalles geométricos.", MessageType.Warning);
                    }
                    collisionStrategy = (CollisionStrategy)LevelForgeUi.Popup("Colliders del módulo", collisionStrategy);
                    moduleName = EditorGUILayout.TextField("Nombre del módulo", moduleName);
                    placePreview = EditorGUILayout.ToggleLeft("Crear copia en Scene View", placePreview);
                    EditorGUILayout.EndVertical();

                    BeginFusionSection("02 — ANÁLISIS DE SELECCIÓN");
                    GUILayout.Label("En Hierarchy, selecciona una habitación completa o varias piezas LevelForgePiece " +
                        "de la misma habitación. También puedes seleccionar un hijo de una pieza.", fusionBodyStyle);
                    EditorGUILayout.Space(4);
                    SourceData source = ReadSelection();
                    if (source.error != null)
                    {
                        EditorGUILayout.HelpBox(source.error, MessageType.Warning);
                    }
                    else
                    {
                        GUILayout.Label("Selección válida para la configuración actual.", fusionSuccessStyle);
                        EditorGUILayout.LabelField("Habitación", source.room.name);
                        EditorGUILayout.LabelField("Piezas", source.pieces.Count.ToString());
                        EditorGUILayout.LabelField("Materiales originales", source.countMaterials.ToString());
                        EditorGUILayout.Space(5);
                        GUILayout.Label("ORIGINAL → PREVISTO", fusionSectionStyle);
                        int expectedRenderers = visualStrategy == VisualStrategy.RebuildCleanFloor ? 1 : source.countMaterials;
                        int expectedColliders = collisionStrategy == CollisionStrategy.KeepSeparateColliders
                            ? source.colliders.Count : collisionStrategy == CollisionStrategy.OneStaticMeshCollider ? 1 : 0;
                        EditorGUILayout.LabelField("Renderizadores", $"{source.originalRenderers} → {expectedRenderers}");
                        EditorGUILayout.LabelField("Colliders", $"{source.colliders.Count} → {expectedColliders}");
                        if (visualStrategy == VisualStrategy.RebuildCleanFloor)
                        {
                            EditorGUILayout.LabelField("Vértices", $"{source.vertices} → 24");
                            GUILayout.Label("Losa cerrada: 12 triángulos. La apariencia depende también del material y sus texturas.", fusionBodyStyle);
                        }
                        else
                        {
                            EditorGUILayout.LabelField("Vértices a procesar", source.vertices.ToString());
                            if (source.countMaterials > 1)
                                EditorGUILayout.HelpBox("Una malla por material. Un prefab no implica un único draw call.", MessageType.Info);
                        }
                        if (source.colliders.Count == 0 && collisionStrategy == CollisionStrategy.OneStaticMeshCollider)
                            EditorGUILayout.HelpBox("No se detectaron colliders originales.", MessageType.Warning);
                    }
                    EditorGUILayout.EndVertical();

                    BeginFusionSection("03 — VALIDACIÓN Y GENERACIÓN");
                    switch (collisionStrategy)
                    {
                        case CollisionStrategy.KeepSeparateColliders:
                            EditorGUILayout.HelpBox("Conserva las formas originales (Box, Sphere, Capsule y MeshCollider) " +
                                "como hijos. Puede mejorar el render, no el número de colliders.", MessageType.Info);
                            break;
                        case CollisionStrategy.OneStaticMeshCollider:
                            EditorGUILayout.HelpBox("MeshCollider no convexo a partir de BoxColliders. Solo geometría estática, " +
                                "sin Rigidbody ni triggers y con un Physics Material común. No garantiza más FPS; compara en Profiler.", MessageType.Warning);
                            break;
                        case CollisionStrategy.NoColliders:
                            EditorGUILayout.HelpBox("El prefab no tendrá colisiones. Úsalo solo si no requiere física.", MessageType.Warning);
                            break;
                    }
                    bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
                    if (playing)
                        EditorGUILayout.HelpBox("Sal de Play Mode para crear el módulo.", MessageType.Info);
                    using (new EditorGUI.DisabledScope(source.error != null || playing))
                    {
                        Color previousBackground = GUI.backgroundColor;
                        try
                        {
                            if (GUI.enabled) GUI.backgroundColor = new Color32(70, 195, 190, 255);
                            if (GUILayout.Button("CREAR PREFAB OPTIMIZADO", fusionActionStyle, GUILayout.Height(38)))
                                pendingCreate = source;
                        }
                        finally { GUI.backgroundColor = previousBackground; }
                    }
                    GUILayout.Label("Se crean nuevos assets. Las piezas y prefabs originales se conservan.", fusionBodyStyle);
                    EditorGUILayout.EndVertical();

                    BeginFusionSection("LÍMITES DEL PROTOTIPO");
                    GUILayout.Label($"Máximo: {MaxPieces:N0} piezas y {MaxVertices:N0} vértices. No admite SkinnedMeshRenderers " +
                        "ni mallas no legibles. El piso continuo requiere un rectángulo sin huecos. " +
                        "El módulo no se integra en la cuadrícula ni en el JSON de habitaciones. Prueba sobre una copia.", fusionBodyStyle);
                    EditorGUILayout.EndVertical();
                    GUILayout.Label("LEVELFORGE · " + LevelForgeUi.Version + " · Fusión de módulos (Beta)", fusionFooterStyle);
                    EditorGUILayout.Space(8);
                }
                finally { EditorGUILayout.EndScrollView(); }
            }
            finally { EditorGUIUtility.labelWidth = previousLabelWidth; }

            // Open native save/confirmation dialogs only after closing layout groups.
            if (pendingCreate != null) CreateModule(pendingCreate);
        }

        private SourceData ReadSelection()
        {
            var data = new SourceData();
            var unique = new HashSet<LevelForgePiece>();
            foreach (GameObject go in Selection.gameObjects)
            {
                if (!go || EditorUtility.IsPersistent(go)) continue;
                LevelForgeRoom selectedRoom = go.GetComponent<LevelForgeRoom>();
                if (selectedRoom)
                {
                    foreach (LevelForgePiece p in selectedRoom.GetComponentsInChildren<LevelForgePiece>(false))
                        if (p && p.gameObject.activeInHierarchy) unique.Add(p);
                    continue;
                }
                LevelForgePiece selectedPiece = go.GetComponentInParent<LevelForgePiece>();
                if (selectedPiece && selectedPiece.gameObject.activeInHierarchy)
                    unique.Add(selectedPiece);
            }
            foreach (LevelForgePiece p in unique)
                if (partScope == PartScope.AllLevelForgePieces || p.pieceType == LevelForgePieceType.Floor)
                    data.pieces.Add(p);
            data.pieces.Sort((a, b) =>
            {
                int c = a.pieceType.CompareTo(b.pieceType);
                if (c != 0) return c;
                c = a.gridCell.y.CompareTo(b.gridCell.y);
                return c != 0 ? c : a.gridCell.x.CompareTo(b.gridCell.x);
            });
            if (data.pieces.Count < 2)
            {
                GameObject selected = Selection.activeGameObject;
                LevelForgeRoom selectedRoom = selected ? selected.GetComponentInParent<LevelForgeRoom>() : null;
                data.error = partScope == PartScope.FloorsOnly && selectedRoom &&
                    selectedRoom.floorMode == LevelForgeFloorMode.UnifiedSlab
                    ? "La losa unificada ya es una sola pieza. No requiere fusión de pisos."
                    : "Selecciona al menos dos piezas compatibles de una misma habitación.";
                return data;
            }
            if (data.pieces.Count > MaxPieces)
            {
                data.error = $"Límite de seguridad: {MaxPieces} piezas por fusión.";
                return data;
            }
            data.room = data.pieces[0].GetComponentInParent<LevelForgeRoom>();
            if (!data.room)
            {
                data.error = "La pieza seleccionada no pertenece a una LevelForgeRoom.";
                return data;
            }
            foreach (LevelForgePiece piece in data.pieces)
            {
                if (piece.GetComponentInParent<LevelForgeRoom>() != data.room)
                {
                    data.error = "No combines piezas de dos habitaciones distintas en el mismo módulo.";
                    return data;
                }
                if (piece.GetComponentInParent<Rigidbody>() ||
                    piece.GetComponentInParent<ArticulationBody>() ||
                    piece.GetComponentInChildren<Rigidbody>(true) ||
                    piece.GetComponentInChildren<ArticulationBody>(true))
                {
                    data.error = "Las piezas tienen física dinámica (Rigidbody/ArticulationBody). " +
                        "Este prototipo solo admite estructuras estáticas.";
                    return data;
                }
            }

            // A stable pivot near the first piece, with all vertices written in world-relative coordinates.
            data.pivot = data.pieces[0].transform.position;
            foreach (LevelForgePiece p in data.pieces)
            {
                if (p.GetComponentInChildren<SkinnedMeshRenderer>(false))
                {
                    data.error = "SkinnedMeshRenderer no está soportado en este prototipo.";
                    return data;
                }
                foreach (MeshFilter filter in p.GetComponentsInChildren<MeshFilter>(false))
                {
                    if (!filter || !filter.sharedMesh) continue;
                    MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                    if (!renderer || !renderer.enabled || !filter.gameObject.activeInHierarchy) continue;
                    Mesh mesh = filter.sharedMesh;
                    if (!mesh.isReadable)
                    {
                        data.error = $"La malla '{mesh.name}' no es legible (Read/Write desactivado). " +
                            "No se alterarán sus ajustes de importación automáticamente.";
                        return data;
                    }
                    if (mesh.subMeshCount == 0)
                    {
                        data.error = $"La malla '{mesh.name}' no contiene submallas.";
                        return data;
                    }
                    if ((filter.transform.localToWorldMatrix).determinant < 0f)
                    {
                        data.error = "Hay escalas reflejadas (negativas). " +
                            "No se pueden fusionar de forma segura en esta versión.";
                        return data;
                    }
                    Material[] mats = renderer.sharedMaterials;
                    if (mats == null || mats.Length < mesh.subMeshCount)
                    {
                        data.error = $"'{filter.name}' no tiene un material para cada submalla.";
                        return data;
                    }
                    for (int materialIndex = 0; materialIndex < mesh.subMeshCount; materialIndex++)
                    {
                        Material m = mats[materialIndex];
                        if (!m)
                        {
                            data.error = $"'{filter.name}' tiene materiales sin asignar.";
                            return data;
                        }
                    }
                    data.originalRenderers++;
                    data.vertices += mesh.vertexCount;
                    data.submeshes += mesh.subMeshCount;
                    data.filters.Add(filter);
                    for (int s = 0; s < mesh.subMeshCount; s++)
                    {
                        Material mat = mats[s];
                        if (!data.byMaterial.TryGetValue(mat, out var list))
                        {
                            list = new List<CombineInstance>();
                            data.byMaterial.Add(mat, list);
                        }
                        list.Add(new CombineInstance
                        {
                            mesh = mesh,
                            subMeshIndex = s,
                            transform = Matrix4x4.Translate(-data.pivot) * filter.transform.localToWorldMatrix
                        });
                    }
                }
                foreach (Collider col in p.GetComponentsInChildren<Collider>(false))
                    if (col && col.enabled && col.gameObject.activeInHierarchy)
                        data.colliders.Add(col);
            }
            if (data.filters.Count == 0)
                data.error = "No se encontraron MeshFilter + MeshRenderer activos en las piezas.";
            else if (data.vertices > MaxVertices || data.submeshes > MaxSubmeshInputs)
                data.error = $"Límite de seguridad: máximo {MaxVertices} vértices / " +
                    $"{MaxSubmeshInputs} submallas por fusión.";
            else if (data.countMaterials > 64)
                data.error = "Demasiados materiales distintos (máximo 64). " +
                    "Agrupa piezas de materiales compatibles para obtener mejores resultados.";
            else if (visualStrategy == VisualStrategy.RebuildCleanFloor &&
                     (data.error = ValidateCleanFloor(data)) != null)
            {
                // No-op: the refusal message is shown before the create button.
            }
            else if (collisionStrategy == CollisionStrategy.OneStaticMeshCollider)
                data.error = CheckSingleColliderSafety(data);
            else if (collisionStrategy == CollisionStrategy.KeepSeparateColliders)
            {
                foreach (Collider col in data.colliders)
                    if (!(col is BoxCollider || col is SphereCollider ||
                          col is CapsuleCollider || col is MeshCollider))
                    {
                        data.error = $"Collider no compatible: {col.GetType().Name}.";
                        break;
                    }
            }
            return data;
        }

        // The clean-floor mode is deliberately conservative: it must never fill
        // intentional gaps, distort authored decorations, or merge different floors.
        private string ValidateCleanFloor(SourceData data)
        {
            if (partScope != PartScope.FloorsOnly)
                return "Reconstruir piso continuo requiere Solo pisos.";
            if (data.countMaterials != 1)
                return "La reconstrucción requiere un solo material. Usa Combinar mallas existentes para varios materiales.";
            float cell = data.room.cellSize;
            if (cell <= 0f || float.IsNaN(cell) || float.IsInfinity(cell))
                return "Tamaño de celda no válido.";
            int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
            var occupancy = new HashSet<Vector2Int>();
            Vector3 firstCenter = Vector3.zero;
            Vector2Int firstCell = Vector2Int.zero;
            bool first = true;
            float baseMinY = 0f, baseMaxY = 0f;
            foreach (LevelForgePiece piece in data.pieces)
            {
                if (piece.pieceType != LevelForgePieceType.Floor)
                    return "Solo admite piezas de piso.";
                if (!occupancy.Add(piece.gridCell))
                    return "Hay pisos duplicados en una celda. Selecciona una región sin duplicados.";
                minX = Mathf.Min(minX, piece.gridCell.x); maxX = Mathf.Max(maxX, piece.gridCell.x);
                minZ = Mathf.Min(minZ, piece.gridCell.y); maxZ = Mathf.Max(maxZ, piece.gridCell.y);
                MeshFilter[] filters = piece.GetComponentsInChildren<MeshFilter>(false);
                if (filters.Length != 1 || !filters[0].sharedMesh)
                    return "La losa limpia exige una malla simple por celda. No se fusionarán piezas decorativas complejas.";
                MeshFilter filter = filters[0];
                if (!filter.GetComponent<MeshRenderer>())
                    return "Cada celda necesita un MeshRenderer válido.";
                Bounds bounds = MeshBoundsInRoom(data.room.transform, filter);
                float thickness = bounds.size.y;
                if (bounds.size.x < cell * 0.90f || bounds.size.z < cell * 0.90f ||
                    bounds.size.x > cell * 1.02f || bounds.size.z > cell * 1.02f ||
                    thickness < 0.002f || thickness > cell * 0.40f)
                    return $"'{piece.name}' no tiene dimensiones de baldosa compatibles con celda {cell:0.##}. " +
                           "Usa Combinar mallas existentes para conservar las dimensiones originales.";
                Vector3 center = data.room.transform.InverseTransformPoint(piece.transform.position);
                if (first)
                {
                    first = false;
                    firstCenter = center;
                    firstCell = piece.gridCell;
                    baseMinY = bounds.min.y;
                    baseMaxY = bounds.max.y;
                }
                else
                {
                    float expectedX = firstCenter.x + (piece.gridCell.x - firstCell.x) * cell;
                    float expectedZ = firstCenter.z + (piece.gridCell.y - firstCell.y) * cell;
                    Bounds reference = MeshBoundsInRoom(data.room.transform,
                        data.pieces[0].GetComponentInChildren<MeshFilter>(false));
                    if (Mathf.Abs(bounds.size.x - reference.size.x) > 0.02f * cell ||
                        Mathf.Abs(bounds.size.z - reference.size.z) > 0.02f * cell ||
                        Mathf.Abs(center.x - expectedX) > 0.02f * cell ||
                        Mathf.Abs(center.z - expectedZ) > 0.02f * cell ||
                        Mathf.Abs(center.y - firstCenter.y) > 0.02f * cell ||
                        Mathf.Abs(bounds.min.y - baseMinY) > 0.02f * cell ||
                        Mathf.Abs(bounds.max.y - baseMaxY) > 0.02f * cell)
                        return "Las piezas están desplazadas, giradas o tienen alturas distintas. " +
                               "La reconstrucción limpia no alterará diseños personalizados.";
                }
            }
            long regionCells = (long)(maxX - minX + 1) * (maxZ - minZ + 1);
            if (regionCells != occupancy.Count)
                return $"La selección no es un rectángulo completo: {occupancy.Count}/{regionCells} " +
                       "celdas presentes. Usa Combinar mallas existentes para conservar los huecos.";
            return null;
        }

        private static Material FirstMaterial(SourceData data)
        {
            foreach (var pair in data.byMaterial) return pair.Key;
            throw new InvalidOperationException("No se encontró un material visual.");
        }

        private static Bounds MeshBoundsInRoom(Transform room, MeshFilter filter)
        {
            Bounds localBounds = filter.sharedMesh.bounds;
            Matrix4x4 intoRoom = room.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            Vector3 c = localBounds.center, h = localBounds.extents;
            Bounds output = new Bounds(intoRoom.MultiplyPoint3x4(c), Vector3.zero);
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
                output.Encapsulate(intoRoom.MultiplyPoint3x4(c + Vector3.Scale(h, new Vector3(x, y, z))));
            return output;
        }

        private static Mesh BuildCleanFloorMesh(SourceData data, string name, bool tiledUv)
        {
            int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            Vector3 baseCenter = Vector3.zero;
            Vector2Int baseCell = Vector2Int.zero;
            bool first = true;
            foreach (LevelForgePiece p in data.pieces)
            {
                minX = Mathf.Min(minX, p.gridCell.x); maxX = Mathf.Max(maxX, p.gridCell.x);
                minZ = Mathf.Min(minZ, p.gridCell.y); maxZ = Mathf.Max(maxZ, p.gridCell.y);
                MeshFilter filter = p.GetComponentInChildren<MeshFilter>(false);
                Bounds b = MeshBoundsInRoom(data.room.transform, filter);
                minY = Mathf.Min(minY, b.min.y);
                maxY = Mathf.Max(maxY, b.max.y);
                if (first) { baseCenter = data.room.transform.InverseTransformPoint(p.transform.position);
                             baseCell = p.gridCell; first = false; }
            }
            float cell = data.room.cellSize;
            float left = baseCenter.x + (minX - baseCell.x - 0.5f) * cell;
            float right = baseCenter.x + (maxX - baseCell.x + 0.5f) * cell;
            float front = baseCenter.z + (minZ - baseCell.y - 0.5f) * cell;
            float back = baseCenter.z + (maxZ - baseCell.y + 0.5f) * cell;
            float u = tiledUv ? maxX - minX + 1 : 1f;
            float v = tiledUv ? maxZ - minZ + 1 : 1f;
            var verts = new List<Vector3>(24);
            var uv = new List<Vector2>(24);
            var tris = new List<int>(36);
            // Every face has four vertices; no internal tile faces or vertex seams.
            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float tilesU = 1f, float tilesV = 1f)
            {
                int offset = verts.Count;
                Vector3 pivot = data.pivot;
                Transform room = data.room.transform;
                verts.Add(room.TransformPoint(a) - pivot);
                verts.Add(room.TransformPoint(b) - pivot);
                verts.Add(room.TransformPoint(c) - pivot);
                verts.Add(room.TransformPoint(d) - pivot);
                uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(tilesU, 0));
                uv.Add(new Vector2(tilesU, tilesV)); uv.Add(new Vector2(0, tilesV));
                tris.Add(offset); tris.Add(offset + 1); tris.Add(offset + 2);
                tris.Add(offset); tris.Add(offset + 2); tris.Add(offset + 3);
            }
            Face(new Vector3(left, maxY, front), new Vector3(left, maxY, back),
                 new Vector3(right, maxY, back), new Vector3(right, maxY, front), v, u);
            Face(new Vector3(left, minY, front), new Vector3(right, minY, front),
                 new Vector3(right, minY, back), new Vector3(left, minY, back), u, v);
            Face(new Vector3(left, minY, front), new Vector3(left, maxY, front),
                 new Vector3(right, maxY, front), new Vector3(right, minY, front));
            Face(new Vector3(left, minY, back), new Vector3(right, minY, back),
                 new Vector3(right, maxY, back), new Vector3(left, maxY, back));
            Face(new Vector3(left, minY, front), new Vector3(left, minY, back),
                 new Vector3(left, maxY, back), new Vector3(left, maxY, front));
            Face(new Vector3(right, minY, front), new Vector3(right, maxY, front),
                 new Vector3(right, maxY, back), new Vector3(right, minY, back));
            Mesh mesh = new Mesh { name = name + "_CleanFloor" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static string CheckSingleColliderSafety(SourceData data)
        {
            if (data.colliders.Count < 2)
                return "Necesitas al menos DOS colliders originales para reducir su número.";
            if (data.pieces.Exists(p => p.pieceType != LevelForgePieceType.Floor))
                return "El collider único solo está permitido con piezas FLOOR en esta primera versión.";
            PhysicsMaterial material = null;
            bool first = true;
            foreach (Collider collider in data.colliders)
            {
                BoxCollider box = collider as BoxCollider;
                if (!box) return "El collider único admite solo BoxColliders. " +
                    "Usa Conservar colliders separados para otros tipos.";
                if (box.isTrigger) return "No se fusionarán colliders configurados como Trigger.";
                if (Mathf.Min(box.size.x, box.size.y, box.size.z) <= 0.0001f ||
                    Mathf.Min(Mathf.Abs(box.transform.lossyScale.x), Mathf.Abs(box.transform.lossyScale.y),
                        Mathf.Abs(box.transform.lossyScale.z)) <= 0.0001f)
                    return "Hay un BoxCollider con volumen cero o escala no válida.";
                if (box.gameObject.layer != data.colliders[0].gameObject.layer)
                    return "Los BoxColliders usan capas de colisión diferentes.";
                if (first) { material = box.sharedMaterial; first = false; }
                else if (box.sharedMaterial != material)
                    return "Los Physics Materials de los BoxColliders son diferentes.";
                if (box.transform.localToWorldMatrix.determinant < 0f)
                    return "Los BoxColliders usan una transformación reflejada.";
            }
            return null;
        }

        private void CreateModule(SourceData data)
        {
            if (data == null || data.error != null) return;
            string cleanName = SanitizeName(moduleName);
            if (string.IsNullOrEmpty(cleanName))
            {
                EditorUtility.DisplayDialog("LevelForge", "Escribe un nombre válido para el módulo.", "Aceptar");
                return;
            }
            string proposed = EditorUtility.SaveFilePanelInProject(
                "Guardar nuevo módulo LevelForge", cleanName, "prefab",
                "Se creará un prefab nuevo; nunca se reemplazará un asset existente.");
            if (string.IsNullOrEmpty(proposed)) return;
            proposed = AssetDatabase.GenerateUniqueAssetPath(proposed);
            string visualWarning = visualStrategy == VisualStrategy.RebuildCleanFloor
                ? "Losa nueva: elimina juntas y detalles; la textura puede mostrar líneas.\n"
                : "";
            string physicsWarning = collisionStrategy == CollisionStrategy.OneStaticMeshCollider
                ? "Mesh Collider estático no convexo: puede ser más costoso. Usa Profiler.\n"
                : "";
            bool proceed = EditorUtility.DisplayDialog("Confirmar fusión no destructiva",
                $"Piezas: {data.pieces.Count}\nGeometría: {LevelForgeUi.Name(visualStrategy)}\nRenderizadores: {data.originalRenderers} → " +
                $"{(visualStrategy == VisualStrategy.RebuildCleanFloor ? 1 : data.countMaterials)}\nColliders: {data.colliders.Count} → " +
                $"{(collisionStrategy == CollisionStrategy.KeepSeparateColliders ? data.colliders.Count : collisionStrategy == CollisionStrategy.OneStaticMeshCollider ? 1 : 0)}\n\n" +
                visualWarning + physicsWarning + "Se crearán archivos nuevos. Los originales quedan intactos.\n\n" +
                proposed, "Crear módulo", "Cancelar");
            if (!proceed) return;
            var createdAssets = new List<string>();
            GameObject staging = null;
            bool prefabSaved = false;
            try
            {
                staging = new GameObject(cleanName);
                staging.transform.position = Vector3.zero;
                staging.transform.rotation = Quaternion.identity;
                int resultingRenderers = 0;
                Mesh cleanVisual = null;
                if (visualStrategy == VisualStrategy.RebuildCleanFloor)
                {
                    cleanVisual = BuildCleanFloorMesh(data, cleanName, repeatTextureByCell);
                    string meshPath = AssetDatabase.GenerateUniqueAssetPath(
                        Path.ChangeExtension(proposed, null) + "_CleanFloor.asset");
                    AssetDatabase.CreateAsset(cleanVisual, meshPath);
                    createdAssets.Add(meshPath);
                    if (!AssetDatabase.LoadAssetAtPath<Mesh>(meshPath))
                        throw new InvalidOperationException("No se pudo guardar la losa visual.");
                    var visual = new GameObject("Visual_00_CleanFloor");
                    visual.transform.SetParent(staging.transform, false);
                    visual.AddComponent<MeshFilter>().sharedMesh = cleanVisual;
                    visual.AddComponent<MeshRenderer>().sharedMaterial = FirstMaterial(data);
                    resultingRenderers = 1;
                }
                else
                {
                    int matIndex = 0;
                    foreach (var entry in data.byMaterial)
                    {
                        Mesh combined = new Mesh
                        {
                            name = cleanName + "_Visual_" + matIndex,
                            indexFormat = IndexFormat.UInt32
                        };
                        combined.CombineMeshes(entry.Value.ToArray(), true, true, false);
                        combined.RecalculateBounds();
                        string meshPath = AssetDatabase.GenerateUniqueAssetPath(
                            Path.ChangeExtension(proposed, null) + $"_Visual_{matIndex:D2}.asset");
                        AssetDatabase.CreateAsset(combined, meshPath);
                        createdAssets.Add(meshPath);
                        if (!AssetDatabase.LoadAssetAtPath<Mesh>(meshPath))
                            throw new InvalidOperationException("No se pudo guardar la malla visual: " + meshPath);
                        var part = new GameObject($"Visual_{matIndex:D2}_{entry.Key.name}");
                        part.transform.SetParent(staging.transform, false);
                        part.AddComponent<MeshFilter>().sharedMesh = combined;
                        var rend = part.AddComponent<MeshRenderer>();
                        rend.sharedMaterial = entry.Key;
                        matIndex++;
                    }
                    resultingRenderers = data.countMaterials;
                }
                int producedColliders = 0;
                if (collisionStrategy == CollisionStrategy.KeepSeparateColliders)
                    producedColliders = CopyColliders(data, staging.transform);
                else if (collisionStrategy == CollisionStrategy.OneStaticMeshCollider)
                {
                    Mesh mesh = visualStrategy == VisualStrategy.RebuildCleanFloor
                        ? cleanVisual : MakeColliderMesh(data, cleanName);
                    if (visualStrategy == VisualStrategy.CombineExistingMeshes)
                    {
                        string collisionAssetPath = AssetDatabase.GenerateUniqueAssetPath(
                            Path.ChangeExtension(proposed, null) + "_Physics.asset");
                        AssetDatabase.CreateAsset(mesh, collisionAssetPath);
                        createdAssets.Add(collisionAssetPath);
                        if (!AssetDatabase.LoadAssetAtPath<Mesh>(collisionAssetPath))
                            throw new InvalidOperationException("No se pudo guardar la malla de colisión.");
                    }
                    staging.layer = data.colliders[0].gameObject.layer;
                    MeshCollider newCollider = staging.AddComponent<MeshCollider>();
                    newCollider.sharedMesh = mesh;
                    newCollider.convex = false;
                    newCollider.sharedMaterial = data.colliders[0].sharedMaterial;
                    producedColliders = 1;
                }

                var info = staging.AddComponent<LevelForgeFusedModule>();
                info.sourceRoom = data.room.name;
                info.sourcePieces = data.pieces.Count;
                info.beforeRenderers = data.originalRenderers;
                info.afterRenderers = resultingRenderers;
                info.beforeColliders = data.colliders.Count;
                info.afterColliders = producedColliders;
                info.colliderStrategy = collisionStrategy.ToString();
                info.visualStrategy = visualStrategy.ToString();

                bool success;
                GameObject asset = PrefabUtility.SaveAsPrefabAsset(staging, proposed, out success);
                if (!success || !asset) throw new InvalidOperationException("Unity no pudo guardar el prefab.");
                prefabSaved = true;
                AssetDatabase.SaveAssets();
                Selection.activeObject = asset;
                if (placePreview)
                {
                    GameObject instance = PrefabUtility.InstantiatePrefab(asset, data.room.gameObject.scene) as GameObject;
                    if (instance)
                    {
                        float xOffset = Mathf.Max(5f, data.room.width * data.room.cellSize + 4f);
                        instance.transform.position = data.pivot + Vector3.right * xOffset;
                        Undo.RegisterCreatedObjectUndo(instance, "LevelForge - Spawn fused module preview");
                        EditorSceneManager.MarkSceneDirty(instance.scene);
                        Selection.activeGameObject = instance;
                        SceneView.RepaintAll();
                    }
                }
                Debug.Log($"[LevelForge Module Fusion] Creado '{proposed}': " +
                    $"{data.pieces.Count} piezas, renderer {data.originalRenderers}→{resultingRenderers}, " +
                    $"colliders {data.colliders.Count}→{producedColliders}, " +
                    $"geometría={visualStrategy}. Sin alterar originales.");
                EditorUtility.DisplayDialog("Módulo creado",
                    $"Prefab guardado:\n{proposed}\n\n" +
                    $"Renderizadores: {data.originalRenderers} → {resultingRenderers}\n" +
                    $"Colliders: {data.colliders.Count} → {producedColliders}\n\n" +
                    "Esta comparación NO es una medición de FPS. Usa Unity Profiler para comprobar ganancias reales.",
                    "Entendido");
            }
            catch (Exception e)
            {
                Debug.LogError("[LevelForge Module Fusion] Operación abortada: " + e);
                if (!prefabSaved)
                {
                    foreach (string path in createdAssets)
                        AssetDatabase.DeleteAsset(path);  // Only newly created assets of this failed run.
                }
                EditorUtility.DisplayDialog("No se generó el módulo",
                    "No se ha modificado ninguna pieza original.\n\n" + e.Message, "Aceptar");
            }
            finally
            {
                if (staging) DestroyImmediate(staging);
                AssetDatabase.SaveAssets();
            }
        }

        private static int CopyColliders(SourceData data, Transform output)
        {
            int count = 0;
            foreach (Collider original in data.colliders)
            {
                GameObject child = new GameObject($"Physics_{count:D3}_{original.GetType().Name}");
                child.transform.SetParent(output, false);
                child.transform.localPosition = original.transform.position - data.pivot;
                child.transform.localRotation = original.transform.rotation;
                child.transform.localScale = original.transform.lossyScale;
                child.layer = original.gameObject.layer;
                child.tag = original.gameObject.tag;
                Collider newCollider;
                if (original is BoxCollider b)
                {
                    var c = child.AddComponent<BoxCollider>();
                    c.center = b.center; c.size = b.size;
                    newCollider = c;
                }
                else if (original is SphereCollider s)
                {
                    var c = child.AddComponent<SphereCollider>();
                    c.center = s.center; c.radius = s.radius;
                    newCollider = c;
                }
                else if (original is CapsuleCollider cap)
                {
                    var c = child.AddComponent<CapsuleCollider>();
                    c.center = cap.center; c.radius = cap.radius;
                    c.height = cap.height; c.direction = cap.direction;
                    newCollider = c;
                }
                else if (original is MeshCollider mesh)
                {
                    var c = child.AddComponent<MeshCollider>();
                    c.sharedMesh = mesh.sharedMesh; c.convex = mesh.convex;
                    c.cookingOptions = mesh.cookingOptions;
                    newCollider = c;
                }
                else throw new InvalidOperationException("Collider no compatible: " + original.GetType().Name);
                newCollider.sharedMaterial = original.sharedMaterial;
                newCollider.isTrigger = original.isTrigger;
                count++;
            }
            return count;
        }

        private static Mesh MakeColliderMesh(SourceData data, string name)
        {
            // Each original BoxCollider is reproduced as 12 triangles, without
            // filling holes between cells (unlike a naive room-wide BoxCollider).
            var vertices = new List<Vector3>(data.colliders.Count * 8);
            var indices = new List<int>(data.colliders.Count * 36);
            int[] pattern = {
                0,2,1, 1,2,3, // -Z
                4,5,6, 5,7,6, // +Z
                0,4,2, 2,4,6, // -X
                1,3,5, 5,3,7, // +X
                0,1,4, 4,1,5, // -Y
                2,6,3, 3,6,7  // +Y
            };
            foreach (Collider item in data.colliders)
            {
                BoxCollider b = (BoxCollider)item;
                Vector3 half = b.size * .5f;
                Vector3 c = b.center;
                Matrix4x4 matrix = Matrix4x4.Translate(-data.pivot) * b.transform.localToWorldMatrix;
                int offset = vertices.Count;
                for (int z = -1; z <= 1; z += 2)
                for (int y = -1; y <= 1; y += 2)
                for (int x = -1; x <= 1; x += 2)
                    vertices.Add(matrix.MultiplyPoint3x4(c + new Vector3(x * half.x, y * half.y, z * half.z)));
                foreach (int i in pattern) indices.Add(offset + i);
            }
            Mesh mesh = new Mesh { name = name + "_Collider", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(indices, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().Trim('.');
            return name.Length > 80 ? name.Substring(0, 80) : name;
        }
    }
}
#endif

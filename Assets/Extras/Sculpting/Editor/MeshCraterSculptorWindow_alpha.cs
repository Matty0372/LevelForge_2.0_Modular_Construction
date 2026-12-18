using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public class MeshCraterSculptorWindow : EditorWindow
{
    private enum SculptMode
    {
        Crater,      // Hunde el centro y levanta un ligero borde alrededor
        Dent,        // Abolladura irregular hacia adentro
        Rubble,      // Eleva relieve o escombros hacia afuera
        Smooth       // Suaviza y aplana la zona deformada
    }

    private struct RaycastMeshHit
    {
        public MeshFilter meshFilter;
        public Vector3 worldPoint;
        public Vector3 worldNormal;
        public float distance;
    }

    private const string ClonedTag = "_SculptedInstance";
    private const int MinSculptVertices = 600;
    private const int MaxSubdivideVertices = 25000;

    private bool sculptActive;
    private Tool previousTool = Tool.Move;
    private bool onlySelectedObject = false;
    private SculptMode mode = SculptMode.Crater;
    private float brushRadius = 0.65f;
    private float brushStrength = 0.15f;
    private float noiseScale = 2.5f;
    private int noiseSeed = 10;

    private int strokeUndoGroup = -1;

    [MenuItem("Tools/Mesh Crater Sculptor")]
    public static void ShowWindow()
    {
        MeshCraterSculptorWindow window = GetWindow<MeshCraterSculptorWindow>("Crater Sculptor");
        window.minSize = new Vector2(320f, 360f);
    }

    private void OnEnable()
    {
        sculptActive = false;
        SceneView.duringSceneGui -= OnSceneGUI;
        SceneView.duringSceneGui += OnSceneGUI;
        Undo.undoRedoPerformed -= OnUndoRedo;
        Undo.undoRedoPerformed += OnUndoRedo;
    }

    private void OnDisable()
    {
        SetSculptActive(false);
        SceneView.duringSceneGui -= OnSceneGUI;
        Undo.undoRedoPerformed -= OnUndoRedo;
        FinishStroke();
    }

    private void OnUndoRedo()
    {
        FinishStroke();
        SceneView.RepaintAll();
        Repaint();
    }

    private void SetSculptActive(bool active)
    {
        if (sculptActive == active) return;
        sculptActive = active;

        if (sculptActive)
        {
            if (Tools.current != Tool.None)
                previousTool = Tools.current;
            Tools.current = Tool.None;
        }
        else
        {
            FinishStroke();
            if (Tools.current == Tool.None)
                Tools.current = previousTool;
        }

        SceneView.RepaintAll();
    }

    private void OnGUI()
    {
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("3D Damage & Crater Sculptor", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Activa el pincel y haz clic o arrastra sobre cualquier cubo o modelo 3D en la Scene View.",
            MessageType.Info);

        EditorGUILayout.Space(4);

        GUI.backgroundColor = sculptActive ? new Color(0.25f, 0.85f, 0.55f) : new Color(0.85f, 0.85f, 0.85f);
        string toggleText = sculptActive ? "PINCEL ACTIVO (Clic para apagar)" : "ACTIVAR PINCEL DE CRÁTERES";
        if (GUILayout.Button(toggleText, GUILayout.Height(34)))
        {
            SetSculptActive(!sculptActive);
        }
        GUI.backgroundColor = Color.white;

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("Configuración del Pincel", EditorStyles.boldLabel);

        mode = (SculptMode)EditorGUILayout.EnumPopup("Modo de daño", mode);
        brushRadius = EditorGUILayout.Slider("Radio del pincel", brushRadius, 0.1f, 4.0f);
        brushStrength = EditorGUILayout.Slider("Fuerza de impacto", brushStrength, 0.01f, 0.8f);
        noiseScale = EditorGUILayout.Slider("Irregularidad (Perlin)", noiseScale, 0.5f, 10.0f);

        EditorGUILayout.BeginHorizontal();
        noiseSeed = EditorGUILayout.IntField("Semilla de ruido", noiseSeed);
        if (GUILayout.Button("Aleatoria", GUILayout.Width(80)))
        {
            noiseSeed = Random.Range(1, 9999);
        }
        EditorGUILayout.EndHorizontal();

        onlySelectedObject = EditorGUILayout.Toggle("Solo objeto seleccionado", onlySelectedObject);

        EditorGUILayout.Space(10);
        EditorGUILayout.LabelField("Utilidades de Malla (Objeto Seleccionado)", EditorStyles.boldLabel);

        GameObject selected = Selection.activeGameObject;
        MeshFilter selectedMf = selected ? selected.GetComponent<MeshFilter>() : null;

        GUI.enabled = selectedMf != null && selectedMf.sharedMesh != null;

        if (GUILayout.Button("Subdividir Malla (+Detalle)", GUILayout.Height(25)))
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Subdivide Mesh");

            Mesh mesh = GetOrCloneMesh(selectedMf);
            if (mesh.vertexCount < MaxSubdivideVertices)
            {
                Undo.RecordObject(mesh, "Subdivide Mesh");
                SubdivideOnce(mesh);
                SyncCollider(selectedMf, mesh);
                EditorUtility.SetDirty(mesh);
            }
            Undo.CollapseUndoOperations(group);
            SceneView.RepaintAll();
        }

        if (GUILayout.Button("Restaurar Cubo / Malla Original", GUILayout.Height(25)))
        {
            RestoreOriginalMesh(selectedMf);
            SceneView.RepaintAll();
        }

        if (GUILayout.Button("Guardar Malla Deformada como Asset (.asset)", GUILayout.Height(25)))
        {
            SaveMeshAsAsset(selectedMf);
        }

        GUI.enabled = true;

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField(
            "Atajos en Scene View:\n• Clic / Arrastrar: Esculpir\n• Shift + Rueda Mouse: Cambiar radio\n• Ctrl + Z: Deshacer",
            EditorStyles.miniLabel);
    }

    private void OnSceneGUI(SceneView sceneView)
    {
        if (!sculptActive || EditorApplication.isPlayingOrWillChangePlaymode)
            return;

        sceneView.wantsMouseMove = true;

        Event e = Event.current;
        if (e == null) return;

        if (e.type == EventType.MouseUp && e.button == 0 && strokeUndoGroup >= 0)
        {
            FinishStroke();
            e.Use();
            return;
        }

        if (e.type == EventType.ScrollWheel && e.shift)
        {
            brushRadius = Mathf.Clamp(brushRadius - e.delta.y * 0.05f, 0.1f, 4.0f);
            Repaint();
            sceneView.Repaint();
            e.Use();
            return;
        }

        if (e.alt || e.control) return;

        int controlId = GUIUtility.GetControlID(FocusType.Passive);
        if (e.type == EventType.Layout)
        {
            HandleUtility.AddDefaultControl(controlId);
        }

        if (e.type == EventType.MouseMove)
        {
            sceneView.Repaint();
        }

        Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
        if (!RaycastSceneMeshes(ray, out RaycastMeshHit hit))
            return;

        if (e.type == EventType.Repaint)
        {
            Color ringColor = mode == SculptMode.Smooth
                ? new Color(0.2f, 0.85f, 1f, 1f)
                : new Color(1f, 0.42f, 0.12f, 1f);

            Handles.color = ringColor;
            Handles.DrawWireDisc(hit.worldPoint, hit.worldNormal, brushRadius);

            Handles.color = new Color(ringColor.r, ringColor.g, ringColor.b, 0.45f);
            Handles.DrawWireDisc(hit.worldPoint, hit.worldNormal, brushRadius * 0.45f);
            Handles.DrawLine(hit.worldPoint, hit.worldPoint + hit.worldNormal * (brushRadius * 0.5f));

            GUIStyle style = new GUIStyle(EditorStyles.boldLabel);
            style.normal.textColor = ringColor;
            Handles.Label(
                hit.worldPoint + hit.worldNormal * (brushRadius * 0.6f),
                $"[{mode}] Radio: {brushRadius:F2}m | Fuerza: {brushStrength:F2}",
                style);
        }

        if (e.type == EventType.MouseDown && e.button == 0)
        {
            GUIUtility.hotControl = controlId;
            FinishStroke();
            Undo.IncrementCurrentGroup();
            strokeUndoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Sculpt Mesh Crater");

            DeformMesh(hit.meshFilter, hit.worldPoint, hit.worldNormal, brushStrength);
            sceneView.Repaint();
            e.Use();
        }
        else if (e.type == EventType.MouseDrag && e.button == 0 && strokeUndoGroup >= 0)
        {
            DeformMesh(hit.meshFilter, hit.worldPoint, hit.worldNormal, brushStrength * 0.35f);
            sceneView.Repaint();
            e.Use();
        }
    }

    private void FinishStroke()
    {
        if (GUIUtility.hotControl != 0)
            GUIUtility.hotControl = 0;

        if (strokeUndoGroup < 0) return;
        Undo.CollapseUndoOperations(strokeUndoGroup);
        strokeUndoGroup = -1;
    }

    private bool RaycastSceneMeshes(Ray ray, out RaycastMeshHit bestHit)
    {
        bestHit = default;
        float closestDist = float.MaxValue;
        bool found = false;

        MeshFilter[] candidates;
        if (onlySelectedObject)
        {
            GameObject sel = Selection.activeGameObject;
            candidates = sel ? sel.GetComponentsInChildren<MeshFilter>(false) : System.Array.Empty<MeshFilter>();
        }
        else
        {
            candidates = Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude);
        }

        foreach (MeshFilter mf in candidates)
        {
            if (!mf || !mf.sharedMesh) continue;

            Renderer rend = mf.GetComponent<Renderer>();
            if (rend && !rend.bounds.IntersectRay(ray)) continue;

            if (IntersectMeshFilter(mf, ray, closestDist, out RaycastMeshHit hit))
            {
                closestDist = hit.distance;
                bestHit = hit;
                found = true;
            }
        }

        return found;
    }

    private void DeformMesh(MeshFilter mf, Vector3 worldCenter, Vector3 worldNormal, float effectiveStrength)
    {
        Mesh mesh = GetOrCloneMesh(mf);

        while (mesh.vertexCount < MinSculptVertices && mesh.vertexCount < MaxSubdivideVertices)
        {
            SubdivideOnce(mesh);
        }

        Vector3[] vertices = mesh.vertices;
        Vector3[] nextVertices = null;
        bool modified = false;

        Transform tr = mf.transform;
        Vector3 safeNormal = worldNormal.normalized;

        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 worldPos = tr.TransformPoint(vertices[i]);
            float dist = Vector3.Distance(worldPos, worldCenter);

            if (dist > brushRadius) continue;

            if (!modified)
            {
                Undo.RecordObject(mesh, "Deform Mesh Vertices");
                nextVertices = (Vector3[])vertices.Clone();
                modified = true;
            }

            float t = 1f - Mathf.Clamp01(dist / brushRadius);
            float falloff = t * t * (3f - 2f * t);

            float n1 = Mathf.PerlinNoise(
                (worldPos.x + noiseSeed * 11.3f) * noiseScale,
                (worldPos.z + noiseSeed * 7.9f) * noiseScale);
            float n2 = Mathf.PerlinNoise(
                (worldPos.y + noiseSeed * 5.7f) * noiseScale,
                (worldPos.x - worldPos.z) * noiseScale);
            float organic = n1 * 0.65f + n2 * 0.35f;

            Vector3 offset = Vector3.zero;
            switch (mode)
            {
                case SculptMode.Crater:
                    float rim = t < 0.30f ? (t / 0.30f) * 0.25f : 0f;
                    float craterDepth = (falloff * (0.55f + organic * 0.75f) - rim) * effectiveStrength;
                    offset = -safeNormal * craterDepth;
                    break;

                case SculptMode.Dent:
                    float dentDepth = falloff * (0.45f + organic * 0.85f) * effectiveStrength;
                    offset = -safeNormal * dentDepth;
                    break;

                case SculptMode.Rubble:
                    float moundHeight = falloff * (0.40f + organic * 0.90f) * effectiveStrength;
                    offset = safeNormal * moundHeight;
                    break;

                case SculptMode.Smooth:
                    float signedHeight = Vector3.Dot(worldPos - worldCenter, safeNormal);
                    offset = -safeNormal * (signedHeight * falloff * Mathf.Clamp01(effectiveStrength * 2.5f));
                    break;
            }

            nextVertices[i] = tr.InverseTransformPoint(worldPos + offset);
        }

        if (!modified) return;

        mesh.vertices = nextVertices;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        EditorUtility.SetDirty(mesh);
        SyncCollider(mf, mesh);
        EditorSceneManager.MarkSceneDirty(mf.gameObject.scene);
    }

    private static Mesh GetOrCloneMesh(MeshFilter mf)
    {
        Mesh current = mf.sharedMesh;
        if (current && current.name.EndsWith(ClonedTag))
            return current;

        Mesh clone = Object.Instantiate(current);
        clone.name = current.name + ClonedTag;

        Undo.RecordObject(mf, "Clone Mesh for Sculpting");
        mf.sharedMesh = clone;
        EditorUtility.SetDirty(mf);
        SyncCollider(mf, clone);
        return clone;
    }

    private static void RestoreOriginalMesh(MeshFilter mf)
    {
        if (!mf || !mf.sharedMesh || !mf.sharedMesh.name.EndsWith(ClonedTag)) return;

        MeshFilter prefabSource = PrefabUtility.GetCorrespondingObjectFromSource(mf);
        Mesh originalMesh = prefabSource ? prefabSource.sharedMesh : null;

        if (!originalMesh)
        {
            string baseName = mf.sharedMesh.name.Replace(ClonedTag, "");
            PrimitiveType type = PrimitiveType.Cube;
            if (baseName.Contains("Sphere")) type = PrimitiveType.Sphere;
            else if (baseName.Contains("Plane")) type = PrimitiveType.Plane;
            else if (baseName.Contains("Cylinder")) type = PrimitiveType.Cylinder;

            GameObject temp = GameObject.CreatePrimitive(type);
            originalMesh = temp.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(temp);
        }

        Undo.RecordObject(mf, "Restore Original Mesh");
        mf.sharedMesh = originalMesh;
        EditorUtility.SetDirty(mf);
        SyncCollider(mf, originalMesh);
        EditorSceneManager.MarkSceneDirty(mf.gameObject.scene);
    }

    private static void SaveMeshAsAsset(MeshFilter mf)
    {
        if (!mf || !mf.sharedMesh) return;
        string path = EditorUtility.SaveFilePanelInProject(
            "Guardar Malla Esculpida",
            mf.gameObject.name + "_Damaged",
            "asset",
            "Elige dónde guardar la malla deformada como asset reutilizable.");

        if (string.IsNullOrEmpty(path)) return;

        Mesh assetCopy = Object.Instantiate(mf.sharedMesh);
        AssetDatabase.CreateAsset(assetCopy, path);
        AssetDatabase.SaveAssets();
        mf.sharedMesh = assetCopy;
        EditorUtility.DisplayDialog("Malla Guardada", "Malla exportada correctamente en:\n" + path, "OK");
    }

    private static void SyncCollider(MeshFilter mf, Mesh mesh)
    {
        MeshCollider mc = mf.GetComponent<MeshCollider>();
        if (!mc) return;
        Undo.RecordObject(mc, "Update MeshCollider");
        mc.sharedMesh = null;
        mc.sharedMesh = mesh;
        EditorUtility.SetDirty(mc);
    }

    private static void SubdivideOnce(Mesh mesh)
    {
        Vector3[] oldVerts = mesh.vertices;
        Vector3[] oldNormals = mesh.normals;
        Vector2[] oldUvs = mesh.uv;
        bool hasNormals = oldNormals != null && oldNormals.Length == oldVerts.Length;
        bool hasUvs = oldUvs != null && oldUvs.Length == oldVerts.Length;

        List<Vector3> verts = new List<Vector3>(oldVerts);
        List<Vector3> normals = hasNormals ? new List<Vector3>(oldNormals) : null;
        List<Vector2> uvs = hasUvs ? new List<Vector2>(oldUvs) : null;
        Dictionary<long, int> cache = new Dictionary<long, int>();

        int subMeshes = mesh.subMeshCount;
        List<int[]> newTriangles = new List<int[]>(subMeshes);

        for (int s = 0; s < subMeshes; s++)
        {
            int[] tris = mesh.GetTriangles(s);
            int[] nextTris = new int[tris.Length * 4];
            int ptr = 0;

            for (int t = 0; t < tris.Length; t += 3)
            {
                int i0 = tris[t];
                int i1 = tris[t + 1];
                int i2 = tris[t + 2];

                int m01 = GetMidpoint(i0, i1, verts, normals, uvs, cache);
                int m12 = GetMidpoint(i1, i2, verts, normals, uvs, cache);
                int m20 = GetMidpoint(i2, i0, verts, normals, uvs, cache);

                nextTris[ptr++] = i0; nextTris[ptr++] = m01; nextTris[ptr++] = m20;
                nextTris[ptr++] = i1; nextTris[ptr++] = m12; nextTris[ptr++] = m01;
                nextTris[ptr++] = i2; nextTris[ptr++] = m20; nextTris[ptr++] = m12;
                nextTris[ptr++] = m01; nextTris[ptr++] = m12; nextTris[ptr++] = m20;
            }
            newTriangles.Add(nextTris);
        }

        mesh.Clear();
        mesh.SetVertices(verts);
        if (hasNormals) mesh.SetNormals(normals);
        if (hasUvs) mesh.SetUVs(0, uvs);
        mesh.subMeshCount = subMeshes;
        for (int s = 0; s < subMeshes; s++)
            mesh.SetTriangles(newTriangles[s], s);

        mesh.RecalculateBounds();
    }

    private static int GetMidpoint(
        int a, int b,
        List<Vector3> verts,
        List<Vector3> normals,
        List<Vector2> uvs,
        Dictionary<long, int> cache)
    {
        long min = a < b ? a : b;
        long max = a < b ? b : a;
        long key = (min << 32) | (uint)max;

        if (cache.TryGetValue(key, out int idx))
            return idx;

        int newIdx = verts.Count;
        verts.Add((verts[a] + verts[b]) * 0.5f);
        if (normals != null) normals.Add((normals[a] + normals[b]).normalized);
        if (uvs != null) uvs.Add((uvs[a] + uvs[b]) * 0.5f);

        cache[key] = newIdx;
        return newIdx;
    }

    private static bool IntersectMeshFilter(MeshFilter mf, Ray worldRay, float maxDist, out RaycastMeshHit hit)
    {
        hit = default;
        Mesh mesh = mf.sharedMesh;
        Vector3[] verts = mesh.vertices;
        int[] tris = mesh.triangles;
        if (verts == null || tris == null || tris.Length < 3) return false;

        Transform tr = mf.transform;
        Vector3 localOrigin = tr.InverseTransformPoint(worldRay.origin);
        Vector3 localEnd = tr.InverseTransformPoint(worldRay.origin + worldRay.direction);
        Vector3 localDir = localEnd - localOrigin;

        bool anyHit = false;
        float bestT = maxDist;
        Vector3 bestLocalNormal = Vector3.up;

        for (int i = 0; i < tris.Length; i += 3)
        {
            if (RayTriangle(localOrigin, localDir, verts[tris[i]], verts[tris[i + 1]], verts[tris[i + 2]],
                out float t, out Vector3 n))
            {
                if (t > 0.0001f && t < bestT)
                {
                    bestT = t;
                    bestLocalNormal = n;
                    anyHit = true;
                }
            }
        }

        if (!anyHit) return false;

        hit.meshFilter = mf;
        hit.distance = bestT;
        hit.worldPoint = worldRay.GetPoint(bestT);

        // Normalizar en espacio local y aplicar escala inversa para conservar la perpendicular en muros delgados
        Vector3 unitLocalNormal = bestLocalNormal.normalized;
        Vector3 scale = tr.lossyScale;
        Vector3 invScaledNormal = new Vector3(
            Mathf.Abs(scale.x) > 1e-5f ? unitLocalNormal.x / scale.x : unitLocalNormal.x,
            Mathf.Abs(scale.y) > 1e-5f ? unitLocalNormal.y / scale.y : unitLocalNormal.y,
            Mathf.Abs(scale.z) > 1e-5f ? unitLocalNormal.z / scale.z : unitLocalNormal.z
        );

        Vector3 worldNormal = tr.TransformDirection(invScaledNormal);
        hit.worldNormal = worldNormal.sqrMagnitude > 1e-8f ? worldNormal.normalized : Vector3.up;
        return true;
    }

    private static bool RayTriangle(
        Vector3 origin, Vector3 dir,
        Vector3 v0, Vector3 v1, Vector3 v2,
        out float t, out Vector3 normal)
    {
        t = 0f;
        normal = Vector3.up;
        const float eps = 1e-6f;

        Vector3 e1 = v1 - v0;
        Vector3 e2 = v2 - v0;
        Vector3 h = Vector3.Cross(dir, e2);
        float a = Vector3.Dot(e1, h);

        // Ignorar caras traseras (backface culling) para no detectar la cara opuesta de un muro delgado
        if (a <= eps) return false;

        float f = 1f / a;
        Vector3 s = origin - v0;
        float u = f * Vector3.Dot(s, h);
        if (u < 0f || u > 1f) return false;

        Vector3 q = Vector3.Cross(s, e1);
        float v = f * Vector3.Dot(dir, q);
        if (v < 0f || u + v > 1f) return false;

        t = f * Vector3.Dot(e2, q);
        if (t <= eps) return false;

        normal = Vector3.Cross(e1, e2);
        return true;
    }
}
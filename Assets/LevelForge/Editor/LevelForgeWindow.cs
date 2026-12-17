using System.Collections.Generic;
using UnityEngine.UIElements;
using UnityEditor.UIElements;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LevelForgeDemo
{
    /// <summary>
    /// LevelForge: modular rooms, themes, collider policies, and blueprint recovery.
    /// Editor-only code: must be placed in an Editor folder.
    /// </summary>
    public sealed class LevelForgeWindow : EditorWindow
    {
        private enum Brush { Floor, Wall, Door, Prop, Erase }
        private enum EraseFilter { PropsOnly, StructuresOnly, FloorsOnly, Everything }
        private enum EraseMode { SmartPiece, CellZone }
        private enum PaintRotation { Deg0, Deg90, Deg180, Deg270 }
        private enum PaintAnchor { Center, EdgeFront, EdgeBack, EdgeLeft, EdgeRight }
        private enum RoomPreset { Custom, Small5x5, Standard7x6, Arena10x8, Corridor4x12 }
        private enum ScaleFactor { Half, One, Two, Four, Five }

        [SerializeField] private LevelForgeRoom currentRoom;
        [SerializeField] private int roomWidth = 7;
        [SerializeField] private int roomDepth = 6;
        [SerializeField] private float cellSize = 2f;
        [SerializeField] private float wallHeight = 2.5f;
        [SerializeField] private ScaleFactor cellMultiplier = ScaleFactor.One;
        [SerializeField] private LevelForgeFloorMode floorMode = LevelForgeFloorMode.ModularTiles;
        [SerializeField] private LevelForgeColliderPolicy colliderPolicy = LevelForgeColliderPolicy.All;
        [SerializeField] private LevelForgeExcludedColliderMode excludedColliderMode = LevelForgeExcludedColliderMode.DisableComponents;
        [SerializeField] private bool makeEntrance = true;
        [SerializeField] private bool useRealDoorway = true;
        [SerializeField] private RoomPreset preset = RoomPreset.Standard7x6;
        [SerializeField] private LevelForgeEntranceSide entranceSide = LevelForgeEntranceSide.Front;
        [SerializeField] private int entranceIndex = -1; // -1 = center
        [SerializeField] private LevelForgeThemePreset selectedTheme = LevelForgeThemePreset.Classic;
        [SerializeField] private Color themeFloor = new Color(0.28f, 0.46f, 0.49f);
        [SerializeField] private Color themeWall = new Color(0.52f, 0.56f, 0.65f);
        [SerializeField] private Color themeDoor = new Color(0.86f, 0.53f, 0.20f);
        [SerializeField] private Color themeProp = new Color(0.29f, 0.76f, 0.62f);
        [SerializeField] private bool stylePrefabInstances = true;

        [SerializeField] private GameObject floorPrefab;
        [SerializeField] private GameObject wallPrefab;
        [SerializeField] private GameObject doorPrefab;
        [SerializeField] private GameObject propPrefab;

        [SerializeField] private bool paintMode;
        [SerializeField] private Brush brush = Brush.Prop;
        [SerializeField] private EraseFilter eraseFilter = EraseFilter.PropsOnly;
        // Keep the legacy field to migrate an already-open Alpha 3 editor window.
        [SerializeField] private bool rotateBrush90;
        [SerializeField] private PaintRotation paintRotation;
        [SerializeField] private bool paint3D;
        [SerializeField] private int paintLayer;
        [SerializeField] private PaintRotation paintRotationX, paintRotationZ;
        [SerializeField] private float paintHeightOffset;
        private VisualElement paint3DPanel;
        private Label paintLayerInfo;
        private VisualElement paintTiltPanel;
        private int ActivePaintLayer => paint3D ? Mathf.Clamp(paintLayer, 0, LevelForgeGenerationLimits.MaxPaintLayer) : 0;
        private float LayerHeight => currentRoom ? ActivePaintLayer * currentRoom.wallHeight : 0f;
        private float PaintHeight => LayerHeight + (paint3D && currentRoom ? Mathf.Clamp01(paintHeightOffset) * currentRoom.wallHeight : 0f);
        private Quaternion BrushRotation(float yaw) => Quaternion.Euler(paint3D ? 90f * (int)paintRotationX : 0f,
            yaw, paint3D ? 90f * (int)paintRotationZ : 0f);
        [SerializeField] private PaintAnchor paintAnchor;
        [SerializeField] private EraseMode eraseMode = EraseMode.SmartPiece;
        private LevelForgePiece hoveredErasePiece;
        private VisualElement paintLibraryPanel;
        private Label paintLibrarySelection;
        private PopupField<PaintRotation> paintRotationField;
        [SerializeField] private bool showPaintPreview = true;
        [SerializeField] private bool showPaintGhost = true;
        // Optional prefab for PAINT only; BUILD category assignments remain untouched.
        [SerializeField] private bool useSpecificPaintPrefab;
        [SerializeField] private GameObject specificPaintPrefab;
        [SerializeField] private bool followHierarchySelection = true;
        [SerializeField] private int selectedPage = 0;

        private readonly HashSet<Vector2Int> cellsThisStroke = new HashSet<Vector2Int>();
        private string status = "Listo. Genera o selecciona una habitación de LevelForge.";

        [MenuItem("Tools/LevelForge/Open Builder")]
        public static void Open()
        {
            LevelForgeWindow window = GetWindow<LevelForgeWindow>("LevelForge");
            window.minSize = new Vector2(460f, 570f);
            window.Show();
        }

        private void OnEnable()
        {
            // Do not resume an old brush after a script reload or a reopened EditorWindow.
            paintMode = false;
            if (rotateBrush90) { paintRotation = PaintRotation.Deg90; rotateBrush90 = false; }
            SceneView.duringSceneGui -= OnSceneGUI;
            SceneView.duringSceneGui += OnSceneGUI;
            Undo.undoRedoPerformed -= OnUndoRedo;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            Undo.undoRedoPerformed -= OnUndoRedo;
            cellsThisStroke.Clear();
            FinishBrushStroke();
            EditorApplication.delayCall -= FlushRoomRefresh;
            roomRefreshScheduled = false;
        }

        // These EditorWindow callbacks are invoked by the Unity Editor.
        private void OnSelectionChange()
        {
            if (followHierarchySelection)
            {
                GameObject selected = Selection.activeGameObject;
                LevelForgeRoom found = selected ? selected.GetComponentInParent<LevelForgeRoom>() : null;
                if (found && found != currentRoom)
                    SetActiveRoom(found, false, "La habitación activa sigue la selección de Hierarchy.");
            }
            ScheduleRoomRefresh();
        }

        private bool roomRefreshScheduled;

        private void OnHierarchyChange()
        {
            // Building a room creates many objects; update the list once, not per piece.
            ScheduleRoomRefresh();
        }

        private void ScheduleRoomRefresh()
        {
            if (roomRefreshScheduled) return;
            roomRefreshScheduled = true;
            EditorApplication.delayCall += FlushRoomRefresh;
        }

        private void FlushRoomRefresh()
        {
            roomRefreshScheduled = false;
            if (!this || rootVisualElement.panel == null) return;
            RefreshRoomList();
            InvalidateColliderAudit();
            // A deleted room is represented by Unity's null-object convention.
            if (!currentRoom)
            {
                RefreshRoomPanel();
                RefreshPaintingButton();
            }
        }

        private void OnUndoRedo()
        {
            hoveredErasePiece = null;
            FinishBrushStroke();
            RefreshRoomPanel();
            RefreshRoomList();
            UpdateStatus("Deshacer / Rehacer aplicado. Escena y contadores actualizados.");
            Repaint();
            SceneView.RepaintAll();
        }

        // UI Toolkit view. Room generation and scene painting live in separate methods below.
        private Label statusLabel;
        private Label statsLabel;
        private Label validationLabel;
        private Label titleStatusLabel;
        private PopupField<RoomPreset> presetField;
        private SliderInt widthField;
        private SliderInt depthField;
        private Slider cellSizeField;
        private PopupField<ScaleFactor> multiplierField;
        private Slider wallHeightField;
        private Label buildEstimateLabel;
        private Label colliderAuditLabel;
        private ObjectField activeRoomField;
        private VisualElement eraserPanel;
        private VisualElement paintAnchorPanel;
        private VisualElement rotatePanel;
        private VisualElement specificPaintPrefabPanel;
        private Toggle specificPaintPrefabToggle;
        private ObjectField specificPaintPrefabField;
        private VisualElement validationPanel;
        private Button paintToggleButton;
        private readonly VisualElement[] pages = new VisualElement[4];
        private readonly Button[] tabButtons = new Button[4];
        private VisualElement roomListPanel;
        private TextField roomSearchField;
        private Label roomCountLabel;
        private TextField renameField;
        private PopupField<LevelForgeThemePreset> themeField;
        private ColorField[] themeColorFields;
        private Label themeInfoLabel;
        private Label prefabFitInfoLabel;
        private Label paintPrefabFitInfoLabel;
        private DropdownField savedPaletteField;
        private TextField paletteNameField;
        private const string EmptyPaletteOption = "(No saved palettes)";
        private readonly List<string> lastValidation = new List<string>();

        public void CreateGUI()
        {
            // Older saved windows could claim a preset after manual edits to cell size / wall height.
            // Preserve those custom values instead of silently overwriting them on reload.
            if (preset != RoomPreset.Custom && !PresetMatchesCurrent()) preset = RoomPreset.Custom;
            VisualElement root = rootVisualElement;
            root.Clear();
            root.AddToClassList("lf-root");
            StyleSheet theme = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Assets/LevelForge/Editor/LevelForgeTheme.uss");
            if (theme != null && !root.styleSheets.Contains(theme)) root.styleSheets.Add(theme);

            // Fixed header and tab navigation; only the work area scrolls.
            VisualElement header = new VisualElement();
            header.AddToClassList("lf-header");
            Label brand = new Label("LEVELFORGE");
            brand.AddToClassList("lf-brand");
            header.Add(brand);
            Label tagline = new Label("CONSTRUCTOR MODULAR DE NIVELES / " + LevelForgeUi.Version + " · QA");
            tagline.AddToClassList("lf-subtitle");
            header.Add(tagline);
            titleStatusLabel = new Label("EDITOR LISTO");
            titleStatusLabel.AddToClassList("lf-header-status");
            header.Add(titleStatusLabel);
            root.Add(header);

            VisualElement tabRow = new VisualElement();
            tabRow.AddToClassList("lf-tabs");
            string[] names = { "CONSTRUIR", "PINTAR", "SALAS", "DATOS" };
            for (int i = 0; i < names.Length; i++)
            {
                int page = i;
                Button button = new Button(() => SelectPage(page)) { text = names[i] };
                button.AddToClassList("lf-tab");
                tabButtons[i] = button;
                tabRow.Add(button);
            }
            root.Add(tabRow);

            ScrollView scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("lf-scroll");
            root.Add(scroll);

            for (int i = 0; i < pages.Length; i++)
            {
                pages[i] = new VisualElement();
                pages[i].AddToClassList("lf-page");
                scroll.Add(pages[i]);
            }

            pages[0].Add(MakeIntro("CONSTRUIR", "Genera habitaciones y asigna los prefabs de sus piezas."));
            Foldout generator = CreateSection(pages[0], "01   GENERADOR DE HABITACIONES", true);
            presetField = LevelForgeUi.Field("Configuración", preset);
            presetField.RegisterValueChangedCallback(e =>
            {
                preset = (RoomPreset)e.newValue;
                ApplyPreset(preset);
                SyncPresetSliders();
            });
            generator.Add(presetField);

            widthField = new SliderInt("Ancho (celdas)", 3, LevelForgeGenerationLimits.MaxDimension) { value = roomWidth, showInputField = true };
            depthField = new SliderInt("Profundidad (celdas)", 3, LevelForgeGenerationLimits.MaxDimension) { value = roomDepth, showInputField = true };
            widthField.RegisterValueChangedCallback(e => { roomWidth = e.newValue; SetCustomPreset(); UpdateBuildEstimate(); });
            depthField.RegisterValueChangedCallback(e => { roomDepth = e.newValue; SetCustomPreset(); UpdateBuildEstimate(); });
            generator.Add(widthField);
            generator.Add(depthField);
            cellSizeField = MakeSlider("Celda base (unidades Unity)", 0.5f, 50f, cellSize, v =>
            {
                cellSize = v;
                SetCustomPreset();
                UpdateBuildEstimate();
            });
            wallHeightField = MakeSlider("Altura de pared", 1f, 50f, wallHeight, v =>
            {
                wallHeight = v;
                SetCustomPreset();
                InvalidatePrefabFits();
            });
            generator.Add(cellSizeField);
            multiplierField = LevelForgeUi.Field("Multiplicador de celda", cellMultiplier);
            multiplierField.RegisterValueChangedCallback(e =>
            {
                cellMultiplier = (ScaleFactor)e.newValue;
                SetCustomPreset();
                UpdateBuildEstimate();
            });
            generator.Add(multiplierField);
            generator.Add(MakeButton("LEER CUADRÍCULA DE UNITY (X/Z)", UseEditorGridSize, "lf-secondary"));
            generator.Add(MakeHint("Lee la cuadrícula de Unity sin cambiar sus preferencias. " +
                "Solo admite celdas cuadradas X/Z. " +
                "Las unidades no equivalen necesariamente a metros."));
            generator.Add(wallHeightField);
            PopupField<LevelForgeFloorMode> floorModeField = LevelForgeUi.Field("Tipo de piso", floorMode);
            floorModeField.RegisterValueChangedCallback(e =>
            {
                floorMode = (LevelForgeFloorMode)e.newValue;
                UpdateBuildEstimate();
            });
            generator.Add(floorModeField);
            generator.Add(MakeHint("Piso modular: una pieza por celda; admite pintura y prefabs.\n" +
                "Losa unificada: una sola pieza nativa; no permite pintar ni borrar celdas. " +
                "Deja vacío el prefab de piso para usar la losa."));
            PopupField<LevelForgeColliderPolicy> colliderModeField = LevelForgeUi.Field("Colisiones físicas", colliderPolicy);
            colliderModeField.RegisterValueChangedCallback(e =>
            {
                colliderPolicy = (LevelForgeColliderPolicy)e.newValue;
                UpdateBuildEstimate();
            });
            generator.Add(colliderModeField);
            generator.Add(MakeHint("Elige las categorías con colisión física. " +
                "Las demás se excluyen según la opción siguiente."));
            PopupField<LevelForgeExcludedColliderMode> excludedModeField = LevelForgeUi.Field("Colliders excluidos", excludedColliderMode);
            excludedModeField.RegisterValueChangedCallback(e =>
            {
                excludedColliderMode = (LevelForgeExcludedColliderMode)e.newValue;
                UpdateBuildEstimate();
            });
            generator.Add(excludedModeField);
            generator.Add(MakeHint("Desactivar: conserva el vínculo con el prefab.\n" +
                "Eliminar: desvincula la copia y elimina sus colliders excluidos. " +
                "El asset original queda intacto. " +
                "Las primitivas eliminan siempre los colliders excluidos."));
            colliderAuditLabel = MakeHint("Selecciona una habitación y ejecuta la auditoría.");
            generator.Add(MakeButton("AUDITAR COLLIDERS DE LA SALA", CheckCollidersOnActiveRoom, "lf-secondary"));
            colliderAuditLabel.AddToClassList("lf-diagnostic");
            generator.Add(colliderAuditLabel);
            buildEstimateLabel = MakeHint("");
            buildEstimateLabel.AddToClassList("lf-diagnostic");
            generator.Add(buildEstimateLabel);
            UpdateBuildEstimate();
            generator.Add(MakeToggle("Activar entrada", makeEntrance, v => { makeEntrance = v; UpdateBuildEstimate(); }));
            generator.Add(MakeToggle("Marco abierto (transitable)", useRealDoorway, v => { useRealDoorway = v; UpdateBuildEstimate(); }));
            PopupField<LevelForgeEntranceSide> sideField = LevelForgeUi.Field("Lado de entrada", entranceSide);
            sideField.RegisterValueChangedCallback(e => entranceSide = (LevelForgeEntranceSide)e.newValue);
            generator.Add(sideField);
            IntegerField indexField = new IntegerField("Índice de puerta (-1 = centro)") { value = entranceIndex };
            indexField.tooltip = "Índice desde 0. -1 selecciona la celda central.";
            indexField.RegisterValueChangedCallback(e => entranceIndex = e.newValue);
            generator.Add(indexField);
            generator.Add(MakeHint("Frente/Fondo: índice en X. Izquierda/Derecha: en Z. -1 centra la puerta."));
            generator.Add(MakeButton("GENERAR NUEVA HABITACIÓN", GenerateRoom, "lf-primary"));
            generator.Add(MakeHint("Crea una habitación independiente sin reemplazar las existentes."));

            Foldout palette = CreateSection(pages[0], "02   BIBLIOTECA VISUAL DE PREFABS", true);
            LevelForgePrefabGallery gallery = null;
            ObjectField floorSlot = MakePrefabField("Prefab de piso", floorPrefab, v =>
            { floorPrefab = v; if (gallery != null) gallery.RefreshAssignments(); UpdateBuildEstimate(); });
            ObjectField wallSlot = MakePrefabField("Prefab de pared", wallPrefab, v =>
            { wallPrefab = v; if (gallery != null) gallery.RefreshAssignments(); UpdateBuildEstimate(); });
            ObjectField doorSlot = MakePrefabField("Prefab de puerta", doorPrefab, v =>
            { doorPrefab = v; if (gallery != null) gallery.RefreshAssignments(); UpdateBuildEstimate(); });
            ObjectField propSlot = MakePrefabField("Prefab de objeto", propPrefab, v =>
            { propPrefab = v; if (gallery != null) gallery.RefreshAssignments(); InvalidatePrefabFits(); });
            palette.Add(floorSlot);
            palette.Add(wallSlot);
            palette.Add(doorSlot);
            palette.Add(propSlot);
            palette.Add(MakeHint("Campos vacíos: primitivas nativas. Las muestras se ajustan a la celda y altura. " +
                "Los prefabs externos conservan escala y pivote. " +
                "Las asignaciones afectan a nuevas habitaciones y pinceladas."));
            palette.Add(MakeButton("COMPROBAR DIMENSIONES", CheckBuildPrefabFit, "lf-secondary"));
            prefabFitInfoLabel = MakeHint("Diagnóstico de solo lectura: compara dimensiones con la configuración de construcción. " +
                "No modifica la escena.");
            prefabFitInfoLabel.AddToClassList("lf-diagnostic");
            palette.Add(prefabFitInfoLabel);
            gallery = new LevelForgePrefabGallery(GetPrefab, (type, prefab) =>
            {
                switch (type)
                {
                    case LevelForgePieceType.Floor: floorPrefab = prefab; floorSlot.SetValueWithoutNotify(prefab); break;
                    case LevelForgePieceType.Wall: wallPrefab = prefab; wallSlot.SetValueWithoutNotify(prefab); break;
                    case LevelForgePieceType.Door: doorPrefab = prefab; doorSlot.SetValueWithoutNotify(prefab); break;
                    case LevelForgePieceType.Prop: propPrefab = prefab; propSlot.SetValueWithoutNotify(prefab); break;
                }
                UpdateStatus($"Prefab {prefab.name} asignado a {LevelForgeUi.Name(type)}. Genera o pinta para aplicarlo.");
                UpdateBuildEstimate();
            });
            palette.Add(gallery);

            Foldout appearance = CreateSection(pages[0], "03   TEMAS Y COLORES", false);
            appearance.Add(MakeHint("Aplica colores a la habitación activa sin modificar los prefabs originales."));
            themeField = LevelForgeUi.Field("Estilo predefinido", selectedTheme);
            themeField.RegisterValueChangedCallback(e =>
            {
                selectedTheme = (LevelForgeThemePreset)e.newValue;
                if (selectedTheme != LevelForgeThemePreset.Custom) UsePresetColors(selectedTheme);
            });
            appearance.Add(themeField);
            themeColorFields = new ColorField[4];
            string[] colorNames = { "Color de piso", "Color de pared", "Color de puerta", "Color de objeto" };
            Color[] startColors = { themeFloor, themeWall, themeDoor, themeProp };
            for (int i = 0; i < colorNames.Length; i++)
            {
                int idx = i;
                ColorField field = new ColorField(colorNames[i]) { value = startColors[i] };
                field.showAlpha = false;
                field.RegisterValueChangedCallback(e =>
                {
                    SetThemeColor(idx, e.newValue);
                    selectedTheme = LevelForgeThemePreset.Custom;
                    if (themeField != null) themeField.SetValueWithoutNotify(selectedTheme);
                });
                themeColorFields[i] = field;
                appearance.Add(field);
            }
            appearance.Add(MakeToggle("Colorear instancias de prefabs", stylePrefabInstances, v => stylePrefabInstances = v));
            appearance.Add(MakeHint("El color se aplica a la instancia. Un renderizador con varios materiales recibe un solo color."));
            appearance.Add(MakeButton("APLICAR COLORES A LA SALA", ApplyRoomTheme, "lf-primary"));
            appearance.Add(MakeButton("RESTAURAR MATERIALES", RestoreOriginalMaterials, "lf-secondary"));
            themeInfoLabel = MakeHint("Selecciona una habitación. Los colores admiten Deshacer y exportación JSON.");
            appearance.Add(themeInfoLabel);

            // Named palettes are project assets. Saving a palette does NOT repaint a room.
            Foldout savedPalettes = CreateSection(appearance, "PALETAS GUARDADAS", false);
            savedPalettes.Add(MakeHint("Guarda cuatro colores para reutilizarlos. " +
                "No cambian la escena hasta aplicar los colores."));
            paletteNameField = new TextField("Nombre de paleta") { value = "Mi paleta" };
            savedPalettes.Add(paletteNameField);
            savedPaletteField = new DropdownField("Paletas guardadas", new List<string> { EmptyPaletteOption }, 0);
            savedPaletteField.formatSelectedValueCallback = value => value == EmptyPaletteOption ? "(Sin paletas guardadas)" : value;
            savedPaletteField.formatListItemCallback = value => value == EmptyPaletteOption ? "(Sin paletas guardadas)" : value;
            savedPaletteField.RegisterValueChangedCallback(e =>
            {
                if (e.newValue != EmptyPaletteOption && paletteNameField != null)
                    paletteNameField.SetValueWithoutNotify(e.newValue);
            });
            savedPalettes.Add(savedPaletteField);
            VisualElement paletteButtons = MakeRow();
            paletteButtons.Add(MakeButton("GUARDAR PALETA", SaveCurrentPalette, "lf-primary"));
            paletteButtons.Add(MakeButton("CARGAR PALETA", LoadSelectedPalette, "lf-secondary"));
            savedPalettes.Add(paletteButtons);
            savedPalettes.Add(MakeButton("ELIMINAR PALETA...", DeleteSelectedPalette, "lf-secondary"));
            savedPalettes.Add(MakeHint("Las paletas se guardan como un asset del Editor. " +
                "No cambia el formato JSON de habitaciones."));
            RefreshSavedPaletteChoices();

            pages[1].Add(MakeIntro("PINTAR", "Edita la cuadrícula de la habitación activa en Scene View."));
            Foldout painting = CreateSection(pages[1], "04   PINTURA EN ESCENA", true);
            paintToggleButton = MakeButton("", TogglePainting, "lf-secondary");
            painting.Add(paintToggleButton);
            paint3DPanel = new VisualElement();
            painting.Add(MakeToggle("Construcción 3D (experimental)", paint3D, v =>
            {
                FinishBrushStroke(); paint3D = v; hoveredErasePiece = null;
                RefreshBrushControls(); RefreshLayerInfo(); SceneView.RepaintAll();
            }));
            painting.Add(paint3DPanel);
            var layerField = new SliderInt("Capa Y", 0, LevelForgeGenerationLimits.MaxPaintLayer) { value = ActivePaintLayer, showInputField = true };
            layerField.SetValueWithoutNotify(Mathf.Clamp(paintLayer, 0, LevelForgeGenerationLimits.MaxPaintLayer));
            layerField.RegisterValueChangedCallback(e =>
            { FinishBrushStroke(); paintLayer = e.newValue; hoveredErasePiece = null; RefreshLayerInfo(); SceneView.RepaintAll(); });
            paint3DPanel.Add(layerField);
            paintLayerInfo = MakeHint("");
            paint3DPanel.Add(paintLayerInfo);
            paint3DPanel.Add(MakeSlider("Ajuste vertical (fracción de planta)", 0f, 0.95f, paintHeightOffset, v =>
            { FinishBrushStroke(); paintHeightOffset = v; RefreshLayerInfo(); SceneView.RepaintAll(); }));
            paint3DPanel.Add(MakeHint("Cada capa sube una altura de pared. El pincel de zona actúa solo en la capa activa; el inteligente elige una pieza visible. Gira sobre el pivote original. Para techos usa Piso en capa 1."));
            RefreshLayerInfo();
            PopupField<Brush> brushField = LevelForgeUi.Field("Pincel", brush);
            brushField.RegisterValueChangedCallback(e =>
            {
                Brush nextBrush = (Brush)e.newValue;
                if (brush != nextBrush)
                {
                    // An override intended for floors must not silently carry into walls/doors/props.
                    FinishBrushStroke();
                    brush = nextBrush;
                    useSpecificPaintPrefab = false;
                    specificPaintPrefab = null;
                    if (specificPaintPrefabToggle != null)
                        specificPaintPrefabToggle.SetValueWithoutNotify(false);
                    if (specificPaintPrefabField != null)
                        specificPaintPrefabField.SetValueWithoutNotify(null);
                }
                RefreshBrushControls();
            });
            painting.Add(brushField);
            eraserPanel = new VisualElement();
            PopupField<EraseFilter> eraseField = LevelForgeUi.Field("Categoría de borrado", eraseFilter);
            eraseField.RegisterValueChangedCallback(e =>
            {
                FinishBrushStroke();
                eraseFilter = e.newValue;
                hoveredErasePiece = null;
                SceneView.RepaintAll();
            });
            PopupField<EraseMode> eraseModeField = LevelForgeUi.Field("Modo de borrado", eraseMode);
            eraseModeField.RegisterValueChangedCallback(e =>
            {
                FinishBrushStroke();
                eraseMode = e.newValue;
                hoveredErasePiece = null;
                SceneView.RepaintAll();
            });
            eraserPanel.Add(eraseModeField);
            eraserPanel.Add(eraseField);
            eraserPanel.Add(MakeHint("Inteligente: clic sobre una pieza visible. Por zona: clic/arrastre sobre celdas. El filtro se aplica a ambos modos. En 3D, zona solo capa activa; inteligente cualquier capa visible. En 2.5D solo capa 0. La losa unificada se conserva."));
            painting.Add(eraserPanel);
            rotatePanel = new VisualElement();
            paintRotationField = LevelForgeUi.Field("Rotación Y", paintRotation);
            paintRotationField.RegisterValueChangedCallback(e => SetPaintRotation(e.newValue));
            rotatePanel.Add(paintRotationField);
            VisualElement rotateButtons = new VisualElement();
            rotateButtons.AddToClassList("lf-row");
            rotateButtons.Add(MakeButton("−90°", () => TurnPaint(-1), "lf-secondary"));
            rotateButtons.Add(MakeButton("+90°", () => TurnPaint(1), "lf-secondary"));
            rotateButtons.Add(MakeButton("0°", () => SetPaintRotation(PaintRotation.Deg0), "lf-secondary"));
            rotatePanel.Add(rotateButtons);
            paintTiltPanel = new VisualElement();
            var rxField = LevelForgeUi.Field("Rotación X", paintRotationX);
            var rzField = LevelForgeUi.Field("Rotación Z", paintRotationZ);
            rxField.RegisterValueChangedCallback(e => { FinishBrushStroke(); paintRotationX = e.newValue; SceneView.RepaintAll(); });
            rzField.RegisterValueChangedCallback(e => { FinishBrushStroke(); paintRotationZ = e.newValue; SceneView.RepaintAll(); });
            paintTiltPanel.Add(rxField); paintTiltPanel.Add(rzField);
            paintTiltPanel.Add(MakeButton("RESTABLECER X / Z", () =>
            {
                FinishBrushStroke(); paintRotationX = paintRotationZ = PaintRotation.Deg0;
                rxField.SetValueWithoutNotify(paintRotationX); rzField.SetValueWithoutNotify(paintRotationZ); SceneView.RepaintAll();
            }, "lf-secondary"));
            rotatePanel.Add(paintTiltPanel);
            painting.Add(rotatePanel);
            paintAnchorPanel = new VisualElement();
            PopupField<PaintAnchor> anchorField = LevelForgeUi.Field("Anclaje estructural", paintAnchor);
            anchorField.RegisterValueChangedCallback(e =>
            {
                FinishBrushStroke(); paintAnchor = e.newValue; SceneView.RepaintAll();
            });
            paintAnchorPanel.Add(anchorField);
            paintAnchorPanel.Add(MakeHint("Bordes: 0° alinea la pared con el borde; las otras rotaciones son relativas. Las uniones L/T/X se recomiendan en Centro. No se comprueban todas las intersecciones geométricas."));
            painting.Add(paintAnchorPanel);
            paintLibraryPanel = new VisualElement();
            painting.Add(paintLibraryPanel);
            specificPaintPrefabPanel = new VisualElement();
            specificPaintPrefabToggle = MakeToggle("Usar prefab específico", useSpecificPaintPrefab, v =>
            {
                FinishBrushStroke();
                useSpecificPaintPrefab = v;
                RefreshBrushControls();
                if (v && !specificPaintPrefab)
                    UpdateStatus("Selecciona un prefab antes de pintar. No se modificará ninguna celda.");
            });
            specificPaintPrefabPanel.Add(specificPaintPrefabToggle);
            specificPaintPrefabField = MakePrefabField("Prefab del pincel", specificPaintPrefab, v =>
            {
                FinishBrushStroke();
                specificPaintPrefab = v;
                InvalidatePaintFit();
                RefreshPaintLibrarySelection();
                SceneView.RepaintAll();
                if (useSpecificPaintPrefab && v && !PrefabUtility.IsPartOfPrefabAsset(v))
                    UpdateStatus("El pincel requiere un prefab del panel Project.");
            });
            specificPaintPrefabPanel.Add(specificPaintPrefabField);
            specificPaintPrefabPanel.Add(MakeHint("Prefab opcional para este pincel; no cambia las asignaciones de CONSTRUIR. " +
                "Los externos conservan escala y pivote; las muestras se adaptan a la cuadrícula. " +
                "Al cambiar de pincel se borra la selección específica."));
            specificPaintPrefabPanel.Add(MakeButton("COMPROBAR DIMENSIONES DEL PINCEL", CheckPaintPrefabFit, "lf-secondary"));
            paintPrefabFitInfoLabel = MakeHint("Comprueba el prefab respecto a la habitación activa sin modificarla.");
            paintPrefabFitInfoLabel.AddToClassList("lf-diagnostic");
            specificPaintPrefabPanel.Add(paintPrefabFitInfoLabel);
            painting.Add(specificPaintPrefabPanel);
            painting.Add(MakeToggle("Mostrar vista previa de celda", showPaintPreview, v => { showPaintPreview = v; SceneView.RepaintAll(); }));
            painting.Add(MakeToggle("Previsualizar prefab (transparente)", showPaintGhost, v => { showPaintGhost = v; SceneView.RepaintAll(); }));
            painting.Add(MakeHint("Clic / arrastre: pintar o borrar zona | R: girar +90° | Alt + arrastre: orbitar | Ctrl/Shift + clic: seleccionar"));
            painting.Add(MakeHint("Al salir de PINTAR, el pincel se desactiva."));
            painting.Add(MakeHint("Losa unificada: planta baja admite paredes, puertas y objetos. En 3D, pisos superiores permitidos. " +
                "La edición de piso en capa 0 está bloqueada; Todo conserva la losa. " +
                "Usa piso modular para editar celdas o crear huecos."));
            RefreshBrushControls();

            pages[2].Add(MakeIntro("SALAS", "Selecciona, inspecciona y administra habitaciones de las escenas abiertas."));
            Foldout active = CreateSection(pages[2], "05   HABITACIÓN ACTIVA", true);
            activeRoomField = new ObjectField("Habitación en edición")
                { objectType = typeof(LevelForgeRoom), allowSceneObjects = true, value = currentRoom };
            activeRoomField.RegisterValueChangedCallback(e =>
                SetActiveRoom(e.newValue as LevelForgeRoom, false, "Habitación activa cambiada."));
            active.Add(activeRoomField);
            renameField = new TextField("Nombre de habitación") { value = currentRoom ? currentRoom.name : "" };
            active.Add(renameField);
            active.Add(MakeButton("RENOMBRAR HABITACIÓN", RenameRoom, "lf-secondary"));
            active.Add(MakeButton("CAMBIAR ENTRADA", SetActiveRoomEntrance, "lf-secondary"));
            active.Add(MakeHint("Usa el lado e índice de CONSTRUIR para reemplazar la abertura."));
            VisualElement roomCommands = MakeRow();
            roomCommands.Add(MakeButton("USAR SELECCIÓN", UseSelectedRoom, "lf-secondary"));
            roomCommands.Add(MakeButton("BUSCAR EN ESCENA", FindRoom, "lf-secondary"));
            active.Add(roomCommands);
            statsLabel = new Label();
            statsLabel.AddToClassList("lf-stats");
            active.Add(statsLabel);
            validationLabel = new Label();
            validationLabel.AddToClassList("lf-hint");
            active.Add(validationLabel);
            VisualElement actions = MakeRow();
            actions.Add(MakeButton("ENFOCAR HABITACIÓN", FrameRoom, "lf-secondary"));
            actions.Add(MakeButton("DUPLICAR", DuplicateRoom, "lf-secondary"));
            active.Add(actions);
            Foldout array = new Foldout { text = "Duplicar en matriz (experimental)", value = false };
            var columns = new SliderInt("Columnas", 1, 5) { value = 3, showInputField = true };
            var rows = new SliderInt("Filas", 1, 5) { value = 3, showInputField = true };
            var gap = new FloatField("Separación (unidades)") { value = 2f };
            array.Add(columns); array.Add(rows); array.Add(gap);
            array.Add(MakeHint("Incluye la habitación original. Usa la huella de la cuadrícula; aumenta separación si hay salientes. No comprueba solapes con otras salas."));
            array.Add(MakeButton("CREAR MATRIZ", () => DuplicateRoomArray(columns.value, rows.value, gap.value), "lf-secondary"));
            active.Add(array);
            active.Add(MakeButton("ELIMINAR HABITACIÓN...", DeleteRoom, "lf-danger"));

            // v19 Fusion Beta: isolated window, never edits room pieces or JSON data.
            Foldout fusion = CreateSection(pages[2], "FUSIÓN DE MÓDULOS (BETA)", false);
            fusion.Add(MakeHint("Crea un prefab optimizado independiente a partir de piezas seleccionadas. " +
                "No modifica los originales. Compara el rendimiento en Profiler."));
            fusion.Add(MakeButton("ABRIR FUSIÓN DE MÓDULOS", LevelForgeModuleFusionWindow.Open, "lf-secondary"));

            Foldout manager = CreateSection(pages[2], "ADMINISTRADOR DE HABITACIONES", true);
            manager.Add(MakeHint("Elige una habitación. No se modifican objetos de otras escenas."));
            manager.Add(MakeToggle("Seguir selección de Hierarchy", followHierarchySelection, v =>
            {
                followHierarchySelection = v;
                UpdateStatus(v ? "Siguiendo selección de Hierarchy." : "Selección automática desactivada.");
            }));
            roomSearchField = new TextField("Filtrar por nombre");
            roomSearchField.RegisterValueChangedCallback(_ => RefreshRoomList());
            manager.Add(roomSearchField);
            VisualElement listTools = MakeRow();
            listTools.Add(MakeButton("ACTUALIZAR LISTA", RefreshRoomList, "lf-secondary"));
            listTools.Add(MakeButton("BUSCAR PRIMERA", FindRoom, "lf-secondary"));
            manager.Add(listTools);
            roomCountLabel = new Label();
            roomCountLabel.AddToClassList("lf-list-summary");
            manager.Add(roomCountLabel);
            roomListPanel = new VisualElement();
            roomListPanel.AddToClassList("lf-room-list");
            manager.Add(roomListPanel);

            pages[3].Add(MakeIntro("DATOS · PLANOS Y VALIDACIÓN",
                "Exporta JSON, reconstruye habitaciones y revisa su cuadrícula."));
            Foldout blueprint = CreateSection(pages[3], "06   PLANOS Y VALIDACIÓN", true);
            blueprint.Add(MakeHint("Exporta la habitación activa y reconstruye una copia desde JSON."));
            VisualElement ioRow = MakeRow();
            ioRow.Add(MakeButton("EXPORTAR JSON", ExportBlueprint, "lf-secondary"));
            ioRow.Add(MakeButton("IMPORTAR JSON", ImportBlueprint, "lf-secondary"));
            blueprint.Add(ioRow);
            blueprint.Add(MakeButton("VALIDAR HABITACIÓN ACTIVA", RunValidation, "lf-primary"));
            blueprint.Add(MakeButton("LOCALIZAR PREFAB AUSENTE", SelectFirstMissingPrefab, "lf-secondary"));
            blueprint.Add(MakeHint("Las piezas con prefab ausente se identifican en LevelForgePiece y en la validación."));
            validationPanel = new VisualElement();
            blueprint.Add(validationPanel);

            Label footer = new Label("LEVELFORGE · " + LevelForgeUi.Version + " · Extensión del Editor de Unity");
            footer.AddToClassList("lf-footer");
            scroll.Add(footer);

            VisualElement bottom = new VisualElement();
            bottom.AddToClassList("lf-statusbar");
            statusLabel = new Label();
            statusLabel.AddToClassList("lf-statuslabel");
            bottom.Add(statusLabel);
            root.Add(bottom);

            RefreshRoomPanel();
            RefreshRoomList();
            RefreshPaintingButton();
            selectedPage = Mathf.Clamp(selectedPage, 0, pages.Length - 1);
            SelectPage(selectedPage);
            UpdateStatus(status);
        }

        private static VisualElement MakeIntro(string heading, string description)
        {
            VisualElement intro = new VisualElement();
            intro.AddToClassList("lf-page-intro");
            Label title = new Label(heading);
            title.AddToClassList("lf-page-title");
            intro.Add(title);
            Label subtitle = new Label(description);
            subtitle.AddToClassList("lf-page-description");
            intro.Add(subtitle);
            return intro;
        }

        private void SelectPage(int index)
        {
            selectedPage = Mathf.Clamp(index, 0, pages.Length - 1);
            if (paintMode && selectedPage != 1)
            {
                FinishBrushStroke();
                paintMode = false;
                RefreshPaintingButton();
                SceneView.RepaintAll();
                UpdateStatus("Modo pintura desactivado al salir de PINTAR.");
            }
            for (int i = 0; i < pages.Length; i++)
            {
                if (pages[i] != null)
                    pages[i].style.display = i == selectedPage ? DisplayStyle.Flex : DisplayStyle.None;
                if (tabButtons[i] != null)
                    tabButtons[i].EnableInClassList("lf-tab-selected", i == selectedPage);
            }
            if (selectedPage == 2) RefreshRoomList();
        }

        private static Foldout CreateSection(VisualElement parent, string title, bool expanded)
        {
            Foldout section = new Foldout { text = title, value = expanded };
            section.AddToClassList("lf-section");
            parent.Add(section);
            return section;
        }

        private static VisualElement MakeRow()
        {
            VisualElement row = new VisualElement();
            row.AddToClassList("lf-row");
            return row;
        }

        private static Button MakeButton(string label, System.Action action, string styleClass)
        {
            Button button = new Button(action) { text = label };
            button.AddToClassList("lf-button");
            button.AddToClassList(styleClass);
            return button;
        }

        private static Label MakeHint(string label)
        {
            Label hint = new Label(label);
            hint.AddToClassList("lf-hint");
            return hint;
        }

        private static Slider MakeSlider(string label, float min, float max, float value, System.Action<float> callback)
        {
            Slider slider = new Slider(label, min, max) { value = value, showInputField = true };
            slider.RegisterValueChangedCallback(e => callback(e.newValue));
            return slider;
        }

        private static Toggle MakeToggle(string label, bool value, System.Action<bool> callback)
        {
            Toggle toggle = new Toggle(label) { value = value };
            toggle.RegisterValueChangedCallback(e => callback(e.newValue));
            return toggle;
        }

        private static ObjectField MakePrefabField(string label, GameObject prefab, System.Action<GameObject> callback)
        {
            ObjectField field = new ObjectField(label)
            {
                objectType = typeof(GameObject),
                allowSceneObjects = false,
                value = prefab
            };
            field.RegisterValueChangedCallback(e => callback(e.newValue as GameObject));
            return field;
        }

        private float EffectiveCellSize()
        {
            float multiplier;
            switch (cellMultiplier)
            {
                case ScaleFactor.Half: multiplier = 0.5f; break;
                case ScaleFactor.Two: multiplier = 2f; break;
                case ScaleFactor.Four: multiplier = 4f; break;
                case ScaleFactor.Five: multiplier = 5f; break;
                default: multiplier = 1f; break;
            }
            return cellSize * multiplier;
        }

        private long EstimatedGeneratedObjects()
        {
            return (floorMode == LevelForgeFloorMode.UnifiedSlab ? 1L : (long)roomWidth * roomDepth) +
                2L * (roomWidth + roomDepth);
        }

        private void UpdateBuildEstimate()
        {
            InvalidatePrefabFits();
            if (buildEstimateLabel == null) return;
            float s = EffectiveCellSize();
            long tiles = (long)roomWidth * roomDepth;
            LevelForgeBuildEstimate est = CalculateBuildEstimate();
            string triLabel = est.IncompleteTriangleEstimate ? "al menos " : "aprox. ";
            string danger = est.RootPieces > LevelForgeGenerationLimits.MaxBuildObjects ||
                est.SceneGameObjects > LevelForgeGenerationLimits.MaxEstimatedSceneObjects ?
                "BLOQUEADO: supera el límite de objetos. Reduce piezas o simplifica prefabs." :
                est.RootPieces >= LevelForgeGenerationLimits.WarnBuildObjects ||
                est.SceneGameObjects >= LevelForgeGenerationLimits.WarnEstimatedSceneObjects ||
                tiles >= 10000L || roomWidth * s > 10000f || roomDepth * s > 10000f ?
                "ATENCIÓN: habitación grande; se requiere confirmación." : "Dentro del presupuesto de objetos.";
            buildEstimateLabel.text = $"ESTIMACIÓN · {roomWidth} × {roomDepth} = {tiles:N0} celdas\n" +
                $"Celda: {s:0.###} u | Dimensiones: {roomWidth * s:0.##} × {roomDepth * s:0.##} u\n" +
                $"Piezas raíz: {est.RootPieces:N0} | GameObjects est.: {est.SceneGameObjects:N0} " +
                $"(con hijos)\nGeometría: {triLabel}{est.Triangles:N0} triángulos " +
                $"(sin efectos procedurales)\nColliders previstos: hasta {est.EligibleColliderComponents:N0}. " +
                "\n" + danger;
        }

        private LevelForgeBuildEstimate CalculateBuildEstimate()
        {
            return LevelForgeBuildEstimator.Calculate(roomWidth, roomDepth, floorMode,
                colliderPolicy, makeEntrance, useRealDoorway, floorPrefab, wallPrefab, doorPrefab);
        }

        // Check whether this BUILD configuration will disconnect any prefab instances.
        // No source assets are ever modified.
        private bool WillUnpackExcludedPrefabCopies()
        {
            if (colliderPolicy == LevelForgeColliderPolicy.All) return false;
            if (floorMode == LevelForgeFloorMode.ModularTiles &&
                !AllowedCollider(colliderPolicy, LevelForgePieceType.Floor) &&
                floorPrefab && PrefabUtility.IsPartOfPrefabAsset(floorPrefab) &&
                floorPrefab.GetComponentInChildren<Collider>(true)) return true;
            if (!AllowedCollider(colliderPolicy, LevelForgePieceType.Wall) &&
                wallPrefab && PrefabUtility.IsPartOfPrefabAsset(wallPrefab) &&
                wallPrefab.GetComponentInChildren<Collider>(true)) return true;
            if (makeEntrance && !AllowedCollider(colliderPolicy, LevelForgePieceType.Door) &&
                doorPrefab && PrefabUtility.IsPartOfPrefabAsset(doorPrefab) &&
                doorPrefab.GetComponentInChildren<Collider>(true)) return true;
            return false;
        }

        private void InvalidateColliderAudit()
        {
            if (colliderAuditLabel == null) return;
            string previous = colliderAuditLabel.text;
            colliderAuditLabel.text = currentRoom
                ? $"Auditoría pendiente: {currentRoom.name}. Pulsa AUDITAR COLLIDERS."
                : "Selecciona una habitación y ejecuta la auditoría.";
            if (previous != colliderAuditLabel.text && (status == previous || status.StartsWith("Auditoría:")))
                UpdateStatus(colliderAuditLabel.text);
        }

        private void InvalidatePaintFit()
        {
            if (paintPrefabFitInfoLabel != null)
                paintPrefabFitInfoLabel.text = "Diagnóstico pendiente. Comprueba el prefab del pincel.";
        }

        private void InvalidatePrefabFits()
        {
            if (prefabFitInfoLabel != null)
                prefabFitInfoLabel.text = "Diagnóstico pendiente. Comprueba las dimensiones de los prefabs.";
            InvalidatePaintFit();
        }

        private void CheckCollidersOnActiveRoom()
        {
            if (!currentRoom)
            {
                if (colliderAuditLabel != null)
                    colliderAuditLabel.text = "Selecciona una habitación activa.";
                return;
            }
            Collider[] colliders = currentRoom.GetComponentsInChildren<Collider>(true);
            int enabledCount = 0;
            int disabledCount = 0;
            foreach (Collider collider in colliders)
            {
                if (!collider) continue;
                if (collider.enabled && collider.gameObject.activeInHierarchy) enabledCount++;
                else disabledCount++;
            }
            string report = $"AUDITORÍA (última lectura) · {currentRoom.name}\n" +
                $"Activos: {enabledCount} | Desactivados/inactivos: {disabledCount} | " +
                $"Total: {colliders.Length}\n" +
                $"Política: {LevelForgeUi.Name(currentRoom.colliderPolicy)} | Exclusión: {LevelForgeUi.Name(currentRoom.excludedColliderMode)}\n" +
                "Conteo de componentes; no mide rendimiento.";
            if (colliderAuditLabel != null) colliderAuditLabel.text = report;
            UpdateStatus($"Auditoría: {currentRoom.name} · {enabledCount} activos, {disabledCount} inactivos.");
        }

        private void UseEditorGridSize()
        {
            Vector3 grid = EditorSnapSettings.gridSize;
            if (!IsFinite(grid.x) || !IsFinite(grid.z) || grid.x <= 0f || grid.z <= 0f)
            {
                EditorUtility.DisplayDialog("LevelForge - Cuadrícula", "Los valores X/Z no son válidos.", "Aceptar");
                return;
            }
            if (!Mathf.Approximately(grid.x, grid.z))
            {
                EditorUtility.DisplayDialog("LevelForge - Cuadrícula rectangular",
                    $"Cuadrícula X = {grid.x:0.###}, Z = {grid.z:0.###} unidades Unity. " +
                    "Solo se admiten celdas cuadradas. No se cambió nada.", "Aceptar");
                return;
            }
            if (grid.x < 0.5f || grid.x > 50f)
            {
                EditorUtility.DisplayDialog("LevelForge - Cuadrícula fuera de rango",
                    $"Cuadrícula = {grid.x:0.###} unidades Unity; rango base: 0.5 a 50. " +
                    "Elige tamaño base y multiplicador manualmente.", "Aceptar");
                return;
            }
            cellSize = grid.x;
            cellMultiplier = ScaleFactor.One;
            SetCustomPreset();
            if (cellSizeField != null) cellSizeField.SetValueWithoutNotify(cellSize);
            if (multiplierField != null) multiplierField.SetValueWithoutNotify(cellMultiplier);
            UpdateBuildEstimate();
            UpdateStatus($"Cuadrícula X/Z = {grid.x:0.###} unidades Unity, copiada como base (×1). " +
                "Revisa la estimación. No se modificaron preferencias del Editor.");
        }

        private void SyncPresetSliders()
        {
            if (widthField != null) widthField.SetValueWithoutNotify(roomWidth);
            if (depthField != null) depthField.SetValueWithoutNotify(roomDepth);
            if (cellSizeField != null) cellSizeField.SetValueWithoutNotify(cellSize);
            if (multiplierField != null) multiplierField.SetValueWithoutNotify(cellMultiplier);
            if (wallHeightField != null) wallHeightField.SetValueWithoutNotify(wallHeight);
            UpdateBuildEstimate();
        }

        private void SetCustomPreset()
        {
            preset = RoomPreset.Custom;
            if (presetField != null) presetField.SetValueWithoutNotify(preset);
        }

        // Every built-in preset has its OWN full, reproducible configuration.
        // 'Custom' intentionally preserves the current four values.
        private void ApplyPreset(RoomPreset selected)
        {
            switch (selected)
            {
                case RoomPreset.Small5x5: roomWidth = 5; roomDepth = 5; break;
                case RoomPreset.Standard7x6: roomWidth = 7; roomDepth = 6; break;
                case RoomPreset.Arena10x8: roomWidth = 10; roomDepth = 8; break;
                case RoomPreset.Corridor4x12: roomWidth = 4; roomDepth = 12; break;
                default: return;
            }
            cellSize = 2f;
            cellMultiplier = ScaleFactor.One;
            wallHeight = 2.5f;
        }

        private bool PresetMatchesCurrent()
        {
            int w, d;
            switch (preset)
            {
                case RoomPreset.Small5x5: w = 5; d = 5; break;
                case RoomPreset.Standard7x6: w = 7; d = 6; break;
                case RoomPreset.Arena10x8: w = 10; d = 8; break;
                case RoomPreset.Corridor4x12: w = 4; d = 12; break;
                default: return true;
            }
            return roomWidth == w && roomDepth == d && cellMultiplier == ScaleFactor.One &&
                   Mathf.Approximately(cellSize, 2f) && Mathf.Approximately(wallHeight, 2.5f);
        }

        private void UpdateStatus(string text)
        {
            status = text;
            if (statusLabel != null) statusLabel.text = status;
        }

        private void RefreshPaintingButton()
        {
            if (paintToggleButton != null)
            {
                paintToggleButton.text = paintMode ? "PINTURA ACTIVA (CLIC PARA DESACTIVAR)" : "PINTURA INACTIVA (CLIC PARA ACTIVAR)";
                paintToggleButton.EnableInClassList("lf-active", paintMode);
            }
            if (titleStatusLabel != null)
            {
                titleStatusLabel.text = paintMode ? "●  PINTURA ACTIVA" : "●  EDITOR LISTO";
                titleStatusLabel.EnableInClassList("lf-header-status-active", paintMode);
            }
        }

        private void TogglePainting()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                UpdateStatus("La pintura no está disponible al entrar en Play Mode.");
                return;
            }
            if (!paintMode && !currentRoom)
            {
                UpdateStatus("Selecciona una habitación antes de activar la pintura.");
                return;
            }
            if (paintMode) FinishBrushStroke();
            paintMode = !paintMode;
            hoveredErasePiece = null;
            RefreshPaintingButton();
            UpdateStatus(paintMode ? "Pintura activa. Haz clic en una celda en Scene View." : "Pintura desactivada.");
            SceneView.RepaintAll();
        }

        private void RefreshLayerInfo()
        {
            if (paintLayerInfo != null) paintLayerInfo.text = currentRoom
                ? $"Capa {ActivePaintLayer} · plano Y = {LayerHeight:0.##} u · colocación Y = {PaintHeight:0.##} u (local)"
                : "Selecciona una habitación para calcular la altura.";
        }

        private void RefreshBrushControls()
        {
            if (paint3DPanel != null) paint3DPanel.style.display = paint3D ? DisplayStyle.Flex : DisplayStyle.None;
            if (paintTiltPanel != null) paintTiltPanel.style.display = paint3D ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshLayerInfo();
            InvalidatePaintFit();
            if (eraserPanel != null) eraserPanel.style.display = brush == Brush.Erase ? DisplayStyle.Flex : DisplayStyle.None;
            hoveredErasePiece = null;
            if (rotatePanel != null) rotatePanel.style.display = brush != Brush.Erase ? DisplayStyle.Flex : DisplayStyle.None;
            if (paintAnchorPanel != null) paintAnchorPanel.style.display =
                brush == Brush.Wall || brush == Brush.Door ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshPaintLibrary();
            SceneView.RepaintAll();
            if (specificPaintPrefabPanel != null)
                specificPaintPrefabPanel.style.display = brush == Brush.Erase ? DisplayStyle.None : DisplayStyle.Flex;
            if (specificPaintPrefabField != null)
                specificPaintPrefabField.SetEnabled(useSpecificPaintPrefab && brush != Brush.Erase);
        }

        private void SetPaintRotation(PaintRotation rotation)
        {
            FinishBrushStroke();
            paintRotation = rotation;
            if (paintRotationField != null) paintRotationField.SetValueWithoutNotify(rotation);
            SceneView.RepaintAll();
        }

        private void TurnPaint(int direction)
        {
            SetPaintRotation((PaintRotation)(((int)paintRotation + direction + 4) % 4));
        }

        private void RefreshPaintLibrarySelection()
        {
            if (paintLibrarySelection != null)
                paintLibrarySelection.text = useSpecificPaintPrefab
                    ? (specificPaintPrefab ? "Pincel: " + specificPaintPrefab.name : "Pincel: falta seleccionar prefab")
                    : "Pincel: asignación de CONSTRUIR o primitiva nativa";
        }

        private void RefreshPaintLibrary()
        {
            if (paintLibraryPanel == null) return;
            paintLibraryPanel.Clear();
            paintLibrarySelection = null;
            paintLibraryPanel.style.display = brush == Brush.Erase ? DisplayStyle.None : DisplayStyle.Flex;
            if (brush == Brush.Erase) return;
            Label heading = new Label("BIBLIOTECA MODULAR · " + LevelForgeUi.Name(brush));
            heading.AddToClassList("lf-gallery-assignment-kind");
            paintLibraryPanel.Add(heading);
            paintLibrarySelection = MakeHint("");
            paintLibraryPanel.Add(paintLibrarySelection);
            RefreshPaintLibrarySelection();
            VisualElement cards = new VisualElement();
            cards.AddToClassList("lf-gallery-grid");
            foreach (LevelForgePaintLibrary.Entry entry in LevelForgePaintLibrary.Entries)
            {
                if (entry.Type != ToPieceType(brush)) continue;
                GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(entry.Path);
                if (!asset) continue;
                GameObject candidate = asset;
                VisualElement card = new VisualElement();
                card.AddToClassList("lf-prefab-card");
                Image image = new Image { scaleMode = ScaleMode.ScaleToFit };
                image.AddToClassList("lf-prefab-image");
                image.image = AssetPreview.GetAssetPreview(candidate) ?? AssetPreview.GetMiniThumbnail(candidate);
                card.Add(image);
                int attempts = 0;
                image.schedule.Execute(() =>
                {
                    if (!candidate || attempts++ >= 12) return;
                    Texture2D preview = AssetPreview.GetAssetPreview(candidate);
                    if (preview) { image.image = preview; attempts = 12; }
                }).Every(400);
                Label label = new Label(entry.Label);
                label.AddToClassList("lf-prefab-name");
                label.tooltip = entry.Path;
                card.Add(label);
                card.Add(MakeButton("USAR", () =>
                {
                    FinishBrushStroke();
                    if (!candidate) { UpdateStatus("Prefab no disponible."); return; }
                    useSpecificPaintPrefab = true;
                    specificPaintPrefab = candidate;
                    specificPaintPrefabToggle.SetValueWithoutNotify(true);
                    specificPaintPrefabField.SetValueWithoutNotify(candidate);
                    specificPaintPrefabField.SetEnabled(true);
                    InvalidatePaintFit();
                    RefreshPaintLibrarySelection();
                    UpdateStatus("Pincel seleccionado: " + candidate.name);
                    SceneView.RepaintAll();
                }, "lf-secondary"));
                cards.Add(card);
            }
            paintLibraryPanel.Add(cards);
            paintLibraryPanel.Add(MakeHint("Piezas incluidas: escala automática al tamaño de celda; los prefabs externos conservan su escala. Solo cambia PINTAR."));
        }

        private List<LevelForgeRoom> GetLoadedRooms()
        {
            LevelForgeRoom[] found = Object.FindObjectsByType<LevelForgeRoom>(FindObjectsInactive.Include);
            List<LevelForgeRoom> rooms = new List<LevelForgeRoom>();
            foreach (LevelForgeRoom room in found)
            {
                if (!room || !room.gameObject.scene.IsValid() || !room.gameObject.scene.isLoaded)
                    continue;
                rooms.Add(room);
            }
            rooms.Sort((a, b) =>
            {
                int byScene = string.Compare(a.gameObject.scene.path, b.gameObject.scene.path,
                    System.StringComparison.OrdinalIgnoreCase);
                if (byScene != 0) return byScene;
                int byName = string.Compare(a.gameObject.name, b.gameObject.name,
                    System.StringComparison.OrdinalIgnoreCase);
                return byName != 0 ? byName : a.GetEntityId().CompareTo(b.GetEntityId());
            });
            return rooms;
        }

        private void SetActiveRoom(LevelForgeRoom room, bool selectInHierarchy, string message)
        {
            if (currentRoom != room)
            {
                FinishBrushStroke();
                // Avoid accidentally painting in another room while switching targets.
                paintMode = false;
            }
            currentRoom = room;
            if (selectInHierarchy && room) Selection.activeGameObject = room.gameObject;
            RefreshRoomPanel();
            // A room-list button may call this while handling a ClickEvent.
            // Defer rebuilding its own visual subtree until the event has completed.
            ScheduleRoomRefresh();
            RefreshPaintingButton();
            if (!string.IsNullOrEmpty(message)) UpdateStatus(message);
            SceneView.RepaintAll();
        }

        private void RefreshRoomList()
        {
            if (roomListPanel == null) return;
            roomListPanel.Clear();
            List<LevelForgeRoom> rooms = GetLoadedRooms();
            string filter = roomSearchField != null ? roomSearchField.value.Trim() : "";
            int visible = 0;
            int totalPieces = 0;
            foreach (LevelForgeRoom room in rooms)
            {
                LevelForgePiece[] pieces = room.GetComponentsInChildren<LevelForgePiece>(true);
                totalPieces += pieces.Length;
                if (!string.IsNullOrEmpty(filter) &&
                    room.name.IndexOf(filter, System.StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                visible++;
                VisualElement card = new VisualElement();
                card.AddToClassList("lf-room-card");
                if (room == currentRoom) card.AddToClassList("lf-room-card-active");

                VisualElement heading = new VisualElement();
                heading.AddToClassList("lf-room-info");
                Label nameLabel = new Label(room.name);
                nameLabel.AddToClassList("lf-room-name");
                heading.Add(nameLabel);
                Label metadata = new Label(
                    $"{room.gameObject.scene.name}  •  {room.width}×{room.depth} celdas  •  {pieces.Length} piezas" +
                    (room.gameObject.activeInHierarchy ? "" : "  •  INACTIVA"));
                metadata.AddToClassList("lf-room-meta");
                heading.Add(metadata);
                card.Add(heading);

                VisualElement actions = MakeRow();
                actions.Add(MakeButton(room == currentRoom ? "ACTIVA" : "USAR", () =>
                    SetActiveRoom(room, true, $"Habitación activa: {room.name}"),
                    room == currentRoom ? "lf-primary" : "lf-secondary"));
                actions.Add(MakeButton("ENFOCAR", () =>
                {
                    SetActiveRoom(room, true, "Habitación seleccionada y enfocada.");
                    FrameRoom();
                }, "lf-secondary"));
                card.Add(actions);
                roomListPanel.Add(card);
            }
            if (roomCountLabel != null)
                roomCountLabel.text = $"{visible} visibles / {rooms.Count} habitaciones  •  {totalPieces} piezas";
            if (visible == 0)
                roomListPanel.Add(MakeHint(rooms.Count == 0
                    ? "No hay habitaciones en las escenas abiertas. Crea una en CONSTRUIR."
                    : "Ninguna habitación coincide con el filtro."));
        }

        private void UseSelectedRoom()
        {
            GameObject selected = Selection.activeGameObject;
            LevelForgeRoom found = selected ? selected.GetComponentInParent<LevelForgeRoom>() : null;
            if (found) SetActiveRoom(found, false, "La habitación seleccionada está activa.");
            else UpdateStatus("Selecciona una habitación LevelForge o uno de sus hijos.");
        }

        private void FindRoom()
        {
            List<LevelForgeRoom> rooms = GetLoadedRooms();
            if (rooms.Count > 0)
                SetActiveRoom(rooms[0], true, "Habitación LevelForge encontrada en las escenas abiertas.");
            else
                SetActiveRoom(null, false, "No se encontró ninguna habitación LevelForge.");
        }

        private void FrameRoom()
        {
            if (!currentRoom) { UpdateStatus("No hay habitación activa."); return; }
            Selection.activeGameObject = currentRoom.gameObject;
            SceneView.FrameLastActiveSceneView();
            UpdateStatus("Habitación enfocada en Scene View.");
        }

        private void DuplicateRoom()
        {
            if (!currentRoom) { UpdateStatus("Selecciona una habitación antes de duplicarla."); return; }
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            GameObject copy = Object.Instantiate(currentRoom.gameObject);
            copy.name = "LevelForge_Room_Copy";
            copy.transform.position = currentRoom.transform.position +
                currentRoom.transform.right * (currentRoom.width * currentRoom.cellSize + 2f);
            Undo.RegisterCreatedObjectUndo(copy, "LevelForge - Duplicate room");
            currentRoom = copy.GetComponent<LevelForgeRoom>();
            Selection.activeGameObject = copy;
            EditorSceneManager.MarkSceneDirty(copy.scene);
            RefreshRoomPanel();
            RefreshRoomList();
            UpdateStatus("Habitación duplicada junto a la original (admite Deshacer).");
            SceneView.RepaintAll();
        }

        private void DuplicateRoomArray(int columns, int rows, float gap)
        {
            if (!currentRoom || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (columns < 1 || columns > 5 || rows < 1 || rows > 5 ||
                !IsFinite(gap) || gap < 0f || gap > 500f)
            { UpdateStatus("Matriz: dimensiones 1–5 y separación entre 0 y 500."); return; }
            LevelForgeRoom source = currentRoom;
            if (source.transform.parent != null)
            { UpdateStatus("Para duplicar en matriz, la habitación debe estar en la raíz de la escena."); return; }
            int copies = columns * rows - 1;
            if (copies == 0) { UpdateStatus("Matriz 1 × 1: no hay copias nuevas."); return; }
            int objects = source.GetComponentsInChildren<Transform>(true).Length;
            if ((long)objects * (copies + 1) > LevelForgeGenerationLimits.MaxEstimatedSceneObjects)
            { UpdateStatus("Matriz rechazada: supera el límite de objetos estimados."); return; }
            if (!EditorUtility.DisplayDialog("Duplicar en matriz",
                $"Se crearán {copies} copias de la habitación activa. La original se conserva. Admite Deshacer.",
                "Crear", "Cancelar")) return;
            FinishBrushStroke();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("LevelForge - Duplicate room array");
            try
            {
                for (int z = 0; z < rows; z++)
                    for (int x = 0; x < columns; x++)
                    {
                        if (x == 0 && z == 0) continue;
                        GameObject copy = Object.Instantiate(source.gameObject);
                        if (copy.scene != source.gameObject.scene)
                            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(copy, source.gameObject.scene);
                        copy.name = source.name + $"_Matriz_{x}_{z}";
                        Vector3 step = new Vector3(x * (source.width * source.cellSize + gap), 0f,
                            z * (source.depth * source.cellSize + gap));
                        copy.transform.position = source.transform.TransformPoint(step);
                        Undo.RegisterCreatedObjectUndo(copy, "LevelForge - Duplicate room array");
                    }
                Undo.CollapseUndoOperations(group);
                EditorSceneManager.MarkSceneDirty(source.gameObject.scene);
                RefreshRoomPanel(); RefreshRoomList(); SceneView.RepaintAll();
                UpdateStatus($"Matriz {columns} × {rows}: {copies} copias + original. Admite Deshacer.");
            }
            catch (System.Exception ex)
            {
                Undo.RevertAllDownToGroup(group);
                Debug.LogException(ex);
                UpdateStatus("Matriz revertida: " + ex.Message);
            }
        }

        private void DeleteRoom()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (!currentRoom) { UpdateStatus("No hay habitación activa."); return; }
            if (!EditorUtility.DisplayDialog("Eliminar habitación LevelForge",
                    "¿Eliminar la habitación y todas sus piezas? Ctrl+Z permite recuperarla.", "Eliminar", "Cancelar"))
                return;
            FinishBrushStroke();
            GameObject target = currentRoom.gameObject;
            currentRoom = null;
            paintMode = false;
            Undo.DestroyObjectImmediate(target);
            RefreshRoomPanel();
            RefreshPaintingButton();
            RefreshRoomList();
            UpdateStatus("Habitación eliminada. Ctrl+Z permite recuperarla.");
            SceneView.RepaintAll();
        }

        private void RefreshRoomPanel()
        {
            RefreshLayerInfo();
            // A previous PASS must never be mistaken for a new validation result.
            // The room may have changed after painting, Undo/Redo, or selection.
            InvalidateValidation();
            InvalidateColliderAudit();
            InvalidatePaintFit();
            if (activeRoomField != null) activeRoomField.SetValueWithoutNotify(currentRoom);
            if (renameField != null) renameField.SetValueWithoutNotify(currentRoom ? currentRoom.name : "");
            if (!currentRoom)
            {
                if (statsLabel != null) statsLabel.text = "SIN HABITACIÓN ACTIVA";
                if (validationLabel != null) validationLabel.text = "Selecciona una habitación para pintar, duplicar o exportar.";
                return;
            }
            LevelForgePiece[] pieces = currentRoom.GetComponentsInChildren<LevelForgePiece>(true);
            int floors = 0, walls = 0, doors = 0, props = 0;
            foreach (LevelForgePiece piece in pieces)
            {
                if (!piece) continue;
                switch (piece.pieceType)
                {
                    case LevelForgePieceType.Floor: floors++; break;
                    case LevelForgePieceType.Wall: walls++; break;
                    case LevelForgePieceType.Door: doors++; break;
                    case LevelForgePieceType.Prop: props++; break;
                }
            }
            if (statsLabel != null)
                statsLabel.text = $"{currentRoom.width} × {currentRoom.depth} CELDAS  •  {pieces.Length} PIEZAS MODULARES\n" +
                    $"Pisos {floors}" +
                    (currentRoom.floorMode == LevelForgeFloorMode.UnifiedSlab ?
                        " + 1 losa unificada" : "") +
                    $"  | Paredes {walls} | Puertas {doors} | Objetos {props}";
            if (validationLabel != null)
                validationLabel.text = $"Celda {currentRoom.cellSize:0.##}  •  Altura {currentRoom.wallHeight:0.##}";
            if (selectedPage == 2) ScheduleRoomRefresh();
        }

        private void InvalidateValidation()
        {
            lastValidation.Clear();
            if (validationPanel == null) return;
            validationPanel.Clear();
            validationPanel.Add(MakeHint(
                currentRoom
                    ? "Validación pendiente. Pulsa VALIDAR HABITACIÓN ACTIVA."
                    : "Selecciona una habitación para validar."));
        }

        private void RunValidation()
        {
            lastValidation.Clear();
            if (!currentRoom)
            {
                lastValidation.Add("No hay habitación activa. Genera o selecciona una.");
            }
            else
            {
                HashSet<Vector2Int> occupied = new HashSet<Vector2Int>();
                int duplicateFloors = 0, outOfBounds = 0, missingPrefabs = 0;
                int misalignedFloors = 0, mismatchedSampleScales = 0;
                bool dimensionsValid = currentRoom.width >= 3 && currentRoom.depth >= 3 &&
                    IsFinite(currentRoom.cellSize) && IsFinite(currentRoom.wallHeight) &&
                    currentRoom.cellSize > 0f && currentRoom.wallHeight > 0f;
                if (!dimensionsValid)
                    lastValidation.Add("ERROR: dimensiones de habitación o celda no válidas.");

                LevelForgePiece[] pieces = currentRoom.GetComponentsInChildren<LevelForgePiece>(true);
                foreach (LevelForgePiece p in pieces)
                {
                    if (!p) continue;
                    if (p.usedMissingPrefabFallback) missingPrefabs++;
                    Vector2Int cell = p.gridCell;
                    bool inside = cell.x >= 0 && cell.x < currentRoom.width &&
                        cell.y >= 0 && cell.y < currentRoom.depth;
                    if (!inside) { outOfBounds++; continue; }
                    if (p.pieceType == LevelForgePieceType.Floor && p.gridLayer == 0)
                    {
                        if (!occupied.Add(cell)) duplicateFloors++;
                        if (dimensionsValid && !IsCellCenteredStructure(p, cell, currentRoom))
                            misalignedFloors++;
                    }
                    GameObject original = PrefabUtility.GetCorrespondingObjectFromSource(p.gameObject);
                    if (original && IsSamplePrefab(original, p.pieceType))
                    {
                        Vector3 expectedScale = Vector3.Scale(original.transform.localScale,
                            SamplePrefabScale(p.pieceType, currentRoom));
                        if ((p.transform.localScale - expectedScale).sqrMagnitude > 0.0025f)
                            mismatchedSampleScales++;
                    }
                }

                bool unifiedMode = currentRoom.floorMode == LevelForgeFloorMode.UnifiedSlab;
                LevelForgeUnifiedFloor slab = currentRoom.GetComponentInChildren<LevelForgeUnifiedFloor>(true);
                long missingFloors = unifiedMode && slab ? 0 :
                    (long)currentRoom.width * currentRoom.depth - occupied.Count;
                if (unifiedMode && !slab)
                    lastValidation.Add("AVISO: la configuración indica losa unificada, pero falta su objeto.");
                if (!unifiedMode && slab)
                    lastValidation.Add("AVISO: hay una losa unificada en una habitación modular.");
                foreach (string group in new[] { "Floors", "Walls", "Doors", "Props" })
                {
                    Transform groupTransform = currentRoom.transform.Find(group);
                    if (groupTransform == null)
                        lastValidation.Add("AVISO: falta el grupo de jerarquía: " + group);
                    else if (groupTransform.localPosition.sqrMagnitude > 0.0001f ||
                             Quaternion.Angle(groupTransform.localRotation, Quaternion.identity) > 0.1f ||
                             (groupTransform.localScale - Vector3.one).sqrMagnitude > 0.0001f)
                        lastValidation.Add("NOTA: el grupo " + group + " tiene un Transform personalizado; verifica exportación/importación.");
                }
                if (outOfBounds != 0) lastValidation.Add($"AVISO: {outOfBounds} piezas fuera de la cuadrícula.");
                if (duplicateFloors != 0) lastValidation.Add($"AVISO: {duplicateFloors} piezas de piso duplicadas en planta baja.");
                if (missingFloors != 0) lastValidation.Add($"AVISO: {missingFloors} celdas de planta baja sin piso (puede ser intencional).");
                if (misalignedFloors != 0) lastValidation.Add($"AVISO: {misalignedFloors} pisos no centrados en su celda.");
                if (mismatchedSampleScales != 0) lastValidation.Add($"AVISO: {mismatchedSampleScales} prefabs de muestra con escala inesperada; revisa o reconstruye.");
                if (missingPrefabs != 0) lastValidation.Add($"AVISO: {missingPrefabs} piezas usan geometría de respaldo por prefab ausente.");

                if (dimensionsValid && currentRoom.hasEntrance &&
                    System.Enum.IsDefined(typeof(LevelForgeEntranceSide), currentRoom.entranceSide))
                {
                    int idx = ResolveEntranceIndex(currentRoom.entranceSide, currentRoom.entranceIndex, currentRoom);
                    EdgeData(currentRoom, currentRoom.entranceSide, idx,
                        out int edgeX, out int edgeZ, out Vector3 edgeOffset, out float edgeYaw);
                    bool hasDoorAtEntrance = false;
                    foreach (LevelForgePiece piece in pieces)
                    {
                        if (piece && piece.pieceType == LevelForgePieceType.Door &&
                            IsEdgePosition(currentRoom, piece, edgeX, edgeZ, edgeOffset))
                        { hasDoorAtEntrance = true; break; }
                    }
                    if (!hasDoorAtEntrance)
                        lastValidation.Add("AVISO: los datos de entrada indican una celda sin puerta perimetral correspondiente.");
                }
                if (lastValidation.Count == 0)
                    lastValidation.Add("PASS: cuadrícula, cobertura de piso, escala de muestras y entrada correctas. Revisa los modelos personalizados aparte.");
            }
            if (validationPanel != null)
            {
                validationPanel.Clear();
                foreach (string line in lastValidation)
                {
                    Label entry = MakeHint(line);
                    entry.AddToClassList(line.StartsWith("PASS") ? "lf-success-text" : "lf-warning-text");
                    validationPanel.Add(entry);
                }
            }
            UpdateStatus(lastValidation.Count == 1 ? lastValidation[0] : $"Validación terminada: {lastValidation.Count} hallazgos.");
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private void SelectFirstMissingPrefab()
        {
            if (!currentRoom) { UpdateStatus("Selecciona una habitación antes de localizar prefabs ausentes."); return; }
            foreach (LevelForgePiece piece in currentRoom.GetComponentsInChildren<LevelForgePiece>(true))
            {
                if (!piece || !piece.usedMissingPrefabFallback) continue;
                Selection.activeGameObject = piece.gameObject;
                SceneView.FrameLastActiveSceneView();
                UpdateStatus($"Prefab ausente en ({piece.gridCell.x}, {piece.gridCell.y}) - {piece.missingPrefabGuid}");
                return;
            }
            UpdateStatus("La habitación no tiene piezas de respaldo por prefab ausente.");
        }

        private void ExportBlueprint()
        {
            if (!currentRoom) { UpdateStatus("No hay habitación activa para exportar."); return; }
            string path = EditorUtility.SaveFilePanelInProject("Exportar plano LevelForge",
                "LevelForge_Layout", "json", "Guarda la distribución completa de la habitación en JSON.");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                LevelForgeBlueprintStorage.Save(currentRoom, path);
                UpdateStatus("Plano exportado a " + path);
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("Error al exportar plano", ex.Message, "Aceptar");
            }
        }

        private void ImportBlueprint()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            string path = EditorUtility.OpenFilePanel("Importar plano LevelForge", Application.dataPath, "json");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                LevelForgeBlueprintData data = LevelForgeBlueprintStorage.Load(path);
                if (data.pieces.Count >= LevelForgeGenerationLimits.WarnBuildObjects &&
                    !EditorUtility.DisplayDialog("LevelForge - Plano grande",
                        $"Este plano contiene {data.pieces.Count:N0} piezas (más hijos de prefabs). " +
                        "Puede consumir mucha memoria o bloquear el Editor. " +
                        "No se garantiza FPS ni RAM. ¿Continuar?", "Continuar", "Cancelar")) return;
                if (!EditorUtility.DisplayDialog("Importar plano LevelForge",
                    $"¿Crear una habitación con {data.pieces.Count} piezas guardadas? Las existentes se conservan.",
                    "Crear habitación", "Cancelar")) return;
                RestoreBlueprint(data);
            }
            catch (System.IO.InvalidDataException ex)
            {
                Debug.LogWarning("LevelForge: plano no válido rechazado: " + ex.Message);
                EditorUtility.DisplayDialog("Plano LevelForge no válido", ex.Message, "Aceptar");
            }
            catch (System.ArgumentException ex)
            {
                Debug.LogWarning("LevelForge: JSON incorrecto rechazado: " + ex.Message);
                EditorUtility.DisplayDialog("Plano LevelForge no válido", "El archivo seleccionado no es JSON válido. " + ex.Message, "Aceptar");
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("Error al importar plano", ex.Message, "Aceptar");
            }
        }

        private void RestoreBlueprint(LevelForgeBlueprintData data)
        {
            FinishBrushStroke();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("LevelForge - Import blueprint");
            GameObject root = null;
            LevelForgeRoom room = null;
            int missingPrefabs = 0;
            try
            {
                root = new GameObject("LevelForge_ImportedRoom");
                Undo.RegisterCreatedObjectUndo(root, "LevelForge - Create imported room");
                room = Undo.AddComponent<LevelForgeRoom>(root);
                room.width = data.width; room.depth = data.depth;
                room.cellSize = data.cellSize; room.wallHeight = data.wallHeight;
                room.hasEntrance = data.hasEntrance; room.useRealDoorway = data.useRealDoorway;
                room.floorMode = data.generationConfigVersion > 0 ? data.floorMode : LevelForgeFloorMode.ModularTiles;
                room.colliderPolicy = data.generationConfigVersion > 0 ? data.colliderPolicy : LevelForgeColliderPolicy.All;
                room.excludedColliderMode = data.generationConfigVersion >= 2 ?
                    data.excludedColliderMode : LevelForgeExcludedColliderMode.DisableComponents;
                room.entranceSide = data.entranceConfigVersion > 0 ? data.entranceSide : LevelForgeEntranceSide.Front;
                room.entranceIndex = data.entranceConfigVersion > 0 ? data.entranceIndex : -1;
                SceneView view = SceneView.lastActiveSceneView;
                Vector3 pivot = view ? view.pivot : Vector3.zero;
                root.transform.position = new Vector3(pivot.x, 0f, pivot.z);
                EnsureGroups(room);
                if (room.floorMode == LevelForgeFloorMode.UnifiedSlab && data.hasUnifiedFloorGeometry)
                {
                    CreateUnifiedFloor(room);
                    LevelForgeUnifiedFloor slab = room.GetComponentInChildren<LevelForgeUnifiedFloor>(true);
                    if (slab)
                    {
                        slab.transform.localPosition = data.unifiedFloorPosition;
                        slab.transform.localRotation = data.unifiedFloorRotation;
                        slab.transform.localScale = data.unifiedFloorScale;
                    }
                }
                foreach (LevelForgeBlueprintPiece saved in data.pieces)
                {
                    GameObject source = null;
                    if (!string.IsNullOrEmpty(saved.prefabGuid))
                    {
                        string asset = AssetDatabase.GUIDToAssetPath(saved.prefabGuid);
                        source = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
                        if (!source) missingPrefabs++;
                    }
                    bool missingSource = !string.IsNullOrEmpty(saved.prefabGuid) && !source;
                    // For missing doorframe prefabs, prefer an actual opening over a solid blocking cube.
                    bool openFrame = (saved.isOpenDoorFrame ||
                        (missingSource && saved.pieceType == LevelForgePieceType.Door && data.useRealDoorway)) && source == null;
                    GameObject piece = CreatePiece(room, saved.pieceType,
                        saved.x, saved.z, Vector3.up * (saved.layer * room.wallHeight), 0f, openFrame, source, true, saved.layer);
                    if (!piece) continue;
                    if (missingSource)
                    {
                        // Keep the generated primitive's correctly sized scale and vertical pivot.
                        // Only preserve the horizontal placement and orientation from the old prefab.
                        Vector3 pos = piece.transform.localPosition;
                        pos.x = saved.localPosition.x;
                        pos.z = saved.localPosition.z;
                        if (saved.layer > 0) pos.y = saved.localPosition.y;
                        piece.transform.localPosition = pos;
                        piece.transform.localRotation = saved.localRotation;
                        LevelForgePiece marker = piece.GetComponent<LevelForgePiece>();
                        marker.usedMissingPrefabFallback = true;
                        marker.missingPrefabGuid = saved.prefabGuid;
                        EditorUtility.SetDirty(marker);
                    }
                    else
                    {
                        piece.transform.localPosition = saved.localPosition;
                        piece.transform.localRotation = saved.localRotation;
                        piece.transform.localScale = saved.localScale;
                    }
                }
                if (data.hasAppearance)
                {
                    LevelForgeStyleUtility.Apply(room, data.themePreset, new[]
                    {
                        data.floorColor, data.wallColor, data.doorColor, data.propColor
                    }, data.includePrefabInstances);
                }
            }
            catch
            {
                // Import failures must not leave a partially reconstructed room in the scene.
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            Undo.CollapseUndoOperations(group);
            currentRoom = room;
            paintMode = false;
            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(root.scene);
            RefreshRoomPanel();
            RefreshPaintingButton();
            RefreshRoomList();
            RunValidation();
            UpdateStatus(missingPrefabs == 0 ? "Plano cargado en una nueva habitación."
                : $"Plano importado. {missingPrefabs} referencias ausentes usan primitivas de respaldo.");
            SceneView.RepaintAll();
        }

        private void GenerateRoom()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            roomWidth = Mathf.Clamp(roomWidth, 3, LevelForgeGenerationLimits.MaxDimension);
            roomDepth = Mathf.Clamp(roomDepth, 3, LevelForgeGenerationLimits.MaxDimension);
            cellSize = Mathf.Clamp(cellSize, 0.5f, 50f);
            wallHeight = Mathf.Clamp(wallHeight, 1f, 50f);
            float effectiveCellSize = EffectiveCellSize();
            long cells = (long)roomWidth * roomDepth;
            LevelForgeBuildEstimate complexity = CalculateBuildEstimate();
            long piecesToCreate = complexity.RootPieces;
            if (!IsFinite(effectiveCellSize) || effectiveCellSize <= 0f ||
                effectiveCellSize > LevelForgeGenerationLimits.MaxCellSize)
            {
                EditorUtility.DisplayDialog("LevelForge - Escala no válida", "Tamaño efectivo de celda no válido.", "Aceptar");
                return;
            }
            if (floorMode == LevelForgeFloorMode.UnifiedSlab && floorPrefab)
            {
                EditorUtility.DisplayDialog("LevelForge - Losa unificada",
                    "La losa unificada es una pieza nativa y no conserva la geometría ni " +
                    "los materiales del prefab de piso. Vacía ese campo " +
                    "o usa piso modular. No se creó nada.", "Aceptar");
                return;
            }
            if (piecesToCreate > LevelForgeGenerationLimits.MaxBuildObjects ||
                complexity.SceneGameObjects > LevelForgeGenerationLimits.MaxEstimatedSceneObjects)
            {
                EditorUtility.DisplayDialog("LevelForge - Límite de seguridad",
                    $"Estimación: {piecesToCreate:N0} piezas raíz y " +
                    $"{complexity.SceneGameObjects:N0} GameObjects (incluidos los hijos). " +
                    $"Límites: {LevelForgeGenerationLimits.MaxBuildObjects:N0} piezas raíz y " +
                    $"{LevelForgeGenerationLimits.MaxEstimatedSceneObjects:N0} GameObjects estimados. " +
                    "Usa losa unificada, reduce dimensiones o simplifica prefabs. No se generó nada.", "Aceptar");
                return;
            }
            if (excludedColliderMode == LevelForgeExcludedColliderMode.RemoveComponents &&
                WillUnpackExcludedPrefabCopies() &&
                !EditorUtility.DisplayDialog("LevelForge - Eliminar colliders de copias",
                    "Se desvincularán las copias de prefabs afectadas (también los anidados) " +
                    "para eliminar colliders excluidos. " +
                    "Se conserva el GUID de origen para restaurar desde JSON.\n\n" +
                    "Los assets originales no cambian. Las copias dejan de recibir " +
                    "actualizaciones del prefab. ¿Continuar?", "Desvincular copias", "Cancelar")) return;
            if ((piecesToCreate >= LevelForgeGenerationLimits.WarnBuildObjects ||
                complexity.SceneGameObjects >= LevelForgeGenerationLimits.WarnEstimatedSceneObjects ||
                cells >= 10000L || roomWidth * effectiveCellSize > 10000f ||
                roomDepth * effectiveCellSize > 10000f) &&
                !EditorUtility.DisplayDialog("LevelForge - Habitación grande",
                    $"Cuadrícula: {roomWidth} × {roomDepth} = {cells:N0} celdas. " +
                    $"Celda efectiva: {effectiveCellSize:0.###} unidades Unity. " +
                    $"Dimensiones: {roomWidth * effectiveCellSize:0.##} × " +
                    $"{roomDepth * effectiveCellSize:0.##} unidades.\n" +
                    $"Piezas raíz: {piecesToCreate:N0}; " +
                    $"GameObjects (con hijos): {complexity.SceneGameObjects:N0}.\n" +
                    $"Geometría visible: {(complexity.IncompleteTriangleEstimate ? "al menos " : "aprox. ")}" +
                    $"{complexity.Triangles:N0} triángulos; " +
                    $"hasta {complexity.EligibleColliderComponents:N0} colliders previstos.\n\n" +
                    "La carga real depende de los prefabs, efectos y equipo. " +
                    "El Editor podría bloquearse o consumir mucha memoria. ¿Continuar?", "Generar", "Cancelar")) return;

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("LevelForge - Generate modular room");

            GameObject root = new GameObject("LevelForge_Room");
            Undo.RegisterCreatedObjectUndo(root, "LevelForge - Create room");
            LevelForgeRoom room = Undo.AddComponent<LevelForgeRoom>(root);
            room.width = roomWidth;
            room.depth = roomDepth;
            room.cellSize = effectiveCellSize;
            room.wallHeight = wallHeight;
            room.floorMode = floorMode;
            room.colliderPolicy = colliderPolicy;
            room.excludedColliderMode = excludedColliderMode;
            room.hasEntrance = makeEntrance;
            room.useRealDoorway = useRealDoorway;
            room.entranceSide = entranceSide;
            room.entranceIndex = ResolveEntranceIndex(entranceSide, entranceIndex, room);

            SceneView view = SceneView.lastActiveSceneView;
            Vector3 pivot = view ? view.pivot : Vector3.zero;
            root.transform.position = new Vector3(pivot.x, 0f, pivot.z);

            // Large jobs can be cancelled; a cancelled/failed job must not leave a partial room.
            int generated = 0;
            bool showProgress = piecesToCreate >= LevelForgeGenerationLimits.WarnBuildObjects;
            try
            {
                EnsureGroups(room);
                if (room.floorMode == LevelForgeFloorMode.UnifiedSlab)
                {
                    CreateUnifiedFloor(room);
                    generated++;
                }
                else
                {
                    for (int z = 0; z < room.depth; z++)
                    {
                        for (int x = 0; x < room.width; x++)
                        {
                            CreatePiece(room, LevelForgePieceType.Floor, x, z, Vector3.zero, 0f, false);
                            if (showProgress && ++generated % 50 == 0)
                                CheckBuildCancellation(generated, piecesToCreate);
                        }
                    }
                }
                // Perimeter structures live on the outside edges of floor cells.
                for (int x = 0; x < room.width; x++)
                {
                    CreateEdgePiece(room, LevelForgeEntranceSide.Front, x);
                    CreateEdgePiece(room, LevelForgeEntranceSide.Back, x);
                    generated += 2;
                    if (showProgress && generated % 50 == 0)
                        CheckBuildCancellation(generated, piecesToCreate);
                }
                for (int z = 0; z < room.depth; z++)
                {
                    CreateEdgePiece(room, LevelForgeEntranceSide.Left, z);
                    CreateEdgePiece(room, LevelForgeEntranceSide.Right, z);
                    generated += 2;
                    if (showProgress && generated % 50 == 0)
                        CheckBuildCancellation(generated, piecesToCreate);
                }
            }
            catch (System.OperationCanceledException)
            {
                Undo.RevertAllDownToGroup(undoGroup);
                UpdateStatus("Generación cancelada. Habitación parcial revertida.");
                return;
            }
            catch (System.Exception ex)
            {
                Undo.RevertAllDownToGroup(undoGroup);
                Debug.LogException(ex);
                EditorUtility.DisplayDialog("LevelForge - Error de generación",
                    "Se revirtió la habitación parcial. Consulta Console. " +
                    ex.Message, "Aceptar");
                return;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            Undo.CollapseUndoOperations(undoGroup);
            currentRoom = room;
            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(root.scene);
            SceneView.RepaintAll();
            RefreshRoomPanel();
            RefreshRoomList();
            UpdateStatus($"Habitación generada: {roomWidth} × {roomDepth}, " +
                $"piso={LevelForgeUi.Name(floorMode)}, colisiones={LevelForgeUi.Name(colliderPolicy)}, celda={effectiveCellSize:0.###} u. " +
                (HasCustomPrefabSizingRisk(room)
                    ? " NOTA: los prefabs externos conservan escala; revisa dimensiones y pivotes." : ""));
            Repaint();
        }

        private static void CheckBuildCancellation(int created, long total)
        {
            if (EditorUtility.DisplayCancelableProgressBar("LevelForge - Generando habitación",
                $"{created:N0} de aprox. {total:N0} piezas. Cancela para revertir la generación parcial.",
                Mathf.Clamp01((float)created / total)))
                throw new System.OperationCanceledException("Generación LevelForge cancelada por el usuario.");
        }

        private int strokeUndoGroup = -1;

        private void FinishBrushStroke()
        {
            if (strokeUndoGroup < 0) return;
            Undo.CollapseUndoOperations(strokeUndoGroup);
            strokeUndoGroup = -1;
            cellsThisStroke.Clear();
        }

        private void OnSceneGUI(SceneView view)
        {
            if (!paintMode || !currentRoom || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            Event e = Event.current;
            if (e == null) return;
            if (e.type == EventType.MouseUp && e.button == 0 && strokeUndoGroup >= 0)
            {
                FinishBrushStroke(); e.Use(); return;
            }
            if (e.alt || e.control || e.shift || e.command || Tools.viewToolActive)
            {
                hoveredErasePiece = null;
                return;
            }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.R && brush != Brush.Erase)
            {
                TurnPaint(1); e.Use(); return;
            }
            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (brush == Brush.Erase && eraseMode == EraseMode.SmartPiece)
            {
                HandleSmartErase(view, e, control);
                return;
            }
            if (e.type == EventType.MouseMove || e.type == EventType.MouseLeaveWindow) view.Repaint();
            if (!TryGetCell(e.mousePosition, out Vector2Int cell)) return;
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (e.type == EventType.Repaint && showPaintPreview)
            {
                Matrix4x4 oldMatrix = Handles.matrix;
                Color oldColor = Handles.color;
                try
                {
                    Handles.matrix = currentRoom.transform.localToWorldMatrix;
                    Handles.color = brush == Brush.Erase ? new Color(1f, 0.23f, 0.23f, 0.95f)
                        : new Color(0.12f, 1f, 0.70f, 0.95f);
                    float size = currentRoom.cellSize;
                    Vector3 center = CellCenter(cell) + Vector3.up * (LayerHeight + 0.06f);
                    Handles.DrawWireCube(center, new Vector3(size, 0.02f, size));
                    if (brush != Brush.Erase)
                    {
                        GetPaintPlacement(out Vector3 offset, out float yaw);
                        Vector3 anchor = center + offset;
                        anchor.y = PaintHeight + 0.06f;
                        Vector3 axis = BrushRotation(yaw) * Vector3.right;
                        Vector3 front = BrushRotation(yaw) * Vector3.forward;
                        Handles.DrawLine(anchor - axis * size * 0.45f, anchor + axis * size * 0.45f);
                        Handles.DrawLine(anchor, anchor + front * size * 0.30f);
                        Handles.Label(anchor + Vector3.up * 0.10f, yaw.ToString("0") + "°");
                    }
                }
                finally { Handles.matrix = oldMatrix; Handles.color = oldColor; }
            }
            if (e.type == EventType.Repaint && showPaintGhost && brush != Brush.Erase &&
                EditorWindow.mouseOverWindow == view)
                DrawPaintGhost(cell);
            if (e.type == EventType.MouseDown && e.button == 0 && HandleUtility.nearestControl == control)
            {
                FinishBrushStroke();
                Undo.IncrementCurrentGroup();
                strokeUndoGroup = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName("LevelForge - Paint brush stroke");
                cellsThisStroke.Clear();
                ApplyBrush(cell);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && e.button == 0 && strokeUndoGroup >= 0)
            {
                ApplyBrush(cell); e.Use();
            }
        }

        // Editor-only geometry overlay. Never instantiate, register Undo, or change assets.
        // Keep expensive external meshes bounded; their fallback is a transparent bounds box.
        private const int GhostTriangleBudget = 480;
        private static readonly Color GhostFill = new Color(0.16f, 0.95f, 0.72f, 0.12f);
        private static readonly Color GhostOutline = new Color(0.16f, 0.95f, 0.72f, 0.82f);
        private static readonly Vector3[] GhostTriangle = new Vector3[3];
        private static readonly int[,] GhostBoxFaces = { {0,1,3,2}, {4,6,7,5}, {0,4,5,1},
            {2,3,7,6}, {0,2,6,4}, {1,5,7,3} };

        private void DrawPaintGhost(Vector2Int cell)
        {
            if (brush == Brush.Floor && ActivePaintLayer == 0 && currentRoom.floorMode == LevelForgeFloorMode.UnifiedSlab) return;
            LevelForgePieceType type = ToPieceType(brush);
            GameObject prefab = useSpecificPaintPrefab ? specificPaintPrefab : GetPrefab(type);
            bool usePrefab = prefab && PrefabUtility.IsPartOfPrefabAsset(prefab);
            if (useSpecificPaintPrefab && !usePrefab) return;
            bool openFrame = type == LevelForgePieceType.Door && useRealDoorway && !usePrefab;
            GetPaintPlacement(out Vector3 offset, out float yaw);
            CalculatePiecePlacement(currentRoom, type, cell.x, cell.y, offset, usePrefab, openFrame,
                out Vector3 local, out Vector3 primitiveScale);
            Vector3 scale = usePrefab ? prefab.transform.localScale : (openFrame ? Vector3.one : primitiveScale);
            if (usePrefab && IsSamplePrefab(prefab, type))
                scale = Vector3.Scale(scale, SamplePrefabScale(type, currentRoom));
            Transform parent = currentRoom.transform.Find(GroupFor(type));
            Matrix4x4 root = (parent ? parent.localToWorldMatrix : currentRoom.transform.localToWorldMatrix) *
                Matrix4x4.TRS(local, BrushRotation(yaw), scale);
            Matrix4x4 oldMatrix = Handles.matrix;
            Color oldColor = Handles.color;
            var oldZTest = Handles.zTest;
            try
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.LessEqual;
                Handles.matrix = root;
                if (usePrefab)
                {
                    int budget = GhostTriangleBudget;
                    int count = 0;
                    foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (!filter || !filter.sharedMesh) continue;
                        MeshRenderer renderer = filter.GetComponent<MeshRenderer>();
                        if (!renderer || !renderer.enabled) continue;
                        bool visible = true;
                        for (Transform t = filter.transform; t; t = t.parent)
                        {
                            if (!t.gameObject.activeSelf) { visible = false; break; }
                            if (t == prefab.transform) break;
                        }
                        if (!visible) continue;
                        Matrix4x4 child = Matrix4x4.identity;
                        for (Transform t = filter.transform; t && t != prefab.transform; t = t.parent)
                            child = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * child;
                        Handles.matrix = root * child;
                        DrawGhostMesh(filter.sharedMesh, ref budget);
                        if (++count >= 128) break;
                    }
                    if (count == 0)
                    {
                        Handles.matrix = root;
                        Handles.color = GhostOutline;
                        Handles.Label(Vector3.zero, "Sin malla compatible para previsualizar");
                    }
                }
                else if (openFrame)
                {
                    float s = currentRoom.cellSize, h = currentRoom.wallHeight;
                    float passage = s * 0.70f, passageH = h * 0.76f;
                    float post = (s - passage) * 0.5f, dx = passage * 0.5f + post * 0.5f;
                    float depth = Mathf.Max(0.12f, s * 0.12f);
                    DrawGhostBox(new Vector3(-dx, h * 0.5f, 0), new Vector3(post, h, depth));
                    DrawGhostBox(new Vector3(dx, h * 0.5f, 0), new Vector3(post, h, depth));
                    DrawGhostBox(new Vector3(0, (h + passageH) * 0.5f, 0), new Vector3(passage, h - passageH, depth));
                }
                else if (type == LevelForgePieceType.Prop)
                {
                    Handles.color = GhostFill;
                    Handles.DrawSolidDisc(Vector3.zero, Vector3.up, 0.5f);
                    Handles.color = GhostOutline;
                    Handles.DrawWireDisc(Vector3.zero, Vector3.up, 0.5f);
                    Handles.DrawWireDisc(Vector3.zero, Vector3.right, 0.5f);
                    Handles.DrawWireDisc(Vector3.zero, Vector3.forward, 0.5f);
                }
                else DrawGhostBox(Vector3.zero, Vector3.one);
            }
            finally
            {
                Handles.matrix = oldMatrix;
                Handles.color = oldColor;
                Handles.zTest = oldZTest;
            }
        }

        private static void DrawGhostMesh(Mesh mesh, ref int budget)
        {
            if (!mesh.isReadable || mesh.vertexCount > 6000)
            {
                DrawGhostBox(mesh.bounds.center, mesh.bounds.size);
                return;
            }
            long indexCount = 0;
            bool trianglesOnly = true;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                indexCount += mesh.GetIndexCount(i);
                if (mesh.GetTopology(i) != MeshTopology.Triangles) trianglesOnly = false;
            }
            if (!trianglesOnly || indexCount == 0 || indexCount / 3 > budget)
            {
                DrawGhostBox(mesh.bounds.center, mesh.bounds.size);
                return;
            }
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            if (triangles.Length / 3 > budget) { DrawGhostBox(mesh.bounds.center, mesh.bounds.size); return; }
            Handles.color = GhostFill;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                GhostTriangle[0] = vertices[triangles[i]];
                GhostTriangle[1] = vertices[triangles[i + 1]];
                GhostTriangle[2] = vertices[triangles[i + 2]];
                Handles.DrawAAConvexPolygon(GhostTriangle);
            }
            budget -= triangles.Length / 3;
            // Bounds outline per mesh part; does not add physical colliders or scene objects.
            Handles.color = GhostOutline;
            Handles.DrawWireCube(mesh.bounds.center, mesh.bounds.size);
        }

        private static void DrawGhostBox(Vector3 center, Vector3 size)
        {
            Vector3[] corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = center + Vector3.Scale(size * 0.5f, new Vector3(
                    (i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
            Handles.color = GhostFill;
            for (int i = 0; i < 6; i++)
                Handles.DrawAAConvexPolygon(corners[GhostBoxFaces[i,0]], corners[GhostBoxFaces[i,1]],
                    corners[GhostBoxFaces[i,2]], corners[GhostBoxFaces[i,3]]);
            Handles.color = GhostOutline;
            Handles.DrawWireCube(center, size);
        }

        private LevelForgePiece PickErasePiece(Vector2 mousePosition)
        {
            // Editor geometry picking, not physics raycasts: works with visual meshes even
            // when collider policy removes every collider. Never invoke during Repaint.
            GameObject hit = HandleUtility.PickGameObject(mousePosition, false);
            if (!hit) return null;
            LevelForgePiece piece = hit.GetComponentInParent<LevelForgePiece>();
            if (!piece || piece.GetComponentInParent<LevelForgeRoom>() != currentRoom ||
                !MatchesEraseFilter(piece.pieceType) || (!paint3D && piece.gridLayer != 0) ||
                (currentRoom.floorMode == LevelForgeFloorMode.UnifiedSlab && piece.pieceType == LevelForgePieceType.Floor && piece.gridLayer == 0)) return null;
            return piece;
        }

        private void HandleSmartErase(SceneView view, Event e, int control)
        {
            if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(control);
            if (e.type == EventType.MouseMove)
            {
                hoveredErasePiece = PickErasePiece(e.mousePosition);
                view.Repaint();
            }
            if (e.type == EventType.Repaint && showPaintPreview && hoveredErasePiece)
            {
                Color old = Handles.color;
                Matrix4x4 matrix = Handles.matrix;
                try
                {
                    Handles.color = new Color(1f, 0.23f, 0.23f, 1f);
                    Handles.matrix = Matrix4x4.identity;
                    bool found = false;
                    Bounds bounds = default;
                    foreach (Renderer renderer in hoveredErasePiece.GetComponentsInChildren<Renderer>())
                    {
                        if (!renderer || !renderer.enabled) continue;
                        if (!found) { bounds = renderer.bounds; found = true; }
                        else bounds.Encapsulate(renderer.bounds);
                    }
                    if (found) Handles.DrawWireCube(bounds.center, bounds.size);
                    Handles.Label(found ? bounds.center : hoveredErasePiece.transform.position,
                        "Borrar: " + hoveredErasePiece.name);
                }
                finally { Handles.color = old; Handles.matrix = matrix; }
            }
            if (e.type != EventType.MouseDown || e.button != 0 || HandleUtility.nearestControl != control) return;
            FinishBrushStroke();
            LevelForgePiece target = PickErasePiece(e.mousePosition);
            hoveredErasePiece = null;
            if (target)
            {
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName("LevelForge - Smart erase piece");
                string name = target.name;
                Undo.DestroyObjectImmediate(target.gameObject);
                Undo.CollapseUndoOperations(group);
                CompletePaintChange("Borrada una pieza: " + name + ".");
            }
            else UpdateStatus("Sin pieza visible compatible con el filtro en la sala activa. La losa unificada se conserva.");
            e.Use();
        }

        private Vector3 CellCenter(Vector2Int cell)
        {
            float size = currentRoom.cellSize;
            return new Vector3((cell.x + 0.5f) * size, 0f, (cell.y + 0.5f) * size);
        }

        private void GetPaintPlacement(out Vector3 offset, out float yaw)
        {
            offset = Vector3.up * PaintHeight;
            yaw = 90f * (int)paintRotation;
            if (brush != Brush.Wall && brush != Brush.Door) return;
            float half = currentRoom.cellSize * 0.5f;
            switch (paintAnchor)
            {
                case PaintAnchor.EdgeFront: offset.z = -half; break;
                case PaintAnchor.EdgeBack: offset.z = half; break;
                case PaintAnchor.EdgeLeft: offset.x = -half; yaw += 90f; break;
                case PaintAnchor.EdgeRight: offset.x = half; yaw += 90f; break;
            }
            yaw = Mathf.Repeat(yaw, 360f);
        }

        private bool TryGetCell(Vector2 mousePosition, out Vector2Int cell)
        {
            cell = default;
            if (!currentRoom) return false;
            Ray ray = HandleUtility.GUIPointToWorldRay(mousePosition);
            Plane plane = new Plane(currentRoom.transform.up, currentRoom.transform.TransformPoint(Vector3.up * LayerHeight));
            if (!plane.Raycast(ray, out float distance)) return false;
            Vector3 point = currentRoom.transform.InverseTransformPoint(ray.GetPoint(distance));
            float size = currentRoom.cellSize;
            int x = Mathf.FloorToInt(point.x / size);
            int z = Mathf.FloorToInt(point.z / size);
            if (x < 0 || z < 0 || x >= currentRoom.width || z >= currentRoom.depth) return false;
            cell = new Vector2Int(x, z);
            return true;
        }

        private void ApplyBrush(Vector2Int cell)
        {
            if (!currentRoom || !cellsThisStroke.Add(cell)) return;
            bool erasing = brush == Brush.Erase;
            bool unified = ActivePaintLayer == 0 && currentRoom.floorMode == LevelForgeFloorMode.UnifiedSlab;
            // Everything may erase structures and props even when a unified slab exists.
            // The slab is not a LevelForgePiece and is never removed by this brush.
            if (unified && (brush == Brush.Floor || (erasing && eraseFilter == EraseFilter.FloorsOnly)))
            {
                UpdateStatus("La losa unificada no admite edición por celda. Usa piso modular para crear huecos.");
                return;
            }
            if (!erasing && useSpecificPaintPrefab &&
                (!specificPaintPrefab || !PrefabUtility.IsPartOfPrefabAsset(specificPaintPrefab)))
            {
                UpdateStatus("Pintura cancelada: elige un prefab válido. No se modificaron piezas.");
                return;
            }
            GetPaintPlacement(out Vector3 offset, out float yaw);
            Vector3 anchor = CellCenter(cell) + offset;
            bool structure = brush == Brush.Wall || brush == Brush.Door;
            Vector2Int owner = cell;
            // A shared edge has a canonical owning cell, even when painted from the other side.
            // Preserve legacy perimeter ownership and avoid duplicating the same edge.
            if (structure)
            {
                if (paintAnchor == PaintAnchor.EdgeFront && cell.y > 0) owner.y--;
                if (paintAnchor == PaintAnchor.EdgeLeft && cell.x > 0) owner.x--;
            }
            var toRemove = new List<LevelForgePiece>();
            foreach (LevelForgePiece piece in currentRoom.GetComponentsInChildren<LevelForgePiece>(true))
            {
                if (!piece || piece.GetComponentInParent<LevelForgeRoom>() != currentRoom || piece.gridLayer != ActivePaintLayer) continue;
                if (erasing)
                {
                    if (piece.gridCell == cell && MatchesEraseFilter(piece.pieceType) &&
                        !(unified && piece.pieceType == LevelForgePieceType.Floor)) toRemove.Add(piece);
                }
                else if (IsSameLayer(piece.pieceType, ToPieceType(brush)))
                {
                    if (structure)
                    {
                        Vector3 local = currentRoom.transform.InverseTransformPoint(piece.transform.position);
                        float epsilon = Mathf.Max(0.001f, currentRoom.cellSize * 0.02f);
                        // Replace only the structure at the chosen position, not all structures in the cell.
                        if (Mathf.Abs(local.x - anchor.x) <= epsilon && Mathf.Abs(local.z - anchor.z) <= epsilon)
                            toRemove.Add(piece);
                    }
                    else if (piece.gridCell == cell) toRemove.Add(piece);
                }
            }
            try
            {
                if (!erasing)
                {
                    // Create first; never delete the previous pieces on a failed creation.
                    GameObject created = CreatePiece(currentRoom, ToPieceType(brush), owner.x, owner.y,
                        anchor - CellCenter(owner), yaw, brush == Brush.Door && useRealDoorway,
                        useSpecificPaintPrefab ? specificPaintPrefab : null, useSpecificPaintPrefab, ActivePaintLayer, BrushRotation(yaw));
                    if (!created) throw new System.InvalidOperationException("No se pudo crear la pieza.");
                }
                foreach (LevelForgePiece piece in toRemove) if (piece) Undo.DestroyObjectImmediate(piece.gameObject);
                if (!erasing || toRemove.Count > 0)
                    CompletePaintChange(erasing
                        ? $"Borradas {toRemove.Count} piezas ({LevelForgeUi.Name(eraseFilter)}) en ({cell.x}, {cell.y})." + (unified ? " Losa conservada." : "")
                        : $"{LevelForgeUi.Name(brush)} colocado en ({cell.x}, {cell.y}) · {yaw:0}°" +
                          (useSpecificPaintPrefab ? " · " + specificPaintPrefab.name : "") + (paint3D ? $" · capa {ActivePaintLayer}" : ""));
                else UpdateStatus($"No hay piezas de {LevelForgeUi.Name(eraseFilter)} en ({cell.x}, {cell.y})." + (unified ? " Losa conservada." : ""));
            }
            catch (System.Exception ex)
            {
                int failedGroup = strokeUndoGroup;
                strokeUndoGroup = -1;
                cellsThisStroke.Clear();
                if (failedGroup >= 0) Undo.RevertAllDownToGroup(failedGroup);
                Debug.LogException(ex);
                UpdateStatus("Pintura cancelada y trazo revertido: " + ex.Message);
                SceneView.RepaintAll();
            }
        }

        private void CompletePaintChange(string message)
        {
            EditorSceneManager.MarkSceneDirty(currentRoom.gameObject.scene);
            SceneView.RepaintAll();
            RefreshRoomPanel();
            UpdateStatus(message);
        }

        // --- v0.5 appearance / name / entrance utilities ---
        private void SetThemeColor(int index, Color value)
        {
            switch (index)
            {
                case 0: themeFloor = value; break;
                case 1: themeWall = value; break;
                case 2: themeDoor = value; break;
                case 3: themeProp = value; break;
            }
        }

        private void UsePresetColors(LevelForgeThemePreset chosen)
        {
            Color[] colors = LevelForgeStyleUtility.PresetColors(chosen);
            for (int i = 0; i < colors.Length; i++)
            {
                SetThemeColor(i, colors[i]);
                if (themeColorFields != null && themeColorFields[i] != null)
                    themeColorFields[i].SetValueWithoutNotify(colors[i]);
            }
        }

        private void RefreshSavedPaletteChoices(string preferredName = null)
        {
            if (savedPaletteField == null) return;
            string previous = preferredName ?? savedPaletteField.value;
            List<string> options = new List<string> { EmptyPaletteOption };
            LevelForgePaletteLibrary library = LevelForgePaletteLibrary.Load();
            if (library != null) options.AddRange(library.Names());
            savedPaletteField.choices = options;
            savedPaletteField.SetValueWithoutNotify(options.Contains(previous) ? previous : EmptyPaletteOption);
        }

        private void SaveCurrentPalette()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            { UpdateStatus("Sal de Play Mode antes de guardar una paleta."); return; }
            string name = paletteNameField != null ? paletteNameField.value.Trim() : "";
            if (name.Length == 0 || name.Length > 48)
            { UpdateStatus("El nombre debe tener entre 1 y 48 caracteres."); return; }
            try
            {
                LevelForgePaletteLibrary library = LevelForgePaletteLibrary.Load();
                if (library != null && library.Find(name) != null &&
                    !EditorUtility.DisplayDialog("¿Sobrescribir paleta?",
                        "Ya existe una paleta llamada '" + name + "'. ¿Reemplazar sus cuatro colores?",
                        "Sobrescribir", "Cancelar")) return;

                if (library == null) library = LevelForgePaletteLibrary.LoadOrCreate();
                library.SaveNamedPalette(name, themeFloor, themeWall, themeDoor, themeProp);
                RefreshSavedPaletteChoices(name);
                UpdateStatus("Paleta guardada: '" + name + "'. No se modificaron habitaciones ni prefabs.");
            }
            catch (System.Exception ex)
            {
                Debug.LogError("LevelForge: error al guardar paleta: " + ex);
                UpdateStatus("Error al guardar paleta: " + ex.Message);
            }
        }

        private void LoadSelectedPalette()
        {
            string name = savedPaletteField != null ? savedPaletteField.value : null;
            LevelForgePaletteLibrary library = LevelForgePaletteLibrary.Load();
            LevelForgeSavedPalette saved = library != null ? library.Find(name) : null;
            if (saved == null)
            { UpdateStatus("Selecciona una paleta guardada."); return; }

            Color[] colors = { saved.floor, saved.wall, saved.door, saved.prop };
            for (int i = 0; i < colors.Length; i++)
            {
                SetThemeColor(i, colors[i]);
                if (themeColorFields != null && themeColorFields[i] != null)
                    themeColorFields[i].SetValueWithoutNotify(colors[i]);
            }
            selectedTheme = LevelForgeThemePreset.Custom;
            if (themeField != null) themeField.SetValueWithoutNotify(selectedTheme);
            if (paletteNameField != null) paletteNameField.SetValueWithoutNotify(saved.name);
            UpdateStatus("Paleta cargada: '" + saved.name + "'. Pulsa APLICAR COLORES para recolorear la habitación.");
        }

        private void DeleteSelectedPalette()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            { UpdateStatus("Sal de Play Mode antes de eliminar una paleta."); return; }
            string name = savedPaletteField != null ? savedPaletteField.value : null;
            LevelForgePaletteLibrary library = LevelForgePaletteLibrary.Load();
            if (library == null || library.Find(name) == null)
            { UpdateStatus("Selecciona una paleta para eliminar."); return; }
            if (!EditorUtility.DisplayDialog("¿Eliminar paleta guardada?",
                "¿Eliminar la paleta '" + name + "' de la biblioteca? " +
                "No se modifica ninguna habitación ni prefab.", "Eliminar", "Cancelar")) return;
            try
            {
                library.RemoveNamedPalette(name);
                RefreshSavedPaletteChoices();
                UpdateStatus("Paleta eliminada: '" + name + "'. Los colores de las habitaciones no cambian.");
            }
            catch (System.Exception ex)
            {
                Debug.LogError("LevelForge: error al eliminar paleta: " + ex);
                UpdateStatus("Error al eliminar paleta: " + ex.Message);
            }
        }

        private void ApplyRoomTheme()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !currentRoom)
            { UpdateStatus("Selecciona una habitación fuera de Play Mode antes de aplicar colores."); return; }
            FinishBrushStroke();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("LevelForge - Apply room theme");
            LevelForgeStyleUtility.Apply(currentRoom, selectedTheme,
                new[] { themeFloor, themeWall, themeDoor, themeProp }, stylePrefabInstances);
            Undo.CollapseUndoOperations(group);
            RefreshRoomPanel();
            UpdateStatus("Colores aplicados. Los prefabs originales siguen intactos.");
            SceneView.RepaintAll();
        }

        private void RestoreOriginalMaterials()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !currentRoom)
            { UpdateStatus("Selecciona una habitación activa."); return; }
            if (!EditorUtility.DisplayDialog("Restaurar materiales",
                "¿Restaurar los materiales originales de prefabs y primitivas de esta habitación?",
                "Restaurar", "Cancelar")) return;
            FinishBrushStroke();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("LevelForge - Restore original materials");
            LevelForgeStyleUtility.Reset(currentRoom);
            Undo.CollapseUndoOperations(group);
            RefreshRoomPanel();
            UpdateStatus("Materiales originales restaurados.");
            SceneView.RepaintAll();
        }

        private void RenameRoom()
        {
            if (!currentRoom || EditorApplication.isPlayingOrWillChangePlaymode) return;
            string newName = renameField != null ? renameField.value.Trim() : "";
            if (string.IsNullOrEmpty(newName)) { UpdateStatus("El nombre de la habitación no puede estar vacío."); return; }
            Undo.RecordObject(currentRoom.gameObject, "LevelForge - Rename room");
            currentRoom.gameObject.name = newName;
            EditorSceneManager.MarkSceneDirty(currentRoom.gameObject.scene);
            RefreshRoomList();
            UpdateStatus("Habitación renombrada a " + newName + ".");
        }

        private static int ResolveEntranceIndex(LevelForgeEntranceSide side, int index, LevelForgeRoom room)
        {
            int length = (side == LevelForgeEntranceSide.Front || side == LevelForgeEntranceSide.Back)
                ? room.width : room.depth;
            return index < 0 ? length / 2 : Mathf.Clamp(index, 0, length - 1);
        }

        private static void EdgeData(LevelForgeRoom room, LevelForgeEntranceSide side, int index,
            out int x, out int z, out Vector3 offset, out float yaw)
        {
            x = 0; z = 0; offset = Vector3.zero; yaw = 0f;
            switch (side)
            {
                case LevelForgeEntranceSide.Front: x = index; z = 0;
                    offset = new Vector3(0f, 0f, -room.cellSize * 0.5f); break;
                case LevelForgeEntranceSide.Back: x = index; z = room.depth - 1;
                    offset = new Vector3(0f, 0f, room.cellSize * 0.5f); break;
                case LevelForgeEntranceSide.Left: x = 0; z = index;
                    offset = new Vector3(-room.cellSize * 0.5f, 0f, 0f); yaw = 90f; break;
                case LevelForgeEntranceSide.Right: x = room.width - 1; z = index;
                    offset = new Vector3(room.cellSize * 0.5f, 0f, 0f); yaw = 90f; break;
            }
        }

        private void CreateEdgePiece(LevelForgeRoom room, LevelForgeEntranceSide side, int index)
        {
            EdgeData(room, side, index, out int x, out int z, out Vector3 offset, out float yaw);
            bool entrance = room.hasEntrance && room.entranceSide == side && room.entranceIndex == index;
            CreatePiece(room, entrance ? LevelForgePieceType.Door : LevelForgePieceType.Wall,
                x, z, offset, yaw, entrance && room.useRealDoorway);
        }

        private static bool IsEdgePosition(LevelForgeRoom room, LevelForgePiece piece,
            int x, int z, Vector3 offset)
        {
            if (!piece || piece.gridLayer != 0 || piece.gridCell != new Vector2Int(x, z)) return false;
            Vector3 expected = new Vector3((x + 0.5f) * room.cellSize, 0f,
                (z + 0.5f) * room.cellSize) + offset;
            Vector3 actual = room.transform.InverseTransformPoint(piece.transform.position);
            float epsilon = Mathf.Max(0.01f, room.cellSize * 0.10f);
            return Mathf.Abs(expected.x - actual.x) < epsilon &&
                   Mathf.Abs(expected.z - actual.z) < epsilon;
        }

        private void SetActiveRoomEntrance()
        {
            if (!currentRoom || EditorApplication.isPlayingOrWillChangePlaymode)
            { UpdateStatus("Selecciona una habitación activa fuera de Play Mode."); return; }
            if (!makeEntrance) { UpdateStatus("Activa la entrada en CONSTRUIR antes de moverla."); return; }
            FinishBrushStroke();

            int idx = ResolveEntranceIndex(entranceSide, entranceIndex, currentRoom);
            EdgeData(currentRoom, entranceSide, idx,
                out int x, out int z, out Vector3 desiredOffset, out float desiredYaw);

            // The old entrance is identified by stored metadata, not by every Door on the perimeter.
            // Other manually placed doors must remain untouched.
            bool hadOldEntrance = currentRoom.hasEntrance &&
                System.Enum.IsDefined(typeof(LevelForgeEntranceSide), currentRoom.entranceSide);
            int oldX = -1, oldZ = -1;
            Vector3 oldOffset = Vector3.zero;
            float oldYaw = 0f;
            if (hadOldEntrance)
            {
                int oldIndex = ResolveEntranceIndex(currentRoom.entranceSide, currentRoom.entranceIndex, currentRoom);
                EdgeData(currentRoom, currentRoom.entranceSide, oldIndex,
                    out oldX, out oldZ, out oldOffset, out oldYaw);
            }

            LevelForgePiece[] existing = currentRoom.GetComponentsInChildren<LevelForgePiece>(true);
            bool replacingSeparateDoor = false;
            foreach (LevelForgePiece piece in existing)
            {
                if (!piece || piece.pieceType != LevelForgePieceType.Door ||
                    !IsEdgePosition(currentRoom, piece, x, z, desiredOffset)) continue;
                bool isTrackedEntrance = hadOldEntrance &&
                    IsEdgePosition(currentRoom, piece, oldX, oldZ, oldOffset);
                if (!isTrackedEntrance) { replacingSeparateDoor = true; break; }
            }
            if (replacingSeparateDoor && !EditorUtility.DisplayDialog("LevelForge - Puerta existente",
                "Ya existe una puerta en el borde de destino. ¿Reemplazarla por la entrada? " +
                "Las otras puertas no cambian.", "Reemplazar puerta", "Cancelar")) return;

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("LevelForge - Reposition room entrance");
            if (hadOldEntrance)
            {
                // Only restore the piece that occupied the previous tracked doorway.
                foreach (LevelForgePiece piece in existing)
                {
                    if (!piece || piece.pieceType != LevelForgePieceType.Door ||
                        !IsEdgePosition(currentRoom, piece, oldX, oldZ, oldOffset)) continue;
                    Undo.DestroyObjectImmediate(piece.gameObject);
                    CreatePiece(currentRoom, LevelForgePieceType.Wall, oldX, oldZ,
                        oldOffset, oldYaw, false);
                    break;
                }
            }
            foreach (LevelForgePiece piece in currentRoom.GetComponentsInChildren<LevelForgePiece>(true))
            {
                if (!piece || (piece.pieceType != LevelForgePieceType.Wall &&
                    piece.pieceType != LevelForgePieceType.Door)) continue;
                if (IsEdgePosition(currentRoom, piece, x, z, desiredOffset))
                    Undo.DestroyObjectImmediate(piece.gameObject);
            }
            CreatePiece(currentRoom, LevelForgePieceType.Door, x, z, desiredOffset,
                desiredYaw, useRealDoorway);
            Undo.RecordObject(currentRoom, "LevelForge - Update entrance metadata");
            currentRoom.hasEntrance = true;
            currentRoom.useRealDoorway = useRealDoorway;
            currentRoom.entranceSide = entranceSide;
            currentRoom.entranceIndex = idx;
            EditorSceneManager.MarkSceneDirty(currentRoom.gameObject.scene);
            Undo.CollapseUndoOperations(group);
            RefreshRoomPanel();
            RefreshRoomList();
            UpdateStatus($"Entrada movida a {LevelForgeUi.Name(entranceSide)}, celda {idx}. Otras puertas conservadas. Admite Deshacer.");
            SceneView.RepaintAll();
        }

        private static bool IsCellCenteredStructure(
            LevelForgePiece piece, Vector2Int cell, LevelForgeRoom room)
        {
            if (!piece || !room) return false;
            // Group transforms are normally identity, but use world-to-room
            // conversion to remain safe if the room is rotated or moved.
            Vector3 local = room.transform.InverseTransformPoint(piece.transform.position);
            float x = (cell.x + 0.5f) * room.cellSize;
            float z = (cell.y + 0.5f) * room.cellSize;
            float tolerance = Mathf.Max(0.01f, room.cellSize * 0.10f);
            return Mathf.Abs(local.x - x) <= tolerance &&
                   Mathf.Abs(local.z - z) <= tolerance;
        }

        private bool MatchesEraseFilter(LevelForgePieceType type)
        {
            switch (eraseFilter)
            {
                case EraseFilter.PropsOnly: return type == LevelForgePieceType.Prop;
                case EraseFilter.StructuresOnly: return type == LevelForgePieceType.Wall || type == LevelForgePieceType.Door;
                case EraseFilter.FloorsOnly: return type == LevelForgePieceType.Floor;
                default: return true;
            }
        }

        private static bool IsSameLayer(LevelForgePieceType existing, LevelForgePieceType target)
        {
            if (existing == LevelForgePieceType.Floor || target == LevelForgePieceType.Floor)
                return existing == target;
            if (existing == LevelForgePieceType.Prop || target == LevelForgePieceType.Prop)
                return existing == target;
            return true; // Wall and Door share the Structure layer.
        }

        private static LevelForgePieceType ToPieceType(Brush selection)
        {
            switch (selection)
            {
                case Brush.Floor: return LevelForgePieceType.Floor;
                case Brush.Wall: return LevelForgePieceType.Wall;
                case Brush.Door: return LevelForgePieceType.Door;
                default: return LevelForgePieceType.Prop;
            }
        }

        private static Transform EnsureGroup(LevelForgeRoom room, string name)
        {
            Transform existing = room.transform.Find(name);
            if (existing) return existing;
            GameObject group = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(group, "LevelForge - Create hierarchy group");
            Undo.SetTransformParent(group.transform, room.transform, "LevelForge - Parent hierarchy group");
            group.transform.localPosition = Vector3.zero;
            group.transform.localRotation = Quaternion.identity;
            group.transform.localScale = Vector3.one;
            return group.transform;
        }

        private static void EnsureGroups(LevelForgeRoom room)
        {
            EnsureGroup(room, "Floors");
            EnsureGroup(room, "Walls");
            EnsureGroup(room, "Doors");
            EnsureGroup(room, "Props");
        }

        private static string GroupFor(LevelForgePieceType type)
        {
            switch (type)
            {
                case LevelForgePieceType.Floor: return "Floors";
                case LevelForgePieceType.Wall: return "Walls";
                case LevelForgePieceType.Door: return "Doors";
                default: return "Props";
            }
        }

        // The bundled sample assets are authored with Cell Size 2 and Wall Height 2.5.
        // Only those known samples are scaled automatically; arbitrary third-party models
        // may use different pivots, units or dimensions and must retain their authoring scale.
        internal static bool IsSamplePrefab(GameObject prefab, LevelForgePieceType type)
        {
            if (!prefab) return false;
            if (LevelForgePaintLibrary.IsBundled(prefab, type)) return true;
            string name;
            switch (type)
            {
                case LevelForgePieceType.Floor: name = "LF_Sample_Floor"; break;
                case LevelForgePieceType.Wall: name = "LF_Sample_Wall"; break;
                case LevelForgePieceType.Door: name = "LF_Sample_DoorFrame"; break;
                default: name = "LF_Sample_Prop"; break;
            }
            string path = AssetDatabase.GetAssetPath(prefab);
            return prefab.name == name && !string.IsNullOrEmpty(path) &&
                path.EndsWith("/" + name + ".prefab", System.StringComparison.OrdinalIgnoreCase);
        }

        private static Vector3 SamplePrefabScale(LevelForgePieceType type, LevelForgeRoom room)
        {
            float footprint = room.cellSize / 2f;
            float height = room.wallHeight / 2.5f;
            switch (type)
            {
                case LevelForgePieceType.Floor: return new Vector3(footprint, 1f, footprint);
                case LevelForgePieceType.Wall:
                case LevelForgePieceType.Door: return new Vector3(footprint, height, footprint);
                default: return Vector3.one * footprint;
            }
        }

        private bool HasCustomPrefabSizingRisk(LevelForgeRoom room)
        {
            if (Mathf.Approximately(room.cellSize, 2f) && Mathf.Approximately(room.wallHeight, 2.5f))
                return false;
            foreach (LevelForgePieceType type in new[] { LevelForgePieceType.Floor,
                LevelForgePieceType.Wall, LevelForgePieceType.Door, LevelForgePieceType.Prop })
            {
                GameObject prefab = GetPrefab(type);
                if (prefab && PrefabUtility.IsPartOfPrefabAsset(prefab) && !IsSamplePrefab(prefab, type))
                    return true;
            }
            return false;
        }

        // Pure transform calculation shared by the ghost and the real brush.
        private static void CalculatePiecePlacement(LevelForgeRoom room, LevelForgePieceType type,
            int x, int z, Vector3 offset, bool usePrefab, bool makeOpenFrame,
            out Vector3 local, out Vector3 primitiveScale)
        {
            float s = room.cellSize;
            float h = room.wallHeight;
            local = new Vector3((x + 0.5f) * s, 0f, (z + 0.5f) * s) + offset;
            primitiveScale = Vector3.one;

            switch (type)
            {
                case LevelForgePieceType.Floor:
                    local.y = usePrefab ? 0f : -0.06f;
                    primitiveScale = new Vector3(s * 0.98f, 0.12f, s * 0.98f);
                    break;
                case LevelForgePieceType.Wall:
                    local.y = usePrefab ? 0f : h * 0.5f;
                    primitiveScale = new Vector3(s, h, Mathf.Max(0.12f, s * 0.12f));
                    break;
                case LevelForgePieceType.Door:
                    local.y = makeOpenFrame || usePrefab ? 0f : h * 0.44f;
                    primitiveScale = new Vector3(s * 0.72f, h * 0.88f, Mathf.Max(0.12f, s * 0.10f));
                    break;
                case LevelForgePieceType.Prop:
                    local.y = usePrefab ? 0f : s * 0.22f;
                    primitiveScale = Vector3.one * (s * 0.44f);
                    break;
            }
            local.y += offset.y;
        }

        private GameObject CreatePiece(LevelForgeRoom room, LevelForgePieceType type, int x, int z,
            Vector3 offset, float yaw, bool openDoorway,
            GameObject prefabOverride = null, bool ignorePalette = false, int gridLayer = 0, Quaternion? rotationOverride = null)
        {
            GameObject prefab = ignorePalette ? prefabOverride : GetPrefab(type);
            bool usePrefab = prefab && PrefabUtility.IsPartOfPrefabAsset(prefab);
            bool makeOpenFrame = type == LevelForgePieceType.Door && openDoorway && !usePrefab;
            GameObject go;

            if (usePrefab)
                go = PrefabUtility.InstantiatePrefab(prefab, room.gameObject.scene) as GameObject;
            else if (makeOpenFrame)
                go = new GameObject("LF_DoorFrame");
            else
                go = GameObject.CreatePrimitive(type == LevelForgePieceType.Prop ? PrimitiveType.Sphere : PrimitiveType.Cube);
            if (!go) return null;

            Undo.RegisterCreatedObjectUndo(go, "LevelForge - Create piece");
            Transform parent = EnsureGroup(room, GroupFor(type));
            Undo.SetTransformParent(go.transform, parent, "LevelForge - Parent piece");

            float s = room.cellSize;
            float h = room.wallHeight;
            CalculatePiecePlacement(room, type, x, z, offset, usePrefab, makeOpenFrame,
                out Vector3 local, out Vector3 primitiveScale);

            go.name = gridLayer == 0 ? $"LF_{type}_{x}_{z}" : $"LF_{type}_{x}_{z}_Y{gridLayer}";
            go.transform.localPosition = local;
            go.transform.localRotation = rotationOverride ?? Quaternion.Euler(0f, yaw, 0f);
            if (usePrefab && IsSamplePrefab(prefab, type))
            {
                // Preserve any root scale authored in the sample asset, then adapt the instance.
                go.transform.localScale = Vector3.Scale(prefab.transform.localScale,
                    SamplePrefabScale(type, room));
                PrefabUtility.RecordPrefabInstancePropertyModifications(go.transform);
            }
            if (!usePrefab && !makeOpenFrame)
            {
                go.transform.localScale = primitiveScale;
                Renderer renderer = go.GetComponent<Renderer>();
                if (renderer) renderer.sharedMaterial = LevelForgeMaterials.Get(type);
            }
            if (makeOpenFrame)
                BuildDoorFrame(go.transform, s, h, Mathf.Max(0.12f, s * 0.12f));

            // Preserve source identity before optional unpacking; otherwise JSON would lose its GUID.
            string prefabGuid = usePrefab ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefab)) : "";
            ApplyColliderPolicy(room, go, type, usePrefab);
            LevelForgePiece marker = Undo.AddComponent<LevelForgePiece>(go);
            marker.sourcePrefabGuid = prefabGuid;
            marker.pieceType = type;
            marker.gridCell = new Vector2Int(x, z);
            marker.gridLayer = gridLayer;
            EditorUtility.SetDirty(marker);
            // Newly painted pieces inherit the style of their room, if present.
            LevelForgeStyleUtility.ApplyPiece(room, marker);
            return go;
        }

        private static bool AllowedCollider(LevelForgeColliderPolicy policy, LevelForgePieceType type)
        {
            switch (policy)
            {
                case LevelForgeColliderPolicy.None: return false;
                case LevelForgeColliderPolicy.FloorsOnly: return type == LevelForgePieceType.Floor;
                case LevelForgeColliderPolicy.FloorsAndStructures:
                    return type == LevelForgePieceType.Floor || type == LevelForgePieceType.Wall ||
                        type == LevelForgePieceType.Door;
                default: return true;
            }
        }

        private static void ApplyColliderPolicy(LevelForgeRoom room, GameObject instance,
            LevelForgePieceType type, bool prefabInstance)
        {
            if (AllowedCollider(room.colliderPolicy, type)) return;
            if (prefabInstance && room.excludedColliderMode == LevelForgeExcludedColliderMode.RemoveComponents)
            {
                // Only disconnect prefab copies that really contain collider components.
                // Never change or apply overrides to the source prefab asset.
                Collider[] toRemove = instance.GetComponentsInChildren<Collider>(true);
                if (toRemove.Length == 0) return;
                if (!PrefabUtility.IsAnyPrefabInstanceRoot(instance))
                    throw new System.InvalidOperationException(
                        "No se puede desvincular la copia del prefab de forma segura para quitar sus colliders.");
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely,
                    InteractionMode.AutomatedAction);
                foreach (Collider collider in toRemove)
                    if (collider) Undo.DestroyObjectImmediate(collider);
                return;
            }
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
            {
                if (!collider) continue;
                if (!prefabInstance)
                {
                    Undo.DestroyObjectImmediate(collider);
                    continue;
                }
                Undo.RecordObject(collider, "LevelForge - Disable instance physics");
                collider.enabled = false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(collider);
            }
        }

        private static void CreateUnifiedFloor(LevelForgeRoom room)
        {
            GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "LF_UnifiedFloor";
            Undo.RegisterCreatedObjectUndo(floor, "LevelForge - Create unified floor");
            Undo.SetTransformParent(floor.transform, EnsureGroup(room, "Floors"),
                "LevelForge - Parent unified floor");
            floor.transform.localPosition = new Vector3(room.width * room.cellSize * 0.5f,
                -0.06f, room.depth * room.cellSize * 0.5f);
            floor.transform.localRotation = Quaternion.identity;
            floor.transform.localScale = new Vector3(room.width * room.cellSize, 0.12f,
                room.depth * room.cellSize);
            Renderer renderer = floor.GetComponent<Renderer>();
            if (renderer) renderer.sharedMaterial = LevelForgeMaterials.Get(LevelForgePieceType.Floor);
            Undo.AddComponent<LevelForgeUnifiedFloor>(floor);
            ApplyColliderPolicy(room, floor, LevelForgePieceType.Floor, false);
            LevelForgeStyleUtility.ApplyUnifiedFloor(room);
        }

        private static void BuildDoorFrame(Transform parent, float width, float height, float thickness)
        {
            // Three solids surround a real central gap: no primitive/collider fills the opening.
            float passageWidth = width * 0.70f;
            float passageHeight = height * 0.76f;
            float pillarWidth = (width - passageWidth) * 0.5f;
            float offset = passageWidth * 0.5f + pillarWidth * 0.5f;
            Material material = LevelForgeMaterials.Get(LevelForgePieceType.Door);

            CreateDoorPart(parent, "LeftPost", new Vector3(-offset, height * 0.5f, 0f),
                new Vector3(pillarWidth, height, thickness), material);
            CreateDoorPart(parent, "RightPost", new Vector3(offset, height * 0.5f, 0f),
                new Vector3(pillarWidth, height, thickness), material);
            CreateDoorPart(parent, "TopLintel", new Vector3(0f, (height + passageHeight) * 0.5f, 0f),
                new Vector3(passageWidth, height - passageHeight, thickness), material);
        }

        private static void CreateDoorPart(Transform parent, string name, Vector3 position,
            Vector3 scale, Material material)
        {
            GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name;
            Undo.RegisterCreatedObjectUndo(part, "LevelForge - Create door frame part");
            Undo.SetTransformParent(part.transform, parent, "LevelForge - Parent door frame part");
            part.transform.localPosition = position;
            part.transform.localRotation = Quaternion.identity;
            part.transform.localScale = scale;
            Renderer renderer = part.GetComponent<Renderer>();
            if (renderer) renderer.sharedMaterial = material;
        }

        // I1 - Mesh footprint advisories. These methods only inspect asset metadata/meshes.
        // They do not instantiate, edit, resize, or write assets and do not affect validation.
        private void CheckBuildPrefabFit()
        {
            if (prefabFitInfoLabel == null) return;
            string[] messages = new string[4];
            LevelForgePieceType[] types = { LevelForgePieceType.Floor, LevelForgePieceType.Wall,
                LevelForgePieceType.Door, LevelForgePieceType.Prop };
            for (int i = 0; i < types.Length; i++)
                messages[i] = LevelForgePrefabFitDiagnostics.Describe(
                    GetPrefab(types[i]), types[i], EffectiveCellSize(), wallHeight);
            prefabFitInfoLabel.text = $"DIMENSIONES · CONSTRUIR | Celda {EffectiveCellSize():0.##} | Altura {wallHeight:0.##}\n" +
                string.Join("\n", messages);
            UpdateStatus("Dimensiones comprobadas sin modificar assets ni habitaciones.");
        }

        private void CheckPaintPrefabFit()
        {
            if (paintPrefabFitInfoLabel == null) return;
            if (brush == Brush.Erase)
            {
                paintPrefabFitInfoLabel.text = "El borrador no tiene prefab para comprobar.";
                return;
            }
            LevelForgePieceType type = ToPieceType(brush);
            GameObject asset = useSpecificPaintPrefab ? specificPaintPrefab : GetPrefab(type);
            float size = currentRoom ? currentRoom.cellSize : EffectiveCellSize();
            float height = currentRoom ? currentRoom.wallHeight : wallHeight;
            paintPrefabFitInfoLabel.text = $"DIMENSIONES · PINTAR | Celda {size:0.##} | Altura {height:0.##}\n" +
                LevelForgePrefabFitDiagnostics.Describe(asset, type, size, height);
            UpdateStatus("Dimensiones del pincel comprobadas sin modificar assets ni habitaciones.");
        }

        private GameObject GetPrefab(LevelForgePieceType type)
        {
            switch (type)
            {
                case LevelForgePieceType.Floor: return floorPrefab;
                case LevelForgePieceType.Wall: return wallPrefab;
                case LevelForgePieceType.Door: return doorPrefab;
                default: return propPrefab;
            }
        }
    }

    // Presentation-only localization. Never translate enum names in serialized fields or JSON.
    internal static class LevelForgeUi
    {
        internal const string Version = "v0.6.0-alpha5-exp";

        internal static string Name<T>(T value) where T : struct, System.Enum
        {
            switch (value.ToString())
            {
                case "Floor": return "Piso";
                case "Wall": return "Pared";
                case "Door": return "Puerta";
                case "Prop": return "Objeto";
                case "Erase": return "Borrar";
                case "PropsOnly": return "Solo objetos";
                case "StructuresOnly": return "Solo estructuras";
                case "FloorsOnly": return "Solo pisos";
                case "Everything": return "Todo";
                case "SmartPiece": return "Inteligente (pieza)";
                case "CellZone": return "Zona (celdas)";
                case "Deg0": return "0°";
                case "Deg90": return "90°";
                case "Deg180": return "180°";
                case "Deg270": return "270°";
                case "Center": return "Centro";
                case "EdgeFront": return "Borde frontal";
                case "EdgeBack": return "Borde posterior";
                case "EdgeLeft": return "Borde izquierdo";
                case "EdgeRight": return "Borde derecho";
                case "Custom": return "Personalizado";
                case "Small5x5": return "Pequeña 5×5";
                case "Standard7x6": return "Estándar 7×6";
                case "Arena10x8": return "Arena 10×8";
                case "Corridor4x12": return "Pasillo 4×12";
                case "Half": return "×0,5";
                case "One": return "×1";
                case "Two": return "×2";
                case "Four": return "×4";
                case "Five": return "×5";
                case "ModularTiles": return "Piso modular";
                case "UnifiedSlab": return "Losa unificada";
                case "All": return "Todas";
                case "None": return "Ninguna";
                case "FloorsAndStructures": return "Pisos y estructuras";
                case "DisableComponents": return "Desactivar componentes";
                case "RemoveComponents": return "Eliminar componentes";
                case "Front": return "Frente";
                case "Back": return "Fondo";
                case "Left": return "Izquierda";
                case "Right": return "Derecha";
                case "Classic": return "Clásico";
                case "Medieval": return "Medieval";
                case "Industrial": return "Industrial";
                case "SciFi": return "Ciencia ficción";
                case "AllLevelForgePieces": return "Todas las piezas";
                case "KeepSeparateColliders": return "Conservar colliders separados";
                case "OneStaticMeshCollider": return "Un Mesh Collider estático";
                case "NoColliders": return "Sin colliders";
                case "CombineExistingMeshes": return "Combinar mallas existentes";
                case "RebuildCleanFloor": return "Reconstruir piso continuo";
                default: return value.ToString();
            }
        }

        internal static PopupField<T> Field<T>(string label, T value) where T : struct, System.Enum
        {
            var options = new List<T>((T[])System.Enum.GetValues(typeof(T)));
            if (!options.Contains(value)) options.Add(value);
            return new PopupField<T>(label, options, value, Name<T>, Name<T>);
        }

        internal static T Popup<T>(string label, T value) where T : struct, System.Enum
        {
            T[] options = (T[])System.Enum.GetValues(typeof(T));
            int index = System.Array.IndexOf(options, value);
            if (index < 0) index = 0;
            string[] labels = System.Array.ConvertAll<T, string>(options, Name<T>);
            int next = EditorGUILayout.Popup(label, index, labels);
            return next >= 0 && next < options.Length ? options[next] : value;
        }
    }

    internal static class LevelForgeMaterials
    {
        private const string Directory = "Assets/LevelForgeDemoMaterials";

        public static Material Get(LevelForgePieceType type)
        {
            if (!AssetDatabase.IsValidFolder(Directory))
                AssetDatabase.CreateFolder("Assets", "LevelForgeDemoMaterials");

            string path = $"{Directory}/LF_{type}.mat";
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material) return material;

            Shader shader = Shader.Find("Standard");
            if (!shader) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (!shader) shader = Shader.Find("Unlit/Color");
            if (!shader)
            {
                Debug.LogError("LevelForge: no se encontró un shader de respaldo compatible.");
                return null;
            }

            material = new Material(shader) { name = $"LF_{type}" };
            Color color;
            switch (type)
            {
                case LevelForgePieceType.Floor: color = new Color(0.28f, 0.46f, 0.49f); break;
                case LevelForgePieceType.Wall: color = new Color(0.52f, 0.56f, 0.65f); break;
                case LevelForgePieceType.Door: color = new Color(0.86f, 0.53f, 0.20f); break;
                default: color = new Color(0.29f, 0.76f, 0.62f); break;
            }
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            AssetDatabase.CreateAsset(material, path);
            AssetDatabase.SaveAssets();
            return material;
        }
    }
}

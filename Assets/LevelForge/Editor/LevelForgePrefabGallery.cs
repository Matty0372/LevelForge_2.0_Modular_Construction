using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LevelForgeDemo
{
    /// <summary>
    /// UI Toolkit-only visual prefab picker. Does not change generated rooms: it only
    /// updates the four prefab references used for future generation/painting.
    /// </summary>
    internal sealed class LevelForgePrefabGallery : VisualElement
    {
        private const int MaxVisibleCards = 24;
        private readonly Func<LevelForgePieceType, GameObject> getAssigned;
        private readonly Action<LevelForgePieceType, GameObject> assign;
        private readonly TextField searchField;
        private readonly PopupField<LevelForgePieceType> targetField;
        private readonly VisualElement grid;
        private readonly Label summary;
        private readonly List<GameObject> prefabAssets = new List<GameObject>();
        private readonly List<ThumbnailRequest> thumbnails = new List<ThumbnailRequest>();
        private readonly Dictionary<LevelForgePieceType, Label> assignmentLabels =
            new Dictionary<LevelForgePieceType, Label>();

        private sealed class ThumbnailRequest
        {
            public GameObject prefab;
            public Image image;
            public int attempts;
        }

        public LevelForgePrefabGallery(Func<LevelForgePieceType, GameObject> getAssigned,
            Action<LevelForgePieceType, GameObject> assign)
        {
            this.getAssigned = getAssigned;
            this.assign = assign;
            AddToClassList("lf-gallery");
            Add(new Label("BIBLIOTECA DE PREFABS") { tooltip = "Prefabs de la carpeta Assets." });
            Add(new Label("Elige una categoría y pulsa USAR. " +
                "Las habitaciones existentes no cambian.") { name = "lf-gallery-description" });

            foreach (LevelForgePieceType type in Enum.GetValues(typeof(LevelForgePieceType)))
            {
                VisualElement row = new VisualElement();
                row.AddToClassList("lf-gallery-assignment");
                Label title = new Label(LevelForgeUi.Name(type).ToUpperInvariant());
                title.AddToClassList("lf-gallery-assignment-kind");
                row.Add(title);
                Label current = new Label();
                current.AddToClassList("lf-gallery-assignment-name");
                row.Add(current);
                assignmentLabels.Add(type, current);
                Add(row);
            }
            RefreshAssignments();

            targetField = LevelForgeUi.Field("Asignar a", LevelForgePieceType.Prop);
            targetField.RegisterValueChangedCallback(_ => RefreshCards());
            Add(targetField);
            searchField = new TextField("Buscar prefabs");
            searchField.RegisterValueChangedCallback(_ => RefreshCards());
            Add(searchField);

            VisualElement commands = new VisualElement();
            commands.AddToClassList("lf-row");
            Button scan = new Button(ScanAssets) { text = "BUSCAR ASSETS" };
            scan.AddToClassList("lf-button");
            scan.AddToClassList("lf-secondary");
            commands.Add(scan);
            Button samples = new Button(LevelForgeSamplePrefabFactory.CreateSamples)
                { text = "CREAR PREFABS DE MUESTRA" };
            samples.AddToClassList("lf-button");
            samples.AddToClassList("lf-secondary");
            commands.Add(samples);
            Add(commands);

            summary = new Label();
            summary.AddToClassList("lf-hint");
            Add(summary);
            grid = new VisualElement();
            grid.AddToClassList("lf-gallery-grid");
            Add(grid);

            // AssetPreview creates thumbnails asynchronously. UI Toolkit's scheduler stops
            // when this visual element detaches, so there is no dangling Editor callback.
            schedule.Execute(UpdatePendingThumbnails).Every(450);
            ScanAssets();
        }

        public void RefreshAssignments()
        {
            foreach (KeyValuePair<LevelForgePieceType, Label> entry in assignmentLabels)
            {
                GameObject prefab = getAssigned(entry.Key);
                entry.Value.text = prefab ? prefab.name : "Primitiva nativa";
            }
        }

        private void ScanAssets()
        {
            prefabAssets.Clear();
            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (asset && PrefabUtility.IsPartOfPrefabAsset(asset)) prefabAssets.Add(asset);
            }
            prefabAssets.Sort((a, b) =>
                string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            RefreshCards();
        }

        private void RefreshCards()
        {
            grid.Clear();
            thumbnails.Clear();
            string filter = searchField.value == null ? string.Empty : searchField.value.Trim();
            LevelForgePieceType target = (LevelForgePieceType)targetField.value;
            int matches = 0;
            int drawn = 0;
            foreach (GameObject prefab in prefabAssets)
            {
                if (!prefab) continue;
                string path = AssetDatabase.GetAssetPath(prefab);
                if (!string.IsNullOrEmpty(filter) &&
                    prefab.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                matches++;
                if (drawn >= MaxVisibleCards) continue;
                drawn++;
                GameObject candidate = prefab;
                VisualElement card = new VisualElement();
                card.AddToClassList("lf-prefab-card");
                Image preview = new Image { scaleMode = ScaleMode.ScaleToFit };
                preview.AddToClassList("lf-prefab-image");
                preview.image = AssetPreview.GetAssetPreview(candidate) ??
                    AssetPreview.GetMiniThumbnail(candidate);
                card.Add(preview);
                thumbnails.Add(new ThumbnailRequest { prefab = candidate, image = preview });
                Label name = new Label(candidate.name);
                name.tooltip = path;
                name.AddToClassList("lf-prefab-name");
                card.Add(name);
                Button use = new Button(() =>
                {
                    if (!candidate) { ScanAssets(); return; }
                    assign(target, candidate);
                    RefreshAssignments();
                }) { text = "USAR" };
                use.AddToClassList("lf-button");
                use.AddToClassList("lf-secondary");
                card.Add(use);
                grid.Add(card);
            }
            summary.text = prefabAssets.Count == 0
                ? "No hay prefabs. Crea muestras y pulsa BUSCAR ASSETS."
                : $"{drawn} visibles / {matches} coincidencias / {prefabAssets.Count} prefabs. " +
                  (matches > MaxVisibleCards ? "Afina la búsqueda para ver más." : "");
            if (matches == 0 && prefabAssets.Count != 0)
                grid.Add(new Label("Sin coincidencias. Prueba otra búsqueda.") { name = "lf-empty-prefabs" });
        }

        private void UpdatePendingThumbnails()
        {
            // Only upgrade a fallback icon when Unity has completed the actual 3D preview.
            foreach (ThumbnailRequest request in thumbnails)
            {
                if (!request.prefab || request.image == null || request.attempts >= 12) continue;
                Texture2D preview = AssetPreview.GetAssetPreview(request.prefab);
                if (preview)
                {
                    request.image.image = preview;
                    request.attempts = 12;
                }
                else request.attempts++;
            }
        }
    }
}

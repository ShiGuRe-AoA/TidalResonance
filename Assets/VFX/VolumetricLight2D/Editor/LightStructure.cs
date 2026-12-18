using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Editor
{
    internal enum LightShape { Auto, Roof, Tree, Rock, Upright, Ignore }

    // Coordinates in the unscaled source bounds, top left = (0, 0).
    // Each roof knot stores x, the far edge and the near eave. The ridge
    // is the segment joining both handles of the peak knot.
    // Only the legacy profile reader populates these serialized fields.
#pragma warning disable CS0649
    [Serializable]
    internal sealed class RoofBand
    {
        public List<Vector3> knots = new List<Vector3>();
        public int peak;
        public float setback;
        // Vertical rise towards a horizontal ridge. Zero keeps the original
        // gable model and the behaviour of hand-edited profiles.
        public float rise;

        public bool Sample(float x, out float far, out float eave, out float slope)
        {
            far = eave = slope = 0;
            if (knots.Count < 2 || x < knots[0].x || x > knots[knots.Count - 1].x) return false;
            int j = 1;
            while (j + 1 < knots.Count && knots[j].x < x) j++;
            var a = knots[j - 1];
            var b = knots[j];
            float t = Mathf.InverseLerp(a.x, b.x, x);
            far = Mathf.Lerp(a.y, b.y, t);
            eave = Mathf.Lerp(a.z, b.z, t);
            slope = (b.z - a.z) / Mathf.Max(.00001f, b.x - a.x);
            return eave > far;
        }
    }

    // Existing hand-authored profiles are read-only. Unity deserializes the
    // following fields by name even though the preview no longer draws strokes.
    [Serializable]
    internal struct LevelSegment
    {
        public float left, right, y;

        internal int Row(int height) => Mathf.Clamp(Mathf.FloorToInt(y * height), 0, height - 1);
        internal bool Covers(float x) => x >= left && x < right;
    }

    [Serializable]
    internal sealed class HeightGroup
    {
        // Shared vertical distance in fractions of source height, before
        // preview/instance scale. Depth is derived, never stored per object.
        public float height;
        public List<LevelSegment> segments = new List<LevelSegment>();
    }

#pragma warning restore CS0649
    [Serializable]
    internal sealed class StructureLines
    {
        public LightShape shape;
        public List<Vector2> ground = new List<Vector2>();
        public List<RoofBand> roofs = new List<RoofBand>();
        public List<HeightGroup> levels = new List<HeightGroup>();
        public float height = 1;
        public float thickness = 1;

        public float Contact(float x)
        {
            if (ground.Count == 0) return 1;
            for (int j = 1; j < ground.Count; j++)
            {
                var a = ground[j - 1];
                var b = ground[j];
                if (x <= b.x) return Mathf.Lerp(a.y, b.y, Mathf.InverseLerp(a.x, b.x, x));
            }
            return ground[ground.Count - 1].y;
        }
    }

    // Keep the asset type and field names for previously saved profiles.
    internal sealed class LightStructure : ScriptableObject
    {
        private const string Folder = "Assets/VFX/VolumetricLight2D/Editor";
        // Preserve the original source label during Unity reserialization.
#pragma warning disable CS0169
        [SerializeField] private string source;
#pragma warning restore CS0169
        [SerializeField] private StructureLines lines = null;

        // Both windows switch together. Never rewrite a saved profile when
        // comparing it with automatic reconstruction.
        internal static bool UseSavedRoofs { get; private set; }
        internal static bool UseSurfaces { get; private set; } = true;
        private static readonly string[] RoofModes = { "原版檐线", "自动分面（HTML）" };
        internal static event Action RoofModeChanged;

        internal static float BuildingDetail { get; private set; } = .45f;
        internal static event Action DetailChanged;
        private static readonly GUIContent DetailLabel = new GUIContent("建筑细节法线强度",
            "根据砖缝、瓦片等局部纹理调整受光。0 保留原始结构法线，不改变高度和投影。两个预览窗口共用。");

        internal static void DrawBuildingDetail()
        {
            float value = EditorGUILayout.Slider(DetailLabel, BuildingDetail, 0, 1);
            if (value == BuildingDetail) return;
            BuildingDetail = value;
            DetailChanged?.Invoke();
        }

        internal static void DrawRoofMode(bool hasProfile)
        {
            bool surfaces = EditorGUILayout.Popup("建筑自动识别", UseSurfaces ? 1 : 0, RoofModes) == 1;
            bool saved = hasProfile ? GUILayout.Toggle(UseSavedRoofs, "沿用已保存建筑配置") : UseSavedRoofs;
            if (saved == UseSavedRoofs && surfaces == UseSurfaces) return;
            UseSurfaces = surfaces;
            UseSavedRoofs = saved;
            RoofModeChanged?.Invoke();
        }

        internal static string Key(Sprite sprite)
        {
            if (!sprite || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sprite, out string guid, out long id)
                || string.IsNullOrEmpty(guid)) return null;
            return "sprite_" + guid + "_" + id;
        }

        // Temporary CL_Town artwork. Both sheets also contain interiors and props.
        // Match whole sprites by the same GUID and local ID as the saved profiles.
        internal static bool IsDemoBuilding(string key)
        {
            const string houses = "sprite_15b367e11a2553d4c963cbcd75b9b8db_";
            switch (key)
            {
                case houses + "21300054":    // CLT_Houses_27
                case houses + "21300056":    // CLT_Houses_28
                case DemoFlatRoof.ClockTower:
                case DemoFlatRoof.Shop:
                    return true;
                default:
                    return false;
            }
        }

        // Exclude world placement and unused cell padding. Include actual
        // tile graphics and transforms, so different arrangements never
        // share a profile simply because they have the same object name.
        internal static string Key(Tilemap map, bool existingOnly = false)
        {
            if (existingOnly && !HasProfiles) return null;
            var text = new StringBuilder();
            string prefix = null;
            void Number(float v) => text.Append(',').Append(v.ToString("R", CultureInfo.InvariantCulture));
            var anchor = map.tileAnchor;
            Number(anchor.x); Number(anchor.y); Number(anchor.z);
            if (map.layoutGrid)
            {
                var cell = map.layoutGrid.cellSize;
                Number(cell.x); Number(cell.y);
            }
            var keys = new Dictionary<Sprite, string>();
            Vector3Int? origin = null;
            foreach (var p in map.cellBounds.allPositionsWithin)
            {
                var sprite = map.GetSprite(p);
                if (!sprite) continue;
                if (!keys.TryGetValue(sprite, out var key)) keys[sprite] = key = Key(sprite);
                if (key == null) return null;
                if (!origin.HasValue)
                {
                    // Skip unrelated terrain and water after the first tile.
                    prefix = "map_" + Hash128.Compute(key) + "_";
                    if (existingOnly && AssetDatabase.FindAssets(prefix, new[] { Folder + "/Profiles" }).Length == 0)
                        return null;
                    origin = p;
                }
                var d = p - origin.Value;
                text.Append(d.x).Append(',').Append(d.y).Append(',').Append(d.z).Append(':').Append(key);
                var matrix = map.GetTransformMatrix(p);
                if (!matrix.isIdentity)
                    for (int j = 0; j < 16; j++) Number(matrix[j]);
                text.Append(';');
            }
            return origin.HasValue ? prefix + Hash128.Compute(text.ToString()) : null;
        }

        internal static bool HasProfiles => AssetDatabase.IsValidFolder(Folder + "/Profiles");
        private static string PathFor(string key) => Folder + "/Profiles/" + key + ".asset";

        internal static StructureLines Read(string key)
        {
            if (string.IsNullOrEmpty(key) || !HasProfiles) return null;
            var asset = AssetDatabase.LoadAssetAtPath<LightStructure>(PathFor(key));
            return asset ? asset.lines : null;
        }
    }
}

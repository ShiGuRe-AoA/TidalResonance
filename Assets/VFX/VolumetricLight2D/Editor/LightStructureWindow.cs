using LightShape = TidalResonance.VFX.LightShape;
using TidalResonance.VFX;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Editor
{
    internal sealed class LightStructureWindow : EditorWindow
    {
        private static readonly string[] Types = { "建筑", "树冠", "岩石", "直立角色", "灯具", "镂空结构", "低矮实体", "桥面" };
        private static readonly LightShape[] Shapes =
            { LightShape.Roof, LightShape.Tree, LightShape.Rock, LightShape.Upright, LightShape.Fixture, LightShape.Openwork, LightShape.Low, LightShape.Deck };
        private static readonly string[] Channels = { "原画", "表面高度", "世界法线", "纵深" };
        private static readonly string[] SurfaceChannels = { "原画", "表面高度", "世界法线", "纵深", "分面" };
        private bool showStructure = true;
        private static readonly Color WallColor = new Color(.2f, .65f, 1);
        private static readonly Color RoofColor = new Color(.35f, 1, .65f);
        [SerializeField] private Object source;
        [SerializeField] private int channel;
        private RoofSilhouette image;
        private SpriteVolume volume;
        private Texture2D art, debug;
        private string warning;

        [MenuItem("Tools/Tidal Resonance/光影结构线")]
        internal static void Open()
        {
            var window = GetWindow<LightStructureWindow>("光影结构预览");
            window.minSize = new Vector2(410, 360);
            window.Show();
            window.Load(Selection.activeObject);
        }

        private void OnEnable()
        {
            LightStructure.DetailChanged += RefreshDetail;
            if (source) EditorApplication.delayCall += Restore;
        }

        private void RefreshDetail()
        {
            if (volume?.Shape != LightShape.Roof || channel != 2) return;
            UpdateDebug();
            Repaint();
        }

        private void Restore()
        {
            if (this && source && !art) Load(source);
        }

        private void OnDisable()
        {
            EditorApplication.delayCall -= Restore;
            LightStructure.DetailChanged -= RefreshDetail;
            DestroyImmediate(art);
            DestroyImmediate(debug);
        }

        private static Object Resolve(Object value)
        {
            if (value is Sprite || value is Tilemap) return value;
            if (value is GameObject go)
            {
                var maps = go.GetComponentsInChildren<Tilemap>();
                if (maps.Length > 1) return null;
                if (maps.Length == 1) return maps[0];
                var renderer = go.GetComponentInChildren<SpriteRenderer>();
                if (renderer) return renderer.sprite;
            }
            return null;
        }

        private void Load(Object value)
        {
            var resolved = Resolve(value);
            if (!resolved) { warning = "请选择 Sprite 子资源、场景精灵或只含一个 Tilemap 的建筑。"; return; }
            var map = resolved as Tilemap;
            var sprite = resolved as Sprite;
            Bounds bounds = default;
            if (map && !RoofSilhouette.MapBounds(map, out bounds))
            { warning = "Tilemap 为空或范围超过 10 万格。"; return; }
            if (sprite) bounds = sprite.bounds;
            string id = LightStructure.Key(sprite);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            if (!shader || !shader.isSupported) { warning = "光影预览 Shader 不可用。"; return; }
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            RoofSilhouette next;
            try { next = RoofSilhouette.Capture(map, bounds, material, sprite); }
            finally { DestroyImmediate(material); }
            if (next == null) { warning = "未找到有效的可见像素。"; return; }

            source = resolved;
            image = next;
            var renderer = sprite && value is GameObject obj ? obj.GetComponentInChildren<SpriteRenderer>() : null;
            var shape = map ? LightShape.Roof : HeightShapeLibrary.Lookup(sprite);
            if (renderer || shape == LightShape.Auto) shape = HeightLightRenderer.Classify(renderer, id);
            if (sprite)
            {
                foreach (var lamp in HeightPointLight.Active)
                {
                    if (!lamp || !lamp.includeFixture) continue;
                    var fixture = lamp.GetComponentInChildren<SpriteRenderer>();
                    if (!fixture || (renderer ? fixture != renderer : fixture.sprite != sprite)) continue;
                    shape = LightShape.Fixture;
                    break;
                }
            }
            if (shape == LightShape.Ignore) shape = LightShape.Rock;
            warning = null;
            DestroyImmediate(art);
            art = Texture(image.Pixels);
            Preview(shape);
            Repaint();
        }

        private void Preview(LightShape shape)
        {
            volume = new SpriteVolume(image, shape, .85f, .3f, keepFaces: true);
            if (channel == 4 && volume.SurfaceIds == null) channel = 0;
            UpdateDebug();
        }

        private Texture2D Texture(Color32[] data)
        {
            var result = new Texture2D(image.W, image.H, TextureFormat.RGBA32, false)
                { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color32[data.Length];
            for (int row = 0; row < image.H; row++)
                System.Array.Copy(data, row * image.W, pixels, (image.H - 1 - row) * image.W, image.W);
            result.SetPixels32(pixels);
            result.Apply();
            return result;
        }

        private void UpdateDebug()
        {
            DestroyImmediate(debug);
            if (channel == 0)
            {
                if (volume.RoofEdges == null) return;
                var overlay = (Color32[])image.Pixels.Clone();
                for (int j = 0; j < overlay.Length; j++)
                    if (volume.RoofEdges[j] > 0)
                        overlay[j] = volume.RoofEdges[j] == 3 ? RoofColor : WallColor;
                debug = Texture(overlay);
                return;
            }
            var pixels = new Color32[volume.Data.Length];
            if (channel == 4)
            {
                var palette = new System.Collections.Generic.Dictionary<int, Color>();
                for (int i = 0; i < pixels.Length; i++)
                {
                    int id = volume.SurfaceIds[i];
                    if (id == 0) continue;
                    if (!palette.TryGetValue(id, out Color tint))
                    {
                        float angle = id * 2.4f;
                        float Tone(float offset) => (140 + 78 * Mathf.Cos(angle + offset)) / 255;
                        palette[id] = tint = new Color(Tone(0), Tone(2.09f), Tone(4.18f));
                    }
                    pixels[i] = Color.Lerp(image.Pixels[i], tint, .77f);
                }
                debug = Texture(pixels);
                return;
            }
            var slopes = channel == 2 ? volume.BuildingSlopes() : null;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!image.Has(i)) continue;
                var s = volume.Data[i];
                var direction = s.normal;
                if (slopes != null)
                {
                    // Match the Receivers pass in HeightLightPreview.shader.
                    Vector2 d = slopes[i] * LightStructure.BuildingDetail;
                    direction += Vector3.ProjectOnPlane(new Vector3(d.x, d.y, d.y), direction);
                }
                var n = direction.normalized * .5f + Vector3.one * .5f;
                float z = s.z / Mathf.Max(.001f, volume.Peak);
                if (channel == 3) z = Mathf.InverseLerp(volume.MinDepth, volume.MaxDepth, s.front);
                pixels[i] = channel == 2 ? new Color(n.x,n.y,n.z) : new Color(z,z,z);
            }
            debug = Texture(pixels);
        }

        private void OnGUI()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            var asset = EditorGUILayout.ObjectField(source, typeof(Object), true);
            if (EditorGUI.EndChangeCheck()) Load(asset);
            if (GUILayout.Button("读取选中对象", GUILayout.Width(104))) Load(Selection.activeObject);
            EditorGUILayout.EndHorizontal();
            if (warning != null) EditorGUILayout.HelpBox(warning, MessageType.Warning);
            if (!source || !art || volume == null) return;

            EditorGUILayout.BeginHorizontal();
            int type = EditorGUILayout.Popup(System.Array.IndexOf(Shapes, volume.Shape), Types, GUILayout.Width(84));
            if (type >= 0 && Shapes[type] != volume.Shape) Preview(Shapes[type]);
            int mode = GUILayout.Toolbar(channel, volume.SurfaceIds == null ? Channels : SurfaceChannels);
            if (mode != channel) { channel = mode; UpdateDebug(); }
            EditorGUILayout.EndHorizontal();

            if (channel == 2 && volume.Shape == LightShape.Roof) LightStructure.DrawBuildingDetail();
            bool surfaces = volume.SurfaceIds != null;
            string hint = surfaces ? "自动分面" : "自动估算";
            if (surfaces && channel == 0 && showStructure)
                hint += "    ·    绿屋面 蓝立面 黄接地";
            if (channel == 3) hint += "    ·    黑远白近";
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField($"{image.W} × {image.H}    ·    {hint}", EditorStyles.miniLabel);
            if (channel == 0 && volume.ContactRows != null)
                showStructure = GUILayout.Toggle(showStructure, "屋面与接地线", GUILayout.Width(112));
            EditorGUILayout.EndHorizontal();
            var area = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            float zoom = Mathf.Min((area.width - 24) / image.W, (area.height - 24) / image.H);
            if (zoom <= 0) return;
            var rect = new Rect(Vector2.zero, new Vector2(image.W, image.H) * zoom) { center = area.center };
            EditorGUI.DrawRect(area, new Color(.09f,.10f,.12f));
            GUI.DrawTexture(rect, channel == 0 && (!showStructure || volume.RoofEdges == null) ? art : debug);
            if (channel == 0 && showStructure && volume.ContactRows != null && Event.current.type == EventType.Repaint) DrawLines(rect);
        }

        private void DrawLines(Rect rect)
        {
            Vector2 Point(float x, float y) => rect.position + Vector2.Scale(rect.size, new Vector2(x,y));
            Color previous = Handles.color;
            Handles.color = Color.yellow;
            var rows = volume.ContactRows;
            if (rows != null)
            {
                // Draw the same texel runs used by the caster. Keep open
                // gaps and steps separate instead of drawing diagonal bridges.
                for (int x = image.Left; x <= image.Right; x++)
                {
                    int row = rows[x];
                    if (row < 0) continue;
                    int start = x;
                    while (x < image.Right && rows[x + 1] == row) x++;
                    float y = (row + .5f) / image.H;
                    Handles.DrawLine(Point((float)start / image.W, y), Point((x + 1f) / image.W, y), 2);
                }
            }
            Handles.color = previous;
        }
    }
}

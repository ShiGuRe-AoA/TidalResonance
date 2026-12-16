using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Editor
{
    // Read-only Scene view overlay. No camera, Renderer Feature or scene components.
    internal sealed class HeightLightPreview : EditorWindow
    {
        private const string ShaderPath = "Assets/VFX/VolumetricLight2D/Editor/HeightLightPreview.shader";
        private static readonly string[] Views = { "合成", "地面高度", "表面受光", "空气散射", "原图" };
        private static readonly string[] Shapes = { "自动识别", "双坡屋顶", "树冠", "岩石", "忽略" };
        private enum Shape { Auto, Roof, Tree, Rock, Ignore }

        private struct Proxy
        {
            public Bounds bounds;
            public Shape shape;
            public float height;
            public RoofSilhouette silhouette;
            public bool selected;
        }

        private readonly List<Proxy> proxies = new List<Proxy>();
        // Identical tree instances can share one alpha readback per scan.
        private readonly Dictionary<(Sprite, bool, bool), RoofSilhouette> treeMasks =
            new Dictionary<(Sprite, bool, bool), RoofSilhouette>();
        private Material material;
        private Texture2D heights, surfaces;
        private RenderTexture overlay;
        private Color[] field, receivers;
        private Rect extent;
        private int view, width, height;
        private float direction = 310, elevation = 32, strength = .62f, fog = .48f;
        private float heightScale = 1, ridge = .38f, selectionScale = 1;
        private Shape selectedShape;
        private bool dirty = true, rebake = true, enabledPreview = true;
        private float ceiling;
        private Vector4 viewport;
        private Vector3 lastCameraPosition;
        private float lastSize, lastAspect;
        private int lastViewId;
        private int skippedMaps;

        [MenuItem("Tools/Tidal Resonance/光影预览")]
        private static void Open()
        {
            var window = GetWindow<HeightLightPreview>("光影预览");
            window.minSize = new Vector2(355, 360);
            window.Show();
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += DrawScene;
            EditorApplication.hierarchyChanged += Refresh;
            EditorApplication.projectChanged += Refresh;
            Undo.undoRedoPerformed += Refresh;
            ObjectChangeEvents.changesPublished += OnObjectsChanged;
            Refresh();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawScene;
            EditorApplication.hierarchyChanged -= Refresh;
            EditorApplication.projectChanged -= Refresh;
            Undo.undoRedoPerformed -= Refresh;
            ObjectChangeEvents.changesPublished -= OnObjectsChanged;
            DestroyImmediate(material);
            DestroyImmediate(heights);
            DestroyImmediate(surfaces);
            DestroyImmediate(overlay);
            SceneView.RepaintAll();
        }

        private void OnObjectsChanged(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeGameObjectOrComponentProperties) continue;
                stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var data);
                if (data.scene.IsValid()) { Refresh(); break; }
            }
        }

        private void OnSelectionChange()
        {
            selectionScale = 1;
            Refresh();
            Repaint();
        }

        private void Refresh()
        {
            dirty = true;
            SceneView.RepaintAll();
        }

        private void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            enabledPreview = EditorGUILayout.ToggleLeft("在 2D Scene 视图显示预览", enabledPreview);
            view = GUILayout.Toolbar(view, Views);
            EditorGUILayout.Space();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("晨雾")) SetSun(65, 21, .72f);
            if (GUILayout.Button("正午")) SetSun(170, 82, .14f);
            if (GUILayout.Button("斜阳")) SetSun(310, 32, .48f);
            EditorGUILayout.EndHorizontal();
            direction = EditorGUILayout.Slider("太阳方位角", direction, 0, 360);
            elevation = EditorGUILayout.Slider("太阳高度角", elevation, 15, 90);
            strength = EditorGUILayout.Slider("投影强度", strength, 0, 1);
            fog = EditorGUILayout.Slider("空气散射", fog, 0, 1);
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();

            EditorGUI.BeginChangeCheck();
            heightScale = EditorGUILayout.Slider("全局高度倍率", heightScale, .4f, 1.6f);
            ridge = EditorGUILayout.Slider("屋脊增高比例", ridge, .05f, .8f);
            EditorGUILayout.Space();
            var selected = Selection.activeTransform;
            EditorGUILayout.LabelField("临时预览", selected ? selected.name : "未选中场景对象");
            Shape shape = (Shape)EditorGUILayout.Popup("选中对象形状", (int)selectedShape, Shapes);
            if (shape != selectedShape) { selectedShape = shape; Refresh(); }
            selectionScale = EditorGUILayout.Slider("选中对象高度倍率", selectionScale, .25f, 2.5f);
            if (EditorGUI.EndChangeCheck()) { rebake = true; SceneView.RepaintAll(); }
            if (GUILayout.Button("重新扫描场景")) Refresh();

            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode)
                EditorGUILayout.HelpBox("请打开 Scene 窗口并切换到 2D 模式。", MessageType.Info);
            else if (!material && enabledPreview && view != 4)
                EditorGUILayout.HelpBox("等待 Scene 重绘。若预览未显示，请检查预览 Shader 是否导入成功。", MessageType.Info);
            else
                EditorGUILayout.HelpBox($"已识别 {proxies.Count} 个代理。自动识别项目中的建筑、树木、摊位与角色。其他对象可选中后指定形状。关闭窗口即撤销显示。", MessageType.Info);
            if (skippedMaps > 0)
                EditorGUILayout.HelpBox("部分 Tilemap 范围过大，已跳过。请选择更小的独立建筑。", MessageType.Warning);
        }

        private void SetSun(float azimuth, float altitude, float density)
        {
            direction = azimuth;
            elevation = altitude;
            fog = density;
            SceneView.RepaintAll();
        }

        private static Shape Classify(Renderer renderer)
        {
            if (renderer is TilemapRenderer)
            {
                string n = renderer.name;
                if (n.StartsWith("Building") || n == "Hospital" || n == "NoodleStore" ||
                    n == "CapsHouse" || n == "Wine" || n == "Seller") return Shape.Roof;
                return Shape.Ignore;
            }

            for (Transform t = renderer.transform; t != null; t = t.parent)
            {
                string n = t.name;
                if (n == "Shadow" || n.Contains("Shadow")) return Shape.Ignore;
                if (n == "Trees") break;
                if (n.StartsWith("Tree") || n.StartsWith("树木")) return Shape.Tree;
                if (n.StartsWith("Stall")) return Shape.Roof;
                if (n.StartsWith("Shrub") || n.StartsWith("Rock") || n.StartsWith("Stone") ||
                    n.StartsWith("PC_") || n.StartsWith("PlayerCharacter")) return Shape.Rock;
            }
            return Shape.Ignore;
        }

        private bool OccupiedBounds(Tilemap map, out Bounds bounds)
        {
            bounds = default;
            BoundsInt cells = map.cellBounds;
            if ((long)cells.size.x * cells.size.y * cells.size.z > 100000)
            {
                skippedMaps++;
                return false;
            }
            bool found = false;
            foreach (Vector3Int p in cells.allPositionsWithin)
            {
                if (!map.HasTile(p)) continue;
                Vector3 origin = map.CellToWorld(p);
                if (!found) bounds = new Bounds(origin, Vector3.zero);
                found = true;
                bounds.Encapsulate(origin);
                bounds.Encapsulate(map.CellToWorld(p + Vector3Int.right));
                bounds.Encapsulate(map.CellToWorld(p + Vector3Int.up));
                bounds.Encapsulate(map.CellToWorld(p + Vector3Int.right + Vector3Int.up));
            }
            return found;
        }

        private RoofSilhouette CaptureMask(Renderer renderer, Bounds bounds, Shape shape)
        {
            if (shape == Shape.Tree && renderer is SpriteRenderer sr &&
                sr.drawMode == SpriteDrawMode.Simple && sr.color.a == 1)
            {
                Matrix4x4 m = sr.localToWorldMatrix;
                if (m.m00 > 0 && m.m11 > 0 && m.m01 == 0 && m.m10 == 0)
                {
                    var key = (sr.sprite, sr.flipX, sr.flipY);
                    if (!treeMasks.TryGetValue(key, out var mask))
                        treeMasks[key] = mask = RoofSilhouette.Capture(sr, bounds, material);
                    return mask;
                }
            }
            return RoofSilhouette.Capture(renderer, bounds, material);
        }

        private void Register(Renderer renderer)
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                SceneVisibilityManager.instance.IsHidden(renderer.gameObject)) return;
            bool selected = Selection.activeTransform && renderer.transform.IsChildOf(Selection.activeTransform);
            Shape shape = selected && selectedShape != Shape.Auto ? selectedShape : Classify(renderer);
            if (shape == Shape.Ignore) return;
            Bounds b = renderer.bounds;
            if (renderer is TilemapRenderer && !OccupiedBounds(renderer.GetComponent<Tilemap>(), out b)) return;
            if (b.size.x < .0001f || b.size.y < .0001f) return;

            // Bounds already include parent transforms, per-instance scale and mirroring.
            float h = b.size.y * (shape == Shape.Roof ? .78f : shape == Shape.Tree ? .94f : .68f);
            bool needsMask = shape == Shape.Roof || shape == Shape.Tree;
            var mask = needsMask ? CaptureMask(renderer, b, shape) : null;
            if (needsMask && mask == null) return;
            proxies.Add(new Proxy { bounds = b, shape = shape, height = h, silhouette = mask, selected = selected });
        }

        private void Scan()
        {
            proxies.Clear();
            treeMasks.Clear();
            skippedMaps = 0;
            foreach (var map in FindObjectsByType<TilemapRenderer>(FindObjectsSortMode.None)) Register(map);
            foreach (var sprite in FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None))
                if (sprite.sprite) Register(sprite);
            // Back to front for overlapping visible surfaces.
            proxies.Sort((a, b) => b.bounds.min.y.CompareTo(a.bounds.min.y));
            Repaint();
        }

        // The front edge and height are local to each occupied vertical span.
        // Its lower 42% is wall and the rest projects to the front roof slope.
        private void RasterizeRoof(Proxy obj, int left, int right, Rect region, int nx, int ny, bool surface)
        {
            Bounds b = obj.bounds;
            RoofSilhouette mask = obj.silhouette;
            for (int x = left; x < right; x++)
            {
                float wx = region.x + (x + .5f) * region.width / nx;
                int column = mask.Column((wx - b.min.x) / b.size.x);
                var spans = mask.Spans(column);
                if (spans == null) continue;
                foreach (var span in spans)
                {
                    float start = mask.Fraction(span.start), end = mask.Fraction(span.end);
                    float foot = b.min.y + start * b.size.y;
                    float size = (end - start) * b.size.y;
                    float peak = (end - start) * obj.height;
                    float depth = size * .44f;
                    int bottom = Mathf.Max(0, Mathf.FloorToInt((foot - region.y) * ny / region.height));
                    int top = Mathf.Min(ny, Mathf.CeilToInt((foot + size - region.y) * ny / region.height));
                    for (int y = bottom; y < top; y++)
                    {
                        int i = x + y * nx;
                        float wy = region.y + (y + .5f) * region.height / ny;
                        float local = wy - foot;
                        if (local < 0 || local >= size) continue;
                        if (!surface)
                        {
                            if (local <= depth)
                            {
                                float profile = 1 - ridge * Mathf.Abs(2 * local / depth - 1);
                                field[i].r = Mathf.Max(field[i].r, peak * profile);
                            }
                            continue;
                        }
                        // A transparent opening reveals the previous receiver, even
                        // if it sits in front of a solid wall in the ground field.
                        if (!mask.Contains(column, (wy - b.min.y) / b.size.y)) continue;
                        float v = local / size;
                        float slope = Mathf.Clamp01((v - .42f) / .58f);
                        float z = peak * ((1 - ridge) * Mathf.Min(v / .42f, 1) + ridge * slope);
                        float gradient = slope > 0 ? 2 * ridge * peak / depth : -1;
                        receivers[i] = new Color(z, local - slope * depth * .5f, gradient, 1);
                    }
                }
            }
        }

        // RGBA holds solid top, canopy bottom/top and opacity in world units.
        // A separate texture records the visible sprite's height and the
        // offset from its projected Y to the point directly below it.
        private void Rasterize(Proxy obj, Rect region, int nx, int ny, bool surface)
        {
            Bounds b = obj.bounds;
            float foot = b.min.y;
            float w = b.extents.x, h = obj.height;
            int left = Mathf.Max(0, Mathf.FloorToInt((b.min.x - region.x) * nx / region.width));
            int right = Mathf.Min(nx, Mathf.CeilToInt((b.max.x - region.x) * nx / region.width));
            if (obj.shape == Shape.Roof)
            {
                RasterizeRoof(obj, left, right, region, nx, ny, surface);
                return;
            }
            bool tree = obj.shape == Shape.Tree;
            float depth = Mathf.Min(w * 1.25f, b.size.y * .65f);
            float center = foot + b.size.y * .06f;
            int bottom = Mathf.Max(0, Mathf.FloorToInt((center - depth * .5f - region.y) * ny / region.height));
            int top = Mathf.Min(ny, Mathf.CeilToInt((b.max.y - region.y) * ny / region.height));
            for (int y = bottom; y < top; y++)
            {
                float wy = region.y + (y + .5f) * region.height / ny;
                float v = (wy - foot) / b.size.y;
                float d = (wy - center) * 2 / depth;
                for (int x = left; x < right; x++)
                {
                    int i = x + y * nx;
                    float wx = region.x + (x + .5f) * region.width / nx;
                    float u = (wx - b.center.x) / w;
                    float r2 = u * u + d * d;
                    if (surface)
                    {
                        if (v < 0 || v >= 1) continue;
                        if (tree)
                        {
                            // Transparent foliage must leave the existing ground
                            // or a tree farther back intact, including leaf gaps.
                            var mask = obj.silhouette;
                            if (!mask.Contains(mask.Column(.5f + .5f * u), v)) continue;
                        }
                        else if (u * u + (2*v - 1) * (2*v - 1) > 1) continue;
                        float offset = wy - center + depth * .5f * Mathf.Sqrt(Mathf.Max(0, 1 - u*u));
                        receivers[i] = new Color(v * h, offset, 0, 1);
                    }
                    else if (tree && r2 <= 1)
                    {
                        float radius = Mathf.Sqrt(1 - r2);
                        if (r2 < .0196f) field[i].r = Mathf.Max(field[i].r, h * .71f);
                        float crown = h * (.73f + .27f * radius);
                        if (crown > field[i].b)
                        {
                            field[i].g = h * (.73f - .32f * radius);
                            field[i].b = crown;
                            field[i].a = .89f;
                        }
                    }
                    else if (!tree && r2 <= 1)
                        field[i].r = Mathf.Max(field[i].r, h * Mathf.Sqrt(1 - r2));
                }
            }
        }

        private static Texture2D DataTexture(int w, int h)
        {
            return new Texture2D(w, h, TextureFormat.RGBAHalf, false, true)
            {
                hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
        }

        private void Bake(Camera cam, int rw, int rh)
        {
            float h = cam.orthographicSize * 2, w = h * cam.aspect;
            Vector2 origin = (Vector2)cam.transform.position - new Vector2(w, h) * .5f;
            // Pad the field to include casters outside the visible rectangle.
            float margin = Mathf.Max(h, w) * .58f;
            extent = new Rect(origin.x - margin, origin.y - margin, w + 2 * margin, h + 2 * margin);
            viewport = new Vector4(margin / extent.width, margin / extent.height, w / extent.width, h / extent.height);
            float density = 960 / Mathf.Max(extent.width, extent.height);
            int nx = Mathf.CeilToInt(extent.width * density), ny = Mathf.CeilToInt(extent.height * density);
            if (!heights || nx != width || ny != height)
            {
                DestroyImmediate(heights);
                width = nx;
                height = ny;
                heights = DataTexture(width, height);
                field = new Color[width * height];
            }
            // Cast shadows on the padded world field. Sample visible silhouettes
            // on the actual preview pixel grid without padding or rescaling.
            var visible = new Rect(origin.x, origin.y, w, h);
            if (!surfaces || surfaces.width != rw || surfaces.height != rh)
            {
                DestroyImmediate(surfaces);
                surfaces = DataTexture(rw, rh);
                receivers = new Color[rw * rh];
            }
            System.Array.Clear(field, 0, field.Length);
            System.Array.Clear(receivers, 0, receivers.Length);
            ceiling = .01f;
            foreach (Proxy original in proxies)
            {
                Proxy obj = original;
                obj.height *= heightScale * (obj.selected ? selectionScale : 1);
                Bounds b = obj.bounds;
                if (!extent.Overlaps(new Rect(b.min.x, b.min.y - b.size.y * .4f, b.size.x, b.size.y * 1.4f))) continue;
                ceiling = Mathf.Max(ceiling, obj.height);
                Rasterize(obj, extent, width, height, false);
                if (visible.Overlaps(new Rect(b.min.x, b.min.y, b.size.x, b.size.y)))
                    Rasterize(obj, visible, rw, rh, true);
            }
            heights.SetPixels(field);
            heights.Apply(false, false);
            surfaces.SetPixels(receivers);
            surfaces.Apply(false, false);
        }

        private void DrawScene(SceneView scene)
        {
            if (!enabledPreview || view == 4 || !scene.in2DMode || Event.current.type != EventType.Repaint) return;
            Camera cam = scene.camera;
            if (!cam || cam.pixelWidth == 0 || cam.pixelHeight == 0) return;
            if (!material)
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
                if (!shader || !shader.isSupported) return;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            float resolution = Mathf.Min(1f, 1536f / Mathf.Max(cam.pixelWidth, cam.pixelHeight));
            int rw = Mathf.Max(1, Mathf.RoundToInt(cam.pixelWidth * resolution));
            int rh = Mathf.Max(1, Mathf.RoundToInt(cam.pixelHeight * resolution));
            if (dirty) Scan();
            if (dirty || rebake || !surfaces || surfaces.width != rw || surfaces.height != rh ||
                lastViewId != scene.GetInstanceID() || cam.transform.position != lastCameraPosition ||
                cam.orthographicSize != lastSize || cam.aspect != lastAspect)
            {
                Bake(cam, rw, rh);
                lastCameraPosition = cam.transform.position;
                lastSize = cam.orthographicSize;
                lastAspect = cam.aspect;
                lastViewId = scene.GetInstanceID();
                dirty = rebake = false;
            }
            if (!overlay || overlay.width != rw || overlay.height != rh)
            {
                DestroyImmediate(overlay);
                overlay = new RenderTexture(rw, rh, 0, RenderTextureFormat.ARGB32)
                    { hideFlags = HideFlags.HideAndDontSave };
            }
            float a = direction * Mathf.Deg2Rad;
            float slope = Mathf.Tan(Mathf.Min(elevation, 89.99f) * Mathf.Deg2Rad);
            material.SetTexture("_Receivers", surfaces);
            material.SetVector("_Viewport", viewport);
            material.SetVector("_Field", new Vector4(1 / extent.width, 1 / extent.height, ceiling, extent.width / width));
            material.SetVector("_Sun", new Vector4(Mathf.Sin(a), Mathf.Cos(a), slope, elevation / 90));
            material.SetVector("_Control", new Vector4(strength, fog, view, 0));
            var old = RenderTexture.active;
            try { Graphics.Blit(heights, overlay, material, 0); }
            finally { RenderTexture.active = old; }

            Handles.BeginGUI();
            try
            {
                float scale = EditorGUIUtility.pixelsPerPoint;
                GUI.DrawTexture(new Rect(0, 0, cam.pixelWidth / scale, cam.pixelHeight / scale), overlay,
                    ScaleMode.StretchToFill, view == 0);
            }
            finally { Handles.EndGUI(); }
        }
    }
}

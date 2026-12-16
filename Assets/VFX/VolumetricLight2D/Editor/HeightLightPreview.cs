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
            public int id;
            public Bounds bounds;
            public Shape shape;
            public float height;
            public RoofSilhouette silhouette;
            public bool selected;
        }

        private readonly List<Proxy> proxies = new List<Proxy>();
        // Identical sprites can share one alpha readback per scan.
        private readonly Dictionary<(Sprite, bool, bool, bool), RoofSilhouette> spriteMasks =
            new Dictionary<(Sprite, bool, bool, bool), RoofSilhouette>();
        private Material material;
        private Texture2D heights, surfaces, owners;
        private Vector2[] casterIds;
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
            DestroyImmediate(owners);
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
            if (renderer is SpriteRenderer sr &&
                sr.drawMode == SpriteDrawMode.Simple && sr.color.a == 1)
            {
                Matrix4x4 m = sr.localToWorldMatrix;
                if (m.m00 > 0 && m.m11 > 0 && m.m01 == 0 && m.m10 == 0)
                {
                    var key = (sr.sprite, sr.flipX, sr.flipY, shape == Shape.Tree);
                    if (!spriteMasks.TryGetValue(key, out var mask))
                        spriteMasks[key] = mask = RoofSilhouette.Capture(sr, bounds, material, shape == Shape.Tree);
                    return mask;
                }
            }
            return RoofSilhouette.Capture(renderer, bounds, material, shape == Shape.Tree);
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
            var mask = CaptureMask(renderer, b, shape);
            if (mask == null) return;
            proxies.Add(new Proxy { id = proxies.Count + 1, bounds = b, shape = shape, height = h, silhouette = mask, selected = selected });
        }

        private void Scan()
        {
            proxies.Clear();
            spriteMasks.Clear();
            skippedMaps = 0;
            foreach (var map in FindObjectsByType<TilemapRenderer>(FindObjectsSortMode.None)) Register(map);
            foreach (var sprite in FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None))
                if (sprite.sprite) Register(sprite);
            // Back to front for overlapping visible surfaces.
            proxies.Sort((a, b) => b.bounds.min.y.CompareTo(a.bounds.min.y));
            Repaint();
        }

        // Keep the owner of each winning layer. A trunk can share a cell
        // with another tree's crown, so a single owner per cell is insufficient.
        private void WriteSolid(int i, float z, int id)
        {
            if (z <= field[i].r) return;
            field[i].r = z;
            casterIds[i].x = id;
        }

        // The front edge and height are local to each occupied vertical span.
        // Roofs have a wall below the front slope. Low props such as shrubs
        // have a rounded profile within the same opaque span.
        private void RasterizeSolid(Proxy obj, int left, int right, Rect region, int nx, int ny, bool surface)
        {
            Bounds b = obj.bounds;
            RoofSilhouette mask = obj.silhouette;
            bool roof = obj.shape == Shape.Roof;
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
                    float depth = size * (roof ? .44f : .65f);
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
                                float d = 2 * local / depth - 1;
                                float profile = roof ? 1 - ridge * Mathf.Abs(d) : Mathf.Sqrt(Mathf.Max(0, 1 - d * d));
                                WriteSolid(i, peak * profile, obj.id);
                            }
                            continue;
                        }
                        // A transparent opening reveals the previous receiver, even
                        // if it sits in front of a solid wall in the ground field.
                        if (!mask.Contains(column, (wy - b.min.y) / b.size.y)) continue;
                        float v = local / size;
                        if (!roof)
                        {
                            float ground = depth * .5f * (1 - Mathf.Sqrt(1 - v * v));
                            receivers[i] = new Color(peak * v, local - ground, 0, obj.id);
                            continue;
                        }
                        float slope = Mathf.Clamp01((v - .42f) / .58f);
                        float z = peak * ((1 - ridge) * Mathf.Min(v / .42f, 1) + ridge * slope);
                        float gradient = slope > 0 ? 2 * ridge * peak / depth : -1;
                        receivers[i] = new Color(z, local - slope * depth * .5f, gradient, obj.id);
                    }
                }
            }
        }

        private void RasterizeTree(Proxy obj, int left, int right, Rect region, int nx, int ny, bool surface)
        {
            Bounds b = obj.bounds;
            var mask = obj.silhouette;
            float root = b.min.y + mask.RootY * b.size.y;
            float trunkX = b.min.x + mask.TrunkX * b.size.x;
            float trunkRadius = mask.TrunkWidth * b.size.x * .5f;
            float depth = Mathf.Min(b.size.x * .42f, b.size.y * .3f);
            int firstRow = Mathf.Max(0, Mathf.FloorToInt((b.min.y - region.y) * ny / region.height));
            int lastRow = Mathf.Min(ny, Mathf.CeilToInt((b.max.y - region.y) * ny / region.height));
            for (int x = left; x < right; x++)
            {
                float wx = region.x + (x + .5f) * region.width / nx;
                float u = (wx - b.min.x) / b.size.x;
                if (u < 0 || u >= 1) continue;
                int column = mask.Column(u);
                if (surface)
                {
                    // Keep the receiver on the upright sprite plane. Using
                    // each leaf column's depth would split neighbouring shadows.
                    for (int y = firstRow; y < lastRow; y++)
                    {
                        float wy = region.y + (y + .5f) * region.height / ny;
                        float v = (wy - b.min.y) / b.size.y;
                        if (!mask.Contains(column, v)) continue;
                        float z = Mathf.Max(0, v - mask.RootY) * obj.height;
                        receivers[x + y * nx] = new Color(z, wy - root, 0, obj.id);
                    }
                    continue;
                }
                var slice = mask.Crown(column);
                float radius = depth * slice.cover;
                float mid = (slice.bottom + slice.top) * .5f;
                float half = (slice.top - slice.bottom) * .5f;
                float dx = wx - trunkX;
                float trunkDepth = Mathf.Sqrt(Mathf.Max(0, trunkRadius * trunkRadius - dx * dx));
                float span = Mathf.Max(radius, trunkDepth);
                int bottom = Mathf.Max(0, Mathf.FloorToInt((root - span - region.y) * ny / region.height));
                int top = Mathf.Min(ny, Mathf.CeilToInt((root + span - region.y) * ny / region.height));
                for (int y = bottom; y < top; y++)
                {
                    int i = x + y * nx;
                    float wy = region.y + (y + .5f) * region.height / ny;
                    // Only the caster needs depth. The trunk ends where the
                    // first dense leaves begin in this column.
                    float dist = Mathf.Abs(wy - root);
                    if (dist < trunkDepth)
                        WriteSolid(i, (slice.bottom - mask.RootY) * obj.height, obj.id);
                    if (dist >= radius) continue;
                    float d = dist / radius;
                    float dz = half * Mathf.Sqrt(1 - d * d);
                    float peak = (mid + dz - mask.RootY) * obj.height;
                    if (peak <= field[i].b) continue;
                    field[i].g = (mid - dz - mask.RootY) * obj.height;
                    field[i].b = peak;
                    field[i].a = .89f;
                    casterIds[i].y = obj.id;
                }
            }
        }

        // RGBA holds solid top, canopy bottom/top and opacity in world units.
        // A separate texture records the visible sprite's height and the
        // offset from its projected Y to the point directly below it.
        private void Rasterize(Proxy obj, Rect region, int nx, int ny, bool surface)
        {
            Bounds b = obj.bounds;
            int left = Mathf.Max(0, Mathf.FloorToInt((b.min.x - region.x) * nx / region.width));
            int right = Mathf.Min(nx, Mathf.CeilToInt((b.max.x - region.x) * nx / region.width));
            if (obj.shape == Shape.Tree)
                RasterizeTree(obj, left, right, region, nx, ny, surface);
            else
                RasterizeSolid(obj, left, right, region, nx, ny, surface);
        }

        private static Texture2D DataTexture(int w, int h, TextureFormat format = TextureFormat.RGBAHalf)
        {
            return new Texture2D(w, h, format, false, true)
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
                DestroyImmediate(owners);
                width = nx;
                height = ny;
                heights = DataTexture(width, height);
                owners = DataTexture(width, height, TextureFormat.RGFloat);
                casterIds = new Vector2[width * height];
                field = new Color[width * height];
            }
            // Cast shadows on the padded world field. Sample visible silhouettes
            // on the actual preview pixel grid without padding or rescaling.
            var visible = new Rect(origin.x, origin.y, w, h);
            // Half precision represents consecutive integer IDs up to 2048.
            var format = proxies.Count <= 2048 ? TextureFormat.RGBAHalf : TextureFormat.RGBAFloat;
            if (!surfaces || surfaces.width != rw || surfaces.height != rh || surfaces.format != format)
            {
                DestroyImmediate(surfaces);
                surfaces = DataTexture(rw, rh, format);
                receivers = new Color[rw * rh];
            }
            System.Array.Clear(field, 0, field.Length);
            System.Array.Clear(casterIds, 0, casterIds.Length);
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
            owners.SetPixelData(casterIds, 0);
            owners.Apply(false, false);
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
            material.SetTexture("_Owners", owners);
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

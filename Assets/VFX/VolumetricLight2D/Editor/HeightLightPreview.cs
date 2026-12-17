using System.Collections.Generic;
using UnityEditor;
using Clock = System.Diagnostics.Stopwatch;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Editor
{
    // Read-only Scene view overlay. No camera, Renderer Feature or scene components.
    internal sealed class HeightLightPreview : EditorWindow
    {
        private static readonly string[] Views = { "合成", "地面高度", "表面受光", "空气散射", "原图", "世界法线", "表面高度", "仅投影" };
        internal static readonly string[] Shapes = { "自动识别", "建筑", "树冠", "岩石", "直立角色", "忽略" };
        private static readonly GUIContent AmbientLabel = new GUIContent("环境亮度", "全阴影时保留的原画比例，散射单独计算。");
        private static readonly GUIContent SkyLabel = new GUIContent("天空补光", "朝上的表面额外保留的原画比例，地面按朝上处理。");
        private static readonly GUIContent TintLabel = new GUIContent("阴影颜色");
        private static readonly GUIContent GlobalLabel = new GUIContent("全局色", "统一为地面、物体和阴影染色，空气散射单独叠加。");
        private static readonly GUIContent GlobalStrengthLabel = new GUIContent("全局色强度", "设为 0 时仅保留双色光影和空气散射。");
        private static readonly GUIContent LightLabel = new GUIContent("亮部颜色");
        private static readonly GUIContent InkLabel = new GUIContent("保留暗纹", "按已识别物体的原画亮度降低暗部染色量，保留线条和纹理。");
        private static readonly GUIContent GradientLabel = new GUIContent("连续渐变比例", "0 保留分段明暗，1 完全连续。中间值混合两条受光曲线，不影响投影柔化。");
        private static readonly Color DefaultShadow = new Color32(0x59, 0x65, 0x87, 255);
        private static readonly Color DefaultGlobal = new Color32(0xda, 0x93, 0x83, 255);
        private const float DefaultGlobalStrength = .05f;
        private const float MaxGlobalStrength = .1f;
        private static readonly Color DefaultLight = new Color32(0xff, 0xe6, 0x9b, 255);

        private struct Proxy
        {
            public int id;
            public Bounds bounds;
            public SpriteVolume volume;
            public bool selected, mirror;
        }

        private readonly List<Proxy> proxies = new List<Proxy>();
        private readonly Dictionary<(Sprite, LightShape), SpriteVolume> volumes =
            new Dictionary<(Sprite, LightShape), SpriteVolume>();
        // A scene change can trigger a full scan even when all roof art
        // stayed unchanged. Keep at most one scan's automatic fits.
        private Dictionary<Object, SpriteVolume> roofs = new Dictionary<Object, SpriteVolume>();
        private float lastThickness, lastRidge;
        private Material material;
        private Texture2D heights, surfaces, owners, normals;
        private Color32[] directions;
        private Vector2[] casterIds;
        private RenderTexture overlay;
        private Color[] field, receivers;
        private Rect extent;
        private int view, width, height;
        private float direction = 310, elevation = 32, strength = .62f, softness = .5f, fog = .48f;
        private float ambient = .35f, skyFill = .15f;
        private Color shadowColor = DefaultShadow, lightColor = DefaultLight;
        private Color globalColor = DefaultGlobal;
        private float globalStrength = DefaultGlobalStrength;
        private bool preserveInk = true, showRamp, rampDirty = true;
        private float gradientBlend;
        private float low = .35f, high = .7f, transition = .2f, lightTint = .17f;
        private readonly Color[] rampPixels = new Color[LightRamp.Size];
        private Texture2D ramp;
        private Vector2 scroll;
        private float heightScale = 1, ridge = .3f, thickness = .85f, selectionScale = 1;
        private LightShape selectedShape;
        private bool dirty = true, rebake = true, enabledPreview = true;
        private float ceiling;
        private Vector4 viewport;
        private Vector3 lastCameraPosition;
        private float lastSize, lastAspect;
        private int lastViewId;
        private int skippedMaps;
        private bool showTimings;
        private double scanMs, bakeMs, fieldMs, surfaceMs, uploadMs, submitMs;
        private static double Elapsed(long start) => (Clock.GetTimestamp() - start) * 1000d / Clock.Frequency;

        [MenuItem("Tools/Tidal Resonance/光影预览")]
        private static void Open()
        {
            var window = GetWindow<HeightLightPreview>("光影预览");
            window.minSize = new Vector2(380, 535);
            window.Show();
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += DrawScene;
            LightStructure.RoofModeChanged += Refresh;
            EditorApplication.hierarchyChanged += Refresh;
            EditorApplication.projectChanged += Refresh;
            Undo.undoRedoPerformed += Refresh;
            ObjectChangeEvents.changesPublished += OnObjectsChanged;
            Refresh();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawScene;
            LightStructure.RoofModeChanged -= Refresh;
            EditorApplication.hierarchyChanged -= Refresh;
            EditorApplication.projectChanged -= Refresh;
            Undo.undoRedoPerformed -= Refresh;
            ObjectChangeEvents.changesPublished -= OnObjectsChanged;
            DestroyImmediate(material);
            DestroyImmediate(normals);
            DestroyImmediate(heights);
            DestroyImmediate(owners);
            DestroyImmediate(surfaces);
            DestroyImmediate(overlay);
            DestroyImmediate(ramp);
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
            if (selectedShape != LightShape.Auto || selectionScale != 1) Refresh();
            selectionScale = 1;
            selectedShape = LightShape.Auto;
            Repaint();
        }

        private void Refresh()
        {
            dirty = true;
            SceneView.RepaintAll();
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUI.BeginChangeCheck();
            enabledPreview = EditorGUILayout.ToggleLeft("在 2D Scene 视图显示预览", enabledPreview);
            view = GUILayout.SelectionGrid(view, Views, 4);
            EditorGUILayout.Space();
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("晨雾")) SetSun(65, 21, .72f);
            if (GUILayout.Button("正午")) SetSun(170, 82, .14f);
            if (GUILayout.Button("斜阳")) SetSun(310, 32, .48f);
            EditorGUILayout.EndHorizontal();
            direction = EditorGUILayout.Slider("太阳方位角", direction, 0, 360);
            elevation = EditorGUILayout.Slider("太阳高度角", elevation, 15, 90);
            strength = EditorGUILayout.Slider("投影强度", strength, 0, 1);
            softness = EditorGUILayout.Slider("投影柔化", softness, 0, 1);
            ambient = EditorGUILayout.Slider(AmbientLabel, ambient, 0, 1);
            skyFill = EditorGUILayout.Slider(SkyLabel, skyFill, 0, 1);
            fog = EditorGUILayout.Slider("空气散射", fog, 0, 1);
            DrawColorControls();
            if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();

            EditorGUI.BeginChangeCheck();
            heightScale = EditorGUILayout.Slider("全局高度倍率", heightScale, .4f, 1.6f);
            if (EditorGUI.EndChangeCheck()) { rebake = true; SceneView.RepaintAll(); }
            EditorGUI.BeginChangeCheck();
            thickness = EditorGUILayout.Slider("体积厚度", thickness, 0, 1.6f);
            ridge = EditorGUILayout.Slider("屋脊增高比例", ridge, .05f, .55f);
            if (LightStructure.HasProfiles) LightStructure.DrawRoofMode();
            if (EditorGUI.EndChangeCheck()) Refresh();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Space();
            var selected = Selection.activeTransform;
            EditorGUILayout.LabelField("临时预览", selected ? selected.name : "未选中场景对象");
            LightShape shape = (LightShape)EditorGUILayout.Popup("选中对象形状", (int)selectedShape, Shapes);
            if (shape != selectedShape) { selectedShape = shape; Refresh(); }
            float multiplier = EditorGUILayout.Slider("选中对象高度倍率", selectionScale, .25f, 2.5f);
            if (selectionScale == 1 && multiplier != 1) Refresh();
            selectionScale = multiplier;
            if (EditorGUI.EndChangeCheck()) { rebake = true; SceneView.RepaintAll(); }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("结构预览")) LightStructureWindow.Open();
            if (GUILayout.Button("重新扫描场景")) Refresh();
            EditorGUILayout.EndHorizontal();

            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode)
                EditorGUILayout.HelpBox("请打开 Scene 窗口并切换到 2D 模式。", MessageType.Info);
            else if (!material && enabledPreview && view != 4)
                EditorGUILayout.HelpBox("等待 Scene 重绘。若预览未显示，请检查预览 Shader 是否导入成功。", MessageType.Info);
            else
                EditorGUILayout.HelpBox($"已识别 {proxies.Count} 个代理。自动识别项目中的建筑、树木、摊位与角色。其他对象可选中后指定形状。关闭窗口即撤销显示。", MessageType.Info);
            if (skippedMaps > 0)
                EditorGUILayout.HelpBox("部分 Tilemap 范围过大，已跳过。请选择更小的独立建筑。", MessageType.Warning);
            showTimings = EditorGUILayout.Foldout(showTimings, "性能采样（最近一次 CPU 耗时）", true);
            if (showTimings)
            {
                EditorGUILayout.LabelField($"扫描 {scanMs:F2} ms    重建 {bakeMs:F2} ms    渲染提交 {submitMs:F2} ms");
                EditorGUILayout.LabelField($"高度场 {fieldMs:F2} ms    表面 {surfaceMs:F2} ms    上传 {uploadMs:F2} ms");
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawColorControls()
        {
            globalColor = EditorGUILayout.ColorField(GlobalLabel, globalColor, true, false, false);
            globalStrength = EditorGUILayout.Slider(GlobalStrengthLabel, globalStrength, 0, MaxGlobalStrength);
            EditorGUILayout.BeginHorizontal();
            showRamp = EditorGUILayout.Foldout(showRamp, "双色设置", true);
            Rect bar = GUILayoutUtility.GetRect(80, 16, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                GUI.DrawTexture(bar, GetRamp(), ScaleMode.StretchToFill, false);
            EditorGUILayout.EndHorizontal();
            if (!showRamp) return;

            lightTint = EditorGUILayout.Slider("亮部染色", lightTint, 0, .6f);
            preserveInk = EditorGUILayout.Toggle(InkLabel, preserveInk);
            EditorGUI.BeginChangeCheck();
            shadowColor = EditorGUILayout.ColorField(TintLabel, shadowColor, true, false, false);
            lightColor = EditorGUILayout.ColorField(LightLabel, lightColor, true, false, false);
            gradientBlend = EditorGUILayout.Slider(GradientLabel, gradientBlend, 0, 1);
            using (new EditorGUI.DisabledScope(gradientBlend >= 1f))
            {
                low = EditorGUILayout.Slider("暗部阈值", low, .05f, Mathf.Min(.8f, high - .05f));
                high = EditorGUILayout.Slider("亮部阈值", high, Mathf.Max(.2f, low + .05f), .95f);
                float limit = Mathf.Min(Mathf.Min(.5f, high - low), 2 * Mathf.Min(low, 1 - high));
                transition = EditorGUILayout.Slider("过渡宽度", Mathf.Min(transition, limit), .01f, limit);
            }
            if (EditorGUI.EndChangeCheck()) rampDirty = true;
            if (GUILayout.Button("恢复默认配色（含全局色）"))
            {
                globalColor = DefaultGlobal;
                globalStrength = DefaultGlobalStrength;
                shadowColor = DefaultShadow;
                lightColor = DefaultLight;
                low = .35f;
                high = .7f;
                transition = .2f;
                lightTint = .17f;
                gradientBlend = 0;
                preserveInk = true;
                rampDirty = true;
                SceneView.RepaintAll();
            }
        }

        private Texture2D GetRamp()
        {
            if (ramp && !rampDirty) return ramp;
            if (!ramp) ramp = DataTexture(LightRamp.Size, 1);
            LightRamp.Build(rampPixels, shadowColor, lightColor,
                gradientBlend, low, high, transition);
            ramp.SetPixels(rampPixels);
            ramp.Apply(false, false);
            rampDirty = false;
            return ramp;
        }

        private void SetSun(float azimuth, float altitude, float density)
        {
            direction = azimuth;
            elevation = altitude;
            fog = density;
            SceneView.RepaintAll();
        }

        internal static LightShape Classify(Renderer renderer)
        {
            if (renderer is TilemapRenderer)
            {
                string n = renderer.name;
                if (n.StartsWith("Building") || n == "Hospital" || n == "NoodleStore" ||
                    n == "CapsHouse" || n == "Wine" || n == "Seller") return LightShape.Roof;
                return LightShape.Ignore;
            }

            for (Transform t = renderer.transform; t != null; t = t.parent)
            {
                string n = t.name;
                if (n == "Shadow" || n.Contains("Shadow")) return LightShape.Ignore;
                if (n == "Trees") break;
                if (n.StartsWith("Tree") || n.StartsWith("树木")) return LightShape.Tree;
                if (n.StartsWith("Stall")) return LightShape.Roof;
                if (n.StartsWith("Shrub") || n.StartsWith("Rock") || n.StartsWith("Stone")) return LightShape.Rock;
                if (n.StartsWith("PC_") || n.StartsWith("Player") || n.StartsWith("NPC")) return LightShape.Upright;
            }
            return LightShape.Ignore;
        }

        private void Register(Renderer renderer, Dictionary<Object, SpriteVolume> previous)
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                SceneVisibilityManager.instance.IsHidden(renderer.gameObject)) return;
            bool selected = Selection.activeTransform && renderer.transform.IsChildOf(Selection.activeTransform);
            var requested = selected ? selectedShape : LightShape.Auto;
            if (requested == LightShape.Ignore) return;
            var shape = requested == LightShape.Auto ? Classify(renderer) : requested;
            var sr = renderer as SpriteRenderer;
            var map = sr ? null : renderer.GetComponent<Tilemap>();
            var b = renderer.bounds;
            bool mirror = false, transformed = false;
            string key;
            if (map)
            {
                var size = map.cellBounds.size;
                if ((long)size.x * size.y * size.z > 100000) { skippedMaps++; return; }
                key = LightStructure.Key(map, true);
                if (shape == LightShape.Ignore && key == null) return;
                if (!RoofSilhouette.MapBounds(map, out b)) return;
            }
            else
            {
                if (!sr.sprite || sr.color.a < .2f || sr.drawMode != SpriteDrawMode.Simple) return;
                var matrix = sr.localToWorldMatrix;
                transformed = Mathf.Abs(matrix.m01) > .00001f || Mathf.Abs(matrix.m10) > .00001f ||
                    (sr.flipY ^ (matrix.m11 < 0));
                mirror = !transformed && (sr.flipX ^ (matrix.m00 < 0));
                key = LightStructure.Key(sr.sprite);
            }
            if (b.size.x < .0001f || b.size.y < .0001f) return;
            var saved = LightStructure.Read(key);
            if (saved != null && requested == LightShape.Auto) shape = saved.shape;
            if (shape == LightShape.Ignore) return;
            SpriteVolume volume;
            if (!sr || transformed || !volumes.TryGetValue((sr.sprite, shape), out volume))
            {
                // A rotated or upside-down instance needs its own world
                // silhouette. A source-space eave is no longer horizontal.
                var image = transformed ? RoofSilhouette.Capture(null, b, material, sr.sprite, sr)
                    : sr ? RoofSilhouette.Capture(null, sr.sprite.bounds, material, sr.sprite)
                    : RoofSilhouette.Capture(map, b, material);
                if (image == null) return;
                Object source = sr && !transformed ? (Object)sr.sprite : renderer;
                bool autoRoof = shape == LightShape.Roof && (transformed || saved?.shape != shape || !LightStructure.UseSavedRoofs);
                if (!autoRoof || !previous.TryGetValue(source, out volume) || !SameImage(image, volume.Image))
                    volume = SpriteVolume.Create(image, shape, transformed ? null : saved, thickness, ridge);
                if (autoRoof) roofs[source] = volume;
                if (sr && !transformed) volumes[(sr.sprite, shape)] = volume;
            }
            proxies.Add(new Proxy { id = proxies.Count + 1, bounds = b, volume = volume, mirror = mirror, selected = selected });
        }

        private static bool SameImage(RoofSilhouette a, RoofSilhouette b)
        {
            if (a.W != b.W || a.H != b.H) return false;
            for (int i = 0; i < a.Pixels.Length; i++)
            {
                var p = a.Pixels[i];
                var q = b.Pixels[i];
                if (p.r != q.r || p.g != q.g || p.b != q.b || p.a != q.a) return false;
            }
            return true;
        }

        private void Scan()
        {
            long started = Clock.GetTimestamp();
            proxies.Clear();
            volumes.Clear();
            var previous = roofs;
            roofs = new Dictionary<Object, SpriteVolume>();
            if (lastThickness != thickness || lastRidge != ridge) previous.Clear();
            lastThickness = thickness;
            lastRidge = ridge;
            skippedMaps = 0;
            foreach (var map in FindObjectsByType<TilemapRenderer>(FindObjectsSortMode.None)) Register(map, previous);
            foreach (var sprite in FindObjectsByType<SpriteRenderer>(FindObjectsSortMode.None)) Register(sprite, previous);
            proxies.Sort((a, b) => b.bounds.min.y.CompareTo(a.bounds.min.y));
            scanMs = Elapsed(started);
            Repaint();
        }

        // World Y increases north, source rows increase south. Keep the
        // projected surface and ground field on their own sampling grids.
        private void Rasterize(Proxy obj, Rect region, int nx, int ny, float gain, bool surface)
        {
            var volume = obj.volume;
            var a = volume.Image;
            var b = obj.bounds;
            float sx = b.size.x / a.W, sy = b.size.y / a.H;
            float dx = region.width / nx, dy = region.height / ny;
            float origin = b.max.y - (volume.Root + .5f) * sy;
            int left = Mathf.Max(0, Mathf.FloorToInt((b.min.x - region.x) / dx));
            int right = Mathf.Min(nx, Mathf.CeilToInt((b.max.x - region.x) / dx));
            int bottom = Mathf.Max(0, Mathf.FloorToInt((b.min.y - region.y) / dy));
            int top = Mathf.Min(ny, Mathf.CeilToInt((b.max.y - region.y) / dy));
            for (int x = left; x < right; x++)
            {
                int col = Mathf.FloorToInt((region.x + (x + .5f) * dx - b.min.x) / sx);
                if ((uint)col >= a.W) continue;
                if (obj.mirror) col = a.W - 1 - col;
                if (surface)
                {
                    for (int y = bottom; y < top; y++)
                    {
                        float world = region.y + (y + .5f) * dy;
                        int row = Mathf.FloorToInt((b.max.y - world) / sy);
                        if ((uint)row >= a.H) continue;
                        int j = row * a.W + col;
                        if (!a.Has(j)) continue;
                        var s = volume.Data[j];
                        int i = x + y * nx;
                        // B stores linear source luminance without reading back the Scene camera.
                        receivers[i] = new Color(s.z * sy * gain, world - origin + s.front * sy,
                            LightRamp.Luminance(a.Pixels[j]), obj.id);
                        Vector3 n = s.normal;
                        n.x *= (obj.mirror ? -1 : 1) * sy / sx;
                        n.z /= gain;
                        n.Normalize();
                        directions[i] = new Color(n.x * .5f + .5f, n.y * .5f + .5f, n.z * .5f + .5f, 1);
                    }
                    continue;
                }

                bool suspended = volume.ContactRows != null && volume.ContactRows[col] < 0;
                // Project each occupied interval into the horizontal ground
                // field. Keep empty space beneath foliage and respect owner
                // IDs for cross-object shadows without self-occlusion.
                for (int row = a.First[col]; row <= a.Last[col]; row++)
                {
                    int j = row * a.W + col;
                    if (!a.Has(j)) continue;
                    var s = volume.Data[j];
                    float z = s.z * sy * gain;
                    int start = Mathf.Max(0, Mathf.FloorToInt((origin - s.front * sy - region.y) / dy));
                    int end = Mathf.Min(ny - 1, Mathf.FloorToInt((origin - s.back * sy - region.y) / dy));
                    bool leaves = volume.IsFoliage(j);
                    for (int y = start; y <= end; y++)
                    {
                        int i = x + y * nx;
                        if (leaves)
                        {
                            if (casterIds[i].y != obj.id)
                            {
                                if (field[i].b >= z) continue;
                                casterIds[i].y = obj.id;
                                field[i].g = field[i].b = z;
                            }
                            field[i].g = Mathf.Min(field[i].g, Mathf.Max(0, z - sy * gain));
                            field[i].b = Mathf.Max(field[i].b, z);
                        }
                        else if (z > 0)
                        {
                            // R/A store the upper/lower solid elevations. G/B
                            // remain independent so foliage can overlap a roof.
                            float low = suspended ? Mathf.Max(0, z - Mathf.Max(sy * gain, dy)) : 0;
                            field[i].a = field[i].r == 0 ? low : Mathf.Min(field[i].a, low);
                            if (z <= field[i].r) continue;
                            field[i].r = z;
                            casterIds[i].x = obj.id;
                        }
                    }
                }
            }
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
            long started = Clock.GetTimestamp();
            fieldMs = surfaceMs = uploadMs = 0;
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
                DestroyImmediate(normals);
                normals = DataTexture(rw, rh, TextureFormat.RGBA32);
                directions = new Color32[rw * rh];
                surfaces = DataTexture(rw, rh, format);
                receivers = new Color[rw * rh];
            }
            System.Array.Clear(field, 0, field.Length);
            System.Array.Clear(casterIds, 0, casterIds.Length);
            System.Array.Clear(receivers, 0, receivers.Length);
            ceiling = .01f;
            foreach (Proxy obj in proxies)
            {
                var v = obj.volume;
                float gain = heightScale * (obj.selected ? selectionScale : 1) * v.Lines.height;
                Bounds b = obj.bounds;
                float unit = b.size.y / v.Image.H;
                float root = b.max.y - (v.Root + .5f) * unit;
                var footprint = Rect.MinMaxRect(b.min.x, root - v.MaxDepth * unit, b.max.x, root - v.MinDepth * unit);
                bool draw = visible.Overlaps(new Rect(b.min.x, b.min.y, b.size.x, b.size.y));
                if (!draw && !extent.Overlaps(footprint)) continue;
                ceiling = Mathf.Max(ceiling, v.Peak * unit * gain);
                long mark = Clock.GetTimestamp();
                Rasterize(obj, extent, width, height, gain, false);
                fieldMs += Elapsed(mark);
                if (!draw) continue;
                mark = Clock.GetTimestamp();
                Rasterize(obj, visible, rw, rh, gain, true);
                surfaceMs += Elapsed(mark);
            }
            long upload = Clock.GetTimestamp();
            normals.SetPixels32(directions);
            normals.Apply(false, false);
            heights.SetPixels(field);
            heights.Apply(false, false);
            owners.SetPixelData(casterIds, 0);
            owners.Apply(false, false);
            surfaces.SetPixels(receivers);
            surfaces.Apply(false, false);
            uploadMs = Elapsed(upload);
            bakeMs = Elapsed(started);
        }

        private void DrawScene(SceneView scene)
        {
            if (!enabledPreview || view == 4 || !scene.in2DMode || Event.current.type != EventType.Repaint) return;
            Camera cam = scene.camera;
            if (!cam || cam.pixelWidth == 0 || cam.pixelHeight == 0) return;
            if (!material)
            {
                Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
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
            material.SetTexture("_Normals", normals);
            material.SetVector("_Viewport", viewport);
            material.SetVector("_Field", new Vector4(1 / extent.width, 1 / extent.height, ceiling, extent.width / width));
            material.SetVector("_Sun", new Vector4(Mathf.Sin(a), Mathf.Cos(a), slope, elevation / 90));
            long submit = Clock.GetTimestamp();
            RenderOverlay(overlay);
            submitMs = Elapsed(submit);
            if (showTimings) Repaint();

            Handles.BeginGUI();
            try
            {
                float scale = EditorGUIUtility.pixelsPerPoint;
                GUI.DrawTexture(new Rect(0, 0, cam.pixelWidth / scale, cam.pixelHeight / scale), overlay,
                    ScaleMode.StretchToFill, view == 0);
            }
            finally { Handles.EndGUI(); }
        }

        private void RenderOverlay(RenderTexture target)
        {
            bool soften = softness > 0 && (view == 0 || view == 2 || view == 7);
            bool scatter = fog > 0 && (view == 0 || view == 3);
            material.SetVector("_Control", new Vector4(strength, fog, view, soften ? softness : 0));
            if (view == 0)
            {
                material.SetVector("_Fill", new Vector4(ambient, skyFill, 0, 0));
                bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                material.SetVector("_ShadowTint", linear ? shadowColor.linear : shadowColor);
                Color globalTint = linear ? globalColor.linear : globalColor;
                globalTint.a = Mathf.Clamp(globalStrength, 0, MaxGlobalStrength);
                material.SetVector("_GlobalTint", globalTint);
                material.SetVector("_RampParams", new Vector4(lightTint, preserveInk ? 1 : 0, 0, 0));
                material.SetTexture("_LightRamp", GetRamp());
            }
            // Keep receiver IDs exact in both filters, including large scenes.
            var format = surfaces.format == TextureFormat.RGBAFloat
                ? RenderTextureFormat.ARGBFloat : RenderTextureFormat.ARGBHalf;
            RenderTexture Buffer()
            {
                var rt = RenderTexture.GetTemporary(target.width, target.height, 0, format, RenderTextureReadWrite.Linear);
                rt.filterMode = FilterMode.Point;
                rt.wrapMode = TextureWrapMode.Clamp;
                return rt;
            }
            var old = RenderTexture.active;
            RenderTexture mask = null, air = null, temp = null;
            void Filter(RenderTexture source, int pass)
            {
                material.SetVector("_BlurAxis", new Vector4(1f / target.width, 0, 0, 0));
                Graphics.Blit(source, temp, material, pass);
                material.SetVector("_BlurAxis", new Vector4(0, 1f / target.height, 0, 0));
                Graphics.Blit(temp, source, material, pass);
            }
            try
            {
                if (soften || scatter) temp = Buffer();
                if (soften)
                {
                    mask = Buffer();
                    Graphics.Blit(heights, mask, material, 2);
                    Filter(mask, 3);
                    material.SetTexture("_ShadowMask", mask);
                }
                if (scatter)
                {
                    air = Buffer();
                    Graphics.Blit(heights, air, material, 4);
                    Filter(air, 5);
                    material.SetTexture("_AirMask", air);
                }
                Graphics.Blit(heights, target, material, 0);
            }
            finally
            {
                RenderTexture.active = old;
                if (temp) RenderTexture.ReleaseTemporary(temp);
                if (air)
                {
                    material.SetTexture("_AirMask", null);
                    RenderTexture.ReleaseTemporary(air);
                }
                if (mask)
                {
                    material.SetTexture("_ShadowMask", null);
                    RenderTexture.ReleaseTemporary(mask);
                }
            }
        }
    }
}

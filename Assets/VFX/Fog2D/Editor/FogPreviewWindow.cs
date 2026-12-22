using TidalResonance.VFX;
using TidalResonance.Characters;
using UnityEditor;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace TidalResonance.Editor
{
    internal sealed class FogPreviewWindow : EditorWindow
    {
        private const string Profiles = "Assets/VFX/Fog2D/Profiles";
        private static readonly string[] Views = { "合成", "雾密度", "流场", "区域过渡", "原图" };
        [SerializeField] private FogMap map;
        private FogPolygon Area => map.areas[selected];
        private FogCategory Category => map.categories[category];
        private int category, variant, tab;
        private FogPolygon draft;
        private static readonly string[] Tabs = { "区域", "类别", "预览" };
        [SerializeField] private string sceneId;
        [SerializeField] private FogRegionProfile profile, loadedProfile;
        [SerializeField] private Vector2 probe;
        [SerializeField] private int selected;
        private bool preview = true, drawBounds = true, follow = true, paused, fullPreview;
        private bool fogOpen = true, motionOpen;
        private Vector2 scroll;
        private int view;
        private double last, lastReport;
        private Camera pending;
        private FogWorld world;
        private static FogPreviewWindow activePreview;

        [MenuItem("Tools/Tidal Resonance/雾区预览")]
        private static void Open()
        {
            var window = GetWindow<FogPreviewWindow>("雾区预览");
            window.minSize = new Vector2(355, 385);
            window.Show();
        }

        private void OnEnable()
        {
            PreviewMapCoverage.Acquire();
            activePreview = this;
            last = EditorApplication.timeSinceStartup;
            SwitchScene();
            if (world == null) Rebuild();
            EditorApplication.update += Tick;
            SceneView.beforeSceneGui += BeforeScene;
            SceneView.duringSceneGui += DrawHandles;
            RenderPipelineManager.endCameraRendering += AfterPipeline;
            Camera.onPostRender += AfterCamera;
        }

        private void OnDisable()
        {
            PreviewMapCoverage.Release();
            if (activePreview == this) activePreview = null;
            EditorApplication.update -= Tick;
            SceneView.beforeSceneGui -= BeforeScene;
            SceneView.duringSceneGui -= DrawHandles;
            RenderPipelineManager.endCameraRendering -= AfterPipeline;
            Camera.onPostRender -= AfterCamera;
            world?.Dispose();
            world = null;
            SceneView.RepaintAll();
        }

        private string ProfilePath => Profiles + "/fog_" + sceneId + ".asset";
        private bool UsingPlayer => follow && Application.isPlaying && PlayerCharacterCore.ActivePlayer;
        private Vector2 Player => UsingPlayer ? PlayerCharacterCore.ActivePlayer.Position : probe;

        private void SwitchScene()
        {
            string path = SceneManager.GetActiveScene().path;
            string key = string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path);
            if (key == sceneId && map?.areas?.Count > 0) return;
            sceneId = key;
            LoadSceneProfile();
        }

        private void Rebuild()
        {
            world?.Dispose();
            world = new FogWorld(map, AssetDatabase.LoadAssetAtPath<Shader>(FogSimulation.ShaderPath), PreviewMapCoverage.Shared);
            Refresh(true);
        }

        private void LoadSceneProfile()
        {
            var asset = string.IsNullOrEmpty(sceneId) ? null : AssetDatabase.LoadAssetAtPath<FogRegionProfile>(ProfilePath);
            if (!asset && !string.IsNullOrEmpty(sceneId))
                asset = AssetDatabase.LoadAssetAtPath<FogRegionProfile>("Assets/VFX/Fog2D/Editor/Profiles/fog_" + sceneId + ".asset");
            LoadProfile(asset, true);
        }

        private void LoadProfile(FogRegionProfile asset, bool sceneFallback = false)
        {
            var next = asset ? asset.Read() : null;
            if (next == null)
            {
                if (!sceneFallback)
                {
                    ShowNotification(new GUIContent("配置无效，已保留当前预览"));
                    return;
                }
                if (asset) ShowNotification(new GUIContent("场景雾区无效，已载入初始区域"));
                asset = null;
                var initial = new FogRegion();
                var scene = SceneView.lastActiveSceneView;
                if (scene) initial.parts[0] = new Rect((Vector2)scene.pivot - new Vector2(8, 5), new Vector2(16, 10));
                next = FogMap.Convert(initial);
            }
            map = next;
            profile = loadedProfile = asset;
            selected = 0;
            category = Area.category;
            variant = Mathf.Max(0, Category.defaultVariant);
            draft = null;
            probe = Area.Interior();
            paused = fullPreview = false;
            Rebuild();
        }

        private void SaveProfile(string path, bool createOnly = false)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (draft != null || !map.Valid())
            {
                ShowNotification(new GUIContent("请完成绘制，检查多边形及类别名称是否有效且不重复"));
                return;
            }
            var asset = AssetDatabase.LoadMainAssetAtPath(path) as FogRegionProfile;
            if ((createOnly || !asset) && System.IO.File.Exists(path))
            {
                ShowNotification(new GUIContent("文件已存在，请使用新名称另存"));
                return;
            }
            bool create = !asset;
            if (create) asset = CreateInstance<FogRegionProfile>();
            else Undo.RecordObject(asset, "保存雾区");
            asset.Store(map);
            if (create) AssetDatabase.CreateAsset(asset, path);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            profile = loadedProfile = asset;
            EditorGUIUtility.PingObject(asset);
            ShowNotification(new GUIContent("已保存雾区，可拖入相机组件"));
        }

        private void DrawProfile()
        {
            using (new EditorGUI.DisabledScope(Application.isPlaying || draft != null))
            {
                profile = (FogRegionProfile)EditorGUILayout.ObjectField("雾区配置", profile, typeof(FogRegionProfile), false);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!profile))
                        if (GUILayout.Button("读取")) { LoadProfile(profile); Refresh(); }
                    using (new EditorGUI.DisabledScope(!profile || profile != loadedProfile || !AssetDatabase.IsMainAsset(profile)))
                        if (GUILayout.Button("更新配置")) SaveProfile(AssetDatabase.GetAssetPath(profile));
                    if (GUILayout.Button("另存运行时配置"))
                        SaveProfile(EditorUtility.SaveFilePanelInProject("另存运行时雾区配置", "FogRegion", "asset",
                            "选择新的雾区配置文件", Profiles), true);
                }
                if (profile && profile != loadedProfile)
                    EditorGUILayout.HelpBox("点击「读取」载入所选配置，会替换当前预览。", MessageType.Info);
            }
        }

        private void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - last < 1.0 / 30) return;
            float dt = (float)System.Math.Min(.1, now - last);
            last = now;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            SwitchScene();
            if (!preview || paused || (Application.isPlaying && EditorApplication.isPaused)) return;
            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode) return;
            world.Step(Player, dt, DebugArea);
            SceneView.RepaintAll();
            if (now - lastReport >= .15) { lastReport = now; Repaint(); }
        }

        private void BeforeScene(SceneView scene)
        {
            if (Event.current.type != EventType.Repaint) return;
            pending = preview && scene.in2DMode && view != 4 ? scene.camera : null;
        }

        private void AfterPipeline(ScriptableRenderContext context, Camera camera) => AfterCamera(camera);

        // Consume the pending camera only once, regardless of window opening order.
        internal static void CompositeBeforeLight(Camera camera)
        {
            if (activePreview) activePreview.AfterCamera(camera);
        }

        internal static IFogDensity DensitySource(Rect viewport)
        {
            var window = activePreview;
            return window && window.preview && window.view == 0 ? window.world?.DensitySource(viewport) : null;
        }

        // Match the lighting preview's camera-completion hook. Never attach a component to a scene.
        private void AfterCamera(Camera camera)
        {
            if (!pending || pending != camera || !camera.targetTexture) return;
            SceneView scene = SceneView.currentDrawingSceneView;
            if (!scene || scene.camera != camera || !scene.in2DMode) return;
            pending = null;
            Vector2 min = camera.ViewportToWorldPoint(new Vector3(0, 0, camera.nearClipPlane));
            Vector2 max = camera.ViewportToWorldPoint(new Vector3(1, 1, camera.nearClipPlane));
            world.Composite(camera.targetTexture, new Rect(min, max - min), view, selected);
        }

        private int DebugArea => view > 0 && view < 4 ? selected : -1;

        private void Refresh(bool reseed = false, float? force = null)
        {
            if (force.HasValue) fullPreview = force.Value > 0;
            if (!paused) fullPreview = false;
            if (fullPreview) force = 1;
            if (preview) world.Step(Player, 0, DebugArea, reseed, force);
            SceneView.RepaintAll();
            Repaint();
        }

        private void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            preview = EditorGUILayout.ToggleLeft("在 2D Scene 视图预览", preview);
            view = GUILayout.Toolbar(view, Views);
            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode)
                EditorGUILayout.HelpBox("请打开 Scene 视图并启用 2D。", MessageType.Info);
            if (world.Error != null) EditorGUILayout.HelpBox(world.Error, MessageType.Error);
            DrawProfile();
            using (new EditorGUI.DisabledScope(draft != null))
                tab = GUILayout.Toolbar(tab, Tabs);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (tab == 0) DrawRegion();
            else if (tab == 1) DrawCategories();
            else DrawPreview();
            EditorGUILayout.EndScrollView();
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(sceneId) || Application.isPlaying || draft != null))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("保存本场景雾区"))
                {
                    if (!AssetDatabase.IsValidFolder(Profiles)) AssetDatabase.CreateFolder("Assets/VFX/Fog2D", "Profiles");
                    SaveProfile(ProfilePath);
                }
                if (GUILayout.Button("读取本场景雾区")) { LoadSceneProfile(); Refresh(); }
            }
            EditorGUILayout.HelpBox("本场景按钮按场景 GUID 读写。切换场景会重新加载，请先保存。", MessageType.None);
            if (EditorGUI.EndChangeCheck()) Refresh();
        }

        private void DrawPreview()
        {
            EditorGUILayout.LabelField("大类预览（不会写入配置）", EditorStyles.boldLabel);
            foreach (var type in map.categories)
            {
                var options = new[] { "跟随默认", "无雾" }.Concat(type.variants.Select(v => v.name)).ToArray();
                int choice = EditorGUILayout.Popup(type.name, (type.preview ?? -2) + 2, options);
                type.preview = choice == 0 ? (int?)null : choice - 2;
            }
            SelectArea();
            using (new EditorGUI.DisabledScope(!preview))
            {
                float progress = world.Progress(selected);
                bool inside = map.categories[Area.category].Active != null && Area.Contains(Player);
                string state = paused ? "暂停" : inside ? (progress < 1 ? "起雾中" : "浓雾") : (progress > 0 ? "散雾中" : "无雾");
                Rect bar = EditorGUILayout.GetControlRect(false, 20);
                EditorGUI.ProgressBar(bar, progress, (inside ? "区内" : "区外") + "  ·  " + state + $"  {progress:P0}");
                follow = EditorGUILayout.ToggleLeft("运行时使用当前玩家位置", follow);
                if (Application.isPlaying && follow && !UsingPlayer)
                    EditorGUILayout.HelpBox("没有受控玩家，暂用模拟位置。", MessageType.Info);
                using (new EditorGUI.DisabledScope(UsingPlayer))
                {
                    Vector2 pos = EditorGUILayout.Vector2Field(UsingPlayer ? "实际玩家" : "模拟玩家（黄色圆点）", Player);
                    if (!UsingPlayer) probe = pos;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("模拟进入")) { probe = Area.Interior(); paused = false; Refresh(); }
                        if (GUILayout.Button("模拟离开"))
                        {
                            Rect area = Area.Bounds(1);
                            probe = new Vector2(area.xMax + .5f, area.center.y);
                            paused = false;
                            Refresh();
                        }
                    }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(paused ? "继续" : "暂停")) { paused = !paused; fullPreview = false; }
                    if (GUILayout.Button("从无雾开始")) { paused = false; Refresh(true, 0); }
                    if (GUILayout.Button("全部起雾并暂停")) { paused = true; Refresh(true, 1); }
                }
            }
        }

        private void SelectArea()
        {
            int index = EditorGUILayout.Popup("当前区域", selected, map.areas.Select(a => a.name).ToArray());
            if (index == selected) return;
            selected = index;
            category = Area.category;
            variant = 0;
        }

        private string[] CategoryNames => map.categories.Select(c => c.name).ToArray();

        private void DrawRegion()
        {
            drawBounds = EditorGUILayout.ToggleLeft("显示并编辑轮廓", drawBounds);
            if (draft != null)
            {
                preview = drawBounds = true;
                draft.name = EditorGUILayout.TextField("区域名", draft.name);
                draft.category = EditorGUILayout.Popup("雾大类", draft.category, CategoryNames);
                EditorGUILayout.HelpBox($"已绘制 {draft.vertices.Count}/{FogPolygon.Limit} 个点。单击布点，点击起点闭合。不能自交。", MessageType.Info);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("撤回一点") && draft.vertices.Count > 0) draft.vertices.RemoveAt(draft.vertices.Count - 1);
                    if (GUILayout.Button("闭合")) FinishDrawing();
                    if (GUILayout.Button("取消")) draft = null;
                }
                return;
            }
            SelectArea();
            Area.name = EditorGUILayout.TextField("区域名", Area.name);
            int type = EditorGUILayout.Popup("绑定大类", Area.category, CategoryNames);
            if (type != Area.category)
            {
                Area.category = category = type;
                variant = 0;
                Rebuild();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("绘制新区域"))
                {
                    draft = new FogPolygon { name = "区域 " + (map.areas.Count + 1), category = Area.category };
                    preview = drawBounds = true;
                    SceneView.RepaintAll();
                }
                using (new EditorGUI.DisabledScope(map.areas.Count == 1))
                    if (GUILayout.Button("删除区域"))
                    {
                        map.areas.RemoveAt(selected);
                        selected = Mathf.Min(selected, map.areas.Count - 1);
                        category = Area.category;
                        variant = 0;
                        Rebuild();
                    }
            }
            EditorGUILayout.HelpBox("拖动方点调整顶点，拖动中心圆点平移。点击边线插入顶点，Shift + 单击顶点删除。调试视图显示当前区域。", MessageType.Info);
            var points = Area.vertices;
            for (int i = 0; i < points.Count; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Vector2 value = EditorGUILayout.Vector2Field((i + 1).ToString(), points[i]);
                    if (value != points[i]) MoveVertex(i, value);
                    using (new EditorGUI.DisabledScope(points.Count <= 3))
                        if (GUILayout.Button("−", GUILayout.Width(24))) { RemoveVertex(i); break; }
                }
            }
        }

        private static string Unique(IEnumerable<string> names, string root)
        {
            var used = new HashSet<string>(names);
            string name = root;
            for (int i = 2; used.Contains(name); i++) name = root + " " + i;
            return name;
        }

        private void DrawCategories()
        {
            int next = EditorGUILayout.Popup("雾大类", category, CategoryNames);
            if (next != category) { category = next; variant = Mathf.Max(0, Category.defaultVariant); }
            using (new EditorGUILayout.HorizontalScope())
            {
                bool add = GUILayout.Button("新增大类");
                bool copy = GUILayout.Button("复制大类");
                if (add || copy)
                {
                    var c = add ? new FogCategory() : JsonUtility.FromJson<FogCategory>(JsonUtility.ToJson(Category));
                    c.name = Unique(CategoryNames, add ? "新大类" : Category.name + " 副本");
                    category = map.categories.Count;
                    map.categories.Add(c);
                    variant = 0;
                }
                using (new EditorGUI.DisabledScope(map.areas.Any(a => a.category == category)))
                    if (GUILayout.Button("删除大类"))
                    {
                        map.categories.RemoveAt(category);
                        foreach (var area in map.areas) if (area.category > category) area.category--;
                        category = variant = 0;
                    }
            }
            var region = Category;
            region.name = EditorGUILayout.DelayedTextField("大类名称", region.name);
            var variants = region.variants;
            string[] labels = variants.Select(v => v.name).ToArray();
            region.defaultVariant = EditorGUILayout.Popup("默认表现", region.defaultVariant + 1,
                new[] { "无雾" }.Concat(labels).ToArray()) - 1;
            EditorGUILayout.Space();
            int choice = EditorGUILayout.Popup("编辑小类", variant, labels);
            if (choice != variant) region.preview = variant = choice;
            using (new EditorGUILayout.HorizontalScope())
            {
                bool add = GUILayout.Button("新增小类");
                bool copy = GUILayout.Button("复制小类");
                if (add || copy)
                {
                    var v = add ? new FogVariant() : JsonUtility.FromJson<FogVariant>(JsonUtility.ToJson(variants[variant]));
                    v.name = Unique(labels, add ? "新小类" : v.name + " 副本");
                    region.preview = variant = variants.Count;
                    variants.Add(v);
                }
                using (new EditorGUI.DisabledScope(variants.Count == 1))
                    if (GUILayout.Button("删除小类"))
                    {
                        variants.RemoveAt(variant);
                        if (region.defaultVariant == variant) region.defaultVariant = 0;
                        else if (region.defaultVariant > variant) region.defaultVariant--;
                        region.preview = null;
                        variant = 0;
                    }
            }
            var style = variants[variant];
            style.name = EditorGUILayout.DelayedTextField("小类名称", style.name);
            style.tint = EditorGUILayout.ColorField(new GUIContent("雾颜色"), style.tint, true, false, false);
            style.density = Percent("雾浓度", style.density, 0, 50);
            style.coverage = Percent("覆盖率", style.coverage);
            if (GUILayout.Button("预览此小类")) { region.preview = variant; Refresh(); }
            EditorGUILayout.LabelField("当前表现", region.Active?.name ?? "无雾");
            if (string.IsNullOrWhiteSpace(region.name) || map.categories.Count(c => c.name == region.name) > 1 ||
                string.IsNullOrWhiteSpace(style.name) || style.name == "无雾" || variants.Count(v => v.name == style.name) > 1)
                EditorGUILayout.HelpBox("大类名和同组小类名不能为空或重复。「无雾」为内置小类。", MessageType.Warning);
            EditorGUILayout.LabelField("大类共享参数", EditorStyles.boldLabel);
            DrawEdge(region);
            region.rise = EditorGUILayout.Slider("起雾时长（秒）", region.rise, .5f, 60);
            region.fall = EditorGUILayout.Slider("散雾时长（秒）", region.fall, .5f, 60);
            fogOpen = EditorGUILayout.Foldout(fogOpen, "雾团与外观", true);
            if (fogOpen) DrawAppearance(region);
            motionOpen = EditorGUILayout.Foldout(motionOpen, "雾与涡流运动", true);
            if (motionOpen) DrawMotion(region);
        }

        private static void DrawEdge(FogCategory region)
        {
            region.border = EditorGUILayout.Slider("边界单侧宽度", region.border, .1f, 16);
            EditorGUI.BeginChangeCheck();
            region.edgeDensity = EdgeCurve("浓度过渡", region.edgeDensity, Color.cyan);
            region.edgeCoverage = EdgeCurve("覆盖率过渡", region.edgeCoverage, Color.yellow);
            if (EditorGUI.EndChangeCheck()) region.edgeRevision++;

            var range = region.breakupRange;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("打散区间", GUILayout.Width(65));
                range.x = Mathf.Clamp(EditorGUILayout.FloatField(range.x, GUILayout.Width(45)), 0, range.y);
                EditorGUILayout.MinMaxSlider(ref range.x, ref range.y, 0, 1);
                range.y = Mathf.Clamp(EditorGUILayout.FloatField(range.y, GUILayout.Width(45)), range.x, 1);
            }
            region.breakupRange = range;
            EditorGUILayout.LabelField("横轴  0 内侧 · 0.5 青线 · 1 外侧。纵轴为保留比例。仅区间内随雾纹起伏，两端重合可关闭打散。", EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("重置过渡曲线和打散区间"))
            {
                region.ResetEdge();
                GUI.changed = true;
            }
        }

        private static AnimationCurve EdgeCurve(string label, AnimationCurve curve, Color color)
        {
            EditorGUI.BeginChangeCheck();
            curve = EditorGUILayout.CurveField(label, curve, color, new Rect(0, 0, 1, 1));
            if (!EditorGUI.EndChangeCheck()) return curve;
            // Keep the core continuous and the outer limit transparent. Preserve edited tangents.
            if (curve == null || curve.length < 2) return AnimationCurve.EaseInOut(0, 1, 1, 0);
            var keys = curve.keys;
            keys[0].time = 0;
            keys[0].value = 1;
            keys[keys.Length - 1].time = 1;
            keys[keys.Length - 1].value = 0;
            curve.keys = keys;
            return curve;
        }

        private static float Percent(string label, float value, int min = 0, int max = 100)
            => EditorGUILayout.IntSlider(label + " (%)", Mathf.RoundToInt(value * 100), min, max) * .01f;

        private void DrawAppearance(FogCategory region)
        {
            region.softness = Percent("雾团柔和度", region.softness, 20, 50);
            EditorGUI.BeginChangeCheck();
            region.size = EditorGUILayout.Slider("雾团尺度", region.size, .3f, 3.5f);
            region.horizontalStretch = EditorGUILayout.Slider("雾团横向拉伸 (×)", region.horizontalStretch, 1, 8);
            region.retention = Percent("雾纹细节保留", region.retention);
            region.patchSize = EditorGUILayout.Slider("浓淡分区大小", region.patchSize, 1, 24);
            region.variation = Percent("局部浓淡差异", region.variation);
            if (EditorGUI.EndChangeCheck()) Refresh(true);
            region.incoming = Percent("随风补雾量", region.incoming);
            region.refraction = Percent("雾内背景折射", region.refraction, 1, 10);
            EditorGUILayout.HelpBox("分区固定在地图上，浓雾处先起、后散。补雾量控制上风口吹入的雾，需要播放一段时间才会到达区内。", MessageType.None);
        }

        private void DrawMotion(FogCategory region)
        {
            region.speed = EditorGUILayout.Slider("雾移动速度", region.speed, .5f, 1.5f);
            region.angle = EditorGUILayout.Slider("雾移动方向 (°)", region.angle, 0, 360);
            region.Bend = Percent("雾受涡流影响", region.Bend, 0, FogSettings.MaxBendPercent);
            region.eddy = EditorGUILayout.Slider("涡流尺度", region.eddy, .4f, 2.5f);
            region.stretch = EditorGUILayout.Slider("沿流向拉伸", region.stretch, 1, 2.5f);
            region.power = Percent("湍流强度", region.power);
            region.detail = Percent("涡流细节", region.detail);
            region.wind = EditorGUILayout.Slider("流场位移速度", region.wind, 0, 1);
            region.heading = EditorGUILayout.Slider("流场朝向 (°)", region.heading, 0, 360);
            region.evolution = EditorGUILayout.Slider("涡流演化速度", region.evolution, 0, 2);
        }

        private void FinishDrawing()
        {
            if (!draft.Valid())
            {
                ShowNotification(new GUIContent("至少需要三个顶点，边线不能相交或重合"));
                return;
            }
            selected = map.areas.Count;
            category = draft.category;
            variant = 0;
            map.areas.Add(draft);
            draft = null;
            probe = Area.Interior();
            Rebuild();
        }

        private void MoveVertex(int index, Vector2 value)
        {
            var points = Area.vertices;
            Vector2 old = points[index];
            points[index] = value;
            if (!Area.Valid()) points[index] = old;
            else Refresh();
        }

        private void RemoveVertex(int index)
        {
            var points = Area.vertices;
            Vector2 old = points[index];
            points.RemoveAt(index);
            if (!Area.Valid()) points.Insert(index, old);
            else Refresh();
        }

        private static Vector2 Drag(Vector2 point, float scale, Handles.CapFunction cap)
            => Handles.Slider2D(point, Vector3.forward, Vector3.right, Vector3.up,
                HandleUtility.GetHandleSize(point) * scale, cap, Vector2.zero);

        private static float Distance(Vector2 point) =>
            Vector2.Distance(Event.current.mousePosition, HandleUtility.WorldToGUIPoint(point));

        private void DrawHandles(SceneView scene)
        {
            if (Event.current.type == EventType.Repaint) pending = null;
            if (!preview || !scene.in2DMode) return;
            if (drawBounds)
            {
                for (int i = 0; i < map.areas.Count; i++)
                {
                    var area = map.areas[i];
                    var color = Color.HSVToRGB((.45f + area.category * .618f) % 1, .8f, 1);
                    color.a = i == selected ? 1 : .55f;
                    using (new Handles.DrawingScope(color))
                    {
                        var v = area.vertices;
                        for (int j = 0; j < v.Count; j++) Handles.DrawLine(v[j], v[(j+1) % v.Count], i == selected ? 3 : 1);
                        Handles.Label(v[0], area.name + " · " + map.categories[area.category].name);
                    }
                }
                if (tab == 0)
                {
                    using (new Handles.DrawingScope(Color.cyan))
                        EditScene(scene);
                }
            }
            if (draft != null || tab == 0) return;
            using (new Handles.DrawingScope(new Color(1, .78f, .15f)))
            {
                if (UsingPlayer) Handles.DrawWireDisc(Player, Vector3.forward, HandleUtility.GetHandleSize(Player) * .11f);
                else
                {
                    EditorGUI.BeginChangeCheck();
                    probe = Drag(probe, .12f, Handles.DotHandleCap);
                    if (EditorGUI.EndChangeCheck()) Repaint();
                }
                Handles.Label((Vector3)Player + Vector3.up * HandleUtility.GetHandleSize(Player) * .14f,
                    UsingPlayer ? "玩家" : "模拟玩家");
            }
        }

        private void EditScene(SceneView scene)
        {
            Event e = Event.current;
            var ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
            if (!new Plane(Vector3.forward, 0).Raycast(ray, out float distance)) return;
            Vector2 mouse = ray.GetPoint(distance);
            bool click = e.type == EventType.MouseDown && e.button == 0 && !e.alt && GUIUtility.hotControl == 0;
            if (draft != null)
            {
                var v = draft.vertices;
                if (e.type == EventType.Layout) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
                if (e.type == EventType.MouseMove) scene.Repaint();
                for (int i = 0; i < v.Count; i++)
                {
                    Handles.DrawWireDisc(v[i], Vector3.forward, HandleUtility.GetHandleSize(v[i]) * (i == 0 ? .09f : .04f));
                    Handles.DrawLine(v[i], i + 1 < v.Count ? v[i + 1] : mouse);
                }
                if (v.Count >= 2) Handles.DrawDottedLine(mouse, v[0], 4);
                if (click)
                {
                    if (v.Count >= 3 && Distance(v[0]) < 10) FinishDrawing();
                    else if (v.Count < FogPolygon.Limit) v.Add(mouse);
                    else ShowNotification(new GUIContent("顶点数已达上限"));
                    e.Use();
                    Repaint();
                }
                if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
                {
                    draft = null;
                    e.Use();
                    Repaint();
                }
                return;
            }
            var points = Area.vertices;
            Vector2 center = Area.Bounds(0).center;
            if (click)
            {
                int vertex = points.FindIndex(p => Distance(p) < 10);
                if (vertex >= 0 && e.shift)
                {
                    RemoveVertex(vertex);
                    e.Use();
                    return;
                }
                if (vertex < 0 && Distance(center) > 10 && points.Count < FogPolygon.Limit)
                {
                    for (int i = 0; i < points.Count; i++)
                    {
                        Vector2 a = points[i], b = points[(i + 1) % points.Count];
                        if (HandleUtility.DistanceToLine(a, b) > 5) continue;
                        var edge = b - a;
                        points.Insert(i + 1, a + edge * Mathf.Clamp01(Vector2.Dot(mouse - a, edge) / edge.sqrMagnitude));
                        if (!Area.Valid()) points.RemoveAt(i + 1);
                        e.Use();
                        Refresh();
                        return;
                    }
                }
            }
            for (int i = 0; i < points.Count; i++)
            {
                Vector2 value = Drag(points[i], .08f, Handles.RectangleHandleCap);
                if (value != points[i]) MoveVertex(i, value);
            }
            Vector2 shift = Drag(center, .09f, Handles.DotHandleCap) - center;
            if (shift != Vector2.zero)
            {
                for (int i = 0; i < points.Count; i++) points[i] += shift;
                Refresh();
            }
        }
    }
}

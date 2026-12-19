using TidalResonance.VFX;
using TidalResonance.Characters;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace TidalResonance.Editor
{
    internal sealed class FogPreviewWindow : EditorWindow
    {
        private const string Profiles = "Assets/VFX/Fog2D/Profiles";
        private static readonly string[] Views = { "合成", "雾密度", "流场", "区域过渡", "原图" };
        [SerializeField] private FogRegion region = new FogRegion();
        [SerializeField] private string sceneId;
        [SerializeField] private FogRegionProfile profile, loadedProfile;
        [SerializeField] private Vector2 probe;
        [SerializeField] private int selected;
        [SerializeField] private float progress;
        private bool preview = true, drawBounds = true, follow = true, paused;
        private bool shapeOpen = true, fogOpen = true, motionOpen;
        private Vector2 scroll;
        private int view;
        private double last, lastReport;
        private Camera pending;
        private FogSimulation simulation;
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
            simulation = new FogSimulation(AssetDatabase.LoadAssetAtPath<Shader>(FogSimulation.ShaderPath), PreviewMapCoverage.Shared);
            activePreview = this;
            last = EditorApplication.timeSinceStartup;
            SwitchScene();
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
            simulation?.Dispose();
            SceneView.RepaintAll();
        }

        private string ProfilePath => Profiles + "/fog_" + sceneId + ".asset";
        private bool UsingPlayer => follow && Application.isPlaying && PlayerCharacterCore.ActivePlayer;
        private Vector2 Player => UsingPlayer ? PlayerCharacterCore.ActivePlayer.Position : probe;

        private void SwitchScene()
        {
            string path = SceneManager.GetActiveScene().path;
            string key = string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path);
            if (key == sceneId && region != null && region.parts.Count > 0)
            {
                selected = Mathf.Clamp(selected, 0, region.parts.Count - 1);
                return;
            }
            sceneId = key;
            LoadSceneProfile();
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
            if (asset && asset.region?.parts != null && asset.region.parts.Count > 0 && asset.region.parts.Count <= FogRegion.MaxParts)
                region = JsonUtility.FromJson<FogRegion>(JsonUtility.ToJson(asset.region));
            else if (sceneFallback)
            {
                asset = null;
                region = new FogRegion();
                var scene = SceneView.lastActiveSceneView;
                if (scene) region.parts[0] = new Rect((Vector2)scene.pivot - new Vector2(8, 5), new Vector2(16, 10));
            }
            else
            {
                ShowNotification(new GUIContent("雾区范围无效，已保留当前预览"));
                return;
            }
            profile = loadedProfile = asset;
            selected = 0;
            probe = region.parts[0].center;
            progress = 0;
            simulation.NeedsSeed = true;
            Repaint();
        }

        private void SaveProfile(string path, bool createOnly = false)
        {
            if (string.IsNullOrEmpty(path)) return;
            var asset = AssetDatabase.LoadMainAssetAtPath(path) as FogRegionProfile;
            if ((createOnly || !asset) && System.IO.File.Exists(path))
            {
                ShowNotification(new GUIContent("文件已存在，请使用新名称另存"));
                return;
            }
            bool create = !asset;
            if (create) asset = CreateInstance<FogRegionProfile>();
            else Undo.RecordObject(asset, "保存雾区");
            asset.region = JsonUtility.FromJson<FogRegion>(JsonUtility.ToJson(region));
            asset.region.Bend = region.Bend;
            if (create) AssetDatabase.CreateAsset(asset, path);
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            profile = loadedProfile = asset;
            EditorGUIUtility.PingObject(asset);
            ShowNotification(new GUIContent("已保存雾区，可拖入相机组件"));
        }

        private void DrawProfile()
        {
            using (new EditorGUI.DisabledScope(Application.isPlaying))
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
            if (preview && paused && simulation.NeedsSeed && simulation.Error == null) Refresh();
            if (!preview || paused || (Application.isPlaying && EditorApplication.isPaused)) return;
            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode) return;
            bool inside = region.Contains(Player);
            if (inside || progress > 0 || !simulation.Ready || simulation.NeedsSeed)
            {
                progress = region.Advance(progress, inside, dt);
                simulation.Step(region, progress, dt);
                SceneView.RepaintAll();
            }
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

        internal static FogSimulation DensitySource(Rect viewport)
        {
            var window = activePreview;
            if (!window || !window.preview || window.view != 0 || window.progress <= 0) return null;
            var sim = window.simulation;
            if (!sim.Ready || sim.NeedsSeed) sim.Step(window.region, window.progress, 0);
            return sim.Covers(viewport) ? sim : null;
        }

        // Match the lighting preview's camera-completion hook. Never attach a component to a scene.
        private void AfterCamera(Camera camera)
        {
            if (!pending || pending != camera || !camera.targetTexture) return;
            SceneView scene = SceneView.currentDrawingSceneView;
            if (!scene || scene.camera != camera || !scene.in2DMode) return;
            pending = null;
            if (view == 0 && progress <= 0) return;
            if (!simulation.Ready || simulation.NeedsSeed) simulation.Step(region, progress, 0);
            Vector2 min = camera.ViewportToWorldPoint(new Vector3(0, 0, camera.nearClipPlane));
            Vector2 max = camera.ViewportToWorldPoint(new Vector3(1, 1, camera.nearClipPlane));
            simulation.Composite(camera.targetTexture, new Rect(min, max - min), view);
        }

        private void Refresh(bool reseed = false)
        {
            simulation.NeedsSeed |= reseed;
            if (preview) simulation.Step(region, progress, 0);
            SceneView.RepaintAll();
            Repaint();
        }

        private void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            preview = EditorGUILayout.ToggleLeft("在 2D Scene 视图预览", preview);
            view = GUILayout.Toolbar(view, Views);
            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode)
                EditorGUILayout.HelpBox("打开 Scene 视图并启用 2D。预览不会改动场景或 Game 相机。", MessageType.Info);
            if (simulation.Error != null) EditorGUILayout.HelpBox(simulation.Error, MessageType.Error);

            using (new EditorGUI.DisabledScope(!preview))
            {
                bool inside = region.Contains(Player);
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
                        if (GUILayout.Button("模拟进入")) { probe = region.parts[selected].center; paused = false; Refresh(); }
                        if (GUILayout.Button("模拟离开"))
                        {
                            Rect area = region.Bounds(region.border);
                            probe = new Vector2(area.xMax + .5f, area.center.y);
                            paused = false;
                            Refresh();
                        }
                    }
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(paused ? "继续" : "暂停")) paused = !paused;
                    if (GUILayout.Button("从无雾开始")) { progress = 0; paused = false; Refresh(true); }
                    if (GUILayout.Button("查看浓雾")) { progress = 1; paused = true; Refresh(true); }
                }
            }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            DrawProfile();
            shapeOpen = EditorGUILayout.Foldout(shapeOpen, "地图范围与起散", true);
            if (shapeOpen) DrawRegion();
            fogOpen = EditorGUILayout.Foldout(fogOpen, "混合起雾与外观", true);
            if (fogOpen) DrawAppearance();
            motionOpen = EditorGUILayout.Foldout(motionOpen, "雾与涡流运动", true);
            if (motionOpen) DrawMotion();
            EditorGUILayout.EndScrollView();
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(sceneId) || Application.isPlaying))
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

        private void DrawRegion()
        {
            drawBounds = EditorGUILayout.ToggleLeft("显示并编辑范围与模拟玩家", drawBounds);
            EditorGUILayout.HelpBox("青框内触发起雾，跨出青框开始散雾。外侧虚线是淡雾的最远范围。多个矩形拼成同一片雾区。", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (region.parts.Count == 1) EditorGUILayout.LabelField("编辑矩形  1");
                else selected = EditorGUILayout.IntSlider("编辑矩形", selected + 1, 1, region.parts.Count) - 1;
                using (new EditorGUI.DisabledScope(region.parts.Count >= FogRegion.MaxParts))
                {
                    if (GUILayout.Button("添加", GUILayout.Width(48)))
                    {
                        Rect copy = region.parts[selected];
                        copy.x += copy.width * .75f;
                        selected = region.parts.Count;
                        region.parts.Add(copy);
                        GUI.changed = true;
                    }
                }
                using (new EditorGUI.DisabledScope(region.parts.Count == 1))
                {
                    if (GUILayout.Button("移除", GUILayout.Width(48)))
                    {
                        region.parts.RemoveAt(selected);
                        selected = Mathf.Min(selected, region.parts.Count - 1);
                        GUI.changed = true;
                    }
                }
            }
            var part = region.parts[selected];
            Vector2 center = EditorGUILayout.Vector2Field("中心（世界坐标）", part.center);
            Vector2 size = EditorGUILayout.Vector2Field("宽高（世界单位）", part.size);
            part.size = Vector2.Max(size, Vector2.one * .25f);
            part.center = center;
            var scene = SceneView.lastActiveSceneView;
            using (new EditorGUI.DisabledScope(!scene))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("移至视图中心")) { part.center = scene.pivot; GUI.changed = true; }
                if (GUILayout.Button("定位雾区")) scene.Frame(new Bounds(part.center, part.size + 2 * Vector2.one * region.border), false);
            }
            region.parts[selected] = part;
            region.border = EditorGUILayout.Slider("外侧淡雾宽度", region.border, .1f, 16);
            region.rise = EditorGUILayout.Slider("起雾时长（秒）", region.rise, .5f, 60);
            region.fall = EditorGUILayout.Slider("散雾时长（秒）", region.fall, .5f, 60);
        }

        private static float Percent(string label, float value, int min = 0, int max = 100)
            => EditorGUILayout.IntSlider(label + " (%)", Mathf.RoundToInt(value * 100), min, max) * .01f;

        private void DrawAppearance()
        {
            region.tint = EditorGUILayout.ColorField(new GUIContent("雾颜色"), region.tint, true, false, false);
            region.density = Percent("雾浓度", region.density, 0, 50);
            region.coverage = Percent("覆盖率", region.coverage);
            region.softness = Percent("雾团柔和度", region.softness, 20, 50);
            EditorGUI.BeginChangeCheck();
            region.size = EditorGUILayout.Slider("雾团尺度", region.size, .3f, 3.5f);
            region.horizontalStretch = EditorGUILayout.Slider("雾团横向拉伸 (×)", region.horizontalStretch, 1, 8);
            region.retention = Percent("雾纹细节保留", region.retention);
            region.patchSize = EditorGUILayout.Slider("浓淡分区大小", region.patchSize, 1, 24);
            region.variation = Percent("局部浓淡差异", region.variation);
            if (EditorGUI.EndChangeCheck()) simulation.NeedsSeed = true;
            region.incoming = Percent("随风补雾量", region.incoming);
            region.refraction = Percent("雾内背景折射", region.refraction, 1, 10);
            EditorGUILayout.HelpBox("分区固定在地图上，浓雾处先起、后散。补雾量控制上风口吹入的雾，需要播放一段时间才会到达区内。", MessageType.None);
        }

        private void DrawMotion()
        {
            region.speed = EditorGUILayout.Slider("雾移动速度", region.speed, .5f, 1.5f);
            region.angle = EditorGUILayout.Slider("雾移动方向 (°)", region.angle, 0, 360);
            region.Bend = Percent("雾受涡流影响", region.Bend, 0, FogRegion.MaxBendPercent);
            region.eddy = EditorGUILayout.Slider("涡流尺度", region.eddy, .4f, 2.5f);
            region.stretch = EditorGUILayout.Slider("沿流向拉伸", region.stretch, 1, 2.5f);
            region.power = Percent("湍流强度", region.power);
            region.detail = Percent("涡流细节", region.detail);
            region.wind = EditorGUILayout.Slider("流场位移速度", region.wind, 0, 1);
            region.heading = EditorGUILayout.Slider("流场朝向 (°)", region.heading, 0, 360);
            region.evolution = EditorGUILayout.Slider("涡流演化速度", region.evolution, 0, 2);
        }

        private static Vector2 Drag(Vector2 point, float scale, Handles.CapFunction cap)
            => Handles.Slider2D(point, Vector3.forward, Vector3.right, Vector3.up,
                HandleUtility.GetHandleSize(point) * scale, cap, Vector2.zero);

        private void DrawHandles(SceneView scene)
        {
            if (Event.current.type == EventType.Repaint) pending = null;
            if (!preview || !drawBounds || !scene.in2DMode) return;
            using (new Handles.DrawingScope(new Color(.2f, 1, .85f)))
            {
                for (int i = 0; i < region.parts.Count; i++)
                {
                    var r = region.parts[i];
                    var color = Handles.color;
                    color.a = i == selected ? 1 : .5f;
                    Handles.DrawSolidRectangleWithOutline(r, Color.clear, color);
                    DrawBorder(r, region.border);
                }
                Rect part = region.parts[selected];
                EditorGUI.BeginChangeCheck();
                Vector2 min = Drag(part.min, .08f, Handles.RectangleHandleCap);
                Vector2 max = Drag(part.max, .08f, Handles.RectangleHandleCap);
                Vector2 shift = Drag(part.center + Vector2.up * part.height * .5f, .09f, Handles.DotHandleCap)
                    - (part.center + Vector2.up * part.height * .5f);
                if (EditorGUI.EndChangeCheck())
                {
                    max = Vector2.Max(max, min + Vector2.one * .25f);
                    region.parts[selected] = new Rect(min + shift, max - min);
                    Refresh();
                }
            }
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

        private static void DrawBorder(Rect r, float w)
        {
            if (Event.current.type != EventType.Repaint) return;
            // Draw the same rounded corners as the distance-to-rectangle mask.
            for (int i = 0; i < 4; i++)
            {
                Vector3 right = Quaternion.AngleAxis(90 * i, Vector3.forward) * Vector3.right;
                Vector3 up = new Vector3(-right.y, right.x);
                Vector3 a = (Vector3)r.center + Vector3.Scale(right - up, (Vector3)r.size * .5f);
                Vector3 b = (Vector3)r.center + Vector3.Scale(right + up, (Vector3)r.size * .5f);
                Handles.DrawDottedLine(a + right * w, b + right * w, 5);
                Handles.DrawWireArc(b, Vector3.forward, right, 90, w);
            }
        }
    }
}

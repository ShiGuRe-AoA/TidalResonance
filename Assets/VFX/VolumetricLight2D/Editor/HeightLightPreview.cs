using System.Collections.Generic;
using UnityEditor;
using Clock = System.Diagnostics.Stopwatch;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.Rendering;

namespace TidalResonance.Editor
{
    // Read-only Scene view overlay. No camera, Renderer Feature or scene components.
    internal sealed partial class HeightLightPreview : EditorWindow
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
        private static readonly GUIContent ContrastLabel = new GUIContent("光照对比度",
            "0 保留基础双色光照，1 最大幅度提亮迎光面、压暗背光面。只影响合成中的物体表面，保留环境补光。");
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
            public bool selected, mirror, moving, transformed, flipX;
            public Renderer source;
            public Sprite sprite;
            public Matrix4x4 matrix;
            public float lift;
        }

        private readonly List<Proxy> proxies = new List<Proxy>();
        private readonly Dictionary<(Sprite, LightShape), SpriteVolume> volumes =
            new Dictionary<(Sprite, LightShape), SpriteVolume>();
        // A scene change can trigger a full scan even when all roof art
        // stayed unchanged. Keep at most one scan's automatic fits.
        private Dictionary<Object, SpriteVolume> roofs = new Dictionary<Object, SpriteVolume>();
        private float lastThickness, lastRidge;
        private Material material;
        private RenderTexture surfaces, normals;
        private readonly RenderBuffer[] targets = new RenderBuffer[2];
        private readonly Dictionary<SpriteVolume, (Texture2D data, Texture2D normal)> surfaceMaps =
            new Dictionary<SpriteVolume, (Texture2D, Texture2D)>();
        private RenderTexture overlay;
        private Rect extent;
        private int view, width, height;
        private const int CloudFlowView = 9;
        private static readonly string[] CloudLayers = { "双层", "高云", "低云" };
        private int cloudLayer;
        private bool cloudArrows = true;
        private float direction = 310, elevation = 32, strength = .62f, softness = .5f, fog = .48f;
        [SerializeField] private float farStrength = .32f;
        private const float DefaultSoftDistance = 2f;
        [SerializeField] private float contactSoftness, softDistance = DefaultSoftDistance;
        private bool cloudRays;
        [SerializeField] private bool prefilterShafts = true;
        private float cloudCover = .46f, cloudSpeed = .32f, cloudTravel, rayStrength = 1.35f;
        private float cloudScale = 2f;
        private float BeamSampleRadius => 1.25f * cloudScale;
        [SerializeField] private float raySoftness = .25f, groundRaySoftness = .75f;
        private float ShaftFootSoftness => Mathf.Max(raySoftness, groundRaySoftness);
        private float clearScatter = .12f, fogBoost = 1.45f;
        private const float LowerCloudHeight = 8f, FogHeight = 4f;
        private float fogExtinction = .55f;
        private float ambient = .35f, skyFill = .15f;
        private Color shadowColor = DefaultShadow, lightColor = DefaultLight;
        private Color globalColor = DefaultGlobal;
        private float globalStrength = DefaultGlobalStrength;
        private bool preserveInk = true, showRamp, rampDirty = true;
        private float gradientBlend, contrast;
        private bool followDayContrast = true;
        private float CurrentContrast => cycling && followDayContrast ? sky.contrast : contrast;
        private float low = .35f, high = .7f, transition = .2f, lightTint = .17f;
        private readonly Color[] rampPixels = new Color[LightRamp.Size];
        private Texture2D ramp;
        private enum Panel { Lighting, Weather, Color, Structure }
        private static readonly string[] PanelNames = { "光照", "天气", "调色", "结构与调试" };
        private Panel panel;
        private readonly Vector2[] panelScroll = new Vector2[PanelNames.Length];
        private float heightScale = 1, ridge = .3f, thickness = .85f, selectionScale = 1;
        private LightShape selectedShape;
        private float selectionLift;
        private bool dirty = true, rebake = true, enabledPreview = true;
        private float ceiling;
        private Vector4 viewport;
        private Vector3 lastCameraPosition;
        private float lastSize, lastAspect;
        private int lastViewId;
        private int skippedMaps;
        private static readonly string[] QualityLabels = { "精细", "均衡", "性能" };
        private static readonly GUIContent QualityLabel = new GUIContent("预览精度",
            "精细使用原始精度。均衡在大视口半分辨率采样散射。性能进一步降低地面精度。表面和法线保持全分辨率。");
        private int quality = 1;
        [SerializeField] private bool hierarchicalShadows = true;
        [SerializeField] private bool hierarchicalAir = true;
        private const string HeightSkipKeyword = "TR_HEIGHT_SKIP";
        private const string AirSkipKeyword = "TR_AIR_SKIP";
        private float lastDirection, lastElevation;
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
            PreviewMapCoverage.Acquire();
            SetHour(hour);
            lastTick = EditorApplication.timeSinceStartup;
            EditorApplication.update += TickDay;
            EditorApplication.update += UpdateGpu;
            SceneView.beforeSceneGui += BeginScene;
            SceneView.duringSceneGui += DrawDebug;
            Camera.onPostRender += AfterCamera;
            RenderPipelineManager.endCameraRendering += AfterPipelineCamera;
            LightStructure.DetailChanged += RefreshDetail;
            EditorApplication.hierarchyChanged += Refresh;
            EditorApplication.projectChanged += Refresh;
            Undo.undoRedoPerformed += Refresh;
            ObjectChangeEvents.changesPublished += OnObjectsChanged;
            Refresh();
        }

        private void OnDisable()
        {
            PreviewMapCoverage.Release();
            EditorApplication.update -= TickDay;
            EditorApplication.update -= UpdateGpu;
            gpu.Reset();
            SceneView.beforeSceneGui -= BeginScene;
            SceneView.duringSceneGui -= DrawDebug;
            Camera.onPostRender -= AfterCamera;
            RenderPipelineManager.endCameraRendering -= AfterPipelineCamera;
            LightStructure.DetailChanged -= RefreshDetail;
            EditorApplication.hierarchyChanged -= Refresh;
            EditorApplication.projectChanged -= Refresh;
            Undo.undoRedoPerformed -= Refresh;
            ObjectChangeEvents.changesPublished -= OnObjectsChanged;
            ClearSurfaceMaps();
            ClearField();
            ReleaseMovingField();
            DestroyImmediate(weatherMap);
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
                if (!data.scene.IsValid()) continue;
                var changed = EditorUtility.InstanceIDToObject(data.instanceId);
                if (changed is Transform || (changed is SpriteRenderer sr && tracked.Contains(sr)))
                {
                    SceneView.RepaintAll();
                    continue;
                }
                Refresh();
                break;
            }
        }

        private void OnSelectionChange()
        {
            if (selectedShape != LightShape.Auto || selectionScale != 1 || selectionLift != 0) Refresh();
            selectionScale = 1;
            selectionLift = 0;
            selectedShape = LightShape.Auto;
            Repaint();
        }

        private void RefreshDetail()
        {
            rebake = true;
            Repaint();
            SceneView.RepaintAll();
        }

        private void Refresh()
        {
            dirty = true;
            SceneView.RepaintAll();
        }

        private void OnGUI()
        {
            CheckWeatherScene();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();
            enabledPreview = EditorGUILayout.ToggleLeft("2D 场景预览", enabledPreview, EditorStyles.boldLabel);
            if (GUILayout.Button(view == CloudFlowView ? "返回合成" : "云气流场", EditorStyles.miniButton, GUILayout.Width(84)))
            {
                view = view == CloudFlowView ? 0 : CloudFlowView;
                SceneView.RepaintAll();
            }
            if (weather.enabled && GUILayout.Button(view == 8 ? "返回合成" : "天气权重", EditorStyles.miniButton, GUILayout.Width(84)))
            {
                view = view == 8 ? 0 : 8;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
            int mode = GUILayout.SelectionGrid(view >= Views.Length ? -1 : view, Views, 4);
            if (mode >= 0) view = mode;
            EditorGUILayout.Space(4);
            if (view == CloudFlowView)
            {
                EditorGUILayout.BeginHorizontal();
                cloudLayer = GUILayout.Toolbar(cloudLayer, CloudLayers);
                cloudArrows = GUILayout.Toggle(cloudArrows, "风向箭头", GUILayout.Width(90));
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField("青色为高云，橙色为低云，白色为重叠，深色为云隙。", EditorStyles.miniLabel);
            }
            else DrawLightingMode();
            if (view == 8)
                EditorGUILayout.LabelField("天气权重 · 黑色为晴天，白色为阴天，灰色为过渡。", EditorStyles.miniLabel);
            EditorGUILayout.Space(6);
            Panel next = (Panel)GUILayout.Toolbar((int)panel, PanelNames);
            if (panel != next)
            {
                GUI.FocusControl(null);
                panel = next;
                SceneView.RepaintAll();
            }

            panelScroll[(int)panel] = EditorGUILayout.BeginScrollView(panelScroll[(int)panel]);
            EditorGUILayout.Space(4);
            if (!SceneView.lastActiveSceneView || !SceneView.lastActiveSceneView.in2DMode)
                EditorGUILayout.HelpBox("请打开 Scene 窗口并切换到 2D 模式。", MessageType.Info);
            else if (!material && enabledPreview && view != 4)
                EditorGUILayout.HelpBox("等待 Scene 重绘。若预览未显示，请检查预览 Shader 是否导入成功。", MessageType.Info);
            if (skippedMaps > 0)
                EditorGUILayout.HelpBox("部分 Tilemap 范围过大，已跳过。请选择更小的独立建筑。", MessageType.Warning);
            switch (panel)
            {
                case Panel.Lighting: DrawLightingControls(); break;
                case Panel.Weather: DrawWeatherControls(); break;
                case Panel.Color: DrawColorControls(); break;
                case Panel.Structure: DrawStructureControls(); break;
            }
            EditorGUILayout.EndScrollView();
            if (EditorGUI.EndChangeCheck())
            {
                gpu.Reset();
                SceneView.RepaintAll();
            }
        }

        private void DrawLightingControls()
        {
            if (view == CloudFlowView)
            {
                EditorGUILayout.LabelField("未投影的云密度", EditorStyles.boldLabel);
                DrawCloudControls();
                EditorGUILayout.HelpBox("箭头表示各层风速和方向。云速为 0 时冻结两层，负值反向。参数与合成视图共用。", MessageType.Info);
                return;
            }
            if (cycling) DrawDaySettings();
            EditorGUILayout.LabelField("共用投影", EditorStyles.boldLabel);
            strength = EditorGUILayout.Slider(new GUIContent("接地端投影强度",
                "沿用原投影强度作为明暗基准。悬空物体按离受影面的距离衰减。"), strength, 0, 1);
            farStrength = Mathf.Min(strength, EditorGUILayout.Slider(new GUIContent("远端投影强度",
                "不超过接地端强度，与柔化共用远端距离。两端同值可关闭衰减，关闭柔化后仍可衰减。"),
                farStrength, 0, 1));
            cloudRays = EditorGUILayout.ToggleLeft("云隙光 · 隐形云层", cloudRays, EditorStyles.boldLabel);
            if (cloudRays)
            {
                DrawCloudControls();
                rayStrength = EditorGUILayout.Slider("光束强度", rayStrength, 0, 10);
                prefilterShafts = EditorGUILayout.ToggleLeft(new GUIContent("沿光束方向预过滤",
                    "按光束采样间距平滑云缝透光图，减少早晚的重复条纹。关闭可对比原效果。"), prefilterShafts);
                if (cycling) DrawShaftVisibility();
                clearScatter = EditorGUILayout.Slider("无雾光束底强度", clearScatter, 0, .3f);
                fogExtinction = EditorGUILayout.Slider("雾层消光", fogExtinction, 0, 2);
                fogBoost = EditorGUILayout.Slider("局部雾散射增益", fogBoost, 0, 6);
                EditorGUILayout.HelpBox("双层云差速移动，云速为 0 时同时冻结。雾区预览选合成，观察消光对地面、散射对空中的影响。", MessageType.Info);
            }
            EditorGUILayout.LabelField("晴天和阴天的光照参数及预设总览在「调色」页。", EditorStyles.miniLabel);
        }


        private void DrawCloudControls()
        {
            cloudCover = EditorGUILayout.Slider("云量", cloudCover, 0, 1);
            cloudScale = EditorGUILayout.Slider(new GUIContent("云团大小（倍）", "1 为原始大小。放大两层云和光束的横向采样范围，使透光缝隙更宽、更疏，云速不变。"),
                cloudScale, .5f, 4f);
            cloudSpeed = EditorGUILayout.Slider("云速（世界单位/秒）", cloudSpeed, -2, 2);
            raySoftness = EditorGUILayout.Slider(new GUIContent("近云端光束柔化", "低云出口的最小柔化，控制云缝边缘。"),
                raySoftness, 0, 1);
            groundRaySoftness = Mathf.Max(raySoftness, EditorGUILayout.Slider(new GUIContent("近地端光束柔化",
                "地面光斑的最大柔化。光束随高度降低逐渐变柔，两端相同可关闭渐变。"), ShaftFootSoftness, 0, 1));
        }

        private void DrawStructureControls()
        {
            EditorGUILayout.LabelField("高度场与建筑", EditorStyles.boldLabel);
            hierarchicalShadows = EditorGUILayout.ToggleLeft(new GUIContent("分层加速地表阴影",
                "用 4×4 和 16×16 最大高度跳过空区。密集场景可能更慢。"), hierarchicalShadows);
            using (new EditorGUI.DisabledScope(!hierarchicalShadows))
                hierarchicalAir = EditorGUILayout.ToggleLeft(new GUIContent("空气散射复用分层高度场",
                    "保留原有采样位置与树冠透光计算。关闭可单独对比散射耗时，不影响丁达尔光束。"), hierarchicalAir);
            EditorGUI.BeginChangeCheck();
            quality = EditorGUILayout.Popup(QualityLabel, quality, QualityLabels);
            heightScale = EditorGUILayout.Slider("全局高度倍率", heightScale, .4f, 1.6f);
            if (EditorGUI.EndChangeCheck()) { rebake = true; SceneView.RepaintAll(); }
            EditorGUI.BeginChangeCheck();
            thickness = EditorGUILayout.Slider("体积厚度", thickness, 0, 1.6f);
            ridge = EditorGUILayout.Slider("屋脊增高比例", ridge, .05f, .55f);
            if (EditorGUI.EndChangeCheck()) Refresh();
            LightStructure.DrawBuildingDetail();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("选中对象 · 临时预览", EditorStyles.boldLabel);
            var selected = Selection.activeTransform;
            EditorGUILayout.LabelField("当前对象", selected ? selected.name : "未选中场景对象");
            LightShape shape = (LightShape)EditorGUILayout.Popup("选中对象形状", (int)selectedShape, Shapes);
            if (shape != selectedShape) { selectedShape = shape; Refresh(); }
            float multiplier = EditorGUILayout.Slider("选中对象高度倍率", selectionScale, .25f, 2.5f);
            if (selectionScale == 1 && multiplier != 1) Refresh();
            selectionScale = multiplier;
            if (selected)
            {
                float lift = EditorGUILayout.Slider("临时离地高度（世界单位）", selectionLift, 0, 5);
                if (selectionLift != lift) { selectionLift = lift; Refresh(); }
            }
            if (EditorGUI.EndChangeCheck()) { rebake = true; SceneView.RepaintAll(); }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("结构预览")) LightStructureWindow.Open();
            if (GUILayout.Button("重新扫描场景")) Refresh();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField($"已识别 {proxies.Count} 个代理 · 关闭窗口后撤销预览", EditorStyles.miniLabel);
            showTimings = EditorGUILayout.Foldout(showTimings, "CPU 性能采样（最近一次）", true);
            if (showTimings)
            {
                EditorGUILayout.LabelField($"扫描 {scanMs:F2} ms    重建 {bakeMs:F2} ms    渲染提交 {submitMs:F2} ms");
                EditorGUILayout.LabelField($"高度场（{builtTiles} 块）{fieldMs:F2} ms    表面 {surfaceMs:F2} ms    上传 {uploadMs:F2} ms");
            }
            DrawGpu();
        }

        private bool editOvercast;

        private static void DrawShadowSoftness(ref float contact, ref float far, ref float distance)
        {
            float nearValue = EditorGUILayout.Slider(new GUIContent("接地端柔化",
                "遮挡物与受影面相接时的柔化。0 保持接触边缘清晰。"), contact, 0, 1);
            if (nearValue > far) far = nearValue;
            far = EditorGUILayout.Slider(new GUIContent("最远端柔化",
                "达到远端距离后的柔化上限。两端都设为 0 可关闭柔化。"), far, 0, 1);
            contact = Mathf.Min(nearValue, far);
            distance = EditorGUILayout.Slider(new GUIContent("远端距离（世界单位）",
                "沿光线从受影面量到遮挡物，包含离地高度。柔化和投影强度线性过渡，到此距离后保持远端值。"),
                distance, .1f, 20f);
        }

        private void DrawClearSettings()
        {
            EditorGUILayout.LabelField("投影与补光", EditorStyles.boldLabel);
            DrawShadowSoftness(ref contactSoftness, ref softness, ref softDistance);
            ambient = EditorGUILayout.Slider(AmbientLabel, ambient, 0, 1);
            skyFill = EditorGUILayout.Slider(SkyLabel, skyFill, 0, 1);
            if (cycling) followDayContrast = EditorGUILayout.Toggle("对比度随昼夜变化", followDayContrast);
            using (new EditorGUI.DisabledScope(cycling && followDayContrast))
            {
                EditorGUI.BeginChangeCheck();
                float value = EditorGUILayout.Slider(ContrastLabel, CurrentContrast, 0, 1);
                if (EditorGUI.EndChangeCheck()) contrast = value;
            }
            DrawAtmosphere();
        }

        private void DrawColorControls()
        {
            int next = GUILayout.Toolbar(editOvercast ? 1 : 0, WeatherNames);
            if (next != (editOvercast ? 1 : 0))
            {
                GUI.FocusControl(null);
                editOvercast = next == 1;
            }
            if (cycling)
            {
                string name = editOvercast ? "阴天" : "晴天";
                showDayKeys = EditorGUILayout.Foldout(showDayKeys, name + "预设总览（点击时刻预览）", true);
                if (showDayKeys) DrawPresetTable(editOvercast);
            }
            if (editOvercast)
            {
                DrawOvercastSettings();
                EditorGUILayout.LabelField(weather.enabled
                    ? "阴天参数随「天气」页的本机场景配置保存。"
                    : "区域天气已关闭。可编辑阴天参数，启用后在阴天区域生效。", EditorStyles.miniLabel);
            }
            else DrawClearSettings();

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("共用调色", EditorStyles.boldLabel);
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
            if (GUILayout.Button("还原共用配色与晴天对比度"))
            {
                globalColor = DefaultGlobal;
                globalStrength = DefaultGlobalStrength;
                shadowColor = DefaultShadow;
                lightColor = DefaultLight;
                low = .35f;
                high = .7f;
                transition = .2f;
                lightTint = .17f;
                gradientBlend = contrast = 0;
                followDayContrast = true;
                preserveInk = true;
                rampDirty = true;
                SceneView.RepaintAll();
            }
        }

        private Texture2D GetRamp()
        {
            if (ramp && !rampDirty) return ramp;
            LightRamp.Build(rampPixels, shadowColor, lightColor, gradientBlend, low, high, transition);
            if (!ramp) ramp = DataTexture(LightRamp.Size, 1);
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

        internal static LightShape Classify(Renderer renderer, string spriteKey)
        {
            if (renderer is TilemapRenderer)
            {
                string n = renderer.name;
                if (n.StartsWith("Building") || n == "Hospital" || n == "NoodleStore" ||
                    n == "CapsHouse" || n == "Wine" || n == "Seller") return LightShape.Roof;
                return LightShape.Ignore;
            }

            for (Transform t = renderer ? renderer.transform : null; t != null; t = t.parent)
            {
                string n = t.name;
                if (n == "Shadow" || n.Contains("Shadow")) return LightShape.Ignore;
                if (n == "Trees") break;
                if (n.StartsWith("Tree") || n.StartsWith("树木")) return LightShape.Tree;
                if (n.StartsWith("Stall")) return LightShape.Roof;
                if (n.StartsWith("Shrub") || n.StartsWith("Rock") || n.StartsWith("Stone")) return LightShape.Rock;
                if (n.StartsWith("PC_") || n.StartsWith("Player") || n.StartsWith("NPC")) return LightShape.Upright;
            }
            return LightStructure.IsDemoBuilding(spriteKey) ? LightShape.Roof : LightShape.Ignore;
        }

        private void Register(Renderer renderer, Dictionary<Object, SpriteVolume> previous)
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                SceneVisibilityManager.instance.IsHidden(renderer.gameObject)) return;
            bool selected = Selection.activeTransform && renderer.transform.IsChildOf(Selection.activeTransform);
            var requested = selected ? selectedShape : LightShape.Auto;
            if (requested == LightShape.Ignore) return;
            var sr = renderer as SpriteRenderer;
            if (sr && (!sr.sprite || sr.color.a < .2f || sr.drawMode != SpriteDrawMode.Simple)) return;
            string key = sr ? LightStructure.Key(sr.sprite) : null;
            var shape = requested == LightShape.Auto ? Classify(renderer, key) : requested;
            if (shape == LightShape.Ignore) return;
            var map = sr ? null : renderer.GetComponent<Tilemap>();
            var b = renderer.bounds;
            bool mirror = false, transformed = false;
            if (map)
            {
                var size = map.cellBounds.size;
                if ((long)size.x * size.y * size.z > 100000) { skippedMaps++; return; }
                if (!RoofSilhouette.MapBounds(map, out b)) return;
            }
            else
            {
                var matrix = sr.localToWorldMatrix;
                transformed = Mathf.Abs(matrix.m01) > .00001f || Mathf.Abs(matrix.m10) > .00001f ||
                    (sr.flipY ^ (matrix.m11 < 0));
                mirror = !transformed && (sr.flipX ^ (matrix.m00 < 0));
            }
            if (b.size.x < .0001f || b.size.y < .0001f) return;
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
                bool autoRoof = shape == LightShape.Roof;
                if (!autoRoof || !previous.TryGetValue(source, out volume) || !SameImage(image, volume.Image))
                    volume = new SpriteVolume(image, shape, thickness, ridge);
                if (autoRoof) roofs[source] = volume;
                if (sr && !transformed) volumes[(sr.sprite, shape)] = volume;
            }
            if (sr) tracked.Add(sr);
            proxies.Add(new Proxy
            {
                id = proxies.Count + 1, bounds = b, volume = volume, mirror = mirror, selected = selected,
                source = renderer, sprite = sr ? sr.sprite : null, matrix = renderer.localToWorldMatrix,
                transformed = transformed, flipX = sr && sr.flipX, lift = selected ? selectionLift : 0,
                moving = shape == LightShape.Upright || (selected && selectionLift > 0) ||
                         (sr && sr.GetComponentInParent<Rigidbody2D>())
            });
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
            ClearSurfaceMaps();
            ClearField();
            tracked.Clear();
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
        private void Rasterize(Proxy obj, Rect region, int nx, int ny, float gain)
        {
            var volume = obj.volume;
            var a = volume.Image;
            var b = obj.bounds;
            float sx = b.size.x / a.W, sy = b.size.y / a.H;
            float dx = region.width / nx, dy = region.height / ny;
            float origin = b.max.y - (volume.Root + .5f) * sy - obj.lift;
            float pixelHeight = sy * gain;
            float shell = Mathf.Max(pixelHeight, dy);
            int left = Mathf.Max(0, Mathf.FloorToInt((b.min.x - region.x) / dx));
            int right = Mathf.Min(nx, Mathf.CeilToInt((b.max.x - region.x) / dx));
            for (int x = left; x < right; x++)
            {
                int col = Mathf.FloorToInt((region.x + (x + .5f) * dx - b.min.x) / sx);
                if ((uint)col >= a.W) continue;
                if (obj.mirror) col = a.W - 1 - col;
                var limits = volume.CasterLimits;
                // Only the part of a column behind the wall foot can reach
                // the ground. A projecting eave still casts as a thin shell.
                int groundStart = 0;
                if (volume.ContactRows != null)
                {
                    int foot = volume.ContactRows[col];
                    if (foot < 0) groundStart = ny;
                    else if (limits != null)
                        groundStart = Mathf.FloorToInt((origin - (foot - volume.Root) * sy - region.y) / dy);
                }
                // Project each occupied interval into the horizontal ground
                // field. Keep empty space beneath foliage and respect owner
                // IDs for cross-object shadows without self-occlusion.
                for (int row = a.First[col]; row <= a.Last[col]; row++)
                {
                    int j = row * a.W + col;
                    if (!a.Has(j)) continue;
                    ref readonly var s = ref volume.Data[j];
                    int start = Mathf.FloorToInt((origin - s.front * sy - region.y) / dy);
                    if (start >= ny) continue;
                    int end = Mathf.FloorToInt((origin - s.back * sy - region.y) / dy);
                    if (end < 0) continue;
                    if (start < 0) start = 0;
                    if (end >= ny) end = ny - 1;
                    float height = limits == null ? s.z : limits[col].Height(s);
                    bool leaves = volume.IsFoliage(j);
                    // The visible trunk ends at the silhouette split, but its
                    // shadow caster continues inside the crown. Extend only
                    // the grounded top section, never the hanging leaves.
                    if (row == a.Crown + 1 && volume.Shape == LightShape.Tree && !leaves)
                        height = Mathf.Lerp(height, volume.Peak, .25f);
                    float z = height * sy * gain + obj.lift;
                    // Roof halves use signed IDs. A filled facade belongs
                    // to both halves. The RGFloat owner map stores its half
                    // step exactly without changing the ground height.
                    float solidId = obj.id;
                    if (volume.Transverse != null)
                    {
                        if (limits != null && s.normal.z == 0) solidId += .5f;
                        else if (volume.Transverse[j]) solidId = -solidId;
                    }
                    float underside = Mathf.Max(obj.lift, z - (leaves ? pixelHeight : shell));
                    for (int y = start; y <= end; y++)
                    {
                        float low = leaves || y < groundStart ? underside : obj.lift;
                        int i = x + y * nx;
                        if (leaves)
                        {
                            if (casterIds[i].y != obj.id)
                            {
                                if (field[i].b >= z) continue;
                                casterIds[i].y = obj.id;
                                field[i].g = field[i].b = z;
                            }
                            if (low < field[i].g) field[i].g = low;
                            if (z > field[i].b) field[i].b = z;
                        }
                        else if (z > 0)
                        {
                            // R/A store the upper/lower solid elevations. G/B
                            // remain independent so foliage can overlap a roof.
                            if (field[i].r == 0 || low < field[i].a) field[i].a = low;
                            if (z <= field[i].r) continue;
                            field[i].r = z;
                            casterIds[i].x = solidId;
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

        private void ClearSurfaceMaps()
        {
            foreach (var pair in surfaceMaps.Values)
            {
                DestroyImmediate(pair.data);
                DestroyImmediate(pair.normal);
            }
            surfaceMaps.Clear();
        }

        // Upload local data once per distinct volume. Instances apply their own scale,
        // mirror and world position in the receiver pass.
        private (Texture2D data, Texture2D normal) SurfaceMap(SpriteVolume volume)
        {
            if (surfaceMaps.TryGetValue(volume, out var pair)) return pair;
            long start = Clock.GetTimestamp();
            var image = volume.Image;
            var data = DataTexture(image.W, image.H, TextureFormat.RGBAFloat);
            var normal = DataTexture(image.W, image.H);
            var pixels = data.GetPixelData<Color>(0);
            var vectors = new Color[pixels.Length];
            var slopes = volume.BuildingSlopes();
            bool building = volume.CasterLimits != null;
            // Track a continuous facade between two storeys. A lower
            // awning must not inherit the solid fill beneath a dormer.
            int wallGap = Mathf.Max(3, Mathf.CeilToInt(image.Span * .07f));
            int[] wallRows = building ? new int[image.W] : null;
            if (building) System.Array.Fill(wallRows, -1);
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!image.Has(i))
                {
                    if (building) wallRows[i % image.W] = -1;
                    pixels[i] = Color.clear;
                    continue;
                }
                var sample = volume.Data[i];
                Vector3 n = sample.normal;
                int surface = 0;
                if (building)
                {
                    // -1 before the first roof, -2 below a storey break.
                    ref int rows = ref wallRows[i % image.W];
                    if (n.z == 0)
                    {
                        surface = 1;
                        if (rows >= 0) rows++;
                    }
                    else
                    {
                        rows = rows == -2 || rows >= wallGap ? -2 : 0;
                        surface = rows == -2 ? 2 : 3;
                    }
                }
                // RGBAFloat: two units per surface class leave [0,1] for
                // luminance. Alpha magnitude stores relief, sign the roof body.
                Vector2 slope = slopes == null ? Vector2.zero : slopes[i];
                float sign = volume.Transverse != null && volume.Transverse[i] ? -1 : 1;
                float light = surface * 2 + LightRamp.Luminance(image.Pixels[i]);
                pixels[i] = new Color(sample.z, sample.front, light, sign * (1 + slope.x));
                vectors[i] = new Color(n.x, n.y, n.z, slope.y);
            }
            data.Apply(false, true);
            normal.SetPixels(vectors);
            normal.Apply(false, true);
            uploadMs += Elapsed(start);
            return surfaceMaps[volume] = (data, normal);
        }

        private void DrawSurfaces(Rect visible, int rw, int rh)
        {
            var format = proxies.Count <= 2048 ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGBFloat;
            if (!surfaces || surfaces.width != rw || surfaces.height != rh || surfaces.format != format ||
                !surfaces.IsCreated() || !normals || !normals.IsCreated())
            {
                DestroyImmediate(surfaces);
                DestroyImmediate(normals);
                surfaces = Target(rw, rh, format);
                normals = Target(rw, rh, RenderTextureFormat.ARGB32);
            }
            var old = RenderTexture.active;
            try
            {
                targets[0] = surfaces.colorBuffer;
                targets[1] = normals.colorBuffer;
                Graphics.SetRenderTarget(targets, surfaces.depthBuffer);
                GL.Clear(false, true, Color.clear);
                material.SetVector("_PixelStep", new Vector4(visible.width / rw, visible.height / rh, 0, 0));
                material.SetFloat("_BuildingDetail", LightStructure.BuildingDetail);
                material.SetVector("_Visible", new Vector4(visible.x, visible.y, visible.width, visible.height));
                foreach (var obj in proxies)
                {
                    Bounds b = obj.bounds;
                    bool draw = visible.Overlaps(new Rect(b.min.x, b.min.y, b.size.x, b.size.y));
                    if (!draw) continue;
                    var v = obj.volume;
                    float gain = Gain(obj);
                    float sx = b.size.x / v.Image.W, sy = b.size.y / v.Image.H;
                    var maps = SurfaceMap(v);
                    material.SetTexture("_LocalData", maps.data);
                    material.SetTexture("_LocalNormal", maps.normal);
                    material.SetVector("_WorldRect", new Vector4(b.min.x, b.min.y, b.size.x, b.size.y));
                    material.SetVector("_Scale", new Vector4(sy, (obj.mirror ? -1 : 1) * sy / sx, gain, obj.id));
                    material.SetFloat("_RootY", b.max.y - (v.Root + .5f) * sy - obj.lift);
                    material.SetFloat("_Lift", obj.lift);
                    material.SetPass(6);
                    Graphics.DrawProceduralNow(MeshTopology.Triangles, 6);
                }
            }
            finally { RenderTexture.active = old; }
        }

        private static Rect VisibleBounds(Camera cam)
        {
            float h = cam.orthographicSize * 2;
            Vector2 size = new Vector2(h * cam.aspect, h);
            return new Rect((Vector2)cam.transform.position - size * .5f, size);
        }

        private void Bake(Camera cam, int rw, int rh)
        {
            long started = Clock.GetTimestamp();
            fieldMs = surfaceMs = uploadMs = 0;
            Rect visible = VisibleBounds(cam);
            UpdateField(visible);
            UpdateMovingField();
            fieldMs = Elapsed(started) - uploadMs;
            long mark = Clock.GetTimestamp();
            double before = uploadMs;
            DrawSurfaces(visible, rw, rh);
            surfaceMs = Elapsed(mark) - (uploadMs - before);
            bakeMs = Elapsed(started);
        }

        // SceneView clears its camera target to transparent before duringSceneGui.
        // Multiply the actual scene at camera completion, once per view repaint.
        private Camera pendingCamera;

        private void BeginScene(SceneView scene)
        {
            CheckWeatherScene();
            if (Event.current.type != EventType.Repaint) return;
            pendingCamera = enabledPreview && view == 0 && scene.in2DMode ? scene.camera : null;
        }

        private void AfterPipelineCamera(ScriptableRenderContext context, Camera cam) => AfterCamera(cam);

        private void AfterCamera(Camera cam)
        {
            if (!pendingCamera || cam != pendingCamera) return;
            SceneView scene = SceneView.currentDrawingSceneView;
            if (!scene || scene.camera != cam || !cam.targetTexture) return;
            pendingCamera = null;
            if (cloudRays) FogPreviewWindow.CompositeBeforeLight(cam);
            DrawScene(scene);
        }

        private void DrawDebug(SceneView scene)
        {
            if (Event.current.type != EventType.Repaint)
            {
                DrawWeatherHandles(scene);
                return;
            }
            pendingCamera = null;
            if (enabledPreview && scene.in2DMode && view != 0 && view != 4) DrawScene(scene);
            DrawWeatherHandles(scene);
        }

        private void DrawScene(SceneView scene)
        {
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
            if (!overlay || overlay.width != rw || overlay.height != rh)
            {
                DestroyImmediate(overlay);
                overlay = new RenderTexture(rw, rh, 0, RenderTextureFormat.ARGB32)
                    { hideFlags = HideFlags.HideAndDontSave };
            }
            if (view == CloudFlowView)
            {
                BindClouds(VisibleBounds(cam), 0, 0);
                material.SetVector("_FlowDisplay", new Vector4(rw, rh, cloudLayer, cloudArrows ? cloudSpeed : 0));
                var previous = RenderTexture.active;
                try { Graphics.Blit(Texture2D.blackTexture, overlay, material, 11); }
                finally { RenderTexture.active = previous; }
                DrawDebugOverlay(cam);
                return;
            }
            if (!dirty) TrackMotion();
            if (dirty) Scan();
            if (dirty || rebake || !surfaces || surfaces.width != rw || surfaces.height != rh ||
                !surfaces.IsCreated() || !normals.IsCreated() || !heights.IsCreated() || !owners.IsCreated() ||
                lastDirection != CurrentDirection || lastElevation != CurrentElevation ||
                lastViewId != scene.GetInstanceID() || cam.transform.position != lastCameraPosition ||
                cam.orthographicSize != lastSize || cam.aspect != lastAspect)
            {
                Bake(cam, rw, rh);
                lastDirection = CurrentDirection;
                lastElevation = CurrentElevation;
                lastCameraPosition = cam.transform.position;
                lastSize = cam.orthographicSize;
                lastAspect = cam.aspect;
                lastViewId = scene.GetInstanceID();
                dirty = rebake = false;
            }
            material.SetTexture("_Receivers", surfaces);
            material.SetTexture("_Owners", owners);
            material.SetTexture("_Normals", normals);
            material.SetVector("_Viewport", viewport);
            material.SetVector("_Field", new Vector4(1 / extent.width, 1 / extent.height, ceiling, extent.width / width));
            long submit = Clock.GetTimestamp();
            BindWeatherMap(VisibleBounds(cam), (rw + 1) / 2, (rh + 1) / 2);
            RenderOverlay(overlay, VisibleBounds(cam));
            submitMs = Elapsed(submit);
            if (panel == Panel.Structure && (showTimings || showGpu)) Repaint();

            if (view == 0)
            {
                DrawComposite(cam.targetTexture);
                return;
            }
            DrawDebugOverlay(cam);
        }

        private void DrawDebugOverlay(Camera cam)
        {
            Handles.BeginGUI();
            try
            {
                float scale = EditorGUIUtility.pixelsPerPoint;
                GUI.DrawTexture(new Rect(0, 0, cam.pixelWidth / scale, cam.pixelHeight / scale),
                    overlay, ScaleMode.StretchToFill, false);
            }
            finally { Handles.EndGUI(); }
        }

        private void DrawComposite(RenderTexture target)
        {
            // Both passes blend into the existing camera color without sampling it.
            var previous = RenderTexture.active;
            try
            {
                // Scale the scene and premultiplied light equally, leaving coverage intact.
                float exposure = DayExposure;
                material.SetFloat("_DayExposure", exposure);
                if (weather.enabled || CurrentSkyTint.a > 0 || exposure != 1)
                    Graphics.Blit(Texture2D.whiteTexture, target, material, 7);
                Graphics.Blit(overlay, target, material, 8);
            }
            finally { RenderTexture.active = previous; }
        }

        private void BindClouds(Rect bounds, float sunlight, float shafts)
        {
            material.SetVector("_RayBounds", new Vector4(bounds.x, bounds.y, bounds.width, bounds.height));
            material.SetVector("_RayCloud", new Vector4(cloudCover, cloudTravel, sunlight, shafts));
            material.SetVector("_CloudScale", new Vector4(cloudScale, BeamSampleRadius, 0, 0));
            material.SetFloat("_RaySoftness", raySoftness);
            material.SetFloat("_ShaftFootSoftness", ShaftFootSoftness);
        }

        private static RenderTexture HeightLevel(int w, int h)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
            rt.filterMode = FilterMode.Point;
            rt.wrapMode = TextureWrapMode.Clamp;
            return rt;
        }

        private void RenderOverlay(RenderTexture target, Rect bounds)
        {
            if (view == 0) PreviewMapCoverage.Bind(material, bounds);
            float a = CurrentDirection * Mathf.Deg2Rad;
            float slope = Mathf.Tan(Mathf.Min(CurrentElevation, 89.99f) * Mathf.Deg2Rad);
            Vector2 sunDirection = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
            Vector2 sunSlope = sunDirection / slope;
            material.SetVector("_Sun", new Vector4(sunDirection.x, sunDirection.y, slope, CurrentElevation / 90));
            material.SetFloat("_Moving", movingVisible ? 1 : 0);
            if (movingVisible)
            {
                material.SetTexture("_MovingHeight", movingHeight);
                material.SetTexture("_MovingOwner", movingOwner);
            }
            Sky cloudy = CloudySky();
            BindOvercast(cloudy);
            float maxSoftness = weather.enabled ? Mathf.Max(softness, weather.softness) : softness;
            bool soften = maxSoftness > 0 && (view == 0 || view == 2 || view == 7);
            float density = CurrentDensity;
            float direct = cycling ? sky.direct : 1;
            float sunlight = cloudRays ? (1 - MoonWeight) * direct : 0;
            bool litView = view == 0 || view == 3;
            bool solar = sunlight > 0 && cloudCover < 1 && (litView || view == 2 || view == 7);
            float shaftStrength = solar && litView ? rayStrength * ShaftVisibility : 0;
            bool shafts = shaftStrength > 0;
            bool scatter = litView && (density > 0 || (weather.enabled && cloudy.density > 0));
            BindClouds(bounds, sunlight, shaftStrength);
            // Both wind fields meet at the low cloud plane. Only manual lighting
            // uses sun parallax between layers, so the day orbit can't move the source.
            Vector2 layerSlope = cycling ? Vector2.zero : sunSlope;
            Vector2 shaftSlope = cycling ? DayShaftSlope : sunSlope;
            material.SetVector("_CloudProjection", new Vector4(layerSlope.x, layerSlope.y, shaftSlope.x, shaftSlope.y));
            material.SetFloat("_RayFogGain", fogBoost);
            material.SetFloat("_RayClear", clearScatter);
            material.SetVector("_LayerHeights", new Vector4(LowerCloudHeight, FogHeight, 0, 0));
            material.SetVector("_Control", new Vector4(strength * direct, scatter ? density : 0, view, soften ? maxSoftness : 0));
            // The composite already applies contact strength to the lighting ramp.
            material.SetVector("_ShadowStrength", new Vector4(strength,
                strength > 0 ? Mathf.Clamp01(farStrength / strength) : 0, 0, 0));
            material.SetVector("_AirColor", AirColor);
            if (view == 0)
            {
                material.SetVector("_Fill", new Vector4(ambient, skyFill, 0, 0));
                bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                material.SetVector("_ShadowTint", linear ? shadowColor.linear : shadowColor);
                Color globalTint = linear ? globalColor.linear : globalColor;
                globalTint.a = Mathf.Clamp(globalStrength, 0, MaxGlobalStrength);
                material.SetVector("_GlobalTint", globalTint);
                material.SetVector("_AmbientGain", AmbientGain(CurrentSkyTint));
                material.SetVector("_RampParams", new Vector4(lightTint * direct, preserveInk ? 1 : 0,
                    CurrentContrast * direct, 0));
                material.SetTexture("_LightRamp", GetRamp());
            }
            // Keep receiver IDs exact in both filters, including large scenes.
            var format = surfaces.format == RenderTextureFormat.ARGBFloat
                ? RenderTextureFormat.ARGBFloat : RenderTextureFormat.ARGBHalf;
            bool halfAir = scatter && (quality == 2 || (quality == 1 && target.width * target.height >= 900000));
            int aw = halfAir ? (target.width + 1) / 2 : target.width;
            int ah = halfAir ? (target.height + 1) / 2 : target.height;
            material.SetVector("_AirSize", halfAir ? new Vector4(aw, ah, 1f / aw, 1f / ah) : Vector4.zero);
            RenderTexture Buffer(int w, int h)
            {
                var rt = RenderTexture.GetTemporary(w, h, 0, format, RenderTextureReadWrite.Linear);
                rt.filterMode = FilterMode.Point;
                rt.wrapMode = TextureWrapMode.Clamp;
                return rt;
            }
            var old = RenderTexture.active;
            RenderTexture mask = null, air = null, temp = null, localFog = null, shaftLight = null, openings = null;
            RenderTexture filteredOpenings = null;
            RenderTexture level4 = null, level16 = null;
            void Filter(RenderTexture source, int pass)
            {
                material.SetVector("_BlurAxis", new Vector4(1f / source.width, 0, 0, 0));
                Graphics.Blit(source, temp, material, pass);
                material.SetVector("_BlurAxis", new Vector4(0, 1f / source.height, 0, 0));
                Graphics.Blit(temp, source, material, pass);
            }
            try
            {
                if (SampleGpu && SceneView.currentDrawingSceneView == SceneView.lastActiveSceneView)
                    gpu.Begin(target, soften, scatter, shafts);
                // Field tiles are 64 texels wide. Both reductions cover whole blocks,
                // including any moving casters, without padding or temporal caching.
                bool skipAir = hierarchicalShadows && hierarchicalAir && scatter;
                if (hierarchicalShadows && (view == 0 || view == 2 || view == 7 || skipAir))
                {
                    level4 = HeightLevel(width / 4, height / 4);
                    level16 = HeightLevel(width / 16, height / 16);
                    int reduce = material.FindPass("ReduceHeight");
                    material.SetFloat("_ReduceCasters", 1);
                    Graphics.Blit(heights, level4, material, reduce);
                    material.SetFloat("_ReduceCasters", 0);
                    Graphics.Blit(level4, level16, material, reduce);
                    material.SetVector("_GridSize", new Vector4(width, height, 1f / width, 1f / height));
                    material.SetTexture("_Top4", level4);
                    material.SetTexture("_Top16", level16);
                    material.EnableKeyword(HeightSkipKeyword);
                    if (skipAir) material.EnableKeyword(AirSkipKeyword);
                }
                gpu.Mark(1);
                if (soften)
                {
                    temp = Buffer(target.width, target.height);
                    mask = Buffer(target.width, target.height);
                    Graphics.Blit(heights, mask, material, 2);
                    gpu.Mark(2);
                    Filter(mask, 3);
                    material.SetTexture("_ShadowMask", mask);
                }
                else gpu.Mark(2);
                gpu.Mark(3);
                if (scatter)
                {
                    if (halfAir && temp)
                    {
                        RenderTexture.ReleaseTemporary(temp);
                        temp = null;
                    }
                    if (!temp) temp = Buffer(aw, ah);
                    air = Buffer(aw, ah);
                    Graphics.Blit(heights, air, material, 4);
                    Filter(air, 5);
                    material.SetTexture("_AirMask", air);
                }
                gpu.Mark(4);
                // Include both elevated view samples and off-screen fog between them and the sun.
                Rect fogBounds = bounds;
                Vector2 reach = sunSlope * FogHeight;
                fogBounds.xMin += Mathf.Min(0, reach.x);
                fogBounds.xMax += Mathf.Max(0, reach.x);
                fogBounds.yMin += Mathf.Min(0, reach.y) - Mathf.Max(ceiling, FogHeight);
                fogBounds.yMax += Mathf.Max(0, reach.y);
                var fogSource = solar && (fogExtinction > 0 || (shafts && fogBoost > 0))
                    ? FogPreviewWindow.DensitySource(fogBounds) : null;
                material.SetVector("_RayFogBounds", new Vector4(fogBounds.x, fogBounds.y, fogBounds.width, fogBounds.height));
                material.SetFloat("_FogExtinction", fogSource != null ? fogExtinction : 0);
                if (fogSource != null)
                {
                    int fw = Mathf.Clamp(Mathf.CeilToInt(.5f * target.width * fogBounds.width / bounds.width), 1, 2048);
                    int fh = Mathf.Clamp(Mathf.CeilToInt(.5f * target.height * fogBounds.height / bounds.height), 1, 2048);
                    localFog = RenderTexture.GetTemporary(fw, fh,
                        0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear);
                    localFog.filterMode = FilterMode.Bilinear;
                    localFog.wrapMode = TextureWrapMode.Clamp;
                    fogSource.DrawDensity(fogBounds, localFog);
                }
                material.SetTexture("_RayFog", localFog ? (Texture)localFog : Texture2D.blackTexture);
                gpu.Mark(5);
                if (shafts)
                {
                    // Project both cloud layers once. Elevated samples look up the
                    // ground end of the same ray, including points outside the camera.
                    Vector2 shift = -LowerCloudHeight * (Vector2.up + shaftSlope);
                    float pad = Mathf.Max(2, ceiling) + Mathf.Max(0, BeamSampleRadius - 1.25f);
                    Vector2 origin = bounds.min + Vector2.Min(shift, Vector2.zero) - Vector2.one * pad;
                    Vector2 end = bounds.max + Vector2.Max(shift, Vector2.zero) + Vector2.one * pad;
                    float texels = Mathf.Clamp(.5f * target.width / bounds.width, 8, 32);
                    origin = new Vector2(Mathf.Floor(origin.x * texels), Mathf.Floor(origin.y * texels)) / texels;
                    Vector2 size = end - origin;
                    // Store both edge profiles from the same cloud noise samples.
                    var openingFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8_UNorm;
                    if (!SystemInfo.IsFormatSupported(openingFormat, UnityEngine.Experimental.Rendering.FormatUsage.Render))
                        openingFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm;
                    openings = RenderTexture.GetTemporary(Mathf.Clamp(Mathf.CeilToInt(size.x * texels), 1, 2048),
                        Mathf.Clamp(Mathf.CeilToInt(size.y * texels), 1, 2048), 0, openingFormat);
                    openings.filterMode = FilterMode.Bilinear;
                    openings.wrapMode = TextureWrapMode.Clamp;
                    material.SetVector("_OpeningBounds", new Vector4(origin.x, origin.y,
                        Mathf.Max(size.x, openings.width / texels), Mathf.Max(size.y, openings.height / texels)));
                    Graphics.Blit(Texture2D.blackTexture, openings, material, 13);
                    if (prefilterShafts)
                    {
                        filteredOpenings = RenderTexture.GetTemporary(openings.descriptor);
                        filteredOpenings.filterMode = FilterMode.Bilinear;
                        filteredOpenings.wrapMode = TextureWrapMode.Clamp;
                        Graphics.Blit(openings, filteredOpenings, material, 15);
                    }
                    material.SetTexture("_Openings", filteredOpenings ? filteredOpenings : openings);
                    gpu.Mark(6);
                    int scale = quality == 0 ? 2 : quality == 1 ? 3 : 4;
                    shaftLight = RenderTexture.GetTemporary((target.width + scale - 1) / scale,
                        (target.height + scale - 1) / scale, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
                    shaftLight.filterMode = FilterMode.Bilinear;
                    shaftLight.wrapMode = TextureWrapMode.Clamp;
                    Graphics.Blit(heights, shaftLight, material, 10);
                    material.SetTexture("_ShaftLight", shaftLight);
                }
                else gpu.Mark(6);
                gpu.Mark(7);
                Graphics.Blit(heights, target, material, 0);
                gpu.Finish(localFog);
            }
            finally
            {
                gpu.CancelIncomplete();
                RenderTexture.active = old;
                if (level4)
                {
                    material.DisableKeyword(HeightSkipKeyword);
                    material.DisableKeyword(AirSkipKeyword);
                    material.SetTexture("_Top4", null);
                    material.SetTexture("_Top16", null);
                    RenderTexture.ReleaseTemporary(level4);
                }
                if (level16) RenderTexture.ReleaseTemporary(level16);
                if (openings)
                {
                    material.SetTexture("_Openings", null);
                    RenderTexture.ReleaseTemporary(openings);
                }
                if (filteredOpenings) RenderTexture.ReleaseTemporary(filteredOpenings);
                if (shaftLight)
                {
                    material.SetTexture("_ShaftLight", null);
                    RenderTexture.ReleaseTemporary(shaftLight);
                }
                if (localFog)
                {
                    material.SetTexture("_RayFog", null);
                    RenderTexture.ReleaseTemporary(localFog);
                }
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

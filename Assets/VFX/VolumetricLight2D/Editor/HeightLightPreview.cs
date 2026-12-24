using LightShape = TidalResonance.VFX.LightShape;
using TidalResonance.VFX;
using static TidalResonance.VFX.HeightLightSettings;
using static TidalResonance.VFX.HeightLightRenderer;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TidalResonance.Editor
{
    // Read-only Scene view overlay. No camera, Renderer Feature or scene components.
    internal sealed partial class HeightLightPreview : EditorWindow
    {
        private static readonly string[] Views = { "合成", "地面高度", "表面受光", "空气散射", "原图", "世界法线", "表面高度", "仅投影" };
        internal static readonly string[] Shapes = { "自动识别", "建筑", "树冠", "岩石", "直立角色", "忽略", "灯具", "镂空结构", "低矮实体", "桥面" };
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
        private static readonly string[] CloudLayers = { "双层", "高云", "低云" };
        private enum Panel { Lighting, Weather, Color, Structure }
        private static readonly string[] PanelNames = { "光照", "天气", "调色", "结构与调试" };
        private Panel panel;
        private readonly Vector2[] panelScroll = new Vector2[PanelNames.Length];
        private static readonly string[] QualityLabels = { "精细", "均衡", "性能" };
        private static readonly GUIContent QualityLabel = new GUIContent("预览精度",
            "精细使用原始精度。均衡在大视口半分辨率采样散射。性能进一步降低地面精度。表面和法线保持全分辨率。");
        private bool showTimings;
        private bool showRamp, enabledPreview = true;
        [SerializeField] private HeightLightSettings settings = new HeightLightSettings { minCloudScale = .25f };
        private HeightLightRenderer lighting;

        [MenuItem("Tools/Tidal Resonance/光影预览")]
        private static void Open()
        {
            var window = GetWindow<HeightLightPreview>("光影预览");
            window.minSize = new Vector2(380, 535);
            window.Show();
        }

        internal bool PointPreviewReady => enabledPreview && lighting != null && lighting.view == 0;
        internal float PreviewHour => lighting.hour;
        internal HeightLightRenderer PreviewRenderer => lighting;
        private static HeightLightPreview activeScene;
        internal static HeightLightRenderer SceneLighting =>
            activeScene && activeScene.PointPreviewReady ? activeScene.lighting : null;

        internal static HeightLightPreview OpenForPoints()
        {
            bool existing = HasOpenInstances<HeightLightPreview>();
            var window = GetWindow<HeightLightPreview>("光影预览", false);
            if (!existing)
            {
                window.settings.cycling = true;
                window.Seek(0);
            }
            window.minSize = new Vector2(380, 535);
            window.enabledPreview = true;
            window.lighting.view = 0;
            window.Repaint();
            SceneView.RepaintAll();
            return window;
        }

        internal void DrawPointClock()
        {
            if (!settings.cycling)
            {
                if (GUILayout.Button("启用光影预览的昼夜循环"))
                {
                    settings.cycling = true;
                    Seek(lighting.hour);
                    Repaint();
                }
                return;
            }
            DrawClock();
            if (GUI.changed) Repaint();
        }

        private void OnEnable()
        {
            PreviewMapCoverage.Acquire();
            lighting = new HeightLightRenderer(settings, PreviewMapCoverage.Shared)
            {
                spriteKey = LightStructure.Key,
                densitySource = FogPreviewWindow.DensitySource
            };
            lighting.colorVolume.PreviewProfile(loadedProfile);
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
            if (activeScene == this) activeScene = null;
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
            lighting?.Dispose();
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
                if (changed is Transform || (changed is SpriteRenderer sr && lighting.tracked.Contains(sr)))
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
            if (lighting.selectedShape != LightShape.Auto || lighting.selectionScale != 1 || lighting.selectionLift != 0) Refresh();
            lighting.selectionScale = 1;
            lighting.selectionLift = 0;
            lighting.selectedShape = LightShape.Auto;
            Repaint();
        }

        private void RefreshDetail()
        {
            lighting.rebake = true;
            Repaint();
            SceneView.RepaintAll();
        }

        private void Refresh()
        {
            lighting.dirty = true;
            SceneView.RepaintAll();
        }

        [SerializeField] private HeightLightProfile profile;
        [SerializeField] private HeightLightProfile loadedProfile;

        private void DrawProfileControls()
        {
            EditorGUILayout.BeginHorizontal();
            profile = (HeightLightProfile)EditorGUILayout.ObjectField(profile, typeof(HeightLightProfile), false);
            using (new EditorGUI.DisabledScope(!profile))
            {
                if (GUILayout.Button("读取", GUILayout.Width(44)))
                {
                    settings.orbit = null;
                    JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(profile.settings), settings);
                    loadedProfile = profile;
                    lighting.colorVolume.PreviewProfile(loadedProfile);
                    LightStructure.SetBuildingDetail(settings.buildingDetail);
                    playing = editZone = false;
                    selectedZone = lighting.view = 0;
                    lighting.SetHour(lighting.hour);
                    lighting.rampDirty = lighting.weatherDirty = true;
                    Refresh();
                }
                if (GUILayout.Button("更新配置", GUILayout.Width(74))) SaveProfile(false);
            }
            if (GUILayout.Button("另存运行时配置", GUILayout.Width(110))) SaveProfile(true);
            EditorGUILayout.EndHorizontal();
        }

        private void SaveProfile(bool create)
        {
            string path = null;
            if (create)
            {
                path = EditorUtility.SaveFilePanelInProject("另存运行时光影配置", "HeightLight", "asset",
                    "保存在 Editor 目录之外，拖到相机的 Height Light Camera 组件。", "Assets/VFX/VolumetricLight2D");
                if (string.IsNullOrEmpty(path)) return;
                if (path.IndexOf("/Editor/", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ShowNotification(new GUIContent("请选择 Editor 目录之外的位置"));
                    return;
                }
                path = AssetDatabase.GenerateUniqueAssetPath(path);
            }
            else path = AssetDatabase.GetAssetPath(profile);
            var volumes = SceneColorBaker.Bake(path, settings, create ? loadedProfile : profile);
            if (create) profile = CreateInstance<HeightLightProfile>();
            else Undo.RecordObject(profile, "更新运行时光影配置");
            profile.volumes = volumes;
            settings.buildingDetail = LightStructure.BuildingDetail;
            profile.settings = JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(settings));
            if (create) AssetDatabase.CreateAsset(profile, path);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            loadedProfile = profile;
            lighting.colorVolume.PreviewProfile(loadedProfile);
            EditorGUIUtility.PingObject(profile);
            ShowNotification(new GUIContent("已保存光影和天气配置"));
        }

        private void OnGUI()
        {
            CheckWeatherScene();
            DrawProfileControls();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();
            enabledPreview = EditorGUILayout.ToggleLeft("2D 场景预览", enabledPreview, EditorStyles.boldLabel);
            if (GUILayout.Button(lighting.view == CloudFlowView ? "返回合成" : "云气流场", EditorStyles.miniButton, GUILayout.Width(84)))
            {
                lighting.view = lighting.view == CloudFlowView ? 0 : CloudFlowView;
                SceneView.RepaintAll();
            }
            if (settings.weather.enabled && GUILayout.Button(lighting.view == 8 ? "返回合成" : "天气权重", EditorStyles.miniButton, GUILayout.Width(84)))
            {
                lighting.view = lighting.view == 8 ? 0 : 8;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();
            int mode = GUILayout.SelectionGrid(lighting.view >= Views.Length ? -1 : lighting.view, Views, 4);
            if (mode >= 0) lighting.view = mode;
            EditorGUILayout.Space(4);
            if (lighting.view == CloudFlowView)
            {
                EditorGUILayout.BeginHorizontal();
                lighting.cloudLayer = GUILayout.Toolbar(lighting.cloudLayer, CloudLayers);
                lighting.cloudArrows = GUILayout.Toggle(lighting.cloudArrows, "风向箭头", GUILayout.Width(90));
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField("青色为高云，橙色为低云，白色为重叠，深色为云隙。", EditorStyles.miniLabel);
            }
            else DrawLightingMode();
            if (lighting.view == 8)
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
            else if (!lighting.material && enabledPreview && lighting.view != 4)
                EditorGUILayout.HelpBox("等待 Scene 重绘。若预览未显示，请检查预览 Shader 是否导入成功。", MessageType.Info);
            if (lighting.skippedMaps > 0)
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
            if (lighting.view == CloudFlowView)
            {
                EditorGUILayout.LabelField("未投影的云密度", EditorStyles.boldLabel);
                DrawCloudControls();
                EditorGUILayout.HelpBox("箭头表示各层风速和方向。云速为 0 时冻结两层，负值反向。参数与合成视图共用。", MessageType.Info);
                return;
            }
            if (settings.cycling) DrawDaySettings();
            EditorGUILayout.LabelField("共用投影", EditorStyles.boldLabel);
            settings.strength = EditorGUILayout.Slider(new GUIContent("接地端投影强度",
                "沿用原投影强度作为明暗基准。悬空物体按离受影面的距离衰减。"), settings.strength, 0, 1);
            settings.farStrength = Mathf.Min(settings.strength, EditorGUILayout.Slider(new GUIContent("远端投影强度",
                "不超过接地端强度，与柔化共用远端距离。两端同值可关闭衰减，关闭柔化后仍可衰减。"),
                settings.farStrength, 0, 1));
            settings.grassHeight = EditorGUILayout.IntSlider(new GUIContent("草叶高度（像素）",
                "仅影响 HeightShapes 的 Grass Tiles 上的方向光和点光投影。0 关闭草形，100 像素为 1 世界单位。"),
                settings.grassHeight, 0, MaxGrassHeight);
            using (new EditorGUI.DisabledScope(settings.grassHeight == 0))
            {
                settings.grassWidth = EditorGUILayout.IntSlider(new GUIContent("草叶宽度（像素）",
                    "控制投影边缘的单片草叶宽度。1 恢复原来的细草，调宽后草簇间距会同步增大。"),
                    settings.grassWidth, 1, 4);
                settings.grassTips = EditorGUILayout.Toggle("草尖透光", settings.grassTips);
            }
            settings.cloudRays = EditorGUILayout.ToggleLeft("云隙光 · 隐形云层", settings.cloudRays, EditorStyles.boldLabel);
            if (settings.cloudRays)
            {
                DrawCloudControls();
                settings.rayStrength = EditorGUILayout.Slider("光束强度", settings.rayStrength, 0, 10);
                settings.prefilterShafts = EditorGUILayout.ToggleLeft(new GUIContent("沿光束方向预过滤",
                    "按光束采样间距平滑云缝透光图，减少早晚的重复条纹。关闭可对比原效果。"), settings.prefilterShafts);
                if (settings.cycling) DrawShaftVisibility();
                settings.clearScatter = EditorGUILayout.Slider("无雾光束底强度", settings.clearScatter, 0, .3f);
                settings.fogExtinction = EditorGUILayout.Slider("雾层消光", settings.fogExtinction, 0, 2);
                settings.fogBoost = EditorGUILayout.Slider("局部雾散射增益", settings.fogBoost, 0, 6);
                EditorGUILayout.HelpBox("双层云差速移动，云速为 0 时同时冻结。雾区预览选合成，观察消光对地面、散射对空中的影响。", MessageType.Info);
            }
            EditorGUILayout.LabelField("晴天和阴天的光照参数及预设总览在「调色」页。", EditorStyles.miniLabel);
        }


        private void DrawCloudControls()
        {
            settings.cloudCover = EditorGUILayout.Slider("云量", settings.cloudCover, 0, 1);
            float min = settings.CloudMin, max = settings.CloudMax;
            min = EditorGUILayout.Slider("最小云团（倍）", min, .25f, 4f);
            max = EditorGUILayout.Slider("最大云团（倍）", Mathf.Max(min, max), .25f, 4f);
            settings.minCloudScale = Mathf.Min(min, max);
            settings.cloudScale = max;
            EditorGUILayout.LabelField(settings.CloudMin == settings.CloudMax
                ? "固定尺度 · 拉开上下限可混合粗细不同的云缝"
                : "高云和低云各自混合大小云团，粗细分布随风移动", EditorStyles.miniLabel);
            settings.cloudSpeed = EditorGUILayout.Slider("云速（世界单位/秒）", settings.cloudSpeed, -2, 2);
            settings.raySoftness = EditorGUILayout.Slider(new GUIContent("近云端光束柔化", "低云出口的最小柔化，控制云缝边缘。"),
                settings.raySoftness, 0, 1);
            settings.groundRaySoftness = Mathf.Max(settings.raySoftness, EditorGUILayout.Slider(new GUIContent("近地端光束柔化",
                "地面光斑的最大柔化。光束随高度降低逐渐变柔，两端相同可关闭渐变。"), lighting.ShaftFootSoftness, 0, 1));
        }

        private void DrawStructureControls()
        {
            EditorGUILayout.LabelField("高度场与建筑", EditorStyles.boldLabel);
            settings.hierarchicalShadows = EditorGUILayout.ToggleLeft(new GUIContent("分层加速地表阴影",
                "用 4×4 和 16×16 最大高度跳过空区。密集场景可能更慢。"), settings.hierarchicalShadows);
            using (new EditorGUI.DisabledScope(!settings.hierarchicalShadows))
                settings.hierarchicalAir = EditorGUILayout.ToggleLeft(new GUIContent("空气散射复用分层高度场",
                    "保留原有采样位置与树冠透光计算。关闭可单独对比散射耗时，不影响丁达尔光束。"), settings.hierarchicalAir);
            EditorGUI.BeginChangeCheck();
            settings.quality = EditorGUILayout.Popup(QualityLabel, settings.quality, QualityLabels);
            settings.heightScale = EditorGUILayout.Slider("全局高度倍率", settings.heightScale, .4f, 1.6f);
            if (EditorGUI.EndChangeCheck()) { lighting.rebake = true; SceneView.RepaintAll(); }
            EditorGUI.BeginChangeCheck();
            settings.thickness = EditorGUILayout.Slider("体积厚度", settings.thickness, 0, 1.6f);
            settings.ridge = EditorGUILayout.Slider("屋脊增高比例", settings.ridge, .05f, .55f);
            if (EditorGUI.EndChangeCheck()) Refresh();
            LightStructure.DrawBuildingDetail();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("选中对象 · 临时预览", EditorStyles.boldLabel);
            var selected = Selection.activeTransform;
            EditorGUILayout.LabelField("当前对象", selected ? selected.name : "未选中场景对象");
            LightShape shape = (LightShape)EditorGUILayout.Popup("选中对象形状", (int)lighting.selectedShape, Shapes);
            if (shape != lighting.selectedShape) { lighting.selectedShape = shape; Refresh(); }
            float multiplier = EditorGUILayout.Slider("选中对象高度倍率", lighting.selectionScale, .25f, 2.5f);
            if (lighting.selectionScale == 1 && multiplier != 1) Refresh();
            lighting.selectionScale = multiplier;
            if (selected)
            {
                float lift = EditorGUILayout.Slider("临时离地高度（世界单位）", lighting.selectionLift, 0, 5);
                if (lighting.selectionLift != lift) { lighting.selectionLift = lift; Refresh(); }
            }
            if (EditorGUI.EndChangeCheck()) { lighting.rebake = true; SceneView.RepaintAll(); }
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("结构预览")) LightStructureWindow.Open();
            if (GUILayout.Button("重新扫描场景")) Refresh();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField($"已识别 {lighting.ProxyCount} 个代理 · 关闭窗口后撤销预览", EditorStyles.miniLabel);
            showTimings = EditorGUILayout.Foldout(showTimings, "CPU 性能采样（最近一次）", true);
            if (showTimings)
            {
                EditorGUILayout.LabelField($"扫描 {lighting.scanMs:F2} ms    重建 {lighting.bakeMs:F2} ms    渲染提交 {lighting.submitMs:F2} ms");
                EditorGUILayout.LabelField($"高度场（{lighting.builtTiles} 块）{lighting.fieldMs:F2} ms    表面 {lighting.surfaceMs:F2} ms    上传 {lighting.uploadMs:F2} ms");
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
            DrawShadowSoftness(ref settings.contactSoftness, ref settings.softness, ref settings.softDistance);
            settings.ambient = EditorGUILayout.Slider(AmbientLabel, settings.ambient, 0, 1);
            settings.skyFill = EditorGUILayout.Slider(SkyLabel, settings.skyFill, 0, 1);
            if (settings.cycling) settings.followDayContrast = EditorGUILayout.Toggle("对比度随昼夜变化", settings.followDayContrast);
            using (new EditorGUI.DisabledScope(settings.cycling && settings.followDayContrast))
            {
                EditorGUI.BeginChangeCheck();
                float value = EditorGUILayout.Slider(ContrastLabel, lighting.CurrentContrast, 0, 1);
                if (EditorGUI.EndChangeCheck()) settings.contrast = value;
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
            if (settings.cycling)
            {
                string name = editOvercast ? "阴天" : "晴天";
                showDayKeys = EditorGUILayout.Foldout(showDayKeys, name + "预设总览（点击时刻预览）", true);
                if (showDayKeys) DrawPresetTable(editOvercast);
            }
            if (editOvercast)
            {
                DrawOvercastSettings();
                EditorGUILayout.LabelField(settings.weather.enabled
                    ? "阴天参数随「天气」页的本机场景配置保存。"
                    : "区域天气已关闭。可编辑阴天参数，启用后在阴天区域生效。", EditorStyles.miniLabel);
            }
            else DrawClearSettings();

            EditorGUILayout.Space(6);
            if (settings.cycling) DrawVolume();
            EditorGUILayout.LabelField("共用调色", EditorStyles.boldLabel);
            settings.globalColor = EditorGUILayout.ColorField(GlobalLabel, settings.globalColor, true, false, false);
            settings.globalStrength = EditorGUILayout.Slider(GlobalStrengthLabel, settings.globalStrength, 0, MaxGlobalStrength);
            EditorGUILayout.BeginHorizontal();
            showRamp = EditorGUILayout.Foldout(showRamp, "双色设置", true);
            Rect bar = GUILayoutUtility.GetRect(80, 16, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                GUI.DrawTexture(bar, lighting.GetRamp(), ScaleMode.StretchToFill, false);
            EditorGUILayout.EndHorizontal();
            if (!showRamp) return;

            settings.lightTint = EditorGUILayout.Slider("亮部染色", settings.lightTint, 0, .6f);
            settings.preserveInk = EditorGUILayout.Toggle(InkLabel, settings.preserveInk);
            EditorGUI.BeginChangeCheck();
            settings.shadowColor = EditorGUILayout.ColorField(TintLabel, settings.shadowColor, true, false, false);
            settings.lightColor = EditorGUILayout.ColorField(LightLabel, settings.lightColor, true, false, false);
            settings.gradientBlend = EditorGUILayout.Slider(GradientLabel, settings.gradientBlend, 0, 1);
            using (new EditorGUI.DisabledScope(settings.gradientBlend >= 1f))
            {
                settings.low = EditorGUILayout.Slider("暗部阈值", settings.low, .05f, Mathf.Min(.8f, settings.high - .05f));
                settings.high = EditorGUILayout.Slider("亮部阈值", settings.high, Mathf.Max(.2f, settings.low + .05f), .95f);
                float limit = Mathf.Min(Mathf.Min(.5f, settings.high - settings.low), 2 * Mathf.Min(settings.low, 1 - settings.high));
                settings.transition = EditorGUILayout.Slider("过渡宽度", Mathf.Min(settings.transition, limit), .01f, limit);
            }
            if (EditorGUI.EndChangeCheck()) lighting.rampDirty = true;
            if (GUILayout.Button("还原共用配色与晴天对比度"))
            {
                settings.globalColor = DefaultGlobal;
                settings.globalStrength = DefaultGlobalStrength;
                settings.shadowColor = DefaultShadow;
                settings.lightColor = DefaultLight;
                settings.low = .35f;
                settings.high = .7f;
                settings.transition = .2f;
                settings.lightTint = .17f;
                settings.gradientBlend = settings.contrast = 0;
                settings.followDayContrast = true;
                settings.preserveInk = true;
                lighting.rampDirty = true;
                SceneView.RepaintAll();
            }
        }

        private void SetSun(float azimuth, float altitude, float density)
        {
            settings.direction = azimuth;
            settings.elevation = altitude;
            settings.fog = density;
            SceneView.RepaintAll();
        }

        // SceneView clears its camera target to transparent before duringSceneGui.
        // Multiply the actual scene at camera completion, once per view repaint.
        private Camera pendingCamera;

        private void BeginScene(SceneView scene)
        {
            CheckWeatherScene();
            if (Event.current.type != EventType.Repaint) return;
            pendingCamera = enabledPreview && lighting.view == 0 && scene.in2DMode ? scene.camera : null;
        }

        private void AfterPipelineCamera(ScriptableRenderContext context, Camera cam) => AfterCamera(cam);

        private void AfterCamera(Camera cam)
        {
            if (!pendingCamera || cam != pendingCamera) return;
            SceneView scene = SceneView.currentDrawingSceneView;
            if (!scene || scene.camera != cam || !cam.targetTexture) return;
            pendingCamera = null;
            if (sampleKey >= 0) SampleVolume(cam.targetTexture);
            if (settings.cloudRays) FogPreviewWindow.CompositeBeforeLight(cam);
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
            if (enabledPreview && scene.in2DMode && lighting.view != 0 && lighting.view != 4) DrawScene(scene);
            DrawWeatherHandles(scene);
        }

        private void DrawScene(SceneView scene)
        {
            Camera cam = scene.camera;
            lighting.selection = Selection.activeTransform;
            settings.buildingDetail = LightStructure.BuildingDetail;
            lighting.gpu = SampleGpu && scene == SceneView.lastActiveSceneView ? gpu : null;
            bool scanning = lighting.dirty;
            if (!lighting.Render(VisibleBounds(cam), cam.pixelWidth, cam.pixelHeight)) return;
            if (scanning || (panel == Panel.Structure && (showTimings || showGpu))) Repaint();
            if (lighting.view != 0) { DrawDebugOverlay(cam); return; }
            activeScene = this;
            var cmd = CommandBufferPool.Get("Scene lighting");
            try
            {
                lighting.Composite(cmd, cam.targetTexture);
                Graphics.ExecuteCommandBuffer(cmd);
            }
            finally { CommandBufferPool.Release(cmd); }
        }

        private void DrawDebugOverlay(Camera cam)
        {
            Handles.BeginGUI();
            try
            {
                float scale = EditorGUIUtility.pixelsPerPoint;
                GUI.DrawTexture(new Rect(0, 0, cam.pixelWidth / scale, cam.pixelHeight / scale),
                    lighting.overlay, ScaleMode.StretchToFill, false);
            }
            finally { Handles.EndGUI(); }
        }

    }
}

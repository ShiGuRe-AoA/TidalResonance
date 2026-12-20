using TidalResonance.VFX;
using PointOcclusion = TidalResonance.VFX.HeightLightRenderer.PointOcclusion;
using UnityEditor;
using UnityEngine;

namespace TidalResonance.Editor
{
    internal sealed class HeightPointLightPreview : EditorWindow
    {
        private const string Folder = "Assets/VFX/VolumetricLight2D/Profiles";
        [SerializeField] private HeightLightPreview host;
        [SerializeField] private HeightPointLight lamp;
        [SerializeField] private HeightPointLightProfile profile;
        [SerializeField] private string pending;
        private HeightPointLightProfile draft;
        private SerializedObject fields;
        private HeightLightRenderer renderer;
        private Vector2 scroll;
        private float displayedHour = -1;
        private bool guides = true, shadows;
        private static readonly string[] OcclusionLabels = { "正常遮挡", "忽略自身灯具遮挡", "关闭全部遮挡" };
        [System.NonSerialized] private PointOcclusion occlusion;

        [MenuItem("Tools/Tidal Resonance/点光源预览")]
        private static void Open()
        {
            var selected = Selection.activeGameObject;
            ShowFor(selected ? selected.GetComponentInParent<HeightPointLight>() : null);
        }

        internal static void ShowFor(HeightPointLight target)
        {
            var preview = HeightLightPreview.OpenForPoints();
            var window = GetWindow<HeightPointLightPreview>("点光源预览");
            window.host = preview;
            if (target && !EditorUtility.IsPersistent(target) && window.CanReplace())
            {
                window.lamp = target;
                window.Load(target.profile);
            }
            window.Connect();
            window.Focus();
        }

        private void OnEnable()
        {
            minSize = new Vector2(355, 420);
            saveChangesMessage = "点光源配置有未保存的修改。";
            if (!profile && string.IsNullOrEmpty(pending))
                profile = AssetDatabase.LoadAssetAtPath<HeightPointLightProfile>(Folder + "/HeightPointLight_Default.asset");
            if (string.IsNullOrEmpty(pending)) Load(profile);
            else
            {
                draft = CreateInstance<HeightPointLightProfile>();
                JsonUtility.FromJsonOverwrite(pending, draft);
                PrepareDraft();
                hasUnsavedChanges = true;
            }
            SceneView.duringSceneGui += DrawGuides;
            Undo.undoRedoPerformed += UndoChanged;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DrawGuides;
            Undo.undoRedoPerformed -= UndoChanged;
            Disconnect();
            fields?.Dispose();
            DestroyImmediate(draft);
            SceneView.RepaintAll();
        }

        private void Disconnect()
        {
            if (renderer != null && renderer.pointPreview == Resolve)
            {
                renderer.pointPreview = null;
                renderer.debugPointShadows = false;
                renderer.previewOcclusion = PointOcclusion.Normal;
            }
            renderer = null;
        }

        private void Connect()
        {
            var next = host ? host.PreviewRenderer : null;
            if (renderer != next)
            {
                Disconnect();
                renderer = next;
                if (renderer != null) renderer.pointPreview = Resolve;
                SceneView.RepaintAll();
            }
            if (renderer != null)
            {
                renderer.debugPointShadows = shadows;
                renderer.previewOcclusion = occlusion;
            }
        }

        private HeightPointLightProfile Resolve(HeightPointLight light)
        {
            return (lamp ? light == lamp : profile && light.profile == profile) ? draft : null;
        }

        private void OnInspectorUpdate()
        {
            Connect();
            float hour = host && host.PointPreviewReady ? host.PreviewHour : -1;
            if (hour != displayedHour)
            {
                displayedHour = hour;
                Repaint();
            }
        }

        private void DrawGuides(SceneView scene)
        {
            if (!guides || !host || !host.PointPreviewReady || !scene.in2DMode || Event.current.type != EventType.Repaint) return;
            foreach (var light in HeightPointLight.Active)
            {
                if (!light || !Resolve(light)) continue;
                var point = host.PreviewRenderer.ResolvePoint(light);
                Vector3 center = point.center;
                Vector3 ground = new Vector3(center.x, point.groundY);
                string mode = point.automatic ? "自动" :
                    light.heightMode == HeightPointLight.HeightMode.Manual ? "手动" : "备用";
                using (new Handles.DrawingScope(draft.color))
                {
                    Handles.DrawLine(ground, center);
                    Handles.DrawWireDisc(center, Vector3.forward, Mathf.Max(.01f, light.coreRadius));
                    Handles.DrawWireDisc(ground, Vector3.forward,
                        Mathf.Sqrt(Mathf.Max(0, light.radius * light.radius - point.height * point.height)));
                    Handles.Label(center, $"  {light.name}  {mode}高度 {point.height:0.####}  ×{draft.Power(host.PreviewHour):0.00}");
                }
            }
        }

        private bool CanReplace() => !hasUnsavedChanges ||
            EditorUtility.DisplayDialog("点光源预览", "放弃当前未保存的修改？", "放弃", "取消");

        private void PrepareDraft()
        {
            // HideAndDontSave also sets NotEditable, disabling serialized property fields.
            draft.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            fields = new SerializedObject(draft);
            SceneView.RepaintAll();
        }

        private void Load(HeightPointLightProfile source)
        {
            fields?.Dispose();
            DestroyImmediate(draft);
            profile = source;
            draft = source ? Instantiate(source) : CreateInstance<HeightPointLightProfile>();
            PrepareDraft();
            hasUnsavedChanges = !source;
            pending = source ? null : JsonUtility.ToJson(draft);
        }

        private void UndoChanged()
        {
            if (draft)
            {
                string data = JsonUtility.ToJson(draft);
                hasUnsavedChanges = !profile || data != JsonUtility.ToJson(profile);
                pending = hasUnsavedChanges ? data : null;
                Repaint();
                SceneView.RepaintAll();
            }
        }

        public override void SaveChanges()
        {
            if (!profile)
            {
                SaveCopy();
                return;
            }
            Undo.RecordObject(profile, "更新点光源配置");
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(draft), profile);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            pending = null;
            base.SaveChanges();
            SceneView.RepaintAll();
        }

        private void SaveCopy()
        {
            string path = EditorUtility.SaveFilePanelInProject("保存点光源配置", "HeightPointLight", "asset",
                "请选择 Editor 目录之外的位置。", Folder);
            if (string.IsNullOrEmpty(path)) return;
            if (path.IndexOf("/Editor/", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ShowNotification(new GUIContent("请选择 Editor 目录之外的位置"));
                return;
            }
            var copy = Instantiate(draft);
            copy.hideFlags = HideFlags.None;
            AssetDatabase.CreateAsset(copy, AssetDatabase.GenerateUniqueAssetPath(path));
            if (!AssetDatabase.Contains(copy))
            {
                DestroyImmediate(copy);
                return;
            }
            profile = copy;
            pending = null;
            base.SaveChanges();
            SceneView.RepaintAll();
        }

        private void Field(string key) => EditorGUILayout.PropertyField(fields.FindProperty(key));

        private void OnGUI()
        {
            Connect();
            var target = (HeightPointLight)EditorGUILayout.ObjectField("仅预览此灯", lamp, typeof(HeightPointLight), true);
            if (target != lamp && (!target || !EditorUtility.IsPersistent(target)))
            {
                lamp = target;
                SceneView.RepaintAll();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                var source = (HeightPointLightProfile)EditorGUILayout.ObjectField(profile, typeof(HeightPointLightProfile), false);
                if (source != profile && CanReplace()) Load(source);
                if (GUILayout.Button("读取", GUILayout.Width(48)) && CanReplace()) Load(profile);
                if (GUILayout.Button("新建", GUILayout.Width(48)) && CanReplace()) Load(null);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!lamp || !lamp.profile))
                    if (GUILayout.Button("读取灯具配置") && CanReplace()) Load(lamp.profile);
                using (new EditorGUI.DisabledScope(!profile))
                    if (GUILayout.Button("更新配置")) SaveChanges();
                if (GUILayout.Button("另存为")) SaveCopy();
            }
            EditorGUILayout.HelpBox(lamp ? "仅此灯使用草稿，不改变场景绑定。" :
                profile ? "预览所有引用此配置的灯。更新配置会影响所有引用。" : "请选择一盏场景灯试用新配置。", MessageType.Info);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.LabelField("共享昼夜时间", EditorStyles.boldLabel);
            if (!host || !host.PointPreviewReady)
            {
                if (GUILayout.Button("打开光影预览并切换至合成"))
                {
                    host = HeightLightPreview.OpenForPoints();
                    Connect();
                }
            }
            else
            {
                host.DrawPointClock();
                if (draft.Power(host.PreviewHour) <= 0)
                    EditorGUILayout.HelpBox("当前亮度为零。可切换至午夜或检查时钟曲线。", MessageType.Info);
            }

            fields.Update();
            EditorGUILayout.LabelField("光源外观与时钟", EditorStyles.boldLabel);
            Field("color");
            Field("intensity");
            Field("followClock");
            if (draft.followClock) Field("brightness");
            EditorGUILayout.LabelField("雾中光晕", EditorStyles.boldLabel);
            Field("mistScatter");
            using (new EditorGUI.DisabledScope(draft.mistScatter <= 0)) Field("mistSoftness");
            EditorGUILayout.LabelField("遮挡与半影", EditorStyles.boldLabel);
            Field("farDistance");
            Field("contactStrength");
            Field("farStrength");
            Field("soften");
            if (draft.soften)
            {
                Field("sourceRadius");
                Field("contactSoftness");
                Field("farSoftness");
            }
            if (fields.ApplyModifiedProperties()) UndoChanged();

            EditorGUILayout.LabelField("Scene 调试", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            occlusion = (PointOcclusion)EditorGUILayout.Popup("遮挡模式", (int)occlusion, OcclusionLabels);
            if (occlusion == PointOcclusion.Normal)
                EditorGUILayout.LabelField("自身只投射灯杆和灯座，其他灯具完整投影。", EditorStyles.miniLabel);
            if (occlusion != PointOcclusion.Normal)
                EditorGUILayout.HelpBox(occlusion == PointOcclusion.IgnoreFixture
                    ? "同时跳过自身灯杆和灯座的投影。其他物体仍可投影。"
                    : "仅关闭预览点光的投影。保留表面朝向、雾和日光。", MessageType.Info);
            guides = EditorGUILayout.ToggleLeft("灯芯、地面范围与当前亮度", guides);
            shadows = EditorGUILayout.ToggleLeft("遮挡强度（红）与半影宽度（蓝）", shadows);
            if (EditorGUI.EndChangeCheck())
            {
                Connect();
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndScrollView();
        }
    }
}

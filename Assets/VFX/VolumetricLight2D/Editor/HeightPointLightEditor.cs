using TidalResonance.Editor;
using UnityEditor;
using UnityEngine;

namespace TidalResonance.VFX
{
    [CustomEditor(typeof(HeightPointLight)), CanEditMultipleObjects]
    internal sealed class HeightPointLightEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var profile = serializedObject.FindProperty("profile");
            EditorGUILayout.PropertyField(profile);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("emitter"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("includeFixture"));
            var mode = serializedObject.FindProperty("heightMode");
            EditorGUILayout.PropertyField(mode, new GUIContent("高度模式", mode.tooltip));
            bool auto = !mode.hasMultipleDifferentValues && mode.enumValueIndex == (int)HeightPointLight.HeightMode.Automatic;
            var height = serializedObject.FindProperty("height");
            EditorGUILayout.PropertyField(height, new GUIContent(auto ? "备用高度" : "灯芯高度", height.tooltip));
            if (!profile.hasMultipleDifferentValues && !profile.objectReferenceValue)
                DrawPropertiesExcluding(serializedObject, "m_Script", "profile", "emitter", "includeFixture",
                    "heightMode", "height");
            else
                DrawPropertiesExcluding(serializedObject, "m_Script", "profile", "emitter", "includeFixture",
                    "heightMode", "height", "color", "intensity", "shadowStrength", "mistScatter", "followClock", "brightness");
            serializedObject.ApplyModifiedProperties();
            if (targets.Length != 1 || EditorUtility.IsPersistent(target)) return;
            var lamp = (HeightPointLight)target;
            if (auto)
            {
                var lighting = HeightLightPreview.SceneLighting;
                if (!lamp.includeFixture)
                    EditorGUILayout.HelpBox("未启用 Include Fixture，使用备用高度。", MessageType.Info);
                else if (lighting == null)
                    EditorGUILayout.HelpBox("打开点光源预览可查看自动计算的灯芯高度。", MessageType.Info);
                else
                {
                    var point = lighting.ResolvePoint(lamp);
                    if (point.automatic)
                        EditorGUILayout.LabelField("预览灯芯高度", point.height.ToString("0.####"));
                    else
                        EditorGUILayout.HelpBox("未取得有效灯具高度，使用备用高度。请检查灯具精灵与灯芯挂点。", MessageType.Warning);
                }
            }
            if (GUILayout.Button("点光源预览")) HeightPointLightPreview.ShowFor(lamp);
        }

        [DrawGizmo(GizmoType.Selected)]
        private static void DrawLamp(HeightPointLight lamp, GizmoType _)
        {
            var lighting = HeightLightPreview.SceneLighting;
            Vector3 center = lamp.Center;
            Color previous = Gizmos.color;
            Gizmos.color = lamp.LightColor;
            Gizmos.DrawWireSphere(center, lamp.coreRadius);
            if (lighting != null || !lamp.includeFixture || lamp.heightMode == HeightPointLight.HeightMode.Manual)
            {
                var point = lighting?.ResolvePoint(lamp);
                float z = point?.height ?? lamp.height;
                var ground = new Vector3(center.x, point?.groundY ?? center.y - z);
                Gizmos.DrawLine(center, ground);
                Gizmos.DrawWireSphere(ground, Mathf.Sqrt(Mathf.Max(0, lamp.radius * lamp.radius - z * z)));
            }
            Gizmos.color = previous;
        }
    }
}

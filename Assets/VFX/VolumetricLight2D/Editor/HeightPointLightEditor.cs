using UnityEditor;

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
            if (!profile.hasMultipleDifferentValues && !profile.objectReferenceValue)
                DrawPropertiesExcluding(serializedObject, "m_Script", "profile");
            else
                DrawPropertiesExcluding(serializedObject, "m_Script", "profile", "color", "intensity",
                    "shadowStrength", "mistScatter", "followClock", "brightness");
            serializedObject.ApplyModifiedProperties();
            if (targets.Length == 1 && !EditorUtility.IsPersistent(target) && UnityEngine.GUILayout.Button("点光源预览"))
                TidalResonance.Editor.HeightPointLightPreview.ShowFor((HeightPointLight)target);
        }
    }
}

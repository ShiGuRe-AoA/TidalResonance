using UnityEngine;

namespace TidalResonance.VFX
{
    [CreateAssetMenu(menuName = "Tidal Resonance/Height Point Light Profile", fileName = "HeightPointLight_Default")]
    public sealed class HeightPointLightProfile : ScriptableObject
    {
        [InspectorName("光色")] public Color color = new Color(1, .76f, .42f);
        [Min(0), InspectorName("亮度")] public float intensity = 1.85f;
        [InspectorName("跟随时钟")] public bool followClock = true;
        [Tooltip("横轴为游戏小时 0–24，纵轴为亮度倍率。")]
        [InspectorName("时钟亮度曲线")] public AnimationCurve brightness = new AnimationCurve(
            new Keyframe(0, 1), new Keyframe(5, 1), new Keyframe(7, 0),
            new Keyframe(17, 0), new Keyframe(19, 1), new Keyframe(24, 1));

        [Min(0), InspectorName("雾散射强度")] public float mistScatter = .55f;
        [Range(0, 1), InspectorName("散射柔化程度"), Tooltip("仅平滑点光散射使用的雾密度。0 保留原始雾纹，1 按照明半径的一半取样。")]
        public float mistSoftness = .65f;

        [Min(.001f), InspectorName("远端距离")] public float farDistance = 1.2f;
        [Range(0, 1), InspectorName("接地端阴影强度")] public float contactStrength = .94f;
        [Range(0, 1), InspectorName("最远端阴影强度")] public float farStrength = .3f;
        [InspectorName("柔化阴影")] public bool soften = true;
        [Min(0), InspectorName("光源实体半径"), Tooltip("世界单位。增大后，靠近光源的遮挡物会更快达到最远端柔化。")]
        public float sourceRadius = .04f;
        [Range(0, 1), InspectorName("接地端柔化")] public float contactSoftness = .05f;
        [Range(0, 1), InspectorName("最远端柔化")] public float farSoftness = .6f;

        internal float Power(float hour)
        {
            float factor = followClock && brightness != null && brightness.length > 0
                ? brightness.Evaluate(Mathf.Repeat(hour, 24)) : 1;
            return Mathf.Max(0, intensity) * Mathf.Max(0, factor);
        }

        private void OnValidate()
        {
            farStrength = Mathf.Min(farStrength, contactStrength);
            contactSoftness = Mathf.Min(contactSoftness, farSoftness);
        }
    }
}

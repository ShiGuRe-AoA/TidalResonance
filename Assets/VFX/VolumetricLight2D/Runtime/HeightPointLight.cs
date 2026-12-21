using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.VFX
{
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Tidal Resonance/Height Point Light")]
    public sealed class HeightPointLight : MonoBehaviour
    {
        public enum HeightMode
        {
            [InspectorName("自动（灯具高度图）")] Automatic,
            [InspectorName("手动")] Manual
        }

        public HeightPointLightProfile profile;
        [Tooltip("灯芯在画面上的位置。留空时使用本物体的位置。")]
        public Transform emitter;
        [Tooltip("从本物体或子物体的第一个 SpriteRenderer 生成灯具高度和法线。")]
        public bool includeFixture;
        [Tooltip("自动模式按当前灯具高度图的接地行和灯芯位置推算离地高度。")]
        public HeightMode heightMode = HeightMode.Automatic;
        [Min(.01f), Tooltip("手动高度，也用于自动模式无法取得灯具高度时。单位与地图坐标一致。")]
        public float height = .5f;
        [Min(.01f)] public float radius = 1.6f;
        [Range(1, 360), Tooltip("沿局部 +Y 轴照射，360 度为普通点光源。")]
        public float coneAngle = 360f;
        [Range(0, 1), Tooltip("光束边缘渐隐占半张角的比例。")]
        public float coneSoftness = .25f;
        public Color color = new Color(1, .76f, .42f);
        [Min(0)] public float intensity = 1.6f;
        [Range(0, 1)] public float shadowStrength = .92f;
        [Min(0)] public float coreRadius = .065f;
        [Min(0)] public float emission = 1.4f;
        [Min(0)] public float mistScatter = .6f;
        public bool followClock = true;
        [Tooltip("横轴为游戏小时 0–24，纵轴为亮度倍率。")]
        public AnimationCurve brightness = new AnimationCurve(
            new Keyframe(0, 1), new Keyframe(5, 1), new Keyframe(7, 0),
            new Keyframe(17, 0), new Keyframe(19, 1), new Keyframe(24, 1));

        internal static readonly HashSet<HeightPointLight> Active = new HashSet<HeightPointLight>();
        internal static int Revision { get; private set; }
        internal SpriteRenderer Fixture { get; private set; }
        internal Vector2 Center => (emitter ? emitter : transform).position;

        internal Color LightColor => profile ? profile.color : color;
        internal bool FollowClock => profile ? profile.followClock : followClock;

        internal float Power(float hour)
        {
            if (profile) return profile.Power(hour);
            float factor = followClock && brightness != null && brightness.length > 0
                ? brightness.Evaluate(Mathf.Repeat(hour, 24)) : 1;
            return Mathf.Max(0, intensity) * Mathf.Max(0, factor);
        }

        private void OnEnable()
        {
            Active.Add(this);
            Revision++;
        }

        private void OnDisable()
        {
            Active.Remove(this);
            Revision++;
        }

        private void OnTransformChildrenChanged() => Revision++;
        private void OnValidate() => Revision++;

        internal void RefreshFixture()
        {
            Fixture = includeFixture ? GetComponentInChildren<SpriteRenderer>(true) : null;
        }
    }
}

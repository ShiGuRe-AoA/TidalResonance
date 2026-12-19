using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.VFX
{
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Tidal Resonance/Height Point Light")]
    public sealed class HeightPointLight : MonoBehaviour
    {
        public HeightPointLightProfile profile;
        [Tooltip("灯芯在画面上的位置。留空时使用本物体的位置。")]
        public Transform emitter;
        [Tooltip("从本物体或子物体的第一个 SpriteRenderer 生成灯具高度和法线。")]
        public bool includeFixture;
        [Min(.01f), Tooltip("灯芯离地高度，单位与地图坐标一致。")]
        public float height = .5f;
        [Min(.01f)] public float radius = 1.6f;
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
            var curve = profile ? profile.brightness : brightness;
            float factor = FollowClock && curve != null && curve.length > 0
                ? curve.Evaluate(Mathf.Repeat(hour, 24)) : 1;
            return Mathf.Max(0, profile ? profile.intensity : intensity) * Mathf.Max(0, factor);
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

        private void OnDrawGizmosSelected()
        {
            Vector3 center = Center;
            var previous = Gizmos.color;
            Gizmos.color = LightColor;
            Gizmos.DrawWireSphere(center, coreRadius);
            Vector3 ground = center - Vector3.up * height;
            Gizmos.DrawLine(center, ground);
            Gizmos.DrawWireSphere(ground, Mathf.Sqrt(Mathf.Max(0, radius * radius - height * height)));
            Gizmos.color = previous;
        }
    }
}

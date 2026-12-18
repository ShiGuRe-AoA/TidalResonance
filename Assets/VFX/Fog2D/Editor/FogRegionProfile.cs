using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Editor
{
    // One connected weather event. Adjacent rectangles share one simulation and have no internal seams.
    [Serializable]
    internal sealed class FogRegion
    {
        internal const int MaxParts = 8;
        internal const int MaxBendPercent = 20;
        private const float MaxBend = MaxBendPercent / 100f;
        public List<Rect> parts = new List<Rect> { new Rect(-8, -5, 16, 10) };
        public float border = 3, rise = 6, fall = 9;
        public float patchSize = 6, variation = .85f, incoming = .8f;
        public Color tint = new Color(.80f, .89f, .94f);
        public float density = .48f, coverage = .68f, softness = .35f, size = 1.15f, retention = .12f;
        public float horizontalStretch = 2.5f;
        public float speed = 1, angle;
        [SerializeField, Range(0, MaxBend)] private float bend = MaxBend;
        internal float Bend
        {
            get => Mathf.Clamp(bend, 0, MaxBend);
            set => bend = Mathf.Clamp(value, 0, MaxBend);
        }
        public float eddy = 1.3f, stretch = 1.7f, power = .52f, detail = .42f;
        public float wind = .5f, heading, evolution = .65f, refraction = .09f;

        internal bool Contains(Vector2 player)
        {
            foreach (var r in parts)
                if (player.x >= r.xMin && player.x <= r.xMax && player.y >= r.yMin && player.y <= r.yMax)
                    return true;
            return false;
        }

        internal Rect Bounds(float margin)
        {
            Rect area = parts[0];
            for (int i = 1; i < parts.Count; i++)
            {
                area.min = Vector2.Min(area.min, parts[i].min);
                area.max = Vector2.Max(area.max, parts[i].max);
            }
            return Rect.MinMaxRect(area.xMin - margin, area.yMin - margin, area.xMax + margin, area.yMax + margin);
        }

        internal float Advance(float progress, bool inside, float seconds)
        {
            // TODO: 本地 main 接入 GameClock 后，将区域时段与玩家位置同时作为起雾条件。
            return Mathf.MoveTowards(progress, inside ? 1 : 0, seconds / Mathf.Max(.1f, inside ? rise : fall));
        }
    }

    internal sealed class FogRegionProfile : ScriptableObject
    {
        public FogRegion region = new FogRegion();
    }
}

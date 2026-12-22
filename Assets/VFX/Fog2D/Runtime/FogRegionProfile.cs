using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.VFX
{
    [Serializable]
    internal class FogSettings
    {
        internal const int MaxBendPercent = 20;
        private const float MaxBend = MaxBendPercent / 100f;
        public float border = 3, rise = 6, fall = 9;
        public float patchSize = 6, variation = .85f, incoming = .8f;
        public float softness = .35f, size = 1.15f, retention = .12f;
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

        internal float Advance(float progress, bool inside, float seconds)
        {
            return Mathf.MoveTowards(progress, inside ? 1 : 0, seconds / Mathf.Max(.1f, inside ? rise : fall));
        }
    }

    // Legacy serialization only. Do not rewrite an asset until the user saves.
    [Serializable]
    internal sealed class FogRegion : FogSettings
    {
        public List<Rect> parts = new List<Rect> { new Rect(-8, -5, 16, 10) };
        public Color tint = new Color(.80f, .89f, .94f);
        public float density = .48f, coverage = .68f;
    }

    [Serializable]
    internal sealed class FogVariant
    {
        public string name = "默认";
        public Color tint = new Color(.80f, .89f, .94f);
        public float density = .48f, coverage = .68f;
    }

    [Serializable]
    internal sealed class FogCategory : FogSettings
    {
        public string name = "默认";
        public AnimationCurve edgeDensity;
        public AnimationCurve edgeCoverage;
        public Vector2 breakupRange;
        public FogCategory() => ResetEdge();
        [NonSerialized] internal int edgeRevision;

        private static AnimationCurve DefaultEdge(float start) =>
            new AnimationCurve(new Keyframe(0, 1), new Keyframe(start, 1), new Keyframe(1, 0));

        internal void ResetEdge()
        {
            edgeDensity = DefaultEdge(.35f);
            edgeCoverage = DefaultEdge(.27f);
            breakupRange = new Vector2(.3f, .85f);
            edgeRevision++;
        }

        public List<FogVariant> variants = new List<FogVariant> { new FogVariant() };
        public int defaultVariant;
        [NonSerialized] internal int? preview;
        internal FogVariant Active => (preview ?? defaultVariant) < 0 ? null : variants[preview ?? defaultVariant];
    }

    [Serializable]
    internal sealed class FogMap
    {
        public List<FogCategory> categories = new List<FogCategory>();
        public List<FogPolygon> areas = new List<FogPolygon>();

        internal static FogMap Convert(FogRegion old)
        {
            var map = new FogMap();
            var category = new FogCategory();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(old), category);
            category.variants[0] = new FogVariant { tint = old.tint, density = old.density, coverage = old.coverage };
            map.categories.Add(category);
            foreach (Rect r in old.parts)
                map.areas.Add(new FogPolygon {
                    name = "区域 " + (map.areas.Count + 1),
                    vertices = new List<Vector2> { r.min, new Vector2(r.xMax, r.yMin), r.max, new Vector2(r.xMin, r.yMax) }
                });
            return map;
        }

        internal bool Valid()
        {
            if (areas == null || categories == null || areas.Count == 0 || categories.Count == 0) return false;
            var names = new HashSet<string>();
            foreach (var c in categories)
            {
                if (c == null || string.IsNullOrWhiteSpace(c.name) || !names.Add(c.name) ||
                    c.variants == null || c.variants.Count == 0 || c.defaultVariant < -1 || c.defaultVariant >= c.variants.Count) return false;
                var labels = new HashSet<string> { "无雾" };
                foreach (var v in c.variants)
                    if (v == null || string.IsNullOrWhiteSpace(v.name) || !labels.Add(v.name)) return false;
            }
            foreach (var area in areas)
                if (area == null || area.category < 0 || area.category >= categories.Count || !area.Valid()) return false;
            return true;
        }

        internal FogMap Copy() => JsonUtility.FromJson<FogMap>(JsonUtility.ToJson(this));
    }

    public sealed class FogRegionProfile : ScriptableObject
    {
        [SerializeField, HideInInspector] private FogRegion region = new FogRegion();
        [SerializeField] private FogMap map;
        [SerializeField] private int version;

        internal FogMap Read()
        {
            var result = version == 0 && region?.parts != null ? FogMap.Convert(region) : map?.Copy();
            if (result == null || !result.Valid()) return null;
            foreach (var category in result.categories)
                if (category.edgeDensity == null || category.edgeDensity.length < 2 ||
                    category.edgeCoverage == null || category.edgeCoverage.length < 2)
                    category.ResetEdge();
            return result;
        }

        internal void Store(FogMap value)
        {
            map = value.Copy();
            version = 1;
            region = null;
        }
    }
}

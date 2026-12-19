using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.VFX
{
    [Serializable]
    internal sealed class FogPolygon
    {
        internal const int Limit = 64;
        public string name = "区域";
        public int category;
        public List<Vector2> vertices = new List<Vector2>();

        internal Rect Bounds(float margin)
        {
            Vector2 min = vertices[0], max = min;
            foreach (var p in vertices) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            return Rect.MinMaxRect(min.x - margin, min.y - margin, max.x + margin, max.y + margin);
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        internal bool Contains(Vector2 p)
        {
            bool inside = false;
            var a = vertices[vertices.Count - 1];
            foreach (var b in vertices)
            {
                Vector2 edge = b - a;
                float cross = Cross(edge, p - a);
                if (Mathf.Abs(cross) <= .00001f * edge.magnitude && Vector2.Dot(p - a, p - b) <= 0) return true;
                if ((a.y > p.y) != (b.y > p.y) && (cross > 0) == (edge.y > 0)) inside = !inside;
                a = b;
            }
            return inside;
        }

        internal bool Valid()
        {
            var v = vertices;
            if (v == null || v.Count < 3 || v.Count > Limit) return false;
            float twiceArea = 0;
            for (int i = 0; i < v.Count; i++)
            {
                Vector2 a = v[i], b = v[(i + 1) % v.Count], e = b - a;
                if (e.sqrMagnitude < .0001f) return false;
                var prev = v[(i + v.Count - 1) % v.Count] - a;
                if (Mathf.Abs(Cross(prev, e)) < .000001f && Vector2.Dot(prev, e) > 0) return false;
                twiceArea += Cross(a - v[0], b - v[0]);
                for (int j = i + 2; j < v.Count; j++)
                {
                    if (i == 0 && j == v.Count - 1) continue;
                    Vector2 c = v[j], d = v[(j + 1) % v.Count];
                    Vector2 overlap = Vector2.Min(Vector2.Max(a,b), Vector2.Max(c,d)) -
                                      Vector2.Max(Vector2.Min(a,b), Vector2.Min(c,d));
                    if (overlap.x < 0 || overlap.y < 0) continue;
                    if (Cross(e,c-a) * Cross(e,d-a) <= 0 && Cross(d-c,a-c) * Cross(d-c,b-c) <= 0) return false;
                }
            }
            return Mathf.Abs(twiceArea) > .001f;
        }

        // A scanline between vertex heights avoids ambiguous intersections at a corner.
        internal Vector2 Interior()
        {
            var center = Bounds(0).center;
            if (Contains(center)) return center;
            var heights = vertices.ConvertAll(p => p.y);
            heights.Sort();
            var hits = new List<float>();
            float widest = 0;
            for (int i = 1; i < heights.Count; i++)
            {
                if (heights[i] == heights[i - 1]) continue;
                float y = (heights[i] + heights[i - 1]) * .5f;
                hits.Clear();
                var a = vertices[vertices.Count - 1];
                foreach (var b in vertices)
                {
                    if ((a.y > y) != (b.y > y)) hits.Add(a.x + (b.x - a.x) * (y - a.y) / (b.y - a.y));
                    a = b;
                }
                hits.Sort();
                for (int k = 1; k < hits.Count; k += 2)
                    if (hits[k] - hits[k-1] > widest)
                    {
                        widest = hits[k] - hits[k-1];
                        center = new Vector2(hits[k-1] + widest * .5f, y);
                    }
            }
            return center;
        }
    }
}

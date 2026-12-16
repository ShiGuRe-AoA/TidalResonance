using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Editor
{
    // Fit V-shaped lines to the two sides of a common ridge. Reject paint
    // details whose positions do not agree with the fit on the second pass.
    internal static class RoofTrace
    {
        private struct Line
        {
            internal float mid, peak, slope;
            internal float At(float x) => peak + slope * Mathf.Abs(x - mid);
        }

        private static bool Fit(List<Vector2> points, int width, int span, float mid, out Line line)
        {
            line = new Line { mid = mid };
            for (int pass = 0; pass < 2; pass++)
            {
                double x = 0, y = 0, xx = 0, xy = 0;
                int left = 0, n = 0;
                foreach (var p in points)
                {
                    if (pass != 0 && Mathf.Abs(line.At(p.x) - p.y) >= span * .028f) continue;
                    double d = Math.Abs(p.x - mid);
                    x += d; y += p.y; xx += d * d; xy += d * p.y;
                    if (p.x < mid) left++;
                    n++;
                }
                if (Math.Min(left, n - left) < Mathf.Max(3, width * .035f) || n * xx <= x * x) return false;
                line.slope = (float)((n * xy - x * y) / (n * xx - x * x));
                line.peak = (float)((y - line.slope * x) / n);
            }
            return line.slope > .08f && line.slope < 2;
        }

        internal static StructureLines Estimate(RoofSilhouette a, LightShape shape)
        {
            var result = new StructureLines { shape = shape };
            float contact = (a.Root + .5f) / a.H;
            result.ground.Add(new Vector2(0, contact));
            result.ground.Add(new Vector2(1, contact));
            if (shape != LightShape.Roof) return result;

            // A sudden step in both sides of the skyline separates lower wings.
            int l = a.Left, r = a.Right;
            float jump = a.Span * .12f;
            while (l < r && a.First[l] - a.First[l + 1] < jump) l++;
            while (r > l && a.First[r] - a.First[r - 1] < jump) r--;
            if (r - l > a.Width * .2f && Math.Min(l - a.Left, a.Right - r) >= Mathf.Max(3, a.Width * .04f)
                && Trace(a, l, r, result.roofs)) return result;

            // With weak colour evidence leave a single editable gable.
            var band = new RoofBand { peak = 1 };
            int mid = (a.Left + a.Right) / 2;
            foreach (int x in new[] { a.Left, mid, a.Right })
            {
                float t = Mathf.Min(a.First[x], a.Top + a.Span * .36f);
                Knot(band, a, x, t, t + (a.Root - t) * .34f);
            }
            result.roofs.Add(band);
            return result;
        }

        private static void Knot(RoofBand band, RoofSilhouette a, float x, float top, float bottom)
        {
            float u = (x + .5f) / a.W;
            if (band.knots.Count > 0 && u <= band.knots[band.knots.Count - 1].x) return;
            band.knots.Add(new Vector3(u, Mathf.Clamp01(top / a.H), Mathf.Clamp01(bottom / a.H)));
        }

        private static int Bin(Color32 c) => (c.r >> 4) * 256 + (c.g >> 4) * 16 + (c.b >> 4);

        private static bool Trace(RoofSilhouette a, int l, int r, List<RoofBand> output)
        {
            int w = a.W, span = a.Span, gap = Mathf.Max(1, Mathf.RoundToInt(span * .014f));
            var bins = new int[4096];
            int total = 0;
            for (int i = 0; i < a.Pixels.Length; i++)
                if (a.Has(i) && i / w - a.First[i % w] < span * .09f)
                {
                    bins[Bin(a.Pixels[i])]++;
                    total++;
                }
            var tile = new byte[a.Pixels.Length];
            for (int i = 0; i < tile.Length; i++)
                if (a.Has(i) && bins[Bin(a.Pixels[i])] >= total * .012f) tile[i] = 1;

            var main = new List<Vector2>();
            var wings = new List<Vector2>();
            var upper = new List<Vector2>();
            var joint = new List<Vector2>();
            var ends = new int[w];
            var starts = new int[w];
            for (int x = a.Left; x <= a.Right; x++)
            {
                int start = -1, end = -1, count = 0, last = 0;
                for (int y = a.First[x]; y <= a.Last[x] + gap + 1; y++)
                {
                    int i = y * w + x;
                    if (y <= a.Last[x] && tile[i] + (x > 0 ? tile[i - 1] : 0) + (x + 1 < w ? tile[i + 1] : 0) >= 2)
                    {
                        if (start < 0) start = y;
                        end = y;
                    }
                    else if (start >= 0 && y - end > gap)
                    {
                        if (end + 1 - start > span * .05f)
                        {
                            if (count == 0 && start > a.First[x] + gap) break;
                            last = end + 1;
                            if (count++ == 0) ends[x] = last;
                            else { starts[x] = start; break; }
                        }
                        start = -1;
                    }
                }
                if (count == 0) continue;
                if (x < l || x > r) { wings.Add(new Vector2(x, ends[x])); continue; }
                main.Add(new Vector2(x, last));
                if (starts[x] - ends[x] <= span * .055f) continue;
                upper.Add(new Vector2(x, ends[x]));
                joint.Add(new Vector2(x, starts[x]));
            }

            float mid = (l + r) * .5f;
            if (!Fit(main, a.Width, span, mid, out var hall) || !Fit(wings, a.Width, span, mid, out var wing)
                || !Fit(upper, a.Width, span, mid, out var tower) || !Fit(joint, a.Width, span, mid, out var join)
                || tower.peak + gap >= join.peak || join.peak + gap >= hall.peak) return false;
            int wallL = r, wallR = l, valid = 0;
            foreach (var p in upper)
            {
                int x = (int)p.x;
                if (Mathf.Abs(tower.At(x) - p.y) >= gap * 2 || Mathf.Abs(join.At(x) - starts[x]) >= gap * 2) continue;
                wallL = Math.Min(wallL, x); wallR = Math.Max(wallR, x); valid++;
            }
            if (valid < a.Width * .08f || wallL >= mid || wallR <= mid) return false;
            int Extend(int start, int step)
            {
                int end = start;
                for (int x = start + step; x >= l && x <= r && Math.Abs(x - end) <= gap; x += step)
                    if (starts[x] > 0 && Mathf.Abs(ends[x] - tower.At(x)) < gap * 2) end = x;
                return Mathf.Clamp(end + step * Mathf.RoundToInt(gap * .5f), l, r);
            }

            int left = Extend(wallL, -1), right = Extend(wallR, 1);
            var high = new RoofBand { peak = 1, setback = (hall.peak + gap - join.peak) / a.H };
            foreach (float x in new[] { left, mid, right })
                Knot(high, a, x, a.First[Mathf.RoundToInt(x)], tower.At(x) + gap);
            output.Add(high);

            var body = new RoofBand();
            void Edge(int x, float y) => Knot(body, a, x, y, hall.At(x) + gap);
            Edge(l, a.First[l]);
            Edge(left - 1, a.First[left - 1]);
            Edge(left, tower.At(left) + gap);
            Edge(wallL - 1, tower.At(wallL - 1) + gap);
            Edge(wallL, join.At(wallL));
            body.peak = body.knots.Count;
            Knot(body, a, mid, join.peak, hall.peak + gap);
            Edge(wallR, join.At(wallR));
            Edge(wallR + 1, tower.At(wallR + 1) + gap);
            Edge(right, tower.At(right) + gap);
            Edge(right + 1, a.First[right + 1]);
            Edge(r, a.First[r]);
            output.Add(body);
            foreach (var pair in new[] { (a.Left, l - 1), (r + 1, a.Right) })
            {
                var side = new RoofBand { peak = -1 };
                foreach (int x in new[] { pair.Item1, pair.Item2 })
                    Knot(side, a, x, a.First[x], wing.At(x));
                output.Add(side);
            }
            return true;
        }
    }
}

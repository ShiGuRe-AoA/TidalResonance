using System;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace TidalResonance.Editor
{
    // Pixel-space solver shared by whole Tilemaps and Sprites. The input is an
    // upright silhouette, with y increasing towards the viewer. All auxiliary
    // tracks and measurements are discarded after the volume has been built.
    internal sealed partial class RoofTrace
    {
        private readonly RoofSilhouette image;
        private readonly int width, span, top, bottom, unit;
        private readonly List<Face> faces = new List<Face>();
        private readonly List<Seam> seams = new List<Seam>();
        private readonly List<Patch>[] columns;
        private readonly int[] bases;
        internal readonly int[] Contacts;
        internal int Root => bottom;
        internal readonly byte[] Edges; // 1 = eave, 2 = ridge, 3 = valley
        internal bool[] Transverse { get; private set; }

        private struct Strip
        {
            internal int x, start, end;
        }

        private const int SeamContrast = 17;

        private struct Seam
        {
            internal int left, right, row;
            internal double strength;
        }

        private sealed class Gable
        {
            internal int left, right, x;
            internal double apex, lip, edge;
            internal Face behind, mate;
            internal bool dormer;
        }

        private sealed class Face
        {
            internal CrossRoof crossing;
            internal int left, right;
            internal double slope, intercept, front;
            internal bool weak;
            internal List<Strip> track;
            internal Gable pair;
            internal readonly List<double> anchors = new List<double>();
            internal double At(int x) => slope * x + intercept;
        }

        // A side ridge can stop on a slope before reaching the main ridge.
        // Direction is +1 entering from the left, -1 from the right, 0 for a cross.
        private sealed class CrossRoof
        {
            internal Gable gable;
            internal int direction;
            internal double rearRun, frontRun;
            internal double x, y, rear, front, eaveZ, drop;
            internal double Peak => eaveZ + drop;
            internal double RearSlope => SideSlope * rearRun / (y - rear);
            internal double FrontSlope => drop / (front - y);
            internal double SideSlope => drop / frontRun;
            internal double Distance(int col) => direction == 0 ? Math.Abs(col - x) : (x - col) * direction;
            internal double RearLine(double d) => y + (rear - y) * d / rearRun;
            internal double FrontLine(double d) => y + (front - y) * d / frontRun;
        }

        private sealed class Patch
        {
            internal Face face;
            internal int start, end, crest, cross, stop;
            internal bool hidden, trim;
        }

        private static int Round(double v) => (int)Math.Floor(v + .5);

        private static T Median<T>(List<T> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }

        internal RoofTrace(RoofSilhouette a)
        {
            image = a;
            width = a.Width;
            var counts = new int[a.H];
            int widest = 0;
            for (int i = 0; i < a.Pixels.Length; i++)
                if (a.Has(i)) widest = Max(widest, ++counts[i / a.W]);
            top = a.Top;
            bottom = a.Root;
            while (top < bottom && counts[top] < widest * .045) top++;
            while (bottom > top && counts[bottom] < widest * .045) bottom--;
            span = Max(1, bottom - top);
            unit = Max(1, Round(Min(width, span) / 110.0));
            columns = new List<Patch>[a.W];
            for (int x = a.Left; x <= a.Right; x++) columns[x] = new List<Patch>();
            bases = new int[a.W];
            Contacts = new int[a.W];
            Array.Fill(Contacts, -1);
            Edges = new byte[a.Pixels.Length];
        }

        internal int[] SurfaceIds => owner;

        internal void Build(SpriteVolume.Sample[] data, float thickness, float pitch, bool partition = false)
        {
            if (!partition && DemoFlatRoof.TryBuild(image, bottom, data, Contacts, Edges, thickness)) return;
            var tracks = TraceBands();
            foreach (var track in tracks)
            {
                if (track.Count < Math.Max(unit * 3, width * .037)) continue;
                var parts = new List<Face>();
                Split(track, parts, 0, track.Count, 0);
                JoinGables(parts);
                foreach (var face in parts)
                {
                    if (partition) face.track = track;
                    AddPatches(face, track);
                }
                faces.AddRange(parts);
            }
            int datum = Supports();
            FindSeams();
            ResolveOverlaps();
            double slope = EstimateSlope();
            double rise = slope / (1 + slope);
            SolveDepth(datum, rise);
            FindValleys(pitch - .3f);
            if (partition)
            {
                Partition(data, thickness, pitch - .3f);
                return;
            }
            FindSideValleys(pitch - .3f);
            Render(data, thickness, pitch - .3f, rise);
        }

        // Learn which colours occur near the skyline more often than on the
        // facade. Average only covered texels, so gaps in trim don't dilute
        // the support for a roof or introduce normals in transparent space.
        private List<List<Strip>> TraceBands()
        {
            var a = image;
            const int bins = 1 << 15;
            var count = new int[bins];
            var weight = new float[bins];
            var lower = new float[bins];
            int area = 0;
            int Bin(Color32 c) => (c.r >> 3) * 1024 + (c.g >> 3) * 32 + (c.b >> 3);
            for (int x = a.Left; x <= a.Right; x++)
            for (int y = a.First[x]; y <= a.Last[x]; y++)
            {
                int i = y * a.W + x;
                if (!a.Has(i)) continue;
                int k = Bin(a.Pixels[i]);
                double t = (double)(y - top) / span, r = (double)(y - a.First[x]) / span;
                count[k]++;
                area++;
                weight[k] = (float)(weight[k] + Math.Clamp(1 - r * 4, 0, 1) * Math.Clamp(1.45 - t * 1.7, 0, 1));
                lower[k] = (float)(lower[k] + Math.Clamp((t - .49) * 3.8, 0, 1));
            }
            for (int k = 0; k < bins; k++)
                if (count[k] > 0)
                    weight[k] = (float)(weight[k] / (weight[k] + 1.8 * lower[k] + count[k] * .06 + Math.Max(1, area * .00009)));

            int stride = a.W + 1;
            var sum = new float[stride * (a.H + 1)];
            var coverage = new int[sum.Length];
            for (int y = 0; y < a.H; y++)
            {
                double value = 0;
                int n = 0;
                for (int x = 0; x < a.W; x++)
                {
                    int i = y * a.W + x, j = (y + 1) * stride + x + 1;
                    if (a.Has(i)) { value += weight[Bin(a.Pixels[i])]; n++; }
                    sum[j] = (float)(sum[j - stride] + value);
                    coverage[j] = coverage[j - stride] + n;
                }
            }
            double Material(int x, int y)
            {
                int l = Max(0, x - unit), r = Min(a.W, x + unit + 1);
                int t = Max(0, y - unit) * stride, d = Min(a.H, y + unit + 1) * stride;
                double value = (double)sum[d+r] - sum[d+l] - sum[t+r] + sum[t+l];
                int n = coverage[d+r] - coverage[d+l] - coverage[t+r] + coverage[t+l];
                return value / Max(1, n);
            }
            var seeds = new List<double>();
            for (int x = a.Left; x <= a.Right; x += unit)
            for (int y = a.First[x]; y <= a.Last[x] && y <= a.First[x] + span * .32; y += unit)
                if (a.Has(y * a.W + x)) seeds.Add(Material(x, y));
            double threshold = seeds.Count == 0 ? .13 : Math.Clamp(Median(seeds) * .5, .13, .34);

            var tracks = new List<List<Strip>>();
            var strips = new List<Strip>();
            for (int x = a.Left; x <= a.Right; x++)
            {
                strips.Clear();
                int start = -1, end = -1, hits = 0;
                for (int y = a.First[x]; y <= a.Last[x] + unit * 2 + 1; y++)
                {
                    double limit = y - a.First[x] < span * .34 ? Math.Min(threshold, .21) : threshold;
                    if (y <= a.Last[x] && a.Has(y * a.W + x) && Material(x, y) > limit)
                    {
                        if (start < 0) start = y;
                        end = y;
                        hits++;
                    }
                    else if (start >= 0 && y - end > unit * 2)
                    {
                        if (end - start >= Math.Max(3 * unit, span * .035) && hits > .64 * (end - start))
                            strips.Add(new Strip { x = x, start = start - a.First[x] < 3 * unit ? a.First[x] : start, end = end + 1 });
                        start = -1;
                        hits = 0;
                    }
                }
                // Follow the eave across gaps left by chimneys and ornaments.
                for (int i = strips.Count - 1; i >= 0; i--)
                {
                    var s = strips[i];
                    List<Strip> match = null;
                    double best = double.PositiveInfinity;
                    for (int j = tracks.Count - 1; j >= 0; j--)
                    {
                        var track = tracks[j];
                        var prev = track[track.Count - 1];
                        int dx = x - prev.x;
                        if (dx < 1 || dx > unit * 4 + 1) continue;
                        double cost = Abs(s.end - prev.end) + dx * .72;
                        if (cost >= unit * 5.6 + dx * 1.55 || cost >= best) continue;
                        best = cost;
                        match = track;
                    }
                    if (match == null) tracks.Add(match = new List<Strip>());
                    match.Add(s);
                }
            }
            return tracks;
        }

        // Running moments let us evaluate a candidate split in constant time.
        private struct Fit
        {
            private double sx, sy, xx, xy, yy;
            private int count;
            internal void Add(Strip p, int sign = 1)
            {
                double x = p.x, y = p.end;
                count += sign;
                sx += sign * x; sy += sign * y;
                xx += sign * x * x; xy += sign * x * y; yy += sign * y * y;
            }
            internal double Error(out double m, out double b)
            {
                m = (count * xy - sx * sy) / Math.Max(1, count * xx - sx * sx);
                b = (sy - m * sx) / count;
                return Math.Max(0, yy - m * xy - b * sy);
            }
        }

        private void Split(List<Strip> track, List<Face> parts, int start, int end, int level)
        {
            int n = end - start, min = Max(5, Max(4 * unit, Round(width * .037)));
            Fit fit = default;
            for (int j = start; j < end; j++) fit.Add(track[j]);
            double error = fit.Error(out double m, out double b), best = error;
            int cut = 0;
            if (n >= 2 * min && level < 6 && error > n * unit * unit * 1.5)
            {
                Fit left = default, right = fit;
                for (int k = start + 1; k <= end - min; k++)
                {
                    left.Add(track[k-1]);
                    right.Add(track[k-1], -1);
                    if (k < start + min || (k - start - min) % Max(1, unit / 2) != 0) continue;
                    double cost = left.Error(out _, out _) + right.Error(out _, out _);
                    if (cost < best) { best = cost; cut = k; }
                }
            }
            if (cut > 0 && best < error * .64 && error - best > min * unit * unit * 4)
            {
                Split(track, parts, start, cut, level + 1);
                Split(track, parts, cut, end, level + 1);
                return;
            }
            int l = track[start].x, r = track[end-1].x;
            if (Math.Abs(m) > 2.2 || r - l < unit * 3) return;
            Fit inliers = default;
            int good = 0;
            for (int j = start; j < end; j++)
            {
                var p = track[j];
                if (Math.Abs(p.end - m * p.x - b) >= unit * 3.25) continue;
                inliers.Add(p);
                good++;
            }
            if (good > n * .63) inliers.Error(out m, out _);
            if (Math.Abs(m) < .135) m = 0;
            var offsets = new List<double>(n);
            for (int j = start; j < end; j++) offsets.Add(track[j].end - m * track[j].x);
            parts.Add(new Face { left = l, right = r, slope = m, intercept = Median(offsets), weak = good < n * .72 });
        }

        private void JoinGables(List<Face> parts)
        {
            for (int j = 0; j < parts.Count - 1; j++)
            {
                var p = parts[j];
                if (p.slope >= -.18) continue;
                int g = j + 1;
                while (g < parts.Count && parts[g].left - p.right < width * .09 &&
                       (parts[g].slope < .18 || (g + 1 < parts.Count &&
                       parts[g].right - parts[g].left < Math.Min(p.right - p.left, width * .05)))) g++;
                if (g >= parts.Count) continue;
                var q = parts[g];
                if (q.slope <= .18 || q.left - p.right >= width * .1) continue;
                int x = Round((p.intercept - q.intercept) / (q.slope - p.slope));
                if (x <= p.left + unit || x >= q.right - unit ||
                    Math.Abs(x - (q.left + p.right) * .5) >= Math.Max(unit * 5, (q.right - p.left) * .18)) continue;
                p.pair = q.pair = new Gable { left = p.left, right = q.right, x = x,
                    apex = p.At(x), lip = (p.At(p.left) + q.At(q.right)) * .5 };
                p.right = x;
                q.left = x + 1;
                parts.RemoveRange(j + 1, g - j - 1);
                j++;
            }
        }

        private void AddPatches(Face f, List<Strip> track)
        {
            var rows = new List<int>();
            int previous = track[0].start, first = 0;
            for (int x = f.left; x <= f.right; x++)
            {
                while (first < track.Count && track[first].x < x - unit * 2) first++;
                rows.Clear();
                for (int j = first; j < track.Count && track[j].x <= x + unit * 2; j++) rows.Add(track[j].start);
                if (rows.Count > 0) previous = Median(rows);
                int end = Max(image.First[x], Min(image.Last[x] + 1, Round(f.At(x))));
                columns[x].Add(new Patch { face = f, start = previous, end = end });
            }
        }

        private int Supports()
        {
            var a = image;
            var supports = new List<int>();
            for (int x = a.Left; x <= a.Right; x++)
            {
                int y = a.Last[x];
                if (y < bottom - span * .205 || y > bottom) continue;
                int count = 0;
                for (int i = Max(a.Left, x - unit * 3); i <= Min(a.Right, x + unit * 3); i++)
                    if (Abs(a.Last[i] - y) < unit * 2) count++;
                if (count < unit * 2) continue;
                Contacts[x] = y;
                supports.Add(x);
            }
            // A short elevated span between two deeper piers is an arch.
            for (int j = 1; j < supports.Count - 1; j++)
            {
                int start = j, y = a.Last[supports[j]];
                while (j + 1 < supports.Count && supports[j + 1] == supports[j] + 1 &&
                       Abs(a.Last[supports[j + 1]] - y) <= 3 * unit) j++;
                if (j + 1 >= supports.Count) break;
                int l = Contacts[supports[start-1]], r = Contacts[supports[j+1]];
                if (Min(l, r) > y + unit * 6 && Abs(l - r) <= unit * 5)
                    for (int i = start; i <= j; i++) Contacts[supports[i]] = -1;
            }
            supports.RemoveAll(x => Contacts[x] < 0);
            int datum = supports.Count > 0 ? Median(supports.ConvertAll(x => Contacts[x])) : bottom;
            var values = new List<int>();
            int k = 0;
            for (int x = a.Left; x <= a.Right; x++)
            {
                while (k + 1 < supports.Count && Abs(supports[k+1] - x) < Abs(supports[k] - x)) k++;
                values.Clear();
                if (supports.Count > 0)
                {
                    int q = supports[k];
                    for (int i = Max(a.Left, q - unit * 5); i <= Min(a.Right, q + unit * 5); i++)
                        if (Contacts[i] >= 0) values.Add(Contacts[i]);
                }
                bases[x] = values.Count == 0 ? datum : Median(values);
            }
            return datum;
        }

        // Strong horizontal colour transitions are candidates for the far
        // ridge and for occlusion boundaries between successive roof tiers.
        private void FindSeams()
        {
            var a = image;
            for (int y = top + unit; y < bottom; y++)
            {
                int length = 0, l = a.W, r = -1;
                double strength = 0;
                for (int x = a.Left; x <= a.Right; x++)
                {
                    int i = y * a.W + x;
                    if (!a.Has(i) || !a.Has(i - a.W)) continue;
                    var p = a.Pixels[i];
                    var q = a.Pixels[i - a.W];
                    double contrast = (Abs(p.r - q.r) + Abs(p.g - q.g) + Abs(p.b - q.b)) / 3.0;
                    if (contrast < SeamContrast) continue;
                    length++;
                    l = Min(l, x);
                    r = x;
                    strength += Math.Min(80, contrast);
                }
                if (length > width * .32)
                    seams.Add(new Seam { left = l, right = r, row = y, strength = strength / width });
            }
            seams.Sort((a, b) => a.strength == b.strength ? a.row.CompareTo(b.row) : b.strength.CompareTo(a.strength));
        }

        private void FindBackground(Gable g)
        {
            var first = image.First;
            if (Min(first[g.left], first[g.right]) - first[g.x] > span * .09) return;
            foreach (var l in faces)
            {
                if (l.slope != 0 || l.left >= g.left || l.right < g.left - unit * 6) continue;
                foreach (var r in faces)
                {
                    if (r.slope != 0 || r.right <= g.right || r.left > g.right + unit * 6) continue;
                    if (Math.Abs(l.intercept - r.intercept) >= 4 * unit ||
                        l.intercept >= g.lip + span * .22 || l.intercept <= g.apex - span * .2) continue;
                    g.behind = l;
                    g.mate = r;
                    g.edge = (l.intercept + r.intercept) * .5;
                }
            }
            if (g.right - g.left >= width * .2) return;
            double best = double.PositiveInfinity;
            foreach (var f in faces)
            {
                if (f.slope != 0 || f.left > g.right + unit * 5 || f.right < g.left - unit * 5 ||
                    f.intercept < g.lip - unit || f.intercept >= g.lip + span * .2) continue;
                double distance = Math.Abs(f.intercept - g.lip);
                if (distance >= best) continue;
                best = distance;
                g.behind = g.mate = f;
                g.edge = f.intercept;
                g.dormer = true;
            }
        }

        private void ResolveOverlaps()
        {
            var a = image;
            foreach (var f in faces)
                if (f.pair != null && f.left == f.pair.left) FindBackground(f.pair);

            for (int x = a.Left; x <= a.Right; x++)
            {
                var patches = columns[x];
                int first = a.First[x];
                for (int i = patches.Count - 1; i >= 0; i--)
                {
                    var q = patches[i];
                    var g = q.face.pair;
                    if (g?.behind != null && q.end > first)
                    {
                        double t = (double)Abs(x - g.x) / Max(1, x < g.x ? g.x - g.left : g.right - g.x);
                        double join = Math.Max(first, 2 * g.apex - g.lip);
                        foreach (var s in seams)
                        {
                            if (s.left > g.x || s.right < g.x || s.row >= g.apex - unit || s.row >= top + span * .16) continue;
                            join = s.row;
                            break;
                        }
                        if (g.lip < g.edge || g.dormer) join = Math.Max(join, 2 * g.apex - g.lip);
                        int cut = Round(join + (Math.Min(g.edge, g.lip - unit) - join) * t);
                        if (cut > first + unit && cut < q.end - unit)
                        {
                            patches.Insert(i, new Patch { face = g.behind, start = first, end = Round(g.edge), hidden = true });
                            q.start = cut;
                        }
                    }
                    if (q.start >= q.end) patches.Remove(q);
                }
            }

            // Bridge narrow edge trim only between similar skylines.
            for (int x = a.Left; x <= a.Right; x++)
            {
                int first = a.First[x];
                if (first == a.H || columns[x].Exists(p => p.start <= first + unit * 3)) continue;
                for (int d = 1; d <= unit * 5; d++)
                    if (Extend(x, x - d) || Extend(x, x + d)) break;
            }
            for (int x = a.Left; x <= a.Right; x++)
            {
                var patches = columns[x];
                var small = patches.Find(p => !p.hidden && p.face.pair?.dormer == true);
                if (small != null)
                {
                    var g = small.face.pair;
                    int start = Max(a.First[x], Round(g.apex - (g.lip - g.apex) * 1.25));
                    small.start = Round(start + (small.end - g.apex) * .75);
                    small.stop = Round(Math.Min(g.edge, g.lip + (g.edge - g.lip) * .78));
                    patches.RemoveAll(q => q == small || Math.Abs(q.end - g.edge) <= unit * 3);
                    patches.Insert(0, small);
                    patches.Insert(0, new Patch { face = g.behind, start = a.First[x], end = Round(g.edge), hidden = true });
                }
                patches.Sort((p, q) => p.hidden == q.hidden ? p.end.CompareTo(q.end) : p.hidden ? -1 : 1);
            }
        }

        private bool Extend(int x, int neighbor)
        {
            int start = image.First[x];
            if (neighbor < image.Left || neighbor > image.Right || Abs(image.First[neighbor] - start) > unit * 4) return false;
            foreach (var q in columns[neighbor])
            {
                if (q.trim || q.start >= start + unit * 3 || q.end <= start + unit * 4) continue;
                foreach (var p in columns[x])
                    if (p.face == q.face) { p.start = start; return true; }
                columns[x].Add(new Patch { face = q.face, start = start, end = q.end, hidden = q.hidden, trim = true });
                return true;
            }
            return false;
        }

        private double EstimateSlope()
        {
            var slopes = new List<double>();
            foreach (var f in faces)
                if (f.pair != null && f.right - f.left > width * .08) slopes.Add(Math.Abs(f.slope));
            return slopes.Count == 0 ? .75 : Math.Clamp(Median(slopes), .32, 1.35);
        }

        private void SolveDepth(int datum, double rise)
        {
            // A lower roof pushes the wall above it back by its visible run.
            for (int x = image.Left; x <= image.Right; x++)
            {
                var patches = columns[x];
                double d = bases[x];
                for (int j = patches.Count - 1; j >= 0; j--)
                {
                    var p = patches[j];
                    if (p.hidden) continue;
                    if (j + 1 < patches.Count)
                    {
                        var q = patches[j+1];
                        if (!q.hidden && p.end < q.start + unit)
                            d -= (q.end - q.start) * (q.face.slope == 0 ? 1 - rise : 1);
                    }
                    p.face.anchors.Add(d);
                }
            }
            var values = new List<double>();
            foreach (var f in faces)
            {
                var g = f.pair;
                values.Clear();
                if (g != null && g.right - g.left > width * .14)
                {
                    foreach (var other in faces)
                        if (other.pair == g) values.AddRange(other.anchors);
                }
                else values.AddRange(f.anchors);
                f.front = values.Count > 0 ? Median(values) : datum;
                if (f.slope != 0) continue;
                // Keep interrupted horizontal eaves on the same wall plane.
                values.Clear();
                foreach (var other in faces)
                {
                    if (other.slope != 0 || Math.Abs(other.intercept - f.intercept) >= 2 * unit) continue;
                    for (int x = other.left; x <= other.right; x++)
                        if (Contacts[x] >= 0 && Contacts[x] > bottom - span * .18) values.Add(Contacts[x]);
                }
                if (values.Count > 0) f.front = Median(values);
            }
            foreach (var f in faces)
            {
                var g = f.pair;
                if (g?.behind == null || f.left != g.left || g.dormer) continue;
                if (g.apex >= g.edge || g.edge >= g.lip || g.right - g.left <= width * .18 ||
                    Math.Abs(g.behind.front - g.mate.front) >= span * .12) continue;
                foreach (var other in faces)
                    if (other.slope == 0 && Math.Abs(other.intercept - g.edge) < unit * 2)
                        other.front = f.front - (g.lip - g.edge);
            }
            foreach (var f in faces)
            {
                var g = f.pair;
                if (g?.dormer == true) f.front = g.behind.front - Math.Max(0, g.edge - g.lip) * (1 - rise);
            }
        }

        // A dormer or T junction has no central silhouette behind both wings.
        // Use the strongest band spanning the gable, then centre it in the
        // painted trim. Never derive the projected rear slope from the front.
        private void FindValleys(float pitchDelta)
        {
            var rows = new List<int>();
            int Skyline(int l, int r)
            {
                rows.Clear();
                for (int x = l; x <= r; x++) rows.Add(image.First[x]);
                return Median(rows);
            }

            foreach (var f in faces)
            {
                var g = f.pair;
                if (g == null || g.dormer || f.left != g.left || g.right - g.left < width * .22) continue;
                double cx = (g.left + g.right) * .5;
                if (Math.Abs(cx - g.x) > (g.right - g.left) * .06) continue;
                double drop = g.lip - g.apex, eaveZ = f.front - g.lip;
                if (drop <= unit || eaveZ < 0) continue;
                int skyline = Skyline(g.left, g.right);
                bool Wing(Face t) => t.slope == 0 && t.crossing == null && t.right - t.left >= width * .07 &&
                                     t.intercept < g.apex - 2 * unit;
                Face left = null, right = null;
                CrossRoof best = null;
                double strength = 0;
                foreach (var l in faces)
                {
                    if (!Wing(l) || Abs(l.right - g.left) >= unit * 5) continue;
                    int backL = Skyline(l.left, l.right);
                    foreach (var r in faces)
                    {
                        if (!Wing(r) || r == l || Abs(r.left - g.right) >= unit * 5 ||
                            Math.Abs(l.intercept - r.intercept) > unit * 3) continue;
                        int backR = Skyline(r.left, r.right);
                        double rear = (backL + backR) * .5, front = (l.intercept + r.intercept) * .5;
                        if (Abs(backL - backR) > unit * 3 || front - rear < 7 * unit ||
                            rear - skyline < Math.Max(unit * 4, span * .055) || image.First[Round(cx)] > rear - 4 * unit ||
                            Math.Abs(eaveZ + front - (l.front + r.front) * .5) > span * .12) continue;

                        int center = -1, lo = 0, hi = 0;
                        double score = 0;
                        foreach (var s in seams)
                        {
                            if (s.strength < 18) break;
                            if (s.left > g.left || s.right < g.right || s.row <= rear + unit ||
                                s.row >= rear + (front - rear) * .46) continue;
                            if (center < 0) { center = lo = hi = s.row; score = s.strength; }
                            if (Abs(center - s.row) > unit * 3) continue;
                            lo = Min(lo, s.row);
                            hi = Max(hi, s.row);
                        }
                        double cy = (lo + hi) * .5;
                        if (score <= strength || cy - rear < 1.5 * unit || drop >= (front - cy) * .94) continue;
                        strength = score;
                        left = l;
                        right = r;
                        best = new CrossRoof
                        {
                            gable = g, x = cx, y = cy, rear = rear, front = front, eaveZ = eaveZ,
                            rearRun = cx - g.left, frontRun = cx - g.left,
                            // Vary all four slopes together. Keep the eaves fixed
                            // and the front pitch below the depth reversal limit.
                            drop = Math.Min(drop * (1 + pitchDelta), (front - cy) * .94)
                        };
                    }
                }
                if (best == null) continue;
                left.crossing = right.crossing = best;
                foreach (var side in faces)
                    if (side.pair == g) side.crossing = best;
                Transverse ??= new bool[image.Pixels.Length];
            }
        }

        // Trace a pair of horizontal trim edges locally. A chimney can interrupt
        // the outer run, but both edges must continue INTO the slope and end
        // together, well before the main ridge. Ignore isolated tile seams.
        private bool SideTip(int left, int right, double eave, int dir, int rear, int ridge,
            out int tip, out double row, bool firstMatch = false)
        {
            tip = -1;
            row = 0;
            int edge = dir > 0 ? right : left;
            int run = Abs(ridge - edge);
            var bands = new List<(int y, int end, int weight)>();
            int best = 0;
            for (int y = rear + unit; y < image.H && y < rear + (eave - rear) * (firstMatch ? .42 : .4); y++)
            {
                int support = 0, end = 0, inside = 0;
                for (int d = left - right; d < run; d++)
                {
                    if (d - end > 2 * unit) break;
                    int i = y * image.W + edge + d * dir;
                    if (!image.Has(i) || !image.Has(i - image.W)) continue;
                    Color32 p = image.Pixels[i], q = image.Pixels[i - image.W];
                    if (Abs(p.r - q.r) + Abs(p.g - q.g) + Abs(p.b - q.b) < 3 * SeamContrast) continue;
                    if (d <= 0) support++;
                    else { end = d; inside++; }
                }
                if (support < (right - left) * (firstMatch ? .42 : .45) || end < run * (firstMatch ? .2 : .22) ||
                    end > run - 4 * unit || inside < end * (firstMatch ? .65 : .7)) continue;
                int weight = support + inside;
                foreach (var prev in bands)
                {
                    if (y - prev.y < unit || y - prev.y > (firstMatch ? unit * 5 - 1 : unit * 4) || Abs(prev.end - end) > unit) continue;
                    if (prev.weight + weight <= best) continue;
                    best = prev.weight + weight;
                    tip = edge + dir * Round((prev.end + end) * .5);
                    row = (prev.y + y) * .5;
                    if (firstMatch) return true;
                }
                bands.Add((y, end, weight));
            }
            return best > 0;
        }

        private void FindSideValleys(float pitchDelta)
        {
            var chain = new List<Face>();
            var rows = new List<int>();
            foreach (var wing in faces)
            {
                if (wing.crossing != null || wing.slope != 0 || wing.right - wing.left < width * .12) continue;
                rows.Clear();
                for (int col = wing.left; col <= wing.right; col++) rows.Add(image.First[col]);
                int rear = Median(rows);
                if (wing.intercept - rear < 8 * unit) continue;
                for (int dir = 1; dir >= -1; dir -= 2)
                {
                    // The same gable can be split at a change of pitch. Walk
                    // adjacent eave segments rather than requiring a direct pair.
                    int edge = dir > 0 ? wing.right : wing.left, last = edge;
                    chain.Clear();
                    while (true)
                    {
                        Face next = null;
                        foreach (var f in faces)
                        {
                            if (f.crossing != null || f.slope * dir >= -.18) continue;
                            int start = dir > 0 ? f.left : f.right;
                            if ((start - last) * dir <= 0 || Abs(start - last) > 3 * unit) continue;
                            double expected = chain.Count == 0 ? wing.intercept : chain[chain.Count - 1].At(last);
                            if (Math.Abs(f.At(start) - expected) > 5 * unit) continue;
                            next = f;
                            break;
                        }
                        if (next == null) break;
                        chain.Add(next);
                        last = dir > 0 ? next.right : next.left;
                        if (next.pair != null) break;
                    }
                    if (chain.Count == 0) continue;
                    var main = chain[chain.Count - 1];
                    var g = main.pair;
                    if (g == null || g.dormer || g.behind != null || (g.x - edge) * dir < width * .1 ||
                        image.First[g.x] >= rear - span * .08) continue;
                    if (!SideTip(wing.left, wing.right, wing.intercept, dir, rear, g.x, out int tip, out double cy)) continue;
                    int shoulder = edge;
                    while (Abs(edge - shoulder) < wing.right - wing.left && image.First[shoulder] < rear - unit)
                        shoulder -= dir;
                    double baseZ = chain[0].front - chain[0].At(edge + dir);
                    double peak = main.front - g.apex + pitchDelta * (g.lip - g.apex);
                    double slope = (peak - baseZ) / Abs(g.x - edge);
                    double drop = slope * Abs(tip - edge);
                    if (baseZ < slope * Abs(edge - shoulder) || drop <= unit ||
                        drop >= (wing.intercept - cy) * .94) continue;
                    wing.crossing = new CrossRoof
                    {
                        gable = g, direction = dir, x = tip, y = cy, rear = rear, front = wing.intercept,
                        frontRun = Abs(tip - edge), rearRun = Abs(tip - shoulder), eaveZ = baseZ, drop = drop
                    };
                    foreach (var face in chain) face.crossing = wing.crossing;
                    Transverse ??= new bool[image.Pixels.Length];
                    break;
                }
            }
        }

        private void MarkEdges(int x, Patch p)
        {
            var a = image;
            var f = p.face;
            var g = f.pair;
            if (f.crossing != null)
            {
                var c = f.crossing;
                if (!p.hidden) Mark(p.end - 1, 1);
                double d = c.Distance(x);
                if (x == (c.direction == 0 ? Round(c.x) : c.gable.x))
                    for (int row = p.start; row < p.end; row++) Mark(row, 2);
                if (d < 0) return;
                Mark(Round(c.y), 2);
                if (d <= c.rearRun) Mark(Round(c.RearLine(d)), 3);
                if (d <= c.frontRun) Mark(Round(c.FrontLine(d)), 3);
                return;
            }
            foreach (var s in seams)
            {
                if (s.row <= p.start + unit || s.row >= p.end - 5 * unit || s.row >= top + span * .45 ||
                    s.left > x || s.right < x || s.strength <= 10) continue;
                if (f.slope == 0 && p.start - a.First[x] <= 2 * unit && s.row - p.start < (p.end - p.start) * .43)
                    p.crest = s.row;
                if (g != null && s.left <= g.left + unit * 3 && s.right >= g.right - unit * 3 &&
                    s.row > p.start + span * .08 && s.strength > 20 && s.row < g.apex - 4 * unit)
                    p.cross = s.row;
                break;
            }
            void Mark(int y, byte kind)
            {
                if ((uint)y >= a.H) return;
                int i = y * a.W + x;
                if (a.Has(i)) Edges[i] = kind;
            }
            if (!p.hidden)
            {
                Mark(p.end - 1, 1);
                if (g != null && x == g.x)
                    for (int y = p.start; y < p.end; y++) Mark(y, 2);
            }
            if (p.crest > 0) Mark(p.crest, 2);
            if (p.cross > 0) Mark(p.cross, 2);
        }

        private void Render(SpriteVolume.Sample[] data, float thickness, float pitchDelta, double rise)
        {
            var a = image;
            // Only strong measurements may donate an edge sample. Retain
            // estimated normals on weak roof faces without propagating them.
            const byte trusted = 0, weak = 1, missing = 2;
            var quality = new byte[data.Length];
            double k = Math.Clamp(rise + pitchDelta, .05, .95);
            for (int x = a.Left; x <= a.Right; x++)
            {
                var patches = columns[x];
                foreach (var p in patches) MarkEdges(x, p);
                Patch previous = null;
                for (int y = a.First[x]; y <= a.Last[x]; y++)
                {
                    int i = y * a.W + x;
                    if (!a.Has(i)) { previous = null; continue; }
                    Patch q = null;
                    for (int j = patches.Count - 1; j >= 0; j--)
                    {
                        var p = patches[j];
                        if (y < p.start || (p.stop > 0 && y >= p.stop)) continue;
                        q = p;
                        break;
                    }
                    double d = q?.face.front ?? bases[x], z = d - y;
                    if (q == null && patches.Count > 0 && patches[0].start - y < unit * 5) q = patches[0];
                    Vector3 n = Vector3.down;
                    var crossRoof = q?.face.crossing;
                    bool wing = crossRoof != null && q.face.slope == 0;
                    if (q != null && y < q.end)
                    {
                        var f = q.face;
                        if (q.trim || f.weak) quality[i] = weak;
                        if (crossRoof != null)
                        {
                            var c = crossRoof;
                            double distance = c.Distance(x);
                            wing = distance >= 0 && (distance > c.rearRun || y >= c.RearLine(distance)) &&
                                (distance > c.frontRun || y <= c.FrontLine(distance));
                            // For h(x,row) and depth = row + h, the world normal
                            // is proportional to (-hx, hrow, 1 + hrow).
                            if (wing && c.direction != 0 && y < c.rear)
                            {
                                // A chimney can rise above the rear outline.
                                // Keep it upright instead of extending the steep
                                // rear pitch down through the ground.
                                z = c.Peak - c.SideSlope * c.rearRun + c.rear - y;
                            }
                            else if (wing)
                            {
                                double gy = y < c.y ? c.RearSlope : -c.FrontSlope;
                                z = c.Peak + gy * (y - c.y);
                                n = new Vector3(0, (float)gy, (float)(1 + gy));
                            }
                            else
                            {
                                z = c.Peak - c.SideSlope * distance;
                                double ridgeX = c.direction == 0 ? c.x : c.gable.x;
                                n = new Vector3((float)(x < ridgeX ? -c.SideSlope : c.SideSlope), 0, 1);
                            }
                        }
                        else if (f.slope == 0)
                        {
                            int crest = q.crest == 0 ? y : q.crest;
                            double dy = y < crest ? -k : k;
                            z = f.front - q.end + k * (q.end - crest - Abs(y - crest));
                            n = new Vector3(0, (float)-dy, (float)(1 - dy));
                        }
                        else
                        {
                            // Change the gable pitch around its lip, never the contact.
                            double gain = f.pair == null ? 1 : 1 + pitchDelta;
                            z = f.front - f.At(x) + (gain - 1) * ((f.pair?.lip ?? 0) - f.At(x));
                            double cross = y < q.cross ? k * .36 : 0;
                            z += (q.cross - y) * cross;
                            n = new Vector3((float)(f.slope * gain), (float)-cross, (float)(1 - cross));
                        }
                    }
                    else
                    {
                        if (Contacts[x] >= 0)
                        {
                            double delta = Contacts[x] - d;
                            double reach = Math.Max(unit * 2, Math.Abs(delta) * 1.5);
                            z += delta * Math.Clamp(1 - (Contacts[x] - y) / reach, 0, 1);
                        }
                        if (patches.Count == 0 || (q == null && patches[0].start - y > unit * 5))
                            quality[i] = missing;
                        if (wing)
                        {
                            double foot = Contacts[x] >= 0 ? Contacts[x] : d;
                            double blend = Math.Clamp((foot - y) / Math.Max(1, foot - crossRoof.front), 0, 1);
                            z += (crossRoof.eaveZ + crossRoof.front - d) * blend;
                        }
                    }
                    // HTML measures the visible surface. Only the hidden part
                    // of the caster interval depends on the thickness slider.
                    ref var sample = ref data[i];
                    sample.z = (float)Math.Max(0, z);
                    sample.front = sample.z + (y - bottom);
                    sample.normal = n.normalized;
                    double run = q == null ? 0 : Math.Max(0, q.end - q.start) * (q.face.slope == 0 ? 1 - k : 1);
                    if (wing)
                    {
                        Transverse[i] = true;
                        d = crossRoof.front + crossRoof.eaveZ;
                        run = crossRoof.front - crossRoof.rear;
                    }
                    // A crossing already describes the exposed surface along
                    // each row. Extruding its peak through the other pitch
                    // creates an invisible blocker above the rear valleys.
                    sample.back = crossRoof != null && y < q.end
                        ? sample.front : Min(sample.front, (float)(d - bottom - run * thickness));
                    // A rear pitch can advance more than one ground texel
                    // per image row. Cover the interval up to the preceding
                    // sample, but never bridge a cutout or a different face.
                    if (q != null && q == previous && y < q.end)
                        sample.back = Min(sample.back, data[i - a.W].front);
                    previous = q;
                }
            }
            // Fill unmeasured strips with a trusted neighbour on the same row.
            // Never propagate the repair again or shift a measured wall foot.
            for (int y = top; y <= bottom; y++)
            for (int x = a.Left; x <= a.Right; x++)
            {
                int i = y * a.W + x;
                if (quality[i] != missing || (Contacts[x] >= 0 && Contacts[x] - y <= unit * 4)) continue;
                for (int kx = 1; kx <= unit * 7; kx++)
                {
                    if (x - kx >= a.Left && a.Has(i - kx) && quality[i - kx] == trusted)
                    {
                        data[i] = data[i - kx];
                        if (Transverse != null) Transverse[i] = Transverse[i - kx];
                        break;
                    }
                    if (x + kx <= a.Right && a.Has(i + kx) && quality[i + kx] == trusted)
                    {
                        data[i] = data[i + kx];
                        if (Transverse != null) Transverse[i] = Transverse[i + kx];
                        break;
                    }
                }
            }
        }
    }
}

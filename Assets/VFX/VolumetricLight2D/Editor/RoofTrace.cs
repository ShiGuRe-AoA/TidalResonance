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
        internal readonly byte[] Edges; // 1 = facade, 3 = roof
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
            internal List<Strip> track;
            internal Gable pair;
            internal readonly List<double> anchors = new List<double>();
            internal double At(int x) => slope * x + intercept;
        }

        private sealed class CrossRoof
        {
            internal Gable gable;
            internal double rearRun, frontRun;
            internal double y, rear, front, eaveZ, drop;
            internal double Peak => eaveZ + drop;
            internal double RearSlope => SideSlope * rearRun / (y - rear);
            internal double FrontSlope => drop / (front - y);
            internal double SideSlope => drop / frontRun;
        }

        private sealed class Patch
        {
            internal Face face;
            internal int start, end;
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

        internal void Build(SpriteVolume.Sample[] data, float thickness, float pitch)
        {
            var tracks = TraceBands();
            foreach (var track in tracks)
            {
                if (track.Count < Math.Max(unit * 3, width * .037)) continue;
                var parts = new List<Face>();
                Split(track, parts, 0, track.Count, 0);
                JoinGables(parts);
                foreach (var face in parts)
                {
                    face.track = track;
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
            Partition(data, thickness, pitch - .3f);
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
            parts.Add(new Face { left = l, right = r, slope = m, intercept = Median(offsets) });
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
                            gable = g, y = cy, rear = rear, front = front, eaveZ = eaveZ,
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
            }
        }

        // Trace a pair of horizontal trim edges locally. A chimney can interrupt
        // the outer run, but both edges must continue INTO the slope and end
        // together, well before the main ridge. Ignore isolated tile seams.
        private bool SideTip(int left, int right, double eave, int dir, int rear, int ridge,
            out int tip, out double row)
        {
            tip = -1;
            row = 0;
            int edge = dir > 0 ? right : left;
            int run = Abs(ridge - edge);
            var bands = new List<(int y, int end)>();
            for (int y = rear + unit; y < image.H && y < rear + (eave - rear) * .42; y++)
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
                if (support < (right - left) * .42 || end < run * .2 ||
                    end > run - 4 * unit || inside < end * .65) continue;
                foreach (var prev in bands)
                {
                    if (y - prev.y < unit || y - prev.y > unit * 5 - 1 || Abs(prev.end - end) > unit) continue;
                    tip = edge + dir * Round((prev.end + end) * .5);
                    row = (prev.y + y) * .5;
                    return true;
                }
                bands.Add((y, end));
            }
            return false;
        }
    }
}

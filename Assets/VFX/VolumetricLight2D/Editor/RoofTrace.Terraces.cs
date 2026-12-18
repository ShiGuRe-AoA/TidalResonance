using System;
using System.Collections.Generic;
using static System.Math;

namespace TidalResonance.Editor
{
    internal sealed partial class RoofTrace
    {
        private struct Terrace
        {
            internal int left, right, floor, deck, eave, rim;
            internal double cut, height, elevation;
        }

        // Fit the two chamfered corners independently. Reject asymmetric
        // silhouettes before trying to find a platform in the colour bands.
        private bool Corner(int from, int dir, out double m, out double cut, out int floor)
        {
            m = cut = floor = 0;
            var points = new List<(int x, int y)>();
            for (int j = 0; j < width * .24; j++)
            {
                int y = image.Last[from + j * dir];
                if (y >= bottom - .2 * span) points.Add((j, y));
            }
            if (points.Count < 9) return false;
            var (s, t) = points[0];
            var slopes = new List<double>();
            foreach (var (x, y) in points)
                if (x - s >= width * .035 && x - s < width * .095) slopes.Add((double)(y - t) / (x - s));
            if (slopes.Count == 0) return false;
            m = Median(slopes);
            if (m < .22 || m > 1.05) return false;
            int end = s;
            foreach (var (x, y) in points)
            {
                if (Abs(t + (x - s) * m - y) > 1.65 * unit) break;
                end = x;
            }
            if (end - s < width * .074) return false;
            samples.Clear();
            foreach (var (x, y) in points)
                if (x >= end - unit * 2 && x <= end + 4 * unit) samples.Add(y);
            floor = Median(samples);
            cut = s + (floor - t) / m;
            return true;
        }

        private bool TryTerraces()
        {
            int l = image.Left, r = image.Right, mid = Round((l + r) * .5);
            if (!Corner(l, 1, out var a, out var cutA, out var floorA) ||
                !Corner(r, -1, out var b, out var cutB, out var floorB) ||
                Abs(a - b) > .17 || Abs(floorA - floorB) > unit * 4) return false;
            double slope = (a + b) * .5;
            int left = -1, right = -1;
            for (int x = l + 1; x <= r; x++)
            {
                int d = image.First[x - 1] - image.First[x];
                if (Abs(d) < Max(3 * unit, span * .03)) continue;
                if (left < 0 && d > 0 && x > l + .12 * width && x < mid - .1 * width) left = x;
                if (left >= 0 && d < 0 && Abs(x + left - 1 - l - r) < .07 * width) { right = x; break; }
            }
            int Bin(int x, int y)
            {
                var c = image.Pixels[y * image.W + x];
                return (c.r >> 3) * 1024 + (c.g >> 3) * 32 + (c.b >> 3);
            }
            var levels = new List<Terrace>();
            int floor = Round((floorA + floorB) * .5);
            double elevation = 0;
            for (int j = 0; j < (right < 0 ? 1 : 2); j++)
            {
                int inset = j == 0 ? 0 : left - l;
                int lo = l + inset, hi = r - inset, size = hi - lo + 1;
                int rear = image.H;
                var xs = new List<int>();
                var counts = new Dictionary<int, int>();
                for (int x = lo; x <= hi; x++)
                {
                    if (right >= 0 && j == 0 && x >= left && x < right) continue;
                    xs.Add(x);
                    rear = Min(rear, image.First[x]);
                    for (int y = image.First[x]; y < Min(floor, image.First[x] + size * .32); y++)
                    {
                        if (!image.Has(y * image.W + x)) continue;
                        int k = Bin(x, y);
                        counts.TryGetValue(k, out int n);
                        counts[k] = n + 1;
                    }
                }
                int tone = 0, best = 0;
                foreach (var pair in counts)
                    if (pair.Value > best) { best = pair.Value; tone = pair.Key; }
                if (best == 0 || best < xs.Count * size * .045) return false;
                samples.Clear();
                for (int y = rear; y < floor; y++)
                {
                    int hits = 0;
                    foreach (int x in xs)
                        if (image.Has(y * image.W + x) && Bin(x, y) == tone) hits++;
                    if (hits > xs.Count * .24) samples.Add(y);
                }
                if (samples.Count < size * .09) return false;
                int end = samples[0];
                foreach (int y in samples)
                {
                    if (y - end > Max(4 * unit, .055 * size)) break;
                    end = y;
                }
                if (end - rear < size * .12) return false;
                int deck = Round(end + Max(1, size * .02));
                double edge = double.PositiveInfinity;
                foreach (var f in faces)
                    if (f.slope == 0 && f.left >= lo - 2 * unit && f.right <= hi + 2 * unit &&
                        f.right - f.left > size * .44 && f.intercept > deck + size * .04 && f.intercept < deck + size * .37)
                        edge = Min(edge, f.intercept);
                int eave = Min(floor - 1, Round(double.IsInfinity(edge) ? deck + size * .095 : edge));
                double cut = (cutA + cutB) * .5;
                if (inset != 0)
                {
                    int x = lo;
                    while (x < image.W && image.First[x] > rear + unit) x++;
                    cut = Clamp(x - lo, size * .14, size * .33);
                }
                int rim = Max(0, Round((image.First[lo] - rear - cut * slope) * .51));
                double height = elevation + floor - eave + .75 * (eave - deck);
                levels.Add(new Terrace { left = lo, right = hi, elevation = elevation, height = height,
                    floor = floor, deck = deck, eave = eave, cut = cut, rim = rim });
                if (right < 0 || j > 0) break;
                floor = end;
                while (floor > rear && Bin(mid, floor) == tone) floor--;
                if (floor <= rear || floor >= end - 1) return false;
                elevation = height;
            }

            Array.Fill(Contacts, -1);
            foreach (var p in levels)
            {
                int slab = Plane(Kind.Terrace, 0, 0, p.height, 0, 0);
                var ids = new (int wall, int lip, int side)[3];
                for (int x = p.left; x <= p.right; x++)
                {
                    int side = Min(x - p.left, p.right - x), dir = x - p.left < p.right - x ? -1 : 1;
                    double inset = Max(0, p.cut - side) * slope, dx = side < p.cut ? -dir * slope : 0;
                    ref var group = ref ids[1 + Sign(dx)];
                    if (group.wall == 0)
                    {
                        group.wall = Plane(Kind.Wall, x, p.floor - inset, p.elevation, dx, -1);
                        group.lip = Plane(Kind.Trim, x, p.deck - inset, p.height, .75 * dx, -.75);
                        group.side = Plane(Kind.Side, x, 0, p.height - 1.5 * (p.rim - side), -dir * 1.5, 0);
                    }
                    int last = image.Last[x];
                    if (p.elevation > 0) last = Min(last, Round(p.floor - inset));
                    else if (last >= p.floor - inset - unit * 5) Contacts[x] = last;
                    for (int y = image.First[x]; y <= last; y++)
                    {
                        int i = y * image.W + x;
                        if (!image.Has(i)) continue;
                        double front = y + inset - p.deck, border = (p.rim - side) * 2;
                        owner[i] = y + inset >= p.eave ? group.wall :
                            Max(front, border) <= 0 ? slab : border > front ? group.side : group.lip;
                    }
                }
            }
            // The tower hides the back of the lower deck in the sprite.
            // Carry the same platform under it across the whole footprint.
            if (levels.Count > 1)
            {
                var lower = levels[0];
                var upper = levels[1];
                double back = Max(image.First[upper.left - 1], image.First[upper.right + 1]) + lower.height - bottom;
                for (int x = upper.left; x <= upper.right; x++)
                {
                    int i = lower.deck * image.W + x;
                    if (planes[owner[i]].kind == Kind.Terrace)
                        ExtendRoof(x, image.First[x], owner[i], back);
                }
            }
            return true;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static System.Math;

namespace TidalResonance.Editor
{
    // building-surfaces-lab.html. Reuse the measurements in RoofTrace, then
    // resolve visibility as one plane per opaque texel, from back to front.
    internal sealed partial class RoofTrace
    {
        private enum Kind { Wall, Front, Rear, Side, Terrace, Trim }

        private readonly struct Surface
        {
            internal readonly Kind kind;
            internal readonly Vector3 normal;
            internal readonly bool wing;
            private readonly double a, b, c;

            internal Surface(Kind kind, double x, double y, double z, double a, double b, bool wing)
            {
                this.kind = kind;
                this.wing = wing;
                this.a = a;
                this.b = b;
                c = z - a * x - b * y;
                // z = ax + by + c, ground depth = y + z - bottom.
                normal = new Vector3((float)-a, (float)b, (float)(1 + b)).normalized;
            }

            internal double At(int x, double y) => a * x + b * y + c;
        }

        private sealed class Deck
        {
            internal int left, right, back, crest, floor, frontId;
            internal double edge;
            internal readonly List<Face> members = new List<Face>();
        }

        private sealed class Projection
        {
            internal Gable g;
            internal int center;
            internal Deck host;
            internal double shoulder, rear;
            internal bool window;
        }

        private readonly List<Surface> planes = new List<Surface> { default };
        private int[] owner, walls;
        private double roofPitch;
        private readonly List<int> samples = new List<int>();

        private int Plane(Kind kind, double x, double y, double z, double a, double b, bool wing = false)
        {
            planes.Add(new Surface(kind, x, y, z, a, b, wing));
            return planes.Count - 1;
        }

        private void Paint(int x, double start, double end, int id)
        {
            int last = Min(image.H - 1, Round(end));
            for (int y = Max(0, Round(start)); y <= last; y++)
            {
                int i = y * image.W + x;
                if (image.Has(i)) owner[i] = id;
            }
        }

        private int Middle(int[] values, int l, int r)
        {
            if (l > r) (l, r) = (r, l);
            samples.Clear();
            for (int x = Max(0, l); x <= Min(image.W - 1, r); x++) samples.Add(values[x]);
            return samples.Count == 0 ? 0 : Median(samples);
        }

        private Color32 Pixel(double x, double y) =>
            image.Pixels[Clamp(Round(y), 0, image.H - 1) * image.W + Clamp(Round(x), 0, image.W - 1)];

        private static double Contrast(Color32 a, Color32 b) =>
            (Abs(a.r - b.r) + Abs(a.g - b.g) + Abs(a.b - b.b)) / 3.0;

        private void Partition(SpriteVolume.Sample[] data, float thickness, float pitchDelta)
        {
            owner = new int[data.Length];
            walls = new int[image.W];
            roofPitch = .46 + pitchDelta;
            Array.Fill(Contacts, -1);
            PaintWalls();
            if (!TryTerraces())
            {
                PaintRoofs();
                JoinSideStrips();
                PaintChimneys();
            }
            WriteSurfaces(data, thickness);
            foreach (var (index, back) in extensions)
                data[index].back = Min(back, data[index].back);
            GroundPosts(data, thickness);
            BuildCasterLimits(data);
            FindSurfaceEdges();
        }

        // A balcony post can be too narrow to anchor a whole facade.
        // Require a tall, solid leg below the open space on both sides.
        // Do not pull the balcony, roof or neighbouring wall to its foot.
        private void GroundPosts(SpriteVolume.Sample[] data, float thickness)
        {
            int rise = Max(4 * unit, Round(span * .08));
            for (int l = image.Left + 1; l < image.Right; l++)
            {
                int foot = image.Last[l];
                if (foot < bottom - .30 * span || foot - image.Last[l - 1] < rise ||
                    Abs(foot - bases[l]) > rise) continue;
                int r = l;
                while (r < image.Right && Abs(image.Last[r + 1] - foot) <= unit) r++;
                int size = r - l + 1;
                if (size < 2 || size > Max(3 * unit, width * .035) || r == image.Right) continue;
                int shoulder = Max(image.Last[l - 1], image.Last[r + 1]);
                if (shoulder < top || foot - shoulder < Max(rise, 3 * size)) continue;

                bool solid = true;
                for (int x = l; x <= r && solid; x++)
                for (int y = shoulder + 1; y <= image.Last[x]; y++)
                {
                    int id = owner[y * image.W + x];
                    if (id == 0 || planes[id].kind != Kind.Wall) { solid = false; break; }
                }
                if (!solid) continue;

                for (int x = l; x <= r; x++)
                {
                    int contact = Contacts[x] = image.Last[x];
                    for (int y = shoulder + 1; y <= contact; y++)
                    {
                        ref var s = ref data[y * image.W + x];
                        s.z = contact - y;
                        s.front = contact - bottom;
                        s.back = s.front - (size - 1) * thickness;
                    }
                }
                l = r;
            }
        }

        // Separate changes in the wall foot. A high interval between two
        // similar piers is an arch, not a third foundation.
        private void PaintWalls()
        {
            var runs = new List<(int l, int r, int row)>();
            for (int x = image.Left; x <= image.Right; x++)
            {
                if (image.Last[x] < bottom - .30 * span) continue;
                int y = Middle(image.Last, x - unit, x + unit);
                if (runs.Count > 0)
                {
                    var p = runs[runs.Count - 1];
                    if (x == p.r + 1 && Abs(y - p.row) <= Max(3 * unit, span * .027))
                    {
                        runs[runs.Count - 1] = (p.l, x, p.row);
                        continue;
                    }
                }
                runs.Add((x, x, y));
            }
            runs.RemoveAll(p => p.r - p.l < Max(3 * unit, width * .035));
            var supports = new List<(int l, int r, int row, int id)>();
            void Add(int l, int r)
            {
                int y = Middle(image.Last, l, r);
                supports.Add((l, r, y, Plane(Kind.Wall, 0, y, 0, 0, -1)));
            }
            for (int i = 0; i < runs.Count; i++)
            {
                var p = runs[i];
                if (i > 0 && i + 1 < runs.Count)
                {
                    int a = runs[i - 1].row, b = runs[i + 1].row;
                    if (Min(a, b) - p.row > span * .1 && Abs(a - b) < span * .05) continue;
                }
                Add(p.l, p.r);
            }
            if (supports.Count == 0) Add(image.Left, image.Right);
            int k = 0;
            for (int x = image.Left; x <= image.Right; x++)
            {
                while (k + 1 < supports.Count && 2 * x > supports[k].r + supports[k + 1].l) k++;
                var p = supports[k];
                bases[x] = p.row;
                walls[x] = p.id;
                Paint(x, image.First[x], image.Last[x], p.id);
                if (Abs(image.Last[x] - p.row) <= Max(4 * unit, span * .04)) Contacts[x] = image.Last[x];
            }
        }

        private void PaintRoofs()
        {
            var projections = new List<Projection>();
            foreach (var f in faces)
            {
                var g = f.pair;
                if (g != null && g.left == f.left)
                {
                    int mid = Round((g.left + g.right) * .5);
                    int center = g.dormer && Abs(g.x - mid) > (g.right - g.left) * .09 ? mid : g.x;
                    projections.Add(new Projection { g = g, center = center });
                }
                // Recover a ridge interrupted by a wide vertical strip.
                if (g != null || f.slope >= -.22) continue;
                var b = faces.Find(q => q.pair == null && q.slope > .22 && q.left > f.right &&
                    q.left - f.right < width * .08 && Abs(f.At(f.right) - q.At(q.left)) < 5 * unit &&
                    Min(f.right - f.left, q.right - q.left) > width * .12);
                if (b == null) continue;
                int x = Round((b.intercept - f.intercept) / (f.slope - b.slope));
                if (x < f.right - 3 * unit || x > b.left + 3 * unit) continue;
                projections.Add(new Projection { center = x, g = new Gable { left = f.left, right = b.right,
                    x = x, apex = f.At(x), lip = (f.At(f.left) + b.At(b.right)) * .5 } });
            }

            var decks = new List<Deck>();
            foreach (var f in faces.Where(f => f.slope == 0).OrderBy(f => f.left))
            {
                if (f.right - f.left < width * .045) continue;
                var p = decks.Find(a => Abs(a.edge - f.intercept) < unit * 3 && f.left - a.right < .77 * width &&
                    (f.left - a.right < .12 * width || projections.Exists(v => v.g.behind != null &&
                        Abs(v.g.edge - a.edge) < 4 * unit && v.g.left < a.right + 6 * unit &&
                        v.g.right >= f.left - 6 * unit && v.g.right > a.right)));
                if (p == null)
                {
                    p = new Deck { left = f.left, edge = f.intercept };
                    decks.Add(p);
                }
                p.right = Max(p.right, f.right);
                p.members.Add(f);
            }
            decks.RemoveAll(p => p.right - p.left <= width * .19);
            foreach (var p in decks) PaintDeck(p);
            foreach (var f in faces)
            {
                if (f.pair != null || f.right - f.left < width * .035 || decks.Exists(d => d.members.Contains(f))) continue;
                if (f.slope == 0 && projections.Exists(v => v.g.dormer && f.left >= v.g.left && f.right <= v.g.right)) continue;
                int front = Middle(bases, f.left, f.right);
                // A change in wall depth under a single roof must not split
                // the plateau from either of its sloping shoulders.
                foreach (var deck in decks)
                    if (planes[deck.frontId].kind == Kind.Terrace &&
                        (f.right == deck.left - 1 || f.left == deck.right + 1) &&
                        Abs(f.At(f.slope < 0 ? f.right : f.left) - deck.edge) <= 3 * unit)
                        front = deck.floor;
                int id = f.slope != 0 ? Plane(Kind.Side, f.left, 0, front - f.At(f.left), -f.slope, 0)
                    : Plane(Kind.Front, 0, f.intercept, front - f.intercept, 0, -roofPitch);
                int Upper(int l, int r)
                {
                    samples.Clear();
                    foreach (var t in f.track)
                        if (t.x >= l && t.x <= r) samples.Add(t.start);
                    return samples.Count == 0 ? 0 : Median(samples);
                }
                int roofTop = Upper(f.left, f.right);
                for (int x = f.left; x <= f.right; x++)
                {
                    int local = Upper(Max(f.left, x - 3 * unit), Min(f.right, x + 3 * unit));
                    int start = Abs(roofTop - local) < span * .22 ? local : roofTop;
                    if (f.At(x) - start >= 3 * unit) Paint(x, start, f.At(x), id);
                }
            }
            foreach (var p in decks)
                if (planes[p.frontId].kind != Kind.Terrace) { Hip(p, 1); Hip(p, -1); }
            foreach (var p in decks) { LeanTo(p, 1); LeanTo(p, -1); }
            foreach (var v in projections)
            {
                var g = v.g;
                v.host = decks.Find(p => p.members.Contains(g.behind));
                if (v.host == null && g.dormer)
                    v.host = decks.Find(p => p.left < v.center && p.right > v.center && p.edge > g.lip);
                if (v.host == null) continue;
                v.window = g.dormer || g.lip < v.host.edge;
                v.shoulder = v.window ? Round(g.apex - .12 * (g.right - g.left)) : v.host.edge;
                v.rear = PeakRow(v);
            }
            foreach (var v in projections.OrderByDescending(v => v.g.lip))
            {
                var g = v.g;
                if (g.lip - g.apex <= unit) continue;
                if (v.host != null) PaintProjection(v, projections);
                else
                {
                    var crossing = faces.Find(f => f.pair == g)?.crossing;
                    if (crossing != null) PaintCross(crossing);
                    else if (!PaintAttic(v, projections))
                    {
                        PaintGable(v, 1, decks, projections);
                        PaintGable(v, -1, decks, projections);
                    }
                }
            }
        }

        private void PaintDeck(Deck p)
        {
            samples.Clear();
            foreach (var f in p.members)
            foreach (var t in f.track)
                if (t.x >= f.left && t.x <= f.right) samples.Add(t.start);
            samples.Sort();
            p.back = samples.Count == 0 ? top : samples[(int)(samples.Count * .22)];
            p.crest = p.back;
            if (p.back <= top + span * .42)
            {
                int row = -1;
                samples.Clear();
                foreach (var s in seams)
                {
                    if (s.left >= p.right || s.right <= p.left) continue;
                    if (s.row > p.back + unit && s.row < p.back + (p.edge - p.back) * .43)
                    { row = s.row; break; }
                }
                if (row >= 0)
                {
                    foreach (var s in seams)
                        if (Abs(s.row - row) < 3 * unit && s.left < p.right && s.right > p.left) samples.Add(s.row);
                    p.crest = Median(samples);
                }
            }
            p.floor = Middle(bases, p.left, p.right);
            double z = p.floor - p.edge;
            // A chimney can hide the last few columns of a level deck.
            // Follow only raised pixels inward and extrapolate the adjacent
            // slope back to the visible corner, not to the chimney top.
            bool LevelCorner(int edge, int outward)
            {
                int corner = edge;
                int limit = Min(4 * unit, (p.right - p.left) / 6);
                while (Abs(corner - edge) < limit && image.First[corner] < p.back - 3 * unit)
                    corner -= outward;
                if (Abs(image.First[corner] - p.back) > 3 * unit) return false;
                return faces.Exists(f => f.track == p.members[0].track &&
                    (outward < 0 ? f.right : f.left) == edge + outward && f.slope * outward > .2 &&
                    Abs(f.At(corner + outward) - p.edge) <= 3 * unit);
            }
            if (p.members.All(f => f.track == p.members[0].track) &&
                LevelCorner(p.left, -1) && LevelCorner(p.right, 1))
            {
                p.crest = p.back;
                p.frontId = Plane(Kind.Terrace, 0, 0, z, 0, 0);
                for (int x = p.left; x <= p.right; x++) Paint(x, p.back, p.edge, p.frontId);
                return;
            }
            p.frontId = Plane(Kind.Front, 0, p.edge, z, 0, -roofPitch);
            int rear = Plane(Kind.Rear, 0, p.crest, z + roofPitch * (p.edge - p.crest), 0, roofPitch);
            for (int x = p.left; x <= p.right; x++)
            {
                Paint(x, p.back, p.crest, rear);
                Paint(x, p.crest, p.edge, p.frontId);
            }
        }

        // Require sustained colour contrast across a diagonal before turning
        // the end of a horizontal roof into a hip.
        private void Hip(Deck p, int dir)
        {
            int edge = dir == 1 ? p.left : p.right;
            double run = p.edge - p.crest;
            if (run < .19 * span || p.right - p.left < width * .23 || image.First[edge] > p.crest + 4 * unit) return;
            double score = 0;
            int cut = 0;
            for (int w = Round(run * .14); w < Min(run * .47, width * .14); w += unit)
            {
                double total = 0;
                int count = 0;
                for (double t = .12; t <= .84; t += .03)
                {
                    double x = edge + dir * w * (1 - t), y = p.crest + t * run;
                    if (Abs(x - edge) < 2 * unit) continue;
                    var l = Pixel(x - 2 * unit * dir, y);
                    var r = Pixel(x + 2 * unit * dir, y);
                    total += Clamp((r.b - l.b + r.g - l.g) * .5, -32, 48);
                    count++;
                }
                if (total > score && count > 12) { score = total; cut = w; }
            }
            if (score < 425) return;
            int id = Plane(Kind.Side, edge, p.edge, p.floor - p.edge, dir * roofPitch * run / cut, 0);
            for (int d = 0; d < cut; d++) Paint(edge + dir * d, p.back, p.edge - run * d / cut, id);
        }

        private void LeanTo(Deck p, int dir)
        {
            if (p.right - p.left < width * .6) return;
            int end = dir == 1 ? p.left : p.right, bound = dir == 1 ? image.Left : image.Right;
            int length = Abs(end - bound);
            if (length < .07 * width || length > .24 * width) return;
            int start = Middle(image.First, end - dir * 4 * unit, end - dir * unit);
            if (start < p.edge + 5 * unit || start > bottom - .25 * span) return;
            double m = Clamp((Middle(image.First, bound + dir * unit, bound + dir * 4 * unit) - start) / (double)length, .25, .8);
            double best = 0;
            int depth = 0;
            for (int t = Round(.12 * span); t <= .37 * span; t++)
            {
                double score = 0;
                for (int d = 2 * unit; d < length - 2 * unit; d++)
                {
                    int x = end - d * dir;
                    double y = start + m * d + t;
                    score += Min(60, Contrast(Pixel(x, y - unit), Pixel(x, y + unit)));
                }
                if (score > best) { best = score; depth = t; }
            }
            if (best < length * 8) return;
            int id = Plane(Kind.Side, end, 0, bases[end] - start - depth, m * dir, 0);
            for (int d = 0; d < length; d++) Paint(end - dir * d, start + d * m - 2 * unit, start + d * m + depth, id);
        }

        private double PeakRow(Projection v)
        {
            var g = v.g;
            int size = g.right - g.left;
            double lower = Min(g.apex, v.shoulder) - 3 * unit;
            double prefer = g.dormer ? g.apex - .51 * size : v.host.crest;
            int lo = Max(v.host.crest, Round(g.apex - 1.55 * size));
            double best = Max(lo, Min(lower, prefer)), strength = double.NegativeInfinity;
            for (int y = lo; y < lower; y += unit)
            {
                double score = 0;
                for (int side = 0; side < 2; side++)
                {
                    int x = side == 0 ? g.left : g.right;
                    double sum = 0;
                    for (double t = .1; t < .95; t += .04)
                    {
                        double a = v.center + (x - v.center) * t, b = y + (v.shoulder - y) * t;
                        sum += Min(50, Contrast(Pixel(a, b - 2 * unit), Pixel(a, b + 2 * unit)));
                    }
                    score += sum / 22;
                }
                score -= Abs(y - prefer) / size * 18;
                if (score > strength) { strength = score; best = y; }
            }
            return best;
        }

        private void PaintProjection(Projection v, List<Projection> all)
        {
            var g = v.g;
            int cx = v.center, size = g.right - g.left;
            double rear = v.rear;
            foreach (var q in all)
                if (q.host == v.host && q.window == v.window && Abs(q.g.apex - g.apex) < unit * 4 &&
                    Abs(q.g.right - q.g.left - size) < size * .15) rear = Min(rear, q.rear);
            // Resolve both ends on the supporting plane so the diagonal
            // valley has the same height on the host and the projection.
            var host = planes[v.host.frontId];
            double z = host.At(cx, rear), toe = host.At(cx, v.shoulder);
            int wall = v.window ? Plane(Kind.Wall, cx, g.apex, z, 0, -1) : 0;
            double edge = v.host.edge, drop = g.lip - g.apex;
            double sill = Min(edge, g.lip + Min(size * .26, Max(0, edge - g.apex) * .4));
            foreach (int end in new[] { g.left, g.right })
            {
                int dist = end - cx;
                if (dist == 0) continue;
                int inner = end == g.left ? g.behind.right : g.mate.left;
                int overlap = (inner - end) * Sign(-dist);
                int inset = !v.window && overlap > 6 * unit && overlap < Abs(dist) * .68 ? overlap : 0;
                int corner = Abs(dist) - inset;
                // The valley meets the main eave at the inside corner.
                // Beyond it there may be a vertical strip of visible wall.
                int step = 0, backing = 0;
                if (inset > 0)
                {
                    samples.Clear();
                    var face = faces.Find(f => f.pair == g && f.left <= end && f.right >= end);
                    if (face != null)
                        foreach (var s in face.track)
                            if (Abs(s.x - end) < inset && s.start > edge && s.start < s.end)
                                samples.Add(Round(s.start - edge - Abs(s.x - inner) * drop / Abs(dist)));
                    if (samples.Count >= inset / 2)
                        step = Clamp(Median(samples), 0, Round((g.apex + drop - edge) * .5));
                    backing = Plane(Kind.Wall, 0, v.host.floor, 0, 0, -1);
                }
                int id = Plane(Kind.Side, cx, 0, z, -Sign(dist) * (z - toe) / corner, 0, true);
                for (int x = Min(end, cx); x <= Max(end, cx); x++)
                {
                    double t = (double)(x - cx) / dist, pos = Abs(x - cx);
                    double a = pos <= corner ? rear + (v.shoulder - rear) * pos / corner :
                        v.shoulder + step + (pos - corner) * drop / Abs(dist);
                    if (pos > corner) Paint(x, edge + 1, a - 1, backing);
                    double b = g.apex + drop * t;
                    if (v.window) Paint(x, b, sill, wall);
                    else if (b < edge) Paint(x, b, edge, walls[x]);
                    Paint(x, Min(a, b), b, id);
                    if (pos > corner && step > 0)
                        ExtendRoof(x, Round(a), id, v.host.floor - bottom);
                }
            }
        }

        private void PaintCross(CrossRoof c)
        {
            var g = c.gable;
            int cx = g.x;
            int front = Plane(Kind.Front, cx, c.y, c.Peak, 0, -c.FrontSlope, true);
            int rear = Plane(Kind.Rear, cx, c.y, c.Peak, 0, c.RearSlope, true);
            foreach (var f in faces)
            {
                if (f.crossing != c || f.slope != 0) continue;
                for (int x = f.left; x <= f.right; x++)
                {
                    Paint(x, c.rear, c.y, rear);
                    Paint(x, c.y, c.front, front);
                }
            }
            foreach (int end in new[] { g.left, g.right })
            {
                int id = Plane(Kind.Side, cx, 0, c.Peak, Sign(cx - end) * c.SideSlope, 0);
                for (int x = Min(end, cx); x <= Max(end, cx); x++)
                {
                    double t = (double)(x - cx) / (end - cx);
                    Paint(x, image.First[x], g.apex + (g.lip - g.apex) * t, id);
                    Paint(x, c.y + (c.rear - c.y) * t, c.y, rear);
                    Paint(x, c.y, c.y + (c.front - c.y) * t, front);
                }
            }
        }

        // Stacked gables share a footprint. The upper facade meets the
        // back edge of the visible lower slope, not the door's ground line.
        private bool PaintAttic(Projection upper, List<Projection> projections)
        {
            var g = upper.g;
            var lower = projections.Find(p => p != upper && p.host == null &&
                Abs(p.center - upper.center) < 5 * unit && p.g.apex > g.lip &&
                p.g.left < g.left && p.g.right > g.right);
            if (lower == null) return false;
            var track = faces.Find(f => f.pair == g)?.track;
            var support = faces.Find(f => f.pair == lower.g)?.track;
            if (track == null || support == null) return false;
            // A change of slope can split one end of the attic into two
            // fits. Use the connected eave track to recover its full width.
            int cx = lower.center, left = track[0].x, right = track[track.Count - 1].x;
            if (left <= lower.g.left || right >= lower.g.right || left >= cx - unit || right <= cx + unit ||
                Abs(left + right - 2 * cx) > 5 * unit) return false;
            samples.Clear();
            foreach (var t in support)
                if (Abs(t.x - cx) <= 3 * unit && t.start > g.lip) samples.Add(t.start);
            if (samples.Count == 0) return false;
            int join = Median(samples);
            int row = Round(lower.g.apex) - 2 * unit;
            if (row >= image.H || join >= row) return false;
            int leftPlane = owner[row * image.W + cx - unit], rightPlane = owner[row * image.W + cx + unit];
            if (planes[leftPlane].kind != Kind.Side || planes[rightPlane].kind != Kind.Side) return false;
            double foot = join + planes[rightPlane].At(cx, join);

            // Recover the hidden part of the supporting roof from the two
            // visible shoulders. Reject unequal depths (a real setback).
            double Rear(int x)
            {
                int y = image.First[x];
                if (y >= image.H) return double.PositiveInfinity;
                return y + planes[owner[y * image.W + x]].At(x, y) - bottom;
            }
            double a = Rear(left - 1), b = Rear(right + 1);
            if (Abs(a - b) > 4 * unit || Max(a, b) >= foot - bottom) return false;
            samples.Clear();
            foreach (var t in track) samples.Add(t.end - t.start);
            double run = Median(samples);
            double apex = image.First[cx] + run;
            if (apex >= join || Max(image.First[left], image.First[right]) + run >= foot) return false;
            int wall = Plane(Kind.Wall, 0, foot, 0, 0, -1);
            for (int dir = -1; dir <= 1; dir += 2)
            {
                int end = dir < 0 ? left : right;
                double pitch = (image.First[end] - image.First[cx]) / (double)(end - cx);
                int roof = Plane(Kind.Side, cx, 0, foot - apex, -pitch, 0);
                int main = dir < 0 ? leftPlane : rightPlane;
                for (int x = dir < 0 ? cx - 1 : cx; x != end + dir; x += dir)
                {
                    int seam = Round(foot - planes[main].At(x, 0));
                    int eave = Round(apex + pitch * (x - cx));
                    Paint(x, image.First[x], eave, roof);
                    Paint(x, eave + 1, seam - 1, wall);
                    ExtendRoof(x, seam, main, (a + b) * .5);
                }
            }
            return true;
        }

        // Record the first visible texel of a supporting plane. Only its
        // caster spans the covered area. Keep the visible receiver in place.
        private readonly List<(int index, float back)> extensions = new List<(int, float)>();

        private void ExtendRoof(int x, int start, int id, double back)
        {
            for (int y = Max(0, start); y <= image.Last[x]; y++)
            {
                int i = y * image.W + x;
                if (owner[i] != id) continue;
                extensions.Add((i, (float)back));
                break;
            }
        }

        private void PaintGable(Projection v, int dir, List<Deck> decks, List<Projection> all)
        {
            var g = v.g;
            int end = dir == 1 ? g.left : g.right, cx = v.center;
            var wing = decks.Find(p => Abs((dir == 1 ? p.right : p.left) - end) < .21 * width &&
                p.edge < g.lip + .17 * span && p.edge > g.apex - .26 * span && p.back > image.First[cx] + .05 * span);
            int edge = wing == null ? end : dir == 1 ? wing.right : wing.left;
            bool joins = wing != null && (cx - edge) * dir > width * .09;
            bool inside = joins && (edge - end) * dir > 3 * unit;
            bool chain = joins && (end - edge) * dir > 3 * unit && faces.Exists(f => f.slope * dir < -.18 &&
                Abs((dir == 1 ? f.left : f.right) - edge) <= 3 * unit && Abs((dir == 1 ? f.right : f.left) - end) <= 3 * unit);
            if (chain) end = edge + dir;
            if (end == cx) return;
            double height = (chain ? wing.edge : g.lip) - g.apex;
            double slope = height / Abs(cx - end);
            int id = Plane(Kind.Side, cx, 0, Middle(bases, g.left, g.right) - g.apex, slope * dir, 0);
            int tip = cx, shoulder = edge, fore = 0, rear = 0;
            double row = 0;
            if (joins && !inside)
            {
                if (!SideTip(wing.left, wing.right, wing.edge, dir, wing.back, cx, out tip, out row, true))
                { tip = cx; row = wing.crest; }
                if (row < wing.edge - 3 * unit)
                {
                    while (Abs(edge - shoulder) < wing.right - wing.left && image.First[shoulder] < wing.back - unit)
                        shoulder -= dir;
                    double high = planes[id].At(tip, 0);
                    fore = Plane(Kind.Front, tip, row, high, 0, -slope * Abs(tip - edge) / (wing.edge - row), true);
                    rear = Plane(Kind.Rear, tip, row, high, 0, slope * Abs(tip - shoulder) / Max(1, row - wing.back), true);
                    int mid = Clamp(Round((wing.edge + wing.crest) * .5), 0, image.H - 1);
                    for (int x = wing.left; x <= wing.right; x++)
                    {
                        if (planes[owner[mid * image.W + x]].kind == Kind.Side) continue;
                        Paint(x, wing.back, row, rear);
                        Paint(x, row, wing.edge, fore);
                    }
                }
            }
            var above = all.Find(q => q != v && Abs(q.center - cx) < unit * 5 && q.g.lip < g.apex);
            int gap = 0;
            if (above != null)
            {
                samples.Clear();
                for (int x = cx - 3 * unit; x <= cx + 3 * unit; x++)
                    samples.Add(x < image.Left || x > image.Right ? 0 :
                        columns[x].Find(q => q.face.pair?.left == g.left)?.start ?? 0);
                gap = Median(samples);
            }
            for (int x = Min(end, cx); x <= Max(end, cx); x++)
            {
                double t = (double)(x - cx) / (end - cx), start = image.First[x];
                if (above != null && x >= above.g.left && x <= above.g.right && gap > above.g.apex)
                    start = gap + Abs(x - cx) * slope;
                if (inside && dir * (edge - x) >= 0)
                {
                    if (wing.crest > image.First[x] + 2 * unit) Paint(x, image.First[x], wing.crest, id);
                    start = wing.edge + (edge - x) * dir * slope;
                }
                Paint(x, start, g.apex + height * t, id);
                if (fore == 0 || dir * (tip - x) < 0) continue;
                int d = Abs(x - tip);
                double far = row + (wing.back - row) * d / Max(1, Abs(tip - shoulder));
                double near = row + (wing.edge - row) * d / Max(1, Abs(tip - edge));
                if (row > wing.back + 2 * unit) Paint(x, far, row, rear);
                Paint(x, row, near, fore);
            }
        }

        // A missed strip of roof inherits the facade below it. Its normal can
        // be useful for shading, but as a caster that strip becomes a tall,
        // narrow wall at the front of the building. Keep the visible samples
        // intact and constrain only the height written to the ground field.
        internal struct CasterLimit
        {
            internal float peak, diagonal;

            internal float Height(in SpriteVolume.Sample s) =>
                Max(0, Min(s.z, Min(peak, diagonal - s.front)));
        }

        internal CasterLimit[] CasterLimits { get; private set; }

        private void BuildCasterLimits(SpriteVolume.Sample[] data)
        {
            int radius = Max(2, (int)Ceiling(Min(width, span) * .035));
            if (width <= 2 * radius || !planes.Exists(p => p.kind != Kind.Wall)) return;
            var profile = new CasterLimit[image.W];
            for (int x = image.Left; x <= image.Right; x++)
            {
                int first = image.First[x], roof = first;
                // A strip above a measured roof may be trim or a chimney.
                // Allow its visible rise relative to the roof, not a column
                // extending all the way from the ground at facade depth.
                while (roof <= image.Last[x] && roof - first < span * .12)
                {
                    int id = owner[roof * image.W + x];
                    if (id == 0 || planes[id].kind != Kind.Wall) break;
                    roof++;
                }
                if (roof > image.Last[x] || roof - first >= span * .12 || owner[roof * image.W + x] == 0)
                    roof = first;
                ref var limit = ref profile[x];
                for (int y = roof; y <= image.Last[x]; y++)
                {
                    ref readonly var s = ref data[y * image.W + x];
                    if (s.z <= 0) continue;
                    limit.peak = Max(limit.peak, s.z);
                    limit.diagonal = Max(limit.diagonal, s.z + s.front);
                }
                limit.peak += roof - first;
                limit.diagonal += roof - first;
            }

            // One-dimensional opening in source pixels. A step supported on
            // either side survives, unlike a median or a blur at a roof edge.
            // Constrain both z and z + depth so a misplaced facade cannot
            // still cast a long spike after its peak has been lowered.
            var limits = new CasterLimit[image.W];
            for (int left = image.Left; left + 2 * radius <= image.Right; left++)
            {
                int right = left + 2 * radius;
                var low = profile[left];
                for (int x = left + 1; x <= right; x++)
                {
                    low.peak = Min(low.peak, profile[x].peak);
                    low.diagonal = Min(low.diagonal, profile[x].diagonal);
                }
                for (int x = left; x <= right; x++)
                {
                    limits[x].peak = Max(limits[x].peak, low.peak);
                    limits[x].diagonal = Max(limits[x].diagonal, low.diagonal);
                }
            }
            float tolerance = Max(3, span * .04f);
            for (int x = image.Left; x <= image.Right; x++)
            {
                if (profile[x].peak - limits[x].peak < tolerance) limits[x].peak = profile[x].peak;
                if (profile[x].diagonal - limits[x].diagonal < tolerance) limits[x].diagonal = profile[x].diagonal;
            }
            CasterLimits = limits;
        }

        private void WriteSurfaces(SpriteVolume.Sample[] data, float thickness)
        {
            // Keep the raster boundaries (including holes) directly. The Unity
            // preview and caster both consume texels, not vector paths.
            Transverse = planes.Exists(p => p.wing) ? new bool[data.Length] : null;
            int w = image.W;
            for (int x = image.Left; x <= image.Right; x++)
            {
                float rear = float.PositiveInfinity;
                for (int y = image.First[x]; y <= image.Last[x]; y++)
                {
                    int i = y * w + x, id = owner[i];
                    if (id == 0) { rear = float.PositiveInfinity; continue; }
                    var p = planes[id];
                    ref var s = ref data[i];
                    s.normal = p.normal;
                    s.z = (float)Max(0, p.At(x, y));
                    s.front = y - bottom + s.z;
                    if (Transverse != null) Transverse[i] = p.wing;
                    // Fill the hidden wall volume only within this connected
                    // column. Never extrude a peak across an adjacent slope.
                    rear = Min(rear, s.front);
                    s.back = p.kind == Kind.Wall ? s.front - (s.front - rear) * thickness : s.front;
                    if (y > 0 && owner[i - w] == id) s.back = Min(s.back, data[i - w].front);
                }
            }
        }

        // A narrow flat skyline can be a chimney or a small roof. Require
        // a recessed opening with bright rims before splitting off a stack.
        private void PaintChimneys()
        {
            for (int l = image.Left + 1; l < image.Right; l++)
            {
                int y = image.First[l], r = l;
                while (r < image.Right && image.First[r + 1] == y) r++;
                int size = r - l + 1;
                if (size >= Max(8, width * .04) && size <= width * .16 && y < top + span * .28 &&
                    r < image.Right && Max(image.First[Max(l - 2, image.Left)],
                        image.First[Min(r + 2, image.Right)]) > y + .38 * size)
                    TryChimney(l, r, y, size);
                l = r;
            }
        }

        private void TryChimney(int l, int r, int y, int size)
        {
            if (image.First[l - 1] == y + 1) l--;
            if (image.First[r + 1] == y + 1) r++;
            int mid = (l + r) / 2;
            if (y + 2 * size >= image.H) return;
            static int Light(Color32 c) => (c.r + c.g + c.b) / 3;
            int Band(int row)
            {
                int sum = 0, half = size / 4;
                for (int x = mid - half; x <= mid + half; x++)
                    sum += Light(Pixel(x, row));
                return sum / (2 * half + 1);
            }
            int hole = y + size / 4;
            for (int j = hole + 1; j <= y + size * 2 / 3; j++)
                if (Band(j) < Band(hole)) hole = j;
            int rim = hole + 1;
            for (int j = rim + 1; j <= y + size; j++)
                if (Band(j) > Band(rim)) rim = j;
            int dark = Band(hole);
            if (Min(Band(y + 1), Band(rim)) < dark + 50 ||
                Min(Light(Pixel(l + unit, hole)), Light(Pixel(r - unit, hole))) < dark + 30) return;

            // Rejoin the measured side slope obscured by the stack. A
            // second, lower eave may cross the same columns farther down.
            Face side = null;
            foreach (var f in faces)
            {
                if (Abs(f.slope) < .5 || f.right < l - size || f.left > r + size ||
                    f.At(mid) < rim + 2 * size || f.right - f.left < size / 3) continue;
                if (side == null || f.At(mid) < side.At(mid)) side = f;
            }
            if (side == null) return;

            // Trace the brick palette into the tiles and fit its last row
            // parallel to the underlying eave, ignoring individual mortar gaps.
            static int Bin(Color32 c) => (c.r >> 3) << 10 | (c.g >> 3) << 5 | (c.b >> 3);
            var brick = new HashSet<int>();
            for (int j = rim + 1; j <= rim + size / 2; j++)
            for (int x = l + 1; x < r; x++)
            {
                var c = Pixel(x, j);
                if (Light(c) > dark + 20) brick.Add(Bin(c));
            }
            samples.Clear();
            for (int x = l + 1; x < r; x++)
            {
                int end = rim;
                for (int j = rim + 1; j < Min(image.H, rim + 3 * size) && j - end <= 4 * unit; j++)
                    if (brick.Contains(Bin(Pixel(x, j)))) end = j;
                if (end >= rim + size / 2) samples.Add(Round(end - side.slope * (x - mid)));
            }
            if (samples.Count < size / 2) return;
            int joint = Median(samples);
            int floor = Middle(bases, side.left, side.right);
            double z = floor - side.At(mid);
            if (z <= 0 || joint >= side.At(mid) || joint <= rim + size / 2) return;

            // Across the gap, continue only as far as the skyline remains
            // parallel to the fitted eave. Stop at a neighbouring flat roof.
            int left = Min(l, side.right), right = Max(r, side.left);
            int anchor = Clamp(mid, side.left, side.right);
            double run = side.At(anchor) - image.First[anchor];
            if (anchor > r || anchor < l)
            {
                bool Matches(int x) => Abs(side.At(x) - image.First[x] - run) <= 3 * unit;
                if (anchor > r)
                    while (left > image.Left && Matches(left - 1)) left--;
                else
                    while (right < image.Right && Matches(right + 1)) right++;
            }
            int probe = Clamp(Round(side.At(anchor)) - 3 * unit, 0, image.H - 1);
            int roof = owner[probe * image.W + anchor];
            if (planes[roof].kind != Kind.Side || Sign(planes[roof].normal.x) != Sign(side.slope))
                roof = Plane(Kind.Side, mid, 0, z, -side.slope, 0);
            int shaft = Plane(Kind.Wall, mid, joint, z, 0, -1);
            int cap = Plane(Kind.Trim, mid, rim, z + joint - rim, 0, 0);
            for (int x = left; x <= right; x++)
            {
                Paint(x, image.First[x], side.At(x), roof);
                if (x < l || x > r) continue;
                Paint(x, y, rim, cap);
                Paint(x, rim + 1, joint + side.slope * (x - mid), shaft);
            }
        }

        private void JoinSideStrips()
        {
            // A short continuation of a fitted side can fall below the
            // minimum sheet width. Borrow the adjacent plane only along
            // its measured strip, never across a window or a cutout.
            foreach (var f in faces)
            {
                if (f.pair != null || Abs(f.slope) < .2 || f.right - f.left >= width * .035) continue;
                int dir = Sign(f.slope);
                int adjacent = dir > 0 ? f.left - 1 : f.right + 1;
                if (!faces.Exists(q => q != f && q.track == f.track && q.left <= adjacent &&
                    q.right >= adjacent && Abs(q.slope - f.slope) < .35 && Abs(q.At(adjacent) - f.At(adjacent)) < 3 * unit))
                    continue;
                foreach (var t in f.track)
                {
                    if (t.x < f.left || t.x > f.right) continue;
                    for (int y = t.start; y < t.end; y++)
                    {
                        int i = y * image.W + t.x;
                        if (owner[i] == 0 || planes[owner[i]].kind != Kind.Wall) continue;
                        int id = owner[y * image.W + adjacent];
                        if (planes[id].kind == Kind.Side && Sign(planes[id].normal.x) == dir) owner[i] = id;
                    }
                }
            }
        }

        private void FindSurfaceEdges()
        {
            int w = image.W;
            for (int x = image.Left; x <= image.Right; x++)
            for (int y = image.First[x]; y <= image.Last[x]; y++)
            {
                int i = y * w + x, id = owner[i];
                if (id == 0) continue;
                if (x == 0 || x == w - 1 || y == 0 || y == image.H - 1 ||
                    owner[i - 1] != id || owner[i + 1] != id || owner[i - w] != id || owner[i + w] != id)
                    Edges[i] = planes[id].kind == Kind.Wall ? (byte)1 : (byte)3;
            }
        }
    }
}

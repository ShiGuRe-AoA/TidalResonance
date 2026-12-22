using System;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace TidalResonance.VFX
{
    // One horizontal interval of world depth per covered sprite texel.
    // Distances are source pixels, relative to Root. Positive depth is south.
    internal sealed class SpriteVolume
    {
        internal struct Sample
        {
            internal float z, back, front;
            internal Vector3 normal;
        }

        internal readonly RoofSilhouette Image;
        internal readonly LightShape Shape;
        internal readonly Sample[] Data;
        internal float Peak, MinDepth, MaxDepth;
        internal readonly int[] ContactRows;
        internal readonly int Root;
        internal readonly byte[] RoofEdges;
        internal readonly bool[] Transverse;
        internal readonly int[] SurfaceIds;
        internal readonly RoofTrace.CasterLimit[] CasterLimits;
        private readonly float[] trunkRadii;
        internal readonly string cacheKey;

        internal SpriteVolume(RoofSilhouette image, string key, int root, Sample[] data, int[] contacts,
            byte[] edges, bool[] transverse, RoofTrace.CasterLimit[] limits)
        {
            Image = image;
            Shape = LightShape.Roof;
            cacheKey = key;
            Root = root;
            Data = data;
            ContactRows = contacts;
            RoofEdges = edges;
            Transverse = transverse;
            CasterLimits = limits;
            Measure();
        }

        internal SpriteVolume(RoofSilhouette image, LightShape shape, float depth, float pitch, bool keepFaces = false)
        {
            Image = image;
            Root = image.Root;
            Shape = shape;
            Data = new Sample[image.W * image.H];
            if (shape == LightShape.Roof)
            {
                var trace = new RoofTrace(image);
                trace.Build(Data, depth, pitch);
                if (keepFaces) SurfaceIds = trace.SurfaceIds;
                CasterLimits = trace.CasterLimits;
                Root = trace.Root;
                ContactRows = trace.Contacts;
                RoofEdges = trace.Edges;
                Transverse = trace.Transverse;
            }
            else if (shape == LightShape.Fixture || shape == LightShape.Openwork)
            {
                Fixture(shape == LightShape.Openwork ? depth * .55f : depth);
                Normals();
            }
            else if (shape == LightShape.Low || shape == LightShape.Deck)
            {
                // Keep the top of a deck continuous across cell boundaries.
                // Low props have an upright front and a receding top.
                for (int i = 0; i < Data.Length; i++)
                {
                    if (!image.Has(i)) continue;
                    int rise = Root - i / image.W;
                    float z = shape == LightShape.Deck ? image.H * .18f :
                        Clamp(rise, 0, image.Span * .62f);
                    Data[i].z = z;
                    Data[i].front = z - rise + .5f;
                    Data[i].back = z - rise - .5f;
                    Data[i].normal = rise < z + .5f && shape != LightShape.Deck
                        ? Vector3.down : Vector3.forward;
                }
            }
            else
            {
                if (shape == LightShape.Tree) trunkRadii = TraceTrunk(image);
                var distance = Rounded(depth);
                if (shape == LightShape.Tree) TreeNormals(distance, depth);
                else
                {
                    Normals();
                    if (shape == LightShape.Rock) RockFaces();
                }
            }
            Measure();
        }

        private void Measure()
        {
            foreach (var s in Data)
            {
                Peak = Max(Peak, s.z);
                MinDepth = Min(MinDepth, s.back);
                MaxDepth = Max(MaxDepth, s.front);
            }
        }

        // Shading only. Keep detail out of the volume sampled by the shadow caster.
        private volatile Vector2[] buildingSlopes;

        internal Vector2[] BuildingSlopes()
        {
            if (Shape != LightShape.Roof) return null;
            if (buildingSlopes != null) return buildingSlopes;

            int w = Image.W, h = Image.H;
            var tones = new float[Data.Length];
            var relief = new float[Data.Length];
            var slopes = new Vector2[Data.Length];

            // Record continuous runs once. Each bit allows sampling one pixel
            // in BOTH directions, without crossing the silhouette or a fold.
            const byte across = 1, along = 2;
            var runs = new byte[Data.Length];
            bool SameFace(int i, int j)
            {
                ref var a = ref Data[i];
                ref var b = ref Data[j];
                return Image.Has(j) && Math.Abs(a.front - b.front) < 2 &&
                    a.normal.x * b.normal.x + a.normal.y * b.normal.y + a.normal.z * b.normal.z > .98f;
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!Image.Has(i)) continue;
                Color32 c = Image.Pixels[i];
                tones[i] = (c.r + 2 * c.g + c.b) * .25f;
                if (x > 0 && x + 1 < w && SameFace(i, i - 1) && SameFace(i, i + 1)) runs[i] |= across;
                if (y > 0 && y + 1 < h && SameFace(i, i - w) && SameFace(i, i + w)) runs[i] |= along;
            }

            // A narrow groove or raised rim contrasts with both neighbours.
            // Ignore one-sided colour changes and give wider features less weight.
            float Ridge(int i, int step, byte axis)
            {
                float best = 0;
                int l = i, r = i;
                for (int k = 0; k < 3 && (runs[l] & runs[r] & axis) != 0; k++)
                {
                    l -= step;
                    r += step;
                    float a = tones[i] - tones[l], b = tones[i] - tones[r];
                    if (a * b <= 0) continue;
                    float d = (Math.Abs(a) < Math.Abs(b) ? a : b) * (1 - .2f * k);
                    if (Math.Abs(d) > Math.Abs(best)) best = d;
                }
                return best;
            }
            for (int i = 0; i < Data.Length; i++)
            {
                if (runs[i] == 0) continue;
                float u = Ridge(i, 1, across), v = Ridge(i, w, along);
                float d = Math.Abs(u) > Math.Abs(v) ? u : v;
                // Tile seams often have much less contrast than window frames.
                // Lift faint ridges on upward-facing planes, keeping the same
                // peak response and leaving near-vertical walls unchanged.
                float contrast = Math.Abs(d);
                if (Data[i].normal.z > .2f)
                {
                    float t = InverseLerp(2, 48, contrast);
                    relief[i] = Sign(d) * (3 * t / (1 + 2 * t));
                }
                else relief[i] = Sign(d) * InverseLerp(4, 48, contrast);
            }

            // Masked Sobel, positive Y points up. Bound the perturbation even
            // on black window trim against a bright wall.
            for (int i = 0; i < Data.Length; i++)
            {
                if (runs[i] != (across | along)) continue;
                float dx = 0, dy = 0;
                for (int k = -1; k <= 1; k++)
                {
                    int row = i + k * w, col = i + k;
                    float weight = k == 0 ? 2 : 1;
                    if ((runs[row] & across) != 0) dx += weight * (relief[row - 1] - relief[row + 1]);
                    if ((runs[col] & along) != 0) dy += weight * (relief[col + w] - relief[col - w]);
                }
                slopes[i] = Vector2.ClampMagnitude(new Vector2(dx, dy) * .125f, .45f);
            }
            return buildingSlopes = slopes;
        }

        // Exact squared Euclidean distance transform. The extra transparent
        // border also handles sprites that touch all four edges.
        private float[] Distance(bool splitLeaves = false)
        {
            int w = Image.W + 2, h = Image.H + 2, size = Max(w, h);
            var d = new float[w * h];
            var row = new float[size];
            var sites = new int[size];
            var cuts = new float[size + 1];
            for (int i = 0; i < Data.Length; i++)
                if (Image.Has(i) && (!splitLeaves || (IsFoliage(i) && !LeafBoundary(i))))
                    d[(i / Image.W + 1) * w + i % Image.W + 1] = 1e7f;
            void Sweep(int first, int stride, int n)
            {
                for (int j = 0; j < n; j++) row[j] = d[first + stride * j];
                int k = 0;
                sites[0] = 0; cuts[0] = float.NegativeInfinity; cuts[1] = float.PositiveInfinity;
                for (int q = 1; q < n; q++)
                {
                    float split;
                    while (true)
                    {
                        int v = sites[k];
                        split = (row[q] + q * q - row[v] - v * v) / (2 * (q - v));
                        if (split > cuts[k]) break;
                        k--;
                    }
                    sites[++k] = q; cuts[k] = split; cuts[k + 1] = float.PositiveInfinity;
                }
                k = 0;
                for (int q = 0; q < n; q++)
                {
                    while (cuts[k + 1] < q) k++;
                    int v = sites[k];
                    d[first + q * stride] = (q - v) * (q - v) + row[v];
                }
            }
            for (int y = 0; y < h; y++) Sweep(y * w, 1, w);
            for (int x = 0; x < w; x++) Sweep(x, w, h);
            for (int i = 0; i < Data.Length; i++) d[i] = Sqrt(d[(i / Image.W + 1) * w + i % Image.W + 1]);
            return d;
        }

        // The crown boundary only limits the search. Hanging leaves below it
        // are not ground supports. Follow opaque runs upwards from the foot,
        // allowing diagonal contact but never crossing a gap within a row.
        private static float[] TraceTrunk(RoofSilhouette a)
        {
            int first = a.Crown + 1;
            var radii = new float[(a.H - first) * a.W];
            for (int y = a.H - 1; y >= first; y--)
            {
                int row = (y - first) * a.W;
                for (int x = a.RowLeft[y]; x <= a.RowRight[y]; x++)
                {
                    if (!a.Has(y * a.W + x)) continue;
                    int left = x;
                    while (x < a.RowRight[y] && a.Has(y * a.W + x + 1)) x++;
                    bool grounded = y >= a.Root;
                    if (!grounded)
                    {
                        for (int u = Max(0, left - 1); u <= Min(a.W - 1, x + 1); u++)
                            if (radii[row + a.W + u] > 0) { grounded = true; break; }
                    }
                    if (!grounded) continue;
                    for (int u = left; u <= x; u++)
                        radii[row + u] = Sqrt((u - left + .5f) * (x - u + .5f));
                }
            }
            return radii;
        }

        private float TrunkRadius(int index)
        {
            int offset = index - (Image.Crown + 1) * Image.W;
            return offset < 0 ? 0 : trunkRadii[offset];
        }

        internal bool IsFoliage(int index) => trunkRadii != null && TrunkRadius(index) == 0;

        // The root is a texel centre, not the bottom edge of the sprite bounds.
        internal float GroundY(Bounds bounds) =>
            bounds.max.y - (Root + .5f) * (bounds.size.y / Image.H);

        internal bool TryFixtureHeight(Bounds bounds, float emitterY, float gain, float lift,
            out float groundY, out float height)
        {
            // Fixture() stores z = Root - row. Evaluate that continuous height
            // even inside a transparent bulb. Scaling Z must not move the foot.
            float root = GroundY(bounds);
            groundY = root - lift;
            height = (emitterY - root) * gain + lift;
            return Shape == LightShape.Fixture && Root > Image.Top && height > 0;
        }

        // Source pixels above the root. Allow for uneven feet and the rounded
        // edges of the base without using the light radius or screen resolution.
        internal float FixtureFootBand => Max(1f, Image.Span * .04f);

        // A hanging fixture shares one ground reference across its entire
        // silhouette. Thickness changes the cross section, never the arm height.
        private void Fixture(float depth)
        {
            var distance = Distance();
            for (int i = 0; i < Data.Length; i++)
            {
                if (!Image.Has(i)) continue;
                float radius = Max(.5f, (distance[i] - .5f) * depth);
                Data[i].z = Max(0, Root - i / Image.W);
                Data[i].front = radius;
                Data[i].back = -radius;
            }
        }

        // A second solid run uses the spare canopy interval in a moving cell.
        // Negative G tags a solid and encodes its underside, including zero.
        internal static void AddFixtureSample(ref Color cell, ref Vector2 owners, int id,
            float low, float high, float pixel)
        {
            if (cell.r == 0)
            {
                cell.r = high;
                cell.a = low;
                owners.x = id;
                return;
            }
            if (owners.x == id && high + .25f * pixel < cell.a &&
                (cell.b == 0 || (cell.g < 0 && owners.y == id)))
            {
                // If there are more than two runs, keep the widest gap.
                if (cell.b == 0 || -1 - cell.g - high > cell.a - cell.b)
                {
                    if (cell.b > 0) cell.a = -1 - cell.g;
                    cell.b = high;
                    owners.y = id;
                }
                cell.g = -1 - low;
                return;
            }
            cell.a = Mathf.Min(cell.a, low);
            if (high <= cell.r) return;
            cell.r = high;
            owners.x = id;
        }

        private float[] Rounded(float depth)
        {
            var a = Image;
            var d = Distance();
            float peak = 1;
            for (int i = 0; i < Data.Length; i++) peak = Max(peak, d[i]);
            int window = Max(1, RoundToInt(a.Span * .035f)), radius = Max(1, RoundToInt(a.Width * .14f));
            var smooth = new float[a.W];
            for (int x = a.Left; x <= a.Right; x++)
            {
                if (Shape != LightShape.Rock) continue;
                float sum = 0, weight = 0;
                for (int j = Max(0, x - radius); j <= Min(a.W - 1, x + radius); j++)
                {
                    if (a.Last[j] < 0) continue;
                    float k = radius + 1 - Abs(x - j);
                    sum += k * a.Last[j]; weight += k;
                }
                smooth[x] = sum / Max(1, weight);
            }
            for (int y = a.Top; y < a.H; y++)
            {
                if (a.RowRight[y] < 0) continue;
                float center = 0, width = 0, total = 0;
                for (int j = Max(a.Top, y - window); j <= Min(a.Root, y + window); j++)
                {
                    if (a.RowRight[j] < 0 || (y > a.Crown) != (j > a.Crown)) continue;
                    float k = window + 1 - Abs(y - j);
                    center += (a.RowLeft[j] + a.RowRight[j]) * .5f * k;
                    width += (a.RowRight[j] - a.RowLeft[j] + 1) * .5f * k;
                    total += k;
                }
                center /= Max(1, total); width /= Max(1, total);
                for (int x = a.RowLeft[y]; x <= a.RowRight[y]; x++)
                {
                    int i = y * a.W + x;
                    if (!a.Has(i)) continue;
                    ref Sample s = ref Data[i];
                    if (Shape == LightShape.Rock)
                    {
                        float rise = Max(0, a.Last[x] - y);
                        float t = Clamp01(rise / Max(1, (a.Last[x] - a.First[x]) * .65f));
                        float bend = Clamp((smooth[x] - a.Last[x]) * SmoothStep(0, 1, t), -rise * .18f, rise * .18f);
                        float full = Max(1, smooth[x] - a.First[x]);
                        float v = Clamp01((rise + bend) / full), size = full * .36f * depth;
                        float run = size * v * (1 - .52f * Clamp01((d[i] - 1) / Max(1, peak - 1)));
                        float local = a.Last[x] - a.Root + bend;
                        s.front = local - run;
                        s.back = local - size * (1 + Sqrt(1 - v * v));
                        s.z = Max(0, rise + bend - run);
                    }
                    else
                    {
                        float rise = Max(0, a.Root - y);
                        float size = Min(d[i], a.Width * .12f);
                        if (Shape == LightShape.Tree)
                        {
                            float section = Sqrt(Max(0, width * width - (x - center) * (x - center)));
                            float trunk = TrunkRadius(i);
                            size = trunk > 0 ? trunk : Min(section * .38f + d[i] * .65f, a.Width * .31f);
                        }
                        size *= depth;
                        s.front = size * Clamp01(rise / Max(1, a.Span * .18f));
                        s.back = -size;
                        s.z = rise + s.front;
                    }
                }
            }
            return d;
        }

        private static bool SameLeafColour(Color32 a, Color32 b)
        {
            int r = a.r - b.r, g = a.g - b.g, blue = a.b - b.b;
            return r * r + g * g + blue * blue < 48 * 48;
        }

        // Colour changes can separate touching leaf clusters. Use contrast
        // only: the direction of painted light must not set the new normals.
        private bool LeafBoundary(int i)
        {
            var a = Image;
            Color32 c = a.Pixels[i];
            bool Edge(int j)
            {
                if (!a.Has(j)) return false;
                return !SameLeafColour(c, a.Pixels[j]);
            }
            int x = i % a.W;
            return (x > 0 && Edge(i - 1)) || (x + 1 < a.W && Edge(i + 1)) ||
                   (i >= a.W && Edge(i - a.W)) || (i + a.W < Data.Length && Edge(i + a.W));
        }

        // Find the interiors of broad colour regions, still favouring the
        // silhouette when small colour variations fragment the foliage.
        private bool TryLeafRelief(float[] distance, float[] temp, int radius)
        {
            var a = Image;
            int w = a.W, h = a.H;
            var peaks = Distance(splitLeaves: true);
            for (int i = 0; i < Data.Length; i++)
                peaks[i] = Lerp(Min(distance[i], 3 * radius), peaks[i], .65f);
            Smooth(peaks, temp, Max(1, radius / 2));

            // A local maximum anchors a convex leaf cluster. Suppress close
            // peaks and break ties in scan order for flat-topped regions.
            var centers = new List<int>();
            for (int i = 0; i < Data.Length; i++)
            {
                if (distance[i] < radius || peaks[i] < radius * .65f) continue;
                int x = i % w;
                bool highest = true;
                for (int row = Max(0, i / w - 1); highest && row <= Min(h - 1, i / w + 1); row++)
                for (int col = Max(0, x - 1); col <= Min(w - 1, x + 1); col++)
                {
                    int j = row * w + col;
                    if (peaks[j] > peaks[i] || (peaks[j] == peaks[i] && j < i)) highest = false;
                }
                if (highest) centers.Add(i);
            }
            if (centers.Count < 2) return false;
            centers.Sort((i, j) => peaks[i] == peaks[j] ? i.CompareTo(j) : peaks[j].CompareTo(peaks[i]));
            // Build the upper envelope of the leaf domes in the blur scratch buffer.
            Array.Clear(temp, 0, temp.Length);
            int clusters = 0;
            foreach (int i in centers)
            {
                if (temp[i] > 0) continue;
                clusters++;
                int cx = i % w, cy = i / w;
                float r = Clamp(peaks[i] * 1.6f + radius, radius * 2, radius * 4);
                int reach = CeilToInt(r);
                for (int y = Max(0, cy - reach); y <= Min(h - 1, cy + reach); y++)
                for (int x = Max(0, cx - reach); x <= Min(w - 1, cx + reach); x++)
                {
                    int j = y * w + x;
                    float d2 = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                    temp[j] = Max(temp[j], r - d2 / r);
                }
            }
            if (clusters < 2) return false;
            for (int i = 0; i < Data.Length; i++)
                distance[i] = Lerp(distance[i], .8f * temp[i], .65f);
            return true;
        }

        private void Smooth(float[] distance, float[] temp, int radius)
        {
            int w = Image.W, h = Image.H;
            // Two separable box passes approximate a tent, with transparent
            // padding at sprite borders. Only the original mask is rendered.
            void Blur(float[] src, float[] dst, bool horizontal)
            {
                int count = horizontal ? h : w, length = horizontal ? w : h;
                int stride = horizontal ? 1 : w, step = horizontal ? w : 1;
                for (int line = 0; line < count; line++)
                {
                    int start = line * step;
                    float sum = 0;
                    for (int j = -radius; j < length; j++)
                    {
                        if (j + radius < length) sum += src[start + (j + radius) * stride];
                        if (j > radius) sum -= src[start + (j - radius - 1) * stride];
                        if (j >= 0) dst[start + j * stride] = sum / (2 * radius + 1);
                    }
                }
            }
            for (int pass = 0; pass < 2; pass++)
            {
                Blur(distance, temp, true);
                Blur(temp, distance, false);
            }
        }

        // Keep the unfiltered volume for casting. For shading, smooth the
        // distance ridges between leaf gaps before taking their gradient.
        private void TreeNormals(float[] distance, float depth)
        {
            var a = Image;
            int w = a.W, h = a.H;
            float rx = a.Width * .5f, ry = Max(1, a.Crown - a.Top + 1) * .5f;
            float cx = (a.Left + a.Right) * .5f, cy = (a.Top + a.Crown) * .5f;
            int radius = Clamp(RoundToInt(Min(rx, ry) * .07f), 1, 12);
            var temp = new float[Data.Length];
            for (int i = (a.Crown + 1) * w; i < Data.Length; i++)
                if (!IsFoliage(i)) distance[i] = 0;

            // Keep the original smooth crown for tiny or indistinct silhouettes.
            bool clustered = radius >= 2 && depth > 0 && TryLeafRelief(distance, temp, radius);
            Smooth(distance, temp, clustered ? Max(2, radius - 1) : radius);

            // Reuse the blur scratch buffer for leaf membership. Tiny sprites
            // keep their smooth normals instead of acquiring single-pixel noise.
            bool facets = radius >= 2 && depth > 0;
            if (facets) Array.Clear(temp, 0, temp.Length);
            int[] patch = facets ? new int[12] : null;

            // A flat sprite faces south. Tilt towards the sky as the crown gains depth.
            float tilt = .6f * Clamp01(depth / .85f);
            float facing = Sqrt(1 - tilt * tilt);
            for (int i = 0; i < Data.Length; i++)
            {
                if (!a.Has(i)) continue;
                int x = i % w;
                if (!IsFoliage(i))
                {
                    float l = x > 0 ? TrunkRadius(i - 1) : 0;
                    float r = x + 1 < w ? TrunkRadius(i + 1) : 0;
                    Data[i].normal = new Vector3((l - r) * .5f * depth, -1, 0).normalized;
                    continue;
                }

                if (facets && temp[i] != 0) continue;

                // Stable in source coordinates, independent of camera and clock.
                uint hash = unchecked((uint)i * 2654435761u);
                hash ^= hash >> 16;
                int count = facets ? GatherLeaf(i, patch, temp, 5 + (int)(hash & 7)) : 1;
                float side = 0, up = 0, dx = 0, dy = 0;
                for (int k = 0; k < count; k++)
                {
                    int j = facets ? patch[k] : i;
                    int col = j % w, row = j / w;
                    side += (col - cx) / rx;
                    up += (cy - row) / ry;
                    dx += distance[col > 0 ? j - 1 : j] - distance[col + 1 < w ? j + 1 : j];
                    dy += distance[row + 1 < h ? j + w : j] - distance[row > 0 ? j - w : j];
                }

                // Retain the outward cluster slope, then fan each connected
                // colour patch in a different direction within that hemisphere.
                float slope = facets ? .40f : .65f;
                side = (side + slope * dx) / count;
                up = (up + slope * dy) / count;
                if (count > 1)
                {
                    float spread = .26f * Min(1f, count / 4f);
                    side += spread * (((hash >> 8) & 255) / 127.5f - 1);
                    up += spread * ((hash >> 24) / 127.5f - 1);
                }
                side *= depth;
                up *= depth;
                Vector3 normal = new Vector3(side, tilt * up - facing, facing * up + tilt).normalized;
                for (int k = 0; k < count; k++) Data[facets ? patch[k] : i].normal = normal;
            }
        }

        // Bounded flood fill prevents a flat palette region becoming one large
        // face. Do not bridge transparent gaps, trunk pixels or colour edges.
        private int GatherLeaf(int seed, int[] patch, float[] visited, int limit)
        {
            int w = Image.W, count = 1;
            patch[0] = seed;
            visited[seed] = 1;
            void Add(int j)
            {
                if (count >= limit || visited[j] != 0 || !Image.Has(j) || !IsFoliage(j) ||
                    !SameLeafColour(Image.Pixels[seed], Image.Pixels[j])) return;
                visited[j] = 1;
                patch[count++] = j;
            }
            for (int k = 0; k < count && count < limit; k++)
            {
                int j = patch[k];
                if (j % w > 0) Add(j - 1);
                if (j % w + 1 < w) Add(j + 1);
                if (j >= w) Add(j - w);
                if (j + w < visited.Length) Add(j + w);
            }
            return count;
        }

        private void Normals()
        {
            int w = Image.W;
            for (int i = 0; i < Data.Length; i++)
            {
                if (!Image.Has(i)) continue;
                float dx = 0, dy = 0, zx = 0, zy = 0, wx = 0, wy = 0;
                for (int v = -1; v <= 1; v++)
                for (int u = -1; u <= 1; u++)
                {
                    int j = i + v * w + u, x = i % w + u;
                    if ((uint)x >= w || (uint)j >= Data.Length || !Image.Has(j)) continue;
                    if (u < 1 && x + 1 < w && Image.Has(j + 1))
                    {
                        float k = v == 0 ? 2 : 1;
                        dx += k * (Data[j + 1].front - Data[j].front);
                        zx += k * (Data[j + 1].z - Data[j].z);
                        wx += k;
                    }
                    if (v < 1 && j + w < Data.Length && Image.Has(j + w))
                    {
                        float k = u == 0 ? 2 : 1;
                        dy += k * (Data[j + w].front - Data[j].front);
                        zy += k * (Data[j + w].z - Data[j].z);
                        wy += k;
                    }
                }
                dx /= Max(1, wx); zx /= Max(1, wx); dy /= Max(1, wy); zy /= Max(1, wy);
                var n = new Vector3(zy * dx - dy * zx, zy, dy);
                Data[i].normal = n.sqrMagnitude < 1e-10f ? Vector3.down : n.normalized;
            }
        }

        private void RockFaces()
        {
            float sum = 0, square = 0, count = 0;
            var raw = new Vector3[Data.Length];
            float Tone(Color32 c) => (c.r + 2 * c.g + c.b) * .25f;
            for (int i = 0; i < Data.Length; i++)
            {
                if (!Image.Has(i)) continue;
                raw[i] = Data[i].normal;
                float t = Tone(Image.Pixels[i]);
                sum += t; square += t * t; count++;
            }
            float mean = sum / count, range = Max(28, Sqrt(Max(0, square / count - mean * mean)));
            for (int i = 0; i < Data.Length; i++)
            {
                if (!Image.Has(i)) continue;
                Vector3 n = default;
                int samples = 0;
                for (int v = -2; v <= 2; v++)
                for (int u = -2; u <= 2; u++)
                {
                    int j = i + u + v * Image.W;
                    if ((uint)(i % Image.W + u) >= Image.W || (uint)j >= Data.Length || !Image.Has(j)) continue;
                    n += raw[j]; samples++;
                }
                float top = Clamp01((Tone(Image.Pixels[i]) - mean) / range);
                n.x *= 1 - .65f * top;
                n.y *= 1 - top;
                n.z = Lerp(n.z, samples, top);
                Data[i].normal = n.sqrMagnitude < 1e-10f ? Vector3.down : n.normalized;
            }
        }
    }
}

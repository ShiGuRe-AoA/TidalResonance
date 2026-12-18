using System;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace TidalResonance.Editor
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
        internal readonly StructureLines Lines;
        internal readonly Sample[] Data;
        internal float Peak, MinDepth, MaxDepth;
        internal readonly int[] ContactRows;
        internal readonly int Root;
        internal readonly byte[] RoofEdges;
        internal readonly bool[] Transverse;
        internal readonly int[] SurfaceIds;
        internal readonly RoofTrace.CasterLimit[] CasterLimits;
        private readonly float[] trunkRadii;

        internal static SpriteVolume Create(RoofSilhouette image, LightShape shape, StructureLines saved,
            float depth, float pitch, bool keepFaces = false)
        {
            if (saved != null && saved.shape == shape && (shape != LightShape.Roof || LightStructure.UseSavedRoofs))
                return new SpriteVolume(image, saved, depth, pitch);

            var lines = new StructureLines { shape = shape };
            if (shape != LightShape.Roof)
            {
                float contact = (image.Root + .5f) / image.H;
                lines.ground.Add(new Vector2(0, contact));
                lines.ground.Add(new Vector2(1, contact));
            }
            return new SpriteVolume(image, lines, depth, pitch, shape == LightShape.Roof, keepFaces);
        }

        private SpriteVolume(RoofSilhouette image, StructureLines lines, float depth, float pitch,
            bool autoRoof = false, bool keepFaces = false)
        {
            Image = image;
            Root = image.Root;
            Lines = lines;
            Data = new Sample[image.W * image.H];
            depth *= lines.thickness;
            if (autoRoof)
            {
                var trace = new RoofTrace(image);
                trace.Build(Data, depth, pitch, LightStructure.UseSurfaces);
                if (keepFaces) SurfaceIds = trace.SurfaceIds;
                CasterLimits = trace.CasterLimits;
                Root = trace.Root;
                ContactRows = trace.Contacts;
                RoofEdges = trace.Edges;
                Transverse = trace.Transverse;
            }
            else if (lines.shape == LightShape.Roof)
            {
                ContactRows = FindContacts(image);
                Building(depth, pitch);
                if (lines.levels != null && lines.levels.Count > 0) ApplyLevels();
            }
            else
            {
                if (lines.shape == LightShape.Tree) trunkRadii = TraceTrunk(image);
                var distance = Rounded(depth);
                if (lines.shape == LightShape.Tree) TreeNormals(distance, depth);
                else
                {
                    Normals();
                    if (lines.shape == LightShape.Rock) RockFaces();
                }
            }
            foreach (var s in Data)
            {
                Peak = Max(Peak, s.z);
                MinDepth = Min(MinDepth, s.back);
                MaxDepth = Max(MaxDepth, s.front);
            }
        }

        // Shading only. Keep detail out of the volume sampled by the shadow caster.
        private Vector2[] buildingSlopes;

        internal Vector2[] BuildingSlopes()
        {
            if (Lines.shape != LightShape.Roof) return null;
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

        private struct Plane
        {
            internal float far, eave, top, setback, depth, slope, rise;
        }

        // A contact is a sustained part of the lower silhouette. A roof can
        // extend past the walls, and a doorstep can sit in front of them.
        // Keep individual source rows for the latter, never bridge open air.
        private static int[] FindContacts(RoofSilhouette a)
        {
            var rows = new int[a.W];
            Array.Fill(rows, -1);
            int minWidth = Max(1, RoundToInt(a.Width * .015f));
            int start = a.Left;
            int limit = a.Root - Max(1, RoundToInt(a.Span * .2f));
            for (int x = a.Left; x <= a.Right + 1; x++)
            {
                if (x <= a.Right && a.Last[x] >= limit && a.Last[x] >= 0 && a.Last[x] <= a.Root) continue;
                if (x - start >= minWidth) Array.Copy(a.Last, start, rows, start, x - start);
                start = x + 1;
            }
            return rows;
        }

        private void Building(float thickness, float pitch)
        {
            var a = Image;
            // Ignore narrow overhangs when locating the wall plane. Steps
            // at doors only change the bottom of the wall.
            var floors = new List<int>();
            for (int x = a.Left; x <= a.Right; x++) if (ContactRows[x] >= 0) floors.Add(ContactRows[x]);
            floors.Sort();
            int facade = floors.Count == 0 ? a.Root : floors[floors.Count / 2];
            var planes = new List<Plane>();
            bool transverse = Lines.roofs.Exists(b => b.rise > 0);
            bool sharedBase = transverse && Lines.roofs[0].setback > 0;
            var depths = new float[Lines.roofs.Count];
            var faces = new int[depths.Length];
            for (int k = 0; k < depths.Length; k++)
            {
                var b = Lines.roofs[k];
                floors.Clear();
                foreach (var v in b.knots) depths[k] = Max(depths[k], (v.z - v.y) * a.H);
                for (int x = a.Left; x <= a.Right; x++)
                    if (ContactRows[x] >= 0 && b.Sample((x + .5f) / a.W, out _, out _, out _)) floors.Add(ContactRows[x]);
                floors.Sort();
                faces[k] = floors.Count == 0 || sharedBase || b.setback > 0 || b.rise > 0
                    ? facade : floors[floors.Count / 2];
            }
            for (int x = a.Left; x <= a.Right; x++)
            {
                if (a.Last[x] < 0) continue;
                float u = (x + .5f) / a.W;
                float offset = Lines.ground.Count == 0 ? 0 : Lines.Contact(u) * a.H - .5f - a.Root;
                planes.Clear();
                float face = facade + offset, nearest = -1;
                for (int k = 0; k < depths.Length; k++)
                {
                    var b = Lines.roofs[k];
                    if (!b.Sample(u, out float far, out float eave, out float slope)) continue;
                    float setback = b.setback * a.H;
                    if (eave > nearest) { nearest = eave; face = faces[k] + offset; }
                    float bias = 0, gradient = 0;
                    if (b.peak > 0 && b.peak < b.knots.Count - 1)
                    {
                        float center = b.knots[b.peak].x;
                        float edge = u < center ? b.knots[0].x : b.knots[b.knots.Count - 1].x;
                        float rise = (pitch - .3f) * a.Span * .25f;
                        bias = rise * InverseLerp(edge, center, u);
                        gradient = rise / ((center - edge) * a.W);
                    }
                    planes.Add(new Plane {
                        far = far * a.H, eave = eave * a.H, setback = setback, depth = depths[k],
                        top = Max(0, faces[k] + offset - setback - eave * a.H + bias),
                        slope = slope * a.H / a.W - gradient,
                        rise = b.rise * a.H
                    });
                }
                // A gable can overlap the main slope above its eave.
                // Cross roofs are authored back-to-front, unlike stacked gables.
                if (!transverse) planes.Sort((p, q) => p.eave.CompareTo(q.eave));
                // The old two-point ground line is an offset reference. Never
                // lower an unsupported eave to its last visible texel.
                float step = ContactRows[x] < 0 ? 0 : ContactRows[x] + offset - face;
                for (int y = a.First[x]; y <= a.Last[x]; y++)
                {
                    int i = y * a.W + x;
                    if (!a.Has(i)) continue;
                    ref Sample s = ref Data[i];
                    int j = 0;
                    while (j + 1 < planes.Count && y >= planes[j + 1].far) j++;
                    var roof = planes.Count > 0 ? planes[j] : new Plane { far = a.First[x], eave = a.First[x], top = Max(0, face - a.First[x]) };
                    bool bottom = j + 1 >= planes.Count;
                    float ledge = bottom && step != 0 ? step * Clamp01(1 - (face + step - y) / (1.5f * Abs(step))) : 0;
                    if (transverse && planes.Count > 0)
                    {
                        // Keep the wall foot fixed when the ridge pitch changes.
                        float floorRow = bottom && ContactRows[x] >= 0 ? face + ledge : roof.eave + roof.top;
                        ProjectFacade(ref s, roof, y, a.Root, floorRow, thickness, pitch);
                        continue;
                    }
                    float origin = face - a.Root - roof.setback * thickness;
                    s.front = origin + ledge - Max(0, roof.eave - y) * thickness;
                    s.back = Min(s.front, origin - roof.depth * thickness);
                    if (y < roof.eave)
                    {
                        s.z = roof.top;
                        s.normal = new Vector3(roof.slope, 0, 1).normalized;
                    }
                    else
                    {
                        float floor = bottom ? face + ledge : planes[j + 1].far;
                        s.z = Lerp(roof.top, bottom ? 0 : planes[j + 1].top, InverseLerp(roof.eave, floor, y));
                        s.normal = Vector3.down;
                    }
                }
            }
        }

        private static void ProjectFacade(ref Sample s, Plane roof, int y, int root,
            float floorRow, float thickness, float pitch)
        {
            // Recover the visible surface from y = root + front - z. The
            // hidden thickness can then change without moving a window or wall.
            float run = Max(1, roof.eave - roof.far);
            float rise = Clamp(roof.rise + (pitch - .3f) * run, 0, run * .95f);
            float slope = roof.rise > 0 ? rise / run : 0;
            float eaveDepth = roof.eave + roof.top - root;
            if (y >= roof.eave)
            {
                s.z = y >= floorRow ? 0 : Lerp(roof.top, 0, InverseLerp(roof.eave, floorRow, y));
                s.normal = Vector3.down;
            }
            else if (roof.rise > 0)
            {
                // Front and rear pitches meet at the detected ridge.
                float side = y < roof.far ? -1 : 1;
                s.z = Max(0, roof.top + rise - Abs(y - roof.far) * slope);
                s.normal = new Vector3(0, -side * slope, 1 - side * slope).normalized;
            }
            else
            {
                s.z = roof.top;
                s.normal = new Vector3(roof.slope, 0, 1).normalized;
            }
            s.front = y - root + s.z;
            s.back = Min(s.front, eaveDepth - roof.depth * thickness);
        }

        // In the oblique projection, row = root + depth - height.
        // Store both corrections so varying the estimated roof thickness
        // cannot move a hand-placed point away from its specified level.
        private readonly struct Pin
        {
            internal readonly int row;
            internal readonly float dz, depth;
            internal Pin(int row, float dz = 0, float depth = 0)
            {
                this.row = row;
                this.dz = dz;
                this.depth = depth;
            }
        }

        private void ApplyLevels()
        {
            var a = Image;
            var pins = new List<Pin>();
            var changed = new bool[Data.Length];
            for (int x = a.Left; x <= a.Right; x++)
            {
                float u = (x + .5f) / a.W;
                pins.Clear();
                foreach (var group in Lines.levels)
                foreach (var segment in group.segments)
                {
                    if (!segment.Covers(u)) continue;
                    int y = segment.Row(a.H), i = y * a.W + x;
                    if (!a.Has(i) || y >= a.Last[x]) continue;
                    float z = group.height * a.H;
                    pins.Add(new Pin(y, z - Data[i].z, y - a.Root + z - Data[i].front));
                }
                if (pins.Count == 0) continue;
                pins.Sort((p, q) => p.row.CompareTo(q.row));

                // Preserve unrelated roofs above the edited facade and the
                // existing contact below it. If the line crosses a roof, move
                // the slope as a unit instead of adding a single bright stripe.
                int first = pins[0].row;
                int roofStart = first;
                int fixedRow = a.First[x];
                foreach (var roof in Lines.roofs)
                {
                    if (!roof.Sample(u, out float far, out float eave, out _)) continue;
                    int start = FloorToInt(far * a.H), end = CeilToInt(eave * a.H);
                    if (start <= first && first < end) roofStart = Min(roofStart, start);
                    if (end < first) fixedRow = Max(fixedRow, end);
                }
                var pin = pins[0];
                if (fixedRow >= roofStart) fixedRow = a.First[x] - 1;
                if (roofStart < first) pins.Insert(0, new Pin(roofStart, pin.dz, pin.depth));
                if (fixedRow >= a.First[x] && fixedRow < roofStart) pins.Insert(0, new Pin(fixedRow));
                pins.Add(new Pin(a.Last[x]));
                int next = 1;
                for (int y = Max(a.First[x], pins[0].row); y < a.Last[x]; y++)
                {
                    int i = y * a.W + x;
                    if (!a.Has(i)) continue;
                    while (next + 1 < pins.Count && pins[next].row < y) next++;
                    var p = pins[next - 1];
                    var q = pins[next];
                    float t = InverseLerp(p.row, q.row, y);
                    float dz = Lerp(p.dz, q.dz, t), depth = Lerp(p.depth, q.depth, t);
                    if (Abs(dz) + Abs(depth) < .00001f) continue;
                    ref Sample s = ref Data[i];
                    s.z = Max(0, s.z + dz);
                    s.front += depth;
                    s.back += depth;
                    changed[i] = true;
                }
            }
            Normals(changed);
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

        private float[] Rounded(float depth)
        {
            var a = Image;
            var d = Distance();
            float peak = 1;
            for (int i = 0; i < Data.Length; i++) peak = Max(peak, d[i]);
            int window = Max(1, RoundToInt(a.Span * .035f)), radius = Max(1, RoundToInt(a.Width * .14f));
            var smooth = new float[a.W];
            var ground = new float[a.W];
            for (int x = a.Left; x <= a.Right; x++)
            {
                ground[x] = Lines.Contact((x + .5f) / a.W) * a.H - .5f;
                if (Lines.shape != LightShape.Rock) continue;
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
                    float delta = ground[x] - a.Root;
                    if (Lines.shape == LightShape.Rock)
                    {
                        float rise = Max(0, a.Last[x] + delta - y);
                        float t = Clamp01(rise / Max(1, (a.Last[x] - a.First[x]) * .65f));
                        float bend = Clamp((smooth[x] - a.Last[x]) * SmoothStep(0, 1, t), -rise * .18f, rise * .18f);
                        float full = Max(1, smooth[x] - a.First[x]);
                        float v = Clamp01((rise + bend) / full), size = full * .36f * depth;
                        float run = size * v * (1 - .52f * Clamp01((d[i] - 1) / Max(1, peak - 1)));
                        float local = a.Last[x] + delta - a.Root + bend;
                        s.front = local - run;
                        s.back = local - size * (1 + Sqrt(1 - v * v));
                        s.z = Max(0, rise + bend - run);
                    }
                    else
                    {
                        float rise = Max(0, ground[x] - y);
                        float size = Min(d[i], a.Width * .12f);
                        if (Lines.shape == LightShape.Tree)
                        {
                            float section = Sqrt(Max(0, width * width - (x - center) * (x - center)));
                            float trunk = TrunkRadius(i);
                            size = trunk > 0 ? trunk : Min(section * .38f + d[i] * .65f, a.Width * .31f);
                        }
                        size *= depth;
                        s.front = delta + size * Clamp01(rise / Max(1, a.Span * .18f));
                        s.back = delta - size;
                        s.z = rise + s.front - delta;
                    }
                }
            }
            return d;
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
                Color32 p = a.Pixels[j];
                int r = p.r - c.r, g = p.g - c.g, b = p.b - c.b;
                return r * r + g * g + b * b >= 48 * 48;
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

            // A flat sprite faces south. Tilt towards the sky as the crown gains depth.
            float tilt = .6f * Clamp01(depth / .85f);
            float facing = Sqrt(1 - tilt * tilt);
            for (int i = 0; i < Data.Length; i++)
            {
                if (!a.Has(i)) continue;
                int x = i % w, y = i / w;
                if (!IsFoliage(i))
                {
                    float l = x > 0 ? TrunkRadius(i - 1) : 0;
                    float r = x + 1 < w ? TrunkRadius(i + 1) : 0;
                    Data[i].normal = new Vector3((l - r) * .5f * depth, -1, 0).normalized;
                    continue;
                }

                // The overall crown sets the dominant slope, leaf clusters add local relief.
                float dx = distance[x > 0 ? i - 1 : i] - distance[x + 1 < w ? i + 1 : i];
                float dy = distance[y + 1 < h ? i + w : i] - distance[y > 0 ? i - w : i];
                float side = ((x - cx) / rx + .65f * dx) * depth;
                float up = ((cy - y) / ry + .65f * dy) * depth;
                Data[i].normal = new Vector3(side, tilt * up - facing, facing * up + tilt).normalized;
            }
        }

        // Surface position = (x, -front, z). Only connected, opaque
        // neighbours contribute to the two tangents.
        private void Normals(bool[] changed = null)
        {
            int w = Image.W;
            for (int i = 0; i < Data.Length; i++)
            {
                if (!Image.Has(i) || (changed != null && !changed[i])) continue;
                float dx = 0, dy = 0, zx = 0, zy = 0, wx = 0, wy = 0;
                for (int v = -1; v <= 1; v++)
                for (int u = -1; u <= 1; u++)
                {
                    int j = i + v * w + u, x = i % w + u;
                    if ((uint)x >= w || (uint)j >= Data.Length || !Image.Has(j)) continue;
                    if (u < 1 && x + 1 < w && Image.Has(j + 1) &&
                        (changed == null || Abs(Data[j + 1].front - Data[j].front) < 3))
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

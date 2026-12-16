using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Editor
{
    // Captured once per scan, independent of the Scene camera and light.
    // Use actual sprite mesh UVs, including sliced or atlas-packed textures.
    internal sealed class RoofSilhouette
    {
        private readonly int width, height;
        private readonly byte[] coverage;

        internal readonly struct Span
        {
            public readonly int start, end;
            public Span(int start, int end) { this.start = start; this.end = end; }
        }

        private readonly List<Span>[] columns;

        // Normalized coordinates in the sprite's bounds. Each slice retains
        // the foliage limits and the amount of leaf cover in that column.
        internal readonly struct CrownSlice
        {
            public readonly float bottom, top, cover;
            public CrownSlice(float bottom, float top, float cover)
            {
                this.bottom = bottom;
                this.top = top;
                this.cover = cover;
            }
        }

        internal float RootY { get; private set; }
        internal float TrunkX { get; private set; }
        internal float TrunkWidth { get; private set; }
        private CrownSlice[] crown;
        internal CrownSlice Crown(int x) => crown[x];

        private RoofSilhouette(Texture2D texture, bool tree)
        {
            width = texture.width;
            height = texture.height;
            coverage = new byte[width * height];
            var pixels = texture.GetRawTextureData<Color32>();
            for (int i = 0; i < pixels.Length; i++) coverage[i] = pixels[i].a;
            if (tree)
            {
                MeasureTree();
                return;
            }

            // Keep short openings (windows) inside a single solid volume.
            // Separate large gaps, for example two structures on one Tilemap.
            columns = new List<Span>[width];
            int gap = Mathf.Max(1, height / 16);
            for (int x = 0; x < width; x++)
            {
                int first = -1, last = -1;
                for (int y = 0; y <= height; y++)
                {
                    if (y < height && coverage[x + y * width] != 0)
                    {
                        if (first < 0) first = y;
                        last = y;
                    }
                    else if (first >= 0 && (y == height || y - last > gap))
                    {
                        (columns[x] ??= new List<Span>()).Add(new Span(first, last + 1));
                        first = -1;
                    }
                }
            }
        }

        private void MeasureTree()
        {
            // Ignore isolated low pixels. Estimate the trunk from the narrow
            // rows below the first broad band of leaves, even on off-centre art.
            var counts = new int[height];
            int widest = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                    if (coverage[x + y * width] != 0) counts[y]++;
                widest = Mathf.Max(widest, counts[y]);
            }
            crown = new CrownSlice[width];
            if (widest == 0) return;
            int root = 0;
            while (counts[root] < widest * .035f) root++;
            int start = root;
            while (counts[start] < widest * .24f) start++;
            int trunkPixels = 0;
            float sum = 0;
            for (int y = root; y < start; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (coverage[x + y * width] == 0) continue;
                    sum += x + .5f;
                    trunkPixels++;
                }
            }
            RootY = Fraction(root);
            TrunkX = trunkPixels > 0 ? sum / (trunkPixels * width) : .5f;
            TrunkWidth = trunkPixels > 0 ? (float)trunkPixels / ((start - root) * width) : 0;

            for (int x = 0; x < width; x++)
            {
                int low = height, high = 0, count = 0;
                for (int y = start; y < height; y++)
                {
                    if (coverage[x + y * width] == 0) continue;
                    low = Mathf.Min(low, y);
                    high = y + 1;
                    count++;
                }
                if (count > 0) crown[x] = new CrownSlice(Fraction(low), Fraction(high), Fraction(count));
            }
        }

        internal int Column(float u) => Mathf.FloorToInt(u * width);
        internal List<Span> Spans(int x) => x >= 0 && x < width ? columns[x] : null;
        internal float Fraction(int row) => (float)row / height;

        internal bool Contains(int x, float v)
        {
            int row = Mathf.FloorToInt(v * height);
            return x >= 0 && x < width && row >= 0 && row < height && coverage[x + row * width] != 0;
        }

        private static Matrix4x4 CellMatrix(Tilemap map, Vector3Int cell)
        {
            Vector3 anchor = map.CellToLocalInterpolated((Vector3)cell + map.tileAnchor);
            return map.transform.localToWorldMatrix * Matrix4x4.Translate(anchor)
                * map.orientationMatrix * map.GetTransformMatrix(cell);
        }

        internal static RoofSilhouette Capture(Renderer renderer, Bounds bounds, Material material, bool tree)
        {
            var sr = renderer as SpriteRenderer;
            var map = sr ? null : renderer.GetComponent<Tilemap>();
            Sprite reference = sr ? sr.sprite : null;
            Matrix4x4 basis = renderer.localToWorldMatrix;
            if (map)
            {
                foreach (var cell in map.cellBounds.allPositionsWithin)
                {
                    reference = map.GetSprite(cell);
                    if (!reference) continue;
                    basis = CellMatrix(map, cell);
                    break;
                }
            }
            if (!reference) return null;

            // Keep texel centres aligned to the source art at any instance scale.
            // Limit readback size for large or manually selected maps.
            float nativeW = bounds.size.x * reference.pixelsPerUnit / Mathf.Max(.0001f, basis.MultiplyVector(Vector3.right).magnitude);
            float nativeH = bounds.size.y * reference.pixelsPerUnit / Mathf.Max(.0001f, basis.MultiplyVector(Vector3.up).magnitude);
            float scale = Mathf.Min(1, 1024 / Mathf.Max(nativeW, nativeH));
            int w = Mathf.Max(1, Mathf.RoundToInt(nativeW * scale));
            int h = Mathf.Max(1, Mathf.RoundToInt(nativeH * scale));
            var target = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var old = RenderTexture.active;
            Texture2D readback = null;
            GL.PushMatrix();
            try
            {
                RenderTexture.active = target;
                GL.Clear(false, true, Color.clear);
                GL.LoadOrtho();
                // Some tree sprites include a translucent painted contact shadow.
                material.SetFloat("_MaskCutoff", tree ? .5f : .2f);
                if (sr)
                {
                    Vector3 flip = new Vector3(sr.flipX ? -1 : 1, sr.flipY ? -1 : 1, 1);
                    Draw(sr.sprite, sr.localToWorldMatrix * Matrix4x4.Scale(flip), sr.color.a, bounds, material);
                }
                else
                {
                    foreach (var cell in map.cellBounds.allPositionsWithin)
                    {
                        Sprite sprite = map.GetSprite(cell);
                        if (!sprite) continue;
                        Draw(sprite, CellMatrix(map, cell), map.color.a * map.GetColor(cell).a, bounds, material);
                    }
                }
                readback = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
                readback.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                return new RoofSilhouette(readback, tree);
            }
            finally
            {
                GL.PopMatrix();
                RenderTexture.active = old;
                RenderTexture.ReleaseTemporary(target);
                if (readback) Object.DestroyImmediate(readback);
            }
        }

        private static void Draw(Sprite sprite, Matrix4x4 transform, float alpha, Bounds bounds, Material material)
        {
            if (alpha < .2f) return;
            material.SetTexture("_MaskSprite", sprite.texture);
            material.SetFloat("_MaskAlpha", alpha);
            var vertex = sprite.vertices;
            var uv = sprite.uv;
            var indices = sprite.triangles;
            if (!material.SetPass(1)) return;
            GL.Begin(GL.TRIANGLES);
            foreach (int j in indices)
            {
                Vector3 p = transform.MultiplyPoint3x4(vertex[j]) - bounds.min;
                GL.TexCoord2(uv[j].x, uv[j].y);
                GL.Vertex3(p.x / bounds.size.x, p.y / bounds.size.y, 0);
            }
            GL.End();
        }
    }
}

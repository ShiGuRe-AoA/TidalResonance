using System;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

namespace TidalResonance.Editor
{
    // Source space uses downward rows, matching the HTML experiment. Keep
    // colour for roof tracing, and threshold before measuring any bounds.
    internal sealed class RoofSilhouette
    {
        internal readonly int W, H, Left, Right, Top, Root, Crown, Span;
        internal readonly int[] First, Last, RowLeft, RowRight;
        internal readonly Color32[] Pixels;
        internal string SpriteKey { get; private set; }
        internal int Width => Right - Left + 1;

        internal RoofSilhouette(int w, int h, Color32[] pixels)
        {
            W = w; H = h; Pixels = pixels;
            First = new int[w]; Last = new int[w];
            RowLeft = new int[h]; RowRight = new int[h];
            Array.Fill(First, h); Array.Fill(Last, -1);
            Array.Fill(RowLeft, w); Array.Fill(RowRight, -1);
            RemoveNoise();
            Left = w; Right = -1; Top = h;
            int widest = 0;
            var counts = new int[h];
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!Has(i)) continue;
                int x = i % w, y = i / w;
                First[x] = Math.Min(First[x], y);
                Last[x] = y;
                RowLeft[y] = Math.Min(RowLeft[y], x);
                RowRight[y] = x;
                Left = Math.Min(x, Left); Right = Math.Max(x, Right);
                Top = Math.Min(y, Top);
                widest = Math.Max(widest, ++counts[y]);
            }
            Root = -1;
            if (widest == 0) return;
            Root = h - 1;
            while (counts[Root] < widest * .035f) Root--;
            Crown = Root;
            while (counts[Crown] < widest * .24f) Crown--;
            Span = Math.Max(1, Root - Top);
        }

        internal bool Has(int i) => Pixels[i].a >= 128;

        private void RemoveNoise()
        {
            var seen = new bool[Pixels.Length];
            var queue = new int[Pixels.Length];
            for (int i = 0; i < Pixels.Length; i++)
            {
                if (seen[i] || !Has(i)) continue;
                seen[i] = true;
                queue[0] = i;
                int n = 1;
                for (int k = 0; k < n; k++)
                {
                    int j = queue[k], x = j % W;
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int t = j + dy * W + dx;
                        if ((uint)(x + dx) >= W || (uint)t >= Pixels.Length || seen[t] || !Has(t)) continue;
                        seen[t] = true;
                        queue[n++] = t;
                    }
                }
                if (n < 5) for (int j = 0; j < n; j++) Pixels[queue[j]].a = 0;
            }
        }

        internal static bool MapBounds(Tilemap map, out Bounds bounds)
        {
            bounds = default;
            var cells = map.cellBounds;
            if ((long)cells.size.x * cells.size.y * cells.size.z > 100000) return false;
            bool found = false;
            foreach (var p in cells.allPositionsWithin)
            {
                if (!map.GetSprite(p)) continue;
                if (!found) bounds = new Bounds(map.CellToWorld(p), Vector3.zero);
                found = true;
                bounds.Encapsulate(map.CellToWorld(p));
                bounds.Encapsulate(map.CellToWorld(p + Vector3Int.right));
                bounds.Encapsulate(map.CellToWorld(p + Vector3Int.up));
                bounds.Encapsulate(map.CellToWorld(p + Vector3Int.right + Vector3Int.up));
            }
            return found && bounds.size.x > .0001f && bounds.size.y > .0001f;
        }

        internal const string ShaderPath = "Assets/VFX/VolumetricLight2D/Editor/HeightLightPreview.shader";

        private static Matrix4x4 CellMatrix(Tilemap map, Vector3Int cell)
        {
            Vector3 anchor = map.CellToLocalInterpolated((Vector3)cell + map.tileAnchor);
            return map.transform.localToWorldMatrix * Matrix4x4.Translate(anchor)
                * map.orientationMatrix * map.GetTransformMatrix(cell);
        }

        internal static RoofSilhouette Capture(Tilemap map, Bounds bounds, Material material, Sprite source = null, SpriteRenderer instance = null)
        {
            Sprite reference = source;
            Matrix4x4 basis = Matrix4x4.identity;
            if (instance)
            {
                var flip = new Vector3(instance.flipX ? -1 : 1, instance.flipY ? -1 : 1, 1);
                basis = instance.localToWorldMatrix * Matrix4x4.Scale(flip);
            }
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
                if (source) Draw(source, basis, 1, bounds, material);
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
                var pixels = readback.GetPixels32();
                for (int y = 0; y < h / 2; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x, k = (h - y - 1) * w + x;
                        (pixels[i], pixels[k]) = (pixels[k], pixels[i]);
                    }
                var image = new RoofSilhouette(w, h, pixels);
                // Only an upright, single Sprite has an unambiguous source-pixel layout.
                if (source && !instance) image.SpriteKey = LightStructure.Key(source);
                return image.Root >= 0 ? image : null;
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

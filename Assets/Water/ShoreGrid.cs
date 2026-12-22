using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using TidalResonance.VFX;
using UnityEngine.Tilemaps;
using static TidalResonance.ShoreWater;

namespace TidalResonance
{
    // Terrain uses a shoreline field. Upright sprites reflect about the water plane at their own feet.
    internal sealed class ShoreGrid
    {
        public bool enabled;
        public Texture2D rows;
        public Vector4 area;
        public Vector2 step;
        BoundsInt cells;
        int[] tops;
        int width, height;

        public void Rebuild(Tilemap map)
        {
            Dispose(rows);
            rows = null;
            cells = map.cellBounds;
            width = cells.size.x;
            height = cells.size.y;
            if (width <= 0 || height <= 0) return;
            tops = new int[width * height];
            for (int x = 0; x < width; x++)
            {
                int top = height;
                for (int y = height - 1; y >= 0; y--)
                {
                    if (!map.HasTile(cells.min + new Vector3Int(x, y, 0))) top = y;
                    else tops[x + y * width] = top;
                }
            }

            // Adjacent tiles share edge samples. Leave a zero-weight divider where
            // shorelines split around an island, so filtering cannot mix distant banks.
            var corners = new Vector2[(width + 1) * (height + 1)];
            for (int y = 0; y <= height; y++)
            for (int x = 0; x <= width; x++)
            {
                int left = ColumnTop(x - 1, y);
                int right = ColumnTop(x, y);
                if (left == 0 && right == 0) continue;
                if (left > 0 && right > 0 && Mathf.Abs(left - right) > 1) continue;
                float row = left > 0 && right > 0 ? (left + right) * .5f : Mathf.Max(left, right);
                corners[x + y * (width + 1)] = new Vector2(row, 1);
            }
            rows = new Texture2D(width + 1, height + 1, TextureFormat.RGFloat, false, true)
            {
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            rows.SetPixelData(corners, 0);
            rows.Apply(false, true);
        }

        int ColumnTop(int x, int y)
        {
            if (x < 0 || x >= width) return 0;
            int lower = y > 0 ? tops[x + (y - 1) * width] : 0;
            return lower != 0 || y == height ? lower : tops[x + y * width];
        }

        public void UpdateArea(Tilemap map)
        {
            Vector2 origin = map.CellToWorld(cells.min);
            Vector2 size = (Vector2)map.CellToWorld(cells.max) - origin;
            step = new Vector2(size.x / width, size.y / height);
            // Corners are texel centres, hence the half-texel border.
            area = new Vector4(origin.x - step.x * .5f, origin.y - step.y * .5f,
                size.x + step.x, size.y + step.y);
        }

        // Visibility only. A change of column must never change the projection.
        bool OverlapsWater(Bounds b, float y, float margin)
        {
            if (!enabled || step.x <= 0 || step.y <= 0) return true;
            int x0 = Mathf.Max(0, Mathf.FloorToInt((b.min.x - margin - area.x) / step.x - .5f));
            int x1 = Mathf.Min(width - 1, Mathf.FloorToInt((b.max.x + margin - area.x) / step.x - .5f));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((y - b.extents.y - margin - area.y) / step.y - .5f));
            int y1 = Mathf.Min(height - 1, Mathf.FloorToInt((y + b.extents.y + margin - area.y) / step.y - .5f));
            for (int row = y0; row <= y1; row++)
            for (int x = x0; x <= x1; x++)
                if (tops[row * width + x] != 0) return true;
            return false;
        }

        struct Reflection
        {
            public SpriteRenderer sprite;
            public HeightLightRenderer.WaterEdge edge;
            public float foot, drop;
            public int layer, order, childOrder;
        }

        static SpriteRenderer[] candidates;
        static int rootCount;
        static double nextScan;
        readonly List<Reflection> sprites = new List<Reflection>();
        readonly List<Renderer> sources = new List<Renderer>();
        MaterialPropertyBlock tileProperties;
        HeightLightRenderer geometry;
        RenderTexture projected;
        static readonly int HasSprites = Shader.PropertyToID("_HasSprites");
        static readonly int Projected = Shader.PropertyToID("_ProjectedSprites");
        static readonly int Projection = Shader.PropertyToID("_TidalProjection");

        public void Collect(Camera camera, Renderer surface, HeightLightRenderer lighting)
        {
            geometry = lighting;
            sprites.Clear();
            sources.Clear();
            Material material = surface.sharedMaterial;
            if (!surface.enabled || !material || material.FindPass("ReflectSprite") < 0) return;
            double now = Time.realtimeSinceStartupAsDouble;
            // Root-level actors may spawn in the middle of a frame. Refresh immediately
            // in that case, but avoid allocating a new scene-wide array every frame.
            int roots = SceneManager.GetActiveScene().rootCount;
            if (candidates == null || roots != rootCount || now >= nextScan)
            {
                candidates = Object.FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                rootCount = roots;
                nextScan = now + .5;
            }
            var rect = Shader.GetGlobalVector("_TidalRect");
            var view = Shader.GetGlobalVector("_TidalView");
            float drop = material.GetFloat("_WaterDrop");
            float compression = material.GetFloat("_ReflectionScale");
            float margin = material.GetFloat("_Amplitude");
            Bounds water = surface.bounds;
            if (geometry != null && material.FindPass("ReflectTile") >= 0)
            {
                foreach (var edge in geometry.shores)
                {
                    var source = edge.source;
                    // Decks live on mixed terrain which is already excluded from
                    // the bank capture. Respect exclusions on individual roofs.
                    if (!source || !source.enabled || !source.gameObject.activeInHierarchy ||
                        (source.forceRenderingOff && edge.rise == 0) ||
                        (camera.cullingMask & (1 << source.gameObject.layer)) == 0) continue;
                    if (edge.rise == 0) sources.Add(source);
                    var b = edge.bounds;
                    float offset = drop + edge.rise;
                    float y = edge.foot - 2 * offset - (b.center.y - edge.foot) * compression;
                    if (Mathf.Abs(b.center.x - view.x) > view.z * .5f + b.extents.x + margin ||
                        Mathf.Abs(y - view.y) > view.w * .5f + b.extents.y + margin ||
                        !OverlapsWater(b, y, margin)) continue;
                    sprites.Add(new Reflection { edge = edge, foot = edge.foot, drop = offset,
                        layer = SortingLayer.GetLayerValueFromID(source.sortingLayerID), order = source.sortingOrder });
                }
            }
            foreach (var sprite in candidates)
            {
                if (!sprite || !sprite.enabled || sprite.forceRenderingOff || !sprite.gameObject.activeInHierarchy ||
                    !sprite.sprite || sprite.drawMode != SpriteDrawMode.Simple ||
                    (camera.cullingMask & (1 << sprite.gameObject.layer)) == 0) continue;
                Bounds b = sprite.bounds;
                if (Mathf.Abs(b.center.x - rect.x) > rect.z * .5f + b.extents.x ||
                    Mathf.Abs(b.center.y - rect.y) > rect.w * .5f + b.extents.y) continue;
                if (sprite.TryGetComponent<ShoreWater>(out var otherWater) && otherWater.enabled) continue;
                // Even a fully occluded sprite must stay out of the terrain capture,
                // otherwise the bank shader would create a second, sliding image.
                sources.Add(sprite);
                // Also hide decals from the background capture to prevent a second mirror.
                if (sprite.name.Contains("Shadow")) continue;
                if (Mathf.Abs(b.center.x - water.center.x) > water.extents.x + b.extents.x + margin) continue;
                // The character root is stable even when animation changes the bounds.
                // Trees use a low trunk pivot, centred sprites use their lower edge.
                var group = sprite.GetComponentInParent<SortingGroup>();
                float foot = b.min.y;
                if (group && group.isActiveAndEnabled && group.TryGetComponent<Rigidbody2D>(out _))
                    foot = group.transform.position.y;
                else if (geometry != null && geometry.TryFoot(sprite, out float baseY))
                    foot = baseY;
                else if (sprite.sprite.pivot.y <= sprite.sprite.rect.height * .25f && !sprite.flipY)
                    foot = sprite.transform.position.y;
                // Orthographic projection preserves lengths. A ground point and its
                // reflection are twice the projected ground-to-water drop apart.
                float fall = drop + (geometry?.DeckRise(new Vector2(b.center.x, foot)) ?? 0);
                float reflectedY = foot - 2 * fall - (b.center.y - foot) * compression;
                if (Mathf.Abs(reflectedY - view.y) > view.w * .5f + b.extents.y + margin ||
                    Mathf.Abs(reflectedY - water.center.y) > water.extents.y + b.extents.y + margin ||
                    !OverlapsWater(b, reflectedY, margin)) continue;
                sprites.Add(new Reflection
                {
                    sprite = sprite, foot = foot, drop = fall,
                    layer = SortingLayer.GetLayerValueFromID(group ? group.sortingLayerID : sprite.sortingLayerID),
                    order = group ? group.sortingOrder : sprite.sortingOrder,
                    childOrder = sprite.sortingOrder
                });
            }
        }

        public void HideSprites(List<Renderer> hidden)
        {
            foreach (var sprite in sources)
            {
                if (sprite.forceRenderingOff) continue;
                sprite.forceRenderingOff = true;
                hidden.Add(sprite);
            }
            sources.Clear();
        }

        static int Compare(Reflection a, Reflection b)
        {
            if (a.layer != b.layer) return a.layer.CompareTo(b.layer);
            if (a.order != b.order) return a.order.CompareTo(b.order);
            if (a.foot != b.foot) return b.foot.CompareTo(a.foot);
            return a.childOrder.CompareTo(b.childOrder);
        }

        public void Project(Camera camera, Material material, MaterialPropertyBlock preview)
        {
            if (!material) return;
            bool draw = sprites.Count != 0;
            if (preview != null) preview.SetFloat(HasSprites, draw ? 1 : 0);
            else material.SetFloat(HasSprites, draw ? 1 : 0);
            if (!draw) return;
            var view = Shader.GetGlobalVector("_TidalView");
            int w = camera.targetTexture.width;
            int h = Mathf.Max(1, Mathf.RoundToInt(w * view.w / view.z));
            if (!projected || projected.width != w || projected.height != h)
            {
                Dispose(projected);
                projected = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
                {
                    name = "Shore sprites", wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave
                };
            }
            var cmd = CommandBufferPool.Get("Project shore sprites");
            try
            {
                cmd.SetRenderTarget(projected);
                cmd.ClearRenderTarget(false, true, Color.clear);
                float reach = material.GetFloat("_Reach");
                int tilePass = material.FindPass("ReflectTile");
                int pass = material.FindPass("ReflectSprite");
                sprites.Sort(Compare);
                foreach (var item in sprites)
                {
                    cmd.SetGlobalVector(Projection, new Vector4(item.foot, item.drop, reach, 0));
                    if (item.sprite) cmd.DrawRenderer(item.sprite, material, 0, pass);
                    else if (item.edge.source) DrawTile(cmd, material, tilePass, geometry, item.edge);
                }
                Graphics.ExecuteCommandBuffer(cmd);
                if (preview != null) preview.SetTexture(Projected, projected);
                else material.SetTexture(Projected, projected);
            }
            finally
            {
                sprites.Clear();
                CommandBufferPool.Release(cmd);
            }
        }

        internal void DrawTile(CommandBuffer cmd, Material material, int pass,
            HeightLightRenderer lighting, HeightLightRenderer.WaterEdge edge)
        {
            var b = edge.bounds;
            tileProperties ??= new MaterialPropertyBlock();
            tileProperties.SetTexture("_ShoreArt", lighting.ShoreArt(edge.volume.Image));
            tileProperties.SetVector("_ShoreBounds", new Vector4(edge.mirror ? b.max.x : b.min.x,
                b.max.y, edge.mirror ? -b.size.x : b.size.x, b.size.y));
            cmd.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 6, 1, tileProperties);
        }

        public void Release()
        {
            candidates = null;
            geometry = null;
            tileProperties = null;
            sources.Clear();
            sprites.Clear();
            Dispose(rows);
            Dispose(projected);
        }
    }
}

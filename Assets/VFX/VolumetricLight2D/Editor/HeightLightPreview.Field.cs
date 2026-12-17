using System.Collections.Generic;
using UnityEngine;
using Clock = System.Diagnostics.Stopwatch;

namespace TidalResonance.Editor
{
    internal sealed partial class HeightLightPreview
    {
        // World-aligned cells keep the same caster samples during sub-pixel pans.
        private const int TileSize = 64;
        private sealed class FieldTile
        {
            internal Texture2D height, owner;
            internal void Release()
            {
                DestroyImmediate(height);
                DestroyImmediate(owner);
            }
        }

        private readonly Dictionary<Vector2Int, FieldTile> tiles = new Dictionary<Vector2Int, FieldTile>();
        private readonly List<Vector2Int> expired = new List<Vector2Int>();
        private readonly Color[] field = new Color[TileSize * TileSize];
        private readonly Vector2[] casterIds = new Vector2[TileSize * TileSize];
        private RectInt resident;
        private float tileSpan, cachedHeight, cachedSelection;
        private int builtTiles;
        private RenderTexture heights, owners;

        private void ClearField()
        {
            foreach (var tile in tiles.Values) tile?.Release();
            tiles.Clear();
            resident = default;
        }

        private float Gain(Proxy obj) =>
            heightScale * (obj.selected ? selectionScale : 1) * obj.volume.Lines.height;

        private static Rect Footprint(Proxy obj)
        {
            var v = obj.volume;
            Bounds b = obj.bounds;
            float unit = b.size.y / v.Image.H;
            float root = b.max.y - (v.Root + .5f) * unit - obj.lift;
            return Rect.MinMaxRect(b.min.x, root - v.MaxDepth * unit, b.max.x, root - v.MinDepth * unit);
        }

        private static RenderTexture Target(int w, int h, RenderTextureFormat format)
        {
            var rt = new RenderTexture(w, h, 0, format, RenderTextureReadWrite.Linear)
            {
                hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        private FieldTile BuildTile(Vector2Int key)
        {
            var area = new Rect(key.x * tileSpan, key.y * tileSpan, tileSpan, tileSpan);
            bool empty = true;
            foreach (var obj in proxies)
            {
                if (obj.moving || !area.Overlaps(Footprint(obj))) continue;
                if (empty)
                {
                    System.Array.Clear(field, 0, field.Length);
                    System.Array.Clear(casterIds, 0, casterIds.Length);
                    empty = false;
                }
                Rasterize(obj, area, TileSize, TileSize, Gain(obj));
            }
            if (empty) return null;
            builtTiles++;
            long start = Clock.GetTimestamp();
            var tile = new FieldTile
            {
                height = DataTexture(TileSize, TileSize),
                owner = DataTexture(TileSize, TileSize, TextureFormat.RGFloat)
            };
            tile.height.SetPixels(field);
            tile.height.Apply(false, true);
            tile.owner.SetPixelData(casterIds, 0);
            tile.owner.Apply(false, true);
            uploadMs += Elapsed(start);
            return tile;
        }

        private void UpdateField(Rect visible)
        {
            builtTiles = 0;
            float span = Mathf.Max(visible.width, visible.height);
            float margin = span * .58f;
            float step = span * 2.16f / 960;
            float size = step * TileSize;
            if (tileSpan != size || cachedHeight != heightScale || cachedSelection != selectionScale)
            {
                ClearField();
                tileSpan = size;
                cachedHeight = heightScale;
                cachedSelection = selectionScale;
            }
            var next = new RectInt(Mathf.FloorToInt((visible.x - margin) / size),
                Mathf.FloorToInt((visible.y - margin) / size),
                Mathf.CeilToInt((visible.width + margin * 2) / size) + 1,
                Mathf.CeilToInt((visible.height + margin * 2) / size) + 1);
            extent = new Rect(next.x * size, next.y * size, next.width * size, next.height * size);
            viewport = new Vector4((visible.x - extent.x) / extent.width, (visible.y - extent.y) / extent.height,
                visible.width / extent.width, visible.height / extent.height);
            if (next.Equals(resident) && heights && heights.IsCreated() && owners && owners.IsCreated()) return;

            width = next.width * TileSize;
            height = next.height * TileSize;
            if (!heights || heights.width != width || heights.height != height || !heights.IsCreated() ||
                !owners || !owners.IsCreated())
            {
                DestroyImmediate(heights);
                DestroyImmediate(owners);
                heights = Target(width, height, RenderTextureFormat.ARGBHalf);
                owners = Target(width, height, RenderTextureFormat.RGFloat);
            }

            // Keep a one-tile halo for reverse travel. Empty tiles cost no textures.
            expired.Clear();
            foreach (var key in tiles.Keys)
                if (key.x < next.xMin - 1 || key.x > next.xMax || key.y < next.yMin - 1 || key.y > next.yMax)
                    expired.Add(key);
            foreach (var key in expired)
            {
                tiles[key]?.Release();
                tiles.Remove(key);
            }
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = heights;
                GL.Clear(false, true, Color.clear);
                RenderTexture.active = owners;
                GL.Clear(false, true, Color.clear);
            }
            finally { RenderTexture.active = previous; }

            foreach (var key in next.allPositionsWithin)
            {
                if (!tiles.TryGetValue(key, out var tile)) tiles[key] = tile = BuildTile(key);
                if (tile == null) continue;
                int x = (key.x - next.x) * TileSize, y = (key.y - next.y) * TileSize;
                Graphics.CopyTexture(tile.height, 0, 0, 0, 0, TileSize, TileSize, heights, 0, 0, x, y);
                Graphics.CopyTexture(tile.owner, 0, 0, 0, 0, TileSize, TileSize, owners, 0, 0, x, y);
            }
            resident = next;
            rebuildMoving = true;
        }
    }
}

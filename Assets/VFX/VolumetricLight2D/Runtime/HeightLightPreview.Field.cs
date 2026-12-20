using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using Clock = System.Diagnostics.Stopwatch;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer
    {
        // World-aligned cells keep the same caster samples during sub-pixel pans.
        private const int TileSize = 64;
        private static readonly ProfilerMarker TileMarker = new ProfilerMarker("HeightLight.BuildTile");
        private sealed class FieldTile
        {
            internal Texture2D height, owner;
            internal void Release()
            {
                VfxResources.Release(height);
                VfxResources.Release(owner);
            }
        }

        private readonly Dictionary<Vector2Int, FieldTile> tiles = new Dictionary<Vector2Int, FieldTile>();
        private readonly List<Vector2Int> expired = new List<Vector2Int>();
        private readonly Color[] field = new Color[TileSize * TileSize];
        private readonly Vector2[] casterIds = new Vector2[TileSize * TileSize];
        private RectInt resident;
        private int cachedQuality;
        private float tileSpan, cachedHeight, cachedSelection;
        internal int builtTiles;
        internal RenderTexture heights, owners;

        private void ClearField()
        {
            foreach (var tile in tiles.Values) tile?.Release();
            tiles.Clear();
            tileSpan = 0;
            resident = default;
        }

        private float Gain(Proxy obj) =>
            settings.heightScale * (obj.selected ? selectionScale : 1);

        private static Rect Footprint(Proxy obj)
        {
            var v = obj.volume;
            Bounds b = obj.bounds;
            float unit = b.size.y / v.Image.H;
            float root = v.GroundY(b) - obj.lift;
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
            using var sampleScope = TileMarker.Auto();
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

        // Include the ground beneath visible faces, even if their roots are
        // outside the viewport. Air samples also travel south by up to ceiling.
        private Rect LightBounds(Rect visible, out float southMargin)
        {
            Rect starts = visible;
            float nearbyFoot = visible.yMin;
            ceiling = .01f;
            foreach (var obj in proxies)
            {
                Bounds b = obj.bounds;
                if (!visible.Overlaps(new Rect(b.min.x, b.min.y, b.size.x, b.size.y)))
                {
                    // Seeing the first roof pixel also exposes its entire foot
                    // to lighting. Predict that jump without enlarging the RT.
                    if (!obj.moving && obj.volume.Shape == LightShape.Roof &&
                        ViewGap(visible, b) < visible.height * .5f)
                        nearbyFoot = Mathf.Min(nearbyFoot, Footprint(obj).yMin);
                    continue;
                }
                Rect ground = Footprint(obj);
                starts.yMin = Mathf.Min(starts.yMin, ground.yMin);
                starts.yMax = Mathf.Max(starts.yMax, ground.yMax);
                ceiling = Mathf.Max(ceiling, Peak(obj));
            }
            float angle = CurrentDirection * Mathf.Deg2Rad;
            Vector2 sun = new Vector2(Mathf.Sin(angle), Mathf.Cos(angle));
            float cot = CurrentElevation >= 90 ? 0 : 1 / Mathf.Tan(CurrentElevation * Mathf.Deg2Rad);
            // Bound the atmosphere independently of the current sun direction.
            // Any contributor must be within its own projected reach of a ray.
            foreach (var obj in proxies)
            {
                float peak = Peak(obj);
                if (peak <= ceiling) continue;
                Rect footprint = Footprint(obj);
                float reach = peak * cot;
                if (footprint.xMin <= starts.xMax + reach && footprint.xMax >= starts.xMin - reach &&
                    footprint.yMin <= starts.yMax + reach && footprint.yMax >= starts.yMin - reach - peak)
                    ceiling = peak;
            }
            southMargin = Mathf.Max(0, starts.yMin - nearbyFoot);
            starts.yMin -= ceiling;
            Vector2 offset = sun * (ceiling * cot);
            Rect bounds = Rect.MinMaxRect(starts.xMin + Mathf.Min(0, offset.x), starts.yMin + Mathf.Min(0, offset.y),
                starts.xMax + Mathf.Max(0, offset.x), starts.yMax + Mathf.Max(0, offset.y));
            if (points.Count > 0)
            {
                bounds.min = Vector2.Min(bounds.min, pointBounds.min);
                bounds.max = Vector2.Max(bounds.max, pointBounds.max);
            }
            return bounds;
        }

        private float Peak(Proxy obj) =>
            obj.volume.Peak * (obj.bounds.size.y / obj.volume.Image.H) * Gain(obj) + obj.lift;

        // Warm at most one occupied tile ahead of the camera. Required tiles
        // still build synchronously on teleports and direction changes.
        private bool WarmEdge(bool horizontal, float delta, int depth = 1)
        {
            if (delta == 0) return false;
            int x = delta > 0 ? resident.xMax : resident.xMin - 1;
            int y = delta > 0 ? resident.yMax : resident.yMin - depth;
            int count = horizontal ? resident.height : resident.width;
            for (int i = 0; i < count; i++)
            {
                var key = horizontal ? new Vector2Int(x, resident.yMin + i)
                    : new Vector2Int(resident.xMin + i, y);
                if (tiles.ContainsKey(key)) continue;
                var tile = BuildTile(key);
                tiles.Add(key, tile);
                if (tile != null) return true;
            }
            return false;
        }

        internal static float FieldStep(float span, Rect needed, int quality, float previous = 0)
        {
            float budget = quality == 2 ? 640 : 960;
            // Anchor the grid to the camera. A tall facade entering at sunrise
            // can extend BOTH axes in one frame without changing the zoom.
            float Quantize(float step) => quality == 0 ? step :
                .1f * Mathf.Pow(2, Mathf.Ceil(Mathf.Log(step * 10, 2) * 8 - .0001f) / 8);
            float baseStep = Quantize(span * 2.16f / budget);
            float side = Mathf.Max(needed.width, needed.height);
            float areaSide = Mathf.Sqrt(needed.width * needed.height);
            // Allow 25% linear headroom, keeping the 1.5x long-axis limit.
            // After overflow, wait for the footprint to shrink before refining.
            float required = Mathf.Max(side / 1.5f, areaSide / 1.25f) / budget;
            if (previous > baseStep && required <= previous && required > previous * .65f)
                return previous;
            if (required <= baseStep) return baseStep;
            return Quantize(Mathf.Max(side / 1.25f, areaSide) / budget);
        }

        internal void UpdateField(Rect visible)
        {
            builtTiles = 0;
            Rect needed = LightBounds(visible, out float southMargin);
            float previousStep = visible.size == lastBounds.size && cachedQuality == settings.quality
                ? tileSpan / TileSize : 0;
            float step = FieldStep(Mathf.Max(visible.width, visible.height), needed, settings.quality, previousStep);
            float size = step * TileSize;
            int southRows = Mathf.Min(6, 1 + Mathf.CeilToInt(southMargin / size));
            if (tileSpan != size || cachedHeight != settings.heightScale || cachedSelection != selectionScale)
            {
                ClearField();
                tileSpan = size;
                cachedQuality = settings.quality;
                cachedHeight = settings.heightScale;
                cachedSelection = selectionScale;
            }
            // Extra border keeps edge clamping outside the last shadow sample.
            var next = new RectInt(Mathf.FloorToInt((needed.xMin - step) / size),
                Mathf.FloorToInt((needed.yMin - step) / size),
                Mathf.CeilToInt((needed.width + 2 * step) / size) + 1,
                Mathf.CeilToInt((needed.height + 2 * step) / size) + 1);
            extent = new Rect(next.x * size, next.y * size, next.width * size, next.height * size);
            viewport = new Vector4((visible.x - extent.x) / extent.width, (visible.y - extent.y) / extent.height,
                visible.width / extent.width, visible.height / extent.height);
            if (next.Equals(resident) && heights && heights.IsCreated() && owners && owners.IsCreated())
            {
                Vector2 delta = visible.center - lastBounds.center;
                bool horizontal = Mathf.Abs(delta.x) >= Mathf.Abs(delta.y);
                if (WarmEdge(horizontal, horizontal ? delta.x : delta.y) ||
                    WarmEdge(!horizontal, horizontal ? delta.y : delta.x)) return;
                if (southRows > 1)
                    for (int row = 1; row <= southRows; row++)
                        if (WarmEdge(false, -1, row)) break;
                return;
            }

            width = next.width * TileSize;
            height = next.height * TileSize;
            if (!heights || heights.width != width || heights.height != height || !heights.IsCreated() ||
                !owners || !owners.IsCreated())
            {
                VfxResources.Release(heights);
                VfxResources.Release(owners);
                heights = Target(width, height, RenderTextureFormat.ARGBHalf);
                owners = Target(width, height, RenderTextureFormat.RGFloat);
            }

            // Keep the reverse-travel halo and any rows prefetched for nearby roofs.
            expired.Clear();
            foreach (var key in tiles.Keys)
                if (key.x < next.xMin - 1 || key.x > next.xMax || key.y < next.yMin - southRows || key.y > next.yMax)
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

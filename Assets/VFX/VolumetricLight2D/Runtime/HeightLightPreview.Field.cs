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

        internal readonly struct SurgeZoom
        {
            internal readonly float middle, far, aspect;
            internal readonly bool following;
            internal SurgeZoom(float start, float target, float aspect, bool following)
            {
                middle = Mathf.Sqrt(start * target);
                far = target;
                this.aspect = aspect;
                this.following = following;
            }

            internal float Size(float size, out float nextSize)
            {
                nextSize = 0;
                if (far <= 0) return size;
                if (!following)
                {
                    nextSize = middle;
                    return size;
                }
                if (size <= middle)
                {
                    nextSize = far;
                    return middle;
                }
                return Mathf.Max(size, far);
            }
        }

        internal SurgeZoom surgeZoom;
        private readonly Dictionary<Vector2Int, FieldTile> staged = new Dictionary<Vector2Int, FieldTile>();
        private float stagedSpan;
        private RectInt warmArea;
        private int warmIndex;
        private static readonly ProfilerMarker WarmMarker = new ProfilerMarker("HeightLight.WarmSurge");

        // Each worker owns its scratch buffers. Only the main thread publishes textures.
        private sealed class TileJob
        {
            internal readonly Color[] heights = new Color[TileSize * TileSize];
            internal readonly Vector2[] ids = new Vector2[TileSize * TileSize];
            internal Vector2Int key;
            internal System.Threading.Tasks.Task<bool> work;
        }

        private TileJob[] jobs;
        private Proxy[] staticCasters;

        private void DropStaging()
        {
            foreach (var tile in staged.Values) tile?.Release();
            staged.Clear();
            stagedSpan = 0;
            warmArea = default;
            warmIndex = 0;
            // In-flight jobs finish privately. No result is published after invalidation.
            jobs = null;
            staticCasters = null;
        }

        private static RectInt TileBounds(Rect bounds, float step)
        {
            float size = step * TileSize;
            return new RectInt(Mathf.FloorToInt((bounds.xMin - step) / size),
                Mathf.FloorToInt((bounds.yMin - step) / size),
                Mathf.CeilToInt((bounds.width + 2 * step) / size) + 1,
                Mathf.CeilToInt((bounds.height + 2 * step) / size) + 1);
        }

        private void WarmSurge(Rect visible)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            surgeZoom.Size(visible.height * .5f, out float nextSize);
            if (nextSize <= 0)
            {
                if (stagedSpan > 0) DropStaging();
                return;
            }
            using var marker = WarmMarker.Auto();
            long start = Clock.GetTimestamp();
            float aspect = surgeZoom.aspect;
            Vector2 half = new Vector2(aspect, 1) * nextSize;
            // Centre the next grid slightly north of the camera, along the flood route.
            Vector2 center = visible.center + Vector2.up * (nextSize * .32f);
            Rect future = new Rect(center - half, 2 * half);
            float span = 2 * nextSize * Mathf.Max(1, aspect);
            float step = FieldStep(span, future, settings.quality);
            float size = step * TileSize;
            if (size == tileSpan) return;
            if (size != stagedSpan || !warmArea.Contains(Vector2Int.FloorToInt(future.min / size)) ||
                !warmArea.Contains(Vector2Int.FloorToInt(future.max / size)))
            {
                DropStaging();
                stagedSpan = size;
                float savedCeiling = ceiling;
                Rect needed = LightBounds(future, out _);
                ceiling = savedCeiling;
                needed.min -= Vector2.one * size;
                needed.max += Vector2.one * size;
                warmArea = TileBounds(needed, step);
                staticCasters = proxies.ToArray();
                jobs = new TileJob[4];
                for (int n = 0; n < jobs.Length; n++) jobs[n] = new TileJob();
            }

            // Budget main-thread texture uploads. Never block the active view on a job.
            for (int i = 0; i < jobs.Length; i++)
            {
                var job = jobs[i];
                if (job.work != null)
                {
                    if (!job.work.IsCompleted) continue;
                    if (job.work.IsFaulted) Debug.LogException(job.work.Exception);
                    else staged.Add(job.key, job.work.Result ? UploadTile(job.heights, job.ids) : null);
                    job.work = null;
                }
                if (warmIndex < warmArea.width * warmArea.height)
                {
                    job.key = new Vector2Int(warmArea.x + warmIndex % warmArea.width,
                        warmArea.y + warmIndex / warmArea.width);
                    warmIndex++;
                    var worker = job;
                    var area = new Rect(job.key.x * size, job.key.y * size, size, size);
                    var casters = staticCasters;
                    float scale = settings.heightScale, selected = selectionScale;
                    job.work = System.Threading.Tasks.Task.Run(() =>
                        RasterizeTile(casters, area, scale, selected, worker.heights, worker.ids));
                }
                if (Elapsed(start) >= 1.5) break;
            }
#endif
        }

        private void ClearField()
        {
            DropStaging();
            ClearActive();
        }

        private void ClearActive()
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
            if (!RasterizeTile(proxies, area, settings.heightScale, selectionScale, field, casterIds)) return null;
            builtTiles++;
            long start = Clock.GetTimestamp();
            var tile = UploadTile(field, casterIds);
            uploadMs += Elapsed(start);
            return tile;
        }

        private static bool RasterizeTile(IReadOnlyList<Proxy> casters, Rect area, float scale, float selected,
            Color[] pixels, Vector2[] ids)
        {
            bool empty = true;
            for (int i = 0; i < casters.Count; i++)
            {
                var obj = casters[i];
                if (obj.moving || !area.Overlaps(Footprint(obj))) continue;
                if (empty)
                {
                    System.Array.Clear(pixels, 0, pixels.Length);
                    System.Array.Clear(ids, 0, ids.Length);
                    empty = false;
                }
                Rasterize(obj, area, TileSize, TileSize, scale * (obj.selected ? selected : 1), pixels, ids);
            }
            return !empty;
        }

        private static FieldTile UploadTile(Color[] pixels, Vector2[] ids)
        {
            var tile = new FieldTile
            {
                height = DataTexture(TileSize, TileSize),
                owner = DataTexture(TileSize, TileSize, TextureFormat.RGFloat)
            };
            tile.height.SetPixels(pixels);
            tile.height.Apply(false, true);
            tile.owner.SetPixelData(ids, 0);
            tile.owner.Apply(false, true);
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
            float span = Mathf.Max(visible.width, visible.height);
            if (surgeZoom.following)
                span = surgeZoom.Size(visible.height * .5f, out _) * 2 * Mathf.Max(1, surgeZoom.aspect);
            float step = FieldStep(span, needed, settings.quality, previousStep);
            float size = step * TileSize;
            int southRows = Mathf.Min(6, 1 + Mathf.CeilToInt(southMargin / size));
            bool invalid = cachedHeight != settings.heightScale || cachedSelection != selectionScale ||
                cachedQuality != settings.quality;
            if (invalid) DropStaging();
            if (tileSpan != size || invalid)
            {
                ClearActive();
                if (size == stagedSpan)
                {
                    foreach (var pair in staged) tiles.Add(pair.Key, pair.Value);
                    staged.Clear();
                    DropStaging();
                }
                tileSpan = size;
                cachedQuality = settings.quality;
                cachedHeight = settings.heightScale;
                cachedSelection = selectionScale;
            }
            // Extra border keeps edge clamping outside the last shadow sample.
            var next = TileBounds(needed, step);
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
            int halo = surgeZoom.following ? 6 : 1;
            expired.Clear();
            foreach (var key in tiles.Keys)
                if (key.x < next.xMin - halo || key.x >= next.xMax + halo ||
                    key.y < next.yMin - Mathf.Max(southRows, halo) || key.y >= next.yMax + halo)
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

using System.Collections.Generic;
using UnityEngine;
using Clock = System.Diagnostics.Stopwatch;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer
    {
        internal readonly HashSet<SpriteRenderer> tracked = new HashSet<SpriteRenderer>();
        private readonly HashSet<Vector2Int> changedTiles = new HashSet<Vector2Int>();
        internal RenderTexture movingHeight, movingOwner;
        private Texture2D heightPatch, ownerPatch;
        internal bool rebuildMoving, movingVisible;

        private void ReleaseMovingField()
        {
            VfxResources.Release(movingHeight);
            VfxResources.Release(movingOwner);
            VfxResources.Release(heightPatch);
            VfxResources.Release(ownerPatch);
        }

        // Only touch resident cells, even if a character teleports across the world.
        private void MarkMoving(Rect rect)
        {
            if (resident.width == 0) return;
            int left = Mathf.Max(resident.xMin, Mathf.FloorToInt(rect.xMin / tileSpan));
            int right = Mathf.Min(resident.xMax, Mathf.FloorToInt(rect.xMax / tileSpan) + 1);
            int bottom = Mathf.Max(resident.yMin, Mathf.FloorToInt(rect.yMin / tileSpan));
            int top = Mathf.Min(resident.yMax, Mathf.FloorToInt(rect.yMax / tileSpan) + 1);
            for (int y = bottom; y < top; y++)
                for (int x = left; x < right; x++) changedTiles.Add(new Vector2Int(x, y));
        }

        // An initially static sprite is promoted on the first movement. Discard
        // its old static cells including the halo so it cannot reappear on return.
        private void Promote(Rect old)
        {
            if (stagedSpan > 0) DropStaging();
            expired.Clear();
            foreach (var key in tiles.Keys)
                if (old.Overlaps(new Rect(key.x * tileSpan, key.y * tileSpan, tileSpan, tileSpan)))
                    expired.Add(key);
            foreach (var key in expired)
            {
                tiles[key]?.Release();
                tiles.Remove(key);
            }
            if (expired.Count != 0) resident = default;
        }

        internal void TrackMotion()
        {
            bool moved = false;
            for (int i = 0; i < proxies.Count; i++)
            {
                Proxy obj = proxies[i];
                var renderer = obj.source;
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                {
                    dirty = true;
                    return;
                }
                var matrix = renderer.localToWorldMatrix;
                if (!(renderer is SpriteRenderer sr))
                {
                    if (matrix != obj.matrix) { dirty = true; return; }
                    continue;
                }
                bool mirror = sr.flipX ^ (matrix.m00 < 0);
                bool transformed = Mathf.Abs(matrix.m01) > .00001f || Mathf.Abs(matrix.m10) > .00001f ||
                    (sr.flipY ^ (matrix.m11 < 0));
                bool newOutline = transformed != obj.transformed ||
                    (transformed && (matrix != obj.matrix || sr.flipX != obj.flipX));
                if (!sr.sprite || sr.color.a < .2f || sr.drawMode != SpriteDrawMode.Simple ||
                    (newOutline && !obj.ground))
                {
                    dirty = true;
                    return;
                }
                float lift = obj.ground ? Mathf.Max(0, obj.volume.GroundY(sr.bounds) - obj.ground.position.y) : obj.lift;
                if (lift == obj.lift && matrix == obj.matrix && sr.sprite == obj.sprite && (transformed || mirror == obj.mirror)) continue;
                if (obj.moving) MarkMoving(Footprint(obj));
                else Promote(Footprint(obj));

                if (newOutline || sr.sprite != obj.sprite)
                {
                    // Reuse the same volume cache as Scan for animation frames.
                    if ((transformed && !obj.ground) || volumes.Count >= 512) { dirty = true; return; }
                    // Only rotated captures are private. Retire the previous frame
                    // without invalidating the entire scene during a falling animation.
                    if (obj.transformed && surfaceMaps.Remove(obj.volume, out var maps))
                    {
                        VfxResources.Release(maps.data);
                        VfxResources.Release(maps.normal);
                    }
                    int count = proxies.Count;
                    Register(sr, roofs);
                    if (proxies.Count == count) { dirty = true; return; }
                    int id = obj.id;
                    obj = proxies[count];
                    proxies.RemoveAt(count);
                    obj.id = id;
                    lift = obj.lift;
                }
                obj.lift = lift;
                obj.moving = true;
                obj.matrix = matrix;
                obj.bounds = sr.bounds;
                obj.order = new SurfaceOrder(sr, obj.bounds);
                obj.mirror = mirror;
                if (obj.bounds.size.x < .0001f || obj.bounds.size.y < .0001f) { dirty = true; return; }
                proxies[i] = obj;
                MarkMoving(Footprint(obj));
                moved = true;
            }
            if (!moved) return;
            SortProxies();
            rebake = true;
        }

        // A second interval field preserves gaps between moving and static
        // blockers. Only dirty tiles are cleared and recomposed, including
        // every other moving object that intersects the same tile.
        internal void UpdateMovingField()
        {
            movingVisible = false;
            foreach (var obj in proxies)
                if (obj.moving && extent.Overlaps(Footprint(obj))) { movingVisible = true; break; }
            if (!movingVisible)
            {
                changedTiles.Clear();
                rebuildMoving = true;
                return;
            }
            if (!movingHeight || movingHeight.width != width || movingHeight.height != height ||
                !movingHeight.IsCreated() || !movingOwner || !movingOwner.IsCreated())
            {
                ReleaseMovingField();
                movingHeight = Target(width, height, RenderTextureFormat.ARGBHalf);
                movingOwner = Target(width, height, RenderTextureFormat.RGFloat);
                heightPatch = DataTexture(TileSize, TileSize);
                ownerPatch = DataTexture(TileSize, TileSize, TextureFormat.RGFloat);
                rebuildMoving = true;
            }

            if (rebuildMoving)
            {
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = movingHeight;
                    GL.Clear(false, true, Color.clear);
                    RenderTexture.active = movingOwner;
                    GL.Clear(false, true, Color.clear);
                }
                finally { RenderTexture.active = previous; }
                changedTiles.Clear();
                foreach (var obj in proxies)
                    if (obj.moving) MarkMoving(Footprint(obj));
                rebuildMoving = false;
            }

            foreach (var key in changedTiles)
            {
                System.Array.Clear(field, 0, field.Length);
                System.Array.Clear(casterIds, 0, casterIds.Length);
                var area = new Rect(key.x * tileSpan, key.y * tileSpan, tileSpan, tileSpan);
                foreach (var obj in proxies)
                    if (obj.moving && area.Overlaps(Footprint(obj)))
                        Rasterize(obj, area, TileSize, TileSize, Gain(obj), field, casterIds);

                long start = Clock.GetTimestamp();
                heightPatch.SetPixels(field);
                heightPatch.Apply(false, false);
                ownerPatch.SetPixelData(casterIds, 0);
                ownerPatch.Apply(false, false);
                int x = (key.x - resident.x) * TileSize, y = (key.y - resident.y) * TileSize;
                Graphics.CopyTexture(heightPatch, 0, 0, 0, 0, TileSize, TileSize, movingHeight, 0, 0, x, y);
                Graphics.CopyTexture(ownerPatch, 0, 0, 0, 0, TileSize, TileSize, movingOwner, 0, 0, x, y);
                uploadMs += Elapsed(start);
            }
            changedTiles.Clear();
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

namespace TidalResonance.VFX
{
    // One silhouette per camera, shared by its fog and lighting passes.
    internal sealed class MapCoverage : System.IDisposable
    {
        internal Shader shader;
        internal int cullingMask = -1;
        internal System.Func<GameObject, bool> hidden;
        private bool dirty = true, hasTilemaps, hasWater;
        internal bool HasGrass { get; private set; }
        private RenderTexture mask;
        private Rect area;

        internal bool Excluded(Renderer renderer) => !renderer.enabled || renderer.forceRenderingOff ||
            (cullingMask & (1 << renderer.gameObject.layer)) == 0 || hidden?.Invoke(renderer.gameObject) == true;

        internal void Invalidate() => dirty = true;

        public void Dispose()
        {
            VfxResources.Release(mask);
            mask = null;
            HasGrass = false;
            dirty = true;
        }

        internal void Bind(Material material, Rect view)
        {
            if (dirty || (mask && !mask.IsCreated())) Rebuild();
            // Sprite-only scenes have no tile boundary to clip against.
            var fallback = hasTilemaps ? Texture2D.blackTexture : Texture2D.whiteTexture;
            material.SetTexture("_MapMask", mask ? (Texture)mask : fallback);
            material.SetFloat("_HasCreek", mask && hasWater ? 1 : 0);
            material.SetVector("_MapUV", mask ? new Vector4((view.x - area.x) / area.width,
                (view.y - area.y) / area.height, view.width / area.width, view.height / area.height)
                : new Vector4(0, 0, 1, 1));
        }

        private void Rebuild()
        {
            var batches = new Dictionary<(int layer, int order, Sprite sprite, float water), List<Matrix4x4>>();
            var grass = HeightShapeLibrary.GrassTiles();
            HasGrass = false;
            hasWater = false;
            Bounds bounds = default;
            var renderers = Object.FindObjectsByType<TilemapRenderer>(FindObjectsSortMode.None);
            hasTilemaps = false;
            foreach (var renderer in renderers)
            {
                if (Excluded(renderer)) continue;
                hasTilemaps = true;
                var map = renderer.GetComponent<Tilemap>();
                if (!map || map.color.a <= 0 || map.GetUsedTilesCount() == 0) continue;
                var shore = renderer.GetComponent<ShoreWater>();
                float water = shore && shore.isActiveAndEnabled ? shore.TileWaterMask : -1;
                hasWater |= water >= 0;
                int layer = SortingLayer.GetLayerValueFromID(renderer.sortingLayerID);
                // Range queries skip empty cells even on sparsely painted maps.
                var first = map.cellBounds.min;
                var last = map.cellBounds.max - Vector3Int.one;
                int count = map.GetTilesRangeCount(first, last);
                if (count == 0) continue;
                var cells = new Vector3Int[count];
                int used = map.GetTilesRangeNonAlloc(first, last, cells, new TileBase[count]);
                for (int i = 0; i < used; i++)
                {
                    var cell = cells[i];
                    var sprite = map.GetSprite(cell);
                    if (!sprite || map.GetColor(cell).a <= 0) continue;
                    var matrix = RoofSilhouette.CellMatrix(map, cell);
                    var b = sprite.bounds;
                    if (batches.Count == 0) bounds = new Bounds(matrix.MultiplyPoint3x4(b.center), Vector3.zero);
                    bounds.Encapsulate(matrix.MultiplyPoint3x4(b.min));
                    bounds.Encapsulate(matrix.MultiplyPoint3x4(b.max));
                    bounds.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(b.min.x, b.max.y)));
                    bounds.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(b.max.x, b.min.y)));
                    var key = (layer, renderer.sortingOrder, sprite, water);
                    if (!batches.TryGetValue(key, out var instances))
                        batches[key] = instances = new List<Matrix4x4>();
                    instances.Add(matrix);
                }
            }

            VfxResources.Release(mask);
            mask = null;
            dirty = false;
            if (batches.Count == 0 || bounds.size.x <= 0 || bounds.size.y <= 0) return;
            if (!shader || !shader.isSupported) return;
            area = new Rect(bounds.min, bounds.size);
            float scale = Mathf.Min(64, Mathf.Min(4096, SystemInfo.maxTextureSize) / Mathf.Max(area.width, area.height));
            HasGrass = grass != null && batches.Keys.Any(key => grass.Contains(key.sprite));
            var format = !hasWater && !HasGrass ? RenderTextureFormat.R8 :
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RG16)
                    ? RenderTextureFormat.RG16 : RenderTextureFormat.ARGB32;
            mask = new RenderTexture(Mathf.CeilToInt(area.width * scale), Mathf.CeilToInt(area.height * scale),
                0, format, RenderTextureReadWrite.Linear)
            {
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave
            };
            var stamp = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            var previous = RenderTexture.active;
            GL.PushMatrix();
            try
            {
                RenderTexture.active = mask;
                GL.Clear(false, true, Color.black);
                GL.LoadOrtho();
                int pass = stamp.FindPass("MapSilhouette");
                // G stores the top visible tile: plain ground, grass or open water.
                foreach (var batch in batches.OrderBy(b => b.Key.layer).ThenBy(b => b.Key.order))
                {
                    var sprite = batch.Key.sprite;
                    stamp.SetFloat("_MaskWater", batch.Key.water);
                    stamp.SetFloat("_MaskGrass", HasGrass && grass.Contains(sprite) ? 1 : 0);
                    var vertices = sprite.vertices;
                    var uv = sprite.uv;
                    var triangles = sprite.triangles;
                    stamp.SetTexture("_MaskSprite", sprite.texture);
                    if (!stamp.SetPass(pass)) continue;
                    GL.Begin(GL.TRIANGLES);
                    foreach (var matrix in batch.Value)
                    foreach (int j in triangles)
                    {
                        var p = matrix.MultiplyPoint3x4(vertices[j]);
                        GL.TexCoord2(uv[j].x, uv[j].y);
                        GL.Vertex3((p.x - area.x) / area.width, (p.y - area.y) / area.height, 0);
                    }
                    GL.End();
                }
            }
            finally
            {
                GL.PopMatrix();
                RenderTexture.active = previous;
                VfxResources.Release(stamp);
            }
        }
    }
}

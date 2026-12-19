using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

namespace TidalResonance.Editor
{
    // One world-space silhouette for both Scene overlays. Camera movement only
    // changes the lookup transform. Transparent tile pixels and empty cells stay clear.
    internal static class PreviewMapCoverage
    {
        private static int users;
        private static bool dirty;
        private static bool hasTilemaps;
        private static RenderTexture mask;
        private static Rect area;

        internal static void Acquire()
        {
            if (++users != 1) return;
            dirty = true;
            EditorApplication.hierarchyChanged += Invalidate;
            EditorApplication.projectChanged += Invalidate;
            Undo.undoRedoPerformed += Invalidate;
            SceneVisibilityManager.visibilityChanged += Invalidate;
            Tilemap.tilemapTileChanged += TilesChanged;
            ObjectChangeEvents.changesPublished += ObjectsChanged;
        }

        internal static void Release()
        {
            if (--users != 0) return;
            EditorApplication.hierarchyChanged -= Invalidate;
            EditorApplication.projectChanged -= Invalidate;
            Undo.undoRedoPerformed -= Invalidate;
            SceneVisibilityManager.visibilityChanged -= Invalidate;
            Tilemap.tilemapTileChanged -= TilesChanged;
            ObjectChangeEvents.changesPublished -= ObjectsChanged;
            Object.DestroyImmediate(mask);
            mask = null;
        }

        private static void Invalidate() => dirty = true;
        private static void TilesChanged(Tilemap map, Tilemap.SyncTile[] tiles) => Invalidate();

        private static void ObjectsChanged(ref ObjectChangeEventStream stream)
        {
            for (int i = 0; i < stream.length; i++)
            {
                if (stream.GetEventType(i) != ObjectChangeKind.ChangeGameObjectOrComponentProperties) continue;
                stream.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                if (!change.scene.IsValid()) continue;
                var target = EditorUtility.InstanceIDToObject(change.instanceId);
                if (target is Tilemap || target is TilemapRenderer || target is Grid ||
                    (target is Transform t && t.GetComponentInChildren<Tilemap>(true)))
                {
                    Invalidate();
                    break;
                }
            }
        }

        internal static void Bind(Material material, Rect view)
        {
            if (dirty || (mask && !mask.IsCreated())) Rebuild();
            // Sprite-only scenes have no tile boundary to clip against.
            var fallback = hasTilemaps ? Texture2D.blackTexture : Texture2D.whiteTexture;
            material.SetTexture("_MapMask", mask ? (Texture)mask : fallback);
            material.SetVector("_MapUV", mask ? new Vector4((view.x - area.x) / area.width,
                (view.y - area.y) / area.height, view.width / area.width, view.height / area.height)
                : new Vector4(0, 0, 1, 1));
        }

        private static void Rebuild()
        {
            var batches = new Dictionary<Sprite, List<Matrix4x4>>();
            Bounds bounds = default;
            var renderers = Object.FindObjectsByType<TilemapRenderer>(FindObjectsSortMode.None);
            hasTilemaps = renderers.Length != 0;
            foreach (var renderer in renderers)
            {
                if (!renderer.enabled || renderer.forceRenderingOff ||
                    SceneVisibilityManager.instance.IsHidden(renderer.gameObject)) continue;
                var map = renderer.GetComponent<Tilemap>();
                if (!map || map.color.a <= 0 || map.GetUsedTilesCount() == 0) continue;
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
                    if (!batches.TryGetValue(sprite, out var instances))
                        batches[sprite] = instances = new List<Matrix4x4>();
                    instances.Add(matrix);
                }
            }

            Object.DestroyImmediate(mask);
            mask = null;
            dirty = false;
            if (batches.Count == 0 || bounds.size.x <= 0 || bounds.size.y <= 0) return;
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath);
            if (!shader || !shader.isSupported) return;
            area = new Rect(bounds.min, bounds.size);
            float scale = Mathf.Min(64, Mathf.Min(4096, SystemInfo.maxTextureSize) / Mathf.Max(area.width, area.height));
            mask = new RenderTexture(Mathf.CeilToInt(area.width * scale), Mathf.CeilToInt(area.height * scale),
                0, RenderTextureFormat.R8, RenderTextureReadWrite.Linear)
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
                foreach (var batch in batches)
                {
                    var sprite = batch.Key;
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
                Object.DestroyImmediate(stamp);
            }
        }
    }
}

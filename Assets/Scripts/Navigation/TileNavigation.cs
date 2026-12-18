using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

namespace TidalResonance.Navigation
{
    public sealed class GridSample
    {
        public readonly List<Vector2> Open = new List<Vector2>();
        public readonly List<Vector2> Blocked = new List<Vector2>();
        internal readonly List<NavMeshBuildSource> Sources = new List<NavMeshBuildSource>();
        internal Bounds LocalBounds;
        public Vector2 CellSize { get; internal set; }
        public int ColliderCount { get; internal set; }
        public string Error { get; internal set; }
        public override string ToString() => Error ??
            $"采样 {Open.Count + Blocked.Count} 格，候选通行 {Open.Count} 格，阻挡 {Blocked.Count} 格，命中 {ColliderCount} 个碰撞体";
    }

    internal static class TileNavigation
    {
        public static GridSample Scan(NavMeshSurface surface, Tilemap grid, Rect area)
        {
            var result = new GridSample();
            if (!surface || !grid || !grid.layoutGrid || grid.cellLayout != GridLayout.CellLayout.Rectangle)
            {
                result.Error = "请指定 NavMeshSurface 和矩形 Grid 下的 NavigationGrid。";
                return result;
            }
            var frame = surface.transform;
            Vector2 pitch = Vector2.Scale(grid.layoutGrid.cellSize, grid.transform.lossyScale);
            if (frame.up != Vector3.back || frame.right != Vector3.right)
            {
                result.Error = "NavMeshSurface 的世界旋转需为 (-90, 0, 0)。";
                return result;
            }
            int layer = LayerMask.NameToLayer("SceneObjects");
            if (layer < 0)
            {
                result.Error = "缺少 SceneObjects 图层。";
                return result;
            }
            if (!(area.width > 0 && area.height > 0 && pitch.x > 0 && pitch.y > 0) ||
                !float.IsFinite(area.x + area.y + area.width + area.height + pitch.x + pitch.y))
            {
                result.Error = "采样范围及 Grid 的 XY 格子尺寸必须为正数。";
                return result;
            }
            float nx = Mathf.Ceil(area.width / pitch.x);
            float ny = Mathf.Ceil(area.height / pitch.y);
            if (nx * ny > 2000000)
            {
                result.Error = "单次采样超过 200 万格，请缩小范围或增大 Cell Size。";
                return result;
            }
            var scene = surface.gameObject.scene;
            var physics = scene.GetPhysicsScene2D();
            Physics2D.SyncTransforms();
            var filter = new ContactFilter2D();
            filter.SetLayerMask(1 << layer);
            filter.useTriggers = false;
            var hits = new Collider2D[16];
            var found = new HashSet<Collider2D>();
            // Fit whole cells to the rectangle using Grid spacing as the maximum pitch.
            result.CellSize = new Vector2(area.width / nx, area.height / ny);
            var inverse = Quaternion.Inverse(frame.rotation);

            bool Blocked(Vector2 center)
            {
                // A slightly inset box avoids treating mere edge contact as an occupied neighbour.
                int count;
                while (true)
                {
                    count = physics.OverlapBox(center, result.CellSize * .999f, 0, filter, hits);
                    if (count < hits.Length) break;
                    System.Array.Resize(ref hits, hits.Length * 2);
                }
                bool occupied = false;
                for (int i = 0; i < count; i++)
                {
                    var hit = hits[i];
                    if (!hit || !hit.isActiveAndEnabled || hit.isTrigger || hit.gameObject.scene != scene ||
                        hit.gameObject == grid.gameObject) continue;
                    var body = hit.attachedRigidbody;
                    if (body && (body.bodyType != RigidbodyType2D.Static || !body.simulated)) continue;
                    found.Add(hit);
                    occupied = true;
                }
                return occupied;
            }

            // Contiguous runs make fewer Recast sources than a box per cell.
            var step = result.CellSize;
            for (int y = 0; y < ny; y++)
            {
                int first = 0;
                float cy = area.yMin + (y + .5f) * step.y;
                for (int x = 0; x <= nx; x++)
                {
                    if (x < nx)
                    {
                        var center = new Vector2(area.xMin + (x + .5f) * step.x, cy);
                        if (!Blocked(center))
                        {
                            result.Open.Add(center);
                            continue;
                        }
                        result.Blocked.Add(center);
                    }
                    if (first < x)
                    {
                        var size = new Vector3((x - first) * step.x, .2f, step.y);
                        var middle = new Vector3(area.xMin + (first + x) * .5f * step.x, cy, 0);
                        middle.z = frame.position.z + size.y * .5f;
                        var strip = new Bounds(inverse * (middle - frame.position), size);
                        if (result.Sources.Count == 0) result.LocalBounds = strip;
                        else result.LocalBounds.Encapsulate(strip);
                        result.Sources.Add(new NavMeshBuildSource
                        {
                            shape = NavMeshBuildSourceShape.Box,
                            size = size,
                            transform = Matrix4x4.TRS(middle, frame.rotation, Vector3.one),
                            area = surface.defaultArea
                        });
                    }
                    first = x + 1;
                }
            }
            result.ColliderCount = found.Count;
            return result;
        }

        public static NavMeshData Build(NavMeshSurface surface, GridSample sample)
        {
            if (!surface || sample.Error != null || sample.Sources.Count == 0) return null;
            var settings = surface.GetBuildSettings();
            var bounds = sample.LocalBounds;
            bounds.Expand(new Vector3(1, settings.agentHeight * 2 + 1, 1));
            return NavMeshBuilder.BuildNavMeshData(settings, sample.Sources, bounds,
                surface.transform.position, surface.transform.rotation);
        }
    }
}

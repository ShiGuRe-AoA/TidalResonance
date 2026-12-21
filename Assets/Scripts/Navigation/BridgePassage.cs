using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.Navigation
{
    // Align the marker with the centre of the walkable deck, excluding the rails.
    [DefaultExecutionOrder(-600), DisallowMultipleComponent]
    public sealed class BridgePassage : MonoBehaviour
    {
        [SerializeField] private Tilemap water;
        [SerializeField] private Vector2Int size = new Vector2Int(2, 6);
        private readonly Dictionary<Vector3Int, Tile.ColliderType> saved = new();
        private Tilemap applied;
        private BoundsInt region;

        private BoundsInt Cells()
        {
            var center = water.transform.InverseTransformPoint(transform.position);
            var pitch = water.layoutGrid.cellSize;
            var first = water.LocalToCell(center - new Vector3(
                (size.x - 1) * pitch.x, (size.y - 1) * pitch.y, 0) * .5f);
            return new BoundsInt(first.x, first.y, 0, size.x, size.y, 1);
        }

        private void OnValidate() => size = Vector2Int.Max(size, Vector2Int.one);
        private void OnEnable() => Apply();
        private void OnDisable() => Restore();

        private void FixedUpdate()
        {
            if (water != applied || (water && !region.Equals(Cells())))
            {
                Restore();
                Apply();
            }
            else if (applied)
            {
                // A RuleTile refresh can regenerate collider types without moving the bridge.
                OpenDeck();
            }
        }

        internal void Apply()
        {
            if (!water || applied) return;
            applied = water;
            region = Cells();
            OpenDeck();
        }

        private void OpenDeck()
        {
            bool changed = false;
            foreach (var cell in region.allPositionsWithin)
            {
                var original = water.GetColliderType(cell);
                if (original == Tile.ColliderType.None) continue;
                saved[cell] = original;
                changed = true;
                water.SetColliderType(cell, Tile.ColliderType.None);
            }
            if (changed) Flush(water);
        }

        internal void Restore()
        {
            if (applied)
            {
                foreach (var pair in saved)
                    if (applied.HasTile(pair.Key) && applied.GetColliderType(pair.Key) == Tile.ColliderType.None)
                        applied.SetColliderType(pair.Key, pair.Value);
                Flush(applied);
            }
            applied = null;
            saved.Clear();
        }

        private static void Flush(Tilemap map)
        {
            if (map.TryGetComponent<TilemapCollider2D>(out var collider))
                collider.ProcessTilemapChanges();
        }

        private void OnDrawGizmosSelected()
        {
            if (!water) return;
            var cells = Cells();
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireCube(water.CellToWorld(cells.min) +
                (water.CellToWorld(cells.max) - water.CellToWorld(cells.min)) * .5f,
                water.CellToWorld(cells.max) - water.CellToWorld(cells.min));
        }
    }
}

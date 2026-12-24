using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace TidalResonance.VFX
{
    // Use sub-asset references so different slices of one sheet can have different roles.
    public sealed class HeightShapeLibrary : ScriptableObject
    {
        [System.Serializable]
        public struct Group
        {
            public LightShape shape;
            public Sprite[] sprites;
        }

        public Group[] objects;
        public Group[] tiles;
        [Tooltip("接收草形投影的地面瓦片。只添加整格草地，不改变遮挡物分类。")]
        public Sprite[] grassTiles;
        private Dictionary<Sprite, LightShape> objectIndex, tileIndex;
        private static HeightShapeLibrary current;

        private void OnValidate() => objectIndex = tileIndex = null;

        internal static HashSet<Sprite> GrassTiles()
        {
            if (!current) current = Resources.Load<HeightShapeLibrary>("HeightShapes");
            return current && current.grassTiles != null ? new HashSet<Sprite>(current.grassTiles) : null;
        }

        private static Dictionary<Sprite, LightShape> Index(Group[] groups)
        {
            var index = new Dictionary<Sprite, LightShape>();
            if (groups != null)
                foreach (var group in groups)
                    if (group.sprites != null)
                        foreach (var sprite in group.sprites)
                            if (sprite) index[sprite] = group.shape;
            return index;
        }

        internal static LightShape Lookup(Sprite sprite, bool tile = false)
        {
            if (!sprite) return LightShape.Auto;
            if (!current) current = Resources.Load<HeightShapeLibrary>("HeightShapes");
            if (!current) return LightShape.Auto;
            var index = tile ? (current.tileIndex ??= Index(current.tiles))
                             : (current.objectIndex ??= Index(current.objects));
            return index.TryGetValue(sprite, out var shape) ? shape : LightShape.Auto;
        }

        internal static bool ContainsTiles(Tilemap map, LightShape filter = LightShape.Auto)
        {
            var used = new Sprite[map.GetUsedSpritesCount()];
            int count = map.GetUsedSpritesNonAlloc(used);
            for (int i = 0; i < count; i++)
            {
                var shape = Lookup(used[i], true);
                if (shape != LightShape.Auto && shape != LightShape.Ignore &&
                    (filter == LightShape.Auto || filter == shape)) return true;
            }
            return false;
        }
    }
}

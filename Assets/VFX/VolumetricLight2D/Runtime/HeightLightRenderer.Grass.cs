using UnityEngine;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer
    {
        private const int GrassSize = 192;
        internal const int MaxGrassHeight = 15;
        private const float GrassPixelsPerUnit = 100;
        private Texture2D grassOffsets;
        private int bakedGrassHeight, bakedGrassWidth;

        internal void BindGrass(bool hasGrass)
        {
            int height = hasGrass ? Mathf.Clamp(settings.grassHeight, 0, MaxGrassHeight) : 0;
            if (height == 0)
            {
                material.SetVector("_GrassParams", Vector4.zero);
                return;
            }
            int width = Mathf.Clamp(settings.grassWidth, 1, 4);
            if (!grassOffsets || height != bakedGrassHeight || width != bakedGrassWidth)
            {
                VfxResources.Release(grassOffsets);
                grassOffsets = new Texture2D(GrassSize, GrassSize, TextureFormat.RGBA32, false, true)
                {
                    name = "Grass shadow offsets", hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat
                };
                grassOffsets.SetPixels32(GrassField(height, width));
                grassOffsets.Apply(false, true);
                bakedGrassHeight = height;
                bakedGrassWidth = width;
            }
            material.SetTexture("_GrassOffsets", grassOffsets);
            material.SetVector("_GrassParams", new Vector4(GrassPixelsPerUnit / GrassSize,
                1f / GrassPixelsPerUnit, settings.grassTips ? 1 : 0, 0));
        }

        // Bake the prototype's tufts once. A blade crossing a tile edge wraps
        // around to the other side. World Y points up, unlike HTML canvas Y.
        private static Color32[] GrassField(int height, int width)
        {
            uint seed = 9183;
            float Random01()
            {
                seed = unchecked(seed * 1664525u + 1013904223u);
                return (seed >> 8) / 16777216f;
            }
            int Index(int x, int y) => (y % GrassSize) * GrassSize + (x + GrassSize) % GrassSize;
            var field = new Color32[GrassSize * GrassSize];
            for (int i = 0; i < field.Length; ++i) field[i] = new Color32(128, 128, 0, 255);
            for (int y = 0; y < GrassSize; y += 3)
            for (int x = 0; x < GrassSize; x += 3 + (int)(5 * Random01()))
            {
                int root = y + (int)(3 * Random01());
                int lean = Random01() < .5f ? -1 : 1;
                int count = 2 + (int)(3 * Random01());
                for (int i = 0; i < count; ++i)
                {
                    int h = Mathf.RoundToInt(height * (.32f + .68f * Random01()));
                    // Consume the same random sequence on every row at all widths.
                    // Space the tufts horizontally without changing their lean or height.
                    if (x * width >= GrassSize) continue;
                    int slope = i == 0 ? -lean : i == 1 ? 0 : lean;
                    for (int dy = 1; dy <= h; ++dy)
                    {
                        int dx = Mathf.RoundToInt(slope * dy * .44f);
                        var offset = new Color32((byte)(128 - dx), (byte)(128 - dy), 0, 255);
                        for (int column = 0; column < width; ++column)
                            field[Index((x + i) * width + dx + column, root + dy)] = offset;
                    }
                }
            }
            for (int i = 0; i < field.Length; ++i)
            {
                int dy = 128 - field[i].g;
                if (dy < height * .7f || Random01() > .05f) continue;
                int x = i % GrassSize, y = i / GrassSize;
                field[i].b = 255;
                if (dy >= 2) field[Index(x, y + GrassSize - 1)].b = 255;
                if (Random01() < .35f) field[Index(x + 1, y + 1)].b = 255;
            }
            return field;
        }
    }
}

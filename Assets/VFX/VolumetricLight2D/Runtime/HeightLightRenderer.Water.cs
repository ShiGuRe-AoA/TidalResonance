using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.VFX
{
    internal sealed partial class HeightLightRenderer
    {
        // The shore camera runs before the main pass. Keep only source-space
        // geometry between passes and resolve animated bounds at capture time.
        private readonly Dictionary<SpriteRenderer, SpriteVolume> shoreVolumes = new();
        private readonly Dictionary<RoofSilhouette, Texture2D> shoreArt = new();
        private readonly List<WaterEdge> decks = new();
        internal readonly List<WaterEdge> shores = new();

        internal readonly struct WaterEdge
        {
            internal readonly Renderer source;
            internal readonly Bounds bounds;
            internal readonly SpriteVolume volume;
            internal readonly bool mirror;
            internal readonly float foot, rise;

            internal WaterEdge(Renderer renderer, Bounds b, SpriteVolume data, bool flip)
            {
                source = renderer;
                bounds = b;
                volume = data;
                mirror = flip;
                foot = data.GroundY(b);
                rise = data.Shape == LightShape.Deck ? data.Peak * b.size.y / data.Image.H : 0;
            }
        }

        private void ClearShore()
        {
            foreach (var texture in shoreArt.Values) VfxResources.Release(texture);
            shoreArt.Clear();
            shoreVolumes.Clear();
            shores.Clear();
            decks.Clear();
        }

        internal bool TryFoot(SpriteRenderer sprite, out float foot)
        {
            foot = 0;
            if (!shoreVolumes.TryGetValue(sprite, out var volume)) return false;
            var anchor = GroundAnchor(sprite);
            foot = anchor ? anchor.position.y : volume.GroundY(sprite.bounds);
            return true;
        }

        internal float DeckRise(Vector2 point)
        {
            foreach (var deck in decks)
            {
                var b = deck.bounds;
                if (Mathf.Abs(point.x - b.center.x) > b.extents.x ||
                    Mathf.Abs(point.y - b.center.y) > b.extents.y) continue;
                var image = deck.volume.Image;
                int u = Mathf.Clamp((int)((point.x - b.min.x) * image.W / b.size.x), 0, image.W - 1);
                int v = Mathf.Clamp((int)((b.max.y - point.y) * image.H / b.size.y), 0, image.H - 1);
                if (image.Has(v * image.W + (deck.mirror ? image.W - 1 - u : u))) return deck.rise;
            }
            return 0;
        }

        internal Texture2D ShoreArt(RoofSilhouette image)
        {
            if (shoreArt.TryGetValue(image, out var art)) return art;
            art = new Texture2D(image.W, image.H, TextureFormat.RGBA32, false, false)
            {
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            art.SetPixels32(image.Pixels);
            art.Apply(false, true);
            shoreArt.Add(image, art);
            return art;
        }
    }
}

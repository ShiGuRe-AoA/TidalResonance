using UnityEngine;
using static UnityEngine.Mathf;

namespace TidalResonance.Editor
{
    // Temporary CL_Town cutouts. Coordinates are in the original upright sprite,
    // before instance scale and horizontal reflection. Replace with the artwork.
    internal static class DemoFlatRoof
    {
        private const string Sheet = "sprite_c5fe613597e29b348a777b5fa3a047a0_";
        internal const string ClockTower = Sheet + "21300004";
        internal const string Shop = Sheet + "21300126";

        // Screen y = depth - height. A cornice projects partly forward
        // and partly down. Use that same split for its slope and position.
        private const float Rise = .75f;

        // Front rows of the platform, lower cornice and wall foot. The clipped
        // corners recede half a row per column without tilting the platform.
        private readonly struct Tier
        {
            internal readonly int rear, deck, eave, foot, corner, rim;
            internal float Height => foot - eave + Rise * (eave - deck);

            internal Tier(int rear, int deck, int eave, int foot, int corner, int rim)
            {
                this.rear = rear;
                this.deck = deck;
                this.eave = eave;
                this.foot = foot;
                this.corner = corner;
                this.rim = rim;
            }

            internal float Recess(int side) => Max(0, corner - side) * .5f;
        }

        internal static bool Matches(RoofSilhouette image) =>
            (image.SpriteKey == ClockTower && image.W == 186 && image.H == 261) ||
            (image.SpriteKey == Shop && image.W == 199 && image.H == 155);

        internal static bool TryBuild(RoofSilhouette image, int root, SpriteVolume.Sample[] data,
            int[] contacts, byte[] edges, float thickness)
        {
            if (!Matches(image)) return false;
            bool tower = image.SpriteKey == ClockTower;

            var lower = tower ? new Tier(42, 119, 150, 255, 33, 12) : new Tier(0, 70, 90, 146, 25, 0);
            var upper = new Tier(0, 50, 69, 112, 76, 58);
            for (int x = image.Left; x <= image.Right; x++)
            {
                int side = Min(x - image.Left, image.Right - x);
                float outward = x - image.Left < image.Right - x ? -1 : 1;
                int last = image.Last[x];
                if (last >= lower.foot - lower.Recess(side) - 2) contacts[x] = last;
                for (int y = image.First[x]; y <= last; y++)
                {
                    int i = y * image.W + x;
                    if (!image.Has(i)) continue;
                    // The clock sits on the lower deck. The visible strip in
                    // front of its foot belongs to that same horizontal plane.
                    bool clock = tower && side >= (y < 64 ? 47 : 49) && y <= upper.foot - upper.Recess(side);
                    var tier = clock ? upper : lower;
                    float baseZ = clock ? lower.Height : 0;
                    float recess = tier.Recess(side);
                    float row = y + recess;
                    float top = baseZ + tier.Height;
                    ref var s = ref data[i];
                    if (row >= tier.eave)
                    {
                        s.normal = new Vector3(recess > 0 ? outward * .5f : 0, -1, 0).normalized;
                        s.z = baseZ + Max(0, tier.foot - row);
                    }
                    else
                    {
                        // The narrow sloping rim wraps around the front and sides.
                        float frontDrop = row - tier.deck;
                        float sideDrop = (tier.rim - side) * 2f;
                        float drop = Max(0, Max(frontDrop, sideDrop));
                        s.z = top - Rise * Min(drop, tier.eave - tier.deck);
                        if (drop == 0) s.normal = Vector3.forward;
                        else if (sideDrop > frontDrop) s.normal = new Vector3(outward * 2 * Rise, 0, 1).normalized;
                        else s.normal = new Vector3(recess > 0 ? outward * .5f : 0, -1, (1 - Rise) / Rise).normalized;
                        if (row >= tier.eave - 1) edges[i] = 1;
                    }

                    // Recover ground depth from the same surface used for lighting.
                    s.front = y - root + s.z;
                    float depth = Max(0, tier.foot - tier.Height - tier.rear - 2 * recess);
                    float wall = baseZ + tier.foot - recess - root;
                    s.back = Min(s.front, wall - depth * thickness);
                }
            }
            return true;
        }
    }
}

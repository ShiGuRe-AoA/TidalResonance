using UnityEngine;
using UnityEngine.UI;

namespace TidalResonance
{
    // Draw the two resizable plates with the same clipped corners and thin metallic inlay.
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class DialogFrame : MaskableGraphic
    {
        [SerializeField] private bool namePlate;
        [SerializeField] private Color accent = new Color32(245, 203, 128, 255);

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var r = GetPixelAdjustedRect();
            if (r.width < 48 || r.height < 48) return;

            float cut = namePlate ? 13 : 19;
            var edge = new Color32(10, 29, 46, 240);
            var inner = namePlate ? accent : (Color)new Color32(133, 196, 201, 210);
            var top = color;
            var bottom = Color.Lerp(top, new Color(.013f, .04f, .12f, top.a), .52f);

            Vector2 Point(int i, float d)
            {
                float c = cut - d * .55f;
                float x = i < 4 ? r.xMin + d : r.xMax - d;
                float y = (i >= 2 && i < 6) ? r.yMax - d : r.yMin + d;
                if (i == 0 || i == 3 || i == 4 || i == 7) x += i < 4 ? c : -c;
                else y += i == 1 || i == 6 ? c : -c;
                return new Vector2(x, y);
            }

            void Ring(float a, float b, Color ink)
            {
                for (int i = 0; i < 8; i++)
                {
                    int j = (i + 1) % 8;
                    Quad(mesh, Point(i, a), Point(j, a), Point(j, b), Point(i, b), ink);
                }
            }

            Ring(0, 3, edge);
            Ring(3, 5, inner);
            int start = mesh.currentVertCount;
            for (int i = 0; i < 8; i++)
                mesh.AddVert(Point(i, 5), i >= 2 && i < 6 ? top : bottom, Vector2.zero);
            for (int i = 1; i < 7; i++) mesh.AddTriangle(start, start + i, start + i + 1);
            Ring(10, 11, new Color(inner.r, inner.g, inner.b, .4f));

            for (int side = -1; side <= 1; side += 2)
            {
                float x = r.center.x + side * (r.width / 2 - (namePlate ? 30 : 32));
                float y = namePlate ? r.center.y : r.yMin + 11;
                var p = new Vector2(x, y);
                var dx = Vector2.right * (namePlate ? 7 : 6);
                var dy = Vector2.up * (namePlate ? 8 : 5);
                Quad(mesh, p - dx, p + dy, p + dx, p - dy, accent);
                if (!namePlate)
                {
                    var a = p - Vector2.right * side * 11;
                    var b = p - Vector2.right * side * 92;
                    Quad(mesh, a - Vector2.up, a + Vector2.up, b + Vector2.up, b - Vector2.up, accent);
                }
            }
        }

        private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color ink)
        {
            int i = mesh.currentVertCount;
            mesh.AddVert(a, ink, Vector2.zero);
            mesh.AddVert(b, ink, Vector2.zero);
            mesh.AddVert(c, ink, Vector2.zero);
            mesh.AddVert(d, ink, Vector2.zero);
            mesh.AddTriangle(i, i + 1, i + 2);
            mesh.AddTriangle(i + 2, i + 3, i);
        }
    }
}

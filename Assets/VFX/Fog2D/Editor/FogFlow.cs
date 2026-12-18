using System;
using UnityEngine;
using Complex = System.Numerics.Complex;

namespace TidalResonance.Editor
{
    // Same periodic spectrum as the HTML preview. RG = curl, B = cloud pattern.
    internal static class FogFlow
    {
        private const int N = 256;

        internal static Texture2D Create()
        {
            var spectrum = new Complex[N * N];
            uint seed = 137;
            for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int i = y * N + x, mirror = (N - y) % N * N + (N - x) % N;
                if (i >= mirror || x == N / 2 || y == N / 2) continue;
                double kx = Math.Min(x, N - x) * 1.18, ky = Math.Min(y, N - y);
                double band = (Math.Sqrt(kx * kx + ky * ky) - 5) / 2.1;
                seed = unchecked(seed * 1664525u + 1013904223u);
                spectrum[i] = Complex.FromPolarCoordinates(Math.Exp(-.5 * band * band),
                    2 * Math.PI * seed / 4294967296.0);
                spectrum[mirror] = Complex.Conjugate(spectrum[i]);
            }

            for (int i = 0; i < N; i++) Inverse(spectrum, i * N, 1);
            for (int i = 0; i < N; i++) Inverse(spectrum, i, N);

            float Height(int x, int y) => (float)spectrum[((y + N) % N) * N + (x + N) % N].Real;
            var curl = new Vector2[N * N];
            float peak = .0001f;
            for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                var v = new Vector2(Height(x, y + 1) - Height(x, y - 1), Height(x - 1, y) - Height(x + 1, y));
                curl[y * N + x] = v;
                peak = Mathf.Max(peak, v.magnitude);
            }
            var pixels = new Color32[N * N];
            for (int i = 0; i < pixels.Length; i++)
            {
                Vector2 v = curl[i] * (127 / peak);
                pixels[i] = new Color32((byte)Mathf.RoundToInt(128 + v.x), (byte)Mathf.RoundToInt(128 + v.y),
                    (byte)Math.Round(127.5 + 127.5 * Math.Tanh(spectrum[i].Real / 11)), 255);
            }
            var field = new Texture2D(N, N, TextureFormat.RGBA32, false, true)
            {
                name = "Fog FFT", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            field.SetPixels32(pixels);
            field.Apply(false, true);
            return field;
        }

        private static void Inverse(Complex[] values, int start, int stride)
        {
            for (int i = 1, j = 0; i < N; i++)
            {
                int bit = N >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i >= j) continue;
                int a = start + i * stride, b = start + j * stride;
                (values[a], values[b]) = (values[b], values[a]);
            }
            for (int size = 2; size <= N; size *= 2)
            for (int j = 0; j < size / 2; j++)
            {
                Complex factor = Complex.FromPolarCoordinates(1, 2 * Math.PI * j / size);
                for (int i = j; i < N; i += size)
                {
                    int a = start + i * stride, b = a + size / 2 * stride;
                    Complex delta = values[b] * factor;
                    values[b] = values[a] - delta;
                    values[a] += delta;
                }
            }
        }
    }
}

using System;
using UnityEngine;
using Complex = System.Numerics.Complex;

namespace TidalResonance.Editor
{
    // RG = curl, B = stationary damp patches.
    internal static class FogFlow
    {
        private const int N = 256;

        // Same five octaves as the dual-speed HTML preview. Keep the large tile
        // independent of the FFT so changing the mist cannot change the vortex.
        internal static Texture2D CreateMist()
        {
            const int size = 1024;
            var values = new float[size * size];
            uint seed = 127;
            for (int cells = 16, weight = 16; cells <= 256; cells *= 2, weight /= 2)
            {
                var grid = new float[cells * cells];
                for (int i = 0; i < grid.Length; i++)
                {
                    seed = unchecked(seed * 1664525u + 1013904223u);
                    grid[i] = seed / 4294967296f;
                }
                int span = size / cells;
                var blend = new float[span];
                for (int i = 0; i < span; i++)
                    blend[i] = Mathf.SmoothStep(0, 1, (float)i / span);
                for (int y = 0; y < size; y++)
                {
                    int row = y / span * cells;
                    int next = (row + cells) % grid.Length;
                    float t = blend[y % span];
                    for (int x = 0; x < size; x++)
                    {
                        int a = x / span, b = (a + 1) % cells;
                        float u = blend[x % span];
                        float top = Mathf.LerpUnclamped(grid[row + a], grid[row + b], u);
                        float bottom = Mathf.LerpUnclamped(grid[next + a], grid[next + b], u);
                        values[y * size + x] += weight * Mathf.LerpUnclamped(top, bottom, t);
                    }
                }
            }
            var pixels = new byte[values.Length];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)Mathf.RoundToInt(values[i] * (255f / 31));
            var texture = new Texture2D(size, size, TextureFormat.R8, true, true)
            {
                name = "Fog dual-speed mist", wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(true, true);
            return texture;
        }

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

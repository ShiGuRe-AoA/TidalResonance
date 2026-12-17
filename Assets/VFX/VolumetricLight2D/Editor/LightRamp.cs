using UnityEngine;

namespace TidalResonance.Editor
{
    // The picker uses sRGB, stops interpolate in OKLab and the preview blends in project space.
    internal static class LightRamp
    {
        internal const int Size = 256;
        private static readonly float[] Linear = BuildLinearTable();

        private static float[] BuildLinearTable()
        {
            var values = new float[256];
            for (int i = 0; i < values.Length; i++) values[i] = Mathf.GammaToLinearSpace(i / 255f);
            return values;
        }

        internal static float Luminance(Color32 c) =>
            .2126f * Linear[c.r] + .7152f * Linear[c.g] + .0722f * Linear[c.b];

        private static Vector3 ToLab(Color srgb)
        {
            Color c = srgb.linear;
            float l = Mathf.Pow(.41222147f*c.r + .53633254f*c.g + .05144599f*c.b, 1f/3);
            float m = Mathf.Pow(.21190350f*c.r + .68069955f*c.g + .10739696f*c.b, 1f/3);
            float s = Mathf.Pow(.08830246f*c.r + .28171884f*c.g + .62997870f*c.b, 1f/3);
            return new Vector3(.21045426f*l + .79361779f*m - .00407205f*s,
                1.97799850f*l - 2.42859221f*m + .45059371f*s,
                .02590404f*l + .78277177f*m - .80867577f*s);
        }

        private static Color ToLinear(Vector3 lab)
        {
            float l = lab.x + .39633778f*lab.y + .21580376f*lab.z;
            float m = lab.x - .10556135f*lab.y - .06385417f*lab.z;
            float s = lab.x - .08948418f*lab.y - 1.29148555f*lab.z;
            l *= l*l;
            m *= m*m;
            s *= s*s;
            return new Color(4.07674166f*l - 3.30771159f*m + .23096993f*s,
                -1.26843800f*l + 2.60975740f*m - .34131940f*s,
                -.00419609f*l - .70341861f*m + 1.70761470f*s);
        }

        // Scale a,b together to bring the color into gamut at constant lightness and hue.
        private static Color InGamut(Vector3 lab)
        {
            Color c = ToLinear(lab);
            if (Fits(c)) return c;
            float lo = 0, hi = 1;
            for (int i = 0; i < 15; i++)
            {
                float k = (lo + hi) * .5f;
                if (Fits(ToLinear(new Vector3(lab.x, lab.y*k, lab.z*k)))) lo = k;
                else hi = k;
            }
            return ToLinear(new Vector3(lab.x, lab.y*lo, lab.z*lo));
        }

        private static bool Fits(Color c) => c.r >= 0 && c.g >= 0 && c.b >= 0 && c.maxColorComponent <= 1;

        private static float Step(float x, float center, float width)
        {
            float f = Mathf.Clamp01((x - center) / width + .5f);
            return f*f*(3 - 2*f);
        }

        // Resample the cached OKLab ramp by surface facing only. Keep the two
        // endpoints fixed and leave the separate shadow visibility mask alone.
        internal static void ApplyContrast(Color[] source, Color[] result, float contrast)
        {
            int last = source.Length - 1;
            for (int i = 0; i <= last; i++)
            {
                float u = (float)i / last;
                float index = Mathf.Lerp(i, Mathf.SmoothStep(0, 1, u) * last, contrast);
                int left = Mathf.Min((int)index, last - 1);
                result[i] = Color.Lerp(source[left], source[left + 1], index - left);
            }
        }

        // Alpha carries the same remapped light level used to compute the tint in the shader.
        internal static void Build(Color[] pixels, Color shadow, Color highlight,
            float gradientBlend, float low, float high, float width)
        {
            Vector3 dark = ToLab(shadow), light = ToLab(highlight);
            bool gamma = QualitySettings.activeColorSpace == ColorSpace.Gamma;
            for (int i = 0; i < pixels.Length; i++)
            {
                float u = (float)i / (pixels.Length - 1);
                float stepped = .5f * (Step(u, low, width) + Step(u, high, width));
                float t = Mathf.Lerp(stepped, u, gradientBlend);
                Color color = InGamut(Vector3.Lerp(dark, light, t));
                pixels[i] = gamma ? color.gamma : color;
                pixels[i].a = t;
            }
        }
    }
}

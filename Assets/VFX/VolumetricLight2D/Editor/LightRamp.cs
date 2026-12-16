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

        internal static Vector3 ToLch(Color srgb)
        {
            Vector3 v = ToLab(srgb);
            return new Vector3(v.x, Mathf.Sqrt(v.y*v.y + v.z*v.z),
                Mathf.Repeat(Mathf.Atan2(v.z, v.y) * Mathf.Rad2Deg, 360));
        }

        internal static Color FromLch(Vector3 lch)
        {
            float angle = lch.z * Mathf.Deg2Rad;
            return InGamut(new Vector3(lch.x, lch.y * Mathf.Cos(angle), lch.y * Mathf.Sin(angle))).gamma;
        }

        private static float Step(float x, float center, float width)
        {
            float f = Mathf.Clamp01((x - center) / width + .5f);
            return f*f*(3 - 2*f);
        }

        // Alpha carries the same remapped light level used to compute the tint in the shader.
        internal static void Build(Color[] pixels, Color shadow, Color middle, Color highlight,
            bool three, float gradientBlend, float low, float high, float width)
        {
            Vector3 a = ToLab(shadow), b = ToLab(middle), c = ToLab(highlight);
            bool gamma = QualitySettings.activeColorSpace == ColorSpace.Gamma;
            for (int i = 0; i < pixels.Length; i++)
            {
                float u = (float)i / (pixels.Length - 1);
                float stepped = .5f * (Step(u, low, width) + Step(u, high, width));
                float t = Mathf.Lerp(stepped, u, gradientBlend);
                Vector3 lab = !three ? Vector3.Lerp(a, c, t) :
                    t < .5f ? Vector3.Lerp(a, b, t*2) : Vector3.Lerp(b, c, t*2 - 1);
                Color color = InGamut(lab);
                pixels[i] = gamma ? color.gamma : color;
                pixels[i].a = t;
            }
        }
    }
}

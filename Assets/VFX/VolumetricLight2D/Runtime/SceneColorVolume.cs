using System;
using UnityEngine;
using UnityEngine.Rendering;
using static TidalResonance.VFX.HeightLightSettings;

namespace TidalResonance.VFX
{
    // The two active knots share a residency window independent of camera motion.
    internal sealed class SceneColorVolume : IDisposable
    {
        internal const int Size = 64, Limit = 16;
        internal static bool Supported => SystemInfo.supportsComputeShaders && SystemInfo.supports3DTextures &&
            SystemInfo.supports3DRenderTextures && SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf)
            && QualitySettings.activeColorSpace == ColorSpace.Linear;

        private sealed class Slot
        {
            internal RenderTexture texture;
            internal int key = -1, signature;
        }

        private Slot current = new Slot(), next = new Slot();
        private ComputeShader bake;
        private bool unavailable;
        private readonly Vector4[] centers = new Vector4[Limit], offsets = new Vector4[Limit];
        internal int BakeCount { get; private set; }

        public void Dispose()
        {
            VfxResources.Release(current.texture);
            VfxResources.Release(next.texture);
            current.texture = next.texture = null;
        }

        // Author in sRGB. Targets are the desired ambient colours before exposure,
        // cast shadows and local lights. Suppress double tinting of already blue art.
        internal static Color Suggest(Color source, DayKey key)
        {
            Color c = source.linear;
            Color gain = HeightLightRenderer.AmbientGain(key.light.tint);
            float moon = HeightLightRenderer.MoonAt(key.hour);
            float sky = .213f * gain.r + .715f * gain.g + .072f * gain.b;
            float blue = Mathf.SmoothStep(0, 1, (c.b - c.r) / .55f);
            float warmth = Mathf.Max(0, gain.r - gain.b);
            float amount = moon * (.18f + .70f * blue);
            float value = .213f * c.r + .715f * c.g + .072f * c.b;
            Color diffuse = Color.Lerp(gain, Color.white * sky, amount);
            Color pigment = Color.Lerp(c, Color.white * value, amount * .5f + warmth * blue * .45f);
            Color target = (pigment * diffuse).gamma;
            target.a = 1;
            return target;
        }

        internal static ColorMatch Match(Color source, DayKey key) => new ColorMatch
        {
            source = source, target = Suggest(source, key), radius = .22f, automatic = true
        };

        private static readonly Color32[] Palette =
        {
            new Color32(30,165,238,255), new Color32(93,198,252,255), new Color32(112,161,68,255),
            new Color32(209,149,88,255), new Color32(174,64,54,255), new Color32(59,64,110,255),
            new Color32(222,218,205,255)
        };

        internal static ColorMatch[] Defaults(DayKey key)
        {
            var result = new ColorMatch[Palette.Length];
            for (int i = 0; i < result.Length; i++) result[i] = Match(Palette[i], key);
            return result;
        }

        private bool Prepare(Slot slot, int index, ref DayKey key)
        {
            if (key.matches == null || key.matches.Length == 0) key.matches = Defaults(key);
            int count = Mathf.Min(Limit, key.matches.Length);
            var hash = new HashCode();
            hash.Add(key.light.tint);
            hash.Add(key.hour);
            for (int i = 0; i < count; i++)
            {
                var pair = key.matches[i];
                hash.Add(pair.source);
                hash.Add(pair.automatic);
                if (!pair.automatic) hash.Add(pair.target);
                hash.Add(pair.radius);
            }
            int signature = hash.ToHashCode();
            if (slot.texture && slot.texture.IsCreated() && slot.key == index && slot.signature == signature) return true;
            if (!slot.texture)
            {
                slot.texture = new RenderTexture(Size, Size, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
                {
                    name = "Scene colour volume", hideFlags = HideFlags.HideAndDontSave,
                    dimension = TextureDimension.Tex3D, volumeDepth = Size, enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
                };
            }
            if (!slot.texture.IsCreated() && !slot.texture.Create()) return false;

            Color gain = HeightLightRenderer.AmbientGain(key.light.tint);
            for (int i = 0; i < count; i++)
            {
                ColorMatch pair = key.matches[i];
                Vector3 center = LightRamp.ToLab(pair.source);
                float radius = Mathf.Clamp(pair.radius, .025f, .6f);
                centers[i] = new Vector4(center.x, center.y, center.z, 1 / (radius * radius));
                Color target = pair.automatic ? Suggest(pair.source, key) : pair.target;
                offsets[i] = LightRamp.ToLab(target) - LightRamp.LinearToLab(pair.source.linear * gain);
            }
            int kernel = bake.FindKernel("Bake");
            bake.SetVector("_Gain", gain);
            bake.SetInt("_Count", count);
            bake.SetVectorArray("_Centers", centers);
            bake.SetVectorArray("_Offsets", offsets);
            bake.SetTexture(kernel, "_Volume", slot.texture);
            bake.Dispatch(kernel, Size / 4, Size / 4, Size / 4);
            slot.signature = signature;
            slot.key = index;
            BakeCount++;
            return true;
        }

        internal bool Bind(Material material, DayKey[] keys, int index, float t, float strength)
        {
            if (unavailable) return false;
            if (!bake && Supported) bake = Resources.Load<ComputeShader>("SceneColorVolume");
            int other = (index + 1) % keys.Length;
            if (next.key == index || current.key == other) (current, next) = (next, current);
            if (!bake || !Prepare(current, index, ref keys[index]) || !Prepare(next, other, ref keys[other]))
            {
                unavailable = true;
                Dispose();
                Debug.LogWarning("当前设备无法生成三维色体，已沿用环境色乘算。");
                return false;
            }
            material.SetTexture("_GradeA", current.texture);
            material.SetTexture("_GradeB", next.texture);
            material.SetVector("_GradeParams", new Vector4(t, Mathf.Clamp01(strength), (Size-1f)/Size, .5f/Size));
            return true;
        }
    }
}

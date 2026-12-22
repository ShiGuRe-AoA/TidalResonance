using System;
using UnityEngine;
using UnityEngine.Rendering;
using static TidalResonance.VFX.HeightLightSettings;

namespace TidalResonance.VFX
{
    internal sealed class SceneColorVolume : IDisposable
    {
        internal const int Size = 64;
        internal static bool Supported => SystemInfo.supports3DTextures &&
            SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf) && QualitySettings.activeColorSpace == ColorSpace.Linear;

        private Texture3D[] volumes;

        internal static string FileName(float hour)
        {
            int minutes = Mathf.RoundToInt(hour * 60);
            return $"LUT_{minutes / 60:00}{minutes % 60:00}";
        }

        // Shared imported assets. Never release these with the camera's temporary render targets.
        internal void UseBaked(Texture3D[] stored)
        {
#if UNITY_EDITOR
            previewKeys = null;
#endif
            volumes = stored;
            if (volumes != null && volumes.Length > 0) return;
            volumes = new Texture3D[DefaultDayKeys.Length];
            for (int i = 0; i < volumes.Length; i++)
                volumes[i] = Resources.Load<Texture3D>("SceneColorLUT/" + FileName(DefaultDayKeys[i].hour));
        }

        internal bool Bind(Material material, DayKey[] keys, int index, float t, float strength)
        {
            if (!Supported) return false;
            int other = (index + 1) % keys.Length;
#if UNITY_EDITOR
            if (next.key == index || current.key == other) (current, next) = (next, current);
#endif
            Texture a = Lookup(keys, index, false), b = Lookup(keys, other, true);
            if (!a || !b) return false;
            material.SetTexture("_GradeA", a);
            material.SetTexture("_GradeB", b);
            material.SetVector("_GradeParams", new Vector4(t, Mathf.Clamp01(strength), (Size-1f)/Size, .5f/Size));
            return true;
        }

        private Texture Lookup(DayKey[] keys, int index, bool second)
        {
#if UNITY_EDITOR
            // A game camera always calls UseBaked. Only unsaved preview edits need GPU dispatch.
            if (previewKeys != null && (keys[index].matches == null || keys[index].matches.Length == 0))
                keys[index].matches = Defaults(keys[index]);
            if (volumes == null || (previewKeys != null && !SameMapping(keys[index], previewKeys[index])))
                return Preview(keys, index, second);
#endif
            return volumes != null && volumes.Length == keys.Length ? volumes[index] : null;
        }

        public void Dispose()
        {
#if UNITY_EDITOR
            VfxResources.Release(current.texture);
            VfxResources.Release(next.texture);
            current.texture = next.texture = null;
#endif
        }

#if UNITY_EDITOR
        internal const int Limit = 16;
        internal static bool CanBake => Supported && SystemInfo.supportsComputeShaders &&
            SystemInfo.supports3DRenderTextures && SystemInfo.SupportsRandomWriteOnRenderTextureFormat(RenderTextureFormat.ARGBHalf);

        private DayKey[] previewKeys;

        internal void PreviewProfile(HeightLightProfile profile)
        {
            UseBaked(profile ? profile.volumes : null);
            previewKeys = (DayKey[])(profile ? profile.settings.dayKeys : DefaultDayKeys).Clone();
            for (int i = 0; i < previewKeys.Length; i++)
                if (previewKeys[i].matches == null || previewKeys[i].matches.Length == 0)
                    previewKeys[i].matches = Defaults(previewKeys[i]);
        }

        internal static bool SameMapping(DayKey a, DayKey b)
        {
            if (a.hour != b.hour || a.light.tint != b.light.tint) return false;
            if (a.matches == null || a.matches.Length == 0) a.matches = Defaults(a);
            if (b.matches == null || b.matches.Length == 0) b.matches = Defaults(b);
            if (a.matches.Length != b.matches.Length) return false;
            for (int i = 0; i < a.matches.Length; ++i)
            {
                var x = a.matches[i];
                var y = b.matches[i];
                if (x.source != y.source || x.radius != y.radius || x.automatic != y.automatic ||
                    (!x.automatic && x.target != y.target)) return false;
            }
            return true;
        }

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
            // A dark teal swatch has little absolute blue, but the same hue as
            // a bright one. Measure its green/blue balance relative to its value.
            float peak = Mathf.Max(.001f, Mathf.Max(c.g, c.b));
            float low = Mathf.Min(c.g, c.b);
            float cyan = Mathf.SmoothStep(0, 1, (low / peak - .60f) / .17f)
                * Mathf.SmoothStep(0, 1, (low - c.r) / (.15f * peak));
            float amount = moon * Mathf.Lerp(.18f + .70f * blue, .95f, cyan);
            float value = .213f * c.r + .715f * c.g + .072f * c.b;
            Color diffuse = Color.Lerp(gain, Color.white * (sky * (1 + (.35f + .4f * value) * cyan)), amount);
            Color pigment = Color.Lerp(c, Color.white * value, amount * (.5f - .25f * cyan) + warmth * blue * .45f);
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

        // TownSurge sRGB samples (facets, shallow): (0,0), (.5,0), (.5,.25),
        // (.5,.62), (1,1), followed by the foam shadow and highlight.
        private static readonly Color32[] WaterPalette =
        {
            new Color32(29,93,88,255), new Color32(41,107,100,255), new Color32(52,129,122,255),
            new Color32(64,156,147,255), new Color32(87,188,177,255),
            new Color32(153,177,188,255), new Color32(187,204,207,255)
        };

        internal static ColorMatch[] Defaults(DayKey key)
        {
            var result = new ColorMatch[Palette.Length + WaterPalette.Length];
            for (int i = 0; i < Palette.Length; i++) result[i] = Match(Palette[i], key);
            for (int i = 0; i < WaterPalette.Length; i++)
            {
                result[Palette.Length + i] = Match(WaterPalette[i], key);
                result[Palette.Length + i].radius = .14f;
            }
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

        internal RenderTexture Preview(DayKey[] keys, int index, bool second = false)
        {
            if (unavailable) return null;
            if (!bake && CanBake) bake = Resources.Load<ComputeShader>("SceneColorVolume");
            var slot = second ? next : current;
            if (bake && Prepare(slot, index, ref keys[index])) return slot.texture;
            unavailable = true;
            Dispose();
            Debug.LogWarning("无法生成预览色体，已沿用环境色乘算。");
            return null;
        }
#endif
    }
}

using System;
using TidalResonance.VFX;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TidalResonance.Editor
{
    // Batch check using only off-screen textures. No scene or saved profile required.
    internal static class HeightLightValidation
    {
        private static void Check(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
        }

        [MenuItem("Tools/Tidal Resonance/验证昼夜角度曲线")]
        private static void CheckOrbit()
        {
            var settings = new HeightLightSettings { cycling = true };
            using var coverage = new MapCoverage();
            using var preview = new HeightLightRenderer(settings, coverage);
            preview.SetHour(9);
            float originalDirect = preview.sky.direct;
            Check(Mathf.Approximately(preview.CurrentDirection, 135) &&
                Mathf.Approximately(preview.CurrentElevation, 41.5f), "Legacy orbit changed");
            preview.SetHour(23);
            Check(Mathf.Approximately(preview.CurrentDirection, 345) &&
                Mathf.Approximately(preview.CurrentElevation, 42), "Midnight wrap");

            var morning = settings.orbit[3];
            morning.azimuth = 100;
            morning.altitude = 30;
            morning.azimuthEase = AnimationCurve.EaseInOut(0, 0, 1, 1);
            morning.altitudeEase = AnimationCurve.Linear(0, 0, 1, 1);
            var saved = JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(settings));
            using var loaded = new HeightLightRenderer(saved, coverage);
            loaded.SetHour(9);
            Check(Mathf.Approximately(loaded.CurrentDirection, 112.5f) &&
                Mathf.Approximately(loaded.CurrentElevation, 43), "Orbit curve round trip");
            Check(Mathf.Approximately(loaded.sky.direct, originalDirect),
                "Angle curves changed sky interpolation");
            Debug.Log("昼夜角度默认值、午夜衔接和曲线序列化检查通过");
        }

        [MenuItem("Tools/Tidal Resonance/验证云团尺度")]
        private static void CheckCloudScale()
        {
            var legacy = JsonUtility.FromJson<HeightLightSettings>("{\"cloudScale\":0.5}");
            Check(legacy.CloudMin == .5f && legacy.CloudMax == .5f, "Lost legacy cloud scale");
            var settings = new HeightLightSettings { cloudScale = .75f, minCloudScale = .25f };
            settings = JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(settings));
            Check(settings.CloudMin == .25f && settings.CloudMax == .75f, "Cloud range round trip");
            settings.minCloudScale = 4;
            Check(settings.CloudMin == settings.CloudMax, "Inverted cloud range");
            settings.minCloudScale = .25f;
            using var coverage = new MapCoverage { shader = AssetDatabase.LoadAssetAtPath<Shader>(RoofSilhouette.ShaderPath) };
            using var preview = new HeightLightRenderer(settings, coverage) { view = HeightLightRenderer.CloudFlowView };
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            var pixels = new Texture2D(128, 64, TextureFormat.RGBA32, false);
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                Color32[] Sample(float min, float max)
                {
                    settings.minCloudScale = min;
                    settings.cloudScale = max;
                    Check(preview.Render(new Rect(-8, -4, 16, 8), 128, 64), "Cloud flow unavailable");
                    RenderTexture.active = preview.overlay;
                    pixels.ReadPixels(new Rect(0, 0, 128, 64), 0, 0);
                    return pixels.GetPixels32();
                }
                var original = Sample(0, .5f);
                var fixedSize = Sample(.5f, .5f);
                var mixed = Sample(.25f, .75f);
                var repeated = Sample(.25f, .75f);
                int changed = 0;
                for (int i = 0; i < mixed.Length; i++)
                {
                    Check(original[i].Equals(fixedSize[i]), "Legacy and fixed cloud scales differ");
                    Check(mixed[i].Equals(repeated[i]), "Frozen cloud flow flickers");
                    if (!mixed[i].Equals(fixedSize[i])) changed++;
                }
                Check(changed > mixed.Length / 10, "Cloud range had no visible effect");
                Debug.Log("云团尺度、旧配置兼容和冻结稳定性检查通过");
            }
            finally
            {
                RenderTexture.active = previous;
                ShaderUtil.allowAsyncCompilation = async;
                UnityEngine.Object.DestroyImmediate(pixels);
            }
        }

        public static void Run()
        {
            CheckOrbit();
            CheckCloudScale();
            var renderer = AssetDatabase.LoadAssetAtPath<Renderer2DData>("Assets/Settings/Renderer2D.asset");
            var feature = renderer.rendererFeatures.Find(item => item is HeightLightFeature);
            Check(feature && feature.isActive, "Missing height light feature");
            var data = new SerializedObject(feature);
            var light = data.FindProperty("lightShader").objectReferenceValue as Shader;
            var fog = data.FindProperty("fogShader").objectReferenceValue as Shader;
            Check(light && fog && !ShaderUtil.ShaderHasError(light) && !ShaderUtil.ShaderHasError(fog), "Shader import failed");
            var buildings = data.FindProperty("buildingSprites");
            for (int i = 0; i < buildings.arraySize; i++)
                Check(buildings.GetArrayElementAtIndex(i).objectReferenceValue is Sprite, "Missing building sprite");

            var settings = new HeightLightSettings { cycling = true, cloudRays = true, minCloudScale = .25f };
            settings.weather.enabled = true;
            settings.weather.zones.Add(new HeightLightSettings.Zone { size = Vector2.one * 3, weather = 1 });
            settings = JsonUtility.FromJson<HeightLightSettings>(JsonUtility.ToJson(settings));
            Check(settings.dayKeys.Length == 9 && settings.weather.zones.Count == 1 &&
                settings.dayExposure.Evaluate(12) > 1, "Lost profile data");
            var region = new FogRegion();
            Check(region.Contains(Vector2.zero) && !region.Contains(Vector2.one * 20), "Fog boundary");
            float rising = region.Advance(0, true, 1);
            float falling = region.Advance(rising, false, 1);
            Check(rising > falling && falling > 0 && region.Advance(falling, true, 1) > falling, "Fog reversal");

            using var coverage = new MapCoverage { shader = light, cullingMask = 0 };
            using var sim = new FogSimulation(fog, coverage);
            using var lighting = new HeightLightRenderer(settings, coverage);
            using var cmd = new CommandBuffer();
            var bounds = new Rect(-4, -2, 8, 4);
            var target = RenderTexture.GetTemporary(128, 64);
            var pixel = new Texture2D(1, 1);
            var previous = RenderTexture.active;
            bool async = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                sim.Step(region, 1, .033f);
                Check(sim.Ready && sim.Covers(bounds), sim.Error ?? "Fog unavailable");
                lighting.densitySource = area => sim.Covers(area) ? sim : null;
                Color Sample(float hour)
                {
                    lighting.SetHour(hour);
                    Check(lighting.Render(bounds, target.width, target.height), "Lighting unavailable");
                    cmd.Clear();
                    cmd.SetRenderTarget(target);
                    cmd.ClearRenderTarget(false, true, Color.gray);
                    sim.Composite(cmd, target, target.descriptor, bounds);
                    lighting.Composite(cmd, target);
                    Graphics.ExecuteCommandBuffer(cmd);
                    RenderTexture.active = target;
                    pixel.ReadPixels(new Rect(64, 32, 1, 1), 0, 0);
                    return pixel.GetPixel(0, 0);
                }
                var noon = Sample(12);
                var night = Sample(0);
                Check(noon.grayscale > night.grayscale, $"Unexpected day/night output {noon} vs {night}");
                Check(!ShaderUtil.ShaderHasError(light) && !ShaderUtil.ShaderHasError(fog), "Shader compilation failed");
                Debug.Log($"HeightLightValidation passed. Noon {noon}, night {night}, sprites {buildings.arraySize}");
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = async;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(pixel);
            }
        }
    }
}

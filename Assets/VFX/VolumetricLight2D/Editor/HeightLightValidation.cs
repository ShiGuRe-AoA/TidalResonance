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

        public static void Run()
        {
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

            var settings = new HeightLightSettings { cycling = true, cloudRays = true };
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
